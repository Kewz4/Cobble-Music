using System.Diagnostics;
using System.Text;

namespace CobbleMusicUpdater;

internal enum PrismKind
{
    /// <summary>portable.txt (or UserData) next to prismlauncher.exe: the player's things live in the same folder.</summary>
    Portable,

    /// <summary>Put in by Prism's Setup or by winget (uninstall.exe next to it): the player's things live in %APPDATA%.</summary>
    Installed,

    /// <summary>Anything else: no right to write, Scoop, a store package, ARM, Wine, an unknown build.</summary>
    LeaveAlone
}

/// <summary>What is known about the Prism that started this launch, read from its folder only.</summary>
internal sealed record PrismInstallation(string Directory, string ExePath, Version Version, PrismKind Kind, string Reason)
{
    /// <summary>Prism 9 is the oldest one that has been changed to the pinned version in a test; older ones are left alone.</summary>
    public const int OldestMajor = 9;

    public string VersionText => Version.ToString(3);

    /// <summary>The kind of build that is there; MinGW when it cannot be told, because that one needs nothing else on the PC. Reads the whole program.</summary>
    public PrismFlavour Flavour => PrismProgram.FlavourOf(ExePath) ?? PrismFlavour.MinGw;

    /// <summary>The version as three numbers; null when the file is not there or names none.</summary>
    public static Version? VersionOf(string exePath, IPrismUpdateSystem system) =>
        system.FileVersion(exePath) is Version version ? new Version(version.Major, version.Minor, Math.Max(version.Build, 0)) : null;

    /// <summary>Null when prismlauncher.exe has no readable version. Tries out the right to write with a file of its own.</summary>
    public static PrismInstallation? Inspect(string exePath, IPrismUpdateSystem system)
    {
        string directory = PrismDataDir.Normalize(Path.GetDirectoryName(exePath)!);
        if (VersionOf(exePath, system) is not Version version)
        {
            return null;
        }
        PrismInstallation Alone(string reason) => new(directory, exePath, version, PrismKind.LeaveAlone, reason);

        if (system.IsWine)
        {
            return Alone("this is not Windows itself (Wine)");
        }
        if (!system.IsX64Windows || PrismProgram.ReadPe(exePath) is { IsX64: false })
        {
            return Alone("this Prism or this Windows is not the 64-bit Intel/AMD kind");
        }
        string[] parts = directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Contains("WindowsApps", StringComparer.OrdinalIgnoreCase))
        {
            return Alone("a store package keeps this Prism up to date");
        }
        if (parts.Contains("scoop", StringComparer.OrdinalIgnoreCase)
            || (File.Exists(Path.Combine(directory, "install.json")) && File.Exists(Path.Combine(directory, "manifest.json")))
            || new DirectoryInfo(directory).LinkTarget is not null)
        {
            return Alone("Scoop or another package manager keeps this Prism (its folder is a link or carries a package list)");
        }
        PrismKind kind = File.Exists(Path.Combine(directory, "portable.txt")) || System.IO.Directory.Exists(Path.Combine(directory, "UserData"))
            ? PrismKind.Portable
            : File.Exists(Path.Combine(directory, "uninstall.exe")) ? PrismKind.Installed : PrismKind.LeaveAlone;
        if (kind == PrismKind.LeaveAlone)
        {
            return Alone("neither portable.txt nor uninstall.exe is next to prismlauncher.exe");
        }
        return system.CanWrite(directory)
            ? new(directory, exePath, version, kind, kind.ToString())
            : Alone("this user may not write in Prism's folder");
    }
}

/// <summary>Which files of a Prism folder are the program itself. Everything else in it belongs to the player and is never moved.</summary>
internal static class PrismProgram
{
    public const string ExeName = "prismlauncher.exe";

    /// <summary>The names Prism's own Setup and uninstaller treat as the program, plus the list file of the portable zips.</summary>
    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ExeName, "prismlauncher_filelink.exe", "prismlauncher_updater.exe", "qt.conf", "qtlogging.ini", "manifest.txt"
    };

    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        "iconengines", "imageformats", "jars", "platforms", "styles", "tls"
    };

    public static bool IsProgramFile(string topLevelName) =>
        Files.Contains(topLevelName) || topLevelName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    public static bool IsProgramFolder(string topLevelName) => Folders.Contains(topLevelName);

    /// <summary>The program's top-level files and folders that are there now, prismlauncher.exe first.</summary>
    public static IReadOnlyList<string> EntriesIn(string directory) =>
    [
        .. Directory.EnumerateFiles(directory).Select(path => Path.GetFileName(path)).Where(IsProgramFile)
            .Concat(Directory.EnumerateDirectories(directory).Select(path => Path.GetFileName(path)).Where(IsProgramFolder))
            .OrderBy(name => name.Equals(ExeName, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>
    /// The first program file something still has open, or null. A running game keeps jars/NewLaunch.jar open for as long as it
    /// lives, also when its Prism is closed, and a loaded DLL or a running exe cannot be opened for writing.
    /// </summary>
    public static string? FirstInUse(string directory)
    {
        foreach (string entry in EntriesIn(directory).OrderBy(name => name.Equals("jars", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
        {
            string path = Path.Combine(directory, entry);
            foreach (string file in Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories) : [path])
            {
                try
                {
                    FileAccess access = (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0 ? FileAccess.Read : FileAccess.ReadWrite;
                    using var probe = new FileStream(file, FileMode.Open, access, FileShare.None);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return Path.GetRelativePath(directory, file);
                }
            }
        }
        return null;
    }

    public sealed record PeFacts(bool IsX64, int LinkerMajor, int LinkerMinor);

    public static PeFacts? ReadPe(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] head = new byte[4096];
            int length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (length < 64 || head[0] != 'M' || head[1] != 'Z')
            {
                return null;
            }
            int pe = BitConverter.ToInt32(head, 0x3c);
            return pe < 0 || pe + 28 > length || head[pe] != 'P' || head[pe + 1] != 'E'
                ? null
                : new PeFacts(BitConverter.ToUInt16(head, pe + 4) == 0x8664, head[pe + 26], head[pe + 27]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The build kind by the libraries prismlauncher.exe names: Microsoft's vcruntime140.dll, or MinGW's own. Checked on the
    /// official 9.4, 11.1.1 and 12.0.0 of both kinds. Null = it names neither or both.
    /// </summary>
    public static PrismFlavour? FlavourOf(string exePath)
    {
        byte[] content;
        try
        {
            using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            content = new byte[stream.Length];
            stream.ReadExactly(content);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            return null;
        }
        for (int index = 0; index < content.Length; index++)
        {
            if (content[index] is >= (byte)'A' and <= (byte)'Z')
            {
                content[index] += 32;
            }
        }
        bool msvc = Names("vcruntime140.dll");
        bool minGw = Names("libc++.dll") || Names("libwinpthread-1.dll") || Names("libstdc++-6.dll") || Names("libgcc_s_seh-1.dll");
        return msvc == minGw ? null : msvc ? PrismFlavour.Msvc : PrismFlavour.MinGw;

        bool Names(string library) => content.AsSpan().IndexOf(Encoding.ASCII.GetBytes(library)) >= 0;
    }
}

/// <summary>The player's settings files the swap saves first and looks for again afterwards. Accounts are never opened, copied or named.</summary>
internal sealed record PrismUserFiles(string DataDirectory, IReadOnlyList<string> SettingsFiles, IReadOnlyList<string> InstanceConfigs)
{
    public static PrismUserFiles Read(string dataDirectory)
    {
        string global = Path.Combine(dataDirectory, PrismDataDir.GlobalConfigFileName);
        IReadOnlyList<string> instanceDirectories = [Path.Combine(dataDirectory, "instances")];
        if (File.Exists(global))
        {
            try
            {
                instanceDirectories = PrismDataDir.ResolveInstancesDirectories(dataDirectory, PrismIniDocument.Parse(File.ReadAllBytes(global)));
            }
            catch (PrismIniUnsupportedException)
            {
                // Prism's usual folder counts then.
            }
        }
        string[] settings = [global, Path.Combine(dataDirectory, "instgroups.json"), .. instanceDirectories.Select(directory => Path.Combine(directory, "instgroups.json"))];
        return new(dataDirectory,
            [.. settings.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase)],
            [.. instanceDirectories.Where(Directory.Exists).SelectMany(directory => Directory.EnumerateDirectories(directory))
                .Select(instance => Path.Combine(instance, "instance.cfg")).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>Copies every settings file below <paramref name="target"/>, with a list of where each came from.</summary>
    public void SaveTo(string target)
    {
        Directory.CreateDirectory(target);
        var origins = new StringBuilder();
        int number = 0;
        foreach (string file in SettingsFiles.Concat(InstanceConfigs))
        {
            string name = $"{number++:000}-{Path.GetFileName(file)}";
            File.Copy(file, Path.Combine(target, name), overwrite: true);
            origins.Append(name).Append('\t').AppendLine(file);
        }
        File.WriteAllText(Path.Combine(target, "origins.txt"), origins.ToString());
    }

    /// <summary>Null when every settings file and every instance is still there and not empty; otherwise the first missing one.</summary>
    public string? FirstMissing() =>
        SettingsFiles.Concat(InstanceConfigs).FirstOrDefault(file => !File.Exists(file) || new FileInfo(file).Length == 0);
}

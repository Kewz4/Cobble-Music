using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CobbleMusicUpdater;

/// <summary>What the Prism update asks of the PC beyond <see cref="IJvmSettingsSystem"/>, so the tests can play every case without a real Prism.</summary>
internal interface IPrismUpdateSystem
{
    bool IsWine { get; }
    bool IsX64Windows { get; }
    Version? FileVersion(string path);
    bool CanWrite(string directory);

    /// <summary>How many programs of Prism run on this PC, from any folder: the launcher and its own updater.</summary>
    int OpenPrisms();

    /// <summary>What prismlauncher.exe --version prints: proof that this build starts on this PC. Opens no window, writes nothing. Null = it did not start.</summary>
    string? NameItself(string exePath);

    /// <summary>The version of Microsoft's C++ runtime in Windows' folder; null = not there.</summary>
    Version? MicrosoftRuntime();

    /// <summary>A helper for this Prism folder is alive (fetching, or waiting for Prism to be closed).</summary>
    bool HelperIsWaiting(PrismUpdatePaths paths);

    /// <summary>
    /// Starts this program again as the helper. <paramref name="outsideLaunch"/>: through Explorer, because the bootstrap waits
    /// for everything that was started inside the launch and the game would not start before the helper ends.
    /// </summary>
    bool StartHelper(string planPath, string helperFolder, bool outsideLaunch, Action<string> log);

    Task DownloadAsync(Uri source, string partialPath, string finalPath, long size, string sha256, CancellationToken cancellationToken);

    /// <summary>Hands the memory that fetching and unpacking needed back to Windows.</summary>
    void GiveBackMemory();

    /// <summary>Windows' list of installed programs names the new version, when its entry is about this very folder.</summary>
    void NoteInstalledVersion(string prismDirectory, string version, Action<string> log);
}

internal sealed class WindowsPrismUpdateSystem : IPrismUpdateSystem
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismLauncher";
    internal const string HelperPrefix = "prism-helper-";

    public bool IsWine => NativeLibrary.TryLoad("ntdll.dll", out IntPtr module) && NativeLibrary.TryGetExport(module, "wine_get_version", out _);

    public bool IsX64Windows => RuntimeInformation.OSArchitecture == Architecture.X64;

    public Version? FileVersion(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            return info.FileMajorPart == 0 ? null : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool CanWrite(string directory)
    {
        string probe = Path.Combine(directory, ".kewz-prism-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            UpdaterPrestage.TryDelete(probe);
        }
    }

    public int OpenPrisms() => ProcessTree.Snapshot().Values.Count(process => process.ExeName.StartsWith("prismlauncher", StringComparison.OrdinalIgnoreCase));

    public string? NameItself(string exePath)
    {
        var start = new ProcessStartInfo(exePath, "--version")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exePath)!
        };
        // Without a console Qt would show the answer in a message box.
        start.Environment["QT_COMMAND_LINE_PARSER_NO_GUI_MESSAGE_BOXES"] = "1";
        try
        {
            using Process? process = Process.Start(start);
            if (process is null)
            {
                return null;
            }
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000))
            {
                process.Kill();
                return null;
            }
            return process.ExitCode == 0 && Task.WaitAll([output, errors], 5_000) ? output.Result.Trim() : null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    public Version? MicrosoftRuntime() => FileVersion(Path.Combine(Environment.SystemDirectory, "msvcp140.dll"));

    public bool HelperIsWaiting(PrismUpdatePaths paths)
    {
        if (!Mutex.TryOpenExisting(paths.MutexName, out Mutex? mutex))
        {
            return false;
        }
        mutex.Dispose();
        return true;
    }

    public bool StartHelper(string planPath, string helperFolder, bool outsideLaunch, Action<string> log)
    {
        if (Environment.ProcessPath is not string own)
        {
            return false;
        }
        try
        {
            // A second name for this program, so a helper that waits for hours never holds the file the next updater must replace.
            Directory.CreateDirectory(helperFolder);
            foreach (string earlier in Directory.EnumerateFiles(helperFolder, HelperPrefix + "*.exe"))
            {
                UpdaterPrestage.TryDelete(earlier);
            }
            string helper = Path.Combine(helperFolder, HelperPrefix + Guid.NewGuid().ToString("N")[..8] + ".exe");
            UpdaterPrestage.HardLinkOrCopy(own, helper);
            string[] arguments = [PrismUpdateHelper.CommandLineSwitch, planPath];
            if (!outsideLaunch)
            {
                return WindowsJvmSettingsSystem.StartWithoutHandles(helper, arguments) is not null;
            }
            // An Explorer that hangs must not hold the game's start.
            Task start = Task.Run(() => WindowsJvmSettingsSystem.ExplorerShellExecute(helper, PrismArgs.JoinWindowsArguments(arguments), helperFolder));
            if (!start.Wait(TimeSpan.FromSeconds(5)))
            {
                log("Explorer did not answer within 5 s, so the helper may not have started; the next start tries again.");
                return false;
            }
            return true;
        }
        catch (Exception exception) when (exception is AggregateException or IOException or UnauthorizedAccessException)
        {
            log($"the helper could not be started ({exception.GetBaseException().GetType().Name}: {exception.GetBaseException().Message}).");
            return false;
        }
    }

    public async Task DownloadAsync(Uri source, string partialPath, string finalPath, long size, string sha256, CancellationToken cancellationToken)
    {
        using HttpClient http = UpdaterPrestageSession.CreateHttpClient();
        await new PrestageDownloader(http, PrestageDownloader.DefaultInactivityTimeout, PrestageDownloader.DefaultRetryDelays, _ => { }, PrismUpdateHelper.IsExact)
            .DownloadVerifiedAsync(source, partialPath, finalPath, size, sha256, cancellationToken);
    }

    public void GiveBackMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        using Process self = Process.GetCurrentProcess();
        EmptyWorkingSet(self.Handle);
    }

    public void NoteInstalledVersion(string prismDirectory, string version, Action<string> log) =>
        NoteInstalledVersion(Registry.CurrentUser, UninstallKey, prismDirectory, version, log);

    internal static void NoteInstalledVersion(RegistryKey root, string keyName, string prismDirectory, string version, Action<string> log)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey(keyName, writable: true);
            if (key?.GetValue("InstallLocation") is not string location || location.Length == 0 || !PrismDataDir.SamePath(location.Trim('"'), prismDirectory))
            {
                return;
            }
            Version parsed = PrismPin.ParseVersion(version)!;
            key.SetValue("DisplayVersion", version);
            key.SetValue("Version", $"{parsed.ToString(3)}.0");
            key.SetValue("VersionMajor", parsed.Major.ToString(System.Globalization.CultureInfo.InvariantCulture));
            key.SetValue("VersionMinor", parsed.Minor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            log($"Windows' list of programs keeps the old version number ({exception.Message}).");
        }
    }

    /// <summary>Windows ends this process among the last ones when the PC is shut down right after Prism was closed.</summary>
    internal static void LeaveLateAtShutdown() => SetProcessShutdownParameters(0x100, 0);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessShutdownParameters(uint level, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")]
    private static extern bool EmptyWorkingSet(IntPtr process);
}

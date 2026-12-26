using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CobbleMusicUpdater;

internal sealed record PrismStageFile(string Path, long Size, string Sha256);

/// <summary>The new program, unpacked next to the old one and measured, before anything of the old one is touched.</summary>
internal sealed record PrismStage(string Version, PrismFlavour Flavour, List<PrismStageFile> Files)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Unpacks the verified zip. portable.txt is left out (whether a Prism is portable is the player's choice), and a name this
    /// updater does not know as part of the program stops it: it could belong to the player.
    /// </summary>
    public static PrismStage Build(string zipPath, PrismUpdatePaths paths, string version, PrismFlavour flavour)
    {
        string temporary = paths.Stage + ".part";
        Discard(paths);
        Directory.CreateDirectory(temporary);
        var files = new List<PrismStageFile>();
        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith('/') || name.Equals("portable.txt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string[] parts = name.Split('/');
                if (parts.Any(part => part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    || !(parts.Length == 1 ? PrismProgram.IsProgramFile(parts[0]) : PrismProgram.IsProgramFolder(parts[0])))
                {
                    throw new InvalidDataException($"Prism's file holds '{name}', which is not known as part of the program.");
                }
                string target = Path.Combine(temporary, Path.Combine(parts));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (Stream input = entry.Open())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                files.Add(new(name, new FileInfo(target).Length, HashOf(target)));
            }
        }
        if (!files.Any(file => file.Path.Equals(PrismProgram.ExeName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("Prism's file holds no prismlauncher.exe.");
        }
        Directory.Move(temporary, paths.Stage);
        var stage = new PrismStage(version, flavour, files);
        Directory.CreateDirectory(paths.Local);
        UpdaterPrestage.WriteAllBytesAtomically(paths.StageList, JsonSerializer.SerializeToUtf8Bytes(stage, JsonOptions));
        return stage;
    }

    /// <summary>The unpacked new program for this version, only when every file is still exactly as it was unpacked.</summary>
    public static PrismStage? LoadVerified(PrismUpdatePaths paths, string version)
    {
        try
        {
            if (!File.Exists(paths.StageList) || !Directory.Exists(paths.Stage))
            {
                return null;
            }
            PrismStage? stage = JsonSerializer.Deserialize<PrismStage>(File.ReadAllBytes(paths.StageList), JsonOptions);
            return stage?.Files is { Count: > 0 } && stage.Version == version && FirstDifference(paths.Stage, stage.Files) is null ? stage : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static string? FirstDifference(string directory, IEnumerable<PrismStageFile> files)
    {
        foreach (PrismStageFile file in files)
        {
            string path = Path.Combine(directory, file.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path) || new FileInfo(path).Length != file.Size || !HashOf(path).Equals(file.Sha256, StringComparison.Ordinal))
            {
                return file.Path;
            }
        }
        return null;
    }

    public static void Discard(PrismUpdatePaths paths)
    {
        UpdaterPrestage.TryDelete(paths.StageList);
        foreach (string directory in new[] { paths.Stage, paths.Stage + ".part" })
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: new DirectoryInfo(directory).LinkTarget is null);
            }
        }
    }

    internal static string HashOf(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

/// <summary>Written and flushed before the first rename, so an interrupted exchange can always be finished or undone.</summary>
internal sealed class PrismSwapJournal
{
    public int Schema { get; set; } = 1;
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Backup { get; set; } = "";
    public List<string> Old { get; set; } = [];
    public List<string> New { get; set; } = [];
    public List<PrismStageFile> Files { get; set; } = [];
    public DateTime StartedUtc { get; set; }
}

internal enum PrismRecovery
{
    NothingToDo,
    Finished,
    Undone
}

/// <summary>The exchange failed. <see cref="OldIsBack"/>: every file of the old program is where it was.</summary>
internal sealed class PrismSwapException(string message, bool oldIsBack, Exception inner) : Exception(message, inner)
{
    public bool OldIsBack { get; } = oldIsBack;
}

/// <summary>Thrown by tests only: stands for the process ending at this point, so nothing is undone in the same run.</summary>
internal sealed class PrismSwapInterruptedException : Exception;

/// <summary>
/// Exchanges the program files of one Prism folder by renaming inside that folder: the old ones go into
/// backup_&lt;old&gt;-before-&lt;new&gt;, the new ones come from the folder they were unpacked into. No file is copied or deleted while
/// the exchange runs, prismlauncher.exe leaves first and arrives last (so a half-exchanged Prism cannot start), and nothing
/// that is not the program is touched. The same exchange serves the portable and the installed kind: Prism's own Setup would
/// first run the old uninstaller, which also deletes the player's desktop shortcut, end every Prism on the PC, and (MSVC) ask
/// for administrator rights for Microsoft's runtime.
/// </summary>
internal static partial class PrismUpdateSwap
{
    private const string RecordName = "kewz-prism-update.json";
    private const int RenameTries = 10;

    /// <summary>Held while files are being exchanged. Closing the card in that second ends this process only after the exchange.</summary>
    private static readonly Lock Exchange = new();

    static PrismUpdateSwap() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        if (Exchange.TryEnter(TimeSpan.FromSeconds(20)))
        {
            Exchange.Exit();
        }
    };

    /// <summary>
    /// Lies in Prism's folder only while files are being exchanged. After a power cut in that moment Prism itself may not open,
    /// so no start would ever settle it; then this file is there to be double-clicked.
    /// </summary>
    internal static readonly string[] RepairFileNames = ["Prism does not open - double-click this.cmd", "Prism no abre - haz doble clic aquí.cmd"];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Returns the name of the folder that now holds the old program.</summary>
    public static string Execute(
        PrismUpdatePaths paths,
        PrismInstallation installation,
        PrismStage stage,
        PrismUserFiles userFiles,
        Func<string, Version?> fileVersion,
        DateTime utcNow,
        Action<string> log,
        Action<string>? step = null,
        string? repairProgram = null)
    {
        string directory = paths.PrismDirectory;
        if (File.Exists(paths.Journal))
        {
            throw new InvalidOperationException("An earlier exchange was interrupted and is not settled yet.");
        }
        List<string> old = [.. PrismProgram.EntriesIn(directory)];
        List<string> arriving = [.. stage.Files.Select(file => file.Path.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name.Equals(PrismProgram.ExeName, StringComparison.OrdinalIgnoreCase) ? 1 : 0).ThenBy(name => name, StringComparer.OrdinalIgnoreCase)];
        string? foreign = arriving.FirstOrDefault(name => Path.Exists(Path.Combine(directory, name)) && !old.Contains(name, StringComparer.OrdinalIgnoreCase));
        if (foreign is not null)
        {
            throw new InvalidDataException($"'{foreign}' is in Prism's folder and is not known as part of the program.");
        }

        string stem = $"backup_{installation.VersionText}-before-{PrismPin.ParseVersion(stage.Version)!.ToString(3)}";
        string backup = Enumerable.Range(1, 1000).Select(number => number == 1 ? stem : $"{stem}-{number}").First(name => !Path.Exists(Path.Combine(directory, name)));
        string backupDirectory = Path.Combine(directory, backup);
        var journal = new PrismSwapJournal
        {
            From = installation.VersionText, To = stage.Version, Backup = backup, Old = old, New = arriving, Files = stage.Files, StartedUtc = utcNow
        };
        using Lock.Scope whole = Exchange.EnterScope();
        try
        {
            userFiles.SaveTo(Path.Combine(backupDirectory, "settings"));
            if (repairProgram is not null)
            {
                string name = RepairFileNames[ReferenceEquals(PrismUpdateText.ForWindows(), PrismUpdateText.Spanish) ? 1 : 0];
                File.WriteAllText(Path.Combine(directory, name),
                    $"@echo off\r\nchcp 65001 >nul\r\nstart \"\" \"{repairProgram.Replace("%", "%%")}\" {PrismUpdateHelper.RecoverSwitch} \"%~dp0.\"\r\n", new System.Text.UTF8Encoding(false));
            }
            UpdaterPrestage.WriteAllBytesAtomically(paths.Journal, JsonSerializer.SerializeToUtf8Bytes(journal, JsonOptions));
            step?.Invoke("journal");
            foreach (string name in old)
            {
                Rename(Path.Combine(directory, name), Path.Combine(backupDirectory, name));
                step?.Invoke("out " + name);
            }
            foreach (string name in arriving)
            {
                Rename(Path.Combine(paths.Stage, name), Path.Combine(directory, name));
                step?.Invoke("in " + name);
            }
            if (PrismStage.FirstDifference(directory, stage.Files) is string different)
            {
                throw new InvalidDataException($"{different} is not the file that was unpacked.");
            }
            if (fileVersion(paths.Exe) is not Version now || new Version(now.Major, now.Minor, Math.Max(now.Build, 0)) != PrismPin.ParseVersion(stage.Version))
            {
                throw new InvalidDataException("prismlauncher.exe does not name the new version.");
            }
            if (userFiles.FirstMissing() is string missing)
            {
                throw new InvalidDataException($"{Path.GetFileName(Path.GetDirectoryName(missing))}/{Path.GetFileName(missing)} is missing.");
            }
            step?.Invoke("checked");
            Settle(paths, journal);
        }
        catch (PrismSwapInterruptedException)
        {
            throw;
        }
        catch (Exception exception)
        {
            log($"the exchange failed ({exception.GetType().Name}: {exception.Message}); putting {installation.VersionText} back.");
            try
            {
                Undo(paths, journal);
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new PrismSwapException($"{exception.Message} Putting the old version back stopped as well: {undo.Message}", oldIsBack: false, exception);
            }
            throw new PrismSwapException(exception.Message, oldIsBack: true, exception);
        }
        return backup;
    }

    /// <summary>Settles an exchange that was interrupted: finished when every new file is in place, otherwise undone.</summary>
    public static PrismRecovery Recover(PrismUpdatePaths paths, Action<string> log)
    {
        if (!File.Exists(paths.Journal))
        {
            return PrismRecovery.NothingToDo;
        }
        PrismSwapJournal journal = JsonSerializer.Deserialize<PrismSwapJournal>(File.ReadAllBytes(paths.Journal), JsonOptions) ?? new PrismSwapJournal();
        if (journal.Schema != 1 || !BackupPattern().IsMatch(journal.Backup) || journal.Old.Concat(journal.New).Any(name => name != Path.GetFileName(name)
                || !(PrismProgram.IsProgramFile(name) || PrismProgram.IsProgramFolder(name))))
        {
            throw new InvalidDataException("The note about the interrupted exchange is not one this updater wrote.");
        }
        if (journal.Files.Count > 0 && PrismStage.FirstDifference(paths.PrismDirectory, journal.Files) is null)
        {
            Settle(paths, journal);
            log($"an interrupted exchange was finished: Prism {journal.To} is complete.");
            return PrismRecovery.Finished;
        }
        Undo(paths, journal);
        log($"an interrupted exchange was undone: Prism {journal.From} is back.");
        return PrismRecovery.Undone;
    }

    /// <summary>The rename of the note into the old program's folder is what makes the exchange final.</summary>
    private static void Settle(PrismUpdatePaths paths, PrismSwapJournal journal)
    {
        string record = Path.Combine(paths.PrismDirectory, journal.Backup, RecordName);
        Rename(paths.Journal, record);
        using (var stream = new FileStream(record, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            // Also brings the renames before it onto the disk.
            stream.Flush(flushToDisk: true);
        }
        DeleteRepairFile(paths);
        try
        {
            PrismStage.Discard(paths);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An empty folder is left; the next start removes it.
        }
    }

    private static void Undo(PrismUpdatePaths paths, PrismSwapJournal journal)
    {
        string directory = paths.PrismDirectory;
        string backupDirectory = Path.Combine(directory, journal.Backup);
        Directory.CreateDirectory(paths.Stage);
        // A new file is one that has left the folder it was unpacked into. It goes back there, so the next try needs no download.
        foreach (string name in Enumerable.Reverse(journal.New))
        {
            string here = Path.Combine(directory, name);
            string there = Path.Combine(paths.Stage, name);
            if (Path.Exists(here) && !Path.Exists(there)
                && (Path.Exists(Path.Combine(backupDirectory, name)) || !journal.Old.Contains(name, StringComparer.OrdinalIgnoreCase)))
            {
                Rename(here, there);
            }
        }
        foreach (string name in Enumerable.Reverse(journal.Old))
        {
            string kept = Path.Combine(backupDirectory, name);
            if (Path.Exists(kept) && !Path.Exists(Path.Combine(directory, name)))
            {
                Rename(kept, Path.Combine(directory, name));
            }
        }
        if (journal.Old.FirstOrDefault(name => !Path.Exists(Path.Combine(directory, name))) is string missing)
        {
            throw new InvalidDataException($"{missing} of the old version could not be put back.");
        }
        UpdaterPrestage.TryDelete(paths.Journal);
        DeleteRepairFile(paths);
        // Only the copies of the settings are left in it.
        if (Directory.Exists(backupDirectory) && PrismProgram.EntriesIn(backupDirectory).Count == 0)
        {
            Directory.Delete(backupDirectory, recursive: true);
        }
    }

    private static void DeleteRepairFile(PrismUpdatePaths paths)
    {
        foreach (string name in RepairFileNames)
        {
            UpdaterPrestage.TryDelete(Path.Combine(paths.PrismDirectory, name));
        }
    }

    /// <summary>Deletes the old program's folder of a finished exchange: only one this updater made, directly in Prism's folder, with its record.</summary>
    public static bool DeleteBackup(PrismUpdatePaths paths, string backup)
    {
        string directory = Path.Combine(paths.PrismDirectory, Path.GetFileName(backup));
        if (!BackupPattern().IsMatch(backup) || !Directory.Exists(directory) || new DirectoryInfo(directory).LinkTarget is not null
            || !File.Exists(Path.Combine(directory, RecordName)))
        {
            return false;
        }
        Directory.Delete(directory, recursive: true);
        return true;
    }

    /// <summary>A virus scanner may hold a fresh file for a moment, so a refused rename is tried again for two seconds.</summary>
    private static void Rename(string source, string target)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(source))
                {
                    Directory.Move(source, target);
                }
                else
                {
                    File.Move(source, target);
                }
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < RenameTries
                && Path.Exists(source) && !Path.Exists(target))
            {
                Thread.Sleep(200);
            }
        }
    }

    [GeneratedRegex(@"\Abackup_[0-9]+\.[0-9]+\.[0-9]+-before-[0-9]+\.[0-9]+\.[0-9]+(-[0-9]{1,4})?\z")]
    private static partial Regex BackupPattern();
}

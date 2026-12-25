using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CobbleMusicUpdater;

// Updater 1.2.24 (Kewz, 2026-12-23: "I asked for true Vulkan on launch."): before the game starts the updater can lay
// one of two sets of mods. "standard" is the release as it always was. "true_vulkan" is the same release with some jars
// taken out and some put in. Both lists stand in the SIGNED manifest (rendererSets.true_vulkan), so they change per
// release without an updater release.
//
// Four small files carry the feature:
//   config/kewz-renderer.json                      the player's choice, written by the game
//   cobble-music-updater/capabilities.json         what this start offers, what is laid, what happened last; read by the game
//   cobble-music-updater/true-vulkan-trying.json   laid right before a start with true Vulkan; the game deletes it at the
//                                                  title screen, so finding it again means the game did not get that far
//   cobble-music-updater/renderer-state.json       which jars were moved; written only inside the journaled transaction
internal static class RendererNames
{
    public const string Standard = "standard";
    public const string TrueVulkan = "true_vulkan";
}

internal static class RendererText
{
    public const string GettingReady = "Getting true Vulkan ready";
    public const string GettingReadyDetail = "The normal version is kept, so you can always go back";
    public const string GoingBack = "Going back to the normal version";
    public const string GoingBackDetail = "Your worlds and settings stay as they are";
    public const string DidNotStart = "True Vulkan did not start last time, so the normal version is back.";
    public const string DidNotStartDetail = "You can choose it again in the video settings";
    public const string CouldNotLay = "True Vulkan could not be set up, so the normal version starts.";
    public const string CouldNotLayDetail = "It is tried again at the next start";
    public const string NeedsConnection = "True Vulkan needs the internet once, so the normal version starts.";
}

internal sealed class RendererSets
{
    // Other names are skipped, so a later release can carry a set this updater does not know.
    [JsonPropertyName(RendererNames.TrueVulkan)]
    public RendererSet? TrueVulkan { get; set; }
}

internal sealed class RendererSet
{
    // Managed jars of this release that leave mods/ while the set is laid.
    public List<ManifestFile> Remove { get; set; } = [];
    // Jars that are laid instead. They travel in this release's payload under RendererSetPolicy.PayloadPath.
    public List<ManifestFile> Add { get; set; } = [];
}

// Validation of the signed rendererSets section. The publisher refuses to sign a set that breaks one of these rules. Should
// one get through anyway, the whole set is dropped and the release goes on with its standard set: an extra must never keep
// anybody from playing, and a dropped set can never half-apply.
// No minimumUpdaterVersion is asked for: updaters before 1.2.24 skip the unknown section and keep laying the standard set,
// and the Linux updater reports itself as 1.2.22, so a higher floor would lock it out.
internal static class RendererSetPolicy
{
    private const int MaximumFiles = 200;
    // 7-Zip sorts a payload by path, so this root ends up last: beside the zip's own index, which the updater has to read
    // anyway when it fetches only the payload parts that hold these jars.
    internal const string PayloadRoot = "z-renderer-sets/" + RendererNames.TrueVulkan + "/";

    public static string PayloadPath(string path) => PayloadRoot + path;

    public static IEnumerable<ManifestFile> PayloadFiles(UpdateManifest manifest) =>
        manifest.RendererSets?.TrueVulkan is { Add: not null } set
            ? set.Add.Select(file => new ManifestFile { Path = PayloadPath(file.Path), Size = file.Size, Sha256 = file.Sha256 })
            : [];

    public static void DropUnlessSound(UpdateManifest manifest, IReadOnlyDictionary<string, ManifestFile> files)
    {
        try
        {
            Validate(manifest, files);
        }
        catch (InvalidDataException exception)
        {
            manifest.RendererSets = null;
            manifest.RendererSetProblem = exception.Message;
        }
    }

    public static void Validate(UpdateManifest manifest, IReadOnlyDictionary<string, ManifestFile> files)
    {
        RendererSet? set = manifest.RendererSets?.TrueVulkan;
        if (set is null)
        {
            return;
        }
        if (set.Remove is null || set.Add is null || set.Add.Count == 0
            || set.Remove.Count > MaximumFiles || set.Add.Count > MaximumFiles)
        {
            throw new InvalidDataException("Signed true_vulkan set has a missing, empty or oversized list.");
        }
        if (manifest.Payload is null)
        {
            throw new InvalidDataException("A release with a true_vulkan set must carry its files in the payload.");
        }
        Dictionary<string, ManifestFile> removed = ValidateList(set.Remove, "taken out");
        foreach (ManifestFile file in set.Remove)
        {
            if (!files.TryGetValue(file.Path, out ManifestFile? managed)
                || !string.Equals(managed.Path, file.Path, StringComparison.Ordinal)
                || !ManifestParser.SameFile(managed, file))
            {
                throw new InvalidDataException($"Signed true_vulkan set takes out a file that is not exactly this release's file: {file.Path}");
            }
        }
        ValidateList(set.Add, "put in");
        foreach (ManifestFile file in set.Add)
        {
            // The same name on both sides is fine when the standard jar leaves first and the bytes differ.
            if (files.TryGetValue(file.Path, out ManifestFile? managed)
                && (!removed.ContainsKey(file.Path) || ManifestParser.SameFile(managed, file)))
            {
                throw new InvalidDataException($"Signed true_vulkan set puts in a file the release already lays: {file.Path}");
            }
        }
    }

    private static Dictionary<string, ManifestFile> ValidateList(List<ManifestFile> entries, string what)
    {
        var result = new Dictionary<string, ManifestFile>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFile file in entries)
        {
            if (file is null)
            {
                throw new InvalidDataException("Signed true_vulkan set contains an empty entry.");
            }
            file.Path = PathSafety.NormalizeRelativePath(file.Path ?? "");
            ManifestParser.ValidateHash(file.Sha256, $"true_vulkan file {file.Path}");
            if (!PathSafety.IsLiteModPath(file.Path) || file.Size <= 0 || !result.TryAdd(file.Path, file))
            {
                throw new InvalidDataException($"Signed true_vulkan set has an unsafe or repeated file to be {what}: {file.Path}");
            }
        }
        return result;
    }
}

// What lies in mods/ now. Only ever changed inside the journaled transaction that moves the jars it describes.
internal sealed class RendererLedger
{
    public int SchemaVersion { get; set; } = 1;
    public string Active { get; set; } = RendererNames.Standard;
    public string Release { get; set; } = "";
    public List<ManifestFile> Removed { get; set; } = [];
    public List<ManifestFile> Added { get; set; } = [];

    [JsonIgnore]
    public bool IsTrueVulkan => Active == RendererNames.TrueVulkan;

    public bool Describes(RendererSet set) => SameFiles(Removed, set.Remove) && SameFiles(Added, set.Add);

    private static bool SameFiles(List<ManifestFile> left, List<ManifestFile> right) =>
        left.Count == right.Count && left.All(file => right.Any(other =>
            other.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase) && ManifestParser.SameFile(other, file)));
}

internal static class RendererLedgerStore
{
    // An unreadable record counts as "standard". The normal repair then puts the standard set together again: it takes
    // the jars back from the store and removes the exact true Vulkan jars it finds (UpdateEngine.Convergence.cs).
    public static RendererLedger Load(UpdaterPaths paths, Action<string> log)
    {
        string path = PathSafety.CombineUnder(paths.MinecraftDirectory, PathSafety.RendererLedgerPath);
        try
        {
            if (!File.Exists(path)) return new RendererLedger();
            if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("the file is unusually large");
            RendererLedger? ledger = JsonSerializer.Deserialize<RendererLedger>(File.ReadAllBytes(path), PerformanceLedgerStore.JsonOptions);
            if (ledger is null || !IsSound(ledger)) throw new InvalidDataException("the file has an unsupported format");
            return ledger;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            log($"The true Vulkan record ({PathSafety.RendererLedgerPath}) could not be read ({exception.Message}); the normal version is put together again if anything is missing.");
            return new RendererLedger();
        }
    }

    private static bool IsSound(RendererLedger ledger) =>
        ledger.SchemaVersion == 1
        && ledger.Active is RendererNames.Standard or RendererNames.TrueVulkan
        && ledger.Release is not null
        && IsSound(ledger.Removed) && IsSound(ledger.Added)
        && (ledger.IsTrueVulkan ? ledger.Added.Count > 0 : ledger.Removed.Count == 0 && ledger.Added.Count == 0);

    private static bool IsSound(List<ManifestFile> files)
    {
        if (files is null) return false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFile file in files)
        {
            if (file?.Path is null || file.Path.Contains('\\') || file.Path.Contains(':') || file.Path.Contains("..", StringComparison.Ordinal)
                || !PathSafety.IsLiteModPath(file.Path) || file.Size <= 0
                || file.Sha256 is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit) || !seen.Add(file.Path))
            {
                return false;
            }
        }
        return true;
    }

    public static byte[] Serialize(RendererLedger ledger) => JsonSerializer.SerializeToUtf8Bytes(ledger, PerformanceLedgerStore.JsonOptions);
}

internal static class RendererFiles
{
    // Jars that are not in mods/ right now, each named by its own SHA-256. Outside mods/, so the game never loads them.
    public const string StoreDirectory = "cobble-music-updater/renderer-store";

    public static string StorePath(string sha256) => StoreDirectory + "/" + sha256.ToLowerInvariant() + ".jar";

    public static string Now() => Format(DateTimeOffset.UtcNow);

    public static string Format(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    // Replaces a small file in one step, so the game never reads half of it.
    public static void WriteAtomic(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".new";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            output.Write(content);
            output.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public static byte[]? ReadSmall(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024) return null;
        byte[] bytes = File.ReadAllBytes(path);
        return bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes;
    }

    public static bool IsFileFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException
            or FormatException or NotSupportedException;
}

// config/kewz-renderer.json: {"renderer": "true_vulkan"} or {"renderer": "standard"}. The game writes it, the updater reads
// it before each start. Missing, unreadable or any other word means standard.
internal static class RendererChoice
{
    private const string Property = "renderer";
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static string PathFor(UpdaterPaths paths) => PathSafety.CombineUnder(paths.MinecraftDirectory, PathSafety.RendererChoicePath);

    public static bool WantsTrueVulkan(UpdaterPaths paths, Action<string> log)
    {
        try
        {
            byte[]? bytes = RendererFiles.ReadSmall(PathFor(paths));
            if (bytes is null) return false;
            using JsonDocument document = JsonDocument.Parse(bytes, Lenient);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(Property, out JsonElement value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString()!.Trim().Equals(RendererNames.TrueVulkan, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            log($"{PathSafety.RendererChoicePath} could not be read ({exception.GetType().Name}); the normal version is used.");
            return false;
        }
    }

    // 1.2.25 (Kewz, 2026-12-25: "I said true Vulkan default. From start for everyone."): any file counts as a choice, also a
    // broken one. Only a player without a file starts on true Vulkan by default.
    public static bool IsMade(UpdaterPaths paths) => File.Exists(PathFor(paths));

    // The same line the game writes. "by" says that nobody chose it by hand; the button in the game's settings takes it away.
    public static bool MakeDefault(UpdaterPaths paths, Action<string> log)
    {
        try
        {
            RendererFiles.WriteAtomic(PathFor(paths), Encoding.UTF8.GetBytes(DefaultLine));
            return true;
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            log($"{PathSafety.RendererChoicePath} could not be written ({exception.Message}); the normal version is used.");
            return false;
        }
    }

    internal const string DefaultLine = "{\"renderer\":\"true_vulkan\",\"by\":\"default\"}\n";

    // Chosen and offered, but not laid yet: that needs the signed lists and the jars, so it needs the release check.
    public static bool WaitsForConnection(UpdaterPaths paths) =>
        WantsTrueVulkan(paths, _ => { }) && !RendererLedgerStore.Load(paths, _ => { }).IsTrueVulkan
        && RendererCapabilities.Read(paths)?.RendererSets?.Contains(RendererNames.TrueVulkan) == true;

    // Only the one value changes; anything else the game keeps in the file stays.
    public static void SetStandard(UpdaterPaths paths, Action<string> log)
    {
        try
        {
            var content = new JsonObject();
            try
            {
                if (RendererFiles.ReadSmall(PathFor(paths)) is { } bytes
                    && JsonNode.Parse(bytes, documentOptions: Lenient) is JsonObject existing) content = existing;
            }
            catch (JsonException)
            {
            }
            content[Property] = RendererNames.Standard;
            RendererFiles.WriteAtomic(PathFor(paths), Encoding.UTF8.GetBytes(
                content.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"));
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            log($"{PathSafety.RendererChoicePath} could not be set to standard ({exception.Message}).");
        }
    }
}

internal sealed class RendererResult
{
    // "laid": true Vulkan was put in. "returned": the normal version was put back because it was chosen (or light mode is
    // on, or the release has no set). "went_back": true Vulkan did not reach the title screen. "failed": it could not be
    // put in, the normal version starts and it is tried again next time.
    public string What { get; set; } = "";
    public string At { get; set; } = "";

    public const string Laid = "laid";
    public const string Returned = "returned";
    public const string WentBack = "went_back";
    public const string Failed = "failed";
}

// cobble-music-updater/capabilities.json. The game shows its button only when rendererSets names the set.
internal sealed class RendererCapabilities
{
    public List<string> RendererSets { get; set; } = [];
    public string Active { get; set; } = RendererNames.Standard;
    public RendererResult? LastResult { get; set; }

    public const string FileName = "capabilities.json";

    public static string PathFor(UpdaterPaths paths) => Path.Combine(paths.InstallationDirectory, FileName);

    public static RendererCapabilities? Read(UpdaterPaths paths)
    {
        try
        {
            return RendererFiles.ReadSmall(PathFor(paths)) is { } bytes
                ? JsonSerializer.Deserialize<RendererCapabilities>(bytes, PerformanceLedgerStore.JsonOptions) : null;
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            return null;
        }
    }

    // offered: null keeps what the last checked start offered. what: null keeps the last result.
    public static void Write(UpdaterPaths paths, bool? offered, string active, string? what, Action<string> log)
    {
        try
        {
            RendererCapabilities? old = Read(paths);
            var next = new RendererCapabilities
            {
                RendererSets = offered ?? (old?.RendererSets is null || old.RendererSets.Contains(RendererNames.TrueVulkan)) ? [RendererNames.TrueVulkan] : [],
                Active = active,
                LastResult = what is null ? old?.LastResult : new RendererResult { What = what, At = RendererFiles.Now() }
            };
            byte[] content = JsonSerializer.SerializeToUtf8Bytes(next, PerformanceLedgerStore.JsonOptions);
            if (RendererFiles.ReadSmall(PathFor(paths)) is { } current && current.AsSpan().SequenceEqual(content)) return;
            RendererFiles.WriteAtomic(PathFor(paths), content);
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            log($"{FileName} could not be written ({exception.Message}).");
        }
    }
}

// cobble-music-updater/true-vulkan-trying.json.
internal sealed class RendererNote
{
    public string At { get; set; } = "";
    public int Attempt { get; set; } = 1;
    public string Release { get; set; } = "";

    public const string FileName = "true-vulkan-trying.json";
    // A game that ends without the title screen may have crashed or may have been closed while it loaded. Without a crash
    // file that says which, it gets one more try.
    public const int LastAttempt = 2;

    public static string PathFor(UpdaterPaths paths) => Path.Combine(paths.InstallationDirectory, FileName);

    public static RendererNote? Read(UpdaterPaths paths)
    {
        string path = PathFor(paths);
        try
        {
            if (!File.Exists(path)) return null;
            RendererNote? note = null;
            try
            {
                note = RendererFiles.ReadSmall(path) is { } bytes
                    ? JsonSerializer.Deserialize<RendererNote>(bytes, PerformanceLedgerStore.JsonOptions) : null;
            }
            catch (JsonException)
            {
            }
            note ??= new RendererNote();
            note.Attempt = Math.Max(1, note.Attempt);
            if (!DateTimeOffset.TryParse(note.At, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
                note.At = RendererFiles.Format(File.GetLastWriteTimeUtc(path));
            return note;
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            return null;
        }
    }

    public static void Delete(UpdaterPaths paths, Action<string> log)
    {
        try
        {
            if (File.Exists(PathFor(paths))) File.Delete(PathFor(paths));
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            log($"{FileName} could not be deleted ({exception.Message}).");
        }
    }

    // Asked only while true Vulkan is laid. The second value says why, for the log; it is empty when there is no note.
    public static (bool GoBack, string Why) Judge(UpdaterPaths paths)
    {
        if (Read(paths) is not { } note) return (false, "");
        DateTime since = DateTimeOffset.Parse(note.At, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime;
        if (GameCrash.Since(paths.MinecraftDirectory, since) is { } crash)
            return (true, $"the last start (attempt {note.Attempt}, {note.At}) did not reach the title screen and left {crash}; going back to the normal version");
        if (note.Attempt >= LastAttempt)
            return (true, $"start number {note.Attempt} in a row ({note.At}) did not reach the title screen; going back to the normal version");
        return (false, $"the last start ({note.At}) did not reach the title screen. There is no crash file, so the game may have been closed while it loaded; it gets one more try");
    }

    // The very last step before the game starts, so a start that never happens is not counted.
    public static void WriteBeforeStart(UpdaterPaths paths, Action<string> log)
    {
        RendererLedger ledger = RendererLedgerStore.Load(paths, log);
        if (!ledger.IsTrueVulkan)
        {
            Delete(paths, log);
            return;
        }
        var note = new RendererNote { At = RendererFiles.Now(), Attempt = (Read(paths)?.Attempt ?? 0) + 1, Release = ledger.Release };
        RendererFiles.WriteAtomic(PathFor(paths), JsonSerializer.SerializeToUtf8Bytes(note, PerformanceLedgerStore.JsonOptions));
        log($"True Vulkan: starting (attempt {note.Attempt}, release {note.Release}).");
    }

    public static void WriteBeforeStart(CommandLine options, Action<string> log)
    {
        if (!options.PrismPrelaunch || options.CheckOnly) return;
        try
        {
            WriteBeforeStart(LocalStateStore.ResolvePaths(options.InstanceDirectory, options.MinecraftDirectory), log);
        }
        catch (Exception exception)
        {
            log($"True Vulkan: the note for this start could not be written ({exception.GetType().Name}: {exception.Message}).");
        }
    }
}

// Files a crashed game leaves behind: Minecraft's own report, or Java's when the graphics driver took it down.
internal static class GameCrash
{
    public static string? Since(string minecraftDirectory, DateTime utc)
    {
        try
        {
            string reports = Path.Combine(minecraftDirectory, "crash-reports");
            return (Directory.Exists(reports) ? Directory.EnumerateFiles(reports, "*.txt") : [])
                .Concat(Directory.EnumerateFiles(minecraftDirectory, "hs_err_pid*.log"))
                .Where(path => File.GetLastWriteTimeUtc(path) > utc)
                .Select(Path.GetFileName)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

// Keeps one sentence for the end of the run: every later "finished" text of this start shows it, a little longer.
internal sealed class ClosingSentenceProgress(IProgress<UpdateProgress>? inner) : IProgress<UpdateProgress>
{
    public const int ReadingMilliseconds = 6000;

    public string? Sentence { get; private set; }
    private string _detail = "";

    public void Say(string sentence, string detail)
    {
        Sentence = sentence;
        _detail = detail;
    }

    public void Report(UpdateProgress value) => inner?.Report(
        Sentence is { } sentence && value.Phase is UpdatePhase.Complete or UpdatePhase.Fallback
            ? value with { Message = sentence, Detail = _detail, DwellMilliseconds = ReadingMilliseconds }
            : value);
}

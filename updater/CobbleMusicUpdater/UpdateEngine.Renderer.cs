using System.IO.Compression;
using System.Security.Cryptography;

namespace CobbleMusicUpdater;

// Updater 1.2.24: lays the standard set or true Vulkan (RendererSets.cs has the data and the small files).
//
// It stands on the lite-mode machinery: the same journal, the same journaled moves, the same rule that a file counts only
// with its exact signed bytes. What lite does not have, and this file adds: jars that come IN, a store for both sides,
// a source for them, and the way back when the game did not start.
//
// Order of one start:
//   1. LeaveTrueVulkanBeforeCheckAsync  before the release check, from the store alone, so the way back needs no internet
//   2. PrepareRendererPlan              what this release offers and what the player chose, in the full pack and in light mode
//                                       alike (1.2.27; until 1.2.26 light mode won and there was no true Vulkan in it)
//   3. true Vulkan leaves first when it is not wanted any more or the lists changed, so the normal update below always
//      works on the plain standard set, and a power cut finds either one whole set or the other
//   4. normal convergence               while true Vulkan stays, its jars are left alone and the moved ones are not missing
//   5. ApplyRendererPlanAsync           lays (or repairs) true Vulkan in one transaction; any error ends with standard
// Light mode is laid between 4 and 5 and taken back there too, each in a transaction of its own: its mods and those of true
// Vulkan are different jars. Should a release ever name one jar in both lists, the copy light mode has switched off counts.
internal sealed partial class UpdateEngine
{
    private sealed class RendererPlan
    {
        public required RendererLedger Ledger { get; init; }
        // The release's set, and whether this start offers it.
        public RendererSet? Set { get; init; }
        public bool Offered { get; init; }
        public bool Wanted { get; init; }
        // True Vulkan lies in mods/ and the release still wants exactly these jars.
        public bool Stays { get; init; }
        public bool DidNotStart { get; init; }

        public bool Leaves => Ledger.IsTrueVulkan && !Stays;
    }

    private RendererPlan? _rendererPlan;

    // Tests only: called at every step of a move, so a test can stop the run there like a power cut would.
    internal static Action<string>? RendererStepForTests { get; set; }

    private bool IsOutForTrueVulkan(string path) =>
        _rendererPlan is { Stays: true, Set: { } set } && set.Remove.Any(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    private bool IsLaidForTrueVulkan(string path) =>
        _rendererPlan is { Stays: true, Set: { } set } && set.Add.Any(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    // What the game asks of a card before it offers true Vulkan (kewz-video-presets: 5,500 MB). Everything else a card must
    // be able to do only the game can ask; a card that fails goes back to the normal version by itself (RendererNote).
    private const long TrueVulkanCardBytes = 5500L * 1024 * 1024;
    private static readonly string[] CardMakers = ["ven_10de", "ven_1002", "ven_8086"];

    // 1.2.25 (Kewz, 2026-12-25: "I said true Vulkan default. From start for everyone."): the player never chose, no try went
    // wrong, the Ultimate look (it needs OpenGL) is not on, and the best real card has enough memory.
    private bool StartsOnTrueVulkan()
    {
        if (RendererChoice.IsMade(_paths)) return false;
        if (RendererCapabilities.Read(_paths)?.LastResult?.What == RendererResult.WentBack) return false;
        if (PlaysUltimate())
        {
            _log("True Vulkan is the default, but the Ultimate look is on and needs OpenGL, so the normal version stays.");
            return false;
        }
        GpuAdapterInfo? best;
        try
        {
            best = (_performanceEnvironment.ReadGpus() ?? [])
                .Where(gpu => gpu.Present != false && CardMakers.Any(maker =>
                    (gpu.DeviceId + " " + gpu.HardwareId).Contains(maker, StringComparison.OrdinalIgnoreCase)))
                .MaxBy(gpu => gpu.MemoryBytes);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log($"True Vulkan is the default, but the graphics card could not be read ({exception.GetType().Name}); the normal version is used.");
            return false;
        }
        bool enough = best is not null && best.MemoryBytes >= TrueVulkanCardBytes;
        _log($"True Vulkan is the default: {(best is null ? "no graphics card was found" : $"{best.Name}, {best.MemoryBytes / (1024 * 1024)} MB")}, "
            + (enough ? "so this start gets it." : $"but it needs {TrueVulkanCardBytes / (1024 * 1024)} MB, so the normal version is used."));
        return enough;
    }

    private bool PlaysUltimate()
    {
        try
        {
            return RendererFiles.ReadSmall(SafeLocal("config/iris.properties")) is { } bytes
                && System.Text.Encoding.UTF8.GetString(bytes).Split('\n').Any(line =>
                    line.StartsWith("shaderPack=", StringComparison.Ordinal) && line.Contains("Iteration RP", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception exception) when (RendererFiles.IsFileFailure(exception))
        {
            return false;
        }
    }

    private RendererPlan PrepareRendererPlan(UpdateManifest target, bool checkOnly)
    {
        RendererLedger ledger = RendererLedgerStore.Load(_paths, _log);
        RendererSet? set = target.RendererSets?.TrueVulkan;
        // 1.2.27 (Kewz, 2026-12-25: "my friend has a 3050 and true vulkan isnt avaiable"): light mode has no say in this any more.
        bool chosen = RendererChoice.WantsTrueVulkan(_paths, _log)
            || !checkOnly && set is not null && StartsOnTrueVulkan() && RendererChoice.MakeDefault(_paths, _log);
        bool didNotStart = false;
        if (ledger.IsTrueVulkan)
        {
            (didNotStart, string why) = RendererNote.Judge(_paths);
            if (didNotStart) _log($"True Vulkan: {why}.");
        }
        if (target.RendererSetProblem is { } problem) _log($"True Vulkan: the lists of release {target.Version} cannot be used ({problem}).");
        if (chosen && set is null) _log("True Vulkan is chosen, but this release has only its normal version.");
        bool wanted = set is not null && chosen && !didNotStart;
        return new RendererPlan
        {
            Ledger = ledger,
            Set = set,
            Offered = set is not null,
            Wanted = wanted,
            Stays = wanted && ledger.IsTrueVulkan && ledger.Describes(set!),
            DidNotStart = didNotStart
        };
    }

    // Runs before the release check. The way back (chosen, or because the game did not get to its title screen) only needs
    // the store, so it also works without internet. Never stops a start.
    internal async Task LeaveTrueVulkanBeforeCheckAsync(CancellationToken token)
    {
        RendererLedger ledger = RendererLedgerStore.Load(_paths, _log);
        if (!ledger.IsTrueVulkan) return;
        (bool didNotStart, string why) = RendererNote.Judge(_paths);
        if (why.Length > 0) _log($"True Vulkan: {why}.");
        if (!didNotStart && RendererChoice.WantsTrueVulkan(_paths, _log)) return;
        try
        {
            if (await PutStandardBackAsync(ledger, token)) FinishLeaving(didNotStart);
        }
        catch (Exception exception) when (IsRendererFailure(exception, token))
        {
            _log($"Going back to the normal version could not finish ({exception.Message}); every change was undone and it is tried again after the release check.");
        }
    }

    // Everything that can go wrong with files or the network. A failed crash recovery and the player's X always pass through.
    private static bool IsRendererFailure(Exception exception, CancellationToken token) =>
        !token.IsCancellationRequested && exception is not TransactionRecoveryException
        && (exception is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException
            or NotSupportedException or System.Text.Json.JsonException || Program.IsExpectedNetworkFailure(exception));

    // First step of a checked start that leaves true Vulkan. False: the store is incomplete and the normal repair, which runs
    // next, puts the standard set together in its own transaction.
    private async Task<bool> LeaveTrueVulkanAsync(CancellationToken token)
    {
        RendererPlan plan = _rendererPlan!;
        try
        {
            return await PutStandardBackAsync(plan.Ledger, token);
        }
        catch (Exception exception) when (IsRendererFailure(exception, token))
        {
            if (plan.Set is null || !plan.Ledger.Describes(plan.Set))
            {
                _log($"Going back to the normal version could not finish ({exception.Message}); the normal repair tries it.");
                return false;
            }
            // For example a jar that a game still holds open. True Vulkan is whole and the change was undone, so this start
            // keeps it and the next one tries again.
            _log($"Going back to the normal version could not finish ({exception.Message}); this start keeps true Vulkan and the next one tries again.");
            _rendererPlan = new RendererPlan { Ledger = plan.Ledger, Set = plan.Set, Offered = plan.Offered, Stays = true };
            return true;
        }
    }

    private async Task FinishRendererRepairAsync(bool repairBroughtStandard, CancellationToken token)
    {
        RendererPlan plan = _rendererPlan!;
        if (repairBroughtStandard)
        {
            await CommitRendererAsync(new PerformanceTransaction { Message = RendererText.GoingBack, Detail = RendererText.GoingBackDetail },
                new RendererLedger(), token);
        }
        if (plan.Leaves && !plan.Wanted) FinishLeaving(plan.DidNotStart);
    }

    private void FinishLeaving(bool didNotStart)
    {
        if (didNotStart)
        {
            // Before the note goes: should the PC stop here, the choice already says standard.
            RendererChoice.SetStandard(_paths, _log);
            SayAtTheEnd(RendererText.DidNotStart, RendererText.DidNotStartDetail);
        }
        RendererNote.Delete(_paths, _log);
        RendererCapabilities.Write(_paths, offered: null, RendererNames.Standard,
            didNotStart ? RendererResult.WentBack : RendererResult.Returned, _log);
    }

    private void SayAtTheEnd(string sentence, string detail) => (_progress as ClosingSentenceProgress)?.Say(sentence, detail);

    // ---- the store --------------------------------------------------------------------------------------------

    private string StoreLocal(ManifestFile file) => SafeLocal(RendererFiles.StorePath(file.Sha256));

    private Task<bool> InStoreAsync(ManifestFile file, CancellationToken token) =>
        MatchesExactAsync(StoreLocal(file), file.Size, file.Sha256, token);

    private async Task PutInStoreAsync(ManifestFile file, string source, CancellationToken token)
    {
        if (await InStoreAsync(file, token)) return;
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        await PutInStoreAsync(file, input, token);
    }

    // Named by content and checked before it gets its name, so whatever has a name in the store is whole.
    private async Task PutInStoreAsync(ManifestFile file, Stream input, CancellationToken token)
    {
        string destination = StoreLocal(file);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = destination + ".new";
        await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await input.CopyToAsync(output, 1024 * 1024, token);
            output.Flush(flushToDisk: true);
        }
        try
        {
            await VerifyFileAsync(temporary, file.Size, file.Sha256, file.Path, token);
        }
        catch (InvalidDataException)
        {
            File.Delete(temporary);
            throw;
        }
        File.Move(temporary, destination, overwrite: true);
    }

    // Keeps what a later switch or repair can use without a download; everything else goes.
    private void CleanRendererStore(RendererSet? set)
    {
        string directory = SafeLocal(RendererFiles.StoreDirectory);
        try
        {
            if (!Directory.Exists(directory)) return;
            RendererLedger ledger = RendererLedgerStore.Load(_paths, _log);
            var keep = ledger.Removed.Concat(ledger.Added).Concat(set?.Add ?? [])
                .Select(file => Path.GetFileName(RendererFiles.StorePath(file.Sha256))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.GetFiles(directory))
                if (!keep.Contains(Path.GetFileName(path))) File.Delete(path);
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log($"Old true Vulkan files could not be cleared away ({exception.Message}); that is tried again next time.");
        }
    }

    // ---- moves -----------------------------------------------------------------------------------------------------

    private async Task TakeOutAsync(PerformanceTransaction transaction, ManifestFile expected, CancellationToken token)
    {
        string local = SafeLocal(expected.Path);
        long size = new FileInfo(local).Length;
        string hash = await PathSafety.Sha256Async(local, token);
        if (size != expected.Size || !PathSafety.IsExpectedHash(hash, expected.Sha256))
        {
            transaction.KeepBackup = true;
            _log($"True Vulkan: {expected.Path} is not the pack's own file; it is kept in the recovery backup.");
        }
        await DeletePerformanceFileAsync(transaction, expected.Path, size, hash, token);
        RendererStepForTests?.Invoke("out:" + expected.Path);
    }

    private async Task PutInAsync(PerformanceTransaction transaction, ManifestFile file, CancellationToken token)
    {
        await CreatePerformanceCopyAsync(transaction, file.Path, StoreLocal(file), file.Size, file.Sha256, token);
        RendererStepForTests?.Invoke("in:" + file.Path);
    }

    private async Task CommitRendererAsync(PerformanceTransaction transaction, RendererLedger ledger, CancellationToken token)
    {
        byte[] bytes = RendererLedgerStore.Serialize(ledger);
        string local = SafeLocal(PathSafety.RendererLedgerPath);
        if (!File.Exists(local))
        {
            await CreatePerformanceFileAsync(transaction, PathSafety.RendererLedgerPath, bytes, token);
        }
        else
        {
            byte[] current = await File.ReadAllBytesAsync(local, token);
            if (!current.AsSpan().SequenceEqual(bytes))
                await ReplacePerformanceBytesAsync(transaction, PathSafety.RendererLedgerPath, current, bytes, token);
        }
        if (transaction.Journal is null) return;
        transaction.Journal.Phase = "filesApplied";
        await TransactionStore.SaveAsync(_paths, transaction.Journal, token);
        RendererStepForTests?.Invoke("files-applied");
        File.Delete(TransactionStore.JournalPath(_paths));
        if (transaction.KeepBackup) _log($"Previous files retained for recovery: {transaction.BackupDirectory}");
        else TryDeleteDirectory(Path.GetDirectoryName(transaction.BackupDirectory)!);
        TryDeleteDirectory(transaction.StagingDirectory);
        RendererStepForTests?.Invoke("committed");
    }

    private async Task UndoRendererAsync(PerformanceTransaction transaction)
    {
        if (transaction.Journal is null || LeaveJournalOnFailureForTests) return;
        await TransactionStore.RecoverIfNeededAsync(_paths, BuildInfo.SupportedRoots, _log);
        TryDeleteDirectory(transaction.StagingDirectory);
    }

    // True Vulkan leaves mods/ and the standard jars come back out of the store, in one transaction. False (and nothing
    // changed) when the store no longer holds every standard jar: then the normal repair has to put the set together.
    private async Task<bool> PutStandardBackAsync(RendererLedger ledger, CancellationToken token)
    {
        foreach (ManifestFile file in ledger.Removed)
        {
            if (await MatchesExactAsync(SafeLocal(file.Path), file.Size, file.Sha256, token) || await InStoreAsync(file, token)) continue;
            _log($"True Vulkan: the kept copy of {file.Path} is missing or damaged, so the normal repair brings the normal version back.");
            return false;
        }
        var transaction = new PerformanceTransaction { Message = RendererText.GoingBack, Detail = RendererText.GoingBackDetail };
        try
        {
            foreach (ManifestFile file in ledger.Added)
            {
                if (File.Exists(SafeLocal(file.Path))) await TakeOutAsync(transaction, file, token);
            }
            foreach (ManifestFile file in ledger.Removed)
            {
                string local = SafeLocal(file.Path);
                if (await MatchesExactAsync(local, file.Size, file.Sha256, token)) continue;
                if (File.Exists(local)) await TakeOutAsync(transaction, file, token);
                await PutInAsync(transaction, file, token);
            }
            await CommitRendererAsync(transaction, new RendererLedger(), token);
        }
        catch
        {
            await UndoRendererAsync(transaction);
            throw;
        }
        _log($"True Vulkan: the normal version is back ({ledger.Removed.Count} mods in, {ledger.Added.Count} out).");
        // "active" always names what lies in mods/, also when the rest of this run does not get through.
        RendererCapabilities.Write(_paths, offered: null, RendererNames.Standard, what: null, _log);
        return true;
    }

    // Lays the set, or repairs it when it is laid already. Returns false when nothing had to change.
    private async Task<bool> LayTrueVulkanAsync(RendererPlan plan, string release, IReadOnlyList<RemoteRelease> catalog, CancellationToken token)
    {
        RendererSet set = plan.Set!;
        var wrong = new List<string>();
        foreach (ManifestFile file in set.Add)
            if (!await MatchesExactAsync(SafeLocal(file.Path), file.Size, file.Sha256, token)) wrong.Add(file.Path);
        wrong.AddRange(set.Remove.Where(file => File.Exists(SafeLocal(file.Path)) && !SharesName(set, file)).Select(file => file.Path));
        if (plan.Stays && wrong.Count == 0 && plan.Ledger.Release == release) return false;
        if (plan.Stays && wrong.Count > 0) _log($"True Vulkan: repairing {string.Join(", ", wrong)}.");
        if (!plan.Stays || wrong.Count > 0)
            _progress?.Report(new UpdateProgress(UpdatePhase.Applying, RendererText.GettingReady) { Detail = RendererText.GettingReadyDetail });

        if (!plan.Stays)
            AssertAvailableSpace(_paths.MinecraftDirectory, set.Remove.Concat(set.Add).Sum(file => file.Size) * 2 + DiskReserveBytes, "true Vulkan");
        // Everything the way in and the way back need lies checked in the store before the first jar leaves mods/.
        foreach (ManifestFile file in set.Remove)
        {
            if (await InStoreAsync(file, token)) continue;
            string local = SafeLocal(file.Path);
            if (await MatchesExactAsync(local, file.Size, file.Sha256, token)) await PutInStoreAsync(file, local, token);
            else if (!File.Exists(local) && await MatchesExactAsync(local + ".disabled", file.Size, file.Sha256, token))
                await PutInStoreAsync(file, local + ".disabled", token); // switched off by light mode: out of the way already
            else if (!plan.Stays) throw new InvalidDataException($"{file.Path} is not in mods as this release has it");
        }
        await FetchRendererFilesAsync(set, catalog, token);

        var transaction = new PerformanceTransaction { Message = RendererText.GettingReady, Detail = RendererText.GettingReadyDetail };
        try
        {
            foreach (ManifestFile file in set.Remove)
            {
                string local = SafeLocal(file.Path);
                if (!File.Exists(local)) continue;
                if (set.Add.FirstOrDefault(added => added.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase)) is { } added
                    && await MatchesExactAsync(local, added.Size, added.Sha256, token)) continue;
                await TakeOutAsync(transaction, file, token);
            }
            foreach (ManifestFile file in set.Add)
            {
                string local = SafeLocal(file.Path);
                if (await MatchesExactAsync(local, file.Size, file.Sha256, token)) continue;
                if (File.Exists(local)) await TakeOutAsync(transaction, file, token);
                await PutInAsync(transaction, file, token);
            }
            await CommitRendererAsync(transaction, new RendererLedger
            {
                Active = RendererNames.TrueVulkan,
                Release = release,
                Removed = set.Remove,
                Added = set.Add
            }, token);
        }
        catch
        {
            await UndoRendererAsync(transaction);
            throw;
        }
        if (!plan.Stays) _log($"True Vulkan: laid for release {release} ({set.Remove.Count} mods out, {set.Add.Count} in).");
        return true;
    }

    private static bool SharesName(RendererSet set, ManifestFile file) =>
        set.Add.Any(added => added.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase));

    // ---- where the jars of the set come from --------------------------------------------------------------------------

    private string PayloadFolder(RemoteRelease release) => Path.Combine(_paths.LocalDataDirectory, "staging", release.ManifestSha256);

    private static List<ManifestFile> CarriedBy(RemoteRelease release, IEnumerable<ManifestFile> files) =>
        release.Manifest is { Payload: not null, RendererSets.TrueVulkan: { } set }
            ? files.Where(file => set.Add.Any(carried => carried.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase)
                && ManifestParser.SameFile(carried, file))).ToList()
            : [];

    // The store first, then a payload this PC already downloaded, then the few payload parts that hold them.
    private async Task FetchRendererFilesAsync(RendererSet set, IReadOnlyList<RemoteRelease> catalog, CancellationToken token)
    {
        var missing = new List<ManifestFile>();
        foreach (ManifestFile file in set.Add)
        {
            if (await InStoreAsync(file, token)) continue;
            string local = SafeLocal(file.Path);
            if (await MatchesExactAsync(local, file.Size, file.Sha256, token)) await PutInStoreAsync(file, local, token);
            else missing.Add(file);
        }
        foreach (RemoteRelease release in catalog.OrderByDescending(release => Version.Parse(release.Manifest.Version)))
        {
            List<ManifestFile> here = CarriedBy(release, missing);
            string archive = Path.Combine(PayloadFolder(release), "payload.zip");
            if (here.Count == 0 || !File.Exists(archive)) continue;
            try
            {
                using var payload = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
                await TakeFromPayloadAsync(payload, here, token);
                missing.RemoveAll(here.Contains);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                _log($"True Vulkan: the kept payload of {release.Manifest.Version} cannot be used ({exception.Message}).");
            }
        }
        while (missing.Count > 0)
        {
            RemoteRelease origin = catalog.Where(release => CarriedBy(release, missing).Count > 0)
                .OrderByDescending(release => CarriedBy(release, missing).Count)
                .ThenBy(release => release.Manifest.Payload!.Size).FirstOrDefault()
                ?? throw (OnlyNewest ? new WholeCatalogNeededException() : new InvalidDataException($"No published release carries {missing[0].Path}"));
            List<ManifestFile> files = CarriedBy(origin, missing);
            await DownloadRendererFilesAsync(origin, files, token);
            missing.RemoveAll(files.Contains);
        }
    }

    private async Task DownloadRendererFilesAsync(RemoteRelease origin, List<ManifestFile> files, CancellationToken token)
    {
        // 1.2.30: the jars alone when that is less than the parts around them.
        Directory.CreateDirectory(_paths.LocalDataDirectory);
        using (var ranges = new ReleaseClient(TimeSpan.FromSeconds(_configuration.NetworkTimeoutSeconds)))
        {
            AttachDownloadDiagnostics(ranges);
            RangePlan? plan = await PlanRangesAsync(ranges, origin, files.Select(file => (RendererSetPolicy.PayloadPath(file.Path), file)).ToList(), token);
            if (plan is not null && await TakeByRangesAsync(ranges, plan, (file, input) => PutInStoreAsync(file, input, token),
                    (done, network) => Report(new UpdateProgress(UpdatePhase.Downloading, RendererText.GettingReady, done, plan.Total, NetworkBytes: network)), token)) return;
        }
        string parts = Path.Combine(PayloadFolder(origin), "parts");
        Directory.CreateDirectory(_paths.LocalDataDirectory);
        PathSafety.AssertNoReparsePointsOnTargetPath(_paths.LocalDataDirectory, Path.Combine(parts, "part"));
        Directory.CreateDirectory(parts);
        var fetched = new List<string>();
        long doneBytes = 0, doneNetwork = 0;
        using var client = new ReleaseClient(TimeSpan.FromSeconds(_configuration.NetworkTimeoutSeconds));
        AttachDownloadDiagnostics(client);

        string Fetch(PayloadPart part)
        {
            token.ThrowIfCancellationRequested();
            AssertAvailableSpace(parts, part.Size + DiskReserveBytes, "true Vulkan");
            _log($"True Vulkan: getting {origin.Manifest.Version}/{part.Name} ({part.Size / (1024 * 1024)} MiB)...");
            string path = Path.Combine(parts, part.Name);
            long network = DownloadVerifiedPartAsync(client, origin.AssetUrls[part.Name], part, path,
                progress => Report(new UpdateProgress(UpdatePhase.Downloading, RendererText.GettingReady,
                    doneBytes + progress.DownloadedBytes, doneBytes + part.Size, NetworkBytes: doneNetwork + progress.NetworkBytes)),
                token).GetAwaiter().GetResult();
            doneBytes += part.Size;
            doneNetwork += network;
            fetched.Add(path);
            return path;
        }

        // The zip is read through its parts; only a part that something reads is downloaded. On a thread of its own, because
        // the zip reader asks for the bytes synchronously.
        await Task.Run(async () =>
        {
            using var payload = new PayloadPartStream(origin.Manifest.Payload!.Parts, Fetch);
            await TakeFromPayloadAsync(payload, files, token);
        }, token);
        // A failed run keeps its parts and resumes; a finished one does not leave hundreds of megabytes behind.
        foreach (string path in fetched)
        {
            try { File.Delete(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task TakeFromPayloadAsync(Stream payload, IReadOnlyList<ManifestFile> files, CancellationToken token)
    {
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read, leaveOpen: true);
        foreach (ManifestFile file in files)
        {
            token.ThrowIfCancellationRequested();
            string name = RendererSetPolicy.PayloadPath(file.Path);
            ZipArchiveEntry[] entries = zip.Entries.Where(entry => entry.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 1 || entries[0].Length != file.Size)
                throw new InvalidDataException($"the payload has no exact {name}");
            using Stream input = entries[0].Open();
            await PutInStoreAsync(file, input, token);
        }
    }

    // ---- hooks of the normal convergence --------------------------------------------------------------------------------

    // Standard jars the release needs and the store still has: no download for them.
    private async Task<List<ManifestFile>> StageFromStoreAsync(IEnumerable<ManifestFile> needed, string incoming, CancellationToken token)
    {
        var staged = new List<ManifestFile>();
        if (!Directory.Exists(SafeLocal(RendererFiles.StoreDirectory))) return staged;
        foreach (ManifestFile file in needed)
        {
            if (!PathSafety.IsLiteModPath(file.Path) || !await InStoreAsync(file, token)) continue;
            string destination = PathSafety.CombineUnder(incoming, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(StoreLocal(file), destination, overwrite: true);
            await VerifyFileAsync(destination, file.Size, file.Sha256, file.Path, token);
            staged.Add(file);
        }
        return staged;
    }

    // Jars of true Vulkan that must not stay in mods/ beside the standard set: those this PC's record names, whatever their
    // bytes are, and exact copies of any published set (a lost record, a copied folder).
    private async Task<List<LegacyCleanupFile>> FindLeftRendererFilesAsync(IReadOnlyList<RemoteRelease> catalog, UpdateManifest target,
        CancellationToken token)
    {
        var result = new List<LegacyCleanupFile>();
        if (_rendererPlan is null or { Stays: true }) return result;
        var shipped = target.Files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<ManifestFile> recorded = _rendererPlan.Leaves ? RendererLedgerStore.Load(_paths, _log).Added : [];
        foreach (ManifestFile file in recorded.Concat(catalog.SelectMany(release => release.Manifest.RendererSets?.TrueVulkan?.Add ?? [])))
        {
            if (shipped.Contains(file.Path) || result.Any(known => known.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase))) continue;
            string local = SafeLocal(file.Path);
            if (!File.Exists(local)) continue;
            long size = new FileInfo(local).Length;
            string hash = await PathSafety.Sha256Async(local, token);
            if (!recorded.Contains(file) && (size != file.Size || !PathSafety.IsExpectedHash(hash, file.Sha256))) continue;
            _log($"True Vulkan: {file.Path} does not belong beside the normal version and is taken out.");
            result.Add(new LegacyCleanupFile { Path = file.Path, Size = size, Sha256 = hash });
        }
        return result;
    }

    // ---- the last step ------------------------------------------------------------------------------------------------

    private async Task ApplyRendererPlanAsync(IReadOnlyList<RemoteRelease> catalog, RemoteRelease latest, CancellationToken token)
    {
        RendererPlan plan = _rendererPlan!;
        string? result = null;
        if (plan.Wanted)
        {
            try
            {
                if (await LayTrueVulkanAsync(plan, latest.Manifest.Version, catalog, token) && !plan.Stays)
                {
                    result = RendererResult.Laid;
                    RendererNote.Delete(_paths, _log); // these jars have not been tried yet
                }
            }
            catch (Exception exception) when (IsRendererFailure(exception, token))
            {
                _log($"True Vulkan could not be laid ({exception.Message}); the normal version starts and it is tried again next time.");
                await EndWithStandardAsync(catalog, latest, token);
                result = RendererResult.Failed;
                SayAtTheEnd(RendererText.CouldNotLay, RendererText.CouldNotLayDetail);
            }
        }
        CleanRendererStore(plan.Set);
        // A pack that never had a second set gets no new file.
        if (plan.Set is not null || File.Exists(RendererCapabilities.PathFor(_paths)))
            RendererCapabilities.Write(_paths, plan.Offered, RendererLedgerStore.Load(_paths, _log).Active, result, _log);
    }

    // The failed change is undone already. When true Vulkan was laid before (its repair failed), the standard set comes back:
    // out of the store, or else through the normal repair.
    private async Task EndWithStandardAsync(IReadOnlyList<RemoteRelease> catalog, RemoteRelease latest, CancellationToken token)
    {
        RendererLedger ledger = RendererLedgerStore.Load(_paths, _log);
        if (!ledger.IsTrueVulkan) return;
        try
        {
            if (await PutStandardBackAsync(ledger, token)) return;
        }
        catch (Exception exception) when (IsRendererFailure(exception, token))
        {
            _log($"The kept normal version could not be put back ({exception.Message}); the normal repair does it.");
        }
        _rendererPlan = new RendererPlan { Ledger = ledger, Set = _rendererPlan!.Set, Offered = _rendererPlan.Offered, Wanted = true };
        await ConvergeFilesAsync(catalog, latest, latest.Manifest, LocalStateStore.LoadState(_paths), checkOnly: false, token);
        await FinishRendererRepairAsync(repairBroughtStandard: true, token);
    }
}

// A release payload as one stream over its parts. A part is fetched, and checked against its signed hash, when something
// reads from it for the first time; the parts nobody reads are never downloaded.
internal sealed class PayloadPartStream : Stream
{
    private readonly IReadOnlyList<PayloadPart> _parts;
    private readonly Func<PayloadPart, string> _fetch;
    private readonly FileStream?[] _open;
    private readonly long _length;
    private long _position;

    public PayloadPartStream(IReadOnlyList<PayloadPart> parts, Func<PayloadPart, string> fetch)
    {
        _parts = parts;
        _fetch = fetch;
        _open = new FileStream?[parts.Count];
        _length = parts.Sum(part => part.Size);
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new IOException("Seek before the start of the payload.");
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length == 0 || _position >= _length) return 0;
        long start = 0;
        int index = 0;
        while (_position >= start + _parts[index].Size) start += _parts[index++].Size;
        FileStream part = _open[index] ??= new FileStream(_fetch(_parts[index]), FileMode.Open, FileAccess.Read, FileShare.Read);
        long within = _position - start;
        part.Position = within;
        int read = part.Read(buffer[..(int)Math.Min(buffer.Length, _parts[index].Size - within)]);
        if (read == 0) throw new EndOfStreamException($"{_parts[index].Name} is shorter than its signed size.");
        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = offset + origin switch
    {
        SeekOrigin.Begin => 0L,
        SeekOrigin.Current => _position,
        _ => _length
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            foreach (FileStream? part in _open) part?.Dispose();
        base.Dispose(disposing);
    }
}

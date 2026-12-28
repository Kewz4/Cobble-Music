using System.IO.Compression;
using System.Text.Json;

namespace CobbleMusicUpdater;

internal sealed partial class UpdateEngine
{
    // Packed Packs itself saves these files on profile changes/menu close.
    // Deliver each signed revision once, then tolerate its runtime serialization.
    private static bool IsOfficialPackProfile(string path) =>
        path.Equals("config/packed_packs/profiles/resourcepacks/Default.profile.json", StringComparison.OrdinalIgnoreCase)
        || path.Equals("config/packed_packs/profiles/resourcepacks/Realistic.profile.json", StringComparison.OrdinalIgnoreCase);

    private static string ProfileRevisionId(ManifestFile file) =>
        "packedpacks-" + (file.Path.EndsWith("/Default.profile.json", StringComparison.OrdinalIgnoreCase) ? "default-" : "realistic-")
        + file.Sha256.ToLowerInvariant();

    // The game itself rewrites these signed files during normal play (Gravel's
    // Extended Battles regenerates its TOML; Resourcify regenerates the .rpo
    // pack overlays). Once the signed revision has been delivered, tolerate the
    // runtime serialization instead of re-downloading historical payloads.
    private static bool IsRuntimeMutableSignedConfig(string path) =>
        path.Equals("config/gravels-extended-battles.toml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".rpo", StringComparison.OrdinalIgnoreCase);

    // 1.2.30: the catalog holds only the newest release, which is installed and was compared with all published ones once (InstalledState.
    // FullyCheckedManifest). Enough to see that nothing is to be done; for anything else the start begins again with the whole catalog.
    internal bool OnlyNewest { get; init; }

    // Reconcile only signed managed destinations. Player defaults stay create-only.
    // The transaction retains every displaced file in its recovery directory.
    private bool _firstPending;
    private bool _firstInstalled;

    internal async Task ConvergeToLatestAsync(IReadOnlyList<RemoteRelease> catalog, bool checkOnly, CancellationToken token)
    {
        _firstPending = false;
        try { await ConvergeCandidateAsync(catalog, checkOnly, token); }
        catch (Exception e) when (_firstPending && !token.IsCancellationRequested
            && !File.Exists(TransactionStore.JournalPath(_paths)))
        {
            _log($"First release failed before install ({e.GetType().Name}). Retrying public catalog.");
            _firstPending = false;
            await ConvergeCandidateAsync(catalog.Where(r => !r.Release.Prerelease).ToArray(), checkOnly, token);
        }
    }

    private async Task ConvergeCandidateAsync(IReadOnlyList<RemoteRelease> catalog,
        bool checkOnly, CancellationToken token)
    {
        if (catalog.Count == 0)
            throw new InvalidDataException("No signed modpack release could be verified. Launch is blocked.");
        try
        {
            Parallel.ForEach(catalog, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6), CancellationToken = token }, ValidateRemoteRelease);
        }
        catch (AggregateException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
        }
        RemoteRelease latest = catalog.OrderByDescending(r => Version.Parse(r.Manifest.Version)).First();
        UpdateManifest target = latest.Manifest;
        InstalledState state = LocalStateStore.LoadState(_paths);
        _firstInstalled = latest.Release.Prerelease;
        _firstPending = _firstInstalled && catalog.Any(r => !r.Release.Prerelease);
        if (state.InstalledFirst && VersionPolicy.TryParseCanonical(state.Version, out Version? held)
            && held > Version.Parse(target.Version))
        {
            _log($"Keeping first release {held} until public catches up.");
            return;
        }
        if (IsDowngradeOrMutation(state, target, latest.ManifestSha256))
            throw new InvalidDataException($"Published {target.Version} cannot validate local {state.Version}: downgrade or changed manifest identity.");
        // 1.2.22: decide lite/full first (never throws except for cancellation), so a mod lite keeps switched off
        // counts as installed and is not downloaded again; the switch itself runs after the pack is verified.
        _performancePlan = await PreparePerformancePlanAsync(target, checkOnly, token);
        // 1.2.24: true Vulkan leaves first when it is not wanted any more or its lists changed, so everything below works on
        // the plain standard set; while it stays, its jars and the ones it moved out are left alone.
        _rendererPlan = PrepareRendererPlan(target, checkOnly);
        bool repairBringsStandard = _rendererPlan.Leaves && !checkOnly && !await LeaveTrueVulkanAsync(token);
        string completion = await ConvergeFilesAsync(catalog, latest, target, state, checkOnly, token);
        if (!checkOnly)
        {
            await FinishRendererRepairAsync(repairBringsStandard, token);
            await ApplyPerformancePlanAsync(_performancePlan, target, token);
            await ApplyRendererPlanAsync(catalog, latest, token);
        }
        Report(UpdatePhase.Complete, completion);
    }

    private async Task<string> ConvergeFilesAsync(IReadOnlyList<RemoteRelease> catalog, RemoteRelease latest,
        UpdateManifest target, InstalledState state, bool checkOnly, CancellationToken token)
    {
        var needed = new List<ManifestFile>();
        var appliedRevisions = state.AppliedPlayerSettingMigrationIds.ToHashSet(StringComparer.Ordinal);
        bool profileRevisionPending = target.Files.Where(f => IsOfficialPackProfile(f.Path))
            .Any(f => !appliedRevisions.Contains(ProfileRevisionId(f)));
        var compared = new List<(ManifestFile File, string Local)>();
        foreach (ManifestFile file in target.Files)
        {
            token.ThrowIfCancellationRequested();
            if (HistoricalManifestPolicy.IsPlayerOwned(target, file) || PathSafety.IsOptionalPlayerMod(file.Path)) continue;
            if (IsOfficialPackProfile(file.Path) && appliedRevisions.Contains(ProfileRevisionId(file))
                && File.Exists(SafeLocal(file.Path))) continue;
            if (IsRuntimeMutableSignedConfig(file.Path)
                && File.Exists(SafeLocal(file.Path))
                && state.ManagedFiles.Any(recorded => recorded.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase)
                    && PathSafety.IsExpectedHash(recorded.Sha256, file.Sha256)))
            {
                continue;
            }
            if (IsOutForTrueVulkan(file.Path)) continue; // in the store on purpose
            compared.Add((file, SafeLocal(file.Path)));
        }
        IReadOnlyDictionary<string, string> hashes = await HashInstalledAsync(compared,
            read => Report(UpdatePhase.Validating, "Checking installed file contents", 0, 0, read, target.Files.Count), token);
        foreach ((ManifestFile file, string local) in compared)
        {
            bool matches = hashes.TryGetValue(local, out string? hash) ? PathSafety.IsExpectedHash(hash, file.Sha256) : await MatchesLocalAsync(file, token);
            if (matches || await IsSatisfiedByDisabledCopyAsync(file, token)) continue;
            needed.Add(file);
            _log($"Repair needed: {file.Path}");
        }
        var seeds = new List<ManifestFile>();
        var offered = state.OfferedSeedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool hasState = !string.IsNullOrEmpty(state.Version);
        if (hasState && offered.Count == 0 && Version.TryParse(state.Version, out Version? oldVersion))
            offered.UnionWith(catalog.Where(r => Version.Parse(r.Manifest.Version) <= oldVersion)
                .SelectMany(r => r.Manifest.SeedFiles).Select(f => f.Path));
        foreach (ManifestFile seed in target.SeedFiles.Where(f => PathSafety.IsSeedAllowed(f.Path)))
        {
            string path = SafeLocal(seed.Path);
            if (!File.Exists(path) && !Directory.Exists(path)
                && (!hasState || !offered.Contains(seed.Path) || target.ReofferSeedPaths.Contains(seed.Path, StringComparer.OrdinalIgnoreCase)))
                seeds.Add(seed);
            else if (File.Exists(path) && target.ReofferSeedPaths.Contains(seed.Path, StringComparer.OrdinalIgnoreCase)
                && target.LegacyCleanup.Any(f => f.Path.Equals(seed.Path, StringComparison.OrdinalIgnoreCase)
                    && f.Size == new FileInfo(path).Length))
            {
                string hash = await PathSafety.Sha256Async(path, token);
                if (target.LegacyCleanup.Any(f => f.Path.Equals(seed.Path, StringComparison.OrdinalIgnoreCase)
                    && PathSafety.IsExpectedHash(hash, f.Sha256))) seeds.Add(seed);
            }
        }
        bool sameIdentity = state.Version == target.Version
            && PathSafety.IsExpectedHash(state.ManifestSha256, latest.ManifestSha256);
        bool corrective = await HasPendingCorrectiveWorkAsync(target, state, token);
        var duplicates = needed.Count == 0
            ? await FindConflictingModsAsync(target, null, hashes, token) : new List<LegacyCleanupFile>();
        List<LegacyCleanupFile> retired = await FindRetiredOfficialFilesAsync(catalog, target, token);
        retired.AddRange((await FindLeftRendererFilesAsync(catalog, target, token))
            .Where(left => !retired.Any(known => known.Path.Equals(left.Path, StringComparison.OrdinalIgnoreCase))));
        if (needed.Count == 0 && seeds.Count == 0 && duplicates.Count == 0 && retired.Count == 0
            && sameIdentity && !corrective && !profileRevisionPending)
        {
            if (!OnlyNewest && !PathSafety.IsExpectedHash(state.FullyCheckedManifest ?? "", latest.ManifestSha256) && !checkOnly)
            {
                state.FullyCheckedManifest = latest.ManifestSha256;
                await LocalStateStore.SaveStateAsync(_paths, state, token);
            }
            _log($"Verified release {target.Version} inventory; applied Packed Packs revisions preserve their mutable runtime settings.");
            return $"Verified {target.Version} — starting Minecraft.";
        }
        if (OnlyNewest) throw new WholeCatalogNeededException();
        _log($"Converging directly to {target.Version}: {needed.Count} managed repairs and {seeds.Count} defaults.");
        if (checkOnly)
        {
            return $"Release {target.Version}: {needed.Count} file repairs required.";
        }
        LocalStateStore.AssertWritable(_paths);
        string work = Path.Combine(_paths.LocalDataDirectory, "staging", "converge-" + latest.ManifestSha256);
        PathSafety.AssertNoReparsePointsOnTargetPath(_paths.LocalDataDirectory, work);
        string incoming = Path.Combine(work, "incoming");
        Directory.CreateDirectory(incoming);
        List<ManifestFile> stored = await StageFromStoreAsync(needed, incoming, token);
        Dictionary<RemoteRelease, List<ManifestFile>> groups = ChooseSourcingPlan(catalog, needed.Except(stored).Concat(seeds), token);
        // 1.2.30: first the lists of all packages at once, so that the card counts the right bytes from the beginning.
        using var ranges = new ReleaseClient(TimeSpan.FromSeconds(_configuration.NetworkTimeoutSeconds));
        AttachDownloadDiagnostics(ranges);
        Report(UpdatePhase.Downloading, "Checking what this update needs");
        Dictionary<RemoteRelease, RangePlan> plans = (await Task.WhenAll(groups
                .Where(g => !File.Exists(Path.Combine(PayloadFolder(g.Key), "payload.zip")))
                .Select(g => PlanRangesAsync(ranges, g.Key, g.Value.Select(file => (file.Path, file)).ToList(), token))))
            .OfType<RangePlan>().ToDictionary(plan => plan.Origin);
        long DownloadBytes(RemoteRelease release) => plans.TryGetValue(release, out RangePlan? plan) ? plan.Total : CalculatePayloadDownloadBytes(release.Manifest);
        _log("Sourcing plan: " + string.Join(", ", groups.OrderBy(g => Version.Parse(g.Key.Manifest.Version))
            .Select(g => $"{g.Key.Manifest.Version} ({g.Key.Manifest.Payload!.Size / (1024 * 1024)} MiB payload, {g.Value.Count} files)"))
            + $"; {groups.Keys.Sum(DownloadBytes) / (1024D * 1024):0.0} MiB to download.");
        long requiredSpace = checked(needed.Concat(seeds).Sum(f => f.Size) * 2
            + groups.Keys.Sum(r => r.Manifest.Payload!.Size) + DiskReserveBytes);
        if (new DriveInfo(Path.GetPathRoot(work)!).AvailableFreeSpace < requiredSpace)
            throw new IOException($"The updater needs {requiredSpace / (1024 * 1024)} MiB of staging/rollback space.");
        var progress = new DownloadProgressScope(groups.Keys.Sum(DownloadBytes));
        foreach ((RemoteRelease origin, List<ManifestFile> files) in groups)
            await StageConvergenceFilesAsync(origin, files, plans.GetValueOrDefault(origin), ranges, incoming, progress, token);
        if (needed.Count != 0) duplicates = await FindConflictingModsAsync(target, incoming, hashes, token);
        // Explicit signed delta removals also apply when an old base was never
        // installed. Only exact old bytes qualify; player-modified files do not.
        duplicates.AddRange(target.DeletedFiles
            .Where(f => !PathSafety.IsOptionalPlayerMod(f.Path))
            .Select(f => new LegacyCleanupFile { Path = f.Path, Size = f.Size, Sha256 = f.Sha256 }));
        duplicates.AddRange(retired.Where(r => !duplicates.Any(d => d.Path.Equals(r.Path, StringComparison.OrdinalIgnoreCase))));
        // These are signed historical defaults, not permission to manage settings.
        state.OfferedSeedPaths = offered.Where(HistoricalManifestPolicy.IsLedgerPathAllowed).ToList();
        _firstPending = false;
        await ApplyTransactionAsync(target, latest.ManifestSha256, incoming, state, null,
            token, reconciledFiles: needed, reconciledCleanup: duplicates);
        TryDeleteDirectory(work);
        _log($"Release {target.Version} committed and verified: {needed.Count} repaired files. Prior files remain in recovery backups.");
        return $"Verified {target.Version} — starting Minecraft.";
    }

    // Two complete sourcing plans are built and the cheaper one wins:
    //  * per-file cheapest payload (ideal for small repairs), and
    //  * newest schema-1 baseline first (ideal when most of the inventory
    //    is needed: one full payload instead of a patchwork of historical
    //    releases that can cost several times the pack size).
    // A file the newest baseline lacks, or holds in other bytes, was shipped
    // again after it, so the baseline plan takes it from the NEWEST release
    // with the exact bytes (a delta after the baseline), never from an older
    // baseline: 1.0.57 rolled a jar back to bytes last seen in the 1.0.6
    // baseline, and every fresh install then fetched all 4.47 GiB of 1.0.6
    // for that one 1.7 MiB jar.
    internal static Dictionary<RemoteRelease, List<ManifestFile>> ChooseSourcingPlan(
        IReadOnlyList<RemoteRelease> catalog, IEnumerable<ManifestFile> files, CancellationToken token)
    {
        RemoteRelease? newestBaseline = catalog.Where(r => r.Manifest.Payload is not null && r.Manifest.SchemaVersion == 1)
            .OrderByDescending(r => Version.Parse(r.Manifest.Version)).FirstOrDefault();
        var byCheapest = new Dictionary<RemoteRelease, List<ManifestFile>>();
        var byNewestBaseline = new Dictionary<RemoteRelease, List<ManifestFile>>();
        foreach (ManifestFile file in files)
        {
            token.ThrowIfCancellationRequested();
            List<RemoteRelease> sources = catalog.Where(r => r.Manifest.Payload is not null
                && ManifestParser.PayloadContents(r.Manifest).Any(f => f.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase)
                    && ManifestParser.SameFile(f, file))).ToList();
            if (sources.Count == 0)
                throw new InvalidDataException($"No signed downloadable source exists for {file.Path}; release is incomplete.");
            RemoteRelease cheapest = sources.OrderBy(r => r.Manifest.Payload!.Size).First();
            RemoteRelease newest = sources.OrderByDescending(r => Version.Parse(r.Manifest.Version)).First();
            AddToSourcingPlan(byCheapest, cheapest, file);
            AddToSourcingPlan(byNewestBaseline,
                newestBaseline is not null && sources.Contains(newestBaseline) ? newestBaseline : newest, file);
        }
        return SourcingPlanBytes(byNewestBaseline) < SourcingPlanBytes(byCheapest) ? byNewestBaseline : byCheapest;
    }

    private static void AddToSourcingPlan(Dictionary<RemoteRelease, List<ManifestFile>> plan,
        RemoteRelease origin, ManifestFile file)
    {
        if (!plan.TryGetValue(origin, out List<ManifestFile>? list)) plan[origin] = list = [];
        list.Add(file);
    }

    private static long SourcingPlanBytes(Dictionary<RemoteRelease, List<ManifestFile>> plan) =>
        plan.Keys.Sum(r => r.Manifest.Payload!.Size);

    private string SafeLocal(string path)
    {
        string local = PathSafety.CombineUnder(_paths.MinecraftDirectory, path);
        PathSafety.AssertNoReparsePointsOnTargetPath(_paths.MinecraftDirectory, local);
        return local;
    }

    // By content what lies there in the right size (another size needs no look). LargeFiles.cs: not the two music packs at every start.
    private async Task<IReadOnlyDictionary<string, string>> HashInstalledAsync(IReadOnlyCollection<(ManifestFile File, string Local)> files, Action<int> done,
        CancellationToken token)
    {
        var known = new LargeFiles(_paths);
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var compare = new List<string>();
        foreach ((ManifestFile file, string local) in files)
        {
            if (!HasSize(local, file.Size)) continue;
            if (LargeFiles.Counts(file) && known.Known(local) is { } sha256) hashes[local] = sha256;
            else compare.Add(local);
        }
        foreach ((string local, string sha256) in await FileHashes.CalculateAsync(compare, done, token)) hashes[local] = sha256;
        known.Remember(files.Where(item => LargeFiles.Counts(item.File) && compare.Contains(item.Local) && hashes.TryGetValue(item.Local, out string? sha256)
            && PathSafety.IsExpectedHash(sha256, item.File.Sha256)).Select(item => (item.Local, hashes[item.Local])));
        return hashes;
    }

    private static bool HasSize(string path, long size) => new FileInfo(path) is { Exists: true } file && file.Length == size;

    private async Task<bool> MatchesLocalAsync(ManifestFile file, CancellationToken token)
    {
        string path = SafeLocal(file.Path);
        return File.Exists(path) && new FileInfo(path).Length == file.Size
            && PathSafety.IsExpectedHash(await PathSafety.Sha256Async(path, token), file.Sha256);
    }

    // Only a second copy of an explicitly managed Fabric mod qualifies. Extra
    // unrelated mods and every Axiom version remain player-owned. Exact bytes
    // are rechecked by the journal before moving to the retained backup.
    // Official files that some published release removed (its deletedFiles or legacyCleanup) and the target no longer ships.
    // Convergence used to replay only the target's own deletions, so a player who skipped a release - e.g. one whose 1.0.58
    // update rolled back and who then converged 1.0.57 -> 1.0.59 - kept that release's removals forever (BetterF3). This runs
    // even when the recorded version already matches. Only a file still byte-identical to the official copy qualifies, so a
    // player's own file at the same path is never touched.
    private async Task<List<LegacyCleanupFile>> FindRetiredOfficialFilesAsync(IReadOnlyList<RemoteRelease> catalog,
        UpdateManifest target, CancellationToken token)
    {
        var shipped = target.Files.Select(f => f.Path).Concat(target.SeedFiles.Select(f => f.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Version targetVersion = Version.Parse(target.Version);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LegacyCleanupFile>();
        foreach (RemoteRelease release in catalog.Where(r => Version.Parse(r.Manifest.Version) <= targetVersion)
            .OrderBy(r => Version.Parse(r.Manifest.Version)))
        {
            IEnumerable<LegacyCleanupFile> removed = release.Manifest.DeletedFiles
                .Select(f => new LegacyCleanupFile { Path = f.Path, Size = f.Size, Sha256 = f.Sha256 })
                .Concat(release.Manifest.LegacyCleanup);
            foreach (LegacyCleanupFile file in removed)
            {
                if (shipped.Contains(file.Path) || PathSafety.IsOptionalPlayerMod(file.Path) || IsLaidForTrueVulkan(file.Path)) continue;
                if (!seen.Add(file.Path.ToUpperInvariant() + "\0" + file.Sha256.ToLowerInvariant())) continue;
                string local = SafeLocal(file.Path);
                if (!File.Exists(local) || new FileInfo(local).Length != file.Size) continue;
                if (!PathSafety.IsExpectedHash(await PathSafety.Sha256Async(local, token), file.Sha256)) continue;
                if (result.Any(r => r.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase))) continue;
                _log($"Retired official file still present (removed by {release.Manifest.Version}): {file.Path}");
                result.Add(new LegacyCleanupFile { Path = file.Path, Size = file.Size, Sha256 = file.Sha256 });
            }
        }
        return result;
    }

    // `hashes`: what this start has already calculated of the installed files.
    private async Task<List<LegacyCleanupFile>> FindConflictingModsAsync(UpdateManifest target,
        string? incoming, IReadOnlyDictionary<string, string> hashes, CancellationToken token)
    {
        var canonical = target.Files.Where(f => f.Path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)
            && f.Path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && !PathSafety.IsOptionalPlayerMod(f.Path)).ToList();
        var paths = canonical.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFile file in canonical)
        {
            string local = SafeLocal(file.Path);
            string staged = incoming is null ? local : PathSafety.CombineUnder(incoming, file.Path);
            string selected = File.Exists(staged) ? staged : local;
            if (IsOutForTrueVulkan(file.Path))
            {
                // Its jar lies in the store, but its mod id stays taken.
                if (!await InStoreAsync(file, token)) continue;
                selected = StoreLocal(file);
            }
            else if (!File.Exists(selected))
            {
                // A lite-disabled copy still claims its mod id, so a stray enabled duplicate is still quarantined.
                if (!await IsSatisfiedByDisabledCopyAsync(file, token)) continue;
                selected = local + ".disabled";
            }
            if (!(selected == local && HasSize(local, file.Size) && hashes.TryGetValue(local, out string? known) && PathSafety.IsExpectedHash(known, file.Sha256)))
                await VerifyFileAsync(selected, file.Size, file.Sha256, file.Path, token);
            string? id = ReadFabricModId(selected);
            if (id is null) continue;
            if (ids.TryGetValue(id, out string? existing))
                throw new InvalidDataException($"Signed release has duplicate mod ID {id}: {existing}, {file.Path}");
            ids[id] = file.Path;
        }
        if (_rendererPlan is { Stays: true, Set: { } laid })
        {
            foreach (ManifestFile file in laid.Add)
            {
                paths.Add(file.Path);
                string local = SafeLocal(file.Path);
                if (await MatchesExactAsync(local, file.Size, file.Sha256, token) && ReadFabricModId(local) is { } id) ids[id] = file.Path;
            }
        }
        var result = new List<LegacyCleanupFile>();
        string modRoot = Path.Combine(_paths.MinecraftDirectory, "mods");
        if (!Directory.Exists(modRoot)) return result;
        foreach (string local in Directory.EnumerateFiles(modRoot, "*.jar", SearchOption.TopDirectoryOnly))
        {
            string relative = "mods/" + Path.GetFileName(local);
            if (paths.Contains(relative) || PathSafety.IsOptionalPlayerMod(relative)) continue;
            _ = SafeLocal(relative);
            string? id = ReadFabricModId(local);
            if (id is null || !ids.ContainsKey(id)) continue;
            _log($"Conflicting mod {relative} will be moved to a retained recovery backup; canonical mod: {ids[id]}.");
            result.Add(new LegacyCleanupFile { Path = relative, Size = new FileInfo(local).Length,
                Sha256 = await PathSafety.Sha256Async(local, token) });
        }
        return result;
    }

    private static string? ReadFabricModId(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("fabric.mod.json");
            if (entry is null || entry.Length > 1024 * 1024) return null;
            using var stream = entry.Open();
            using var json = JsonDocument.Parse(stream);
            return json.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
        }
        catch (InvalidDataException) { return null; }
        catch (JsonException) { return null; }
    }

    private async Task StageConvergenceFilesAsync(RemoteRelease origin, List<ManifestFile> files, RangePlan? plan,
        ReleaseClient ranges, string incoming, DownloadProgressScope progress, CancellationToken token)
    {
        UpdatePayload payload = origin.Manifest.Payload!;
        string work = Path.Combine(_paths.LocalDataDirectory, "staging", origin.ManifestSha256);
        PathSafety.AssertNoReparsePointsOnTargetPath(_paths.LocalDataDirectory, work);
        Directory.CreateDirectory(work);
        string archive = Path.Combine(work, "payload.zip");

        async Task WriteIncomingAsync(ManifestFile file, Stream input)
        {
            string destination = PathSafety.CombineUnder(incoming, file.Path);
            PathSafety.AssertNoReparsePointsOnTargetPath(incoming, destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(output, token);
            await VerifyFileAsync(destination, file.Size, file.Sha256, file.Path, token);
        }

        if (plan is not null)
        {
            if (await TakeByRangesAsync(ranges, plan, WriteIncomingAsync, (done, network) => Report(progress.ForPart(new PartDownloadProgress(done, network))), token))
            {
                progress.CompletePart(plan.Total, plan.Total);
                return;
            }
            progress.IncludeAgain(CalculatePayloadDownloadBytes(origin.Manifest) - plan.Total);
        }
        if (!await TryReuseVerifiedArchiveAsync(archive, payload, token))
        {
            string parts = Path.Combine(work, "parts");
            Directory.CreateDirectory(parts);
            using var client = new ReleaseClient(TimeSpan.FromSeconds(_configuration.NetworkTimeoutSeconds));
            AttachDownloadDiagnostics(client);
            foreach (PayloadPart part in payload.Parts)
            {
                _log($"Downloading repair source {origin.Manifest.Version}/{part.Name}...");
                long partNetwork = await DownloadVerifiedPartAsync(client, origin.AssetUrls[part.Name], part,
                    Path.Combine(parts, part.Name), p => Report(progress.ForPart(p)), token);
                progress.CompletePart(part.Size, partNetwork);
            }
            await CombinePartsAndDeleteAsync(payload.Parts, parts, archive, token);
            await VerifyFileAsync(archive, payload.Size, payload.Sha256, "repair archive", token);
        }
        else progress.ExcludeSkippedPayload(CalculatePayloadDownloadBytes(origin.Manifest));
        using var zip = ZipFile.OpenRead(archive);
        foreach (ManifestFile file in files)
        {
            token.ThrowIfCancellationRequested();
            var entries = zip.Entries.Where(e => e.FullName.Equals(file.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (entries.Count != 1 || entries[0].Length != file.Size
                || ((entries[0].ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException($"Signed repair archive has invalid entry: {file.Path}");
            await using Stream input = entries[0].Open();
            await WriteIncomingAsync(file, input);
        }
    }
}

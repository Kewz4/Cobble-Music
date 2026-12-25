using System.Net;
using System.Text;
using System.Text.Json;
using CobbleMusicUpdater;

// Updater 1.2.24: one release, two sets of mods (standard and true Vulkan). Everything runs on made-up packs with a test key;
// a start is played the way Program.RunForLaunchAsync does it, and "the game" is a line that deletes the note.
internal static partial class Program
{
    private const string TvSodium = "mods/sodium-fabric-0.8.13.jar";
    private const string TvIris = "mods/iris-fabric-1.8.14.jar";
    private const string TvVoxyGl = "mods/voxy-0.2.19-gl.jar";
    private const string TvDraw = "mods/kewz-draw-lite-1.4.9.jar";
    private const string TvCobblemon = "mods/Cobblemon-fabric-1.8.2.jar";
    private const string TvSparkles = "mods/sparkles-1.0.jar";
    private const string TvVulkanMod = "mods/vulkanmod-reforged-fabric.jar";
    private const string TvOpal = "mods/opalcompat-fabric.jar";
    private const string TvVoxyVk = "mods/voxy-vk-current.jar";
    private const string TvDrawTv = "mods/kewz-draw-lite-1.4.9+tv1.jar";
    private const string TvPack = "resourcepacks/big.zip";

    private sealed class PowerCut : Exception;

    private static async Task TestRendererSetsAsync(string root)
    {
        TestRendererManifestRules();
        TestRendererChoiceFile(Path.Combine(root, "choice"));
        TestRendererNoteRules(Path.Combine(root, "note-rules"));
        TestRendererWindowTexts();
        TestPayloadPartStream(Path.Combine(root, "parts"));
        using var signer = new ConvergenceTestSigner();
        try
        {
            await TestRendererRoundTripAsync(Path.Combine(root, "round-trip"), signer);
            await TestRendererNoteAsync(Path.Combine(root, "note"), signer);
            await TestRendererBrokenJarsAsync(Path.Combine(root, "broken-jars"), signer);
            await TestRendererUpdateWhileLaidAsync(Path.Combine(root, "update"), signer);
            await TestRendererLightModeAsync(Path.Combine(root, "light"), signer);
            await TestRendererPowerCutsAsync(Path.Combine(root, "power-cuts"), signer);
            await TestRendererReleaseWithoutSetAsync(Path.Combine(root, "without"), signer);
            await TestRendererOldRecordsAsync(Path.Combine(root, "old-records"), signer);
            await TestRendererSpecialCasesAsync(Path.Combine(root, "special"), signer);
            await TestRendererDefaultAsync(Path.Combine(root, "default"), signer); // 1.2.25
        }
        finally
        {
            ReleaseClient.HandlerForTests = null;
        }
        await RunRendererEndToEndAsync(Path.Combine(root, "end-to-end"), [], line => { });
        Console.WriteLine("True Vulkan checks passed: signed lists, choice, note once/twice/crash/offline, damaged and missing jars, only the needed "
            + "payload parts, update while laid, light mode together with it in every order, power cuts at every step both ways, releases without the set, lost records, window texts, whole starts, true Vulkan as the default.");
    }

    // ---- rules --------------------------------------------------------------------------------------------------------

    private static void TestRendererManifestRules()
    {
        byte[] sodium = ConvergenceFabricJar("sodium", "0.8.13"), cobblemon = ConvergenceFabricJar("cobblemon", "1.8.2"), vulkan = ConvergenceFabricJar("vulkanmod", "0.3.5");
        void Check(Action<UpdateManifest> mutate, bool valid, string context)
        {
            var manifest = new UpdateManifest
            {
                SchemaVersion = 1, ModpackId = BuildInfo.DefaultModpackId, Channel = "stable", Version = "1.0.81", ReleaseTag = "modpack-v1.0.81",
                MinimumUpdaterVersion = "1.2.22",
                Files = [ConvergenceFile(TvSodium, sodium), ConvergenceFile(TvCobblemon, cobblemon)],
                SeedFiles = [FileEntry("options.txt", "a:1\n")],
                Payload = new UpdatePayload
                {
                    ArchiveName = "payload.zip", Size = 10, Sha256 = HashText("payload"),
                    Parts = [new PayloadPart { Name = "payload.part001", Size = 10, Sha256 = HashText("payload") }]
                },
                RendererSets = new RendererSets
                {
                    TrueVulkan = new RendererSet { Remove = [ConvergenceFile(TvSodium, sodium)], Add = [ConvergenceFile(TvVulkanMod, vulkan)] }
                }
            };
            mutate(manifest);
            // Sound or not, the release itself stays valid: an unsound set is dropped as a whole.
            bool carried = manifest.RendererSets is not null;
            ManifestParser.Validate(manifest, new UpdaterConfiguration { AllowedRoots = ["mods", "config"] },
                new Dictionary<string, Uri> { ["payload.part001"] = new("https://example.invalid/payload.part001") });
            Equal(carried && valid, manifest.RendererSets is not null, $"{context} ({manifest.RendererSetProblem})");
            Equal(valid, manifest.RendererSetProblem is null, context + ": and the log can say why");
        }
        RendererSet Set(UpdateManifest manifest) => manifest.RendererSets!.TrueVulkan!;
        Check(_ => { }, true, "a sound set at floor 1.2.22 is valid: the Linux updater and 1.2.22/1.2.23 must still take the release");
        Check(m => m.MinimumUpdaterVersion = "1.2.6", true, "the set asks for no updater floor of its own");
        Check(m => m.RendererSets = new RendererSets(), true, "an empty section is valid");
        Check(m => Set(m).Remove.Clear(), true, "a set may only add");
        Check(m => Set(m).Add.Clear(), false, "a set must add something");
        Check(m => Set(m).Add = null!, false, "a list cannot be null");
        Check(m => Set(m).Remove[0].Path = "mods/not-in-the-release.jar", false, "only files of the release can be taken out");
        Check(m => Set(m).Remove[0].Path = TvSodium.ToUpperInvariant().Replace("MODS/", "mods/", StringComparison.Ordinal), false, "the name must be exactly the release's");
        Check(m => Set(m).Remove[0].Size++, false, "another size is refused");
        Check(m => Set(m).Remove[0].Sha256 = HashText("other"), false, "another hash is refused");
        Check(m => Set(m).Remove.Add(ConvergenceFile(TvSodium, sodium)), false, "a file cannot be taken out twice");
        Check(m => Set(m).Add.Add(ConvergenceFile(TvVulkanMod, vulkan)), false, "a file cannot be put in twice");
        Check(m => Set(m).Add.Add(ConvergenceFile(TvCobblemon, vulkan)), false, "a jar of the release that stays cannot be laid over");
        Check(m => Set(m).Add.Add(ConvergenceFile(TvSodium, vulkan)), true, "the same name on both sides is fine with other bytes");
        Check(m => Set(m).Add.Add(ConvergenceFile(TvSodium, sodium)), false, "but not with the same bytes");
        foreach (string path in new[] { "config/x.jar", "mods/sub/x.jar", "../x.jar", "mods/x.zip", "mods/axiom-1.jar", "resourcepacks/x.jar", "mods/kewz-subtle-effects-stub-2.jar" })
            Check(m => Set(m).Add.Add(ConvergenceFile(path, vulkan)), false, "only plain jars in mods/: " + path);
        Check(m => Set(m).Add[0].Sha256 = "abc", false, "a hash is a hash");
        Check(m => Set(m).Add[0].Size = 0, false, "an empty jar is refused");

        // Names in JSON, other set names, and the place in the payload.
        UpdateManifest parsed = JsonSerializer.Deserialize<UpdateManifest>("""
            {"files":[],"rendererSets":{"true_vulkan":{"remove":[{"path":"mods/a.jar","size":1,"sha256":"aa"}],"add":[{"path":"mods/b.jar","size":2,"sha256":"bb"}]},
             "something_later":{"other":true}}}
            """, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Equal("mods/a.jar", parsed.RendererSets!.TrueVulkan!.Remove.Single().Path, "remove is read");
        Equal("z-renderer-sets/true_vulkan/mods/b.jar", ManifestParser.PayloadContents(parsed).Single().Path, "the jars travel under a root of their own");
        Equal(true, PathSafety.IsPerformanceOutcomeAllowed(PathSafety.RendererLedgerPath), "the record may be written in a transaction");
        Equal(false, PathSafety.IsPerformanceOutcomeAllowed(PathSafety.RendererChoicePath), "the player's choice never is");
        Equal(false, PathSafety.IsSeedAllowed(PathSafety.RendererChoicePath), "a release can never bring a choice with it");
    }

    private static void TestRendererChoiceFile(string root)
    {
        UpdaterPaths paths = Paths(root);
        string file = RendererChoice.PathFor(paths);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Equal(false, RendererChoice.WantsTrueVulkan(paths, _ => { }), "no file means standard");
        foreach ((string text, bool wanted) in new[]
        {
            ("{\"renderer\": \"true_vulkan\"}", true), ("\uFEFF{ \"renderer\" : \"TRUE_VULKAN\", }", true), ("{\"renderer\": \"standard\"}", false),
            ("{\"renderer\": \"opengl\"}", false), ("{\"renderer\": 1}", false), ("[\"true_vulkan\"]", false), ("true_vulkan", false), ("", false), ("{\"renderer\": \"true_vul", false)
        })
        {
            File.WriteAllText(file, text, new UTF8Encoding(false));
            Equal(wanted, RendererChoice.WantsTrueVulkan(paths, _ => { }), "choice file: " + text);
        }
        File.WriteAllText(file, "{\"renderer\": \"true_vulkan\", \"asked\": 3}");
        RendererChoice.SetStandard(paths, _ => { });
        using JsonDocument kept = JsonDocument.Parse(File.ReadAllText(file));
        Equal("standard", kept.RootElement.GetProperty("renderer").GetString(), "set back to standard");
        Equal(3, kept.RootElement.GetProperty("asked").GetInt32(), "other values of the game stay");
        File.WriteAllText(file, "not json");
        RendererChoice.SetStandard(paths, _ => { });
        Equal("standard", JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("renderer").GetString(), "an unreadable file is written anew");
    }

    private static void TestRendererNoteRules(string root)
    {
        UpdaterPaths paths = Paths(root);
        Directory.CreateDirectory(paths.InstallationDirectory);
        void Note(int attempt, DateTimeOffset at) => File.WriteAllText(RendererNote.PathFor(paths),
            JsonSerializer.Serialize(new { at = RendererFiles.Format(at), attempt, release = "1.0.81" }));
        DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(-10);
        Equal(false, RendererNote.Judge(paths).GoBack, "no note, nothing to do");
        Note(1, start);
        Equal(false, RendererNote.Judge(paths).GoBack, "the first time could be a closed window: one more try");
        Note(2, start);
        Equal(true, RendererNote.Judge(paths).GoBack, "the second time goes back");
        Note(1, start);
        string reports = Path.Combine(paths.MinecraftDirectory, "crash-reports");
        Directory.CreateDirectory(reports);
        string report = Path.Combine(reports, "crash-2026-12-24_03.00.00-client.txt");
        File.WriteAllText(report, "---- Minecraft Crash Report ----");
        File.SetLastWriteTimeUtc(report, start.UtcDateTime.AddMinutes(-1));
        Equal(false, RendererNote.Judge(paths).GoBack, "an older crash report says nothing about this start");
        File.SetLastWriteTimeUtc(report, start.UtcDateTime.AddMinutes(2));
        Equal(true, RendererNote.Judge(paths).GoBack, "a crash report of this start goes back at once");
        File.Delete(report);
        string java = Path.Combine(paths.MinecraftDirectory, "hs_err_pid4711.log");
        File.WriteAllText(java, "# A fatal error has been detected by the Java Runtime Environment:");
        Equal(true, RendererNote.Judge(paths).GoBack, "so does Java's own error file (a driver crash)");
        File.Delete(java);
        File.WriteAllText(RendererNote.PathFor(paths), "{ half a no");
        Equal(false, RendererNote.Judge(paths).GoBack, "an unreadable note counts as the first try");
        Equal(1, RendererNote.Read(paths)!.Attempt, "and as one attempt");
    }

    // Every sentence must fit the card, on one line or, with large fonts, on two.
    private static void TestRendererWindowTexts()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using UpdateStatusForm form = CreateStatusForm();
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-10_000, -10_000);
                _ = form.Handle;
                var display = typeof(UpdateStatusForm).GetMethod("DisplayProgress", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                float applied = 1F;
                foreach (float scale in new[] { 1F, 1.5F, 2F, 1F })
                {
                    ScaleControlFonts(form, scale / applied);
                    applied = scale;
                    form.PerformLayout();
                    foreach (UpdateProgress update in RendererCards())
                    {
                        display.Invoke(form, [update]);
                        AssertStatusLayout(form, $"true Vulkan text at {scale}x: {update.Message}");
                        Equal(update.TotalBytes > 0 ? "Getting true Vulkan ready — 50%" : update.Message, FindControl(form, "statusLabel").Text, "the card shows the sentence as it is");
                    }
                }
                display.Invoke(form, [new UpdateProgress(UpdatePhase.Downloading, "Downloading update", 5, 10)]);
                Equal("Downloading update — 50%", FindControl(form, "statusLabel").Text, "a normal download keeps its text");
            }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15))) throw new TimeoutException("The true Vulkan window text test did not finish within 15 seconds.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // The payload as one stream: the same bytes as the whole file, wherever one reads, and only the parts that were read.
    private static void TestPayloadPartStream(string root)
    {
        Directory.CreateDirectory(root);
        byte[] whole = PayloadBytes(10_000, 11);
        int[] sizes = [1, 999, 4_000, 3_000, 2_000];
        var parts = new List<PayloadPart>();
        int start = 0;
        foreach (int size in sizes)
        {
            string name = "part" + parts.Count;
            File.WriteAllBytes(Path.Combine(root, name), whole[start..(start + size)]);
            parts.Add(new PayloadPart { Name = name, Size = size });
            start += size;
        }
        var fetched = new List<string>();
        using (var stream = new PayloadPartStream(parts, part => { fetched.Add(part.Name); return Path.Combine(root, part.Name); }))
        {
            Equal(10_000L, stream.Length, "length over all parts");
            var random = new Random(5);
            byte[] buffer = new byte[2_500];
            stream.Seek(-700, SeekOrigin.End);
            stream.ReadExactly(buffer, 0, 700);
            Equal(true, whole.AsSpan(9_300, 700).SequenceEqual(buffer.AsSpan(0, 700)), "the end of the payload");
            Equal("part4", string.Join(",", fetched), "reading the end fetches only the last part");
            for (int round = 0; round < 200; round++)
            {
                int at = random.Next(0, 10_000), count = random.Next(1, Math.Min(buffer.Length, 10_000 - at) + 1);
                stream.Position = at;
                stream.ReadExactly(buffer, 0, count);
                Equal(true, whole.AsSpan(at, count).SequenceEqual(buffer.AsSpan(0, count)), $"{count} bytes at {at}, over part borders too");
            }
            byte[] all = new byte[10_000];
            stream.Position = 0;
            stream.ReadExactly(all, 0, all.Length);
            Equal(true, whole.AsSpan().SequenceEqual(all), "all of it from the start");
            Equal(0, stream.Read(buffer, 0, 10), "nothing after the end");
            Equal(5, fetched.Distinct().Count(), "every part was read");
            Equal(5, fetched.Count, "and fetched once");
        }
        foreach (PayloadPart part in parts) File.Delete(Path.Combine(root, part.Name)); // all handles are closed again
    }

    private static UpdateProgress[] RendererCards() =>
    [
        new(UpdatePhase.Applying, RendererText.GettingReady) { Detail = RendererText.GettingReadyDetail },
        new(UpdatePhase.Downloading, RendererText.GettingReady, 5, 10),
        new(UpdatePhase.Applying, RendererText.GoingBack) { Detail = RendererText.GoingBackDetail },
        new(UpdatePhase.Complete, RendererText.DidNotStart) { Detail = RendererText.DidNotStartDetail, DwellMilliseconds = ClosingSentenceProgress.ReadingMilliseconds },
        new(UpdatePhase.Complete, RendererText.CouldNotLay) { Detail = RendererText.CouldNotLayDetail },
        new(UpdatePhase.Fallback, RendererText.NeedsConnection) { Detail = RendererText.CouldNotLayDetail }
    ];

    // ---- the made-up pack ----------------------------------------------------------------------------------------------

    // Everything GitHub would serve; anything else is a 404. While it is down, its API answers 403 (a used-up rate limit: the
    // updater takes that as "no release check possible" without waiting for retries) and its file storage 404.
    private sealed class RendererHost
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public List<string> Requests { get; } = [];
        public bool Down { get; set; }

        public HttpMessageHandler Handler() => new StubHttpHandler(request =>
        {
            string url = request.RequestUri!.ToString();
            lock (Requests) Requests.Add(url);
            return Down || !Files.TryGetValue(url.Split('?')[0], out byte[]? bytes)
                ? new HttpResponseMessage(Down && request.RequestUri.Host == "api.github.com" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
    }

    private sealed class RendererFixture
    {
        public required UpdaterPaths Paths { get; init; }
        public required ConvergenceTestSigner Signer { get; init; }
        public UpdaterConfiguration Configuration { get; } = new() { AllowedRoots = ["mods", "config", "resourcepacks"] };
        public RendererHost Host { get; } = new();
        public Dictionary<string, byte[]> Managed { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, byte[]> Add { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Remove { get; } = new(StringComparer.Ordinal);
        // The player's own files, which no switch may touch.
        public Dictionary<string, byte[]> Own { get; } = new(StringComparer.Ordinal);
        public List<RemoteRelease> Catalog { get; } = [];
        public List<UpdateProgress> Card { get; set; } = [];
        public byte[] Options { get; } = Encoding.UTF8.GetBytes("renderDistance:12\n");
    }

    private static RendererFixture NewRendererFixture(string root, ConvergenceTestSigner signer)
    {
        var f = new RendererFixture { Paths = Paths(root), Signer = signer };
        Directory.CreateDirectory(f.Paths.MinecraftDirectory);
        f.Managed[TvSodium] = ConvergenceFabricJar("sodium", "0.8.13");
        f.Managed[TvIris] = ConvergenceFabricJar("iris", "1.8.14");
        f.Managed[TvVoxyGl] = ConvergenceFabricJar("voxy", "0.2.19-gl");
        f.Managed[TvDraw] = ConvergenceFabricJar("kewz_draw_lite", "1.4.9");
        f.Managed[TvCobblemon] = ConvergenceFabricJar("cobblemon", "1.8.2");
        f.Managed[TvSparkles] = ConvergenceFabricJar("sparkles", "1.0");
        f.Managed[TvPack] = PayloadBytes(600_000, 7);
        f.Add[TvVulkanMod] = ConvergenceFabricJar("vulkanmod", "0.3.5");
        f.Add[TvOpal] = ConvergenceFabricJar("opalcompat", "0.8.0");
        f.Add[TvVoxyVk] = ConvergenceFabricJar("voxy", "0.2.19-vk.14");
        f.Add[TvDrawTv] = ConvergenceFabricJar("kewz_draw_lite", "1.4.9+tv1");
        f.Remove.UnionWith([TvSodium, TvIris, TvVoxyGl, TvDraw]);
        f.Own["mods/my-own-minimap.jar"] = ConvergenceFabricJar("my_minimap", "3");
        f.Own["config/my-own.txt"] = Encoding.UTF8.GetBytes("mine");
        foreach ((string path, byte[] bytes) in f.Own) WriteConvergenceFileAsync(f.Paths, path, bytes).GetAwaiter().GetResult();
        ReleaseClient.HandlerForTests = f.Host.Handler;
        return f;
    }

    private static RemoteRelease PublishRenderer(RendererFixture f, string version, bool withSet = true, LitePerformanceProfile? lite = null, bool delta = false,
        Action<UpdateManifest>? edit = null)
    {
        var payload = new Dictionary<string, byte[]>(f.Managed);
        var manifest = new UpdateManifest
        {
            SchemaVersion = 1, ModpackId = BuildInfo.DefaultModpackId, Channel = "stable", Version = version, ReleaseTag = "modpack-v" + version,
            MinimumUpdaterVersion = "1.2.22",
            Files = f.Managed.Select(pair => ConvergenceFile(pair.Key, pair.Value)).ToList(),
            SeedFiles = [ConvergenceFile("options.txt", f.Options)],
            PerformanceProfiles = lite is null ? null : new PerformanceProfiles { Lite = lite },
            RendererSets = !withSet ? null : new RendererSets
            {
                TrueVulkan = new RendererSet
                {
                    Remove = f.Remove.Select(path => ConvergenceFile(path, f.Managed[path])).ToList(),
                    Add = f.Add.Select(pair => ConvergenceFile(pair.Key, pair.Value)).ToList()
                }
            }
        };
        if (delta)
        {
            RemoteRelease previous = f.Catalog[^1];
            manifest.SchemaVersion = 2;
            manifest.Base = new ManifestBase { Version = previous.Manifest.Version, ManifestSha256 = previous.ManifestSha256 };
            manifest.PayloadFiles = manifest.Files.Where(file => !previous.Manifest.Files.Any(old => old.Path == file.Path && ManifestParser.SameFile(old, file))).Select(Copy).ToList();
            manifest.DeletedFiles = previous.Manifest.Files.Where(old => !manifest.Files.Any(file => file.Path == old.Path)).Select(Copy).ToList();
            payload = manifest.PayloadFiles.ToDictionary(file => file.Path, file => f.Managed[file.Path]);
        }
        payload["options.txt"] = f.Options;
        if (withSet) foreach ((string path, byte[] bytes) in f.Add) payload[RendererSetPolicy.PayloadPath(path)] = bytes;
        edit?.Invoke(manifest);
        RemoteRelease release = HostRelease(f.Host, manifest, ConvergenceZip(payload), f.Signer, f.Configuration, 64 * 1024);
        // The payload stays on the PC after an install, exactly where the updater keeps it.
        string cache = Path.Combine(f.Paths.LocalDataDirectory, "staging", release.ManifestSha256);
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "payload.zip"), ConvergenceZip(payload));
        f.Catalog.Add(release);
        return release;
    }

    private static RemoteRelease HostRelease(RendererHost host, UpdateManifest manifest, byte[] archive, ConvergenceTestSigner signer,
        UpdaterConfiguration configuration, int partSize)
    {
        string url = $"https://example.invalid/renderer/{manifest.Version}/";
        manifest.Payload = new UpdatePayload { ArchiveName = "payload.zip", Size = archive.LongLength, Sha256 = HashBytes(archive), Parts = [] };
        var urls = new Dictionary<string, Uri>();
        for (int offset = 0; offset < archive.Length; offset += partSize)
        {
            byte[] part = archive[offset..Math.Min(archive.Length, offset + partSize)];
            string name = $"payload.part{manifest.Payload.Parts.Count + 1:000}";
            manifest.Payload.Parts.Add(new PayloadPart { Name = name, Size = part.LongLength, Sha256 = HashBytes(part) });
            urls[name] = new Uri(url + name);
            host.Files[url + name] = part;
        }
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(manifest);
        byte[] signature = signer.Sign(raw);
        manifest = ManifestParser.VerifyAndParse(raw, signature);
        ManifestParser.Validate(manifest, configuration, urls);
        host.Files[url + "cobble-music-update.json"] = raw;
        host.Files[url + "cobble-music-update.sig"] = signature;
        return new RemoteRelease(new GitHubRelease { TagName = manifest.ReleaseTag }, raw, signature, urls, manifest, HashBytes(raw));
    }

    private static void Choose(RendererFixture f, string renderer) =>
        WriteConvergenceFileAsync(f.Paths, PathSafety.RendererChoicePath, Encoding.UTF8.GetBytes($"{{\"renderer\": \"{renderer}\"}}")).GetAwaiter().GetResult();

    // One start of the game, as Program does it. "titleScreen": our mod deletes the note there.
    private static async Task<List<string>> StartGameAsync(RendererFixture f, bool titleScreen = true, bool offline = false, PerformanceEnvironment? pc = null,
        bool checkOnly = false)
    {
        var logs = new List<string>();
        var card = new CapturedUpdateProgress();
        var progress = new ClosingSentenceProgress(card);
        f.Card = card.Updates;
        await TransactionStore.RecoverIfNeededAsync(f.Paths, BuildInfo.SupportedRoots, logs.Add);
        await new UpdateEngine(f.Paths, f.Configuration, logs.Add, progress).LeaveTrueVulkanBeforeCheckAsync(NoCancellation);
        if (!offline)
        {
            await new UpdateEngine(f.Paths, f.Configuration, logs.Add, progress, verifiedCatalog: f.Catalog, performanceEnvironment: pc ?? SmallCard())
                .CheckAndUpdateAsync([], checkOnly, NoCancellation);
        }
        else progress.Report(new UpdateProgress(UpdatePhase.Fallback, "offline"));
        Equal(false, File.Exists(TransactionStore.JournalPath(f.Paths)), "every start finishes its journal");
        RendererNote.WriteBeforeStart(f.Paths, logs.Add);
        if (titleScreen) File.Delete(RendererNote.PathFor(f.Paths));
        return logs;
    }

    // Every test of 1.2.24 plays on a card that is too small for the default of 1.2.25, so without a choice it stays standard there.
    private static PerformanceEnvironment SmallCard() => Card("NVIDIA GeForce GTX 1650", "ven_10de", 4095);

    private static PerformanceEnvironment Card(string name, string maker, long megabytes, bool? present = true) => new()
    {
        ReadCpuName = () => DonCpu,
        ReadGpus = () => [new GpuAdapterInfo { Name = name, DeviceId = $"pci\\{maker}&dev_0001", HardwareId = $"PCI\\{maker.ToUpperInvariant()}&DEV_0001", MemoryBytes = megabytes * 1024 * 1024, RegistryKey = "0000", Present = present }]
    };

    private static void ForgetPayloads(RendererFixture f)
    {
        string staging = Path.Combine(f.Paths.LocalDataDirectory, "staging");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
    }

    // The whole game folder, byte for byte: the pack as it must be, plus the player's own files, plus nothing.
    private static void SameFolder(RendererFixture f, bool trueVulkan, string context)
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal) { ["options.txt"] = HashBytes(f.Options) };
        foreach ((string path, byte[] bytes) in f.Managed) if (!trueVulkan || !f.Remove.Contains(path)) expected[path] = HashBytes(bytes);
        if (trueVulkan) foreach ((string path, byte[] bytes) in f.Add) expected[path] = HashBytes(bytes);
        foreach ((string path, byte[] bytes) in f.Own) expected[path] = HashBytes(bytes);
        Dictionary<string, string> actual = GameSnapshot(f.Paths);
        actual.Remove(PathSafety.RendererChoicePath);
        SameSnapshot(expected, actual, context);
        Equal(trueVulkan, RendererLedgerStore.Load(f.Paths, _ => { }).IsTrueVulkan, context + ": the record agrees");
    }

    private static RendererCapabilities Told(RendererFixture f) => RendererCapabilities.Read(f.Paths) ?? throw new InvalidOperationException("capabilities.json is missing");

    private static void ToldGame(RendererFixture f, bool offered, string active, string? what, string context)
    {
        RendererCapabilities told = Told(f);
        Equal(offered ? "true_vulkan" : "", string.Join(",", told.RendererSets), context + ": offered sets");
        Equal(active, told.Active, context + ": active");
        Equal(what, told.LastResult?.What, context + ": last result");
    }

    private static string[] Stored(RendererFixture f)
    {
        string store = PathSafety.CombineUnder(f.Paths.MinecraftDirectory, RendererFiles.StoreDirectory);
        return Directory.Exists(store) ? Directory.GetFiles(store).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal).ToArray() : [];
    }

    private static string InGame(RendererFixture f, string path) => PathSafety.CombineUnder(f.Paths.MinecraftDirectory, path);

    // ---- the tests -----------------------------------------------------------------------------------------------------

    // 1.2.25 (Kewz, 2026-12-25: "I said true Vulkan default. From start for everyone."): who gets it without ever having chosen.
    private static async Task TestRendererDefaultAsync(string root, ConvergenceTestSigner signer)
    {
        string File_(RendererFixture f) => InGame(f, PathSafety.RendererChoicePath);
        RendererFixture New(string name, bool withSet = true)
        {
            RendererFixture made = NewRendererFixture(Path.Combine(root, name), signer);
            PublishRenderer(made, "1.0.83", withSet);
            return made;
        }
        async Task Stays(string name, PerformanceEnvironment pc, string context, Action<RendererFixture>? before = null, bool writes = false)
        {
            RendererFixture made = New(name);
            before?.Invoke(made);
            await StartGameAsync(made, pc: pc);
            Equal(false, RendererLedgerStore.Load(made.Paths, _ => { }).IsTrueVulkan, context);
            Equal(writes, File.Exists(File_(made)), context + ": the choice file");
        }

        // The very first start of a new player.
        RendererFixture f = New("new");
        await StartGameAsync(f, pc: Card("NVIDIA GeForce RTX 2070 Super", "ven_10de", 8192));
        SameFolder(f, trueVulkan: true, "a new player's very first start is on true Vulkan");
        Equal(RendererChoice.DefaultLine, File.ReadAllText(File_(f)), "with the game's own mark that nobody chose it by hand");
        ToldGame(f, offered: true, "true_vulkan", "laid", "the first start by default");
        await StartGameAsync(f, pc: Card("NVIDIA GeForce RTX 2070 Super", "ven_10de", 8192));
        SameFolder(f, trueVulkan: true, "and it stays");
        // The player takes the normal version: that is a choice, also for every later start.
        Choose(f, "standard");
        await StartGameAsync(f, pc: Card("NVIDIA GeForce RTX 2070 Super", "ven_10de", 8192));
        SameFolder(f, trueVulkan: false, "the normal version, chosen by hand");
        await StartGameAsync(f, pc: Card("NVIDIA GeForce RTX 2070 Super", "ven_10de", 8192));
        SameFolder(f, trueVulkan: false, "is never taken away again");

        // Somebody who has played the normal version for a while and never chose.
        f = New("old");
        await StartGameAsync(f, pc: SmallCard());
        SameFolder(f, trueVulkan: false, "before");
        await StartGameAsync(f, pc: Card("AMD Radeon RX 7800 XT", "ven_1002", 16368));
        SameFolder(f, trueVulkan: true, "every maker's card gets it, also in an install that is there already");

        // It does not reach the title screen twice: back, and it stays back.
        f = New("back");
        PerformanceEnvironment arc = Card("Intel(R) Arc(TM) A750 Graphics", "ven_8086", 8128);
        await StartGameAsync(f, titleScreen: false, pc: arc);
        await StartGameAsync(f, titleScreen: false, pc: arc);
        SameFolder(f, trueVulkan: true, "one more try");
        await StartGameAsync(f, titleScreen: false, pc: arc);
        SameFolder(f, trueVulkan: false, "then the normal version is back");
        ToldGame(f, offered: true, "standard", "went_back", "the way back from the default");
        await StartGameAsync(f, pc: arc);
        SameFolder(f, trueVulkan: false, "and the default does not start it again");
        File.Delete(File_(f));
        await StartGameAsync(f, pc: arc);
        SameFolder(f, trueVulkan: false, "not even when the choice file is lost");

        // Who does not get it.
        await Stays("small", SmallCard(), "a card with too little memory");
        await Stays("just-below", Card("NVIDIA GeForce GTX 1660", "ven_10de", 5499), "one megabyte below the line");
        await Stays("gone", Card("NVIDIA GeForce RTX 3080", "ven_10de", 10240, present: false), "a card that is not in the PC any more");
        await Stays("virtual", Card("Parsec Virtual Display Adapter", "root\\parsec", 16384), "a screen that is no graphics card");
        await Stays("no-card", new PerformanceEnvironment { ReadCpuName = () => DonCpu, ReadGpus = () => [] }, "no card in the list");
        await Stays("unread", new PerformanceEnvironment { ReadCpuName = () => DonCpu, ReadGpus = () => throw new IOException("made up") }, "a list that cannot be read");
        PerformanceEnvironment big = Card("NVIDIA GeForce RTX 4090", "ven_10de", 24564);
        await Stays("broken", big, "a broken choice file is a choice", made => WriteConvergenceFileAsync(made.Paths, PathSafety.RendererChoicePath, Encoding.UTF8.GetBytes("{\"renderer")).GetAwaiter().GetResult(), writes: true);
        await Stays("ultimate", big, "the Ultimate look is on and needs OpenGL",
            made => WriteConvergenceFileAsync(made.Paths, "config/iris.properties", Encoding.UTF8.GetBytes("#x\nshaderPack=Max Quality (Iteration RP - Path Traced).zip\n")).GetAwaiter().GetResult());
        f = New("other-look");
        await WriteConvergenceFileAsync(f.Paths, "config/iris.properties", Encoding.UTF8.GetBytes("shaderPack=High Quality (Complementary)\r\n"));
        await StartGameAsync(f, pc: big);
        Equal(true, RendererLedgerStore.Load(f.Paths, _ => { }).IsTrueVulkan, "any other look does not stand in the way");
        f = New("without-set", withSet: false);
        await StartGameAsync(f, pc: big);
        Equal(false, File.Exists(File_(f)), "a release without the set: nothing is written");
        SameFolder(f, trueVulkan: false, "a release without the set");
        // 1.2.27: light mode is no exception; the line for the card's memory stays.
        async Task<RendererFixture> LightAsync(string name, PerformanceEnvironment pc)
        {
            RendererFixture made = New(name);
            Directory.CreateDirectory(made.Paths.InstallationDirectory);
            var lite = new LitePerformanceProfile { RevisionId = "lite-tv-v1", Detection = RecommendedLines, DisabledMods = [TvSparkles] };
            PublishRenderer(made, "1.0.84", lite: lite);
            File.WriteAllText(PerformanceModeFile.PathFor(made.Paths), "mode=lite\r\n");
            await StartGameAsync(made, pc: pc);
            return made;
        }
        f = await LightAsync("light", Card("NVIDIA GeForce RTX 3050", "ven_10de", 8192));
        LightFolder(f, trueVulkan: true, "light mode gets true Vulkan by itself like everybody else", TvSparkles);
        Equal(RendererChoice.DefaultLine, File.ReadAllText(File_(f)), "light mode: with the mark that nobody chose it by hand");
        f = await LightAsync("light-small", Card("NVIDIA GeForce RTX 3050 Laptop GPU", "ven_10de", 4096));
        LightFolder(f, trueVulkan: false, "light mode, a card with 4 GB: not by itself", TvSparkles);
        Equal(false, File.Exists(File_(f)), "light mode, a card with 4 GB: nothing is written");
        ToldGame(f, offered: true, "standard", null, "light mode, a card with 4 GB: the button is there");
        Choose(f, "true_vulkan");
        await StartGameAsync(f, pc: Card("NVIDIA GeForce RTX 3050 Laptop GPU", "ven_10de", 4096));
        LightFolder(f, trueVulkan: true, "light mode, a card with 4 GB: chosen by hand it comes", TvSparkles);
    }

    // SameFolder for a PC in light mode: these mods lie there as <jar>.disabled.
    private static void LightFolder(RendererFixture f, bool trueVulkan, string context, params string[] off)
    {
        var kept = off.ToDictionary(path => path, path => f.Managed[path]);
        foreach (string path in off)
        {
            f.Managed[path + ".disabled"] = f.Managed[path];
            if (!f.Remove.Contains(path)) f.Managed.Remove(path); // a jar true Vulkan takes out as well stays in its list
        }
        // Beside the normal version a switched-off jar is gone from mods/, whatever true Vulkan's list says.
        var removed = off.Where(f.Remove.Contains).ToArray();
        if (!trueVulkan) foreach (string path in removed) f.Managed.Remove(path);
        try { SameFolder(f, trueVulkan, context); }
        finally
        {
            foreach ((string path, byte[] bytes) in kept)
            {
                f.Managed.Remove(path + ".disabled");
                f.Managed[path] = bytes;
            }
        }
    }


    private static async Task TestRendererRoundTripAsync(string root, ConvergenceTestSigner signer)
    {
        RendererFixture f = NewRendererFixture(root, signer);
        PublishRenderer(f, "1.0.81");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "a normal install lays only the standard set");
        ToldGame(f, offered: true, "standard", null, "after the install");
        Equal(0, Stored(f).Length, "nobody who never chose true Vulkan carries its jars");
        Equal(false, File.Exists(InGame(f, PathSafety.RendererLedgerPath)), "and there is no record");

        Choose(f, "true_vulkan");
        List<string> logs = await StartGameAsync(f, titleScreen: false);
        SameFolder(f, trueVulkan: true, "true Vulkan is laid");
        ToldGame(f, offered: true, "true_vulkan", "laid", "true Vulkan laid");
        Equal(8, Stored(f).Length, "the store holds both sides");
        Equal(true, f.Card.Any(card => card.Message == "Getting true Vulkan ready"), "the card says what it does");
        Equal(0, f.Host.Requests.Count, "the payload was still on this PC, so nothing was downloaded");
        RendererNote note = RendererNote.Read(f.Paths)!;
        Equal(1, note.Attempt, "the note counts the first try");
        Equal("1.0.81", note.Release, "the note names the release");
        File.Delete(RendererNote.PathFor(f.Paths));

        // Now nothing may be downloaded any more: every later step lives from the store.
        ForgetPayloads(f);
        logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "the next start leaves it alone");
        Equal(false, logs.Any(line => line.StartsWith("Repair needed", StringComparison.Ordinal) || line.Contains("laid for release", StringComparison.Ordinal)),
            "no repair brings the standard jars back: " + string.Join(" | ", logs));
        ToldGame(f, offered: true, "true_vulkan", "laid", "the next start");

        Choose(f, "standard");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "back to standard restores exactly the standard set");
        ToldGame(f, offered: true, "standard", "returned", "back by choice");
        Equal(true, f.Card.Any(card => card.Message == "Going back to the normal version"), "the card says so");
        Equal(false, f.Card.Any(card => card.Message.Contains("did not start", StringComparison.Ordinal)), "without the sentence for a failed start");
        Equal(4, Stored(f).Length, "the jars of true Vulkan stay in the store for the next time");
        Equal(false, File.Exists(RendererNote.PathFor(f.Paths)), "no note for a standard start");

        Choose(f, "true_vulkan");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "true Vulkan again");
        // Going back also works without any connection.
        Choose(f, "standard");
        await StartGameAsync(f, offline: true);
        SameFolder(f, trueVulkan: false, "back without internet");
        Equal(0, f.Host.Requests.Count, "the whole way back and forth needed no download");
        string rollback = Path.Combine(f.Paths.LocalDataDirectory, "rollback");
        Equal(0, Directory.Exists(rollback) ? Directory.GetFiles(rollback, "*.jar", SearchOption.AllDirectories).Length : 0, "switching leaves no backups behind");
    }

    private static async Task TestRendererNoteAsync(string root, ConvergenceTestSigner signer)
    {
        RendererFixture f = NewRendererFixture(root, signer);
        PublishRenderer(f, "1.0.81");
        Choose(f, "true_vulkan");
        await StartGameAsync(f, titleScreen: false);
        SameFolder(f, trueVulkan: true, "a fresh install with the choice already made");
        // Once: could be a player who closed the window while it loaded.
        await StartGameAsync(f, titleScreen: false);
        SameFolder(f, trueVulkan: true, "one missing title screen gets one more try");
        Equal(2, RendererNote.Read(f.Paths)!.Attempt, "the note counts the second try");
        Equal(false, f.Card.Any(card => card.Message == RendererText.DidNotStart), "and nothing is said yet");
        // The title screen after all: the count starts again.
        File.Delete(RendererNote.PathFor(f.Paths));
        await StartGameAsync(f, titleScreen: false);
        Equal(1, RendererNote.Read(f.Paths)!.Attempt, "after a title screen the count starts again");
        await StartGameAsync(f, titleScreen: false);
        // Twice in a row: back.
        await StartGameAsync(f, titleScreen: false);
        SameFolder(f, trueVulkan: false, "the second missing title screen brings the normal version back");
        ToldGame(f, offered: true, "standard", "went_back", "after going back");
        Equal(true, DateTimeOffset.TryParse(Told(f).LastResult!.At, out _), "with the time");
        Equal(false, RendererChoice.WantsTrueVulkan(f.Paths, _ => { }), "the choice is standard now");
        Equal(false, File.Exists(RendererNote.PathFor(f.Paths)), "the note is gone");
        UpdateProgress last = f.Card[^1];
        Equal("True Vulkan did not start last time, so the normal version is back.", last.Message, "the last text on the card is the sentence");
        Equal(6000, last.DwellMilliseconds, "and it stays long enough to read");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "and it stays standard");
        Equal(false, f.Card.Any(card => card.Message == RendererText.DidNotStart), "the sentence is said once");
        ToldGame(f, offered: true, "standard", "went_back", "the game can still read what happened");

        // A crash file tells a crash from a closed window: back at once, even without internet.
        Choose(f, "true_vulkan");
        await StartGameAsync(f, titleScreen: false);
        SameFolder(f, trueVulkan: true, "chosen again");
        string crash = InGame(f, "crash-reports/crash-client.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(crash)!);
        File.WriteAllText(crash, "crash");
        File.SetLastWriteTimeUtc(crash, DateTime.UtcNow.AddSeconds(5));
        await StartGameAsync(f, titleScreen: false, offline: true);
        File.Delete(crash);
        SameFolder(f, trueVulkan: false, "a crash goes back at once, offline too");
        Equal(RendererText.DidNotStart, f.Card[^1].Message, "with the sentence");
        ToldGame(f, offered: true, "standard", "went_back", "offline way back");

        // Two tries, but the store was emptied in between: the normal repair brings the standard set back with a download.
        Choose(f, "true_vulkan");
        await StartGameAsync(f, titleScreen: false);
        await StartGameAsync(f, titleScreen: false);
        Directory.Delete(InGame(f, RendererFiles.StoreDirectory), recursive: true);
        List<string> offline = await StartGameAsync(f, titleScreen: false, offline: true);
        SameFolder(f, trueVulkan: true, "without store and internet the folder at least stays whole: " + string.Join(" | ", offline));
        ForgetPayloads(f);
        await StartGameAsync(f, titleScreen: false);
        SameFolder(f, trueVulkan: false, "with internet the normal repair brings the standard set back");
        Equal(RendererText.DidNotStart, f.Card[^1].Message, "with the sentence as well");
        Equal(true, f.Host.Requests.Count > 0, "this time by download");
        ToldGame(f, offered: true, "standard", "went_back", "way back by repair");
    }

    private static async Task TestRendererBrokenJarsAsync(string root, ConvergenceTestSigner signer)
    {
        RendererFixture f = NewRendererFixture(root, signer);
        RemoteRelease release = PublishRenderer(f, "1.0.81");
        Choose(f, "true_vulkan");
        await StartGameAsync(f);
        ForgetPayloads(f);

        // Damaged and missing in mods/: repaired from the store.
        File.WriteAllBytes(InGame(f, TvVulkanMod), [1, 2, 3]);
        File.Delete(InGame(f, TvOpal));
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "a damaged and a missing jar of true Vulkan are repaired");
        Equal(0, f.Host.Requests.Count, "from the store");

        // A standard jar somebody put back beside it leaves again.
        File.WriteAllBytes(InGame(f, TvSodium), f.Managed[TvSodium]);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "a standard jar that came back is moved out again");

        // Damaged in the store as well: only the payload parts that hold the jars are fetched.
        void Break(string path)
        {
            File.WriteAllBytes(InGame(f, path), [9]);
            File.WriteAllBytes(InGame(f, RendererFiles.StorePath(HashBytes(f.Add[path]))), [9, 9]);
        }
        Break(TvVulkanMod);
        Break(TvDrawTv);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "damaged everywhere: downloaded");
        int parts = release.Manifest.Payload!.Parts.Count;
        Equal(true, f.Host.Requests.Count is > 0 and <= 2 && parts >= 9, $"only the parts that hold the jars were fetched ({f.Host.Requests.Count} of {parts})");
        Equal(true, f.Card.Any(card => card is { Phase: UpdatePhase.Downloading, Message: "Getting true Vulkan ready", TotalBytes: > 0 }), "the card shows the download");
        Equal(0, Directory.GetFiles(Path.Combine(f.Paths.LocalDataDirectory, "staging"), "*.part*", SearchOption.AllDirectories).Length, "the parts do not stay behind");

        // The same without internet: the standard set and a start.
        f.Host.Down = true;
        Break(TvVoxyVk);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "a jar that cannot be repaired ends with the standard set");
        ToldGame(f, offered: true, "standard", "failed", "after the failed repair");
        Equal("True Vulkan could not be set up, so the normal version starts.", f.Card[^1].Message, "with a plain sentence");
        Equal(true, RendererChoice.WantsTrueVulkan(f.Paths, _ => { }), "the choice stays");
        Equal(false, File.Exists(RendererNote.PathFor(f.Paths)), "a standard start has no note");
        f.Host.Down = false;
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "and it is tried again at the next start");
        ToldGame(f, offered: true, "true_vulkan", "laid", "after the second try");

        // First laying without the jars anywhere, GitHub's file storage down.
        RendererFixture first = NewRendererFixture(Path.Combine(root, "first"), signer);
        PublishRenderer(first, "1.0.81");
        await StartGameAsync(first);
        ForgetPayloads(first);
        first.Host.Down = true;
        Choose(first, "true_vulkan");
        await StartGameAsync(first);
        SameFolder(first, trueVulkan: false, "nothing left mods/ before every jar was there");
        ToldGame(first, offered: true, "standard", "failed", "first laying failed");
        first.Host.Down = false;
        await StartGameAsync(first);
        SameFolder(first, trueVulkan: true, "laid by download");

        // A payload whose jar is not what the signed list says is never laid.
        RendererFixture wrong = NewRendererFixture(Path.Combine(root, "wrong"), signer);
        PublishRenderer(wrong, "1.0.81", edit: manifest => manifest.RendererSets!.TrueVulkan!.Add[0].Sha256 = HashText("something else"));
        Choose(wrong, "true_vulkan");
        await StartGameAsync(wrong);
        SameFolder(wrong, trueVulkan: false, "a jar with the wrong bytes is never laid");
        ToldGame(wrong, offered: true, "standard", "failed", "wrong payload");
    }

    private static async Task TestRendererUpdateWhileLaidAsync(string root, ConvergenceTestSigner signer)
    {
        RendererFixture f = NewRendererFixture(root, signer);
        PublishRenderer(f, "1.0.81");
        Choose(f, "true_vulkan");
        await StartGameAsync(f);

        // 1.0.82 changes only other files: true Vulkan stays where it is.
        f.Managed[TvCobblemon] = ConvergenceFabricJar("cobblemon", "1.8.3");
        PublishRenderer(f, "1.0.82", delta: true);
        List<string> logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "an update of other files leaves true Vulkan laid");
        Equal(false, logs.Any(line => line.Contains("normal version is back", StringComparison.Ordinal)), "it did not go back and forth for that");
        Equal("1.0.82", RendererLedgerStore.Load(f.Paths, _ => { }).Release, "the record names the new release");
        Equal("1.0.82", LocalStateStore.LoadState(f.Paths).Version, "the pack is on the new release");

        // 1.0.83: Sodium and VulkanMod get new versions (VulkanMod under its old name), Iris is not taken out any more, a new jar
        // comes in, Opal Compat goes.
        f.Managed.Remove(TvSodium);
        f.Remove.Remove(TvSodium);
        const string newSodium = "mods/sodium-fabric-0.8.14.jar";
        f.Managed[newSodium] = ConvergenceFabricJar("sodium", "0.8.14");
        f.Remove.Add(newSodium);
        f.Remove.Remove(TvIris);
        f.Add[TvVulkanMod] = ConvergenceFabricJar("vulkanmod", "0.3.6");
        f.Add.Remove(TvOpal);
        f.Add["mods/kewz-tv-compat-1.1.0.jar"] = ConvergenceFabricJar("kewz_tv_compat", "1.1.0");
        PublishRenderer(f, "1.0.83", delta: true);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "the new lists are laid");
        ToldGame(f, offered: true, "true_vulkan", "laid", "after the update");
        Equal("1.0.83", LocalStateStore.LoadState(f.Paths).Version, "on 1.0.83");
        Choose(f, "standard");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "and going back gives exactly the standard set of the new release");
        Choose(f, "true_vulkan");
        await StartGameAsync(f);

        // 1.0.84 ships as standard a jar that true Vulkan adds, 1.0.85 retires it from standard: while true Vulkan is laid its copy
        // is not a leftover of the old release.
        const string shared = "mods/kewz-tv-compat-1.1.0.jar";
        byte[] sharedJar = f.Add[shared];
        f.Add.Remove(shared);
        f.Managed[shared] = sharedJar;
        PublishRenderer(f, "1.0.84", delta: true);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "a jar moved from the set into the pack");
        f.Managed.Remove(shared);
        f.Add[shared] = sharedJar;
        PublishRenderer(f, "1.0.85", delta: true);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "and back into the set");
        logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "the next start does not take it for a retired file");
        // A repair of something else goes through the whole install transaction, which knows the retired name as well.
        File.WriteAllBytes(InGame(f, TvPack), [0]);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "a repair of another file leaves true Vulkan alone");
        Equal(false, logs.Any(line => line.Contains("Retired official file", StringComparison.Ordinal) || line.Contains("repairing", StringComparison.Ordinal)), "no repair loop: " + string.Join(" | ", logs));

        // 1.0.86 lists the exact bytes of one of the set's jars in its cleanup: not a reason to take the laid one out either.
        PublishRenderer(f, "1.0.86", delta: true, edit: manifest =>
            manifest.LegacyCleanup.Add(new LegacyCleanupFile { Path = TvDrawTv, Size = f.Add[TvDrawTv].LongLength, Sha256 = HashBytes(f.Add[TvDrawTv]) }));
        await StartGameAsync(f);
        logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "a cleanup entry with the bytes of a laid jar");
        Equal(false, logs.Any(line => line.Contains("Converging", StringComparison.Ordinal) || line.Contains("repairing", StringComparison.Ordinal)), "and no work at every start: " + string.Join(" | ", logs));
        File.WriteAllBytes(InGame(f, TvPack), [0]);
        logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "nor in a repair");
        Equal(false, logs.Any(line => line.Contains("True Vulkan: repairing", StringComparison.Ordinal)), "the laid jar was never gone: " + string.Join(" | ", logs));

        // 1.0.87 has no second set any more.
        PublishRenderer(f, "1.0.87", withSet: false, delta: true);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "a release without the set brings the standard set back");
        ToldGame(f, offered: false, "standard", "returned", "without the set");
        Equal(0, Stored(f).Length, "and the store is empty");
    }

    // 1.2.27 (Kewz, 2026-12-25: "my friend has a 3050 and true vulkan isnt avaiable he is on latets drivers too"): light mode and
    // true Vulkan together, in every order.
    private static async Task TestRendererLightModeAsync(string root, ConvergenceTestSigner signer)
    {
        RendererFixture f = NewRendererFixture(root, signer);
        LitePerformanceProfile Lite(params string[] mods) => new() { RevisionId = "lite-tv-v1", Detection = RecommendedLines, DisabledMods = [.. mods] };
        PublishRenderer(f, "1.0.81", lite: Lite(TvSparkles));
        void Mode(string mode)
        {
            Directory.CreateDirectory(f.Paths.InstallationDirectory);
            File.WriteAllText(PerformanceModeFile.PathFor(f.Paths), "mode=" + mode + "\r\n");
        }
        void NothingToDo(List<string> logs, string context) =>
            Equal(false, logs.Any(line => line.StartsWith("Repair needed", StringComparison.Ordinal) || line.Contains("laid for release", StringComparison.Ordinal)
                || line.StartsWith("Performance mode LITE applied", StringComparison.Ordinal)), context + ": " + string.Join(" | ", logs));

        // Both at the very first start, then every start leaves both alone, also without internet and without the payload.
        Choose(f, "true_vulkan");
        Mode("lite");
        await StartGameAsync(f);
        LightFolder(f, trueVulkan: true, "light mode and true Vulkan together", TvSparkles);
        ToldGame(f, offered: true, "true_vulkan", "laid", "light mode: offered and laid");
        ForgetPayloads(f);
        NothingToDo(await StartGameAsync(f), "the next start has nothing to do");
        LightFolder(f, trueVulkan: true, "the next start leaves both alone", TvSparkles);
        await StartGameAsync(f, offline: true);
        LightFolder(f, trueVulkan: true, "without internet too", TvSparkles);

        // Light mode off and on while true Vulkan is laid.
        Mode("full");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "light mode off: its mods are back, true Vulkan stays");
        ToldGame(f, offered: true, "true_vulkan", "laid", "light mode off");
        Mode("lite");
        await StartGameAsync(f);
        LightFolder(f, trueVulkan: true, "light mode on again while true Vulkan is laid", TvSparkles);
        NothingToDo(await StartGameAsync(f), "and stays");

        // The normal version by choice, and true Vulkan again; light mode stays through both.
        Choose(f, "standard");
        await StartGameAsync(f);
        LightFolder(f, trueVulkan: false, "the normal version by choice, still in light mode", TvSparkles);
        ToldGame(f, offered: true, "standard", "returned", "the normal version by choice");
        Choose(f, "true_vulkan");
        await StartGameAsync(f, titleScreen: false);
        LightFolder(f, trueVulkan: true, "and back", TvSparkles);
        Equal(0, f.Host.Requests.Count, "nothing of all this was downloaded");

        // It does not start: the way back brings the normal version of light mode.
        await StartGameAsync(f, titleScreen: false);
        LightFolder(f, trueVulkan: true, "one more try", TvSparkles);
        await StartGameAsync(f, titleScreen: false);
        LightFolder(f, trueVulkan: false, "after two starts without a title screen the normal version is back, light mode stays", TvSparkles);
        ToldGame(f, offered: true, "standard", "went_back", "the way back in light mode");

        // A release that changes a jar of each side while both are on.
        Choose(f, "true_vulkan");
        await StartGameAsync(f);
        f.Managed[TvSparkles] = ConvergenceFabricJar("sparkles", "1.1");
        f.Add[TvVulkanMod] = ConvergenceFabricJar("vulkanmod", "0.3.6");
        PublishRenderer(f, "1.0.82", lite: Lite(TvSparkles), delta: true);
        await StartGameAsync(f);
        LightFolder(f, trueVulkan: true, "an update while both are on", TvSparkles);

        // A release that names one jar in both lists: whoever comes first, both ways.
        PublishRenderer(f, "1.0.83", lite: Lite(TvSparkles, TvVoxyGl), delta: true);
        await StartGameAsync(f);
        LightFolder(f, trueVulkan: true, "the jar true Vulkan has taken out needs no switching off", TvSparkles);
        Choose(f, "standard");
        await StartGameAsync(f);
        LightFolder(f, trueVulkan: false, "back in the normal version light mode has it off", TvSparkles, TvVoxyGl);
        Choose(f, "true_vulkan");
        await StartGameAsync(f);
        LightFolder(f, trueVulkan: true, "true Vulkan comes although light mode had the jar switched off", TvSparkles, TvVoxyGl);
        Choose(f, "standard");
        Mode("full");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "and at the end the full normal version is whole");

        await TestRendererWithTheQuestionAsync(Path.Combine(root, "question"), signer);
    }

    // The question of 1.2.26 and true Vulkan as the default at the same first start of a weak PC with enough card memory.
    private static async Task TestRendererWithTheQuestionAsync(string root, ConvergenceTestSigner signer)
    {
        PerformanceEnvironment weak = new() { ReadCpuName = () => JimCpu, ReadGpus = () => Card("NVIDIA GeForce RTX 3050", "ven_10de", 8192).ReadGpus() };
        foreach ((string name, PerformanceAnswer answer) in new[] { ("low", PerformanceAnswer.Lite), ("full", PerformanceAnswer.Full), ("no-answer", PerformanceAnswer.None) })
        {
            RendererFixture f = NewRendererFixture(Path.Combine(root, name), signer);
            PublishRenderer(f, "1.0.86", lite: new LitePerformanceProfile { RevisionId = "lite-tv-v1", Detection = RecommendedLines, DisabledMods = [TvSparkles] });
            int asked = 0;
            PerformanceQuestion.Window = _ => { asked++; return Task.FromResult(answer); };
            try { await StartGameAsync(f, pc: weak); }
            finally { PerformanceQuestion.Window = null; }
            Equal(1, asked, name + ": the weak PC is asked");
            if (answer == PerformanceAnswer.Full) SameFolder(f, trueVulkan: true, name + ": the full pack on true Vulkan at the same start");
            else LightFolder(f, trueVulkan: true, name + ": low performance mode on true Vulkan at the same start", TvSparkles);
            await StartGameAsync(f, pc: weak);
            if (answer == PerformanceAnswer.Full) SameFolder(f, trueVulkan: true, name + ": and it stays");
            else LightFolder(f, trueVulkan: true, name + ": and it stays", TvSparkles);
        }
    }

    private static async Task TestRendererPowerCutsAsync(string root, ConvergenceTestSigner signer)
    {
        int cuts = 0;
        async Task CutAsync(string name, string choice, string step, int occurrence, bool update = false)
        {
            RendererFixture f = NewRendererFixture(Path.Combine(root, name), signer);
            PublishRenderer(f, "1.0.81");
            bool wasLaid = choice == "standard" || update;
            if (wasLaid) Choose(f, "true_vulkan");
            await StartGameAsync(f);
            SameFolder(f, wasLaid, name + ": before");
            Choose(f, choice);
            if (update)
            {
                f.Add[TvVulkanMod] = ConvergenceFabricJar("vulkanmod", "0.3.6");
                f.Managed[TvCobblemon] = ConvergenceFabricJar("cobblemon", "1.8.3");
                PublishRenderer(f, "1.0.82", delta: true);
            }
            int seen = 0;
            UpdateEngine.LeaveJournalOnFailureForTests = true;
            UpdateEngine.RendererStepForTests = at => { if (at.StartsWith(step, StringComparison.Ordinal) && ++seen == occurrence) throw new PowerCut(); };
            try { await ThrowsAsync<PowerCut>(() => StartGameAsync(f)); }
            finally
            {
                UpdateEngine.LeaveJournalOnFailureForTests = false;
                UpdateEngine.RendererStepForTests = null;
            }
            cuts++;
            // Whatever the next start is, it finds one whole set or the other, never a mixture. First without internet.
            await TransactionStore.RecoverIfNeededAsync(f.Paths, BuildInfo.SupportedRoots, _ => { });
            bool laidNow = RendererLedgerStore.Load(f.Paths, _ => { }).IsTrueVulkan;
            Dictionary<string, string> mods = GameSnapshot(f.Paths).Where(pair => pair.Key.StartsWith("mods/", StringComparison.Ordinal)).ToDictionary();
            foreach (string path in f.Remove) Equal(!laidNow, mods.ContainsKey(path), $"{name}: {path} after the power cut");
            foreach (string path in f.Add.Keys) Equal(laidNow, mods.ContainsKey(path), $"{name}: {path} after the power cut");
            await StartGameAsync(f);
            SameFolder(f, choice == "true_vulkan", name + ": the next start finishes it");
            Choose(f, "standard");
            await StartGameAsync(f);
            SameFolder(f, trueVulkan: false, name + ": and the way back is still exact");
        }
        // Laying: while the standard jars leave, while the new ones come, after the last file, after the journal is gone.
        await CutAsync("lay-out", "true_vulkan", "out:", 2);
        await CutAsync("lay-in", "true_vulkan", "in:", 1);
        await CutAsync("lay-in-last", "true_vulkan", "in:", 4);
        await CutAsync("lay-applied", "true_vulkan", "files-applied", 1);
        await CutAsync("lay-committed", "true_vulkan", "committed", 1);
        // Going back, at the same places.
        await CutAsync("back-out", "standard", "out:", 3);
        await CutAsync("back-in", "standard", "in:", 2);
        await CutAsync("back-applied", "standard", "files-applied", 1);
        // An update while true Vulkan is laid: between the two moves, and in the middle of the second one.
        await CutAsync("update-between", "true_vulkan", "committed", 1, update: true);
        await CutAsync("update-second", "true_vulkan", "in:", 6, update: true);
        Equal(10, cuts, "every power cut was played");

        // An error instead of a power cut (disk full, a scanner on the file): undone at once, standard, and a start.
        RendererFixture error = NewRendererFixture(Path.Combine(root, "error"), signer);
        PublishRenderer(error, "1.0.81");
        await StartGameAsync(error);
        Choose(error, "true_vulkan");
        UpdateEngine.RendererStepForTests = at => { if (at.StartsWith("in:", StringComparison.Ordinal)) throw new IOException("simulated disk error"); };
        try { await StartGameAsync(error); }
        finally { UpdateEngine.RendererStepForTests = null; }
        SameFolder(error, trueVulkan: false, "an error while laying ends with the standard set and a start");
        ToldGame(error, offered: true, "standard", "failed", "after the error");
        await StartGameAsync(error);
        SameFolder(error, trueVulkan: true, "and the next start lays it");
    }

    private static async Task TestRendererReleaseWithoutSetAsync(string root, ConvergenceTestSigner signer)
    {
        RendererFixture f = NewRendererFixture(root, signer);
        PublishRenderer(f, "1.0.80", withSet: false);
        await StartGameAsync(f);
        string[] ownFiles = Directory.GetFiles(f.Paths.InstallationDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;
        Equal("state.json", string.Join(",", ownFiles), "a release without the field writes nothing new");
        Choose(f, "true_vulkan");
        List<string> logs = await StartGameAsync(f, titleScreen: false);
        SameFolder(f, trueVulkan: false, "the choice does nothing there");
        Equal("state.json", string.Join(",", Directory.GetFiles(f.Paths.InstallationDirectory).Select(Path.GetFileName)), "still nothing new, no note either");
        Equal(true, logs.Any(line => line.Contains("only its normal version", StringComparison.Ordinal)), "the log says why");
        // A set that breaks a rule is dropped as a whole; the release itself is installed as always.
        f.Managed[TvCobblemon] = ConvergenceFabricJar("cobblemon", "1.8.3");
        PublishRenderer(f, "1.0.81", delta: true, edit: manifest => manifest.RendererSets!.TrueVulkan!.Remove[0].Size++);
        logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "a release with an unsound set");
        Equal("1.0.81", LocalStateStore.LoadState(f.Paths).Version, "is installed");
        Equal(true, logs.Any(line => line.Contains("cannot be used", StringComparison.Ordinal)), "the log says what is wrong with the set");
        // The next release has the set, and the choice counts.
        PublishRenderer(f, "1.0.82", delta: true);
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "the next release brings it");
    }

    private static async Task TestRendererOldRecordsAsync(string root, ConvergenceTestSigner signer)
    {
        // A folder updater 1.2.23 left behind: its state.json has none of the new names, a lite record lies beside it.
        RendererFixture f = NewRendererFixture(root, signer);
        RemoteRelease release = PublishRenderer(f, "1.0.81");
        foreach ((string path, byte[] bytes) in f.Managed) await WriteConvergenceFileAsync(f.Paths, path, bytes);
        await WriteConvergenceFileAsync(f.Paths, "options.txt", f.Options);
        Directory.CreateDirectory(f.Paths.InstallationDirectory);
        File.WriteAllText(f.Paths.StatePath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, version = "1.0.81", manifestSha256 = release.ManifestSha256, appliedAtUtc = "2026-12-23T17:00:00+00:00",
            managedFiles = release.Manifest.Files.Select(file => new { path = file.Path, sha256 = file.Sha256, size = file.Size }),
            offeredSeedPaths = new[] { "options.txt" }, appliedPlayerSettingMigrationIds = Array.Empty<string>()
        }));
        File.WriteAllText(InGame(f, PathSafety.PerformanceLedgerPath), "{\"schemaVersion\":1,\"mods\":[],\"profiles\":[],\"settings\":[],\"modCheck\":\"\"}");
        List<string> logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: false, "an old folder is taken over as it is");
        Equal(false, logs.Any(line => line.StartsWith("Repair needed", StringComparison.Ordinal)), "without a repair");
        ToldGame(f, offered: true, "standard", null, "old folder");
        Choose(f, "true_vulkan");
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "and can switch at once");

        // Lost, damaged and newer records: the updater never trusts them, never mixes the sets and never needs a download for it.
        ForgetPayloads(f);
        string record = InGame(f, PathSafety.RendererLedgerPath);
        string sound = File.ReadAllText(record);
        foreach ((string text, string name) in new[]
        {
            ("", "empty"), ("{ torn", "torn"), (sound.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2"), "newer"),
            (sound.Replace("mods/sodium", "../sodium"), "unsafe path"), (sound.Replace("true_vulkan", "something"), "unknown set"),
            ("{\"schemaVersion\":1,\"active\":\"standard\",\"release\":\"\",\"removed\":[],\"added\":[]}", "wrong"), (null!, "missing")
        })
        {
            void Spoil() { if (text is null) File.Delete(record); else File.WriteAllText(record, text); }
            Spoil();
            Choose(f, "true_vulkan");
            await StartGameAsync(f);
            SameFolder(f, trueVulkan: true, name + " record, true Vulkan chosen");
            Spoil();
            Choose(f, "standard");
            await StartGameAsync(f);
            SameFolder(f, trueVulkan: false, name + " record, standard chosen");
            Choose(f, "true_vulkan");
            await StartGameAsync(f);
            SameFolder(f, trueVulkan: true, name + " record, laid again");
        }
        Equal(0, f.Host.Requests.Count, "all of that without a download");
        // A record of an older release that names other lists.
        File.WriteAllText(record, sound.Replace("\"release\": \"1.0.81\"", "\"release\": \"1.0.70\""));
        await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "a record of an older release");
        Equal("1.0.81", RendererLedgerStore.Load(f.Paths, _ => { }).Release, "is brought up to date");
    }

    private static async Task TestRendererSpecialCasesAsync(string root, ConvergenceTestSigner signer)
    {
        // One file name on both sides.
        RendererFixture same = NewRendererFixture(Path.Combine(root, "same-name"), signer);
        same.Add.Remove(TvVoxyVk);
        same.Add[TvVoxyGl] = ConvergenceFabricJar("voxy", "0.2.19-vk.14");
        same.Remove.Remove(TvVoxyGl);
        // SameFolder puts "add" over "managed", so the name only has to be in the signed remove list.
        PublishRenderer(same, "1.0.81", edit: manifest => manifest.RendererSets!.TrueVulkan!.Remove.Add(ConvergenceFile(TvVoxyGl, same.Managed[TvVoxyGl])));
        Choose(same, "true_vulkan");
        await StartGameAsync(same);
        SameFolder(same, trueVulkan: true, "a jar that keeps its name is replaced");
        await StartGameAsync(same);
        SameFolder(same, trueVulkan: true, "and not repaired back");
        File.WriteAllBytes(InGame(same, TvVoxyGl), same.Managed[TvVoxyGl]);
        await StartGameAsync(same);
        SameFolder(same, trueVulkan: true, "the standard bytes under that name are replaced again");
        Choose(same, "standard");
        await StartGameAsync(same);
        SameFolder(same, trueVulkan: false, "and the standard jar comes back");

        // The game on another drive than the updater's own folder: every move is a checked copy, and the power goes in the middle of one.
        RendererFixture drive = NewRendererFixture(Path.Combine(root, "other-drive"), signer);
        PublishRenderer(drive, "1.0.81");
        await StartGameAsync(drive);
        TransactionStore.ForceCrossVolumeCopyForTests = true;
        try
        {
            foreach (string choice in new[] { "true_vulkan", "standard" })
            {
                Choose(drive, choice);
                int copies = 0;
                UpdateEngine.LeaveJournalOnFailureForTests = true;
                TransactionStore.CopyStageHookForTests = stage => { if (stage == TransactionCopyStage.Copying && ++copies == 6) throw new PowerCut(); };
                try { await ThrowsAsync<PowerCut>(() => StartGameAsync(drive)); }
                finally
                {
                    UpdateEngine.LeaveJournalOnFailureForTests = false;
                    TransactionStore.CopyStageHookForTests = null;
                }
                await StartGameAsync(drive);
                SameFolder(drive, choice == "true_vulkan", "on another drive: " + choice);
            }
        }
        finally { TransactionStore.ForceCrossVolumeCopyForTests = false; }

        // While true Vulkan is laid: a second Sodium the player added is set aside as always, his other mods stay.
        RendererFixture stray = NewRendererFixture(Path.Combine(root, "stray"), signer);
        PublishRenderer(stray, "1.0.81");
        Choose(stray, "true_vulkan");
        await StartGameAsync(stray);
        await WriteConvergenceFileAsync(stray.Paths, "mods/sodium-other-version.jar", ConvergenceFabricJar("sodium", "0.9"));
        await WriteConvergenceFileAsync(stray.Paths, "mods/vulkanmod-other-version.jar", ConvergenceFabricJar("vulkanmod", "0.5"));
        await StartGameAsync(stray);
        SameFolder(stray, trueVulkan: true, "second copies of a mod id of either side are set aside");

        // A jar that a game still holds open cannot leave: the start keeps the whole true Vulkan set and the next one goes back.
        Choose(stray, "standard");
        using (new FileStream(InGame(stray, TvVulkanMod), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await StartGameAsync(stray);
            SameFolder(stray, trueVulkan: true, "a jar in use: everything stays as it was");
            ToldGame(stray, offered: true, "true_vulkan", "laid", "a jar in use");
        }
        await StartGameAsync(stray);
        SameFolder(stray, trueVulkan: false, "the next start goes back");

        // The player presses X while the jars are fetched: standard, no journal, and the next start can try again.
        using var stop = new CancellationTokenSource();
        Choose(stray, "true_vulkan");
        UpdateEngine.RendererStepForTests = _ => { stop.Cancel(); stop.Token.ThrowIfCancellationRequested(); };
        try
        {
            await ThrowsAsync<OperationCanceledException>(() => new UpdateEngine(stray.Paths, stray.Configuration, _ => { },
                verifiedCatalog: stray.Catalog, performanceEnvironment: DonPc()).CheckAndUpdateAsync([], false, stop.Token));
        }
        finally { UpdateEngine.RendererStepForTests = null; }
        SameFolder(stray, trueVulkan: false, "X while laying undoes it");
        Equal(false, File.Exists(TransactionStore.JournalPath(stray.Paths)), "and leaves no journal");

        // X while the updater only checks: the pinned bootstrap starts the game anyway, so a start with true Vulkan is noted there too,
        // and only for a real start through Prism.
        await StartGameAsync(stray);
        SameFolder(stray, trueVulkan: true, "laid at the next start");
        void PressX(bool prelaunch, bool checkOnly)
        {
            using RunControl run = RunControl.Begin();
            run.Paths = stray.Paths;
            run.RequestCancel(CancelReason.UserClose);
            Equal(1, RunOutcomes.Cancelled(new CommandLine(stray.Paths.InstanceDirectory, stray.Paths.MinecraftDirectory, prelaunch, checkOnly, NoUi: true), run, null, _ => { }), "X ends the run");
        }
        PressX(prelaunch: false, checkOnly: false);
        PressX(prelaunch: true, checkOnly: true);
        Equal(false, File.Exists(RendererNote.PathFor(stray.Paths)), "no note without a start of the game");
        PressX(prelaunch: true, checkOnly: false);
        Equal(1, RendererNote.Read(stray.Paths)!.Attempt, "X while checking: the start is noted");
        PressX(prelaunch: true, checkOnly: false);
        Equal(2, RendererNote.Read(stray.Paths)!.Attempt, "and counted");
        Choose(stray, "standard");
        await StartGameAsync(stray);
        PressX(prelaunch: true, checkOnly: false);
        Equal(false, File.Exists(RendererNote.PathFor(stray.Paths)), "a standard start is never noted");

        // check-only never moves anything.
        Choose(stray, "true_vulkan");
        await new UpdateEngine(stray.Paths, stray.Configuration, _ => { }, verifiedCatalog: stray.Catalog, performanceEnvironment: DonPc())
            .CheckAndUpdateAsync([], checkOnly: true, NoCancellation);
        SameFolder(stray, trueVulkan: false, "check-only lays nothing");
    }
}

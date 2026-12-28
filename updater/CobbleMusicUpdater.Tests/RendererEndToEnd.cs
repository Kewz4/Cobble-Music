using System.Text;
using System.Text.Json;
using CobbleMusicUpdater;

// Updater 1.2.24: whole starts of a made-up instance folder through Program.RunForLaunchAsync, the way Prism runs them: lock,
// release index, signed manifest, payload parts, files, memory-settings step, note. GitHub is an in-process stand-in and the
// releases are signed with a throw-away key, nothing else is replaced.
//   CobbleMusicUpdater.Tests --renderer-e2e <new folder> [<staged release> <staged release>]
// The optional folders are outputs of tools/Publish-CobbleMusicRelease.ps1 (manifest and payload parts) for two releases.
internal static partial class Program
{
    private static async Task<int> RendererEndToEndCliAsync(string[] args)
    {
        string root = Path.GetFullPath(args[1]);
        if (Directory.Exists(root)) throw new IOException("Choose a folder that does not exist yet: " + root);
        await RunRendererEndToEndAsync(root, args[2..], Console.WriteLine);
        Console.WriteLine("True Vulkan end-to-end run passed.");
        return 0;
    }

    private static async Task RunRendererEndToEndAsync(string root, string[] staged, Action<string> print)
    {
        string instance = Path.Combine(root, "instances", "Made-up pack");
        string game = Path.Combine(instance, "minecraft");
        Directory.CreateDirectory(Path.Combine(game, "cobble-music-updater"));
        Directory.CreateDirectory(Path.Combine(game, "saves", "My world"));
        File.WriteAllText(Path.Combine(game, "saves", "My world", "level.dat"), "a world");
        File.WriteAllText(Path.Combine(game, "cobble-music-updater", "updater.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = 1, modpackId = "cobble-music", repository = "Kewz4/Cobble-Music", channel = "stable",
            manifestAsset = "cobble-music-update.json", signatureAsset = "cobble-music-update.sig", networkTimeoutSeconds = 30, allowOfflineLaunch = true,
            allowedRoots = new[] { "mods", "resourcepacks", "config", "defaultconfigs", "kubejs", "scripts" }
        }));
        UpdaterPaths paths = LocalStateStore.ResolvePaths(instance, game);
        using var signer = new ConvergenceTestSigner();
        var host = new RendererHost();
        Equal(true, staged.Length is 0 or 2, "the end-to-end run plays two releases");
        var published = new List<RemoteRelease>();
        void Publish(int index)
        {
            if (staged.Length > 0) published.Add(HostStagedRelease(host, staged[index], signer));
            else
            {
                (UpdateManifest manifest, byte[] archive) = MadeUpReleases()[index];
                if (manifest.Base is not null) manifest.Base.ManifestSha256 = published[^1].ManifestSha256;
                published.Add(HostRelease(host, manifest, archive, signer, new UpdaterConfiguration(), 96 * 1024));
            }
            host.Files["https://api.github.com/repos/Kewz4/Cobble-Music/releases"] = JsonSerializer.SerializeToUtf8Bytes(published.Select((release, id) => new GitHubRelease
            {
                Id = 100 + id, TagName = release.Release.TagName, Assets = host.Files.Where(file => file.Key.StartsWith($"https://example.invalid/renderer/{release.Manifest.Version}/", StringComparison.Ordinal))
                    .Select((file, number) => new GitHubAsset
                    {
                        Id = (100 + id) * 1000 + number, Name = file.Key.Split('/')[^1], Size = file.Value.LongLength, UpdatedAt = "2026-12-24T00:00:00Z",
                        Digest = "sha256:" + HashBytes(file.Value), BrowserDownloadUrl = file.Key
                    }).ToList()
            }).ToList());
        }

        string log = Path.Combine(paths.InstallationDirectory, "updater.log");
        string note = RendererNote.PathFor(paths);
        async Task<List<UpdateProgress>> StartAsync(string what, bool titleScreen = true)
        {
            host.Requests.Clear();
            var card = new CapturedUpdateProgress();
            int exit = await CobbleMusicUpdater.Program.RunForLaunchAsync(new CommandLine(instance, game, PrismPrelaunch: true, CheckOnly: false, NoUi: true), card);
            Equal(0, exit, what + ": the start goes on" + (exit == 0 ? "" : "\n" + File.ReadAllText(log)));
            string tried = File.Exists(note) ? File.ReadAllText(note).ReplaceLineEndings(" ") : "none";
            print($"{what}\n    card: {card.Updates[^1].Message} / {card.Updates[^1].Detail}\n    note: {tried}\n    capabilities: "
                + File.ReadAllText(RendererCapabilities.PathFor(paths)).ReplaceLineEndings(" ")
                + $"\n    downloads: {host.Requests.Count(url => url.Contains("payload", StringComparison.Ordinal))} payload parts; jars in mods: {Directory.GetFiles(Path.Combine(game, "mods"), "*.jar").Length}");
            if (titleScreen && File.Exists(note)) File.Delete(note); // the game reached its title screen
            return card.Updates;
        }
        void Choose(string renderer) => File.WriteAllText(Path.Combine(game, "config", "kewz-renderer.json"), $"{{\"renderer\": \"{renderer}\"}}");
        void Folder(int index, bool trueVulkan, string context)
        {
            UpdateManifest manifest = published[index].Manifest;
            RendererSet set = manifest.RendererSets!.TrueVulkan!;
            var expected = manifest.Files.Where(file => file.Path.StartsWith("mods/", StringComparison.Ordinal)
                && !(trueVulkan && set.Remove.Any(gone => gone.Path == file.Path))).Concat(trueVulkan ? set.Add : [])
                .ToDictionary(file => file.Path, file => file.Sha256.ToLowerInvariant());
            SameSnapshot(expected, GameSnapshot(paths).Where(file => file.Key.StartsWith("mods/", StringComparison.Ordinal)).ToDictionary(), context);
            foreach (ManifestFile file in manifest.Files.Where(file => !file.Path.StartsWith("mods/", StringComparison.Ordinal)))
                Equal(file.Sha256.ToLowerInvariant(), HashBytes(File.ReadAllBytes(PathSafety.CombineUnder(game, file.Path))), context + ": " + file.Path);
            Equal("a world", File.ReadAllText(Path.Combine(game, "saves", "My world", "level.dat")), context + ": the world");
        }

        ReleaseClient.HandlerForTests = host.Handler;
        try
        {
            Publish(0);
            Directory.CreateDirectory(Path.Combine(game, "config"));
            Choose("standard"); // 1.2.25: without a choice it would depend on this PC's graphics card (TestRendererDefaultAsync has made-up ones)
            await StartAsync("1. first start, normal version");
            Folder(0, false, "installed");
            Choose("true_vulkan");
            await StartAsync("2. true Vulkan chosen");
            Folder(0, true, "laid");
            await StartAsync("3. next start, the window is closed while the game loads", titleScreen: false);
            Folder(0, true, "stays laid");
            await StartAsync("4. one more try, no title screen again", titleScreen: false);
            Folder(0, true, "one more try");
            List<UpdateProgress> card = await StartAsync("5. the automatic way back");
            Folder(0, false, "went back");
            Equal(RendererText.DidNotStart, card[^1].Message, "the last text on the card");
            Choose("true_vulkan");
            await StartAsync("6. chosen again");
            Folder(0, true, "laid again");
            Publish(1);
            await StartAsync("7. a newer release while true Vulkan is laid");
            Folder(1, true, "updated");
            Choose("standard");
            await StartAsync("8. back to the normal version");
            Folder(1, false, "back");
            host.Down = true;
            Choose("true_vulkan");
            card = await StartAsync("9. chosen without internet");
            Folder(1, false, "without internet");
            Equal(RendererText.NeedsConnection, card[^1].Message, "the card says why nothing changed");
            Equal(ClosingSentenceProgress.ReadingMilliseconds, card[^1].DwellMilliseconds, "long enough to read");
            host.Down = false;
            await StartAsync("10. with internet again");
            Folder(1, true, "laid at last");

            // 1.2.30: with the newest release installed only its own list is read; anything to do takes every published release again.
            async Task WayAsync(string what, bool all, bool trueVulkan = true)
            {
                int before = File.ReadAllText(log).Length;
                await StartAsync(what);
                string said = File.ReadAllText(log)[before..];
                Equal(all, said.Contains("Checking all published releases...", StringComparison.Ordinal), what + ": which lists\n" + said);
                Folder(1, trueVulkan, what);
            }
            string core = PathSafety.CombineUnder(game, "mods/Cobblemon.jar"), state = Path.Combine(paths.InstallationDirectory, "state.json");
            await WayAsync("11. nothing to do", all: false);
            File.Delete(core);
            await WayAsync("12. a file is missing", all: true);
            await WayAsync("13. and is there again", all: false);
            byte[] wrong = File.ReadAllBytes(core);
            wrong[^1] ^= 1;
            File.WriteAllBytes(core, wrong);
            await WayAsync("14. a file of the right size with a wrong byte", all: true);
            Choose("standard");
            await WayAsync("15. the normal version again", all: false, trueVulkan: false);
            Choose("true_vulkan");
            await WayAsync("16. true Vulkan again, out of the store", all: false);
            string known = File.ReadAllText(state);
            Equal(true, known.Contains("fullyCheckedManifest", StringComparison.Ordinal), "the state says that everything was compared once");
            File.WriteAllText(state, System.Text.RegularExpressions.Regex.Replace(known, "\\s*\"fullyCheckedManifest\": \"[0-9a-f]+\",", ""));
            Equal(false, File.ReadAllText(state).Contains("fullyCheckedManifest", StringComparison.Ordinal), "a state of an older updater does not");
            await WayAsync("17. the first start after the updater's own update", all: true);
            await WayAsync("18. and the next one", all: false);
            File.WriteAllText(log + ".copy", File.ReadAllText(log));
        }
        finally
        {
            ReleaseClient.HandlerForTests = null;
            if (Directory.Exists(paths.LocalDataDirectory)) Directory.Delete(paths.LocalDataDirectory, recursive: true);
        }
    }

    private static List<(UpdateManifest, byte[])> MadeUpReleases()
    {
        byte[] sodium = ConvergenceFabricJar("sodium", "0.8.13"), newSodium = ConvergenceFabricJar("sodium", "0.8.14"), core = ConvergenceFabricJar("cobblemon", "1.8.2");
        byte[] vulkan = ConvergenceFabricJar("vulkanmod", "0.3.5"), voxy = ConvergenceFabricJar("voxy", "gl"), voxyVk = ConvergenceFabricJar("voxy", "vk");
        byte[] pack = PayloadBytes(300_000, 3), options = Encoding.UTF8.GetBytes("renderDistance:12\n");
        UpdateManifest Manifest(string version, byte[] sodiumJar) => new()
        {
            SchemaVersion = 1, ModpackId = BuildInfo.DefaultModpackId, Channel = "stable", Version = version, ReleaseTag = "modpack-v" + version, MinimumUpdaterVersion = "1.2.22",
            Files = [ConvergenceFile("mods/sodium.jar", sodiumJar), ConvergenceFile("mods/voxy-gl.jar", voxy), ConvergenceFile("mods/Cobblemon.jar", core), ConvergenceFile("resourcepacks/big.zip", pack)],
            SeedFiles = [ConvergenceFile("options.txt", options)],
            RendererSets = new RendererSets
            {
                TrueVulkan = new RendererSet
                {
                    Remove = [ConvergenceFile("mods/sodium.jar", sodiumJar), ConvergenceFile("mods/voxy-gl.jar", voxy)],
                    Add = [ConvergenceFile("mods/vulkanmod.jar", vulkan), ConvergenceFile("mods/voxy-vk.jar", voxyVk)]
                }
            }
        };
        var set = new Dictionary<string, byte[]> { ["options.txt"] = options, [RendererSetPolicy.PayloadPath("mods/vulkanmod.jar")] = vulkan, [RendererSetPolicy.PayloadPath("mods/voxy-vk.jar")] = voxyVk };
        UpdateManifest first = Manifest("1.0.81", sodium), second = Manifest("1.0.82", newSodium);
        second.SchemaVersion = 2;
        second.Base = new ManifestBase { Version = "1.0.81" };
        second.PayloadFiles = [ConvergenceFile("mods/sodium.jar", newSodium)];
        return
        [
            (first, ConvergenceZip(new(set) { ["mods/sodium.jar"] = sodium, ["mods/voxy-gl.jar"] = voxy, ["mods/Cobblemon.jar"] = core, ["resourcepacks/big.zip"] = pack })),
            (second, ConvergenceZip(new(set) { ["mods/sodium.jar"] = newSodium }))
        ];
    }

    // The publisher's own bytes, manifest and parts, untouched; only the signature is made with the test key.
    private static RemoteRelease HostStagedRelease(RendererHost host, string directory, ConvergenceTestSigner signer)
    {
        byte[] raw = File.ReadAllBytes(Path.Combine(directory, "cobble-music-update.json"));
        byte[] signature = signer.Sign(raw);
        UpdateManifest manifest = ManifestParser.VerifyAndParse(raw, signature);
        string url = $"https://example.invalid/renderer/{manifest.Version}/";
        var urls = new Dictionary<string, Uri>();
        foreach (PayloadPart part in manifest.Payload!.Parts)
        {
            urls[part.Name] = new Uri(url + part.Name);
            host.Files[url + part.Name] = File.ReadAllBytes(Path.Combine(directory, part.Name));
        }
        host.Files[url + "cobble-music-update.json"] = raw;
        host.Files[url + "cobble-music-update.sig"] = signature;
        ManifestParser.Validate(manifest, new UpdaterConfiguration(), urls);
        return new RemoteRelease(new GitHubRelease { TagName = manifest.ReleaseTag }, raw, signature, urls, manifest, HashBytes(raw));
    }
}

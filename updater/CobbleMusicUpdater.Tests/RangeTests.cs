using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CobbleMusicUpdater;

// 1.2.30: a small update downloads only the bytes of its few files (UpdateEngine.Ranges.cs, PayloadList.cs). Made-up packs with a test key,
// a made-up GitHub that counts every byte; every way something can go wrong has to end with the right files all the same.
internal static partial class Program
{
    private const string RangeSmall = "mods/small.jar", RangeOther = "mods/other.jar", RangeText = "config/words.txt", RangeBallast = "config/ballast.txt";

    private sealed class RangeHost(Dictionary<string, byte[]> files)
    {
        public List<(string Url, int From, int To)> Pieces { get; } = [];
        public int Whole { get; private set; }
        public long Sent { get; private set; }
        public bool NoRanges { get; init; }
        public bool WrongRange { get; init; }
        public bool DamagesFiles { get; init; }
        public bool DamagesList { get; init; }
        public int Cuts { get; set; }

        public HttpMessageHandler Handler() => new StubHttpHandler(request =>
        {
            string url = request.RequestUri!.ToString();
            if (!files.TryGetValue(url, out byte[]? bytes)) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) };
            RangeItemHeaderValue? range = request.Headers.Range?.Ranges.Single();
            lock (Pieces)
            {
                if (range?.To is null || NoRanges)
                {
                    Whole++;
                    Sent += bytes.Length;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                }
                int from = (int)range.From!.Value, to = (int)range.To.Value;
                byte[] piece = bytes[from..(to + 1)];
                bool list = Pieces.Count == 0 || piece.Length == PayloadList.TailBytes;
                // a file is damaged behind its own header, the list everywhere
                if (list ? DamagesList : DamagesFiles) for (int i = list ? 0 : 60; i < piece.Length; i += 97) piece[i] ^= 0x55;
                Pieces.Add((url, from, to));
                HttpContent content = new ByteArrayContent(piece);
                if (!list && Cuts > 0)
                {
                    Cuts--;
                    content = new StreamContent(new MemoryStream(piece, 0, piece.Length / 2));
                    content.Headers.ContentLength = piece.Length;
                    Sent -= piece.Length - piece.Length / 2;
                }
                Sent += piece.Length;
                content.Headers.ContentRange = new ContentRangeHeaderValue(from - (WrongRange ? 1 : 0), to - (WrongRange ? 1 : 0), bytes.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
            }
        });
    }

    private static async Task TestPayloadRangesAsync(string root)
    {
        await TestPayloadListAsync();
        TestLargeFiles(Path.Combine(root, "large"));
        await TestFileHashesAsync(Path.Combine(root, "hashes"));
        using var signer = new ConvergenceTestSigner();
        try
        {
            const int one = 64 * 1024 * 1024, many = 64 * 1024;
            await RangeUpdateAsync(root, "one part", signer, one, CompressionLevel.NoCompression, files => new(files), alone: true);
            await RangeUpdateAsync(root, "many parts", signer, many, CompressionLevel.NoCompression, files => new(files), alone: true);
            await RangeUpdateAsync(root, "packed", signer, one, CompressionLevel.Optimal, files => new(files), alone: true);
            await RangeUpdateAsync(root, "cut line", signer, one, CompressionLevel.Optimal, files => new(files) { Cuts = 1 }, alone: true);
            await RangeUpdateAsync(root, "no ranges", signer, many, CompressionLevel.Optimal, files => new(files) { NoRanges = true }, alone: false);
            await RangeUpdateAsync(root, "wrong range", signer, one, CompressionLevel.Optimal, files => new(files) { WrongRange = true }, alone: false);
            await RangeUpdateAsync(root, "damaged files", signer, one, CompressionLevel.Optimal, files => new(files) { DamagesFiles = true }, alone: false);
            await RangeUpdateAsync(root, "damaged stored files", signer, one, CompressionLevel.NoCompression, files => new(files) { DamagesFiles = true }, alone: false);
            await RangeUpdateAsync(root, "damaged list", signer, one, CompressionLevel.Optimal, files => new(files) { DamagesList = true }, alone: false);
            await TestRangesForTrueVulkanAsync(Path.Combine(root, "true-vulkan"), signer);
        }
        finally
        {
            ReleaseClient.HandlerForTests = null;
        }
        Console.WriteLine("Small download checks passed: only the needed bytes of one part and of many, stored and packed, a cut line, true Vulkan's jars; "
            + "a server without ranges, a wrong range, damaged files and a damaged list all end with the whole package and the right files.");
    }

    // A player on 1.0.91 gets 1.0.92, which changes two small files; its payload also carries nine megabytes this player does not need.
    private static async Task RangeUpdateAsync(string root, string name, ConvergenceTestSigner signer, int partSize, CompressionLevel level,
        Func<Dictionary<string, byte[]>, RangeHost> make, bool alone)
    {
        UpdaterPaths paths = Paths(Path.Combine(root, name.Replace(' ', '-')));
        Directory.CreateDirectory(paths.MinecraftDirectory);
        Directory.CreateDirectory(paths.LocalDataDirectory);
        var configuration = new UpdaterConfiguration { AllowedRoots = ["mods", "config", "resourcepacks"] };
        byte[] ballast = PayloadBytes(9 * 1024 * 1024 + 123, 5), other = ConvergenceFabricJar("other", "1");
        byte[] Words(int version) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 4000).Select(i => $"line {i} of version {version}\n")));
        var store = new RendererHost();

        RemoteRelease Publish(string version, byte[] small, byte[] words, RemoteRelease? before)
        {
            Dictionary<string, byte[]> files = new() { [RangeSmall] = small, [RangeOther] = other, [RangeText] = words };
            var manifest = new UpdateManifest
            {
                SchemaVersion = before is null ? 1 : 2, ModpackId = BuildInfo.DefaultModpackId, Channel = "stable", Version = version,
                ReleaseTag = "modpack-v" + version, MinimumUpdaterVersion = "1.2.22",
                Files = files.Select(pair => ConvergenceFile(pair.Key, pair.Value)).ToList(), SeedFiles = [ConvergenceFile(RangeBallast, ballast)]
            };
            Dictionary<string, byte[]> payload = new(files);
            if (before is not null)
            {
                manifest.Base = new ManifestBase { Version = before.Manifest.Version, ManifestSha256 = before.ManifestSha256 };
                manifest.PayloadFiles = manifest.Files.Where(file => file.Path != RangeOther).Select(Copy).ToList();
                payload.Remove(RangeOther);
            }
            // The two needed files lie on both sides of the ballast.
            Dictionary<string, byte[]> ordered = new() { [RangeSmall] = payload[RangeSmall], [RangeBallast] = ballast, [RangeText] = payload[RangeText] };
            foreach ((string path, byte[] bytes) in payload) ordered[path] = bytes;
            return HostRelease(store, manifest, RangeZip(ordered, level), signer, configuration, partSize);
        }

        async Task<(List<string> Logs, List<UpdateProgress> Card)> StartAsync(params RemoteRelease[] catalog)
        {
            var logs = new List<string>();
            var card = new CapturedUpdateProgress();
            await new UpdateEngine(paths, configuration, logs.Add, card, verifiedCatalog: catalog).CheckAndUpdateAsync([], false, NoCancellation);
            return (logs, card.Updates);
        }

        RemoteRelease first = Publish("1.0.91", ConvergenceFabricJar("small", "1"), Words(1), null);
        var plain = new RangeHost(store.Files);
        ReleaseClient.HandlerForTests = plain.Handler;
        await StartAsync(first);
        Equal(0, plain.Pieces.Count, name + ": a first install needs nearly everything and takes the whole parts");
        Equal(true, plain.Whole > 0, name + ": by download");

        byte[] small = ConvergenceFabricJar("small", "2"), words = Words(2);
        RemoteRelease second = Publish("1.0.92", small, words, first);
        RangeHost host = make(store.Files);
        ReleaseClient.HandlerForTests = host.Handler;
        (List<string> logs, List<UpdateProgress> card) = await StartAsync(first, second);
        void Same(string path, byte[] bytes) => Equal(true, File.ReadAllBytes(PathSafety.CombineUnder(paths.MinecraftDirectory, path)).AsSpan().SequenceEqual(bytes), $"{name}: {path}");
        Same(RangeSmall, small);
        Same(RangeText, words);
        Same(RangeOther, other);
        Same(RangeBallast, ballast);
        Equal("1.0.92", LocalStateStore.LoadState(paths).Version, name + ": on the new version");
        string work = Path.Combine(paths.LocalDataDirectory, "staging", second.ManifestSha256);
        Equal(false, Directory.Exists(Path.Combine(work, "ranges")), name + ": nothing of the pieces is left behind");
        if (alone)
        {
            Equal(0, host.Whole, name + ": no whole part was downloaded: " + string.Join(" | ", logs));
            Equal(true, host.Sent < PayloadList.TailBytes * 2 + 200_000, $"{name}: {host.Sent:N0} bytes instead of {second.Manifest.Payload!.Size:N0}");
            Equal(true, logs.Any(line => line.StartsWith("Getting only what is needed of 1.0.92: 2 files", StringComparison.Ordinal)), name + ": the log says so");
            Equal(false, File.Exists(Path.Combine(work, "payload.zip")), name + ": and no package stays on the disk");
            UpdateProgress last = card.Last(update => update.Phase == UpdatePhase.Downloading);
            Equal(true, last.TotalBytes > 0 && last.CompletedBytes == last.TotalBytes && last.TotalBytes < 400_000, $"{name}: the card counts to the end ({last.CompletedBytes} of {last.TotalBytes})");
            Equal(true, card.Where(update => update.TotalBytes > 0 && update.Phase == UpdatePhase.Downloading).All(update => update.TotalBytes == last.TotalBytes), name + ": and says the right number from the beginning");
            Equal(true, logs.Any(line => line.Contains("1.0.92 (", StringComparison.Ordinal) && line.Contains("; 0.", StringComparison.Ordinal) && line.EndsWith(" MiB to download.", StringComparison.Ordinal)), name + ": in the log too: " + string.Join(" | ", logs));
        }
        else
        {
            Equal(second.Manifest.Payload!.Parts.Count + (host.NoRanges ? 1 : 0), host.Whole, name + ": then the whole parts, each once: " + string.Join(" | ", logs));
            Equal(true, logs.Any(line => line.Contains("its whole package is downloaded instead", StringComparison.Ordinal)), name + ": the log says why");
            UpdateProgress last = card.Last(update => update.Phase == UpdatePhase.Downloading);
            Equal(second.Manifest.Payload.Size, last.TotalBytes, name + ": the card counts the whole package again");
        }
        host = new RangeHost(store.Files);
        ReleaseClient.HandlerForTests = host.Handler;
        await StartAsync(first, second);
        Equal(0, host.Whole + host.Pieces.Count, name + ": the next start downloads nothing");
    }

    // True Vulkan's jars alone, out of a payload with a large pack beside them.
    private static async Task TestRangesForTrueVulkanAsync(string root, ConvergenceTestSigner signer)
    {
        RendererFixture f = NewRendererFixture(root, signer);
        f.Managed[TvPack] = PayloadBytes(9 * 1024 * 1024, 11);
        RemoteRelease release = PublishRenderer(f, "1.0.91");
        await StartGameAsync(f);
        File.Delete(Path.Combine(f.Paths.LocalDataDirectory, "staging", release.ManifestSha256, "payload.zip"));
        var host = new RangeHost(f.Host.Files);
        ReleaseClient.HandlerForTests = host.Handler;
        Choose(f, "true_vulkan");
        List<string> logs = await StartGameAsync(f);
        SameFolder(f, trueVulkan: true, "true Vulkan is laid out of a few pieces");
        Equal(0, host.Whole, "without a whole part: " + string.Join(" | ", logs));
        Equal(true, host.Pieces.Count > 0 && host.Sent < PayloadList.TailBytes * 2 + 100_000, $"{host.Sent:N0} bytes for four jars");
    }

    // The music packs: taken as the same file only with the same size, date and place, for a week.
    private static void TestLargeFiles(string root)
    {
        UpdaterPaths paths = Paths(root);
        Directory.CreateDirectory(paths.LocalDataDirectory);
        string pack = Path.Combine(root, "music.zip"), book = Path.Combine(paths.LocalDataDirectory, "large-files.json");
        File.WriteAllBytes(pack, [1, 2, 3]);
        Equal<string?>(null, new LargeFiles(paths).Known(pack), "never compared");
        new LargeFiles(paths).Remember([(pack, "ab")]);
        Equal("ab", new LargeFiles(paths).Known(pack), "compared a moment ago");
        DateTime date = File.GetLastWriteTimeUtc(pack);
        File.WriteAllBytes(pack, [1, 2, 4]);
        File.SetLastWriteTimeUtc(pack, date.AddSeconds(5));
        Equal<string?>(null, new LargeFiles(paths).Known(pack), "another date");
        File.SetLastWriteTimeUtc(pack, date);
        Equal("ab", new LargeFiles(paths).Known(pack), "the date is what it goes by");
        File.WriteAllBytes(pack, [1, 2, 3, 4]);
        File.SetLastWriteTimeUtc(pack, date);
        Equal<string?>(null, new LargeFiles(paths).Known(pack), "another size");
        File.WriteAllBytes(pack, [1, 2, 3]);
        File.SetLastWriteTimeUtc(pack, date);
        List<LargeFiles.Entry> entries = System.Text.Json.JsonSerializer.Deserialize<List<LargeFiles.Entry>>(File.ReadAllBytes(book))!;
        File.WriteAllBytes(book, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(entries.Select(entry => entry with { Compared = DateTimeOffset.UtcNow.AddDays(-8) })));
        Equal<string?>(null, new LargeFiles(paths).Known(pack), "a week ago");
        File.WriteAllText(book, "nonsense");
        Equal<string?>(null, new LargeFiles(paths).Known(pack), "a damaged book is an empty one");
        Equal(false, LargeFiles.Counts(new ManifestFile { Path = "mods/large.jar", Size = 900_000_000 }), "never a mod");
        Equal(false, LargeFiles.Counts(new ManifestFile { Path = "resourcepacks/small.zip", Size = 200_000_000 }), "never a smaller pack");
        Equal(true, LargeFiles.Counts(new ManifestFile { Path = "resourcepacks/music.zip", Size = 900_000_000 }), "a music pack");
    }

    private static async Task TestFileHashesAsync(string root)
    {
        Directory.CreateDirectory(root);
        var files = Enumerable.Range(0, 60).ToDictionary(i => Path.Combine(root, $"f{i}"), i => PayloadBytes(i * i * 1500, i + 1));
        foreach ((string path, byte[] bytes) in files) File.WriteAllBytes(path, bytes);
        using var locked = new FileStream(Path.Combine(root, "f7"), FileMode.Open, FileAccess.Read, FileShare.None);
        int last = 0;
        IReadOnlyDictionary<string, string> hashes = await FileHashes.CalculateAsync([.. files.Keys, Path.Combine(root, "missing")], done => last = done, NoCancellation);
        Equal(61, last, "every file is counted");
        Equal(59, hashes.Count, "all but the locked and the missing one have an answer");
        foreach ((string path, string sha256) in hashes) Equal(HashBytes(files[path]), sha256, path);
        using var stopped = new CancellationTokenSource();
        await ThrowsAsync<OperationCanceledException>(() => FileHashes.CalculateAsync([.. files.Keys.Where(path => !path.EndsWith("f7"))], done => { if (done == 3) stopped.Cancel(); }, stopped.Token));
    }

    private static async Task TestPayloadListAsync()
    {
        var files = new Dictionary<string, byte[]> { ["a/stored.bin"] = PayloadBytes(3000, 1), ["words.txt"] = Encoding.UTF8.GetBytes(new string('w', 5000)), ["größe.txt"] = [1, 2, 3] };
        byte[] zip = RangeZip(files, CompressionLevel.Optimal);
        Task<List<PayloadEntry>> List(byte[] bytes) => PayloadList.ReadAsync(bytes.Length, (offset, count) => Task.FromResult(bytes.AsSpan((int)offset, count).ToArray()));
        List<PayloadEntry> list = await List(zip);
        Equal("a/stored.bin,words.txt,größe.txt", string.Join(",", list.Select(entry => entry.Name)), "names in the order of the payload");
        foreach (PayloadEntry entry in list)
        {
            byte[] piece = zip[(int)entry.Start..(int)entry.End];
            using Stream input = PayloadList.Open(new MemoryStream(piece), entry.Start, entry);
            using var output = new MemoryStream();
            input.CopyTo(output);
            Equal(true, output.ToArray().AsSpan().SequenceEqual(files[entry.Name]), "the bytes of " + entry.Name);
        }
        PayloadEntry words = list[1];
        Throws<InvalidDataException>(() => { using Stream input = PayloadList.Open(new MemoryStream(zip), 0, words with { Size = 4999 }); input.CopyTo(Stream.Null); });
        Throws<InvalidDataException>(() => PayloadList.Open(new MemoryStream(zip), 0, words with { Packed = words.Packed + 100_000 }));
        Throws<InvalidDataException>(() => PayloadList.Open(new MemoryStream(zip), 0, words with { Method = 12 }));
        foreach ((int at, byte value) in new (int, byte)[] { (zip.Length - 22, 0), (zip.Length - 18, 1), (zip.Length - 12, 9), (zip.Length - 10, 0xFF), (zip.Length - 6, 1), ((int)list[2].End, 0) })
        {
            byte[] broken = zip.ToArray();
            broken[at] = value;
            Throws<InvalidDataException>(() => List(broken).GetAwaiter().GetResult());
        }
    }

    private static byte[] RangeZip(Dictionary<string, byte[]> files, CompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach ((string path, byte[] bytes) in files)
            {
                ZipArchiveEntry entry = archive.CreateEntry(path, level);
                entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using Stream stream = entry.Open();
                stream.Write(bytes);
            }
        return output.ToArray();
    }
}

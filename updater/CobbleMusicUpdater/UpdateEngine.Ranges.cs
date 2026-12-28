namespace CobbleMusicUpdater;

// 1.2.30 (Kewz, 2026-12-27: "I feel like we should be able to create and push updates faster"): only the bytes of the needed files are
// downloaded, not the whole payload around them. PayloadList.cs says why that is as safe as before.
internal sealed partial class UpdateEngine
{
    // Below this a whole payload is as quick as its list and a stretch of it.
    private const long RangesFromPayloadBytes = 8L * 1024 * 1024;
    // Two needed files with no more than this between them come in one request.
    private const long RangesGapBytes = 512L * 1024;

    // From three quarters on the whole package is taken: it can be continued at the next start when the line breaks.
    private static long MostOf(UpdatePayload payload) => payload.Size / 4 * 3;

    // The needed files of one release and where they lie in its payload; neighbours are one stretch.
    private sealed record RangePlan(RemoteRelease Origin, List<List<(ManifestFile File, PayloadEntry Entry)>> Stretches, long Total);

    // `wanted`: the files under their names in the payload. Null: the caller downloads the whole parts as before, because most of the
    // payload is needed anyway or because its list is not as expected.
    private async Task<RangePlan?> PlanRangesAsync(ReleaseClient client, RemoteRelease origin, IReadOnlyList<(string Name, ManifestFile File)> wanted,
        CancellationToken token)
    {
        UpdatePayload payload = origin.Manifest.Payload!;
        if (payload.Size < RangesFromPayloadBytes || wanted.Sum(item => item.File.Size) > MostOf(payload)) return null;
        try
        {
            List<PayloadEntry> list = await PayloadList.ReadAsync(payload.Size, async (offset, count) =>
            {
                using var bytes = new MemoryStream(count);
                await FetchRangeAsync(client, origin, offset, count, bytes, null, token);
                return bytes.ToArray();
            });
            var needed = new List<(ManifestFile File, PayloadEntry Entry)>();
            foreach ((string name, ManifestFile file) in wanted)
            {
                PayloadEntry[] entries = list.Where(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (entries.Length != 1 || entries[0].Size != file.Size || entries[0].IsLink) throw new InvalidDataException($"its list has no exact {name}");
                needed.Add((file, entries[0]));
            }
            needed.Sort((a, b) => a.Entry.Start.CompareTo(b.Entry.Start));
            var stretches = new List<List<(ManifestFile File, PayloadEntry Entry)>>();
            foreach ((ManifestFile File, PayloadEntry Entry) item in needed)
            {
                if (stretches.Count > 0 && item.Entry.Start - stretches[^1][^1].Entry.End <= RangesGapBytes) stretches[^1].Add(item);
                else stretches.Add([item]);
            }
            long total = stretches.Sum(files => files[^1].Entry.End - files[0].Entry.Start);
            return total > MostOf(payload) ? null : new RangePlan(origin, stretches, total);
        }
        catch (Exception exception) when (IsRangeFailure(exception, token))
        {
            _log($"The list of {origin.Manifest.Version} cannot be used ({exception.Message}); its whole package is downloaded instead.");
            return null;
        }
    }

    // Hands every file of the plan to `take`, which writes and verifies it. `report` gets the bytes so far and what came over the network.
    // False: the caller downloads the whole parts; files that were taken by then are taken again.
    private async Task<bool> TakeByRangesAsync(ReleaseClient client, RangePlan plan, Func<ManifestFile, Stream, Task> take, Action<long, long> report,
        CancellationToken token)
    {
        string work = Path.Combine(PayloadFolder(plan.Origin), "ranges");
        try
        {
            PathSafety.AssertNoReparsePointsOnTargetPath(_paths.LocalDataDirectory, Path.Combine(work, "stretch"));
            Directory.CreateDirectory(work);
            _log($"Getting only what is needed of {plan.Origin.Manifest.Version}: {plan.Stretches.Sum(files => files.Count)} files, "
                + $"{plan.Total / 1024:N0} of {plan.Origin.Manifest.Payload!.Size / 1024:N0} KiB.");
            long done = 0;
            report(0, 0);
            foreach (List<(ManifestFile File, PayloadEntry Entry)> files in plan.Stretches)
            {
                long start = files[0].Entry.Start;
                await using var stretch = new FileStream(Path.Combine(work, "stretch"), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 256 * 1024);
                await FetchRangeAsync(client, plan.Origin, start, files[^1].Entry.End - start, stretch, bytes => report(done += bytes, done), token);
                foreach ((ManifestFile file, PayloadEntry entry) in files)
                {
                    token.ThrowIfCancellationRequested();
                    await using Stream input = PayloadList.Open(stretch, start, entry);
                    await take(file, input);
                }
            }
            return true;
        }
        catch (Exception exception) when (IsRangeFailure(exception, token))
        {
            _log($"The needed files of {plan.Origin.Manifest.Version} did not come alone ({exception.Message}); its whole package is downloaded instead.");
            return false;
        }
        finally
        {
            TryDeleteDirectory(work);
        }
    }

    // Bytes of the payload, wherever its parts are cut.
    private static async Task FetchRangeAsync(ReleaseClient client, RemoteRelease origin, long offset, long count, Stream destination,
        Action<int>? received, CancellationToken token)
    {
        long partStart = 0;
        foreach (PayloadPart part in origin.Manifest.Payload!.Parts)
        {
            long from = Math.Max(offset, partStart), to = Math.Min(offset + count, partStart + part.Size);
            if (from < to) await client.DownloadStretchAsync(origin.AssetUrls[part.Name], from - partStart, to - from, part.Size, destination, received, token);
            partStart += part.Size;
        }
    }

    private static bool IsRangeFailure(Exception exception, CancellationToken token) => !token.IsCancellationRequested
        && exception is InvalidDataException or IOException or UnauthorizedAccessException or HttpRequestException or TimeoutException or OperationCanceledException;
}

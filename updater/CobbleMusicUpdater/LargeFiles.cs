using System.Text.Json;

namespace CobbleMusicUpdater;

// 1.2.30. The two music packs are 4.8 of the pack's 7.6 GB and have not changed for months; the SHA-256 of the larger one alone holds a start for
// ten seconds on a processor without SHA instructions. So a resource pack of this size that was compared by content is taken as the same file
// while its size, its date and its place are the same, for a week; then it is compared again. Everything else is compared at every start.
internal sealed class LargeFiles
{
    private const long FromBytes = 256L * 1024 * 1024;
    private static readonly TimeSpan Trusted = TimeSpan.FromDays(7);

    internal sealed record Entry(string Path, long Size, long Written, long Created, string Sha256, DateTimeOffset Compared);

    private readonly string _path;
    private readonly List<Entry> _entries;

    internal LargeFiles(UpdaterPaths paths)
    {
        _path = Path.Combine(paths.LocalDataDirectory, "large-files.json");
        try
        {
            _entries = File.Exists(_path) && new FileInfo(_path).Length < 1024 * 1024
                ? (JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(_path)) ?? []).Where(entry => entry is { Path: not null, Sha256: not null }).ToList() : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _entries = [];
        }
    }

    internal static bool Counts(ManifestFile file) => file.Size >= FromBytes && file.Path.StartsWith("resourcepacks/", StringComparison.OrdinalIgnoreCase);

    // The hash this file had when it was compared last; null: compare it.
    internal string? Known(string local)
    {
        var file = new FileInfo(local);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return file.Exists ? _entries.FirstOrDefault(entry => entry.Path.Equals(local, StringComparison.OrdinalIgnoreCase) && entry.Size == file.Length
            && entry.Written == file.LastWriteTimeUtc.Ticks && entry.Created == file.CreationTimeUtc.Ticks
            && entry.Compared <= now && now - entry.Compared < Trusted)?.Sha256 : null;
    }

    internal void Remember(IEnumerable<(string Local, string Sha256)> compared)
    {
        bool changed = false;
        foreach ((string local, string sha256) in compared)
        {
            var file = new FileInfo(local);
            if (!file.Exists) continue;
            _entries.RemoveAll(entry => entry.Path.Equals(local, StringComparison.OrdinalIgnoreCase));
            _entries.Add(new Entry(local, file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks, sha256, DateTimeOffset.UtcNow));
            changed = true;
        }
        if (!changed) return;
        try
        {
            File.WriteAllBytes(_path + ".new", JsonSerializer.SerializeToUtf8Bytes(_entries));
            File.Move(_path + ".new", _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Then the next start compares them again.
        }
    }
}

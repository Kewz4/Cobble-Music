using System.IO.Compression;
using System.Text;

namespace CobbleMusicUpdater;

// 1.2.30. The payload of a release is one zip of about 90 MB, and a small update needs one or two files of it; the rest is the optional
// mod, the first-install defaults and true Vulkan's jars. So the zip's own list is read first (its last bytes), and then only the stretches
// that hold the needed files (UpdateEngine.Ranges.cs). A stretch cannot be compared with the signed hash of a whole part, so nothing that
// is read here is trusted: every file that comes out is compared with its own signed size and SHA-256 before it is used, and never more
// than its signed size is unpacked. Whatever looks unusual ends it, and the whole parts are downloaded as before.
internal sealed record PayloadEntry(string Name, int Method, long Packed, long Size, uint Attributes, long Start, long End)
{
    internal bool IsLink => ((Attributes >> 16) & 0xF000) == 0xA000;
}

internal static class PayloadList
{
    internal const int TailBytes = 256 * 1024;
    private const int EndRecordBytes = 22, EntryBytes = 46, HeaderBytes = 30, MaximumListBytes = 32 * 1024 * 1024;

    // `read` gives exactly the bytes at an offset of the payload.
    internal static async Task<List<PayloadEntry>> ReadAsync(long length, Func<long, int, Task<byte[]>> read)
    {
        int tail = (int)Math.Min(length, TailBytes);
        long tailStart = length - tail;
        byte[] last = await read(tailStart, tail);
        int end = last.Length - EndRecordBytes;
        while (end >= 0 && !(Four(last, end) == 0x06054b50 && end + EndRecordBytes + Two(last, end + 20) == last.Length)) end--;
        if (end < 0) throw new InvalidDataException("its list has no end");
        int count = Two(last, end + 10);
        long size = Four(last, end + 12), start = Four(last, end + 16);
        // Several disks, a zip64 list or anything between the list and its end: not one of ours.
        if (Two(last, end + 4) != 0 || Two(last, end + 6) != 0 || Two(last, end + 8) != count || size > MaximumListBytes || start + size != tailStart + end)
            throw new InvalidDataException("its list is not a plain one");

        byte[] list = start >= tailStart ? last.AsSpan((int)(start - tailStart), (int)size).ToArray() : await read(start, (int)size);
        var entries = new List<PayloadEntry>(count);
        int at = 0;
        for (int i = 0; i < count; i++)
        {
            if (at + EntryBytes > list.Length || Four(list, at) != 0x02014b50) throw Damaged();
            int name = Two(list, at + 28), more = Two(list, at + 30) + Two(list, at + 32);
            long packed = Four(list, at + 20), plain = Four(list, at + 24), header = Four(list, at + 42);
            if (at + EntryBytes + name + more > list.Length || (Two(list, at + 8) & 1) != 0 || header >= start || packed > start || plain == uint.MaxValue) throw Damaged();
            entries.Add(new PayloadEntry(Encoding.UTF8.GetString(list, at + EntryBytes, name), Two(list, at + 10), packed, plain, Four(list, at + 38), header, start));
            at += EntryBytes + name + more;
        }
        if (at != list.Length) throw Damaged();
        // A file ends where the next one begins; its own header and a trailing descriptor lie in between.
        entries.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 0; i + 1 < entries.Count; i++) entries[i] = entries[i] with { End = entries[i + 1].Start };
        return entries;
    }

    // One file out of a stretch that begins at `stretchStart` of the payload, unpacked. The stretch stays open.
    internal static Stream Open(Stream stretch, long stretchStart, PayloadEntry entry)
    {
        var header = new byte[HeaderBytes];
        stretch.Position = entry.Start - stretchStart;
        stretch.ReadExactly(header);
        long data = entry.Start + HeaderBytes + Two(header, 26) + Two(header, 28);
        if (Four(header, 0) != 0x04034b50 || Two(header, 8) != entry.Method || data + entry.Packed > entry.End) throw Damaged();
        stretch.Position = data - stretchStart;
        var packed = new LimitedStream(stretch, entry.Packed, endsThere: true);
        return entry.Method switch
        {
            0 when entry.Packed == entry.Size => packed,
            8 => new LimitedStream(new DeflateStream(packed, CompressionMode.Decompress), entry.Size, endsThere: false),
            _ => throw Damaged()
        };
    }

    private static InvalidDataException Damaged() => new("its list is damaged");
    private static int Two(byte[] bytes, int at) => bytes[at] | bytes[at + 1] << 8;
    private static uint Four(byte[] bytes, int at) => (uint)(bytes[at] | bytes[at + 1] << 8 | bytes[at + 2] << 16) | (uint)bytes[at + 3] << 24;

    // The first `limit` bytes of what follows in the source. The packed bytes of a file simply end there; an unpacked file that is longer
    // than its list says is refused.
    private sealed class LimitedStream(Stream source, long limit, bool endsThere) : Stream
    {
        private long _left = limit;

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            if (_left == 0)
            {
                Span<byte> one = stackalloc byte[1];
                if (endsThere || source.Read(one) == 0) return 0;
                throw Damaged();
            }
            int read = source.Read(buffer[..(int)Math.Min(buffer.Length, _left)]);
            _left -= read;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !endsThere) source.Dispose(); // the unpacker; the packed bytes below it belong to the stretch
            base.Dispose(disposing);
        }
    }
}

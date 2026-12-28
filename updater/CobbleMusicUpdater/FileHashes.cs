using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CobbleMusicUpdater;

// 1.2.30. Every start compares the whole pack (7.6 GB) with the signed list, and an update does it once more before it is final. Reading that
// takes an SSD four seconds; the SHA-256 of it takes one core of a processor without SHA instructions half a minute. So several files are read
// and calculated side by side, the largest first. A disk that has to move its head for every file keeps one reader, as before.
internal static class FileHashes
{
    // The hash of every file that can be read. One that cannot is not in the answer; the caller's own look at it then says why.
    internal static async Task<IReadOnlyDictionary<string, string>> CalculateAsync(IReadOnlyCollection<string> paths, Action<int>? done, CancellationToken token)
    {
        var answers = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0) return answers;
        var files = paths.Select(path => new FileInfo(path)).OrderByDescending(file => file.Exists ? file.Length : 0).ToList();
        int side = Seeks.CostNothing(files[0].FullName) ? Math.Clamp(Environment.ProcessorCount / 2, 1, 6) : 1, count = 0;
        var gate = new Lock();
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = side, CancellationToken = token }, async (file, stop) =>
        {
            try
            {
                answers[file.FullName] = await PathSafety.Sha256Async(file.FullName, stop);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
            lock (gate) done?.Invoke(++count);
        });
        return answers;
    }

    // What Windows knows of the drive below a path. A drive that does not say counts as one with a head.
    private static class Seeks
    {
        internal static bool CostNothing(string path)
        {
            string? root = Path.GetPathRoot(path);
            if (root is not [_, ':', ..]) return false;
            using SafeFileHandle drive = CreateFileW(@"\\.\" + root[..2], 0, 3, 0, 3, 0, 0);
            var question = new Question { Property = 7 }; // StorageDeviceSeekPenaltyProperty
            return !drive.IsInvalid && DeviceIoControl(drive, 0x2D1400, question, Marshal.SizeOf<Question>(), out Answer answer, Marshal.SizeOf<Answer>(), out int got, 0)
                && got >= 9 && answer.Penalty == 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Question { public int Property, Kind; public byte More; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Answer { public uint Version, Size; public byte Penalty; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint how, uint flags, nint template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint code, in Question question, int questionBytes, out Answer answer, int answerBytes, out int got, nint overlapped);
    }
}

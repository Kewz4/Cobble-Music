namespace CobbleMusicUpdater;

internal enum UpdatePhase
{
    Checking,
    VerifyingRelease,
    UpdateAvailable,
    Downloading,
    Reassembling,
    Validating,
    Applying,
    Complete,
    Fallback,
    Blocked,
    // [lock-v2] Waiting for another updater that holds update.lock (countdown in Detail).
    Waiting,
    // [lock-v2] Waiting, and the card offers "Stop it and continue".
    WaitingCanStop,


    // 1.2.18 jvm track: status texts of the memory-settings feature (JvmSettings/JvmSettingsText.cs).
    MemorySettings,
    // 1.2.29: the Prism update's own texts (PrismUpdate/PrismUpdateText.cs); they always bring their second line.
    PrismUpdate
}

internal sealed record UpdateProgress(
    UpdatePhase Phase,
    string Message,
    long CompletedBytes = 0,
    long TotalBytes = 0,
    int CurrentItem = 0,
    int TotalItems = 0,
    long NetworkBytes = 0)
{
    // [lock-v2] Optional second line for the card; null keeps the phase's standard detail text.
    public string? Detail { get; init; }
    // 1.2.24: how long the card stays when this is its last text; 0 keeps the usual short moment.
    public int DwellMilliseconds { get; init; }
}

internal readonly record struct PartDownloadProgress(
    long DownloadedBytes,
    long NetworkBytes);

internal sealed class DownloadProgressScope
{
    internal DownloadProgressScope(long totalBytes)
    {
        if (totalBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalBytes));
        }
        TotalBytes = totalBytes;
    }

    internal long CompletedBytes { get; private set; }
    internal long TotalBytes { get; private set; }
    internal long NetworkBytes { get; private set; }

    internal void ExcludeSkippedPayload(long bytes)
    {
        if (bytes < 0 || bytes > TotalBytes - CompletedBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(bytes));
        }
        TotalBytes -= bytes;
    }

    // What was left out has to be downloaded after all.
    internal void IncludeAgain(long bytes) => TotalBytes = checked(TotalBytes + bytes);

    internal UpdateProgress ForPart(PartDownloadProgress partProgress) =>
        UpdateEngine.CreateDownloadProgress(
            CompletedBytes,
            TotalBytes,
            NetworkBytes,
            partProgress);

    internal void CompletePart(long partSize, long partNetworkBytes)
    {
        if (partSize < 0 || partSize > TotalBytes - CompletedBytes || partNetworkBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(partSize));
        }
        CompletedBytes = checked(CompletedBytes + partSize);
        NetworkBytes = checked(NetworkBytes + partNetworkBytes);
    }
}

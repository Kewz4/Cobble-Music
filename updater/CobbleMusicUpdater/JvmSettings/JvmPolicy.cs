namespace CobbleMusicUpdater;

/// <summary>A heap tier chosen from physical RAM. <see cref="IsBelowMinimum"/> tiers never change memory settings.</summary>
/// <see cref="LowMemory"/> marks the tier that gets a heap but under what the pack needs (the player is told plainly).
/// <see cref="LowerAboveMiB"/> (0 = never): a heap above it does not fit into such a PC and is lowered to the tier's value, once.
internal sealed record JvmHeapTier(string Name, int MaxMemAllocMiB, int MinMemAllocMiB, bool LowMemory = false, int LowerAboveMiB = 0)
{
    public bool IsBelowMinimum => MaxMemAllocMiB == 0;

    public bool IsTooMuch(int heapMiB) => LowerAboveMiB > 0 && heapMiB > LowerAboveMiB;
}

/// <summary>One JVM argument the policy adds when its key is absent from the player's effective JvmArgs.</summary>
internal sealed record JvmPolicyFlag(string Token, string Key, bool IsGcGroup, bool IsGcLog, bool IsG1Word = false);

/// <summary>The desired state D for one PC: the heap floor and Xms from the tier, plus the flag list.</summary>
internal sealed record JvmDesiredState(int PolicyVersion, JvmHeapTier Tier, IReadOnlyList<JvmPolicyFlag> Flags)
{
    public int XmxFloorMiB => Tier.MaxMemAllocMiB;
    public int XmsMiB => Tier.MinMemAllocMiB;
}

/// <summary>
/// Policy version 4, compiled into the exe (jvm-args FINDINGS section 7; version 2, Nov 27 2026: the tiers raised after the
/// heap games of Nov 22, which found that the whole pack needs about 10 GiB of heap; version 3, Dec 24 2026: words that make
/// the game smoother after joining - G1 starts marking later, the quick translator starts earlier and the code memory is
/// bigger; version 4, Dec 25 2026: 8 GiB instead of 10 for a PC with 16 GB, and a larger value there is lowered once). Nothing
/// here is read from remote or local data:
/// changing the policy means shipping a new signed updater, and bumping <see cref="PolicyVersion"/> resets the loop guard.
/// </summary>
internal static class JvmPolicy
{
    public const int PolicyVersion = 4;
    private const ulong GiB = 1024UL * 1024 * 1024;

    /// <summary>The GC log output. Relative to the game's working directory (INST_MC_DIR), which must contain logs/.</summary>
    public const string GcLogToken = "-Xlog:gc*,stringdedup*=info:file=logs/gc.log:time,uptime,level,tags:filecount=5,filesize=20M";

    /// <summary>
    /// Words an earlier policy wrote with another value. They do not count as the player's own; the new value goes behind them
    /// and wins (HotSpot takes the last one).
    /// </summary>
    public static readonly IReadOnlySet<string> FormerTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "-XX:G1ReservePercent=15"
    };

    /// <summary>
    /// The four code memory sizes belong together: Java refuses to start when the parts do not add up to the whole, so they are
    /// added only when the player's line has none of them.
    /// </summary>
    public static readonly IReadOnlySet<string> CodeSizeKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "ReservedCodeCacheSize", "NonNMethodCodeHeapSize", "ProfiledCodeHeapSize", "NonProfiledCodeHeapSize"
    };

    // The GC group is suppressed as a whole when the player already selects any collector (section 8): the G1 tuning flags
    // mean nothing on another collector, and a second selector is fatal at JVM start. The one exception: with G1 alone selected
    // by -XX:+UseG1GC (ours since policy 1) the words only G1 knows (IsG1Word) are still added. UseStringDeduplication is kept
    // in the group on purpose: it is harmless on G1/ZGC/Shenandoah, but not every collector a player might pick (Epsilon)
    // supports it, so the conservative reading of "none of our GC group" includes it.
    public static readonly IReadOnlyList<JvmPolicyFlag> Flags =
    [
        // a word some Java does not know is skipped instead of ending the game before it starts
        new("-XX:+IgnoreUnrecognizedVMOptions", "IgnoreUnrecognizedVMOptions", IsGcGroup: false, IsGcLog: false),
        new("-XX:+UseG1GC", "UseG1GC", IsGcGroup: true, IsGcLog: false),
        new("-XX:MaxGCPauseMillis=50", "MaxGCPauseMillis", IsGcGroup: true, IsGcLog: false),
        new("-XX:+UseStringDeduplication", "UseStringDeduplication", IsGcGroup: true, IsGcLog: false),
        // the collector starts its marking only when the memory is really full: the pack's living data fill 75 % of it, so it
        // never stopped before
        new("-XX:-G1UseAdaptiveIHOP", "G1UseAdaptiveIHOP", IsGcGroup: true, IsGcLog: false, IsG1Word: true),
        new("-XX:InitiatingHeapOccupancyPercent=80", "InitiatingHeapOccupancyPercent", IsGcGroup: true, IsGcLog: false, IsG1Word: true),
        new("-XX:G1ReservePercent=12", "G1ReservePercent", IsGcGroup: true, IsGcLog: false, IsG1Word: true),
        // the quick translator begins earlier: half the long pictures in the first minutes after joining
        new("-XX:Tier0InvokeNotifyFreqLog=4", "Tier0InvokeNotifyFreqLog", IsGcGroup: false, IsGcLog: false),
        new("-XX:Tier0BackedgeNotifyFreqLog=7", "Tier0BackedgeNotifyFreqLog", IsGcGroup: false, IsGcLog: false),
        new("-XX:Tier3InvocationThreshold=25", "Tier3InvocationThreshold", IsGcGroup: false, IsGcLog: false),
        new("-XX:Tier3MinInvocationThreshold=12", "Tier3MinInvocationThreshold", IsGcGroup: false, IsGcLog: false),
        new("-XX:Tier3CompileThreshold=250", "Tier3CompileThreshold", IsGcGroup: false, IsGcLog: false),
        new("-XX:Tier3BackEdgeThreshold=7500", "Tier3BackEdgeThreshold", IsGcGroup: false, IsGcLog: false),
        // room for the translated code (240 MB before; it filled up and started the collector): 16 + 248 + 248 = 512
        new("-XX:ReservedCodeCacheSize=512M", "ReservedCodeCacheSize", IsGcGroup: false, IsGcLog: false),
        new("-XX:NonNMethodCodeHeapSize=16M", "NonNMethodCodeHeapSize", IsGcGroup: false, IsGcLog: false),
        new("-XX:ProfiledCodeHeapSize=248M", "ProfiledCodeHeapSize", IsGcGroup: false, IsGcLog: false),
        new("-XX:NonProfiledCodeHeapSize=248M", "NonProfiledCodeHeapSize", IsGcGroup: false, IsGcLog: false),
        new("-XX:SweeperThreshold=70", "SweeperThreshold", IsGcGroup: false, IsGcLog: false),
        new(GcLogToken, "Xlog:gc-file", IsGcGroup: false, IsGcLog: true)
    ];

    /// <summary>
    /// Collector selectors. The spec lists the six current ones; the removed/legacy selectors (CMS, ParallelOld) and the ZGC
    /// mode flag are included as well because treating them as "a GC is chosen" can only make the merge more conservative.
    /// </summary>
    public static readonly IReadOnlySet<string> GcSelectorKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "UseG1GC", "UseZGC", "UseShenandoahGC", "UseParallelGC", "UseSerialGC", "UseEpsilonGC",
        "UseConcMarkSweepGC", "UseParallelOldGC", "UseGenerationalZGC"
    };

    /// <summary>Player flags we never touch but warn about (section 8).</summary>
    public static readonly IReadOnlySet<string> WarnKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "AlwaysPreTouch", "DisableExplicitGC"
    };

    /// <summary>
    /// Heap tier by GlobalMemoryStatusEx.ullTotalPhys (the same source Prism uses). Boundaries are whole GiB and inclusive at
    /// the lower edge: 11 GiB - 1 byte is below minimum, 11 GiB exactly is the 12 GB class. Policy 2 (Nov 27 2026): the pack needs
    /// about 10 GiB (Lyra's heap games), so anything from 24 GiB gets 12288; a 12 GB PC gets 8192 and a plain warning; Xms =
    /// min(4096, Xmx / 2). Policy 4 (Dec 25 2026): a 16 GB PC (about 15.x GiB usable) gets 8192. The first report of a player's
    /// game: 15.4 GiB in the PC, 0.3 free, 12000 MiB allowed to Java and 6.1 GiB really kept, so Windows used the disk and
    /// everything was slow at once; the pack's living data are 5.2 to 6.1 GiB since December, and outside Java the game takes
    /// several GiB more.
    /// </summary>
    public static JvmHeapTier TierFor(ulong totalPhysicalBytes)
    {
        if (totalPhysicalBytes < 11 * GiB)
        {
            return new JvmHeapTier("below pack minimum", 0, 0);
        }
        if (totalPhysicalBytes < 15 * GiB)
        {
            return new JvmHeapTier("12 GB class", 8192, 4096, LowMemory: true);
        }
        if (totalPhysicalBytes < 24 * GiB)
        {
            return new JvmHeapTier("16 GB class", 8192, 4096, LowerAboveMiB: 9216);
        }
        return new JvmHeapTier("24 GB and up", 12288, 4096);
    }

    public static JvmDesiredState DesiredFor(ulong totalPhysicalBytes) =>
        new(PolicyVersion, TierFor(totalPhysicalBytes), Flags);

    /// <summary>
    /// The key a JVM argument sets, for key-based presence: -XX:[+-]Name and -XX:Name=value give "Name". Any other token has no
    /// -XX key (null).
    /// </summary>
    public static string? XxKey(string token)
    {
        if (!token.StartsWith("-XX:", StringComparison.Ordinal) || token.Length <= 4)
        {
            return null;
        }
        string body = token[4..];
        if (body[0] == '+' || body[0] == '-')
        {
            body = body[1..];
        }
        int equals = body.IndexOf('=');
        string name = equals >= 0 ? body[..equals] : body;
        return name.Length == 0 ? null : name;
    }

    /// <summary>
    /// True when the player's argument already logs GC to a file (or disables unified logging), so ours must not be added: a
    /// second -Xlog writing the same logs/gc.log would fight over the file. Covers -Xlog:disable, the legacy -Xloggc:file, and
    /// -Xlog:what:output where what names a gc selector (or "all") and the output is anything but stdout/stderr.
    /// </summary>
    public static bool IsGcFileLog(string token)
    {
        if (token.StartsWith("-Xloggc:", StringComparison.Ordinal))
        {
            return true;
        }
        if (!token.StartsWith("-Xlog:", StringComparison.Ordinal))
        {
            return false;
        }
        string body = token["-Xlog:".Length..];
        if (body == "disable")
        {
            return true;
        }
        string[] parts = body.Split(':');
        string what = parts[0];
        string output = parts.Length > 1 ? parts[1] : string.Empty;
        bool selectsGc = what.Length == 0
            || what.Split(',').Any(selector =>
            {
                string tags = selector.Split('=')[0].TrimEnd('*');
                return tags == "all" || tags.Split('+').Contains("gc", StringComparer.Ordinal);
            });
        bool toFile = output.Length > 0
            && output is not ("stdout" or "stderr" or "#0" or "#1");
        return selectsGc && toFile;
    }

    /// <summary>
    /// The heap an -Xmx token asks for, in MiB, or null for any other token. Sizes follow HotSpot: no suffix is bytes, k/m/g/t
    /// (either case) scale by 1024. A value that is not a whole number of MiB is rounded down.
    /// </summary>
    public static long? XmxMiB(string token)
    {
        if (!token.StartsWith("-Xmx", StringComparison.Ordinal) || token.Length <= 4)
        {
            return null;
        }
        string size = token[4..];
        long multiplier = 1;
        char suffix = char.ToLowerInvariant(size[^1]);
        if (suffix is 'k' or 'm' or 'g' or 't')
        {
            multiplier = suffix switch { 'k' => 1024L, 'm' => 1024L * 1024, 'g' => 1024L * 1024 * 1024, _ => 1024L * 1024 * 1024 * 1024 };
            size = size[..^1];
        }
        if (size.Length == 0 || size.Length > 12 || !size.All(char.IsAsciiDigit))
        {
            return null;
        }
        return long.Parse(size, System.Globalization.CultureInfo.InvariantCulture) * multiplier / (1024L * 1024);
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CobbleMusicUpdater;

/// <summary>Where the Prism update keeps its files: one folder per Prism below %LOCALAPPDATA%, and two names inside Prism's own folder.</summary>
internal sealed class PrismUpdatePaths
{
    public PrismUpdatePaths(string root, string prismDirectory)
    {
        Root = root;
        PrismDirectory = PrismDataDir.Normalize(prismDirectory);
        Identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PrismDirectory.ToUpperInvariant())))[..16].ToLowerInvariant();
        Local = Path.Combine(Root, Identity);
    }

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CobbleMusicUpdater", "prism-update");

    public string Root { get; }
    public string PrismDirectory { get; }
    public string Identity { get; }
    public string Local { get; }
    public string State => Path.Combine(Local, "state.json");
    public string Plan => Path.Combine(Local, "plan.json");
    public string Ready => Path.Combine(Local, "plan.ready");
    public string StageList => Path.Combine(Local, "stage.json");
    public string Downloads => Path.Combine(Root, "downloads");
    public string Exe => Path.Combine(PrismDirectory, PrismProgram.ExeName);

    /// <summary>The new files wait here, on the same drive as Prism, so putting them in is only renaming.</summary>
    public string Stage => Path.Combine(PrismDirectory, ".kewz-prism-new");

    /// <summary>Exists only while files are being exchanged. Found later = the exchange was interrupted.</summary>
    public string Journal => Path.Combine(PrismDirectory, ".kewz-prism-update.json");

    /// <summary>Everything in it was fetched by this updater; a file another helper is just writing stays by itself.</summary>
    public void ClearDownloads()
    {
        if (Directory.Exists(Downloads))
        {
            foreach (string file in Directory.EnumerateFiles(Downloads))
            {
                UpdaterPrestage.TryDelete(file);
            }
        }
    }

    public string MutexName => $"Local\\CobbleMusicUpdater.PrismUpdate.{Identity}";
    public string StepAsideName => $"Local\\CobbleMusicUpdater.PrismUpdate.{Identity}.StepAside";
}

internal static class PrismUpdatePhase
{
    public const string None = "";
    public const string Queued = "queued";
    public const string Ready = "ready";
    public const string Applied = "applied";
}

/// <summary>What happened so far with one Prism folder.</summary>
internal sealed class PrismUpdateState
{
    public const int MaximumFailures = 3;
    public static readonly TimeSpan PauseAfterFailure = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan KeepOldProgram = TimeSpan.FromDays(3);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public int Schema { get; set; } = 1;
    public string Target { get; set; } = "";
    public string Phase { get; set; } = PrismUpdatePhase.None;
    public int Failures { get; set; }
    public DateTime? LastFailureUtc { get; set; }
    public string? Detail { get; set; }

    /// <summary>The card has told the player once that this version is coming.</summary>
    public bool Announced { get; set; }

    /// <summary>The old program's folder of the last exchange, deleted some days after it.</summary>
    public string? Backup { get; set; }
    public DateTime? AppliedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    /// <summary>The state for one version. Another version starts over, but the old program's folder stays known.</summary>
    public static PrismUpdateState Load(PrismUpdatePaths paths, string target)
    {
        PrismUpdateState? state = null;
        try
        {
            if (File.Exists(paths.State))
            {
                state = JsonSerializer.Deserialize<PrismUpdateState>(File.ReadAllBytes(paths.State), JsonOptions);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            state = null;
        }
        return state is { Schema: 1, Failures: >= 0 } && state.Target == target
            ? state
            : new PrismUpdateState { Target = target, Backup = state?.Backup, AppliedUtc = state?.AppliedUtc };
    }

    public void Save(PrismUpdatePaths paths, DateTime utcNow)
    {
        Directory.CreateDirectory(paths.Local);
        UpdatedUtc = utcNow;
        UpdaterPrestage.WriteAllBytesAtomically(paths.State, JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions));
    }

    public void Fail(PrismUpdatePaths paths, DateTime utcNow, string detail)
    {
        Failures++;
        LastFailureUtc = utcNow;
        Phase = PrismUpdatePhase.None;
        Detail = detail;
        Save(paths, utcNow);
    }
}

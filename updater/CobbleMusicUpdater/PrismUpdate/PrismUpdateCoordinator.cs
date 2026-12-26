using System.Text.Json;
using System.Text.Json.Serialization;

namespace CobbleMusicUpdater;

/// <summary>The order the pre-launch step leaves for the helper. The helper takes no word of it on trust: it reads Prism's folder and command line itself.</summary>
internal sealed class PrismUpdatePlan
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public int Schema { get; set; } = 1;

    /// <summary>True: this launch was stopped, Prism is closed, changed and opened again. False: fetch it and wait until everything is closed.</summary>
    public bool Restart { get; set; }
    public JvmPlanProcess Prism { get; set; } = null!;
    public JvmPlanProcess? PowerShell { get; set; }
    public JvmPlanProcess Updater { get; set; } = null!;
    public List<string> RelaunchArguments { get; set; } = [];
    public string? DataDirEnvironment { get; set; }
    public string DataDirectory { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public string InstanceDirectory { get; set; } = "";
    public string MinecraftDirectory { get; set; } = "";

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        UpdaterPrestage.WriteAllBytesAtomically(path, JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions));
    }

    public static PrismUpdatePlan Read(string path) =>
        JsonSerializer.Deserialize<PrismUpdatePlan>(File.ReadAllBytes(path), JsonOptions) is { Schema: 1, Prism: not null, Updater: not null } plan
            ? plan
            : throw new InvalidDataException("The plan is not one this updater wrote.");
}

internal enum PrismUpdateOutcome
{
    NoAction,
    UpToDate,
    GaveUp,
    TriedRecently,
    AlreadyWaiting,
    Queued,
    HelperDidNotStart,
    AbortFailed,
    RestartStarted
}

/// <summary>
/// 1.2.29 (Kewz: "Can we have the updater queue an auto prism update?"): at the end of the pre-launch step it compares the Prism
/// that started this launch with the pinned version. Older = a helper outside the launch fetches the pinned one while the game
/// starts as always, and puts it in once the game and every Prism are closed. When the new one is already waiting and Prism is
/// still the old one (it was never closed, or the PC was shut down with it), this launch is stopped and Prism restarted once.
/// </summary>
internal sealed class PrismUpdateCoordinator
{
    public static readonly TimeSpan HelperReadyTimeout = TimeSpan.FromSeconds(10);

    private readonly IJvmSettingsSystem _system;
    private readonly IPrismUpdateSystem _prism;
    private readonly string _root;
    private readonly PrismPin _pin;
    private readonly Action<string> _log;
    private readonly IProgress<UpdateProgress>? _progress;
    private readonly PrismUpdateText _text = PrismUpdateText.ForWindows();

    public PrismUpdateCoordinator(IJvmSettingsSystem system, IPrismUpdateSystem prism, string root, PrismPin pin, Action<string> log, IProgress<UpdateProgress>? progress)
    {
        _system = system;
        _prism = prism;
        _root = root;
        _pin = pin;
        _log = message => log("Prism update: " + message);
        _progress = progress;
    }

    public PrismUpdateOutcome Evaluate(UpdaterPaths updater)
    {
        if (File.Exists(Path.Combine(updater.InstallationDirectory, JvmSettingsCoordinator.OptOutFileName)))
        {
            return NoAction($"the player opted out ({JvmSettingsCoordinator.OptOutFileName} exists)");
        }
        PrismLaunchChain? chain = _system.ResolveLaunchChain();
        if (chain is null)
        {
            return NoAction("this launch was not started by Prism");
        }
        if (PrismInstallation.VersionOf(chain.Prism.ImagePath, _prism) is not Version version)
        {
            return NoAction("prismlauncher.exe names no version");
        }
        var paths = new PrismUpdatePaths(_root, Path.GetDirectoryName(chain.Prism.ImagePath)!);
        PrismUpdateState state = PrismUpdateState.Load(paths, _pin.VersionText);
        bool waiting = _prism.HelperIsWaiting(paths);
        bool interrupted = File.Exists(paths.Journal);
        string helperFolder = Path.Combine(updater.InstallationDirectory, "prism-update");
        if (version >= _pin.Version && !interrupted)
        {
            _log($"Prism {version} is there; {_pin.VersionText} is the version this updater puts in. Nothing to do.");
            if (!waiting)
            {
                Tidy(paths, state, helperFolder);
            }
            return PrismUpdateOutcome.UpToDate;
        }
        PrismInstallation installation = PrismInstallation.Inspect(chain.Prism.ImagePath, _prism)!;
        if (installation.Kind == PrismKind.LeaveAlone)
        {
            return NoAction($"Prism {installation.VersionText} is left as it is: {installation.Reason}");
        }
        if (installation.Version.Major < PrismInstallation.OldestMajor)
        {
            return NoAction($"Prism {installation.VersionText} is older than {PrismInstallation.OldestMajor}, which was never tried; it is left as it is");
        }
        if (state.Failures >= PrismUpdateState.MaximumFailures)
        {
            _log($"{_pin.VersionText} failed {state.Failures} times on this PC and is not tried again (last: {state.Detail}).");
            if (!waiting && !interrupted)
            {
                Tidy(paths, state, helperFolder);
            }
            return PrismUpdateOutcome.GaveUp;
        }
        if (state.LastFailureUtc is DateTime last && (_system.UtcNow - last).Duration() < PrismUpdateState.PauseAfterFailure)
        {
            _log($"the last try failed a moment ago ({state.Detail}); Prism stays as it is for this start.");
            return PrismUpdateOutcome.TriedRecently;
        }

        string? instDir = _system.GetEnvironmentVariable("INST_DIR");
        string? instanceId = _system.GetEnvironmentVariable("INST_ID");
        string? dataDirEnvironment = _system.GetEnvironmentVariable(PrismDataDir.DataDirEnvironmentVariable);
        dataDirEnvironment = string.IsNullOrEmpty(dataDirEnvironment) ? null : dataDirEnvironment;
        string[]? argv = _system.TryGetCommandLine(chain.Prism) is string line ? PrismArgs.SplitWindowsCommandLine(line) : null;
        PrismCommandLine? commandLine = argv is null ? null : PrismRelaunch.Parse(argv);
        string? dataDirectory = PrismDataDir.Resolve(chain.Prism.ImagePath, commandLine?.DirArgument, dataDirEnvironment, _system.AppDataDirectory);
        if (dataDirectory is null || (commandLine is null && argv?.Any(argument => argument.StartsWith("-d", StringComparison.Ordinal) || argument.StartsWith("--dir", StringComparison.Ordinal)) != false))
        {
            return NoAction("Prism's data folder could not be determined, so its settings could not be saved first");
        }
        var plan = new PrismUpdatePlan
        {
            Prism = JvmPlanProcess.From(chain.Prism),
            PowerShell = chain.PowerShell is null ? null : JvmPlanProcess.From(chain.PowerShell),
            Updater = JvmPlanProcess.From(chain.Self),
            DataDirEnvironment = dataDirEnvironment,
            DataDirectory = dataDirectory,
            InstanceId = instanceId ?? "",
            InstanceDirectory = updater.InstanceDirectory,
            MinecraftDirectory = updater.MinecraftDirectory
        };

        if (!interrupted && state.Phase == PrismUpdatePhase.Ready && Directory.Exists(paths.Stage) && File.Exists(paths.StageList))
        {
            string? obstacle = WhyNoRestart(chain, installation, commandLine, instDir, instanceId, dataDirectory, updater);
            if (obstacle is null)
            {
                bool dataDirFromEnvironment = commandLine!.DirArgument is null && dataDirEnvironment is not null;
                plan.Restart = true;
                plan.RelaunchArguments = [.. PrismRelaunch.BuildArguments(commandLine, instanceId!, dataDirFromEnvironment ? dataDirectory : null)];
                return Restart(paths, plan, chain, installation, helperFolder);
            }
            _log($"Prism {_pin.VersionText} is ready, but Prism is not restarted now: {obstacle}.");
        }
        if (waiting)
        {
            _log($"Prism {installation.VersionText} runs; the helper of an earlier start is still at it ({(state.Phase == PrismUpdatePhase.Ready ? "waiting until the game and Prism are closed" : "fetching")}).");
            return PrismUpdateOutcome.AlreadyWaiting;
        }
        bool firstTime = !state.Announced;
        if (firstTime)
        {
            // Before the helper starts: from then on the state is the helper's to write.
            state.Announced = true;
            state.Save(paths, _system.UtcNow);
        }
        plan.Write(paths.Plan);
        if (!_prism.StartHelper(paths.Plan, helperFolder, outsideLaunch: true, _log))
        {
            return PrismUpdateOutcome.HelperDidNotStart;
        }
        _log(interrupted
            ? "an earlier exchange was interrupted; it is settled after the game and Prism are closed; the game starts as always."
            : $"Prism {installation.VersionText} ({installation.Reason}, {installation.Flavour}) is older than {_pin.VersionText}, which "
                + $"{(state.Phase == PrismUpdatePhase.Ready ? "is ready" : "is fetched in the background")} and goes in after the game and Prism are closed; the game starts as always.");
        if (firstTime)
        {
            _progress?.Report(PrismUpdateText.Say(_text.ComingLater));
        }
        return PrismUpdateOutcome.Queued;
    }

    private string? WhyNoRestart(PrismLaunchChain chain, PrismInstallation installation, PrismCommandLine? commandLine, string? instDir, string? instanceId, string dataDirectory, UpdaterPaths updater)
    {
        if (string.IsNullOrEmpty(instDir) || string.IsNullOrEmpty(instanceId) || !PrismDataDir.SamePath(instDir, updater.InstanceDirectory)
            || instanceId != Path.GetFileName(PrismDataDir.Normalize(instDir)))
        {
            return "Prism did not name this instance";
        }
        if (commandLine is null)
        {
            return "Prism was started with options a second start could not repeat";
        }
        ProcessIdentity ourChild = chain.PowerShell ?? chain.Self;
        if (_system.GetChildren(chain.Prism).Any(child => !child.Matches(ourChild)))
        {
            return "another game runs from this Prism";
        }
        if (_prism.OpenPrisms() > 1)
        {
            return "another Prism is open";
        }
        try
        {
            string global = Path.Combine(dataDirectory, PrismDataDir.GlobalConfigFileName);
            string parent = Path.GetDirectoryName(PrismDataDir.Normalize(updater.InstanceDirectory))!;
            return File.Exists(global) && PrismDataDir.ResolveInstancesDirectories(dataDirectory, PrismIniDocument.Parse(File.ReadAllBytes(global))).Any(directory => PrismDataDir.SamePath(directory, parent))
                ? null
                : $"Prism {installation.VersionText} would not find this instance by its name";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PrismIniUnsupportedException)
        {
            return "Prism's settings could not be read";
        }
    }

    private PrismUpdateOutcome Restart(PrismUpdatePaths paths, PrismUpdatePlan plan, PrismLaunchChain chain, PrismInstallation installation, string helperFolder)
    {
        UpdaterPrestage.TryDelete(paths.Ready);
        plan.Write(paths.Plan);
        if (!_prism.StartHelper(paths.Plan, helperFolder, outsideLaunch: false, _log) || !WaitForReady(paths))
        {
            // Without its plan a late helper does nothing.
            UpdaterPrestage.TryDelete(paths.Plan);
            _log("the helper did not answer; the game starts with the old Prism.");
            return PrismUpdateOutcome.HelperDidNotStart;
        }
        if (!_system.FailPreLaunch(chain, JvmSettingsCoordinator.RestartExitCode, _log))
        {
            UpdaterPrestage.TryDelete(paths.Plan);
            _log("this launch could not be stopped; the game starts with the old Prism.");
            return PrismUpdateOutcome.AbortFailed;
        }
        _log($"Prism {installation.VersionText} runs and {_pin.VersionText} is ready: Prism is restarted once with the new version, and the game starts from there.");
        _progress?.Report(PrismUpdateText.Say(_text.RestartingNow));
        return PrismUpdateOutcome.RestartStarted;
    }

    private bool WaitForReady(PrismUpdatePaths paths)
    {
        DateTime deadline = _system.UtcNow + HelperReadyTimeout;
        while (!File.Exists(paths.Ready) && _system.UtcNow < deadline)
        {
            _system.Sleep(TimeSpan.FromMilliseconds(100));
        }
        return File.Exists(paths.Ready);
    }

    /// <summary>Prism is as new as it should be: what an update left behind goes, and the old program after some days without trouble.</summary>
    private void Tidy(PrismUpdatePaths paths, PrismUpdateState state, string helperFolder)
    {
        try
        {
            PrismStage.Discard(paths);
            paths.ClearDownloads();
            if (Directory.Exists(helperFolder))
            {
                // Only the helper's own second names of this program are in it.
                Directory.Delete(helperFolder, recursive: true);
            }
            if (state.Backup is string backup && state.AppliedUtc is DateTime applied && _system.UtcNow - applied > PrismUpdateState.KeepOldProgram)
            {
                _log(PrismUpdateSwap.DeleteBackup(paths, backup) ? $"the old Prism in {backup} was deleted; the new one has run since {applied:yyyy-MM-dd}." : $"{backup} is not there any more.");
                state.Backup = null;
                state.Save(paths, _system.UtcNow);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log($"something of the last update could not be deleted yet ({exception.Message}).");
        }
    }

    private PrismUpdateOutcome NoAction(string reason)
    {
        _log(reason + ".");
        return PrismUpdateOutcome.NoAction;
    }
}

/// <summary>The hook around one start: asks for the signed Prism list while the pack is checked, and acts after the memory step is through.</summary>
internal sealed class PrismUpdateSession : IDisposable
{
    private static readonly TimeSpan RefreshGrace = TimeSpan.FromSeconds(1.5);

    private readonly CommandLine _options;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _refresh;

    private PrismUpdateSession(CommandLine options, Action<string> log)
    {
        _options = options;
        _log = log;
        _refresh = Task.Run(async () =>
        {
            using HttpClient http = UpdaterPrestageSession.CreateHttpClient();
            await PrismPinChannel.RefreshAsync(http, PrismUpdatePaths.DefaultRoot, OwnVersion, _stop.Token);
        });
    }

    private static Version OwnVersion => System.Version.Parse(BuildInfo.Version);

    /// <summary>Null for every run that Prism did not start (checks, tests, other launchers): then nothing is asked and nothing is done.</summary>
    public static PrismUpdateSession? TryStart(CommandLine options, Action<string> log)
    {
        try
        {
            return options.PrismPrelaunch && !options.CheckOnly && OperatingSystem.IsWindows() && PrismLaunchChain.TryResolveCurrent() is not null
                ? new PrismUpdateSession(options, log)
                : null;
        }
        catch (Exception exception)
        {
            log($"Prism update: not started ({exception.GetType().Name}: {exception.Message}).");
            return null;
        }
    }

    /// <summary>Returns 0, or <see cref="JvmSettingsCoordinator.RestartExitCode"/> when this launch was stopped to restart Prism. Never throws.</summary>
    public async Task<int> FinishAsync(IProgress<UpdateProgress>? progress)
    {
        try
        {
            await Task.WhenAny(_refresh, Task.Delay(RefreshGrace));
            if (_refresh.IsFaulted)
            {
                _log($"Prism update: the signed Prism list was not taken ({_refresh.Exception!.GetBaseException().Message}).");
            }
            await _stop.CancelAsync();
            PrismPin pin = PrismPinChannel.Best(PrismUpdatePaths.DefaultRoot, OwnVersion, message => _log("Prism update: " + message));
            UpdaterPaths paths = LocalStateStore.ResolvePaths(_options.InstanceDirectory, _options.MinecraftDirectory);
            PrismUpdateOutcome outcome = new PrismUpdateCoordinator(new WindowsJvmSettingsSystem(), new WindowsPrismUpdateSystem(),
                PrismUpdatePaths.DefaultRoot, pin, _log, progress).Evaluate(paths);
            return outcome == PrismUpdateOutcome.RestartStarted ? JvmSettingsCoordinator.RestartExitCode : 0;
        }
        catch (Exception exception)
        {
            // Prism's own version must never decide whether the game starts.
            _log($"Prism update: stopped ({exception.GetType().Name}: {exception.Message}); the game starts as always.");
            return 0;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        // A failure nobody waited for is of no interest any more.
        _ = _refresh.ContinueWith(task => _ = task.Exception, TaskScheduler.Default);
    }
}

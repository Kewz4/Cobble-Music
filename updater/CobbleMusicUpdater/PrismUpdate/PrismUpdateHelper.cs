using System.Diagnostics;

namespace CobbleMusicUpdater;

internal enum PrismHelperOutcome
{
    /// <summary>The new Prism is in.</summary>
    PutIn,

    /// <summary>Nothing (more) to do: already new, given up, stepped aside, or the time is over.</summary>
    Nothing,

    /// <summary>It did not work; the old Prism is as it was (or, logged and noted, waits for the next start to settle it).</summary>
    Failed,

    /// <summary>A game runs from this Prism, so it was not closed. The new one goes in later.</summary>
    GameRuns
}

/// <summary>
/// The helper mode (<c>--prism-update &lt;plan.json&gt;</c>). Queue: fetch the pinned Prism, unpack it next to the old one, let it name
/// itself (proof that it starts on this PC), wait until the game and every Prism are closed, exchange the files. Restart: the
/// same exchange right after this launch was stopped and Prism closed, then Prism opens again and starts the instance.
/// </summary>
internal sealed class PrismUpdateHelper
{
    public const string CommandLineSwitch = "--prism-update";
    public const string RecoverSwitch = "--prism-update-recover";
    public static readonly TimeSpan WaitLimit = TimeSpan.FromHours(12);
    public static readonly TimeSpan QuietBeforeExchange = TimeSpan.FromSeconds(2);
    private const long NeededBytes = 400L * 1024 * 1024;

    private readonly IJvmSettingsSystem _system;
    private readonly IPrismUpdateSystem _prism;
    private readonly PrismUpdatePaths _paths;
    private readonly PrismPin _pin;
    private readonly Action<string> _log;
    private readonly IProgress<UpdateProgress>? _progress;
    private readonly Func<TimeSpan, bool> _pause;
    private readonly Action<string>? _step;
    private readonly PrismUpdateText _text = PrismUpdateText.ForWindows();

    /// <param name="pause">Waits that long; true = a newer helper asked this one to step aside. Null = just wait.</param>
    /// <param name="step">Tests only: called after every step of the exchange.</param>
    public PrismUpdateHelper(IJvmSettingsSystem system, IPrismUpdateSystem prism, PrismUpdatePaths paths, PrismPin pin, Action<string> log,
        IProgress<UpdateProgress>? progress, Func<TimeSpan, bool>? pause = null, Action<string>? step = null)
    {
        _system = system;
        _prism = prism;
        _paths = paths;
        _pin = pin;
        _log = message => log("Prism update helper: " + message);
        _progress = progress;
        _pause = pause ?? (duration =>
        {
            system.Sleep(duration);
            return false;
        });
        _step = step;
    }

    /// <summary>Program.Main entry for <see cref="CommandLineSwitch"/>. Always returns without throwing.</summary>
    public static int RunFromCommandLine(string[] args)
    {
        if (args.Length != 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            Console.Error.WriteLine($"Usage: CobbleMusicUpdater.exe {CommandLineSwitch} <plan.json>");
            return 2;
        }
        string planPath = Path.GetFullPath(args[1]);
        var log = new JvmHelperLog(Path.Combine(Path.GetDirectoryName(planPath)!, "helper.log"));
        try
        {
            PrismUpdatePlan plan = PrismUpdatePlan.Read(planPath);
            string root = PrismUpdatePaths.DefaultRoot;
            var paths = new PrismUpdatePaths(root, Path.GetDirectoryName(plan.Prism.ImagePath)!);
            var system = new WindowsJvmSettingsSystem();
            if (Validate(plan, planPath, paths, system) is string reason)
            {
                log.Write($"Prism update helper: the plan was rejected ({reason}); nothing was changed.");
                return 2;
            }
            string updaterFolder = Path.Combine(plan.MinecraftDirectory, "cobble-music-updater");
            if (Directory.Exists(updaterFolder))
            {
                log.Retarget(Path.Combine(updaterFolder, "updater.log"));
            }
            WindowsPrismUpdateSystem.LeaveLateAtShutdown();
            PrismPin pin = PrismPinChannel.Best(root, Version.Parse(BuildInfo.Version), log.Write);
            using var stepAside = new EventWaitHandle(false, EventResetMode.ManualReset, paths.StepAsideName);
            using var mutex = new Mutex(false, paths.MutexName);
            if (!Own(mutex, TimeSpan.Zero))
            {
                stepAside.Set();
                if (!Own(mutex, TimeSpan.FromSeconds(8)))
                {
                    log.Write("Prism update helper: another helper is still at work for this Prism; this one ends.");
                    return 0;
                }
            }
            try
            {
                stepAside.Reset();
                File.WriteAllText(paths.Ready, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                PrismUpdateHelper For(IProgress<UpdateProgress>? progress) =>
                    new(system, new WindowsPrismUpdateSystem(), paths, pin, log.Write, progress, stepAside.WaitOne);
                var options = new CommandLine(plan.InstanceDirectory, plan.MinecraftDirectory, PrismPrelaunch: true, CheckOnly: false, NoUi: false);
                if (plan.Restart)
                {
                    PrismHelperOutcome outcome = PrismHelperOutcome.Nothing;
                    UpdateStatusForm.Run(options, (_, progress) =>
                    {
                        outcome = For(progress).RunRestart(plan);
                        return Task.FromResult(0);
                    });
                    if (outcome == PrismHelperOutcome.GameRuns && For(null).WaitUntilClosed())
                    {
                        For(null).PutIn(plan.DataDirectory, reopens: false);
                    }
                    return 0;
                }
                // The game is starting right now: fetching and unpacking give way to it.
                using Process self = Process.GetCurrentProcess();
                self.PriorityClass = ProcessPriorityClass.BelowNormal;
                bool go = For(null).PrepareAndWaitAsync(CancellationToken.None).GetAwaiter().GetResult();
                self.PriorityClass = ProcessPriorityClass.Normal;
                if (go && File.Exists(Path.Combine(updaterFolder, JvmSettingsCoordinator.OptOutFileName)))
                {
                    log.Write($"Prism update helper: the player opted out meanwhile ({JvmSettingsCoordinator.OptOutFileName} exists); Prism stays as it is.");
                }
                else if (go)
                {
                    UpdateStatusForm.Run(options, (_, progress) =>
                    {
                        For(progress).PutIn(plan.DataDirectory, reopens: false);
                        return Task.FromResult(0);
                    });
                }
                return 0;
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        catch (Exception exception)
        {
            log.Write($"Prism update helper: stopped ({exception.GetType().Name}: {exception.Message}).");
            return 1;
        }
    }

    private static bool Own(Mutex mutex, TimeSpan timeout)
    {
        try
        {
            return mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            // The helper before this one was ended; it is this one's turn, and a half exchange is found by its note.
            return true;
        }
    }

    /// <summary>Null when everything that decides an action matches what is read from Prism itself.</summary>
    internal static string? Validate(PrismUpdatePlan plan, string planPath, PrismUpdatePaths paths, IJvmSettingsSystem system)
    {
        ProcessIdentity prism = plan.Prism.ToIdentity();
        if (!PrismLaunchChain.IsPrism(prism) || !PrismDataDir.SamePath(planPath, paths.Plan))
        {
            return "it does not belong to this Prism folder";
        }
        if (!Path.IsPathFullyQualified(plan.DataDirectory) || !Directory.Exists(plan.DataDirectory) || !Path.IsPathFullyQualified(plan.MinecraftDirectory))
        {
            return "a folder in it does not exist";
        }
        if (!plan.Restart)
        {
            return null;
        }
        if (!system.IsAlive(prism))
        {
            return "its Prism is not running any more";
        }
        if (plan.PowerShell is not null && !PrismLaunchChain.IsPowerShell(plan.PowerShell.ToIdentity()))
        {
            return "its pre-launch process is not PowerShell";
        }
        string[]? argv = system.TryGetCommandLine(prism) is string line ? PrismArgs.SplitWindowsCommandLine(line) : null;
        PrismCommandLine? parsed = argv is null ? null : PrismRelaunch.Parse(argv);
        if (parsed is null)
        {
            return "Prism's command line cannot be repeated";
        }
        string? fromEnvironment = parsed.DirArgument is null && !string.IsNullOrEmpty(plan.DataDirEnvironment) ? plan.DataDirectory : null;
        return PrismRelaunch.BuildArguments(parsed, plan.InstanceId, fromEnvironment).SequenceEqual(plan.RelaunchArguments, StringComparer.Ordinal)
            && plan.InstanceId == Path.GetFileName(PrismDataDir.Normalize(plan.InstanceDirectory))
            ? null
            : "its restart does not match Prism's command line";
    }

    /// <summary>Queue mode up to the moment the exchange may begin. False = there is nothing to exchange.</summary>
    public async Task<bool> PrepareAndWaitAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(_paths.Journal))
        {
            _log("an earlier exchange was interrupted; it is settled after Prism is closed.");
            if (!WaitUntilClosed() || !SettleInterrupted())
            {
                return false;
            }
        }
        PrismInstallation? installation = PrismInstallation.Inspect(_paths.Exe, _prism);
        PrismUpdateState state = PrismUpdateState.Load(_paths, _pin.VersionText);
        if (installation is null || installation.Kind == PrismKind.LeaveAlone || installation.Version >= _pin.Version || state.Failures >= PrismUpdateState.MaximumFailures)
        {
            // For example a Prism that was started as administrator: the start may write there, this helper may not.
            _log($"nothing to put in: Prism {installation?.VersionText ?? "without a version"} ({installation?.Reason}), {state.Failures} failed tries.");
            return false;
        }
        bool ready;
        try
        {
            ready = await PrepareAsync(installation, state, cancellationToken);
        }
        catch (Exception exception) when (Program.IsExpectedNetworkFailure(exception))
        {
            // No internet is no failed try; what has arrived is kept and the next start goes on from there.
            _log($"Prism {_pin.VersionText} could not be fetched now ({exception.Message}); the next start tries again.");
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or PrestageIntegrityException)
        {
            state.Fail(_paths, _system.UtcNow, exception.Message);
            _log($"Prism {_pin.VersionText} was not prepared ({exception.Message}); try {state.Failures} of {PrismUpdateState.MaximumFailures}. The old Prism is untouched.");
            return false;
        }
        // This process may now wait for hours beside a game.
        _prism.GiveBackMemory();
        return ready && WaitUntilClosed();
    }

    /// <summary>Fetches, unpacks and tries the new program, next to the old one. Nothing of the old one is touched.</summary>
    private async Task<bool> PrepareAsync(PrismInstallation installation, PrismUpdateState state, CancellationToken cancellationToken)
    {
        if (PrismStage.LoadVerified(_paths, _pin.VersionText) is not null)
        {
            state.Phase = PrismUpdatePhase.Ready;
            state.Save(_paths, _system.UtcNow);
            _log($"Prism {_pin.VersionText} is ready already; waiting until the game and Prism are closed.");
            return true;
        }
        state.Phase = PrismUpdatePhase.Queued;
        state.Save(_paths, _system.UtcNow);
        if (new DriveInfo(Path.GetPathRoot(_paths.PrismDirectory)!) is { IsReady: true } drive && drive.AvailableFreeSpace < NeededBytes)
        {
            _log($"drive {drive.Name} has less than {NeededBytes / (1024 * 1024)} MB free; Prism stays as it is for now.");
            return false;
        }
        PrismFlavour[] flavours = installation.Flavour == PrismFlavour.Msvc ? [PrismFlavour.Msvc, PrismFlavour.MinGw] : [PrismFlavour.MinGw];
        foreach (PrismFlavour flavour in flavours)
        {
            PrismPinFile file = _pin.FileFor(flavour);
            string zip = Path.Combine(_paths.Downloads, file.Name);
            Directory.CreateDirectory(_paths.Downloads);
            if (!IsExact(zip, file.Size, file.Sha256))
            {
                try
                {
                    await _prism.DownloadAsync(_pin.UriFor(file), zip + ".partial", zip, file.Size, file.Sha256, cancellationToken);
                }
                catch (Exception exception) when (exception is IOException or TimeoutException)
                {
                    // A line that broke off or a full disk says nothing about this version: no failed try.
                    throw new HttpRequestException(exception.Message, exception);
                }
            }
            if (!IsExact(zip, file.Size, file.Sha256))
            {
                throw new PrestageIntegrityException($"{file.Name} is not the pinned file.");
            }
            PrismStage.Build(zip, _paths, _pin.VersionText, flavour);
            string exe = Path.Combine(_paths.Stage, PrismProgram.ExeName);
            if (flavour == PrismFlavour.Msvc && !RuntimeSuffices(exe, out string runtime))
            {
                _log($"the MSVC build needs a newer Microsoft runtime than this PC has ({runtime}); taking the MinGW build, which brings its own.");
                continue;
            }
            string? answer = _prism.NameItself(exe);
            if (answer is not null && answer.Split(' ').Any(word => PrismPin.ParseVersion(word) == _pin.Version))
            {
                state.Phase = PrismUpdatePhase.Ready;
                state.Detail = $"{installation.VersionText} to {_pin.VersionText} ({flavour})";
                state.Save(_paths, _system.UtcNow);
                _log($"Prism {_pin.VersionText} ({flavour}) is fetched, checked and starts on this PC ('{answer}'); waiting until the game and Prism are closed.");
                return true;
            }
            _log($"the {flavour} build of {_pin.VersionText} does not start on this PC ({answer ?? "no answer"}).");
        }
        PrismStage.Discard(_paths);
        state.Fail(_paths, _system.UtcNow, $"{_pin.VersionText} does not start on this PC");
        return false;
    }

    /// <summary>Microsoft's rule: the runtime on the PC must be at least as new as the tools a program was built with (14.44 for 12.0.0).</summary>
    private bool RuntimeSuffices(string exe, out string facts)
    {
        PrismProgram.PeFacts? pe = PrismProgram.ReadPe(exe);
        Version? runtime = _prism.MicrosoftRuntime();
        facts = $"has {runtime?.ToString(2) ?? "none"}, needs {pe?.LinkerMajor}.{pe?.LinkerMinor}";
        return pe is not null && runtime is not null && runtime >= new Version(pe.LinkerMajor, pe.LinkerMinor);
    }

    /// <summary>
    /// Until no prismlauncher.exe runs and nothing holds a program file (a game keeps one open), for two quiet seconds.
    /// False after 12 hours or when a newer helper takes over; the new Prism then stays ready for the next start.
    /// </summary>
    public bool WaitUntilClosed(TimeSpan? limit = null)
    {
        DateTime deadline = _system.UtcNow + (limit ?? WaitLimit);
        DateTime? quietSince = null;
        while (_system.UtcNow < deadline)
        {
            bool prismOpen = _prism.OpenPrisms() > 0;
            if (prismOpen || PrismProgram.FirstInUse(_paths.PrismDirectory) is not null)
            {
                quietSince = null;
            }
            else
            {
                quietSince ??= _system.UtcNow;
                if (_system.UtcNow - quietSince >= QuietBeforeExchange)
                {
                    return true;
                }
            }
            if (_pause(quietSince is not null ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(prismOpen ? 3 : 2)))
            {
                _log("a newer helper takes over.");
                return false;
            }
        }
        _log("Prism or a game was still open; the new Prism stays ready for the next start.");
        return false;
    }

    /// <summary>Everything is closed: exchanges the files, checks the result, and puts the old Prism back if anything is wrong.</summary>
    public PrismHelperOutcome PutIn(string dataDirectory, bool reopens)
    {
        PrismUpdateState state = PrismUpdateState.Load(_paths, _pin.VersionText);
        PrismInstallation? installation = PrismInstallation.Inspect(_paths.Exe, _prism);
        if (installation is null || installation.Kind == PrismKind.LeaveAlone || installation.Version >= _pin.Version)
        {
            return PrismHelperOutcome.Nothing;
        }
        Say(_text.Updating);
        PrismStage? stage = PrismStage.LoadVerified(_paths, _pin.VersionText);
        if (stage is null)
        {
            state.Phase = PrismUpdatePhase.None;
            state.Save(_paths, _system.UtcNow);
            _log("the unpacked new Prism is not complete any more; it is fetched again at the next start.");
            Say(reopens ? _text.NotUpdatedReopening : _text.NotUpdated);
            return PrismHelperOutcome.Nothing;
        }
        try
        {
            PrismUserFiles userFiles = PrismUserFiles.Read(dataDirectory);
            string backup = PrismUpdateSwap.Execute(_paths, installation, stage, userFiles, _prism.FileVersion, _system.UtcNow, _log, _step, RepairProgram());
            Applied(state, backup, installation);
            _log($"Prism {_pin.VersionText} is in ({installation.Kind}, {stage.Flavour}, {stage.Files.Count} files checked, {userFiles.InstanceConfigs.Count} instance(s) all there); the old {installation.VersionText} is kept in {backup}.");
            Say(reopens ? _text.DoneReopening : _text.Done);
            return PrismHelperOutcome.PutIn;
        }
        catch (PrismSwapInterruptedException)
        {
            throw;
        }
        catch (Exception exception) when (exception is PrismSwapException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            bool oldIsThere = exception is not PrismSwapException { OldIsBack: false } || SettleWithPatience();
            state.Fail(_paths, _system.UtcNow, exception.Message);
            _log($"Prism {_pin.VersionText} was not put in: {exception.Message} Try {state.Failures} of {PrismUpdateState.MaximumFailures}. "
                + (oldIsThere ? $"{installation.VersionText} is complete and in place." : $"The note {Path.GetFileName(_paths.Journal)} stays, and the next start settles it."));
            Say(!oldIsThere ? _text.Halfway : reopens ? _text.NotUpdatedReopening : _text.NotUpdated);
            return PrismHelperOutcome.Failed;
        }
    }

    /// <summary>Something held a file longer than the exchange waits for it: ten more seconds, so Prism is whole again before anybody opens it.</summary>
    private bool SettleWithPatience()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            _system.Sleep(TimeSpan.FromSeconds(2));
            try
            {
                PrismUpdateSwap.Recover(_paths, _log);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Tried again; at the end the note and the repair file stay.
            }
        }
        return false;
    }

    /// <summary>The installed updater, not this helper's own second name, which a later start removes.</summary>
    private string? RepairProgram()
    {
        string? own = _system.OwnExecutablePath;
        string? installed = own is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(own) ?? "") ?? "", "CobbleMusicUpdater.exe");
        return File.Exists(installed) ? installed : own;
    }

    /// <summary>Settles an interrupted exchange. True = go on (with a fresh try, or because nothing is left to do for it).</summary>
    internal bool SettleInterrupted()
    {
        PrismUpdateState state = PrismUpdateState.Load(_paths, _pin.VersionText);
        try
        {
            string backup = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(_paths.Journal)).RootElement.GetProperty("backup").GetString() ?? "";
            if (PrismUpdateSwap.Recover(_paths, _log) == PrismRecovery.Finished)
            {
                Applied(state, backup, installation: null);
                return true;
            }
            state.Fail(_paths, _system.UtcNow, "the exchange was interrupted");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            state.Fail(_paths, _system.UtcNow, "an interrupted exchange could not be settled: " + exception.Message);
            _log($"the interrupted exchange could not be settled: {exception.Message}");
            return false;
        }
    }

    private void Applied(PrismUpdateState state, string backup, PrismInstallation? installation)
    {
        try
        {
            // The program before the last one is needed by nobody any more.
            _ = state.Backup is string earlier && earlier != backup && PrismUpdateSwap.DeleteBackup(_paths, earlier);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log($"{state.Backup} could not be deleted ({exception.Message}).");
        }
        state.Phase = PrismUpdatePhase.Applied;
        state.Failures = 0;
        state.LastFailureUtc = null;
        state.Backup = backup;
        state.AppliedUtc = _system.UtcNow;
        state.Save(_paths, _system.UtcNow);
        _paths.ClearDownloads();
        if (installation?.Kind != PrismKind.Portable)
        {
            _prism.NoteInstalledVersion(_paths.PrismDirectory, _pin.VersionText, _log);
        }
    }

    /// <summary>
    /// The launch was stopped by the pre-launch step. Closes Prism the way the memory step does (its windows are asked, and it is
    /// ended only when it has no game and writes no settings file), exchanges the files and opens Prism again, new or old.
    /// </summary>
    public PrismHelperOutcome RunRestart(PrismUpdatePlan plan)
    {
        ProcessIdentity prism = plan.Prism.ToIdentity();
        if (!_system.WaitForExit(plan.Updater.ToIdentity(), JvmSettingsHelper.UpdaterExitTimeout)
            || (plan.PowerShell is not null && !_system.WaitForExit(plan.PowerShell.ToIdentity(), JvmSettingsHelper.PowerShellExitTimeout)))
        {
            return NotClosed("the stopped launch did not end");
        }
        if (!File.Exists(_paths.Plan))
        {
            _log("the start took its order back; nothing was changed.");
            return PrismHelperOutcome.Nothing;
        }
        Say(_text.RestartingNow);
        DateTime deadline = _system.UtcNow + JvmSettingsHelper.ChildrenGoneTimeout;
        while (_system.IsAlive(prism) && _system.GetChildren(prism).Count > 0 && _system.UtcNow < deadline)
        {
            _system.Sleep(TimeSpan.FromMilliseconds(500));
        }
        for (int round = 0; _system.IsAlive(prism); round++)
        {
            if (_system.GetChildren(prism).Count > 0)
            {
                _log("a game runs from this Prism; it is not closed. The new version goes in after the game and Prism are closed.");
                Say(_text.ComingLater);
                return PrismHelperOutcome.GameRuns;
            }
            if (round < JvmSettingsHelper.GracefulCloseRounds)
            {
                _system.PostCloseToVisibleTopLevelWindows(prism);
                _system.WaitForExit(prism, TimeSpan.FromSeconds(1));
                continue;
            }
            if (File.Exists(Path.Combine(plan.InstanceDirectory, "instance.cfg.lock")) || File.Exists(Path.Combine(plan.DataDirectory, PrismDataDir.GlobalConfigFileName + ".lock")))
            {
                return NotClosed("Prism is still writing a settings file");
            }
            _log("Prism did not close within 20 s; ending it (no game, no settings file being written).");
            _system.TryTerminate(prism, 1);
            if (!_system.WaitForExit(prism, JvmSettingsHelper.ForcedExitTimeout))
            {
                return NotClosed("Prism did not close");
            }
        }
        PrismHelperOutcome outcome = WaitUntilClosed(TimeSpan.FromSeconds(20)) ? PutIn(plan.DataDirectory, reopens: true) : PrismHelperOutcome.Nothing;
        if (outcome == PrismHelperOutcome.Nothing)
        {
            // Counted, so the start that follows does not restart Prism once more.
            PrismUpdateState.Load(_paths, _pin.VersionText).Fail(_paths, _system.UtcNow, "the restart found nothing to exchange or a file in use");
        }
        UpdaterPrestage.TryDelete(_paths.Plan);
        if (File.Exists(_paths.Journal))
        {
            _log("Prism is not whole, so it is not opened; the card says what to do.");
            return outcome;
        }
        PrismRelaunchMethod method = _system.Relaunch(_paths.Exe, plan.RelaunchArguments, _paths.PrismDirectory, plan.DataDirEnvironment, _log);
        _log($"opening Prism again with {PrismArgs.JoinWindowsArguments(plan.RelaunchArguments)}: {method}.");
        if (method == PrismRelaunchMethod.Failed)
        {
            Say(_text.PressPlayAgain);
        }
        return outcome;
    }

    private PrismHelperOutcome NotClosed(string reason)
    {
        PrismUpdateState state = PrismUpdateState.Load(_paths, _pin.VersionText);
        string phase = state.Phase;
        state.Fail(_paths, _system.UtcNow, reason);
        state.Phase = phase;
        state.Save(_paths, _system.UtcNow);
        _log($"stopped: {reason}. Prism is unchanged.");
        Say(_text.PressPlayAgain);
        return PrismHelperOutcome.Failed;
    }

    private void Say((string Line, string Detail) text) => _progress?.Report(PrismUpdateText.Say(text));

    /// <summary>
    /// For the memory step's helper, between closing Prism and opening it again: when the new Prism is ready, the same restart
    /// serves both. Whatever goes wrong here, the memory step goes on and opens the Prism that is there.
    /// </summary>
    public static void PutInDuringMemoryRestart(IJvmSettingsSystem system, string prismExePath, string dataDirectory, Action<string> log, IProgress<UpdateProgress>? progress)
    {
        try
        {
            var paths = new PrismUpdatePaths(PrismUpdatePaths.DefaultRoot, Path.GetDirectoryName(prismExePath)!);
            if (!File.Exists(paths.StageList) || !Directory.Exists(paths.Stage) || File.Exists(paths.Journal))
            {
                return;
            }
            PrismPin pin = PrismPinChannel.Best(paths.Root, Version.Parse(BuildInfo.Version), log);
            PrismUpdateState state = PrismUpdateState.Load(paths, pin.VersionText);
            if (state.Phase != PrismUpdatePhase.Ready || state.Failures >= PrismUpdateState.MaximumFailures)
            {
                return;
            }
            using var stepAside = new EventWaitHandle(false, EventResetMode.ManualReset, paths.StepAsideName);
            using var mutex = new Mutex(false, paths.MutexName);
            if (!Own(mutex, TimeSpan.Zero))
            {
                stepAside.Set();
                if (!Own(mutex, TimeSpan.FromSeconds(8)))
                {
                    return;
                }
            }
            try
            {
                stepAside.Reset();
                var helper = new PrismUpdateHelper(system, new WindowsPrismUpdateSystem(), paths, pin, log, progress);
                if (helper.WaitUntilClosed(TimeSpan.FromSeconds(10)))
                {
                    helper.PutIn(dataDirectory, reopens: true);
                }
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        catch (Exception exception)
        {
            log($"Prism update helper: not put in during this restart ({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>By hand, when an interrupted exchange left a Prism that does not open: <c>--prism-update-recover "&lt;Prism's folder&gt;"</c>.</summary>
    public static int RecoverFromCommandLine(string[] args)
    {
        if (args.Length != 2 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine($"Usage: CobbleMusicUpdater.exe {RecoverSwitch} <Prism's folder>");
            return 2;
        }
        var paths = new PrismUpdatePaths(PrismUpdatePaths.DefaultRoot, args[1]);
        var log = new JvmHelperLog(Path.Combine(paths.Local, "helper.log"));
        PrismUpdateText text = PrismUpdateText.ForWindows();
        (string Line, string Detail) said;
        int exitCode = 0;
        try
        {
            PrismRecovery recovery = PrismUpdateSwap.Recover(paths, log.Write);
            log.Write($"Prism update helper: by hand for {paths.PrismDirectory}: {recovery}.");
            said = recovery == PrismRecovery.Undone ? text.NotUpdated : text.Done;
        }
        catch (Exception exception)
        {
            log.Write($"Prism update helper: by hand for {paths.PrismDirectory}: {exception.Message}");
            said = text.Halfway;
            exitCode = 1;
        }
        MessageBox.Show(said.Detail, said.Line, MessageBoxButtons.OK, exitCode == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return exitCode;
    }

    internal static bool IsExact(string path, long size, string sha256)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length == size && PrismStage.HashOf(path).Equals(sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

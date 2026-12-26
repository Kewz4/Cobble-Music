using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using CobbleMusicUpdater;
using Microsoft.Win32;

/// <summary>
/// 1.2.29, the queued Prism update (PrismUpdate/*.cs), on made-up Prism folders of both kinds: what is recognised and what is left
/// alone, the pinned and the signed version, fetching, waiting for the game and Prism, the exchange with an interruption and a
/// failure at every single step, the restart at the next Play, and what must never be touched. No real Prism, no network.
/// </summary>
internal static class PrismUpdateTests
{
    private const string AccountsText = "{\"accounts\":\"nobody but Prism reads this\"}";
    private static readonly DateTime Start = new(2026, 12, 26, 3, 0, 0, DateTimeKind.Utc);

    public static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        TestPinAndSignedList(Path.Combine(root, "pin"));
        TestWhatIsLeftAlone(Path.Combine(root, "alone"));
        await TestQueuedExchangeAsync(Path.Combine(root, "queue"));
        await TestNextPinnedVersionAsync(Path.Combine(root, "next"));
        await TestFlavourAndRuntimeAsync(Path.Combine(root, "flavour"));
        await TestInterruptedAtEveryStepAsync(Path.Combine(root, "interrupted"));
        await TestFailureAtEveryStepAsync(Path.Combine(root, "failure"));
        TestClosingTheCardDuringTheExchange(Path.Combine(root, "closed-card"));
        await TestWaitsForGameAndPrismAsync(Path.Combine(root, "waiting"));
        await TestWrongFileAndNoNetworkAsync(Path.Combine(root, "wrong-file"));
        await TestDecisionsAtEachStartAsync(Path.Combine(root, "starts"));
        await TestRestartAsync(Path.Combine(root, "restart"));
        TestWindowsProgramList();
        TestCardTexts();
        Console.WriteLine("Prism update checks passed: pinned and signed version, both kinds, both builds, left-alone cases, waiting for the game, interruption and failure at every step, one restart at most, opt-out, and the player's files untouched.");
    }

    // ---------------------------------------------------------------- version

    private static void TestPinAndSignedList(string root)
    {
        Directory.CreateDirectory(root);
        PrismPin pin = PrismPin.Compiled;
        Equal(new Version(12, 0, 0), pin.Version, "the version in this updater");
        Equal("https://github.com/PrismLauncher/PrismLauncher/releases/download/12.0.0/PrismLauncher-Windows-MinGW-w64-Portable-12.0.0.zip",
            pin.UriFor(pin.FileFor(PrismFlavour.MinGw)).AbsoluteUri, "Prism's own release page");
        Equal(true, pin.Msvc.Sha256.Length == 64 && pin.MinGw.Sha256.Length == 64 && pin.Msvc.Name.Contains("MSVC-Portable"), "both builds are pinned");
        Equal(new Version(9, 4, 0), PrismPin.ParseVersion("9.4"), "two numbers are a version");
        Equal(null, PrismPin.ParseVersion("12.0.0-beta"), "a test version is not");

        using PrestageTestKey key = PrestageTestKey.Install();
        var own = new Version(1, 2, 29);
        string log = "";
        PrismPin Best() => PrismPinChannel.Best(root, own, message => log = message);
        void Store(string json, byte[]? signature = null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            File.WriteAllBytes(Path.Combine(root, "prism.json"), bytes);
            File.WriteAllBytes(Path.Combine(root, "prism.sig"), signature ?? key.Sign(bytes));
        }
        string List(string version, string minimum = "1.2.29", string more = "", string name = "PrismLauncher-Windows-MinGW-w64-Portable-12.1.0.zip") =>
            $"{{\"schemaVersion\":1,\"version\":\"{version}\",\"minimumUpdaterVersion\":\"{minimum}\",{more}\"minGw\":{{\"name\":\"{name}\",\"size\":25000000,\"sha256\":\"{new string('a', 64)}\"}},"
            + $"\"msvc\":{{\"name\":\"PrismLauncher-Windows-MSVC-Portable-12.1.0.zip\",\"size\":21000000,\"sha256\":\"{new string('b', 64)}\"}}}}";

        Equal("12.0.0", Best().VersionText, "no list: this updater's version");
        Store(List("12.1.0"));
        Equal("12.1.0", Best().VersionText, "a signed newer version counts");
        Equal(new string('b', 64), Best().Msvc.Sha256, "with its own files");
        Store(List("11.1.1"));
        Equal("12.0.0", Best().VersionText, "a signed older version never counts");
        Store(List("12.1.0"), key.Sign("something else"u8.ToArray()));
        Equal("12.0.0", Best().VersionText, "a wrong signature does not count");
        Equal(true, log.Contains("not validly signed"), "and the log says so");
        Store(List("12.1.0", minimum: "1.3.0"));
        Equal("12.0.0", Best().VersionText, "a list for a later updater does not count");
        Store(List("12.1.0", more: "\"extra\":1,"));
        Equal("12.0.0", Best().VersionText, "an unknown field does not count");
        Store(List("12.1.0", name: "../evil.zip"));
        Equal("12.0.0", Best().VersionText, "a name that is no Prism zip does not count");
        File.WriteAllText(Path.Combine(root, "prism.json"), "{");
        Equal("12.0.0", Best().VersionText, "a broken list does not count");
    }

    // ---------------------------------------------------------------- what is left alone

    private static void TestWhatIsLeftAlone(string root)
    {
        PrismKind Kind(Rig rig) => PrismInstallation.Inspect(rig.Exe, rig.Prism)!.Kind;

        var portable = new Rig(Path.Combine(root, "portable"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        Equal(PrismKind.Portable, Kind(portable), "portable.txt makes it portable");
        Equal(new Version(9, 4, 0), PrismInstallation.Inspect(portable.Exe, portable.Prism)!.Version, "its version");
        var installed = new Rig(Path.Combine(root, "installed"), "11.1.1", PrismKind.Installed, PrismFlavour.Msvc);
        Equal(PrismKind.Installed, Kind(installed), "uninstall.exe makes it installed");
        Equal(PrismFlavour.Msvc, PrismInstallation.Inspect(installed.Exe, installed.Prism)!.Flavour, "Microsoft's library makes it MSVC");
        Equal(PrismFlavour.MinGw, PrismInstallation.Inspect(portable.Exe, portable.Prism)!.Flavour, "MinGW's libraries make it MinGW");

        void Alone(string name, Action<Rig> change, string context, string version = "11.1.1")
        {
            var rig = new Rig(Path.Combine(root, name), version, PrismKind.Portable, PrismFlavour.MinGw);
            change(rig);
            string before = rig.Everything();
            Equal(PrismUpdateOutcome.NoAction, rig.Coordinator().Evaluate(rig.Updater), context);
            Equal(0, rig.Prism.HelperStarts.Count, context + ": no helper");
            Equal(before, rig.Everything(), context + ": nothing changed");
            Equal(1, rig.Log.Count, context + ": one line in the log");
        }
        Alone("no-write", rig => rig.Prism.Writable = false, "no right to write");
        Alone("wine", rig => rig.Prism.IsWine = true, "Wine");
        Alone("arm", rig => rig.Prism.IsX64Windows = false, "Windows on ARM");
        Alone("x86", rig => File.WriteAllBytes(rig.Exe, FakeExe("11.1.1", PrismFlavour.MinGw, x64: false)), "a 32-bit Prism");
        Alone(@"scoop\apps\prismlauncher\current", _ => { }, "Scoop");
        Alone("lists", rig => { File.WriteAllText(Path.Combine(rig.Folder, "install.json"), "{}"); File.WriteAllText(Path.Combine(rig.Folder, "manifest.json"), "{}"); }, "Scoop's lists");
        Alone(@"WindowsApps\Prism", _ => { }, "a store package");
        Alone("bare", rig => File.Delete(Path.Combine(rig.Folder, "portable.txt")), "neither portable nor installed");
        Alone("old", _ => { }, "older than 9", version: "8.4.0");
        Alone("opt-out", rig => File.WriteAllText(Path.Combine(rig.Updater.InstallationDirectory, JvmSettingsCoordinator.OptOutFileName), ""), "the opt-out file");
        Alone("no-prism", rig => rig.Pc.Chain = null, "not started by Prism");
        Alone("odd-dir", rig => rig.Pc.CommandLine = $"\"{rig.Exe}\" -d relative --launch Kewz", "a data folder that cannot be told");

        foreach (string version in new[] { "12.0.0", "12.1.0", "13.0.0" })
        {
            var rig = new Rig(Path.Combine(root, "new-" + version), version, PrismKind.Portable, PrismFlavour.MinGw);
            string before = rig.Everything();
            Equal(PrismUpdateOutcome.UpToDate, rig.Coordinator().Evaluate(rig.Updater), version + " is new enough");
            Equal(before, rig.Everything(), version + ": nothing changed");
            Equal(0, rig.Prism.HelperStarts.Count + rig.Prism.WriteProbes, version + ": no helper, and Prism's folder is not even tried for writing");
        }
    }

    // ---------------------------------------------------------------- the exchange

    private static async Task TestQueuedExchangeAsync(string root)
    {
        foreach (PrismKind kind in new[] { PrismKind.Portable, PrismKind.Installed })
        {
            var rig = new Rig(Path.Combine(root, kind.ToString()), kind == PrismKind.Portable ? "9.4.0" : "11.1.1", kind, PrismFlavour.MinGw);
            string mine = rig.PlayersFiles();
            string oldProgram = rig.ProgramFiles();
            Equal(PrismUpdateOutcome.Queued, rig.Coordinator().Evaluate(rig.Updater), kind + ": the first start queues it");
            Equal(true, rig.Prism.HelperStarts.Single().Outside, kind + ": the helper runs outside the launch, so the game starts");
            Equal(false, PrismUpdatePlan.Read(rig.Paths.Plan).Restart, kind + ": no restart");
            Equal(true, rig.Progress.Messages.Contains(PrismUpdateText.ForWindows().ComingLater.Line), kind + ": the card says it once");

            Equal(true, await rig.Helper().PrepareAndWaitAsync(CancellationToken.None), kind + ": fetched and everything closed");
            Equal(oldProgram, rig.ProgramFiles(), kind + ": the old program is untouched until then");
            Equal(PrismUpdatePhase.Ready, rig.State.Phase, kind + ": ready");
            Equal(1, rig.Prism.Downloads, kind + ": one download");
            Equal(PrismHelperOutcome.PutIn, rig.Helper().PutIn(rig.DataDirectory, reopens: false), kind + ": put in");
            rig.IsNew(kind + ": after the exchange");
            Equal(mine, rig.PlayersFiles(), kind + ": every file of the player is as it was");
            Equal(true, rig.Progress.Messages.Contains(PrismUpdateText.ForWindows().Done.Line), kind + ": the card says it is done");
            Equal(kind == PrismKind.Installed ? 1 : 0, rig.Prism.Noted.Count, kind + ": only an installed Prism is noted in Windows' list");

            PrismUpdateState state = rig.State;
            Equal(PrismUpdatePhase.Applied, state.Phase, kind + ": noted as done");
            string backup = Path.Combine(rig.Folder, state.Backup!);
            Equal(kind == PrismKind.Portable ? "backup_9.4.0-before-12.0.0" : "backup_11.1.1-before-12.0.0", state.Backup, kind + ": the old program's folder");
            Equal(oldProgram, Tree(backup, name => !name.StartsWith("settings") && name != "kewz-prism-update.json"), kind + ": the old program is complete in it");
            Equal(false, Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories).Any(file => file.Contains("accounts") || File.ReadAllText(file).Contains(AccountsText)), kind + ": the login was never copied");
            string[] saved = File.ReadAllLines(Path.Combine(backup, "settings", "origins.txt"));
            Equal(4, saved.Length, kind + ": prismlauncher.cfg, instgroups.json and both instance.cfg were saved");
            Equal(false, string.Join("\n", rig.Log).Contains("accounts"), kind + ": the log names no login file");
            Equal(false, File.Exists(Path.Combine(rig.Paths.Downloads, rig.Pin.MinGw.Name)) || Directory.Exists(rig.Paths.Stage) || File.Exists(rig.Paths.Journal), kind + ": nothing is left over");

            rig.Pc.Now += TimeSpan.FromHours(1);
            Equal(PrismUpdateOutcome.UpToDate, rig.Coordinator().Evaluate(rig.Updater), kind + ": the next start finds it new");
            Equal(true, Directory.Exists(backup), kind + ": the old program is kept for some days");
            rig.Pc.Now += PrismUpdateState.KeepOldProgram;
            Write(Path.Combine(rig.Updater.InstallationDirectory, "prism-update", "prism-helper-1234.exe"), "the helper's second name");
            rig.Coordinator().Evaluate(rig.Updater);
            Equal(false, Directory.Exists(Path.Combine(rig.Updater.InstallationDirectory, "prism-update")), kind + ": the helper's folder goes");
            Equal(false, Directory.Exists(backup), kind + ": then it goes");
            Equal(mine, rig.PlayersFiles(), kind + ": and still nothing of the player's");
            rig.IsNew(kind + ": after tidying");
        }
    }

    /// <summary>The signed list has moved on: from the version of this updater to a later one, on the same Prism, the day after.</summary>
    private static async Task TestNextPinnedVersionAsync(string root)
    {
        var rig = new Rig(root, "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
        await rig.Helper().PrepareAndWaitAsync(CancellationToken.None);
        rig.Helper().PutIn(rig.DataDirectory, false);
        string first = rig.State.Backup!;
        rig.Pc.Now += TimeSpan.FromDays(1);
        PrismPin later = rig.NextPin("12.1.0");
        Equal(PrismUpdateOutcome.Queued, new PrismUpdateCoordinator(rig.Pc, rig.Prism, rig.Root, later, rig.Log.Add, null).Evaluate(rig.Updater), "a later pinned version is queued");
        PrismUpdateHelper Later() => new(rig.Pc, rig.Prism, rig.Paths, later, rig.Log.Add, null);
        Equal(true, await Later().PrepareAndWaitAsync(CancellationToken.None), "fetched");
        Equal(PrismHelperOutcome.PutIn, Later().PutIn(rig.DataDirectory, false), "put in");
        Equal(new Version(12, 1, 0), rig.Prism.FileVersion(rig.Exe), "the later version runs");
        Equal("backup_12.0.0-before-12.1.0", PrismUpdateState.Load(rig.Paths, "12.1.0").Backup, "the one before it is kept");
        Equal(false, Directory.Exists(Path.Combine(rig.Folder, first)), "and the one before that is gone");
        Equal(0, Directory.EnumerateFiles(rig.Paths.Downloads).Count(), "no download is left");
        Equal(PrismUpdateOutcome.UpToDate, rig.Coordinator().Evaluate(rig.Updater), "without the list (12.0.0 is this updater's own) nothing goes back");
        Equal(new Version(12, 1, 0), rig.Prism.FileVersion(rig.Exe), "it stays");
    }

    private static async Task TestFlavourAndRuntimeAsync(string root)
    {
        var msvc = new Rig(Path.Combine(root, "msvc"), "11.1.1", PrismKind.Installed, PrismFlavour.Msvc);
        Equal(true, await msvc.Helper().PrepareAndWaitAsync(CancellationToken.None) && msvc.Helper().PutIn(msvc.DataDirectory, false) == PrismHelperOutcome.PutIn, "an MSVC Prism");
        Equal(PrismFlavour.Msvc, PrismProgram.FlavourOf(msvc.Exe), "stays MSVC");

        var oldRuntime = new Rig(Path.Combine(root, "old-runtime"), "11.1.1", PrismKind.Installed, PrismFlavour.Msvc);
        oldRuntime.Prism.Runtime = new Version(14, 29, 30139);
        Equal(true, await oldRuntime.Helper().PrepareAndWaitAsync(CancellationToken.None) && oldRuntime.Helper().PutIn(oldRuntime.DataDirectory, false) == PrismHelperOutcome.PutIn, "with an old Microsoft runtime");
        Equal(PrismFlavour.MinGw, PrismProgram.FlavourOf(oldRuntime.Exe), "it becomes MinGW, which brings everything");

        var doesNotStart = new Rig(Path.Combine(root, "msvc-does-not-start"), "11.1.1", PrismKind.Portable, PrismFlavour.Msvc);
        doesNotStart.Prism.Silent.Add(PrismFlavour.Msvc);
        Equal(true, await doesNotStart.Helper().PrepareAndWaitAsync(CancellationToken.None), "an MSVC build that does not start here");
        Equal(PrismFlavour.MinGw, PrismProgram.FlavourOf(Path.Combine(doesNotStart.Paths.Stage, PrismProgram.ExeName)), "is replaced by the MinGW one");

        var unknown = new Rig(Path.Combine(root, "unknown"), "10.0.5", PrismKind.Portable, null);
        Equal(null, PrismProgram.FlavourOf(unknown.Exe), "a build that names neither");
        Equal(true, await unknown.Helper().PrepareAndWaitAsync(CancellationToken.None), "is still updated");
        Equal(PrismFlavour.MinGw, PrismProgram.FlavourOf(Path.Combine(unknown.Paths.Stage, PrismProgram.ExeName)), "with MinGW");

        var never = new Rig(Path.Combine(root, "never-starts"), "10.0.5", PrismKind.Portable, PrismFlavour.MinGw);
        never.Prism.Silent.Add(PrismFlavour.MinGw);
        string before = never.PlayersFiles() + never.ProgramFiles();
        Equal(false, await never.Helper().PrepareAndWaitAsync(CancellationToken.None), "a new Prism that does not start on this PC");
        Equal(before, never.PlayersFiles() + never.ProgramFiles(), "is never put in");
        Equal(1, never.State.Failures, "and counts as a failed try");
        Equal(false, Directory.Exists(never.Paths.Stage), "its files go");
    }

    private static async Task TestInterruptedAtEveryStepAsync(string root)
    {
        foreach (PrismKind kind in new[] { PrismKind.Portable, PrismKind.Installed })
        {
            var steps = new List<string>();
            var counting = new Rig(Path.Combine(root, kind + "-count"), "9.4.0", kind, PrismFlavour.MinGw);
            await counting.Helper().PrepareAndWaitAsync(CancellationToken.None);
            Equal(PrismHelperOutcome.PutIn, counting.Helper(steps.Add).PutIn(counting.DataDirectory, false), "a full run");
            Equal("out prismlauncher.exe", steps[1], "the old prismlauncher.exe leaves first");
            Equal("in prismlauncher.exe", steps[^2], "the new prismlauncher.exe arrives last");
            Equal(true, steps.Count > 20, "every rename is a step");
            // Every step has a Prism folder of its own, so they run side by side.
            await Parallel.ForEachAsync(Enumerable.Range(0, steps.Count), async (index, _) =>
            {
                var rig = new Rig(Path.Combine(root, $"{kind}-{index:00}"), "9.4.0", kind, PrismFlavour.MinGw);
                string mine = rig.PlayersFiles();
                string old = rig.ProgramFiles();
                await rig.Helper().PrepareAndWaitAsync(CancellationToken.None);
                int now = 0;
                Throws<PrismSwapInterruptedException>(() => rig.Helper(_ =>
                {
                    if (now++ == index)
                    {
                        throw new PrismSwapInterruptedException();
                    }
                }).PutIn(rig.DataDirectory, false));
                string context = $"{kind}, ended at '{steps[index]}'";
                Equal(true, File.Exists(rig.Paths.Journal), context + ": the note is there");
                bool complete = steps[index] is "in prismlauncher.exe" or "checked";
                string repair = File.ReadAllText(PrismUpdateSwap.RepairFileNames.Select(name => Path.Combine(rig.Folder, name)).Single(File.Exists));
                Equal(true, repair.Contains("CobbleMusicUpdater.exe\" --prism-update-recover \"%~dp0.\""), context + ": the file to double-click is there");
                if (File.Exists(rig.Exe))
                {
                    Equal(PrismUpdateOutcome.Queued, rig.Coordinator().Evaluate(rig.Updater), context + ": the next start sees it");
                }

                PrismRecovery recovery = PrismUpdateSwap.Recover(rig.Paths, _ => { });
                Equal(complete ? PrismRecovery.Finished : PrismRecovery.Undone, recovery, context);
                if (complete)
                {
                    rig.IsNew(context);
                }
                else
                {
                    Equal(old, rig.ProgramFiles(), context + ": the old program is whole again");
                    Equal(false, Directory.EnumerateDirectories(rig.Folder, "backup_*").Any(), context + ": no folder is left");
                }
                Equal(mine, rig.PlayersFiles(), context + ": the player's files");
                Equal(false, File.Exists(rig.Paths.Journal) || PrismUpdateSwap.RepairFileNames.Any(name => File.Exists(Path.Combine(rig.Folder, name))), context + ": the note and the repair file are gone");
            });

            // The whole way through the helper of the next start: settle, try once more, done. No second download.
            var again = new Rig(Path.Combine(root, kind + "-again"), "9.4.0", kind, PrismFlavour.MinGw);
            await again.Helper().PrepareAndWaitAsync(CancellationToken.None);
            int count = 0;
            Throws<PrismSwapInterruptedException>(() => again.Helper(_ =>
            {
                if (++count == 12)
                {
                    throw new PrismSwapInterruptedException();
                }
            }).PutIn(again.DataDirectory, false));
            Equal(true, await again.Helper().PrepareAndWaitAsync(CancellationToken.None), "the next helper undoes it and is ready again");
            Equal(1, again.State.Failures, "the interruption counts as a failed try");
            Equal(PrismHelperOutcome.PutIn, again.Helper().PutIn(again.DataDirectory, false), "and puts it in");
            Equal(1, again.Prism.Downloads, "without fetching it again");
            again.IsNew("after the second try");
        }

        var foreignNote = new Rig(Path.Combine(root, "foreign-note"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        File.WriteAllText(foreignNote.Paths.Journal, "{\"schema\":1,\"backup\":\"backup_9.4.0-before-12.0.0\",\"old\":[\"instances\"],\"new\":[\"accounts.json\"]}");
        Throws<InvalidDataException>(() => PrismUpdateSwap.Recover(foreignNote.Paths, _ => { }));
        Equal(true, File.Exists(Path.Combine(foreignNote.Folder, "accounts.json")) && Directory.Exists(Path.Combine(foreignNote.Folder, "instances")), "a note that names the player's things moves nothing");
    }

    private static async Task TestFailureAtEveryStepAsync(string root)
    {
        var steps = new List<string>();
        var counting = new Rig(Path.Combine(root, "count"), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
        await counting.Helper().PrepareAndWaitAsync(CancellationToken.None);
        counting.Helper(steps.Add).PutIn(counting.DataDirectory, false);
        await Parallel.ForEachAsync(Enumerable.Range(0, steps.Count), async (index, _) =>
        {
            var rig = new Rig(Path.Combine(root, index.ToString("00")), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
            string mine = rig.PlayersFiles();
            string old = rig.ProgramFiles();
            await rig.Helper().PrepareAndWaitAsync(CancellationToken.None);
            int now = 0;
            PrismHelperOutcome outcome = rig.Helper(_ =>
            {
                if (now++ == index)
                {
                    throw new IOException("the disk says no");
                }
            }).PutIn(rig.DataDirectory, false);
            string context = $"a failure at '{steps[index]}'";
            Equal(PrismHelperOutcome.Failed, outcome, context);
            Equal(old, rig.ProgramFiles(), context + ": the old Prism is back");
            Equal(mine, rig.PlayersFiles(), context + ": the player's files");
            Equal(1, rig.State.Failures, context + ": counted");
            Equal(false, File.Exists(rig.Paths.Journal) || Directory.EnumerateDirectories(rig.Folder, "backup_*").Any(), context + ": nothing left over");
            Equal(true, PrismStage.LoadVerified(rig.Paths, "12.0.0") is not null, context + ": the new files are kept for the next try");
            Equal(true, rig.Progress.Messages.Contains(PrismUpdateText.ForWindows().NotUpdated.Line), context + ": the card says so");
            Equal(PrismUpdateOutcome.TriedRecently, rig.Coordinator().Evaluate(rig.Updater), context + ": not again at once");
        });

        // Something holds a file of the old program while it is being put back, for longer than one rename waits.
        var held = new Rig(Path.Combine(root, "held"), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
        string whole = held.ProgramFiles();
        await held.Helper().PrepareAndWaitAsync(CancellationToken.None);
        FileStream? holder = null;
        held.Pc.OnSleep = () => holder?.Dispose();
        Equal(PrismHelperOutcome.Failed, held.Helper(step =>
        {
            if (step == "in Qt6Core.dll")
            {
                holder = new FileStream(Path.Combine(Directory.EnumerateDirectories(held.Folder, "backup_*").Single(), "jars", "NewLaunch.jar"), FileMode.Open, FileAccess.Read, FileShare.None);
                throw new IOException("the disk says no");
            }
        }).PutIn(held.DataDirectory, false), "a failure while a file is held");
        Equal(whole, held.ProgramFiles(), "waits until the file is free and brings the old Prism back whole");
        Equal(false, File.Exists(held.Paths.Journal), "with nothing left to settle");

        // The same, but it is never let go: Prism is not opened half, and the note and the repair file stay.
        var stuck = new Rig(Path.Combine(root, "stuck"), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
        await stuck.Helper().PrepareAndWaitAsync(CancellationToken.None);
        stuck.Prism.Open = 1;
        stuck.Pc.OnPrismClosed = () => stuck.Prism.Open = 0;
        stuck.Coordinator().Evaluate(stuck.Updater);
        stuck.Pc.EndPreLaunch();
        FileStream? never = null;
        Equal(PrismHelperOutcome.Failed, stuck.Helper(step =>
        {
            if (step == "in Qt6Core.dll")
            {
                never = new FileStream(Path.Combine(Directory.EnumerateDirectories(stuck.Folder, "backup_*").Single(), "jars", "NewLaunch.jar"), FileMode.Open, FileAccess.Read, FileShare.None);
                throw new IOException("the disk says no");
            }
        }).RunRestart(PrismUpdatePlan.Read(stuck.Paths.Plan)), "a file that is never let go");
        Equal(0, stuck.Pc.Relaunches.Count, "a half Prism is not opened");
        Equal(true, File.Exists(stuck.Paths.Journal) && PrismUpdateSwap.RepairFileNames.Any(name => File.Exists(Path.Combine(stuck.Folder, name))), "the note and the file to double-click stay");
        Equal(PrismUpdateText.ForWindows().Halfway.Line, stuck.Progress.Messages[^1], "and the card's last word says so");
        never!.Dispose();
        Equal(PrismRecovery.Undone, PrismUpdateSwap.Recover(stuck.Paths, _ => { }), "the double-click brings the old Prism back");

        var three = new Rig(Path.Combine(root, "three"), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            Equal(PrismUpdateOutcome.Queued, three.Coordinator().Evaluate(three.Updater), $"try {attempt} is made");
            Equal(true, await three.Helper().PrepareAndWaitAsync(CancellationToken.None), $"try {attempt} is ready");
            three.Helper(_ => throw new IOException("no")).PutIn(three.DataDirectory, false);
            three.Pc.Now += TimeSpan.FromHours(1);
            three.Prism.HelperStarts.Clear();
        }
        Equal(PrismUpdateOutcome.GaveUp, three.Coordinator().Evaluate(three.Updater), "after three failures it stops for this version");
        Equal(0, three.Prism.HelperStarts.Count, "no helper any more");
        Equal(false, Directory.Exists(three.Paths.Stage), "and the new files go");
        PrismPin later = three.Pin with { VersionText = "12.0.1" }; // the signed list has moved on
        Equal(PrismUpdateOutcome.Queued, new PrismUpdateCoordinator(three.Pc, three.Prism, three.Root, later, three.Log.Add, null).Evaluate(three.Updater), "a later version is tried again");

        // Something the player keeps under a program name of the new version, unknown to the old one.
        var missing = new Rig(Path.Combine(root, "instance-lost"), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
        string before = missing.ProgramFiles();
        await missing.Helper().PrepareAndWaitAsync(CancellationToken.None);
        string config = Path.Combine(missing.DataDirectory, "instances", "Other", "instance.cfg");
        Equal(PrismHelperOutcome.Failed, missing.Helper(step =>
        {
            if (step == "in prismlauncher.exe")
            {
                File.Delete(config);
            }
        }).PutIn(missing.DataDirectory, false), "an instance that is not there afterwards");
        Equal(before, missing.ProgramFiles(), "brings the old Prism back");
    }

    /// <summary>The X of the card ends the whole process. In a process of its own: it is told to end in the middle of an exchange.</summary>
    private static void TestClosingTheCardDuringTheExchange(string root)
    {
        using Process child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { ExitProbe, root } })!;
        Equal(true, child.WaitForExit(60_000), "the closed card's process ends");
        Equal(7, child.ExitCode, "by the X, not by the end of its work");
        string folder = Path.Combine(root, "Prism Launcher");
        Equal(false, File.Exists(Path.Combine(folder, ".kewz-prism-update.json")) || Directory.Exists(Path.Combine(folder, ".kewz-prism-new")), "but only after the exchange was complete");
        Equal(true, Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(folder, PrismProgram.ExeName))).Contains("VERSION=12.0.0;"), "the new Prism is in");
    }

    internal const string ExitProbe = "--prism-update-exit-probe";

    /// <summary>The child of the test above: every step takes a moment, and after the third one another thread ends the process.</summary>
    internal static async Task<int> RunExitProbeAsync(string root)
    {
        var rig = new Rig(root, "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        await rig.Helper().PrepareAndWaitAsync(CancellationToken.None);
        int steps = 0;
        rig.Helper(_ =>
        {
            if (++steps == 3)
            {
                new Thread(() => Environment.Exit(7)) { IsBackground = true }.Start();
            }
            Thread.Sleep(40);
        }).PutIn(rig.DataDirectory, false);
        Thread.Sleep(5_000);
        return 0;
    }

    // ---------------------------------------------------------------- waiting, wrong files

    private static async Task TestWaitsForGameAndPrismAsync(string root)
    {
        var rig = new Rig(Path.Combine(root, "game"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        rig.Prism.Open = 1;
        string old = rig.ProgramFiles();
        var game = new FileStream(Path.Combine(rig.Folder, "jars", "NewLaunch.jar"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int pauses = 0;
        PrismUpdateHelper helper = rig.Helper(pause: duration =>
        {
            rig.Pc.Now += duration;
            pauses++;
            if (pauses == 5)
            {
                rig.Prism.Open = 0; // Prism is closed, the game goes on
            }
            if (pauses == 12)
            {
                Equal(old, rig.ProgramFiles(), "a game still runs: the old program stays");
                Equal(Path.Combine("jars", "NewLaunch.jar"), PrismProgram.FirstInUse(rig.Folder), "it is seen by the file it keeps open");
                game.Dispose();
            }
            return false;
        });
        Equal(true, await helper.PrepareAndWaitAsync(CancellationToken.None), "it waits for the game and Prism");
        Equal(true, pauses >= 12, "until both are closed");
        Equal(null, PrismProgram.FirstInUse(rig.Folder), "then nothing is in use");

        var never = new Rig(Path.Combine(root, "never-closed"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        never.Prism.Open = 1;
        string before = never.PlayersFiles() + never.ProgramFiles();
        Equal(false, await never.Helper().PrepareAndWaitAsync(CancellationToken.None), "twelve hours open: it ends");
        Equal(before, never.PlayersFiles() + never.ProgramFiles(), "without a change");
        Equal(PrismUpdatePhase.Ready, never.State.Phase, "and stays ready for the next Play");
        Equal(0, never.State.Failures, "that is no failure");
        Equal(false, never.Helper(pause: _ => true).WaitUntilClosed(), "a newer helper takes over");
    }

    private static async Task TestWrongFileAndNoNetworkAsync(string root)
    {
        var wrong = new Rig(Path.Combine(root, "wrong"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        wrong.Prism.OnDownload = path => File.AppendAllText(path, "x");
        string before = wrong.PlayersFiles() + wrong.ProgramFiles();
        Equal(false, await wrong.Helper().PrepareAndWaitAsync(CancellationToken.None), "a file that is not the pinned one");
        Equal(1, wrong.State.Failures, "counts");
        Equal(before, wrong.PlayersFiles() + wrong.ProgramFiles(), "and changes nothing");
        Equal(false, Directory.Exists(wrong.Paths.Stage), "it is not even unpacked");

        var offline = new Rig(Path.Combine(root, "offline"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        offline.Prism.OnDownload = _ => throw new HttpRequestException("no internet");
        Equal(false, await offline.Helper().PrepareAndWaitAsync(CancellationToken.None), "no internet");
        offline.Prism.OnDownload = _ => throw new IOException("the line broke off");
        Equal(false, await offline.Helper().PrepareAndWaitAsync(CancellationToken.None), "a broken line");
        Equal(0, offline.State.Failures, "are no failures");
        offline.Prism.OnDownload = null;
        Equal(true, await offline.Helper().PrepareAndWaitAsync(CancellationToken.None), "the next start gets it");

        // A zip with a name that is not part of the program (it could be the player's) is refused as a whole.
        var foreign = new Rig(Path.Combine(root, "foreign"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw, extraEntry: "instances/evil.txt");
        Equal(false, await foreign.Helper().PrepareAndWaitAsync(CancellationToken.None), "a zip that holds more than the program");
        Equal(false, Directory.Exists(foreign.Paths.Stage), "is not taken");
        Equal(1, foreign.State.Failures, "and counts");

        // The unpacked files are measured again right before the exchange.
        var changed = new Rig(Path.Combine(root, "changed"), "9.4.0", PrismKind.Portable, PrismFlavour.MinGw);
        await changed.Helper().PrepareAndWaitAsync(CancellationToken.None);
        File.AppendAllText(Path.Combine(changed.Paths.Stage, "Qt6Core.dll"), "x");
        string old = changed.ProgramFiles();
        Equal(PrismHelperOutcome.Nothing, changed.Helper().PutIn(changed.DataDirectory, false), "a file that changed while waiting");
        Equal(old, changed.ProgramFiles(), "stops the exchange before it begins");
        changed.Prism.Downloads = 0;
        Equal(true, await changed.Helper().PrepareAndWaitAsync(CancellationToken.None) && changed.Prism.Downloads == 0, "it is unpacked again from the file that is there");
    }

    // ---------------------------------------------------------------- decisions, restart

    private static async Task TestDecisionsAtEachStartAsync(string root)
    {
        var rig = new Rig(Path.Combine(root, "steps"), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
        Equal(PrismUpdateOutcome.Queued, rig.Coordinator().Evaluate(rig.Updater), "first start");
        Equal(PrismUpdateOutcome.Queued, rig.Coordinator().Evaluate(rig.Updater), "second start, the helper is gone: a new one");
        Equal(1, rig.Progress.Messages.Count(message => message == PrismUpdateText.ForWindows().ComingLater.Line), "the card says it once, not at every start");
        rig.Prism.Waiting = true;
        Equal(PrismUpdateOutcome.AlreadyWaiting, rig.Coordinator().Evaluate(rig.Updater), "the helper still fetches: nothing more is started");
        Equal(0, rig.Pc.FailPreLaunchCalls, "no start was stopped");

        rig.Prism.Waiting = false;
        await rig.Helper().PrepareAndWaitAsync(CancellationToken.None);
        rig.Prism.Waiting = true;
        rig.Prism.Open = 1;
        rig.Prism.HelperStarts.Clear();
        ProcessIdentity otherGame = new(77, Start, @"C:\java\javaw.exe");
        rig.Pc.Children.Add(otherGame);
        Equal(PrismUpdateOutcome.AlreadyWaiting, rig.Coordinator().Evaluate(rig.Updater), "ready, but another game runs from this Prism: no restart");
        rig.Pc.Children.Remove(otherGame);
        rig.Prism.Open = 2;
        Equal(PrismUpdateOutcome.AlreadyWaiting, rig.Coordinator().Evaluate(rig.Updater), "ready, but another Prism is open: no restart");
        rig.Prism.Open = 1;
        rig.Pc.CommandLine = $"\"{rig.Exe}\" --show Kewz";
        Equal(PrismUpdateOutcome.AlreadyWaiting, rig.Coordinator().Evaluate(rig.Updater), "ready, but Prism's start could not be repeated: no restart");
        rig.Pc.CommandLine = $"\"{rig.Exe}\" --alive -l Kewz";
        rig.Pc.FailPreLaunchResult = false;
        Equal(PrismUpdateOutcome.AbortFailed, rig.Coordinator().Evaluate(rig.Updater), "a launch that cannot be stopped goes on");
        Equal(false, File.Exists(rig.Paths.Plan), "and the helper's order is taken back");
        rig.Pc.FailPreLaunchResult = true;
        rig.Prism.WritesReady = false;
        Equal(PrismUpdateOutcome.HelperDidNotStart, rig.Coordinator().Evaluate(rig.Updater), "a helper that does not answer: the game starts");
        Equal(1, rig.Pc.FailPreLaunchCalls, "without stopping the launch");
        rig.Prism.WritesReady = true;
        rig.Prism.HelperStarts.Clear();
        Equal(PrismUpdateOutcome.RestartStarted, rig.Coordinator().Evaluate(rig.Updater), "ready and Prism was never closed: one restart");
        Equal(false, rig.Prism.HelperStarts.Single().Outside, "with the helper of the memory step's kind");
        PrismUpdatePlan plan = PrismUpdatePlan.Read(rig.Paths.Plan);
        Equal("--alive --launch Kewz", string.Join(" ", plan.RelaunchArguments), "Prism opens again with this instance");
        Equal(null, PrismUpdateHelper.Validate(plan, rig.Paths.Plan, rig.Paths, rig.Pc), "the helper accepts the order");
        plan.RelaunchArguments = ["--launch", "Other"];
        Equal(true, PrismUpdateHelper.Validate(plan, rig.Paths.Plan, rig.Paths, rig.Pc) is not null, "but no other arguments");
        plan.Restart = false;
        Equal(true, PrismUpdateHelper.Validate(plan, Path.Combine(root, "plan.json"), rig.Paths, rig.Pc) is not null, "and no order from another place");
    }

    private static async Task TestRestartAsync(string root)
    {
        async Task<(Rig Rig, PrismUpdatePlan Plan)> ReadyAsync(string name)
        {
            var rig = new Rig(Path.Combine(root, name), "11.1.1", PrismKind.Portable, PrismFlavour.MinGw);
            await rig.Helper().PrepareAndWaitAsync(CancellationToken.None);
            rig.Prism.Open = 1;
            rig.Pc.OnPrismClosed = () => rig.Prism.Open = 0;
            Equal(PrismUpdateOutcome.RestartStarted, rig.Coordinator().Evaluate(rig.Updater), name + ": the start is stopped");
            rig.Pc.EndPreLaunch();
            return (rig, PrismUpdatePlan.Read(rig.Paths.Plan));
        }

        (Rig good, PrismUpdatePlan plan) = await ReadyAsync("good");
        string mine = good.PlayersFiles();
        Equal(PrismHelperOutcome.PutIn, good.Helper().RunRestart(plan), "the restart puts it in");
        good.IsNew("after the restart");
        Equal(mine, good.PlayersFiles(), "the player's files after the restart");
        Equal("--launch Kewz", string.Join(" ", good.Pc.Relaunches.Single()), "Prism opens once, with this instance");
        Equal(0, good.Pc.Terminated, "Prism closed by itself when asked");
        good.Pc.Now += TimeSpan.FromSeconds(30);
        Equal(PrismUpdateOutcome.UpToDate, good.Coordinator().Evaluate(good.Updater), "the start that follows has nothing to do");

        (Rig failing, plan) = await ReadyAsync("failing");
        string old = failing.ProgramFiles();
        Equal(PrismHelperOutcome.Failed, failing.Helper(_ => throw new IOException("no")).RunRestart(plan), "an exchange that fails");
        Equal(old, failing.ProgramFiles(), "brings the old Prism back");
        Equal(1, failing.Pc.Relaunches.Count, "and it opens again all the same");
        failing.Pc.Now += TimeSpan.FromSeconds(30);
        Equal(PrismUpdateOutcome.TriedRecently, failing.Coordinator().Evaluate(failing.Updater), "the start that follows does not restart again");

        (Rig game, plan) = await ReadyAsync("game");
        game.Pc.Children.Add(new ProcessIdentity(78, Start, @"C:\java\javaw.exe"));
        old = game.ProgramFiles();
        Equal(PrismHelperOutcome.GameRuns, game.Helper().RunRestart(plan), "a game that started meanwhile");
        Equal(0, game.Pc.CloseRequests + game.Pc.Terminated + game.Pc.Relaunches.Count, "keeps its Prism: not asked, not ended, not opened again");
        Equal(old, game.ProgramFiles(), "and nothing is exchanged");

        (Rig stubborn, plan) = await ReadyAsync("stubborn");
        stubborn.Pc.ClosesWhenAsked = false;
        File.WriteAllText(Path.Combine(stubborn.DataDirectory, "prismlauncher.cfg.lock"), "");
        Equal(PrismHelperOutcome.Failed, stubborn.Helper().RunRestart(plan), "a Prism that writes its settings and does not close");
        Equal(0, stubborn.Pc.Terminated, "is not ended");
        File.Delete(Path.Combine(stubborn.DataDirectory, "prismlauncher.cfg.lock"));
        (Rig hanging, plan) = await ReadyAsync("hanging");
        hanging.Pc.ClosesWhenAsked = false;
        Equal(PrismHelperOutcome.PutIn, hanging.Helper().RunRestart(plan), "a Prism that hangs");
        Equal(1, hanging.Pc.Terminated, "is ended after 20 requests, with no game and no settings being written");

        (Rig back, plan) = await ReadyAsync("taken-back");
        File.Delete(back.Paths.Plan);
        Equal(PrismHelperOutcome.Nothing, back.Helper().RunRestart(plan), "an order that was taken back");
        Equal(0, back.Pc.CloseRequests, "does not close Prism");
    }

    private static void TestWindowsProgramList()
    {
        string name = @"Software\CobbleMusicUpdaterTests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(name))
            {
                key.SetValue("InstallLocation", @"C:\Somewhere\PrismLauncher");
                key.SetValue("DisplayVersion", "11.1.1");
            }
            string Shown()
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(name)!;
                return $"{key.GetValue("DisplayVersion")} {key.GetValue("Version")} {key.GetValue("VersionMajor")}";
            }
            WindowsPrismUpdateSystem.NoteInstalledVersion(Registry.CurrentUser, name, @"D:\Other\PrismLauncher", "12.0.0", _ => { });
            Equal("11.1.1  ", Shown(), "an entry about another folder stays");
            WindowsPrismUpdateSystem.NoteInstalledVersion(Registry.CurrentUser, name, @"c:\somewhere\prismlauncher\", "12.0.0", _ => { });
            Equal("12.0.0 12.0.0.0 12", Shown(), "the entry about this folder names the new version");
            WindowsPrismUpdateSystem.NoteInstalledVersion(Registry.CurrentUser, name + "-none", @"C:\Somewhere\PrismLauncher", "12.0.0", _ => { });
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\CobbleMusicUpdaterTests", throwOnMissingSubKey: false);
        }
    }

    private static void TestCardTexts()
    {
        foreach (PrismUpdateText text in new[] { PrismUpdateText.English, PrismUpdateText.Spanish })
        {
            foreach ((string line, string detail) in new[] { text.ComingLater, text.RestartingNow, text.Updating, text.Done, text.DoneReopening, text.NotUpdated, text.NotUpdatedReopening, text.Halfway, text.PressPlayAgain })
            {
                Equal(true, line.Length is > 10 and <= 55 && detail.Length is > 10 and <= 75, "the card has room for: " + line + " / " + detail);
                Equal(detail, PrismUpdateText.Say((line, detail)).Detail, "the second line is always given");
            }
        }
        Equal(false, PrismUpdateText.English.Done == PrismUpdateText.Spanish.Done, "two languages");
    }

    // ---------------------------------------------------------------- the made-up PC

    /// <summary>One made-up Prism folder with two instances, a login file, the new version's zips and the start that Prism runs.</summary>
    private sealed class Rig
    {
        public Rig(string root, string version, PrismKind kind, PrismFlavour? flavour, string? extraEntry = null)
        {
            Folder = Path.Combine(root, "Prism Launcher");
            Root = Path.Combine(root, "local");
            DataDirectory = kind == PrismKind.Portable ? Folder : Path.Combine(root, "roaming", "PrismLauncher");
            foreach (string directory in new[] { "iconengines", "imageformats", "jars", "platforms", "styles", "tls" })
            {
                Write(Path.Combine(Folder, directory, "old-" + directory + ".dll"), $"{directory} {version}");
            }
            Write(Path.Combine(Folder, "jars", "NewLaunch.jar"), "starts games " + version);
            foreach (string file in new[] { "Qt6Core.dll", "Qt6Core5Compat.dll", "libOnlyInTheOldOne.dll", "qt.conf", "qtlogging.ini", "manifest.txt", "prismlauncher_filelink.exe", "prismlauncher_updater.exe" })
            {
                Write(Path.Combine(Folder, file), $"{file} {version}");
            }
            File.WriteAllBytes(Exe, FakeExe(version, flavour));
            Write(Path.Combine(Folder, kind == PrismKind.Portable ? "portable.txt" : "uninstall.exe"), "of the first day");
            Write(Path.Combine(DataDirectory, "prismlauncher.cfg"), "[General]\nConfigVersion=1.2\nInstanceDir=instances\nLanguage=es\n");
            Write(Path.Combine(DataDirectory, "accounts.json"), AccountsText);
            Write(Path.Combine(DataDirectory, "instances", "instgroups.json"), "{\"groups\":{}}");
            foreach (string instance in new[] { "Kewz", "Other" })
            {
                Write(Path.Combine(DataDirectory, "instances", instance, "instance.cfg"), "[General]\nname=" + instance + "\n");
                Write(Path.Combine(DataDirectory, "instances", instance, "minecraft", "options.txt"), "fov:0.5 " + instance);
            }
            foreach (string own in new[] { "assets/a.txt", "libraries/l.jar", "meta/m.json", "java/bin/java.exe", "icons/i.png", "themes/t.css", "cache/c", "my notes.txt" })
            {
                Write(Path.Combine(DataDirectory, own.Replace('/', '\\')), "own " + own);
            }
            string instanceDirectory = Path.Combine(DataDirectory, "instances", "Kewz");
            string minecraft = Path.Combine(instanceDirectory, "minecraft");
            string installation = Path.Combine(minecraft, "cobble-music-updater");
            Directory.CreateDirectory(installation);
            Updater = new UpdaterPaths(instanceDirectory, minecraft, installation, Path.Combine(installation, "updater.json"), Path.Combine(installation, "state.json"), Path.Combine(root, "instance-local"));

            string zips = Path.Combine(root, "github");
            Directory.CreateDirectory(zips);
            Pin = new PrismPin("12.0.0", Zip(zips, "12.0.0", PrismFlavour.MinGw, extraEntry), Zip(zips, "12.0.0", PrismFlavour.Msvc, extraEntry));
            Paths = new PrismUpdatePaths(Root, Folder);
            Prism = new FakePrismSystem(this, zips);
            Pc = new FakePc(this, instanceDirectory);
        }

        public string Root { get; }
        public string Folder { get; }
        public string DataDirectory { get; }
        public string Exe => Path.Combine(Folder, PrismProgram.ExeName);
        public UpdaterPaths Updater { get; }
        public PrismPin Pin { get; }
        public PrismUpdatePaths Paths { get; }
        public FakePrismSystem Prism { get; }
        public FakePc Pc { get; }
        public List<string> Log { get; } = [];
        public RecordingProgress Progress { get; } = new();
        public PrismUpdateState State => PrismUpdateState.Load(Paths, Pin.VersionText);

        public PrismUpdateCoordinator Coordinator() => new(Pc, Prism, Root, Pin, Log.Add, Progress);

        public PrismUpdateHelper Helper(Action<string>? step = null, Func<TimeSpan, bool>? pause = null) => new(Pc, Prism, Paths, Pin, Log.Add, Progress, pause, step);

        /// <summary>Every program file with its hash.</summary>
        public string ProgramFiles() => Tree(Folder, name => PrismProgram.EntriesIn(Folder).Contains(name.Split('\\')[0]));

        /// <summary>Everything that is the player's: contents and times, so a file that was moved away and back or written again is seen.</summary>
        public string PlayersFiles() => string.Join("\n", new[] { Folder, DataDirectory }.Distinct().SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(file => IsPlayers(Path.GetRelativePath(directory, file).Split('\\')[0]))
            .Order().Select(file => $"{file} {File.GetLastWriteTimeUtc(file).Ticks} {File.GetCreationTimeUtc(file).Ticks} {PrismStage.HashOf(file)}")));

        public string Everything() => Tree(Path.GetDirectoryName(Folder)!, _ => true);

        public void IsNew(string context)
        {
            Equal(new Version(12, 0, 0), Prism.FileVersion(Exe), context + ": the new version");
            using ZipArchive zip = ZipFile.OpenRead(Path.Combine(Prism.Zips, Pin.FileFor(PrismProgram.FlavourOf(Exe)!.Value).Name));
            string expected = string.Join("\n", zip.Entries.Where(entry => entry.FullName != "portable.txt").Select(entry =>
            {
                using Stream stream = entry.Open();
                return $"{entry.FullName.Replace('/', '\\')} {Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant()}";
            }).Order(StringComparer.Ordinal));
            Equal(expected, ProgramFiles(), context + ": exactly the new program's files, nothing of the old one between them");
            Equal(false, Directory.Exists(Paths.Stage), context + ": the waiting folder is gone");
        }

        private static bool IsPlayers(string name) => !PrismProgram.IsProgramFile(name) && !PrismProgram.IsProgramFolder(name)
            && !name.StartsWith("backup_", StringComparison.Ordinal) && !name.StartsWith(".kewz-prism", StringComparison.Ordinal);

        public PrismPin NextPin(string version) => new(version, Zip(Prism.Zips, version, PrismFlavour.MinGw, null), Zip(Prism.Zips, version, PrismFlavour.Msvc, null));

        private static PrismPinFile Zip(string folder, string version, PrismFlavour flavour, string? extraEntry)
        {
            string name = $"PrismLauncher-Windows-{(flavour == PrismFlavour.Msvc ? "MSVC" : "MinGW-w64")}-Portable-{version}.zip";
            string path = Path.Combine(folder, name);
            using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Add(string entry, byte[] content)
                {
                    using Stream stream = zip.CreateEntry(entry).Open();
                    stream.Write(content);
                }
                Add("prismlauncher.exe", FakeExe(version, flavour));
                foreach (string entry in new[] { "prismlauncher_filelink.exe", "prismlauncher_updater.exe", "Qt6Core.dll", "libunwind.dll", "qt.conf", "qtlogging.ini", "manifest.txt", "portable.txt",
                    "iconengines/svg.dll", "imageformats/webp.dll", "jars/NewLaunch.jar", "jars/JavaCheck.jar", "platforms/qwindows.dll", "styles/modern.dll", "tls/schannel.dll" })
                {
                    Add(entry, Encoding.UTF8.GetBytes($"{entry} {version} {flavour}"));
                }
                if (extraEntry is not null)
                {
                    Add(extraEntry, "no"u8.ToArray());
                }
            }
            return new PrismPinFile(name, new FileInfo(path).Length, PrismStage.HashOf(path));
        }
    }

    private sealed class FakePrismSystem(Rig rig, string zips) : IPrismUpdateSystem
    {
        public string Zips { get; } = zips;
        public bool IsWine { get; set; }
        public bool IsX64Windows { get; set; } = true;
        public bool Writable { get; set; } = true;
        public int Open { get; set; }
        public Version? Runtime { get; set; } = new(14, 44, 35211);
        public HashSet<PrismFlavour> Silent { get; } = [];
        public bool Waiting { get; set; }
        public bool WritesReady { get; set; } = true;
        public int Downloads { get; set; }
        public Action<string>? OnDownload { get; set; }
        public List<(string Plan, bool Outside)> HelperStarts { get; } = [];
        public List<string> Noted { get; } = [];

        public Version? FileVersion(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }
            string text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
            int at = text.IndexOf("VERSION=", StringComparison.Ordinal);
            return at < 0 ? null : Version.Parse(text[(at + 8)..text.IndexOf(';', at)]);
        }

        public int WriteProbes { get; private set; }

        public bool CanWrite(string directory)
        {
            WriteProbes++;
            return Writable;
        }

        public int OpenPrisms() => Open;
        public string? NameItself(string exePath) => Silent.Contains(PrismProgram.FlavourOf(exePath)!.Value) ? null : "PrismLauncher " + FileVersion(exePath)!.ToString(3);
        public Version? MicrosoftRuntime() => Runtime;
        public bool HelperIsWaiting(PrismUpdatePaths paths) => Waiting;

        public bool StartHelper(string planPath, string helperFolder, bool outsideLaunch, Action<string> log)
        {
            HelperStarts.Add((planPath, outsideLaunch));
            if (WritesReady)
            {
                File.WriteAllText(rig.Paths.Ready, "1");
            }
            return true;
        }

        public Task DownloadAsync(Uri source, string partialPath, string finalPath, long size, string sha256, CancellationToken cancellationToken)
        {
            Downloads++;
            File.Copy(Path.Combine(Zips, Path.GetFileName(source.LocalPath)), finalPath, overwrite: true);
            try
            {
                OnDownload?.Invoke(finalPath);
            }
            catch
            {
                File.Delete(finalPath);
                throw;
            }
            return Task.CompletedTask;
        }

        public void GiveBackMemory()
        {
        }

        public void NoteInstalledVersion(string prismDirectory, string version, Action<string> log) => Noted.Add(version);
    }

    /// <summary>Prism (pid 10) runs PowerShell (pid 11), which runs this updater (pid 12).</summary>
    private sealed class FakePc : IJvmSettingsSystem
    {
        private readonly HashSet<int> _alive = [10, 11, 12];
        private readonly Dictionary<string, string?> _environment;
        private readonly string _appData;

        public FakePc(Rig rig, string instanceDirectory)
        {
            Chain = new PrismLaunchChain(new(12, Start, @"C:\updater\CobbleMusicUpdater.exe"), new(11, Start, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), new(10, Start, rig.Exe));
            Children.Add(Chain.PowerShell!);
            CommandLine = $"\"{rig.Exe}\"";
            _environment = new() { ["INST_DIR"] = instanceDirectory, ["INST_ID"] = "Kewz" };
            _appData = Path.GetDirectoryName(rig.DataDirectory)!;
        }

        public DateTime Now { get; set; } = Start;
        public PrismLaunchChain? Chain { get; set; }
        public List<ProcessIdentity> Children { get; } = [];
        public string CommandLine { get; set; }
        public bool FailPreLaunchResult { get; set; } = true;
        public bool ClosesWhenAsked { get; set; } = true;
        public Action? OnPrismClosed { get; set; }
        public int FailPreLaunchCalls { get; private set; }
        public int CloseRequests { get; private set; }
        public int Terminated { get; private set; }
        public List<IReadOnlyList<string>> Relaunches { get; } = [];

        public void EndPreLaunch()
        {
            _alive.Remove(11);
            _alive.Remove(12);
            Children.RemoveAll(child => child.Pid is 11);
        }

        public DateTime UtcNow => Now;
        public DateTime LocalNow => Now;
        public Action? OnSleep { get; set; }

        public void Sleep(TimeSpan duration)
        {
            Now += duration;
            OnSleep?.Invoke();
        }

        public ulong TotalPhysicalMemoryBytes() => 32UL << 30;
        public string? GetEnvironmentVariable(string name) => _environment.GetValueOrDefault(name);
        public string AppDataDirectory => _appData;
        public string? OwnExecutablePath => Chain?.Self.ImagePath;
        public string LocalDataDirectoryFor(string instanceDirectory, string minecraftDirectory) => throw new NotSupportedException();
        public PrismLaunchChain? ResolveLaunchChain() => Chain;
        public bool IsAlive(ProcessIdentity process) => _alive.Contains(process.Pid);

        public bool WaitForExit(ProcessIdentity process, TimeSpan timeout)
        {
            if (!IsAlive(process))
            {
                return true;
            }
            Now += timeout;
            return false;
        }

        public IReadOnlyList<ProcessIdentity> GetChildren(ProcessIdentity parent) => [.. Children];
        public IReadOnlyList<ProcessIdentity> FindProcessesByImage(string imagePath) => throw new NotSupportedException();
        public string? TryGetCommandLine(ProcessIdentity process) => CommandLine;
        public int? GetFileMajorVersion(string path) => throw new NotSupportedException();

        public bool FailPreLaunch(PrismLaunchChain chain, uint exitCode, Action<string> log)
        {
            FailPreLaunchCalls++;
            return FailPreLaunchResult;
        }

        public bool TryTerminate(ProcessIdentity process, uint exitCode)
        {
            Terminated++;
            Close(process);
            return true;
        }

        public int PostCloseToVisibleTopLevelWindows(ProcessIdentity process)
        {
            CloseRequests++;
            if (ClosesWhenAsked)
            {
                Close(process);
            }
            return 1;
        }

        public ProcessIdentity? StartHelper(string planPath) => throw new NotSupportedException();

        public PrismRelaunchMethod Relaunch(string exePath, IReadOnlyList<string> arguments, string workingDirectory, string? dataDirEnvironment, Action<string> log)
        {
            Relaunches.Add(arguments);
            return PrismRelaunchMethod.Explorer;
        }

        private void Close(ProcessIdentity process)
        {
            if (_alive.Remove(process.Pid))
            {
                OnPrismClosed?.Invoke();
            }
        }
    }

    private sealed class RecordingProgress : IProgress<UpdateProgress>
    {
        public List<string> Messages { get; } = [];
        public void Report(UpdateProgress value) => Messages.Add(value.Message);
    }

    private static byte[] FakeExe(string version, PrismFlavour? flavour, bool x64 = true)
    {
        byte[] head = new byte[512];
        head[0] = (byte)'M';
        head[1] = (byte)'Z';
        head[0x3c] = 0x80;
        head[0x80] = (byte)'P';
        head[0x81] = (byte)'E';
        BitConverter.GetBytes((ushort)(x64 ? 0x8664 : 0x14c)).CopyTo(head, 0x84);
        head[0x80 + 26] = 14;
        head[0x80 + 27] = (byte)(flavour == PrismFlavour.Msvc ? 44 : 0);
        string libraries = flavour switch { PrismFlavour.Msvc => "MSVCP140.dll VCRUNTIME140.dll", PrismFlavour.MinGw => "libc++.dll", _ => "KERNEL32.dll" };
        return [.. head, .. Encoding.ASCII.GetBytes($"VERSION={version};{libraries}")];
    }

    private static string Tree(string directory, Func<string, bool> takes) => string.Join("\n", Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .Select(file => (Name: Path.GetRelativePath(directory, file), Path: file)).Where(file => takes(file.Name))
        .Select(file => $"{file.Name} {PrismStage.HashOf(file.Path)}").Order(StringComparer.Ordinal));

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Equal<T>(T expected, T actual, string context)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Prism update: {context}: expected '{expected}', got '{actual}'.");
        }
    }

    private static void Throws<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException($"Prism update: expected {typeof(TException).Name}.");
    }
}

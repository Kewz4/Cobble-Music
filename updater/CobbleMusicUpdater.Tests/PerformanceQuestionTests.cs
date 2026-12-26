using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Windows.Forms;
using CobbleMusicUpdater;

// Updater 1.2.26 (Kewz, 2026-12-25): a weak PC is asked before low performance mode is switched on, once.
internal static partial class Program
{
    private static async Task TestPerformanceQuestionAsync(string root)
    {
        var release = new UpdateManifest { PerformanceProfiles = new PerformanceProfiles { Lite = new LitePerformanceProfile { Detection = RecommendedLines } } };
        int asked = 0;
        Func<CancellationToken, Task<PerformanceAnswer>> Answers(PerformanceAnswer answer) => _ => { asked++; return Task.FromResult(answer); };

        async Task<(PerformanceMode Mode, string File, string Logs)> StartAsync(string name, PerformanceEnvironment pc,
            Func<CancellationToken, Task<PerformanceAnswer>>? window, string? before = null, bool checkOnly = false)
        {
            UpdaterPaths paths = Paths(Path.Combine(root, name));
            Directory.CreateDirectory(paths.MinecraftDirectory);
            string file = PerformanceModeFile.PathFor(paths);
            if (before is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, before);
            }
            var logs = new List<string>();
            PerformanceQuestion.Window = window;
            asked = 0;
            try
            {
                PerformancePlan plan = await new UpdateEngine(paths, Configuration(), logs.Add, performanceEnvironment: pc)
                    .PreparePerformancePlanAsync(release, checkOnly, NoCancellation);
                return (plan.Mode, File.Exists(file) ? await File.ReadAllTextAsync(file) : "", string.Join('\n', logs));
            }
            finally
            {
                PerformanceQuestion.Window = null;
            }
        }

        // Answered both ways, and never asked again.
        var start = await StartAsync("low", JimPc(), Answers(PerformanceAnswer.Lite));
        Equal(PerformanceMode.Lite, start.Mode, "low performance mode was chosen");
        Equal(1, asked, "a weak PC is asked");
        Equal(true, start.File.Contains("\r\nmode=lite\r\n", StringComparison.Ordinal), "the answer is the mode line: " + start.File);
        Equal(true, start.File.Contains("# This computer: the player was asked and chose low performance mode. Picked: lite.", StringComparison.Ordinal), "the file says why: " + start.File);
        start = await StartAsync("low", JimPc(), Answers(PerformanceAnswer.Full));
        Equal(PerformanceMode.Lite, start.Mode, "the answer stays");
        Equal(0, asked, "nobody is asked twice");
        start = await StartAsync("full", JimPc(), Answers(PerformanceAnswer.Full));
        Equal(PerformanceMode.Full, start.Mode, "the full pack was chosen on a weak PC");
        Equal(true, start.File.Contains("\r\nmode=full\r\n", StringComparison.Ordinal), "the answer is the mode line: " + start.File);
        start = await StartAsync("full", JimPc(), Answers(PerformanceAnswer.Lite));
        Equal(PerformanceMode.Full, start.Mode, "the full pack stays");
        Equal(0, asked, "nobody is asked twice (full)");

        // Who plays in low performance mode by itself today: the file of an older updater, every other line stays.
        string old = PerformanceModeFile.Template("processor AMD Ryzen 7 2700, speed score 2170 (lite below 2500). Picked: lite.") + "# my own note\r\n";
        start = await StartAsync("today", JimPc(), Answers(PerformanceAnswer.Full), old);
        Equal(1, asked, "who has low performance mode by itself is asked once at the next start");
        Equal(old.Replace("\r\nmode=auto\r\n", "\r\nmode=full\r\n").Replace("# This computer: processor AMD Ryzen 7 2700, speed score 2170 (lite below 2500). Picked: lite.",
            "# This computer: the player was asked and chose the full pack. Picked: full."), start.File, "only the mode line and the status line change");

        // Not asked: a strong PC, a mode chosen by hand, a check only, and a start without a window.
        start = await StartAsync("strong", DonPc(), Answers(PerformanceAnswer.Lite));
        Equal(PerformanceMode.Full, start.Mode, "a strong PC gets the full pack");
        Equal(0, asked, "a strong PC is not asked");
        start = await StartAsync("by-hand", JimPc(), Answers(PerformanceAnswer.Full), "mode = Lite\n");
        Equal(PerformanceMode.Lite, start.Mode, "a mode set by hand stays");
        Equal(0, asked, "a mode set by hand is not asked about");
        start = await StartAsync("check-only", JimPc(), Answers(PerformanceAnswer.Full), checkOnly: true);
        Equal(PerformanceMode.Lite, start.Mode, "a check only reports");
        Equal(0, asked, "a check only asks nothing");
        start = await StartAsync("no-ui", JimPc(), null);
        Equal(PerformanceMode.Lite, start.Mode, "--no-ui: low performance mode as before");
        Equal(true, start.File.Contains("\r\nmode=auto\r\n", StringComparison.Ordinal), "--no-ui: nothing is decided for the player: " + start.File);

        // 1.2.28: a strong PC with little memory is asked too, once; without an answer it keeps the full pack.
        PerformanceEnvironment Small(double gib) => new() { ReadCpuName = DonPc().ReadCpuName, ReadGpus = DonPc().ReadGpus, ReadMemoryBytes = () => (ulong)(gib * 1024 * 1024 * 1024) };
        start = await StartAsync("16-gb-full", Small(15.4), Answers(PerformanceAnswer.Full));
        Equal(1, asked, "15.4 GB: asked");
        Equal(PerformanceMode.Full, start.Mode, "15.4 GB: no stays no");
        Equal(true, start.File.Contains("\r\nmode=full\r\n", StringComparison.Ordinal), "15.4 GB: the answer is the mode line: " + start.File);
        start = await StartAsync("16-gb-full", Small(15.4), Answers(PerformanceAnswer.Lite));
        Equal(0, asked, "15.4 GB: nobody is asked twice");
        Equal(PerformanceMode.Full, start.Mode, "15.4 GB: the full pack stays");
        start = await StartAsync("16-gb-low", Small(15.4), Answers(PerformanceAnswer.Lite));
        Equal(PerformanceMode.Lite, start.Mode, "15.4 GB: low performance mode was chosen");
        Equal(true, start.File.Contains("\r\nmode=lite\r\n", StringComparison.Ordinal), "15.4 GB: the answer is the mode line (low): " + start.File);
        start = await StartAsync("16-gb-closed", Small(15.4), Answers(PerformanceAnswer.None));
        Equal(1, asked, "15.4 GB: closed without an answer");
        Equal(PerformanceMode.Full, start.Mode, "15.4 GB: without an answer the full pack");
        Equal(true, start.File.Contains("\r\nmode=auto\r\n", StringComparison.Ordinal) && start.File.Contains("this PC has 15.4 GB of memory", StringComparison.Ordinal), "15.4 GB: nothing decided, the file says why: " + start.File);
        start = await StartAsync("16-gb-no-ui", Small(15.4), null);
        Equal(PerformanceMode.Full, start.Mode, "15.4 GB, --no-ui: the full pack as before");
        await StartAsync("16-gb-check", Small(15.4), Answers(PerformanceAnswer.Lite), checkOnly: true);
        Equal(0, asked, "15.4 GB: a check only asks nothing");
        await StartAsync("20-gb", Small(20), Answers(PerformanceAnswer.Lite));
        Equal(0, asked, "20 GB is enough");
        start = await StartAsync("memory-unread", new PerformanceEnvironment { ReadCpuName = DonPc().ReadCpuName, ReadGpus = DonPc().ReadGpus, ReadMemoryBytes = () => throw new IOException("made up") }, Answers(PerformanceAnswer.Lite));
        Equal(0, asked, "a memory that cannot be read asks nothing");
        Equal(PerformanceMode.Full, start.Mode, "and changes nothing");
        start = await StartAsync("weak-and-small", new PerformanceEnvironment { ReadCpuName = JimPc().ReadCpuName, ReadGpus = JimPc().ReadGpus, ReadMemoryBytes = () => 16UL << 30 }, Answers(PerformanceAnswer.Full));
        Equal(1, asked, "a weak PC with little memory is asked one question, not two");

        // No answer: closed, a window that cannot open, and nobody there. As before 1.2.26, and asked again next time.
        foreach ((string name, Func<CancellationToken, Task<PerformanceAnswer>> window) in new (string, Func<CancellationToken, Task<PerformanceAnswer>>)[]
        {
            ("closed", Answers(PerformanceAnswer.None)),
            ("broken", _ => { asked++; throw new InvalidOperationException("no screen"); })
        })
        {
            start = await StartAsync(name, JimPc(), window);
            Equal(PerformanceMode.Lite, start.Mode, name + ": low performance mode for this start");
            Equal(true, start.File.Contains("\r\nmode=auto\r\n", StringComparison.Ordinal), name + ": nothing written: " + start.File);
            await StartAsync(name, JimPc(), window);
            Equal(1, asked, name + ": asked again at the next start");
        }
        PerformanceQuestion.Window = async token => { await Task.Delay(Timeout.Infinite, token); return PerformanceAnswer.Full; };
        try
        {
            var logs = new List<string>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Equal(PerformanceAnswer.None, await PerformanceQuestion.AskAsync(logs.Add, NoCancellation, TimeSpan.FromMilliseconds(200)), "nobody there: the start goes on");
            Equal(true, clock.Elapsed < TimeSpan.FromSeconds(5), "and does not hang");
            Equal(true, logs.Any(line => line.Contains("no answer in time", StringComparison.Ordinal)), "and says so: " + string.Join(" | ", logs));
            using var stop = new CancellationTokenSource(100);
            await ThrowsCancelledAsync(() => PerformanceQuestion.AskAsync(_ => { }, stop.Token), "the X on the card stops the question with the run");
        }
        finally
        {
            PerformanceQuestion.Window = null;
        }
        Equal(5.0, PerformanceQuestion.LongestWait.TotalMinutes, "five minutes at most");

        // The mode line in files people have edited.
        string edited = Path.Combine(root, "edited.txt");
        foreach ((string was, string now) in new[]
        {
            ("mode=turbo\nx=1\n", "mode=lite\nx=1\n"),
            ("# mode=full\r\n mode : auto \r\nmode=full\r\n", "# mode=full\r\nmode=lite\r\nmode=full\r\n"),
            ("# only a note", "# only a note\nmode=lite\n"),
            ("", "mode=lite\n")
        })
        {
            await File.WriteAllTextAsync(edited, was);
            Equal(true, PerformanceModeFile.WriteMode(edited, "lite", "x", _ => { }), "written");
            Equal(now, await File.ReadAllTextAsync(edited), "mode line of " + was.Replace("\r", "\\r").Replace("\n", "\\n"));
            Equal("lite", PerformanceModeFile.Read(edited, _ => { }), "and read back");
        }

        // Spanish on a Spanish Windows (Mexico, Spain), English everywhere else.
        Equal(true, ReferenceEquals(PerformanceQuestionText.Spanish, PerformanceQuestionText.For(0x080A)) && ReferenceEquals(PerformanceQuestionText.Spanish, PerformanceQuestionText.For(0x0C0A)), "Spanish");
        Equal(true, ReferenceEquals(PerformanceQuestionText.English, PerformanceQuestionText.For(0x0409)) && ReferenceEquals(PerformanceQuestionText.English, PerformanceQuestionText.For(0x0407)), "English");
        TestPerformanceQuestionOnTheCard();
        Console.WriteLine("Low performance question checks passed: asked, answered both ways, not asked twice, not asked on strong PCs, by-hand modes, --check-only or --no-ui, "
            + "no answer changes nothing and is asked again, five minutes at most, and the real window answers through the card.");
    }

    private static async Task ThrowsCancelledAsync(Func<Task> action, string context)
    {
        try { await action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException(context + ": not cancelled");
    }

    // The real card and the real window, off the screen: the update thread asks, a click answers, the run goes on.
    private static void TestPerformanceQuestionOnTheCard()
    {
        foreach (PerformanceAnswer wanted in new[] { PerformanceAnswer.Lite, PerformanceAnswer.Full, PerformanceAnswer.None })
        {
            PerformanceAnswer got = (PerformanceAnswer)(-1);
            RunOnUiThread(() =>
            {
                using var card = new UpdateStatusForm(new CommandLine("x", "x", true, false, false), async (_, _) =>
                {
                    got = await PerformanceQuestion.AskAsync(_ => { }, NoCancellation, TimeSpan.FromSeconds(20));
                    return 0;
                }) { StartPosition = FormStartPosition.Manual, Location = new Point(-9000, -9000), ShowInTaskbar = false };
                var clicker = new System.Windows.Forms.Timer { Interval = 50 };
                clicker.Tick += (_, _) =>
                {
                    PerformanceQuestionForm? question = Application.OpenForms.OfType<PerformanceQuestionForm>().FirstOrDefault();
                    if (question is null || !question.Visible) return;
                    clicker.Stop();
                    if (wanted == PerformanceAnswer.Lite) question.LiteButton.PerformClick();
                    else if (wanted == PerformanceAnswer.Full) question.FullButton.PerformClick();
                    else question.Close();
                };
                clicker.Start();
                Application.Run(card);
                Equal(0, card.ExitCode, "the run ended well");
            });
            Equal(wanted, got, "the click reaches the update");
            Equal(true, PerformanceQuestion.Window is null, "no window after the card is gone");
        }
    }

    private static void RunOnUiThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("on the window's thread: " + failure.Message, failure);
    }

    // --question-pictures <folder>: the real window, English and Spanish, drawn off the screen at 100 % and 150 %.
    private static int DrawPerformanceQuestion(string folder)
    {
        Directory.CreateDirectory(folder);
        RunOnUiThread(() =>
        {
            foreach ((string name, PerformanceQuestionText text) in new[] { ("english", PerformanceQuestionText.English), ("spanish", PerformanceQuestionText.Spanish) })
            {
                using var form = new PerformanceQuestionForm(text) { Location = new Point(-9000, -9000), TopMost = false };
                form.Show();
                Application.DoEvents();
                using var picture = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(picture, new Rectangle(0, 0, form.Width, form.Height));
                picture.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
                Console.WriteLine($"{name}: {form.Width} x {form.Height} at {form.DeviceDpi} dpi");
                form.Close();
            }
        });
        return 0;
    }
}

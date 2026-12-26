using System.Runtime.InteropServices;

namespace CobbleMusicUpdater;

internal enum PerformanceAnswer
{
    None,
    Lite,
    Full
}

// Updater 1.2.26. Kewz, 2026-12-25: "add a button, that says in the intaller, we have detected that modpack will run better on low
// perfomance mode for you, would you like to enable it or try with full first?"
// Until 1.2.25 a weak PC was switched to low performance mode without a word. Now the player is asked once, before anything is
// downloaded, and the answer is written into performance-mode.txt (mode=lite or mode=full), so nobody is asked twice.
// Without a window (--no-ui), or without an answer (window closed, five minutes), everything is as before: low performance mode for this
// start, nothing written, and the question comes again at the next start. A start never waits longer than that for a person.
// 1.2.28: a fast PC with less than 20 GB of memory is asked too; without an answer it keeps the full pack.
internal static class PerformanceQuestion
{
    internal static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);
    private static Func<CancellationToken, Task<PerformanceAnswer>>? s_window;

    // The updater's card sets this while it is open; null = nobody is there who could answer.
    internal static Func<CancellationToken, Task<PerformanceAnswer>>? Window
    {
        get => Volatile.Read(ref s_window);
        set => Volatile.Write(ref s_window, value);
    }

    // otherwise: what this start gets without an answer (for the log).
    internal static async Task<PerformanceAnswer> AskAsync(Action<string> log, CancellationToken token, TimeSpan? longest = null, string otherwise = "low performance mode")
    {
        Func<CancellationToken, Task<PerformanceAnswer>>? window = Window;
        if (window is null) return PerformanceAnswer.None;
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            log("Performance check: the player is asked whether low performance mode should be on.");
            Task<PerformanceAnswer> asked = window(closing.Token);
            Task first = await Task.WhenAny(asked, Task.Delay(longest ?? LongestWait, closing.Token));
            token.ThrowIfCancellationRequested();
            if (first != asked)
            {
                log($"Performance check: no answer in time; {otherwise} for this start, asked again next time.");
                return PerformanceAnswer.None;
            }
            PerformanceAnswer answer = await asked;
            log(answer switch
            {
                PerformanceAnswer.Lite => "Performance check: the player turned low performance mode on.",
                PerformanceAnswer.Full => "Performance check: the player tries the full pack first.",
                _ => $"Performance check: the question was closed without an answer; {otherwise} for this start, asked again next time."
            });
            return answer;
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            // The question is a courtesy; a window that cannot open never stops a start.
            log($"Performance check: the question could not be shown ({exception.GetType().Name}: {exception.Message}); {otherwise} for this start.");
            return PerformanceAnswer.None;
        }
        finally
        {
            closing.Cancel(); // takes the window away when the time is over or the run was stopped
        }
    }
}

internal sealed record PerformanceQuestionText(string Title, string Question, string Lite, string Full, string Later, string Close)
{
    internal static readonly PerformanceQuestionText English = new(
        "One question first",
        "We detected that the modpack will run better in low performance mode on this PC. Would you like to turn it on, or try the full pack first?",
        "Turn on low performance mode",
        "Try the full pack first",
        "You can change this later in the game: Options, Video Settings.",
        "Close without an answer");

    internal static readonly PerformanceQuestionText Spanish = new(
        "Primero, una pregunta",
        "Detectamos que el modpack funcionará mejor en modo de bajo rendimiento en esta PC. ¿Quieres activarlo o probar primero el paquete completo?",
        "Activar el modo de bajo rendimiento",
        "Probar primero el paquete completo",
        "Puedes cambiarlo después en el juego: Opciones, Gráficos.",
        "Cerrar sin responder");

    // The language Windows itself is shown in, not the keyboard's or the region's.
    internal static PerformanceQuestionText ForWindows() => For(GetUserDefaultUILanguage());

    internal static PerformanceQuestionText For(ushort language) => (language & 0x3FF) == 0x0A ? Spanish : English;

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();
}

namespace CobbleMusicUpdater;

/// <summary>The card's words about the Prism update, in English and, on a Spanish Windows, in Spanish (like the graphics question).</summary>
internal sealed record PrismUpdateText(
    (string Line, string Detail) ComingLater,
    (string Line, string Detail) RestartingNow,
    (string Line, string Detail) Updating,
    (string Line, string Detail) Done,
    (string Line, string Detail) DoneReopening,
    (string Line, string Detail) NotUpdated,
    (string Line, string Detail) NotUpdatedReopening,
    (string Line, string Detail) Halfway,
    (string Line, string Detail) PressPlayAgain)
{
    private const int ReadableMilliseconds = 3500;

    internal static readonly PrismUpdateText English = new(
        ComingLater: ("An update for Prism Launcher is coming", "It goes in by itself after you close the game and Prism"),
        RestartingNow: ("Prism closes once for its update", "It opens again by itself and starts Kewz's Cobblemon"),
        Updating: ("Updating Prism Launcher", "A few seconds. Your instances and your login stay as they are"),
        Done: ("Prism Launcher is up to date", "Open it as always. Your instances and your login are all there"),
        DoneReopening: ("Prism Launcher is up to date", "It opens again and starts Kewz's Cobblemon"),
        NotUpdated: ("Prism Launcher was not updated", "Your old version is back and works as before"),
        NotUpdatedReopening: ("Prism Launcher was not updated", "Your old version opens again and starts Kewz's Cobblemon"),
        Halfway: ("Prism Launcher's update stopped halfway", "If Prism does not open, tell Kewz. Nothing of yours is lost"),
        PressPlayAgain: ("Press Play again to start Kewz's Cobblemon", "Prism Launcher was not updated this time"));

    internal static readonly PrismUpdateText Spanish = new(
        ComingLater: ("Viene una actualización de Prism Launcher", "Se pone sola cuando cierres el juego y Prism"),
        RestartingNow: ("Prism se cierra una vez para actualizarse", "Se vuelve a abrir solo e inicia Kewz's Cobblemon"),
        Updating: ("Actualizando Prism Launcher", "Unos segundos. Tus instancias y tu cuenta se quedan como están"),
        Done: ("Prism Launcher está al día", "Ábrelo como siempre. Tus instancias y tu cuenta siguen ahí"),
        DoneReopening: ("Prism Launcher está al día", "Se vuelve a abrir e inicia Kewz's Cobblemon"),
        NotUpdated: ("Prism Launcher no se actualizó", "Tu versión anterior está de vuelta y funciona como antes"),
        NotUpdatedReopening: ("Prism Launcher no se actualizó", "Tu versión anterior se vuelve a abrir e inicia Kewz's Cobblemon"),
        Halfway: ("La actualización de Prism se quedó a medias", "Si Prism no abre, avísale a Kewz. No se perdió nada tuyo"),
        PressPlayAgain: ("Vuelve a iniciar Kewz's Cobblemon", "Prism Launcher no se actualizó esta vez"));

    internal static PrismUpdateText ForWindows() =>
        ReferenceEquals(PerformanceQuestionText.ForWindows(), PerformanceQuestionText.Spanish) ? Spanish : English;

    internal static UpdateProgress Say((string Line, string Detail) text) =>
        new(UpdatePhase.PrismUpdate, text.Line) { Detail = text.Detail, DwellMilliseconds = ReadableMilliseconds };
}

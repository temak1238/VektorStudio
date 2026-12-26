namespace VektorStudio.App;

/// <param name="Allowed">Android lässt die App Benachrichtigungen zeigen.</param>
/// <param name="Unrestricted">Kein Energiesparen für diese App; sonst kann der Hersteller sie im Hintergrund beenden.</param>
/// <param name="Problem">Letzter Fehler, wörtlich vom System; null = keiner.</param>
public sealed record NotifierStatus(bool Allowed, bool Unrestricted, string? Problem);

/// <summary>Meldungen des Systems zu einer Umwandlung. Auf Android hält das die App im Hintergrund am Leben.</summary>
public interface IJobNotifier
{
    /// <summary>Eine Umwandlung läuft; kommt bei jeder Änderung des Textes.</summary>
    void Running(string name, string text, DateTime startedUtc);
    /// <summary>Es läuft nichts mehr, worauf im Hintergrund zu warten wäre.</summary>
    void Stopped();
    /// <param name="resultId">Ergebnis im Verlauf, das beim Antippen aufgeht; null = fehlgeschlagen.</param>
    void Finished(string name, string text, string? resultId);
    NotifierStatus Check();
    /// <summary>Sofort eine Meldung zeigen; fragt vorher nach der Erlaubnis, wenn sie fehlt.</summary>
    void Test();
    /// <summary>Einstellungen des Systems für diese App öffnen.</summary>
    void OpenSettings();
}

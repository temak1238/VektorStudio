namespace VektorStudio.App;

/// <summary>Meldungen des Systems zu einer Umwandlung. Auf Android hält das die App im Hintergrund am Leben.</summary>
public interface IJobNotifier
{
    /// <summary>Eine Umwandlung läuft; kommt bei jeder Änderung des Textes.</summary>
    void Running(string name, string text, DateTime startedUtc);
    /// <summary>Es läuft nichts mehr, worauf im Hintergrund zu warten wäre.</summary>
    void Stopped();
    /// <param name="resultId">Ergebnis im Verlauf, das beim Antippen aufgeht; null = fehlgeschlagen.</param>
    void Finished(string name, string text, string? resultId);
}

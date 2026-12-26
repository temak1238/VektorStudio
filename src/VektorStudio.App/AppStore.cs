using System.Text.Json;
using System.Text.Json.Serialization;
using VektorStudio.Core;

namespace VektorStudio.App;

/// <param name="Id">Name der Dateien im Verlauf.</param>
public sealed record ResultEntry(string Id, string Name, DateTime Created);

/// <summary>Auftrag, der beim Beenden noch lief.</summary>
public sealed record PendingJob(string Server, ServerJob Job, string Name, DateTime Started);

public sealed class Settings
{
    public string Server { get; set; } = "";
    /// <summary>true = dunkel, false = hell, null = wie das Gerät.</summary>
    public bool? Dark { get; set; }
    /// <summary>Größe der Bedienung in Prozent.</summary>
    public int Scale { get; set; } = 100;
    public string? SkippedUpdate { get; set; }
    public int Motif { get; set; }
    public int Length { get; set; } = 2;
    public int PlotWidth { get; set; } = 100;
    public int PlotColors { get; set; } = 6;
    public int PlotDetail { get; set; } = 1;
    public bool PlotBackground { get; set; } = true;
    public bool PlotUnderlap { get; set; } = true;
    public int LineInk { get; set; } = 50;
    /// <summary>In Zehntelmillimetern.</summary>
    public int LineThicken { get; set; }
    public bool LineStrengthen { get; set; }
    /// <summary>Mindestbreite in Zehntelmillimetern.</summary>
    public int LineMin { get; set; } = 12;
    public int LineSmooth { get; set; } = 3;
    public bool LineEvenLight { get; set; } = true;
    public PendingJob? Pending { get; set; }
}

[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(ResultEntry))]
internal sealed partial class StoreJson : JsonSerializerContext;

/// <summary>Einstellungen und Verlauf im Datenordner der App. Je Ergebnis eine .svg, das Ausgangsbild als .png und Angaben als .json.</summary>
public sealed class AppStore
{
    private readonly string _folder;
    private string SettingsPath => Path.Combine(_folder, "einstellungen.json");
    private string Results => Path.Combine(_folder, "verlauf");
    private string PendingPng => Path.Combine(_folder, "auftrag.png");
    public Settings Settings { get; }

    private static AppStore? _app;
    public static AppStore ForApp() =>
        _app ??= new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "VektorStudio"));

    public AppStore(string folder)
    {
        _folder = folder;
        Settings = Read(SettingsPath, StoreJson.Default.Settings) ?? new();
    }

    private static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return JsonSerializer.Deserialize(File.ReadAllBytes(path), type); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Misslingt das Schreiben, gelten die Einstellungen nur bis zum Beenden.</summary>
    public void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            Replace(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(Settings, StoreJson.Default.Settings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void SetPending(PendingJob? job, byte[]? png)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            if (png != null) Replace(PendingPng, png);
            else if (job == null) File.Delete(PendingPng);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Settings.Pending = job;
        SaveSettings();
    }

    public byte[]? PendingImage() { try { return File.ReadAllBytes(PendingPng); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }

    /// <summary>Verlauf, neueste zuerst.</summary>
    public List<ResultEntry> List()
    {
        if (!Directory.Exists(Results)) return [];
        return Directory.EnumerateFiles(Results, "*.json").Select(f => Read(f, StoreJson.Default.ResultEntry))
            .OfType<ResultEntry>().Where(r => Path.GetFileName(r.Id) == r.Id && File.Exists(SvgPath(r))).OrderByDescending(r => r.Created).ToList();
    }

    public ResultEntry Add(string name, string svg, byte[] png)
    {
        Directory.CreateDirectory(Results);
        var now = DateTime.Now;
        var entry = new ResultEntry($"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}", name, now);
        File.WriteAllBytes(Path.Combine(Results, entry.Id + ".png"), png);
        File.WriteAllText(SvgPath(entry), svg);
        // Zuletzt: Ohne diese Datei zählt ein halb geschriebenes Ergebnis nicht
        Replace(Path.Combine(Results, entry.Id + ".json"), JsonSerializer.SerializeToUtf8Bytes(entry, StoreJson.Default.ResultEntry));
        return entry;
    }

    public string Svg(ResultEntry r) => File.ReadAllText(SvgPath(r));
    public Stream Source(ResultEntry r) => File.OpenRead(Path.Combine(Results, r.Id + ".png"));

    public void Delete(ResultEntry r)
    {
        foreach (string e in new[] { ".json", ".svg", ".png" }) File.Delete(Path.Combine(Results, r.Id + e));
    }

    private string SvgPath(ResultEntry r) => Path.Combine(Results, r.Id + ".svg");

    // Erst daneben schreiben, dann tauschen: Ein Abbruch lässt den alten Stand heil
    private static void Replace(string path, byte[] data)
    {
        File.WriteAllBytes(path + ".neu", data);
        File.Move(path + ".neu", path, overwrite: true);
    }
}

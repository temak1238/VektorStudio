using System.Diagnostics;
using VektorStudio.App;
using VektorStudio.Core;
using Xunit.Abstractions;

namespace VektorStudio.Tests;

/// <summary>Gegen einen echten Server, nur mit VEKTORSTUDIO_LAB=http://server:7801. VEKTORSTUDIO_LAB_BILD = Bild,
/// VEKTORSTUDIO_LAB_TEMP = Temperatur, VEKTORSTUDIO_LAB_TOKENS = Höchstlänge, VEKTORSTUDIO_BILDER = Ordner für die Ergebnisse.</summary>
public class LabTests(ITestOutputHelper log)
{
    private static string? Env(string name) => Environment.GetEnvironmentVariable("VEKTORSTUDIO_" + name) is { Length: > 0 } v ? v : null;

    private sealed class Watch(Stopwatch time, Action<string> log) : IProgress<JobProgress>
    {
        public int Previews;
        private JobPhase? _last;
        public void Report(JobProgress p)
        {
            if (p.Preview != null && Interlocked.Increment(ref Previews) == 1) log($"{time.Elapsed.TotalSeconds:0.0} s: erste Vorschau");
            if (_last != p.Phase) log($"{time.Elapsed.TotalSeconds:0.0} s: {_last = p.Phase}");
        }
    }

    [Fact]
    public async Task Umwandeln()
    {
        if (Env("LAB") is not { } server) return;
        using var client = new ComfyClient(server);
        var state = await client.CheckAsync();
        log.WriteLine(state.ToString());
        Assert.True(state.Ready);
        string name = Env("LAB_BILD") is { } file ? Path.GetFileNameWithoutExtension(file) : "test";
        var image = SourceImage.Load(new MemoryStream(Env("LAB_BILD") is { } path ? File.ReadAllBytes(path) : ViewTests.TestImage()), name);
        double temp = double.Parse(Env("LAB_TEMP") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var time = Stopwatch.StartNew();
        var watch = new Watch(time, log.WriteLine);
        string svg = await client.ConvertAsync(image.Png, new(temp, int.Parse(Env("LAB_TOKENS") ?? "30000"), 1), null, watch, default);
        log.WriteLine($"{time.Elapsed.TotalSeconds:0.0} s: fertig, {watch.Previews} Vorschauen, {svg.Length} Zeichen, {SvgText.Describe(svg)}");
        Assert.True(watch.Previews > 0);
        var drawn = SvgImage.Load(svg);
        Assert.NotNull(drawn);
        if (Env("BILDER") is { } dir) { File.WriteAllText(Path.Combine(dir, name + ".svg"), svg); File.WriteAllBytes(Path.Combine(dir, name + "-svg.png"), drawn.ToPng(900)); }
    }

    [Fact]
    public async Task Abbrechen()
    {
        if (Env("LAB") is not { } server || Env("LAB_BILD") is not { } path) return;
        using var client = new ComfyClient(server);
        var log2 = new Watch(Stopwatch.StartNew(), log.WriteLine);
        ServerJob? job = null;
        using var stop = new CancellationTokenSource();
        var run = client.ConvertAsync(SourceImage.Load(File.OpenRead(path), "x").Png, new(0, 30000), j => job = j, log2, stop.Token);
        for (int i = 0; i < 600 && log2.Previews == 0 && !run.IsCompleted; i++) await Task.Delay(100);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        var time = Stopwatch.StartNew();
        await client.CancelAsync(job!);
        var e = await Assert.ThrowsAsync<JobFailedException>(() => client.ResumeAsync(job!, null, default));
        log.WriteLine($"{time.Elapsed.TotalSeconds:0.0} s bis zum Abbruch: {e.Message}");
        Assert.Contains("abgebrochen", e.Message);
    }
}

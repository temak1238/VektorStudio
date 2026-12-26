using VektorStudio.Core;

namespace VektorStudio.Tests;

public class CoreTests
{
    private static ComfyClient Client(FakeComfy f, double offline = 5) => new(f.Url) { PollInterval = TimeSpan.FromMilliseconds(20), OfflineLimit = TimeSpan.FromSeconds(offline) };

    private sealed class Log : IProgress<JobProgress>
    {
        public readonly List<JobProgress> Items = [];
        public void Report(JobProgress v) { lock (Items) Items.Add(v); }
        public async Task WaitAsync(Func<JobProgress, bool> match)
        {
            for (int i = 0; i < 500; i++) { lock (Items) if (Items.Any(match)) return; await Task.Delay(10); }
            Assert.Fail("Fortschritt kam nicht.");
        }
    }

    [Theory]
    [InlineData("192.168.1.5:7801/", "http://192.168.1.5:7801")]
    [InlineData(" https://swarm.example.com ", "https://swarm.example.com")]
    [InlineData("ftp://x", null)]
    [InlineData("", null)]
    public void Adresse(string text, string? expected) => Assert.Equal(expected, ComfyClient.Normalize(text));

    [Fact]
    public async Task Prüft_Node_und_Modell()
    {
        using var f = new FakeComfy();
        using var c = Client(f);
        Assert.Equal(new ServerState("0.49.0", true, "unlimited_svg.safetensors"), await c.CheckAsync());
        f.Models = ["t5.safetensors"];
        Assert.False((await c.CheckAsync()).Ready);
        f.HasNode = false;
        Assert.False((await c.CheckAsync()).HasNode);
    }

    [Fact]
    public async Task Wandelt_um_mit_Warteschlange_und_Vorschau()
    {
        using var f = new FakeComfy();
        using var c = Client(f);
        var log = new Log();
        ServerJob? job = null;
        var run = c.ConvertAsync([1, 2, 3], new(0.3, 16000, 42), j => job = j, log, default);
        await log.WaitAsync(p => p is { Phase: JobPhase.Queued, Ahead: 2 });
        f.Job = FakeComfy.State.Running;
        await log.WaitAsync(p => p is { Phase: JobPhase.Running });
        await f.SendPreviewAsync("<svg>teil</svg>");
        await log.WaitAsync(p => p.Preview == "<svg>teil</svg>");
        f.Job = FakeComfy.State.Done;
        string svg = await run;
        Assert.Equal("p1", job!.PromptId);
        Assert.True(f.SocketFirst);
        Assert.Equal(job.ClientId, f.Prompt!["client_id"]!.ToString());
        Assert.Contains("name=type", f.Upload!.Replace("\"", ""));
        var node = f.Prompt["prompt"]!["3"]!["inputs"]!;
        Assert.Equal((16000, 0.3, 42L), (node["max_length"]!.GetValue<int>(), node["temperature"]!.GetValue<double>(), node["seed"]!.GetValue<long>()));
        Assert.Equal("bild.png [temp]", f.Prompt["prompt"]!["1"]!["inputs"]!["image"]!.ToString());
        Assert.DoesNotContain("geheim", svg);
        Assert.Contains("<circle", svg);
    }

    [Fact]
    public async Task Übersteht_eine_Unterbrechung_und_gibt_danach_auf()
    {
        using var f = new FakeComfy { Job = FakeComfy.State.Running };
        using (var c = Client(f))
        {
            var log = new Log();
            var run = c.ResumeAsync(new("p1", "abc"), log, default);
            await log.WaitAsync(p => p.Phase == JobPhase.Running);
            f.Down = true;
            await log.WaitAsync(p => p.Phase == JobPhase.Offline);
            f.Down = false; f.Job = FakeComfy.State.Done;
            Assert.Contains("<circle", await run);
        }
        f.Job = FakeComfy.State.Running;
        using var c2 = Client(f, 0.2);
        await c2.CheckAsync();
        f.Down = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => c2.ResumeAsync(new("p1", "abc"), null, default));
    }

    [Fact]
    public async Task Fehler_und_verlorene_Aufträge()
    {
        using var f = new FakeComfy { Job = FakeComfy.State.Error };
        using var c = Client(f);
        Assert.Contains("keine brauchbare SVG", (await Assert.ThrowsAsync<JobFailedException>(() => c.ResumeAsync(new("p1", "a"), null, default))).Message);
        f.Job = FakeComfy.State.Gone;
        Assert.Contains("neu gestartet", (await Assert.ThrowsAsync<JobFailedException>(() => c.ResumeAsync(new("p1", "a"), null, default))).Message);
        Assert.Contains("Grafikspeicher", ComfyClient.Translate("Allocation on device", "torch.OutOfMemoryError"));
    }

    [Theory]
    [InlineData(FakeComfy.State.Running, true)]
    [InlineData(FakeComfy.State.Pending, false)]
    public async Task Abbrechen_trifft_nur_den_eigenen_Auftrag(FakeComfy.State state, bool interrupt)
    {
        using var f = new FakeComfy { Job = state };
        using var c = Client(f);
        await c.CancelAsync(new("p1", "a"));
        Assert.Contains("queue {\"delete\":[\"p1\"]}", f.Posts);
        Assert.Equal(interrupt, f.Posts.Contains("interrupt {\"prompt_id\":\"p1\"}"));
    }

    [Fact]
    public void Bereinigt_aktive_Inhalte_und_lässt_Verläufe_stehen()
    {
        string svg = SvgText.Clean("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 10 20" onload="x()">
            <script>x()</script><metadata>m</metadata><image href="http://example.com/a.png"/><style>@import url(http://example.com/a.css);</style>
            <defs><linearGradient id="g"/></defs><rect fill="url(#g)" stroke="url('http://example.com/#b')"/><use xlink:href="#g"/><a href="javascript:x()"><path d="M0 0"/></a><text>Ä</text></svg>
            """);
        foreach (string bad in new[] { "script", "onload", "metadata", "example.com", "javascript", "<image" }) Assert.DoesNotContain(bad, svg);
        Assert.Contains("fill=\"url(#g)\"", svg);
        Assert.Contains("href=\"#g\"", svg);
        Assert.Equal(new SvgInfo(10, 20, 3, 1), SvgText.Describe(svg));
    }

    [Theory]
    [InlineData("<svg><g></svg>")]
    [InlineData("<html/>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY a \"b\">]><svg>&a;</svg>")]
    public void Lehnt_Unbrauchbares_ab(string text) => Assert.Throws<InvalidDataException>(() => SvgText.Clean(text));
}

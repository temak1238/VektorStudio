using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;
using VektorStudio.App;
using VektorStudio.Core;
using VektorStudio.Core.Plot;
using Xunit.Abstractions;

namespace VektorStudio.Tests;

public class PlotTests(ITestOutputHelper log)
{
    private const string Head = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 200 100\" width=\"200\" height=\"100\">";

    /// <summary>Fläche in mm² (Kurven abgetastet, Löcher negativ).</summary>
    internal static double Area(string path)
    {
        double sum = 0;
        foreach (var sub in path.Split('M', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.EndsWith("Z", sub);   // geschlossen
            var n = sub.Split([' ', 'C', 'Z'], StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var pts = new List<Pt>(); var cur = new Pt(n[0], n[1]);
            for (int i = 2; i + 5 < n.Length; i += 6)
            {
                var b = new Bezier(cur, new(n[i], n[i + 1]), new(n[i + 2], n[i + 3]), new(n[i + 4], n[i + 5]));
                for (int k = 0; k < 20; k++) pts.Add(Tracer.At(b, k / 20.0));
                cur = b.P3;
            }
            sum += Tracer.Area(pts);
        }
        return sum;
    }

    private static PlotLayer Layer(PlotResult r, string color) => Assert.Single(r.Layers, l => l.Color == color);

    [Fact]
    public void Maße_beziehen_sich_auf_das_Motiv_ohne_Hintergrund()
    {
        // Kreis Ø 40 und Quadrat 40, zusammen 100 breit auf weißem Grund
        var r = PlotRender.Build(Head + "<rect width=\"200\" height=\"100\" fill=\"#fff\"/><circle cx=\"60\" cy=\"50\" r=\"20\" fill=\"#c80000\"/><rect x=\"100\" y=\"30\" width=\"40\" height=\"40\" fill=\"#0000c8\"/></svg>", new(200));
        Assert.Equal(2, r.Layers.Count);
        Assert.Equal((200.0, 80.0), (r.WidthMm, Math.Round(r.HeightMm)));
        Assert.InRange(Area(Layer(r, "#c80000").Path), 5026 * .99, 5026 * 1.01);
        Assert.InRange(Area(Layer(r, "#0000c8").Path), 6400 * .99, 6400 * 1.01);
        var svg = XDocument.Parse(r.ToSvg("A & <B>")).Root!;
        Assert.Equal("200mm", svg.Attribute("width")!.Value);
        Assert.StartsWith("0 0 200 ", svg.Attribute("viewBox")!.Value);
        Assert.Equal(2, svg.Elements().Count(e => e.Name.LocalName == "path"));
        Assert.Single(XDocument.Parse(r.ToSvg("x", i => i == 0)).Root!.Elements(), e => e.Name.LocalName == "path");
    }

    [Fact]
    public void Hintergrund_kann_als_Lage_bleiben()
    {
        string svg = Head + "<rect width=\"200\" height=\"100\" fill=\"#fff\"/><circle cx=\"60\" cy=\"50\" r=\"20\" fill=\"#c80000\"/></svg>";
        var r = PlotRender.Build(svg, new(200, DropBackground: false, Underlap: false));
        Assert.Equal(["#ffffff", "#c80000"], r.Layers.Select(l => l.Color));
        Assert.Equal((1, 1), (r.Layers[0].Pieces, r.Layers[0].Holes));
        Assert.InRange(Area(r.Layers[0].Path) + Area(r.Layers[1].Path), 20000 * .995, 20000 * 1.005);
    }

    [Fact]
    public void Linien_und_Text_werden_geschlossene_Flächen()
    {
        var r = PlotRender.Build(Head + "<path d=\"M10 20H190\" fill=\"none\" stroke=\"#008000\" stroke-width=\"6\"/><text x=\"10\" y=\"90\" font-size=\"50\" font-weight=\"bold\" fill=\"#111111\">OB</text></svg>", new(180));
        Assert.InRange(Area(Layer(r, "#008000").Path), 1080 * .97, 1080 * 1.03);
        var text = Layer(r, "#111111");
        Assert.Equal((2, 3), (text.Pieces, text.Holes));
    }

    [Fact]
    public void Unterlegt_nur_was_berührt_oder_umschlossen_ist()
    {
        // Blau umschließt Gelb, Rot stößt an Blau, Grün liegt frei
        string svg = Head + "<rect x=\"0\" y=\"0\" width=\"100\" height=\"100\" fill=\"#0000c8\"/><rect x=\"30\" y=\"30\" width=\"40\" height=\"40\" fill=\"#ffd000\"/>"
            + "<rect x=\"100\" y=\"20\" width=\"20\" height=\"60\" fill=\"#c80000\"/><rect x=\"160\" y=\"0\" width=\"20\" height=\"40\" fill=\"#00a000\"/></svg>";
        var flat = PlotRender.Build(svg, new(180, Underlap: false));
        Assert.Equal(1, Layer(flat, "#0000c8").Holes);
        Assert.InRange(Area(Layer(flat, "#0000c8").Path), 8400 * .99, 8400 * 1.01);
        var under = PlotRender.Build(svg, new(180));
        Assert.Equal((1, 0), (Layer(under, "#0000c8").Pieces, Layer(under, "#0000c8").Holes));
        Assert.InRange(Area(Layer(under, "#0000c8").Path), 10060 * .99, 10060 * 1.01);   // volle Fläche + 1 mm unter Rot
        Assert.InRange(Area(Layer(under, "#c80000").Path), 1200 * .98, 1200 * 1.02);
        Assert.InRange(Area(Layer(under, "#00a000").Path), 800 * .98, 800 * 1.02);
    }

    [Fact]
    public void Farbzahl_ist_eine_Obergrenze_und_kleine_Akzente_bleiben()
    {
        string shades = string.Concat(Enumerable.Range(0, 20).Select(i => $"<rect x=\"{i * 10}\" y=\"0\" width=\"10\" height=\"80\" fill=\"rgb(40,60,{100 + i * 5})\"/>"));
        var r = PlotRender.Build(Head + shades + "<rect x=\"90\" y=\"85\" width=\"10\" height=\"10\" fill=\"#ff2000\"/></svg>", new(200, 3, DropBackground: false));
        Assert.InRange(r.Layers.Count, 2, 3);
        Assert.Contains(r.Layers, l => l.Color == "#ff2000");
    }

    [Fact]
    public void Kleine_Teile_verschwinden_und_dünne_Stege_werden_gemeldet()
    {
        string svg = Head + "<circle cx=\"50\" cy=\"50\" r=\"30\" fill=\"#222222\"/><circle cx=\"150\" cy=\"50\" r=\"30\" fill=\"#222222\"/><rect x=\"70\" y=\"49.7\" width=\"60\" height=\".6\" fill=\"#222222\"/><circle cx=\"100\" cy=\"10\" r=\".5\" fill=\"#222222\"/></svg>";
        var l = Assert.Single(PlotRender.Build(svg, new(160)).Layers);
        Assert.Equal(1, l.Pieces);
        Assert.Equal(1, PlotRender.Build(svg.Replace("r=\".5\"", "r=\".7\""), new(160)).Dropped);
        Assert.Contains(l.ThinSpots, p => Math.Abs(p.X - 80) < 15);
        Assert.Empty(Assert.Single(PlotRender.Build(Head + "<circle cx=\"50\" cy=\"50\" r=\"30\"/></svg>", new(60)).Layers).ThinSpots);
    }

    [Fact]
    public void Leeres_Bild_ergibt_keine_Lagen() => Assert.Empty(PlotRender.Build(Head + "<rect width=\"200\" height=\"100\" fill=\"#fff\"/></svg>", new()).Layers);

    [Fact]
    public void Kreis_am_Bildrand_bleibt_rund_und_braucht_wenige_Kurven()
    {
        var path = Assert.Single(PlotRender.Build(Head + "<circle cx=\"60\" cy=\"50\" r=\"40\"/></svg>", new(80)).Layers).Path;
        Assert.InRange(path.Count(c => c == 'C'), 4, 40);
        var n = path.Split([' ', 'M', 'C', 'Z'], StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        for (int i = 2; i + 5 < n.Length; i += 6)
        {
            var b = new Bezier(new(n[i - 2], n[i - 1]), new(n[i], n[i + 1]), new(n[i + 2], n[i + 3]), new(n[i + 4], n[i + 5]));
            for (int k = 0; k <= 10; k++) { var p = Tracer.At(b, k / 10.0); Assert.InRange(Math.Sqrt((p.X - 40) * (p.X - 40) + (p.Y - 40) * (p.Y - 40)), 39.85, 40.15); }
        }
    }

    /// <summary>VEKTORSTUDIO_PLOT = Ordner mit SVGs: Plotterfassungen daneben schreiben, zum Ansehen.</summary>
    [Fact]
    public void Eigene_Dateien()
    {
        if (Environment.GetEnvironmentVariable("VEKTORSTUDIO_PLOT") is not { Length: > 0 } dir) return;
        foreach (string f in Directory.GetFiles(dir, "*.svg").Where(f => !f.EndsWith("-plot.svg")))
        {
            var t = Stopwatch.StartNew();
            var r = PlotRender.Build(SvgText.Clean(File.ReadAllText(f)), new(150));
            log.WriteLine($"{Path.GetFileName(f)}: {t.Elapsed.TotalSeconds:0.0} s, {r.WidthMm:0}×{r.HeightMm:0} mm, " + string.Join("; ", r.Layers.Select(l => $"{l.Color} {l.Pieces}T {l.Holes}L {l.ThinSpots.Count}dünn {l.Path.Length / 1024}KB")));
            string o = f[..^4] + "-plot";
            File.WriteAllText(o + ".svg", r.ToSvg("Test"));
            File.WriteAllBytes(o + ".png", SvgImage.Load(r.ToSvg("Test"))!.ToPng(900));
        }
    }
}

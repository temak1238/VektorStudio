using System.Diagnostics;
using SkiaSharp;
using VektorStudio.App;
using VektorStudio.Core.Plot;
using Xunit.Abstractions;

namespace VektorStudio.Tests;

/// <summary>Direktes Nachzeichnen, geprüft an einer Zeichnung, deren genaue Form bekannt ist.</summary>
public class LineTests(ITestOutputHelper log)
{
    // 200 × 200 Einheiten, Motiv von 10 bis 190
    private static void Draw(SKCanvas c, SKColor ink)
    {
        using var line = new SKPaint { Color = ink, Style = SKPaintStyle.Stroke, StrokeWidth = 4, IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var fill = new SKPaint { Color = ink, IsAntialias = true };
        c.DrawCircle(100, 100, 88, line);
        using var leaf = new SKPath();
        leaf.MoveTo(100, 175); leaf.CubicTo(40, 140, 40, 70, 100, 30); leaf.CubicTo(160, 70, 160, 140, 100, 175); leaf.Close();
        c.DrawPath(leaf, line);
        c.DrawLine(100, 175, 100, 60, line);
        for (int i = 0; i < 4; i++) { c.DrawLine(100, 80 + i * 22, 72, 68 + i * 22, line); c.DrawLine(100, 80 + i * 22, 128, 68 + i * 22, line); }
        c.DrawRect(24, 92, 14, 14, fill);
        using var star = new SKPath();
        for (int i = 0; i < 10; i++) { double a = Math.PI * i / 5 - Math.PI / 2, r = i % 2 == 0 ? 10 : 4.5; var p = new SKPoint((float)(168 + r * Math.Cos(a)), (float)(99 + r * Math.Sin(a))); if (i == 0) star.MoveTo(p); else star.LineTo(p); }
        star.Close();
        c.DrawPath(star, fill);
    }

    private static SKImage Clean(int size, SKColor? ink = null, SKColor? paper = null)
    {
        using var s = SKSurface.Create(new SKImageInfo(size, size));
        s.Canvas.Clear(paper ?? SKColors.White);
        s.Canvas.Scale(size / 200f);
        Draw(s.Canvas, ink ?? SKColors.Black);
        return s.Snapshot();
    }

    /// <summary>Wie mit dem Handy vom Papier fotografiert: Papierton, Schlagschatten, unscharf, verrauscht, JPEG.</summary>
    private static SKImage Photo(int size)
    {
        using var bmp = SKBitmap.FromImage(Clean(size, new SKColor(52, 50, 58), new SKColor(236, 230, 214)));
        using var soft = new SKBitmap(size, size);
        using (var c = new SKCanvas(soft)) using (var p = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(1.2f, 1.2f) }) c.DrawBitmap(bmp, 0, 0, p);
        var rnd = new Random(5);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double light = (1 - .45 * x / size) * (1 - .15 * y / size) * (x + y > size * 1.35 ? .72 + .28 * Math.Clamp(1 - (x + y - size * 1.35) / 60, 0, 1) : 1), n = (rnd.NextDouble() - .5) * 26;
                var v = soft.GetPixel(x, y);
                byte F(byte b) => (byte)Math.Clamp(b * light + n, 0, 255);
                soft.SetPixel(x, y, new SKColor(F(v.Red), F(v.Green), F(v.Blue)));
            }
        using var data = soft.Encode(SKEncodedImageFormat.Jpeg, 80);
        return SKImage.FromEncodedData(data);
    }

    /// <summary>Anteil der schwarzen Fläche, der zwischen Schnittdatei und Vorlage nicht übereinstimmt, und die größte Abweichung in Einheiten.</summary>
    private (double Wrong, double Worst) Compare(PlotResult r, string name)
    {
        const int size = 1600;
        using var want = SKBitmap.FromImage(Clean(size));
        using var s = SKSurface.Create(new SKImageInfo(size, size));
        s.Canvas.Clear(SKColors.White);
        // Zurück an die Stelle im Ausgangsbild
        s.Canvas.Translate((float)(r.Area.X * size), (float)(r.Area.Y * size));
        s.Canvas.Scale((float)(r.Area.Width * size / r.WidthMm), (float)(r.Area.Height * size / r.HeightMm));
        using (var p = SKPath.ParseSvgPathData(r.Layers[0].Path)) using (var paint = new SKPaint { IsAntialias = true }) { p.FillType = SKPathFillType.EvenOdd; s.Canvas.DrawPath(p, paint); }
        using var image = s.Snapshot();
        using var got = SKBitmap.FromImage(image);
        var a = want.Pixels.Select(p => p.Red < 128).ToArray(); var b = got.Pixels.Select(p => p.Red < 128).ToArray();
        float worst = 0;
        foreach (var (from, to) in new[] { (a, b), (b, a) })
        {
            var d = MaskOps.DistanceToFalse(Array.ConvertAll(to, v => !v), size, size);
            for (int i = 0; i < d.Length; i++) if (from[i]) worst = Math.Max(worst, d[i]);
        }
        double wrong = a.Zip(b).Count(z => z.First != z.Second) / (double)a.Count(v => v), dev = Math.Sqrt(worst) * 200 / size;
        log.WriteLine($"{name}: {wrong:P2} falsch, größte Abweichung {dev:0.00}, {r.Layers[0].Pieces} Teile, {r.Layers[0].Holes} Löcher, {r.Layers[0].Path.Count(ch => ch == 'C')} Kurven, {r.WidthMm:0.0}×{r.HeightMm:0.0} mm");
        if (Environment.GetEnvironmentVariable("VEKTORSTUDIO_BILDER") is { Length: > 0 } dir) { using var png = image.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(Path.Combine(dir, name + ".png"), png.ToArray()); }
        return (wrong, dev);
    }

    [Theory]
    [InlineData(500, .02, .4)]
    [InlineData(2000, .015, .3)]
    public void Folgt_einer_sauberen_Zeichnung(int size, double wrong, double worst)
    {
        var r = PlotRender.Trace(Clean(size), new(180));
        var c = Compare(r, "linie-" + size);
        Assert.InRange(c.Wrong, 0, wrong); Assert.InRange(c.Worst, 0, worst);
        Assert.Equal((4, 2), (r.Layers[0].Pieces, r.Layers[0].Holes));   // Ring, Blatt, Quadrat, Stern
        Assert.InRange(r.Layers[0].Path.Count(ch => ch == 'C'), 30, 160);
        Assert.InRange(r.WidthMm, 179.9, 180.1);
    }

    [Fact]
    public void Macht_aus_einem_Handyfoto_eine_saubere_Datei()
    {
        var photo = Photo(1500);
        if (Environment.GetEnvironmentVariable("VEKTORSTUDIO_BILDER") is { Length: > 0 } dir) { using var png = photo.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(Path.Combine(dir, "foto-vorlage.png"), png.ToArray()); }
        var t = Stopwatch.StartNew();
        var r = PlotRender.Trace(photo, new(180));
        log.WriteLine($"{t.Elapsed.TotalSeconds:0.0} s");
        var c = Compare(r, "linie-foto");
        Assert.InRange(c.Wrong, 0, .05); Assert.InRange(c.Worst, 0, .8);
        Assert.Equal((4, 2), (r.Layers[0].Pieces, r.Layers[0].Holes));
        Assert.InRange(r.Layers[0].Path.Count(ch => ch == 'C'), 30, 250);
    }

    [Fact]
    public void Verstärkt_Linien_genau_und_hält_die_Breite()
    {
        using var s = SKSurface.Create(new SKImageInfo(1000, 500));
        s.Canvas.Clear(SKColors.White);
        using var p = new SKPaint { StrokeWidth = 5 };
        s.Canvas.DrawLine(100, 100, 900, 100, p); s.Canvas.DrawLine(100, 400, 900, 400, p);
        using var image = s.Snapshot();
        var thin = PlotRender.Trace(image, new(80)); var thick = PlotRender.Trace(image, new(80, ThickenMm: 1));
        Assert.NotEmpty(thin.Layers[0].ThinSpots); Assert.Empty(thick.Layers[0].ThinSpots);
        Assert.InRange(PlotTests.Area(thin.Layers[0].Path), 80 * .5 * 2 * .96, 80 * .5 * 2 * 1.04);
        Assert.InRange(PlotTests.Area(thick.Layers[0].Path), 80 * 1.5 * 2 * .96, 80 * 1.5 * 2 * 1.04);
        Assert.InRange(thick.WidthMm, 79.8, 80.2);
    }

    [Fact]
    public void Helle_Zeichnung_leeres_Blatt_und_Flecken()
    {
        var light = PlotRender.Trace(Clean(800, SKColors.White, new SKColor(20, 20, 30)), new(180, Invert: true));
        Assert.InRange(Compare(light, "linie-hell").Wrong, 0, .02);
        using var s = SKSurface.Create(new SKImageInfo(600, 400));
        s.Canvas.Clear(new SKColor(230, 228, 220));
        using (var empty = s.Snapshot()) Assert.Empty(PlotRender.Trace(empty, new()).Layers);
        // Ein Fleck in der Ecke verfälscht die Breite nicht
        s.Canvas.DrawRect(200, 100, 200, 200, new SKPaint());
        s.Canvas.DrawCircle(20, 20, 2, new SKPaint());
        using var spot = s.Snapshot();
        var r = PlotRender.Trace(spot, new(100));
        Assert.Equal((100.0, 100.0), (Math.Round(r.WidthMm), Math.Round(r.HeightMm)));
        Assert.InRange(PlotTests.Area(r.Layers[0].Path), 9950, 10050);
    }
}

using ShimSkiaSharp;
using Svg.Skia;
using VektorStudio.Core.Plot;
using SK = SkiaSharp;

namespace VektorStudio.App;

/// <summary>SVG für den Plotter zeichnen: ohne Kantenglättung, damit an den Rändern keine Mischfarben als eigene Lagen entstehen.</summary>
public static class PlotRender
{
    /// <param name="svg">Schon bereinigt.</param>
    public static PlotResult Build(string svg, PlotOptions options, CancellationToken ct = default)
    {
        bool phone = OperatingSystem.IsAndroid();
        var (pixels, w, h) = Draw(svg, phone ? 1600 : 2400);
        ct.ThrowIfCancellationRequested();
        return PlotBuilder.Build(pixels, w, h, options, phone ? 2 : Math.Max(2, Environment.ProcessorCount / 2), ct);
    }

    /// <summary>Schwarz-Weiß-Zeichnung direkt nachzeichnen.</summary>
    public static PlotResult Trace(SK.SKImage image, LineOptions options, CancellationToken ct = default)
    {
        // Kleine Bilder weich vergrößern: Die Graustufen am Linienrand werden dabei zu runden Kanten statt Treppen
        float s = (OperatingSystem.IsAndroid() ? 1800 : 2600) / (float)Math.Max(image.Width, image.Height);
        var info = new SK.SKImageInfo(Math.Max(1, (int)MathF.Round(image.Width * s)), Math.Max(1, (int)MathF.Round(image.Height * s)), SK.SKColorType.Rgba8888, SK.SKAlphaType.Premul);
        using var surface = SK.SKSurface.Create(info);
        surface.Canvas.Clear(SK.SKColors.Transparent);
        surface.Canvas.DrawImage(image, new SK.SKRect(0, 0, info.Width, info.Height), s >= 1 ? new SK.SKSamplingOptions(SK.SKCubicResampler.Mitchell) : new SK.SKSamplingOptions(SK.SKFilterMode.Linear, SK.SKMipmapMode.Linear));
        ct.ThrowIfCancellationRequested();
        return LineBuilder.Build(Read(surface, info), info.Width, info.Height, options, s, ct);
    }

    internal static (byte[] Rgba, int Width, int Height) Draw(string svg, int longSide)
    {
        var doc = new SKSvg();
        if (doc.FromSvg(svg) == null || doc.Model is not { } model || model.CullRect.Width <= 0 || model.CullRect.Height <= 0) throw new InvalidDataException("Die SVG lässt sich nicht zeichnen.");
        Harden(model);
        using var picture = doc.SkiaModel.ToSKPicture(model) ?? throw new InvalidDataException("Die SVG lässt sich nicht zeichnen.");
        var area = model.CullRect;
        float s = longSide / Math.Max(area.Width, area.Height);
        var info = new SK.SKImageInfo(Math.Max(1, (int)MathF.Round(area.Width * s)), Math.Max(1, (int)MathF.Round(area.Height * s)), SK.SKColorType.Rgba8888, SK.SKAlphaType.Premul);
        using var surface = SK.SKSurface.Create(info);
        surface.Canvas.Clear(SK.SKColors.Transparent);
        surface.Canvas.Scale(s);
        surface.Canvas.Translate(-area.Left, -area.Top);
        surface.Canvas.DrawPicture(picture);
        return (Read(surface, info), info.Width, info.Height);
    }

    private static byte[] Read(SK.SKSurface surface, SK.SKImageInfo info)
    {
        using var image = surface.Snapshot();
        var target = info.WithAlphaType(SK.SKAlphaType.Unpremul);
        var bytes = new byte[target.BytesSize];
        unsafe
        {
            fixed (byte* p = bytes)
                if (!image.ReadPixels(target, (nint)p, target.RowBytes, 0, 0)) throw new InvalidDataException("Das Bild lässt sich nicht lesen.");
        }
        return bytes;
    }

    private static void Harden(SKPicture picture)
    {
        foreach (var c in picture.Commands ?? [])
        {
            var paint = c switch
            {
                DrawPathCanvasCommand x => x.Paint,
                DrawTextCanvasCommand x => x.Paint,
                DrawTextBlobCanvasCommand x => x.Paint,
                DrawTextOnPathCanvasCommand x => x.Paint,
                DrawPositionedTextRunCanvasCommand x => x.Paint,
                _ => null,
            };
            if (paint != null) paint.IsAntialias = false;
            if (c is DrawPictureCanvasCommand { Picture: { } inner }) Harden(inner);
        }
    }
}

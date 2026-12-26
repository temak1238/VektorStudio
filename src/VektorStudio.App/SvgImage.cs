using SkiaSharp;
using Svg.Skia;
using VektorStudio.Core;

namespace VektorStudio.App;

/// <summary>Gezeichnete SVG in ihrer eigenen Größe.</summary>
public sealed record SvgImage(SKPicture Picture, SKRect Area)
{
    /// <summary>null = lässt sich nicht zeichnen.</summary>
    /// <param name="svg">Schon bereinigt (<see cref="SvgText.Clean"/>).</param>
    public static SvgImage? Load(string svg)
    {
        try
        {
            // Bewusst ohne Dispose: Das Bild gehört danach der Ansicht, die auf einem anderen Thread zeichnet
            var picture = new SKSvg().FromSvg(svg);
            return picture == null || picture.CullRect.Width <= 0 || picture.CullRect.Height <= 0 ? null : new(picture, picture.CullRect);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    public byte[] ToPng(int longSide)
    {
        float s = longSide / Math.Max(Area.Width, Area.Height);
        using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)MathF.Round(Area.Width * s)), Math.Max(1, (int)MathF.Round(Area.Height * s)), SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(s);
        surface.Canvas.Translate(-Area.Left, -Area.Top);
        surface.Canvas.DrawPicture(Picture);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

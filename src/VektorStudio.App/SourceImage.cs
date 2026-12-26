using SkiaSharp;

namespace VektorStudio.App;

/// <summary>Geöffnetes Bild: aufrecht nach EXIF, lange Seite höchstens 2048 Punkte (mehr wertet das Modell nicht aus),
/// ohne Aufnahmedaten wie den Ort.</summary>
public sealed record SourceImage(string Name, byte[] Png, SKImage Image)
{
    public const int MaxSide = 2048;

    public static SourceImage Load(Stream stream, string name)
    {
        using var data = SKData.Create(stream);
        using var codec = (data == null ? null : SKCodec.Create(data)) ?? throw new InvalidDataException("Das Bild lässt sich nicht lesen.");
        var srgb = SKColorSpace.CreateSrgb();
        float scale = Math.Min(1f, MaxSide / (float)Math.Max(codec.Info.Width, codec.Info.Height));
        // Beim Entpacken verkleinern, soweit das Format es kann (JPEG); spart auf dem Handy Speicher
        var dim = codec.GetScaledDimensions(scale);
        using var raw = new SKBitmap(new SKImageInfo(dim.Width, dim.Height, SKColorType.Rgba8888, SKAlphaType.Premul, srgb));
        if (codec.GetPixels(raw.Info, raw.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) throw new InvalidDataException("Das Bild lässt sich nicht lesen.");

        scale = Math.Min(1f, MaxSide / (float)Math.Max(dim.Width, dim.Height));
        int w = Math.Max(1, (int)(dim.Width * scale)), h = Math.Max(1, (int)(dim.Height * scale));
        var o = codec.EncodedOrigin;
        bool swap = o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        using var upright = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, SKColorType.Rgba8888, SKAlphaType.Premul, srgb));
        using (var canvas = new SKCanvas(upright))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.SetMatrix(Orientation(o, w, h));
            using var img = SKImage.FromBitmap(raw);
            canvas.DrawImage(img, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        var image = SKImage.FromBitmap(upright);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return new(string.IsNullOrWhiteSpace(name) ? "Bild" : name, png.ToArray(), image);
    }

    // w, h = Größe vor dem Drehen
    private static SKMatrix Orientation(SKEncodedOrigin o, int w, int h) => o switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity,
    };
}

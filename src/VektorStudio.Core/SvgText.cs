using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VektorStudio.Core;

/// <param name="Shapes">Zahl der sichtbaren Elemente (Pfade, Formen, Texte).</param>
public sealed record SvgInfo(double Width, double Height, int Shapes, int Texts);

/// <summary>SVG vom Server bereinigen und auswerten.</summary>
public static class SvgText
{
    private static readonly HashSet<string> ShapeNames = ["path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text"];
    // Aktive Inhalte und Bilder braucht ein umgewandeltes Bild nicht; der Text stammt aus einem Sprachmodell
    private static readonly HashSet<string> Forbidden = ["metadata", "script", "foreignobject", "iframe", "image", "audio", "video", "handler", "listener"];

    /// <summary>Entfernt Metadaten („Save SVG“ legt dort den ganzen Workflow ab), Skripte und Verweise nach außen.</summary>
    public static string Clean(string svg)
    {
        var doc = Parse(svg);
        doc.DescendantNodes().OfType<XComment>().Remove();
        doc.Descendants().Where(e => Forbidden.Contains(e.Name.LocalName.ToLowerInvariant())).Remove();
        foreach (var e in doc.Descendants())
        {
            e.Attributes().Where(a => !a.IsNamespaceDeclaration && (a.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase)
                || (a.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase) && !a.Value.TrimStart().StartsWith('#')) || HasExternalUrl(a.Value))).Remove();
            if (e.Name.LocalName == "style" && (HasExternalUrl(e.Value) || e.Value.Contains("@import", StringComparison.OrdinalIgnoreCase))) e.Value = "";
        }
        return doc.Root!.ToString(SaveOptions.DisableFormatting).Trim();
    }

    public static SvgInfo Describe(string svg)
    {
        var root = Parse(svg).Root!;
        var names = root.Descendants().Select(e => e.Name.LocalName).ToList();
        var (w, h) = Size(root);
        return new(w, h, names.Count(ShapeNames.Contains), names.Count(n => n == "text"));
    }

    private static XDocument Parse(string svg)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(svg.Trim()), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            return doc.Root?.Name.LocalName == "svg" ? doc : throw new InvalidDataException("Der Server hat keine SVG geliefert.");
        }
        catch (XmlException e) { throw new InvalidDataException("Der Server hat eine fehlerhafte SVG geliefert.", e); }
    }

    private static bool HasExternalUrl(string value)
    {
        for (int i = 0; (i = value.IndexOf("url(", i, StringComparison.OrdinalIgnoreCase)) >= 0; i += 4)
            if (!value.AsSpan(i + 4).TrimStart(" '\"").StartsWith("#")) return true;
        return false;
    }

    private static (double, double) Size(XElement root)
    {
        double w = Number(root.Attribute("width")?.Value), h = Number(root.Attribute("height")?.Value);
        if (w > 0 && h > 0) return (w, h);
        var box = (root.Attribute("viewBox")?.Value ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
        return box.Length == 4 ? (box[2], box[3]) : (0, 0);
    }

    private static double Number(string? text)
    {
        text = (text ?? "").Trim();
        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text[..^2];
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
    }
}

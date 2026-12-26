using System.Globalization;
using System.Security;
using System.Text;

namespace VektorStudio.Core.Plot;

public readonly record struct Pt(double X, double Y);

/// <param name="WidthMm">Breite des Motivs, ohne weggelassenen Hintergrund.</param>
/// <param name="MaxColors">Höchstzahl der Lagen; ähnliche Farben werden zusammengelegt.</param>
/// <param name="DropBackground">Die Farbe am Bildrand nicht schneiden.</param>
/// <param name="Underlap">Hintere Lagen laufen ein Stück unter angrenzende vordere, damit beim Kleben keine Lücken bleiben.</param>
/// <param name="MinPartMm2">Kleinere Teile gehen in ihrer Umgebung auf.</param>
public sealed record PlotOptions(double WidthMm = 100, int MaxColors = 6, bool DropBackground = true, bool Underlap = true, double MinPartMm2 = 2);

/// <summary>Alle Teile einer Farbe als ein geschlossener Pfad in mm.</summary>
/// <param name="ThinSpots">Stellen, die schmaler sind als <see cref="PlotBuilder.MinBridgeMm"/>.</param>
public sealed record PlotLayer(string Color, string Path, int Pieces, int Holes, IReadOnlyList<Pt> ThinSpots);

/// <summary>Ausschnitt des Ausgangsbildes, Anteile von 0 bis 1.</summary>
public readonly record struct PlotArea(double X, double Y, double Width, double Height);

/// <param name="Layers">Von hinten nach vorne.</param>
/// <param name="Dropped">Teile und Löcher, die für die Mindestgröße zu klein waren.</param>
public sealed record PlotResult(double WidthMm, double HeightMm, IReadOnlyList<PlotLayer> Layers, int Dropped = 0, PlotArea Area = default)
{
    /// <param name="use">Welche Lagen; null = alle.</param>
    /// <param name="marks">Dünne Stellen rot einkreisen, nur für die Vorschau.</param>
    public string ToSvg(string title, Func<int, bool>? use = null, bool marks = false)
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        // Größe in mm und viewBox gleich groß: So übernimmt Design Space die echten Maße
        sb.Append(c, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{WidthMm:0.###}mm\" height=\"{HeightMm:0.###}mm\" viewBox=\"0 0 {WidthMm:0.###} {HeightMm:0.###}\">\n");
        sb.Append($"  <title>{SecurityElement.Escape(title)}</title>\n");
        for (int i = 0; i < Layers.Count; i++)
            if (use?.Invoke(i) != false) sb.Append($"  <path id=\"Lage-{i + 1}\" fill=\"{Layers[i].Color}\" fill-rule=\"evenodd\" d=\"{Layers[i].Path}\"/>\n");
        if (marks)
            for (int i = 0; i < Layers.Count; i++)
                if (use?.Invoke(i) != false)
                    foreach (var p in Layers[i].ThinSpots) sb.Append(c, $"  <circle cx=\"{p.X:0.##}\" cy=\"{p.Y:0.##}\" r=\"{Math.Max(1.5, WidthMm / 60):0.##}\" fill=\"none\" stroke=\"#ff2020\" stroke-width=\"{Math.Max(.3, WidthMm / 300):0.##}\"/>\n");
        return sb.Append("</svg>\n").ToString();
    }
}

/// <summary>Gezeichnetes Bild → Schnittpfade für den Plotter: eine Lage je Farbe, Linien und Text als Flächen.</summary>
public static class PlotBuilder
{
    /// <summary>Schmalere Stege reißen beim Entgittern leicht.</summary>
    public const double MinBridgeMm = 1;
    private const double UnderlapMm = 1, SmoothMm = .05;

    /// <param name="rgba">Je Punkt R, G, B, Deckkraft (nicht vormultipliziert), ohne Kantenglättung gezeichnet.</param>
    /// <param name="parallel">Lagen gleichzeitig; jede braucht mehrere Bildkopien Speicher.</param>
    public static PlotResult Build(byte[] rgba, int w, int h, PlotOptions o, int parallel = 4, CancellationToken ct = default)
    {
        var (labels, colors) = Quantize(rgba, w, h, Math.Clamp(o.MaxColors, 1, 24), o.DropBackground);
        ct.ThrowIfCancellationRequested();
        int fullW = w, fullH = h;
        (labels, w, h, int left, int top) = Crop(labels, w, h);
        if (w == 0) return new(0, 0, []);
        double ppm = w / o.WidthMm;
        double min = o.MinPartMm2 * ppm * ppm;
        // Krümel unter einem Zehntel sind Reste von Verläufen, die niemand vermisst
        int dropped = MaskOps.Components(labels, w, h, out _).Count(r => r.Area < min && r.Area >= Math.Max(4, min / 10));
        MaskOps.MergeSmall(labels, w, h, min);
        ct.ThrowIfCancellationRequested();

        // Große Flächen nach hinten
        var area = new int[colors.Count + 1];
        foreach (int l in labels) area[l]++;
        var order = Enumerable.Range(1, colors.Count).Where(l => area[l] > 0).OrderByDescending(l => area[l]).ToList();
        var rank = new int[colors.Count + 1];   // 0 = nichts
        for (int i = 0; i < order.Count; i++) rank[order[i]] = i + 1;
        var ranks = Array.ConvertAll(labels, l => rank[l]);

        var names = Names(order.Select(l => colors[l - 1]));
        var layers = new PlotLayer[order.Count];
        Parallel.For(0, order.Count, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, i =>
            layers[i] = Trace(names[i], o.Underlap ? Extend(ranks, w, h, i + 1, UnderlapMm * ppm) : Array.ConvertAll(ranks, r => r == i + 1), w, h, ppm, o.MinPartMm2));
        return new(o.WidthMm, h / ppm, layers.Where(l => l.Path != "").ToList(), dropped, new((double)left / fullW, (double)top / fullH, (double)w / fullW, (double)h / fullH));
    }

    /// <summary>Design Space trennt nach Farbe: gleiche Farben minimal unterscheiden.</summary>
    private static List<string> Names(IEnumerable<(byte R, byte G, byte B)> colors)
    {
        var used = new HashSet<string>();
        return colors.Select(c =>
        {
            int b = c.B;
            while (!used.Add($"#{c.R:x2}{c.G:x2}{b:x2}")) b = (b + 1) % 256;
            return $"#{c.R:x2}{c.G:x2}{b:x2}";
        }).ToList();
    }

    /// <summary>Lage samt Streifen unter angrenzenden vorderen Lagen; ganz umschlossene Teile davon werden voll unterlegt.</summary>
    private static bool[] Extend(int[] ranks, int w, int h, int rank, double strip)
    {
        var mask = Array.ConvertAll(ranks, r => r == rank);
        var near = MaskOps.Dilate(mask, w, h, strip);
        // Zusammenhängende Bereiche, die ganz aus vorderen Lagen bestehen, sind umschlossen, wenn nichts anderes angrenzt
        var kind = Array.ConvertAll(ranks, r => r == rank ? 0 : r > rank ? 1 : 2);
        var regs = MaskOps.Components(kind, w, h, out var ids);
        var open = regs.Select(r => r.TouchesBorder).ToArray();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                if (x < w - 1) Meet(p, p + 1);
                if (y < h - 1) Meet(p, p + w);
            }
        void Meet(int a, int b)
        {
            if (kind[a] == 1 && kind[b] == 2) open[ids[a]] = true;
            else if (kind[a] == 2 && kind[b] == 1) open[ids[b]] = true;
        }
        for (int p = 0; p < mask.Length; p++) if (kind[p] == 1 && (near[p] || !open[ids[p]])) mask[p] = true;
        return mask;
    }

    private static PlotLayer Trace(string color, bool[] mask, int w, int h, double ppm, double minPart) =>
        Trace(color, mask, Array.ConvertAll(mask, m => m ? 1f : 0f), w, h, ppm, minPart, Math.Max(1.2, SmoothMm * ppm * .7), Math.Max(.6, SmoothMm * ppm));

    /// <param name="field">Wie bei <see cref="Tracer.Contours(float[], int, int, double)"/>, passend zur Maske.</param>
    /// <param name="sigma">Weichzeichnen der Kante in Punkten.</param>
    /// <param name="tolerance">Erlaubte Abweichung der Kurven in Punkten.</param>
    internal static PlotLayer Trace(string color, bool[] mask, float[] field, int w, int h, double ppm, double minPart, double sigma, double tolerance)
    {
        var sb = new StringBuilder();
        int pieces = 0, holes = 0;
        double min = Math.Max(4, minPart * ppm * ppm * .5);
        // Außenkonturen und Löcher laufen gegenläufig; das Vorzeichen der Fläche unterscheidet sie
        foreach (var c in Tracer.Contours(field, w, h, sigma).OrderByDescending(c => Math.Abs(Tracer.Area(c))))
        {
            double area = Tracer.Area(c);
            if (Math.Abs(area) < min) continue;
            var fit = Tracer.FitClosed(c, tolerance, sigma);
            if (fit.Count == 0) continue;
            if (area > 0) pieces++; else holes++;
            sb.Append('M').Append(End(fit[0].P0));
            foreach (var b in fit) sb.Append('C').Append(F(b.P1)).Append(' ').Append(F(b.P2)).Append(' ').Append(End(b.P3));
            sb.Append('Z');
        }
        return new(color, sb.ToString(), pieces, holes, ThinSpots(mask, w, h, ppm));

        // Nur Endpunkte auf die Fläche begrenzen: Kontrollpunkte liegen bei Rundungen am Rand zu Recht außerhalb
        string End(Pt p) => F(new(Math.Clamp(p.X, 0, w), Math.Clamp(p.Y, 0, h)));
        string F(Pt p) => string.Create(CultureInfo.InvariantCulture, $"{p.X / ppm:0.###} {p.Y / ppm:0.###}");
    }

    /// <summary>Stellen, an denen kein Kreis mit der Mindestbreite hineinpasst. Kleine Eckenreste zählen nicht.</summary>
    private static List<Pt> ThinSpots(bool[] m, int w, int h, double ppm)
    {
        double r = MinBridgeMm / 2 * ppm;
        if (r < 1) return [];
        // Rand auffüllen, damit Material am Bildrand nicht als breit gilt
        int pad = (int)r + 3, W = w + 2 * pad, H = h + 2 * pad;
        var big = new bool[W * H];
        for (int y = 0; y < h; y++) Array.Copy(m, y * w, big, (y + pad) * W + pad, w);
        var open = MaskOps.Dilate(MaskOps.Erode(big, W, H, r), W, H, r + .7);
        for (int i = 0; i < big.Length; i++) big[i] &= !open[i];
        return MaskOps.Components(big, W, H, out _).Where(c => c.Label == 1 && c.Area > 2 * r * r)
            .Select(c => new Pt((c.Cx - pad + .5) / ppm, (c.Cy - pad + .5) / ppm)).ToList();
    }

    internal static (int[], int, int, int, int) Crop(int[] labels, int w, int h)
    {
        int l = w, t = h, r = -1, b = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (labels[y * w + x] != 0) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = y; }
        if (r < 0) return ([], 0, 0, 0, 0);
        int cw = r - l + 1, ch = b - t + 1;
        var res = new int[cw * ch];
        for (int y = 0; y < ch; y++) Array.Copy(labels, (y + t) * w + l, res, y * cw, cw);
        return (res, cw, ch, l, t);
    }

    // ------------------------------------------------------------------ Farben

    /// <returns>Je Punkt die Nummer der Farbe ab 1; 0 = nichts schneiden.</returns>
    internal static (int[] Labels, List<(byte R, byte G, byte B)> Colors) Quantize(byte[] rgba, int w, int h, int max, bool dropBackground)
    {
        // Auf Weiß legen, was halb durchsichtig ist; fast Durchsichtiges fällt weg
        var pixels = new int[w * h];
        var count = new Dictionary<int, int>();
        for (int i = 0; i < pixels.Length; i++)
        {
            int a = rgba[i * 4 + 3];
            int c = -1;
            if (a >= 100)
            {
                int Mix(int v) => (v * a + 255 * (255 - a)) / 255;
                c = Mix(rgba[i * 4]) << 16 | Mix(rgba[i * 4 + 1]) << 8 | Mix(rgba[i * 4 + 2]);
                count[c] = count.GetValueOrDefault(c) + 1;
            }
            pixels[i] = c;
        }
        int background = dropBackground ? Background(pixels, w, h) : -1;

        // Verläufe haben tausende Farben: für die Gruppen reicht eine gröbere Stufung
        var bins = count.GroupBy(c => count.Count > 4096 ? c.Key & 0xF8F8F8 : c.Key).Select(g =>
        {
            double n = g.Sum(c => (double)c.Value);
            return (Lab: ToLab(g.MaxBy(c => c.Value).Key), Weight: n);
        }).ToArray();
        // Der Hintergrund ist keine Lage und zählt deshalb nicht mit
        var centers = Cluster(bins, background >= 0 ? max + 1 : max, background >= 0 ? ToLab(background) : null);

        var map = count.Keys.ToDictionary(c => c, c => Nearest(ToLab(c), centers));
        // Jede Gruppe bekommt ihre häufigste echte Farbe
        var main = new (int Color, int Count)[centers.Count];
        foreach (var (c, n) in count) if (n > main[map[c]].Count) main[map[c]] = (c, n);
        var number = new int[centers.Count];
        var colors = new List<(byte, byte, byte)>();
        for (int i = 0; i < centers.Count; i++)
        {
            if (main[i].Count == 0 || (background >= 0 && i == 0)) continue;
            colors.Add(((byte)(main[i].Color >> 16), (byte)(main[i].Color >> 8), (byte)main[i].Color));
            number[i] = colors.Count;
        }
        var labels = Array.ConvertAll(pixels, c => c < 0 ? 0 : number[map[c]]);
        // Ausgefranste Grenzen in Verläufen glätten
        if (count.Count > 4 * max) labels = MaskOps.Majority(labels, w, h, colors.Count + 1, 2);
        return (labels, colors);
    }

    /// <summary>Häufigste Farbe am Bildrand; -1 = der Rand ist durchsichtig oder zu bunt für einen Hintergrund.</summary>
    private static int Background(int[] p, int w, int h)
    {
        var edge = new List<int>();
        for (int x = 0; x < w; x++) { edge.Add(p[x]); edge.Add(p[(h - 1) * w + x]); }
        for (int y = 0; y < h; y++) { edge.Add(p[y * w]); edge.Add(p[y * w + w - 1]); }
        var top = edge.GroupBy(c => c).MaxBy(g => g.Count())!;
        if (top.Key < 0) return -1;
        // Verläufe am Rand: ähnliche Farben zählen mit
        var lab = ToLab(top.Key);
        return edge.Count(c => c >= 0 && Distance(ToLab(c), lab) < 15 * 15) > edge.Count / 2 ? top.Key : -1;
    }

    private const double SameColor = 8 * 8;

    /// <param name="first">Fester erster Mittelpunkt (Hintergrund).</param>
    private static List<(double L, double A, double B)> Cluster(((double L, double A, double B) Lab, double Weight)[] bins, int max, (double, double, double)? first)
    {
        if (bins.Length == 0) return [];
        var centers = new List<(double L, double A, double B)> { first ?? bins.MaxBy(b => b.Weight).Lab };
        var dist = bins.Select(b => Distance(b.Lab, centers[0])).ToArray();
        // Weit entfernte Farben zuerst, die Menge zählt gedämpft: Kleine kräftige Akzente bleiben erhalten
        while (centers.Count < max)
        {
            int best = -1; double score = 0;
            for (int i = 0; i < bins.Length; i++)
                if (dist[i] > SameColor && dist[i] * Math.Sqrt(bins[i].Weight) is var s && s > score) { score = s; best = i; }
            if (best < 0) break;
            centers.Add(bins[best].Lab);
            for (int i = 0; i < bins.Length; i++) dist[i] = Math.Min(dist[i], Distance(bins[i].Lab, centers[^1]));
        }
        for (int round = 0; round < 12; round++)
        {
            var sum = new (double L, double A, double B, double N)[centers.Count];
            foreach (var (lab, n) in bins)
            {
                ref var s = ref sum[Nearest(lab, centers)];
                s = (s.L + lab.L * n, s.A + lab.A * n, s.B + lab.B * n, s.N + n);
            }
            for (int i = first == null ? 0 : 1; i < centers.Count; i++)
                if (sum[i].N > 0) centers[i] = (sum[i].L / sum[i].N, sum[i].A / sum[i].N, sum[i].B / sum[i].N);
        }
        return centers;
    }

    private static int Nearest((double L, double A, double B) p, List<(double L, double A, double B)> centers)
    {
        int best = 0; double d = double.MaxValue;
        for (int i = 0; i < centers.Count; i++) if (Distance(p, centers[i]) is var n && n < d) { d = n; best = i; }
        return best;
    }

    private static double Distance((double L, double A, double B) a, (double L, double A, double B) b) =>
        (a.L - b.L) * (a.L - b.L) + (a.A - b.A) * (a.A - b.A) + (a.B - b.B) * (a.B - b.B);

    private static readonly double[] Linear = Enumerable.Range(0, 256).Select(i => { double c = i / 255.0; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }).ToArray();

    /// <summary>Farbraum, in dem Abstände der Wahrnehmung entsprechen.</summary>
    private static (double L, double A, double B) ToLab(int rgb)
    {
        double r = Linear[rgb >> 16 & 255], g = Linear[rgb >> 8 & 255], b = Linear[rgb & 255];
        static double F(double t) => t > .008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double x = F((.4124 * r + .3576 * g + .1805 * b) / .95047), y = F(.2126 * r + .7152 * g + .0722 * b), z = F((.0193 * r + .1192 * g + .9505 * b) / 1.08883);
        return (116 * y - 16, 500 * (x - y), 200 * (y - z));
    }
}

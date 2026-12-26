namespace VektorStudio.Core.Plot;

/// <param name="WidthMm">Breite des Motivs.</param>
/// <param name="Ink">0 bis 100: wie viel als schwarz zählt; 50 = selbst bestimmt.</param>
/// <param name="ThickenMm">So viel breiter werden alle Linien.</param>
/// <param name="MinLineMm">Nur schmalere Stellen auf diese Breite anheben; 0 = nicht.</param>
/// <param name="MinPartMm2">Kleinere Flecken und Löcher entfallen.</param>
/// <param name="EvenLight">Schatten und Papierton ausgleichen (Scan, Handyfoto).</param>
/// <param name="SmoothMm">Unruhe der Linien bis zu dieser Größe glätten.</param>
/// <param name="Invert">Helle Zeichnung auf dunklem Grund.</param>
public sealed record LineOptions(double WidthMm = 100, int Ink = 50, double ThickenMm = 0, double MinPartMm2 = 1, bool EvenLight = true, bool Invert = false, double SmoothMm = .09, double MinLineMm = 0);

/// <summary>Schwarz-Weiß-Zeichnung direkt nachzeichnen, ohne KI: Alles Schwarze wird ein geschlossener Pfad.</summary>
public static class LineBuilder
{
    /// <param name="scale">So stark wurde das Bild vergrößert: Zittern in der Größe eines ursprünglichen Bildpunkts ist nie gewollt.</param>
    /// <param name="rgba">Je Punkt R, G, B, Deckkraft (nicht vormultipliziert).</param>
    public static PlotResult Build(byte[] rgba, int w, int h, LineOptions o, double scale = 1, CancellationToken ct = default)
    {
        var gray = Gray(rgba, o.Invert);
        if (o.EvenLight) EvenLight(gray, w, h);
        var (ink, paper, limit) = Levels(gray);
        // Leeres Blatt: Es gibt keine zwei deutlich verschiedenen Töne
        if (paper - ink < 25) return new(0, 0, []);
        limit = o.Ink <= 50 ? ink + (limit - ink) * (o.Ink / 50f) : limit + (paper - limit) * ((o.Ink - 50) / 50f) * .97f;
        ct.ThrowIfCancellationRequested();

        // 0,5 liegt genau auf der Grenze, die Graustufen am Linienrand bleiben erhalten
        float range = paper - ink;
        var field = Array.ConvertAll(gray, g => Math.Clamp(.5f + (limit - g) / range, 0, 1));
        var labels = Array.ConvertAll(field, f => f >= .5f ? 1 : 0);
        int fullW = w, fullH = h;
        var (crop, cw, ch, left, top) = PlotBuilder.Crop(labels, w, h);
        if (cw == 0) return new(0, 0, []);
        // Das Verstärken macht auch das Motiv breiter, die gewünschte Breite gilt danach
        double ppm = cw / Math.Max(1, o.WidthMm - o.ThickenMm), min = o.MinPartMm2 * ppm * ppm;
        int dropped = MaskOps.Components(crop, cw, ch, out _).Count(r => r.Area < min && r.Area >= Math.Max(4, min / 10));

        // Flecken am ganzen Blatt entfernen, erst danach steht die Größe des Motivs fest
        MaskOps.MergeSmall(labels, w, h, min);
        (_, cw, ch, left, top) = PlotBuilder.Crop(labels, w, h);
        if (cw == 0) return new(0, 0, []);
        ppm = cw / Math.Max(1, o.WidthMm - o.ThickenMm);
        double grow = o.ThickenMm / 2 * ppm, least = o.MinLineMm / 2 * ppm;
        ct.ThrowIfCancellationRequested();

        int pad = (int)Math.Ceiling(grow + least) + 3;
        int W = cw + 2 * pad, H = ch + 2 * pad;
        var mask = new bool[W * H];
        var edge = new float[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int sx = x - pad + left, sy = y - pad + top;
                if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                int s = sy * w + sx, d = y * W + x;
                bool on = labels[s] == 1;
                mask[d] = on;
                // Wo ein Fleck entfernt oder ein Loch gefüllt wurde, gilt die neue Zuordnung
                edge[d] = on == field[s] >= .5f ? field[s] : on ? 1 : 0;
            }
        int gaps = grow > 0 || least > 0 ? Gaps(mask, W, H) : 0, closed = 0;
        if (grow > 0)
        {
            var distance = MaskOps.DistanceToFalse(Array.ConvertAll(mask, m => !m), W, H);
            edge = Array.ConvertAll(distance, d => Math.Clamp((float)(1 + grow - Math.Sqrt(d)), 0, 1));
            mask = Array.ConvertAll(edge, e => e >= .5f);
        }
        if (least > 0) ThinLines.Strengthen(mask, edge, W, H, least);
        if (grow > 0 || least > 0) closed = Math.Max(0, gaps - Gaps(mask, W, H));
        ct.ThrowIfCancellationRequested();

        // Zugabe wieder abschneiden, damit das Motiv genau am Rand der Datei beginnt und die Breite stimmt
        var (_, fw, fh, cutX, cutY) = PlotBuilder.Crop(Array.ConvertAll(mask, m => m ? 1 : 0), W, H);
        ppm = fw / o.WidthMm;
        T[] Trim<T>(T[] a) { var r = new T[fw * fh]; for (int y = 0; y < fh; y++) Array.Copy(a, (y + cutY) * W + cutX, r, y * fw, fw); return r; }
        var layer = PlotBuilder.Trace("#000000", Trim(mask), Trim(edge), fw, fh, ppm, o.MinPartMm2,
            Math.Clamp(Math.Max(o.SmoothMm * ppm * .7, .45 * scale), 1.2, 8), Math.Clamp(Math.Max(o.SmoothMm * ppm, .3 * scale), .6, 12));
        return new(fw / ppm, fh / ppm, layer.Path == "" ? [] : [layer], dropped,
            new((left - pad + cutX) / (double)fullW, (top - pad + cutY) / (double)fullH, fw / (double)fullW, fh / (double)fullH), closed);
    }

    /// <summary>Zahl der Zwischenräume samt Umgebung.</summary>
    private static int Gaps(bool[] mask, int w, int h) => MaskOps.Components(mask, w, h, out _).Count(r => r.Label == 0);

    private static float[] Gray(byte[] rgba, bool invert)
    {
        var g = new float[rgba.Length / 4];
        for (int i = 0; i < g.Length; i++)
        {
            float a = rgba[i * 4 + 3] / 255f;
            float v = .299f * rgba[i * 4] + .587f * rgba[i * 4 + 1] + .114f * rgba[i * 4 + 2];
            if (invert) v = 255 - v;
            // Durchsichtig ist Papier
            g[i] = v * a + 255 * (1 - a);
        }
        return g;
    }

    /// <summary>Teilt durch die Helligkeit des Papiers ringsum.</summary>
    private static void EvenLight(float[] g, int w, int h)
    {
        // Papier = helle Werte in der weiteren Umgebung, auf einem groben Raster bestimmt
        int cell = Math.Max(4, Math.Max(w, h) / 96), cw = (w + cell - 1) / cell, ch = (h + cell - 1) / cell;
        var bright = new float[cw * ch];
        Parallel.For(0, ch, cy =>
        {
            var v = new List<float>(cell * cell);
            for (int cx = 0; cx < cw; cx++)
            {
                v.Clear();
                for (int y = cy * cell; y < Math.Min(h, (cy + 1) * cell); y++) for (int x = cx * cell; x < Math.Min(w, (cx + 1) * cell); x++) v.Add(g[y * w + x]);
                v.Sort();
                bright[cy * cw + cx] = v[(int)((v.Count - 1) * .8)];   // nicht der hellste: einzelne Glanzpunkte zählen nicht
            }
        });
        var sorted = (float[])bright.Clone();
        Array.Sort(sorted);
        // Große schwarze Flächen dürfen nicht als dunkles Papier gelten
        float floor = sorted[(int)((sorted.Length - 1) * .95)] * .5f;
        const int reach = 5;
        var paper = new float[bright.Length];
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
            {
                float m = floor;
                for (int j = Math.Max(0, y - reach); j <= Math.Min(ch - 1, y + reach); j++)
                    for (int i = Math.Max(0, x - reach); i <= Math.Min(cw - 1, x + reach); i++)
                        // Mit dem Abstand sinkt das Gewicht, so folgt das Papier einem Schattenverlauf
                        m = Math.Max(m, bright[j * cw + i] * (1 - .02f * (Math.Abs(i - x) + Math.Abs(j - y))));
                paper[y * cw + x] = m;
            }
        paper = Tracer.Blur(paper, cw, ch, 1.5);
        Parallel.For(0, h, y =>
        {
            float fy = Math.Clamp((y + .5f) / cell - .5f, 0, ch - 1); int y0 = (int)fy, y1 = Math.Min(ch - 1, y0 + 1); fy -= y0;
            for (int x = 0; x < w; x++)
            {
                float fx = Math.Clamp((x + .5f) / cell - .5f, 0, cw - 1); int x0 = (int)fx, x1 = Math.Min(cw - 1, x0 + 1); fx -= x0;
                float p = (paper[y0 * cw + x0] * (1 - fx) + paper[y0 * cw + x1] * fx) * (1 - fy) + (paper[y1 * cw + x0] * (1 - fx) + paper[y1 * cw + x1] * fx) * fy;
                g[y * w + x] = Math.Min(255, g[y * w + x] / Math.Max(1, p) * 255);
            }
        });
    }

    /// <summary>Trennt Strich und Papier dort, wo sich beide Gruppen am deutlichsten unterscheiden (Otsu).</summary>
    /// <returns>Mittlerer Ton von Strich und Papier, dazu die Grenze.</returns>
    private static (float Ink, float Paper, float Limit) Levels(float[] g)
    {
        var hist = new double[256];
        foreach (float v in g) hist[Math.Clamp((int)v, 0, 255)]++;
        double total = g.Length, sum = 0, dark = 0, darkSum = 0, best = -1;
        for (int i = 0; i < 256; i++) sum += i * hist[i];
        int split = 0;
        for (int i = 0; i < 255; i++)
        {
            dark += hist[i]; darkSum += i * hist[i];
            if (dark == 0 || dark == total) continue;
            double d = darkSum / dark - (sum - darkSum) / (total - dark), q = dark * (total - dark) * d * d;
            if (q > best) { best = q; split = i; }
        }
        if (best < 0) return (0, 0, 0);
        // Häufigster Ton jeder Seite: Die Mischtöne am Linienrand sollen die Grenze nicht verschieben
        float Peak(int from, int to)
        {
            int p = from; double top = -1;
            for (int i = from; i <= to; i++)
            {
                double s = 0;
                for (int j = Math.Max(from, i - 4); j <= Math.Min(to, i + 4); j++) s += hist[j];
                if (s > top) { top = s; p = i; }
            }
            double n = 0, m = 0;
            for (int j = Math.Max(from, p - 8); j <= Math.Min(to, p + 8); j++) { n += hist[j]; m += j * hist[j]; }
            return n > 0 ? (float)(m / n) : p;
        }
        float ink = Peak(0, split), paper = Peak(split + 1, 255);
        return (ink, paper, (ink + paper) / 2);
    }
}

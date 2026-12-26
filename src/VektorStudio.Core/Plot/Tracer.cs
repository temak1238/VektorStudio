namespace VektorStudio.Core.Plot;

internal readonly record struct Bezier(Pt P0, Pt P1, Pt P2, Pt P3);

internal static class Tracer
{
    /// <summary>Geschlossene Konturen der Maske in Pixelkoordinaten, mit Subpixel-Genauigkeit.</summary>
    public static List<List<Pt>> Contours(bool[] mask, int w, int h, double sigma) => Contours(Array.ConvertAll(mask, m => m ? 1f : 0f), w, h, sigma);

    /// <param name="field">0 bis 1; die Kontur verläuft bei 0,5. Zwischenwerte am Rand legen sie genauer als auf ganze Punkte fest.</param>
    public static List<List<Pt>> Contours(float[] field, int w, int h, double sigma)
    {
        const int P = 4;
        int W = w + 2 * P, H = h + 2 * P;
        var f = new float[W * H];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) f[(y + P) * W + x + P] = field[y * w + x];
        f = Soften(f, W, H, sigma);
        // Kante waagerecht (x,y)-(x+1,y): 2*i, senkrecht (x,y)-(x,y+1): 2*i+1
        var next = new Dictionary<int, int>();
        var e = new int[4]; var kind = new int[4];
        for (int y = 0; y < H - 1; y++)
            for (int x = 0; x < W - 1; x++)
            {
                int i = y * W + x;
                bool a = f[i] >= .5f, b = f[i + 1] >= .5f, c = f[i + W + 1] >= .5f, d = f[i + W] >= .5f;
                if (a == b && b == c && c == d) continue;
                e[0] = 2 * i; e[1] = 2 * (i + 1) + 1; e[2] = 2 * (i + W); e[3] = 2 * i + 1;
                kind[0] = a == b ? 0 : b ? 1 : -1; kind[1] = b == c ? 0 : c ? 1 : -1;
                kind[2] = c == d ? 0 : d ? 1 : -1; kind[3] = d == a ? 0 : a ? 1 : -1;
                bool join = a == c && b == d && (f[i] + f[i + 1] + f[i + W] + f[i + W + 1]) / 4 >= .5f;
                for (int k = 0; k < 4; k++)
                {
                    if (kind[k] != 1) continue;
                    int s = join ? 3 : 1, j = (k + s) % 4;
                    while (kind[j] != -1) j = (j + s) % 4;
                    next[e[k]] = e[j];
                }
            }
        var res = new List<List<Pt>>();
        // Über eine Kopie der Anfänge: Immer wieder den ersten Eintrag zu suchen dauert bei vielen kleinen Teilen ewig
        foreach (int start in next.Keys.ToArray())
        {
            if (!next.ContainsKey(start)) continue;
            int cur = start;
            var l = new List<Pt>();
            while (next.Remove(cur, out int n))
            {
                int i = cur >> 1, x = i % W, y = i / W;
                bool ver = (cur & 1) == 1;
                float a = f[i], b = f[ver ? i + W : i + 1]; double t = Math.Abs(b - a) < 1e-9 ? .5 : (.5 - a) / (b - a);
                l.Add(new(x - P + .5 + (ver ? 0 : t), y - P + .5 + (ver ? t : 0)));
                cur = n;
            }
            if (l.Count < 4) continue;
            l.Reverse(); // außen positiv, Löcher negativ
            res.Add(l);
        }
        return res;
    }

    /// <summary>Weichzeichnen, ohne dass schmale Linien oder Spalte dabei verschwinden: Dort bleibt es bei einem Hauch.</summary>
    static float[] Soften(float[] f, int w, int h, double sigma)
    {
        var soft = Blur(f, w, h, sigma);
        const double light = .6;
        if (sigma <= light) return soft;
        double r = 1.5 * sigma;
        var on = Array.ConvertAll(f, v => v >= .5f);
        var thin = ThinLines.Find(on, w, h, r, out _, whole: true);
        var gaps = ThinLines.Find(Array.ConvertAll(on, v => !v), w, h, r, out _, whole: true);
        for (int i = 0; i < thin.Length; i++) thin[i] |= gaps[i];
        if (!thin.Contains(true)) return soft;
        // Weich überblenden, sonst entstünden Stufen, wo eine Linie breiter wird
        var share = Blur(Array.ConvertAll(MaskOps.Dilate(thin, w, h, 2 * sigma), v => v ? 1f : 0f), w, h, sigma);
        var crisp = Blur(f, w, h, light);
        for (int i = 0; i < soft.Length; i++) soft[i] += (crisp[i] - soft[i]) * share[i];
        return soft;
    }

    internal static float[] Blur(float[] f, int w, int h, double sigma)
    {
        if (sigma <= 0) return f;
        int r = (int)Math.Ceiling(sigma * 3);
        var k = Enumerable.Range(-r, 2 * r + 1).Select(i => (float)Math.Exp(-i * i / (2 * sigma * sigma))).ToArray();
        float s = k.Sum(); for (int i = 0; i < k.Length; i++) k[i] /= s;
        var t = new float[f.Length]; var o = new float[f.Length];
        Parallel.For(0, h, y => { for (int x = 0; x < w; x++) { float v = 0; for (int i = -r; i <= r; i++) v += k[i + r] * f[y * w + Math.Clamp(x + i, 0, w - 1)]; t[y * w + x] = v; } });
        Parallel.For(0, h, y => { for (int x = 0; x < w; x++) { float v = 0; for (int i = -r; i <= r; i++) v += k[i + r] * t[Math.Clamp(y + i, 0, h - 1) * w + x]; o[y * w + x] = v; } });
        return o;
    }

    public static double Area(IReadOnlyList<Pt> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++) { var q = p[(i + 1) % p.Count]; a += p[i].X * q.Y - q.X * p[i].Y; }
        return a / 2;
    }

    /// <summary>Wandelt eine geschlossene Punktfolge in Bézierkurven um; Ecken bleiben scharf.</summary>
    public static List<Bezier> FitClosed(List<Pt> raw, double tolerance, double sigma = 1)
    {
        // Doppelte Punkte entfernen
        var p = new List<Pt>();
        foreach (var q in raw) if (p.Count == 0 || Len(Sub(q, p[^1])) > .05) p.Add(q);
        if (p.Count > 1 && Len(Sub(p[0], p[^1])) <= .05) p.RemoveAt(p.Count - 1);
        int n = p.Count;
        if (n < 4) return [];
        int k = Math.Clamp(n / 8, 1, Math.Max(6, 2 + (int)Math.Ceiling(2.5 * sigma)));
        var turn = new double[n];
        for (int i = 0; i < n; i++)
        {
            Pt a = Sub(p[i], p[(i - k + n) % n]), b = Sub(p[(i + k) % n], p[i]);
            turn[i] = Math.Abs(Math.Atan2(a.X * b.Y - a.Y * b.X, a.X * b.X + a.Y * b.Y));
        }
        var corners = new List<int>();
        for (int i = 0; i < n; i++)
        {
            if (turn[i] < .75) continue;
            bool max = true;
            for (int j = 1; j <= k && max; j++) max = turn[i] > turn[(i - j + n) % n] && turn[i] >= turn[(i + j) % n];
            if (max) corners.Add(i);
        }
        var res = new List<Bezier>();
        int window = (int)Math.Round(6 + 6 * sigma);
        if (corners.Count == 0) p = Smooth(p, corners, window);
        if (corners.Count == 0)
        {
            var loop = new List<Pt>(p) { p[0] };
            var t = Norm(Sub(p[k], p[n - k]));
            Fit(loop, 0, n, t, new(-t.X, -t.Y), tolerance, res, 0, k);
            return res;
        }
        // Die Glättung rundet Ecken leicht ab: Schnittpunkt der angrenzenden Kanten als Ecke nehmen
        var sharp = new Dictionary<int, Pt>();
        for (int c = 0; c < corners.Count; c++)
        {
            int i = corners[c], m = corners.Count;
            int fwd = m == 1 ? n : (corners[(c + 1) % m] - i + n) % n, back = m == 1 ? n : (i - corners[(c - 1 + m) % m] + n) % n;
            // Auch kurze Kanten wie die Enden dünner Linien, sonst zöge ihre abgerundete Ecke die lange Kante nach innen
            int near = Math.Min(k, Math.Min(fwd, back) / 4);
            if (near < 2 || near < 1.8 * sigma) continue;
            Pt a1 = p[(i + near) % n], a2 = p[(i + Math.Min(4 * near, fwd - near)) % n], b1 = p[(i - near + n) % n], b2 = p[(i - Math.Min(4 * near, back - near) + n) % n];
            Pt u = Sub(a2, a1), v = Sub(b2, b1), w = Sub(b1, a1);
            double det = u.X * v.Y - u.Y * v.X;
            if (Math.Abs(det) < .2 * Len(u) * Len(v)) continue;
            var x = Add(a1, u, (w.X * v.Y - w.Y * v.X) / det);
            if (Len(Sub(x, p[i])) <= 3 * sigma + 1) sharp[i] = x;
        }
        foreach (var (i, x) in sharp) p[i] = x;
        p = Smooth(p, corners, window);
        for (int c = 0; c < corners.Count; c++)
        {
            int s = corners[c], len = (corners[(c + 1) % corners.Count] - s + n) % n;
            if (len == 0) len = n;
            var seg = Enumerable.Range(0, len + 1).Select(i => p[(s + i) % n]).ToList();
            int m = Math.Min(2 * k, Math.Max(1, len / 3));
            Fit(seg, 0, len, Norm(Sub(seg[m], seg[0])), Norm(Sub(seg[len - m], seg[len])), tolerance, res, 0, k);
        }
        return res;
    }

    /// <summary>Zittern entlang der Kontur glätten. Jeder Punkt kommt auf eine Parabel durch seine Nachbarn (Savitzky-Golay):
    /// anders als bei einem Mittelwert schrumpfen Rundungen nicht. Ecken bleiben stehen und begrenzen das Fenster.</summary>
    static List<Pt> Smooth(List<Pt> p, List<int> corners, int window)
    {
        int n = p.Count;
        var room = new int[n];
        Array.Fill(room, Math.Min(window, (n - 1) / 6));
        foreach (int c in corners) for (int j = 0; j < Math.Min(window, n); j++) { int a = (c + j) % n, b = (c - j + n) % n; room[a] = Math.Min(room[a], j); room[b] = Math.Min(room[b], j); }
        var res = new List<Pt>(n);
        for (int i = 0; i < n; i++)
        {
            int m = room[i];
            if (m < 2) { res.Add(p[i]); continue; }
            double x = 0, y = 0, d = (2.0 * m - 1) * (2 * m + 1) * (2 * m + 3);
            for (int j = -m; j <= m; j++)
            {
                double w = (3 * (3.0 * m * m + 3 * m - 1) - 15.0 * j * j) / d;
                var q = p[(i + j + n) % n];
                x += w * q.X; y += w * q.Y;
            }
            res.Add(new(x, y));
        }
        return res;
    }

    // Kurvenanpassung nach dem bekannten Verfahren von Schneider (kleinste Quadrate + Neuparametrisierung)
    static void Fit(List<Pt> p, int a, int b, Pt t1, Pt t2, double tol, List<Bezier> res, int depth, int k)
    {
        double d = Len(Sub(p[b], p[a]));
        if (b - a < 2 || depth > 40) { res.Add(new(p[a], Add(p[a], t1, d / 3), Add(p[b], t2, d / 3), p[b])); return; }
        // Nur zwischen zwei Ecken: mitten in einer Rundung ergäbe eine Gerade sichtbare Knicke
        if (d > 1 && depth == 0)
        {
            // Gerade Kanten als Gerade ausgeben, statt dem Pixelrauschen zu folgen
            Pt dir = Norm(Sub(p[b], p[a])); double off = 0;
            for (int i = a + 1; i < b; i++) { var q = Sub(p[i], p[a]); off = Math.Max(off, Math.Abs(q.X * dir.Y - q.Y * dir.X)); }
            if (off <= tol * .75) { res.Add(new(p[a], Add(p[a], dir, d / 3), Add(p[b], dir, -d / 3), p[b])); return; }
        }
        var u = new double[b - a + 1];
        for (int i = 1; i < u.Length; i++) u[i] = u[i - 1] + Len(Sub(p[a + i], p[a + i - 1]));
        for (int i = 1; i < u.Length; i++) u[i] /= u[^1];
        int split = (a + b) / 2;
        for (int it = 0; it < 5; it++)
        {
            var c = Generate(p, a, b, u, t1, t2);
            double max = 0;
            for (int i = 1; i < u.Length - 1; i++)
            {
                double e = Len(Sub(At(c, u[i]), p[a + i]));
                if (e > max) { max = e; split = a + i; }
            }
            if (max <= tol) { res.Add(c); return; }
            if (max > tol * 5) break;
            for (int i = 1; i < u.Length - 1; i++) u[i] = Newton(c, p[a + i], u[i]);
        }
        split = Math.Clamp(split, a + 1, b - 1);
        var t = Norm(Sub(p[Math.Max(a, split - 3 * k)], p[Math.Min(b, split + 3 * k)]));
        Fit(p, a, split, t1, t, tol, res, depth + 1, k);
        Fit(p, split, b, new(-t.X, -t.Y), t2, tol, res, depth + 1, k);
    }

    static Bezier Generate(List<Pt> p, int a, int b, double[] u, Pt t1, Pt t2)
    {
        double c00 = 0, c01 = 0, c11 = 0, x0 = 0, x1 = 0;
        for (int i = 0; i < u.Length; i++)
        {
            double t = u[i], s = 1 - t, b0 = s * s * s, b1 = 3 * t * s * s, b2 = 3 * t * t * s, b3 = t * t * t;
            Pt a1 = new(t1.X * b1, t1.Y * b1), a2 = new(t2.X * b2, t2.Y * b2);
            c00 += Dot(a1, a1); c01 += Dot(a1, a2); c11 += Dot(a2, a2);
            Pt r = new(p[a + i].X - p[a].X * (b0 + b1) - p[b].X * (b2 + b3), p[a + i].Y - p[a].Y * (b0 + b1) - p[b].Y * (b2 + b3));
            x0 += Dot(a1, r); x1 += Dot(a2, r);
        }
        double det = c00 * c11 - c01 * c01, d = Len(Sub(p[b], p[a])), l1 = d / 3, l2 = d / 3;
        if (Math.Abs(det) > 1e-12)
        {
            double q1 = (x0 * c11 - x1 * c01) / det, q2 = (c00 * x1 - c01 * x0) / det;
            double lim = 0; for (int i = a; i < b; i++) lim += Len(Sub(p[i + 1], p[i]));
            if (q1 > 1e-3 * lim && q2 > 1e-3 * lim && q1 < lim && q2 < lim) { l1 = q1; l2 = q2; }
        }
        return new(p[a], Add(p[a], t1, l1), Add(p[b], t2, l2), p[b]);
    }

    static double Newton(Bezier c, Pt p, double u)
    {
        double s = 1 - u;
        Pt q = At(c, u), a = Sub(c.P1, c.P0), b = Sub(c.P2, c.P1), d = Sub(c.P3, c.P2);
        Pt q1 = new(3 * (s * s * a.X + 2 * s * u * b.X + u * u * d.X), 3 * (s * s * a.Y + 2 * s * u * b.Y + u * u * d.Y));
        Pt q2 = new(6 * (s * (b.X - a.X) + u * (d.X - b.X)), 6 * (s * (b.Y - a.Y) + u * (d.Y - b.Y)));
        Pt e = Sub(q, p);
        double den = Dot(q1, q1) + Dot(e, q2);
        return Math.Abs(den) < 1e-12 ? u : Math.Clamp(u - Dot(e, q1) / den, 0, 1);
    }

    public static Pt At(Bezier c, double t)
    {
        double s = 1 - t, a = s * s * s, b = 3 * s * s * t, d = 3 * s * t * t, e = t * t * t;
        return new(a * c.P0.X + b * c.P1.X + d * c.P2.X + e * c.P3.X, a * c.P0.Y + b * c.P1.Y + d * c.P2.Y + e * c.P3.Y);
    }

    static Pt Sub(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    static Pt Add(Pt a, Pt d, double l) => new(a.X + d.X * l, a.Y + d.Y * l);
    static double Dot(Pt a, Pt b) => a.X * b.X + a.Y * b.Y;
    static double Len(Pt a) => Math.Sqrt(Dot(a, a));
    static Pt Norm(Pt a) { double l = Len(a); return l < 1e-12 ? new(1, 0) : new(a.X / l, a.Y / l); }
}

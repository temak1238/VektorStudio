namespace VektorStudio.Core.Plot;

internal sealed record Region(int Area, int Label, int Start, double Cx, double Cy, bool TouchesBorder);

internal static class MaskOps
{
    /// <summary>Zusammenhängende Bereiche gleichen Werts (4er-Nachbarschaft). ids enthält den Bereichsindex je Pixel.</summary>
    public static List<Region> Components(int[] lab, int w, int h, out int[] ids)
    {
        ids = new int[lab.Length];
        Array.Fill(ids, -1);
        var res = new List<Region>();
        var st = new Stack<int>();
        for (int s = 0; s < lab.Length; s++)
        {
            if (ids[s] >= 0) continue;
            int id = res.Count, l = lab[s], area = 0; double sx = 0, sy = 0; bool border = false;
            ids[s] = id; st.Push(s);
            while (st.Count > 0)
            {
                int p = st.Pop(), x = p % w, y = p / w;
                area++; sx += x; sy += y;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) border = true;
                if (x > 0 && ids[p - 1] < 0 && lab[p - 1] == l) { ids[p - 1] = id; st.Push(p - 1); }
                if (x < w - 1 && ids[p + 1] < 0 && lab[p + 1] == l) { ids[p + 1] = id; st.Push(p + 1); }
                if (y > 0 && ids[p - w] < 0 && lab[p - w] == l) { ids[p - w] = id; st.Push(p - w); }
                if (y < h - 1 && ids[p + w] < 0 && lab[p + w] == l) { ids[p + w] = id; st.Push(p + w); }
            }
            res.Add(new(area, l, s, sx / area, sy / area, border));
        }
        return res;
    }

    public static List<Region> Components(bool[] m, int w, int h, out int[] ids) => Components(Array.ConvertAll(m, b => b ? 1 : 0), w, h, out ids);

    /// <summary>Schlägt Bereiche unter minArea dem Nachbarn mit der längsten gemeinsamen Grenze zu.</summary>
    public static void MergeSmall(int[] lab, int w, int h, double minArea)
    {
        for (int pass = 0; pass < 6; pass++)
        {
            var regs = Components(lab, w, h, out var ids);
            var votes = new Dictionary<int, Dictionary<int, int>>();
            void Vote(int a, int b)
            {
                if (ids[a] == ids[b] || regs[ids[a]].Area >= minArea) return;
                if (!votes.TryGetValue(ids[a], out var d)) votes[ids[a]] = d = [];
                d[ids[b]] = d.GetValueOrDefault(ids[b]) + 1;
            }
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    if (x < w - 1) { Vote(p, p + 1); Vote(p + 1, p); }
                    if (y < h - 1) { Vote(p, p + w); Vote(p + w, p); }
                }
            if (votes.Count == 0) return;
            // Nur in größere Nachbarn aufgehen lassen, damit sich zwei kleine Bereiche nicht gegenseitig tauschen.
            var target = new Dictionary<int, int>();
            foreach (var (id, d) in votes)
            {
                var c = d.Where(k => regs[k.Key].Area > regs[id].Area || (regs[k.Key].Area == regs[id].Area && k.Key > id)).ToList();
                if (c.Count > 0) target[id] = regs[c.MaxBy(k => k.Value).Key].Label;
            }
            for (int p = 0; p < lab.Length; p++) if (target.TryGetValue(ids[p], out int l)) lab[p] = l;
        }
    }

    /// <summary>Mehrheitsfilter gegen ausgefranste Grenzen.</summary>
    public static int[] Majority(int[] lab, int w, int h, int count, int r = 1)
    {
        var dst = new int[lab.Length];
        Parallel.For(0, h, () => new int[count], (y, _, n) =>
        {
            for (int x = 0; x < w; x++)
            {
                Array.Clear(n);
                for (int yy = Math.Max(0, y - r); yy <= Math.Min(h - 1, y + r); yy++)
                    for (int xx = Math.Max(0, x - r); xx <= Math.Min(w - 1, x + r); xx++) n[lab[yy * w + xx]]++;
                int best = lab[y * w + x];
                for (int k = 0; k < count; k++) if (n[k] > n[best]) best = k;
                dst[y * w + x] = best;
            }
            return n;
        }, _ => { });
        return dst;
    }

    /// <summary>Quadrierter euklidischer Abstand jedes Pixels zum nächsten Pixel mit m == false.</summary>
    public static float[] DistanceToFalse(bool[] m, int w, int h)
    {
        const float Inf = 1e12f;
        var g = new float[m.Length];
        Parallel.For(0, w, x =>
        {
            float d = Inf;
            for (int y = 0; y < h; y++) { d = m[y * w + x] ? Math.Min(Inf, d + 1) : 0; g[y * w + x] = d; }
            d = Inf;
            for (int y = h - 1; y >= 0; y--) { d = m[y * w + x] ? Math.Min(Inf, d + 1) : 0; g[y * w + x] = Math.Min(g[y * w + x], d); }
        });
        var res = new float[m.Length];
        Parallel.For(0, h, y =>
        {
            var f = new double[w]; var v = new int[w]; var z = new double[w + 1];
            for (int x = 0; x < w; x++) { double t = g[y * w + x]; f[x] = t >= 1e6 ? 1e12 : t * t; }
            int k = 0; v[0] = 0; z[0] = double.NegativeInfinity; z[1] = double.PositiveInfinity;
            for (int q = 1; q < w; q++)
            {
                double s;
                while ((s = (f[q] + (double)q * q - f[v[k]] - (double)v[k] * v[k]) / (2.0 * (q - v[k]))) <= z[k]) k--;
                k++; v[k] = q; z[k] = s; z[k + 1] = double.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < w; q++) { while (z[k + 1] < q) k++; res[y * w + q] = (float)((q - v[k]) * (double)(q - v[k]) + f[v[k]]); }
        });
        return res;
    }

    static bool[] Not(bool[] m) => Array.ConvertAll(m, b => !b);
    public static bool[] Erode(bool[] m, int w, int h, double r) { var d = DistanceToFalse(m, w, h); return Array.ConvertAll(d, v => v > r * r); }
    public static bool[] Dilate(bool[] m, int w, int h, double r) { var d = DistanceToFalse(Not(m), w, h); return Array.ConvertAll(d, v => v <= r * r); }

}

namespace VektorStudio.Core.Plot;

/// <summary>Hebt zu schmale Stellen auf eine Mindestbreite, alles andere bleibt, wie es ist.</summary>
internal static class ThinLines
{
    /// <param name="m">Die Fläche; außen muss mindestens ein Rand von r + 2 Punkten frei sein.</param>
    /// <param name="edge">Passende Kantenwerte (0 bis 1), wird mit angehoben.</param>
    /// <param name="r">Halbe Mindestbreite in Punkten.</param>
    /// <returns>Wurde etwas verstärkt?</returns>
    public static bool Strengthen(bool[] m, float[] edge, int w, int h, double r)
    {
        if (r < 1) return false;
        var thin = Find(m, w, h, r, out _, whole: true);
        if (!thin.Contains(true)) return false;
        // Mittellinie der schmalen Stellen, darum ein Kreis mit der halben Mindestbreite. Wird die Linie von selbst breiter,
        // verschwindet der Kreis in ihr: So entsteht der weiche Übergang.
        var near = MaskOps.Dilate(thin, w, h, r);
        var half = MaskOps.DistanceToFalse(m, w, h);
        var centre = Skeleton(m, w, h, (int)Math.Ceiling(r) + 2);
        for (int i = 0; i < centre.Length; i++) centre[i] &= near[i] && Math.Sqrt(half[i]) - .5 < r;
        var distance = MaskOps.DistanceToFalse(Array.ConvertAll(centre, c => !c), w, h);
        for (int i = 0; i < m.Length; i++)
        {
            edge[i] = Math.Max(edge[i], Math.Clamp((float)(r + .5 - Math.Sqrt(distance[i])), 0, 1));
            m[i] = edge[i] >= .5f;
        }
        return true;
    }

    /// <summary>Stellen, an denen kein Kreis mit Radius r hineinpasst. Kleine Eckenreste zählen nicht.</summary>
    /// <param name="whole">Auch kleine Teile, die insgesamt zu schmal sind (Punkte, kurze Striche).</param>
    public static bool[] Find(bool[] m, int w, int h, double r, out List<Region> spots, bool whole = false)
    {
        var open = MaskOps.Dilate(MaskOps.Erode(m, w, h, r), w, h, r + .7);
        var rest = new bool[m.Length];
        for (int i = 0; i < rest.Length; i++) rest[i] = m[i] && !open[i];
        var regs = MaskOps.Components(rest, w, h, out var ids);
        // Ein Eckenrest hängt an einer breiteren Fläche, ein schmales Teil steht für sich
        var attached = new bool[regs.Count];
        for (int i = 0; i < rest.Length; i++)
        {
            if (!rest[i]) continue;
            int x = i % w;
            bool Wide(int q) => m[q] && !rest[q];
            if ((x > 0 && Wide(i - 1)) || (x < w - 1 && Wide(i + 1)) || (i >= w && Wide(i - w)) || (i < rest.Length - w && Wide(i + w))) attached[ids[i]] = true;
        }
        bool Counts(int id) => regs[id].Area > 2 * r * r || (whole && !attached[id]);
        spots = Enumerable.Range(0, regs.Count).Where(i => regs[i].Label == 1 && Counts(i)).Select(i => regs[i]).ToList();
        for (int i = 0; i < rest.Length; i++) rest[i] = rest[i] && Counts(ids[i]);
        return rest;
    }

    /// <summary>Schält die Fläche von außen ab, bis schmale Stellen nur noch einen Punkt breit sind (Zhang-Suen).</summary>
    /// <param name="layers">So viele Schichten; dickere Flächen behalten einen Kern.</param>
    private static bool[] Skeleton(bool[] mask, int w, int h, int layers)
    {
        var m = (bool[])mask.Clone();
        int[] step = [-w, -w + 1, 1, w + 1, w, w - 1, -1, -w - 1];
        // Nur der jeweilige Rand wird betrachtet, nicht jedes Mal das ganze Bild
        var border = new List<int>();
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int p = y * w + x;
                if (m[p] && step.Any(s => !m[p + s])) border.Add(p);
            }
        var queued = new bool[m.Length];
        var remove = new List<int>();
        for (int layer = 0; layer < layers && border.Count > 0; layer++)
        {
            bool changed = false;
            for (int pass = 0; pass < 2; pass++)
            {
                remove.Clear();
                foreach (int p in border)
                {
                    if (!m[p]) continue;
                    int count = 0, turns = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        bool a = m[p + step[k]], b = m[p + step[(k + 1) & 7]];
                        if (a) count++;
                        if (!a && b) turns++;
                    }
                    if (count is < 2 or > 6 || turns != 1) continue;
                    bool n = m[p + step[0]], e = m[p + step[2]], s = m[p + step[4]], o = m[p + step[6]];
                    if (pass == 0 ? (n && e && s) || (e && s && o) : (n && e && o) || (n && s && o)) continue;
                    remove.Add(p);
                }
                foreach (int p in remove) m[p] = false;
                changed |= remove.Count > 0;
                foreach (int p in remove)
                    foreach (int s in step)
                    {
                        int q = p + s, x = q % w;
                        if (m[q] && !queued[q] && x > 0 && x < w - 1 && q >= w && q < m.Length - w) { queued[q] = true; border.Add(q); }
                    }
            }
            if (!changed) break;
            border.RemoveAll(p => !m[p]);
        }
        return m;
    }
}

namespace CircuitRF.Design.Layout.Interchange;

/// <summary>
/// The inverse of a writer's keyhole: one self-touching outline, taken apart at its zero-width slits into
/// outlines and real holes. A format with no inner rings joins a hole to the outline by an edge walked once
/// each way; kept, that edge is no copper boundary and yet is drawn as one, a line across the pour.
/// </summary>
internal static class KeyholeRing
{
    /// <summary>
    /// The regions <paramref name="xy"/> covers, each an outline with its holes. A ring with no doubled edge comes
    /// back as the same array.
    /// </summary>
    public static IReadOnlyList<(long[] Xy, List<long[]>? Holes)> Split(long[] xy)
    {
        var loops = Loops(xy);
        if (loops is null) return [(xy, null)];

        // Largest first, so a loop's container is always placed before it. How deep a loop sits says what it is, not
        // which way it winds: some writers bridge a hole in wound the same way as its outline.
        var nest = new List<(long[] Xy, int Depth, List<long[]> Holes)>();
        foreach (var (loop, area) in loops.Select(l => (l, Math.Abs(LayoutGeometry.SignedArea(l)))).OrderByDescending(l => l.Item2))
        {
            if (area == 0) continue;   // a spur walked out and back: no copper
            int home = -1;
            for (int i = 0; i < nest.Count; i++)
                if ((home < 0 || nest[i].Depth > nest[home].Depth) && Contains(nest[i].Xy, loop)) home = i;
            int depth = home < 0 ? 0 : nest[home].Depth + 1;
            nest.Add((loop, depth, []));
            if (depth % 2 == 1) nest[home].Holes.Add(loop);
        }
        if (nest.Count == 0) return [(xy, null)];
        return [.. nest.Where(l => l.Depth % 2 == 0).Select(l => (l.Xy, l.Holes.Count > 0 ? l.Holes : null))];
    }

    /// <summary>
    /// The closed loops left when every edge walked both ways is taken out, or null when there is none. Slits nest
    /// (a hole reached through another hole), so an edge meeting its own reverse closes everything walked since.
    /// </summary>
    private static List<long[]>? Loops(long[] xy)
    {
        int n = xy.Length / 2;
        var walked = new List<(long X0, long Y0, long X1, long Y1)>(n);
        var at = new Dictionary<(long, long, long, long), int>(n);
        List<long[]>? loops = null;

        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            var e = (X0: xy[2 * i], Y0: xy[2 * i + 1], X1: xy[2 * j], Y1: xy[2 * j + 1]);
            if (e.X0 == e.X1 && e.Y0 == e.Y1) continue;

            if (at.TryGetValue((e.X1, e.Y1, e.X0, e.Y0), out int open))
            {
                (loops ??= []).Add(Ring(walked, open + 1));
                for (int k = walked.Count - 1; k >= open; k--)
                {
                    var w = walked[k];
                    if (at.TryGetValue(w, out int index) && index == k) at.Remove(w);
                }
                walked.RemoveRange(open, walked.Count - open);
                continue;
            }
            at[e] = walked.Count;
            walked.Add(e);
        }
        loops?.Add(Ring(walked, 0));
        return loops;
    }

    private static long[] Ring(List<(long X0, long Y0, long X1, long Y1)> edges, int from)
    {
        var ring = new long[2 * (edges.Count - from)];
        for (int i = from; i < edges.Count; i++)
        {
            ring[2 * (i - from)] = edges[i].X0;
            ring[2 * (i - from) + 1] = edges[i].Y0;
        }
        return ring;
    }

    /// <summary>
    /// Whether <paramref name="hole"/> lies in <paramref name="outer"/>. A hole may touch the outline, so a vertex on
    /// it says nothing and the next one is asked.
    /// </summary>
    private static bool Contains(long[] outer, long[] hole)
    {
        for (int v = 0; v < hole.Length; v += 2)
            if (Side(outer, hole[v], hole[v + 1]) is { } inside) return inside;
        return true;
    }

    /// <summary>True inside, false outside, null on the ring itself.</summary>
    private static bool? Side(long[] ring, long x, long y)
    {
        bool inside = false;
        int n = ring.Length / 2;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            long xi = ring[2 * i], yi = ring[2 * i + 1], xj = ring[2 * j], yj = ring[2 * j + 1];
            Int128 cross = (Int128)(xj - xi) * (y - yi) - (Int128)(yj - yi) * (x - xi);
            if (cross == 0 && x >= Math.Min(xi, xj) && x <= Math.Max(xi, xj) && y >= Math.Min(yi, yj) && y <= Math.Max(yi, yj))
                return null;
            if (yi > y != yj > y && cross > 0 == yj > yi) inside = !inside;
        }
        return inside;
    }
}

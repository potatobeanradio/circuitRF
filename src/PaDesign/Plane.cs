namespace CircuitRF.PaDesign;

/// <summary>A metal plane with openings, as the pieces it is made of: one outline each, with the openings inside it as holes. A plane drawn as strips is the
/// same copper, but every picture, check and editor then shows cuts that are not there.</summary>
public static class Plane
{
    public sealed record Piece((double X, double Y)[] Outline, IReadOnlyList<(double X, double Y)[]> Holes);

    /// <summary>The box from (<paramref name="x0"/>, <paramref name="y0"/>) to (<paramref name="x1"/>, <paramref name="y1"/>) without <paramref name="holes"/>, largest piece first.</summary>
    public static IReadOnlyList<Piece> Of(double x0, double y0, double x1, double y1, IReadOnlyList<(double X0, double Y0, double X1, double Y1)> holes)
    {
        static double[] Cuts(IEnumerable<double> at, double lo, double hi) => [.. at.Where(v => v > lo && v < hi).Append(lo).Append(hi).Select(v => Math.Round(v, 4)).Distinct().Order()];
        double[] xs = Cuts(holes.SelectMany(h => new[] { h.X0, h.X1 }), x0, x1), ys = Cuts(holes.SelectMany(h => new[] { h.Y0, h.Y1 }), y0, y1);
        int nx = xs.Length - 1, ny = ys.Length - 1;
        var metal = new bool[nx, ny];
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                double x = (xs[i] + xs[i + 1]) / 2, y = (ys[j] + ys[j + 1]) / 2;
                metal[i, j] = !holes.Any(h => x > h.X0 && x < h.X1 && y > h.Y0 && y < h.Y1);
            }
        bool At(int i, int j) => i >= 0 && j >= 0 && i < nx && j < ny && metal[i, j];

        // every edge between metal and none, with the metal on its left; walked from end to end they are the outlines
        var from = new Dictionary<(int, int), List<(int Dx, int Dy)>>();
        void Edge(int i, int j, int dx, int dy) { if (!from.TryGetValue((i, j), out var l)) from[(i, j)] = l = []; l.Add((dx, dy)); }
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                if (!metal[i, j]) continue;
                if (!At(i, j - 1)) Edge(i, j, 1, 0);
                if (!At(i + 1, j)) Edge(i + 1, j, 0, 1);
                if (!At(i, j + 1)) Edge(i + 1, j + 1, -1, 0);
                if (!At(i - 1, j)) Edge(i, j + 1, 0, -1);
            }
        var rings = new List<(double X, double Y)[]>();
        while (from.Count > 0)
        {
            var (start, way) = (from.First().Key, from.First().Value[0]);
            var ring = new List<(double X, double Y)>();
            var (at, last) = (start, (Dx: 0, Dy: 0));
            do
            {
                var next = from[at];
                // two pieces that meet at a corner alone stay two: turn left there
                var go = at == start && last == (0, 0) ? way : next.Count > 1 && next.Contains((-last.Dy, last.Dx)) ? (-last.Dy, last.Dx) : next[0];
                next.Remove(go);
                if (next.Count == 0) from.Remove(at);
                if (go != last) ring.Add((xs[at.Item1], ys[at.Item2]));
                (at, last) = ((at.Item1 + go.Item1, at.Item2 + go.Item2), go);
            } while (at != start);
            if (last == way) ring.RemoveAt(0);
            rings.Add([.. ring]);
        }
        static double Area((double X, double Y)[] r) => r.Select((p, k) => p.X * r[(k + 1) % r.Length].Y - r[(k + 1) % r.Length].X * p.Y).Sum() / 2;
        // a point just inside the first edge of a ring, on its metal's side or off it
        static bool Holds((double X, double Y)[] ring, (double X, double Y) p)
        {
            bool inside = false;
            for (int k = 0, q = ring.Length - 1; k < ring.Length; q = k++)
                if (ring[k].Y > p.Y != ring[q].Y > p.Y && p.X < (ring[q].X - ring[k].X) * (p.Y - ring[k].Y) / (ring[q].Y - ring[k].Y) + ring[k].X) inside = !inside;
            return inside;
        }
        static (double, double) Beside((double X, double Y)[] r)
        {
            var (a, b) = (r[0], r[1]);
            double l = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)), e = 1e-5;
            return ((a.X + b.X) / 2 - (b.Y - a.Y) / l * e, (a.Y + b.Y) / 2 + (b.X - a.X) / l * e);
        }
        var outer = rings.Where(r => Area(r) > 0).OrderByDescending(Area).Select(r => (Ring: r, Holes: new List<(double X, double Y)[]>())).ToList();
        foreach (var hole in rings.Where(r => Area(r) < 0))
            outer.Where(o => Holds(o.Ring, Beside(hole))).MinBy(o => Area(o.Ring)).Holes.Add(hole);
        return [.. outer.Select(o => new Piece(o.Ring, o.Holes))];
    }
}

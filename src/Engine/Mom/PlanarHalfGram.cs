// PCM-6 — ⟨f, g⟩ over the overlap of two basis halves, for any mesh the halves are affine on convex polygons in (a tensor
// grid, a band). Two halves overlap only on one cell (a grid cell, a band element, or the strip of a grid cell a band edge
// spans), so the overlap is the intersection of two convex supports, and the integrand — a product of two affines — is a
// quadratic, which the three-point edge-midpoint rule on each triangle of a fan integrates exactly. This is the band fill's
// own construction (PlanarBandFill.Overlap) without its cores, for a reader that has none: the DC point.

namespace CircuitRF.Engine.Mom;

/// <summary><b>PCM-6 — <c>∫ f·g dS</c> over the overlap of two halves</b>; zero when they lie on different cells.</summary>
public static class PlanarHalfGram
{
    public static double Overlap(PlanarBasisHalf a, PlanarBasisHalf b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.CellIndex != b.CellIndex) return 0;
        var poly = Clip(Ccw(a.Ring), Ccw(b.Ring));
        if (poly.Count < 3) return 0;
        double sum = 0;
        var p0 = poly[0];
        for (int i = 1; i + 1 < poly.Count; i++)
        {
            var p1 = poly[i]; var p2 = poly[i + 1];
            double area = 0.5 * ((p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y));
            if (area == 0) continue;
            sum += area / 3.0 * (Dot(a, b, Mid(p0, p1)) + Dot(a, b, Mid(p1, p2)) + Dot(a, b, Mid(p2, p0)));
        }
        return sum;
    }

    private static EmPoint Mid(EmPoint p, EmPoint q) => new(0.5 * (p.X + q.X), 0.5 * (p.Y + q.Y));

    private static double Dot(PlanarBasisHalf a, PlanarBasisHalf b, EmPoint p)
    {
        var (ax, ay) = a.Current.At(p.X, p.Y);
        var (bx, by) = b.Current.At(p.X, p.Y);
        return ax * bx + ay * by;
    }

    private static List<EmPoint> Ccw(IReadOnlyList<EmPoint> ring)
    {
        double s = 0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++) s += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
        var list = new List<EmPoint>(ring);
        if (s < 0) list.Reverse();
        return list;
    }

    /// <summary>Sutherland–Hodgman: <paramref name="subject"/> clipped by the convex CCW <paramref name="clip"/>, with a
    /// relative tolerance so a shared edge (a strip and its own cell) keeps its boundary rather than splitting on round-off.</summary>
    private static List<EmPoint> Clip(List<EmPoint> subject, List<EmPoint> clip)
    {
        double scale = 0;
        foreach (var p in clip) scale = Math.Max(scale, Math.Max(Math.Abs(p.X - clip[0].X), Math.Abs(p.Y - clip[0].Y)));
        double tol = 1e-12 * scale * scale;
        var output = subject;
        for (int i = 0; i < clip.Count && output.Count > 0; i++)
        {
            var a = clip[i]; var b = clip[(i + 1) % clip.Count];
            double Side(EmPoint p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            var input = output;
            output = new List<EmPoint>(input.Count + 2);
            for (int k = 0; k < input.Count; k++)
            {
                var cur = input[k]; var prev = input[(k + input.Count - 1) % input.Count];
                double sc = Side(cur), sp = Side(prev);
                bool inC = sc >= -tol, inP = sp >= -tol;
                if (inC)
                {
                    if (!inP) output.Add(Cross(prev, cur, sp, sc));
                    output.Add(cur);
                }
                else if (inP) output.Add(Cross(prev, cur, sp, sc));
            }
        }
        return output;
    }

    private static EmPoint Cross(EmPoint p, EmPoint q, double sp, double sq)
    {
        double t = sp / (sp - sq);
        return new EmPoint(p.X + t * (q.X - p.X), p.Y + t * (q.Y - p.Y));
    }
}

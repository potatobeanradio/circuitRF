// PCM-1 spike — the fill on triangle and rotated-rectangle half-supports.
//
// WHAT IS MEASURED. For an ordered pair of half-supports (a outer, c inner) and each kernel K ∈ {1/ρ, ln ρ}:
//
//     S_K = ∫_a ∫_c K dS′ dS                       (the pulse pair — the scalar block, before 1/(A_a A_c))
//     V_K = ∫_a ∫_c f_a(r)·f_c(r′) K dS′ dS        (the vector pair)
//
// with f an AFFINE current of unit total current across the half's shared edge: f = (r − p)/(2A) on a triangle
// (p its free vertex), and f = ŝ·(ŝ·(r − p₀))/A on a rectangle at any angle (ŝ the flow direction, p₀ on the far
// edge). P4's seven-primitive split assumes w_B = Δ·p − w_A along ONE axis; an affine field in both coordinates
// breaks it, so the pair is measured whole, as the four-call path computes a cut cell's.
//
// THE CANDIDATE is the L8c shape: the inner integral CLOSED FORM through PolygonIntegrals.CoresXY (production
// code), the outer integral a Gauss rule on the bilinear map of the outer element — a triangle being the map with
// one vertex repeated, which is exactly what PlanarFill.OuterNodes does with a degenerate strip today.
//
// THE REFERENCE calls nothing from the engine. Inner: y-slabs split at every vertex and graded geometrically
// toward the observation point's y, and in x the substitution x − x₀ = d·sinh w, under which ∫dx/ρ = ∫dw exactly.
// Outer: geometric panels toward every edge of the parameter square. Its own convergence is measured first (T0).

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using CircuitRF.Engine.Mom;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
return Spike.Run(args);

internal readonly record struct P(double X, double Y)
{
    public static P operator +(P a, P b) => new(a.X + b.X, a.Y + b.Y);
    public static P operator -(P a, P b) => new(a.X - b.X, a.Y - b.Y);
    public static P operator *(double s, P a) => new(s * a.X, s * a.Y);
    public double Dot(P o) => X * o.X + Y * o.Y;
    public double Cross(P o) => X * o.Y - Y * o.X;
    public double Len => Math.Sqrt(X * X + Y * Y);
}

/// <summary>A convex element: CCW ring of 3 (triangle) or 4 (rectangle at any angle) vertices.</summary>
internal sealed class Elem
{
    public P[] Ring { get; }
    public EmPoint[] Em { get; }
    public double Area { get; }
    public P Centroid { get; }
    public double Diam { get; }
    public Elem(params P[] ring)
    {
        double s = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) s += ring[j].Cross(ring[i]);
        if (s < 0) Array.Reverse(ring);
        Ring = ring;
        Em = ring.Select(p => new EmPoint(p.X, p.Y)).ToArray();
        Area = 0.5 * Math.Abs(s);
        double cx = 0, cy = 0;
        foreach (var p in ring) { cx += p.X; cy += p.Y; }
        Centroid = new P(cx / ring.Length, cy / ring.Length);
        double d = 0;
        foreach (var p in ring) foreach (var q in ring) d = Math.Max(d, (p - q).Len);
        Diam = d;
    }
    public bool IsTri => Ring.Length == 3;
    /// <summary>Bounding box (XMin, XMax, YMin, YMax), computed once.</summary>
    public (double, double, double, double) Box => _box ??= (Ring.Min(p => p.X), Ring.Max(p => p.X), Ring.Min(p => p.Y), Ring.Max(p => p.Y));
    private (double, double, double, double)? _box;
}

/// <summary>A half-support: an element and an affine current f(r) = M·r + b.</summary>
internal sealed class Half
{
    public required Elem E { get; init; }
    public double M00, M01, M10, M11, Bx, By;
    /// <summary>For a triangle, the vertex the outer map collapses (the free vertex unless overridden).</summary>
    public int Collapse;
    public string Kind => E.IsTri ? "tri" : "quad";

    public (double X, double Y) F(double x, double y) => (M00 * x + M01 * y + Bx, M10 * x + M11 * y + By);

    /// <summary>Triangle half, free vertex index <paramref name="free"/>; sign +1 = current flows away from p.</summary>
    public static Half Tri(Elem e, P free, double sign = 1)
    {
        double k = sign / (2 * e.Area);
        int idx = Array.FindIndex(e.Ring, v => (v - free).Len < 1e-15 * e.Diam);
        if (idx < 0) throw new ArgumentException("free vertex not on the triangle");
        return new Half { E = e, M00 = k, M11 = k, Bx = -k * free.X, By = -k * free.Y, Collapse = idx };
    }

    /// <summary>Rectangle half of flow direction s (unit), far edge through p0: f = s (s·(r − p0))/A · sign.</summary>
    public static Half Quad(Elem e, P s, P p0, double sign = 1)
    {
        double k = sign / e.Area;
        double sp = s.Dot(p0);
        return new Half
        {
            E = e, M00 = k * s.X * s.X, M01 = k * s.X * s.Y, M10 = k * s.Y * s.X, M11 = k * s.Y * s.Y,
            Bx = -k * s.X * sp, By = -k * s.Y * sp,
        };
    }

    /// <summary>Normal flux ∫ f·n̂ dℓ across each edge (outward), by Gauss on the edge — the R-pcm-1 basis check.</summary>
    public double[] EdgeFluxes()
    {
        var (gx, gw) = Gl.Nodes(6);
        var r = E.Ring;
        var flux = new double[r.Length];
        for (int i = 0; i < r.Length; i++)
        {
            P a = r[i], b = r[(i + 1) % r.Length], d = b - a;
            double len = d.Len;
            P n = new(d.Y / len, -d.X / len);               // outward for a CCW ring
            double s = 0;
            for (int q = 0; q < gx.Length; q++)
            {
                P x = a + (0.5 * (1 + gx[q])) * d;
                var (fx, fy) = F(x.X, x.Y);
                s += gw[q] * (fx * n.X + fy * n.Y);
            }
            flux[i] = 0.5 * len * s;
        }
        return flux;
    }
}

/// <summary>Gauss–Legendre on [−1, 1], written here so the reference owes the engine nothing.</summary>
internal static class Gl
{
    private static readonly Dictionary<int, (double[] X, double[] W)> Cache = [];
    public static (double[] X, double[] W) Nodes(int n)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(n, out var hit)) return hit;
            var x = new double[n];
            var w = new double[n];
            for (int i = 0; i < n; i++)
            {
                double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), pp = 0;
                for (int it = 0; it < 100; it++)
                {
                    double p0 = 1, p1 = 0;
                    for (int j = 0; j < n; j++) { double p2 = p1; p1 = p0; p0 = ((2 * j + 1) * z * p1 - j * p2) / (j + 1); }
                    pp = n * (z * p0 - p1) / (z * z - 1);
                    double dz = p0 / pp;
                    z -= dz;
                    if (Math.Abs(dz) < 1e-16) break;
                }
                x[i] = z; w[i] = 2.0 / ((1 - z * z) * pp * pp);
            }
            return Cache[n] = (x, w);
        }
    }
}

/// <summary>The six inner integrals, moments measured FROM the observation point (CoresXY's convention).</summary>
internal readonly record struct In6(double I, double IU, double IV, double L, double LU, double LV)
{
    public static In6 operator +(In6 a, In6 b) => new(a.I + b.I, a.IU + b.IU, a.IV + b.IV, a.L + b.L, a.LU + b.LU, a.LV + b.LV);
    public static In6 operator *(double s, In6 a) => new(s * a.I, s * a.IU, s * a.IV, s * a.L, s * a.LU, s * a.LV);
}

internal readonly record struct Q4(double SInv, double VInv, double SLog, double VLog);

internal enum Panels { Cheb, Geo }

internal readonly record struct Rule(Panels Kind, int P, int N)
{
    public override string ToString() => Kind == Panels.Cheb ? $"cheb{P}×n{N}" : $"geo{P}×n{N}";
    public int PanelsPerAxis => Kind == Panels.Cheb ? P : 2 * P + 2;
    public int Points => PanelsPerAxis * PanelsPerAxis * N * N;
    public double[] Edges() => Kind == Panels.Cheb ? Quad.ChebEdges(P) : Quad.GeoEdges(P);
}

internal static class Quad
{
    public static double[] ChebEdges(int p)
    {
        var t = new double[p + 1];
        for (int k = 0; k <= p; k++) t[k] = 0.5 * (1.0 - Math.Cos(Math.PI * k / p));
        t[0] = 0; t[p] = 1;
        return t;
    }

    public static double[] GeoEdges(int levels)
    {
        const double shrink = 0.25;
        var e = new List<double> { 0.0 };
        for (int k = levels; k >= 1; k--) e.Add(0.5 * Math.Pow(shrink, k));
        e.Add(0.5);
        for (int k = 1; k <= levels; k++) e.Add(1.0 - 0.5 * Math.Pow(shrink, k));
        e.Add(1.0);
        return [.. e];
    }

    /// <summary>Outer nodes over a half's element: the bilinear map of the unit square onto a quadrilateral, a
    /// triangle being the quadrilateral with its collapse vertex repeated (PlanarFill.OuterNodes' strip path).</summary>
    public static List<(double X, double Y, double W)> Outer(Half h, Rule rule)
    {
        var r = h.E.Ring;
        P[] q;
        if (h.E.IsTri)
        {
            int c = h.Collapse;
            q = [r[(c + 1) % 3], r[(c + 2) % 3], r[c], r[c]];
        }
        else q = r;
        var t = rule.Edges();
        var (gx, gw) = Gl.Nodes(rule.N);
        var list = new List<(double, double, double)>(rule.Points);
        for (int px = 0; px + 1 < t.Length; px++)
            for (int py = 0; py + 1 < t.Length; py++)
                for (int i = 0; i < rule.N; i++)
                    for (int j = 0; j < rule.N; j++)
                    {
                        double xi = t[px] + 0.5 * (t[px + 1] - t[px]) * (1 + gx[i]);
                        double et = t[py] + 0.5 * (t[py + 1] - t[py]) * (1 + gx[j]);
                        double jw = 0.25 * (t[px + 1] - t[px]) * (t[py + 1] - t[py]) * gw[i] * gw[j];
                        double n0 = (1 - xi) * (1 - et), n1 = xi * (1 - et), n2 = xi * et, n3 = (1 - xi) * et;
                        double x = n0 * q[0].X + n1 * q[1].X + n2 * q[2].X + n3 * q[3].X;
                        double y = n0 * q[0].Y + n1 * q[1].Y + n2 * q[2].Y + n3 * q[3].Y;
                        double dxu = (1 - et) * (q[1].X - q[0].X) + et * (q[2].X - q[3].X);
                        double dyu = (1 - et) * (q[1].Y - q[0].Y) + et * (q[2].Y - q[3].Y);
                        double dxv = (1 - xi) * (q[3].X - q[0].X) + xi * (q[2].X - q[1].X);
                        double dyv = (1 - xi) * (q[3].Y - q[0].Y) + xi * (q[2].Y - q[1].Y);
                        double jac = Math.Abs(dxu * dyv - dyu * dxv);
                        if (jac == 0) continue;
                        list.Add((x, y, jw * jac));
                    }
        return list;
    }

    // ── the candidate inner: production closed form ──────────────────────────────────────────────────────────
    public static In6 InnerClosed(Elem c, double x, double y)
    {
        var k = PolygonIntegrals.CoresXY(c.Em, x, y, wantRadius: false);
        return new In6(k.Inverse, k.InverseU, k.InverseV, k.Log, k.LogU, k.LogV);
    }

    /// <summary>The production RECTANGLE inner (RectangleIntegrals), for an axis-aligned element only — used for the
    /// cost baseline, and checked equal to CoresXY.</summary>
    public static In6 InnerRect(Elem c, double x, double y)
    {
        var (bx0, bx1, by0, by1) = c.Box;
        double x1 = bx0 - x, x2 = bx1 - x, y1 = by0 - y, y2 = by1 - y;
        return new In6(RectangleIntegrals.Inverse(x1, x2, y1, y2), RectangleIntegrals.InverseMomentU(x1, x2, y1, y2),
                       RectangleIntegrals.InverseMomentV(x1, x2, y1, y2), RectangleIntegrals.Log(x1, x2, y1, y2),
                       RectangleIntegrals.LogMomentU(x1, x2, y1, y2), RectangleIntegrals.LogMomentV(x1, x2, y1, y2));
    }

    // ── the reference inner: no closed form, no edge reduction ───────────────────────────────────────────────
    public static In6 InnerRef(Elem c, double ox, double oy, int nY, int nX)
    {
        var ys = c.Ring.Select(p => p.Y - oy).Distinct().ToList();
        double lo = ys.Min(), hi = ys.Max();
        if (lo < 0 && hi > 0) ys.Add(0.0);
        ys.Sort();
        var sum = new In6();
        var (gx, gw) = Gl.Nodes(nY);
        for (int k = 0; k + 1 < ys.Count; k++)
        {
            double a = ys[k], b = ys[k + 1];
            if (!(b - a > 1e-14 * c.Diam)) continue;
            foreach (var (pa, pb) in Graded(a, b))
            {
                double h = 0.5 * (pb - pa), m = 0.5 * (pa + pb);
                for (int i = 0; i < nY; i++)
                {
                    double dy = m + h * gx[i];
                    var (x0, x1) = XRange(c.Ring, oy + dy);
                    if (!(x1 > x0)) continue;
                    sum += (gw[i] * h) * XLine(ox, dy, x0, x1, nX);
                }
            }
        }
        return sum;
    }

    /// <summary>Panels on [a, b] graded geometrically toward the endpoint nearer y = 0 (the observation point's
    /// own y), down to a tenth of that endpoint's distance — or to 1e-13 of the span when it is zero.</summary>
    private static IEnumerable<(double, double)> Graded(double a, double b)
    {
        double span = b - a;
        bool towardA = Math.Abs(a) <= Math.Abs(b);
        double dist = Math.Min(Math.Abs(a), Math.Abs(b));
        if (dist >= span) { double mid = 0.5 * (a + b); yield return (a, mid); yield return (mid, b); yield break; }
        double floor = Math.Max(0.1 * dist, 1e-13 * span);
        const double q = 0.15;
        var cuts = new List<double>();
        for (double s = span * q; s > floor; s *= q) cuts.Add(s);
        cuts.Reverse();                                       // ascending distance from the graded end
        double prev = 0;
        foreach (var s in cuts)
        {
            yield return towardA ? (a + prev, a + s) : (b - s, b - prev);
            prev = s;
        }
        yield return towardA ? (a + prev, b) : (a, b - prev);
    }

    private static In6 XLine(double ox, double dy, double x0, double x1, int nX)
    {
        double d = Math.Abs(dy);
        if (!(d > 0)) return new In6();
        double w0 = Math.Asinh((x0 - ox) / d), w1 = Math.Asinh((x1 - ox) / d);
        int panels = Math.Max(2, (int)Math.Ceiling((w1 - w0) / 1.0));
        var (gx, gw) = Gl.Nodes(nX);
        double i0 = 0, iu = 0, iv = 0, l0 = 0, lu = 0, lv = 0;
        for (int p = 0; p < panels; p++)
        {
            double pa = w0 + (w1 - w0) * p / panels, pb = w0 + (w1 - w0) * (p + 1) / panels;
            double h = 0.5 * (pb - pa), m = 0.5 * (pa + pb);
            for (int j = 0; j < nX; j++)
            {
                double w = m + h * gx[j];
                double sh = Math.Sinh(w), ch = Math.Cosh(w);
                double u = d * sh, rho = d * ch, jac = d * ch;  // dx = jac dw;  dx/ρ = dw
                double wt = gw[j] * h;
                double lnr = Math.Log(rho) * jac;
                i0 += wt; iu += wt * u; iv += wt * dy;
                l0 += wt * lnr; lu += wt * u * lnr; lv += wt * dy * lnr;
            }
        }
        return new In6(i0, iu, iv, l0, lu, lv);
    }

    private static (double, double) XRange(P[] ring, double y)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        for (int i = 0, n = ring.Length, j = n - 1; i < n; j = i++)
        {
            double ay = ring[j].Y, by = ring[i].Y;
            if (ay > y == by > y) continue;
            double t = (y - ay) / (by - ay);
            double x = ring[j].X + t * (ring[i].X - ring[j].X);
            lo = Math.Min(lo, x); hi = Math.Max(hi, x);
        }
        return (lo, hi);
    }

    // ── assembling the pair ─────────────────────────────────────────────────────────────────────────────────
    public static Q4 Accumulate(Half a, Half c, double x, double y, double w, In6 k)
    {
        var (fx, fy) = a.F(x, y);
        // ∫_c f_c(r′) K = M_c·(r·I + (IU, IV)) + b_c·I
        double gxi = c.M00 * (x * k.I + k.IU) + c.M01 * (y * k.I + k.IV) + c.Bx * k.I;
        double gyi = c.M10 * (x * k.I + k.IU) + c.M11 * (y * k.I + k.IV) + c.By * k.I;
        double gxl = c.M00 * (x * k.L + k.LU) + c.M01 * (y * k.L + k.LV) + c.Bx * k.L;
        double gyl = c.M10 * (x * k.L + k.LU) + c.M11 * (y * k.L + k.LV) + c.By * k.L;
        return new Q4(w * k.I, w * (fx * gxi + fy * gyi), w * k.L, w * (fx * gxl + fy * gyl));
    }

    public static Q4 Add(Q4 a, Q4 b) => new(a.SInv + b.SInv, a.VInv + b.VInv, a.SLog + b.SLog, a.VLog + b.VLog);

    public static Q4 Candidate(Half a, Half c, Rule rule, Func<Elem, double, double, In6>? inner = null)
    {
        inner ??= InnerClosed;
        var q = new Q4();
        foreach (var (x, y, w) in Outer(a, rule)) q = Add(q, Accumulate(a, c, x, y, w, inner(c.E, x, y)));
        return q;
    }

    public static Q4 Reference(Half a, Half c, int levels, int nOuter, int nY, int nX)
    {
        var nodes = Outer(a, new Rule(Panels.Geo, levels, nOuter));
        var parts = new Q4[nodes.Count];
        Parallel.For(0, nodes.Count, i =>
        {
            var (x, y, w) = nodes[i];
            parts[i] = Accumulate(a, c, x, y, w, InnerRef(c.E, x, y, nY, nX));
        });
        var q = new Q4();
        foreach (var p in parts) q = Add(q, p);   // sequential, fixed order
        return q;
    }

    /// <summary>The four errors, each on a scale it can be read at (see the header of Spike.Run).</summary>
    public static double[] Errors(Q4 got, Q4 want, Half a, Half c)
    {
        double aa = a.E.Area, ac = c.E.Area, g = Math.Sqrt(aa * ac);
        double vScale = Math.Abs(want.SInv) / g;
        return
        [
            Math.Abs(got.SInv - want.SInv) / Math.Abs(want.SInv),
            Math.Abs(got.VInv - want.VInv) / Math.Max(Math.Abs(want.VInv), 0.1 * vScale),
            Math.Abs(got.SLog - want.SLog) / (aa * ac),
            Math.Abs(got.VLog - want.VLog) / g,
        ];
    }
}

internal sealed record Row(string Name, string Class, Half A, Half C);

internal static class Spike
{
    private const double H = 50e-6;
    private static readonly StringBuilder Md = new();

    private static void Say(string s) { Console.WriteLine(s); Md.AppendLine(s); }

    public static int Run(string[] args)
    {
        bool quick = args.Contains("quick");
        if (args.Contains("remainder"))
        {
            Remainder(quick);
            string od = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault() ?? ".";
            Directory.CreateDirectory(od);
            File.WriteAllText(Path.Combine(od, "pcm1-remainder.md"), Md.ToString());
            return 0;
        }
        if (args.Contains("dump"))
        {
            // PCM-4 G2 — the reference values of every certified row (the 10° slivers are not: T0), written as fixed
            // data for the engine's own test. Nothing here calls the engine.
            var all = BuildRows();
            var outRows = new string[all.Count];
            Parallel.For(0, all.Count, i =>
            {
                var r = all[i];
                if (r.Name.Contains("10°")) return;
                var q = Quad.Reference(r.A, r.C, 4, 10, 16, 16);
                outRows[i] = $"[\"{r.Name}\"] = ({q.SInv:R}, {q.VInv:R}, {q.SLog:R}, {q.VLog:R}),";
            });
            foreach (var line in outRows) if (line is not null) Console.WriteLine(line);
            return 0;
        }
        string outDir = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault() ?? ".";
        Directory.CreateDirectory(outDir);

        // Reference rule: chosen by T0 below. (levels, outer nodes, inner y nodes, inner x nodes)
        var refRule = quick ? (3, 8, 12, 12) : (4, 10, 16, 16);
        var refFine = quick ? (4, 10, 16, 16) : (5, 12, 20, 20);

        var rows = BuildRows();

        Say("## PCM-1 spike output");
        Say("");
        Say($"Element size h = {H * 1e6:F0} µm. Reference rule (levels, outer, innerY, innerX) = {refRule}; T0 check against {refFine}.");
        Say("");

        // ── the basis check: unit flux across the shared edge, zero elsewhere ───────────────────────────────
        Say("### Basis check (∫ f·n̂ dℓ per edge)");
        Say("");
        double worstOther = 0, worstShared = 0;
        foreach (var r in rows)
            foreach (var h in new[] { r.A, r.C })
            {
                var fl = h.EdgeFluxes();
                var mags = fl.Select(Math.Abs).OrderByDescending(v => v).ToArray();
                worstShared = Math.Max(worstShared, Math.Abs(mags[0] - 1));
                worstOther = Math.Max(worstOther, mags.Skip(1).Max());
            }
        Say($"Over every half in every row: |flux − 1| on the shared edge ≤ {worstShared:E1}, |flux| on the others ≤ {worstOther:E1}.");
        Say("");

        // ── T0: the reference converges on its own ──────────────────────────────────────────────────────────
        Say("### T0 — reference self-convergence");
        Say("");
        Say("| Row | ΔS 1/ρ | ΔV 1/ρ | ΔS ln | ΔV ln |");
        Say("|---|---|---|---|---|");
        foreach (var name in new[] { "rect 0° self", "tri self", "tri edge", "tri vertex", "rect–tri edge (rect outer)", "needle 10° self" })
        {
            var r = rows.First(x => x.Name == name);
            var a = Quad.Reference(r.A, r.C, refRule.Item1, refRule.Item2, refRule.Item3, refRule.Item4);
            var b = Quad.Reference(r.A, r.C, refFine.Item1, refFine.Item2, refFine.Item3, refFine.Item4);
            var e = Quad.Errors(a, b, r.A, r.C);
            Say($"| {name} | {e[0]:E1} | {e[1]:E1} | {e[2]:E1} | {e[3]:E1} |");
        }
        Say("");

        // ── the ladder ──────────────────────────────────────────────────────────────────────────────────────
        var rules = new List<Rule>();
        foreach (int p in new[] { 1, 2, 3, 4, 6 }) foreach (int n in new[] { 3, 5, 8, 10, 14 }) rules.Add(new(Panels.Cheb, p, n));
        foreach (int l in new[] { 1, 2, 3 }) foreach (int n in new[] { 4, 6, 8 }) rules.Add(new(Panels.Geo, l, n));

        var csv = new StringBuilder("row,class,rule,points,eSinv,eVinv,eSlog,eVlog,max\n");
        var results = new List<(Row Row, Q4 Ref, Dictionary<Rule, double[]> Err)>();
        var sw = Stopwatch.StartNew();
        foreach (var r in rows)
        {
            var want = Quad.Reference(r.A, r.C, refRule.Item1, refRule.Item2, refRule.Item3, refRule.Item4);
            var errs = new Dictionary<Rule, double[]>();
            foreach (var rule in rules)
            {
                var e = Quad.Errors(Quad.Candidate(r.A, r.C, rule), want, r.A, r.C);
                errs[rule] = e;
                csv.AppendLine($"{r.Name},{r.Class},{rule},{rule.Points},{e[0]:E3},{e[1]:E3},{e[2]:E3},{e[3]:E3},{e.Max():E3}");
            }
            results.Add((r, want, errs));
            Console.Error.WriteLine($"  {r.Name,-40} done ({sw.Elapsed.TotalSeconds:F0} s)");
        }
        File.WriteAllText(Path.Combine(outDir, "pcm1-ladder.csv"), csv.ToString());

        // The production rule each row would get today (PlanarFill.RuleFor on the element's centroid and diameter).
        static Rule Shipped(Row r)
        {
            double d = (r.A.E.Centroid - r.C.E.Centroid).Len;
            double tau = d / Math.Max(r.A.E.Diam, r.C.E.Diam);
            if (ReferenceEquals(r.A.E, r.C.E) || d < 1e-15) return new(Panels.Cheb, 4, 10);
            if (tau < 1.6) return new(Panels.Cheb, 3, 10);
            if (tau < 4.0) return new(Panels.Cheb, 1, 5);
            return new(Panels.Cheb, 1, 3);
        }

        Say("### The ladder: today's rule, and the cheapest rule reaching each bar");
        Say("");
        Say("Error = max of the four (S and V, for 1/ρ and ln ρ). `shipped` is the rule `PlanarFill.RuleFor` gives the pair today " +
            "(self cheb4×n10, touch cheb3×n10, mid cheb1×n5, far cheb1×n3). The `rect bar` is the error the axis-aligned " +
            "rectangle row of the same class reaches under its own shipped rule.");
        Say("");
        Say("| Row | Class | shipped rule | err at shipped | rect bar | cheapest ≤ rect bar | cheapest ≤ 1e-6 | cheapest ≤ 5e-6 |");
        Say("|---|---|---|---|---|---|---|---|");
        var rectBar = new Dictionary<string, double>();
        foreach (var (r, _, errs) in results.Where(x => x.Row.Name.StartsWith("rect 0°")))
            rectBar[r.Class] = errs[Shipped(r)].Max();
        foreach (var (r, _, errs) in results)
        {
            var shipped = Shipped(r);
            double es = errs[shipped].Max();
            double bar = rectBar.TryGetValue(r.Class, out var b0) ? b0 : double.NaN;
            string Cheapest(double tol) =>
                errs.Where(kv => kv.Value.Max() <= tol).OrderBy(kv => kv.Key.Points).ThenBy(kv => kv.Value.Max())
                    .Select(kv => $"{kv.Key} ({kv.Key.Points} pts, {kv.Value.Max():E1})").FirstOrDefault() ?? "none";
            Say($"| {r.Name} | {r.Class} | {shipped} | {es:E1} | {bar:E1} | {(double.IsNaN(bar) ? "—" : Cheapest(Math.Max(bar, 1e-12)))} | {Cheapest(1e-6)} | {Cheapest(5e-6)} |");
        }
        Say("");

        // ── which quantity limits each touching row at its shipped rule ───────────────────────────────────────
        Say("### The four errors at the shipped rule, touching rows");
        Say("");
        Say("| Row | S 1/ρ | V 1/ρ | S ln | V ln |");
        Say("|---|---|---|---|---|");
        foreach (var (r, _, errs) in results.Where(x => x.Row.Class is "self" or "edge" or "vertex"))
        {
            var e = errs[Shipped(r)];
            Say($"| {r.Name} | {e[0]:E1} | {e[1]:E1} | {e[2]:E1} | {e[3]:E1} |");
        }
        Say("");

        Cost(rows);
        Remainder(quick);

        File.WriteAllText(Path.Combine(outDir, "pcm1-report.md"), Md.ToString());
        Console.Error.WriteLine($"wrote {Path.GetFullPath(outDir)}/pcm1-report.md and pcm1-ladder.csv");
        return 0;
    }

    // ── the fixtures ──────────────────────────────────────────────────────────────────────────────────────────
    private static List<Row> BuildRows()
    {
        var rows = new List<Row>();
        P O(double x, double y) => new(x * H, y * H);

        // A generic acute triangle: no symmetry for a rule to be lucky on.
        P ta = O(0, 0), tb = O(1, 0), tc = O(0.3, 0.9);
        var T = new Elem(ta, tb, tc);
        // The basis on edge B–C: T+ free vertex A, T− its mirror.
        P tm = Mirror(ta, tb, tc);
        var Tm = new Elem(tb, tm, tc);
        rows.Add(new("tri self", "self", Half.Tri(T, ta), Half.Tri(T, ta)));
        rows.Add(new("tri edge", "edge", Half.Tri(T, ta), Half.Tri(Tm, tm, -1)));
        rows.Add(new("tri edge (reversed roles)", "edge", Half.Tri(Tm, tm, -1), Half.Tri(T, ta)));
        var Tv = new Elem(ta, O(-1, 0), O(-0.3, -0.9));
        rows.Add(new("tri vertex", "vertex", Half.Tri(T, ta), Half.Tri(Tv, O(-1, 0))));
        var tvB = Half.Tri(T, ta); tvB.Collapse = Array.IndexOf(T.Ring, tb);
        rows.Add(new("tri vertex (collapse away from the vertex)", "vertex", tvB, Half.Tri(Tv, O(-1, 0))));
        foreach (double s in new[] { 0.1, 0.5, 1, 2, 5 })
        {
            P off = O(1 + s, 0);
            var Ts = new Elem(ta + off, tb + off, tc + off);
            rows.Add(new($"tri sep {s}", "sep", Half.Tri(T, ta), Half.Tri(Ts, ta + off)));
        }

        // Rectangles at angle θ: Δ = h along the flow, W = h/2 across. θ = 0 is today's axis-aligned rooftop half.
        foreach (double deg in new[] { 0.0, 15, 30, 45 })
        {
            double th = deg * Math.PI / 180;
            P s = new(Math.Cos(th), Math.Sin(th)), t = new(-s.Y, s.X);
            double dl = H, wd = 0.5 * H;
            Elem R(P p0) => new(p0, p0 + dl * s, p0 + dl * s + wd * t, p0 + wd * t);
            P p0 = new(0, 0);
            var r0 = R(p0);
            string n = $"rect {deg:F0}°";
            rows.Add(new($"{n} self", "self", Half.Quad(r0, s, p0), Half.Quad(r0, s, p0)));
            var r1 = R(p0 + dl * s);
            P pd = p0 + dl * s + wd * t;
            rows.Add(new($"{n} vertex", "vertex", Half.Quad(r0, s, p0), Half.Quad(R(pd), s, pd)));
            rows.Add(new($"{n} edge", "edge", Half.Quad(r0, s, p0), Half.Quad(r1, s, p0 + 2 * dl * s, -1)));
            foreach (double sep in new[] { 0.1, 1, 5 })
            {
                P q0 = p0 + ((1 + sep) * dl) * s;
                rows.Add(new($"{n} sep {sep}", "sep", Half.Quad(r0, s, p0), Half.Quad(R(q0), s, q0)));
            }
        }

        // Rectangle (axis-aligned, flow +x, shared face x = 0) against a triangle beyond that face.
        {
            var rect = new Elem(O(-1, 0), O(0, 0), O(0, 1), O(-1, 1));
            var rh = Half.Quad(rect, new P(1, 0), O(-1, 0));
            P free = O(0.8, 0.4);
            var tri = new Elem(O(0, 0), free, O(0, 1));
            var th = Half.Tri(tri, free, -1);
            rows.Add(new("rect–tri edge (rect outer)", "edge", rh, th));
            rows.Add(new("rect–tri edge (tri outer)", "edge", th, rh));
            foreach (double s in new[] { 0.1, 1 })
            {
                P off = O(s, 0);
                var ts = new Elem(O(0, 0) + off, free + off, O(0, 1) + off);
                var tsh = Half.Tri(ts, free + off, -1);
                rows.Add(new($"rect–tri sep {s} (rect outer)", "sep", rh, tsh));
                rows.Add(new($"rect–tri sep {s} (tri outer)", "sep", tsh, rh));
            }
        }

        // PMS-4's step: the rectangle's face split into k segments, one triangle per segment; the rectangle half
        // of the basis on segment i is the strip of the rectangle that segment spans.
        foreach (int k in new[] { 2, 3 })
        {
            var strips = new List<Half>();
            var tris = new List<Half>();
            for (int i = 0; i < k; i++)
            {
                double y0 = (double)i / k, y1 = (double)(i + 1) / k;
                var st = new Elem(O(-1, y0), O(0, y0), O(0, y1), O(-1, y1));
                strips.Add(Half.Quad(st, new P(1, 0), O(-1, y0)));
                P free = O(0.6, 0.5 * (y0 + y1));
                tris.Add(Half.Tri(new Elem(O(0, y0), free, O(0, y1)), free, -1));
            }
            rows.Add(new($"step {k}: strip1–tri1", "edge", strips[0], tris[0]));
            rows.Add(new($"step {k}: tri1–strip1", "edge", tris[0], strips[0]));
            rows.Add(new($"step {k}: tri1–tri2", "vertex", tris[0], tris[1]));
            rows.Add(new($"step {k}: strip1–tri2", "vertex", strips[0], tris[1]));
            rows.Add(new($"step {k}: tri2–strip1", "vertex", tris[1], strips[0]));
        }

        // Slivers. Needle: one angle θ (isosceles, long legs h). Cap: two angles θ, one obtuse.
        foreach (double deg in new[] { 10.0, 20, 30 })
        {
            double th = deg * Math.PI / 180;
            P a = O(0, 0), b = O(Math.Cos(th / 2), -Math.Sin(th / 2)), c = O(Math.Cos(th / 2), Math.Sin(th / 2));
            var needle = new Elem(a, b, c);
            rows.Add(new($"needle {deg:F0}° self", "self", Half.Tri(needle, a), Half.Tri(needle, a)));
            P m = Mirror(b, a, c);                              // across the long leg a–c
            var nm = new Elem(a, c, m);
            rows.Add(new($"needle {deg:F0}° edge (long leg)", "edge", Half.Tri(needle, b), Half.Tri(nm, m, -1)));

            P ca = O(0, 0), cb = O(1, 0), cc = O(0.5, 0.5 * Math.Tan(th));
            var cap = new Elem(ca, cb, cc);
            rows.Add(new($"cap {deg:F0}° self", "self", Half.Tri(cap, cc), Half.Tri(cap, cc)));
            P cm = Mirror(cc, ca, cb);                          // across the base
            var capm = new Elem(ca, cm, cb);
            rows.Add(new($"cap {deg:F0}° edge (base)", "edge", Half.Tri(cap, cc), Half.Tri(capm, cm, -1)));
        }
        // A separated pair's class is the production rule's own: centroid distance ÷ the larger diameter.
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Class != "sep") continue;
            double tau = (rows[i].A.E.Centroid - rows[i].C.E.Centroid).Len / Math.Max(rows[i].A.E.Diam, rows[i].C.E.Diam);
            rows[i] = rows[i] with { Class = tau < 1.6 ? "near" : tau < 4 ? "mid" : "far" };
        }
        return rows;
    }

    /// <summary>p reflected in the line through u and v.</summary>
    private static P Mirror(P p, P u, P v)
    {
        P d = v - u;
        double t = (p - u).Dot(d) / d.Dot(d);
        P foot = u + t * d;
        return foot + (foot - p);
    }

    // ── cost ──────────────────────────────────────────────────────────────────────────────────────────────────
    private static void Cost(List<Row> rows)
    {
        Say("### Cost per pair (candidate path, single thread, mean of many)");
        Say("");
        Say("Inner by `RectangleIntegrals` for the axis-aligned rectangle (today's path) and by `PolygonIntegrals.CoresXY` for every other shape.");
        Say("");
        Say("| Row | rule | points | µs / pair | ÷ rect 0° same class |");
        Say("|---|---|---|---|---|");
        var baseline = new Dictionary<string, double>();
        foreach (var (name, rule) in new (string, Rule)[]
                 {
                     ("rect 0° self", new(Panels.Cheb, 4, 10)), ("rect 0° edge", new(Panels.Cheb, 3, 10)),
                     ("rect 0° sep 1", new(Panels.Cheb, 1, 5)), ("rect 0° sep 5", new(Panels.Cheb, 1, 3)),
                     ("tri self", new(Panels.Cheb, 4, 10)), ("tri edge", new(Panels.Cheb, 3, 10)),
                     ("tri sep 2", new(Panels.Cheb, 1, 5)), ("tri sep 5", new(Panels.Cheb, 1, 3)),
                     ("rect 45° self", new(Panels.Cheb, 4, 10)), ("rect 45° edge", new(Panels.Cheb, 3, 10)),
                 })
        {
            var r = rows.First(x => x.Name == name);
            bool axis = name.StartsWith("rect 0°");
            Func<Elem, double, double, In6> inner = axis ? Quad.InnerRect : Quad.InnerClosed;
            // check the two inner paths agree on the axis-aligned rectangle before timing either
            if (axis)
            {
                var e = Quad.Errors(Quad.Candidate(r.A, r.C, rule, Quad.InnerRect), Quad.Candidate(r.A, r.C, rule), r.A, r.C);
                if (e.Max() > 1e-10) Say($"(warning: RectangleIntegrals and CoresXY differ by {e.Max():E1} on {name})");
            }
            int reps = Math.Max(20, 400_000 / rule.Points);
            for (int i = 0; i < 5; i++) Quad.Candidate(r.A, r.C, rule, inner);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < reps; i++) Quad.Candidate(r.A, r.C, rule, inner);
            double us = sw.Elapsed.TotalMicroseconds / reps;
            if (axis) baseline[r.Class] = us;
            string ratio = baseline.TryGetValue(r.Class, out var b) && !axis ? $"{us / b:F2}×" : "—";
            Say($"| {name} | {rule} | {rule.Points} | {us:F1} | {ratio} |");
        }
        Say("");
        Say("Timing includes building the outer node list per call (as the four-call path does); it is a ratio, not a production number.");
        Say("");
    }

    // ── the smooth remainder on a triangle ────────────────────────────────────────────────────────────────────
    private static void Remainder(bool quick)
    {
        const double h = 20e-6, f = 20e9;
        var terms = PlanarKernelTerms.FromDcim(Dcim.Fit(new SpectralGreens(GroundedSlab.GaAsStarter, f), GreensKernel.ScalarPotential));
        Say($"### Smooth remainder, GaAs starter G_q at {f / 1e9:F0} GHz, triangles of {h * 1e6:F0} µm");
        Say("");
        Say("Product rule n×n on both elements (cheb1, the shipped remainder shape: near 8, mid 4, far 2) against cheb2×n24 on both.");
        Say("");
        Say("| Pair | n = 2 | n = 3 | n = 4 | n = 8 | reference moves (cheb2→cheb4, n24) |");
        Say("|---|---|---|---|---|---|");
        P O(double x, double y) => new(x * h, y * h);
        var T = new Elem(O(0, 0), O(1, 0), O(0.3, 0.9));
        var Rr = new Elem(O(0, 0), O(1, 0), O(1, 0.5), O(0, 0.5));
        foreach (var (name, off, rect) in new[] { ("tri self", 0.0, false), ("tri sep 0.5", 1.5, false), ("tri sep 5", 6.0, false),
                                                  ("rect self (today's shape)", 0.0, true), ("rect sep 0.5", 1.5, true) })
        {
            var baseE = rect ? Rr : T;
            var Ts = new Elem(baseE.Ring.Select(p => p + O(off, 0)).ToArray());
            var a = rect ? Half.Quad(Rr, new P(1, 0), O(0, 0)) : Half.Tri(T, O(0, 0));
            var c = rect ? Half.Quad(Ts, new P(1, 0), O(off, 0)) : Half.Tri(Ts, O(off, 0));
            Complex Pair(Rule rule)
            {
                var oa = Quad.Outer(a, rule);
                var oc = Quad.Outer(c, rule);
                var parts = new Complex[oa.Count];
                Parallel.For(0, oa.Count, i =>
                {
                    var (x, y, w) = oa[i];
                    Complex s = 0;
                    foreach (var (xp, yp, wp) in oc) s += wp * terms.Remainder(Math.Sqrt((x - xp) * (x - xp) + (y - yp) * (y - yp)));
                    parts[i] = w * s;
                });
                Complex t = 0;
                foreach (var p in parts) t += p;
                return t;
            }
            var want = Pair(new Rule(Panels.Cheb, quick ? 1 : 2, quick ? 16 : 24));
            var finer = Pair(new Rule(Panels.Cheb, quick ? 2 : 4, quick ? 16 : 24));
            var cells = new[] { 2, 3, 4, 8 }.Select(n => (Pair(new Rule(Panels.Cheb, 1, n)) - want).Magnitude / want.Magnitude);
            Say($"| {name} | {string.Join(" | ", cells.Select(e => e.ToString("E1")))} | {(finer - want).Magnitude / want.Magnitude:E1} |");
        }
        Say("");
    }
}

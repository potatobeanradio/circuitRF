// BST-12 Part A — a SPIKE: a vertical basis's vector term against a horizontal half, by the divergence theorem over its foot.
//
// The vector term of a vertical basis v (current uniform over its foot, 1/A_v) against a horizontal half h is
//     j·(1/A_v)·∫_v ∫_h dG(ρ)·f_h(r′)·(r − r′)/ρ dS′ dS,
// with dG the z-averaged mixed derivative. dG(ρ)(r − r′)/ρ is ∇_r G_m(|r − r′|), G_m(ρ) = ∫₀^ρ dG, so by the divergence
// theorem over the foot
//     ∫_v ∇_r G_m dS = ∮_∂v G_m n̂ dl,
// and the term is j·(1/A_v)·∫_h f_h(r′)·∮_∂v G_m(|r − r′|) n̂(r) dl dS′. dG is bounded at ρ → 0 but its DIRECTION jumps
// there, so on a foot and a half that touch or overlap the area form's integrand is discontinuous on the whole set r = r′
// and a product rule converges slowly. G_m is continuous; the line integral is split at r′'s projection onto each side
// and graded toward it. G_m comes from dG by integrating a piecewise Chebyshev fit exactly (MixedPotentialTable).

using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>BST-12 spike — G_m(ρ) = ∫₀^ρ dG(s) ds, from a piecewise Chebyshev fit of dG integrated exactly.</summary>
internal sealed class MixedPotentialTable
{
    private const int N = 16;
    private const double Tol = 1e-12;
    private const int PiecesPerDecade = 4;
    private const int MaxDepth = 12;

    private readonly double[] _lo, _hi;
    private readonly Complex[] _cum;        // G_m at each piece's low end
    private readonly Complex[] _a;          // per piece, N + 1 antiderivative coefficients (B₀ first)
    private readonly Func<double, Complex> _dG;
    private readonly Complex _dGMin;
    public double RhoMin { get; }
    public double RhoMax { get; }
    public int Pieces => _lo.Length;
    /// <summary>G_m at the table's far end, which the fan form subtracts so a far node contributes nothing.</summary>
    public Complex Far => _cum[^1] + Piece(_lo.Length - 1, 1.0);

    private MixedPotentialTable(double[] lo, double[] hi, Complex[] cum, Complex[] a, Func<double, Complex> dG,
                                double rmin, double rmax, Complex dGMin)
    {
        _lo = lo; _hi = hi; _cum = cum; _a = a; _dG = dG; RhoMin = rmin; RhoMax = rmax; _dGMin = dGMin;
    }

    public static MixedPotentialTable Build(Func<double, Complex> dG, double rmin, double rmax)
    {
        var lo = new List<double>(); var hi = new List<double>(); var coef = new List<Complex>();
        var theta = new double[N];
        for (int k = 0; k < N; k++) theta[k] = Math.PI * (k + 0.5) / N;
        void Fit(double a, double b, int depth)
        {
            var f = new Complex[N];
            double big = 0;
            for (int k = 0; k < N; k++)
            {
                f[k] = dG(0.5 * (a + b) + 0.5 * (b - a) * Math.Cos(theta[k]));
                big = Math.Max(big, f[k].Magnitude);
            }
            var c = new Complex[N + 2];
            for (int j = 0; j < N; j++)
            {
                Complex s = Complex.Zero;
                for (int k = 0; k < N; k++) s += f[k] * Math.Cos(j * theta[k]);
                c[j] = 2.0 / N * s;
            }
            if (depth < MaxDepth && c[N - 1].Magnitude + c[N - 2].Magnitude > Tol * Math.Max(big, 1e-300))
            {
                double m = 0.5 * (a + b);
                Fit(a, m, depth + 1); Fit(m, b, depth + 1);
                return;
            }
            // f = c₀/2 + Σ c_j T_j; ∫₋₁^x f = B₀ + Σ_{j=1}^{N} A_j T_j(x), A_j = (c_{j−1} − c_{j+1})/(2j) (c₀ counted whole in A₁)
            var A = new Complex[N + 1];
            for (int j = 1; j <= N; j++) A[j] = (c[j - 1] - c[j + 1]) / (2.0 * j);
            Complex b0 = Complex.Zero;
            for (int j = 1; j <= N; j++) b0 -= (j % 2 == 0 ? 1 : -1) * A[j];
            A[0] = b0;
            double sc = 0.5 * (b - a);
            for (int j = 0; j <= N; j++) A[j] *= sc;
            lo.Add(a); hi.Add(b); coef.AddRange(A);
        }
        double decades = Math.Log10(rmax / rmin);
        int pieces = Math.Max(1, (int)Math.Ceiling(decades * PiecesPerDecade));
        for (int p = 0; p < pieces; p++)
            Fit(rmin * Math.Pow(rmax / rmin, (double)p / pieces), rmin * Math.Pow(rmax / rmin, (double)(p + 1) / pieces), 0);
        var dGMin = dG(rmin);
        var cum = new Complex[lo.Count];
        Complex run = dGMin * rmin;                       // ∫₀^rmin dG, dG bounded and flat there
        var arr = coef.ToArray();
        for (int p = 0; p < lo.Count; p++)
        {
            cum[p] = run;
            Complex end = Complex.Zero;
            for (int j = 0; j <= N; j++) end += arr[p * (N + 1) + j];       // T_j(1) = 1
            run += end;
        }
        return new MixedPotentialTable([.. lo], [.. hi], cum, arr, dG, rmin, rmax, dGMin);
    }

    public Complex At(double rho)
    {
        if (rho <= RhoMin) return _dGMin * rho;
        if (rho >= RhoMax)
        {
            int last = _lo.Length - 1;
            Complex v = _cum[last] + Piece(last, 1.0);
            var (gx, gw) = Legendre.Nodes(16);
            double h = 0.5 * (rho - RhoMax);
            for (int i = 0; i < gx.Length; i++) v += h * gw[i] * _dG(RhoMax + h * (1 + gx[i]));
            return v;
        }
        int lo = 0, hi = _lo.Length - 1;
        while (lo < hi) { int m = (lo + hi + 1) >> 1; if (_lo[m] <= rho) lo = m; else hi = m - 1; }
        double x = (2 * rho - _lo[lo] - _hi[lo]) / (_hi[lo] - _lo[lo]);
        return _cum[lo] + Piece(lo, x);
    }

    private Complex Piece(int p, double x)
    {
        // Clenshaw for Σ_{j=1}^{N} A_j T_j(x), plus B₀
        int o = p * (N + 1);
        Complex b1 = Complex.Zero, b2 = Complex.Zero;
        for (int j = N; j >= 1; j--)
        {
            var b0 = _a[o + j] + 2 * x * b1 - b2;
            b2 = b1; b1 = b0;
        }
        return _a[o] + (b1 * x - b2);
    }
}

public static partial class PlanarBandFill
{
    /// <summary>BST-12 spike — the vector term of a foot (current 1/A over <paramref name="via"/>) against one half, in the
    /// divergence form (file header), without the leading j·s_v·ℓ: the half on <paramref name="cLevels"/> geometric levels of
    /// <paramref name="cNodes"/> (−1: one Gauss panel), each side of the foot on <paramref name="edgeNodes"/> Gauss nodes per
    /// panel, graded <paramref name="edgeLevels"/> levels toward the node's projection.</summary>
    internal static Complex ViaBandHalfDivergence(PlanarBandCores.Support via, PlanarBandCores cores, in PlanarBandCores.Half h,
                                                  MixedPotentialTable gm, int cLevels, int cNodes, int edgeNodes, int edgeLevels)
    {
        var c = cores.Supports[h.Support];
        double[] cx, cy, cw;
        if (cLevels < 0) (cx, cy, cw) = c.Nodes(cNodes);
        else
        {
            var edges = GeometricEdges(cLevels);
            var list = new List<(double X, double Y, double W)>();
            foreach (var tri in Triangles(c.Ring)) list.AddRange(MapNodes(tri, edges, cNodes, via.Ox, via.Oy));
            cx = list.Select(t => t.X).ToArray(); cy = list.Select(t => t.Y).ToArray(); cw = list.Select(t => t.W).ToArray();
        }
        var ring = via.Ring;
        double signed = 0;
        for (int i = 0; i < ring.Length; i++) { var p = ring[i]; var q = ring[(i + 1) % ring.Length]; signed += p.X * q.Y - q.X * p.Y; }
        double orient = signed > 0 ? 1 : -1;
        var (gx, gw) = Legendre.Nodes(edgeNodes);
        // panel ends, as fractions of a side's half from the projection point outward
        var frac = new List<double> { 0.0 };
        for (int k = edgeLevels; k >= 1; k--) frac.Add(Math.Pow(0.25, k));
        frac.Add(1.0);
        Complex sum = Complex.Zero;
        for (int j = 0; j < cx.Length; j++)
        {
            double x = cx[j], y = cy[j];
            double u = x - c.Ox, w = y - c.Oy;
            double fx = h.F0 + h.F1 * u + h.F2 * w, fy = h.F3 + h.F4 * u + h.F5 * w;
            Complex lx = Complex.Zero, ly = Complex.Zero;
            for (int e = 0; e < ring.Length; e++)
            {
                var p = ring[e]; var q = ring[(e + 1) % ring.Length];
                double ex = q.X - p.X, ey = q.Y - p.Y, len = Math.Sqrt(ex * ex + ey * ey);
                if (len <= 0) continue;
                double tx = ex / len, ty = ey / len;
                double nx = orient * ty, ny = -orient * tx;
                double s0 = Math.Clamp((x - p.X) * tx + (y - p.Y) * ty, 0, len);
                double dist = Math.Abs((x - p.X) * ty - (y - p.Y) * tx);
                Complex li = Complex.Zero;
                foreach (var (from, to) in new[] { (s0, 0.0), (s0, len) })
                {
                    double span = Math.Abs(to - from), dir = Math.Sign(to - from);
                    if (span <= 1e-15 * len) continue;
                    // panels outward from s0: the first as long as the node's distance from the side (never under
                    // len·4^−edgeLevels·1e-3), each next ×(1 + 3·edgeLevels⁻¹)… simply ×4
                    double a = 0, step = Math.Max(dist, 1e-3 * len * Math.Pow(0.25, edgeLevels));
                    while (a < span)
                    {
                        double b = Math.Min(span, a + step);
                        if (span - b < 0.5 * step) b = span;
                        double hh = 0.5 * (b - a);
                        for (int i = 0; i < gx.Length; i++)
                        {
                            double sv = from + dir * (a + hh * (1 + gx[i]));
                            double dx = p.X + sv * tx - x, dy = p.Y + sv * ty - y;
                            li += hh * gw[i] * gm.At(Math.Sqrt(dx * dx + dy * dy));
                        }
                        a = b; step = Math.Max(step, (b - 0) * (edgeLevels > 0 ? 3.0 / edgeLevels : 3.0));
                    }
                }
                lx += nx * li; ly += ny * li;
            }
            sum += cw[j] * (fx * lx + fy * ly);
        }
        return Complex.ImaginaryOne * sum / via.Area;
    }

    /// <summary>BST-12 spike — the divergence form with the half's integral done FROM each outline node: for a node r on a
    /// side of the foot, ∫_h f(r′)·G_m(|r − r′|) dS′ is a fan of triangles (r, c_i, c_{i+1}) over the half's edges, each in
    /// polar form about r (signed), so the cone at r′ = r is a smooth factor ρ. ρ is panelled geometrically from
    /// <paramref name="rho0"/> by ×4, the fan angle split at r's projection on the edge and graded toward it. Each side of the
    /// foot is split where it meets the half's edges and at the half's vertices' projections, and graded toward them.</summary>
    internal static Complex ViaBandHalfFan(PlanarBandCores.Support via, PlanarBandCores cores, in PlanarBandCores.Half h,
                                           MixedPotentialTable gm, int sideNodes, int fanNodes, double rho0)
    {
        var c = cores.Supports[h.Support];
        var ring = via.Ring;
        double Orient(EmPoint[] rg)
        {
            double a = 0;
            for (int i = 0; i < rg.Length; i++) { var p = rg[i]; var q = rg[(i + 1) % rg.Length]; a += p.X * q.Y - q.X * p.Y; }
            return a > 0 ? 1 : -1;
        }
        double ov = Orient(ring);
        var (sx, sw) = Legendre.Nodes(sideNodes);
        var (fx, fw) = Legendre.Nodes(fanNodes);
        var hh = h;
        Complex gInf = gm.Far;

        // ∫_c f(r′)·G(|r − r′|) dS′ as a vector (x, y), r anywhere
        (Complex X, Complex Y) Inner(double rx, double ry)
        {
            Complex ix = Complex.Zero, iy = Complex.Zero;
            var cr = c.Ring;
            for (int e = 0; e < cr.Length; e++)
            {
                var a = cr[e]; var b = cr[(e + 1) % cr.Length];
                double ax = a.X - rx, ay = a.Y - ry, ex = b.X - a.X, ey = b.Y - a.Y;
                double cross = ax * ey - ay * ex;                  // twice the signed area of (r, a, b)
                double el2 = ex * ex + ey * ey;
                if (el2 <= 0) continue;
                double dline = Math.Abs(cross) / Math.Sqrt(el2);
                if (dline <= 1e-12 * Math.Sqrt(el2)) continue;     // r on this edge's line: the triangle is empty
                // t splits: the projection of r onto the edge, graded toward it
                double t0 = Math.Clamp(-(ax * ex + ay * ey) / el2, 0, 1);
                double d0 = dline / Math.Sqrt(el2);
                var tBreaks = new List<double> { 0, 1 };
                for (double g = Math.Max(d0, 1e-6); g < 1; g *= 4) { if (t0 - g > 0) tBreaks.Add(t0 - g); if (t0 + g < 1) tBreaks.Add(t0 + g); }
                if (t0 > 0 && t0 < 1) tBreaks.Add(t0);
                tBreaks.Sort();
                for (int k = 0; k + 1 < tBreaks.Count; k++)
                {
                    double ta = tBreaks[k], tb = tBreaks[k + 1];
                    if (tb - ta <= 1e-14) continue;
                    double th = 0.5 * (tb - ta);
                    for (int i = 0; i < fx.Length; i++)
                    {
                        double t = ta + th * (1 + fx[i]);
                        double dx = ax + t * ex, dy = ay + t * ey;           // r → the edge point
                        double R = Math.Sqrt(dx * dx + dy * dy);
                        // ∫₀¹ u du g(r + u·d): area element |cross|·u du dt (signed by cross)
                        Complex sxu = Complex.Zero, syu = Complex.Zero;
                        double ua = 0, ustep = Math.Min(1.0, rho0 / R);
                        while (ua < 1)
                        {
                            double ub = Math.Min(1.0, ua + ustep);
                            if (1 - ub < 0.5 * ustep) ub = 1;
                            double uh = 0.5 * (ub - ua);
                            for (int j = 0; j < fx.Length; j++)
                            {
                                double u = ua + uh * (1 + fx[j]);
                                double px = rx + u * dx, py = ry + u * dy;
                                double cu = px - c.Ox, cv = py - c.Oy;
                                double jx = hh.F0 + hh.F1 * cu + hh.F2 * cv, jy = hh.F3 + hh.F4 * cu + hh.F5 * cv;
                                Complex gg = (gm.At(u * R) - gInf) * (uh * fw[j] * u);
                                sxu += jx * gg; syu += jy * gg;
                            }
                            ua = ub; ustep = 3 * ub;
                        }
                        double wt = th * fw[i] * cross;
                        ix += wt * sxu; iy += wt * syu;
                    }
                }
            }
            double oc = Orient(c.Ring);
            return (oc * ix, oc * iy);
        }

        Complex sum = Complex.Zero;
        for (int e = 0; e < ring.Length; e++)
        {
            var p = ring[e]; var q = ring[(e + 1) % ring.Length];
            double ex = q.X - p.X, ey = q.Y - p.Y, len = Math.Sqrt(ex * ex + ey * ey);
            if (len <= 0) continue;
            double tx = ex / len, ty = ey / len;
            double nx = ov * ty, ny = -ov * tx;
            // break points: the half's vertices projected, and where the side crosses the half's edges
            var br = new List<double> { 0, len };
            foreach (var v in c.Ring) { double sv = (v.X - p.X) * tx + (v.Y - p.Y) * ty; if (sv > 0 && sv < len) br.Add(sv); }
            br.Sort();
            double grade = Math.Max(c.MinEdge, 1e-9);
            var panels = new List<(double A, double B)>();
            for (int k = 0; k + 1 < br.Count; k++)
            {
                double a = br[k], b = br[k + 1];
                if (b - a <= 1e-12 * len) continue;
                // graded toward both ends: panels of grade/4, grade, 4·grade… from each end, meeting in the middle
                double mid = 0.5 * (a + b);
                double g = Math.Min(0.25 * grade, 0.5 * (b - a));
                var left = new List<double> { a }; for (double x = a + g; x < mid; x = a + (x - a) * 4) left.Add(x);
                var right = new List<double> { b }; for (double x = b - g; x > mid; x = b - (b - x) * 4) right.Add(x);
                left.Add(mid); right.Reverse();
                var all = left.Concat(right).ToList();
                for (int m = 0; m + 1 < all.Count; m++) if (all[m + 1] - all[m] > 1e-15 * len) panels.Add((all[m], all[m + 1]));
            }
            foreach (var (a, b) in panels)
            {
                double hl = 0.5 * (b - a);
                for (int i = 0; i < sx.Length; i++)
                {
                    double sv = a + hl * (1 + sx[i]);
                    var (ix, iy) = Inner(p.X + sv * tx, p.Y + sv * ty);
                    sum += hl * sw[i] * (nx * ix + ny * iy);
                }
            }
        }
        return Complex.ImaginaryOne * sum / via.Area;
    }
}

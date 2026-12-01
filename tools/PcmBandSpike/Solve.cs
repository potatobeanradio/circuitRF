// PCM-3 prototype: a dense planar MoM over ANY mix of convex cells — grid rectangles, rectangles rotated to an edge,
// triangles, and the curved-row trapezoids — carrying affine currents. The formulation is the production one exactly:
//
//     Z[m,n] = jωµ₀ ∫∫ f_m·f_n G_A  +  (1/(jωε₀)) ∫∫ (∇·f_m)(∇·f_n) G_q  +  Z_s ∫ f_m·f_n
//
// with G = Inverse/ρ + Log·ln ρ + Constant + remainder (PlanarKernelTerms, order Constant), the singular parts'
// inner integrals closed form (PolygonIntegrals.CoresXY) under PCM-1's outer rules, the remainder a product rule.
//
// Everything a basis needs is an ELEMENT PAIR's 3×3 moment matrix Q_ij = ∫_a∫_c φ_i(r) φ_j(r′) K with φ = (1, x, y):
// an affine half f = A·φ gives ∫∫ f_h·f_k K = tr(A_hᵀ A_k Q), and the pulse pair is Q_00. Prototype quality: dense,
// single level, no vias, gap ports. It exists to answer PCM-3's questions and nothing else.

using System.Numerics;
using CircuitRF.Engine.Mom;

internal sealed class SElem
{
    public required Pt[] Ring { get; init; }      // metres, CCW
    public double Area, Diam;
    public Pt Centroid;
    public EmPoint[] Em = [];
    public double[] Phi1 = new double[3];         // ∫ φ_i
    public double[,] Gram = new double[3, 3];     // ∫ φ_i φ_j

    public void Init()
    {
        double s = 0, cx = 0, cy = 0;
        for (int i = 0, j = Ring.Length - 1; i < Ring.Length; j = i++)
        {
            double cr = Ring[j].Cross(Ring[i]);
            s += cr; cx += (Ring[j].X + Ring[i].X) * cr; cy += (Ring[j].Y + Ring[i].Y) * cr;
        }
        Area = 0.5 * s; Centroid = new Pt(cx / (3 * s), cy / (3 * s));
        Diam = 0; foreach (var p in Ring) foreach (var q in Ring) Diam = Math.Max(Diam, (p - q).Len);
        Em = Ring.Select(p => new EmPoint(p.X, p.Y)).ToArray();
        Phi1 = [Area, Area * Centroid.X, Area * Centroid.Y];
        var (uu, uv, vv) = PolygonIntegrals.AreaSecondMoments(Em, 0, 0);
        Gram = new[,] { { Area, Phi1[1], Phi1[2] }, { Phi1[1], uu, uv }, { Phi1[2], uv, vv } };
    }
}

/// <summary>An affine half: f = A·(1, x, y), on element Elem, divergence Div (= ±1/area).</summary>
internal sealed record SHalf(int Elem, double[,] A, double Div);

internal sealed record SBasis(SHalf H0, SHalf H1);

internal sealed class SMesh
{
    public readonly List<SElem> Elems = [];
    public readonly List<SBasis> Bases = [];
    private readonly Dictionary<string, int> _byRing = [];

    public int Elem(Pt[] ringMetres)
    {
        var r = Fixtures.Ccw(ringMetres.ToArray());
        string key = string.Join(";", r.Select(p => $"{p.X:R},{p.Y:R}").OrderBy(s => s, StringComparer.Ordinal));
        if (_byRing.TryGetValue(key, out int i)) return i;
        var e = new SElem { Ring = r };
        e.Init();
        Elems.Add(e);
        return _byRing[key] = Elems.Count - 1;
    }

    /// <summary>A rectangle half (axis-aligned or rotated): f = sign·ŝ(ŝ·(r − p0))/A, p0 on the far face.</summary>
    public SHalf Quad(int e, Pt s, Pt p0, double sign)
    {
        double k = sign / Elems[e].Area, sp = s.Dot(p0);
        return new SHalf(e, new[,] { { -k * s.X * sp, k * s.X * s.X, k * s.X * s.Y }, { -k * s.Y * sp, k * s.Y * s.X, k * s.Y * s.Y } }, sign / Elems[e].Area);
    }

    /// <summary>A triangle half: f = sign·(r − p)/(2A), p the free vertex.</summary>
    public SHalf Tri(int e, Pt free, double sign)
    {
        double k = sign / (2 * Elems[e].Area);
        return new SHalf(e, new[,] { { -k * free.X, k, 0 }, { -k * free.Y, 0, k } }, sign / Elems[e].Area);
    }

    /// <summary>A curved-row trapezoid half: f = sign·c·ŝ·d(r, far cut), normalised to unit current across the shared cut.</summary>
    public SHalf Trap(int e, Pt chordDir, Pt farA, Pt farB, Pt sharedA, Pt sharedB, double sign)
    {
        Pt n = (farB - farA).Left.Unit;
        if (n.Dot(Elems[e].Centroid - farA) < 0) n = -1 * n;            // d > 0 inside the cell
        // flux across the shared cut, outward, for c = 1: ∫ (ŝ·n_out)·d dℓ, d linear → midpoint rule exact
        Pt t = sharedB - sharedA, nOut = t.Left.Unit;
        if (nOut.Dot(Elems[e].Centroid - sharedA) > 0) nOut = -1 * nOut;
        Pt mid = 0.5 * (sharedA + sharedB);
        double flux = chordDir.Dot(nOut) * n.Dot(mid - farA) * t.Len;
        double c = sign / flux;
        Pt s = chordDir;
        double np = n.Dot(farA);
        var A = new[,] { { -c * s.X * np, c * s.X * n.X, c * s.X * n.Y }, { -c * s.Y * np, c * s.Y * n.X, c * s.Y * n.Y } };
        double div = c * s.Dot(n);
        if (Math.Abs(div * Elems[e].Area - sign) > 1e-9)
            throw new InvalidOperationException($"curved-row half carries {div * Elems[e].Area:G6}, not {sign}");
        return new SHalf(e, A, div);
    }

    /// <summary>The strip of a (possibly rotated) rectangle that a segment of one of its faces spans, and the rooftop
    /// on it carrying unit current OUT through that segment.</summary>
    public SHalf CoarseHalf(Pt[] rect, Pt a, Pt b, double sign)
    {
        for (int i = 0; i < 4; i++)
        {
            Pt p = rect[i], q = rect[(i + 1) % 4], d = q - p;
            if (Math.Abs(d.Cross(a - p)) > 1e-9 * d.Len * d.Len || Math.Abs(d.Cross(b - p)) > 1e-9 * d.Len * d.Len) continue;
            Pt depth = rect[(i + 3) % 4] - p;                    // from this face to the opposite one
            var strip = new[] { a, b, b + depth, a + depth };
            int e = Elem(strip);
            Pt sOut = (-1 * depth).Unit;
            return Quad(e, sOut, a + depth, sign);
        }
        throw new InvalidOperationException("segment lies on no face of the coarse cell");
    }
}

internal static class Proto
{
    public static double Mu0 = 4e-7 * Math.PI;
    public static double C0 = 2.99792458e8;
    public static double Eps0 = 1.0 / (Mu0 * C0 * C0);

    // ── element-pair moments ─────────────────────────────────────────────────────────────────────────────
    internal sealed class Cores
    {
        public required double[] Inv, Log;         // 9 per ordered pair (a·n + c)·9 + 3i + j
        public required int[] Rule;                 // 0 self, 1 near, 2 mid, 3 far
    }

    public static int PairIndex(int a, int c, int n) => a * n + c;

    private static int RuleOf(SElem a, SElem c)
    {
        double d = (a.Centroid - c.Centroid).Len, tau = d / Math.Max(a.Diam, c.Diam);
        if (ReferenceEquals(a, c)) return 0;
        if (tau < 1.6) return 1;
        if (tau < 4) return 2;
        return 3;
    }

    public static Cores BuildCores(SMesh m)
    {
        int n = m.Elems.Count;
        var inv = new double[(long)n * n * 9];
        var lg = new double[(long)n * n * 9];
        var rule = new int[n * n];
        Parallel.For(0, n, a =>
        {
            for (int c = 0; c < n; c++)
            {
                var ea = m.Elems[a]; var ec = m.Elems[c];
                int r = RuleOf(ea, ec);
                rule[a * n + c] = r;   // n² < 2^31 here
                var nodes = Outer(ea, ec, r);
                var qi = new double[3, 3]; var ql = new double[3, 3];
                foreach (var (x, y, w) in nodes)
                {
                    var k = PolygonIntegrals.CoresXY(ec.Em, x, y, wantRadius: false);
                    double[] gi = [k.Inverse, x * k.Inverse + k.InverseU, y * k.Inverse + k.InverseV];
                    double[] gl = [k.Log, x * k.Log + k.LogU, y * k.Log + k.LogV];
                    double[] ph = [1, x, y];
                    for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) { qi[i, j] += w * ph[i] * gi[j]; ql[i, j] += w * ph[i] * gl[j]; }
                }
                long o = ((long)a * n + c) * 9;
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) { inv[o + 3 * i + j] = qi[i, j]; lg[o + 3 * i + j] = ql[i, j]; }
            }
        });
        return new Cores { Inv = inv, Log = lg, Rule = rule };
    }

    /// <summary>PCM-1's outer rules: touching (incl. self) geo2×n6, mid cheb1×n5, far cheb1×n3; a triangle collapses at
    /// its vertex farthest from the other element.</summary>
    private static List<(double X, double Y, double W)> Outer(SElem a, SElem c, int rule)
    {
        var (edges, nn) = rule <= 1 ? (GeoEdges(2), 6) : rule == 2 ? (new[] { 0.0, 1.0 }, 5) : (new[] { 0.0, 1.0 }, 3);
        return MapNodes(a, edges, nn, c.Centroid);
    }

    public static List<(double X, double Y, double W)> MapNodes(SElem a, double[] t, int nn, Pt away)
    {
        Pt[] q;
        if (a.Ring.Length == 3)
        {
            int far = 0; double best = -1;
            for (int i = 0; i < 3; i++) { double d = (a.Ring[i] - away).Len; if (d > best) { best = d; far = i; } }
            q = [a.Ring[(far + 1) % 3], a.Ring[(far + 2) % 3], a.Ring[far], a.Ring[far]];
        }
        else q = a.Ring;
        var (gx, gw) = Gauss(nn);
        var list = new List<(double, double, double)>();
        for (int px = 0; px + 1 < t.Length; px++)
            for (int py = 0; py + 1 < t.Length; py++)
                for (int i = 0; i < nn; i++)
                    for (int j = 0; j < nn; j++)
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
                        if (jac > 0) list.Add((x, y, jw * jac));
                    }
        return list;
    }

    private static double[] GeoEdges(int levels)
    {
        var e = new List<double> { 0.0 };
        for (int k = levels; k >= 1; k--) e.Add(0.5 * Math.Pow(0.25, k));
        e.Add(0.5);
        for (int k = 1; k <= levels; k++) e.Add(1.0 - 0.5 * Math.Pow(0.25, k));
        e.Add(1.0);
        return [.. e];
    }

    private static readonly Dictionary<int, (double[], double[])> GaussCache = [];
    public static (double[] X, double[] W) Gauss(int n)
    {
        lock (GaussCache)
        {
            if (GaussCache.TryGetValue(n, out var h)) return h;
            var x = new double[n]; var w = new double[n];
            for (int i = 0; i < n; i++)
            {
                double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), pp = 0;
                for (int it = 0; it < 100; it++)
                {
                    double p0 = 1, p1 = 0;
                    for (int j = 0; j < n; j++) { double p2 = p1; p1 = p0; p0 = ((2 * j + 1) * z * p1 - j * p2) / (j + 1); }
                    pp = n * (z * p0 - p1) / (z * z - 1);
                    double dz = p0 / pp; z -= dz;
                    if (Math.Abs(dz) < 1e-16) break;
                }
                x[i] = z; w[i] = 2 / ((1 - z * z) * pp * pp);
            }
            return GaussCache[n] = (x, w);
        }
    }

    // ── the matrix at one frequency ─────────────────────────────────────────────────────────────────────
    public static Complex[,] Fill(SMesh m, Cores cores, GroundedSlab slab, double f, double sigma, double thick, bool loss)
    {
        double w = 2 * Math.PI * f;
        int ne = m.Elems.Count;
        double minEdge = m.Elems.Min(e => MinEdge(e));
        var pair = PlanarKernelPair.Fit(slab, f);
        var tA = pair.VectorPotential.With(PlanarExtractionOrder.Constant, 1e-8 * minEdge);
        var tQ = pair.Scalar.With(PlanarExtractionOrder.Constant, 1e-8 * minEdge);
        double ext = 0;
        foreach (var e in m.Elems) foreach (var p in e.Ring) ext = Math.Max(ext, p.Len);
        double rhoMax = 2.5 * ext + minEdge;
        var remA = RadialRemainderTable.Build(tA, rhoMax, 0.02 * minEdge, 1 << 15);
        var remQ = RadialRemainderTable.Build(tQ, rhoMax, 0.02 * minEdge, 1 << 15);

        // element-pair kernel matrices, A and q
        var KA = new Complex[(long)ne * ne * 9];
        var KQ = new Complex[(long)ne * ne];
        Parallel.For(0, ne, a =>
        {
            for (int c = 0; c < ne; c++)
            {
                int idx = a * ne + c;   // fits: ne² < 2^31 for every prototype mesh
                var ea = m.Elems[a]; var ec = m.Elems[c];
                int r = cores.Rule[idx];
                int nn = r <= 1 ? 8 : r == 2 ? 4 : 2;
                var oa = MapNodes(ea, [0.0, 1.0], nn, ec.Centroid);
                var oc = MapNodes(ec, [0.0, 1.0], nn, ea.Centroid);
                var ra = new Complex[3, 3]; var rq = new Complex[3, 3];
                foreach (var (x, y, wa) in oa)
                    foreach (var (xp, yp, wc) in oc)
                    {
                        double rho = Math.Sqrt((x - xp) * (x - xp) + (y - yp) * (y - yp));
                        Complex ga = remA.Evaluate(rho) * (wa * wc), gq = remQ.Evaluate(rho) * (wa * wc);
                        double[] pa = [1, x, y], pc = [1, xp, yp];
                        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) ra[i, j] += ga * pa[i] * pc[j];
                        rq[0, 0] += gq;
                    }
                long o = (long)idx * 9;
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                    {
                        double sep = ea.Phi1[i] * ec.Phi1[j];
                        KA[o + 3 * i + j] = tA.Inverse * cores.Inv[o + 3 * i + j] + tA.Log * cores.Log[o + 3 * i + j] + tA.Constant * sep + ra[i, j];
                    }
                KQ[idx] = tQ.Inverse * cores.Inv[o] + tQ.Log * cores.Log[o] + tQ.Constant * (ea.Phi1[0] * ec.Phi1[0]) + rq[0, 0];
            }
        });

        Complex sv = Complex.ImaginaryOne * w * Mu0, ss = 1.0 / (Complex.ImaginaryOne * w * Eps0);
        Complex zs = loss ? PlanarSurfaceImpedance.Sheet(sigma, thick, w) : Complex.Zero;
        int nb = m.Bases.Count;
        var Z = new Complex[nb, nb];
        Parallel.For(0, nb, i =>
        {
            var bi = m.Bases[i];
            for (int j = 0; j < nb; j++)
            {
                var bj = m.Bases[j];
                Complex z = 0;
                foreach (var h in new[] { bi.H0, bi.H1 })
                    foreach (var k in new[] { bj.H0, bj.H1 })
                    {
                        long idx = (long)h.Elem * ne + k.Elem;
                        z += sv * Tr(h.A, k.A, KA, idx * 9) + ss * (h.Div * k.Div) * KQ[idx];
                        if (loss) z += zs * GramOverlap(m, h, k);
                    }
                Z[i, j] = z;
            }
        });
        return Z;
    }

    private static double MinEdge(SElem e)
    {
        double best = double.PositiveInfinity;
        for (int i = 0; i < e.Ring.Length; i++) best = Math.Min(best, (e.Ring[(i + 1) % e.Ring.Length] - e.Ring[i]).Len);
        return best;
    }

    private static Complex Tr(double[,] A, double[,] B, Complex[] K, long o)
    {
        // Σ_d Σ_i Σ_j A[d,i] B[d,j] K[i,j]
        Complex s = 0;
        for (int d = 0; d < 2; d++)
            for (int i = 0; i < 3; i++)
            {
                if (A[d, i] == 0) continue;
                for (int j = 0; j < 3; j++) s += A[d, i] * B[d, j] * K[o + 3 * i + j];
            }
        return s;
    }

    /// <summary>∫ f_h·f_k over the overlap of the two supports: identical, one contained in the other, or none.</summary>
    private static double GramOverlap(SMesh m, SHalf h, SHalf k)
    {
        int e;
        if (h.Elem == k.Elem) e = h.Elem;
        else if (Contains(m.Elems[h.Elem], m.Elems[k.Elem])) e = k.Elem;
        else if (Contains(m.Elems[k.Elem], m.Elems[h.Elem])) e = h.Elem;
        else return 0;
        var G = m.Elems[e].Gram;
        double s = 0;
        for (int d = 0; d < 2; d++) for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) s += h.A[d, i] * k.A[d, j] * G[i, j];
        return s;
    }

    private static bool Contains(SElem big, SElem small)
    {
        if (big.Area <= small.Area) return false;
        foreach (var p in small.Ring)
            for (int i = 0; i < big.Ring.Length; i++)
            {
                Pt a = big.Ring[i], b = big.Ring[(i + 1) % big.Ring.Length];
                if ((b - a).Cross(p - a) < -1e-9 * (b - a).Len * big.Diam) return false;
            }
        return true;
    }

    /// <summary>Solve Z·I = V for one gap excitation.</summary>
    public static Complex[] SolveGap(Complex[,] Z, List<(int B, double S)> port)
    {
        int n = Z.GetLength(0);
        var lu = (Complex[,])Z.Clone();
        var piv = Lu(lu);
        var v = new Complex[n];
        foreach (var (b, s) in port) v[b] += s;
        return LuSolve(lu, piv, v);
    }

    /// <summary>∫ over the given elements of |J|², J = Σ I_m f_m, from each element's own Gram matrix.</summary>
    public static double JSquared(SMesh m, Complex[] I, HashSet<int> elems)
    {
        var onElem = new Dictionary<int, List<(SHalf H, Complex C)>>();
        for (int b = 0; b < m.Bases.Count; b++)
            foreach (var h in new[] { m.Bases[b].H0, m.Bases[b].H1 })
                if (elems.Contains(h.Elem))
                {
                    if (!onElem.TryGetValue(h.Elem, out var l)) onElem[h.Elem] = l = [];
                    l.Add((h, I[b]));
                }
        double total = 0;
        foreach (var (e, l) in onElem)
        {
            var G = m.Elems[e].Gram;
            // J = Σ c_h A_h φ  →  ∫|J|² = Σ_d bᵈᴴ G bᵈ with bᵈ_i = Σ_h c_h A_h[d,i]
            for (int d = 0; d < 2; d++)
            {
                var bv = new Complex[3];
                foreach (var (h, c) in l) for (int i = 0; i < 3; i++) bv[i] += c * h.A[d, i];
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) total += (Complex.Conjugate(bv[i]) * G[i, j] * bv[j]).Real;
            }
        }
        return total;
    }

    /// <summary>Fit I(s) = A e^{−γs} + B e^{γs} to cut currents; γ by Nelder–Mead on (α, β) from the estimate.</summary>
    public static (Complex Gamma, double Resid) FitStanding(double[] s, Complex[] I, double beta0)
    {
        double Res(double a, double b)
        {
            var g = new Complex(a, b);
            // least squares for A, B (2 complex unknowns)
            Complex s11 = 0, s12 = 0, s22 = 0, r1 = 0, r2 = 0;
            for (int k = 0; k < s.Length; k++)
            {
                Complex e1 = Complex.Exp(-g * s[k]), e2 = Complex.Exp(g * s[k]);
                s11 += Complex.Conjugate(e1) * e1; s12 += Complex.Conjugate(e1) * e2; s22 += Complex.Conjugate(e2) * e2;
                r1 += Complex.Conjugate(e1) * I[k]; r2 += Complex.Conjugate(e2) * I[k];
            }
            Complex det = s11 * s22 - s12 * Complex.Conjugate(s12);
            Complex A = (s22 * r1 - s12 * r2) / det, B = (s11 * r2 - Complex.Conjugate(s12) * r1) / det;
            double r = 0, n = 0;
            for (int k = 0; k < s.Length; k++) { r += (I[k] - A * Complex.Exp(-g * s[k]) - B * Complex.Exp(g * s[k])).Magnitude * (I[k] - A * Complex.Exp(-g * s[k]) - B * Complex.Exp(g * s[k])).Magnitude; n += I[k].Magnitude * I[k].Magnitude; }
            return Math.Sqrt(r / n);
        }
        // Nelder–Mead in (α, β), α ≥ 0
        var pts = new List<double[]> { new[] { 0.0, beta0 }, new[] { 0.05 * beta0, beta0 }, new[] { 0.0, 1.1 * beta0 } };
        var val = pts.Select(p => Res(Math.Max(0, p[0]), p[1])).ToList();
        for (int it = 0; it < 4000; it++)
        {
            var order = Enumerable.Range(0, 3).OrderBy(i => val[i]).ToArray();
            pts = order.Select(i => pts[i]).ToList(); val = order.Select(i => val[i]).ToList();
            if (Math.Abs(val[2] - val[0]) < 1e-15 && it > 200) break;
            double[] c = [(pts[0][0] + pts[1][0]) / 2, (pts[0][1] + pts[1][1]) / 2];
            double[] xr = [c[0] + (c[0] - pts[2][0]), c[1] + (c[1] - pts[2][1])];
            double fr = Res(Math.Max(0, xr[0]), xr[1]);
            if (fr < val[0])
            {
                double[] xe = [c[0] + 2 * (c[0] - pts[2][0]), c[1] + 2 * (c[1] - pts[2][1])];
                double fe = Res(Math.Max(0, xe[0]), xe[1]);
                if (fe < fr) { pts[2] = xe; val[2] = fe; } else { pts[2] = xr; val[2] = fr; }
            }
            else if (fr < val[1]) { pts[2] = xr; val[2] = fr; }
            else
            {
                double[] xc = [c[0] + 0.5 * (pts[2][0] - c[0]), c[1] + 0.5 * (pts[2][1] - c[1])];
                double fc = Res(Math.Max(0, xc[0]), xc[1]);
                if (fc < val[2]) { pts[2] = xc; val[2] = fc; }
                else for (int i = 1; i < 3; i++) { pts[i] = [pts[0][0] + 0.5 * (pts[i][0] - pts[0][0]), pts[0][1] + 0.5 * (pts[i][1] - pts[0][1])]; val[i] = Res(Math.Max(0, pts[i][0]), pts[i][1]); }
            }
        }
        return (new Complex(Math.Max(0, pts[0][0]), pts[0][1]), val[0]);
    }

    // ── ports and the two-port ──────────────────────────────────────────────────────────────────────────
    /// <summary>Gap ports: each a list of (basis, sign); unit voltage across the gap excites every basis in it.</summary>
    public static Complex[,] PortY(Complex[,] Z, List<(int B, double S)>[] ports)
    {
        int n = Z.GetLength(0), np = ports.Length;
        var lu = (Complex[,])Z.Clone();
        var piv = Lu(lu);
        var Y = new Complex[np, np];
        for (int q = 0; q < np; q++)
        {
            var v = new Complex[n];
            foreach (var (b, s) in ports[q]) v[b] += s;
            var I = LuSolve(lu, piv, v);
            for (int p = 0; p < np; p++) { Complex ip = 0; foreach (var (b, s) in ports[p]) ip += s * I[b]; Y[p, q] = ip; }
        }
        return Y;
    }

    private static int[] Lu(Complex[,] a)
    {
        int n = a.GetLength(0);
        var piv = new int[n];
        for (int k = 0; k < n; k++)
        {
            int p = k; double best = a[k, k].Magnitude;
            for (int i = k + 1; i < n; i++) { double v = a[i, k].Magnitude; if (v > best) { best = v; p = i; } }
            piv[k] = p;
            if (p != k) for (int j = 0; j < n; j++) (a[k, j], a[p, j]) = (a[p, j], a[k, j]);
            Complex inv = 1.0 / a[k, k];
            for (int i = k + 1; i < n; i++) a[i, k] *= inv;
            int kk = k;
            Parallel.For(k + 1, n, i =>
            {
                Complex l = a[i, kk];
                if (l == Complex.Zero) return;
                for (int j = kk + 1; j < n; j++) a[i, j] -= l * a[kk, j];
            });
        }
        return piv;
    }

    private static Complex[] LuSolve(Complex[,] a, int[] piv, Complex[] b)
    {
        int n = b.Length;
        var x = (Complex[])b.Clone();
        for (int k = 0; k < n; k++) if (piv[k] != k) (x[k], x[piv[k]]) = (x[piv[k]], x[k]);
        for (int i = 0; i < n; i++) for (int j = 0; j < i; j++) x[i] -= a[i, j] * x[j];
        for (int i = n - 1; i >= 0; i--) { for (int j = i + 1; j < n; j++) x[i] -= a[i, j] * x[j]; x[i] /= a[i, i]; }
        return x;
    }

    /// <summary>ABCD from a 2×2 Y (currents INTO each port): A = −Y22/Y21, B = −1/Y21, C = −det/Y21, D = −Y11/Y21.</summary>
    public static Complex[,] Abcd(Complex[,] Y)
    {
        Complex det = Y[0, 0] * Y[1, 1] - Y[0, 1] * Y[1, 0];
        return new[,] { { -Y[1, 1] / Y[1, 0], -1.0 / Y[1, 0] }, { -det / Y[1, 0], -Y[0, 0] / Y[1, 0] } };
    }

    /// <summary>γ from T(L2)·T(L1)⁻¹, whose eigenvalues are e^{±γΔL}; the branch nearest the estimate β₀.</summary>
    public static Complex Gamma(Complex[,] t2, Complex[,] t1, double dL, double beta0)
    {
        Complex det1 = t1[0, 0] * t1[1, 1] - t1[0, 1] * t1[1, 0];
        var inv = new[,] { { t1[1, 1] / det1, -t1[0, 1] / det1 }, { -t1[1, 0] / det1, t1[0, 0] / det1 } };
        var M = new Complex[2, 2];
        for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) M[i, j] = t2[i, 0] * inv[0, j] + t2[i, 1] * inv[1, j];
        Complex tr = M[0, 0] + M[1, 1], dt = M[0, 0] * M[1, 1] - M[0, 1] * M[1, 0];
        Complex disc = Complex.Sqrt(tr * tr - 4 * dt);
        Complex l1 = 0.5 * (tr + disc), l2 = 0.5 * (tr - disc);
        // e^{±γΔL}: of the two eigenvalues and every 2π branch, the γ with α ≥ 0 whose β lies nearest the estimate
        Complex best = Complex.NaN; double bestD = double.PositiveInfinity;
        foreach (var lam in new[] { l1, l2 })
        {
            Complex g = -Complex.Log(lam) / dL;
            double k = Math.Round((beta0 - g.Imaginary) * dL / (2 * Math.PI));
            var gk = new Complex(g.Real, g.Imaginary + 2 * Math.PI * k / dL);
            double dist = Math.Abs(gk.Imaginary - beta0) + (gk.Real < 0 ? 1e9 : 0);
            if (dist < bestD) { bestD = dist; best = gk; }
        }
        return best;
    }
}

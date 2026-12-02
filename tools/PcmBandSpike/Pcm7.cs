// PCM-7 Part A — vias on their outline (brief-pcm-7-via-walls.md). Release only; one solve at a time.
//
//   --pcm7 kernel        A.1: the wall panel's ẑẑ static core — the self panel and its PEC image in closed form, the general
//                        pair by the z-density reduction ViaZIntegral uses with the segment's inner integral closed form,
//                        both against brute-force 4-D quadrature; the sliver limit the oracle's emulation relies on; ρ/λ
//                        for a panel against a footprint.
//   --pcm7 oracle:<fx>   A.2: one fixture (backside | post | fence), planar models only: solid at two footprint pitches,
//                        wall, free rim. Every planar model is solved on ONE mesh, so only the via differs between them.
//   --pcm7 count         A.3: N on PMS fixture S, local grid on, solid against wall vias.
//   Environment: PCM7_W (sliver width µm; 0 = today's footprint, solid only), PCM7_ACROSS (MinCellsAcrossConductor list),
//   PCM7_FREQS (GHz list). The 3D references are pcm7/reference_c3d.py's, run through `circuitrf em`.
//
// THE WALL MODEL ON THE PRODUCTION FILL. A wall basis is a uniform vertical current on the panel above one outline edge.
// Today's vertical basis is a uniform vertical current over one footprint CELL; on a cell that is a sliver of width w
// along the edge it is that panel thickened by w, and its pulses sit on the sliver at the outline. So the footprint is
// drawn as a ring of slivers plus an interior, meshed by the shipped mesher, filled by the shipped fill, and a wall
// basis is the combination Σ (len_c/e)·f_c over its edge's slivers: Z_wall = PᵀZP. The solid model is the same mesh
// with every footprint basis free; the free rim drops the interior and keeps every sliver free. Only the loss is not
// read off the fill for the wall: a sliver's barrel is two-sided, a wall's is the via's outer face, so the wall's is
// added in closed form (ℓ/e)·η_c from a fill with the via perfect.

using System.Diagnostics;
using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;

internal static class Pcm7
{
    public static void Run(string which)
    {
        if (which == "kernel") Kernel();
        else if (which.StartsWith("oracle:")) Oracle(which["oracle:".Length..]);
        else if (which == "count") Count();
        else if (which == "mesh") MeshCheck();
        else if (which.StartsWith("solve:")) Production(which["solve:".Length..]);
        else if (which == "examples") Examples(Environment.GetEnvironmentVariable("PCM7_ONLY"));
        else if (which == "strip") Strip();
        else Console.Error.WriteLine("--pcm7 kernel | oracle:backside|post|fence | count");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gauss-Legendre (the engine's is internal)
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static readonly Dictionary<int, (double[] X, double[] W)> GlCache = [];

    private static (double[] X, double[] W) Gl(int n)
    {
        lock (GlCache)
        {
            if (GlCache.TryGetValue(n, out var c)) return c;
            var x = new double[n]; var w = new double[n];
            for (int i = 0; i < n; i++)
            {
                double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), dp = 0;
                for (int it = 0; it < 100; it++)
                {
                    double p0 = 1, p1 = z;
                    for (int k = 2; k <= n; k++) { double p2 = ((2 * k - 1) * z * p1 - (k - 1) * p0) / k; p0 = p1; p1 = p2; }
                    dp = n * (z * p1 - p0) / (z * z - 1);
                    double dz = p1 / dp; z -= dz;
                    if (Math.Abs(dz) < 1e-15) break;
                }
                x[i] = z; w[i] = 2 / ((1 - z * z) * dp * dp);
            }
            return GlCache[n] = (x, w);
        }
    }

    /// <summary>Nodes and weights on [a, b], split geometrically toward whichever ends are flagged.</summary>
    private static List<(double X, double W)> Rule(double a, double b, int n, bool gradeLo, bool gradeHi, int levels = 14)
    {
        var edges = new List<double> { a, b };
        double L = b - a;
        if (gradeLo) for (int k = 1; k <= levels; k++) edges.Add(a + L * 0.5 * Math.Pow(0.35, k - 1) * (gradeHi ? 1 : 2) * 0.5);
        if (gradeHi) for (int k = 1; k <= levels; k++) edges.Add(b - L * 0.5 * Math.Pow(0.35, k - 1) * (gradeLo ? 1 : 2) * 0.5);
        if (gradeLo || gradeHi) edges.Add(a + 0.5 * L);
        edges = edges.Where(e => e >= a && e <= b).Distinct().OrderBy(e => e).ToList();
        var (gx, gw) = Gl(n);
        var r = new List<(double, double)>();
        for (int p = 0; p + 1 < edges.Count; p++)
        {
            double lo = edges[p], hi = edges[p + 1], h = 0.5 * (hi - lo), c = 0.5 * (hi + lo);
            if (h <= 0) continue;
            for (int i = 0; i < n; i++) r.Add((c + h * gx[i], h * gw[i]));
        }
        return r;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // A.1 — the panel's ẑẑ static core
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal readonly record struct V2(double X, double Y)
    {
        public static V2 operator -(V2 a, V2 b) => new(a.X - b.X, a.Y - b.Y);
        public static V2 operator +(V2 a, V2 b) => new(a.X + b.X, a.Y + b.Y);
        public static V2 operator *(double s, V2 a) => new(s * a.X, s * a.Y);
        public double Len => Math.Sqrt(X * X + Y * Y);
        public double Dot(V2 o) => X * o.X + Y * o.Y;
    }

    internal readonly record struct Seg(V2 A, V2 B) { public double Len => (B - A).Len; }

    /// <summary>∫∫∫∫ dA dA′ / R over one a × b rectangle with itself — the self panel, closed form.</summary>
    internal static double SelfRect(double a, double b)
    {
        double d = Math.Sqrt(a * a + b * b);
        return 2.0 / 3 * (a * a * a + b * b * b) - 2.0 / 3 * d * d * d
             + 2 * a * b * b * Math.Asinh(a / b) + 2 * a * a * b * Math.Asinh(b / a);
    }

    /// <summary>∫ ds′ / √(|r − s′|² + τ²) along segment j for a point r — closed form.</summary>
    private static double InnerSeg(V2 r, Seg j, double tau)
    {
        double e = j.Len;
        var u = (1.0 / e) * (j.B - j.A);
        var q = r - j.A;
        double a = q.Dot(u);
        double d2 = q.Dot(q) - a * a;
        double qq = Math.Sqrt(Math.Max(0, d2) + tau * tau);
        if (qq < 1e-300) return double.PositiveInfinity;
        return Math.Asinh((e - a) / qq) + Math.Asinh(a / qq);
    }

    /// <summary>(1/(e_i e_j)) ∫∫ ds ds′ / √(ρ² + τ²) — outer Gauss along i graded toward its ends, inner closed form.</summary>
    private static double SegMean(Seg i, Seg j, double tau, int n)
    {
        double ei = i.Len, sum = 0;
        foreach (var (s, w) in Rule(0, ei, n, true, true))
            sum += w * InnerSeg(i.A + (s / ei) * (i.B - i.A), j, tau);
        return sum / (ei * j.Len);
    }

    /// <summary>
    /// The panel pair's normalised static core, <c>(1/(e_i e_j ℓ_i ℓ_j)) ∫∫∫∫ 1/R</c>, by ViaZIntegral's reduction: the
    /// z-double-integral is ∫W(t)·S(|t|)dt with W the trapezoidal density of t, cut at its knots and at t = 0 and graded
    /// toward t = 0, where S has a log; S is the segment-pair mean with the inner closed form.
    /// </summary>
    internal static double PanelCore(Seg i, double iLo, double iHi, Seg j, double jLo, double jHi, bool sum, double floorZ,
                                     int tNodes = 10, int sNodes = 8)
    {
        double[] knots = sum
            ? [iLo + jLo - 2 * floorZ, iLo + jHi - 2 * floorZ, iHi + jLo - 2 * floorZ, iHi + jHi - 2 * floorZ]
            : [iLo - jHi, iLo - jLo, iHi - jHi, iHi - jLo];
        var edges = knots.Append(0.0).Distinct().OrderBy(x => x).ToList();
        edges = edges.Where(x => x >= knots.Min() && x <= knots.Max()).ToList();
        double total = 0;
        for (int p = 0; p + 1 < edges.Count; p++)
        {
            double a = edges[p], b = edges[p + 1];
            if (b - a <= 0) continue;
            foreach (var (t, w) in Rule(a, b, tNodes, Math.Abs(a) < 1e-15, Math.Abs(b) < 1e-15))
            {
                double dens = Density(t, iLo, iHi, jLo, jHi, sum, floorZ);
                if (dens <= 0) continue;
                total += w * dens * SegMean(i, j, Math.Abs(t), sNodes);
            }
        }
        return total / ((iHi - iLo) * (jHi - jLo));
    }

    private static double Density(double t, double iLo, double iHi, double jLo, double jHi, bool sum, double floorZ)
    {
        double lo, hi;
        if (sum) { double s = t + 2 * floorZ; lo = Math.Max(iLo, s - jHi); hi = Math.Min(iHi, s - jLo); }
        else { lo = Math.Max(iLo, t + jLo); hi = Math.Min(iHi, t + jHi); }
        return Math.Max(0, hi - lo);
    }

    /// <summary>Brute force: composite Gauss in all four variables, the primed side on a different node count so no
    /// node pair coincides. Normalised as <see cref="PanelCore"/>.</summary>
    private static double Brute(Seg i, double iLo, double iHi, Seg j, double jLo, double jHi, bool imageOfJ, int panels)
    {
        static List<(double, double)> Comp(double a, double b, int panels, int n)
        {
            var (gx, gw) = Gl(n); var r = new List<(double, double)>();
            double h = (b - a) / panels;
            for (int p = 0; p < panels; p++)
                for (int k = 0; k < n; k++) r.Add((a + h * (p + 0.5 + 0.5 * gx[k]), 0.5 * h * gw[k]));
            return r;
        }
        var si = Comp(0, 1, panels, 3); var zi = Comp(iLo, iHi, panels, 3);
        var sj = Comp(0, 1, panels, 4); var zj = Comp(jLo, jHi, panels, 4);
        double total = 0;
        foreach (var (u, wu) in si)
        {
            var p = i.A + u * (i.B - i.A);
            foreach (var (v, wv) in sj)
            {
                var q = j.A + v * (j.B - j.A);
                double r2 = (p - q).Dot(p - q);
                double acc = 0;
                foreach (var (z, wz) in zi)
                    foreach (var (zp, wzp) in zj)
                    {
                        double dz = imageOfJ ? z + zp : z - zp;
                        acc += wz * wzp / Math.Sqrt(r2 + dz * dz);
                    }
                total += wu * wv * acc;
            }
        }
        return total / ((iHi - iLo) * (jHi - jLo));
    }

    private static void Kernel()
    {
        const double um = 1e-6;
        double h = 100 * um;                      // a backside via's length on 100 µm GaAs
        var sw = Stopwatch.StartNew();

        Console.WriteLine("### A.1 (1) The self panel, closed form against brute force and the reduced route");
        Console.WriteLine();
        Console.WriteLine("| e × ℓ (µm) | closed form ∫∫∫∫1/R / (e²ℓ²) (1/m) | reduced route | rel. | brute 4 / 8 / 16 / 32 panels per axis | rel. at 32 | rel., Richardson 2·b32 − b16 |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var (e, l) in new[] { (23.0, 100.0), (60.0, 100.0), (6.0, 3.0), (2.0, 3.0) })
        {
            double E = e * um, Lz = l * um;
            double cf = SelfRect(E, Lz) / (E * E * Lz * Lz);
            var s = new Seg(new V2(0, 0), new V2(E, 0));
            double red = PanelCore(s, 0, Lz, s, 0, Lz, false, 0);
            var br = new[] { 4, 8, 16, 32 }.Select(p => Brute(s, 0, Lz, s, 0, Lz, false, p)).ToArray();
            Console.WriteLine($"| {e} × {l} | {cf:E6} | {red:E6} | {(red - cf) / cf:E1} | {string.Join(" / ", br.Select(b => b.ToString("E4")))} | {(br[^1] - cf) / cf:E1} | {(2 * br[3] - br[2] - cf) / cf:E1} |");
        }
        Console.WriteLine();

        Console.WriteLine("### A.1 (2) The self panel's PEC image (a ground via), closed form from the 2ℓ rectangle");
        Console.WriteLine();
        Console.WriteLine("Image of a panel 0 → ℓ is the panel −ℓ → 0, abutting along the ground line: ∫∫ self×image = (I(e, 2ℓ) − 2I(e, ℓ))/2.");
        Console.WriteLine();
        Console.WriteLine("| e × ℓ (µm) | closed form | reduced route (sum family) | rel. | brute 32 | rel. |");
        Console.WriteLine("|---|---|---|---|---|---|");
        foreach (var (e, l) in new[] { (23.0, 100.0), (60.0, 100.0) })
        {
            double E = e * um, Lz = l * um;
            double cf = 0.5 * (SelfRect(E, 2 * Lz) - 2 * SelfRect(E, Lz)) / (E * E * Lz * Lz);
            var s = new Seg(new V2(0, 0), new V2(E, 0));
            double red = PanelCore(s, 0, Lz, s, 0, Lz, true, 0);
            double br = Brute(s, 0, Lz, s, 0, Lz, true, 32);
            Console.WriteLine($"| {e} × {l} | {cf:E6} | {red:E6} | {(red - cf) / cf:E1} | {br:E6} | {(br - cf) / cf:E1} |");
        }
        Console.WriteLine();

        Console.WriteLine("### A.1 (3) Panel pairs of a 60 µm octagon (ℓ = 100 µm): reduced route against brute force");
        Console.WriteLine();
        var oct = Enumerable.Range(0, 8).Select(k =>
        {
            double a = Math.PI / 8 + k * Math.PI / 4;
            return new V2(30 * um * Math.Cos(a), 30 * um * Math.Sin(a));
        }).ToArray();
        Seg Edge(int k) => new(oct[k], oct[(k + 1) % 8]);
        Console.WriteLine("| pair | family | reduced | brute 16 | brute 32 | rel. (reduced vs 32) |");
        Console.WriteLine("|---|---|---|---|---|---|");
        foreach (var (name, k) in new[] { ("neighbours (135°, touching)", 1), ("one apart (90°)", 2), ("opposite", 4) })
            foreach (bool sum in new[] { false, true })
            {
                double red = PanelCore(Edge(0), 0, h, Edge(k), 0, h, sum, 0);
                double b16 = Brute(Edge(0), 0, h, Edge(k), 0, h, sum, 16), b32 = Brute(Edge(0), 0, h, Edge(k), 0, h, sum, 32);
                Console.WriteLine($"| {name} | {(sum ? "image" : "direct")} | {red:E6} | {b16:E6} | {b32:E6} | {(red - b32) / b32:E1} |");
            }
        Console.WriteLine();

        Console.WriteLine("### A.1 (4) The sliver limit: a footprint cell w wide along the edge, the fill's inner closed form, against the panel");
        Console.WriteLine();
        Console.WriteLine("S(τ) = segment-pair mean of 1/√(ρ²+τ²) — the in-plane factor the z-density multiplies. 60 µm square, edges on the grid.");
        Console.WriteLine();
        Console.WriteLine("| pair | τ (µm) | panel | w = 4 µm | 2 µm | 1 µm | 0.5 µm | rel. at 1 µm |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        var bottom = new Seg(new V2(-30 * um, -30 * um), new V2(30 * um, -30 * um));
        var top = new Seg(new V2(-30 * um, 30 * um), new V2(30 * um, 30 * um));
        var left = new Seg(new V2(-30 * um, -30 * um), new V2(-30 * um, 30 * um));
        foreach (var (name, j, nj) in new[] { ("self", bottom, new V2(0, 1)), ("opposite", top, new V2(0, -1)), ("corner (90°)", left, new V2(1, 0)) })
            foreach (double tau in new[] { 0.5, 5.0, 50.0 })
            {
                double panel = SegMean(bottom, j, tau * um, 10);
                var sl = new[] { 4.0, 2.0, 1.0, 0.5 }.Select(w => SliverMeanPair(bottom, new V2(0, 1), j, nj, w * um, tau * um)).ToArray();
                Console.WriteLine($"| {name} | {tau} | {panel:E5} | {string.Join(" | ", sl.Select(v => v.ToString("E5")))} | {(sl[2] - panel) / panel:E1} |");
            }
        Console.WriteLine();

        Console.WriteLine("### A.1 (5) ρ/λ for a panel against a footprint");
        Console.WriteLine();
        double diam = (oct[0] - oct[4]).Len;
        Console.WriteLine($"The synthetic chip's 60 µm octagon is {diam / um:F2} µm vertex to vertex ({diam * Math.Cos(Math.PI / 8) / um:F2} µm flat to flat). " +
                          "Its farthest wall-panel pair (opposite edges) reaches exactly that between endpoints, because a wall panel's outer " +
                          "endpoints ARE the footprint's vertices, and the footprint cells' farthest pair cannot reach further. So the separation " +
                          "G_A^zz's ρ/λ ≤ 0.1 limit is checked against is the footprint's extent in both models: a wall via is refused at the " +
                          $"frequency a solid one is — on GaAs (εr 12.9) ρ/λ_g = 0.1 at {0.1 * EmConstants.C0 / (diam * Math.Sqrt(12.9)) / 1e9:F0} GHz.");
        Console.WriteLine();
        Console.WriteLine($"({sw.Elapsed.TotalSeconds:F1} s)");
    }

    /// <summary>Two slivers, each inward from its own edge.</summary>
    private static double SliverMeanPair(Seg i, V2 ni, Seg j, V2 nj, double w, double tau)
    {
        static (double X0, double X1, double Y0, double Y1) Box(Seg s, double w, V2 n)
        {
            var a = s.A; var b = s.B; var c = a + w * n; var d = b + w * n;
            double[] xs = [a.X, b.X, c.X, d.X], ys = [a.Y, b.Y, c.Y, d.Y];
            return (xs.Min(), xs.Max(), ys.Min(), ys.Max());
        }
        var bi = Box(i, w, ni); var bj = Box(j, w, nj);
        double sum = 0;
        foreach (var (x, wx) in Rule(bi.X0, bi.X1, 8, true, true, 10))
            foreach (var (y, wy) in Rule(bi.Y0, bi.Y1, 6, false, false))
                sum += wx * wy * RectangleIntegrals.InverseAtOffset(bj.X0 - x, bj.X1 - x, bj.Y0 - y, bj.Y1 - y, tau);
        double ai = (bi.X1 - bi.X0) * (bi.Y1 - bi.Y0), aj = (bj.X1 - bj.X0) * (bj.Y1 - bj.Y0);
        return sum / (ai * aj);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // A.2 — the planar oracle
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private const double Um = 1e-6, Gold = 4.1e7;

    /// <summary>A square via under test: centre, side, and the level span it joins.</summary>
    internal sealed record ViaSpec(double Cx, double Cy, double Side, int Lower, int Upper);

    internal sealed record Fixture(string Name, List<PlanarPolygon> M1, List<PlanarPolygon> M2, List<ViaSpec> Vias,
                                   List<(PlanarPolygon Strip, int Level)> PortStrips);

    private static PlanarPolygon R(double x0, double y0, double x1, double y1) =>
        new([new EmPoint(x0 * Um, y0 * Um), new EmPoint(x1 * Um, y0 * Um), new EmPoint(x1 * Um, y1 * Um), new EmPoint(x0 * Um, y1 * Um)]);

    /// <summary>
    /// The fixtures. Every one is a LOOP: a port sheet from the ground plane up to a pad edge (a 2 µm ground-via strip
    /// across the whole edge, driven as one gap), the pad, the via(s) under test, and the ground plane back. Palace's
    /// lumped port across the same sheet is the same excitation, so nothing is de-embedded on either side.
    /// </summary>
    internal static Fixture FixtureNamed(string name) => name switch
    {
        // A 60 µm square backside via in a 130 × 100 µm Metal1 pad; 23 µm of pad between port sheet and via.
        "backside" => new("backside", [R(0, -50, 130, 50)], [], [new ViaSpec(80, 0, 60, PlanarVia.GroundTerminal, 0)],
                          [(R(0, -50, 2, 50), 0)]),
        // A 6 µm Metal1–Metal2 post: a 20 µm Metal1 strip from the port sheet to a 14 µm pad, the post, and a Metal2 strip on
        // to a backside via strip (a second 2 µm ground sheet at its far end) — so the loop closes through the post.
        "post" => new("post", [R(0, -10, 60, 10)], [R(46, -10, 120, 10)], [new ViaSpec(53, 0, 6, 0, 1)],
                      [(R(0, -10, 2, 10), 0)]),
        // Five 60 µm backside vias at a 100 µm pitch under a 520 × 100 µm pad.
        "fence" => new("fence", [R(0, -50, 520, 50)], [],
                       Enumerable.Range(0, 5).Select(k => new ViaSpec(80 + 100 * k, 0, 60, PlanarVia.GroundTerminal, 0)).ToList(),
                       [(R(0, -50, 2, 50), 0)]),
        // The control: the backside loop closed by a 2 µm gold sheet across the whole far edge instead of a via — a shape on
        // which a solid and a wall model are the same thing, so its planar–3D difference is the loop's, not the via's.
        "control" => new("control", [R(0, -50, 130, 50)], [], [], [(R(0, -50, 2, 50), 0)]),
        _ => throw new ArgumentException(name),
    };

    /// <summary>The ring of slivers and the interior, as the via's polygons. Corner cells go with the x-directed walls.</summary>
    private static List<PlanarPolygon> Footprint(ViaSpec v, double w)
    {
        double x0 = v.Cx - v.Side / 2, x1 = v.Cx + v.Side / 2, y0 = v.Cy - v.Side / 2, y1 = v.Cy + v.Side / 2;
        if (w <= 0) return [R(x0, y0, x1, y1)];                 // today's footprint: the square, nothing drawn inside it
        return [R(x0, y0, x1, y0 + w), R(x0, y1 - w, x1, y1), R(x0, y0 + w, x0 + w, y1 - w), R(x1 - w, y0 + w, x1, y1 - w),
                R(x0 + w, y0 + w, x1 - w, y1 - w)];
    }

    internal static PlanarProblem Problem(Fixture fx, double wUm, double viaSigma, double fMax)
    {
        var stack = SyntheticMmicChip.Stack;
        if (Environment.GetEnvironmentVariable("PCM7_NOTAND") is not null)
            stack = new LayerStack(Termination.Pec, [new MediumLayer(100e-6, new EmMaterial(12.9, 0)), new MediumLayer(3e-6, new EmMaterial(2.7, 0))],
                                   Termination.Air);
        var layers = new List<PlanarConductorLayer> { new("M1", fx.M1, Gold, 2e-6, stack.InterfaceZ[1]) };
        if (fx.M2.Count > 0) layers.Add(new("M2", fx.M2, Gold, 3e-6, stack.TopZ));
        var vias = new List<PlanarVia>();
        foreach (var (strip, lvl) in fx.PortStrips) vias.Add(new PlanarVia(PlanarVia.GroundTerminal, lvl, [strip], 0));
        if (fx.Name == "post" && Environment.GetEnvironmentVariable("PCM7_STACKED") is not null)
        {
            // the far ground sheet as two stacked strips (ground → Metal1 → Metal2) on a Metal1 landing: no via crosses the
            // Metal1 interface, so no ẑẑ pair is split
            layers[0] = layers[0] with { Polygons = [.. fx.M1, R(100, -10, 120, 10)] };
            vias.Add(new PlanarVia(PlanarVia.GroundTerminal, 0, [R(118, -10, 120, 10)], 0));
            vias.Add(new PlanarVia(0, 1, [R(118, -10, 120, 10)], 0));
        }
        else if (fx.Name == "post") vias.Add(new PlanarVia(PlanarVia.GroundTerminal, 1, [R(118, -10, 120, 10)], 0));
        if (fx.Name == "control") vias.Add(new PlanarVia(PlanarVia.GroundTerminal, 0, [R(128, -50, 130, 50)], viaSigma));
        foreach (var v in fx.Vias) vias.Add(new PlanarVia(v.Lower, v.Upper, Footprint(v, wUm), viaSigma));
        var slab = Environment.GetEnvironmentVariable("PCM7_NOTAND") is not null ? new GroundedSlab(100e-6, new EmMaterial(12.9, 0)) : GroundedSlab.GaAsStarter;
        return new PlanarProblem(layers, slab, fMax, null, stack, vias);
    }

    /// <summary>What a vertical basis is, for the projection.</summary>
    private enum Role { Other, Port, Interior, Rim }

    private sealed record VClass(Role Role, int Via, int Wall, double Along, double Weight);

    /// <summary>Classify every basis: port sheet, a via's interior, or a via's rim sliver (which wall, the cell's length
    /// along it).</summary>
    private static VClass[] Classify(PlanarMesh mesh, Fixture fx, double wUm)
    {
        var res = new VClass[mesh.Bases.Count];
        double tol = 1e-9;
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bb = mesh.Bases[b];
            res[b] = new VClass(Role.Other, -1, -1, 0, 0);
            if (bb.Direction != PlanarBasisDirection.Z) continue;
            var c = mesh.Cells[bb.CellA];
            double x = c.CenterX / Um, y = c.CenterY / Um;
            if (fx.PortStrips.Any(p => In(p.Strip, c)) && bb.LayerIndex == fx.PortStrips.First(p => In(p.Strip, c)).Level) { res[b] = res[b] with { Role = Role.Port }; continue; }
            for (int v = 0; v < fx.Vias.Count; v++)
            {
                var s = fx.Vias[v];
                double x0 = s.Cx - s.Side / 2, x1 = s.Cx + s.Side / 2, y0 = s.Cy - s.Side / 2, y1 = s.Cy + s.Side / 2;
                if (x < x0 || x > x1 || y < y0 || y > y1) continue;
                int wall = wUm <= 0 ? -1 : y < y0 + wUm - tol ? 0 : y > y1 - wUm + tol ? 1 : x < x0 + wUm - tol ? 2 : x > x1 - wUm + tol ? 3 : -1;
                double along = wall <= 1 ? c.Width : c.Height;
                res[b] = new VClass(wall < 0 ? Role.Interior : Role.Rim, v, wall, along, 0);
                break;
            }
        }
        return res;
    }

    private static bool In(PlanarPolygon p, PlanarCell c)
    {
        double xs0 = p.Outer.Min(v => v.X), xs1 = p.Outer.Max(v => v.X), ys0 = p.Outer.Min(v => v.Y), ys1 = p.Outer.Max(v => v.Y);
        return c.CenterX > xs0 && c.CenterX < xs1 && c.CenterY > ys0 && c.CenterY < ys1;
    }

    /// <summary>A reduced basis: each column a combination of mesh bases.</summary>
    private sealed record Columns(List<(int B, double W)[]> Cols, int[] PortCols, List<(int Col, Complex Extra)> Loss);

    private enum Model { Solid, Wall, FreeRim }

    private static Columns Build(VClass[] cls, Fixture fx, Model model, double wUm, double ell, Func<double, Complex> etaC)
    {
        var cols = new List<(int, double)[]>();
        var ports = new List<int>();
        var loss = new List<(int, Complex)>();
        var walls = new Dictionary<(int Via, int Wall), List<(int B, double Along)>>();
        for (int b = 0; b < cls.Length; b++)
        {
            var c = cls[b];
            switch (c.Role)
            {
                case Role.Other: cols.Add([(b, 1.0)]); break;
                case Role.Port: ports.Add(cols.Count); cols.Add([(b, 1.0)]); break;
                case Role.Interior: if (model == Model.Solid) cols.Add([(b, 1.0)]); break;
                case Role.Rim:
                    if (model == Model.Solid) cols.Add([(b, 1.0)]);
                    else if (model == Model.FreeRim)
                    {
                        loss.Add((cols.Count, 0));           // filled per frequency from Along
                        cols.Add([(b, 1.0)]);
                    }
                    else
                    {
                        if (!walls.TryGetValue((c.Via, c.Wall), out var l)) walls[(c.Via, c.Wall)] = l = [];
                        l.Add((b, c.Along));
                    }
                    break;
            }
        }
        foreach (var ((v, wall), list) in walls.OrderBy(k => k.Key.Via).ThenBy(k => k.Key.Wall))
        {
            double e = list.Sum(t => t.Along);
            loss.Add((cols.Count, ell / e));
            cols.Add(list.Select(t => (t.B, t.Along / e)).ToArray());
        }
        return new Columns(cols, ports.ToArray(), loss);
    }

    /// <summary>Z_in = 1/(bᵀ Zr⁻¹ b), b = 1 on every port-sheet basis (one gap source across the whole sheet).</summary>
    private static Complex Zin(Mat<Complex> z, Columns c, Func<int, Complex> lossAt)
    {
        int n = c.Cols.Count;
        var zr = new Mat<Complex>(n, n);
        for (int a = 0; a < n; a++)
            for (int b = 0; b <= a; b++)
            {
                Complex s = 0;
                foreach (var (i, wi) in c.Cols[a])
                    foreach (var (j, wj) in c.Cols[b]) s += wi * wj * z[i, j];
                zr[a, b] = s; zr[b, a] = s;
            }
        foreach (var (col, _) in c.Loss) zr[col, col] += lossAt(col);
        var rhs = new Vec<Complex>(n);
        foreach (int p in c.PortCols) rhs[p] = 1.0;
        var sys = PlanarSystem.Wrap(zr);
        sys.Factor();
        var x = sys.Solve(rhs);
        Complex cur = 0;
        foreach (int p in c.PortCols) cur += x[p];
        return 1.0 / cur;
    }

    private static Mat<Complex> Fill(PlanarProblem problem, PlanarMesh mesh, double fHz, bool lossy)
    {
        var st = PlanarFillSettings.Default with { ConductorLoss = lossy ? PlanarConductorLoss.For(problem) : null };
        var cores = PlanarFill.BuildCores(mesh, st);
        var levels = PlanarLevels.From(problem);
        var fk = PlanarFrequencyKernel.Fit(problem, fHz);
        var sys = PlanarSystem.BuildMultiLevel(cores, fk.Set!.For(cores), levels, 2 * Math.PI * fHz);
        return sys.Matrix;
    }

    private static void Oracle(string name)
    {
        var fx = FixtureNamed(name);
        double[] freqs = (Environment.GetEnvironmentVariable("PCM7_FREQS") ?? "1,5,10,20,40").Split(',')
                         .Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) * 1e9).ToArray();
        double wUm = double.Parse(Environment.GetEnvironmentVariable("PCM7_W") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
        int[] across = (Environment.GetEnvironmentVariable("PCM7_ACROSS") ?? (name == "fence" ? "10,20" : "20,40"))
                       .Split(',').Select(int.Parse).ToArray();
        var stack = SyntheticMmicChip.Stack;
        double ell = fx.Vias.Count == 0 ? 100e-6 : fx.Vias[0].Lower == PlanarVia.GroundTerminal ? stack.InterfaceZ[1] : stack.TopZ - stack.InterfaceZ[1];

        Console.WriteLine($"## {name}: w = {wUm} µm, via length {ell / Um:F1} µm");
        foreach (int mca in across)
        {
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: mca);
            var pGold = Problem(fx, wUm, Gold, 40e9);
            var pPec = Problem(fx, wUm, 0, 40e9);
            var mesh = SurfaceMesher.Mesh(pGold, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            var meshPec = SurfaceMesher.Mesh(pPec, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            if (mesh.Bases.Count != meshPec.Bases.Count) throw new InvalidOperationException("the two meshes differ");
            var cls = Classify(mesh, fx, wUm);
            int nVia = cls.Count(c => c.Role is Role.Interior or Role.Rim), nRim = cls.Count(c => c.Role == Role.Rim),
                nPort = cls.Count(c => c.Role == Role.Port);
            double minCell = mesh.Cells.Min(c => Math.Min(c.Width, c.Height)) / Um;
            Console.WriteLine($"### min cells across {mca}: N {mesh.Bases.Count}, via bases {nVia} ({nRim} rim slivers), port bases {nPort}, smallest cell edge {minCell:F2} µm");
            Console.WriteLine();
            Console.WriteLine("| f GHz | model | unknowns | Z_in (Ω) | L (pH) | R (mΩ) | via R (mΩ) | s |");
            Console.WriteLine("|---|---|---|---|---|---|---|---|");
            foreach (double f in freqs)
            {
                var sw = Stopwatch.StartNew();
                double w = 2 * Math.PI * f;
                var zGold = Fill(pGold, mesh, f, true);
                var zPec = Fill(pPec, meshPec, f, true);
                double fillS = sw.Elapsed.TotalSeconds;
                // The via's outer face per unit (ℓ/e): CL1.2's barrel with the WHOLE footprint's A and P, η_c·coth(γ·A/P), so a
                // wall set's DC limit is ℓ/(σA) exactly and a thick via's is the one-sided η_c.
                double side = fx.Vias.Count == 0 ? 0 : fx.Vias[0].Side * Um;
                Complex eta = fx.Vias.Count == 0 ? 0
                    : PlanarSurfaceImpedance.Barrel(Gold, 1.0, side * side, 4 * side, w) * (4 * side);
                foreach (var model in wUm > 0 && fx.Vias.Count > 0 ? new[] { Model.Solid, Model.Wall, Model.FreeRim } : new[] { Model.Solid })
                {
                    var cols = Build(cls, fx, model, wUm, ell, _ => 0);
                    Complex zPecIn = Zin(zPec, cols, _ => 0);
                    Complex zIn;
                    if (model == Model.Solid) zIn = Zin(zGold, cols, _ => 0);
                    else
                    {
                        var lossOf = new Dictionary<int, Complex>();
                        if (model == Model.Wall) foreach (var (col, lOverE) in cols.Loss) lossOf[col] = lOverE.Real * eta;
                        else
                            foreach (var (col, _) in cols.Loss)
                            {
                                int bi = cols.Cols[col][0].B;
                                var c = cls[bi]; var cell = mesh.Cells[mesh.Bases[bi].CellA];
                                bool corner = cell.Width <= wUm * Um * (1 + 1e-9) && cell.Height <= wUm * Um * (1 + 1e-9);
                                lossOf[col] = ell / (corner ? 2 * c.Along : c.Along) * eta;
                            }
                        zIn = Zin(zPec, cols, col => lossOf[col]);
                    }
                    Console.WriteLine($"| {f / 1e9:F0} | {model} | {cols.Cols.Count} | {zIn.Real:F5}{(zIn.Imaginary >= 0 ? "+" : "−")}j{Math.Abs(zIn.Imaginary):F5} | " +
                                      $"{zIn.Imaginary / w * 1e12:F3} | {zIn.Real * 1e3:F3} | {(zIn.Real - zPecIn.Real) * 1e3:F3} | {(model == Model.Solid ? fillS : sw.Elapsed.TotalSeconds):F1} |");
                    Console.Out.Flush();
                }
            }
            Console.WriteLine();
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Part B — the fixtures through the production path: SurfaceMesher's walls and PlanarBandFill's wall block
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>A port strip stays solid: a 1 nm dent makes it non-convex, so R-pcm7-3 declines it.</summary>
    private static PlanarPolygon Dent(PlanarPolygon p)
    {
        var o = p.Outer; var a = o[0]; var b = o[1];
        var mid = new EmPoint(0.5 * (a.X + b.X), 0.5 * (a.Y + b.Y) + 1e-9);
        return new PlanarPolygon([a, mid, .. o.Skip(1)]);
    }

    private static void Production(string name)
    {
        var fx = FixtureNamed(name);
        double[] freqs = (Environment.GetEnvironmentVariable("PCM7_FREQS") ?? "1,10,40").Split(',')
                         .Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) * 1e9).ToArray();
        int mca = int.Parse(Environment.GetEnvironmentVariable("PCM7_ACROSS") ?? "20");
        var stack = SyntheticMmicChip.Stack;
        double ell = fx.Vias[0].Lower == PlanarVia.GroundTerminal ? stack.InterfaceZ[1] : stack.TopZ - stack.InterfaceZ[1];
        Console.WriteLine($"## {name} through the production path, {mca} across");
        Console.WriteLine();
        Console.WriteLine("| f GHz | mesh | N | walls | Z_in (Ω) | L (pH) | R (mΩ) | via R (mΩ) | s |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
        PlanarProblem Prob(double sigma) => DentedProblem(fx, sigma);
        var bcs = Environment.GetEnvironmentVariable("PCM7_BC") is { } only
            ? [Enum.Parse<PlanarBoundaryCells>(only)] : new[] { PlanarBoundaryCells.Staircase, PlanarBoundaryCells.Band };
        foreach (var bc in bcs)
        {
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: mca)
            { BoundaryCells = bc, ViaWalls = Environment.GetEnvironmentVariable("PCM7_NOWALLS") is null };
            var pG = Prob(Gold); var pP = Prob(0);
            var mesh = SurfaceMesher.Mesh(pG, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            var meshP = SurfaceMesher.Mesh(pP, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            // the port: every vertical (non-wall) basis on a port strip
            var portB = new List<int>();
            for (int b = 0; b < mesh.Bases.Count; b++)
            {
                var bb = mesh.Bases[b];
                if (bb.Direction != PlanarBasisDirection.Z || bb.IsWall) continue;
                var c = mesh.Cells[bb.CellA];
                if (fx.PortStrips.Any(ps => ps.Level == bb.LayerIndex && In(ps.Strip, c))) portB.Add(b);
            }
            foreach (double f in freqs)
            {
                var sw = Stopwatch.StartNew();
                Complex zg = ZinProd(pG, mesh, f, portB), zp = ZinProd(pP, meshP, f, portB);
                double w = 2 * Math.PI * f;
                Console.WriteLine($"| {f / 1e9:F0} | {bc} | {mesh.Bases.Count} | {mesh.Bases.Count(b => b.IsWall)} | " +
                                  $"{zg.Real:F5}{(zg.Imaginary >= 0 ? "+" : "−")}j{Math.Abs(zg.Imaginary):F5} | {zg.Imaginary / w * 1e12:F3} | " +
                                  $"{zg.Real * 1e3:F3} | {(zg.Real - zp.Real) * 1e3:F3} | {sw.Elapsed.TotalSeconds:F1} |");
                Console.Out.Flush();
            }
        }
    }

    /// <summary>The fixture as the production rows solve it: its port strips dented so they stay solid.</summary>
    private static PlanarProblem DentedProblem(Fixture fx, double sigma)
    {
        var p = Problem(fx, 0, sigma, 40e9);
        var vias = p.Vias!.Select(v => v.SigmaSm == 0 && v.Polygons.Count == 1 && v.Polygons[0].Outer.Count == 4
                                       && Math.Abs(v.Polygons[0].Outer[1].X - v.Polygons[0].Outer[0].X) < 3e-6
                                       ? v with { Polygons = [Dent(v.Polygons[0])] } : v).ToList();
        return p with { Vias = vias };
    }

    internal static Complex ZinProd(PlanarProblem problem, PlanarMesh mesh, double f, List<int> port)
    {
        var st = PlanarFillSettings.Default with
        {
            ConductorLoss = Environment.GetEnvironmentVariable("PCM7_LOSSLESS") is null ? PlanarConductorLoss.For(problem) : null,
            TrackFactorizationResidual = Environment.GetEnvironmentVariable("PCM7_RESID") is not null,
        };
        var levels = PlanarLevels.From(problem);
        var fk = PlanarFrequencyKernel.Fit(problem, f);
        PlanarSystem sys;
        if (PlanarBandMesh.HasBand(mesh))
        {
            var bc = PlanarBandFill.BuildCores(mesh, st);
            sys = PlanarSystem.BuildMultiLevel(bc, fk.Set!.For(bc.GridCores), levels, 2 * Math.PI * f);
        }
        else
        {
            var cores = PlanarFill.BuildCores(mesh, st);
            sys = PlanarSystem.BuildMultiLevel(cores, fk.Set!.For(cores), levels, 2 * Math.PI * f);
        }
        if (Environment.GetEnvironmentVariable("PCM7_DIAG") is not null)
        {
            var zm = sys.Matrix;
            string Kind(int b) => mesh.Bases[b].IsWall ? "wall" : mesh.Bases[b].Direction == PlanarBasisDirection.Z ? "via" :
                                  mesh.Bases[b].IsEdge ? "band" : "grid";
            var worst = new List<(double R, int I, int J)>();
            for (int i = 0; i < zm.RowCount; i++)
                for (int j = 0; j <= i; j++)
                    worst.Add((Math.Abs(zm[i, j].Real), i, j));
            foreach (var g in worst.GroupBy(t => $"{Kind(t.I)}×{Kind(t.J)}"))
            {
                var top = g.MaxBy(t => t.R);
                double maxIm = g.Max(t => Math.Abs(zm[t.I, t.J].Imaginary));
                Console.WriteLine($"  {g.Key}: max |Re| {top.R:E3} at ({top.I},{top.J}) = {zm[top.I, top.J]}, max |Im| in the block {maxIm:E3}");
            }
        }
        Mat<Complex>? zcopy = Environment.GetEnvironmentVariable("PCM7_POWER") is not null ? sys.Matrix : null;
        var rhs = new Vec<Complex>(mesh.Bases.Count);
        foreach (int b in port) rhs[b] = 1.0;
        sys.Factor();
        var x = sys.Solve(rhs);
        if (Environment.GetEnvironmentVariable("PCM7_RESID") is not null)
            Console.WriteLine($"  residual {sys.LastResidual:E2}, growth {sys.Factorization?.GrowthFactor:E2}, smallest pivot ratio {sys.Factorization?.SmallestPivotRatio:E2}");
        if (zcopy is { } zc)
        {
            string Kind(int b) => mesh.Bases[b].IsWall ? "wall" : mesh.Bases[b].Direction == PlanarBasisDirection.Z ? "via" :
                                  mesh.Bases[b].IsEdge ? "band" : "grid";
            var acc = new Dictionary<string, double>();
            for (int i = 0; i < zc.RowCount; i++)
                for (int j = 0; j < zc.RowCount; j++)
                {
                    double pw = (Complex.Conjugate(x[i]) * zc[i, j].Real * x[j]).Real;
                    var k = string.CompareOrdinal(Kind(i), Kind(j)) <= 0 ? $"{Kind(i)}×{Kind(j)}" : $"{Kind(j)}×{Kind(i)}";
                    acc[k] = acc.GetValueOrDefault(k) + pw;
                }
            Complex cur0 = 0; foreach (int b in port) cur0 += x[b];
            Console.WriteLine($"  power x^H Re(Z) x by block (total {acc.Values.Sum():E3}; |I|² = {cur0.Magnitude * cur0.Magnitude:E3}):");
            foreach (var (k, v) in acc.OrderByDescending(kv => Math.Abs(kv.Value))) Console.WriteLine($"    {k}: {v:E3}");
        }
        Complex cur = 0;
        foreach (int b in port) cur += x[b];
        return 1.0 / cur;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // PCM-7b — the partial-face strip: a 45° line on GaAs, Band against Staircase at several meshes, one frequency per solve
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Strip()
    {
        double[] freqs = (Environment.GetEnvironmentVariable("PCM7_FREQS") ?? "0.5,1").Split(',')
                         .Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) * 1e9).ToArray();
        var runs = (Environment.GetEnvironmentVariable("PCM7_RUNS") ?? "Staircase:2,Band:2,Staircase:4,Band:4,Band:8,Staircase:16")
                   .Split(',').Select(r => (Bc: Enum.Parse<PlanarBoundaryCells>(r.Split(':')[0]), Across: int.Parse(r.Split(':')[1]))).ToArray();
        // ZLine(72 µm, 45°, 500 µm feeds, 300 µm oblique): the centre line offset by w/2, mitred
        double w = 72, th = Math.PI / 4;
        (double X, double Y)[] c = [(0, 0), (500, 0), (500 + 300 * Math.Cos(th), 300 * Math.Sin(th)), (1000 + 300 * Math.Cos(th), 300 * Math.Sin(th))];
        var left = new List<EmPoint>(); var right = new List<EmPoint>();
        for (int i = 0; i < c.Length; i++)
        {
            (double X, double Y) U((double X, double Y) a, (double X, double Y) b) { double l = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)); return ((b.X - a.X) / l, (b.Y - a.Y) / l); }
            var dIn = i > 0 ? U(c[i - 1], c[i]) : U(c[0], c[1]);
            var dOut = i < c.Length - 1 ? U(c[i], c[i + 1]) : dIn;
            (double X, double Y) lIn = (-dIn.Y, dIn.X), lOut = (-dOut.Y, dOut.X);
            double bx = lIn.X + lOut.X, by = lIn.Y + lOut.Y, bl = Math.Sqrt(bx * bx + by * by); bx /= bl; by /= bl;
            double k = 0.5 * w / (bx * lIn.X + by * lIn.Y);
            left.Add(new EmPoint((c[i].X + k * bx) * Um, (c[i].Y + k * by) * Um));
            right.Add(new EmPoint((c[i].X - k * bx) * Um, (c[i].Y - k * by) * Um));
        }
        right.Reverse();
        var poly = new PlanarPolygon([.. right, .. left]);
        var problem = new PlanarProblem([new PlanarConductorLayer("Metal1", [poly], Gold, 3e-6, 100e-6)], GroundedSlab.GaAsStarter, freqs.Max());
        PlanarPort[] ports = [new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0, 0),
                              new(2, new EmPoint(c[3].X * Um, c[3].Y * Um), PlanarPortSide.MaxX, 50.0, 0)];
        var results = new Dictionary<(string, double), Complex[]>();
        Console.WriteLine("| mesh | f GHz | N | S11 | S21 | s |");
        Console.WriteLine("|---|---|---|---|---|---|");
        foreach (var (bc, across) in runs)
            foreach (double f in freqs)
            {
                var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: across)
                { BoundaryCells = bc, EdgeMesh = false };
                var sw = Stopwatch.StartNew();
                var r = new PlanarKernel().Solve(problem, ms, ports, [f], new PlanarSolveSettings());
                var sv = r.Data["S"].ComplexValues;
                string key = $"{bc} {across}";
                results[(key, f)] = [sv[0], sv[1], sv[2], sv[3]];
                Console.WriteLine($"| {key} | {f / 1e9:G3} | {r.MeshReport.UnknownCount} | {sv[0].Real:F5}{(sv[0].Imaginary >= 0 ? "+" : "−")}j{Math.Abs(sv[0].Imaginary):F5} | " +
                                  $"{sv[2].Magnitude:F6} ∠{sv[2].Phase * 180 / Math.PI:F3}° | {sw.Elapsed.TotalSeconds:F1} |");
                Console.Out.Flush();
            }
        var refKey = $"{runs[^1].Bc} {runs[^1].Across}";
        Console.WriteLine();
        Console.WriteLine($"| mesh | f GHz | VSWR S11 / S22 vs {refKey} | max abs dS |");
        Console.WriteLine("|---|---|---|---|");
        foreach (var (bc, across) in runs.SkipLast(1))
            foreach (double f in freqs)
            {
                var a = results[($"{bc} {across}", f)]; var b = results[(refKey, f)];
                double v1 = RfCore.RfHelpers.VswrFromGamma(a[0], b[0]), v2 = RfCore.RfHelpers.VswrFromGamma(a[3], b[3]);
                double d = Enumerable.Range(0, 4).Max(k => (a[k] - b[k]).Magnitude);
                Console.WriteLine($"| {bc} {across} | {f / 1e9:G3} | {v1:F4} / {v2:F4} | {d:E2} |");
            }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Part B — the production mesher's walls, mesh only
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void MeshCheck()
    {
        Console.WriteLine("| mesh | boundary | N | vertical (walls) | band elements | conducts | s |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var name in new[] { "backside", "post", "fence" })
        {
            var fx = FixtureNamed(name);
            var p = DentedProblem(fx, Gold);
            foreach (var bc in new[] { PlanarBoundaryCells.Staircase, PlanarBoundaryCells.Band })
            {
                var sw = Stopwatch.StartNew();
                var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 10) { BoundaryCells = bc };
                var r = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth);
                Row(name, bc, r.Mesh, sw);
                foreach (var n in r.Notes.Where(n => n.Contains("Wall"))) Console.WriteLine("  note: " + n);
            }
        }
        var chip = SyntheticMmicChip.Build(SyntheticMmicChipSpec.S);
        var full = chip.ToProblem(10e9);
        {
            var ms0 = new PlanarMeshSettings { LocalGrid = true };
            var m0 = SurfaceMesher.Mesh(full, ms0, PlanarEdgeReference.LocalConductorWidth, ports: chip.Ports()).Mesh;
            var m1 = SurfaceMesher.Mesh(full, ms0 with { BoundaryCells = PlanarBoundaryCells.Band }, PlanarEdgeReference.LocalConductorWidth, ports: chip.Ports()).Mesh;
            int[] Pieces(PlanarMesh m)
            {
                var par = Enumerable.Range(0, m.Cells.Count).ToArray();
                int F(int x) { while (par[x] != x) x = par[x] = par[par[x]]; return x; }
                foreach (var b in m.Bases) par[F(b.CellA)] = F(b.CellB);
                return Enumerable.Range(0, m.Cells.Count).Select(F).ToArray();
            }
            var p0 = Pieces(m0); var p1 = Pieces(m1);
            {
                // horizontal-only pieces of the wall mesh: does each wall foot reach a grid cell on its own level?
                var par = Enumerable.Range(0, m1.Cells.Count).ToArray();
                int F(int x) { while (par[x] != x) x = par[x] = par[par[x]]; return x; }
                foreach (var b in m1.Bases) if (b.Direction != PlanarBasisDirection.Z) par[F(b.CellA)] = F(b.CellB);
                var hasGrid = new HashSet<int>();
                for (int i = 0; i < m1.Cells.Count; i++) if (!m1.Cells[i].IsBand) hasGrid.Add(F(i));
                int bad = 0;
                foreach (var b in m1.Bases.Where(b => b.IsWall))
                    foreach (int c in new[] { b.CellA, b.CellB })
                        if (!hasGrid.Contains(F(c)) && bad++ < 6)
                        {
                            var cc = m1.Cells[c];
                            int sz = Enumerable.Range(0, m1.Cells.Count).Count(i => F(i) == F(c));
                            Console.WriteLine($"  wall foot not joined to the grid: L{cc.LayerIndex} ({cc.CentroidX * 1e6:F2}, {cc.CentroidY * 1e6:F2}) µm, its piece {sz} elements; edge {b.EdgeStart!.Value.X * 1e6:F2},{b.EdgeStart!.Value.Y * 1e6:F2}");
                        }
                Console.WriteLine($"  wall feet not joined: {bad}");
            }
            var at0 = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < m0.Cells.Count; i++) { var c = m0.Cells[i]; for (int x = c.IX; x < Math.Max(c.IX1, c.IX + 1); x++) for (int y = c.IY; y < Math.Max(c.IY1, c.IY + 1); y++) at0[(c.LayerIndex, x, y)] = p0[i]; }
            var split = new Dictionary<int, HashSet<int>>();
            var where = new Dictionary<int, (double, double, int)>();
            for (int i = 0; i < m1.Cells.Count; i++)
            {
                var c = m1.Cells[i]; if (c.IsBand) continue;
                int gx0 = Array.BinarySearch(m0.GridX.ToArray(), c.CenterX); gx0 = gx0 >= 0 ? gx0 : ~gx0 - 1;
                int gy0 = Array.BinarySearch(m0.GridY.ToArray(), c.CenterY); gy0 = gy0 >= 0 ? gy0 : ~gy0 - 1;
                if (!at0.TryGetValue((c.LayerIndex, gx0, gy0), out int q)) continue;
                if (!split.TryGetValue(q, out var set)) split[q] = set = [];
                if (set.Add(p1[i])) where[p1[i]] = (c.CenterX * 1e6, c.CenterY * 1e6, c.LayerIndex);
            }
            var merged = new Dictionary<int, HashSet<int>>();
            foreach (var (q, set) in split) foreach (int k in set) { if (!merged.TryGetValue(k, out var ms)) merged[k] = ms = []; ms.Add(q); }
            Console.WriteLine($"  staircase pieces split: {split.Count(kv => kv.Value.Count > 1)}; wall-mesh pieces joining several staircase pieces: {merged.Count(kv => kv.Value.Count > 1)}");
            foreach (var (q, set) in split.Where(kv => kv.Value.Count > 1).Take(3))
                Console.WriteLine($"  staircase piece split into {set.Count}: " + string.Join("; ", set.Select(k => $"({where[k].Item1:F1}, {where[k].Item2:F1}) L{where[k].Item3}, {p1.Count(v => v == k)} cells")));
        }
        foreach (var (bc, walls) in new[] { (PlanarBoundaryCells.Staircase, false), (PlanarBoundaryCells.Band, false), (PlanarBoundaryCells.Band, true) })
        {
            var sw = Stopwatch.StartNew();
            var r = SurfaceMesher.Mesh(full, new PlanarMeshSettings { LocalGrid = true, BoundaryCells = bc, ViaWalls = walls },
                                       PlanarEdgeReference.LocalConductorWidth, ports: chip.Ports());
            Row($"fixture S 1.4 mm, local grid{(walls ? ", walls" : "")}", bc, r.Mesh, sw);
            if (walls)
                foreach (var n in r.Notes.Where(n => n.Contains("Wall"))) Console.WriteLine("  note: " + n);
        }

        static void Row(string name, PlanarBoundaryCells bc, PlanarMesh m, Stopwatch sw)
        {
            int z = m.Bases.Count(b => b.Direction == PlanarBasisDirection.Z), walls = m.Bases.Count(b => b.IsWall);
            var parent = Enumerable.Range(0, m.Cells.Count).ToArray();
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            var used = new bool[m.Cells.Count];
            foreach (var b in m.Bases) { used[b.CellA] = used[b.CellB] = true; parent[Find(b.CellA)] = Find(b.CellB); }
            int comps = Enumerable.Range(0, m.Cells.Count).Where(i => used[i]).Select(Find).Distinct().Count();
            string conducts = $"{comps} piece(s), {used.Count(u => !u)} cell(s) in no basis";
            foreach (var g in Enumerable.Range(0, m.Cells.Count).Where(i => used[i]).GroupBy(Find))
                if (g.All(i => m.Cells[i].IsBand))
                {
                    var c0 = m.Cells[g.First()];
                    int nWall = m.Bases.Count(b => b.IsWall && g.Contains(b.CellA));
                    Console.WriteLine($"  band-only piece: {g.Count()} elements on level {c0.LayerIndex} near ({c0.CentroidX * 1e6:F1}, {c0.CentroidY * 1e6:F1}) µm, {nWall} walls");
                }
            Console.WriteLine($"| {name} | {bc} | {m.Bases.Count:N0} | {z:N0} ({walls:N0}) | {m.Cells.Count(c => c.IsBand):N0} | {conducts} | {sw.Elapsed.TotalSeconds:F1} |");
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // A.3 — unknowns on fixture S
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Count()
    {
        var chip = SyntheticMmicChip.Build(SyntheticMmicChipSpec.S);
        var full = chip.ToProblem(10e9);
        var ms = new PlanarMeshSettings { LocalGrid = true };
        var ports = chip.Ports();
        PlanarMeshReport Mesh(PlanarProblem p) => SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth, ports: ports);
        var sw = Stopwatch.StartNew();
        var solid = Mesh(full);
        int vSolid = solid.Mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z);
        // Backside vias removed: their footprint lines and vertical bases go, the 80 µm pad stays metal.
        var noBackside = full with { Vias = full.Vias!.Where(v => !v.ToGround).ToList() };
        var nb = Mesh(noBackside);
        // Posts removed as well (the 6 µm posts and the region), for the bound on what the remaining vias cost.
        var noVias = full with { Vias = [] };
        var nv = Mesh(noVias);
        int backsideBases = solid.Mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z && b.AttachesToGround);
        Console.WriteLine("| mesh | N | vertical bases | s |");
        Console.WriteLine("|---|---|---|---|");
        Console.WriteLine($"| S 1.4 mm, local grid, solid vias (today) | {solid.UnknownCount:N0} | {vSolid:N0} ({backsideBases:N0} backside) | {sw.Elapsed.TotalSeconds:F1} |");
        Console.WriteLine($"| backside vias' footprints removed (pads kept) | {nb.UnknownCount:N0} | {nb.Mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z):N0} | |");
        Console.WriteLine($"| every via's footprint removed | {nv.UnknownCount:N0} | 0 | |");
        // The non-ground group is the posts and the region together; split it by polygon size.
        var post = full.Vias!.First(v => !v.ToGround);
        double Side(PlanarPolygon q) => q.Outer.Max(v => v.X) - q.Outer.Min(v => v.X);
        var noRegion = full with { Vias = full.Vias!.Select(v => v.ToGround ? v : v with { Polygons = v.Polygons.Where(q => Side(q) < 100e-6).ToList() }).ToList() };
        var noPosts = full with { Vias = full.Vias!.Select(v => v.ToGround ? v : v with { Polygons = v.Polygons.Where(q => Side(q) >= 100e-6).ToList() }).ToList() };
        var nr = Mesh(noRegion); var np = Mesh(noPosts);
        Console.WriteLine($"| the region's footprint removed (both levels kept) | {nr.UnknownCount:N0} | {nr.Mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z):N0} | |");
        Console.WriteLine($"| the 80 posts' footprints removed (pads kept) | {np.UnknownCount:N0} | {np.Mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z):N0} | |");
        int n = chip.Backside.Count;
        Console.WriteLine();
        Console.WriteLine($"{n} backside octagons. A wall via adds per octagon 8 wall bases + 8 fan spokes + 8 outline edges + the ring that " +
                          "joins the outline to the grid (estimated 2 triangles per outline edge on each side, ≈ 24 edges), and removes the " +
                          "grid rooftops that ring and footprint replace — not subtracted here, so the estimate is high.");
        int perVia = 8 + 8 + 8 + 24;
        Console.WriteLine($"Wall estimate: {nb.UnknownCount:N0} + {n} × {perVia} = {nb.UnknownCount + n * perVia:N0}.");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Part B gate — every via example with walls: Band with walls against Band with walls off, through EmRunService.Run (what
    // `circuitrf em` calls), one solve at a time, on a COPY of the examples, the sweep cut to start, centre and stop.
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Examples(string? only)
    {
        string root = Environment.GetEnvironmentVariable("PCM7_EXAMPLES") ?? throw new InvalidOperationException("set PCM7_EXAMPLES to a copy of examples/");
        string results = Path.Combine(Path.GetTempPath(), "pcm7-results");
        var cache = new CircuitRF.Design.Layout.TechnologyCache();
        Console.WriteLine("| Example | walls | N no walls | s | N walls | s | worst VSWR (reflection) | at | worst ΔS | at |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var cem in Directory.EnumerateFiles(root, "*.cem", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (only is not null && !only.Split(',').Any(o => cem.Contains(o, StringComparison.OrdinalIgnoreCase))) continue;
            string ex = Path.GetRelativePath(root, cem);
            CircuitRF.Design.Layout.Em.EmSetup setup;
            try { setup = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(cem); } catch { continue; }
            if (setup.Is3D || setup.IsThermal) continue;
            string? cws = null;
            for (var d = Path.GetDirectoryName(cem); d is not null && cws is null; d = Path.GetDirectoryName(d))
                cws = Directory.EnumerateFiles(d, "*.cws").FirstOrDefault();
            var res = CircuitRF.Design.Layout.Em.EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, cache);
            if (res.Source is not { } source) continue;
            var drawn = setup.PlanarMesh;
            setup.PlanarMesh = drawn with { BoundaryCells = PlanarBoundaryCells.Band };
            var pre = CircuitRF.Design.Layout.Em.EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            int walls = pre.PlanarMesh?.Mesh.Bases.Count(b => b.IsWall) ?? 0;
            if (walls == 0)
            {
                string why = pre.PlanarMesh?.Notes.FirstOrDefault(n => n.StartsWith("Wall vias")) ?? pre.Refusal ?? "not refused";
                Console.Error.WriteLine($"{ex}: no wall ({why})"); setup.PlanarMesh = drawn; continue;
            }
            if (Environment.GetEnvironmentVariable("PCM7_LIST") is not null)
            {
                // the plan only: which setups carry walls, at what N, and what the mesher said about them
                Console.WriteLine($"| {ex} | {walls} | — | | {pre.PlanarMesh!.UnknownCount:N0} | | | | | |");
                foreach (var note in pre.PlanarMesh.Notes.Where(n => n.StartsWith("Wall vias"))) Console.Error.WriteLine($"  {ex}: {note}");
                setup.PlanarMesh = drawn; continue;
            }

            var f = setup.Frequency;
            setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(f.StartExpr, f.StopExpr, 3, f.Kind, f.StartUnit, f.StopUnit);
            (CircuitRF.Design.Layout.Em.EmRunResult R, double S) Solve(bool wallsOn)
            {
                setup.PlanarMesh = drawn with { BoundaryCells = PlanarBoundaryCells.Band, ViaWalls = wallsOn };
                var sw = Stopwatch.StartNew();
                var r = CircuitRF.Design.Layout.Em.EmRunService.Run(setup, source, results);
                Console.Error.WriteLine($"{ex} walls {wallsOn}: {r.Status} in {sw.Elapsed.TotalSeconds:F0} s{(r.Error is { } e ? ": " + e : "")}");
                return (r, sw.Elapsed.TotalSeconds);
            }
            var (nw, tn) = Solve(false);
            var (wl, tw) = Solve(true);
            setup.PlanarMesh = drawn;
            static string Trim7(string? s) => s is null ? "" : (s.Length > 120 ? s[..120] + "…" : s).Replace('|', '/');
            string Cell(CircuitRF.Design.Layout.Em.EmRunResult r) => r.Status == CircuitRF.Design.Layout.Em.EmRunStatus.Ok
                ? $"{r.PlanarMesh?.UnknownCount:N0}" : $"{r.Status}: {Trim7(r.Error)}";
            if (nw.Data?["S"] is not { } ss || wl.Data?["S"] is not { } sb)
            {
                Console.WriteLine($"| {ex} | {walls} | {Cell(nw)} | {tn:F0} | {Cell(wl)} | {tw:F0} | — | | — | |");
                continue;
            }
            int n = ss.Axes[1].Length, nf = ss.Axes[0].Length;
            double vswr = 1, dS = 0; string vAt = "", dAt = "";
            for (int fi = 0; fi < nf; fi++)
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        var a = ss.ComplexValues[(fi * n + i) * n + j]; var b = sb.ComplexValues[(fi * n + i) * n + j];
                        string where = $"S{i + 1}{j + 1} @ {ss.Axes[0].Values[fi] / 1e9:G4} GHz";
                        if (i == j) { double v = RfCore.RfHelpers.VswrFromGamma(a, b); if (v > vswr) { vswr = v; vAt = where; } }
                        double d = (a - b).Magnitude; if (d > dS) { dS = d; dAt = where; }
                    }
            Console.WriteLine($"| {ex} | {walls} | {Cell(nw)} | {tn:F0} | {Cell(wl)} | {tw:F0} | {vswr:F4} | {vAt} | {dS:F4} | {dAt} |");
            Console.Out.Flush();
        }
    }
}

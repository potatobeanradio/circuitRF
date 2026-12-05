// BST-13 — the band's cross-level entries at close level spacing (docs/briefs/brief-bst-13-cross-level-band-remainder.md).
// One test per claim. The sampled reference at Δz = 3, 6 and 20 µm, the fill times and the rotation oracle are
// tools/PcmBandSpike --bst13, recorded in src/Engine/Mom/RESOLVED.md §BST-13.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

/// <summary>The closed form's off switch is process-wide: these run alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Bst13SeamCollection { public const string Name = "BST-13 seams"; }

[Collection(Bst13SeamCollection.Name)]
public sealed class Bst13CrossLevelBandTests(ITestOutputHelper output)
{
    private const double F = 30e9;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Poly(IEnumerable<Pt> um) => new(um.Select(p => P(p.X, p.Y)).ToList());
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    /// <summary>100 µm GaAs and a 3 µm dielectric between Metal1 (100 µm) and Metal2 (103 µm): a 45° Z line on Metal2
    /// over a straight Metal1 line (PCM-6b's crossing, no via).</summary>
    private static PlanarProblem Crossing()
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(3e-6, new EmMaterial(6.8, 0.001))],
            Termination.Air);
        var m1 = new PlanarConductorLayer("Metal1", [Rect(150, 104, 800, 176)], 4.1e7, 1e-6, 100e-6);
        var m2 = new PlanarConductorLayer("Metal2", [Poly(PcmBandMeshes.ZLine(72, 45, 300, 400))], 4.1e7, 2e-6, 103e-6);
        return new PlanarProblem([m1, m2], GroundedSlab.GaAsStarter, F, null, stack);
    }

    /// <summary>Coarse — two cells across, no edge fan — so the elements are long beside the 3 µm spacing and the fills stay
    /// small.</summary>
    private static PlanarMesh MeshOf(PlanarProblem p) => SurfaceMesher.Mesh(p,
        new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = false, Auto = false, EdgeMesh = false,
                                 MinCellsAcrossConductor = 2 },
        PlanarEdgeReference.LocalConductorWidth).Mesh;

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The closed form's inner integral
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary><c>∫∫ (1, x′ − ox, y′ − oy) dS′ / √(ρ² + c²)</c> over a triangle and a quadrilateral, at real offsets: the
    /// real-arithmetic form, the complex form at a real argument and a 64×64-panel Gauss rule agree, for points inside,
    /// outside and on an edge's line.</summary>
    [Fact]
    public void InverseMoments_AtARealOffset_AreTheComplexForm_AndAQuadrature()
    {
        EmPoint[][] rings = [[P(0, 0), P(30, 4), P(9, 21)], [P(0, 0), P(40, 0), P(44, 12), P(-3, 9)]];
        double worstC = 0, worstQ = 0;
        foreach (var ring in rings)
            foreach (var (x, y) in new[] { (10.0, 6.0), (60.0, -20.0), (20.0, 0.0), (-5.0, 30.0) })
                foreach (double c in new[] { 0.5e-6, 3e-6, 20e-6 })
                {
                    double ox = x * 1e-6, oy = y * 1e-6;
                    var (r0, rx, ry) = PolygonIntegrals.InverseMomentsAtOffset(ring, ox, oy, c);
                    var (c0, cx, cy) = PolygonIntegrals.InverseMomentsAtComplexOffset(ring, ox, oy, c);
                    Complex q0 = 0, qx = 0, qy = 0;
                    foreach (var (px, py, w) in PanelNodes(ring, 0.5e-6, 8))
                    {
                        double dx = px - ox, dy = py - oy, g = w / Math.Sqrt(dx * dx + dy * dy + c * c);
                        q0 += g; qx += g * dx; qy += g * dy;
                    }
                    double s = Math.Abs(r0) * 1e-6;
                    worstC = Math.Max(worstC, Math.Max((r0 - c0).Magnitude / Math.Abs(r0),
                                                       Math.Max((rx - cx).Magnitude, (ry - cy).Magnitude) / s));
                    worstQ = Math.Max(worstQ, Math.Max((r0 - q0).Magnitude / Math.Abs(r0),
                                                       Math.Max((rx - qx).Magnitude, (ry - qy).Magnitude) / s));
                }
        output.WriteLine($"real against complex {worstC:E2}, against quadrature {worstQ:E2}");
        Assert.True(worstC < 1e-12, $"real against complex {worstC:E2}");
        Assert.True(worstQ < 1e-8, $"against quadrature {worstQ:E2}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gate (a) — a cross-level band entry against a reference
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The vector 3×3 of a cross-level band pair — the longest band element on Metal2 and the support under it on Metal1, 3 µm
    /// apart — against the same extracted terms plus the remainder on panels of Δz/2: the closed form within 1e-6 of the
    /// entry's largest (8.2e-8 measured), where the product rule on the whole remainder (BST-12's) misses gate (a)'s 1e-4
    /// (1.56e-4 measured).
    /// </summary>
    [Fact, Trait("Category", "Benchmark")]   // 6–8 s in Debug: two fills, or a sampled reference
    public void ACrossLevelBandPair_IsTheReference_WhereTheProductRuleIsNot()
    {
        var p = Crossing();
        var mesh = MeshOf(p);
        var st = PlanarFillSettings.Default;
        var cores = PlanarBandFill.BuildCores(mesh, st);
        var set = PlanarFrequencyKernel.Fit(p, F).Set!.For(cores.GridCores);
        var levels = PlanarLevels.From(p);
        var sup = cores.Supports;
        int Under(int i) => Enumerable.Range(0, sup.Length).Where(k => sup[k].Layer == 0)
                                      .MinBy(k => Math.Pow(sup[k].Ox - sup[i].Ox, 2) + Math.Pow(sup[k].Oy - sup[i].Oy, 2));
        double Gap(int i) => Math.Sqrt(Math.Pow(sup[Under(i)].Ox - sup[i].Ox, 2) + Math.Pow(sup[Under(i)].Oy - sup[i].Oy, 2));
        int s = Enumerable.Range(0, sup.Length).Where(i => sup[i].Layer == 1 && sup[i].Cell >= 0 && mesh.Cells[sup[i].Cell].IsBand
                                                            && cores.SupportOfCell[sup[i].Cell] == i && Gap(i) < 0.5 * sup[i].Diam)
                          .MaxBy(i => sup[i].Diam);
        var a = sup[s];
        int c = Under(s);
        var b = sup[c];
        var q = new double[9 * cores.Kernels];
        PlanarBandFill.SingularMoments(a, b, false, st, cores.Kernels > 2, q);

        Complex[] Shipped(bool direct)
        {
            PlanarBandFill.BandScaleImagesOffForTest = !direct;
            try
            {
                var ka = new Complex[9];
                PlanarBandFill.PairKernel(cores, s, c, PlanarBandFill.BandPairings.Resolve(cores, set, levels), -1, q, ka);
                return ka;
            }
            finally { PlanarBandFill.BandScaleImagesOffForTest = false; }
        }

        // the reference: the whole kernel of the same fit, its remainder exact on panels of Δz/2
        double za = levels.Of(1), zb = levels.Of(0), dz = za - zb;
        double thr = st.ShallowImageCells * sup.Where(x => x.Cell >= 0 && mesh.Cells[x.Cell].IsBand).Max(x => x.Diam);
        var tw = set.GetWhole(GreensKernel.VectorPotential, za, zb, thr).With(st.Order, cores.RhoFloorM);
        var an = PanelNodes(a.Ring, dz / 2, 3); var cn = PanelNodes(b.Ring, dz / 2, 3);
        // the remainder sampled once at Δz/200 and read linearly — interpolation error ~(1/200)²/8 of its curvature scale
        double h = dz / 200, rhoMax = a.Diam + b.Diam + Math.Sqrt(Math.Pow(a.Ox - b.Ox, 2) + Math.Pow(a.Oy - b.Oy, 2));
        var table = new Complex[(int)(rhoMax / h) + 2];
        for (int k = 0; k < table.Length; k++) table[k] = tw.Remainder(Math.Max(k * h, cores.RhoFloorM));
        Complex Rem(double rho) { double t = rho / h; int k = (int)t; double f = t - k; return table[k] + f * (table[k + 1] - table[k]); }
        var rr = new Complex[9];
        foreach (var (x, y, wa) in an)
        {
            Complex s0 = 0, s1 = 0, s2 = 0;
            foreach (var (cx, cy, wc) in cn)
            {
                Complex g = Rem(Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy))) * wc;
                s0 += g; s1 += g * (cx - b.Ox); s2 += g * (cy - b.Oy);
            }
            double ua = x - a.Ox, va = y - a.Oy;
            Complex[] row = [s0, s1, s2];
            for (int j = 0; j < 3; j++) { rr[j] += wa * row[j]; rr[3 + j] += wa * ua * row[j]; rr[6 + j] += wa * va * row[j]; }
        }
        var want = new Complex[9];
        for (int k = 0; k < 9; k++)
        {
            want[k] = tw.Inverse * q[k] + tw.Log * q[9 + k] + rr[k];
            if (cores.Kernels > 2 && tw.ExtractsLinear) want[k] += tw.Linear * q[18 + k];
        }
        if (tw.ExtractsConstant) want[0] += tw.Constant * a.Area * b.Area;

        double scale = want.Max(z => z.Magnitude);
        double Err(Complex[] got) => got.Zip(want).Max(t => (t.First - t.Second).Magnitude) / scale;
        double closed = Err(Shipped(true)), rule = Err(Shipped(false));
        output.WriteLine($"element {a.Diam * 1e6:F1} µm over {b.Diam * 1e6:F1} µm ({an.Count} × {cn.Count} nodes), Δz {dz * 1e6:F1} µm: closed form {closed:E2}, " +
                         $"product rule {rule:E2} of the entry's largest");
        Assert.True(closed < 1e-6, $"closed form {closed:E2}");
        Assert.True(rule > 1e-4, $"product rule {rule:E2}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gate (c) — what the closed form may not touch
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>On a two-level band mesh, the band-scale threshold moves entries that touch a band element and nothing
    /// else: every entry between two grid bases is bit-identical with it off, and most cross-level band entries move.</summary>
    [Fact, Trait("Category", "Benchmark")]   // 6–8 s in Debug: two fills, or a sampled reference
    public void TheBandScaleThreshold_MovesOnlyBandEntries()
    {
        var p = Crossing();
        var mesh = MeshOf(p);
        var levels = PlanarLevels.From(p);
        double w = 2 * Math.PI * F;
        BlockLowerMatrix Fill(bool on)
        {
            PlanarBandFill.BandScaleImagesOffForTest = !on;
            try
            {
                var cores = PlanarBandFill.BuildCores(mesh);
                var set = PlanarFrequencyKernel.Fit(p, F).Set!.For(cores.GridCores);
                return PlanarBandFill.FillMultiLevelLower(cores, set, levels, w);
            }
            finally { PlanarBandFill.BandScaleImagesOffForTest = false; }
        }
        var on = Fill(true); var off = Fill(false);
        bool Band(int i) => mesh.Bases[i].IsEdge || mesh.Cells[mesh.Bases[i].CellA].IsBand || mesh.Cells[mesh.Bases[i].CellB].IsBand;
        int n = mesh.Bases.Count, moved = 0, grid = 0, crossBand = 0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
            {
                bool changed = on.Lower(i, j) != off.Lower(i, j);
                if (!Band(i) && !Band(j)) { if (changed) grid++; continue; }
                if (mesh.Bases[i].LayerIndex == mesh.Bases[j].LayerIndex) continue;
                crossBand++;
                if (changed) moved++;
            }
        output.WriteLine($"N {n}: {moved} of {crossBand} cross-level band entries moved; {grid} grid entries moved");
        Assert.Equal(0, grid);
        Assert.True(moved > crossBand / 2, $"{moved} of {crossBand}");
    }

    /// <summary>Gauss nodes on panels of a convex polygon's quads (a triangle as the quad with a repeated vertex), each
    /// parametric axis split so no panel side is longer than <paramref name="h"/>.</summary>
    private static List<(double X, double Y, double W)> PanelNodes(EmPoint[] ring, double h, int n)
    {
        var list = new List<(double, double, double)>();
        EmPoint[] q = ring.Length == 3 ? [ring[1], ring[2], ring[0], ring[0]] : ring;
        double L(EmPoint u, EmPoint v) => Math.Sqrt((u.X - v.X) * (u.X - v.X) + (u.Y - v.Y) * (u.Y - v.Y));
        int mu = Math.Max(1, (int)Math.Ceiling(Math.Max(L(q[0], q[1]), L(q[3], q[2])) / h));
        int mv = Math.Max(1, (int)Math.Ceiling(Math.Max(L(q[0], q[3]), L(q[1], q[2])) / h));
        var (gx, gw) = Legendre.Nodes(n);
        for (int pu = 0; pu < mu; pu++)
            for (int pv = 0; pv < mv; pv++)
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        double xi = (pu + 0.5 * (1 + gx[i])) / mu, et = (pv + 0.5 * (1 + gx[j])) / mv;
                        double jw = 0.25 * gw[i] * gw[j] / (mu * mv);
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
}

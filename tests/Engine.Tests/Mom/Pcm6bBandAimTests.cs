// PCM-6b Part B — the band in the accelerated solve (brief-pcm-6b-band-on-layered-stacks-and-aim.md). Small fixtures, one
// frequency; the 45° line, the chamfered patch and the large board are measured with tools/PcmBandSpike --pcm6b aim and
// recorded in src/Engine/Mom/RESOLVED.md §PCM-6b.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm6bBandAimTests(ITestOutputHelper output)
{
    private const double F = 10e9;
    private static readonly GroundedSlab GaAs = GroundedSlab.GaAsStarter;
    private static double Omega => 2 * Math.PI * F;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    // coarse across (two cells, no edge fan) so the dense reference stays small in Debug; the shipped AIM settings, on lines
    // long enough (a 12 mm oblique section, against a near radius of six λ_g/20 supports ≈ 5 mm) that a good part of every
    // matrix is FAR and the projection is what is tested. The product meshes are measured by tools/PcmBandSpike --pcm6b aim.
    private static readonly PlanarMeshSettings Coarse =
        new() { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = false, Auto = false, EdgeMesh = false,
                MinCellsAcrossConductor = 2 };
    private static readonly PlanarAimSettings Narrow = new() { KeepNearExact = true };

    private static PlanarMesh MeshOf(PlanarProblem p) => SurfaceMesher.Mesh(p, Coarse, PlanarEdgeReference.LocalConductorWidth).Mesh;

    /// <summary>A delta gap: every rooftop crossing the left feed's gridline nearest 60 µm.</summary>
    private static Vec<Complex> Gap(PlanarMesh mesh)
    {
        var xs = new List<(int B, double X)>();
        for (int b = 0; b < mesh.Bases.Count; b++)
            if (mesh.Bases[b].Direction == PlanarBasisDirection.X && mesh.Cells[mesh.Bases[b].CellA].LayerIndex == mesh.Cells[mesh.Bases[0].CellA].LayerIndex
                && mesh.Cells[mesh.Bases[b].CellA].XMax < 150e-6)
                xs.Add((b, mesh.Cells[mesh.Bases[b].CellA].XMax));
        double gx = xs.Select(t => t.X).OrderBy(x => Math.Abs(x - 60e-6)).First();
        var rhs = new Vec<Complex>(mesh.Bases.Count);
        foreach (var (b, x) in xs) if (x == gx) rhs[b] = 1.0;
        return rhs;
    }

    private static double RelDiff(Vec<Complex> a, Vec<Complex> b)
    {
        double d = 0, m = 0;
        for (int i = 0; i < a.Count; i++) { d = Math.Max(d, (a[i] - b[i]).Magnitude); m = Math.Max(m, a[i].Magnitude); }
        return d / m;
    }

    /// <summary>
    /// Gate 1 (small) — the 45° line on GaAs, one level: the accelerated operator on the band against the dense band fill,
    /// the same delta gap. |ΔI|/max|I| and GMRES's iteration count, beside the same line's staircase (grid) figure.
    /// </summary>
    [Fact]
    public void B1_OnOneLevel_AcceleratedAgreesWithDense_OnTheBand()
    {
        var p = PcmBandMeshes.Problem([PcmBandMeshes.ZLine(72, 45, 600, 12000)], GaAs, F);
        var pair = PlanarKernelPair.Fit(GaAs, F);
        var aim = Narrow;
        var st = PlanarFillSettings.Default;

        var mesh = MeshOf(p);
        Assert.True(PlanarBandMesh.HasBand(mesh));
        var dense = PlanarSystem.Build(PlanarBandFill.BuildCores(mesh, st), pair.VectorPotential, pair.Scalar, Omega);
        dense.Factor();
        var rhs = Gap(mesh);
        var iDense = dense.Solve(rhs);
        var band = PlanarBandFill.BuildCores(mesh, st, geometryOnlyGrid: true);
        var op = PlanarAimOperator.Build(PlanarAimGeometry.Build(band, GaAs.HeightM, aim), pair.VectorPotential, pair.Scalar, Omega);
        double d = RelDiff(iDense, op.Solve(rhs));

        // the staircase of the same line, the grid's own figure on the same structure
        var stair = SurfaceMesher.Mesh(p, Coarse with { BoundaryCells = PlanarBoundaryCells.Staircase }, PlanarEdgeReference.LocalConductorWidth).Mesh;
        var sd = PlanarSystem.Build(PlanarFill.BuildCores(stair, st), pair.VectorPotential, pair.Scalar, Omega);
        sd.Factor();
        var srhs = Gap(stair);
        var sop = PlanarAimOperator.Build(PlanarFill.BuildGeometryOnlyCores(stair, st), pair.VectorPotential, pair.Scalar, Omega,
                                          GaAs.HeightM, aim);
        double ds = RelDiff(sd.Solve(srhs), sop.Solve(srhs));

        double nearFraction = (double)op.Report.NearEntries / ((double)mesh.Bases.Count * mesh.Bases.Count);
        output.WriteLine($"band N {mesh.Bases.Count}, near {nearFraction:P0} of Z: |ΔI|/max|I| {d:E2}, {op.LastIterations} iterations; " +
                         $"staircase N {stair.Bases.Count}: {ds:E2}, {sop.LastIterations} iterations");
        Assert.True(nearFraction < 0.5, $"near {nearFraction:P0}: the far field is barely used");
        Assert.True(d < 1e-5, $"band {d:E2}");
        Assert.True(d < 10 * ds, $"band {d:E2} against the staircase's own {ds:E2}");
    }

    /// <summary>Gate 2 — on a band mesh the accelerated operator's GRID near entries are the grid-only operator's, bit for
    /// bit: the seam between the band's near entries and the grid's moves none of the grid's.</summary>
    [Fact]
    public void B2_TheGridsNearEntries_AreTodaysBitForBit()
    {
        var p = PcmBandMeshes.Problem([PcmBandMeshes.ZLine(72, 45, 600, 12000)], GaAs, F);
        var pair = PlanarKernelPair.Fit(GaAs, F);
        var aim = Narrow;
        var mesh = MeshOf(p);
        var band = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default, geometryOnlyGrid: true);
        var withBand = PlanarAimOperator.Build(PlanarAimGeometry.Build(band, GaAs.HeightM, aim), pair.VectorPotential, pair.Scalar, Omega);
        var gridOnly = PlanarAimOperator.Build(band.GridCores, pair.VectorPotential, pair.Scalar, Omega, GaAs.HeightM, aim);
        int compared = 0, differ = 0;
        for (int gi = 0; gi < band.GridBasisCount; gi++)
            for (int gj = gi; gj < band.GridBasisCount; gj++)
            {
                int i = band.BasisOfGrid[gi], j = band.BasisOfGrid[gj];
                if (!withBand.IsNear(i, j) || !gridOnly.IsNear(gi, gj)) continue;
                compared++;
                if (withBand.NearExactAt(i, j) != gridOnly.NearExactAt(gi, gj)) differ++;
            }
        output.WriteLine($"{compared} grid near entries compared, {differ} differ");
        Assert.True(compared > 100);
        Assert.Equal(0, differ);
    }

    /// <summary>
    /// R-6b-7 — the bordered operator on a two-level band mesh with a via (the crossing of Pcm6bBandGeneralKernelTests):
    /// band rows in the horizontal prefix, the via border unchanged, against the dense general-kernel band fill.
    /// </summary>
    [Fact]
    public void B3_TheBorderedOperator_OnATwoLevelBandWithAVia_AgreesWithDense()
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(3e-6, new EmMaterial(6.8, 0.001))],
            Termination.Air);
        var m1 = new PlanarConductorLayer("Metal1", [Rect(150, 104, 800, 176)], 4.1e7, 1e-6, 100e-6);
        var m2 = new PlanarConductorLayer("Metal2",
            [new PlanarPolygon(PcmBandMeshes.ZLine(72, 45, 300, 12000).Select(q => P(q.X, q.Y)).ToList()), Rect(700, 90, 800, 190)],
            4.1e7, 2e-6, 103e-6);
        var p = new PlanarProblem([m1, m2], GaAs, F, null, stack, [new PlanarVia(0, 1, [Rect(730, 120, 770, 160)], 4.1e7)]);
        var mesh = MeshOf(p);
        var levels = PlanarLevels.From(p);
        var st = PlanarFillSettings.Default;
        var set = PlanarFrequencyKernel.Fit(p, F).Set!;

        var dc = PlanarBandFill.BuildCores(mesh, st);
        var dense = PlanarSystem.BuildMultiLevel(dc, set.For(dc.GridCores), levels, Omega);
        dense.Factor();
        // the gap on Metal2's first feed
        var rhs = new Vec<Complex>(mesh.Bases.Count);
        var feed = Enumerable.Range(0, mesh.Bases.Count).Where(b => mesh.Bases[b].Direction == PlanarBasisDirection.X
            && mesh.Bases[b].LayerIndex == 1 && mesh.Cells[mesh.Bases[b].CellA].XMax < 150e-6).ToList();
        double gx = feed.Select(b => mesh.Cells[mesh.Bases[b].CellA].XMax).OrderBy(x => Math.Abs(x - 60e-6)).First();
        foreach (int b in feed) if (mesh.Cells[mesh.Bases[b].CellA].XMax == gx) rhs[b] = 1.0;
        var iDense = dense.Solve(rhs);

        var ac = PlanarBandFill.BuildCores(mesh, st, geometryOnlyGrid: true);
        var geo = PlanarAimGeometry.Build(ac, GaAs.HeightM, Narrow);
        var op = PlanarBorderedAimOperator.Build(geo, set.For(ac.GridCores), levels, Omega);
        double d = RelDiff(iDense, op.Solve(rhs));
        {   // DBG
            var dz = PlanarSystem.BuildMultiLevel(dc, set.For(dc.GridCores), levels, Omega).Matrix;
            int nn = mesh.Bases.Count;
            var cols = new Complex[nn][];
            for (int j = 0; j < nn; j++) { var e = new Complex[nn]; e[j] = 1; cols[j] = op.Multiply(e); }
            double zmax = 0; for (int i = 0; i < nn; i++) for (int j = 0; j < nn; j++) zmax = Math.Max(zmax, dz[i, j].Magnitude);
            var groups = new Dictionary<string, (int n, double worst)>();
            for (int i = 0; i < nn; i++) for (int j = 0; j < nn; j++)
            {
                double e = (cols[j][i] - dz[i, j]).Magnitude / zmax;
                var bi = mesh.Bases[i]; var bj = mesh.Bases[j];
                bool vi = bi.Direction == PlanarBasisDirection.Z, vj = bj.Direction == PlanarBasisDirection.Z;
                string k = (vi || vj ? "border" : geo.IsNear(i, j) ? "near" : "far") + $" L{bi.LayerIndex}{bj.LayerIndex} " + (bi.IsEdge ? "b" : "g") + (bj.IsEdge ? "b" : "g");
                var g = groups.GetValueOrDefault(k); groups[k] = (g.n + 1, Math.Max(g.worst, e));
            }
            foreach (var kv in groups.OrderByDescending(x => x.Value.worst).Take(6)) output.WriteLine($"DBG {kv.Key}: {kv.Value.n}, worst {kv.Value.worst:E2}");
            var x2 = dense.Solve(rhs);
            var dd = PlanarSystem.BuildMultiLevel(dc, set.For(dc.GridCores), levels, Omega); dd.Factor();
            {
                var xo = op.Solve(rhs);
                double Res(Func<int, int, Complex> z, Vec<Complex> x) { double r = 0, b2 = 0; for (int i = 0; i < nn; i++) { Complex acc = 0; for (int j = 0; j < nn; j++) acc += z(i, j) * x[j]; r += (acc - rhs[i]).Magnitude * (acc - rhs[i]).Magnitude; b2 += rhs[i].Magnitude * rhs[i].Magnitude; } return Math.Sqrt(r / b2); }
                output.WriteLine($"DBG residuals: dense x under dz {Res((i, j) => dz[i, j], iDense):E2}, under op {Res((i, j) => cols[j][i], iDense):E2}; op x under op {Res((i, j) => cols[j][i], xo):E2}, under dz {Res((i, j) => dz[i, j], xo):E2}; |dx| {RelDiff(iDense, xo):E2}");
                int worstK = 0; double wv = 0; for (int k = 0; k < nn; k++) { double v = (iDense[k] - xo[k]).Magnitude; if (v > wv) { wv = v; worstK = k; } }
                var wb = mesh.Bases[worstK];
                output.WriteLine($"DBG worst unknown {worstK} {wb.Direction} L{wb.LayerIndex} edge {wb.IsEdge}: dense {iDense[worstK]}, op {xo[worstK]}");
            }
            output.WriteLine($"DBG rebuilt dense vs first dense {RelDiff(iDense, dd.Solve(rhs)):E2}; op residual {op.LastResidual:E2} its {op.LastIterations}");
        }
        double nh = op.Report.HorizontalCount, nearFraction = op.Report.NearEntries / (nh * nh);
        output.WriteLine($"N {mesh.Bases.Count} ({mesh.Bases.Count(b => b.IsEdge)} band, {op.Report.VerticalCount} vias): " +
                         $"near {nearFraction:P0} of Z_hh, |ΔI|/max|I| {d:E2}, {op.LastIterations} iterations");
        Assert.True(nearFraction < 0.6, $"near {nearFraction:P0}: the far field is barely used");
        Assert.True(d < 1e-4, $"{d:E2}");
    }

    /// <summary>
    /// BST-12 — a post's verticals on the two-level band sit in the bordered operator's dense border with the dense band
    /// fill's own entries, every one finite: a 45° line on two levels with a post along part of it. The line has no grid
    /// cell, which once left the vertical derivative's table spaced on 0 and every far entry NaN. ~4 min in Debug (N 3,190,
    /// 202 band verticals, the dense fill and the operator both).
    /// </summary>
    [Fact, Trait("Category", "Benchmark")]
    public void Bst12_TheBorder_CarriesABandVertical_AsTheDenseFillDoes()
    {
        var stack = new LayerStack(Termination.Pec, [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002))], Termination.Air);
        static PlanarPolygon Diag(double half, double from, double to)
        {
            double c = Math.Sqrt(0.5);
            EmPoint Q(double u, double v) => P(c * (u - v), c * (u + v));
            return new([Q(from, -half), Q(to, -half), Q(to, half), Q(from, half)]);
        }
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [Diag(10, 0, 160)], 4.1e7, 3e-6, 100e-6),
             new PlanarConductorLayer("Metal2", [Diag(10, 0, 160)], 4.1e7, 3e-6, 106e-6)],
            GaAs, F, null, stack, [new PlanarVia(0, 1, [Diag(8, 60, 100)], 4.1e7)]);
        var mesh = SurfaceMesher.Mesh(p, Coarse with { TwoLevelBand = true }, PlanarEdgeReference.LocalConductorWidth).Mesh;
        var bandV = Enumerable.Range(0, mesh.Bases.Count).Where(b => PlanarBandMesh.IsBandVertical(mesh, mesh.Bases[b])).ToList();
        Assert.NotEmpty(bandV);

        var levels = PlanarLevels.From(p);
        var st = PlanarFillSettings.Default;
        var set = PlanarFrequencyKernel.Fit(p, F).Set!;
        var dc = PlanarBandFill.BuildCores(mesh, st);
        var dense = PlanarBandFill.FillMultiLevelLower(dc, set.For(dc.GridCores), levels, Omega);
        var ac = PlanarBandFill.BuildCores(mesh, st, geometryOnlyGrid: true);
        var op = PlanarBorderedAimOperator.Build(PlanarAimGeometry.Build(ac, GaAs.HeightM, Narrow), set.For(ac.GridCores), levels, Omega);
        double worst = 0, scale = 0;
        foreach (int v in bandV)
            for (int j = 0; j < mesh.Bases.Count; j++)
            {
                Complex d = dense[v, j];
                Assert.True(double.IsFinite(d.Real) && double.IsFinite(d.Imaginary), $"Z[{v}, {j}] = {d}");
                scale = Math.Max(scale, d.Magnitude);
                worst = Math.Max(worst, (op.ExactAt(v, j) - d).Magnitude);
            }
        output.WriteLine($"N {mesh.Bases.Count}, {bandV.Count} band verticals: worst |Δ| {worst:E2} of {scale:E2}");
        Assert.True(worst <= 1e-12 * scale, $"{worst:E2} of {scale:E2}");
    }
}

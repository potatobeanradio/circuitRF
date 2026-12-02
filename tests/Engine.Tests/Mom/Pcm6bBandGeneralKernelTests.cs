// PCM-6b — the band on the general kernel (brief-pcm-6b-band-on-layered-stacks-and-aim.md, Part A). One test per claim, no
// solve longer than one frequency. The rotation oracle on the MMIC stack, MCurve and the every-example rerun are measured
// with tools/PcmBandSpike --pcm6b and recorded in src/Engine/Mom/RESOLVED.md §PCM-6b.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm6bBandGeneralKernelTests(ITestOutputHelper output)
{
    private const double F = 10e9;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Poly(IEnumerable<Pt> um) => new(um.Select(p => P(p.X, p.Y)).ToList());
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static readonly PlanarMeshSettings Band = new() { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = false };

    /// <summary>100 µm GaAs, a 0.2 µm cover (εr 7) on the metal level, air above — MIM-8's thin layer, on one level.</summary>
    private static PlanarProblem CoveredLine(double deg)
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(0.2e-6, new EmMaterial(7.0, 0.001))],
            Termination.Air);
        return new PlanarProblem(
            [new PlanarConductorLayer("Metal", [Poly(PcmBandMeshes.ZLine(72, deg, 300, 400))], 4.1e7, 2e-6, 100e-6)],
            GroundedSlab.GaAsStarter, F, null, stack);
    }

    /// <summary>100 µm GaAs and a 3 µm dielectric (εr 6.8) between Metal1 (100 µm) and Metal2 (103 µm): a 45° Z line on
    /// Metal2 crossing a straight Metal1 line, whose far end climbs to a Metal2 pad through a via.</summary>
    private static PlanarProblem Crossing(bool via = true)
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(3e-6, new EmMaterial(6.8, 0.001))],
            Termination.Air);
        var m1 = new PlanarConductorLayer("Metal1", [Rect(150, 104, 800, 176)], 4.1e7, 1e-6, 100e-6);
        var m2 = new PlanarConductorLayer("Metal2", [Poly(PcmBandMeshes.ZLine(72, 45, 300, 400)), Rect(700, 90, 800, 190)],
                                          4.1e7, 2e-6, 103e-6);
        return new PlanarProblem([m1, m2], GroundedSlab.GaAsStarter, F, null, stack,
            via ? [new PlanarVia(0, 1, [Rect(730, 120, 770, 160)], 4.1e7)] : null);
    }

    /// <summary>The 45° Z line on one level over GaAs, its left feed grounded through a via to the plane (a ground
    /// attachment — the via kind an interdigital filter's fingers carry).</summary>
    private static PlanarProblem GroundedLine() => new(
        [new PlanarConductorLayer("Metal", [Poly(PcmBandMeshes.ZLine(72, 45, 300, 400))], 4.1e7, 2e-6, 100e-6)],
        GroundedSlab.GaAsStarter, F, Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(100, -20, 140, 20)], 4.1e7)]);

    private static PlanarMesh MeshOf(PlanarProblem p, PlanarMeshSettings st) =>
        SurfaceMesher.Mesh(p, st, PlanarEdgeReference.LocalConductorWidth).Mesh;

    private static (PlanarBandCores Cores, PlanarKernelSet Set, PlanarLevels Levels) Cores(PlanarProblem p, PlanarMesh mesh)
    {
        var cores = PlanarBandFill.BuildCores(mesh);
        var set = PlanarFrequencyKernel.Fit(p, F).Set!.For(cores.GridCores);
        return (cores, set, PlanarLevels.From(p));
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-6b-1 — the shallow image's polygon closed form
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>∫∫ dS′/√(ρ² + b²) on a rectangle, as a polygon, against MIM-8's rectangle closed form: observation points
    /// inside, outside and on an edge's line, real and complex depths.</summary>
    [Fact]
    public void ShallowImage_PolygonClosedForm_IsTheRectangles()
    {
        EmPoint[] ring = [P(0, 0), P(18, 0), P(18, 7), P(0, 7)];
        double worst = 0;
        foreach (var (x, y) in new[] { (5.0, 3.0), (17.9, 0.1), (25.0, -4.0), (-3.0, 3.5), (9.0, 7.0), (18.0, 12.0) })
            foreach (var b in new Complex[] { 0.4e-6, new(0.13e-6, 0.02e-6), new(2e-6, -0.5e-6), 30e-6 })
            {
                var got = PolygonIntegrals.InverseAtComplexOffset(ring, x * 1e-6, y * 1e-6, b);
                var want = RectangleIntegrals.InverseAtComplexOffset(-x * 1e-6, (18 - x) * 1e-6, -y * 1e-6, (7 - y) * 1e-6, b);
                worst = Math.Max(worst, (got - want).Magnitude / want.Magnitude);
            }
        output.WriteLine($"worst relative difference {worst:E2}");
        Assert.True(worst < 1e-12, $"worst {worst:E2}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gate 1 — Manhattan is untouched; Gate 2 — the grid block is today's
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>A two-level problem with a via and no oblique edge, meshed with Band, is the Staircase mesh — so its Z is
    /// today's multi-level fill by construction.</summary>
    [Fact]
    public void G1_AManhattanViaProblem_MeshedWithBand_IsTheStaircaseMesh()
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(3e-6, new EmMaterial(6.8, 0.001))],
            Termination.Air);
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [Rect(0, -36, 600, 36)], 4.1e7, 1e-6, 100e-6),
             new PlanarConductorLayer("Metal2", [Rect(500, -36, 1100, 36)], 4.1e7, 2e-6, 103e-6)],
            GroundedSlab.GaAsStarter, F, null, stack, [new PlanarVia(0, 1, [Rect(530, -20, 570, 20)], 4.1e7)]);
        var band = MeshOf(p, Band);
        var stair = MeshOf(p, Band with { BoundaryCells = PlanarBoundaryCells.Staircase });
        Assert.False(PlanarBandMesh.HasBand(band));
        Assert.Equal(stair.Cells, band.Cells);
        Assert.Equal(stair.Bases, band.Bases);
        Assert.Contains(band.Bases, b => b.Direction == PlanarBasisDirection.Z);
    }

    /// <summary>On a two-level band mesh with a via, the grid block of Z is <c>PlanarFill.FillMultiLevelLower</c>'s on the
    /// grid mesh, bit for bit, through the grid ↔ mesh maps (a level's band sits between its grid and the next level's).</summary>
    [Fact]
    public void G2_OnATwoLevelBandMesh_TheGridBlock_IsFillMultiLevelLowersBitForBit()
    {
        var p = Crossing();
        // coarse — two cells across, no edge fan — so the two dense fills stay small; the band and the maps are the point
        var mesh = MeshOf(p, Band with { Auto = false, EdgeMesh = false, MinCellsAcrossConductor = 2 });
        var (cores, set, levels) = Cores(p, mesh);
        Assert.True(PlanarBandMesh.HasBand(mesh));
        Assert.Contains(cores.BasisOfGrid.Select((m, g) => m != g), d => d);          // not a prefix: the maps are exercised
        double w = 2 * Math.PI * F;
        var z = PlanarBandFill.FillMultiLevelLower(cores, set, levels, w);
        var g = PlanarFill.FillMultiLevelLower(cores.GridCores, set, levels, w);
        int ng = cores.GridBasisCount, diff = 0;
        for (int j = 0; j < ng; j++)
            for (int i = j; i < ng; i++)
                if (z[cores.BasisOfGrid[i], cores.BasisOfGrid[j]] != g.Lower(i, j)) diff++;
        output.WriteLine($"N {mesh.Bases.Count} (grid {ng}, vias {mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z)}), " +
                         $"{diff} grid entries differ");
        Assert.Equal(0, diff);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gate 4 — the shallow images are handled
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Under a 0.2 µm cover the level's own pairing carries shallow images. The band's arithmetic, asked for a pair of
    /// GRID cells, reproduces the grid's treated P (MIM-8's) to the fill's accuracy; the same pairs on the UNTREATED terms
    /// (what reusing a plain decomposition would do) move by far more.
    /// </summary>
    [Fact]
    public void G4_UnderAThinCover_TheBandsTreatment_IsTheGrids_AndSkippingItMovesTheAnswer()
    {
        var p = CoveredLine(45);
        var mesh = MeshOf(p, Band);
        var (cores, set, levels) = Cores(p, mesh);
        var pr = PlanarBandFill.Pairings(cores, set, levels);
        var pair = pr.At(0, 0);
        Assert.NotEmpty(pair.Shallow);
        var gridP = PlanarFill.ScalarPotentialMatrix(cores.GridCores, set, levels);

        // self and touching pairs of grid cells, where the peak lives
        double worstTreated = 0, worstSkipped = 0;
        int checkedPairs = 0;
        for (int gi = 0; gi < cores.GridCellCount && checkedPairs < 40; gi += 7)
            foreach (int gj in new[] { gi, Math.Min(gi + 1, cores.GridCellCount - 1) })
            {
                int a = cores.CellOfGrid[gi], b = cores.CellOfGrid[gj];
                Complex want = gridP[gi, gj];
                Complex got = PlanarBandFill.BandPulseAt(cores, pr, a, b, treat: true);
                Complex skipped = PlanarBandFill.BandPulseAt(cores, pr, a, b, treat: false);
                worstTreated = Math.Max(worstTreated, (got - want).Magnitude / want.Magnitude);
                worstSkipped = Math.Max(worstSkipped, (skipped - want).Magnitude / want.Magnitude);
                checkedPairs++;
            }
        output.WriteLine($"{pair.Shallow.Count} shallow image(s), {checkedPairs} grid pairs: treated {worstTreated:E2}, " +
                         $"untreated {worstSkipped:E2} against the grid's MIM-8 P");
        Assert.True(worstTreated < 2e-5, $"treated {worstTreated:E2}");
        Assert.True(worstSkipped > 100 * worstTreated, $"skipping moved it only {worstSkipped:E2}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gate 5 — cross-level reciprocity, conformity, conduction
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The 45° Metal2 line crossing the Metal1 line, with a via: band entries across levels integrated both ways
    /// round agree within the fill's bar; every band basis conforms; the line conducts end to end, and the via joins
    /// Metal1 to its pad.</summary>
    [Fact]
    public void G5_ACrossingWithAVia_IsReciprocal_Conforms_AndConducts()
    {
        var p = Crossing();
        var mesh = MeshOf(p, Band);
        Assert.Null(PlanarBandMesh.Validate(mesh));
        double conform = mesh.Bases.Where(b => b.IsEdge).Max(b => PlanarBandMesh.ConformityResidual(mesh, b));
        Assert.True(conform < 1e-9, $"conformity {conform:E2}");

        var conn = PlanarConductors.Of(mesh);
        int CellAt(int layer, double x, double y) => Enumerable.Range(0, mesh.Cells.Count).First(c =>
            mesh.Cells[c].LayerIndex == layer && mesh.Cells[c].XMin <= x * 1e-6 && x * 1e-6 <= mesh.Cells[c].XMax &&
            mesh.Cells[c].YMin <= y * 1e-6 && y * 1e-6 <= mesh.Cells[c].YMax);
        Assert.Equal(conn.LabelOf(CellAt(1, 5, 0)), conn.LabelOf(CellAt(1, 875, 283)));      // feed to feed across the band
        Assert.Equal(conn.LabelOf(CellAt(0, 160, 140)), conn.LabelOf(CellAt(1, 790, 100)));   // Metal1 to its pad, by the via

        var (cores, set, levels) = Cores(p, mesh);
        var pr = PlanarBandFill.Pairings(cores, set, levels);
        double w = 2 * Math.PI * F;
        var upper = Enumerable.Range(0, mesh.Bases.Count).Where(i => mesh.Bases[i].IsEdge && mesh.Bases[i].LayerIndex == 1).ToArray();
        var lower = Enumerable.Range(0, mesh.Bases.Count).Where(i => mesh.Bases[i].Direction != PlanarBasisDirection.Z &&
                                                                      mesh.Bases[i].LayerIndex == 0).ToArray();
        // the scale: the largest diagonal of the band rows met
        double scale = 0, worst = 0;
        var rng = new Random(6);
        for (int t = 0; t < 12; t++)
        {
            int i = upper[rng.Next(upper.Length)], j = lower[rng.Next(lower.Length)];
            var ij = PlanarBandFill.EntryAt(cores, i, j, pr, w);
            var ji = PlanarBandFill.EntryAt(cores, j, i, pr, w);
            scale = Math.Max(scale, PlanarBandFill.EntryAt(cores, i, i, pr, w).Magnitude);
            worst = Math.Max(worst, (ij - ji).Magnitude);
        }
        output.WriteLine($"N {mesh.Bases.Count}, {upper.Length} Metal2 band bases; cross-level |Z_ij − Z_ji| ≤ {worst / scale:E2} of max|Z_ii|; " +
                         $"conformity {conform:E2}");
        Assert.True(worst / scale < 1.1e-5, $"reciprocity {worst / scale:E2}");
    }

    /// <summary>
    /// R-6b-3 — the via × band arithmetic (the via's foot pulses against a half's pulse through the band's scalar moment,
    /// and the z-averaged ∂G/∂ρ against the half's affine current over its polygon), applied to every GRID rooftop of the
    /// crossing, reproduces the grid fill's own via × rooftop entries: the polygon form and its signs are the grid's.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ViaBand_OnGridRooftops_IsTheGridFillsViaEntry(bool groundVia)
    {
        var p = groundVia ? GroundedLine() : Crossing();
        // grid vias, so walls off (PCM-7): the grounded line's via would be walls, which the grid fill does not carry
        var mesh = MeshOf(p, Band with { Auto = false, EdgeMesh = false, MinCellsAcrossConductor = 2, ViaWalls = false });
        var (cores, set, levels) = Cores(p, mesh);
        double w = 2 * Math.PI * F;
        var g = PlanarFill.FillMultiLevelLower(cores.GridCores, set, levels, w);
        var vb = new PlanarBandFill.ViaBand(cores, set, levels, PlanarBandFill.Pairings(cores, set, levels), w);
        var pairs = (from v in Enumerable.Range(0, mesh.Bases.Count) where mesh.Bases[v].Direction == PlanarBasisDirection.Z
                     from b in Enumerable.Range(0, mesh.Bases.Count)
                     where mesh.Bases[b].Direction is PlanarBasisDirection.X or PlanarBasisDirection.Y
                     select (v, b)).ToArray();
        var diff = new double[pairs.Length];
        var mag = new double[pairs.Length];
        Parallel.For(0, pairs.Length, k =>
        {
            var (v, b) = pairs[k];
            Complex want = g.Lower(cores.GridBasisOf[v], cores.GridBasisOf[b]);
            diff[k] = (vb.Entry(v, b) - want).Magnitude;
            mag[k] = want.Magnitude;
        });
        double worst = diff.Max(), scale = mag.Max();
        output.WriteLine($"{pairs.Length} via × rooftop entries: worst |Δ| {worst / scale:E2} of the largest");
        Assert.True(worst / scale < 1e-4, $"{worst / scale:E2}");
    }

    /// <summary>
    /// PCM-6's R6 fixture (shortened), which was refused: two levels, a via, the 45° line on Metal1. It now solves — at
    /// 0 Hz (the DC mixed branches, the via a resistor) the two ports are one conductor, and at 10 GHz the raw answer is
    /// passive; the current density reads the band.
    /// </summary>
    [Fact]
    public void R6_ABandOnAMultiLevelLayout_Solves()
    {
        var lower = new PlanarConductorLayer("Metal1", [Poly(PcmBandMeshes.ZLine(72, 45, 500, 300))], 4.1e7, 3e-6, 100e-6);
        var upper = new PlanarConductorLayer("Metal2", [Rect(0, -36, 300, 36)], 4.1e7, 3e-6, 103e-6);
        var problem = new PlanarProblem([lower, upper], GroundedSlab.GaAsStarter, F,
            Vias: [new PlanarVia(0, 1, [Rect(200, -20, 240, 20)], 4.1e7)]);
        double th = Math.PI / 4;
        PlanarPort[] ports = [new(1, P(0, 0), PlanarPortSide.MinX, 50.0, 1),
                              new(2, P(1000 + 300 * Math.Cos(th), 300 * Math.Sin(th)), PlanarPortSide.MaxX, 50.0, 0)];
        // raw (not de-embedded): a port on metal stacked over metal is the fixture's own de-embedding question, and the
        // Staircase run of it reads the same (RESOLVED.md §PCM-6b)
        var r = new PlanarKernel().Solve(problem, Band with { Auto = false, EdgeMesh = false, MinCellsAcrossConductor = 2 },
                                         ports, [0, F],
                                         new PlanarSolveSettings(Deembed: false, CurrentDensityPortNumber: 1,
                                                                 CurrentDensityFrequencyHz: F));
        Assert.Contains(r.MeshReport.Mesh.Cells, c => c.IsBand);
        var s = r.Data["S"].ComplexValues;
        output.WriteLine($"N {r.MeshReport.UnknownCount}: DC S21 {s[2].Magnitude:F5}; 10 GHz S11 {s[4].Magnitude:F4} S21 {s[6].Magnitude:F4}");
        Assert.True(s[2].Magnitude > 0.99, $"DC S21 {s[2].Magnitude}");
        for (int k = 4; k < 8; k++) Assert.True(double.IsFinite(s[k].Magnitude));
        Assert.True(s[4].Magnitude * s[4].Magnitude + s[6].Magnitude * s[6].Magnitude <= 1 + 1e-3);
        // the current density reads the band on both levels' sheets
        Assert.NotNull(r.CurrentDensity);
        Assert.Contains(r.CurrentDensity!.Pieces!, piece => piece.Ring is not null);
    }

    /// <summary>R-6b-4 — the far field reads a band basis's level: on two levels (no via, which the pattern refuses on its
    /// own account) a band run's pattern is produced, finite, with no refusal note.</summary>
    [Fact]
    public void FarField_OnATwoLevelBand_IsProduced()
    {
        var p = Crossing(via: false);
        double th = Math.PI / 4;
        PlanarPort[] ports = [new(1, P(0, 0), PlanarPortSide.MinX, 50.0, 1),
                              new(2, P(600 + 400 * Math.Cos(th), 400 * Math.Sin(th)), PlanarPortSide.MaxX, 50.0, 1)];
        var st = new PlanarSolveSettings(Deembed: false,
            FarField: new PlanarFarFieldSettings(PlanarFarFieldGrid.Hemisphere(30, 45), FrequenciesHz: [F]));
        var r = new PlanarKernel().Solve(p, Band with { Auto = false, EdgeMesh = false, MinCellsAcrossConductor = 2 }, ports, [F], st);
        Assert.Contains(r.MeshReport.Mesh.Cells, c => c.IsBand && c.LayerIndex == 1);
        var u = r.Data.CubesIn(PlanarFarField.Group)["U"].RealValues.ToArray();
        output.WriteLine($"N {r.MeshReport.UnknownCount}: U peak {u.Max():E3} W/sr over {u.Length} directions");
        Assert.All(u, v => Assert.True(double.IsFinite(v)));
        Assert.True(u.Max() > 0);
    }
}

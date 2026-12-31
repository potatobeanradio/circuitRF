// PMS-4 — a locally refined shared grid: the mesher (brief-pms-4-local-grid-mesher.md).
//
// One test per gate claim, on fixtures small enough for the routine tier. The measurements on S at 1.0 and 1.4 mm and on
// L were taken with a scratch harness in Release and are in src/Engine/Mom/RESOLVED.md §PMS-4, as is the comparison of
// the setting-off mesh against the parent commit's.

using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class Pms4LocalGridTests(ITestOutputHelper output)
{
    private static (PlanarProblem Problem, List<PlanarPort> Ports) Fixture(string name)
    {
        switch (name)
        {
            case "Line":  return (PlanarLineFixtures.GaAsLine(2e-3, 10e9), []);
            case "Taper": return (PlanarLineFixtures.Taper(GroundedSlab.GaAsStarter, 70e-6, 20e-6, 1.5e-3, 10e9), []);
            case "Coil":  return (MmicCoilFixture.Coil(), []);
        }
        var chip = name switch
        {
            "A1" => SyntheticMmicChip.AccuracyBlock(regionVia: true),
            "A2" => SyntheticMmicChip.AccuracyBlock(regionVia: false),
            "S0.6" => SyntheticMmicChip.Build(SyntheticMmicChipSpec.Family('S', 600)),
            "S0.6 square" => SyntheticMmicChip.Build(SyntheticMmicChipSpec.Family('S', 600) with { OctagonalBackside = false }),
            "S0.6 45°" => SyntheticMmicChip.Build(SyntheticMmicChipSpec.Family('S', 600) with { DiagonalTraces = true }),
            "S0.6 MIM" => SyntheticMmicChip.Build(SyntheticMmicChipSpec.Family('S', 600) with { MimCapacitors = true }),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        var ports = chip.Ports();
        return (PlanarGroundPath.Extend(chip.ToProblem(), ports).Problem, ports);
    }

    private static PlanarMeshReport Mesh((PlanarProblem Problem, List<PlanarPort> Ports) f, PlanarMeshSettings s)
        => SurfaceMesher.Mesh(f.Problem, s, PlanarEdgeReference.LocalConductorWidth, ports: f.Ports);

    public static TheoryData<string, PlanarBoundaryCells, bool> Degenerate => new()
    {
        { "Line", PlanarBoundaryCells.Staircase, false },
        { "Taper", PlanarBoundaryCells.Staircase, false },
        { "Taper", PlanarBoundaryCells.Conformal, false },
        { "Coil", PlanarBoundaryCells.Staircase, false },
        { "A1", PlanarBoundaryCells.Staircase, false },
        { "A1", PlanarBoundaryCells.Staircase, true },
        { "A2", PlanarBoundaryCells.Staircase, false },
        { "S0.6 45°", PlanarBoundaryCells.Conformal, false },
        { "S0.6 MIM", PlanarBoundaryCells.Staircase, true },
    };

    /// <summary>Gates 1 and 2 — with every block forced to 1 × 1 the local grid is the tensor grid: the same cells (the
    /// very records), the same bases and the same order, cut and merged conformal cells and stacked regions included.
    /// Off builds no block and no step.</summary>
    [Theory]
    [MemberData(nameof(Degenerate))]
    public void ForcedElementary_IsTheTensorGrid(string name, PlanarBoundaryCells boundary, bool stacked)
    {
        var f = Fixture(name);
        var s = PlanarMeshSettings.Default with { BoundaryCells = boundary, StackedRegions = stacked };
        var off = Mesh(f, s);
        var on = Mesh(f, s with { LocalGrid = true, LocalGridForceElementary = true });

        Assert.False(off.LocalGrid);
        Assert.False(off.Mesh.HasBlocks);
        Assert.True(on.LocalGrid);
        Assert.False(on.Mesh.HasBlocks);
        Assert.Equal(off.Mesh.GridX, on.Mesh.GridX);
        Assert.Equal(off.Mesh.GridY, on.Mesh.GridY);
        Assert.Equal(off.Mesh.Cells.Select(Key), on.Mesh.Cells.Select(Key));
        Assert.Equal(off.Mesh.Bases, on.Mesh.Bases);
    }

    /// <summary>A cell by value: a cut cell's region is a class, so its pieces are compared rather than its reference.</summary>
    private static string Key(PlanarCell c)
        => (c with { Region = null }).ToString() + "|" +
           (c.Region is null ? "" : string.Join(";", c.Region.Pieces.SelectMany(p => p).Select(v => $"{v.X:R},{v.Y:R}")));

    public static TheoryData<string> Coarsened => new() { "A1", "A2", "S0.6", "S0.6 45°", "Coil" };

    /// <summary>Gate 4 — every rooftop's two supports are rectangles inside their cells and on metal, its pulses sum to
    /// zero (−1 for a ground attachment), it never pairs a cell with itself, every face two cells of a level share is
    /// covered by exactly one rooftop segment, and a vertical basis pairs one block on two levels.</summary>
    [Theory]
    [MemberData(nameof(Coarsened))]
    public void TheLocalGrid_IsStructurallySound(string name)
    {
        var f = Fixture(name);
        var off = Mesh(f, PlanarMeshSettings.Default);
        var on = Mesh(f, PlanarMeshSettings.Default with { LocalGrid = true });
        var m = on.Mesh;
        output.WriteLine($"{name}: {off.UnknownCount:N0} → {on.UnknownCount:N0} unknowns, {on.RefinementSteps:N0} steps");
        Assert.True(m.HasBlocks);
        Assert.True(on.UnknownCount < off.UnknownCount);
        Assert.True(on.RefinementSteps > 0);

        int nx = m.GridX.Count - 1, ny = m.GridY.Count - 1, levels = m.LayerNames.Count;
        var at = new int[levels][];
        for (int li = 0; li < levels; li++) { at[li] = new int[nx * ny]; Array.Fill(at[li], -1); }
        for (int c = 0; c < m.Cells.Count; c++)
        {
            var cell = m.Cells[c];
            for (int iy = cell.IY; iy < cell.IY1; iy++)
                for (int ix = cell.IX; ix < cell.IX1; ix++)
                {
                    Assert.Equal(-1, at[cell.LayerIndex][iy * nx + ix]);   // blocks of one level never overlap
                    at[cell.LayerIndex][iy * nx + ix] = c;
                }
            Assert.Equal(m.GridX[cell.IX], cell.XMin);
            Assert.Equal(m.GridX[cell.IX1], cell.XMax);
            Assert.Equal(m.GridY[cell.IY], cell.YMin);
            Assert.Equal(m.GridY[cell.IY1], cell.YMax);
        }

        // a merged block meets metal along the whole of a side or none of it: along part of one, a coarse staircase is an open circuit
        foreach (var c in f.Ports.Count > 0 ? [] : m.Cells)
        {
            bool Metal(int ix, int iy) => ix >= 0 && iy >= 0 && ix < nx && iy < ny && at[c.LayerIndex][iy * nx + ix] >= 0;
            var (xs, ys) = (Enumerable.Range(c.IX, c.IX1 - c.IX), Enumerable.Range(c.IY, c.IY1 - c.IY));
            foreach (int iy in new[] { c.IY - 1, c.IY1 }) Assert.Single(xs.Select(ix => Metal(ix, iy)).Distinct());
            foreach (int ix in new[] { c.IX - 1, c.IX1 }) Assert.Single(ys.Select(iy => Metal(ix, iy)).Distinct());
        }

        var xFace = new int[levels][]; var yFace = new int[levels][];
        for (int li = 0; li < levels; li++) { xFace[li] = new int[nx * ny]; yFace[li] = new int[nx * ny]; }
        foreach (var b in m.Bases)
        {
            var (sa, sb) = PlanarLocalGrid.Supports(m, b);
            Assert.Equal(b.AttachesToGround ? -1.0 : 0.0, sa.Sign + sb.Sign);
            var ca = m.Cells[b.CellA]; var cb = m.Cells[b.CellB];
            if (b.Direction == PlanarBasisDirection.Z)
            {
                Assert.Equal((ca.IX, ca.IY, ca.IX1, ca.IY1), (cb.IX, cb.IY, cb.IX1, cb.IY1));
                continue;
            }
            Assert.NotEqual(b.CellA, b.CellB);
            Assert.Equal(ca.LayerIndex, cb.LayerIndex);
            foreach (var (sup, cell) in new[] { (sa, ca), (sb, cb) })
            {
                Assert.True(sup.Area > 0);
                Assert.True(sup.XMin >= cell.XMin && sup.XMax <= cell.XMax && sup.YMin >= cell.YMin && sup.YMax <= cell.YMax);
                Assert.True(InMetal(f.Problem.Layers[cell.LayerIndex], 0.5 * (sup.XMin + sup.XMax), 0.5 * (sup.YMin + sup.YMax)));
            }
            bool x = b.Direction == PlanarBasisDirection.X;
            Assert.Equal(x ? ca.IX1 : ca.IY1, x ? cb.IX : cb.IY);
            int lo = b.IsSegment ? b.SegmentLo : Math.Max(x ? ca.IY : ca.IX, x ? cb.IY : cb.IX);
            int hi = b.IsSegment ? b.SegmentHi : Math.Min(x ? ca.IY1 : ca.IX1, x ? cb.IY1 : cb.IX1);
            Assert.True(lo >= Math.Max(x ? ca.IY : ca.IX, x ? cb.IY : cb.IX));
            Assert.True(hi <= Math.Min(x ? ca.IY1 : ca.IX1, x ? cb.IY1 : cb.IX1));
            for (int t = lo; t < hi; t++)
            {
                if (x) xFace[ca.LayerIndex][t * nx + ca.IX1 - 1]++;
                else   yFace[ca.LayerIndex][(ca.IY1 - 1) * nx + t]++;
            }
        }
        for (int li = 0; li < levels; li++)
            for (int iy = 0; iy < ny; iy++)
                for (int ix = 0; ix < nx; ix++)
                {
                    int p = iy * nx + ix, a = at[li][p];
                    int expectX = ix + 1 < nx && a >= 0 && at[li][p + 1] >= 0 && at[li][p + 1] != a ? 1 : 0;
                    int expectY = iy + 1 < ny && a >= 0 && at[li][p + nx] >= 0 && at[li][p + nx] != a ? 1 : 0;
                    // A gap narrower than a cell leaves metal cells on its two sides as neighbours, and those must NOT be joined.
                    if (expectX == 1 && xFace[li][p] == 0 && GapBetween(li, ix, iy, ix + 1, iy)) expectX = 0;
                    if (expectY == 1 && yFace[li][p] == 0 && GapBetween(li, ix, iy, ix, iy + 1)) expectY = 0;
                    Assert.Equal(expectX, xFace[li][p]);
                    Assert.Equal(expectY, yFace[li][p]);
                }

        bool GapBetween(int li, int ixA, int iyA, int ixB, int iyB)
        {
            double Mid(IReadOnlyList<double> g, int i) => 0.5 * (g[i] + g[i + 1]);
            var (xa, ya, xb, yb) = (Mid(m.GridX, ixA), Mid(m.GridY, iyA), Mid(m.GridX, ixB), Mid(m.GridY, iyB));
            return Enumerable.Range(1, 199).Any(k => !InMetal(f.Problem.Layers[li], xa + (xb - xa) * k / 200, ya + (yb - ya) * k / 200));
        }
    }

    /// <summary>Gate 5 — a block is a union of the tensor grid's own cells, so each level's tiled area is the tensor
    /// grid's, to the last bit's worth of summation: exact on Manhattan artwork, today's staircase on an oblique edge.</summary>
    [Theory]
    [InlineData("S0.6 square")]
    [InlineData("Coil")]
    [InlineData("S0.6 45°")]
    public void TheTiling_IsTheTensorGrids(string name)
    {
        var f = Fixture(name);
        var off = Mesh(f, PlanarMeshSettings.Default).Mesh;
        var on = Mesh(f, PlanarMeshSettings.Default with { LocalGrid = true }).Mesh;
        for (int li = 0; li < off.LayerNames.Count; li++)
        {
            double a = off.Cells.Where(c => c.LayerIndex == li).Sum(c => c.Area);
            double b = on.Cells.Where(c => c.LayerIndex == li).Sum(c => c.Area);
            output.WriteLine($"{name} {off.LayerNames[li]}: {a * 1e12:F3} µm² tensor, {b * 1e12:F3} µm² local");
            Assert.Equal(a, b, a * 1e-12);
        }
    }

    /// <summary>Gate 3 — on Manhattan artwork the built count IS brief 2's estimate for the same rules: the same cells and
    /// the same unknowns. (With octagonal vias the built mesh keeps their staircased rims at today's pitch where the
    /// estimator re-staircases them coarser; RESOLVED.md §PMS-4 measures that difference.) Meshed without ports: since
    /// PMS-6 a port's window carries only the feed's own lines across it, which the estimator's all-elementary port rule
    /// does not model. Without edge cells: with them, levels no solid via joins are partitioned apart and equal blocks are
    /// joined (PM-4), so the estimate, one partition for every level, is an upper bound.</summary>
    [Fact]
    public void OnManhattanArtwork_TheCountIsTheEstimate()
    {
        var f = Fixture("S0.6 square");
        foreach (bool edges in new[] { false, true })
        {
            var s = PlanarMeshSettings.Default with { EdgeMesh = edges };
            var diag = new PlanarGridDiagnostics();
            SurfaceMesher.Mesh(f.Problem, s, PlanarEdgeReference.LocalConductorWidth, gridDiagnostics: diag);
            var est = new LocalGridEstimate(f.Problem, diag, [], s.MinCellsAcrossConductor).Count();
            var on = Mesh((f.Problem, []), s with { LocalGrid = true });
            output.WriteLine($"edges {edges}: built {on.UnknownCount:N0} / {on.CellCount:N0} cells; estimate {est.Unknowns:N0} / {est.Cells:N0}");
            if (edges) { Assert.True(on.UnknownCount < 0.9 * est.Unknowns); continue; }
            Assert.Equal(est.Cells, on.CellCount);
            Assert.Equal(est.Unknowns, on.UnknownCount);
        }
    }

    /// <summary>R-pms4-4 / PMS-6 R-pms6-6 — a mesh with blocks is meshed and reported (its count and its note), and its
    /// edge ports resolve (Pms6LocalGridConsumersTests solves one end to end).</summary>
    [Fact]
    public void ABlockMesh_IsReported_AndItsEdgePortsResolve()
    {
        var f = Fixture("A2");
        var report = Mesh(f, PlanarMeshSettings.Default with { LocalGrid = true });
        Assert.True(report.UnknownCount > 0);
        Assert.True(report.Mesh.HasBlocks);
        Assert.Contains(report.Notes, n => n.StartsWith("The grid is local", StringComparison.Ordinal));
        Assert.Equal(f.Ports.Count, PlanarPorts.ResolveAll(report.Mesh, f.Ports).Count);
    }

    /// <summary>A port's cut is of whole cells where another port stands inside its line's outline, on metal of its own, where the window of a port on the same
    /// line reaches the cut from the side, and where the line goes on past the port beside it.</summary>
    [Theory]
    [InlineData("inside its outline")]
    [InlineData("on the same line")]
    [InlineData("line goes on")]
    public void APortsCut_IsOfWholeCells_BesideAnotherPortsWindow(string where)
    {
        bool sameLine = where == "on the same line", on = where == "line goes on";
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        static PlanarPolygon Of(params (double X, double Y)[] at) => new([.. at.Select(q => P(q.X, q.Y))]);
        PlanarPolygon[] metal = on
            ? [Of((-75, -7.5), (2.5, -7.5), (2.5, 7.5), (-17.5, 7.5), (-17.5, 100), (25, 100), (25, 115), (-32.5, 115), (-32.5, 7.5), (-75, 7.5))]
            : sameLine
            ? [Of((0, 118), (3, 118), (3, -45), (127, -45), (127, 118), (320, 118), (320, 128), (127, 128), (127, 249), (3, 249), (3, 128), (0, 128))]
            : [Of((0, -20), (3, -20), (3, -300), (59, -300), (59, 900), (595, 900), (595, 933), (3, 933), (3, 20), (0, 20)), Of((546, 127), (596, 127), (596, 202), (546, 202))];
        List<PlanarPort> ports = on
            ? [new(1, P(2.5, 0), PlanarPortSide.MaxX, 50, LayerIndex: 0)]
            : sameLine
            ? [new(1, P(0, 123), PlanarPortSide.MinX, 50, LayerIndex: 0), new(2, P(83, 249), PlanarPortSide.MaxY, 50, LayerIndex: 0)]
            : [new(1, P(0, 0), PlanarPortSide.MinX, 50, LayerIndex: 0), new(2, P(571, 127), PlanarPortSide.MinY, 50, LayerIndex: 0)];
        // small parts elsewhere put gridlines across both lines, which the local grid leaves out there
        double y0 = sameLine ? 118 : -20;
        metal = [.. metal, .. Enumerable.Range(0, 3).SelectMany(k => new[]
            { Of((-900, y0 + 1 + 3 * k), (-880, y0 + 1 + 3 * k), (-880, y0 + 2 + 3 * k), (-900, y0 + 2 + 3 * k)), Of((8 + 9 * k, -900), (11 + 9 * k, -900), (11 + 9 * k, -880), (8 + 9 * k, -880)) })];
        var problem = new PlanarProblem([new PlanarConductorLayer("Metal1", metal, 4.1e7, 3e-6, 100e-6)], GroundedSlab.GaAsStarter, 11.4e9);
        var mesh = Mesh((problem, ports), PlanarMeshSettings.Default with { LocalGrid = true, EdgeMesh = on, EdgeCells = 1, MinCellsAcrossConductor = 2 }).Mesh;
        Assert.True(mesh.HasBlocks);
        Assert.All(PlanarPorts.ResolveAll(mesh, ports), r => Assert.All(r.BasisIndices, b => Assert.False(mesh.Bases[b].IsSegment)));
    }

    /// <summary>R-pms4-1 — the setting survives Auto, as every setting that changes what is meshed does.</summary>
    [Fact]
    public void TheSetting_SurvivesAuto()
        => Assert.True((PlanarMeshSettings.Default with { Auto = true, LocalGrid = true }).Resolved.LocalGrid);

    private static bool InMetal(PlanarConductorLayer layer, double x, double y)
    {
        foreach (var p in layer.Polygons) if (p.Contains(x, y)) return true;
        return false;
    }
}

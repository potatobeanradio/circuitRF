// A mesh that joins what the artwork keeps apart, or breaks what it draws in one piece, says so (PlanarMeshConnectivity).

using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Ui.Tests.Em;

public sealed class PlanarMeshConnectivityTests
{
    private static PlanarProblem Metal(params PlanarPolygon[] polygons)
        => new([new PlanarConductorLayer("Top", polygons, 5.8e7, 1e-6)], new GroundedSlab(100e-6, new EmMaterial(10, 0)), 10e9);

    /// <summary>A hairpin at 40°: two 20 µm arms 200 µm long, <paramref name="gapUm"/> apart, joined at one end.</summary>
    private static PlanarPolygon Hairpin(double gapUm)
    {
        double w = 20, l = 200, o = 2 * w + gapUm, c = Math.Cos(0.7), s = Math.Sin(0.7);
        (double X, double Y)[] p = [(0, 0), (l, 0), (l, w), (w, w), (w, w + gapUm), (l, w + gapUm), (l, o), (0, o)];
        return new PlanarPolygon([.. p.Select(q => new EmPoint((c * q.X - s * q.Y) * 1e-6, (s * q.X + c * q.Y) * 1e-6))]);
    }

    private static IReadOnlyList<EmFinding> Check(PlanarProblem problem, int cellsAcross)
        => PlanarMeshConnectivity.Check(problem, SurfaceMesher.Mesh(problem,
            PlanarMeshSettings.Default with { MinCellsAcrossConductor = cellsAcross, EdgeCells = 1, BoundaryCells = PlanarBoundaryCells.Staircase }).Mesh);

    /// <summary>The cells on the two sides of a slanted gap narrower than they are touch, and no current passes between them.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void AGapNarrowerThanACell_IsNotJoined(int cellsAcross) => Assert.Empty(Check(Metal(Hairpin(3)), cellsAcross));

    [Fact]
    public void AMeshThatJoinsTwoConductors_IsNamed()
    {
        var problem = Metal(Hairpin(3));
        var mesh = SurfaceMesher.Mesh(problem, PlanarMeshSettings.Default with { MinCellsAcrossConductor = 1, EdgeCells = 1, BoundaryCells = PlanarBoundaryCells.Staircase }).Mesh;
        var at = Enumerable.Range(0, mesh.Cells.Count).ToDictionary(i => (mesh.Cells[i].IX, mesh.Cells[i].IY));
        var joined = mesh with { Bases = [.. from c in at let r = (c.Key.IX + 1, c.Key.IY) where at.ContainsKey(r)
                                            select new PlanarBasis(0, c.Value, at[r], PlanarBasisDirection.X)] };
        var finding = Assert.Single(PlanarMeshConnectivity.Check(problem, joined), f => f.Text.Contains("keeps apart", StringComparison.Ordinal));
        Assert.Equal(EmSeverity.Warning, finding.Severity);
        Assert.Contains("'Top'", finding.Text);
    }

    [Fact]
    public void AMeshThatConductsAsTheArtworkDoes_SaysNothing() => Assert.Empty(Check(Metal(Hairpin(20)), 6));

    [Fact]
    public void AConductorTheMeshBreaks_IsNamed()
    {
        var problem = Metal(Hairpin(20));
        var mesh = SurfaceMesher.Mesh(problem, PlanarMeshSettings.Default with { BoundaryCells = PlanarBoundaryCells.Staircase }).Mesh;
        double cut = 0.5 * (mesh.Cells.Min(c => c.XMin) + mesh.Cells.Max(c => c.XMax));
        var broken = mesh with { Bases = [.. mesh.Bases.Where(b => (mesh.Cells[b.CellA].XMin + mesh.Cells[b.CellA].XMax < 2 * cut)
                                                                == (mesh.Cells[b.CellB].XMin + mesh.Cells[b.CellB].XMax < 2 * cut))] };
        Assert.Empty(PlanarMeshConnectivity.Check(problem, mesh));
        Assert.Contains("in one piece", Assert.Single(PlanarMeshConnectivity.Check(problem, broken)).Text);
    }

    /// <summary>An air bridge over a gap in a slanted line: the line ends where the bridge starts, and each foot is 2 µm of both.</summary>
    private static PlanarProblem Bridge()
    {
        double c = Math.Cos(0.3), s = Math.Sin(0.3);
        PlanarPolygon Along(double x0, double x1) => new([.. new[] { (x0, 0.0), (x1, 0.0), (x1, 16.0), (x0, 16.0) }
            .Select(q => new EmPoint((c * q.Item1 - s * q.Item2) * 1e-6, (s * q.Item1 + c * q.Item2) * 1e-6))]);
        return new([new PlanarConductorLayer("Line", [Along(0, 70), Along(100, 170)], 5.8e7, 1e-6, 100e-6),
                    new PlanarConductorLayer("Bridge", [Along(68, 102)], 5.8e7, 1e-6, 102e-6)],
                   new GroundedSlab(100e-6, new EmMaterial(10, 0)), 10e9,
                   Vias: [new PlanarVia(0, 1, [Along(68, 70), Along(100, 102)], 5.8e7)]);
    }

    /// <summary>The band meshes the line and the bridge differently at a foot, and with neither on the grid there nothing joined them.</summary>
    [Fact]
    public void ABridgesFeet_AreJoinedToTheLine_WhereTheBandMeshesItsEdges()
    {
        var problem = Bridge();
        var mesh = SurfaceMesher.Mesh(problem, PlanarMeshSettings.Default with { TwoLevelBand = true, BoundaryCells = PlanarBoundaryCells.Band }).Mesh;
        Assert.Contains(mesh.Cells, k => k.Shape is not null);
        Assert.Empty(PlanarMeshConnectivity.Check(problem, mesh));

        var open = mesh with { Bases = [.. mesh.Bases.Where(b => b.Direction != PlanarBasisDirection.Z)] };
        Assert.Contains("2 post(s)", Assert.Single(PlanarMeshConnectivity.Check(problem, open)).Text);
    }
}

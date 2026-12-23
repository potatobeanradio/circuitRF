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

    /// <summary>A 3.5-turn octagonal coil, its inner end a pad with a bridge's post on it, 3 µm from the next turn's corner before the
    /// metal is widened for its thickness by <paramref name="growUm"/> a side.</summary>
    private static PlanarProblem Coil(double growUm)
    {
        double[] xy = [7, -147, 7, -491, -7, -491, -7, -158.558, -112.258, -112.001, -155.575, 0.185, -107.753, 108.021, 0.193, 149.575, 103.784, 103.505,
            143.575, -0.202, 99.256, -99.547, -0.211, -137.575, -95.311, -95.006, -131.575, 0.221, -90.756, 91.076, 0.232, 125.574,
            86.842, 86.504, 119.574, -0.245, 82.252, -82.608, -0.259, -113.574, -78.376, -77.999, -107.573, 0.274, -73.745, 74.144,
            0.292, 101.573, 69.915, 69.488, 95.573, -0.312, 65.23, -65.687, -0.335, -89.572, -61.461, -60.97, -83.571, 0.361,
            -56.706, 57.238, -9, 74.226, -9, 79, 9, 79, 9, 61, -4.407, 61, -46.531, 46, -68.429, -0.361, -50.262, -50.753, 0.335,
            -74.428, 54.978, -54.522, 80.427, 0.312, 58.779, 59.205, -0.292, 86.427, -63.434, 63.034, -92.427, -0.274, -67.288,
            -67.665, 0.259, -98.426, 71.897, -71.541, 104.426, 0.245, 75.793, 76.13, -0.232, 110.426, -80.364, 80.044, -116.425,
            -0.221, -84.294, -84.599, 0.211, -122.425, 88.835, -88.543, 128.425, 0.202, 92.792, 93.071, -0.193, 134.425, -97.308,
            97.04, -140.425, -0.185, -101.288, -101.545, 1.479, -147];
        PlanarPolygon Grown(params double[] p) => new([.. Clipper2Lib.Clipper.InflatePaths(new Clipper2Lib.Paths64 { new Clipper2Lib.Path64(p.Chunk(2).Select(q => new Clipper2Lib.Point64(q[0] * 1e4, q[1] * 1e4))) },
            growUm * 1e4, Clipper2Lib.JoinType.Miter, Clipper2Lib.EndType.Polygon)[0].Select(q => new EmPoint(q.X * 1e-10, q.Y * 1e-10))]);
        PlanarPolygon Box(double x0, double y0, double x1, double y1) => new([.. new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) }.Select(q => new EmPoint(q.Item1 * 1e-6, q.Item2 * 1e-6))]);
        return new([new PlanarConductorLayer("Coil", [Grown(xy), Grown(-9, 160, 9, 160, 9, 178, -9, 178)], 4.1e7, 3e-6, 100e-6),
                    new PlanarConductorLayer("Bridge", [Grown(-9, 61, 9, 61, 9, 178, -9, 178)], 4.1e7, 3e-6, 106e-6)],
                   new GroundedSlab(100e-6, new EmMaterial(12.9, 0)), 20e9,
                   Vias: [new PlanarVia(0, 1, [Box(-5, 65, 5, 75), Box(-5, 164, 5, 174)], 4.1e7)]);
    }

    private static PlanarMesh CoilMesh(PlanarProblem problem, int cellsAcross) => SurfaceMesher.Mesh(problem,
        PlanarMeshSettings.Default with { MinCellsAcrossConductor = cellsAcross, EdgeMesh = false, TwoLevelBand = true, BoundaryCells = PlanarBoundaryCells.Band }).Mesh;

    /// <summary>The shortest way along one level's joined cells from the coil's lead to the pad its inner end is on, in µm.</summary>
    private static double WayIn(PlanarMesh mesh)
    {
        var next = mesh.Bases.Where(b => b.LayerIndex == 0 && b.Direction != PlanarBasisDirection.Z)
            .SelectMany(b => new[] { (b.CellA, b.CellB), (b.CellB, b.CellA) }).ToLookup(b => b.Item1, b => b.Item2);
        double Far(int c, double x, double y) => 1e6 * Math.Sqrt(Math.Pow(mesh.Cells[c].CentroidX - x * 1e-6, 2) + Math.Pow(mesh.Cells[c].CentroidY - y * 1e-6, 2));
        int from = next.Select(g => g.Key).MinBy(c => Far(c, 0, -485)), to = next.Select(g => g.Key).MinBy(c => Far(c, 0, 70));
        var (best, queue) = (new Dictionary<int, double> { [from] = 0 }, new PriorityQueue<int, double>([(from, 0.0)]));
        while (queue.TryDequeue(out int c, out double way) && c != to)
            foreach (int n in next[c])
            {
                double d = way + Far(c, mesh.Cells[n].CentroidX * 1e6, mesh.Cells[n].CentroidY * 1e6);
                if (d < best.GetValueOrDefault(n, double.MaxValue)) queue.Enqueue(n, best[n] = d);
            }
        return best[to];
    }

    /// <summary>The next turn's grid cells reach the pad's own triangles; joined, they take a whole turn (500 µm) out of the coil.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void APadBesideTheNextTurn_IsNotJoinedToIt(int cellsAcross)
    {
        var problem = Coil(1.01);
        var mesh = CoilMesh(problem, cellsAcross);
        Assert.Multiple(() => Assert.InRange(WayIn(mesh), 2650, 3000),
                        () => Assert.Empty(PlanarMeshConnectivity.Check(problem, mesh)));
    }
}

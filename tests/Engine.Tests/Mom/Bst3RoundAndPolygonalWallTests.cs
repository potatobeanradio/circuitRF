// BST-3 — round and polygonal via walls (brief-bst-3-round-and-polygonal-via-walls.md, Part B). One test per claim, meshes
// only. Part A's measurements are tools/PcmBandSpike --bst3, recorded in src/Engine/Mom/RESOLVED.md §BST-3.

using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst3RoundAndPolygonalWallTests
{
    private const double F = 10e9;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static readonly PlanarMeshSettings Band = new(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 20)
    { BoundaryCells = PlanarBoundaryCells.Band };

    /// <summary>A circle of radius r µm about (cx, cy) flattened to n vertices on it, starting at angle t0.</summary>
    private static List<EmPoint> Circle(double cx, double cy, double r, int n, double t0 = 0) =>
        [.. Enumerable.Range(0, n).Select(k => P(cx + r * Math.Cos(t0 + 2 * Math.PI * k / n), cy + r * Math.Sin(t0 + 2 * Math.PI * k / n)))];

    /// <summary>A backside via of the given footprint in a 130 × 100 µm Metal1 pad on 100 µm GaAs.</summary>
    private static PlanarMeshReport MeshBackside(PlanarPolygon via, PlanarPolygon? pad = null) => SurfaceMesher.Mesh(
        new PlanarProblem([new PlanarConductorLayer("Metal1", [pad ?? Rect(0, -50, 130, 50)], 4.1e7, 3e-6, 100e-6)],
                          GroundedSlab.GaAsStarter, F, Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [via], 4.1e7)]),
        Band, PlanarEdgeReference.LocalConductorWidth);

    private static double Area(IReadOnlyList<EmPoint> r)
    {
        double a = 0;
        for (int i = 0, j = r.Count - 1; i < r.Count; j = i++) a += r[j].X * r[i].Y - r[i].X * r[j].Y;
        return 0.5 * a;
    }

    /// <summary>R-bst3-1 — a circle drawn with more than 16 vertices is the regular 12-gon of the CIRCLE's area, a flat side
    /// facing each axis, whatever vertex the drawing started on; at 16 or fewer it is the ring as drawn.</summary>
    [Fact]
    public void ACircleOfMoreThanSixteenVertices_IsTheTwelveGonOfTheCirclesArea()
    {
        var ring = PlanarViaWallPlan.Eligible(Circle(80, 0, 30, 32), 100e-6, out bool round);
        Assert.True(round);
        Assert.Equal(PlanarViaWallPlan.RoundWallVertices, ring!.Length);
        Assert.Equal(Math.PI * 30e-6 * 30e-6, Area(ring), 1e-9 * 30e-6 * 30e-6);
        Assert.Equal(Math.PI / 12, Math.Atan2(ring[0].Y, ring[0].X - 80e-6), 1e-9);
        var started = PlanarViaWallPlan.Eligible(Circle(80, 0, 30, 64, 0.37), 100e-6, out _)!;
        for (int k = 0; k < ring.Length; k++)
        {
            Assert.Equal(ring[k].X, started[k].X, 1e-12);
            Assert.Equal(ring[k].Y, started[k].Y, 1e-12);
        }
        var sixteen = Circle(80, 0, 30, 16);
        Assert.Equal(sixteen.ToArray(), PlanarViaWallPlan.Eligible(sixteen, 100e-6, out bool kept));
        Assert.False(kept);
    }

    /// <summary>R-bst3-1 — more than 16 vertices that are not one circle keep today's rule: solid.</summary>
    [Fact]
    public void ANonCircleOfMoreThanSixteenVertices_StaysSolid()
    {
        List<EmPoint> stadium = [.. Circle(0, 0, 20, 18, -Math.PI / 2).Take(10).Select(p => new EmPoint(p.X + 25e-6, p.Y)),
                                 .. Circle(0, 0, 20, 18, Math.PI / 2).Take(10).Select(p => new EmPoint(p.X - 25e-6, p.Y))];
        Assert.Null(PlanarViaWallPlan.Eligible(stadium, 100e-6));
        var halfDisc = Circle(0, 0, 30, 40).Take(21).ToList();
        Assert.Null(PlanarViaWallPlan.Eligible(halfDisc, 100e-6));
        var ellipse = Circle(0, 0, 30, 32).Select(p => new EmPoint(1.2 * p.X, p.Y)).ToList();
        Assert.Null(PlanarViaWallPlan.Eligible(ellipse, 100e-6));
    }

    /// <summary>R-bst3-2 — a simple non-convex footprint is a wall; a self-crossing one is not.</summary>
    [Fact]
    public void ASimpleNonConvexFootprint_IsAWall_ASelfCrossingOneIsNot()
    {
        Assert.NotNull(PlanarViaWallPlan.Eligible([P(0, 0), P(8, 0), P(8, 4), P(4, 4), P(4, 8), P(0, 8)], 3e-6));   // an L
        Assert.NotNull(PlanarViaWallPlan.Eligible([P(0, 0), P(10, 0), P(5, 2), P(10, 10), P(0, 10)], 100e-6));     // re-entrant
        Assert.Null(PlanarViaWallPlan.Eligible([P(0, 0), P(10, 10), P(10, 0), P(0, 10)], 100e-6));                 // a bow tie
    }

    /// <summary>R-bst3-4 — a via that never qualified is counted by its reason: here a plate joint beside a wall.</summary>
    [Fact]
    public void AViaThatNeverQualified_IsCountedByReason()
    {
        var rep = SurfaceMesher.Mesh(
            new PlanarProblem([new PlanarConductorLayer("Metal1", [Rect(0, -50, 900, 50)], 4.1e7, 3e-6, 100e-6)],
                              GroundedSlab.GaAsStarter, F,
                              Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(50, -30, 110, 30), Rect(300, -40, 850, 40)], 4.1e7)]),
            Band, PlanarEdgeReference.LocalConductorWidth);
        Assert.Equal(4, rep.Mesh.Bases.Count(b => b.IsWall));
        Assert.Single(rep.Notes, n => n.Contains("1 are not eligible and are meshed solid (1: it is wider than 4 times its length"));
    }

    /// <summary>R-bst3-1 — a 32-gon backside via meshes as twelve walls, and the mesh says once that it was re-flattened.</summary>
    [Fact]
    public void ARoundBacksideVia_IsTwelveWalls_AndTheMeshSaysSo()
    {
        var rep = MeshBackside(new PlanarPolygon(Circle(80, 0, 30, 32)));
        Assert.Equal(12, rep.Mesh.Bases.Count(b => b.IsWall));
        Assert.Single(rep.Notes, n => n.Contains("1 of them drawn as a circle of more than 16 vertices, re-flattened to 12"));
    }

    /// <summary>R-bst3-2 — a non-convex footprint whose shortest edge is under a quarter of the cell beneath it stays solid,
    /// and R-bst3-4 — with every qualifying via sent back, the mesh still counts it by reason.</summary>
    [Fact]
    public void ANonConvexFootprintWithAShortEdge_StaysSolid_AndIsCounted()
    {
        var notched = new PlanarPolygon([P(50, -30), P(110, -30), P(110, 29.6), P(109.6, 29.6), P(109.6, 30), P(50, 30)]);
        var rep = MeshBackside(notched);
        Assert.DoesNotContain(rep.Mesh.Bases, b => b.IsWall);
        Assert.Single(rep.Notes, n => n.Contains("0 via footprint(s)") &&
                                     n.Contains("1 that qualified are meshed solid (1: it is not convex and an outline edge is shorter"));
    }
}

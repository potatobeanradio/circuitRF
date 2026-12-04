// BST-11 — the band's own check of each triangulated region (docs/briefs/brief-bst-11-band-triangulation-overlap.md).
// The F2 case is meshed in tests/Ui.Tests/Em/Bst11F2BandMeshTests.cs (it reads a .clay); the census of every shipped
// example and BST fixture, before and after, is in src/Engine/Mom/RESOLVED.md §BST-11.

using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst11BandRegionCheckTests
{
    private static EmPoint U(double x, double y) => new(x * 1e-6, y * 1e-6);

    private static PlanarCell Tri(params EmPoint[] r)
        => new(0, -1, -1, r.Min(p => p.X), r.Min(p => p.Y), r.Max(p => p.X), r.Max(p => p.Y))
            { Shape = new PlanarElementShape(PlanarElementKind.Triangle, r) };

    /// <summary>
    /// F2's defect in miniature: a joint fan's inner line bends 0.1 µm below the chord from (0, 0) to (2, 0), and the
    /// region beside it kept the sliver between the chord and the bend, so the sliver overlaps the fan. The basis on the
    /// sliver's chord names a fan triangle whose side the chord is not; the same pair joined across a side they share passes;
    /// and the overlap's extra area is refused by the area check on its own.
    /// </summary>
    [Fact]
    public void AnOverlappingPair_IsRefusedByName()
    {
        var fan = Tri(U(0, 0), U(1, -0.1), U(1, 1));
        var sliver = Tri(U(0, 0), U(1, -0.1), U(2, 0));
        double metal = 0.55;  // the fan's own area, µm²: it alone covers the region

        string? edge = PlanarBandMesher.CheckRegion([new(fan, null, sliver, U(0, 0), U(2, 0))], metal + 0.1, metal, 0);
        Assert.NotNull(edge);
        Assert.Contains("is not a side of the triangle", edge);

        Assert.Null(PlanarBandMesher.CheckRegion([new(fan, null, sliver, U(0, 0), U(1, -0.1))], metal, metal, 0));

        string? area = PlanarBandMesher.CheckRegion([new(fan, null, sliver, U(0, 0), U(1, -0.1))], metal + 0.1, metal, 0);
        Assert.NotNull(area);
        Assert.Contains("removed metal", area);
        // the outline snap's own allowance is not a defect
        Assert.Null(PlanarBandMesher.CheckRegion([], metal + 0.1, metal, 0.1));

        // a triangle edge handed to a grid cell must lie on one of the cell's faces (F2's upper level: a triangle across a
        // stacked interior paired its diagonal with the grid cell beyond)
        EmPoint[] cell = [U(0, 0), U(5, 0), U(5, 5), U(0, 5)];
        var big = Tri(U(-5, -5), U(5, 5), U(-5, 5));
        string? face = PlanarBandMesher.CheckRegion([new(null, cell, big, U(-5, -5), U(5, 5))], 50, 50, 0);
        Assert.NotNull(face);
        Assert.Contains("lies on no face of the grid cell", face);
    }
}

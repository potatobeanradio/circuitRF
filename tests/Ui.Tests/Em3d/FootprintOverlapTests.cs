// ================================================================
//  FootprintOverlapTests.cs — whether two solids share volume, for the thermal mesher's precedence cut. A pad in its pour's
//  clearance hole, and a via through a plane's antipad, overlap the pour by their boxes and share no metal: each was a cut
//  against a pour with hundreds of holes, and a whole board's thermal model spent hours making them. Conservative: a pair
//  that cannot be judged exactly (anything but a prism standing on the drawing plane) is still cut.
// ================================================================

using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Em3d;
using Xunit;

namespace CircuitRF.Ui.Tests.Em3d;

public class FootprintOverlapTests
{
    private const double Um = 1e-6;

    private static IReadOnlyList<Point2> Square(double x0, double y0, double x1, double y1)
        => [new(x0 * Um, y0 * Um), new(x1 * Um, y0 * Um), new(x1 * Um, y1 * Um), new(x0 * Um, y1 * Um)];

    // a 1 mm pour 35 µm thick with a 200 µm clearance hole at its centre
    private static readonly Em3dExtrudedPolygon Pour = new(Square(0, 0, 1000, 1000), [Square(400, 400, 600, 600)], 0, 35 * Um);

    private static bool MayShare(Em3dPrimitive a, Em3dPrimitive b) => new Em3dFootprintOverlap([a, b]).MayShare(0, 1);

    [Fact]
    public void APadInItsPoursClearanceHole_SharesNothing_AndOneOnTheCopperDoes()
    {
        Assert.False(MayShare(Pour, new Em3dExtrudedPolygon(Square(450, 450, 550, 550), [], 0, 35 * Um)));
        Assert.True(MayShare(Pour, new Em3dExtrudedPolygon(Square(100, 100, 200, 200), [], 0, 35 * Um)));
        Assert.True(MayShare(Pour, new Em3dExtrudedPolygon(Square(350, 450, 450, 550), [], 0, 35 * Um)));   // across the hole's edge
    }

    [Fact]
    public void AViaThroughAnAntipad_SharesNothing_AndOneThroughTheCopperDoes()
    {
        var antipad = new Em3dCylinder(new Point3(500 * Um, 500 * Um, -100 * Um), new Point3(500 * Um, 500 * Um, 200 * Um), 50 * Um);
        var stitch = new Em3dCylinder(new Point3(200 * Um, 200 * Um, -100 * Um), new Point3(200 * Um, 200 * Um, 200 * Um), 50 * Um);
        Assert.False(MayShare(Pour, antipad));
        Assert.True(MayShare(Pour, stitch));
    }

    [Fact]
    public void SolidsThatOnlyTouch_ShareNothing_AndOneNotAPrismIsAlwaysCut()
    {
        Assert.False(MayShare(Pour, new Em3dExtrudedPolygon(Square(0, 0, 1000, 1000), [], 35 * Um, 70 * Um)));   // the layer above
        Assert.False(MayShare(Pour, new Em3dExtrudedPolygon(Square(1000, 0, 1200, 1000), [], 0, 35 * Um)));      // edge to edge
        // a tetrahedron sitting in the hole: its box overlaps the pour's, and nothing exact is known of it
        var tet = new Em3dPolyhedron([new(450 * Um, 450 * Um, 0), new(550 * Um, 450 * Um, 0), new(500 * Um, 550 * Um, 0), new(500 * Um, 500 * Um, 30 * Um)],
                                     [new([0, 1, 2], [], "a"), new([0, 1, 3], [], "b"), new([1, 2, 3], [], "c"), new([2, 0, 3], [], "d")]);
        Assert.True(MayShare(Pour, tet));
    }
}

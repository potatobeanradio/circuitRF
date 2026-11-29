// Whether two solids share volume, for the precedence cut a Gmsh writer states. Their boxes overlapping is not enough on a
// board: a pad sits in a clearance hole of its layer's pour, and a via passes a plane through an antipad, with every box
// overlapping and no metal shared. Each such pair was a BooleanDifference against a pour with hundreds of holes, seconds
// apiece, and a whole board's thermal model spent hours cutting nothing.
//
// Conservative by construction: false only when the two certainly share no volume. A cut kept that was not needed costs
// time; a cut skipped that was needed would leave two solids claiming one region.

using Clipper2Lib;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Em3d;

internal sealed class Em3dFootprintOverlap
{
    // nanometres: a layout coordinate is an integer number of them, so edges two solids share land on the same integers and
    // meet with zero area
    private const double Scale = 1e9;
    private const int CircleSides = 32;

    private readonly IReadOnlyList<Em3dPrimitive> _primitives;
    private readonly (double X0, double Y0, double Z0, double X1, double Y1, double Z1)[] _bounds;
    private readonly Paths64?[] _footprints;
    private readonly bool[] _built;

    public Em3dFootprintOverlap(IReadOnlyList<Em3dPrimitive> primitives)
    {
        _primitives = primitives;
        _bounds = [.. primitives.Select(Em3dProblem.Bounds)];
        _footprints = new Paths64?[primitives.Count];
        _built = new bool[primitives.Count];
    }

    public (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Bounds(int i) => _bounds[i];

    /// <summary>Whether solids <paramref name="i"/> and <paramref name="j"/> may share volume: their boxes overlap, and, when
    /// both are prisms standing on the drawing plane, their footprints share area.</summary>
    public bool MayShare(int i, int j)
    {
        var (a, b) = (_bounds[i], _bounds[j]);
        const double tol = 1e-12;
        bool boxes = a.X0 < b.X1 - tol && b.X0 < a.X1 - tol && a.Y0 < b.Y1 - tol && b.Y0 < a.Y1 - tol && a.Z0 < b.Z1 - tol && b.Z0 < a.Z1 - tol;
        if (!boxes) return false;
        if (Footprint(i) is not { } fi || Footprint(j) is not { } fj) return true;
        // the larger footprint clipped to the smaller's box first: a pour with hundreds of holes against one pad
        var (big, small, smallBox) = Area(fi) >= Area(fj) ? (fi, fj, _bounds[j]) : (fj, fi, _bounds[i]);
        var rect = new Rect64(Nm(smallBox.X0) - 1, Nm(smallBox.Y0) - 1, Nm(smallBox.X1) + 1, Nm(smallBox.Y1) + 1);
        var near = Clipper.RectClip(rect, big);
        if (near.Count == 0) return false;
        var shared = Clipper.Intersect(near, small, FillRule.EvenOdd);
        return shared.Sum(p => Math.Abs(Clipper.Area(p))) > 0;
    }

    /// <summary>Whether solid <paramref name="inner"/> lies wholly inside solid <paramref name="outer"/>: a cut by the outer one
    /// then takes the inner one's space too, and the inner one as a second tool of the same cut is redundant (a via's bore,
    /// inside its barrel). Judged exactly for two upright cylinders only; anything else answers false, keeping the tool.</summary>
    public bool Inside(int inner, int outer)
    {
        if (_primitives[inner] is not Em3dCylinder a || _primitives[outer] is not Em3dCylinder b || !Upright(a) || !Upright(b)) return false;
        var (ai, bo) = (_bounds[inner], _bounds[outer]);
        if (ai.Z0 < bo.Z0 || ai.Z1 > bo.Z1) return false;
        double d = Math.Sqrt(Math.Pow(a.AxisStart.X - b.AxisStart.X, 2) + Math.Pow(a.AxisStart.Y - b.AxisStart.Y, 2));
        return d + a.Radius <= b.Radius;
    }

    private static bool Upright(Em3dCylinder c) => Math.Abs(c.AxisEnd.X - c.AxisStart.X) < 1e-12 && Math.Abs(c.AxisEnd.Y - c.AxisStart.Y) < 1e-12;

    private static double Area(Paths64 p) => Math.Abs(p.Sum(Clipper.Area));

    private static long Nm(double metres) => (long)Math.Round(metres * Scale);

    /// <summary>The solid's footprint on the drawing plane when it is a prism along z (an extruded polygon, a box, an upright
    /// cylinder); null otherwise. A cylinder's is the polygon round its circle, never inside it.</summary>
    private Paths64? Footprint(int i)
    {
        if (_built[i]) return _footprints[i];
        _built[i] = true;
        Path64 Ring(IEnumerable<Point2> pts) => [.. pts.Select(p => new Point64(Nm(p.X), Nm(p.Y)))];
        Paths64? f = _primitives[i] switch
        {
            Em3dExtrudedPolygon e => [Ring(e.Outline), .. e.Holes.Select(Ring)],
            Em3dBox b => [[new(Nm(b.Min.X), Nm(b.Min.Y)), new(Nm(b.Max.X), Nm(b.Min.Y)), new(Nm(b.Max.X), Nm(b.Max.Y)), new(Nm(b.Min.X), Nm(b.Max.Y))]],
            Em3dCylinder c when Upright(c) => [Circle(c)],
            _ => null,
        };
        return _footprints[i] = f;

        static Path64 Circle(Em3dCylinder c)
        {
            double r = c.Radius / Math.Cos(Math.PI / CircleSides);   // circumscribed: the circle lies inside it
            return [.. Enumerable.Range(0, CircleSides).Select(k =>
            {
                double t = 2 * Math.PI * k / CircleSides;
                return new Point64((long)Math.Round((c.AxisStart.X + r * Math.Cos(t)) * Scale), (long)Math.Round((c.AxisStart.Y + r * Math.Sin(t)) * Scale));
            })];
        }
    }
}

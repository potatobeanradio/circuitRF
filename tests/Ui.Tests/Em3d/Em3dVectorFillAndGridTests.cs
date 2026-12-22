// Copy Window's 3D lines, 2026-12-13 — "Filled lines" (each object filled with its colour where it shows), the band count a
// field plot is cut into, and the drawing plane's grid as the view draws it; a slab drawn whole and the ports as the view draws them
// (src/Render/RESOLVED.md).

using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Fields;
using SkiaSharp;
using Clipper2Lib;
using Xunit;

namespace CircuitRF.Ui.Tests.Em3d;

public sealed class Em3dVectorFillAndGridTests
{
    private const double Mm = 1e-3;
    private static readonly IReadOnlyDictionary<string, SKColor> NoColours = new Dictionary<string, SKColor>();
    private static readonly SKColor Line = new(46, 51, 61), AxisU = new(220, 60, 60), AxisV = new(60, 170, 70);

    private static Em3dSolid Box(string name, double x0, double y0, double z0, double x1, double y1, double z1)
        => new(name, "Copper", Em3dRole.Conductor, new Em3dBox(new Point3(x0 * Mm, y0 * Mm, z0 * Mm), new Point3(x1 * Mm, y1 * Mm, z1 * Mm)), 0);

    private static Em3dProblem Problem(params Em3dSolid[] solids) => Problem([], solids);

    private static Em3dProblem Problem(IReadOnlyList<Em3dPort> ports, params Em3dSolid[] solids)
    {
        var a = Em3dBoundaryKind.Absorbing;
        return new Em3dProblem(solids, [], [], ports,
            new Em3dAirBox(new Point3(-50 * Mm, -50 * Mm, -50 * Mm), new Point3(50 * Mm, 50 * Mm, 50 * Mm), new Em3dFaces(a, a, a, a, a, a)),
            new Em3dFrequency(1e9, 1e9, 1, Em3dSweepKind.Linear), 25);
    }

    /// <summary>The XY plane's grid at z = 0: minor 1 mm, major every 10, a minor cell 20 view pixels at the focus.</summary>
    private static Em3dPictureGrid Grid(double minorPixels = 20)
        => new(new Point3(1, 0, 0), new Point3(0, 1, 0), new Point3(0, 0, 1), 0, Mm, 10, minorPixels, Line, 0.5f, AxisU, AxisV, 0.85f)
        {
            PixelUv = Mm / minorPixels,
        };

    private static double Area(IReadOnlyList<IReadOnlyList<Uv>> rings)
        => Math.Abs(rings.Sum(r => Enumerable.Range(0, r.Count).Sum(i => r[i].U * r[(i + 1) % r.Count].V - r[(i + 1) % r.Count].U * r[i].V) / 2));

    [Fact]
    public void FilledLines_ABoxPartlyUnderAnother_IsFilledOnlyWhereItShows()
    {
        var problem = Problem(Box("low", 0, 0, 0, 10, 10, 1), Box("high", 5, 0, 2, 15, 10, 3));
        var pic = Em3dDrawingExport.Picture(problem, Em3dProjection.Standard(Em3dStandardView.Top), NoColours, ColorTheme.BuiltIn, null,
                                            fills: true);
        double low = pic.Scene.Fills.Where(f => f.Object == "low").Sum(f => Area(f.Rings));
        double high = pic.Scene.Fills.Where(f => f.Object == "high").Sum(f => Area(f.Rings));
        Assert.Equal(50 * Mm * Mm, low, 1e-6 * Mm * Mm);
        Assert.Equal(100 * Mm * Mm, high, 1e-6 * Mm * Mm);
        Assert.Empty(Em3dDrawingExport.Picture(problem, Em3dProjection.Standard(Em3dStandardView.Top), NoColours, ColorTheme.BuiltIn, null)
                                      .Scene.Fills);
    }

    /// <summary>An edge that ends a little way under another object stops at that object's outline. Hidden stretches were found by
    /// sampling the edge, so one shorter than a sample step was drawn over what hides it.</summary>
    [Fact]
    public void AnEdgeEndingJustUnderAnotherObject_StopsAtItsOutline()
    {
        var problem = Problem(Box("strip", 0, 0, 0, 10, 1, 1), Box("cover", 9.99, -1, 2, 40, 2, 3));
        var lines = Em3dDrawingExport.Picture(problem, Em3dProjection.Standard(Em3dStandardView.Top), NoColours, ColorTheme.BuiltIn, null).Scene.Lines
                                     .Where(l => l.Object == "strip").ToList();
        Assert.Equal(3, lines.Count);
        Assert.Equal(9.99 * Mm, lines.Max(l => Math.Max(l.A.U, l.B.U)), 1e-6 * Mm);
    }

    /// <summary>A via runs up through the metal it joins, its top flush with the metal's, and the metal's colour shows there.</summary>
    [Fact]
    public void FilledLines_AViaFlushWithAMetal_IsUnderIt()
    {
        var problem = Problem(Box("metal", 0, 0, 0, 10, 10, 1), Box("via", 4, 4, -3, 6, 6, 1));
        var pic = Em3dDrawingExport.Picture(problem, Em3dProjection.Standard(Em3dStandardView.Top), NoColours, ColorTheme.BuiltIn, null,
                                            fills: true, vias: new HashSet<string> { "via" });
        Assert.Equal("metal", Assert.Single(pic.Scene.Fills).Object);
        Assert.Equal(100 * Mm * Mm, Area(pic.Scene.Fills[0].Rings), 1e-6 * Mm * Mm);
    }

    /// <summary>A film between two plates is thinner than a ten-thousandth of the model, and in a close-up of its edge it is what
    /// there is to see: left out, the two metals had a white gap between them.</summary>
    [Fact]
    public void FilledLines_AThinFilm_IsFilledInItsOwnCloseUp()
    {
        var problem = Problem(Box("lower", -40, -40, 0, 40, 40, 1), Box("film", 0, 0, 1, 10, 10, 1.001), Box("upper", 0, 0, 1.001, 10, 10, 2));
        var side = Em3dProjection.Standard(Em3dStandardView.Front);
        var pic = Em3dDrawingExport.Picture(problem, side, NoColours, ColorTheme.BuiltIn, null, fills: true,
                                            window: new Em3dPictureWindow(side.Project(new Point3(5 * Mm, 0, 1.0005 * Mm)), 0.02 * Mm, 0.01 * Mm));
        Assert.True(pic.Scene.Fills.Where(f => f.Object == "film").Sum(f => Area(f.Rings)) > 0.039 * 0.001 * Mm * Mm);
    }

    [Fact]
    public void FilledLines_APinThroughAWall_IsCutWhereItMeetsTheWall_WithNoGapAndNoOverlap()
    {
        // The pin's long facets cross the wall's face, so which of the two is nearer changes along each overlap. Deciding it once
        // per overlap ran some facets on over the wall (a sawtooth) and cut a hole in the wall beside others; subtracting the
        // overlap clipped to a facet seen almost edge-on left slivers of the pin showing through the wall.
        var wall = Box("wall", -2, -3, -3, 0, 3, 3);
        var pin = new Em3dSolid("pin", "Copper", Em3dRole.Conductor,
                                new Em3dCylinder(new Point3(-4 * Mm, 0, 0), new Point3(4 * Mm, 0, 0), 0.5 * Mm), 1);
        var projection = Em3dProjection.Standard(Em3dStandardView.Isometric);
        var pic = Em3dDrawingExport.Picture(Problem(wall, pin), projection, NoColours, ColorTheme.BuiltIn, null, fills: true);
        static PathsD Paths(IEnumerable<Em3dSceneFill> fills)
            => [.. fills.SelectMany(f => f.Rings).Select(r => new PathD(r.Select(q => new PointD(q.U / Mm, q.V / Mm))))];
        var w = Clipper.Union(Paths(pic.Scene.Fills.Where(f => f.Object == "wall")), FillRule.NonZero);
        var p = Clipper.Union(Paths(pic.Scene.Fills.Where(f => f.Object == "pin")), FillRule.NonZero);
        double pinArea = Clipper.Area(p);
        Assert.True(pinArea > 1, "the pin shows where it leaves the wall");

        // no gap: the wall's outline (its corners' hull) is all wall or pin
        var corners = new List<PointD>();
        foreach (double x in new[] { -2.0, 0 }) foreach (double y in new[] { -3.0, 3 }) foreach (double z in new[] { -3.0, 3 })
        {
            var q = projection.Project(new Point3(x * Mm, y * Mm, z * Mm));
            corners.Add(new PointD(q.U / Mm, q.V / Mm));
        }
        var hull = Clipper.Union([.. Hull(corners)], FillRule.NonZero);
        double gap = Math.Abs(Clipper.Area(Clipper.Difference(hull, Clipper.Union(w, p, FillRule.NonZero), FillRule.NonZero)));
        Assert.True(gap < 1e-3, $"the wall has a gap of {gap:G3} mm²");
        // no overlap past a hairline along the pin's outline (a hole thinner than the fills' MinWidth is filled in)
        double both = Math.Abs(Clipper.Area(Clipper.Intersect(w, p, FillRule.NonZero)));
        Assert.True(both < 0.005 * pinArea, $"the wall and the pin overlap by {both:G3} mm² of the pin's {pinArea:G3}");
    }

    private static IEnumerable<PathD> Hull(List<PointD> pts)
    {
        var s = pts.OrderBy(q => q.x).ThenBy(q => q.y).ToList();
        double Cross(PointD o, PointD a, PointD b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
        var h = new List<PointD>();
        foreach (var pass in new[] { s, Enumerable.Reverse(s).ToList() })
        {
            int start = h.Count;
            foreach (var q in pass)
            {
                while (h.Count >= start + 2 && Cross(h[^2], h[^1], q) <= 0) h.RemoveAt(h.Count - 1);
                h.Add(q);
            }
            h.RemoveAt(h.Count - 1);
        }
        yield return new PathD(h);
    }

    [Fact]
    public void AFieldPlot_IsCutIntoTheBandCountAsked()
    {
        var v = new List<FieldVertex>();
        FieldVertex At(double x, double y) => new() { X = (float)(x * Mm), Y = (float)(y * Mm), R0 = (float)(x / 10) };
        v.AddRange([At(0, 0), At(10, 0), At(10, 10), At(0, 0), At(10, 10), At(0, 10)]);
        var field = new Em3dPictureField("ramp", [.. v], new FieldQuantity(new FieldArrayInfo("V", 1, false, false), false, FieldMode.Value),
                                         new FieldColorScale(false, 0, 1, 100, false, ""), 0);
        var pic = Em3dDrawingExport.Picture(Problem(Box("post", 20, 20, -1, 21, 21, 0)), Em3dProjection.Standard(Em3dStandardView.Top),
                                            NoColours, ColorTheme.BuiltIn, null, fields: [field], bands: 64);
        var bands = pic.Scene.Fields.Single().Bands;
        Assert.Equal(Enumerable.Range(0, 64), bands.Select(b => b.Index));
        // nested: band k covers the sheet from k/64 up
        Assert.Equal((1 - 32 / 64.0) * 100 * Mm * Mm, Area(bands[32].Rings), 1e-6 * 100 * Mm * Mm);
    }

    [Fact]
    public void TheGrid_SeenSquareOn_IsTheViewsWeights_AndHiddenUnderABox()
    {
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        var centre = top.Project(new Point3(0, 0, 0));
        var pic = Em3dDrawingExport.Picture(Problem(Box("block", 2, 2, 1, 8, 8, 2)), top, NoColours, ColorTheme.BuiltIn, null,
                                            window: new Em3dPictureWindow(centre, 20 * Mm, 20 * Mm), grid: Grid());
        var grid = pic.Scene.Grid;
        // fs_grid's grid_weight at 20 px a minor cell: a minor line 0.45 of the alpha, a major one all of it; the axes their own
        Assert.Contains(grid, s => s.Colour == Line.WithAlpha((byte)Math.Round(255 * 0.5 * 0.45)));
        Assert.Contains(grid, s => s.Colour == Line.WithAlpha((byte)Math.Round(255 * 0.5)));
        Assert.Contains(grid, s => s.Colour.WithAlpha(255) == AxisU);
        Assert.Contains(grid, s => s.Colour.WithAlpha(255) == AxisV);
        Assert.Equal(2, grid.Select(s => s.Colour).Where(c => c.WithAlpha(255) == Line).Distinct().Count());

        // nothing under the block's footprint, and the lines through it are drawn either side of it
        var (lo, hi) = (top.Project(new Point3(2 * Mm, 2 * Mm, 0)), top.Project(new Point3(8 * Mm, 8 * Mm, 0)));
        double u0 = Math.Min(lo.U, hi.U) + 1e-6, u1 = Math.Max(lo.U, hi.U) - 1e-6, v0 = Math.Min(lo.V, hi.V) + 1e-6, v1 = Math.Max(lo.V, hi.V) - 1e-6;
        foreach (var s in grid)
            for (int k = 0; k <= 20; k++)
            {
                double u = s.A.U + k / 20.0 * (s.B.U - s.A.U), w = s.A.V + k / 20.0 * (s.B.V - s.A.V);
                Assert.False(u > u0 && u < u1 && w > v0 && w < v1, $"a grid line under the block at ({u}, {w})");
            }
        var x5 = top.Project(new Point3(5 * Mm, 0, 0)).U;
        Assert.Equal(2, grid.Count(s => Math.Abs(s.A.U - x5) < 1e-9 && Math.Abs(s.B.U - x5) < 1e-9));
    }

    /// <summary>In perspective the pieces are cut along the picture: cut along the line in the world, a coarse level's pieces were
    /// tens of metres long, each one's middle at the horizon where the fade is 0, and the axes vanished.</summary>
    [Fact]
    public void TheGrid_InPerspective_DrawsTheAxes_AndFadesTheMinorLinesWithDistance()
    {
        var iso = Em3dProjection.Standard(Em3dStandardView.Isometric);
        double distance = 60 * Mm;
        var p = iso.WithEye(new Point3(distance * iso.Toward.X, distance * iso.Toward.Y, distance * iso.Toward.Z), distance);
        // a 600 px pane 30 mm tall at the focal distance: 0.05 mm a pixel; the focus is near the origin, so 1 mm is about 20 px
        var pic = Em3dDrawingExport.Picture(Problem(Box("block", 2, 2, 0, 4, 4, 1)), p, NoColours, ColorTheme.BuiltIn, null,
                                            window: new Em3dPictureWindow(p.Project(new Point3(0, 0, 0)), 15 * Mm, 15 * Mm),
                                            grid: Grid() with { PixelUv = 0.05 * Mm });
        var grid = pic.Scene.Grid;
        Assert.Contains(grid, s => s.Colour.WithAlpha(255) == AxisU && s.Colour.Alpha > 100);
        Assert.Contains(grid, s => s.Colour.WithAlpha(255) == AxisV && s.Colour.Alpha > 100);
        var minor = grid.Where(s => s.Colour.WithAlpha(255) == Line).Select(s => s.Colour.Alpha).ToList();
        Assert.True(minor.Count(a => a < 40) > 0 && minor.Distinct().Count() > 5,
                    $"alphas {string.Join(" ", minor.Distinct().Order())}");
    }

    [Fact]
    public void ASlabAsWideAsTheAirBox_IsDrawnWhole_InAPictureOfTheView()
    {
        // a drawing sheet frames its views on the content and cuts a slab down to it; a picture of the view keeps it as the view does,
        // less the chip on it
        var problem = Problem(Box("slab", -50, -50, -2, 50, 50, 0), Box("chip", 0, 0, 0, 2, 2, 1));
        var pic = Em3dDrawingExport.Picture(problem, Em3dProjection.Standard(Em3dStandardView.Top), NoColours, ColorTheme.BuiltIn, null,
                                            fills: true);
        Assert.Equal((100 * 100 - 2 * 2) * Mm * Mm, pic.Scene.Fills.Where(f => f.Object == "slab").Sum(f => Area(f.Rings)), 1e-3 * Mm * Mm);
    }

    [Fact]
    public void ALumpedPort_IsDrawnAsTheViewDrawsIt_AndHiddenUnderABox()
    {
        // a 4 x 2 mm port flat on the slab's top, its left half under a box
        var port = new Em3dPort(1, "P1", "a", "b", new Point3(0, 0, 0), new Point3(4 * Mm, 2 * Mm, 0), new Point3(1, 0, 0), 50,
                                new Em3dReferencePlane(new Point3(0, 0, 0), new Point3(1, 0, 0), 0));
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        double Drawn(Em3dProblem pr)
            => Em3dDrawingExport.Picture(pr, top, NoColours, ColorTheme.BuiltIn, null).Scene.PortFills
                                .Where(f => f.Ink != Em3dPortInk.Arrow).Sum(f => Area(f.Rings));
        var open = Problem([port], Box("slab", -10, -10, -1, 10, 10, 0));
        var pic = Em3dDrawingExport.Picture(open, top, NoColours, ColorTheme.BuiltIn, null);
        Assert.Contains(pic.Scene.PortFills, f => f.Ink == Em3dPortInk.Pin);
        Assert.Contains(pic.Scene.PortFills, f => f.Ink == Em3dPortInk.Partner);
        Assert.Contains(pic.Scene.PortFills, f => f.Ink == Em3dPortInk.Arrow);
        Assert.NotEmpty(pic.Scene.PortLines);
        Assert.Equal(8 * Mm * Mm, Drawn(open), 1e-3 * Mm * Mm);
        Assert.Equal(4 * Mm * Mm, Drawn(Problem([port], Box("slab", -10, -10, -1, 10, 10, 0), Box("lid", -1, -1, 1, 2, 3, 2))), 0.05 * Mm * Mm);
    }

    [Fact]
    public void TheAirBox_IsDrawn_AsTheViewDrawsIt_UnlessTheViewHidesIt()
    {
        // seen from the top, the box's outline is its 100 mm square, the chip's edges hiding none of it
        var problem = Problem(Box("chip", 0, 0, 0, 2, 2, 1));
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        var drawn = Em3dDrawingExport.Picture(problem, top, NoColours, ColorTheme.BuiltIn, null).Scene.AirBox;
        double length = drawn.Sum(l => Math.Sqrt((l.B.U - l.A.U) * (l.B.U - l.A.U) + (l.B.V - l.A.V) * (l.B.V - l.A.V)));
        Assert.True(length >= 4 * 100 * Mm * (1 - 1e-6), $"{length / Mm} mm drawn");
        Assert.Empty(Em3dDrawingExport.Picture(problem, top, NoColours, ColorTheme.BuiltIn,
                                               new HashSet<string> { Scene3DBuilder.AirBoxEdgesName }).Scene.AirBox);
    }
}

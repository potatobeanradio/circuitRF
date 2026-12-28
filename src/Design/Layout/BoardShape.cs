// What the board-outline layers say: where there is board, and where it has been milled away. The one reading of them; every
// reader that needs the board or a hole in it starts here.
//
// AN OPENING IS A HOLE. A closed region wholly inside another is an opening, one inside that an island again, by depth. A package's
// land pattern brings an opening too (GeneratedTag): that one is an opening whether or not any outline is drawn, and is never the
// board, which an opening alone on the outline layer would otherwise be read as.

using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Engine.Mom;
using Clipper2Lib;

namespace CircuitRF.Design.Layout;

/// <param name="Regions">The board, each region with its openings as holes. Empty when no outline is drawn.</param>
/// <param name="Openings">Every opening: the packages' and the ones drawn inside the outline.</param>
/// <param name="Lines">How many of the outline's pieces are a line drawn round the board rather than the board.</param>
public sealed record BoardShape(IReadOnlyList<PlanarPolygon> Regions, IReadOnlyList<PlanarPolygon> Openings, int Lines)
{
    /// <summary>The <see cref="LayoutShape.Generated"/> tag of the opening a package's land pattern needs in the board.</summary>
    public const string GeneratedTag = "board-opening";

    /// <summary>The tag of the board edge a product drawn to stand on a larger board has for its own 3D view and solves. Where its cell is placed on
    /// another board that board goes on under it, so there the edge is neither an edge nor an opening.</summary>
    public const string ModuleEdgeTag = "module-edge";

    /// <summary>How far generated copper stays from an opening's routed edge, µm.</summary>
    public const double CopperClearanceMicrons = 250;

    public static bool IsPackageOpening(LayoutShape shape) => shape.Generated == GeneratedTag;

    /// <summary>
    /// Reads the outline layers' shapes. Coordinates come back times <paramref name="perDbu"/>.
    /// </summary>
    /// <param name="closedStrokes">Regions the caller read from strokes itself, to be taken with the rest.</param>
    /// <param name="inflateLines">Read a line's board to its centre line, the edge a Gerber profile is drawn on, rather than to the inside
    /// of its ink. Its strokes are then joined where they only touch, too.</param>
    /// <param name="notBoard">Drops a region before it is taken as board or opening: a fabricator's drilled target.</param>
    internal static BoardShape Read(IReadOnlyList<LayoutShape> outline, Technology tech, double perDbu,
                                    IReadOnlyList<PlanarPolygon>? closedStrokes = null, bool inflateLines = false,
                                    Func<PlanarPolygon, bool>? notBoard = null)
    {
        var packages = outline.Where(IsPackageOpening).SelectMany(s => PlanarExtractor.ToPolygons(s, tech, perDbu)).ToList();
        var drawn = new List<PlanarPolygon>(closedStrokes ?? []);
        // A shape inside another is kept out of the union that joins the ones that touch: the union would swallow it.
        var closed = outline.Where(s => !IsPackageOpening(s) && s is not (LabelShape or BitmapShape)).ToList();
        foreach (var level in closed.GroupBy(s => Depth(s, closed, tech)).OrderBy(g => g.Key))
            foreach (var (shape, _) in PlanarExtractor.MergeOverlapping([.. level.Select(s => (s, 0))], tech, out _, out _, touching: inflateLines))
                drawn.AddRange(PlanarExtractor.ToPolygons(shape, tech, perDbu));

        var regions = Em3dLayoutSolids.Builder.BoardRegions(drawn, out int lines, out int fromLines);
        if (inflateLines && fromLines > 0 && outline.OfType<PathShape>().Where(p => !IsPackageOpening(p)).MaxBy(p => p.Width) is { Width: > 0 } line)
            for (int i = regions.Count - fromLines; i < regions.Count; i++) regions[i] = Inflate(regions[i], line.Width * perDbu / 2) ?? regions[i];
        if (notBoard is not null) regions.RemoveAll(r => notBoard(r));

        double metres = perDbu == 1.0 ? 1e-9 : 1;
        var board = Nest(regions);
        // An opening is a hole in the board less any board standing inside it.
        var openings = board.SelectMany(b => b.HoleRings, (b, h) => (Board: b, Hole: new PlanarPolygon(h)))
                            .SelectMany(x => Cut([x.Hole], [.. board.Where(o => !ReferenceEquals(o, x.Board))], metres));
        return new BoardShape(Cut(board, packages, metres), [.. packages, .. openings], lines);
    }

    /// <summary>The openings in <paramref name="shapes"/> and in every package <paramref name="instances"/> places, at any depth, in DBU: what
    /// copper has to stay out of.</summary>
    public static IReadOnlyList<PlanarPolygon> OpeningsOf(IReadOnlyList<LayoutShape> shapes, IEnumerable<LayoutInstance> instances,
                                                          string? baseDir, Technology tech, int dbuPerMicron)
    {
        var keys = Em3dGenerator.BoardOutlineLayers(tech);
        var outline = shapes.Where(s => IsPackageOpening(s) || keys.Contains(s.Layer)).ToList();
        var found = outline.Count == 0 ? [] : Read(outline, tech, 1.0).Openings.ToList();
        foreach (var p in PlacedPackages.Of([.. instances], baseDir ?? "", tech).Where(p => p.Body.Cutout))
            found.Add(new PlanarPolygon([.. CutoutLandPattern.Opening(p.Body).Select(q => p.At(q.X, q.Y, dbuPerMicron)).Select(q => new EmPoint(q.X, q.Y))]));
        return found;
    }

    /// <summary><paramref name="openings"/>, each grown by <paramref name="by"/>, as Clipper paths on the DBU grid.</summary>
    public static Paths64 Grown(IEnumerable<PlanarPolygon> openings, double by)
    {
        var paths = new Paths64();
        foreach (var o in openings) paths.AddRange(Rings(o));
        return by == 0 ? paths : Clipper.InflatePaths(paths, by, JoinType.Round, EndType.Polygon, 2.0, 100);
    }

    /// <summary>How many of the other closed shapes hold <paramref name="s"/> wholly inside, clear of their edges.</summary>
    private static int Depth(LayoutShape s, IReadOnlyList<LayoutShape> all, Technology tech)
    {
        if (all.Count < 2) return 0;
        var box = LayoutGeometry.BboxOf(s);
        int depth = 0;
        foreach (var o in all)
        {
            if (ReferenceEquals(o, s) || o is PathShape) continue;
            var b = LayoutGeometry.BboxOf(o);
            if (!(b.MinX < box.MinX && b.MinY < box.MinY && b.MaxX > box.MaxX && b.MaxY > box.MaxY)) continue;
            var outer = new Paths64(PlanarExtractor.ToPolygons(o, tech, 1.0).SelectMany(q => Rings(q)));
            var mine = new Paths64(PlanarExtractor.ToPolygons(s, tech, 1.0).SelectMany(q => Rings(q)));
            if (mine.Count > 0 && Clipper.Difference(Clipper.InflatePaths(mine, 1, JoinType.Miter, EndType.Polygon), outer, FillRule.NonZero).Count == 0) depth++;
        }
        return depth;
    }

    /// <summary><paramref name="regions"/> with each one that lies wholly inside another cut out of it, by depth. The same list when none
    /// does.</summary>
    private static List<PlanarPolygon> Nest(List<PlanarPolygon> regions)
    {
        if (regions.Count < 2) return regions;
        int[] depth = [.. regions.Select(r => regions.Count(o => !ReferenceEquals(o, r) && Holds(o, r)))];
        if (depth.All(d => d == 0)) return regions;
        var board = new List<PlanarPolygon>();
        for (int i = 0; i < regions.Count; i++)
        {
            if (depth[i] % 2 == 1) continue;
            var holes = regions.Where((h, k) => depth[k] == depth[i] + 1 && Holds(regions[i], h)).Select(h => h.Outer).ToList();
            board.Add(holes.Count == 0 ? regions[i] : new PlanarPolygon(regions[i].Outer, [.. regions[i].HoleRings, .. holes]));
        }
        return board;

        static bool Holds(PlanarPolygon outer, PlanarPolygon inner)
        {
            var (x0, y0, x1, y1) = outer.Bounds();
            var (a0, b0, a1, b1) = inner.Bounds();
            return x0 < a0 && y0 < b0 && x1 > a1 && y1 > b1 && inner.Outer.All(p => outer.Contains(p.X, p.Y));
        }
    }

    /// <summary><paramref name="regions"/> less <paramref name="openings"/>: one wholly inside becomes a hole, one that crosses an edge a notch.
    /// A region no opening reaches comes back as it was.</summary>
    /// <param name="metres">What one unit of the coordinates is: the cut is made on a nanometre grid.</param>
    internal static IReadOnlyList<PlanarPolygon> Cut(IReadOnlyList<PlanarPolygon> regions, IReadOnlyList<PlanarPolygon> openings, double metres = 1)
    {
        if (openings.Count == 0 || regions.Count == 0) return regions;
        var result = new List<PlanarPolygon>();
        foreach (var r in regions)
        {
            var (x0, y0, x1, y1) = r.Bounds();
            IReadOnlyList<PlanarPolygon>? left = null;
            // One at a time: two openings that overlap, read even-odd together, would leave the part they share.
            foreach (var o in openings)
            {
                var (a0, b0, a1, b1) = o.Bounds();
                if (!(a0 < x1 && a1 > x0 && b0 < y1 && b1 > y0)) continue;
                IReadOnlyList<PlanarPolygon> cut = [Scaled(o, metres)], from = left ?? [Scaled(r, metres)];
                if (SlabLateralBound.IntersectionArea(from, cut) > 0) left = SlabLateralBound.Subtract(from, cut);
            }
            if (left is null) result.Add(r); else result.AddRange(left.Select(p => Scaled(p, 1 / metres)));
        }
        return result;
    }

    private static PlanarPolygon Scaled(PlanarPolygon p, double by)
    {
        if (by == 1) return p;
        IReadOnlyList<EmPoint> Ring(IReadOnlyList<EmPoint> ring) => [.. ring.Select(q => new EmPoint(q.X * by, q.Y * by))];
        return new PlanarPolygon(Ring(p.Outer), p.HoleRings.Count > 0 ? [.. p.HoleRings.Select(Ring)] : null);
    }

    private static PlanarPolygon? Inflate(PlanarPolygon p, double by)
    {
        double grid = 1e3 / Math.Max(by, double.Epsilon);
        var grown = Clipper.InflatePaths(new Paths64(Rings(p, grid)), by * grid, JoinType.Miter, EndType.Polygon);
        if (grown.Count == 0) return null;
        List<EmPoint> Back(Path64 path) => [.. path.Select(q => new EmPoint(q.X / grid, q.Y / grid))];
        var outer = grown.MaxBy(q => Math.Abs(Clipper.Area(q)))!;
        var holes = grown.Where(q => !ReferenceEquals(q, outer)).Select(IReadOnlyList<EmPoint> (q) => Back(q)).ToList();
        return new PlanarPolygon(Back(outer), holes.Count > 0 ? holes : null);
    }

    private static IEnumerable<Path64> Rings(PlanarPolygon p) => Rings(p, 1);
    private static IEnumerable<Path64> Rings(PlanarPolygon p, double grid)
        => p.HoleRings.Select(h => Path(h, grid, positive: false)).Prepend(Path(p.Outer, grid, positive: true));

    private static Path64 Path(IReadOnlyList<EmPoint> ring, double grid, bool positive)
    {
        var path = new Path64(ring.Select(q => new Point64((long)Math.Round(q.X * grid), (long)Math.Round(q.Y * grid))));
        if (Clipper.IsPositive(path) != positive) path.Reverse();
        return path;
    }
}

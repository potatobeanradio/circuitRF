// DOES THE MESH CONDUCT WHERE THE ARTWORK DOES?
//
// A grid cell is metal or it is not, so where the grid stands for a curved or oblique edge (Boundary cells = Staircase, or a
// band region that was left on the grid) a cell wider than a gap can carry current across it, and a cell as wide as a trace can
// break it. The answer is then another circuit's: a coil whose turns the mesh joined read a sixth of its inductance, and nothing
// in the run said so. This asks the finished mesh both questions and names the place.

using CircuitRF.Engine.Mom;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Em;

/// <summary>Compares what a planar mesh connects with what the artwork connects, level by level.</summary>
public static class PlanarMeshConnectivity
{
    /// <summary>A piece of a conductor smaller than this fraction of it is a sliver the mesher left out, not a break.</summary>
    private const double LeastPiece = 0.05;

    /// <summary>Outline points visited before the check gives up: it is advice, and a whole board is not kept waiting for it.</summary>
    private const long WorkLimit = 200_000_000;

    /// <summary>A warning for each level where the mesh joins metal the artwork keeps apart, for each conductor it breaks, and for posts that
    /// join nothing.</summary>
    public static IReadOnlyList<EmFinding> Check(PlanarProblem problem, PlanarMesh mesh)
    {
        var findings = new List<EmFinding>();
        long work = 0;
        var parent = Enumerable.Range(0, mesh.Cells.Count).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        foreach (var b in mesh.Bases)
            if (!b.AttachesToGround) parent[Root(b.CellA)] = Root(b.CellB);

        // Thick metal: the engine leaves out the walls of a gap the mesh has closed (PlanarThickMesh.ApartFromEachOther).
        if (problem.HasThickMetal)
        {
            var (touching, walled) = PlanarThickProblem.Touching(problem, mesh);
            if (touching > 0)
            {
                string text = $"Conductors touch in the mesh along {touching * 1e6:0.#} µm where the artwork has a gap ({100 * touching / (walled + 2 * touching):0.#} % " +
                              "of the outline), so their facing side walls are left out there. Cells across conductor set higher resolves the gap.";
                findings.Add(touching > 0.05 * walled ? EmFinding.Warn(text) : EmFinding.Note(text));
            }
        }

        for (int level = 0; level < problem.Layers.Count; level++)
        {
            var polygons = problem.Layers[level].Polygons;
            if (polygons.Count == 0) continue;
            string name = problem.Layers[level].Name;
            var metal = new Metal(polygons);

            int joined = 0;
            (double X, double Y) where = default;
            foreach (var b in mesh.Bases)
            {
                if (b.LayerIndex != level || b.AttachesToGround || b.Direction == PlanarBasisDirection.Z) continue;
                var (p, q) = (mesh.Cells[b.CellA], mesh.Cells[b.CellB]);
                // two elements of a band or a wall lie on metal as drawn; one beside a grid cell can face the next conductor
                if (p.Region is not null || q.Region is not null || (p.Shape is not null && q.Shape is not null) || p.Film >= 0 || q.Film >= 0) continue;
                if (!metal.Apart(p, q, ref work)) continue;
                if (joined++ == 0) where = (0.25 * (p.XMin + p.XMax + q.XMin + q.XMax), 0.25 * (p.YMin + p.YMax + q.YMin + q.YMax));
                if (work > WorkLimit) return findings;
            }
            if (joined > 0)
                findings.Add(EmFinding.Warn(
                    $"The mesh joins metal on '{name}' that the artwork keeps apart, at {joined} cell face(s), the first near " +
                    $"({where.X * 1e6:0.#}, {where.Y * 1e6:0.#}) µm. A gap there is narrower than a mesh cell, and current crosses it, so " +
                    "the answer is a shorted circuit's. Raise Cells across conductor."));

            for (int k = 0; k < polygons.Count; k++)
            {
                work += (long)mesh.Cells.Count * polygons[k].Outer.Count;
                if (work > WorkLimit) return findings;
                var pieces = new Dictionary<int, (double Area, PlanarCell Cell)>();
                for (int c = 0; c < mesh.Cells.Count; c++)
                {
                    var cell = mesh.Cells[c];
                    if (cell.LayerIndex != level || !polygons[k].Contains(0.5 * (cell.XMin + cell.XMax), 0.5 * (cell.YMin + cell.YMax))) continue;
                    double area = (cell.XMax - cell.XMin) * (cell.YMax - cell.YMin);
                    var had = pieces.GetValueOrDefault(Root(c), (0, cell));
                    pieces[Root(c)] = (had.Item1 + area, had.Item2);
                }
                double total = pieces.Values.Sum(p => p.Area);
                var big = pieces.Values.Where(p => p.Area > LeastPiece * total).OrderBy(p => p.Area).ToList();
                if (big.Count < 2) continue;
                findings.Add(EmFinding.Warn(
                    $"The mesh breaks a conductor on '{name}' that the artwork draws in one piece, into {big.Count}, one of them near " +
                    $"({0.5e6 * (big[0].Cell.XMin + big[0].Cell.XMax):0.#}, {0.5e6 * (big[0].Cell.YMin + big[0].Cell.YMax):0.#}) µm. No current passes " +
                    "between them, so the answer is an open circuit's. Raise Cells across conductor."));
            }
        }
        if (UnjoinedPosts(problem, mesh) is { } unjoined) findings.Add(unjoined);
        return findings;
    }

    /// <summary>Posts drawn between metal on two levels that carry no current between them in the mesh: an air bridge that is not
    /// connected to what it lands on, or a via that joins nothing.</summary>
    private static EmFinding? UnjoinedPosts(PlanarProblem problem, PlanarMesh mesh)
    {
        var vertical = mesh.Bases.Where(b => b.Direction == PlanarBasisDirection.Z && !b.AttachesToGround)
                                 .Select(b => (Lower: mesh.Cells[b.CellA], Upper: mesh.Cells[b.CellB])).ToList();
        // a stacked region's interior is one sheet: joined without a basis
        var stacked = mesh.Cells.Where(c => c.Stack >= 0).Select(c => (Cell: c, Stack: mesh.Stacks[c.Stack])).ToList();
        int count = 0;
        (double X, double Y, int Lower, int Upper) first = default;
        foreach (var via in problem.ViaList)
        {
            if (via.ToGround) continue;
            var (lo, hi) = (via.LowerLayerIndex, via.UpperLayerIndex);
            foreach (var post in via.Polygons)
            {
                double x = post.Outer.Average(q => q.X), y = post.Outer.Average(q => q.Y);
                bool On(int level) => problem.Layers[level].Polygons.Any(m => m.Contains(x, y));
                if (!post.Contains(x, y) || !On(lo) || !On(hi)) continue;
                if (vertical.Any(b => b.Lower.LayerIndex == lo && b.Upper.LayerIndex == hi && post.Contains(b.Lower.CentroidX, b.Lower.CentroidY))) continue;
                if (stacked.Any(s => s.Stack.LowerLayerIndex <= lo && s.Stack.UpperLayerIndex >= hi && post.Contains(s.Cell.CentroidX, s.Cell.CentroidY))) continue;
                if (count++ == 0) first = (x, y, lo, hi);
            }
        }
        if (count == 0) return null;
        return EmFinding.Warn(
            $"The mesh does not join {count} post(s) to the metal at both ends, the first near ({first.X * 1e6:0.#}, {first.Y * 1e6:0.#}) µm, between " +
            $"'{problem.Layers[first.Lower].Name}' and '{problem.Layers[first.Upper].Name}'. No current passes there, so the answer is an open " +
            "circuit's. Raise Cells across conductor.");
    }

    /// <summary>One level's outlines, asked whether two neighbouring cells stand on the same metal.</summary>
    private sealed class Metal
    {
        private const double Scale = 1e10;
        private readonly List<(Paths64 Rings, Rect64 Box, int Points)> _polygons = [];

        public Metal(IReadOnlyList<PlanarPolygon> polygons)
        {
            foreach (var poly in polygons)
            {
                var rings = new Paths64();
                foreach (var ring in poly.HoleRings.Prepend(poly.Outer))
                {
                    var path = new Path64(ring.Select(p => new Point64(p.X * Scale, p.Y * Scale)));
                    if (Clipper.IsPositive(path) != (rings.Count == 0)) path.Reverse();
                    rings.Add(path);
                }
                _polygons.Add((rings, Clipper.GetBounds(rings), rings.Sum(r => r.Count)));
            }
        }

        private static Rect64 Box(double x0, double y0, double x1, double y1)
            => new((long)(x0 * Scale), (long)(y0 * Scale), (long)(x1 * Scale), (long)(y1 * Scale));

        private Paths64 In(Rect64 box, ref long work)
        {
            var found = new Paths64();
            foreach (var (rings, bounds, points) in _polygons)
            {
                if (!bounds.Intersects(box)) continue;
                work += points;
                found.AddRange(Clipper.RectClip(box, rings));
            }
            return found;
        }

        /// <summary>True when the metal <paramref name="p"/> stands for and the metal <paramref name="q"/> stands for do not
        /// meet within a cell's size of the pair. False when either is on no drawn metal (a feed the run grew).</summary>
        public bool Apart(PlanarCell p, PlanarCell q, ref long work)
        {
            var (a, b) = (Box(p.XMin, p.YMin, p.XMax, p.YMax), Box(q.XMin, q.YMin, q.XMax, q.YMax));
            var (inA, inB) = (In(a, ref work), In(b, ref work));
            double areaA = Clipper.Area(inA), areaB = Clipper.Area(inB);
            if (areaA <= 0 || areaB <= 0) return false;
            double wholeA = (double)a.Width * a.Height, wholeB = (double)b.Width * b.Height;
            if (areaA > 0.999 * wholeA && areaB > 0.999 * wholeB) return false;
            double m = Math.Max(Math.Max(p.XMax - p.XMin, p.YMax - p.YMin), Math.Max(q.XMax - q.XMin, q.YMax - q.YMin));
            Rect64 Round(double by) => Box(Math.Min(p.XMin, q.XMin) - by, Math.Min(p.YMin, q.YMin) - by, Math.Max(p.XMax, q.XMax) + by, Math.Max(p.YMax, q.YMax) + by);
            // RectClip can tie two pieces together along the rectangle's own edge with no width: clip wider, then cut that edge off.
            var pieces = Clipper.Intersect(In(Round(1.5 * m), ref work), [Round(m).AsPath()], FillRule.NonZero).Where(Clipper.IsPositive).ToList();
            if (pieces.Count < 2) return false;
            // The piece its centre is in, which is what made the cell metal; else the one that covers most of it.
            int Under(PlanarCell of, Rect64 cell)
            {
                var centre = new Point64(of.CentroidX * Scale, of.CentroidY * Scale);
                int at = pieces.FindIndex(r => Clipper.PointInPolygon(centre, r) != PointInPolygonResult.IsOutside);
                return at >= 0 ? at : Enumerable.Range(0, pieces.Count).MaxBy(i => Clipper.Area(Clipper.RectClip(cell, pieces[i])));
            }
            return Under(p, a) != Under(q, b);
        }
    }
}

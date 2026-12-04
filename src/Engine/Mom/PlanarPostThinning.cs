// BST-8 — fewer vertical unknowns along a solid post: a via-stacked line keeps a vertical basis where current crosses
// between its levels, not on every cell of its footprint.
//
// A line drawn on two metal levels with a post along it gets a vertical basis on every footprint cell. Along a uniform
// run almost none of them carry current: it crosses between the levels at the post's ends, at a joint to a single-level
// stretch, at a bend and at a port. There are still many of them, and each is a dense row and column whose fill is the
// costly ẑ kernel. BST-8 Part A measured the trade (RESOLVED.md §BST-8): keeping only the ends fails at 30 GHz (VSWR
// 1.018 on a 1 mm line), because the interior verticals carry the current a line needs at frequency. Keeping one
// every λ_g/14 or closer holds the answer to VSWR 1.0004 and cuts the fill time 2–6×.
//
// So this pass KEEPS, of every vertical basis on a solid metal-to-metal post (not a ground attachment, not a PCM-7 wall):
//   - every one within KeepDistanceM of a corner of a post outline (an outline vertex turning by CornerTurnDeg or more:
//     the post's ends and its bends; an arc's polygon vertices turn by less and are not corners),
//   - every one within KeepDistanceM of a port's location,
//   - every one within KeepDistanceM of a cell that carries metal on only ONE of the post's two levels (a joint),
//   - every one touching the interior of a PMS-3 stacked region (Part A: dropping those moved F2's DC by 1.5 %),
//   - and, along the run, the one whose cell contains each point of a lattice every λ_g / PostVerticalsPerWavelength,
//     taken along the post's longer chord through the cell (x or y), from the coordinate origin so the choice does not
//     depend on the artwork's extent.
// Every other one is dropped. No cell, no horizontal basis and no gridline moves; the bases keep their order.

namespace CircuitRF.Engine.Mom;

/// <summary>BST-8 — applies <see cref="PlanarMeshSettings.PostVerticalsPerWavelength"/> to a built mesh. See the file
/// header.</summary>
public static class PlanarPostThinning
{
    /// <summary>How close to a post corner, a port or a joint a vertical basis is always kept (BST-8 Part A: 10 and 20 µm
    /// measured the same S).</summary>
    public const double KeepDistanceM = 10e-6;

    /// <summary>An outline vertex turning by at least this much is a corner of the post (its end or a bend).</summary>
    public const double CornerTurnDeg = 30;

    /// <summary>Whether <paramref name="b"/> is a vertical basis on a solid metal-to-metal post: the ones this pass may
    /// drop.</summary>
    public static bool IsPostVertical(PlanarBasis b) => b.Direction == PlanarBasisDirection.Z && !b.AttachesToGround && !b.IsWall;

    /// <summary>
    /// The mesh with the post verticals this pass does not keep removed, and how many were kept and dropped.
    /// A lattice step that is not positive and finite, or a mesh with no post vertical, returns the mesh itself (by
    /// reference) with nothing dropped.
    /// </summary>
    public static (PlanarMesh Mesh, int Kept, int Dropped) Apply(PlanarMesh mesh, PlanarProblem problem,
                                                                 IReadOnlyList<PlanarPort>? ports, double latticeM)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(problem);
        int total = mesh.Bases.Count(IsPostVertical);
        if (total == 0 || !(latticeM > 0) || double.IsInfinity(latticeM)) return (mesh, total, 0);

        var posts = problem.ViaList.Where(v => !v.ToGround).ToList();
        var rings = posts.SelectMany(v => v.Polygons).SelectMany(q => new[] { q.Outer }.Concat(q.HoleRings)).ToList();

        // The points a vertical is kept near: post corners and port locations.
        var points = new List<EmPoint>();
        double cosTurn = Math.Cos(CornerTurnDeg * Math.PI / 180);
        foreach (var ring in rings)
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[(i + ring.Count - 1) % ring.Count]; var b = ring[i]; var c = ring[(i + 1) % ring.Count];
                double ux = b.X - a.X, uy = b.Y - a.Y, vx = c.X - b.X, vy = c.Y - b.Y;
                double nu = Math.Sqrt(ux * ux + uy * uy), nv = Math.Sqrt(vx * vx + vy * vy);
                if (nu == 0 || nv == 0) continue;
                if ((ux * vx + uy * vy) / (nu * nv) > cosTurn) continue;
                points.Add(b);
            }
        foreach (var p in ports ?? [])
        {
            points.Add(p.Location);
            if (p.NegativeLocation is { } n) points.Add(n);
        }

        // The cells a vertical is kept beside: a PMS-3 stacked interior, and metal on only one of a post's two levels.
        var cells = mesh.Cells;
        // the bucket is the mesh's median cell size (never below the keep distance), so a board's millimetre cells and a
        // chip's micrometre ones each land in a handful of buckets
        var sizes = cells.Select(c => Math.Max(c.XMax - c.XMin, c.YMax - c.YMin)).Order().ToList();
        double bucket = Math.Max(2 * KeepDistanceM, sizes[sizes.Count / 2]);
        var near = new RectIndex(KeepDistanceM, bucket);
        for (int i = 0; i < cells.Count; i++)
            if (cells[i].Stack >= 0 && cells[i].Stack < mesh.Stacks.Count
                && mesh.Stacks[cells[i].Stack].LowerLayerIndex != mesh.Stacks[cells[i].Stack].UpperLayerIndex)
                near.Add(cells[i], touchOnly: true);
        foreach (var (lo, hi) in posts.Where(v => v.LowerLayerIndex >= 0).Select(v => (v.LowerLayerIndex, v.UpperLayerIndex)).Distinct())
        {
            var onLo = new RectIndex(0, bucket); var onHi = new RectIndex(0, bucket);
            foreach (var c in cells)
                if (c.Film < 0 && c.LayerIndex == lo) onLo.Add(c, touchOnly: false);
                else if (c.Film < 0 && c.LayerIndex == hi) onHi.Add(c, touchOnly: false);
            foreach (var c in cells)
            {
                if (c.Film >= 0 || (c.LayerIndex != lo && c.LayerIndex != hi)) continue;
                var other = c.LayerIndex == lo ? onHi : onLo;
                double cx = 0.5 * (c.XMin + c.XMax), cy = 0.5 * (c.YMin + c.YMax);
                if (!other.ContainsPoint(cx, cy)) near.Add(c, touchOnly: false);
            }
        }

        var bases = new List<PlanarBasis>(mesh.Bases.Count);
        int kept = 0, dropped = 0;
        foreach (var b in mesh.Bases)
        {
            if (!IsPostVertical(b)) { bases.Add(b); continue; }
            var cell = cells[b.CellA];
            bool keep = points.Any(p => RectDistance(cell, p.X, p.Y) <= KeepDistanceM) || near.Near(cell);
            if (!keep)
            {
                double cx = 0.5 * (cell.XMin + cell.XMax), cy = 0.5 * (cell.YMin + cell.YMax);
                bool alongX = Chord(rings, cx, cy, alongX: true) >= Chord(rings, cx, cy, alongX: false);
                double lo = alongX ? cell.XMin : cell.YMin, hi = alongX ? cell.XMax : cell.YMax;
                keep = Math.Floor(hi / latticeM) > Math.Floor(lo / latticeM);
            }
            if (keep) { bases.Add(b); kept++; } else dropped++;
        }
        return dropped == 0 ? (mesh, kept, 0) : (mesh with { Bases = bases }, kept, dropped);
    }

    private static double RectDistance(PlanarCell c, double x, double y)
    {
        double dx = Math.Max(Math.Max(c.XMin - x, 0), x - c.XMax), dy = Math.Max(Math.Max(c.YMin - y, 0), y - c.YMax);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>The length of the post-outline chord through (x, y) along x or y, 0 when the point is outside every
    /// outline.</summary>
    private static double Chord(List<IReadOnlyList<EmPoint>> rings, double x, double y, bool alongX)
    {
        var cuts = new List<double>();
        foreach (var r in rings)
            for (int i = 0; i < r.Count; i++)
            {
                var a = r[i]; var b = r[(i + 1) % r.Count];
                double a0 = alongX ? a.Y : a.X, b0 = alongX ? b.Y : b.X, t0 = alongX ? y : x;
                if ((a0 <= t0) == (b0 <= t0)) continue;
                double t = (t0 - a0) / (b0 - a0);
                cuts.Add(alongX ? a.X + t * (b.X - a.X) : a.Y + t * (b.Y - a.Y));
            }
        cuts.Sort();
        double at = alongX ? x : y;
        for (int i = 0; i + 1 < cuts.Count; i += 2)
            if (cuts[i] <= at && at <= cuts[i + 1]) return cuts[i + 1] - cuts[i];
        return 0;
    }

    /// <summary>Axis-aligned rectangles bucketed on a coarse grid, asked "is this cell within <c>reach</c> of one" (or,
    /// for a touch-only rectangle, does it touch one) and "does one contain this point".</summary>
    private sealed class RectIndex(double reach, double bucket)
    {
        private const double Tol = 1e-12;
        private readonly Dictionary<(long, long), List<(PlanarCell C, bool Touch)>> _b = [];

        public void Add(PlanarCell c, bool touchOnly)
        {
            double r = touchOnly ? Tol : reach;
            for (long i = Key(c.XMin - r); i <= Key(c.XMax + r); i++)
                for (long j = Key(c.YMin - r); j <= Key(c.YMax + r); j++)
                {
                    if (!_b.TryGetValue((i, j), out var list)) _b[(i, j)] = list = [];
                    list.Add((c, touchOnly));
                }
        }

        public bool Near(PlanarCell q)
        {
            for (long i = Key(q.XMin); i <= Key(q.XMax); i++)
                for (long j = Key(q.YMin); j <= Key(q.YMax); j++)
                    if (_b.TryGetValue((i, j), out var list))
                        foreach (var (c, touch) in list)
                        {
                            double gx = Math.Max(Math.Max(c.XMin - q.XMax, 0), q.XMin - c.XMax);
                            double gy = Math.Max(Math.Max(c.YMin - q.YMax, 0), q.YMin - c.YMax);
                            if (touch ? gx <= Tol && gy <= Tol : Math.Sqrt(gx * gx + gy * gy) <= reach) return true;
                        }
            return false;
        }

        public bool ContainsPoint(double x, double y)
            => _b.TryGetValue((Key(x), Key(y)), out var list)
               && list.Any(t => t.C.XMin <= x && x <= t.C.XMax && t.C.YMin <= y && y <= t.C.YMax);

        private long Key(double v) => (long)Math.Floor(v / bucket);
    }
}

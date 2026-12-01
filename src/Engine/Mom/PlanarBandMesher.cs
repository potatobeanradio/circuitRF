// PCM-5 — the conforming rim band, built on one level of the mesh every run goes through
// (brief-pcm-5-rim-band-mesher.md; the band as measured standalone is RESOLVED.md §PCM-2).
//
// The level's grid is built first (tensor or, before it is coarsened, the local grid's elementary grid). Then:
//
// 1. An edge is OBLIQUE when it is not axis-parallel to within 1e-9 of its own length. An edge with metal on both sides
//    (two polygons of a level overlapping) is no boundary at all and is left out of everything below.
// 2. A CONCENTRIC CIRCULAR ARC PAIR — two runs of a ring, one on each side of the metal, each a circular arc about one
//    centre and spanning one angular range — is re-flattened at ONE angular step (the along pitch a straight line of the
//    arc's length gets, no chord sagging by more than half the first row or 5 % of the width, never finer than drawn)
//    and meshed as CURVED ROWS: trapezoids whose cuts meet at the centre, with a column of triangles at each end so the rows
//    conform with whatever lies beyond (R-pcm4-2b). Every other edge keeps its drawn vertices.
// 3. Each oblique edge is given what a Manhattan edge in its place would get, read off the shipped mesher itself: an
//    axis-aligned strip as long as the edge and as wide as the metal across it is meshed by SurfaceMesher, and its
//    gridlines give the rows (c₀, the graded fan, its depth D) and the pitch along the edge. The edge-attractor rule
//    decides whether the edge earns the fan (length ≥ 0.2 × the polygon's extent across it, or both corners convex);
//    an edge that does not gets the strip meshed with no fan.
// 4. Every grid position within D + ¼ bulk pitch of an oblique edge leaves the grid. A position the band may not take —
//    a port's feed window, a via footprint and the cell around it, a stacked region, a film — VETOES it: the edge (or
//    the stack, or the curved-row columns) that wanted it is CUT BACK and stays on the grid, and the cut-backs are
//    counted.
// 5. Along each straight oblique edge long enough to hold them, rows of rectangles rotated to the edge (a STACK), wall to
//    wall when the edge across the metal is anti-parallel. Every grid position a stack overlaps leaves the grid too.
// 6. The rest of each connected removed region is triangulated on its own (BandTriangulation): grid faces, outline
//    pieces and stack and curved-row faces are constraints, refined to a 20.7° smallest angle and a size growing from c₀
//    at oblique edges to the grid's own pitch. A region whose triangulation fails is cut back whole and said so.
//
// Everything inside is in MICROMETRES about the artwork's low corner, so PCM-2's absolute tolerances hold to the digit;
// every point handed back is converted once, and a point that is a ring vertex, a grid node or a curved-row point is
// handed back as the exact metres value it came from.

namespace CircuitRF.Engine.Mom;

/// <summary>PCM-5 — what the band needs to know about one level.</summary>
internal sealed record PlanarBandLevelInputs(
    int LayerIndex,
    IReadOnlyList<PlanarPolygon> Polygons,
    double[] GridX,
    double[] GridY,
    int[] CellAt,
    bool[] Veto,
    double OriginX,
    double OriginY,
    Func<double, double, bool, (double[] Ys, double[] Xs)> Strip,
    RunControl? Control);

/// <summary>PCM-5 — one band basis before cell indices are final: a band element (index into
/// <see cref="PlanarBandLevel.Elements"/>) or a grid POSITION on side A, a band element on side B, and the shared edge.</summary>
internal readonly record struct PlanarBandBasisSpec(int ElementA, int GridPositionA, int ElementB, EmPoint Start, EmPoint End);

/// <summary>PCM-5 — the band of one level.</summary>
internal sealed class PlanarBandLevel
{
    public required bool[] Removed { get; init; }
    public required List<PlanarCell> Elements { get; init; }
    public required List<PlanarBandBasisSpec> Bases { get; init; }
    public int ObliqueEdges { get; init; }
    public int RotatedRectangles { get; init; }
    public int Trapezoids { get; init; }
    public int Triangles { get; init; }
    public int Stacks { get; init; }
    public int WallToWall { get; init; }
    public int ArcPairs { get; init; }
    public int CutBacks { get; init; }
    public int FailedRegions { get; init; }
    public List<string> Failures { get; init; } = [];
    public bool Any => Elements.Count > 0;
}

internal sealed class PlanarBandMesher
{
    /// <summary>The size field's growth away from an oblique edge, per unit distance (PCM-2).</summary>
    public const double Growth = 0.6;

    /// <summary>The smallest angle refinement aims for (PCM-2).</summary>
    public const double MinAngleDeg = 20.7;

    /// <summary>An edge earns rows when it is at least this fraction of its polygon's extent across it (the edge-attractor
    /// rule, <c>CLAUDE.md</c> §3.2).</summary>
    public const double AttractorFractionOfExtent = 0.2;

    private const double MaxInsertionsPerRegion = 400_000;

    private sealed record Stack(BandPt[][] Rects, int Along, int Rows, int Segment, int Opposite, BandPt[] Hull, int Run);

    private sealed class Block
    {
        public required BandPt C;              // µm
        public required EmPoint CM;            // metres
        public required int N;                 // angular steps
        public required double Theta0, Dtheta; // radians, CCW
        public required double[] Radii;        // µm, ri … ro
        public required Func<int, int, BandPt> P; // (cut k = 0..N, row line j)
        public required int OuterRing, OuterStart, InnerRing, InnerStart;   // run start vertex indices in the re-flattened rings
        public required bool FaceOutline0, FaceOutlineN;
        public int Lo, Hi;                     // columns kept, inclusive (triangle columns at both ends)
        public int[,] LowCell = new int[0, 0], HighCell = new int[0, 0];
        public int[,] Tri1 = new int[0, 0], Tri2 = new int[0, 0];
        public int Component = -1;
    }

    private readonly PlanarBandLevelInputs _in;
    private readonly double[] _gx, _gy;               // µm
    private readonly int _nx, _ny;
    private readonly List<BandPt[]> _rings = [];
    private readonly List<(BandPt Min, BandPt Max)> _ringBox = [];
    private readonly List<(BandPt A, BandPt B, int Ring, int Index)> _edges = [];
    private bool[] _interior = [];
    private readonly Dictionary<BandPt, EmPoint> _exact = [];
    private readonly List<Block> _blocks = [];
    private readonly List<string> _failures = [];

    private PlanarBandMesher(PlanarBandLevelInputs inputs)
    {
        _in = inputs;
        _gx = inputs.GridX.Select(U.X(inputs.OriginX)).ToArray();
        _gy = inputs.GridY.Select(U.X(inputs.OriginY)).ToArray();
        _nx = _gx.Length - 1;
        _ny = _gy.Length - 1;
    }

    private static class U
    {
        public static Func<double, double> X(double origin) => v => (v - origin) * 1e6;
    }

    private BandPt ToU(EmPoint p) => new((p.X - _in.OriginX) * 1e6, (p.Y - _in.OriginY) * 1e6);

    /// <summary>A band point in metres: the exact value it came from when it is a ring vertex or a curved-row point, the
    /// gridline itself on a gridline, and otherwise the plain conversion.</summary>
    private EmPoint ToM(BandPt q)
    {
        if (_exact.TryGetValue(q, out var e)) return e;
        int kx = Array.BinarySearch(_gx, q.X), ky = Array.BinarySearch(_gy, q.Y);
        double x = kx >= 0 ? _in.GridX[kx] : _in.OriginX + q.X * 1e-6;
        double y = ky >= 0 ? _in.GridY[ky] : _in.OriginY + q.Y * 1e-6;
        return new EmPoint(x, y);
    }

    /// <summary>Builds the band of one level, or an empty band when the level has no oblique edge.</summary>
    public static PlanarBandLevel Build(PlanarBandLevelInputs inputs) => new PlanarBandMesher(inputs).Run();

    /// <summary>True when any edge of any polygon on the level is oblique.</summary>
    public static bool HasOblique(IReadOnlyList<PlanarPolygon> polygons)
    {
        foreach (var poly in polygons)
            foreach (var ring in new[] { poly.Outer }.Concat(poly.HoleRings))
                for (int i = 0; i < ring.Count; i++)
                {
                    var a = ring[i]; var b = ring[(i + 1) % ring.Count];
                    double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y);
                    if (Math.Min(dx, dy) > 1e-9 * Math.Sqrt(dx * dx + dy * dy)) return true;
                }
        return false;
    }

    private PlanarBandLevel Empty(int cutBacks = 0) => new()
    {
        Removed = new bool[_nx * _ny], Elements = [], Bases = [], CutBacks = cutBacks, Failures = _failures,
    };

    private PlanarBandLevel Run()
    {
        var ctl = _in.Control;
        // ── the rings, metal on the left, exact vertices remembered ──────────────────────────────────────
        foreach (var poly in _in.Polygons)
        {
            AddRing(poly.Outer, outer: true);
            foreach (var h in poly.HoleRings) AddRing(h, outer: false);
        }
        FindArcPairs();
        foreach (var r in _rings) _ringBox.Add((new BandPt(r.Min(p => p.X), r.Min(p => p.Y)), new BandPt(r.Max(p => p.X), r.Max(p => p.Y))));
        for (int r = 0; r < _rings.Count; r++)
            for (int i = 0; i < _rings[r].Length; i++)
                _edges.Add((_rings[r][i], _rings[r][(i + 1) % _rings[r].Length], r, i));
        _interior = new bool[_edges.Count];
        for (int e = 0; e < _edges.Count; e++)
        {
            var (a, b, _, _) = _edges[e];
            BandPt m = 0.5 * (a + b), n = (b - a).Unit.Left;
            _interior[e] = InMetal(m - 1e-4 * n) && InMetal(m + 1e-4 * n);
        }

        var oblique = new List<int>();
        for (int e = 0; e < _edges.Count; e++)
            if (!_interior[e] && IsOblique(_edges[e].A, _edges[e].B)) oblique.Add(e);
        if (oblique.Count == 0) return Empty();

        var removed = new bool[_nx * _ny];
        int cutBacks = 0;

        // ── curved rows: which columns of each arc pair the band may take ─────────────────────────────────
        var blockEdge = new HashSet<int>();         // membership only
        var coveredByBlock = new Dictionary<int, int>();   // edge → block (membership lookups only)
        foreach (var blk in _blocks)
        {
            ctl?.ThrowIfCancellationRequested();
            var (ysS, _) = _in.Strip(0.5 * (blk.Radii[0] + blk.Radii[^1]) * blk.N * blk.Dtheta,
                                     blk.Radii[^1] - blk.Radii[0], true);
            double bulk = MaxStep(ysS);
            double margin = 0.25 * bulk;
            var clean = new bool[blk.N];
            var colCells = new List<int>[blk.N];
            for (int k = 0; k < blk.N; k++)
            {
                colCells[k] = PositionsNear(ColumnQuad(blk, k), margin);
                clean[k] = colCells[k].All(p => !_in.Veto[p]);
            }
            int bestLo = -1, bestHi = -2;
            for (int k = 0; k < blk.N;)
            {
                if (!clean[k]) { k++; continue; }
                int e = k;
                while (e + 1 < blk.N && clean[e + 1]) e++;
                if (e - k > bestHi - bestLo) { bestLo = k; bestHi = e; }
                k = e + 1;
            }
            if (bestHi - bestLo < 1) { cutBacks++; blk.Lo = 1; blk.Hi = 0; continue; }
            if (bestLo > 0 || bestHi < blk.N - 1) cutBacks++;
            blk.Lo = bestLo; blk.Hi = bestHi;
            for (int k = blk.Lo; k <= blk.Hi; k++) foreach (int p in colCells[k]) removed[p] = true;
        }
        _blocks.RemoveAll(b => b.Hi < b.Lo);
        for (int bi = 0; bi < _blocks.Count; bi++)
        {
            var blk = _blocks[bi];
            // every edge of the two runs is the block's: covered inside its columns, and left to the triangles or the
            // staircase outside them
            var outer = _rings[blk.OuterRing]; var inner = _rings[blk.InnerRing];
            for (int k = 0; k < blk.N; k++)
            {
                int eo = EdgeIndex(blk.OuterRing, (blk.OuterStart + k) % outer.Length);
                int ei = EdgeIndex(blk.InnerRing, (blk.InnerStart + (blk.N - 1 - k)) % inner.Length);
                blockEdge.Add(eo); blockEdge.Add(ei);
                if (k >= blk.Lo && k <= blk.Hi) { coveredByBlock[eo] = bi; coveredByBlock[ei] = bi; }
            }
            if (blk.Lo == 0 && blk.FaceOutline0)
                coveredByBlock[EdgeIndex(blk.InnerRing, (blk.InnerStart + blk.N) % inner.Length)] = bi;
            if (blk.Hi == blk.N - 1 && blk.FaceOutlineN)
                coveredByBlock[EdgeIndex(blk.OuterRing, (blk.OuterStart + blk.N) % outer.Length)] = bi;
        }

        // ── per oblique edge: local width, the strip's rows, removal ─────────────────────────────────────
        var info = new Dictionary<int, (double W, int Opp, double[] Ys, double D, double Bulk, double Pitch, double C0)>();
        var banded = new List<int>();
        foreach (int e in oblique)
        {
            ctl?.ThrowIfCancellationRequested();
            if (coveredByBlock.ContainsKey(e)) continue;
            var (a, b, _, _) = _edges[e];
            double len = (b - a).Len;
            BandPt n = (b - a).Unit.Left;
            var (w, opp) = RayWidth(0.5 * (a + b), n, e);
            if (double.IsInfinity(w)) continue;
            bool earns = len >= AttractorFractionOfExtent * ExtentAcross(e) || (Convex(e, true) && Convex(e, false));
            var (ys, xs) = _in.Strip(len, w, earns);
            if (ys.Length < 2 || xs.Length < 2) continue;
            var spacing = new List<double>();
            for (int k = 1; k < ys.Length; k++) spacing.Add(ys[k] - ys[k - 1]);
            double bulk = spacing.Max();
            int k0 = 0;
            while (k0 < spacing.Count && spacing[k0] < 0.99 * bulk && ys[k0 + 1] <= 0.5 * w + 1e-9) k0++;
            if (k0 == 0) k0 = 1;
            double d = ys[k0];
            double pitch = MaxStep(xs);
            double rr = d + 0.25 * bulk;
            var near = PositionsNear(a, b, rr);
            if (near.Any(p => _in.Veto[p])) { cutBacks++; continue; }
            foreach (int p in near) removed[p] = true;
            info[e] = (w, opp, ys, d, bulk, pitch, ys[1] - ys[0]);
            banded.Add(e);
        }
        if (banded.Count == 0 && _blocks.Count == 0) return Empty(cutBacks);
        double c0Min = info.Count > 0 ? info.Values.Min(v => v.C0) : double.PositiveInfinity;
        foreach (var blk in _blocks) c0Min = Math.Min(c0Min, blk.Radii[1] - blk.Radii[0]);

        // ── stacks ──────────────────────────────────────────────────────────────────────────────────────
        var stacks = new List<Stack>();
        var used = new HashSet<int>();
        int wallToWall = 0;
        foreach (int e in banded)
        {
            if (used.Contains(e) || blockEdge.Contains(e)) continue;
            var (a, b, _, _) = _edges[e];
            var inf = info[e];
            double len = (b - a).Len;
            bool wall = false;
            double u0 = 0, u1 = len;
            double[] rows;
            BandPt s = (b - a).Unit;
            if (inf.Opp >= 0 && info.ContainsKey(inf.Opp) && !blockEdge.Contains(inf.Opp) && AntiParallel(e, inf.Opp))
            {
                var (oa, ob, _, _) = _edges[inf.Opp];
                double pa = (oa - a).Dot(s), pb = (ob - a).Dot(s);
                u0 = Math.Max(0, Math.Min(pa, pb)); u1 = Math.Min(len, Math.Max(pa, pb));
                rows = inf.Ys;
                wall = true;
            }
            else if (inf.W >= 2 * inf.D + 0.5 * inf.Bulk)
                rows = inf.Ys.Take(Array.IndexOf(inf.Ys, inf.D) + 1).ToArray();
            else continue;

            double depth = rows[^1];
            double t0 = TrimAt(e, atStart: true, depth), t1 = TrimAt(e, atStart: false, depth);
            if (wall)
            {
                t0 = Math.Max(t0, TrimAt(inf.Opp, atStart: false, depth));
                t1 = Math.Max(t1, TrimAt(inf.Opp, atStart: true, depth));
            }
            double us = Math.Max(u0, t0), ue = Math.Min(u1, len - t1);
            if (ue - us < Math.Max(depth, 0.5 * inf.Pitch)) continue;
            int along = Math.Max(1, (int)Math.Round((ue - us) / inf.Pitch));
            var pts = new BandPt[along + 1, rows.Length];
            for (int i = 0; i <= along; i++)
            {
                double u = us + (ue - us) * i / along;
                for (int j = 0; j < rows.Length; j++) pts[i, j] = OnEdge(e, u / len, rows[j]);
            }
            var rects = new List<BandPt[]>();
            for (int i = 0; i < along; i++)
                for (int j = 0; j + 1 < rows.Length; j++)
                    rects.Add([pts[i, j], pts[i + 1, j], pts[i + 1, j + 1], pts[i, j + 1]]);
            var hull = new[] { pts[0, 0], pts[along, 0], pts[along, rows.Length - 1], pts[0, rows.Length - 1] };
            if (StackCollides(hull, e, wall ? inf.Opp : -1, stacks)) continue;
            // every grid position the stack overlaps (with a quarter-pitch margin) leaves the grid too: a wall-to-wall
            // stack spans more than either edge's own fan depth
            var under = PositionsUnder(hull, 0.25 * inf.Bulk);
            if (under.Any(p => _in.Veto[p])) { cutBacks++; continue; }
            foreach (int p in under) removed[p] = true;
            stacks.Add(new Stack([.. rects], along, rows.Length - 1, e, wall ? inf.Opp : -1, hull, stacks.Count));
            used.Add(e);
            if (wall) { used.Add(inf.Opp); wallToWall++; }
        }

        // ── connected regions of the removed positions, each triangulated on its own ──────────────────────
        var comp = new int[_nx * _ny];
        Array.Fill(comp, -1);
        int nComp = 0;
        var queue = new Queue<int>();
        for (int p = 0; p < comp.Length; p++)
        {
            if (!removed[p] || comp[p] >= 0) continue;
            comp[p] = nComp;
            queue.Enqueue(p);
            while (queue.Count > 0)
            {
                int q = queue.Dequeue();
                int ix = q % _nx, iy = q / _nx;
                foreach (int r in new[] { ix > 0 ? q - 1 : -1, ix + 1 < _nx ? q + 1 : -1, iy > 0 ? q - _nx : -1, iy + 1 < _ny ? q + _nx : -1 })
                    if (r >= 0 && removed[r] && comp[r] < 0) { comp[r] = nComp; queue.Enqueue(r); }
            }
            nComp++;
        }
        int CompAt(BandPt p) { int ix = Cell(_gx, p.X), iy = Cell(_gy, p.Y); return ix >= 0 && iy >= 0 ? comp[iy * _nx + ix] : -1; }
        var stackComp = stacks.Select(st => CompAt(0.25 * (st.Hull[0] + st.Hull[1] + st.Hull[2] + st.Hull[3]))).ToArray();
        foreach (var blk in _blocks)
        {
            var q = ColumnQuad(blk, blk.Lo);
            blk.Component = CompAt(0.25 * (q[0] + q[1] + q[2] + q[3]));
        }

        // ── the constraints, by region ──────────────────────────────────────────────────────────────────
        var segs = new List<(BandPt A, BandPt B, bool Protected)>[nComp];
        for (int c = 0; c < nComp; c++) segs[c] = [];
        // (a) grid faces between a removed position and a kept cell
        for (int iy = 0; iy < _ny; iy++)
            for (int ix = 0; ix < _nx; ix++)
            {
                int p = iy * _nx + ix;
                if (removed[p] || _in.CellAt[p] < 0) continue;
                if (ix > 0 && removed[p - 1]) segs[comp[p - 1]].Add((new BandPt(_gx[ix], _gy[iy]), new BandPt(_gx[ix], _gy[iy + 1]), false));
                if (ix + 1 < _nx && removed[p + 1]) segs[comp[p + 1]].Add((new BandPt(_gx[ix + 1], _gy[iy]), new BandPt(_gx[ix + 1], _gy[iy + 1]), false));
                if (iy > 0 && removed[p - _nx]) segs[comp[p - _nx]].Add((new BandPt(_gx[ix], _gy[iy]), new BandPt(_gx[ix + 1], _gy[iy]), false));
                if (iy + 1 < _ny && removed[p + _nx]) segs[comp[p + _nx]].Add((new BandPt(_gx[ix], _gy[iy + 1]), new BandPt(_gx[ix + 1], _gy[iy + 1]), false));
            }
        // (b) outline pieces inside the removed union, less what a stack or a curved row covers
        for (int e = 0; e < _edges.Count; e++)
        {
            if (_interior[e] || coveredByBlock.ContainsKey(e)) continue;
            var covered = new List<(double, double)>();
            foreach (var st in stacks)
            {
                if (st.Segment == e) covered.Add(Span(e, st.Hull[0], st.Hull[1]));
                if (st.Opposite == e) covered.Add(Span(e, st.Hull[2], st.Hull[3]));
            }
            foreach (var (pa, pb, c) in OutlinePieces(e, removed, comp, covered)) segs[c].Add((pa, pb, false));
        }
        // (c) stack faces that border the triangulated region
        for (int si = 0; si < stacks.Count; si++)
        {
            var st = stacks[si];
            int c = stackComp[si];
            if (c < 0) continue;
            int nA = st.Along, nR = st.Rows;
            for (int j = 0; j < nR; j++) { segs[c].Add((SP(st, 0, j), SP(st, 0, j + 1), false)); segs[c].Add((SP(st, nA, j), SP(st, nA, j + 1), false)); }
            if (st.Opposite < 0)
                for (int i = 0; i < nA; i++) segs[c].Add((SP(st, i, nR), SP(st, i + 1, nR), false));
        }
        // (d) curved-row end faces that border the triangulated region: protected, because a triangle has no strip
        foreach (var blk in _blocks)
        {
            if (blk.Component < 0) continue;
            int rows = blk.Radii.Length - 1;
            if (!(blk.Lo == 0 && blk.FaceOutline0))
                for (int j = 0; j < rows; j++) segs[blk.Component].Add((blk.P(blk.Lo, j), blk.P(blk.Lo, j + 1), true));
            if (!(blk.Hi == blk.N - 1 && blk.FaceOutlineN))
                for (int j = 0; j < rows; j++) segs[blk.Component].Add((blk.P(blk.Hi + 1, j), blk.P(blk.Hi + 1, j + 1), true));
        }

        // ── triangulate each region ─────────────────────────────────────────────────────────────────────
        var stackHulls = stacks.Select(st => st.Hull).ToList();
        var regionTris = new List<(BandPt A, BandPt B, BandPt C)>[nComp];
        var failed = new bool[nComp];
        int failedRegions = 0;
        for (int c = 0; c < nComp; c++)
        {
            ctl?.TickStage();
            regionTris[c] = [];
            if (segs[c].Count == 0) continue;
            int cc = c;
            bool InDomain(BandPt p) => CompAt(p) == cc && InMetal(p) && !stackHulls.Any(h => InConvex(h, p)) && !InAnyBlock(p);
            try
            {
                var list = SplitAtVertices(segs[c]);
                double minX = list.Min(p => Math.Min(p.A.X, p.B.X)), maxX = list.Max(p => Math.Max(p.A.X, p.B.X));
                double minY = list.Min(p => Math.Min(p.A.Y, p.B.Y)), maxY = list.Max(p => Math.Max(p.A.Y, p.B.Y));
                double snap = Math.Max(1e-6, 1e-9 * Math.Max(maxX - minX, maxY - minY));   // 1 pm, or 1e-9 of the extent
                var cdt = new BandTriangulation(minX, minY, maxX, maxY, snap, ctl);
                // protected faces first, so they are edges before anything else arrives
                foreach (var (pa, pb, pr) in list)
                    if (pr) { int ia = cdt.Insert(pa, input: true), ib = cdt.Insert(pb, input: true); cdt.InsertSegment(ia, ib, isProtected: true); }
                var idx = new List<(int, int)>();
                foreach (var (pa, pb, pr) in list)
                    if (!pr) idx.Add((cdt.Insert(pa, input: true), cdt.Insert(pb, input: true)));
                foreach (var (ia, ib) in idx) cdt.InsertSegment(ia, ib);
                double MaxR(BandPt p)
                {
                    double h = Math.Min(GridSize(p), c0Min + Growth * ObliqueDistance(p));
                    return h / Math.Sqrt(3);
                }
                cdt.Refine(InDomain, MaxR, MinAngleDeg, 0.25 * c0Min, (int)MaxInsertionsPerRegion);
                foreach (var (a, b, d) in cdt.LiveTriangles())
                {
                    if (BandTriangulation.IsSuper(a) || BandTriangulation.IsSuper(b) || BandTriangulation.IsSuper(d)) continue;
                    if (InDomain((1.0 / 3) * (cdt.V[a] + cdt.V[b] + cdt.V[d]))) regionTris[c].Add((cdt.V[a], cdt.V[b], cdt.V[d]));
                }
            }
            catch (InvalidOperationException ex)
            {
                failed[c] = true;
                failedRegions++;
                _failures.Add(ex.Message);
                regionTris[c] = [];
            }
        }
        if (failedRegions > 0)
        {
            // a region that failed goes back to the grid whole, with whatever stacks and curved rows were in it
            for (int p = 0; p < removed.Length; p++) if (removed[p] && failed[comp[p]]) removed[p] = false;
            var keep = new List<Stack>();
            var keepComp = new List<int>();
            for (int si = 0; si < stacks.Count; si++)
                if (stackComp[si] < 0 || !failed[stackComp[si]]) { keep.Add(stacks[si]); keepComp.Add(stackComp[si]); }
            stacks = keep; stackComp = [.. keepComp];
            _blocks.RemoveAll(b => b.Component >= 0 && failed[b.Component]);
        }

        // ── to production elements and bases ────────────────────────────────────────────────────────────
        int layer = _in.LayerIndex;
        var elements = new List<PlanarCell>();
        var bases = new List<PlanarBandBasisSpec>();
        int nRects = 0, traps = 0, tris = 0;

        var stackIds = new List<int[]>();
        for (int run = 0; run < stacks.Count; run++)
        {
            var st = stacks[run];
            var ids = new int[st.Rects.Length];
            for (int k = 0; k < st.Rects.Length; k++)
            {
                var ring = st.Rects[k].Select(ToM).ToArray();
                ids[k] = elements.Count;
                elements.Add(Element(layer, new PlanarElementShape(PlanarElementKind.RotatedRectangle, ring)
                    { Run = run, Along = k / st.Rows, Row = k % st.Rows }));
                nRects++;
            }
            stackIds.Add(ids);
        }
        for (int si = 0; si < stacks.Count; si++)
        {
            var st = stacks[si];
            int nR = st.Rows;
            for (int i = 0; i < st.Along; i++)
                for (int j = 0; j < nR; j++)
                {
                    int id = stackIds[si][i * nR + j];
                    var r = elements[id].Shape!.Ring;
                    if (i + 1 < st.Along) bases.Add(new(id, -1, stackIds[si][(i + 1) * nR + j], r[1], r[2]));
                    if (j + 1 < nR) bases.Add(new(id, -1, stackIds[si][i * nR + j + 1], r[3], r[2]));
                }
        }

        foreach (var blk in _blocks)
        {
            int rows = blk.Radii.Length - 1;
            blk.LowCell = new int[blk.N, rows]; blk.HighCell = new int[blk.N, rows];
            blk.Tri1 = new int[blk.N, rows]; blk.Tri2 = new int[blk.N, rows];
            for (int k = blk.Lo; k <= blk.Hi; k++)
                for (int j = 0; j < rows; j++)
                {
                    BandPt a0 = blk.P(k, j), a1 = blk.P(k, j + 1), b1 = blk.P(k + 1, j + 1), b0 = blk.P(k + 1, j);
                    if (k == blk.Lo || k == blk.Hi)
                    {
                        blk.Tri1[k, j] = blk.LowCell[k, j] = elements.Count;
                        elements.Add(Element(layer, new PlanarElementShape(PlanarElementKind.Triangle, Ccw([ToM(a0), ToM(a1), ToM(b1)]))));
                        blk.Tri2[k, j] = blk.HighCell[k, j] = elements.Count;
                        elements.Add(Element(layer, new PlanarElementShape(PlanarElementKind.Triangle, Ccw([ToM(a0), ToM(b1), ToM(b0)]))));
                        tris += 2;
                    }
                    else
                    {
                        blk.Tri1[k, j] = blk.Tri2[k, j] = blk.LowCell[k, j] = blk.HighCell[k, j] = elements.Count;
                        elements.Add(Element(layer, new PlanarElementShape(PlanarElementKind.CurvedRowTrapezoid,
                            Ccw([ToM(a0), ToM(a1), ToM(b1), ToM(b0)]), blk.CM)));
                        traps++;
                    }
                }
            for (int k = blk.Lo; k <= blk.Hi; k++)
                for (int j = 0; j < rows; j++)
                {
                    bool triCol = k == blk.Lo || k == blk.Hi;
                    if (k < blk.Hi) bases.Add(new(blk.HighCell[k, j], -1, blk.LowCell[k + 1, j], ToM(blk.P(k + 1, j)), ToM(blk.P(k + 1, j + 1))));
                    if (triCol)
                    {
                        bases.Add(new(blk.Tri1[k, j], -1, blk.Tri2[k, j], ToM(blk.P(k, j)), ToM(blk.P(k + 1, j + 1))));
                        if (j + 1 < rows)
                            bases.Add(new(blk.Tri1[k, j], -1, blk.Tri2[k, j + 1], ToM(blk.P(k, j + 1)), ToM(blk.P(k + 1, j + 1))));
                    }
                }
        }

        for (int c = 0; c < nComp; c++)
        {
            if (failed[c] || regionTris[c].Count == 0) continue;
            // the region's triangles, then every triangle edge in a fixed order
            var verts = new Dictionary<BandPt, int>();
            var vlist = new List<BandPt>();
            int V(BandPt p) { if (!verts.TryGetValue(p, out int i)) { i = vlist.Count; verts[p] = i; vlist.Add(p); } return i; }
            var triIdx = new List<(int A, int B, int C)>();
            var triCell = new List<int>();
            foreach (var (a, b, d) in regionTris[c])
            {
                triIdx.Add((V(a), V(b), V(d)));
                triCell.Add(elements.Count);
                elements.Add(Element(layer, new PlanarElementShape(PlanarElementKind.Triangle, Ccw([ToM(a), ToM(b), ToM(d)]))));
                tris++;
            }
            var byEdge = new SortedDictionary<long, List<int>>();
            for (int t = 0; t < triIdx.Count; t++)
            {
                var (a, b, d) = triIdx[t];
                foreach (var (u, w) in new[] { (a, b), (b, d), (d, a) })
                {
                    long k = BandTriangulation.EdgeKey(u, w);
                    if (!byEdge.TryGetValue(k, out var l)) byEdge[k] = l = [];
                    l.Add(t);
                }
            }
            foreach (var (k, l) in byEdge)
            {
                int u = (int)(k >> 32), w = (int)(k & 0xFFFFFFFF);
                var e0 = ToM(vlist[u]); var e1 = ToM(vlist[w]);
                if (l.Count == 2) { bases.Add(new(triCell[l[0]], -1, triCell[l[1]], e0, e1)); continue; }
                var (ta, tb, td) = triIdx[l[0]];
                int third = ta != u && ta != w ? ta : tb != u && tb != w ? tb : td;
                BandPt pu = vlist[u], pw = vlist[w], mid = 0.5 * (pu + pw);
                BandPt nrm = (pw - pu).Left.Unit;
                if (nrm.Dot(vlist[third] - mid) > 0) nrm = -1 * nrm;
                BandPt q = mid + 1e-5 * nrm;
                int ix = Cell(_gx, q.X), iy = Cell(_gy, q.Y);
                if (ix >= 0 && iy >= 0 && !removed[iy * _nx + ix] && _in.CellAt[iy * _nx + ix] >= 0)
                {
                    bases.Add(new(-1, iy * _nx + ix, triCell[l[0]], e0, e1));
                    continue;
                }
                int other = ElementAt(q, stacks, stackIds);
                if (other >= 0) bases.Add(new(other, -1, triCell[l[0]], e0, e1));
            }
        }

        return new PlanarBandLevel
        {
            Removed = removed, Elements = elements, Bases = bases,
            ObliqueEdges = oblique.Count, RotatedRectangles = nRects, Trapezoids = traps, Triangles = tris,
            Stacks = stacks.Count, WallToWall = wallToWall, ArcPairs = _blocks.Count, CutBacks = cutBacks,
            FailedRegions = failedRegions, Failures = _failures,
        };
    }

    // ── rings and arcs ───────────────────────────────────────────────────────────────────────────────────
    private void AddRing(IReadOnlyList<EmPoint> ring, bool outer)
    {
        var pts = new List<BandPt>(ring.Count);
        foreach (var v in ring)
        {
            var q = ToU(v);
            if (pts.Count > 0 && pts[^1] == q) continue;
            _exact[q] = v;
            pts.Add(q);
        }
        if (pts.Count > 1 && pts[0] == pts[^1]) pts.RemoveAt(pts.Count - 1);
        if (pts.Count < 3) return;
        double s = 0;
        for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++) s += pts[j].Cross(pts[i]);
        // metal on the left: an outer ring counter-clockwise, a hole clockwise
        if ((s < 0) == outer) pts.Reverse();
        _rings.Add([.. pts]);
    }

    private int EdgeIndex(int ring, int index)
    {
        int e = 0;
        for (int r = 0; r < ring; r++) e += _rings[r].Length;
        return e + index;
    }

    private sealed record ArcRun(int Ring, int Start, int Edges, BandPt C, double R, double A0, double A1, bool Ccw);

    /// <summary>
    /// Finds every concentric circular arc pair and re-flattens both of its runs at one angular step, recording a
    /// <see cref="Block"/> for each. A run is three or more consecutive edges of equal length turning by equal angles,
    /// every vertex on one circle; a pair is a counter-clockwise run (the arc on the metal's outer side) and a clockwise
    /// one (the inner side) about one centre that start and end on the same two radial lines.
    /// </summary>
    private void FindArcPairs()
    {
        var runs = new List<ArcRun>();
        for (int r = 0; r < _rings.Count; r++) runs.AddRange(ArcRuns(r));
        if (runs.Count < 2) return;
        var taken = new bool[runs.Count];
        var replace = new List<(int Ring, int Start, int Edges, BandPt[] Pts)>();
        for (int o = 0; o < runs.Count; o++)
        {
            var O = runs[o];
            if (!O.Ccw || taken[o]) continue;
            for (int i = 0; i < runs.Count; i++)
            {
                var I = runs[i];
                if (I.Ccw || taken[i] || i == o) continue;
                double tolC = 0.02 + 1e-4 * O.R;
                if ((I.C - O.C).Len > tolC || !(I.R < O.R)) continue;
                double tolA = 1e-4 + 0.01 / O.R;
                if (AngleDiff(I.A0, O.A1) > tolA || AngleDiff(I.A1, O.A0) > tolA) continue;
                double phi = Wrap(O.A1 - O.A0);
                if (!(phi > 1e-6)) continue;
                BandPt cU = O.C;
                double ro = MeanRadius(O, cU), ri = MeanRadius(I, cU);
                BandPt midP = cU + (0.5 * (ri + ro)) * new BandPt(Math.Cos(O.A0 + 0.5 * phi), Math.Sin(O.A0 + 0.5 * phi));
                if (!InMetal(midP)) continue;
                int n = Math.Min(4096, Math.Max(O.Edges, I.Edges));
                if (n < 2) continue;
                taken[o] = taken[i] = true;
                MakeBlock(O, I, cU, ri, ro, phi, n, replace);
                break;
            }
        }
        if (replace.Count == 0) return;
        // rebuild the rings with the re-flattened runs, remembering where each run now starts
        var byRing = replace.GroupBy(x => x.Ring).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Start).ToList());
        var newStart = new Dictionary<(int Ring, int OldStart), int>();
        foreach (var (ringIdx, reps) in byRing.OrderBy(kv => kv.Key))
        {
            var ring = _rings[ringIdx];
            int m = ring.Length;
            // start the walk at a vertex no run covers the interior of
            var inside = new bool[m];
            foreach (var rp in reps) for (int k = 1; k < rp.Edges; k++) inside[(rp.Start + k) % m] = true;
            int s0 = Enumerable.Range(0, m).First(v => !inside[v]);
            var outPts = new List<BandPt>();
            int idx = s0, walked = 0;
            while (walked < m)
            {
                var rp = reps.FirstOrDefault(x => x.Start == idx && x.Edges > 0);
                if (rp.Pts is not null)
                {
                    newStart[(ringIdx, rp.Start)] = outPts.Count;
                    for (int k = 0; k < rp.Pts.Length - 1; k++) outPts.Add(rp.Pts[k]);
                    idx = (idx + rp.Edges) % m;
                    walked += rp.Edges;
                    continue;
                }
                outPts.Add(ring[idx]);
                idx = (idx + 1) % m;
                walked++;
            }
            _rings[ringIdx] = [.. outPts];
        }
        foreach (var blk in _blocks)
        {
            blk.OuterStart = newStart[(blk.OuterRing, blk.OuterStart)];
            blk.InnerStart = newStart[(blk.InnerRing, blk.InnerStart)];
            var outer = _rings[blk.OuterRing]; var inner = _rings[blk.InnerRing];
            // the θ = θ₀ face is an outline edge when the inner run's last vertex is followed by the outer run's first
            blk.FaceOutline0 = blk.InnerRing == blk.OuterRing && (blk.InnerStart + blk.N) % inner.Length == blk.OuterStart;
            blk.FaceOutlineN = blk.InnerRing == blk.OuterRing && (blk.OuterStart + blk.N) % outer.Length == blk.InnerStart;
        }
    }

    private void MakeBlock(ArcRun O, ArcRun I, BandPt cU, double ri, double ro, double phi, int n,
                           List<(int Ring, int Start, int Edges, BandPt[] Pts)> replace)
    {
        var oRing = _rings[O.Ring]; var iRing = _rings[I.Ring];
        BandPt o0 = oRing[O.Start], oN = oRing[(O.Start + O.Edges) % oRing.Length];
        BandPt i0 = iRing[I.Start], iN = iRing[(I.Start + I.Edges) % iRing.Length];
        // the centre in metres, so every curved-row point is computed from it and its cuts meet there exactly
        var cM = new EmPoint(_in.OriginX + cU.X * 1e-6, _in.OriginY + cU.Y * 1e-6);
        double a0 = O.A0;
        var (ys, xs) = _in.Strip(0.5 * (ri + ro) * phi, ro - ri, true);
        if (ys.Length < 2 || xs.Length < 2) return;
        // ONE angular step for both edges. The columns are the ones a straight line as long as the arc's centre line
        // gets (its pitch along), but never so coarse that a chord of the outer edge sags by more than half the first
        // row or 5 % of the width, and never finer than the drawn flattening.
        double sagMax = Math.Min(0.5 * (ys[1] - ys[0]), 0.05 * (ro - ri));
        int nPitch = (int)Math.Ceiling(0.5 * (ri + ro) * phi / MaxStep(xs));
        double sagStep = 2 * Math.Acos(Math.Clamp(1 - sagMax / ro, -1, 1));
        int nSag = sagStep > 0 ? (int)Math.Ceiling(phi / sagStep) : n;
        n = Math.Min(n, Math.Max(2, Math.Max(nPitch, nSag)));
        double dth = phi / n;
        var radii = ys.Select(y => ri + y).ToArray();
        radii[0] = ri; radii[^1] = ro;
        var cache = new Dictionary<(int, int), BandPt>();
        BandPt Interp(BandPt lo, BandPt hi, int j)
        {
            double f = (radii[j] - ri) / (ro - ri);
            var eLo = _exact.TryGetValue(lo, out var l) ? l : new EmPoint(_in.OriginX + lo.X * 1e-6, _in.OriginY + lo.Y * 1e-6);
            var eHi = _exact.TryGetValue(hi, out var h) ? h : new EmPoint(_in.OriginX + hi.X * 1e-6, _in.OriginY + hi.Y * 1e-6);
            if (j == 0) return lo;
            if (j == radii.Length - 1) return hi;
            var m = new EmPoint(eLo.X + f * (eHi.X - eLo.X), eLo.Y + f * (eHi.Y - eLo.Y));
            var q = ToU(m);
            _exact[q] = m;
            return q;
        }
        BandPt P(int k, int j)
        {
            if (cache.TryGetValue((k, j), out var hit)) return hit;
            BandPt q;
            if (k == 0) q = Interp(iN, o0, j);            // the inner run ENDS on the θ₀ line, the outer run starts there
            else if (k == n) q = Interp(i0, oN, j);
            else
            {
                double th = a0 + k * dth;
                double rM = radii[j] * 1e-6;
                var m = new EmPoint(cM.X + rM * Math.Cos(th), cM.Y + rM * Math.Sin(th));
                q = ToU(m);
                _exact[q] = m;
            }
            return cache[(k, j)] = q;
        }
        int last = radii.Length - 1;
        var oPts = new BandPt[n + 1]; var iPts = new BandPt[n + 1];
        for (int k = 0; k <= n; k++) { oPts[k] = P(k, last); iPts[k] = P(n - k, 0); }
        replace.Add((O.Ring, O.Start, O.Edges, oPts));
        replace.Add((I.Ring, I.Start, I.Edges, iPts));
        _blocks.Add(new Block
        {
            C = cU, CM = cM, N = n, Theta0 = a0, Dtheta = dth, Radii = radii, P = P,
            OuterRing = O.Ring, OuterStart = O.Start, InnerRing = I.Ring, InnerStart = I.Start,
            FaceOutline0 = false, FaceOutlineN = false,
        });
    }

    private IEnumerable<ArcRun> ArcRuns(int r)
    {
        var ring = _rings[r];
        int m = ring.Length;
        if (m < 5) yield break;
        var len = new double[m]; var turn = new double[m];
        for (int i = 0; i < m; i++)
        {
            BandPt a = ring[i], b = ring[(i + 1) % m], c = ring[(i + 2) % m];
            len[i] = (b - a).Len;
            BandPt u = b - a, w = c - b;
            turn[i] = Math.Atan2(u.Cross(w), u.Dot(w));       // the turn at vertex i + 1, from edge i to edge i + 1
        }
        // link i: edge i and edge i + 1 are two chords of one arc
        var link = new bool[m];
        for (int i = 0; i < m; i++)
        {
            int j = (i + 1) % m;
            double tolL = 0.003 + 1e-6 * len[i];
            double tolT = 0.004 / Math.Max(1e-3, Math.Min(len[i], len[j])) + 1e-6;
            link[i] = Math.Abs(turn[i]) > 1e-6 && Math.Abs(turn[i]) <= Math.PI / 4 && Math.Abs(len[i] - len[j]) <= tolL;
            int k = (i + m - 1) % m;
            if (link[i] && link[k] && Math.Abs(turn[i] - turn[k]) > tolT) link[i] = false;
        }
        int s0 = Array.IndexOf(link, false);
        if (s0 < 0) yield break;                       // a whole ring of one arc (a disc) is not a pair's side
        for (int step = 1; step <= m;)
        {
            int i = (s0 + step) % m;
            if (!link[i]) { step++; continue; }
            int k = 0;
            while (link[(i + k) % m] && k < m) k++;
            // links i … i + k − 1 join edges i … i + k
            int edges = k + 1;
            int start = i;
            step += k;
            // trim up to two edges from either end until the run is on one circle
            for (int trim = 0; trim <= 4; trim++)
            {
                int lo = (trim + 1) / 2, hi = trim / 2;
                int st = (start + lo) % m, ed = edges - lo - hi;
                if (ed < 3) break;
                if (FitArc(r, st, ed) is { } run) { yield return run; break; }
            }
        }
    }

    private ArcRun? FitArc(int r, int start, int edges)
    {
        var ring = _rings[r];
        int m = ring.Length;
        BandPt a = ring[start], b = ring[(start + edges / 2) % m], c = ring[(start + edges) % m];
        var (cc, rad) = BandTriangulation.Circumcircle(a, b, c);
        if (!double.IsFinite(rad) || rad <= 0) return null;
        double tol = 0.003 + 1e-7 * rad;
        double turnSum = 0;
        for (int k = 0; k <= edges; k++)
        {
            var p = ring[(start + k) % m];
            if (Math.Abs((p - cc).Len - rad) > tol) return null;
            if (k < edges)
            {
                BandPt q = ring[(start + k + 1) % m];
                turnSum += (p - cc).Cross(q - cc);
            }
        }
        double a0 = Math.Atan2(a.Y - cc.Y, a.X - cc.X), a1 = Math.Atan2(c.Y - cc.Y, c.X - cc.X);
        return new ArcRun(r, start, edges, cc, rad, a0, a1, turnSum > 0);
    }

    private double MeanRadius(ArcRun run, BandPt c)
    {
        var ring = _rings[run.Ring];
        double s = 0;
        for (int k = 0; k <= run.Edges; k++) s += (ring[(run.Start + k) % ring.Length] - c).Len;
        return s / (run.Edges + 1);
    }

    private static double Wrap(double a)
    {
        a %= 2 * Math.PI;
        return a < 0 ? a + 2 * Math.PI : a;
    }

    private static double AngleDiff(double a, double b)
    {
        double d = Wrap(a - b);
        return Math.Min(d, 2 * Math.PI - d);
    }

    private static BandPt[] ColumnQuad(Block blk, int k)
    {
        int last = blk.Radii.Length - 1;
        return [blk.P(k, 0), blk.P(k + 1, 0), blk.P(k + 1, last), blk.P(k, last)];
    }

    private bool InAnyBlock(BandPt p)
    {
        foreach (var blk in _blocks)
            if (BlockColumnAt(blk, p) >= 0) return true;
        return false;
    }

    private static int BlockColumnAt(Block blk, BandPt p)
    {
        BandPt d = p - blk.C;
        double r = d.Len;
        if (r < blk.Radii[0] * 0.5 || r > blk.Radii[^1] * 1.5) return -1;
        double t = Wrap(Math.Atan2(d.Y, d.X) - blk.Theta0);
        int k = (int)Math.Floor(t / blk.Dtheta);
        for (int kk = Math.Max(blk.Lo, k - 1); kk <= Math.Min(blk.Hi, k + 1); kk++)
            if (InPolygon(ColumnQuad(blk, kk), p)) return kk;
        return -1;
    }

    // ── per-edge geometry ────────────────────────────────────────────────────────────────────────────────
    public static bool IsOblique(BandPt a, BandPt b)
    {
        double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y), len = Math.Sqrt(dx * dx + dy * dy);
        return Math.Min(dx, dy) > 1e-9 * len;
    }

    private BandPt OnEdge(int e, double t, double y)
    {
        var (a, b, _, _) = _edges[e];
        BandPt p = new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
        if (y == 0) return p;
        BandPt n = (b - a).Unit.Left;
        return p + y * n;
    }

    private (double, double) Span(int e, BandPt p, BandPt q)
    {
        var (a, b, _, _) = _edges[e];
        double len2 = (b - a).Dot(b - a);
        double tp = (p - a).Dot(b - a) / len2, tq = (q - a).Dot(b - a) / len2;
        return (Math.Min(tp, tq), Math.Max(tp, tq));
    }

    /// <summary>The pieces of edge e lying over removed positions, each with the region it borders. Breakpoints are the
    /// edge's crossings of every gridline and the ends of what a stack covers; a crossing point is placed ON the gridline
    /// it crosses, so the grid face there is split at exactly that point.</summary>
    private IEnumerable<(BandPt, BandPt, int)> OutlinePieces(int e, bool[] removed, int[] comp, List<(double T0, double T1)> covered)
    {
        var (a, b, _, _) = _edges[e];
        var ts = new List<(double T, BandPt? P)> { (0, a), (1, b) };
        if (a.X != b.X)
            foreach (double v in _gx) { double t = (v - a.X) / (b.X - a.X); if (t > 0 && t < 1) ts.Add((t, a.Y == b.Y ? new BandPt(v, a.Y) : new BandPt(v, a.Y + t * (b.Y - a.Y)))); }
        if (a.Y != b.Y)
            foreach (double v in _gy) { double t = (v - a.Y) / (b.Y - a.Y); if (t > 0 && t < 1) ts.Add((t, a.X == b.X ? new BandPt(a.X, v) : new BandPt(a.X + t * (b.X - a.X), v))); }
        foreach (var (c0, c1) in covered) { ts.Add((Math.Clamp(c0, 0, 1), null)); ts.Add((Math.Clamp(c1, 0, 1), null)); }
        ts.Sort((x, y) => x.T.CompareTo(y.T));
        // one point per parameter value; a gridline crossing wins over a computed one
        var pts = new List<(double T, BandPt P)>();
        foreach (var (t, p) in ts)
        {
            BandPt q = p ?? OnEdge(e, t, 0);
            if (pts.Count > 0 && pts[^1].T == t) { if (p is not null) pts[^1] = (t, q); continue; }
            pts.Add((t, q));
        }
        int curComp = -1;
        BandPt? curA = null, curB = null;
        bool curEndCovered = false;
        for (int k = 0; k + 1 < pts.Count; k++)
        {
            double tm = 0.5 * (pts[k].T + pts[k + 1].T);
            bool cov = covered.Any(c => tm > c.T0 && tm < c.T1);
            int c = -1;
            if (!cov)
            {
                BandPt probe = OnEdge(e, tm, 0) + 1e-7 * (b - a).Unit.Left;
                int ix = Cell(_gx, probe.X), iy = Cell(_gy, probe.Y);
                if (ix >= 0 && iy >= 0 && removed[iy * _nx + ix]) c = comp[iy * _nx + ix];
            }
            if (c < 0)
            {
                if (curA is not null) { yield return (curA.Value, curB!.Value, curComp); curA = null; }
                continue;
            }
            bool startCovered = covered.Any(cv => cv.T0 == pts[k].T || cv.T1 == pts[k].T);
            if (curA is not null && c == curComp && !curEndCovered && !startCovered)
            {
                curB = pts[k + 1].P;
            }
            else
            {
                if (curA is not null) yield return (curA.Value, curB!.Value, curComp);
                curA = pts[k].P; curB = pts[k + 1].P; curComp = c;
            }
            curEndCovered = covered.Any(cv => cv.T0 == pts[k + 1].T || cv.T1 == pts[k + 1].T);
        }
        if (curA is not null) yield return (curA.Value, curB!.Value, curComp);
    }

    private static BandPt SP(Stack st, int i, int j)
    {
        int nA = st.Along, nR = st.Rows;
        return i < nA ? (j < nR ? st.Rects[i * nR + j][0] : st.Rects[i * nR + j - 1][3])
                      : (j < nR ? st.Rects[(i - 1) * nR + j][1] : st.Rects[(i - 1) * nR + j - 1][2]);
    }

    /// <summary>How far a stack stops short of the joint at one end of edge e (PCM-2): next to a MANHATTAN edge it runs to
    /// the corner when the wedge it leaves is at least 30°; otherwise, and always next to another oblique edge, it stops
    /// far enough back that the joint region is as long as the stack is deep and two convex neighbours' rows cannot
    /// overlap.</summary>
    private double TrimAt(int e, bool atStart, double depth)
    {
        var (a, b, ring, i) = _edges[e];
        var r = _rings[ring];
        BandPt nb0 = atStart ? r[(i - 1 + r.Length) % r.Length] : b, nb1 = atStart ? a : r[(i + 2) % r.Length];
        bool neighbourOblique = IsOblique(nb0, nb1);
        double alpha = InteriorAngle(e, atStart);
        if (!neighbourOblique && alpha - 0.5 * Math.PI >= Math.PI / 6) return 0;
        double t = depth;
        if (alpha < Math.PI) t = Math.Max(t, depth / Math.Tan(0.5 * alpha));
        return t;
    }

    private double InteriorAngle(int e, bool atStart)
    {
        var (a, b, ring, i) = _edges[e];
        var r = _rings[ring];
        BandPt prev, v, next;
        if (atStart) { prev = r[(i - 1 + r.Length) % r.Length]; v = a; next = b; }
        else { prev = a; v = b; next = r[(i + 2) % r.Length]; }
        BandPt u = (prev - v).Unit, w = (next - v).Unit;
        double interior = Math.Atan2(w.Cross(u), w.Dot(u));
        if (interior < 0) interior += 2 * Math.PI;
        return interior;
    }

    private bool Convex(int e, bool atStart) => InteriorAngle(e, atStart) < Math.PI;

    /// <summary>The extent of the edge's own ring across the edge — the attractor rule's "extent across it".</summary>
    private double ExtentAcross(int e)
    {
        var (a, b, ring, _) = _edges[e];
        BandPt n = (b - a).Unit.Left;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var p in _rings[ring]) { double d = (p - a).Dot(n); lo = Math.Min(lo, d); hi = Math.Max(hi, d); }
        return hi - lo;
    }

    private bool AntiParallel(int e, int o)
    {
        BandPt s = (_edges[e].B - _edges[e].A).Unit, t = (_edges[o].B - _edges[o].A).Unit;
        return Math.Abs(s.Cross(t)) < 1e-9 && s.Dot(t) < 0;
    }

    private (double W, int Opp) RayWidth(BandPt from, BandPt dir, int self)
    {
        double best = double.PositiveInfinity; int who = -1;
        for (int e = 0; e < _edges.Count; e++)
        {
            if (e == self || _interior[e]) continue;
            var (a, b, _, _) = _edges[e];
            BandPt d = b - a;
            double den = dir.Cross(d);
            if (Math.Abs(den) < 1e-15) continue;
            BandPt ap = a - from;
            double t = ap.Cross(d) / den, u = ap.Cross(dir) / den;
            if (t > 1e-9 && u >= -1e-12 && u <= 1 + 1e-12 && t < best) { best = t; who = e; }
        }
        return (best, who);
    }

    private bool StackCollides(BandPt[] hull, int e, int opp, List<Stack> stacks)
    {
        BandPt c = 0.25 * (hull[0] + hull[1] + hull[2] + hull[3]);
        var h = hull.Select(p => p + 1e-6 * (c - p)).ToArray();
        foreach (var st in stacks) if (ConvexOverlap(h, st.Hull)) return true;
        foreach (var blk in _blocks)
            for (int k = blk.Lo; k <= blk.Hi; k++)
                if (ConvexOverlap(h, OrientCcw(ColumnQuad(blk, k)))) return true;
        for (int k = 0; k < _edges.Count; k++)
        {
            if (k == e || k == opp || _interior[k]) continue;
            if (SegmentHitsConvex(_edges[k].A, _edges[k].B, h)) return true;
        }
        return false;
    }

    private static BandPt[] OrientCcw(BandPt[] p)
    {
        double s = 0;
        for (int i = 0, j = p.Length - 1; i < p.Length; j = i++) s += p[j].Cross(p[i]);
        return s >= 0 ? p : p.Reverse().ToArray();
    }

    private static bool ConvexOverlap(BandPt[] p, BandPt[] q)
    {
        foreach (var poly in new[] { p, q })
            for (int i = 0; i < poly.Length; i++)
            {
                BandPt ax = (poly[(i + 1) % poly.Length] - poly[i]).Left;
                double pmin = p.Min(v => v.Dot(ax)), pmax = p.Max(v => v.Dot(ax));
                double qmin = q.Min(v => v.Dot(ax)), qmax = q.Max(v => v.Dot(ax));
                if (pmax <= qmin || qmax <= pmin) return false;
            }
        return true;
    }

    private static bool SegmentHitsConvex(BandPt a, BandPt b, BandPt[] h)
    {
        if (InConvex(h, a) || InConvex(h, b)) return true;
        for (int i = 0; i < h.Length; i++)
            if (SegmentsCross(a, b, h[i], h[(i + 1) % h.Length])) return true;
        return false;
    }

    private static bool SegmentsCross(BandPt a, BandPt b, BandPt c, BandPt d)
    {
        double o1 = BandPredicates.Orient(a, b, c), o2 = BandPredicates.Orient(a, b, d);
        double o3 = BandPredicates.Orient(c, d, a), o4 = BandPredicates.Orient(c, d, b);
        return o1 * o2 < 0 && o3 * o4 < 0;
    }

    private static bool InConvex(BandPt[] h, BandPt p)
    {
        for (int i = 0; i < h.Length; i++)
            if ((h[(i + 1) % h.Length] - h[i]).Cross(p - h[i]) <= 0) return false;
        return true;
    }

    /// <summary>Strictly inside a convex polygon of either orientation.</summary>
    private static bool InPolygon(BandPt[] h, BandPt p)
    {
        int sign = 0;
        for (int i = 0; i < h.Length; i++)
        {
            double c = (h[(i + 1) % h.Length] - h[i]).Cross(p - h[i]);
            if (c == 0) return false;
            int s = c > 0 ? 1 : -1;
            if (sign == 0) sign = s; else if (s != sign) return false;
        }
        return true;
    }

    private bool InMetal(BandPt p)
    {
        int wn = 0;
        for (int r = 0; r < _rings.Count; r++)
        {
            if (r < _ringBox.Count)
            {
                var (lo, hi) = _ringBox[r];
                if (p.X < lo.X || p.X > hi.X || p.Y < lo.Y || p.Y > hi.Y) continue;
            }
            var ring = _rings[r];
            for (int i = 0; i < ring.Length; i++)
            {
                BandPt a = ring[i], b = ring[(i + 1) % ring.Length];
                if (a.Y <= p.Y) { if (b.Y > p.Y && (b - a).Cross(p - a) > 0) wn++; }
                else if (b.Y <= p.Y && (b - a).Cross(p - a) < 0) wn--;
            }
        }
        return wn != 0;
    }

    public static int Cell(double[] g, double v)
    {
        if (v < g[0] || v >= g[^1]) return -1;
        int k = Array.BinarySearch(g, v);
        return k >= 0 ? Math.Min(k, g.Length - 2) : ~k - 1;
    }

    private double GridSize(BandPt p)
    {
        int ix = Math.Clamp(Cell(_gx, p.X), 0, _nx - 1), iy = Math.Clamp(Cell(_gy, p.Y), 0, _ny - 1);
        return Math.Max(_gx[ix + 1] - _gx[ix], _gy[iy + 1] - _gy[iy]);
    }

    private double ObliqueDistance(BandPt p)
    {
        double best = double.PositiveInfinity;
        for (int e = 0; e < _edges.Count; e++)
        {
            if (_interior[e]) continue;
            var (a, b, _, _) = _edges[e];
            if (IsOblique(a, b)) best = Math.Min(best, SegPointDist(a, b, p));
        }
        return best;
    }

    private static double SegPointDist(BandPt a, BandPt b, BandPt p)
    {
        BandPt d = b - a;
        double t = Math.Clamp((p - a).Dot(d) / d.Dot(d), 0, 1);
        return (p - (a + t * d)).Len;
    }

    private static double MaxStep(double[] v)
    {
        double m = 0;
        for (int k = 1; k < v.Length; k++) m = Math.Max(m, v[k] - v[k - 1]);
        return m;
    }

    /// <summary>The grid positions within <paramref name="r"/> of segment a–b.</summary>
    private List<int> PositionsNear(BandPt a, BandPt b, double r)
    {
        var res = new List<int>();
        int ix0 = Lower(_gx, Math.Min(a.X, b.X) - r), ix1 = Upper(_gx, Math.Max(a.X, b.X) + r);
        int iy0 = Lower(_gy, Math.Min(a.Y, b.Y) - r), iy1 = Upper(_gy, Math.Max(a.Y, b.Y) + r);
        for (int iy = iy0; iy < iy1; iy++)
            for (int ix = ix0; ix < ix1; ix++)
                if (SegRectDist(a, b, _gx[ix], _gy[iy], _gx[ix + 1], _gy[iy + 1]) <= r) res.Add(iy * _nx + ix);
        return res;
    }

    /// <summary>The grid positions within <paramref name="r"/> of a convex polygon (inside it, or near an edge).</summary>
    private List<int> PositionsNear(BandPt[] poly, double r)
    {
        var res = new List<int>();
        double x0 = poly.Min(p => p.X) - r, x1 = poly.Max(p => p.X) + r, y0 = poly.Min(p => p.Y) - r, y1 = poly.Max(p => p.Y) + r;
        for (int iy = Lower(_gy, y0); iy < Upper(_gy, y1); iy++)
            for (int ix = Lower(_gx, x0); ix < Upper(_gx, x1); ix++)
            {
                bool hit = InPolygon(poly, new BandPt(0.5 * (_gx[ix] + _gx[ix + 1]), 0.5 * (_gy[iy] + _gy[iy + 1])));
                for (int i = 0; i < poly.Length && !hit; i++)
                    hit = SegRectDist(poly[i], poly[(i + 1) % poly.Length], _gx[ix], _gy[iy], _gx[ix + 1], _gy[iy + 1]) <= r;
                if (hit) res.Add(iy * _nx + ix);
            }
        return res;
    }

    /// <summary>Every grid position a stack's hull grown by <paramref name="margin"/> overlaps (PCM-2's rule).</summary>
    private List<int> PositionsUnder(BandPt[] hull, double margin)
    {
        BandPt sdir = (hull[1] - hull[0]).Unit, ndir = (hull[3] - hull[0]).Unit;
        var grown = new[]
        {
            hull[0] - margin * sdir - margin * ndir, hull[1] + margin * sdir - margin * ndir,
            hull[2] + margin * sdir + margin * ndir, hull[3] - margin * sdir + margin * ndir,
        };
        var res = new List<int>();
        double bx0 = grown.Min(p => p.X), bx1 = grown.Max(p => p.X), by0 = grown.Min(p => p.Y), by1 = grown.Max(p => p.Y);
        for (int iy = Lower(_gy, by0); iy < Upper(_gy, by1); iy++)
            for (int ix = Lower(_gx, bx0); ix < Upper(_gx, bx1); ix++)
            {
                var cell = new[] { new BandPt(_gx[ix], _gy[iy]), new BandPt(_gx[ix + 1], _gy[iy]), new BandPt(_gx[ix + 1], _gy[iy + 1]), new BandPt(_gx[ix], _gy[iy + 1]) };
                if (ConvexOverlap(cell, grown)) res.Add(iy * _nx + ix);
            }
        return res;
    }

    private static double SegRectDist(BandPt a, BandPt b, double x0, double y0, double x1, double y1)
    {
        if (ClipHits(a, b, x0, y0, x1, y1)) return 0;
        double d = Math.Min(PointRectDist(a, x0, y0, x1, y1), PointRectDist(b, x0, y0, x1, y1));
        foreach (var c in new[] { new BandPt(x0, y0), new BandPt(x1, y0), new BandPt(x1, y1), new BandPt(x0, y1) }) d = Math.Min(d, SegPointDist(a, b, c));
        return d;
    }

    private static double PointRectDist(BandPt p, double x0, double y0, double x1, double y1)
    {
        double dx = Math.Max(Math.Max(x0 - p.X, 0), p.X - x1), dy = Math.Max(Math.Max(y0 - p.Y, 0), p.Y - y1);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static bool ClipHits(BandPt a, BandPt b, double x0, double y0, double x1, double y1)
    {
        double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        foreach (var (p, q) in new[] { (-dx, a.X - x0), (dx, x1 - a.X), (-dy, a.Y - y0), (dy, y1 - a.Y) })
        {
            if (p == 0) { if (q < 0) return false; continue; }
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
        }
        return true;
    }

    private static int Lower(double[] g, double v) { int k = Array.BinarySearch(g, v); k = k >= 0 ? k : ~k - 1; return Math.Clamp(k, 0, g.Length - 2); }
    private static int Upper(double[] g, double v) { int k = Array.BinarySearch(g, v); k = k >= 0 ? k + 1 : ~k + 1; return Math.Clamp(k, 1, g.Length - 1); }

    /// <summary>Split every segment at any other segment's endpoint lying in its interior, so no vertex sits on a
    /// constraint it is not an end of. A protected face is never split: the points that would split it are its own row
    /// points, which are its ends already.</summary>
    private static List<(BandPt A, BandPt B, bool Protected)> SplitAtVertices(List<(BandPt A, BandPt B, bool Protected)> segs)
    {
        var verts = new List<BandPt>();
        var seen = new HashSet<BandPt>();
        foreach (var s in segs) { if (seen.Add(s.A)) verts.Add(s.A); if (seen.Add(s.B)) verts.Add(s.B); }
        var outSegs = new List<(BandPt, BandPt, bool)>();
        var have = new HashSet<(BandPt, BandPt)>();
        foreach (var (a, b, pr) in segs)
        {
            BandPt d = b - a;
            double len = d.Len;
            var cuts = new List<(double T, BandPt P)>();
            if (!pr)
                foreach (var v in verts)
                {
                    if (v == a || v == b) continue;
                    double t = (v - a).Dot(d) / (len * len);
                    if (t <= 1e-12 || t >= 1 - 1e-12) continue;
                    if (Math.Abs(d.Cross(v - a)) / len < 1e-7) cuts.Add((t, v));
                }
            cuts.Sort((x, y) => x.T.CompareTo(y.T));
            BandPt prev = a;
            foreach (var (_, p) in cuts) { if (p != prev && have.Add((prev, p))) outSegs.Add((prev, p, pr)); prev = p; }
            if (b != prev && have.Add((prev, b))) outSegs.Add((prev, b, pr));
        }
        return outSegs;
    }

    private int ElementAt(BandPt q, List<Stack> stacks, List<int[]> stackIds)
    {
        for (int si = 0; si < stacks.Count; si++)
        {
            if (!InConvex(stacks[si].Hull, q)) continue;
            for (int k = 0; k < stacks[si].Rects.Length; k++)
                if (InConvex(stacks[si].Rects[k], q)) return stackIds[si][k];
        }
        foreach (var blk in _blocks)
        {
            int k = BlockColumnAt(blk, q);
            if (k < 0) continue;
            int rows = blk.Radii.Length - 1;
            for (int j = 0; j < rows; j++)
            {
                BandPt a0 = blk.P(k, j), a1 = blk.P(k, j + 1), b1 = blk.P(k + 1, j + 1), b0 = blk.P(k + 1, j);
                if (blk.Tri1[k, j] == blk.Tri2[k, j])
                {
                    if (InPolygon([a0, a1, b1, b0], q)) return blk.Tri1[k, j];
                }
                else
                {
                    if (InPolygon([a0, a1, b1], q)) return blk.Tri1[k, j];
                    if (InPolygon([a0, b1, b0], q)) return blk.Tri2[k, j];
                }
            }
        }
        return -1;
    }

    private static EmPoint[] Ccw(EmPoint[] r)
    {
        double s = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) s += r[j].X * r[i].Y - r[i].X * r[j].Y;
        if (s < 0) Array.Reverse(r);
        return r;
    }

    private static PlanarCell Element(int layer, PlanarElementShape shape)
    {
        var ring = shape.Ring;
        return new PlanarCell(layer, -1, -1, ring.Min(p => p.X), ring.Min(p => p.Y), ring.Max(p => p.X), ring.Max(p => p.Y))
            { Shape = shape };
    }
}

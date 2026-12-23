// PCM-5 — the conforming rim band, built on one level of the mesh every run goes through
// (brief-pcm-5-rim-band-mesher.md; the band as measured standalone is RESOLVED.md §PCM-2).
//
// The level's grid is built first (tensor or, before it is coarsened, the local grid's elementary grid). Then:
//
// 1. An edge is OBLIQUE when it is not axis-parallel to within 1e-9 of its own length. An edge with metal on both sides
//    (two polygons of a level overlapping) is no boundary at all and is left out of everything below.
// 2. A CONCENTRIC CIRCULAR ARC PAIR — two runs of rings, one on each side of the metal, each a circular arc about one
//    centre — is matched over the angular range BOTH runs cover (PCM-5b R-pcm5b-6: a run broken by stubs pairs each
//    piece with its share of the other, the longer cut at a radial point on its own drawn chord), re-flattened at ONE
//    angular step (the along pitch a straight line of the arc's length gets, no chord sagging by more than half the first
//    row or 5 % of the width, never finer than drawn) and meshed as CURVED ROWS: trapezoids whose cuts meet at the centre,
//    with a column of triangles at each end, half a bulk row wide and fanned to the quality floor (R-pcm5b-10), so the
//    rows couple and conform with whatever lies beyond (R-pcm4-2b). Every other edge keeps its drawn vertices.
//    A finely flattened non-circular curve (a run of oblique chords turning gently) is RE-FLATTENED (R-pcm5b-7) within
//    1 % of the width and 1e-3 of its radius of curvature, so its chords are long enough for the stacks of step 5.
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
//    pieces and stack and curved-row faces are constraints, refined to a 20.7° smallest angle and a size that is the
//    minimum over oblique edges of each edge's own c₀ growing at its own strip's rate, capped at the grid's own pitch
//    (R-pcm5b-5). An outline vertex within 10 % of the local c₀ of a grid, stack or cut point moves onto it (R-pcm5b-9).
//    A region whose triangulation fails is cut back whole and said so. Every geometric query reads bins (R-pcm5b-2).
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
    RunControl? Control,
    IReadOnlyList<(int Film, PlanarPolygon Polygon)>? Films = null,
    IReadOnlyList<PlanarPolygon>? Posts = null,
    PlanarBandSharedArcs? Arcs = null);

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

    /// <summary>PCM-5b R-pcm5b-3 — triangles the level's triangulators examined (point location, cavity search, edge walks,
    /// quality checks).</summary>
    public long TrianglesExamined { get; init; }

    /// <summary>PCM-5b R-pcm5b-3 — subsegments the level's encroachment tests read.</summary>
    public long ConstraintsExamined { get; init; }

    /// <summary>PCM-5b R-pcm5b-3 — how many encroachment tests were made.</summary>
    public long EncroachmentTests { get; init; }

    /// <summary>PCM-5b R-pcm5b-3 — points refinement inserted.</summary>
    public long RefinementInsertions { get; init; }

    /// <summary>PCM-5b R-pcm5b-9 — bad triangles refinement left, by reason (see <see cref="BandTriangulation"/>).</summary>
    public int LeftProtected { get; init; }
    public int LeftShort { get; init; }
    public int LeftOutside { get; init; }
    public int DeclinedByFloor { get; init; }

    /// <summary>PCM-5b R-pcm5b-9 — the finished triangles under <see cref="PlanarBandMesher.QualityAngleDeg"/>, by cause.</summary>
    public int SliversAtProtectedFace { get; init; }
    public int SliversAtInputAngle { get; init; }
    public int SliversAtFloor { get; init; }
    public int SliversOther { get; init; }

}

internal sealed partial class PlanarBandMesher
{
    /// <summary>BST-13 A.3 — a measurement seam, not a setting: true takes only exactly anti-parallel opposite edges as a
    /// wall-to-wall stack, as BST-12 did, so a near-parallel pair (a flank rounded to the database grid) falls back to
    /// triangles. Process-wide; its tests run alone.</summary>
    internal static bool NearParallelWallsOffForTest;
    /// <summary>BST-15 Part A seams: <see cref="FacetSubdivisionOffForTest"/> keeps a post-cut block at one column a facet
    /// (no split along the chord); <see cref="PostCutAnglesOffForTest"/> cuts every block uniformly, as before the round-turn
    /// fix. Off in every product run.</summary>
    internal static bool FacetSubdivisionOffForTest;
    internal static bool PostCutAnglesOffForTest;
    /// <summary>BST-15 Part A seam: no arc pair is meshed as curved rows, so every level's curved metal is triangles.</summary>
    internal static bool CurvedRowsOffForTest;

    /// <summary>BST-14 Part A spike levers (tools/PcmBandSpike --bst14), each a measurement seam, never a setting; every one
    /// at its default leaves every mesh bit-identical. Process-wide; the harness runs one configuration at a time.
    /// <see cref="NoEdgeFanForSpike"/>: every strip is meshed with no graded fan (rows at the bulk pitch).
    /// <see cref="AlongPitchScaleForSpike"/>: a stack's, a chain's and a curved row's pitch along the run, times this.
    /// <see cref="TriangleC0ScaleForSpike"/>: the triangles' size field grown from c₀ times this (+∞: the grid's own pitch).
    /// <see cref="NoWallToWallForSpike"/>: no wall-to-wall stack; each edge keeps its own fan depth of rows.
    /// <see cref="PostRowAlwaysMovesForSpike"/>: a post offset always moves the nearest interior row onto it, never inserts.</summary>
    internal static bool NoEdgeFanForSpike;
    internal static double AlongPitchScaleForSpike = 1;
    internal static double TriangleC0ScaleForSpike = 1;
    internal static bool NoWallToWallForSpike;
    internal static bool PostRowAlwaysMovesForSpike;
    /// <summary>BST-14 spike lever: a post vertex within 0.01 µm of the one before it is dropped before the band reads
    /// the post.</summary>
    internal static bool MergeShortPostEdgesForSpike;
    /// <summary>BST-14 spike lever: how close (µm) a post edge's crossing with a constraint must be to that constraint's
    /// end to become it; 0.01 in every product run.</summary>
    internal static double PostCrossingSnapForSpike = 1e-2;
    /// <summary>BST-14 spike lever: a curved row's chords may sag 5 % of the width, not also half its first row.</summary>
    internal static bool CurvedRowSagWidthOnlyForSpike;
    /// <summary>BST-14 spike lever: a curved row's end column is narrowed even where the veto would cut it back.</summary>
    internal static bool EndColumnAlwaysNarrowForSpike;
    /// <summary>BST-14 spike lever: a fanned column's longest piece, times this (1 in every product run).</summary>
    internal static double FanPieceScaleForSpike = 1;

    /// <summary>BST-14 spike probe: every element of a finished level, its centroid and what made it (stack, wall, chain,
    /// joint fan, film column, curved row, curved-row end column, or a region triangle with its nearest cause). Null in
    /// every product run.</summary>
    internal static Action<int, IReadOnlyList<(EmPoint Centroid, string Origin)>>? OriginProbeForSpike;

    /// <summary>BST-14 spike probe: one line of text per decision the census cannot see (a curved row's columns kept or
    /// cut back, and why). Null in every product run.</summary>
    internal static Action<string>? DiagnosticForSpike;
    /// <summary>The smallest angle refinement aims for (PCM-2).</summary>
    public const double MinAngleDeg = 20.7;

    /// <summary>R-pcm5b-9 — the smallest angle a triangulated region must reach except where a protected face or an
    /// input angle forces it; every triangle under it is classified and reported.</summary>
    public const double QualityAngleDeg = 20.0;

    /// <summary>An edge earns rows when it is at least this fraction of its polygon's extent across it (the edge-attractor
    /// rule, <c>CLAUDE.md</c> §3.2).</summary>
    public const double AttractorFractionOfExtent = 0.2;

    private const double MaxInsertionsPerRegion = 400_000;

    private sealed record Stack(BandPt[][] Rects, int Along, int Rows, int Segment, int Opposite, BandPt[] Hull, int Run)
    {
        /// <summary>R-pcm5b-7 — an end that meets a chain joint rather than the triangulated region.</summary>
        public bool OpenStart { get; init; }
        public bool OpenEnd { get; init; }

        /// <summary>The chain this stack belongs to, or −1.</summary>
        public int Chain { get; init; } = -1;

        /// <summary>BST-13 — on a wall-to-wall stack whose opposite edge is anti-parallel only to within the database
        /// grid's rounding (<see cref="WallOpposite"/>), the furthest that edge lies from the stack's far row line, µm; 0
        /// on every other stack. What compares the far row with the drawn edge (a post outline along it, the region's
        /// area) allows this much.</summary>
        public double Drift { get; init; }
    }

    /// <summary>
    /// R-pcm5b-7 — the joint between two stacks of one chain: a column whose row lines run from the last cut of the stack
    /// before the joint, through the mitre point of the joint vertex at that row's depth, to the first cut of the stack
    /// after it. Its rows are fanned to the quality floor (<see cref="FanLines"/>); its two cuts are whole stack faces and
    /// its innermost row line, divided as the fan divides it, faces the triangulated region as protected segments.
    /// </summary>
    private sealed class Joint
    {
        public required BandPt[][] Lines;      // the subdivided row lines, j = 0 (the outline) … rows
        public required Stack Before, After;
        public required List<BandPt[]> Hulls;   // one quad per segment of its row lines, for the domain test
        public required int Chain;
        public int Component = -1;
        public int[] FaceLo = [], FaceHi = [];
        public List<(BandPt[] Pts, int Id)> Tris = [];

        /// <summary>BST-4 R-bst4-1 — a FILM column: per row line, the indices of its film-boundary points, where the fan is
        /// pinned so the boundary between two row lines is a triangle edge. Null on a chain joint.</summary>
        public int[][]? Sync;

        /// <summary>BST-4 — a film column across a wall-to-wall stack: its innermost row line is the opposite outline,
        /// not a face of the triangulated region.</summary>
        public bool Wall;
    }

    private sealed class Block
    {
        public required BandPt C;              // µm
        public required EmPoint CM;            // metres
        public required int N;                 // angular steps
        public required double Theta0, Dtheta; // radians, CCW; Dtheta is the interior columns' step
        public required double[] Cut;          // the angle of every cut k = 0 … N, radians
        public required double[] Radii;        // µm, ri … ro
        public required Func<int, int, BandPt> P; // (cut k = 0..N, row line j)
        public required int OuterRing, OuterStart, InnerRing, InnerStart;   // run start vertex indices in the re-flattened rings
        public required bool FaceOutline0, FaceOutlineN;
        public int Lo, Hi;                     // columns kept, inclusive (triangle columns at both ends)
        public int[,] FaceLo = new int[0, 0];  // (column, row) → the element on the column's cut k (its low face)
        public int[,] FaceHi = new int[0, 0];  // (column, row) → the element on cut k + 1 (a trapezoid is both)
        public List<(BandPt[] Pts, int Id)>[] Tris = [];   // an end column's fanned triangles
        public int Component = -1;
    }

    private readonly PlanarBandLevelInputs _in;
    private readonly double[] _gx, _gy;               // µm

    /// <summary>Whether a–b is one whole face of one grid cell (both ends grid nodes, one pitch apart).</summary>
    private bool IsWholeGridFace(BandPt a, BandPt b)
    {
        int ix0 = Array.IndexOf(_gx, a.X), iy0 = Array.IndexOf(_gy, a.Y), ix1 = Array.IndexOf(_gx, b.X), iy1 = Array.IndexOf(_gy, b.Y);
        if (ix0 < 0 || iy0 < 0 || ix1 < 0 || iy1 < 0) return false;
        return (ix0 == ix1 && Math.Abs(iy0 - iy1) == 1) || (iy0 == iy1 && Math.Abs(ix0 - ix1) == 1);
    }

    private readonly int _nx, _ny;
    private readonly List<BandPt[]> _rings = [];
    private readonly List<(BandPt Min, BandPt Max)> _ringBox = [];
    private readonly List<(BandPt A, BandPt B, int Ring, int Index)> _edges = [];
    private bool[] _interior = [];
    private readonly Dictionary<BandPt, EmPoint> _exact = [];
    private readonly List<Block> _blocks = [];
    private readonly List<string> _failures = [];

    // PCM-5b R-pcm5b-2 — every geometric query reads bins, not the whole outline
    private BandBins? _edgeBins;          // every ring edge, by its box
    private BandBins? _obliqueBins;       // the oblique boundary edges, by their box
    private BandBins? _stackBins;         // the stacks' hulls, once the stacks are final
    private List<BandPt[]> _stackHulls = [];
    private readonly List<int> _q = [];
    private readonly List<int> _q2 = [];
    private readonly List<Joint> _joints = [];
    private int[] _hullJoint = [];    // a joint hull's index in _stackHulls, past the stacks → its joint
    private readonly Dictionary<BandPt, double> _chainLength = [];   // lookups only: a chain chord's start → its chain's drawn length
    private readonly Dictionary<int, List<int>> _chainEdges = [];    // lookups only: a chain → the edges its cover spans (BST-4)

    // PCM-5b R-pcm5b-5 — the size field each oblique edge sets alone: its own first row c₀ and its own strip's growth
    private double[] _fieldC0 = [], _fieldG = [];
    private double _fieldC0Min, _fieldGMin;

    /// <summary>R-pcm5b-3 — the triangulators' work on this level, summed over its regions.</summary>
    private long _trianglesExamined, _constraintsExamined, _encroachmentTests, _insertions;
    private int _leftProtected, _leftShort, _leftOutside, _declinedByFloor;
    private int _sliversProtected, _sliversInput, _sliversFloor, _sliversOther;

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

    /// <summary>BST-11 spike probe (tools/PcmBandSpike): each triangulated region's constraint list and triangles, in
    /// metres. Null in every product run.</summary>
    internal static Action<int, int, IReadOnlyList<(EmPoint A, EmPoint B, bool Protected)>,
                           IReadOnlyList<(EmPoint A, EmPoint B)>, IReadOnlyList<(EmPoint A, EmPoint B, EmPoint C)>>?
        RegionProbeForSpike;

    /// <summary>BST-11 — a test seam, false in every product run: puts back the two domain defects BST-11 fixed (a strict
    /// joint-hull test; no face against a stacked interior that has no cell on this level), so a test can show a layout
    /// they do not reach meshes bit-identically and the region check catches what they did.</summary>
    internal static bool DomainFixesOffForTest;

    /// <summary>BST-11 spike probe: the domain test's stack and joint hulls, in metres, after the last index.</summary>
    internal static Action<int, IReadOnlyList<EmPoint[]>>? HullProbeForSpike;

    /// <summary>BST-11 spike probe: per grid position (row-major), its component (−1 kept), the level's cell there and the
    /// veto, with the grid lines in metres.</summary>
    internal static Action<int, double[], double[], int[], int[], bool[]>? GridProbeForSpike;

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
        ReadPosts();
        FindArcPairs();
        if (CurvedRowsOffForTest) _blocks.Clear();
        ReflattenChains();
        foreach (var r in _rings) _ringBox.Add((new BandPt(r.Min(p => p.X), r.Min(p => p.Y)), new BandPt(r.Max(p => p.X), r.Max(p => p.Y))));
        for (int r = 0; r < _rings.Count; r++)
            for (int i = 0; i < _rings[r].Length; i++)
                _edges.Add((_rings[r][i], _rings[r][(i + 1) % _rings[r].Length], r, i));
        _edgeBins = EdgeBins(Enumerable.Range(0, _edges.Count));
        _interior = new bool[_edges.Count];
        for (int e = 0; e < _edges.Count; e++)
        {
            var (a, b, _, _) = _edges[e];
            BandPt m = 0.5 * (a + b), n = (b - a).Unit.Left;
            _interior[e] = InMetal(m - 1e-4 * n) && InMetal(m + 1e-4 * n);
        }

        BuildFilmEdges();
        BuildPostEdges();
        var oblique = new List<int>();
        for (int e = 0; e < _edges.Count; e++)
            if (!_interior[e] && IsOblique(_edges[e].A, _edges[e].B)) oblique.Add(e);
        if (oblique.Count == 0) return Empty();
        _obliqueBins = EdgeBins(oblique);

        var removed = new bool[_nx * _ny];
        int cutBacks = 0;

        // ── curved rows: which columns of each arc pair the band may take ─────────────────────────────────
        var blockEdge = new HashSet<int>();         // membership only
        var coveredByBlock = new Dictionary<int, int>();   // edge → block (membership lookups only)
        foreach (var blk in _blocks)
        {
            ctl?.ThrowIfCancellationRequested();
            var (ysS, _) = _in.Strip(0.5 * (blk.Radii[0] + blk.Radii[^1]) * (blk.Cut[^1] - blk.Cut[0]),
                                     blk.Radii[^1] - blk.Radii[0], !NoEdgeFanForSpike);
            double bulk = MaxStep(ysS);
            double margin = 0.25 * bulk;
            var clean = new bool[blk.N];
            var colCells = new List<int>[blk.N];
            for (int k = 0; k < blk.N; k++)
            {
                colCells[k] = PositionsNear(ColumnQuad(blk, k), margin);
                clean[k] = colCells[k].All(p => !_in.Veto[p]);
                // BST-4 — a trapezoid has no way to follow a film boundary across it: that column stays on the grid
                if (clean[k] && FilmCrosses(ColumnQuad(blk, k), blk)) clean[k] = false;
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
            if (DiagnosticForSpike is { } diag)
            {
                int vetoed = 0, film = 0;
                for (int k = 0; k < blk.N; k++)
                {
                    if (colCells[k].Any(p => _in.Veto[p])) vetoed++;
                    else if (FilmCrosses(ColumnQuad(blk, k), blk)) film++;
                }
                diag($"level {_in.LayerIndex} arc pair at ({blk.C.X:F1}, {blk.C.Y:F1}) µm, radii {blk.Radii[0]:F3}–{blk.Radii[^1]:F3}, " +
                     $"rows [{string.Join(" ", blk.Radii.Select(r => (r - blk.Radii[0]).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)))}]: " +
                     $"{blk.N} columns, {vetoed} vetoed, {film} crossed by a film or post edge, kept {bestLo}…{bestHi}");
            }
            if (bestHi - bestLo < 2) { cutBacks++; blk.Lo = 1; blk.Hi = 0; continue; }
            if (bestLo > 0 || bestHi < blk.N - 1) cutBacks++;
            blk.Lo = bestLo; blk.Hi = bestHi;
            for (int k = blk.Lo; k <= blk.Hi; k++) foreach (int p in colCells[k]) removed[p] = true;
        }
        _blocks.RemoveAll(b => b.Hi < b.Lo);
        PartTouchingEnds();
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

        // ── the size field each oblique edge sets on its own (R-pcm5b-5): a curved row's edges take its rows ───
        _fieldC0 = new double[_edges.Count];
        _fieldG = new double[_edges.Count];
        Array.Fill(_fieldC0, double.NaN);
        for (int bi = 0; bi < _blocks.Count; bi++)
        {
            var blk = _blocks[bi];
            var rowsUm = blk.Radii.Select(r => r - blk.Radii[0]).ToArray();
            var f = FieldOf(rowsUm);
            var outer = _rings[blk.OuterRing]; var inner = _rings[blk.InnerRing];
            for (int k = 0; k < blk.N; k++)
            {
                int eo = EdgeIndex(blk.OuterRing, (blk.OuterStart + k) % outer.Length);
                int ei = EdgeIndex(blk.InnerRing, (blk.InnerStart + (blk.N - 1 - k)) % inner.Length);
                (_fieldC0[eo], _fieldG[eo]) = f; (_fieldC0[ei], _fieldG[ei]) = f;
            }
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
            double ruleLen = _chainLength.TryGetValue(a, out double chain) ? chain : len;
            bool earns = ruleLen >= AttractorFractionOfExtent * ExtentAcross(e) || (Convex(e, true) && Convex(e, false));
            // a chord of a chain is part of one long edge, and its strip is as long as the chain: meshed at its own short
            // length the strip's narrow dimension is the chord, and its edge cell 3 % of THAT (4.7 µm on a 1.6 mm flank,
            // whose fan then took 565 µm to reach the bulk)
            // BST-14 — on a post level the stack's rows are at the bulk pitch: the post's own offset is a row line already
            // (WithPostRows), and on the rotation oracle the fan bought nothing (β within the run-to-run spread, α and Z_c
            // closer to the 0° line without it) for 10 % of the unknowns. A curved row keeps its fan: without it F2 moved
            // past the 6-across mesh (S11 VSWR 1.009 at 30 GHz) and DC by 0.5 %.
            var (ys, xs) = _in.Strip(Math.Max(len, ruleLen), w, earns && !NoEdgeFanForSpike && !PostLevel);
            if (ys.Length < 2 || xs.Length < 2) continue;
            var (d, bulk) = RowsDepth(ys, w);
            double pitch = MaxStep(xs) * AlongPitchScaleForSpike;
            double rr = d + 0.25 * bulk;
            (_fieldC0[e], _fieldG[e]) = FieldOf(ys);
            var near = PositionsNear(a, b, rr);
            if (near.Any(p => _in.Veto[p])) { cutBacks++; continue; }
            foreach (int p in near) removed[p] = true;
            info[e] = (w, opp, ys, d, bulk, pitch, ys[1] - ys[0]);
            banded.Add(e);
        }
        if (banded.Count == 0 && _blocks.Count == 0) return Empty(cutBacks);
        double c0Min = info.Count > 0 ? info.Values.Min(v => v.C0) : double.PositiveInfinity;
        foreach (var blk in _blocks) c0Min = Math.Min(c0Min, blk.Radii[1] - blk.Radii[0]);
        _fieldC0Min = double.PositiveInfinity; _fieldGMin = double.PositiveInfinity;
        foreach (int e in oblique)
            if (!double.IsNaN(_fieldC0[e])) { _fieldC0Min = Math.Min(_fieldC0Min, _fieldC0[e]); _fieldGMin = Math.Min(_fieldGMin, _fieldG[e]); }

        // ── stacks ──────────────────────────────────────────────────────────────────────────────────────
        var stacks = new List<Stack>();
        var used = new HashSet<int>();
        int wallToWall = 0;
        // chains first (R-pcm5b-7): a gently turning run of chords carries ONE row set through its joints
        _joints.Clear();
        var chainCover = new Dictionary<int, (double T0, double T1)>();   // lookups only: a chain edge → the span it covers
        BuildChains(info, blockEdge, used, stacks, removed, chainCover);
        foreach (int e in banded)
        {
            if (used.Contains(e) || blockEdge.Contains(e)) continue;
            var (a, b, _, _) = _edges[e];
            var inf = info[e];
            double len = (b - a).Len;
            BandPt s = (b - a).Unit;
            bool canWall = inf.Opp >= 0 && info.ContainsKey(inf.Opp) && !blockEdge.Contains(inf.Opp) && !NoWallToWallForSpike;
            bool exactWall = canWall && AntiParallel(e, inf.Opp);
            // BST-13 — a wall the database grid's rounding alone kept from being exact is taken when it can be built, and
            // the edge is stacked as before when it cannot, so the tolerance changes only a mesh it improves
            bool nearWall = canWall && !exactWall && !NearParallelWallsOffForTest && WallOpposite(e, inf.Opp, inf.C0);
            if (exactWall || !nearWall || !TryStack(e, inf, len, s, wall: true, countCutBack: false, near: true))
                TryStack(e, inf, len, s, wall: exactWall, countCutBack: true, near: false);
        }

        bool TryStack(int e, (double W, int Opp, double[] Ys, double D, double Bulk, double Pitch, double C0) inf, double len,
                      BandPt s, bool wall, bool countCutBack, bool near)
        {
            var (a, _, _, _) = _edges[e];
            double u0 = 0, u1 = len;
            double[] rows;
            if (wall)
            {
                var (oa, ob, _, _) = _edges[inf.Opp];
                double pa = (oa - a).Dot(s), pb = (ob - a).Dot(s);
                u0 = Math.Max(0, Math.Min(pa, pb)); u1 = Math.Min(len, Math.Max(pa, pb));
                // BST-12 — the post's offsets are row lines
                rows = near ? WithPostRows(e, inf.Ys, WallDrift(e, inf.Opp)) : WithPostRows(e, inf.Ys);
            }
            else if (inf.W >= 2 * inf.D + 0.5 * inf.Bulk)
                rows = WithPostRows(e, inf.Ys.Take(Array.IndexOf(inf.Ys, inf.D) + 1).ToArray());
            else return false;

            double depth = rows[^1];
            double t0 = TrimAt(e, atStart: true, depth), t1 = TrimAt(e, atStart: false, depth);
            if (wall)
            {
                t0 = Math.Max(t0, TrimAt(inf.Opp, atStart: false, depth));
                t1 = Math.Max(t1, TrimAt(inf.Opp, atStart: true, depth));
            }
            double us = Math.Max(u0, t0), ue = Math.Min(u1, len - t1);
            if (ue - us < Math.Max(depth, 0.5 * inf.Pitch)) return false;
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
            if (StackCollides(hull, e, wall ? inf.Opp : -1, stacks)) return false;
            // every grid position the stack overlaps (with a quarter-pitch margin) leaves the grid too: a wall-to-wall
            // stack spans more than either edge's own fan depth
            var under = PositionsUnder(hull, 0.25 * inf.Bulk);
            if (under.Any(p => _in.Veto[p])) { if (countCutBack) cutBacks++; return false; }
            foreach (int p in under) removed[p] = true;
            double drift = 0;
            if (near)
            {
                var (oa, ob, _, _) = _edges[inf.Opp];
                BandPt od = (ob - oa).Unit;
                drift = Math.Max(Math.Abs(od.Cross(hull[2] - oa)), Math.Abs(od.Cross(hull[3] - oa)));
            }
            stacks.Add(new Stack([.. rects], along, rows.Length - 1, e, wall ? inf.Opp : -1, hull, stacks.Count) { Drift = drift });
            used.Add(e);
            if (wall) { used.Add(inf.Opp); wallToWall++; }
            return true;
        }

        // BST-4 R-bst4-1 — a film boundary across a stack splits it with a fanned column
        SplitStacksAtFilms(stacks, chainCover);

        TakePartFaces(removed);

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
        foreach (var jt in _joints) jt.Component = CompAt(0.25 * (jt.Hulls[0][0] + jt.Hulls[0][1] + jt.Hulls[0][2] + jt.Hulls[0][3]));
        foreach (var blk in _blocks)
        {
            var q = ColumnQuad(blk, blk.Lo);
            blk.Component = CompAt(0.25 * (q[0] + q[1] + q[2] + q[3]));
        }

        // ── the constraints, by region ──────────────────────────────────────────────────────────────────
        var segs = new List<(BandPt A, BandPt B, bool Protected)>[nComp];
        var outlineSegs = new List<(BandPt A, BandPt B)>[nComp];   // the drawn outline's pieces, kept apart (R-pcm5b-9)
        for (int c = 0; c < nComp; c++) { segs[c] = []; outlineSegs[c] = []; }
        // (a) grid faces between a removed position and a kept cell — or a kept position the band may not take that has
        // metal but no cell of this level (BST-11: a PMS-3 stacked interior's cells are all on its lower level, and with no
        // face to stop it the upper level's triangulation ran across the interior and paired its edges with the grid cells
        // beyond)
        // — or a position with no cell whose square still holds some of the metal (a corner of a drawn outline that crosses
        // it, as at a round turn's cut end): with no face there the region's triangles followed the outline into metal the
        // grid had dropped and the region does not own, and BST-11 refused the region
        var ringBoxes = _rings.Select(r => (r.Min(q => q.X), r.Min(q => q.Y), r.Max(q => q.X), r.Max(q => q.Y))).ToArray();
        bool BesideRemoved(int ix, int iy, int p) =>
            (ix > 0 && removed[p - 1]) || (ix + 1 < _nx && removed[p + 1]) || (iy > 0 && removed[p - _nx]) || (iy + 1 < _ny && removed[p + _nx]);
        for (int iy = 0; iy < _ny; iy++)
            for (int ix = 0; ix < _nx; ix++)
            {
                int p = iy * _nx + ix;
                if (removed[p]) continue;
                if (_in.CellAt[p] < 0
                    && (DomainFixesOffForTest
                        || !((_in.Veto[p] && InMetal(new BandPt(0.5 * (_gx[ix] + _gx[ix + 1]), 0.5 * (_gy[iy] + _gy[iy + 1]))))
                             || (BesideRemoved(ix, iy, p) && MetalAreaIn(ringBoxes, _gx[ix], _gy[iy], _gx[ix + 1], _gy[iy + 1]) > 0))))
                    continue;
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
                if (st.Chain >= 0) continue;
                if (st.Segment == e) covered.Add(Span(e, st.Hull[0], st.Hull[1]));
                if (st.Opposite == e) covered.Add(Span(e, st.Hull[2], st.Hull[3]));
            }
            if (chainCover.TryGetValue(e, out var cc)) covered.Add(cc);
            foreach (var (fe, f0, f1) in _filmCover) if (fe == e) covered.Add((f0, f1));
            foreach (var (pa, pb, c) in OutlinePieces(e, removed, comp, covered)) outlineSegs[c].Add((pa, pb));
        }
        // (c) stack faces that border the triangulated region
        for (int si = 0; si < stacks.Count; si++)
        {
            var st = stacks[si];
            int c = stackComp[si];
            if (c < 0) continue;
            int nA = st.Along, nR = st.Rows;
            for (int j = 0; j < nR; j++)
            {
                if (!st.OpenStart) segs[c].Add((SP(st, 0, j), SP(st, 0, j + 1), false));
                if (!st.OpenEnd) segs[c].Add((SP(st, nA, j), SP(st, nA, j + 1), false));
            }
            if (st.Opposite < 0)
                for (int i = 0; i < nA; i++) segs[c].Add((SP(st, i, nR), SP(st, i + 1, nR), false));
        }
        // (c') a chain joint's innermost row line, as its fan divides it: protected, because its far side is triangles
        foreach (var jt in _joints)
        {
            if (jt.Component < 0 || jt.Wall) continue;
            var inner = jt.Lines[^1];
            for (int i = 0; i + 1 < inner.Length; i++) segs[jt.Component].Add((inner[i], inner[i + 1], true));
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

        // (e) BST-4 R-bst4-1 — each film boundary's pieces inside a region, so no triangle crosses one
        IndexStacks(stacks);
        AddFilmConstraints(segs, removed, comp, CompAt, stacks);

        // ── triangulate each region ─────────────────────────────────────────────────────────────────────
        IndexStacks(stacks);
        HullProbeForSpike?.Invoke(_in.LayerIndex, _stackHulls.Select(h => h.Select(ToM).ToArray()).ToList());
        GridProbeForSpike?.Invoke(_in.LayerIndex, _in.GridX, _in.GridY, comp, _in.CellAt, _in.Veto);
        var regionTris = new List<(BandPt A, BandPt B, BandPt C)>[nComp];
        var snapAllowance = new double[nComp];   // BST-11: how much area the outline snap may have moved, µm²
        var failed = new bool[nComp];
        int failedRegions = 0;
        for (int c = 0; c < nComp; c++)
        {
            ctl?.TickStage();
            regionTris[c] = [];
            if (segs[c].Count == 0 && outlineSegs[c].Count == 0) continue;
            int cc = c;
            bool InDomain(BandPt p) => CompAt(p) == cc && InMetal(p) && !InAnyStack(p) && !InAnyBlock(p);
            try
            {
                var list = SplitAtCrossings(SplitAtVertices([.. segs[c], .. SnapOutline(segs[c], outlineSegs[c], out snapAllowance[c])]));
                // BST-13 — a near wall's far row stands in for the drawn edge: the sliver between them, at most its length
                // times its drift
                for (int si = 0; si < stacks.Count; si++)
                    if (stackComp[si] == c && stacks[si].Drift > 0)
                        snapAllowance[c] += (stacks[si].Hull[2] - stacks[si].Hull[3]).Len * stacks[si].Drift;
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
                // PCM-10 R-pcm10-1 — a whole grid face the region borders is never split by refinement: a split face leaves
                // the kept cell behind it a STRIP half (+1/A_strip against its rooftop's −1/A_cell), and a loop through that
                // cell carries a charge dipole, a 1/ω scalar residue (RESOLVED.md §PCM-10). A face recovery already split
                // (a vertex of the region on it) stays split.
                foreach (var (pa, pb, pr) in list)
                    if (!pr && IsWholeGridFace(pa, pb))
                        cdt.Protect(cdt.Insert(pa, input: true), cdt.Insert(pb, input: true));
                double MaxR(BandPt p) => Math.Min(GridSize(p), Field(p, TriangleC0ScaleForSpike).H) / Math.Sqrt(3);
                // R-pcm5b-9 — the length floor is a quarter of the LOCAL c₀ (the c₀ of the edge that sets the field
                // there), not of the finest edge anywhere on the level
                double Floor(BandPt p) => 0.25 * Field(p, TriangleC0ScaleForSpike).C0;
                try
                {
                    cdt.Refine(InDomain, MaxR, MinAngleDeg, Floor, (int)MaxInsertionsPerRegion);
                    cdt.ClassifySlivers(InDomain, QualityAngleDeg, Floor);
                }
                finally
                {
                    _trianglesExamined += cdt.TrianglesExamined; _constraintsExamined += cdt.ConstraintsExamined;
                    _encroachmentTests += cdt.EncroachmentTests; _insertions += cdt.Splits + cdt.Circumcentres;
                    _leftProtected += cdt.LeftProtected; _leftShort += cdt.LeftShort; _leftOutside += cdt.LeftOutside;
                    _declinedByFloor += cdt.DeclinedByFloor;
                    _sliversProtected += cdt.SliversAtProtectedFace; _sliversInput += cdt.SliversAtInputAngle;
                    _sliversFloor += cdt.SliversAtFloor; _sliversOther += cdt.SliversOther;
                }
                foreach (var (a, b, d) in cdt.LiveTriangles())
                {
                    if (BandTriangulation.IsSuper(a) || BandTriangulation.IsSuper(b) || BandTriangulation.IsSuper(d)) continue;
                    if (!InDomain((1.0 / 3) * (cdt.V[a] + cdt.V[b] + cdt.V[d]))) continue;
                    // A vertex a rounding error off a constrained edge leaves a triangle along that edge with no height: valid to the
                    // exact predicates, but its area does not survive the conversion to metres and a basis across it has none to
                    // divide by. The region goes back to the grid, as one whose vertex lands exactly on a constrained edge does.
                    BandPt pa = cdt.V[a], pb = cdt.V[b], pd = cdt.V[d];
                    double twice = Math.Abs((pb - pa).Cross(pd - pa));
                    double longest = Math.Max((pb - pa).Len, Math.Max((pd - pb).Len, (pa - pd).Len));
                    if (twice <= 1e-9 * longest * longest)
                        throw new InvalidOperationException(
                            $"a triangle with no height along ({pa.X:F6}, {pa.Y:F6})–({pd.X:F6}, {pd.Y:F6}) µm: a vertex lies a rounding error off a constrained edge");
                    regionTris[c].Add((pa, pb, pd));
                }
                RegionProbeForSpike?.Invoke(_in.LayerIndex, c, list.Select(x => (ToM(x.A), ToM(x.B), x.Protected)).ToList(),
                    outlineSegs[c].Select(x => (ToM(x.A), ToM(x.B))).ToList(),
                    regionTris[c].Select(x => (ToM(x.A), ToM(x.B), ToM(x.C))).ToList());
            }
            catch (InvalidOperationException ex)
            {
                if (DiagnosticForSpike is { } diag)
                {
                    diag($"failed region {c}: {ex.Message}");
                    var snapped = SnapOutline(segs[c], outlineSegs[c], out _);
                    foreach (var (src, l) in new[] { ("constraint", segs[c]), ("outline after snap", snapped) })
                        foreach (var (pa, pb, pr) in l.OrderBy(x => (x.B - x.A).Len).Take(4))
                            diag($"failed region {c}: {src} segment {(pb - pa).Len:G3} µm{(pr ? " (protected)" : "")} " +
                                 $"({pa.X:F6}, {pa.Y:F6})–({pb.X:F6}, {pb.Y:F6})");
                }
                failed[c] = true;
                failedRegions++;
                _failures.Add(ex.Message);
                regionTris[c] = [];
            }
        }
        void FallBack()
        {
            // a region that failed goes back to the grid whole, with whatever stacks and curved rows were in it
            for (int p = 0; p < removed.Length; p++) if (removed[p] && failed[comp[p]]) removed[p] = false;
            // a chain goes back whole when any of its stacks or joints is in a failed region
            var dropChains = new HashSet<int>();   // membership only
            for (int si = 0; si < stacks.Count; si++)
                if (stacks[si].Chain >= 0 && stackComp[si] >= 0 && failed[stackComp[si]]) dropChains.Add(stacks[si].Chain);
            foreach (var jt in _joints) if (jt.Component >= 0 && failed[jt.Component]) dropChains.Add(jt.Chain);
            var keep = new List<Stack>();
            var keepComp = new List<int>();
            for (int si = 0; si < stacks.Count; si++)
                if ((stackComp[si] < 0 || !failed[stackComp[si]]) && !dropChains.Contains(stacks[si].Chain))
                { keep.Add(stacks[si]); keepComp.Add(stackComp[si]); }
            stacks = keep; stackComp = [.. keepComp];
            _joints.RemoveAll(jt => dropChains.Contains(jt.Chain));
            _joints.RemoveAll(jt => !stacks.Contains(jt.Before) || !stacks.Contains(jt.After));   // BST-4: a film column
            IndexStacks(stacks);
            _blocks.RemoveAll(b => b.Component >= 0 && failed[b.Component]);
        }
        if (failedRegions > 0) FallBack();

        // ── to production elements and bases ────────────────────────────────────────────────────────────
        // BST-11 — then every region is validated (ValidateRegions); one that fails goes back to the grid as a failed
        // triangulation does, and the elements are built again. A region that passes is built exactly once.
        int layer = _in.LayerIndex;
        List<PlanarCell> elements;
        List<PlanarBandBasisSpec> bases;
        int nRects, traps, tris;
        while (true)
        {
            elements = new List<PlanarCell>();
            bases = new List<PlanarBandBasisSpec>();
            nRects = 0; traps = 0; tris = 0;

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

            foreach (var jt in _joints)
            {
                int ia = stacks.IndexOf(jt.Before), ib = stacks.IndexOf(jt.After);
                if (ia < 0 || ib < 0) continue;
                var (fan, lo, hi) = FanLines(jt.Lines, layer, elements, bases, jt.Sync);
                jt.Tris = fan; jt.FaceLo = lo; jt.FaceHi = hi;
                tris += fan.Count;
                var A = stacks[ia]; var B = stacks[ib];
                for (int j = 0; j < A.Rows; j++)
                {
                    bases.Add(new(stackIds[ia][(A.Along - 1) * A.Rows + j], -1, lo[j], ToM(SP(A, A.Along, j)), ToM(SP(A, A.Along, j + 1))));
                    bases.Add(new(hi[j], -1, stackIds[ib][j], ToM(SP(B, 0, j)), ToM(SP(B, 0, j + 1))));
                }
            }

            foreach (var blk in _blocks)
            {
                int rows = blk.Radii.Length - 1;
                blk.FaceLo = new int[blk.N, rows]; blk.FaceHi = new int[blk.N, rows];
                blk.Tris = new List<(BandPt[] Pts, int Id)>[blk.N];
                for (int k = blk.Lo; k <= blk.Hi; k++)
                {
                    if (k == blk.Lo || k == blk.Hi) { tris += FanColumn(blk, k, layer, elements, bases); continue; }
                    for (int j = 0; j < rows; j++)
                    {
                        BandPt a0 = blk.P(k, j), a1 = blk.P(k, j + 1), b1 = blk.P(k + 1, j + 1), b0 = blk.P(k + 1, j);
                        blk.FaceLo[k, j] = blk.FaceHi[k, j] = elements.Count;
                        elements.Add(Element(layer, new PlanarElementShape(PlanarElementKind.CurvedRowTrapezoid,
                            Ccw([ToM(a0), ToM(a1), ToM(b1), ToM(b0)]), blk.CM)));
                        traps++;
                    }
                }
                for (int k = blk.Lo; k < blk.Hi; k++)
                    for (int j = 0; j < rows; j++)
                        bases.Add(new(blk.FaceHi[k, j], -1, blk.FaceLo[k + 1, j], ToM(blk.P(k + 1, j)), ToM(blk.P(k + 1, j + 1))));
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

            var refused = ValidateRegions(elements, bases, removed, comp, nComp, failed, snapAllowance);
            if (refused.Count == 0) break;
            foreach (var (c, why) in refused)
            {
                failed[c] = true;
                failedRegions++;
                _failures.Add(why);
                regionTris[c] = [];
            }
            FallBack();
        }

        OriginProbeForSpike?.Invoke(_in.LayerIndex, Origins(elements, stacks, comp, nComp));
        return new PlanarBandLevel
        {
            Removed = removed, Elements = elements, Bases = bases,
            ObliqueEdges = oblique.Count, RotatedRectangles = nRects, Trapezoids = traps, Triangles = tris,
            Stacks = stacks.Count, WallToWall = wallToWall, ArcPairs = _blocks.Count, CutBacks = cutBacks,
            FailedRegions = failedRegions, Failures = _failures,
            TrianglesExamined = _trianglesExamined, ConstraintsExamined = _constraintsExamined,
            EncroachmentTests = _encroachmentTests, RefinementInsertions = _insertions,
            LeftProtected = _leftProtected, LeftShort = _leftShort, LeftOutside = _leftOutside, DeclinedByFloor = _declinedByFloor,
            SliversAtProtectedFace = _sliversProtected, SliversAtInputAngle = _sliversInput, SliversAtFloor = _sliversFloor,
            SliversOther = _sliversOther,
        };
    }

    /// <summary>
    /// Gives the band every kept cell whose side the band's metal meets over only part of. The cell's rooftop there stands on a strip
    /// and the one across it on the whole, so the strip's current cannot cross without charging the rest of the cell; one cell across
    /// a line, that is a series capacitor (RESOLVED.md, "Strips that add up"). Triangles pass it. A cell the band may not take stays.
    /// </summary>
    private void TakePartFaces(bool[] removed)
    {
        const double off = 1e-3;                                // µm into the band's side of the face
        var near = new List<int>();
        var look = new Queue<int>(Enumerable.Range(0, removed.Length).Where(p => removed[p]));
        while (look.Count > 0)
        {
            int p = look.Dequeue(), ix = p % _nx, iy = p / _nx;
            foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
            {
                int kx = ix + dx, ky = iy + dy, k = ky * _nx + kx;
                if (kx < 0 || kx >= _nx || ky < 0 || ky >= _ny || removed[k] || _in.CellAt[k] < 0 || _in.Veto[k]) continue;
                double at = dx != 0 ? _gx[Math.Max(ix, kx)] - off * dx : _gy[Math.Max(iy, ky)] - off * dy;
                var (lo, hi) = dx != 0 ? (_gy[iy], _gy[iy + 1]) : (_gx[ix], _gx[ix + 1]);
                if (!CrossesInside(dx != 0, at, lo + off, hi - off)) continue;
                removed[k] = true;
                look.Enqueue(k);
            }
        }

        // an outline edge crossing the line x = at (or y = at) between two ends
        bool CrossesInside(bool vertical, double at, double lo, double hi)
        {
            if (vertical) _edgeBins!.Collect(at, lo, at, hi, near); else _edgeBins!.Collect(lo, at, hi, at, near);
            foreach (int e in near)
            {
                if (_interior[e]) continue;
                var (a, b, _, _) = _edges[e];
                var (a0, a1, b0, b1) = vertical ? (a.X, a.Y, b.X, b.Y) : (a.Y, a.X, b.Y, b.X);
                if (a0 <= at == b0 <= at) continue;
                double y = a1 + (b1 - a1) * (at - a0) / (b0 - a0);
                if (y > lo && y < hi) return true;
            }
            return false;
        }
    }

    // ── the spatial indices (R-pcm5b-2) ──────────────────────────────────────────────────────────────────
    private BandBins EdgeBins(IEnumerable<int> edges)
    {
        var list = edges.ToList();
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        foreach (var r in _rings)
            foreach (var p in r) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
        var bins = new BandBins(x0, y0, x1, y1, Math.Max(16, list.Count));
        foreach (int e in list)
        {
            var (a, b, _, _) = _edges[e];
            bins.Add(e, Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }
        return bins;
    }

    private void IndexStacks(List<Stack> stacks)
    {
        // the stacks' hulls, then both halves of every chain joint: the domain test excludes them all
        _stackHulls = stacks.Select(st => st.Hull).Concat(_joints.SelectMany(jt => jt.Hulls)).ToList();
        _hullJoint = [.. _joints.SelectMany((jt, k) => jt.Hulls.Select(_ => k))];
        _stackBins = null;
        if (_stackHulls.Count == 0) return;
        double x0 = _stackHulls.Min(h => h.Min(p => p.X)), y0 = _stackHulls.Min(h => h.Min(p => p.Y));
        double x1 = _stackHulls.Max(h => h.Max(p => p.X)), y1 = _stackHulls.Max(h => h.Max(p => p.Y));
        _stackBins = new BandBins(x0, y0, x1, y1, Math.Max(16, _stackHulls.Count));
        for (int i = 0; i < _stackHulls.Count; i++)
        {
            var h = _stackHulls[i];
            _stackBins.Add(i, h.Min(p => p.X), h.Min(p => p.Y), h.Max(p => p.X), h.Max(p => p.Y));
        }
    }

    private bool InAnyStack(BandPt p)
    {
        if (_stackBins is null) return false;
        _stackBins.Collect(p.X, p.Y, p.X, p.Y, _q2);
        foreach (int i in _q2) if (InConvex(_stackHulls[i], p)) return true;
        // BST-11 — a chain joint is several hulls sharing edges, and a strict test puts a point ON a shared edge in neither:
        // a triangle on the joint's side of a mitred inner line, symmetric about the mitre, has its centroid exactly there
        if (!DomainFixesOffForTest)
            foreach (int i in _q2)
                if (i >= _stackHulls.Count - _hullJoint.Length && InConvexClosed(_stackHulls[i], p)) return true;
        return false;
    }

    /// <summary>Inside or within 1e-9 µm of a convex counter-clockwise polygon (BST-11).</summary>
    private static bool InConvexClosed(BandPt[] h, BandPt p)
    {
        for (int i = 0; i < h.Length; i++)
        {
            BandPt e = h[(i + 1) % h.Length] - h[i];
            if (e.Cross(p - h[i]) < -1e-9 * e.Len) return false;
        }
        return true;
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

    /// <summary>The depth of an edge's fan rows read off its strip (the last fan line inside half the width, or the
    /// first row when there is no fan) and the strip's bulk row.</summary>
    private static (double Depth, double Bulk) RowsDepth(double[] ys, double w)
    {
        double bulk = 0;
        for (int k = 1; k < ys.Length; k++) bulk = Math.Max(bulk, ys[k] - ys[k - 1]);
        int k0 = 0;
        while (k0 + 1 < ys.Length && ys[k0 + 1] - ys[k0] < 0.99 * bulk && ys[k0 + 1] <= 0.5 * w + 1e-9) k0++;
        if (k0 == 0) k0 = 1;
        return (ys[k0], bulk);
    }

    /// <summary>A ring's extent across the line a → b (the attractor rule's "extent across it").</summary>
    private double RingExtentAcross(int ring, BandPt a, BandPt b)
    {
        BandPt n = (b - a).Unit.Left;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var p in _rings[ring]) { double d = (p - a).Dot(n); lo = Math.Min(lo, d); hi = Math.Max(hi, d); }
        return hi - lo;
    }

    /// <summary>
    /// R-pcm5b-7 — chain stacks. A maximal run of two or more consecutive banded oblique edges of one ring, turning by under
    /// <see cref="ChainMaxTurnDeg"/> at every joint (none of them wall to wall or a curved row's), takes ONE row set — its
    /// narrowest edge's fan rows, cut to what fits half that width — and gets a stack of rotated rectangles along each
    /// chord and a fanned <see cref="Joint"/> column at each joint, so the edge's rows run unbroken along a flattened
    /// curve instead of stopping a row depth short of every vertex. A chain any part of which a veto would take, or that
    /// collides with anything, is left to the per-edge stacks.
    /// </summary>
    private void BuildChains(Dictionary<int, (double W, int Opp, double[] Ys, double D, double Bulk, double Pitch, double C0)> info,
                             HashSet<int> blockEdge, HashSet<int> used, List<Stack> stacks, bool[] removed,
                             Dictionary<int, (double T0, double T1)> chainCover)
    {
        double sinMax = Math.Sin(ChainMaxTurnDeg * Math.PI / 180);
        bool Candidate(int e) => info.TryGetValue(e, out var inf) && !blockEdge.Contains(e) && !used.Contains(e)
                                 && !(inf.Opp >= 0 && info.ContainsKey(inf.Opp) && AntiParallel(e, inf.Opp));
        int chainId = 0;
        for (int r = 0; r < _rings.Count; r++)
        {
            int m = _rings[r].Length, e0 = EdgeIndex(r, 0);
            bool Linked(int i)    // edge i and edge i + 1 of this ring form a gentle joint
            {
                int a = e0 + i, b = e0 + (i + 1) % m;
                if (!Candidate(a) || !Candidate(b)) return false;
                BandPt u = _edges[a].B - _edges[a].A, w = _edges[b].B - _edges[b].A;
                return Math.Abs(u.Cross(w)) < sinMax * u.Len * w.Len && u.Dot(w) > 0;
            }
            var link = new bool[m];
            for (int i = 0; i < m; i++) link[i] = Linked(i);
            int start = Array.IndexOf(link, false);
            if (start < 0) continue;                       // a closed loop of gentle chords: left to the per-edge stacks
            for (int step = 1; step <= m;)
            {
                int i = (start + step) % m;
                if (!link[i]) { step++; continue; }
                var run = new List<int> { e0 + i };
                int k = i;
                while (link[k % m]) { run.Add(e0 + (k + 1) % m); k++; step++; }
                step++;
                // a chain that does not fit is the per-edge pass's again; nothing was taken
                if (TryChain(run, chainId, info, stacks, removed, chainCover, out int from, out int to))
                {
                    for (int q = from; q <= to; q++) used.Add(run[q]);
                    chainId++;
                }
            }
        }
    }

    private bool TryChain(List<int> run, int chainId,
                          Dictionary<int, (double W, int Opp, double[] Ys, double D, double Bulk, double Pitch, double C0)> info,
                          List<Stack> stacks, bool[] removed, Dictionary<int, (double T0, double T1)> chainCover,
                          out int from, out int to)
    {
        from = to = -1;
        // one row SET: the narrowest edge's fan rows, no deeper than half that width less a quarter bulk, and each chord
        // takes them scaled by its own width over the narrowest — an edge row is a fixed fraction of the metal, so a
        // taper's wide end does not carry its narrow end's edge row (0.14 µm along a 72 µm flank otherwise)
        int narrow = run.OrderBy(e => info[e].W).ThenBy(e => e).First();
        var ni = info[narrow];
        var baseRows = ni.Ys.Where(y => y <= ni.D + 1e-9 && y <= 0.5 * ni.W - 0.25 * ni.Bulk).ToArray();
        if (baseRows.Length < 2) return false;
        // BST-12 — a post's outline along the chain is a row line at its offset on every chord
        var postAt = ChainPostOffset(run, baseRows[0], baseRows[^1]);
        int postRow = -1;
        if (postAt is { } po)
        {
            baseRows = WithRows(baseRows, [po]);
            postRow = Array.FindIndex(baseRows, y => Math.Abs(y - po) < 1e-9);
        }
        int n = run.Count, nR = baseRows.Length - 1;
        var rowsOf = run.Select(e => baseRows.Select(y => y * info[e].W / ni.W).ToArray()).ToArray();
        if (postRow > 0)
            foreach (var r in rowsOf)
            {
                r[postRow] = postAt!.Value;
                if (!(r[postRow] > r[postRow - 1] && r[postRow] < r[postRow + 1])) return false;
            }
        double Depth(int i) => rowsOf[i][^1];
        double Thickest(int i) { double t = 0; for (int j = 1; j <= nR; j++) t = Math.Max(t, rowsOf[i][j] - rowsOf[i][j - 1]); return t; }
        BandPt Dir(int i) => (_edges[run[i]].B - _edges[run[i]].A).Unit;
        double Len(int i) => (_edges[run[i]].B - _edges[run[i]].A).Len;
        double Turn(int v) { BandPt u = Dir(v - 1), w = Dir(v); return Math.Abs(Math.Atan2(u.Cross(w), u.Dot(w))); }

        // a chord carries a stack when what its joints leave of it is long enough; the rest are crossed by joint columns
        double Gap(int v, int side) =>   // how far a stack on chord (v − 1 + side) keeps from the joint vertex v
            Math.Max(0.5 * Thickest(v - 1 + side), 2 * Math.Max(Depth(v - 1), Depth(v)) * Math.Tan(0.5 * Turn(v)) + 1e-3 * Depth(v - 1 + side));
        var stacked = new bool[n];
        for (int i = 0; i < n; i++)
        {
            double us = i == 0 ? TrimAt(run[i], atStart: true, Depth(i)) : Gap(i, 1);
            double ue = Len(i) - (i == n - 1 ? TrimAt(run[i], atStart: false, Depth(i)) : Gap(i + 1, 0));
            stacked[i] = ue - us > 0.1 * Thickest(i);
        }
        // The outermost chords that carry a stack end the chain, so they are cut back by TrimAt, not by a joint's gap. A chord
        // whose neighbours beyond were too short was measured with the gap: with the trim it can be left with no length, and
        // its stack would run backwards over the joint beside it and take the whole region down. Ask again with the trim.
        int first, last;
        while (true)
        {
            first = Array.IndexOf(stacked, true); last = Array.LastIndexOf(stacked, true);
            if (first < 0 || first == last) return false;   // the chords outside first … last stay the per-edge pass's
            double Left(int i) => Len(i) - (i == first ? TrimAt(run[i], atStart: true, Depth(i)) : Gap(i, 1))
                                         - (i == last ? TrimAt(run[i], atStart: false, Depth(i)) : Gap(i + 1, 0));
            if (!(Left(first) > 0.1 * Thickest(first))) stacked[first] = false;
            else if (!(Left(last) > 0.1 * Thickest(last))) stacked[last] = false;
            else break;
        }

        var parts = new List<(int I, double Us, double Ue, BandPt[,] Pts, int Along, BandPt[] Hull)>();
        var take = new List<int>();
        for (int i = first; i <= last; i++)
        {
            if (!stacked[i]) continue;
            int e = run[i];
            double len = Len(i);
            double us = i == first ? TrimAt(e, atStart: true, Depth(i)) : Gap(i, 1);
            double ue = len - (i == last ? TrimAt(e, atStart: false, Depth(i)) : Gap(i + 1, 0));
            int along = Math.Max(1, (int)Math.Round((ue - us) / info[e].Pitch));
            var rows = rowsOf[i];
            var pts = new BandPt[along + 1, nR + 1];
            for (int a2 = 0; a2 <= along; a2++)
            {
                double u = us + (ue - us) * a2 / along;
                for (int j = 0; j <= nR; j++) pts[a2, j] = OnEdge(e, u / len, rows[j]);
            }
            var hull = new[] { pts[0, 0], pts[along, 0], pts[along, nR], pts[0, nR] };
            if (StackCollides(hull, e, -1, stacks)) return false;
            var under = PositionsUnder(hull, 0.25 * info[e].Bulk);
            if (under.Any(p => _in.Veto[p])) return false;
            take.AddRange(under);
            parts.Add((i, us, ue, pts, along, hull));
        }

        // a joint column between consecutive stacked chords A and B: row line j from A's last cut through the mitre point
        // of every vertex between them (at the mean of the two chords' row-j depths) to B's first cut
        var joints = new List<(BandPt[][] Raw, List<BandPt[]> Hulls, double[] Thick)>();
        for (int k = 1; k < parts.Count; k++)
        {
            var A = parts[k - 1]; var B = parts[k];
            var raw = new BandPt[nR + 1][];
            for (int j = 0; j <= nR; j++)
            {
                var line = new List<BandPt> { A.Pts[A.Along, j] };
                for (int v = A.I + 1; v <= B.I; v++)
                {
                    BandPt V = _edges[run[v]].A;
                    if (j == 0) { line.Add(V); continue; }
                    BandPt nA = Dir(v - 1).Left, nB = Dir(v).Left, bis = (nA + nB).Unit;
                    line.Add(V + (0.5 * (rowsOf[v - 1][j] + rowsOf[v][j]) / bis.Dot(nA)) * bis);
                }
                line.Add(B.Pts[0, j]);
                raw[j] = [.. line];
            }
            // every segment of every row line runs forward, or the mitres crossed on a short, turning chord
            for (int j = 0; j <= nR; j++)
                for (int q = 0; q + 1 < raw[j].Length; q++)
                {
                    int chord = Math.Min(B.I, A.I + q);
                    if (!((raw[j][q + 1] - raw[j][q]).Dot(Dir(chord)) > 0)) return false;
                }
            var hulls = new List<BandPt[]>();
            for (int q = 0; q + 1 < raw[0].Length; q++)
                hulls.Add(OrientCcw([raw[0][q], raw[0][q + 1], raw[nR][q + 1], raw[nR][q]]));
            foreach (var h in hulls)
            {
                var near = PositionsNear(h, 0.25 * info[run[B.I]].Bulk);
                if (near.Any(p => _in.Veto[p])) return false;
                take.AddRange(near);
            }
            var thick = new double[nR];
            for (int j = 0; j < nR; j++)
            {
                thick[j] = double.PositiveInfinity;
                for (int c = A.I; c <= B.I; c++) thick[j] = Math.Min(thick[j], rowsOf[c][j + 1] - rowsOf[c][j]);
            }
            joints.Add((raw, hulls, thick));
        }

        // it fits: the stacks, the joints, the cover and the grid positions it takes
        var made = new List<Stack>();
        for (int k = 0; k < parts.Count; k++)
        {
            var (i, us, ue, pts, along, hull) = parts[k];
            int e = run[i];
            var rects = new List<BandPt[]>();
            for (int a2 = 0; a2 < along; a2++)
                for (int j = 0; j < nR; j++)
                    rects.Add([pts[a2, j], pts[a2 + 1, j], pts[a2 + 1, j + 1], pts[a2, j + 1]]);
            var st = new Stack([.. rects], along, nR, e, -1, hull, stacks.Count)
                { OpenStart = k > 0, OpenEnd = k < parts.Count - 1, Chain = chainId };
            stacks.Add(st);
            made.Add(st);
        }
        for (int i = first; i <= last; i++)
        {
            double len = Len(i);
            var part = parts.FirstOrDefault(pp => pp.I == i);
            chainCover[run[i]] = (i == first ? part.Us / len : 0, i == last ? part.Ue / len : 1);
        }
        for (int k = 0; k < joints.Count; k++)
            _joints.Add(new Joint
            {
                Lines = DivideLines(joints[k].Raw, joints[k].Thick), Before = made[k], After = made[k + 1],
                Hulls = joints[k].Hulls, Chain = chainId,
            });
        foreach (int p in take) removed[p] = true;
        _chainEdges[chainId] = run.GetRange(first, last - first + 1);
        (from, to) = (first, last);
        return true;
    }

    /// <summary>R-pcm5b-7 — how sharply a chain's vertex may turn and still be re-flattened.</summary>
    public const double ChainMaxTurnDeg = 20;

    /// <summary>R-pcm5b-7 — how far a re-flattened chain may sag from the drawn one, as a fraction of the metal's local
    /// width. 5 % (a curved row's own bound) moved 4.5 % of a radial stub's area; 1 % moves 0.08–0.3 % on the tapers.</summary>
    public const double ChainSagOverWidth = 0.01;

    /// <summary>R-pcm5b-7 — and as a fraction of the chain's own smallest radius of curvature, so a tight arc with no
    /// concentric partner (a radial stub's, whose "width" is its whole radius) keeps its drawn chords while a nearly
    /// straight flank merges freely.</summary>
    public const double ChainSagOverRadius = 1e-3;

    /// <summary>
    /// R-pcm5b-7 — a non-circular curve flattened finely (a taper's flank) is a chain of oblique chords, each shorter than
    /// the trims a stack needs at its two joints, so none earns rows and the whole flank is triangles at its fan's first
    /// row. Each maximal run of oblique chords turning by less than <see cref="ChainMaxTurnDeg"/> at every vertex is
    /// re-flattened (Douglas–Peucker) so no drawn vertex lies further than <see cref="ChainSagOverWidth"/> of the local
    /// width from the new chords; the chords that come out are long enough for stacks, with triangles at their joints.
    /// Circular arc runs (curved rows' business), real corners and every vertex of an axis-parallel edge are kept, and
    /// so is every vertex of a ring with no corner at all. The vertices kept are drawn ones, so their exact metres stay.
    /// </summary>
    private void ReflattenChains()
    {
        _edges.Clear();
        for (int r = 0; r < _rings.Count; r++)
            for (int i = 0; i < _rings[r].Length; i++)
                _edges.Add((_rings[r][i], _rings[r][(i + 1) % _rings[r].Length], r, i));
        if (_edges.Count == 0) return;
        _interior = new bool[_edges.Count];      // only ever shortens a width, which only tightens the bound
        _edgeBins = EdgeBins(Enumerable.Range(0, _edges.Count));
        double sinMax = Math.Sin(ChainMaxTurnDeg * Math.PI / 180);
        int eBase = 0;
        for (int r = 0; r < _rings.Count; r++)
        {
            var ring = _rings[r];
            int m = ring.Length;
            var width = new double[m];
            for (int i = 0; i < m; i++)
            {
                var (a, b, _, _) = _edges[eBase + i];
                width[i] = IsOblique(a, b) ? RayWidth(0.5 * (a + b), (b - a).Unit.Left, eBase + i).W : double.NaN;
            }
            var keep = new bool[m];
            // a curved row's runs are re-flattened already, and their indices are the blocks'
            foreach (var blk in _blocks)
            {
                if (blk.OuterRing == r) for (int k = 0; k <= blk.N; k++) keep[(blk.OuterStart + k) % m] = true;
                if (blk.InnerRing == r) for (int k = 0; k <= blk.N; k++) keep[(blk.InnerStart + k) % m] = true;
            }
            for (int v = 0; v < m; v++)
            {
                int ip = (v - 1 + m) % m;
                BandPt u = ring[v] - ring[ip], w = ring[(v + 1) % m] - ring[v];
                bool gentle = Math.Abs(u.Cross(w)) < sinMax * u.Len * w.Len && u.Dot(w) > 0;
                if (!gentle || !double.IsFinite(width[ip]) || !double.IsFinite(width[v])) keep[v] = true;
            }
            int first = Array.IndexOf(keep, true);
            if (first < 0) { eBase += m; continue; }
            var outPts = new List<BandPt>();
            int at = first;
            do
            {
                int next = (at + 1) % m;
                while (!keep[next]) next = (next + 1) % m;
                outPts.Add(ring[at]);
                // the span at … next, its inner vertices removable: Douglas–Peucker to the span's own bound
                int len = (next - at + m) % m;
                if (len == 0) len = m;
                if (len > 1)
                {
                    double wMin = double.PositiveInfinity, rMin = double.PositiveInfinity;
                    for (int k = 0; k < len; k++) wMin = Math.Min(wMin, width[(at + k) % m]);
                    for (int k = 1; k < len; k++)
                    {
                        BandPt p0 = ring[(at + k - 1) % m], p1 = ring[(at + k) % m], p2 = ring[(at + k + 1) % m];
                        BandPt u = p1 - p0, w = p2 - p1;
                        double turn = Math.Abs(Math.Atan2(u.Cross(w), u.Dot(w)));
                        if (turn > 0) rMin = Math.Min(rMin, 0.5 * (u.Len + w.Len) / turn);
                    }
                    double eps = Math.Min(ChainSagOverWidth * wMin, ChainSagOverRadius * rMin);
                    var take = new bool[len + 1];
                    take[0] = take[len] = true;
                    var stack = new Stack<(int Lo, int Hi)>();
                    stack.Push((0, len));
                    while (stack.Count > 0)
                    {
                        var (lo, hi) = stack.Pop();
                        if (hi - lo < 2) continue;
                        BandPt pa = ring[(at + lo) % m], pb = ring[(at + hi) % m];
                        int far = -1; double dFar = eps;
                        for (int k = lo + 1; k < hi; k++)
                        {
                            double d = SegPointDist(pa, pb, ring[(at + k) % m]);
                            if (d > dFar) { dFar = d; far = k; }
                        }
                        if (far < 0) continue;
                        take[far] = true;
                        stack.Push((lo, far)); stack.Push((far, hi));
                    }
                    // a merged chord the veto would cut back is split — the veto cuts back a whole edge, and a long one
                    // would take much more of the curve with it than the drawn chords did. The question is the per-edge
                    // pass's own: any vetoed cell within the chord's rows' depth and a quarter bulk pitch.
                    // a flattened curve is ONE conductor edge to the edge-attractor rule, which reads length: every chord of
                    // the chain is judged by the chain's whole drawn length, so a taper's flank earns the fan a long
                    // Manhattan edge in its place would (its own chords, 3 % of the width apart in angle, never would)
                    double chainLen = 0;
                    for (int k = 0; k < len; k++) chainLen += (ring[(at + k + 1) % m] - ring[(at + k) % m]).Len;
                    var pieces = new Stack<(int K0, int K1)>();
                    for (int k0 = 0; k0 < len;)
                    {
                        int k1 = k0 + 1;
                        while (!take[k1]) k1++;
                        pieces.Push((k0, k1));
                        k0 = k1;
                    }
                    while (pieces.Count > 0)
                    {
                        var (k0, k1) = pieces.Pop();
                        if (k1 - k0 > 1)
                        {
                            BandPt pa = ring[(at + k0) % m], pb = ring[(at + k1) % m];
                            double wk = double.PositiveInfinity;
                            for (int k = k0; k < k1; k++) wk = Math.Min(wk, width[(at + k) % m]);
                            var (ys, _) = _in.Strip(Math.Max((pb - pa).Len, chainLen), wk, chainLen >= AttractorFractionOfExtent * RingExtentAcross(r, pa, pb) && !NoEdgeFanForSpike && !PostLevel);
                            if (ys.Length >= 2)
                            {
                                var (dep, bulk) = RowsDepth(ys, wk);
                                // split it where the drawn chain is halved and ask each half again, so only the part
                                // next to the veto keeps its drawn vertices
                                if (PositionsNear(pa, pb, dep + 0.25 * bulk).Any(q => _in.Veto[q]))
                                {
                                    int mid = (k0 + k1) / 2;
                                    take[mid] = true;
                                    pieces.Push((mid, k1)); pieces.Push((k0, mid));
                                }
                            }
                        }
                    }
                    for (int k = 0; k < len; k++) if (take[k]) _chainLength[ring[(at + k) % m]] = chainLen;
                    for (int k = 1; k < len; k++) if (take[k]) outPts.Add(ring[(at + k) % m]);
                }
                at = next;
            } while (at != first);
            // the blocks on this ring start where their first vertex now is
            if (outPts.Count != m)
            {
                var newIndex = new Dictionary<BandPt, int>();   // lookups only
                for (int i = 0; i < outPts.Count; i++) newIndex.TryAdd(outPts[i], i);
                foreach (var blk in _blocks)
                {
                    if (blk.OuterRing == r) blk.OuterStart = newIndex[ring[blk.OuterStart]];
                    if (blk.InnerRing == r) blk.InnerStart = newIndex[ring[blk.InnerStart]];
                }
            }
            _rings[r] = [.. outPts];
            eBase += m;
        }
        _edges.Clear();
        _edgeBins = null;
        _interior = [];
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

        // 1. the pieces (R-pcm5b-6): every outer (counter-clockwise) run and inner (clockwise) run about one centre,
        // matched over the angular range BOTH cover, so an outer edge broken by stubs pairs each of its pieces with its
        // share of the inner edge. Inner candidates nearest first; a range of a run is claimed by one piece at most.
        var pieces = new List<(int O, int I, double Lo, double Phi, double Ri, double Ro)>();
        var claimed = new List<(double Lo, double Phi)>[runs.Count];
        for (int r = 0; r < runs.Count; r++) claimed[r] = [];
        static bool Overlaps(List<(double Lo, double Phi)> cl, double lo, double phi)
        {
            foreach (var (l, p) in cl)
                if (Wrap(lo - l) < p - 1e-12 || Wrap(l - lo) < phi - 1e-12) return true;
            return false;
        }
        for (int o = 0; o < runs.Count; o++)
        {
            var O = runs[o];
            if (!O.Ccw) continue;
            double tolC = 0.02 + 1e-4 * O.R, tolA = 1e-4 + 0.01 / O.R;
            double oPhi = Wrap(O.A1 - O.A0);
            var cands = Enumerable.Range(0, runs.Count)
                .Where(i => !runs[i].Ccw && (runs[i].C - O.C).Len <= tolC && runs[i].R < O.R)
                .OrderByDescending(i => runs[i].R).ThenBy(i => i).ToList();
            foreach (int i in cands)
            {
                var I = runs[i];
                double iPhi = Wrap(I.A0 - I.A1);
                // I spans [d, d + iPhi] in O's own frame (O spans [0, oPhi]); try it either side of 2π
                double d0 = Wrap(I.A1 - O.A0);
                foreach (double d in new[] { d0, d0 - 2 * Math.PI })
                {
                    double lo = Math.Max(0, d), hi = Math.Min(oPhi, d + iPhi);
                    if (Math.Abs(lo) < tolA) lo = 0;
                    if (Math.Abs(hi - oPhi) < tolA) hi = oPhi;
                    if (Math.Abs(lo - d) < tolA) lo = Math.Max(0, d);
                    if (Math.Abs(hi - (d + iPhi)) < tolA) hi = Math.Min(oPhi, d + iPhi);
                    double phi = hi - lo;
                    double step = Math.Max(oPhi / O.Edges, iPhi / I.Edges);
                    if (!(phi >= 2 * step - 1e-12)) continue;
                    double loAbs = O.A0 + lo;
                    if (Overlaps(claimed[o], loAbs, phi) || Overlaps(claimed[i], loAbs, phi)) continue;
                    double ro = MeanRadius(O, O.C), ri = MeanRadius(I, O.C);
                    if (!(ro > ri) || !MetalBetween(O.C, ri, ro * Math.Cos(0.5 * oPhi / O.Edges), loAbs, phi)) continue;
                    pieces.Add((o, i, loAbs, phi, ri, ro));
                    claimed[o].Add((loAbs, phi)); claimed[i].Add((loAbs, phi));
                }
            }
        }
        if (pieces.Count == 0) return;

        // 2. each piece's two radial lines cut both runs: at a vertex when one lies on the line, otherwise at a computed
        // point on the drawn chord the line crosses
        var cuts = new List<(int Ring, int Chord, double T, BandPt P)>();
        BandPt? CutAt(ArcRun run, double theta)
        {
            var ring = _rings[run.Ring];
            int m = ring.Length;
            double tolA = 1e-4 + 0.01 / run.R;
            BandPt dir = new(Math.Cos(theta), Math.Sin(theta));
            for (int j = 0; j <= run.Edges; j++)
            {
                BandPt v = ring[(run.Start + j) % m];
                if (AngleDiff(Math.Atan2(v.Y - run.C.Y, v.X - run.C.X), theta) < tolA) return v;
            }
            for (int j = 0; j < run.Edges; j++)
            {
                int k = (run.Start + j) % m;
                BandPt a = ring[k], b = ring[(k + 1) % m];
                // the ray from the centre along dir meets a + t (b − a)
                BandPt ab = b - a, ca = a - run.C;
                double den = ab.Cross(dir);
                if (Math.Abs(den) < 1e-15) continue;
                double t = dir.Cross(ca) / den;            // ca + t·ab = s·dir  ⇒  t = (dir × ca)/(ab × dir)
                double sAlong = (ca + t * ab).Dot(dir);
                if (t > 0 && t < 1 && sAlong > 0)
                {
                    // within a quarter chord of a drawn vertex the cut takes that vertex (it moves onto the cut line when
                    // the run is re-flattened): a sliver of chord beside the cut would make a sliver triangle
                    if (t < 0.25) return a;
                    if (t > 0.75) return b;
                    BandPt q = a + t * ab;
                    cuts.Add((run.Ring, k, t, q));
                    return q;
                }
            }
            return null;                                   // the line misses the run: the piece is dropped below
        }
        var ends = new List<(BandPt OLo, BandPt OHi, BandPt ILo, BandPt IHi)?>();
        foreach (var (o, i, lo, phi, _, _) in pieces)
            ends.Add(CutAt(runs[o], lo) is { } a && CutAt(runs[o], lo + phi) is { } b && CutAt(runs[i], lo) is { } c && CutAt(runs[i], lo + phi) is { } d
                ? (a, b, c, d) : null);
        foreach (var g in cuts.GroupBy(c => c.Ring).OrderBy(g => g.Key))
        {
            var ring = _rings[g.Key];
            var byChord = g.GroupBy(c => c.Chord).ToDictionary(x => x.Key, x => x.OrderBy(c => c.T).Select(c => c.P).Distinct().ToList());
            var outPts = new List<BandPt>(ring.Length + g.Count());
            for (int k = 0; k < ring.Length; k++)
            {
                outPts.Add(ring[k]);
                if (byChord.TryGetValue(k, out var ins)) outPts.AddRange(ins);
            }
            _rings[g.Key] = [.. outPts];
        }

        // 3. each piece as an outer and an inner run on the cut rings, re-flattened at one step
        var replace = new List<(int Ring, int Start, int Edges, BandPt[] Pts)>();
        for (int pi = 0; pi < pieces.Count; pi++)
        {
            // the radii were measured before the cuts moved the rings' indices
            var (o, i, lo, phi, ri, ro) = pieces[pi];
            if (ends[pi] is not { } piece) continue;
            var (oLo, oHi, iLo, iHi) = piece;
            var O0 = runs[o]; var I0 = runs[i];
            var oRing = _rings[O0.Ring]; var iRing = _rings[I0.Ring];
            int os = Array.IndexOf(oRing, oLo), oe = Array.IndexOf(oRing, oHi);
            int ist = Array.IndexOf(iRing, iHi), ie = Array.IndexOf(iRing, iLo);
            if (os < 0 || oe < 0 || ist < 0 || ie < 0) continue;
            var O = O0 with { Start = os, Edges = (oe - os + oRing.Length) % oRing.Length, A0 = lo, A1 = lo + phi };
            var I = I0 with { Start = ist, Edges = (ie - ist + iRing.Length) % iRing.Length, A0 = lo + phi, A1 = lo };
            if (O.Edges < 1 || I.Edges < 1) continue;
            int n = Math.Min(4096, Math.Max(2, Math.Max(O.Edges, I.Edges)));
            MakeBlock(O, I, O0.C, ri, ro, phi, n, replace);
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
        var (ys, xs) = _in.Strip(0.5 * (ri + ro) * phi, ro - ri, !NoEdgeFanForSpike);
        if (ys.Length < 2 || xs.Length < 2) return;
        ys = WithPostRadii(cU, ri, ro, a0, phi, ys, out var post);   // BST-12 — the post's radii are row lines
        // ONE angular step for both edges. The columns are the ones a straight line as long as the arc's centre line
        // gets (its pitch along), but never so coarse that a chord of the outer edge sags by more than half the first
        // row or 5 % of the width, and never finer than the drawn flattening.
        double sagMax = CurvedRowSagWidthOnlyForSpike ? 0.05 * (ro - ri) : Math.Min(0.5 * (ys[1] - ys[0]), 0.05 * (ro - ri));
        int nPitch = (int)Math.Ceiling(0.5 * (ri + ro) * phi / (MaxStep(xs) * AlongPitchScaleForSpike));
        double sagStep = 2 * Math.Acos(Math.Clamp(1 - sagMax / ro, -1, 1));
        int nSag = sagStep > 0 ? (int)Math.Ceiling(phi / sagStep) : n;
        int nRule = Math.Max(2, Math.Max(nPitch, nSag));
        n = Math.Min(n, nRule);
        if (n < 3) return;                               // no trapezoid column between the two triangulated end columns
        // R-pcm5b-10 — the first and last columns are triangle columns (they couple the rows, which a curved row's
        // trapezoids never do, and they absorb a drawn end that is not exactly radial), and they need only be half a
        // bulk row wide (or a full step, if that is less): their cells are fanned to the quality floor, and a narrow
        // column needs fewer triangles to get there. The trapezoid columns share the rest evenly.
        double bulkRow = 0;
        for (int j = 1; j < ys.Length; j++) bulkRow = Math.Max(bulkRow, ys[j] - ys[j - 1]);
        double dth = phi / n;
        double endStep = Math.Min(dth, EndColumnOverBulkRow * bulkRow / (0.5 * (ri + ro)));
        // an end is narrowed only when the band will really end there: an end column the veto would cut back (a port's
        // feed window, a via) keeps its full step, or narrowing it would draw the next column into the veto too and
        // staircase more of the curve (on a one-cell-across arc that is what severs it)
        bool Clear(double from, double to)
        {
            BandPt D(double th) => new(Math.Cos(th), Math.Sin(th));
            BandPt[] quad = [cU + ri * D(from), cU + ri * D(to), cU + ro * D(to), cU + ro * D(from)];
            return PositionsNear(OrientCcw(quad), 0.25 * bulkRow).All(q => !_in.Veto[q]);
        }
        double end0 = EndColumnAlwaysNarrowForSpike || Clear(a0, a0 + dth) ? endStep : dth,
               endN = EndColumnAlwaysNarrowForSpike || Clear(a0 + phi - dth, a0 + phi) ? endStep : dth;
        // a narrowed end is a column of its own on top of the n the step rule asked for, so no trapezoid column is
        // wider than φ/n and no chord sags further than the rule allows
        n += (end0 < dth ? 1 : 0) + (endN < dth ? 1 : 0);
        // a drawn end face need not be radial: its inner and outer ends can sit at different angles, so each end column
        // is measured from the farther of the two, and no row line in it is shorter than the column is meant to be wide
        double Ang(BandPt p) => Math.Atan2(p.Y - cU.Y, p.X - cU.X);
        double skew0 = Math.Max(0, Math.IEEERemainder(Ang(iN) - a0, 2 * Math.PI));
        double skewN = Math.Max(0, Math.IEEERemainder(a0 + phi - Ang(i0), 2 * Math.PI));
        double c1 = a0 + skew0 + end0, cN1 = a0 + phi - skewN - endN;
        if (!(cN1 - c1 > 0.5 * dth)) return;            // no room for a trapezoid column between the two end columns
        var radii = ys.Select(y => ri + y).ToArray();
        radii[0] = ri; radii[^1] = ro;
        if (_in.Arcs is { } arcs && post.Hi > post.Lo)
        {
            bool Over(double r) => r > post.Lo - 1e-6 && r < post.Hi + 1e-6;
            var mine = new PlanarBandSharedArcs.Arc(cU, [.. radii.Where(Over)], c1, cN1, n - 2, nRule, _in.LayerIndex);
            if (arcs.Take(mine, a0 + skew0, a0 + phi - skewN) is { } shared)
            {
                cU = shared.C;
                cM = new EmPoint(_in.OriginX + cU.X * 1e-6, _in.OriginY + cU.Y * 1e-6);
                (c1, cN1, n, nRule) = (shared.From, shared.To, shared.Columns + 2, shared.Rule);
                radii = [.. radii.Where(r => !Over(r)).Concat(shared.Rows).Order()];
            }
        }
        double[] cut;
        // (facet k sits between, fraction along it) for a cut ON a drawn chord rather than on the circle; null for the rest
        (int Lo, int Hi, double T)[]? onChord = null;
        // A post drawn with its own facets (a round via ring along a round turn) is a row line only where the block's cuts
        // are its vertices: cut anywhere else, its chords run inside the row's and cross the columns' faces part-way along
        // them. So a block carrying such a post is cut at the post's vertex angles, and its end columns are the facets
        // beyond the first and last of them. A facet longer than the step rule's column is divided ALONG its chords,
        // at one fraction on every row: on concentric facets those points share a ray from the centre, so each column is
        // still a curved-row trapezoid and the post's chords are still its row lines.
        // Only a post with fewer facets than the step rule's columns: one drawn finer is the row line re-flattened, as the
        // drawn metal is, and a cut at each of its vertices made a column of every facet (three times the unknowns).
        if (!PostCutAnglesOffForTest && PostCutAngles(cU, a0, phi, skew0, phi - skewN, radii) is { Length: >= 2 } postCuts
            && postCuts.Length < nRule)
        {
            double[] facet = [a0, .. postCuts, a0 + phi];
            double want = phi / nRule;
            var list = new List<(int Lo, int Hi, double T)> { (0, 0, 0) };
            for (int f = 0; f + 1 < facet.Length; f++)
            {
                // a drawn end that is not radial takes the whole of its facet to straighten
                bool askew = (f == 0 && skew0 > AngleSame) || (f == facet.Length - 2 && skewN > AngleSame);
                int m = askew || FacetSubdivisionOffForTest ? 1 : Math.Max(1, (int)Math.Ceiling((facet[f + 1] - facet[f]) / want - 1e-9));
                for (int sIdx = 1; sIdx <= m; sIdx++) list.Add(sIdx == m ? (f + 1, f + 1, 0) : (f, f + 1, (double)sIdx / m));
            }
            n = list.Count - 1;
            onChord = [.. list];
            cut = new double[n + 1];
            for (int k = 0; k <= n; k++)
            {
                var (lo, hi, t) = onChord[k];
                if (t == 0) { cut[k] = facet[lo]; continue; }
                // the angle of the point a fraction t along the chord from facet lo to facet hi (any radius: they share a ray)
                double x = (1 - t) * Math.Cos(facet[lo]) + t * Math.Cos(facet[hi]), y = (1 - t) * Math.Sin(facet[lo]) + t * Math.Sin(facet[hi]);
                cut[k] = facet[lo] + Math.IEEERemainder(Math.Atan2(y, x) - facet[lo], 2 * Math.PI);
            }
            var facetIndex = new int[facet.Length];
            for (int k = 0; k <= n; k++) if (onChord[k].T == 0) facetIndex[onChord[k].Lo] = k;
            for (int k = 0; k <= n; k++) if (onChord[k].T != 0) onChord[k] = (facetIndex[onChord[k].Lo], facetIndex[onChord[k].Hi], onChord[k].T);
            c1 = cut[1]; cN1 = cut[n - 1];
        }
        else
        {
            cut = new double[n + 1];
            for (int k = 0; k <= n; k++)
                cut[k] = k == 0 ? a0 : k == n ? a0 + phi : c1 + (k - 1) * (cN1 - c1) / (n - 2);
        }
        var cache = new Dictionary<(int, int), BandPt>();
        BandPt Interp(BandPt lo, BandPt hi, int j)
        {
            if (j == 0) return lo;
            if (j == radii.Length - 1) return hi;
            double f = (radii[j] - ri) / (ro - ri);
            var eLo = _exact.TryGetValue(lo, out var l) ? l : new EmPoint(_in.OriginX + lo.X * 1e-6, _in.OriginY + lo.Y * 1e-6);
            var eHi = _exact.TryGetValue(hi, out var h) ? h : new EmPoint(_in.OriginX + hi.X * 1e-6, _in.OriginY + hi.Y * 1e-6);
            var m = new EmPoint(eLo.X + f * (eHi.X - eLo.X), eLo.Y + f * (eHi.Y - eLo.Y));
            var q = ToU(m);
            _exact[q] = m;
            return q;
        }
        EmPoint OnRay(double angle, int j) => new(cM.X + radii[j] * 1e-6 * Math.Cos(angle), cM.Y + radii[j] * 1e-6 * Math.Sin(angle));
        // the two end faces are the drawn ends, straight from the inner run's end to the outer run's; every other cut is
        // radial
        BandPt P(int k, int j)
        {
            if (cache.TryGetValue((k, j), out var hit)) return hit;
            BandPt q;
            if (k == 0) q = Interp(iN, o0, j);            // the inner run ENDS on the θ₀ line, the outer run starts there
            else if (k == n) q = Interp(i0, oN, j);
            else if (onChord is not null && onChord[k].T != 0)
            {
                var (lo, hi, t) = onChord[k];
                // from the rays, not the drawn end faces, whose corners are rounded: a column's two chords are parallel
                EmPoint el = OnRay(cut[lo], j), eh = OnRay(cut[hi], j);
                var m = new EmPoint(el.X + t * (eh.X - el.X), el.Y + t * (eh.Y - el.Y));
                q = ToU(m);
                _exact[q] = m;
            }
            else
            {
                var m = OnRay(cut[k], j);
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
            C = cU, CM = cM, N = n, Theta0 = a0, Dtheta = (cN1 - c1) / (n - 2), Cut = cut, Radii = radii, P = P,
            OuterRing = O.Ring, OuterStart = O.Start, InnerRing = I.Ring, InnerStart = I.Start,
            FaceOutline0 = false, FaceOutlineN = false,
        });
    }

    /// <summary>
    /// Two arcs that meet end to end, a spiral's half turns about two centres, each bring their own row points to the one line
    /// they share, apart by what the drawing's grid rounded. Neither face may be split at the other's points, so one arc gives up
    /// its end column and triangles join the two.
    /// </summary>
    private void PartTouchingEnds()
    {
        (BandPt A, BandPt B) End(Block b, bool high) { int k = high ? b.Hi + 1 : b.Lo; return (b.P(k, 0), b.P(k, b.Radii.Length - 1)); }
        bool Touch((BandPt A, BandPt B) f, (BandPt A, BandPt B) g, double tol)
        {
            BandPt d = (f.B - f.A).Unit;
            if (Math.Abs(d.Cross(g.A - f.A)) > tol || Math.Abs(d.Cross(g.B - f.A)) > tol) return false;
            double u = (g.A - f.A).Dot(d), v = (g.B - f.A).Dot(d);
            return Math.Min((f.B - f.A).Len, Math.Max(u, v)) - Math.Max(0, Math.Min(u, v)) > tol;
        }
        for (int i = 0; i < _blocks.Count; i++)
            for (int j = i + 1; j < _blocks.Count; j++)
                foreach (var (hi, hj) in new[] { (false, false), (false, true), (true, false), (true, true) })
                {
                    var (a, b) = (_blocks[i], _blocks[j]);
                    if (a.Hi - a.Lo < 2 || b.Hi - b.Lo < 2) continue;
                    double tol = 0.02 * Math.Min(a.Radii[1] - a.Radii[0], b.Radii[1] - b.Radii[0]);
                    if (!Touch(End(a, hi), End(b, hj), tol)) continue;
                    var (cut, high) = a.Hi - a.Lo > b.Hi - b.Lo ? (a, hi) : (b, hj);
                    if (high) cut.Hi--; else cut.Lo++;
                }
        _blocks.RemoveAll(b => b.Hi - b.Lo < 2);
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
            // relative as well as absolute: a drawn arc's chords carry the rounding of whatever produced them, measured
            // at 3e-4 of the chord on a shipped divider's inner ring (R-pcm5b-6)
            double tolL = 0.003 + RunRelativeTolerance * len[i];
            double tolT = 0.004 / Math.Max(1e-3, Math.Min(len[i], len[j])) + 1e-6 + RunRelativeTolerance * Math.Abs(turn[i]);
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
                if (FitArc(r, st, ed) is { } run) { yield return Extend(run); break; }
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
        double tol = CircleTolerance(rad);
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

    /// <summary>R-pcm5b-6 — the annulus between a pair's two radii is metal all the way across, on three radial lines of
    /// its range: two concentric lines side by side must not pair one line's inner edge with the other's outer edge
    /// across the gap between them.</summary>
    /// <param name="ro">The outer arc's least radius, at the middle of a drawn chord: at 20 chords a turn that is over a sixteenth of
    /// a 12 µm line inside the circle.</param>
    private bool MetalBetween(BandPt c, double ri, double ro, double lo, double phi)
    {
        foreach (double f in new[] { 0.1, 0.5, 0.9 })
        {
            BandPt dir = new(Math.Cos(lo + f * phi), Math.Sin(lo + f * phi));
            for (int k = 1; k < 16; k++)
                if (!InMetal(c + (ri + (ro - ri) * k / 16.0) * dir)) return false;
        }
        return true;
    }

    /// <summary>R-pcm5b-6 — how far a run's chord lengths and turns may differ, relative to themselves.</summary>
    private const double RunRelativeTolerance = 1e-3;

    /// <summary>How far a vertex may sit off its run's circle: 3 nm, plus 2e-5 of the radius for the rounding a drawn
    /// arc carries (0.12 µm on a 6 mm ring, 4 nm on a 216 µm MMIC curve).</summary>
    private static double CircleTolerance(double radius) => 0.003 + 2e-5 * radius;

    /// <summary>
    /// R-pcm5b-6 — a drawn arc usually ends on a PARTIAL chord where it meets a straight edge or a stub (its last step
    /// shorter than the others), which the equal-chord test cuts off. A run is extended over up to two such chords at
    /// each end, while the next vertex lies on the run's circle and the step turns the same way by no more than one and a
    /// half steps (a shipped curve's first chord is 0.2 % longer than the rest).
    /// </summary>
    private ArcRun Extend(ArcRun run)
    {
        var ring = _rings[run.Ring];
        int m = ring.Length;
        double step = Wrap(run.Ccw ? run.A1 - run.A0 : run.A0 - run.A1) / run.Edges;
        double tol = CircleTolerance(run.R);
        double Ang(BandPt p) => Math.Atan2(p.Y - run.C.Y, p.X - run.C.X);
        // the step from → to, of which `added` is the vertex not yet in the run
        bool Fits(BandPt from, BandPt to, BandPt added)
        {
            if (Math.Abs((added - run.C).Len - run.R) > tol) return false;
            double d = run.Ccw ? Wrap(Ang(to) - Ang(from)) : Wrap(Ang(from) - Ang(to));
            return d > 1e-9 && d <= 1.5 * step;
        }
        int start = run.Start, edges = run.Edges;
        for (int k = 0; k < 2 && edges + 1 < m; k++)
        {
            BandPt last = ring[(start + edges) % m], next = ring[(start + edges + 1) % m];
            if (!Fits(last, next, next)) break;
            edges++;
        }
        for (int k = 0; k < 2 && edges + 1 < m; k++)
        {
            BandPt first = ring[start], prev = ring[(start - 1 + m) % m];
            if (!Fits(prev, first, prev)) break;
            start = (start - 1 + m) % m;
            edges++;
        }
        if (edges == run.Edges) return run;
        return run with
        {
            Start = start, Edges = edges,
            A0 = Ang(ring[start]), A1 = Ang(ring[(start + edges) % m]),
        };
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
        // PCM-6 — the angle from θ₀, wrapped with the gap OUTSIDE the arc split half to each side. Wrapped into [0, 2π)
        // from θ₀ itself, a point of the FIRST end column lying at an angle just below θ₀ (cut 0 is the drawn end face,
        // which need not be radial) read as nearly 2π, so only the last columns were searched and the region triangle beside
        // that end found no partner: no basis across the face, and the conductor severed there (one end of every arc of the
        // shipped Delay, Coupler and Rat-Race examples).
        double margin = 0.5 * (2 * Math.PI - (blk.Cut[^1] - blk.Cut[0]));
        double t = Wrap(Math.Atan2(d.Y, d.X) - blk.Theta0 + margin) - margin;
        int k = Array.BinarySearch(blk.Cut, blk.Theta0 + t);
        k = k >= 0 ? k : ~k - 1;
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
            foreach (double v in Between(_gx, a.X, b.X)) { double t = (v - a.X) / (b.X - a.X); if (t > 0 && t < 1) ts.Add((t, a.Y == b.Y ? new BandPt(v, a.Y) : new BandPt(v, a.Y + t * (b.Y - a.Y)))); }
        if (a.Y != b.Y)
            foreach (double v in Between(_gy, a.Y, b.Y)) { double t = (v - a.Y) / (b.Y - a.Y); if (t > 0 && t < 1) ts.Add((t, a.X == b.X ? new BandPt(a.X, v) : new BandPt(a.X + t * (b.X - a.X), v))); }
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

    /// <summary>The gridlines strictly between two coordinates, in ascending order.</summary>
    private static IEnumerable<double> Between(double[] g, double u, double v)
    {
        double lo = Math.Min(u, v), hi = Math.Max(u, v);
        int k = Array.BinarySearch(g, lo);
        k = k >= 0 ? k + 1 : ~k;
        for (; k < g.Length && g[k] < hi; k++) yield return g[k];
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
        // a joint the chain re-flattening left (the two chords turn by under ChainMaxTurnDeg) needs only half a row
        // depth each side: the stacks there neither overlap nor leave a wedge wider than the turn
        double t = neighbourOblique && Math.Abs(alpha - Math.PI) < ChainMaxTurnDeg * Math.PI / 180 ? 0.5 * depth : depth;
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

    /// <summary>A convex CORNER for the edge-attractor rule: the metal turns by at least 30° there. The rule's "both corners
    /// convex" means the edge ends the conductor, which is true of a Manhattan or chamfered end and false of a vertex where
    /// a finely flattened convex curve turns by a fraction of a degree — counting those gave every second chord of a
    /// tapered flank the full edge fan (c₀ 4.7 µm beside 300 µm), in clusters (R-pcm5b-7).</summary>
    private bool Convex(int e, bool atStart) => InteriorAngle(e, atStart) <= CornerMaxInteriorDeg * Math.PI / 180;

    /// <summary>The largest interior angle that still counts as a convex corner for the edge-attractor rule.</summary>
    public const double CornerMaxInteriorDeg = 150;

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

    /// <summary>BST-13 — whether a stack can run wall to wall between edge <paramref name="e"/> and the edge across the metal
    /// from it: anti-parallel to within what the outline snap (R-pcm5b-9) absorbs. Two flanks drawn parallel are rarely
    /// parallel to 1e-9 once their vertices sit on the database grid — a 45° run's do so at some lengths and not at others
    /// (R45 and R45_15 exactly, R45_05 at 1.4e-6) — and the exact test sent the 0.5 mm run to the triangles while the 1 and
    /// 1.5 mm runs took stacks. The stack is built off <paramref name="e"/> at the width measured at its middle, so its far
    /// row leaves the drawn flank by at most sin θ times the longer edge; within half the snap's reach of the first row
    /// <paramref name="c0"/> the outline's ends move onto the stack's corners and the region meets it face to face.</summary>
    private bool WallOpposite(int e, int o, double c0)
    {
        if (AntiParallel(e, o)) return true;
        BandPt s = (_edges[e].B - _edges[e].A).Unit, t = (_edges[o].B - _edges[o].A).Unit;
        return s.Dot(t) < 0 && WallDrift(e, o) <= 0.5 * OutlineSnapFraction * c0;
    }

    /// <summary>BST-13 — sin θ between two edges times the longer: how far the one drifts from a line parallel to the other
    /// along it, µm.</summary>
    private double WallDrift(int e, int o)
    {
        BandPt de = _edges[e].B - _edges[e].A, dob = _edges[o].B - _edges[o].A;
        return Math.Abs(de.Unit.Cross(dob.Unit)) * Math.Max(de.Len, dob.Len);
    }

    /// <summary>The nearest boundary edge a ray from <paramref name="from"/> along <paramref name="dir"/> meets, and how
    /// far along it; ties go to the lower edge index. The ray walks the edge bins in order and stops at the first bin
    /// whose far side lies beyond a hit already found.</summary>
    private (double W, int Opp) RayWidth(BandPt from, BandPt dir, int self)
    {
        double best = double.PositiveInfinity; int who = -1;
        _edgeBins!.WalkRay(from, dir, _q, (ids, exit) =>
        {
            foreach (int e in ids)
            {
                if (e == self || _interior[e]) continue;
                var (a, b, _, _) = _edges[e];
                BandPt d = b - a;
                double den = dir.Cross(d);
                if (Math.Abs(den) < 1e-15) continue;
                BandPt ap = a - from;
                double t = ap.Cross(d) / den, u = ap.Cross(dir) / den;
                if (t > 1e-9 && u >= -1e-12 && u <= 1 + 1e-12 && (t < best || (t == best && e < who))) { best = t; who = e; }
            }
            return !(best <= exit);
        });
        return (best, who);
    }

    private bool StackCollides(BandPt[] hull, int e, int opp, List<Stack> stacks)
    {
        BandPt c = 0.25 * (hull[0] + hull[1] + hull[2] + hull[3]);
        var h = hull.Select(p => p + 1e-6 * (c - p)).ToArray();
        foreach (var st in stacks) if (ConvexOverlap(h, st.Hull)) return true;
        foreach (var jt in _joints) foreach (var jh in jt.Hulls) if (ConvexOverlap(h, jh)) return true;
        foreach (var blk in _blocks)
            for (int k = blk.Lo; k <= blk.Hi; k++)
                if (ConvexOverlap(h, OrientCcw(ColumnQuad(blk, k)))) return true;
        _edgeBins!.Collect(h.Min(p => p.X), h.Min(p => p.Y), h.Max(p => p.X), h.Max(p => p.Y), _q);
        foreach (int k in _q)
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
        if (_edgeBins is { } bins)
        {
            // the winding number counts only edges crossing the rightward ray from p, and every such edge is registered
            // in a bin of p's row at or right of p's column
            bins.CollectRowFrom(bins.Row(p.Y), bins.Col(p.X), _q);
            int w = 0;
            foreach (int e in _q)
            {
                var (a, b, _, _) = _edges[e];
                if (a.Y <= p.Y) { if (b.Y > p.Y && (b - a).Cross(p - a) > 0) w++; }
                else if (b.Y <= p.Y && (b - a).Cross(p - a) < 0) w--;
            }
            return w != 0;
        }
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

    /// <summary>
    /// R-pcm5b-5 — the band's size field at p: the minimum over oblique edges of the field each sets alone,
    /// c₀ₑ + gₑ·dₑ(p), with cₑ its own first row and gₑ = rₑ − 1 its own strip's growth (the Manhattan fan's, ANT-2), and
    /// the LOCAL c₀: the finest c₀ among the edges whose own field reaches p below the grid's pitch. Searched ring by ring
    /// of bins outward from p; +∞ (and the smallest c₀ on the level) where no edge reaches below the grid's own pitch,
    /// which caps the field.
    /// </summary>
    private (double H, double C0) Field(BandPt p, double scale = 1)
    {
        var bins = _obliqueBins!;
        double cap = GridSize(p);
        double best = double.PositiveInfinity, reachC0 = double.PositiveInfinity;
        int col = bins.Col(p.X), row = bins.Row(p.Y);
        bins.BeginRings();
        for (int k = 0; ; k++)
        {
            bins.CollectRing(col, row, k, _q);
            foreach (int e in _q)
            {
                double c0 = _fieldC0[e];
                if (double.IsNaN(c0)) continue;
                c0 *= scale;
                var (a, b, _, _) = _edges[e];
                double h = c0 + _fieldG[e] * SegPointDist(a, b, p);
                if (h < best) best = h;
                if (h < cap && c0 < reachC0) reachC0 = c0;
            }
            if (bins.CoversAll(col, row, k)) break;
            double floorOutside = _fieldC0Min + _fieldGMin * bins.OutsideDistance(p, k);
            if (best <= floorOutside || floorOutside >= cap) break;
        }
        if (double.IsInfinity(reachC0)) reachC0 = _fieldC0Min;
        return best < cap ? (best, reachC0) : (double.PositiveInfinity, reachC0);
    }

    /// <summary>The field one edge's rows set: their first row c₀ and the growth g = r − 1 of the fan that reaches the
    /// bulk in them, r clamped as the Manhattan fan's is (<see cref="SurfaceMesher.MinGrowthRatio"/> …
    /// <see cref="SurfaceMesher.MaxGrowthRatio"/>); a row set with no fan grows at the floor.</summary>
    private static (double C0, double G) FieldOf(double[] ys)
    {
        double c0 = ys[1] - ys[0], bulk = 0;
        for (int k = 1; k < ys.Length; k++) bulk = Math.Max(bulk, ys[k] - ys[k - 1]);
        int fan = 0;
        while (fan + 1 < ys.Length && ys[fan + 1] - ys[fan] < 0.99 * bulk) fan++;
        double r = fan > 0 && bulk > c0 ? Math.Pow(bulk / c0, 1.0 / fan) : SurfaceMesher.MinGrowthRatio;
        r = Math.Clamp(r, SurfaceMesher.MinGrowthRatio, SurfaceMesher.MaxGrowthRatio);
        return (c0, r - 1);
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
    /// <summary>
    /// R-pcm5b-9 — the drawn outline's pieces, with every end that lies within 10 % of the local c₀ of an EXACT point (a
    /// grid node, a stack corner, a curved-row cut point) moved onto that point; a piece that collapses is dropped. A
    /// drawn arc that stops a fraction of a micrometre short of the straight edge it meets (0.275 µm on a shipped divider)
    /// otherwise leaves a jog no quality refinement can mesh without a sliver. The exact points never move, so the band
    /// still meets the grid, the stacks and the curved rows on their own faces.
    /// </summary>
    /// <summary>R-pcm5b-9 — how close, as a fraction of the local c₀, a drawn outline vertex must be to an exact point
    /// to be moved onto it. The drawn jogs measured on the shipped examples run from 0.2 % (a divider's arc) to 5.1 % (the
    /// same divider's arm) of it; 10 % of c₀ is 0.3 % of a conductor's width with the edge mesh on.</summary>
    public const double OutlineSnapFraction = 0.10;

    private List<(BandPt A, BandPt B, bool Protected)> SnapOutline(List<(BandPt A, BandPt B, bool Protected)> exact,
                                                                   List<(BandPt A, BandPt B)> outline, out double allowance)
    {
        allowance = 0;
        var res = new List<(BandPt A, BandPt B, bool Protected)>(outline.Count);
        if (exact.Count == 0) { foreach (var (a, b) in outline) res.Add((a, b, false)); return res; }
        var pts = new List<BandPt>();
        var seen = new HashSet<BandPt>();   // membership only
        foreach (var (a, b, _) in exact) { if (seen.Add(a)) pts.Add(a); if (seen.Add(b)) pts.Add(b); }
        var bins = new BandBins(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y), Math.Max(16, pts.Count));
        for (int i = 0; i < pts.Count; i++) bins.Add(i, pts[i].X, pts[i].Y, pts[i].X, pts[i].Y);
        var near = new List<int>();
        BandPt Snap(BandPt p)
        {
            if (seen.Contains(p)) return p;
            double tol = OutlineSnapFraction * Field(p).C0;
            if (!(tol > 0)) return p;
            bins.Collect(p.X - tol, p.Y - tol, p.X + tol, p.Y + tol, near);
            near.Sort();
            BandPt best = p; double bestD = tol;
            foreach (int i in near)
            {
                double d = (pts[i] - p).Len;
                if (d < bestD) { bestD = d; best = pts[i]; }
            }
            return best;
        }
        foreach (var (a, b) in outline)
        {
            BandPt sa = Snap(a), sb = Snap(b);
            if (sa != sb) res.Add((sa, sb, false));
            // BST-11 — the most area moving this piece's ends can sweep: the quadrilateral between the drawn and the snapped
            // piece is no larger than its length times the two moves, plus their product
            double da = (sa - a).Len, db = (sb - b).Len;
            allowance += 0.5 * (b - a).Len * (da + db) + 0.5 * da * db;
        }
        return res;
    }

    /// <summary>Gives two lines that cross between their ends their crossing point, once for both: a via's outline over an edge of the
    /// metal it stands on, say. Without it neither can be an edge of the triangles, and the whole region went back to the grid.</summary>
    private static List<(BandPt A, BandPt B, bool Protected)> SplitAtCrossings(List<(BandPt A, BandPt B, bool Protected)> segs)
    {
        if (segs.Count < 2) return segs;
        var bins = new BandBins(segs.Min(s => Math.Min(s.A.X, s.B.X)), segs.Min(s => Math.Min(s.A.Y, s.B.Y)),
                                segs.Max(s => Math.Max(s.A.X, s.B.X)), segs.Max(s => Math.Max(s.A.Y, s.B.Y)), Math.Max(16, segs.Count));
        for (int i = 0; i < segs.Count; i++)
            bins.Add(i, Math.Min(segs[i].A.X, segs[i].B.X), Math.Min(segs[i].A.Y, segs[i].B.Y), Math.Max(segs[i].A.X, segs[i].B.X), Math.Max(segs[i].A.Y, segs[i].B.Y));
        var cuts = new List<(double T, BandPt P)>?[segs.Count];
        var near = new List<int>();
        for (int i = 0; i < segs.Count; i++)
        {
            var (a, b, pr) = segs[i];
            if (pr) continue;
            bins.Collect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), near);
            near.Sort();
            foreach (int j in near.Distinct())
            {
                if (j <= i || segs[j].Protected) continue;
                var (c, d, _) = segs[j];
                BandPt u = b - a, v = d - c;
                double det = u.Cross(v), lu = u.Len, lv = v.Len;
                if (Math.Abs(det) < 1e-9 * lu * lv) continue;
                double t = (c - a).Cross(v) / det, s = (c - a).Cross(u) / det;
                const double end = 1e-7;      // µm: at an end of either, SplitAtVertices has it
                if (t * lu < end || (1 - t) * lu < end || s * lv < end || (1 - s) * lv < end) continue;
                BandPt p = a + t * u;
                (cuts[i] ??= []).Add((t, p)); (cuts[j] ??= []).Add((s, p));
            }
        }
        if (cuts.All(c => c is null)) return segs;
        var r = new List<(BandPt A, BandPt B, bool Protected)>(segs.Count);
        for (int i = 0; i < segs.Count; i++)
        {
            BandPt prev = segs[i].A;
            foreach (var (_, p) in cuts[i]?.OrderBy(c => c.T) ?? Enumerable.Empty<(double T, BandPt P)>()) { r.Add((prev, p, false)); prev = p; }
            r.Add((prev, segs[i].B, segs[i].Protected));
        }
        return r;
    }

    private static List<(BandPt A, BandPt B, bool Protected)> SplitAtVertices(List<(BandPt A, BandPt B, bool Protected)> segs)
    {
        var verts = new List<BandPt>();
        var seen = new HashSet<BandPt>();
        foreach (var s in segs) { if (seen.Add(s.A)) verts.Add(s.A); if (seen.Add(s.B)) verts.Add(s.B); }
        // the vertices in bins, so each segment reads only the vertices near it (R-pcm5b-2)
        var bins = new BandBins(verts.Min(v => v.X), verts.Min(v => v.Y), verts.Max(v => v.X), verts.Max(v => v.Y), Math.Max(16, verts.Count));
        for (int i = 0; i < verts.Count; i++) bins.Add(i, verts[i].X, verts[i].Y, verts[i].X, verts[i].Y);
        var near = new List<int>();
        var outSegs = new List<(BandPt, BandPt, bool)>();
        var have = new HashSet<(BandPt, BandPt)>();
        foreach (var (a, b, pr) in segs)
        {
            BandPt d = b - a;
            double len = d.Len;
            var cuts = new List<(double T, BandPt P)>();
            if (!pr)
            {
                bins.Collect(Math.Min(a.X, b.X) - 1e-7, Math.Min(a.Y, b.Y) - 1e-7, Math.Max(a.X, b.X) + 1e-7, Math.Max(a.Y, b.Y) + 1e-7, near);
                near.Sort();
                foreach (int vi in near)
                {
                    var v = verts[vi];
                    if (v == a || v == b) continue;
                    double t = (v - a).Dot(d) / (len * len);
                    if (t <= 1e-12 || t >= 1 - 1e-12) continue;
                    if (Math.Abs(d.Cross(v - a)) / len < 1e-7) cuts.Add((t, v));
                }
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
        if (_stackBins is not null) _stackBins.Collect(q.X, q.Y, q.X, q.Y, _q2); else _q2.Clear();
        foreach (int si in _q2)
        {
            if (si >= stacks.Count)
            {
                foreach (var (pts, id) in _joints[_hullJoint[si - stacks.Count]].Tris) if (InPolygon(pts, q)) return id;
                continue;
            }
            if (!InConvex(stacks[si].Hull, q)) continue;
            for (int k = 0; k < stacks[si].Rects.Length; k++)
                if (InConvex(stacks[si].Rects[k], q)) return stackIds[si][k];
        }
        foreach (var blk in _blocks)
        {
            int k = BlockColumnAt(blk, q);
            if (k < 0) continue;
            int rows = blk.Radii.Length - 1;
            if (blk.Tris[k] is { } fan)
            {
                foreach (var (pts, id) in fan) if (InPolygon(pts, q)) return id;
                continue;
            }
            for (int j = 0; j < rows; j++)
            {
                BandPt a0 = blk.P(k, j), a1 = blk.P(k, j + 1), b1 = blk.P(k + 1, j + 1), b0 = blk.P(k + 1, j);
                if (InPolygon([a0, a1, b1, b0], q)) return blk.FaceLo[k, j];
            }
        }
        return -1;
    }

    /// <summary>
    /// R-pcm5b-10 — one end column of a curved row as triangles that reach the quality floor: its row lines (chords from
    /// cut k to cut k + 1) divided by <see cref="DivideLines"/> and zipped by <see cref="FanLines"/>. The two cuts stay
    /// single edges, so the column meets the trapezoids beside it and the region beyond on whole faces. Returns the
    /// triangles made.
    /// </summary>
    private int FanColumn(Block blk, int k, int layer, List<PlanarCell> elements, List<PlanarBandBasisSpec> bases)
    {
        int rows = blk.Radii.Length - 1;
        var raw = new BandPt[rows + 1][];
        for (int j = 0; j <= rows; j++) raw[j] = [blk.P(k, j), blk.P(k + 1, j)];
        var thick = new double[rows];
        for (int j = 0; j < rows; j++) thick[j] = blk.Radii[j + 1] - blk.Radii[j];
        var (fan, lo, hi) = FanLines(DivideLines(raw, thick), layer, elements, bases);
        for (int j = 0; j < rows; j++) { blk.FaceLo[k, j] = lo[j]; blk.FaceHi[k, j] = hi[j]; }
        blk.Tris[k] = fan;
        return fan.Count;
    }

    /// <summary>
    /// Divides each row line (a polyline whose vertices stay) into pieces no longer than <see cref="FanPieceOverRow"/> ×
    /// the thinner of the two rows it separates; the pieces' points are exact metres, interpolated in metres.
    /// </summary>
    private BandPt[][] DivideLines(BandPt[][] raw, double[] thickness)
    {
        int rows = raw.Length - 1;
        var lines = new BandPt[rows + 1][];
        for (int j = 0; j <= rows; j++)
        {
            double tMin = double.PositiveInfinity;
            if (j > 0) tMin = Math.Min(tMin, thickness[j - 1]);
            if (j < rows) tMin = Math.Min(tMin, thickness[j]);
            var line = new List<BandPt> { raw[j][0] };
            for (int s = 0; s + 1 < raw[j].Length; s++)
            {
                BandPt a = raw[j][s], b = raw[j][s + 1];
                int m = Math.Max(1, (int)Math.Ceiling((b - a).Len / ((PostLevel ? PostLevelFanPieceOverRow : FanPieceOverRow) * FanPieceScaleForSpike * tMin)));
                EmPoint am = ToM(a), bm = ToM(b);
                for (int i = 1; i < m; i++)
                {
                    double f = (double)i / m;
                    var pm = new EmPoint(am.X + f * (bm.X - am.X), am.Y + f * (bm.Y - am.Y));
                    var q = ToU(pm);
                    _exact[q] = pm;
                    line.Add(q);
                }
                line.Add(b);
            }
            lines[j] = [.. line];
        }
        return lines;
    }

    /// <summary>
    /// Zips each row between its two divided lines, always taking the shorter diagonal, so the row lines are shared by the
    /// rows on either side and every triangle edge inside is a basis. Returns the triangles and, per row, the triangle on
    /// the first cut (lines[j][0]–lines[j+1][0]) and the one on the last.
    /// </summary>
    private (List<(BandPt[] Pts, int Id)> Fan, int[] Lo, int[] Hi) FanLines(BandPt[][] line, int layer, List<PlanarCell> elements,
                                                                           List<PlanarBandBasisSpec> bases, int[][]? sync = null)
    {
        int rows = line.Length - 1;
        var fan = new List<(BandPt[] Pts, int Id)>();
        var lo = new int[rows]; var hi = new int[rows];
        var byEdge = new Dictionary<(BandPt, BandPt), int>();   // lookups only: an edge → the first triangle on it
        void Edge(BandPt u, BandPt w, int id)
        {
            var key = u.X < w.X || (u.X == w.X && u.Y < w.Y) ? (u, w) : (w, u);
            if (byEdge.TryGetValue(key, out int other)) bases.Add(new(other, -1, id, ToM(key.Item1), ToM(key.Item2)));
            else byEdge[key] = id;
        }
        int Tri(BandPt p0, BandPt p1, BandPt p2)
        {
            int id = elements.Count;
            elements.Add(Element(layer, new PlanarElementShape(PlanarElementKind.Triangle, Ccw([ToM(p0), ToM(p1), ToM(p2)]))));
            fan.Add(([p0, p1, p2], id));
            Edge(p0, p1, id); Edge(p1, p2, id); Edge(p2, p0, id);
            return id;
        }
        for (int j = 0; j < rows; j++)
        {
            BandPt[] a = line[j], b = line[j + 1];
            int i = 0, h = 0;
            int first = -1, lastTri = -1;
            // BST-4 — a film column's zip is pinned at each film-boundary point, so a[sync] – b[sync] is a triangle edge
            int stops = sync is null ? 0 : sync[j].Length;
            for (int s = 0; s <= stops; s++)
            {
                int pA = s < stops ? sync![j][s] : a.Length - 1, pB = s < stops ? sync![j + 1][s] : b.Length - 1;
                while (i < pA || h < pB)
                {
                    bool advanceA = i == pA ? false : h == pB || (a[i + 1] - b[h]).Len <= (a[i] - b[h + 1]).Len;
                    lastTri = advanceA ? Tri(a[i], a[i + 1], b[h]) : Tri(a[i], b[h + 1], b[h]);
                    if (first < 0) first = lastTri;
                    if (advanceA) i++; else h++;
                }
            }
            lo[j] = first; hi[j] = lastTri;
        }
        return (fan, lo, hi);
    }

    /// <summary>R-pcm5b-10 — the longest piece a fanned end column cuts a row line into, as a multiple of the thinner row
    /// beside it. A right triangle with legs t and 2.5 t has a 21.8° angle, just above the 20° floor.</summary>
    public const double FanPieceOverRow = 2.5;

    /// <summary>BST-14 — on a level carrying a metal-to-metal post's outline (the two-level band) a fanned column's pieces
    /// may be this many times the thinner row (10 µm pieces where the rows are 1 µm, and a fanned column no longer
    /// multiplies the rows the post adds): F2 −1,052 unknowns with S within 2.3e-6 of the 2.5 mesh (RESOLVED.md §BST-14).</summary>
    public const double PostLevelFanPieceOverRow = 10;

    /// <summary>BST-14 — on a level carrying a post outline, a constraint crossing an existing band segment within this
    /// (µm) of the segment's end snaps to that end. At 0.01 µm a post edge crossing a curved row's protected end face
    /// 0.011 µm from its vertex failed the region's triangulation and staircased the arcs beside it.</summary>
    public const double PostLevelCrossingSnap = 0.05;

    /// <summary>BST-14 — the band's reductions on a post level (no graded fan on a stack's or a chain's strip, the coarser
    /// fan pieces and the wider crossing snap) apply. A level with no post outline — every single-level band and every
    /// level the two-level band does not reach — never reads them.</summary>
    private bool PostLevel => _postRings.Count > 0 && !Bst14OffForTest;

    /// <summary>Restores BST-13's two-level band mesh (no BST-14 reduction); the measurement seam for RESOLVED.md §BST-14.
    /// Process-wide; its tests run alone.</summary>
    internal static bool Bst14OffForTest;

    /// <summary>R-pcm5b-10 — an end column's width, as a fraction of the curved row's thickest row (its two triangles
    /// there meet at 26.6°); a narrower column needs fewer pieces in its thin rows.</summary>
    public const double EndColumnOverBulkRow = 0.5;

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

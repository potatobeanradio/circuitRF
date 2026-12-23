// PCM-4 — the fill for a mesh that carries a conforming band.
//
// THE SPLIT, AND WHY IT IS THE BIT-IDENTITY ARGUMENT. A band mesh is a grid mesh with band elements and band bases
// APPENDED (R-pcm4-6: after the grid cells and grid bases of their level). Every entry between two grid bases is
// therefore exactly the entry the same grid would produce with no band present: its halves are whole grid cells and its
// pulses are whole-cell pulses, and nothing about either depends on what sits beyond the cells. So the grid block is
// filled BY TODAY'S PATH, on the grid sub-mesh, and copied in — classes, cut rows, the shipped rules, all untouched — and
// only the rows of band bases are new. A mesh with no band never reaches this file at all (G1).
//
// THE BAND BLOCK. Every entry with at least one band half is integrated over SUPPORT POLYGONS with affine currents
// (R-pcm4-3). A support is a grid cell, a band element, or the strip of a grid cell a band edge spans. For one ordered
// support pair (a outer, c inner) and one kernel K the whole interaction is a 3×3 moment matrix
//
//     Q_ij = ∫_a ∫_c φ^a_i(r) φ^c_j(r′) K(|r − r′|),     φ^s = (1, x − o_s, y − o_s)
//
// (o_s the support's centroid), from which any two affine halves' vector entry is tr(F_hᵀ F_k Q) and the pulse pair is
// Q_00 — PCM-3's prototype form (RESOLVED.md §PCM-3). The singular kernels' inner integral is CLOSED FORM over the
// polygon (PolygonIntegrals.CoresXY, whose first moments give columns 1 and 2), and the outer is a rule chosen as PCM-1
// measured (RESOLVED.md §PCM-1):
//
//     self and touching (τ < NearRatio)   geometric panels, 2 levels × 6 nodes (PCM-1's geo2×n6)
//     mid (τ < FarRatio)                  one panel, MidNodes
//     far                                 one panel, FarNodes
//
// on the bilinear map of the unit square, a triangle being the quad with one vertex repeated, COLLAPSED AT THE VERTEX
// FARTHEST FROM THE OTHER SUPPORT (PCM-1 G2: collapsing at a vertex the pair shares costs 30× in accuracy). The
// extracted constant needs no integral (Q_00 = A_a·A_c, Q_i0 = Q_0j = 0 about the centroids), and the smooth remainder
// is a product rule with today's 8 / 4 / 2 nodes.
//
// ONE CASE THE GRID NEVER HAS: OVERLAPPING SUPPORTS. A strip of a grid cell overlaps the cell itself (a grid rooftop's
// half) and can overlap another strip of the same cell. The inner integral's gradient is log-divergent on the inner
// polygon's edges, and those now cross the outer polygon's INTERIOR, where no panel clusters. So the outer polygon is cut
// along every edge line of the inner one before the rule is applied, which puts every kink on a piece boundary —
// PMS-5's own remedy for a rooftop across a refinement step (PlanarLocalGridFill.OuterPanels), on polygons.
//
// WHAT IS CACHED. The singular moments of every near and mid pair (τ < FarRatio) are built once per mesh; a far pair's
// are recomputed per frequency under the far rule, which costs about what its remainder already does and keeps the
// cores O(band × neighbourhood) rather than O(band × mesh). R-pcm4-5's translation classes are not built: band pairs are
// filled directly, and the share of fill time they take is recorded in RESOLVED.md §PCM-4.
//
// PCM-6b: the GENERAL kernel (several levels, a layered stack with MIM-8's shallow images, vias beside the band) is
// PlanarBandFillLevels.cs, and the accelerated solve's band projection and near entries are there too. A multi-level
// band mesh interleaves (a level's band sits between its grid and the next level's), so the grid part is reached through
// the grid ↔ mesh maps (GridPart); on one level it is a prefix and the copy is column by column, as PCM-4 shipped it.
//
// REFUSED BY NAME: a merged rooftop set and cut cells beside a band.

using System.Diagnostics;
using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// <b>PCM-4 — the frequency-independent half of a band mesh's fill</b>: today's cores for the grid sub-mesh, the support
/// polygons with their quadrature nodes, every basis's two halves as affine currents, and the singular moments of the
/// band's near and mid pairs — one per unordered support pair, or one per translation class along a straight run.
/// </summary>
public sealed class PlanarBandCores
{
    /// <summary>The whole mesh — grid and band — whose bases are the unknowns.</summary>
    public PlanarMesh Mesh { get; }

    /// <summary>The grid cells and grid bases alone, filled by today's path.</summary>
    public PlanarMesh GridMesh { get; }

    /// <summary>Today's cores for <see cref="GridMesh"/>.</summary>
    public PlanarFillCores GridCores { get; }

    /// <summary>The fill settings.</summary>
    public PlanarFillSettings Settings { get; }

    /// <summary>The number of grid cells (the band elements follow them).</summary>
    public int GridCellCount { get; }

    /// <summary>The number of grid bases (the band bases follow them).</summary>
    public int GridBasisCount { get; }

    /// <summary>The unknown count.</summary>
    public int UnknownCount => Mesh.Bases.Count;

    /// <summary>The support polygons: every grid cell, then every band element, then every strip.</summary>
    public int SupportCount => Supports.Length;

    /// <summary>The supports at least one band half lies on — the rows the band block is built from.</summary>
    public int BandSupportCount => Rows.Length;

    /// <summary>Unordered support pairs whose singular moments are cached (near and mid).</summary>
    public long CachedPairs { get; }

    /// <summary>Of those, the pairs served by a translation class along a straight run (R-pcm4-5).</summary>
    public long ClassPairs { get; }

    /// <summary>The number of translation classes.</summary>
    public int ClassCount => ClassA.Length;

    /// <summary>Of the cached pairs, those whose supports overlap and whose outer polygon is cut along the inner's edges.</summary>
    public long OverlappingPairs { get; }

    /// <summary>The smallest support edge, the extent and the remainder's ρ floor (as PlanarFill's own three).</summary>
    public double MinEdgeM { get; }

    /// <summary>The grid's smallest cell edge, or the band's smallest edge on a mesh with no grid cell (the grid's own
    /// minimum is then 0, and a table spaced on it is NaN everywhere: BST-12, RESOLVED.md).</summary>
    public double GridOrBandMinEdgeM => GridCores.MinCellEdgeM is > 0 and < double.PositiveInfinity ? GridCores.MinCellEdgeM : MinEdgeM;

    /// <inheritdoc cref="MinEdgeM"/>
    public double ExtentM { get; }

    /// <inheritdoc cref="MinEdgeM"/>
    public double RhoFloorM { get; }

    /// <summary>Wall clock of the band half of the core build (the grid's is not counted).</summary>
    public double BandCoreMs { get; }

    internal readonly Support[] Supports;
    internal readonly Half[] Halves;                 // 2 per basis, every basis
    internal readonly int[] SupportOfCell;           // grid cell or band element → its whole support
    internal readonly int[] HalfStart, HalfOf;       // CSR over supports: the halves (2·basis + side) lying on each
    internal readonly int Kernels;                   // 2, or 3 with the ρ core
    internal readonly int[] Rows;                    // the band-touched supports, ascending
    internal readonly int[] RowOf;                   // support → its row, or −1
    // cached pairs, CSR over rows: partner ascending, the slot of its singular moments, and its class or −1
    internal readonly int[] NearStart, NearPartner, NearSlot, NearClass;
    internal readonly double[] NearQ;                // 9·Kernels per slot: [kernel][i][j], the row support outer
    internal readonly int[] ClassA, ClassC;          // each class's representative pair

    /// <summary>The strips of grid cells the band meets over part of a side, and the grid's own (<see cref="PlanarStripSums"/>).</summary>
    internal readonly Lazy<PlanarStripSums?> StripSums;
    private readonly System.Threading.Lock _stripGate = new();
    private (object? Kernel, PlanarStripSums.Shifts? Shifts) _strips;

    /// <summary>One frequency's corrections, kept for the port's rows, which read the same kernel after the fill.</summary>
    internal PlanarStripSums.Shifts StripsAt(object kernel, Func<PlanarStripSums.Shifts> form)
    {
        lock (_stripGate) if (ReferenceEquals(_strips.Kernel, kernel)) return _strips.Shifts!;
        var made = form();
        lock (_stripGate) _strips = (kernel, made);
        return made;
    }

    /// <summary>PCM-6b — mesh cell → its index in <see cref="GridMesh"/>, or −1 for a band element.</summary>
    internal int[] GridCellOf { get; init; } = [];
    /// <summary>PCM-6b — mesh basis → its index in <see cref="GridMesh"/>, or −1 for a band basis.</summary>
    internal int[] GridBasisOf { get; init; } = [];
    /// <summary>PCM-6b — <see cref="GridMesh"/> cell → its mesh cell.</summary>
    internal int[] CellOfGrid { get; init; } = [];
    /// <summary>PCM-6b — <see cref="GridMesh"/> basis → its mesh basis.</summary>
    internal int[] BasisOfGrid { get; init; } = [];

    /// <summary>True when the basis is a grid basis (a rooftop or a via) rather than a band basis.</summary>
    internal bool IsGridBasis(int basis) => GridBasisOf[basis] >= 0;

    /// <summary>PCM-6b — MIM-8's shallow-image pulse moment of a cached support pair, per (slot, depth): geometry only,
    /// so it is integrated once per mesh and image depth whatever the frequency. Each fill's pairings keep only their own
    /// depths (<see cref="ShallowImageCore.KeepDepths"/>), so a fitted image that moves with frequency is not kept.</summary>
    internal readonly System.Collections.Concurrent.ConcurrentDictionary<(int Slot, Complex Depth), Complex> ShallowMemo = new();

    /// <summary>BST-13 — the cross-level direct term's 3×3 moments of an ordered support pair (outer, inner), per depth:
    /// geometry only, so integrated once per mesh whatever the frequency.</summary>
    internal readonly System.Collections.Concurrent.ConcurrentDictionary<(int S, int C, Complex Depth), Complex[]> DirectMemo = new();

    internal PlanarBandCores(PlanarMesh mesh, PlanarMesh grid, PlanarFillCores gridCores, PlanarFillSettings settings,
                             int gridCells, int gridBases, Support[] supports, Half[] halves, int[] supportOfCell,
                             int[] halfStart, int[] halfOf, int kernels, int[] rows, int[] rowOf,
                             int[] nearStart, int[] nearPartner, int[] nearSlot, int[] nearClass, double[] nearQ,
                             int[] classA, int[] classC, long classPairs, long overlapping,
                             double minEdge, double extent, double rhoFloor, double ms)
    {
        Mesh = mesh; GridMesh = grid; GridCores = gridCores; Settings = settings;
        GridCellCount = gridCells; GridBasisCount = gridBases;
        Supports = supports; Halves = halves; SupportOfCell = supportOfCell; HalfStart = halfStart; HalfOf = halfOf;
        Kernels = kernels; Rows = rows; RowOf = rowOf;
        NearStart = nearStart; NearPartner = nearPartner; NearSlot = nearSlot; NearClass = nearClass; NearQ = nearQ;
        ClassA = classA; ClassC = classC;
        StripSums = new(() => PlanarStripSums.ForBand(this));
        CachedPairs = nearPartner.LongLength; ClassPairs = classPairs; OverlappingPairs = overlapping;
        MinEdgeM = minEdge; ExtentM = extent; RhoFloorM = rhoFloor; BandCoreMs = ms;
    }

    /// <summary>One support polygon, with its own quadrature nodes for the rules that do not depend on the partner.</summary>
    internal sealed class Support
    {
        public required EmPoint[] Ring;
        public required int Cell;
        public int Layer;                                // PCM-6b — the level the support lies on
        public int Run = -1, Along = -1, Row = -1;      // R-pcm4-5, for a whole rotated rectangle
        public double Ox, Oy, Area, Diam, MinEdge;
        public double X0, Y0, X1, Y1;
        private readonly (double[] X, double[] Y, double[] W)?[] _nodes = new (double[], double[], double[])?[17];

        public void Init()
        {
            Area = PolygonIntegrals.Area(Ring, Ring[0].X, Ring[0].Y);
            Ox = Ring[0].X + PolygonIntegrals.AreaMoment(Ring, Ring[0].X, Ring[0].Y, alongX: true) / Area;
            Oy = Ring[0].Y + PolygonIntegrals.AreaMoment(Ring, Ring[0].X, Ring[0].Y, alongX: false) / Area;
            Diam = 0; MinEdge = double.PositiveInfinity;
            X0 = Y0 = double.PositiveInfinity; X1 = Y1 = double.NegativeInfinity;
            for (int i = 0; i < Ring.Length; i++)
            {
                var p = Ring[i]; var q = Ring[(i + 1) % Ring.Length];
                MinEdge = Math.Min(MinEdge, Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y)));
                foreach (var r in Ring) Diam = Math.Max(Diam, Math.Sqrt((r.X - p.X) * (r.X - p.X) + (r.Y - p.Y) * (r.Y - p.Y)));
                X0 = Math.Min(X0, p.X); Y0 = Math.Min(Y0, p.Y); X1 = Math.Max(X1, p.X); Y1 = Math.Max(Y1, p.Y);
            }
        }

        /// <summary>One panel of <paramref name="n"/>×<paramref name="n"/> Gauss nodes over the support, a triangle collapsed
        /// at a fixed vertex — for the smooth integrands (the remainder, and the mid and far singular rules), where
        /// PCM-1's collapse rule does not apply. Built once; the arrays are shared read-only.</summary>
        public (double[] X, double[] Y, double[] W) Nodes(int n)
        {
            if (n < _nodes.Length && _nodes[n] is { } hit) return hit;
            var list = PlanarBandFill.MapNodesOf(Ring, n);
            var made = (list.Select(t => t.X).ToArray(), list.Select(t => t.Y).ToArray(), list.Select(t => t.W).ToArray());
            if (n < _nodes.Length) _nodes[n] = made;
            return made;
        }

        /// <summary>Builds every node set the fill will ask for, so the parallel passes only read.</summary>
        public void Prepare(PlanarFillSettings st)
        {
            foreach (int n in new[] { st.RemainderNodesNear, st.RemainderNodesMid, st.RemainderNodesFar, st.MidNodes, st.FarNodes, st.NearNodes })
                Nodes(n);
        }
    }

    /// <summary>One half: its support, the 2×3 coefficients over the support's φ, and its pulse.</summary>
    internal readonly struct Half
    {
        public readonly int Support;
        public readonly int Basis;
        public readonly double Div;
        public readonly double F0, F1, F2, F3, F4, F5;   // row x: F0..F2, row y: F3..F5

        public Half(int support, int basis, double div, PlanarAffineCurrent c)
        {
            Support = support; Basis = basis; Div = div;
            F0 = c.C0x; F1 = c.Mxx; F2 = c.Mxy; F3 = c.C0y; F4 = c.Myx; F5 = c.Myy;
        }
    }
}

/// <summary>
/// <b>PCM-4 — the band fill.</b> <see cref="BuildCores"/> once per mesh, <see cref="FillLower"/> per frequency; see the file
/// header for the construction.
/// </summary>
public static partial class PlanarBandFill
{
    /// <summary>PCM-1's rule for a self or touching band pair: geometric outer panels, this many levels toward each end…</summary>
    public const int TouchingLevels = 2;

    /// <summary>…and this many Gauss nodes per panel per axis (geo2×n6, 1,296 outer points).</summary>
    public const int TouchingNodes = 6;

    private const long RowBudgetBytes = 256L << 20;

    /// <summary>How a support pair is integrated.</summary>
    internal enum PairRule : byte
    {
        /// <summary>The same support: geo2×n6, remainder at the near rule.</summary>
        Self,
        /// <summary>Touching or overlapping (τ &lt; NearRatio, sharing boundary): geo2×n6, remainder at the near rule.</summary>
        Touching,
        /// <summary>τ &lt; NearRatio but apart: geo2×n6, remainder at the MID rule — PCM-1's remainder table measured a
        /// separated triangle pair at half a size to 1.4e-9 with four nodes; the conical kink that needs eight is on the
        /// diagonal of a self or touching pair only.</summary>
        NearApart,
        /// <summary>τ &lt; FarRatio: MidNodes, one panel.</summary>
        Mid,
        /// <summary>FarNodes, one panel.</summary>
        Far,
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The cores
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The frequency-independent half. Validates the mesh (<see cref="PlanarBandMesh.Validate"/>) and refuses by name
    /// what this brief does not build.
    /// </summary>
    /// <param name="geometryOnlyGrid">PCM-6b — the accelerated solve's form: the grid part's cores are
    /// <see cref="PlanarFill.BuildGeometryOnlyCores"/>' O(N) shape, as the accelerator's are on a grid mesh; the dense
    /// fills refuse such cores by name.</param>
    public static PlanarBandCores BuildCores(PlanarMesh mesh, PlanarFillSettings? settings = null,
                                             bool geometryOnlyGrid = false)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var st = settings ?? PlanarFillSettings.Default;
        Refuse(mesh);
        if (PlanarBandMesh.Validate(mesh) is { } why)
            throw new ArgumentException("This band mesh is not well formed: " + why + ".", nameof(mesh));

        // PCM-6b — the grid part is every grid cell and every grid basis (vias included), in the mesh's own order. On one
        // level they are PREFIXES (D4: a level's band follows its grid) and the grid mesh is the same objects; on several
        // levels each level's band sits between its grid and the next level's, so the grid mesh renumbers its cells and its
        // bases name them by the new numbers. Either way the grid block is FillLower's / FillMultiLevelLower's on it.
        // PCM-7 — on a local-grid mesh a wall region can meet a BLOCK whose grid rooftops all cross refinement steps (strips),
        // so its whole rectangle is a support only because a wall region's edge basis names it: the grid fill never sees it
        // (the support mesh below is built from grid bases), and it is filled as the band's
        var (grid, gridCellOf, gridBasisOf, cellOfGrid, basisOfGrid) = GridPart(mesh, referencedOnly: mesh.BlockSource is not null);
        int gridCells = cellOfGrid.Length, gridBases = basisOfGrid.Length;
        if (mesh.BlockSource is { } source)
        {
            // PCM-6 — on a local-grid mesh the grid block is the support mesh of the SOURCE's grid part: the same supports
            // in the same order (band elements sort after a level's grid cells, band bases after its grid bases), and a
            // BlockSource of its own, so the grid fill and its Gram read the block mesh exactly as a mesh with no band does.
            var gridSource = GridPart(source).Grid;
            grid = PlanarLocalGridFill.SupportMesh(gridSource);
            if (grid.Cells.Count != gridCells || grid.Bases.Count != gridBases)
                throw new InvalidOperationException(
                    $"The support mesh of the band mesh's grid part has {grid.Cells.Count} cells and {grid.Bases.Count} " +
                    $"bases where the band mesh's grid part has {gridCells} and {gridBases}; the two orders disagree.");
            for (int g = 0; g < gridCells; g++)
            {
                var a = grid.Cells[g]; var b = mesh.Cells[cellOfGrid[g]];
                if (a.LayerIndex != b.LayerIndex || a.XMin != b.XMin || a.XMax != b.XMax || a.YMin != b.YMin || a.YMax != b.YMax)
                    throw new InvalidOperationException(
                        $"Support {g} of the band mesh's grid part is not the band mesh's grid support {cellOfGrid[g]}; the two " +
                        "orders disagree.");
            }
        }
        var gridCores = geometryOnlyGrid ? PlanarFill.BuildGeometryOnlyCores(grid, st) : PlanarFill.BuildCores(grid, st);

        var sw = Stopwatch.StartNew();
        int m = mesh.Cells.Count, n = mesh.Bases.Count;

        // ── supports: every grid cell, then every band element, then every strip, in generation order ─────────
        var supports = new List<PlanarBandCores.Support>(m + 2 * (n - gridBases));
        var supportOfCell = new int[m];
        for (int c = 0; c < m; c++)
        {
            var cell = mesh.Cells[c];
            EmPoint[] ring = cell.Shape is { } sh
                ? sh.Ring.ToArray()
                : [new(cell.XMin, cell.YMin), new(cell.XMax, cell.YMin), new(cell.XMax, cell.YMax), new(cell.XMin, cell.YMax)];
            var s = new PlanarBandCores.Support { Ring = ring, Cell = c, Layer = cell.LayerIndex };
            if (cell.Shape is { Kind: PlanarElementKind.RotatedRectangle, Run: >= 0 } rr)
            { s.Run = rr.Run; s.Along = rr.Along; s.Row = rr.Row; }
            s.Init();
            supportOfCell[c] = supports.Count;
            supports.Add(s);
        }

        // A strip is found again by its cell and its face points — a lookup, never iterated (R-msh-2).
        var stripIds = new Dictionary<(int, double, double, double, double), int>();
        var halves = new PlanarBandCores.Half[2 * n];
        for (int i = 0; i < n; i++)
        {
            // PCM-6b — a via has no in-plane half; its block with the band is the mixed block's (FillMultiLevelLower).
            if (mesh.Bases[i].Direction == PlanarBasisDirection.Z)
            {
                halves[2 * i] = halves[2 * i + 1] = new PlanarBandCores.Half(-1, i, 0, default);
                continue;
            }
            var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, mesh.Bases[i]);
            halves[2 * i]     = new PlanarBandCores.Half(SupportFor(ha), i, ha.Divergence, ha.Current);
            halves[2 * i + 1] = new PlanarBandCores.Half(SupportFor(hb), i, hb.Divergence, hb.Current);
        }

        int SupportFor(PlanarBasisHalf h)
        {
            if (h.IsWholeCell) return supportOfCell[h.CellIndex];
            var r = h.Ring;
            var key = (h.CellIndex, r[0].X, r[0].Y, r[1].X, r[1].Y);
            if (stripIds.TryGetValue(key, out int id)) return id;
            var s = new PlanarBandCores.Support { Ring = r.ToArray(), Cell = h.CellIndex, Layer = mesh.Cells[h.CellIndex].LayerIndex };
            s.Init();
            stripIds[key] = supports.Count;
            supports.Add(s);
            return supports.Count - 1;
        }

        var sup = supports.ToArray();
        int ns = sup.Length;
        double minEdge = double.PositiveInfinity, x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        foreach (var s in sup)
        {
            minEdge = Math.Min(minEdge, s.MinEdge);
            x0 = Math.Min(x0, s.X0); y0 = Math.Min(y0, s.Y0); x1 = Math.Max(x1, s.X1); y1 = Math.Max(y1, s.Y1);
        }
        double extent = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        double rhoFloor = st.RhoFloorFraction * minEdge;
        PlanarFill.ForRowsOf(st, ns, i => sup[i].Prepare(st));

        // ── halves per support (CSR), and the band-touched supports ─────────────────────────────────────────────
        var halfCount = new int[ns + 1];
        int placed = 0;
        for (int h = 0; h < 2 * n; h++)
            if (halves[h].Support >= 0) { halfCount[halves[h].Support + 1]++; placed++; }
        for (int i = 0; i < ns; i++) halfCount[i + 1] += halfCount[i];
        var halfStart = (int[])halfCount.Clone();
        var fill = (int[])halfCount.Clone();
        var halfOf = new int[placed];
        for (int h = 0; h < 2 * n; h++)
            if (halves[h].Support >= 0) halfOf[fill[halves[h].Support]++] = h;

        var rowOf = new int[ns];
        Array.Fill(rowOf, -1);
        var rows = new List<int>();
        for (int i = 0; i < ns; i++)
            for (int k = halfStart[i]; k < halfStart[i + 1]; k++)
                if (gridBasisOf[halves[halfOf[k]].Basis] < 0) { rowOf[i] = rows.Count; rows.Add(i); break; }

        // ── the near and mid pairs, once per unordered pair; a translation class once per class ───────────────
        bool wantRad = st.Order >= PlanarExtractionOrder.Linear;
        int kernels = wantRad ? 3 : 2, q9 = 9 * kernels;
        var rowArr = rows.ToArray();
        var partnerLists = new int[rowArr.Length][];
        PlanarFill.ForRowsOf(st, rowArr.Length, r =>
        {
            int a = rowArr[r];
            var list = new List<int>();
            for (int c = 0; c < ns; c++)
            {
                if (rowOf[c] >= 0 && c < a) continue;              // that pair is row c's
                if (RuleOf(sup[a], sup[c], a == c, st) <= PairRule.Mid) list.Add(c);
            }
            partnerLists[r] = [.. list];
        });

        // classes and slots, serially in row order so the numbering is deterministic
        var classOf = new Dictionary<(int, int, int, int), int>();
        var classA = new List<int>(); var classC = new List<int>();
        var start = new int[rowArr.Length + 1];
        for (int r = 0; r < rowArr.Length; r++) start[r + 1] = start[r] + partnerLists[r].Length;
        int total = start[^1];
        var partner = new int[total];
        var slot = new int[total];
        var cls = new int[total];
        var slotPair = new List<(int A, int C)>();
        var classSlot = new List<int>();
        long classPairs = 0;
        for (int r = 0; r < rowArr.Length; r++)
        {
            int a = rowArr[r];
            for (int k = 0; k < partnerLists[r].Length; k++)
            {
                int c = partnerLists[r][k], p = start[r] + k;
                partner[p] = c;
                cls[p] = -1;
                var sa = sup[a]; var sc = sup[c];
                if (a != c && sa.Run >= 0 && sa.Run == sc.Run && sa.Layer == sc.Layer)
                {
                    var key = (sa.Run, sc.Along - sa.Along, sa.Row, sc.Row);
                    if (!classOf.TryGetValue(key, out int id))
                    {
                        id = classA.Count; classOf[key] = id; classA.Add(a); classC.Add(c);
                        slotPair.Add((a, c));
                        cls[p] = id; slot[p] = slotPair.Count - 1;
                        // the class's slot is the representative's
                        classSlot.Add(slot[p]);
                    }
                    else { cls[p] = id; slot[p] = classSlot[id]; classPairs++; }
                    continue;
                }
                slot[p] = slotPair.Count;
                slotPair.Add((a, c));
            }
        }

        var nearQ = new double[(long)slotPair.Count * q9];
        long overlapping = 0;
        PlanarFill.ForRowsOf(st, slotPair.Count, i =>
        {
            var (a, c) = slotPair[i];
            if (SingularMoments(sup[a], sup[c], a == c, st, wantRad, nearQ.AsSpan((int)((long)i * q9), q9)))
                Interlocked.Increment(ref overlapping);
        });

        return new PlanarBandCores(mesh, grid, gridCores, st, gridCells, gridBases, sup, halves, supportOfCell,
                                   halfStart, halfOf, kernels, rowArr, rowOf, start, partner, slot, cls, nearQ,
                                   [.. classA], [.. classC], classPairs, overlapping, minEdge, extent, rhoFloor,
                                   sw.Elapsed.TotalMilliseconds)
        {
            GridCellOf = gridCellOf, GridBasisOf = gridBasisOf, CellOfGrid = cellOfGrid, BasisOfGrid = basisOfGrid,
        };
    }

    /// <summary>
    /// <b>PCM-6b — the grid part of a band mesh</b>: its grid cells and grid bases (vias included) in the mesh's own order,
    /// as a mesh of their own, and the maps between the two numberings. On one level the grid part is a prefix of both
    /// lists and the grid mesh holds the very same objects; otherwise every grid basis's cells are renumbered.
    /// </summary>
    internal static (PlanarMesh Grid, int[] GridCellOf, int[] GridBasisOf, int[] CellOfGrid, int[] BasisOfGrid)
        GridPart(PlanarMesh mesh, bool referencedOnly = false)
    {
        int m = mesh.Cells.Count, n = mesh.Bases.Count;
        bool[]? named = null;
        if (referencedOnly)
        {
            named = new bool[m];
            foreach (var b in mesh.Bases)
                if (!b.IsEdge && !b.IsWall && !PlanarBandMesh.IsBandVertical(mesh, b)) { named[b.CellA] = true; named[b.CellB] = true; }
        }
        var gridCellOf = new int[m];
        var cellOfGrid = new List<int>(m);
        for (int c = 0; c < m; c++)
        {
            gridCellOf[c] = mesh.Cells[c].IsBand || named?[c] == false ? -1 : cellOfGrid.Count;
            if (gridCellOf[c] >= 0) cellOfGrid.Add(c);
        }
        var gridBasisOf = new int[n];
        var basisOfGrid = new List<int>(n);
        for (int b = 0; b < n; b++)
        {
            // PCM-7 — a wall names band elements and is filled by AddWallBlock, so it is not the grid's
            // BST-9 spike — a post's vertical on two band elements is filled by AddBandVerticalBlock, so it is not either
            gridBasisOf[b] = mesh.Bases[b].IsEdge || mesh.Bases[b].IsWall || PlanarBandMesh.IsBandVertical(mesh, mesh.Bases[b])
                ? -1 : basisOfGrid.Count;
            if (gridBasisOf[b] >= 0) basisOfGrid.Add(b);
        }
        bool prefix = true;
        for (int g = 0; g < cellOfGrid.Count && prefix; g++) prefix = cellOfGrid[g] == g;
        for (int g = 0; g < basisOfGrid.Count && prefix; g++) prefix = basisOfGrid[g] == g;

        var cells = cellOfGrid.Select(c => mesh.Cells[c]).ToArray();
        var bases = prefix
            ? basisOfGrid.Select(b => mesh.Bases[b]).ToArray()
            : basisOfGrid.Select(b => mesh.Bases[b] with
              {
                  CellA = gridCellOf[mesh.Bases[b].CellA],
                  CellB = gridCellOf[mesh.Bases[b].CellB],
              }).ToArray();
        if (!prefix)
            foreach (var b in bases)
                if (b.CellA < 0 || b.CellB < 0)
                    throw new InvalidOperationException("A grid basis of this band mesh names a band element; the band " +
                                                        "mesh's grid and band parts are not separable.");
        var grid = new PlanarMesh(cells, bases, mesh.LayerNames, mesh.GridX, mesh.GridY)
        { Films = mesh.Films, Stacks = mesh.Stacks };
        return (grid, gridCellOf, gridBasisOf, [.. cellOfGrid], [.. basisOfGrid]);
    }

    /// <summary>The mesh shapes this brief does not fill, refused by name.</summary>
    private static void Refuse(PlanarMesh mesh)
    {
        if (mesh.Merge is not null)
            throw new PlanarBandRefusedException("rooftop merging");
        foreach (var c in mesh.Cells)
        {
            if (c.IsCut) throw new PlanarBandRefusedException("a cut cell beside a band");
            // PCM-6 — a local-grid mesh is filled on its SUPPORT mesh (PlanarLocalGridFill.SupportMesh), whose blocks are
            // supports of their own; the band ring is kept elementary, so no band half lies on one. A block mesh handed
            // here directly is still refused: its segment rooftops are the support mesh's to resolve.
            if (c.IsBlock && mesh.BlockSource is null) throw new PlanarBandRefusedException("the local grid");
        }
        foreach (var b in mesh.Bases)
            if (b.IsSegment) throw new PlanarBandRefusedException("the local grid");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The matrix at one frequency
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>The Galerkin matrix's lower triangle at one angular frequency.</b> The grid block is today's
    /// <see cref="PlanarFill.FillLower"/> on the grid sub-mesh, copied; the band rows are filled here, conductor loss
    /// included (R-pcm4-7).
    ///
    /// <para>Every unordered support pair with a band half on either side is integrated ONCE, in parallel over rows of
    /// supports and a bounded number of rows at a time; its contributions are then scattered serially, in row order, into
    /// every entry whose halves lie on that pair. Each half pair lands in exactly one stored entry, so Z is
    /// complex-symmetric by storage, and the serial scatter keeps the sums' order fixed whatever the thread count.</para>
    /// </summary>
    public static BlockLowerMatrix FillLower(PlanarBandCores cores, PlanarKernelTerms termsA, PlanarKernelTerms termsQ,
                                             double omega)
    {
        ArgumentNullException.ThrowIfNull(cores);
        ArgumentNullException.ThrowIfNull(termsA);
        ArgumentNullException.ThrowIfNull(termsQ);
        var z = new BlockLowerMatrix(cores.Mesh.Bases.Count);
        if (cores.GridBasisCount > 0)
            CopyGridBlock(z, cores, PlanarFill.FillLower(cores.GridCores, termsA, termsQ, omega));
        FillBandRows(z, cores, BandPairings.Single(cores, termsA, termsQ), omega);
        AddBandSurfaceImpedance(z, cores, omega);
        return z;
    }

    /// <summary>The grid block, filled on the grid mesh, copied into its own rows and columns of the band mesh's matrix:
    /// column by column on one level (the grid part is a prefix), entry by entry through the map otherwise.</summary>
    private static void CopyGridBlock(BlockLowerMatrix z, PlanarBandCores cores, BlockLowerMatrix g)
    {
        int ng = cores.GridBasisCount;
        var map = cores.BasisOfGrid;
        if (map[ng - 1] == ng - 1)
        {
            for (int j = 0; j < ng; j++)
                g.Column(j).CopyTo(z.Column(j));
            return;
        }
        for (int j = 0; j < ng; j++)
        {
            var col = g.Column(j);
            int mj = map[j];
            for (int i = j; i < ng; i++) z.Lower(map[i], mj) = col[i - j];
        }
    }

    /// <summary>
    /// <b>The band rows</b>: every support pair with a band half on either side, each taking the kernel of its own
    /// (level, level) pairing from <paramref name="pr"/>. See <see cref="FillLower"/>.
    /// </summary>
    private static void FillBandRows(BlockLowerMatrix z, PlanarBandCores cores, BandPairings pr, double omega)
    {
        var st = cores.Settings;
        Complex sv = Complex.ImaginaryOne * omega * EmConstants.Mu0;
        Complex ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
        var sup = cores.Supports;
        int ns = sup.Length, q9 = 9 * cores.Kernels;

        // ── R-pcm4-5: each translation class's kernel once, on its representative ────────────────────────────
        int nc = cores.ClassCount;
        var classKa = new Complex[9 * nc];
        var classKq = new Complex[nc];
        PlanarFill.ForRowsOf(st, nc, c =>
        {
            int a = cores.ClassA[c], b = cores.ClassC[c];
            int r = cores.RowOf[a], p = Array.BinarySearch(cores.NearPartner, cores.NearStart[r], cores.NearStart[r + 1] - cores.NearStart[r], b);
            classKq[c] = PairKernel(cores, a, b, pr, cores.NearSlot[p], cores.NearQ.AsSpan(cores.NearSlot[p] * q9, q9),
                                    classKa.AsSpan(9 * c, 9));
        });

        var strips = pr.Strips;

        // ── rows of supports, a bounded number at a time ──────────────────────────────────────────────────────
        var rows = cores.Rows;
        int chunk = (int)Math.Clamp(RowBudgetBytes / Math.Max(1L, 160L * ns), 1, 256);
        for (int r0 = 0; r0 < rows.Length; r0 += chunk)
        {
            int r1 = Math.Min(rows.Length, r0 + chunk);
            var ka = new Complex[r1 - r0][];
            var kq = new Complex[r1 - r0][];
            PlanarFill.ForRowsOf(st, r1 - r0, rr =>
            {
                int r = r0 + rr, a = rows[r];
                var rowA = new Complex[9 * ns];
                var rowQ = new Complex[ns];
                var scratch = new double[q9];
                int p = cores.NearStart[r], p1 = cores.NearStart[r + 1];
                for (int c = 0; c < ns; c++)
                {
                    if (cores.RowOf[c] >= 0 && c < a) continue;
                    if (p < p1 && cores.NearPartner[p] == c)
                    {
                        int cl = cores.NearClass[p];
                        if (cl >= 0)
                        {
                            classKa.AsSpan(9 * cl, 9).CopyTo(rowA.AsSpan(9 * c, 9));
                            rowQ[c] = classKq[cl];
                        }
                        else
                            rowQ[c] = PairKernel(cores, a, c, pr, cores.NearSlot[p],
                                                 cores.NearQ.AsSpan(cores.NearSlot[p] * q9, q9), rowA.AsSpan(9 * c, 9));
                        p++;
                        continue;
                    }
                    Array.Clear(scratch);
                    SingularMoments(sup[a], sup[c], false, st, cores.Kernels > 2, scratch);
                    rowQ[c] = PairKernel(cores, a, c, pr, -1, scratch, rowA.AsSpan(9 * c, 9));
                }
                if (strips is not null)
                    for (int c = 0; c < ns; c++)
                        if (cores.RowOf[c] < 0 || c >= a) rowQ[c] += strips.Of(a, c) * (sup[a].Area * sup[c].Area);
                ka[rr] = rowA; kq[rr] = rowQ;
            });

            // the scatter, serially in row order
            for (int rr = 0; rr < r1 - r0; rr++)
            {
                int a = rows[r0 + rr];
                var rowA = ka[rr]; var rowQ = kq[rr];
                for (int x = cores.HalfStart[a]; x < cores.HalfStart[a + 1]; x++)
                {
                    var h = cores.Halves[cores.HalfOf[x]];
                    for (int c = 0; c < ns; c++)
                    {
                        if (cores.RowOf[c] >= 0 && c < a) continue;
                        for (int y = cores.HalfStart[c]; y < cores.HalfStart[c + 1]; y++)
                        {
                            var k = cores.Halves[cores.HalfOf[y]];
                            if (cores.IsGridBasis(h.Basis) && cores.IsGridBasis(k.Basis)) continue;   // the grid block's
                            if (a == c && h.Basis < k.Basis) continue;          // the same support: each pair once
                            var v = Pair(h, k, rowA, rowQ, c, sv, ss);
                            // a basis's own two halves on two supports: Z_ii holds P(h₀,h₁) AND P(h₁,h₀), and this
                            // unordered pair is visited once
                            if (a != c && h.Basis == k.Basis) v *= 2;
                            z.Lower(Math.Max(h.Basis, k.Basis), Math.Min(h.Basis, k.Basis)) += v;
                        }
                    }
                }
            }
        }
    }

    /// <summary>One half pair's whole contribution, h on the row (outer) support and k on support <paramref name="c"/>.</summary>
    private static Complex Pair(in PlanarBandCores.Half h, in PlanarBandCores.Half k, Complex[] ka, Complex[] kq, int c,
                                Complex sv, Complex ss)
    {
        int o = 9 * c;
        Complex t = Row(h.F0, h.F1, h.F2, k.F0, k.F1, k.F2, ka, o) + Row(h.F3, h.F4, h.F5, k.F3, k.F4, k.F5, ka, o);
        return sv * t + ss * (h.Div * k.Div) * kq[c];
    }

    private static Complex Row(double a0, double a1, double a2, double b0, double b1, double b2, Complex[] K, int o)
        => a0 * (b0 * K[o] + b1 * K[o + 1] + b2 * K[o + 2])
         + a1 * (b0 * K[o + 3] + b1 * K[o + 4] + b2 * K[o + 5])
         + a2 * (b0 * K[o + 6] + b1 * K[o + 7] + b2 * K[o + 8]);

    /// <summary>
    /// One ordered support pair's kernel (s outer, c inner) from its singular moments <paramref name="Q"/>: the vector
    /// kernel's 3×3 into <paramref name="ka"/> and the scalar kernel's pulse entry returned, each the extracted terms plus
    /// the remainder.
    /// </summary>
    internal static Complex PairKernel(PlanarBandCores cores, int s, int c, BandPairings pr, int slot,
                                      ReadOnlySpan<double> Q, Span<Complex> ka)
    {
        var st = cores.Settings;
        var a = cores.Supports[s];
        var sc = cores.Supports[c];
        var p = pr.At(a.Layer, sc.Layer);
        var ta = p.A;
        var rule = RuleOf(a, sc, s == c, st);
        // MIM-8 — a pairing with shallow images takes the treated view for the pairs whose ρ range reaches the peak (the
        // near and mid tiers, τ < FarRatio, as LevelPotentialEntry's) and the untreated one beyond; one level over one
        // slab has no shallow image and the two views are one object.
        bool near = p.Shallow.Count > 0 && rule <= PairRule.Mid;
        var tq = near ? p.Q : p.QFar;
        bool wantRad = cores.Kernels > 2;
        Span<Complex> ra = stackalloc Complex[9];
        // BST-13 — where the band's elements are larger than the grid's cells, near and mid pairs take the vector kernel with
        // its images shallower than half an element out of the remainder, and those back in closed form over the two polygons
        bool direct = p.ANear is not null && rule <= PairRule.Mid;
        if (direct) ta = p.ANear!;
        Complex rq = RemainderMoments(a, sc, RemainderNodes(rule, st), direct ? p.RemANear! : p.RemA,
                                      near ? p.RemQ : p.RemQFar, ra);
        if (direct)
            foreach (var im in p.ADirect)
            {
                var m = cores.DirectMemo.GetOrAdd((s, c, im.Depth), _ =>
                {
                    var d = new Complex[9];
                    DirectMoments(a, sc, s == c, st, im.Depth, d);
                    return d;
                });
                Complex k4 = im.Amplitude / (4.0 * Math.PI);
                for (int k = 0; k < 9; k++) ra[k] += k4 * m[k];
            }

        double aa = a.Area * sc.Area;
        for (int k = 0; k < 9; k++)
        {
            Complex v = ta.Inverse * Q[k] + ta.Log * Q[9 + k] + ra[k];
            if (wantRad && ta.ExtractsLinear) v += ta.Linear * Q[18 + k];
            ka[k] = v;
        }
        if (ta.ExtractsConstant) ka[0] += ta.Constant * aa;

        // PCM-7b — a pair of whole grid cells takes the grid fill's own P, so a band half on a grid cell and a grid half
        // see that cell pair's potential bit for bit as the grid block does (RESOLVED.md §PCM-7b)
        if (pr.GridMoment(cores, s, c) is { } g) return g;
        Complex w = tq.Inverse * Q[0] + tq.Log * Q[9] + rq;
        if (wantRad && tq.ExtractsLinear) w += tq.Linear * Q[18];
        if (tq.ExtractsConstant) w += tq.Constant * aa;
        if (near) w += ShallowPulse(cores, s, c, slot, p.Shallow);
        return w;
    }

    /// <summary>
    /// <b>G4's instrument — one entry Z[i, j] integrated afresh with basis <paramref name="i"/>'s halves as the OUTER
    /// supports</b>, no cache, no class, conductor loss included. The fill stores each entry once, so Z is symmetric by
    /// storage and an asymmetry would be dropped rather than detected; comparing this with its own transpose is what
    /// measures the reciprocity of the band's integration.
    /// </summary>
    internal static Complex EntryAt(PlanarBandCores cores, int i, int j, PlanarKernelTerms termsA,
                                    PlanarKernelTerms termsQ, double omega)
        => EntryAt(cores, i, j, BandPairings.Single(cores, termsA, termsQ), omega);

    /// <summary>PCM-6b — <see cref="EntryAt(PlanarBandCores, int, int, PlanarKernelTerms, PlanarKernelTerms, double)"/>
    /// with every support pair taking its own (level, level) pairing, shallow images included: the cross-level
    /// reciprocity instrument. Horizontal bases only.</summary>
    internal static Complex EntryAt(PlanarBandCores cores, int i, int j, BandPairings pr, double omega)
    {
        var st = cores.Settings;
        Complex sv = Complex.ImaginaryOne * omega * EmConstants.Mu0;
        Complex ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
        var q = new double[9 * cores.Kernels];
        var ka = new Complex[9 * cores.SupportCount];
        var kq = new Complex[cores.SupportCount];
        Complex z = Complex.Zero;
        for (int hi = 0; hi < 2; hi++)
        {
            var h = cores.Halves[2 * i + hi];
            for (int hj = 0; hj < 2; hj++)
            {
                var k = cores.Halves[2 * j + hj];
                Array.Clear(q);
                SingularMoments(cores.Supports[h.Support], cores.Supports[k.Support], h.Support == k.Support, st,
                                cores.Kernels > 2, q);
                kq[k.Support] = PairKernel(cores, h.Support, k.Support, pr, -1, q, ka.AsSpan(9 * k.Support, 9));
                if (pr.Strips is { } strips)
                    kq[k.Support] += strips.Of(h.Support, k.Support) * (cores.Supports[h.Support].Area * cores.Supports[k.Support].Area);
                z += Pair(h, k, ka, kq, k.Support, sv, ss);
            }
        }
        if (PlanarConductorLoss.TableFor(st.ConductorLoss, cores.Mesh, omega) is { } zs)
        {
            var mesh = cores.Mesh;
            for (int hi = 0; hi < 2; hi++)
                for (int hj = 0; hj < 2; hj++)
                {
                    var h = cores.Halves[2 * i + hi]; var k = cores.Halves[2 * j + hj];
                    int cell = cores.Supports[h.Support].Cell;
                    if (cell != cores.Supports[k.Support].Cell) continue;
                    z += zs[mesh.SheetClassOf(mesh.Cells[cell])] * Overlap(cores, h, k);
                }
        }
        return z;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The scalar potential over CELLS (the static fill's P)
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>D4's <c>P</c> over every CELL of a band mesh</b> — grid cells and band elements — in
    /// <see cref="PlanarFill.ScalarPotentialMatrix(PlanarFillCores, PlanarKernelTerms)"/>'s normalisation (area-averaged,
    /// constant core 1). The grid block is that method's, copied; the band rows are the elements' pulse moments. This is
    /// what a static capacitance solve on a band mesh factors.
    /// </summary>
    public static Mat<Complex> ScalarPotentialMatrix(PlanarBandCores cores, PlanarKernelTerms termsQ)
    {
        ArgumentNullException.ThrowIfNull(cores);
        ArgumentNullException.ThrowIfNull(termsQ);
        var mesh = cores.Mesh;
        var st = cores.Settings;
        int m = mesh.Cells.Count, mg = cores.GridCellCount;
        var t = termsQ.With(st.Order, cores.RhoFloorM);
        if (t.StaticShallowSplit(mesh, st).Removed.Count > 0)
            throw new PlanarBandRefusedException("the static potential with shallow images");

        var p = new Mat<Complex>(m, m);
        var cellOf = cores.CellOfGrid;
        if (mg > 0)
        {
            var g = PlanarFill.ScalarPotentialMatrix(cores.GridCores, termsQ);
            for (int j = 0; j < mg; j++)
                for (int i = 0; i < mg; i++) p[cellOf[i], cellOf[j]] = g[i, j];
        }

        var rem = RemainderOf(t, cores);
        var sup = cores.Supports;
        bool wantRad = cores.Kernels > 2;
        int q9 = 9 * cores.Kernels;
        var bandCells = Enumerable.Range(0, m).Where(c => cores.GridCellOf[c] < 0).ToArray();
        PlanarFill.ForRowsOf(st, bandCells.Length, ii =>
        {
            int a = bandCells[ii];
            int s = cores.SupportOfCell[a];
            var sa = sup[s];
            var q = new double[q9];
            for (int c = 0; c < m; c++)
            {
                if (cores.GridCellOf[c] < 0 && c > a) continue;     // that band pair is row c's
                int sc = cores.SupportOfCell[c];
                var sb = sup[sc];
                // the pulse moments are the same either way round; a near or mid pair's are cached by the cores
                ReadOnlySpan<double> Q;
                if (CachedSlot(cores, s, sc) is { } slot) Q = cores.NearQ.AsSpan(slot * q9, q9);
                else
                {
                    Array.Clear(q);
                    SingularMoments(sa, sb, a == c, st, wantRad, q);
                    Q = q;
                }
                Complex r = RemainderPulse(sa, sb, RemainderNodes(RuleOf(sa, sb, a == c, st), st), rem);
                double aa = sa.Area * sb.Area;
                Complex v = (t.Inverse * Q[0] + t.Log * Q[9] + r) / aa;
                if (wantRad && t.ExtractsLinear) v += t.Linear * Q[18] / aa;
                if (t.ExtractsConstant) v += t.Constant;
                p[a, c] = v;
                p[c, a] = v;
            }
        });
        return p;
    }

    /// <summary>
    /// <b>PCM-6 — D4's cell-pulse potential <c>P[cellA, cellB]</c> at one frequency, on demand</b>, over every cell of a
    /// band mesh: what the grounded edge port (<see cref="PlanarGroundedEdgePort"/>) reads to remove a port rooftop's
    /// outer pulse. A pair of grid cells is <paramref name="grid"/>'s own value — the grid fill's on-demand P, so the
    /// pulse removed there is the pulse the grid block assembled — and a pair with a band element is
    /// <see cref="ScalarPotentialMatrix(PlanarBandCores, PlanarKernelTerms)"/>'s band-row arithmetic with the frequency's
    /// terms, memoised. Single-level only, as the band fill is.
    /// </summary>
    public static Func<int, int, Complex> PulsePotential(PlanarBandCores cores, PlanarKernelTerms termsQ,
                                                         Func<int, int, Complex> grid)
    {
        ArgumentNullException.ThrowIfNull(cores);
        ArgumentNullException.ThrowIfNull(termsQ);
        ArgumentNullException.ThrowIfNull(grid);
        return PulsePotential(cores, BandPairings.Single(cores, null, termsQ), grid);
    }

    /// <summary>
    /// <b>PCM-6b — the same on-demand P on several levels</b>: a pair of grid cells is <paramref name="grid"/>'s value
    /// (called with GRID-mesh cell indices — the multi-level grid fill's own pulse), and a pair with a band element takes
    /// its own (level, level) pairing, MIM-8's shallow images included, exactly as the band rows do.
    /// </summary>
    internal static Func<int, int, Complex> PulsePotential(PlanarBandCores cores, BandPairings pr,
                                                           Func<int, int, Complex> grid)
    {
        _ = pr.Strips;
        var gridOf = cores.GridCellOf;
        var memo = new System.Collections.Concurrent.ConcurrentDictionary<long, Complex>();
        return (i, j) =>
        {
            if (gridOf[i] >= 0 && gridOf[j] >= 0) return grid(gridOf[i], gridOf[j]);
            int a = Math.Max(i, j), c = Math.Min(i, j);
            long key = (long)a << 32 | (uint)c;
            if (memo.TryGetValue(key, out var hit)) return hit;
            var v = BandPulseAt(cores, pr, a, c, treat: true);
            memo[key] = v;
            return v;
        };
    }

    /// <summary>
    /// The band's own arithmetic for the cell-pulse potential of any two cells (a ≥ c) — what <see cref="PulsePotential"/>
    /// reads for a pair with a band element. <paramref name="treat"/> = false takes the UNTREATED terms for a pair the
    /// shallow images reach, which is what reusing a plain decomposition would do; PCM-6b's gate 4 measures the difference.
    /// </summary>
    internal static Complex BandPulseAt(PlanarBandCores cores, BandPairings pr, int a, int c, bool treat)
    {
        var st = cores.Settings;
        var sup = cores.Supports;
        bool wantRad = cores.Kernels > 2;
        int q9 = 9 * cores.Kernels;
        int s = cores.SupportOfCell[a], sc = cores.SupportOfCell[c];
        if (st.CloseFaces) InRowOrder(cores, ref s, ref sc);
        var sa = sup[s]; var sb = sup[sc];
        var q = new double[q9];
        ReadOnlySpan<double> Q;
        int? slot = CachedSlot(cores, s, sc);
        if (slot is { } sl) Q = cores.NearQ.AsSpan(sl * q9, q9);
        else
        {
            SingularMoments(sa, sb, a == c, st, wantRad, q);
            Q = q;
        }
        var p = pr.At(sa.Layer, sb.Layer);
        var rule = RuleOf(sa, sb, a == c, st);
        bool near = treat && p.Shallow.Count > 0 && rule <= PairRule.Mid;
        var t = near ? p.Q : p.QFar;
        Complex r = RemainderPulse(sa, sb, RemainderNodes(rule, st), near ? p.RemQ : p.RemQFar);
        double aa = sa.Area * sb.Area;
        Complex v = (t.Inverse * Q[0] + t.Log * Q[9] + r) / aa;
        if (wantRad && t.ExtractsLinear) v += t.Linear * Q[18] / aa;
        if (t.ExtractsConstant) v += t.Constant;
        if (near) v += ShallowPulse(cores, s, sc, slot ?? -1, p.Shallow) / aa;
        if (treat && pr.Strips is { } strips) v += strips.Of(s, sc);
        return v;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm4-7 — conductor loss: Z_s·∫ f_m·f_n over the overlap of two halves
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void AddBandSurfaceImpedance(BlockLowerMatrix z, PlanarBandCores cores, double omega)
    {
        var mesh = cores.Mesh;
        if (PlanarConductorLoss.TableFor(cores.Settings.ConductorLoss, mesh, omega) is not { } zs) return;
        foreach (var (i, j, g, cell) in GramEntries(cores))
        {
            if (g == 0) continue;
            z.Lower(i, j) += zs[mesh.SheetClassOf(mesh.Cells[cell])] * g;
        }
    }

    /// <summary>
    /// <b>Every non-zero Gram entry ⟨f_i, f_j⟩ with i a band basis and j ≤ i</b>, with the cell the overlap lies on. Two
    /// halves overlap only on one cell — a band element, or a grid cell a strip belongs to — so the candidates are the
    /// halves on the same cell, and the overlap is the intersection of two convex supports. The integrand is a product of
    /// two affines, and the three-point edge-midpoint rule on each triangle of the overlap integrates it exactly.
    /// </summary>
    internal static IEnumerable<(int I, int J, double Value, int Cell)> GramEntries(PlanarBandCores cores)
    {
        var mesh = cores.Mesh;
        int n = mesh.Bases.Count;
        var byCell = new List<(int Basis, int Half)>[mesh.Cells.Count];
        for (int b = 0; b < n; b++)
            for (int h = 0; h < 2; h++)
            {
                int sp = cores.Halves[2 * b + h].Support;
                if (sp < 0) continue;                        // a via: no in-plane half
                int cell = cores.Supports[sp].Cell;
                (byCell[cell] ??= []).Add((b, h));
            }

        for (int i = 0; i < n; i++)
        {
            if (cores.IsGridBasis(i) || cores.Halves[2 * i].Support < 0) continue;   // PCM-7: a wall has no in-plane half
            // accumulate per j in ascending order of first touch, deterministically
            var acc = new SortedDictionary<int, (double V, int Cell)>();
            for (int hi = 0; hi < 2; hi++)
            {
                var h = cores.Halves[2 * i + hi];
                var sh = cores.Supports[h.Support];
                foreach (var (j, hj) in byCell[sh.Cell]!)
                {
                    if (j > i && !cores.IsGridBasis(j)) continue;     // that band pair is row j's
                    var k = cores.Halves[2 * j + hj];
                    double v = Overlap(cores, h, k);
                    if (v == 0) continue;
                    acc[j] = acc.TryGetValue(j, out var e) ? (e.V + v, e.Cell) : (v, sh.Cell);
                }
            }
            foreach (var (j, e) in acc) yield return (Math.Max(i, j), Math.Min(i, j), e.V, e.Cell);
        }
    }

    /// <summary>The Gram value of one band basis pair, for a test or a caller that fills by entry.</summary>
    public static double GramEntry(PlanarBandCores cores, int i, int j)
    {
        ArgumentNullException.ThrowIfNull(cores);
        double v = 0;
        for (int hi = 0; hi < 2; hi++)
            for (int hj = 0; hj < 2; hj++)
            {
                var h = cores.Halves[2 * i + hi]; var k = cores.Halves[2 * j + hj];
                if (h.Support < 0 || k.Support < 0) continue;
                if (cores.Supports[h.Support].Cell != cores.Supports[k.Support].Cell) continue;
                v += Overlap(cores, h, k);
            }
        return v;
    }

    private static double Overlap(PlanarBandCores cores, in PlanarBandCores.Half h, in PlanarBandCores.Half k)
    {
        var a = cores.Supports[h.Support];
        var c = cores.Supports[k.Support];
        var region = h.Support == k.Support ? a.Ring : Clip(a.Ring, c.Ring);
        if (region.Length < 3) return 0;
        double total = 0;
        var p0 = region[0];
        for (int t = 1; t + 1 < region.Length; t++)
        {
            var p1 = region[t]; var p2 = region[t + 1];
            double area = 0.5 * ((p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y));
            if (area <= 0) continue;
            foreach (var (x, y) in new[]
                     {
                         (0.5 * (p0.X + p1.X), 0.5 * (p0.Y + p1.Y)),
                         (0.5 * (p1.X + p2.X), 0.5 * (p1.Y + p2.Y)),
                         (0.5 * (p2.X + p0.X), 0.5 * (p2.Y + p0.Y)),
                     })
            {
                double ua = x - a.Ox, va = y - a.Oy, uc = x - c.Ox, vc = y - c.Oy;
                double fx = h.F0 + h.F1 * ua + h.F2 * va, fy = h.F3 + h.F4 * ua + h.F5 * va;
                double gx = k.F0 + k.F1 * uc + k.F2 * vc, gy = k.F3 + k.F4 * uc + k.F5 * vc;
                total += area / 3.0 * (fx * gx + fy * gy);
            }
        }
        return total;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Moments of one support pair
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>Centroid separation over the larger diameter — the production rule key, on polygons.</summary>
    internal static double Tau(PlanarBandCores.Support a, PlanarBandCores.Support c)
    {
        double dx = a.Ox - c.Ox, dy = a.Oy - c.Oy;
        double s = Math.Max(a.Diam, c.Diam);
        return s > 0 ? Math.Sqrt(dx * dx + dy * dy) / s : 0.0;
    }

    /// <summary>How a support pair is integrated; see <see cref="PairRule"/>.</summary>
    internal static PairRule RuleOf(PlanarBandCores.Support a, PlanarBandCores.Support c, bool self, PlanarFillSettings st)
    {
        if (self) return PairRule.Self;
        double tau = Tau(a, c);
        if (tau >= st.FarRatio) return PairRule.Far;
        if (tau >= st.NearRatio) return PairRule.Mid;
        return Touch(a, c) ? PairRule.Touching : PairRule.NearApart;
    }

    private static int RemainderNodes(PairRule rule, PlanarFillSettings st) => rule switch
    {
        PairRule.Self or PairRule.Touching => st.RemainderNodesNear,
        PairRule.NearApart or PairRule.Mid => st.RemainderNodesMid,
        _ => st.RemainderNodesFar,
    };

    /// <summary>True when two convex supports share a boundary point or overlap.</summary>
    internal static bool Touch(PlanarBandCores.Support a, PlanarBandCores.Support c)
    {
        double tol = 1e-9 * Math.Max(a.Diam, c.Diam);
        if (a.X0 > c.X1 + tol || c.X0 > a.X1 + tol || a.Y0 > c.Y1 + tol || c.Y0 > a.Y1 + tol) return false;
        foreach (var p in a.Ring) if (Inside(c.Ring, p, tol)) return true;
        foreach (var p in c.Ring) if (Inside(a.Ring, p, tol)) return true;
        return BoxesOverlap(a, c) && Clip(a.Ring, c.Ring).Length >= 3;
    }

    private static bool Inside(EmPoint[] ring, EmPoint p, double tol)
    {
        for (int i = 0; i < ring.Length; i++)
        {
            var u = ring[i]; var v = ring[(i + 1) % ring.Length];
            double ex = v.X - u.X, ey = v.Y - u.Y, len = Math.Sqrt(ex * ex + ey * ey);
            if (ex * (p.Y - u.Y) - ey * (p.X - u.X) < -tol * len) return false;
        }
        return true;
    }

    /// <summary>
    /// The singular moments of one ordered pair into <paramref name="q"/> ([kernel][i][j], kernels 1/ρ, ln ρ and, when
    /// asked, ρ). Returns true when the supports overlap and the outer polygon was cut along the inner one's edges.
    /// </summary>
    internal static bool SingularMoments(PlanarBandCores.Support a, PlanarBandCores.Support c, bool self,
                                         PlanarFillSettings st, bool wantRad, Span<double> q)
    {
        var rule = RuleOf(a, c, self, st);

        if (rule is PairRule.Mid or PairRule.Far)
        {
            var (xs, ys, ws) = a.Nodes(rule == PairRule.Mid ? st.MidNodes : st.FarNodes);
            for (int t = 0; t < xs.Length; t++) AccumulateAt(a, c, wantRad, xs[t], ys[t], ws[t], q);
            return false;
        }

        var pieces = new List<EmPoint[]>();
        bool overlap = false;
        if (!self && BoxesOverlap(a, c) && Clip(a.Ring, c.Ring) is { Length: >= 3 } inter
            && PolygonIntegrals.Area(inter, inter[0].X, inter[0].Y) > 1e-9 * Math.Min(a.Area, c.Area))
        {
            overlap = true;
            pieces = CutAlong(a.Ring, c.Ring);
        }
        else pieces.Add(a.Ring);

        var edges = GeometricEdges(TouchingLevels);
        foreach (var piece in pieces)
            foreach (var tri in Triangles(piece))
                foreach (var (x, y, w) in MapNodes(tri, edges, TouchingNodes, c.Ox, c.Oy))
                    AccumulateAt(a, c, wantRad, x, y, w, q);
        return overlap;
    }

    /// <summary>One outer node's contribution: φ^a at the node times the closed-form inner moments over c.</summary>
    private static void AccumulateAt(PlanarBandCores.Support a, PlanarBandCores.Support c, bool wantRad,
                                     double x, double y, double w, Span<double> q)
    {
        var k = PolygonIntegrals.CoresXY(c.Ring, x, y, wantRad);
        double dx = x - c.Ox, dy = y - c.Oy;
        double p0 = w, p1 = w * (x - a.Ox), p2 = w * (y - a.Oy);
        double i0 = k.Inverse, i1 = k.InverseU + dx * k.Inverse, i2 = k.InverseV + dy * k.Inverse;
        double l0 = k.Log,     l1 = k.LogU + dx * k.Log,         l2 = k.LogV + dy * k.Log;
        q[0] += p0 * i0; q[1] += p0 * i1; q[2] += p0 * i2;
        q[3] += p1 * i0; q[4] += p1 * i1; q[5] += p1 * i2;
        q[6] += p2 * i0; q[7] += p2 * i1; q[8] += p2 * i2;
        q[9] += p0 * l0;  q[10] += p0 * l1; q[11] += p0 * l2;
        q[12] += p1 * l0; q[13] += p1 * l1; q[14] += p1 * l2;
        q[15] += p2 * l0; q[16] += p2 * l1; q[17] += p2 * l2;
        if (!wantRad) return;
        double r0 = k.Radius, r1 = k.RadiusU + dx * k.Radius, r2 = k.RadiusV + dy * k.Radius;
        q[18] += p0 * r0; q[19] += p0 * r1; q[20] += p0 * r2;
        q[21] += p1 * r0; q[22] += p1 * r1; q[23] += p1 * r2;
        q[24] += p2 * r0; q[25] += p2 * r1; q[26] += p2 * r2;
    }

    /// <summary>The cache slot of an unordered support pair's singular moments, or null when it is not cached.</summary>
    private static int? CachedSlot(PlanarBandCores cores, int s1, int s2)
    {
        foreach (var (a, c) in new[] { (s1, s2), (s2, s1) })
        {
            int r = cores.RowOf[a];
            if (r < 0) continue;
            int lo = cores.NearStart[r], len = cores.NearStart[r + 1] - lo;
            int p = Array.BinarySearch(cores.NearPartner, lo, len, c);
            if (p >= 0) return cores.NearSlot[p];
        }
        return null;
    }

    /// <summary>The remainder's pulse entry alone, Σ w_a w_c rem(ρ) — the static P's.</summary>
    private static Complex RemainderPulse(PlanarBandCores.Support a, PlanarBandCores.Support c, int nodes,
                                          Func<double, Complex> rem)
    {
        var (ax, ay, aw) = a.Nodes(nodes);
        var (cx, cy, cw) = c.Nodes(nodes);
        Complex total = Complex.Zero;
        for (int i = 0; i < ax.Length; i++)
        {
            Complex s = 0;
            for (int j = 0; j < cx.Length; j++)
            {
                double dx = ax[i] - cx[j], dy = ay[i] - cy[j];
                s += rem(Math.Sqrt(dx * dx + dy * dy)) * cw[j];
            }
            total += aw[i] * s;
        }
        return total;
    }

    /// <summary>
    /// The remainder's moments by a product rule on the two supports' own nodes: the vector kernel's full 3×3 into
    /// <paramref name="ra"/> and the scalar kernel's pulse entry returned.
    /// </summary>
    private static Complex RemainderMoments(PlanarBandCores.Support a, PlanarBandCores.Support c, int nodes,
                                            Func<double, Complex> remA, Func<double, Complex> remQ, Span<Complex> ra)
    {
        var (ax, ay, aw) = a.Nodes(nodes);
        var (cx, cy, cw) = c.Nodes(nodes);
        Complex rq = Complex.Zero;
        for (int i = 0; i < ax.Length; i++)
        {
            double x = ax[i], y = ay[i], wa = aw[i];
            double ua = x - a.Ox, va = y - a.Oy;
            Complex s0 = 0, s1 = 0, s2 = 0, sq = 0;
            for (int j = 0; j < cx.Length; j++)
            {
                double dx = x - cx[j], dy = y - cy[j];
                double rho = Math.Sqrt(dx * dx + dy * dy);
                double wc = cw[j];
                Complex g = remA(rho) * wc;
                s0 += g; s1 += g * (cx[j] - c.Ox); s2 += g * (cy[j] - c.Oy);
                sq += remQ(rho) * wc;
            }
            ra[0] += wa * s0;      ra[1] += wa * s1;      ra[2] += wa * s2;
            ra[3] += wa * ua * s0; ra[4] += wa * ua * s1; ra[5] += wa * ua * s2;
            ra[6] += wa * va * s0; ra[7] += wa * va * s1; ra[8] += wa * va * s2;
            rq += wa * sq;
        }
        return rq;
    }

    /// <summary>One panel of n×n nodes over a convex polygon, a triangle collapsed at its vertex 0 (a fan for more than
    /// four vertices).</summary>
    internal static List<(double X, double Y, double W)> MapNodesOf(EmPoint[] ring, int n)
    {
        var list = new List<(double, double, double)>();
        double[] one = [0.0, 1.0];
        foreach (var tri in Triangles(ring))
            list.AddRange(tri.Length == 3
                ? MapNodes(tri, one, n, double.NaN, double.NaN)
                : MapNodes(tri, one, n, 0, 0));
        return list;
    }

    /// <summary>The remainder evaluator: a radial table on the band's own smallest edge, or the kernel itself.</summary>
    internal static Func<double, Complex> RemainderOf(PlanarKernelTerms terms, PlanarBandCores cores)
    {
        var st = cores.Settings;
        if (!st.UseRadialTable) return terms.Remainder;
        double spacing = st.TableCellFraction * cores.MinEdgeM;
        var table = RadialRemainderTable.Build(terms, Math.Max(cores.ExtentM, spacing * 8), spacing, st.MaxTableSamples, PlanarFill.TableLoop(st));
        return table.Evaluate;
    }

    // ── polygon plumbing ──────────────────────────────────────────────────────────────────────────────

    private static bool BoxesOverlap(PlanarBandCores.Support a, PlanarBandCores.Support c)
    {
        double tol = 1e-9 * Math.Max(a.Diam, c.Diam);
        return a.X0 < c.X1 - tol && c.X0 < a.X1 - tol && a.Y0 < c.Y1 - tol && c.Y0 < a.Y1 - tol;
    }

    /// <summary>Convex ∩ convex (Sutherland–Hodgman), counter-clockwise.</summary>
    internal static EmPoint[] Clip(EmPoint[] subject, EmPoint[] clip)
    {
        var output = new List<EmPoint>(subject);
        for (int e = 0; e < clip.Length && output.Count > 0; e++)
        {
            var a = clip[e]; var b = clip[(e + 1) % clip.Length];
            var input = output; output = new List<EmPoint>(input.Count + 2);
            double ex = b.X - a.X, ey = b.Y - a.Y;
            double Side(EmPoint p) => ex * (p.Y - a.Y) - ey * (p.X - a.X);
            for (int i = 0; i < input.Count; i++)
            {
                var p = input[i]; var r = input[(i + 1) % input.Count];
                double sp = Side(p), sr = Side(r);
                if (sp >= 0) output.Add(p);
                if ((sp >= 0) != (sr >= 0))
                {
                    double t = sp / (sp - sr);
                    output.Add(new EmPoint(p.X + t * (r.X - p.X), p.Y + t * (r.Y - p.Y)));
                }
            }
        }
        return [.. output];
    }

    /// <summary>The outer polygon cut along every edge LINE of the inner one, as convex pieces.</summary>
    private static List<EmPoint[]> CutAlong(EmPoint[] outer, EmPoint[] inner)
    {
        double scale = 0;
        foreach (var p in outer) foreach (var r in outer) scale = Math.Max(scale, Math.Abs(p.X - r.X) + Math.Abs(p.Y - r.Y));
        double tol = 1e-12 * scale * scale;
        var pieces = new List<EmPoint[]> { outer };
        for (int e = 0; e < inner.Length; e++)
        {
            var a = inner[e]; var b = inner[(e + 1) % inner.Length];
            var next = new List<EmPoint[]>();
            foreach (var piece in pieces)
            {
                var left = HalfPlane(piece, a, b, keepLeft: true);
                var right = HalfPlane(piece, a, b, keepLeft: false);
                bool l = left.Length >= 3 && PolygonIntegrals.Area(left, left[0].X, left[0].Y) > tol;
                bool r = right.Length >= 3 && PolygonIntegrals.Area(right, right[0].X, right[0].Y) > tol;
                if (l && r) { next.Add(left); next.Add(right); }
                else next.Add(piece);
            }
            pieces = next;
        }
        return pieces;
    }

    private static EmPoint[] HalfPlane(EmPoint[] poly, EmPoint a, EmPoint b, bool keepLeft)
    {
        double ex = b.X - a.X, ey = b.Y - a.Y, sg = keepLeft ? 1.0 : -1.0;
        double Side(EmPoint p) => sg * (ex * (p.Y - a.Y) - ey * (p.X - a.X));
        var output = new List<EmPoint>(poly.Length + 2);
        for (int i = 0; i < poly.Length; i++)
        {
            var p = poly[i]; var r = poly[(i + 1) % poly.Length];
            double sp = Side(p), sr = Side(r);
            if (sp >= 0) output.Add(p);
            if ((sp > 0 && sr < 0) || (sp < 0 && sr > 0))
            {
                double t = sp / (sp - sr);
                output.Add(new EmPoint(p.X + t * (r.X - p.X), p.Y + t * (r.Y - p.Y)));
            }
        }
        return [.. output];
    }

    /// <summary>A convex polygon as the quads the bilinear map takes: itself when it has four vertices, else a fan of
    /// triangles from vertex 0.</summary>
    internal static IEnumerable<EmPoint[]> Triangles(EmPoint[] poly)
    {
        if (poly.Length is 3 or 4) { yield return poly; yield break; }
        for (int t = 1; t + 1 < poly.Length; t++) yield return [poly[0], poly[t], poly[t + 1]];
    }

    internal static double[] GeometricEdges(int levels)
    {
        var e = new List<double> { 0.0 };
        for (int k = levels; k >= 1; k--) e.Add(0.5 * Math.Pow(0.25, k));
        e.Add(0.5);
        for (int k = 1; k <= levels; k++) e.Add(1.0 - 0.5 * Math.Pow(0.25, k));
        e.Add(1.0);
        return [.. e];
    }

    /// <summary>
    /// Outer nodes over a triangle or a convex quad by the bilinear map of the unit square with panel edges
    /// <paramref name="t"/>. A triangle is the quad with one vertex repeated, collapsed at the vertex farthest from
    /// (<paramref name="awayX"/>, <paramref name="awayY"/>) — PCM-1 G2's rule.
    /// </summary>
    internal static List<(double X, double Y, double W)> MapNodes(EmPoint[] poly, double[] t, int nn,
                                                                double awayX, double awayY)
    {
        EmPoint[] q;
        if (poly.Length == 3)
        {
            int far = 0; double best = -1;
            for (int i = 0; i < 3; i++)
            {
                double d = (poly[i].X - awayX) * (poly[i].X - awayX) + (poly[i].Y - awayY) * (poly[i].Y - awayY);
                if (d > best) { best = d; far = i; }
            }
            q = [poly[(far + 1) % 3], poly[(far + 2) % 3], poly[far], poly[far]];
        }
        else q = poly;

        var (gx, gw) = Legendre.Nodes(nn);
        var list = new List<(double, double, double)>((t.Length - 1) * (t.Length - 1) * nn * nn);
        for (int px = 0; px + 1 < t.Length; px++)
            for (int py = 0; py + 1 < t.Length; py++)
                for (int i = 0; i < nn; i++)
                    for (int j = 0; j < nn; j++)
                    {
                        double xi = t[px] + 0.5 * (t[px + 1] - t[px]) * (1 + gx[i]);
                        double et = t[py] + 0.5 * (t[py + 1] - t[py]) * (1 + gx[j]);
                        double jw = 0.25 * (t[px + 1] - t[px]) * (t[py + 1] - t[py]) * gw[i] * gw[j];
                        double n0 = (1 - xi) * (1 - et), n1 = xi * (1 - et), n2 = xi * et, n3 = (1 - xi) * et;
                        double x = n0 * q[0].X + n1 * q[1].X + n2 * q[2].X + n3 * q[3].X;
                        double y = n0 * q[0].Y + n1 * q[1].Y + n2 * q[2].Y + n3 * q[3].Y;
                        double dxu = (1 - et) * (q[1].X - q[0].X) + et * (q[2].X - q[3].X);
                        double dyu = (1 - et) * (q[1].Y - q[0].Y) + et * (q[2].Y - q[3].Y);
                        double dxv = (1 - xi) * (q[3].X - q[0].X) + xi * (q[2].X - q[1].X);
                        double dyv = (1 - xi) * (q[3].Y - q[0].Y) + xi * (q[2].Y - q[1].Y);
                        double jac = Math.Abs(dxu * dyv - dyu * dxv);
                        if (jac > 0) list.Add((x, y, jw * jac));
                    }
        return list;
    }
}

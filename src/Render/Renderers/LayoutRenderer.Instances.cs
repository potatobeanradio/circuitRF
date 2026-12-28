// L3a — instance (SREF) and array (AREF) rendering (docs/sonnet-briefs/brief-L3a-instances-and-arrays.md).
// Partial-class extension of LayoutRenderer, kept in its own file per this codebase's convention for a
// large concern that deserves its own home (mirrors LayoutEditorViewModel's per-concern partial files).
//
// R-L3a-3 — the phase's headline requirement: "a sub-cell's geometry is built once and drawn once per
// placement under a matrix." A resolved sub-cell is compiled EXACTLY ONCE, per layer, into a GRID OF
// CHUNKS each holding one aggregate path (reusing BuildShapePath so PathsConstructed still counts real
// path construction), cached by the LayoutView INSTANCE CellLayoutResolver's own (path, mtime) cache
// returns — a ConditionalWeakTable keyed on that reference means the compile cache and the resolver
// cache invalidate TOGETHER for free (a file change produces a NEW LayoutView instance on the next
// resolve, which is simply a cache miss here; the old compiled entry becomes unreachable and its
// SKPaths are reclaimed via SKObject's own finalizer — no separate invalidation call needed).
//
// This composes with L2c's shape-local path cache for exactly the reason the brief calls out: R-L2c-3
// cached shape paths in SHAPE-LOCAL space specifically so a pan (which moves the per-frame path-space
// origin) never invalidates them. The SAME property is what makes a COMPILED CELL reusable across every
// placement of every instance referencing it: the compiled paths live in CELL-LOCAL path space (origin
// at the sub-cell's own (0,0), never the per-frame viewport-anchored one), so the per-placement SKMatrix
// is the ONLY thing that varies frame to frame or placement to placement. Had L2c cached in path space
// instead of shape-local space, this reuse would not be possible — the second time that decision has
// paid off.
//
// The per-layer geometry was ONE path until L2e, and that is what made a dense PCell slow. The compile
// cache does its job — a cell is built once — but Skia rasterizes by walking every segment of the path
// it is handed, so cost stayed proportional to the cell's TOTAL geometry no matter how little of it was
// on screen. On a real design whose MIM capacitor carries a 158x158 field of 0.42um vias, that
// meant ~35 ms/frame at Zoom-to-Fit AND ~16 ms/frame zoomed 256x in with 640 vias visible — zooming in
// bought almost nothing, which is the signature of missing culling rather than of too much geometry.
// Two changes address it, and LayoutInstanceChunkCullingTests holds both:
//
//   1. CHUNKING — the layer is a grid of chunks, each with its own bounds, and DrawInstances maps the
//      viewport back through each placement's matrix to skip the ones off screen. Pixel-identical by
//      construction: a chunk's bounds are the union of what it draws.
//   2. STROKE ELISION — a chunk whose largest primitive is under DefaultStrokeElisionDevicePixels draws
//      as one solid grown fill instead of a fill pass plus an outline pass. Stroking was where the time
//      actually went (82 ms of a 102 ms layer, tessellating outlines for ~100k segments) and at that
//      size the outline IS the shape. For an opaque axis-aligned rect the substitution is EXACT, which
//      is why a via field loses nothing; where it is not exact the geometry is too small to resolve.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using CircuitRF.Design.Layout.Footprints;
using SkiaSharp;

namespace CircuitRF.Render;

public static partial class LayoutRenderer
{
    /// <summary>One spatial chunk of one layer's compiled geometry (L2e stage 1). A compiled cell used
    /// to be ONE aggregate path per layer, which made path CONSTRUCTION a once-per-cell cost (the point
    /// of the compile cache) but left RASTERIZATION proportional to the cell's total geometry at every
    /// zoom — Skia walks every segment of a path it is handed, so a 24,964-via MIM cap cost the same
    /// 43 ms zoomed 256x in, with 640 vias on screen, as it did at full extent. Splitting the layer into
    /// a grid of chunks, each carrying its own bounds, restores the culling that
    /// <see cref="LayoutSpatialIndex"/> already performs one level up: the same idea, one level down.
    ///
    /// <para><see cref="PrimitiveBounds"/> is the per-primitive bbox list the stroke-elision tier draws
    /// from (see <see cref="DefaultStrokeElisionDevicePixels"/>) — kept because at the few-device-pixel sizes
    /// that tier engages at, a polygon and its bbox are indistinguishable, which is the same
    /// equivalence <see cref="AddMinimalRect"/> already relies on one level up.</para>
    /// </summary>
    private sealed class CompiledChunk
    {
        public SKRect Bounds;
        public readonly SKPath Geometry = new();

        /// <summary>The primitives in this chunk that may NOT share <see cref="Geometry"/>, each kept as
        /// its own path and drawn on its own — see <see cref="IsRingGeometry"/> for the theorem and
        /// <c>src/Ui/RESOLVED.md</c>, "The drill map rendered differently at every zoom step", for the
        /// board it was found on.
        ///
        /// <para>A closed <see cref="PathShape"/> centreline strokes to a RING whose winding is whatever
        /// the authoring tool emitted, and <see cref="Geometry"/> is filled NonZero, so two such rings
        /// folded into it cancel — geometry DELETED, not coarsened. <c>DrawLayer</c> was given this guard
        /// for the top-level merge tier; <see cref="CompileCell"/> folds every primitive of a chunk into
        /// one path for exactly the same reason and had never been given it, so a PLACEMENT of the same
        /// imported board rendered as a solid slab with its drill chart gone entirely — worse than the
        /// top-level case, because a compiled chunk always merges and so it did not even vary with zoom.
        ///
        /// <para>Only the EXACT-geometry tier pays for this. The elision and coarse tiers substitute a
        /// grown bbox per primitive and a bounds rect per chunk respectively, and a ring's contribution
        /// there is a RECT rather than its own geometry — the same reasoning that lets a sub-pixel closed
        /// path stay in the top-level merge aggregate. Its bounds therefore go into
        /// <see cref="PrimitiveBounds"/> exactly as any other primitive's do, so both of those tiers,
        /// their coverage arithmetic and the culling bounds are all unchanged.</para></summary>
        public SKPath[] Rings = [];

        public SKRect[] PrimitiveBounds = [];
        /// <summary>Largest single-primitive extent in this chunk, in cell-local path space (microns) —
        /// what the stroke-elision decision is taken against, so one oversized primitive in an otherwise
        /// tiny cluster keeps the whole chunk on the exact tier rather than silently coarsening it.</summary>
        public float MaxExtent;

        /// <summary>SMALLEST feature size in this chunk, cell-local path space — a path's WIDTH, or any
        /// other primitive's short bbox side. <see cref="MaxExtent"/>'s mirror image, and it answers the
        /// mirror-image question: <see cref="MaxExtent"/> decides whether the chunk is small enough to
        /// coarsen, this decides whether anything in it is too thin to survive losing its outline.
        ///
        /// <para>The frame-wide outline decision (<c>LayoutRenderDetail.CanAffordOutlines</c>) is a
        /// level-of-detail choice and must never delete geometry, so a chunk holding anything under a
        /// device pixel keeps its outline whatever the frame decided — the same visibility floor
        /// <c>DrawLayer</c> applies per shape one level up, applied per chunk here because a chunk is
        /// the smallest thing this tier can address. Conservative by construction: one thin primitive
        /// keeps the outline for its ~<see cref="TargetPrimitivesPerChunk"/> neighbours too, which
        /// costs a little of the saving and cannot cost any geometry.</para></summary>
        public float FloorExtent = float.MaxValue;

        /// <summary>The stroke-elision tier's grown-bounds path, and the grow amount it was built at.
        /// The grow amount is half a DEVICE pixel expressed in path space, so it is a function of zoom
        /// ALONE — which is precisely why caching it is worth the memory: a pan holds zoom fixed, so
        /// every frame of the gesture this whole change exists to make smooth is a hit, and only a zoom
        /// step rebuilds.
        ///
        /// <para><b>Published as one immutable snapshot, never mutated in place, and that is
        /// load-bearing.</b> Avalonia runs <c>ICustomDrawOperation.Render</c> OFF the UI thread (see
        /// LayoutRenderThreadSafetyTests for the crash that taught this codebase so), and a compiled
        /// cell is shared by every placement on every canvas — so a rewind-in-place cache here would be
        /// two threads writing one <see cref="SKPath"/>. Instead a miss builds a fresh path and swaps
        /// the whole record in with a single reference assignment, which is atomic: a reader sees
        /// either the complete old snapshot or the complete new one, and the path it is drawing from
        /// can never be rewritten under it. Two threads racing a miss both build, one wins, and the
        /// loser's path is simply garbage — wasted work on a zoom step, never corruption.</para>
        /// </summary>
        public ElidedGeometry? Elided;

        /// <summary>Sum of the primitives' own areas, of their (width + height), and their count —
        /// the three coefficients that turn the elision tier's grow amount into the fraction of
        /// <see cref="Bounds"/> the grown primitives cover, without touching
        /// <see cref="PrimitiveBounds"/> again. See <see cref="CoverageAt"/>.</summary>
        public double AreaSum, SemiPerimeterSum;

        public double BoundsArea;

        /// <summary>An <see cref="OccupancyGrid"/> x <see cref="OccupancyGrid"/> bitmap of which cells of
        /// <see cref="Bounds"/> any primitive's bbox TOUCHES — the second half of the coarse tier's gate,
        /// and the half that keeps it honest on content it was not designed for.
        ///
        /// <para><b>Why <see cref="CoverageAt"/> is not enough on its own.</b> That number is a SUM OF
        /// AREAS divided by the bounds area, and its stated justification is a REGULAR field on a uniform
        /// pitch — a via array, which is what the tier was built for — where "the grown geometry has at
        /// least as much area as the box holding it" really does mean the union IS that box. An area sum
        /// DOUBLE-COUNTS overlap, so on content whose primitives overlap heavily or pile into one corner
        /// of a chunk (an imported board's copper is both) it reads at or above 1 while most of the
        /// chunk is empty. The chunk then collapses to a solid rect painted over that emptiness.</para>
        ///
        /// <para><b>Owner report, 2026-09-04:</b> zooming out of a layout holding an instance array
        /// showed extra rectangles the same artwork does not show at top level. Measured on that board,
        /// a placement 240 device pixels wide painted 3,220 pixels the top-level frame does not — 29%
        /// over — and the board's own notch and the gap below its drill chart were filled solid. With
        /// the coarse tier off it is 12 pixels; the elision tier accounts for none of it.</para>
        ///
        /// <para><b>Fully occupied is a NECESSARY condition for "the grown union fills the bounds", so
        /// adding it can only refuse a collapse, never permit a wrong one.</b> An untouched cell is a
        /// region of the chunk no primitive reaches at all, and collapsing paints it. Asking it of the
        /// UNGROWN bboxes is deliberately the conservative side of the same inequality: growth can only
        /// add, so a chunk refused here might have filled its bounds once grown, and that costs a little
        /// of the tier's saving and no geometry — the stance <see cref="FloorExtent"/> already takes.
        /// The dense uniform field the tier exists for still collapses: every cell of an 8x8 grid over a
        /// chunk of ~<see cref="TargetPrimitivesPerChunk"/> evenly-spread vias holds several of
        /// them.</para></summary>
        public ulong Occupancy;

        /// <summary>Whether every cell of <see cref="Occupancy"/> is touched — see that field.</summary>
        public bool PrimitivesReachEveryCell => Occupancy == ulong.MaxValue;

        /// <summary>What fraction of <see cref="Bounds"/> this chunk's primitives cover once each is
        /// grown by <paramref name="grow"/> on every side — the elision tier's own geometry, measured
        /// rather than drawn. A grown rect of w x h has area (w+2g)(h+2g) = wh + 2g(w+h) + 4g^2, so the
        /// whole chunk's grown area is a quadratic in g over the three sums above.
        ///
        /// <para><b>One or more means the grown geometry has at least as much area as the box holding
        /// it</b>, which for a REGULAR field is exactly the condition for its union to BE that box: on a
        /// uniform pitch p with grown side s, coverage is (s/p)^2, so coverage >= 1 is s >= p is
        /// "neighbours touch". That equivalence is what
        /// <see cref="DefaultCoarseCoverageThreshold"/> trades on.</para></summary>
        public double CoverageAt(float grow) =>
            BoundsArea <= 0 ? 0
            : (AreaSum + 2.0 * grow * SemiPerimeterSum + 4.0 * (double)grow * grow * PrimitiveBounds.Length)
              / BoundsArea;
    }

    /// <summary>One immutable (grow amount, path) pair — see <see cref="CompiledChunk.Elided"/> for why
    /// this is a record swapped wholesale rather than two mutable fields.</summary>
    private sealed record ElidedGeometry(float Grow, SKPath Path);

    /// <summary>A layer's chunks split by the coarse tier at one grow amount (L2f) — the ones whose
    /// grown geometry already fills its own bounds, batched into <see cref="Collapsed"/> as one rect
    /// each, and <see cref="Rest"/>, which still draw individually through the elision/exact tiers.
    /// Immutable and swapped wholesale for exactly the reason <see cref="CompiledChunk.Elided"/> is —
    /// see that field for the off-UI-thread rendering this codebase does.</summary>
    private sealed record CoarseGeometry(float Grow, SKPath? Collapsed, SKRect CollapsedBounds,
                                         int CollapsedCount, CompiledChunk[] Rest);

    private sealed class CompiledLayerGeometry
    {
        public required LayerKey Key;
        public readonly List<CompiledChunk> Chunks = [];

        /// <summary>The technology <see cref="Key"/> is a layer of: null for the one the cell itself is read in, else that of a cell
        /// placed inside it at some depth (<c>ChipCells</c>), whose numbers mean something else.</summary>
        public Technology? Own;

        /// <summary>How many chips deep it is: 0 for the cell's own artwork, which a chip standing on it is drawn over.</summary>
        public int Above;

        /// <summary>It is inside a part mounted face down at some depth, and is drawn see-through.</summary>
        public bool SeeThrough;

        /// <summary>The coarse-tier split at the last grow amount asked for. Keyed on grow ALONE and
        /// that is sufficient, not a simplification: both gates the split applies — "is this chunk on
        /// the elision tier" and "does its grown geometry fill its bounds" — are functions of the
        /// per-primitive grow amount, because grow is itself
        /// <c>GeometryStrokeDevicePixels / 2</c> device pixels expressed in cell-local path space and
        /// therefore already carries the zoom AND the placement's own magnification.</summary>
        public CoarseGeometry? Coarse;
    }

    /// <summary>One resolved cell's compiled geometry — every one of its own shapes AND every one of
    /// its own instances' geometry (recursively, up to <see cref="CellHierarchy.MaxDepth"/>), flattened
    /// into THIS cell's own local path space. <see cref="BrokenPlaceholders"/> holds one dashed marker
    /// rect (in this cell's own local path space) per NESTED broken/cyclic/too-deep instance reference —
    /// deliberately without a text label (see the file header for why a top-level broken instance gets
    /// full labeled treatment and a nested one does not) and, deliberately, only ONE mark regardless of
    /// that nested instance's own array size (a documented corner-case simplification: a broken
    /// reference nested inside an array of an array is rare enough that one representative mark, not
    /// Rows*Cols of them, is an acceptable trade for not needing per-array-cell placeholder bookkeeping
    /// at arbitrary compile depth).</summary>
    private sealed class CompiledCellGeometry
    {
        public readonly List<CompiledLayerGeometry> Layers = [];
        public readonly List<SKRect> BrokenPlaceholders = [];

        /// <summary>The corners of each part inside it that is mounted face down.</summary>
        public readonly List<SKPoint[]> FaceDown = [];

        /// <summary>Each distinct cell placed directly in this one that could be a chip, whose layers were folded in here, and whose technology
        /// it was then: what a kept compile is checked against, since that answer depends on the layout placing this one.</summary>
        public readonly List<(LayoutInstance Placed, LayoutView View, string Dir, (Technology? Tech, bool Chip) Own, CompiledCellGeometry Compiled)> Inner = [];

        /// <summary>Whether what was folded in is still what <paramref name="tech"/>, placing this cell, would have it be.</summary>
        public bool StillReadIn(Technology? tech)
        {
            foreach (var (placed, view, dir, own, compiled) in Inner)
                if (OwnerOf(placed, view, dir, tech) is var now && (!ReferenceEquals(now.Tech, own.Tech) || now.Chip != own.Chip)
                    || !compiled.StillReadIn(own.Chip ? own.Tech : tech)) return false;
            return true;
        }

        /// <summary>Union of every chunk's bounds on every layer, plus every broken-instance
        /// placeholder — the cell's whole footprint in its own local path space. Computed once at the
        /// end of a compile because the raster tier needs a rect to size a surface from, and the
        /// per-layer chunk bounds it is a union of are already there.</summary>
        public SKRect Bounds;

        /// <summary>Total primitives across every chunk of every layer. The raster tier's cost gate
        /// reads this: rasterizing is only cheaper than redrawing when there is real geometry to
        /// redraw, and a handful of rectangles is not.</summary>
        public int PrimitiveCount;

        /// <summary>The raster tier's single-slot cache — see <see cref="RasterSnapshot"/>.
        ///
        /// <para>Published as ONE immutable snapshot and swapped by a single reference assignment,
        /// never mutated in place, for exactly the reason <see cref="CompiledChunk.Elided"/> is: this
        /// is read from <c>ICustomDrawOperation.Render</c> on the render thread and a compiled cell is
        /// shared by every placement on every canvas. A reader takes one reference and sees a complete
        /// snapshot; two threads racing a miss both build and one wins, which is a wasted surface on a
        /// zoom step and never a torn read.</para></summary>
        public RasterSnapshot? Raster;
    }

    /// <summary>
    /// One cell rasterized once at one device scale, for the tier that blits it per placement instead
    /// of re-drawing its geometry per placement (see <see cref="DefaultInstanceRasterMaxDevicePixels"/>
    /// for what this exists because of).
    ///
    /// <para><paramref name="Scale"/> is device pixels per cell-local path unit and <paramref
    /// name="VisualKey"/> hashes everything else the pixels depend on (which layers are visible, their
    /// colours and fill patterns, the decimation tolerance the cell was compiled at, and whether the
    /// frame is outlining). Both are compared before a hit, so a theme change, a layer hidden, a zoom
    /// step or a re-compile at a different tolerance all miss rather than blit stale pixels.</para>
    ///
    /// <para><paramref name="Source"/> is the cell-local rect the image covers — the cell's own bounds
    /// grown by the half-stroke overhang, since a hairline centred on the boundary paints outside
    /// it.</para>
    /// </summary>
    private sealed record RasterSnapshot(float Scale, int VisualKey, SKImage Image, SKRect Source);

    /// <summary>
    /// One cell's compiled variants, one per vertex-decimation tolerance it has been asked for
    /// (<see cref="LayoutRenderDetail"/>). A cell used to have exactly one compile, because the
    /// geometry it produced did not depend on the zoom; a decimated compile does, so the tolerance
    /// joins the key.
    ///
    /// <para><b>Kept as a small ring rather than one slot or an unbounded map.</b> One slot would
    /// recompile the whole cell every time a zoom gesture crossed an octave in EITHER direction, which
    /// on an imported board placed as a cell is tens of milliseconds each way — the zoom-out half of a
    /// gesture would pay for work it had just thrown away. Unbounded would hold a full compiled copy
    /// of a large cell for every octave the user ever visited. Three covers a gesture's worth of
    /// octaves in both directions, which is what a pan-then-zoom-back actually touches.</para>
    ///
    /// <para>Tolerance 0 — no decimation — is an ordinary entry here, so an export and a test pin
    /// exactly the geometry they always did.</para>
    /// </summary>
    private sealed class CompiledVariants
    {
        private const int Keep = 3;

        /// <summary><b>An immutable array swapped wholesale, never a list mutated in place</b> — the
        /// same discipline (and the same reason) as <see cref="CompiledChunk.Elided"/> just above.
        /// <c>ICustomDrawOperation.Render</c> runs off the UI thread and a compiled cell is shared by
        /// every placement on every canvas, so two canvases can be reading this while a third writes.
        /// A reader takes one reference and sees a complete snapshot; a writer publishes a complete
        /// new one with a single assignment. Two threads racing a miss both compile and one wins,
        /// which is wasted work on a zoom step and never a torn read.
        ///
        /// <para>That is also why a read does NOT reorder for recency, which is what would need
        /// mutation: with three slots and changes only at zoom octaves, plain most-recently-COMPILED
        /// order covers a gesture's worth of octaves in both directions on its own.</para></summary>
        private (long Tol, CompiledCellGeometry Geometry)[] _slots = [];

        public bool TryGet(long tol, out CompiledCellGeometry geometry)
        {
            var slots = _slots;
            foreach (var slot in slots)
                if (slot.Tol == tol)
                {
                    geometry = slot.Geometry;
                    return true;
                }
            geometry = null!;
            return false;
        }

        public void Put(long tol, CompiledCellGeometry geometry)
        {
            var old = _slots;
            var next = new List<(long, CompiledCellGeometry)>(Keep) { (tol, geometry) };
            foreach (var slot in old)
            {
                if (next.Count >= Keep) break;
                if (slot.Tol != tol) next.Add(slot);
            }
            _slots = next.ToArray();
        }
    }

    /// <summary>Compiled-cell cache, keyed by LayoutView REFERENCE — see the file header for why this
    /// piggybacks on <see cref="CellLayoutResolver"/>'s own cache lifecycle instead of maintaining a
    /// second, separately-invalidated cache.</summary>
    private static readonly ConditionalWeakTable<LayoutView, CompiledVariants> _cellCompileCache = new();

    /// <summary>
    /// Evicts <paramref name="view"/>'s compiled geometry, if any — brief-L3b-hierarchy-navigation.md
    /// §2/R-L3b-1's other invalidation half. A push-in session's <see cref="LayoutView"/> is mutated IN
    /// PLACE across edits (the same reference persists), unlike a fresh disk-load, which produces a
    /// NEW reference the compile cache would simply never have seen before — so an in-place-edited
    /// session's stale compiled paths need this EXPLICIT eviction; a disk-reloaded reference self-heals
    /// via <see cref="ConditionalWeakTable{TKey,TValue}"/> just going stale/unreachable. Safe to call
    /// with a view that was never compiled (no-op).
    /// </summary>
    internal static void InvalidateCompiledGeometry(LayoutView view)
    {
        _cellCompileCache.Remove(view);
        // The frame-wide outline budget's per-cell vertex census is keyed the same way and must go
        // with it — two caches over one cell that can disagree is the shape of bug this codebase has
        // already paid for elsewhere.
        LayoutRenderDetail.Invalidate(view);
    }

    /// <summary>Target primitives per compiled chunk (L2e stage 1). Small enough that a zoomed-in
    /// viewport lands on a handful of chunks rather than a slab of the cell; large enough that a
    /// full-extent view issues tens-to-hundreds of draw calls, not thousands — Skia's per-call overhead
    /// is a few microseconds, so ~100 chunks costs well under a millisecond against the ~100 ms the
    /// unchunked path spent. Chosen by that arithmetic, not tuned: the win here is asymptotic (culling
    /// that did not exist at all), so the exact constant is not a cliff.</summary>
    private const int TargetPrimitivesPerChunk = 256;

    /// <summary>Side of the per-chunk occupancy grid the coarse tier's second gate is taken against
    /// (<see cref="CompiledChunk.Occupancy"/>). 8 because 8x8 is exactly one <c>ulong</c> — no
    /// allocation per chunk — and because at the sizes this tier engages at a whole chunk is a few tens
    /// of device pixels, so one cell is already down at the scale where an untouched cell is invisible
    /// anyway. Finer would refuse more collapses for no visible gain; coarser starts to miss the notch
    /// this gate exists to catch.</summary>
    private const int OccupancyGrid = 8;

    /// <summary>Default on-screen size, in device pixels, at or under which a chunk drops its per-primitive
    /// hairline outline and draws as one solid grown fill (L2e stage 2). Set where the outline stops
    /// carrying information: the outline is <see cref="GeometryStrokeDevicePixels"/> wide, so at four
    /// device pixels of total extent a primitive is already almost entirely outline and its fill
    /// interior is sub-pixel — which is exactly why the two tiers look the same here and would NOT at,
    /// say, twelve.</summary>
    internal const double DefaultStrokeElisionDevicePixels = 4.0;

    /// <summary>Cap on the chunk grid's per-side division count — bounds the per-chunk bookkeeping for
    /// a pathologically dense cell at 1,024 chunks.</summary>
    private const int MaxChunkGridSide = 32;

    /// <summary>Default coverage (see <see cref="CompiledChunk.CoverageAt"/>) at or above which a chunk
    /// on the stroke-elision tier stops drawing its primitives at all and contributes ONE rect — its own
    /// bounds — to a per-layer batch (L2f).
    ///
    /// <para><b>One, because at one the substitution is not an approximation.</b> The elision tier draws
    /// each primitive grown by half the hairline stroke on every side; on a uniform pitch p that grown
    /// side is s and the coverage is exactly (s/p)^2, so coverage >= 1 means s >= p means adjacent grown
    /// primitives TOUCH and their union is the bounding box the coarse tier substitutes for them. Zoom
    /// out on a via field and this is what the elision tier is already painting — a solid block, arrived
    /// at by tessellating and merging tens of thousands of mutually overlapping rectangles per chunk.</para>
    ///
    /// <para><b>What it costs where the field is not uniform:</b> coverage is an AREA measure, so a chunk
    /// whose primitives clump — leaving an interior hole while still summing past its own bounds — fills
    /// that hole. The bound on the error is the chunk, never more, because a chunk's stored bounds are
    /// the union of the primitive boxes actually in it (an empty margin shrinks the bounds rather than
    /// being painted), and a chunk is sized to hold
    /// <see cref="TargetPrimitivesPerChunk"/> primitives — which, at the grow amounts this tier engages
    /// at, is a few device pixels across. That is the same trade <see cref="AddMinimalRect"/> and the
    /// elision tier itself already make one and two levels up.</para></summary>
    internal const double DefaultCoarseCoverageThreshold = 1.0;

    /// <summary>Whose layers a placed cell's are, where <paramref name="host"/> places it: its own technology's when it is a chip, or when
    /// some layer it draws on means something else there; null when they are the host's.</summary>
    private static (Technology? Tech, bool Chip) OwnerOf(LayoutInstance placed, LayoutView cell, string cellDir, Technology? host)
        => ChipCells.OwnTechnologyOfChip(placed, cell, cellDir, host) is { } chip ? (chip, true)
         : ChipCells.OwnLayers(cell, cellDir, host) is { } some ? (some.Own, false) : (null, false);

    /// <summary>One primitive queued for chunk assignment during a compile — either one of this cell's
    /// OWN shapes (built through <see cref="BuildShapePath"/> in the second pass, so the path is
    /// constructed exactly once and <c>PathsConstructed</c> still counts real work) or one already-
    /// compiled chunk of a NESTED cell, to be folded in under <see cref="Matrix"/>. Bounds are computed
    /// in the first pass so the grid can be sized before any path exists — which is what keeps peak
    /// memory at one path per chunk instead of one per primitive.</summary>
    private readonly struct CompileItem
    {
        public required SKRect Bounds { get; init; }
        public LayoutShape? Shape { get; init; }
        public CompiledChunk? Child { get; init; }
        public SKMatrix Matrix { get; init; }
        public float MaxExtent { get; init; }
        public float FloorExtent { get; init; }
    }

    /// <param name="detailDbu">Vertex-decimation tolerance in THIS cell's own DBU, or 0 for exact
    /// geometry. Converted by the caller, because the conversion needs the placement's magnification:
    /// a device pixel is worth fewer cell-local DBU inside a 10x instance than outside one, and
    /// compiling the cell at the parent's tolerance would leave a magnified cell visibly coarse.</param>
    private static CompiledCellGeometry CompileCell(LayoutView subView, Technology? tech, string subBaseDir,
        HashSet<string> visiting, int depth, LayoutFrameCounters? counters, long detailDbu = 0)
    {
        var variants = _cellCompileCache.GetValue(subView, static _ => new CompiledVariants());
        if (variants.TryGet(detailDbu, out var cached) && cached.StillReadIn(tech)) return cached;

        var compiled = new CompiledCellGeometry();
        double dbuToUm = 1.0 / Math.Max(1, subView.DbuPerMicron);
        var localPs = new PathSpace(0, 0, dbuToUm);

        // ── Pass 1 — collect every primitive's BOUNDS, per layer, without building any path ────────
        var items = new Dictionary<(LayerKey Key, Technology? Own, int Above, bool SeeThrough), List<CompileItem>>();
        List<CompileItem> ItemsFor(LayerKey key, Technology? own = null, int above = 0, bool seeThrough = false)
        {
            if (items.TryGetValue((key, own, above, seeThrough), out var list)) return list;
            return items[(key, own, above, seeThrough)] = [];
        }

        // Own shapes. Bitmaps (not geometry, R-bmp-3) and Labels (text, not baked into a reusable
        // path aggregate — see the file header) are not represented in compiled instance geometry;
        // both are documented gaps in the L3a completion note, not silent omissions.
        foreach (var shape in subView.Shapes.Concat(BumpLands.Of(subView.Instances, subBaseDir, tech)))
        {
            if (shape is BitmapShape or LabelShape || shape.Generated == CircuitRF.Design.Layout.BoardShape.ModuleEdgeTag) continue;
            var bb = LayoutGeometry.BboxOf(shape);
            if (bb.IsEmpty) continue;
            var rect = NormalizedRect(localPs.X(bb.MinX), localPs.Y(bb.MinY), localPs.X(bb.MaxX), localPs.Y(bb.MaxY));
            // A PathShape's own Width is its thinness — its bbox says nothing about it, since a
            // hairline trace can run the length of the cell. Every other kind is as thin as its short
            // bbox side.
            float floor = shape is PathShape pw
                ? (float)localPs.Len(pw.Width)
                : Math.Min(rect.Width, rect.Height);
            ItemsFor(shape.Layer).Add(new CompileItem
            {
                Bounds = rect, Shape = shape, MaxExtent = Math.Max(rect.Width, rect.Height),
                FloorExtent = floor,
            });
        }

        // Own instances — recursively compiled and flattened into THIS cell's local space, so a
        // placement of THIS cell anywhere else needs no further per-frame recursion at all.
        foreach (var nested in subView.Instances)
        {
            var step = CellHierarchy.ResolveForWalk(nested, subBaseDir, visiting, depth, tech);
            if (step.State != InstanceResolutionState.Resolved)
            {
                var (ox0, oy0) = LayoutInstanceTransform.ArrayCellOrigin(nested, 0, 0);
                long half = CellHierarchy.PlaceholderHalfExtentDbu;
                compiled.BrokenPlaceholders.Add(NormalizedRect(
                    localPs.X(ox0 - half), localPs.Y(oy0 - half), localPs.X(ox0 + half), localPs.Y(oy0 + half)));
                continue;
            }

            visiting.Add(step.ResolvedCellDir!);
            // A nested cell is compiled at ITS OWN tolerance: the child's geometry is scaled by this
            // placement's linear factor on the way into the parent, so a device pixel is worth
            // 1/scale of the parent's tolerance down there. Passing the parent's own number would
            // over-thin a magnified child and under-thin a shrunken one.
            var (na, nb, nc, nd) = LayoutInstanceTransform.PathSpaceLinearCoefficients(nested);
            double nestedScale = Math.Sqrt(Math.Abs(na * nd - nb * nc));
            long childDetail = detailDbu > 0 && nestedScale > 0
                ? Math.Max(1, (long)(detailDbu / nestedScale))
                : 0;
            var owner = OwnerOf(nested, step.SourceView!, step.ResolvedCellDir!, tech);
            var ownLayers = owner is { Tech: not null, Chip: false } ? ChipCells.OwnLayers(step.SourceView!, step.ResolvedCellDir!, tech)?.Layers : null;
            var child = CompileCell(step.SubView!, owner.Chip ? owner.Tech : tech, CellHierarchy.LayoutBaseDirOf(step.ResolvedCellDir!), visiting, depth + 1, counters, childDetail);
            visiting.Remove(step.ResolvedCellDir!);
            if ((step.SourceView!.PCellOrigin is null || child.Inner.Count > 0) && !compiled.Inner.Any(i => ReferenceEquals(i.View, step.SourceView) && i.Placed.IsOwnDie == nested.IsOwnDie))
                compiled.Inner.Add((nested, step.SourceView!, step.ResolvedCellDir!, owner, child));

            double a = na, b = nb, c = nc, d = nd;
            int rows = Math.Max(1, nested.Rows), cols = Math.Max(1, nested.Cols);
            for (int r = 0; r < rows; r++)
            for (int col = 0; col < cols; col++)
            {
                var (originX, originY) = LayoutInstanceTransform.ArrayCellOrigin(nested, r, col);
                var m = new SKMatrix
                {
                    ScaleX = (float)a, SkewX = (float)b, TransX = localPs.X(originX),
                    SkewY = (float)c, ScaleY = (float)d, TransY = localPs.Y(originY),
                    Persp2 = 1f,
                };
                float childScale = LinearScaleOf(m);
                foreach (var childLayer in child.Layers)
                foreach (var childChunk in childLayer.Chunks)
                    ItemsFor(childLayer.Key,
                             childLayer.Own ?? (owner.Chip || ownLayers?.Contains(childLayer.Key) == true ? owner.Tech : null),
                             childLayer.Above + (owner.Chip ? 1 : 0), childLayer.SeeThrough || nested.FaceDown).Add(new CompileItem
                    {
                        Bounds = m.MapRect(childChunk.Bounds),
                        Child = childChunk,
                        Matrix = m,
                        MaxExtent = childChunk.MaxExtent * childScale,
                        FloorExtent = childChunk.FloorExtent * childScale,
                    });

                foreach (var rect in child.BrokenPlaceholders)
                    compiled.BrokenPlaceholders.Add(m.MapRect(rect));
                foreach (var corners in child.FaceDown) compiled.FaceDown.Add(m.MapPoints(corners));
                if (nested.FaceDown && !child.Bounds.IsEmpty) compiled.FaceDown.Add(m.MapPoints(CornersOf(child.Bounds)));
            }
        }

        // ── Pass 2 — size a grid per layer, then build each chunk's path once ──────────────────────
        foreach (var ((key, own, above, seeThrough), list) in items)
        {
            var cl = new CompiledLayerGeometry { Key = key, Own = own, Above = above, SeeThrough = seeThrough };
            compiled.Layers.Add(cl);
            BuildChunks(cl, list, localPs, counters, detailDbu);
        }

        // ── Pass 3 — the whole-cell footprint and primitive census the raster tier reads ───────────
        // Free here (a union over chunk bounds that pass 2 has just computed) and not derivable later
        // without walking every chunk again on every frame.
        bool anyBounds = false;
        var footprint = SKRect.Empty;
        void Grow(SKRect r)
        {
            if (!anyBounds) { footprint = r; anyBounds = true; }
            else footprint.Union(r);
        }
        foreach (var layer in compiled.Layers)
            foreach (var chunk in layer.Chunks)
            {
                Grow(chunk.Bounds);
                compiled.PrimitiveCount += chunk.PrimitiveBounds.Length;
            }
        foreach (var rect in compiled.BrokenPlaceholders) Grow(rect);
        compiled.Bounds = anyBounds ? footprint : SKRect.Empty;

        variants.Put(detailDbu, compiled);
        return compiled;
    }

    /// <summary>How much of its opacity the artwork of a part mounted face down keeps: what is under it shows through.</summary>
    private const float SeeThroughOpacity = 0.45f;

    private static SKPoint[] CornersOf(SKRect r) => [new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom)];

    /// <summary>The dashed outline that tells a part mounted face down from one that is face up. Each side is cut to the page first, since the
    /// number of dashes on a side otherwise grows with the zoom.</summary>
    private static void DrawFaceDownOutline(SKCanvas canvas, SKPoint[] corners, SKRect visible, LayoutRenderTheme theme, double scaleUm, LayoutFrameCounters counters)
    {
        float dash = DevicePixelsToPathSpace(scaleUm, 6), space = DevicePixelsToPathSpace(scaleUm, 4), width = DevicePixelsToPathSpace(scaleUm, 1.25);
        using var effect = SKPathEffect.CreateDash([dash, space], 0);
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width, Color = theme.RulerText, PathEffect = effect };
        using var path = new SKPath();
        visible.Inflate(2 * width, 2 * width);
        for (int i = 0; i < corners.Length; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % corners.Length]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            float from = 0, to = 1;
            if (!Cut(-dx, a.X - visible.Left) || !Cut(dx, visible.Right - a.X) || !Cut(-dy, a.Y - visible.Top) || !Cut(dy, visible.Bottom - a.Y)) continue;
            float period = (dash + space) / Math.Max(MathF.Sqrt(dx * dx + dy * dy), float.Epsilon);
            from = MathF.Floor(from / period) * period;   // the dashes stand still under a pan
            path.MoveTo(a.X + from * dx, a.Y + from * dy);
            path.LineTo(a.X + to * dx, a.Y + to * dy);

            bool Cut(float p, float q)
            {
                if (p == 0) return q >= 0;
                float t = q / p;
                if (p < 0) from = Math.Max(from, t); else to = Math.Min(to, t);
                return from < to;
            }
        }
        if (path.IsEmpty) return;
        canvas.DrawPath(path, paint);
        counters.DrawCalls++;
    }

    /// <summary>The uniform linear scale factor of a placement matrix. Every placement transform this
    /// renderer produces is a similarity (a multiple of 90 degrees, an optional mirror, and Mag), so
    /// <c>sqrt(|det|)</c> is exact rather than an approximation — which is what lets a nested chunk's
    /// own feature size be carried up into the parent cell as a single scalar.</summary>
    private static float LinearScaleOf(in SKMatrix m) =>
        (float)Math.Sqrt(Math.Abs((double)m.ScaleX * m.ScaleY - (double)m.SkewX * m.SkewY));

    /// <summary>Buckets <paramref name="list"/> into a square grid of <see cref="CompiledChunk"/>s and
    /// builds each one's aggregate path. A primitive is assigned by its bbox CENTER and then GROWS its
    /// chunk's bounds to contain itself, so a chunk's stored bounds are always a true superset of what
    /// it draws — culling against them can never drop visible geometry, which is what makes stage 1
    /// pixel-identical to the unchunked path it replaces.</summary>
    private static void BuildChunks(CompiledLayerGeometry cl, List<CompileItem> list, PathSpace localPs,
                                    LayoutFrameCounters? counters, long detailDbu)
    {
        if (list.Count == 0) return;

        var layerBounds = list[0].Bounds;
        foreach (var it in list) layerBounds.Union(it.Bounds);

        int gridN = Math.Clamp(
            (int)Math.Ceiling(Math.Sqrt(list.Count / (double)TargetPrimitivesPerChunk)), 1, MaxChunkGridSide);

        double cw = Math.Max(layerBounds.Width  / gridN, 1e-12);
        double ch = Math.Max(layerBounds.Height / gridN, 1e-12);

        var buckets = new List<CompileItem>?[gridN * gridN];
        foreach (var it in list)
        {
            int gx = Math.Clamp((int)(((it.Bounds.Left + it.Bounds.Right) / 2 - layerBounds.Left) / cw), 0, gridN - 1);
            int gy = Math.Clamp((int)(((it.Bounds.Top + it.Bounds.Bottom) / 2 - layerBounds.Top) / ch), 0, gridN - 1);
            (buckets[gy * gridN + gx] ??= []).Add(it);
        }

        foreach (var bucket in buckets)
        {
            if (bucket is null) continue;
            var chunk = new CompiledChunk { Bounds = bucket[0].Bounds };
            var prims = new List<SKRect>(bucket.Count);
            List<SKPath>? rings = null;

            foreach (var it in bucket)
            {
                chunk.Bounds.Union(it.Bounds);
                if (it.MaxExtent > chunk.MaxExtent) chunk.MaxExtent = it.MaxExtent;
                if (it.FloorExtent < chunk.FloorExtent) chunk.FloorExtent = it.FloorExtent;

                if (it.Shape is { } shape)
                {
                    var path = BuildShapePath(shape, localPs, counters, detailDbu);
                    if (path is null || path.IsEmpty) { path?.Dispose(); continue; }
                    // Ring geometry is kept whole and drawn on its own — folding it into the shared
                    // NonZero-filled aggregate is what deleted a drill chart. See CompiledChunk.Rings.
                    if (IsRingGeometry(shape)) (rings ??= []).Add(path);
                    else { chunk.Geometry.AddPath(path); path.Dispose(); }
                    prims.Add(it.Bounds);
                }
                else if (it.Child is { } child)
                {
                    var m = it.Matrix;
                    chunk.Geometry.AddPath(child.Geometry, in m);
                    // A nested cell's rings stay individual all the way up: merging them HERE would
                    // reintroduce, one level higher, exactly the cancellation they were kept out of.
                    foreach (var ring in child.Rings)
                    {
                        var placed = new SKPath(ring);
                        placed.Transform(m);
                        (rings ??= []).Add(placed);
                    }
                    foreach (var pb in child.PrimitiveBounds) prims.Add(m.MapRect(pb));
                }
            }

            if (chunk.Geometry.IsEmpty && rings is null) continue;
            if (rings is not null) chunk.Rings = rings.ToArray();
            chunk.PrimitiveBounds = prims.ToArray();
            double areaSum = 0, semiSum = 0;
            foreach (var pb in chunk.PrimitiveBounds)
            {
                double w = pb.Width, h = pb.Height;
                areaSum += w * h;
                semiSum += w + h;
            }
            chunk.AreaSum = areaSum;
            chunk.SemiPerimeterSum = semiSum;
            chunk.BoundsArea = (double)chunk.Bounds.Width * chunk.Bounds.Height;
            chunk.Occupancy = OccupancyOf(chunk.Bounds, chunk.PrimitiveBounds);
            cl.Chunks.Add(chunk);
        }
    }

    /// <summary>Which cells of an <see cref="OccupancyGrid"/>-square grid over <paramref name="bounds"/>
    /// any rect in <paramref name="prims"/> touches, as a bitmask — see
    /// <see cref="CompiledChunk.Occupancy"/> for what the coarse tier does with it. Computed once per
    /// chunk at compile time, O(primitives), no allocation.</summary>
    private static ulong OccupancyOf(SKRect bounds, SKRect[] prims)
    {
        if (prims.Length == 0) return 0;
        // A degenerate side means every primitive is on one line: there is no area to be wrong about,
        // and the tier's own BoundsArea gate already refuses such a chunk.
        double w = bounds.Width, h = bounds.Height;
        if (!(w > 0) || !(h > 0)) return 0;

        ulong mask = 0;
        foreach (var p in prims)
        {
            int x0 = CellIndex(p.Left, bounds.Left, w), x1 = CellIndex(p.Right, bounds.Left, w);
            int y0 = CellIndex(p.Top, bounds.Top, h), y1 = CellIndex(p.Bottom, bounds.Top, h);
            for (int gy = y0; gy <= y1; gy++)
                for (int gx = x0; gx <= x1; gx++)
                    mask |= 1UL << (gy * OccupancyGrid + gx);
        }
        return mask;
    }

    private static int CellIndex(float v, float origin, double span) =>
        Math.Clamp((int)((v - origin) / span * OccupancyGrid), 0, OccupancyGrid - 1);

    // ── The raster tier ───────────────────────────────────────────────────────────────────────────
    //
    // WHAT IT EXISTS BECAUSE OF (owner report, 2026-09-04). A 10x10 array of an imported two-layer
    // board — 3,284 shapes, 673,345 vertices, 615,473 of them on one layer — rendered at Zoom-to-Fit
    // at 1,870 ms PER FRAME, and the first frame of it took 36.7 s in the running application. At that
    // frame rate everything else in the window redraws at the layout canvas's rate too (one compositor
    // per application), which is what "the Project Tree expander almost stops and the Messages panel is
    // unusable" actually was. Memory was never the problem: the whole session measured 234 MB.
    //
    // WHY THE EXISTING TIERS COULD NOT REACH IT. Chunk culling, stroke elision and the coarse tier are
    // all keyed on a chunk's LARGEST PRIMITIVE being a few device pixels — they were built for a dense
    // field of tiny identical primitives (a MIM capacitor's 24,964 vias) and they work. A PCB is the
    // opposite shape of content: a few thousand LARGE polygons, hundreds of vertices each, any one of
    // which spans a good fraction of the board. Its chunks never come under the elision threshold at
    // any zoom where the board is still visible, so every placement handed Skia the cell's whole
    // geometry. Measured: one placement 86 device pixels wide still cost 27 ms.
    //
    // THE FIX IS ORTHOGONAL TO ALL THREE, which is why it is a tier of its own rather than a tuning of
    // theirs: when a cell is small on screen, what it costs should be set by the PIXELS it occupies and
    // not by the geometry behind them. Rasterize the cell once at the placement's exact device scale
    // and blit that image per placement. Exact by construction for an array, because every placement of
    // one instance shares one scale and one rotation, and the difference between them is a translation.
    //
    // GATED ON THE COST ACTUALLY BEING SAVED, never applied speculatively:
    //   * more than one placement is on screen — with one, rasterizing is the same work plus a surface;
    //   * the placement is at or under InstanceRasterMaxDevicePixels on its longest side, so the image
    //     is never upscaled and never large;
    //   * the cell carries at least MinInstanceRasterPrimitives primitives, so a cheap cell keeps the
    //     exact geometry path it has always had (and every small-array pixel test with it).

    /// <summary>Longest on-screen side, in device pixels, at or under which a placement is drawn from a
    /// cached raster of its cell instead of from the cell's geometry. 1,024 caps one cached image at
    /// 4 MB and is comfortably past the size at which a cell stops being a recognisable thing on screen
    /// and becomes a component footprint; above it, per-chunk culling has real work to do again because
    /// only part of the cell is on screen.</summary>
    internal const double DefaultInstanceRasterMaxDevicePixels = 1024.0;

    /// <summary>Primitive count at or above which a cell is worth rasterizing. Below it the geometry
    /// path is already a handful of draw calls and an offscreen surface costs more than it saves — and
    /// keeping small cells on the exact path is also what stops this tier from perturbing the
    /// pixel-comparison tests that render two- and three-cell arrays.</summary>
    private const int MinInstanceRasterPrimitives = 256;

    /// <summary>Linear sampling with no mipmap. The image is blitted at the scale it was rasterized at,
    /// under a translation and at most a 90-degree rotation or mirror, so sampling never actually
    /// resamples — this is what Skia does at 1:1, spelled out rather than left to a default that has
    /// changed between SkiaSharp versions.</summary>
    private static readonly SKSamplingOptions InstanceRasterSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    /// <summary>
    /// The raster tier's cache lookup and, on a miss, its build. Returns null when the tier does not
    /// apply, in which case the caller draws the cell's geometry exactly as it always has — every
    /// refusal path here is a fall-through to correct-and-slower, never to wrong.
    /// </summary>
    /// <param name="scale">Device pixels per cell-local path unit.</param>
    /// <param name="drawCell">The caller's own cell-drawing closure, run into the offscreen surface so
    /// the blitted pixels and the geometry path can never be two different definitions of the cell.</param>
    private static RasterSnapshot? TryBuildInstanceRaster(
        CompiledCellGeometry compiled, int visiblePlacements, float scale, int visualKey,
        double maxDevicePixelsOption, float grow,
        Action<SKCanvas, SKRect?, LayoutFrameCounters> drawCell, LayoutFrameCounters counters)
    {
        double maxDevicePixels = maxDevicePixelsOption switch
        {
            < 0 => 0,                                   // the tier is switched off (tests, exports)
            0   => DefaultInstanceRasterMaxDevicePixels,
            _   => maxDevicePixelsOption,
        };
        if (maxDevicePixels <= 0) return null;
        if (visiblePlacements < 2) return null;
        if (compiled.PrimitiveCount < MinInstanceRasterPrimitives) return null;
        if (compiled.Bounds.IsEmpty || scale <= 0 || !float.IsFinite(scale)) return null;

        // The cell's own bounds grown by the half-stroke overhang: a hairline centred on the boundary
        // paints outside it, and an image cropped to the bare bounds would clip that half pixel off
        // every placement. The same `grow` the elision and coarse tiers are keyed by, for the same
        // reason — it IS the overhang.
        var source = new SKRect(compiled.Bounds.Left - grow, compiled.Bounds.Top - grow,
                                compiled.Bounds.Right + grow, compiled.Bounds.Bottom + grow);

        double wPx = source.Width * scale, hPx = source.Height * scale;
        if (!(wPx > 0) || !(hPx > 0)) return null;
        if (Math.Max(wPx, hPx) > maxDevicePixels) return null;

        var hit = compiled.Raster;
        if (hit is not null && hit.Scale == scale && hit.VisualKey == visualKey) return hit;

        int w = Math.Max(1, (int)Math.Ceiling(wPx));
        int h = Math.Max(1, (int)Math.Ceiling(hPx));

        SKSurface? surface = null;
        try
        {
            surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (surface is null) return null;               // out of memory: fall through to geometry

            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            // Cell-local path space -> this surface's pixels, at exactly the scale the placement would
            // have drawn at. Every device-pixel-denominated decision inside drawCell (stroke widths,
            // the elision and coarse thresholds) therefore resolves the same way it would have on the
            // real canvas, which is what makes the substitution a cache rather than a second look.
            c.Scale(scale);
            c.Translate(-source.Left, -source.Top);
            // Into a counter of its OWN, never the frame's. DrawCalls answers "what did this frame
            // issue to the canvas", and one blit per placement IS that answer; the build behind it is
            // amortized over every placement and every later frame at this zoom, so folding it into
            // the same number would make one counter mean two things. The renderer already keeps
            // "built" and "drawn" apart this way for paths and paints.
            drawCell(c, null, new LayoutFrameCounters());   // no culling: the whole cell, for every placement
            counters.InstanceRastersBuilt++;

            var snapshot = new RasterSnapshot(scale, visualKey, surface.Snapshot(), source);
            compiled.Raster = snapshot;                     // single reference assignment — see the field
            return snapshot;
        }
        catch (Exception)
        {
            // A surface this small failing is not a situation worth a message, and there is a correct
            // slower path one line away.
            return null;
        }
        finally { surface?.Dispose(); }
    }

    /// <summary>Splits one compiled layer's chunks at <paramref name="grow"/> into the ones the coarse
    /// tier collapses (batched into a single path of their own bounds) and the ones that still draw
    /// individually. Both gates are functions of grow alone — see
    /// <see cref="CompiledLayerGeometry.Coarse"/> for why that is exact and not a simplification — so the
    /// result is cacheable for the whole of a pan gesture.</summary>
    private static CoarseGeometry BuildCoarse(CompiledLayerGeometry layer, float grow,
                                              double elisionThreshold, double coarseCoverage)
    {
        // grow is GeometryStrokeDevicePixels/2 device pixels in path space, so a chunk is on the
        // elision tier when its largest primitive is under elisionThreshold DEVICE pixels — i.e. under
        // that many multiples of (2 * grow / GeometryStrokeDevicePixels) in path space.
        double pathSpacePerDevicePixel = 2.0 * grow / GeometryStrokeDevicePixels;
        double elisionExtent = elisionThreshold * pathSpacePerDevicePixel;

        SKPath? collapsed = null;
        var collapsedBounds = SKRect.Empty;
        int collapsedCount = 0;
        List<CompiledChunk>? rest = null;

        foreach (var chunk in layer.Chunks)
        {
            // Both gates, and the second is not redundant: CoverageAt is an area SUM and double-counts
            // overlap, so it reads >= 1 on a chunk whose material piles into one corner. See
            // CompiledChunk.Occupancy — a cell no primitive reaches is emptiness a collapse would paint.
            if (chunk.MaxExtent < elisionExtent && chunk.PrimitiveBounds.Length > 0
                && chunk.CoverageAt(grow) >= coarseCoverage
                && chunk.PrimitivesReachEveryCell)
            {
                // Grown by the same half-stroke the elision tier grows its own rects by, so the
                // collapsed block ends exactly where the elided one would have.
                var b = new SKRect(chunk.Bounds.Left - grow, chunk.Bounds.Top - grow,
                                   chunk.Bounds.Right + grow, chunk.Bounds.Bottom + grow);
                (collapsed ??= new SKPath()).AddRect(b);
                if (collapsedCount == 0) collapsedBounds = b; else collapsedBounds.Union(b);
                collapsedCount++;
                continue;
            }
            (rest ??= []).Add(chunk);
        }

        return new CoarseGeometry(grow, collapsed, collapsedBounds, collapsedCount,
                                  rest is null ? [] : rest.ToArray());
    }

    /// <summary>Draws every candidate instance placement — R-L3a §4/§5/§8 (culling already applied by
    /// the caller's spatial-index query; LOD and the missing/broken placeholder are decided here).</summary>
    private static void DrawInstances(SKCanvas canvas, LayoutView view, Technology? tech,
        IReadOnlyList<LayoutSpatialEntry> candidates, IReadOnlyDictionary<int, LayoutInstance> dragOverrides,
        LayoutRenderOptions opts, PathSpace ps, double scaleUm, SKRect visiblePathRect,
        LayoutFrameCounters counters, HashSet<string> missingCellRefs, bool drawOutlines = true)
    {
        string baseDir = opts.BaseDir ?? "";
        double lodThreshold = EffectiveLodPixelThreshold(opts);
        double elisionThreshold = opts.StrokeElisionPixelThreshold != 0
            ? opts.StrokeElisionPixelThreshold : DefaultStrokeElisionDevicePixels;
        double coarseCoverage = opts.CoarseCoverageThreshold != 0
            ? opts.CoarseCoverageThreshold : DefaultCoarseCoverageThreshold;
        double devicePxPerDbu = scaleUm * ps.DbuToUm;
        var layerMap = LayerCanvasContrast.DrawnLayerMap(tech, opts.Theme.Background);
        var chipLayerMaps = new Dictionary<Technology, Dictionary<LayerKey, LayerDef>?>(ReferenceEqualityComparer.Instance);
        Dictionary<LayerKey, LayerDef>? LayerMapOf(Technology own)
            => chipLayerMaps.TryGetValue(own, out var map) ? map : chipLayerMaps[own] = LayerCanvasContrast.DrawnLayerMap(own, opts.Theme.Background);

        bool chipsVisible = tech is not { ChipsVisible: false }, anyLayerVisible = tech is null || tech.Layers.Exists(l => l.Visible);

        // One answer per distinct cell per frame, for frameResolutions' reason: each costs a file stat or two.
        var frameOwners = new Dictionary<(LayoutView View, bool OwnDie), (Technology? Tech, bool Chip, IReadOnlySet<LayerKey>? Layers)>();
        var frameCompiled = new Dictionary<(LayoutView View, long Detail, Technology? Tech), CompiledCellGeometry>();

        // Built on first broken instance and shared by every one after it, so a workspace that has
        // lost a whole library pays for one set of paints rather than one per placement — and a
        // layout with nothing broken (the overwhelmingly common case) pays for none.
        BrokenPlaceholderPaints? brokenPaints = null;

        // ── One resolution per distinct CellRef per FRAME ────────────────────────────────────────
        //
        // A broken reference costs a real filesystem stat every time it is resolved: CellStat caches
        // a TRUE answer for its freshness bound but deliberately never caches a FALSE one (R-sl4-8 —
        // a cell folder missing because a share blinked has to be re-asked on the very next resolve,
        // not T later). That rule is right for RESOLUTION and wrong for PAINTING, because the
        // renderer re-resolves every visible instance on every frame: 5,000 broken placements
        // measured 390 ms per frame, essentially all of it syscalls.
        //
        // The fix belongs here rather than in CellStat, and it is not a weakening of R-sl4-8: a memo
        // scoped to ONE frame cannot show anyone a stale answer, since no folder can meaningfully
        // appear halfway through a paint. It also matches the shape of the real failure — a workspace
        // that has lost one library has thousands of instances pointing at a handful of missing cells,
        // so this collapses thousands of stats into a handful.
        // Keyed on the reference AND the side: a bottom placement of a cell resolves to a different
        // (layer-swapped) view from a top one (brief-bsp-1 R-bsp1-6).
        var frameResolutions = new Dictionary<(string CellRef, PlacementSide Side), InstanceResolutionStep>();

        try
        {
        foreach (var entry in candidates)
        {
            if (entry.Kind != SpatialEntryKind.Instance) continue;
            if (entry.Index < 0 || entry.Index >= view.Instances.Count) continue;
            // A live move-drag renders the translated preview clone in place of the stored instance —
            // the model itself is untouched until the drag commits (mirrors dragOverrides for shapes).
            var inst = dragOverrides.TryGetValue(entry.Index, out var ov) ? ov : view.Instances[entry.Index];

            // baseDir is fixed for this whole call (the sub-cell descent happens inside CompileCell,
            // not here), so the reference string alone is the identity.
            if (!frameResolutions.TryGetValue((inst.CellRef, inst.Side), out var step))
            {
                step = CellHierarchy.ResolveForWalk(
                    inst, baseDir, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0, tech);
                frameResolutions[(inst.CellRef, inst.Side)] = step;
            }

            if (step.State != InstanceResolutionState.Resolved)
            {
                brokenPaints ??= new BrokenPlaceholderPaints(opts.Theme, scaleUm);
                DrawBrokenInstancePlaceholder(canvas, inst, step.State, ps, scaleUm, brokenPaints, counters);
                if (!string.IsNullOrEmpty(inst.CellRef)) missingCellRefs.Add(inst.CellRef);
                continue;
            }

            // pcell-parameter-handles.md: while a parameter grip is being dragged live, the instance
            // draws the REGENERATED artwork in place of its own resolved cell. The model and the
            // generated cell on disk are untouched until the drag commits — the same rule
            // dragOverrides already follows for a shape move, one level up.
            var subView = step.SubView!;
            if (opts.Overlay?.PCellHandlePreview is { } handlePreview && handlePreview.InstanceIndex == entry.Index)
                subView = handlePreview.GhostView;

            // Deliberately the STORED cell's bbox even when a preview is substituted: this drives the
            // LOD decision only ("is this too small to draw at all"), and a grip drag never changes a
            // cell's size by orders of magnitude mid-gesture.
            var overallBbox = CellHierarchy.InstanceBbox(inst, baseDir);
            if (overallBbox.IsEmpty) continue;
            double screenW = (overallBbox.MaxX - overallBbox.MinX) * devicePxPerDbu;
            double screenH = (overallBbox.MaxY - overallBbox.MinY) * devicePxPerDbu;
            if (Math.Max(screenW, screenH) < lodThreshold)
            {
                // The mark stands for the cell's artwork, so it goes when that does.
                if ((chipsVisible && anyLayerVisible) || (OwnerOf(inst, step.SourceView!, step.ResolvedCellDir!, tech).Chip ? chipsVisible : anyLayerVisible))
                {
                    DrawMinimalInstanceMark(canvas, overallBbox, ps, scaleUm);
                    counters.InstancesDrawn++;
                }
                continue;
            }

            var (a, b, c, d) = LayoutInstanceTransform.PathSpaceLinearCoefficients(inst);
            int rows = Math.Max(1, inst.Rows), cols = Math.Max(1, inst.Cols);
            float placementScale = (float)Math.Sqrt(Math.Abs(a * d - b * c));

            // The decimation tolerance in THIS CELL'S own DBU. A cell-local DBU is worth
            // (its own dbuToUm) x (this placement's linear scale) x (device px per micron) on screen,
            // which is the same chain the elision tier below already walks for a feature size — so the
            // cell is thinned against what the SCREEN can show, not against the parent's units. Two
            // placements of one cell at different magnifications therefore ask for different
            // tolerances, which the variant cache keeps separately rather than fighting over one slot.
            double subDbuToUm = 1.0 / Math.Max(1, subView.DbuPerMicron);
            long cellDetailDbu = opts.DetailPixelThreshold < 0
                ? 0
                : LayoutRenderDetail.ToleranceDbu(
                    opts.DetailPixelThreshold > 0 ? opts.DetailPixelThreshold : DefaultDetailPixelThreshold,
                    subDbuToUm * placementScale * scaleUm);

            // The DFS path for the descent below this top-level instance — its own cell, and nothing
            // else, exactly as before. Built here rather than around the resolve so a memoized
            // resolution does not have to carry a mutable set with it, and so a BROKEN instance
            // (which never descends) allocates nothing at all.
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { step.ResolvedCellDir! };
            // A chip (a cell of another technology) is drawn in its OWN layer table: by the board's, its metal 1 took
            // the board's top copper colour and every other layer whatever the board numbers that layer.
            if (!frameOwners.TryGetValue((step.SourceView!, inst.IsOwnDie), out var cellOwner))
            {
                var (own, chip) = OwnerOf(inst, step.SourceView!, step.ResolvedCellDir!, tech);
                frameOwners[(step.SourceView!, inst.IsOwnDie)] = cellOwner =
                    (own, chip, own is null || chip ? null : ChipCells.OwnLayers(step.SourceView!, step.ResolvedCellDir!, tech)?.Layers);
            }
            var cellTech = cellOwner.Chip ? cellOwner.Tech : null;
            if (!frameCompiled.TryGetValue((subView, cellDetailDbu, cellTech), out var compiled))
                frameCompiled[(subView, cellDetailDbu, cellTech)] = compiled =
                    CompileCell(subView, cellTech ?? tech, CellHierarchy.LayoutBaseDirOf(step.ResolvedCellDir!), visiting, 1, counters, cellDetailDbu);

            if (cellOwner.Chip && inst.Lands == PartLands.Automatic)
                foreach (var land in BumpLands.Of(inst, step.SourceView!, step.ResolvedCellDir!, view.Instances, entry.Index, baseDir, tech).OfType<CircleShape>())
                {
                    var def = layerMap is not null && layerMap.TryGetValue(land.Layer, out var found) ? found : FallbackPalette.For(land.Layer);
                    if (!def.Visible) continue;
                    var ink = new SKColor(def.Color.R, def.Color.G, def.Color.B);
                    using var fill = LayerFillPaint.Create(def, tech?.FindFillPattern(def.FillPattern), ink, scaleUm, counters);
                    using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = DevicePixelsToPathSpace(scaleUm, GeometryStrokeDevicePixels), Color = ink };
                    float cx = ps.X(land.Cx), cy = ps.Y(land.Cy), radius = (float)(land.R * ps.DbuToUm);
                    canvas.DrawCircle(cx, cy, radius, fill);
                    if (drawOutlines) canvas.DrawCircle(cx, cy, radius, line);
                }

            // Resolved once per candidate instance, reused across every placement (R-L3a-3's "N matrix
            // draws" — not N paint allocations). Magnification is baked into the stroke width HERE
            // (gate 3): the compiled Stroke path is unscaled cell-local geometry, so the on-screen
            // width after this instance's own Mag (part of the placement matrix) must be pre-divided
            // by Mag to still land on GeometryStrokeDevicePixels device pixels.
            var layerVisuals = new List<(CompiledLayerGeometry Layer, SKPaint FillPaint, SKPaint StrokePaint, SKPaint ElidedPaint)>();
            double strokeScale = scaleUm * Math.Max(Math.Abs(inst.Mag), 1e-9);

            // Everything the rasterized pixels depend on EXCEPT the scale, which the snapshot carries
            // separately. Accumulated here rather than recomputed later so a layer hidden, a colour
            // edited, a stipple changed or a re-compile at a different tolerance is a raster MISS
            // instead of a stale blit — the failure mode a cache keyed on scale alone would have.
            var visualKey = new HashCode();
            visualKey.Add(cellDetailDbu);
            visualKey.Add(drawOutlines);
            visualKey.Add(elisionThreshold);
            visualKey.Add(coarseCoverage);
            visualKey.Add(opts.Theme.Warning.ToString());
            // ── PAINT ORDER IS ZOrder, NEVER THE ORDER THE CELL'S SHAPES HAPPEN TO BE STORED IN ──
            // CompileCell buckets a cell's geometry into a Dictionary keyed by LayerKey, so
            // compiled.Layers comes back in FIRST-ENCOUNTER order — the order the shapes sit in the
            // .clay, which has nothing to do with the technology. Drawn that way, a placed cell whose
            // bottom-copper shape happened to be stored after its top-copper one painted the BOTTOM
            // layer over the top one: exactly the "my top layer is masked by the layer below" report,
            // and it flipped on nothing but the order of two lines in a file. Top-level shapes never
            // had it — DrawLayer's caller sorts — so the same design read correctly until its geometry
            // was placed as a cell.
            //
            // Sorted HERE rather than inside CompileCell because the compile cache is keyed on the
            // cell and the detail tolerance ONLY, not on the technology: an order baked in there would
            // survive a ZOrder edit in the technology editor and repaint nothing. Ties break on the
            // key so two layers sharing a ZOrder still paint in one fixed order rather than in
            // whatever order the dictionary walked.
            var orderedLayers = new List<(CompiledLayerGeometry Layer, LayerDef Def, Technology? Tech)>(compiled.Layers.Count);
            foreach (var compiledLayer in compiled.Layers)
            {
                var own = compiledLayer.Own ?? cellTech ?? (cellOwner.Layers?.Contains(compiledLayer.Key) == true ? cellOwner.Tech : null);
                var map = own is null ? layerMap : LayerMapOf(own);
                var def = map is not null && map.TryGetValue(compiledLayer.Key, out var found) ? found : FallbackPalette.For(compiledLayer.Key);
                if (cellOwner.Chip || compiledLayer.Above > 0)
                {
                    counters.PlacesChips = true;
                    if (!chipsVisible) continue;
                }
                else if (own is null) counters.PlacedLayers.Add(compiledLayer.Key);
                // The board's own artwork on a layer it numbers differently is hidden with the board's layer of that name, or with
                // that number when it has none.
                else if (tech?.Layers.FirstOrDefault(l => LayoutLayerMapping.NamesMatch(l.Name, def.Name)) is { } named) { if (!named.Visible) continue; }
                else
                {
                    counters.PlacedLayers.Add(compiledLayer.Key);
                    if (layerMap is not null && layerMap.TryGetValue(compiledLayer.Key, out var numbered) && !numbered.Visible) continue;
                }
                orderedLayers.Add((compiledLayer, def, own ?? tech));
            }
            orderedLayers.Sort(static (x, y) =>
            {
                int c = x.Layer.Above.CompareTo(y.Layer.Above);   // a chip stands on the artwork of the cell that places it
                if (c != 0) return c;
                c = x.Def.ZOrder.CompareTo(y.Def.ZOrder);
                if (c != 0) return c;
                c = x.Layer.Key.Layer.CompareTo(y.Layer.Key.Layer);
                return c != 0 ? c : x.Layer.Key.Datatype.CompareTo(y.Layer.Key.Datatype);
            });

            foreach (var (layer, def, drawTech) in orderedLayers)
            {
                if (!def.Visible) continue;
                var color = new SKColor(def.Color.R, def.Color.G, def.Color.B);
                // The same rule DrawLayer states one level up: A SUBSTITUTION REPRODUCES WHAT THE
                // FRAME'S OWN OUTLINE DECISION WOULD HAVE PRODUCED, never something brighter. When the
                // frame outlines, a substitution stands in for a fill PLUS a solid outline and solid is
                // right (unchanged, and the pixel tests that pin it stay pixel-identical). When it does
                // not, there is no solid outline to stand in for, and painting one anyway is what made a
                // single drill chart render half bright and half ghosted.
                byte fillAlpha = (byte)Math.Clamp(Math.Round(def.FillOpacity * 255.0), 0, 255);
                byte substituteAlpha = drawOutlines ? (byte)255 : fillAlpha;
                if (inst.FaceDown || layer.SeeThrough) substituteAlpha = (byte)(substituteAlpha * SeeThroughOpacity);
                visualKey.Add(layer.Key);
                visualKey.Add(layer.Above);
                bool seeThrough = inst.FaceDown || layer.SeeThrough;
                visualKey.Add(seeThrough);
                visualKey.Add(def.Color.R); visualKey.Add(def.Color.G); visualKey.Add(def.Color.B);
                visualKey.Add(def.FillOpacity);
                visualKey.Add(def.FillPattern);
                layerVisuals.Add((
                    layer,
                    // The instance's own magnification is folded in, exactly as it is for the stroke
                    // width just below: a stipple inside a 10x instance must stay the same size on
                    // screen as the same layer's stipple outside it, or one cell's metal reads as a
                    // different layer from another's.
                    LayerFillPaint.Create(def, drawTech?.FindFillPattern(def.FillPattern), color, strokeScale, counters),
                    new SKPaint
                    {
                        IsAntialias = true, Style = SKPaintStyle.Stroke,
                        StrokeWidth = DevicePixelsToPathSpace(strokeScale, GeometryStrokeDevicePixels),
                        // When the frame IS outlining, this paint draws the frame's outlines and is
                        // solid, as it always has been. When it is not, the only thing left using it is
                        // the per-chunk visibility floor's rescue, which is a substitution.
                        Color = color.WithAlpha(substituteAlpha),
                    },
                    // The elision and coarse tiers' paint. When the frame outlines, that is the STROKE's
                    // solid alpha: at the few-device-pixel sizes they engage at the outline is
                    // essentially the whole visible shape and the fill interior is sub-pixel, so
                    // carrying the fill's own (often partial) opacity across would visibly dim a dense
                    // field that today reads solid. When the frame does not outline, see substituteAlpha.
                    new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = color.WithAlpha(substituteAlpha) }));
                if (seeThrough && layerVisuals[^1].FillPaint is { } fill) fill.Color = fill.Color.WithAlpha((byte)(fill.Color.Alpha * SeeThroughOpacity));
            }

            using var brokenFillPaint = compiled.BrokenPlaceholders.Count > 0
                ? new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = opts.Theme.Warning.WithAlpha(40) } : null;
            using var brokenStrokePaint = compiled.BrokenPlaceholders.Count > 0
                ? new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = DevicePixelsToPathSpace(scaleUm, GeometryStrokeDevicePixels), Color = opts.Theme.Warning, PathEffect = SKPathEffect.CreateDash([6f, 4f], 0) }
                : null;

            float chunkGrow = DevicePixelsToPathSpace(strokeScale, GeometryStrokeDevicePixels) / 2f;

            // ── The whole cell, in its own local path space ───────────────────────────────────────
            // Lifted out of the placement loop so the raster tier below can run the IDENTICAL code
            // into an offscreen surface: a blit that came from a different drawing path would be a
            // second definition of what a cell looks like, and the two would drift.
            //
            // `localVisible` is the viewport mapped back into cell-local space, or null when there is
            // nothing to cull against (an un-invertible placement matrix, or the raster pass, which
            // draws the cell whole precisely so that every placement can share it).
            void DrawCellGeometry(SKCanvas target, SKRect? localVisible, LayoutFrameCounters sink)
            {
                bool culls = localVisible.HasValue;
                var visible = localVisible ?? default;
                foreach (var (layer, fillPaint, strokePaint, elidedPaint) in layerVisuals)
                {
                    // L2f — the coarse tier. Every chunk whose grown geometry already fills its own
                    // bounds (see DefaultCoarseCoverageThreshold) is drawn as ONE rect, and all of
                    // them together as ONE path per layer rather than one draw call per chunk: at
                    // the zoom levels this engages at a whole 500um cell is a hundred device pixels
                    // wide, so per-chunk culling has nothing left to save and per-chunk draw CALLS
                    // become the cost that is left. The split is cached on the layer, keyed by the
                    // same grow amount the elision tier's own per-chunk cache is keyed by, so a pan
                    // — where this matters — never rebuilds it and a zoom step rebuilds it once.
                    var coarse = layer.Coarse;
                    if (coarseCoverage > 0 && (coarse is null || coarse.Grow != chunkGrow))
                        layer.Coarse = coarse = BuildCoarse(layer, chunkGrow, elisionThreshold, coarseCoverage);

                    IReadOnlyList<CompiledChunk> drawIndividually = layer.Chunks;
                    if (coarseCoverage > 0 && coarse is not null)
                    {
                        drawIndividually = coarse.Rest;
                        if (coarse.Collapsed is not null
                            && (!culls || visible.IntersectsWith(coarse.CollapsedBounds)))
                        {
                            target.DrawPath(coarse.Collapsed, elidedPaint);
                            sink.DrawCalls++;
                        }
                    }

                    foreach (var chunk in drawIndividually)
                    {
                        if (culls && !visible.IntersectsWith(chunk.Bounds)) continue;

                        // L2e stage 2 — a chunk whose largest primitive lands under a few device
                        // pixels draws as ONE solid fill of its primitives' bounding rects, grown by
                        // half the stroke width it would otherwise have been given, instead of a
                        // fill pass plus a stroke pass over the real geometry. Stroking is where the
                        // time actually went: tessellating an outline for ~100k segments measured
                        // 82 ms against the fill's 20 ms on the 24,964-via MIM cap, for an outline
                        // drawn on a 2.1-pixel square. The grown bbox covers the same pixels the
                        // stroke would have, and at this size a primitive and its bbox are
                        // indistinguishable — the same equivalence AddMinimalRect already trades on.
                        if (chunk.MaxExtent * placementScale * scaleUm < elisionThreshold
                            && chunk.PrimitiveBounds.Length > 0)
                        {
                            float grow = DevicePixelsToPathSpace(strokeScale, GeometryStrokeDevicePixels) / 2f;
                            var elided = chunk.Elided;
                            if (elided is null || elided.Grow != grow)
                            {
                                var built = new SKPath();
                                foreach (var pb in chunk.PrimitiveBounds)
                                    built.AddRect(new SKRect(pb.Left - grow, pb.Top - grow, pb.Right + grow, pb.Bottom + grow));
                                chunk.Elided = elided = new ElidedGeometry(grow, built);
                            }
                            target.DrawPath(elided.Path, elidedPaint);
                            sink.DrawCalls++;
                            continue;
                        }

                        if (!chunk.Geometry.IsEmpty)
                        {
                            target.DrawPath(chunk.Geometry, fillPaint);
                            sink.DrawCalls++;
                        }

                        // Ring geometry, one draw call each — it may not share the chunk's aggregate
                        // (CompiledChunk.Rings). There are a handful of these per cell against tens of
                        // thousands of ordinary primitives, and only on the exact tier.
                        foreach (var ring in chunk.Rings)
                        {
                            target.DrawPath(ring, fillPaint);
                            sink.DrawCalls++;
                        }

                        // The frame-wide outline decision reaches instance geometry too — it is the
                        // same constant-device-pixel stroke over the same kind of geometry, and on
                        // an imported board PLACED as a cell it is the same overwhelming majority
                        // of the frame (measured: 226 ms for one placement of the board in
                        // LayoutRenderDetail's note, against 18 ms for the identical geometry drawn
                        // as top-level shapes, which had already had this applied). The floor below
                        // it is per CHUNK rather than per shape — see CompiledChunk.FloorExtent.
                        if (drawOutlines
                            || chunk.FloorExtent * placementScale * scaleUm < MinVisibleFillDevicePixels)
                        {
                            if (!chunk.Geometry.IsEmpty)
                            {
                                target.DrawPath(chunk.Geometry, strokePaint);
                                sink.DrawCalls++;
                            }
                            foreach (var ring in chunk.Rings)
                            {
                                target.DrawPath(ring, strokePaint);
                                sink.DrawCalls++;
                            }
                        }
                    }
                }
                if (brokenFillPaint is not null && brokenStrokePaint is not null)
                    foreach (var rect in compiled.BrokenPlaceholders)
                    {
                        target.DrawRect(rect, brokenFillPaint);
                        target.DrawRect(rect, brokenStrokePaint);
                        sink.DrawCalls += 2;
                    }
            }

            try
            {
                // ── Which placements are on screen, and is the raster tier worth it? ─────────────
                // Counted BEFORE anything is drawn because that count is the whole of the decision:
                // rasterizing pays for itself only when the same pixels are wanted more than once.
                var placements = new List<(SKMatrix M, SKRect? LocalVisible)>(rows * cols);
                int visiblePlacements = 0;
                for (int r = 0; r < rows; r++)
                for (int col = 0; col < cols; col++)
                {
                    var (originX, originY) = LayoutInstanceTransform.ArrayCellOrigin(inst, r, col);
                    var m = new SKMatrix
                    {
                        ScaleX = (float)a, SkewX = (float)b, TransX = ps.X(originX),
                        SkewY = (float)c, ScaleY = (float)d, TransY = ps.Y(originY),
                        Persp2 = 1f,
                    };

                    // L2e stage 1 — the viewport, mapped back into this placement's own cell-local
                    // path space, is what each chunk's bounds are tested against. Every placement
                    // transform here is a similarity (90-degree multiples, an optional mirror, Mag), so
                    // the inverse-mapped rect is EXACT, not a conservative envelope. A matrix that
                    // cannot be inverted (a degenerate Mag of 0) draws nothing on screen anyway, so
                    // falling back to "no culling" there would be work for an invisible result — but it
                    // must not SKIP the placement either, since Mag is user-editable and a zero is a
                    // transient state during a text edit; an un-invertible matrix simply keeps every
                    // chunk, and Skia's own clip discards the result.
                    SKRect? localVisible = m.TryInvert(out var inverse) ? inverse.MapRect(visiblePathRect) : null;
                    placements.Add((m, localVisible));
                    if (localVisible is not { } lv || compiled.Bounds.IsEmpty || lv.IntersectsWith(compiled.Bounds))
                        visiblePlacements++;
                }

                // DetailPixelThreshold below zero is this renderer's established "the whole
                // level-of-detail system is off" knob, and every export path already sets it — an
                // export must emit the cell's vector geometry into its PDF/SVG canvas, never a
                // bitmap of it. Honoured HERE rather than left to each caller to remember a second
                // flag, which is how the two would eventually disagree.
                double rasterMax = opts.DetailPixelThreshold < 0 ? -1 : opts.InstanceRasterMaxDevicePixels;
                var raster = TryBuildInstanceRaster(
                    compiled, visiblePlacements, (float)strokeScale, visualKey.ToHashCode(),
                    rasterMax, chunkGrow, DrawCellGeometry, counters);

                foreach (var (m, localVisible) in placements)
                {
                    canvas.Save();
                    canvas.Concat(in m);
                    if (raster is not null)
                    {
                        // One blit per placement in place of the cell's whole geometry. The image was
                        // rasterized at exactly this placement's device scale, so the only transform
                        // Skia applies here is the placement's own translation, 90-degree rotation and
                        // mirror — all of which map pixel centres onto pixel centres.
                        canvas.DrawImage(raster.Image, raster.Source, InstanceRasterSampling);
                        counters.DrawCalls++;
                    }
                    else DrawCellGeometry(canvas, localVisible, counters);
                    canvas.Restore();
                    counters.InstancesDrawn++;
                    if (chipsVisible) foreach (var corners in compiled.FaceDown) DrawFaceDownOutline(canvas, m.MapPoints(corners), visiblePathRect, opts.Theme, scaleUm, counters);
                    if (inst.FaceDown && (cellOwner.Chip ? chipsVisible : anyLayerVisible) && !compiled.Bounds.IsEmpty)
                        DrawFaceDownOutline(canvas, m.MapPoints(CornersOf(compiled.Bounds)), visiblePathRect, opts.Theme, scaleUm, counters);
                }
            }
            finally
            {
                foreach (var (_, fp, sp, ep) in layerVisuals) { fp.Dispose(); sp.Dispose(); ep.Dispose(); }
            }

            // brief-L5-followups-2.md §6 (R-L5g-13/14/15): a top-level resolved instance's pins are
            // drawn as a screen-space overlay, ABOVE its own geometry — never as layer geometry
            // (never touches `compiled`/`layerVisuals`, never contributes to any counter, never
            // reachable by any exporter, which walk `LayoutView.Shapes` and never see this at all).
            // Deliberately top-level only — a cell nested inside another instance's compiled aggregate
            // has no per-instance draw call left to hook this onto (the SAME scope narrowing
            // R-L3a-3's own "nested broken instance" placeholder already uses).
            //
            // The test is "does this cell HAVE pins", not "was it generated". Gating on PCellOrigin
            // was what made an IMPORTED cell's pins invisible: it has none, so the overlay was
            // skipped before it could ever look at the cell's own pin list.
            if (opts.ShowPCellPins && (subView.Pins.Count > 0 || subView.PCellOrigin is not null))
                DrawPCellPinOverlay(canvas, inst, subView, tech, ps, scaleUm, opts.Theme, rows, cols,
                                    // A pin's mark goes with the layer it is on, a chip's with the chip.
                                    layer => cellOwner.Chip ? chipsVisible : layerMap is null || !layerMap.TryGetValue(layer, out var on) || on.Visible);

            // MW2 R-mw2-13 marked a RESOLVED external cell with a dashed surround and an [alias] tag.
            // WITHDRAWN (owner, 2026-09-04): "a referenced cell in layout should render just like a
            // cell in the workspace" — the box and the workspace name are distracting on artwork the
            // user is reading as geometry, and every other surface says the same thing at less cost
            // (the Project Tree's network glyph, the Properties panel's provenance line, and the
            // instance's own ws:// reference). The marking that remains is on a reference that does
            // NOT resolve, where naming the workspace is the repair rather than decoration —
            // DrawBrokenInstancePlaceholder's own [alias] prefix. The schematic's tag is untouched;
            // this was asked for the LAYOUT, where the artwork is the point.

            // SL3 R-sl3-9 — the cell's published interface changed under this design. CHROME again,
            // and for the stronger reason: here the geometry is not merely someone else's, it is
            // CORRECT — the librarian's new artwork is the truth (R-sl3-1) and must render exactly as
            // drawn. What is marked is that the design may no longer mean what it did.
            if (opts.InterfaceChangedCellRefs is { Count: > 0 } changed
                && inst.CellRef is { Length: > 0 } cr && changed.Contains(cr))
                DrawInterfaceChangedChrome(canvas, overallBbox, ps, scaleUm, opts.Theme, counters);

            // TM2 R-tm2-12 — the cell is somewhere else now and this file still spells the old place.
            // A TAG, in the ordinary text role: R-tm2-14 is explicit that a reference which resolves
            // through a redirect is not a warning colour.
            if (opts.MovedCellRefs is { Count: > 0 } moved
                && inst.CellRef is { Length: > 0 } mr && moved.Contains(mr))
                DrawMovedChrome(canvas, overallBbox, ps, scaleUm, opts.Theme, counters);
        }
        }
        finally { brokenPaints?.Dispose(); }
    }

    /// <summary>
    /// The mark for an instance whose cell has MOVED since it was placed (TM2 R-tm2-12): a short tag
    /// below-left, in the neutral chrome-text role rather than the warning one (R-tm2-14). No surround —
    /// the surrounds beside it mean "someone else's" and "may not mean what it did", and a third
    /// dashed box would say neither of those clearly.
    /// </summary>
    private static void DrawMovedChrome(
        SKCanvas canvas, Bbox overallBbox, PathSpace ps, double scaleUm,
        LayoutRenderTheme theme, LayoutFrameCounters counters)
    {
        var rect = NormalizedRect(ps.X(overallBbox.MinX), ps.Y(overallBbox.MinY),
                                  ps.X(overallBbox.MaxX), ps.Y(overallBbox.MaxY));

        using var font = new SKFont(LayoutTextOutline.ResolveTypeface(LabelFontStyle.Regular),
                                    Math.Max(1f, DevicePixelsToPathSpace(scaleUm, 10.0)));
        // RulerText is the theme's neutral chrome-text role — not Warning, which is the
        // interface-changed tag beside this one, and not Selection, which is the [alias] tag's
        // "someone else's cell" meaning. Neither of those is what a redirect means (R-tm2-14).
        using var textPaint = new SKPaint { IsAntialias = true, Color = theme.RulerText };
        const string label = "moved";
        if (font.MeasureText(label) >= rect.Width * 2f) return;

        canvas.DrawText(label, rect.Left, rect.Bottom + DevicePixelsToPathSpace(scaleUm, 10.0),
                        SKTextAlign.Left, font, textPaint);
        counters.DrawCalls++;
    }

    /// <summary>The mark for an instance whose cell's interface changed since it was placed (SL3
    /// R-sl3-9). A dashed surround in the WARNING role and a short tag. It used to sit beside a
    /// selection-coloured surround marking an external cell; that one is gone (see the call site
    /// above), so this is now the only surround an instance whose geometry is CORRECT can carry.</summary>
    private static void DrawInterfaceChangedChrome(
        SKCanvas canvas, Bbox overallBbox, PathSpace ps, double scaleUm,
        LayoutRenderTheme theme, LayoutFrameCounters counters)
    {
        var rect = NormalizedRect(ps.X(overallBbox.MinX), ps.Y(overallBbox.MinY),
                                  ps.X(overallBbox.MaxX), ps.Y(overallBbox.MaxY));
        float inset = DevicePixelsToPathSpace(scaleUm, 2.0);
        rect.Inflate(inset, inset);

        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = DevicePixelsToPathSpace(scaleUm, GeometryStrokeDevicePixels),
            Color = theme.Warning,
            PathEffect = SKPathEffect.CreateDash([6f, 3f], 0),
        };
        canvas.DrawRectDashSafe(rect, stroke);
        counters.DrawCalls++;

        using var font = new SKFont(LayoutTextOutline.ResolveTypeface(LabelFontStyle.Regular),
                                    Math.Max(1f, DevicePixelsToPathSpace(scaleUm, 10.0)));
        using var textPaint = new SKPaint { IsAntialias = true, Color = theme.Warning };
        const string label = "interface changed";
        if (font.MeasureText(label) < rect.Width * 2f)
        {
            canvas.DrawText(label, rect.Right, rect.Bottom + DevicePixelsToPathSpace(scaleUm, 10.0),
                            SKTextAlign.Right, font, textPaint);
            counters.DrawCalls++;
        }
    }

    /// <summary>Half-side of a pin marker, in DEVICE pixels — constant on screen at any zoom.</summary>
    private const double PinMarkerHalfDevicePixels = 3.0;

    /// <summary>Draws <paramref name="subView"/>'s pins (via <see cref="CellPins"/>) at every one of
    /// <paramref name="inst"/>'s array placements — a constant-pixel-size filled SQUARE at the pin
    /// position, and nothing else.
    ///
    /// <para><b>A square, not a circle (owner request, 2026-08-09):</b> it matches the schematic
    /// editor's own port marker (<c>SchematicRenderer</c>'s <c>PortBoxHalf</c> box), so a connection
    /// point reads the same way in both editors. It also keeps a pin visually distinct from an EM
    /// PORT, which draws an arrow-and-width-bar in world space rather than a screen-space glyph.</para>
    ///
    /// <para><b>No outward-direction tick, deliberately (owner report, 2026-08-09).</b> R-L5g-13
    /// originally added a short line from the dot along the pin's own
    /// <see cref="PCellPin.OutwardDirectionDeg"/> on the reasoning that "a bare dot cannot say which
    /// way a pin faces". In practice that line reads as an EM PORT direction indicator — a genuinely
    /// different concept that now has its own rendering — so the two were being confused on screen.
    /// A cell pin is a connection point; which way it faces is carried by
    /// <see cref="LayoutPin.OutwardDeg"/> in the model and consumed by connectivity, not by this
    /// overlay. <b>Do not re-add a line here.</b></para></summary>
    private static void DrawPCellPinOverlay(SKCanvas canvas, LayoutInstance inst, LayoutView subView, Technology? tech,
        PathSpace ps, double scaleUm, LayoutRenderTheme theme, int rows, int cols, Func<LayerKey, bool> shown)
    {
        var pins = CellPins.Resolve(subView, tech);
        if (!pins.Any(p => shown(p.Layer))) return;

        float half = DevicePixelsToPathSpace(scaleUm, PinMarkerHalfDevicePixels);
        using var dotPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = theme.PCellPin };

        for (int r = 0; r < rows; r++)
        for (int col = 0; col < cols; col++)
        foreach (var pin in pins)
        {
            if (!shown(pin.Layer)) continue;
            var (wx, wy) = LayoutInstanceTransform.TransformPoint(pin.X, pin.Y, inst, r, col);
            float cx = ps.X(wx), cy = ps.Y(wy);
            canvas.DrawRect(cx - half, cy - half, half * 2, half * 2, dotPaint);
        }
    }

    /// <summary>
    /// <b>The smallest a broken placeholder is ever drawn, in device pixels.</b> Its stored extent is
    /// a fixed 50 µm (<c>CellHierarchy.PlaceholderHalfExtentDbu</c>), which on a 100 mm board is
    /// 0.05% of the width — under one pixel, so on PCB work the marker for missing artwork was
    /// invisible exactly where it was most needed (owner, 2026-09-05). A floor in SCREEN space is what
    /// makes an error marker behave like an error marker: findable at any zoom, on any board size.
    ///
    /// <para>Remembering the cell's real extent would NOT have fixed this. A missing 0402 footprint
    /// remembered exactly is smaller still — size memory makes the drawing honest, and this makes it
    /// findable, which are different problems.</para>
    /// </summary>
    private const double MinBrokenPlaceholderDevicePixels = 28.0;

    /// <summary>
    /// The paints one draw pass shares across every broken instance in it.
    ///
    /// <para><b>Why they are not built per placeholder.</b> They used to be: three
    /// <see cref="SKPaint"/>s, an <see cref="SKFont"/> and a dash <see cref="SKPathEffect"/>
    /// constructed and disposed inside the per-instance call. That is invisible with three broken
    /// references and is the dominant cost with thousands (owner, 2026-09-05: "what if there are
    /// thousands of unreferenced cells — we still need to render fast so the user can repair them").
    /// A workspace losing one library loses every instance of it at once, so thousands is the case
    /// that actually happens, not a hypothetical.</para>
    /// </summary>
    private sealed class BrokenPlaceholderPaints(LayoutRenderTheme theme, double scaleUm) : IDisposable
    {
        /// <summary>The dashed outline R-L3a-1 specifies, for a placeholder drawn at its real size.</summary>
        public readonly SKPaint Stroke = new()
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = DevicePixelsToPathSpace(scaleUm, GeometryStrokeDevicePixels),
            Color = theme.Warning, PathEffect = SKPathEffect.CreateDash([6f, 4f], 0),
        };

        /// <summary>
        /// The same outline WITHOUT the dash, for a placeholder that had to be inflated to the screen
        /// floor. Both halves of that are the point: a dash is not legible on a 28-pixel box, so it
        /// buys nothing there — and a dashed stroke is the single most expensive mark this method
        /// makes, because Skia builds dash geometry per rect rather than stroking one.
        /// </summary>
        public readonly SKPaint StrokePlain = new()
        {
            IsAntialias = false, Style = SKPaintStyle.Stroke,
            StrokeWidth = DevicePixelsToPathSpace(scaleUm, GeometryStrokeDevicePixels),
            Color = theme.Warning,
        };
        public readonly SKPaint Fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill, Color = theme.Warning.WithAlpha(40) };

        /// <summary>The floored marker's fill. Antialiasing an axis-aligned rectangle that has just
        /// been snapped to a pixel floor smooths nothing and is not free at these counts.</summary>
        public readonly SKPaint FillPlain = new() { IsAntialias = false, Style = SKPaintStyle.Fill, Color = theme.Warning.WithAlpha(40) };
        // LayoutTextOutline.ResolveTypeface (not SkiaFonts.PlexRegular directly) — the same seam
        // LayoutRenderer.DrawLabelText uses, so this text ALSO honors LayoutTextOutline.
        // TestOverrideTypeface (SkiaFonts.PlexRegular cannot load without a live Avalonia app host,
        // confirmed empirically in the L1-era label work — see src/Ui/CLAUDE.md).
        public readonly SKFont Font = new(LayoutTextOutline.ResolveTypeface(LabelFontStyle.Regular),
                                          Math.Max(1f, DevicePixelsToPathSpace(scaleUm, 11.0)));
        public readonly SKPaint Text = new() { IsAntialias = true, Color = theme.Warning };

        /// <summary>Measured label widths, by label. There are five distinct labels plus one per
        /// referenced-workspace alias, so this is a handful of entries — and it takes the one
        /// remaining per-ARRAY-CELL cost (a text measurement of a string that cannot vary within a
        /// placeholder, let alone within an array of one) out of the inner loop for good.</summary>
        private readonly Dictionary<string, float> _widths = new(StringComparer.Ordinal);

        public float MeasureLabel(string label)
        {
            if (_widths.TryGetValue(label, out float w)) return w;
            w = Font.MeasureText(label);
            _widths[label] = w;
            return w;
        }

        public void Dispose()
        {
            Stroke.Dispose(); StrokePlain.Dispose();
            Fill.Dispose(); FillPlain.Dispose();
            Font.Dispose(); Text.Dispose();
        }
    }

    /// <summary>R-L3a-1 — a missing/broken TOP-LEVEL instance renders a labelled dashed placeholder,
    /// array-expanded (each array cell is independently a placeholder — there is no real geometry to
    /// have compressed via the array in the first place), and remains fully selectable (the caller's
    /// spatial index already indexes it via <c>CellHierarchy.PlaceholderBbox</c>).
    ///
    /// <para>Drawn at its stored extent OR <see cref="MinBrokenPlaceholderDevicePixels"/>, whichever
    /// is larger on screen — see that constant for why. <b>The label is dropped whenever the floor had
    /// to be applied</b>, which is both the cheap thing and the right thing: a placeholder that had to
    /// be inflated to be seen at all is far too small to carry legible text, and text is by a wide
    /// margin the most expensive mark here. Zoomed out over a board full of broken references you get
    /// boxes; zoom toward one and it names itself.</para></summary>
    private static void DrawBrokenInstancePlaceholder(SKCanvas canvas, LayoutInstance inst, InstanceResolutionState state,
        PathSpace ps, double scaleUm, BrokenPlaceholderPaints paints, LayoutFrameCounters counters)
    {
        string label = state switch
        {
            InstanceResolutionState.NotFound       => "Not Found",
            InstanceResolutionState.PrimaryMissing => "No Layout",
            InstanceResolutionState.Cyclic         => "Cyclic Ref",
            InstanceResolutionState.DepthExceeded  => "Too Deep",
            _                                       => "Broken",
        };

        // MW2 R-mw2-11: the same placeholder in the same colours, but naming the workspace it was
        // supposed to come from — "Not Found" alone sends the user hunting through THIS workspace for
        // a cell that never lived in it.
        if (ExternalCellRef.TryParse(inst.CellRef, out string alias, out _))
            label = $"[{alias}] {label}";

        long half = CellHierarchy.PlaceholderHalfExtentDbu;
        float minHalf = 0.5f * DevicePixelsToPathSpace(scaleUm, MinBrokenPlaceholderDevicePixels);

        int rows = Math.Max(1, inst.Rows), cols = Math.Max(1, inst.Cols);
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
        {
            var (ox, oy) = LayoutInstanceTransform.ArrayCellOrigin(inst, r, c);
            var rect = NormalizedRect(ps.X(ox - half), ps.Y(oy - half), ps.X(ox + half), ps.Y(oy + half));

            bool floored = rect.Width < minHalf * 2f || rect.Height < minHalf * 2f;
            if (floored)
            {
                float cx = rect.MidX, cy = rect.MidY;
                float w = Math.Max(rect.Width, minHalf * 2f), h = Math.Max(rect.Height, minHalf * 2f);
                rect = new SKRect(cx - w / 2f, cy - h / 2f, cx + w / 2f, cy + h / 2f);
            }

            canvas.DrawRect(rect, floored ? paints.FillPlain : paints.Fill);
            canvas.DrawRect(rect, floored ? paints.StrokePlain : paints.Stroke);
            counters.DrawCalls += 2;

            if (!floored)
            {
                float textWidth = paints.MeasureLabel(label);
                if (textWidth < rect.Width * 4) // only draw the label when it's not wildly larger than the box
                    canvas.DrawText(label, rect.MidX - textWidth / 2f, rect.MidY, SKTextAlign.Left, paints.Font, paints.Text);
            }
            counters.InstancesDrawn++;
        }
    }

    /// <summary>R-L3a §4 — a placement (here, the whole instance including its array, since an
    /// out-of-view-individually array cell is by definition also below threshold) whose overall screen
    /// extent falls under the LOD threshold draws as ONE minimal mark instead of compiling/descending
    /// into the sub-cell at all. Deliberately a neutral, fixed marker color rather than any of the
    /// sub-cell's own layer colors — consulting those would require exactly the descent this exists to
    /// avoid.</summary>
    private static readonly SKColor InstanceLodMarkColor = new(148, 148, 148, 200);

    private static void DrawMinimalInstanceMark(SKCanvas canvas, Bbox overallBbox, PathSpace ps, double scaleUm)
    {
        var rect = NormalizedRect(ps.X(overallBbox.MinX), ps.Y(overallBbox.MinY), ps.X(overallBbox.MaxX), ps.Y(overallBbox.MaxY));
        float halfMin = (float)(0.5 * MinimalRectDevicePixelsForInstances / Math.Max(scaleUm, 1e-12));
        float cx = (rect.Left + rect.Right) / 2f, cy = (rect.Top + rect.Bottom) / 2f;
        float w = Math.Max(rect.Width, halfMin * 2f), h = Math.Max(rect.Height, halfMin * 2f);
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = InstanceLodMarkColor };
        canvas.DrawRect(new SKRect(cx - w / 2f, cy - h / 2f, cx + w / 2f, cy + h / 2f), paint);
    }

    private const double MinimalRectDevicePixelsForInstances = 1.0;

    // ── Selection outline + Instance-place ghost (§5/§6) ────────────────────────────────────────

    /// <summary>Accent outline around each selected instance's overall (array-expanded) bbox —
    /// mirrors <see cref="DrawSelectionOutlines"/> for shapes, but a simple bbox rect rather than the
    /// shape's own outline path, since R-L3a-5 selects the instance as a unit, not its contents.
    ///
    /// <para>While a PCell parameter grip is being dragged the instance is drawing REGENERATED
    /// artwork (<see cref="LayoutOverlay.PCellHandlePreview"/>), so the outline is measured from that
    /// same preview rather than from the cell still on disk — otherwise the highlight keeps the
    /// pre-drag shape's size while the artwork inside it grows or shrinks, which reads as the
    /// selection having come loose from what is selected.</para></summary>
    private static void DrawInstanceSelectionOutlines(SKCanvas canvas, LayoutView view, IReadOnlyList<int> selected,
        IReadOnlyDictionary<int, LayoutInstance> dragOverrides, LayoutRenderOptions opts, LayoutRenderTheme theme,
        PathSpace ps, double scaleUm)
    {
        string baseDir = opts.BaseDir ?? "";
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = DevicePixelsToPathSpace(scaleUm, SelectionStrokeDevicePixels),
            Color = theme.Selection,
        };
        var handlePreview = opts.Overlay?.PCellHandlePreview;
        foreach (var idx in selected)
        {
            if (idx < 0 || idx >= view.Instances.Count) continue;
            var inst = dragOverrides.TryGetValue(idx, out var ov) ? ov : view.Instances[idx];
            var bbox = handlePreview is { } preview && preview.InstanceIndex == idx
                ? CellHierarchy.InstanceBboxOfView(preview.GhostView, inst, baseDir)
                : CellHierarchy.InstanceBbox(inst, baseDir);
            if (bbox.IsEmpty) continue;
            var rect = NormalizedRect(ps.X(bbox.MinX), ps.Y(bbox.MinY), ps.X(bbox.MaxX), ps.Y(bbox.MaxY));
            canvas.DrawRect(rect, paint);
            if (inst.Locked) DrawLockMark(canvas, rect.Right, rect.Top, theme, scaleUm);
        }
    }

    /// <summary>brief-sdl-4 R-sdl4-2: the padlock on a locked item's selection outline (<see cref="LockMark"/>).</summary>
    private static void DrawLockMark(SKCanvas canvas, float cornerX, float cornerY, LayoutRenderTheme theme, double scaleUm) =>
        LockMark.Draw(canvas, cornerX, cornerY, theme.Selection, (float)DevicePixelsToPathSpace(scaleUm, 1));

    /// <summary>The Instance-place tool's live ghost (§6), widened by brief-L3a-followups.md
    /// §4/R-fix-5 for the project-tree drag-and-drop entry point: when <paramref name="pending"/>'s
    /// <c>CellRef</c> RESOLVES, this draws the sub-cell's REAL compiled geometry (reusing
    /// <see cref="CompileCell"/> — the exact same per-layer aggregate paths a committed instance
    /// referencing the same cell already compiles, so this is not new per-frame cost for the common
    /// case of dragging a cell that is also placed elsewhere) under the placement matrix, at reduced
    /// opacity with a dashed accent outline so it still reads as provisional. When it does NOT resolve,
    /// this falls back to the SAME labelled dashed placeholder a committed unresolved instance gets
    /// (<see cref="DrawBrokenInstancePlaceholder"/>) — "matching R-L3a-1," per the brief — so the ghost
    /// never shows a placement it can't actually make. The Instance TOOL's own ghost (armed via the
    /// cell-picker dialog) always hits this same method — the box-only behavior it originally had is
    /// gone, not preserved as a separate code path, since a resolved cell's real geometry is strictly
    /// more informative for both entry points.</summary>
    /// <summary>
    /// A pasted instance whose resolved geometry is too large to redraw every pointer move: a dashed
    /// accent box at its array-expanded extent, in the SAME visual language as the real ghost, so the
    /// user is still aiming at something with the right size and position.
    ///
    /// <para>The owner's own rule ("if the geometry is too complicated for live rendering, then just
    /// render a box, but keep the port rendering live") — the shape half of the paste ghost is
    /// untouched by this, so ports stay live regardless of how heavy the instance beside them is.</para>
    /// </summary>
    private static void DrawGhostInstanceBox(SKCanvas canvas, Bbox bb, LayoutRenderTheme theme,
        PathSpace ps, double scaleUm, LayoutFrameCounters counters)
    {
        if (bb.IsEmpty) return;

        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = DevicePixelsToPathSpace(scaleUm, GeometryStrokeDevicePixels),
            Color = theme.Selection, PathEffect = SKPathEffect.CreateDash([6f, 4f], 0),
        };
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = theme.Selection.WithAlpha(40),
        };

        float x0 = ps.X(bb.MinX), x1 = ps.X(bb.MaxX);
        float y0 = ps.Y(bb.MaxY), y1 = ps.Y(bb.MinY);   // path space is Y-down
        var rect = SKRect.Create(x0, y0, x1 - x0, y1 - y0);
        canvas.DrawRect(rect, fill);
        canvas.DrawRectDashSafe(rect, stroke);
        counters.DrawCalls += 2;
    }

    private static void DrawPendingInstancePlacement(SKCanvas canvas, (LayoutInstance Instance, Bbox Bbox) pending,
        Technology? tech, string baseDir, LayoutRenderTheme theme, PathSpace ps, double scaleUm, LayoutFrameCounters counters)
    {
        if (pending.Bbox.IsEmpty) return;

        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var step = CellHierarchy.ResolveForWalk(pending.Instance, baseDir, visiting, 0, tech);

        if (step.State != InstanceResolutionState.Resolved)
        {
            using var ghostPaints = new BrokenPlaceholderPaints(theme, scaleUm);
            DrawBrokenInstancePlaceholder(canvas, pending.Instance, step.State, ps, scaleUm, ghostPaints, counters);
            return;
        }

        visiting.Add(step.ResolvedCellDir!);
        var compiled = CompileCell(step.SubView!, ChipCells.ReadIn(pending.Instance, step.SourceView!, step.ResolvedCellDir!, tech), CellHierarchy.LayoutBaseDirOf(step.ResolvedCellDir!), visiting, 1, counters);
        visiting.Remove(step.ResolvedCellDir!);

        var (a, b, c, d) = LayoutInstanceTransform.PathSpaceLinearCoefficients(pending.Instance);
        int rows = Math.Max(1, pending.Instance.Rows), cols = Math.Max(1, pending.Instance.Cols);
        double strokeScale = scaleUm * Math.Max(Math.Abs(pending.Instance.Mag), 1e-9);

        using var ghostStroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = DevicePixelsToPathSpace(strokeScale, GeometryStrokeDevicePixels),
            Color = theme.Selection, PathEffect = SKPathEffect.CreateDash([6f, 4f], 0),
        };
        using var ghostFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = theme.Selection.WithAlpha(60) };

        for (int r = 0; r < rows; r++)
        for (int col = 0; col < cols; col++)
        {
            var (originX, originY) = LayoutInstanceTransform.ArrayCellOrigin(pending.Instance, r, col);
            var m = new SKMatrix
            {
                ScaleX = (float)a, SkewX = (float)b, TransX = ps.X(originX),
                SkewY = (float)c, ScaleY = (float)d, TransY = ps.Y(originY),
                Persp2 = 1f,
            };
            canvas.Save();
            canvas.Concat(in m);
            foreach (var layer in compiled.Layers)
            foreach (var chunk in layer.Chunks)
            {
                canvas.DrawPath(chunk.Geometry, ghostFill);
                canvas.DrawPath(chunk.Geometry, ghostStroke);
            }
            canvas.Restore();
        }

        // The overall (array-expanded) extent outline too, so the full footprint reads clearly even
        // for a sparse sub-cell — mirrors the original box ghost's own outline, now drawn over the
        // real geometry rather than instead of it.
        var rect = NormalizedRect(ps.X(pending.Bbox.MinX), ps.Y(pending.Bbox.MinY), ps.X(pending.Bbox.MaxX), ps.Y(pending.Bbox.MaxY));
        canvas.DrawRectDashSafe(rect, ghostStroke);
    }

    /// <summary>L5, R-L5-7: the palette→layout PCell drag's live ghost — draws the generator's real
    /// output (already resolved into a throwaway <see cref="LayoutView"/> by the VM, R0/no-array,
    /// translated to the current drag point) at reduced opacity with a dashed accent outline, the same
    /// visual language as <see cref="DrawPendingInstancePlacement"/>. There is no "unresolved" branch
    /// here — the VM never arms this ghost for a component that failed to resolve a generator (R-L5-8's
    /// droppability gate already refused the drag before this method is ever called).</summary>
    private static void DrawPendingPCellPlacement(SKCanvas canvas, (LayoutView GhostView, long X, long Y) pending,
        Technology? tech, LayoutRenderTheme theme, PathSpace ps, double scaleUm, LayoutFrameCounters counters)
    {
        var compiled = CompileCell(pending.GhostView, tech, "", [], 1, counters);

        using var ghostStroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = DevicePixelsToPathSpace(scaleUm, GeometryStrokeDevicePixels),
            Color = theme.Selection, PathEffect = SKPathEffect.CreateDash([6f, 4f], 0),
        };
        using var ghostFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = theme.Selection.WithAlpha(60) };

        canvas.Save();
        canvas.Translate(ps.X(pending.X), ps.Y(pending.Y));
        foreach (var layer in compiled.Layers)
        foreach (var chunk in layer.Chunks)
        {
            canvas.DrawPath(chunk.Geometry, ghostFill);
            canvas.DrawPath(chunk.Geometry, ghostStroke);
        }
        canvas.Restore();
    }
}

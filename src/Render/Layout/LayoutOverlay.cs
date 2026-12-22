// Rendering overlay passed from LayoutEditorViewModel to LayoutCanvas/LayoutRenderer each frame.
// No Skia / Avalonia types — keeps the renderer re-skinnable (mirrors SymbolEditorOverlay's role).


namespace CircuitRF.Render;

/// <summary>A world-space (DBU) rectangle for the marquee-select gesture. Not normalized — direction
/// (left-to-right vs right-to-left) is meaningful (enclose vs. crossing, §6.2).</summary>
public readonly record struct LayoutMarquee(long X1, long Y1, long X2, long Y2)
{
    public bool IsLeftToRight => X2 >= X1;
}

/// <summary>
/// Transient interaction state for the layout canvas. L1b carried only the in-progress draw ghost;
/// L1c adds selection, the live marquee rectangle, and a live move-drag preview (a per-index override
/// shape rendered translated in place of the original, so a drag never mutates the model until it
/// commits as one <c>MoveShapesCommand</c> — docs/design/layout-view.md §6.2/R-L1c-3).
/// </summary>
public sealed record class LayoutOverlay
{
    public static readonly LayoutOverlay Empty = new();

    /// <summary>The shape currently being drawn (in-progress), or null when no draw is active.
    /// Rendered by <c>LayoutRenderer</c> above every committed layer, in its own layer's color,
    /// with a dashed outline so it reads as provisional.</summary>
    public LayoutShape? InProgressPrimitive { get; init; }

    /// <summary>Currently selected shape indices — rendered with an accent outline above every
    /// layer. Empty when nothing is selected.</summary>
    public IReadOnlyList<int> SelectedIndices { get; init; } = [];

    /// <summary>L1h (R-L1h-5): true when the selection's bbox scale handles should render INSTEAD of
    /// L1d's single-shape vertex/edge/bulge handles — always true for a 2+ selection, or for a single
    /// selection with Scale mode toggled on.</summary>
    public bool ShowScaleHandles { get; init; }

    /// <summary>The live marquee rectangle while dragging on empty canvas with the Select tool, or
    /// null when no marquee is in progress.</summary>
    public LayoutMarquee? Marquee { get; init; }

    /// <summary>Live move-drag preview: shape index -&gt; a translated clone to render in that
    /// shape's place. The underlying model is untouched until the drag commits. Empty when no move
    /// is in progress.</summary>
    public IReadOnlyDictionary<int, LayoutShape> DragOverrides { get; init; } =
        new Dictionary<int, LayoutShape>();

    /// <summary>The ports in <see cref="DragOverrides"/> move with their metal, so each is resolved against the metal
    /// moved as far as it was: against the metal where it stands, a dragged edge port read as a gap port off it.</summary>
    public bool DragCarriesPortMetal { get; init; }

    /// <summary>Live paste-ghost preview (L1f, docs/sonnet-briefs/brief-L1f-clipboard.md §3):
    /// the fragment's shapes, already translated to the current (snapped) cursor position, or null
    /// when no paste placement is in progress. Unlike <see cref="DragOverrides"/> these shapes have
    /// no index into <c>LayoutView.Shapes</c> yet — nothing is in the model until the placement
    /// commits.</summary>
    public IReadOnlyList<LayoutShape>? PastePreview { get; init; }

    /// <summary>
    /// One live ghost per INSTANCE in the fragment being pasted, already translated to the current
    /// (snapped) cursor position.
    ///
    /// <para><b>Owner report, 2026-08-09: "the ports are rendered live when moving the mouse, but my
    /// MLIN object is not."</b> L1f shipped the paste ghost as shapes-only and said so — an instance
    /// travelled with the paste and committed correctly, it just was not in the picture the user was
    /// aiming with. Which meant aiming a schematic-generated selection, whose metal is ALL instances,
    /// was aiming at two port glyphs and empty space.</para>
    ///
    /// <para><see cref="GhostInstance.BoxOnly"/> is the owner's own escape hatch — "if the geometry
    /// is too complicated for live rendering, then just render a box" — decided ONCE when the
    /// placement is armed, never per pointer move, so the ghost cannot flicker between the two
    /// treatments as the cursor moves.</para>
    /// </summary>
    public IReadOnlyList<GhostInstance>? PastePreviewInstances { get; init; }

    /// <summary>A pasted instance's live ghost: what to place, its array-expanded extent, and whether
    /// it is cheap enough to draw as real geometry.</summary>
    public readonly record struct GhostInstance(LayoutInstance Instance, Bbox Bbox, bool BoxOnly);

    // ── L3a additions (docs/sonnet-briefs/brief-L3a-instances-and-arrays.md) ────────────────────────

    /// <summary>Currently selected INSTANCE indices — rendered with an accent outline, same visual
    /// treatment as <see cref="SelectedIndices"/> but a separate list (L3a keeps shape and instance
    /// selection mutually exclusive — see <c>LayoutEditorViewModel.Instances.cs</c>'s header).</summary>
    public IReadOnlyList<int> SelectedInstanceIndices { get; init; } = [];

    /// <summary>
    /// <b>The THIRD selectable kind on a placement</b> — brief-footprint-4b R-fp4b-6c. Instance
    /// INDICES, not shape ones: what is selected is one placement's reference designator, a
    /// draggable sub-object attached to an instance in exactly the way a PCell parameter handle
    /// already is (<c>PCellHandles</c> below), so the "hit the instance or hit the thing on it"
    /// disambiguation the editor already knows how to make is the one that applies.
    /// </summary>
    public IReadOnlyList<int> SelectedDesignatorIndices { get; init; } = [];

    /// <summary>Live instance move-drag preview — instance index -&gt; a translated clone, mirroring
    /// <see cref="DragOverrides"/> exactly for instances.</summary>
    public IReadOnlyDictionary<int, LayoutInstance> InstanceDragOverrides { get; init; } =
        new Dictionary<int, LayoutInstance>();

    /// <summary>The Instance-place tool's live ghost (docs/sonnet-briefs/brief-L3a-instances-and-
    /// arrays.md §6 — "a live ghost following the cursor, snapped, click to place, Escape to cancel,"
    /// reusing L1f's paste-placement gesture vocabulary). A deliberately simplified placeholder-box
    /// ghost (not the resolved sub-cell's real geometry) — see the renderer's own doc comment for why.</summary>
    public (LayoutInstance Instance, Bbox Bbox)? PendingInstancePlacement { get; init; }

    /// <summary>L5, R-L5-7: the palette→layout PCell drag's live ghost — the generator's REAL output
    /// (a throwaway <see cref="LayoutView"/> wrapping <see cref="PCellResult.Shapes"/>, kept as the
    /// SAME reference across pointer-move ticks within one drag so <c>LayoutRenderer</c>'s
    /// reference-keyed compiled-cell cache actually hits) at the current (already-snapped) drag point.
    /// Distinct from <see cref="PendingInstancePlacement"/> — there is no on-disk cell to resolve yet
    /// (R-L5-7: generated once, cached, never written to disk until the drop actually commits).</summary>
    public (LayoutView GhostView, long X, long Y)? PendingPCellPlacement { get; init; }

    // ── Ruler annotations (docs/design/layout-view.md §9B) ──────────────────────────────────────
    // The THIRD selection channel, mirroring SelectedInstanceIndices exactly. Rulers themselves are
    // document content and are drawn from LayoutView.Rulers whether or not an overlay exists (an
    // export has none); only these four fields — which ruler is selected, what a live drag is moving
    // it to, the not-yet-committed placement preview, and whether endpoint handles show — are
    // interaction state and therefore live here.

    /// <summary>Currently selected RULER indices — the selected ruler additionally takes the
    /// <c>Layout.Selection</c> accent, exactly as a selected shape does (§9B.8).</summary>
    public IReadOnlyList<int> SelectedRulerIndices { get; init; } = [];

    /// <summary>Live ruler drag preview — ruler index -&gt; the moved/re-measured clone to draw in its
    /// place. Mirrors <see cref="DragOverrides"/> exactly; the model is untouched until the drag
    /// commits. Covers BOTH a whole-ruler move and a single-endpoint drag, which is what makes the
    /// readout re-measure live during the latter.</summary>
    public IReadOnlyDictionary<int, RulerAnnotation>? RulerDragOverrides { get; init; }

    /// <summary>The Ruler tool's live two-click preview — the WHOLE ruler including its readout, so
    /// the number is visible BEFORE the second click commits (R-rul-8). Null when no placement is in
    /// progress.</summary>
    public RulerAnnotation? RulerPreview { get; init; }

    /// <summary>
    /// Rulers riding a PASTE or a DUPLICATE drag — already translated to the current cursor, and not
    /// in the model yet. The ruler half of <see cref="PastePreview"/>/<see cref="PastePreviewInstances"/>,
    /// and separate from <see cref="RulerPreview"/> for the same reason those are separate from
    /// <see cref="InProgressPrimitive"/>: one is a tool composing a new object, the other is a copy of
    /// existing ones being aimed.
    ///
    /// <para><b>Why a duplicate needs its own channel rather than a drag override</b> (R-dup-1): an
    /// override means "draw this object somewhere else", which is the one thing a duplicate must not
    /// do — the original has to stay visibly put while the copy follows the cursor.</para>
    /// </summary>
    public IReadOnlyList<RulerAnnotation>? RulerPastePreview { get; init; }

    /// <summary>§9B.6: endpoint handles render only for a single-ruler selection, mirroring §6.3's
    /// vertex-handle rule.</summary>
    public bool ShowRulerEndpointHandles { get; init; }

    /// <summary>Geometry snap's top-priority candidate at the current cursor position (docs/sonnet-
    /// briefs/brief-snap-distance-and-geometry-snap.md §2.5) — null whenever no candidate is within
    /// tolerance, geometry snap is off, or the Alt modifier is suppressing it. Rendered as a fixed
    /// screen-space glyph colored by <see cref="SnapCandidate.Layer"/> (R-snp-4); only ever the single
    /// highest-priority candidate is shown, never the whole coincident stack (R-snp-9's cycling is a
    /// click-time concern, not a rendering one).</summary>
    public SnapCandidate? SnapMarker { get; init; }

    /// <summary>Snap tracking (LayoutSnapTracker): the held references, drawn as small pluses, and the tracking line(s) the
    /// snap in force is on, from the reference to the snap. Null when no reference is held.</summary>
    public LayoutSnapTrackingOverlay? SnapTracking { get; init; }

    // ── Parameter handles (docs/design/pcell-parameter-handles.md) ──────────────────────────────

    /// <summary>
    /// The draggable parameter grips of the single selected PCell instance, already transformed into
    /// world DBU. Empty whenever the selection is not exactly one PCell-backed instance, or its
    /// generator declares none.
    ///
    /// <para><b>These are not L1d handles and must not look like them.</b> An L1d handle edits
    /// geometry; one of these edits a PARAMETER, and the artwork is regenerated around it. A user who
    /// confuses the two is surprised in a way that is hard to undo, so the renderer draws them in
    /// their own role with an axis hint showing which way each one travels.</para>
    /// </summary>
    public IReadOnlyList<PCellHandleMarker> PCellHandles { get; init; } = [];

    /// <summary>
    /// Live parameter-handle drag preview: the regenerated artwork to draw IN PLACE OF the named
    /// instance's own resolved cell, for the duration of the drag. Null when no drag is in progress
    /// or when the drag is running in deferred mode (R-pch-10) and the pre-drag artwork stands.
    ///
    /// <para>The model — and the generated cell on disk — is untouched until the drag commits, which
    /// is the same rule <see cref="DragOverrides"/> already follows for a shape move.</para>
    /// </summary>
    public (int InstanceIndex, LayoutView GhostView)? PCellHandlePreview { get; init; }

    /// <summary>
    /// L5b (docs/design/layout-view.md §9A.1): the DRC violation regions to draw over the artwork.
    /// A SYSTEM LAYER in the design doc's sense — superimposed on the geometry, never part of it: no
    /// <c>LayerKey</c>, never in <c>LayoutView.Shapes</c>, never reachable by an exporter, and never
    /// counted in <c>LayoutFrameCounters</c>. Empty when no check has run, when markers are toggled
    /// off, or when an edit has invalidated the last result.
    /// </summary>
    public IReadOnlyList<DrcMarker> DrcMarkers { get; init; } = [];

    /// <summary>
    /// brief-lvs-12-gui.md R-lvs12-2a: the LVS finding regions to draw over the artwork. <b>The same
    /// superimposed mechanism</b> <see cref="DrcMarkers"/> and the mesh viewer use — a system layer
    /// in the design doc's sense, never a <c>LayerKey</c>, never in <c>LayoutView.Shapes</c>, never
    /// reachable by an exporter, never counted in <c>LayoutFrameCounters</c>.
    ///
    /// <para>A separate list rather than more <see cref="DrcMarkers"/>: the two panels toggle
    /// independently and a marker has to know which list it came from to be cleared with it. What is
    /// built once and used three times is the DRAWING (see <c>LayoutRenderer.Drc.cs</c>), which is
    /// the part with the hairline-crosshair rule in it.</para>
    /// </summary>
    public IReadOnlyList<LvsFindingMarker> LvsMarkers { get; init; } = [];

    /// <summary>
    /// brief-review-6 R-rev6-5: the Layout Review's findings over the artwork, drawn while the Review panel is
    /// open. The same system layer and the same drawing as <see cref="DrcMarkers"/> — never a <c>LayerKey</c>,
    /// never in <c>LayoutView.Shapes</c>, never reachable by an exporter — in a colour of its own, and markers
    /// that would land on one another at the current zoom drawn as one counted badge (<c>MarkerSeats</c>, the
    /// Impedance report's clustering). A separate list for <see cref="LvsMarkers"/>' reason: each panel clears its own.
    /// </summary>
    public IReadOnlyList<ReviewFindingMarker> ReviewMarkers { get; init; } = [];

    /// <summary>
    /// brief-ipx-1 R-ipx1-2: the nets selected in the Nets panel, outlined over the artwork. The state of a list box and not
    /// part of the document: it changes on every arrow key, no command writes it, and every export passes
    /// <c>Overlay = null</c>, so no picture of the layout ever carries it.
    /// </summary>
    public IReadOnlyList<LayoutNetHighlight> NetHighlights { get; init; } = [];

    /// <summary>R-ipx1-2b: draw everything but <see cref="NetHighlights"/> at reduced opacity. Means nothing with none.</summary>
    public bool DimOtherCopper { get; init; }

    /// <summary>
    /// brief-impedance-3 R-imp3-3a: the Impedance panel's results over the artwork — each reviewed
    /// trace's centre line coloured by its Z0, and a marker at each finding. The same system layer as
    /// <see cref="DrcMarkers"/>: never a <c>LayerKey</c>, never in <c>LayoutView.Shapes</c>, never
    /// reachable by an exporter (every export path passes <c>Overlay = null</c>). Null when there are no
    /// results or the panel's Show on canvas is off.
    /// </summary>
    public ImpedanceOverlay? Impedance { get; init; }

    /// <summary>
    /// brief-impedance-4 R-imp4-1d: the Impedance review's scope on the artwork — its regions dashed
    /// over a light tint, its picks marked, and a region being drawn. Drawn while the Impedance panel is
    /// open, whether or not there are results; the same system layer as <see cref="Impedance"/>.
    /// </summary>
    public ImpedanceScopeOverlay? ImpedanceScope { get; init; }

    /// <summary>
    /// brief-artsch-8 R-as8-3/R-as8-5: what Create Schematic from Artwork is pointing at on the artwork — the part
    /// selected in its parts table, or the anchor a cross-probe followed. Flat DBU rings, world coordinates; a
    /// line's centre line arrives as a ring that runs out and back, so it strokes as the line itself. The same
    /// system layer as <see cref="LvsMarkers"/> and drawn by the same routine (its hairline crosshair included):
    /// never a <c>LayerKey</c>, never in <c>LayoutView.Shapes</c>, never reachable by an exporter.
    /// </summary>
    public IReadOnlyList<long[]> ArtworkProbe { get; init; } = [];

    /// <summary>
    /// brief-dfr22-3 R-dfr22-3-5: the ratsnest — a thin straight line between pins that share a net and are not yet
    /// joined by copper (layout-view.md §9 step 4). The same system layer as <see cref="DrcMarkers"/>: never a
    /// <c>LayerKey</c>, never in <c>LayoutView.Shapes</c>, never saved, never reachable by an exporter. Empty when
    /// View ▸ Show Ratsnest is off.
    /// </summary>
    public IReadOnlyList<CircuitRF.Design.Layout.Extraction.RatsnestLine> Ratsnest { get; init; } = [];
}

/// <summary>The review's scope ready to draw — world DBU.</summary>
/// <param name="Regions">Each region's vertices as flat x,y pairs, whether the panel has it selected, and
/// whether it names no layer and so applies to every one (brief-impedance-6) — drawn in its own outline.</param>
/// <param name="Picks">Each pick's point, whether it takes the connected copper, and whether it found none.</param>
/// <param name="Drawing">The region being drawn — a rectangle's corners or a lasso's path so far — or null.</param>
public sealed record ImpedanceScopeOverlay(
    IReadOnlyList<(long[] Xy, bool Selected, bool AllLayers)> Regions,
    IReadOnlyList<(long X, long Y, bool Connected, bool Missing)> Picks,
    long[]? Drawing);

/// <summary>
/// The Impedance Analysis results, ready to draw: the report's pass band (the colour scale is the PDF
/// map's, <c>TraceImpedanceReportDocument.Z0Color</c>), the traces reviewed and the findings. A trace
/// outside the review's scope is not in the report and so is not here — it is plain copper.
/// </summary>
public sealed record ImpedanceOverlay(
    double TargetOhms,
    double TolerancePercent,
    IReadOnlyList<ImpedanceTraceMarker> Traces,
    IReadOnlyList<ImpedanceFindingMarker> Findings)
{
    /// <summary>Each reviewed junction (R-dfr22-3-6), coloured by its worst arm.</summary>
    public IReadOnlyList<ImpedanceJunctionMarker> Junctions { get; init; } = [];
}

/// <summary>A reviewed junction at its centre, world DBU, with its worst arm's Z0 (null when none was solved).</summary>
public readonly record struct ImpedanceJunctionMarker(long X, long Y, double? WorstZ0);

/// <summary>One cut's stretch of centre line, world DBU, and its Z0 (null where it was not solved).</summary>
public readonly record struct ImpedanceStretch(long X0, long Y0, long X1, long Y1, double? Z0);

/// <summary>One trace's centre line, stretch by stretch. <paramref name="Selected"/>: the panel's row.</summary>
public sealed record ImpedanceTraceMarker(IReadOnlyList<ImpedanceStretch> Stretches, bool Selected);

/// <summary>One finding at the middle of its stretch: FILLED for a fail, HOLLOW for a warning, purple for
/// a return-path kind and orange for Z0 — the PDF map's rule, so the two read alike. An ACCEPTED finding
/// (brief-impedance-5) is grey with a check, not removed.</summary>
public readonly record struct ImpedanceFindingMarker(long X, long Y, bool ReturnPath, bool Fails, bool Selected)
{
    public bool Accepted { get; init; }

    /// <summary>The trace's cross direction at the finding, a world-space unit vector — the side the disc
    /// is drawn on, with a short leader back to (X, Y), so it never covers the copper it is about (round-10
    /// report). (0, 0) draws the disc on the point, as before.</summary>
    public double NormalX { get; init; }
    public double NormalY { get; init; }
}

/// <summary>
/// One parameter grip, ready to draw — world DBU, with its travel direction already expressed in
/// world terms so the renderer never has to know what an instance transform is.
/// </summary>
/// <param name="X">Where the grip is.</param>
/// <param name="AnchorX">The fixed point it measures from — the axis hint is drawn between the two.</param>
/// <param name="AxisDx">Unit travel direction in world space. Already carries the instance's own
/// rotation and mirror, so a mirrored cell's grip hints the direction it will actually move.</param>
/// <param name="Label">What the readout calls it — the generator's own label, else the parameter name.</param>
/// <param name="Active">True for the grip currently being dragged.</param>
/// <param name="HasCrossAxis">True when this grip also drives a parameter ACROSS its axis (R-pch-4a)
/// — the renderer hints both directions so the second one is visible rather than discovered.</param>
/// <param name="IsAngular">The grip SWINGS about its anchor rather than sliding. The hint is drawn as
/// an arc through the grip rather than a straight line, because a straight tangent would read as
/// "drag this way and keep going" — which is exactly what an angular grip does not do.</param>
/// <param name="Hovered">R-pch-12: the pointer is within this grip's own grab radius RIGHT NOW, so a
/// press here edits this parameter rather than moving the instance. Drawn emphasised — the boundary
/// between the two gestures was otherwise a four-pixel disc with nothing on screen marking it.</param>
/// <param name="Armed">R-pch-12: grip-lock is engaged (Alt held over a selection that has grips), so
/// every grip is currently a large target and the instance cannot be moved at all. Drawn on EVERY
/// grip, not just the hovered one, because what the user needs to see is that the mode is on.</param>
public readonly record struct PCellHandleMarker(
    long   X,
    long   Y,
    long   AnchorX,
    long   AnchorY,
    double AxisDx,
    double AxisDy,
    string Label,
    bool   Active,
    bool   HasCrossAxis = false,
    bool   IsAngular = false,
    bool   Hovered = false,
    bool   Armed = false);

/// <summary>
/// What the pointer should look like over a parameter grip — a compass orientation, resolved by the
/// view model from the grip's own travel axis and mapped to a platform cursor by the canvas.
///
/// <para>Deliberately an orientation rather than an Avalonia <c>StandardCursorType</c>: which
/// platform cursor best says "this slides east-west" is the canvas's judgement, and every other
/// overlay type in this file is likewise a description of what to draw, never a drawing primitive.</para>
/// </summary>
public enum PCellGripCursor
{
    /// <summary>Not over a grip — the canvas keeps whatever cursor the active tool asks for.</summary>
    None,
    EastWest,
    NorthSouth,
    NorthEastSouthWest,
    NorthWestSouthEast,

    /// <summary>Travels in more than one direction: a two-axis grip (R-pch-4a) or an angular one.</summary>
    All,
}

/// <summary>
/// One violation's region, ready to draw. Deliberately a flat render-facing record rather than the
/// <c>DrcViolation</c> itself — the renderer has no business knowing what a rule is, and the panel
/// has no business knowing what a colour is.
/// </summary>
/// <param name="Rings">Flat, implicitly-closed DBU vertex lists, in world coordinates.</param>
/// <param name="Severity">Drives the marker colour.</param>
/// <param name="Waived">A waived violation still draws (§9A.1: waivers must stay VISIBLE), muted.</param>
/// <param name="Selected">The row the violations panel currently has selected.</param>
public readonly record struct DrcMarker(
    IReadOnlyList<long[]> Rings,
    DrcSeverity           Severity,
    bool                  Waived,
    bool                  Selected);

/// <summary>One Layout Review finding's region, ready to draw — <see cref="DrcMarker"/>'s shape. A review
/// finding has one severity (a Warning), so there is none to carry.</summary>
/// <param name="Rings">Flat, implicitly-closed DBU vertex lists, in world coordinates. A two-point ring is a
/// LINE (a pad to its nearest via) and is stroked rather than filled.</param>
/// <param name="Accepted">An accepted finding still draws, muted — acceptances stay VISIBLE.</param>
/// <param name="Selected">The row the Review panel has selected: drawn heavier, and never in a badge.</param>
public readonly record struct ReviewFindingMarker(
    IReadOnlyList<long[]> Rings,
    bool                  Accepted,
    bool                  Selected);

/// <summary>
/// One LVS finding's region, ready to draw — <see cref="DrcMarker"/>'s shape and its reasoning, with
/// the one severity a finding actually has (brief 8's R-lvs8-2z: it lives on the diagnostic).
/// </summary>
/// <remarks>
/// <b>The rings come straight off the finding and nothing here recomputes them</b> (R-lvs12-2b) — an
/// open carries one ring per island (R-lvs12-2d) and a short carries the JOIN, never the net
/// (R-lvs12-2c), both decided where the geometry is, in <c>LvsReport</c>.
/// </remarks>
/// <param name="Rings">Flat, implicitly-closed DBU vertex lists, in world coordinates.</param>
/// <param name="Severity">Drives the marker colour.</param>
/// <param name="Waived">A waived finding still draws, muted — waivers must stay VISIBLE.</param>
/// <param name="Selected">The row the LVS panel currently has selected.</param>
public readonly record struct LvsFindingMarker(
    IReadOnlyList<long[]>              Rings,
    CircuitRF.Diagnostics.DiagnosticSeverity Severity,
    bool                               Waived,
    bool                               Selected);

/// <summary>What snap tracking draws: each reference, and each tracking line in force — <c>Vertical</c> true for a line of
/// constant x — from its reference to the tracked point.</summary>
public sealed record LayoutSnapTrackingOverlay(
    IReadOnlyList<(long X, long Y)> References,
    IReadOnlyList<(long X0, long Y0, long X1, long Y1, bool Vertical)> Lines);

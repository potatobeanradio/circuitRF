using System.Diagnostics;
using Avalonia.Input;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Engine;
using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;
using CircuitRF.Ui.Clipboard;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Renderers;
using CircuitRF.WBond;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// ViewModel for a single schematic editing session (one Content tab).
/// All mutations route through the UndoRedoStack via Execute(IUiCommand).
/// </summary>
public sealed partial class SchematicViewModel : ObservableObject
{
    // ── Dependencies ─────────────────────────────────────────────────────────

    private readonly UndoRedoStack _undoRedo = new();
    public  UndoRedoStack UndoRedo => _undoRedo;
    private readonly IMessageSink? _messageSink;

    public SchematicEditModel EditModel  { get; }
    public SchematicSelection Selection  { get; } = new();
    public IMessageSink?      MessageSink => _messageSink;

    /// <summary>
    /// Returns the current workspace root (the directory holding the .cws), or null when no workspace
    /// is open. Supplied by WorkspaceViewModel. Used by the Parameter Editor to resolve/relativize SnP
    /// File paths consistently with the engine (which resolves against the same root).
    /// </summary>
    public Func<string?>? WorkspaceRootProvider { get; set; }

    /// <summary>The current workspace root, or null. Evaluated lazily so it always reflects the
    /// currently-open workspace.</summary>
    public string? WorkspaceRoot => WorkspaceRootProvider?.Invoke();

    /// <summary>
    /// Whose kits this session resolves against (MW1 R-mw1-5). The schematic's OWN parent workspace
    /// first — a foreign document edited in this window belongs to the workspace it came from, and
    /// its kit parts resolve there — falling back to the window's workspace for a scratch session
    /// that has never been saved anywhere.
    /// </summary>
    public string? KitWorkspaceRoot
        => WorkspaceRootFinder.WorkspaceDirOf(EditModel.SchematicDirectory) ?? WorkspaceRoot;

    /// <summary>
    /// What this session's document is CALLED — "matchedRFTest.csch", or a scratch tab's title, or
    /// empty when neither is known.
    /// </summary>
    /// <remarks>
    /// <b>Owner, 2026-08-20:</b> <i>"add the name of the schematic (in addition to the MN instance
    /// name) to the window title and the text in the top left of the window. For example
    /// 'Match — MN1 — schematic_name.csch'."</i>
    ///
    /// <para>A plain string rather than one of the <c>Func</c> providers above, because unlike a
    /// workspace root or a technology this does not change under a live session: it is written by
    /// <c>WorkspaceViewModel.RegisterSession</c>, the single choke point every path-backed session
    /// goes through — including the re-registration a Save As performs — and by the two scratch paths,
    /// which have a title and no path. <see cref="EditModel"/>'s <c>SchematicDirectory</c> is the
    /// FOLDER and cannot answer this: a cell's schematic file is not obliged to be named after its
    /// cell.</para>
    ///
    /// <para>Anything that opens beside a schematic and needs to name it reads this — the Match
    /// Designer is the first, and it is a separate top-level window with no document tab of its own to
    /// borrow a title from.</para>
    /// </remarks>
    public string DocumentName { get; set; } = "";

    /// <summary>
    /// The workspace technology's own display unit (<c>.ctech</c>'s <c>DefaultDisplayUnit</c>), or null
    /// when no workspace or no technology is open. Supplied by <c>WorkspaceViewModel</c>, which owns the
    /// technology cache and the resolution order.
    ///
    /// <para>Wired HERE rather than on each parameter-editor instance because there are three places one
    /// of those is constructed (the docked Properties panel, the schematic's double-click dialog, and
    /// Harmonica's C(V) editor) and exactly one place a schematic session is built — so this cannot be
    /// forgotten at a call site.</para>
    /// </summary>
    public Func<LayoutUnit?>? WorkspaceDisplayUnitProvider { get; set; }

    /// <summary>
    /// The unit a LENGTH should be reported in on a schematic surface: the workspace technology's, or
    /// mils when nothing resolves.
    ///
    /// <para>Mils rather than millimetres as the fallback because the one length a schematic currently
    /// reports is a wirebond's (owner, 2026-08-17), and a bonder works in mils — the same default the
    /// wBond editor itself opens on.</para>
    /// </summary>
    public LayoutUnit LengthDisplayUnit => WorkspaceDisplayUnitProvider?.Invoke() ?? LayoutUnit.Mil;

    /// <summary>
    /// Resolves a cell instance to its schematic, so anything that needs a full extraction of THIS
    /// schematic — <c>NetExtractor.Extract</c>'s <c>cells:</c> argument — can hand one over. Supplied
    /// by <c>WorkspaceViewModel</c>, which is the resolver; null in a scratch session with no
    /// workspace, where a flat extraction is still correct and a hierarchical one is impossible.
    ///
    /// <para>Wired on the schematic SESSION, like the two providers above and for the same reason: the
    /// Match Designer is handed a <see cref="SchematicViewModel"/> and nothing else, and MN-4's probe
    /// has to see the same circuit a Run would.</para>
    /// </summary>
    public Func<CircuitRF.Design.Schematic.ICellResolver?>? CellResolverProvider { get; set; }

    /// <summary>The workspace's cell resolver, or null.</summary>
    public CircuitRF.Design.Schematic.ICellResolver? CellResolver => CellResolverProvider?.Invoke();

    /// <summary>
    /// Runs <b>Update Layout</b> for one wBond component and nothing else — the button on the wBond
    /// parameter panel (owner, 2026-08-17). Supplied by <c>WorkspaceViewModel</c>, which owns the layout
    /// documents, the cell folders and the report; null when there is no workspace, and the panel hides
    /// the button rather than offering one that cannot work.
    ///
    /// <para>Wired on the schematic SESSION for the same reason
    /// <see cref="WorkspaceDisplayUnitProvider"/> is: three places construct a parameter editor and
    /// exactly one builds a session.</para>
    /// </summary>
    public Action<SchematicViewModel, EditableComponent>? UpdateWBondLayout { get; set; }

    /// <summary>The bench this session runs as, prepared as Simulate would netlist it — the Phased Array tool evaluates it. Set by the
    /// workspace that owns the session; null where there is none, and then nothing here opens the tool.</summary>
    public Func<SchematicViewModel, CircuitRF.Design.Circuit.PreparedCircuit?>? PreparePhasedArrayCircuit { get; set; }

    /// <summary>The Inspector's wBond <b>New Material…</b>: opens the workspace's material library in the
    /// Materials editor, reusing one or creating one (<c>WBondMaterialLibrary.LocateOrCreate</c>). Installed by the
    /// workspace; null in a context with no workspace window, where the row does nothing.</summary>
    public Action<SchematicViewModel, EditableComponent>? NewWBondMaterial { get; set; }

    // ── Render snapshot ───────────────────────────────────────────────────────

    [ObservableProperty] private SchematicModel?        _renderModel;
    [ObservableProperty] private SchematicSpatialIndex? _spatialIndex;
    [ObservableProperty] private SchematicOverlay        _overlay = SchematicOverlay.Empty;

    /// <summary>
    /// Parameter text a tuning session is simulating in place of what this drawing stores, by
    /// component Id then label row (brief-tuneopt-4 R-to4-7). Kept apart from <see cref="Overlay"/>,
    /// which a dozen interaction paths rebuild from scratch: the canvas merges the two per frame, so no
    /// drag or rubber band can wipe the tuned colour off the canvas.
    /// </summary>
    [ObservableProperty] private IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>>? _tunedLabels;

    /// <summary>The last DC run's operating point as canvas text (<see cref="DcOperatingPoint"/>); null before one.
    /// Kept apart from <see cref="Overlay"/> for the reason <see cref="TunedLabels"/> is.</summary>
    [ObservableProperty] private IReadOnlyList<DcOpLabel>? _dcOpLabels;

    /// <summary>The drawing changed after the run behind <see cref="DcOpLabels"/>: drawn greyed until the next run.</summary>
    [ObservableProperty] private bool _dcOpStale;

    /// <summary>View ▸ Show DC Operating Point, per document; off by default.</summary>
    [ObservableProperty] private bool _showDcOp;

    /// <summary>A finished run's DC operating point, fresh (null leaves the previous one as it is).</summary>
    public void SetDcOperatingPoint(IReadOnlyList<DcOpLabel>? labels)
    {
        if (labels is null) return;
        DcOpLabels = labels;
        DcOpStale  = false;
    }

    /// <summary>
    /// The Tuning panel's half of the Inspector's tune toggle and the canvas's right-click ▸ Tune
    /// (brief-tuneopt-4 R-to4-3). Installed by the workspace on every session; null where there is no
    /// panel, and then neither surface offers anything.
    /// </summary>
    public Tuning.ITuningSurface? Tuning { get; set; }

    /// <summary>The Yield panel's half of the Inspector's tolerance toggle and the canvas's right-click ▸ Tolerance
    /// (brief-yield-10 R-ya10-3); null where there is no panel. The keys are <see cref="Tuning"/>'s.</summary>
    public Yield.IToleranceSurface? Tolerance { get; set; }

    /// <summary>The Optimizer panel's half of the Inspector's optimize toggle; null where there is no panel. The keys are
    /// <see cref="Tuning"/>'s.</summary>
    public Optimization.IOptimizeSurface? Optimize { get; set; }

    // ── Tool state ────────────────────────────────────────────────────────────

    public enum Tool { Select, Pan, Wire, Place, ZoomBox, MoveLabels, Text, Rectangle }

    // ── Text tool (the symbol editor's: click an anchor, type, Enter places) ──

    private bool   _isTypingText;
    /// <summary>True while a text is being typed; key handlers read this to leave the keys to it.</summary>
    public  bool   IsTypingText => _isTypingText;
    private double _textAnchorX, _textAnchorY;
    private string _textBuffer = "";

    // ── Rectangle tool (press a corner, drag to the opposite one, release places it) ──
    private (double X, double Y)? _rectStart;

    [ObservableProperty] private Tool   _activeTool  = Tool.Select;
    [ObservableProperty] private bool   _keepConnect = true;

    /// <summary>
    /// Tri-state grid for the F5 label move (mirrors the Symbol Editor):
    /// ConnectionGrid = snap to the connection grid (P), FineGrid = snap to the fine grid (p), None = free.
    /// </summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SnapModeTooltip))]
    private SnapMode _snapMode = SnapMode.FineGrid;   // default preserves today's behaviour (fine-grid snap)

    public string SnapModeTooltip => SnapMode switch
    {
        SnapMode.ConnectionGrid => "Snap: Connection Grid  (Shift+G)",
        SnapMode.FineGrid       => "Snap: Fine Grid  (Shift+G)",
        _                       => "Snap: Off  (Shift+G)",
    };

    /// <summary>Cycles P → p → none → P (same order as the Symbol Editor).</summary>
    /// <remarks>
    /// <b>It carries the document's own <c>GridSnap</c> with it.</b> Components and wires snap
    /// through <see cref="SchematicEditModel.SnapToGrid"/>, which reads that flag; labels and
    /// canvas objects snap through this tri-state. Leaving the two unconnected made the button a
    /// lie on any drawing saved with the flag off — nothing snapped, the tooltip said "Fine Grid",
    /// and there was no control anywhere that could put it back.
    /// </remarks>
    public void CycleSnapMode()
    {
        SnapMode = SnapMode switch
        {
            SnapMode.ConnectionGrid => SnapMode.FineGrid,
            SnapMode.FineGrid       => SnapMode.None,
            _                       => SnapMode.ConnectionGrid,
        };
        EditModel.GridSnap = SnapMode != SnapMode.None;
    }

    private SymbolKind     _placementSymbol;
    private SymbolRotation _placementRot;
    private bool           _placementMirrorX;
    private int            _placementPortCount;
    private PlacementService? _placementService;

    /// <summary>
    /// Where the placement ghost currently sits (snapped world coords), or null when the pointer has
    /// not been over the canvas since the tool was armed — in which case there is no ghost to draw.
    ///
    /// <para><b>This has to be remembered, not recomputed.</b> The overlay is rebuilt for reasons that
    /// have nothing to do with the pointer — a selection change, most of all — and
    /// <see cref="RebuildOverlay"/> has no pointer position to rebuild the ghost from. It used to
    /// pass (0,0), which teleported the ghost to the world origin on every rebuild and left it there
    /// until the next mouse move. Placing a component ends with <c>Selection.SelectOne</c>, so that
    /// fired on EVERY placement: the ghost jumped away the instant the part landed.</para>
    /// </summary>
    private (double X, double Y)? _placeGhostPos;

    /// <summary>Fired after each successful component placement via the Place tool.</summary>
    public event Action<SymbolKind>? ComponentPlaced;

    /// <summary>Fired after a vendor library part is placed (brief vendorlib-2 R-vl2-2d) — what Recently
    /// Used records, since the kind every vendor part shares says nothing about which one it was.</summary>
    public event Action<VendorPartRef>? VendorPartPlaced;

    /// <summary>
    /// Fired after an auto-generated symbol is saved for a cell.
    /// Argument is the absolute cell directory path — subscribers should
    /// invalidate the symbol cache and refresh the project tree.
    /// </summary>
    public event Action<string>? CellSymbolAutoGenerated;

    /// <summary>
    /// Set by the view layer to show the "A symbol has not been created — auto-generate?"
    /// prompt.  Returns <see langword="true"/> if the user chose Yes, <see langword="false"/>
    /// if No / dismissed.  When <see langword="null"/> the NoView case is skipped silently.
    /// </summary>
    public Func<string, Task<bool>>? AutoGenSymbolCallback { get; set; }

    private readonly List<(double X, double Y)> _wirePoints = [];

    // ── Drag state ────────────────────────────────────────────────────────────

    // Per-drag wire info for SELECTED wires
    private sealed class WireDragInfo
    {
        public required IReadOnlyList<(double X, double Y)> StartPoints { get; init; }
        public required bool StartPinned { get; init; }   // endpoint 0 connected to unselected?
        public required bool EndPinned   { get; init; }   // endpoint N-1 connected to unselected?
    }

    // Layer 3: pin-on-pin contact snapshot — records stationary pins that were coincident with
    // a moving port at drag start (no wire). On separation the commit auto-creates a wire.
    private readonly record struct PinOnPinContact(
        double StationaryX, double StationaryY,   // world coords of the fixed unselected pin
        string MovingCompId,                       // which selected component has the moving pin
        int    MovingPortIndex);                   // port index on that component

    private bool   _isDragging;
    private double _dragStartWorldX, _dragStartWorldY;
    private Dictionary<string, (double X, double Y)>?                                                 _dragStartCompPositions;
    private Dictionary<string, WireDragInfo>?                                                         _dragWireInfo;
    private Dictionary<string, IReadOnlyList<(double X, double Y)>>?                                  _dragUnselectedWirePoints;
    // Everything a drag leaves where it is that a wire can be attached to — stationary pins, the
    // vertices of unselected wires, junction dots — as it stood at drag start, with the wire a vertex
    // belongs to. The follow rule keeps any leg one of these joins (bad_drag, 2026-10-01).
    private List<(double X, double Y, string? WireId)>?                                               _dragStationaryTaps;
    /// <summary>Mid-span tap stubs for the frame in flight — drawn as previews, re-made each tick.</summary>
    private List<IReadOnlyList<(double X, double Y)>>?                                               _dragTapStubs;
    private Dictionary<string, (double X, double Y)>?                                                 _dragStartObjPositions;
    private List<PinOnPinContact>?                                                                     _dragPinOnPinContacts;
    // Net labels drawn on a dragged pin with no wire under them, and the part each rides with.
    private List<(EditableNetLabel Label, string OwnerId)>?                                            _dragLabelRiders;
    // Snapshot of every component's pin geometry at drag start — avoids per-frame resolver calls.
    private Dictionary<string, IReadOnlyList<(float LocalX, float LocalY, int PortIndex)>>?           _dragPortDefs;

    // Whole-wire drag slide clamp: when a selected FREE wire is translated (grabbed by an endpoint),
    // a stationary connection tapping its BODY (another wire's endpoint, or a component/cell port)
    // must not slide off the end. These bound the shared (dx,dy) so every such tap stays on the
    // wire's body — the wire slides under its taps and stops when an endpoint reaches one. Computed
    // at press from the start geometry; (±∞) ⇒ no body tap, no clamp.
    private double _wireSlideMinDx = double.NegativeInfinity, _wireSlideMaxDx = double.PositiveInfinity;
    private double _wireSlideMinDy = double.NegativeInfinity, _wireSlideMaxDy = double.PositiveInfinity;

    // Picture scale-handle drag state — the layout editor's bbox scale gesture on one picture: the
    // handle pressed, and the anchor it scales about (the opposite handle, or the centre with Alt).
    private bool   _isObjResizing;
    private string? _resizeObjId;
    private double  _resizeObjOrigX, _resizeObjOrigY, _resizeObjOrigW, _resizeObjOrigH;
    private SchematicScaleHandle _resizeHandle;
    private double  _resizeAnchorX, _resizeAnchorY;

    /// <summary>Keep a picture's aspect when it is resized — the Picture inspector's checkbox, held here so
    /// the canvas's side handles obey it too (a corner is always uniform). On by default.</summary>
    public bool KeepPictureAspect { get; set; } = true;

    // Rubber-band state
    private bool   _isRubberBanding;
    private double _rbStartX, _rbStartY;

    // Per-segment wire drag state (B1–B4)
    // Note: segment *selection* lives in SchematicSelection.SelectedSegments, not here.
    private bool   _isSegmentDrag;
    // The perpendicular delta the dragged segment carries this frame (the last live frame at commit).
    private double _segmentDragDx, _segmentDragDy;
    private string? _segmentDragWireId;
    private int     _segmentDragSegmentIndex;
    private IReadOnlyList<(double X, double Y)>? _segmentDragStartPoints;
    private bool    _segmentDragStartPinned;
    private bool    _segmentDragEndPinned;

    // T-junction stems riding the dragged through-segment: other wires whose endpoint lands
    // on the segment's interior. They follow the segment so the T stays intact (§5.1). Snapshot
    // once at drag start; moved live and folded into the same MoveCommand at commit.
    private List<StemFollow>? _segmentDragStems;

    // User crossing-dots on the dragged segment's interior — they ride the segment (sliding along
    // the stationary crossed wire) so a cross connection is not broken by the move.
    private List<(EditableDot Dot, double StartX, double StartY)>? _segmentDragCrossDots;

    // Stationary component/cell PINS that sat on the dragged segment's interior at press. When the
    // segment moves off such a pin, an auto-wire stub is formed from the pin to the moved wire so the
    // pin's connection survives the move (rubber-band invariant) — the segment-drag analogue of the
    // pin-on-pin auto-wire (Case 2). Captured at press from the original geometry; fixed world coords.
    private List<(double X, double Y)>? _segmentDragInteriorPorts;

    // Allowed range of the perpendicular drag delta when an endpoint slides along a parallel wire:
    // the drag is clamped so the endpoint never slides off the end of a connected wire (which would
    // break the connection). Intersection across sliding endpoints ⇒ stops at the shorter wire's end.
    private double _segSlideMin = double.NegativeInfinity;
    private double _segSlideMax = double.PositiveInfinity;

    // Option 2 slide-vs-bow: when a dragged segment's outer endpoint sits on a component/cell PORT
    // that also lies on a collinear wire PARALLEL to the drag, that endpoint can either slide along
    // the wire (into a clean T) or bow (stay pinned), depending on the live drag direction. Captured
    // at press as the parallel wire's extent along the drag axis; resolved per-frame in
    // HandleSegmentDragLive so dragging toward the wire slides and dragging away bows (never locks).
    private (double Lo, double Hi)? _segStartSlideExtent;
    private (double Lo, double Hi)? _segEndSlideExtent;

    /// <summary>A wire T-ed onto the dragged segment: which end is the junction, plus the
    /// original junction/far endpoints and the original full point list (for snapshot/restore).</summary>
    private readonly record struct StemFollow(
        EditableWire Wire,
        bool JunctionAtStart,
        (double X, double Y) JunctionPt,
        (double X, double Y) FarPt,
        IReadOnlyList<(double X, double Y)> StartPoints);

    // Move-Labels state
    private enum MoveLabelPhase { Picking, WaitFirstClick, Moving }
    private MoveLabelPhase          _moveLabelPhase;
    private List<EditableComponent> _moveLabelComps = [];
    private double _moveLabelRefX, _moveLabelRefY;

    // ── Inline editing ────────────────────────────────────────────────────────

    public enum InlineEditKind { None, ComponentType, ComponentName, ComponentParam, WireNetLabel, CanvasText, VendorPart }

    [ObservableProperty] private bool   _isInlineEditing;
    [ObservableProperty] private double _inlineEditScreenX;
    [ObservableProperty] private double _inlineEditScreenY;
    [ObservableProperty] private string _inlineEditValue = "";

    private InlineEditKind    _inlineEditKind  = InlineEditKind.None;
    private string?           _inlineEditTargetId;
    private EditableParameter? _inlineEditParam;
    private EditableNetLabel?  _inlineEditExistingNetLabel;
    private bool               _inlineEditMoveLabel;   // true when existing label found via node search, not proximity
    private double             _inlineEditWorldX, _inlineEditWorldY;

    /// <summary>True when the inline box text includes the parameter name (VAR/SDD name-edit mode).</summary>
    public bool InlineEditIncludesName { get; private set; }
    /// <summary>Selection start within the inline box text (0-based). Honoured by the view on open.</summary>
    public int  InlineEditSelStart     { get; private set; }
    /// <summary>Selection length (-1 = select-all) for the inline box. Set per hit kind.</summary>
    public int  InlineEditSelLength    { get; private set; } = -1;

    // ── Constructor ───────────────────────────────────────────────────────────

    public SchematicViewModel(SchematicEditModel editModel, IMessageSink? messageSink = null)
    {
        EditModel    = editModel;
        _messageSink = messageSink;

        // The button must tell the truth about the document it opened. `GridSnap` is a per-DOCUMENT
        // flag governing components and wires, and the tri-state governs labels and canvas objects;
        // a drawing saved with the flag off used to open showing "Fine Grid" while nothing snapped,
        // and no gesture in the application could turn it back on.
        if (!editModel.GridSnap) _snapMode = SnapMode.None;

        EditModel.Changed += (_, _) => RebuildRenderModel();
        EditModel.Changed += (_, _) => DcOpStale = DcOpLabels is not null;
        Selection.Changed += (_, _) => RebuildOverlay();

        RebuildRenderModel();
    }

    // ── Command execution ─────────────────────────────────────────────────────

    // Every edit is wrapped so the junction-dot invariant (§5.1) is re-enforced as part of the
    // same undoable command: any user dot whose 4-way crossing dissolved is removed, and one Undo
    // restores both the geometry and the dot. No-op when there are no dots / no crossing changed.
    public void Execute(IUiCommand cmd) => _undoRedo.Execute(new DotRevalidationCommand(EditModel, cmd, _messageSink));

    // ── SL3: a referenced cell's interface changed under this design ──────────

    private IReadOnlyList<CellInterfaceChange> _interfaceChanges = [];

    /// <summary>What changed, per affected CELL, at the last scan (SL3 R-sl3-9). The per-component
    /// mark the canvas reads lives on <see cref="EditableComponent.InterfaceChanged"/>; this is what
    /// the Properties panel explains and what <see cref="AcceptNewInterface"/> acts on.</summary>
    public IReadOnlyList<CellInterfaceChange> InterfaceChanges => _interfaceChanges;

    /// <summary>The change report covering <paramref name="cellRef"/>, or null when it is fine.</summary>
    public CellInterfaceChange? InterfaceChangeFor(string? cellRef) =>
        cellRef is null ? null
            : _interfaceChanges.FirstOrDefault(c => string.Equals(c.CellRef, cellRef, StringComparison.Ordinal));

    /// <summary>Re-runs the comparison against the cells as they are on disk right now, and refreshes
    /// the render snapshot so the marks follow. <b>Records nothing</b> — see R-sl3-10.</summary>
    public void RescanCellInterfaces()
    {
        _interfaceChanges = CellInterfaceWatch.Scan(EditModel, KitWorkspaceRoot);
        EditModel.NotifyChanged();
    }

    /// <summary>Installs a scan the caller already ran — the open path, which scans BEFORE the session
    /// exists so it can report each affected cell once, and must not pay for a second scan here.</summary>
    internal void ApplyInterfaceChangeScan(IReadOnlyList<CellInterfaceChange> changes) =>
        _interfaceChanges = changes;

    /// <summary>
    /// SL3 R-sl3-10 — <b>Accept the new interface</b> for the selected components, or
    /// (<paramref name="everyInstanceOfTheCell"/>) for every instance of those cells in this document.
    /// One explicit gesture, one undo entry, never automatic. Returns how many were accepted.
    /// </summary>
    public int AcceptNewInterface(bool everyInstanceOfTheCell)
    {
        var selected = Selection.GetSelectedComponentIds(EditModel)
            .Select(EditModel.FindComponent)
            .OfType<EditableComponent>()
            .ToList();
        return AcceptNewInterfaceFor(selected, everyInstanceOfTheCell);
    }

    /// <summary>The same gesture aimed at a named set of components — what the Properties inspector
    /// calls, since it acts on the instance it is showing rather than on the canvas selection.</summary>
    public int AcceptNewInterfaceFor(IReadOnlyList<EditableComponent> components, bool everyInstanceOfTheCell)
    {
        if (components.Count == 0) return 0;

        IEnumerable<EditableComponent> targets = components;
        if (everyInstanceOfTheCell)
        {
            var refs = components.Select(c => c.CellRef)
                                 .Where(r => !string.IsNullOrEmpty(r))
                                 .ToHashSet(StringComparer.Ordinal);
            targets = EditModel.Components.Where(c => c.CellRef is { Length: > 0 } r && refs.Contains(r));
        }

        var edits = new List<(EditableComponent, string?, string?, bool)>();
        foreach (var comp in targets)
        {
            if (comp.CellRef is not { Length: > 0 } cellRef) continue;
            if (PlacedCellRef.HashFor(cellRef, EditModel.SchematicDirectory, KitWorkspaceRoot) is not { } now) continue;
            if (string.Equals(comp.CellInterfaceHash, now, StringComparison.Ordinal) && !comp.InterfaceChanged) continue;
            edits.Add((comp, comp.CellInterfaceHash, now, comp.InterfaceChanged));
        }
        if (edits.Count == 0) return 0;

        Execute(new AcceptCellInterfaceCommand(EditModel, edits));
        RescanCellInterfaces();
        return edits.Count;
    }

    // ── TM2: a referenced cell moved, and this file still spells the old place ──

    private IReadOnlyList<MovedCellReport> _movedCells = [];

    /// <summary>Which cells resolved only through a forwarding record, per affected CELL
    /// (TM2 R-tm2-12). The per-component mark the canvas reads lives on
    /// <see cref="EditableComponent.MovedRedirect"/>; this is what the Properties panel explains and
    /// what <see cref="UpdateReferences"/> acts on.</summary>
    public IReadOnlyList<MovedCellReport> MovedCells => _movedCells;

    /// <summary>The move report covering <paramref name="cellRef"/>, or null when it is not stale.</summary>
    public MovedCellReport? MovedCellFor(string? cellRef) =>
        cellRef is null ? null
            : _movedCells.FirstOrDefault(c => string.Equals(c.CellRef, cellRef, StringComparison.Ordinal));

    /// <summary>Re-runs the scan against the records as they are on disk right now, and refreshes the
    /// render snapshot so the marks follow. <b>Rewrites nothing</b> — see R-tm2-13.</summary>
    public void RescanMovedCells()
    {
        _movedCells = CellMoveWatch.Scan(EditModel, KitWorkspaceRoot);
        EditModel.NotifyChanged();
    }

    /// <summary>Installs a scan the caller already ran — the open path, which scans BEFORE the session
    /// exists so it can report each moved cell once, and must not pay for a second scan here.</summary>
    internal void ApplyMovedCellScan(IReadOnlyList<MovedCellReport> reports) => _movedCells = reports;

    /// <summary>
    /// TM2 R-tm2-13 — <b>Update references</b> for the selected components, or
    /// (<paramref name="everyInstanceOfTheCell"/>) for every instance of those cells in this document.
    /// One explicit gesture, one undo entry, never automatic. Returns how many were rewritten.
    /// </summary>
    public int UpdateReferences(bool everyInstanceOfTheCell)
    {
        var selected = Selection.GetSelectedComponentIds(EditModel)
            .Select(EditModel.FindComponent)
            .OfType<EditableComponent>()
            .ToList();
        return UpdateReferencesFor(selected, everyInstanceOfTheCell);
    }

    /// <summary>The same gesture aimed at a named set of components — what the Properties inspector
    /// calls, since it acts on the instance it is showing rather than on the canvas selection.</summary>
    public int UpdateReferencesFor(IReadOnlyList<EditableComponent> components, bool everyInstanceOfTheCell)
    {
        if (components.Count == 0) return 0;

        IEnumerable<EditableComponent> targets = components;
        if (everyInstanceOfTheCell)
        {
            var refs = components.Select(c => c.CellRef)
                                 .Where(r => !string.IsNullOrEmpty(r))
                                 .ToHashSet(StringComparer.Ordinal);
            targets = EditModel.Components.Where(c => c.CellRef is { Length: > 0 } r && refs.Contains(r));
        }

        var edits = new List<(EditableComponent, string?, string, MoveRedirectHit?)>();
        foreach (var comp in targets)
        {
            if (comp.CellRef is not { Length: > 0 } cellRef) continue;
            if (MovedCellFor(cellRef) is not { NewCellRef: { Length: > 0 } next }) continue;
            edits.Add((comp, comp.CellRef, next, comp.MovedRedirect));
        }
        if (edits.Count == 0) return 0;

        Execute(new UpdateCellReferenceCommand(EditModel, edits));
        RescanMovedCells();
        return edits.Count;
    }

    /// <summary>
    /// Points every instance carrying <paramref name="oldCellRef"/> at <paramref name="newCellRef"/>
    /// — the rewrite behind <b>Re-reference Cell…</b>. One undo entry for the lot, like
    /// <see cref="UpdateReferencesFor"/>, because it is one gesture: a user repairing a broken
    /// reference means the reference, not the one instance they happened to right-click, and undoing
    /// half of it would leave a document in a state nobody asked for.
    /// </summary>
    /// <returns>How many instances were rewritten; zero when none carried that reference.</returns>
    public int RelinkCellReferences(string oldCellRef, string newCellRef)
    {
        if (string.IsNullOrEmpty(oldCellRef) || string.IsNullOrEmpty(newCellRef)
            || string.Equals(oldCellRef, newCellRef, StringComparison.Ordinal)) return 0;

        var edits = EditModel.Components
            .Where(c => string.Equals(c.CellRef, oldCellRef, StringComparison.Ordinal))
            .Select(c => (c, (string?)c.CellRef, newCellRef, c.MovedRedirect))
            .ToList();
        if (edits.Count == 0) return 0;

        Execute(new UpdateCellReferenceCommand(EditModel, edits));

        // The reference now points somewhere that resolves, so both watches have something new to
        // say about it — SL3's interface hash was recorded against the cell as it was, and TM2's
        // move marks were computed against a reference that did not resolve at all.
        RescanCellInterfaces();
        RescanMovedCells();
        return edits.Count;
    }

    // ── Render model rebuild ──────────────────────────────────────────────────

    /// <summary>
    /// Forces an immediate render-model rebuild.  Called by WorkspaceViewModel when an
    /// external change (Make-Primary, symbol save) invalidates cached cell-ref symbols.
    /// Implemented as NotifyChanged so the same rebuild path used by all other mutations
    /// is reused — no duplicate logic.
    /// </summary>
    public void TriggerRebuild() => EditModel.NotifyChanged();

    private void RebuildRenderModel()
    {
        // An unsaved schematic has no folder to walk up from: its kit and library parts resolve against the window's
        // workspace, read live here as placement reads it (KitWorkspaceRoot). A copy taken when the schematic opened goes
        // stale when a workspace is opened or made after it, and its parts drew as Not Found. RegisterSession answers
        // this for a saved one.
        if (EditModel.SchematicDirectory is null && WorkspaceRoot is { } root) EditModel.HostWorkspaceRoot = root;
        var (model, index) = EditModel.BuildRenderModel();
        RenderModel  = model;
        SpatialIndex = index;
        RebuildOverlay();
    }

    private void RebuildOverlay()
    {
        var selComps = Selection.GetSelectedComponentIds(EditModel).ToHashSet();
        var selWires = Selection.GetSelectedWireIds(EditModel).ToHashSet();
        var selObjs  = Selection.GetSelectedCanvasObjectIds(EditModel).ToHashSet();
        var selSegs  = Selection.GetSelectedSegments(EditModel).ToHashSet();

        // Shown through a move drag as well, as the layout shows a bitmap's: a gate on "not dragging"
        // here also hid them after the release, because the commit rebuilds before the drag is cleared.
        var scaleBox = PictureScaleBox(selComps, selWires, selObjs);

        Overlay = new SchematicOverlay
        {
            SelectedComponentIds    = selComps,
            SelectedWireIds         = selWires,
            SelectedCanvasObjIds    = selObjs,
            SelectedWireSegments    = selSegs,
            SelectedWireSpans       = Selection.GetSelectedSpans(EditModel),
            WirePreview             = _wirePoints.Count > 0 ? _wirePoints.ToList() : null,
            Ghost                   = ActiveTool == Tool.Place && _placeGhostPos is { } gp
                ? BuildPlacementGhost(gp.X, gp.Y)
                : null,
            RubberBand              = _isRubberBanding ? Overlay.RubberBand : null,
            LabelDragOffsets        = ActiveTool == Tool.MoveLabels && _moveLabelPhase == MoveLabelPhase.Moving
                ? Overlay.LabelDragOffsets
                : null,
            CanvasObjectScaleBox    = scaleBox,
            TextPreview             = TypingPreview(),
            ShapePreview            = Overlay.ShapePreview,
        };
        if (_pendingPaste is not null)
        {
            var (ghosts, wires, rects) = PasteGhostOverlay();
            Overlay = Overlay with { DuplicateGhosts = ghosts, DuplicateGhostWires = wires, DuplicateGhostRects = rects };
        }
    }

    /// <summary>The text the Text tool is typing, with its caret — the symbol editor's preview.</summary>
    private TextPrimitive? TypingPreview() => !_isTypingText ? null : new TextPrimitive
    {
        Content  = _textBuffer + "|",
        AnchorX  = _textAnchorX,
        AnchorY  = _textAnchorY,
        FontSize = EditableText.DefaultFontSize,
        Align    = SymbolTextAlign.Left,
        VAlign   = SymbolTextVAlign.Top,
    };

    /// <summary>The rect whose scale handles show: the picture's, when the selection is exactly one
    /// picture and the Select tool is active — the layout editor's rule for a bitmap, whose bbox
    /// handles are its only handles. Anything else selected with it suppresses them, as an instance
    /// mixed into a layout selection does. A locked picture still shows them; it just won't scale.</summary>
    private (double X, double Y, double W, double H)? PictureScaleBox(
        IReadOnlyCollection<string> selComps, IReadOnlyCollection<string> selWires, IReadOnlyCollection<string> selObjs)
    {
        if (ActiveTool != Tool.Select || selObjs.Count != 1 || selComps.Count != 0 || selWires.Count != 0) return null;
        if (EditModel.FindCanvasObject(selObjs.First()) is not { } bm || !IsResizable(bm)) return null;
        return (bm.X - bm.Width / 2.0, bm.Y - bm.Height / 2.0, bm.Width, bm.Height);
    }

    /// <summary>What the scale handles resize: a picture, and a rectangle — the same handles, the same gesture.</summary>
    private static bool IsResizable(EditableCanvasObject o) => o is EditableBitmap or EditablePrimitive { Shape: PrimitiveShape.Rect };

    /// <summary>A canvas object's box for a drag's override (top-left and size): its centre and size, or for a line
    /// or circle the box round what is drawn, whose centre the renderer moves the shape to.</summary>
    private static (double X, double Y, double W, double H) DragBox(EditableCanvasObject o)
    {
        if (o is not EditablePrimitive { Shape: not PrimitiveShape.Rect } p) return (o.X - o.Width / 2.0, o.Y - o.Height / 2.0, o.Width, o.Height);
        var (x0, y0, x1, y1) = p.GetBoundingBox();
        return (x0, y0, x1 - x0, y1 - y0);
    }

    // ── Tool selection ────────────────────────────────────────────────────────

    // Callback invoked with world (x0,y0,x1,y1) when a zoom-box is completed; set by SchematicCanvas.
    public Action<double, double, double, double>? ZoomToRectCallback { get; set; }

    /// <summary>Current canvas zoom level. Set by SchematicCanvas; used for gripper hit-test sizing.</summary>
    public double CanvasZoom { get; set; } = 1.0;

    /// <summary>
    /// The pan/zoom this session's canvas was last left at, or null before it has ever been shown.
    /// Held here rather than on the canvas for the reason <c>LayoutEditorViewModel.LastViewport</c>
    /// records: a canvas does not outlive a re-realise of its view (a split, a tear-off, a dock
    /// rebuild), and a fresh canvas that fits on bind silently throws away the zoom the user chose.
    /// </summary>
    internal (double PanX, double PanY, double Zoom)? LastViewport { get; set; }

    /// <summary>
    /// Returns the world rectangle the canvas is currently showing, or null when there is no live
    /// canvas (headless, or not yet laid out). Set by SchematicCanvas; read by Paste so a pasted
    /// fragment lands where the user is looking (see <see cref="SchematicPasteGeometry"/>).
    /// </summary>
    public Func<SchematicPasteGeometry.ViewRect?>? ViewportProvider { get; set; }

    /// <summary>
    /// True when the user is performing an action that Escape should cancel:
    /// any non-Select tool is active, or a drag / rubber-band / segment-drag /
    /// inline text edit is in progress inside Select mode.
    /// False means the user is idle in Select mode — Escape should deselect.
    /// </summary>
    public bool HasActiveOperation =>
        ActiveTool != Tool.Select
        || IsInlineEditing
        || _isDragging
        || _isRubberBanding
        || _isSegmentDrag
        || _isObjResizing
        || _pendingPaste is not null;

    [RelayCommand]
    public void SetSelectTool()
    {
        bool wasPlacing = ActiveTool == Tool.Place;
        ActiveTool = Tool.Select;
        CancelCurrentOp();
        // Disarm after ActiveTool is already Select so OnSvcPropertyChanged sees a non-Place
        // tool and does not re-enter. Disarm() is a no-op when Pending is already null.
        if (wasPlacing) _placementService?.Disarm();
    }
    [RelayCommand]
    public void SetPanTool()     { ActiveTool = Tool.Pan;     CancelCurrentOp(); }
    [RelayCommand]
    public void SetWireTool()    { ActiveTool = Tool.Wire;    CancelCurrentOp(); }
    [RelayCommand]
    public void SetZoomBoxTool() { ActiveTool = Tool.ZoomBox; CancelCurrentOp(); }
    [RelayCommand]
    public void SetTextTool()    { ActiveTool = Tool.Text;    CancelCurrentOp(); }
    [RelayCommand]
    public void SetRectangleTool() { ActiveTool = Tool.Rectangle; CancelCurrentOp(); }

    /// <summary>
    /// Enters Move-Labels mode.
    /// If components are selected, waits for the first click to set the reference point.
    /// Otherwise, waits for the user to click a component first.
    /// </summary>
    public void BeginMoveLabels()
    {
        // Snapshot current selection before CancelCurrentOp() clears it.
        var selected = Selection.GetSelectedComponentIds(EditModel)
            .Select(id => EditModel.FindComponent(id))
            .OfType<EditableComponent>().ToList();

        ActiveTool = Tool.MoveLabels;
        CancelCurrentOp();

        if (selected.Count > 0)
        {
            _moveLabelComps = selected;
            _moveLabelPhase = MoveLabelPhase.WaitFirstClick;
            _messageSink?.Info("Click to start moving labels, Esc to cancel");
        }
        else
        {
            _moveLabelComps = [];
            _moveLabelPhase = MoveLabelPhase.Picking;
            _messageSink?.Info("Select component label to move");
        }
    }

    /// <summary>
    /// Resets all label offsets to (0,0) for every selected component.
    /// Undoable via the MoveLabelsCommand with "Reset Label Position" description.
    /// </summary>
    public void ResetLabelOffsets()
    {
        var targets = Selection.GetSelectedComponentIds(EditModel)
            .Select(id => EditModel.FindComponent(id))
            .OfType<EditableComponent>()
            .Where(c => c.LabelOffsets.Any(o => o.DX != 0 || o.DY != 0))
            .ToList();

        if (targets.Count == 0) return;

        int LabelCount(EditableComponent c) => 2 + c.LabelParameters().Count() + (c.HasVendorValueRow ? 1 : 0);

        var snaps = targets.Select(c =>
        {
            int n = LabelCount(c);
            var oldOffsets = new List<(double DX, double DY)>(c.LabelOffsets);
            while (oldOffsets.Count < n) oldOffsets.Add(SchematicComponent.LabelOffsetAt(oldOffsets, n));
            var newOffsets = Enumerable.Repeat((0.0, 0.0), n).ToList();
            return new MoveLabelSnapshot(c, oldOffsets, newOffsets);
        });

        Execute(new MoveLabelsCommand(EditModel, snaps, "Reset Label Position"));
    }

    /// <summary>
    /// Arms a click-to-place of a built-in symbol — the Pin / Term / GND toolbar buttons and their
    /// P / T / G shortcuts.
    ///
    /// <para>Clears the selection, because arming and having a selection are two claims on the same
    /// keys and the selection wins every one of them (owner report, 2026-09-07). R and M route to
    /// <see cref="RotateSelection"/>/<see cref="MirrorSelection"/>, and those act on the ARMED ghost
    /// only when nothing is selected — so arming a pin over a selected resistor and pressing R
    /// silently rotated the resistor instead of the ghost. Delete is worse: it would have deleted the
    /// selection outright. Nothing about a placement about to happen refers to what was selected
    /// before it, so the selection has no work left to do here.</para>
    /// </summary>
    public void BeginPlacement(SymbolKind symbol)
    {
        _placementSymbol  = symbol;
        _placementRot     = SymbolRotation.R0;
        _placementMirrorX = false;
        ActiveTool = Tool.Place;
        Selection.Clear();
        CancelCurrentOp();
    }

    /// <summary>
    /// Arms a click-to-place of an ordinary workspace CELL, given its absolute folder — what
    /// <c>Design ▸ Place Cell Instance…</c> does after the picker closes. The click that follows takes
    /// the same <see cref="CommitCellPlacementAsync"/> path a drag from the Project Tree does.
    ///
    /// <para>Routed through the app-level <see cref="PlacementService"/> rather than set here, so the
    /// palette's armed tile clears and Escape disarms exactly as they do for any other placement —
    /// there is one armed state in the application and this is not a second one. Returns false when
    /// there is no service to arm (a document opened outside a workspace shell), and says so rather
    /// than leaving the user clicking a canvas that will never place anything.</para>
    /// </summary>
    public void BeginCellPlacement(string cellAbsDir)
    {
        if (string.IsNullOrWhiteSpace(cellAbsDir)) return;
        if (_placementService is null)
        {
            _messageSink?.Warning("This schematic is not open in a workspace, so a cell cannot be armed for placement.");
            return;
        }
        _placementService.ArmCell(cellAbsDir);
    }

    /// <summary>The symbol currently being placed (valid only when ActiveTool == Tool.Place).</summary>
    public SymbolKind PlacementSymbol => _placementSymbol;

    /// <summary>Port count for the component being placed (valid when ActiveTool == Tool.Place).</summary>
    public int PlacementPortCount => _placementPortCount;

    /// <summary>
    /// Subscribes to app-level placement service. Called by WorkspaceViewModel after doc creation.
    /// When Pending becomes non-null, arms this canvas's placement mode.
    /// When Pending becomes null, cancels placement if active.
    /// </summary>
    public void SetPlacementService(PlacementService? svc)
    {
        if (_placementService is not null)
            _placementService.PropertyChanged -= OnSvcPropertyChanged;
        _placementService = svc;
        if (_placementService is not null)
            _placementService.PropertyChanged += OnSvcPropertyChanged;
    }

    private void OnSvcPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlacementService.Pending)) return;

        var p = _placementService?.Pending;

        if (p is null)
        {
            if (ActiveTool == Tool.Place) SetSelectTool();
            return;
        }

        bool kindChanged = _placementSymbol != p.Kind
                        || _placementPortCount != p.PortCount
                        || ActiveTool != Tool.Place;

        _placementSymbol    = p.Kind;
        _placementPortCount = p.PortCount;
        _placementRot       = p.Rotation;
        _placementMirrorX   = p.MirrorX;

        if (kindChanged)
        {
            // New kind or not yet in Place mode: full activation (ghost appears on first mouse move).
            ActiveTool = Tool.Place;
            CancelCurrentOp();
        }
        else
        {
            // Same kind, rotated or mirrored: update existing ghost in-place.
            if (Overlay.Ghost is { } g)
                Overlay = Overlay with { Ghost = g with { Rotation = p.Rotation, MirrorX = p.MirrorX } };
        }
    }

    // ── Keyboard ──────────────────────────────────────────────────────────────

    /// <summary>Returns true if the key was consumed; false means the event should continue routing.</summary>
    public bool OnKeyDown(Key key, KeyModifiers modifiers)
    {
        bool ctrl = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;

        // Typing a text owns the keyboard: Escape abandons it, Enter places it, Shift+Enter starts a new
        // line, Backspace edits it, and nothing else may act as a shortcut — characters arrive through OnTextInput.
        if (_isTypingText)
        {
            if (key == Key.Escape)                     { _textBuffer = ""; SetSelectTool(); }
            else if (key is Key.Enter or Key.Return && modifiers.HasFlag(KeyModifiers.Shift)) { _textBuffer += "\n"; RebuildOverlay(); }
            else if (key is Key.Enter or Key.Return)   CommitText();
            else if (key == Key.Back && _textBuffer.Length > 0) { _textBuffer = _textBuffer[..^1]; RebuildOverlay(); }
            return true;
        }

        switch (key)
        {
            case Key.Escape:
                if (HasActiveOperation) SetSelectTool();
                else Selection.Clear();
                return true;
            // A2: Enter finishes the in-progress wire (KEEP what's drawn) and returns to Select.
            case Key.Return:
                if (ActiveTool == Tool.Wire) { FinishWire(); ActiveTool = Tool.Select; }
                return true;
            case Key.S when !ctrl: SetSelectTool(); return true;
            case Key.W when !ctrl: SetWireTool();   return true;
            case Key.Z when !ctrl: SetZoomBoxTool(); return true;
            case Key.F5: BeginMoveLabels(); return true;
            case Key.Delete: case Key.Back: DeleteSelection(); return true;
            case Key.R when !modifiers.HasFlag(KeyModifiers.Shift):
                if (ActiveTool == Tool.Place && _placementService?.Pending is not null)
                    _placementService.Rotate(false);
                else
                    RotateSelection(clockwise: false);
                return true;
            case Key.R when modifiers.HasFlag(KeyModifiers.Shift):
                if (ActiveTool == Tool.Place && _placementService?.Pending is not null)
                    _placementService.Rotate(true);
                else
                    RotateSelection(clockwise: true);
                return true;
            case Key.M when !ctrl:
                if (ActiveTool == Tool.Place && _placementService?.Pending is not null)
                    _placementService.Mirror(horizontal: !modifiers.HasFlag(KeyModifiers.Shift));
                else
                    MirrorSelection(horizontal: !modifiers.HasFlag(KeyModifiers.Shift));
                return true;
            case Key.A when ctrl: SelectAll(); return true;
            case Key.Up:    NudgeSelection(0,  -GridStep(modifiers)); return true;
            case Key.Down:  NudgeSelection(0,   GridStep(modifiers)); return true;
            case Key.Left:  NudgeSelection(-GridStep(modifiers), 0);  return true;
            case Key.Right: NudgeSelection( GridStep(modifiers), 0);  return true;
            default: return false;
        }
    }

    private double GridStep(KeyModifiers m) =>
        EditModel.GridSize * (m.HasFlag(KeyModifiers.Shift) ? 5 : 1);

    // ── Pointer events ────────────────────────────────────────────────────────

    public void OnPointerPressed(double worldX, double worldY, KeyModifiers modifiers,
                                 double screenX = 0, double screenY = 0)
    {
        if (_pendingPaste is not null) { PlacePasteGhost(worldX, worldY); return; }
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);
        switch (ActiveTool)
        {
            case Tool.Select:     HandleSelectPress(worldX, worldY, shift, screenX, screenY,
                                                    modifiers.HasFlag(KeyModifiers.Alt)); break;
            case Tool.Wire:       HandleWirePress(worldX, worldY);       break;
            case Tool.Place:      HandlePlacePress(worldX, worldY);      break;
            case Tool.ZoomBox:    HandleZoomBoxPress(worldX, worldY);    break;
            case Tool.MoveLabels: HandleMoveLabelPress(worldX, worldY, modifiers); break;
            case Tool.Text:       HandleTextPress(worldX, worldY);       break;
            case Tool.Rectangle:  _rectStart = (SnapBySnapMode(worldX), SnapBySnapMode(worldY)); break;
        }
    }

    // ── Rectangle tool ────────────────────────────────────────────────────────

    /// <summary>The rectangle a drag from the pressed corner to (<paramref name="wx"/>, <paramref name="wy"/>) makes:
    /// dashed, unfilled, in the theme's line colour — a box drawn round a group of parts — with both corners snapped as
    /// a text anchor is. Null before a press, and for a drag too small to see.</summary>
    private EditablePrimitive? DraggedRectangle(double wx, double wy)
    {
        if (_rectStart is not { } a) return null;
        double bx = SnapBySnapMode(wx), by = SnapBySnapMode(wy);
        if (Math.Abs(bx - a.X) < 1e-9 || Math.Abs(by - a.Y) < 1e-9) return null;
        return new EditablePrimitive
        {
            Shape = PrimitiveShape.Rect, Dashed = true, LineWidth = 3f,
            X = (a.X + bx) / 2, Y = (a.Y + by) / 2, Width = Math.Abs(bx - a.X), Height = Math.Abs(by - a.Y),
        };
    }

    /// <summary>Places the dragged rectangle (one undoable step) and stays in the tool for the next one, as Text does.</summary>
    private void HandleRectangleRelease(double wx, double wy)
    {
        var rect = DraggedRectangle(wx, wy);
        _rectStart = null;
        Overlay = Overlay with { ShapePreview = null };
        if (rect is not null) Execute(new PlaceCanvasObjectCommand(EditModel, rect));
    }

    // ── Text tool ─────────────────────────────────────────────────────────────

    /// <summary>A click sets where the text starts — its top-left anchor, snapped as a label is — and
    /// starts typing there. The symbol editor's Text tool, gesture for gesture.</summary>
    private void HandleTextPress(double wx, double wy)
    {
        // A click elsewhere while typing places what was typed — only Escape abandons it. The second
        // click used to start a fresh text over the first and the typed one vanished (designer report,
        // 2026-10-20).
        if (_isTypingText) CommitText();
        _isTypingText = true;
        _textAnchorX  = SnapBySnapMode(wx);
        _textAnchorY  = SnapBySnapMode(wy);
        _textBuffer   = "";
        RebuildOverlay();
    }

    private double SnapBySnapMode(double v)
    {
        double grid = SnapMode switch
        {
            SnapMode.ConnectionGrid => EditModel.GridSize,        // P
            SnapMode.FineGrid       => EditModel.AuthorGridSize,  // p
            _                       => 0,
        };
        return grid > 0 ? Math.Round(v / grid) * grid : v;
    }

    /// <summary>Characters typed into the canvas while the Text tool is typing.</summary>
    public void OnTextInput(string text)
    {
        if (!_isTypingText || string.IsNullOrEmpty(text)) return;
        // Backspace/Enter arrive here as control characters on some platforms and would draw as tofu;
        // they are handled in OnKeyDown, so only printable text is kept.
        string printable = new string(text.Where(c => !char.IsControl(c)).ToArray());
        if (printable.Length == 0) return;
        _textBuffer += printable;
        RebuildOverlay();
    }

    /// <summary>Places what was typed (one undoable step) and stays in the Text tool for the next one.
    /// Nothing typed places nothing.</summary>
    private void CommitText()
    {
        if (!string.IsNullOrWhiteSpace(_textBuffer))
            Execute(new PlaceCanvasObjectCommand(EditModel, new EditableText
            {
                Text     = _textBuffer.TrimEnd('\n'),
                X        = _textAnchorX,
                Y        = _textAnchorY,
                FontSize = EditableText.DefaultFontSize,
                Align    = SymbolTextAlign.Left,
                VAlign   = SymbolTextVAlign.Top,
            }));
        _isTypingText = false;
        _textBuffer   = "";
        RebuildOverlay();
    }

    /// <summary>The inline editor is on a canvas text, the one inline edit that holds several lines.</summary>
    public bool IsCanvasTextInlineEditing => _inlineEditKind == InlineEditKind.CanvasText;

    /// <summary>Double-click on a text: open the inline editor on its content, at its box's top-left.</summary>
    public void BeginCanvasTextEdit(string textId, double screenX, double screenY)
    {
        if (EditModel.FindCanvasObject(textId) is not EditableText txt) return;
        Selection.SelectOne(txt.Id);
        InlineEditIncludesName = false; InlineEditSelStart = 0; InlineEditSelLength = -1;
        SetInlineEdit(InlineEditKind.CanvasText, txt.Id, txt.Text, screenX, screenY);
    }

    public void OnPointerMoved(double worldX, double worldY, bool leftDown,
                               double screenX = 0, double screenY = 0,
                               KeyModifiers modifiers = default)
    {
        if (_pendingPaste is not null) { MovePasteGhost(worldX, worldY); return; }
        switch (ActiveTool)
        {
            case Tool.Select:     if (leftDown) HandleSelectDrag(worldX, worldY, modifiers); break;
            case Tool.Wire:       HandleWireMove(worldX, worldY);       break;
            case Tool.Place:      HandlePlaceMove(worldX, worldY);      break;
            case Tool.ZoomBox:    if (leftDown) HandleZoomBoxMove(worldX, worldY); break;
            case Tool.MoveLabels: HandleMoveLabelMove(worldX, worldY, modifiers); break;
            case Tool.Rectangle:
                if (leftDown) Overlay = Overlay with { ShapePreview = DraggedRectangle(worldX, worldY)?.ToShape() };
                break;
        }
    }

    /// <summary>brief-paa-5 R-paa5-5 — the hover text of the pin under (<paramref name="worldX"/>, <paramref name="worldY"/>) within
    /// <paramref name="tolerance"/> world units: an Elements-mode Phased Antenna Array's element, row, column and position. Null elsewhere.</summary>
    public string? PinHoverText(double worldX, double worldY, double tolerance)
    {
        foreach (var comp in EditModel.Components)
        {
            if (comp.Symbol != SymbolKind.PhasedArray) continue;
            int pins = comp.PortCount;
            for (int i = 0; i < pins; i++)
            {
                var (px, py) = comp.GetPortWorldCoord(i);
                if (Math.Abs(px - worldX) <= tolerance && Math.Abs(py - worldY) <= tolerance)
                    return comp.PhasedArrayPinHover(i);
            }
        }
        return null;
    }

    public void OnPointerReleased(double worldX, double worldY, KeyModifiers modifiers = default)
    {
        if      (ActiveTool == Tool.Select)    HandleSelectRelease(worldX, worldY, modifiers);
        else if (ActiveTool == Tool.ZoomBox)   HandleZoomBoxRelease(worldX, worldY);
        else if (ActiveTool == Tool.Rectangle) HandleRectangleRelease(worldX, worldY);
    }

    // ── Select tool ───────────────────────────────────────────────────────────

    /// <summary>Begins a picture scale drag when (wx,wy) is on one of the selected picture's 8 handles
    /// — the layout editor's <c>TryBeginScaleDrag</c>: the anchor is the opposite handle, or the centre
    /// when <paramref name="anchorAtCenter"/> (Alt); a locked picture shows its handles but never scales.</summary>
    private bool TryBeginPictureScale(double wx, double wy, bool anchorAtCenter)
    {
        if (Overlay.CanvasObjectScaleBox is not { } box) return false;
        var handles = SchematicScaleHandles.Build(box.X, box.Y, box.W, box.H);
        double tol  = SchematicRenderer.ScaleHandleSizePixels / Math.Max(CanvasZoom, 1e-6);
        if (SchematicScaleHandles.HitTest(handles, wx, wy, tol) is not { } h) return false;

        var selObjs = Selection.GetSelectedCanvasObjectIds(EditModel);
        if (selObjs.Count != 1 || EditModel.FindCanvasObject(selObjs.First()) is not { } bm || !IsResizable(bm)) return false;
        if (bm.IsLocked || bm.Width < 1e-9 || bm.Height < 1e-9) return false;

        _isObjResizing  = true;
        _resizeObjId    = bm.Id;
        _resizeObjOrigX = bm.X;
        _resizeObjOrigY = bm.Y;
        _resizeObjOrigW = bm.Width;
        _resizeObjOrigH = bm.Height;
        _resizeHandle   = h;
        if (anchorAtCenter) (_resizeAnchorX, _resizeAnchorY) = (bm.X, bm.Y);
        else
        {
            var opposite = SchematicScaleHandles.Opposite(handles, h);
            (_resizeAnchorX, _resizeAnchorY) = (opposite.X, opposite.Y);
        }
        RebuildOverlay();
        return true;
    }

    private void HandleSelectPress(double wx, double wy, bool shift, double sx, double sy, bool alt = false)
    {
        if (RenderModel is null || SpatialIndex is null) return;

        // A selected picture's scale handles come FIRST — they sit on and just outside its edge.
        if (!shift && TryBeginPictureScale(wx, wy, alt)) return;

        // A net label drags (R-dfr22-2-5): its text sits over its wire, so it is tested before the wire.
        if (!shift && TryBeginNetLabelDrag(wx, wy)) return;

        // Cyclic click-through: build the top→bottom stack (labels excluded — B9) and pick the next
        // object under the cursor when the current single selection is already in the stack; otherwise
        // the topmost. Shift acts on the topmost only (no cycling).
        var stack = SchematicHitTest.TestStack(EditModel, RenderModel, SpatialIndex, wx, wy,
                                               includeLabels: false, zoom: CanvasZoom);
        var hit   = PickClickThrough(stack, shift);

        // A press on a wire that is ALREADY part of a multi-object selection moves the whole
        // selection — it must not collapse it to one segment. Collapsing was the bug behind
        // "the pasted objects are stuck and only move horizontally": the press landed on a pasted
        // wire, the selection died, and what remained was a per-segment drag, which by construction
        // moves only perpendicular to its own segment. Segment editing (B1) still owns the click
        // when that wire is the only thing selected, or when the click starts a fresh selection.
        bool pressOnMultiSelection =
            !shift && hit.Kind != SchematicHitTest.HitKind.None &&
            Selection.Count > 1 && Selection.IsSelected(hit.Id);

        // B1: Per-segment click — selects just that segment (not the whole wire).
        if (hit.Kind == SchematicHitTest.HitKind.WireSegment && !pressOnMultiSelection)
        {
            // A segment something joins between its vertices (a T, a pin, a dot) selects only the
            // stretch between the junctions either side of the click, so Delete takes that stretch and
            // the rest of the wire keeps every connection it had (designer feedback round 11).
            var span = EditModel.FindWire(hit.Id) is { } spanWire
                ? WireGeometry.SpanAround(EditModel, spanWire, hit.SubIndex, wx, wy)
                : null;
            if (shift)
                Selection.ToggleSegment(hit.Id, hit.SubIndex, span);
            else
                Selection.SelectOneSegment(hit.Id, hit.SubIndex, span);
            // SelectOneSegment/ToggleSegment fires Changed → RebuildOverlay.

            var wire = EditModel.FindWire(hit.Id);
            if (wire is not null && wire.Points.Count >= 2)
            {
                _segmentDragWireId       = hit.Id;
                _segmentDragSegmentIndex = hit.SubIndex;
                _segmentDragStartPoints  = wire.Points.ToList();
                bool dragIsVertical = IsSegmentHorizontal(
                    wire.Points[hit.SubIndex], wire.Points[hit.SubIndex + 1]);   // horizontal seg → vertical drag
                _segmentDragStartPinned  = hit.SubIndex == 0
                    && ShouldPinDraggedEndpoint(wire, 0, dragIsVertical);
                _segmentDragEndPinned    = hit.SubIndex == wire.Points.Count - 2
                    && ShouldPinDraggedEndpoint(wire, wire.Points.Count - 1, dragIsVertical);
                // Clamp the slide so a connected endpoint can't run off the end of its wire.
                (_segSlideMin, _segSlideMax) = ComputeSlideClamp(
                    wire, hit.SubIndex, dragIsVertical, _segmentDragStartPinned, _segmentDragEndPinned);
                // Slide-vs-bow (Option 2): record, for each PINNED outer endpoint, the extent of a
                // collinear parallel wire it could slide along when that endpoint is a port. Resolved
                // per-frame in HandleSegmentDragLive (slide toward the wire, bow away).
                _segStartSlideExtent = _segmentDragStartPinned
                    ? TrySlideablePortExtent(wire.Points[0].X, wire.Points[0].Y, dragIsVertical)
                    : null;
                _segEndSlideExtent = _segmentDragEndPinned
                    ? TrySlideablePortExtent(wire.Points[^1].X, wire.Points[^1].Y, dragIsVertical)
                    : null;
                // Wires connected ON the dragged segment must follow it (§5.1) so their connection
                // never breaks — detect now, against the original geometry. A segment vertex that is
                // a pinned outer endpoint is held fixed (does not move), so followers there are
                // excluded; every other vertex (and the interior) moves with the segment.
                bool aMoves = !(hit.SubIndex == 0 && _segmentDragStartPinned);
                bool bMoves = !(hit.SubIndex == wire.Points.Count - 2 && _segmentDragEndPinned);
                var segA = _segmentDragStartPoints[hit.SubIndex];
                var segB = _segmentDragStartPoints[hit.SubIndex + 1];
                _segmentDragStems = FindStemsOnSegment(hit.Id, segA, segB, aMoves, bMoves);
                // User crossing-dots on this segment ride along so the cross stays connected.
                _segmentDragCrossDots = FindDotsOnSegment(segA, segB);
                // Stationary pins on the dragged segment's interior: if the drag moves the segment
                // off them, an auto-wire stub forms to keep each one connected (Case 2 analogue).
                _segmentDragInteriorPorts = FindPortsOnSegmentInterior(segA, segB);
                _isDragging      = false;
                _dragStartWorldX = wx;
                _dragStartWorldY = wy;
            }
            return;
        }

        // Any non-segment hit clears the segment selection and drag state.
        Selection.ClearSegmentsSilent();
        ClearSegmentDragState();

        if (hit.Kind == SchematicHitTest.HitKind.None)
        {
            if (!shift) Selection.Clear();
            _isRubberBanding = true;
            _rbStartX = wx; _rbStartY = wy;
        }
        else
        {
            if (shift)
                Selection.Toggle(hit.Id);
            else if (!Selection.IsSelected(hit.Id))
                Selection.SelectOne(hit.Id);

            _isDragging      = false;
            _dragStartWorldX = wx;
            _dragStartWorldY = wy;
            SnapshotDragStartPositions();
        }
    }

    /// <summary>
    /// Chooses the click target from the top→bottom stack. Non-shift: if exactly one object (or one
    /// segment) is currently selected AND it is in the stack, return the next entry (cyclic); otherwise
    /// the topmost. Shift: always the topmost (toggle semantics are applied by the caller). Empty stack
    /// → a None hit (caller starts a rubber-band).
    /// </summary>
    internal SchematicHitTest.HitResult PickClickThrough(
        IReadOnlyList<SchematicHitTest.HitResult> stack, bool shift)
    {
        if (stack.Count == 0) return new SchematicHitTest.HitResult(SchematicHitTest.HitKind.None, "");
        if (shift)            return stack[0];

        int cur = CurrentSelectionIndexInStack(stack);
        return cur >= 0 ? stack[(cur + 1) % stack.Count] : stack[0];
    }

    /// <summary>
    /// Index in the stack of the single currently-selected object/segment, or -1 if the selection is
    /// empty, multiple, or not present in the stack. A whole-object selection matches any non-segment
    /// stack entry with the same Id (Component / CanvasObject / Dot / NetLabel / whole-wire endpoint);
    /// a segment selection matches the WireSegment entry with the same wire Id + segment index.
    /// </summary>
    internal int CurrentSelectionIndexInStack(IReadOnlyList<SchematicHitTest.HitResult> stack)
    {
        int objCount = Selection.Ids.Count;
        var segs     = Selection.GetSelectedSegments(EditModel);
        if (objCount + segs.Count != 1) return -1;

        if (objCount == 1)
        {
            string id = Selection.Ids.First();
            for (int i = 0; i < stack.Count; i++)
            {
                if (stack[i].Kind == SchematicHitTest.HitKind.WireSegment) continue; // segment ≠ whole-object
                if (stack[i].Id == id) return i;
            }
        }
        else
        {
            var s = segs[0];
            for (int i = 0; i < stack.Count; i++)
                if (stack[i].Kind == SchematicHitTest.HitKind.WireSegment
                    && stack[i].Id == s.WireId && stack[i].SubIndex == s.SegmentIndex)
                    return i;
        }
        return -1;
    }

    private void HandleObjResizeDrag(double wx, double wy)
    {
        if (_resizeObjId is null) return;
        var obj = EditModel.FindCanvasObject(_resizeObjId);
        if (obj is null) return;
        bool picture = obj is EditableBitmap;

        // The layout editor's scale: a picture's corner is uniform, a side stretches its own axis, and the
        // anchor stays put — the centre is scaled about it like every other point of the picture. A rectangle's
        // corner stretches each axis on its own: a box drawn round some parts is reshaped, not zoomed.
        var (fx, fy) = SchematicScaleHandles.Factors(_resizeHandle, _resizeAnchorX, _resizeAnchorY, wx, wy, uniformCorner: picture);
        // Keep aspect: a side handle scales the other axis with its own, about the same anchor.
        if (picture && KeepPictureAspect && _resizeHandle.Kind == ScaleHandleKind.Side)
            fx = fy = _resizeHandle.Index is 1 or 3 ? fx : fy;
        obj.Width  = _resizeObjOrigW * fx;
        obj.Height = _resizeObjOrigH * fy;
        obj.X      = _resizeAnchorX + (_resizeObjOrigX - _resizeAnchorX) * fx;
        obj.Y      = _resizeAnchorY + (_resizeObjOrigY - _resizeAnchorY) * fy;

        UpdateDragOverlay();
    }

    private void HandleSelectDrag(double wx, double wy, KeyModifiers modifiers)
    {
        if (_labelDrag is not null)
        {
            NetLabelDragMove(wx, wy);
            return;
        }

        // B4: Segment drag takes priority — perpendicular-only live preview.
        if (_segmentDragWireId is not null && _segmentDragStartPoints is not null)
        {
            HandleSegmentDragLive(wx, wy);
            return;
        }

        // Canvas-object resize.
        if (_isObjResizing)
        {
            HandleObjResizeDrag(wx, wy);
            return;
        }

        if (_isRubberBanding)
        {
            Overlay = Overlay with
            {
                RubberBand = (Math.Min(_rbStartX, wx), Math.Min(_rbStartY, wy),
                              Math.Abs(wx - _rbStartX), Math.Abs(wy - _rbStartY)),
                RubberBandCrossing = wx < _rbStartX,
            };
            if (RenderModel is not null && SpatialIndex is not null)
            {
                var mode = wx < _rbStartX
                    ? SchematicHitTest.SelectMode.Crossing
                    : SchematicHitTest.SelectMode.Window;
                var hits = SchematicHitTest.TestRect(
                    EditModel, RenderModel, SpatialIndex,
                    _rbStartX, _rbStartY, wx, wy, mode);
                Selection.SetAllSilent(hits.Select(h => h.Id));
                Overlay = Overlay with
                {
                    SelectedComponentIds = Selection.GetSelectedComponentIds(EditModel).ToHashSet(),
                    SelectedWireIds      = Selection.GetSelectedWireIds(EditModel).ToHashSet(),
                    SelectedCanvasObjIds = Selection.GetSelectedCanvasObjectIds(EditModel).ToHashSet(),
                };
            }
            return;
        }

        bool hasDragState = (_dragStartCompPositions is not null && _dragStartCompPositions.Count > 0)
                         || (_dragWireInfo           is not null && _dragWireInfo.Count           > 0)
                         || (_dragStartObjPositions  is not null && _dragStartObjPositions.Count  > 0);
        if (!hasDragState || Selection.IsEmpty) return;

        double rawDx = wx - _dragStartWorldX;
        double rawDy = wy - _dragStartWorldY;
        const double threshold = 5.0;
        if (!_isDragging && Math.Sqrt(rawDx * rawDx + rawDy * rawDy) < threshold) return;
        _isDragging = true;

        // Shift: axis-lock to dominant direction. Components always stay on grid (no Ctrl bypass).
        var (dx, dy) = ApplyDragAxisLock(rawDx, rawDy, modifiers);
        // Clamp so a wire grabbed by its endpoint can't slide a body-tap off its end.
        (dx, dy) = ApplyWireSlideClamp(dx, dy);

        // R-dup-1: Alt turns this drag into a DUPLICATE. Read live, every tick, exactly like the
        // Shift lock above — a user commits to a drag first and decides it should have been a copy
        // second, and neither decision should require restarting the gesture.
        SetDuplicateDragArmed((modifiers & KeyModifiers.Alt) != 0, dx, dy);
        if (DuplicateDragArmed)
        {
            // The originals go back to EXACTLY where they started — not through the snap, which would
            // shift an off-grid object that the user never dragged anywhere. What follows the cursor
            // is the ghost built in UpdateDragOverlay; nothing in the model moves until release, and
            // then only by adding.
            RestoreDragStartPositions();
            UpdateDragOverlay();
            return;
        }

        // Move selected components
        if (_dragStartCompPositions is not null)
        {
            foreach (var (id, start) in _dragStartCompPositions)
            {
                var comp = EditModel.FindComponent(id);
                if (comp is not null)
                {
                    comp.X = EditModel.SnapToGrid(start.X + dx);
                    comp.Y = EditModel.SnapToGrid(start.Y + dy);
                }
            }
            // Live-update unselected wires connected to moved components
            UpdateConnectedWireEndpointsLive();
        }

        // Move selected wires (with endpoint pinning + orthogonal re-route)
        if (_dragWireInfo is not null)
        {
            foreach (var (id, info) in _dragWireInfo)
            {
                var wire = EditModel.FindWire(id);
                if (wire is not null) ApplyWireDragLive(wire, info, dx, dy);
            }
        }

        // Move selected canvas objects
        if (_dragStartObjPositions is not null)
        {
            foreach (var (id, start) in _dragStartObjPositions)
            {
                var obj = EditModel.FindCanvasObject(id);
                if (obj is not null)
                {
                    obj.MoveTo(EditModel.SnapToAuthorGrid(start.X + dx), EditModel.SnapToAuthorGrid(start.Y + dy));
                }
            }
        }

        // Fast path: update overlay position overrides only (O(k)).
        // No full BuildRenderModel() per tick — connectivity + index deferred to drag-end.
        UpdateDragOverlay();
    }

    private void HandleSelectRelease(double wx, double wy, KeyModifiers modifiers)
    {
        if (_labelDrag is not null)
        {
            NetLabelDragRelease(wx, wy);
            return;
        }

        if (_isRubberBanding)
        {
            FinishRubberBand(wx, wy);
            _isRubberBanding = false;
            Overlay = Overlay with { RubberBand = null };
            return;
        }

        // B4: Commit segment drag on release (B5: connectivity rebuild happens inside Execute).
        if (_segmentDragWireId is not null)
        {
            if (_isSegmentDrag)
                CommitSegmentDragAsCommand();
            // CommitSegmentDragAsCommand → Execute → NotifyChanged → RebuildRenderModel →
            // RebuildOverlay (with segment selection intact for step 2d).
            // For a non-drag release (just a click), we still need RebuildOverlay to show
            // the segment highlight — but if no drag happened, the model didn't change and
            // RebuildRenderModel was not called, so call RebuildOverlay explicitly.
            if (!_isSegmentDrag) RebuildOverlay();
            ClearSegmentDragState();
            return;
        }

        // Commit canvas-object resize.
        if (_isObjResizing)
        {
            CommitObjResize();
            return;
        }

        if (_isDragging)
        {
            if (DuplicateDragArmed) CommitDuplicateDrag();
            else CommitDragAsCommand(wx, wy, modifiers);
            // CommitDragAsCommand → Execute(MoveCommand) → NotifyChanged() → RebuildRenderModel()
            // which also calls RebuildOverlay() — so drag overrides are cleared by the full rebuild.
        }
        ClearDragState();
    }

    private void CommitObjResize()
    {
        _isObjResizing = false;
        var obj = EditModel.FindCanvasObject(_resizeObjId!);
        _resizeObjId = null;
        if (obj is null) { RebuildOverlay(); return; }

        bool changed = Math.Abs(obj.Width - _resizeObjOrigW) > 0.1 || Math.Abs(obj.Height - _resizeObjOrigH) > 0.1;
        if (changed)
        {
            // Restore obj to original so the command captures the correct before/after.
            double newX = obj.X, newY = obj.Y, newW = obj.Width, newH = obj.Height;
            obj.X = _resizeObjOrigX; obj.Y = _resizeObjOrigY;
            obj.Width = _resizeObjOrigW; obj.Height = _resizeObjOrigH;
            Execute(new Commands.Schematic.ResizeCanvasObjectCommand(EditModel, obj, newX, newY, newW, newH));
            // Execute → NotifyChanged → RebuildRenderModel → RebuildOverlay (clears override automatically).
        }
        else
        {
            RebuildOverlay();
        }
    }

    private void FinishRubberBand(double wx, double wy)
    {
        if (RenderModel is null || SpatialIndex is null) return;
        var mode = wx < _rbStartX
            ? SchematicHitTest.SelectMode.Crossing
            : SchematicHitTest.SelectMode.Window;
        var hits = SchematicHitTest.TestRect(
            EditModel, RenderModel, SpatialIndex,
            _rbStartX, _rbStartY, wx, wy, mode);
        Selection.SetAll(hits.Select(h => h.Id));
    }

    private void SnapshotDragStartPositions()
    {
        _dragStartCompPositions   = [];
        _dragWireInfo             = [];
        _dragStartObjPositions    = [];
        _dragUnselectedWirePoints = [];

        foreach (var id in Selection.Ids)
        {
            var comp = EditModel.FindComponent(id);
            if (comp is not null)
            {
                _dragStartCompPositions[id] = (comp.X, comp.Y);
                continue;
            }
            var wire = EditModel.FindWire(id);
            if (wire is not null)
            {
                _dragWireInfo[id] = new WireDragInfo
                {
                    StartPoints  = wire.Points.ToList(),
                    StartPinned  = wire.Points.Count > 0 && IsWireEndpointConnectedToUnselected(wire, 0),
                    EndPinned    = wire.Points.Count > 0 && IsWireEndpointConnectedToUnselected(wire, wire.Points.Count - 1),
                };
                continue;
            }
            var obj = EditModel.FindCanvasObject(id);
            if (obj is not null) _dragStartObjPositions[id] = (obj.X, obj.Y);
        }

        // A ground drawn straight onto a dragged part's pin, and on nothing else, moves with the
        // part — the same rule rotate follows (SchematicGroupTransform.GroundRidersOf). Left standing,
        // it grew an auto-wire back across the part's own body.
        // A net label drawn on one with no wire under it rides along the same way.
        _dragLabelRiders = [];
        if (_dragStartCompPositions.Count > 0)
        {
            var moving = _dragStartCompPositions.Keys.Select(EditModel.FindComponent).OfType<EditableComponent>().ToList();
            var movingWires = _dragWireInfo.Keys.ToHashSet(StringComparer.Ordinal);
            foreach (var (g, _, _) in SchematicGroupTransform.GroundRidersOf(EditModel, moving, movingWires))
                _dragStartCompPositions[g.Id] = (g.X, g.Y);
            foreach (var (l, owner, _) in SchematicGroupTransform.NetLabelRidersOf(EditModel, moving))
                _dragLabelRiders.Add((l, owner.Id));
        }

        // Snapshot original points of all UNSELECTED wires (needed to compute re-routes on undo)
        foreach (var wire in EditModel.Wires)
        {
            if (Selection.IsSelected(wire.Id)) continue;
            if (wire.Points.Count < 2) continue;
            _dragUnselectedWirePoints[wire.Id] = wire.Points.ToList();
        }

        // Snapshot pin geometry for ALL components — used by per-frame helpers to avoid per-frame
        // resolver calls (per the perf rule; unselected comps needed for IsPointHeldByStationaryPin).
        _dragPortDefs = new Dictionary<string, IReadOnlyList<(float, float, int)>>(EditModel.Components.Count);
        foreach (var comp in EditModel.Components)
            _dragPortDefs[comp.Id] = EditModel.PortDefsOf(comp);

        SnapshotStationaryTaps();

        // Layer 3: detect pin-on-pin contacts between selected component ports and unselected
        // component ports (no wire between them). These auto-form a wire if the drag separates them.
        _dragPinOnPinContacts = [];
        if (_dragStartCompPositions.Count > 0)
        {
            const double tol = SchematicEditModel.ConnectTolerance;
            foreach (var (selId, start) in _dragStartCompPositions)
            {
                var selComp = EditModel.FindComponent(selId);
                if (selComp is null) continue;
                // A probe leaving a pin it was resting on grows no wire back to it: it is coming
                // off on purpose. Same rule from the other side below, for a probe being left.
                if (ComponentTypeRegistry.DetachesFreely(selComp.Symbol)) continue;
                var selDefs = _dragPortDefs[selId];
                for (int pi = 0; pi < selDefs.Count; pi++)
                {
                    var selDef = selDefs[pi];
                    if (selComp.IsPortDetached(selDef.PortIndex)) continue;
                    var (wx, wy) = SchematicGeometry.LocalToWorld(
                        selDef.LocalX, selDef.LocalY,
                        start.X, start.Y, selComp.Rotation, selComp.MirrorX);

                    // Skip ports already on a wire — those are Case 1 (wire follows the port).
                    // Exception: if a stationary pin ALSO holds this point, the wire won't follow
                    // the moving port (stationary wins the shared point), so we still need to record
                    // the pin-on-pin contact to create the auto-wire on separation.
                    bool onWire = false;
                    foreach (var w in EditModel.Wires)
                    {
                        foreach (var pt in w.Points)
                            if (SchematicGeometry.CoincidentPoints(wx, wy, pt.X, pt.Y, tol)) { onWire = true; break; }
                        if (onWire) break;
                        for (int k = 0; k < w.Points.Count - 1 && !onWire; k++)
                            if (SchematicGeometry.PointOnSegmentInterior(
                                    wx, wy, w.Points[k].X, w.Points[k].Y, w.Points[k + 1].X, w.Points[k + 1].Y, tol))
                                onWire = true;
                    }
                    // True Case 1 (wire legitimately follows) only when the point is NOT also held
                    // by a stationary pin — if it is, the wire stays put and an auto-wire is needed.
                    if (onWire && !IsPointHeldByStationaryPin(wx, wy)) continue;

                    // Record coincidence with each unselected component port (pi = slot into selDefs)
                    foreach (var other in EditModel.Components)
                    {
                        if (IsDragMoving(other.Id)) continue;
                        if (ComponentTypeRegistry.DetachesFreely(other.Symbol)) continue;
                        var otherDefs = _dragPortDefs[other.Id];
                        for (int opi = 0; opi < otherDefs.Count; opi++)
                        {
                            var oDef = otherDefs[opi];
                            if (other.IsPortDetached(oDef.PortIndex)) continue;
                            var (ox, oy) = EditModel.PortWorldOf(other, oDef);
                            if (SchematicGeometry.CoincidentPoints(wx, wy, ox, oy, tol))
                                _dragPinOnPinContacts.Add(new PinOnPinContact(ox, oy, selId, pi));
                        }
                    }
                }
            }
        }

        // Whole-wire slide clamp: bound the shared drag delta so a stationary tap on any dragged
        // FREE wire's body never slides off the end (rubber-band invariant). Pinned wires re-route
        // instead of translating rigidly, so they're excluded. Intersect across all free wires.
        _wireSlideMinDx = double.NegativeInfinity; _wireSlideMaxDx = double.PositiveInfinity;
        _wireSlideMinDy = double.NegativeInfinity; _wireSlideMaxDy = double.PositiveInfinity;
        foreach (var (_, info) in _dragWireInfo)
        {
            if (info.StartPinned || info.EndPinned) continue;
            var (loDx, hiDx, loDy, hiDy) = ComputeWireSlideClamp(info.StartPoints);
            _wireSlideMinDx = Math.Max(_wireSlideMinDx, loDx);
            _wireSlideMaxDx = Math.Min(_wireSlideMaxDx, hiDx);
            _wireSlideMinDy = Math.Max(_wireSlideMinDy, loDy);
            _wireSlideMaxDy = Math.Min(_wireSlideMaxDy, hiDy);
        }
    }

    /// <summary>
    /// Returns true if wire.Points[ptIdx] is connected to something not in the current selection.
    /// </summary>
    /// <summary>
    /// Whether a dragged segment's endpoint must be PINNED (held fixed + jogged) to preserve its
    /// connection, given the perpendicular drag axis (<paramref name="dragIsVertical"/>). A port or
    /// a coincident wire vertex is a fixed point → always pins. A connection to a wire BODY pins
    /// only when that body is perpendicular to the drag (the endpoint would move OFF it); when the
    /// body is PARALLEL to the drag the endpoint simply slides along it and stays connected, so it
    /// is NOT pinned — this prevents bogus jog segments running along (and re-junctioning) that
    /// wire. Example: a horizontal wire joining two vertical wires slides down them as one piece.
    /// </summary>
    private bool ShouldPinDraggedEndpoint(EditableWire wire, int ptIdx, bool dragIsVertical)
    {
        const double tol = 8.0;
        if ((uint)ptIdx >= (uint)wire.Points.Count) return false;
        var (wx, wy) = wire.Points[ptIdx];

        foreach (var comp in EditModel.Components)
        {
            if (Selection.IsSelected(comp.Id)) continue;
            foreach (var def in EditModel.PortDefsOf(comp))
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (px, py) = EditModel.PortWorldOf(comp, def);
                if (SchematicGeometry.CoincidentPoints(wx, wy, px, py, tol)) return true;   // port → pin
            }
        }
        foreach (var other in EditModel.Wires)
        {
            if (other.Id == wire.Id || Selection.IsSelected(other.Id)) continue;
            var pts = other.Points;
            for (int k = 0; k < pts.Count; k++)
            {
                if (!SchematicGeometry.CoincidentPoints(wx, wy, pts[k].X, pts[k].Y, tol)) continue;
                // The other wire's free END whose last segment runs along the drag: that wire simply
                // stretches with the endpoint (FindStemsOnSegment follows it, RouteStem keeps its
                // bends), exactly as an interior neighbour of the same polyline would. Pinning it here
                // drew a jog back onto that wire and left it standing where the segment used to meet it
                // — over a part's body, when an imported schematic routes a pin's lead through it.
                bool isEnd = pts.Count >= 2 && (k == 0 || k == pts.Count - 1);
                if (isEnd)
                {
                    var adj = k == 0 ? pts[1] : pts[^2];
                    bool adjVertical = Math.Abs(adj.X - pts[k].X) < Math.Abs(adj.Y - pts[k].Y);
                    if (adjVertical == dragIsVertical) continue;   // ∥ drag → that wire stretches
                }
                return true;   // interior vertex, or an end that would be dragged sideways → pin
            }
            for (int k = 0; k < pts.Count - 1; k++)
                if (SchematicGeometry.PointOnSegmentInterior(
                        wx, wy, pts[k].X, pts[k].Y, pts[k + 1].X, pts[k + 1].Y, tol))
                {
                    bool bodyVertical = Math.Abs(pts[k + 1].X - pts[k].X) < Math.Abs(pts[k + 1].Y - pts[k].Y);
                    if (bodyVertical != dragIsVertical) return true;   // body ⊥ drag → pin (would move off)
                    // body ∥ drag → endpoint slides along it; keep checking other connections
                }
        }
        return false;
    }

    /// <summary>
    /// Allowed range for the perpendicular drag delta so that any endpoint sliding along a parallel
    /// wire stays within that wire's extent — i.e. it stops at the wire's end instead of sliding off
    /// and disconnecting. Only non-pinned outer endpoints slide; ranges from all of them (and all
    /// the wires each touches) are intersected, so the drag stops at the SHORTER wire's end. Returns
    /// (-∞,+∞) when nothing slides.
    /// </summary>
    private (double Min, double Max) ComputeSlideClamp(
        EditableWire wire, int segIdx, bool dragIsVertical, bool startPinned, bool endPinned)
    {
        const double tol = 8.0;
        int n = wire.Points.Count;
        double min = double.NegativeInfinity, max = double.PositiveInfinity;

        void ConstrainEndpoint(int ptIdx)
        {
            var (ex, ey) = wire.Points[ptIdx];
            foreach (var other in EditModel.Wires)
            {
                if (other.Id == wire.Id || Selection.IsSelected(other.Id)) continue;
                var pts = other.Points;
                for (int k = 0; k < pts.Count - 1; k++)
                {
                    if (!SchematicGeometry.PointOnSegmentInterior(
                            ex, ey, pts[k].X, pts[k].Y, pts[k + 1].X, pts[k + 1].Y, tol)) continue;
                    bool bodyVertical = Math.Abs(pts[k + 1].X - pts[k].X) < Math.Abs(pts[k + 1].Y - pts[k].Y);
                    if (bodyVertical != dragIsVertical) continue;   // perpendicular body pins, doesn't slide
                    // Parallel body: keep the endpoint between the body's ends along the drag axis.
                    double lo = dragIsVertical ? Math.Min(pts[k].Y, pts[k + 1].Y) : Math.Min(pts[k].X, pts[k + 1].X);
                    double hi = dragIsVertical ? Math.Max(pts[k].Y, pts[k + 1].Y) : Math.Max(pts[k].X, pts[k + 1].X);
                    double e  = dragIsVertical ? ey : ex;
                    min = Math.Max(min, lo - e);
                    max = Math.Min(max, hi - e);
                }
            }
        }

        if (segIdx == 0 && !startPinned)         ConstrainEndpoint(0);
        if (segIdx == n - 2 && !endPinned)       ConstrainEndpoint(n - 1);
        return (min, max);
    }

    /// <summary>
    /// If (wx,wy) is a stationary component/cell PORT that also lies on a wire whose body runs
    /// PARALLEL to the drag axis, returns that wire's extent along the drag axis (union over all such
    /// wires). This is the configuration where a dragged segment's port endpoint can slide along the
    /// wire into a clean T instead of bowing into an overlapping L. Endpoint-inclusive: a wire that
    /// merely ends at the port still offers a one-sided slide into its body. Returns null when the
    /// point is not a port, or no parallel wire passes through it.
    /// </summary>
    private (double Lo, double Hi)? TrySlideablePortExtent(double wx, double wy, bool dragIsVertical)
    {
        const double tol = 8.0;
        if (!JointCoincidesWithPort(wx, wy)) return null;

        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        bool found = false;
        foreach (var other in EditModel.Wires)
        {
            if (other.Id == _segmentDragWireId) continue;
            var pts = other.Points;
            for (int k = 0; k < pts.Count - 1; k++)
            {
                bool segVertical = Math.Abs(pts[k + 1].X - pts[k].X) < Math.Abs(pts[k + 1].Y - pts[k].Y);
                if (segVertical != dragIsVertical) continue;                 // need a body parallel to the drag
                if (!SchematicGeometry.PointOnSegment(
                        wx, wy, pts[k].X, pts[k].Y, pts[k + 1].X, pts[k + 1].Y, tol)) continue;
                double slo = dragIsVertical ? Math.Min(pts[k].Y, pts[k + 1].Y) : Math.Min(pts[k].X, pts[k + 1].X);
                double shi = dragIsVertical ? Math.Max(pts[k].Y, pts[k + 1].Y) : Math.Max(pts[k].X, pts[k + 1].X);
                lo = Math.Min(lo, slo);
                hi = Math.Max(hi, shi);
                found = true;
            }
        }
        return found ? (lo, hi) : null;
    }

    /// <summary>
    /// Whether a component moves with the current drag: selected, or carried along by a part that
    /// is (a ground riding on its pin — see SnapshotDragStartPositions).
    /// </summary>
    private bool IsDragMoving(string id)
        => Selection.IsSelected(id) || (_dragStartCompPositions?.ContainsKey(id) ?? false);

    /// <summary>
    /// Returns true if (x, y) coincides with any UNSELECTED (stationary) component port.
    /// Used by the shared-point disambiguation rule: a wire endpoint held by a stationary pin
    /// must NOT follow a moving pin that merely started coincident at that point.
    /// </summary>
    private bool IsPointHeldByStationaryPin(double x, double y)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        foreach (var comp in EditModel.Components)
        {
            if (IsDragMoving(comp.Id)) continue;
            // A probe HOLDS nothing. Left in, a stationary probe on a shared point would win it from
            // the moving pin, and the wire the user was dragging would stay behind with the probe.
            if (ComponentTypeRegistry.DetachesFreely(comp.Symbol)) continue;
            var defs = _dragPortDefs is not null && _dragPortDefs.TryGetValue(comp.Id, out var snapped)
                ? snapped
                : EditModel.PortDefsOf(comp);
            foreach (var def in defs)
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (px, py) = EditModel.PortWorldOf(comp, def);
                if (SchematicGeometry.CoincidentPoints(x, y, px, py, tol)) return true;
            }
        }
        return false;
    }

    private bool IsWireEndpointConnectedToUnselected(EditableWire wire, int ptIdx)
    {
        const double tol = 8.0;
        if ((uint)ptIdx >= (uint)wire.Points.Count) return false;
        var (wx, wy) = wire.Points[ptIdx];

        foreach (var comp in EditModel.Components)
        {
            if (Selection.IsSelected(comp.Id)) continue;
            foreach (var def in EditModel.PortDefsOf(comp))
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (px, py) = EditModel.PortWorldOf(comp, def);
                if (SchematicGeometry.CoincidentPoints(wx, wy, px, py, tol)) return true;
            }
        }
        // Wire-to-wire connections also pin the drag so the connection is NEVER broken by moving a
        // segment — the re-route adds jogs to keep this endpoint exactly in place (a connection must
        // survive any segment move). Connected if this endpoint coincides with another (unselected)
        // wire's vertex (endpoint/corner) OR lies on another wire's segment body (a T-junction).
        foreach (var other in EditModel.Wires)
        {
            if (other.Id == wire.Id || Selection.IsSelected(other.Id)) continue;
            var pts = other.Points;
            for (int k = 0; k < pts.Count; k++)
                if (SchematicGeometry.CoincidentPoints(wx, wy, pts[k].X, pts[k].Y, tol)) return true;
            for (int k = 0; k < pts.Count - 1; k++)
                if (SchematicGeometry.PointOnSegmentInterior(
                        wx, wy, pts[k].X, pts[k].Y, pts[k + 1].X, pts[k + 1].Y, tol)) return true;
        }
        return false;
    }

    // ── Wire endpoint merge helpers ───────────────────────────────────────────

    /// <summary>
    /// True if (x, y) lies on the segment interior of some wire OTHER than the two being merged —
    /// i.e. the merge point is a T-junction with a third wire. Used to suppress a merge that would
    /// bury that junction (§5.1). Uses the connectivity pass's tolerance so it triggers exactly
    /// when a real T exists there.
    /// </summary>
    /// <summary>
    /// True if a collinear-overlap merge of the two wires would bury a T-junction: an endpoint of
    /// either wire that falls strictly INSIDE the merged span (so it disappears into the merged
    /// wire's interior) and lies on a third wire's body. Merging there would turn that T into an
    /// unconnected crossing, so the caller skips the merge.
    /// </summary>
    private bool OverlapMergeBuriesT(
        IReadOnlyList<(double X, double Y)> a, IReadOnlyList<(double X, double Y)> b,
        IReadOnlyList<(double X, double Y)> union, string idA, string idB)
    {
        const double tol = 8.0;
        bool horiz = Math.Abs(union[0].Y - union[^1].Y) < tol;
        double lo = horiz ? Math.Min(union[0].X, union[^1].X) : Math.Min(union[0].Y, union[^1].Y);
        double hi = horiz ? Math.Max(union[0].X, union[^1].X) : Math.Max(union[0].Y, union[^1].Y);
        foreach (var ep in new[] { a[0], a[^1], b[0], b[^1] })
        {
            double c = horiz ? ep.X : ep.Y;
            bool buried = c > lo + tol && c < hi - tol;   // strictly inside the union span
            if (buried && JointLiesOnThirdWireBody(ep.X, ep.Y, idA, idB)) return true;
        }
        return false;
    }

    private bool JointLiesOnThirdWireBody(double x, double y, string idA, string idB)
    {
        foreach (var w in EditModel.Wires)
        {
            if (w.Id == idA || w.Id == idB) continue;
            var pts = w.Points;
            for (int i = 0; i < pts.Count - 1; i++)
                if (SchematicGeometry.PointOnSegmentInterior(
                        x, y, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y,
                        SchematicEditModel.ConnectTolerance))
                    return true;
        }
        return false;
    }

    /// <summary>
    /// True if (x, y) coincides with any component/cell PORT (cell-ref-aware via PortDefsOf, so a
    /// placed cell's resolved pins are honoured). Used to suppress a wire-merge whose joint is a
    /// port: the merge can normalize the joint vertex away and disconnect the port. Detached ports
    /// are not connections, so they do not suppress.
    /// </summary>
    private bool JointCoincidesWithPort(double x, double y)
    {
        const double tol = 8.0;
        foreach (var comp in EditModel.Components)
            foreach (var def in EditModel.PortDefsOf(comp))
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (px, py) = EditModel.PortWorldOf(comp, def);
                if (SchematicGeometry.CoincidentPoints(x, y, px, py, tol)) return true;
            }
        return false;
    }

    /// <summary>
    /// Returns the unique other wire whose endpoint is coincident with (x, y) within tol.
    /// Returns null if zero or two-or-more other wires match (no junction or 3+ junction).
    /// Wires in <paramref name="excludeIds"/> are skipped (moved wires, follow-wires).
    /// </summary>
    private EditableWire? FindUniqueEndpointMatch(
        string selfId, double x, double y, double tol,
        HashSet<string>? excludeIds = null)
    {
        EditableWire? found = null;
        int count = 0;
        foreach (var other in EditModel.Wires)
        {
            if (other.Id == selfId || other.Points.Count < 2) continue;
            if (excludeIds is not null && excludeIds.Contains(other.Id)) continue;
            if (SchematicGeometry.CoincidentPoints(x, y, other.Points[0].X, other.Points[0].Y, tol) ||
                SchematicGeometry.CoincidentPoints(x, y, other.Points[^1].X, other.Points[^1].Y, tol))
            {
                found = other;
                count++;
            }
        }
        return count == 1 ? found : null;
    }

    /// <summary>
    /// Checks both endpoints of <paramref name="endPoints"/> for a unique merge target.
    /// If found, builds and returns a WireMergeCommand; otherwise returns null.
    /// </summary>
    private WireMergeCommand? TryBuildMergeCommand(
        EditableWire wire,
        IReadOnlyList<(double X, double Y)> endPoints,
        int wireIndexInModel,
        HashSet<string>? excludeIds = null)
    {
        const double tol = 8.0;
        if (endPoints.Count < 2) return null;

        // 1. Collinear-overlap merge FIRST: two collinear wires that overlap/abut combine into their
        // UNION span (no junction where collinear wires overlap). This must precede the endpoint
        // merge — for collinear wires that merely share an endpoint, the endpoint merge would build
        // a back-tracking path that NormalizePoints collapses, dropping part of the span.
        foreach (var other in EditModel.Wires)
        {
            if (other.Id == wire.Id || other.Points.Count < 2) continue;
            if (excludeIds is not null && excludeIds.Contains(other.Id)) continue;
            var overlapPts = WireGeometry.TryMergeCollinearOverlap(endPoints, other.Points, tol);
            if (overlapPts is null) continue;
            // Don't bury a T: if either wire has an endpoint that falls INSIDE the merged span and
            // lies on a third wire's body, merging would collapse that T-junction into an
            // unconnected crossing — skip the merge so the connection survives.
            if (OverlapMergeBuriesT(endPoints, other.Points, overlapPts, wire.Id, other.Id)) continue;
            var m = new EditableWire();
            m.Points.AddRange(overlapPts);
            return new WireMergeCommand(EditModel, wire, wireIndexInModel, endPoints, other, m);
        }

        // 2. Endpoint-coincidence merge (non-collinear: L-corners / continuations meeting at a point).
        // Prefer end-endpoint (where the user just dragged / finished drawing).
        var target = FindUniqueEndpointMatch(wire.Id, endPoints[^1].X, endPoints[^1].Y, tol, excludeIds);
        var joint  = endPoints[^1];
        if (target is null)
        {
            target = FindUniqueEndpointMatch(wire.Id, endPoints[0].X, endPoints[0].Y, tol, excludeIds);
            joint  = endPoints[0];
        }
        if (target is null) return null;

        // Connecting a wire must never UNCONNECT another (§5.1). If the shared endpoint sits on a
        // THIRD wire's segment interior, that point is a T-junction. Merging would bury that endpoint
        // and silently break the connection — so suppress the merge and keep them separate.
        if (JointLiesOnThirdWireBody(joint.X, joint.Y, wire.Id, target.Id))
            return null;

        // Likewise, never bury a component/cell PORT. When two wires meet at a port (e.g. a wire to
        // the component plus a wire dropping off the same pin), merging them can build a back-tracking
        // path whose shared joint NormalizePoints then collapses as a collinear interior vertex —
        // silently dropping the port off the wire and disconnecting it. The rubber-band invariant: a
        // connection must never break from a drag/merge. Keep the wires separate; both stay anchored
        // to the port, which is the correct net node anyway.
        if (JointCoincidesWithPort(joint.X, joint.Y))
            return null;

        var mergedPts = WireGeometry.TryBuildMergedPoints(endPoints, target.Points, tol);
        if (mergedPts is null) return null;

        var merged = new EditableWire();
        merged.Points.AddRange(mergedPts);
        return new WireMergeCommand(EditModel, wire, wireIndexInModel, endPoints, target, merged);
    }

    /// <summary>
    /// Live-applies drag to a selected wire, keeping pinned endpoints fixed and re-routing.
    /// </summary>
    private void ApplyWireDragLive(EditableWire wire, WireDragInfo info, double dx, double dy)
    {
        if (info.StartPoints.Count < 2) return;

        if (!info.StartPinned && !info.EndPinned)
        {
            // Free wire: translate all points (stays orthogonal by construction)
            wire.Points.Clear();
            foreach (var (px, py) in info.StartPoints)
                wire.Points.Add((EditModel.SnapToGrid(px + dx), EditModel.SnapToGrid(py + dy)));
        }
        else if (info.StartPinned != info.EndPinned)
        {
            var pts = PinnedWireDragPoints(info, dx, dy);
            wire.Points.Clear();
            wire.Points.AddRange(pts);
        }
        // Both pinned: do not move (fully constrained)
    }

    /// <summary>
    /// A selected wire held at ONE end by something unselected: it moves WITH the selection and only the legs at the
    /// held end give — <see cref="WireGeometry.FollowEndpoints"/> applied to the translated wire, carrying its held end
    /// back to where it is held. Designer report (round 15): it used to be redrawn as a bare L from its moved end to
    /// the held one, which threw its bends away, so a selected wire tapping it — moved rigidly — came loose from it,
    /// and the two parts both hung from were left on a wire end in the air.
    /// </summary>
    private IReadOnlyList<(double X, double Y)> PinnedWireDragPoints(WireDragInfo info, double dx, double dy)
    {
        var moved = info.StartPoints
            .Select(p => (EditModel.SnapToGrid(p.X + dx), EditModel.SnapToGrid(p.Y + dy)))
            .ToList<(double X, double Y)>();
        var (sx, sy) = info.StartPoints[0];
        var (ex, ey) = info.StartPoints[^1];
        return WireGeometry.NormalizePoints(WireGeometry.FollowEndpoints(moved, info.StartPinned, sx, sy, info.EndPinned, ex, ey));
    }

    /// <summary>
    /// Updates unselected wire endpoints live to follow dragged components.
    /// Uses the original endpoint snapshots so moves stay consistent across frames.
    /// </summary>
    private void UpdateConnectedWireEndpointsLive()
    {
        if (_dragStartCompPositions is null || _dragUnselectedWirePoints is null) return;
        const double tol = 8.0;
        _dragTapStubs = null;   // rebuilt from scratch each tick

        // Build map: original port world position → current (new) port world position.
        // Use the drag-start snapshot to avoid per-frame resolver calls (perf rule).
        var portMoves = new List<(double Ox, double Oy, double Nx, double Ny)>();
        foreach (var (id, start) in _dragStartCompPositions)
        {
            var comp = EditModel.FindComponent(id);
            if (comp is null) continue;
            // A probe carries nothing with it — see ComponentTypeRegistry.DetachesFreely. Excluding
            // it HERE, from the one map every follow rule reads, is what makes the live preview and
            // the commit agree: the wire the user watches stay put is the wire they get.
            if (ComponentTypeRegistry.DetachesFreely(comp.Symbol)) continue;
            var defs = _dragPortDefs is not null && _dragPortDefs.TryGetValue(id, out var snapped)
                ? snapped
                : EditModel.PortDefsOf(comp);
            foreach (var def in defs)
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (ox, oy) = SchematicGeometry.LocalToWorld(
                    def.LocalX, def.LocalY,
                    start.X, start.Y, comp.Rotation, comp.MirrorX);
                var (nx, ny) = SchematicGeometry.LocalToWorld(
                    def.LocalX, def.LocalY,
                    comp.X, comp.Y, comp.Rotation, comp.MirrorX);
                portMoves.Add((ox, oy, nx, ny));
            }
        }
        if (portMoves.Count == 0) return;

        var routedSoFar = new Dictionary<string, IReadOnlyList<(double X, double Y)>>(_dragUnselectedWirePoints, StringComparer.Ordinal);
        foreach (var wire in EditModel.Wires)
        {
            if (Selection.IsSelected(wire.Id)) continue;
            if (!_dragUnselectedWirePoints.TryGetValue(wire.Id, out var orig)) continue;
            if (orig.Count < 2) continue;

            var follow = FollowEndpointsFor(orig, portMoves, tol, wire.Id, routedSoFar);
            if (follow is not null)
            {
                wire.Points.Clear();
                wire.Points.AddRange(follow);
                routedSoFar[wire.Id] = follow;
            }

            var stubs = BuildTapStubs(orig, follow ?? orig, portMoves);
            if (stubs is not null) (_dragTapStubs ??= []).AddRange(stubs);
        }
    }

    private void CommitDragAsCommand(double wx, double wy, KeyModifiers modifiers)
    {
        var (dx, dy) = ApplyDragAxisLock(wx - _dragStartWorldX, wy - _dragStartWorldY, modifiers);
        (dx, dy) = ApplyWireSlideClamp(dx, dy);   // keep body-taps on a wire grabbed by its endpoint

        var compSnaps      = new List<ComponentMoveSnapshot>();
        var selWireSnaps   = new List<WireMoveSnapshot>();
        var objSnaps       = new List<CanvasObjectMoveSnapshot>();

        // Component moves
        if (_dragStartCompPositions is not null)
        {
            foreach (var (id, start) in _dragStartCompPositions)
            {
                var comp = EditModel.FindComponent(id);
                if (comp is null) continue;
                double ex = EditModel.SnapToGrid(start.X + dx);
                double ey = EditModel.SnapToGrid(start.Y + dy);
                compSnaps.Add(new ComponentMoveSnapshot(comp, start.X, start.Y, ex, ey));
            }
        }

        // Selected wire moves (with pinning + orthogonal re-route)
        if (_dragWireInfo is not null)
        {
            foreach (var (id, info) in _dragWireInfo)
            {
                var wire = EditModel.FindWire(id);
                if (wire is null) continue;
                var endPts = ComputeWireDragEndPoints(info, dx, dy);
                selWireSnaps.Add(new WireMoveSnapshot(wire, info.StartPoints, endPts));
            }
        }

        // Canvas obj moves
        if (_dragStartObjPositions is not null)
        {
            foreach (var (id, start) in _dragStartObjPositions)
            {
                var obj = EditModel.FindCanvasObject(id);
                if (obj is null) continue;
                double ex = EditModel.SnapToAuthorGrid(start.X + dx);
                double ey = EditModel.SnapToAuthorGrid(start.Y + dy);
                objSnaps.Add(new CanvasObjectMoveSnapshot(obj, start.X, start.Y, ex, ey));
            }
        }

        if (compSnaps.Count == 0 && selWireSnaps.Count == 0 && objSnaps.Count == 0) return;

        // Follow-wire moves: unselected wires re-routed to track dragged component ports.
        // autoWireCmds collects every wire this drag has to CREATE to hold a contact: a mid-span
        // tap's stub (below) and a separating pin-on-pin contact's wire (Case 2, further down).
        var autoWireCmds    = new List<PlaceWireCommand>();
        var followWireSnaps = new List<WireMoveSnapshot>();
        if (compSnaps.Count > 0 && _dragUnselectedWirePoints is not null)
        {
            var selectedWireIds = selWireSnaps.Select(s => s.Wire.Id).ToHashSet();
            var portMoves       = BuildPortMoves(compSnaps);
            const double tol    = 8.0;

            var routedSoFar = new Dictionary<string, IReadOnlyList<(double X, double Y)>>(_dragUnselectedWirePoints, StringComparer.Ordinal);
            foreach (var wire in EditModel.Wires)
            {
                if (selectedWireIds.Contains(wire.Id)) continue;
                if (!_dragUnselectedWirePoints.TryGetValue(wire.Id, out var orig)) continue;
                if (orig.Count < 2) continue;

                var follow = FollowEndpointsFor(orig, portMoves, tol, wire.Id, routedSoFar);
                if (follow is not null)
                {
                    followWireSnaps.Add(new WireMoveSnapshot(wire, orig, follow));
                    routedSoFar[wire.Id] = follow;
                }

                // T-junction body-follow: a pin that TAPPED this wire mid-span and has left it
                // grows its own stub back to the wire (see BuildTapStubs).
                var stubs = BuildTapStubs(orig, follow ?? orig, portMoves);
                if (stubs is null) continue;
                foreach (var stub in stubs)
                {
                    var stubWire = new EditableWire();
                    stubWire.Points.AddRange(stub);
                    autoWireCmds.Add(new PlaceWireCommand(EditModel, stubWire));
                }
            }
        }

        // Layer 3: build PlaceWireCommands for pin-on-pin contacts that separated during drag.
        // MovingPortIndex is the slot into the snapshotted PortDefsOf array (set at drag start).
        if (_dragPinOnPinContacts is { Count: > 0 } && compSnaps.Count > 0)
        {
            const double tol = SchematicEditModel.ConnectTolerance;
            foreach (var contact in _dragPinOnPinContacts)
            {
                var snap = compSnaps.FirstOrDefault(s => s.Component.Id == contact.MovingCompId);
                if (snap.Component is null) continue;
                var defs = _dragPortDefs is not null && _dragPortDefs.TryGetValue(snap.Component.Id, out var snapDefs)
                    ? snapDefs
                    : EditModel.PortDefsOf(snap.Component);
                if (contact.MovingPortIndex >= defs.Count) continue;
                var def = defs[contact.MovingPortIndex];
                var (nx, ny) = SchematicGeometry.LocalToWorld(
                    def.LocalX, def.LocalY,
                    snap.EndX, snap.EndY, snap.Component.Rotation, snap.Component.MirrorX);
                if (SchematicGeometry.CoincidentPoints(nx, ny, contact.StationaryX, contact.StationaryY, tol))
                    continue; // still coincident — no wire needed
                var newWire = new EditableWire();
                newWire.Points.AddRange(PinOnPinRoute(contact.StationaryX, contact.StationaryY, nx, ny));
                autoWireCmds.Add(new PlaceWireCommand(EditModel, newWire));
            }
        }

        // Check for endpoint merge on a single-wire-only drag (most common case).
        // Multi-wire or component drags are excluded to avoid complex index bookkeeping.
        WireMergeCommand? mergeCmd = null;
        if (compSnaps.Count == 0 && selWireSnaps.Count == 1 && objSnaps.Count == 0)
        {
            var snap = selWireSnaps[0];
            var excludeIds = followWireSnaps.Select(s => s.Wire.Id).ToHashSet();
            mergeCmd = TryBuildMergeCommand(
                snap.Wire, snap.EndPoints, EditModel.Wires.IndexOf(snap.Wire), excludeIds);
        }

        // Lifecycle: for each component that actually moved and has detached ports, snapshot and clear.
        var detachClears = new List<ComponentDetachClearSnapshot>();
        foreach (var snap in compSnaps)
        {
            if (snap.Component.DetachedPorts.Count > 0 &&
                (snap.StartX != snap.EndX || snap.StartY != snap.EndY))
                detachClears.Add(new ComponentDetachClearSnapshot(
                    snap.Component, new HashSet<int>(snap.Component.DetachedPorts)));
        }

        // Labels drawn on a moved pin with no wire under them go where the pin went.
        var labelRiderCmds = new List<MoveNetLabelCommand>();
        foreach (var (label, ownerId) in _dragLabelRiders ?? [])
        {
            var snap = compSnaps.FirstOrDefault(s => s.Component.Id == ownerId);
            if (snap.Component is null || (snap.EndX == snap.StartX && snap.EndY == snap.StartY)) continue;
            var place = NetLabelPlace.Of(label);
            labelRiderCmds.Add(new MoveNetLabelCommand(EditModel, label, place,
                place with { X = label.X + snap.EndX - snap.StartX, Y = label.Y + snap.EndY - snap.StartY }));
        }

        // Restore everything to start state so MoveCommand.Execute() applies cleanly
        foreach (var s in compSnaps)    { s.Component.X = s.StartX; s.Component.Y = s.StartY; }
        foreach (var s in selWireSnaps) RestoreWirePoints(s.Wire, s.StartPoints);
        foreach (var s in objSnaps)     s.Object.MoveTo(s.StartX, s.StartY);
        foreach (var s in followWireSnaps) RestoreWirePoints(s.Wire, s.StartPoints);

        var allWireSnaps = selWireSnaps.Concat(followWireSnaps).ToList();
        var moveCmd = new MoveCommand(EditModel, compSnaps, allWireSnaps, objSnaps,
            detachClears: detachClears.Count > 0 ? detachClears : null);

        // A single part that dragged NOTHING along — no wire followed it, no stub or pin-on-pin wire
        // had to be grown — is connected to nothing, which is what a pasted or duplicated part is
        // until it is dropped. Dropped along a wire, it breaks into it exactly as a palette placement
        // does (SeriesPartInsertion); anything already wired in stays a plain move.
        IUiCommand finalCmd = moveCmd;
        if (compSnaps.Count == 1 && selWireSnaps.Count == 0 && objSnaps.Count == 0
            && followWireSnaps.Count == 0 && autoWireCmds.Count == 0 && labelRiderCmds.Count == 0
            && _dragPinOnPinContacts is not { Count: > 0 })
        {
            var snap    = compSnaps[0];
            var landing = snap.Component.Clone();
            landing.X = snap.EndX;
            landing.Y = snap.EndY;
            finalCmd = WithSeriesWireCuts(moveCmd, landing, moving: snap.Component);
        }

        // Chain auto-wires (always empty when mergeCmd is set — mergeCmd requires compSnaps.Count==0)
        foreach (var wc in autoWireCmds)
            finalCmd = new CompositeCommand(finalCmd, wc);
        foreach (var lc in labelRiderCmds)
            finalCmd = new CompositeCommand(finalCmd, lc);

        if (mergeCmd is not null)
        {
            Execute(new CompositeCommand(finalCmd, mergeCmd));
            Selection.SelectOne(mergeCmd.MergedWireId);
            Selection.ClearSegmentsSilent();
        }
        else
        {
            Execute(finalCmd);
        }
    }

    private IReadOnlyList<(double, double)> ComputeWireDragEndPoints(WireDragInfo info, double dx, double dy)
    {
        if (!info.StartPinned && !info.EndPinned)
        {
            return info.StartPoints
                .Select(p => (EditModel.SnapToGrid(p.X + dx), EditModel.SnapToGrid(p.Y + dy)))
                .ToList<(double, double)>();
        }
        if (info.StartPinned != info.EndPinned) return PinnedWireDragPoints(info, dx, dy);
        return info.StartPoints; // both pinned — no change
    }

    private List<(double Ox, double Oy, double Nx, double Ny)> BuildPortMoves(
        List<ComponentMoveSnapshot> compSnaps)
    {
        var moves = new List<(double, double, double, double)>();
        foreach (var cs in compSnaps)
        {
            // The commit's half of the same exclusion the live pass makes above.
            if (ComponentTypeRegistry.DetachesFreely(cs.Component.Symbol)) continue;
            foreach (var def in EditModel.PortDefsOf(cs.Component))
            {
                if (cs.Component.IsPortDetached(def.PortIndex)) continue;
                var (ox, oy) = SchematicGeometry.LocalToWorld(
                    def.LocalX, def.LocalY,
                    cs.StartX, cs.StartY, cs.Component.Rotation, cs.Component.MirrorX);
                var (nx, ny) = SchematicGeometry.LocalToWorld(
                    def.LocalX, def.LocalY,
                    cs.EndX, cs.EndY, cs.Component.Rotation, cs.Component.MirrorX);
                moves.Add((ox, oy, nx, ny));
            }
        }
        return moves;
    }

    /// <summary>
    /// The new geometry for an unselected wire whose endpoint(s) sit on a pin this drag has moved,
    /// or null when neither endpoint is on a moved pin (nothing to follow).
    ///
    /// <para>Delegates the shape to <see cref="WireGeometry.FollowEndpoints"/>, which deforms only
    /// the legs at the moved end. What this adds is WHICH ends move: the shared-point rule (rev 6)
    /// says a wire endpoint that a STATIONARY pin also holds stays with the stationary pin and does
    /// not follow, and the auto-wire (Case 2) covers the moving one instead.</para>
    ///
    /// <para>Used by the live pass and by the commit, from the same snapshot, so the wire the user
    /// watches during the drag is the wire they get when they let go.</para>
    /// </summary>
    private IReadOnlyList<(double X, double Y)>? FollowEndpointsFor(
        IReadOnlyList<(double X, double Y)> orig,
        List<(double Ox, double Oy, double Nx, double Ny)> portMoves,
        double tol, string? wireId = null,
        IReadOnlyDictionary<string, IReadOnlyList<(double X, double Y)>>? otherWires = null)
    {
        if (orig.Count < 2) return null;

        bool sMoved = false, eMoved = false;
        double nsx = orig[0].X,  nsy = orig[0].Y;
        double nex = orig[^1].X, ney = orig[^1].Y;

        foreach (var (ox, oy, nx, ny) in portMoves)
        {
            if (SchematicGeometry.CoincidentPoints(orig[0].X, orig[0].Y, ox, oy, tol)
                && !IsPointHeldByStationaryPin(orig[0].X, orig[0].Y))
            { nsx = nx; nsy = ny; sMoved = true; }
            if (SchematicGeometry.CoincidentPoints(orig[^1].X, orig[^1].Y, ox, oy, tol)
                && !IsPointHeldByStationaryPin(orig[^1].X, orig[^1].Y))
            { nex = nx; ney = ny; eMoved = true; }
        }
        if (!sMoved && !eMoved) return null;

        var raw = WireGeometry.FollowEndpoints(orig, sMoved, nsx, nsy, eMoved, nex, ney,
                                               (a, b) => StationaryTapBetween(a, b, wireId, portMoves));
        var routed = SimplifyWirePoints(raw);

        // Simplifying collapses a leg that doubles back over the one before it — and with it the
        // corner another wire starts from (designer report, 2026-10-20: a part dragged up and left
        // put its pin back on the wire's own row, and the wire to the next part came off the
        // corner). Such a pin sits on the wire's body, so the moved end's legs are trimmed back
        // until the pin lands on what is left — a T, with every tap still on copper. Failing that,
        // the unsimplified route keeps the corner.
        if (LosesStationaryTap(orig, routed, wireId, portMoves))
            routed = (sMoved != eMoved ? TrimToPin(orig, eMoved, eMoved ? (nex, ney) : (nsx, nsy), wireId, portMoves) : null)
                     ?? DropRepeats(raw);
        return AvoidOtherMovedPins(orig, routed, sMoved, eMoved, portMoves, wireId, otherWires);
    }

    /// <summary>
    /// The wire that re-joins a pin-on-pin contact the drag has pulled apart: the nearest route that
    /// touches no pin and makes no T-junction on the way (<see cref="PinFollowReroute.ChooseRoute"/>).
    /// The bare L it used to be ran straight across the part's own other pin when a ground was
    /// dragged off a capacitor along the capacitor's axis. Read from the live geometry, so the
    /// preview and the commit draw the same wire.
    /// </summary>
    private IReadOnlyList<(double X, double Y)> PinOnPinRoute(double sx, double sy, double nx, double ny)
    {
        var wires = EditModel.Wires.Select(w => (IReadOnlyList<(double X, double Y)>)w.Points.ToList()).ToList();
        return PinFollowReroute.ChooseRoute(sx, sy, nx, ny, LivePinPoints(), wires, EditModel.GridSize,
                                            SchematicEditModel.ConnectTolerance);
    }

    /// <summary>Every attached pin where it stands right now — mid-drag, the moved parts' new places.</summary>
    private List<(double X, double Y)> LivePinPoints()
    {
        var pins = new List<(double X, double Y)>();
        foreach (var comp in EditModel.Components)
        {
            var defs = _dragPortDefs is not null && _dragPortDefs.TryGetValue(comp.Id, out var snapped)
                ? snapped
                : EditModel.PortDefsOf(comp);
            foreach (var def in defs)
                if (!comp.IsPortDetached(def.PortIndex)) pins.Add(EditModel.PortWorldOf(comp, def));
        }
        return pins;
    }

    /// <summary>Whether a stationary tap on <paramref name="orig"/> is no longer on <paramref name="now"/>.</summary>
    private bool LosesStationaryTap(
        IReadOnlyList<(double X, double Y)> orig, IReadOnlyList<(double X, double Y)> now, string? wireId,
        List<(double Ox, double Oy, double Nx, double Ny)> portMoves)
    {
        if (_dragStationaryTaps is null) return false;
        const double tol = SchematicEditModel.ConnectTolerance;
        foreach (var (x, y, owner) in _dragStationaryTaps)
        {
            if (owner is not null && owner == wireId) continue;
            if (portMoves.Any(m => SchematicGeometry.CoincidentPoints(x, y, m.Ox, m.Oy, tol))) continue;
            if (OnPolyline(orig, x, y) && !OnPolyline(now, x, y)) return true;
        }
        return false;

        static bool OnPolyline(IReadOnlyList<(double X, double Y)> pts, double x, double y)
        {
            for (int i = 0; i < pts.Count - 1; i++)
                if (SchematicGeometry.PointOnSegment(x, y, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, tol))
                    return true;
            return false;
        }
    }

    /// <summary>
    /// <paramref name="orig"/> with the moved end's legs removed, shortest cut first, until the pin's
    /// new place <paramref name="pin"/> lies on what remains — or null when it never does without
    /// losing a tap.
    /// </summary>
    private IReadOnlyList<(double X, double Y)>? TrimToPin(
        IReadOnlyList<(double X, double Y)> orig, bool endMoved, (double X, double Y) pin, string? wireId,
        List<(double Ox, double Oy, double Nx, double Ny)> portMoves)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        var pts = endMoved ? orig.ToList() : orig.Reverse().ToList();
        for (int keep = pts.Count - 1; keep >= 2; keep--)
        {
            var cand = pts.Take(keep).ToList();
            bool onIt = false;
            for (int i = 0; i < cand.Count - 1 && !onIt; i++)
                onIt = SchematicGeometry.PointOnSegment(pin.X, pin.Y, cand[i].X, cand[i].Y, cand[i + 1].X, cand[i + 1].Y, tol);
            if (!onIt) continue;
            if (!endMoved) cand.Reverse();
            return LosesStationaryTap(orig, cand, wireId, portMoves) ? null : cand;
        }
        return null;
    }

    /// <summary>The points with consecutive repeats removed — and nothing else, so a corner a
    /// doubled-back leg turns on is kept.</summary>
    private static IReadOnlyList<(double X, double Y)> DropRepeats(IReadOnlyList<(double X, double Y)> pts)
    {
        var res = new List<(double X, double Y)>(pts.Count);
        foreach (var p in pts)
            if (res.Count == 0 || !SchematicGeometry.CoincidentPoints(res[^1].X, res[^1].Y, p.X, p.Y, 1e-6))
                res.Add(p);
        return res.Count >= 2 ? res : pts;
    }

    /// <summary>
    /// <paramref name="routed"/>, unless it runs through the NEW place of a moving pin that never
    /// touched this wire — then the moved end's tail is re-routed round it.
    ///
    /// <para>The follow keeps the user's leg and grows its elbow at the pin's OLD place, which is
    /// exactly where a part's other pin lands when the part slides along its own pin axis: an IProbe
    /// one step left puts nm where np was, and np's wire turned its corner on nm — the probe shorted,
    /// in silence (field report, 2026-10-10). A candidate is taken only if it clears every such pin
    /// and touches exactly the stationary taps the plain follow touched, so it neither drops a T nor
    /// makes a new one; when none qualifies the plain follow stands.</para>
    /// </summary>
    private IReadOnlyList<(double X, double Y)> AvoidOtherMovedPins(
        IReadOnlyList<(double X, double Y)> orig, IReadOnlyList<(double X, double Y)> routed,
        bool sMoved, bool eMoved,
        List<(double Ox, double Oy, double Nx, double Ny)> portMoves, string? wireId,
        IReadOnlyDictionary<string, IReadOnlyList<(double X, double Y)>>? otherWires = null)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        var foreign = portMoves.Where(m => !OnPolyline(orig, m.Ox, m.Oy))
                               .Select(m => (X: m.Nx, Y: m.Ny)).ToList();
        var others = otherWires?.Where(kv => kv.Key != wireId).Select(kv => kv.Value).ToList() ?? [];
        if (foreign.Count == 0 && others.Count == 0) return routed;

        // A re-drawn tail may also not make a T-junction this wire did not have: one of its bends on
        // another wire's body, or another wire's vertex on it. Several wires following one part
        // dragged on a diagonal used to fold into each other this way and short its pins together
        // (an MTEE moved up and left, designer report 2026-10-20). Contacts at the route's own two
        // ends are the pins and the far end, which the route cannot choose; a point the original
        // wire already passed through is a contact it already had.
        bool NewContact(IReadOnlyList<(double X, double Y)> pts)
        {
            bool Fresh(double x, double y)
                => !SchematicGeometry.CoincidentPoints(x, y, pts[0].X, pts[0].Y, tol)
                && !SchematicGeometry.CoincidentPoints(x, y, pts[^1].X, pts[^1].Y, tol)
                && !OnPolyline(orig, x, y);
            foreach (var o in others)
            {
                for (int i = 1; i < pts.Count - 1; i++)
                    if (Fresh(pts[i].X, pts[i].Y) && OnPolyline(o, pts[i].X, pts[i].Y)) return true;
                foreach (var (x, y) in o)
                    if (Fresh(x, y) && OnPolyline(pts, x, y)) return true;
            }
            return false;
        }
        bool Blocked(IReadOnlyList<(double X, double Y)> pts)
            => foreign.Exists(f => OnPolyline(pts, f.X, f.Y)) || NewContact(pts);
        if (!Blocked(routed)) return routed;

        // Stationary taps as StationaryTapBetween reads them: not this wire's own vertices, and not a
        // point a moving pin started on.
        var taps = (_dragStationaryTaps ?? [])
            .Where(t => t.WireId is null || t.WireId != wireId)
            .Where(t => !portMoves.Exists(m => SchematicGeometry.CoincidentPoints(t.X, t.Y, m.Ox, m.Oy, tol)))
            .ToList();
        var tapsOnRouted = taps.Where(t => OnPolyline(routed, t.X, t.Y) && OnPolyline(orig, t.X, t.Y)).ToHashSet();
        bool SameTaps(IReadOnlyList<(double X, double Y)> pts)
            => taps.TrueForAll(t => OnPolyline(pts, t.X, t.Y) == tapsOnRouted.Contains(t));

        var current = routed;
        foreach (bool atStart in new[] { true, false })
        {
            if (!(atStart ? sMoved : eMoved) || !Blocked(current)) continue;
            foreach (var cand in EndReroutes(orig, current, atStart))
                if (!Blocked(cand) && SameTaps(cand)) { current = cand; break; }
        }
        if (!Blocked(current)) return current;

        // No re-shape of the moved end both clears the other pins and keeps every tap. Then the wire
        // is not re-shaped at all: it keeps its whole run — every tap still on it — and grows a clean
        // extension from where the pin was to where it is. Two wires following one part on a
        // diagonal used to settle for the blocked shape here and short the part out (designer
        // report, 2026-10-20).
        if (sMoved != eMoved)
        {
            var end  = eMoved ? orig[^1] : orig[0];
            var pin  = eMoved ? routed[^1] : routed[0];
            var walls = others.Append(orig).ToList();
            if (PinFollowReroute.TryChooseCleanRoute(end.X, end.Y, pin.X, pin.Y, LivePinPoints(), walls,
                                                     EditModel.GridSize, tol) is { } ext)
            {
                var grown = eMoved ? orig.Concat(ext.Skip(1)).ToList()
                                   : ext.Reverse().Concat(orig.Skip(1)).ToList();
                if (!foreign.Exists(f => OnPolyline(grown, f.X, f.Y))) return grown;
            }
        }
        return routed;

        static bool OnPolyline(IReadOnlyList<(double X, double Y)> pts, double x, double y)
        {
            for (int i = 0; i < pts.Count - 1; i++)
                if (SchematicGeometry.PointOnSegment(x, y, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, tol))
                    return true;
            return false;
        }
    }

    /// <summary>
    /// Other shapes for the moved end's tail of <paramref name="current"/>: from the last vertex the
    /// user drew (the anchor) to the new end, the two L's and the two Z's. Everything before the
    /// anchor is kept as it is.
    /// </summary>
    private IEnumerable<IReadOnlyList<(double X, double Y)>> EndReroutes(
        IReadOnlyList<(double X, double Y)> orig, IReadOnlyList<(double X, double Y)> current, bool atStart)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        var pts = atStart ? current.Reverse().ToList() : current.ToList();
        var oldEnd = atStart ? orig[0] : orig[^1];
        int k = 0;
        for (int i = pts.Count - 2; i > 0; i--)
        {
            var q = pts[i];
            if (SchematicGeometry.CoincidentPoints(q.X, q.Y, oldEnd.X, oldEnd.Y, tol)) continue;
            if (orig.Any(o => SchematicGeometry.CoincidentPoints(q.X, q.Y, o.X, o.Y, tol))) { k = i; break; }
        }
        var a = pts[k];
        var n = pts[^1];
        double mx = EditModel.SnapToGrid((a.X + n.X) / 2), my = EditModel.SnapToGrid((a.Y + n.Y) / 2);
        var tails = new List<(double X, double Y)[]>
        {
            new[] { a, (n.X, a.Y), n },
            new[] { a, (a.X, n.Y), n },
        };
        if (Math.Abs(mx - a.X) > tol && Math.Abs(mx - n.X) > tol) tails.Add([a, (mx, a.Y), (mx, n.Y), n]);
        if (Math.Abs(my - a.Y) > tol && Math.Abs(my - n.Y) > tol) tails.Add([a, (a.X, my), (n.X, my), n]);

        foreach (var tail in tails)
        {
            var full = pts.Take(k).Concat(tail).ToList();
            if (atStart) full.Reverse();
            yield return SimplifyWirePoints(full);
        }
    }

    /// <summary>
    /// Whether something the drag leaves in place joins the leg from <paramref name="a"/> (exclusive)
    /// to <paramref name="b"/> (inclusive): a stationary pin, another unselected wire's vertex, or a
    /// junction dot, as they stood at drag start. A point a moving pin started on is not stationary —
    /// whatever sits there moves with the pin.
    /// </summary>
    private bool StationaryTapBetween((double X, double Y) a, (double X, double Y) b, string? wireId,
                                      List<(double Ox, double Oy, double Nx, double Ny)> portMoves)
    {
        if (_dragStationaryTaps is null) return false;
        const double tol = SchematicEditModel.ConnectTolerance;
        foreach (var (x, y, owner) in _dragStationaryTaps)
        {
            if (owner is not null && owner == wireId) continue;
            if (SchematicGeometry.CoincidentPoints(x, y, a.X, a.Y, tol)) continue;
            if (!SchematicGeometry.PointOnSegment(x, y, a.X, a.Y, b.X, b.Y, tol)) continue;
            if (portMoves.Any(m => SchematicGeometry.CoincidentPoints(x, y, m.Ox, m.Oy, tol))) continue;
            return true;
        }
        return false;
    }

    /// <summary>Fills <see cref="_dragStationaryTaps"/> from the drag-start state (see its field).</summary>
    private void SnapshotStationaryTaps()
    {
        var taps = new List<(double X, double Y, string? WireId)>();
        foreach (var comp in EditModel.Components)
        {
            if (_dragStartCompPositions is not null && _dragStartCompPositions.ContainsKey(comp.Id)) continue;
            var defs = _dragPortDefs is not null && _dragPortDefs.TryGetValue(comp.Id, out var snapped)
                ? snapped
                : EditModel.PortDefsOf(comp);
            foreach (var def in defs)
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (x, y) = SchematicGeometry.LocalToWorld(def.LocalX, def.LocalY,
                                                            comp.X, comp.Y, comp.Rotation, comp.MirrorX);
                taps.Add((x, y, null));
            }
        }
        if (_dragUnselectedWirePoints is not null)
            foreach (var (id, pts) in _dragUnselectedWirePoints)
                foreach (var (x, y) in pts) taps.Add((x, y, id));
        foreach (var d in EditModel.Dots) taps.Add((d.X, d.Y, null));
        _dragStationaryTaps = taps;
    }

    /// <summary>
    /// Stubs that keep a MID-SPAN tap connected when the tapping pin is dragged off the wire, or
    /// null when every tap on this wire survived the drag.
    ///
    /// <para><b>The wire is not re-routed to chase the pin</b> — that is what the removed
    /// <c>RouteBodyFollow</c> did, and it drags a run the user placed, plus everything else tapping
    /// that run, on behalf of a part with no claim on either of its ends. Two capacitors sharing a horizontal wire, one
    /// nudged down, used to bend the wire down at the far capacitor's pin instead of the moved part
    /// simply growing a lead. The moved part grows the lead instead, which is what the segment-drag
    /// path already does for the same situation (<see cref="BuildInteriorPortStubs"/>).</para>
    ///
    /// <para><paramref name="orig"/> is where the wire was at press — the only geometry that can say
    /// a pin was tapping it — and <paramref name="now"/> is where it is after any endpoint-follow.
    /// A tap is only rebuilt when the pin has left <paramref name="now"/> entirely: a pin that slid
    /// ALONG the wire, or that the follow's own re-route happens to still pass through, keeps the
    /// contact it already has and gets no stub.</para>
    ///
    /// <para>The stub leaves the wire at a right angle, from the foot of the perpendicular dropped
    /// onto the nearest segment — so it never runs ALONG the wire it is joining, where the two would
    /// be one indistinguishable line on screen.</para>
    /// </summary>
    private static List<IReadOnlyList<(double X, double Y)>>? BuildTapStubs(
        IReadOnlyList<(double X, double Y)> orig,
        IReadOnlyList<(double X, double Y)> now,
        List<(double Ox, double Oy, double Nx, double Ny)> portMoves)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        if (orig.Count < 2 || now.Count < 2) return null;
        List<IReadOnlyList<(double X, double Y)>>? stubs = null;

        foreach (var (ox, oy, nx, ny) in portMoves)
        {
            // A tap is a pin on a segment's interior OR on a corner: a corner is neither an
            // endpoint (so nothing follows it) nor any segment's interior, and a pin that left one
            // used to be left open with no stub (field report, 2026-10-10).
            bool tapped = false;
            for (int si = 0; si < orig.Count - 1 && !tapped; si++)
                tapped = SchematicGeometry.PointOnSegmentInterior(
                    ox, oy, orig[si].X, orig[si].Y, orig[si + 1].X, orig[si + 1].Y, tol);
            for (int vi = 1; vi < orig.Count - 1 && !tapped; vi++)
                tapped = SchematicGeometry.CoincidentPoints(ox, oy, orig[vi].X, orig[vi].Y, tol);
            if (!tapped) continue;                       // this pin was not tapping this wire

            bool stillOn = false;
            for (int si = 0; si < now.Count - 1 && !stillOn; si++)
                stillOn = SchematicGeometry.PointOnSegment(
                    nx, ny, now[si].X, now[si].Y, now[si + 1].X, now[si + 1].Y, tol);
            if (stillOn) continue;                       // the contact survived — nothing to draw

            // Nearest segment of the wire as it now stands, and the foot of the perpendicular on it.
            int    best     = 0;
            double bestDsq  = double.PositiveInfinity;
            (double X, double Y) foot = now[0];
            for (int si = 0; si < now.Count - 1; si++)
            {
                var (ax, ay) = now[si];
                var (bx, by) = now[si + 1];
                double sx = bx - ax, sy = by - ay;
                double lenSq = sx * sx + sy * sy;
                double t = lenSq < 1e-10 ? 0.0 : Math.Clamp(((nx - ax) * sx + (ny - ay) * sy) / lenSq, 0.0, 1.0);
                double cx = ax + t * sx, cy = ay + t * sy;
                double dsq = (nx - cx) * (nx - cx) + (ny - cy) * (ny - cy);
                if (dsq < bestDsq) { bestDsq = dsq; best = si; foot = (cx, cy); }
            }

            bool segH = Math.Abs(now[best + 1].Y - now[best].Y) < 1e-6;
            var route = WireGeometry.NormalizePoints(segH
                ? [foot, (foot.X, ny), (nx, ny)]         // leave a horizontal run vertically
                : [foot, (nx, foot.Y), (nx, ny)]);       // and a vertical run horizontally
            if (route.Count < 2) continue;
            (stubs ??= []).Add(route);
        }
        return stubs;
    }

    private static void RestoreWirePoints(EditableWire wire, IReadOnlyList<(double X, double Y)> pts)
    {
        wire.Points.Clear();
        wire.Points.AddRange(pts);
    }

    /// <summary>
    /// Fast drag tick update: writes position overrides into the overlay (O(k) for k moved objects)
    /// so the renderer draws at new positions without rebuilding the 10k-item SchematicModel.
    /// Connectivity and spatial-index rebuild are deferred to drag-end.
    /// </summary>
    private void UpdateDragOverlay()
    {
        // Component position overrides (O(k))
        Dictionary<string, (double X, double Y)>? compOverrides = null;
        if (_dragStartCompPositions is { Count: > 0 })
        {
            compOverrides = new(_dragStartCompPositions.Count);
            foreach (var id in _dragStartCompPositions.Keys)
            {
                var comp = EditModel.FindComponent(id);
                if (comp is not null)
                    compOverrides[id] = (comp.X, comp.Y);
            }
        }

        // Wire point overrides: selected wires + follow-wires (O(k))
        Dictionary<string, IReadOnlyList<(double X, double Y)>>? wireOverrides = null;
        bool hasWireDrag = (_dragWireInfo is { Count: > 0 }) || (_dragUnselectedWirePoints is { Count: > 0 });
        if (hasWireDrag)
        {
            wireOverrides = new();
            if (_dragWireInfo is not null)
            {
                foreach (var id in _dragWireInfo.Keys)
                {
                    var wire = EditModel.FindWire(id);
                    if (wire is not null)
                        wireOverrides[id] = wire.Points.ToList();
                }
            }
            if (_dragUnselectedWirePoints is not null)
            {
                foreach (var wire in EditModel.Wires)
                {
                    if (!_dragUnselectedWirePoints.ContainsKey(wire.Id)) continue;
                    wireOverrides[wire.Id] = wire.Points.ToList();
                }
            }
        }

        // Layer 3: live preview wires for separating pin-on-pin contacts.
        // MovingPortIndex is the slot into the snapshotted PortDefsOf array; use snapshot for perf.
        List<IReadOnlyList<(double X, double Y)>>? popPreviews = null;
        if (_dragPinOnPinContacts is { Count: > 0 } && _dragStartCompPositions is { Count: > 0 })
        {
            const double tol = SchematicEditModel.ConnectTolerance;
            foreach (var contact in _dragPinOnPinContacts)
            {
                var comp = EditModel.FindComponent(contact.MovingCompId);
                if (comp is null) continue;
                var defs = _dragPortDefs is not null && _dragPortDefs.TryGetValue(contact.MovingCompId, out var snapDefs)
                    ? snapDefs
                    : EditModel.PortDefsOf(comp);
                if (contact.MovingPortIndex >= defs.Count) continue;
                var def = defs[contact.MovingPortIndex];
                var (nx, ny) = SchematicGeometry.LocalToWorld(
                    def.LocalX, def.LocalY,
                    comp.X, comp.Y, comp.Rotation, comp.MirrorX);
                if (SchematicGeometry.CoincidentPoints(nx, ny, contact.StationaryX, contact.StationaryY, tol))
                    continue;
                popPreviews ??= [];
                popPreviews.Add(PinOnPinRoute(contact.StationaryX, contact.StationaryY, nx, ny));
            }
        }

        // A mid-span tap that has left its wire previews the same way — the stub the commit will
        // create, drawn from the geometry the commit reads, so the two cannot disagree.
        if (_dragTapStubs is { Count: > 0 })
        {
            popPreviews ??= [];
            popPreviews.AddRange(_dragTapStubs);
        }

        // Canvas-object position + size overrides (drag and resize paths).
        Dictionary<string, (double X, double Y, double W, double H)>? objOverrides = null;
        if (_isObjResizing && _resizeObjId is not null)
        {
            var bm = EditModel.FindCanvasObject(_resizeObjId);
            if (bm is not null)
                objOverrides = new(1)
                {
                    [_resizeObjId] = DragBox(bm)
                };
        }
        else if (_dragStartObjPositions is { Count: > 0 })
        {
            objOverrides = new(_dragStartObjPositions.Count);
            foreach (var id in _dragStartObjPositions.Keys)
            {
                var bm = EditModel.FindCanvasObject(id);
                if (bm is not null)
                    objOverrides[id] = DragBox(bm);
            }
        }

        var (dupGhosts, dupGhostWires, dupGhostRects, dupGhostShapes) = BuildDuplicateGhosts();

        // Computed AFTER popPreviews, because a route the commit is about to create counts as a
        // connection for this frame — see LiveConnectivity.
        var liveConn = LiveConnectivity(popPreviews);

        // Push overlay update — canvas watches Overlay property change → InvalidateVisual().
        // No BuildRenderModel() call.
        Overlay = new SchematicOverlay
        {
            SelectedComponentIds     = Selection.GetSelectedComponentIds(EditModel).ToHashSet(),
            SelectedWireIds          = Selection.GetSelectedWireIds(EditModel).ToHashSet(),
            SelectedCanvasObjIds     = Selection.GetSelectedCanvasObjectIds(EditModel).ToHashSet(),
            SelectedWireSegments     = Selection.GetSelectedSegments(EditModel).ToHashSet(),
            ComponentDragPositions   = compOverrides,
            WireDragPoints           = wireOverrides,
            NetLabelDragPositions    = WithLabelRiders(BuildNetLabelDragPositions(wireOverrides)),
            PinOnPinPreviewWires     = popPreviews,
            ConnectionDotsOverride   = liveConn.Dots,
            LivePortConnected        = liveConn.Port,
            LiveWireEndpointConnected = liveConn.Endpoint,
            CanvasObjectDragPositions = objOverrides,
            // Moves and resizes change the picture live, so its handles follow it from the model.
            CanvasObjectScaleBox      = PictureScaleBox(
                                            Selection.GetSelectedComponentIds(EditModel),
                                            Selection.GetSelectedWireIds(EditModel),
                                            Selection.GetSelectedCanvasObjectIds(EditModel)),
            DuplicateGhosts           = dupGhosts,
            DuplicateGhostWires       = dupGhostWires,
            DuplicateGhostRects       = dupGhostRects,
            DuplicateGhostShapes      = dupGhostShapes,
        };
    }

    /// <summary>
    /// The ghost a duplicate drag shows: the selection redrawn at the copy's offset, leaving the
    /// originals to render normally where they are. Built from the START positions and the ONE
    /// group delta the commit will use, so the picture the user is aiming with is the geometry that
    /// lands — the failure this avoids is a ghost drawn from live positions that the originals were
    /// simultaneously being restored to, which is a half-tick disagreement nobody can debug from a
    /// screenshot.
    /// </summary>
    private (List<PlacementGhost>? Ghosts,
             List<IReadOnlyList<(double X, double Y)>>? Wires,
             List<(double X, double Y, double W, double H)>? Rects,
             List<SchematicShape>? Shapes) BuildDuplicateGhosts()
    {
        if (!DuplicateDragArmed) return (null, null, null, null);
        var (dx, dy) = _duplicateDragDelta;
        if (dx == 0 && dy == 0) return (null, null, null, null);

        List<PlacementGhost>? ghosts = null;
        if (_dragStartCompPositions is { Count: > 0 } && RenderModel is not null)
        {
            ghosts = new List<PlacementGhost>(_dragStartCompPositions.Count);
            foreach (var (id, start) in _dragStartCompPositions)
            {
                var rc = RenderModel.Components.FirstOrDefault(c => c.Id == id);
                if (rc is null) continue;

                // The resolved artwork, by the same precedence the renderer itself uses for a
                // committed component: a per-instance symbol first, then a resolved cell's
                // primitives, then the built-in glyph the ghost record falls back to on its own.
                var prims = rc.InstanceSymbol?.Primitives ?? rc.CellRefPrimitives;
                var pins  = rc.InstanceSymbol?.Pins;

                ghosts.Add(new PlacementGhost(
                    EditModel.SnapToGrid(start.X) + dx, EditModel.SnapToGrid(start.Y) + dy,
                    rc.Symbol, rc.Rotation, rc.MirrorX, rc.Ports.Count, prims, pins));
            }
        }

        List<IReadOnlyList<(double X, double Y)>>? wires = null;
        if (_dragWireInfo is { Count: > 0 })
        {
            wires = new List<IReadOnlyList<(double X, double Y)>>(_dragWireInfo.Count);
            foreach (var (_, info) in _dragWireInfo)
                wires.Add(info.StartPoints.Select(pt => (pt.X + dx, pt.Y + dy)).ToList());
        }

        List<(double X, double Y, double W, double H)>? rects = null;
        List<SchematicShape>? shapes = null;
        if (_dragStartObjPositions is { Count: > 0 })
        {
            rects = new List<(double, double, double, double)>(_dragStartObjPositions.Count);
            foreach (var (id, start) in _dragStartObjPositions)
            {
                var o = EditModel.FindCanvasObject(id);
                if (o is EditablePrimitive p)
                {
                    var copy = (EditablePrimitive)p.Clone();
                    copy.MoveTo(start.X + dx, start.Y + dy);
                    (shapes ??= []).Add(copy.ToShape());
                    continue;
                }
                if (o is not EditableBitmap bm) continue;
                rects.Add((start.X + dx - bm.Width / 2.0, start.Y + dy - bm.Height / 2.0,
                           bm.Width, bm.Height));
            }
        }

        return (ghosts, wires, rects, shapes);
    }

    // Live connection dots for the drag preview. The drag mutates EditModel geometry live, so a
    // fresh O(N) connectivity pass yields dots at the moved positions. Gated by schematic size:
    // above the cap, the per-tick O(N) pass would risk the 10k frame budget (the locked perf
    // rule), so dots simply snap into place at drag-end (BuildRenderModel) as before.
    private const int LiveDotMaxObjects = 1500;
    private IReadOnlyList<SchematicDot>? LiveConnectionDots()
        => (EditModel.Wires.Count + EditModel.Components.Count) <= LiveDotMaxObjects
            ? EditModel.ComputeConnectionDots()
            : null;

    /// <summary>
    /// The junction dots AND the two live connection tests for this frame of a drag — one pass, so
    /// the dots a frame draws and the port markers it draws cannot disagree.
    ///
    /// <para><paramref name="previewWires"/> are the routes the COMMIT is going to create — a
    /// separating pin-on-pin contact's auto-wire, a mid-span tap's stub. They are not in the model
    /// yet, so a live test would call both of their ends unconnected and every such drag would flash
    /// red for its whole length and go green the instant the user let go. Their points count as
    /// connections here, which is what they are about to be.</para>
    ///
    /// <para>All three come back null past <see cref="LiveDotMaxObjects"/>, and the renderer falls
    /// back to the render model's own (deferred) answer — the behaviour every drag had before.</para>
    /// </summary>
    private (IReadOnlyList<SchematicDot>? Dots,
             Func<double, double, bool>? Port,
             Func<double, double, bool>? Endpoint)
        LiveConnectivity(IReadOnlyList<IReadOnlyList<(double X, double Y)>>? previewWires = null)
    {
        if (EditModel.Wires.Count + EditModel.Components.Count > LiveDotMaxObjects)
            return (null, null, null);

        var live = EditModel.ComputeLiveConnectivity();
        if (previewWires is null || previewWires.Count == 0)
            return (live.Dots, live.IsPortConnected, live.IsWireEndpointConnected);

        double gs  = EditModel.GridSize;
        var    key = new HashSet<(long, long)>();
        foreach (var pts in previewWires)
            foreach (var (x, y) in pts)
                key.Add(((long)Math.Round(x / gs), (long)Math.Round(y / gs)));

        bool OnPreview(double x, double y)
            => key.Contains(((long)Math.Round(x / gs), (long)Math.Round(y / gs)));

        return (live.Dots,
                (x, y) => live.IsPortConnected(x, y)         || OnPreview(x, y),
                (x, y) => live.IsWireEndpointConnected(x, y) || OnPreview(x, y));
    }

    /// <summary>
    /// Live draw positions for anchored net labels whose owner wire is among <paramref name="livePts"/>
    /// (the drag's live wire points), computed from the moving segment geometry so labels track their
    /// wire during a drag. Null when no anchored label sits on a dragged wire.
    /// </summary>
    private IReadOnlyDictionary<string, (double X, double Y)>? BuildNetLabelDragPositions(
        IReadOnlyDictionary<string, IReadOnlyList<(double X, double Y)>>? livePts)
    {
        if (livePts is null || livePts.Count == 0 || EditModel.NetLabels.Count == 0) return null;
        Dictionary<string, (double X, double Y)>? result = null;
        foreach (var lbl in EditModel.NetLabels)
        {
            if (!lbl.IsAnchored) continue;
            if (!livePts.TryGetValue(lbl.OwnerWireId, out var pts)) continue;
            if (lbl.SegmentIndex < 0 || lbl.SegmentIndex >= pts.Count - 1) continue;
            var (ax, ay) = pts[lbl.SegmentIndex];
            var (bx, by) = pts[lbl.SegmentIndex + 1];
            double fx = ax + lbl.AlongT * (bx - ax);
            double fy = ay + lbl.AlongT * (by - ay);
            (result ??= [])[lbl.Id] = (fx + lbl.OffsetX, fy + lbl.OffsetY);
        }
        return result;
    }

    /// <summary><paramref name="positions"/> plus where each label riding a dragged pin is drawn this frame: moved by
    /// as much as its part has.</summary>
    private IReadOnlyDictionary<string, (double X, double Y)>? WithLabelRiders(
        IReadOnlyDictionary<string, (double X, double Y)>? positions)
    {
        if (_dragLabelRiders is not { Count: > 0 } || _dragStartCompPositions is null) return positions;
        var result = positions is null ? new Dictionary<string, (double X, double Y)>() : new Dictionary<string, (double X, double Y)>(positions);
        foreach (var (label, ownerId) in _dragLabelRiders)
            if (EditModel.FindComponent(ownerId) is { } c && _dragStartCompPositions.TryGetValue(ownerId, out var start))
                result[label.Id] = (label.X + c.X - start.X, label.Y + c.Y - start.Y);
        return result;
    }

    private void ClearDragState()
    {
        _isDragging               = false;
        _dragLabelRiders          = null;
        _dragStartCompPositions   = null;
        _dragWireInfo             = null;
        _dragUnselectedWirePoints = null;
        _dragStationaryTaps       = null;
        _dragTapStubs             = null;
        _dragStartObjPositions    = null;
        _dragPinOnPinContacts     = null;
        _dragPortDefs             = null;
        _isObjResizing            = false;
        _resizeObjId              = null;
        _wireSlideMinDx = double.NegativeInfinity; _wireSlideMaxDx = double.PositiveInfinity;
        _wireSlideMinDy = double.NegativeInfinity; _wireSlideMaxDy = double.PositiveInfinity;
        SetDuplicateDragArmed(false, 0, 0);   // R-dup-1: the copy disarms with the drag that armed it
    }

    /// <summary>
    /// Clamps a whole-wire drag delta to the slide bounds computed at press, so a stationary tap on
    /// a dragged free wire's body never slides off the end. No-op (±∞ bounds) when no dragged wire
    /// has such a tap. An over-constrained axis (lo &gt; hi) collapses to 0 — no motion on that axis.
    /// </summary>
    private (double DX, double DY) ApplyWireSlideClamp(double dx, double dy)
    {
        double cx = _wireSlideMinDx > _wireSlideMaxDx ? 0.0 : Math.Clamp(dx, _wireSlideMinDx, _wireSlideMaxDx);
        double cy = _wireSlideMinDy > _wireSlideMaxDy ? 0.0 : Math.Clamp(dy, _wireSlideMinDy, _wireSlideMaxDy);
        return (cx, cy);
    }

    /// <summary>
    /// Slide bounds for rigidly translating <paramref name="startPoints"/> (a free wire) such that
    /// every STATIONARY tap on its body stays on the wire — another (unselected) wire's endpoint
    /// T-ing onto it, or an unselected component/cell port lying on it. For an axis-aligned tapped
    /// segment the perpendicular delta is pinned (≈ the tap stays on the line) and the parallel delta
    /// is bounded to the segment's extent (the tap stops at an endpoint). Returns (±∞) when the wire
    /// has no body tap. Cell-ref-aware via PortDefsOf; detached ports are not connections.
    /// </summary>
    private (double MinDx, double MaxDx, double MinDy, double MaxDy) ComputeWireSlideClamp(
        IReadOnlyList<(double X, double Y)> startPoints)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        double minDx = double.NegativeInfinity, maxDx = double.PositiveInfinity;
        double minDy = double.NegativeInfinity, maxDy = double.PositiveInfinity;

        for (int k = 0; k < startPoints.Count - 1; k++)
        {
            var a = startPoints[k];
            var b = startPoints[k + 1];
            bool vertical = Math.Abs(b.X - a.X) < Math.Abs(b.Y - a.Y);
            double lo = vertical ? Math.Min(a.Y, b.Y) : Math.Min(a.X, b.X);
            double hi = vertical ? Math.Max(a.Y, b.Y) : Math.Max(a.X, b.X);

            void AddTap(double jx, double jy)
            {
                if (vertical)
                {
                    minDx = Math.Max(minDx, jx - a.X); maxDx = Math.Min(maxDx, jx - a.X);   // pin ⊥ (x)
                    minDy = Math.Max(minDy, jy - hi);  maxDy = Math.Min(maxDy, jy - lo);    // bound ∥ (y)
                }
                else
                {
                    minDy = Math.Max(minDy, jy - a.Y); maxDy = Math.Min(maxDy, jy - a.Y);   // pin ⊥ (y)
                    minDx = Math.Max(minDx, jx - hi);  maxDx = Math.Min(maxDx, jx - lo);    // bound ∥ (x)
                }
            }

            // (a) Unselected wires' endpoints tapping this segment's interior (T-junctions).
            foreach (var other in EditModel.Wires)
            {
                if (Selection.IsSelected(other.Id) || other.Points.Count == 0) continue;
                int last = other.Points.Count - 1;
                var p0 = other.Points[0];
                var pN = other.Points[last];
                if (SchematicGeometry.PointOnSegmentInterior(p0.X, p0.Y, a.X, a.Y, b.X, b.Y, tol))
                    AddTap(p0.X, p0.Y);
                if (last != 0 && SchematicGeometry.PointOnSegmentInterior(pN.X, pN.Y, a.X, a.Y, b.X, b.Y, tol))
                    AddTap(pN.X, pN.Y);
            }
            // (b) Unselected component/cell ports lying on this segment's interior.
            foreach (var comp in EditModel.Components)
            {
                if (Selection.IsSelected(comp.Id)) continue;
                // A probe resting on the wire does not bound its slide: pulling a wire out from
                // under a probe is the same gesture as pulling the probe off the wire, and clamping
                // it would make a wire the user grabbed refuse to move for no visible reason.
                if (ComponentTypeRegistry.DetachesFreely(comp.Symbol)) continue;
                foreach (var def in EditModel.PortDefsOf(comp))
                {
                    if (comp.IsPortDetached(def.PortIndex)) continue;
                    var (px, py) = EditModel.PortWorldOf(comp, def);
                    if (SchematicGeometry.PointOnSegmentInterior(px, py, a.X, a.Y, b.X, b.Y, tol))
                        AddTap(px, py);
                }
            }
        }
        return (minDx, maxDx, minDy, maxDy);
    }

    /// <summary>
    /// Headless oracle entry point: commits a drag of the current Selection by (dx, dy).
    /// Runs the identical commit path a real UI drag uses (snapshot + commit, no axis lock).
    /// For use only by oracle tests; not part of the normal UI interaction flow.
    /// </summary>
    /// <summary>
    /// Alt + double-click on a wire: selects the run of wiring through the clicked point, up to the
    /// component pins (<see cref="WireRunSelector"/>). False when <paramref name="wireId"/> names no wire.
    /// </summary>
    public bool SelectWireRun(string wireId, double wx, double wy)
    {
        if (EditModel.FindWire(wireId) is not { } wire) return false;
        var run = WireRunSelector.RunAt(EditModel, wire, wx, wy);
        if (run.Count == 0) return false;
        Selection.SelectSegments(run.Select(r => (r.WireId, r.SegmentIndex, r.Span)));
        return true;
    }

    internal void SimulateDragCommit(double dx, double dy)
    {
        _dragStartWorldX = 0;
        _dragStartWorldY = 0;
        SnapshotDragStartPositions();
        _isDragging = true;
        CommitDragAsCommand(dx, dy, KeyModifiers.None);
        ClearDragState();
    }

    /// <summary>
    /// Headless oracle entry point: runs the drag's snapshot and one MOVE tick, and leaves the
    /// gesture OPEN — so a test can read the <see cref="Overlay"/> a real drag is showing partway
    /// through, which is where the live connection state lives. Call
    /// <see cref="SimulateDragAbandon"/> when done.
    ///
    /// <para>It goes through <c>HandleSelectDrag</c> rather than reproducing it, for the same reason
    /// <see cref="SimulateDragCommit"/> goes through the commit: an oracle that re-implements the
    /// path it is testing measures the copy.</para>
    /// </summary>
    internal void SimulateDragTo(double dx, double dy)
    {
        _dragStartWorldX = 0;
        _dragStartWorldY = 0;
        SnapshotDragStartPositions();
        HandleSelectDrag(dx, dy, KeyModifiers.None);
    }

    /// <summary>Drops an open <see cref="SimulateDragTo"/> without committing it. The model keeps
    /// whatever the live tick moved — which is what a test inspecting mid-drag state wants.</summary>
    internal void SimulateDragAbandon() => ClearDragState();

    // ── Per-segment wire drag (B2–B5) ─────────────────────────────────────────

    private void ClearSegmentDragState()
    {
        _isSegmentDrag          = false;
        _segmentDragDx          = 0;
        _segmentDragDy          = 0;
        _segmentDragWireId      = null;
        _segmentDragStartPoints = null;
        _segmentDragStems       = null;
        _segmentDragCrossDots   = null;
        _segmentDragInteriorPorts = null;
        _segSlideMin            = double.NegativeInfinity;
        _segSlideMax            = double.PositiveInfinity;
        _segStartSlideExtent    = null;
        _segEndSlideExtent      = null;
    }

    /// <summary>Sequence-equal comparison of two wire point lists (exact, within float epsilon).</summary>
    private static bool SamePoints(
        IReadOnlyList<(double X, double Y)> a, IReadOnlyList<(double X, double Y)> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (Math.Abs(a[i].X - b[i].X) > 1e-6 || Math.Abs(a[i].Y - b[i].Y) > 1e-6) return false;
        return true;
    }

    /// <summary>
    /// Live-applies perpendicular drag to the selected wire segment.
    /// Horizontal segments move only vertically; vertical segments only horizontally (B2).
    /// Pinned outer endpoints re-route via OrthogonalRoute (B3).
    /// </summary>
    private void HandleSegmentDragLive(double wx, double wy)
    {
        if (_segmentDragWireId is null || _segmentDragStartPoints is null) return;

        double rawDx = wx - _dragStartWorldX;
        double rawDy = wy - _dragStartWorldY;

        const double threshold = 3.0;
        if (!_isSegmentDrag && Math.Sqrt(rawDx * rawDx + rawDy * rawDy) < threshold) return;
        _isSegmentDrag = true;

        var wire = EditModel.FindWire(_segmentDragWireId);
        if (wire is null) return;

        int i   = _segmentDragSegmentIndex;
        var pts = _segmentDragStartPoints;
        if (i >= pts.Count - 1) return;

        bool isHoriz = IsSegmentHorizontal(pts[i], pts[i + 1]);
        int  n       = pts.Count;

        // Proposed perpendicular delta (axis-constrained + grid-snapped), before clamping. The whole
        // dragged segment translates by this amount along the perpendicular axis.
        double proposed = isHoriz
            ? EditModel.SnapToGrid(pts[i].Y + rawDy) - pts[i].Y
            : EditModel.SnapToGrid(pts[i].X + rawDx) - pts[i].X;

        // Per-frame slide-vs-bow (Option 2). Start from the press-time pin flags and slide clamp.
        // For a PORT endpoint overlapping a parallel collinear wire: while the drag keeps the
        // endpoint within that wire's extent it SLIDES into a clean T (un-pin + clamp to the wire);
        // once the drag would push it past the wire's end it BOWS (stays pinned, no clamp). Deciding
        // this live — rather than at press — is what lets dragging toward the wire slide and dragging
        // away bow, with no locking and no overlapping L.
        bool   effStartPinned = _segmentDragStartPinned;
        bool   effEndPinned   = _segmentDragEndPinned;
        double clampLo = _segSlideMin, clampHi = _segSlideMax;

        void ResolveSlide((double Lo, double Hi)? ext, int ptIdx, ref bool effPinned)
        {
            if (ext is not { } se) return;
            double e   = isHoriz ? pts[ptIdx].Y : pts[ptIdx].X;
            double iLo = Math.Min(se.Lo - e, se.Hi - e);
            double iHi = Math.Max(se.Lo - e, se.Hi - e);
            const double eps = 1e-6;
            if (proposed >= iLo - eps && proposed <= iHi + eps)
            {
                effPinned = false;                       // on the wire → slide into a clean T
                clampLo = Math.Max(clampLo, iLo);
                clampHi = Math.Min(clampHi, iHi);
            }
            // else: off the wire's end → keep pinned (bow); this wire contributes no clamp.
        }
        ResolveSlide(_segStartSlideExtent, 0,     ref effStartPinned);
        ResolveSlide(_segEndSlideExtent,   n - 1, ref effEndPinned);

        double clamped = Math.Clamp(proposed, clampLo, clampHi);
        double dx = isHoriz ? 0 : clamped;
        double dy = isHoriz ? clamped : 0;
        _segmentDragDx = dx;
        _segmentDragDy = dy;

        // Simplify LIVE (same cleanup as commit) so redundant collinear runs / zero-length jogs are
        // collapsed as the drag brings geometry back into line — otherwise segments (and their
        // junction dots) appear stacked exactly over existing ones, which reads as a bug.
        var newPts = SimplifyWirePoints(ComputeSegmentDragPoints(pts, i, dx, dy,
            effStartPinned, effEndPinned));

        wire.Points.Clear();
        wire.Points.AddRange(newPts);

        var wireDragPoints = new Dictionary<string, IReadOnlyList<(double X, double Y)>>
        {
            [_segmentDragWireId] = wire.Points.ToList(),
        };

        // Stem / vertex follow. The dragged segment's body always translates by the perpendicular
        // delta (even when an outer end is pinned — jogs absorb that at the ends), so every wire
        // connected ON the segment moves by that same delta to stay attached: a stem T-ed onto its
        // interior, and a wire joined at one of its moving vertices. Re-route keeps each follower
        // orthogonal with its far (anchored) end fixed. This is what keeps T/corner connections
        // from breaking as the segment moves.
        if (_segmentDragStems is { Count: > 0 })
        {
            foreach (var stem in _segmentDragStems)
            {
                var routed = SimplifyWirePoints(RouteStem(stem, dx, dy));
                stem.Wire.Points.Clear();
                stem.Wire.Points.AddRange(routed);
                wireDragPoints[stem.Wire.Id] = routed;
            }
        }

        // Crossing dots ride the segment by the same delta (live LiveConnectionDots() re-renders
        // them at the moved crossing). If the drag carries the wire off the crossed wire entirely,
        // the dot stops being a crossing and is removed by re-validation at commit.
        if (_segmentDragCrossDots is { Count: > 0 })
            foreach (var (dot, sx, sy) in _segmentDragCrossDots)
            {
                dot.X = sx + dx;
                dot.Y = sy + dy;
            }

        // Preview the auto-wire stub(s) to any interior pin the segment has moved off of (the real
        // wire is created at commit; this mirrors the pin-on-pin preview, Case 2). Hoisted out of the
        // initializer so the live connection tests can count those stubs as connections.
        var segStubs = BuildInteriorPortStubs(wire.Points);
        var segConn  = LiveConnectivity(segStubs);

        // Fast overlay update — no full BuildRenderModel() per tick (B4 perf).
        Overlay = new SchematicOverlay
        {
            SelectedWireSegments = Selection.GetSelectedSegments(EditModel).ToHashSet(),
            SelectedComponentIds = Selection.GetSelectedComponentIds(EditModel).ToHashSet(),
            SelectedWireIds      = Selection.GetSelectedWireIds(EditModel).ToHashSet(),
            SelectedCanvasObjIds = Selection.GetSelectedCanvasObjectIds(EditModel).ToHashSet(),
            WireDragPoints       = wireDragPoints,
            NetLabelDragPositions = WithSegmentDragLabels(BuildNetLabelDragPositions(wireDragPoints)),
            // Preview the auto-wire stub(s) to any interior pin the segment has moved off of (the
            // real wire is created at commit; this mirrors the pin-on-pin preview, Case 2).
            PinOnPinPreviewWires = segStubs,
            ConnectionDotsOverride = segConn.Dots,
            LivePortConnected      = segConn.Port,
            LiveWireEndpointConnected = segConn.Endpoint,
        };
    }

    /// <summary>
    /// Finds wires whose endpoint sits on the dragged segment (a)-(b) and so must follow it to keep
    /// their connection. This is any other wire ending on the segment's INTERIOR (a T-junction) or
    /// coincident with one of the segment's MOVING vertices (a corner/endpoint junction —
    /// <paramref name="aMoves"/>/<paramref name="bMoves"/> say which vertices actually move; a
    /// pinned outer vertex is held fixed, so wires there stay put and are excluded). Picks one
    /// junction end per follower (start preferred); the other end is the anchored far end.
    /// </summary>
    private List<StemFollow> FindStemsOnSegment(
        string throughWireId, (double X, double Y) a, (double X, double Y) b,
        bool aMoves, bool bMoves)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        bool OnMovingPartOfSegment((double X, double Y) p)
            => SchematicGeometry.PointOnSegmentInterior(p.X, p.Y, a.X, a.Y, b.X, b.Y, tol)
            || (aMoves && SchematicGeometry.CoincidentPoints(p.X, p.Y, a.X, a.Y, tol))
            || (bMoves && SchematicGeometry.CoincidentPoints(p.X, p.Y, b.X, b.Y, tol));

        var stems = new List<StemFollow>();
        foreach (var w in EditModel.Wires)
        {
            if (w.Id == throughWireId || w.Points.Count < 2) continue;
            var p0 = w.Points[0];
            var pN = w.Points[^1];
            bool startOn = OnMovingPartOfSegment(p0);
            bool endOn   = !startOn && OnMovingPartOfSegment(pN);
            if (!startOn && !endOn) continue;
            var junction = startOn ? p0 : pN;
            var far      = startOn ? pN : p0;
            // A wire whose junction sits on a stationary component/cell pin is anchored there by
            // that pin — following the dragged segment would drag this wire off the pin and break
            // the pin's connection (the rubber-band invariant). Leave it put: the dragged vertex
            // moving away then lands on this wire's body (forming a fresh T) or stays joined via a
            // shared endpoint, so nothing is orphaned.
            if (JointCoincidesWithPort(junction.X, junction.Y)) continue;
            stems.Add(new StemFollow(w, startOn, junction, far, w.Points.ToList()));
        }
        return stems;
    }

    /// <summary>User junction dots on the dragged segment's interior (crossing dots), with their
    /// original positions — they ride the segment so the cross connection survives the move.</summary>
    private List<(EditableDot Dot, double StartX, double StartY)> FindDotsOnSegment(
        (double X, double Y) a, (double X, double Y) b)
    {
        var list = new List<(EditableDot, double, double)>();
        foreach (var d in EditModel.Dots)
            if (SchematicGeometry.PointOnSegmentInterior(
                    d.X, d.Y, a.X, a.Y, b.X, b.Y, SchematicEditModel.ConnectTolerance))
                list.Add((d, d.X, d.Y));
        return list;
    }

    /// <summary>Stationary component/cell PINS lying strictly on the dragged segment's interior
    /// (cell-ref-aware via PortDefsOf). As the segment moves the wire must keep passing through each
    /// one or the pin's connection breaks (rubber-band invariant). Endpoint coincidences are excluded
    /// — a pin at a moving outer vertex is handled by endpoint pinning. Detached ports are skipped
    /// (they are not connections).</summary>
    private List<(double X, double Y)> FindPortsOnSegmentInterior(
        (double X, double Y) a, (double X, double Y) b)
    {
        var list = new List<(double X, double Y)>();
        foreach (var comp in EditModel.Components)
            foreach (var def in EditModel.PortDefsOf(comp))
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (px, py) = EditModel.PortWorldOf(comp, def);
                if (SchematicGeometry.PointOnSegmentInterior(
                        px, py, a.X, a.Y, b.X, b.Y, SchematicEditModel.ConnectTolerance))
                    list.Add((px, py));
            }
        return list;
    }

    /// <summary>Re-routes a stem after its junction endpoint moves by the perpendicular delta,
    /// keeping the far end fixed and the wire orthogonal (preserving point order).</summary>
    private static IReadOnlyList<(double X, double Y)> RouteStem(StemFollow stem, double dx, double dy)
    {
        double jx = stem.JunctionPt.X + dx, jy = stem.JunctionPt.Y + dy;
        // The junction's own segment runs along the move: only that segment changes length, so the
        // rest of the wire — every bend — stays exactly as drawn. (Re-routing would replace a bent
        // follower with a bare L to its far end.)
        var sp = stem.StartPoints;
        if (sp.Count >= 2)
        {
            int jIdx = stem.JunctionAtStart ? 0 : sp.Count - 1;
            var adj  = stem.JunctionAtStart ? sp[1] : sp[^2];
            bool alongX = Math.Abs(dy) < 1e-9 && Math.Abs(adj.Y - sp[jIdx].Y) < 1e-6;
            bool alongY = Math.Abs(dx) < 1e-9 && Math.Abs(adj.X - sp[jIdx].X) < 1e-6;
            if (alongX || alongY)
            {
                var pts = sp.ToList();
                pts[jIdx] = (jx, jy);
                return pts;
            }
        }
        return stem.JunctionAtStart
            ? WireGeometry.OrthogonalRoute(jx, jy, stem.FarPt.X, stem.FarPt.Y)
            : WireGeometry.OrthogonalRoute(stem.FarPt.X, stem.FarPt.Y, jx, jy);
    }

    /// <summary>
    /// Returns the point on polyline <paramref name="pts"/> nearest to (px,py): the closest
    /// perpendicular projection onto any segment, clamped to that segment's ends.
    /// </summary>
    private static (double X, double Y) NearestPointOnWire(
        IReadOnlyList<(double X, double Y)> pts, double px, double py)
    {
        double bestDsq = double.PositiveInfinity;
        (double X, double Y) best = pts.Count > 0 ? pts[0] : (px, py);
        for (int k = 0; k < pts.Count - 1; k++)
        {
            var (ax, ay) = pts[k];
            var (bx, by) = pts[k + 1];
            double dx = bx - ax, dy = by - ay;
            double lenSq = dx * dx + dy * dy;
            double t = lenSq < 1e-10 ? 0.0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
            double cx = ax + t * dx, cy = ay + t * dy;
            double dsq = (px - cx) * (px - cx) + (py - cy) * (py - cy);
            if (dsq < bestDsq) { bestDsq = dsq; best = (cx, cy); }
        }
        return best;
    }

    /// <summary>
    /// Builds an auto-wire stub from each stationary interior pin (recorded at press) to the moved
    /// dragged <paramref name="wirePoints"/>, for every pin the wire no longer passes through. Each
    /// stub is an orthogonal route from the pin to the nearest point on the wire, so the pin stays
    /// connected after the segment moves off it — the segment-drag analogue of the pin-on-pin
    /// auto-wire (Case 2). Returns null when no stub is needed. Used for both the live preview and
    /// the committed wires, so they agree exactly.
    /// </summary>
    private List<IReadOnlyList<(double X, double Y)>>? BuildInteriorPortStubs(
        IReadOnlyList<(double X, double Y)> wirePoints)
    {
        if (_segmentDragInteriorPorts is not { Count: > 0 } || wirePoints.Count < 2) return null;
        const double tol = SchematicEditModel.ConnectTolerance;
        List<IReadOnlyList<(double X, double Y)>>? stubs = null;
        foreach (var (px, py) in _segmentDragInteriorPorts)
        {
            // Still on the (moved) wire? then the tap survived — no stub needed.
            bool onWire = false;
            for (int k = 0; k < wirePoints.Count - 1 && !onWire; k++)
                if (SchematicGeometry.PointOnSegment(px, py,
                        wirePoints[k].X, wirePoints[k].Y, wirePoints[k + 1].X, wirePoints[k + 1].Y, tol))
                    onWire = true;
            if (onWire) continue;
            var (nx, ny) = NearestPointOnWire(wirePoints, px, py);
            if (SchematicGeometry.CoincidentPoints(px, py, nx, ny, tol)) continue;   // degenerate
            (stubs ??= []).Add(WireGeometry.OrthogonalRoute(px, py, nx, ny));
        }
        return stubs;
    }

    /// <summary>
    /// Commits the segment drag as a single undoable MoveCommand (B4).
    /// Restores start state so Execute() applies the end state cleanly (B5: deferred connectivity).
    /// Step 4: simplifies the end points (merges collinear segments, drops zero-length ones).
    /// Step 2d: segment selection is preserved through the rebuild (not cleared here).
    /// </summary>
    private void CommitSegmentDragAsCommand()
    {
        if (_segmentDragWireId is null || _segmentDragStartPoints is null) return;
        var wire = EditModel.FindWire(_segmentDragWireId);
        if (wire is null) return;

        // Step 4: simplify end state before committing (collinear merges, zero-length removal).
        var endPoints = SimplifyWirePoints(wire.Points);

        // Check for endpoint merge BEFORE restoring (merge scans other wires for endpoint coincidence).
        int wireIdx  = EditModel.Wires.IndexOf(wire);
        var mergeCmd = TryBuildMergeCommand(wire, endPoints, wireIdx);

        // Fold T-junction stem follows into the same command — their Points were updated live;
        // restore each to its start so MoveCommand.Execute() re-applies the end state. One Undo
        // then restores the through-segment and every stem together.
        var wireSnaps = new List<WireMoveSnapshot>();
        if (_segmentDragStems is not null)
        {
            foreach (var stem in _segmentDragStems)
            {
                var stemEnd = stem.Wire.Points.ToList();
                if (SamePoints(stemEnd, stem.StartPoints)) continue;   // unmoved (pinned/no-op)
                stem.Wire.Points.Clear();
                stem.Wire.Points.AddRange(stem.StartPoints);
                wireSnaps.Add(new WireMoveSnapshot(stem.Wire, stem.StartPoints, stemEnd));
            }
        }

        // Fold crossing-dot follows into the same command — their positions were updated live;
        // restore each so MoveCommand.Execute() re-applies the move. One Undo restores the wire,
        // the stems, and every ridden dot together.
        var dotSnaps = new List<DotMoveSnapshot>();
        if (_segmentDragCrossDots is not null)
            foreach (var (dot, sx, sy) in _segmentDragCrossDots)
            {
                if (Math.Abs(dot.X - sx) < 1e-6 && Math.Abs(dot.Y - sy) < 1e-6) continue;  // unmoved
                double ex = dot.X, ey = dot.Y;
                dot.X = sx; dot.Y = sy;   // restore
                dotSnaps.Add(new DotMoveSnapshot(dot, sx, sy, ex, ey));
            }

        // Restore the dragged wire to start state; MoveCommand.Execute() re-applies the end state.
        wire.Points.Clear();
        wire.Points.AddRange(_segmentDragStartPoints);

        wireSnaps.Insert(0, new WireMoveSnapshot(wire, _segmentDragStartPoints, endPoints));
        var moveCmd = new MoveCommand(EditModel, [], wireSnaps, [], dots: dotSnaps);

        // Auto-wire stubs: any stationary pin that sat on the dragged segment's interior and is no
        // longer on the moved wire gets a connector stub so its connection survives (Case 2 analogue).
        var stubCmds = new List<PlaceWireCommand>();
        if (BuildInteriorPortStubs(endPoints) is { } stubs)
            foreach (var route in stubs)
            {
                var stubWire = new EditableWire();
                stubWire.Points.AddRange(route);
                stubCmds.Add(new PlaceWireCommand(EditModel, stubWire));
            }

        // Compose: move (+ stems/dots) first, then the labels riding the dragged wire back onto the
        // segment they were on (a jog inserted ahead of it renumbers the segments), then the endpoint
        // merge (if any) so it sees correct wire indices and carries those labels, then the stub wires
        // last (independent new geometry). One Undo reverts all.
        IUiCommand finalCmd = moveCmd;
        if (SegmentDragLabelFeet() is { Count: > 0 } feet)
            finalCmd = new CompositeCommand(finalCmd, new NetLabelFollowCommand(EditModel, feet));
        if (mergeCmd is not null) finalCmd = new CompositeCommand(finalCmd, mergeCmd);
        foreach (var sc in stubCmds) finalCmd = new CompositeCommand(finalCmd, sc);

        Execute(finalCmd);
        if (mergeCmd is not null)
        {
            Selection.SelectOne(mergeCmd.MergedWireId);
            Selection.ClearSegmentsSilent();
        }
    }

    /// <summary>
    /// Where each net label anchored to the dragged wire has its FOOT once the drag lands: a label on
    /// the dragged segment moves with it; a label anywhere else stays where it is (a stretched
    /// neighbour keeps its axis, so the foot is still on it, or is clamped onto it by the anchor's
    /// nearest-point projection). Measured on the press-time geometry, so a jog inserted ahead of the
    /// label's segment cannot carry the label onto the jog.
    /// </summary>
    private List<(EditableNetLabel Label, double FootX, double FootY)>? SegmentDragLabelFeet()
    {
        if (_segmentDragWireId is null || _segmentDragStartPoints is not { } pts) return null;
        List<(EditableNetLabel, double, double)>? feet = null;
        foreach (var l in EditModel.NetLabels)
        {
            if (l.OwnerWireId != _segmentDragWireId) continue;
            if (l.SegmentIndex < 0 || l.SegmentIndex >= pts.Count - 1) continue;
            var (ax, ay) = pts[l.SegmentIndex];
            var (bx, by) = pts[l.SegmentIndex + 1];
            double fx = ax + l.AlongT * (bx - ax), fy = ay + l.AlongT * (by - ay);
            if (l.SegmentIndex == _segmentDragSegmentIndex) { fx += _segmentDragDx; fy += _segmentDragDy; }
            (feet ??= []).Add((l, fx, fy));
        }
        return feet;
    }

    /// <summary><paramref name="positions"/> with every label on the segment-dragged wire drawn where
    /// <see cref="SegmentDragLabelFeet"/> puts it, so the preview agrees with what the drop commits.</summary>
    private IReadOnlyDictionary<string, (double X, double Y)>? WithSegmentDragLabels(
        IReadOnlyDictionary<string, (double X, double Y)>? positions)
    {
        if (SegmentDragLabelFeet() is not { Count: > 0 } feet) return positions;
        var result = positions is null
            ? new Dictionary<string, (double X, double Y)>()
            : new Dictionary<string, (double X, double Y)>(positions);
        foreach (var (l, fx, fy) in feet) result[l.Id] = (fx + l.OffsetX, fy + l.OffsetY);
        return result;
    }

    /// <summary>
    /// Computes the new point list after dragging segment[i] by perpendicular (dx,dy).
    /// The dragged segment always translates by the delta; whatever is connected stays put:
    ///  • an interior neighbour stretches to the moved vertex (stays orthogonal);
    ///  • a PINNED outer endpoint is held fixed and a jog (OrthogonalRoute) bridges it to the
    ///    moved segment — so a connected wire bows out instead of detaching or freezing. When BOTH
    ///    outer ends are pinned (a single connected segment), jogs are added at both ends.
    /// Connections are therefore never broken by a segment move (§ rubber-band).
    /// </summary>
    private static IReadOnlyList<(double X, double Y)> ComputeSegmentDragPoints(
        IReadOnlyList<(double X, double Y)> startPoints,
        int i, double dx, double dy,
        bool startPinned, bool endPinned)
    {
        int n = startPoints.Count;
        if (n < 2 || i < 0 || i >= n - 1) return startPoints;

        var movedA = (X: startPoints[i].X     + dx, Y: startPoints[i].Y     + dy);
        var movedB = (X: startPoints[i + 1].X + dx, Y: startPoints[i + 1].Y + dy);

        var result = new List<(double X, double Y)>();

        // Left of the dragged segment (toward pts[0]); ends at the moved segment start.
        if (i == 0)
        {
            if (startPinned)
                result.AddRange(WireGeometry.OrthogonalRoute(
                    startPoints[0].X, startPoints[0].Y, movedA.X, movedA.Y));   // fixed end → jog → movedA
            else
                result.Add(movedA);                                            // free end moves
        }
        else
        {
            for (int k = 0; k < i; k++) result.Add(startPoints[k]);            // unchanged prefix
            result.Add(movedA);                                               // neighbour i-1 stretches to here
        }

        // Right of the dragged segment (toward pts[n-1]); starts at the moved segment end.
        if (i + 1 == n - 1)
        {
            if (endPinned)
                result.AddRange(WireGeometry.OrthogonalRoute(
                    movedB.X, movedB.Y, startPoints[n - 1].X, startPoints[n - 1].Y));   // movedB → jog → fixed end
            else
                result.Add(movedB);
        }
        else
        {
            result.Add(movedB);
            for (int k = i + 2; k < n; k++) result.Add(startPoints[k]);        // unchanged suffix
        }

        return result;
    }

    private static bool IsSegmentHorizontal((double X, double Y) a, (double X, double Y) b)
        => Math.Abs(a.X - b.X) >= Math.Abs(a.Y - b.Y);

    // ── Zoom-box tool ─────────────────────────────────────────────────────────

    private void HandleZoomBoxPress(double wx, double wy)
    {
        _isRubberBanding = true;
        _rbStartX = wx; _rbStartY = wy;
    }

    private void HandleZoomBoxMove(double wx, double wy)
    {
        Overlay = Overlay with
        {
            RubberBand = (Math.Min(_rbStartX, wx), Math.Min(_rbStartY, wy),
                          Math.Abs(wx - _rbStartX), Math.Abs(wy - _rbStartY)),
            RubberBandCrossing = false,
        };
    }

    private void HandleZoomBoxRelease(double wx, double wy)
    {
        _isRubberBanding = false;
        double x0 = Math.Min(_rbStartX, wx), x1 = Math.Max(_rbStartX, wx);
        double y0 = Math.Min(_rbStartY, wy), y1 = Math.Max(_rbStartY, wy);
        Overlay = Overlay with { RubberBand = null };
        if (x1 - x0 > 1 && y1 - y0 > 1)
            ZoomToRectCallback?.Invoke(x0, y0, x1, y1);
        SetSelectTool();
    }

    // ── Move-Labels tool ─────────────────────────────────────────────────────

    private void HandleMoveLabelPress(double wx, double wy, KeyModifiers modifiers)
    {
        switch (_moveLabelPhase)
        {
            case MoveLabelPhase.Picking:
            {
                if (RenderModel is null || SpatialIndex is null) return;
                var hit = SchematicHitTest.Test(EditModel, RenderModel, SpatialIndex, wx, wy, zoom: CanvasZoom);
                // Accept clicks on the component glyph body or any of its text labels.
                // Wire, dot, net-label, and empty-canvas clicks are ignored.
                if (hit.Kind is not (SchematicHitTest.HitKind.Component
                    or SchematicHitTest.HitKind.ComponentType
                    or SchematicHitTest.HitKind.ComponentName
                    or SchematicHitTest.HitKind.ComponentParam
                    or SchematicHitTest.HitKind.ComponentVendorValue
                    or SchematicHitTest.HitKind.ComponentFootprint))
                {
                    _messageSink?.Info("Click on a component or its label to move labels, Esc to cancel");
                    return;
                }
                var comp = EditModel.FindComponent(hit.Id);
                if (comp is null) return;
                _moveLabelComps = [comp];
                _moveLabelRefX  = wx;
                _moveLabelRefY  = wy;
                _moveLabelPhase = MoveLabelPhase.Moving;
                _messageSink?.Info("Click to place labels, Esc to cancel");
                break;
            }
            case MoveLabelPhase.WaitFirstClick:
                _moveLabelRefX  = wx;
                _moveLabelRefY  = wy;
                _moveLabelPhase = MoveLabelPhase.Moving;
                _messageSink?.Info("Click to place labels, Esc to cancel");
                break;
            case MoveLabelPhase.Moving:
                CommitMoveLabels(wx, wy, modifiers);
                break;
        }
    }

    private void HandleMoveLabelMove(double wx, double wy, KeyModifiers modifiers)
    {
        if (_moveLabelPhase != MoveLabelPhase.Moving || _moveLabelComps.Count == 0) return;
        var (dx, dy) = ComputeLabelDelta(wx - _moveLabelRefX, wy - _moveLabelRefY, modifiers);
        var dict = _moveLabelComps.ToDictionary(c => c.Id, _ => (DX: dx, DY: dy));
        Overlay = Overlay with { LabelDragOffsets = dict };
    }

    private void CommitMoveLabels(double wx, double wy, KeyModifiers modifiers)
    {
        var (dx, dy) = ComputeLabelDelta(wx - _moveLabelRefX, wy - _moveLabelRefY, modifiers);
        var snaps = _moveLabelComps.Select(c =>
        {
            // The footprint row (R-fp2-5c) is the last one when it is drawn, so it is part of the
            // block the Move Labels gesture moves. Left out, it would stay where it was while
            // everything else moved.
            int labelCount = 2 + c.LabelParameters().Count() + (c.HasVendorValueRow ? 1 : 0)
                           + (c.FootprintLabelText().Length > 0 ? 1 : 0);
            var oldOffsets = new List<(double DX, double DY)>(c.LabelOffsets);
            // Pad a row added since the last move with the LAST stored offset, not (0,0) — that is
            // where it is already being drawn, and padding with zero would snap it back to the
            // default anchor the moment anything else moved the block.
            while (oldOffsets.Count < labelCount) oldOffsets.Add(SchematicComponent.LabelOffsetAt(oldOffsets, labelCount));
            var newOffsets = oldOffsets.Select(o => (o.DX + dx, o.DY + dy)).ToList();
            return new MoveLabelSnapshot(c, oldOffsets, newOffsets);
        });
        Execute(new MoveLabelsCommand(EditModel, snaps));
        SetSelectTool();
    }

    // ── R-dup-1: Alt during a drag duplicates instead of moving ──────────────────────────────

    /// <summary>True while the in-flight drag is a duplicate drag — the selection stays where it is
    /// and a ghost of the copy follows the cursor. Read by the canvas for the copy cursor.</summary>
    public bool DuplicateDragArmed { get; private set; }

    /// <summary>The offset the copy will land at, quantised ONCE for the whole group rather than
    /// per object. A duplicate has to preserve the relative geometry of what it copies, and snapping
    /// each object independently does not: two components a half-grid apart would land a whole grid
    /// apart. The ghost and the commit both read this, so what is drawn is what lands.</summary>
    private (double DX, double DY) _duplicateDragDelta;

    /// <summary>Is there anything an Alt drag could copy? Drives the duplicate CURSOR, which has to
    /// answer before the press — a copy cursor over an empty selection promises a gesture that would
    /// do nothing.</summary>
    public bool HasDuplicableSelection => !Selection.IsEmpty;

    private void SetDuplicateDragArmed(bool armed, double dx, double dy)
    {
        _duplicateDragDelta = armed
            ? (EditModel.SnapToGrid(dx), EditModel.SnapToGrid(dy))
            : (0, 0);
        if (armed == DuplicateDragArmed) return;
        DuplicateDragArmed = armed;
        OnPropertyChanged(nameof(DuplicateDragArmed));
    }

    /// <summary>Puts everything the drag has been moving back exactly where it started. Exact, not
    /// snapped: re-snapping here would move an off-grid object the user only ever pressed on.</summary>
    private void RestoreDragStartPositions()
    {
        if (_dragStartCompPositions is not null)
            foreach (var (id, start) in _dragStartCompPositions)
                if (EditModel.FindComponent(id) is { } comp) { comp.X = start.X; comp.Y = start.Y; }

        if (_dragWireInfo is not null)
            foreach (var (id, info) in _dragWireInfo)
                if (EditModel.FindWire(id) is { } wire)
                {
                    wire.Points.Clear();
                    foreach (var pt in info.StartPoints) wire.Points.Add(pt);
                }

        if (_dragStartObjPositions is not null)
            foreach (var (id, start) in _dragStartObjPositions)
                if (EditModel.FindCanvasObject(id) is { } obj) obj.MoveTo(start.X, start.Y);

        // Unselected wires that were following a moved port have to come back with them, or the
        // duplicate would leave the originals connected to re-routed stubs.
        UpdateConnectedWireEndpointsLive();
    }

    /// <summary>
    /// The copy this drag would make: clones of the selection, offset by the drag's own delta, added
    /// through the SAME <c>SchematicPasteCommand</c> that paste uses — one undo entry, new ids, and
    /// the copies selected afterwards, none of which a duplicate should decide differently from a
    /// paste. The originals are not touched, so no move command is pushed beside it.
    /// </summary>
    private void CommitDuplicateDrag()
    {
        var (dx, dy) = _duplicateDragDelta;
        if (dx == 0 && dy == 0) return;

        var comps = new List<EditableComponent>();
        if (_dragStartCompPositions is not null)
            foreach (var id in _dragStartCompPositions.Keys)
                if (EditModel.FindComponent(id) is { } c)
                {
                    var nc = c.Clone();
                    nc.X += dx; nc.Y += dy;
                    comps.Add(nc);
                }

        var wires = new List<EditableWire>();
        if (_dragWireInfo is not null)
            foreach (var (id, info) in _dragWireInfo)
                if (EditModel.FindWire(id) is { } w)
                {
                    var nw = w.Clone();
                    nw.Points.Clear();
                    // From the START points, not the live ones: a duplicate copies the wire the user
                    // selected, never whatever shape a half-finished re-route had it in.
                    foreach (var pt in info.StartPoints) nw.Points.Add((pt.X + dx, pt.Y + dy));
                    wires.Add(nw);
                }

        var cobjs = new List<EditableCanvasObject>();
        if (_dragStartObjPositions is not null)
            foreach (var id in _dragStartObjPositions.Keys)
                if (EditModel.FindCanvasObject(id) is { } o)
                {
                    var no = o.Clone();
                    no.MoveTo(no.X + dx, no.Y + dy);
                    cobjs.Add(no);
                }

        if (comps.Count == 0 && wires.Count == 0 && cobjs.Count == 0) return;

        Execute(WithSeriesWireCutsForOne(new SchematicPasteCommand(
            EditModel, comps, wires, cobjs,
            ids => Selection.SetAll(ids),
            sourceGridSize: EditModel.GridSize,
            messageSink: _messageSink), comps, wires, cobjs));
    }

    /// <summary>
    /// Applies Shift axis-lock to a component drag delta.
    /// Components always land on grid (grid snap is applied per-component via SnapToGrid);
    /// no Ctrl bypass is provided — keeping components on-grid is non-negotiable.
    /// </summary>
    private static (double DX, double DY) ApplyDragAxisLock(double rawDx, double rawDy,
                                                             KeyModifiers modifiers = default)
    {
        if (!modifiers.HasFlag(KeyModifiers.Shift)) return (rawDx, rawDy);
        return Math.Abs(rawDy) >= Math.Abs(rawDx)
            ? (0,     rawDy)   // predominantly vertical   — lock X
            : (rawDx, 0);      // predominantly horizontal — lock Y
    }

    /// <summary>
    /// Applies the schematic SnapMode + Shift axis-lock to a raw label drag delta.
    /// SnapMode.None → free; FineGrid → snap to AuthorGridSize (p); ConnectionGrid → snap to GridSize (P).
    /// Ctrl forces free movement regardless of SnapMode. Shift locks to the dominant axis first.
    /// </summary>
    private (double DX, double DY) ComputeLabelDelta(double rawDx, double rawDy, KeyModifiers modifiers)
    {
        bool ctrl  = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);

        double dx = rawDx, dy = rawDy;
        if (shift)
        {
            if (Math.Abs(rawDy) >= Math.Abs(rawDx)) dx = 0;   // predominantly vertical — lock X
            else                                    dy = 0;   // predominantly horizontal — lock Y
        }

        double grid = SnapMode switch
        {
            SnapMode.ConnectionGrid => EditModel.GridSize,        // P
            SnapMode.FineGrid       => EditModel.AuthorGridSize,  // p
            _                       => 0,                          // None → no snap
        };
        if (!ctrl && grid > 0)
        {
            dx = Math.Round(dx / grid) * grid;
            dy = Math.Round(dy / grid) * grid;
        }
        return (dx, dy);
    }

    // ── Wire tool ─────────────────────────────────────────────────────────────

    private void HandleWirePress(double wx, double wy)
    {
        double sx = EditModel.SnapToGrid(wx);
        double sy = EditModel.SnapToGrid(wy);
        // Snap the click to a connection target (priority: port → wire endpoint → wire body) and
        // remember whether we hit one. Landing on any existing wire/port both makes the connection
        // and ends the draw (see below) — the standard "click on a wire to terminate" gesture.
        bool onConnectionTarget = false;
        if (SpatialIndex is not null)
        {
            var (pFound, _, _, px, py) = SchematicHitTest.NearestPort(EditModel, wx, wy, 15);
            if (pFound) { sx = px; sy = py; onConnectionTarget = true; }
            else
            {
                var (eFound, _, _, ex, ey) = SchematicHitTest.NearestWireEndpoint(EditModel, wx, wy, 15);
                if (eFound) { sx = ex; sy = ey; onConnectionTarget = true; }
                else
                {
                    // Lowest-priority snap: project onto a wire's segment body so the endpoint
                    // lands exactly on another wire, forming a T-junction (§5.1). Grid-snapped to
                    // stay consistent; orthogonal grid-aligned wires keep the point on the segment.
                    var (sFound, _, _, segX, segY) = SchematicHitTest.NearestPointOnWireSegment(EditModel, wx, wy, 15);
                    if (sFound) { sx = EditModel.SnapToGrid(segX); sy = EditModel.SnapToGrid(segY); onConnectionTarget = true; }
                }
            }
        }
        if (_wirePoints.Count == 0)
        {
            _wirePoints.Add((sx, sy));
        }
        else
        {
            var lastPt = _wirePoints[_wirePoints.Count - 1];
            var route  = WireGeometry.OrthogonalRoute(lastPt.X, lastPt.Y, sx, sy);
            for (int i = 1; i < route.Count; i++) _wirePoints.Add(route[i]);

            // Merge any collinear continuation into the existing segment (Bug-2 fix).
            // A click collinear with the previous segment produces a redundant interior vertex;
            // NormalizePoints removes it so the polyline stays minimal and alternating H/V.
            var normalized = WireGeometry.NormalizePoints(_wirePoints);
            if (normalized.Count >= 2)
            {
                _wirePoints.Clear();
                _wirePoints.AddRange(normalized);
            }

            // Clicking onto an existing wire (endpoint or body) or a port terminates the draw and
            // makes the connection there: endpoint→merge, body→T-junction, all via FinishWire().
            if (onConnectionTarget)
            {
                FinishWire();
                return;
            }
        }
        RebuildOverlay();
    }

    private void HandleWireMove(double wx, double wy)
    {
        if (_wirePoints.Count == 0) return;
        double sx = EditModel.SnapToGrid(wx);
        double sy = EditModel.SnapToGrid(wy);
        var previewPts = new List<(double X, double Y)>(_wirePoints);
        var lastPt = previewPts[previewPts.Count - 1];
        var route  = WireGeometry.OrthogonalRoute(lastPt.X, lastPt.Y, sx, sy);
        for (int i = 1; i < route.Count; i++) previewPts.Add(route[i]);
        Overlay = Overlay with { WirePreview = previewPts };
    }

    private void FinishWire()
    {
        if (_wirePoints.Count < 2) { _wirePoints.Clear(); RebuildOverlay(); return; }
        var normalized = WireGeometry.NormalizePoints(_wirePoints);
        _wirePoints.Clear();
        if (normalized.Count < 2) { RebuildOverlay(); return; }

        var wire = new EditableWire();
        wire.Points.AddRange(normalized);

        // wireA is not yet in the model; after PlaceWireCommand.Execute() it will be appended.
        var mergeCmd = TryBuildMergeCommand(wire, wire.Points, EditModel.Wires.Count);
        if (mergeCmd is not null)
        {
            Execute(new CompositeCommand(new PlaceWireCommand(EditModel, wire), mergeCmd));
            Selection.SelectOne(mergeCmd.MergedWireId);
            Selection.ClearSegmentsSilent();
        }
        else
        {
            Execute(new PlaceWireCommand(EditModel, wire));
        }
        RebuildOverlay();
    }

    // ── Place tool ────────────────────────────────────────────────────────────

    /// <summary>
    /// The ARMED placement's rotation — what R/Ctrl+R turn while the place tool is armed and nothing
    /// is selected. Drag-and-drop does not read this: a drop is always unrotated
    /// (<c>SchematicCanvas.DropRotation</c>), so a dragged tile and a clicked tile agree.
    /// </summary>
    public SymbolRotation CurrentPlacementRotation => _placementRot;

    /// <summary>
    /// The ghost for the currently-armed placement. An armed KIT part resolves its own cell symbol
    /// so the ghost shows what will actually land — its SymbolKind is only a placeholder, and a
    /// ghost built from that alone draws a generic box while the click places the real symbol.
    /// </summary>
    private PlacementGhost BuildPlacementGhost(double x, double y)
    {
        IReadOnlyList<SymbolPrimitive>? prims = null;
        IReadOnlyList<SymbolPin>?       pins  = null;

        if (ArmedCellDir is { Length: > 0 } cellDir)
        {
            try
            {
                // ResolveCellDirOrRef, never a hand-split into directory + name. A kit part's
                // reference is VIRTUAL (pdk://kit/part), and GetDirectoryName mangles it into a path
                // that resolves to nothing — so the ghost fell back to the placeholder glyph while the
                // click placed the kit's real symbol. Drag-and-drop looked right only because it was
                // already going through this one accessor. See src/Ui/CLAUDE.md: do not split that
                // field by hand again.
                var res = CellSymbolResolver.ResolveCellDirOrRef(cellDir, KitWorkspaceRoot);
                if (res.State == CellSymbolState.Resolved)
                {
                    prims = res.Symbol!.Primitives;
                    pins  = res.Symbol.Pins;
                }
            }
            catch { /* unresolvable — fall back to the placeholder glyph */ }
        }
        else if (_placementService?.Pending?.Vendor is { } vendor)
        {
            // A vendor part's ghost is the glyph it will land as — the built-in C or L, or the
            // unconfigured SPICE box for a part with no glyph — never resolved from its file.
            var glyph = VendorPartPlacement.GhostSymbol(vendor, KitWorkspaceRoot);
            prims = glyph.Primitives;
            pins  = glyph.Pins;
        }
        else if (_placementSymbol == SymbolKind.ComposedFET)
        {
            // A dropped composed FET has no File yet, and its glyph carries the thermal pin only once a self-heating
            // model is chosen — so the ghost asks the same resolver the placed instance draws through, rather than
            // showing the palette's four-pin glyph and landing with three.
            var glyph = ComposedFetSymbolProvider.Resolve(ComposedFetSymbolProvider.RefFor(null, null), null).Symbol!;
            prims = glyph.Primitives;
            pins  = glyph.Pins;
        }

        return new PlacementGhost(x, y, _placementSymbol, _placementRot, _placementMirrorX,
                                  _placementPortCount, prims, pins);
    }

    /// <summary>
    /// The cell folder the armed placement will place, or null when the armed entry is an ordinary
    /// palette component. Two sources, one accessor: an imported KIT part (whose symbol was installed
    /// as a real cell at import time) and a workspace CELL armed from the cell picker. The ghost and
    /// the commit both ask this, so neither can draw one thing and place another.
    /// </summary>
    private string? ArmedCellDir
        => _placementService?.Pending is not { } p ? null
         : p.Pdk is { } pdk ? pdk.CellDir
         : p.CellDir;

    private void HandlePlacePress(double wx, double wy)
    {
        // The press is a pointer position like any other: record it so the overlay rebuild this
        // placement triggers redraws the ghost under the cursor rather than losing track of it.
        _placeGhostPos = (EditModel.SnapToGrid(wx), EditModel.SnapToGrid(wy));

        // A part armed from an imported kit is placed as a cell reference — its symbol was installed
        // as a real cell at import time, so this reuses the ordinary cell-placement path rather than
        // introducing a second component species with its own render/pin/hit-test rules. A cell armed
        // from the picker takes the identical path, which is the whole reason it needs no code here.
        if (_placementService?.Pending is { Pdk: { } pdk } && pdk.CellDir is null)
        {
            _messageSink?.Warning(
                $"\"{pdk.PartId}\" has no symbol circuitRF could read, so it cannot be placed yet.");
            return;
        }
        if (ArmedCellDir is { Length: > 0 } armedCell)
        {
            _ = CommitCellPlacementAsync(armedCell, wx, wy, _placementRot, _placementMirrorX);
            return;
        }
        if (_placementService?.Pending?.Vendor is { } vendor)
        {
            CommitVendorPlacement(vendor, _placementRot, wx, wy, _placementMirrorX);
            return;
        }

        CommitPlacement(_placementSymbol, _placementPortCount, _placementRot, wx, wy, _placementMirrorX);
    }

    /// <summary>
    /// Places a component instance at the snapped world position with the given parameters.
    /// Single shared commit path for both the click-arm and DnD placement paths.
    /// Auto-names, seeds default parameters, runs the on-P connectivity union, and fires
    /// <see cref="ComponentPlaced"/>.  One undoable command on the schematic's stack.
    /// </summary>
    public void CommitPlacement(SymbolKind kind, int portCount, SymbolRotation rotation,
                                double worldX, double worldY, bool mirrorX = false)
    {
        var comp = BuildPlacedComponent(kind, portCount, rotation, worldX, worldY, mirrorX);
        Execute(WithSeriesWireCuts(new PlaceComponentCommand(EditModel, comp), comp, turnAcross: true));
        SelectPlacedPart(comp.Id);
        ComponentPlaced?.Invoke(kind);
    }

    /// <summary>
    /// Places a vendor library part (brief vendorlib-2 R-vl2-3): an ordinary
    /// <see cref="SymbolKind.SpiceModel"/>, built exactly as a palette drop of one is, then pointed at
    /// the part — <c>File</c>, <c>Name</c> and <c>Glyph</c> from <see cref="VendorPartPlacement"/>,
    /// the <c>C</c>/<c>L</c> prefix for those glyphs, and the footprint of the part's own stated case
    /// size on a board. Shared by the click and the drop.
    ///
    /// <para>The three parameters are not drawn as rows: the type label already reads the part number
    /// and its value, and <c>File = vendorlib://…</c> on the sheet would say nothing a reader needs.</para>
    /// </summary>
    public void CommitVendorPlacement(VendorPartRef part, SymbolRotation rotation,
                                      double worldX, double worldY, bool mirrorX = false)
    {
        if (part.IsModel) { CommitVendorModelPlacement(part, rotation, worldX, worldY, mirrorX); return; }
        var comp = BuildPlacedComponent(SymbolKind.SpiceModel, 2, rotation, worldX, worldY, mirrorX);

        foreach (var (name, value) in VendorPartPlacement.Parameters(part))
        {
            var row = comp.Parameters.FirstOrDefault(p => p.Name == name);
            if (row is null) comp.Parameters.Add(row = new EditableParameter { Name = name });
            row.Expression      = value;
            row.ShowOnSchematic = false;
        }

        if (VendorPartPlacement.InstancePrefix(part.Glyph) is { } prefix)
            comp.InstanceName = SchematicEditModel.NextAvailableName(TakenInstanceNames(), prefix);

        // At placement only, on FootprintDefaults.For's terms (R-fp2-3d). A SpiceModel kind is
        // offered no default by For, so this is the only footprint the part arrives with.
        if (VendorPartPlacement.Footprint(part, SchematicTechnology.Of(EditModel)) is { } footprint
            && !comp.Parameters.Any(p => p.Name.Equals(ArtworkParameters.FootprintName, StringComparison.OrdinalIgnoreCase)))
            comp.Parameters.Add(new EditableParameter
                { Name = ArtworkParameters.FootprintName, Expression = footprint, ShowOnSchematic = false });

        Execute(WithSeriesWireCuts(new PlaceComponentCommand(EditModel, comp), comp, turnAcross: true));
        SelectPlacedPart(comp.Id);
        VendorPartPlaced?.Invoke(part);
    }

    /// <summary>
    /// Places a library MODEL (brief vendorlib-9 R-vl9-2a/2c): a cell instance of its <c>vendormodel://</c> reference,
    /// seeded with the model's parameters at <c>part.cpart</c>'s defaults and carrying its <c>Glyph</c>, so it draws
    /// its shape with the library missing. Needs no saved schematic — the reference is not a path — only a workspace
    /// to look the library up in.
    /// </summary>
    private void CommitVendorModelPlacement(VendorPartRef part, SymbolRotation rotation,
                                            double worldX, double worldY, bool mirrorX)
    {
        string cellRef = part.ModelRef!;
        // Brief vendorlib-15 D3: a compiled-only model with no build for this platform is listed, and refused here.
        if (VendorModelRefs.Resolve(cellRef, EditModel.SchematicDirectory, KitWorkspaceRoot, out _) is { } resolved
            && resolved.Entry.Model?.NoBuildSentence() is { } noBuild)
        {
            _messageSink?.Warning($"\"{part.Part}\" cannot be placed: {noBuild}");
            return;
        }
        var ccell = CellSymbolResolver.ResolveCcell(cellRef, EditModel.SchematicDirectory ?? "", KitWorkspaceRoot);
        if (ccell is null)
        {
            VendorModelRefs.Resolve(cellRef, EditModel.SchematicDirectory, KitWorkspaceRoot, out string? why);
            _messageSink?.Warning($"\"{part.Part}\" cannot be placed: {why}");
            return;
        }

        var comp = new EditableComponent
        {
            InstanceName = SchematicEditModel.NextAvailableName(TakenInstanceNames(),
                               VendorPartPlacement.InstancePrefix(part) ?? CellReferenceDesignator.PrefixFor(ccell)),
            Symbol       = SymbolKind.Generic, // placeholder; rendering uses CellRef when set
            CellRef      = cellRef,
            X = EditModel.SnapToGrid(worldX), Y = EditModel.SnapToGrid(worldY),
            Rotation     = rotation,
            MirrorX      = mirrorX,
            ShowTypeLabel    = true,
            ShowInstanceName = true,
        };
        foreach (var cp in ccell.Parameters)
            comp.Parameters.Add(new EditableParameter
            {
                Name = cp.Name, Expression = cp.DefaultExpression, Unit = cp.Unit, Dimension = cp.Dimension,
                ShowOnSchematic = cp.ShowOnSchematic,
            });
        foreach (var (name, value) in VendorPartPlacement.Parameters(part))
            comp.Parameters.Add(new EditableParameter { Name = name, Expression = value, ShowOnSchematic = false });

        if (VendorPartPlacement.Footprint(part, SchematicTechnology.Of(EditModel)) is { } footprint)
            comp.Parameters.Add(new EditableParameter
                { Name = ArtworkParameters.FootprintName, Expression = footprint, ShowOnSchematic = false });

        Execute(WithSeriesWireCuts(new PlaceComponentCommand(EditModel, comp), comp, turnAcross: true));
        SelectPlacedPart(comp.Id);
        VendorPartPlaced?.Invoke(part);
    }

    /// <summary>
    /// Points a placed vendor part at another part of its library (brief vendorlib-3 R-vl3-1): its
    /// <c>Name</c> and <c>Glyph</c>, and its <c>Footprint</c> when that came from the old part
    /// (<see cref="VendorPartChange.FootprintAfter"/>) — <b>one undo entry for all three</b>. The
    /// instance, its wires, its rotation and its label placement are untouched; nothing is parsed.
    /// </summary>
    /// <param name="old">The instance's current part's index entry, or null when the library no
    /// longer holds it (the footprint is then the user's to keep).</param>
    /// <returns>False when <paramref name="comp"/> is not a vendor part.</returns>
    public bool ChangeVendorPart(EditableComponent comp, VendorLibraryEntry? old, VendorLibraryEntry chosen)
    {
        if (VendorPartChangeCommand(EditModel, comp, old, chosen) is not { } command) return false;
        Execute(command);
        return true;
    }

    /// <summary>
    /// The one edit <see cref="ChangeVendorPart"/> makes, unexecuted — so a Push that also moves other values puts
    /// a part change into its own single undo entry (brief vendorlib-4 R-vl4-4a) through the same rule. Null when
    /// <paramref name="comp"/> is not a vendor part.
    /// </summary>
    public static IUiCommand? VendorPartChangeCommand(SchematicEditModel model, EditableComponent comp,
                                                      VendorLibraryEntry? old, VendorLibraryEntry chosen)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(comp);
        ArgumentNullException.ThrowIfNull(chosen);
        if (comp.CellRef is { } modelRef && VendorModelRefs.TryParse(modelRef, out string modelLibrary, out _, out _))
            return VendorModelChangeCommand(model, comp, modelLibrary, old, chosen);

        string file = comp.Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.FileParameter)?.Expression ?? "";
        if (!VendorLibraryRefs.TryParse(file, out string library, out _)) return null;

        var next = VendorPartRef.For(library, chosen);
        var updated = comp.Parameters.Select(p => p.Clone()).ToList();
        Set(SpiceModelSymbolProvider.NameParameter,  next.Part);
        Set(SpiceModelSymbolProvider.GlyphParameter, next.Glyph);

        if (old is not null)
        {
            var row = updated.FirstOrDefault(p => p.Name.Equals(ArtworkParameters.FootprintName, StringComparison.OrdinalIgnoreCase));
            string? footprint = VendorPartChange.FootprintAfter(
                row?.Expression, VendorPartRef.For(library, old), next, SchematicTechnology.Of(model));
            if (footprint is null && row is not null && !string.IsNullOrWhiteSpace(row.Expression))
                updated.Remove(row);   // None REMOVES the row, as the footprint picker writes it
            else if (footprint is not null && row is null)
                updated.Add(new EditableParameter
                    { Name = ArtworkParameters.FootprintName, Expression = footprint, ShowOnSchematic = false });
            else if (footprint is not null)
                row!.Expression = footprint;
        }

        return new SetParametersCommand(model, comp, updated);

        void Set(string name, string value)
        {
            var p = updated.FirstOrDefault(q => q.Name == name);
            if (p is null) updated.Add(p = new EditableParameter { Name = name, ShowOnSchematic = false });
            p.Expression = value;
        }
    }

    /// <summary>
    /// A placed model pointed at another model of its library (brief vendorlib-9 R-vl9-2c): its reference and glyph,
    /// the footprint by <see cref="VendorPartChange.FootprintAfter"/>'s rule, and the new model's parameters — a value
    /// the user set on a parameter both models declare is kept, every other row takes the new model's default.
    /// One undo entry.
    /// </summary>
    private static IUiCommand VendorModelChangeCommand(SchematicEditModel model, EditableComponent comp, string library,
                                                       VendorLibraryEntry? old, VendorLibraryEntry chosen)
    {
        var next = VendorPartRef.For(library, chosen);
        var before = comp.Parameters.ToList();
        var updated = new List<EditableParameter>();
        var oldDefaults = old?.Model?.Parameters.ToDictionary(p => p.Name, p => p.Default, StringComparer.Ordinal) ?? [];
        foreach (var p in chosen.Model!.Parameters)
        {
            var cp = VendorModelSymbolProvider.ParameterOf(p);
            var row = new EditableParameter { Name = p.Name, Expression = cp.DefaultExpression, Unit = cp.Unit, Dimension = cp.Dimension };
            // Kept only when the user changed it from the old model's default: a default is the old model's, not theirs.
            if (before.FirstOrDefault(b => b.Name == p.Name) is { } mine
                && oldDefaults.TryGetValue(p.Name, out string? oldDefault)
                && !SameValue(mine, VendorModelSymbolProvider.ParameterOf(new ModelPartParameter { Name = p.Name, Default = oldDefault })))
            { row.Expression = mine.Expression; row.Unit = mine.Unit; row.ShowOnSchematic = mine.ShowOnSchematic; }
            updated.Add(row);
        }
        updated.Add(new EditableParameter { Name = VendorModelRefs.GlyphParameter, Expression = next.Glyph, ShowOnSchematic = false });

        var fpRow = before.FirstOrDefault(p => p.Name.Equals(ArtworkParameters.FootprintName, StringComparison.OrdinalIgnoreCase));
        string? footprint = old is null ? fpRow?.Expression
            : VendorPartChange.FootprintAfter(fpRow?.Expression, VendorPartRef.For(library, old), next, SchematicTechnology.Of(model));
        if (!string.IsNullOrWhiteSpace(footprint))
            updated.Add(new EditableParameter { Name = ArtworkParameters.FootprintName, Expression = footprint, ShowOnSchematic = false });

        return new SetCellRefCommand(model, comp, next.ModelRef!, updated);

        static bool SameValue(EditableParameter mine, CircuitRF.Design.Cells.CcellParameter old)
            => mine.Expression.Trim() == old.DefaultExpression.Trim() && (mine.Unit ?? "").Trim() == old.Unit.Trim();
    }

    /// <summary>
    /// Builds — but does not place — the component <see cref="CommitPlacement"/> would place: auto
    /// name, the registry's default parameters, the technology's microstrip defaults, the default
    /// footprint and a free port number. Split out so a pasted parts table
    /// (<c>SchematicViewModel.BomPaste</c>) creates each part exactly as a palette drop does
    /// rather than through a second construction path.
    /// </summary>
    private EditableComponent BuildPlacedComponent(SymbolKind kind, int portCount, SymbolRotation rotation,
                                                   double worldX, double worldY, bool mirrorX = false)
    {
        double sx = EditModel.SnapToGrid(worldX);
        double sy = EditModel.SnapToGrid(worldY);
        var comp = new EditableComponent
        {
            InstanceName = GenerateInstanceName(kind),
            Symbol       = kind,
            X = sx, Y = sy,
            Rotation     = rotation,
            MirrorX      = mirrorX,
        };
        // Seed label visibility from registry defaults (Ground → both false, all others → true).
        var placeInfo = ComponentTypeRegistry.Get(kind);
        comp.ShowTypeLabel    = placeInfo.DefaultShowTypeLabel;
        comp.ShowInstanceName = placeInfo.DefaultShowInstanceName;
        // DefaultParameters expects N (the Z-matrix port count), not the schematic pin count (N+1).
        // portCount is set by the palette service (correct for variadic types like Sdd3).
        // For the keyboard-initiated path (P key), fall back to the symbol's canonical pin count.
        int resolvedPortCount = portCount > 0
            ? portCount
            : (kind is SymbolKind.ZPort or SymbolKind.Sdd)
                ? 2
                : SymbolPortDefs.For(kind).Length;
        foreach (var dp in ComponentTypeRegistry.DefaultParameters(kind, resolvedPortCount))
            comp.Parameters.Add(new EditableParameter
                { Name = dp.Name, Expression = dp.Expression, Unit = dp.Unit, ShowOnSchematic = dp.ShowOnSchematic, Dimension = dp.Dimension });

        // A wBond's registry payload is the SHIPPED wire, computed once per process; a new one carries the user's own
        // (Settings ▸ Wirebonds), as every other creation path makes it.
        if (kind == SymbolKind.WBond) WBondPlacement.ApplyDesign(comp, WBondPlacement.NewDefaultDesign());

        // The registry states a part's F/Freq rows in GHz; a new one reads in the preferred unit
        // (Settings ▸ General ▸ Units), the same frequency.
        PreferredUnits.ApplyToNewFrequencyRows(comp.Parameters, PreferredUnits.Frequency);

        // Microstrip built-ins default their Length parameters (W/L/W1-W4) to a fixed mm baseline
        // in the registry. Rewrite them for the placing workspace's technology: widths synthesised
        // for 50 Ω on ITS substrate, lengths a round number, all in its own unit (mil on a PCB, µm
        // on an MMIC die) and rounded there — so a fresh MLIN reads "42 mil", not "114.1732 mil".
        if (PlanarLineSubstrateInjection.IsStackupLineKind(kind))
            MicrostripSubstrateInjection.ApplyTechnologyDefaults(comp.Parameters, EditModel.SchematicDirectory, kind);

        // A via's Drill/Pad/Antipad start EMPTY (follow the technology); a value the user types into
        // one should read in the board's own unit, so the unit is set now and the value left alone.
        if (ViaSubstrateInjection.IsViaKind(kind))
        {
            string unit = MicrostripSubstrateInjection.LengthUnitFor(
                SchematicTechnology.Of(EditModel));
            foreach (var p in comp.Parameters)
                if (p.Name is "Drill" or "Pad" or "Antipad" && p.Expression.Length == 0) p.Unit = unit;
        }
        // A test pad's empty length rows likewise (brief-dfr26-7): typed into, they read in the board's unit.
        else if (kind == SymbolKind.TestPad)
        {
            string unit = MicrostripSubstrateInjection.LengthUnitFor(SchematicTechnology.Of(EditModel));
            foreach (var p in comp.Parameters)
                if (p.Name is "FeedW" or "Drill" or "ClearD" or "InnerPadD" or "AntipadD" && p.Expression.Length == 0) p.Unit = unit;
        }

        ApplyDefaultFootprint(comp);

        // Auto-assign next-free Num for Term/TermG/P1Tone (Num placeholder "1" from DefaultParameters
        // is overwritten here with the actual next-free integer among existing pool members). TermG
        // is the same s-param port as Term (R-hk-6); P1Tone shares the identical pool so the two
        // never collide as s-param ports. Routed through the shared registry predicate
        // (ComponentTypeRegistry.OwnsUniquePortNum) rather than a hand-typed SymbolKind list —
        // docs/sonnet-briefs/brief-misc-termg-units-technologies.md §1.
        if (ComponentTypeRegistry.OwnsUniquePortNum(kind))
        {
            var numParam = comp.Parameters.FirstOrDefault(p => p.Name == "Num");
            if (numParam != null)
                numParam.Expression = NextFreeTermNum(EditModel).ToString();
        }
        // PnTone: if a two-tone HB analysis already exists, adopt its tone frequencies so the source
        // and the analysis agree out of the box. Graceful no-op when no two-tone HB is present.
        else if (kind == SymbolKind.PnTone)
        {
            AdoptHbTonesIntoPnTone(comp, EditModel);
        }
        // Auto-assign next-free Num for Pin — same pattern as Term.
        if (kind == SymbolKind.Pin)
        {
            var numParam = comp.Parameters.FirstOrDefault(p => p.Name == "Num");
            if (numParam != null)
                numParam.Expression = NextFreePinNum(EditModel).ToString();
        }
        return comp;
    }

    /// <summary>
    /// Gives a FRESHLY BUILT component its default <c>Footprint</c>, if its kind and the placing
    /// workspace's technology call for one — brief-footprint-2 R-fp2-3.
    ///
    /// <para><b>At placement only, and never anywhere else</b> (R-fp2-3d). Both callers are building
    /// a component from the registry's own defaults and have not yet executed a command, so this
    /// lands inside the one undoable step that places the part. A paste, a duplicate and a load
    /// carry a component that already has its answer — including the answer <i>None</i> — and must
    /// never come through here: a default that follows the technology around is a design that
    /// changes when you open it somewhere else.</para>
    ///
    /// <para>The decision itself lives in <see cref="FootprintDefaults.For"/>, not here, because
    /// there is more than one placement path and a literal in one of them is a default that depends
    /// on how the part got there.</para>
    /// </summary>
    private void ApplyDefaultFootprint(EditableComponent comp)
    {
        if (comp.Symbol == SymbolKind.Package) return;   // its Package parameter names its land pattern
        var technology = SchematicTechnology.Of(EditModel);
        if (FootprintDefaults.For(comp.Symbol, technology) is not { Length: > 0 } value) return;
        if (comp.Parameters.Any(p => p.Name.Equals(ArtworkParameters.FootprintName,
                                                   StringComparison.OrdinalIgnoreCase))) return;

        comp.Parameters.Add(new EditableParameter
        {
            Name            = ArtworkParameters.FootprintName,
            Expression      = value,
            // Off: the footprint gets its own label row (R-fp2-5), not a "Footprint = smt:0201@N"
            // parameter line, and a parameter row here would shift every stored label offset.
            ShowOnSchematic = false,
        });
    }

    /// <summary>
    /// Folds the wire cuts a two-terminal part dropped ONTO a wire needs into the same undoable
    /// placement — the stretch of wire between its own two pins, which would otherwise short it out.
    ///
    /// <para>Called by both commit paths (<see cref="CommitPlacement"/> for a built-in kind,
    /// <see cref="CommitCellPlacementAsync"/> for a cell or kit part), by a paste or Ctrl-drag
    /// duplicate of ONE part (<see cref="WithSeriesWireCutsForOne"/>), and by the drag of a single
    /// part connected to nothing — the three ways a COPY of a part arrives. That is what makes
    /// "only when a part arrives" a property of the call graph rather than of a persisted flag; the
    /// drag of a part already wired in is a plain <c>MoveCommand</c> and never passes through here.
    /// <paramref name="moving"/> is the dragged part itself, still at its start, whose pins the
    /// span scan must not count.</para>
    ///
    /// <para><b>Which parts qualify is not asked here.</b> There is no list of kinds:
    /// <see cref="SeriesPartInsertion.FindShortedSpans"/> answers it geometrically — two pins on one
    /// straight segment and any others off it, nothing else inside the span — and returns nothing for everything
    /// else. See that class for why a list was the wrong shape.</para>
    ///
    /// <para>Every wire carrying the run is cut, not just one: a doubled run draws as a single
    /// line, so cutting one of a pair and leaving the other would short the part under a sheet that
    /// looks exactly right. The cuts are built BEFORE any of them runs, so each reads the wire list
    /// the user dropped onto.</para>
    /// </summary>
    private IUiCommand WithSeriesWireCuts(IUiCommand place, EditableComponent comp,
                                          EditableComponent? moving = null, bool turnAcross = false)
    {
        // A NEW part dropped across a run, connected to nothing, is turned to lie along it
        // (SeriesPartInsertion.TurnAlongRun): an S2P on a vertical wire, an R on a horizontal one. Before
        // the place command runs, so the part arrives turned and the cut and the placement stay one undo.
        if (turnAcross && moving is null && SeriesPartInsertion.TurnAlongRun(EditModel, comp) is { } turned)
            comp.Rotation = turned;
        var cuts = SeriesPartInsertion.FindShortedSpans(EditModel, comp, moving);
        for (int i = cuts.Count - 1; i >= 0; i--)
            place = new CompositeCommand(new CutWireSpanCommand(EditModel, cuts[i]), place);
        return place;
    }

    /// <summary>
    /// <see cref="WithSeriesWireCuts"/> for a paste or a duplicate: only when the fragment is ONE
    /// part and nothing else. A fragment with wires of its own brings its own connections, and two
    /// pasted parts have no single pair of pins to break a run between.
    /// </summary>
    private IUiCommand WithSeriesWireCutsForOne(
        IUiCommand paste, List<EditableComponent> comps,
        List<EditableWire> wires, List<EditableCanvasObject> cobjs)
        => comps.Count == 1 && wires.Count == 0 && cobjs.Count == 0
            ? WithSeriesWireCuts(paste, comps[0])
            : paste;

    /// <summary>
    /// wbond.md §9.2 route 2 — places a <c>.wBond</c> design as a component (M3).
    ///
    /// <para>Goes through the same <see cref="PlaceComponentCommand"/> every other placement uses,
    /// so it is one undo entry and the on-P connectivity union runs unchanged. Returns false and
    /// reports BY NAME when the design cannot be placed — a design with no arrays has no pins, and
    /// placing something with none is worse than saying so.</para>
    /// </summary>
    /// <param name="wbondAbsolutePath">Absolute path of the <c>.wBond</c> design.</param>
    /// <param name="worldX">World X, or null to pick a free spot beside what is already placed.</param>
    /// <param name="worldY">World Y, or null (see <paramref name="worldX"/>).</param>
    /// <summary>
    /// File ▸ Import ▸ Wirebond Wires… — brings a <c>.wBond</c>'s WIRES into this schematic.
    ///
    /// <para><b>Wires only, by construction:</b> <c>WBondEmbedding.Encode</c> drops any layout artwork
    /// the file carried, so importing a design drawn over a board never drags that board into the
    /// schematic. Artwork travels by File ▸ Import ▸ Wirebond as Cell…, which makes it a layout view.</para>
    ///
    /// <para><b>A selected wBond is REPLACED; otherwise a new one is placed.</b> Replacing keeps the
    /// wiring the user already drew, which is the whole reason to import into an existing component —
    /// so an import that MOVES the pins (a different or reordered array list) is reported first, per
    /// §5 question 3: pin order IS array order, and a reorder re-points every wire.</para>
    ///
    /// <returns>The number of components the design was written to: 1, or 0 if nothing happened.</returns>
    /// </summary>
    public int ImportWBondWires(string wbondAbsolutePath)
    {
        WBondDesign design;
        try { design = WBondIo.ReadFile(wbondAbsolutePath); }
        catch (Exception ex)
        {
            _messageSink?.Error(
                $"Could not read {Path.GetFileName(wbondAbsolutePath)}: {ex.Message}");
            return 0;
        }

        if (design.Arrays.Count == 0)
        {
            _messageSink?.Warning(
                $"\"{Path.GetFileName(wbondAbsolutePath)}\" declares no wire arrays, so it has no pins. " +
                "Group its wires into at least one array first.");
            return 0;
        }

        var target = EditModel.Components.FirstOrDefault(
            c => c.Symbol == SymbolKind.WBond && Selection.Ids.Contains(c.Id));

        if (target is null)
        {
            // Nothing selected to import INTO — this is an ordinary placement.
            return CommitWBondPlacement(wbondAbsolutePath) ? 1 : 0;
        }

        string source = Path.GetFileName(wbondAbsolutePath);
        var drift = WBondPlacement.DriftBetween(target, design, source);

        // One SetParametersCommand, so the import is one undo entry that puts the previous wires back.
        var updated = target.Parameters.Select(p => p.Clone()).ToList();
        var scratch = new EditableComponent { Symbol = SymbolKind.WBond };
        foreach (var p in updated) scratch.Parameters.Add(p);
        WBondPlacement.ApplyDesign(scratch, design);

        Execute(new SetParametersCommand(EditModel, target, scratch.Parameters));

        if (drift is not null) _messageSink?.Warning(drift.Message);
        _messageSink?.Success(
            $"Imported {design.Arrays.Count} array(s), {design.WireCount} wire(s) from {source} " +
            $"into {target.InstanceName}.", wbondAbsolutePath);
        return 1;
    }

    public bool CommitWBondPlacement(string wbondAbsolutePath, double? worldX = null, double? worldY = null)
    {
        // R-wbb2-3: the stored File value resolves against the WORKSPACE ROOT, which is the
        // schematic's own ancestor workspace — not the currently-open one and not the schematic's
        // directory. A scratch schematic has neither, so the path is stored absolute.
        string? workspaceRoot = WBondSymbolProvider.WorkspaceRootOf(EditModel.SchematicDirectory);

        var built = WBondPlacement.TryBuild(
            wbondAbsolutePath, workspaceRoot, GenerateInstanceName(SymbolKind.WBond));

        if (built.Component is not { } comp)
        {
            _messageSink?.Warning(built.Error ?? "That wirebond design could not be placed.");
            return false;
        }

        var (px, py) = worldX is { } wx && worldY is { } wy
            ? (wx, wy)
            : WBondPlacement.SuggestPlacementPoint(EditModel);

        comp.X = EditModel.SnapToGrid(px);
        comp.Y = EditModel.SnapToGrid(py);

        Execute(new PlaceComponentCommand(EditModel, comp));
        Selection.SelectOne(comp.Id);
        ComponentPlaced?.Invoke(SymbolKind.WBond);
        return true;
    }

    /// <summary>The absolute CELL folder this schematic belongs to — one level above
    /// <see cref="SchematicEditModel.SchematicDirectory"/>, which is the cell's <c>schematic/</c>
    /// sub-folder. Null for a scratch document or a loose <c>.csch</c> saved outside a cell folder,
    /// where cycle detection is simply skipped: nothing can reference back to a path that does not
    /// exist yet. Mirrors <c>LayoutEditorViewModel.CurrentCellDir</c> exactly.</summary>
    public string? CurrentCellDir
    {
        get
        {
            if (EditModel.SchematicDirectory is not { Length: > 0 } dir) return null;
            try { return Path.GetDirectoryName(Path.GetFullPath(dir)); }
            catch { return null; }
        }
    }

    /// <summary>
    /// Refuses (reports via the message sink, does nothing else) a cell placement or retype that
    /// would close a reference cycle, naming the loop. Returns true when the caller should proceed.
    ///
    /// <para>The layout view has had this since R-L3a-2 and a schematic never did — the instance was
    /// placed and saved, and the loop surfaced only at extraction, as a conflict, phrased as a
    /// property of the netlist rather than of the edit that caused it. See
    /// <see cref="SchematicHierarchy"/> for what the walk reads and what it therefore cannot
    /// see.</para>
    /// </summary>
    private bool CheckNotCyclic(string candidateCellRef)
    {
        var loop = SchematicHierarchy.DescribeCycle(
            CurrentCellDir, candidateCellRef, EditModel.SchematicDirectory);
        if (loop is null) return true;

        _messageSink?.Error(
            $"Can't place this cell — it would create a reference cycle: {string.Join(" → ", loop)}.");
        return false;
    }

    /// <summary>
    /// Places a cell reference at the snapped world position.  Called by the canvas drop handler.
    /// Mirrors <see cref="CommitPlacement"/> but uses the cell folder as the component source
    /// instead of a built-in SymbolKind.  One undoable <see cref="PlaceComponentCommand"/>.
    /// </summary>
    public async Task CommitCellPlacementAsync(string cellAbsDir, double wx, double wy, SymbolRotation rotation,
                                               bool mirrorX = false)
    {
        string cellRef;

        // An imported kit's part is referenced VIRTUALLY, so none of the path handling below
        // applies to it: there is no directory to make a relative path from — which is why it needs
        // no saved schematic — and no symbol to offer to generate, because a kit supplies its own.
        if (PdkKitRegistry.IsKitRef(cellAbsDir))
        {
            if (PdkKitRegistry.Find(cellAbsDir, KitWorkspaceRoot) is null)
            {
                _messageSink?.Warning(
                    PdkKitRegistry.TryParse(cellAbsDir, out string kit, out string part)
                        ? $"'{part}' cannot be placed: the kit \"{kit}\" is not loaded in this workspace."
                        : "That kit part cannot be placed: its kit is not loaded in this workspace.");
                return;
            }
            cellRef = cellAbsDir;
        }
        else
        {
        // Require a saved schematic: the CellRef is computed as a relative path from the
        // schematic's directory, so we need SchematicDirectory to exist.
        if (EditModel.SchematicDirectory is null)
        {
            _messageSink?.Warning("Save the schematic before placing a cell.");
            return;
        }

        // MW2 R-mw2-2: ws://alias/… for a cell inside a referenced workspace, the relative path
        // otherwise. The ghost that preceded this placement asked the same question of the same
        // helper, so the two cannot disagree about which form the reference takes.
        cellRef = ExternalCellRef.MakeCellRef(EditModel.SchematicDirectory, cellAbsDir);

        // Asked on the REFERENCE rather than on cellAbsDir, so a ws:// form is walked by the same
        // rule that will resolve it later — and asked before the symbol is resolved or auto-generated,
        // because a refused placement must not have created a .csym on its way to being refused.
        if (!CheckNotCyclic(cellRef)) return;

        // Resolve the primary symbol to determine the render path.
        // Three-state: Resolved → proceed; NotFound → abort; PrimaryMissing → proceed with
        // placeholder glyph (and optionally warn if symbols exist but none is primary).
        var resolution = CellSymbolResolver.Resolve(cellRef, EditModel.SchematicDirectory);
        if (resolution.State == CellSymbolState.NotFound)
        {
            _messageSink?.Warning($"Cell not found: \"{Path.GetFileName(cellAbsDir)}\".");
            return;
        }
        if (resolution.State == CellSymbolState.PrimaryMissing)
        {
            // Check whether PrimaryMissing because no symbol exists (NoView) or because symbols
            // exist but no primary is selected / named-primary is absent.
            var primary = CellFolder.ResolvePrimary(cellAbsDir, ViewType.Symbol);
            // brief-sdl-6 D8: an EM-capable cell gets its symbol with no question — its pins are its Ports, by Num, so
            // there is nothing for the user to decide.
            bool emCell = primary.State == PrimaryState.NoView
                          && CircuitRF.Design.Layout.Em.ParametricEm.EmCapability.IsCapable(cellAbsDir);
            if (primary.State == PrimaryState.NoView && (AutoGenSymbolCallback is not null || emCell))
            {
                // Prompt: "A symbol for {cell} has not been created. Do you want one to be auto-generated?"
                string cellName = Path.GetFileName(cellAbsDir);
                bool doGen = emCell || await AutoGenSymbolCallback!(cellName);
                if (!doGen) return;   // user declined — cancel placement

                // How many ports the CELL has — its own declaration when it makes one, and otherwise
                // its schematic's Pin components, which is what the user actually drew. This used to
                // read .ccell NumPorts alone and fall back to a fixed 2; nothing in circuitRF ever
                // DERIVES that field, so a cell whose cell-parameter editor was never opened declares
                // zero and got a two-pin symbol however many pins its schematic had.
                int numPorts = CellPortCount.Resolve(cellAbsDir);

                // Generate, save, and notify subscribers to refresh the cache and tree.
                var sym    = AutoSymbolGenerator.Generate(cellName, numPorts);
                string dir = CellFolder.SubFolderPath(cellAbsDir, ViewType.Symbol);
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, $"{cellName}{CellFolder.ViewExtension(ViewType.Symbol)}");
                SymbolPersistence.SaveToFile(path, sym);
                CellSymbolAutoGenerated?.Invoke(cellAbsDir);
            }
            else if (primary.State != PrimaryState.NoView)
            {
                // Symbols exist but primary is ambiguous or contradicted: warn and proceed.
                string cellName = Path.GetFileName(cellAbsDir);
                string reason = primary.State == PrimaryState.MissingNamedPrimary
                    ? "named primary is missing"
                    : "no primary symbol selected";
                _messageSink?.Warning($"\"{cellName}\" has no primary symbol ({reason}). Placing with placeholder.");
            }
            // else: NoView but no callback — proceed silently (e.g. headless / test contexts).
        }
        }

        double sx = EditModel.SnapToGrid(wx);
        double sy = EditModel.SnapToGrid(wy);

        // Resolved BEFORE the instance is built, because the cell's published interface decides two
        // things about it and not just one: the parameters it is seeded with, and — through the
        // library's own stated Reference prefix — what it is CALLED. A cell declaring U is placed as
        // U1, U2, U3; one that declares nothing keeps the generic X.
        var declaringCcell = CellSymbolResolver.ResolveCcell(cellRef, EditModel.SchematicDirectory ?? "");

        var comp = new EditableComponent
        {
            InstanceName = SchematicEditModel.NextAvailableName(
                TakenInstanceNames(), CellReferenceDesignator.PrefixFor(declaringCcell)),
            Symbol       = SymbolKind.Generic, // placeholder; rendering uses CellRef when set
            CellRef      = cellRef,
            // SL3 R-sl3-4/-6: the interface this component is being placed against. Recorded here,
            // beside the reference itself, and produced by the one helper that produces both — a
            // placement path that wrote the reference and forgot this would leave an instance that
            // reads as "never recorded" forever, and nothing would ever report it.
            CellInterfaceHash = PlacedCellRef.HashFor(cellRef, EditModel.SchematicDirectory, KitWorkspaceRoot),
            X = sx, Y = sy,
            Rotation     = rotation,
            MirrorX      = mirrorX,
            ShowTypeLabel    = true,
            ShowInstanceName = true,
        };

        // Seed parameters from the cell's published interface — resolved through the one accessor,
        // so a kit part (held in memory) and a cell folder (on disk) seed identically. A corrupt or
        // absent one yields null and the instance is placed without parameters, as before.
        if (declaringCcell is { } ccell)
            foreach (var cp in ccell.Parameters)
                comp.Parameters.Add(new EditableParameter
                {
                    Name            = cp.Name,
                    Expression      = cp.DefaultExpression,
                    Unit            = cp.Unit,
                    Dimension       = cp.Dimension,
                    ShowOnSchematic = cp.ShowOnSchematic,
                });

        // A KIT part's Length defaults are stated in the fixed mm baseline, because the kit that
        // declared them has no idea which workspace would place them — so they are rewritten here to
        // the placing technology's own display unit, preserving the magnitude, exactly as a built-in
        // microstrip's are. Asked only of a kit reference: a cell FOLDER's parameters are what its
        // author typed, and rewriting those would change a design's own spelling on placement.
        if (PdkKitRegistry.IsKitRef(cellRef))
            MicrostripSubstrateInjection.ApplyTechnologyLengthUnit(comp.Parameters, EditModel.SchematicDirectory);

        // A two-pin cell or kit part dropped onto a wire is shorted by it exactly as a built-in R
        // is, and the gesture is the same one — so it gets the same cut, through the same helper.
        Execute(WithSeriesWireCuts(new PlaceComponentCommand(EditModel, comp), comp, turnAcross: true));
        SelectPlacedPart(comp.Id);
    }

    /// <summary>
    /// Selects what was just placed — <b>unless the placement is still armed</b>, in which case
    /// nothing is selected at all.
    ///
    /// <para>This is the second half of the fix <see cref="BeginPlacement"/> already carries, and it
    /// is the same defect one step later. Arming clears the selection because arming and a selection
    /// are two claims on the same keys and the selection wins every one of them — but the FIRST
    /// click re-created the conflict by selecting what it had just placed. With the tool still armed,
    /// R then rotated that part instead of the ghost, M mirrored it, and Delete removed it: the
    /// reported symptom is that rotate-before-placing works and rotate-after-placing does not,
    /// because the ghost is no longer what the keys reach.</para>
    ///
    /// <para>Every path that places while NOT armed — a drag from the Project Tree, an import — is
    /// unchanged and still ends with the new part selected, which is what a one-shot placement
    /// should do.</para>
    /// </summary>
    private void SelectPlacedPart(string id)
    {
        if (ActiveTool == Tool.Place) return;
        Selection.SelectOne(id);
    }

    /// <summary>
    /// The cell folder of that name anywhere under the workspace root, or null.
    ///
    /// <para>A folder holding a <c>.ccell</c> IS a cell — the filesystem is the membership list
    /// (workspace-and-project-tree.md), so this needs no manifest and finds an imported kit's
    /// parts under <c>pdk/&lt;kit&gt;/</c> for free. Case-insensitive, and a tie is refused: two
    /// cells of one name means the name does not identify one, and guessing would swap in the
    /// wrong part.</para>
    /// </summary>
    internal string? FindCellDirByName(string cellName)
    {
        string? root = WorkspaceRoot;
        if (root is null || cellName.Length == 0 || !Directory.Exists(root)) return null;

        string? found = null;
        try
        {
            // Every directory, compared case-INSENSITIVELY — a search pattern would match
            // case-sensitively on Linux and case-insensitively elsewhere, so the same typed name
            // would resolve on one machine and not another.
            foreach (string dir in Directory.EnumerateDirectories(root, "*",
                                                                  SearchOption.AllDirectories))
            {
                if (!string.Equals(Path.GetFileName(dir), cellName,
                                   StringComparison.OrdinalIgnoreCase)) continue;
                if (!File.Exists(Path.Combine(dir, CellFolder.CcellFileName))) continue;
                if (found is not null) return null;   // ambiguous — refuse rather than guess
                found = dir;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return found;
    }

    /// <summary>
    /// Inline type-change to a cell reference: an imported kit part, or any cell in the workspace.
    /// Returns false when the name is not a cell, so the caller can report an unknown type.
    ///
    /// <para>Deliberately synchronous and prompt-free, unlike <see cref="CommitCellPlacementAsync"/>:
    /// a type change is an edit on an existing instance, so offering to auto-generate a missing
    /// symbol mid-keystroke would be a second question the user never asked. A cell whose symbol
    /// does not resolve still swaps in and draws the same placeholder a placed one would.</para>
    /// </summary>
    /// <summary>
    /// Points a placed SpiceModel at a different definition IN THE FILE IT ALREADY NAMES. Returns
    /// false when the file names no such definition, which the caller reports.
    ///
    /// <para><b>A blank value is accepted and means "choose again"</b> — it re-resolves to the
    /// highest-level supported definition, the same as a freshly browsed file. Clearing a label is
    /// how a user undoes a choice they made by typing.</para>
    /// </summary>
    private bool TryChangeSpiceModelDefinition(EditableComponent comp, string wanted)
    {
        string want = wanted.Trim();

        string file = comp.Parameters
            .FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.FileParameter)?.Expression?.Trim() ?? "";
        if (file.Length == 0) return false;

        // A vendor part changes part by the index, never by parsing its library file, and carries its
        // glyph and footprint with it (brief vendorlib-3 R-vl3-1).
        if (VendorLibraryRefs.IsVendorRef(file))
        {
            var entries = VendorPartSource.IndexedFileEntries(file, EditModel.SchematicDirectory, out _, out _);
            var chosen  = entries?.FirstOrDefault(e => e.Part.Equals(want, StringComparison.OrdinalIgnoreCase));
            if (chosen is null) return false;
            string current = comp.Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.NameParameter)?.Expression?.Trim() ?? "";
            return ChangeVendorPart(comp, entries!.FirstOrDefault(e => e.Part.Equals(current, StringComparison.OrdinalIgnoreCase)), chosen);
        }

        if (want.Length > 0)
        {
            string? path = SpiceModelSymbolProvider.ResolvePath(file, EditModel.SchematicDirectory);
            if (path is null) return false;

            var peeked = SpiceModelPeek.Read(path, comp.Parameters
                .FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.SectionParameter)?.Expression);
            if (peeked.Error is not null) return false;
            if (!peeked.Definitions.Any(d => d.Name.Equals(want, StringComparison.OrdinalIgnoreCase)))
                return false;
        }

        var nameParam = comp.Parameters
            .FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.NameParameter);
        if (nameParam is null) return false;

        Execute(new EditParameterCommand(EditModel, nameParam, want, nameParam.Unit, nameParam.Name));
        return true;
    }

    private bool TryChangeToCellType(EditableComponent comp, string cellName)
    {
        // A loaded kit's part is asked for FIRST: it exists only in memory, so no directory walk
        // could ever find it, and a kit part is the case this path is most often used for.
        string? cellAbsDir = null;
        string? cellRef    = PdkKitRegistry.FindRefByPartId(KitWorkspaceRoot, cellName);

        if (cellRef is null)
        {
            if (EditModel.SchematicDirectory is null) return false;

            cellAbsDir = FindCellDirByName(cellName);
            if (cellAbsDir is null) return false;

            cellRef = RefPath.ToStored(Path.GetRelativePath(EditModel.SchematicDirectory, cellAbsDir));
        }

        if (CellSymbolResolver.Resolve(cellRef, EditModel.SchematicDirectory ?? "").State
            == CellSymbolState.NotFound)
        {
            _messageSink?.Warning($"Cell not found: \"{cellName}\".");
            return true;   // handled — a named-but-unreachable cell is not "unknown type"
        }

        // Retyping a component into a cell instance is the schematic's retarget, and it can close a
        // cycle exactly as a placement can. Handled (true), not unrecognised: the type WAS a cell.
        if (!CheckNotCyclic(cellRef)) return true;

        var remaining = EditModel.Components.Where(c => c.Id != comp.Id);

        // As placement does, and for the same reason: the cell's stated Reference prefix names the
        // instance. Resolved once, read twice — the name below and the seeded parameters further down.
        CcellFile? declaringCcell;
        try { declaringCcell = CellSymbolResolver.ResolveCcell(cellRef, EditModel.SchematicDirectory ?? ""); }
        catch { declaringCcell = null; }   // corrupt .ccell — retype without parameters, as before

        var newComp = new EditableComponent
        {
            InstanceName     = SchematicEditModel.NextAvailableName(
                TakenInstanceNames(remaining.Select(c => c.InstanceName)),
                CellReferenceDesignator.PrefixFor(declaringCcell)),
            Symbol           = SymbolKind.Generic,   // placeholder; rendering uses CellRef
            CellRef          = cellRef,
            // Retyping into a cell instance IS a placement (R-sl3-6) — the user chose this cell now,
            // and the interface they chose it against is the one recorded.
            CellInterfaceHash = PlacedCellRef.HashFor(cellRef, EditModel.SchematicDirectory, KitWorkspaceRoot),
            X = comp.X, Y = comp.Y,
            Rotation         = comp.Rotation,
            MirrorX          = comp.MirrorX,
            ShowTypeLabel    = true,
            ShowInstanceName = true,
        };

        // Seed from the cell's own published interface, exactly as placement does — through the one
        // resolver, so a kit part in memory and a cell on disk are seeded the same way.
        foreach (var cp in declaringCcell?.Parameters ?? [])
            newComp.Parameters.Add(new EditableParameter
            {
                Name            = cp.Name,
                Expression      = cp.DefaultExpression,
                Unit            = cp.Unit,
                Dimension       = cp.Dimension,
                ShowOnSchematic = cp.ShowOnSchematic,
            });

        Execute(new ChangeComponentTypeCommand(EditModel, comp, newComp));
        return true;
    }

    private void HandlePlaceMove(double wx, double wy)
    {
        double sx = EditModel.SnapToGrid(wx);
        double sy = EditModel.SnapToGrid(wy);
        _placeGhostPos = (sx, sy);
        Overlay = Overlay with
        {
            Ghost = BuildPlacementGhost(sx, sy),
        };
    }

    private string GenerateInstanceName(SymbolKind symbol)
        => SchematicEditModel.NextAvailableName(
            TakenInstanceNames(), ComponentTypeRegistry.InstancePrefix(symbol));

    // ── One designator pool across the cell's two primary views (brief-footprint-6 R-fp6-4) ──────

    /// <summary>
    /// The OPEN primary layout's designators for a cell folder, or null when that document is not
    /// open — set by <c>WorkspaceViewModel</c>, which owns both session registries (R-fp6-4c). Null
    /// here (headless, an unsaved schematic, a session with no workspace) falls through to the cached
    /// disk read.
    /// </summary>
    public Func<string, IReadOnlyList<string>?>? OpenSiblingLayoutDesignators { get; set; }

    private readonly SiblingDesignatorCache _siblingDesignators = new();

    /// <summary>How many times the sibling layout has been read off disk — the gate asserts a
    /// counter, not a clock.</summary>
    internal int SiblingDesignatorReads => _siblingDesignators.Reads;

    /// <summary>
    /// Every instance name already spoken for in this cell: this schematic's own components plus the
    /// cell's primary LAYOUT (R-fp6-4a).
    ///
    /// <para>The union, because the design's stated position is that R1 in the layout IS R1 in the
    /// schematic — <see cref="LayoutInstance.DisplayRefDes"/> prefers <c>SchematicId</c> — and two
    /// independent pools contradict it. Scanning only <c>EditModel.Components</c> is how a schematic
    /// placement could take a name a hand-placed part on the board was already silkscreened with, and
    /// Update Layout would then put a second R1 beside it.</para>
    ///
    /// <para><b>A cell with no layout loses nothing</b> (R-fp6-4f): the absent side contributes an
    /// empty set and this behaves exactly as <c>EditModel.Components</c> alone did.</para>
    /// </summary>
    internal IEnumerable<string> TakenInstanceNames()
        => TakenInstanceNames(EditModel.Components.Select(c => c.InstanceName));

    /// <summary>The same union over an explicit own-side set — for the retype path, which must NOT
    /// count the component it is replacing.</summary>
    internal IEnumerable<string> TakenInstanceNames(IEnumerable<string> own)
    {
        if (EditModel.SchematicDirectory is not { Length: > 0 } dir) return own;

        string? cellDir;
        try { cellDir = Path.GetDirectoryName(Path.GetFullPath(dir)); }
        catch { return own; }
        if (cellDir is not { Length: > 0 }) return own;

        var sibling = OpenSiblingLayoutDesignators?.Invoke(cellDir)
                   ?? _siblingDesignators.Get(cellDir, ViewType.Layout);
        return own.Concat(sibling);
    }

    // When a PnTone is placed and a multi-tone HB analysis already exists, copy that analysis's
    // tone frequencies (expression + unit, preserving vars/expressions) into the PnTone's Freq[i].
    //
    // A freshly-placed PnTone is seeded with TWO tones, so a 3+ tone analysis needs the extra
    // Freq[i]/Pavl[i]/Phase[i] rows CREATED, not just assigned — otherwise the source silently
    // keeps driving two tones while the analysis declares more, and the mismatch only surfaces as
    // a commensurability error at Run. New rows inherit tone 1's Pavl/Phase so every tone starts
    // at the same drive level.
    // Graceful: no multi-tone HB, or a blank Freq expression → leaves the seeded defaults alone.
    internal static void AdoptHbTonesIntoPnTone(EditableComponent pnTone, SchematicEditModel model)
    {
        var hb = model.Analyses.OfType<HarmonicBalanceAnalysis>()
            .FirstOrDefault(a => a.ToneExprs.Length >= 2
                && int.TryParse(a.NumFreqsExpr, out int n) && n > 1);
        if (hb is null) return;

        int tones = Math.Min(hb.ToneExprs.Length, AnalysisSettings.Default.HbMaxTones);

        string PavlOf(int i) => pnTone.Parameters
            .FirstOrDefault(p => p.Name == $"Pavl[{i}]")?.Expression ?? "0";
        string PhaseOf(int i) => pnTone.Parameters
            .FirstOrDefault(p => p.Name == $"Phase[{i}]")?.Expression ?? "0";

        string seedPavl  = PavlOf(1);
        string seedPhase = PhaseOf(1);

        for (int i = 1; i <= tones; i++)
        {
            string expr = hb.ToneExprs[i - 1];
            if (string.IsNullOrWhiteSpace(expr)) continue;
            string unit = i - 1 < hb.ToneUnits.Length && !string.IsNullOrEmpty(hb.ToneUnits[i - 1])
                ? hb.ToneUnits[i - 1] : "Hz";

            var fp = pnTone.Parameters.FirstOrDefault(p => p.Name == $"Freq[{i}]");
            if (fp is not null)
            {
                fp.Expression = expr;
                fp.Unit       = unit;
                continue;
            }

            // Tone i does not exist on the source yet — add its whole group, matching the shape
            // ComponentTypeRegistry seeds for tones 1 and 2.
            pnTone.Parameters.Add(new EditableParameter
            {
                Name = $"Freq[{i}]",  Expression = expr,       Unit = unit,
                Dimension = UnitDimension.Frequency, ShowOnSchematic = true,
            });
            pnTone.Parameters.Add(new EditableParameter
            {
                Name = $"Pavl[{i}]",  Expression = seedPavl,   Unit = "dBm",
                Dimension = UnitDimension.Power, ShowOnSchematic = true,
            });
            pnTone.Parameters.Add(new EditableParameter
            {
                Name = $"Phase[{i}]", Expression = seedPhase,  Unit = "deg",
                Dimension = UnitDimension.Angle, ShowOnSchematic = false,
            });
        }
    }

    // Term/TermG/P1Tone share the same s-param port-number space so they never collide as ports —
    // see ComponentTypeRegistry.OwnsUniquePortNum's own doc comment for why this is the one place
    // that predicate is expressed, not a local copy.
    private static int NextFreeTermNum(SchematicEditModel model)
    {
        var used = model.Components
            .Where(c => ComponentTypeRegistry.OwnsUniquePortNum(c.Symbol))
            .Select(c => c.Parameters.FirstOrDefault(p => p.Name == "Num"))
            .Where(p => p != null && int.TryParse(p!.Expression, out _))
            .Select(p => int.Parse(p!.Expression))
            .ToHashSet();
        int num = 1;
        while (used.Contains(num)) num++;
        return num;
    }

    private static int NextFreePinNum(SchematicEditModel model)
    {
        var used = model.Components
            .Where(c => c.Symbol == SymbolKind.Pin)
            .Select(c => c.Parameters.FirstOrDefault(p => p.Name == "Num"))
            .Where(p => p != null && int.TryParse(p!.Expression, out _))
            .Select(p => int.Parse(p!.Expression))
            .ToHashSet();
        int num = 1;
        while (used.Contains(num)) num++;
        return num;
    }

    // ── Edit actions ──────────────────────────────────────────────────────────

    public void DeleteSelection()
    {
        // Step 2b: if segments are specifically selected, delete those segments.
        if (Selection.HasSelectedSegments)
        {
            var segs = Selection.GetSelectedSegments(EditModel);
            if (segs.Count > 0)
            {
                Execute(new DeleteSegmentsCommand(EditModel, segs, Selection.GetSelectedSpans(EditModel)));
                Selection.Clear();
            }
            return;
        }
        var ids = Selection.Ids.ToList();
        if (ids.Count == 0) return;
        Execute(new DeleteCommand(EditModel, ids, newIds => Selection.SetAll(newIds)));
        Selection.Clear();
    }

    /// <summary>Why Sort Placement cannot run on the current selection, or null when it can.</summary>
    public string? SortPlacementRefusal() =>
        RenderModel is null ? "Nothing to sort." : SchematicSortPlacement.Refusal(EditModel, RenderModel, Selection.Ids);

    /// <summary>
    /// Lays the selected, unconnected components out in instance-name order, in the nearest free
    /// space (<see cref="SchematicSortPlacement"/>). Returns the arranged block's world extent for the
    /// view to bring on screen, or null when the selection was refused.
    /// </summary>
    public (double MinX, double MinY, double MaxX, double MaxY)? SortSelectedPlacement()
    {
        if (RenderModel is null) return null;
        if (SchematicSortPlacement.Plan(EditModel, RenderModel, Selection.Ids) is not { } plan) return null;
        Execute(new SortPlacementCommand(EditModel, plan.Moves));
        return plan.Region;
    }

    /// <summary>A planned passive with sites (MWPD, MIDC, MCBL, MCLA, MRPAD, a lumped realisation, and a ladder whose list has G pins): what Place Site Parts
    /// acts on.</summary>
    public static bool HasSites(EditableComponent? comp)
        => comp?.Symbol is SymbolKind.Mwpd or SymbolKind.Midc or SymbolKind.Mcbl or SymbolKind.Mcla or SymbolKind.Mrpad
        || comp?.LumpedLayout() is not null
        || comp?.Symbol is SymbolKind.Mlad && CircuitRF.Core.Devices.Microstrip.LadderPlan.Grounds(
               comp.Parameters.FirstOrDefault(p => p.Name == "Sections")?.Expression) > 0;

    /// <summary>
    /// Place Site Parts (docs/design/rf-passives.md, "Sites"): an ordinary part on each empty site of the planned passive
    /// <paramref name="id"/>, of the value its readout states and with its Footprint (<see cref="PassiveSites.PlaceParts"/>),
    /// as one undoable step. What it placed, and every site it left, is said in Messages.
    /// </summary>
    public void PlaceSiteParts(string id)
    {
        if (EditModel.FindComponent(id) is not { } comp || !HasSites(comp)) return;
        var passive = PassiveSites.Read(EditModel, out string? refusal).FirstOrDefault(p => ReferenceEquals(p.Component, comp));
        if (passive is null)
        {
            _messageSink?.Warning($"{comp.InstanceName}: its sites cannot be read{(refusal is null ? "" : $" — {refusal}")}.");
            return;
        }
        var placement = PassiveSites.PlaceParts(EditModel, passive, SchematicTechnology.Of(EditModel), TakenInstanceNames());
        if (placement.Parts.Count > 0)
        {
            Execute(new PlaceSitePartsCommand(EditModel, placement));
            _messageSink?.Success($"{comp.InstanceName}: placed {string.Join(", ", placement.Parts.Where(p => p.Symbol != SymbolKind.Ground).Select(p => p.InstanceName))}.");
        }
        else if (placement.Notes.Count == 0)
            _messageSink?.Info($"{comp.InstanceName}: every site already has its part.");
        foreach (string note in placement.Notes) _messageSink?.Info(note);
    }

    public void RotateSelection(bool clockwise = false)
    {
        var ids = Selection.Ids.ToList();
        if (ids.Count == 0)
        {
            _placementRot = clockwise
                ? _placementRot switch
                {
                    SymbolRotation.R0   => SymbolRotation.R270,
                    SymbolRotation.R270 => SymbolRotation.R180,
                    SymbolRotation.R180 => SymbolRotation.R90,
                    _                   => SymbolRotation.R0,
                }
                : _placementRot switch
                {
                    SymbolRotation.R0   => SymbolRotation.R90,
                    SymbolRotation.R90  => SymbolRotation.R180,
                    SymbolRotation.R180 => SymbolRotation.R270,
                    _                   => SymbolRotation.R0,
                };
            RebuildOverlay();
            return;
        }
        Execute(new RotateCommand(EditModel, ids, clockwise));
    }

    public void MirrorSelection(bool horizontal = true)
    {
        var ids = Selection.Ids.ToList();
        if (ids.Count == 0)
        {
            // The armed P/T/G ghost (nothing selected): the same reflection a placed part takes.
            _placementRot     = MirrorCommand.MirroredRotation(_placementRot, horizontal);
            _placementMirrorX = !_placementMirrorX;
            RebuildOverlay();
            return;
        }
        Execute(new MirrorCommand(EditModel, ids, horizontal));
    }

    public void NudgeSelection(double dx, double dy)
    {
        // Step 2c: if segments are specifically selected, nudge them perpendicular to their axis.
        if (Selection.HasSelectedSegments)
        {
            NudgeSelectedSegments(dx, dy);
            return;
        }
        var ids = Selection.Ids.ToList();
        if (ids.Count == 0) return;
        var compSnaps = new List<ComponentMoveSnapshot>();
        var objSnaps  = new List<CanvasObjectMoveSnapshot>();
        foreach (var id in ids)
        {
            var comp = EditModel.FindComponent(id);
            if (comp is not null)
            {
                compSnaps.Add(new ComponentMoveSnapshot(comp, comp.X, comp.Y, comp.X + dx, comp.Y + dy));
                continue;
            }
            var obj = EditModel.FindCanvasObject(id);
            if (obj is not null)
                objSnaps.Add(new CanvasObjectMoveSnapshot(obj, obj.X, obj.Y, obj.X + dx, obj.Y + dy));
        }
        if (compSnaps.Count > 0 || objSnaps.Count > 0)
        {
            var detachClears = compSnaps
                .Where(s => s.Component.DetachedPorts.Count > 0)
                .Select(s => new ComponentDetachClearSnapshot(s.Component, new HashSet<int>(s.Component.DetachedPorts)))
                .ToList();

            var sw = Stopwatch.StartNew();
            Execute(new MoveCommand(EditModel, compSnaps, [], objSnaps,
                detachClears: detachClears.Count > 0 ? detachClears : null));
            sw.Stop();
            // RebuildRenderModel() runs inside Execute → NotifyChanged.
            // Report to diagnostics so the measured rebuild time can be observed.
            Debug.WriteLine($"[Perf] NudgeSelection rebuild: {sw.ElapsedMilliseconds} ms " +
                            $"({EditModel.Components.Count} comps, {EditModel.Wires.Count} wires)");
        }
    }

    /// <summary>
    /// Nudges each selected segment perpendicular to its own axis (one grid step).
    /// Horizontal segment → moves vertically (Up/Down arrows).
    /// Vertical segment → moves horizontally (Left/Right arrows).
    /// Preserves pinned-endpoint constraint and simplifies the result.
    /// </summary>
    private void NudgeSelectedSegments(double dx, double dy)
    {
        var segments = Selection.GetSelectedSegments(EditModel);
        if (segments.Count == 0) return;

        var wireSnaps = new List<WireMoveSnapshot>();

        // Group by wire so we apply all selected segments on the same wire together.
        foreach (var group in segments.GroupBy(s => s.WireId))
        {
            var wire = EditModel.FindWire(group.Key);
            if (wire is null || wire.Points.Count < 2) continue;

            var startPoints = wire.Points.ToList();
            var pts         = startPoints.ToList();
            bool changed    = false;

            foreach (var (_, segIdx) in group)
            {
                if (segIdx >= pts.Count - 1) continue;

                bool isHoriz = IsSegmentHorizontal(pts[segIdx], pts[segIdx + 1]);

                // Perpendicular-only: horizontal segment moves vertically; vertical moves horizontally.
                double nudgeDx = isHoriz ? 0 : dx;
                double nudgeDy = isHoriz ? dy : 0;
                if (nudgeDx == 0 && nudgeDy == 0) continue;

                bool startPinned = segIdx == 0
                    && ShouldPinDraggedEndpoint(wire, 0, isHoriz);
                bool endPinned = segIdx == startPoints.Count - 2
                    && ShouldPinDraggedEndpoint(wire, startPoints.Count - 1, isHoriz);

                pts = ComputeSegmentDragPoints(pts, segIdx, nudgeDx, nudgeDy,
                          startPinned, endPinned).ToList();
                changed = true;
            }

            if (!changed) continue;

            var endPoints = SimplifyWirePoints(pts);
            wireSnaps.Add(new WireMoveSnapshot(wire, startPoints, endPoints));
        }

        if (wireSnaps.Count > 0)
            Execute(new MoveCommand(EditModel, [], wireSnaps, []));
    }

    /// <summary>
    /// Normalizes wire points after a segment move: delegates to WireGeometry.NormalizePoints
    /// and applies the "never shrink below 2 points" safety guard so a valid wire stays valid.
    /// </summary>
    private static IReadOnlyList<(double X, double Y)> SimplifyWirePoints(
        IReadOnlyList<(double X, double Y)> pts)
    {
        var result = WireGeometry.NormalizePoints(pts);
        return result.Count >= 2 ? result : pts;
    }

    public void SelectAll()
    {
        var ids = EditModel.Components.Select(c => c.Id)
            .Concat(EditModel.Wires.Select(w => w.Id))
            .Concat(EditModel.CanvasObjects.Select(o => o.Id));
        Selection.SetAll(ids);
    }

    public void DisableSelection(DisableState state)
    {
        var ids = Selection.Ids.ToList();
        if (ids.Count == 0) return;

        // Toggle: if all selected components are already in this state, re-enable them.
        var comps = ids.Select(id => EditModel.FindComponent(id))
                       .OfType<EditableComponent>()
                       .ToList();
        var targetState = (comps.Count > 0 && comps.All(c => c.Disable == state))
            ? DisableState.None
            : state;

        Execute(new SetDisableStateCommand(EditModel, ids, targetState));
    }

    /// <summary>
    /// Marks every port of every selected component as detached (the sanctioned in-place detach).
    /// Detached ports render unconnected, are excluded from net extraction, and make no wires
    /// follow during a subsequent drag. Undoable; clears on the component's next move.
    /// </summary>
    public void DisconnectSelection()
    {
        var ids = Selection.GetSelectedComponentIds(EditModel);
        if (ids.Count == 0) return;
        Execute(new DisconnectCommand(EditModel, ids));
    }

    public void SelectIfUnselected(string id)
    {
        if (!Selection.IsSelected(id)) Selection.SelectOne(id);
    }

    // ── Label visibility ──────────────────────────────────────────────────────

    /// <summary>Toggles ShowTypeLabel or ShowInstanceName on a single component (undoable).</summary>
    public void ToggleLabelVisibility(string compId, bool isTypeLabel)
    {
        var comp = EditModel.FindComponent(compId);
        if (comp is null) return;
        bool current = isTypeLabel ? comp.ShowTypeLabel : comp.ShowInstanceName;
        Execute(new SetLabelVisibilityCommand(EditModel, comp, isTypeLabel, !current));
    }

    /// <summary>Toggles the footprint label on a single component (undoable) — R-fp2-5a.</summary>
    public void ToggleFootprintLabel(string compId)
    {
        var comp = EditModel.FindComponent(compId);
        if (comp is null) return;
        Execute(new SetFootprintLabelVisibilityCommand(EditModel, comp, !comp.ShowFootprintLabel));
    }

    /// <summary>
    /// Whether pin names are on screen for this instance RIGHT NOW — the answer the context menu's
    /// eye icon shows and the toggle flips.
    ///
    /// <para>Read off the render model rather than recomputed, so it is the same answer the renderer
    /// acted on: an instance with no explicit override follows its symbol, and only the render model
    /// has already asked the symbol.</para>
    /// </summary>
    public bool PinNamesVisible(string compId)
    {
        var comp = EditModel.FindComponent(compId);
        if (comp is null) return false;
        if (comp.ShowPinNames is bool explicitly) return explicitly;
        var rc = RenderModel?.Components.FirstOrDefault(c => c.Id == compId);
        return rc is not null && rc.Ports.Any(p => p.ShowName);
    }

    /// <summary>
    /// Whether this instance HAS pin names to show — true for a cell reference that resolves to a
    /// symbol with pins, false for a built-in, whose pin labels are text inside its own artwork and
    /// so are not this toggle's to hide.
    /// </summary>
    public bool CanTogglePinNames(string compId)
    {
        var comp = EditModel.FindComponent(compId);
        if (comp?.CellRef is not { Length: > 0 }) return false;
        var rc = RenderModel?.Components.FirstOrDefault(c => c.Id == compId);
        return rc is { CellRefState: CellSymbolState.Resolved, Ports.Count: > 0 };
    }

    /// <summary>Toggles pin-name visibility on a single component (undoable).</summary>
    public void TogglePinNames(string compId)
    {
        var comp = EditModel.FindComponent(compId);
        if (comp is null) return;
        Execute(new SetPinNameVisibilityCommand(EditModel, comp, !PinNamesVisible(compId)));
    }

    // ── Inline editing ────────────────────────────────────────────────────────

    public void BeginInlineEditForHit(SchematicHitTest.HitResult hit, double screenX, double screenY)
    {
        var comp = EditModel.FindComponent(hit.Id);
        if (comp is null) return;

        switch (hit.Kind)
        {
            // A vendor part's part number and value row open the library search (SchematicViewModel.VendorInline).
            case SchematicHitTest.HitKind.ComponentType when IsVendorPart(comp)
                                                             && BeginVendorInlineEdit(comp, valueRow: false, screenX, screenY):
                break;
            case SchematicHitTest.HitKind.ComponentVendorValue:
                if (IsVendorPart(comp)) BeginVendorInlineEdit(comp, valueRow: true, screenX, screenY);
                break;
            case SchematicHitTest.HitKind.ComponentType:
                InlineEditIncludesName = false; InlineEditSelStart = 0; InlineEditSelLength = -1;
                // Seed with the text that is actually on screen — the cell name for a cell
                // reference (an imported kit part), the registry code otherwise.
                SetInlineEdit(InlineEditKind.ComponentType, hit.Id,
                    comp.TypeLabelText(), screenX, screenY);
                break;
            case SchematicHitTest.HitKind.ComponentName:
                InlineEditIncludesName = false; InlineEditSelStart = 0; InlineEditSelLength = -1;
                SetInlineEdit(InlineEditKind.ComponentName, hit.Id, comp.InstanceName, screenX, screenY);
                break;
            case SchematicHitTest.HitKind.ComponentParam:
            {
                var param = comp.Parameters.ElementAtOrDefault(hit.SubIndex);
                if (param is null) return;

                // A SpiceModel's panel parameters are the DIALOG's to set, and the label on the
                // sheet is a readout of them (owner, 2026-09-01). `Name` says which definition in
                // the file this instance runs; picking it is choosing from what the file actually
                // holds, which is what the dialog's combo is. The inline editor cannot do that — it
                // writes the typed string straight through EditParameterCommand, with nothing
                // resolved and nothing re-read, so a typo leaves an instance naming a definition
                // that is not there and a symbol still drawn for the old one. `File`, `Section`,
                // `PinConfig` and `Pitch` are the same kind of answer (a picker, a browse, a closed
                // vocabulary) and go with it. The TYPE label stays editable and is not this case:
                // it re-resolves against the file and refuses a name the file does not hold.
                if (comp.Symbol == SymbolKind.SpiceModel
                    && SpiceModelSymbolProvider.IsPanelParameter(param.Name)) return;

                // A parameter fixed by the TILE takes no edit anywhere, and this is the route that
                // would otherwise make the dialog's read-only box pointless: tick "show on
                // schematic" and the label is back to writing straight through
                // EditParameterCommand. Refused at the point the editor would OPEN, so the user
                // never types into a box whose text is going to be thrown away.
                if (ComponentTypeRegistry.IsStructuralParameter(comp.Symbol, param.Name))
                {
                    _messageSink?.Info(
                        $"{param.Name} is set by the {ComponentTypeRegistry.DisplayName(comp.Symbol)} "
                      + "symbol itself and cannot be edited.");
                    return;
                }

                // A Filter held to its LC Filter Designer design (Use Synthesis) takes these values from
                // Synthesise… only; the dialog greys their rows, and the label would otherwise write past it.
                if (Filters.FilterPlacement.IsLockedParameter(comp, param.Name))
                {
                    _messageSink?.Info(
                        $"{comp.InstanceName}'s {param.Name} comes from its LC Filter Designer design: change it with "
                      + "Synthesise…, or untick Use Synthesis in its Properties to edit it as a plain Filter.");
                    return;
                }

                _inlineEditParam = param;

                bool nameMode = comp.Symbol is SymbolKind.Var or SymbolKind.Meas or SymbolKind.Sdd;
                InlineEditIncludesName = nameMode;

                string init;
                if (nameMode)
                {
                    init = FullParamLabel(param);
                    InlineEditSelStart = 0; InlineEditSelLength = -1;
                }
                else
                {
                    init = ParamInlineInitValue(param);
                    InlineEditSelStart  = 0;
                    InlineEditSelLength = string.IsNullOrEmpty(param.Unit) ? -1 : param.Expression.Length;
                }
                SetInlineEdit(InlineEditKind.ComponentParam, hit.Id, init, screenX, screenY);
                break;
            }
        }
    }

    public void BeginWireNodeLabelEdit(
        string wireId, double worldX, double worldY, double screenX, double screenY)
    {
        var existing = EditModel.NetLabels.FirstOrDefault(l =>
            Math.Abs(l.X - worldX) < 150 && Math.Abs(l.Y - worldY) < 80);
        // One label per electrical node: if the clicked wire's node already carries a label —
        // here, or elsewhere on the node via a T-junction / crossing — edit THAT label instead of
        // creating a second one. Makes a duplicate impossible by construction.
        bool moveLabel = false;
        if (existing is null)
        {
            var nodeLabel = NetExtractor.FindNodeLabel(EditModel, wireId);
            if (nodeLabel is not null)
            {
                // The label lives elsewhere on this net — inform the user, then let them edit or
                // rename it. Committing will also move the label to the double-clicked segment.
                _messageSink?.Info(
                    $"Net already named '{nodeLabel.Name}' — editing here moves the label to this wire.");
                existing  = nodeLabel;
                moveLabel = true;
            }
        }
        _inlineEditExistingNetLabel = existing;
        _inlineEditMoveLabel        = moveLabel;
        _inlineEditWorldX = worldX;
        _inlineEditWorldY = worldY;
        InlineEditIncludesName = false; InlineEditSelStart = 0; InlineEditSelLength = -1;
        SetInlineEdit(InlineEditKind.WireNetLabel, wireId, existing?.Name ?? "", screenX, screenY);
    }

    public void BeginInlineEdit(EditableComponent comp, EditableParameter param,
                                double screenX, double screenY)
    {
        // Same refusal as the double-click route above, for the same reason — this is the other way
        // in, and a guard on only one of them is no guard at all.
        if (ComponentTypeRegistry.IsStructuralParameter(comp.Symbol, param.Name))
        {
            _messageSink?.Info(
                $"{param.Name} is set by the {ComponentTypeRegistry.DisplayName(comp.Symbol)} "
              + "symbol itself and cannot be edited.");
            return;
        }

        _inlineEditParam = param;
        InlineEditIncludesName = false;
        InlineEditSelStart  = 0;
        InlineEditSelLength = string.IsNullOrEmpty(param.Unit) ? -1 : param.Expression.Length;
        SetInlineEdit(InlineEditKind.ComponentParam, comp.Id,
            ParamInlineInitValue(param), screenX, screenY);
    }

    /// <summary>Initial text for the inline edit box: "Expression Unit" (unit omitted when empty).</summary>
    private static string ParamInlineInitValue(EditableParameter p)
        => string.IsNullOrEmpty(p.Unit) ? p.Expression : $"{p.Expression} {p.Unit}";

    /// <summary>Full editable label "Name = Expr Unit" (used for VAR/SDD where the name is editable).</summary>
    private static string FullParamLabel(EditableParameter p)
        => string.IsNullOrEmpty(p.Name) ? ParamInlineInitValue(p) : $"{p.Name} = {ParamInlineInitValue(p)}";

    private void SetInlineEdit(InlineEditKind kind, string targetId, string value,
                               double screenX, double screenY)
    {
        _inlineEditKind     = kind;
        _inlineEditTargetId = targetId;
        InlineEditValue     = value;
        InlineEditScreenX   = screenX;
        InlineEditScreenY   = screenY;
        IsInlineEditing     = true;
    }

    public void CommitInlineEdit()
    {
        // Idempotency guard: a second call (Enter+LostFocus race or stale deferred post) is a no-op.
        if (_inlineEditKind == InlineEditKind.None) return;

        // Capture locals and clear VM state immediately so any deferred re-entry sees None and exits.
        // Reading captured locals (not fields) also prevents cross-contamination when the user has
        // already started editing a different component before the deferred call fires.
        var kind         = _inlineEditKind;
        var targetId     = _inlineEditTargetId;
        var param        = _inlineEditParam;
        var label        = _inlineEditExistingNetLabel;
        var moveLabel    = _inlineEditMoveLabel;
        var worldX       = _inlineEditWorldX;
        var worldY       = _inlineEditWorldY;
        var includesName = InlineEditIncludesName;
        string newVal    = InlineEditValue.Trim();
        var vendorPick   = SelectedVendorInlineMatch;

        CancelInlineEdit();  // zero out all fields now — deferred call hits None guard above

        switch (kind)
        {
            case InlineEditKind.VendorPart:
                CommitVendorInline(targetId ?? "", newVal, vendorPick);
                break;

            case InlineEditKind.ComponentType:
            {
                var comp = EditModel.FindComponent(targetId ?? "");
                if (comp is null) break;

                // Typing the label back unchanged is not an edit. Without this a cell-reference
                // component (an imported kit part) fell straight through to TryParseCode, which
                // cannot parse a cell name, and answered a no-op with a bogus warning.
                if (newVal == comp.TypeLabelText()) break;

                // A SpiceModel's type label IS its `Name` parameter — which definition in the file
                // it runs (EditableComponent.TypeLabelText). Editing the label therefore picks a
                // different definition rather than a different COMPONENT TYPE, which is what the
                // label says it does; without this the text fell through to TryParseCode and
                // answered with a warning listing R, L, C and Z2P.
                if (comp.Symbol == SymbolKind.SpiceModel)
                {
                    if (TryChangeSpiceModelDefinition(comp, newVal)) break;
                    _messageSink?.Warning(
                        $"'{newVal}' is not defined in this component's SPICE file. Open its " +
                        "parameters to see what the file holds.");
                    break;
                }

                if (!ComponentTypeRegistry.TryParseCode(newVal, out var newKind, out int parsedPortCount))
                {
                    // Not a built-in code — try a cell of that name. This is what makes swapping
                    // one kit part for another (or a built-in for a kit part) the same gesture as
                    // any other type change, rather than a delete-and-re-place.
                    if (TryChangeToCellType(comp, newVal)) break;
                    _messageSink?.Warning($"Unknown component type: '{newVal}' — use R, L, C, V, GND, FET, Z2P, SDD3, … or the name of a cell in this workspace.");
                    break;
                }
                // A cell reference always replaces: its placeholder Symbol is Generic, so comparing
                // kinds alone would silently refuse "kit part → built-in".
                if (comp.CellRef is not null
                    || newKind != comp.Symbol
                    || (parsedPortCount > 0 && parsedPortCount != comp.PortCount))
                {
                    // Build the replacement component: same position/rotation/mirror, new Id/name/params.
                    // Exclude the old component from naming so its slot is treated as free.
                    string prefix    = ComponentTypeRegistry.InstancePrefix(newKind);
                    var    remaining = EditModel.Components.Where(c => c.Id != comp.Id);
                    string newName   = SchematicEditModel.NextAvailableName(
                        TakenInstanceNames(remaining.Select(c => c.InstanceName)), prefix);
                    // Use parsed port count N for variadic types; fall back to SymbolPortDefs for fixed-pin types.
                    int    portCount = parsedPortCount > 0 ? parsedPortCount : SymbolPortDefs.For(newKind).Length;
                    var    typeInfo  = ComponentTypeRegistry.Get(newKind);
                    var    newComp   = new EditableComponent
                    {
                        InstanceName     = newName,
                        Symbol           = newKind,
                        X = comp.X, Y = comp.Y,
                        Rotation         = comp.Rotation,
                        MirrorX          = comp.MirrorX,
                        ShowTypeLabel    = typeInfo.DefaultShowTypeLabel,
                        ShowInstanceName = typeInfo.DefaultShowInstanceName,
                    };
                    foreach (var dp in ComponentTypeRegistry.DefaultParameters(newKind, portCount))
                        newComp.Parameters.Add(new EditableParameter
                            { Name = dp.Name, Expression = dp.Expression, Unit = dp.Unit, ShowOnSchematic = dp.ShowOnSchematic, Dimension = dp.Dimension });
                    // A part made by typing its type is as new as one placed from the palette: its GHz rows read
                    // in the preferred unit too (Settings ▸ General ▸ Units).
                    PreferredUnits.ApplyToNewFrequencyRows(newComp.Parameters, PreferredUnits.Frequency);
                    // Auto-assign the next-free Num so a type-change to Pin/Term/TermG/P1Tone never
                    // duplicates. Routed through ComponentTypeRegistry.OwnsUniquePortNum, not a
                    // hand-typed SymbolKind test — a bare "newKind == SymbolKind.Term" check here was
                    // the second of two gaps TermG fell through (docs/sonnet-briefs/
                    // brief-misc-termg-units-technologies.md §1): typing "TG" over an existing
                    // component never got a fresh Num.
                    if (ComponentTypeRegistry.OwnsUniquePortNum(newKind))
                    {
                        var np = newComp.Parameters.FirstOrDefault(p => p.Name == "Num");
                        if (np is not null) np.Expression = NextFreeTermNum(EditModel).ToString();
                    }
                    else if (newKind == SymbolKind.Pin)
                    {
                        var np = newComp.Parameters.FirstOrDefault(p => p.Name == "Num");
                        if (np is not null) np.Expression = NextFreePinNum(EditModel).ToString();
                    }
                    ApplyDefaultFootprint(newComp);
                    Execute(new ChangeComponentTypeCommand(EditModel, comp, newComp));

                }
                break;
            }
            case InlineEditKind.ComponentName:
            {
                var comp = EditModel.FindComponent(targetId ?? "");
                if (comp is null || newVal.Length == 0 || newVal == comp.InstanceName) break;
                Execute(new RenameComponentCommand(EditModel, comp, newVal));
                break;
            }
            case InlineEditKind.ComponentParam:
            {
                if (param is null) break;
                if (newVal.Length == 0) break;

                string newName = param.Name;
                string rest    = newVal;
                if (includesName)
                {
                    int eq = newVal.IndexOf('=');
                    if (eq >= 0)
                    {
                        newName = newVal[..eq].Trim();
                        rest    = newVal[(eq + 1)..].Trim();
                    }
                    // No '=' typed → name unchanged, treat the whole text as the value.
                }

                var (expr, unit) = ParseExpressionUnit(rest, param);
                if (newName != param.Name || expr != param.Expression || unit != param.Unit)
                {
                    var comp = EditModel.FindComponent(targetId ?? "");
                    if (comp?.Symbol is SymbolKind.Deembed && param.Name == "File"
                        && SnpPathPolicy.Resolve(expr, WorkspaceRoot, EditModel.SchematicDirectory) is { } probe
                        && RfCore.TouchstoneIO.TryGetPortCount(probe, out int ports, out _)
                        && DeembedFile.OddPortsRefusal(probe, ports) is { } odd)
                        _messageSink?.Post(Messages.MessageLevel.Warning, $"{comp.InstanceName}: {odd}");
                    else if (comp?.Symbol is SymbolKind.Snp or SymbolKind.EmFieldData or SymbolKind.Deembed && param.Name == "File")
                        Execute(new SetSnpFileCommand(EditModel, comp, expr, WorkspaceRoot));
                    else
                        Execute(new EditParameterCommand(EditModel, param, expr, unit, newName));
                }
                break;
            }
            case InlineEditKind.CanvasText:
            {
                string written = newVal.Replace("\r\n", "\n").TrimEnd('\n');
                if (EditModel.FindCanvasObject(targetId ?? "") is not EditableText txt || txt.Text == written) break;
                Execute(new SetCanvasObjectPropertyCommand<string>(
                    EditModel, txt, "Text", txt.Text, written, v => txt.Text = v));
                break;
            }
            case InlineEditKind.WireNetLabel:
            {
                if (newVal.Length == 0)
                {
                    // Cleared: delete the existing label (node reverts to its implicit name, nothing rendered).
                    // Nothing to do when there was no label (empty new label was never placed).
                    if (label is not null)
                        Execute(new DeleteCommand(EditModel, new[] { label.Id }));
                    break;
                }
                if (label is not null)
                {
                    if (moveLabel)
                    {
                        // User double-clicked a different wire in the same net — move the label
                        // to the clicked segment (re-anchor) and rename if the name changed.
                        var ownerWire = EditModel.FindWire(targetId ?? "");
                        Execute(new MoveNetLabelAnchorCommand(EditModel, label, newVal, ownerWire, worldX, worldY));
                    }
                    else if (newVal != label.Name)
                    {
                        Execute(new RenameNetLabelCommand(EditModel, label, newVal));
                    }
                }
                else
                {
                    // Anchor the new label to the double-clicked wire (targetId): project the placement
                    // point onto its nearest segment so the label rides that segment. The perpendicular
                    // gap from ClassifySegmentAt is captured as the anchor's world offset.
                    var newLabel  = new EditableNetLabel { Name = newVal, X = worldX, Y = worldY };
                    var ownerWire = EditModel.FindWire(targetId ?? "");
                    if (ownerWire is not null && ownerWire.Points.Count >= 2)
                        newLabel.AnchorToWire(ownerWire, worldX, worldY);
                    Execute(new PlaceNetLabelCommand(EditModel, newLabel));
                }
                break;
            }
        }
    }

    public void CancelInlineEdit()
    {
        IsInlineEditing             = false;
        _inlineEditKind             = InlineEditKind.None;
        _inlineEditTargetId         = null;
        _inlineEditParam            = null;
        _inlineEditExistingNetLabel = null;
        _inlineEditMoveLabel        = false;
        InlineEditValue             = "";
        InlineEditIncludesName      = false;
        InlineEditSelStart          = 0;
        InlineEditSelLength         = -1;
        ClearVendorInline();
    }

    /// <summary>
    /// Splits "2.5 nH" → ("2.5", "nH"). The last whitespace-separated token is treated as
    /// a unit if it starts with a letter (e.g. "nH", "pF", "ohm"); otherwise the whole string
    /// is the expression and the unit is empty.
    /// </summary>
    private static (string Expression, string Unit) ParseExpressionUnit(string raw)
    {
        raw = raw.Trim();
        int lastSpace = raw.LastIndexOf(' ');
        if (lastSpace > 0)
        {
            string tail = raw[(lastSpace + 1)..];
            if (tail.Length > 0 && char.IsLetter(tail[0]))
                return (raw[..lastSpace].Trim(), tail);
        }
        return (raw, "");
    }

    /// <summary>
    /// Param-aware overload: splits "1Ω" → ("1","Ω") by checking whether the trailing
    /// run of unit glyphs matches the param's known unit or a recognised engine unit.
    /// Falls back to the spaced parse, then (raw,"") when nothing matches.
    /// </summary>
    internal static (string Expression, string Unit) ParseExpressionUnit(string raw, EditableParameter p)
    {
        raw = raw.Trim();
        // 1) Spaced unit (existing behaviour): "2.5 nH" → ("2.5","nH").
        int lastSpace = raw.LastIndexOf(' ');
        if (lastSpace > 0)
        {
            string tail = raw[(lastSpace + 1)..];
            if (tail.Length > 0 && char.IsLetter(tail[0]))
                return (raw[..lastSpace].Trim(), tail);
        }
        // 2) No-space trailing unit remap: "1Ω" → ("1","Ω"), "2.5nH" → ("2.5","nH").
        if (TrySplitTrailingUnit(raw, p, out var expr2, out var unit2))
            return (expr2, unit2);
        return (raw, "");
    }

    // Lifts only a WHOLE `<number><unit>` value (Units.TrySplitGluedNumber, the shape the .cnl reader lifts too). A
    // trailing-run splitter tore `10um + 1mil` into `10um + 1` and a unit `mil` once unit literals existed; an expression
    // with literals in it is left whole, where the engine reads each literal itself.
    private static bool TrySplitTrailingUnit(string raw, EditableParameter p,
                                             out string expr, out string unit)
    {
        expr = raw; unit = "";
        if (!Units.TrySplitGluedNumber(raw, out var number, out var run)) return false;

        bool matchesParam = !string.IsNullOrEmpty(p.Unit)
            && string.Equals(run, p.Unit, StringComparison.OrdinalIgnoreCase);
        bool recognized = Units.IsRecognizedUnit(UnitNormalizer.ToEngineUnit(run))
            && !(run.Length == 1 && IsBareSiPrefix(run[0]));
        if (!matchesParam && !recognized) return false;

        expr = number;
        unit = matchesParam ? p.Unit : run;                  // canonical casing from the param
        return true;
    }

    private static bool IsBareSiPrefix(char c)
        => "TGMkmunpf".IndexOf(c) >= 0;

    // ── Misc helpers ──────────────────────────────────────────────────────────

    public EditableComponent? GetComponentAtPoint(double wx, double wy)
    {
        if (RenderModel is null || SpatialIndex is null) return null;
        var hit = SchematicHitTest.Test(EditModel, RenderModel, SpatialIndex, wx, wy, zoom: CanvasZoom);
        return hit.Kind == SchematicHitTest.HitKind.Component
            ? EditModel.FindComponent(hit.Id)
            : null;
    }

    public void PlaceDot(double wx, double wy)
    {
        // INVARIANT (§5.1): a junction dot is valid ONLY on a genuine 4-way wire crossing. Snap to
        // the nearest crossing within tolerance; if there is none, create nothing — the user cannot
        // place an inert dot in empty space, on a lone wire, or at a T/merge (those connect without
        // a dot). This keeps every dot an unambiguous crossing-union for net extraction (6e).
        if (SpatialIndex is null) return;
        var (found, cx, cy) = SchematicHitTest.NearestWireCrossing(EditModel, SpatialIndex, wx, wy, 15);
        if (!found)
        {
            _messageSink?.Warning("A junction dot must be placed on a wire crossing.");
            return;
        }
        Execute(new PlaceDotCommand(EditModel, new EditableDot { X = cx, Y = cy }));
    }

    public void DropBitmap(string path, double worldX, double worldY)
    {
        if (string.IsNullOrEmpty(path)) return;

        // Size to the image's native aspect ratio (fit ~300 world units on the long edge)
        // so non-3:2 images are not skewed. Falls back to 300×200 if the file can't be decoded.
        const double fit = Clipboard.PictureClipboard.SchematicPlacementLongEdge;
        double w = 300.0, h = 200.0;
        if (SchematicRenderer.TryGetBitmapPixelSize(path) is { } px && px.Width > 0 && px.Height > 0)
        {
            if (px.Width >= px.Height) { w = fit; h = fit * px.Height / px.Width; }
            else                       { h = fit; w = fit * px.Width  / px.Height; }
        }

        var bm = new EditableBitmap
        {
            ImagePath = path,
            X         = EditModel.SnapToGrid(worldX),
            Y         = EditModel.SnapToGrid(worldY),
            Width     = w,
            Height    = h,
        };
        Execute(new PlaceCanvasObjectCommand(EditModel, bm));
    }

    public void FinishCurrentWire() => FinishWire();
    public bool IsDrawingWire => _wirePoints.Count > 0;

    private void CancelCurrentOp()
    {
        // Restore wire points if a segment drag was in progress (points were mutated live).
        if (_isSegmentDrag && _segmentDragWireId is not null && _segmentDragStartPoints is not null)
        {
            var wire = EditModel.FindWire(_segmentDragWireId);
            if (wire is not null)
            {
                wire.Points.Clear();
                wire.Points.AddRange(_segmentDragStartPoints);
            }
            // Restore any T-junction stems moved live during the drag.
            if (_segmentDragStems is not null)
                foreach (var stem in _segmentDragStems)
                {
                    stem.Wire.Points.Clear();
                    stem.Wire.Points.AddRange(stem.StartPoints);
                }
            // Restore any crossing-dots moved live during the drag.
            if (_segmentDragCrossDots is not null)
                foreach (var (dot, sx, sy) in _segmentDragCrossDots)
                {
                    dot.X = sx; dot.Y = sy;
                }
        }
        ClearSegmentDragState();
        // Clear segment selection without firing Changed; the Overlay update below carries it.
        Selection.ClearSegmentsSilent();

        // Restore edit-model positions if a drag was in progress (positions were mutated live).
        if (_isDragging)
        {
            if (_dragStartCompPositions is not null)
                foreach (var (id, start) in _dragStartCompPositions)
                {
                    var comp = EditModel.FindComponent(id);
                    if (comp is not null) { comp.X = start.X; comp.Y = start.Y; }
                }
            if (_dragWireInfo is not null)
                foreach (var (id, info) in _dragWireInfo)
                {
                    var wire = EditModel.FindWire(id);
                    if (wire is not null) RestoreWirePoints(wire, info.StartPoints);
                }
            if (_dragUnselectedWirePoints is not null)
                foreach (var wire in EditModel.Wires)
                {
                    if (!_dragUnselectedWirePoints.TryGetValue(wire.Id, out var orig)) continue;
                    RestoreWirePoints(wire, orig);
                }
            if (_dragStartObjPositions is not null)
                foreach (var (id, start) in _dragStartObjPositions)
                {
                    var obj = EditModel.FindCanvasObject(id);
                    obj?.MoveTo(start.X, start.Y);
                }
        }

        // Restore bitmap dimensions if a resize was in progress (dimensions were mutated live).
        if (_isObjResizing && _resizeObjId is not null)
        {
            var obj = EditModel.FindCanvasObject(_resizeObjId);
            if (obj is not null)
            {
                obj.X = _resizeObjOrigX; obj.Y = _resizeObjOrigY;
                obj.Width = _resizeObjOrigW; obj.Height = _resizeObjOrigH;
            }
        }

        if (_wirePoints.Count > 0) { _wirePoints.Clear(); RebuildOverlay(); }
        ClearPasteGhost();
        // Leaving the Text tool places a typed text; Escape empties the buffer before it gets here.
        if (_isTypingText) CommitText();
        _isRubberBanding = false;
        ClearDragState();
        CancelInlineEdit();
        _moveLabelComps = [];
        _moveLabelPhase = MoveLabelPhase.Picking;
        // Arming a tool waits for the first mouse move before showing a ghost — so the remembered
        // position goes with the ghost itself, or a newly-armed part would appear at wherever the
        // pointer last happened to be, which may not even be over this canvas. (A KEYBOARD-armed part is
        // shown at once by SchematicCanvas.ShowPlacementGhostAtPointer, which checks the pointer is over it.)
        _placeGhostPos = null;
        // Clear drag overrides and segment highlight so the renderer falls back to model positions.
        _rectStart = null;
        Overlay = Overlay with { RubberBand = null, WirePreview = null, Ghost = null, TextPreview = null, ShapePreview = null,
                                 ComponentDragPositions = null, WireDragPoints = null,
                                 LabelDragOffsets = null, CanvasObjectDragPositions = null,
                                 SelectedWireSegments = SchematicOverlay.EmptySegments,
                                 // A cancelled scale drag's handles go back to the restored picture.
                                 CanvasObjectScaleBox = PictureScaleBox(
                                     Selection.GetSelectedComponentIds(EditModel),
                                     Selection.GetSelectedWireIds(EditModel),
                                     Selection.GetSelectedCanvasObjectIds(EditModel)) };
    }

    // ── Clipboard ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Copies (or cuts) the current selection to the system clipboard.
    /// Mirrors the logic in SchematicView.axaml.cs CopySelectionToClipboardAsync so the
    /// Edit menu can invoke it without going through the canvas.
    /// </summary>
    public async Task ClipboardCopyAsync(IClipboard clipboard, bool cut = false)
    {
        var comps = Selection.GetSelectedComponentIds(EditModel)
            .Select(id => EditModel.FindComponent(id)).OfType<EditableComponent>().ToList();
        var wires = Selection.GetSelectedWireIds(EditModel)
            .Select(id => EditModel.FindWire(id)).OfType<EditableWire>().ToList();
        var objs  = Selection.GetSelectedCanvasObjectIds(EditModel)
            .Select(id => EditModel.FindCanvasObject(id)).OfType<EditableCanvasObject>().ToList();

        // Per-segment selection: each segment becomes a 2-point wire.
        var wholeWireIds = new HashSet<string>(wires.Select(w => w.Id));
        foreach (var (wireId, segIdx) in Selection.GetSelectedSegments(EditModel))
        {
            if (wholeWireIds.Contains(wireId)) continue;
            var srcWire = EditModel.FindWire(wireId);
            if (srcWire is null || segIdx >= srcWire.Points.Count - 1) continue;
            var segWire = new EditableWire();
            segWire.Points.Add(srcWire.Points[segIdx]);
            segWire.Points.Add(srcWire.Points[segIdx + 1]);
            wires.Add(segWire);
        }

        if (comps.Count == 0 && wires.Count == 0 && objs.Count == 0) return;

        var netLabels = CopiedNetLabels(comps, wholeWireIds);
        await SchematicClipboard.CopyAsync(clipboard, comps, wires, objs, EditModel.GridSize,
                                           netLabels, EditModel.SchematicDirectory,
                                           technologyPath: SchematicTechnology.Resolve(EditModel).Path);
        if (cut) DeleteSelection();
    }

    /// <summary>
    /// The net labels a copy carries: each one anchored to a wire copied whole, and each free-standing one on a copied
    /// part's pin — the label that joins that pin by name, which an imported schematic places on every pin it could not
    /// wire, and which a delete of the part takes with it (<c>DeleteCommand</c>, brief DFR26-5).
    /// </summary>
    internal List<EditableNetLabel> CopiedNetLabels(IReadOnlyList<EditableComponent> comps, IReadOnlySet<string> wholeWireIds)
    {
        const double tol = SchematicEditModel.ConnectTolerance;
        var pins = comps.SelectMany(c => EditModel.PortDefsOf(c).Select(d => EditModel.PortWorldOf(c, d))).ToList();
        return [.. EditModel.NetLabels.Where(n => n.IsAnchored
            ? wholeWireIds.Contains(n.OwnerWireId)
            : pins.Any(p => SchematicGeometry.CoincidentPoints(p.X, p.Y, n.X, n.Y, tol)))];
    }

    /// <summary>Pastes from the system clipboard into the schematic (undoable).</summary>
    public async Task ClipboardPasteAsync(IClipboard clipboard)
    {
        // Pictures copied in a layout paste here as pictures of the same files, sized as a schematic
        // sizes a dropped picture. Only the pictures come across — nothing else in a layout has a
        // schematic counterpart — and a layout copy with none falls through to the paths below.
        if (await Clipboard.PictureClipboard.LayoutPicturesAsync(clipboard) is { Count: > 0 } layoutPictures)
        {
            PasteFragment([], [], [.. Clipboard.PictureClipboard.ToSchematic(layoutPictures)], EditModel.GridSize);
            return;
        }

        // Texts copied in the symbol editor paste here as schematic text (Clipboard.TextClipboard), and
        // only the texts; a symbol copy with none falls through, and is ignored below as it always was.
        if (await Clipboard.TextClipboard.SymbolTextsAsSchematicAsync(clipboard) is { Count: > 0 } symbolTexts)
        {
            PasteFragment([], [], [.. symbolTexts], EditModel.GridSize);
            return;
        }

        var result = await SchematicClipboard.PasteAsync(clipboard, destinationDirectory: EditModel.SchematicDirectory);
        if (result is null)
        {
            // Not schematic content, but a picture copied in another program can still have its drawing in it.
            if (await PictureDrawingClipboard.ReadAsync(clipboard) is { } drawing) { PastePictureDrawing(drawing); return; }

            // Nor that: a parts table copied from a spreadsheet or a PDF places its
            // parts. Any other text is left alone, exactly as before.
            string? text = null;
            try { text = await clipboard.TryGetTextAsync(); }
            catch { return; }
            PlaceBomTable(text, source: "the clipboard");
            return;
        }
        var (comps, wires, cobjs, srcGrid, netLabels, _) = result.Value;
        PasteFragment(comps, wires, cobjs, srcGrid, netLabels);
    }

    /// <summary>Set by the workspace: a paste has made new cells, which its tree does not list yet.</summary>
    public Action? CellsCreated { get; set; }

    /// <summary>A schematic picture's drawing, pasted as a copy of it would be. A cell this workspace does not have is made first.</summary>
    internal void PastePictureDrawing(CircuitRF.Design.PictureData.PictureDrawing drawing)
    {
        if (drawing.IsLayout || drawing.IsThreeD)
        {
            _messageSink?.Warning($"The copied picture is of a {(drawing.IsLayout ? "layout" : "3D view")}: paste it into one.");
            return;
        }
        string? root = KitWorkspaceRoot;
        try
        {
            var (model, made) = CircuitRF.Design.PictureData.PictureSchematicImport.ToModel(drawing, EditModel.SchematicDirectory, root, root);
            foreach (string warning in made.Warnings) _messageSink?.Warning(warning);
            if (made.CreatedCellDirs.Count > 0) CellsCreated?.Invoke();
            if (model.Dots.Count > 0) _messageSink?.Warning($"{model.Dots.Count} joined wire crossing(s) are not joined in a paste: join them again.");
            PasteFragment(model.Components, model.Wires, model.CanvasObjects, model.GridSize, model.NetLabels);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _messageSink?.Error($"Paste: {ex.Message}"); }
    }

    /// <summary>
    /// Places an already-deserialized clipboard fragment. With the pointer over the canvas it arms a
    /// ghost that follows the pointer until a click places it (<c>SchematicViewModel.PasteGhost.cs</c>);
    /// otherwise it positions it relative to the current view (<see cref="SchematicPasteGeometry"/>)
    /// and executes the undoable paste at once, with the pasted objects selected. The single entry
    /// point for both paste paths (canvas Ctrl+V and Edit menu), so they cannot drift apart.
    /// </summary>
    public void PasteFragment(
        List<EditableComponent> comps,
        List<EditableWire> wires,
        List<EditableCanvasObject> cobjs,
        double sourceGridSize,
        IReadOnlyList<EditableNetLabel>? netLabels = null)
    {
        if (comps.Count == 0 && wires.Count == 0 && cobjs.Count == 0) return;

        if (PointerWorldProvider?.Invoke() is { } pointer)
        {
            ArmPasteGhost(comps, wires, cobjs, sourceGridSize, netLabels, pointer.X, pointer.Y);
            return;
        }

        var (dx, dy) = SchematicPasteGeometry.Offset(
            comps, wires, cobjs, ViewportProvider?.Invoke(), EditModel.GridSize, occupied: OccupiedByComponent);
        CommitPaste(comps, wires, cobjs, sourceGridSize, netLabels, dx, dy);
    }
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Layout;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Renderers;
using CircuitRF.Ui.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.Layout;

/// <summary>One row of the current-layer picker: the layer's <see cref="LayerKey"/>, display name,
/// and swatch color (mirrors whichever of <see cref="Technology.Layers"/> or
/// <see cref="FallbackPalette"/> resolved it). A top-level type (not nested in the view model) so
/// XAML can reference it directly as a DataTemplate's <c>x:DataType</c>.</summary>
public sealed record LayerPickerItem(LayerKey Key, string Name, Rgba Color)
{
    /// <summary>Avalonia <c>Color</c> for the swatch <c>Border.Background</c> binding — never bind
    /// the raw <see cref="Rgba"/> directly (it has no implicit Brush conversion).</summary>
    public Avalonia.Media.Color SwatchColor => Avalonia.Media.Color.FromArgb(Color.A, Color.R, Color.G, Color.B);
}

/// <summary>
/// ViewModel for the Layout Editor. Owns the document's own <see cref="UndoRedoStack"/> — every
/// drawn shape is a fine-grained <see cref="IUiCommand"/> (<see cref="AddShapeCommand"/>), NOT a
/// whole-model snapshot. This is a deliberate departure from the <c>.ctech</c> editor
/// (<c>TechEditorViewModel</c>), which snapshots a whole <c>Technology</c> per edit because a
/// technology is tens of layers and a handful of stackup entries — cheap to clone. A layout can hold
/// 10³–10⁶ shapes (docs/design/layout-view.md §5.1), so cloning the whole model per edit is exactly
/// what that budget forbids; only <see cref="AddShapeCommand"/> exists in L1b, but the plumbing
/// (<see cref="Execute"/>, per-document stack, restore-at-original-index) is built for the dozen
/// more commands L1c/L1d add on top.
/// </summary>
public sealed partial class LayoutEditorViewModel : ObservableObject
{
    private readonly IMessageSink? _messageSink;

    /// <summary>The L0a container this document edits.</summary>
    public LayoutView Model { get; }

    // ── Undo (L1b) ───────────────────────────────────────────────────────────

    private readonly UndoRedoStack _undoRedo = new();
    public UndoRedoStack UndoRedo => _undoRedo;

    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }

    /// <summary>Executes a mutation and pushes it onto this document's own undo stack. One user
    /// gesture is one call to Execute — however many vertices/points it took to build the shape.
    /// R-pc-13: refused (reported, never a silent no-op — R13a) while <see cref="IsPCellReadOnly"/>;
    /// <see cref="DetachFromPCell"/> is the escape hatch.</summary>
    public void Execute(IUiCommand cmd)
    {
        if (IsPCellReadOnly)
        {
            _messageSink?.Warning(PCellReadOnlyReason);
            return;
        }
        _undoRedo.Execute(cmd);
    }

    [ObservableProperty] private bool _isDirty;

    /// <summary>
    /// True after a DisplayUnit/SnapDbu edit that has not yet been saved. Kept separate from
    /// <see cref="UndoRedoStack.IsModified"/> because those two preferences deliberately carry NO
    /// undo entry (§1.3/§1.5) — <see cref="IsDirty"/> is the OR of this flag and the undo stack's
    /// modified state, so either kind of unsaved change dirties the document, and
    /// <see cref="MarkSaved"/> clears both together.
    /// </summary>
    private bool _prefsDirty;

    private void RefreshDirty() => IsDirty = _prefsDirty || WiresModified || _undoRedo.IsModified;

    /// <summary>Marks the document modified for a change that deliberately carries no undo entry —
    /// the orientation link Update Layout / Update Schematic record on an instance
    /// (<see cref="LayoutInstance.OrientationLink"/>), which is lost at close unless it is saved.
    /// Rides the same flag as the preference edits, so <see cref="MarkSaved"/> clears it.</summary>
    internal void MarkBookkeepingDirty()
    {
        _prefsDirty = true;
        RefreshDirty();
    }

    /// <summary>Records the current state (undo position + preference edits) as the clean,
    /// just-saved baseline. Call after the document has been written to disk.</summary>
    public void MarkSaved()
    {
        _prefsDirty = false;
        _undoRedo.MarkSaved();
        // WB40: a wirebond cell's wires live in a `.wBond` beside its `.clay` and travel with it.
        // Here rather than in PerformSave because the workspace writes sub-cell sessions with a bare
        // LayoutPersistence.SaveToFile — this method is the one call every save path shares.
        SaveWireDesignIfDirty();
        MarkWiresSavedIfWritten();
        RefreshDirty();
    }

    /// <summary>
    /// Absolute on-disk path of the .clay file, or null for a not-yet-saved (scratch) document.
    /// Mirrors <c>SymbolEditorViewModel.CurrentSymbolPath</c> — the document reflects this.
    /// </summary>
    [ObservableProperty] private string? _currentLayoutPath;

    [ObservableProperty] private LayoutUnit _displayUnit;
    [ObservableProperty] private long _snapDbu;

    /// <summary>brief-L5-followups-2.md §6 (R-L5g-15): view toggle for the PCell pin overlay —
    /// default ON. Session-local UI preference, not model state: never persisted in <c>.clay</c>,
    /// never on any undo stack (the same "view-preference edit, not a geometry mutation" rule
    /// <see cref="DisplayUnit"/>/<see cref="SnapDbu"/> already follow), never touches <see cref="IsDirty"/>.</summary>
    [ObservableProperty] private bool _showPCellPins = true;

    /// <summary>brief-L6-L7-em-ui.md R-em-15: view toggle for the EM mesh overlay — same
    /// session-local, never-persisted, never-undoable contract as <see cref="ShowPCellPins"/>, and
    /// the same "the toggle default lives at the VM layer, not in LayoutRenderOptions" rule. Default
    /// ON so pressing Mesh shows the mesh without a second gesture; the overlay still draws nothing
    /// until <see cref="EmMeshReport"/> is non-null.</summary>
    [ObservableProperty] private bool _showEmMesh = true;

    /// <summary>The mesh to draw, pushed here by the <c>.cem</c> editor that produced it. R-em-17:
    /// this is CLEARED when the layout is edited — the overlay survives an edit by being
    /// invalidated, never by going stale.</summary>
    [ObservableProperty] private Engine.Mom.EmMeshReport? _emMeshReport;

    /// <summary>brief-L8b D5: view toggle for the PLAN-VIEW surface-mesh overlay. Same contract as
    /// <see cref="ShowEmMesh"/> in every respect. The two are independent and both may be on — which
    /// overlay a document actually shows follows from which mesh was computed, not from a mode, so
    /// there is no third "which kernel am I looking at" toggle to keep in step.</summary>
    [ObservableProperty] private bool _showPlanarMesh = true;

    /// <summary>The surface mesh to draw, pushed here by the <c>.cem</c> editor that produced it.
    /// R-em-17 applies MORE strongly here than to the cross-section inset: a plan-view mesh drawn
    /// over EDITED artwork is worse than no mesh, because it looks like it still matches.</summary>
    [ObservableProperty] private Engine.Mom.PlanarMeshReport? _planarMeshReport;

    /// <summary>L8e/D5 — the per-cell current-density map to shade the surface mesh with, pushed
    /// here by the <c>.cem</c> editor whose run produced it. Null takes the plain cell-boundary
    /// path, which is exactly what L8b's own provision was shaped for. R-em-17 applies and matters
    /// MORE than for the mesh itself: a current map over edited artwork looks like it still
    /// matches.</summary>
    [ObservableProperty] private Engine.Mom.PlanarCurrentDensityMap? _planarCurrentDensity;

    /// <summary>§10.6's "show the de-embedding reference plane in the layout". <b>A drawing job over
    /// a location the ENGINE reports</b> (<c>PlanarPortResolution.ReferencePlaneM</c>) — L8d's D2
    /// fixes the calibration's cut one cell in from the drawn metal end, so there is nothing here to compute. A plane the
    /// user moved is <see cref="ShiftedPlanes"/>.</summary>
    [ObservableProperty] private IReadOnlyList<Engine.Mom.PlanarPortResolution> _planarReferencePlanes = [];

    /// <summary>brief-em-port-plane-shift — where the open <c>.cem</c>'s moved reference planes cross their lines. Pushed, as the
    /// planes above are, and cleared by an edit.</summary>
    [ObservableProperty] private IReadOnlyList<Engine.Mom.PlanarShiftedPlane> _shiftedPlanes = [];

    /// <summary>brief-lcp-4 R-lcp4-1 — the component ports the most recently active <c>.cem</c> on this layout built, drawn
    /// with the ports. The layout holds no opinion about them: they are pushed (<see cref="ShowComponentPortMarks"/>), cleared
    /// by an edit (R-lcp4-4, R-em-17) and by closing that <c>.cem</c>, never hit-tested, never written.</summary>
    [ObservableProperty] private IReadOnlyList<LayoutComponentPortMark> _componentPortMarks = [];

    /// <summary>The <c>.cem</c> whose marks are shown (its file name, for the hover), or null when none are.</summary>
    public string? ComponentPortMarksSetup { get; private set; }

    /// <summary>brief-icp-7 R-icp7-3 — the cell instances that <c>.cem</c> cuts out: hatched where they leave the problem, each pin's
    /// verdict at its face. Pushed with the component ports, cleared with them.</summary>
    [ObservableProperty] private IReadOnlyList<LayoutCutMark> _componentCutMarks = [];

    /// <summary>brief-icp-7 R-icp7-6 — the geometry that <c>.cem</c>'s run hands its extractor, pushed when
    /// <see cref="ShowSolverGeometry"/> asked for it; null when none is.</summary>
    [ObservableProperty] private IReadOnlyList<LayoutShape>? _solverGeometry;

    /// <summary>brief-icp-7 R-icp7-6 — draw <see cref="SolverGeometry"/> over the layout dimmed. A session-only view preference, as
    /// the mesh toggles are; the workspace asks the <c>.cem</c> speaking for this layout to build it.</summary>
    [ObservableProperty] private bool _showSolverGeometry;

    /// <summary>Set by the workspace: tells the <c>.cem</c> speaking for this layout whether the solver's geometry is wanted.</summary>
    public Action<bool>? SolverGeometryRequested { get; set; }

    partial void OnShowSolverGeometryChanged(bool value) => SolverGeometryRequested?.Invoke(value);

    /// <summary>
    /// brief-lcp-4 — shows <paramref name="marks"/>, built from a copy of this layout taken at <paramref name="atEditCount"/>
    /// (<see cref="LayoutView.EditCount"/>). Refused, returning false, when the layout has been edited since: the marks would
    /// be about artwork that has moved, and the edit already cleared the last ones. Empty clears, whatever edit it was made at:
    /// clearing is never about artwork, and a setup that stops building ports has no layout copy to state an edit count from.
    /// </summary>
    public bool ShowComponentPortMarks(string? setup, IReadOnlyList<LayoutComponentPortMark> marks, long atEditCount,
                                       IReadOnlyList<LayoutCutMark>? cuts = null, IReadOnlyList<LayoutShape>? solverGeometry = null)
    {
        cuts ??= [];
        // brief-icp-7 — a stale build is discarded whole: its cuts and its geometry describe the artwork before the edit too.
        if ((marks.Count > 0 || cuts.Count > 0 || solverGeometry is not null) && atEditCount != Model.EditCount) return false;
        ComponentPortMarksSetup = marks.Count == 0 && cuts.Count == 0 ? null : setup;
        ComponentPortMarks = marks;
        ComponentCutMarks = cuts;
        SolverGeometry = solverGeometry;
        return true;
    }

    /// <summary>brief-icp-7 R-icp7-3 — the top-level placement of the cut instance whose mark is under the press, or null: its
    /// outline, or one of its pins' glyphs.</summary>
    private int? CutInstanceAt(long x, long y, long tolDbu)
    {
        if (ComponentCutMarks.Count == 0) return null;
        long tol = Math.Max(tolDbu, 0);
        foreach (var m in ComponentCutMarks)
        {
            var bb = m.Region;
            bool onPin = m.Pins.Any(p => Math.Abs(p.X - x) <= tol && Math.Abs(p.Y - y) <= tol);
            if (!onPin && (bb == Bbox.Empty || x < bb.MinX - tol || x > bb.MaxX + tol || y < bb.MinY - tol || y > bb.MaxY + tol)) continue;
            for (int i = 0; i < Model.Instances.Count; i++)
                if (string.Equals(LayoutDesignFlatten.PathOf(Model.Instances[i], i), m.TopSegment, StringComparison.OrdinalIgnoreCase))
                    return i;
        }
        return null;
    }

    /// <summary>brief-lcp-4 R-lcp4-3 — the placed part whose component port's mark is under the press, or null.</summary>
    private int? ComponentPartAt(long x, long y, long tolDbu)
    {
        if (CutInstanceAt(x, y, tolDbu) is int cut) return cut;
        if (ComponentPortMarks.Count == 0 || !PortsVisible) return null;
        long tol = Math.Max(tolDbu, 0);
        foreach (var m in ComponentPortMarks)
        {
            var bb = m.Region;
            if (x < bb.MinX - tol || x > bb.MaxX + tol || y < bb.MinY - tol || y > bb.MaxY + tol) continue;
            for (int i = 0; i < Model.Instances.Count; i++)
                if (string.Equals(Model.Instances[i].DisplayRefDes, m.Refdes, StringComparison.OrdinalIgnoreCase)
                    || m.Cut && string.Equals(LayoutDesignFlatten.PathOf(Model.Instances[i], i), m.Refdes.Split('/')[0], StringComparison.OrdinalIgnoreCase))
                    return i;
        }
        return null;
    }

    /// <summary>The hover line for the component port under (<paramref name="wx"/>, <paramref name="wy"/>), or null.</summary>
    internal string? ComponentPortTipAt(double wx, double wy, long tolDbu)
    {
        long x = (long)Math.Round(wx), y = (long)Math.Round(wy), tol = Math.Max(tolDbu, 0);
        // brief-icp-7 R-icp7-3 — a cut pin's glyph says its verdict (a pin left out, why); its outline says the instance's.
        if (PortsVisible)
            foreach (var m in ComponentCutMarks)
                foreach (var p in m.Pins)
                    if (Math.Abs(p.X - x) <= tol && Math.Abs(p.Y - y) <= tol && p.Kind != LayoutCutPinKind.Routed)
                        return p.Tip;
        if (ComponentPortMarks.Count == 0 || !PortsVisible) return CutTipAt(x, y, tol);
        foreach (var m in ComponentPortMarks)
        {
            var bb = m.Region;
            if (x >= bb.MinX - tol && x <= bb.MaxX + tol && y >= bb.MinY - tol && y <= bb.MaxY + tol)
                return m.HoverText(ComponentPortMarksSetup);
        }
        return CutTipAt(x, y, tol);
    }

    private string? CutTipAt(long x, long y, long tol)
    {
        foreach (var m in ComponentCutMarks)
            if (m.Region is var bb && bb != Bbox.Empty && x >= bb.MinX - tol && x <= bb.MaxX + tol && y >= bb.MinY - tol && y <= bb.MaxY + tol)
                return m.Tip;
        return null;
    }

    // ── Technology (L0c) ───────────────────────────────────────────────────────

    /// <summary>The resolved technology, or null when unresolved (missing/corrupt/no default) —
    /// the layout still opens and edits either way (§2.4 "never block on it").</summary>
    [ObservableProperty] private Technology? _technology;

    /// <summary>Absolute path of the .ctech <see cref="Technology"/> was resolved from, or null.
    /// Lets the workspace know which open documents to refresh when that file changes.</summary>
    internal string? ResolvedTechPath { get; private set; }

    public string TechNameText => Technology?.Name ?? "No technology";

    public string LayerCountText => Technology is null ? "fallback colors" : $"{Technology.Layers.Count} layers";

    /// <summary>
    /// Metadata-bar readout: just the technology's own name, e.g. "PCB 2-Layer RO4350B (20mil, 1oz)".
    ///
    /// <para><b>The layer COUNT was deliberately removed</b> (owner, 2026-07-30). It read
    /// "PCB 2-Layer … · 8 layers", which is self-contradictory to anyone in the industry: "2-layer"
    /// is the board's physical METAL count (top and bottom copper), while 8 is the number of drawing
    /// layers in the .ctech — a different thing wearing the same word. The count is not load-bearing
    /// information at a glance, and Edit shows it precisely. <see cref="LayerCountText"/> is kept for
    /// any caller that genuinely wants the count.</para>
    ///
    /// <para>The no-technology case still says what it falls back to, because THAT is worth knowing:
    /// geometry is drawn with generated placeholder colours, not the process's own.</para>
    /// </summary>
    public string TechSummaryText =>
        Technology is null ? $"{TechNameText} · {LayerCountText}" : TechNameText;

    partial void OnTechnologyChanged(Technology? value)
    {
        _conductorCache.Clear();
        RefreshBonds();
        OnPropertyChanged(nameof(HasBottomSurface));
        OnPropertyChanged(nameof(TechNameText));
        OnPropertyChanged(nameof(LayerCountText));
        OnPropertyChanged(nameof(TechSummaryText));
        OnPropertyChanged(nameof(ViaToolAvailability));
        OnPropertyChanged(nameof(ViaToolTipText));
        RebuildAvailableLayers();
        RebuildLayerRows();
        RebuildSnapLadderOptions();
    }

    /// <summary>Applies a resolution from <see cref="TechnologyResolver"/> — called by the workspace
    /// after New Layout, after opening a .clay, and whenever the live-refresh seam fires. SnapDbu is
    /// the document's own state once open and is never touched. DisplayUnit follows one change only:
    /// the SAME technology's unit edited while this layout is still on its old one (designer round 29 —
    /// the ruler stayed in mil after the technology was switched to mm). A unit the user chose here
    /// differs from the old one and is kept; a different technology (a retarget) has its own opt-in.</summary>
    internal void ApplyTechResolution(TechResolution resolution)
    {
        var before = Technology;
        bool sameFile = before is not null && resolution.Tech is not null && ResolvedTechPath is not null
                        && string.Equals(ResolvedTechPath, resolution.ResolvedPath, StringComparison.OrdinalIgnoreCase);
        ResolvedTechPath = resolution.ResolvedPath;
        Technology        = resolution.Tech;
        if (sameFile && before!.DefaultDisplayUnit != resolution.Tech!.DefaultDisplayUnit
            && DisplayUnit == before.DefaultDisplayUnit && !DisplayUnitIsViewLocal)
            DisplayUnit = resolution.Tech.DefaultDisplayUnit;

        // R-lbl-1 (docs/sonnet-briefs/brief-layout-label-fix-and-text-flatten.md): seed the label-
        // height default from the technology exactly once — the first time a technology resolves for
        // this document (this method always runs synchronously right after construction at every
        // `new LayoutEditorViewModel(...)` call site, so "once" here is equivalent to "at construction,
        // like DisplayUnit/SnapDbu"). A LATER technology change (retarget, live .ctech edit) must NOT
        // re-seed — that would silently discard whatever the user has since typed into the Label
        // toolbar field, the same reason DisplayUnit/SnapDbu are never touched here at all.
        if (!_labelHeightSeededFromTech)
        {
            _labelHeightSeededFromTech = true;
            if (resolution.Tech is { DefaultLabelHeightDbu: > 0 } tech)
            {
                _labelHeightDbu = tech.DefaultLabelHeightDbu;
                LabelHeightText = LayoutUnits.Format(_labelHeightDbu, DisplayUnit, Model.DbuPerMicron);
            }
        }

        PrewarmPlacedCellSnapIndices();
    }

    /// <summary>
    /// Builds the snap feature index for every DISTINCT cell this layout places, off the UI thread,
    /// so the FIRST pointer move over the document does not pay for it.
    ///
    /// <para>The index is otherwise built lazily, inside the snap query, on whichever pointer move
    /// happens to arrive first — and for a generated cell carrying a six-figure via field that is a
    /// visible hitch (~35 ms per distinct cell, measured; more before the build was rewritten to
    /// count-then-fill). It is a per-cell cost paid once, so the only thing wrong with it is WHEN it
    /// lands: on an input event, where it reads as the editor sticking.</para>
    ///
    /// <para>Hung off tech resolution rather than the constructor because the index bakes in the
    /// cell's PINS, which <c>CellPins.Resolve</c> reads through the technology — warming it before
    /// the technology is known would cache an index built against a different one. Every
    /// <c>new LayoutEditorViewModel(...)</c> call site applies a resolution immediately afterwards,
    /// so this still runs at open.</para>
    ///
    /// <para><b>Placed cells only, never <see cref="Model"/> itself.</b> A resolved sub-cell's
    /// <see cref="LayoutView"/> is loaded from disk and not edited through this editor, so reading it
    /// from another thread is safe. The top-level document is the one the user is actively editing:
    /// its index is invalidated on every change (see the <c>Model.Changed</c> subscription), and a
    /// background build racing an edit could publish a snapshot taken BEFORE the edit but stored
    /// AFTER the invalidation — a silently stale snap index, which is a correctness bug traded for a
    /// hitch that only a six-figure FLAT layout would ever notice.</para>
    ///
    /// <para>Fire-and-forget, and failure is genuinely nothing: every path here is one the snap query
    /// itself would take moments later, so anything that goes wrong is simply re-encountered — and
    /// re-reported — there, on the thread that can act on it.</para>
    /// </summary>
    /// <summary>The in-flight prewarm, exposed so a test can await it rather than poll for it — a
    /// deadline is the one thing a test of a background task must not have.</summary>
    internal System.Threading.Tasks.Task? SnapPrewarm { get; private set; }

    private void PrewarmPlacedCellSnapIndices()
    {
        if (Model.Instances.Count == 0) return;

        string baseDir = InstanceBaseDir;
        if (baseDir.Length == 0) return;

        var tech = Technology;
        // Snapshotted here, on the UI thread: the list itself is the editor's own and must not be
        // enumerated from the task.
        var cellRefs = new List<string>();
        foreach (var inst in Model.Instances)
            if (!string.IsNullOrEmpty(inst.CellRef)) cellRefs.Add(inst.CellRef);
        if (cellRefs.Count == 0) return;

        SnapPrewarm = System.Threading.Tasks.Task.Run(() =>
        {
            try { WarmCells(cellRefs, baseDir, tech, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0); }
            catch { /* see the doc comment: the snap query re-walks all of this itself */ }
        });
    }

    /// <summary>Resolves each reference and warms its index, then descends — DISTINCT cells only
    /// (a design placing one generated capacitor two dozen times has one index to build, not two
    /// dozen), depth-capped by the same <see cref="CellHierarchy.MaxDepth"/> every other walk uses.</summary>
    private static void WarmCells(IReadOnlyList<string> cellRefs, string baseDir, Technology? tech,
                                  HashSet<string> seen, int depth)
    {
        if (depth >= CellHierarchy.MaxDepth) return;

        foreach (var cellRef in cellRefs)
        {
            var res = CellLayoutResolver.Resolve(cellRef, baseDir);
            if (res.State != CellLayoutState.Resolved || res.View is null || res.ResolvedCellDir is null) continue;
            if (!seen.Add(res.ResolvedCellDir)) continue;

            LayoutSnapFeatureIndex.Get(res.View, tech);

            var nested = new List<string>();
            foreach (var inst in res.View.Instances)
                if (!string.IsNullOrEmpty(inst.CellRef)) nested.Add(inst.CellRef);
            if (nested.Count > 0)
                WarmCells(nested, CellHierarchy.LayoutBaseDirOf(res.ResolvedCellDir), tech, seen, depth + 1);
        }
    }

    // ── Metadata bar (read-only, derived) ─────────────────────────────────────

    /// <summary>Database resolution, e.g. "1 DBU = 1 nm". NOT shown in the metadata bar any more
    /// (owner, 2026-07-30) — it is fixed per document and set at creation, so it earned no permanent
    /// pixels. Kept for any surface that genuinely needs to state the resolution.</summary>
    public string ResolutionText => $"1 DBU = {LayoutUnits.Format(1, LayoutUnit.Nm, Model.DbuPerMicron)} nm";

    public string SnapText => $"{LayoutUnits.Format(SnapDbu, DisplayUnit, Model.DbuPerMicron)} {UnitSuffix(DisplayUnit)}";

    public string ShapeCountText => Model.Shapes.Count.ToString();

    public string InstanceCountText => Model.Instances.Count.ToString();

    /// <summary>Bbox of all shapes, unioned, formatted in the current display unit. "—" when empty.</summary>
    public string ExtentText
    {
        get
        {
            var bb = Bbox.Empty;
            foreach (var shape in Model.Shapes)
                bb = bb.Union(LayoutGeometry.BboxOf(shape));
            if (bb.IsEmpty) return "—";

            var w = LayoutUnits.Format(bb.MaxX - bb.MinX, DisplayUnit, Model.DbuPerMicron);
            var h = LayoutUnits.Format(bb.MaxY - bb.MinY, DisplayUnit, Model.DbuPerMicron);
            return $"{w} × {h} {UnitSuffix(DisplayUnit)}";
        }
    }

    /// <summary>
    /// How far the gesture in progress has gone, which the metadata bar shows IN PLACE of the extent
    /// while it lasts: a move drag's delta, a two-point draw's second corner from its first, a
    /// multi-point draw's cursor from its last placed point. Null when nothing is being dragged or
    /// drawn, so the extent comes back the moment the gesture ends or is cancelled.
    /// </summary>
    private (long Dx, long Dy)? LiveDragDelta =>
        _isDrawingTwoPoint ? (_drawP2X - _drawP1X, _drawP2Y - _drawP1Y)
        : _drawPoints.Count > 0 ? (_drawCurX - _drawPoints[^1].X, _drawCurY - _drawPoints[^1].Y)
        : MoveDragDelta;

    private (long Dx, long Dy)? _shownDragDelta;

    public bool IsDragDeltaShown => _shownDragDelta is not null;

    public string DragDxText => FormatDragDelta(_shownDragDelta?.Dx ?? 0);

    public string DragDyText => FormatDragDelta(_shownDragDelta?.Dy ?? 0);

    private string FormatDragDelta(long dbu) =>
        $"{LayoutUnits.Format(dbu, DisplayUnit, Model.DbuPerMicron)} {UnitSuffix(DisplayUnit)}";

    /// <summary>Raised from <see cref="RebuildOverlay"/>, which every drag step, commit and cancel
    /// already ends in — and only when the delta actually changed, so a still pointer costs nothing.</summary>
    private void RefreshDragDelta()
    {
        var d = LiveDragDelta;
        if (d == _shownDragDelta) return;
        bool shownChanged = d.HasValue != _shownDragDelta.HasValue;
        _shownDragDelta = d;
        if (shownChanged) OnPropertyChanged(nameof(IsDragDeltaShown));
        OnPropertyChanged(nameof(DragDxText));
        OnPropertyChanged(nameof(DragDyText));
    }

    /// <summary>ComboBox item source for the display-unit picker.</summary>
    public static IReadOnlyList<LayoutUnit> AllUnits { get; } = Enum.GetValues<LayoutUnit>();

    private static string UnitSuffix(LayoutUnit unit) => LayoutUnits.Suffix(unit);

    // ── Display unit / snap grid — document preferences, not geometry (§1.3/§1.5) ────
    // They dirty the document (persisted in .clay) but never touch an undo stack: a unit
    // change "needs no undo entry beyond a view-preference change", and a snap change never
    // touches existing geometry.

    /// <summary>
    /// True where this view model spells lengths in a unit of its OWN, which is never written to
    /// <see cref="Model"/> and never dirties it.
    /// </summary>
    /// <remarks>
    /// railRF's board panel is a second view model over the layout session's own <see cref="LayoutView"/>
    /// (R-rail19-1), and its unit is the <c>.crail</c>'s rather than the <c>.clay</c>'s (2026-09-23).
    /// Without this, setting that unit on the canvas would reach the shared model through the line
    /// below — changing the layout editor's unit beside it and dirtying a document the railRF window
    /// never edits.
    /// </remarks>
    public bool DisplayUnitIsViewLocal { get; init; }

    partial void OnDisplayUnitChanged(LayoutUnit value)
    {
        if (!DisplayUnitIsViewLocal)
        {
            Model.DisplayUnit = value;
            _prefsDirty = true;
            RefreshDirty();
        }
        OnPropertyChanged(nameof(SnapText));
        OnPropertyChanged(nameof(ExtentText));
        RefreshTypedFieldDisplays();
        RefreshSnapDistanceDisplay();
        RebuildSnapLadderOptions();
        RefreshCursorReadout();   // the X:/Y: readout is unit-formatted too — relabel it in place
    }

    partial void OnSnapDbuChanged(long value)
    {
        Model.SnapDbu = value;
        _prefsDirty = true;
        RefreshDirty();
        OnPropertyChanged(nameof(SnapText));
        RefreshSnapDistanceDisplay();
        // docs/sonnet-briefs/brief-snap-ladder-crash.md R-crash-1: deliberately NEVER
        // RebuildSnapLadderOptions() here. Selecting a ladder entry sets SnapDbu (via
        // CommitSnapLadderSelection -> CommitSnapDistanceText), which means THIS method runs from
        // inside Avalonia's own SelectionChanged notification — mutating the ObservableCollection the
        // active SelectionModel is still reading crashes with ArgumentOutOfRangeException, reliably,
        // on every single selection. "Never blank" is satisfied by RefreshSnapDistanceDisplay() alone
        // (the combobox is editable and bound via Text, which can show any value regardless of ladder
        // membership) — the ladder itself is a pure function of Technology/DisplayUnit and must stay
        // one; see SnapLadderOptions's own doc comment for the general rule this is an instance of.
    }

    // ── Construction ───────────────────────────────────────────────────────────

    public LayoutEditorViewModel(LayoutView model, string? currentLayoutPath = null, IMessageSink? messageSink = null)
    {
        Model = model;
        _messageSink = messageSink;

        // Seed backing fields directly — bypassing the property setters so construction
        // never marks the document dirty or double-writes the model it was built from.
        _displayUnit       = model.DisplayUnit;
        _snapDbu           = model.SnapDbu;
        _currentLayoutPath = currentLayoutPath;

        SaveLayoutCommand   = new AsyncRelayCommand<Window?>(SaveLayoutAsync);
        SaveLayoutAsCommand = new AsyncRelayCommand<Window?>(SaveLayoutAsAsync);

        UndoCommand = new RelayCommand(() => _undoRedo.Undo(), () => _undoRedo.CanUndo);
        RedoCommand = new RelayCommand(() => _undoRedo.Redo(), () => _undoRedo.CanRedo);
        _undoRedo.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UndoRedoStack.CanUndo)) UndoCommand.NotifyCanExecuteChanged();
            if (e.PropertyName is nameof(UndoRedoStack.CanRedo)) RedoCommand.NotifyCanExecuteChanged();
            if (e.PropertyName is nameof(UndoRedoStack.IsModified)) RefreshDirty();
        };

        SetActiveToolCommand = new RelayCommand<string>(name =>
        {
            if (name is null || !Enum.TryParse<Tool>(name, out var t)) return;

            // Select while a wire tool is armed: ActiveTool is already Select, so its change handler
            // would not run and the wire tool would stay armed.
            if (t == Tool.Select) { WireDrawArmed = false; WireRotateArmed = false; }
            ActiveTool = t;
        });

        // Bug (owner-reported, post-L5): this used to call SetSelection(shapes only), so instances —
        // including PCells — were silently excluded from Select All despite SetSelection's own doc
        // comment listing "SelectAll" as a REPLACE caller that sets the WHOLE new selection. Select
        // All must select everything: every shape (bitmaps included — BitmapShape is a LayoutShape,
        // already covered) AND every instance (ordinary AND PCell — an instance is an instance, R-L5-1's
        // whole point being that a PCell instance is not a special case anywhere else either).
        // docs/design/layout-view.md §9B: and every RULER, for exactly the reason the instance bug
        // above records — Select All must select everything the user can select, or Ctrl+A then Delete
        // silently leaves one kind behind.
        // Owner-reported bug, 2026-09-09: Select All selected geometry on layers whose technology
        // entry says Selectable == false (and on hidden ones), which no other selection gesture in
        // this editor does — a click goes through LayoutHitTest.HitStack's own Visible/Selectable
        // gate, and a marquee through ComputeMarqueeSelection's "gate 8". Select All is "select
        // everything the user CAN select", and a layer the user has switched Select off for is
        // precisely what they have said they cannot; the previous behaviour meant Ctrl+A then
        // Delete silently removed artwork on layers that were locked against selection on purpose.
        // Instances and rulers are unfiltered because neither carries a layer — an instance's
        // artwork lives on the layers of the cell it places, which is the sub-cell's business.
        SelectAllCommand = new RelayCommand(() =>
        {
            ReplaceMixedSelection(SelectableShapeIndices().Where(i => LockedSelection.Selectable || !Model.Shapes[i].Locked),
                                  Enumerable.Range(0, Model.Instances.Count)
                                            .Where(i => (LockedSelection.Selectable || !Model.Instances[i].Locked) && ChipRowAllowsPick(Model.Instances[i])),
                                  Enumerable.Range(0, Model.Rulers.Count));
            _cycleCache.Clear();
        });
        DeselectAllCommand = new RelayCommand(() =>
        {
            SetSelection([]);
            _cycleCache.Clear();
        });

        InitBooleanCommands();   // L1e — src/Ui/Layout/LayoutEditorViewModel.Booleans.cs
        InitClipboardCommands(); // L1f — src/Ui/Layout/LayoutEditorViewModel.Clipboard.cs
        InitScaleCommands();     // L1h — src/Ui/Layout/LayoutEditorViewModel.Scale.cs

        _pathWidthText     = LayoutUnits.Format(_pathWidthDbu, DisplayUnit, Model.DbuPerMicron);
        _cornerRadiusText  = FormatCornerRadius();
        _labelHeightText   = LayoutUnits.Format(_labelHeightDbu, DisplayUnit, Model.DbuPerMicron);

        // brief-snap-combobox-and-consistency.md R-cmb-1/2: _snapDbu/_displayUnit were just seeded onto
        // their backing fields directly, above — which bypasses OnSnapDbuChanged/OnDisplayUnitChanged
        // entirely, so neither SnapDistanceText nor SnapLadderOptions would otherwise be populated
        // until something LATER changes one of those properties (typically the workspace's own
        // ApplyTechResolution call, right after construction — but a document with no technology, or
        // one opened before that call runs, would show a genuinely blank combobox in the meantime).
        // Seeding both explicitly here closes that gap regardless of when/whether a technology ever
        // resolves.
        _snapDistanceText = SnapText;
        RebuildSnapLadderOptions();

        RebuildAvailableLayers();
        RebuildLayerRows();

        // Every AddShapeCommand (and future L1c/L1d mutations) fires Model.Changed; the metadata-bar
        // readouts and the empty-layout placeholder are all computed from Model.Shapes/Instances, so
        // they need an explicit INPC nudge here — nothing else raises it for them. Without this the
        // placeholder Border (drawn on top of LayoutCanvas) never hides after the first shape is
        // drawn, even though the shape really is in the model and really is being rendered underneath.
        Model.Changed += (_, info) =>
        {
            _conductorCache.Clear();
            RefreshBonds();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(ShapeCountText));
            OnPropertyChanged(nameof(InstanceCountText));
            OnPropertyChanged(nameof(ExtentText));

            // R-em-17: the mesh overlay survives the layout being edited underneath it by being
            // INVALIDATED, not by being stale. An edited .clay clears the displayed mesh; it does
            // not keep drawing the old one, which would be a picture of a cross-section that is no
            // longer there.
            EmMeshReport     = null;
            PlanarMeshReport = null;
            PlanarCurrentDensity  = null;
            PlanarReferencePlanes = [];
            ShiftedPlanes = [];
            // brief-lcp-4 R-lcp4-4 — and the component ports: they sit on the parts, and an edit may have moved one. The .cem
            // builds them again once the edit settles; until then none is drawn over artwork it no longer describes.
            ComponentPortMarks = [];
            ComponentCutMarks = [];
            SolverGeometry = null;

            // ── THE PORT TYPES ARE NOT MESH, AND THERE IS NOTHING LEFT TO INVALIDATE ─────────
            //
            // Owner report, 2026-08-25: "after drag of the port, the port rendering glitches
            // momentarily on the mouse up." Everything above is derived from the GEOMETRY, so an
            // edit genuinely invalidates it — that is R-em-17. A port's TYPE never was: it used to
            // live in the .cem and be pushed here as an anchor-keyed mark list, so clearing it on an
            // edit snapped every internal port to an edge port's bar-and-arrow until the .cem's own
            // Background-priority refresh caught up. That whole channel is gone (2026-09-14) — the
            // type is on the label (LabelShape.PortKind), so an edit carries it by construction and
            // there is no window in which the drawing is wrong.

            // Any model mutation (draw, move, delete, undo, redo — every one of them calls
            // NotifyChanged) invalidates the overlap-cycling cache (R-L1c-2). Selected indices may
            // also have shifted or been removed by the mutation, so drop any that are now stale.
            // The picked-vertex index (L1d) is unconditionally cleared too — a ReplaceShapeCommand
            // can change the shape's vertex count/order at the very index that's still selected.
            _cycleCache.Clear();
            _pickedVertexIndex = null;

            // R-dfr22-3-5: the ratsnest's pins and copper groups are re-read at the next draw, so a line
            // disappears once copper joins its pins and follows a part to where it was moved.
            _ratsnestStale = true;

            // ── AND THE SNAP-MARKER CYCLE, FOR THE SAME REASON AND ON THE SAME HOOK ──────────────
            //
            // Owner report, 2026-09-11: click a shape, press Delete, click the SAME spot to pick up
            // whatever is underneath — and a different shape entirely is selected and starts moving.
            //
            // _snapCycleCache was invalidated ONLY by the pointer moving past snap tolerance
            // (HandleSelectMove), never by a model mutation — so a gesture that keeps the mouse still
            // across an edit carried the pre-edit stack over it. Two things then go wrong at the next
            // press, both inside TryBeginSnapMarkerDrag, which runs AHEAD of the ordinary hit-test and
            // therefore decides the selection before the cycle above is ever consulted:
            //   * Matches() succeeds on the stale click point, so the press ADVANCES to entry 1 of a
            //     stack built against shapes that no longer exist, instead of re-querying;
            //   * SnapCandidate.OwnerIndex is a bare index into Model.Shapes, and deleting a shape
            //     shifts every higher index down by one — so the entry still passes its own range
            //     check and names a REAL but entirely unrelated shape. The range guards in
            //     TryBeginSnapMarkerDrag cannot catch this; an off-by-one index is in range.
            // Clearing here is the fix rather than a validity test at the grab, because the stack is
            // stale as a whole — its coordinates describe pre-edit geometry, not just its owners.
            _snapCycleCache.Clear();

            // brief-snap-distance-and-geometry-snap.md R-snp-12's second invalidation hook: the
            // ACTIVELY EDITED top-level document's own shape edits never route through
            // WorkspaceViewModel.OnCellLayoutLiveViewChanged (that seam only fires for a cell reached
            // through an instance) — this Model.Changed subscription is the seam for THIS document's
            // own intrinsic feature cache. Always invalidates (rather than checking info.Kind) since a
            // vertex/handle edit keeps the shape COUNT unchanged but moves its features.
            LayoutSnapFeatureIndex.Invalidate(Model);

            // L5b: a DRC result describes geometry that has now changed. Markers drawn over moved
            // artwork, and a violation count that no longer matches it, are both worse than showing
            // nothing — so the result is dropped rather than refreshed (R16b: checking is on demand).
            ClearDrcResultOnEdit();

            // brief-lvs-12-gui.md R-lvs12-3d: an LVS result is MARKED stale rather than dropped —
            // its correspondence is what cross-probing runs on and is the part a user still wants
            // after nudging a pad. The panel says so and refuses to probe; it does not re-run.
            MarkLvsStaleOnEdit();

            // brief-impedance-3 R-imp3-2e: and so is an Impedance Analysis result — kept, and said to
            // be stale, because the reviewer is usually mid-fix and still reading the rows.
            MarkImpedanceStaleOnEdit();

            // brief-review-6: and a Layout Review result, on the same terms.
            MarkReviewStaleOnEdit();

            bool shapesChanged = _selectedIndices.RemoveAll(i => i < 0 || i >= Model.Shapes.Count) > 0;
            bool instancesChanged = _selectedInstanceIndices.RemoveAll(i => i < 0 || i >= Model.Instances.Count) > 0;
            bool rulersChanged = PruneRulerSelection();
            if (shapesChanged || instancesChanged || rulersChanged) SelectionStatusText = ComputeSelectionStatus(); SelectionChanged?.Invoke();

            // Unconditionally, not only when the selection LIST changed. A PCell parameter committed
            // from the Properties Inspector re-points the selected instance at a different generated
            // cell (R-L5-2's copy-on-write) at the SAME index — the index list is untouched, so the
            // old guard skipped the rebuild and the grips went on being drawn for the cell the
            // instance no longer references. Every other overlay this method feeds (handles, scale
            // handles, DRC markers) is derived from the model in the same way and has the same
            // exposure; a rebuild is cheap (the grips resolve through PCellGeometryCache) and being
            // stale is not.
            RebuildOverlay();
        };
    }

    // ── Canvas viewport readouts (L1a) ─────────────────────────────────────────

    /// <summary>True when the layout has no geometry at all — the view keeps L0b's centered
    /// placeholder text in this state instead of showing an empty canvas/grid.</summary>
    public bool IsEmpty => Model.Shapes.Count == 0 && Model.Instances.Count == 0;

    [ObservableProperty] private string _cursorXText = "—";
    [ObservableProperty] private string _cursorYText = "—";

    /// <summary>The raw pointer position the view last reported, kept so the readout can be recomputed
    /// without a pointer move — after the display unit changes, and (the reason it exists) after the
    /// geometry-snap query for THIS tick has resolved.</summary>
    private double? _cursorRawWorldX;
    private double? _cursorRawWorldY;

    /// <summary>Called by the view on every pointer-move/exit over the canvas — §1 R6's "live
    /// physical readout." Null clears the readout (pointer left the canvas).</summary>
    public void SetCursorWorld(double? worldX, double? worldY)
    {
        _cursorRawWorldX = worldX;
        _cursorRawWorldY = worldY;
        RefreshCursorReadout();
    }

    /// <summary>Owner request: the X:/Y: readout traced the raw mouse position even with geometry snap
    /// on, so it disagreed with where a click would actually land. With snap on and a REAL candidate
    /// in range it now reports the snapped point instead.
    /// <para/>
    /// Gated on <c>_snapCandidateIsRealTarget</c>, not merely on a non-null candidate: during a
    /// marker-initiated drag <c>UpdateSnapMarker</c> keeps a SYNTHETIC candidate alive that just
    /// tracks the cursor, and reading that would dress the raw position up as a snapped one — the
    /// exact claim this is meant to stop making. That flag is also what the committed-position path
    /// (<c>RecomputeMoveDelta</c>) gates on, so the readout and the drag agree by construction.
    /// <para/>
    /// Grid snap (<see cref="SnapDbu"/>) is deliberately NOT folded in here. It applies to a
    /// gesture's committed point, not to hovering, and a readout that quantised on hover would report
    /// a coordinate no feature is at.</summary>
    private void RefreshCursorReadout()
    {
        if (_cursorRawWorldX is not { } rawX || _cursorRawWorldY is not { } rawY)
        {
            CursorXText = "—";
            CursorYText = "—";
            ViaNetHoverText = "";
            return;
        }

        long x = (long)Math.Round(rawX);
        long y = (long)Math.Round(rawY);
        if (GeometrySnapEnabled && _snapCandidateIsRealTarget && _currentSnapCandidate is { } snap)
        {
            x = snap.X;
            y = snap.Y;
        }

        CursorXText = LayoutUnits.Format(x, DisplayUnit, Model.DbuPerMicron) + " " + UnitSuffix(DisplayUnit);
        CursorYText = LayoutUnits.Format(y, DisplayUnit, Model.DbuPerMicron) + " " + UnitSuffix(DisplayUnit);
        RefreshViaNetHover((long)Math.Round(rawX), (long)Math.Round(rawY));
    }

    /// <summary>Test/diagnostic-only — true when the readout is currently reporting a snapped feature
    /// rather than the raw pointer position. A test asserting only on the formatted text cannot tell a
    /// snapped value from a raw one that happens to round the same way.</summary>
    internal bool CursorReadoutIsSnapped =>
        _cursorRawWorldX is not null && GeometrySnapEnabled && _snapCandidateIsRealTarget && _currentSnapCandidate is not null;

    /// <summary>Posts a Messages summary (docs/sonnet-briefs/brief-L1g-technology-retarget.md §5 —
    /// "report what happened"). Used after a technology retarget and after a cross-tech paste, both
    /// of which are bulk changes to the user's geometry that deserve a readable record once the
    /// dialog is gone. <paramref name="filePath"/> (optional) renders as a clickable "reveal in file
    /// manager" link (<see cref="MessageEntry.FilePath"/>) — e.g. the file/folder an export just wrote to.</summary>
    public void ReportMessage(string text, string? filePath = null) => _messageSink?.Success(text, filePath);

    /// <summary>
    /// Where this editor's messages go, or null when it was built without a sink (a torn-off window,
    /// a test). Exposed so <see cref="Drc.DrcRunReport"/> can post a run's verdict through the same
    /// channel <see cref="ReportMessage"/> uses rather than through a second one.
    /// </summary>
    internal Messages.IMessageSink? MessageSink => _messageSink;

    /// <summary>Posts a Messages error — used when a user-chosen <c>.ctech</c> (Change Technology's
    /// "each .ctech in tech/" or "Browse…" options) fails to load.</summary>
    public void ReportError(string text) => _messageSink?.Error(text);

    /// <summary>Posts a Messages warning — e.g. the L1j Properties Inspector's "corner radius was
    /// clamped to fit the new size" notice.</summary>
    public void ReportWarning(string text) => _messageSink?.Warning(text);

    // ── Effective (drag-override-aware) geometry — L1j, docs/sonnet-briefs/brief-L1j-properties-
    // inspector.md R-L1j-1 ──────────────────────────────────────────────────────────────────────
    // A drag (move/handle/scale) deliberately never mutates Model.Shapes — one gesture is one undo
    // entry, pushed at release; the pending geometry lives only in Overlay.DragOverrides. Any UI that
    // wants to show what the user is CURRENTLY seeing (not what is merely committed) must read
    // through these, not Model.Shapes directly — this is the single source the Properties Inspector
    // reads so it updates live during a drag without a second code path.

    /// <summary>The shape currently rendered at <paramref name="index"/> — the live drag-preview clone
    /// when one exists for this index, otherwise the committed shape. Never mutate the result when it
    /// came from a preview: it is a throwaway clone, about to be discarded or superseded next frame.</summary>
    public LayoutShape EffectiveShapeAt(int index) =>
        Overlay.DragOverrides.TryGetValue(index, out var preview) ? preview : Model.Shapes[index];

    /// <summary>Every currently selected shape's EFFECTIVE geometry, in <see cref="SelectedIndices"/>
    /// order. Out-of-range indices (a stale selection during an in-flight undo) are skipped, mirroring
    /// every other selection-reading loop in this class.</summary>
    public IReadOnlyList<LayoutShape> EffectiveSelectedShapes() =>
        SelectedIndices.Where(i => i >= 0 && i < Model.Shapes.Count).Select(EffectiveShapeAt).ToList();

    // ── Unknown-layer warning — once per layer per load (L0c's deliberately-unwired seam) ───────

    private readonly HashSet<LayerKey> _warnedUnknownLayers = [];

    /// <summary>Called by the canvas after each frame with any layer keys a resolved
    /// <see cref="Technology"/> did not define. Posts a Messages warning the first time each key is
    /// seen for this open document — never once per shape, never inside the render loop.</summary>
    public void ReportUnknownLayers(IReadOnlyList<LayerKey> keys)
    {
        NoteUndefinedLayers(keys);
        foreach (var key in keys)
        {
            if (!_warnedUnknownLayers.Add(key)) continue;
            _messageSink?.Warning($"Layer {key.Layer}/{key.Datatype} is not defined in '{TechNameText}' — using a generated fallback color.");
        }
    }

    // ── Tools (L1b) ────────────────────────────────────────────────────────────

    /// <summary><c>Select</c> is a registered tool that does nothing in L1b — hit-testing,
    /// selection, and editing are L1c. <c>Curve</c> is deliberately absent: see the promotion-rule
    /// note at the top of <c>LayoutModel.cs</c>.</summary>
    /// <summary><c>Instance</c> (L3a, docs/sonnet-briefs/brief-L3a-instances-and-arrays.md §6) places a
    /// cell reference — pick via <see cref="BeginInstancePlacement"/> (from a cell-picker dialog the
    /// view owns), then click-to-place with a live ghost, mirroring L1f's paste-placement gesture.</summary>
    /// <summary><c>Via</c> (docs/sonnet-briefs/brief-via-primitive-and-stackup.md §4.1) is the simplest
    /// tool in this list: a single click commits a <see cref="ViaShape"/> immediately at the snapped
    /// point, technology-default pad/drill, no drag and no ghost-then-click two-step — see
    /// <see cref="ViaToolAvailability"/> for why it is not always enabled.</summary>
    /// <summary><c>Ruler</c> (docs/design/layout-view.md §9B.5) places an in-design MEASUREMENT, not
    /// artwork: two clicks with a live preview of the whole ruler, readout included, and the tool stays
    /// armed afterward because measuring is something a user does several times in a row. It commits to
    /// <see cref="LayoutView.Rulers"/>, never to <c>Shapes</c> — see <see cref="RulerAnnotation"/>.</summary>
    public enum Tool { Select, Rect, RoundedRect, Circle, Polygon, Path, Label, Instance, Via, Port, Ruler }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsSelectToolLit))] private Tool _activeTool = Tool.Select;

    /// <summary>
    /// Whether the toolbar's Select button shows as the armed tool. Arming a wire tool sets
    /// <see cref="ActiveTool"/> to Select (the two tool sets must not both take clicks), so Select
    /// alone would light both buttons at once.
    /// </summary>
    public bool IsSelectToolLit => ActiveTool == Tool.Select && !WireDrawArmed && !WireRotateArmed;

    public IRelayCommand<string> SetActiveToolCommand { get; private set; } = null!;

    partial void OnActiveToolChanged(Tool value)
    {
        CancelDrawOp();
        ClearSnapReferences();   // snap tracking: a new tool starts with no references

        // One canvas, two tool sets, and the overlay gives an armed LAYOUT tool first refusal on every
        // press — so they cannot both be armed or the wire tool would look armed and never see a click.
        // The other direction is in OnWireDrawArmedChanged/OnWireRotateArmedChanged.
        if (value != Tool.Select) { WireDrawArmed = false; WireRotateArmed = false; }

        if (value == Tool.Via) MoveToTheOnlyViaLayer();
    }

    /// <summary>
    /// Arming the Via tool moves the current layer to the technology's via layer <b>when there is
    /// exactly one</b>.
    ///
    /// <para>Every other drawing tool draws on whatever layer is current, and a via ought to be no
    /// different — except that a via's drawing layer is not a cosmetic choice: it is what selects the
    /// <see cref="StackupKind.Via"/> stackup entry, and therefore the SPAN. On the ordinary
    /// two-layer board there is one via entry and no choice to make, so making the user find the drill
    /// layer in a combo before the tool will work is friction with no decision behind it. Where the
    /// stackup declares SEVERAL via entries — which is precisely the blind/buried and the MMIC
    /// backside-vs-post case — there IS a decision, one this method must not make silently, so the
    /// current layer is left alone and <see cref="ViaToolAvailability"/> refuses with a reason that
    /// names the candidates.</para>
    ///
    /// <para>Never moves off a layer that is ALREADY a via layer: a user who picked one meant it.</para>
    /// </summary>
    private void MoveToTheOnlyViaLayer()
    {
        if (Technology is not { } tech) return;
        var drill = ViaSpanResolver.DrillLayerKeys(tech);
        if (drill.Contains(CurrentLayerKey) || drill.Count != 1) return;

        var only = drill.Single();
        if (AvailableLayers.FirstOrDefault(l => l.Key.Equals(only)) is { } item) CurrentLayerItem = item;
        else CurrentLayerKey = only;
    }

    /// <summary>
    /// The pan/zoom this document was last displayed at, or null if it has never been on screen.
    ///
    /// <para>Pan/zoom is canvas-owned state (<c>LayoutCanvas.CurrentViewport</c>) and the canvas does
    /// not outlive a dock rebuild — but this view model does, so it is where the memory has to live.
    /// <c>LayoutCanvas</c> writes it on every viewport change and reads it when a view model is bound;
    /// a non-null value suppresses the fit-on-bind that would otherwise re-frame a document merely
    /// because its view was re-realised. Owner report, 2026-09-04: opening or closing the
    /// Technology &gt; Edit... pane changed the layout's zoom, because splitting the document row
    /// re-realises the layout view.</para>
    ///
    /// <para>Deliberately NOT persisted to the <c>.clay</c> and NOT an <c>[ObservableProperty]</c>:
    /// it is session-only view state, not document content, and nothing binds to it.</para>
    /// </summary>
    internal LayoutViewport? LastViewport { get; set; }

    private static bool IsTwoPointDragTool(Tool t) => t is Tool.Rect or Tool.RoundedRect or Tool.Circle;
    private static bool IsMultiPointTool(Tool t)   => t is Tool.Polygon or Tool.Path;

    // ── Via tool (docs/sonnet-briefs/brief-via-primitive-and-stackup.md §4.1) ───────────────────────

    /// <summary>
    /// R13a: "tool prominence follows the technology — needed where the stackup has a via layer with a
    /// drill function; on a technology without one it is redundant, since a via there is ordinary
    /// geometry (§1)." A via layer is any <see cref="StackupKind.Via"/> stackup entry, exactly how
    /// R-via-4 completed both starter stackups — no separate "has a drill function" flag exists or is
    /// needed, since <c>StackupKind.Via</c> IS that function.
    ///
    /// <para>Enabled when the CURRENT layer is one a via entry claims — or when the technology
    /// declares exactly ONE via layer, since arming the tool then moves to it
    /// (<see cref="MoveToTheOnlyViaLayer"/>) and there was never a choice to make.</para>
    ///
    /// <para><b>That second clause closes a deadlock</b> (owner-reported, 2026-09-09). The move used
    /// to be reachable only from <see cref="OnActiveToolChanged"/> — which cannot run, because the
    /// only thing that arms the tool is the toolbar button this property disables. On the ordinary
    /// board, whose stackup declares one drill layer, the tool the move exists to serve could never
    /// be armed at all without first finding that layer in the combo by hand.</para>
    ///
    /// <para><b>Why the extra condition.</b> <see cref="CommitViaPlacement"/> places on
    /// <see cref="CurrentLayerKey"/>, and a via on a layer no <see cref="StackupKind.Via"/> entry binds
    /// belongs to no entry — so it has no span, and it is inert in every consumer that needs one: DRC
    /// net extraction never joins across it, the planar extractor drops it, the board writer cannot
    /// state its span, and its pad has no copper layer to land on. It draws perfectly and does nothing,
    /// which is the worst of the available outcomes. Refusing with a reason that NAMES the layers that
    /// would work is the same R13a habit <see cref="ConvertToViaAvailability"/> already applies.</para>
    /// </summary>
    public LayoutCommandAvailability ViaToolAvailability
    {
        get
        {
            if (Technology is not { } tech || !tech.Stackup.Layers.Any(l => l.Kind == StackupKind.Via))
                return LayoutCommandAvailability.Disabled(
                    "Via: this technology's stackup has no via layer — draw geometry on a via/drill layer directly instead.");

            var drill = ViaSpanResolver.DrillLayerKeys(tech);
            if (drill.Contains(CurrentLayerKey) || drill.Count == 1)
                return LayoutCommandAvailability.Enabled;

            return LayoutCommandAvailability.Disabled(
                "Via: " + (ViaSpanResolver.Explain(CurrentLayerKey, tech) ?? "the current layer is not a via layer."));
        }
    }

    /// <summary>The sole via layer this technology declares, when it declares exactly one and the
    /// current layer is not already it — i.e. the layer arming the tool would move to. Null
    /// otherwise.</summary>
    private LayerKey? PendingViaLayerMove
    {
        get
        {
            if (Technology is not { } tech) return null;
            var drill = ViaSpanResolver.DrillLayerKeys(tech);
            if (drill.Count != 1) return null;
            var only = drill.Single();
            return only == CurrentLayerKey ? null : only;
        }
    }

    /// <summary>The toolbar tooltip text — the base description when enabled, the R13a reason when
    /// not (bound directly rather than left to code-behind, since a toolbar button has no natural
    /// "open a menu" moment to compute it in, unlike the context-menu items <c>LayoutCanvas</c> already
    /// surfaces <see cref="LayoutCommandAvailability.DisabledReason"/> for).
    ///
    /// <para>When arming the tool will MOVE the current layer, the tooltip says so and names the
    /// layer: the layer combo changing under the user is otherwise a silent side effect of pressing
    /// an unrelated button.</para></summary>
    public string ViaToolTipText
    {
        get
        {
            if (!ViaToolAvailability.CanExecute) return ViaToolAvailability.DisabledReason!;
            if (PendingViaLayerMove is not { } move) return "Via (place at snapped point)";

            var name = Technology?.Layers.FirstOrDefault(l => l.Key == move)?.Name
                       ?? $"({move.Layer},{move.Datatype})";
            return $"Via (place at snapped point — switches the current layer to \"{name}\")";
        }
    }

    /// <summary>§4.1: "single click places a ViaShape at the snapped point... pad and drill default
    /// from the technology." One <see cref="AddShapeCommand"/>, exactly like every other L1b drawing
    /// tool's commit (<see cref="FinishTwoPointDraw"/>/<see cref="FinishMultiPointDraw"/>) — no drag,
    /// no ghost-then-click two-step, since there is nothing to size or shape: PadSize/DrillSize are
    /// fixed technology defaults, only editable afterward via the Properties Inspector (L1j).</summary>
    private void CommitViaPlacement(double wx, double wy, KeyModifiers mods)
    {
        // The availability check alone is no longer enough to know WHERE this lands: the tool is also
        // enabled on the "one via layer, arming moves to it" clause, and the layer combo is still live
        // while the tool is armed — so a user who arms Via and then picks a copper layer would place a
        // via bound to no via entry, which is exactly the inert shape ViaToolAvailability exists to
        // refuse. Re-run the move (a no-op when it has already happened) and then check the layer
        // itself, not the button.
        if (!ViaToolAvailability.CanExecute) return;
        MoveToTheOnlyViaLayer();
        if (!ViaSpanResolver.DrillLayerKeys(Technology).Contains(CurrentLayerKey)) return;
        // R-dup-2: Alt no longer suspends snap anywhere in this editor — it arms a duplicate drag.
        var (sx, sy) = LayoutSnapping.SnapPoint(wx, wy, Model.SnapDbu, suspend: false);

        long pad   = Technology is { DefaultViaPadDbu: > 0 }   t1 ? t1.DefaultViaPadDbu   : 500_000; // 0.5 mm
        long drill = Technology is { DefaultViaDrillDbu: > 0 } t2 ? t2.DefaultViaDrillDbu : 300_000; // 0.3 mm

        var via = new ViaShape { Layer = CurrentLayerKey, X = sx, Y = sy, PadSize = pad, DrillSize = drill };
        Execute(new AddShapeCommand(Model, via));
        RebuildOverlay();
    }

    // ── Port tool (L8e D3) ──────────────────────────────────────────────────────────────────────

    /// <summary>The live Port-tool ghost: exactly what a click at the current cursor would place,
    /// or null when the cursor is off every conductor (where a click places nothing). Built by
    /// <see cref="TryBuildPortPlacement"/> — the same method the commit uses — so the ghost's
    /// snapped position, inferred direction and resolved width are the ones that will land.</summary>
    private LabelShape? _portGhost;

    /// <summary>
    /// §10.6's "click an edge, get P1", and <b>the tool sets the port flag and nothing else</b>.
    ///
    /// <para>A port is an ordinary <see cref="LabelShape"/> with <see cref="LabelShape.IsPort"/> set
    /// — the provision <c>LayoutModel.cs</c> has carried since L0a, spent here. There is no new
    /// shape type, no change to <c>.clay</c>'s schema, and a layout full of port labels round-trips
    /// exactly as it already did.</para>
    ///
    /// <para><b>The reference impedance is deliberately NOT here.</b> It lives in the <c>.cem</c>
    /// (<c>EmSetup.PortZ0s</c>, already per-port and already additive, R-cpl-6). Putting it on the
    /// shape would give one quantity two homes, and the layout is the wrong one: the same artwork can
    /// legitimately be analysed by two EM setups at two reference impedances.</para>
    ///
    /// <para><b>The DIRECTION is seeded here and is then the user's</b> (owner report, 2026-08-09).
    /// It was previously inferred at extraction time and nowhere else, so nothing on screen said
    /// which way a port faced and there was nothing to rotate. The tool now infers it once, at
    /// placement, from the artwork under the click, and stores it in
    /// <see cref="LabelShape.PortDirection"/>; Rotate advances it from there. A port placed on bare
    /// dielectric gets no direction at all rather than a guessed one — null still means "infer it",
    /// which is exactly what every pre-existing <c>.clay</c> carries.</para>
    /// </summary>
    private void CommitPortPlacement(double wx, double wy, KeyModifiers mods, double zoomPxPerDbu, long snapTolDbu)
    {
        if (TryBuildPortPlacement(wx, wy, mods, snapTolDbu, zoomPxPerDbu) is not { } label)
        {
            // Owner report, 2026-08-09: "in place-port mode, when I clicked away from the metal, a
            // port was created." A port names an END OF A CONDUCTOR — off the metal there is no end
            // to name, no direction to face and no width to be. Refused with a reason rather than
            // placed as a label that looks like a port and is refused much later, at Simulate.
            ReportWarning("Port: click on a conductor — a port names the end of a piece of metal, " +
                          "so there is nothing to place one on here.");
            return;
        }

        _portGhost = null;
        Execute(new AddShapeCommand(Model, label));
        // Designer feedback round 34 — a port placed while the Ports row is hidden vanished on the click that
        // made it; placing one is asking to see it.
        if (!PortsVisible) PortsVisible = true;
        RebuildOverlay();
    }

    /// <summary>
    /// The ONE place a Port-tool placement is decided — snap point, conductor, direction, name — used
    /// by BOTH the hover ghost and the click that commits, so <b>what the ghost shows is what lands</b>
    /// rather than two independently-computed answers that can disagree (owner request, 2026-08-09:
    /// "the port needs a ghost rendering… the ghost's snapping and sizes also need to render live").
    /// Returns null exactly when the point is off every conductor — which is what makes the ghost
    /// VANISH there, saying "clicking here creates nothing" before the click rather than after it.
    ///
    /// <para>R-snpf-4's own rule, applied to the Port tool: geometry snap overrides grid snap only
    /// when it genuinely has a REAL feature to offer. A port wants to land exactly on a conductor's
    /// corner or edge midpoint far more often than on the grid, and the alternative — zoom in and
    /// eyeball it — is what the marker is for.</para>
    /// </summary>
    private LabelShape? TryBuildPortPlacement(double wx, double wy, KeyModifiers mods, long snapTolDbu, double zoomPxPerDbu)
    {
        const bool suspend = false;   // R-dup-2: Alt arms a duplicate drag; it no longer suspends snap.

        UpdateSnapMarker((long)Math.Round(wx), (long)Math.Round(wy), mods, Math.Max(snapTolDbu, 0), 1);
        var (sx, sy) = _snapCandidateIsRealTarget && _currentSnapCandidate is { } target
            ? (target.X, target.Y)
            : LayoutSnapping.SnapPoint(wx, wy, Model.SnapDbu, suspend);

        // onLayer: null — a PLACEMENT is a gesture, so it asks what VISIBLE metal is here. That is
        // what keeps a port from landing on a layer the user has switched off, and it is the moment
        // the port's own PortLayer commitment is made (LayoutPortDirection.LookupFor states the rule).
        var conductorAt = LayoutConductorLookup.LookupFor(Model, DrawTechnology, InstanceBaseDir);

        // ── THE TOGGLE DECIDES, AND IT DECIDES BY MOVING THE LABEL — NOT BY REMEMBERING A MODE ────
        //
        // Owner, 2026-09-09: "when geometry snap is on, the port should be snapping to the edge for
        // placement and for drags. when snap is off, then port can be placed anywhere and renders as
        // internal port does."
        //
        // There is nothing to add here for either half, and that is the point. Snap ON is the query
        // above: the conductor's own edge features — an end face, a corner, an edge midpoint — win
        // and the label LANDS on the metal's boundary. Snap OFF leaves the grid-snapped click
        // untouched, so the label stays in the middle of the metal where the user put it.
        //
        // The drawing then follows from WHERE THE LABEL IS, with no memory of which toggle was up at
        // the time (LayoutPortDirection.PortHint.Interior): on the boundary it is an edge port and
        // draws its bar there, in the middle it is drawn as an internal port does. So a .clay still
        // carries no port type, a file re-opened months later draws the same way, and a port DRAGGED
        // across the same toggle changes with it — which is the half a stored mode could never do.
        //
        // An intermediate attempt centred the label on the conductor's centre line when snap was ON.
        // That is the opposite of what the toggle says on the toolbar, and it is gone.
        //
        // ── AND SNAP ON FINISHES THE JOB: THE PORT REACHES THE METAL'S BOUNDARY ─────────────────
        //
        // Unconditional, not a fallback for "the query found nothing", and both halves of that matter.
        // In the middle of a wide conductor there IS no feature within tolerance, so a query-only rule
        // would leave the toggle doing nothing precisely where the two answers differ most. And where
        // the query DOES answer, its answer is not always on the boundary — the rect's own centre is a
        // snap feature, and a port snapped to it is a port geometry snap has parked in the middle of
        // the metal, which is the one thing this toggle now promises it will not do.
        //
        // A no-op when the point is already on the outline, which is every corner, edge midpoint and
        // end face the query returns — so ordinary feature snapping is untouched.
        if (GeometrySnapEnabled
            && conductorAt(sx, sy, null) is { } onMetal
            && LayoutPortDirection.NearestBoundaryPoint(onMetal, sx, sy) is { } edge)
            (sx, sy) = (edge.X, edge.Y);

        if (conductorAt(sx, sy, null) is not { } conductor) return null;

        // The same visibility floor an ordinary committed label gets — a port marker that renders
        // sub-pixel is a port the user cannot see they placed (the L1-fix default-zoom lesson).
        long height = zoomPxPerDbu > 0
            ? LayoutRenderer.EffectiveVisibleLabelHeightDbu(_labelHeightDbu, zoomPxPerDbu)
            : _labelHeightDbu;

        var placed = new LabelShape
        {
            // The METAL's layer, not the current one (field report, 2026-09-29): straight after
            // placing a via the current layer is the drill layer, so every port then placed read
            // "Drill" in the inspector and looked to have moved there. A port is a statement about the
            // conductor under it; the current layer is only the fallback where that is unknown.
            Layer         = conductor.Layer ?? CurrentLayerKey,
            X             = sx,
            Y             = sy,
            Text          = NextPortName(),
            Height        = height,
            Rotation      = LayoutRotation.R0,
            IsPort        = true,
            // The SAME answer Resolve would infer — a pin's own inward direction when the point
            // names one, the box's nearest-side inference otherwise. Re-deriving it here from the
            // box alone (as this did) is what let a port on a tapered PCell be stamped with a
            // direction its own marker then disagreed with.
            // A port INSIDE the metal carries the direction the metal runs in. DirectionAt infers
            // from the NEAREST SIDE, which mid-conductor is a long one — so an interior port was
            // stamped facing ACROSS its own trace, which is meaningless for a to-ground port and
            // visibly wrong for a delta gap (its brackets are drawn perpendicular to this).
            //
            // NOT gated on geometry snap: this is a question about the point, not about how the
            // point was arrived at, and a port placed with snapping off is inside the same metal.
            PortDirection = InteriorDirectionAt(conductorAt, sx, sy)
                            ?? LayoutPortDirection.DirectionAt(conductor, sx, sy),
            // The conductor the user could SEE when they placed it — the instance copper's own layer
            // when the metal is inside a placed instance (a generated line), which used to commit to
            // nothing and leave the EM run reading the label's layer instead.
            PortLayer     = conductor.Layer,
            // RP-2b: PortReference and PortReturn are deliberately NOT seeded. A port placed on
            // ordinary metal returns through the stackup's ground plane, which is what null means and
            // what every port has always done — naming a drawn conductor instead is a deliberate act,
            // made in the Properties inspector by picking the metal. Seeding a nearest-conductor guess
            // here would silently reference the answer to whichever loop happened to be closest.
        };

        // ── AND THE TYPE THE GHOST IS ABOUT TO DRAW IS THE TYPE THAT LANDS ──────────────────────
        //
        // Owner report, 2026-09-14: placing a port mid-trace drew an internal port under the cursor,
        // and the click produced something that looked like an edge port somewhere else. A click has
        // to land what the ghost showed.
        //
        // Nothing was snapping — the label landed exactly where the ghost drew it, to the DBU. What
        // moved was the PICTURE, one frame later: the port's type lived in the .cem, whose port-kind
        // list answered "edge port" for every slot it had never been told about, so the open setup
        // republished the brand-new port as an edge port and the marker jumped to the far end of the
        // conductor. The type is on the label now, and this is where it is decided — ONCE, by the
        // same call the ghost draws through, so the two cannot disagree.
        //
        // Stamped rather than left null, on exactly PortDirection's terms: the value is then the
        // user's, visible in the Properties Inspector and changeable from the port's own context
        // menu, instead of an inference that could quietly change under them later. A DRAG still
        // re-stamps it where the artwork's own answer has changed (LayoutPortDirection.Reseat), which
        // is what keeps "drag a port onto the end of the metal and it becomes an edge port" true.
        placed.PortKind = LayoutPortDirection.KindOf(conductorAt, placed);

        // A port label marks a point on a line, so a NEW one is no taller than twice the line it lands
        // on (R-dfr31-5-2): at the technology's font height a 10-layer board's 1 mm labels covered a
        // third of a 6 × 5 mm crop and hid the 0.3 mm lines under them. The line's width is the
        // narrower of the port marker's own width and the metal's box — a port on a line's long side
        // has the run's length for its marker width. A stored Height is never rewritten.
        long line = Math.Min(conductor.Box.MaxX - conductor.Box.MinX, conductor.Box.MaxY - conductor.Box.MinY);
        if (LayoutPortDirection.Resolve(conductorAt, placed) is { WidthDbu: > 0 } hint) line = Math.Min(line, hint.WidthDbu);
        if (line > 0) placed.Height = Math.Max(1, Math.Min(placed.Height, 2 * line));
        return placed;
    }

    // ── RP-2b — picking a port's RETURN conductor ───────────────────────────────────────────────

    /// <summary>The port whose return terminal the next click places, or null. Armed from the
    /// Properties inspector (<c>LayoutShapePropertiesViewModel.PickPortReturn</c>); it owns the next
    /// click whatever tool is active, exactly as a paste placement and an F5 ruler-label move do, and
    /// Escape puts it back.</summary>
    private LabelShape? _portReturnPickFor;

    /// <summary>True while a return-conductor pick is armed — for the view's own cursor/status.</summary>
    public bool IsPickingPortReturn => _portReturnPickFor is not null;

    /// <summary>
    /// True while a one-shot gesture owns the next press on the canvas whatever tool is active — a Crop drag, an
    /// EM solve-region drag, a return-conductor or artwork point pick, an Impedance scope tool. The canvas shows
    /// the crosshair for all of them: armed from a menu or a panel, with the Select tool still active, the arrow
    /// gave no sign that the next drag would be taken.
    /// </summary>
    public bool IsCanvasPickArmed =>
        _cropArmed || _emRegionPick is not null || _portReturnPickFor is not null
        || _artworkPointPick is not null || ImpedanceScopeArmed;

    /// <summary>The notifications <see cref="IsCanvasPickArmed"/> can change on.</summary>
    public static bool IsCanvasPickProperty(string? name) =>
        name is nameof(IsPickingCropRectangle) or nameof(IsPickingEmRegion) or nameof(IsPickingPortReturn)
             or nameof(IsPickingArtworkPoint) or nameof(ImpedanceScopeTool);

    /// <summary>
    /// <b>Arms the pick: the next click on metal becomes this port's negative terminal.</b>
    ///
    /// <para>A gesture rather than a pair of coordinate fields, because what is being named is a
    /// CONDUCTOR and the honest way to name one is to point at it. It is also why a click on bare
    /// dielectric is refused with a reason instead of taking the nearest metal: the nearest other
    /// conductor is not the same question as the return path, and answering the wrong one produces a
    /// complete, plausible s-matrix for a loop the user did not mean (R-rp2b-10).</para>
    /// </summary>
    public void ArmPortReturnPick(LabelShape port)
    {
        ArgumentNullException.ThrowIfNull(port);
        if (!port.IsPort) return;

        _portReturnPickFor = port;
        OnPropertyChanged(nameof(IsPickingPortReturn));
        ReportMessage(
            $"Click the conductor '{(port.Text is { Length: > 0 } t ? t : "this port")}' returns " +
            "through — its negative terminal is a second cut in that metal, at the same station. " +
            "Escape cancels.");
    }

    /// <summary>Escape, a selection change, or a completed pick. Leaves the model untouched.</summary>
    public void CancelPortReturnPick()
    {
        if (_portReturnPickFor is null) return;
        _portReturnPickFor = null;
        OnPropertyChanged(nameof(IsPickingPortReturn));
    }

    /// <summary>
    /// <b>The click that names the return conductor — resolved and REPORTED, never guessed.</b>
    ///
    /// <para>It goes through the same conductor lookup the Port tool's own placement does
    /// (<c>LayoutPortDirection.LookupFor</c>, asking about VISIBLE metal, which is what the user is
    /// pointing at), so a return point lands on the artwork the user can see and nothing else. Off
    /// the metal it stays armed and says why: the alternative is a port silently referenced to
    /// whatever happened to be nearest.</para>
    ///
    /// <para>Committed as one ordinary undo entry, carrying <see cref="LayoutChangeInfo.Updated"/>
    /// because it renumbers nothing — the shape list's content and order are untouched, and a
    /// <c>Full</c> here would wipe the <c>.cem</c>'s published internal-port marks and flash every
    /// internal port back to an edge port's bar-and-arrow (<c>SetShapeFieldCommand</c>'s own note).</para>
    /// </summary>
    private void CommitPortReturnPick(double wx, double wy)
    {
        if (_portReturnPickFor is not { } port) return;

        // GRID snap only, deliberately — unlike the Port tool, which snaps to conductor FEATURES.
        // What this click names is a conductor and a station, not a corner or an edge midpoint, and
        // geometry snap would happily pull the point to the return strip's own END, which is a
        // different station from the signal cut's and is then refused as a skewed pair. The point
        // only has to be on the metal; the mesher decides which gridline it lands on.
        var (sx, sy) = LayoutSnapping.SnapPoint(wx, wy, Model.SnapDbu, suspend: false);

        var conductorAt = LayoutConductorLookup.LookupFor(Model, DrawTechnology, InstanceBaseDir);
        var picked = conductorAt(sx, sy, null);
        if (picked is null)
        {
            ReportWarning(
                "Port return: click on a conductor — a port's return terminal is a cut in DRAWN " +
                "metal, so there is nothing here to cut. The nearest conductor is deliberately not " +
                "taken: it is very often not the return path, and referencing a port to the wrong " +
                "one changes which loop the answer is about. Escape cancels.");
            return;
        }

        // Same metal as the port itself is an ordinary internal delta gap wearing a costume, and the
        // extraction refuses it by name. Said HERE as well, at the click, because the user is holding
        // the gesture that caused it and the alternative is finding out at Simulate.
        if (conductorAt(port.X, port.Y, null) is { } own && own.Shape is not null &&
            ReferenceEquals(picked.Value.Shape, own.Shape))
        {
            ReportWarning(
                "Port return: that is the same piece of metal the port is on. A port between two " +
                "cuts of one conductor is an ordinary internal delta gap, which is what this port " +
                "already is with no return named at all. Pick a genuinely separate conductor.");
            return;
        }

        var old = port.PortReturn;
        var now = new LayoutPortReturn(sx, sy);
        int index = Model.Shapes.IndexOf(port);
        Execute(new Commands.Layout.SetShapeFieldCommand<LayoutPortReturn?>(
            Model, "Port return conductor", old, now, v => port.PortReturn = v,
            index >= 0 ? LayoutChangeInfo.Updated([index]) : null));

        CancelPortReturnPick();
        ReportMessage(
            $"Port '{(port.Text is { Length: > 0 } t ? t : "unnamed")}' returns through the metal at " +
            $"{LayoutUnits.Format(sx, Model.DisplayUnit, Model.DbuPerMicron)}, " +
            $"{LayoutUnits.Format(sy, Model.DisplayUnit, Model.DbuPerMicron)} " +
            $"{LayoutUnits.Suffix(Model.DisplayUnit)}. The run resolves that point onto the mesh and " +
            "says which conductor it landed on.");
        RebuildOverlay();
    }

    /// <summary>
    /// <b>The direction a port INSIDE a piece of metal faces: the way the metal runs.</b>
    ///
    /// <para>Null at a conductor's end and off the metal entirely, which is where
    /// <c>LayoutPortDirection.DirectionAt</c>'s nearest-side inference is the right answer and is left
    /// to give it. This is not gated on geometry snap: it asks about the POINT, not about how the
    /// point was arrived at, so a port placed with snapping switched off faces along its trace too.</para>
    /// </summary>
    private static LayoutRotation? InteriorDirectionAt(
        LayoutPortDirection.ConductorLookup conductorAt, long x, long y)
    {
        if (conductorAt(x, y, null) is not { } info) return null;

        // ── A POINT ON THE METAL'S BOUNDARY IS NOT INTERIOR, WHICHEVER FACE IT IS ON ─────────────
        //
        // The end-of-the-run test below only knows about the two ENDS, so a port snapped onto a long
        // SIDE of a trace — which is where geometry snap puts one when the user clicks nearer a side
        // than an end — was stamped "along the metal" and then drew as an internal port sitting on the
        // edge: neither answer, and visibly wrong. Being ON the outline is the whole question, so ask
        // it directly. A port there gets DirectionAt's nearest-side inference, which is what names the
        // face it is standing on.
        if (LayoutPortDirection.NearestBoundaryPoint(info, x, y) is { } b
            && Math.Abs(b.X - x) <= 1 && Math.Abs(b.Y - y) <= 1)
            return null;

        if (MetalSpansAt(conductorAt, x, y) is not { } m) return null;
        return IsAtAnEnd(m, x, y) ? null : m.AlongX ? LayoutRotation.R0 : LayoutRotation.R90;
    }

    /// <summary>
    /// The metal's own two spans through a point: which way the conductor RUNS there, where its
    /// centre line is, and where its two ends are.
    ///
    /// <para>Measured from the OUTLINE rather than taken from the bounding box, so a taper or a bend
    /// answers for the point that was actually asked about. The narrower of the two cuts is across the
    /// conductor — that is what a trace's width is, whichever way it runs. Null off the metal, and
    /// null for artwork inside a placed instance, which answers with a box and no outline: a box's
    /// centre is exactly the wrong answer for the tapers and tees a PCell usually is.</para>
    /// </summary>
    private static (bool AlongX, long AcrossCentre, long AcrossWidth, long EndLo, long EndHi)? MetalSpansAt(
        LayoutPortDirection.ConductorLookup conductorAt, long x, long y)
    {
        // The lookup hit-tests at zero tolerance, so this is "on the conductor", not "near one".
        if (conductorAt(x, y, null) is not { Shape: { } shape } info) return null;

        var cutX = LayoutPortDirection.SpanAt(shape, info.Box, LayoutRotation.R0,  acrossAt: y, alongAt: x);
        var cutY = LayoutPortDirection.SpanAt(shape, info.Box, LayoutRotation.R90, acrossAt: x, alongAt: y);
        if (cutX is not { } spanY || cutY is not { } spanX) return null;
        if (spanY.Width <= 0 || spanX.Width <= 0) return null;

        bool alongX = spanY.Width <= spanX.Width;
        var across = alongX ? spanY : spanX;

        return (alongX, across.Centre, across.Width,
                alongX ? info.Box.MinX : info.Box.MinY,
                alongX ? info.Box.MaxX : info.Box.MaxY);
    }

    /// <summary>
    /// Whether a point is at one of the conductor's ENDS — where an edge port belongs and where every
    /// feature worth snapping to lives.
    ///
    /// <para>A real tolerance rather than an equality, and it is the metal's own half-width: an end
    /// face need not be the box's extreme on a bend or a taper, and a flattened arc's vertices sit a
    /// fraction of a DBU inside it.</para>
    /// </summary>
    private static bool IsAtAnEnd(
        (bool AlongX, long AcrossCentre, long AcrossWidth, long EndLo, long EndHi) m, long x, long y)
    {
        long along = m.AlongX ? x : y;
        long eps = Math.Max(1, m.AcrossWidth / 2);
        return along - m.EndLo <= eps || m.EndHi - along <= eps;
    }

    /// <summary>
    /// D3's auto-numbering: the lowest port number this layout does not already use. Reads the
    /// EXISTING port labels through <c>EmPortExtraction.TryParseNumber</c> — the same parser the
    /// extractor uses — so the tool and the extractor can never disagree about what "P3" means.
    /// </summary>
    internal string NextPortName()
    {
        var used = new HashSet<int>();
        foreach (var s in Model.Shapes)
            if (s is LabelShape { IsPort: true } l && EmPortExtraction.TryParseNumber(l.Text, out int n))
                used.Add(n);

        int next = 1;
        while (used.Contains(next)) next++;
        return $"P{next}";
    }

    // ── Selection (L1c) ───────────────────────────────────────────────────────
    // docs/design/layout-view.md §6.2 R13 (overlap cycling), §1.5 R5 / R-L1c-3 (snap the delta).

    private readonly List<int> _selectedIndices = [];

    /// <summary>Currently selected shape indices, in the order they were added to the selection.
    /// Mirrors <c>Overlay.SelectedIndices</c> (which is what actually drives rendering) — read this
    /// property, and watch for <see cref="Overlay"/> to change via <c>PropertyChanged</c>, exactly
    /// as <c>SymbolPrimitiveInspectorViewModel</c> watches <c>SymbolEditorViewModel.Overlay</c>.</summary>
    public IReadOnlyList<int> SelectedIndices => _selectedIndices;

    /// <summary>True when any shape, instance or ruler is selected — all three kinds, exactly as
    /// <see cref="NudgeSelection"/> reads them, because they are what an arrow key would move. Read
    /// by <c>LayoutCanvas</c> to decide whether an arrow key nudges or pans the view (see
    /// <c>CanvasArrowPan</c>).</summary>
    public bool HasSelection =>
        _selectedIndices.Count > 0 || _selectedInstanceIndices.Count > 0 || _selectedRulerIndices.Count > 0;

    [ObservableProperty] private string _selectionStatusText = "";

    /// <summary>Raised after the selection changes — what a modeless dialog reading <see cref="SelectionOutline"/>
    /// follows (Create Schematic from Artwork's Selection scope).</summary>
    public event Action? SelectionChanged;

    public IRelayCommand SelectAllCommand { get; private set; } = null!;
    public IRelayCommand DeselectAllCommand { get; private set; } = null!;

    /// <summary>Selects exactly <paramref name="shapes"/> (by reference) — what a command that added them selects after
    /// it (Create Layout from Image into this layout, brief-img-5 R-im5-9).</summary>
    public void SelectShapes(IEnumerable<LayoutShape> shapes)
    {
        var wanted = new HashSet<LayoutShape>(shapes, ReferenceEqualityComparer.Instance);
        SetSelection(Enumerable.Range(0, Model.Shapes.Count).Where(i => wanted.Contains(Model.Shapes[i])));
    }

    /// <summary>brief-L3a-followups.md §2/R-fix-2: shapes and instances may now be selected together.
    /// <paramref name="clearOtherKind"/> distinguishes the two kinds of caller — a REPLACE (plain
    /// click, SelectAll/DeselectAll, marquee with no modifier: "this is the whole new selection," so
    /// the other kind must be cleared alongside it) from an ADD/TOGGLE (Shift/Ctrl-click, or the
    /// marquee's own Shift/Ctrl combination: "extend what's already selected," so the other kind's
    /// selection must survive untouched). Default true matches every pre-existing call site, which was
    /// always a replace.</summary>
    private void SetSelection(IEnumerable<int> indices, bool clearOtherKind = true)
    {
        var distinct = new List<int>();
        var seen = new HashSet<int>();   // a net can be most of a board (brief-ipx-1 R-ipx1-2c)
        foreach (var i in indices)
            if (i >= 0 && i < Model.Shapes.Count && seen.Add(i))
                distinct.Add(i);

        _selectedIndices.Clear();
        _selectedIndices.AddRange(distinct);
        _pickedVertexIndex = null;

        // RP-2b: a return-conductor pick was armed FOR one port from the Properties inspector, so it
        // cannot outlive that port being the selection — otherwise the next click on metal would name
        // a return for something the user is no longer looking at.
        if (_portReturnPickFor is { } pending &&
            !distinct.Any(i => ReferenceEquals(Model.Shapes[i], pending)))
            CancelPortReturnPick();

        // Guarded on Count>0 so a replace against an already-empty instance selection is a no-op (no
        // spurious overlay rebuild) — the overwhelmingly common case.
        if (clearOtherKind && _selectedInstanceIndices.Count > 0) _selectedInstanceIndices.Clear();
        // §9B.6: rulers are the third channel and follow the same rule — a REPLACE owns the whole
        // selection, so it clears them too.
        if (clearOtherKind && _selectedRulerIndices.Count > 0) _selectedRulerIndices.Clear();
        // ...and designators are the FOURTH. Owner reports, 2026-09-20 — three symptoms, this one
        // cause: Escape did not deselect a designator, clicking empty canvas did not deselect one,
        // and Reset in the Properties Inspector moved a DIFFERENT part's designator than the one the
        // panel was showing. All three are a designator selection nothing else could end.
        // SetDesignatorSelection was taught to clear the other three when it took the selection; the
        // other three were never taught about it, so it survived every replace that followed.
        if (clearOtherKind && _selectedDesignatorIndices.Count > 0) _selectedDesignatorIndices.Clear();

        SelectionStatusText = ComputeSelectionStatus(); SelectionChanged?.Invoke();
        RebuildOverlay();
    }

    private string ComputeGenericSelectionStatus()
    {
        if (_selectedIndices.Count == 0) return "";
        if (_selectedIndices.Count == 1)
        {
            int idx = _selectedIndices[0];
            if (idx < 0 || idx >= Model.Shapes.Count) return "";
            var shape = Model.Shapes[idx];
            return $"{ShapeTypeName(shape)} · {LayerDisplayName(shape.Layer)}";
        }
        return $"{_selectedIndices.Count} selected";
    }

    /// <summary>The one status-text computation for EITHER kind alone (unchanged single-kind detail,
    /// via <see cref="ComputeGenericSelectionStatus"/>/<see cref="ComputeInstanceSelectionStatus"/>)
    /// OR both together (brief-L3a-followups.md §2 — a mixed selection has no single "type · layer"
    /// detail to show, so it reports the count of each kind instead).</summary>
    private string ComputeSelectionStatus()
    {
        bool hasShapes = _selectedIndices.Count > 0;
        bool hasInstances = _selectedInstanceIndices.Count > 0;
        bool hasRulers = _selectedRulerIndices.Count > 0;

        // A mixed selection has no single "type · layer" detail to show, so it reports the count of
        // each kind that is actually present — now three kinds, not two (docs/design/layout-view.md §9B).
        int kinds = (hasShapes ? 1 : 0) + (hasInstances ? 1 : 0) + (hasRulers ? 1 : 0);
        if (kinds > 1)
        {
            var parts = new List<string>(3);
            if (hasShapes) parts.Add($"{_selectedIndices.Count} shape{(_selectedIndices.Count == 1 ? "" : "s")}");
            if (hasInstances) parts.Add($"{_selectedInstanceIndices.Count} instance{(_selectedInstanceIndices.Count == 1 ? "" : "s")}");
            if (hasRulers) parts.Add($"{_selectedRulerIndices.Count} ruler{(_selectedRulerIndices.Count == 1 ? "" : "s")}");
            return string.Join(" + ", parts);
        }
        if (hasRulers) return ComputeRulerSelectionStatus();
        if (hasInstances) return ComputeInstanceSelectionStatus();
        // brief-footprint-4b R-fp4b-6c's fourth channel. Not folded into the mixed-count arithmetic
        // above because a designator selection is exclusive by construction (see
        // SetDesignatorSelection) — it can never be one of several kinds at once.
        if (_selectedDesignatorIndices.Count > 0) return ComputeDesignatorSelectionStatus();
        return ComputeGenericSelectionStatus();
    }

    private static string ShapeTypeName(LayoutShape shape) => shape switch
    {
        RectShape         => "Rect",
        PolygonShape      => "Polygon",
        RoundedRectShape  => "RoundedRect",
        CircleShape       => "Circle",
        CurveShape        => "Curve",
        PathShape         => "Path",
        ViaShape          => "Via",
        LabelShape        => "Label",
        _                 => shape.GetType().Name,
    };

    private LayerDef ResolveLayerDef(LayerKey key)
    {
        if (DrawTechnology is { } tech)
            foreach (var l in tech.Layers)
                if (l.Key == key) return l;
        return FallbackPalette.For(key);
    }

    private string LayerDisplayName(LayerKey key) => ResolveLayerDef(key).Name;

    /// <summary>Every shape index whose resolved layer is both <c>Visible</c> and <c>Selectable</c> —
    /// the same gate a click (<c>LayoutHitTest.HitStack</c>) and a marquee
    /// (<see cref="ComputeMarqueeSelection"/>) already apply, shared by Select All so the three
    /// gestures cannot disagree about what is selectable. An unknown layer resolves through
    /// <see cref="FallbackPalette"/> and is selectable, so a document with no technology is
    /// unaffected.</summary>
    private IEnumerable<int> SelectableShapeIndices()
    {
        for (int i = 0; i < Model.Shapes.Count; i++)
        {
            var def = ResolveLayerDef(Model.Shapes[i].Layer);
            // A port answers to the Ports row only (designer feedback round 34), as a click does.
            bool layerAllows = Model.Shapes[i] is LabelShape { IsPort: true } || (def.Visible && def.Selectable);
            if (layerAllows && PortRowAllowsPick(Model.Shapes[i])) yield return i;
        }
    }

    // ── Overlap cycling cache (R-L1c-2) ────────────────────────────────────────
    // ClickCycleCache<int>.ClickX/ClickY is the world point (rounded to DBU) of the press that built
    // this cache; Stack is the ordered hit list from that press; Index is which stack entry is
    // CURRENTLY selected. Invalidated by: pointer movement beyond the tolerance threshold
    // (HandleSelectMove), any model mutation (the Model.Changed subscription in the constructor), and
    // any selection change originating elsewhere (SelectAll/DeselectAll/marquee/delete below). The
    // generic ClickCycleCache<T> (docs/sonnet-briefs/brief-snap-distance-and-geometry-snap.md R-snp-9)
    // is the SAME cycling algorithm geometry-snap candidate cycling reuses — do not fork a second one.
    private readonly ClickCycleCache<LayoutPick> _cycleCache = new();

    // ── Select-tool gesture state ─────────────────────────────────────────────

    // MoveInstance is gone (brief-L3a-followups.md §2/R-fix-2) — Move now covers whichever of
    // shapes/instances are selected, together, since a mixed selection can contain both.
    /// <summary><c>LockedPress</c>: a press on a LOCKED item, which cannot move. It selected the item; a drag from it
    /// becomes a marquee once it leaves the pick tolerance, and a release before that is just the click.</summary>
    private enum SelectDragKind { None, Move, Marquee, LockedPress }
    private SelectDragKind _selectDragKind = SelectDragKind.None;
    private long _lockedPressX, _lockedPressY;
    private bool _lockedPressShift, _lockedPressCtrl;

    private long _selectPressWX, _selectPressWY;   // world press point (rounded to DBU)
    private long _marqueeCurX, _marqueeCurY;       // live marquee far corner
    private bool _marqueeAdd, _marqueeToggle;      // Shift / Ctrl captured at press
    private List<int> _marqueeBaseSelection = [];
    private List<int> _marqueeBaseInstanceSelection = [];
    private List<int> _marqueeBaseRulerSelection = [];

    // ── Live marquee preview (L1i, docs/sonnet-briefs/brief-L1i-live-marquee-selection.md; extended
    // to instances by brief-L3a-followups.md §2/R-fix-3) ────────────────────────────────────────────
    // R-L1i-2: _marqueePreview/_marqueeInstancePreview are SEPARATE lists from _selectedIndices/
    // _selectedInstanceIndices — they are what the highlight renders while a marquee drag is active,
    // and are NEVER written into the real selection until commit (HandleSelectRelease -> CommitMarquee
    // -> ReplaceMixedSelection). All four are reused scratch buffers (cleared and refilled in place,
    // never reallocated per pointer move) per the brief's perf note.
    private readonly List<int> _marqueeHitsScratch = [];
    private readonly List<int> _marqueePreview = [];
    private readonly List<int> _marqueeInstanceHitsScratch = [];
    private readonly List<int> _marqueeInstancePreview = [];
    // §9B.6: rulers marquee on §6.2's SAME enclose/crossing rule, through the same
    // CombineMarqueePreview Shift/Ctrl/plain combination — a third pair of scratch buffers, not a
    // third rule.
    private readonly List<int> _marqueeRulerHitsScratch = [];
    private readonly List<int> _marqueeRulerPreview = [];
    private (long X, long Y)? _marqueeLastComputedCorner; // null = "not computed yet this drag"

    /// <summary>How many times <see cref="ComputeMarqueeSelection"/> actually ran (as opposed to being
    /// skipped by the &lt;1-device-pixel-movement guard). Test-only instrumentation for gate 9 —
    /// internal, exposed to <c>CircuitRF.Ui.Tests</c> via <c>InternalsVisibleTo</c>.</summary>
    internal int MarqueeRecomputeCount { get; private set; }

    private long _moveAnchorX, _moveAnchorY;       // press point the move delta is measured from
    private long _moveLiveDx, _moveLiveDy;         // current snapped delta (0,0) until the drag moves
    private bool _moveHasMoved;                    // true once the live delta has been non-zero at least once

    private static readonly IReadOnlyDictionary<int, LayoutShape> EmptyDragOverrides = new Dictionary<int, LayoutShape>();

    // ── Handle drag state (L1d) ────────────────────────────────────────────────
    // docs/design/layout-view.md §6.3 R14, L1d brief. Independent of _selectDragKind — a handle drag
    // pre-empts move/marquee entirely and is checked first in every gesture handler.

    private enum HandleDragKind { None, Vertex, EdgeMidpoint, RectEdge, Bulge, CubicControl, Radius, CornerRadius, RectCorner }
    private HandleDragKind _handleDragKind = HandleDragKind.None;
    private int _handleDragShapeIndex;
    private int _handleDragIndex;      // vertex/edge/corner index
    private int _handleDragSubIndex;   // cubic control point: 0 = C1, 1 = C2
    private LayoutShape? _handleDragOriginal; // shape BEFORE the drag — also the Escape-restore/undo "before"
    private LayoutShape? _handleDragPreview;  // current live preview, rendered via Overlay.DragOverrides
    private long _handleDragAnchorX, _handleDragAnchorY; // press point — edge-drag/bulge project against this
    private bool _handleDragMoved;

    /// <summary>The last VERTEX handle clicked (press+release, no drag) on the single selection, or
    /// null. Delete/Backspace removes this vertex instead of the whole shape when set (§3 "Delete on
    /// a selected vertex"). Cleared on any selection change, model mutation, or Escape.</summary>
    private int? _pickedVertexIndex;

    private void HandleSelectPress(double wx, double wy, KeyModifiers mods, long tolDbu, long snapTolDbu = 0,
                                   long gripLockTolDbu = 0)
    {
        bool shift = (mods & KeyModifiers.Shift) != 0;
        bool ctrl  = (mods & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool alt   = (mods & KeyModifiers.Alt) != 0;

        long px = (long)Math.Round(wx), py = (long)Math.Round(wy);
        _selectPressWX = px; _selectPressWY = py;

        // pcell-parameter-handles.md R-pch-12 — GRIP-LOCK. Owner report: which of two gestures a press
        // on a PCell's corner produces felt like a coin flip. The grips and the instance body are the
        // same pixels, separated only by a four-pixel radius nothing on screen marks, and whether the
        // grips exist at all depends on what was selected BEFORE the press. Alt held at press resolves
        // it by force: the nearest grip within a much larger radius wins, and the press is CONSUMED
        // whatever happens — no move, no marquee, no selection change, and specifically no silent
        // fall-through to a move when the grip refuses (a sensitivity that cannot be measured is the
        // one case where the old code moved the whole cell after a dead-on click on a grip).
        //
        // Gated on the selection actually HAVING grips, so Alt keeps its other meanings in this editor:
        // Alt+click overlap cycling, scale-about-centre, and — since R-dup-1 — arming a duplicate drag.
        // Scale mode is excluded because its own handles take priority over everything (R-L1h-5) and
        // would otherwise be unreachable while a PCell is selected.
        //
        // R-dup-1 NARROWED this from "consume the press whatever happens" to "consume it only when a
        // grip is actually claimed". The original rule existed so an Alt press could never move the
        // cell; with Alt now arming a duplicate, a press that finds no grip has to reach the ordinary
        // handling below or Alt+dragging a PCell's BODY — the natural way to copy one — would be the
        // one drag in the editor that did nothing. The promise is intact either way: neither outcome
        // moves the original. A grip in range still wins, and still refuses without falling through.
        if (alt && !ScaleModeActive && SelectionHasPCellHandles())
        {
            TryBeginPCellHandleDrag(px, py, Math.Max(Math.Max(gripLockTolDbu, tolDbu), 1),
                                    locked: true, out bool gripClaimedPress);
            if (gripClaimedPress) return;
        }

        // pcell-parameter-handles.md R-pch-8: a PCell instance's PARAMETER grips are tested FIRST, and
        // specifically before the instance-body move drag further down — otherwise grabbing a grip
        // would move the whole instance instead, which is the one interaction failure here that a
        // user cannot work around. There is no conflict with L1d's own handles below: a SHAPE shows
        // geometry handles, an INSTANCE shows parameter handles, and an instance has never had
        // geometry handles at all.
        if (TryBeginPCellHandleDrag(px, py, tolDbu))
            return;

        // brief-footprint-4b R-fp4b-6c: a placement's DESIGNATOR is tested here, on the PCell grip's
        // own terms and for the same reason — it is a draggable sub-object sitting ON an instance, so
        // a press that lands on it must not move the instance underneath. After the grips, because a
        // grip is a smaller target and its own lock gesture has already had its say.
        if (TryBeginDesignatorDrag(px, py, tolDbu))
            return;

        // L1h: bbox scale handles take priority over everything else when they're showing (R-L1h-5) —
        // a 2+ selection always has them; a single selection has them only while Scale mode is toggled
        // on, in which case they TEMPORARILY REPLACE L1d's handles rather than coexist with them.
        if (TryBeginScaleDrag(px, py, alt, tolDbu))
            return;

        // L1d: handles (and the edge-line fallback below them) take absolute priority over L1c's
        // selection/cycling logic when exactly one shape is selected — "a press on a handle must not
        // disturb the selection or the overlap-cycling cache" (§2). Only a single-shape selection
        // shows handles at all (§2: "multi-selection shows no handles — it is a move/delete selection").
        // brief-L3a-followups.md §2: an instance mixed into the selection also suppresses handles —
        // "Vertex/edge/bulge/control-point handles: No — an instance has no vertices" — a click near a
        // would-be handle position on the one selected shape must fall through to ordinary
        // selection/move when instances are ALSO selected, not silently reach shape-only geometry
        // editing.
        if (_selectedIndices.Count == 1 && _selectedInstanceIndices.Count == 0 && !ScaleModeActive
            && TryHandleSelectPressOnHandles(_selectedIndices[0], px, py, ctrl, alt, tolDbu))
            return;
        _pickedVertexIndex = null;

        // §9B.6: a ruler ENDPOINT is a handle, and beats the cycle for the same reason L1d's handles
        // do — a press on a handle must not disturb the selection. Selecting a ruler is NOT here; it
        // is an entry in the pick stack below, so a click on an already-selected ruler cycles down to
        // whatever is underneath it.
        if (TryBeginRulerEndpointDrag(px, py, shift, ctrl, tolDbu))
            return;

        // Everything under this click, in paint order — see BuildPickStack. Computed BEFORE the
        // geometry-snap grab because R-rul-11 puts rulers above artwork, and a snap marker is always
        // about artwork (a ruler is never a snap target, §9B.11): a marker must not claim a press that
        // landed on a ruler lying over the feature it belongs to.
        var picks = BuildPickStack(px, py, tolDbu);

        // brief-snap-distance-and-geometry-snap.md R-snp-8/R-snp-10: geometry snap sits between L1d's
        // handle check (above — handles still win within their own radius on a selected shape) and
        // the ordinary hit-test/cycling fallback below. A marker showing at the click point consumes
        // the click for its OWNING shape/instance even when the click itself misses that shape's own
        // hit-test — this is the feature's headline behaviour.
        //
        // It stays AHEAD of the cycle, which is load-bearing and was briefly got wrong here: pressing
        // a second time at the same point is normally "now drag it", not "show me the next thing", so
        // letting the cycle pre-empt this would break select-then-drag onto a snap target. The only
        // thing that outranks it is a RULER on top (R-rul-11), and a marker is always about artwork
        // since a ruler is never a snap target (§9B.11).
        // …and a PORT outranks it for a stronger reason than a ruler does (owner, 2026-09-09: "ports
        // are being forced to the edge … when I drag a port that was already placed").
        //
        // A port label contributes NO snap features of its own, and it is deliberately placed ON a
        // conductor's features — an end face, a corner, an edge midpoint — because that is what the
        // Port tool snaps it to. So the marker under a press aimed at a port belongs to the METAL, and
        // the click-through grab handed the press to the conductor: the drag then moved the trace and
        // left the port where it was. On screen that reads as the port being welded to the edge and
        // springing back, which is what the report describes; the port had in fact never moved and the
        // artwork had. Measured on a plain 20 x 2.9 mm trace: drag the port from the end-face midpoint
        // to mid-span and the RECT lands at (10000, -1050) while the port stays at (0, 1450).
        //
        // The whole point of the click-through grab is to reach a shape whose own hit-test the press
        // MISSED. Here the press did not miss anything: it landed inside the port's own pick region,
        // which is the mark the user is aiming at.
        if (picks is not [{ Kind: LayoutPickKind.Ruler }, ..] && !TopPickIsPort(picks)
            && TryBeginSnapMarkerDrag(px, py, shift, ctrl, snapTolDbu))
            return;

        if (_cycleCache.Matches(px, py, tolDbu, alt))
        {
            var advanced = _cycleCache.Advance(px, py);
            ApplyPickSelection(advanced, shift, ctrl);
            UpdateSelectionStatusFromCycle();
            BeginDragFromPick(advanced, px, py, shift, ctrl);
            return;
        }

        if (picks.Count == 0)
        {
            _cycleCache.Clear();
            LastPressResolvedNewSelection = true;   // nothing picked up: see the property's own note
            if (!shift && !ctrl) SetSelection([]); // clearOtherKind:true (default) clears the other three
            BeginMarquee(px, py, shift, ctrl);
            return;
        }

        var hit = _cycleCache.Rebuild(px, py, picks);
        ApplyPickSelection(hit, shift, ctrl);
        UpdateSelectionStatusFromCycle();

        BeginDragFromPick(hit, px, py, shift, ctrl);
    }

    /// <summary>After a press picked <paramref name="pick"/>: a move of the selection, or, when the item pressed is
    /// LOCKED, a marquee once the drag leaves the pick tolerance — a locked item cannot move, so the drag would
    /// otherwise do nothing at all.</summary>
    private void BeginDragFromPick(LayoutPick pick, long px, long py, bool shift, bool ctrl)
    {
        if (IsLockedPick(pick))
        {
            _selectDragKind = SelectDragKind.LockedPress;
            _lockedPressX = px; _lockedPressY = py;
            _lockedPressShift = shift; _lockedPressCtrl = ctrl;
            return;
        }

        if (!shift && !ctrl) BeginMoveDrag(px, py);
    }

    /// <summary>
    /// Everything under one click, ordered the way it is PAINTED: rulers first (they draw above every
    /// layer and above instances, R-rul-11), then shapes in §6.2's own z-order, then instances.
    ///
    /// <para><b>Instances are in every stack</b> (R-dfr22-3-3, replacing R-L3a-5's "only when no shape
    /// was hit"): one lying inside a shape under the press ranks just above that shape, any other comes
    /// after the shapes. Repeated presses cycle through all of them.</para>
    /// </summary>
    private List<LayoutPick> BuildPickStack(long px, long py, long tolDbu)
    {
        var picks = new List<LayoutPick>();

        foreach (int i in LayoutRulerHitTest.HitStack(Model, px, py, tolDbu, LastZoomPxPerDbu))
            picks.Add(new LayoutPick(LayoutPickKind.Ruler, i));

        // ── PORTS RANK ABOVE ORDINARY ARTWORK, for the reason rulers already do ─────────────────
        //
        // Owner report, 2026-09-09: "ports are being forced to the edge … I can prove it with ANY
        // geometry." A port is a small MARK deliberately placed ON metal, and `HitStack` orders by
        // ZOrder — so anything drawn above it takes the press, and dragging then moved that shape
        // while the port sat still. Measured on the reporting board, pressing exactly on port P2:
        // the stack came back [layer-3 polygon, P2, the trace] and the polygon won.
        //
        // On screen this is indistinguishable from the port being welded in place, and it happens
        // with geometry snap ON or OFF: the toggle changes WHICH shape steals the press (the snap
        // marker's owner, or the topmost pick), never that one does.
        //
        // Ports first, in their own relative order, exactly as R-rul-11 puts a ruler above the
        // artwork it lies over. Nothing becomes unreachable: a second press at the same point cycles
        // down the stack to whatever is underneath, which is what the cycle is for.
        var shapes = LayoutHitTest.HitStack(Model, DrawTechnology, px, py, tolDbu, PortMarkerRegion);
        // R-dfr33-1-1: the Layers list's Ports row, off, takes every port out of the stack — the
        // shapes under it are then the top of the stack, as if no port were there.
        shapes = [.. shapes.Where(i => i < 0 || i >= Model.Shapes.Count || PortRowAllowsPick(Model.Shapes[i]))];
        foreach (int i in shapes)
            if (i >= 0 && i < Model.Shapes.Count && Model.Shapes[i] is LabelShape { IsPort: true })
                picks.Add(new LayoutPick(LayoutPickKind.Shape, i));

        // ── INSTANCES ARE IN EVERY STACK (R-dfr22-3-3) ─────────────────────────────────────────
        //
        // They used to be reached only when no shape was hit, so a line placed on a ground plane could
        // not be picked at all — not even by cycling — and the designer moved the plane away to move
        // the lines. A part lying inside a shape that contains the press is what is being pointed at,
        // so it ranks directly above that shape; any other instance goes after the shapes, as before.
        var artwork = new List<int>();
        foreach (int i in shapes)
            if (!(i >= 0 && i < Model.Shapes.Count && Model.Shapes[i] is LabelShape { IsPort: true }))
                artwork.Add(i);
        var instances = LayoutHitTest.HitInstanceStack(Model, DrawTechnology, InstanceBaseDir, px, py, tolDbu);

        // brief-lcp-4 R-lcp4-3 — a component port's mark is not a pick: a press on it picks its PART, which is what moves it,
        // ranked where a port would be. A two-pad footprint has no artwork in its gap, so the part is added here when the
        // instance walk missed it.
        if (ComponentPartAt(px, py, tolDbu) is int part)
        {
            picks.Add(new LayoutPick(LayoutPickKind.Instance, part));
            instances = [.. instances.Where(i => i != part)];
        }
        var before = new Dictionary<int, List<int>>();   // artwork position -> instances ranked above it
        var after = new List<int>();
        foreach (int inst in instances)
        {
            var box = CellHierarchy.InstanceBbox(Model.Instances[inst], InstanceBaseDir);
            int at = box.IsEmpty ? -1 : artwork.FindIndex(s => LayoutGeometry.BboxOf(Model.Shapes[s]) is var sb
                                                              && sb.MinX <= box.MinX && sb.MinY <= box.MinY
                                                              && sb.MaxX >= box.MaxX && sb.MaxY >= box.MaxY);
            if (at < 0) after.Add(inst);
            else (before.TryGetValue(at, out var list) ? list : before[at] = []).Add(inst);
        }
        for (int k = 0; k < artwork.Count; k++)
        {
            if (before.TryGetValue(k, out var above))
                foreach (int inst in above) picks.Add(new LayoutPick(LayoutPickKind.Instance, inst));
            picks.Add(new LayoutPick(LayoutPickKind.Shape, artwork[k]));
        }
        foreach (int inst in after) picks.Add(new LayoutPick(LayoutPickKind.Instance, inst));

        if (!LockedSelection.Selectable) picks.RemoveAll(IsLockedPick);   // Select Locked Items off: a press goes through them
        return picks;
    }

    private bool IsLockedPick(LayoutPick pick) => pick.Kind switch
    {
        LayoutPickKind.Instance => pick.Index >= 0 && pick.Index < Model.Instances.Count && Model.Instances[pick.Index].Locked,
        LayoutPickKind.Ruler    => false,
        _                       => pick.Index >= 0 && pick.Index < Model.Shapes.Count && Model.Shapes[pick.Index].Locked,
    };

    /// <summary>Edit ▸ Select Locked Items (<see cref="LockedSelection"/>) — one value for every layout.</summary>
    public bool SelectLockedItems
    {
        get => LockedSelection.Selectable;
        set
        {
            if (LockedSelection.Selectable == value) return;
            LockedSelection.Selectable = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Raised by a view when the value was changed somewhere else (the menu, another layout).</summary>
    public void NotifySelectLockedItemsChanged() => OnPropertyChanged(nameof(SelectLockedItems));

    /// <summary>
    /// Whether the topmost thing under a press is a PORT — the one artwork pick that outranks the
    /// geometry-snap click-through grab. See the call site for what went wrong without it.
    /// </summary>
    private bool TopPickIsPort(IReadOnlyList<LayoutPick> picks) =>
        picks is [{ Kind: LayoutPickKind.Shape, Index: var i }, ..]
        && i >= 0 && i < Model.Shapes.Count
        && Model.Shapes[i] is LabelShape { IsPort: true };

    /// <summary>Routes one picked entry to its own channel's click-selection rule — each of the three
    /// already knows how to handle Shift/Ctrl and how to clear the other two.</summary>
    /// <summary>
    /// Whether the most recent select-press RESOLVED A NEW selection rather than picking up the one
    /// that was already there — read by the host to decide whether a companion move is warranted.
    ///
    /// <para>Owner, 2026-08-27: a ruler dragged over a wire point took the point with it. The two
    /// selections are deliberately independent (wbond.md §6.3 — "select the pads and the wires landing
    /// on them" is one gesture), so a wire selected earlier is still live when a plain click lands on
    /// a ruler. Before the companion move that was invisible; after it, one unmodified click moved
    /// something the user had not clicked.</para>
    ///
    /// <para><b>The rule is the plain-click convention every editor has</b>, stated across both halves:
    /// a press that newly selects something means "just this", and only a press that picks up an
    /// EXISTING selection is a statement that the whole selection — both halves of it — travels
    /// together. Nothing is cleared, so §6.3's contract is untouched.</para>
    /// </summary>
    public bool LastPressResolvedNewSelection { get; private set; }

    private void ApplyPickSelection(LayoutPick pick, bool shift, bool ctrl)
    {
        LastPressResolvedNewSelection = !shift && !ctrl && !PickIsAlreadySelected(pick);

        switch (pick.Kind)
        {
            case LayoutPickKind.Ruler:    ApplyRulerClickSelection(pick.Index, shift, ctrl); break;
            case LayoutPickKind.Instance: ApplyInstanceClickSelection(pick.Index, shift, ctrl); break;
            default:                      ApplyClickSelection(pick.Index, shift, ctrl); break;
        }
    }

    private bool PickIsAlreadySelected(LayoutPick pick) => pick.Kind switch
    {
        LayoutPickKind.Ruler    => _selectedRulerIndices.Contains(pick.Index),
        LayoutPickKind.Instance => _selectedInstanceIndices.Contains(pick.Index),
        _                       => _selectedIndices.Contains(pick.Index),
    };

    /// <summary>Tests Ctrl/Cmd+click-insert FIRST, then handles (R-L1d-2 priority order), then the
    /// plain-click edge-drag fallback, for the single selected shape. Returns true if the press was
    /// consumed by one of these — the caller must return immediately without touching selection/cycling
    /// state.</summary>
    private bool TryHandleSelectPressOnHandles(int shapeIndex, long px, long py, bool ctrl, bool alt, long tolDbu)
    {
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return false;
        var shape = Model.Shapes[shapeIndex];

        // Locked: no reshape either. The press falls through to the body move, which leaves it in place.
        if (shape.Locked) return false;

        if (ctrl && LayoutShapeEditing.IsVertexListShape(shape))
        {
            // Ctrl/Cmd+click an edge -> insert a vertex there (one command, not a drag). Only applies
            // to a true vertex-list shape (Polygon/Curve/Path) — a Rect/RoundedRect has no vertex list
            // to insert into (its 4 edges are each a single X1/Y1/X2/Y2 field), so it's excluded here
            // rather than crashing inside InsertVertexOnEdge. Checked BEFORE the handle hit-test,
            // deliberately: every straight edge already carries an EdgeMidpoint handle sitting exactly
            // at the point a user most naturally clicks to "click the edge" — without this ordering, a
            // Ctrl+click landing on (or near) that handle would silently begin an edge-DRAG instead of
            // inserting, since handles otherwise take absolute priority. Ctrl declares unambiguous
            // intent ("insert here"), which must win regardless of what handle occupies the same pixel.
            int? ctrlEdgeHit = LayoutShapeEditing.FindEdgeLineHit(shape, px, py, tolDbu);
            if (ctrlEdgeHit is { } ctrlEdgeIndex)
            {
                var after = LayoutShapeEditing.InsertVertexOnEdge(shape, ctrlEdgeIndex, px, py, Model.SnapDbu, alt);
                Execute(new Commands.Layout.ReplaceShapeCommand(Model, shapeIndex, shape, after));
                _pickedVertexIndex = null;
                return true;
            }
            // No edge under the click even with Ctrl held (e.g. Ctrl+click on empty space, or on a
            // non-edge handle like Radius/CornerRadius) -- fall through to the normal handle test below.
        }

        var handles = LayoutHandles.Build(shape);
        var hit = LayoutHandleHitTest.HitTest(handles, px, py, tolDbu);
        if (hit is { } handle)
        {
            BeginHandleDrag(shapeIndex, shape, handle, px, py);
            // "Picked vertex" bookkeeping (for the Delete key, §3 "Delete on a selected vertex") only
            // applies to true vertex-list shapes (Polygon/Curve/Path). A Rect/RoundedRect corner is
            // ALSO reported as a Vertex-kind handle (it maps to HandleDragKind.RectCorner, a resize —
            // not a removable vertex) — without this guard, clicking a Rect's corner would silently
            // make the next Delete keypress a no-op (LayoutShapeEditing.RemoveVertex correctly refuses
            // a non-vertex-list shape) instead of falling through to deleting the whole shape.
            _pickedVertexIndex = handle.Kind == LayoutHandleKind.Vertex && LayoutShapeEditing.IsVertexListShape(shape)
                ? handle.Index : null;
            return true;
        }

        int? edgeHit = LayoutShapeEditing.FindEdgeLineHit(shape, px, py, tolDbu);
        if (edgeHit is not { } edgeIndex) return false;

        if (LayoutShapeEditing.IsStraightEdge(shape, edgeIndex))
        {
            // A plain click on a straight edge's LINE (not exactly its midpoint handle) begins the
            // same perpendicular edge-drag the midpoint handle would. Curved (Arc/Cubic) edges have
            // no line-drag gesture of their own — only their Bulge/CubicControl handles reshape them
            // (handled above); clicking their curve body falls through to the shape's normal
            // body/move-drag instead.
            BeginHandleDrag(shapeIndex, shape, new LayoutHandle(LayoutHandleKind.EdgeMidpoint, 0, 0, edgeIndex), px, py);
            _pickedVertexIndex = null;
            return true;
        }

        return false;
    }

    private void BeginHandleDrag(int shapeIndex, LayoutShape shape, LayoutHandle handle, long px, long py)
    {
        _handleDragKind = handle.Kind switch
        {
            LayoutHandleKind.Vertex when shape is RectShape or RoundedRectShape => HandleDragKind.RectCorner,
            LayoutHandleKind.Vertex       => HandleDragKind.Vertex,
            LayoutHandleKind.EdgeMidpoint when shape is RectShape or RoundedRectShape => HandleDragKind.RectEdge,
            LayoutHandleKind.EdgeMidpoint => HandleDragKind.EdgeMidpoint,
            LayoutHandleKind.Bulge        => HandleDragKind.Bulge,
            LayoutHandleKind.CubicControl => HandleDragKind.CubicControl,
            LayoutHandleKind.Radius       => HandleDragKind.Radius,
            LayoutHandleKind.CornerRadius => HandleDragKind.CornerRadius,
            _ => HandleDragKind.None,
        };
        _handleDragShapeIndex = shapeIndex;
        _handleDragOriginal = shape;
        _handleDragPreview = null;
        _handleDragIndex = handle.Index;
        _handleDragSubIndex = handle.SubIndex;
        _handleDragAnchorX = px; _handleDragAnchorY = py;
        _handleDragMoved = false;
        RebuildOverlay();
    }

    /// <summary>
    /// R-L1d — three snapping rules, deliberately written next to each other so they read as one
    /// considered system rather than an inconsistency (the brief's own framing):
    /// <list type="bullet">
    /// <item><b>Vertex drag snaps the resulting POSITION.</b> The user is placing a single point; the
    /// other vertices are untouched, so snapping this one to the grid mangles nothing.</item>
    /// <item><b>Edge drag snaps the perpendicular OFFSET</b> (a scalar), then applies the identical
    /// snapped delta to both endpoints — a rigid translation of just those two vertices, which is
    /// why it (like a whole-shape move, R-L1c-3) must snap the delta and not each vertex
    /// independently: rounding each endpoint on its own could turn a 45° edge into something else.</item>
    /// <item><b>Bulge / cubic-control / radius / corner-radius / Rect-corner drags snap their own
    /// scalar result</b> (the bulge value is unbounded and geometric rather than a coordinate, so it
    /// is intentionally NOT grid-snapped; radius and corner-radius ARE snapped, being lengths on the
    /// same grid as everything else).</item>
    /// </list>
    /// brief-geometry-snap-followups.md R-snpf-1/2/3 layers geometry snap ON TOP of the grid-snap rules
    /// above, for exactly the two position-shaped cases: Vertex/RectCorner (R-snpf-2's "Vertex" row —
    /// the vertex lands ON the candidate) and EdgeMidpoint/RectEdge (R-snpf-2's "Edge" row — the
    /// candidate is PROJECTED onto the edge's own perpendicular axis, since an edge drag moves a whole
    /// line, not a point). <see cref="_currentSnapCandidate"/> is already resolved for THIS tick by
    /// <c>UpdateSnapMarker</c>, called ahead of this method in <c>HandleSelectMove</c> — a candidate in
    /// range overrides grid snap (R-snpf-3); Alt-suspend already nulls the candidate upstream, so
    /// <paramref name="suspendSnap"/> is checked here too only as an explicit, self-documenting guard.
    /// Bulge/CubicControl/Radius/CornerRadius/Scale are deliberately UNCHANGED — R-snpf-2 explicitly
    /// scopes them out (a curvature or length control has no "position" a candidate could relocate to,
    /// and a Scale drag has no single grab point) — <c>UpdateSnapMarker</c> never even queries for
    /// those, so <see cref="_currentSnapCandidate"/> is always null while one is in progress.
    /// </summary>
    private LayoutShape? BuildHandleDragPreview(long px, long py, bool suspendSnap)
    {
        if (_handleDragOriginal is null) return null;
        var original = _handleDragOriginal;

        switch (_handleDragKind)
        {
            case HandleDragKind.Vertex:
            {
                var (sx, sy) = ResolveHandlePositionWithSnap(px, py, suspendSnap);
                return LayoutShapeEditing.SetVertex(original, _handleDragIndex, sx, sy);
            }

            case HandleDragKind.EdgeMidpoint:
            {
                var (dx, dy) = ComputeEdgePerpendicularOffset(original, _handleDragIndex, px, py, suspendSnap);
                return LayoutShapeEditing.TranslateEdgeEndpoints(original, _handleDragIndex, dx, dy);
            }

            case HandleDragKind.RectEdge:
            {
                long delta = ComputeRectEdgePerpendicularOffset(original, _handleDragIndex, px, py, suspendSnap);
                return original switch
                {
                    RectShape r         => LayoutShapeEditing.TranslateRectEdge(r, _handleDragIndex, delta),
                    RoundedRectShape rr => LayoutShapeEditing.TranslateRoundedRectEdge(rr, _handleDragIndex, delta),
                    _ => null,
                };
            }

            case HandleDragKind.Bulge:
            {
                double bulge = ComputeBulgeFromDrag(original, _handleDragIndex, px, py);
                return LayoutShapeEditing.SetBulge(original, _handleDragIndex, bulge);
            }

            case HandleDragKind.CubicControl:
            {
                var (sx, sy) = LayoutSnapping.SnapPoint(px, py, Model.SnapDbu, suspendSnap);
                return LayoutShapeEditing.SetCubicControl(original, _handleDragIndex, _handleDragSubIndex, sx, sy);
            }

            case HandleDragKind.Radius when original is CircleShape c:
            {
                double dx = px - c.Cx, dy = py - c.Cy;
                long rawR = (long)Math.Round(Math.Sqrt(dx * dx + dy * dy));
                long snappedR = LayoutSnapping.SnapValue(rawR, Model.SnapDbu, suspendSnap);
                return LayoutShapeEditing.SetRadius(c, snappedR);
            }

            // The grip sits R along the horizontal edge measured from ITS OWN corner
            // (LayoutHandles.BuildRoundedRectHandles), so the two RIGHT-hand corners (indices 1 and 2)
            // read the distance inward from X2 — a leftward drag grows the radius there, exactly
            // mirroring the leftward pair. Owner, 2026-09-04: the left and right grips' drag direction
            // should be swapped, which is what "the grip follows the cursor" means once the grip is on
            // the right-hand side.
            case HandleDragKind.CornerRadius when original is RoundedRectShape rr:
            {
                long x1 = Math.Min(rr.X1, rr.X2), x2 = Math.Max(rr.X1, rr.X2);
                long rawR = _handleDragIndex is 1 or 2 ? x2 - px : px - x1;
                long snappedR = LayoutSnapping.SnapValue(rawR, Model.SnapDbu, suspendSnap);
                return LayoutShapeEditing.SetCornerRadius(rr, snappedR);
            }

            case HandleDragKind.RectCorner:
            {
                var (sx, sy) = ResolveHandlePositionWithSnap(px, py, suspendSnap);
                return original switch
                {
                    RectShape r        => LayoutShapeEditing.ResizeRectCorner(r, _handleDragIndex, sx, sy),
                    RoundedRectShape rr => LayoutShapeEditing.ResizeRoundedRectCorner(rr, _handleDragIndex, sx, sy),
                    _ => null,
                };
            }

            default:
                return null;
        }
    }

    /// <summary>R-snpf-2/3 for the two POSITION-shaped handle kinds (Vertex, RectCorner): a geometry-
    /// snap candidate already resolved for this tick (<see cref="_currentSnapCandidate"/>) wins outright
    /// over grid snap; otherwise falls back to the ordinary grid-snapped point.</summary>
    private (long X, long Y) ResolveHandlePositionWithSnap(long px, long py, bool suspendSnap)
    {
        if (!suspendSnap && _currentSnapCandidate is { } candidate) return (candidate.X, candidate.Y);
        return LayoutSnapping.SnapPoint(px, py, Model.SnapDbu, suspendSnap);
    }

    private (long Dx, long Dy) ComputeEdgePerpendicularOffset(LayoutShape original, int edgeIndex, long px, long py, bool suspendSnap)
    {
        var xy = LayoutShapeEditing.XyOf(original);
        int n = xy.Length / 2;
        bool closed = LayoutShapeEditing.IsClosed(original);
        int j = closed ? (edgeIndex + 1) % n : edgeIndex + 1;
        long x0 = xy[2 * edgeIndex], y0 = xy[2 * edgeIndex + 1];
        long x1 = xy[2 * j], y1 = xy[2 * j + 1];

        double ex = x1 - x0, ey = y1 - y0;
        double len = Math.Sqrt(ex * ex + ey * ey);
        if (len < 1e-9) return (0, 0);
        double nx = -ey / len, ny = ex / len; // unit perpendicular to the edge

        long snapped;
        if (!suspendSnap && _currentSnapCandidate is { } candidate)
        {
            // R-snpf-2/3: a candidate is projected onto THIS edge's own perpendicular axis (the edge
            // is a whole line, so only the candidate's position ALONG that axis matters) — the edge
            // then lands exactly where that projection is, overriding grid snap outright.
            double edgeProj = x0 * nx + y0 * ny;
            double candidateProj = candidate.X * nx + candidate.Y * ny;
            snapped = (long)Math.Round(candidateProj - edgeProj);
        }
        else
        {
            double totalDx = px - _handleDragAnchorX, totalDy = py - _handleDragAnchorY;
            double offset = totalDx * nx + totalDy * ny; // scalar projection onto the perpendicular
            snapped = LayoutSnapping.SnapValue(offset, Model.SnapDbu, suspendSnap);
        }

        return ((long)Math.Round(snapped * nx), (long)Math.Round(snapped * ny));
    }

    /// <summary>Same "snap the perpendicular offset" rule as <see cref="ComputeEdgePerpendicularOffset"/>,
    /// simplified for a Rect/RoundedRect's always-axis-aligned edges: edges 0/2 (bottom/top) are
    /// horizontal, so their perpendicular is vertical (project the drag's Y delta); edges 1/3
    /// (right/left) are vertical, so their perpendicular is horizontal (project the drag's X delta).
    /// No vector math needed — the axis is fixed by which edge it is. R-snpf-2/3: a candidate is
    /// projected onto that same fixed axis (Y for 0/2, X for 1/3) against the edge's OWN pre-drag
    /// coordinate on that axis (<paramref name="original"/>, read via <see cref="RectEdgeCoordinate"/>)
    /// — overriding grid snap outright — exactly mirroring the general vertex-list case above.</summary>
    private long ComputeRectEdgePerpendicularOffset(LayoutShape original, int edgeIndex, long px, long py, bool suspendSnap)
    {
        if (!suspendSnap && _currentSnapCandidate is { } candidate && RectEdgeCoordinate(original, edgeIndex) is { } originalCoord)
        {
            long targetCoord = edgeIndex is 0 or 2 ? candidate.Y : candidate.X;
            return targetCoord - originalCoord;
        }

        double totalDx = px - _handleDragAnchorX, totalDy = py - _handleDragAnchorY;
        double raw = edgeIndex is 0 or 2 ? totalDy : totalDx;
        return LayoutSnapping.SnapValue(raw, Model.SnapDbu, suspendSnap);
    }

    /// <summary>The pre-drag coordinate of one Rect/RoundedRect edge, in the SAME 0=bottom(Y1)/
    /// 1=right(X2)/2=top(Y2)/3=left(X1) convention <see cref="LayoutShapeEditing.TranslateRectEdge"/>
    /// already uses — null for any other shape kind (a RectEdge drag never targets one).</summary>
    private static long? RectEdgeCoordinate(LayoutShape shape, int edgeIndex) => (shape, edgeIndex) switch
    {
        (RectShape r, 0) => r.Y1, (RectShape r, 1) => r.X2, (RectShape r, 2) => r.Y2, (RectShape r, 3) => r.X1,
        (RoundedRectShape rr, 0) => rr.Y1, (RoundedRectShape rr, 1) => rr.X2, (RoundedRectShape rr, 2) => rr.Y2, (RoundedRectShape rr, 3) => rr.X1,
        _ => null,
    };

    private double ComputeBulgeFromDrag(LayoutShape original, int edgeIndex, long px, long py)
    {
        var xy = LayoutShapeEditing.XyOf(original);
        int n = xy.Length / 2;
        bool closed = LayoutShapeEditing.IsClosed(original);
        int j = closed ? (edgeIndex + 1) % n : edgeIndex + 1;
        long x0 = xy[2 * edgeIndex], y0 = xy[2 * edgeIndex + 1];
        long x1 = xy[2 * j], y1 = xy[2 * j + 1];

        double dx = x1 - x0, dy = y1 - y0;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1e-9) return 0;
        double ux = dx / d, uy = dy / d;
        double nx = uy, ny = -ux; // SAME right-perpendicular convention as LayoutArc.FromBulge, so the
                                  // drag position and the resulting rendered arc agree on which side bulges.

        double mx = (x0 + x1) / 2.0, my = (y0 + y1) / 2.0;
        double h = (px - mx) * nx + (py - my) * ny; // signed distance of the drag point from the chord midpoint
        double bulge = 2.0 * h / d;                  // inverts LayoutArc.FromBulge's h = bulge*d/2

        // Dragging past the chord (h changes sign) flips the sweep sign by construction — no special
        // casing needed. Clamp only to guard against a runaway value very close to a full circle.
        return Math.Clamp(bulge, -50.0, 50.0);
    }

    private void CommitHandleDrag()
    {
        if (_handleDragMoved && _handleDragPreview is not null && _handleDragOriginal is not null)
        {
            var finalShape = FinalizeHandleDragShape(_handleDragPreview);
            Execute(new Commands.Layout.ReplaceShapeCommand(Model, _handleDragShapeIndex, _handleDragOriginal, finalShape));
            WarnIfSelfIntersecting(finalShape);
        }
        ResetHandleDragState();
    }

    private LayoutShape FinalizeHandleDragShape(LayoutShape preview)
    {
        // Rect/RoundedRect corner AND edge drags normalize (X1<X2, Y1<Y2) only NOW, at commit —
        // keeping the corner/edge-index-to-position mapping stable and simple throughout the whole
        // live preview (an edge dragged past its opposite edge is a well-defined "inside-out" rect
        // mid-drag, exactly like a corner drag).
        return (preview, _handleDragKind) switch
        {
            (RectShape r, HandleDragKind.RectCorner or HandleDragKind.RectEdge)         => LayoutShapeEditing.NormalizeRect(r),
            (RoundedRectShape rr, HandleDragKind.RectCorner or HandleDragKind.RectEdge) => LayoutShapeEditing.NormalizeRoundedRect(rr),
            _ => preview,
        };
    }

    private void WarnIfSelfIntersecting(LayoutShape shape)
    {
        // §5: allow freely during the drag; on release, flag (never block, never auto-repair).
        if (LayoutSelfIntersection.Test(shape, Technology))
            _messageSink?.Warning($"{ShapeTypeName(shape)} on layer {LayerDisplayName(shape.Layer)} self-intersects after this edit.");
    }

    private void ResetHandleDragState()
    {
        _handleDragKind = HandleDragKind.None;
        _handleDragOriginal = null;
        _handleDragPreview = null;
        _handleDragMoved = false;
    }

    // ── Edge-kind conversion (§4) — called from the canvas's right-click context menu ──────────

    /// <summary>Finds the edge nearest (wx,wy) on the single selected shape, within
    /// <paramref name="tolDbu"/> — the canvas's right-click handler uses this to decide whether/what
    /// conversion menu to show. Returns null when there is no single-shape selection, the shape has
    /// no edges, or nothing is within tolerance.</summary>
    public (int ShapeIndex, int EdgeIndex, EdgeKind CurrentKind)? FindEdgeForContextMenu(double wx, double wy, long tolDbu)
    {
        if (_selectedIndices.Count != 1 || _selectedInstanceIndices.Count != 0) return null;
        int shapeIndex = _selectedIndices[0];
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return null;
        var shape = Model.Shapes[shapeIndex];
        if (!LayoutShapeEditing.IsVertexListShape(shape)) return null;

        long px = (long)Math.Round(wx), py = (long)Math.Round(wy);
        int? edgeIndex = LayoutShapeEditing.FindEdgeLineHit(shape, px, py, tolDbu);
        if (edgeIndex is not { } ei) return null;

        var edges = LayoutShapeEditing.EdgesOf(shape);
        var kind = edges is not null && ei < edges.Count ? edges[ei].Kind : EdgeKind.Line;
        return (shapeIndex, ei, kind);
    }

    /// <summary>Converts one edge to Line/Arc/Cubic (§4) — one undo entry. Handles the Polygon→Curve
    /// promotion rule (R-L1d-3) internally via <see cref="LayoutShapeEditing.ConvertEdge"/>.</summary>
    public void ConvertEdge(int shapeIndex, int edgeIndex, EdgeKind newKind)
    {
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return;
        var shape = Model.Shapes[shapeIndex];
        var after = LayoutShapeEditing.ConvertEdge(shape, edgeIndex, newKind);
        Execute(new Commands.Layout.ReplaceShapeCommand(Model, shapeIndex, shape, after));
    }

    /// <summary>Finds the vertex nearest (wx,wy) on the single selected shape, within
    /// <paramref name="tolDbu"/> — the canvas's right-click handler uses this to offer a "Delete
    /// Vertex" menu item as an explicit, discoverable alternative to click-to-pick-then-press-Delete.
    /// Only a true vertex-list shape (Polygon/Curve/Path) has a removable vertex — a Rect/RoundedRect
    /// corner is a resize handle, not a vertex, so it is excluded here just like the Ctrl+click-insert
    /// gesture. Reuses the exact same handle hit-test/priority a drag would, so "the vertex you can
    /// right-click to delete" is always the same one a left-click-drag would grab.</summary>
    public (int ShapeIndex, int VertexIndex)? FindVertexForContextMenu(double wx, double wy, long tolDbu)
    {
        if (_selectedIndices.Count != 1 || _selectedInstanceIndices.Count != 0) return null;
        int shapeIndex = _selectedIndices[0];
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return null;
        var shape = Model.Shapes[shapeIndex];
        if (!LayoutShapeEditing.IsVertexListShape(shape)) return null;

        long px = (long)Math.Round(wx), py = (long)Math.Round(wy);
        var handles = LayoutHandles.Build(shape);
        var hit = LayoutHandleHitTest.HitTest(handles, px, py, tolDbu);
        return hit is { Kind: LayoutHandleKind.Vertex } handle ? (shapeIndex, handle.Index) : null;
    }

    private void ApplyClickSelection(int hitIndex, bool shift, bool ctrl)
    {
        if (ctrl)
        {
            SetSelection(_selectedIndices.Contains(hitIndex)
                ? _selectedIndices.Where(i => i != hitIndex)
                : _selectedIndices.Append(hitIndex), clearOtherKind: false);
        }
        else if (shift)
        {
            SetSelection(_selectedIndices.Contains(hitIndex)
                ? _selectedIndices
                : _selectedIndices.Append(hitIndex), clearOtherKind: false);
        }
        else
        {
            // A plain click on a shape that is already part of a MULTI-selection preserves the
            // whole selection — this is what makes "drag from inside any selected shape translates
            // the whole selection" true rather than collapsing the group to just the clicked member
            // before the drag even starts. brief-L3a-followups.md §2: "multi" now counts BOTH kinds
            // together — a shape that is part of a MIXED shape+instance selection also survives a
            // plain click on it, so a drag started there moves the whole mixed group. A click on
            // anything else (an unselected shape, or the sole member of a single-shape selection —
            // which still needs to replace-with-itself so cycling continues to work) replaces the
            // WHOLE selection (both kinds) with just the hit.
            bool totalMulti = _selectedIndices.Count + _selectedInstanceIndices.Count > 1;
            if (!(totalMulti && _selectedIndices.Contains(hitIndex)))
                SetSelection([hitIndex]);
        }
    }

    /// <summary>"Rect · M1 · 2 of 3" — what is selected plus where it sits in the click's own stack,
    /// so a user cycling through overlapping objects can see there is more underneath. Now says it for
    /// all three kinds, since all three cycle.</summary>
    private void UpdateSelectionStatusFromCycle()
    {
        if (_cycleCache.HasStack && _cycleCache.Stack.Count > 1
            && CurrentSinglePick() is { } pick
            && DescribePick(pick) is { Length: > 0 } what)
        {
            int pos = -1;
            for (int i = 0; i < _cycleCache.Stack.Count; i++) if (_cycleCache.Stack[i] == pick) { pos = i; break; }
            if (pos >= 0)
            {
                SelectionStatusText = $"{what} · {pos + 1} of {_cycleCache.Stack.Count}";
                return;
            }
        }
        SelectionStatusText = ComputeSelectionStatus(); SelectionChanged?.Invoke();
    }

    /// <summary>The one selected thing, when exactly one thing of exactly one kind is selected —
    /// which is the only state the "n of m" readout can describe. Null otherwise.</summary>
    private LayoutPick? CurrentSinglePick()
    {
        int total = _selectedIndices.Count + _selectedInstanceIndices.Count + _selectedRulerIndices.Count;
        if (total != 1) return null;
        if (_selectedIndices.Count == 1) return new LayoutPick(LayoutPickKind.Shape, _selectedIndices[0]);
        if (_selectedInstanceIndices.Count == 1) return new LayoutPick(LayoutPickKind.Instance, _selectedInstanceIndices[0]);
        return new LayoutPick(LayoutPickKind.Ruler, _selectedRulerIndices[0]);
    }

    private string DescribePick(LayoutPick pick) => pick.Kind switch
    {
        LayoutPickKind.Shape when pick.Index >= 0 && pick.Index < Model.Shapes.Count =>
            $"{ShapeTypeName(Model.Shapes[pick.Index])} · {LayerDisplayName(Model.Shapes[pick.Index].Layer)}",
        LayoutPickKind.Instance => ComputeInstanceSelectionStatus(),
        LayoutPickKind.Ruler    => ComputeRulerSelectionStatus(),
        _                       => "",
    };

    /// <summary>True while the current move drag is a lone POINT-LIKE shape — today, an EM port —
    /// which geometry snap may attract to an absolute target the same way a grab-role drag can.
    ///
    /// <para><b>Owner report, 2026-08-09: "the port won't snap until it's over metal. I'd like it to
    /// snap to the spot even while dragging over white space, if it's within the threshold."</b>
    /// Target attraction was gated on <see cref="_snapDragActive"/>, which is set only when the PRESS
    /// itself landed on a snap marker — and a <c>LabelShape</c> contributes no snap features, so a
    /// port pressed over empty space began an ordinary body drag and geometry snap never engaged for
    /// the rest of the gesture. Over metal the press happened to find the CONDUCTOR's own feature, so
    /// snap worked there and nowhere else: exactly the reported asymmetry.</para>
    ///
    /// <para><b>Why a port may do this when an ordinary shape may not.</b> R-cmb-4/5's gate exists so
    /// a body drag keeps snapping the DELTA — an off-grid shape must not have its internal geometry
    /// re-quantised by being moved (R-L1c-3). A port is a single anchor point: it HAS no internal
    /// geometry to preserve, and landing exactly on a conductor's corner or edge midpoint is the
    /// entire reason it is being dragged. So the absolute branch is not a relaxation of that rule, it
    /// is the same rule with nothing left for it to protect.</para></summary>
    private bool _pointSnapDragActive;

    /// <summary>True while the dragged lone port is one the active <c>.cem</c> drives as an INTERNAL
    /// port — the one port the geometry-snap edge rule leaves alone. See <see cref="BeginMoveDrag"/>.
    /// </summary>
    private bool _portDragIsTypedInternal;

    /// <summary>
    /// A port's pick region for THIS document — the mark it draws, plus padding.
    ///
    /// <para><b>Why the view model owns this rather than the hit test.</b> The region needs two
    /// things the hit test cannot reach on its own: the conductor beneath the label (which needs the
    /// resolved technology and, for an instance, the base directory) and the port's TYPE. This is the
    /// one place both are in hand, and it is the same pair the RENDERER is handed for the selection
    /// outline — so what is highlighted and what responds to a click are the same rectangle by
    /// construction.</para>
    /// </summary>
    /// <summary>The conductor under a point, remembered until the model changes — a port's pick region is asked for
    /// on every click, hover and drag step, and each answer is a polygon union (<see cref="LayoutConductorCache"/>).</summary>
    private readonly LayoutConductorCache _conductorCache = new();

    private Bbox PortMarkerRegion(LabelShape label)
    {
        var conductorAt = _conductorCache.LookupFor(Model, DrawTechnology, InstanceBaseDir);
        var hint = LayoutPortDirection.Resolve(conductorAt, label);

        // The label's own type when it states one, the SAME inference the renderer makes when it
        // does not — so the rectangle that highlights a port and the rectangle that responds to a
        // click stay one rectangle (PortHint.Interior).
        bool atAnchor = hint is { } h
                        && LayoutPortDirection.MarkAtAnchor(
                               label.PortKind ?? LayoutPortDirection.InferredKind(h), h);

        return LayoutHitTest.PortPickBbox(label, hint, atAnchor: atAnchor, DrawTechnology, Model.DbuPerMicron);
    }

    // ── THE PORT'S OWN TYPE, EDITED FROM THE DRAWING (owner request, 2026-09-14) ────────────────

    /// <summary>The index of the port label a right-click at <paramref name="wx"/>/<paramref
    /// name="wy"/> landed on, or null. <b>Uses the port's own pick region</b>
    /// (<see cref="PortMarkerRegion"/>) rather than a plain label box, so the menu appears for
    /// exactly the presses that select the port — including an edge port's bar-and-arrow out at the
    /// conductor end, which is nowhere near the label's anchor.</summary>
    /// <summary>
    /// R-dfr33-1-2 — the full name of the port under the pointer, when it is one of
    /// <paramref name="candidates"/> (the ports whose name the last frame shortened to its number or left out),
    /// or null. Only those are examined, so a hover over a layout whose names all fit costs nothing.
    /// </summary>
    internal string? PortNameTipAt(double wx, double wy, long tolDbu, IReadOnlyList<int> candidates)
    {
        long x = (long)Math.Round(wx), y = (long)Math.Round(wy);
        long tol = Math.Max(tolDbu, 0);
        foreach (int i in candidates)
        {
            if (i < 0 || i >= Model.Shapes.Count || Model.Shapes[i] is not LabelShape { IsPort: true } port) continue;
            var bb = PortMarkerRegion(port);
            if (!bb.IsEmpty && x >= bb.MinX - tol && x <= bb.MaxX + tol && y >= bb.MinY - tol && y <= bb.MaxY + tol)
                return port.Text;
        }
        return null;
    }

    public int? FindPortForContextMenu(double wx, double wy, long tolDbu)
    {
        long x = (long)Math.Round(wx), y = (long)Math.Round(wy);
        long tol = Math.Max(tolDbu, 0);

        int? best = null;
        double bestArea = double.MaxValue;
        for (int i = 0; i < Model.Shapes.Count; i++)
        {
            if (Model.Shapes[i] is not LabelShape { IsPort: true } port) continue;
            var bb = PortMarkerRegion(port);
            if (bb.IsEmpty) continue;
            if (x < bb.MinX - tol || x > bb.MaxX + tol || y < bb.MinY - tol || y > bb.MaxY + tol) continue;

            // Smallest wins, exactly as the conductor lookup does: two ports whose generous pick
            // regions overlap should resolve to the one the user was actually pointing at.
            double area = (double)(bb.MaxX - bb.MinX + 1) * (bb.MaxY - bb.MinY + 1);
            if (area >= bestArea) continue;
            bestArea = area;
            best = i;
        }
        return best;
    }

    /// <summary>What the port at <paramref name="shapeIndex"/> currently IS — stated on the label, or
    /// inferred from the artwork under it. The one call the renderer makes, so the menu's tick is on
    /// the row the drawing is showing.</summary>
    public PlanarPortKind PortKindAt(int shapeIndex)
    {
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return PlanarPortKind.Edge;
        if (Model.Shapes[shapeIndex] is not LabelShape { IsPort: true } port) return PlanarPortKind.Edge;
        return LayoutPortDirection.KindOf(
            LayoutConductorLookup.LookupFor(Model, DrawTechnology, InstanceBaseDir), port);
    }

    /// <summary>
    /// <b>Sets a port's TYPE — the one edit, called from three places.</b> The layout's port context
    /// menu, the Properties Inspector, and the EM setup panel's own port list all land here, because
    /// the type lives on the label (<see cref="LabelShape.PortKind"/>) and an editor of it is just an
    /// editor of a field. One undo entry, on the LAYOUT's stack, which is where a user looks for the
    /// undo of a change they made to the drawing.
    ///
    /// <para><c>Updated</c>, not <c>Full</c>: it changes neither the shape list's content nor its
    /// order, so nothing downstream has to rebuild.</para>
    /// </summary>
    public void SetPortKind(int shapeIndex, PlanarPortKind kind)
    {
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return;
        if (Model.Shapes[shapeIndex] is not LabelShape { IsPort: true } port) return;
        if (port.PortKind == kind) return;                 // no-change guard: no undo entry

        Execute(new Commands.Layout.SetShapeFieldCommand<PlanarPortKind?>(
            Model, $"Set {DescribePortKind(kind)} port type", port.PortKind, kind,
            v => port.PortKind = v, LayoutChangeInfo.Updated([shapeIndex])));
        RebuildOverlay();
    }

    /// <summary>Writes one port's De-embed distance onto its label, DBU, null for none: one undo entry.</summary>
    public void SetPortDeembed(int shapeIndex, long? distance)
    {
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return;
        if (Model.Shapes[shapeIndex] is not LabelShape { IsPort: true } port || port.PortDeembed == distance) return;

        Execute(new Commands.Layout.SetShapeFieldCommand<long?>(Model, "De-embed distance", port.PortDeembed, distance,
            v => port.PortDeembed = v, LayoutChangeInfo.Updated([shapeIndex])));
        RebuildOverlay();
    }

    /// <summary>The user's words for a port type — said once, so the menu, the inspector and the undo
    /// entry cannot drift apart.</summary>
    public static string DescribePortKind(PlanarPortKind kind) => kind switch
    {
        PlanarPortKind.Internal         => "internal (to ground)",
        PlanarPortKind.InternalDeltaGap => "internal delta gap",
        _                               => "edge",
    };

    private void BeginMoveDrag(long px, long py)
    {
        if (_selectedIndices.Count == 0 && _selectedInstanceIndices.Count == 0 && _selectedRulerIndices.Count == 0) return;
        _selectDragKind = SelectDragKind.Move;

        // A lone port anchors the drag at its OWN anchor rather than at the raw click, so what lands
        // on the snap target is the port itself — not wherever within its pick region the user
        // happened to press. (The pick region is deliberately generous; see LayoutHitTest.)
        _pointSnapDragActive = false;
        _portDragIsTypedInternal = false;
        if (!_snapDragActive && _selectedInstanceIndices.Count == 0 && _selectedIndices.Count == 1)
        {
            int i = _selectedIndices[0];
            if (i >= 0 && i < Model.Shapes.Count && Model.Shapes[i] is LabelShape { IsPort: true } port)
            {
                _pointSnapDragActive = true;
                px = port.X; py = port.Y;

                // …but a port TYPED as internal is never pulled to the metal's boundary by the edge
                // rule below. Its whole reason for existing is to sit in the middle of a conductor —
                // a delta gap dragged onto the edge is not a delta gap any more — and a STATED type
                // outranks an inference either way (owner, 2026-09-09). The edge rule is for the
                // ports nothing has stated, which is every port in a layout nobody has typed.
                _portDragIsTypedInternal = port.PortKind is { } k && k != PlanarPortKind.Edge;
            }
        }

        _moveAnchorX = px; _moveAnchorY = py;
        _moveLiveDx = 0; _moveLiveDy = 0;
        _moveHasMoved = false;
        _groundViaFollowers = null;
        _bodySnapSource = null;   // R-dfr22-3-1: re-read for this drag's own selection
    }

    // ── The COMPANION move (owner, 2026-08-27) ────────────────────────────────────────────────────
    //
    // A layout view can host an OVERLAY that owns a selection of its own — wBond's wires. Select a
    // pad and a bond wire together and drag, and only one of them moved: whichever half owned the
    // press consumed it and the other half never heard about the gesture.
    //
    // The canvas is the one object that holds both, so it mediates, exactly as it already does for
    // the companion MARQUEE: whichever half owns the press drives, and the canvas pushes that half's
    // own delta into the other. ONE delta, from ONE snap decision — the two halves of a selection
    // drifting apart by a snap step is the failure this shape is chosen to make impossible.
    //
    // These three are the receiving end. They deliberately reuse the ordinary move drag's state and
    // its commit, so a companion move IS a move: the same preview, the same snap-free delta, the same
    // one-undo-entry CompositeCommand across all three channels.

    /// <summary>True while a move drag is live and has something to report — the delta the OVERLAY
    /// must follow when the layout editor is the half that owns the press.</summary>
    public (long Dx, long Dy)? MoveDragDelta =>
        _selectDragKind == SelectDragKind.Move && _moveHasMoved ? (_moveLiveDx, _moveLiveDy) : null;

    /// <summary>Whether this drag will COPY rather than move — so a companion follows it as a copy.</summary>
    public bool MoveDragIsDuplicate => _selectDragKind == SelectDragKind.Move && DuplicateDragArmed;

    /// <summary>
    /// Arms a move of the layout's own selection, driven by a gesture the OVERLAY owns. Does nothing
    /// when the layout has nothing selected, which is the ordinary case and must stay free.
    /// </summary>
    public void BeginCompanionMove()
    {
        if (_selectDragKind != SelectDragKind.None) return;   // the layout is already driving
        if (_selectedIndices.Count == 0 && _selectedInstanceIndices.Count == 0
            && _selectedRulerIndices.Count == 0) return;

        // A press that newly selected something in the OTHER half means "just that" — this half's
        // selection is stale: it must not ride along, and a plain click on a wire deselects it, as it
        // would any other selected thing. See LastPressResolvedNewSelection.
        if (CompanionPressResolvedNewSelection)
        {
            SetSelection([]);
            _cycleCache.Clear();
            return;
        }

        _selectDragKind = SelectDragKind.Move;
        _moveAnchorX = 0; _moveAnchorY = 0;
        _moveLiveDx = 0; _moveLiveDy = 0;
        _moveHasMoved = false;
        _groundViaFollowers = null;
        _companionMove = true;
    }

    /// <summary>Set by the host before <see cref="BeginCompanionMove"/>: whether the press that is
    /// arming this companion resolved a NEW selection in the half that owns it.</summary>
    public bool CompanionPressResolvedNewSelection { get; set; }

    /// <summary>True when the live move drag was armed by the overlay rather than by a press on the
    /// layout — read so the pointer handlers do not also recompute the delta from a cursor that is
    /// driving the other half.</summary>
    private bool _companionMove;

    /// <summary>The overlay's own delta, in DBU, absolute from ITS press. Applied verbatim: it is
    /// already the snapped answer that half committed to, and re-snapping it here is exactly how the
    /// two halves of one selection would end up a step apart.</summary>
    public void CompanionMoveTo(long dxDbu, long dyDbu)
    {
        if (!_companionMove) return;
        if (dxDbu == _moveLiveDx && dyDbu == _moveLiveDy) return;

        _moveLiveDx = dxDbu; _moveLiveDy = dyDbu;
        _moveHasMoved = true;
        RebuildOverlay();
    }

    /// <summary>Arms or disarms the copy on a companion move, following the overlay's own Alt.</summary>
    public void SetCompanionMoveDuplicate(bool duplicating)
    {
        if (_companionMove) SetDuplicateDragArmed(duplicating);
    }

    /// <summary>Commits the companion move — through the SAME <see cref="CommitMoveDrag"/> /
    /// <see cref="CommitDuplicateDrag"/> the pointer path uses, so it is one undo entry covering
    /// every channel.</summary>
    public void CommitCompanionMove()
    {
        if (!_companionMove) return;
        _companionMove = false;
        _selectDragKind = SelectDragKind.None;

        if (DuplicateDragArmed) CommitDuplicateDrag();
        else CommitMoveDrag();

        RebuildOverlay();
    }

    /// <summary>Abandons it with nothing committed — the overlay's gesture was cancelled.</summary>
    public void CancelCompanionMove()
    {
        if (!_companionMove) return;
        _companionMove = false;
        _selectDragKind = SelectDragKind.None;
        _moveLiveDx = 0; _moveLiveDy = 0; _moveHasMoved = false;
        SetDuplicateDragArmed(false);
        RebuildOverlay();
    }

    private void BeginMarquee(long px, long py, bool shift, bool ctrl)
    {
        _selectDragKind = SelectDragKind.Marquee;
        _selectPressWX = px; _selectPressWY = py;
        _marqueeCurX = px; _marqueeCurY = py;
        _marqueeAdd = shift;
        _marqueeToggle = ctrl;
        _marqueeBaseSelection = _selectedIndices.ToList();
        _marqueeBaseInstanceSelection = _selectedInstanceIndices.ToList();
        _marqueeBaseRulerSelection = _selectedRulerIndices.ToList();
        _marqueeLastComputedCorner = null;
        ComputeMarqueeSelection(px, py);
        _marqueeLastComputedCorner = (px, py);
        UpdateMarqueeSelectionStatus();
        RebuildOverlay();
    }

    /// <summary>R-L1i-1, extended to instances by brief-L3a-followups.md §2/R-fix-3: the ONE hit
    /// computation shared by the live preview (called every qualifying pointer move) and the commit
    /// (called once at release, via <see cref="CommitMarquee"/>) — if the preview computed hits
    /// differently from the commit, the highlight would lie about the outcome. Shapes and instances
    /// are candidates from the SAME combined L2b/R-L3a-4 tree query (one query, not two — R-fix-3);
    /// each kind's own Shift(add)/Ctrl(toggle)/plain(replace) combination against its own base
    /// selection is identical to L1i's original rule, just run once per kind (<see
    /// cref="CombineMarqueePreview"/>) so a Ctrl-drag un-highlights an already-selected INSTANCE
    /// exactly like it already un-highlights an already-selected shape. "Arrays are one object": an
    /// instance candidate's bbox is <see cref="CellHierarchy.InstanceBbox"/> — the WHOLE array-expanded
    /// extent, never a per-placement one — so a marquee touching ANY cell of a 50×50 array selects the
    /// array as a unit. Mutates <see cref="_marqueePreview"/>/<see cref="_marqueeInstancePreview"/>
    /// (never <c>_selectedIndices</c>/<c>_selectedInstanceIndices</c> — R-L1i-2). Returns the shape
    /// preview list for callers that only need that half (kept for source-compat with L1i's own
    /// shape-only call sites); read <see cref="_marqueeInstancePreview"/> directly for the other.</summary>
    private List<int> ComputeMarqueeSelection(long curX, long curY)
    {
        MarqueeRecomputeCount++;

        bool leftToRight = curX >= _selectPressWX;
        long minX = Math.Min(_selectPressWX, curX), maxX = Math.Max(_selectPressWX, curX);
        long minY = Math.Min(_selectPressWY, curY), maxY = Math.Max(_selectPressWY, curY);
        var marqueeBb = new Bbox(minX, minY, maxX, maxY);

        _marqueeHitsScratch.Clear();
        _marqueeInstanceHitsScratch.Clear();

        // Rulers are NOT in the spatial index (§9B.11 — tens of them, not 500,000), so they are
        // scanned directly rather than queried; the enclose/crossing predicate is §6.2's own.
        _marqueeRulerHitsScratch.Clear();
        _marqueeRulerHitsScratch.AddRange(LayoutRulerHitTest.Marquee(Model, marqueeBb, leftToRight));

        // L2b/R-L3a-4: the R-tree query is an INTERSECT test against a possibly-larger-than-exact
        // conservative bbox — a safe superset for BOTH enclose and crossing mode, since containment
        // implies intersection. The candidates below still get the EXACT SAME predicate applied
        // afterward (LayoutGeometry.BboxOf for a shape, CellHierarchy.InstanceBbox for an instance), so
        // the index only changes which candidates are CONSIDERED, never the decision (R-L2b-3) — a
        // candidate whose conservative bbox intersects but whose real bbox does not simply fails the
        // check below, exactly as it would have failed a linear scan.
        Bbox InstanceBboxFor(LayoutInstance inst) => CellHierarchy.InstanceBbox(inst, InstanceBaseDir);
        foreach (var entry in Model.SpatialIndex.QueryIntersecting(
            Model.Shapes, Model.Instances, InstanceBboxFor, CellLayoutResolver.Generation, marqueeBb))
        {
            if (entry.Kind == SpatialEntryKind.Shape)
            {
                var shape = Model.Shapes[entry.Index];
                var def = ResolveLayerDef(shape.Layer);
                if (!def.Visible || !def.Selectable) continue; // gate 8: hidden/non-selectable never previewed
                if (!PortRowAllowsPick(shape)) continue;       // R-dfr33-1-1: the Ports row, off
                if (shape.Locked && !LockedSelection.Selectable) continue;

                var bb = LayoutGeometry.BboxOf(shape);
                if (bb.IsEmpty) continue;

                bool matches = leftToRight
                    ? bb.MinX >= marqueeBb.MinX && bb.MaxX <= marqueeBb.MaxX && bb.MinY >= marqueeBb.MinY && bb.MaxY <= marqueeBb.MaxY
                    : bb.Intersects(marqueeBb);
                if (matches) _marqueeHitsScratch.Add(entry.Index);
            }
            else
            {
                if (entry.Index < 0 || entry.Index >= Model.Instances.Count) continue;
                if (Model.Instances[entry.Index].Locked && !LockedSelection.Selectable) continue;
                if (!ChipRowAllowsPick(Model.Instances[entry.Index])) continue;
                var bb = InstanceBboxFor(Model.Instances[entry.Index]);
                if (bb.IsEmpty) continue;

                bool matches = leftToRight
                    ? bb.MinX >= marqueeBb.MinX && bb.MaxX <= marqueeBb.MaxX && bb.MinY >= marqueeBb.MinY && bb.MaxY <= marqueeBb.MaxY
                    : bb.Intersects(marqueeBb);
                if (matches) _marqueeInstanceHitsScratch.Add(entry.Index);
            }
        }

        CombineMarqueePreview(_marqueePreview, _marqueeBaseSelection, _marqueeHitsScratch);
        CombineMarqueePreview(_marqueeInstancePreview, _marqueeBaseInstanceSelection, _marqueeInstanceHitsScratch);
        CombineMarqueePreview(_marqueeRulerPreview, _marqueeBaseRulerSelection, _marqueeRulerHitsScratch);

        return _marqueePreview;
    }

    /// <summary>The Shift(add)/Ctrl(toggle)/plain(replace) combination against a base selection —
    /// factored out of the old single-kind <see cref="ComputeMarqueeSelection"/> body so it runs
    /// IDENTICALLY for shapes and instances (R-fix-3: "the … Shift/Ctrl combination against the base
    /// selection are unchanged"). Writes into <paramref name="preview"/> in place.</summary>
    private void CombineMarqueePreview(List<int> preview, List<int> baseSelection, List<int> hits)
    {
        preview.Clear();
        if (_marqueeToggle)
        {
            preview.AddRange(baseSelection);
            foreach (var h in hits)
            {
                int existing = preview.IndexOf(h);
                if (existing >= 0) preview.RemoveAt(existing);
                else preview.Add(h);
            }
        }
        else if (_marqueeAdd)
        {
            preview.AddRange(baseSelection);
            foreach (var h in hits)
                if (!preview.Contains(h)) preview.Add(h);
        }
        else
        {
            preview.AddRange(hits);
        }
    }

    private void UpdateMarqueeSelectionStatus()
    {
        var parts = new List<string>(3);
        if (_marqueePreview.Count > 0) parts.Add($"{_marqueePreview.Count} shape{(_marqueePreview.Count == 1 ? "" : "s")}");
        if (_marqueeInstancePreview.Count > 0) parts.Add($"{_marqueeInstancePreview.Count} instance{(_marqueeInstancePreview.Count == 1 ? "" : "s")}");
        if (_marqueeRulerPreview.Count > 0) parts.Add($"{_marqueeRulerPreview.Count} ruler{(_marqueeRulerPreview.Count == 1 ? "" : "s")}");
        SelectionStatusText = parts.Count == 0 ? "" : string.Join(" + ", parts);
    }

    /// <summary>Escape (or any other abandonment of an in-progress marquee, e.g. the pointer button
    /// being released off-canvas) must clear both previews and restore the status readout WITHOUT
    /// touching <c>_selectedIndices</c>/<c>_selectedInstanceIndices</c> — neither field was ever
    /// written during the drag (R-L1i-2), so simply recomputing the combined status from them is
    /// correct.</summary>
    private void CancelMarqueeIfActive()
    {
        if (_selectDragKind != SelectDragKind.Marquee) return;
        _marqueePreview.Clear();
        _marqueeInstancePreview.Clear();
        _marqueeRulerPreview.Clear();
        _marqueeLastComputedCorner = null;
        SelectionStatusText = ComputeSelectionStatus(); SelectionChanged?.Invoke();
    }

    private void HandleSelectMove(double wx, double wy, bool leftDown, KeyModifiers mods, long tolDbu, long pixelDbu = 0, long snapTolDbu = 0,
                                  long gripLockTolDbu = 0)
    {
        long px = (long)Math.Round(wx), py = (long)Math.Round(wy);

        // R-pch-12: ALT IS SPENT BY THE PRESS THAT LOCKED THIS DRAG. Stripped here, at the one place
        // modifiers enter the move path, so everything downstream — UpdateSnapMarker's own R-snp-11
        // suppression as much as the grip solver's — sees the same answer. Doing it at the two call
        // sites instead would leave the geometry-snap QUERY suppressed while the solver believed snap
        // was on, and the grip would silently only ever reach the grid: exactly the workflow (grab the
        // grip, snap it to a real feature) that grip-lock exists to make reliable.
        if (_pcellHandleDrag is { Locked: true }) mods &= ~KeyModifiers.Alt;

        if (_cycleCache.HasStack)
        {
            long thresh = Math.Max(tolDbu, 1);
            if (Math.Abs(_cycleCache.ClickX - px) > thresh || Math.Abs(_cycleCache.ClickY - py) > thresh)
                _cycleCache.Clear();
        }

        if (_snapCycleCache.HasStack)
        {
            long snapThresh = Math.Max(snapTolDbu, 1);
            if (Math.Abs(_snapCycleCache.ClickX - px) > snapThresh || Math.Abs(_snapCycleCache.ClickY - py) > snapThresh)
                _snapCycleCache.Clear();
        }

        // brief-snap-distance-and-geometry-snap.md: recomputes the marker/target candidate for THIS
        // tick — during an idle hover this is the click-through marker (R-snp-8); during an active
        // Move drag with a snap grab in progress, it's the live TARGET the grab point is currently
        // attracted to (§2.3's "target" role), searched near the raw cursor so the grab point tracks
        // it exactly once found.
        UpdateSnapMarker(px, py, mods, snapTolDbu, pixelDbu);

        if (_designatorDrag is not null)
        {
            if (!leftDown) { CancelDesignatorDrag(); return; }
            UpdateDesignatorDrag(px, py);
            return;
        }

        if (_pcellHandleDrag is not null)
        {
            if (!leftDown) { ResetPCellHandleDragState(); RebuildOverlay(); return; }
            // R-dup-2: no modifier suspends snap on a grip drag any more. R-pch-12's own carve-out
            // (Alt spent by a locked press) is therefore moot and gone with it — the grid and
            // geometry toggles, F9 and S/F3, are how snapping is turned off now.
            UpdatePCellHandleDrag(px, py, suspendSnap: false);
            return;
        }

        if (_scaleDragKind != ScaleDragKind.None)
        {
            if (!leftDown) { ResetScaleDragState(); RebuildOverlay(); return; }
            UpdateScaleDragPreview(px, py);
            return;
        }

        if (_rulerEndpointDrag is not null)
        {
            if (!leftDown) { CancelRulerEndpointDrag(); RebuildOverlay(); return; }
            UpdateRulerEndpointDrag(wx, wy, mods, snapTolDbu);
            return;
        }

        if (_handleDragKind != HandleDragKind.None)
        {
            if (!leftDown) { ResetHandleDragState(); RebuildOverlay(); return; }
            var preview = BuildHandleDragPreview(px, py, suspendSnap: false);   // R-dup-2
            if (preview is not null) { _handleDragPreview = preview; _handleDragMoved = true; }
            RebuildOverlay();
            return;
        }

        if (!leftDown)
        {
            if (_selectDragKind != SelectDragKind.None)
            {
                CancelMarqueeIfActive();
                _selectDragKind = SelectDragKind.None;
                _moveLiveDx = 0; _moveLiveDy = 0; _moveHasMoved = false;
                _snapDragActive = false;
                _pointSnapDragActive = false;
                SetDuplicateDragArmed(false);   // R-dup-1: an abandoned drag disarms with everything else
            }
            // brief-geometry-snap-followups.md R-snpf-7/8: this is the plain-hover path (no button
            // down, no drag). UpdateSnapMarker above already ran the query and refreshed
            // _currentSnapCandidate for THIS cursor position — but RebuildOverlay() is what pushes it
            // into Overlay.SnapMarker for the renderer to actually draw. The ORIGINAL code only called
            // it inside the "a drag just ended" branch above, so a plain hover-only move recomputed the
            // candidate and then silently discarded it — the query ran (SnapQueryRunCount incremented)
            // but nothing was ever drawn. Call unconditionally so hover shows a marker exactly like
            // every other per-tick recompute in this method already does.
            //
            // R-pch-12: and this is where a grip learns it is under the cursor. Hover is the ONLY tick
            // that can announce which gesture the next press will produce, so it runs on the same path
            // the snap marker already uses rather than waiting for the press to decide.
            UpdatePCellHandleHover(px, py, tolDbu, gripLockTolDbu, (mods & KeyModifiers.Alt) != 0);
            UpdateShapeHandleHover(px, py, tolDbu);
            RebuildOverlay();
            return;
        }

        // A press on a locked item becomes a marquee from the press point once it is a drag, not a click — the same
        // marquee empty canvas starts, so it replaces the selection unless Shift or Ctrl was held.
        if (_selectDragKind == SelectDragKind.LockedPress)
        {
            if (Math.Abs(px - _lockedPressX) <= tolDbu && Math.Abs(py - _lockedPressY) <= tolDbu) return;
            if (!_lockedPressShift && !_lockedPressCtrl) SetSelection([]);
            BeginMarquee(_lockedPressX, _lockedPressY, _lockedPressShift, _lockedPressCtrl);
        }

        switch (_selectDragKind)
        {
            case SelectDragKind.Move:
            {
                // R-dup-1/R-dup-3: both drag modifiers are read LIVE, every tick, and neither is
                // latched at press — a user decides mid-drag that they wanted a copy, or that the
                // move should stay on one axis, and both must take effect without restarting the
                // gesture. Alt arming a duplicate rebuilds the overlay into a ghost (see
                // RebuildOverlay) rather than changing anything about the delta.
                SetDuplicateDragArmed((mods & KeyModifiers.Alt) != 0);
                _moveSnapTolDbu = snapTolDbu;
                RecomputeMoveDelta(px, py, (mods & KeyModifiers.Shift) != 0);
                RebuildOverlay();
                break;
            }

            case SelectDragKind.Marquee:
            {
                _marqueeCurX = px; _marqueeCurY = py;

                // Perf: skip the O(shapes) recompute when the rectangle has not moved by at least one
                // device pixel — pointer moves arrive far faster than the rectangle meaningfully
                // changes (gate 9). pixelDbu <= 0 (the default, e.g. any caller/test that doesn't pass
                // it) always recomputes — a safe, conservative fallback.
                long thresh = Math.Max(pixelDbu, 0);
                bool moved = _marqueeLastComputedCorner is not { } last
                    || Math.Abs(last.X - px) >= thresh || Math.Abs(last.Y - py) >= thresh;

                if (moved)
                {
                    ComputeMarqueeSelection(px, py);
                    _marqueeLastComputedCorner = (px, py);
                    UpdateMarqueeSelectionStatus();
                }
                RebuildOverlay();
                break;
            }
        }
    }

    private void HandleSelectRelease(double wx, double wy)
    {
        long px = (long)Math.Round(wx), py = (long)Math.Round(wy);

        if (_designatorDrag is not null)
        {
            CommitDesignatorDrag();
            return;
        }

        if (_pcellHandleDrag is not null)
        {
            CommitPCellHandleDrag();
            RebuildOverlay();
            return;
        }

        if (_scaleDragKind != ScaleDragKind.None)
        {
            CommitScaleDragFromPointer();
            RebuildOverlay();
            return;
        }

        if (_rulerEndpointDrag is not null)
        {
            CommitRulerEndpointDrag();
            return;
        }

        if (_handleDragKind != HandleDragKind.None)
        {
            CommitHandleDrag();
            RebuildOverlay();
            return;
        }

        switch (_selectDragKind)
        {
            case SelectDragKind.Move:
                if (DuplicateDragArmed) CommitDuplicateDrag();
                else CommitMoveDrag();
                break;
            case SelectDragKind.Marquee:
                CommitMarquee(px, py);
                break;
        }

        _selectDragKind = SelectDragKind.None;
        RebuildOverlay();
    }

    /// <summary>brief-snap-distance-and-geometry-snap.md §2.7/R-snp-7: the Move-drag delta computation,
    /// factored out of <c>HandleSelectMove</c>'s own switch case so <c>RecomputeSnapStateImmediate</c>
    /// (Snap.cs) can re-run it when a toggle flips mid-drag — a toggle must update the COMMITTED live
    /// delta, not just the rendered marker, or "recomputes immediately" would only be true visually.
    /// Target role (§2.3) lands the grab point exactly on the currently-attracted feature, overriding
    /// grid snap for this tick; otherwise falls back to ordinary grid-snapped delta.
    /// <para/>
    /// brief-snap-combobox-and-consistency.md R-cmb-4/5: gated on <see cref="_snapCandidateIsRealTarget"/>,
    /// NOT merely on <c>_currentSnapCandidate is not null</c> — the owner-follow-up "marker stays
    /// visible throughout a grab-role drag" fix made <see cref="_currentSnapCandidate"/> hold a
    /// SYNTHETIC echo of the originally-grabbed feature (tracking the raw, unsnapped cursor) whenever
    /// nothing real is nearby, so a candidate is non-null for the ENTIRE grab-role drag regardless of
    /// whether anything is actually in range. Using that alone here made the absolute-position branch
    /// win for the whole gesture, permanently defeating grid snap — geometry snap must override grid
    /// snap only when it genuinely has a real feature to offer, never merely because the mode is
    /// enabled. <see cref="_snapCandidateIsRealTarget"/> is true ONLY for a real
    /// <see cref="LayoutSnapQuery.FindCandidates"/> hit, never for the synthetic marker-persistence
    /// fallback, so the two concerns (what to DRAW vs. what to SNAP the position to) stay independent.</summary>
    private void RecomputeMoveDelta(long px, long py, bool ortho)
    {
        var (gridDx, gridDy) = GridSnappedDrag(px, py, suspend: false);

        // R-dup-3: Shift constrains the move to one axis, measured from where the drag STARTED — the
        // schematic editor's own ApplyDragAxisLock, in DBU.
        //
        // The axis is chosen from the CURSOR's own travel, never from wherever a snap target happens
        // to lie (R-dup-4). Those differ: drag mostly rightwards past a feature that sits well above,
        // and picking the axis from the target would lock the drag to the vertical the user never
        // asked for. The user's direction decides which axis is free; the target only decides how far
        // along it to go.
        bool lockX = ortho && Math.Abs(gridDy) >= Math.Abs(gridDx);   // predominantly vertical
        bool lockY = ortho && !lockX;                                  // predominantly horizontal

        long dx, dy;
        if ((_snapDragActive || _pointSnapDragActive)
            && _snapCandidateIsRealTarget && _currentSnapCandidate is { } target)
        {
            dx = target.X - _moveAnchorX;
            dy = target.Y - _moveAnchorY;
        }
        else
        {
            (dx, dy) = (gridDx, gridDy);

            // R-dfr22-3-1: a drag started on a BODY rather than a marker snaps its pins and edges to what it
            // comes to rest against — the gap a line dragged beside a tee used to land with.
            if (!_snapDragActive && !_pointSnapDragActive && GeometrySnapEnabled && _selectDragKind == SelectDragKind.Move)
                TryBodySnap(ref dx, ref dy, _moveSnapTolDbu);
        }

        // ── A DRAGGED PORT REACHES THE EDGE TOO, NOT ONLY A PLACED ONE ──────────────────────────
        //
        // Owner, 2026-09-09: "when geometry snap is on, the port should be snapping to the edge for
        // placement and for drags." The same rule TryBuildPortPlacement applies, for the same two
        // reasons: the attraction above is a TOLERANCE query and answers nothing mid-metal, and where
        // it does answer the answer need not be on the boundary at all. A no-op once the point is on
        // the outline, so a drop attracted to a corner or an end face is left exactly where it landed.
        //
        // Before the ortho lock, so Shift still composes with it exactly as it does with an attracted
        // target: the port reaches the edge along the free axis and does not budge on the locked one.
        if (_pointSnapDragActive && !_portDragIsTypedInternal && GeometrySnapEnabled)
        {
            var portConductorAt = _conductorCache.LookupFor(Model, DrawTechnology, InstanceBaseDir);
            long lx = _moveAnchorX + dx, ly = _moveAnchorY + dy;
            if (portConductorAt(lx, ly, null) is { } onMetal
                && LayoutPortDirection.NearestBoundaryPoint(onMetal, lx, ly) is { } edge)
            {
                dx = edge.X - _moveAnchorX;
                dy = edge.Y - _moveAnchorY;
            }
        }

        // R-dup-4 (owner, 2026-08-27): geometry snap KEEPS WORKING under Shift. Zeroing the locked
        // axis after the attraction is what makes the two compose — the grabbed point lands exactly on
        // the target's coordinate along the free axis and does not budge on the other, which is what
        // "align this with that, without leaving my axis" means. The first attempt at the report above
        // this one stood the whole snap query down instead, which threw away the useful half.
        if (lockX) dx = 0;
        if (lockY) dy = 0;

        if (dx != _moveLiveDx || dy != _moveLiveDy) _moveHasMoved = true;
        _moveLiveDx = dx; _moveLiveDy = dy;
    }

    /// <summary>R-L1c-3's own rule in one place: a move snaps the DELTA, never each coordinate — so an
    /// off-grid shape keeps its internal geometry. Shared by <see cref="RecomputeMoveDelta"/> (what the
    /// drag actually commits) and by the snap marker's grab-role echo (where the grabbed feature now
    /// IS), so the marker and the geometry cannot disagree about where the grab point ended up.</summary>
    private (long Dx, long Dy) GridSnappedDrag(long px, long py, bool suspend) =>
        (LayoutSnapping.SnapValue(px - _moveAnchorX, Model.SnapDbu, suspend),
         LayoutSnapping.SnapValue(py - _moveAnchorY, Model.SnapDbu, suspend));

    /// <summary>Where the feature grabbed at <see cref="_moveAnchorX"/>/<see cref="_moveAnchorY"/> has
    /// been moved to by this tick, under the same grid snap the commit will use.</summary>
    internal (long X, long Y) SnappedGrabPoint(long px, long py)
    {
        var (dx, dy) = GridSnappedDrag(px, py, suspend: false);
        return (_moveAnchorX + dx, _moveAnchorY + dy);
    }

    // ── R-dup-1: Alt during a Move drag duplicates instead of moving ─────────────────────────

    /// <summary>
    /// True while the in-flight Move drag is a DUPLICATE drag — Alt is held, so the selection stays
    /// where it is and what follows the cursor is a copy.
    ///
    /// <para>Live state, not latched at press: Alt pressed or released mid-drag switches the gesture
    /// both ways, which is the whole affordance (a user commits to a drag first and decides it should
    /// have been a copy second). Nothing about the DELTA changes with it — the same snapped, possibly
    /// Shift-constrained offset drives either outcome, so a duplicate lands exactly where the move
    /// would have.</para>
    /// </summary>
    internal bool DuplicateDragArmed { get; private set; }

    /// <summary>
    /// Is there anything an Alt drag could copy RIGHT NOW? Drives the duplicate CURSOR, which has to
    /// answer before the press — offering a copy cursor over an empty selection would promise a
    /// gesture that does nothing.
    ///
    /// <para>OWNER REPORT (2026-08-27): the copy cursor appeared while editing geometry with the
    /// handle grippers. A selection is present throughout such a drag, so "is anything selected" is
    /// the wrong question — the right one is whether an Alt press could actually duplicate, and during
    /// a handle, grip, scale or marquee drag it cannot. Those gestures reshape ONE thing or select;
    /// none of them has a copy to offer, and a cursor that says otherwise is promising an operation
    /// the next press will not perform.</para>
    /// </summary>
    internal bool HasDuplicableSelection
        => _pcellHandleDrag is null
        && _handleDragKind == HandleDragKind.None
        && _scaleDragKind == ScaleDragKind.None
        && _selectDragKind != SelectDragKind.Marquee
        && !_hoveringShapeHandle
        && (MovableSelectedIndices(_selectedIndices).Count > 0 || _selectedInstanceIndices.Count > 0);

    /// <summary>
    /// The pointer is over one of the single selected shape's own geometry handles, so the next press
    /// starts a RESHAPE, not a move — and therefore cannot duplicate whatever Alt is doing.
    ///
    /// <para>The same report as <see cref="HasDuplicableSelection"/>'s, one moment earlier: the copy
    /// cursor has to be honest BEFORE the press, not only once the reshape is under way. A PCell grip
    /// needs no equivalent — its own hover cursor already wins ahead of the copy cursor.</para>
    /// </summary>
    private bool _hoveringShapeHandle;

    /// <summary>Refreshes <see cref="_hoveringShapeHandle"/> on an idle hover, under exactly the
    /// conditions that decide whether a press would reach a handle at all — same gate, same
    /// hit-test, so the cursor cannot promise one gesture while the press performs another.</summary>
    private void UpdateShapeHandleHover(long px, long py, long tolDbu)
    {
        _hoveringShapeHandle = false;
        if (_selectedIndices.Count != 1 || _selectedInstanceIndices.Count != 0 || ScaleModeActive) return;

        int idx = _selectedIndices[0];
        if (idx < 0 || idx >= Model.Shapes.Count) return;

        var handles = LayoutHandles.Build(Model.Shapes[idx]);
        _hoveringShapeHandle = LayoutHandleHitTest.HitTest(handles, px, py, Math.Max(tolDbu, 1)) is not null;
    }

    /// <summary>Per selected instance, in <see cref="_selectedInstanceIndices"/> order: is its
    /// resolved geometry small enough to draw live as a ghost? Decided ONCE, when Alt arms the
    /// duplicate — the same rule and the same budget the paste ghost uses, and for the same reason it
    /// is decided once there: asking per pointer move would put a hierarchy walk on the drag's frame
    /// path, and a ghost that flickered between real geometry and a box as the cursor moved would be
    /// worse than either treatment on its own.</summary>
    private bool[] _duplicateGhostBoxOnly = [];

    private void SetDuplicateDragArmed(bool armed)
    {
        if (armed == DuplicateDragArmed) return;
        DuplicateDragArmed = armed;

        _duplicateGhostBoxOnly = [];
        if (armed)
        {
            var instances = SelectedInstancesForDuplicate();
            _duplicateGhostBoxOnly = new bool[instances.Count];
            for (int i = 0; i < instances.Count; i++)
            {
                // CountResultingShapes returns NEGATIVE when it gives up past the ceiling, so
                // "small" has to test both — the paste ghost's own note explains what reading that
                // backwards cost.
                long n = LayoutFlatten.CountResultingShapes(
                    instances[i], InstanceBaseDir, PasteGhostLiveShapeBudget);
                _duplicateGhostBoxOnly[i] = n < 0 || n > PasteGhostLiveShapeBudget;
            }
        }

        OnPropertyChanged(nameof(DuplicateDragArmed));
    }

    /// <summary>The selected instances a duplicate drag would copy, in one order that the ghost
    /// builder, the box-only decision and the commit all share — three readers of one list, so the
    /// ghost cannot be drawn for a different set than the one that lands.</summary>
    private List<LayoutInstance> SelectedInstancesForDuplicate()
        => _selectedInstanceIndices
            .Where(i => i >= 0 && i < Model.Instances.Count)
            .Select(i => Model.Instances[i])
            .ToList();

    /// <summary>
    /// The duplicate-drag commit. Clones the selection, translates the clones by the drag's own live
    /// delta, and inserts them through <see cref="InsertPastedMixed"/> — the SAME funnel Paste, Paste
    /// in Place and Duplicate already use, so a dragged copy cannot disagree with a Ctrl+D one about
    /// port renumbering, undo granularity, or what ends up selected afterwards.
    ///
    /// <para>The originals are never touched: no move command is pushed, which is also why a
    /// duplicate drag that ends where it started is a no-op rather than an empty undo entry.</para>
    /// </summary>
    private void CommitDuplicateDrag()
    {
        if (_moveHasMoved && (_moveLiveDx != 0 || _moveLiveDy != 0))
        {
            var shapeIndices = MovableSelectedIndices(_selectedIndices);
            var shapes = shapeIndices.Count > 0
                ? LayoutFragment.Translate(shapeIndices.Select(i => Model.Shapes[i]).ToList(), _moveLiveDx, _moveLiveDy)
                : [];

            var srcInstances = SelectedInstancesForDuplicate();
            var instances = srcInstances.Count > 0
                ? LayoutFragment.Translate(srcInstances, _moveLiveDx, _moveLiveDy)
                : [];

            var srcRulers = SelectedRulers();
            var rulers = srcRulers.Count > 0
                ? LayoutFragment.Translate(srcRulers, _moveLiveDx, _moveLiveDy)
                : [];

            InsertPastedMixed(shapes, instances, "Duplicate", rulers);
        }

        _moveLiveDx = 0; _moveLiveDy = 0; _moveHasMoved = false;
        _snapDragActive = false;
        _pointSnapDragActive = false;
        SetDuplicateDragArmed(false);
    }


    /// <summary>
    /// <b>A moved port re-seats the conductor END it names.</b> Companion to the move commands, folded
    /// into the SAME undo entry, so a port dragged from one face of a pad to another arrives facing the
    /// face it landed on.
    ///
    /// <para><b>The bug this exists for (owner report, 2026-09-05): "move a port to another face of the
    /// square pad and you can't rotate it — you have to delete it and add it again."</b> A port's
    /// direction was stamped once, by the Port tool, at placement, and nothing ever reconsidered it.
    /// Everything a port IS follows from that stamp: <see cref="LayoutPortDirection.PlaneOf"/> puts the
    /// reference-plane bar and the arrow at the face the DIRECTION names, and the port is picked and
    /// highlighted by that mark (<c>PortMarkerRegion</c>), not by its anchor. So dragging the label to
    /// another face of a square pad moved the name and left the mark behind: clicking where the port now
    /// appears selected the PAD underneath, and Rotate — which acts on the selection — turned the pad
    /// instead. Deleting and re-placing worked because placement is the one moment the artwork is asked.
    /// This asks it again, at the one other moment the answer can change.</para>
    ///
    /// <para><b>An explicit rotation still survives an ordinary nudge.</b> The trigger is not "the port
    /// moved" but "the ARTWORK's own answer under the port changed" — the inference at the old anchor
    /// versus the new one. Sliding a port along the face it already names infers the same direction at
    /// both ends and leaves a user's rotation untouched; crossing to a different face is the case where
    /// the stated direction has stopped describing where the port is.</para>
    ///
    /// <para><b>Labels only, and never alongside an instance.</b> The inference is evaluated against the
    /// PRE-move model, which is only the same question as the post-move one while the conductor is
    /// standing still. Moving a pad and its port together is one rigid thing whose relative geometry
    /// cannot change, so it is skipped outright rather than answered from a lookup that would have the
    /// metal in its old place and the port in its new one.</para>
    /// </summary>
    private IUiCommand? ReseatMovedPortDirections(IReadOnlyList<int> shapeIndices, long dx, long dy)
    {
        if ((dx == 0 && dy == 0) || shapeIndices.Count == 0) return null;
        if (_selectedInstanceIndices.Count > 0) return null;

        bool anyPort = false;
        foreach (int i in shapeIndices)
        {
            if (Model.Shapes[i] is not LabelShape label) return null;   // the conductor is moving too
            anyPort |= label.IsPort;
        }
        if (!anyPort) return null;

        var conductorAt = LayoutConductorLookup.LookupFor(Model, DrawTechnology, InstanceBaseDir);

        IUiCommand? combined = null;
        foreach (int i in shapeIndices)
        {
            if (Model.Shapes[i] is not LabelShape { IsPort: true } port) continue;

            // The SAME decision the live preview drew throughout the drag — one function, so the
            // arrow the user released over is the arrow that gets written.
            var seat = LayoutPortDirection.Reseat(conductorAt, port, dx, dy);
            if (!seat.Changed) continue;

            // "Move" rather than a name of its own: CompositeCommand takes its description from the
            // LAST command, and this rides along with a move rather than being one of its own.
            // Updated, not Full: none of these fields changes the shape list's content or its order.
            var asUpdate = LayoutChangeInfo.Updated([i]);
            if (seat.DirectionChanged)
            {
                var stated = port.PortDirection;
                IUiCommand cmd = new Commands.Layout.SetShapeFieldCommand<LayoutRotation?>(
                    Model, "Move", stated, seat.Direction, v => port.PortDirection = v, asUpdate);
                combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
            }
            if (seat.LayerChanged)
            {
                var wasLayer = port.PortLayer;
                IUiCommand cmd = new Commands.Layout.SetShapeFieldCommand<LayerKey?>(
                    Model, "Move", wasLayer, seat.Layer, v => port.PortLayer = v, asUpdate);
                combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
            }
            if (seat.KindChanged)
            {
                // A property the owner named in 2026-09-09: dragging a port across the toggle
                // changed what it drew as. Dragging a port out of the middle of a trace onto its end
                // face really does make it an edge port, and that has to keep working now that the
                // type is STORED rather than re-inferred every frame. Reseat only reports a change
                // where the ARTWORK's own answer changed, so an ordinary nudge leaves a type the user
                // picked alone.
                var wasKind = port.PortKind;
                IUiCommand cmd = new Commands.Layout.SetShapeFieldCommand<PlanarPortKind?>(
                    Model, "Move", wasKind, seat.Kind, v => port.PortKind = v, asUpdate);
                combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
            }
        }
        return combined;
    }

    /// <summary>brief-L3a-followups.md §2/R-fix-2: moves whichever of shapes/instances are currently
    /// selected, TOGETHER, as one undo entry — a <see cref="CompositeCommand"/> of
    /// <see cref="Commands.Layout.MoveShapesCommand"/> and <see cref="Commands.Layout.MoveInstancesCommand"/>
    /// when both kinds are present, or just the one command when only one kind is. This replaced two
    /// separate methods (one per kind) that could never move a mixed selection as a single gesture.</summary>
    private void CommitMoveDrag()
    {
        if (_moveHasMoved && (_moveLiveDx != 0 || _moveLiveDy != 0))
        {
            IUiCommand? combined = null;
            var shapeIndices = MovableSelectedIndices(_selectedIndices);
            if (shapeIndices.Count > 0)
                combined = new Commands.Layout.MoveShapesCommand(Model, shapeIndices, _moveLiveDx, _moveLiveDy);
            if (MovableSelectedInstanceIndices is { Count: > 0 } movingInstances)
            {
                IUiCommand instCmd = new Commands.Layout.MoveInstancesCommand(Model, movingInstances, _moveLiveDx, _moveLiveDy);
                combined = combined is null ? instCmd : new CompositeCommand(combined, instCmd);
            }
            // §9B: the third channel joins the same composite, so a mixed selection still moves as ONE
            // undo entry rather than acquiring a second one for its rulers.
            if (_selectedRulerIndices.Count > 0)
            {
                IUiCommand rulerCmd = new Commands.Layout.MoveRulersCommand(Model, _selectedRulerIndices, _moveLiveDx, _moveLiveDy);
                combined = combined is null ? rulerCmd : new CompositeCommand(combined, rulerCmd);
            }
            // Built from the PRE-move anchors, which is why it is composed here rather than applied
            // after Execute — see ReseatMovedPortDirections.
            if (combined is not null
                && ReseatMovedPortDirections(shapeIndices, _moveLiveDx, _moveLiveDy) is { } reseat)
                combined = new CompositeCommand(combined, reseat);
            // R-dfr34-5-4: a moved part's ground vias go with it, in the same undo entry.
            if (combined is not null && GroundViasFollowing(shapeIndices, _moveLiveDx, _moveLiveDy) is { } vias)
                combined = new CompositeCommand(combined, vias);
            if (combined is not null)
            {
                // A port's TYPE used to be an anchor-keyed mark published by the .cem, so a move had
                // to shift the marks in step with the labels — before Execute, so that an undo left
                // them stale and a prune could drop them. All of that is gone (2026-09-14): the type
                // is a field on the label, so it moves when the label moves and comes back when an
                // undo brings the label back, with nothing to keep in step.
                Execute(combined);
            }
        }
        _moveLiveDx = 0; _moveLiveDy = 0; _moveHasMoved = false;
        _snapDragActive = false;
        _pointSnapDragActive = false;
        SetDuplicateDragArmed(false);
    }

    /// <summary>R-L1i-1, extended by R-fix-3: commit is just "settle on whatever the shared compute
    /// says," via the exact same function the live preview calls — so the preview can never lie about
    /// the outcome (gate 3), now for both kinds. <see cref="ReplaceMixedSelection"/> sets shapes and
    /// instances together, atomically, so a mixed marquee result lands as ONE selection change (one
    /// overlay rebuild), not two independent ones that could each fire their own stale intermediate
    /// state.</summary>
    private void CommitMarquee(long releaseX, long releaseY)
    {
        ComputeMarqueeSelection(releaseX, releaseY);
        ReplaceMixedSelection(_marqueePreview, _marqueeInstancePreview, _marqueeRulerPreview);
        _cycleCache.Clear();
        _marqueePreview.Clear();
        _marqueeInstancePreview.Clear();
        _marqueeRulerPreview.Clear();
        _marqueeLastComputedCorner = null;
    }

    /// <summary>Sets BOTH selections at once — the one place besides a plain click that commits a
    /// genuinely MIXED result (brief-L3a-followups.md §2/R-fix-2). Neither list "clears the other
    /// kind" here; this method IS both kinds' new state, together, in one overlay rebuild — unlike
    /// <see cref="SetSelection"/>/<see cref="SetInstanceSelection"/>, which each only ever own one
    /// kind and treat the other as either "clear it" or "leave it alone."</summary>
    private void ReplaceMixedSelection(IEnumerable<int> shapeIndices, IEnumerable<int> instanceIndices,
                                       IEnumerable<int>? rulerIndices = null)
    {
        var shapes = new List<int>();
        foreach (var i in shapeIndices) if (i >= 0 && i < Model.Shapes.Count && !shapes.Contains(i)) shapes.Add(i);
        var insts = new List<int>();
        foreach (var i in instanceIndices) if (i >= 0 && i < Model.Instances.Count && !insts.Contains(i)) insts.Add(i);
        var rulers = new List<int>();
        foreach (var i in rulerIndices ?? []) if (i >= 0 && i < Model.Rulers.Count && !rulers.Contains(i)) rulers.Add(i);

        _selectedIndices.Clear(); _selectedIndices.AddRange(shapes);
        _selectedInstanceIndices.Clear(); _selectedInstanceIndices.AddRange(insts);
        _selectedRulerIndices.Clear(); _selectedRulerIndices.AddRange(rulers);
        // This method IS the whole selection's new state, so the fourth channel is part of it: no
        // designator survives a mixed replace either.
        _selectedDesignatorIndices.Clear();
        _pickedVertexIndex = null;

        SelectionStatusText = ComputeSelectionStatus(); SelectionChanged?.Invoke();
        RebuildOverlay();
    }

    /// <summary>brief-L3a-followups.md §2/R-fix-2: removes whichever of shapes/instances are currently
    /// selected, TOGETHER, as one undo entry.</summary>
    /// <summary>
    /// Deletes the current shape and instance selection — the public face of <see cref="DeleteSelection"/>.
    ///
    /// <para>Exists so a HOST editor (the wBond editor, whose Cut spans wires and geometry together)
    /// can delete the geometry half through the same command and the same undo entry the Delete key
    /// uses, rather than reaching for a second removal path.</para>
    /// </summary>
    public void DeleteSelectedGeometry() => DeleteSelection();

    private void DeleteSelection()
    {
        var shapeIndices = _selectedIndices.ToList();
        var instIndices = _selectedInstanceIndices.ToList();
        var rulerIndices = _selectedRulerIndices.ToList();
        if (shapeIndices.Count == 0 && instIndices.Count == 0 && rulerIndices.Count == 0) return;

        IUiCommand? combined = null;
        if (shapeIndices.Count > 0) combined = new Commands.Layout.DeleteShapesCommand(Model, shapeIndices);
        if (instIndices.Count > 0)
        {
            IUiCommand instCmd = new Commands.Layout.DeleteInstancesCommand(Model, instIndices);
            combined = combined is null ? instCmd : new CompositeCommand(combined, instCmd);
        }
        if (rulerIndices.Count > 0)
        {
            IUiCommand rulerCmd = new Commands.Layout.DeleteRulersCommand(Model, rulerIndices);
            combined = combined is null ? rulerCmd : new CompositeCommand(combined, rulerCmd);
        }
        Execute(combined!);
        SetSelection([]);
        _cycleCache.Clear();
    }

    /// <summary>§3 "Delete on a selected vertex" — blocked below 3 vertices for a closed shape, below
    /// 2 for a Path (<see cref="LayoutShapeEditing.RemoveVertex"/> returns null in that case and this
    /// is a no-op, matching gate 7). One <see cref="Commands.Layout.ReplaceShapeCommand"/>. Public so
    /// the canvas's right-click "Delete Vertex" menu item (an explicit alternative to the invisible
    /// click-to-pick-then-press-Delete gesture) can call it directly.</summary>
    public void DeleteVertex(int shapeIndex, int vertexIndex)
    {
        if (shapeIndex < 0 || shapeIndex >= Model.Shapes.Count) return;
        var shape = Model.Shapes[shapeIndex];
        var after = LayoutShapeEditing.RemoveVertex(shape, vertexIndex);
        if (after is null) return;
        Execute(new Commands.Layout.ReplaceShapeCommand(Model, shapeIndex, shape, after));
    }

    /// <summary>brief-L3a-followups.md §2/R-fix-2: nudges whichever of shapes/instances are currently
    /// selected, TOGETHER, as one undo entry per keypress (unchanged — one keypress is still one undo
    /// entry, exactly as before; only "which kinds move together" changed).</summary>
    private void NudgeSelection(Key key, KeyModifiers mods)
    {
        if (_selectedIndices.Count == 0 && _selectedInstanceIndices.Count == 0 && _selectedRulerIndices.Count == 0) return;
        long step = OneSnapStepDbu;
        if ((mods & KeyModifiers.Shift) != 0) step *= 10;

        long dx = key switch { Key.Left => -step, Key.Right => step, _ => 0 };
        long dy = key switch { Key.Up => step, Key.Down => -step, _ => 0 };
        if (dx == 0 && dy == 0) return;

        IUiCommand? combined = null;
        var shapeIndices = MovableSelectedIndices(_selectedIndices);
        if (shapeIndices.Count > 0) combined = new Commands.Layout.MoveShapesCommand(Model, shapeIndices, dx, dy);
        if (MovableSelectedInstanceIndices is { Count: > 0 } nudgedInstances)
        {
            IUiCommand instCmd = new Commands.Layout.MoveInstancesCommand(Model, nudgedInstances, dx, dy);
            combined = combined is null ? instCmd : new CompositeCommand(combined, instCmd);
        }
        if (_selectedRulerIndices.Count > 0)
        {
            IUiCommand rulerCmd = new Commands.Layout.MoveRulersCommand(Model, _selectedRulerIndices, dx, dy);
            combined = combined is null ? rulerCmd : new CompositeCommand(combined, rulerCmd);
        }
        // A keyboard nudge is a move like any other: a port nudged across a face re-seats too.
        if (combined is not null && ReseatMovedPortDirections(shapeIndices, dx, dy) is { } reseat)
            combined = new CompositeCommand(combined, reseat);
        if (combined is not null && GroundViasFollowing(shapeIndices, dx, dy) is { } vias)
            combined = new CompositeCommand(combined, vias);
        if (combined is not null) Execute(combined);
    }

    // ── Current layer (session state — deliberately NOT persisted in .clay; §2 of the brief) ────

    public ObservableCollection<LayerPickerItem> AvailableLayers { get; } = [];

    [ObservableProperty] private LayerKey _currentLayerKey;

    /// <summary>Two-way bound to the layer ComboBox's SelectedItem. Setting <see cref="CurrentLayerKey"/>
    /// directly (e.g. from a test) is also fine — both stay in sync via the partial-changed hooks.</summary>
    [ObservableProperty] private LayerPickerItem? _currentLayerItem;

    /// <summary>
    /// The layer somebody actually PICKED — from the toolbar combo, from a test, or from the Via
    /// tool's own move — as opposed to whatever <see cref="RebuildAvailableLayers"/> seeded when it
    /// had nothing better. Null until the first such pick.
    ///
    /// <para><b>Why it is remembered separately from <see cref="CurrentLayerKey"/>.</b> A rebuild has
    /// to answer "did the user mean this layer, or did I put them here?", and the key alone cannot
    /// say. Two owner-reported symptoms came out of not distinguishing them (2026-09-09), both on a
    /// technology imported from Gerber, where drawing layer 1/0 is the fabrication-details layer:</para>
    ///
    /// <list type="bullet">
    /// <item>The constructor runs a rebuild with no technology yet — every call site applies a
    /// resolution on the NEXT line — so it seeded from the no-technology fallback set and left
    /// <c>CurrentLayerKey</c> at 1/0. The very next rebuild found a REAL layer numbered 1/0 and kept
    /// it as though it had been chosen, so the editor opened on a fabrication-details layer that the
    /// technology marks neither visible nor selectable.</item>
    /// <item>Any moment the technology failed to resolve (the open <c>.ctech</c> editor pushes through
    /// this same seam on every commit, and a load failure resolves to a null Technology) dragged the
    /// layer to that same 1/0 and pinned it there once the technology came back.</item>
    /// </list>
    ///
    /// <para>Holding the pick means a technology that disappears and returns returns the user to their
    /// own layer, rather than to whatever the placeholder set happened to collide with.</para>
    /// </summary>
    private LayerKey? _chosenLayerKey;

    /// <summary>True only while <see cref="RebuildAvailableLayers"/> is writing its own choice, so
    /// that write does not masquerade as a user pick.</summary>
    private bool _seedingLayers;

    partial void OnCurrentLayerItemChanged(LayerPickerItem? value)
    {
        if (value is not null) CurrentLayerKey = value.Key;
    }

    /// <summary>
    /// Puts the toolbar combo back on <see cref="CurrentLayerKey"/>'s item after a Push In or Pop Out. The combo's selection binding
    /// reaches the new frame before its item list does, so the frame's item is not in the list it is checked against; the combo
    /// clears it and the two-way binding writes that blank into the frame the user returns to. The key is untouched.
    /// </summary>
    public void ReassertCurrentLayer()
    {
        if (CurrentLayerItem is { } item && AvailableLayers.Contains(item)) return;
        CurrentLayerItem = AvailableLayers.FirstOrDefault(l => l.Key == CurrentLayerKey) ?? DefaultLayerChoice();
    }

    /// <summary>The Via tool's enablement depends on the CURRENT layer, not only on the technology —
    /// see <see cref="ViaToolAvailability"/> — so the toolbar has to be told when it moves.</summary>
    partial void OnCurrentLayerKeyChanged(LayerKey value)
    {
        if (!_seedingLayers) _chosenLayerKey = value;
        OnPropertyChanged(nameof(ViaToolAvailability));
        OnPropertyChanged(nameof(ViaToolTipText));
        RefreshLayerRows();
    }

    /// <summary>Repopulates <see cref="AvailableLayers"/> from <see cref="Technology"/> (in the order the
    /// .ctech lists them — not ZOrder, which is paint order and lists a board's Bottom Copper first) or a
    /// small fixed fallback set (1/0 … 4/0) when there is no technology — gate 11.
    /// Called at construction and whenever <see cref="Technology"/> changes (L0c's live seam).
    /// Restores the layer the user PICKED if its key still exists; otherwise seeds
    /// <see cref="DefaultLayerChoice"/>, never throwing.
    ///
    /// <para>The fallback set's keys are placeholders, not a claim about any process — matching one
    /// of them against a real technology is a numeric COINCIDENCE, which is why the restore is keyed
    /// on <see cref="_chosenLayerKey"/> and not on the current key. See that field for the two
    /// symptoms that came of conflating them.</para></summary>
    private void RebuildAvailableLayers()
    {
        AvailableLayers.Clear();

        if (Technology is { Layers.Count: > 0 } tech)
        {
            foreach (var l in tech.Layers)
                AvailableLayers.Add(new LayerPickerItem(l.Key, l.Name, l.Color));
        }
        else
        {
            for (int i = 1; i <= 4; i++)
            {
                var key = new LayerKey(i, 0);
                var fallback = FallbackPalette.For(key);
                AvailableLayers.Add(new LayerPickerItem(key, fallback.Name, fallback.Color));
            }
        }

        var match = (_chosenLayerKey is { } chosen
                        ? AvailableLayers.FirstOrDefault(l => l.Key == chosen)
                        : null)
                    ?? DefaultLayerChoice();

        _seedingLayers = true;
        try
        {
            CurrentLayerItem = match;
            if (match is not null) CurrentLayerKey = match.Key;
        }
        finally { _seedingLayers = false; }
    }

    /// <summary>
    /// The layer to land on when nothing has been picked (or the pick no longer exists): the topmost
    /// CONDUCTOR in stackup order that this view shows and lets be selected (the Layers list), failing that
    /// the first visible-and-selectable layer of any kind (the .ctech's order), failing that simply the first.
    /// No technology, or one with no conductor, lands on those fallbacks.
    ///
    /// <para><b>Visible/Selectable are a floor on what may be seeded, not a preference.</b> A layer
    /// with either switched off is one the user has said they do not work on — seeding it means the
    /// next rectangle they draw lands somewhere they cannot see it and cannot click it. That is the
    /// same judgement <c>LayoutHitTest.HitStack</c>, the marquee's gate 8 and Select All already make
    /// about what "the user can select" means. Choosing a CONDUCTOR first, rather than whatever sorts
    /// lowest, is the ordinary case: artwork is drawn on copper, and a board technology sorts its
    /// documentation and drill layers well above it.</para>
    ///
    /// <para>An explicit pick is never second-guessed by any of this: a user who selects a hidden
    /// layer in the combo keeps it.</para>
    /// </summary>
    private LayerPickerItem? DefaultLayerChoice()
    {
        if (Technology is not { Layers.Count: > 0 } tech) return AvailableLayers.FirstOrDefault();

        bool Usable(LayerPickerItem item) =>
            tech.Layers.FirstOrDefault(l => l.Key == item.Key) is { Visible: true, Selectable: true }
            && IsLayerShown(item.Key) && IsLayerSelectableInList(item.Key);

        // "Topmost" is the STACKUP's order (top to bottom), never ZOrder: ZOrder is paint order, and a
        // board technology paints Bottom Copper beneath Top Copper — so the lowest ZOrder conductor is
        // the bottom one, which is where every new layout used to open.
        var topmostConductor = tech.Stackup.Layers
            .Where(l => l.Kind == StackupKind.Conductor)
            .SelectMany(l => l.DrawingLayers)
            .Select(k => AvailableLayers.FirstOrDefault(i => i.Key == k))
            .FirstOrDefault(i => i is not null && Usable(i));

        return topmostConductor
               ?? AvailableLayers.FirstOrDefault(Usable)
               ?? AvailableLayers.FirstOrDefault();
    }

    // ── Toolbar fields — staged text, parsed via LayoutUnits.TryParse (§1 R6, gate 8) ───────────
    // Invalid text reverts to the current value and never throws.

    private long _pathWidthDbu = 10_000;    // arbitrary reasonable default (10 um at 1000 dbu/um)
    [ObservableProperty] private string _pathWidthText = "";

    public void CommitPathWidthText(string text)
    {
        if (LayoutUnits.TryParse(text, DisplayUnit, Model.DbuPerMicron, out var dbu) && dbu > 0)
            _pathWidthDbu = dbu;
        PathWidthText = LayoutUnits.Format(_pathWidthDbu, DisplayUnit, Model.DbuPerMicron);
    }

    [ObservableProperty] private PathEndStyle _currentPathEndStyle = PathEndStyle.Flush;

    public static IReadOnlyList<PathEndStyle> AllPathEndStyles { get; } = Enum.GetValues<PathEndStyle>();

    /// <summary>Null is "auto": a fifth of the drawn rectangle's shorter side — the rule the symbol
    /// editor's Rounded Rect uses. An absolute default cannot work across technologies (a radius visible
    /// on a GaAs die is invisible on a board and the reverse), so the default scales with what is drawn
    /// and a typed value fixes it. Typing "auto" or clearing the field returns to it.</summary>
    private long? _cornerRadiusDbu;
    internal const double AutoCornerRadiusFraction = 0.2;
    [ObservableProperty] private string _cornerRadiusText = "";

    public void CommitCornerRadiusText(string text)
    {
        string t = text.Trim();
        if (t.Length == 0 || t.Equals("auto", StringComparison.OrdinalIgnoreCase))
            _cornerRadiusDbu = null;
        else if (LayoutUnits.TryParse(t, DisplayUnit, Model.DbuPerMicron, out var dbu) && dbu >= 0)
            _cornerRadiusDbu = dbu;
        CornerRadiusText = FormatCornerRadius();
    }

    private string FormatCornerRadius() => _cornerRadiusDbu is { } r
        ? LayoutUnits.Format(r, DisplayUnit, Model.DbuPerMicron)
        : "auto";

    // R-lbl-1: this hardcoded value is ONLY the no-technology-resolved fallback now — the real default
    // comes from Technology.DefaultLabelHeightDbu, seeded once in ApplyTechResolution (see there for why
    // a sub-pixel-on-PCB constant was the actual bug, not the label pipeline itself).
    private long _labelHeightDbu = 5_000;   // fallback: 5 um at 1000 dbu/um
    private bool _labelHeightSeededFromTech;
    [ObservableProperty] private string _labelHeightText = "";

    public void CommitLabelHeightText(string text)
    {
        if (LayoutUnits.TryParse(text, DisplayUnit, Model.DbuPerMicron, out var dbu) && dbu > 0)
            _labelHeightDbu = dbu;
        LabelHeightText = LayoutUnits.Format(_labelHeightDbu, DisplayUnit, Model.DbuPerMicron);
    }

    private void RefreshTypedFieldDisplays()
    {
        PathWidthText    = LayoutUnits.Format(_pathWidthDbu, DisplayUnit, Model.DbuPerMicron);
        CornerRadiusText = FormatCornerRadius();
        LabelHeightText  = LayoutUnits.Format(_labelHeightDbu, DisplayUnit, Model.DbuPerMicron);
    }

    // ── Live rect W/H — editable during a live Rect drag; typing a value commits (gate 9) ──────

    [ObservableProperty] private string _drawWidthText = "";
    [ObservableProperty] private string _drawHeightText = "";
    [ObservableProperty] private string _drawReadoutText = "";

    private long? _typedWidthDbu;
    private long? _typedHeightDbu;

    /// <summary>Stages a typed width override for the live Rect drag. Does not finalize the
    /// shape — call <see cref="CommitTypedRect"/> (the field's Enter-key handler) to do that.</summary>
    public void CommitDrawWidthText(string text)
    {
        if (!_isDrawingTwoPoint || ActiveTool != Tool.Rect) return;
        if (LayoutUnits.TryParse(text, DisplayUnit, Model.DbuPerMicron, out var dbu) && dbu > 0)
            _typedWidthDbu = dbu;
        RebuildOverlay();
    }

    public void CommitDrawHeightText(string text)
    {
        if (!_isDrawingTwoPoint || ActiveTool != Tool.Rect) return;
        if (LayoutUnits.TryParse(text, DisplayUnit, Model.DbuPerMicron, out var dbu) && dbu > 0)
            _typedHeightDbu = dbu;
        RebuildOverlay();
    }

    /// <summary>Finalizes the live Rect drag at exactly the staged W/H (falling back to the live
    /// drag's current size for whichever axis was not typed) — regardless of where the pointer
    /// currently is. One undo entry, same as a normal press/drag/release.</summary>
    public void CommitTypedRect()
    {
        if (!_isDrawingTwoPoint || ActiveTool != Tool.Rect) return;
        FinishTwoPointDraw();
    }

    // ── Overlay (the in-progress draw ghost) ──────────────────────────────────

    [ObservableProperty] private LayoutOverlay _overlay = LayoutOverlay.Empty;

    // ── Gesture state ─────────────────────────────────────────────────────────

    private bool _isDrawingTwoPoint;
    private long _drawP1X, _drawP1Y, _drawP2X, _drawP2Y;

    /// <summary>
    /// A two-point draw started by a CLICK rather than a drag: the button came up where it went down,
    /// so the second corner follows the bare pointer and the next press places it. Without this a click
    /// finished the shape at zero size on its own release and drew nothing, so only press-drag-release
    /// worked. Both gestures work now.
    /// </summary>
    private bool _twoPointAwaitingSecondClick;

    /// <summary>How far, in screen pixels, the pointer may wander between press and release and still
    /// count as a click rather than a drag.</summary>
    private const double TwoPointClickTolerancePx = 4;

    // Unsnapped (raw, rounded-to-DBU only) press/current points — tracked alongside the snapped
    // _drawP1/_drawP2 pair purely so BuildTwoPointShape can tell "the pointer genuinely didn't move
    // on this axis" apart from "the pointer moved but the snap grid collapsed it to the same cell"
    // (docs/sonnet-briefs/brief-L1-fix-clear-and-default-zoom.md, Bug 2 item 2) — never used for
    // anything that lands in the model; only the snapped/typed coordinates are ever drawn or stored.
    private long _drawP1RawX, _drawP1RawY, _drawP2RawX, _drawP2RawY;

    /// <summary>One snap step in DBU, used as the minimum-size fallback when a real (non-degenerate)
    /// drag collapses to nothing after snapping — never returns 0 (that would be "no minimum size").</summary>
    private long OneSnapStepDbu => Model.SnapDbu > 0 ? Model.SnapDbu : 1;

    private readonly List<(long X, long Y)> _drawPoints = [];
    private long _drawCurX, _drawCurY;

    private bool _isTypingLabel;
    private long _labelAnchorX, _labelAnchorY;
    private string _labelBuffer = "";

    /// <summary>R-lbl-2: the zoom (device px per DBU) captured when Label typing started, used only to
    /// note in the typing status hint when the label is smaller than the current zoom can show. 0 means
    /// unknown (the caller didn't pass it) — the note is simply skipped, never a divide-by-zero.</summary>
    private double _labelZoomPxPerDbu;

    /// <summary>R-lbl-3 (docs/sonnet-briefs/brief-layout-label-fix-and-text-flatten.md): the canvas
    /// reads this to suspend the Space-arms-pan-modifier gesture while a label is being typed — Space
    /// is an ordinary character in label text, not a pan trigger, while <see cref="_isTypingLabel"/>
    /// is true.</summary>
    public bool IsTypingLabel => _isTypingLabel;

    /// <summary>The label height (DBU) that will be used for the NEXT committed label — test/tooling
    /// visibility into the R-lbl-1 default (technology-seeded, or the 5 µm fallback).</summary>
    public long CurrentLabelHeightDbu => _labelHeightDbu;

    /// <summary>True while any drawing gesture is in progress — the view uses this (or checks
    /// <see cref="ActiveTool"/>) to decide whether the live W/H fields should be enabled.</summary>
    public bool IsDrawingRect => _isDrawingTwoPoint && ActiveTool == Tool.Rect;

    // ── Pointer handlers — filled from LayoutCanvas (L1a's marked seam) ─────────────────────────

    /// <summary><paramref name="hitTolDbu"/> is the ~4-screen-pixel hit tolerance already converted
    /// to DBU by the caller using the CURRENT zoom (never cached, never derived from <c>SnapDbu</c> —
    /// see the brief's "Read first" section). Only meaningful when <see cref="ActiveTool"/> is
    /// <see cref="Tool.Select"/>; every drawing tool ignores it. <paramref name="zoomPxPerDbu"/> (R-lbl-2,
    /// docs/sonnet-briefs/brief-layout-label-fix-and-text-flatten.md) is the CURRENT device-pixels-
    /// per-DBU zoom, used only by the Label tool to note in the typing status hint when the label is
    /// smaller than the current zoom can show — 0 (the default) skips that note. <paramref
    /// name="snapTolDbu"/> (docs/sonnet-briefs/brief-snap-distance-and-geometry-snap.md R-snp-15) is
    /// geometry snap's own screen-pixel tolerance, already converted to DBU by the caller from the
    /// CURRENT zoom — a deliberately separate constant from <paramref name="hitTolDbu"/>, never
    /// cached, never derived from <c>SnapDbu</c>. 0 (the default) means "no geometry-snap query."
    /// <paramref name="gripLockTolDbu"/> (R-pch-12) is GRIP-LOCK's own, deliberately generous
    /// screen-pixel radius, converted to DBU by the caller from the CURRENT zoom on the same
    /// discipline as the other two — the radius within which Alt+press claims the nearest PCell
    /// parameter grip. 0 (the default) falls back to <paramref name="hitTolDbu"/>, so a caller that
    /// does not know about grip-lock still gets the ordinary grip radius rather than an unbounded
    /// one.</summary>
    public void OnPointerPressed(double wx, double wy, KeyModifiers mods, int clickCount = 1, long hitTolDbu = 0, double zoomPxPerDbu = 0, long snapTolDbu = 0,
                                 long gripLockTolDbu = 0)
    {
        // Only a select press resolves a selection; a drawing tool's press must not report the last one's answer.
        LastPressResolvedNewSelection = false;

        // L1f: a paste placement in progress takes priority over every other gesture — a click
        // commits it, regardless of the currently active drawing tool.
        if (_pastePlacementShapes is not null) { CommitPastePlacement(); return; }

        NoteZoomPxPerDbu(zoomPxPerDbu);

        // §9B.12: an F5 ruler-label placement is the same kind of gesture as a paste placement — the
        // click DROPS what is being carried and does nothing else, whatever tool is armed.
        if (_rulerLabelMove is not null) { UpdateRulerLabelMove(wx, wy); CommitRulerLabelMove(); return; }

        // RP-2b: a return-conductor pick owns the next click for the same reason those two do — the
        // user armed a one-shot gesture and a click can only mean "that one".
        if (_portReturnPickFor is not null) { CommitPortReturnPick(wx, wy); return; }

        // The EM solve-region drag, armed from a .cem editor, owns the press on the same terms.
        if (_emRegionPick is not null) { EmRegionPress(wx, wy); return; }

        // brief-dfr26-2: Crop to Rectangle's drag, armed from the context menu, on the same terms.
        if (_cropArmed) { CropPress(wx, wy); return; }

        // brief-artsch-8: Create Schematic from Artwork's Ground ▸ Pick on layout, on the same terms.
        if (_artworkPointPick is not null) { ArtworkPointPress(wx, wy); return; }

        // brief-impedance-4: a scope gesture armed from the Impedance panel, on the same terms.
        if (ImpedanceScopeArmed) { ImpedanceScopePress(wx, wy, mods); return; }

        if (ActiveTool == Tool.Select) { HandleSelectPress(wx, wy, mods, Math.Max(hitTolDbu, 0), Math.Max(snapTolDbu, 0), Math.Max(gripLockTolDbu, 0)); return; }

        if (ActiveTool == Tool.Instance) { CommitInstancePlacement(); return; }

        if (ActiveTool == Tool.Via) { CommitViaPlacement(wx, wy, mods); return; }

        if (ActiveTool == Tool.Port) { CommitPortPlacement(wx, wy, mods, zoomPxPerDbu, Math.Max(snapTolDbu, 0)); return; }

        // §9B.5: two clicks, and the tool stays armed after a commit.
        if (ActiveTool == Tool.Ruler) { HandleRulerToolPress(wx, wy, mods, Math.Max(snapTolDbu, 0)); return; }

        if (IsTwoPointDragTool(ActiveTool))
        {
            var (sx, sy) = SnapDrawPoint(wx, wy, mods, snapTolDbu, from: null);
            if (_isDrawingTwoPoint && _twoPointAwaitingSecondClick)
            {
                _drawP2X = sx; _drawP2Y = sy;
                _drawP2RawX = (long)Math.Round(wx); _drawP2RawY = (long)Math.Round(wy);
                FinishTwoPointDraw();
                return;
            }
            _isDrawingTwoPoint = true;
            _drawP1X = sx; _drawP1Y = sy;
            _drawP2X = sx; _drawP2Y = sy;
            _drawP1RawX = (long)Math.Round(wx); _drawP1RawY = (long)Math.Round(wy);
            _drawP2RawX = _drawP1RawX; _drawP2RawY = _drawP1RawY;
            _typedWidthDbu  = null;
            _typedHeightDbu = null;
            OnPropertyChanged(nameof(IsDrawingRect));
            RebuildOverlay();
            return;
        }

        if (IsMultiPointTool(ActiveTool))
        {
            if (clickCount >= 2) { FinishMultiPointDraw(); return; }

            (long X, long Y) pt = SnapDrawPoint(wx, wy, mods, snapTolDbu,
                                                from: _drawPoints.Count == 0 ? null : _drawPoints[^1]);

            _drawPoints.Add(pt);
            _drawCurX = pt.X; _drawCurY = pt.Y;
            RebuildOverlay();
            return;
        }

        if (ActiveTool == Tool.Label)
        {
            var (sx, sy) = SnapDrawPoint(wx, wy, mods, snapTolDbu, from: null);
            _isTypingLabel = true;
            _labelAnchorX  = sx;
            _labelAnchorY  = sy;
            _labelBuffer   = "";
            _labelZoomPxPerDbu = zoomPxPerDbu;
            RebuildOverlay();
        }
    }

    /// <summary><paramref name="pixelDbu"/>: the world-space size of one device pixel at the CURRENT
    /// zoom, in DBU (0 — the default — always recomputes; used only by the Select tool's marquee drag
    /// to skip the O(shapes) recompute for sub-pixel pointer moves, per L1i's perf note). <paramref
    /// name="snapTolDbu"/> is geometry snap's own screen-pixel tolerance, converted to DBU by the
    /// caller from the CURRENT zoom (R-snp-15) — 0 (the default) disables the geometry-snap marker/
    /// target query for this call.</summary>
    public void OnPointerMoved(double wx, double wy, bool leftDown, KeyModifiers mods, long hitTolDbu = 0, long pixelDbu = 0, long snapTolDbu = 0,
                               long gripLockTolDbu = 0)
    {
        if (_pastePlacementShapes is not null)
        {
            UpdatePastePlacementCursor(wx, wy, suspendSnap: false);   // R-dup-2
            return;
        }

        if (pixelDbu > 0) NoteZoomPxPerDbu(1.0 / pixelDbu);

        // §9B.12: the readout follows the cursor while it is being placed, ahead of every tool — the
        // gesture owns the pointer until a click drops it or Escape puts it back.
        if (_rulerLabelMove is not null) { UpdateRulerLabelMove(wx, wy); return; }

        if (_emRegionPick is not null) { EmRegionMove(wx, wy, leftDown); return; }

        if (_cropArmed) { CropMove(wx, wy, leftDown); return; }

        if (ImpedanceScopeArmed) { ImpedanceScopeMove(wx, wy, leftDown); return; }

        if (ActiveTool == Tool.Select) { HandleSelectMove(wx, wy, leftDown, mods, Math.Max(hitTolDbu, 0), Math.Max(pixelDbu, 0), Math.Max(snapTolDbu, 0), Math.Max(gripLockTolDbu, 0)); return; }

        // The Ruler tool snaps to geometry, so its marker (and its previewed number) have to be live
        // while hovering — otherwise the point the click lands on is invisible until after the fact,
        // exactly as for the Port tool above.
        if (ActiveTool == Tool.Ruler) { HandleRulerToolMove(wx, wy, mods, Math.Max(snapTolDbu, 0)); return; }

        if (ActiveTool == Tool.Instance)
        {
            UpdateInstancePlacementCursor(wx, wy, suspendSnap: false);   // R-dup-2
            return;
        }

        // The Port tool snaps to geometry (see CommitPortPlacement), so the marker has to be live
        // while hovering — otherwise the point the click lands on is invisible until after the fact.
        if (ActiveTool == Tool.Port)
        {
            // TryBuildPortPlacement runs UpdateSnapMarker itself (it has to — the snap candidate is
            // what decides where the port lands), so the marker stays live for free and the ghost is
            // built from the same answer. A null result means "off metal": the ghost vanishes while
            // the snap marker stays, which is the affordance for "clicking here creates nothing".
            _portGhost = TryBuildPortPlacement(wx, wy, mods, Math.Max(snapTolDbu, 0),
                                               pixelDbu > 0 ? 1.0 / pixelDbu : 0);
            RebuildOverlay();
            return;
        }

        if (_isDrawingTwoPoint)
        {
            if (!leftDown && !_twoPointAwaitingSecondClick) { CancelDrawOp(); return; }
            var (sx, sy) = SnapDrawPoint(wx, wy, mods, snapTolDbu, from: null);
            _drawP2X = sx; _drawP2Y = sy;
            _drawP2RawX = (long)Math.Round(wx); _drawP2RawY = (long)Math.Round(wy);
            RebuildOverlay();
            return;
        }

        if (_drawPoints.Count > 0)
        {
            var pt = SnapDrawPoint(wx, wy, mods, snapTolDbu, from: _drawPoints[^1]);
            _drawCurX = pt.X; _drawCurY = pt.Y;
            RebuildOverlay();
            return;
        }

        // A drawing tool is armed but nothing has been started yet. The query still has to run, or the
        // marker only appears AFTER the first click — which is the half of the owner's report that
        // reads as "there is no snapping": the glyph that says WHERE the click will land is the whole
        // affordance, and by the time it shows up the point is already placed.
        if (IsDrawToolWantingSnap(ActiveTool))
        {
            UpdateSnapMarker((long)Math.Round(wx), (long)Math.Round(wy), mods,
                             Math.Max(snapTolDbu, 0), Math.Max(pixelDbu, 0));
            RebuildOverlay();
        }
    }

    /// <summary>The drawing tools whose points go through <see cref="SnapDrawPoint"/>, and which
    /// therefore want a live marker while merely hovering. Via/Port/Instance/Ruler are NOT here —
    /// each already runs its own query from its own placement path.</summary>
    private static bool IsDrawToolWantingSnap(Tool t) =>
        IsTwoPointDragTool(t) || IsMultiPointTool(t) || t == Tool.Label;

    /// <summary>
    /// The snap stack for a point a DRAWING tool is about to place — the same one a ruler endpoint
    /// gets (<c>SnapRulerPoint</c>, R-rul-9/R-rul-10), and for the same reason: a new primitive whose
    /// corner lands 3 DBU short of the corner it was aimed at is wrong in a way nobody notices.
    ///
    /// <para>Owner report, 2026-09-04: arming the Circle tool with geometry snap ON produced no
    /// snapping and no glyphs. It was not a snap failure — the drawing tools never asked. Every draw
    /// point went through <see cref="LayoutSnapping.SnapPoint"/>, which is GRID snap alone, and
    /// <c>UpdateSnapMarker</c> — the only thing that populates the marker AND the only thing that
    /// resolves a candidate — was reached from the Select, Ruler, Port and Instance paths only.</para>
    ///
    /// <para><b>Geometry snap outranks the angle constraint</b>, exactly as it does for a ruler: a
    /// snapped point is a stronger statement of intent than a held modifier. <paramref name="from"/>
    /// is the previous point of a multi-point run (null for the first point, and for the two-point
    /// tools, which have no angle constraint of their own) — unlike the ruler this passes the
    /// DOCUMENT's own <see cref="LayoutView.AngleMode"/>, since here the constraint is about the
    /// artwork being authored rather than about a measurement taken across it.</para>
    /// </summary>
    private (long X, long Y) SnapDrawPoint(double wx, double wy, KeyModifiers mods, long snapTolDbu,
                                           (long X, long Y)? from)
    {
        UpdateSnapMarker((long)Math.Round(wx), (long)Math.Round(wy), mods, Math.Max(snapTolDbu, 0), 1);
        if (_snapCandidateIsRealTarget && _currentSnapCandidate is { } target) return (target.X, target.Y);

        // R-dup-2: Alt arms a duplicate drag; it no longer suspends snap.
        return from is { } first
            ? LayoutSnapping.ConstrainAndSnap(first.X, first.Y, wx, wy, Model.AngleMode, Model.SnapDbu, suspendSnap: false)
            : LayoutSnapping.SnapPoint(wx, wy, Model.SnapDbu, suspend: false);
    }

    /// <summary><paramref name="snapTolDbu"/> is geometry snap's own tolerance in DBU, as everywhere
    /// else. 0 (the default) falls back to whatever the last query ran at — the release lands on the
    /// same point the last MOVE was previewing, so re-deriving it with grid snap alone would quietly
    /// throw away a snap the user had already been shown (which is what committed a rect corner to the
    /// grid while its ghost sat on the geometry).</summary>
    public void OnPointerReleased(double wx, double wy, KeyModifiers mods, long snapTolDbu = 0)
    {
        if (_emRegionPick is not null) { EmRegionRelease(wx, wy); return; }

        if (_cropArmed) { CropRelease(wx, wy); return; }

        if (ImpedanceScopeArmed) { ImpedanceScopeRelease(wx, wy); return; }

        if (ActiveTool == Tool.Select) { HandleSelectRelease(wx, wy); return; }

        if (!_isDrawingTwoPoint || _twoPointAwaitingSecondClick) return;
        var (sx, sy) = SnapDrawPoint(wx, wy, mods, snapTolDbu > 0 ? snapTolDbu : _snapQueryLastTolDbu, from: null);
        _drawP2X = sx; _drawP2Y = sy;
        _drawP2RawX = (long)Math.Round(wx); _drawP2RawY = (long)Math.Round(wy);
        if (ReleasedWherePressed())
        {
            _twoPointAwaitingSecondClick = true;
            RebuildOverlay();
            return;
        }
        FinishTwoPointDraw();
    }

    /// <summary>The first press of a two-point draw came up without dragging: the pointer moved less than
    /// <see cref="TwoPointClickTolerancePx"/> on screen (not at all, when no zoom is known yet). Judged on the
    /// RAW pointer, never the snapped corners — a real drag shorter than one snap step still draws a one-step
    /// shape (<c>LayoutL1FixTests</c>).</summary>
    private bool ReleasedWherePressed()
    {
        double dx = _drawP2RawX - _drawP1RawX, dy = _drawP2RawY - _drawP1RawY;
        double movedDbu = Math.Sqrt(dx * dx + dy * dy);
        return LastZoomPxPerDbu > 0 ? movedDbu * LastZoomPxPerDbu < TwoPointClickTolerancePx : movedDbu == 0;
    }

    public void OnTextInput(string text)
    {
        if (!_isTypingLabel || string.IsNullOrEmpty(text)) return;
        string printable = new string(text.Where(c => !char.IsControl(c)).ToArray());
        if (printable.Length == 0) return;
        _labelBuffer += printable;
        RebuildOverlay();
    }

    public void OnKeyDown(Key key, KeyModifiers mods)
    {
        if (_pastePlacementShapes is not null)
        {
            if (key == Key.Escape) CancelPastePlacement();
            // Enter/Return places the ghost at the coordinates it was COPIED from, so a fragment
            // pasted into a second .clay lands exactly on top of where it sits in the first
            // (owner, 2026-09-09). Deliberately inside the paste branch's own "the ghost owns the
            // keyboard" block: while something is attached to the cursor, Enter can only mean
            // "put it down".
            else if (key is Key.Enter or Key.Return) CommitPastePlacementAtSource();
            return;
        }

        // §9B.12: F5 moves the selected ruler's readout — the SAME key the schematic and symbol
        // editors already use for "move the text of the thing that is selected", so it is one gesture
        // across the application rather than a third spelling of it. While the gesture is live it owns
        // the keyboard: only Escape (below) gets through, so a stray letter cannot arm a drawing tool
        // out from under a label the user is carrying.
        if (_rulerLabelMove is not null)
        {
            if (key == Key.Escape) { CancelRulerLabelMove(); RebuildOverlay(); }
            return;
        }

        if (_portReturnPickFor is not null)
        {
            if (key == Key.Escape) { CancelPortReturnPick(); RebuildOverlay(); }
            return;
        }

        if (_emRegionPick is not null)
        {
            if (key == Key.Escape) CancelEmRegionPick();
            return;
        }

        if (_cropArmed)
        {
            if (key == Key.Escape) CancelCropPick();
            return;
        }

        if (_artworkPointPick is not null)
        {
            if (key == Key.Escape) CancelArtworkPointPick();
            return;
        }

        if (ImpedanceScopeArmed)
        {
            if (key == Key.Escape) CancelImpedanceScopeTool();
            return;
        }

        if (_isTypingLabel)
        {
            if (key == Key.Escape) { CancelDrawOp(); ActiveTool = Tool.Select; return; }
            if (key == Key.Enter || key == Key.Return) { CommitLabel(); return; }
            if (key == Key.Back && _labelBuffer.Length > 0) { _labelBuffer = _labelBuffer[..^1]; RebuildOverlay(); }
            return;
        }

        // Below the label-typing branch on purpose, so F5 cannot start a second text gesture while
        // one is already running.
        if (key == Key.F5) { BeginMoveRulerLabel(); return; }

        // brief-snap-distance-and-geometry-snap.md — R-snp-1: F9 toggles this document's own snap
        // distance on/off (AutoCAD's grid-snap toggle). R-snp-6: F3 and 's' both toggle geometry snap
        // (confirmed free — no existing single-letter tool shortcut in this editor). None of these are
        // gated on ActiveTool — they are view toggles, not tool state.
        //
        // BARE 's' ONLY, guarded exactly like D and M below. Owner report, 2026-08-29: ⌘S in a
        // FLOATING layout window toggled geometry snap instead of saving. Ctrl/Cmd+S is claimed by a
        // window KeyBinding, and Avalonia processes KeyBindings from the focused element up to the
        // root BEFORE the routed KeyDown event is raised at all — so while docked, WorkspaceWindow's
        // own Ctrl/Meta+S marked the key handled and this line never ran. A torn-off document lives
        // in a CrfHostWindow, which had no Save binding, so the keystroke reached here instead and
        // the snap toggle was the only thing that happened. The host window now binds Save
        // (WorkspaceViewModel.WireWindowUndo), and this guard is the other half: a KeyBinding whose
        // CanExecute is false neither executes NOR marks the key handled, so without it ⌘S on a
        // clean document would still fall through and toggle snap. Alt is excluded for the same
        // reason it is on D — Alt arms a duplicate drag.
        if (key == Key.F9) { ToggleSnapDbuEnabled(); return; }
        if (key == Key.F3
            || (key == Key.S && (mods & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) == 0))
        {
            GeometrySnapEnabled = !GeometrySnapEnabled;
            return;
        }

        // ── D ARMS THE RULER TOOL ───────────────────────────────────────────────────────────
        //
        // "Dimension" — the CAD term for this object, and literally the DXF entity it exports as
        // (§9B.10). Audited against every other bare letter this editor already takes before it was
        // chosen: F is Zoom to Fit, M mirror, R rotate, S geometry snap, W the wire tool. D was free.
        //
        // Ctrl/Cmd+D is Duplicate and is excluded here, the same way R guards Ctrl+R (Run) and W
        // guards Ctrl+W (Close) — this editor already has two letters whose bare and Ctrl forms mean
        // different things, so a third is a pattern rather than a surprise. Alt is excluded too, since
        // Alt arms a duplicate drag.
        //
        // Deliberately NOT gated on the active tool, unlike W: arming one tool from another is what
        // the toolbar button already does, and making the keyboard take a detour through Select first
        // would be a rule with nothing behind it. It IS excluded while a label is being typed (the
        // branch above returns first, so "d" stays a character) and while any drag is in progress,
        // where switching tools would abandon a gesture mid-way.
        if (key == Key.D
            && (mods & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) == 0
            && _selectDragKind == SelectDragKind.None
            && _handleDragKind == HandleDragKind.None
            && _scaleDragKind == ScaleDragKind.None)
        {
            ActiveTool = Tool.Ruler;
            return;
        }

        // Mirrors SymbolEditorViewModel.OnKeyDown's Escape contract exactly: any in-progress
        // operation (a non-Select tool being active counts as one) cancels and switches to Select;
        // only when genuinely idle ON the Select tool does Escape clear the selection instead.
        // CancelDrawOp() must be called explicitly here (not left to OnActiveToolChanged alone) —
        // when ActiveTool is ALREADY Select but a marquee/move drag is in progress, assigning
        // `ActiveTool = Tool.Select` is a no-op (same value) and its partial change handler never
        // fires, so relying on that alone would silently leave the drag running.
        if (key == Key.Escape)
        {
            // L1h R-L1h-5: Scale mode (no drag in progress) is its own escape-able state — Escape
            // exits it and restores L1d's single-shape handles, exactly like leaving a drawing tool,
            // WITHOUT also clearing the selection (a mode toggle isn't a destructive operation).
            if (_scaleDragKind == ScaleDragKind.None && ScaleModeActive) { ScaleModeActive = false; return; }

            // The WIRE tool counts as an active operation, and it is listed first because it is the
            // one the user is most likely to be in when they reach for Escape on a wirebond cell
            // (owner, 2026-08-17: "Escape disarms and sets to select mode; a second Escape deselects
            // all objects"). Disarming also abandons a half-placed wire — WireDrawArmed's setter
            // cancels the draw — so the two-press contract holds whether the first foot is down or not.
            bool hasActiveOp = WireOperationInProgress
                             || ActiveTool != Tool.Select
                             || RulerEndpointDragActive
                             || RulerLabelMoveActive
                             || _isDrawingTwoPoint
                             || _drawPoints.Count > 0
                             || _selectDragKind != SelectDragKind.None
                             || _handleDragKind != HandleDragKind.None
                             || _scaleDragKind != ScaleDragKind.None;

            if (hasActiveOp)
            {
                WireDrawArmed = false;
                WireRotateArmed = false;
                CancelDrawOp();
                ActiveTool = Tool.Select;
            }
            else
            {
                // EVERYTHING the user can have selected in this view, which on a wirebond cell is
                // three kinds and not two: shapes and instances (SetSelection clears both) plus the
                // wires, which live in the overlay's own selection and are reached nowhere else.
                SetSelection([]);
                ClearWireSelection();
                _cycleCache.Clear();
            }
            return;
        }

        // ── AND R ROTATES WHAT YOU ARE CARRYING ON THE PLACEMENT GHOST ──────────────────────
        //
        // Reported from the field, 2026-09-21: a footprint could not be turned once a part type had
        // been picked and the ghost was on the cursor — it had to be dropped, rotated and placed
        // again. Both halves of that were true. The ghost carried no angle at all (see the fields in
        // LayoutEditorViewModel.Instances.cs), and the branch below is gated on the SELECT tool,
        // which the Instance tool is not — so the key fell through to nothing whichever way it was
        // fixed.
        //
        // AHEAD of the mid-drag branch and of the Select-tool block, on the paste ghost's own rule:
        // while something is attached to the cursor, that something owns the keys it acts on. The
        // keys are the editor's existing pair rather than a third spelling — R/Shift+R to turn,
        // M/Shift+M to flip — so aiming a part before it is down and turning it after it is down are
        // the same gesture at two moments.
        //
        // No undo entry, and none is missing: nothing has been placed yet. Escape still disarms the
        // whole placement, angle and all.
        if (IsInstancePlacementActive
            && (mods & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) == 0
            && key is Key.R or Key.M)
        {
            if (key == Key.R) RotateInstancePlacement(clockwise: mods.HasFlag(KeyModifiers.Shift));
            else              MirrorInstancePlacement(horizontal: !mods.HasFlag(KeyModifiers.Shift));
            return;
        }

        // ── R ROTATES WHAT YOU ARE CARRYING, MID-DRAG ───────────────────────────────────────
        //
        // Owner request, 2026-08-25: "allow user to press 'R' to rotate port in the middle of a live
        // drag (it currently rotates if not during a drag)", then "can this work for any object?" —
        // yes, and it is written that way: RotateSelection already handles shapes, instances and
        // wires, so nothing here is port-specific. Aiming a port while carrying it is just the case
        // that makes the gap obvious, because a port's whole job is which way it faces.
        //
        // The block below is gated on NO drag being in progress, which is what swallowed the key —
        // measured before this: R mid-drag left the port's direction untouched. This runs first, and
        // only for the MOVE drag: a handle or scale drag is reshaping ONE shape against a grabbed
        // point, and rotating the thing under that point mid-gesture has no coherent meaning.
        //
        // The preview follows immediately because Overlay.DragOverrides is rebuilt from
        // Model.Shapes + the live delta on every rebuild — the rotation lands in the model, and the
        // next rebuild carries it. It rotates about the selection's ORIGINAL centre (the model has
        // not moved yet; only the preview has), which is the same result as rotating after the drop.
        //
        // TWO UNDO ENTRIES, deliberately: the rotate commits when pressed and the move commits at
        // release. That also means Escape — which cancels the MOVE — leaves the rotation applied,
        // because the rotation was a completed edit and not part of the drag.
        if (ActiveTool == Tool.Select && _selectDragKind == SelectDragKind.Move
            && (mods & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) == 0
            && key == Key.R)
        {
            RotateSelection(clockwise: mods.HasFlag(KeyModifiers.Shift));
            RebuildOverlay();
            return;
        }

        if (ActiveTool == Tool.Select && _selectDragKind == SelectDragKind.None && _handleDragKind == HandleDragKind.None)
        {
            bool ctrlOrMeta = (mods & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            if (ctrlOrMeta && key == Key.A) { SelectAllCommand.Execute(null); return; }

            // W arms the wire tool — the same key the wBond editor has always used for it, so the
            // gesture is one thing wherever the wires are being drawn. Any layout: arming gives one
            // without wires its wire layer. ctrlOrMeta is excluded so no Ctrl/Cmd+W (close) is ever stolen.
            if (!ctrlOrMeta && key == Key.W) { WireDrawArmed = true; return; }

            // ALT+R arms the ANGLE-WIRE tool — swing a wire about its far end (WB26a). Before plain
            // R, because Alt+R must not also fall through to the 90° rotate: the two are different
            // gestures on the same letter, which is the owner's own suggestion and reads well because
            // one is "turn what is selected" and the other is "let me aim this wire".
            if (!ctrlOrMeta && key == Key.R && (mods & KeyModifiers.Alt) != 0 && HasWireDesign)
            {
                WireRotateArmed = true;
                return;
            }

            // R / Shift+R rotate the selection, same keys and same sense as the Schematic Editor.
            // Guarded on ctrlOrMeta being false so Ctrl/Cmd+R (Run) is never stolen.
            if (!ctrlOrMeta && key == Key.R)
            {
                RotateSelection(clockwise: mods.HasFlag(KeyModifiers.Shift));
                return;
            }

            // M / Shift+M mirror horizontally / vertically — again the Schematic Editor's own keys.
            if (!ctrlOrMeta && key == Key.M)
            {
                MirrorSelection(horizontal: !mods.HasFlag(KeyModifiers.Shift));
                return;
            }

            // B flips the selection to the other face of the board (brief-bsp-2) — F is Fit.
            if (!ctrlOrMeta && key == Key.B && (mods & KeyModifiers.Alt) == 0)
            {
                FlipSelection();
                return;
            }
            if (key == Key.Delete || key == Key.Back)
            {
                // §3 "Delete on a selected vertex" takes priority over whole-selection delete when a
                // vertex handle was the last thing clicked (no drag) on the single selection — only
                // ever set with no instance mixed in (TryHandleSelectPressOnHandles's own gate).
                if (_selectedIndices.Count == 1 && _selectedInstanceIndices.Count == 0 && _pickedVertexIndex is { } vIdx)
                { DeleteVertex(_selectedIndices[0], vIdx); return; }
                // brief-L3a-followups.md §2/R-fix-2: DeleteSelection now removes shapes AND instances
                // together as one undo entry — no more separate per-kind dispatch here.
                DeleteSelection(); return;
            }
            if (key is Key.Left or Key.Right or Key.Up or Key.Down)
            {
                NudgeSelection(key, mods); return;
            }
        }

        if (key == Key.Back && _drawPoints.Count > 0)
        {
            _drawPoints.RemoveAt(_drawPoints.Count - 1);
            if (_drawPoints.Count > 0) { _drawCurX = _drawPoints[^1].X; _drawCurY = _drawPoints[^1].Y; }
            RebuildOverlay();
            return;
        }

        if (key == Key.Enter || key == Key.Return)
        {
            if (_drawPoints.Count > 0) FinishMultiPointDraw();
        }
    }

    /// <summary>Escape — leaves the model untouched and clears the overlay (gate 10). Restores the
    /// original shape for an in-progress handle drag (gate 11: "restores the original shape and
    /// pushes no command") — the drag never mutated anything in the model, only the live preview.</summary>
    private void CancelDrawOp()
    {
        _isDrawingTwoPoint = false;
        _twoPointAwaitingSecondClick = false;
        _drawPoints.Clear();
        _isTypingLabel   = false;
        _labelBuffer     = "";
        _typedWidthDbu   = null;
        _typedHeightDbu  = null;
        _portGhost       = null;
        CancelMarqueeIfActive(); // gate 7: leaves _selectedIndices untouched, clears the preview
        _selectDragKind  = SelectDragKind.None;
        _moveLiveDx = 0; _moveLiveDy = 0; _moveHasMoved = false;
        _snapDragActive = false;
        _pointSnapDragActive = false;
        SetDuplicateDragArmed(false);   // R-dup-1: Escape cancels the copy along with the drag
        ResetHandleDragState();
        ResetScaleDragState();
        // Escape mid-drag: nothing committed, no undo entry — the parameters were never touched,
        // because a handle drag only ever writes on release.
        ResetPCellHandleDragState();
        CancelInstancePlacement();
        // §9B.5 R-rul-8: "the ruler needs no new escape logic, only to be one of them" — a half-placed
        // ruler is abandoned here, on the same path every other drawing tool's in-progress geometry is.
        CancelRulerPlacement();
        CancelRulerEndpointDrag();
        CancelRulerLabelMove();
        OnPropertyChanged(nameof(IsDrawingRect));
        RebuildOverlay();
    }

    private void FinishTwoPointDraw()
    {
        var shape = BuildTwoPointShape(_drawP1X, _drawP1Y, _drawP2X, _drawP2Y, _typedWidthDbu, _typedHeightDbu,
            _drawP2RawX - _drawP1RawX, _drawP2RawY - _drawP1RawY);
        _isDrawingTwoPoint = false;
        _twoPointAwaitingSecondClick = false;
        _typedWidthDbu  = null;
        _typedHeightDbu = null;
        if (shape is not null) Execute(new AddShapeCommand(Model, shape));
        ClearSnapReferences();   // the references were for this shape
        OnPropertyChanged(nameof(IsDrawingRect));
        RebuildOverlay();
    }

    private void FinishMultiPointDraw()
    {
        int minPts = ActiveTool == Tool.Polygon ? 3 : 2;
        if (_drawPoints.Count >= minPts)
        {
            var shape = BuildMultiPointShape(_drawPoints);
            if (shape is not null) Execute(new AddShapeCommand(Model, shape));
        }
        _drawPoints.Clear();
        ClearSnapReferences();   // the references were for this shape
        RebuildOverlay();
    }

    private void CommitLabel()
    {
        if (!string.IsNullOrWhiteSpace(_labelBuffer))
        {
            // Owner report: a label could still "disappear" the instant Enter was pressed — the
            // in-progress ghost was already boosted to a visible minimum (R-lbl-2), but the COMMITTED
            // shape used the raw technology/fallback default unboosted, which can still be sub-pixel at
            // a zoomed-out view even though it's a perfectly sensible size at the technology's own
            // typical zoom. The committed height now gets the SAME visibility floor as the ghost,
            // using the zoom captured when typing started — never retroactive, never touches an
            // existing label, and a no-op when the caller didn't supply a zoom (matches every prior
            // caller/test that doesn't pass one).
            long height = LayoutRenderer.EffectiveVisibleLabelHeightDbu(_labelHeightDbu, _labelZoomPxPerDbu);
            var shape = new LabelShape
            {
                Layer    = CurrentLayerKey,
                X        = _labelAnchorX,
                Y        = _labelAnchorY,
                Text     = _labelBuffer,
                Height   = height,
                Rotation = LayoutRotation.R0,
                IsPort   = false,   // port placement belongs with the EM work, not here
            };
            Execute(new AddShapeCommand(Model, shape));
        }
        _isTypingLabel = false;
        _labelBuffer   = "";
        RebuildOverlay();
    }

    /// <summary>R-lbl-2: the "Typing label…" hint shown in the toolbar's <see cref="DrawReadoutText"/>
    /// readout while <see cref="_isTypingLabel"/> — appears on the first keypress/click that arms
    /// typing and clears the instant <see cref="CommitLabel"/> or <see cref="CancelDrawOp"/> runs
    /// (both flip <c>_isTypingLabel</c> false then call <see cref="RebuildOverlay"/>, so there is no
    /// separate clear path to keep in sync). Notes when the label is smaller than the zoom captured at
    /// typing-start can show — <see cref="_labelZoomPxPerDbu"/> is 0 (skip the note) whenever the
    /// caller didn't supply it.</summary>
    private string BuildLabelTypingStatus()
    {
        const string Hint = "Typing label — Enter to commit, Esc to cancel";
        if (_labelZoomPxPerDbu <= 0) return Hint;

        double pixelHeight = _labelHeightDbu * _labelZoomPxPerDbu;
        return pixelHeight < LayoutRenderer.MinVisibleLabelDevicePixels
            ? Hint + " (smaller than the current zoom can show)"
            : Hint;
    }

    // ── Shape builders ─────────────────────────────────────────────────────────

    /// <summary>Expands a snap-collapsed rect axis to one snap step when the RAW (unsnapped) drag on
    /// that axis was non-zero — i.e. the pointer genuinely moved there, and the snap grid alone ate
    /// the extent (Bug 2 item 2: a huge snap step relative to a sane-but-small viewport made this the
    /// common case, not a rare one). Returns false (leave collapsed) when the raw axis delta really
    /// is zero — a straight-line drag or a stationary click must not fabricate a dimension the
    /// pointer never moved through.</summary>
    private bool TryExpandDegenerateAxis(ref long a1, ref long a2, long rawDelta)
    {
        if (a1 != a2) return true;         // not collapsed — nothing to do
        if (rawDelta == 0) return false;   // genuinely no movement on this axis
        a2 = a1 + Math.Sign(rawDelta) * OneSnapStepDbu;
        return true;
    }

    private LayoutShape? BuildTwoPointShape(long x1, long y1, long x2, long y2, long? typedW, long? typedH, long rawDx, long rawDy)
    {
        switch (ActiveTool)
        {
            case Tool.Rect:
            {
                long rx1, ry1, rx2, ry2;
                if (typedW is not null || typedH is not null)
                {
                    long w = typedW ?? Math.Abs(x2 - x1);
                    long h = typedH ?? Math.Abs(y2 - y1);
                    if (w <= 0 || h <= 0) return null;
                    rx1 = x1; ry1 = y1; rx2 = x1 + w; ry2 = y1 + h;
                }
                else
                {
                    long ax1 = x1, ax2 = x2, ay1 = y1, ay2 = y2;
                    if (!TryExpandDegenerateAxis(ref ax1, ref ax2, rawDx)) return null;
                    if (!TryExpandDegenerateAxis(ref ay1, ref ay2, rawDy)) return null;
                    rx1 = Math.Min(ax1, ax2); rx2 = Math.Max(ax1, ax2);
                    ry1 = Math.Min(ay1, ay2); ry2 = Math.Max(ay1, ay2);
                }
                return new RectShape { Layer = CurrentLayerKey, X1 = rx1, Y1 = ry1, X2 = rx2, Y2 = ry2 };
            }

            case Tool.RoundedRect:
            {
                long ax1 = x1, ax2 = x2, ay1 = y1, ay2 = y2;
                if (!TryExpandDegenerateAxis(ref ax1, ref ax2, rawDx)) return null;
                if (!TryExpandDegenerateAxis(ref ay1, ref ay2, rawDy)) return null;
                long rx1 = Math.Min(ax1, ax2), rx2 = Math.Max(ax1, ax2);
                long ry1 = Math.Min(ay1, ay2), ry2 = Math.Max(ay1, ay2);
                long shorter = Math.Min(rx2 - rx1, ry2 - ry1);
                long radius = Math.Min(_cornerRadiusDbu ?? (long)Math.Round(shorter * AutoCornerRadiusFraction), shorter / 2);
                return new RoundedRectShape { Layer = CurrentLayerKey, X1 = rx1, Y1 = ry1, X2 = rx2, Y2 = ry2, CornerRadius = radius };
            }

            case Tool.Circle:
            {
                double dx = x2 - x1, dy = y2 - y1;
                long r = (long)Math.Round(Math.Sqrt(dx * dx + dy * dy));
                if (r <= 0)
                {
                    // Same idea as the rect axes: a snap-collapsed radius with a genuinely non-zero
                    // raw drag gets a minimum-size circle instead of nothing; a real click (raw
                    // distance also zero) still yields no shape.
                    if (rawDx == 0 && rawDy == 0) return null;
                    r = OneSnapStepDbu;
                }
                return new CircleShape { Layer = CurrentLayerKey, Cx = x1, Cy = y1, R = r };
            }

            default:
                return null;
        }
    }

    private LayoutShape? BuildMultiPointShape(IReadOnlyList<(long X, long Y)> points)
    {
        if (points.Count == 0) return null;
        var xy = new long[points.Count * 2];
        for (int i = 0; i < points.Count; i++) { xy[2 * i] = points[i].X; xy[2 * i + 1] = points[i].Y; }

        return ActiveTool switch
        {
            Tool.Polygon => new PolygonShape { Layer = CurrentLayerKey, Xy = xy },
            Tool.Path    => new PathShape { Layer = CurrentLayerKey, Xy = xy, Width = _pathWidthDbu, End = CurrentPathEndStyle },
            _ => null,
        };
    }

    // ── Overlay + live readout rebuild ───────────────────────────────────────────

    private void RebuildOverlay()
    {
        UpdatePadFollowPreview();
        RefreshDragDelta();
        LayoutShape? inProgress = null;

        if (_isDrawingTwoPoint)
        {
            inProgress = BuildTwoPointShape(_drawP1X, _drawP1Y, _drawP2X, _drawP2Y, _typedWidthDbu, _typedHeightDbu,
                _drawP2RawX - _drawP1RawX, _drawP2RawY - _drawP1RawY);
            DrawReadoutText = ComputeTwoPointReadout();
            if (ActiveTool == Tool.Rect)
            {
                long w = _typedWidthDbu ?? Math.Abs(_drawP2X - _drawP1X);
                long h = _typedHeightDbu ?? Math.Abs(_drawP2Y - _drawP1Y);
                DrawWidthText  = LayoutUnits.Format(w, DisplayUnit, Model.DbuPerMicron);
                DrawHeightText = LayoutUnits.Format(h, DisplayUnit, Model.DbuPerMicron);
            }
        }
        else if (_drawPoints.Count > 0)
        {
            var preview = new List<(long X, long Y)>(_drawPoints) { (_drawCurX, _drawCurY) };
            inProgress = BuildMultiPointShape(preview);
            DrawReadoutText = ComputeMultiPointReadout();
        }
        else if (_isTypingLabel)
        {
            inProgress = new LabelShape
            {
                Layer = CurrentLayerKey, X = _labelAnchorX, Y = _labelAnchorY,
                Text  = (_labelBuffer.Length > 0 ? _labelBuffer : "") + "|", Height = _labelHeightDbu,
            };
            DrawReadoutText = BuildLabelTypingStatus();
        }
        else if (_portGhost is { } portGhost)
        {
            inProgress = portGhost;
            // NO READOUT (owner, 2026-09-09). The other tools' readouts are MEASUREMENTS — a rect's
            // size, a line's length, a handle's parameter — and they earn the space they take on the
            // canvas. The Port tool's was a fixed sentence carrying no number at all, and now that the
            // ghost draws the mark a click will actually land (an edge port's bar at the face, an
            // interior port's ring at the cursor) it does not even say which of the two you are about
            // to get. The ghost says everything the sentence did, in the place the user is looking.
            DrawReadoutText = "";
        }
        else
        {
            // A parameter-handle drag owns the readout for its whole gesture — it is set INSIDE the
            // rebuild rather than before it, because this method is the one place that decides what
            // the readout says and an assignment made before calling it would simply be overwritten.
            DrawReadoutText = _pcellHandleDrag?.Readout ?? "";
        }

        LayoutMarquee? marquee = _selectDragKind == SelectDragKind.Marquee
            ? new LayoutMarquee(_selectPressWX, _selectPressWY, _marqueeCurX, _marqueeCurY)
            : EmRegionRubberBand ?? CropRubberBand;

        // brief-L3a-followups.md §2/R-fix-2: Move now covers BOTH kinds together (no more separate
        // MoveInstance drag kind) — this block and the shape one just below it are independent `if`s,
        // both gated on the SAME _selectDragKind == Move, each naturally a no-op when its own selected-
        // index list is empty.
        // R-dup-1: a DUPLICATE drag deliberately produces no drag overrides at all. The overrides
        // channel means "draw this object somewhere else", which is the one thing a duplicate must not
        // do — the original has to stay visibly put while the copy follows the cursor. The copy rides
        // the PASTE GHOST channel further down instead, which already draws un-indexed geometry that
        // is not in the model yet. That is exactly what an uncommitted duplicate is.
        bool duplicating = _selectDragKind == SelectDragKind.Move && DuplicateDragArmed;

        IReadOnlyDictionary<int, LayoutInstance> instanceDragOverrides = EmptyInstanceDragOverrides;
        if (!duplicating && _selectDragKind == SelectDragKind.Move && (_moveLiveDx != 0 || _moveLiveDy != 0))
        {
            var dict = new Dictionary<int, LayoutInstance>();
            foreach (var idx in MovableSelectedInstanceIndices)
            {
                var clone = LayoutGeometry.Clone(Model.Instances[idx]);
                LayoutGeometry.TranslateBy(clone, _moveLiveDx, _moveLiveDy);
                dict[idx] = clone;
            }
            instanceDragOverrides = dict;
        }
        else if (DesignatorDragOverride() is { } designatorOverride)
        {
            // brief-footprint-4b R-fp4b-6a — the designator drag rides the SAME channel, carrying a
            // clone whose only difference is its label offset. The renderer already draws a
            // placement's designator from whatever instance it is handed, so there is no preview path
            // here at all.
            instanceDragOverrides = new Dictionary<int, LayoutInstance>
                { [designatorOverride.Key] = designatorOverride.Value };
        }
        else if (_pcellHandleDrag is { } pinDrag && IsPinMoving(pinDrag))
        {
            // R-pch-4b: a pinned-anchor grip drag moves the whole instance so the anchor holds its
            // world position. Riding the EXISTING instance-drag-override channel means the renderer
            // needed no change at all — it already substitutes an overridden instance for the stored
            // one, which is exactly what this is.
            instanceDragOverrides = new Dictionary<int, LayoutInstance>
                { [pinDrag.InstanceIndex] = PreviewInstance(pinDrag) };
        }

        IReadOnlyDictionary<int, LayoutShape> dragOverrides = EmptyDragOverrides;
        bool dragCarriesPortMetal = false;
        if (!duplicating && _selectDragKind == SelectDragKind.Move && (_moveLiveDx != 0 || _moveLiveDy != 0))
        {
            var dict = new Dictionary<int, LayoutShape>();
            // Owner report, 2026-09-09: a port's orientation did not update while it was being
            // dragged, only on mouse-up. The reseat rule ran only at COMMIT, so the
            // arrow held its old angle for the whole gesture and turned on release, which is the one
            // moment it is no longer any use for aiming. Built only when the selection actually holds
            // a port, so an ordinary shape drag pays nothing for it.
            LayoutPortDirection.ConductorLookup? portConductorAt = null;
            var movable = MovableSelectedIndices(_selectedIndices);
            // EXACTLY ReseatMovedPortDirections' own guards, because the preview and the commit have
            // to answer the same question: a selection that also carries geometry (or an instance) is
            // moving the CONDUCTOR along with the port, and their relative geometry cannot change —
            // so nothing is re-seated, and the preview must not turn an arrow the commit will leave
            // alone.
            bool reseatPorts = _selectedInstanceIndices.Count == 0
                && movable.Count > 0
                && movable.All(i => Model.Shapes[i] is LabelShape);
            dragCarriesPortMetal = !reseatPorts;

            foreach (var idx in movable)
            {
                var clone = LayoutGeometry.Clone(Model.Shapes[idx]);
                LayoutGeometry.TranslateBy(clone, _moveLiveDx, _moveLiveDy);

                if (reseatPorts && clone is LabelShape { IsPort: true } portClone
                    && Model.Shapes[idx] is LabelShape original)
                {
                    portConductorAt ??= LayoutConductorLookup.LookupFor(Model, DrawTechnology, InstanceBaseDir);
                    var seat = LayoutPortDirection.Reseat(portConductorAt, original, _moveLiveDx, _moveLiveDy);
                    portClone.PortDirection = seat.Direction;
                    portClone.PortLayer     = seat.Layer;
                    portClone.PortKind      = seat.Kind;
                }

                dict[idx] = clone;
            }
            // R-dfr34-5-4: the ground vias the commit will carry, drawn where they will land.
            foreach (var idx in GroundViaFollowersOfDrag())
            {
                var clone = LayoutGeometry.Clone(Model.Shapes[idx]);
                LayoutGeometry.TranslateBy(clone, _moveLiveDx, _moveLiveDy);
                dict[idx] = clone;
            }
            dragOverrides = dict;
        }
        else if (_handleDragKind != HandleDragKind.None && _handleDragPreview is not null)
        {
            // L1d: the live handle-drag preview reuses the SAME dragOverrides mechanism L1c's move
            // uses (brief §1: "render a preview through the existing dragOverrides mechanism").
            dragOverrides = new Dictionary<int, LayoutShape> { [_handleDragShapeIndex] = _handleDragPreview };
        }
        else if (_scaleDragKind != ScaleDragKind.None && _scaleDragMoved)
        {
            // L1h: the live bbox-scale preview reuses the SAME mechanism — it is already N-shape-
            // capable (L1c's move preview built it that way), so a multi-shape scale needs no new
            // preview plumbing beyond computing the scaled clones themselves.
            var (scaled, _) = BuildScaledShapes(_scaleDragOriginals, _scaleLiveFactorX, _scaleLiveFactorY, _scaleAnchorX, _scaleAnchorY);
            var dict = new Dictionary<int, LayoutShape>();
            for (int k = 0; k < _scaleDragIndices.Count; k++) dict[_scaleDragIndices[k]] = scaled[k];
            dragOverrides = dict;
            UpdateScaleReadoutText();
        }

        IReadOnlyList<LayoutShape>? pastePreview = null;
        IReadOnlyList<LayoutOverlay.GhostInstance>? pasteInstancePreview = null;
        // §9B: the ruler half of the paste/duplicate ghost. Owner report, 2026-08-27 — Alt+dragging a
        // ruler committed the copy correctly but showed nothing while aiming it, because rulers rode
        // the COMMIT path (CommitDuplicateDrag) and not the ghost path. Same gap applied to Ctrl+V.
        IReadOnlyList<RulerAnnotation>? pasteRulerPreview = null;
        if (_pastePlacementShapes is { } pasteShapes)
        {
            long dx = _pasteCursorX - _pastePlacementAnchorX;
            long dy = _pasteCursorY - _pastePlacementAnchorY;
            if (pasteShapes.Count > 0) pastePreview = LayoutFragment.Translate(pasteShapes, dx, dy);
            if (_pastePlacementRulers.Count > 0)
                pasteRulerPreview = LayoutFragment.Translate(_pastePlacementRulers, dx, dy);

            // The instance half of the ghost (owner report: the ports followed the cursor and the
            // MLIN did not). Translated the same way and by the same delta as the shapes, so the two
            // halves of one fragment can never drift apart mid-gesture.
            if (_pastePlacementInstances.Count > 0)
            {
                var moved = LayoutFragment.Translate(_pastePlacementInstances, dx, dy);
                var ghosts = new List<LayoutOverlay.GhostInstance>(moved.Count);
                for (int i = 0; i < moved.Count; i++)
                    ghosts.Add(new LayoutOverlay.GhostInstance(
                        moved[i],
                        CellHierarchy.InstanceBbox(moved[i], InstanceBaseDir),
                        i < _pastePlacementInstanceBoxOnly.Length && _pastePlacementInstanceBoxOnly[i]));
                pasteInstancePreview = ghosts;
            }
        }
        else if (duplicating && (_moveLiveDx != 0 || _moveLiveDy != 0))
        {
            var shapeIndices = MovableSelectedIndices(_selectedIndices);
            if (shapeIndices.Count > 0)
                pastePreview = LayoutFragment.Translate(
                    shapeIndices.Select(i => Model.Shapes[i]).ToList(), _moveLiveDx, _moveLiveDy);

            var srcInstances = SelectedInstancesForDuplicate();
            if (srcInstances.Count > 0)
            {
                var moved = LayoutFragment.Translate(srcInstances, _moveLiveDx, _moveLiveDy);
                var ghosts = new List<LayoutOverlay.GhostInstance>(moved.Count);
                for (int i = 0; i < moved.Count; i++)
                    ghosts.Add(new LayoutOverlay.GhostInstance(
                        moved[i],
                        CellHierarchy.InstanceBbox(moved[i], InstanceBaseDir),
                        i < _duplicateGhostBoxOnly.Length && _duplicateGhostBoxOnly[i]));
                pasteInstancePreview = ghosts;
            }

            var srcGhostRulers = SelectedRulers();
            if (srcGhostRulers.Count > 0)
                pasteRulerPreview = LayoutFragment.Translate(srcGhostRulers, _moveLiveDx, _moveLiveDy);
        }

        // L1i: one highlight path, not a committed one and a preview one — the marquee preview IS the
        // prospective outcome (R-L1i-3), so it renders with the exact same accent as a settled
        // selection while a marquee drag is active, and _selectedIndices otherwise. R-fix-3 extends
        // this identically to instances — an instance entering the marquee highlights live the same
        // way a shape does, and un-highlights under Ctrl the same way too, since both previews are
        // built by the exact same CombineMarqueePreview call.
        IReadOnlyList<int> effectiveHighlight = _selectDragKind == SelectDragKind.Marquee
            ? _marqueePreview
            : _selectedIndices;
        IReadOnlyList<int> effectiveInstanceHighlight = _selectDragKind == SelectDragKind.Marquee
            ? _marqueeInstancePreview
            : _selectedInstanceIndices;
        IReadOnlyList<int> effectiveRulerHighlight = _selectDragKind == SelectDragKind.Marquee
            ? _marqueeRulerPreview
            : _selectedRulerIndices;

        // §9B.6: the ruler drag-override channel carries BOTH a whole-ruler move (the shared Move
        // drag, translated by the same live delta the shapes get) and a single-endpoint drag — which
        // is what makes the readout re-measure live while an endpoint is being aimed.
        IReadOnlyDictionary<int, RulerAnnotation>? rulerDragOverrides = null;
        if (_rulerLabelMove is { } labelMove)
        {
            // §9B.12: the label being placed rides the SAME override channel the endpoint drag uses,
            // so the readout's live position, its hit region and its painted bounds all come from one
            // geometry — there is no second "preview label" path that could draw somewhere else.
            rulerDragOverrides = new Dictionary<int, RulerAnnotation> { [labelMove.Index] = labelMove.Preview };
        }
        else if (_rulerEndpointDrag is { } endpointDrag)
        {
            rulerDragOverrides = new Dictionary<int, RulerAnnotation> { [endpointDrag.Index] = endpointDrag.Preview };
        }
        else if (!duplicating && _selectDragKind == SelectDragKind.Move && (_moveLiveDx != 0 || _moveLiveDy != 0)
                 && _selectedRulerIndices.Count > 0)
        {
            var dict = new Dictionary<int, RulerAnnotation>();
            foreach (var idx in _selectedRulerIndices)
            {
                if (idx < 0 || idx >= Model.Rulers.Count) continue;
                var clone = Model.Rulers[idx].Clone();
                clone.TranslateBy(_moveLiveDx, _moveLiveDy);
                dict[idx] = clone;
            }
            rulerDragOverrides = dict;
        }

        Overlay = new LayoutOverlay
        {
            InProgressPrimitive = inProgress,
            SelectedIndices = effectiveHighlight.ToArray(),
            SelectedInstanceIndices = effectiveInstanceHighlight.ToArray(),
            SelectedRulerIndices = effectiveRulerHighlight.ToArray(),
            SelectedDesignatorIndices = _selectedDesignatorIndices.ToArray(),
            RulerDragOverrides = rulerDragOverrides,
            DragCarriesPortMetal = dragCarriesPortMetal,
            RulerPreview = BuildRulerPreview(),
            RulerPastePreview = pasteRulerPreview,
            // §9B.6: endpoint handles render only for a single-ruler selection, mirroring §6.3's
            // vertex-handle rule — and never while another kind is mixed in, since the gesture they
            // advertise (drag this endpoint alone) is not available then.
            ShowRulerEndpointHandles = _selectedRulerIndices.Count == 1
                                       && _selectedIndices.Count == 0 && _selectedInstanceIndices.Count == 0,
            Marquee = marquee,
            DragOverrides = dragOverrides,
            InstanceDragOverrides = instanceDragOverrides,
            PastePreview = pastePreview,
            PastePreviewInstances = pasteInstancePreview,
            // brief-L3a-followups.md §4: the Instance tool's own ghost and the drag-and-drop ghost are
            // two independent state machines (see LayoutEditorViewModel.Instances.cs's own header) that
            // are never simultaneously active in normal use — one overlay slot serves both.
            PendingInstancePlacement = _instancePlacementPending ?? _dragInstancePlacementPending,
            PendingPCellPlacement = _paletteDragGhostView is { } ghostView && _paletteDragPoint is { } pt
                ? (ghostView, pt.X, pt.Y) : null,
            ShowScaleHandles = ShowScaleHandles,
            SnapMarker = _currentSnapCandidate,
            SnapTracking = BuildSnapTrackingOverlay(),
            DrcMarkers = BuildDrcMarkers(),
            LvsMarkers = BuildLvsMarkers(),
            Impedance = BuildImpedanceOverlay(),
            ReviewMarkers = BuildReviewMarkers(),
            NetHighlights = _netHighlights,
            DimOtherCopper = _dimOtherCopper,
            ImpedanceScope = BuildImpedanceScopeOverlay(),
            ArtworkProbe = _artworkProbe,
            Ratsnest = RatsnestLines(),
            // pcell-parameter-handles.md: the selected PCell instance's parameter grips, and — while
            // one is being dragged live — the regenerated artwork to draw in that instance's place.
            PCellHandles = BuildPCellHandleMarkers(instanceDragOverrides),
            PCellHandlePreview = _pcellHandleDrag is { PreviewView: { } handleGhost } dragging
                ? (dragging.InstanceIndex, handleGhost) : null,
        };
    }

    private string ComputeTwoPointReadout()
    {
        string unit = UnitSuffix(DisplayUnit);
        if (ActiveTool == Tool.Circle)
        {
            double dx = _drawP2X - _drawP1X, dy = _drawP2Y - _drawP1Y;
            long r = (long)Math.Round(Math.Sqrt(dx * dx + dy * dy));
            return $"r = {LayoutUnits.Format(r, DisplayUnit, Model.DbuPerMicron)} {unit}";
        }
        long w = _typedWidthDbu ?? Math.Abs(_drawP2X - _drawP1X);
        long h = _typedHeightDbu ?? Math.Abs(_drawP2Y - _drawP1Y);
        return $"{LayoutUnits.Format(w, DisplayUnit, Model.DbuPerMicron)} × {LayoutUnits.Format(h, DisplayUnit, Model.DbuPerMicron)} {unit}";
    }

    private string ComputeMultiPointReadout()
    {
        if (_drawPoints.Count == 0) return "";
        string unit = UnitSuffix(DisplayUnit);

        var last = _drawPoints[^1];
        double segLen = Distance(last.X, last.Y, _drawCurX, _drawCurY);

        double total = segLen;
        for (int i = 1; i < _drawPoints.Count; i++)
            total += Distance(_drawPoints[i - 1].X, _drawPoints[i - 1].Y, _drawPoints[i].X, _drawPoints[i].Y);

        return $"seg {LayoutUnits.Format((long)Math.Round(segLen), DisplayUnit, Model.DbuPerMicron)} · " +
               $"total {LayoutUnits.Format((long)Math.Round(total), DisplayUnit, Model.DbuPerMicron)} {unit}";
    }

    private static double Distance(long x0, long y0, long x1, long y1)
    {
        double dx = x1 - x0, dy = y1 - y0;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // ── Save / load ────────────────────────────────────────────────────────────

    public IAsyncRelayCommand<Window?> SaveLayoutCommand   { get; }
    public IAsyncRelayCommand<Window?> SaveLayoutAsCommand { get; }

    /// <summary>Fired after each successful save with the absolute path of the saved .clay file.</summary>
    public event Action<string>? LayoutSaved;

    /// <summary>Raised when a save fails (e.g. a read-only / unwritable location). The workspace
    /// routes it to the Messages pane. A failed save must surface an error, never crash the app.</summary>
    public event Action<string>? SaveError;

    private async Task SaveLayoutAsync(Window? owner)
    {
        if (CurrentLayoutPath is not null)
            PerformSave(CurrentLayoutPath);
        else
            await SaveLayoutAsAsync(owner);
    }

    private async Task SaveLayoutAsAsync(Window? owner)
    {
        if (owner is null) return;

        IStorageFolder? startFolder = null;
        if (CurrentLayoutPath is { Length: > 0 } p)
        {
            string? dir = Path.GetDirectoryName(p);
            if (dir is not null)
                try { startFolder = await owner.StorageProvider.TryGetReachableFolderAsync(dir); }
                catch { }
        }

        var result = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title                  = "Save Layout",
            DefaultExtension       = "clay",
            SuggestedFileName      = Path.GetFileNameWithoutExtension(CurrentLayoutPath ?? "layout"),
            SuggestedStartLocation = startFolder,
            FileTypeChoices        =
            [
                new FilePickerFileType("circuitRF Layout") { Patterns = ["*.clay"] },
            ],
        });
        if (result is null) return;
        PerformSave(result.Path.LocalPath);
    }

    internal void PerformSave(string path)   // internal for a future save-error regression test
    {
        try
        {
            LayoutPersistence.SaveToFile(path, Model);
        }
        catch (Exception ex)
        {
            // Do NOT mark the document saved or raise LayoutSaved — the file was not written.
            SaveError?.Invoke($"Couldn't save layout to '{path}': {ex.Message}");
            return;
        }
        // WB40: the wires are stem-paired to the .clay, so a Save As has to take them with it —
        // before MarkSaved, which is what writes them. See RetargetWiresForSaveAs.
        RetargetWiresForSaveAs(CurrentLayoutPath, path);

        CurrentLayoutPath = path;
        MarkSaved();
        LayoutSaved?.Invoke(path);
    }
}

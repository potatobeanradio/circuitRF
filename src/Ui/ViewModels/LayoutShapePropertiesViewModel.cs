using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Layout;
using CircuitRF.Ui.Layout;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Ui.Layout.PCells;
using CircuitRF.Ui.Renderers;
using CircuitRF.Ui.Schematic;using CircuitRF.Engine.Mom;   // PlanarPortKind — a port's own type, on the port.


namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Properties panel for the Layout Editor's current shape selection (docs/sonnet-briefs/
/// brief-L1c-selection-and-properties.md §7, restructured by brief-L1j-properties-inspector.md).
/// Mirrors <see cref="SymbolPrimitiveInspectorViewModel"/>'s shape (staged text fields committed on
/// focus-loss/Enter via an explicit Commit* method, combo selections committed immediately via a
/// partial change handler) but for <see cref="LayoutShape"/>:
///
/// - Common to every shape: layer (a combo showing swatch + name, exactly the drawing toolbar's) and
///   net (free text).
/// - Type-specific groups are shown only when EVERY selected shape is that one type; a mixed-type
///   multi-selection shows only the common fields. Within a homogeneous-type multi-selection, a
///   staged text/combo field shows the shared value, or blank when the shapes' values differ — and
///   committing it applies to every one of them as ONE undo entry (<see cref="ApplyToEach{T}"/>
///   folds a <see cref="SetShapeFieldCommand{T}"/> per shape into a single <see cref="CompositeCommand"/>
///   chain, the same pattern <c>CompositeCommand</c> already supports elsewhere).
/// - Dimension fields parse through <see cref="LayoutUnits"/>.
///
/// <b>R-L1j-1 (liveness):</b> <c>_selected</c> is built from <see cref="LayoutEditorViewModel.
/// EffectiveSelectedShapes"/> — the live drag-override clone for an index when a drag preview exists,
/// otherwise the committed model shape — never <c>Model.Shapes</c> directly. This one change is what
/// makes every field (old and new) update on every pointer move of a drag, not just on commit; the
/// refresh TRIGGER (<c>Model.Changed</c> / <c>Overlay</c> PropertyChanged, both already subscribed
/// below) needed no change at all.
///
/// <b>R-L1j-2 (read-only mid-drag):</b> <see cref="IsEditingEnabled"/> is false whenever
/// <c>Overlay.DragOverrides</c> is non-empty — during a drag, <c>_selected</c> holds throwaway preview
/// clones, and a commit would write into geometry that is about to be discarded. Every Commit* method
/// also independently re-checks this at the moment it runs (<see cref="DragBlocksEdits"/>), so a
/// commit is refused even if something bypassed the view's <c>IsEnabled</c> binding.
///
/// <b>R-L1j-3 (never clobber focus):</b> <see cref="SetFocusedField"/> is called by the view's
/// GotFocus/LostFocus handlers; every write this class makes to a text field during
/// <see cref="RefreshFromVm"/> is routed through <see cref="SetTextIfNotFocused"/>, which skips the
/// one field currently under the caret. Escape (<see cref="RevertField"/>) is the one deliberate
/// bypass — it forces a refresh of that field specifically, discarding whatever was typed.
/// </summary>
public sealed partial class LayoutShapePropertiesViewModel : ObservableObject
{
    private LayoutEditorViewModel? _vm;
    private List<LayoutShape> _selected = [];
    private bool _isRefreshing;

    /// <summary>The bound editor VM, exposed so the view's code-behind can open the instance
    /// cell-picker dialog (Re-target…) — it needs <see cref="LayoutEditorViewModel.WorkspaceRootDir"/>/
    /// <see cref="LayoutEditorViewModel.InstanceBaseDir"/> to build it, exactly like the Instance
    /// tool's own placement picker in <c>LayoutEditorView.axaml.cs</c> already does.</summary>
    public LayoutEditorViewModel? EditorVm => _vm;

    /// <summary>The field key (see the Commit*/Error property names below, or a vertex row's
    /// <c>FieldKeyX</c>/<c>FieldKeyY</c>) currently under the caret, or null. Set by the view's
    /// GotFocus/LostFocus handlers — R-L1j-3.</summary>
    private string? _focusedField;

    public static PathEndStyle[]   PathEndStyleOptions { get; } = System.Enum.GetValues<PathEndStyle>();
    public static LayoutRotation[] RotationOptions     { get; } = System.Enum.GetValues<LayoutRotation>();
    public static LabelFontStyle[] LabelStyleOptions   { get; } = System.Enum.GetValues<LabelFontStyle>();

    /// <summary>brief-silkscreen-stroke-font.md R-ssf-8 — Stroke (every label's default) and Sans.</summary>
    public static LabelFont[] LabelFontOptions          { get; } = System.Enum.GetValues<LabelFont>();

    /// <summary>
    /// RP-2b — what an EM port RETURNS THROUGH, as three rows rather than an enum plus a null.
    ///
    /// <para><b>"Ground plane" is a real row and is the FIRST one</b>, because on the model side it
    /// is <c>null</c> and a combo bound to <c>LayoutPortReference?</c> would have to express that as
    /// an absence — which reads as "not set yet" rather than as the answer it actually is. Every port
    /// drawn before RP-2b and every port the Port tool places lands here, and it is the state a user
    /// has to be able to get BACK to.</para>
    /// </summary>
    public static string[] PortReferenceOptions { get; } =
        ["Ground plane", "Coplanar ground", "Second conductor"];

    /// <summary>
    /// <b>What KIND of port this is</b> — the three things a port can be, in the user's words.
    ///
    /// <para>The type lives on the LABEL (<see cref="LabelShape.PortKind"/>, 2026-09-14), so this
    /// combo, the port's own right-click menu on the canvas and the EM setup panel's port list are
    /// three editors of one field. It was in the <c>.cem</c> before that and reachable only from the
    /// setup panel, which is why placing a port in the middle of a trace drew one thing and stored
    /// another (owner report).</para>
    ///
    /// <para>Rows rather than the enum's own names, on <see cref="PortReferenceOptions"/>' terms: the
    /// engine spells the ground-referenced one <c>Internal</c>, which says nothing about what makes
    /// it different from the delta gap beside it.</para>
    /// </summary>
    public static string[] PortKindOptions { get; } =
        ["Edge", "Internal delta gap", "Internal (via)"];

    private static PlanarPortKind KindOfOption(string? option) => option switch
    {
        "Internal delta gap"   => PlanarPortKind.InternalDeltaGap,
        "Internal (via)" => PlanarPortKind.Internal,
        _                      => PlanarPortKind.Edge,
    };

    private static string OptionOfKind(PlanarPortKind kind) => kind switch
    {
        PlanarPortKind.InternalDeltaGap => "Internal delta gap",
        PlanarPortKind.Internal         => "Internal (via)",
        _                               => "Edge",
    };

    /// <summary>docs/design/layout-view.md §9B.3 — the two ruler size modes, for the tri-state combo.
    /// <see cref="RulerStyleOptions"/> is deliberately the SAME <see cref="LabelFontStyle"/> list a
    /// label uses (R-rul-2): one typeface resolver serves both, and a ruler cannot acquire a face a
    /// label cannot.</summary>
    public static RulerSizeMode[] RulerSizeModeOptions { get; } = System.Enum.GetValues<RulerSizeMode>();

    /// <summary>The readout's number spelling (§9B.4) — General, Fixed, or either exponential form.</summary>
    public static LayoutUnits.LayoutNumberFormat[] RulerNumberFormatOptions { get; }
        = System.Enum.GetValues<LayoutUnits.LayoutNumberFormat>();
    public static LabelFontStyle[] RulerStyleOptions   { get; } = System.Enum.GetValues<LabelFontStyle>();

    /// <summary>The readout's anchor — which point of the text block its position names. The EXISTING
    /// label alignment enums, never a parallel pair (R-rul-2's rule, applied to alignment).</summary>
    public static LabelHAlign[] RulerTextHAlignOptions { get; } = System.Enum.GetValues<LabelHAlign>();
    public static LabelVAlign[] RulerTextVAlignOptions { get; } = System.Enum.GetValues<LabelVAlign>();

    // ── Empty state ────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _isEmptyState = true;
    [ObservableProperty] private string _emptyMessage = "Select a shape or instance to inspect.";
    public bool IsNotEmptyState => !IsEmptyState;
    partial void OnIsEmptyStateChanged(bool oldValue, bool newValue) => OnPropertyChanged(nameof(IsNotEmptyState));

    [ObservableProperty] private string _selectionSummaryText = "";

    /// <summary>R-L1j-2: false while any selected shape has a live drag-preview override. Bound to
    /// the panel's editable region's <c>IsEnabled</c> — fields stay visible (so the user still sees
    /// live values) but cannot be typed into until the drag commits.</summary>
    [ObservableProperty] private bool _isEditingEnabled = true;

    /// <summary>
    /// R-L1j-2, widened to cover a PCell grip drag. During a shape drag <c>_selected</c> holds
    /// throwaway preview clones, so committing an edit against them would write to an object the
    /// model has never seen. During a GRIP drag the panel is showing the solver's in-flight values,
    /// which are about to be superseded by the release — accepting a typed edit into that would race
    /// the drag. Both cases read the same to a user: values move live, fields are not typeable.
    /// </summary>
    private bool DragBlocksEdits() =>
        _vm is not null && (_vm.Overlay.DragOverrides.Count > 0
                            || _vm.Overlay.RulerDragOverrides is { Count: > 0 }
                            || _vm.PCellHandleDragParameters is not null);

    // ── Generic field dispatch (view code-behind is Tag-keyed, mirrors TechEditorView's
    // CommitField/OnComboSelectionChanged dispatcher pattern) ──────────────────────────────────────

    /// <summary>Called by the view on GotFocus/LostFocus for every text field (static or a vertex
    /// row) — <c>null</c> means nothing is currently focused.</summary>
    public void SetFocusedField(string? fieldKey) => _focusedField = fieldKey;

    /// <summary>Routes a LostFocus/Enter commit from the view to the specific field's own Commit*
    /// method, keyed by the control's <c>Tag</c>. The individual Commit* methods remain public with
    /// their original names/signatures — this is an additive entry point, not a replacement.</summary>
    public void CommitField(string fieldKey, string text)
    {
        if (_shownText.TryGetValue(fieldKey, out var shown) && shown == text) { RevertField(fieldKey); return; }
        switch (fieldKey)
        {
            case "Net":         CommitNetText(text); break;
            case "CornerRadius": CommitCornerRadiusText(text); break;
            case "Radius":       CommitRadiusText(text); break;
            case "CircleX":      CommitCircleXText(text); break;
            case "CircleY":      CommitCircleYText(text); break;
            case "ViaPadSize":   CommitViaPadSizeText(text); break;
            case "ViaDrillSize": CommitViaDrillSizeText(text); break;
            case "ViaX":         CommitViaXText(text); break;
            case "ViaY":         CommitViaYText(text); break;
            case "PathWidth":    CommitPathWidthText(text); break;
            case "LabelText":    CommitLabelText(text); break;
            case "LabelHeight":  CommitLabelHeightText(text); break;
            case "LabelPenWidth": CommitLabelPenWidthText(text); break;
            case "PortWidth":    CommitPortWidthText(text); break;
            case "PortDeembed":  CommitPortDeembedText(text); break;
            case "LabelX":       CommitLabelXText(text); break;
            case "LabelY":       CommitLabelYText(text); break;
            case "FlattenTol":   CommitFlattenTolText(text); break;
            case "RectWidth":    CommitRectWidthText(text); break;
            case "RectHeight":   CommitRectHeightText(text); break;
            case "RectX":        CommitRectXText(text); break;
            case "RectY":        CommitRectYText(text); break;
            case "BitmapPath":    CommitBitmapPathText(text); break;
            case "BitmapX":       CommitBitmapXText(text); break;
            case "BitmapY":       CommitBitmapYText(text); break;
            case "BitmapWidth":   CommitBitmapWidthText(text); break;
            case "BitmapHeight":  CommitBitmapHeightText(text); break;
            case "BitmapOpacity": CommitBitmapOpacityText(text); break;
            case "InstanceCellRef": CommitInstanceCellRefText(text); break;
            case "InstanceX":       CommitInstanceXText(text); break;
            case "InstanceY":       CommitInstanceYText(text); break;
            case "InstanceRotation": CommitInstanceRotationText(text); break;
            case "InstanceMag":     CommitInstanceMagText(text); break;
            case "InstanceRefDes":  CommitInstanceRefDesText(text); break;
            case "InstanceStandoff": CommitInstanceStandoffText(text); break;
            case "InstanceRows":    CommitInstanceRowsText(text); break;
            case "InstanceCols":    CommitInstanceColsText(text); break;
            case "InstancePitchX":  CommitInstancePitchXText(text); break;
            case "InstancePitchY":  CommitInstancePitchYText(text); break;
            case "RulerX1":        CommitRulerEndpoint(text, first: true,  isY: false); break;
            case "RulerY1":        CommitRulerEndpoint(text, first: true,  isY: true);  break;
            case "RulerX2":        CommitRulerEndpoint(text, first: false, isY: false); break;
            case "RulerY2":        CommitRulerEndpoint(text, first: false, isY: true);  break;
            case "RulerSize":      CommitRulerSizeText(text); break;
            case "RulerCaption":   CommitRulerCaptionText(text); break;
            case "RulerDecimals":  CommitRulerDecimalsText(text); break;
            case "RulerTextX":     CommitRulerTextPosition(text, isY: false); break;
            case "RulerTextY":     CommitRulerTextPosition(text, isY: true);  break;
        }
    }

    /// <summary>Escape — reverts ONE field to its canonical value and clears its error, bypassing the
    /// focus guard deliberately (Escape IS the explicit revert action). Reuses the full
    /// <see cref="RefreshFromVm"/> pass rather than a per-field recompute — simple, and correct since
    /// nothing else is mid-edit while Escape is pressed in a single-focus UI.</summary>
    public void RevertField(string fieldKey)
    {
        string? saved = _focusedField;
        _focusedField = null;
        RefreshFromVm();
        _focusedField = saved;
        switch (fieldKey)
        {
            case "CornerRadius": CornerRadiusError = null; break;
            case "Radius":       RadiusError = null; break;
            case "CircleX":      CircleXError = null; break;
            case "CircleY":      CircleYError = null; break;
            case "ViaPadSize":   ViaPadSizeError = null; break;
            case "ViaDrillSize": ViaDrillSizeError = null; break;
            case "ViaX":         ViaXError = null; break;
            case "ViaY":         ViaYError = null; break;
            case "PathWidth":    PathWidthError = null; break;
            case "LabelHeight":  LabelHeightError = null; break;
            case "LabelPenWidth": LabelPenWidthError = null; break;
            case "PortWidth":    PortWidthError = null; break;
            case "PortDeembed":  PortDeembedError = null; break;
            case "LabelX":       LabelXError = null; break;
            case "LabelY":       LabelYError = null; break;
            case "FlattenTol":   FlattenTolError = null; break;
            case "RectWidth":    RectWidthError = null; break;
            case "RectHeight":   RectHeightError = null; break;
            case "RectX":        RectXError = null; break;
            case "RectY":        RectYError = null; break;
            case "BitmapX":       BitmapXError = null; break;
            case "BitmapY":       BitmapYError = null; break;
            case "BitmapWidth":   BitmapWidthError = null; break;
            case "BitmapHeight":  BitmapHeightError = null; break;
            case "BitmapOpacity": BitmapOpacityError = null; break;
            case "InstanceX":       InstanceXError = null; break;
            case "InstanceY":       InstanceYError = null; break;
            case "InstanceRotation": InstanceRotationError = null; break;
            case "InstanceMag":     InstanceMagError = null; break;
            case "InstanceStandoff": InstanceStandoffError = null; break;
            case "InstanceRows":    InstanceRowsError = null; break;
            case "InstanceCols":    InstanceColsError = null; break;
            case "InstancePitchX":  InstancePitchXError = null; break;
            case "InstancePitchY":  InstancePitchYError = null; break;
            case "RulerX1":         RulerX1Error = null; break;
            case "RulerY1":         RulerY1Error = null; break;
            case "RulerX2":         RulerX2Error = null; break;
            case "RulerY2":         RulerY2Error = null; break;
            case "RulerSize":       RulerSizeError = null; break;
            case "RulerDecimals":   RulerDecimalsError = null; break;
            case "RulerTextX":      RulerTextXError = null; break;
            case "RulerTextY":      RulerTextYError = null; break;
        }
    }

    /// <summary>What each field last read from the shape. A field left as it was commits nothing: its text is rounded to
    /// what the panel shows, so writing it back would move an off-grid shape by the rounding.</summary>
    private readonly Dictionary<string, string> _shownText = [];

    // ── The field a double-click on the shape lands in ────────────────────────────────────────

    /// <summary>Set until a view has put the caret there: the panel may not be on screen yet when it is asked.</summary>
    public bool CoordinateFocusPending { get; private set; }
    public event System.Action? CoordinateFocusRequested;

    public void RequestCoordinateFocus()
    {
        CoordinateFocusPending = FirstCoordinateKey is not null;
        if (CoordinateFocusPending) CoordinateFocusRequested?.Invoke();
    }

    public void CoordinateFocusTaken() => CoordinateFocusPending = false;

    /// <summary>The key of the selection's first coordinate: a static field's Tag, or "X" for the first row of the vertices.</summary>
    public string? FirstCoordinateKey =>
        ShowRectSize ? "RectX" : ShowCircle ? "CircleX" : ShowVia ? "ViaX" : ShowLabel ? "LabelX"
        : ShowBitmap ? "BitmapX" : ShowVertexList ? "X" : null;

    /// <summary>Writes <paramref name="value"/> into the field named <paramref name="fieldKey"/>
    /// UNLESS that field currently has focus (R-L1j-3) — the single choke point every refresh-time
    /// text write in this class goes through.</summary>
    private void SetTextIfNotFocused(string fieldKey, string value, System.Func<string> getter, System.Action<string> setter)
    {
        _shownText[fieldKey] = value;
        if (_focusedField == fieldKey) return;
        if (getter() != value) setter(value);
    }

    // ── Layer / Net (common) ──────────────────────────────────────────────────

    public ObservableCollection<LayerPickerItem> AvailableLayers => _vm?.AvailableLayers ?? _emptyLayers;
    private static readonly ObservableCollection<LayerPickerItem> _emptyLayers = [];

    [ObservableProperty] private LayerPickerItem? _selectedLayerItem;
    [ObservableProperty] private string _netText = "";

    /// <summary>False for an all-bitmap selection (a bitmap is not electrical) AND false for an
    /// instance selection — brief-L3a-followups.md §3: <see cref="LayoutInstance"/> carries no
    /// <c>Net</c> field at all (never did — this was a display bug, not a model gap). Nets attach to
    /// conductor geometry and pins, not to a placement; the sub-cell's own port labels are what will
    /// carry nets once L5 lands. Nothing is lost by hiding this row for an instance.</summary>
    /// <para>Also false for a RULER (§9B.11: "not net-aware" — no <c>Net</c>, no connectivity, nothing
    /// in hierarchical net extraction). A ruler is a statement ABOUT the artwork, not a conductor.</para>
    public bool ShowNet => !ShowBitmap && !IsInstanceContext && !IsRulerContext && !IsMixedContext;

    /// <summary>False for an instance selection — brief-L3a-followups.md §3: an instance paints on
    /// whatever layers its SUB-CELL uses (it has no <c>Layer</c> field of its own, and never did),
    /// exactly like GDSII's <c>SREF</c> carries no layer either. Hiding layer M1 already hides M1
    /// geometry INSIDE an instance via the sub-cell's own resolved technology — showing a Layer combo
    /// on the instance itself would imply a control that does nothing.
    ///
    /// <para><b>False for a RULER too, and for a stronger reason</b> (docs/design/layout-view.md
    /// R-rul-1): a ruler has no <c>Layer</c> field at all — not one that is ignored, ABSENT. It does
    /// not obey layer visibility, never takes a layer colour, and always paints above every layer. A
    /// Layer combo here would be a control with nothing behind it, which is the same trap R-rul-1
    /// avoided in the model by refusing to declare the field in the first place.</para></summary>
    public bool ShowLayer => !IsInstanceContext && !IsRulerContext && !IsMixedContext;

    /// <summary>The Locked row: shapes, and a selection mixing shapes and instances, where it is the one field that applies
    /// to everything. An instance alone has its own Position Locked box.</summary>
    public bool ShowLocked => !IsInstanceContext && !IsRulerContext;

    /// <summary>
    /// A selection holding instances AND shapes: only what applies to all of it is shown — a count and Locked. One
    /// item's fields (an instance's X and Y, a shape's layer) would read as the whole selection's.
    /// </summary>
    [ObservableProperty] private bool _isMixedContext;
    partial void OnIsMixedContextChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowNet));
        OnPropertyChanged(nameof(ShowLayer));
    }

    partial void OnSelectedLayerItemChanged(LayerPickerItem? value)
    {
        if (_isRefreshing || value is null) return;
        CommitLayer(value.Key);
        RefreshFromVm();
    }

    /// <summary>
    /// Sets <c>Net</c> across the selection — one undo entry.
    /// </summary>
    /// <remarks>
    /// <b>Through <see cref="LayoutEditorViewModel.SetNetOnShapes"/> rather than
    /// <see cref="ApplyToEach{T}"/> since brief 2</b> (R-ab2-3a). The canvas's Name Net… gesture
    /// writes the same field, and two writers of one field is how the panel and the gesture would
    /// come to disagree about what one undo entry covers. The body is the same
    /// <c>SetShapeFieldCommand</c>/<c>CompositeCommand</c> fold this method used before; it simply
    /// lives where both callers can reach it.
    /// </remarks>
    public void CommitNetText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        string? newNet = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        _vm.SetNetOnShapes(_selected, newNet);
        RefreshFromVm();
    }

    // ── Rect / RoundedRect size + position (L1j §2) ─────────────────────────────
    // R-L1j-4: editing Width/Height keeps the minimum corner (X1,Y1) FIXED and moves the far edge
    // (X2/Y2) — matches how the shape was drawn. Editing X/Y instead TRANSLATES the shape (width and
    // height are preserved) — a different, complementary semantic; see ApplyRectResize vs.
    // ApplyRectPosition below. Both are shown together, above the RoundedRect corner-radius field.

    [ObservableProperty] private bool _showRectSize;
    [ObservableProperty] private string _rectWidthText = "";
    [ObservableProperty] private string? _rectWidthError;
    public bool HasRectWidthError => RectWidthError is not null;

    [ObservableProperty] private string _rectHeightText = "";
    [ObservableProperty] private string? _rectHeightError;
    public bool HasRectHeightError => RectHeightError is not null;

    [ObservableProperty] private string _rectXText = "";
    [ObservableProperty] private string? _rectXError;
    public bool HasRectXError => RectXError is not null;

    [ObservableProperty] private string _rectYText = "";
    [ObservableProperty] private string? _rectYError;
    public bool HasRectYError => RectYError is not null;

    public void CommitRectWidthText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var w))
        { RectWidthError = "Invalid value"; return; }
        if (w <= 0) { RectWidthError = "Width must be greater than 0"; return; }
        RectWidthError = null;
        ApplyRectResize(newWidthDbu: w, newHeightDbu: null);
        RefreshFromVm();
    }

    public void CommitRectHeightText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var h))
        { RectHeightError = "Invalid value"; return; }
        if (h <= 0) { RectHeightError = "Height must be greater than 0"; return; }
        RectHeightError = null;
        ApplyRectResize(newWidthDbu: null, newHeightDbu: h);
        RefreshFromVm();
    }

    public void CommitRectXText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var x))
        { RectXError = "Invalid value"; return; }
        RectXError = null;
        ApplyRectPosition(newX1Dbu: x, newY1Dbu: null);
        RefreshFromVm();
    }

    public void CommitRectYText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var y))
        { RectYError = "Invalid value"; return; }
        RectYError = null;
        ApplyRectPosition(newX1Dbu: null, newY1Dbu: y);
        RefreshFromVm();
    }

    private static (long X1, long Y1, long X2, long Y2) RectBoundsOf(LayoutShape s) => s switch
    {
        RectShape r         => (r.X1, r.Y1, r.X2, r.Y2),
        RoundedRectShape rr => (rr.X1, rr.Y1, rr.X2, rr.Y2),
        _ => throw new System.InvalidOperationException("not a Rect/RoundedRect"),
    };

    private static void SetX1(LayoutShape s, long v) { if (s is RectShape r) r.X1 = v; else if (s is RoundedRectShape rr) rr.X1 = v; }
    private static void SetY1(LayoutShape s, long v) { if (s is RectShape r) r.Y1 = v; else if (s is RoundedRectShape rr) rr.Y1 = v; }
    private static void SetX2(LayoutShape s, long v) { if (s is RectShape r) r.X2 = v; else if (s is RoundedRectShape rr) rr.X2 = v; }
    private static void SetY2(LayoutShape s, long v) { if (s is RectShape r) r.Y2 = v; else if (s is RoundedRectShape rr) rr.Y2 = v; }

    /// <summary>R-L1j-4: keeps (X1,Y1) fixed, moves the far edge. A RoundedRect's CornerRadius is
    /// clamped to half the (possibly new) shorter side and the clamp is reported via Messages —
    /// otherwise shrinking the width/height below twice the radius would leave a geometrically
    /// invalid shape.</summary>
    private void ApplyRectResize(long? newWidthDbu, long? newHeightDbu)
    {
        if (_vm is null || _selected.Count == 0) return;

        IUiCommand? combined = null;
        bool anyClamped = false;
        foreach (var shape in _selected)
        {
            if (shape is not (RectShape or RoundedRectShape)) continue;
            var (x1, y1, x2, y2) = RectBoundsOf(shape);
            long targetX2 = newWidthDbu is { } w ? x1 + w : x2;
            long targetY2 = newHeightDbu is { } h ? y1 + h : y2;

            if (targetX2 != x2)
            {
                long oldX2 = x2, newX2 = targetX2; var captured = shape;
                IUiCommand cmd = new SetShapeFieldCommand<long>(_vm.Model, "Width", oldX2, newX2, v => SetX2(captured, v));
                combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
            }
            if (targetY2 != y2)
            {
                long oldY2 = y2, newY2 = targetY2; var captured = shape;
                IUiCommand cmd = new SetShapeFieldCommand<long>(_vm.Model, "Height", oldY2, newY2, v => SetY2(captured, v));
                combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
            }

            if (shape is RoundedRectShape rr)
            {
                long width = targetX2 - x1, height = targetY2 - y1;
                long maxR = System.Math.Max(0, System.Math.Min(width, height) / 2);
                if (rr.CornerRadius > maxR)
                {
                    long oldR = rr.CornerRadius; var capturedRR = rr;
                    IUiCommand cmd = new SetShapeFieldCommand<long>(_vm.Model, "Corner Radius", oldR, maxR, v => capturedRR.CornerRadius = v);
                    combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
                    anyClamped = true;
                }
            }
        }

        if (combined is not null) _vm.Execute(combined);
        if (anyClamped) _vm.ReportWarning("Corner radius clamped to fit the new size.");
    }

    /// <summary>Editing X/Y TRANSLATES the shape along that axis — width/height are preserved, unlike
    /// <see cref="ApplyRectResize"/>'s fixed-min-corner semantics.</summary>
    private void ApplyRectPosition(long? newX1Dbu, long? newY1Dbu)
    {
        if (_vm is null || _selected.Count == 0) return;

        IUiCommand? combined = null;
        foreach (var shape in _selected)
        {
            if (shape is not (RectShape or RoundedRectShape)) continue;
            var (x1, y1, x2, y2) = RectBoundsOf(shape);
            long width = x2 - x1, height = y2 - y1;

            if (newX1Dbu is { } nx1 && nx1 != x1)
            {
                long oldX1 = x1, newX1v = nx1, oldX2 = x2, newX2v = nx1 + width; var captured = shape;
                IUiCommand c1 = new SetShapeFieldCommand<long>(_vm.Model, "X", oldX1, newX1v, v => SetX1(captured, v));
                IUiCommand c2 = new SetShapeFieldCommand<long>(_vm.Model, "X", oldX2, newX2v, v => SetX2(captured, v));
                var pair = new CompositeCommand(c1, c2);
                combined = combined is null ? pair : new CompositeCommand(combined, pair);
            }
            if (newY1Dbu is { } ny1 && ny1 != y1)
            {
                long oldY1 = y1, newY1v = ny1, oldY2 = y2, newY2v = ny1 + height; var captured = shape;
                IUiCommand c1 = new SetShapeFieldCommand<long>(_vm.Model, "Y", oldY1, newY1v, v => SetY1(captured, v));
                IUiCommand c2 = new SetShapeFieldCommand<long>(_vm.Model, "Y", oldY2, newY2v, v => SetY2(captured, v));
                var pair = new CompositeCommand(c1, c2);
                combined = combined is null ? pair : new CompositeCommand(combined, pair);
            }
        }

        if (combined is not null) _vm.Execute(combined);
    }

    // ── RoundedRect ────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showRoundedRect;
    [ObservableProperty] private string _cornerRadiusText = "";
    [ObservableProperty] private string? _cornerRadiusError;
    public bool HasCornerRadiusError => CornerRadiusError is not null;

    public void CommitCornerRadiusText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { CornerRadiusError = "Invalid value"; return; }
        if (dbu < 0) { CornerRadiusError = "Corner radius cannot be negative"; return; }
        CornerRadiusError = null;
        ApplyToEach<long>("Corner Radius", s => ((RoundedRectShape)s).CornerRadius,
            (s, v) => ((RoundedRectShape)s).CornerRadius = v, dbu, s => s is RoundedRectShape);
        RefreshFromVm();
    }

    // ── Circle ─────────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showCircle;
    [ObservableProperty] private string _radiusText = "";
    [ObservableProperty] private string? _radiusError;
    public bool HasRadiusError => RadiusError is not null;

    public void CommitRadiusText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { RadiusError = "Invalid value"; return; }
        if (dbu <= 0) { RadiusError = "Radius must be greater than 0"; return; }
        RadiusError = null;
        ApplyToEach<long>("Radius", s => ((CircleShape)s).R, (s, v) => ((CircleShape)s).R = v, dbu, s => s is CircleShape);
        RefreshFromVm();
    }

    // The centre: moves the circle, its radius kept.
    [ObservableProperty] private string _circleXText = "";
    [ObservableProperty] private string? _circleXError;
    public bool HasCircleXError => CircleXError is not null;
    [ObservableProperty] private string _circleYText = "";
    [ObservableProperty] private string? _circleYError;
    public bool HasCircleYError => CircleYError is not null;

    public void CommitCircleXText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { CircleXError = "Invalid value"; return; }
        CircleXError = null;
        ApplyToEach<long>("X", s => ((CircleShape)s).Cx, (s, v) => ((CircleShape)s).Cx = v, dbu, s => s is CircleShape);
        RefreshFromVm();
    }

    public void CommitCircleYText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { CircleYError = "Invalid value"; return; }
        CircleYError = null;
        ApplyToEach<long>("Y", s => ((CircleShape)s).Cy, (s, v) => ((CircleShape)s).Cy = v, dbu, s => s is CircleShape);
        RefreshFromVm();
    }

    // ── Via (docs/sonnet-briefs/brief-via-primitive-and-stackup.md §4.1: "pad and drill are editable
    // in the Properties Inspector") ──────────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showVia;

    /// <summary>
    /// Which two conductors the selected via joins, read from the technology — <b>the one via property
    /// that is not on the shape</b>. A via's span is a process parameter carried on the matching
    /// <see cref="StackupKind.Via"/> stackup entry (R-via-3), and the via's DRAWING LAYER is what
    /// selects the entry, so "which layers does this via connect?" was previously unanswerable from
    /// the editor: the inspector showed pad, drill and position, and nothing anywhere tied the layer
    /// to a span. Read-only on purpose — a via that needs a different span needs a different drawing
    /// layer, not an override here, because a fab plates every via of a kind identically.
    /// </summary>
    [ObservableProperty] private string _viaSpanText = "";

    /// <summary>True when <see cref="ViaSpanText"/> is stating a problem rather than a span, so the
    /// view can style it as a warning. A via with no resolvable span is inert in DRC, in EM and in
    /// every export's span — it draws and does nothing.</summary>
    [ObservableProperty] private bool _viaSpanIsProblem;

    [ObservableProperty] private string _viaPadSizeText = "";
    [ObservableProperty] private string? _viaPadSizeError;
    public bool HasViaPadSizeError => ViaPadSizeError is not null;
    [ObservableProperty] private string _viaDrillSizeText = "";
    [ObservableProperty] private string? _viaDrillSizeError;
    public bool HasViaDrillSizeError => ViaDrillSizeError is not null;

    // Position: X/Y is the via's own center — both the pad and drill circles are centered there in the
    // model and the renderer, so this is a plain anchor point (mirrors LabelShape's X/Y exactly: a
    // straight translate of that one point, no separate resize semantic to disambiguate).
    [ObservableProperty] private string _viaXText = "";
    [ObservableProperty] private string? _viaXError;
    public bool HasViaXError => ViaXError is not null;
    [ObservableProperty] private string _viaYText = "";
    [ObservableProperty] private string? _viaYError;
    public bool HasViaYError => ViaYError is not null;

    public void CommitViaXText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { ViaXError = "Invalid value"; return; }
        ViaXError = null;
        ApplyToEach<long>("X", s => ((ViaShape)s).X, (s, v) => ((ViaShape)s).X = v, dbu, s => s is ViaShape);
        RefreshFromVm();
    }

    public void CommitViaYText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { ViaYError = "Invalid value"; return; }
        ViaYError = null;
        ApplyToEach<long>("Y", s => ((ViaShape)s).Y, (s, v) => ((ViaShape)s).Y = v, dbu, s => s is ViaShape);
        RefreshFromVm();
    }

    public void CommitViaPadSizeText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { ViaPadSizeError = "Invalid value"; return; }
        if (dbu <= 0) { ViaPadSizeError = "Pad must be greater than 0"; return; }
        ViaPadSizeError = null;
        ApplyToEach<long>("Pad", s => ((ViaShape)s).PadSize, (s, v) => ((ViaShape)s).PadSize = v, dbu, s => s is ViaShape);
        RefreshFromVm();
    }

    public void CommitViaDrillSizeText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { ViaDrillSizeError = "Invalid value"; return; }
        if (dbu <= 0) { ViaDrillSizeError = "Drill must be greater than 0"; return; }
        ViaDrillSizeError = null;
        ApplyToEach<long>("Drill", s => ((ViaShape)s).DrillSize, (s, v) => ((ViaShape)s).DrillSize = v, dbu, s => s is ViaShape);
        RefreshFromVm();
    }

    /// <summary>Resolves the selection's span for <see cref="ViaSpanText"/>. A mixed selection says so
    /// rather than showing one via's span for all of them.</summary>
    private void UpdateViaSpan(List<ViaShape> vias)
    {
        var tech = _vm?.Technology;
        var descriptions = vias
            .Select(v => ViaSpanResolver.Resolve(v.Layer, tech) is { } span
                ? $"{span.Top.Name} \u2192 {span.Bottom.Name}"
                : null)
            .Distinct()
            .ToList();

        if (descriptions.Count == 1 && descriptions[0] is { } only)
        {
            ViaSpanText = only;
            ViaSpanIsProblem = false;
            return;
        }

        if (descriptions.Count > 1)
        {
            ViaSpanText = descriptions.Any(d => d is null)
                ? "(mixed \u2014 some of these vias resolve no span)"
                : "(mixed)";
            ViaSpanIsProblem = descriptions.Any(d => d is null);
            return;
        }

        // Every selected via failed the same way, so one explanation covers them all.
        ViaSpanText = ViaSpanResolver.Explain(vias[0].Layer, tech) ?? "no span stated.";
        ViaSpanIsProblem = true;
    }

    // ── Path ───────────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showPath;
    [ObservableProperty] private string _pathWidthText = "";
    [ObservableProperty] private string? _pathWidthError;
    public bool HasPathWidthError => PathWidthError is not null;
    [ObservableProperty] private PathEndStyle? _pathEndStyleValue;

    public void CommitPathWidthText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { PathWidthError = "Invalid value"; return; }
        if (dbu <= 0) { PathWidthError = "Width must be greater than 0"; return; }
        PathWidthError = null;
        ApplyToEach<long>("Width", s => ((PathShape)s).Width, (s, v) => ((PathShape)s).Width = v, dbu, s => s is PathShape);
        RefreshFromVm();
    }

    partial void OnPathEndStyleValueChanged(PathEndStyle? oldValue, PathEndStyle? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;
        ApplyToEach<PathEndStyle>("End Style", s => ((PathShape)s).End,
            (s, v) => ((PathShape)s).End = v, newValue.Value, s => s is PathShape);
        RefreshFromVm();
    }

    // ── Label ──────────────────────────────────────────────────────────────────

    [ObservableProperty] private bool _showLabel;
    [ObservableProperty] private string _labelText = "";

    /// <summary>
    /// Owner report, 2026-08-09: "Is the port Height property for the text font size? Or is it the
    /// width of the port's excitation? Not clear to me." It is the TEXT height — a port is a
    /// <c>LabelShape</c>, and <c>Height</c> is that label's font size in database units, exactly as
    /// it is for an ordinary annotation. The caption says so for a port so the question does not
    /// have to be asked again; the excitation width is read-only and shown beneath it.
    /// </summary>
    /// <para><b>And the font decides what the number means</b> (brief-silkscreen-stroke-font.md R-ssf-8, D2): a
    /// stroke label's height is its CAP height, a Sans label's the TrueType em size. Switching the font keeps the
    /// stored value, so the caption is what says which of the two it is being read as.</para>
    public string LabelHeightCaption => ShowPortDirection ? "Text size"
        : LabelFontValue == LabelFont.Stroke ? "Cap height"
        : LabelFontValue == LabelFont.Sans ? "Em size"
        : "Height";

    /// <summary>R-ssf-8: the font. Null when the selection mixes the two.</summary>
    [ObservableProperty] private LabelFont? _labelFontValue;

    /// <summary>R-ssf-8: the pen width a stroke label states, blank when it uses the default — which
    /// <see cref="LabelPenWidthPlaceholder"/> shows as the field's watermark.</summary>
    [ObservableProperty] private string _labelPenWidthText = "";
    [ObservableProperty] private string? _labelPenWidthError;
    public bool HasLabelPenWidthError => LabelPenWidthError is not null;
    [ObservableProperty] private string _labelPenWidthPlaceholder = "";

    /// <summary>The pen width row: shown only when every selected label is in the stroke font.</summary>
    public bool ShowLabelPenWidth => ShowLabel && LabelFontValue == LabelFont.Stroke;

    [ObservableProperty] private string _labelHeightText = "";
    [ObservableProperty] private string? _labelHeightError;
    public bool HasLabelHeightError => LabelHeightError is not null;
    [ObservableProperty] private LayoutRotation? _labelRotationValue;
    [ObservableProperty] private LabelFontStyle? _labelStyleValue;

    // Position (owner-requested addition): a label's X/Y is a plain anchor point, not a
    // min-corner-and-size pair like Rect — editing it is a straight translate of that one point,
    // no separate "resize" semantic to disambiguate (unlike ApplyRectResize vs. ApplyRectPosition).
    [ObservableProperty] private string _labelXText = "";
    [ObservableProperty] private string? _labelXError;
    public bool HasLabelXError => LabelXError is not null;
    [ObservableProperty] private string _labelYText = "";
    [ObservableProperty] private string? _labelYError;
    public bool HasLabelYError => LabelYError is not null;

    public void CommitLabelText(string text)
    {
        if (DragBlocksEdits()) return;
        ApplyToEach<string>("Text", s => ((LabelShape)s).Text, (s, v) => ((LabelShape)s).Text = v, text ?? "", s => s is LabelShape);
        RefreshFromVm();
    }

    public void CommitLabelHeightText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { LabelHeightError = "Invalid value"; return; }
        if (dbu <= 0) { LabelHeightError = "Height must be greater than 0"; return; }
        LabelHeightError = null;
        ApplyToEach<long>("Height", s => ((LabelShape)s).Height, (s, v) => ((LabelShape)s).Height = v, dbu, s => s is LabelShape);
        RefreshFromVm();
    }

    /// <summary>R-ssf-8: a blank pen width returns every selected label to the default pen (Height / 6.5, never
    /// below the layer's minimum-width rule) — computed at use, so it follows the height from then on.</summary>
    public void CommitLabelPenWidthText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        long? pen = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
            { LabelPenWidthError = "Invalid value"; return; }
            if (dbu <= 0) { LabelPenWidthError = "Pen width must be greater than 0"; return; }
            pen = dbu;
        }
        LabelPenWidthError = null;
        ApplyToEach<long?>("Pen width", s => ((LabelShape)s).StrokeWidth, (s, v) => ((LabelShape)s).StrokeWidth = v, pen,
                           s => s is LabelShape);
        RefreshFromVm();
    }

    public void CommitLabelXText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { LabelXError = "Invalid value"; return; }
        LabelXError = null;
        ApplyToEach<long>("X", s => ((LabelShape)s).X, (s, v) => ((LabelShape)s).X = v, dbu, s => s is LabelShape);
        RefreshFromVm();
    }

    public void CommitLabelYText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
        { LabelYError = "Invalid value"; return; }
        LabelYError = null;
        ApplyToEach<long>("Y", s => ((LabelShape)s).Y, (s, v) => ((LabelShape)s).Y = v, dbu, s => s is LabelShape);
        RefreshFromVm();
    }

    partial void OnLabelRotationValueChanged(LayoutRotation? oldValue, LayoutRotation? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;
        // Through RotationDegrees, never the enum: a label imported at 45 deg carries both Rotation
        // (the nearest cardinal) and RotDeg, and assigning the enum alone would leave the non-cardinal
        // RotDeg in place, so picking "R90" in the combo would change nothing on screen.
        ApplyToEach<LayoutRotation>("Rotation", s => ((LabelShape)s).Rotation,
            (s, v) => ((LabelShape)s).RotationDegrees = LayoutAngle.OfCardinal(v),
            newValue.Value, s => s is LabelShape);
        RefreshFromVm();
    }

    /// <summary>
    /// An EM PORT's direction — the way current flows INTO the structure — shown only for a
    /// selection that is entirely ports. It is the same quantity the canvas Rotate gesture advances,
    /// and it commits through the same <see cref="ApplyToEach{T}"/> path every other field here uses,
    /// so a typed change and a rotated one are one undo entry apiece and cannot disagree.
    ///
    /// <para>Null means "infer it from the artwork at extraction time", which is what every
    /// <c>.clay</c> written before the field existed carries — so the combo genuinely has a fifth
    /// state and it is not a placeholder.</para>
    /// </summary>
    [ObservableProperty] private bool _showPortDirection;
    [ObservableProperty] private LayoutRotation? _portDirectionValue;

    partial void OnPortDirectionValueChanged(LayoutRotation? oldValue, LayoutRotation? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;
        ApplyToEach<LayoutRotation?>("PortDirection", s => ((LabelShape)s).PortDirection,
            (s, v) => ((LabelShape)s).PortDirection = v, newValue.Value, s => s is LabelShape { IsPort: true });
        RefreshFromVm();
    }

    /// <summary>
    /// <b>RP-2b — the port's RETURN, and picking the conductor it returns through.</b>
    ///
    /// <para>Shown for a selection that is entirely ports, exactly as the direction combo is, and on
    /// the same terms: a port placed on ordinary metal reads "Ground plane" and behaves as it always
    /// did, so naming a return is a deliberate act rather than something that happens by default.
    /// Null across a mixed selection, like every other combo here.</para>
    ///
    /// <para><b>The return POINT is not typed in.</b> It is picked by clicking the metal, through
    /// <see cref="LayoutEditorViewModel.ArmPortReturnPick"/>, which resolves and reports the
    /// conductor the same way the Port tool resolves the one a port lands on — and refuses a click
    /// that is on no conductor rather than taking the nearest one. A nearest-conductor guess here
    /// silently references the answer to the wrong loop (R-rp2b-10), and on a real board the nearest
    /// metal to a line is very often not its return.</para>
    /// </summary>
    [ObservableProperty] private string? _portReferenceValue;

    /// <summary>The selected port TYPE row, or null for a mixed selection. See
    /// <see cref="PortKindOptions"/>.</summary>
    [ObservableProperty] private string? _portKindValue;

    /// <summary>
    /// <b>LVP-1 R-lvp1-5 — an INTERNAL port's Return</b>: "Ground plane" (the default, writing nothing) or a conductor of
    /// the technology by stackup name (<see cref="LabelShape.PortReturnLevel"/>), which puts the port between the metal it
    /// stands on and that conductor's metal. It takes the Return row's place for an internal port, whose return is never a
    /// coplanar or second conductor; the edge and delta-gap ports keep <see cref="PortReferenceValue"/>.
    /// </summary>
    [ObservableProperty] private string? _portReturnLevelValue;

    /// <summary>The Return rows an internal port offers: "Ground plane", then each conductor of the technology that is not
    /// a ground reference and not the port's own, top to bottom. Replaced only when the list changes, so the combo's
    /// selection is not re-raised by an identical list.</summary>
    [ObservableProperty] private string[] _portReturnLevelOptions = [GroundPlaneReturn];

    /// <summary>True when the selection is entirely internal ports: the Return row is <see cref="PortReturnLevelValue"/>'s.</summary>
    [ObservableProperty] private bool _showPortReturnLevel;

    /// <summary>True when the Return row is <see cref="PortReferenceValue"/>'s: a port selection that is not all internal.</summary>
    [ObservableProperty] private bool _showPortReference;

    /// <summary>The row an internal port's Return shows for the ground plane, and what it writes (nothing).</summary>
    public const string GroundPlaneReturn = "Ground plane";

    /// <summary>True when the selected port(s) name a return conductor, i.e. when there is a return
    /// POINT to show and pick. False for a ground-referenced port, which has no second terminal to
    /// place.</summary>
    [ObservableProperty] private bool _showPortReturn;

    /// <summary>Where the return terminal is cut, in the layout's own display unit — or what is
    /// missing. Read-only: this is a point on metal, and the way to say which metal is to click it.</summary>
    [ObservableProperty] private string _portReturnText = "";

    private static LayoutPortReference? ReferenceOf(string? option) => option switch
    {
        "Coplanar ground"  => LayoutPortReference.CoplanarGround,
        "Second conductor" => LayoutPortReference.SecondConductor,
        _                  => null,
    };

    private static string OptionOf(LayoutPortReference? r) => r switch
    {
        LayoutPortReference.CoplanarGround  => "Coplanar ground",
        LayoutPortReference.SecondConductor => "Second conductor",
        _                                   => "Ground plane",
    };

    partial void OnPortKindValueChanged(string? oldValue, string? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;

        // Nullable on the model so that "nothing stated, infer from the artwork" stays expressible —
        // but an explicit choice here is a STATEMENT, so it writes the value rather than clearing it.
        ApplyToEach<PlanarPortKind?>("Port type", s => ((LabelShape)s).PortKind,
            (s, v) => ((LabelShape)s).PortKind = v, KindOfOption(newValue),
            s => s is LabelShape { IsPort: true });

        RefreshFromVm();
    }

    partial void OnPortReturnLevelValueChanged(string? oldValue, string? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;
        string? wanted = newValue == GroundPlaneReturn ? null : newValue;
        ApplyToEach<string?>("Port return", s => ((LabelShape)s).PortReturnLevel,
            (s, v) => ((LabelShape)s).PortReturnLevel = v, wanted, s => s is LabelShape { IsPort: true });
        RefreshFromVm();
    }

    partial void OnPortReferenceValueChanged(string? oldValue, string? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;

        var wanted = ReferenceOf(newValue);
        ApplyToEach<LayoutPortReference?>("Port return reference", s => ((LabelShape)s).PortReference,
            (s, v) => ((LabelShape)s).PortReference = v, wanted, s => s is LabelShape { IsPort: true });

        // Going back to the plane DROPS the return point rather than keeping it as invisible state.
        // A port whose reference is cleared has no second terminal; a stored point that nothing reads
        // and nothing shows is exactly the kind of thing that comes back to life on the next edit
        // and answers a question the user thought they had withdrawn.
        if (wanted is null)
            ApplyToEach<LayoutPortReturn?>("Port return point", s => ((LabelShape)s).PortReturn,
                (s, v) => ((LabelShape)s).PortReturn = v, null, s => s is LabelShape { IsPort: true });

        RefreshFromVm();
    }

    /// <summary>Arms the canvas pick — the next click on metal becomes this port's return terminal.
    /// One port at a time: a return point is a point on ONE conductor for ONE port, and applying one
    /// click to several ports would be asserting they share a return, which is a different claim.</summary>
    [RelayCommand]
    private void PickPortReturn()
    {
        if (_vm is null || DragBlocksEdits()) return;
        if (_selected is not [LabelShape { IsPort: true } port]) return;
        _vm.ArmPortReturnPick(port);
    }

    /// <summary>
    /// <b>brief-dfr32-2 R-dfr32-2-2 — the width a port STATES for its 3D sheet</b> (<see cref="LabelShape.PortWidth"/>),
    /// blank when it states none; the watermark (<see cref="PortWidthText"/>) is the width the sheet takes then, from the
    /// rule the run and the canvas's bar share (<c>EdgePortSheet</c>).
    ///
    /// <para>Until round 32 this row was a read-only readout of the conductor end, for the planar kernel's reason:
    /// its port cut is the outermost rooftop row of the feed, so it spans the whole end by construction, and that is
    /// still so. A 3D lumped sheet is a separate object of its own width, and a port on the edge of a pour wants a sheet
    /// much narrower than the edge.</para>
    /// </summary>
    [ObservableProperty] private string _portWidthStatedText = "";
    [ObservableProperty] private string? _portWidthError;
    public bool HasPortWidthError => PortWidthError is not null;

    /// <summary>The Width field's watermark: the edge's width while the port uses it, else the width 2 × H gives.</summary>
    [ObservableProperty] private string _portWidthText = "";

    /// <summary>
    /// <b>brief-port-width-planar-and-c3d R-pw1-0 — "Use edge width"</b>, read through
    /// <c>EdgePortSheet.UsesEdgeWidth</c>: null when a multi-selection disagrees (the box shows indeterminate, and a
    /// click sets every selected port). Checked, the port drives the whole conductor edge in every run and the Width
    /// field is disabled, showing that edge; unchecked, Width is live and blank means 2 × H centred on the port.
    /// </summary>
    [ObservableProperty] private bool? _portUseEdgeWidthValue;

    /// <summary>Whether the Width field takes input: only when no selected port uses its edge width.</summary>
    [ObservableProperty] private bool _portWidthEditable = true;

    /// <summary>
    /// <b>brief-icp-2a — "Uncalibrated port"</b> (<see cref="LabelShape.PortUncalibrated"/>): null when a multi-selection
    /// disagrees. Live only when every selected port is an edge port, the one kind a calibration applies to; disabled,
    /// never hidden, otherwise, so nothing below it moves.
    /// </summary>
    [ObservableProperty] private bool? _portUncalibratedValue;

    /// <summary>Whether the Uncalibrated port box takes input: every selected port resolves to an edge port.</summary>
    [ObservableProperty] private bool _portUncalibratedEditable = true;

    partial void OnPortUncalibratedValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is not { } on || oldValue == newValue || _vm is null || DragBlocksEdits()) return;
        SelectPinned();
        IUiCommand? combined = null;
        foreach (var shape in _selected)
        {
            if (shape is not LabelShape { IsPort: true } port || port.PortUncalibrated == on) continue;
            var captured = port;
            IUiCommand cmd = new SetShapeFieldCommand<bool>(_vm.Model, "Uncalibrated port", port.PortUncalibrated, on,
                                                           v => captured.PortUncalibrated = v);
            combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
        }
        if (combined is not null) _vm.Execute(combined);
        RefreshFromVm();
    }

    partial void OnPortUseEdgeWidthValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is not { } use || oldValue == newValue || _vm is null || DragBlocksEdits()) return;
        SelectPinned();
        IUiCommand? combined = null;
        foreach (var shape in _selected)
        {
            if (shape is not LabelShape { IsPort: true } port) continue;
            bool? stored = CircuitRF.Design.Layout.Em3d.EdgePortSheet.StoredUseEdgeWidth(use, port.PortWidth);
            if (port.PortUseEdgeWidth == stored) continue;
            var captured = port;
            IUiCommand cmd = new SetShapeFieldCommand<bool?>(_vm.Model, "Use edge width", port.PortUseEdgeWidth, stored,
                                                            v => captured.PortUseEdgeWidth = v);
            combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
        }
        if (combined is not null) _vm.Execute(combined);
        RefreshFromVm();
    }

    private void RefreshPortWidth(System.Collections.Generic.List<LabelShape> labels)
    {
        if (_vm is null) return;
        var uses = labels.Select(CircuitRF.Design.Layout.Em3d.EdgePortSheet.UsesEdgeWidth).Distinct().ToList();
        PortUseEdgeWidthValue = uses.Count == 1 ? uses[0] : null;
        PortWidthEditable = !uses.Contains(true);
        // While the port uses its edge, the field shows nothing stated: the watermark is the edge it drives.
        SetTextIfNotFocused("PortWidth", PortWidthEditable ? FormatSharedDbu(labels.Select(l => l.PortWidth)) : "",
                            () => PortWidthStatedText, v => PortWidthStatedText = v);
        if (labels.Count != 1) { PortWidthText = "(multiple)"; return; }

        var lookup = LayoutConductorLookup.LookupFor(_vm.Model, _vm.DrawTechnology, _vm.InstanceBaseDir);
        var unit = _vm.Model.DisplayUnit;
        int dpm = _vm.Model.DbuPerMicron;
        if (LayoutPortDirection.Resolve(lookup, labels[0]) is not { } hint) { PortWidthText = "(not on a conductor)"; return; }
        string Len(long dbu) => LayoutUnits.Format(dbu, unit, dpm) + " " + LayoutUnits.Suffix(unit);
        if (!PortWidthEditable) { PortWidthText = $"{Len(hint.WidthDbu)} (the edge)"; return; }
        // The width a blank field means: 2 × H, centred on the port and clipped to the edge.
        var port = new LabelShape
        {
            Layer = labels[0].Layer, PortLayer = labels[0].PortLayer, X = labels[0].X, Y = labels[0].Y, IsPort = true,
            PortUseEdgeWidth = false,
        };
        if (CircuitRF.Design.Layout.Em3d.EdgePortSheet.HeightToReturnDbu(_vm.DrawTechnology, port.PortLayer ?? port.Layer, dpm) is null)
        { PortWidthText = $"{Len(hint.WidthDbu)} (the edge: no height to a return in the stack)"; return; }
        var sheet = CircuitRF.Design.Layout.Em3d.EdgePortSheet.Bar(hint, port, _vm.DrawTechnology, dpm);
        PortWidthText = sheet.WidthDbu >= hint.WidthDbu
            ? $"{Len(hint.WidthDbu)} (2 × H covers the edge)"
            : $"{Len(sheet.WidthDbu)} (2 × H, of a {Len(hint.WidthDbu)} edge)";
    }

    /// <summary>The port's De-embed distance (<see cref="LabelShape.PortDeembed"/>), in the layout's unit; blank is none.</summary>
    [ObservableProperty] private string _portDeembedText = "";
    [ObservableProperty] private string? _portDeembedError;
    public bool HasPortDeembedError => PortDeembedError is not null;
    partial void OnPortDeembedErrorChanged(string? value) => OnPropertyChanged(nameof(HasPortDeembedError));

    /// <summary>The layout's display unit, shown inside a length's box.</summary>
    [ObservableProperty] private string _lengthUnit = "";

    /// <summary>Edge ports take one. Any other keeps the box open while it holds a value, so it can be cleared.</summary>
    [ObservableProperty] private bool _portDeembedEditable = true;

    public void CommitPortDeembedText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        long? distance = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
            { PortDeembedError = "Invalid value"; return; }
            if (dbu < 0) { PortDeembedError = PlanarPlaneShift.InwardOnly; return; }
            distance = dbu == 0 ? null : dbu;
        }
        PortDeembedError = null;
        IUiCommand? combined = null;
        foreach (var shape in _selected)
        {
            if (shape is not LabelShape { IsPort: true } port || port.PortDeembed == distance) continue;
            var captured = port;
            IUiCommand cmd = new SetShapeFieldCommand<long?>(_vm.Model, "De-embed distance", port.PortDeembed, distance,
                                                            v => captured.PortDeembed = v);
            combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
        }
        if (combined is not null) _vm.Execute(combined);
        RefreshFromVm();
    }

    /// <summary>A blank width returns every selected port to the rule (<c>EdgePortSheet.Span</c>).</summary>
    public void CommitPortWidthText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        long? width = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu))
            { PortWidthError = "Invalid value"; return; }
            if (dbu <= 0) { PortWidthError = "Width must be greater than 0"; return; }
            width = dbu;
        }
        PortWidthError = null;
        // R-pw1-0 — a width edit keeps each port's "Use edge width" as it reads now: the stored flag is rewritten
        // alongside, because null reads differently with and without a stated width.
        IUiCommand? combined = null;
        foreach (var shape in _selected)
        {
            if (shape is not LabelShape { IsPort: true } port || port.PortWidth == width) continue;
            bool? use = CircuitRF.Design.Layout.Em3d.EdgePortSheet.StoredUseEdgeWidth(
                CircuitRF.Design.Layout.Em3d.EdgePortSheet.UsesEdgeWidth(port), width);
            var captured = port;
            IUiCommand cmd = new SetShapeFieldCommand<long?>(_vm.Model, "Port width", port.PortWidth, width,
                                                            v => captured.PortWidth = v);
            if (port.PortUseEdgeWidth != use)
                cmd = new CompositeCommand(cmd, new SetShapeFieldCommand<bool?>(_vm.Model, "Port width",
                                                    port.PortUseEdgeWidth, use, v => captured.PortUseEdgeWidth = v));
            combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
        }
        if (combined is not null) _vm.Execute(combined);
        RefreshFromVm();
    }

    /// <summary>RP-2b — the reference combo and the return-point readout, for the current
    /// selection. Blank across a selection that disagrees, like every other field here.</summary>
    /// <summary>The selection's port TYPE — the RESOLVED one, so a port that states nothing shows the
    /// type it is actually being drawn and driven as rather than an empty combo. Choosing the row
    /// that is already showing is a no-op; choosing another states it.</summary>
    private void RefreshPortKind(System.Collections.Generic.List<LabelShape> labels)
    {
        var lookup = _vm is null
            ? null
            : LayoutConductorLookup.LookupFor(_vm.Model, _vm.DrawTechnology, _vm.InstanceBaseDir);

        var kinds = labels.Select(l => LayoutPortDirection.KindOf(lookup, l)).Distinct().ToList();
        PortKindValue = kinds.Count == 1 ? OptionOfKind(kinds[0]) : null;

        // brief-icp-2a — the Uncalibrated port box reads the same resolved type: live only for edge ports.
        var uncal = labels.Select(l => l.PortUncalibrated).Distinct().ToList();
        PortUncalibratedValue = uncal.Count == 1 ? uncal[0] : null;
        PortUncalibratedEditable = kinds is [PlanarPortKind.Edge];
        PortDeembedEditable = kinds is [PlanarPortKind.Edge] || labels.Any(l => l.PortDeembed is not null);
        SetTextIfNotFocused("PortDeembed", FormatSharedDbu(labels.Select(l => l.PortDeembed)),
                            () => PortDeembedText, v => PortDeembedText = v);

        // LVP-1 — an all-internal selection takes the level Return row in place of the reference one. Items first, then
        // the selection, in this one code path (src/Ui/CLAUDE.md's ComboBox rule).
        // An internal port still carrying an RP-2b return conductor keeps the reference row, so it can be set back to the
        // ground plane (the extraction refuses that combination and says so).
        ShowPortReturnLevel = kinds is [PlanarPortKind.Internal] && labels.All(l => l.PortReference is null);
        ShowPortReference   = !ShowPortReturnLevel;
        if (ShowPortReturnLevel)
        {
            var own = labels.Select(l => OwnConductorName(l)).Distinct().ToList();
            var rows = new System.Collections.Generic.List<string> { GroundPlaneReturn };
            if (_vm?.Technology is { } tech)
                foreach (var layer in tech.Stackup.Layers)
                    if (layer.Kind == StackupKind.Conductor && !layer.IsGroundReference &&
                        !(own.Count == 1 && own[0] == layer.Name) && !rows.Contains(layer.Name))
                        rows.Add(layer.Name);
            // A level the label states that this technology does not list still shows, so the combo is never blank.
            foreach (var l in labels)
                if (l.PortReturnLevel is { Length: > 0 } stated && !rows.Contains(stated)) rows.Add(stated);
            if (!rows.SequenceEqual(PortReturnLevelOptions)) PortReturnLevelOptions = [.. rows];
            var levels = labels.Select(l => l.PortReturnLevel ?? GroundPlaneReturn).Distinct().ToList();
            PortReturnLevelValue = levels.Count == 1 ? levels[0] : null;
        }
    }

    /// <summary>The stackup conductor a port label stands on — its committed PortLayer, else its drawing layer.</summary>
    private string? OwnConductorName(LabelShape label)
    {
        if (_vm?.Technology is not { } tech) return null;
        foreach (var key in new[] { label.PortLayer, (LayerKey?)label.Layer })
            if (key is { } k && tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(k)) is { } c)
                return c.Name;
        return null;
    }

    private void RefreshPortReturn(System.Collections.Generic.List<LabelShape> labels)
    {
        var refs = labels.Select(l => l.PortReference).Distinct().ToList();
        PortReferenceValue = refs.Count == 1 ? OptionOf(refs[0]) : null;
        ShowPortReturn     = refs.Count == 1 && refs[0] is not null && !ShowPortReturnLevel;

        if (!ShowPortReturn || _vm is null) { PortReturnText = ""; return; }

        var points = labels.Select(l => l.PortReturn).Distinct().ToList();
        PortReturnText =
            points.Count != 1     ? "(multiple)"
            : points[0] is not { } pt
                                  ? "(not picked — click Pick, then click the return conductor)"
            : LayoutUnits.Format(pt.X, _vm.Model.DisplayUnit, _vm.Model.DbuPerMicron) + ", " +
              LayoutUnits.Format(pt.Y, _vm.Model.DisplayUnit, _vm.Model.DbuPerMicron) + " " +
              LayoutUnits.Suffix(_vm.Model.DisplayUnit);
    }

    /// <summary>R-ssf-8: switching the font keeps <see cref="LabelShape.Height"/> as stored (D3a), so switching
    /// back restores the label exactly.</summary>
    partial void OnLabelFontValueChanged(LabelFont? oldValue, LabelFont? newValue)
    {
        OnPropertyChanged(nameof(LabelHeightCaption));
        OnPropertyChanged(nameof(ShowLabelPenWidth));
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;
        ApplyToEach<LabelFont>("Font", s => ((LabelShape)s).Font,
            (s, v) => ((LabelShape)s).Font = v, newValue.Value, s => s is LabelShape);
        RefreshFromVm();
    }

    partial void OnLabelStyleValueChanged(LabelFontStyle? oldValue, LabelFontStyle? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue) return;
        if (DragBlocksEdits()) return;
        ApplyToEach<LabelFontStyle>("Style", s => ((LabelShape)s).Style,
            (s, v) => ((LabelShape)s).Style = v, newValue.Value, s => s is LabelShape);
        RefreshFromVm();
    }

    // ── Bitmap (docs/sonnet-briefs/brief-layout-bitmaps-and-insert-button.md) ──────────────────
    // R-bmp-3: not geometry, so no flatten-tolerance/vertex-list section. Path is a free-text field
    // (Browse… is code-behind, per the UI firewall — this VM only ever sees the resulting string);
    // W/H reuse the same LayoutUnits dimension parsing every other field here uses; Opacity is a plain
    // 0-100% text field (no LayoutUnits dimension — it isn't a length); Locked is a tri-state checkbox
    // (null = differs across a multi-bitmap selection) committed immediately, like a combo selection.

    [ObservableProperty] private bool _showBitmap;
    partial void OnShowBitmapChanged(bool value) => OnPropertyChanged(nameof(ShowNet));

    [ObservableProperty] private string _bitmapPathText = "";
    [ObservableProperty] private bool _bitmapIsBroken;

    // Position: X/Y is the picture's CENTRE, as the schematic's picture inspector shows it — the model
    // stores the lower-left corner, so each field converts per picture (a typed centre moves each
    // selected picture so its own centre lands there; the size is untouched).
    [ObservableProperty] private string _bitmapXText = "";
    [ObservableProperty] private string? _bitmapXError;
    public bool HasBitmapXError => BitmapXError is not null;

    [ObservableProperty] private string _bitmapYText = "";
    [ObservableProperty] private string? _bitmapYError;
    public bool HasBitmapYError => BitmapYError is not null;

    private static long BitmapCenterX(BitmapShape b) => b.X + b.W / 2;
    private static long BitmapCenterY(BitmapShape b) => b.Y + b.H / 2;

    [ObservableProperty] private string _bitmapWidthText = "";
    [ObservableProperty] private string? _bitmapWidthError;
    public bool HasBitmapWidthError => BitmapWidthError is not null;

    [ObservableProperty] private string _bitmapHeightText = "";
    [ObservableProperty] private string? _bitmapHeightError;
    public bool HasBitmapHeightError => BitmapHeightError is not null;

    [ObservableProperty] private string _bitmapOpacityText = "";
    [ObservableProperty] private string? _bitmapOpacityError;
    public bool HasBitmapOpacityError => BitmapOpacityError is not null;

    [ObservableProperty] private bool? _shapeLockedValue;

    public void CommitBitmapPathText(string text)
    {
        if (DragBlocksEdits()) return;
        string newPath = (text ?? "").Trim();
        foreach (var oldPath in _selected.OfType<BitmapShape>().Select(b => b.ImagePathRef).Distinct())
            BitmapCache.Invalidate(oldPath);
        ApplyToEach<string>("Image Path", s => ((BitmapShape)s).ImagePathRef, (s, v) => ((BitmapShape)s).ImagePathRef = v, newPath, s => s is BitmapShape);
        RefreshFromVm();
    }

    public void CommitBitmapXText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var x))
        { BitmapXError = "Invalid value"; return; }
        BitmapXError = null;
        ApplyToEach<long>("X", s => BitmapCenterX((BitmapShape)s),
            (s, v) => ((BitmapShape)s).X = v - ((BitmapShape)s).W / 2, x, s => s is BitmapShape);
        RefreshFromVm();
    }

    public void CommitBitmapYText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var y))
        { BitmapYError = "Invalid value"; return; }
        BitmapYError = null;
        ApplyToEach<long>("Y", s => BitmapCenterY((BitmapShape)s),
            (s, v) => ((BitmapShape)s).Y = v - ((BitmapShape)s).H / 2, y, s => s is BitmapShape);
        RefreshFromVm();
    }

    private bool _bitmapKeepAspectUnbound = true;

    /// <summary>The editor's own <see cref="LayoutEditorViewModel.KeepBitmapAspect"/> — one setting, so this
    /// checkbox governs the canvas's side scale handles on a bitmap too, as the schematic's does.</summary>
    public bool BitmapKeepAspect
    {
        get => _vm?.KeepBitmapAspect ?? _bitmapKeepAspectUnbound;
        set
        {
            if (BitmapKeepAspect == value) return;
            if (_vm is not null) _vm.KeepBitmapAspect = value; else _bitmapKeepAspectUnbound = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Sets each selected bitmap's width or height; with <see cref="BitmapKeepAspect"/> on, the other
    /// follows from that bitmap's OWN aspect, so a multi-selection of differently-shaped pictures stays
    /// undistorted. One undo entry.</summary>
    private void ApplyBitmapSize(long value, bool width)
    {
        if (_vm is null) return;
        IUiCommand? combined = null;
        foreach (var bmp in _selected.OfType<BitmapShape>())
        {
            long w = width ? value : BitmapKeepAspect && bmp.H > 0 ? Math.Max(1, (long)Math.Round((double)value * bmp.W / bmp.H)) : bmp.W;
            long h = width ? (BitmapKeepAspect && bmp.W > 0 ? Math.Max(1, (long)Math.Round((double)value * bmp.H / bmp.W)) : bmp.H) : value;
            var captured = bmp;
            foreach (var cmd in new IUiCommand?[]
                     {
                         w != bmp.W ? new SetShapeFieldCommand<long>(_vm.Model, "Width",  bmp.W, w, v => captured.W = v) : null,
                         h != bmp.H ? new SetShapeFieldCommand<long>(_vm.Model, "Height", bmp.H, h, v => captured.H = v) : null,
                     })
                if (cmd is not null) combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
        }
        if (combined is not null) _vm.Execute(combined);
    }

    public void CommitBitmapWidthText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var w))
        { BitmapWidthError = "Invalid value"; return; }
        if (w <= 0) { BitmapWidthError = "Width must be greater than 0"; return; }
        BitmapWidthError = null;
        ApplyBitmapSize(w, width: true);
        RefreshFromVm();
    }

    public void CommitBitmapHeightText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var h))
        { BitmapHeightError = "Invalid value"; return; }
        if (h <= 0) { BitmapHeightError = "Height must be greater than 0"; return; }
        BitmapHeightError = null;
        ApplyBitmapSize(h, width: false);
        RefreshFromVm();
    }

    public void CommitBitmapOpacityText(string text)
    {
        if (DragBlocksEdits()) return;
        if (!NumericText.TryParseDouble(text, out var pct))
        { BitmapOpacityError = "Invalid value"; return; }
        double frac = pct / 100.0;
        if (frac < 0 || frac > 1) { BitmapOpacityError = "Opacity must be between 0 and 100%"; return; }
        BitmapOpacityError = null;
        ApplyToEach<double>("Opacity", s => ((BitmapShape)s).Opacity, (s, v) => ((BitmapShape)s).Opacity = v, frac, s => s is BitmapShape);
        RefreshFromVm();
    }

    partial void OnShapeLockedValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        if (DragBlocksEdits()) return;
        _vm.SetSelectionLocked(newValue.Value);
        RefreshFromVm();
    }

    /// <summary>Degrees, trimmed of trailing zeros — a cardinal placement reads "90", not "90.0000".</summary>
    private static string FormatDegrees(double deg) =>
        deg.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatOpacityPercent(double opacity) =>
        System.Math.Round(opacity * 100.0, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    // ── Instance (L3a §6, wired up per the owner follow-up — brief-L3a-instances-and-arrays.md's own
    // completion note named this a deferred gap). A SEPARATE top-level context, not a branch inside the
    // shape sections above: an instance has none of the shape concepts (Layer/Net/vertex list/flatten
    // tolerance) and gets its own selection list in the VM (LayoutEditorViewModel.SelectedInstanceIndices,
    // mutually exclusive with shape selection — see LayoutEditorViewModel.Instances.cs's own header).
    // Single-instance editing only, matching every existing VM-level instance-property method
    // (SetSelectedInstanceRotationDegrees, CommitSelectedInstanceArray, …) — a multi-instance selection shows a
    // summary only, mirroring the mixed-shape-type fallback elsewhere in this panel.

    [ObservableProperty] private bool _isInstanceContext;
    partial void OnIsInstanceContextChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowNet));
        OnPropertyChanged(nameof(ShowLayer));
        OnPropertyChanged(nameof(ShowLocked));
    }

    [ObservableProperty] private bool _isSingleInstanceSelected;

    /// <summary>docs/sonnet-briefs/brief-L5-followups.md §4/R-L5f-7: true when the single selected
    /// instance's resolved cell is PCell-generated — the Cell-reference field and Re-target… button
    /// hide for it (its generated cell is an implementation detail of the parameter mechanism, not
    /// something to see or repoint; §5's own parameter list is how it's edited instead). False (both
    /// fields shown) for an ordinary instance, an unresolved one, or when nothing/multiple are
    /// selected.</summary>
    [ObservableProperty] private bool _isSelectedInstancePCell;

    [ObservableProperty] private string _instanceCellRefText = "";

    [ObservableProperty] private string _instanceXText = "";
    [ObservableProperty] private string? _instanceXError;
    public bool HasInstanceXError => InstanceXError is not null;

    [ObservableProperty] private string _instanceYText = "";
    [ObservableProperty] private string? _instanceYError;
    public bool HasInstanceYError => InstanceYError is not null;

    /// <summary>The selected instance's placement angle in degrees (R-L3d-10). A free numeric field
    /// rather than L3a's four-value picker, because a placement angle is now a real number; the four
    /// cardinals survive as one-click presets in the view, over this same commit path.</summary>
    [ObservableProperty] private string _instanceRotationText = "";
    [ObservableProperty] private string? _instanceRotationError;
    public bool HasInstanceRotationError => InstanceRotationError is not null;

    [ObservableProperty] private bool? _instanceMirrorXValue;

    /// <summary>brief-sdl-4 R-sdl4-2: the selection's lock — null when a multi-selection is mixed.</summary>
    [ObservableProperty] private bool? _instanceLockedValue;

    /// <summary>The face the selected placements are on (brief-bsp-2 R-bsp2-5): 0 Top, 1 Bottom, -1 when a
    /// multi-selection's sides differ (the combo then reads "mixed"). Changing it flips each placement not
    /// already there about its OWN origin — <see cref="LayoutEditorViewModel.SetSelectedInstancesSide"/>.</summary>
    [ObservableProperty] private int _instanceSideIndex = -1;

    // ── The reference designator (brief-footprint-4b R-fp4b-6d/-6e) ───────────

    /// <summary>The designator this placement draws, through the ONE accessor
    /// (<see cref="LayoutInstance.DisplayRefDes"/>) — never the two fields behind it.</summary>
    [ObservableProperty] private string _instanceRefDesText = "";

    /// <summary><b>False for a schematic-generated instance, and that is the rule rather than a
    /// limitation</b> (R-fp4b-1a/-1e). Such an instance's designator IS its <c>SchematicId</c>,
    /// derived, so there is nothing here to edit: a rename belongs on the schematic and arrives
    /// through Update Layout. Editing it here would either write back (which R-fp3-6d forbids) or
    /// produce a board whose silkscreen disagrees with the drawing.</summary>
    [ObservableProperty] private bool _instanceRefDesEditable;

    /// <summary>Why the field is read-only, said once rather than left to be discovered.</summary>
    [ObservableProperty] private string _instanceRefDesHint = "";

    /// <summary>Per-instance visibility (R-fp4b-6d). Null means SHOWN — the confirmed default — so
    /// this reads true for every placement that has never been touched.</summary>
    [ObservableProperty] private bool? _instanceShowRefDesValue;

    /// <summary>Whether the designators of the parts inside the instance's cell are drawn; null when it places none.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InstanceHasInnerParts))] private bool? _instanceShowInnerRefDesValue;

    public bool InstanceHasInnerParts => InstanceShowInnerRefDesValue is not null;

    // ── What it stands on in 3D ─────────────────────────────────────────────────────────────────
    /// <summary>Shown for a part that stands on this layout: one with its own technology, or in a package.</summary>
    [ObservableProperty] private bool _instanceStands;
    /// <summary>Null for a cell that cannot be a die of its own, whose rows are then not there. For one that can they always are, so nothing moves.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowInstanceStackedDie), nameof(ShowInstanceStanding))] private bool? _instanceStackedDieValue;
    public bool ShowInstanceStackedDie => InstanceStackedDieValue is not null;
    public bool ShowInstanceStanding => ShowInstanceStackedDie || InstanceStands;

    partial void OnInstanceStandsChanged(bool value) => OnPropertyChanged(nameof(ShowInstanceStanding));

    partial void OnInstanceStackedDieValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectedInstanceStackedDie(newValue.Value);
        RefreshFromVm();
    }
    /// <summary>0 face up, 1 face down, -1 where the instance cannot be mounted either way.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowInstanceMount))] private int _instanceMountIndex = -1;
    public bool ShowInstanceMount => InstanceMountIndex >= 0;

    partial void OnInstanceMountIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || newValue < 0 || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectedInstanceFaceDown(newValue == 1);
        RefreshFromVm();
    }

    /// <summary>0 automatic, 1 none.</summary>
    [ObservableProperty] private int _instanceLandsIndex;

    partial void OnInstanceLandsIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || newValue < 0 || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectedInstanceLands((PartLands)newValue);
        RefreshFromVm();
    }

    [RelayCommand(CanExecute = nameof(CanAddInstanceBumps))]
    private async Task AddInstanceBumps()
    {
        if (_vm is null || InstanceIndices is not [var i]) return;
        await _vm.AddBumps(_vm.Model.Instances[i]);
        RefreshFromVm();
    }
    private bool CanAddInstanceBumps() => InstanceIndices is [var i] && _vm?.CanAddBumps(i) == true;

    [RelayCommand(CanExecute = nameof(CanConvertInstanceLands))]
    private void ConvertInstanceLands()
    {
        SelectPinned();
        _vm!.ConvertSelectedInstanceLands();
        RefreshFromVm();
    }
    private bool CanConvertInstanceLands() => InstanceIndices is [var i] && _vm?.LandsOf(i).Count > 0;

    /// <summary>None first, then the materials of the layout's technology and circuitRF's own.</summary>
    [ObservableProperty] private IReadOnlyList<string> _instanceFillOptions = ["None"];
    [ObservableProperty] private int _instanceFillIndex = -1;
    /// <summary>Said beside a fill that fills nothing.</summary>
    [ObservableProperty] private string _instanceFillNote = "";
    /// <summary>Its bottom and top above the bottom of the layout's stackup.</summary>
    [ObservableProperty] private string _instanceHeightText = "";

    partial void OnInstanceFillIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || newValue < 0 || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectedInstanceGapFill(newValue == 0 ? null : InstanceFillOptions[newValue]);
        RefreshFromVm();
    }

    private void RefreshInstanceFill(LayoutInstance inst)
    {
        var options = new List<string> { "None" };
        options.AddRange(MaterialLibraries.NamesFor(_vm!.Technology));
        if (inst.GapFill is { Length: > 0 } fill && !options.Contains(fill, StringComparer.OrdinalIgnoreCase)) options.Add(fill);
        if (!InstanceFillOptions.SequenceEqual(options)) InstanceFillOptions = options;
        InstanceFillIndex = inst.GapFill is { Length: > 0 } named ? options.FindIndex(1, o => string.Equals(o, named, StringComparison.OrdinalIgnoreCase)) : 0;
    }

    /// <summary>Automatic first, naming what was found, then the stackup's layers. In a package there is only Automatic.</summary>
    [ObservableProperty] private IReadOnlyList<string> _instanceStandsOnOptions = [];
    [ObservableProperty] private int _instanceStandsOnIndex = -1;
    [ObservableProperty] private string _instanceStandsOnTip = "";
    [ObservableProperty] private string _instanceStandoffText = "";
    [ObservableProperty] private string? _instanceStandoffError;

    partial void OnInstanceStandsOnIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || newValue < 0 || oldValue == newValue || _vm is null || InstanceIndices is not [var i]) return;
        SelectPinned();
        _vm.SetSelectedInstanceStanding(newValue == 0 ? null : InstanceStandsOnOptions[newValue], _vm.Model.Instances[i].StandoffDbu);
        RefreshFromVm();
    }

    public void CommitInstanceStandoffText(string text)
    {
        if (_vm is null || InstanceIndices is not [var i]) return;
        long gap = 0;
        if (!string.IsNullOrWhiteSpace(text) && !LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out gap))
        { InstanceStandoffError = "Not a length"; return; }
        InstanceStandoffError = null;
        SelectPinned();
        _vm.SetSelectedInstanceStanding(_vm.Model.Instances[i].StandsOn, gap);
        RefreshFromVm();
    }

    private void RefreshInstanceStanding(int index, LayoutInstance inst)
    {
        var at = index < _vm!.Model.Instances.Count ? _vm.StandsAt(index) : null;
        InstanceStands = at is not null;
        InstanceStackedDieValue = _vm.StackedDieOf(inst);
        InstanceMountIndex = _vm.FaceDownOf(inst) is { } down && (at is not null || InstanceStackedDieValue is not null) ? down ? 1 : 0 : -1;
        RefreshInstanceFill(inst);
        InstanceLandsIndex = (int)inst.Lands;
        AddInstanceBumpsCommand.NotifyCanExecuteChanged();
        ConvertInstanceLandsCommand.NotifyCanExecuteChanged();
        InstanceFillNote = at is { Under: not null } && inst.GapFill is not null && inst.StandoffDbu <= 0 ? "no gap" : "";
        string Length(long nm) => LayoutUnits.Format(LayoutUnits.NmToDbu(nm, _vm.Model.DbuPerMicron), _vm.DisplayUnit, _vm.Model.DbuPerMicron);
        InstanceHeightText = at?.Height is { } h ? $"{Length(h.BottomNm)} to {Length(h.TopNm)} {LayoutUnits.Suffix(_vm.DisplayUnit)}" : "–";
        if (at is not { } a)
        {
            if (InstanceStandsOnOptions is not ["Automatic"]) InstanceStandsOnOptions = ["Automatic"];
            (InstanceStandsOnIndex, InstanceStandsOnTip, InstanceStandoffText, InstanceStandoffError) = (0, "", "", null);
            return;
        }
        bool automatic = inst.StandsOn is not { Length: > 0 } || a.InPackage;
        var options = new List<string> { automatic && a.Under is { } under ? $"Automatic: {under}" : "Automatic" };
        if (!a.InPackage)
        {
            options.AddRange((_vm.Technology?.Stackup.Layers ?? []).Where(l => l.Kind != StackupKind.Via).Select(l => l.Name));
            if (!automatic && !options.Contains(inst.StandsOn!, StringComparer.OrdinalIgnoreCase)) options.Add(inst.StandsOn!);
        }
        if (!InstanceStandsOnOptions.SequenceEqual(options)) InstanceStandsOnOptions = options;
        InstanceStandsOnIndex = automatic ? 0 : options.FindIndex(1, o => string.Equals(o, inst.StandsOn, StringComparison.OrdinalIgnoreCase));
        InstanceStandsOnTip = a.Why is { } why ? $"Not in 3D: it {why}." : "What this part stands on in 3D. Automatic: the highest metal, dielectric or part under it.";
        SetTextIfNotFocused("InstanceStandoff", LayoutUnits.Format(inst.StandoffDbu, _vm.DisplayUnit, _vm.Model.DbuPerMicron), () => InstanceStandoffText, v => InstanceStandoffText = v);
    }

    /// <summary>True when this placement's designator has been dragged off its automatic position,
    /// which is exactly when Reset has something to do (R-fp4b-6b).</summary>
    [ObservableProperty] private bool _instanceDesignatorIsManual;

    [ObservableProperty] private string _instanceMagText = "";
    [ObservableProperty] private string? _instanceMagError;
    public bool HasInstanceMagError => InstanceMagError is not null;

    [ObservableProperty] private string _instanceRowsText = "";
    [ObservableProperty] private string? _instanceRowsError;
    public bool HasInstanceRowsError => InstanceRowsError is not null;

    [ObservableProperty] private string _instanceColsText = "";
    [ObservableProperty] private string? _instanceColsError;
    public bool HasInstanceColsError => InstanceColsError is not null;

    [ObservableProperty] private string _instancePitchXText = "";
    [ObservableProperty] private string? _instancePitchXError;
    public bool HasInstancePitchXError => InstancePitchXError is not null;

    [ObservableProperty] private string _instancePitchYText = "";
    [ObservableProperty] private string? _instancePitchYError;
    public bool HasInstancePitchYError => InstancePitchYError is not null;

    /// <summary>Live "rows × cols = N placements" readout — blank for a plain (non-arrayed) instance,
    /// so the row is unobtrusive for the overwhelmingly common single-placement case.</summary>
    [ObservableProperty] private string _instanceArrayCountText = "";
    public bool HasInstanceArrayCount => InstanceArrayCountText.Length > 0;
    partial void OnInstanceArrayCountTextChanged(string value) => OnPropertyChanged(nameof(HasInstanceArrayCount));

    // ── The selected instance's footprint (brief-footprint-3 R-fp3-6a) ──────────────────────────
    //
    // Beside rotation, mirror, mag and array, and it re-points the instance through the SAME
    // ReplaceSelectedInstance path all four of those use — so it is one undoable command, like every
    // other instance edit. The row content is brief 2's combobox content: every case reading its
    // metric twin and its millimetres, because 0201 imperial and 0201 metric are two real case sizes
    // differing by 2.4x and a row reading only "0402" is the defect.
    //
    // There is deliberately no None row. This is a RE-POINT: an instance must reference something,
    // and "no cell" is not a state a placed instance can be in. Removing it is Delete, which is one
    // keystroke away; pointing it at a hand-drawn or imported cell is the Re-target… button directly
    // above, which already exists and already opens the right picker.

    /// <summary>The rows of the instance footprint combobox. When the instance is NOT drawing a
    /// built-in land pattern, row 0 names the cell it IS drawing and selecting it changes nothing —
    /// the picker never claims a case size for artwork that is not one.</summary>
    public ObservableCollection<string> InstanceFootprintOptions { get; } = [];

    /// <summary>IPC-7351B density levels, in the order a picker reads them — the same list and the
    /// same order the schematic's own footprint row uses.</summary>
    public static string[] InstanceFootprintDensityOptions => ParameterEditorViewModel.FootprintDensityOptions;

    [ObservableProperty] private int _instanceFootprintIndex;
    [ObservableProperty] private int _instanceFootprintDensityIndex;

    /// <summary>The Flange row: for an instance that is a DFN or a QFN.</summary>
    [ObservableProperty] private bool _showInstanceFlange;
    [ObservableProperty] private int _instanceFlangeIndex;
    public static string[] InstanceFlangeOptions => ParameterEditorViewModel.FootprintFlangeOptions;

    /// <summary>False for a PCell that draws its own artwork and is not a land pattern — MLIN, a
    /// coupled line, a via array. Both the case picker and the density picker go away with it,
    /// because neither describes such a part: a microstrip's outline comes from its width and
    /// length, and IPC-7351B land protrusion has nothing to protrude from. Everything else keeps
    /// the row, including a hand-drawn or imported cell, where re-pointing at a built-in land
    /// pattern is a real edit (row 0 names the cell it is drawing today).</summary>
    [ObservableProperty] private bool _showInstanceFootprintRow = true;

    /// <summary>True when row 0 is the "this is not a built-in" row, i.e. when the case rows start at
    /// index 1. Kept rather than re-derived so the two handlers below cannot disagree about it.</summary>
    private bool _instanceFootprintHasCurrentRow;

    /// <summary>The land patterns the rows offer, in row order.</summary>
    private IReadOnlyList<FootprintRef> _instanceFootprintChoices = [];

    /// <summary>What one placed instance may be re-pointed to: the patterns with as many pads as the one it has, so its pins stay
    /// what they are, and the two-terminal cases for an instance that is not a built-in pattern.</summary>
    private static IReadOnlyList<FootprintRef> FootprintChoicesFor(FootprintRef? current)
        => [.. LayoutEditorViewModel.BuiltInFootprints.Where(r => current is null ? r.Case is not null : r.PadCount == current.PadCount)
                                                  .Select(r => r.WithChoicesOf(current))];

    // A PICK IS APPLIED AFTER THE COMBOBOX HAS FINISHED SELECTING (field report, 2026-09-27: the layout
    // crashed opening a dropdown after footprints had been changed). These two handlers run INSIDE the
    // ComboBox's own two-way SelectedIndex write-back, and applying the pick there re-points the instance,
    // which raises Model.Changed, which refreshes this panel, which rebuilt InstanceFootprintOptions — the
    // very ItemsSource the ComboBox was part-way through selecting from. Avalonia throws inside that nested
    // selection commit, and the binding SWALLOWS a write-back exception, so nothing was reported: the
    // control was simply left half-updated. Measured with a headless reproduction of this exact shape
    // (see src/Ui/RESOLVED.md): swallowed exceptions on every run applied synchronously, none posted.
    // The crash itself surfaced later, on the next open of that dropdown, as the ArgumentOutOfRange
    // inside VirtualizingStackPanel that both crash logs carry.

    /// <summary>How a pick is deferred past the ComboBox's selection. Tests run the work inline.</summary>
    internal Action<Action> PostToUi { get; set; } = work => Avalonia.Threading.Dispatcher.UIThread.Post(work);

    partial void OnInstanceFootprintIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _vm is null) return;
        PostInstanceFootprint(newValue, InstanceFootprintDensityIndex, null);
    }

    partial void OnInstanceFootprintDensityIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _vm is null) return;
        PostInstanceFootprint(InstanceFootprintIndex, newValue, null);
    }

    partial void OnInstanceFlangeIndexChanged(int value)
    {
        if (_isRefreshing || _vm is null) return;
        PostInstanceFootprint(InstanceFootprintIndex, InstanceFootprintDensityIndex, value);
    }

    /// <param name="flangeIndex">The flange picked, or null to keep the one the instance has.</param>
    private void PostInstanceFootprint(int rowIndex, int densityIndex, int? flangeIndex)
    {
        // The row index means something only against the rows AND the instance it was picked from; a
        // selection that changed before the post ran drops the pick rather than re-pointing another part.
        var vm = _vm;
        bool hadCurrentRow = _instanceFootprintHasCurrentRow;
        var choices = _instanceFootprintChoices;
        var target = SingleSelectedInstance;
        PostToUi(() =>
        {
            if (!ReferenceEquals(vm, _vm) || target is null || !ReferenceEquals(target, SingleSelectedInstance)) return;
            ApplyInstanceFootprint(rowIndex, densityIndex, flangeIndex, hadCurrentRow, choices);
        });
    }

    private void ApplyInstanceFootprint(int rowIndex, int densityIndex, int? flangeIndex, bool hadCurrentRow, IReadOnlyList<FootprintRef> choices)
    {
        int caseIndex = hadCurrentRow ? rowIndex - 1 : rowIndex;
        if ((uint)caseIndex >= (uint)choices.Count) return;

        var reference = choices[caseIndex] with
        {
            Density = densityIndex switch { 1 => DensityLevel.Most, 2 => DensityLevel.Least, _ => DensityLevel.Nominal },
        };
        if (flangeIndex is { } picked) reference = reference.WithFlange(ParameterEditorViewModel.FlangeAt(picked));

        SelectPinned();
        _vm!.RetargetSelectedInstanceToFootprint(reference);
        RefreshFromVm();
    }

    /// <summary>Rebuilds the rows and THEN sets the selection, in that order — the wBond round-6
    /// defect is exactly this control shape, and a selection assigned before the collection is
    /// populated is silently dropped and reads blank.</summary>
    private void RefreshInstanceFootprint(LayoutInstance inst, CellLayoutResolution resolution)
    {
        // Read the instance the CALLER resolved, not SingleSelectedInstance — that property is null
        // for the whole of a move drag (it refuses to answer while InstanceDragOverrides is
        // non-empty), and the panel refreshes on every drag frame, so row 0 read "(no cell)" from
        // press to release and reverted on commit. The footprint is a property of the cell, which a
        // drag does not touch; there is nothing here to protect from a preview clone.
        var origin = resolution is { State: CellLayoutState.Resolved, View.PCellOrigin: { } o } ? o : null;
        FootprintRef? current = origin is not null
                                && FootprintRef.TryParse(origin.GeneratorId, out var parsed, out _)
            ? parsed : null;

        // A generated cell that is NOT a land pattern has neither a case nor a density, so the whole
        // row goes away rather than offering to re-point a microstrip at an 0402 pad pair.
        ShowInstanceFootprintRow = origin is null || current is not null;

        _instanceFootprintHasCurrentRow = current is null;

        _instanceFootprintChoices = FootprintChoicesFor(current);
        var rows = new List<string>(_instanceFootprintChoices.Count + 1);
        if (_instanceFootprintHasCurrentRow)
        {
            string name = inst.CellRef is { Length: > 0 } r
                ? System.IO.Path.GetFileName(r.TrimEnd('/', '\\'))
                : "(no cell)";
            rows.Add(name);
        }
        foreach (var r in _instanceFootprintChoices) rows.Add(r.BodyDisplay);

        // Rebuilt only when the rows actually differ. This runs on every frame of a move drag, and a
        // Clear-and-refill of a ComboBox's ItemsSource recycles every one of its item containers — the
        // churn the dropdown crash of 2026-09-27 needed. The rows are the same for every built-in part.
        if (!InstanceFootprintOptions.SequenceEqual(rows, System.StringComparer.Ordinal))
        {
            InstanceFootprintOptions.Clear();
            foreach (var row in rows) InstanceFootprintOptions.Add(row);
        }

        int index = 0;
        if (current is not null)
            for (int i = 0; i < _instanceFootprintChoices.Count; i++)
                if (string.Equals(_instanceFootprintChoices[i].Code, current.Code,
                                  System.StringComparison.OrdinalIgnoreCase))
                { index = i; break; }

        InstanceFootprintIndex = index;
        InstanceFootprintDensityIndex = current?.Density switch
        {
            DensityLevel.Most  => 1,
            DensityLevel.Least => 2,
            _ => 0,
        };
        ShowInstanceFlange = current?.HasFlangeChoice == true;
        InstanceFlangeIndex = ParameterEditorViewModel.FlangeIndexOf(current);
    }

    private LayoutInstance? SingleSelectedInstance =>
        _pinnedInstance is null ? _vm?.SingleSelectedInstance
        : _vm is { } vm && InstanceIndices is [int i] ? vm.EffectiveInstanceAt(i) : null;

    /// <summary>Free-text CellRef edit (LostFocus/Enter) — the companion "Re-target…" button in the
    /// view's code-behind opens the same cell-picker dialog the Instance tool uses and calls
    /// <see cref="LayoutEditorViewModel.RetargetSelectedInstance"/> directly, then this method's own
    /// <see cref="RefreshFromVm"/> call picks up the result. A refused retarget (cycle detected —
    /// reported via Messages by the VM) simply leaves the text showing the unchanged original CellRef.</summary>
    public void CommitInstanceCellRefText(string text)
    {
        if (_vm is null) return;
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) { RefreshFromVm(); return; }
        SelectPinned();
        _vm.RetargetSelectedInstance(trimmed);
        RefreshFromVm();
    }

    public void CommitInstanceXText(string text)
    {
        if (_vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var x))
        { InstanceXError = "Invalid value"; return; }
        InstanceXError = null;
        SelectPinned();
        _vm.CommitSelectedInstancePosition(x, null);
        RefreshFromVm();
    }

    public void CommitInstanceYText(string text)
    {
        if (_vm is null) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var y))
        { InstanceYError = "Invalid value"; return; }
        InstanceYError = null;
        SelectPinned();
        _vm.CommitSelectedInstancePosition(null, y);
        RefreshFromVm();
    }

    public void CommitInstanceRotationText(string text)
    {
        if (_vm is null) return;
        if (!NumericText.TryParseDouble(text.Trim().TrimEnd('\u00B0'), out var deg)
            || !double.IsFinite(deg))
        { InstanceRotationError = "Rotation must be an angle in degrees"; return; }
        InstanceRotationError = null;
        SelectPinned();
        _vm.SetSelectedInstanceRotationDegrees(deg);
        RefreshFromVm();
    }

    partial void OnInstanceMirrorXValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectedInstanceMirrorX(newValue.Value);
        RefreshFromVm();
    }

    partial void OnInstanceLockedValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectionLocked(newValue.Value);
        RefreshFromVm();
    }

    partial void OnInstanceSideIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || newValue < 0 || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectedInstancesSide(newValue == 1 ? PlacementSide.Bottom : PlacementSide.Top);
        RefreshFromVm();   // a refusal puts the combo back on the side the parts are actually on
    }

    partial void OnInstanceShowInnerRefDesValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        SelectPinned();
        _vm.SetSelectedInstancesShowInnerRefDes(newValue.Value);
        RefreshFromVm();
    }

    partial void OnInstanceShowRefDesValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        // The VM's own method applies to the whole selection, so the checkbox is the multi-select
        // edit R-fp4b-6d asks for the moment more than one instance is selected — and one undo entry
        // either way.
        SelectPinned();
        _vm.SetSelectedInstancesShowRefDes(newValue.Value);
        RefreshFromVm();
    }

    /// <summary>
    /// Commits a hand-placed instance's own designator. <b>It is a designator, not free text</b>
    /// (R-fp4b-1d): a user who wants arbitrary words on silk uses the Label tool, because a drawn
    /// string free to diverge from the instance's identity produces a board whose silkscreen lies,
    /// which is the one outcome a designator exists to prevent. Blank clears it — an instance with no
    /// identity draws nothing, rather than being handed a fabricated one (R-fp4b-8c).
    /// </summary>
    public void CommitInstanceRefDesText(string text)
    {
        if (_vm is null) return;
        SelectPinned();
        _vm.CommitSelectedInstanceRefDes(text);
        RefreshFromVm();
    }

    /// <summary>R-fp4b-6b — back to DERIVED, never back to a remembered number.</summary>
    public void ResetInstanceDesignatorPosition()
    {
        if (_vm is null) return;
        SelectPinned();
        _vm.ResetSelectedDesignatorPositions();
        RefreshFromVm();
    }

    public void CommitInstanceMagText(string text)
    {
        if (_vm is null) return;
        if (!NumericText.TryParseDouble(text, out var mag) || mag <= 0)
        { InstanceMagError = "Magnification must be a positive number"; return; }
        InstanceMagError = null;
        SelectPinned();
        _vm.CommitSelectedInstanceMagText(text);
        RefreshFromVm();
    }

    public void CommitInstanceRowsText(string text)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return;
        if (!int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var rows) || rows < 1)
        { InstanceRowsError = "Rows must be a positive integer"; return; }
        InstanceRowsError = null;
        SelectPinned(); _vm.CommitSelectedInstanceArray(rows, inst.Cols, inst.PitchX, inst.PitchY);
        RefreshFromVm();
    }

    public void CommitInstanceColsText(string text)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return;
        if (!int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var cols) || cols < 1)
        { InstanceColsError = "Columns must be a positive integer"; return; }
        InstanceColsError = null;
        SelectPinned(); _vm.CommitSelectedInstanceArray(inst.Rows, cols, inst.PitchX, inst.PitchY);
        RefreshFromVm();
    }

    public void CommitInstancePitchXText(string text)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var px))
        { InstancePitchXError = "Invalid value"; return; }
        InstancePitchXError = null;
        SelectPinned(); _vm.CommitSelectedInstanceArray(inst.Rows, inst.Cols, px, inst.PitchY);
        RefreshFromVm();
    }

    public void CommitInstancePitchYText(string text)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var py))
        { InstancePitchYError = "Invalid value"; return; }
        InstancePitchYError = null;
        SelectPinned(); _vm.CommitSelectedInstanceArray(inst.Rows, inst.Cols, inst.PitchX, py);
        RefreshFromVm();
    }

    private void RefreshInstanceContext()
    {
        _selected = [];
        _isRefreshing = true;
        IsEmptyState = false;
        IsMixedContext = false;
        IsInstanceContext = true;
        IsEditingEnabled = !DragBlocksEdits();

        var indices = InstanceIndices;
        IsSingleInstanceSelected = indices.Count == 1;
        var sides = indices.Select(i => _vm!.EffectiveInstanceAt(i).Side).Distinct().ToList();
        InstanceSideIndex = sides.Count == 1 ? (int)sides[0] : -1;
        if (IsSingleInstanceSelected)
        {
            var inst = _vm!.EffectiveInstanceAt(indices[0]);
            var resolution = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
            ApplyExternalStatus(ExternalCellStatusResolver.Classify(inst.CellRef, _vm.InstanceBaseDir));
            ApplyInterfaceChange(inst.CellRef);
            SelectionSummaryText = InstanceSummary(inst, resolution, ExternalSourceName);
            IsSelectedInstancePCell = resolution is
                { State: CellLayoutState.Resolved, View.PCellOrigin: not null };
            ShowPCellParameterList = IsSelectedInstancePCell;
            // A genuinely NEW selection resets the entry-mode toggle back to canonical Z1/Z2/L — the
            // toggle is session-local display state (see its own doc comment), not something that
            // should silently carry over from whatever instance was selected before. Keyed on the
            // SELECTION INDEX, not the resolved CellRef: committing a W1/W2/F3db edit forks the
            // instance onto a NEW generated cell (R-L5-2's copy-on-write) at the SAME index — that is
            // an edit to the still-selected instance, not a new selection, and must not silently
            // revert the toggle the user is actively looking at mid-edit.
            if (_pcellEntryModeSelectionIndex != indices[0]) { MklopfUsesWidthEntry = false; MklopfUsesF3dbEntry = false; }
            _pcellEntryModeSelectionIndex = indices[0];
            IsMklopfTarget = ResolveSelectedInstancePCellComponentName() == SymbolKind.Mklopf;
            IsMlinTarget = ResolveSelectedInstancePCellComponentName() == SymbolKind.Mlin;
            _mmicReadoutKind = ResolveSelectedInstancePCellComponentName() is { } rk && MmicPassiveInjection.HasReadout(rk) ? rk : null;
            MklopfEntryModeAvailable = IsMklopfTarget && TryResolveMklopfSubstrate(out _, out _, out _);
            OnPropertyChanged(nameof(MklopfImpedanceToggleLabel));
            OnPropertyChanged(nameof(MklopfLengthToggleLabel));
            OnPropertyChanged(nameof(MklopfEntryModeDisabledReason));
            OnPropertyChanged(nameof(MklopfImpedanceToggleTip));
            OnPropertyChanged(nameof(MklopfLengthToggleTip));
            ToggleMklopfImpedanceEntryCommand.NotifyCanExecuteChanged();
            ToggleMklopfLengthEntryCommand.NotifyCanExecuteChanged();
            if (ShowPCellParameterList) RebuildOrRefreshPCellParamRows(inst);
            else { PCellParamRows = null; _pcellParamGeneratedCellDir = null; }

            // Set from the ROWS, after building them, not from "is this a PCell" before. A built-in
            // land pattern is a generated cell that declares no parameters at all — its case and its
            // density are its IDENTITY (R-fp1-4c) — so the list would otherwise be a "Parameters"
            // header over 60px of nothing. Read off the rows rather than off the generator so this
            // can never hide a list that would have had something in it.
            ShowPCellParameterList = IsSelectedInstancePCell && PCellParamRows is { Count: > 0 };
            SetTextIfNotFocused("InstanceCellRef", inst.CellRef ?? "", () => InstanceCellRefText, v => InstanceCellRefText = v);
            SetTextIfNotFocused("InstanceX", LayoutUnits.Format(inst.X, _vm.DisplayUnit, _vm.Model.DbuPerMicron), () => InstanceXText, v => InstanceXText = v);
            SetTextIfNotFocused("InstanceY", LayoutUnits.Format(inst.Y, _vm.DisplayUnit, _vm.Model.DbuPerMicron), () => InstanceYText, v => InstanceYText = v);
            SetTextIfNotFocused("InstanceRotation", FormatDegrees(inst.RotationDegrees), () => InstanceRotationText, v => InstanceRotationText = v);
            InstanceMirrorXValue = inst.MirrorX;
            InstanceLockedValue = inst.Locked;
            // R-fp4b-6e: the header string already shows (cell - SchematicId) and keeps doing so.
            // This row is the same fact made EDITABLE where it can be, and the two must keep agreeing,
            // which they do because both read DisplayRefDes and neither holds a copy.
            SetTextIfNotFocused("InstanceRefDes", inst.DisplayRefDes ?? "", () => InstanceRefDesText, v => InstanceRefDesText = v);
            InstanceRefDesEditable = string.IsNullOrEmpty(inst.SchematicId);
            InstanceRefDesHint = InstanceRefDesEditable
                ? "Drawn on silkscreen. Drag it on the canvas to move it."
                : "This part's designator comes from the schematic. Rename it there and re-run Update Layout.";
            InstanceShowRefDesValue = inst.DesignatorShown;
            InstanceShowInnerRefDesValue = _vm.InnerDesignatorsShown(inst);
            RefreshInstanceStanding(indices[0], inst);
            InstanceDesignatorIsManual = inst.LabelDx is not null || inst.LabelDy is not null || inst.LabelRotDeg is not null;
            SetTextIfNotFocused("InstanceMag", inst.Mag.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture), () => InstanceMagText, v => InstanceMagText = v);
            SetTextIfNotFocused("InstanceRows", inst.Rows.ToString(System.Globalization.CultureInfo.InvariantCulture), () => InstanceRowsText, v => InstanceRowsText = v);
            SetTextIfNotFocused("InstanceCols", inst.Cols.ToString(System.Globalization.CultureInfo.InvariantCulture), () => InstanceColsText, v => InstanceColsText = v);
            SetTextIfNotFocused("InstancePitchX", LayoutUnits.Format(inst.PitchX, _vm.DisplayUnit, _vm.Model.DbuPerMicron), () => InstancePitchXText, v => InstancePitchXText = v);
            SetTextIfNotFocused("InstancePitchY", LayoutUnits.Format(inst.PitchY, _vm.DisplayUnit, _vm.Model.DbuPerMicron), () => InstancePitchYText, v => InstancePitchYText = v);

            int rows = System.Math.Max(1, inst.Rows), cols = System.Math.Max(1, inst.Cols);
            long count = (long)rows * cols;
            InstanceArrayCountText = count > 1 ? $"{rows} × {cols} = {count:N0} placements" : "";

            RefreshInstanceFootprint(inst, resolution);
        }
        else
        {
            SelectionSummaryText = $"{indices.Count} instances selected";
            IsSelectedInstancePCell = false;
            ShowPCellParameterList = false;
            PCellParamRows = null; _pcellParamGeneratedCellDir = null;
            IsMklopfTarget = false; MklopfEntryModeAvailable = false;
            IsMlinTarget = false;
            _mmicReadoutKind = null;
            MklopfUsesWidthEntry = false; MklopfUsesF3dbEntry = false;
            _pcellEntryModeSelectionIndex = null;
            ToggleMklopfImpedanceEntryCommand.NotifyCanExecuteChanged();
            ToggleMklopfLengthEntryCommand.NotifyCanExecuteChanged();
            ApplyExternalStatus(ExternalCellStatus.NotExternal);
            InstanceCellRefText = ""; InstanceXText = ""; InstanceYText = "";
            InstanceRotationText = ""; InstanceMirrorXValue = null;
            var locks = indices.Select(i => _vm!.EffectiveInstanceAt(i).Locked).Distinct().ToList();
            InstanceLockedValue = locks.Count == 1 ? locks[0] : null;
            InstanceRefDesText = ""; InstanceRefDesEditable = false; InstanceRefDesHint = "";
            InstanceShowRefDesValue = null; InstanceShowInnerRefDesValue = null; InstanceStands = false; InstanceStackedDieValue = null; InstanceMountIndex = -1; InstanceDesignatorIsManual = false;
            InstanceMagText = ""; InstanceRowsText = ""; InstanceColsText = "";
            InstancePitchXText = ""; InstancePitchYText = ""; InstanceArrayCountText = "";
            if (InstanceFootprintOptions.Count > 0) InstanceFootprintOptions.Clear();
            _instanceFootprintHasCurrentRow = false;
            ShowInstanceFootprintRow = true;
        }


        _isRefreshing = false;
    }

    // ── Flatten tolerance (Curve / Path / Circle / RoundedRect — blank = inherit) ──────────────
    // §1.3.0 of brief-L1h-scale-and-context-menu.md: R9b says EVERY curved primitive carries a
    // flatten tolerance; L0a's table only gave it to the two edge-list types. Circle/RoundedRect
    // gained the field (LayoutModel.cs); this panel is widened to match, everywhere the predicate
    // gates on shape type.

    [ObservableProperty] private bool _showFlattenTol;
    [ObservableProperty] private string _flattenTolText = "";
    [ObservableProperty] private string? _flattenTolError;
    public bool HasFlattenTolError => FlattenTolError is not null;

    /// <summary>Shown as the tolerance box's placeholder when blank (gate 6a) — the resolved
    /// technology-inherited value, not a generic "inherit" string, so the user can see the number
    /// they're actually getting without having to type anything.</summary>
    [ObservableProperty] private string _flattenTolPlaceholder = "";

    private static bool IsCurvedPrimitive(LayoutShape s) => s is CurveShape or PathShape or CircleShape or RoundedRectShape;

    private static long? GetOwnFlattenTol(LayoutShape s) => s switch
    {
        CurveShape c       => c.FlattenTolDbu,
        PathShape p        => p.FlattenTolDbu,
        CircleShape c      => c.FlattenTolDbu,
        RoundedRectShape r => r.FlattenTolDbu,
        _                  => null,
    };

    private static void SetOwnFlattenTol(LayoutShape s, long? v)
    {
        switch (s)
        {
            case CurveShape c:       c.FlattenTolDbu = v; break;
            case PathShape p:        p.FlattenTolDbu = v; break;
            case CircleShape c:      c.FlattenTolDbu = v; break;
            case RoundedRectShape r: r.FlattenTolDbu = v; break;
        }
    }

    public void CommitFlattenTolText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;

        long? newTol;
        if (string.IsNullOrWhiteSpace(text)) newTol = null;
        else if (LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu) && dbu > 0) newTol = dbu;
        else
        {
            FlattenTolError = LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out _)
                ? "Flatten tolerance must be greater than 0"
                : "Invalid value";
            return;
        }

        FlattenTolError = null;
        ApplyToEach<long?>("Flatten Tolerance", GetOwnFlattenTol, SetOwnFlattenTol, newTol, IsCurvedPrimitive);
        RefreshFromVm();
    }

    // ── Vertex list (L1j §3) — shown for exactly one Polygon/Curve/Path, last in the panel ────────

    [ObservableProperty] private bool _showVertexList;

    private sealed record RingInfo(int Ring, string HeaderText, int VertexCount);
    private List<RingInfo>? _vertexRingPlan;
    private LazyIndexedList<object>? _vertexRowsBacking;

    /// <summary>Index-addressed, lazily-materializing row sequence: a <see cref="RingHeaderRow"/> per
    /// ring ("Outer (12)", "Hole 1 (8)", outer first — §3.1a) followed by that ring's
    /// <see cref="VertexRowViewModel"/>s. R-L1j-6: constructs a row on first access only; R-L1j-6's
    /// refresh rule (below) never replaces this instance for an unchanged ring structure.</summary>
    public LazyIndexedList<object>? VertexRows
    {
        get => _vertexRowsBacking;
        private set { if (!ReferenceEquals(_vertexRowsBacking, value)) { _vertexRowsBacking = value; OnPropertyChanged(); } }
    }

    private void RebuildOrRefreshVertexRows(LayoutShape shape)
    {
        var newPlan = BuildRingPlan(shape);
        bool structureChanged = _vertexRingPlan is null || !RingPlanMatches(_vertexRingPlan, newPlan);
        if (structureChanged)
        {
            _vertexRingPlan = newPlan;
            int totalRows = 0;
            foreach (var r in newPlan) totalRows += 1 + r.VertexCount;
            var plan = newPlan;
            VertexRows = new LazyIndexedList<object>(totalRows, i => BuildVertexRow(plan, i));
        }
        else if (_vertexRowsBacking is not null)
        {
            // R-L1j-6: same ring structure — never rebuild the collection (would thrash the panel and
            // lose scroll position/focus). Push fresh values into only the REALIZED rows.
            foreach (var idx in _vertexRowsBacking.MaterializedIndices.ToList())
                if (_vertexRowsBacking[idx] is VertexRowViewModel row) row.RefreshFromShape();
        }
    }

    private static List<RingInfo> BuildRingPlan(LayoutShape shape)
    {
        var plan = new List<RingInfo>();
        int outerCount = LayoutShapeEditing.XyOf(shape).Length / 2;
        plan.Add(new RingInfo(-1, $"Outer ({outerCount})", outerCount));
        var holes = LayoutShapeEditing.HolesOf(shape);
        if (holes is not null)
            for (int h = 0; h < holes.Count; h++)
                plan.Add(new RingInfo(h, $"Hole {h + 1} ({holes[h].Length / 2})", holes[h].Length / 2));
        return plan;
    }

    private static bool RingPlanMatches(List<RingInfo> a, List<RingInfo> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Ring != b[i].Ring || a[i].VertexCount != b[i].VertexCount) return false;
        return true;
    }

    private object BuildVertexRow(List<RingInfo> plan, int globalIndex)
    {
        int cursor = 0;
        foreach (var ring in plan)
        {
            if (globalIndex == cursor) return new RingHeaderRow(ring.HeaderText);
            int vertexStart = cursor + 1;
            if (globalIndex < vertexStart + ring.VertexCount)
                return new VertexRowViewModel(this, ring.Ring, globalIndex - vertexStart);
            cursor = vertexStart + ring.VertexCount;
        }
        throw new System.ArgumentOutOfRangeException(nameof(globalIndex));
    }

    /// <summary>Re-reads one vertex's position/edge kind from the CURRENT single selection's
    /// effective shape (R-L1j-1) — called for a full rebuild and, live, for every already-realized
    /// row during a drag or an unrelated model change (R-L1j-6).</summary>
    internal void PopulateVertexRow(VertexRowViewModel row)
    {
        if (_vm is null || _selected.Count != 1) return;
        var shape = _selected[0];
        long[]? xy = row.Ring < 0 ? LayoutShapeEditing.XyOf(shape) : LayoutShapeEditing.HolesOf(shape)?.ElementAtOrDefault(row.Ring);
        if (xy is null || row.VertexIndex * 2 + 1 >= xy.Length) return; // stale row past a structural change

        long x = xy[2 * row.VertexIndex], y = xy[2 * row.VertexIndex + 1];
        if (_focusedField != row.FieldKeyX) row.XText = LayoutUnits.Format(x, _vm.DisplayUnit, _vm.Model.DbuPerMicron);
        if (_focusedField != row.FieldKeyY) row.YText = LayoutUnits.Format(y, _vm.DisplayUnit, _vm.Model.DbuPerMicron);
        row.EdgeText = ComputeEdgeText(shape, row);
    }

    private static string ComputeEdgeText(LayoutShape shape, VertexRowViewModel row)
    {
        if (row.Ring >= 0) return "Line"; // §3.1a: holes are always plain polygons, never their own edge list
        var edges = LayoutShapeEditing.EdgesOf(shape);
        bool closed = LayoutShapeEditing.IsClosed(shape);
        int vertexCount = LayoutShapeEditing.XyOf(shape).Length / 2;
        if (!closed && row.VertexIndex == vertexCount - 1) return ""; // open Path's last vertex has no outgoing edge
        if (edges is null) return "Line";
        return row.VertexIndex < edges.Count ? edges[row.VertexIndex].Kind.ToString() : "Line";
    }

    /// <summary>Committing a vertex edit is ONE <see cref="ReplaceShapeCommand"/> (L1d's single
    /// geometry-edit command) — mirrors exactly what a canvas vertex-drag commits, so undo restores
    /// the shape at its original index and the Polygon→Curve promotion rule keeps working unchanged.</summary>
    internal void CommitVertexField(VertexRowViewModel row, bool isX, string text)
    {
        if (DragBlocksEdits() || _vm is null || _selected.Count != 1) return;
        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out var v))
        { row.Error = "Invalid value"; return; }
        row.Error = null;

        var shape = _selected[0];
        long[]? xy = row.Ring < 0 ? LayoutShapeEditing.XyOf(shape) : LayoutShapeEditing.HolesOf(shape)?.ElementAtOrDefault(row.Ring);
        if (xy is null || row.VertexIndex * 2 + 1 >= xy.Length) return;

        long curX = xy[2 * row.VertexIndex], curY = xy[2 * row.VertexIndex + 1];
        if (text == LayoutUnits.Format(isX ? curX : curY, _vm.DisplayUnit, _vm.Model.DbuPerMicron)) return;   // left as it was
        long newX = isX ? v : curX, newY = isX ? curY : v;
        if (newX == curX && newY == curY) return;

        int shapeIndex = SingleSelectedIndex();
        LayoutShape after = row.Ring < 0
            ? LayoutShapeEditing.SetVertex(shape, row.VertexIndex, newX, newY)
            : LayoutShapeEditing.SetHoleVertex(shape, row.Ring, row.VertexIndex, newX, newY);
        _vm.Execute(new ReplaceShapeCommand(_vm.Model, shapeIndex, shape, after));
        RefreshFromVm();
    }

    /// <summary>Escape on a vertex row's X or Y — reverts just that field, bypassing the focus guard.
    /// Cheaper than <see cref="RevertField"/>: only this one row needs to re-read, not the whole panel.</summary>
    internal void RevertVertexField(VertexRowViewModel row, bool isY)
    {
        string? saved = _focusedField;
        _focusedField = null;
        row.RefreshFromShape();
        _focusedField = saved;
        row.Error = null;
    }

    // ── PCell parameter list (brief-L5-followups.md §5/R-L5f-8) — shown for exactly one PCell
    // instance, in the SAME bounded region the vertex list uses (mutually exclusive: a selection is
    // either shape context or instance context, never both — see the shared Grid.Row="1" in the view).

    [ObservableProperty] private bool _showPCellParameterList;

    // ── MKlopf entry-mode toggle (brief-L5-followups-2.md §1/R-L5g-1) ──────────────────────────────
    // Unlike the schematic side (ParameterEditorViewModel), the generated cell's own PCellOrigin.
    // Parameters ALWAYS holds the CANONICAL Z1/Z2/L set (see OrderedParamNames' own doc comment) — a
    // layout instance has no separate "which route is currently declared" state to persist. So the
    // toggle here is PURELY a session-local DISPLAY choice, reset on every new selection: it decides
    // whether the row list shows Z1/Z2/L or W1/W2/F3db, and committing an edit in the alternate route
    // converts back to canonical Z1/Z2/L before calling EditInstancePCellParameters — there is nothing
    // to undo for the toggle itself (only an actual value edit is undoable, exactly as for any other
    // row). "Last-edited field is authoritative and never written back from the other" (the Scale-
    // dialog rule) falls out for free: the alternate-route value is always FRESHLY RE-DERIVED from
    // whatever the canonical value currently is, every time a row repopulates — nothing is cached
    // across edits that could go stale or disagree.
    [ObservableProperty] private bool _mklopfUsesWidthEntry;
    [ObservableProperty] private bool _mklopfUsesF3dbEntry;

    /// <summary>True only when the single selected instance resolves to an MKLOPF-generated cell —
    /// gates the toggle buttons themselves (they have no meaning for any other PCell).</summary>
    public bool IsMklopfTarget { get; private set; }

    /// <summary>True only when the single selected instance resolves to an MLIN-generated cell — gates
    /// the derived <see cref="MlinZ0Row"/> row (the Z0 its width gives, and the width a Z0 needs).</summary>
    public bool IsMlinTarget { get; private set; }

    /// <summary>
    /// MLIN's derived impedance row. Never stored on the cell: it shows the static Hammerstad-Jensen Z0
    /// of the current <c>W</c> on the layout's own substrate, and an edit synthesises the width that
    /// gives it and writes <c>W</c> (one undoable parameter edit, like any other row). W stays the one
    /// authoritative parameter because the generator, its grips, LVS and the EM extractor all read W.
    /// </summary>
    internal const string MlinZ0Row = "Z0";

    /// <summary>A selected TFR or MIMCAP — the parts with a computed "R"/"C" row after L (the
    /// resistance or capacitance W×L comes out to; <c>MmicPassiveInjection.Readout</c>).
    /// Null for anything else.</summary>
    private SymbolKind? _mmicReadoutKind;

    private string? MmicReadoutRow => _mmicReadoutKind is { } k ? MmicPassiveInjection.ReadoutName(k) : null;

    /// <summary>R-L5g-1's own "disable with a reason" requirement: the Z1/Z2⇄W1/W2 and L⇄F3db
    /// conversions both need a resolved substrate (H/T/Er) — <see cref="TryResolveMklopfSubstrate"/>
    /// is the ONE place that resolution happens, the SAME <see cref="SubstrateResolver.ResolveElectrical"/>
    /// call <c>MKlopfPCell.Generate</c> itself uses (against <see cref="PCellLayerSelection.Default"/> —
    /// a per-instance layer override is a narrow, named simplification: the common case, per this
    /// codebase's own "empty means follow the technology" convention, is that no override is set).</summary>
    public bool MklopfEntryModeAvailable { get; private set; }

    public string MklopfImpedanceToggleLabel => MklopfUsesWidthEntry ? "Use Z1/Z2" : "Use W1/W2";
    public string MklopfLengthToggleLabel     => MklopfUsesF3dbEntry  ? "Use L"     : "Use F3db";

    /// <summary>brief-L5-followups-3.md §4 (R-L5h-9): "a disabled control must say why" — non-null
    /// only when the toggle genuinely cannot act right now, so a plain click on a technology-less
    /// document never reads as "pressed it and nothing happened."</summary>
    public string? MklopfEntryModeDisabledReason =>
        IsMklopfTarget && !MklopfEntryModeAvailable
            ? "No technology resolves for this document — can't convert Z1/Z2 ⇄ W1/W2 or L ⇄ F3db." : null;

    public string MklopfImpedanceToggleTip => MklopfEntryModeDisabledReason ?? "Switch between Z1/Z2 and W1/W2 entry";
    public string MklopfLengthToggleTip     => MklopfEntryModeDisabledReason ?? "Switch between L and F3db entry";

    [RelayCommand(CanExecute = nameof(CanToggleMklopfEntry))]
    private void ToggleMklopfImpedanceEntry()
    {
        MklopfUsesWidthEntry = !MklopfUsesWidthEntry;
        if (SingleSelectedInstance is { } inst) RebuildOrRefreshPCellParamRows(inst, forceRebuild: true);
    }

    [RelayCommand(CanExecute = nameof(CanToggleMklopfEntry))]
    private void ToggleMklopfLengthEntry()
    {
        MklopfUsesF3dbEntry = !MklopfUsesF3dbEntry;
        if (SingleSelectedInstance is { } inst) RebuildOrRefreshPCellParamRows(inst, forceRebuild: true);
    }

    private bool CanToggleMklopfEntry() => IsMklopfTarget && MklopfEntryModeAvailable;

    /// <summary>See <see cref="MklopfEntryModeAvailable"/>'s own doc comment. Returns false (and
    /// leaves h/t/er at 0) when no technology resolves — the caller must never show a conversion
    /// computed from these in that case.</summary>
    private bool TryResolveMklopfSubstrate(out double h, out double t, out double er)
    {
        h = t = er = 0;
        if (_vm?.Technology is not { } tech) return false;
        var layers = SingleSelectedInstance is { } inst ? _vm.LayerSelectionOf(inst) : PCellLayerSelection.Default;
        var (substrate, _, _) = SubstrateResolver.ResolveElectrical(tech, layers);
        if (substrate is null) return false;
        h = substrate.HeightMeters; t = substrate.ThicknessMeters; er = substrate.RelativePermittivity;
        return true;
    }

    private string? _pcellParamGeneratedCellDir; // which generated cell the current row set was built from
    private int? _pcellEntryModeSelectionIndex; // which SelectedInstanceIndices[0] the entry-mode toggle belongs to
    private LazyIndexedList<PCellParamRowViewModel>? _pcellParamRowsBacking;

    /// <summary>Index-addressed, lazily-materializing row sequence — R-L1j-6's pattern (this codebase's
    /// established fix for "Avalonia virtualizes containers, not items"), reused verbatim rather than
    /// reinvented for a second list type.</summary>
    public LazyIndexedList<PCellParamRowViewModel>? PCellParamRows
    {
        get => _pcellParamRowsBacking;
        private set { if (!ReferenceEquals(_pcellParamRowsBacking, value)) { _pcellParamRowsBacking = value; OnPropertyChanged(); } }
    }

    /// <summary>Ordered parameter names for <paramref name="origin"/> — <c>ComponentTypeRegistry.
    /// DefaultParameters</c>' own declared order (matching the schematic's own symbol) filtered to the
    /// names actually present on this generated cell (a content-addressed cell's <c>PCellOrigin.
    /// Parameters</c> always holds the CANONICAL set — e.g. MKlopf's Z1/Z2/L, never the alternate
    /// W1/W2/F3db entry routes, which are converted away before the cell is ever created — so no
    /// "which entry route" filtering is needed for the underlying storage, unlike §1's schematic-side
    /// resolution). R-L5g-1: when the entry-mode toggle is active for an MKLOPF target, "Z1"/"Z2" are
    /// swapped for the PSEUDO-names "W1"/"W2" at the SAME list positions (and "L" for "F3db") — these
    /// never exist in <paramref name="origin"/>.Parameters itself; <see cref="PopulatePCellParamRow"/>/
    /// <see cref="CommitPCellParamField"/> both special-case them, converting on the way in and out.</summary>
    private List<string> OrderedParamNames(PCellOrigin origin)
    {
        var ordered = new List<string>();
        if (LayoutToSchematicGenerator.TryGetSymbolKind(origin.GeneratorId, out var kind))
            foreach (var dp in ComponentTypeRegistry.DefaultParameters(kind, 0))
                if (origin.Parameters.ContainsKey(dp.Name) && !ordered.Contains(dp.Name))
                    ordered.Add(dp.Name);
        // Every remaining name is shown. Filtering a built-in's list down to its registry entry was
        // TRIED here (to hide the inert Z1/Z2 a cell forked by the pre-guard MTee bug still carries)
        // and REVERTED: PCellPropertiesInspectorParameterListTests deliberately places non-registry
        // parameters on a built-in-generator cell and expects them listed, so "a built-in's registry
        // entry is its complete interface" is not an assumption this codebase holds. The write path
        // that minted those orphans is fixed below; an already-forked cell keeps showing them.
        foreach (var name in origin.Parameters.Keys)
            if (!ordered.Contains(name)) ordered.Add(name);

        if (IsMlinTarget)
        {
            int iW = ordered.IndexOf("W");
            if (iW >= 0 && !ordered.Contains(MlinZ0Row)) ordered.Insert(iW + 1, MlinZ0Row);
        }

        if (MmicReadoutRow is { } readout && !ordered.Contains(readout))
        {
            int after = ordered.IndexOf(MmicPassiveInjection.ReadoutFollows(_mmicReadoutKind!.Value));
            ordered.Insert(after >= 0 ? after + 1 : ordered.Count, readout);
        }

        if (IsMklopfTarget)
        {
            if (MklopfUsesWidthEntry)
            {
                int i1 = ordered.IndexOf("Z1"); if (i1 >= 0) ordered[i1] = "W1";
                int i2 = ordered.IndexOf("Z2"); if (i2 >= 0) ordered[i2] = "W2";
            }
            if (MklopfUsesF3dbEntry)
            {
                int iL = ordered.IndexOf("L"); if (iL >= 0) ordered[iL] = "F3db";
            }
        }
        return ordered;
    }

    private void RebuildOrRefreshPCellParamRows(LayoutInstance inst, bool forceRebuild = false)
    {
        var res = CellLayoutResolver.Resolve(inst, _vm!.InstanceBaseDir, _vm.Technology);
        if (res.State != CellLayoutState.Resolved || res.View!.PCellOrigin is not { } origin)
        { PCellParamRows = null; _pcellParamGeneratedCellDir = null; return; }

        string cellKey = inst.CellRef; // content-addressed: a different value set is always a different CellRef
        if (forceRebuild || _pcellParamRowsBacking is null || _pcellParamGeneratedCellDir != cellKey)
        {
            _pcellParamGeneratedCellDir = cellKey;
            var names = OrderedParamNames(origin);
            PCellParamRows = new LazyIndexedList<PCellParamRowViewModel>(names.Count, i => BuildPCellParamRow(names, i));
        }
        else
        {
            foreach (var idx in _pcellParamRowsBacking.MaterializedIndices.ToList())
                _pcellParamRowsBacking[idx].RefreshFromInstance();
        }
    }

    /// <summary>The entry-mode pseudo-names' own units — hardcoded, mirroring exactly what the
    /// schematic side's own toggle hardcodes (<c>ParameterEditorViewModel.MklopfParam</c> calls):
    /// W1/W2 are lengths ("mm", routed through the layout's own display unit like any other length
    /// row), F3db is a frequency ("GHz" — no workspace-technology convention of its own, same reason
    /// the schematic side never varies it either).</summary>
    private static string? MklopfPseudoParamUnit(string name) => name switch
    {
        "W1" or "W2" => "mm",
        "F3db"        => "GHz",
        _             => null,
    };

    private PCellParamRowViewModel BuildPCellParamRow(List<string> names, int index)
    {
        string name = names[index];
        // IsMklopfTarget gate: MTee/MTaper/MCross declare real W1/W2 parameters of their own, and
        // only MKlopf's entry-mode rewrite mints them as PSEUDO-names. Without the gate this
        // short-circuits the registry unit lookup for those generators too (see the matching note
        // in PopulatePCellParamRow).
        if (IsMklopfTarget && MklopfPseudoParamUnit(name) is { } pseudoUnit)
            return new PCellParamRowViewModel(this, name, pseudoUnit);
        if (IsMlinTarget && name == MlinZ0Row)
            return new PCellParamRowViewModel(this, name, "Ω");
        if (name == MmicReadoutRow)
            return new PCellParamRowViewModel(this, name, "", computed: true,
                tip: "Estimated from the geometry — a readout, not an input.");

        // What the GENERATOR says about this parameter, from its two independent sources: the
        // declaration (labels, enumerations, bounds, the DIMENSION — asked of the script) and the run
        // that produced this cell (which parameters it turned out to derive — recorded with the
        // cell). Both are optional and both are absent for a built-in, which is why a built-in's rows
        // are unchanged.
        var info = DeclaredParamInfo(name);

        return new PCellParamRowViewModel(this, name, UnitForPCellParam(name, info),
                                          info,
                                          SelectedInstanceComputes(name),
                                          SelectedInstanceDoesNotRead(name));
    }

    /// <summary>
    /// The unit a PCell parameter is shown and typed in — <b>the one string the whole read/write
    /// path is keyed on</b>. "mm" routes through the LAYOUT's own display unit (R-L5f-8), so a
    /// length reads "10 µm" on this MMIC and "0.4 mil" on a board and parses back the same way;
    /// "deg" is degrees; "" is a bare number.
    ///
    /// <para><b>Two sources, in this order, and the second is not a fallback for a missing first.</b>
    /// A BUILT-IN PCell's unit belongs to the component that declares it, and that is the only place
    /// that knows a Klopfenstein <c>Z1</c> is ohms or an <c>F3db</c> is gigahertz — a dimension
    /// cannot say either. A SCRIPT-BACKED one has no such component at all
    /// (<c>LayoutToSchematicGenerator.TryGetSymbolKind</c> maps built-in ids only), so its unit can
    /// only come from what the generator DECLARED.</para>
    ///
    /// <para><b>OWNER REPORT, 2026-09-15.</b> That second source did not exist: every script-backed
    /// parameter got "", which made a 10 µm turn width read as <c>0.00001</c> next to a layout whose
    /// every other dimension was in µm — and made the field uneditable in any unit, because with no
    /// unit to strip <c>"10 um"</c> does not parse and a bare <c>10</c> commits ten METRES. A kit
    /// declares its dimensions already (it is what makes the host's metre-to-DBU conversion possible
    /// at all); nothing was carrying them this far.</para>
    /// </summary>
    private string UnitForPCellParam(string name, PCellParameterInfo? info)
    {
        if (ResolveSelectedInstancePCellComponentName() is { } kind)
            foreach (var dp in ComponentTypeRegistry.DefaultParameters(kind, 0))
                if (dp.Name == name) return dp.Unit;

        return info?.Dimension switch
        {
            PCellDimension.Length => "mm",
            PCellDimension.Angle  => "deg",
            _                     => "",
        };
    }

    /// <summary>The generator's declaration for one parameter of the selected instance's cell, or
    /// null when nothing declares one.
    ///
    /// <para>The declaration list is fetched per row rather than once per rebuild because
    /// <see cref="PCellRegistry.DeclaredParameters"/> is already a cached lookup on the provider's
    /// own <c>describe</c> reply — asked once per script and held for its lifetime — so caching it
    /// again here would only add a copy that can go stale when a kit is reloaded.</para></summary>
    private PCellParameterInfo? DeclaredParamInfo(string name)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return null;
        var res = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
        if (res.State != CellLayoutState.Resolved || res.View!.PCellOrigin is not { } origin) return null;

        // A built-in generator declares nothing; a parameter its part names a closed set of values for (BONDPAD's Opening) or a
        // layer of the technology for (its StackTo) offers the same list here that the schematic's parameter editor does.
        if (LayoutToSchematicGenerator.TryGetSymbolKind(origin.GeneratorId, out var kind))
        {
            if (ComponentTypeRegistry.NamedParamOptions(kind, name) is { Count: > 0 } named)
                return new PCellParameterInfo(name, PCellValueKind.String, Choices: [.. named.Select(v => (PCellValue)v)], Listed: true);
            if (ComponentTypeRegistry.LayerChoiceKindFor(kind, name) is { } layers && _vm.Technology is { } tech)
                return new PCellParameterInfo(name, PCellValueKind.String, Choices: [.. LayerChoices(tech, layers).Select(v => (PCellValue)v)], Listed: true);
            return null;
        }

        IReadOnlyList<PCellParameterInfo>? declared;
        // A kit whose interpreter will not start must not take the parameter list down with it — the
        // rows still render, as plain text, exactly as they did before any of this existed.
        try { declared = PCellRegistry.DeclaredParameters(origin.GeneratorId); }
        catch { return null; }
        if (declared is null) return null;

        foreach (var d in declared)
            if (string.Equals(d.Name, name, StringComparison.Ordinal)) return d;
        return null;
    }

    /// <summary>A layer parameter's choices, as the schematic's parameter editor lists them: empty (the default) first, then
    /// the conductors (only the ground references for a ground), or for a film the resistive films' drawing layers.</summary>
    private static List<string> LayerChoices(Technology tech, ComponentTypeRegistry.LayerChoiceKind kind)
    {
        var list = new List<string> { "" };
        if (kind == ComponentTypeRegistry.LayerChoiceKind.Film)
            list.AddRange(ResistiveFilms.All(tech).Select(f => tech.Layers.FirstOrDefault(d => d.Key == f.Film.Layer)?.Name).OfType<string>());
        else if (kind == ComponentTypeRegistry.LayerChoiceKind.Bump)
            list.AddRange(BumpTypes.Offered(tech).Select(b => b.Name));
        else if (kind == ComponentTypeRegistry.LayerChoiceKind.Metal)
            list.AddRange(BumpInjection.MetalsFor(tech));
        else
            list.AddRange(tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor
                                                         && (kind != ComponentTypeRegistry.LayerChoiceKind.Ground || l.IsGroundReference))
                                             .Select(l => l.Name));
        return list;
    }

    /// <summary>Whether the generator DERIVED this parameter on the run that produced the selected
    /// instance's cell — recorded in the cell itself, so it needs no running interpreter.</summary>
    private bool SelectedInstanceComputes(string name)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return false;
        var res = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
        return res is { State: CellLayoutState.Resolved, View.PCellOrigin: { } origin }
               && origin.IsComputed(name);
    }

    /// <summary>Whether the run that drew the selected instance's cell never READ this parameter —
    /// recorded in the cell itself, like <see cref="SelectedInstanceComputes"/> and for the same
    /// reason (a cache hit does not re-run the generator). Display only; nothing branches on it.</summary>
    private bool SelectedInstanceDoesNotRead(string name)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return false;
        var res = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
        return res is { State: CellLayoutState.Resolved, View.PCellOrigin: { } origin }
               && origin.IsUnread(name);
    }

    private SymbolKind? ResolveSelectedInstancePCellComponentName()
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return null;
        var res = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
        if (res.State == CellLayoutState.Resolved && res.View!.PCellOrigin is { } origin &&
            LayoutToSchematicGenerator.TryGetSymbolKind(origin.GeneratorId, out var kind))
            return kind;
        return null;
    }

    /// <summary>Re-reads one parameter's current SI value from the selected instance's resolved
    /// generated cell and formats it — length ("mm") parameters through the LAYOUT's own display unit
    /// (R-L5f-8: "like every other dimension field"), everything else (Ω, deg, dimensionless) through
    /// its own natural unit, SI underneath either way (R-pc-6).</summary>
    internal void PopulatePCellParamRow(PCellParamRowViewModel row)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst || _focusedField == row.FieldKey) return;
        var res = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
        if (res.State != CellLayoutState.Resolved || res.View!.PCellOrigin is not { } origin) return;

        // OWNER REPORT: this branch used to key on the NAME alone, with no IsMklopfTarget guard —
        // so an MTee/MTaper/MCross W1 or W2 (three generators genuinely declare those names) fell
        // into MKlopf's entry-mode conversion. With no technology it blanked the field and set an
        // error (the reported "the W fields disappear"); with one it read Z1/Z2 — absent on those
        // cells, so silently 50 Ω/50 Ω — and displayed a synthesized 50 Ω width in place of the
        // instance's real one. W3/W4/L never matched, which is why only some rows misbehaved.
        // The pseudo-name rewrite in OrderedParamNames is already gated on IsMklopfTarget; these
        // consumers are the mirror of it and must carry the same gate.
        if (row.Name == MmicReadoutRow)
        {
            // Live during a W/L grip drag, like every other row.
            var geometry = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (pname, pvalue) in ParametersForDisplay(origin.Parameters))
                if (SchematicLayoutPlanner.TryAsNumber(pvalue, out double v)) geometry[pname] = v;
            string? readout = MmicPassiveInjection.Readout(_vm.Technology, _mmicReadoutKind!.Value, geometry, out string? note,
                                                           origin.Parameters.Text(MmicPassiveInjection.FilmParam));
            row.Error = note;
            row.ShowValue(readout ?? "—", null);
            return;
        }

        if (IsMlinTarget && row.Name == MlinZ0Row)
        {
            if (!TryResolveMklopfSubstrate(out double mh, out double mt, out double mer))
            { row.ShowValue("", null); row.Error = "No technology resolves — can't compute Z0."; return; }
            // Live during a W grip drag, like every other row.
            double w = ParametersForDisplay(origin.Parameters).Real("W", 0.0);
            if (!(w > 0)) { row.ShowValue("", null); row.Error = "W is not a positive width."; return; }
            var mlinReporter = new MicrostripValidityReporter("(layout MLIN Z0)");
            double z0 = HammerstadJensen.Compute(w, mh, mt, mer, mlinReporter).Z0;
            z0 = System.Math.Round(z0, 2);
            var notes = mlinReporter.Drain();
            row.Error = notes.Count > 0 ? string.Join(" ", notes.Select(n => n.Message)) : null;
            row.ShowValue(FormatPCellParamValue(row.Unit, z0), PCellValue.Real(z0));
            return;
        }

        if (IsMklopfTarget && row.Name is "W1" or "W2" or "F3db")
        {
            if (!TryResolveMklopfSubstrate(out double h, out double t, out double er))
            { row.ShowValue("", null); row.Error = "No technology resolves — can't convert."; return; }
            // The DERIVED entry-mode rows read through the same live source as the canonical ones, so
            // dragging MKlopf's far-end grip moves F3db (which is a function of L) in step with the
            // artwork rather than showing the value the drag started from.
            var mk = ParametersForDisplay(origin.Parameters);
            double z1 = mk.Real("Z1", 50.0);
            double z2 = mk.Real("Z2", 50.0);
            var reporter = new MicrostripValidityReporter("(layout entry-mode display)");
            double converted;
            if (row.Name is "W1" or "W2")
            {
                var (w1, w2) = MicrostripKlopfEntryConversion.ImpedanceToWidth(z1, z2, h, t, er, reporter);
                converted = row.Name == "W1" ? w1 : w2;
            }
            else
            {
                double gammaMax = mk.Real("GammaMax", 0.05);
                double l = mk.Real("L", 0.02);
                converted = MicrostripKlopfEntryConversion.LengthToF3db(z1, z2, gammaMax, l, h, t, er, reporter);
            }
            row.Error = null;
            row.ShowValue(FormatPCellParamValue(row.Unit, converted), PCellValue.Real(converted));
            return;
        }

        // Live during a grip drag: read the solver's in-flight value for THIS instance in place of
        // the committed one, so the panel and the artwork tell the same story while the user drags.
        // Every parameter the drag is not touching still comes from the committed set, so a two-axis
        // grip moves exactly two rows and a one-axis grip exactly one.
        var source = ParametersForDisplay(origin.Parameters);

        // A DERIVED parameter's stored value is whatever it was stored with — it is not read, so
        // nothing has been keeping it in step with the geometry that determines it. Where the
        // generator reported what it actually came out to, that is the only current number.
        // row.IsComputed, not origin.IsComputed: a parameter the DECLARATION marks derived is just as
        // unread as one the run reported, and its stored number is just as stale.
        if (row.IsComputed)
        {
            row.Error = null;
            if (origin.ComputedValues is { } derived && derived.TryGetValue(row.Name, out var computed))
                row.ShowValue(FormatPCellParamValue(row.Unit, computed), computed);
            else
                // Nothing reported one. The stored number is NOT shown in its place: it is the value
                // the design was saved with, it stopped being true the moment a dimension moved, and
                // in a field the user cannot edit it reads as the generator's own answer. A blank
                // says the one true thing — this is derived, and nobody here knows to what.
                row.ShowValue(PCellParamRowViewModel.NoDerivedValue, null);
            return;
        }

        if (!source.TryGetValue(row.Name, out var value)) return;

        row.ShowValue(FormatPCellParamValue(row.Unit, value), value);
    }

    /// <summary>Commits a checkbox row. Writes back in the parameter's OWN vocabulary — a Bool
    /// parameter gets a Bool, and a parameter whose generator spells its two states "Yes"/"No" gets
    /// that kit's own words back, never a <c>true</c> it has no case for.</summary>
    internal void CommitPCellParamFlag(PCellParamRowViewModel row, bool value)
    {
        if (DragBlocksEdits() || _vm is null) return;
        var indices = InstanceIndices;
        if (indices.Count != 1) return;

        PCellValue written;
        if (row.Info is { } info && info.IsYesNoPair)
        {
            var choice = value ? info.TrueChoice : info.FalseChoice;
            if (choice is not { } c) return;
            written = c;
        }
        else
        {
            written = PCellValue.Bool(value);
        }

        row.Error = null;
        _vm.EditInstancePCellParameters(indices[0], new Dictionary<string, PCellValue> { [row.Name] = written });
        RefreshFromVm();
    }

    /// <summary>
    /// The committed parameters, or the grip drag's in-flight ones when a drag is running on the
    /// instance currently being inspected. Index-checked rather than assumed: a drag on one instance
    /// must never bleed into a panel showing a different one.
    /// </summary>
    private IReadOnlyDictionary<string, PCellValue> ParametersForDisplay(
        IReadOnlyDictionary<string, PCellValue> committed)
    {
        if (_vm is null || _vm.PCellHandleDragParameters is not { } live) return committed;
        var indices = InstanceIndices;
        if (indices.Count != 1 || indices[0] != _vm.PCellHandleDragInstanceIndex) return committed;
        return live;
    }

    /// <summary>
    /// Contract version 2: a parameter is no longer necessarily a number. A Real still goes through
    /// the unit machinery below (that is every built-in PCell's every parameter); every other kind
    /// shows its own text, because there is no unit to convert a model name or a flag through and
    /// formatting one as a number would show a confident <c>0</c> where the real value is a word.
    /// </summary>
    /// <summary>A generator's declared bound, formatted exactly as a VALUE in the same row would be
    /// — see <c>PCellParamRowViewModel.FormatBound</c>. Separate only because a bound is a bare
    /// double and a value is a <see cref="PCellValue"/>.</summary>
    internal string FormatDeclaredBound(string unit, double bound)
        => _vm is null ? bound.ToString(System.Globalization.CultureInfo.InvariantCulture)
                       : FormatPCellParamValue(unit, bound);

    private string FormatPCellParamValue(string unit, PCellValue value)
        => value.Kind == PCellValueKind.Real ? FormatPCellParamValue(unit, value.AsReal()) : value.AsText();

    private string FormatPCellParamValue(string unit, double siValue)
    {
        if (string.Equals(unit, "mm", System.StringComparison.Ordinal))
        {
            long dbu = PCellUnits.MetresToDbu(siValue, _vm!.Model.DbuPerMicron);
            return LayoutUnits.Format(dbu, _vm.DisplayUnit, _vm.Model.DbuPerMicron);
        }
        // A unitless number far from 1 is shown in full, round-trippable form. Five decimals turned a
        // gdsfactory kit's inductance of 3.3303e-11 (passed through exactly, brief-gdf-2 D3) into "0" —
        // and the row's text is what an edit commits, so showing it that way invites storing a zero.
        if (string.IsNullOrEmpty(unit) && siValue != 0 && (Math.Abs(siValue) < 1e-3 || Math.Abs(siValue) >= 1e9))
            return siValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        string display = SchematicLayoutPlanner.Fmt(SchematicLayoutPlanner.ToDisplayValue(unit, siValue));
        return string.IsNullOrEmpty(unit) ? display : $"{display} {unit}";
    }

    private bool TryParsePCellParamValue(string unit, string text, out double siValue)
    {
        siValue = 0;
        string trimmed = text.Trim();
        if (string.Equals(unit, "mm", System.StringComparison.Ordinal))
        {
            if (!LayoutUnits.TryParse(trimmed, _vm!.DisplayUnit, _vm.Model.DbuPerMicron, out var dbu)) return false;
            decimal mm = LayoutUnits.FromDbu(dbu, LayoutUnit.Mm, _vm.Model.DbuPerMicron);
            siValue = (double)mm / 1000.0; // mm -> metres
            return true;
        }

        // Strip a trailing unit suffix the display itself would have appended (e.g. "50 Ω", "90 deg").
        // Compared in the engine's ASCII spelling on both sides, so "200 um", "200 µm" (micro sign)
        // and "200 μm" (Greek mu) all strip against a "µm" row.
        string engineUnit = CircuitRF.Core.Expressions.UnitNormalizer.ToEngineUnit(unit);
        string engineText = CircuitRF.Core.Expressions.UnitNormalizer.ToEngineUnit(trimmed);
        if (engineUnit.Length > 0 && engineText.EndsWith(engineUnit, System.StringComparison.Ordinal))
            trimmed = engineText[..^engineUnit.Length].TrimEnd();
        if (!NumericText.TryParseDouble(trimmed, out double raw))
            return false;
        // "deg"/Ω/dimensionless pass through unchanged (Units.Scale is 1.0 for Ω and undefined for a
        // blank unit; "deg" is EXCLUDED deliberately — see ToDisplayValue's own doc comment: degrees
        // are already the literal storage unit for an Angle-dimensioned PCell parameter). Any OTHER
        // unit (fixed R-L5g-1: previously this branch never scaled at all, silently wrong for a unit
        // like "GHz" whose scale isn't 1 — latent until F3db's entry-mode row exposed it, since every
        // pre-existing PCell param unit here happened to have scale 1) is the exact inverse of
        // ToDisplayValue's own division — multiply back by the same Units.Scale. NORMALIZED, as
        // ToDisplayValue normalizes: Units.Scale is ASCII-only, so an unnormalized "µm" (every MMIC
        // passive's length unit) found no scale, a typed 200 was stored as 200 METRES, and the display
        // — which does normalize — read it back as 200000000 µm.
        if (engineUnit.Length > 0 && !string.Equals(engineUnit, "deg", System.StringComparison.Ordinal))
        {
            double? scale = CircuitRF.Core.Expressions.Units.Scale(engineUnit);
            if (scale is > 0) raw *= scale.Value;
        }
        siValue = raw;
        return true;
    }

    /// <summary>The kind the selected instance's cell currently stores for <paramref name="name"/> —
    /// Real for anything the row list can't resolve, which is every built-in PCell parameter and the
    /// MKlopf entry-mode pseudo-names.</summary>
    private PCellValueKind CurrentParamKind(string name)
    {
        if (_vm is null || SingleSelectedInstance is not { } inst) return PCellValueKind.Real;
        var res = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
        return res is { State: CellLayoutState.Resolved, View.PCellOrigin: { } origin }
               && origin.Parameters.TryGetValue(name, out var v)
            ? v.Kind : PCellValueKind.Real;
    }

    /// <summary>
    /// Parses an edit back into the kind the parameter already has, and <b>never into a different
    /// one</b>. Which kind a parameter is belongs to the cell that declares it, not to whatever the
    /// user's typing happens to look like — letting a typed <c>4</c> silently turn a finger count
    /// into a Real would change the content hash and, with it, which generated cell the instance
    /// resolves to. A value that cannot be read as that kind is refused by name rather than
    /// coerced.
    /// </summary>
    private bool TryParsePCellParamValue(string unit, PCellValueKind kind, string text,
                                         out PCellValue value, out string? reason)
    {
        value  = PCellValue.Real(0);
        reason = null;
        string trimmed = text.Trim();

        switch (kind)
        {
            case PCellValueKind.Real:
                if (!TryParsePCellParamValue(unit, trimmed, out var si)) { reason = "Invalid value"; return false; }
                value = PCellValue.Real(si);
                return true;

            case PCellValueKind.Int:
                if (!long.TryParse(trimmed, System.Globalization.NumberStyles.Integer,
                                   System.Globalization.CultureInfo.InvariantCulture, out long i))
                { reason = "This parameter takes a whole number."; return false; }
                value = PCellValue.Int(i);
                return true;

            case PCellValueKind.Bool:
                if (bool.TryParse(trimmed, out bool b)) { value = PCellValue.Bool(b); return true; }
                if (trimmed is "1") { value = PCellValue.Bool(true);  return true; }
                if (trimmed is "0") { value = PCellValue.Bool(false); return true; }
                reason = "This parameter takes true or false.";
                return false;

            default:
                value = PCellValue.Text(trimmed);
                return true;
        }
    }

    /// <summary>R-L5f-9: copy-on-write — routes through <see cref="LayoutEditorViewModel.
    /// EditInstancePCellParameters"/>, the SAME repoint-to-whatever-cell-the-new-values-hash-to
    /// mechanism the Properties Inspector's own instance CellRef re-target uses internally; a sibling
    /// instance referencing the pre-edit cell is untouched by construction (nothing here mutates the
    /// generated cell in place).</summary>
    internal void CommitPCellParamField(PCellParamRowViewModel row, string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        var indices = InstanceIndices;
        if (indices.Count != 1) return;

        // A derived parameter is refused HERE as well as being rendered as text, because the view is
        // not the only way in — the same commit is reachable from a test, and from any future host of
        // this list. Writing one would produce a value the generator overwrites on its very next run,
        // via a new content hash and a new generated cell: an edit that appears to take, changes
        // nothing visible, and leaves an orphaned cell behind.
        if (row.IsComputed) return;

        // FOCUS LEAVING A FIELD NOBODY TYPED IN IS NOT AN EDIT (round-7 field report). The list commits
        // on every LostFocus, and clicking the canvas is one. For a stored parameter re-writing its own
        // value was a no-op; for a DERIVED row — MLIN's Z0, MKlopf's W1/W2/F3db — the shown value is
        // ROUNDED, so converting it back wrote a slightly different parameter: a regenerated cell, an
        // undo entry and a rebuilt list on every click away, which is what rendered the dialog garbled.
        if (row.ShownText is { } shown && string.Equals(text.Trim(), shown.Trim(), StringComparison.Ordinal))
        { row.Error = null; return; }

        // IsMklopfTarget gate — the write half of the same defect. Editing an MTee's W1 used to run
        // MKlopf's width→impedance conversion and MERGE Z1/Z2 into that cell's parameter set
        // (EditInstancePCellParameters merges rather than replaces). MTeePCell ignores Z1/Z2, so the
        // edit appeared to do nothing — and OrderedParamNames' defensive tail loop then surfaced the
        // two orphans as new rows, which is the reported "it adds Z1/Z2 fields".
        if (IsMklopfTarget && row.Name is "W1" or "W2" or "F3db")
        {
            CommitMklopfPseudoParamField(row, text, indices[0]);
            return;
        }

        if (IsMlinTarget && row.Name == MlinZ0Row)
        {
            CommitMlinZ0Field(row, text, indices[0]);
            return;
        }

        if (!TryParsePCellParamValue(row.Unit, CurrentParamKind(row.Name), text, out var newValue, out var reason))
        { row.Error = reason; return; }
        row.Error = null;

        _vm.EditInstancePCellParameters(indices[0], new Dictionary<string, PCellValue> { [row.Name] = newValue });
        RefreshFromVm();
    }

    /// <summary>
    /// R-L5g-1: commits a W1/W2/F3db entry-mode edit by converting it BACK to the canonical Z1/Z2/L
    /// keys <c>EditInstancePCellParameters</c> (and the generator itself) actually understand — the
    /// generated cell's own storage never carries these pseudo-names (see <see cref="OrderedParamNames"/>'s
    /// own doc comment). "Last-edited field is authoritative" (the Scale-dialog rule): the OTHER width
    /// in a W1/W2 pair is re-derived from whatever the CURRENT canonical Z1/Z2 resolves to — never a
    /// stale cached value — so a single-field edit never silently overwrites its sibling with anything
    /// but that sibling's own current, real value.
    /// </summary>
    private void CommitMklopfPseudoParamField(PCellParamRowViewModel row, string text, int instanceIndex)
    {
        if (!TryParsePCellParamValue(row.Unit, text, out var newValueSi))
        { row.Error = "Invalid value"; return; }

        var inst = _vm!.Model.Instances[instanceIndex];
        var res = CellLayoutResolver.Resolve(inst, _vm.InstanceBaseDir, _vm.Technology);
        if (res.State != CellLayoutState.Resolved || res.View!.PCellOrigin is not { } origin)
        { row.Error = "Instance no longer resolves"; return; }
        if (!TryResolveMklopfSubstrate(out double h, out double t, out double er))
        { row.Error = "No technology resolves — can't convert."; return; }

        double z1cur = origin.Parameters.Real("Z1", 50.0);
        double z2cur = origin.Parameters.Real("Z2", 50.0);
        var reporter = new MicrostripValidityReporter("(layout entry-mode edit)");

        if (row.Name is "W1" or "W2")
        {
            var (w1cur, w2cur) = MicrostripKlopfEntryConversion.ImpedanceToWidth(z1cur, z2cur, h, t, er, reporter);
            double w1 = row.Name == "W1" ? newValueSi : w1cur;
            double w2 = row.Name == "W2" ? newValueSi : w2cur;
            var (z1, z2) = MicrostripKlopfEntryConversion.WidthToImpedance(w1, w2, h, t, er, reporter);
            row.Error = null;
            _vm.EditInstancePCellParameters(instanceIndex, new Dictionary<string, PCellValue> { ["Z1"] = z1, ["Z2"] = z2 });
        }
        else // "F3db"
        {
            double gammaMax = origin.Parameters.Real("GammaMax", 0.05);
            double l = MicrostripKlopfEntryConversion.F3dbToLength(z1cur, z2cur, gammaMax, newValueSi, h, t, er, reporter);
            row.Error = null;
            _vm.EditInstancePCellParameters(instanceIndex, new Dictionary<string, PCellValue> { ["L"] = l });
        }
        RefreshFromVm();
    }

    /// <summary>
    /// MLIN's Z0 row: synthesises the width that gives the typed Z0 on the layout's substrate
    /// (<see cref="HammerstadJensen.SynthesizeWidth"/>, the inverse of the Compute the row displays) and
    /// writes it to <c>W</c>. A Z0 outside what the model's width range can produce is refused with the
    /// model's own sentence rather than written as a clamped width.
    /// </summary>
    private void CommitMlinZ0Field(PCellParamRowViewModel row, string text, int instanceIndex)
    {
        if (!TryParsePCellParamValue(row.Unit, text, out double z0) || !(z0 > 0))
        { row.Error = "Invalid value"; return; }
        if (!TryResolveMklopfSubstrate(out double h, out double t, out double er))
        { row.Error = "No technology resolves — can't compute a width."; return; }

        var reporter = new MicrostripValidityReporter("(layout MLIN Z0)");
        double w = HammerstadJensen.SynthesizeWidth(z0, h, t, er, reporter);
        var refused = reporter.Drain();
        if (refused.Count > 0) { row.Error = string.Join(" ", refused.Select(n => n.Message)); return; }

        row.Error = null;
        _vm!.EditInstancePCellParameters(instanceIndex, new Dictionary<string, PCellValue> { ["W"] = w });
        RefreshFromVm();
    }

    /// <summary>The single valid model index behind <c>_selected[0]</c> — matches
    /// <see cref="LayoutEditorViewModel.EffectiveSelectedShapes"/>'s own filtering exactly, so this is
    /// never off-by-one even if <c>SelectedIndices</c> happens to carry a stale out-of-range entry
    /// alongside the one valid selection.</summary>
    private int SingleSelectedIndex() =>
        _vm!.SelectedIndices.First(i => i >= 0 && i < _vm.Model.Shapes.Count);

    // ── Context binding ────────────────────────────────────────────────────────

    public void SetContext(LayoutEditorViewModel? vm)
    {
        if (_vm is not null) { _vm.PropertyChanged -= OnVmPropertyChanged; _vm.Model.Changed -= OnModelChanged; }
        _vm = vm;
        if (_vm is not null) { _vm.PropertyChanged += OnVmPropertyChanged; _vm.Model.Changed += OnModelChanged; }
        OnPropertyChanged(nameof(AvailableLayers));
        OnPropertyChanged(nameof(BitmapKeepAspect));
        RefreshFromVm();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LayoutEditorViewModel.Overlay))
            RefreshFromVm();
        else if (e.PropertyName is nameof(LayoutEditorViewModel.DisplayUnit))
            // Every dimension row here is FORMATTED through the editor's display unit
            // (LayoutUnits.Format(..., _vm.DisplayUnit, ...)) and PARSED back through it on commit.
            // Changing um -> mil with a shape already selected therefore left the panel showing the
            // old unit's numbers under the new unit's meaning — 500 stayed "500" when it had become
            // 19.685 mil — and the next commit of any untouched field would have written that stale
            // number back as mil. The panel holds no unit state of its own, so re-running the ordinary
            // refresh is the whole fix: it reformats every row (shape, instance, ruler, vertex list and
            // the materialized PCell parameter rows) from the DBU the model actually holds. A field the
            // user is mid-edit in is left alone, as it is on any other refresh (SetTextIfNotFocused).
            RefreshFromVm();
        else if (e.PropertyName is nameof(LayoutEditorViewModel.Technology))
        {
            OnPropertyChanged(nameof(AvailableLayers));
            // brief-L5-followups-3.md §4 (R-L5h-8): the root cause of "the MKlopf entry-mode toggles
            // are always disabled" — Technology resolves CORRECTLY (confirmed directly: the same
            // SubstrateResolver.ResolveElectrical call the PCell generator itself uses, against the
            // SAME vm.Technology this panel already reads), but a resolution that lands AFTER an MKlopf
            // instance is already selected — e.g. the orphan-technology prompt resolving asynchronously
            // post-open, or any later live .ctech change/retarget — never got picked up: only
            // AvailableLayers was re-raised here, never a re-evaluation of MklopfEntryModeAvailable (or
            // any other Technology-dependent field this panel shows). A snapshot taken WHILE
            // Technology was still null/stale therefore stayed disabled forever, even after Technology
            // resolved — exactly the "pressed it and nothing happened" symptom. RefreshFromVm() is the
            // same call SetContext/instance-selection already trigger, so this is not a new code path,
            // only a missing subscription to an event that already fires.
            RefreshFromVm();
        }
    }

    private void OnModelChanged(object? sender, System.EventArgs e) => RefreshFromVm();

    // ── PINNED TO ONE INSTANCE (round-7 field report, 2026-09-24) ─────────────────────────────────
    //
    // The docked Properties panel follows the selection; the double-click Component Properties window
    // used to as well, so a click on the canvas emptied it, re-selecting rebuilt and resized it, and
    // MKlopf's entry mode reset on every selection change. The schematic's own ParameterEditorDialog
    // is bound to the component it was opened for (SetTargetDirect), and this is the layout's
    // counterpart: the window shows ITS instance whatever the canvas selects, and an edit made in it
    // selects that instance first, because the editor's instance commands act on the selection.
    //
    // Pinned by INDEX, following the object: a parameter edit is copy-on-write and REPLACES the
    // instance at the same index (ReplaceInstanceCommand), while a deletion earlier in the list moves it.

    private LayoutInstance? _pinnedInstance;
    private int _pinnedIndex = -1;

    /// <summary>Pins this view model to the instance at <paramref name="index"/> — see above.</summary>
    public void PinToInstance(int index)
    {
        if (_vm is null || (uint)index >= (uint)_vm.Model.Instances.Count) return;
        _pinnedIndex = index;
        _pinnedInstance = _vm.Model.Instances[index];
        RefreshFromVm();
    }

    /// <summary>The instance(s) this view model describes: the pinned one when pinned, else the
    /// editor's selection.</summary>
    private IReadOnlyList<int> InstanceIndices
    {
        get
        {
            if (_vm is null) return [];
            if (_pinnedInstance is null) return _vm.SelectedInstanceIndices;

            var list = _vm.Model.Instances;
            int moved = list.IndexOf(_pinnedInstance);
            if (moved >= 0) _pinnedIndex = moved;                      // still the same object
            else if ((uint)_pinnedIndex < (uint)list.Count) _pinnedInstance = list[_pinnedIndex]; // replaced in place
            else return [];
            return [_pinnedIndex];
        }
    }

    /// <summary>Before an instance edit made through the editor's selection-based commands: make the
    /// pinned instance the selection, so the edit lands on it.</summary>
    private void SelectPinned()
    {
        if (_vm is null || _pinnedInstance is null || InstanceIndices is not [int index]) return;
        if (_vm.SelectedInstanceIndices is [int only] && only == index && _vm.SelectedIndices.Count == 0) return;
        _vm.SelectInstance(index);
    }

    // ── Refresh ────────────────────────────────────────────────────────────────

    private void RefreshFromVm()
    {
        if (_vm is null) { SetEmpty("No active layout."); return; }

        // A window opened FOR an instance shows that instance whatever the canvas selects.
        if (_pinnedInstance is not null)
        {
            if (InstanceIndices.Count == 1) RefreshInstanceContext();
            else SetEmpty("The component this window was opened for is no longer in the layout.");
            return;
        }

        // §9B.6: a PURE ruler selection gets the ruler context. Checked before instances so a
        // ruler-only selection is never mistaken for an empty one; a MIXED selection still shows the
        // shape/instance context it already did, since those two have the richer per-item editing and
        // a mixed panel would offer fields that apply to only some of what is selected.
        if (_vm.SelectedRulerIndices.Count > 0
            && _vm.SelectedIndices.Count == 0 && _vm.SelectedInstanceIndices.Count == 0)
        { RefreshRulerContext(); return; }

        IsRulerContext = false;

        if (_vm.SelectedInstanceIndices.Count > 0 && _vm.SelectedIndices.Count > 0) { RefreshMixedContext(); return; }
        IsMixedContext = false;

        if (_vm.SelectedInstanceIndices.Count > 0) { RefreshInstanceContext(); return; }

        _selected = _vm.EffectiveSelectedShapes().ToList(); // R-L1j-1: drag-override-aware

        if (_selected.Count == 0) { SetEmpty("Select a shape or instance to inspect."); return; }

        _isRefreshing = true;
        IsEmptyState = false;
        IsInstanceContext = false;
        ShowPCellParameterList = false;
        PCellParamRows = null; _pcellParamGeneratedCellDir = null;
        _pcellEntryModeSelectionIndex = null;
        IsEditingEnabled = !DragBlocksEdits(); // R-L1j-2

        SelectionSummaryText = _selected.Count == 1
            ? ShapeTypeName(_selected[0])
            : $"{_selected.Count} shapes selected";

        var sharedLayer = _selected[0].Layer;
        bool layerSame = _selected.All(s => s.Layer == sharedLayer);
        SelectedLayerItem = layerSame ? AvailableLayers.FirstOrDefault(l => l.Key == sharedLayer) : null;

        var shapeLocks = _selected.Select(s => s.Locked).Distinct().ToList();
        ShapeLockedValue = shapeLocks.Count == 1 ? shapeLocks[0] : null;

        var sharedNet = _selected[0].Net;
        bool netSame = _selected.All(s => s.Net == sharedNet);
        SetTextIfNotFocused("Net", netSame ? (sharedNet ?? "") : "", () => NetText, v => NetText = v);

        ShowRectSize = _selected.All(s => s is RectShape or RoundedRectShape);
        if (ShowRectSize)
        {
            var bounds = _selected.Select(RectBoundsOf).ToList();
            SetTextIfNotFocused("RectWidth",  FormatSharedDbu(bounds.Select(b => (long?)(b.X2 - b.X1))), () => RectWidthText,  v => RectWidthText = v);
            SetTextIfNotFocused("RectHeight", FormatSharedDbu(bounds.Select(b => (long?)(b.Y2 - b.Y1))), () => RectHeightText, v => RectHeightText = v);
            SetTextIfNotFocused("RectX",      FormatSharedDbu(bounds.Select(b => (long?)b.X1)),          () => RectXText,      v => RectXText = v);
            SetTextIfNotFocused("RectY",      FormatSharedDbu(bounds.Select(b => (long?)b.Y1)),          () => RectYText,      v => RectYText = v);
        }

        ShowRoundedRect = _selected.All(s => s is RoundedRectShape);
        if (ShowRoundedRect)
            SetTextIfNotFocused("CornerRadius", FormatSharedDbu(_selected.Cast<RoundedRectShape>().Select(s => (long?)s.CornerRadius)),
                () => CornerRadiusText, v => CornerRadiusText = v);

        ShowCircle = _selected.All(s => s is CircleShape);
        if (ShowCircle)
        {
            var circles = _selected.Cast<CircleShape>().ToList();
            SetTextIfNotFocused("Radius",  FormatSharedDbu(circles.Select(s => (long?)s.R)),  () => RadiusText,  v => RadiusText = v);
            SetTextIfNotFocused("CircleX", FormatSharedDbu(circles.Select(s => (long?)s.Cx)), () => CircleXText, v => CircleXText = v);
            SetTextIfNotFocused("CircleY", FormatSharedDbu(circles.Select(s => (long?)s.Cy)), () => CircleYText, v => CircleYText = v);
        }

        ShowVia = _selected.All(s => s is ViaShape);
        if (ShowVia)
        {
            var vias = _selected.Cast<ViaShape>().ToList();
            SetTextIfNotFocused("ViaPadSize", FormatSharedDbu(vias.Select(v => (long?)v.PadSize)), () => ViaPadSizeText, v => ViaPadSizeText = v);
            SetTextIfNotFocused("ViaDrillSize", FormatSharedDbu(vias.Select(v => (long?)v.DrillSize)), () => ViaDrillSizeText, v => ViaDrillSizeText = v);
            SetTextIfNotFocused("ViaX", FormatSharedDbu(vias.Select(v => (long?)v.X)), () => ViaXText, v => ViaXText = v);
            SetTextIfNotFocused("ViaY", FormatSharedDbu(vias.Select(v => (long?)v.Y)), () => ViaYText, v => ViaYText = v);
            UpdateViaSpan(vias);
        }

        ShowPath = _selected.All(s => s is PathShape);
        if (ShowPath)
        {
            var paths = _selected.Cast<PathShape>().ToList();
            SetTextIfNotFocused("PathWidth", FormatSharedDbu(paths.Select(p => (long?)p.Width)), () => PathWidthText, v => PathWidthText = v);
            var ends = paths.Select(p => p.End).Distinct().ToList();
            PathEndStyleValue = ends.Count == 1 ? ends[0] : null;
        }

        ShowLabel = _selected.All(s => s is LabelShape);
        if (ShowLabel)
        {
            var labels = _selected.Cast<LabelShape>().ToList();
            var texts = labels.Select(l => l.Text).Distinct().ToList();
            SetTextIfNotFocused("LabelText", texts.Count == 1 ? texts[0] : "", () => LabelText, v => LabelText = v);
            SetTextIfNotFocused("LabelHeight", FormatSharedDbu(labels.Select(l => (long?)l.Height)), () => LabelHeightText, v => LabelHeightText = v);
            // Blank for a non-cardinal angle rather than showing the nearest cardinal, which would
            // read as an exact value the label does not have. The combo offers the four cardinals; a
            // 45 deg imported annotation is edited by picking one, which snaps it deliberately.
            var rots = labels.Select(l => LayoutAngle.TryCardinal(l.RotationDegrees, out var c) ? c : (LayoutRotation?)null).Distinct().ToList();
            LabelRotationValue = rots.Count == 1 ? rots[0] : null;
            var styles = labels.Select(l => l.Style).Distinct().ToList();
            LabelStyleValue = styles.Count == 1 ? styles[0] : null;
            var fonts = labels.Select(l => l.Font).Distinct().ToList();
            LabelFontValue = fonts.Count == 1 ? fonts[0] : null;
            LengthUnit = LayoutUnits.Suffix(_vm.DisplayUnit);
            SetTextIfNotFocused("LabelPenWidth", FormatSharedDbu(labels.Select(l => l.StrokeWidth)),
                                () => LabelPenWidthText, v => LabelPenWidthText = v);
            // The watermark is the pen a blank field means — the first label's, since a default follows each
            // label's own height.
            LabelPenWidthPlaceholder =
                LayoutUnits.Format((long)System.Math.Round(StrokeText.DefaultPenWidth(labels[0], _vm.Technology)),
                                   _vm.DisplayUnit, _vm.Model.DbuPerMicron) + " (default)";
            SetTextIfNotFocused("LabelX", FormatSharedDbu(labels.Select(l => (long?)l.X)), () => LabelXText, v => LabelXText = v);
            SetTextIfNotFocused("LabelY", FormatSharedDbu(labels.Select(l => (long?)l.Y)), () => LabelYText, v => LabelYText = v);

            ShowPortDirection = labels.All(l => l.IsPort);
            if (ShowPortDirection)
            {
                var dirs = labels.Select(l => l.PortDirection).Distinct().ToList();
                PortDirectionValue = dirs.Count == 1 ? dirs[0] : null;
                RefreshPortKind(labels);
                RefreshPortWidth(labels);
                RefreshPortReturn(labels);
            }
        }
        else
        {
            ShowPortDirection = false;
            ShowPortReturn    = false;
            ShowPortReturnLevel = false;
            ShowPortReference   = false;
        }
        OnPropertyChanged(nameof(LabelHeightCaption));
        OnPropertyChanged(nameof(ShowLabelPenWidth));

        ShowBitmap = _selected.All(s => s is BitmapShape);
        if (ShowBitmap)
        {
            var bmps = _selected.Cast<BitmapShape>().ToList();
            var paths = bmps.Select(b => b.ImagePathRef).Distinct().ToList();
            SetTextIfNotFocused("BitmapPath", paths.Count == 1 ? paths[0] : "", () => BitmapPathText, v => BitmapPathText = v);
            BitmapIsBroken = bmps.Count == 1
                && (string.IsNullOrEmpty(bmps[0].ImagePathRef) || !System.IO.File.Exists(bmps[0].ImagePathRef));

            SetTextIfNotFocused("BitmapX", FormatSharedDbu(bmps.Select(b => (long?)BitmapCenterX(b))), () => BitmapXText, v => BitmapXText = v);
            SetTextIfNotFocused("BitmapY", FormatSharedDbu(bmps.Select(b => (long?)BitmapCenterY(b))), () => BitmapYText, v => BitmapYText = v);
            SetTextIfNotFocused("BitmapWidth", FormatSharedDbu(bmps.Select(b => (long?)b.W)), () => BitmapWidthText, v => BitmapWidthText = v);
            SetTextIfNotFocused("BitmapHeight", FormatSharedDbu(bmps.Select(b => (long?)b.H)), () => BitmapHeightText, v => BitmapHeightText = v);

            var opacities = bmps.Select(b => b.Opacity).Distinct().ToList();
            SetTextIfNotFocused("BitmapOpacity", opacities.Count == 1 ? FormatOpacityPercent(opacities[0]) : "",
                () => BitmapOpacityText, v => BitmapOpacityText = v);

        }

        ShowFlattenTol = _selected.All(IsCurvedPrimitive);
        if (ShowFlattenTol)
        {
            var tols = _selected.Select(GetOwnFlattenTol).Distinct().ToList();
            string tolText = tols.Count == 1 && tols[0] is { } t
                ? LayoutUnits.Format(t, _vm.DisplayUnit, _vm.Model.DbuPerMicron)
                : "";
            SetTextIfNotFocused("FlattenTol", tolText, () => FlattenTolText, v => FlattenTolText = v);
            // The placeholder always shows what a BLANK field resolves to — the technology default
            // (or the hardcoded fallback with none) — never a shape's own override, which is what
            // ResolveTolDbu would return if the representative shape happened to have one set.
            long inherited = _vm.Technology is { DefaultFlattenTolDbu: > 0 } tech
                ? tech.DefaultFlattenTolDbu : LayoutFlattener.DefaultTolDbu;
            FlattenTolPlaceholder = LayoutUnits.Format(inherited, _vm.DisplayUnit, _vm.Model.DbuPerMicron) + " (from technology)";
        }

        ShowVertexList = _selected.Count == 1 && LayoutShapeEditing.IsVertexListShape(_selected[0]);
        if (ShowVertexList) RebuildOrRefreshVertexRows(_selected[0]);
        else { VertexRows = null; _vertexRingPlan = null; }

        _isRefreshing = false;
    }

    /// <summary>Instances and shapes together: a count and the Locked box, nothing that belongs to one of them.</summary>
    private void RefreshMixedContext()
    {
        int instances = _vm!.SelectedInstanceIndices.Count, shapes = _vm.SelectedIndices.Count;
        SetEmpty("");
        _isRefreshing = true;
        IsEmptyState = false;
        IsMixedContext = true;
        IsEditingEnabled = !DragBlocksEdits();
        SelectionSummaryText = $"{instances} {(instances == 1 ? "instance" : "instances")}, " +
                               $"{shapes} {(shapes == 1 ? "shape" : "shapes")}";
        ShapeLockedValue = _vm.SelectionLockedState;
        _isRefreshing = false;
    }

    private void SetEmpty(string message)
    {
        _selected = [];
        _isRefreshing = true;
        IsEmptyState = true;
        EmptyMessage = message;
        SelectionSummaryText = "";
        IsEditingEnabled = true;
        IsInstanceContext = false;
        IsRulerContext = false;
        IsMixedContext = false;
        ShowRoundedRect = ShowCircle = ShowVia = ShowPath = ShowLabel = ShowFlattenTol = ShowRectSize = ShowVertexList = ShowBitmap = ShowPortDirection = false;
        ShowPortReturn = false;
        PortWidthText = PortWidthStatedText = PortReturnText = "";
        OnPropertyChanged(nameof(LabelHeightCaption));
        OnPropertyChanged(nameof(ShowLabelPenWidth));
        ShowPCellParameterList = false;
        PCellParamRows = null; _pcellParamGeneratedCellDir = null;
        _pcellEntryModeSelectionIndex = null;
        FlattenTolPlaceholder = "";
        BitmapIsBroken = false;
        ShapeLockedValue = null;
        VertexRows = null;
        _vertexRingPlan = null;
        _isRefreshing = false;
    }

    private string FormatSharedDbu(IEnumerable<long?> values)
    {
        var distinct = values.Distinct().ToList();
        return distinct.Count == 1 && distinct[0] is { } v && _vm is not null
            ? LayoutUnits.Format(v, _vm.DisplayUnit, _vm.Model.DbuPerMicron)
            : "";
    }

    /// <summary>
    /// Header line for a single selected instance: WHAT it is, plus the schematic instance it came
    /// from when there is one — e.g. <c>"MLIN · ML1"</c>, <c>"OutputMatch · X3"</c>, or a
    /// bare <c>"OutputMatch"</c> for a layout-authored instance with no schematic counterpart.
    ///
    /// <para>Replaces a bare <c>"Instance"</c>, which said nothing a user could act on — every
    /// instance looked identical in the inspector regardless of what it actually was. Plain shapes
    /// have always named their own type here (<see cref="ShapeTypeName"/>); instances now do too.</para>
    ///
    /// <para><b>A PCell is named by its GENERATOR, not its cell folder.</b> A generated cell's folder
    /// name is a content-addressed hash (<c>MLIN_a1b2c3…</c>, see <c>GeneratedCellStore</c>) — an
    /// implementation detail of parameter de-duplication, and meaningless to read. The generator id
    /// is the thing the user recognises, and it is shown BARE: a "(PCell)" tag was tried and removed
    /// at the owner's request — "MLIN" already tells an RF engineer what it is, so the tag was noise.</para>
    /// </summary>
    private static string InstanceSummary(
        LayoutInstance inst, CellLayoutResolution resolution, string? externalSourceName)
    {
        string what =
            resolution is { State: CellLayoutState.Resolved, View.PCellOrigin: { } origin }
                ? origin.GeneratorId
                : CellNameOf(inst.CellRef);

        // MW2 R-mw2-13: a cell that is not this workspace's own says so in its own header, in the
        // convention brief-foreign-documents.md R-fgn-7 already set for title bars — "Amp —
        // [RfFrontEnd]". A resolved external reference is marked too, not only a broken one; being
        // able to see at a glance that a cell in your layout is not yours IS the safety story.
        if (externalSourceName is { Length: > 0 })
            what = $"{what} — [{externalSourceName}]";

        // SchematicId is the schematic component's InstanceName (R-L5's idempotency key), so it is
        // exactly the name shown on the schematic — present only for a schematic-generated instance.
        return string.IsNullOrWhiteSpace(inst.SchematicId) ? what : $"{what} · {inst.SchematicId}";
    }

    // ── External cell reference (MW2 §5) ──────────────────────────────────────

    /// <summary>The referenced workspace's own name, or null when this instance is not external.
    /// Drives the header suffix and the notice band below it.</summary>
    [ObservableProperty] private string? _externalSourceName;

    /// <summary>Non-empty when the reference is external — one line, whether it is fine or not, so
    /// the panel never has to be read twice to find out which.</summary>
    [ObservableProperty] private string _externalRefNoticeText = "";

    /// <summary>True when the reference does not fully resolve, which the view renders as a warning
    /// rather than as ordinary chrome (R-mw2-12: mark the CHROME, never tint the geometry).</summary>
    [ObservableProperty] private bool _externalRefIsProblem;

    /// <summary>The repair offered, in the user's words, or empty when nothing is wrong.</summary>
    [ObservableProperty] private string _externalRefRepairText = "";

    public bool HasExternalRef => !string.IsNullOrEmpty(ExternalRefNoticeText);

    // ── SL3: the cell's interface changed under this instance ─────────────────

    /// <summary>Non-empty when the selected instance's cell no longer publishes the interface it was
    /// placed against (SL3 R-sl3-9). Rendered as a warning band, beside — never instead of — the
    /// external-reference band above: an external cell whose interface changed carries both, and the
    /// two say different things.</summary>
    [ObservableProperty] private string _interfaceChangedNoticeText = "";

    public bool HasInterfaceChanged => InterfaceChangedNoticeText.Length > 0;

    partial void OnInterfaceChangedNoticeTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasInterfaceChanged));
        AcceptNewInterfaceCommand.NotifyCanExecuteChanged();
        AcceptNewInterfaceEverywhereCommand.NotifyCanExecuteChanged();
    }

    /// <summary>R-sl3-10 — one explicit gesture, for this instance.</summary>
    [RelayCommand(CanExecute = nameof(HasInterfaceChanged))]
    private void AcceptNewInterface()
    {
        _vm?.AcceptNewInterface(everyInstanceOfTheCell: false);
        RefreshFromVm();
    }

    /// <summary>R-sl3-10 — the same gesture, for every instance of this cell in this document.</summary>
    [RelayCommand(CanExecute = nameof(HasInterfaceChanged))]
    private void AcceptNewInterfaceEverywhere()
    {
        _vm?.AcceptNewInterface(everyInstanceOfTheCell: true);
        RefreshFromVm();
    }

    private void ApplyInterfaceChange(string? cellRef)
    {
        InterfaceChangedNoticeText = _vm?.InterfaceChangeFor(cellRef)?.InstanceNotice ?? "";
        // TM2 R-tm2-12: the same surface, a separate band. An instance can carry all three at once —
        // "someone else's cell", "its shape changed" and "it is somewhere else now" are three
        // different facts with three different repairs.
        MovedNoticeText            = _vm?.MovedCellFor(cellRef)?.InstanceNotice ?? "";
    }

    // ── TM2: the cell MOVED, and this instance still spells the old place ─────

    /// <summary>Non-empty when the selected instance's reference only resolved through a forwarding
    /// record (TM2 R-tm2-12). Rendered as an ORDINARY band, not a warning one (R-tm2-14): the
    /// artwork is correct and the design behaves as it did.</summary>
    [ObservableProperty] private string _movedNoticeText = "";

    public bool HasMovedCell => MovedNoticeText.Length > 0;

    partial void OnMovedNoticeTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasMovedCell));
        UpdateReferencesCommand.NotifyCanExecuteChanged();
        UpdateReferencesEverywhereCommand.NotifyCanExecuteChanged();
    }

    /// <summary>R-tm2-13 — one explicit gesture, for this instance.</summary>
    [RelayCommand(CanExecute = nameof(HasMovedCell))]
    private void UpdateReferences()
    {
        _vm?.UpdateReferences(everyInstanceOfTheCell: false);
        RefreshFromVm();
    }

    /// <summary>R-tm2-13 — the same gesture, for every instance of this cell in this document.</summary>
    [RelayCommand(CanExecute = nameof(HasMovedCell))]
    private void UpdateReferencesEverywhere()
    {
        _vm?.UpdateReferences(everyInstanceOfTheCell: true);
        RefreshFromVm();
    }

    private void ApplyExternalStatus(ExternalCellStatus status)
    {
        ExternalSourceName = status.State == ExternalCellState.NotExternal ? null : status.SourceName;

        ExternalRefNoticeText = status.State switch
        {
            ExternalCellState.NotExternal      => "",
            ExternalCellState.Resolved         => $"Referenced from the workspace '{status.SourceName}'. "
                                                + "Editing it changes that project, not this one.",
            _                                  => status.Explanation ?? "",
        };
        ExternalRefIsProblem   = status.State is ExternalCellState.WorkspaceNotOpen or ExternalCellState.Broken;
        ExternalRefRepairText  = status.Repair ?? "";
        OnPropertyChanged(nameof(HasExternalRef));
    }

    /// <summary>
    /// The cell's own name from a <c>CellRef</c> — its last path segment, since a CellRef is a
    /// relative path to the cell FOLDER (e.g. <c>../../OutputMatch</c>). Falls back to a plain
    /// "Instance" for an empty/unset ref, so the header never renders blank.
    /// </summary>
    private static string CellNameOf(string? cellRef)
    {
        if (string.IsNullOrWhiteSpace(cellRef)) return "Instance";
        var trimmed = cellRef.Replace('\\', '/').TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        var name = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        return string.IsNullOrWhiteSpace(name) ? "Instance" : name;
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
        // An EM port IS a LabelShape with IsPort set (L8e/D3 — there is deliberately no PortShape),
        // but calling it "Label" here is what made the owner report the Port button as doing nothing:
        // the Properties Inspector was the one place that could have said otherwise and did not.
        LabelShape { IsPort: true } => "Port",
        LabelShape        => "Label",
        BitmapShape       => "Bitmap",
        _                 => shape.GetType().Name,
    };

    // ── Ruler annotations (docs/design/layout-view.md §9B.6) ──────────────────────────────────────
    //
    // A THIRD top-level context beside shapes and instances, for the same reason instances got the
    // second one: a ruler has none of the shape concepts (no Layer, no Net, no vertex list, no
    // flatten tolerance) and lives in its own selection channel. Unlike the instance context, ruler
    // editing IS full multi-selection (R-rul-11a) — the whole point of the section is "draw ten
    // rulers, decide the text is too small, select all ten, type one number."

    [ObservableProperty] private bool _isRulerContext;

    /// <summary>Layer and Net are shape concepts a ruler does not have — see <see cref="ShowLayer"/>
    /// and <see cref="ShowNet"/>. Mirrors <c>OnIsInstanceContextChanged</c>, which exists for exactly
    /// the same reason: a computed visibility flag has to be re-raised when what it reads changes.</summary>
    partial void OnIsRulerContextChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowLayer));
        OnPropertyChanged(nameof(ShowNet));
        OnPropertyChanged(nameof(ShowLocked));
    }

    [ObservableProperty] private string _rulerX1Text = "";
    [ObservableProperty] private string? _rulerX1Error;
    public bool HasRulerX1Error => RulerX1Error is not null;

    [ObservableProperty] private string _rulerY1Text = "";
    [ObservableProperty] private string? _rulerY1Error;
    public bool HasRulerY1Error => RulerY1Error is not null;

    [ObservableProperty] private string _rulerX2Text = "";
    [ObservableProperty] private string? _rulerX2Error;
    public bool HasRulerX2Error => RulerX2Error is not null;

    [ObservableProperty] private string _rulerY2Text = "";
    [ObservableProperty] private string? _rulerY2Error;
    public bool HasRulerY2Error => RulerY2Error is not null;

    /// <summary>Tri-state, like every other combo here: null means the selection's modes DIFFER.</summary>
    [ObservableProperty] private RulerSizeMode? _rulerSizeModeValue;

    /// <summary><b>ONE size field, whose label and unit follow the mode</b> (R-rul-3). Two fields with
    /// one of them always inert is the trap this avoids; the two backing values are stored separately
    /// on the model, so switching modes and switching back does not destroy the other one's
    /// setting.</summary>
    [ObservableProperty] private string _rulerSizeText = "";
    [ObservableProperty] private string? _rulerSizeError;
    public bool HasRulerSizeError => RulerSizeError is not null;

    /// <summary>"Text size (pt)" in Fixed, "Text height (<unit>)" in Scaled — the caption IS how the
    /// one field states which quantity it currently means.</summary>
    [ObservableProperty] private string _rulerSizeCaption = "Text size";

    /// <summary>
    /// R-rul-3a: <b>a multi-selection whose size MODES differ disables the size field rather than
    /// guessing.</b> The one field means points in <c>Fixed</c> and a world length in <c>Scaled</c>;
    /// with a mixed selection there is no honest unit to label it with, and writing "11" into it would
    /// put 11 pt into seven rulers and 11 µm into three. Setting the mode is itself a multi-edit, so
    /// the fix is one click and the field lights up.
    /// </summary>
    [ObservableProperty] private bool _isRulerSizeEnabled = true;

    /// <summary>R13a: the stated reason the size field is disabled, never a silently inert control.</summary>
    [ObservableProperty] private string? _rulerSizeDisabledReason;

    [ObservableProperty] private LabelFontStyle? _rulerStyleValue;

    [ObservableProperty] private string _rulerCaptionText = "";

    /// <summary>Tri-state (null = differs across the selection) — the Delta-x/Delta-y toggle.</summary>
    [ObservableProperty] private bool? _rulerShowComponentsValue;

    /// <summary>
    /// The hand-placed readout position (§9B.12). <b>Blank means the dynamic position</b> — the one
    /// the renderer computes from the midpoint — exactly as a blank <see cref="RulerDecimalsText"/>
    /// means the display unit's own default, and the watermark says so rather than leaving an empty
    /// box to be read as "unknown".
    /// </summary>
    [ObservableProperty] private string _rulerTextXText = "";
    [ObservableProperty] private string? _rulerTextXError;
    public bool HasRulerTextXError => RulerTextXError is not null;

    [ObservableProperty] private string _rulerTextYText = "";
    [ObservableProperty] private string? _rulerTextYError;
    public bool HasRulerTextYError => RulerTextYError is not null;

    /// <summary>Tri-state combos: null means the selection's anchors DIFFER.</summary>
    [ObservableProperty] private LabelHAlign? _rulerTextHAlignValue;
    [ObservableProperty] private LabelVAlign? _rulerTextVAlignValue;

    /// <summary>R13a: the Reset button is present whether or not it can do anything, and states its
    /// reason when it cannot — never a silently inert control.</summary>
    [ObservableProperty] private bool _canResetRulerLabelPosition;
    [ObservableProperty] private string? _resetRulerLabelPositionReason;

    /// <summary>Puts every selected ruler's readout back to its default (dynamic) position, as one
    /// undo entry. The SAME call the right-click "Reset Ruler Label Position" makes, so the two
    /// surfaces cannot drift apart.</summary>
    [RelayCommand]
    public void ResetRulerLabelPosition()
    {
        if (DragBlocksEdits() || _vm is null) return;
        _vm.ResetSelectedRulerLabelPositions();
        RefreshFromVm();
    }

    /// <summary>R-rul-5: the measured distance is shown and is NEVER editable. A ruler whose number
    /// can be typed over is not a measurement, and in a design review it is worse than no ruler at
    /// all. The caption is the free text; the number is computed.
    ///
    /// <para><b>Rendered as a SELECTABLE text element</b>, not an editable field — the value is there
    /// to be read and copied into a review note, and a control that accepts a caret but discards what
    /// is typed is worse than one that plainly cannot be typed into.</para></summary>
    [ObservableProperty] private string _rulerDistanceText = "";

    /// <summary>The measured components, shown alongside the distance and read-only for the same
    /// reason. <b>Independent of <see cref="RulerShowComponentsValue"/></b>: that toggle decides what
    /// the CANVAS draws, and the inspector is where a user goes to read the numbers whether or not
    /// they want them painted over the artwork.</summary>
    [ObservableProperty] private string _rulerDeltaXText = "";
    [ObservableProperty] private string _rulerDeltaYText = "";

    /// <summary>
    /// The readout's decimal places — one field governing the distance AND the components, since a
    /// ruler stating one measurement at three precisions is stating it three ways.
    ///
    /// <para>Blank means "this display unit's own default" (<see cref="RulerDecimalsPlaceholder"/>
    /// shows what that resolves to), which is what keeps §1.3's "changing the display unit is free"
    /// true — a document switched mm to mil re-renders at mil's precision with nothing stored
    /// changing. Blank ALSO means "they differ" across a multi-selection, exactly as every other
    /// field in this panel does.</para>
    /// </summary>
    [ObservableProperty] private string _rulerDecimalsText = "";
    [ObservableProperty] private string? _rulerDecimalsError;
    public bool HasRulerDecimalsError => RulerDecimalsError is not null;

    /// <summary>What a BLANK decimals field resolves to — always the unit default, never some
    /// selected ruler's own override, mirroring <see cref="FlattenTolPlaceholder"/>'s own rule.
    /// <b>The bare digit</b>, because it is the watermark of a field only wide enough for one; the
    /// sentence explaining it lives in <see cref="RulerDecimalsHint"/>.</summary>
    [ObservableProperty] private string _rulerDecimalsPlaceholder = "";

    /// <summary>The decimals field's tooltip, naming the current unit's own default — the same number
    /// the watermark shows, in a place with room to say what it means.</summary>
    [ObservableProperty] private string _rulerDecimalsHint = "";

    /// <summary>How the readout's numbers are spelled. Tri-state (null = they differ), like every
    /// other combo here. General trims trailing zeros; Fixed keeps them, which is the reason to pick
    /// it — a column of rulers that lines up.</summary>
    [ObservableProperty] private LayoutUnits.LayoutNumberFormat? _rulerNumberFormatValue;

    partial void OnRulerNumberFormatValueChanged(
        LayoutUnits.LayoutNumberFormat? oldValue, LayoutUnits.LayoutNumberFormat? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        if (DragBlocksEdits()) return;
        _vm.ApplyToEachRuler<LayoutUnits.LayoutNumberFormat>(
            "Ruler Number Format", r => r.NumberFormat, (r, v) => r.NumberFormat = v, newValue.Value);
        RefreshFromVm();
    }

    private const string RulerMixedModeReason = "Set every selected ruler to the same size mode first.";

    partial void OnRulerSizeModeValueChanged(RulerSizeMode? oldValue, RulerSizeMode? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        if (DragBlocksEdits()) return;
        _vm.ApplyToEachRuler<RulerSizeMode>("Ruler Size Mode", r => r.SizeMode, (r, v) => r.SizeMode = v, newValue.Value);
        RefreshFromVm();
    }

    partial void OnRulerStyleValueChanged(LabelFontStyle? oldValue, LabelFontStyle? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        if (DragBlocksEdits()) return;
        _vm.ApplyToEachRuler<LabelFontStyle>("Ruler Style", r => r.Style, (r, v) => r.Style = v, newValue.Value);
        RefreshFromVm();
    }

    partial void OnRulerShowComponentsValueChanged(bool? oldValue, bool? newValue)
    {
        if (_isRefreshing || newValue is null || oldValue == newValue || _vm is null) return;
        if (DragBlocksEdits()) return;
        _vm.ApplyToEachRuler<bool>("Ruler Components", r => r.ShowComponents, (r, v) => r.ShowComponents = v, newValue.Value);
        RefreshFromVm();
    }

    public void CommitRulerCaptionText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;
        string? caption = string.IsNullOrWhiteSpace(text) ? null : text;
        _vm.ApplyToEachRuler<string?>("Ruler Caption", r => r.Caption, (r, v) => r.Caption = v, caption);
        RefreshFromVm();
    }

    /// <summary>Blank clears the override back to the unit default — the only way to GET back to it,
    /// and the reason the underlying field is a nullable int rather than a number that can only ever
    /// be set.</summary>
    public void CommitRulerDecimalsText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;

        if (string.IsNullOrWhiteSpace(text))
        {
            RulerDecimalsError = null;
            _vm.ApplyToEachRuler<int?>("Ruler Decimals", r => r.Decimals, (r, v) => r.Decimals = v, null);
            RefreshFromVm();
            return;
        }

        if (!int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
                          System.Globalization.CultureInfo.InvariantCulture, out int d))
        { RulerDecimalsError = "Invalid value"; return; }
        if (d < 0 || d > RulerAnnotation.MaxDecimals)
        { RulerDecimalsError = $"Decimals must be between 0 and {RulerAnnotation.MaxDecimals}"; return; }

        RulerDecimalsError = null;
        _vm.ApplyToEachRuler<int?>("Ruler Decimals", r => r.Decimals, (r, v) => r.Decimals = v, d);
        RefreshFromVm();
    }

    public void CommitRulerSizeText(string text)
    {
        if (DragBlocksEdits() || _vm is null) return;

        // R-rul-3a again, defensively: never write a number into a mixed-mode selection even if a
        // stale commit somehow reaches here with the field disabled.
        if (RulerSizeModeValue is not { } mode)
        { RulerSizeError = RulerMixedModeReason; return; }

        if (mode == RulerSizeMode.Fixed)
        {
            if (!NumericText.TryParseDouble(text, out double pt))
            { RulerSizeError = "Invalid value"; return; }
            if (pt <= 0) { RulerSizeError = "Text size must be greater than 0"; return; }
            RulerSizeError = null;
            _vm.ApplyToEachRuler<double>("Ruler Text Size", r => r.TextSizePt, (r, v) => r.TextSizePt = v, pt);
        }
        else
        {
            if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out long h))
            { RulerSizeError = "Invalid value"; return; }
            if (h <= 0) { RulerSizeError = "Text height must be greater than 0"; return; }
            RulerSizeError = null;
            _vm.ApplyToEachRuler<long>("Ruler Text Height", r => r.TextHeightDbu, (r, v) => r.TextHeightDbu = v, h);
        }
        RefreshFromVm();
    }

    /// <summary>
    /// The readout position field (§9B.12). <b>Blank clears it</b>, which is the same "Reset" the
    /// button beside it performs — a field whose emptiness is meaningful has to accept being emptied,
    /// or the button becomes the only way back and the field lies about what it holds.
    ///
    /// <para>X and Y are one decision on the model (<see cref="RulerAnnotation.HasTextPosition"/>
    /// needs both), so typing into ONE of them while the other is blank seeds the other from the
    /// position the ruler is currently drawing at — otherwise the entry silently does nothing.</para>
    /// </summary>
    public void CommitRulerTextPosition(string text, bool isY)
    {
        if (DragBlocksEdits() || _vm is null) return;

        void SetError(string? e) { if (isY) RulerTextYError = e; else RulerTextXError = e; }

        if (string.IsNullOrWhiteSpace(text))
        {
            SetError(null);
            _vm.ResetSelectedRulerLabelPositions();
            RefreshFromVm();
            return;
        }

        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out long v))
        { SetError("Invalid value"); return; }
        SetError(null);

        // The editor VM owns the seeding of the OTHER coordinate — see
        // SetSelectedRulerTextCoordinate, which measures it through the renderer.
        _vm.SetSelectedRulerTextCoordinate(isY, v);
        RefreshFromVm();
    }

    partial void OnRulerTextHAlignValueChanged(LabelHAlign? oldValue, LabelHAlign? newValue)
    {
        if (_isRefreshing || _vm is null || newValue is null || DragBlocksEdits()) return;
        _vm.ApplyToEachRuler<LabelHAlign?>(
            "Ruler Label Anchor", r => r.TextHAlign, (r, v) => r.TextHAlign = v, newValue.Value);
    }

    partial void OnRulerTextVAlignValueChanged(LabelVAlign? oldValue, LabelVAlign? newValue)
    {
        if (_isRefreshing || _vm is null || newValue is null || DragBlocksEdits()) return;
        _vm.ApplyToEachRuler<LabelVAlign?>(
            "Ruler Label Anchor", r => r.TextVAlign, (r, v) => r.TextVAlign = v, newValue.Value);
    }

    private void CommitRulerEndpoint(string text, bool first, bool isY)
    {
        if (DragBlocksEdits() || _vm is null) return;

        void SetError(string? e)
        {
            if (first && !isY) RulerX1Error = e;
            else if (first) RulerY1Error = e;
            else if (!isY) RulerX2Error = e;
            else RulerY2Error = e;
        }

        if (!LayoutUnits.TryParse(text, _vm.DisplayUnit, _vm.Model.DbuPerMicron, out long v))
        { SetError("Invalid value"); return; }
        SetError(null);

        string desc = $"Ruler {(first ? "Start" : "End")} {(isY ? "Y" : "X")}";
        if (first && !isY)      _vm.ApplyToEachRuler<long>(desc, r => r.X1, (r, nv) => r.X1 = nv, v);
        else if (first)         _vm.ApplyToEachRuler<long>(desc, r => r.Y1, (r, nv) => r.Y1 = nv, v);
        else if (!isY)          _vm.ApplyToEachRuler<long>(desc, r => r.X2, (r, nv) => r.X2 = nv, v);
        else                    _vm.ApplyToEachRuler<long>(desc, r => r.Y2, (r, nv) => r.Y2 = nv, v);
        RefreshFromVm();
    }

    private void RefreshRulerContext()
    {
        var rulers = _vm!.EffectiveSelectedRulers();
        if (rulers.Count == 0) { SetEmpty("Select a shape, an instance or a ruler to inspect."); return; }

        _isRefreshing = true;
        IsEmptyState = false;
        IsInstanceContext = false;
        IsMixedContext = false;
        IsRulerContext = true;
        ShowRoundedRect = ShowCircle = ShowVia = ShowPath = ShowLabel = ShowFlattenTol = ShowRectSize
            = ShowVertexList = ShowBitmap = ShowPortDirection = ShowPortReturn = false;
        ShowPCellParameterList = false;
        PCellParamRows = null; _pcellParamGeneratedCellDir = null;
        IsEditingEnabled = !DragBlocksEdits();

        SelectionSummaryText = rulers.Count == 1 ? "Ruler" : $"{rulers.Count} rulers selected";

        SetTextIfNotFocused("RulerX1", FormatSharedDbu(rulers.Select(r => (long?)r.X1)), () => RulerX1Text, v => RulerX1Text = v);
        SetTextIfNotFocused("RulerY1", FormatSharedDbu(rulers.Select(r => (long?)r.Y1)), () => RulerY1Text, v => RulerY1Text = v);
        SetTextIfNotFocused("RulerX2", FormatSharedDbu(rulers.Select(r => (long?)r.X2)), () => RulerX2Text, v => RulerX2Text = v);
        SetTextIfNotFocused("RulerY2", FormatSharedDbu(rulers.Select(r => (long?)r.Y2)), () => RulerY2Text, v => RulerY2Text = v);

        var modes = rulers.Select(r => r.SizeMode).Distinct().ToList();
        RulerSizeModeValue = modes.Count == 1 ? modes[0] : null;

        string unitSuffix = LayoutUnits.Suffix(_vm.DisplayUnit);
        if (RulerSizeModeValue is RulerSizeMode.Fixed)
        {
            IsRulerSizeEnabled = true;
            RulerSizeDisabledReason = null;
            RulerSizeCaption = "Text size (pt)";
            var pts = rulers.Select(r => r.TextSizePt).Distinct().ToList();
            SetTextIfNotFocused("RulerSize",
                pts.Count == 1 ? pts[0].ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : "",
                () => RulerSizeText, v => RulerSizeText = v);
        }
        else if (RulerSizeModeValue is RulerSizeMode.Scaled)
        {
            IsRulerSizeEnabled = true;
            RulerSizeDisabledReason = null;
            RulerSizeCaption = $"Text height ({unitSuffix})";
            SetTextIfNotFocused("RulerSize", FormatSharedDbu(rulers.Select(r => (long?)r.TextHeightDbu)),
                () => RulerSizeText, v => RulerSizeText = v);
        }
        else
        {
            // R-rul-3a: mixed modes — disabled, with the reason, and blank rather than a number in
            // whichever unit happened to come first.
            IsRulerSizeEnabled = false;
            RulerSizeDisabledReason = RulerMixedModeReason;
            RulerSizeCaption = "Text size";
            SetTextIfNotFocused("RulerSize", "", () => RulerSizeText, v => RulerSizeText = v);
        }

        var styles = rulers.Select(r => r.Style).Distinct().ToList();
        RulerStyleValue = styles.Count == 1 ? styles[0] : null;

        var captions = rulers.Select(r => r.Caption ?? "").Distinct().ToList();
        SetTextIfNotFocused("RulerCaption", captions.Count == 1 ? captions[0] : "",
            () => RulerCaptionText, v => RulerCaptionText = v);

        var deltas = rulers.Select(r => r.ShowComponents).Distinct().ToList();
        RulerShowComponentsValue = deltas.Count == 1 ? deltas[0] : null;

        // §9B.12: blank IS the dynamic position, and the watermark says so — a ruler whose label has
        // never been moved shows an empty pair of boxes with "auto" behind them, not a coordinate the
        // user would then think is stored.
        SetTextIfNotFocused("RulerTextX", FormatSharedDbu(rulers.Select(r => r.TextX)),
            () => RulerTextXText, v => RulerTextXText = v);
        SetTextIfNotFocused("RulerTextY", FormatSharedDbu(rulers.Select(r => r.TextY)),
            () => RulerTextYText, v => RulerTextYText = v);

        var hAligns = rulers.Select(r => r.EffectiveTextHAlign).Distinct().ToList();
        RulerTextHAlignValue = hAligns.Count == 1 ? hAligns[0] : null;
        var vAligns = rulers.Select(r => r.EffectiveTextVAlign).Distinct().ToList();
        RulerTextVAlignValue = vAligns.Count == 1 ? vAligns[0] : null;

        var resetAvail = _vm.ResetRulerLabelPositionAvailability;
        CanResetRulerLabelPosition = resetAvail.CanExecute;
        ResetRulerLabelPositionReason = resetAvail.DisabledReason;

        // R-rul-5/R-rul-6: computed, read-only, formatted in the document's own display unit and at
        // the ruler's own precision — the SAME LayoutUnits.Format the canvas readout goes through, so
        // the panel and the artwork can never disagree about the number.
        var decimalsSet = rulers.Select(r => r.Decimals).Distinct().ToList();
        SetTextIfNotFocused("RulerDecimals",
            decimalsSet.Count == 1 && decimalsSet[0] is { } dv
                ? dv.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "",
            () => RulerDecimalsText, v => RulerDecimalsText = v);
        int unitDefault = RulerAnnotation.DefaultDecimalsFor(_vm.DisplayUnit);
        RulerDecimalsPlaceholder = unitDefault.ToString(System.Globalization.CultureInfo.InvariantCulture);
        RulerDecimalsHint =
            "Decimal places in the readout — the distance and the components together. "
            + $"Leave blank to follow the display unit's own default ({unitDefault} for {unitSuffix}).";

        string Measure(System.Func<RulerAnnotation, long> pick)
        {
            var texts = rulers
                .Select(r => r.FormatLength(pick(r), _vm.DisplayUnit, _vm.Model.DbuPerMicron))
                .Distinct().ToList();
            return texts.Count == 1 ? $"{texts[0]} {unitSuffix}" : "(multiple)";
        }

        var formats = rulers.Select(r => r.NumberFormat).Distinct().ToList();
        RulerNumberFormatValue = formats.Count == 1 ? formats[0] : null;

        RulerDistanceText = Measure(r => r.DistanceDbu);
        RulerDeltaXText   = Measure(r => System.Math.Abs(r.X2 - r.X1));
        RulerDeltaYText   = Measure(r => System.Math.Abs(r.Y2 - r.Y1));

        _isRefreshing = false;
    }

    // ── Command dispatch helper ────────────────────────────────────────────────

    private void CommitLayer(LayerKey key)
    {
        if (DragBlocksEdits()) return;
        _vm?.MoveShapesToLayer(_vm.SelectedIndices.Where(i => i >= 0 && i < _vm.Model.Shapes.Count).ToList(), key);
    }

    /// <summary>Folds one <see cref="SetShapeFieldCommand{T}"/> per applicable, actually-changing
    /// shape into a single <see cref="CompositeCommand"/> chain — one undo entry for the whole
    /// multi-selection edit, per the brief's §7 requirement.</summary>
    private void ApplyToEach<T>(string description, System.Func<LayoutShape, T> getter,
        System.Action<LayoutShape, T> setter, T newValue, System.Func<LayoutShape, bool>? filter = null)
    {
        if (_vm is null || _selected.Count == 0) return;

        IUiCommand? combined = null;
        foreach (var shape in _selected)
        {
            if (filter is not null && !filter(shape)) continue;
            var old = getter(shape);
            if (Equals(old, newValue)) continue;

            var captured = shape;
            IUiCommand cmd = new SetShapeFieldCommand<T>(_vm.Model, description, old, newValue, v => setter(captured, v));
            combined = combined is null ? cmd : new CompositeCommand(combined, cmd);
        }

        if (combined is not null) _vm.Execute(combined);
    }
}

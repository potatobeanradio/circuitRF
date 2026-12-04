using Dock.Model.Mvvm.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.ViewModels.Dock;

/// <summary>
/// Dock Tool for the Properties region.
/// Hosts five mutually-exclusive contexts: schematic component editor, symbol primitive
/// inspector, cell properties, data display plot inspector, and the layout shape-selection
/// properties panel (L1c). The <see cref="HeaderText"/> observable reflects which context is active.
/// </summary>
public partial class PropertiesTool : Tool
{
    [ObservableProperty]
    private ParameterEditorViewModel _editorVm = new();

    [ObservableProperty]
    private SymbolPrimitiveInspectorViewModel _symbolInspectorVm = new();

    [ObservableProperty]
    private LayoutShapePropertiesViewModel _layoutInspectorVm = new();

    /// <summary>Pictures placed in the active schematic, while they are the whole selection.</summary>
    public SchematicPictureInspectorViewModel PictureInspectorVm { get; } = new();

    /// <summary>A free text placed in the active schematic, while it is the whole selection.</summary>
    public SchematicTextInspectorViewModel TextInspectorVm { get; } = new();

    /// <summary>A free line, rectangle or circle in the active schematic, while it is the whole selection.</summary>
    public SchematicShapeInspectorViewModel ShapeInspectorVm { get; } = new();

    /// <summary>The schematic's "select something" line: nothing the panel can show is selected.</summary>
    public bool ShowSchematicPlaceholder =>
        EditorVm.IsEmptyState && !PictureInspectorVm.IsActive && !TextInspectorVm.IsActive && !ShapeInspectorVm.IsActive;

    /// <summary>wbond.md §6.9 — everything about one selected bond wire, incl. its coordinates.</summary>
    [ObservableProperty]
    private CircuitRF.Ui.WBond.WBondWirePropertiesViewModel _wireInspectorVm = new();

    /// <summary>True when a layout editor document is active; the Properties pane shows the
    /// layout shape properties panel rather than the schematic parameter editor.</summary>
    [ObservableProperty]
    private bool _isLayoutActive;

    /// <summary>
    /// True when a symbol editor document is active; the Properties pane shows the
    /// symbol primitive inspector rather than the schematic parameter editor.
    /// </summary>
    [ObservableProperty]
    private bool _isSymbolEditorActive;

    /// <summary>True when a cell parameter editor document is active.</summary>
    [ObservableProperty]
    private bool _isCellActive;

    /// <summary>True when a data display document is active and a single plot is selected.</summary>
    [ObservableProperty]
    private bool _isDataDisplayActive;

    /// <summary>True when a Known-File leaf or OtherFile node is selected in the project tree.</summary>
    [ObservableProperty]
    private bool _isFileInfoActive;

    /// <summary>True when a single bond wire is selected in a wBond editor (wbond.md §6.9).</summary>
    [ObservableProperty]
    private bool _isWireActive;

    /// <summary>True when a <c>.crail</c> is selected in the project tree (railrf.md §11.4).</summary>
    [ObservableProperty]
    private bool _isRailActive;

    /// <summary>3D editor round 1 — a <c>.c3d</c> editor is active: its selection's fields (the same view model the editor
    /// fills) are shown here, as a layout's are, rather than in a panel of the editor's own.</summary>
    [ObservableProperty]
    private bool _isC3dActive;

    /// <summary>The active 3D view's Properties view model, or null.</summary>
    [ObservableProperty]
    private CircuitRF.Ui.ThreeD.C3dPropertiesViewModel? _c3dInspectorVm;

    /// <summary>The summary panel for the selected <c>.crail</c>, or null.</summary>
    [ObservableProperty]
    private CircuitRF.Ui.RailRf.RailPropertiesPanelViewModel _railInspectorVm = new();

    /// <summary>File-info VM for the currently selected tree leaf, or null.</summary>
    [ObservableProperty]
    private FileInfoInspectorViewModel? _fileInfoVm;

    /// <summary>
    /// The cell editor VM for the active cell document, or null.
    /// Bound by PropertiesView to show compact cell properties in the inspector.
    /// </summary>
    [ObservableProperty]
    private CellParameterEditorViewModel? _cellEditorVm;

    /// <summary>
    /// The plot inspector VM for the single-selected plot in the active data display, or null.
    /// Bound by PropertiesView to show the plot inspector.
    /// </summary>
    [ObservableProperty]
    private PlotInspectorViewModel? _plotInspectorVm;

    [ObservableProperty]
    private AnnotationInspectorViewModel? _annotationInspectorVm;

    /// <summary>The active tab's control inspector (brief-ddl-5 R-ddl5-7); it shows itself only while one control is
    /// selected.</summary>
    [ObservableProperty]
    private ControlInspectorViewModel? _controlInspectorVm;

    /// <summary>The active tab's inspector for two or more selected items; it shows itself only then.</summary>
    [ObservableProperty]
    private SelectionInspectorViewModel? _selectionInspectorVm;

    partial void OnPlotInspectorVmChanged(PlotInspectorViewModel? value) =>
        OnPropertyChanged(nameof(HasSelectedPlot));

    partial void OnSelectionInspectorVmChanged(SelectionInspectorViewModel? oldValue, SelectionInspectorViewModel? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnSelectionInspectorChanged;
        if (newValue is not null) newValue.PropertyChanged += OnSelectionInspectorChanged;
        OnPropertyChanged(nameof(HasSelectedPlot));
    }

    private void OnSelectionInspectorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(SelectionInspectorViewModel.IsActive)) return;
        OnPropertyChanged(nameof(HasSelectedPlot));
        if (IsDataDisplayActive) HeaderText = DataDisplayHeader(_activeDisplayWindow);
    }

    private DisplayWindowViewModel? _activeDisplayWindow;

    /// <summary>True only once a single plot is actually selected — gates the plot-inspector
    /// portion of the "Plot" context separately from <see cref="IsDataDisplayActive"/> (which is
    /// true for the whole Data Display document, plot selected or not, so the Datasets list stays
    /// visible). Without this, the plot inspector's own chrome (Add Trace, plot-type buttons, …)
    /// would render with a null DataContext — visible but uninitialized — whenever a Data Display
    /// document is active with no plot selected.</summary>
    public bool HasSelectedPlot => PlotInspectorVm is not null && SelectionInspectorVm is not { IsActive: true };

    /// <summary>Datasets section (R-dd-4/5) shown beside the plot inspector whenever a Data
    /// Display document is active — not gated on a single plot being selected, since it is
    /// document-level state (aliases, missing/live status), not plot-level.</summary>
    [ObservableProperty]
    private DatasetsListViewModel _datasetsVm = new();

    /// <summary>
    /// Observable header text driven by the active context.
    /// "Cell" / "Component" / "Symbol" / "Plot" / "Layout" / "Properties" (fallback).
    /// Use this instead of Title — Dock Tool.Title changes are not reliably picked
    /// up by Avalonia compiled bindings (see ui-CLAUDE.md §Dock gotchas).
    /// </summary>
    [ObservableProperty]
    private string _headerText = "Properties";

    /// <summary>
    /// True when none of the specific contexts (symbol/cell/data-display/file-info/layout) is
    /// active — i.e., when the schematic parameter editor (or empty placeholder) should be shown.
    /// </summary>
    public bool IsSchematicContextActive =>
        !IsSymbolEditorActive && !IsCellActive && !IsDataDisplayActive && !IsFileInfoActive
        && !IsLayoutActive && !IsWireActive && !IsRailActive && !IsC3dActive;

    partial void OnIsSymbolEditorActiveChanged(bool value)  => OnPropertyChanged(nameof(IsSchematicContextActive));
    partial void OnIsCellActiveChanged(bool value)          => OnPropertyChanged(nameof(IsSchematicContextActive));
    partial void OnIsDataDisplayActiveChanged(bool value)   => OnPropertyChanged(nameof(IsSchematicContextActive));
    partial void OnIsFileInfoActiveChanged(bool value)      => OnPropertyChanged(nameof(IsSchematicContextActive));
    partial void OnIsWireActiveChanged(bool value) => OnPropertyChanged(nameof(IsSchematicContextActive));
    partial void OnIsRailActiveChanged(bool value) => OnPropertyChanged(nameof(IsSchematicContextActive));

    partial void OnIsLayoutActiveChanged(bool value)        => OnPropertyChanged(nameof(IsSchematicContextActive));
    partial void OnIsC3dActiveChanged(bool value)           => OnPropertyChanged(nameof(IsSchematicContextActive));

    public PropertiesTool()
    {
        Id    = "Properties";
        Title = "Properties";

        // React to schematic selection changes so the header updates within the same tab.
        EditorVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ParameterEditorViewModel.IsEmptyState)
                && !IsSymbolEditorActive && !IsCellActive && !IsDataDisplayActive)
            {
                HeaderText = SchematicHeader();
            }
            if (e.PropertyName is nameof(ParameterEditorViewModel.IsEmptyState)) OnPropertyChanged(nameof(ShowSchematicPlaceholder));
        };
        PictureInspectorVm.ActiveChanged += () =>
        {
            OnPropertyChanged(nameof(ShowSchematicPlaceholder));
            if (IsSchematicContextActive) HeaderText = SchematicHeader();
        };
        TextInspectorVm.ActiveChanged += () =>
        {
            OnPropertyChanged(nameof(ShowSchematicPlaceholder));
            if (IsSchematicContextActive) HeaderText = SchematicHeader();
        };
        ShapeInspectorVm.ActiveChanged += () =>
        {
            OnPropertyChanged(nameof(ShowSchematicPlaceholder));
            if (IsSchematicContextActive) HeaderText = SchematicHeader();
        };
    }

    // ── Context setters ───────────────────────────────────────────────────────

    /// <summary>Called by WorkspaceViewModel when the active schematic document changes.</summary>
    public void SetActiveSchematic(SchematicViewModel? vm)
    {
        IsCellActive          = false;
        IsSymbolEditorActive  = false;
        IsDataDisplayActive   = false;
        IsFileInfoActive      = false;
        IsWireActive  = false;
        IsRailActive          = false;
        IsLayoutActive        = false;
        CellEditorVm          = null;
        PlotInspectorVm       = null;
        FileInfoVm            = null;
        EditorVm.SetContext(vm);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(vm);
        TextInspectorVm.SetContext(vm);
        ShapeInspectorVm.SetContext(vm);
        WireInspectorVm.SetContext(null);
        ClearC3d();
        HeaderText = SchematicHeader();
    }

    private string SchematicHeader() =>
        PictureInspectorVm.IsActive ? "Picture" : TextInspectorVm.IsActive ? "Text" : ShapeInspectorVm.IsActive ? "Shape"
        : EditorVm.IsEmptyState ? "Properties" : "Component";

    /// <summary>Called by WorkspaceViewModel when the active symbol-editor document changes.</summary>
    public void SetActiveSymbolEditor(SymbolEditorViewModel? vm)
    {
        IsCellActive          = false;
        IsSymbolEditorActive  = vm is not null;
        IsDataDisplayActive   = false;
        IsFileInfoActive      = false;
        IsWireActive  = false;
        IsRailActive          = false;
        IsLayoutActive        = false;
        CellEditorVm          = null;
        PlotInspectorVm       = null;
        FileInfoVm            = null;
        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(vm);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        WireInspectorVm.SetContext(null);
        ClearC3d();
        HeaderText = vm is not null ? "Symbol" : "Properties";
    }

    /// <summary>Called by WorkspaceViewModel when the active cell parameter editor changes.</summary>
    public void SetActiveCell(CellParameterEditorViewModel? vm)
    {
        IsCellActive          = vm is not null;
        IsSymbolEditorActive  = false;
        IsDataDisplayActive   = false;
        IsFileInfoActive      = false;
        IsWireActive  = false;
        IsRailActive          = false;
        IsLayoutActive        = false;
        CellEditorVm          = vm;
        PlotInspectorVm       = null;
        FileInfoVm            = null;
        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        WireInspectorVm.SetContext(null);
        ClearC3d();
        HeaderText = vm is not null ? "Cell" : "Properties";
    }

    /// <summary>
    /// Called by WorkspaceViewModel when the active data display document or its plot selection
    /// changes. <paramref name="window"/> (the whole document) is what gates
    /// <see cref="IsDataDisplayActive"/> — the Datasets section (R-dd-4/5) must show regardless of
    /// whether a single plot is selected; <paramref name="vm"/> (the single-selected plot's own
    /// inspector) additionally gates the plot inspector portion. Both null clears the context and
    /// falls back to the placeholder.
    /// </summary>
    public void SetActiveDataDisplay(PlotInspectorViewModel? vm, DisplayWindowViewModel? window = null)
    {
        IsCellActive          = false;
        IsSymbolEditorActive  = false;
        IsDataDisplayActive   = window is not null;
        IsFileInfoActive      = false;
        IsWireActive  = false;
        IsRailActive          = false;
        IsLayoutActive        = false;
        CellEditorVm          = null;
        PlotInspectorVm       = vm;
        AnnotationInspectorVm = window?.DataDisplay?.AnnotationInspector;
        ControlInspectorVm    = window?.DataDisplay?.ControlInspector;
        SelectionInspectorVm  = window?.DataDisplay?.SelectionInspector;
        _activeDisplayWindow  = window;
        FileInfoVm            = null;
        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        WireInspectorVm.SetContext(null);
        ClearC3d();
        DatasetsVm.SetWindow(window);
        HeaderText = DataDisplayHeader(window);
    }

    /// <summary>"Slider" while a display control is selected (brief-ddl-5), else "Plot" — the panel says what it is
    /// editing, not what the document is.</summary>
    private string DataDisplayHeader(DisplayWindowViewModel? window)
        => window is null ? "Properties"
         : SelectionInspectorVm is { IsActive: true } ? "Selection"
         : ControlInspectorVm is { IsActive: true } c ? HeadingOf(c)
         : "Plot";

    /// <summary>What the selected control is, as the panel header names it.</summary>
    private static string HeadingOf(ControlInspectorViewModel c)
        => c.Target?.Model switch
        {
            SliderControl  => "Slider",
            KnobControl    => "Knob",
            ButtonControl  => "Button",
            ReadoutControl => "Readout",
            PanelControl   => "Panel",
            _              => "Control",
        };

    partial void OnControlInspectorVmChanged(ControlInspectorViewModel? oldValue, ControlInspectorViewModel? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnControlInspectorChanged;
        if (newValue is not null) newValue.PropertyChanged += OnControlInspectorChanged;
    }

    private void OnControlInspectorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ControlInspectorViewModel.IsActive) && IsDataDisplayActive)
            HeaderText = DataDisplayHeader(_activeDisplayWindow);
    }

    /// <summary>
    /// Called when a Known File leaf or OtherFile node is selected in the project tree.
    /// Null clears the file-info context.
    /// </summary>
    public void SetActiveFileInfo(FileInfoInspectorViewModel? vm)
    {
        IsCellActive          = false;
        IsSymbolEditorActive  = false;
        IsDataDisplayActive   = false;
        IsLayoutActive        = false;
        CellEditorVm          = null;
        PlotInspectorVm       = null;
        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        WireInspectorVm.SetContext(null);
        ClearC3d();
        IsWireActive          = false;
        IsRailActive          = false;
        IsFileInfoActive      = vm is not null;
        FileInfoVm            = vm;
        HeaderText            = vm is not null ? "File" : "Properties";
    }

    /// <summary>
    /// Shows the railRF summary for a selected <c>.crail</c>, clearing every other context
    /// (railrf.md §11.4, R-rail7-10).
    /// </summary>
    /// <remarks>
    /// <b>Mirrors <see cref="SetActiveWire"/> exactly</b>, including the ordering trap it records:
    /// the mechanical "clear them all then set mine" shape of these setters means an own-flag
    /// assignment placed FIRST is silently undone by the clears below it, so the own flag is set
    /// LAST. That is not a style preference — it is the bug this comment exists because of.
    /// </remarks>
    public void SetActiveRail(string? crailPath)
    {
        IsLayoutActive       = false;
        IsSymbolEditorActive = false;
        IsCellActive         = false;
        IsDataDisplayActive  = false;
        IsFileInfoActive     = false;
        IsWireActive         = false;

        // Set LAST — see the note above.
        IsRailActive = crailPath is { Length: > 0 };

        FileInfoVm      = null;
        CellEditorVm    = null;
        PlotInspectorVm = null;

        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        WireInspectorVm.SetContext(null);
        ClearC3d();

        RailInspectorVm.SetContext(crailPath);

        HeaderText = IsRailActive ? "railRF" : "Properties";
    }

    /// <summary>Called by WorkspaceViewModel when the active layout editor document changes.</summary>
    public void SetActiveLayout(LayoutEditorViewModel? vm)
    {
        IsCellActive          = false;
        IsSymbolEditorActive  = false;
        IsDataDisplayActive   = false;
        IsFileInfoActive      = false;
        IsWireActive  = false;
        IsRailActive          = false;
        IsLayoutActive        = vm is not null;
        CellEditorVm          = null;
        PlotInspectorVm       = null;
        FileInfoVm            = null;
        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(vm);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        WireInspectorVm.SetContext(null);
        ClearC3d();
        HeaderText = vm is not null ? "Layout" : "Properties";
    }
}

public partial class PropertiesTool
{
    /// <summary>
    /// Shows the bond-wire inspector (wbond.md §6.9), clearing every other context.
    ///
    /// <para>Mirrors <see cref="SetActiveLayout"/> exactly. A wBond document has BOTH a wire context
    /// and a layout context available, and they are mutually exclusive here on purpose: the panel
    /// follows whichever the user last selected in, and showing both at once would leave two
    /// coordinate lists on screen with no way to tell which one an edit lands in.</para>
    /// </summary>
    public void SetActiveWire(CircuitRF.Ui.WBond.WBondViewModel? vm)
    {
        IsLayoutActive = false;
        IsSymbolEditorActive = false;
        IsCellActive = false;
        IsDataDisplayActive = false;
        IsFileInfoActive = false;

        // Set LAST, after every other flag is cleared — the mechanical "clear them all then set mine"
        // shape of these setters means an own-flag assignment placed first is silently undone.
        IsRailActive = false;

        IsWireActive = vm is not null;

        FileInfoVm = null;
        CellEditorVm = null;
        PlotInspectorVm = null;

        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        ClearC3d();

        WireInspectorVm.SetContext(vm);

        HeaderText = vm is not null ? "Wire" : "Properties";
    }

    /// <summary>
    /// 3D editor round 1 — shows the active <c>.c3d</c> editor's selection, clearing every other context. Mirrors
    /// <see cref="SetActiveWire"/>, own flag set LAST for the reason recorded on <see cref="SetActiveRail"/>.
    /// </summary>
    public void SetActiveC3d(CircuitRF.Ui.ThreeD.C3dEditorViewModel? vm)
    {
        IsLayoutActive       = false;
        IsSymbolEditorActive = false;
        IsCellActive         = false;
        IsDataDisplayActive  = false;
        IsFileInfoActive     = false;
        IsWireActive         = false;
        IsRailActive         = false;

        FileInfoVm      = null;
        CellEditorVm    = null;
        PlotInspectorVm = null;

        EditorVm.SetContext(null);
        SymbolInspectorVm.SetContext(null);
        LayoutInspectorVm.SetContext(null);
        PictureInspectorVm.SetContext(null);
        TextInspectorVm.SetContext(null);
        ShapeInspectorVm.SetContext(null);
        WireInspectorVm.SetContext(null);

        C3dInspectorVm = vm?.Properties;
        IsC3dActive    = vm is not null;
        vm?.Properties.Reload();

        HeaderText = vm is not null ? "3D View" : "Properties";
    }

    private void ClearC3d()
    {
        IsC3dActive    = false;
        C3dInspectorVm = null;
    }
}

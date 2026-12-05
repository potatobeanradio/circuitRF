// ================================================================
//  PlotInspectorViewModel.cs  —  ViewModel for the Plot Properties panel
// ================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RfCore;
using RfCore.Data;
using RfCore.Loadpull;
using CircuitRF.Ui.DataDisplay;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

public partial class PlotInspectorViewModel : ViewModelBase
{
    // ---- Design-time instance (AXAML previewer) -------------------------
    //
    //  Usage in PlotInspectorView.axaml:
    //    <Design.DataContext>
    //        <x:Static Member="vm:PlotInspectorViewModel.DesignInstance"/>
    //    </Design.DataContext>
    //
    //  Two dummy traces give the previewer enough data to render traceCards.

    private static readonly Lazy<PlotInspectorViewModel> _designInstance =
        new(CreateDesignInstance);
    public static PlotInspectorViewModel DesignInstance => _designInstance.Value;

    private static PlotInspectorViewModel CreateDesignInstance()
    {
        // Build two dummy SNPs and traces so the previewer renders traceCards.
        // Signal pickers are empty (no library), but row layout is fully visible.
        var snp1 = new SNP(new[] { 1e9, 2e9, 3e9 }, 2, MatrixType.S, MatrixFormat.MA);
        var snp2 = new SNP(new[] { 1e9, 2e9, 3e9 }, 2, MatrixType.S, MatrixFormat.MA);
        snp1.FilePath = "design_dummy1.s2p";
        snp2.FilePath = "design_dummy2.s2p";

        // for testing Rect
        var plot = new Plot(PlotType.Rect, FreqUnit.GHz);
        var t1   = new Trace(snp1, MatrixType.S, 0, 0, DependentVarFormat.Db);
        var t2   = new Trace(snp2, MatrixType.S, 1, 0, DependentVarFormat.Phase)
            { UseSecondaryAxis = true };
        t1.BuildPath(PlotType.Rect, FreqUnit.GHz);
        t2.BuildPath(PlotType.Rect, FreqUnit.GHz);
        plot.Traces.Add(t1);
        plot.Traces.Add(t2);

        // for testing Table
        // var plot = new Plot(PlotType.Table, FreqUnit.GHz);
        // var t1   = new Trace(snp1, MatrixType.S, 0, 0, DependentVarFormat.Complex);
        // var t2   = new Trace(snp2, MatrixType.S, 1, 0, DependentVarFormat.Phase)
        //     { UseSecondaryAxis = false };
        // t1.BuildPath(PlotType.Table, FreqUnit.GHz);
        // t2.BuildPath(PlotType.Table, FreqUnit.GHz);
        // plot.Traces.Add(t1);
        // plot.Traces.Add(t2);



        return new PlotInspectorViewModel(plot, () => {}, library: null);
    }

    private readonly Plot                _plot;
    private Action                       _closeAction;
    private readonly DataSourceLibraryViewModel? _library;
    private bool                         _harmonicWarned;

    public event EventHandler? PlotNeedsRedraw;
    public event EventHandler? PlotStructureChanged;

    /// <summary>
    /// Raises <see cref="PlotStructureChanged"/> from outside this class — used when a
    /// TraceRowViewModel commits a genuine change of which SOURCE a trace is bound to (the picker's
    /// Source selector, R-dd-2, or a drag-dropped dataset, R-dd-3). Switching quantity/matrix-type
    /// within the SAME source only needs a redraw (<c>RebuildAndNotify</c>'s own <c>PlotNeedsRedraw</c>),
    /// but switching SOURCE can change whether the plot's traces span 1 or 2+ distinct datasets —
    /// exactly the input `TraceLabeler.ComputeMinimalLabels`'s alias-qualification decision depends
    /// on — and that recompute only happens in `PlotContainerViewModel.UpdateLabelStrips`, which is
    /// wired to this event, not to `PlotNeedsRedraw`.
    /// </summary>
    public void NotifyStructureChanged() => PlotStructureChanged?.Invoke(this, EventArgs.Empty);

    // ---- Color-picker owner + suppress-flyout-dismiss seam (§3) -----------

    /// <summary>Injected by PlotControl when building the inspector flyout. Returns the main
    /// application Window so color-picker dialogs use the correct owner (not the PopupRoot).</summary>
    public Func<Window?>? GetOwnerWindow { get; set; }

    /// <summary>Raised by TraceRowViewModel before opening a color-picker dialog.</summary>
    public event EventHandler? ColorPickStarted;

    /// <summary>Raised by TraceRowViewModel after a color-picker dialog closes.</summary>
    public event EventHandler? ColorPickEnded;

    internal void RaiseColorPickStarted() => ColorPickStarted?.Invoke(this, EventArgs.Empty);
    internal void RaiseColorPickEnded()   => ColorPickEnded?.Invoke(this, EventArgs.Empty);

    // ---- Static ItemsSource lists ---------------------------------------

    public static IReadOnlyList<PlotType>    AllPlotTypes   { get; } = Enum.GetValues<PlotType>().ToList();
    public static IReadOnlyList<FreqUnit>    AllFreqUnits   { get; } =
        new[] { FreqUnit.Hz, FreqUnit.kHz, FreqUnit.MHz, FreqUnit.GHz };
    public static IReadOnlyList<MatrixType>  AllMatrixTypes { get; } = Enum.GetValues<MatrixType>().ToList();
    public static IReadOnlyList<LineType>       AllLineTypes       { get; } = Enum.GetValues<LineType>().ToList();
    public static IReadOnlyList<PrecisionFormat> AllPrecisionFormats { get; } = Enum.GetValues<PrecisionFormat>().ToList();
    public static IReadOnlyList<TableOptimum>    AllTableOptima    { get; } = Enum.GetValues<TableOptimum>().ToList();
    public static IReadOnlyList<TableReadMode>   AllTableReadModes { get; } = Enum.GetValues<TableReadMode>().ToList();

    // Marker types as glyph-bearing wrappers so the combo can display the real shapes.
    // Driven off the enum: a new MarkerType appears in the picker by existing.
    public static IReadOnlyList<MarkerTypeItem> AllMarkerTypes { get; } =
        Enum.GetValues<MarkerType>().Select(t => new MarkerTypeItem(t)).ToList();

    // Merged line-mode options: [Off, Solid, Dashed, …] for the icon-pick.
    public static IReadOnlyList<LineModeItem> LineModes { get; } =
        new LineModeItem[] { new(true, default) }
        .Concat(Enum.GetValues<LineType>().Select(t => new LineModeItem(false, t)))
        .ToArray();

    // Merged symbol-mode options: [Off, then every MarkerType] for the icon-pick.
    public static IReadOnlyList<SymbolModeItem> SymbolModes { get; } =
        new[] { new SymbolModeItem(true, default) }
        .Concat(Enum.GetValues<MarkerType>().Select(t => new SymbolModeItem(false, t)))
        .ToArray();

    /// <summary>
    /// Columns the symbol picker's popup lays its options out in. Fifteen rows in one 34 px column
    /// is a 330 px ribbon of 10 px glyphs hanging off a trace card; four columns is four rows.
    /// </summary>
    public const int SymbolPickerColumns = 4;

    // All cube transform options — every entry enabled (used for cube-bound traces).
    public static IReadOnlyList<CubeTransformItem> AllCubeTransforms { get; } =
        Trace.TransformMenuOrder.Select(t => new CubeTransformItem(t)).ToList();

    // Transform options for network/S-param traces — dB10, dB, Conj and the unwrapped phase are cube-only and disabled.
    public static IReadOnlyList<CubeTransformItem> AllTransformsForNetwork { get; } =
        Trace.TransformMenuOrder
            .Select(t => new CubeTransformItem(t,
                enabled: t is not CubeTransform.dB10 and not CubeTransform.dB and not CubeTransform.Conj
                          and not CubeTransform.PhaseUnwrapped))
            .ToList();

    public static IReadOnlyList<ColorItem> ColorItems { get; } = BuildColorItems();

    private static IReadOnlyList<ColorItem> BuildColorItems()
    {
        var names = new Dictionary<int, string>
        {
            {  0, "Black"  }, {  1, "Blue"   }, {  2, "Brown"  }, {  3, "Clear" },
            {  4, "Cyan"   }, {  5, "Gray"   }, {  6, "Green"  }, {  7, "Indigo"},
            {  8, "Mint"   }, {  9, "Orange" }, { 10, "Pink"   }, { 11, "Purple"},
            { 12, "Red"    }, { 13, "Teal"   }, { 14, "White"  }, { 15, "Yellow"},
            { 16, "Accent" }
        };
        var items = TraceProperties.ColorLUT
            .OrderBy(kv => kv.Key)
            .Select(kv => new ColorItem(kv.Key, kv.Value, names.GetValueOrDefault(kv.Key, kv.Key.ToString())))
            .ToList();
        // The swatches paint the colour the canvas draws, which differs between light and dark.
        if (Avalonia.Application.Current is { } app)
            app.ActualThemeVariantChanged += (_, _) => items.ForEach(i => i.ThemeChanged());
        return items;
    }

    // ---- Library access (for TraceRowViewModel) -------------------------

    /// <summary>The document datasource library (null in design mode).</summary>
    public DataSourceLibraryViewModel? Library => _library;

    /// <summary>Live collection of loaded data-source entries, forwarded to each trace row.</summary>
    public ObservableCollection<DataSourceEntryViewModel> LibraryEntries =>
        _library?.Entries ?? _emptyEntries;

    private static readonly ObservableCollection<DataSourceEntryViewModel> _emptyEntries = new();

    // ---- Plot-level properties ------------------------------------------

    [ObservableProperty]
    private PlotType _plotType;

    partial void OnPlotTypeChanged(PlotType value)
    {
        var oldType = _plot.PlotType;
        var oldVms  = Traces.ToList();

        // Leaving Table: Plot.SetPlotType narrows the deletion to what genuinely cannot exist
        // elsewhere (summary columns, scalar cubes — brief-dd-plot-type-integrity.md §1); everything
        // else survives and is remapped. Mirrors RemoveTrace's own cleanup for whatever didn't
        // survive — RebuildTraces() below discards every VM wrapper regardless (as it always has for
        // any plot-type change), but only a trace actually gone from _plot.Traces needs unsubscribing.
        _plot.SetPlotType(value);
        if (oldType == PlotType.Table && value != PlotType.Table && oldVms.Count > 0)
        {
            var surviving = new HashSet<Trace>(_plot.Traces);
            foreach (var vm in oldVms)
                if (!surviving.Contains(vm.Trace))
                    vm.UnsubscribeFromLibrary();
        }

        RebuildTraces();
        OnPropertyChanged(nameof(IsRectPlot));
        OnPropertyChanged(nameof(IsSmithPlot));
        OnPropertyChanged(nameof(IsPolarPlot));
        OnPropertyChanged(nameof(IsPolarDbPlot));
        OnPropertyChanged(nameof(IsTablePlot));
        OnPropertyChanged(nameof(IsSurfacePlot));
        OnPropertyChanged(nameof(HasPatternScale));
        OnPropertyChanged(nameof(HasPatternControls));
        OnPropertyChanged(nameof(ShowLegendControl));
        OnPropertyChanged(nameof(CanEditPolarDbReference));
        OnPropertyChanged(nameof(PolarAngleLabels));
        NotifySmithLook();
        RefreshPolarDbUnitOptions();
        OnPropertyChanged(nameof(PolarDbUnitSelection));
        NotifySurfaceCameraChanged();
        OnPropertyChanged(nameof(IsSummaryTable));
        OnPropertyChanged(nameof(AddLoadpullTraceLabel));
        OnPropertyChanged(nameof(IsSummaryAddMode));
        OnPropertyChanged(nameof(InspectorTitle));
        if (IsSummaryTable) RebuildSummary();
        RefreshAxesEditors();   // Smith/Polar couple the axes; a Table has no Labels or Axes section
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    [ObservableProperty]
    private FreqUnit _freqUnit;

    partial void OnFreqUnitChanged(FreqUnit value)
    {
        _plot.FreqUnits = value;
        // Rebuild cube data and axis-role labels so harmonic pin options show the new unit.
        foreach (var vm in Traces) vm.OnFreqUnitChanged();
        RebuildLimitAreaRows();   // the areas were rescaled with the window
        RebuildAndNotify();
    }

    public bool IsRectPlot  => _plot.PlotType == PlotType.Rect;
    public bool IsSmithPlot => _plot.PlotType == PlotType.Smith;
    public bool IsPolarPlot => _plot.PlotType == PlotType.Polar;
    public bool IsTablePlot => _plot.PlotType == PlotType.Table;

    /// <summary>ANT-10's 3D pattern surface. <b>Not the default pattern view</b> — the cuts are.</summary>
    public bool IsSurfacePlot => _plot.PlotType == PlotType.Surface3D;

    // ---- The dB radial mode (ANT-7 §2) ----------------------------------
    //
    //  Six plain properties over the Plot's own, in the shape TableCompression already has. Each
    //  ends in ApplyRadialChange, because every one of them moves the SCALE — and on a pattern plot
    //  the scale is what the trace's points are built from, not merely how they are framed.

    /// <summary>True when the polar radius is read in decibels — the pattern mode.</summary>
    public bool PolarRadialIsDb
    {
        get => _plot.PolarRadial == PolarRadialMode.Db;
        set
        {
            var target = value ? PolarRadialMode.Db : PolarRadialMode.Linear;
            if (_plot.PolarRadial == target) return;
            _plot.PolarRadial = target;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPolarDbPlot));
            OnPropertyChanged(nameof(HasPatternScale));
            OnPropertyChanged(nameof(HasPatternControls));
            OnPropertyChanged(nameof(CanEditPolarDbReference));
            // The picker's enable gate is a function of this mode — a dB polar plot is a PATTERN and
            // takes REAL cubes, a linear one is a locus and does not. Alone among the six radial
            // properties this one changes what may be OFFERED, so it is the only one that rebuilds.
            foreach (var vm in Traces) vm.OnPlotPatternModeChanged();
            ApplyRadialChange();
        }
    }

    /// <summary>Gates the dB sub-controls: they say nothing on a linear polar plot.</summary>
    public bool IsPolarDbPlot => IsPolarPlot && _plot.PolarRadial == PolarRadialMode.Db;

    /// <summary>True when the outer ring is the data's own peak. <b>The plot states which either
    /// way</b> — see <see cref="PolarPatternScale.ReferenceCaption"/>.</summary>
    public bool PolarDbNormalised
    {
        get => _plot.PolarDbReference == PolarDbReferenceMode.Peak;
        set
        {
            var target = value ? PolarDbReferenceMode.Peak : PolarDbReferenceMode.Absolute;
            if (_plot.PolarDbReference == target) return;
            _plot.PolarDbReference = target;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PolarDbAbsolute));
            OnPropertyChanged(nameof(CanEditPolarDbReference));
            ApplyRadialChange();
        }
    }

    /// <summary>The inverse, so the absolute-reference box can bind its own enablement.</summary>
    public bool PolarDbAbsolute => !PolarDbNormalised;

    /// <summary>
    /// <b>The outer-ring level is editable only when there IS a scale AND the scale is absolute.</b>
    /// Two gates on one control, so the control binds one property rather than the view making up
    /// the conjunction: the scale controls are greyed rather than hidden off a pattern plot (the row
    /// keeps its width — see the note in <c>PlotInspectorView.axaml</c>), and a NORMALISED plot's
    /// outer ring is the data's own peak and has no level to type.
    /// </summary>
    public bool CanEditPolarDbReference => HasPatternScale && PolarDbAbsolute;

    public double PolarDbReferenceValue
    {
        get => _plot.PolarDbReferenceValue;
        set
        {
            if (!double.IsFinite(value)) { OnPropertyChanged(); return; }
            if (Math.Abs(_plot.PolarDbReferenceValue - value) < 1e-9) return;
            _plot.PolarDbReferenceValue = value;
            OnPropertyChanged();
            ApplyRadialChange();
        }
    }

    public double PolarDbFloor
    {
        get => _plot.PolarDbFloor;
        set
        {
            if (!double.IsFinite(value)) { OnPropertyChanged(); return; }
            double clamped = Math.Clamp(value, -200.0, -1.0);
            if (Math.Abs(_plot.PolarDbFloor - clamped) < 1e-9) { if (value != clamped) OnPropertyChanged(); return; }
            _plot.PolarDbFloor = clamped;
            OnPropertyChanged();
            ApplyRadialChange();
        }
    }

    public double PolarDbRingStep
    {
        get => _plot.PolarDbRingStep;
        set
        {
            if (!double.IsFinite(value)) { OnPropertyChanged(); return; }
            double clamped = Math.Clamp(value, 0.5, 100.0);
            if (Math.Abs(_plot.PolarDbRingStep - clamped) < 1e-9) { if (value != clamped) OnPropertyChanged(); return; }
            _plot.PolarDbRingStep = clamped;
            OnPropertyChanged();
            ApplyRadialChange();
        }
    }

    public string PolarDbUnit
    {
        get => _plot.PolarDbUnit;
        set
        {
            string v = value ?? "";
            if (string.Equals(_plot.PolarDbUnit, v, StringComparison.Ordinal)) return;
            _plot.PolarDbUnit = v;
            OnPropertyChanged();
            RefreshPolarDbUnitOptions();
            OnPropertyChanged(nameof(PolarDbUnitSelection));
            ApplyRadialChange();
        }
    }

    // ---- The radial unit, as a LIST (owner request, 2026-09-11) ----------
    //
    //  It was a free text box, and a unit is not free text: it is printed around the plot as a
    //  claim about what the numbers mean, so "dbi" or "dB/sr" typed in a hurry states something
    //  false rather than failing. These are the spellings an antenna quantity is actually quoted
    //  in, plus the row that takes whatever the CUBE says.

    /// <summary>The row that means "no unit of my own — take the cube's". Empty is what the plot
    /// stores for it; a row has to say something, and a blank row in a list reads as a bug.
    ///
    /// <para><b>A dash, not a sentence</b> (owner, 2026-09-11). The combo sits at the end of a row of
    /// short unit spellings and it is sized by its widest row, so "from the data" set the width of
    /// the control — four times the width of the answer it usually shows. The dash is the
    /// conventional "nothing here" mark in a table of units, and the tooltip carries the
    /// sentence.</para></summary>
    public const string PolarDbUnitFromData = "—";

    /// <summary>The standard rows, after <see cref="PolarDbUnitFromData"/>. <c>dBi</c> and <c>dBd</c>
    /// are gains against the two conventional references, <c>dBsm</c> is a radar cross-section, and
    /// the two parenthesised ones are what <c>Trace.PatternDbUnit</c> composes for a linear cube read
    /// in decibels — a radiation intensity in W/sr and a field in V/m.</summary>
    private static readonly string[] StandardPolarDbUnits =
        ["dB", "dBi", "dBd", "dBsm", "dB(W/sr)", "dB(V/m)"];

    private List<string> _polarDbUnitOptions = [];

    /// <summary>
    /// The rows of the unit combo. <b>Open at the bottom</b>: a unit that arrived from a saved
    /// <c>.cdd</c> or from <c>circuitrf plot --db-unit</c> and is not one of the standard rows is
    /// appended, so opening the Plot Inspector on such a plot SHOWS what it is set to instead of
    /// presenting an empty combo and quietly rewriting the unit on the first click.
    /// </summary>
    public IReadOnlyList<string> PolarDbUnitOptions
    {
        get { if (_polarDbUnitOptions.Count == 0) RefreshPolarDbUnitOptions(); return _polarDbUnitOptions; }
    }

    private void RefreshPolarDbUnitOptions()
    {
        var rows = new List<string>(StandardPolarDbUnits.Length + 2) { PolarDbUnitFromData };
        rows.AddRange(StandardPolarDbUnits);
        string cur = _plot.PolarDbUnit;
        if (cur.Length > 0 && !rows.Contains(cur, StringComparer.Ordinal)) rows.Add(cur);

        if (_polarDbUnitOptions.Count == rows.Count &&
            _polarDbUnitOptions.SequenceEqual(rows, StringComparer.Ordinal)) return;
        _polarDbUnitOptions = rows;
        OnPropertyChanged(nameof(PolarDbUnitOptions));
    }

    /// <summary>What the combo is showing, which is <see cref="PolarDbUnit"/> with the empty string
    /// spelled as its own row.</summary>
    public string PolarDbUnitSelection
    {
        get => _plot.PolarDbUnit.Length == 0 ? PolarDbUnitFromData : _plot.PolarDbUnit;
        set => PolarDbUnit = (value is null || value == PolarDbUnitFromData) ? "" : value;
    }

    // ---- The 3D pattern surface (ANT-10 §3/§5) --------------------------
    //
    //  The dB controls above serve this plot too and are shown for it: a surface HAS a pattern scale
    //  by construction (its radius is dB above a floor), so the floor, the reference and the unit
    //  mean exactly what they mean on the cut. What is extra here is the VIEW — which is the whole
    //  of the new interaction, and §3 keeps it to three things: rotate, zoom, reset.

    /// <summary>The dB scale controls apply on a polar plot IN dB MODE, and on a surface always.</summary>
    public bool HasPatternScale => IsPolarDbPlot || IsSurfacePlot;

    /// <summary>
    /// <b>Whether the pattern ROW is shown at all</b>, which is a wider question than whether the
    /// dB SCALE controls inside it apply.
    ///
    /// <para><b>The row used to be gated on <see cref="HasPatternScale"/>, which made the dB-radial
    /// switch unreachable</b> (found 2026-09-11): that switch is the only way INTO dB mode, it
    /// lives in this row, and on a linear polar plot — the state every polar plot is created in —
    /// the row was hidden, so a polar plot could never be turned into a pattern plot from the GUI
    /// at all. The `.cdd` files that had pattern plots in them had been authored by the CLI. A
    /// control that enters a mode cannot be gated on already being in it.</para>
    /// </summary>
    public bool HasPatternControls => IsPolarPlot || IsSurfacePlot;

    /// <summary>The Spec lines toggle (brief-yield-8 R-ya8-3) is offered on a Rect plot where some trace draws a goal
    /// a result recorded — the only place a spec line exists.</summary>
    public bool ShowSpecLinesToggle => IsRectPlot && _plot.Traces.Any(t => t.SpecLines.Count > 0);

    /// <summary>Draw the goals' limits on this plot — <see cref="Plot.ShowSpecLines"/>, on by default.</summary>
    public bool SpecLines
    {
        get => _plot.SpecLinesOn;
        set
        {
            if (_plot.SpecLinesOn == value) return;
            _plot.ShowSpecLines = value;
            OnPropertyChanged();
            PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The Legend control is offered on every plot kind that draws one (R-dfr26-6-2).</summary>
    public bool ShowLegendControl => IsRectPlot || IsSmithPlot || IsPolarPlot;

    // The three segments of the legend button group on the Freq row — one active at a time.
    public bool IsLegendOff    => _plot.Legend == LegendPlacement.Off;
    /// <summary>"Legend On": in the plot box's corner, or dragged out of the plot onto the display — one segment for
    /// both, since a moved legend is the same legend somewhere else.</summary>
    public bool IsLegendOn     => _plot.Legend is LegendPlacement.Inside or LegendPlacement.Floating;
    public bool IsLegendBelow  => _plot.Legend == LegendPlacement.Below;

    /// <summary>Where the legend is drawn — <see cref="Plot.Legend"/>, off by default. A structure change
    /// as well as a redraw: Below makes a Smith or Polar canvas taller, as the rows under it do.</summary>
    public LegendPlacement Legend
    {
        get => _plot.Legend;
        set
        {
            if (_plot.Legend == value) return;
            _plot.Legend = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLegendOff));
            OnPropertyChanged(nameof(IsLegendOn));
            OnPropertyChanged(nameof(IsLegendBelow));
            PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
            PlotStructureChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Bearings printed around the rim — <see cref="Plot.ShowPolarAngleLabels"/>. Turning it on
    /// shrinks the disc to make room, so it goes through <see cref="ApplyRadialChange"/> like every
    /// other control that moves the framing rather than only the ink.
    /// </summary>
    public bool PolarAngleLabels
    {
        get => _plot.ShowPolarAngleLabels;
        set
        {
            if (_plot.ShowPolarAngleLabels == value) return;
            _plot.ShowPolarAngleLabels = value;
            OnPropertyChanged();
            ApplyRadialChange();
        }
    }

    // ── The Smith chart's look (SmithChartLook, docs/design/smith-chart.md §5.4a) ───────────────
    //
    //  The same settings as the chart's right-click Chart submenu, which comes through SmithLook below.
    //  ONE setter, so each change is one undo step (the display's edit recorder sees one redraw), and a
    //  new outer |Γ| re-frames as the radial controls do; rings and rulers only change the drawing.

    /// <summary>The whole look; every control below is a view of it.</summary>
    public CircuitRF.Design.Smith.SmithChartLook SmithLook
    {
        get => _plot.SmithLook;
        set
        {
            if (_plot.SmithLook == value) return;
            bool reframe = _plot.SmithLook.OuterGamma != value.OuterGamma;
            _plot.SmithLook = value;
            NotifySmithLook();
            if (reframe) ApplyRadialChange();
            else         PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The grid choices, in <see cref="CircuitRF.Design.Smith.SmithGridFamily"/>'s order.</summary>
    public IReadOnlyList<string> SmithGridNames { get; } = ["Z", "Y", "ZY"];

    public int SmithGridIndex
    {
        get => (int)SmithLook.Grid;
        set { if (value >= 0) SmithLook = SmithLook with { Grid = (CircuitRF.Design.Smith.SmithGridFamily)value }; }
    }

    private static readonly CircuitRF.Design.Smith.SmithGridDensity[] SmithDensityOrder =
    [
        CircuitRF.Design.Smith.SmithGridDensity.Auto,   CircuitRF.Design.Smith.SmithGridDensity.Coarse,
        CircuitRF.Design.Smith.SmithGridDensity.Normal, CircuitRF.Design.Smith.SmithGridDensity.Fine,
        CircuitRF.Design.Smith.SmithGridDensity.Paper,
    ];

    /// <summary>The density choices, coarsest first after Auto.</summary>
    public IReadOnlyList<string> SmithDensityNames { get; } = ["Auto", "Coarse", "Normal", "Fine", "Paper"];

    public int SmithDensityIndex
    {
        get => Array.IndexOf(SmithDensityOrder, SmithLook.Density);
        set { if (value >= 0 && value < SmithDensityOrder.Length) SmithLook = SmithLook with { Density = SmithDensityOrder[value] }; }
    }

    /// <summary>The outer |Γ| choices (<see cref="CircuitRF.Design.Smith.SmithChartLook.OuterGammaChoices"/>).</summary>
    public IReadOnlyList<string> SmithOuterNames { get; } = ["1", "2", "3.16"];

    public int SmithOuterIndex
    {
        get
        {
            var choices = CircuitRF.Design.Smith.SmithChartLook.OuterGammaChoices;
            for (int i = 0; i < choices.Count; i++) if (choices[i] == SmithLook.OuterGamma) return i;
            return -1;
        }
        set
        {
            var choices = CircuitRF.Design.Smith.SmithChartLook.OuterGammaChoices;
            if (value >= 0 && value < choices.Count) SmithLook = SmithLook with { OuterGamma = choices[value] };
        }
    }

    public bool SmithRingTowardGenerator { get => SmithLook.RingTowardGenerator; set => SmithLook = SmithLook with { RingTowardGenerator = value }; }
    public bool SmithRingTowardLoad      { get => SmithLook.RingTowardLoad;      set => SmithLook = SmithLook with { RingTowardLoad = value }; }
    public bool SmithRingAngle           { get => SmithLook.RingAngle;           set => SmithLook = SmithLook with { RingAngle = value }; }
    public bool SmithRulerVswr           { get => SmithLook.RulerVswr;           set => SmithLook = SmithLook with { RulerVswr = value }; }
    public bool SmithRulerReturnLoss     { get => SmithLook.RulerReturnLoss;     set => SmithLook = SmithLook with { RulerReturnLoss = value }; }
    public bool SmithRulerGamma          { get => SmithLook.RulerGamma;          set => SmithLook = SmithLook with { RulerGamma = value }; }
    public bool SmithRulerMismatchLoss   { get => SmithLook.RulerMismatchLoss;   set => SmithLook = SmithLook with { RulerMismatchLoss = value }; }

    private void NotifySmithLook()
    {
        foreach (var name in new[] { nameof(SmithLook), nameof(SmithGridIndex), nameof(SmithDensityIndex),
                                     nameof(SmithOuterIndex), nameof(SmithRingTowardGenerator),
                                     nameof(SmithRingTowardLoad), nameof(SmithRingAngle), nameof(SmithRulerVswr),
                                     nameof(SmithRulerReturnLoss), nameof(SmithRulerGamma),
                                     nameof(SmithRulerMismatchLoss) })
            OnPropertyChanged(name);
    }

    /// <summary>
    /// <b>§3's named views, because "which way am I looking" is the question a 3D picture always
    /// raises.</b> The two principal planes are named by their own φ rather than "E-plane" and
    /// "H-plane" — see <see cref="SurfaceStandardView"/> for why naming them would be a guess about
    /// the antenna that the cube cannot settle.
    /// </summary>
    public IRelayCommand SurfaceViewIsoCommand       { get; }
    public IRelayCommand SurfaceViewBroadsideCommand { get; }
    public IRelayCommand SurfaceViewPhi0Command      { get; }
    public IRelayCommand SurfaceViewPhi90Command     { get; }

    /// <summary>Back to the isometric view AND to zoom 1 — the one control that undoes every gesture,
    /// which a rotate/zoom pair with no reset leaves a user without.</summary>
    public IRelayCommand SurfaceResetCommand { get; }

    public bool SurfaceViewIsIso       => IsSurfacePlot && _plot.SurfaceCamera.Is(SurfaceStandardView.Isometric);
    public bool SurfaceViewIsBroadside => IsSurfacePlot && _plot.SurfaceCamera.Is(SurfaceStandardView.Broadside);
    public bool SurfaceViewIsPhi0      => IsSurfacePlot && _plot.SurfaceCamera.Is(SurfaceStandardView.PhiZeroPlane);
    public bool SurfaceViewIsPhi90     => IsSurfacePlot && _plot.SurfaceCamera.Is(SurfaceStandardView.PhiNinetyPlane);

    public bool SurfaceShowAxes
    {
        get => _plot.SurfaceShowAxes;
        set { if (_plot.SurfaceShowAxes == value) return; _plot.SurfaceShowAxes = value; OnPropertyChanged(); Redraw(); }
    }

    /// <summary>The colour bar — see <see cref="Plot.SurfaceShowLegend"/> for why it is a setting
    /// and why it no longer disappears when the canvas gets small.</summary>
    public bool SurfaceShowLegend
    {
        get => _plot.SurfaceShowLegend;
        set { if (_plot.SurfaceShowLegend == value) return; _plot.SurfaceShowLegend = value; OnPropertyChanged(); Redraw(); }
    }

    public bool SurfaceShowGroundDisc
    {
        get => _plot.SurfaceShowGroundDisc;
        set { if (_plot.SurfaceShowGroundDisc == value) return; _plot.SurfaceShowGroundDisc = value; OnPropertyChanged(); Redraw(); }
    }

    public IReadOnlyList<ContourColorMap> SurfaceColorMaps { get; } = Enum.GetValues<ContourColorMap>();

    public ContourColorMap SurfaceColorMap
    {
        get => _plot.SurfaceColorMap;
        set { if (_plot.SurfaceColorMap == value) return; _plot.SurfaceColorMap = value; OnPropertyChanged(); Redraw(); }
    }

    /// <summary>Called by <c>PlotControl</c> after a drag or a wheel has moved the camera, so the
    /// view buttons stop showing themselves as the active one the moment the user leaves it.</summary>
    public void NotifySurfaceCameraChanged()
    {
        OnPropertyChanged(nameof(SurfaceViewIsIso));
        OnPropertyChanged(nameof(SurfaceViewIsBroadside));
        OnPropertyChanged(nameof(SurfaceViewIsPhi0));
        OnPropertyChanged(nameof(SurfaceViewIsPhi90));
    }

    private void SetSurfaceView(SurfaceStandardView view)
    {
        // The zoom is kept: a user who has zoomed in on a lobe is asking to keep looking at it from
        // a named direction, not to start over. Reset is the control that undoes the zoom.
        _plot.SurfaceCamera = PatternCamera.For(view, _plot.SurfaceCamera.Zoom);
        NotifySurfaceCameraChanged();
        Redraw();
    }

    private void Redraw() => PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);

    /// <summary>Asks the host to redraw. For a card setting that changes what is DRAWN without
    /// changing what any trace resolves to.</summary>
    internal void RequestRedraw() => PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);

    /// <summary>Set by the owning container: records a card edit on the display's undo stack.</summary>
    internal Action<IUndoableCommand>? PushUndo { get; set; }

    /// <summary>Set by the owning container: rebuilds its marker boxes, whose text is laid out once.</summary>
    internal Action? MarkerBoxesStale { get; set; }

    /// <summary>Set by the owning container: the display a typed <c>@m1</c> is bound and resolved in (brief-ddl-1).
    /// Null for a plot hosted outside a Data Display, where a link has nothing to follow.</summary>
    internal Func<LinkDocument?>? LinkDocumentProvider { get; set; }

    /// <summary>Set by the owning container: re-resolves every link of the display after a link on THIS plot was
    /// made or changed — the edit itself is the undo step, so this plot's saved form is not rebased.</summary>
    internal Action? FollowLinksForEdit { get; set; }

    /// <summary>A trace's label changed (DFR27-3): the legend, axis titles and label strips redraw, and the
    /// marker boxes are rebuilt because each names its trace.</summary>
    internal void OnTraceLabelChanged()
    {
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        MarkerBoxesStale?.Invoke();
    }

    private void ApplyRadialChange()
    {
        // force: the window a pattern plot wants is its own unit disc, and the window a linear one
        // wants is framed on the data — so switching between them has to re-frame even when the
        // user had pinned the previous mode's.
        _plot.Autoscale(force: true);
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True when this Table contains summary columns — gates the summary header controls.</summary>
    public bool IsSummaryTable => _plot.PlotType == PlotType.Table
        && _plot.Traces.Any(t => t.IsSummaryColumn);

    [ObservableProperty] private TableOptimum  _tableOptimum;
    [ObservableProperty] private TableReadMode _tableReadMode;

    partial void OnTableOptimumChanged(TableOptimum value)
    {
        _plot.TableOptimum = value;
        OnPropertyChanged(nameof(IsTableOptimumMxp));
        OnPropertyChanged(nameof(IsTableOptimumMxe));
        OnPropertyChanged(nameof(IsTableOptimumAtMarker));
        if (value == TableOptimum.AtMarker) RefreshTableMarkers();
        RebuildSummary();
        if (value == TableOptimum.AtMarker) FollowLinksForEdit?.Invoke();
    }

    // ── At marker (brief-ddl-3 R-ddl3-5): every column read at the load a marker sits on ──────────────
    public bool IsTableOptimumAtMarker => TableOptimum == TableOptimum.AtMarker;
    [RelayCommand] private void SetTableOptimumAtMarker() => TableOptimum = TableOptimum.AtMarker;

    /// <summary>The markers in the display that give a load — on a loadpull's contours or on its GammaLoad trace.</summary>
    [ObservableProperty] private IReadOnlyList<LinkSourceItem> _tableMarkers = [];
    [ObservableProperty] private LinkSourceItem? _selectedTableMarker;
    private bool _settingTableMarker;

    internal void RefreshTableMarkers()
    {
        if (LinkDocumentProvider?.Invoke() is not { } doc) { TableMarkers = []; return; }
        var sources = new LibraryDataSources(_library);
        int tab = Math.Max(0, doc.Tabs.Select((t, i) => (t, i)).FirstOrDefault(x => x.t.Plots.Contains(_plot)).i);
        TableMarkers = [.. doc.Markers()
            .Where(site => LoadpullLinks.PositionOf(site, sources) is not null)
            .Select(site => new LinkSourceItem(site.Marker.Id.ToString("D"), site.Marker.Name,
                $"{LinkCatalog.PlotName(doc, site.TabIndex, site.Plot, tab)}, {LinkGraph.NameOf(site.Trace)}",
                Matches: true, Supplies: "a load", CycleChain: null))];
        _settingTableMarker = true;
        SelectedTableMarker = TableMarkers.FirstOrDefault(i => string.Equals(i.Id, _plot.TableMarkerLink, StringComparison.OrdinalIgnoreCase));
        _settingTableMarker = false;
    }

    partial void OnSelectedTableMarkerChanged(LinkSourceItem? value)
    {
        if (_settingTableMarker || value is null || string.Equals(value.Id, _plot.TableMarkerLink, StringComparison.OrdinalIgnoreCase)) return;
        _plot.TableMarkerLink     = value.Id;
        _plot.TableMarkerLinkName = value.Name;
        FollowLinksForEdit?.Invoke();
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The loadpull read controls — Interp/Nearest and the compression — on a plot whose traces follow a load
    /// (brief-ddl-3 R-ddl3-2): the same two settings the summary table reads by, in the same place it offers them.
    /// </summary>
    public bool ShowLoadpullReadControls
        => !IsSummaryTable && _plot.Traces.Any(t => t.Slice?.Any(x => x.IsLinked && x.AxisName == "gridPoint") == true);

    // ── MXP / MXE segmented selector (replaces the Load combobox) ──────────────
    public bool IsTableOptimumMxp => TableOptimum == TableOptimum.Mxp;
    public bool IsTableOptimumMxe => TableOptimum == TableOptimum.Mxe;

    [RelayCommand] private void SetTableOptimumMxp() => TableOptimum = TableOptimum.Mxp;
    [RelayCommand] private void SetTableOptimumMxe() => TableOptimum = TableOptimum.Mxe;

    // ── Summary loadpull-analysis picker (mirrors the contour card's analysis picker) ──
    private bool _suppressSummaryAnalysisSync;

    public ObservableCollection<string> SummaryAvailableAnalyses { get; } = new();

    [ObservableProperty] private string? _summarySelectedAnalysis;

    /// <summary>Show the summary's analysis picker only when the source carries more than one loadpull
    /// view (e.g. a run.npy with both a standalone Loadpull and a Loadpull-Pursuit follow-on).</summary>
    public bool ShowSummaryAnalysisPicker => IsSummaryTable && SummaryAvailableAnalyses.Count > 1;

    partial void OnSummarySelectedAnalysisChanged(string? value)
    {
        if (_suppressSummaryAnalysisSync) return;
        _plot.SummaryLoadpullGroup = value;
        RebuildSummary();
    }

    partial void OnTableReadModeChanged(TableReadMode value)
    {
        _plot.TableReadMode = value;
        RebuildSummary();
        OnPropertyChanged(nameof(IsInterp));
        FollowLinksForEdit?.Invoke();   // a trace reading a load at a marker reads it the new way
    }

    /// <summary>Checkbox-friendly view of TableReadMode: true = Interp, false = Nearest.</summary>
    public bool IsInterp
    {
        get => TableReadMode == TableReadMode.Interp;
        set
        {
            var target = value ? TableReadMode.Interp : TableReadMode.Nearest;
            if (TableReadMode == target) return;
            TableReadMode = target;            // setter → OnTableReadModeChanged → RebuildSummary
            OnPropertyChanged();
        }
    }

    public double TableCompression
    {
        get => _plot.TableCompression;
        set
        {
            if (Math.Abs(_plot.TableCompression - value) < 1e-9) return;
            _plot.TableCompression = value;
            OnPropertyChanged();
            RebuildSummary();
            FollowLinksForEdit?.Invoke();
        }
    }

    /// <summary>The gain the summary's compression is measured on — "Gt" (the default) or "Gp"; table-wide (brief LPW).</summary>
    public string TableCompressionReference
    {
        get => RfCore.Loadpull.CompressionGain.Short(_plot.TableCompressionReference);
        set
        {
            string r = RfCore.Loadpull.CompressionGain.Normalize(value);
            string? stored = r == RfCore.Loadpull.CompressionGain.Gt ? null : r;
            if (_plot.TableCompressionReference == stored) return;
            _plot.TableCompressionReference = stored;
            OnPropertyChanged();
            RebuildSummary();
        }
    }

    /// <summary>Where the summary's compression is measured from — "Gmax" (the default) or "Gss"; table-wide.</summary>
    public string TableCompressionType
    {
        get => _plot.TableCompressionType.ToString();
        set
        {
            var t = value == nameof(RfCore.Loadpull.CompressionType.Gss)
                ? RfCore.Loadpull.CompressionType.Gss : RfCore.Loadpull.CompressionType.Gmax;
            if (_plot.TableCompressionType == t) return;
            _plot.TableCompressionType = t;
            OnPropertyChanged();
            RebuildSummary();
        }
    }

    public IReadOnlyList<string> CompressionReferenceOptions => s_compressionReferences;
    private static readonly string[] s_compressionReferences = ["Gt", "Gp"];
    public IReadOnlyList<string> CompressionTypeOptions => s_compressionTypes;
    private static readonly string[] s_compressionTypes = ["Gmax", "Gss"];

    /// <summary>Label for the loadpull add-trace button: "+ Summary" on a Table, "+ Contour" otherwise.</summary>
    public string AddLoadpullTraceLabel => _plot.PlotType == PlotType.Table ? "+ Summary" : "+ Contour";

    /// <summary>True when the loadpull add button should add a summary column (Table) vs a contour (Smith/Polar/Rect).</summary>
    public bool IsSummaryAddMode => _plot.PlotType == PlotType.Table;

    public string InspectorTitle => IsTablePlot ? "Table Properties" : "Plot Properties";

    public double FontSize
    {
        get => _plot.FontSize;
        set
        {
            // Fail gracefully on invalid input (empty/garbled NUD text can push NaN): ignore non-finite
            // values and clamp to the supported range so the table can never be driven to a broken size.
            if (double.IsNaN(value) || double.IsInfinity(value)) { OnPropertyChanged(); return; }
            double clamped = Math.Clamp(value, 6.0, 32.0);
            if (_plot.FontSize == clamped) { if (value != clamped) OnPropertyChanged(); return; }
            _plot.FontSize = clamped;
            OnPropertyChanged();
            PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- Trace list -----------------------------------------------------

    public ObservableCollection<TraceRowViewModel> Traces { get; } = new();

    /// <summary>
    /// False where the plot's owner produces the trace list — see <see cref="Plot.IsFixedReadout"/>.
    /// The Add button and every card's trash button are hidden by it, rather than disabled: a
    /// control that is permanently grey is a control the user goes on trying.
    /// </summary>
    /// <remarks>
    /// <b><see cref="Plot.AllowUserTraces"/> re-opens it on a fixed read-out</b>
    /// (<c>R-smith12-1</c>): the flag means two things — the plot TYPE and the trace SET — and the
    /// Smith Chart tool wants only the first. It can afford the second because it writes a
    /// user-added trace into its own document and restores it on the next rebuild; railRF's
    /// impedance plot and the Match Designer's response plots cannot, which is why the default is
    /// off and must stay off there.
    /// </remarks>
    public bool CanEditTraceSet => !_plot.IsFixedReadout || _plot.AllowUserTraces;

    /// <summary>
    /// True for a trace the PLOT'S OWNER derives and rebuilds — on a fixed read-out, everything
    /// except the user's own additions.
    /// </summary>
    /// <remarks>
    /// <b><see cref="Trace.ExcludeFromAxisLabels"/> is that fact, already written down</b>
    /// (<c>R-smith12-2</c>): the Smith Chart tool sets it on every trace it derives — the
    /// trajectories, the load points, the generator points, the band, the constant-Q arcs — and
    /// leaves it clear on reference material the user chose. A second marker of the same fact would
    /// be a second thing to keep in step.
    /// </remarks>
    internal bool IsOwnersTrace(Trace t) => _plot.IsFixedReadout && t.ExcludeFromAxisLabels;

    /// <summary>
    /// False where the plot is the kind it is — the segmented type header is hidden by it.
    /// </summary>
    /// <remarks>
    /// Changing the type of a fixed read-out does not merely look wrong: <c>SetPlotType</c>
    /// restructures the trace list, and the owner's next rebuild does not put the type back, so the
    /// plot would stay broken with no way to say so.
    /// </remarks>
    public bool CanChangePlotType => !_plot.IsFixedReadout;

    public bool CanAddTrace =>
        CanEditTraceSet &&
        (CloneSource() is not null ||
         (_library?.SelectedEntry is { } e && HasPlottableData(e, _plot.PlotType == PlotType.Table)));

    /// <summary>
    /// The trace <b>Add</b> copies when it copies one — the last, or null when there is nothing to
    /// copy.
    /// </summary>
    /// <remarks>
    /// <b>On a plot whose own traces are derived, the last trace is never a candidate</b>
    /// (<c>R-smith12-2</c>). On a Data Display "another one like the last" is the commonest Add and
    /// is right; on the Smith Chart tool the last trace is one of the TOOL's — a cube trace whose
    /// name is an element's (<c>"L2"</c>, <c>"band"</c>, <c>"Zgen"</c>) and whose points were pushed
    /// in from the evaluator — so a copy of it would be bound to a cube that exists nowhere, drawing
    /// a frozen curve that will not track the design. It looks like a trace and it is not one.
    ///
    /// <para>So such a plot seeds from the LIBRARY, and falls back to a clone only once it has a
    /// user trace of its own to clone.</para>
    /// </remarks>
    private Trace? CloneSource()
        => _plot.AllowUserTraces
               ? _plot.Traces.LastOrDefault(t => !IsOwnersTrace(t))
               : _plot.Traces.LastOrDefault();

    /// <summary>True when an entry has anything a trace can be seeded from: a non-empty SNP
    /// (S-parameter network) OR at least one plottable cube (HB/DC/loadpull cube-only results).
    /// Internal (not private) so WorkspaceViewModel's auto-created-Data-Display flow (R-res-10) can pick
    /// Rect vs. Table for the default plot without duplicating the plottability rules.</summary>
    internal static bool HasPlottableData(DataSourceEntryViewModel e, bool allowScalars) =>
        (e.Snp is not null && !e.Snp.IsEmpty) || FirstPlottableCubeName(e, allowScalars) is not null;

    /// <summary>Returns the name of the best cube to seed a trace on, applying the
    /// same skip rules as the trace-signal picker (S/Z0, "__"-prefixed, Converged/Residual,
    /// node-indexed current). Scalar cubes — rank 0, or every axis a label axis (an unswept DC run's
    /// <c>V[node]</c>, which has no X) — are included only when allowScalars is true.
    ///
    /// <para><b>Best, not merely first</b> (owner, 2026-08-18): an HB run's first cube is <c>V</c>,
    /// indexed by node AND harmonic, so the trace a run auto-seeded was "the voltage at some node at
    /// some harmonic" — almost never what a designer who wrote a page of measurement expressions wants
    /// to look at first, and a poor thing to start customizing from. A MEASUREMENT is preferred
    /// whenever the run produced one.</para>
    ///
    /// <para><b>Which measurement: the first REAL one, in declaration order.</b> Enumeration order is
    /// the order the designer wrote them in, which is the only opinion the dataset carries about which
    /// one matters — for the shipped <c>FET_Harmonic_Balance_Sweep</c> template that is
    /// <c>Pin_avail_dBm</c>, a plain line against the swept drive (the owner's own choice, and for the
    /// stated reason: it is immediately readable). Real before complex because a complex cube needs a
    /// transform picked for it before it renders as anything. This is a starting point, not a guess at
    /// the user's intent — every other cube is one click away in the trace picker.</para>
    ///
    /// <para>A run with no measurements at all (DC, a bare HB, an imported Touchstone) seeds exactly
    /// what it seeded before.</para></summary>
    private static string? FirstPlottableCubeName(DataSourceEntryViewModel e, bool allowScalars = false)
    {
        if (e.Data is not { } ds) return null;

        // brief-dfr34-4 R-dfr34-4-5 — a capacitance result opens on C_mutual: the capacitors a schematic draws, whose entries
        // are all positive. The Maxwell C, first in the file, reads as negative capacitance to anyone not expecting it.
        if (ds.Contains(CircuitRF.Engine.Em3d.Em3dStaticResult.CapacitanceCube) &&
            ds.Contains(CircuitRF.Engine.Em3d.Em3dStaticResult.MutualCapacitanceCube))
            return CircuitRF.Engine.Em3d.Em3dStaticResult.MutualCapacitanceCube;

        string? firstAny          = null;   // today's answer, kept as the fallback
        string? firstMeasurement  = null;   // a complex measurement — better than raw, worse than a real one
        string? firstProbeCurrent = null;   // an IProbe the designer PLACED — see ProbeNames
        var     probeNames        = ProbeNames(ds);

        foreach (var group in ds.Groups)
            foreach (var (bareName, cube) in ds.CubesIn(group))
            {
                if (bareName == "Z0" || bareName == "ToneFreqs" || bareName == "MetaMixOrder" || bareName.StartsWith("__", StringComparison.Ordinal)) continue;
                // Default-group S is owned by the network/SNP path (Touchstone); grouped S is a
                // simulated S cube offered as a first-class cube.
                if (bareName == "S" && group == DataSet.DefaultGroup) continue;
                if (bareName.EndsWith("Converged", StringComparison.Ordinal) ||
                    bareName.EndsWith("Residual",  StringComparison.Ordinal)) continue;
                if ((bareName == "I" || bareName == "INl") && cube.Axes.Any(a => a.Name == "node")) continue;
                // a run's notes are sentences, not data: never seeded, in a Table either (the picker still lists them)
                if (cube.Axes.Any(a => a.Name == "note")) continue;
                // Scalars are Table-only — and so is a cube whose every axis is a label axis (an
                // unswept DC run's V[node]): it has no X, so a Rect plot shows it as <invalid>.
                if (!allowScalars && (cube.Rank == 0 || TraceRowViewModel.DefaultXAxis(cube) < 0)) continue;

                // Default- AND measurements-group cubes are emitted BARE — they bare-resolve
                // (DataSet.Resolve tries both), and the same rule is already what the trace picker
                // (TraceRowViewModel.RebuildSignals) and the expression parser (TraceExpression) use, so
                // a seeded trace reads `Pin_avail_dBm` exactly like a typed or picked one. Owner,
                // 2026-08-18: a `measurements.` prefix in the expression box is noise the user never
                // needs to type. Analysis cubes must stay qualified — bare `V` resolves to the wrong
                // group.
                string spec = group is DataSet.DefaultGroup or DataSet.MeasurementsGroup
                    ? bareName
                    : $"{group}.{bareName}";
                firstAny ??= spec;

                if (IsProbeCurrent(cube, probeNames)) firstProbeCurrent ??= spec;

                // The GROUP is the discriminator, not the shape or the name: a run's measurement cubes
                // are filed under DataSet.MeasurementsGroup by the run service and survive the `.npy`
                // there (verified against a real exported run, not assumed). Guessing from the axes
                // would also catch a raw cube that happens to have been reduced to the sweep.
                if (group != DataSet.MeasurementsGroup) continue;

                if (cube.DataKind == DataKind.Real) return spec;
                firstMeasurement ??= spec;
            }

        return firstMeasurement ?? firstProbeCurrent ?? firstAny;
    }

    /// <summary>
    /// The names of the current probes the designer PLACED in the schematic, as the run recorded them
    /// (<c>__ProbeBranches</c>, written by both the DC packer and the HB engine); empty when the run has
    /// none.
    /// </summary>
    private static string[] ProbeNames(DataSet ds)
    {
        foreach (var group in ds.Groups)
            foreach (var (bareName, cube) in ds.CubesIn(group))
                if (bareName == "__ProbeBranches" && cube.Rank == 1 && cube.Axes[0].Labels is { Length: > 0 } labels)
                    return labels;
        return [];
    }

    /// <summary>
    /// Whether <paramref name="cube"/> is the current through the designer's own probes — a branch axis
    /// whose labels are exactly the placed <c>IProbe</c>s.
    ///
    /// <para><b>Why the labels must MATCH the probe list rather than merely exist</b> (owner, 2026-08-18:
    /// "there is a probe usually called IDS or IP1"): a DC run's branch axis IS the probe list, so a curve
    /// tracer's <c>I</c> cube is exactly the quantity the user placed a probe to see — and preferring it
    /// over <c>V</c> is the same argument as preferring a measurement, since both are things the designer
    /// explicitly asked to observe. An HB run's branch axis is NOT that list: it enumerates every device
    /// branch (<c>M1:g</c>, <c>M1:d</c>, …), and seeding one of those over a node voltage would be a
    /// change with nothing behind it. Comparing against <c>__ProbeBranches</c> tells the two apart
    /// exactly, with no rule about which analysis produced the cube.</para>
    /// </summary>
    private static bool IsProbeCurrent(DataCube cube, string[] probeNames)
    {
        if (probeNames.Length == 0) return false;

        var branch = cube.Axes.FirstOrDefault(a => a.Name == "branch");
        return branch?.Labels is { } labels && labels.SequenceEqual(probeNames);
    }

    /// <summary>The slice a seeded cube trace opens with — <see cref="SeedSlice.Build"/>.</summary>
    internal static AxisSlice[] BuildSeedSlice(DataCube cube) => SeedSlice.Build(cube);

    /// <summary>
    /// <b>The cube a 3D plot should seed a trace on: the first one that can actually BE a
    /// surface.</b>
    ///
    /// <para>Owner, 2026-09-11: "+ Trace" on an empty 3D plot must make something appear. It did
    /// not — a far-field <c>.npy</c> carries an S network as well as its pattern cubes, so the seed
    /// took the S branch and produced S(1,1), which is a function of frequency and has no surface in
    /// it at all. The user clicked a button and the plot stayed empty but for a sentence.</para>
    ///
    /// <para><b>Declaration order, not a name.</b> The test is
    /// <see cref="SurfaceResolve.TryFindAngleAxes"/> — the same one the resolve and the picker's own
    /// greying use — and the first cube that passes it wins. For a far-field run that is
    /// <c>Etheta</c>, which is what was asked for; hard-coding that name would have been a fourth
    /// opinion about which quantities are directional, and would seed nothing at all for a run that
    /// publishes a pattern under any other name.</para>
    ///
    /// <para>Null when the source has no directional cube. The caller then falls back to the
    /// ordinary seed, so the plot still gets a trace whose refusal SAYS why — a button that does
    /// nothing is the thing being fixed here, and an inert button would be the same defect.</para>
    /// </summary>
    private static string? FirstSurfaceCubeName(DataSourceEntryViewModel e)
    {
        if (e.Data is not { } ds) return null;

        foreach (var group in ds.Groups)
            foreach (var (bareName, cube) in ds.CubesIn(group))
            {
                if (bareName.StartsWith("__", StringComparison.Ordinal)) continue;
                if (!SurfaceResolve.TryFindAngleAxes(cube, out _, out _)) continue;
                return group is DataSet.DefaultGroup or DataSet.MeasurementsGroup
                    ? bareName
                    : $"{group}.{bareName}";
            }
        return null;
    }

    /// <summary>
    /// The seed slice for a SURFACE: both angle axes open, everything else pinned at index 0.
    ///
    /// <para>The resolve would open them anyway — it ignores the slice's roles for its two angles —
    /// so this is about what the trace SAYS. <see cref="BuildSeedSlice"/> would have written
    /// <c>farfield.Etheta[:, 0, 0, 1]</c> into the spec box of a plot drawn across every direction.
    /// Which of the two is X and which is the family follows the positional convention the spec
    /// parser reads back (last kept axis is X), so the text round-trips.</para>
    /// </summary>
    private static AxisSlice[] BuildSurfaceSeedSlice(DataCube cube, int thetaDim, int phiDim)
    {
        int xDim = Math.Max(thetaDim, phiDim), famDim = Math.Min(thetaDim, phiDim);
        var slice = new AxisSlice[cube.Rank];
        for (int d = 0; d < cube.Rank; d++)
        {
            var ax = cube.Axes[d];
            slice[d] =
                d == xDim   ? new AxisSlice(ax.Name, AxisRole.KeepAsX, 0)
              : d == famDim ? new AxisSlice(ax.Name, AxisRole.FamilyIterate, 0)
              : new AxisSlice(ax.Name, AxisRole.PinToIndex, 0,
                              Label: ax.Labels is { Length: > 0 } labels ? labels[0] : "");
        }
        return slice;
    }

    // ---- Commands -------------------------------------------------------

    public IRelayCommand AddTraceCommand        { get; }
    public IRelayCommand AddContourTraceCommand { get; }
    public IRelayCommand AddSummaryTraceCommand { get; }
    public IRelayCommand AutoFillSummaryCommand { get; }
    public IRelayCommand CloseCommand           { get; }

    // Plot-type set commands (segmented header buttons, §A)
    public IRelayCommand SetPlotTypeRectCommand  { get; }
    public IRelayCommand SetPlotTypeSmithCommand { get; }
    public IRelayCommand SetPlotTypePolarCommand { get; }
    public IRelayCommand SetPlotTypeTableCommand { get; }
    public IRelayCommand SetPlotTypeSurfaceCommand { get; }

    public IRelayCommand SetLegendOffCommand    { get; }
    public IRelayCommand SetLegendOnCommand     { get; }
    public IRelayCommand SetLegendBelowCommand  { get; }

    /// <summary>True when the selected data source is a loadpull result eligible for contour authoring.</summary>
    public bool CanAddContourTrace =>
        _library?.SelectedEntry is { } e && IsLoadpullSource(e);

    /// <summary>True when a contour can be added in the current mode (non-Table plot + loadpull source).
    /// Hides the contour button on Table plots so only "+ Summary" shows there.</summary>
    public bool CanAddContourInCurrentMode =>
        !IsSummaryAddMode && CanAddContourTrace;

    /// <summary>True when a summary column can be added (Table plot + loadpull source).</summary>
    public bool CanAddSummaryTrace =>
        _plot.PlotType == PlotType.Table && _library?.SelectedEntry is { } e && IsLoadpullSource(e);

    /// <summary>True when the auto-fill standard column set action is available.</summary>
    public bool CanAutoFillSummary => CanAddSummaryTrace;

    // ---- Constructor ----------------------------------------------------

    public PlotInspectorViewModel(
        Plot                  plot,
        Action                closeAction,
        DataSourceLibraryViewModel?  library = null)
    {
        _plot        = plot;
        _closeAction = closeAction;
        _library     = library;

        _plotType    = plot.PlotType;
        _freqUnit    = plot.FreqUnits;
        _tableOptimum  = plot.TableOptimum;
        _tableReadMode = plot.TableReadMode;

        RebuildTraces();

        // Every one of these is a breadcrumb (src/Ui/DataDisplay/Gesture.cs): "add a trace to a Smith
        // plot after a run" is the reported gesture nobody has been able to reproduce, and until now a
        // trail could show its FAILURE without showing the click.
        AddTraceCommand        = Gesture.Command("addTrace",        Seeding, AddTrace,        () => CanAddTrace);
        AddContourTraceCommand = Gesture.Command("addContourTrace", Seeding, AddContourTrace, () => CanAddContourTrace);
        AddSummaryTraceCommand = Gesture.Command("addSummaryTrace", Seeding, AddSummaryTrace, () => CanAddSummaryTrace);
        AutoFillSummaryCommand = Gesture.Command("autoFillSummary", Seeding, AutoFillSummary, () => CanAutoFillSummary);
        CloseCommand           = Gesture.Command("closeInspector",  () => _closeAction());

        SetPlotTypeRectCommand  = Gesture.Command("plotType=Rect",  () => PlotType = PlotType.Rect);
        SetPlotTypeSmithCommand = Gesture.Command("plotType=Smith", () => PlotType = PlotType.Smith);
        SetPlotTypePolarCommand = Gesture.Command("plotType=Polar", () => PlotType = PlotType.Polar);
        SetPlotTypeTableCommand = Gesture.Command("plotType=Table", () => PlotType = PlotType.Table);
        SetPlotTypeSurfaceCommand = Gesture.Command("plotType=Surface3D", () => PlotType = PlotType.Surface3D);

        SetLegendOffCommand    = Gesture.Command("legend=Off",    () => Legend = LegendPlacement.Off);
        // On leaves a legend that is already on where it is — in the corner or wherever it was dragged — and turns any
        // other one on in the corner.
        SetLegendOnCommand     = Gesture.Command("legend=On", () =>
        {
            if (!IsLegendOn) Legend = LegendPlacement.Inside;
        });
        SetLegendBelowCommand  = Gesture.Command("legend=Below",  () => Legend = LegendPlacement.Below);

        SurfaceViewIsoCommand       = Gesture.Command("surfaceView=iso",       () => SetSurfaceView(SurfaceStandardView.Isometric));
        SurfaceViewBroadsideCommand = Gesture.Command("surfaceView=broadside", () => SetSurfaceView(SurfaceStandardView.Broadside));
        SurfaceViewPhi0Command      = Gesture.Command("surfaceView=phi0",      () => SetSurfaceView(SurfaceStandardView.PhiZeroPlane));
        SurfaceViewPhi90Command     = Gesture.Command("surfaceView=phi90",     () => SetSurfaceView(SurfaceStandardView.PhiNinetyPlane));
        SurfaceResetCommand         = Gesture.Command("surfaceView=reset",     () =>
        {
            _plot.SurfaceCamera = PatternCamera.Default;
            NotifySurfaceCameraChanged();
            Redraw();
        });

        if (_library != null)
        {
            _library.LibraryChanged            += OnLibraryChanged;
            _library.SnapshotChanged           += OnSnapshotChanged;
            _library.Entries.CollectionChanged += (_, _) => RefreshAddCommand();
            _library.SelectedDataSourceChanged += (_, _) => RefreshAddCommand();
            _library.SelectedDataSourceChanged += (_, _) => RefreshHasPinnedSource();
        }
        // A trace re-bound on its card, added, removed or reloaded: whether any reads a file of its own may have changed.
        PlotNeedsRedraw      += (_, _) => RefreshHasPinnedSource();
        PlotStructureChanged += (_, _) => RefreshHasPinnedSource();

        if (IsSummaryTable) RebuildSummary();
        RebuildLimitAreaRows();

        // The trials selected in each source, shared by every display (brief-yield-9 R-ya9-6).
        TrialSelection.Shared.Subscribe(this);
        ApplyTrialSelection();
    }

    // ---- Close-action seam (flyout vs Properties pane) -----------------

    /// <summary>Points the shared inspector's Close button at the current flyout's Hide while it is
    /// open; call with a no-op on flyout close so a stale reference is never invoked.</summary>
    public void SetCloseAction(Action closeAction) => _closeAction = closeAction;

    // ---- Library event --------------------------------------------------

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        // Remove network-bound traces whose SNP is no longer in the library.
        //
        // NetworkView belongs in this set as much as Snp does. A SIMULATED run has no Snp by
        // design — its S cube goes through the cube path, which can carry a swept axis an SNP
        // structurally cannot — so its DERIVED traces (stability circles, MaxGain, µ, µ′, K, |Δ|,
        // passivity, group delay) bind to the entry's narrow NetworkView instead. Reading Snp
        // alone made every one of them look like a trace whose source had left the library, so
        // the first LibraryChanged after a re-run DELETED them. Its ordinary S(i,j) traces
        // survived, because those are cube-bound and take the path-keyed branch below — which is
        // why the symptom was "only the derived traces disappear when I re-simulate".
        var librarySnps = new System.Collections.Generic.HashSet<SNP>(
            _library!.Entries.SelectMany(entry => new[] { entry.Snp, entry.NetworkView }).OfType<SNP>());

        // Also track current file paths for cube-bound stale detection.
        var libraryPaths = new System.Collections.Generic.HashSet<string>(
            _library.Entries.Select(e2 => e2.FilePath).OfType<string>(),
            StringComparer.OrdinalIgnoreCase);

        var staleVms = Traces
            .Where(rv =>
            {
                var t = rv.Trace;
                // Contour and summary-column traces are never stale here — they hold a placeholder SNP and
                // their data is re-derived from the (path-keyed) loadpull source by RebuildContour/
                // RebuildSummary, not bound to a library SNP. Removing them on a re-run would wipe the
                // contour/summary and skip the refresh (IsSummaryTable → false).
                if (t.IsContourTrace || t.IsSummaryColumn) return false;
                // The plot's owner holds these values; no library entry ever backed them.
                if (t.IsOwnerData) return false;
                return t.IsCubeBound
                    ? t.SourcePath is null || !libraryPaths.Contains(t.SourcePath)
                    : t.Data is not null && !librarySnps.Contains(t.Data);
            })
            .ToList();

        foreach (var vm in staleVms)
        {
            vm.UnsubscribeFromLibrary();
            _plot.Traces.Remove(vm.Trace);
            Traces.Remove(vm);
        }

        // Rebuild paths for remaining traces (handles in-place reload/restore).
        foreach (var t in _plot.Traces)
        {
            if (t.IsCubeBound)
            {
                ReseedSliceIfCubeShapeChanged(t, _library);
                TraceResolve.ResolveCubeTrace(t, Sources, _plot.PlotType, _plot.FreqUnits);
            }
            else
                t.BuildPath(_plot.PlotType, _plot.FreqUnits);
        }

        // Refresh signal ComboBoxes — needed when an entry is restored in-place
        // (no CollectionChanged fires in that case, only LibraryChanged).
        foreach (var vm in Traces)
            vm.RefreshDataSources();

        // Contour traces cache their loadpull surface + metric/freq/analysis pickers keyed by file path.
        // A re-run overwrites run.npy at the same path, so force a refresh from the reloaded data (else the
        // analysis picker keeps listing the PREVIOUS run's analyses).
        foreach (var vm in Traces)
            vm.RefreshContourAfterReload();

        _harmonicWarned = false;   // new source → re-warn once if harmonic cubes found
        _plot.Autoscale();
        RefreshLimitTexts();
        if (IsSummaryTable) RebuildSummary();
        RebuildGhosts();
        PlotNeedsRedraw?.Invoke(this, DataRefreshEventArgs.Instance);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
        RefreshAddCommand();
    }

    // ---- Snapshot ghosts (brief-tuneopt-3 R-to3-9) ------------------------

    private void OnSnapshotChanged(object? sender, EventArgs e)
    {
        RebuildGhosts();
        PlotNeedsRedraw?.Invoke(this, DataRefreshEventArgs.Instance);
    }

    /// <summary>The share of a live trace's opacity the <paramref name="age"/>-th earlier frozen run draws at,
    /// 0 being the run just before the latest: 45 %, then two thirds of that for each run further back.</summary>
    internal static double FrozenRunOpacity(int age) => 0.45 * Math.Pow(0.65, age);

    /// <summary>
    /// One faded ghost per trace whose source has a snapshot, resolved against the frozen data. The
    /// list is replaced whole (see <see cref="Plot.GhostTraces"/>) and nothing but the renderer reads
    /// it, so a ghost is never saved, autoscaled, listed in the legend or hit.
    /// </summary>
    internal void RebuildGhosts()
    {
        if (_library is null) return;
        var ghosts = new System.Collections.Generic.List<Trace>();
        // A Table has no curve to fade: it draws through TableRenderer, which never reads ghosts.
        foreach (var t in _plot.PlotType == PlotType.Table ? Enumerable.Empty<Trace>() : _plot.Traces)
        {
            var path = t.IsCubeBound ? t.SourcePath : t.Data?.FilePath ?? t.SourcePath;

            // Freeze: the earlier runs, oldest first so the newer ones draw over them, each fainter than the
            // one after it. A Table shows only the latest run (this loop never reaches one).
            var frozen = _library.FrozenRunsFor(path);
            for (int k = frozen.Count - 1; k >= 0; k--)
                if (SnapshotGhost.Of(t, frozen[k], _plot.PlotType, _plot.FreqUnits, FrozenRunOpacity(k)) is { } old)
                    ghosts.Add(old);

            if (_library.SnapshotFor(path) is not { } snap) continue;
            if (SnapshotGhost.Of(t, snap, _plot.PlotType, _plot.FreqUnits) is { } ghost) ghosts.Add(ghost);
        }
        RebuildDimmed();
        if (ghosts.Count == 0 && _plot.GhostTraces.Count == 0) return;
        _plot.GhostTraces = ghosts;
    }

    /// <summary>
    /// The traces that read an analysis the optimizer is not running (brief-tuneopt-10 R-to10-7): their
    /// data is the file's, older than the rest of the plot, so they draw dimmed. A cube-bound trace is
    /// stale when its cube or expression names a stale group (<c>HB1.</c>); a network trace reads no
    /// one analysis and is never marked.
    /// </summary>
    private void RebuildDimmed()
    {
        var dimmed = new System.Collections.Generic.HashSet<Trace>();
        foreach (var t in _plot.Traces)
        {
            if (!t.IsCubeBound) continue;
            var stale = _library!.StaleGroupsFor(t.SourcePath);
            if (stale.Count == 0) continue;
            if (stale.Any(g => ReadsGroup(t.CubeName, g) || ReadsGroup(t.Expression, g))) dimmed.Add(t);
        }
        if (dimmed.Count == 0 && _plot.DimmedTraces.Count == 0) return;
        _plot.DimmedTraces = dimmed;
    }

    /// <summary><paramref name="text"/> qualifies a name with <paramref name="group"/> (<c>SP1.S</c>) as
    /// a whole word.</summary>
    private static bool ReadsGroup(string? text, string group)
    {
        if (string.IsNullOrEmpty(text)) return false;
        string q = group + ".";
        for (int i = text.IndexOf(q, StringComparison.Ordinal); i >= 0; i = text.IndexOf(q, i + 1, StringComparison.Ordinal))
            if (i == 0 || !(char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_')) return true;
        return false;
    }

    // ---- Trace management -----------------------------------------------

    /// <summary>
    /// Rebuilds one card per trace on the plot — <b>except an annotation trace, which gets none</b>.
    /// </summary>
    /// <remarks>
    /// A target ceiling and a frequency marker line are drawn as traces only because the Data
    /// Display has no other way to draw them (railrf.md §11.1). They are not the user's traces:
    /// eleven of railRF's thirteen are those, and eleven cards nobody can act on bury the two that
    /// answer anything. See <see cref="Trace.IsAnnotation"/>, which is the same fact the Add Marker
    /// submenu and the multi-marker readout read.
    /// </remarks>
    private void RebuildTraces()
    {
        Traces.Clear();
        foreach (var t in _plot.Traces)
            if (!t.IsAnnotation)
                Traces.Add(new TraceRowViewModel(t, this));
    }

    /// <summary>
    /// Re-reads the plot's trace list into cards.
    /// </summary>
    /// <remarks>
    /// <b>For a host that rebuilds the list itself.</b> In the Data Display a trace only ever
    /// arrives THROUGH this panel, so the two stay in step with no synchronisation at all. A plot
    /// whose traces are produced by something else (<see cref="Plot.IsFixedReadout"/>) has to say
    /// when it has replaced them — otherwise the panel opens on the cards of traces that no longer
    /// exist, or, as railRF's did, on none at all.
    /// </remarks>
    public void ReloadTraceCards()
    {
        RebuildTraces();
        OnPropertyChanged(nameof(IsSummaryTable));
        NotifySmithLook();   // the host may have put a different look on the plot (an undo)
        RefreshAddCommand();
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddTrace()
    {
        Trace trace;

        if (CloneSource() is { } src)
        {
            trace = new Trace(src, incrementColorBy: 1, includeMarkers: false);
            trace.SourceRef = src.SourceRef;
        }
        else if (_plot.PlotType == PlotType.Surface3D &&
                 _library?.SelectedEntry is { } surfEntry &&
                 FirstSurfaceCubeName(surfEntry) is not null)
        {
            // BEFORE the S-network branch below, and that ORDER is the fix: a far-field .npy carries
            // an S network too, so the seed used to take that branch and produce S(1,1) — a function
            // of frequency, with no surface in it. See FirstSurfaceCubeName.
            trace = BuildSeedCubeTrace(surfEntry);
            trace.SourceRef  = DataSourceRef.Selected;
            trace.SourcePath = _library.SelectedDataSourceAbs;
        }
        else if (_library?.SelectedEntry is { } sel && sel.Snp is not null && !sel.Snp.IsEmpty)
        {
            var snp = sel.Snp!;
            bool isComplex = _plot.PlotType is PlotType.Smith or PlotType.Polar;
            trace = new Trace(
                snp, MatrixType.S, 0, 0,
                isComplex ? DependentVarFormat.Complex : DependentVarFormat.Db);
            trace.SourceRef  = DataSourceRef.Selected;
            trace.SourcePath = _library.SelectedDataSourceAbs;
        }
        else if (_library?.SelectedEntry is { } firstCube &&
                 FirstPlottableCubeName(firstCube, _plot.PlotType == PlotType.Table) is not null)
        {
            // Cube-only source (HB / DC / loadpull result — no S network). Seed a cube-bound trace
            // on the first plottable cube with a default slice (axis 0 = X, the rest pinned at 0).
            trace = BuildSeedCubeTrace(firstCube);
            trace.SourceRef  = DataSourceRef.Selected;
            trace.SourcePath = _library.SelectedDataSourceAbs;
        }
        else return;

        FinishAddedTrace(trace);
    }

    /// <summary>Builds, resolves and adds <paramref name="trace"/> with its own card, as Add Trace finishes one.</summary>
    private void FinishAddedTrace(Trace trace)
    {
        trace.BuildPath(_plot.PlotType, _plot.FreqUnits);
        if (trace.IsCubeBound)
            TraceResolve.ResolveCubeTrace(trace, Sources, _plot.PlotType, _plot.FreqUnits);
        _plot.Traces.Add(trace);
        _plot.Autoscale();
        Traces.Add(new TraceRowViewModel(trace, this));
        RefreshAddCommand();
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// R-dd-3 — drag-drop entry point: an .npy dropped onto this plot from the project tree loads
    /// it as a new dataset (if not already loaded) and opens the Add Trace picker for it in one
    /// gesture. Mirrors the picker's own "Add from file…" flow (R-dd-2) but is triggered by a
    /// drop rather than a combo selection.
    /// </summary>
    public async System.Threading.Tasks.Task AddDatasetFromDropAsync(string absPath)
    {
        if (_library is null) return;
        absPath = System.IO.Path.GetFullPath(absPath);

        var entry = _library.Entries.FirstOrDefault(e =>
            string.Equals(e.FilePath, absPath, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            await _library.LoadFileAsync(absPath);
            entry = _library.Entries.FirstOrDefault(e =>
                string.Equals(e.FilePath, absPath, StringComparison.OrdinalIgnoreCase));
        }
        if (entry is null) return;   // unreadable / unrecognized extension

        if (!AddTraceCommand.CanExecute(null)) return;
        AddTraceCommand.Execute(null);

        var row = Traces.LastOrDefault();
        if (row is null) return;

        var item = row.AvailableSourceEntries.FirstOrDefault(i => ReferenceEquals(i.Entry, entry));
        if (item is not null) row.SelectedSourceItem = item;
    }

    /// <summary>
    /// Builds a cube-bound seed trace on the entry's first plottable cube, with a default slice
    /// (axis 0 = KeepAsX, remaining axes pinned at index 0, labels carried for quoted net names).
    /// Mirrors the default-slice construction in TraceRowViewModel.RebuildSignals.
    /// </summary>
    private Trace BuildSeedCubeTrace(DataSourceEntryViewModel entry)
    {
        // On a 3D plot the best cube is the best DRAWABLE one, which is a different question — and
        // the fallback is the ordinary answer, so a source with no pattern in it still seeds a trace
        // that says why it cannot be drawn rather than leaving the button inert.
        string cubeName = (_plot.PlotType == PlotType.Surface3D ? FirstSurfaceCubeName(entry) : null)
                          ?? FirstPlottableCubeName(entry, _plot.PlotType == PlotType.Table)!;
        var    cube     = entry.Data![cubeName];
        int    rank     = cube.Rank;

        // Trace requires an SNP; use a 1-point placeholder (cube path ignores it).
        var trace = new Trace(new SNP(new double[] { 1e9 }, 2), MatrixType.S, 0, 0,
                              DependentVarFormat.Db);
        trace.SourcePath = entry.FilePath;
        trace.CubeName   = cubeName;

        if (rank == 0)   // scalar: empty slice, bare-name Expression
        {
            trace.Slice      = Array.Empty<AxisSlice>();
            trace.Expression = trace.BuildPickerExpression();      // → bare CubeName (Part A5)
            return trace;
        }

        // Default slice: freq → X when present (S/Y/Z parameter cubes and freq-swept cubes), else the
        // first non-label axis; every other axis pinned at index 0. For an S cube [freq, i, j] (+ optional
        // swept prefix) this yields S(1,1) over frequency with the sweep pinned — the user promotes the
        // sweep to Family or repins i/j via the axis-role editor.
        trace.Slice =
            _plot.PlotType == PlotType.Surface3D &&
            SurfaceResolve.TryFindAngleAxes(cube, out int thetaDim, out int phiDim)
                ? BuildSurfaceSeedSlice(cube, thetaDim, phiDim)
                : BuildSeedSlice(cube);
        PinFirstLabelledNode(trace.Slice, cube, cubeName, entry.Data!);

        // First-add nicety on Rect: only COMPLEX cubes get an auto-transform (so they don't render
        // <invalid>); REAL cubes are shown raw — no annoying "mag". (Shared with the signal-switch path.)
        //
        // On a PATTERN plot it is not a nicety but the whole difference between a picture and a
        // refusal: the radius is decibels, so a trace born with no transform is either
        // <invalid> (a complex field) or a linear curve drawn against a dB scale (a real
        // intensity). See TraceRowViewModel.DefaultPatternTransform.
        trace.Transform = TraceRowViewModel.DefaultTransformFor(
            cube, _plot.PlotType, cubeName, HasPatternScale);

        trace.Expression = trace.BuildPickerExpression();
        return trace;
    }

    /// <summary>
    /// Beside a seeded S(1,1) on a Rect plot, S(2,1) in the same format: the transmission a two-port bench is
    /// usually run to see (a filter, an amplifier, a line). Only when the plot holds exactly that one seeded trace and
    /// its source has a second port; otherwise nothing is added.
    /// </summary>
    /// <returns>True when the trace was added.</returns>
    internal bool AddSeedTransmissionTrace()
    {
        if (_plot.PlotType != PlotType.Rect || _plot.Traces.Count != 1) return false;
        var first = _plot.Traces[0];
        Trace s21;
        if (first.IsCubeBound)
        {
            if (first.CubeName is not { } name || first.Slice is not { } slice
                || _library?.SelectedEntry?.Data is not { } ds || !ds.Contains(name)
                || !RfCore.Data.NetworkMetrics.IsNetworkParamCubeSpec(ds, name))
                return false;
            int iDim = Array.FindIndex(slice, a => a.AxisName == "i");
            int jDim = Array.FindIndex(slice, a => a.AxisName == "j");
            var cube = ds[name];
            if (iDim < 0 || jDim < 0 || iDim >= cube.Rank || cube.Axes[iDim].Length < 2
                || slice[iDim] is not { Role: AxisRole.PinToIndex, Index: 0 }
                || slice[jDim] is not { Role: AxisRole.PinToIndex, Index: 0 })
                return false;
            s21 = new Trace(first, incrementColorBy: 1, includeMarkers: false);
            var pinned = (AxisSlice[])slice.Clone();
            pinned[iDim] = pinned[iDim] with { Index = 1, Label = "" };
            pinned[jDim] = pinned[jDim] with { Index = 0, Label = "" };
            s21.Slice = pinned;
            s21.Expression = s21.BuildPickerExpression();
        }
        else
        {
            if (first.Data is not { IsEmpty: false } snp || snp.Ports < 2
                || first.Row != 0 || first.Col != 0)
                return false;
            s21 = new Trace(snp, MatrixType.S, 1, 0, first.YAxis);
            s21.SourceRef = first.SourceRef;
            s21.SourcePath = first.SourcePath;
        }
        FinishAddedTrace(s21);
        return true;
    }

    /// <summary>
    /// A seeded node axis is pinned to the first net the designer LABELLED (<c>__LabeledNodes</c>, beside the cube) rather
    /// than to index 0, which in a harmonic-balance run is often a device's internal node — one the trace card's own node
    /// list hides. Unchanged when the run recorded no labels or the cube has no node axis.
    /// </summary>
    private static void PinFirstLabelledNode(AxisSlice[] slice, DataCube cube, string cubeName, DataSet ds)
    {
        int dot = cubeName.IndexOf('.');
        string labelsCube = dot > 0 ? cubeName[..dot] + ".__LabeledNodes" : "__LabeledNodes";
        if (!ds.Contains(labelsCube) || ds[labelsCube] is not { Rank: 1 } ln || ln.Axes[0].Labels is not { Length: > 0 } names)
            return;
        for (int d = 0; d < slice.Length && d < cube.Rank; d++)
        {
            if (slice[d].AxisName != "node" || slice[d].Role != AxisRole.PinToIndex) continue;
            if (cube.Axes[d].Labels is not { } nodeLabels) return;
            foreach (var name in names)
                if (Array.IndexOf(nodeLabels, name) is var i and >= 0)
                {
                    slice[d] = slice[d] with { Index = i, Label = name };
                    return;
                }
            return;
        }
    }

    /// <summary>
    /// Adds a trace another trace's card made — a yield sensitivity's trials-per-bin series (brief-yield-8 R-ya8-2) —
    /// resolved and with its own card, exactly as Add Trace finishes one.
    /// </summary>
    internal TraceRowViewModel AddResolvedTrace(Trace trace)
    {
        if (trace.IsCubeBound)
            TraceResolve.ResolveCubeTrace(trace, Sources, _plot.PlotType, _plot.FreqUnits);
        _plot.Traces.Add(trace);
        _plot.Autoscale();
        var vm = new TraceRowViewModel(trace, this);
        Traces.Add(vm);
        RefreshAddCommand();
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
        return vm;
    }

    /// <summary>The plot this inspector edits.</summary>
    internal Plot Plot => _plot;

    public void RemoveTrace(TraceRowViewModel vm)
    {
        vm.UnsubscribeFromLibrary();
        _plot.Traces.Remove(vm.Trace);
        _plot.Autoscale();
        Traces.Remove(vm);
        OnPropertyChanged(nameof(IsSummaryTable));
        RefreshAddCommand();
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RebuildAndNotify()
    {
        foreach (var t in _plot.Traces) ResolveOrRebuild(t);
        _plot.Autoscale();
        RefreshLimitTexts();
        ApplyTrialSelection();
        foreach (var vm in Traces) vm.RefreshDescription();
        OnPropertyChanged(nameof(ShowSpecLinesToggle));
        OnPropertyChanged(nameof(ShowLoadpullReadControls));
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Reads the source DataSet's Z0 cube and stamps SourceZ0PerPort / SourceZ0IsUnusual
    /// on the trace.  No-op for cube-bound traces (handled by TrySetCubeData path).
    /// </summary>
    private void RefreshSourceZ0(Trace t, DataSourceLibraryViewModel? library)
    {
        if (library is null || t.SourcePath is null) return;

        var entry = library.Entries.FirstOrDefault(e =>
            string.Equals(e.FilePath, t.SourcePath, StringComparison.OrdinalIgnoreCase));

        if (entry is not null)
            TraceRowViewModel.StampSourceZ0OnTrace(t, entry);
    }

    // ---- Cube data resolution (Phase 7.2c-a) ----------------------------

    /// <summary>
    /// When a re-run changes a single-cube trace's bound cube to a different axis-name set OR a
    /// different axis ORDER (added/removed/reordered sweep axis), re-derive the slice from the trace's
    /// shape-independent spec text so the plot adopts the new dimensions. Re-parsing e.g. "Ids"
    /// against the new cube restores its natural default (a family when ≥2 axes are kept, innermost =
    /// X), instead of keeping a stale X or pinning a reappearing axis. t.Expression is left untouched
    /// so it stays shape-independent across reshapes. A pure value/point-count re-run (same names AND
    /// order) is skipped so the user's role choices and pins survive.
    /// </summary>
    private static void ReseedSliceIfCubeShapeChanged(Trace t, DataSourceLibraryViewModel? library)
    {
        if (t.Expression is not { } spec) return;                  // nothing shape-independent to re-derive from
        if (t.CubeName is null || t.Slice is null) return;         // multi-cube expr → handled by TraceExpression

        var entry = library?.Entries.FirstOrDefault(e =>
            string.Equals(e.FilePath, t.SourcePath, StringComparison.OrdinalIgnoreCase));
        var ds = entry?.Data;
        if (ds is null || !ds.Contains(t.CubeName)) return;

        var cube = ds[t.CubeName];
        // Compare axis NAMES in ORDER. The slice is always built in cube-axis order, so reordering a
        // parametric sweep inner↔outer is detected here even though the name SET is unchanged — that
        // reorder flips which axis is innermost (the default plot X). A value/point-count re-run keeps
        // the same names+order → skip and preserve the user's slice exactly.
        var cubeOrder  = cube.Axes.Select(a => a.Name);
        var sliceOrder = t.Slice.Select(s => s.AxisName);
        if (cubeOrder.SequenceEqual(sliceOrder, StringComparer.Ordinal)) return;

        // Structure or order changed. Re-parse the authored spec against the new cube — its Y half
        // only: the parser does not read "vs", and handed "Gain vs Pout" it refused the bare name and
        // fell through to the carry below.
        string ySpec = VersusSpec.TrySplit(spec, out var ySide, out _, out _) ? ySide : spec;
        if (CubeTraceSpecParser.TryParse(ySpec, ds, out var cn, out var sl, out var tf, out _)
            && sl is not null)
        {
            t.CubeName        = cn;
            t.Slice           = sl;
            t.Transform       = tf;
            t.InvalidSpecText = null;
            t.ExpressionError = null;
            // Deliberately do NOT regenerate t.Expression — it must stay shape-independent so the
            // next reshape re-parses the same authored text (e.g. bare "Ids" stays a family).
        }
        else
        {
            // Spec can't apply to the new shape (e.g. an explicitly pinned axis vanished) — best-effort carry.
            t.Slice      = TraceRowViewModel.BuildCarriedSliceFromCube(cube, t.Slice);
            t.Expression = t.BuildPickerExpression();
        }
    }

    /// <summary>
    /// Resolves a cube-bound trace's SourcePath+CubeName+Slice against the library and fills its
    /// points. Static so DataDisplayViewModel can call it during load before an inspector exists.
    ///
    /// <para>The resolution itself is <see cref="TraceResolve.ResolveCubeTrace"/> below the UI
    /// firewall (RND-4 R-rnd4-2); this is the library adapter around it, and is what makes
    /// <c>circuitrf render</c> resolve a trace the way this window does rather than the way a
    /// second implementation would.</para>
    /// </summary>
    internal static void TrySetCubeData(Trace t, DataSourceLibraryViewModel? library,
                                        PlotType plotType, FreqUnit freqUnit)
        => TraceResolve.ResolveCubeTrace(t, new LibraryDataSources(library), plotType, freqUnit);

    // ---- Where a trace's data comes from (RND-4's own seam) ------------------
    //
    //  A trace is re-resolved from its SOURCE on every edit, and until now the source was always the
    //  data-source LIBRARY — files on disk. A host that publishes its own DataSet and keeps no
    //  library (railRF's |Z| plot, which is a read-out of a design being edited) therefore had every
    //  one of its curves silently emptied the first time anything in this panel was touched: 425
    //  points to 0, no error, no message. It is the same seam `circuitrf render` already uses to
    //  resolve against the files a CALLER named rather than a library — IPlotDataSources, in
    //  CircuitRF.Render, with LibraryDataSources as the application's ordinary implementation.

    private IPlotDataSources? _sources;

    /// <summary>
    /// Where this inspector resolves a cube-bound trace from. The data-source library by default.
    /// </summary>
    private IPlotDataSources Sources => _sources ??= new LibraryDataSources(_library);

    /// <summary>
    /// Resolves against <paramref name="sources"/> instead of the data-source library.
    /// </summary>
    /// <remarks>
    /// For a host that owns its own results and keeps no library. It does NOT replace the library
    /// everywhere: the library still drives what an <c>Add trace</c> can be seeded from and what a
    /// source alias reads as — neither of which a fixed-trace-set plot has (see
    /// <see cref="Plot.IsFixedReadout"/>).
    /// </remarks>
    public void SetDataSources(IPlotDataSources sources) => _sources = sources;

    /// <summary>
    /// Re-derives one trace's geometry from its source — or, for an ANNOTATION trace, from the values
    /// it already carries.
    /// </summary>
    /// <remarks>
    /// <b>An annotation trace has no source to be re-resolved against.</b> A target ceiling and a
    /// frequency marker line are built by the plot's owner out of its own numbers and handed straight
    /// to <c>SetCubeData</c>; sending them round the library lookup would report them unresolvable
    /// and empty them. <c>BuildPath</c> re-derives their points from what they hold — which is
    /// exactly what is wanted, because it re-applies their <c>Transform</c>, and that is how a
    /// ceiling in ohms follows the curve it is judging into dB and back.
    /// </remarks>
    private void ResolveOrRebuild(Trace t)
    {
        if (t.IsAnnotation) { t.BuildPath(_plot.PlotType, _plot.FreqUnits); return; }

        if (t.IsCubeBound)
        {
            TraceResolve.ResolveCubeTrace(t, Sources, _plot.PlotType, _plot.FreqUnits);
            return;
        }

        // Keep per-port Z0 fresh on network-bound traces (handles in-place reload).
        RefreshSourceZ0(t, _library);
        t.BuildPath(_plot.PlotType, _plot.FreqUnits);
    }

    /// <summary>
    /// What an "add a trace" click was working from: the plot it lands on, how many traces are
    /// already there (the add path branches on it — clone the last, or seed from the source), and the
    /// selected source. That triple is the reported gesture, and no trail has ever carried it.
    /// </summary>
    private string? Seeding()
        => $"plot={_plot.PlotType} traces={_plot.Traces.Count} "
         + $"src='{TraceResolve.SafeFileName(_library?.SelectedDataSourceAbs)}'";

    /// <summary>
    /// Called when a trace's UseSecondaryAxis flag is toggled in place.
    /// Collection-Changed does not fire in this case, so we sync the
    /// secondary-axis state and viewport here explicitly.
    /// </summary>
    public void OnTraceSecondaryAxisChanged()
    {
        _plot.Axes.ShowSecondary = _plot.NeedsSecondary;
        // Always update viewport: moving a trace between axes shifts the left/right
        // trace counts, which changes the Rect margin widths.
        _plot.SetAxesViewport();
        _plot.Autoscale();
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Notify() => PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// A trace's pattern branch was flipped to the negative side of broadside — see
    /// <see cref="Trace.MirrorPatternAngle"/>. It moves POINTS, not framing, but it goes through
    /// <see cref="ApplyRadialChange"/> anyway: the mirrored branch doubles the drawn extent about
    /// the centre, and a window pinned to one quadrant would clip the half that just appeared.
    /// </summary>
    public void OnTracePatternMirrorChanged() => ApplyRadialChange();

    /// <summary>
    /// Forcibly re-frames the plot to the current data and redraws — called after a loadpull contour's
    /// frequency changed, so the Rect x/y axes snap to the new frequency's RecommendedBox (MXP/MXE region).
    /// Uses <c>force: true</c> like <c>AddContourTrace</c>, because a contour plot keeps autoscale off for
    /// a sticky view, so a non-forced Autoscale() would not re-frame.
    /// </summary>
    public void ForceRescaleAndNotify()
    {
        _plot.Autoscale(force: true);
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshAddCommand()
    {
        OnPropertyChanged(nameof(CanAddTrace));
        ((RelayCommand)AddTraceCommand).NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAddContourTrace));
        ((RelayCommand)AddContourTraceCommand).NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAddContourInCurrentMode));
        OnPropertyChanged(nameof(CanAddSummaryTrace));
        ((RelayCommand)AddSummaryTraceCommand).NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAutoFillSummary));
        ((RelayCommand)AutoFillSummaryCommand).NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(AddLoadpullTraceLabel));
        OnPropertyChanged(nameof(IsSummaryAddMode));
        OnPropertyChanged(nameof(IsSummaryTable));
    }

    /// <summary>
    /// True when the entry is a loadpull source eligible for a contour/summary trace. Recognition is
    /// shape-based and group-aware (<see cref="LoadpullRecognition"/>): a simulated LP <c>run.npy</c>
    /// (cubes under an <c>LP1</c> group) is accepted identically to an ingested flat <c>.spl</c>/
    /// <c>.lpcwave</c>. The source-kind fast path keeps measured files eligible even if their cube
    /// layout differs slightly from the canonical engine shape.
    /// </summary>
    private static bool IsLoadpullSource(DataSourceEntryViewModel e) =>
        e.Data is { } ds
        && (e.Kind is SourceKind.Spl or SourceKind.Lpcwave
            || LoadpullRecognition.IsLoadpull(ds));

    private void AddContourTrace()
    {
        var entry = _library?.SelectedEntry;
        if (entry?.Data is null) return;

        var placeholder = new SNP(new double[] { 1e9 }, 1);
        var trace = new Trace(placeholder, MatrixType.S, 0, 0, DependentVarFormat.Db);
        trace.SourceRef  = DataSourceRef.Selected;
        trace.SourcePath = _library!.SelectedDataSourceAbs;

        var plane = (_plot.PlotType is PlotType.Smith or PlotType.Polar)
            ? SurfacePlane.Gamma : SurfacePlane.Z;

        // §4: inherit colormap from the most-recent contour trace, or use the default.
        var lastContourColorMap = _plot.Traces
            .Select(t => t.ContourData)
            .OfType<ContourData>()
            .LastOrDefault()?.ColorMap ?? ContourColorMap.Bone;

        trace.ContourData = new ContourData
        {
            LevelMode       = ContourLevelMode.Count,
            ShowFill        = ContourDefaults.ShowFillDefault(plane),
            DisplayMxp      = true,
            DisplayMxe      = true,
            FadeLineOpacity = (plane == SurfacePlane.Gamma),
            ColorMap        = lastContourColorMap,          // §4
            DrawLabels      = (plane == SurfacePlane.Z),   // §13
            // brief-dd-loadpull-contour-ux-round8 §2: a Rect grid is far denser in data-space than
            // Smith/Polar, so it needs a wider label pitch than ContourData's 30.0 default. R8A §4.2:
            // the Γ world is the unit disc (longest closed polyline ≈ 2π ≈ 6.28), and 30.0 is 5× that
            // — the world-unit arc walk in ContourRenderer.DrawIsoLines never reached its first label
            // target, so NOT ONE label was ever drawn on a Smith/Polar contour. 0.35 places one label
            // per ~1.1 rad of a rim-scale ring — ~5-6 labels around a full circle, the density the
            // Rect default already achieves on its own axis.
            LabelSpacing = plane switch
            {
                SurfacePlane.Z     => 150.0,
                SurfacePlane.Gamma => 0.35,
                _                  => 30.0,
            },
        };

        _plot.Traces.Add(trace);
        Traces.Add(new TraceRowViewModel(trace, this));
        // Re-autoscale after RebuildContour() in the VM ctor has populated the grid.
        _plot.Autoscale(force: true);
        RefreshAddCommand();
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Adds a gain map (<see cref="GammaMap"/>) of <paramref name="metric"/> over the two-port at
    /// <paramref name="sourcePath"/>, at the plot's first marker frequency or the middle of the sweep — the Smith plot's
    /// Add Map menu. One edit, so one undo step; the trace card edits and removes it like any other trace.
    /// </summary>
    public void AddGammaMap(string sourcePath, string? sourceRef, SNP network, GammaMapMetric metric)
    {
        var trace = GammaMap.NewTrace(sourcePath, sourceRef, network, metric, GammaMap.DefaultFrequencyIndex(network, _plot));
        _plot.Traces.Add(trace);
        Traces.Add(new TraceRowViewModel(trace, this));
        RefreshAddCommand();
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddSummaryTrace()
    {
        var entry = _library?.SelectedEntry;
        if (entry?.Data is null) return;

        var placeholder = new SNP(new double[] { 1e9 }, 1);
        var trace = new Trace(placeholder, MatrixType.S, 0, 0, DependentVarFormat.Db);
        trace.SourceRef  = DataSourceRef.Selected;
        trace.SourcePath = _library!.SelectedDataSourceAbs;

        trace.SummaryColumn = new SummaryColumnData
        {
            Kind           = SummaryColumnKind.Metric,
            MetricName     = "Pout",
            FractionDigits = 1,
        };
        trace.ColumnWidth = trace.SummaryColumn.ColumnWidth > 0
            ? trace.SummaryColumn.ColumnWidth
            : _plot.ColumnWidth;

        _plot.Traces.Add(trace);
        Traces.Add(new TraceRowViewModel(trace, this));
        RebuildSummary();
        RefreshAddCommand();
        OnPropertyChanged(nameof(IsSummaryTable));
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Auto-fill standard column set (Phase 7.5e) ----------------------------

    /// <summary>True when a cube of the given canonical name exists in any group of the dataset.</summary>
    private static bool HasCube(DataSet ds, string name) =>
        ds.Groups.Any(g => ds.CubesIn(g).ContainsKey(name));

    /// <summary>
    /// True when the dataset carries harmonic-indexed load-termination cubes (GammaLoad2/ZLoad2/…),
    /// which the summary table does NOT use — it targets the fundamental (1f0) only (design decision 3).
    /// Presence-gated: returns false for every dataset the current importer produces (fundamental-only).
    /// Convention: harmonic-n cubes are named GammaLoad{n} or ZLoad{n} for n≥2 (trailing digit).
    /// </summary>
    private static bool HasHarmonicLoadCubes(DataSet ds)
    {
        foreach (var g in ds.Groups)
            foreach (var cubeName in ds.CubesIn(g).Keys)
            {
                if ((cubeName.StartsWith("GammaLoad", StringComparison.Ordinal)
                  || cubeName.StartsWith("ZLoad",     StringComparison.Ordinal))
                    && cubeName.Length > 0 && char.IsDigit(cubeName[^1]))
                    return true;
            }
        return false;
    }

    /// <summary>
    /// Replaces the table's summary columns with the standard performance set (design §4), in order,
    /// presence-gated against the dataset. Columns whose backing cube is absent are silently skipped.
    /// (Phase 7.5e.)
    /// </summary>
    private void AutoFillSummary()
    {
        var entry = _library?.SelectedEntry;
        if (entry?.Data is not { } ds) return;

        // Remove existing summary traces first (replace semantics).
        var existing = Traces.Where(vm => vm.Trace.IsSummaryColumn).ToList();
        foreach (var vm in existing)
        {
            vm.UnsubscribeFromLibrary();
            _plot.Traces.Remove(vm.Trace);
            Traces.Remove(vm);
        }

        // Build the standard set in order, presence-gated.
        void AddCol(SummaryColumnKind kind, string metricName, bool present)
        {
            if (!present) return;
            var placeholder = new SNP(new double[] { 1e9 }, 1);
            var trace = new Trace(placeholder, MatrixType.S, 0, 0, DependentVarFormat.Db);
            trace.SourceRef  = DataSourceRef.Selected;
            trace.SourcePath = _library!.SelectedDataSourceAbs;
            trace.SummaryColumn = new SummaryColumnData
            {
                Kind           = kind,
                MetricName     = metricName,
                FractionDigits = 1,
            };
            trace.ColumnWidth = _plot.ColumnWidth;
            _plot.Traces.Add(trace);
            Traces.Add(new TraceRowViewModel(trace, this));
        }

        // §4 standard order: VDD, Idq, Zsource, Zin, Zload, Power, Efficiency, Gain, AM/PM, IRL.
        AddCol(SummaryColumnKind.OperatingPoint, "BiasVLoad", HasCube(ds, "BiasVLoad"));
        AddCol(SummaryColumnKind.OperatingPoint, "BiasILoad", HasCube(ds, "BiasILoad"));
        AddCol(SummaryColumnKind.Zsource,        "",          HasCube(ds, "ZSource"));
        AddCol(SummaryColumnKind.Zin,            "",          HasCube(ds, "Zin_real") && HasCube(ds, "Zin_imag"));
        AddCol(SummaryColumnKind.Zload,          "",          HasCube(ds, "ZLoad"));
        AddCol(SummaryColumnKind.Metric,         "Pout_dBm",  HasCube(ds, "Pout_dBm"));
        AddCol(SummaryColumnKind.Metric,         "Efficiency",HasCube(ds, "Efficiency"));
        AddCol(SummaryColumnKind.Metric,         "Gt_dB",     HasCube(ds, "Gt_dB"));
        AddCol(SummaryColumnKind.Metric,         "AMPM_deg",  HasCube(ds, "AMPM_deg"));
        AddCol(SummaryColumnKind.Metric,         "IRL_dB",    HasCube(ds, "IRL_dB"));
        AddCol(SummaryColumnKind.Metric,         "IM3L_dBc",  HasCube(ds, "IM3L_dBc"));   // a two-tone run's
        AddCol(SummaryColumnKind.Metric,         "OIP3_dBm",  HasCube(ds, "OIP3_dBm"));

        RebuildSummary();
        RefreshAddCommand();
        OnPropertyChanged(nameof(IsSummaryTable));
        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
        PlotStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- RebuildSummary (Phase 7.5d keystone) ----------------------------------

    /// <summary>
    /// Recomputes the summary table's derived state: Plot.SummaryFreqs and each summary column's
    /// CellsReal/CellsComplex, read at the per-frequency MXP/MXE optimum using the table-wide
    /// compression and read mode. No-op when the plot is not a summary table. (Phase 7.5d.)
    /// </summary>
    // Keep the summary analysis picker (SummaryAvailableAnalyses + SummarySelectedAnalysis) in sync with
    // the recognized loadpull views and the group actually in use. Only mutates the collection when it
    // changes; syncs the selection under a suppress guard so it never re-triggers a rebuild.
    private void RebuildSummaryAnalysisList(IReadOnlyList<LoadpullRecognition.LoadpullView> views, string activeGroup)
    {
        var groups = views.Select(v => v.Group ?? "").ToList();

        // Suppress the selection callback across the ENTIRE mutation: the live ComboBox sets its
        // SelectedItem to null while the ItemsSource is being Cleared, which would otherwise re-enter
        // OnSummarySelectedAnalysisChanged → RebuildSummary → RebuildSummaryAnalysisList mid-loop and
        // double-add every analysis. (Save/restore so an outer suppress is honored.)
        bool prevSuppress = _suppressSummaryAnalysisSync;
        _suppressSummaryAnalysisSync = true;
        try
        {
            if (!groups.SequenceEqual(SummaryAvailableAnalyses, StringComparer.Ordinal))
            {
                SummaryAvailableAnalyses.Clear();
                foreach (var g in groups) SummaryAvailableAnalyses.Add(g);
                OnPropertyChanged(nameof(ShowSummaryAnalysisPicker));
            }
            SummarySelectedAnalysis = activeGroup;
        }
        finally { _suppressSummaryAnalysisSync = prevSuppress; }
    }

    public void RebuildSummary()
    {
        var summaryTraces = _plot.Traces.Where(t => t.IsSummaryColumn).ToList();
        if (summaryTraces.Count == 0)
        {
            SummaryResolve.Rebuild(_plot, null, "");
            PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
            return;
        }

        var entry = _library?.SelectedEntry;
        var ds    = entry?.Data;

        // Harmonic guard (Phase 7.5f): silently noted; summary uses fundamental only.
        // No UI warning seam available in this VM — the detection is the durable value.
        if (ds is not null && HasHarmonicLoadCubes(ds) && !_harmonicWarned)
            _harmonicWarned = true;

        // Group-aware: LP cubes may be top level (flat .spl) or under an analysis group (LP run.npy).
        // When more than one loadpull view exists, honor the user's chosen analysis (persisted on the
        // Plot); otherwise default to the first. Keep the analysis picker in sync with the views —
        // the picker is why the group is resolved HERE and handed down rather than inside
        // SummaryResolve: two derivations of one choice is how the table and the combo disagree.
        var lpViews = ds is null
            ? (IReadOnlyList<LoadpullRecognition.LoadpullView>)Array.Empty<LoadpullRecognition.LoadpullView>()
            : LoadpullRecognition.FindLoadpullViews(ds);
        string lpGroup = ContourResolve.GroupFor(lpViews, _plot.SummaryLoadpullGroup);
        if (ds is not null) RebuildSummaryAnalysisList(lpViews, lpGroup);

        if (SummaryResolve.Rebuild(_plot, ds, lpGroup))
            NotifySummaryColumnsCompression();

        PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
    }

    private void NotifySummaryColumnsCompression()
    {
        foreach (var vm in Traces)
            vm.RaiseSummaryCompressionChanged();
    }

}

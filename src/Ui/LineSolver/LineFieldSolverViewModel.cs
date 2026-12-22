using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RfCore;

namespace CircuitRF.Ui.LineSolver;

public sealed record RlgcRow(
    string FreqLabel,
    string ZOhms,
    string ModalZ,
    string Eeff,
    string ROhmM,
    string LNhM,
    string GSm,
    string CPfM,
    string AlphaCDbM,
    string AlphaDDbM,
    string AlphaTotDbM,
    string S21Db,
    string FreqGHz = "",
    string LossDbCm = "");

/// <summary>
/// View model for the standalone 2D PCB Line Field Solver window. Delegates all physics,
/// geometry construction, Goal Seek, sensitivity analysis, and `.ctech` extraction to
/// <see cref="LineSolverService"/> and <see cref="LineStructureCatalog"/> in <c>CircuitRF.Design</c>.
/// </summary>
public partial class LineFieldSolverViewModel : ObservableObject
{
    private const double MicronsPerMil = 25.4;

    private readonly Technology? _technology;
    private readonly PlotContainerViewModel _lossContainer;
    private readonly PlotContainerViewModel _impedanceContainer;
    private readonly PlotContainerViewModel _sparamContainer;
    private readonly PlotContainerViewModel _smithContainer;

    private CancellationTokenSource? _solveCts;
    private CancellationTokenSource? _auxCts;
    private bool _suppressAutoSolve;
    private int _solveGen;

    public LineFieldSolverViewModel(Technology? technology = null, LineStructureKind initialKind = LineStructureKind.CoatedMicrostrip1B)
    {
        _technology = technology;

        _lossContainer      = PlotHost.AddPlot(PlotType.Rect, FreqUnit.GHz, left: 0, top: 0, width: 640, height: 320);
        _impedanceContainer = PlotHost.AddPlot(PlotType.Rect, FreqUnit.GHz, left: 0, top: 0, width: 640, height: 320);
        _sparamContainer    = PlotHost.AddPlot(PlotType.Rect, FreqUnit.GHz, left: 0, top: 0, width: 640, height: 320);
        _smithContainer     = PlotHost.AddPlot(PlotType.Smith, FreqUnit.GHz, left: 0, top: 0, width: 420, height: 420);

        StackupPresets = new ObservableCollection<TechnologyStackupPreset>(
            LineSolverService.ExtractPresetsFromTechnology(technology));

        _suppressAutoSolve = true;
        var opened = LineStructureCatalog.Info(initialKind);
        SelectedStructure = opened.Kind >= LineStructureKind.SurfaceMicrostrip1B
            ? opened
            : LineStructureCatalog.Info(BaseKind(opened.Kind));
        Coating = opened.HasSolderMask && CanCoatKind(BaseKind(opened.Kind));
        ApplyParametersToInputs(LineStructureCatalog.DefaultParameters(initialKind));
        RebuildGeometryFields();
        GoalSeekTargetOhms = SelectedStructure.DefaultTargetOhms;
        _suppressAutoSolve = false;

        RefreshViaStub();
        SolveSynchronouslyForPreview();
    }

    // ── Static option lists ───────────────────────────────────────────────────────────────────

    /// <summary>The line list. Library names have no 1B-style suffix. An original row stays only when no library row has the same name.</summary>
    public static IReadOnlyList<LineStructureInfo> Structures { get; } = BuildStructureList();

    private static IReadOnlyList<LineStructureInfo> BuildStructureList()
    {
        var library = LineStructureCatalog.All
            .Where(i => i.Kind >= LineStructureKind.SurfaceMicrostrip1B)
            .ToList();
        var names = library.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var originals = LineStructureCatalog.All
            .Where(i => i.Kind < LineStructureKind.SurfaceMicrostrip1B
                        && i.Kind is not (LineStructureKind.CoatedMicrostrip or LineStructureKind.EdgeCoupledCoatedMicrostrip)
                        && !names.Contains(i.Name));
        return [.. originals, .. library];
    }

    public static IReadOnlyList<string> StructureGroups { get; } =
        ["All", .. LineStructureCatalog.All.Select(i => i.CategoryName).Distinct()];

    public static IReadOnlyList<CrossSectionUnit> Units { get; } =
        [CrossSectionUnit.Microns, CrossSectionUnit.Mils, CrossSectionUnit.Millimeters];

    public static IReadOnlyList<DielectricDispersionKind> DispersionModels { get; } =
        [DielectricDispersionKind.WidebandDebye, DielectricDispersionKind.Constant];

    public static IReadOnlyList<RoughnessModelKind> RoughnessModels { get; } =
    [
        RoughnessModelKind.CannonballHuray,
        RoughnessModelKind.HammerstadBekkadal,
        RoughnessModelKind.Gradient,
        RoughnessModelKind.Groisse,
        RoughnessModelKind.Smooth,
    ];

    public static IReadOnlyList<GoalSeekParameter> GoalSeekParameters { get; } =
    [
        GoalSeekParameter.TraceWidth,
        GoalSeekParameter.TraceSpacing,
        GoalSeekParameter.SubstrateHeight1,
        GoalSeekParameter.CoplanarGap,
    ];

    public static IReadOnlyList<string> ViaSignalingModes { get; } = ["NRZ (1 bit/sym)", "PAM4 (2 bits/sym)"];

    // ── Data Display plot host & containers ───────────────────────────────────────────────────

    public DataDisplayViewModel PlotHost { get; } =
        new(new DataSourceLibraryViewModel(), addEmptyPlot: false, selectEmptyPlot: false);

    public PlotContainerViewModel LossContainer      => _lossContainer;
    public PlotContainerViewModel ImpedanceContainer => _impedanceContainer;
    public PlotContainerViewModel SParamContainer    => _sparamContainer;
    public PlotContainerViewModel SmithContainer     => _smithContainer;

    public Plot LossPlot      => _lossContainer.PlotVM.Plot;
    public Plot ImpedancePlot => _impedanceContainer.PlotVM.Plot;
    public Plot SParamPlot    => _sparamContainer.PlotVM.Plot;
    public Plot SmithPlot     => _smithContainer.PlotVM.Plot;

    // ── Window header & stackup presets ───────────────────────────────────────────────────────

    public string Title => _technology is null
        ? "Line Field Solver — circuitRF"
        : $"Line Field Solver — {_technology.Name}";

    public ObservableCollection<TechnologyStackupPreset> StackupPresets { get; }
    public bool HasStackupPresets => StackupPresets.Count > 0;

    [ObservableProperty] private TechnologyStackupPreset? _selectedStackupPreset;

    partial void OnSelectedStackupPresetChanged(TechnologyStackupPreset? value)
    {
        if (value is null) return;
        _suppressAutoSolve = true;
        SelectedStructure = LineStructureCatalog.Info(value.Kind);
        ApplyParametersToInputs(value.Parameters);
        GoalSeekTargetOhms = SelectedStructure.DefaultTargetOhms;
        _suppressAutoSolve = false;
        UpdatePreviewGeometry();
        ScheduleSolve();
    }

    // ── Structure & display settings ──────────────────────────────────────────────────────────

    [ObservableProperty] private LineStructureInfo _selectedStructure = LineStructureCatalog.Info(LineStructureKind.CoatedMicrostrip1B);
    [ObservableProperty] private CrossSectionUnit  _displayUnit       = CrossSectionUnit.Microns;
    [ObservableProperty] private bool              _showDimensions    = true;
    [ObservableProperty] private bool              _showMesh          = false;
    [ObservableProperty] private bool              _showMixedMode     = true;

    public string UnitSuffix => DisplayUnit switch
    {
        CrossSectionUnit.Mils        => "mil",
        CrossSectionUnit.Millimeters => "mm",
        _                            => "µm",
    };

    public bool IsDifferential      => SelectedStructure?.IsDifferential ?? false;
    public bool HasTopGround        => SelectedStructure?.HasTopGround ?? false;
    public bool HasCoplanarGround   => SelectedStructure?.HasCoplanarGround ?? false;
    public bool HasH2               => SelectedStructure?.HasH2 ?? false;
    public bool HasH3               => SelectedStructure?.HasH3 ?? false;
    public bool HasSecondDielectric => SelectedStructure?.HasSecondDielectric ?? false;
    public bool HasThirdDielectric  => SelectedStructure?.HasThirdDielectric ?? false;
    public bool CanCoat => SelectedStructure is { } coat && CanCoatKind(coat.Kind);
    public bool HasSolderMask => (CanCoat && Coating) || (SelectedStructure?.InherentCoat ?? false);
    public bool HasSpacing          => SelectedStructure is { } space && space.IsDifferential && !space.HasBroadsideOffset
        && space.Kind != LineStructureKind.BroadsideCoupledStripline;
    public bool HasH4 => SelectedStructure?.HasH4 ?? false;
    public bool HasFourthDielectric => SelectedStructure?.HasFourthDielectric ?? false;
    public bool HasGroundStrips => SelectedStructure?.HasGroundStrips ?? false;
    public bool HasBroadsideOffset => SelectedStructure?.HasBroadsideOffset ?? false;
    public bool HasCutout => SelectedStructure?.HasCutout ?? false;
    public bool HasGapDielectric => SelectedStructure?.HasGapDielectric ?? false;
    public bool HasSecondCoat => SelectedStructure?.HasSecondCoat ?? false;
    public bool HasCoatC4 => SelectedStructure?.HasCoatC4 ?? false;

    [ObservableProperty] private string _structureGroup = "All";
    [ObservableProperty] private string _structureFind = "";

    public IReadOnlyList<LineStructureInfo> VisibleStructures
    {
        get
        {
            IEnumerable<LineStructureInfo> rows = Structures;
            if (!string.IsNullOrWhiteSpace(StructureGroup) && StructureGroup != "All")
                rows = rows.Where(i => i.CategoryName == StructureGroup);
            if (!string.IsNullOrWhiteSpace(StructureFind))
                rows = rows.Where(i => i.Name.Contains(StructureFind, StringComparison.OrdinalIgnoreCase));
            var list = rows.ToList();
            // The combo clears its selection when the current row leaves the list. Filtering
            // must not drop the line that is already drawn, or the next pick never loads.
            if (SelectedStructure is { } current && list.All(i => i.Kind != current.Kind))
                list.Insert(0, current);
            return list;
        }
    }

    partial void OnStructureGroupChanged(string value) => OnPropertyChanged(nameof(VisibleStructures));
    partial void OnStructureFindChanged(string value) => OnPropertyChanged(nameof(VisibleStructures));

    partial void OnSelectedStructureChanged(LineStructureInfo? oldValue, LineStructureInfo newValue)
    {
        // A filter or a group change can make the combo write a null selection. Put the
        // drawn structure back; a null here used to throw and leave later picks unloaded.
        if (newValue is null)
        {
            if (oldValue is not null)
                SelectedStructure = oldValue;
            return;
        }

        OnPropertyChanged(nameof(IsDifferential));
        OnPropertyChanged(nameof(HasTopGround));
        OnPropertyChanged(nameof(HasCoplanarGround));
        OnPropertyChanged(nameof(HasH2));
        OnPropertyChanged(nameof(HasH3));
        OnPropertyChanged(nameof(HasSecondDielectric));
        OnPropertyChanged(nameof(HasThirdDielectric));
        OnPropertyChanged(nameof(CanCoat));
        OnPropertyChanged(nameof(HasSolderMask));
        OnPropertyChanged(nameof(HasSpacing));
        OnPropertyChanged(nameof(HasH4));
        OnPropertyChanged(nameof(HasFourthDielectric));
        OnPropertyChanged(nameof(HasGroundStrips));
        OnPropertyChanged(nameof(HasBroadsideOffset));
        OnPropertyChanged(nameof(HasCutout));
        OnPropertyChanged(nameof(HasGapDielectric));
        OnPropertyChanged(nameof(HasSecondCoat));
        OnPropertyChanged(nameof(HasCoatC4));
        RebuildGeometryFields();

        // A stackup or setup load writes the structure first and the dimensions after.
        // Those callers redraw once the numbers are in. A pick from the list loads the
        // new defaults here and redraws immediately: the canvas draws ActiveProblem, and
        // waiting for Solve left the previous cross-section on screen.
        bool loadDefaults = !_suppressAutoSolve;
        if (loadDefaults)
        {
            _suppressAutoSolve = true;
            try
            {
                ApplyParametersToInputs(LineStructureCatalog.DefaultParameters(newValue.Kind));
                Coating = newValue.InherentCoat || (newValue.HasSolderMask && CanCoatKind(newValue.Kind));
                GoalSeekTargetOhms = newValue.DefaultTargetOhms;
            }
            finally
            {
                _suppressAutoSolve = false;
            }
        }
        UpdatePreviewGeometry();
        if (loadDefaults)
            ScheduleSolve();
    }

    partial void OnDisplayUnitChanged(CrossSectionUnit oldValue, CrossSectionUnit newValue)
    {
        double scale = MetersPerUnit(oldValue) / MetersPerUnit(newValue);
        _suppressAutoSolve = true;
        H1Disp = RoundUnit(H1Disp * scale);
        H2Disp = RoundUnit(H2Disp * scale);
        H3Disp = RoundUnit(H3Disp * scale);
        H4Disp = RoundUnit(H4Disp * scale);
        G1Disp = RoundUnit(G1Disp * scale);
        G2Disp = RoundUnit(G2Disp * scale);
        O1Disp = RoundUnit(O1Disp * scale);
        T2Disp = RoundUnit(T2Disp * scale);
        CgsDisp = RoundUnit(CgsDisp * scale);
        C4Disp = RoundUnit(C4Disp * scale);
        Cs1Disp = RoundUnit(Cs1Disp * scale);
        Cs2Disp = RoundUnit(Cs2Disp * scale);
        W1Disp = RoundUnit(W1Disp * scale);
        W2Disp = RoundUnit(W2Disp * scale);
        SDisp  = RoundUnit(SDisp  * scale);
        TDisp  = RoundUnit(TDisp  * scale);
        D1Disp = RoundUnit(D1Disp * scale);
        C1Disp = RoundUnit(C1Disp * scale);
        C2Disp = RoundUnit(C2Disp * scale);
        C3Disp = RoundUnit(C3Disp * scale);
        _suppressAutoSolve = false;
        OnPropertyChanged(nameof(UnitSuffix));
        RefreshGeometryFields();
    }

    partial void OnShowMixedModeChanged(bool value)
    {
        if (LastResult is not null) RebuildSParamPlot(LastResult);
    }

    // ── Geometry inputs (in active DisplayUnit) ───────────────────────────────────────────────

    [ObservableProperty] private double _h1Disp = 127.0;
    [ObservableProperty] private double _h2Disp = 200.0;
    [ObservableProperty] private double _h3Disp = 150.0;
    [ObservableProperty] private double _h4Disp = 150.0;
    [ObservableProperty] private double _g1Disp = 800.0;
    [ObservableProperty] private double _g2Disp = 780.0;
    [ObservableProperty] private double _o1Disp;
    [ObservableProperty] private double _t2Disp = 35.0;
    [ObservableProperty] private double _cgsDisp = 400.0;
    [ObservableProperty] private double _c4Disp = 20.0;
    [ObservableProperty] private double _cs1Disp = 25.0;
    [ObservableProperty] private double _cs2Disp = 18.0;
    [ObservableProperty] private double _cs3Disp = 20.0;
    [ObservableProperty] private double _csEr = 3.40;
    [ObservableProperty] private double _rEr = 3.66;
    [ObservableProperty] private double _w1Disp = 245.0;
    [ObservableProperty] private double _w2Disp = 225.0;
    [ObservableProperty] private double _sDisp  = 150.0;
    [ObservableProperty] private double _tDisp  = 35.0;
    [ObservableProperty] private double _d1Disp = 150.0;
    [ObservableProperty] private double _c1Disp = 25.0;
    [ObservableProperty] private double _c2Disp = 18.0;
    [ObservableProperty] private double _c3Disp = 20.0;

    // ── Dielectric & dispersion inputs ────────────────────────────────────────────────────────

    [ObservableProperty] private double _er1   = 3.66;
    [ObservableProperty] private double _tanD1 = 0.004;
    [ObservableProperty] private double _er2   = 3.66;
    [ObservableProperty] private double _tanD2 = 0.004;
    [ObservableProperty] private double _er3   = 3.66;
    [ObservableProperty] private double _tanD3 = 0.004;
    [ObservableProperty] private double _er4   = 3.66;
    [ObservableProperty] private double _tanD4 = 0.004;
    [ObservableProperty] private double _cEr   = 3.40;
    [ObservableProperty] private double _cTanD = 0.022;
    [ObservableProperty] private DielectricDispersionKind _dispersion = DielectricDispersionKind.WidebandDebye;
    [ObservableProperty] private double _refFreqGHz = 1.0;

    // ── Copper & surface roughness inputs ─────────────────────────────────────────────────────

    [ObservableProperty] private double             _conductivityMSm    = 58.0;
    [ObservableProperty] private RoughnessModelKind _roughnessModel     = RoughnessModelKind.CannonballHuray;
    [ObservableProperty] private double             _bottomRoughnessUm  = 2.5;
    [ObservableProperty] private double             _topRoughnessUm     = 1.0;
    [ObservableProperty] private double             _planeRoughnessUm   = 1.5;

    // ── Sweep & length settings ───────────────────────────────────────────────────────────────

    [ObservableProperty] private double _freqMinKHz             = 10_000.0;
    [ObservableProperty] private double _freqMaxGHz             = 40.0;
    [ObservableProperty] private int    _pointCount             = 81;
    [ObservableProperty] private double _lineLengthMm           = 50.0;
    [ObservableProperty] private bool   _enableInternalImpedance = true;

    // Trigger solve whenever any physical parameter changes.
    partial void OnH1DispChanged(double value) => OnInputChanged();
    partial void OnH2DispChanged(double value) => OnInputChanged();
    partial void OnH3DispChanged(double value) => OnInputChanged();
    partial void OnH4DispChanged(double value) => OnInputChanged();
    partial void OnG1DispChanged(double value) => OnInputChanged();
    partial void OnG2DispChanged(double value) => OnInputChanged();
    partial void OnO1DispChanged(double value) => OnInputChanged();
    partial void OnT2DispChanged(double value) => OnInputChanged();
    partial void OnCgsDispChanged(double value) => OnInputChanged();
    partial void OnC4DispChanged(double value) => OnInputChanged();
    partial void OnCs1DispChanged(double value) => OnInputChanged();
    partial void OnCs2DispChanged(double value) => OnInputChanged();
    partial void OnCs3DispChanged(double value) => OnInputChanged();
    partial void OnCsErChanged(double value) => OnInputChanged();
    partial void OnRErChanged(double value) => OnInputChanged();
    partial void OnW1DispChanged(double value) => OnInputChanged();
    partial void OnW2DispChanged(double value) => OnInputChanged();
    partial void OnSDispChanged(double value)  => OnInputChanged();
    partial void OnTDispChanged(double value)  => OnInputChanged();
    partial void OnD1DispChanged(double value) => OnInputChanged();
    partial void OnC1DispChanged(double value) => OnInputChanged();
    partial void OnC2DispChanged(double value) => OnInputChanged();
    partial void OnC3DispChanged(double value) => OnInputChanged();
    partial void OnEr1Changed(double value)    => OnInputChanged();
    partial void OnTanD1Changed(double value)  => OnInputChanged();
    partial void OnEr2Changed(double value)    => OnInputChanged();
    partial void OnTanD2Changed(double value)  => OnInputChanged();
    partial void OnEr3Changed(double value)    => OnInputChanged();
    partial void OnEr4Changed(double value)    => OnInputChanged();
    partial void OnTanD3Changed(double value)  => OnInputChanged();
    partial void OnTanD4Changed(double value)  => OnInputChanged();
    partial void OnCErChanged(double value)    => OnInputChanged();
    partial void OnCTanDChanged(double value)  => OnInputChanged();
    partial void OnDispersionChanged(DielectricDispersionKind value)
    {
        var choice = DispersionChoices.First(c => c.Kind == value);
        if (SelectedDispersion != choice) SelectedDispersion = choice;
        OnInputChanged();
    }

    partial void OnRefFreqGHzChanged(double value)
    {
        if (!_freqSync)
        {
            _freqSync = true;
            RefFreqDisp = value / (RefFreqUnitIndex == 0 ? 1e-3 : 1.0);
            _freqSync = false;
        }
        OnInputChanged();
    }
    partial void OnConductivityMSmChanged(double value) => OnInputChanged();
    partial void OnRoughnessModelChanged(RoughnessModelKind value)
    {
        var choice = RoughnessChoices.First(c => c.Kind == value);
        if (SelectedRoughness != choice) SelectedRoughness = choice;
        OnInputChanged();
    }
    partial void OnBottomRoughnessUmChanged(double value) => OnInputChanged();
    partial void OnTopRoughnessUmChanged(double value)    => OnInputChanged();
    partial void OnPlaneRoughnessUmChanged(double value)  => OnInputChanged();
    partial void OnFreqMinKHzChanged(double value)
    {
        if (!_freqSync)
        {
            _freqSync = true;
            FreqMinDisp = value / FreqUnitToKHz(FreqMinUnitIndex);
            _freqSync = false;
        }
        OnInputChanged();
    }

    partial void OnFreqMaxGHzChanged(double value)
    {
        if (!_freqSync)
        {
            _freqSync = true;
            FreqMaxDisp = value / FreqUnitToGHz(FreqMaxUnitIndex);
            _freqSync = false;
        }
        OnInputChanged();
    }
    partial void OnPointCountChanged(int value)    => OnInputChanged();
    partial void OnLineLengthMmChanged(double value) => OnInputChanged();
    partial void OnEnableInternalImpedanceChanged(bool value) => OnInputChanged();

    private void OnInputChanged()
    {
        if (_suppressAutoSolve) return;
        RefreshW2Warning();
        UpdatePreviewGeometry();
        ScheduleSolve();
    }

    // ── Live geometry + KPIs + tables ─────────────────────────────────────────────────────────

    [ObservableProperty] private LineStructureParameters   _activeParameters = LineStructureCatalog.DefaultParameters(LineStructureKind.CoatedMicrostrip);
    [ObservableProperty] private CrossSectionProblem?      _activeProblem;
    [ObservableProperty] private IReadOnlyList<EmSegment>? _previewSegments;
    [ObservableProperty] private LineSolverResult?         _lastResult;

    [ObservableProperty] private bool    _isSolving;
    [ObservableProperty] private string  _statusText        = "Ready";
    [ObservableProperty] private double? _solvedZOhms;
    [ObservableProperty] private double? _solvedEeff;

    [ObservableProperty] private string _primaryZLabel     = "Z0 (1 GHz)";
    [ObservableProperty] private string _primaryZValue     = "—";
    [ObservableProperty] private string _secondaryZSubtext = "";
    [ObservableProperty] private string _eeffValue         = "—";
    [ObservableProperty] private string _delayValue        = "—";
    [ObservableProperty] private string _loss10GHzValue    = "—";
    [ObservableProperty] private string _lossBreakdownText = "";
    [ObservableProperty] private string _solverStatsText   = "";

    public ObservableCollection<RlgcRow> RlgcRows { get; } = [];

    // ── Goal Seek state ───────────────────────────────────────────────────────────────────────

    [ObservableProperty] private double            _goalSeekTargetOhms = 50.0;
    [ObservableProperty] private GoalSeekParameter _goalSeekParameter  = GoalSeekParameter.TraceWidth;
    [ObservableProperty] private double            _goalSeekFreqGHz    = 1.0;
    [ObservableProperty] private string            _goalSeekStatus     = "";

    [RelayCommand]
    private async Task RunGoalSeekAsync()
    {
        _auxCts?.Cancel();
        _auxCts = new CancellationTokenSource();
        var ct = _auxCts.Token;
        var req = BuildRequest();
        double target = GoalSeekTargetOhms;
        var param = GoalSeekParameter;
        double fHz = Math.Max(GoalSeekFreqGHz, 1e-6) * 1e9;

        GoalSeekStatus = $"Solving for {target:F2} Ω…";
        IsSolving = true;
        try
        {
            var gs = await Task.Run(() => LineSolverService.GoalSeek(req, param, target, fHz, ct: ct), ct);
            if (ct.IsCancellationRequested) return;
            if (gs.Converged)
            {
                _suppressAutoSolve = true;
                ApplyParametersToInputs(gs.UpdatedParameters);
                _suppressAutoSolve = false;
                GoalSeekStatus = $"Converged in {gs.Iterations} evals: {param} = {LineCrossSectionRenderer.Fmt(gs.ParameterValueM, DisplayUnit)} → {gs.AchievedOhms:F2} Ω";
                ScheduleSolve(immediate: true);
            }
            else
            {
                GoalSeekStatus = gs.RefusalReason ?? $"Did not converge (best {gs.AchievedOhms:F2} Ω).";
            }
        }
        catch (OperationCanceledException) { }
        finally { IsSolving = false; }
    }

    // ── Sensitivity / Tolerance Corner state ──────────────────────────────────────────────────

    [ObservableProperty] private double _sensitivityFreqGHz = 1.0;
    [ObservableProperty] private string _sensitivitySummary = "Press 'Run Tolerance Sweep' to compute manufacturing RSS & worst-case corners.";
    public ObservableCollection<SensitivityItem> SensitivityItems { get; } = [];

    [RelayCommand]
    private async Task RunSensitivityAsync()
    {
        _auxCts?.Cancel();
        _auxCts = new CancellationTokenSource();
        var ct = _auxCts.Token;
        var req = BuildRequest();
        double fHz = Math.Max(SensitivityFreqGHz, 1e-6) * 1e9;

        SensitivitySummary = "Evaluating ± manufacturing corners…";
        ResponseView = LineSolverView.Tolerance;
        IsSolving = true;
        try
        {
            var rep = await Task.Run(() => LineSolverService.AnalyzeSensitivity(req, fHz, ct: ct), ct);
            if (ct.IsCancellationRequested) return;
            SensitivityItems.Clear();
            foreach (var it in rep.Items) SensitivityItems.Add(it);
            SensitivitySummary =
                $"Nominal: {rep.NominalZOhms:F2} Ω  |  RSS band: {rep.RssMinusOhms:F2} – {rep.RssPlusOhms:F2} Ω (±{0.5 * (rep.RssPlusOhms - rep.RssMinusOhms):F2} Ω)  |  Worst-case: {rep.WorstMinOhms:F2} – {rep.WorstMaxOhms:F2} Ω";
        }
        catch (OperationCanceledException) { }
        finally { IsSolving = false; }
    }

    // ── Via Stub Check state ──────────────────────────────────────────────────────────────────

    [ObservableProperty] private double _viaStubLengthMm    = 0.80;
    [ObservableProperty] private double _viaStubEr          = 3.66;
    [ObservableProperty] private double _viaBitRateGbps     = 28.0;
    [ObservableProperty] private int    _viaSignalingIndex  = 0;
    [ObservableProperty] private string _viaStubResonance   = "—";
    [ObservableProperty] private string _viaStubVerdict     = "";
    [ObservableProperty] private bool   _viaStubIsGo        = true;
    [ObservableProperty] private bool   _viaStubIsBad       = false;

    partial void OnViaStubLengthMmChanged(double value)   => RefreshViaStub();
    partial void OnViaStubErChanged(double value)         => RefreshViaStub();
    partial void OnViaBitRateGbpsChanged(double value)    => RefreshViaStub();
    partial void OnViaSignalingIndexChanged(int value)    => RefreshViaStub();

    private void RefreshViaStub()
    {
        double bitsPerSym = ViaSignalingIndex == 1 ? 2.0 : 1.0;
        var res = LineSolverService.CheckViaStub(ViaStubLengthMm * 1e-3, ViaStubEr, ViaBitRateGbps, bitsPerSym);
        ViaStubResonance = $"{res.ResonantFreqHz * 1e-9:F2} GHz  (Nyquist {res.NyquistFreqHz * 1e-9:F1} GHz, ratio {res.RatioToNyquist:F2}×)";
        ViaStubVerdict   = res.Summary;
        ViaStubIsGo      = res.Status == ViaStubStatus.Go;
        ViaStubIsBad     = res.Status == ViaStubStatus.BackdrillRequired;
    }

    // ── Commands & Lifecycle ──────────────────────────────────────────────────────────────────

    [RelayCommand]
    private void SolveNow() => ScheduleSolve(immediate: true);

    [RelayCommand]
    private void ResetDefaults()
    {
        _suppressAutoSolve = true;
        ApplyParametersToInputs(LineStructureCatalog.DefaultParameters(SelectedStructure.Kind));
        GoalSeekTargetOhms = SelectedStructure.DefaultTargetOhms;
        _suppressAutoSolve = false;
        UpdatePreviewGeometry();
        ScheduleSolve(immediate: true);
    }

    public void Cancel()
    {
        _solveCts?.Cancel();
        _auxCts?.Cancel();
    }

    // ── Core solve pipeline ───────────────────────────────────────────────────────────────────

    private void UpdatePreviewGeometry()
    {
        // Drop the previous solve's mesh, field, and impedance badge. Those belong to
        // the structure that was on screen, and leaving them up made the new pick look
        // unfinished until Solve returned.
        _solveGen++;
        var p = BuildParameters();
        ActiveParameters = p;
        ActiveProblem = LineStructureCatalog.BuildProblem(SolveKind(), p);
        PreviewSegments = null;
        FieldMap = null;
        SolvedZOhms = null;
        SolvedEeff = null;
    }

    private void SolveSynchronouslyForPreview()
    {
        UpdatePreviewGeometry();
        var req = BuildRequest();
        var res = LineSolverService.Solve(req);
        ApplyResult(res);
    }

    private void ScheduleSolve(bool immediate = false)
    {
        _solveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _solveCts = cts;
        int gen = ++_solveGen;
        var req = BuildRequest();

        _ = Task.Run(async () =>
        {
            try
            {
                if (!immediate) await Task.Delay(120, cts.Token);
                Dispatcher.UIThread.Post(() => { IsSolving = true; StatusText = "Solving…"; });
                var sw = System.Diagnostics.Stopwatch.StartNew();
                // A number before the sweep finishes. Skipped when this solve reuses the last field
                // solution (a length change), which is already faster than the quick path.
                if (!ReusesLastFields(req))
                {
                    var quick = LineSolverService.QuickImpedance(req, 1e9, cts.Token);
                    if (cts.Token.IsCancellationRequested) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (cts.Token.IsCancellationRequested || gen != _solveGen) return;
                        PrimaryZValue = $"{quick.Z0:F2} Ω";
                        EeffValue = $"{quick.Eeff:F3}";
                        StatusText = "Static impedance ready — finishing the sweep…";
                    });
                }
                var res = LineSolverService.Solve(req, cts.Token);
                sw.Stop();
                if (cts.Token.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (cts.Token.IsCancellationRequested || gen != _solveGen) return;
                    _lastSolved = req;
                    ApplyResult(res);
                    StatusText = res.FromCache
                        ? $"S-parameters updated in {sw.ElapsedMilliseconds} ms — the field solution was reused"
                        : $"Solved in {sw.ElapsedMilliseconds} ms ({res.Solve.BemSegmentCount} segments, {res.Solve.BemMatrixFills} factorisations)";
                    IsSolving = false;
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    StatusText = $"Solve error: {ex.Message}";
                    IsSolving = false;
                });
            }
        });
    }

    private void ApplyResult(LineSolverResult res)
    {
        // A solve that finished after the list moved on would put the previous
        // cross-section back until the next Solve.
        if (res.Kind != SolveKind()) return;
        LastResult = res;
        ActiveParameters = res.Parameters;
        ActiveProblem = res.Problem;
        PreviewSegments = res.Solve.PreviewSegments;

        var info = LineStructureCatalog.Info(res.Kind);
        var pts = res.Solve.Points;
        var pt1G = NearestPoint(pts, 1.0e9);
        var pt10G = NearestPoint(pts, 10.0e9);

        SolvedZOhms = pt1G.ZMag;
        SolvedEeff = pt1G.Eeff;

        PrimaryZLabel = info.IsDifferential ? "Zdiff (1 GHz)" : "Z0 (1 GHz)";
        PrimaryZValue = $"{pt1G.ZMag:F2} Ω";
        SecondaryZSubtext = info.IsDifferential
            ? $"Zodd {pt1G.ZOdd:F2} Ω · Zeven {pt1G.ZEven:F2} Ω · Zcomm {pt1G.ZComm:F2} Ω"
            : res.ClosedFormZ0Ohms is { } cf
                ? $"{res.ClosedFormName}: {cf:F2} Ω (Δ {pt1G.ZMag - cf:+0.00;-0.00} Ω)"
                : $"Static TEM: {res.Solve.StaticZ0:F2} Ω";

        EeffValue = info.IsDifferential
            ? $"{pt1G.Eeff:F3} / {pt1G.EeffEven:F3}"
            : $"{pt1G.Eeff:F3}";

        DelayValue = $"{pt1G.DelaySPerM * 1e9:F2} ps/mm";
        Loss10GHzValue = $"{pt10G.AlphaTotalDbPerM * 0.01:F3} dB/cm";
        LossBreakdownText = $"αc {pt10G.AlphaConductorDbPerM * 0.01:F3} + αd {pt10G.AlphaDielectricDbPerM * 0.01:F3} dB/cm @ {pt10G.FreqHz * 1e-9:F1} GHz";
        SolverStatsText = $"{res.Solve.BemSegmentCount} segments · {res.Solve.BemMatrixFills} factorisations · asymmetry {res.Solve.AsymmetryResidual:P2}";

        RebuildRlgcTable(pts, info.IsDifferential);
        RefreshFieldMap();
        RebuildLossPlot(res);
        RebuildImpedancePlot(res);
        RebuildSParamPlot(res);
    }

    private void RebuildRlgcTable(IReadOnlyList<LineFieldPoint> pts, bool diff)
    {
        RlgcRows.Clear();
        foreach (var pt in pts)
        {
            double s21Db = 20.0 * Math.Log10(Math.Max((diff ? pt.Sdd21 : pt.S21).Magnitude, 1e-15));
            RlgcRows.Add(new RlgcRow(
                FreqLabel:   FormatFreq(pt.FreqHz),
                ZOhms:       $"{pt.ZMag:F2}",
                ModalZ:      diff ? $"{pt.ZOdd:F1} / {pt.ZEven:F1}" : $"{pt.Zc.Real:F2} {pt.Zc.Imaginary:+0.00;-0.00}j",
                Eeff:        $"{pt.Eeff:F3}",
                ROhmM:       $"{pt.RPerM:F2}",
                LNhM:        $"{pt.LPerM * 1e9:F2}",
                GSm:         $"{pt.GPerM:G3}",
                CPfM:        $"{pt.CPerM * 1e12:F2}",
                AlphaCDbM:   $"{pt.AlphaConductorDbPerM:F2}",
                AlphaDDbM:   $"{pt.AlphaDielectricDbPerM:F2}",
                AlphaTotDbM: $"{pt.AlphaTotalDbPerM:F2}",
                S21Db:       $"{s21Db:F2}",
                FreqGHz:     $"{pt.FreqHz * 1e-9:F2}",
                LossDbCm:    $"{pt.AlphaTotalDbPerM * 0.01:F3}"));
        }
    }

    private void RebuildLossPlot(LineSolverResult res)
    {
        var pts = res.Solve.Points;
        var f = pts.Select(p => p.FreqHz).ToArray();
        var aTot = pts.Select(p => p.AlphaTotalDbPerM).ToArray();
        var aCond = pts.Select(p => p.AlphaConductorDbPerM).ToArray();
        var aDiel = pts.Select(p => p.AlphaDielectricDbPerM).ToArray();

        LossPlot.Traces.Clear();
        AddRealTrace(LossPlot, f, aTot,  0, "α total (dB/m)");
        AddRealTrace(LossPlot, f, aCond, 1, "α conductor (dB/m)");
        AddRealTrace(LossPlot, f, aDiel, 2, "α dielectric (dB/m)");
        if (_pinned is { } pin)
        {
            AddRealTrace(LossPlot, pin.F, pin.ATot,  3, "α total, pinned", LineType.Dashed);
            AddRealTrace(LossPlot, pin.F, pin.ACond, 4, "α conductor, pinned", LineType.Dashed);
            AddRealTrace(LossPlot, pin.F, pin.ADiel, 5, "α dielectric, pinned", LineType.Dashed);
        }
        LossPlot.CustomTitleOn = true;
        LossPlot.CustomTitle = "Attenuation (dB/m)";
        Frame(LossPlot);
        _lossContainer.OnPlotChanged(this, EventArgs.Empty);
        _lossContainer.RequestPlotRedraw();
    }

    private void RebuildImpedancePlot(LineSolverResult res)
    {
        bool diff = LineStructureCatalog.Info(res.Kind).IsDifferential;
        var pts = res.Solve.Points;
        var f = pts.Select(p => p.FreqHz).ToArray();

        ImpedancePlot.Traces.Clear();
        AddRealTrace(ImpedancePlot, f, pts.Select(p => p.ZMag).ToArray(), 0, diff ? "|Zdiff| (Ω)" : "|Z0| (Ω)");
        if (diff)
        {
            AddRealTrace(ImpedancePlot, f, pts.Select(p => p.ZOdd).ToArray(),  1, "Zodd (Ω)");
            AddRealTrace(ImpedancePlot, f, pts.Select(p => p.ZEven).ToArray(), 2, "Zeven (Ω)");
        }
        else
        {
            AddRealTrace(ImpedancePlot, f, pts.Select(p => p.Zc.Real).ToArray(), 3, "Re(Z0) (Ω)");
        }
        if (_pinned is { } pin)
            AddRealTrace(ImpedancePlot, pin.F, pin.Z, 3, (diff ? "|Zdiff|, pinned" : "|Z0|, pinned"), LineType.Dashed);
        ImpedancePlot.CustomTitleOn = true;
        ImpedancePlot.CustomTitle = diff ? "Differential and modal impedance (Ω)" : "Characteristic impedance (Ω)";
        Frame(ImpedancePlot);
        _impedanceContainer.OnPlotChanged(this, EventArgs.Empty);
        _impedanceContainer.RequestPlotRedraw();
    }

    private void RebuildSParamPlot(LineSolverResult res)
    {
        bool diff = LineStructureCatalog.Info(res.Kind).IsDifferential;
        SParamPlot.Traces.Clear();

        void AddS(SNP snp, int row, int col, int colorIdx, string label)
        {
            int idx = TraceProperties.LineColorOrder[colorIdx % TraceProperties.LineColorOrder.Length];
            var t = new Trace(snp, MatrixType.S, row, col, DependentVarFormat.Db, false,
                new TraceProperties { LineColorIndex = idx, MarkerColorIndex = idx, FillColorIndex = idx, Custom = false })
                { Label = label };
            t.BuildPath(PlotType.Rect, SParamPlot.FreqUnits);
            SParamPlot.Traces.Add(t);
        }

        if (diff && ShowMixedMode && res.Solve.MixedModeSnp is { } mm)
        {
            AddS(mm, 1, 0, 0, "Sdd21");
            AddS(mm, 0, 0, 1, "Sdd11");
            AddS(mm, 3, 2, 2, "Scc21");
            AddS(mm, 2, 0, 4, "Scd11");
            SParamPlot.CustomTitle = $"Mixed-Mode S-Parameters (L = {res.Parameters.LineLengthM * 1e3:F1} mm)";
        }
        else if (diff)
        {
            var se = res.Solve.SingleEndedSnp;
            AddS(se, 1, 0, 0, "S21 (Thru)");
            AddS(se, 0, 0, 1, "S11 (Return)");
            AddS(se, 2, 0, 2, "S31 (NEXT)");
            AddS(se, 3, 0, 4, "S41 (FEXT)");
            SParamPlot.CustomTitle = $"Single-Ended 4-Port S-Parameters (L = {res.Parameters.LineLengthM * 1e3:F1} mm)";
        }
        else
        {
            var se = res.Solve.SingleEndedSnp;
            AddS(se, 1, 0, 0, "S21 (Insertion)");
            AddS(se, 0, 0, 1, "S11 (Return)");
            SParamPlot.CustomTitle = $"2-Port S-Parameters (L = {res.Parameters.LineLengthM * 1e3:F1} mm)";
        }

        SParamPlot.CustomTitleOn = true;
        Frame(SParamPlot);
        _sparamContainer.OnPlotChanged(this, EventArgs.Empty);
        _sparamContainer.RequestPlotRedraw();

        FillSmith(res, diff);
    }

    private void FillSmith(LineSolverResult res, bool diff)
    {
        SmithPlot.Traces.Clear();
        void Add(SNP snp, int row, int col, int colorIdx, string label)
        {
            int idx = TraceProperties.LineColorOrder[colorIdx % TraceProperties.LineColorOrder.Length];
            var t = new Trace(snp, MatrixType.S, row, col, DependentVarFormat.Mag, false,
                new TraceProperties { LineColorIndex = idx, MarkerColorIndex = idx, FillColorIndex = idx, Custom = false })
                { Label = label };
            t.BuildPath(PlotType.Smith, SmithPlot.FreqUnits);
            SmithPlot.Traces.Add(t);
        }

        if (diff && ShowMixedMode && res.Solve.MixedModeSnp is { } mm)
        {
            Add(mm, 0, 0, 1, "Sdd11");
            Add(mm, 2, 2, 2, "Scc11");
            SmithPlot.CustomTitle = $"Mixed mode, L = {res.Parameters.LineLengthM * 1e3:F1} mm";
        }
        else
        {
            var se = res.Solve.SingleEndedSnp;
            Add(se, 0, 0, 1, "S11");
            if (diff) Add(se, 2, 2, 2, "S33");
            SmithPlot.CustomTitle = $"S11, L = {res.Parameters.LineLengthM * 1e3:F1} mm";
        }
        SmithPlot.CustomTitleOn = true;
        SmithPlot.Autoscale(force: true);
        _smithContainer.OnPlotChanged(this, EventArgs.Empty);
        _smithContainer.RequestPlotRedraw();
    }

    /// <summary>Linear frequency, with the curves inset from the frame rather than sitting on it.</summary>
    private static void Frame(Plot plot)
    {
        plot.SetXScale(AxisScale.Linear);
        plot.Autoscale(force: true);
        var w = plot.Axes.Window;
        if (!(w.Width > 0) || !(w.Height > 0)) return;
        double py = w.Height * 0.16;
        double px = w.Width * 0.03;
        plot.Axes.Window = new PlotRect(Math.Max(0, w.X - px), w.Y - py, w.Width + px + Math.Min(px, w.X), w.Height + 2 * py);
    }

    private static void AddRealTrace(Plot plot, double[] freqsHz, double[] values, int colorIdx, string label,
                                     LineType line = LineType.Solid)
    {
        int idx = TraceProperties.LineColorOrder[colorIdx % TraceProperties.LineColorOrder.Length];
        var t = new Trace(new SNP([1e9], 1), MatrixType.S, 0, 0, DependentVarFormat.Real, secondaryAxis: false,
            new TraceProperties { LineColorIndex = idx, MarkerColorIndex = idx, FillColorIndex = idx, LineType = line, Custom = false })
        {
            Label = label,
            CubeName = label,
            Expression = label,
            QuantityName = label,
        };
        t.SetCubeData(freqsHz, null, values, "freq", "Hz", PlotType.Rect, plot.FreqUnits, transformBaked: true);
        plot.Traces.Add(t);
    }

    // ── Parameter marshaling ──────────────────────────────────────────────────────────────────

    private static LineStructureKind BaseKind(LineStructureKind kind) => kind switch
    {
        LineStructureKind.CoatedMicrostrip => LineStructureKind.SurfaceMicrostrip,
        LineStructureKind.EdgeCoupledCoatedMicrostrip => LineStructureKind.EdgeCoupledSurfaceMicrostrip,
        _ => kind,
    };

    private static bool CanCoatKind(LineStructureKind kind) => BaseKind(kind) is
        LineStructureKind.SurfaceMicrostrip or LineStructureKind.EdgeCoupledSurfaceMicrostrip
        or LineStructureKind.CoatedCpwg or LineStructureKind.EdgeCoupledCpwg;

    private LineStructureKind SolveKind()
    {
        var kind = BaseKind(SelectedStructure.Kind);
        if (!Coating) return kind;
        return kind switch
        {
            LineStructureKind.SurfaceMicrostrip => LineStructureKind.CoatedMicrostrip,
            LineStructureKind.EdgeCoupledSurfaceMicrostrip => LineStructureKind.EdgeCoupledCoatedMicrostrip,
            _ => kind,
        };
    }

    private LineSolverRequest BuildRequest() => new(
        Kind: SolveKind(),
        Parameters: BuildParameters(),
        FreqMinHz: Math.Max(FreqMinKHz, 0.1) * 1e3,
        FreqMaxHz: Math.Max(FreqMaxGHz, 0.1) * 1e9,
        PointCount: Math.Clamp(PointCount, 11, 401),
        LogSpacing: true);

    private LineStructureParameters BuildParameters()
    {
        double m = MetersPerUnit(DisplayUnit);
        var rBot = new RoughnessSpec(RoughnessModel, Math.Max(BottomRoughnessUm, 0.0) * 1e-6);
        var rTop = new RoughnessSpec(RoughnessModel, Math.Max(TopRoughnessUm, 0.0) * 1e-6);
        var rPln = new RoughnessSpec(RoughnessModel, Math.Max(PlaneRoughnessUm, 0.0) * 1e-6);
        var rSide = new RoughnessSpec(
            RoughnessModel == RoughnessModelKind.Smooth ? RoughnessModelKind.Smooth : RoughnessModelKind.HammerstadBekkadal,
            Math.Max(0.5 * TopRoughnessUm, 0.0) * 1e-6);

        return new LineStructureParameters
        {
            H1 = Math.Max(H1Disp * m, 1e-6),
            H2 = Math.Max(H2Disp * m, 1e-6),
            H3 = Math.Max(H3Disp * m, 1e-6),
            H4 = Math.Max(H4Disp * m, 1e-6),
            G1 = Math.Max(G1Disp * m, 2e-6),
            G2 = Math.Max(G2Disp * m, 2e-6),
            O1 = O1Disp * m,
            T2 = Math.Max(T2Disp * m, 0.5e-6),
            Cgs1 = Math.Max(CgsDisp * m, 2e-6),
            C4 = HasSolderMask ? Math.Max(C4Disp * m, 0.0) : 0.0,
            Cs1 = HasSecondCoat ? Math.Max(Cs1Disp * m, 0.0) : 0.0,
            Cs2 = HasSecondCoat ? Math.Max(Cs2Disp * m, 0.0) : 0.0,
            Cs3 = HasSecondCoat ? Math.Max(Cs3Disp * m, 0.0) : 0.0,
            CsEr = Math.Max(CsEr, 1.0),
            REr = Math.Max(REr, 1.0),
            W1 = Math.Max(W1Disp * m, 2e-6),
            W2 = Math.Max(W2Disp * m, 1e-6),
            S  = Math.Max(SDisp  * m, 2e-6),
            T  = Math.Max(TDisp  * m, 0.5e-6),
            D1 = Math.Max(D1Disp * m, 2e-6),
            C1 = HasSolderMask ? Math.Max(C1Disp * m, 0.0) : 0.0,
            C2 = HasSolderMask ? Math.Max(C2Disp * m, 0.0) : 0.0,
            C3 = HasSolderMask ? Math.Max(C3Disp * m, 0.0) : 0.0,
            Er1 = Math.Max(Er1, 1.0),
            TanD1 = Math.Max(TanD1, 0.0),
            Er2 = Math.Max(Er2, 1.0),
            TanD2 = Math.Max(TanD2, 0.0),
            Er3 = Math.Max(Er3, 1.0),
            TanD3 = Math.Max(TanD3, 0.0),
            Er4 = Math.Max(Er4, 1.0),
            TanD4 = Math.Max(TanD4, 0.0),
            CEr = Math.Max(CEr, 1.0),
            CTanD = Math.Max(CTanD, 0.0),
            Dispersion = Dispersion,
            RefFreqHz = Math.Max(RefFreqGHz, 1e-4) * 1e9,
            ConductivitySm = Math.Max(ConductivityMSm, 0.1) * 1e6,
            BottomRoughness = rBot,
            TopRoughness = rTop,
            SidewallRoughness = rSide,
            PlaneRoughness = rPln,
            LineLengthM = Math.Max(LineLengthMm, 0.1) * 1e-3,
            EnableInternalImpedance = EnableInternalImpedance,
            EtchFactor = 0.0,
        };
    }

    private void ApplyParametersToInputs(LineStructureParameters p)
    {
        double inv = 1.0 / MetersPerUnit(DisplayUnit);
        H1Disp = RoundUnit(p.H1 * inv);
        H2Disp = RoundUnit(p.H2 * inv);
        H3Disp = RoundUnit(p.H3 * inv);
        H4Disp = RoundUnit(p.H4 * inv);
        G1Disp = RoundUnit(p.G1 * inv);
        G2Disp = RoundUnit(p.G2 * inv);
        O1Disp = RoundUnit(p.O1 * inv);
        T2Disp = RoundUnit(p.T2 * inv);
        CgsDisp = RoundUnit(p.Cgs1 * inv);
        C4Disp = RoundUnit(p.C4 * inv);
        Cs1Disp = RoundUnit(p.Cs1 * inv);
        Cs2Disp = RoundUnit(p.Cs2 * inv);
        Cs3Disp = RoundUnit(p.Cs3 * inv);
        CsEr = p.CsEr;
        REr = p.REr;
        W1Disp = RoundUnit(p.W1 * inv);
        W2Disp = RoundUnit(p.W2 * inv);
        SDisp  = RoundUnit(p.S  * inv);
        TDisp  = RoundUnit(p.T  * inv);
        D1Disp = RoundUnit(p.D1 * inv);
        C1Disp = RoundUnit(p.C1 * inv);
        C2Disp = RoundUnit(p.C2 * inv);
        C3Disp = RoundUnit(p.C3 * inv);
        Er1 = p.Er1; TanD1 = p.TanD1;
        Er2 = p.Er2; TanD2 = p.TanD2;
        Er3 = p.Er3; TanD3 = p.TanD3;
        Er4 = p.Er4; TanD4 = p.TanD4;
        CEr = p.CEr; CTanD = p.CTanD;
        Dispersion = p.Dispersion;
        RefFreqGHz = p.RefFreqHz * 1e-9;
        ConductivityMSm = p.ConductivitySm * 1e-6;
        RoughnessModel = p.BottomRoughness.Model;
        BottomRoughnessUm = p.BottomRoughness.RoughnessM * 1e6;
        TopRoughnessUm = p.TopRoughness.RoughnessM * 1e6;
        PlaneRoughnessUm = p.PlaneRoughness.RoughnessM * 1e6;
        LineLengthMm = p.LineLengthM * 1e3;
        EnableInternalImpedance = p.EnableInternalImpedance;
        ViaStubEr = p.Er1;
        RefreshW2Warning();
        RefreshGeometryFields();
    }

    private static double MetersPerUnit(CrossSectionUnit u) => u switch
    {
        CrossSectionUnit.Mils        => MicronsPerMil * 1e-6,
        CrossSectionUnit.Millimeters => 1e-3,
        _                            => 1e-6,
    };

    private static double RoundUnit(double v) => Math.Round(v, 3);

    private static LineFieldPoint NearestPoint(IReadOnlyList<LineFieldPoint> pts, double targetHz)
    {
        var best = pts[0];
        double bestD = Math.Abs(Math.Log(best.FreqHz / targetHz));
        for (int i = 1; i < pts.Count; i++)
        {
            double d = Math.Abs(Math.Log(pts[i].FreqHz / targetHz));
            if (d < bestD) { bestD = d; best = pts[i]; }
        }
        return best;
    }

    private static string FormatFreq(double hz) => hz switch
    {
        >= 1e9 => string.Format(CultureInfo.InvariantCulture, "{0:G4} GHz", hz * 1e-9),
        >= 1e6 => string.Format(CultureInfo.InvariantCulture, "{0:G4} MHz", hz * 1e-6),
        >= 1e3 => string.Format(CultureInfo.InvariantCulture, "{0:G4} kHz", hz * 1e-3),
        _      => string.Format(CultureInfo.InvariantCulture, "{0:G4} Hz", hz),
    };
}

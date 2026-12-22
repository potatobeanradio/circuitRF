using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.LineSolver;

/// <summary>Which response the lower pane shows.</summary>
public enum LineSolverView
{
    Results,
    Impedance,
    Loss,
    SParameters,
    Table,
    Tolerance,
    ViaStub,
    Sweep,
}

/// <summary>What the cross-section pane draws over the geometry.</summary>
public enum LineFieldView
{
    Geometry,
    Magnitude,
    Potential,
}

/// <summary>A combo row. The XAML template binds <see cref="Name"/>; the kind stays on the subclass.</summary>
public class ChoiceRow
{
    public required string Name { get; init; }
}

public sealed class DispersionChoice : ChoiceRow
{
    public required DielectricDispersionKind Kind { get; init; }
}

public sealed class RoughnessChoice : ChoiceRow
{
    public required RoughnessModelKind Kind { get; init; }
}

/// <summary>One geometry box. The list holds only the fields the selected structure uses, in file order.</summary>
public sealed partial class GeometryFieldRow : ObservableObject
{
    private readonly LineFieldSolverViewModel _owner;
    private bool _quiet;

    public GeometryFieldRow(LineFieldSolverViewModel owner, string key, string label)
    {
        _owner = owner;
        Key = key;
        Label = label;
    }

    public string Key { get; }
    public string Label { get; }

    public string Unit => Key is "Er1" or "Er2" or "Er3" or "Er4" or "CEr" or "CSEr" or "REr"
        ? ""
        : _owner.UnitSuffix;

    public bool HasUnit => Unit.Length > 0;

    [ObservableProperty] private string _text = "";

    public void Show(string text)
    {
        _quiet = true;
        Text = text;
        _quiet = false;
        OnPropertyChanged(nameof(Unit));
        OnPropertyChanged(nameof(HasUnit));
    }

    public void Commit()
    {
        if (_quiet) return;
        _owner.CommitGeometry(Key, Text);
        Show(_owner.GeometryText(Key));
    }
}

public sealed class VaryChoice : ChoiceRow
{
    public required GoalSeekParameter Kind { get; init; }
}

public partial class LineFieldSolverViewModel
{
    private bool _freqSync;
    private int _fieldGen;
    private LineSolverRequest? _lastSolved;
    private PinnedCurves? _pinned;

    private sealed record PinnedCurves(double[] F, double[] Z, double[] ATot, double[] ACond, double[] ADiel);

    public static IReadOnlyList<DispersionChoice> DispersionChoices { get; } =
    [
        new() { Name = "Wideband Debye", Kind = DielectricDispersionKind.WidebandDebye },
        new() { Name = "Constant", Kind = DielectricDispersionKind.Constant },
    ];

    public static IReadOnlyList<RoughnessChoice> RoughnessChoices { get; } =
    [
        new() { Name = "Cannonball-Huray", Kind = RoughnessModelKind.CannonballHuray },
        new() { Name = "Hammerstad", Kind = RoughnessModelKind.HammerstadBekkadal },
        new() { Name = "Gradient", Kind = RoughnessModelKind.Gradient },
        new() { Name = "Groisse", Kind = RoughnessModelKind.Groisse },
        new() { Name = "Smooth", Kind = RoughnessModelKind.Smooth },
    ];

    public static IReadOnlyList<VaryChoice> VaryChoices { get; } =
    [
        new() { Name = "Trace width", Kind = GoalSeekParameter.TraceWidth },
        new() { Name = "Trace spacing", Kind = GoalSeekParameter.TraceSpacing },
        new() { Name = "Substrate height", Kind = GoalSeekParameter.SubstrateHeight1 },
        new() { Name = "Coplanar gap", Kind = GoalSeekParameter.CoplanarGap },
    ];

    public static IReadOnlyList<string> FreqUnitsKmg { get; } = ["kHz", "MHz", "GHz"];
    public static IReadOnlyList<string> FreqUnitsMg { get; } = ["MHz", "GHz"];

    [ObservableProperty] private DispersionChoice _selectedDispersion = DispersionChoices[0];
    [ObservableProperty] private RoughnessChoice _selectedRoughness = RoughnessChoices[0];
    [ObservableProperty] private VaryChoice _selectedVary = VaryChoices[0];

    partial void OnSelectedDispersionChanged(DispersionChoice value)
    {
        if (Dispersion != value.Kind) Dispersion = value.Kind;
    }

    partial void OnSelectedRoughnessChanged(RoughnessChoice value)
    {
        if (RoughnessModel != value.Kind) RoughnessModel = value.Kind;
    }

    partial void OnSelectedVaryChanged(VaryChoice value)
    {
        if (GoalSeekParameter != value.Kind) GoalSeekParameter = value.Kind;
    }

    // ── Frequency boxes with a unit ───────────────────────────────────────────────────────────

    [ObservableProperty] private double _freqMinDisp = 10.0;
    [ObservableProperty] private int _freqMinUnitIndex = 1;
    [ObservableProperty] private double _freqMaxDisp = 40.0;
    [ObservableProperty] private int _freqMaxUnitIndex = 2;
    [ObservableProperty] private double _refFreqDisp = 1.0;
    [ObservableProperty] private int _refFreqUnitIndex = 1;

    partial void OnFreqMinDispChanged(double value)
    {
        if (_freqSync) return;
        _freqSync = true;
        FreqMinKHz = Math.Max(value, 0.0) * FreqUnitToKHz(FreqMinUnitIndex);
        _freqSync = false;
    }

    partial void OnFreqMinUnitIndexChanged(int value)
    {
        if (_freqSync) return;
        _freqSync = true;
        FreqMinDisp = FreqMinKHz / FreqUnitToKHz(value);
        _freqSync = false;
    }

    partial void OnFreqMaxDispChanged(double value)
    {
        if (_freqSync) return;
        _freqSync = true;
        FreqMaxGHz = Math.Max(value, 0.0) * FreqUnitToGHz(FreqMaxUnitIndex);
        _freqSync = false;
    }

    partial void OnFreqMaxUnitIndexChanged(int value)
    {
        if (_freqSync) return;
        _freqSync = true;
        FreqMaxDisp = FreqMaxGHz / FreqUnitToGHz(value);
        _freqSync = false;
    }

    partial void OnRefFreqDispChanged(double value)
    {
        if (_freqSync) return;
        _freqSync = true;
        RefFreqGHz = Math.Max(value, 0.0) * (RefFreqUnitIndex == 0 ? 1e-3 : 1.0);
        _freqSync = false;
    }

    partial void OnRefFreqUnitIndexChanged(int value)
    {
        if (_freqSync) return;
        _freqSync = true;
        RefFreqDisp = RefFreqGHz / (value == 0 ? 1e-3 : 1.0);
        _freqSync = false;
    }

    private static double FreqUnitToKHz(int index) => index switch { 0 => 1.0, 1 => 1e3, _ => 1e6 };
    private static double FreqUnitToGHz(int index) => index switch { 0 => 1e-6, 1 => 1e-3, _ => 1.0 };

    [ObservableProperty] private bool _w2IsBad;

    public ObservableCollection<GeometryFieldRow> GeometryFields { get; } = [];

    private void RefreshW2Warning()
    {
        bool bad = W1Disp > 0 && (W2Disp > W1Disp * 1.05 || W2Disp < 0.5 * W1Disp);
        if (bad != W2IsBad) W2IsBad = bad;
    }

    public void RebuildGeometryFields()
    {
        if (GeometryFields is null || SelectedStructure is null) return;
        GeometryFields.Clear();
        string keys = SelectedStructure.GeometryKeys;
        if (HasSolderMask && !keys.Contains("C1", StringComparison.Ordinal))
        {
            // The original microstrip mask is conformal and uses C3. The CPWG mask is a flat
            // band and does not, so that panel leaves C3 out.
            bool conformal = SelectedStructure.Kind is LineStructureKind.SurfaceMicrostrip
                or LineStructureKind.EdgeCoupledSurfaceMicrostrip;
            keys += conformal ? ",C1,C2,C3,CEr" : ",C1,C2,CEr";
        }
        foreach (var key in keys.Split(',', StringSplitOptions.RemoveEmptyEntries))
            GeometryFields.Add(new GeometryFieldRow(this, key, key));
        RefreshGeometryFields();
    }

    public void RefreshGeometryFields()
    {
        foreach (var row in GeometryFields)
            row.Show(GeometryText(row.Key));
    }

    public string GeometryText(string key) => key switch
    {
        "H1" => FormatGeom(H1Disp),
        "H2" => FormatGeom(H2Disp),
        "H3" => FormatGeom(H3Disp),
        "H4" => FormatGeom(H4Disp),
        "Er1" => FormatGeom(Er1),
        "Er2" => FormatGeom(Er2),
        "Er3" => FormatGeom(Er3),
        "Er4" => FormatGeom(Er4),
        "W1" => FormatGeom(W1Disp),
        "W2" => FormatGeom(W2Disp),
        "S1" => FormatGeom(SDisp),
        "T1" => FormatGeom(TDisp),
        "D1" => FormatGeom(D1Disp),
        "G1" => FormatGeom(G1Disp),
        "G2" => FormatGeom(G2Disp),
        "O1" => FormatGeom(O1Disp),
        "T2" => FormatGeom(T2Disp),
        "CGS1" => FormatGeom(CgsDisp),
        "REr" => FormatGeom(REr),
        "C1" => FormatGeom(C1Disp),
        "C2" => FormatGeom(C2Disp),
        "C3" => FormatGeom(C3Disp),
        "C4" => FormatGeom(C4Disp),
        "CEr" => FormatGeom(CEr),
        "CS1" => FormatGeom(Cs1Disp),
        "CS2" => FormatGeom(Cs2Disp),
        "CS3" => FormatGeom(Cs3Disp),
        "CSEr" => FormatGeom(CsEr),
        _ => "",
    };

    public void CommitGeometry(string key, string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return;
        switch (key)
        {
            case "H1": H1Disp = value; break;
            case "H2": H2Disp = value; break;
            case "H3": H3Disp = value; break;
            case "H4": H4Disp = value; break;
            case "Er1": Er1 = value; break;
            case "Er2": Er2 = value; break;
            case "Er3": Er3 = value; break;
            case "Er4": Er4 = value; break;
            case "W1": W1Disp = value; break;
            case "W2": W2Disp = value; break;
            case "S1": SDisp = value; break;
            case "T1": TDisp = value; break;
            case "D1": D1Disp = value; break;
            case "G1": G1Disp = value; break;
            case "G2": G2Disp = value; break;
            case "O1": O1Disp = value; break;
            case "T2": T2Disp = value; break;
            case "CGS1": CgsDisp = value; break;
            case "REr": REr = value; break;
            case "C1": C1Disp = value; break;
            case "C2": C2Disp = value; break;
            case "C3": C3Disp = value; break;
            case "C4": C4Disp = value; break;
            case "CEr": CEr = value; break;
            case "CS1": Cs1Disp = value; break;
            case "CS2": Cs2Disp = value; break;
            case "CS3": Cs3Disp = value; break;
            case "CSEr": CsEr = value; break;
        }
    }

    private static string FormatGeom(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // ── Response pane ─────────────────────────────────────────────────────────────────────────

    [ObservableProperty] private LineSolverView _responseView = LineSolverView.Results;

    public bool ShowResultsView => ResponseView == LineSolverView.Results;
    public bool ShowImpedanceView => ResponseView == LineSolverView.Impedance;
    public bool ShowLossView => ResponseView == LineSolverView.Loss;
    public bool ShowSParamView => ResponseView == LineSolverView.SParameters;
    public bool ShowRectangularS => ShowSParamView && !ShowSmith;
    public bool ShowSmithChart => ShowSParamView && ShowSmith;

    [ObservableProperty] private bool _showSmith;

    [ObservableProperty] private bool _coating;

    partial void OnCoatingChanged(bool value)
    {
        OnPropertyChanged(nameof(HasSolderMask));
        RebuildGeometryFields();
        if (value && !_suppressAutoSolve && C1Disp <= 0 && C2Disp <= 0)
        {
            _suppressAutoSolve = true;
            double inv = 1.0 / MetersPerUnit(DisplayUnit);
            C1Disp = RoundUnit(25e-6 * inv);
            C2Disp = RoundUnit(18e-6 * inv);
            C3Disp = RoundUnit(20e-6 * inv);
            _suppressAutoSolve = false;
        }
        OnInputChanged();
    }

    partial void OnShowSmithChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRectangularS));
        OnPropertyChanged(nameof(ShowSmithChart));
    }
    public bool ShowTableView => ResponseView == LineSolverView.Table;
    public bool ShowToleranceView => ResponseView == LineSolverView.Tolerance;
    public bool ShowViaView => ResponseView == LineSolverView.ViaStub;
    public bool ShowSweepView => ResponseView == LineSolverView.Sweep;

    partial void OnResponseViewChanged(LineSolverView value)
    {
        OnPropertyChanged(nameof(ShowResultsView));
        OnPropertyChanged(nameof(ShowImpedanceView));
        OnPropertyChanged(nameof(ShowLossView));
        OnPropertyChanged(nameof(ShowSParamView));
        OnPropertyChanged(nameof(ShowRectangularS));
        OnPropertyChanged(nameof(ShowSmithChart));
        OnPropertyChanged(nameof(ShowTableView));
        OnPropertyChanged(nameof(ShowToleranceView));
        OnPropertyChanged(nameof(ShowViaView));
        OnPropertyChanged(nameof(ShowSweepView));
    }

    [RelayCommand]
    private void SelectView(string name)
    {
        if (Enum.TryParse<LineSolverView>(name, out var view)) ResponseView = view;
    }

    [RelayCommand]
    private void SelectField(string name)
    {
        if (!Enum.TryParse<LineFieldView>(name, out var view)) return;
        FieldView = FieldView == view ? LineFieldView.Geometry : view;
    }

    [ObservableProperty] private bool _pinIsOn;

    [RelayCommand]
    private void TogglePin()
    {
        if (_pinned is null && LastResult is { } res)
        {
            var pts = res.Solve.Points;
            _pinned = new PinnedCurves(
                pts.Select(p => p.FreqHz).ToArray(),
                pts.Select(p => p.ZMag).ToArray(),
                pts.Select(p => p.AlphaTotalDbPerM).ToArray(),
                pts.Select(p => p.AlphaConductorDbPerM).ToArray(),
                pts.Select(p => p.AlphaDielectricDbPerM).ToArray());
            PinIsOn = true;
            StatusText = "Pinned. The next solve draws over this one.";
        }
        else
        {
            _pinned = null;
            PinIsOn = false;
            StatusText = "Pin cleared.";
        }
        if (LastResult is not null)
        {
            RebuildLossPlot(LastResult);
            RebuildImpedancePlot(LastResult);
        }
    }

    // ── Parameter sweep ───────────────────────────────────────────────────────────────────────

    public ObservableCollection<ParameterSweepPoint> SweepPoints { get; } = [];
    [ObservableProperty] private string _sweepSummary = "Sweeps the Vary parameter from half to twice its value, on the lossless path.";

    [RelayCommand]
    private async Task RunSweepAsync()
    {
        _auxCts?.Cancel();
        _auxCts = new CancellationTokenSource();
        var ct = _auxCts.Token;
        var req = BuildRequest();
        var param = GoalSeekParameter;
        double x0 = param switch
        {
            GoalSeekParameter.TraceSpacing => req.Parameters.S,
            GoalSeekParameter.SubstrateHeight1 => req.Parameters.H1,
            GoalSeekParameter.CoplanarGap => req.Parameters.D1,
            _ => req.Parameters.W1,
        };
        ResponseView = LineSolverView.Sweep;
        SweepSummary = "Sweeping…";
        IsSolving = true;
        try
        {
            var sweep = await Task.Run(
                () => LineSolverService.SweepParameter(req, param, x0 * 0.5, x0 * 2.0, 21, 1e9, ct), ct);
            if (ct.IsCancellationRequested) return;
            SweepPoints.Clear();
            foreach (var pt in sweep.Points) SweepPoints.Add(pt);
            SweepSummary = $"{sweep.Points.Count} points at 1 GHz, {LineCrossSectionRenderer.Fmt(x0 * 0.5, DisplayUnit)} to {LineCrossSectionRenderer.Fmt(x0 * 2.0, DisplayUnit)}.";
        }
        catch (OperationCanceledException) { }
        finally { IsSolving = false; }
    }

    // ── Field map ─────────────────────────────────────────────────────────────────────────────

    [ObservableProperty] private LineFieldView _fieldView = LineFieldView.Geometry;
    [ObservableProperty] private CrossSectionFieldMap? _fieldMap;
    [ObservableProperty] private bool _fieldIsPotential;

    public bool ShowGeometryField => FieldView == LineFieldView.Geometry;
    public bool ShowMagnitudeField => FieldView == LineFieldView.Magnitude;
    public bool ShowPotentialField => FieldView == LineFieldView.Potential;

    partial void OnFieldViewChanged(LineFieldView value)
    {
        OnPropertyChanged(nameof(ShowGeometryField));
        OnPropertyChanged(nameof(ShowMagnitudeField));
        OnPropertyChanged(nameof(ShowPotentialField));
        FieldIsPotential = value == LineFieldView.Potential;
        if (value == LineFieldView.Geometry) FieldMap = null;
        else RefreshFieldMap();
    }

    private void RefreshFieldMap()
    {
        if (FieldView == LineFieldView.Geometry || ActiveProblem is not { } problem) return;
        LineCrossSectionRenderer.ComputeFieldBounds(
            SolveKind(), ActiveParameters, problem,
            out double x0, out double x1, out double y0, out double y1);
        int gen = ++_fieldGen;
        bool potential = FieldView == LineFieldView.Potential;
        var mesh = ActiveParameters.Mesh;
        _ = Task.Run(() =>
        {
            try
            {
                var map = CrossSectionBemSolver.ComputeFieldMap(problem, 1e9, x0, x1, y0, y1, 56, 32, mesh);
                Dispatcher.UIThread.Post(() =>
                {
                    if (gen != _fieldGen) return;
                    FieldMap = map;
                    FieldIsPotential = potential;
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    // ── Setup and placement ───────────────────────────────────────────────────────────────────

    /// <summary>The schematic Place component lands on, read when the button is pressed.</summary>
    public Func<SchematicViewModel?>? SchematicProvider { get; set; }

    public LineSolverRequest CaptureSetup() => BuildRequest();

    public void ApplySetup(LineSolverRequest request)
    {
        _suppressAutoSolve = true;
        SelectedStructure = LineStructureCatalog.Info(request.Kind);
        ApplyParametersToInputs(request.Parameters);
        FreqMinKHz = request.FreqMinHz / 1e3;
        FreqMaxGHz = request.FreqMaxHz / 1e9;
        PointCount = request.PointCount;
        RefreshGeometryFields();
        _suppressAutoSolve = false;
        UpdatePreviewGeometry();
        ScheduleSolve(immediate: true);
    }

    private bool ReusesLastFields(LineSolverRequest req)
    {
        if (_lastSolved is not { } prev || prev.Kind != req.Kind) return false;
        if (prev.FreqMinHz != req.FreqMinHz || prev.FreqMaxHz != req.FreqMaxHz || prev.PointCount != req.PointCount)
            return false;
        return prev.Parameters with { LineLengthM = 0 } == req.Parameters with { LineLengthM = 0 };
    }
}

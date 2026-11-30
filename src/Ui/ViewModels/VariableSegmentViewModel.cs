// brief-em3d-143 R-em3d143-6 — one segment of a 3D view's variable sweep, as the frequency plan's card shows it
// (ISweepSegmentRow). Unlike a frequency segment, a unit change does NOT rescale the coefficient: the value stays as typed, as a
// VAR's does, and the record stores the text with its unit ("500 mW") exactly as every thermal value is written.

using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ViewModels;

public sealed partial class VariableSegmentViewModel : ObservableObject, ISweepSegmentRow
{
    private Action<VariableSegmentViewModel>? _remove;

    [ObservableProperty] private string _startCoeff = "";
    [ObservableProperty] private string _startUnit = "";
    [ObservableProperty] private string _stopCoeff = "";
    [ObservableProperty] private string _stopUnit = "";
    [ObservableProperty] private string _stepCoeff = "";
    [ObservableProperty] private string _stepUnit = "";
    [ObservableProperty] private string _numPointsExpr = "3";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSinglePoint), nameof(IsStepMode), nameof(IsPointsMode), nameof(IsSweep))]
    private SweepSegmentMode _mode = SweepSegmentMode.Points;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLinear), nameof(IsLog))]
    private SweepKind _kind = SweepKind.Linear;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private bool _canRemoveSelf = true;

    [ObservableProperty] private IReadOnlyList<string> _unitChoices = [""];

    public string StartPreview => "";
    public string StopPreview => "";
    public string StepPreview => "";

    public bool IsSinglePoint => Mode == SweepSegmentMode.Single;
    public bool IsStepMode => Mode == SweepSegmentMode.Step;
    public bool IsPointsMode => Mode == SweepSegmentMode.Points;
    public bool IsSweep => !IsSinglePoint;
    public bool IsLinear => Kind == SweepKind.Linear;
    public bool IsLog => Kind == SweepKind.Log;

    public string SingleLabel => "Value";
    public string SingleTip => "One value rather than a range.";

    [RelayCommand] private void SetModeStep() => Mode = SweepSegmentMode.Step;
    [RelayCommand] private void SetModePoints() => Mode = SweepSegmentMode.Points;
    [RelayCommand] private void SetModeSingle() => Mode = SweepSegmentMode.Single;
    [RelayCommand] private void SetKindLinear() => Kind = SweepKind.Linear;
    [RelayCommand] private void SetKindLog() => Kind = SweepKind.Log;

    [RelayCommand(CanExecute = nameof(CanRemoveSelf))]
    private void Remove() => _remove?.Invoke(this);

    public void SetRemoveCallback(Action<VariableSegmentViewModel> remove) => _remove = remove;

    /// <summary>The units a sweep of a variable in <paramref name="family"/> is written in
    /// (<see cref="C3dThermal.SweepUnitFamily"/>): a power mW and W, a length the layout units, an angle deg, a plain number none.</summary>
    public static IReadOnlyList<string> UnitsOf(string? family) => family switch
    {
        C3dResolver.PowerUnit => ["mW", C3dResolver.PowerUnit],
        C3dResolver.BaseUnit  => [.. Enum.GetValues<LayoutUnit>().Select(LayoutUnits.AsciiSuffix)],
        "rad"                 => ["deg"],
        _                     => [""],
    };

    /// <summary>The variable changed: the pickers offer its units, and a unit a segment already holds that is no longer one of
    /// them stays listed and shown (check names it) rather than the picker going blank.</summary>
    public void Offer(IReadOnlyList<string> units)
    {
        var list = units.ToList();
        foreach (string? own in new[] { StartUnit, StopUnit, StepUnit })
            if (own is not null && !list.Contains(own)) list.Add(own);
        if (!list.SequenceEqual(UnitChoices)) UnitChoices = list;   // before any unit is set: a picker resolves against its items
    }

    /// <summary>A segment of the record, the units offered.</summary>
    public static VariableSegmentViewModel From(CemSweepSegment g, IReadOnlyList<string> units)
    {
        var (start, su) = Split(g.Start);
        var (stop, pu) = Split(g.Stop ?? "");
        var (step, tu) = Split(g.Step ?? "");
        var vm = new VariableSegmentViewModel();
        vm.Offer([.. units, su, pu, tu]);
        vm.Mode = g.Mode;
        vm.Kind = g.Kind;
        (vm.StartCoeff, vm.StartUnit) = (start, su);
        (vm.StopCoeff, vm.StopUnit) = (stop, g.Stop is null ? su : pu);
        (vm.StepCoeff, vm.StepUnit) = (step, g.Step is null ? (g.Kind == SweepKind.Log ? "" : su) : tu);
        vm.NumPointsExpr = g.Points?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        vm.Offer(units);
        return vm;
    }

    /// <summary>The segment as the record writes it, or null with <paramref name="error"/> when its point count is not a whole number.</summary>
    public CemSweepSegment? ToSegment(out string? error)
    {
        error = null;
        var g = new CemSweepSegment { Mode = Mode, Kind = IsSinglePoint ? SweepKind.Linear : Kind, Start = Join(StartCoeff, StartUnit) };
        if (IsSinglePoint) return g;
        g.Stop = Join(StopCoeff, StopUnit);
        if (IsStepMode) g.Step = Join(StepCoeff, StepUnit);
        else if (int.TryParse(NumPointsExpr.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n))
            g.Points = n;
        else
        {
            error = $"'{NumPointsExpr}' is not a whole number of points.";
            return null;
        }
        return g;
    }

    private static (string Coeff, string Unit) Split(string text)
    {
        var (expr, unit) = Units.LiftInlineUnit(text.Trim());
        return (expr, unit ?? "");
    }

    // a picker re-pointed at new items may hand back null for a moment; it is no unit
    private static string Join(string? coeff, string? unit)
        => string.IsNullOrEmpty(unit) || (coeff ?? "").Trim().Length == 0 ? (coeff ?? "").Trim() : coeff!.Trim() + " " + unit;
}

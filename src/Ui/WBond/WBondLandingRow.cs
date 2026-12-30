using System;
using System.Globalization;
using CircuitRF.WBond;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.WBond;

/// <summary>
/// One array's landings (<see cref="WireArray.StartLanding"/>) as two pickers and two thickness boxes: a row of the component's
/// parameters dialog and the two lines of the wire properties, so both say and refuse the same. It holds no copy: every edit goes out
/// through <paramref name="commit"/> (end, landing, thickness in nanometres) and comes back by <see cref="Pull"/>.
/// </summary>
public sealed partial class WBondLandingRow(Action<bool, BondLanding?, long?> commit, Func<string>? fromLayout = null) : ObservableObject
{
    public static string[] Choices { get; } = ["Not stated", "Die or chip", "Line or lead"];

    private static readonly BondLanding?[] Values = [null, BondLanding.DieOrChip, BondLanding.LineOrLead];

    private bool _pulling;
    private WBondUnit _unit = WBondUnit.Mm;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _wiresText = "";
    [ObservableProperty] private int _startIndex;
    [ObservableProperty] private int _endIndex;
    [ObservableProperty] private string _startThickness = "";
    [ObservableProperty] private string _endThickness = "";
    /// <summary>What an empty thickness box stands for: the feet's own height.</summary>
    [ObservableProperty] private string _startHeight = "";
    [ObservableProperty] private string _endHeight = "";
    [ObservableProperty] private bool _canSetStart = true;
    [ObservableProperty] private bool _canSetEnd = true;
    [ObservableProperty] private bool _hasStartThickness;
    [ObservableProperty] private bool _hasEndThickness;
    [ObservableProperty] private string _startTip = "";
    [ObservableProperty] private string _endTip = "";

    /// <summary>Whether there is a layout under the wires to read the landings from.</summary>
    [ObservableProperty] private bool _canReadLayout;

    /// <summary>What kept an end from being set from the layout.</summary>
    [ObservableProperty] private string _layoutNote = "";

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void FromLayout()
    {
        string note = fromLayout?.Invoke() ?? "";
        LayoutNote = note;
    }

    /// <summary>Reads the array. <paramref name="plane"/> is whether the run has a ground plane, which an instance may override.</summary>
    public void Pull(WBondDesign design, WireArray array, bool plane, WBondUnit unit)
    {
        _pulling = true;
        _unit = unit;
        LayoutNote = "";
        Name = array.Name;
        WiresText = array.Wires.Count == 1 ? "1 wire" : $"{array.Wires.Count} wires";
        (StartIndex, StartThickness, StartHeight, CanSetStart, HasStartThickness, StartTip) = Of(false);
        (EndIndex, EndThickness, EndHeight, CanSetEnd, HasEndThickness, EndTip) = Of(true);
        _pulling = false;

        string Text(long nm, string format = "0.####") => $"{WBondUnits.FromNm(nm, unit).ToString(format, CultureInfo.InvariantCulture)} {WBondUnits.Suffix(unit)}";

        (int, string, string, bool, bool, string) Of(bool end)
        {
            var landing = end ? array.EndLanding : array.StartLanding;
            long height = 0;
            foreach (var w in array.Wires)
                if (w.Points.Count > 0) height = Math.Max(height, w.Points[end ? ^1 : 0].Z - (plane ? array.PlaneZNm ?? 0 : 0));
            bool can = plane && height > 0;
            return (Array.IndexOf(Values, landing), (end ? array.EndLandingNm : array.StartLandingNm) is { } nm ? Text(nm) : "", can ? Text(height, height >= 100 * WBondUnits.ToNm(1, unit) ? "0" : "G3") : "",
                    can, can && landing == BondLanding.DieOrChip,
                    !plane ? "No ground plane." : !can ? "The feet are at the plane." : "What these feet stand on. Die or chip counts the current's path down through it.");
        }
    }

    partial void OnStartIndexChanged(int value) => Pick(false, value);
    partial void OnEndIndexChanged(int value) => Pick(true, value);

    private void Pick(bool end, int index)
    {
        if (_pulling || index < 0 || index >= Values.Length) return;     // a list being rebuilt selects nothing for a moment
        commit(end, Values[index], null);
    }

    /// <summary>A typed thickness; blank goes back to the feet's height, and what is no length is put back.</summary>
    public void CommitThickness(bool end, string? text)
    {
        if (!(end ? HasEndThickness : HasStartThickness)) return;
        long? nm = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!WBondUnits.TryParseLength(text, _unit, out long v) || v <= 0)
            {
                OnPropertyChanged(end ? nameof(EndThickness) : nameof(StartThickness));
                return;
            }
            nm = v;
        }
        commit(end, BondLanding.DieOrChip, nm);
    }
}

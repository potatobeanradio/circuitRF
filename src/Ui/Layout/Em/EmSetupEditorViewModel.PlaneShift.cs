// brief-em-port-plane-shift — the port list's Plane shift box, and the dashed plane on the layout that follows it as it is typed.

using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Ui.Layout.Em;

public sealed partial class EmPortZ0Row
{
    /// <summary>How far the port's reference plane is moved into its line, in the layout's display unit; blank is none.</summary>
    [ObservableProperty] private string _planeShiftText = "";
    [ObservableProperty] private string? _planeShiftError;

    /// <summary>The layout's display unit, beside the box.</summary>
    public string PlaneShiftUnit { get; init; } = "";

    /// <summary>A calibrated edge port takes one. A port that no longer does keeps the box open while it holds a value, so it can be cleared.</summary>
    public bool PlaneShiftEnabled { get; init; }

    /// <summary>What the setup holds, as the box shows it.</summary>
    internal string PlaneShiftStored { get; init; } = "";

    public event Action? PlaneShiftTyped;

    partial void OnPlaneShiftTextChanged(string value) => PlaneShiftTyped?.Invoke();
}

public sealed partial class EmSetupEditorViewModel
{
    /// <summary>Where each moved reference plane crosses its line, as the boxes read now.</summary>
    public IReadOnlyList<PlanarShiftedPlane> ShiftedPlanes { get; private set; } = [];

    /// <summary><see cref="ShiftedPlanes"/> changed while a box was being typed in; the workspace moves the line on the layout.</summary>
    public event Action? ShiftedPlanesChanged;

    private (LayoutUnit Unit, int Dbu) _planeShiftUnits = (LayoutUnit.Um, 1000);

    private string PlaneShiftTextOf(int port)
    {
        double um = Working.PlaneShiftUm(port);
        if (um == 0) return "";
        var (unit, dbu) = _planeShiftUnits;
        return LayoutUnits.Format((long)Math.Round(um * dbu, MidpointRounding.AwayFromZero), unit, dbu, LayoutUnits.SpellDecimals(unit, dbu));
    }

    /// <summary>What a box holds: micrometres, zero for a blank one, or why it cannot be read.</summary>
    private (double Um, string? Error) ReadPlaneShift(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (0, null);
        var (unit, dbu) = _planeShiftUnits;
        if (!LayoutUnits.TryParse(text, unit, dbu, out long d)) return (0, "Enter a distance.");
        return d < 0 ? (0, PlanarPlaneShift.InwardOnly) : ((double)d / dbu, null);
    }

    /// <summary>Commits one row's box: one undo entry, or nothing when it says what the setup already does.</summary>
    public void CommitPlaneShift(EmPortZ0Row row)
    {
        if (_suppressCommit || row.PlaneShiftText.Trim() == row.PlaneShiftStored) { row.PlaneShiftError = null; return; }
        var (um, error) = ReadPlaneShift(row.PlaneShiftText);
        row.PlaneShiftError = error;
        if (error is not null || um == Working.PlaneShiftUm(row.PortNumber)) return;

        var before = SnapshotJson();
        Working.PortPlaneShifts = [.. Working.PortPlaneShifts.Where(s => s.Port != row.PortNumber)
                                         .Concat(um == 0 ? [] : new[] { new EmPortPlaneShift(row.PortNumber, um) }).OrderBy(s => s.Port)];
        CommitEdit(before, $"Change port {row.PortNumber} plane shift");
        Refresh();
    }

    /// <summary>The planes as the boxes read now, typed or stored. A box that cannot be read moves nothing.</summary>
    private void RefreshShiftedPlanes(bool typed)
    {
        ShiftedPlanes = PlanarProblem is not { } problem ? [] : PlanarPlaneShift.Planes(problem,
            [.. PlanarPorts.Select(p => p with
            {
                PlaneShiftM = PortRows.FirstOrDefault(r => r.PortNumber == p.Number) is { PlaneShiftEnabled: true } row
                    ? ReadPlaneShift(row.PlaneShiftText).Um * 1e-6 : 0,
            })]);
        if (typed) ShiftedPlanesChanged?.Invoke();
    }
}

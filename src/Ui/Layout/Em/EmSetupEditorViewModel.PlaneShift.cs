// brief-em-port-plane-shift — the port list's De-embed box, and the dashed plane on the layout that follows it as it is typed.

using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Ui.Layout.Em;

public sealed partial class EmPortZ0Row
{
    /// <summary>The port's De-embed distance, as its layout label states it, in the layout's display unit; blank is none.</summary>
    [ObservableProperty] private string _planeShiftText = "";
    [ObservableProperty] private string? _planeShiftError;

    /// <summary>The layout's display unit, beside the box.</summary>
    public string PlaneShiftUnit { get; init; } = "";

    /// <summary>A calibrated edge port takes one. A port that no longer does keeps the box open while it holds a value, so it can be cleared.</summary>
    public bool PlaneShiftEnabled { get; init; }

    /// <summary>What the label holds, as the box shows it.</summary>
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

    /// <summary>Writes a port's De-embed distance (DBU, null for none) onto its label, in the layout's own editor and undo stack, as
    /// <see cref="SetPortKind"/> does its type. Set by the workspace.</summary>
    public Action<LabelShape, long?>? SetPortDeembed { get; set; }

    private string DeembedText(LabelShape? label)
    {
        if (label?.PortDeembed is not { } dbu || dbu == 0) return "";
        var (unit, perMicron) = _planeShiftUnits;
        return LayoutUnits.Format(dbu, unit, perMicron, LayoutUnits.SpellDecimals(unit, perMicron));
    }

    /// <summary>What a box holds: micrometres, null for a blank one, or why it cannot be read.</summary>
    private (double? Um, string? Error) ReadPlaneShift(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var (unit, dbu) = _planeShiftUnits;
        if (!LayoutUnits.TryParse(text, unit, dbu, out long d)) return (null, "Enter a distance.");
        return d < 0 ? (null, PlanarPlaneShift.InwardOnly) : ((double)d / dbu, null);
    }

    /// <summary>Commits one row's box: one undo entry on the layout, or nothing when it says what the port already does.</summary>
    public void CommitPlaneShift(EmPortZ0Row row)
    {
        if (_suppressCommit || row.PlaneShiftText.Trim() == row.PlaneShiftStored) { row.PlaneShiftError = null; return; }
        var (um, error) = ReadPlaneShift(row.PlaneShiftText);
        row.PlaneShiftError = error;
        if (error is not null || row.PortLabel is not { } label) return;
        long? distance = um is null or 0 ? null : (long)Math.Round(um.Value * _planeShiftUnits.Dbu);
        if (distance != label.PortDeembed)
        {
            if (SetPortDeembed is null)
            {
                SaveError?.Invoke($"Port {row.PortNumber}'s De-embed distance could not be changed: it is stored on the port in the layout, " +
                                  "and this EM setup has no workspace to edit the layout in.");
                return;
            }
            SetPortDeembed(label, distance);
        }
        Refresh();
    }

    /// <summary>The planes as the boxes read now, typed or stored. A box that cannot be read moves nothing.</summary>
    private void RefreshShiftedPlanes(bool typed)
    {
        ShiftedPlanes = PlanarProblem is not { } problem ? [] : PlanarPlaneShift.Planes(problem,
            [.. PlanarPorts.Select(p => p with
            {
                PlaneShiftM = p is { Kind: PlanarPortKind.Edge, Uncalibrated: false } && PortRows.FirstOrDefault(r => r.PortNumber == p.Number) is { } row
                    ? (ReadPlaneShift(row.PlaneShiftText).Um ?? 0) * 1e-6 : 0,
            })]);
        if (typed) ShiftedPlanesChanged?.Invoke();
    }
}

using System;
using CircuitRF.Design.Smith;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.Smith;

public sealed partial class SmithChartViewModel
{
    // ── the node callouts ────────────────────────────────────────────────────

    /// <summary>What each node's callout says — off, Z, or Z and Y. One undo entry per change, and
    /// stored in the <c>.csmith</c> only when not off.</summary>
    public SmithNodeCallout Callouts
    {
        get => _design.Chart.Callouts;
        set
        {
            if (_design.Chart.Callouts == value) return;
            Edit(value == SmithNodeCallout.Off ? "Hide node callouts" : "Show node callouts",
                 () => _design.Chart.Callouts = value);
            NotifyCallouts();
        }
    }

    /// <summary>Callouts in ohms and siemens rather than normalised to Z₀.</summary>
    public bool CalloutsInOhms
    {
        get => _design.Chart.CalloutsInOhms;
        set
        {
            if (_design.Chart.CalloutsInOhms == value) return;
            Edit(value ? "Callouts in ohms" : "Callouts normalised",
                 () => _design.Chart.CalloutsInOhms = value);
            NotifyCallouts();
        }
    }

    /// <summary>The top-strip button's latched state.</summary>
    public bool CalloutsOn      => _design.Chart.Callouts != SmithNodeCallout.Off;
    public bool IsCalloutsOff   => _design.Chart.Callouts == SmithNodeCallout.Off;
    public bool IsCalloutsZ     => _design.Chart.Callouts == SmithNodeCallout.Z;
    public bool IsCalloutsZAndY => _design.Chart.Callouts == SmithNodeCallout.ZAndY;

    /// <summary>The callouts menu's three content rows, by member name.</summary>
    [RelayCommand]
    private void SetCallouts(string token)
    {
        if (Enum.TryParse<SmithNodeCallout>(token, out var mode)) Callouts = mode;
    }

    /// <summary>The callouts menu's two unit rows: "True" for ohms.</summary>
    [RelayCommand]
    private void SetCalloutsInOhms(string token) => CalloutsInOhms = bool.TryParse(token, out bool b) && b;

    /// <summary>Every callout property at once — after an edit, an undo or a redo.</summary>
    private void NotifyCallouts()
    {
        OnPropertyChanged(nameof(Callouts));
        OnPropertyChanged(nameof(CalloutsInOhms));
        OnPropertyChanged(nameof(CalloutsOn));
        OnPropertyChanged(nameof(IsCalloutsOff));
        OnPropertyChanged(nameof(IsCalloutsZ));
        OnPropertyChanged(nameof(IsCalloutsZAndY));
    }
}

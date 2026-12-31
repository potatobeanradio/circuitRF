using System;
using System.Collections.Generic;
using System.Linq;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

/// <summary>What the trace card's spec box drops down: the source's measurements, so none has to be typed. Nothing else is listed; any
/// other spec is still typed.</summary>
public partial class TraceRowViewModel
{
    /// <summary>The measurements this plot can draw. The same list object until the names change: a new one would drop the box's text.</summary>
    public IReadOnlyList<string> SpecChoices { get; private set; } = [];

    /// <summary>Whether there is a measurement to pick; without one the spec is a plain text box.</summary>
    public bool HasSpecChoices => SpecChoices.Count > 0;

    private IEnumerable<TraceDataItem> SpecItems()
        => _allSignals.Where(s => s is { IsCubeBound: true, CubeName: not null, IsAbsent: false, IsEnabled: true }
                                  && (s.Group == "Measurements" || s.Group.EndsWith("..Measurements", StringComparison.Ordinal)));

    private void RefreshSpecChoices()
    {
        var names = SpecItems().Select(s => s.CubeName!).Distinct(StringComparer.Ordinal).ToList();
        if (names.SequenceEqual(SpecChoices)) return;
        SpecChoices = names;
        OnPropertyChanged(nameof(SpecChoices));
        OnPropertyChanged(nameof(HasSpecChoices));
    }

    /// <summary>A name picked from the list: the same edit as picking it in the card's quantity combos, so the axis roles and a
    /// "vs X" stay as that edit leaves them.</summary>
    public void PickSpecChoice(string name)
    {
        if (SpecItems().FirstOrDefault(s => s.CubeName == name) is not { } item) return;
        bool saved = _suppressDataCallback;
        _suppressDataCallback = true;
        try
        {
            if (SelectedGroup != item.Group) { SelectedGroup = item.Group; FilterSignalsToGroup(item.Group); }
            SelectedSignal = item;
        }
        finally { _suppressDataCallback = saved; }
        OnSelectedSignalChanged(item);
    }
}

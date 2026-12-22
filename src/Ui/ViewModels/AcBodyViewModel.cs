using System.Collections.ObjectModel;
using CircuitRF.Core.Design;
using CircuitRF.Ui.Schematic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Body VM for the AC analysis (brief VCK-4 R-vck4-4): one sweep — Start, Stop, Points, Lin/Log, as the S-parameter card's segment
/// has them — and the Solver row, offering ngspice (<c>.ac</c>) and VACASK (<c>ac</c>) while either is discovered. The sweep editor is
/// the S-parameter analysis's own <see cref="FrequencySpecViewModel"/>, with its one card and no + Segment.
/// </summary>
public sealed class AcBodyViewModel : ObservableObject
{
    /// <summary>The one sweep card, in the list the shared frequency plan editor binds.</summary>
    public ObservableCollection<FrequencySpecViewModel> Segments { get; } = [];

    /// <summary>The Solver row: native, ngspice or VACASK, each only while discovered or named by the bench.</summary>
    public SolverRowViewModel SolverRow { get; } = new(Analysis.SolverNgspice, Analysis.SolverVacask) { ReadsTouchstone = true };

    /// <summary>The analysis this body was loaded from, or null for a new one.</summary>
    public AcAnalysis? Source { get; private set; }

    /// <summary>A new card opens on 1 kHz to 10 GHz, 201 points, logarithmic.</summary>
    public static readonly FrequencySpec DefaultSweep = new("1000", "10000000000", 201, SweepKind.Log);

    public AcBodyViewModel(SchematicEditModel model, AcAnalysis? from = null)
    {
        Source = from;
        var seg = new FrequencySpecViewModel(model, from?.Freq ?? DefaultSweep) { CanRemoveSelf = false };
        Segments.Add(seg);
        if (from is not null) SolverRow.Selected = Analysis.SolverOf(from);
    }

    public static AcBodyViewModel FromAnalysis(AcAnalysis ac, SchematicEditModel model) => new(model, ac);

    /// <summary>The analysis the card describes, every key of the loaded one carried across.</summary>
    public AcAnalysis BuildAnalysis(string name, bool enabled)
    {
        var freq = Segments[0].Build();
        var built = Source?.With(name, freq, SolverRow.Selected) ?? new AcAnalysis(name, freq) { Solver = SolverRow.Selected };
        built.Enabled = enabled;
        return built;
    }
}

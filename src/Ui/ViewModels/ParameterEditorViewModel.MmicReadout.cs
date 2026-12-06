using CircuitRF.Design.Schematic;

namespace CircuitRF.Ui.ViewModels;

// ──────────────────────────────────────────────────────────────────────────────
//  What a TFR's resistance, a MIMCAP's capacitance and a spiral's inductance come out to — SHOWN, not
//  entered.
//
//  Owner request (2026-10-07): the geometry is the input, the value is what a designer reads. Computed
//  through MmicPassiveInjection.Readout — the injection a run makes and the model it builds — so the
//  number here is the number simulated. Every one is a closed form (microseconds), so it is computed
//  on the UI thread on every refresh. The value is marked "estimated" and nothing more is said: a note
//  shows only when there is no value (W is an expression, a size is not positive). The layout's
//  Inspector and Component Properties show the same readout as a computed "R"/"C"/"L" row
//  (LayoutShapePropertiesViewModel).
// ──────────────────────────────────────────────────────────────────────────────

public partial class ParameterEditorViewModel
{
    /// <summary>True for a TFR, a MIMCAP or a spiral.</summary>
    public bool IsMmicReadoutTarget => _target is not null && MmicPassiveInjection.HasReadout(_target.Symbol);

    /// <summary>"R", "C" or "L".</summary>
    public string MmicReadoutLabel => _target is null ? "" : MmicPassiveInjection.ReadoutName(_target.Symbol);

    /// <summary>The estimated value, or empty.</summary>
    public string MmicReadoutText { get; private set; } = "";

    /// <summary>Why no value is shown. Empty whenever there is a value.</summary>
    public string MmicReadoutNote { get; private set; } = "";

    public bool HasMmicReadoutNote => MmicReadoutNote.Length > 0;

    /// <summary>A spiral's series resistance, at DC and with the skin effect — this panel only; the
    /// layout's rows show L alone. Empty for every other part.</summary>
    public string MmicResistanceText { get; private set; } = "";

    public bool HasMmicResistance => MmicResistanceText.Length > 0;

    /// <summary>A library cell's own estimates (its .ccell's Estimates — a process kit's passive), one row each.</summary>
    public IReadOnlyList<CellEstimateRow> CellEstimateRows { get; private set; } = [];

    public bool HasCellEstimates => CellEstimateRows.Count > 0;

    private void OnRowStagedForEstimates(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParameterRowViewModel.StagedExpression) or nameof(ParameterRowViewModel.StagedUnit)
            && _target?.CellRef is { Length: > 0 } && sender is ParameterRowViewModel row && Rows.Contains(row))
            RefreshCellEstimates();
    }

    /// <summary>The instance's parameters with each row's STAGED value over them: what the user has typed, committed or not.</summary>
    private IEnumerable<EditableParameter> StagedParameters()
    {
        var staged = Rows.GroupBy(r => r.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var p in _target!.Parameters)
            yield return staged.TryGetValue(p.Name, out var r)
                ? new EditableParameter { Name = p.Name, Expression = r.StagedExpression, Unit = r.StagedUnit }
                : p;
    }

    private void RefreshCellEstimates()
    {
        IReadOnlyList<CellEstimateRow> rows = [];
        if (_target?.CellRef is { Length: > 0 } cellRef && _schematicVm is { } svm)
        {
            try
            {
                var ccell = CellSymbolResolver.ResolveCcell(cellRef, svm.EditModel.SchematicDirectory ?? "", svm.KitWorkspaceRoot);
                rows = [.. CircuitRF.Design.Cells.CellEstimates.Evaluate(ccell, StagedParameters())
                          .Select(r => new CellEstimateRow(r.Name, r.Text, r.Note ?? "",
                                       r.Description is { Length: > 0 } d ? $"{d} Estimated from the geometry — a readout, not an input."
                                                                          : "Estimated from the geometry — a readout, not an input."))];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { rows = []; }
        }
        CellEstimateRows = rows;
        OnPropertyChanged(nameof(CellEstimateRows));
        OnPropertyChanged(nameof(HasCellEstimates));
    }

    private void RefreshMmicReadout()
    {
        RefreshCellEstimates();
        string text = "", note = "", resistance = "";
        if (IsMmicReadoutTarget)
        {
            var tech = (_schematicVm is { } svmTech ? SchematicTechnology.Of(svmTech.EditModel) : null);
            text = MmicPassiveInjection.Readout(tech, _target!.Symbol, _target.Parameters, out string? n) ?? "";
            note = n ?? "";
            if (text.Length > 0 && MmicPassiveInjection.GeometryOf(_target.Parameters) is { } geometry)
                resistance = MmicPassiveInjection.ResistanceReadout(tech, _target.Symbol, geometry) ?? "";
        }
        MmicResistanceText = resistance;
        MmicReadoutText = text;
        MmicReadoutNote = note;
        OnPropertyChanged(nameof(IsMmicReadoutTarget));
        OnPropertyChanged(nameof(MmicReadoutLabel));
        OnPropertyChanged(nameof(MmicReadoutText));
        OnPropertyChanged(nameof(MmicReadoutNote));
        OnPropertyChanged(nameof(HasMmicReadoutNote));
        OnPropertyChanged(nameof(MmicResistanceText));
        OnPropertyChanged(nameof(HasMmicResistance));
    }
}

/// <summary>One estimate row: the name, "≈ value unit" (empty with a note when there is none), and the tooltip.</summary>
public sealed record CellEstimateRow(string Name, string Text, string Note, string Tip)
{
    public bool HasNote => Note.Length > 0;
}

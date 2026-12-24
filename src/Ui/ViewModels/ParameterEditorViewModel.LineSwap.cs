namespace CircuitRF.Ui.ViewModels;

// brief-artsch-11 R-as11-5: for a line component the type field is a combo among the lines, or the pairs, it can become, and
// choosing one is the context menu's Swap Line Type for this one component — the same SchematicViewModel call,
// so the two cannot swap differently. The rows rebuild on the model change the swap raises; the Z0 readout below
// them then shows what the new type makes of the same geometry.

public partial class ParameterEditorViewModel
{
    /// <summary>True for a line component: the type field is then the line-type combo.</summary>
    public bool IsLineSwapTarget => LineTypeSwap.IsSwappable(_target);

    private IReadOnlyList<SymbolKind> LineTypes => _target is null ? [] : LineTypeSwap.KindsFor(_target.Symbol);

    /// <summary>The combo's rows: the types this one swaps among.</summary>
    public IReadOnlyList<string> LineTypeOptions => ReferenceEquals(LineTypes, LineTypeSwap.PairKinds) ? PairNames : LineNames;
    private static readonly IReadOnlyList<string> LineNames = [.. LineTypeSwap.LineKinds.Select(LineTypeSwap.MenuName)];
    private static readonly IReadOnlyList<string> PairNames = [.. LineTypeSwap.PairKinds.Select(LineTypeSwap.MenuName)];

    /// <summary>The selected row: the target's own type. Setting another one swaps it.</summary>
    public int LineTypeIndex
    {
        get => _target is null ? -1 : LineTypes.ToList().IndexOf(_target.Symbol);
        set
        {
            if (_target is null || _schematicVm is null || !IsLineSwapTarget) return;
            // The box also says -1, or an old row, while its rows are being changed for another target
            if (_lineTypesChanging || value < 0 || value >= LineTypes.Count || LineTypes[value] == _target.Symbol) return;
            _ = SwapLineTypeAsync(LineTypes[value]);
        }
    }
    private bool _lineTypesChanging;

    private async Task SwapLineTypeAsync(SymbolKind toType)
    {
        if (_target is null || _schematicVm is null) return;
        await _schematicVm.SwapLineTypeAsync([_target], toType);
        // A refused swap leaves the type as it was — and the combo, which already moved, must say so.
        OnPropertyChanged(nameof(LineTypeIndex));
    }

    private void NotifyLineSwapState()
    {
        OnPropertyChanged(nameof(IsLineSwapTarget));
        _lineTypesChanging = true;
        OnPropertyChanged(nameof(LineTypeOptions));
        _lineTypesChanging = false;
        OnPropertyChanged(nameof(LineTypeIndex));
    }
}

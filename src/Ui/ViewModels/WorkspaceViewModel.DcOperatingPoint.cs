using CommunityToolkit.Mvvm.Input;
using CircuitRF.Ui.Schematic;

namespace CircuitRF.Ui.ViewModels;

public partial class WorkspaceViewModel
{
    /// <summary>View ▸ Show DC Operating Point: the active tab's last DC run, as text on its canvas
    /// (<see cref="DcOperatingPoint"/>), on or off. Off by default; follows Push In; greyed once the drawing changes.</summary>
    [RelayCommand(CanExecute = nameof(IsSchematicDocumentActive))]
    private void ToggleDcOperatingPoint()
    {
        if (ResolveActiveDocumentForCommands() is not SchematicDocument sd) return;
        sd.ShowDcOp = !sd.ShowDcOp;
        OnPropertyChanged(nameof(IsDcOperatingPointShown));
    }

    /// <summary>Whether the active schematic shows its DC operating point — the menu item's check.</summary>
    public bool IsDcOperatingPointShown => ResolveActiveDocumentForCommands() is SchematicDocument { ShowDcOp: true };
}

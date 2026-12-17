// Which of two overlapping placements is on top: the later one in the layout. It is drawn and picked over the other, and inside a
// package it stands on it (InsideParts).

namespace CircuitRF.Ui.Layout;

public partial class LayoutEditorViewModel
{
    public LayoutCommandAvailability OrderAvailability
        => _selectedInstanceIndices.Count > 0 ? new(true, null) : new(false, "Select a placed cell first.");

    public void BringSelectionToFront() => Reorder(toFront: true);

    public void SendSelectionToBack() => Reorder(toFront: false);

    private void Reorder(bool toFront)
    {
        var moved = _selectedInstanceIndices.Where(i => i >= 0 && i < Model.Instances.Count).Order().ToList();
        int first = toFront ? Model.Instances.Count - moved.Count : 0;
        if (moved.Count == 0 || moved.SequenceEqual(Enumerable.Range(first, moved.Count))) return;   // already there
        Execute(new Commands.Layout.ReorderInstancesCommand(Model, moved, toFront, now => SetInstanceSelection(now, clearOtherKind: false)));
    }
}

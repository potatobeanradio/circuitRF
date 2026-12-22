using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Commands.Layout;

/// <summary>Moves placements to the end of the drawing order (front) or to its start (back), keeping their order among themselves.</summary>
/// <param name="selected">Told where the moved placements are after each step, undo included: a selection is by index.</param>
internal sealed class ReorderInstancesCommand(LayoutView view, IEnumerable<int> indices, bool toFront, Action<IReadOnlyList<int>> selected) : IUiCommand
{
    private readonly LayoutInstance[] _before = [.. view.Instances];
    private readonly int[] _moved = [.. indices.Distinct().Order()];

    public string Description => toFront ? "Bring to Front" : "Send to Back";

    public void Execute()
    {
        var moved = _moved.Select(i => _before[i]).ToList();
        var rest = _before.Where((_, i) => Array.BinarySearch(_moved, i) < 0).ToList();
        Set(toFront ? [.. rest, .. moved] : [.. moved, .. rest], Enumerable.Range(toFront ? rest.Count : 0, moved.Count));
    }

    public void Undo() => Set(_before, _moved);

    private void Set(IReadOnlyList<LayoutInstance> order, IEnumerable<int> now)
    {
        lock (view.RenderLock)
        {
            for (int i = 0; i < order.Count; i++) view.Instances[i] = order[i];
            view.NotifyChanged(LayoutChangeInfo.InstancesOnly);
        }
        selected([.. now]);
    }
}

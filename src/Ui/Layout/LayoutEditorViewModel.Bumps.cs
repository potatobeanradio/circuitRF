using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Layout;

namespace CircuitRF.Ui.Layout;

/// <summary>A die's bumps and the lands under them (docs/design/flip-chip.md §4).</summary>
public sealed partial class LayoutEditorViewModel
{
    /// <summary>The workspace's Add Bumps…, for a placed die, or for this layout when null.</summary>
    public Func<LayoutInstance?, Task> AddBumps { get; set; } = _ => Task.CompletedTask;

    /// <summary>Whether a placed part is a die with no bumps: none of its own, and none drawn here for it.</summary>
    public bool CanAddBumps(int index)
    {
        if (Technology is null || index >= Model.Instances.Count
            || CellLayoutResolver.Resolve(Model.Instances[index], InstanceBaseDir, Technology) is not { State: CellLayoutState.Resolved, SourceView: { } cell, ResolvedCellDir: { } dir }) return false;
        var inst = Model.Instances[index];
        if (!ChipCells.IsChip(inst, cell, dir, Technology) || BumpLands.HasBumps(inst, cell, dir, Technology)) return false;
        string path = LayoutDesignFlatten.PathOf(inst, index);
        return Bonds.Parts.Parts.FirstOrDefault(p => p.Path == path) is not { Joints.Count: > 0 };
    }

    /// <summary>The lands a placement draws in this layout.</summary>
    public IReadOnlyList<LayoutShape> LandsOf(int index)
        => index < Model.Instances.Count ? BumpLands.Of(Model.Instances, index, InstanceBaseDir, Technology) : [];

    public void SetSelectedInstanceLands(PartLands lands)
        => ReplaceSelectedInstance(src => { var c = LayoutGeometry.Clone(src); c.Lands = lands; return c; });

    /// <summary>The selected part's lands become ordinary shapes, and it draws none of its own, in one step.</summary>
    public void ConvertSelectedInstanceLands()
    {
        if (_selectedInstanceIndices is not [var index] || LandsOf(index) is not { Count: > 0 } lands) return;
        var before = Model.Instances[index];
        var after = LayoutGeometry.Clone(before);
        after.Lands = PartLands.None;
        Execute(new CompositeCommand(new ReplaceInstanceCommand(Model, index, before, after),
                                     new ReplaceShapesCommand(Model, [], [.. lands.Select(LayoutGeometry.Clone)], "Convert Lands to Shapes")));
    }

    /// <summary>Shapes added in one step.</summary>
    public void AddShapes(IReadOnlyList<LayoutShape> shapes, string description) => Execute(new ReplaceShapesCommand(Model, [], shapes, description));
}

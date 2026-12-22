using System.Collections.Generic;
using System.Linq;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Layout;

namespace CircuitRF.Ui.Layout;

// brief-sdl-4 R-sdl4-2: what the layout editor offers for re-runs that respect hand edits — the lock, and the
// selection Re-snap acts on. Nothing here decides a position: Lock is a flag the planner reads, and Re-snap and
// Restore Removed Parts are Update Layout from Schematic with an argument (WorkspaceViewModel.LayoutHandEdits).
public partial class LayoutEditorViewModel
{
    /// <summary>Some selected placement, shape or wire is not locked — Lock Position has something to do.</summary>
    public bool CanLockSelection => SelectionLocks().Any(l => !l);

    /// <summary>Some selected placement, shape or wire is locked — Unlock Position has something to do.</summary>
    public bool CanUnlockSelection => SelectionLocks().Any(l => l);

    /// <summary>Whether the whole selection, placements and shapes, is locked: true, false, or null when mixed or empty.</summary>
    public bool? SelectionLockedState
    {
        get
        {
            var locks = SelectionLocks().Distinct().ToList();
            return locks.Count == 1 ? locks[0] : null;
        }
    }

    private IEnumerable<bool> SelectionLocks() =>
        SelectedInstanceIndices.Where(i => i >= 0 && i < Model.Instances.Count).Select(i => Model.Instances[i].Locked)
            .Concat(SelectedIndices.Where(i => i >= 0 && i < Model.Shapes.Count).Select(i => Model.Shapes[i].Locked))
            .Concat(SelectedWireLocks());

    private IEnumerable<bool> SelectedWireLocks()
    {
        if (WireEditor is not { } editor) return [];
        var wires = editor.Design.AllWires().ToList();
        return editor.Selection.TouchedWires().Where(i => i >= 0 && i < wires.Count).Select(i => wires[i].Locked);
    }

    /// <summary>The schematic ids of the selected placements and port labels Update Layout from Schematic generated —
    /// what Re-snap acts on (brief-sdl-5 D3: a port label goes back on its pin). Empty when none is linked.</summary>
    public IReadOnlySet<string> SelectedSchematicIds =>
        SelectedInstanceIndices.Where(i => i < Model.Instances.Count)
                               .Select(i => Model.Instances[i].SchematicId)
                               .Concat(SelectedIndices.Where(i => i >= 0 && i < Model.Shapes.Count)
                                                      .Select(i => (Model.Shapes[i] as LabelShape)?.SchematicId))
                               .OfType<string>().Where(s => s.Length > 0)
                               .ToHashSet(System.StringComparer.Ordinal);

    /// <summary>A selected port label was placed by Update Layout from Schematic — Re-snap is offered for it.</summary>
    public bool SelectionHasLinkedPort =>
        SelectedIndices.Any(i => i >= 0 && i < Model.Shapes.Count && Model.Shapes[i] is LabelShape { IsPort: true, SchematicId.Length: > 0 });

    /// <summary>Lock Position / Unlock Position, and the Properties panel's Locked boxes: the whole selection, placements,
    /// shapes AND wires, one undo step (the wires are on their own history, joined by one edit stamp). A locked item stays put when the rest of a selection is dragged, nudged, rotated or
    /// scaled; a locked part also never moves during Update Layout from Schematic and holds its side of a change.</summary>
    public void SetSelectionLocked(bool locked)
    {
        string description = locked ? "Lock Position" : "Unlock Position";
        IUiCommand? cmd = null;
        using var editGroup = EditSequence.Group();

        if (WireEditor is { } editor && editor.SetWiresLocked(editor.Selection.TouchedWires(), locked) > 0)
            WireHistoryChanged?.Invoke();

        var edits = new List<(int, LayoutInstance, LayoutInstance)>();
        foreach (int i in SelectedInstanceIndices)
        {
            if (i < 0 || i >= Model.Instances.Count || Model.Instances[i].Locked == locked) continue;
            var after = LayoutGeometry.Clone(Model.Instances[i]);
            after.Locked = locked;
            edits.Add((i, Model.Instances[i], after));
        }
        if (edits.Count > 0) cmd = new SetInstanceLabelsCommand(Model, edits, description);

        foreach (int i in SelectedIndices)
        {
            if (i < 0 || i >= Model.Shapes.Count || Model.Shapes[i].Locked == locked) continue;
            var shape = Model.Shapes[i];
            IUiCommand set = new SetShapeFieldCommand<bool>(Model, description, !locked, locked, v => shape.Locked = v,
                                                            LayoutChangeInfo.Updated([i]));
            cmd = cmd is null ? set : new CompositeCommand(cmd, set);
        }

        if (cmd is not null) Execute(cmd);
        RebuildOverlay();
    }
}

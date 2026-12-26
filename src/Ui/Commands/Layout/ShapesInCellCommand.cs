using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Design.Layout;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Commands.Layout;

/// <summary>Shapes added to a placed cell from the layout that places it, as an entry of that layout's history. The cell's own history has the edit too, and
/// either may undo it: this one looks at what the cell holds now, since the cell can be edited, saved and opened again in between.</summary>
/// <param name="cell">The cell's editing session as it is now.</param>
/// <param name="shown">Called when the cell has changed.</param>
/// <param name="gone">Called when there was nothing left to undo.</param>
internal sealed class ShapesInCellCommand(Func<LayoutEditorViewModel> cell, IReadOnlyList<LayoutShape> shapes, string description,
                                          Action shown, Action gone) : IUiCommand, IEditsElsewhere
{
    private IUiCommand? _entry;   // the cell's own

    public string Description => description;

    public void Execute()
    {
        var session = cell();
        if (Found(session.Model).Count > 0) return;   // put back there already
        if (_entry is not null && ReferenceEquals(session.UndoRedo.TopRedo, _entry)) session.UndoRedo.Redo();
        else session.Execute(_entry = new ReplaceShapesCommand(session.Model, [], [.. shapes.Select(LayoutGeometry.Clone)], description));
        shown();
    }

    public void Undo()
    {
        var session = cell();
        var found = Found(session.Model);
        if (found.Count == 0) { gone(); return; }
        if (_entry is not null && ReferenceEquals(session.UndoRedo.TopUndo, _entry)) session.UndoRedo.Undo();
        else session.Execute(new ReplaceShapesCommand(session.Model, found, [], "Undo " + description));
        shown();
    }

    // One of the cell's for each of these, by what it is: a cell opened again holds other objects.
    private List<(int Index, LayoutShape Before)> Found(LayoutView view)
    {
        var left = shapes.Select(Key).ToList();
        var found = new List<(int, LayoutShape)>();
        for (int i = 0; i < view.Shapes.Count && left.Count > 0; i++)
            if (left.Remove(Key(view.Shapes[i]))) found.Add((i, view.Shapes[i]));
        return found;
    }

    private static (Type, LayerKey, Bbox) Key(LayoutShape s) => (s.GetType(), s.Layer, LayoutGeometry.BboxOf(s));
}

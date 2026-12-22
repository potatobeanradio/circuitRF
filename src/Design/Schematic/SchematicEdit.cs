// Framework-free. No Avalonia.
//
// A change to a schematic, described as data below the UI firewall, so that a function which works out what to change in a
// schematic can live where the command line reaches it. The schematic editor turns each into a command on its undo stack;
// a headless caller applies the list with ApplyTo and saves. The same list either way, so the two cannot drift apart —
// SchematicLayoutPlan's rule for the layout, applied to the schematic.

namespace CircuitRF.Design.Schematic;

/// <summary>One change to a <see cref="SchematicEditModel"/>, as data.</summary>
public abstract record SchematicEdit
{
    /// <summary>A new component added.</summary>
    public sealed record PlaceComponent(EditableComponent Component) : SchematicEdit;

    /// <summary>One parameter's expression and unit set.</summary>
    public sealed record EditParameter(EditableParameter Parameter, string Expression, string Unit) : SchematicEdit;

    /// <summary>A component's whole parameter list replaced.</summary>
    public sealed record SetParameters(EditableComponent Component, IReadOnlyList<EditableParameter> Parameters) : SchematicEdit;

    /// <summary>Components (and anything else) removed by id; the editor's Delete.</summary>
    public sealed record Delete(IReadOnlyList<string> Ids) : SchematicEdit;

    /// <summary>
    /// <paramref name="edits"/> applied to <paramref name="model"/> in order, with no undo — for a headless caller, and for the
    /// gate that proves the editor's commands apply exactly this.
    /// </summary>
    public static void ApplyTo(SchematicEditModel model, IEnumerable<SchematicEdit> edits)
    {
        foreach (var edit in edits)
        {
            switch (edit)
            {
                case PlaceComponent place:
                    model.Components.Add(place.Component);
                    break;
                case EditParameter p:
                    p.Parameter.Expression = p.Expression;
                    p.Parameter.Unit = p.Unit;
                    break;
                case SetParameters set:
                    set.Component.Parameters.Clear();
                    foreach (var p in set.Parameters) set.Component.Parameters.Add(p.Clone());
                    break;
                case Delete del:
                    var ids = del.Ids.ToHashSet(StringComparer.Ordinal);
                    var gone = model.Components.Where(c => ids.Contains(c.Id)).ToList();
                    var goneWires = model.Wires.Where(w => ids.Contains(w.Id)).ToList();
                    var labels = SchematicDeletion.LabelsLeftNaming(model, gone, goneWires).ToHashSet();
                    model.Components.RemoveAll(c => ids.Contains(c.Id));
                    model.Wires.RemoveAll(w => ids.Contains(w.Id));
                    model.CanvasObjects.RemoveAll(o => ids.Contains(o.Id));
                    model.NetLabels.RemoveAll(l => ids.Contains(l.Id) || labels.Contains(l));
                    model.Dots.RemoveAll(d => ids.Contains(d.Id));
                    break;
            }
        }
        model.NotifyChanged();
    }
}

/// <summary>What a deletion takes with it beyond what was named.</summary>
public static class SchematicDeletion
{
    /// <summary>
    /// The unanchored net labels that stand on a pin of <paramref name="gone"/> and on nothing that stays: once every pin and
    /// wire under such a label is removed it names nothing, and would rename whatever is drawn there next.
    /// </summary>
    public static IEnumerable<EditableNetLabel> LabelsLeftNaming(
        SchematicEditModel model, IReadOnlyCollection<EditableComponent> gone, IReadOnlyCollection<EditableWire> goneWires)
    {
        if (gone.Count == 0) yield break;
        const double tol = SchematicEditModel.ConnectTolerance;
        var goneSet = gone.ToHashSet();
        var goneWireSet = goneWires.ToHashSet();
        var pins = gone.SelectMany(c => model.PortDefsOf(c).Select(d => model.PortWorldOf(c, d))).ToList();

        bool Touched(double x, double y)
            => model.Components.Any(c => !goneSet.Contains(c)
                   && model.PortDefsOf(c).Any(d => model.PortWorldOf(c, d) is var p
                                                   && SchematicGeometry.CoincidentPoints(p.X, p.Y, x, y, tol)))
               || model.Wires.Any(w => !goneWireSet.Contains(w) && OnWire(w, x, y, tol));

        foreach (var l in model.NetLabels)
        {
            if (l.IsAnchored) continue;
            if (!pins.Any(p => SchematicGeometry.CoincidentPoints(p.X, p.Y, l.X, l.Y, tol))) continue;
            if (Touched(l.X, l.Y)) continue;
            yield return l;
        }
    }

    private static bool OnWire(EditableWire w, double x, double y, double tol)
    {
        var pts = w.Points;
        if (pts.Count == 1) return SchematicGeometry.CoincidentPoints(pts[0].X, pts[0].Y, x, y, tol);
        for (int i = 0; i + 1 < pts.Count; i++)
            if (SchematicGeometry.PointOnSegment(x, y, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, tol)) return true;
        return false;
    }
}

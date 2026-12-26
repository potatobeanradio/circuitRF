// Which layer the selected shapes are on: the right-click menu's Layer and Copy to Layer, and the Properties Layer box.

using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.Layout;

/// <summary>One row of a layer submenu. <paramref name="Holds"/>: at least one of the shapes is on it.
/// <paramref name="Hidden"/>: this view does not draw it.</summary>
public sealed record ShapeLayerChoice(LayerPickerItem Layer, bool Holds, bool Hidden, LayoutCommandAvailability Move, LayoutCommandAvailability Copy);

public sealed partial class LayoutEditorViewModel
{
    /// <summary>
    /// The shapes the menu's layer rows act on: the selected shapes wherever the press landed, as Rotate and Duplicate do, so
    /// every row of one menu acts on the same things. With nothing selected, the shape a click there would pick. Empty when that
    /// is a placed part: it has no layer of its own, and the plane under it is not what was pointed at.
    /// </summary>
    public IReadOnlyList<int> LayerMenuShapes(double wx, double wy, long tolDbu)
    {
        if (ValidSelectedIndices is { Count: > 0 } selected) return selected;
        if (_selectedInstanceIndices.Count > 0 || _selectedRulerIndices.Count > 0) return [];
        var picks = BuildPickStack((long)Math.Round(wx), (long)Math.Round(wy), tolDbu);
        return picks.Count > 0 && picks[0].Kind == LayoutPickKind.Shape ? [picks[0].Index] : [];
    }

    /// <summary>The Layer: box's layers, in its order, and what each can do for <paramref name="indices"/>.</summary>
    public IReadOnlyList<ShapeLayerChoice> ShapeLayerChoices(IReadOnlyList<int> indices)
    {
        var shapes = indices.Select(i => Model.Shapes[i]).ToList();
        var drills = DrillLayerKeys();
        return [.. AvailableLayers.Select(item => new ShapeLayerChoice(item,
            shapes.Any(s => s.Layer == item.Key),
            !DrawsLayer(item.Key),
            shapes.All(s => s.Layer == item.Key) ? new(false, "Already on this layer.")
                : !MovableToLayer(shapes, item.Key, drills).Any() ? new(false, ViaLayerReason) : new(true, null),
            CopyableToLayer(shapes, item.Key, drills).Any() ? new(true, null)
                : new(false, shapes.Exists(s => s is ViaShape && s.Layer != item.Key) ? ViaLayerReason : "Already on this layer.")))];
    }

    private const string ViaLayerReason = "A via goes only on a via layer.";

    /// <summary>Whether <paramref name="indices"/> holds anything Copy to Layer copies: not a port or a picture.</summary>
    public bool CanCopyToLayer(IReadOnlyList<int> indices) => indices.Any(i => CopiesToLayer(Model.Shapes[i]));

    // A copied port would be another EM port with a number of its own, and a picture is drawn behind every layer.
    private static bool CopiesToLayer(LayoutShape shape) => shape is not (BitmapShape or LabelShape { IsPort: true });

    private static bool ViaFits(LayoutShape shape, LayerKey layer, HashSet<LayerKey> drills)
        => shape is not ViaShape || drills.Count == 0 || drills.Contains(layer);

    private static IEnumerable<LayoutShape> CopyableToLayer(IEnumerable<LayoutShape> shapes, LayerKey layer, HashSet<LayerKey> drills)
        => shapes.Where(s => s.Layer != layer && CopiesToLayer(s) && ViaFits(s, layer, drills));

    /// <summary>A via joins two metals from its via layer and does nothing on any other. A port selected with other shapes goes with
    /// the metal it is on, and stays when that metal is not among them; a port on its own goes where it is told.</summary>
    private static IEnumerable<LayoutShape> MovableToLayer(IReadOnlyList<LayoutShape> shapes, LayerKey layer, HashSet<LayerKey> drills)
    {
        bool portsOnly = shapes.All(s => s is LabelShape { IsPort: true });
        var metal = shapes.Where(s => s is not (LabelShape or BitmapShape)).Select(s => s.Layer).ToHashSet();
        return shapes.Where(s => s.Layer != layer && ViaFits(s, layer, drills)
                                 && (portsOnly || s is not LabelShape { IsPort: true } port || metal.Contains(port.PortLayer ?? port.Layer)));
    }

    /// <summary>Puts the shapes on <paramref name="layer"/> as one undo step, and selects them when they were not.</summary>
    public void MoveShapesToLayer(IReadOnlyList<int> indices, LayerKey layer)
    {
        var shapes = indices.Select(i => Model.Shapes[i]).ToList();
        var moved = MovableToLayer(shapes, layer, DrillLayerKeys()).ToList();
        if (moved.Count > 0)
        {
            // The port's conductor is named beside its layer, so it follows. Generated copper the designer changed is the designer's.
            var before = moved.Select(s => (Shape: s, s.Layer, s.Generated, PortLayer: (s as LabelShape)?.PortLayer)).ToList();
            bool withMetal = moved.Exists(s => s is not LabelShape);
            Execute(new Commands.Layout.SetShapeFieldCommand<bool>(Model, "Layer", false, true, on =>
            {
                foreach (var b in before)
                {
                    b.Shape.Layer = on ? layer : b.Layer;
                    b.Shape.Generated = on ? null : b.Generated;
                    if (withMetal && b.Shape is LabelShape { IsPort: true } port && b.PortLayer is not null)
                        port.PortLayer = on ? layer : b.PortLayer;
                }
            }));
            if (!DrawsLayer(layer)) SetSelection(_selectedIndices.Where(i => !moved.Contains(Model.Shapes[i])).ToList(), clearOtherKind: false);
            else if (!indices.All(_selectedIndices.Contains)) SetSelection(indices);
        }
        int left = shapes.Count(s => s.Layer != layer);
        if (left > 0 || !DrawsLayer(layer)) ReportLayerChange("Moved", moved.Count, layer, left);
    }

    /// <summary>Copies the shapes onto <paramref name="layer"/> in place, as one undo step. The copies become the selection, unless
    /// this view hides their layer.</summary>
    public void CopyShapesToLayer(IReadOnlyList<int> indices, LayerKey layer)
    {
        var shapes = indices.Select(i => Model.Shapes[i]).ToList();
        var source = CopyableToLayer(shapes, layer, DrillLayerKeys()).ToList();
        if (source.Count > 0)
        {
            var copies = LayoutFragment.Translate(source, 0, 0);
            foreach (var copy in copies) copy.Layer = layer;
            var (wasShapes, wasInstances, wasRulers) = (_selectedIndices.ToList(), _selectedInstanceIndices.ToList(), _selectedRulerIndices.ToList());
            InsertPastedMixed(copies, [], "Copy to Layer");
            if (!DrawsLayer(layer)) ReplaceMixedSelection(wasShapes, wasInstances, wasRulers);
        }
        // The copy lies exactly over or under the original, so it is said as well as shown.
        ReportLayerChange("Copied", source.Count, layer, shapes.Count(s => s.Layer != layer) - source.Count);
    }

    private void ReportLayerChange(string verb, int count, LayerKey layer, int left)
    {
        string name = AvailableLayers.FirstOrDefault(l => l.Key == layer)?.Name ?? layer.ToString();
        string Shapes(int n) => n == 1 ? "1 shape" : $"{n} shapes";
        _messageSink?.Info($"{verb} {Shapes(count)} to {name}{(DrawsLayer(layer) ? "" : ", which is hidden")}."
                           + (left > 0 ? $" {Shapes(left)} not {verb.ToLowerInvariant()}: ports stay with their metal, vias on a via layer." : ""));
    }

    private bool DrawsLayer(LayerKey layer) => DrawTechnology?.Layers.FirstOrDefault(l => l.Key == layer)?.Visible ?? IsLayerShown(layer);
}

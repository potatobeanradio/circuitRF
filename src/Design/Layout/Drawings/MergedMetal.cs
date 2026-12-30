using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Em;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Drawings;

/// <summary>A layout as it is made: on each metal, everything that touches is one piece. A line of several parts, or a pad over a line, has no edges
/// between them in copper, though each is a shape of its own in the layout.</summary>
public static class MergedMetal
{
    /// <summary><paramref name="view"/> with nothing placed in it: every placed cell's shapes are its own, and each conductor's are joined.</summary>
    public static LayoutView Of(LayoutView view, string clayPath, Technology tech)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(tech);
        var metal = (tech.Stackup?.Layers.Where(l => l.Kind == StackupKind.Conductor).SelectMany(l => l.DrawingLayers) ?? []).ToHashSet();
        var flat = EmGeometry.Flatten(view, clayPath, tech).Shapes;
        bool Copper(LayoutShape s) => metal.Contains(s.Layer) && s is not (LabelShape or BitmapShape);
        // a via's pads are not metal of a layer it is drawn on: it stays as it is
        var (_, regions) = DrcLayerGeometry.Build(flat.Where(s => Copper(s) && s is not ViaShape), tech, _ => long.MaxValue, []);
        var made = new LayoutView { DbuPerMicron = view.DbuPerMicron, DisplayUnit = view.DisplayUnit, SnapDbu = view.SnapDbu, AngleMode = view.AngleMode, TechRef = view.TechRef };
        foreach (var (layer, paths) in regions.OrderBy(r => r.Key.Layer).ThenBy(r => r.Key.Datatype))
        {
            var clip = new Clipper64();
            clip.AddSubject(paths);
            var tree = new PolyTree64();
            clip.Execute(ClipType.Union, FillRule.NonZero, tree);
            made.Shapes.AddRange(LayoutClipper.FromClipperTree(tree, layer, null));
        }
        made.Shapes.AddRange(flat.Where(s => !Copper(s) || s is ViaShape));
        made.Rulers.AddRange(view.Rulers);
        return made;
    }
}

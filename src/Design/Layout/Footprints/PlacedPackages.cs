// Which packages a layout places, and where each one is. A package is found by its land pattern's generator id, at any depth, so
// nothing about it is stored in the layout: moving it, changing its type or reopening a document that shows it all follow.
//
// One walk, with several readers: the 3D body, the board openings and the bond spots.

using System.Globalization;
using CircuitRF.Design.ThreeD;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>One package placed in a layout, one entry per element of an array.</summary>
/// <param name="Path">Its name from the layout down: <c>PKG1</c>, <c>X1/PKG1</c>, <c>PKG1[0,1]</c> for an array's element.</param>
/// <param name="Reference">The land pattern it was placed as.</param>
/// <param name="Body">Its type's dimensions, at the flange thickness it was placed with.</param>
/// <param name="Placement">Its placement in the layout's own frame, every level above it composed in; never an array.</param>
/// <param name="LandLayer">The copper its lands are on: the bottom copper for one placed on the bottom.</param>
/// <param name="RootIndex">The index, in the layout's own instances, of the one it is or is inside.</param>
public sealed record PlacedPackage(string Path, FootprintRef Reference, PackageBody Body, LayoutInstance Placement, LayerKey LandLayer, int RootIndex)
{
    public bool OnBottom => Placement.Side == PlacementSide.Bottom;

    /// <summary>A point of the package's frame, millimetres, in the layout's frame, DBU.</summary>
    public (double X, double Y) At(decimal xMm, decimal yMm, int dbuPerMicron)
    {
        double s = Placement.Mag * 1000.0 * dbuPerMicron, x = (double)xMm * s * (Placement.MirrorX ? -1 : 1), y = (double)yMm * s;
        var (c, d) = LayoutAngle.CosSin(Placement.RotationDegrees);
        return (Placement.X + x * c - y * d, Placement.Y + x * d + y * c);
    }

    /// <summary>The package's frame carried into the layout's, metres, with its seat at <paramref name="seatM"/>: the top of the
    /// copper its leads stand on, or the underside of the bottom copper. On the bottom the package hangs.</summary>
    public C3dTransform Transform(double seatM, int dbuPerMicron)
    {
        var (c, s) = LayoutAngle.CosSin(Placement.RotationDegrees);
        double mx = Placement.MirrorX ? -1 : 1, up = OnBottom ? -1 : 1;
        return new C3dTransform(c * mx, -s, 0, s * mx, c, 0, 0, 0, up,
                                C3dLowering.Metres(Placement.X, dbuPerMicron), C3dLowering.Metres(Placement.Y, dbuPerMicron),
                                seatM + up * (double)(Body.SeatMm / 1000m));
    }
}

public static class PlacedPackages
{
    /// <summary>Every package <paramref name="view"/> places. A cell that does not resolve places none here: whoever draws the layout
    /// reports it.</summary>
    /// <param name="clayPath">Where the layout was read from: a cell reference is relative to it.</param>
    public static IReadOnlyList<PlacedPackage> Of(LayoutView view, string? clayPath, Technology? tech)
    {
        ArgumentNullException.ThrowIfNull(view);
        return view.Instances.Count == 0 || string.IsNullOrEmpty(clayPath) ? []
             : Of(view.Instances, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(clayPath)) ?? "", tech);
    }

    /// <summary>The same for a list of placements, their references relative to <paramref name="baseDir"/>.</summary>
    public static IReadOnlyList<PlacedPackage> Of(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech)
    {
        var found = new List<PlacedPackage>();
        var holdsNone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // cells with no package at any depth
        for (int i = 0; i < instances.Count; i++)
            Walk(instances[i], LayoutDesignFlatten.PathOf(instances[i], i), 0, i);
        return found;

        bool Walk(LayoutInstance inst, string path, int depth, int root)
        {
            if (depth >= CellHierarchy.MaxDepth) return false;
            var res = CellLayoutResolver.Resolve(inst, baseDir, tech);
            if (res is not { State: CellLayoutState.Resolved, View: { } cell, ResolvedCellDir: { } dir } || holdsNone.Contains(dir)) return false;
            var reference = cell.PCellOrigin is { } origin && FootprintRef.IsBuiltInReference(origin.GeneratorId)
                            && FootprintRef.TryParse(origin.GeneratorId, out var r, out _) ? r : null;
            var body = reference?.Body;
            bool any = body is not null;
            // A cell with its own technology is a part of its own: the packages in it stand on its copper, not on this layout's.
            if (body is null && ChipCells.IsChip(inst, res.SourceView ?? cell, dir, tech)) return false;
            if (body is null && cell.Instances.Count == 0) { holdsNone.Add(dir); return false; }

            bool array = inst.Rows > 1 || inst.Cols > 1;
            for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                {
                    string at = array ? string.Create(CultureInfo.InvariantCulture, $"{path}[{row},{col}]") : path;
                    if (body is not null)
                    {
                        var (x, y) = LayoutInstanceTransform.ArrayCellOrigin(inst, row, col);
                        found.Add(new PlacedPackage(at, reference!, body, new LayoutInstance
                        {
                            CellRef = inst.CellRef, X = x, Y = y, RotationDegrees = inst.RotationDegrees, MirrorX = inst.MirrorX,
                            Mag = inst.Mag, Side = inst.Side, SchematicId = inst.SchematicId, RefDes = inst.RefDes,
                        }, LandLayerOf(cell, tech), root));
                        continue;
                    }
                    // From the view as stored, as the flatten composes: ComposeInstances composes the side itself.
                    var children = (res.SourceView ?? cell).Instances;
                    string subDir = CellHierarchy.LayoutBaseDirOf(dir);
                    for (int k = 0; k < children.Count; k++)
                        foreach (var (composed, element) in LayoutInstanceTransform.ComposeEach(inst, row, col, children[k], elements: true))
                        {
                            composed.CellRef = LayoutFlatten.RebaseCellRef(children[k].CellRef, subDir, baseDir);
                            (composed.SchematicId, composed.RefDes) = (children[k].SchematicId, children[k].RefDes);
                            any |= Walk(composed, $"{at}/{LayoutDesignFlatten.PathOf(children[k], k)}{element}", depth + 1, root);
                        }
                }
            if (!any) holdsNone.Add(dir);
            return any;
        }
    }

    /// <summary>The copper a land pattern's lands are on.</summary>
    private static LayerKey LandLayerOf(LayoutView cell, Technology? tech)
        => cell.Shapes.FirstOrDefault(s => tech?.Stackup.Layers.Any(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(s.Layer)) ?? true)?.Layer
           ?? cell.Shapes.FirstOrDefault()?.Layer ?? default;
}

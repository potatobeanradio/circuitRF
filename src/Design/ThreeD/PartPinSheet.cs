using CircuitRF.Design.Workspace;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Design.ThreeD;

/// <summary>Where the pin of a part standing in a package is, and the upright sheet across it that a lumped port to the metal below stands on. DBU.</summary>
/// <param name="Pin">The part and its pin, <c>XM1.D</c>.</param>
internal sealed record PartPinSheet(string Pin, double X, double Y, C3dPlane Plane, long Offset, long Across, long Width)
{
    /// <summary>Every pin of every part <paramref name="layout"/> places in <paramref name="packages"/>, all of its own when not given; and of <paramref name="standing"/>, parts that stand on the layout itself.</summary>
    public static IEnumerable<PartPinSheet> Of(LayoutView layout, string clayPath, Technology tech, IReadOnlyList<PlacedPackage>? packages = null, IReadOnlySet<string>? standing = null)
    {
        packages ??= [.. PlacedPackages.Of(layout, clayPath, tech)];
        // a chip on the layout itself is told by its technology being another than the layout's
        Func<string?, string, Technology?>? techAt = null;
        if (standing is not null)
        {
            var (cws, cache) = (WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clayPath)!), new TechnologyCache());
            techAt = (techRef, clay) => TechnologyResolver.ResolveForDocument(techRef, clay, cws, cache).Resolution.Tech;
        }
        foreach (var part in InsideParts.Find(layout.Instances, Path.GetDirectoryName(clayPath)!, tech, packages, layout.DbuPerMicron, techAt: techAt)
                     .Where(f => f.Package is not null || standing is not null && f.Inst.SchematicId is { } id && standing.Contains(id)))
            foreach (var pin in part.Cell.Pins)
            {
                var (c, s) = LayoutAngle.CosSin(part.Inst.RotationDegrees);
                double mx = part.Inst.MirrorX ? -1 : 1, x = part.Inst.X + pin.X * mx * c - pin.Y * s, y = part.Inst.Y + pin.X * mx * s + pin.Y * c;
                double turn = pin.OutwardDeg * Math.PI / 180, ox = Math.Cos(turn) * mx, oy = Math.Sin(turn);
                bool facesX = Math.Abs(ox * c - oy * s) > Math.Abs(ox * s + oy * c);
                yield return new PartPinSheet($"{part.Path}.{pin.Name}", x, y, facesX ? C3dPlane.YZ : C3dPlane.XZ, (long)Math.Round(facesX ? x : y),
                                              (long)Math.Round(facesX ? y : x) - pin.WidthDbu / 2, pin.WidthDbu);
            }
    }
}

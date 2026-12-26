// The lands under a part's bumps (docs/design/flip-chip.md §4.5). They belong to the placement: generated when read, on the outermost copper
// and in the mask of whatever technology receives them, and moving with the part. Nothing here seats a part: a land is under its bump in plan,
// and a part comes to rest on its lands, so the lands are known first.

using System.Runtime.CompilerServices;
using CircuitRF.Design.Cells;

namespace CircuitRF.Design.Layout.Footprints;

public static class BumpLands
{
    /// <summary>A bump a cell offers what holds it: its place in the cell, whether it points away from the bottom, and its land, nm.</summary>
    private readonly record struct Offered(long X, long Y, bool Up, long LandNm);

    private sealed record Known(Technology Own, long Generation, IReadOnlyList<Offered> Bumps);

    private static readonly ConditionalWeakTable<LayoutView, Known> _known = new();
    [ThreadStatic] private static HashSet<string>? _reading;

    /// <summary>The lands of every part of a list of placements.</summary>
    public static IReadOnlyList<LayoutShape> Of(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? host)
    {
        List<LayoutShape>? lands = null;
        for (int i = 0; i < instances.Count; i++)
            if (Of(instances, i, baseDir, host) is { Count: > 0 } more) (lands ??= []).AddRange(more);
        return lands ?? (IReadOnlyList<LayoutShape>)[];
    }

    /// <summary>The lands of one of them, whatever its Lands says, where <paramref name="always"/>.</summary>
    public static IReadOnlyList<LayoutShape> Of(IReadOnlyList<LayoutInstance> instances, int index, string baseDir, Technology? host, bool always = false)
        => (always || instances[index].Lands == PartLands.Automatic)
           && CellLayoutResolver.Resolve(instances[index], baseDir, host) is { State: CellLayoutState.Resolved, View: { } view, ResolvedCellDir: { } dir } r
           ? Of(instances[index], r.SourceView ?? view, dir, instances, index, baseDir, host) : [];

    /// <summary>The same for a placement whose cell is resolved, <paramref name="placed"/> standing in for the one at <paramref name="index"/>.</summary>
    public static IReadOnlyList<LayoutShape> Of(LayoutInstance placed, LayoutView cell, string cellDir, IReadOnlyList<LayoutInstance> instances, int index,
                                                string baseDir, Technology? host)
    {
        if (host is null || ChipCells.OwnTechnologyOfChip(placed, cell, cellDir, host) is not { Bumps.Count: > 0 } own) return [];
        var facing = OfferedBy(cell, cellDir, own).Where(b => b.Up == placed.FaceDown && b.LandNm > 0).ToList();
        if (facing.Count == 0) return [];
        var roles = placed.Side == PlacementSide.Bottom ? SurfaceRoles.For(host).Bottom : SurfaceRoles.For(host).Top;
        var surface = roles.Copper ?? BumpTypes.OuterConductor(host, placed.Side)?.DrawingLayers.Cast<LayerKey?>().FirstOrDefault();
        // In a cavity they are on its floor, which no mask covers.
        if ((placed.StandsOn is { Length: > 0 } ? ChipCells.MetalUnder(host, placed).Cast<LayerKey?>().FirstOrDefault() : surface) is not { } copper) return [];

        // Over a part placed before it, it stands on that part and not on this layout, unless it is set to stand on a layer.
        var under = Enumerable.Range(0, placed.StandsOn is { Length: > 0 } ? 0 : index).Where(j => instances[j].Side == placed.Side && IsPart(instances[j], baseDir, host))
            .Select(j => CellHierarchy.InstanceBbox(instances[j], baseDir)).ToList();
        var lands = new List<LayoutShape>();
        for (int r = 0; r < Math.Max(1, placed.Rows); r++)
            for (int c = 0; c < Math.Max(1, placed.Cols); c++)
                foreach (var bump in facing)
                {
                    var (x, y) = LayoutInstanceTransform.TransformPoint(bump.X, bump.Y, placed, r, c);
                    if (under.Any(b => b.Contains(x, y))) continue;
                    long radius = (long)Math.Round(bump.LandNm * placed.Mag * cell.DbuPerMicron / 2000.0);
                    lands.Add(new CircleShape { Layer = copper, Cx = x, Cy = y, R = radius });
                    if (roles.Soldermask is { } mask && copper == surface) lands.Add(new CircleShape { Layer = mask, Cx = x, Cy = y, R = radius });
                }
        return lands;
    }

    /// <summary>Whether a placement's bumps point at what it is mounted on and its type states a land: whether there is a choice to make.</summary>
    public static bool Offers(LayoutInstance placed, LayoutView cell, string cellDir, Technology? host)
        => ChipCells.OwnTechnologyOfChip(placed, cell, cellDir, host) is { Bumps.Count: > 0 } own && OfferedBy(cell, cellDir, own).Any(b => b.Up == placed.FaceDown && b.LandNm > 0);

    /// <summary>Whether a chip has bumps of its own, whichever way they point.</summary>
    public static bool HasBumps(LayoutInstance placed, LayoutView cell, string cellDir, Technology? host)
        => ChipCells.OwnTechnologyOfChip(placed, cell, cellDir, host) is { Bumps.Count: > 0 } own && OfferedBy(cell, cellDir, own).Count > 0;

    private static bool IsPart(LayoutInstance placed, string baseDir, Technology host)
        => CellLayoutResolver.Resolve(placed, baseDir, host) is { State: CellLayoutState.Resolved, View: { } view, ResolvedCellDir: { } dir } r
           && (ChipCells.IsChip(placed, r.SourceView ?? view, dir, host)
               || view.PCellOrigin is { } made && FootprintRef.TryParse(made.GeneratorId, out var reference, out _) && reference!.Body is not null);

    private static IReadOnlyList<Offered> OfferedBy(LayoutView cell, string cellDir, Technology own)
    {
        long generation = CellLayoutResolver.Generation;
        if (_known.TryGetValue(cell, out var known) && ReferenceEquals(known.Own, own) && known.Generation == generation) return known.Bumps;
        var reading = _reading ??= new(StringComparer.OrdinalIgnoreCase);
        if (!reading.Add(cellDir)) return [];   // a cell that places itself
        try
        {
            string clay = Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Layout), "x.clay");   // any file there resolves the same
            IReadOnlyList<Offered> bumps = [.. PackageBonds.WithParts(cell, clay, own).Parts.OpenBumps.Select(b =>
                new Offered(b.At.X, b.At.Y, b.Up, b.Type.LandDbu is { } land ? Bumps.Nm(land) : 0))];
            _known.AddOrUpdate(cell, new Known(own, generation, bumps));
            return bumps;
        }
        finally { reading.Remove(cellDir); }
    }
}

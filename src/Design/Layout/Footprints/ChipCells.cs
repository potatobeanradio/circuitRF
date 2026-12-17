// Whether a placed cell is a chip: artwork of another technology, which is not this board's whatever layer numbers it shares with it.

using System.Runtime.CompilerServices;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Layout.Footprints;

public static class ChipCells
{
    private sealed record Known(Technology Host, string? Workspace, DateTime WorkspaceStamp, string? TechPath, DateTime TechStamp, Technology? Chip);

    private static readonly ConditionalWeakTable<LayoutView, Known> _known = new();

    /// <summary>Whether <paramref name="cell"/> is a chip where <paramref name="host"/> is the board's technology, its own resolved as opening it
    /// would. Cheap enough for every frame: the answer is kept with the view until the workspace or the technology file changes.</summary>
    public static bool IsChip(LayoutView cell, string cellDir, Technology? host) => OwnTechnologyOfChip(cell, cellDir, host) is not null;

    /// <summary>The chip's own technology when <paramref name="cell"/> is a chip on <paramref name="host"/>, else null: what its layers are drawn in.</summary>
    public static Technology? OwnTechnologyOfChip(LayoutView cell, string cellDir, Technology? host)
    {
        if (host is null || cell.PCellOrigin is not null) return null;
        string clay = Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Layout), "x.clay");   // any file there resolves the same
        string? cws = WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clay));
        if (_known.TryGetValue(cell, out var k) && ReferenceEquals(k.Host, host) && k.Workspace == cws && k.WorkspaceStamp == Stamp(cws) && k.TechStamp == Stamp(k.TechPath))
            return k.Chip;
        var (own, _) = TechnologyResolver.ResolveForDocument(cell.TechRef, clay, null, new TechnologyCache());
        var chip = own.Tech is { } tech && IsChip(cell, cellDir, host, tech) ? tech : null;
        _known.AddOrUpdate(cell, new Known(host, cws, Stamp(cws), own.ResolvedPath, Stamp(own.ResolvedPath), chip));
        return chip;

        static DateTime Stamp(string? path) => path is null ? default : File.GetLastWriteTimeUtc(path);
    }

    /// <summary>The same, its own technology given. A generated cell is drawn in the technology of the layout it is placed in, so it never is one.</summary>
    public static bool IsChip(LayoutView cell, string cellDir, Technology host, Technology own)
    {
        if (ReferenceEquals(own, host) || cell.PCellOrigin is not null) return false;
        if (CellHierarchy.OccupiedLayerKeys(cell, CellHierarchy.LayoutBaseDirOf(cellDir)) is not { } drawn) return false;
        // Artwork on layers its technology does not have was not drawn in it: a land pattern that follows a default since changed.
        if (!drawn.All(key => own.Layers.Any(l => l.Key == key))) return false;
        var metal = own.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).SelectMany(l => l.DrawingLayers).Where(drawn.Contains).ToHashSet();
        return metal.Count > 0 && ExternalWorkspaceGate.LayerTableDifference(host, own, metal) is not null;
    }

    /// <summary>Whether the designators of the parts inside <paramref name="inst"/> are drawn: as it says, or else unless its cell is a chip.
    /// What is inside a module is the board's own parts, and what is inside a chip is not.</summary>
    public static bool InnerDesignatorsShown(LayoutInstance inst, LayoutView cell, string cellDir, Technology? host)
        => inst.ShowInnerRefDes ?? !IsChip(cell, cellDir, host);
}

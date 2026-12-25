// Whether a placed cell is a chip: artwork of another technology, which is not this board's whatever layer numbers it shares with it.
//
// Asked at every level of a hierarchy, against the technology of the layout that places the cell: a die inside a package that is
// itself of another technology than the board is a chip there, and what the package's own cells draw is the package's.

using System.Runtime.CompilerServices;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Layout.Footprints;

public static class ChipCells
{
    private sealed record Known(Technology Host, string? Workspace, DateTime WorkspaceStamp, string? TechPath, DateTime TechStamp, string? TechRef, Technology? Own, bool Chip,
                                IReadOnlySet<LayerKey>? Differs);

    /// <summary>A cell is placed by layouts of more than one technology, so more than one answer is kept: the last few asked for.</summary>
    private const int Keep = 4;
    private static readonly ConditionalWeakTable<LayoutView, Known[]> _known = new();

    /// <summary>Whether <paramref name="cell"/> is a chip where <paramref name="host"/> is the board's technology, its own resolved as opening it
    /// would. Cheap enough for every frame: the answer is kept with the view until the workspace or the technology file changes.</summary>
    public static bool IsChip(LayoutView cell, string cellDir, Technology? host) => OwnTechnologyOfChip(cell, cellDir, host) is not null;

    /// <summary>The chip's own technology when <paramref name="cell"/> is a chip on <paramref name="host"/>, else null: what its layers are drawn in.</summary>
    public static Technology? OwnTechnologyOfChip(LayoutView cell, string cellDir, Technology? host)
        => Of(cell, cellDir, host) is { Chip: true, Own: { } own } ? own : null;

    /// <summary>The technology <paramref name="cell"/>'s shapes, and the cells it places, are read in where <paramref name="host"/> places it.</summary>
    public static Technology? ReadIn(LayoutView cell, string cellDir, Technology? host) => OwnTechnologyOfChip(cell, cellDir, host) ?? host;

    /// <summary>The layer a chip's pin that touches nothing of the board is on there: no technology has it.</summary>
    public static readonly LayerKey OffBoard = new(int.MinValue, 0);

    /// <summary>The board's layer a chip's pin on <paramref name="pin"/> is soldered to: the surface copper on its side, for metal with no
    /// solid material below it in the chip's own stackup, and <see cref="OffBoard"/> for metal above some, which only a wire reaches.</summary>
    public static LayerKey BoardLayerOf(LayerKey pin, Technology own, Technology host, PlacementSide side)
    {
        var surface = side == PlacementSide.Bottom ? SurfaceRoles.For(host).Bottom : SurfaceRoles.For(host).Top;
        if (surface.Copper is not { } copper || Em.EmPinConductor.Of(own, pin) is not { } metal) return OffBoard;
        bool solidBelow = own.Stackup.Layers.SkipWhile(l => !ReferenceEquals(l, metal)).Skip(1)
            .Any(l => l.Kind == StackupKind.Conductor || l is { Kind: StackupKind.Dielectric, Epsr: > 1, ThicknessDbu: > 0, OpenWithLayer: null or "" });
        return solidBelow ? OffBoard : copper;
    }

    /// <summary>For a cell that is no chip, its own technology and the layers it draws on that mean something else there than in
    /// <paramref name="host"/>; null when there are none. Its metal is the host's; a documentation layer it numbers differently is still not
    /// what the host has under that number.</summary>
    public static (Technology Own, IReadOnlySet<LayerKey> Layers)? OwnLayers(LayoutView cell, string cellDir, Technology? host)
        => Of(cell, cellDir, host) is { Chip: false, Own: { } own, Differs: { Count: > 0 } layers } ? (own, layers) : null;

    private static Known? Of(LayoutView cell, string cellDir, Technology? host)
    {
        if (host is null || cell.PCellOrigin is not null) return null;
        string clay = Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Layout), "x.clay");   // any file there resolves the same
        string? cws = WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clay));
        var kept = _known.TryGetValue(cell, out var have) ? have : [];
        Known? resolved = null;   // what is known of its technology by way of another host
        foreach (var k in kept)
        {
            if (k.Workspace != cws || k.TechRef != cell.TechRef || k.WorkspaceStamp != Stamp(cws) || k.TechStamp != Stamp(k.TechPath)) continue;
            if (ReferenceEquals(k.Host, host)) return k;
            resolved ??= k;
        }

        Known made;
        if (resolved is null)
        {
            var (at, _) = TechnologyResolver.ResolveForDocument(cell.TechRef, clay, null, new TechnologyCache());
            made = new Known(host, cws, Stamp(cws), at.ResolvedPath, Stamp(at.ResolvedPath), cell.TechRef, Shared(at.ResolvedPath, at.Tech), false, null);
        }
        else made = resolved with { Host = host, Chip = false, Differs = null };
        // Two tables that agree throughout leave nothing to ask what is drawn on: the ordinary cell, at any depth, costs no walk.
        if (made.Own is { } own && !ReferenceEquals(own, host) && ExternalWorkspaceGate.LayerTableDifference(host, own) is not null && Drawn(cell, cellDir, own) is { } drawn)
            made = IsChip(drawn, host, own) ? made with { Chip = true }
                 : made with { Differs = drawn.Where(key => ExternalWorkspaceGate.LayerTableDifference(host, own, new HashSet<LayerKey> { key }) is not null).ToHashSet() };
        // Replaced whole, never edited: the renderer asks from its own thread.
        _known.AddOrUpdate(cell, [made, .. kept.Where(k => !ReferenceEquals(k.Host, host)).Take(Keep - 1)]);
        return made;

        static DateTime Stamp(string? path) => path is null ? default : File.GetLastWriteTimeUtc(path);
    }

    /// <summary>One object for one technology file while it does not change: what is kept above is kept by it, and every cell of a kit names the
    /// same one.</summary>
    private static Technology? Shared(string? path, Technology? read)
    {
        if (path is null || read is null) return read;
        var at = File.GetLastWriteTimeUtc(path);
        return _files.AddOrUpdate(path, (at, read), (_, had) => had.At == at ? had : (at, read)).Read;
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, Technology Read)> _files = new(StringComparer.Ordinal);

    /// <summary>The cells being asked about on this thread: one that places itself ends there.</summary>
    [ThreadStatic] private static HashSet<string>? _asking;

    /// <summary>What a cell draws on, the chips it places left out, or null when its artwork is on layers its technology does not have: it was
    /// not drawn in it, as a land pattern that follows a default since changed was not.</summary>
    private static IReadOnlySet<LayerKey>? Drawn(LayoutView cell, string cellDir, Technology own)
    {
        var asking = _asking ??= new(StringComparer.OrdinalIgnoreCase);
        if (!asking.Add(cellDir)) return null;
        try
        {
            return CellHierarchy.OccupiedLayerKeys(cell, CellHierarchy.LayoutBaseDirOf(cellDir), own) is { } drawn
                   && drawn.All(key => own.Layers.Any(l => l.Key == key)) ? drawn : null;
        }
        finally { asking.Remove(cellDir); }
    }

    /// <summary>The same, its own technology given. A generated cell is drawn in the technology of the layout it is placed in, so it never is one.</summary>
    public static bool IsChip(LayoutView cell, string cellDir, Technology host, Technology own)
    {
        return !ReferenceEquals(own, host) && cell.PCellOrigin is null && Drawn(cell, cellDir, own) is { } drawn && IsChip(drawn, host, own);
    }

    private static bool IsChip(IReadOnlySet<LayerKey> drawn, Technology host, Technology own)
    {
        var metal = own.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).SelectMany(l => l.DrawingLayers).Where(drawn.Contains).ToHashSet();
        return metal.Count > 0 && ExternalWorkspaceGate.LayerTableDifference(host, own, metal) is not null;
    }

    /// <summary>Whether the designators of the parts inside <paramref name="inst"/> are drawn: as it says, or else unless its cell is a chip.
    /// What is inside a module is the board's own parts, and what is inside a chip is not.</summary>
    public static bool InnerDesignatorsShown(LayoutInstance inst, LayoutView cell, string cellDir, Technology? host)
        => inst.ShowInnerRefDes ?? !IsChip(cell, cellDir, host);
}

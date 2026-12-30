// Whether a placed cell is a chip: artwork of another technology, which is not this board's whatever layer numbers it shares with it, or a
// die of this technology whose placement says it is one (LayoutInstance.StackedDie): nothing drawn tells such a die from a sub-cell.
//
// Asked at every level of a hierarchy, against the technology of the layout that places the cell: a die inside a package that is
// itself of another technology than the board is a chip there, and what the package's own cells draw is the package's.

using System.Runtime.CompilerServices;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Layout.Footprints;

public static class ChipCells
{
    private sealed record Known(Technology Host, string? Workspace, DateTime WorkspaceStamp, string? TechPath, DateTime TechStamp, string? TechRef, Technology? Own, bool Chip, bool SameTable,
                                IReadOnlySet<LayerKey>? Differs);

    /// <summary>A cell is placed by layouts of more than one technology, so more than one answer is kept: the last few asked for.</summary>
    private const int Keep = 4;
    private static readonly ConditionalWeakTable<LayoutView, Known[]> _known = new();

    /// <summary>Whether <paramref name="placed"/>'s <paramref name="cell"/> is a chip where <paramref name="host"/> is the board's technology, its own resolved as opening it
    /// would. Cheap enough for every frame: the answer is kept with the view until the workspace or the technology file changes.</summary>
    public static bool IsChip(LayoutInstance placed, LayoutView cell, string cellDir, Technology? host) => OwnTechnologyOfChip(placed, cell, cellDir, host) is not null;

    /// <summary>The chip's own technology when <paramref name="cell"/> is a chip on <paramref name="host"/>, else null: what its layers are drawn in.
    /// For a die of the same technology it is <paramref name="host"/> itself, so it shows and hides layers as the layout does.</summary>
    public static Technology? OwnTechnologyOfChip(LayoutInstance placed, LayoutView cell, string cellDir, Technology? host)
        => host is null || Of(cell, cellDir, host) is not { } known ? null
         : known is { Chip: true, Own: { } own } ? own
         : placed.IsOwnDie ? known.SameTable ? host : known.Own : null;

    /// <summary>The technology <paramref name="cell"/>'s shapes, and the cells it places, are read in where <paramref name="host"/> places it.</summary>
    public static Technology? ReadIn(LayoutInstance placed, LayoutView cell, string cellDir, Technology? host)
        => OwnTechnologyOfChip(placed, cell, cellDir, host) ?? host;

    /// <summary>Whether the current of a pad in <paramref name="technology"/> goes on along the metal, as on a board or a laminate (true), or down through the body, as in a die
    /// or a chip capacitor (false). Null where nothing tells: a ceramic substrate carries lines, and is also what a chip part is made of.</summary>
    public static bool? IsBoard(Technology technology)
    {
        var roles = SurfaceRoles.For(technology);
        if (roles.Top.Soldermask is not null || roles.Top.Silkscreen is not null || roles.Top.Courtyard is not null) return true;
        if (technology.Stackup.Layers.Where(l => l.Kind == StackupKind.Dielectric && l.Epsr > 1).MaxBy(l => l.ThicknessDbu) is not { } body) return null;
        if (body.Epsr < 8) return true;
        return new[] { body.Name, body.Material ?? "" }.Any(n => n.Contains("alumin", StringComparison.OrdinalIgnoreCase) || n.Contains("AlN", StringComparison.Ordinal)
                                                              || n.Contains("Al2O3", StringComparison.OrdinalIgnoreCase)) ? null : false;
    }

    /// <summary>A die or a package just placed does not draw its designator: the text is sized to the part, and covers it. A footprint's is silkscreen, and does.</summary>
    public static void NameOffWhenPlaced(LayoutInstance placed, string baseDir, Technology? host)
    {
        if (CellLayoutResolver.Resolve(placed, baseDir, host) is { State: CellLayoutState.Resolved, SourceView: { } cell, ResolvedCellDir: { } dir } && IsChip(placed, cell, dir, host))
            placed.ShowRefDes = false;
    }

    /// <summary>The layer a chip's pin that touches nothing of the board is on there: no technology has it.</summary>
    public static readonly LayerKey OffBoard = new(int.MinValue, 0);

    /// <summary>The board's layer a chip's pin on <paramref name="pin"/> is soldered to: the surface copper on its side, for metal with no
    /// solid material below it in the chip's own stackup, and <see cref="OffBoard"/> for metal above some, which only a wire reaches. Of one
    /// mounted face down it is the top metal that meets the board, and the back that a wire reaches.</summary>
    public static LayerKey BoardLayerOf(LayerKey pin, Technology own, Technology host, LayoutInstance placed)
    {
        if (MetalUnder(host, placed) is not [var copper, ..] || Em.EmPinConductor.Of(own, pin) is not { } metal) return OffBoard;
        if (placed.FaceDown) return OuterMetal(own, PlacementSide.Top).Any(metal.DrawingLayers.Contains) ? copper : OffBoard;
        bool solidBelow = own.Stackup.Layers.SkipWhile(l => !ReferenceEquals(l, metal)).Skip(1)
            .Any(l => l.Kind == StackupKind.Conductor || l is { Kind: StackupKind.Dielectric, Epsr: > 1, ThicknessDbu: > 0, OpenWithLayer: null or "" });
        return solidBelow ? OffBoard : copper;
    }

    /// <summary>The metal a part placed on <paramref name="side"/> can stand on, outermost first: a board's surface copper, and of a process with
    /// several metals over its substrate each that nothing solid covers.</summary>
    public static IReadOnlyList<LayerKey> OuterMetal(Technology host, PlacementSide side)
    {
        var found = new List<LayerKey>();
        var roles = SurfaceRoles.For(host);
        if ((side == PlacementSide.Bottom ? roles.Bottom : roles.Top).Copper is { } copper) found.Add(copper);
        bool met = false;
        foreach (var l in side == PlacementSide.Bottom ? host.Stackup.Layers.Reverse<StackupLayer>() : host.Stackup.Layers)
            if (l.Kind == StackupKind.Conductor) { met = true; found.AddRange(l.DrawingLayers.Where(k => !found.Contains(k))); }
            else if (met && l is { Kind: StackupKind.Dielectric, Epsr: > 1, ThicknessDbu: > 0, OpenWithLayer: null or "", PresentWithLayer: null or "" }) break;
        return found;
    }

    /// <summary>The metal a placement stands on, outermost first: that of its side, or in a cavity the one conductor of <see cref="CavityFloor"/>.</summary>
    public static IReadOnlyList<LayerKey> MetalUnder(Technology host, LayoutInstance placed)
        => InCavity(host, placed) ? CavityFloor(host, placed)?.DrawingLayers ?? [] : OuterMetal(host, placed.Side);

    /// <summary>The conductor new bumps under a placement are built on.</summary>
    public static StackupLayer? ConductorUnder(Technology host, LayoutInstance placed)
        => InCavity(host, placed) ? CavityFloor(host, placed) : BumpTypes.OuterConductor(host, placed.Side);

    /// <summary>Whether it is set to stand on a layer of the host (<see cref="LayoutInstance.StandsOn"/>).</summary>
    private static bool InCavity(Technology host, LayoutInstance placed)
        => placed.StandsOn is { Length: > 0 } named && host.Stackup.Layers.Any(l => string.Equals(l.Name, named, StringComparison.OrdinalIgnoreCase));

    // The first conductor from that layer inward, when nothing solid is over it.
    private static StackupLayer? CavityFloor(Technology host, LayoutInstance placed)
    {
        var rows = placed.Side == PlacementSide.Bottom ? host.Stackup.Layers.Reverse<StackupLayer>() : host.Stackup.Layers;
        foreach (var l in rows.SkipWhile(l => !string.Equals(l.Name, placed.StandsOn, StringComparison.OrdinalIgnoreCase)))
            if (l is { Kind: StackupKind.Conductor, DrawingLayers.Count: > 0 }) return l;
            else if (l is { Kind: StackupKind.Dielectric, Epsr: > 1, ThicknessDbu: > 0, OpenWithLayer: null or "", PresentWithLayer: null or "" }) return null;
        return null;
    }

    /// <summary>For a cell that is no chip, its own technology and the layers it draws on that mean something else there than in
    /// <paramref name="host"/>; null when there are none. Its metal is the host's; a documentation layer it numbers differently is still not
    /// what the host has under that number.</summary>
    public static (Technology Own, IReadOnlySet<LayerKey> Layers)? OwnLayers(LayoutView cell, string cellDir, Technology? host)
        => Of(cell, cellDir, host) is { Chip: false, Own: { } own, Differs: { Count: > 0 } layers } ? (own, layers) : null;

    /// <summary>A cell's own technology, chip or not, resolved as opening it would.</summary>
    public static Technology? TechnologyOf(LayoutView cell, string cellDir, Technology? host) => Of(cell, cellDir, host) is { } known ? known.Own : null;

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
            made = new Known(host, cws, Stamp(cws), at.ResolvedPath, Stamp(at.ResolvedPath), cell.TechRef, Shared(at.ResolvedPath, at.Tech), false, true, null);
        }
        else made = resolved with { Host = host, Chip = false, Differs = null };
        made = made with { SameTable = made.Own is null || ReferenceEquals(made.Own, host) || ExternalWorkspaceGate.LayerTableDifference(host, made.Own) is null };
        // Two tables that agree throughout leave nothing to ask what is drawn on: the ordinary cell, at any depth, costs no walk.
        if (made is { SameTable: false, Own: { } own } && Drawn(cell, cellDir, own) is { } drawn)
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

    /// <summary>A sentence for each pair of placements that look like whole dies, overlap, and are read as artwork of one die because neither is
    /// said to be separate: a stack nobody told apart, whose substrates and metal would merge without a word.</summary>
    public static IReadOnlyList<string> DrawnAsOne(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech)
    {
        if (tech is null || instances.Count < 2) return [];
        var looks = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var dies = new List<(string Path, Bbox Box)>();
        for (int i = 0; i < instances.Count; i++)
            if (CellLayoutResolver.Resolve(instances[i], baseDir, tech) is { State: CellLayoutState.Resolved, View: { } cell, ResolvedCellDir: { } dir } res
                && (looks.TryGetValue(dir, out bool die) ? die : looks[dir] = LooksLikeADie(cell, dir, tech))
                && !IsChip(instances[i], res.SourceView ?? cell, dir, tech))
                dies.Add((LayoutDesignFlatten.PathOf(instances[i], i), CellHierarchy.InstanceBbox(instances[i], baseDir)));

        var found = new List<string>();
        for (int a = 0; a < dies.Count; a++)
            for (int b = a + 1; b < dies.Count; b++)
            {
                var (p, q) = (dies[a].Box, dies[b].Box);
                double w = Math.Min(p.MaxX, q.MaxX) - (double)Math.Max(p.MinX, q.MinX), h = Math.Min(p.MaxY, q.MaxY) - (double)Math.Max(p.MinY, q.MinY);
                if (w > 0 && h > 0 && w * h > Math.Min(Area(p), Area(q)) / 4)
                    found.Add($"{dies[a].Path} and {dies[b].Path} overlap and are read as one die. If they are stacked, tick Stacked die in the Properties of both.");
            }
        return found;

        static double Area(Bbox b) => (b.MaxX - (double)b.MinX) * (b.MaxY - (double)b.MinY);
    }

    /// <summary>A sentence for each part that stands in the layout as no real one can: a mirror image of itself, or the other way up without
    /// being mirrored. A part is mirrored in plan exactly when it is upside down, counted over every level above it.</summary>
    public static IReadOnlyList<string> CannotBeMade(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech, int dbuPerMicron)
    {
        if (tech is null || instances.Count == 0) return [];
        string? cws = WorkspaceRootFinder.FindAncestorCws(baseDir);
        var cache = new TechnologyCache();
        var said = InsideParts.Find(instances, baseDir, tech, PlacedPackages.Of(instances, baseDir, tech), dbuPerMicron,
                                    techAt: (techRef, clay) => TechnologyResolver.ResolveForDocument(techRef, clay, cws, cache).Resolution.Tech)
            .Where(f => f.Inst.MirrorX != f.Inst.UpsideDown && IsChip(f.Inst, f.Cell, f.CellDir, tech))
            .Select(f => f.Inst.MirrorX ? $"{f.Path} is a mirror image of itself, which cannot be made. Set Mount to Face down, or clear Mirror."
                                        : $"{f.Path} is turned over without being mirrored, which cannot be made. Set Mirror, or set Mount and Side again.").ToList();
        for (int i = 0; i < instances.Count; i++)
            if (instances[i].FaceDown && CellLayoutResolver.Resolve(instances[i], baseDir, tech) is { State: CellLayoutState.Resolved, SourceView.PCellOrigin: not null })
                said.Add($"{LayoutDesignFlatten.PathOf(instances[i], i)} is a generated cell, which cannot be mounted face down.");
        return said;
    }

    /// <summary>Two bond pads, or two pins and a substrate or back metal drawn over nearly all of it.</summary>
    private static bool LooksLikeADie(LayoutView cell, string dir, Technology tech)
    {
        if (cell.PCellOrigin is not null) return false;
        if (BondPads.Of(cell.Instances, CellHierarchy.LayoutBaseDirOf(dir), tech).Count >= 2) return true;
        if (cell.Pins.Count < 2) return false;
        var rows = tech.Stackup.Layers;
        int substrate = rows.FindLastIndex(l => l is { Kind: StackupKind.Dielectric, Epsr: > 1, ThicknessDbu: > 0 });
        if (substrate < 0) return false;
        var under = rows.Skip(substrate).Where(l => l.Kind != StackupKind.Via).SelectMany(l => l.DrawingLayers).ToHashSet();
        var (all, back) = (Bbox.Empty, Bbox.Empty);
        foreach (var s in cell.Shapes)
        {
            var box = LayoutGeometry.BboxOf(s);
            all = all.Union(box);
            if (under.Contains(s.Layer)) back = back.Union(box);
        }
        return !back.IsEmpty && (back.MaxX - (double)back.MinX) * (back.MaxY - (double)back.MinY) >= 0.9 * (all.MaxX - (double)all.MinX) * (all.MaxY - (double)all.MinY);
    }

    /// <summary>Whether the designators of the parts inside <paramref name="inst"/> are drawn: as it says, or else unless its cell is a chip.
    /// What is inside a module is the board's own parts, and what is inside a chip is not.</summary>
    public static bool InnerDesignatorsShown(LayoutInstance inst, LayoutView cell, string cellDir, Technology? host)
        => inst.ShowInnerRefDes ?? !IsChip(inst, cell, cellDir, host);
}

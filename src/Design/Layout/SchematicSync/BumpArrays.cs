// A BUMP and its artwork (docs/design/flip-chip.md §6.2). A placement of one is a grid of Rows x Cols bumps, and a component is the bumps of
// one net: N of them. So a grid on one net is one component whose N is its count, and a grid over several nets is a component for each. The
// bumps of a mounted die are drawn in the die, and a BUMP on one of its pins places nothing of its own.

using CircuitRF.Design.Layout.Extraction;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Layout.SchematicSync;

internal static class BumpArrays
{
    /// <summary>The component's count, and in a run's record the count it had and the bumps the placement had.</summary>
    public const string CountParam = "N", DrawnKey = "N drawn";

    public static int Drawn(LayoutInstance inst) => Math.Max(1, inst.Rows) * Math.Max(1, inst.Cols);

    /// <summary>Makes a placement <paramref name="count"/> bumps, keeping its rows, else its columns, where they divide it.</summary>
    public static void SetCount(LayoutInstance inst, int count, long acrossDbu)
    {
        int rows = Math.Max(1, inst.Rows), cols = Math.Max(1, inst.Cols);
        if (rows * cols == count) return;
        bool grid = rows * cols > 1;
        if (grid && count % rows == 0) cols = count / rows;
        else if (grid && count % cols == 0) rows = count / cols;
        else
        {
            for (rows = (int)Math.Sqrt(count); count % rows != 0; rows--) { }
            cols = count / rows;
        }
        (inst.Rows, inst.Cols) = (rows, cols);
        if (inst.PitchX == 0) inst.PitchX = 2 * acrossDbu;
        if (inst.PitchY == 0) inst.PitchY = 2 * acrossDbu;
    }

    /// <summary>How many of a placement's bumps are on each net, the first bump's net first.</summary>
    public static IReadOnlyList<int> PerNet(LayoutView view, LayoutInstance inst, LayoutView cell, string baseDir, Technology? technology)
    {
        int rows = Math.Max(1, inst.Rows), cols = Math.Max(1, inst.Cols);
        if (rows * cols == 1 || technology is null || cell.Pins.FirstOrDefault(p => p.Name == "A") is not { } pad) return [rows * cols];
        var flat = LayoutDesignFlatten.FlattenTagged(view, Path.GetDirectoryName(baseDir) ?? baseDir, technology, null, null);
        var pieces = CopperPieces.Build([.. flat.Shapes.Select(s => s.Shape)], technology, view.Shapes);
        var counts = new Dictionary<int, int>();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                var (x, y) = LayoutInstanceTransform.TransformPoint(pad.X, pad.Y, inst, r, c);
                int piece = pieces.IndexAt(x, y, pad.Layer), net = piece < 0 ? -1 : pieces.NetOfPiece(piece);
                counts[net] = counts.GetValueOrDefault(net) + 1;   // a Dictionary nothing is removed from lists its keys as they came
            }
        return [.. counts.Values];
    }

    /// <summary>The dies a schematic's bumps are on, each with whether bumps are drawn in it, and which die each <c>BUMP</c> or <c>BUMPS</c> is on.</summary>
    public static (IReadOnlyDictionary<string, bool> Dies, IReadOnlyDictionary<string, string> On) OnDies(
        IReadOnlyList<EditableComponent> parts, NetExtractor.ExtractionResult extraction, Func<EditableComponent, LayoutInstance?> placementOf,
        string baseDir, Technology? technology)
    {
        var dies = new Dictionary<string, bool>(StringComparer.Ordinal);
        var on = new Dictionary<string, string>(StringComparer.Ordinal);
        var bumps = parts.Where(p => BumpInjection.IsBumpKind(p.Symbol)).Select(p => p.InstanceName).ToHashSet(StringComparer.Ordinal);
        if (bumps.Count == 0) return (dies, on);
        var netsOf = extraction.TestBench.Instances.GroupBy(i => i.InstanceName).ToDictionary(g => g.Key, g => g.First().NetBindings);
        // Only the die's side of a BUMPS, every other pin: a part on the board's is what the die stands beside.
        foreach (var all in parts.Where(p => p.Symbol == SymbolKind.Bumps))
            if (netsOf.TryGetValue(all.InstanceName, out var both)) netsOf[all.InstanceName] = [.. both.Where((_, k) => k % 2 == 0)];
        foreach (var part in parts)
        {
            if (bumps.Contains(part.InstanceName) || !netsOf.TryGetValue(part.InstanceName, out var nets)) continue;
            var mine = bumps.Where(b => netsOf.TryGetValue(b, out var at) && at.Any(n => n is not (null or "" or "0") && nets.Contains(n))).ToList();
            if (mine.Count == 0 || placementOf(part) is not { } inst
                || CellLayoutResolver.Resolve(inst, baseDir, technology) is not { State: CellLayoutState.Resolved, View: { } cell, ResolvedCellDir: { } dir } r) continue;
            var source = r.SourceView ?? cell;
            // Placed on bumps it is a die of its own, whatever its technology.
            var probe = LayoutGeometry.Clone(inst);
            if (ChipCells.TechnologyOf(source, dir, technology)?.Bumps.Count > 0) probe.FaceDown = true;
            if (ChipCells.OwnTechnologyOfChip(probe, source, dir, technology) is not { } own) continue;
            dies[part.InstanceName] = own.Bumps.Count > 0
                && PackageBonds.WithParts(source, Path.Combine(Cells.CellFolder.SubFolderPath(dir, Cells.ViewType.Layout), "die.clay"), own).Parts.OpenBumps.Any();
            foreach (string b in mine) if (!on.TryGetValue(b, out string? other) || !dies[other]) on[b] = part.InstanceName;
        }
        return (dies, on);
    }
}

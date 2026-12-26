// The bond pads a layout places, and the wire ends stuck to them.
//
// A BONDPAD is found by its generated cell's generator id, at any depth, as a package is (PlacedPackages): nothing about
// it is stored in the layout, so moving it, or the die it is inside, or reopening the document all follow. Its name is
// the path of designators from the layout down — `BP1`, `U1/BP1` — and that path is what a wire end stuck to it records
// (PadBond), with the foot in the pad's own frame, so a pad that moves or turns carries the foot to the same spot on
// its metal.
//
// Two operations, and the order between them is the whole contract:
//   - FOLLOW moves each stuck end to where its pad now puts it. It runs when the layout changes — an edit, a die
//     re-placed, a document opened — BEFORE anything re-binds, because a binding read from a foot whose pad has just
//     moved away would find no pad and lose it.
//   - BIND reads, from where each foot is, which pad holds it. It runs after the WIRES are edited (a foot drawn, dragged
//     or pasted onto a pad sticks to it; dragged off, it lets go) and after a follow, where it changes only the ends a
//     pad was put under.

using CircuitRF.WBond;

namespace CircuitRF.Design.Layout;

/// <summary>One bond pad placed in a layout.</summary>
/// <param name="Path">Its name from the layout down: <c>BP1</c>, <c>U1/BP1</c>, <c>U1[0,1]/BP1</c> for an array's element.</param>
/// <param name="Placement">Its placement in the layout's own frame, every level above it composed in; never an array.</param>
/// <param name="Pad">Its metal in its own frame, DBU, centred on the origin.</param>
/// <param name="RootIndex">The index, in the layout's own instances, of the one it is or is inside.</param>
public sealed record PlacedBondPad(string Path, LayoutInstance Placement, Bbox Pad, int RootIndex)
{
    /// <summary>A point of the pad's frame in the layout's, DBU.</summary>
    public (long X, long Y) ToLayout(long x, long y) => LayoutInstanceTransform.TransformPoint(x, y, Placement, 0, 0);

    /// <summary>A point of the layout's frame in the pad's, DBU.</summary>
    public (double X, double Y) ToPad(double x, double y) => LayoutInstanceTransform.InverseTransformPoint(x, y, Placement, 0, 0);

    /// <summary>Whether the layout point (<paramref name="x"/>, <paramref name="y"/>) is on the pad's metal.</summary>
    public bool Covers(long x, long y)
    {
        var (px, py) = ToPad(x, y);
        return px >= Pad.MinX && px <= Pad.MaxX && py >= Pad.MinY && py <= Pad.MaxY;
    }

    public double Area => (double)(Pad.MaxX - Pad.MinX) * (Pad.MaxY - Pad.MinY);
}

public static class BondPads
{
    /// <summary>Every bond pad <paramref name="instances"/> place, at any depth, their references relative to
    /// <paramref name="baseDir"/>. A cell that does not resolve places none: whoever draws the layout reports it.</summary>
    public static IReadOnlyList<PlacedBondPad> Of(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech)
    {
        var found = new List<PlacedBondPad>();
        var holdsNone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // cells with no pad at any depth
        for (int i = 0; i < instances.Count; i++)
            Walk(instances[i], LayoutDesignFlatten.PathOf(instances[i], i), 0, i, tech);
        return found;

        bool Walk(LayoutInstance inst, string path, int depth, int root, Technology? tech)
        {
            if (depth >= CellHierarchy.MaxDepth) return false;
            var res = CellLayoutResolver.Resolve(inst, baseDir, tech);
            if (res is not { State: CellLayoutState.Resolved, View: { } cell, ResolvedCellDir: { } dir } || holdsNone.Contains(dir)) return false;
            bool isPad = cell.PCellOrigin is { } origin
                         && string.Equals(origin.GeneratorId, PCells.BondPadPCell.GeneratorId, StringComparison.OrdinalIgnoreCase);
            if (!isPad && cell.Instances.Count == 0) { holdsNone.Add(dir); return false; }
            tech = Footprints.ChipCells.ReadIn(inst, res.SourceView ?? cell, dir, tech);   // a chip's own pads are generated in its technology

            var pad = isPad ? PCells.BondPadPCell.Resolve(cell.PCellOrigin!.Parameters, tech, PCells.PCellLayerSelection.Default,
                                                          cell.DbuPerMicron).Pad : default;
            bool any = isPad;
            bool array = inst.Rows > 1 || inst.Cols > 1;
            for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                {
                    string at = array ? FormattableString.Invariant($"{path}[{row},{col}]") : path;
                    if (isPad)
                    {
                        var (x, y) = LayoutInstanceTransform.ArrayCellOrigin(inst, row, col);
                        found.Add(new PlacedBondPad(at, new LayoutInstance
                        {
                            CellRef = inst.CellRef, X = x, Y = y, RotationDegrees = inst.RotationDegrees, MirrorX = inst.MirrorX,
                            Mag = inst.Mag, Side = inst.Side,
                        }, pad, root));
                        continue;
                    }
                    var children = (res.SourceView ?? cell).Instances;
                    string subDir = CellHierarchy.LayoutBaseDirOf(dir);
                    for (int k = 0; k < children.Count; k++)
                        foreach (var (composed, element) in LayoutInstanceTransform.ComposeEach(inst, row, col, children[k], elements: true))
                        {
                            composed.CellRef = LayoutFlatten.RebaseCellRef(children[k].CellRef, subDir, baseDir);
                            (composed.SchematicId, composed.RefDes) = (children[k].SchematicId, children[k].RefDes);
                            any |= Walk(composed, $"{at}/{LayoutDesignFlatten.PathOf(children[k], k)}{element}", depth + 1, root, tech);
                        }
                }
            if (!any) holdsNone.Add(dir);
            return any;
        }
    }

    /// <summary>The pad under the layout point, the smallest where pads overlap, or null.</summary>
    public static PlacedBondPad? At(IReadOnlyList<PlacedBondPad> pads, long x, long y)
        => pads.Where(p => p.Covers(x, y)).MinBy(p => p.Area);

    /// <summary>Where <paramref name="bond"/>'s pad now puts its foot, in the layout's frame, DBU — or null when no
    /// placed pad has that name (the pad was deleted or renamed; the foot then stays where it is).</summary>
    public static (long X, long Y)? Where(IReadOnlyList<PlacedBondPad> pads, PadBond bond, int dbuPerMicron)
        => pads.FirstOrDefault(p => p.Path == bond.Pad) is { } pad
           ? pad.ToLayout(ToDbu(bond.X, dbuPerMicron), ToDbu(bond.Y, dbuPerMicron)) : null;

    /// <summary>
    /// Moves every end stuck to a pad to where its pad now puts it, re-shaping the wire to its feet
    /// (<see cref="WireEdits.MoveFeet"/>): the wires that moved. An array that does not follow pads, and a locked wire, are
    /// left alone.
    /// </summary>
    public static IReadOnlyList<Wire> Follow(WBondDesign design, IReadOnlyList<PlacedBondPad> pads, int dbuPerMicron)
    {
        var moved = new List<Wire>();
        foreach (var array in design.Arrays.Where(a => a.FollowPads))
            foreach (var w in array.Wires)
            {
                if (w.Locked || w.Points.Count < 2 || (w.StartPad is null && w.EndPad is null)) continue;
                var a = w.Points[0];
                var b = w.Points[^1];
                var (sx, sy) = w.StartPad is { } sp && Where(pads, sp, dbuPerMicron) is { } s ? (ToNm(s.X, dbuPerMicron), ToNm(s.Y, dbuPerMicron)) : (a.X, a.Y);
                var (ex, ey) = w.EndPad is { } ep && Where(pads, ep, dbuPerMicron) is { } e ? (ToNm(e.X, dbuPerMicron), ToNm(e.Y, dbuPerMicron)) : (b.X, b.Y);
                if (sx == a.X && sy == a.Y && ex == b.X && ey == b.Y) continue;
                var points = WireEdits.MoveFeet(w.Points, new Point3(sx, sy, a.Z), new Point3(ex, ey, b.Z));
                w.Points.Clear();
                w.Points.AddRange(points);
                moved.Add(w);
            }
        return moved;
    }

    /// <summary>
    /// Reads which pad holds each foot, from where the foot is: an end on a pad's metal is stuck to it, an end on none is
    /// stuck to nothing. An end that is where its pad already puts it keeps its binding as it is, so a foot does not creep
    /// by a rounding each time. Every end of an array that does not follow pads lets go. True when anything changed.
    /// </summary>
    public static bool Bind(WBondDesign design, IReadOnlyList<PlacedBondPad> pads, int dbuPerMicron)
    {
        bool changed = false;
        foreach (var array in design.Arrays)
            foreach (var w in array.Wires)
            {
                if (w.Points.Count < 2 || w.Locked) continue;
                var start = array.FollowPads ? BondAt(w.Points[0], w.StartPad) : null;
                var end = array.FollowPads ? BondAt(w.Points[^1], w.EndPad) : null;
                if (start != w.StartPad || end != w.EndPad) changed = true;
                (w.StartPad, w.EndPad) = (start, end);
            }
        return changed;

        PadBond? BondAt(Point3 foot, PadBond? now)
        {
            long x = ToDbu(foot.X, dbuPerMicron), y = ToDbu(foot.Y, dbuPerMicron);
            if (now is not null && Where(pads, now, dbuPerMicron) is { } kept && Math.Abs(kept.X - x) <= 1 && Math.Abs(kept.Y - y) <= 1)
                return now;
            if (At(pads, x, y) is not { } pad) return null;
            var (px, py) = pad.ToPad(x, y);
            return new PadBond(pad.Path, ToNm((long)Math.Round(px), dbuPerMicron), ToNm((long)Math.Round(py), dbuPerMicron));
        }
    }

    /// <summary>Follow, then bind: what a change to the layout under the wires does. The wires that moved, and whether any
    /// binding changed.</summary>
    public static (IReadOnlyList<Wire> Moved, bool Rebound) Sync(WBondDesign design, IReadOnlyList<PlacedBondPad> pads, int dbuPerMicron)
    {
        var moved = Follow(design, pads, dbuPerMicron);
        return (moved, Bind(design, pads, dbuPerMicron));
    }

    private static long ToDbu(long nm, int dbuPerMicron) => (long)Math.Round(nm * (double)dbuPerMicron / 1000.0);

    private static long ToNm(long dbu, int dbuPerMicron) => (long)Math.Round(dbu * 1000.0 / dbuPerMicron);
}

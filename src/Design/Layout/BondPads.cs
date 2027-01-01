// The pads a layout places, and the wire ends stuck to them.
//
// WHAT A PAD IS: metal with an opening in the passivation over it, or metal with a pin on it. Add Bumps (BumpPlacer) reads this too.
//   - A BONDPAD, found by its generated cell's generator id, whether or not it is opened.
//   - A placed cell with one pin, on metal no longer than four widths: a pad drawn or imported as a cell. A cell with more pins is a part, whose
//     pins are its terminals; one with a via through the substrate is a ground; and a one-pin cell of circuitRF's own is a stub.
//   - Of a die, its own pins, and any opening over its metal.
// Nothing about a pad is stored in the layout, so moving it, or the die it is inside, or reopening the document all follow. Its name is
// the path of designators from the layout down — `BP1`, `U1/BP1` — with a die's own pin or opening after a colon: `U1:GATE`, `U1:120,50`.
// That name is what a wire end stuck to it records (PadBond), with the foot in the pad's own frame, so a pad that moves or turns carries
// the foot to the same spot on its metal.
//
// Two operations, and the order between them is the whole contract:
//   - FOLLOW moves each stuck end to where its pad now puts it. It runs when the layout changes — an edit, a die
//     re-placed, a document opened — BEFORE anything re-binds, because a binding read from a foot whose pad has just
//     moved away would find no pad and lose it.
//   - BIND reads, from where each foot is, which pad holds it. It runs after the WIRES are edited (a foot drawn, dragged
//     or pasted onto a pad sticks to it; dragged off, it lets go) and after a follow, where it changes only the ends a
//     pad was put under.

using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.WBond;
using Clipper2Lib;

namespace CircuitRF.Design.Layout;

/// <summary>One pad placed in a layout.</summary>
/// <param name="Path">Its name from the layout down: <c>BP1</c>, <c>U1/BP1</c>, <c>U1[0,1]/BP1</c> for an array's element, <c>U1:GATE</c> for a die's own pin.</param>
/// <param name="Placement">The placement of the cell it is in, in the layout's own frame, every level above it composed in; never an array.</param>
/// <param name="Pad">Its metal in that cell's frame, DBU.</param>
/// <param name="RootIndex">The index, in the layout's own instances, of the one it is or is inside.</param>
public sealed record PlacedBondPad(string Path, LayoutInstance Placement, Bbox Pad, int RootIndex)
{
    /// <summary>It is in a die the layout places, at any depth, and not on the layout's own metal.</summary>
    public bool InDie { get; init; }

    /// <summary>The conductor it is on, in the technology of the cell it is in; null when that is not known.</summary>
    public StackupLayer? On { get; init; }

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
    /// <summary>The longest a cell's metal may be, in widths, and still be a pad and not a line.</summary>
    private const double MostAspect = 4;

    /// <summary>A pad of a cell, in its frame.</summary>
    /// <param name="Name">Empty when the cell is the pad.</param>
    private readonly record struct Own(string Name, Bbox Pad, StackupLayer? On);

    /// <summary>Every pad <paramref name="instances"/> place, at any depth, their references relative to
    /// <paramref name="baseDir"/>. A cell that does not resolve places none: whoever draws the layout reports it.</summary>
    public static IReadOnlyList<PlacedBondPad> Of(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech)
    {
        var found = new List<PlacedBondPad>();
        // By the cell and all that decides how it is read, so a cell placed a thousand times is read once.
        var read = new Dictionary<(string Dir, Technology? Host, bool OwnDie, bool InDie), (Technology? Tech, bool InDie, IReadOnlyList<Own> Pads)>();
        var holdsNone = new HashSet<(string, Technology?, bool, bool)>();   // cells with no pad at any depth
        for (int i = 0; i < instances.Count; i++)
            Walk(instances[i], LayoutDesignFlatten.PathOf(instances[i], i), 0, i, tech, false);
        return found;

        bool Walk(LayoutInstance inst, string path, int depth, int root, Technology? tech, bool inDie)
        {
            if (depth >= CellHierarchy.MaxDepth) return false;
            var res = CellLayoutResolver.Resolve(inst, baseDir, tech);
            if (res is not { State: CellLayoutState.Resolved, View: { } cell, ResolvedCellDir: { } dir }) return false;
            var key = (dir, tech, inst.IsOwnDie, inDie);
            if (holdsNone.Contains(key)) return false;
            var source = res.SourceView ?? cell;
            if (!read.TryGetValue(key, out var own))
            {
                var chip = ChipCells.OwnTechnologyOfChip(inst, source, dir, tech);   // a chip's own pads are drawn in its technology
                bool within = inDie || chip is not null;
                read[key] = own = (chip ?? tech, within, PadsOf(source, chip ?? tech, isDie: chip is not null, within));
            }
            bool any = own.Pads.Count > 0;
            if (!any && cell.Instances.Count == 0) { holdsNone.Add(key); return false; }

            bool array = inst.Rows > 1 || inst.Cols > 1;
            var children = own.Pads is [{ Name: "" }] ? [] : source.Instances;
            for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                {
                    string at = array ? FormattableString.Invariant($"{path}[{row},{col}]") : path;
                    if (own.Pads.Count > 0)
                    {
                        var (x, y) = LayoutInstanceTransform.ArrayCellOrigin(inst, row, col);
                        var placed = new LayoutInstance
                        {
                            CellRef = inst.CellRef, X = x, Y = y, RotationDegrees = inst.RotationDegrees, MirrorX = inst.MirrorX,
                            Mag = inst.Mag, Side = inst.Side,
                        };
                        found.AddRange(own.Pads.Select(p => new PlacedBondPad(at + p.Name, placed, p.Pad, root) { InDie = own.InDie, On = p.On }));
                    }
                    string subDir = CellHierarchy.LayoutBaseDirOf(dir);
                    for (int k = 0; k < children.Count; k++)
                        foreach (var (composed, element) in LayoutInstanceTransform.ComposeEach(inst, row, col, children[k], elements: true))
                        {
                            composed.CellRef = LayoutFlatten.RebaseCellRef(children[k].CellRef, subDir, baseDir);
                            (composed.SchematicId, composed.RefDes) = (children[k].SchematicId, children[k].RefDes);
                            // Turned over with the die it is in, it is still a part of that die: only its own placement makes it one.
                            (composed.FaceDown, composed.StackedDie) = (children[k].FaceDown, children[k].StackedDie);
                            any |= Walk(composed, $"{at}/{LayoutDesignFlatten.PathOf(children[k], k)}{element}", depth + 1, root, own.Tech, own.InDie);
                        }
                }
            if (!any) holdsNone.Add(key);
            return any;
        }
    }

    /// <summary>The pads of a layout that is itself placed as a die: its own pins and openings, <c>:GATE</c>, and those of the cells in it.</summary>
    public static IReadOnlyList<PlacedBondPad> OfDie(LayoutView view, string baseDir, Technology? tech)
        => [.. PadsOf(view, tech, isDie: true, inDie: true).Select(p => new PlacedBondPad(p.Name, new LayoutInstance { Mag = 1 }, p.Pad, -1) { InDie = true, On = p.On }),
            .. Of(view.Instances, baseDir, tech)];

    /// <summary>The pads a cell is or draws, without those of the cells in it.</summary>
    private static IReadOnlyList<Own> PadsOf(LayoutView cell, Technology? tech, bool isDie, bool inDie)
    {
        var drawnBy = DeviceTypes.AsPart(cell.PCellOrigin?.GeneratorId, tech);
        if (string.Equals(cell.PCellOrigin?.GeneratorId, PCells.BondPadPCell.GeneratorId, StringComparison.OrdinalIgnoreCase))
        {
            // the metal its pin is drawn on: a pad may name one that is not the technology's first
            var metal = tech is null ? default : CellPins.Resolve(cell, tech).Select(p => EmPinConductor.Of(tech, p.Layer)).FirstOrDefault(l => l is not null) ?? SubstrateLayer(tech);
            return [new Own("", PCells.BondPadPCell.Resolve(cell.PCellOrigin!.Parameters, tech, PCells.PCellLayerSelection.Default, cell.DbuPerMicron).Pad, metal)];
        }
        if (tech is null) return [];
        var pins = CellPins.Resolve(cell, tech);
        bool onePin = !isDie && pins.Count == 1 && !IsPart(drawnBy) && !ReachesThroughSubstrate(cell, tech);
        if (!onePin && !isDie && !inDie) return [];

        var faces = new Lazy<InsideParts.BoardFaces>(() => new InsideParts.BoardFaces(tech, cell.Shapes, cell.DbuPerMicron));
        if (onePin && MetalAt(pins[0]) is { } whole) return [whole with { Name = "" }];

        var pads = new List<Own>();
        if (isDie)
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < pins.Count; i++)
                if (MetalAt(pins[i]) is { } pad && !pads.Any(p => p.Pad.Equals(pad.Pad)))
                    pads.Add(pad with { Name = ":" + (pins[i].Name is { Length: > 0 } n && named.Add(n) ? n : $"#{i + 1}") });
        }
        if (inDie)
            foreach (var on in tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Count > 0))
            {
                var open = Bumps.Coats(tech, on).SelectMany(c => InsideParts.OpeningsOf(tech, c)).Distinct().ToList();
                if (!cell.Shapes.Any(s => open.Contains(s.Layer))) continue;
                foreach (var ring in Clipper.Intersect(Drawn(open), Drawn(on.DrawingLayers), FillRule.NonZero).Where(r => r.Count > 2 && Clipper.IsPositive(r)))
                {
                    var b = Clipper.GetBounds(ring);
                    long x = (b.left + b.right) / 2, y = (b.top + b.bottom) / 2;
                    if (pads.Any(p => p.Pad.Contains(x, y))) continue;
                    double um = cell.DbuPerMicron;
                    pads.Add(new Own(FormattableString.Invariant($":{x / um:0.###},{y / um:0.###}"), new Bbox(b.left, b.top, b.right, b.bottom), on));
                }
            }
        return pads;

        Paths64 Drawn(IEnumerable<LayerKey> layers) => Clipper.Union([.. layers.SelectMany(faces.Value.Each).SelectMany(p => p)], FillRule.NonZero);

        // The smallest shape a pin is on or at the edge of, when that is a pad and not a line.
        Own? MetalAt(LayoutPin pin)
        {
            if (EmPinConductor.Of(tech, pin.Layer) is not { } on) return null;
            var at = new Point64(pin.X, pin.Y);
            var under = on.DrawingLayers.SelectMany(faces.Value.Each).Where(p => p.Any(r => Clipper.PointInPolygon(at, r) != PointInPolygonResult.IsOutside))
                .Select(Clipper.GetBounds).OrderBy(b => (double)b.Width * b.Height).ToList();
            return under is [var b, ..] && Math.Max(b.Width, b.Height) <= MostAspect * Math.Min(b.Width, b.Height)
                ? new Own(pin.Name, new Bbox(b.left, b.top, b.right, b.bottom), on) : null;
        }
    }

    private static StackupLayer? SubstrateLayer(Technology tech)
        => PCells.SubstrateResolver.ResolveSignalLayerKey(tech, PCells.PCellLayerSelection.Default, out _) is var key
           ? tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(key)) : null;

    /// <summary>A cell of circuitRF's own other than BONDPAD: what has one pin of those is an open stub or a ground via.</summary>
    private static bool IsPart(string? generator)
        => DeviceTypes.TryGetSymbolKind(generator, out _) && !string.Equals(generator, PCells.BondPadPCell.GeneratorId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a cell draws a via across the thickest dielectric: it grounds what is joined to it.</summary>
    private static bool ReachesThroughSubstrate(LayoutView cell, Technology tech)
    {
        var rows = tech.Stackup.Layers;
        var substrate = rows.Where(l => l.Kind == StackupKind.Dielectric).MaxBy(l => l.ThicknessDbu);
        int at = substrate is null ? -1 : rows.IndexOf(substrate);
        if (at < 0) return false;
        int Row(string? name) => rows.FindIndex(l => l.Kind == StackupKind.Conductor && l.Name == name);
        var through = rows.Where(l => l.Kind == StackupKind.Via && Row(l.SpanFromLayer) is >= 0 and var a && Row(l.SpanToLayer) is >= 0 and var b
                                      && Math.Min(a, b) < at && at < Math.Max(a, b)).SelectMany(l => l.DrawingLayers).ToHashSet();
        return through.Count > 0 && cell.Shapes.Any(s => through.Contains(s.Layer));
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

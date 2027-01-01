// PARTS THAT ARE COPPER — a microstrip line, a bend, a tee, a spiral inductor.
//
// A land pattern's pads are separate pieces of metal, so reading the artwork galvanically puts its
// two terminals on two nets and that is the right answer. A line is ONE piece of metal from end to
// end, so the same reading puts both of its terminals on one net: every series line shorts the two
// nets it sits between, and every open stub shorts its open end to whatever it hangs off. On a
// microstrip board that is most of the design, and the report filled with shorts the artwork does
// not have (field report, 2026-09-24: ten of fourteen errors on a five-line filter).
//
// ── THE RULE ──────────────────────────────────────────────────────────────────────────────────
//
// A placed DEVICE whose own cell joins two of its terminals with its own copper is a body, not
// interconnect. Its copper leaves the partition, and each of its terminals is read at its pin:
//
//   on whatever other copper is under the pin      a pad, a trace, a via — exactly a pad's lookup
//   else on another body's pin at the same point   two lines abutting end to end, a bend, a tee
//   else on a net of its own                       an open end, which is what the schematic says too
//
// and ALSO on any copper that touches the pin's end edge at either corner (brief-sdl-2). A part laid
// side-on against a junction — a shunt capacitor whose pad meets the edges of two lines where they
// join, or the side of a line where it ends on another part's pad — touches the line exactly at the
// end of its terminal edge and nowhere under its pin point. Every piece a junction touches there is
// one net with the junction's own; the partition never joins them, because the line between them
// left it.
//
// A cell that draws pins and no copper at all (MGAP, the gap between two line ends) is a body too: it
// has nothing to take out of the partition, and its pins must be read the way the line ends they sit on
// are, or both of its terminals land on no copper.
//
// Decided per CELL, from the cell's own shapes and pins, so a line placed forty times is asked once.
// A cell that places other cells, or that has a schematic of its own, is never a body — it is a
// design, and its insides are the hierarchy's business (or, under --flat, one graph with the rest).
//
// A LINE INSIDE SUCH A CELL is still a line. The cell's own copper is interconnect and stays; the copper of every
// body placed in it but a ground via, at any depth, leaves the partition as a root one's does, and the cell's pins are read as a
// body's are, since one of them may be on nothing but the end of that line. Left in, a cell with one line across it
// shorted its two pins, at every level above the one the line is placed on.
//
// ── WHAT THIS DOES NOT SEE ────────────────────────────────────────────────────────────────────
//
// A line joins only at its ENDS. A trace that overlaps a line's body without covering an end, or a
// stub that meets a line part-way along with no tee, reads as not connected. The schematic cannot
// draw that junction either, so the comparison reports it; what it cannot do is say "part-way
// along" in so many words.

using System.Linq;
using CircuitRF.Design.Layout.Extraction;

namespace CircuitRF.Design.Layout.Lvs;

/// <summary>
/// The root placements whose own copper joins their terminals, and how each of their pins is read
/// once that copper has left the partition — see the file header.
/// </summary>
internal sealed class LayoutReadBodies
{
    /// <summary>How far apart two pins may be and still be one junction, DBU. A rotated placement
    /// can round its pin by one unit; nothing drawn on purpose is two units from a junction.</summary>
    private const long Coincident = 2;

    private readonly Dictionary<int, int> _groupOfPad = [];
    private readonly List<int> _groupPartition = [];   // partition net under the junction, or -1
    private readonly List<int> _groupNet = [];         // LVS net, allocated on first use
    private readonly Dictionary<int, int> _pieceOfPad = [];
    private readonly List<(int A, int B)> _joins = [];
    private IReadOnlyList<PlacedPin> _pads = [];
    private IReadOnlyList<PlacedPinOrigin> _origins = [];
    private readonly LayoutView? _view;
    private readonly IReadOnlyList<PlacedCell> _placed;
    private readonly Technology? _tech;

    private LayoutReadBodies(HashSet<int> instances, HashSet<string> paths, HashSet<string> inner,
                             LayoutView? view = null, IReadOnlyList<PlacedCell>? placed = null, Technology? tech = null)
    {
        Instances = instances;
        Paths = paths;
        Inner = inner;
        _view = view;
        _placed = placed ?? [];
        _tech = tech;
    }

    /// <summary>Nothing is a body — every reading is exactly as it was.</summary>
    public static readonly LayoutReadBodies None = new([], [], []);

    /// <summary>Partition nets one junction touches, which are therefore one net (brief-sdl-2): what
    /// <see cref="LayoutRead.NetTable.Join"/> is handed before any net is numbered.</summary>
    public IReadOnlyList<(int A, int B)> PartitionJoins => _joins;

    /// <summary>Root instance indices read as bodies.</summary>
    public HashSet<int> Instances { get; }

    /// <summary>Their paths, as <see cref="LayoutDesignFlatten.TaggedShape.InstancePath"/> spells
    /// them — what takes their copper out of the partition.</summary>
    public HashSet<string> Paths { get; }

    /// <summary>The bodies placed inside the root's cells, by the path a flatten leaves one out by.</summary>
    public IReadOnlySet<string> Inner { get; }

    public bool Any => Instances.Count > 0;

    /// <summary>
    /// Which placements are bodies. A placement read as a cell of its own (<paramref name="modules"/>)
    /// never is.
    /// </summary>
    public static LayoutReadBodies Find(
        LayoutView view, IReadOnlyList<PlacedCell> placed, IReadOnlyDictionary<int, string> modules,
        Technology? tech)
    {
        if (tech is null) return None;

        var byCell = new Dictionary<string, bool>(StringComparer.Ordinal);
        var instances = new HashSet<int>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var inner = new HashSet<string>(StringComparer.Ordinal);

        // A cell with a drawing of its own is a design, even when a --flat run reads it as a
        // leaf: its metal is its own interconnect, and flat means ONE graph of all of it.
        bool IsBody(LayoutInstance inst, string dir, LayoutView sub)
        {
            if (!LayoutRead.IsDevice(inst, dir, sub) || LvsHierarchy.IsComparableCell(dir)) return false;
            if (!byCell.TryGetValue(dir, out bool body))
                byCell[dir] = body = IsGroundVia(sub, tech) || OwnCopperJoinsTerminals(dir, sub, tech) || DrawsOnlyPins(sub, tech);
            return body;
        }

        // The bodies in a cell, by their paths in it, asked once per cell.
        var within = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IReadOnlyList<string> Within(LayoutView cell, string cellDir, int depth)
        {
            if (within.TryGetValue(cellDir, out var known)) return known;
            within[cellDir] = [];   // a cell that places itself ends here
            if (depth >= CellHierarchy.MaxDepth) return [];
            string layouts = CellHierarchy.LayoutBaseDirOf(cellDir);
            var found = new List<string>();
            for (int k = 0; k < cell.Instances.Count; k++)
            {
                var inst = cell.Instances[k];
                if (CellLayoutResolver.Resolve(inst, layouts, tech) is not { State: CellLayoutState.Resolved, View: { } sub, SourceView: { } source, ResolvedCellDir: { } dir }
                    || Footprints.ChipCells.IsChip(inst, source, dir, tech)) continue;
                string path = LayoutDesignFlatten.PathOf(inst, k);
                if (IsGroundVia(sub, tech)) continue;   // what it joins to ground is ground up here too: no device of this level stands for it
                if (IsBody(inst, dir, sub)) found.Add(path);
                else foreach (string deeper in Within(sub, dir, depth + 1)) found.AddRange(Elements(inst, path).Select(e => $"{e}/{deeper}"));
            }
            return within[cellDir] = found;
        }

        for (int i = 0; i < view.Instances.Count; i++)
        {
            if (placed[i] is not { View: { } sub, CellDir: { Length: > 0 } dir }) continue;
            var inst = view.Instances[i];
            string path = LayoutDesignFlatten.PathOf(inst, i);
            if (!modules.ContainsKey(i) && IsBody(inst, dir, sub))
            {
                instances.Add(i);
                paths.Add(path);
            }
            else if (sub.Instances.Count > 0 && LayoutRead.IsDevice(inst, dir, sub)
                     && !Footprints.ChipCells.IsChip(inst, placed[i].Source ?? sub, dir, tech) && Within(sub, dir, 0) is { Count: > 0 } lines)
            {
                instances.Add(i);
                foreach (string line in lines) foreach (string element in Elements(inst, path)) inner.Add($"{element}/{line}");
            }
        }

        return instances.Count == 0 ? None : new LayoutReadBodies(instances, paths, inner, view, placed, tech);
    }

    // As the flatten names the elements of an array.
    private static IEnumerable<string> Elements(LayoutInstance inst, string path)
        => inst.Rows <= 1 && inst.Cols <= 1 ? [path]
         : Enumerable.Range(0, Math.Max(1, inst.Rows)).SelectMany(r => Enumerable.Range(0, Math.Max(1, inst.Cols)).Select(c => path + LayoutInstanceTransform.ElementName(r, c)));

    /// <summary>
    /// A VIAGND: one drawn pin, A, and a second terminal that is the plane it lands on — the device IS the barrel
    /// between them. Read as interconnect, its own drill put A on the ground net, so every VIAGND over a poured plane
    /// (designer feedback round 12) shorted the pad it grounds to every other one. As a body its copper leaves the
    /// partition, A is read at its pin, and the ground terminal is added where the device is assembled
    /// (<see cref="LayoutRead"/>), as the schematic's own extraction binds it.
    /// </summary>
    /// <remarks>A generator the technology's <c>PartLayouts</c> draws VIAGND with is a ground via too: a process kit's own
    /// back-side via cell is the same device, and read as interconnect its via would short its pad to ground.</remarks>
    internal static bool IsGroundVia(LayoutView? cell, Technology? tech = null)
        => string.Equals(DeviceTypes.AsPart(cell?.PCellOrigin?.GeneratorId, tech), PCells.ViaPCell.GroundGeneratorId,
                         StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A cell of pins and no copper — MGAP (brief-sdl-9), whose layout is the two line ends either side of the
    /// gap. Read as interconnect, each pin looks for copper under it in the partition and finds none, because
    /// the lines it sits between are bodies and their copper has left it: both terminals came out as opens on
    /// no copper. Read as a body it has no copper to remove, and each pin joins the line end it sits on, which
    /// is the reading the gap needs and the one a pin-only cell can only ever mean.
    /// </summary>
    private static bool DrawsOnlyPins(LayoutView cell, Technology tech)
        => cell.Instances.Count == 0
        && CellPins.Resolve(cell, tech).Count >= 2
        && !CopperPieces.Build(cell.Shapes, tech).Any;

    /// <summary>
    /// Whether the cell's own copper puts two different terminals on one net — read in the cell's
    /// own frame, with its own pins, and nothing of any design it is placed in.
    /// </summary>
    private static bool OwnCopperJoinsTerminals(string cellDir, LayoutView cell, Technology tech)
    {
        if (cell.Instances.Count > 0) return false;

        var map = TerminalMap.ResolveCell(cellDir);
        if (map.Terminals.Count < 2) return false;

        var pins = CellPins.Resolve(cell, tech);
        if (pins.Count < 2) return false;

        var own = CopperPieces.Build(cell.Shapes, tech);
        if (!own.Any) return false;

        var byKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pins.Count; i++) byKey[PlacedPins.PinKeyOf(pins, i)] = i;

        var portOfNet = new Dictionary<int, int>();
        foreach (var terminal in map.Terminals)
        {
            foreach (string key in terminal.LayoutPins)
            {
                if (!byKey.TryGetValue(key, out int i)) continue;

                int index = LayoutRead.IndexAtPin(own, pins[i].X, pins[i].Y, pins[i].Layer, tech);
                if (index < 0) continue;
                int net = own.NetOfPiece(index);

                if (portOfNet.TryGetValue(net, out int port) && port != terminal.Port) return true;
                portOfNet[net] = terminal.Port;
            }
        }
        return false;
    }

    /// <summary>
    /// Reads every body pin against the partition that no longer holds any body's copper, and
    /// joins the pins that meet at one point. One lookup per pin, counted as a pad's is.
    /// </summary>
    public void ReadPins(
        IReadOnlyList<PlacedPin> pads, IReadOnlyList<PlacedPinOrigin> origins, CopperPieces pieces,
        LvsHierarchyContext? hierarchy, PackageInsides? insides = null)
    {
        if (!Any) return;
        _pads = pads;
        _origins = origins;

        var mine = new List<int>();
        for (int p = 0; p < origins.Count; p++)
            if (Instances.Contains(origins[p].Instance)) mine.Add(p);

        // Union-find over the pins, bucketed so a board of lines is not every pin against every pin.
        var parent = new Dictionary<int, int>();
        int Root(int p) { while (parent[p] != p) p = parent[p] = parent[parent[p]]; return p; }

        var buckets = new Dictionary<(long, long), List<int>>();
        long cell = Coincident * 2;
        foreach (int p in mine)
        {
            parent[p] = p;
            long bx = Math.DivRem(pads[p].X, cell, out _), by = Math.DivRem(pads[p].Y, cell, out _);

            for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
            {
                if (!buckets.TryGetValue((bx + dx, by + dy), out var near)) continue;
                foreach (int q in near)
                {
                    if (origins[q].Layer != origins[p].Layer) continue;
                    if (Math.Abs(pads[q].X - pads[p].X) > Coincident
                        || Math.Abs(pads[q].Y - pads[p].Y) > Coincident) continue;
                    parent[Root(p)] = Root(q);
                }
            }

            (buckets.TryGetValue((bx, by), out var own) ? own : buckets[(bx, by)] = []).Add(p);
        }

        var groupOfRoot = new Dictionary<int, int>();
        foreach (int p in mine)
        {
            if (hierarchy is not null) hierarchy.Counters.PinQueries++;
            // One inside a package stands above the board: what is under it there is no copper of its own.
            bool apart = insides?.Holds(origins[p].Instance) == true;
            int piece = apart ? -1 : LayoutRead.IndexAtPin(pieces, pads[p].X, pads[p].Y, origins[p].Layer, _tech);
            _pieceOfPad[p] = piece;

            int root = Root(p);
            if (!groupOfRoot.TryGetValue(root, out int group))
            {
                groupOfRoot[root] = group = _groupPartition.Count;
                _groupPartition.Add(-1);
                _groupNet.Add(-1);
            }
            _groupOfPad[p] = group;

            // The first copper any pin of the junction lands on is the junction's; copper touching the end edge's
            // corners joins it (the file header).
            foreach (int touched in apart ? [] : Touching(p, piece))
            {
                int net = pieces.NetOfPiece(touched);
                if (_groupPartition[group] < 0) _groupPartition[group] = net;
                else if (_groupPartition[group] != net) _joins.Add((_groupPartition[group], net));
            }
        }

        // The pieces at pin p: the one under its point, then those at the two corners of its end edge.
        IEnumerable<int> Touching(int p, int under)
        {
            if (under >= 0) yield return under;
            if (_view is null || origins[p].Instance >= _view.Instances.Count
                || _placed.ElementAtOrDefault(origins[p].Instance) is not { View: { } cell }) yield break;
            var pins = CellPins.Resolve(cell, _tech);
            int at = -1;
            for (int i = 0; i < pins.Count && at < 0; i++)
                if (string.Equals(PlacedPins.PinKeyOf(pins, i), origins[p].PinKey, StringComparison.OrdinalIgnoreCase)) at = i;
            if (at < 0) yield break;

            var pin = pins[at];
            var inst = _view.Instances[origins[p].Instance];
            foreach (int met in AreaContacts(cell, pin, inst, origins[p].Row, origins[p].Col, pieces))
                if (met != under) yield return met;
            if (pin.WidthDbu <= 0) yield break;

            var (nx, ny) = LayoutAngle.CosSin(pin.OutwardDeg + 90.0);
            double half = pin.WidthDbu / 2.0;
            foreach (int sign in new[] { 1, -1 })
            {
                var (wx, wy) = LayoutInstanceTransform.TransformPoint(
                    pin.X + (long)Math.Round(sign * nx * half), pin.Y + (long)Math.Round(sign * ny * half),
                    inst, origins[p].Row, origins[p].Col);
                int corner = LayoutRead.IndexAtPin(pieces, wx, wy, origins[p].Layer, _tech);
                if (corner >= 0 && corner != under) yield return corner;
            }
        }
    }

    /// <summary>
    /// The parent's pieces that meet an AREA pin's own metal. A kit marks a pin with a box and states its middle
    /// (brief-icp-10), so the point is not on its metal's edge: a probe just past it, the way it faces, is still in the
    /// pin's own metal. The terminal is then that whole piece of metal, and the parent's copper meeting it anywhere joins
    /// it — a trace landing on a transistor's emitter finger beside the pin's middle. An edge pin (a line's end, whose
    /// probe leaves its metal) yields nothing here and is read at its point, as before.
    /// </summary>
    private IEnumerable<int> AreaContacts(LayoutView cell, LayoutPin pin, LayoutInstance inst, int row, int col, CopperPieces pieces)
    {
        if (_tech is null) yield break;
        if (!_own.TryGetValue(cell, out var own)) _own[cell] = own = CopperPieces.Build(cell.Shapes, _tech);
        int region = LayoutRead.IndexAtPin(own, pin.X, pin.Y, pin.Layer, _tech);
        if (region < 0) yield break;
        var (ox, oy) = LayoutAngle.CosSin(pin.OutwardDeg);
        if (LayoutRead.IndexAtPin(own, pin.X + (long)Math.Round(ox * Coincident), pin.Y + (long)Math.Round(oy * Coincident),
                                  pin.Layer, _tech) != region) yield break;

        // Metal that also holds another terminal's pin is not this terminal's alone, and reading it whole would join the
        // two: a transistor's base and collector fingers are 0.2 µm apart, and the partition reads copper that close as
        // one piece. Such a pin is read at its point, as an edge pin is.
        foreach (var other in CellPins.Resolve(cell, _tech))
            if (!string.Equals(other.Name, pin.Name, StringComparison.OrdinalIgnoreCase)
                && LayoutRead.IndexAtPin(own, other.X, other.Y, other.Layer, _tech) == region) yield break;

        var drawn = own.LayerOfPiece(region);
        var layers = (Em.EmPinConductor.Of(_tech, drawn)?.DrawingLayers ?? [drawn]).ToHashSet();
        foreach (int met in pieces.PiecesMeeting(own, region, (x, y) => LayoutInstanceTransform.TransformPoint(x, y, inst, row, col),
                                                 layers, Coincident))
            yield return met;
    }

    private readonly Dictionary<LayoutView, CopperPieces> _own = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The net a body pin is on, and the partition piece under it (-1 where it met only other
    /// bodies' pins, or nothing). False for a pad that is not a body's.
    /// </summary>
    /// <summary>
    /// The net of the body pin at (<paramref name="x"/>, <paramref name="y"/>) on <paramref name="layer"/>: the cell's own
    /// pin drawn on a line's end, whose copper left the partition. False where no body pin is there.
    /// </summary>
    public bool TryResolveAt(long x, long y, LayerKey layer, LayoutRead.NetTable nets, out int net)
    {
        net = -1;
        foreach (var (pad, _) in _groupOfPad)
            if (_origins[pad].Layer == layer
                && Math.Abs(_pads[pad].X - x) <= Coincident && Math.Abs(_pads[pad].Y - y) <= Coincident)
                return TryResolve(pad, nets, out net, out _);
        return false;
    }

    /// <summary>The net of <paramref name="instance"/>'s pin nearest a point: where a wire that lands on a line or a spiral joins it. -1
    /// where the placement is no body.</summary>
    public int NetNearest(int instance, long x, long y, LayoutRead.NetTable nets)
    {
        int best = -1;
        double bestD2 = double.MaxValue;
        foreach (int pad in _groupOfPad.Keys)
        {
            if (_origins[pad].Instance != instance) continue;
            double dx = _pads[pad].X - (double)x, dy = _pads[pad].Y - (double)y, d2 = dx * dx + dy * dy;
            if (d2 < bestD2) (best, bestD2) = (pad, d2);
        }
        return best >= 0 && TryResolve(best, nets, out int net, out _) ? net : -1;
    }

    /// <summary>
    /// The net a wire lands on at a point of a body's own metal: a line's copper is out of the partition, so a foot partway along one
    /// would otherwise fall through to the ground under it. -1 where no body has metal there, or other copper is above it.
    /// </summary>
    /// <param name="piece">The partition's highest piece at the point, or -1.</param>
    public int NetOnMetal(CopperPieces pieces, int piece, long x, long y, LayoutRead.NetTable nets)
    {
        if (_tech is null || _view is null) return -1;
        var rows = _tech.Stackup.Layers;
        int Row(CopperPieces of, int i) => i < 0 ? int.MaxValue : rows.FindIndex(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(of.LayerOfPiece(i))) is >= 0 and var at ? at : int.MaxValue;
        int over = Row(pieces, piece), net = -1;
        foreach (int i in Instances)
        {
            if (_placed[i].View is not { } cell) continue;
            var inst = _view.Instances[i];
            if (!_own.TryGetValue(cell, out var own)) _own[cell] = own = CopperPieces.Build(cell.Shapes, _tech);
            for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                {
                    var (lx, ly) = LayoutInstanceTransform.InverseTransformPoint(x, y, inst, row, col);
                    if (Row(own, PackageInsides.HighestAt(own, _tech, (long)Math.Round(lx), (long)Math.Round(ly))) is var at && at < over && NetNearest(i, x, y, nets) is >= 0 and var found) (over, net) = (at, found);
                }
        }
        return net;
    }

    public bool TryResolve(int pad, LayoutRead.NetTable nets, out int net, out int piece)
    {
        net = -1;
        piece = -1;
        if (!_groupOfPad.TryGetValue(pad, out int group)) return false;

        piece = _pieceOfPad[pad];
        net = _groupPartition[group] >= 0
            ? nets.Of(_groupPartition[group])
            : _groupNet[group] >= 0 ? _groupNet[group] : _groupNet[group] = nets.Open();
        return true;
    }
}

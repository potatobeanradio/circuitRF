// What bond wires inside a package land on: the package's own bond spots, and the parts that stand on its pad.
//
// Both are above the board, so neither may be looked up in the board's copper: under lead 1's bond spot is land 1, which is the lead's
// OUTSIDE pin, and under a die on the exposed pad is the pad's land, on what may be the same drawing layer as the die's own pads.
// A part inside a package therefore has a partition of its own, and nothing joins it to the board but a wire.

using CircuitRF.Design.Layout.Extraction;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Cells;
using CircuitRF.Design.RailRf;
using CircuitRF.Design.Schematic;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Layout.Lvs;

/// <summary>The packages of one layout that a bond wire lands on, or a bump of a part inside.</summary>
internal sealed class PackageWires
{
    public static readonly PackageWires None = new(PackageBonds.None, []);

    private PackageWires(PackageBonds bonds, Dictionary<string, PlacedPackage> wired) => (Bonds, _wired) = (bonds, wired);

    private readonly Dictionary<string, PlacedPackage> _wired;

    public PackageBonds Bonds { get; }

    public bool Any => _wired.Count > 0;

    /// <summary>The wired packages the layout places itself; one inside a cell belongs to that cell's comparison.</summary>
    public IEnumerable<PlacedPackage> Packages => _wired.Values;

    /// <summary>Their names on the schematic. Only these are compared at their inside pins.</summary>
    public IReadOnlySet<string> Names => _wired.Values.Select(p => p.Placement.SchematicId ?? p.Placement.DisplayRefDes ?? "")
                                                       .Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);

    public PlacedPackage? At(string path) => _wired.GetValueOrDefault(path);

    public static PackageWires Of(LayoutView view, string clayPath, Technology? tech, IReadOnlyList<AssemblyWBond> wbonds)
    {
        var bonds = PackageBonds.Of(view, clayPath, tech);
        if (!bonds.Any) return None;
        var wired = new Dictionary<string, PlacedPackage>(StringComparer.Ordinal);
        foreach (var wire in wbonds.Where(w => !w.Drifted).SelectMany(w => w.Design.AllWires()).Where(w => w.Points.Count > 1))
            foreach (var foot in new[] { wire.Points[0], wire.Points[^1] })
                if (bonds.At(LayoutUnits.NmToDbu(foot.X, view.DbuPerMicron), LayoutUnits.NmToDbu(foot.Y, view.DbuPerMicron), foot.Z) is { } spot
                    && IsOwn(spot.Package))
                    wired.TryAdd(spot.Package.Path, spot.Package);
        foreach (var part in bonds.Parts.Parts)
            if (part.Package is { } around && IsOwn(around) && part.Joints.Any(j => j.Touches && j.Under == around.Path)) wired.TryAdd(around.Path, around);
        return new PackageWires(bonds, wired);
    }

    public static bool IsOwn(PlacedPackage package) => !package.Path.Contains('/');
}

/// <summary>The parts standing inside the wired packages and the chips on the board with pads a wire reaches, and the nets of everything a foot can reach in there.</summary>
internal sealed class PackageInsides
{
    private readonly PackageWires _wires;
    /// <summary>The package each is in; null for a chip on the board.</summary>
    private readonly Dictionary<int, PlacedPackage?> _packageOf = [];
    private readonly Dictionary<int, Bbox> _boxOf = [];
    private readonly Dictionary<int, string> _pathOf = [];
    private readonly Dictionary<int, PlacementSide> _sideOf = [];
    private readonly HashSet<int> _faceDown = [];       // its own metal nearest the board is its top
    private readonly HashSet<int> _onNamedLayer = [];   // set to stand on a layer of the board, whatever part it is drawn over
    private readonly Dictionary<(string Package, int Port), int> _spotNets = [];
    private readonly Dictionary<(int Chip, int Partition), int> _partNets = [];
    private readonly Dictionary<int, PlacedCell> _cellOf = [];
    private readonly Dictionary<int, (CopperPieces Pieces, Technology Tech)> _chips = [];
    private CopperPieces _pieces = CopperPieces.Empty;
    private Technology? _tech;

    private PackageInsides(PackageWires wires) => _wires = wires;

    /// <summary>The flatten paths of the parts inside.</summary>
    public HashSet<string> Paths { get; } = new(StringComparer.Ordinal);

    public bool Holds(int instance) => _packageOf.ContainsKey(instance);

    /// <summary>A part is inside when it is on the package's side of the board and every one of its pins is within the body. A chip of another
    /// technology is held apart too, wherever it stands, when a pin of it is above its underside: what is under that pin is not its copper. So is
    /// one stacked with another: the upper one's underside is on the lower one's top; and one on bumps, whichever way it faces: only they join it.</summary>
    /// <param name="cellDir">The layout's cell folder.</param>
    public static PackageInsides Find(LayoutView view, IReadOnlyList<PlacedCell> placed, IReadOnlyList<PlacedPin> pads,
                                      IReadOnlyList<PlacedPinOrigin> origins, PackageWires wires, Technology? tech, string cellDir, string clayPath)
    {
        var found = new PackageInsides(wires);
        var stacked = Stacked(view, pads, origins, cellDir, tech);
        var bumped = new Dictionary<int, List<BumpJoint>>();
        if (tech is { Bumps.Count: > 0 } || Enumerable.Range(0, placed.Count).Any(i => placed[i] is { View: { } cell, CellDir: { } dir }
                && ChipCells.OwnTechnologyOfChip(view.Instances[i], cell, dir, tech) is { Bumps.Count: > 0 }))
        {
            found._standing = PackageBonds.WithParts(view, clayPath, tech).Parts;
            var joints = found._standing.Parts.ToLookup(p => p.Path, p => p.Joints);
            for (int i = 0; i < placed.Count; i++)
                if (joints[LayoutDesignFlatten.PathOf(view.Instances[i], i)].SelectMany(j => j).ToList() is { Count: > 0 } own) bumped[i] = own;
        }
        if (!wires.Any && stacked.Count == 0 && bumped.Count == 0 && !origins.Any(o => o.Layer == ChipCells.OffBoard)) return found;
        var pins = new Dictionary<int, List<(long X, long Y)>>();
        for (int p = 0; p < origins.Count; p++)
            (pins.TryGetValue(origins[p].Instance, out var own) ? own : pins[origins[p].Instance] = []).Add((pads[p].X, pads[p].Y));

        foreach (var package in wires.Packages)
        {
            var (hx, hy) = (package.Body.BodyXMm / 2, package.Body.BodyYMm / 2);
            var body = PackageBodies.Rect(2 * hx, 2 * hy).Select(q => package.At(q.X, q.Y, view.DbuPerMicron)).ToArray();
            foreach (var (i, at) in pins)
            {
                var inst = view.Instances[i];
                if (i == package.RootIndex || inst.Side != package.Placement.Side || placed[i] is not { View: { } cell }
                    || !LayoutRead.IsDevice(inst, placed[i].CellDir, cell) || LayoutReadBodies.IsGroundVia(cell, tech)
                    || !at.All(q => Within(body, q.X, q.Y))) continue;
                found._packageOf[i] = package;
                found._cellOf[i] = placed[i];
                found.Paths.Add(LayoutDesignFlatten.PathOf(inst, i));
            }
        }
        foreach (int i in origins.Where(o => o.Layer == ChipCells.OffBoard).Select(o => o.Instance).Concat(stacked).Concat(bumped.Keys).Distinct())
            if (!found.Holds(i) || view.Instances[i].FaceDown)
            {
                // Of a face-down one every pin is asked: a pad's pin can be on a metal under the one that meets the board.
                bool faceDown = view.Instances[i].FaceDown;
                if (faceDown) found._faceDown.Add(i);
                found._undersides[i] = [.. Enumerable.Range(0, origins.Count).Where(p => origins[p].Instance == i && (faceDown || origins[p].Layer != ChipCells.OffBoard))
                                                     .Select(p => (pads[p].X, pads[p].Y, origins[p].ChipLayer ?? origins[p].Layer))];
                found._packageOf.TryAdd(i, null);
                found._cellOf[i] = placed[i];
                found.Paths.Add(LayoutDesignFlatten.PathOf(view.Instances[i], i));
            }
        foreach (int i in found._packageOf.Keys)
        {
            found._placementOf[i] = view.Instances[i];
            found._pinsOf[i] = [.. Enumerable.Range(0, origins.Count).Where(p => origins[p].Instance == i).Select(p => (pads[p].X, pads[p].Y, origins[p].ChipLayer ?? origins[p].Layer))];
            var ports = placed[i].CellDir is { } folder ? TerminalMap.ResolveCell(folder).Terminals : [];
            found._portsOf[i] = [.. Enumerable.Range(0, origins.Count).Where(p => origins[p].Instance == i)
                .Select(p => ports.FirstOrDefault(t => t.LayoutPins.Contains(origins[p].PinKey, StringComparer.OrdinalIgnoreCase))?.Port ?? 0)];
        }
        // Only the bumps join a bumped part to what it stands on, or what stands on it to its bumps: a pin over metal it has no bump on is open.
        foreach (var (i, joints) in bumped.Where(b => found._packageOf.ContainsKey(b.Key)))
        {
            found._joints[i] = joints;
            found._undersides.Remove(i);
        }
        return found;

        static bool Within((double X, double Y)[] r, double x, double y)
        {
            int sign = 0;
            for (int k = 0; k < 4; k++)
            {
                var (a, b) = (r[k], r[(k + 1) % 4]);
                int s = Math.Sign((b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X));
                if (s == 0) continue;
                if (sign != 0 && s != sign) return false;
                sign = s;
            }
            return true;
        }
    }

    /// <summary>The chips with a pin over another chip on the same side, and those chips. And every chip on a side with more than one metal to
    /// stand on, since a pin's own record names one layer.</summary>
    private static HashSet<int> Stacked(LayoutView view, IReadOnlyList<PlacedPin> pads, IReadOnlyList<PlacedPinOrigin> origins, string cellDir, Technology? tech)
    {
        var stacked = new HashSet<int>();
        var chips = origins.Where(o => o.ChipLayer is not null).Select(o => o.Instance).Distinct().ToList();
        stacked.UnionWith(chips.Where(i => view.Instances[i].FaceDown));
        if (tech is not null) stacked.UnionWith(chips.Where(i => ChipCells.OuterMetal(tech, view.Instances[i].Side).Count > 1));
        if (chips.Count < 2) return stacked;
        string dir = CellHierarchy.LayoutBaseDirOf(cellDir);
        var box = chips.ToDictionary(i => i, i => CellHierarchy.InstanceBbox(view.Instances[i], dir));
        for (int p = 0; p < origins.Count; p++)
            if (origins[p].ChipLayer is not null)
                foreach (int under in chips)
                    if (under < origins[p].Instance && view.Instances[under].Side == view.Instances[origins[p].Instance].Side && box[under].Contains(pads[p].X, pads[p].Y))
                        stacked.UnionWith([under, origins[p].Instance]);
        return stacked;
    }

    /// <summary>Their copper, partitioned apart from the board's.</summary>
    /// <param name="drawn">Everything they draw, for a foot that is on one and on none of its pads.</param>
    /// <param name="copper">What of it a wire can reach.</param>
    /// <param name="cellDir">The layout's cell folder, as the board's own flatten was given it.</param>
    /// <param name="boundaryOf">What of a part's copper joins the partition: a part read as a cell of its own keeps only its boundary pads.</param>
    /// <remarks>A chip of another technology is left out of the board's flatten, whose layer table its layers do not follow. It is read
    /// here in its own technology, in a partition of its own: nothing joins it to anything but a wire or the pad it stands on.</remarks>
    public void Read(LayoutView view, IEnumerable<LayoutDesignFlatten.TaggedShape> drawn, IReadOnlyList<LayoutShape> copper, Technology? tech,
                     string cellDir, Func<IReadOnlyList<LayoutDesignFlatten.TaggedShape>, IReadOnlyList<LayoutShape>> boundaryOf)
    {
        if (_packageOf.Count == 0) return;
        var shapes = drawn.ToLookup(t => t.InstancePath, t => t.Shape, StringComparer.Ordinal);
        foreach (int i in _packageOf.Keys)
        {
            string path = LayoutDesignFlatten.PathOf(view.Instances[i], i);
            var box = Bbox.Empty;
            foreach (var shape in shapes[path]) box = box.Union(LayoutGeometry.BboxOf(shape));
            if (box.IsEmpty && _cellOf[i] is { Source: { } cell, CellDir: { } dir } && ChipCells.OwnTechnologyOfChip(view.Instances[i], cell, dir, tech) is { } own)
            {
                var one = new LayoutView { DbuPerMicron = view.DbuPerMicron };
                var upright = LayoutGeometry.AsArtwork(view.Instances[i]);   // read from the inside
                upright.Side = PlacementSide.Top;   // its layers have no other side: its placement's mirror is all that turns it over
                one.Instances.Add(upright);
                var ownShapes = LayoutDesignFlatten.FlattenTagged(one, cellDir, own, null, null).Shapes
                                                    .Select(t => t with { InstancePath = path }).ToList();
                foreach (var t in ownShapes) box = box.Union(LayoutGeometry.BboxOf(t.Shape));
                _chips[i] = (CopperPieces.Build(boundaryOf(ownShapes), own, []), own);
            }
            _boxOf[i] = box;
            _pathOf[i] = path;
            _sideOf[i] = view.Instances[i].Side;
            if (view.Instances[i].StandsOn is { Length: > 0 }) _onNamedLayer.Add(i);
        }
        (_pieces, _tech) = (CopperPieces.Build(copper, tech, []), tech);
    }

    /// <summary>The net of an inside pin, made on first use: a wire or a part standing on the pad puts something on it.</summary>
    public int NetOfSpot(PlacedPackage package, int port, LayoutRead.NetTable nets)
        => _spotNets.TryGetValue((package.Path, port), out int net) ? net : _spotNets[(package.Path, port)] = nets.Open();

    private CopperPieces _board = CopperPieces.Empty;

    /// <summary>The pins on the underside of each chip on the board, by its own layer, until its nets are first asked for.</summary>
    private readonly Dictionary<int, (long X, long Y, LayerKey Layer)[]> _undersides = [];

    private InsideParts _standing = InsideParts.None;
    private readonly Dictionary<int, List<BumpJoint>> _joints = [];

    /// <summary>The pins of each bumped part, by the layers of its own technology.</summary>
    private readonly Dictionary<int, List<(long X, long Y, LayerKey Layer)>> _pinsOf = [];
    /// <summary>The cell's port each of those is.</summary>
    private readonly Dictionary<int, List<int>> _portsOf = [];
    private readonly Dictionary<int, CopperPieces?> _insideOf = [];
    private readonly Dictionary<int, List<(long X, long Y, int Port, int Partition, int Inside)>> _nodesOf = [];
    private readonly Dictionary<int, LayoutInstance> _placementOf = [];

    // A part's own interconnect in its own frame, its lines and spirals taken out as its own comparison takes them.
    private CopperPieces? InsideOf(int chip)
    {
        if (_insideOf.TryGetValue(chip, out var known)) return known;
        if (_cellOf[chip] is not { Source: { } cell, CellDir: { } dir } || !_chips.TryGetValue(chip, out var own)) return _insideOf[chip] = null;
        string layouts = CellHierarchy.LayoutBaseDirOf(dir);
        var placed = cell.Instances.Select(i => CellLayoutResolver.Resolve(i, layouts, own.Tech)).Select(r => r.State == CellLayoutState.Resolved
            ? new PlacedCell(r.View, r.ResolvedCellDir) { Source = r.SourceView ?? r.View } : new PlacedCell(null, null)).ToArray();
        var bodies = LayoutReadBodies.Find(cell, placed, new Dictionary<int, string>(), own.Tech);
        return _insideOf[chip] = CopperPieces.Build([.. LayoutDesignFlatten.FlattenTagged(cell, dir, own.Tech, null, null, bodies.Inner).Shapes
            .Where(t => !bodies.Paths.Contains(t.InstancePath)).Select(t => t.Shape)], own.Tech);
    }

    private (long X, long Y) Local(int chip, CopperPieces inside, long gx, long gy)
    {
        var inst = _placementOf[chip];
        for (int r = 0; r < Math.Max(1, inst.Rows); r++)
            for (int c = 0; c < Math.Max(1, inst.Cols); c++)
                if (LayoutInstanceTransform.InverseTransformPoint(gx, gy, inst, r, c) is var (ax, ay)
                    && (inst.Rows * inst.Cols <= 1 || inside.IndexAt((long)Math.Round(ax), (long)Math.Round(ay), null) >= 0))
                    return ((long)Math.Round(ax), (long)Math.Round(ay));
        return (long.MinValue, long.MinValue);
    }

    // The pins of a chip, each with the partition its pad is in and the net its metal is on inside the chip, -1 for none.
    private List<(long X, long Y, int Port, int Partition, int Inside)> PinsInside(int chip)
    {
        if (_nodesOf.TryGetValue(chip, out var pins)) return pins;
        _nodesOf[chip] = pins = [];
        if (!_chips.TryGetValue(chip, out var own)) return pins;
        var inside = InsideOf(chip);
        foreach (var ((x, y, layer), port) in (_pinsOf.GetValueOrDefault(chip) ?? []).Zip(_portsOf.GetValueOrDefault(chip) ?? []))
        {
            int pad = LayoutRead.IndexAtPin(own.Pieces, x, y, layer, own.Tech), met = -1;
            if (inside is not null && Local(chip, inside, x, y) is var (lx, ly)) met = LayoutRead.IndexAtPin(inside, lx, ly, layer, own.Tech);
            pins.Add((x, y, port, pad < 0 ? -1 : own.Pieces.NetOfPiece(pad), met < 0 ? -1 : inside!.NetOfPiece(met)));
        }
        return pins;
    }

    // What a point of a chip's metal is, of the pins that metal has: the nearest one's terminal. The pads of one terminal are one when they are
    // joined inside the chip. Two terminals never are, whatever joins them there: the ends of a line, whose one shape is in the partition, are two.
    private (int Chip, int Partition)? TerminalAt(int chip, long x, long y, Func<(long X, long Y, int Port, int Partition, int Inside), bool> on)
    {
        var pins = PinsInside(chip);
        int near = -1;
        double Away(int k) => Math.Pow(pins[k].X - x, 2) + Math.Pow(pins[k].Y - y, 2);
        for (int k = 0; k < pins.Count; k++) if (on(pins[k]) && (near < 0 || Away(k) < Away(near))) near = k;
        if (near < 0) return null;
        var pin = pins[near];
        return (chip, InsideNode + (pin.Port > 0 && pin.Inside >= 0 ? pins.FindIndex(p => p.Port == pin.Port && p.Inside == pin.Inside) : near));
    }

    private (int Chip, int Partition) NodeOf(int chip, int partition, long x, long y)
        => chip >= 0 && TerminalAt(chip, x, y, p => p.Partition == partition) is { } terminal ? terminal : (chip, partition);

    private const int InPackages = -3;
    private const int InsideNode = 1_000_000;   // above any partition's number

    /// <summary>What is wrong with them.</summary>
    public IEnumerable<(string Text, bool Fault)> BumpProblems(int dbuPerMicron) => Bumps.Problems(_standing, dbuPerMicron);

    // Metal a bump can join: a partition of the board (Chip = -1) or of a part, or a spot of a package (Chip = -2, by its place in _spots).
    private readonly Dictionary<(int Chip, int Partition), (int Chip, int Partition)> _sameAs = [];
    private readonly List<(PlacedPackage Package, int Port)> _spots = [];

    private (int Chip, int Partition) Root((int Chip, int Partition) at)
    {
        while (_sameAs.TryGetValue(at, out var up)) at = up;
        return at;
    }

    /// <summary>Joins the metal at the two ends of every bump that touches, and gives the partitions of the board that are one net by them: through
    /// a part, and under a bump that touches two. Called once, before any net is numbered.</summary>
    /// <param name="modelled">The pins of the named parts that a <c>BUMP</c> of the schematic is on. A bump of such a pin joins nothing: it is a
    /// device of its own (<see cref="EmitBumps"/>).</param>
    public IReadOnlyList<(int A, int B)> JoinedByBumps(Func<IReadOnlySet<string>, IReadOnlySet<(string Part, int Port)>>? modelled, LayoutView view)
    {
        var joined = new List<(int, int)>();
        string NameOf(int chip) => view.Instances[chip] is var inst && (inst.SchematicId ?? inst.DisplayRefDes) is { Length: > 0 } named ? named : _pathOf[chip];
        var asDevices = _joints.Count == 0 ? null : modelled?.Invoke(_joints.Keys.Where(_chips.ContainsKey).Select(NameOf).ToHashSet(StringComparer.Ordinal));
        foreach (var (chip, joints) in _joints)
        {
            if (!_chips.TryGetValue(chip, out var part)) continue;
            string name = NameOf(chip);
            HashSet<(int, int)> NodesOf(int sign) => asDevices is { Count: > 0 } ? _pinsOf[chip].Zip(_portsOf[chip]).Where(p => asDevices.Contains((name, sign * p.Second)))
                .Select(p => (At: p.First, Piece: LayoutRead.IndexAtPin(part.Pieces, p.First.X, p.First.Y, p.First.Layer, part.Tech))).Where(p => p.Piece >= 0)
                .Select(p => NodeOf(chip, part.Pieces.NetOfPiece(p.Piece), p.At.X, p.At.Y)).ToHashSet() : [];
            var (devices, across) = (NodesOf(1), NodesOf(-1));
            var ideal = new List<double>();
            foreach (var j in joints.Where(j => j.Touches))
            {
                var ends = new List<(int, int)>();
                if (j.OfPart)
                {
                    if (NodeOn(chip, j.At.X, j.At.Y, BumpTypes.ConductorOf(j.Bump.Tech, j.Bump.Type)) is { } built) ends.Add(built);
                    foreach (var (x, y) in j.Contacts) if (Beneath(j.Under, x, y, j.On) is { } met) ends.Add(met);
                }
                else
                {
                    var (x, y) = Bumps.Points(j.Bump.Pad.Count > 0 && j.Under is null ? j.Bump.Pad : j.Plan) is [var p, ..] ? p : j.At;
                    if (Beneath(j.Under, x, y, BumpTypes.ConductorOf(j.Bump.Tech, j.Bump.Type)) is { } built) ends.Add(built);
                    foreach (var (cx, cy) in j.Contacts)
                        if (NodeOn(chip, cx, cy, j.On) is { } met) ends.Add(met);
                }
                // Its one end on the part, and every other on what it is mounted on.
                int first = 1;
                if (ends.Count > 1 && ends.FindIndex(e => devices.Contains(e)) is >= 0 and var on)
                {
                    (ends[0], ends[on]) = (ends[on], ends[0]);
                    _devices.Add((j, ends[0], ends[1]));
                    first = 2;
                }
                else if (ends.Count > 1 && !ends.Any(across.Contains)) ideal.Add((j.ToNm - j.FromNm) / 1000.0);
                for (int k = first; k < ends.Count; k++) Join(ends[first - 1], ends[k]);
            }
            if (ideal.Count > 0) IdealBumps.Add((name, ideal.Count, ideal.Average()));
        }
        return joined;

        void Join((int Chip, int) a, (int Chip, int) b)
        {
            (a, b) = (Root(a), Root(b));
            if (a == b) return;
            if (a.Chip == -1 && b.Chip == -1) joined.Add((a.Item2, b.Item2));
            // The board's own is the one that is asked for its number, then a package's.
            if (b.Chip == -1 || b.Chip == -2 && a.Chip != -1) (a, b) = (b, a);
            _sameAs[b] = a;
        }

        // A part's metal at a point of the layout. A part read as a cell of its own has only its pins' pads in the partition: a bump on another pad
        // is on the pin that pad is joined to inside the part, and otherwise on a net of its own.
        (int, int)? NodeOn(int chip, long x, long y, StackupLayer? layer)
        {
            if (!_chips.TryGetValue(chip, out var own)) return null;
            if (On(own.Pieces, x, y, layer) is >= 0 and var piece) return NodeOf(chip, own.Pieces.NetOfPiece(piece), x, y);
            if (InsideOf(chip) is not { } inside) return null;
            var (lx, ly) = Local(chip, inside, x, y);
            if (On(inside, lx, ly, layer) is not (>= 0 and var met)) return null;
            int net = inside.NetOfPiece(met);
            return TerminalAt(chip, x, y, p => p.Partition >= 0 && p.Inside == net) ?? (chip, 2 * InsideNode + net);
        }

        static int On(CopperPieces pieces, long x, long y, StackupLayer? layer)
            => layer is null ? -1 : layer.DrawingLayers.Select(k => pieces.IndexAt(x, y, k)).FirstOrDefault(p => p >= 0, -1);

        (int, int)? Beneath(string? under, long x, long y, StackupLayer? layer)
        {
            if (under is null) return On(_board, x, y, layer) is >= 0 and var piece ? (-1, _board.NetOfPiece(piece)) : null;
            foreach (var (i, path) in _pathOf)
                if (path == under)
                    return NodeOn(i, x, y, layer);
            if (_wires.Bonds.At(x, y) is not { } spot) return null;
            int at = _spots.FindIndex(s => s.Package.Path == spot.Package.Path && s.Port == spot.Port);
            if (at < 0) { at = _spots.Count; _spots.Add((spot.Package, spot.Port)); }
            return (-2, at);
        }
    }

    private readonly List<(BumpJoint Joint, (int, int) Part, (int, int) Other)> _devices = [];

    /// <summary>For each part, how many of its bumps join two nets with nothing in the schematic for them, and the mean height, µm.</summary>
    public List<(string Part, int Count, double Micrometres)> IdealBumps { get; } = [];


    /// <summary>Whether a bump of the layout at a point is one a part stands on.</summary>
    public bool IsJoint(long x, long y) => _joints.Values.SelectMany(j => j).Any(j => !j.OfPart && j.Touches && j.At == (x, y));

    /// <summary>A device for each bump the schematic has a <c>BUMP</c> for.</summary>
    public void EmitBumps(LayoutRead.NetTable nets, List<LvsDevice> devices, List<LvsPadGeometry> padGeometry, string document, int dbuPerMicron)
    {
        foreach (var (joint, part, other) in _devices)
        {
            int[] on = [NetOf(part), NetOf(other)];
            for (int t = 0; t < 2; t++)
            {
                nets.Attach(on[t], devices.Count, t);
                padGeometry.Add(new LvsPadGeometry(devices.Count, t, joint.At.X, joint.At.Y, joint.Bump.Type.Layer, (long)(joint.Bump.AcrossM(dbuPerMicron) * 1e6 * dbuPerMicron), -1));
            }
            devices.Add(new LvsDevice(joint.Name, joint.Name, new DeviceType(DeviceKind.Bump, null, joint.Bump.Type.Name),
                [new LvsTerminal(1, "A", on[0]), new LvsTerminal(2, "B", on[1])],
                new Dictionary<string, object?>
                {
                    ["N"] = 1.0, ["Diameter"] = joint.Bump.AcrossM(dbuPerMicron), ["Height"] = (joint.ToNm - joint.FromNm) * 1e-9,
                },
                new LvsProvenance(document, joint.Name, joint.At.X, joint.At.Y))
            {
                Generator = nameof(SymbolKind.Bump),
                ParameterFacts = new Dictionary<string, LvsParameterFact> { ["N"] = new(UnitDimension.None), ["Diameter"] = new(UnitDimension.Length), ["Height"] = new(UnitDimension.Length) },
            });
        }

        int NetOf((int Chip, int Partition) at)
        {
            var root = Root(at);
            return root.Chip == -1 ? nets.Of(root.Partition)
                 : root.Chip == -2 ? NetOfSpot(_spots[root.Partition].Package, _spots[root.Partition].Port, nets)
                 : _partNets.TryGetValue(root, out int net) ? net : _partNets[root] = nets.Open();
        }
    }

    /// <summary>What a chip is soldered to by its underside, and all of its own metal that reaches it, on one net: before any other pin is read.</summary>
    private void Solder(int chip, LayoutRead.NetTable nets)
    {
        if (!_undersides.Remove(chip, out var pins) || !_chips.TryGetValue(chip, out var own)) return;
        foreach (var (x, y, layer) in pins)
            if (LayoutRead.IndexAtPin(own.Pieces, x, y, layer, own.Tech) is >= 0 and var piece
                && (!_faceDown.Contains(chip) || TopPieceAt(own.Pieces, own.Tech, x, y) is >= 0 and var met && own.Pieces.NetOfPiece(met) == own.Pieces.NetOfPiece(piece))
                && NetUnder(chip, x, y, nets) is >= 0 and var under)
                _partNets.TryAdd(Root(NodeOf(chip, own.Pieces.NetOfPiece(piece), x, y)), under);
    }

    /// <summary>The board's own copper, which the chips outside a package stand on.</summary>
    public void StandOn(CopperPieces board) => _board = board;

    /// <summary>The part a part stands on at a point: the last one placed before it there, as it is drawn and as it stands in 3D. -1 for none.</summary>
    private int PartUnder(int part, long x, long y)
    {
        if (_onNamedLayer.Contains(part)) return -1;
        int under = -1;
        foreach (var (i, box) in _boxOf)
            if (i < part && i > under && ReferenceEquals(_packageOf[i], _packageOf[part]) && _sideOf[i] == _sideOf[part] && box.Contains(x, y)) under = i;
        return under;
    }

    /// <summary>The net on a part's top at a point, or -1 where it has no metal there.</summary>
    private int NetOnTop(int part, long x, long y, LayoutRead.NetTable nets)
    {
        Solder(part, nets);
        var (pieces, chip, own) = _chips.TryGetValue(part, out var c) ? (c.Pieces, part, c.Tech) : (_pieces, -1, _tech);
        return NetOfPiece(pieces, chip, TopPieceAt(pieces, own, x, y, back: _faceDown.Contains(part)), _packageOf[part], x, y, nets);
    }

    /// <summary>The net under a chip at a point: the top of the part it is stacked on, else the board's surface copper. -1 where there is no metal.</summary>
    private int NetUnder(int chip, long x, long y, LayoutRead.NetTable nets)
    {
        if (PartUnder(chip, x, y) is >= 0 and var part) return NetOnTop(part, x, y, nets);
        if (_packageOf[chip] is { } package)
            return _wires.Bonds.At(x, y) is { } spot && ReferenceEquals(spot.Package, package) ? NetOfSpot(package, spot.Port, nets) : -1;
        if (_tech is null) return -1;
        foreach (var key in ChipCells.MetalUnder(_tech, _placementOf[chip]))
            if (_board.IndexAt(x, y, key) is >= 0 and var piece) return nets.Of(_board.NetOfPiece(piece));
        return -1;
    }

    /// <summary>The net of an inside part's pin at a point of its own copper, or -1 where it has none there.</summary>
    public int NetAtPin(int instance, long x, long y, PlacedPinOrigin pin, Technology? tech, LayoutRead.NetTable nets)
    {
        var (pieces, chip, own) = _chips.TryGetValue(instance, out var c) ? (c.Pieces, instance, c.Tech) : (_pieces, -1, tech);
        int piece = LayoutRead.IndexAtPin(pieces, x, y, pin.ChipLayer ?? pin.Layer, own);
        Solder(instance, nets);
        if (_packageOf[instance] is null && pin.Layer != ChipCells.OffBoard && !_joints.ContainsKey(instance) && NetUnder(instance, x, y, nets) is >= 0 and var under) return under;
        return NetOfPiece(pieces, chip, piece, _packageOf[instance], x, y, nets);
    }

    private int NetOfPiece(CopperPieces pieces, int chip, int piece, PlacedPackage? package, long x, long y, LayoutRead.NetTable nets)
    {
        if (piece < 0) return -1;
        int partition = pieces.NetOfPiece(piece);
        // The parts that share one partition of their own number it from 0, as the board does its own.
        if ((chip < 0 ? (Chip: InPackages, Partition: partition) : Root(NodeOf(chip, partition, x, y))) is var root && root.Chip == -1) return nets.Of(root.Partition);
        if (root.Chip == -2) return NetOfSpot(_spots[root.Partition].Package, _spots[root.Partition].Port, nets);
        bool onBack = !_faceDown.Contains(chip) && !_joints.ContainsKey(chip);   // what a die grounds through its back is on what it stands on, unless its back is its top
        if (onBack && package is null && pieces.IsGround(partition) && (NetUnder(chip, x, y, nets) is >= 0 and var under ? under
                : _boxOf.TryGetValue(chip, out var box) ? NetUnder(chip, (box.MinX + box.MaxX) / 2, (box.MinY + box.MaxY) / 2, nets) : -1) is >= 0 and var back)
            return back;
        if (onBack && package is not null && pieces.IsGround(partition) && chip >= 0 && _boxOf.TryGetValue(chip, out var stood)
            && ((stood.MinX + stood.MaxX) / 2, (stood.MinY + stood.MaxY) / 2) is var (cx, cy) && PartUnder(chip, cx, cy) is >= 0 and var lower)
        {
            if (NetOnTop(lower, cx, cy, nets) is >= 0 and var on) return on;
        }
        else if (onBack && package is not null && pieces.IsGround(partition) && PackageTypes.Find(package.Body.Name) is { PadName: not null } type)
            return NetOfSpot(package, type.PinCount, nets);
        return _partNets.TryGetValue(root, out int net) ? net : _partNets[root] = nets.Open();
    }

    /// <summary>The piece a foot on a part lands on: the one on the highest conductor there. A die's back metal lies under its pads,
    /// and the first piece found at a point was the back, which put every foot on that die on one net.</summary>
    /// <param name="back">Of a face-down part, whose top is its back: the lowest metal under its substrate.</param>
    private static int TopPieceAt(CopperPieces pieces, Technology? tech, long x, long y, bool back = false)
    {
        var substrate = tech?.Stackup.Layers.LastOrDefault(l => l is { Kind: StackupKind.Dielectric, Epsr: > 1, ThicknessDbu: > 0 });
        IEnumerable<StackupLayer> rows = tech?.Stackup.Layers ?? [];
        foreach (var layer in back ? rows.Reverse() : rows)
            if (ReferenceEquals(layer, substrate)) return -1;   // bare: the metal under the substrate is not on top of it (InsidePart.TopAt)
            else if (layer.Kind == StackupKind.Conductor)
                foreach (var key in layer.DrawingLayers)
                    if (pieces.IndexAt(x, y, key) is var piece and >= 0) return piece;
        return pieces.IndexAt(x, y, layer: null);
    }

    /// <summary>The highest piece at a point of the board: what a wire bonded from above lands on, whatever grounds are under it.</summary>
    internal static int HighestAt(CopperPieces pieces, Technology? tech, long x, long y)
    {
        foreach (var layer in tech?.Stackup.Layers ?? [])
            if (layer.Kind == StackupKind.Conductor)
                foreach (var key in layer.DrawingLayers)
                    if (pieces.IndexAt(x, y, key) is var piece and >= 0) return piece;
        return pieces.IndexAt(x, y, layer: null);
    }

    /// <summary>What a foot over a package lands on. False: nothing of a package is here, and the foot is the board's to place.</summary>
    /// <param name="net">The net it reached, or -1 for a foot on a part's bare top.</param>
    /// <param name="elsewhere">The spot it is on, when that package is inside a cell.</param>
    public bool TryFoot(long x, long y, long zNm, LayoutRead.NetTable nets, Func<int, int> nearestBodyPinNet, out int net, out PackageBondSpot? elsewhere)
    {
        (net, elsewhere) = (-1, null);
        if (!_wires.Bonds.Any && _packageOf.Count == 0) return false;
        var spot = _wires.Bonds.At(x, y, zNm);
        int over = -1;
        foreach (var (i, box) in _boxOf.OrderByDescending(b => b.Key))   // of stacked parts, the one on top
            if (box.Contains(x, y))
            {
                net = NetOnTop(i, x, y, nets);
                if (net < 0) net = nearestBodyPinNet(i);
                if (net >= 0) return true;
                over = i;
            }
        if (over >= 0 && spot is not { IsPad: false }) return true;
        if (spot is null) return false;
        if (!PackageWires.IsOwn(spot.Package)) { elsewhere = spot; return true; }
        net = NetOfSpot(spot.Package, spot.Port, nets);
        return true;
    }
}

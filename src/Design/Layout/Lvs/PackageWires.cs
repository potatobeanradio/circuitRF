// What bond wires inside a package land on: the package's own bond spots, and the parts that stand on its pad.
//
// Both are above the board, so neither may be looked up in the board's copper: under lead 1's bond spot is land 1, which is the lead's
// OUTSIDE pin, and under a die on the exposed pad is the pad's land, on what may be the same drawing layer as the die's own pads.
// A part inside a package therefore has a partition of its own, and nothing joins it to the board but a wire.

using CircuitRF.Design.Layout.Extraction;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.RailRf;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Layout.Lvs;

/// <summary>The packages of one layout that a bond wire lands on.</summary>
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
        if (wbonds.Count == 0) return None;
        var bonds = PackageBonds.Of(view, clayPath, tech);
        if (!bonds.Any) return None;
        var wired = new Dictionary<string, PlacedPackage>(StringComparer.Ordinal);
        foreach (var wire in wbonds.Where(w => !w.Drifted).SelectMany(w => w.Design.AllWires()).Where(w => w.Points.Count > 1))
            foreach (var foot in new[] { wire.Points[0], wire.Points[^1] })
                if (bonds.At(LayoutUnits.NmToDbu(foot.X, view.DbuPerMicron), LayoutUnits.NmToDbu(foot.Y, view.DbuPerMicron), foot.Z) is { } spot
                    && IsOwn(spot.Package))
                    wired.TryAdd(spot.Package.Path, spot.Package);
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
    private readonly Dictionary<int, PlacementSide> _sideOf = [];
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
    /// one stacked with another: the upper one's underside is on the lower one's top.</summary>
    /// <param name="cellDir">The layout's cell folder.</param>
    public static PackageInsides Find(LayoutView view, IReadOnlyList<PlacedCell> placed, IReadOnlyList<PlacedPin> pads,
                                      IReadOnlyList<PlacedPinOrigin> origins, PackageWires wires, Technology? tech, string cellDir)
    {
        var found = new PackageInsides(wires);
        var stacked = Stacked(view, pads, origins, cellDir, tech);
        if (!wires.Any && stacked.Count == 0 && !origins.Any(o => o.Layer == ChipCells.OffBoard)) return found;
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
        foreach (int i in origins.Where(o => o.Layer == ChipCells.OffBoard).Select(o => o.Instance).Concat(stacked).Distinct())
            if (!found.Holds(i))
            {
                found._undersides[i] = [.. Enumerable.Range(0, origins.Count).Where(p => origins[p].Instance == i && origins[p].Layer != ChipCells.OffBoard)
                                                     .Select(p => (pads[p].X, pads[p].Y, origins[p].ChipLayer ?? origins[p].Layer))];
                found._packageOf[i] = null;
                found._cellOf[i] = placed[i];
                found.Paths.Add(LayoutDesignFlatten.PathOf(view.Instances[i], i));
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
                var upright = LayoutGeometry.Clone(view.Instances[i]);
                upright.StackedDie = false;         // read from the inside
                upright.Side = PlacementSide.Top;   // its layers have no other side: its placement's mirror is all that turns it over
                one.Instances.Add(upright);
                var ownShapes = LayoutDesignFlatten.FlattenTagged(one, cellDir, own, null, null).Shapes
                                                    .Select(t => t with { InstancePath = path }).ToList();
                foreach (var t in ownShapes) box = box.Union(LayoutGeometry.BboxOf(t.Shape));
                _chips[i] = (CopperPieces.Build(boundaryOf(ownShapes), own, []), own);
            }
            _boxOf[i] = box;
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

    /// <summary>What a chip is soldered to by its underside, and all of its own metal that reaches it, on one net: before any other pin is read.</summary>
    private void Solder(int chip, LayoutRead.NetTable nets)
    {
        if (!_undersides.Remove(chip, out var pins) || !_chips.TryGetValue(chip, out var own)) return;
        foreach (var (x, y, layer) in pins)
            if (LayoutRead.IndexAtPin(own.Pieces, x, y, layer, own.Tech) is >= 0 and var piece && NetUnder(chip, x, y, nets) is >= 0 and var under)
                _partNets.TryAdd((chip, own.Pieces.NetOfPiece(piece)), under);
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
        return NetOfPiece(pieces, chip, TopPieceAt(pieces, own, x, y), _packageOf[part], x, y, nets);
    }

    /// <summary>The net under a chip at a point: the top of the part it is stacked on, else the board's surface copper. -1 where there is no metal.</summary>
    private int NetUnder(int chip, long x, long y, LayoutRead.NetTable nets)
    {
        if (PartUnder(chip, x, y) is >= 0 and var part) return NetOnTop(part, x, y, nets);
        if (_tech is null) return -1;
        foreach (var key in ChipCells.OuterMetal(_tech, _sideOf.GetValueOrDefault(chip)))
            if (_board.IndexAt(x, y, key) is >= 0 and var piece) return nets.Of(_board.NetOfPiece(piece));
        return -1;
    }

    /// <summary>The net of an inside part's pin at a point of its own copper, or -1 where it has none there.</summary>
    public int NetAtPin(int instance, long x, long y, PlacedPinOrigin pin, Technology? tech, LayoutRead.NetTable nets)
    {
        var (pieces, chip, own) = _chips.TryGetValue(instance, out var c) ? (c.Pieces, instance, c.Tech) : (_pieces, -1, tech);
        int piece = LayoutRead.IndexAtPin(pieces, x, y, pin.ChipLayer ?? pin.Layer, own);
        Solder(instance, nets);
        if (_packageOf[instance] is null && pin.Layer != ChipCells.OffBoard && NetUnder(instance, x, y, nets) is >= 0 and var under) return under;
        return NetOfPiece(pieces, chip, piece, _packageOf[instance], x, y, nets);
    }

    private int NetOfPiece(CopperPieces pieces, int chip, int piece, PlacedPackage? package, long x, long y, LayoutRead.NetTable nets)
    {
        if (piece < 0) return -1;
        int partition = pieces.NetOfPiece(piece);
        if (package is null && pieces.IsGround(partition) && (NetUnder(chip, x, y, nets) is >= 0 and var under ? under
                : _boxOf.TryGetValue(chip, out var box) ? NetUnder(chip, (box.MinX + box.MaxX) / 2, (box.MinY + box.MaxY) / 2, nets) : -1) is >= 0 and var back)
            return back;
        // What a die grounds through its back is on what it stands on.
        if (package is not null && pieces.IsGround(partition) && chip >= 0 && _boxOf.TryGetValue(chip, out var stood)
            && ((stood.MinX + stood.MaxX) / 2, (stood.MinY + stood.MaxY) / 2) is var (cx, cy) && PartUnder(chip, cx, cy) is >= 0 and var lower)
        {
            if (NetOnTop(lower, cx, cy, nets) is >= 0 and var on) return on;
        }
        else if (package is not null && pieces.IsGround(partition) && PackageTypes.Find(package.Body.Name) is { PadName: not null } type)
            return NetOfSpot(package, type.PinCount, nets);
        return _partNets.TryGetValue((chip, partition), out int net) ? net : _partNets[(chip, partition)] = nets.Open();
    }

    /// <summary>The piece a foot on a part lands on: the one on the highest conductor there. A die's back metal lies under its pads,
    /// and the first piece found at a point was the back, which put every foot on that die on one net.</summary>
    private static int TopPieceAt(CopperPieces pieces, Technology? tech, long x, long y)
    {
        var substrate = tech?.Stackup.Layers.LastOrDefault(l => l is { Kind: StackupKind.Dielectric, Epsr: > 1, ThicknessDbu: > 0 });
        foreach (var layer in tech?.Stackup.Layers ?? [])
            if (ReferenceEquals(layer, substrate)) return -1;   // bare: the metal under the substrate is not on top of it (InsidePart.TopAt)
            else if (layer.Kind == StackupKind.Conductor)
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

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

/// <summary>The parts standing inside the wired packages, and the nets of everything a foot can reach in there.</summary>
internal sealed class PackageInsides
{
    private readonly PackageWires _wires;
    private readonly Dictionary<int, PlacedPackage> _packageOf = [];
    private readonly Dictionary<int, Bbox> _boxOf = [];
    private readonly Dictionary<(string Package, int Port), int> _spotNets = [];
    private readonly Dictionary<int, int> _partNets = [];
    private CopperPieces _pieces = CopperPieces.Empty;

    private PackageInsides(PackageWires wires) => _wires = wires;

    /// <summary>The flatten paths of the parts inside.</summary>
    public HashSet<string> Paths { get; } = new(StringComparer.Ordinal);

    public bool Holds(int instance) => _packageOf.ContainsKey(instance);

    /// <summary>A part is inside when it is on the package's side of the board and every one of its pins is within the body.</summary>
    public static PackageInsides Find(LayoutView view, IReadOnlyList<PlacedCell> placed, IReadOnlyList<PlacedPin> pads,
                                      IReadOnlyList<PlacedPinOrigin> origins, PackageWires wires, Technology? tech)
    {
        var found = new PackageInsides(wires);
        if (!wires.Any) return found;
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
                found.Paths.Add(LayoutDesignFlatten.PathOf(inst, i));
            }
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

    /// <summary>Their copper, partitioned apart from the board's.</summary>
    /// <param name="drawn">Everything they draw, for a foot that is on one and on none of its pads.</param>
    /// <param name="copper">What of it a wire can reach.</param>
    public void Read(LayoutView view, IEnumerable<LayoutDesignFlatten.TaggedShape> drawn, IReadOnlyList<LayoutShape> copper, Technology? tech)
    {
        if (_packageOf.Count == 0) return;
        var shapes = drawn.ToLookup(t => t.InstancePath, t => t.Shape, StringComparer.Ordinal);
        foreach (int i in _packageOf.Keys)
        {
            var box = Bbox.Empty;
            foreach (var shape in shapes[LayoutDesignFlatten.PathOf(view.Instances[i], i)]) box = box.Union(LayoutGeometry.BboxOf(shape));
            _boxOf[i] = box;
        }
        _pieces = CopperPieces.Build(copper, tech, []);
    }

    /// <summary>The net of an inside pin, made on first use: a wire or a part standing on the pad puts something on it.</summary>
    public int NetOfSpot(PlacedPackage package, int port, LayoutRead.NetTable nets)
        => _spotNets.TryGetValue((package.Path, port), out int net) ? net : _spotNets[(package.Path, port)] = nets.Open();

    /// <summary>The net of an inside part's pin at a point of its own copper, or -1 where it has none there.</summary>
    public int NetAtPin(int instance, long x, long y, LayerKey layer, Technology? tech, LayoutRead.NetTable nets)
        => NetOfPiece(LayoutRead.IndexAtPin(_pieces, x, y, layer, tech), _packageOf[instance], nets);

    private int NetOfPiece(int piece, PlacedPackage package, LayoutRead.NetTable nets)
    {
        if (piece < 0) return -1;
        int partition = _pieces.NetOfPiece(piece);
        // What a die grounds through its back is on what it stands on.
        if (_pieces.IsGround(partition) && PackageTypes.Find(package.Body.Name) is { PadName: not null } type)
            return NetOfSpot(package, type.PinCount, nets);
        return _partNets.TryGetValue(partition, out int net) ? net : _partNets[partition] = nets.Open();
    }

    /// <summary>What a foot over a package lands on. False: nothing of a package is here, and the foot is the board's to place.</summary>
    /// <param name="net">The net it reached, or -1 for a foot on a part's bare top.</param>
    /// <param name="elsewhere">The spot it is on, when that package is inside a cell.</param>
    public bool TryFoot(long x, long y, long zNm, LayoutRead.NetTable nets, Func<int, int> nearestBodyPinNet, out int net, out PackageBondSpot? elsewhere)
    {
        (net, elsewhere) = (-1, null);
        if (!_wires.Bonds.Any) return false;
        var spot = _wires.Bonds.At(x, y, zNm);
        int over = -1;
        foreach (var (i, box) in _boxOf)
            if (box.Contains(x, y))
            {
                net = NetOfPiece(_pieces.IndexAt(x, y, layer: null), _packageOf[i], nets);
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

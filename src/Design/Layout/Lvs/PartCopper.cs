// THE COPPER OF THE PARTS THAT ARE COPPER, WHERE IT LIES ON SOMEBODY ELSE'S.
//
// LayoutReadBodies takes a line's, a bend's, a tee's or a spiral's metal out of the partition and reads the part at its
// pins alone. Metal that is nowhere in the partition joins nothing there: a bend laid over a capacitor's grounded land
// compared clean, with a short in the artwork. Asked here once the nets are known: each such piece of metal, against
// the partition's copper and against every other such part's, on its own level.
//
// WHAT COUNTS. The two share an area thicker than the partition's own hairline, and no pin on that piece of metal is on
// the other's net. Touching at an edge is a junction's business (LayoutReadBodies). Copper on no net at all is left
// alone: a part's metal over a bit of copper nothing else is on shorts nothing.

using CircuitRF.Diagnostics;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Extraction;

namespace CircuitRF.Design.Layout.Lvs;

internal static class PartCopper
{
    /// <summary>One piece of a part's own metal: the part, its level, and the nets of the pins on it.</summary>
    private sealed record Metal(int Instance, LayerKey Layer, IReadOnlySet<LayerKey> Level, CopperPieces Copper, int Piece, HashSet<int> Nets);

    public static void Report(
        LayoutView view, IReadOnlyList<PlacedCell> placed, IReadOnlyList<LayoutDesignFlatten.TaggedShape> shapes, LayoutReadBodies bodies,
        IReadOnlyList<PlacedPin> pads, IReadOnlyList<PlacedPinOrigin> origins, PackageInsides insides, CopperPieces pieces, LayoutRead.NetTable nets,
        IReadOnlyList<LvsDevice> devices, IReadOnlyList<LvsPadGeometry> padGeometry, Technology? tech, LvsGeometryNaming naming, List<Diagnostic> notes)
    {
        if (tech is null || !bodies.Any) return;

        var metals = new List<Metal>();
        var copperOf = shapes.Where(t => bodies.Paths.Contains(t.InstancePath)).ToLookup(t => t.InstancePath, t => t.Shape);
        for (int i = 0; i < view.Instances.Count; i++)
        {
            if (!bodies.Instances.Contains(i) || insides.Holds(i) || copperOf[LayoutDesignFlatten.PathOf(view.Instances[i], i)].ToList() is not { Count: > 0 } own) continue;
            var copper = CopperPieces.Build(own, tech);
            var pins = new Dictionary<int, HashSet<int>>();   // the part's own net of metal -> the nets of the pins on it
            for (int p = 0; p < origins.Count; p++)
                if (origins[p].Instance == i && LayoutRead.IndexAtPin(copper, pads[p].X, pads[p].Y, origins[p].Layer, tech) is var at && at >= 0
                    && bodies.TryResolve(p, nets, out int net, out _))
                    (pins.TryGetValue(copper.NetOfPiece(at), out var had) ? had : pins[copper.NetOfPiece(at)] = []).Add(net);
            // a ground via is there to land on ground, which may be a plane nobody named: only its pad is asked
            var pad = LayoutReadBodies.IsGroundVia(placed[i].View, tech) && origins.FirstOrDefault(o => o.Instance == i) is { CellDir: not null } pin ? LevelOf(pin.Layer, tech) : null;
            for (int k = 0; k < copper.Count; k++)
                if (pins.TryGetValue(copper.NetOfPiece(k), out var on) && pad?.Contains(copper.LayerOfPiece(k)) != false)
                    metals.Add(new(i, copper.LayerOfPiece(k), LevelOf(copper.LayerOfPiece(k), tech), copper, k, on));
        }

        long hairline = Math.Max(1, view.DbuPerMicron);
        var said = new HashSet<(int, int)>();
        for (int a = 0; a < metals.Count; a++)
        {
            var one = metals[a];
            for (int p = 0; p < pieces.Count; p++)
            {
                if (!one.Level.Contains(pieces.LayerOfPiece(p))) continue;
                int net = nets.Existing(pieces.NetOfPiece(p));
                if (net < 0 || one.Nets.Contains(net)) continue;
                if (one.Copper.Shared(one.Piece, pieces, p, hairline) is { } where && said.Add((one.Instance, net))) Say(one, [net], p, where);
            }
            for (int b = a + 1; b < metals.Count; b++)
            {
                var other = metals[b];
                if (other.Instance == one.Instance || !one.Level.Contains(other.Layer) || one.Nets.Overlaps(other.Nets)) continue;
                if (one.Copper.Shared(one.Piece, other.Copper, other.Piece, hairline) is { } where && said.Add((one.Instance, -1 - other.Instance))) Say(one, other.Nets, -1, where, PathOf(other));
            }
        }

        string PathOf(Metal m) => LayoutDesignFlatten.PathOf(view.Instances[m.Instance], m.Instance);

        void Say(Metal one, HashSet<int> theirs, int piece, (long X, long Y) where, string? part = null)
        {
            string path = PathOf(one);
            string other = part ?? padGeometry.Where(g => g.Device < devices.Count && devices[g.Device].Path != path && devices[g.Device].Terminals[g.Terminal].NetIndex is var on && theirs.Contains(on))
                                              .OrderBy(g => g.Piece == piece ? 0 : 1).Select(g => $"{devices[g.Device].Path} pin {devices[g.Device].Terminals[g.Terminal].Name}").FirstOrDefault()
                                ?? (pieces.NameOfNet(pieces.NetOfPiece(piece)) is { Length: > 0 } name ? $"net {name}" : "another net");
            notes.Add(LvsDiagnostics.PartCopperShort(path, other, one.Layer, naming.NameOfLayer(one.Layer), naming.Format.Point(where.X, where.Y), where.X, where.Y, one.Nets, theirs));
        }
    }

    /// <summary>Whether the two nets a finding of <see cref="Report"/> names are one in the schematic: a capacitor's land laid on its line part-way
    /// along, which the comparison already reports as an open. The artwork joins what is meant to be joined, so it is no short.</summary>
    public static bool Meant(Diagnostic note, IReadOnlyList<LvsOpen> opens)
    {
        int[] Nets(string of) => [.. $"{note.Arguments[of]}".Split(',').Select(int.Parse)];
        return note.Id == "lvs.part.copper-short" && opens.Any(o => Nets("own").Intersect(o.LayoutNets).Any() && Nets("theirs").Intersect(o.LayoutNets).Any());
    }

    private static HashSet<LayerKey> LevelOf(LayerKey layer, Technology tech) => [.. Em.EmPinConductor.Of(tech, layer)?.DrawingLayers ?? [layer], layer];
}

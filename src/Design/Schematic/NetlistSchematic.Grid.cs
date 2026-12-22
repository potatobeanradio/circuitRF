// The grid arrangement: a drawing laid out as rows of parts a caller names, left to right, the first row on top. A
// placed cell states its rows (plugins.md §6.3 `arrange`: the main path above the peaking one, the RF from left to
// right); a block that states none is the row from its first port to its second. Everything a row does not name hangs
// from the net it is on: straight down from the line, straight down or up from a symbol's bottom or top pin. What
// neither the rows nor a hanger holds (a part closing a loop) is left for the automatic rows below, as before.

namespace CircuitRF.Design.Schematic;

public static partial class NetlistSchematic
{
    /// <summary>Between two parts of a row, and between a row's lowest part and the next row's highest.</summary>
    private const double GridGap = 300, GridRowGap = 300;

    /// <summary>Between two parts of one hanging chain, and where a second branch leaves it; from a symbol's pin to what hangs there
    /// (both leave a cell for a wire to come in between).</summary>
    private const double ChainGap = 200, BranchGap = 400, PinDrop = 500;

    /// <summary>Adds a Pin for each of a block's ports, to be placed and wired with its parts: an instance on the port's net in
    /// <paramref name="tb"/>, and the component it is drawn as in <paramref name="parts"/>. Named as one placed by hand is, so Update
    /// Layout gives each its layout pin and port label. Returns the instance names, in port order.</summary>
    internal static List<string> AddPorts(Core.Design.TestBench tb, Dictionary<string, ExactPart> parts, IReadOnlyList<string> ports)
    {
        var taken = tb.Instances.Select(i => i.InstanceName).ToHashSet(StringComparer.Ordinal);
        var (_, dx, dy) = SymbolPortDefs.For(SymbolKind.Pin)[0];
        var names = new List<string>();
        for (int i = 0; i < ports.Count; i++)
        {
            string num = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), at = "PIN" + num;
            while (!taken.Add(at)) at += "_";
            var pin = new EditableComponent { InstanceName = at, Symbol = SymbolKind.Pin };
            pin.Parameters.Add(new EditableParameter { Name = "Num", Expression = num });
            pin.Parameters.Add(new EditableParameter { Name = "Name", Expression = ports[i] });
            parts[at] = new ExactPart(pin, [(dx, dy)]);
            tb.Instances.Add(new Core.Design.Instance(at, "Pin", [ports[i]]));
            names.Add(at);
        }
        return names;
    }

    /// <summary>A cell's schematic from its parts and ports: the way from the first port to the second on one line, the rest hanging from
    /// it, each port a Pin wired to its net. <paramref name="parts"/> are the components as they are, each with a net per pin (<c>0</c>
    /// is ground).</summary>
    public static SchematicEditModel Block(IReadOnlyList<(EditableComponent Part, IReadOnlyList<string> Nets)> parts, IReadOnlyList<string> ports,
                                           IReadOnlyList<IReadOnlyList<string>>? rows = null)
    {
        var tb = new Core.Design.TestBench("block");
        var made = new Dictionary<string, ExactPart>(StringComparer.Ordinal);
        foreach (var (part, nets) in parts)
        {
            (part.X, part.Y, part.Rotation) = (0, 0, SymbolRotation.R0);
            made[part.InstanceName] = new ExactPart(part, [.. Enumerable.Range(0, nets.Count).Select(k => { var (x, y) = part.GetPortWorldCoord(k); return ((float)x, (float)y); })]);
            tb.Instances.Add(new Core.Design.Instance(part.InstanceName, "Element", nets));
        }
        var pins = AddPorts(tb, made, ports);
        var pinOf = ports.Zip(pins).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
        var drawn = Build(new Core.Design.Library("block"), tb, null, exact: new ExactPlacement
        {
            AutoRoute = true, Parts = made, PathEnds = [.. pins.Take(2)], QuietNets = ports.ToHashSet(StringComparer.Ordinal),
            Rows = rows is null ? [] : [.. rows.Select(r => (IReadOnlyList<string>)[.. r.Select(n => pinOf.GetValueOrDefault(n, n))])],
        });
        return drawn.Schematic ?? throw new InvalidOperationException(string.Join(" ", drawn.Refusals));
    }

    /// <summary>The one row a block with no stated arrangement is drawn on: its first port, the shortest way through the parts to
    /// its second, and that port; the first port alone when there is no way through.</summary>
    private static IReadOnlyList<IReadOnlyList<string>> PathRow(List<Item> items, IReadOnlyList<string> pins)
    {
        var ends = pins.Select(n => items.FirstOrDefault(i => i.Comp.InstanceName == n)).OfType<Item>().Take(2).ToList();
        if (ends.Count == 0) return [];
        if (ends.Count == 1) return [[ends[0].Comp.InstanceName]];
        var bridges = items.Where(i => i.SignalNets.Count() >= 2).ToList();
        var path = Bfs(bridges, ends[0].SignalNets.First(), ends[1].SignalNets.First());
        return [[ends[0].Comp.InstanceName, .. (path ?? []).Select(s => s.Item.Comp.InstanceName), ends[1].Comp.InstanceName]];
    }

    /// <summary>Places the rows and what hangs from them, and puts each placed item in <paramref name="order"/> for the router.</summary>
    private static void PlaceGrid(List<Item> withPins, IReadOnlyList<IReadOnlyList<string>> names, List<Item> order,
                                  IReadOnlySet<string>? topNets = null, string? startNet = null, string? endNet = null)
    {
        var byName = withPins.Where(i => !i.Placed).GroupBy(i => i.Comp.InstanceName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var used = new HashSet<Item>(ReferenceEqualityComparer.Instance);
        var rows = names.Select(r => r.Select(n => n.Length > 0 && byName.TryGetValue(n, out var it) && used.Add(it) ? it : null).ToList()).ToList();
        rows.RemoveAll(r => r.All(i => i is null));
        if (rows.Count == 0) return;
        int cols = rows.Max(r => r.Count);

        // The row a net runs on — where it joins two of a row's parts, else where it first appears — so a part between two rows
        // hangs from the upper one.
        var rowOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int r = 0; r < rows.Count; r++)
            foreach (string n in rows[r].OfType<Item>().SelectMany(i => i.SignalNets).GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key)) rowOf.TryAdd(n, r);
        for (int r = 0; r < rows.Count; r++)
            foreach (var it in rows[r].OfType<Item>())
                foreach (string n in it.SignalNets) rowOf.TryAdd(n, r);

        var parts = new List<Item>[rows.Count];          // each row's parts and what hangs from them
        var line = new double[rows.Count];               // the level the row's wire runs at
        var cursor = new double[rows.Count];             // how far right the row has got
        var last = new Item?[rows.Count];
        var lastOut = new int[rows.Count];
        for (int r = 0; r < rows.Count; r++) parts[r] = [];

        // The pins a row's wire enters and leaves a part by: the net it shares with its neighbour, else the side it is drawn on.
        (int In, int Out) Through(int r, int c)
        {
            var it = rows[r][c]!;
            var before = rows[r].Take(c).LastOrDefault(i => i is not null);
            var after = rows[r].Skip(c + 1).FirstOrDefault(i => i is not null);
            int Shared(Item? o, int not) => o is null ? -1 : Enumerable.Range(0, it.Nets.Length).Where(k => k != not && it.Nets[k] != Ground && o.Nets.Contains(it.Nets[k])).DefaultIfEmpty(-1).First();
            int a = Shared(before, -1), b = Shared(after, a);
            if (a < 0 && before is null && startNet is not null) a = Array.IndexOf(it.Nets, startNet);
            if (b < 0 && after is null && endNet is not null) b = Array.IndexOf(it.Nets, endNet);
            if (it.Local.Length == 2) { if (a < 0 && b >= 0) a = 1 - b; else if (b < 0) { if (a < 0) a = 0; b = 1 - a; } }
            return (a, b);
        }

        // Down (or up) from a point on a net: every part hanging there, side by side, each with what hangs from it in turn.
        double Hang(string net, double x, double y, bool up, int r, double left, Func<Item, bool>? which = null, double under = double.NegativeInfinity)
        {
            double right = x;
            bool first = true;
            while (withPins.FirstOrDefault(i => CanHang(i, net, r) && which?.Invoke(i) != false) is { } it)
            {
                used.Add(it);
                int top = Array.IndexOf(it.Nets, net), other = it.Local.Length == 2 ? 1 - top : -1;
                if (up) { if (other >= 0) Orient(it, other, top, horizontal: false); else TurnPin(it, 0, 1); }
                else if (other >= 0) Orient(it, top, other, horizontal: false);
                else TurnPin(it, 0, -1);
                // wired along the chain, whichever way its leads are drawn
                it.Lead.Clear();
                if (other >= 0 && Outward(it, top).Y == 0) { it.Lead[top] = (0, up ? 1 : -1); it.Lead[other] = (0, up ? -1 : 1); }
                var (ox, oy) = it.Offset(top);
                double at = first ? x : Snap(Math.Max(right, left) + 2 * P + ox - it.Full.MinX);
                if (first && at - ox + it.Full.MinX < left) at = Snap(left + ox - it.Full.MinX + P / 2);
                (it.Comp.X, it.Comp.Y) = (Snap(at - ox), Snap(y - oy));
                // its text below the text of what it hangs from
                if (!up && it.Comp.Y + it.Full.MinY < under) it.Comp.Y = Math.Ceiling((under - it.Full.MinY) / P) * P;
                it.Placed = true;
                parts[r].Add(it);
                right = Math.Max(right, it.Comp.X + it.Full.MaxX);
                if (other >= 0 && it.Nets[other] != Ground && !rowOf.ContainsKey(it.Nets[other]))
                {
                    var (px, py) = it.Pin(other);
                    string next = it.Nets[other];
                    bool supply = topNets?.Contains(next) == true;   // a supply ends the chain at its Pin
                    double gap = withPins.Count(i => CanHang(i, next, r)) > 1 || supply ? BranchGap : ChainGap;
                    right = Math.Max(right, Hang(next, px, py + (up ? -gap : gap), up, r, double.NegativeInfinity, supply ? i => i.Local.Length == 1 : null, it.Comp.Y + it.Full.MaxY));
                }
                first = false;
            }
            return right;
        }
        // One or two pins, on this net, and its other end on ground, on nothing a row holds, or on a row below this one.
        bool CanHang(Item i, string net, int r)
        {
            if (i.Placed || used.Contains(i) || i.Local.Length is not (1 or 2)) return false;
            int k = Array.IndexOf(i.Nets, net);
            if (k < 0) return false;
            if (i.Local.Length == 1) return true;
            string o = i.Nets[1 - k];
            return o != net && (o == Ground || !rowOf.TryGetValue(o, out int at) || at > r);
        }
        // Whether a branch off a net leads to a supply, straight through: it is drawn upwards.
        bool ToSupply(Item i, string net)
        {
            for (int guard = 0; topNets is { Count: > 0 } && guard < 20; guard++)
            {
                if (topNets.Contains(net)) return true;
                if (i.Local.Length != 2) return false;
                string o = i.Nets[1 - Math.Max(0, Array.IndexOf(i.Nets, net))];
                if (o == Ground) return false;
                if (topNets.Contains(o)) return true;
                var on = withPins.Where(j => !ReferenceEquals(j, i) && j.Nets.Contains(o)).ToList();
                if (on.Count != 1) return false;
                (i, net) = (on[0], o);
            }
            return false;
        }
        bool Hangs(string net, int r) => net != Ground && withPins.Any(i => CanHang(i, net, r));

        var columnX = new double[cols];
        for (int c = 0; c < cols; c++)
        {
            var here = Enumerable.Range(0, rows.Count).Where(r => c < rows[r].Count && rows[r][c] is not null).ToList();
            var through = new Dictionary<int, (int In, int Out)>();
            double centre = c == 0 ? 0 : columnX[c - 1];
            foreach (int r in here)
            {
                var it = rows[r][c]!;
                bool begins = last[r] is null;
                var (a, b) = through[r] = Through(r, c);
                it.Lead.Clear();
                if (it.Comp.CellRef is { Length: > 0 }) { it.Comp.Rotation = SymbolRotation.R0; BoxOf(it); }
                else if (it.Local.Length == 1 && begins && rows[r].Count(i => i is not null) == 1) TurnPin(it, 0, 1);   // alone: what is on it hangs below
                else if (it.Local.Length == 1) TurnPin(it, begins ? 1 : -1, 0);
                else if (a >= 0 && b >= 0) Orient(it, a, b, horizontal: true);
                else { it.Comp.Rotation = SymbolRotation.R0; BoxOf(it); }

                // a row's wire leaves and enters sideways, whichever way the lead itself is drawn
                if (a >= 0 && it.Offset(a).X - it.Box.MinX <= P) it.Lead[a] = (-1, 0);
                if (b >= 0 && it.Box.MaxX - it.Offset(b).X <= P) it.Lead[b] = (1, 0);
                LabelsClearOfBottomPins(it);

                // What feeds a row's first part hangs to its left, from each net its left side is on.
                if (begins)
                {
                    double x = 0, to = double.NegativeInfinity;
                    foreach (int k in Enumerable.Range(0, it.Nets.Length).Where(k => (k == a || Outward(it, k).X < 0) && Hangs(it.Nets[k], r)).ToList())
                    {
                        to = Hang(it.Nets[k], x, line[r] + HangerDrop, false, r, double.NegativeInfinity);
                        x = Snap(to + 4 * P);
                    }
                    cursor[r] = double.IsNegativeInfinity(to) ? (c == 0 ? 0 : columnX[c - 1]) : to;
                }
                centre = Math.Max(centre, Snap(cursor[r] + GridGap - it.Full.MinX));
            }
            columnX[c] = centre;
            foreach (int r in here)
            {
                var it = rows[r][c]!;
                var (a, b) = through[r];
                double level = last[r] is { } prev && lastOut[r] >= 0 && a >= 0 ? prev.Pin(lastOut[r]).Y - it.Offset(a).Y : line[r] - (b >= 0 ? it.Offset(b).Y : a >= 0 ? it.Offset(a).Y : 0);
                (it.Comp.X, it.Comp.Y) = (centre, Snap(level));
                it.Placed = true;
                parts[r].Add(it);
                if (it.Local.Length == 1 && a < 0 && b < 0) { cursor[r] = Hang(it.Nets[0], it.Pin(0).X, it.Pin(0).Y + ChainGap, false, r, double.NegativeInfinity); (last[r], lastOut[r]) = (it, -1); continue; }
                double right = it.Comp.X + it.Full.MaxX, leftmost = double.NegativeInfinity;
                // from its bottom and top pins, left to right, each clear of the last
                foreach (bool up in new[] { false, true })
                {
                    double edge = double.NegativeInfinity;
                    foreach (int k in Enumerable.Range(0, it.Local.Length).Where(k => k != a && k != b && Outward(it, k) is var (ux, uy) && ux == 0 && (up ? uy < 0 : uy > 0))
                                                .OrderBy(k => it.Pin(k).X).ToList())
                    {
                        if (!Hangs(it.Nets[k], r)) continue;
                        var (px, py) = it.Pin(k);
                        double from = up ? py - PinDrop : py + PinDrop;
                        edge = Hang(it.Nets[k], px, from, up, r, double.IsNegativeInfinity(edge) ? edge : edge + 2 * P, null, it.Comp.Y + it.Full.MaxY);
                    }
                    leftmost = Math.Max(leftmost, edge);
                }
                right = Math.Max(right, leftmost);
                if (b >= 0 && Hangs(it.Nets[b], r))
                {
                    double x = Snap(Math.Max(it.Pin(b).X, right) + 4 * P), y = it.Pin(b).Y;
                    double above = Hang(it.Nets[b], x, y - HangerDrop, true, r, double.NegativeInfinity, i => ToSupply(i, it.Nets[b]));
                    double below = Hang(it.Nets[b], x, y + HangerDrop, false, r, double.NegativeInfinity);
                    right = Math.Max(right, Math.Max(above, below));
                }
                cursor[r] = right;
                (last[r], lastOut[r]) = (it, b);
            }
        }

        // The rows one under another, each clear of the one above.
        double floor = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            double top = parts[r].Min(i => i.Comp.Y + i.Full.MinY - (i.Nets.Contains(Ground) ? P : 0));
            double shift = r == 0 ? 0 : Snap(floor + GridRowGap - top);
            foreach (var it in parts[r]) it.Comp.Y += shift;
            floor = parts[r].Max(i => i.Comp.Y + i.Full.MaxY + (i.Nets.Contains(Ground) ? 2 * P : 0));
            order.AddRange(rows[r].OfType<Item>());
        }
        // The outermost first: the net's wire then runs straight out to it, and the parts between hang from that wire.
        double first = order.Count > 0 ? order.Min(i => i.Comp.X) : 0;
        foreach (var row in parts) order.AddRange(row.Where(i => !order.Contains(i)).OrderBy(i => i.Comp.X < first ? i.Comp.X : -i.Comp.X).ToList());
    }

    /// <summary>A part drawn flat with a pin or a ground under it has its labels moved right of the last of them: under the glyph is
    /// where their wires run.</summary>
    private static void LabelsClearOfBottomPins(Item it)
    {
        if (it.Comp.LabelOffsets.Count > 0) return;
        double right = double.NegativeInfinity;
        for (int k = 0; k < it.Local.Length; k++)
            if (!it.Lead.ContainsKey(k) && Outward(it, k) is (0, > 0)) right = Math.Max(right, it.Offset(k).X);
        if (double.IsNegativeInfinity(right)) return;
        it.Comp.LabelOffsets.Add((right + P - SchematicComponent.LabelBaseXFor(it.Comp.Symbol), 0));
        var full = Measure(it).Full;
        it.Full = (Math.Min(full.Item1, it.Box.MinX), Math.Min(full.Item2, it.Box.MinY), Math.Max(full.Item3, it.Box.MaxX), Math.Max(full.Item4, it.Box.MaxY));
    }

    /// <summary>A one-pin part turned so its pin points (<paramref name="ux"/>, <paramref name="uy"/>), y down.</summary>
    private static void TurnPin(Item it, int ux, int uy)
    {
        SymbolRotation best = SymbolRotation.R0;
        double most = double.NegativeInfinity;
        foreach (var rot in new[] { SymbolRotation.R0, SymbolRotation.R90, SymbolRotation.R270, SymbolRotation.R180 })
        {
            it.Comp.Rotation = rot;
            BoxOf(it);
            var (x, y) = it.Offset(0);
            double score = (x - (it.Box.MinX + it.Box.MaxX) / 2) * ux + (y - (it.Box.MinY + it.Box.MaxY) / 2) * uy;
            if (score > most + 1e-9) (most, best) = (score, rot);
        }
        it.Comp.Rotation = best;
        BoxOf(it);
    }
}

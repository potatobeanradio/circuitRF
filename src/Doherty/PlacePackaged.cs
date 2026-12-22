using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace CircuitRF.Doherty;

/// <summary>The package as the <c>package</c> host call gives it: the type, its leads in pin order, its pad pin, each lead's
/// inner end (centre and size, m, package frame) and the height a lead's top stands at.</summary>
public sealed record PackageFrame(string Type, IReadOnlyList<string> Leads, string Pad,
    IReadOnlyDictionary<string, (double X, double Y, double W, double H)> InnerEnds, double LeadTop);

/// <summary>A part's place in the package frame, m: the die plan's bars (<c>main die</c>, <c>main Cshunt</c>, <c>main Cmatch</c>, …).</summary>
public sealed record PartRect(string Name, double X, double Y, double W, double H);

/// <summary>What packaged Place writes (§8.10, §9.1): the phase-4 output design's in-package parts, the level-1 dies, the
/// package, its wire arrays and a short board line on each lead, as DOH-7's product was drawn by hand.</summary>
public sealed record PackagedSpec
{
    public required PlaceSpec Place { get; init; }
    public required PackageFrame Package { get; init; }
    /// <summary>The die plan's bars, as the room check takes them.</summary>
    public required IReadOnlyList<PartRect> Parts { get; init; }
    /// <summary>Wire count and diameter (m) of each array the network names: <c>main series</c>, <c>main shunt</c>, …</summary>
    public required IReadOnlyDictionary<string, (int Count, double Diameter)> Wires { get; init; }
    /// <summary>The die technology, as a layout two folders down names it. Assumed: the shipped GaAs technology's layers
    /// (pads on layer 1, back metal 9, die edge 20).</summary>
    public string DieTechRef { get; init; } = "../../tech/mmic-gaas.ctech";
    public double DieTop { get; init; } = 0.1e-3;
    public double CapTop { get; init; } = 0.15e-3;
    public double Loop { get; init; } = 0.3e-3;
    /// <summary>Make physical's loop heights by array ("main series", "peaking shunt", …), m; an array not named here
    /// takes <see cref="Loop"/>.</summary>
    public IReadOnlyDictionary<string, double> Loops { get; init; } = new Dictionary<string, double>();
    /// <summary>The decoupling part's side, m (assumed 1 mm).</summary>
    public double DecapSize { get; init; } = 1e-3;
    /// <summary>The board line on each RF lead (assumed 44 × 100 mil, 50 Ω on the 20 mil board) and on each video lead.</summary>
    public string RfLine { get; init; } = "W=44 mil L=100 mil";
    public string VideoLine { get; init; } = "W=20 mil L=200 mil";
}

/// <summary>
/// Packaged Place: the cells of a two-device design inside one package — a die cell per device (one die of its dies, D-9),
/// a capacitor cell for each Cshunt and Cmatch and one for the decoupling part, each with its layout in the die technology,
/// and the product cell drawing the package, the dies and capacitors inside it and every wire array between them, with a
/// board line on each lead to the product's pins. The product asks circuitRF (<c>derive</c>) to make its layout with the
/// parts placed in the package's frame, carry the wires onto it and make its 3D view: none of that placement is here.
/// </summary>
public static class PackagedPlacement
{
    private static string N(double v) => Placement.N(v);
    private static long Nm(double m) => (long)Math.Round(m * 1e9);
    private const double Gap = 0.2e-3, PadIn = 0.1e-3, FootIn = 0.05e-3, PadDepth = 0.16e-3, CapInset = 0.05e-3;

    public static IReadOnlyList<PlacedCell> Cells(PackagedSpec s) => Build(s, probe: false).Cells;

    /// <summary>The product's S-parameter bench (DOH-13): the product with its dies taken out, a 50 Ω port on each product
    /// pin and on each die's gate and drain pad, the video pins on a choke; <c>analysis SP1</c> over
    /// <paramref name="f0"/>..<paramref name="f1"/>. The port numbers come back in <see cref="PackagedPorts"/>, so
    /// <see cref="PackagedPaths.FromS"/> can reduce the answer to each device's gate path and drain path.</summary>
    public static (string Cnl, PackagedPorts Ports) PathBench(PackagedSpec s, double f0, double f1, int points)
    {
        var (_, prodCnl, pins) = Build(s, probe: true);
        string prod = s.Place.Name + "_pkg";
        var b = new StringBuilder($"; {prod}_paths: the product's S-parameters with its dies taken out, written by the Doherty Designer\n");
        b.Append(prodCnl);
        var ports = new Dictionary<string, int>();
        foreach (string pin in pins)
        {
            if (pin.StartsWith("VID", StringComparison.Ordinal)) { b.AppendLine($"L:L{pin} {pin.ToLowerInvariant()} 0 L=1e-5"); continue; }
            ports[pin] = ports.Count + 1;
            b.AppendLine($"Port:P{ports[pin]} {pin.ToLowerInvariant()} 0 Num={ports[pin]} Z=50 Ohm");
        }
        b.AppendLine($"{prod}:XP {string.Join(" ", pins.Select(x => x.ToLowerInvariant()))}");
        b.AppendLine($"analysis SP1 type=sparam start={N(f0)} stop={N(f1)} npts={points}");
        int P(string pin) => ports[pin] - 1;
        int[] Pads(string pre) => [.. ports.Keys.Where(k => k.StartsWith(pre, StringComparison.Ordinal)).Select(P)];
        return (b.ToString(), new PackagedPorts([P("IN_M"), P("IN_P")], [P("OUT_M"), P("OUT_P")],
            [Pads("GPAD_M"), Pads("GPAD_P")], [Pads("DPAD_M"), Pads("DPAD_P")], ports.Count));
    }

    private static (IReadOnlyList<PlacedCell> Cells, string ProductCnl, List<string> Pins) Build(PackagedSpec s, bool probe)
    {
        var ps = s.Place;
        var p = ps.Problem;
        if (p.Devices.Count != 2) throw new ArgumentException("Packaged Place writes a two-device design.");
        if (ps.Output is not { } od) throw new ArgumentException("Packaged Place needs the output network design.");
        var devs = p.Devices.Select(d => d as Level1Device ?? throw new ArgumentException("Place writes level-1 devices; choose a level under Model and Level 2 first.")).ToArray();
        string nm = ps.Name, prod = nm + "_pkg";
        var pk = s.Package;
        var cells = new List<PlacedCell>();
        var body = new StringBuilder();
        var defs = new StringBuilder();
        var place = new List<string>();
        var arrays = new JsonArray();
        var pairs = new List<(string A, string B)>();
        var pins = new List<string>();
        string Net(string lead, bool inner) => lead.ToLowerInvariant() + (inner ? "i" : "");

        string[] tag = ["main", "peak"], path = ["main", "peaking"], drains = ["D1", "D2"];
        for (int k = 0; k < 2; k++)
        {
            var o = k == 0 ? od.Main : od.Peaking;
            string t = tag[k], T = t == "main" ? "M" : "P", drain = drains[k];
            if (!pk.InnerEnds.TryGetValue(drain, out var de)) throw new ArgumentException($"{pk.Type} has no {drain} lead.");
            string gate = Nearest(pk, 'G', de.X) ?? throw new ArgumentException($"{pk.Type} has no gate lead.");
            string? video = Nearest(pk, 'V', de.X);
            var ge = pk.InnerEnds[gate];
            double sign = Math.Sign(de.Y) is 0 ? 1 : Math.Sign(de.Y);
            double loop = s.Loop;
            PartRect Bar(string what) => s.Parts.FirstOrDefault(r => r.Name == $"{path[k]} {what}")
                ?? throw new ArgumentException($"The die plan has no {path[k]} {what}.");

            // the die cell: one die of the device's dies, gate pad toward the gate lead, drain pad toward the drain lead
            int dies = Placement.Dies(ps, k);
            var bar = Bar("die");
            double dw = (bar.W - (dies - 1) * Gap) / dies;
            string dieCell = $"{nm}_die_{t}";
            // the output design's Cds is the die's own: in the product it sits on the die (the bare amplifier's output
            // block carries it instead)
            var dk = devs[k].PerMm.Cds > 0 || o.Cds <= 0 ? devs[k] : devs[k] with { PerMm = devs[k].PerMm with { Cds = o.Cds / devs[k].WidthMm } };
            var (db, dv) = Placement.Device(dieCell, "G D", dk, dies, ps.Soft, p.Centre, supply: false);
            var die = Placement.End(db, dieCell, "die", dv) with { Files = new Dictionary<string, string> { [dieCell + ".clay"] = DieClay(s, dw, bar.H) } };
            cells.Add(die);
            defs.Append(die.Cnl);
            var dieX = new double[dies];
            for (int j = 0; j < dies; j++)
            {
                dieX[j] = bar.X - bar.W / 2 + (j + 0.5) * dw + j * Gap;
                string u = $"X{T}{j + 1}";
                // each die its own gate and drain net: two dies' pads are two pieces of metal, joined only through their wires
                string sfx = dies > 1 ? (j + 1).ToString(CultureInfo.InvariantCulture) : "";
                if (probe)
                {
                    // the S-parameter bench: the die's pads are the product's pins
                    body.AppendLine($"  R:RGP{T}{j + 1} g{t}{sfx} GPAD_{T}{j + 1} R=1e-6");
                    body.AppendLine($"  R:RDP{T}{j + 1} d{t}{sfx} DPAD_{T}{j + 1} R=1e-6");
                    pins.AddRange([$"GPAD_{T}{j + 1}", $"DPAD_{T}{j + 1}"]);
                }
                // the die's ideal harmonic short follows the frequency (F), as in the bare amplifier: left at the centre it
                // shorts the drain a few percent off it
                else body.AppendLine($"  {dieCell}:{u} g{t}{sfx} d{t}{sfx} F=F");
                place.Add(Pose(u, dieX[j], bar.Y, sign > 0 ? 0 : 180));
            }
            // the feet stand 50 µm in from the die's edge: a wedge runs back from its foot, 2·d, and stays on the pad
            double padG = bar.Y - sign * (bar.H / 2 - FootIn), padD = bar.Y + sign * (bar.H / 2 - FootIn);

            void Array(string name, string from, string to, int count, double dia, Func<int, int, (double X0, double Y0, double Z0, double X1, double Y1, double Z1)> foot, int n)
            {
                var wires = new JsonArray();
                for (int i = 0; i < n; i++)
                {
                    var (x0, y0, z0, x1, y1, z1) = foot(i, n);
                    double zt = Math.Max(z0, z1) + loop, dy = y1 - y0, dx = x1 - x0;
                    wires.Add(new JsonObject
                    {
                        ["DiameterNm"] = Nm(dia), ["Material"] = "Gold",
                        ["Points"] = new JsonArray(Pt(x0, y0, z0), Pt(x0 + dx / 4, y0 + dy / 4, zt), Pt(x0 + 3 * dx / 4, y0 + 3 * dy / 4, zt), Pt(x1, y1, z1)),
                    });
                }
                arrays.Add(new JsonObject { ["Name"] = name, ["Wires"] = wires });
                pairs.Add((from, to));
            }
            // one array per die (a terminal is one connection, and two dies' pads are two pieces of metal), its wires across the
            // die's pad; shunt wires half a pitch over, as Make physical draws them
            void PerDie(string name, string from, string to, int count, double dia, double y0, double z0, double y1, double z1, double half)
            {
                for (int j = 0; j < dies; j++)
                {
                    int nj = Math.Max(1, count / dies + (j < count % dies ? 1 : 0));
                    double xj = dieX[j];
                    Array(dies > 1 ? $"{name}{j + 1}" : name, dies > 1 ? $"{from}{j + 1}" : from, to, count, dia, (i, n) =>
                    {
                        double x = xj - dw / 2 + (i + 0.5 + (i < n - 1 ? half : 0)) * dw / n;
                        return (x, y0, z0, x, y1, z1);
                    }, nj);
                }
            }
            (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Straight(double x, double y0, double z0, double y1, double z1) => (x, y0, z0, x, y1, z1);
            loop = s.Loop;
            double LoopOf(string array) => s.Loops.TryGetValue($"{path[k]} {array}", out var h) && h > 0 ? h : s.Loop;
            var (sc, sd) = Wire(s, $"{path[k]} series");
            var (hc, hd) = Wire(s, $"{path[k]} shunt");

            PerDie($"G{T}", $"g{t}", Net(gate, true), sc, sd, padG, s.DieTop, ge.Y, pk.LeadTop, 0);
            if (o.HasCmatch)
            {
                var cm = Bar("Cmatch");
                string cmCell = $"{nm}_cm_{t}";
                cells.Add(Cap(s, cmCell, cm, $"  C:C1 T 0 C=Cmatch", new() { ["Cmatch"] = N(o.Cmatch) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {cmCell}:CM{T} cm{t}");
                place.Add(Pose($"CM{T}", cm.X, cm.Y, 0));
                loop = LoopOf("series");
                PerDie($"S{T}", $"d{t}", $"cm{t}", sc, sd, padD, s.DieTop, cm.Y, s.CapTop, 0);
                Array($"K{T}", $"cm{t}", Net(drain, true), sc, sd, (i, n) => Straight(cm.X - cm.W / 2 + (i + 0.5) * cm.W / n, cm.Y, s.CapTop, de.Y, pk.LeadTop), sc);
            }
            else { loop = LoopOf("series"); PerDie($"S{T}", $"d{t}", Net(drain, true), sc, sd, padD, s.DieTop, de.Y, pk.LeadTop, 0); }
            loop = s.Loop;

            if (o.HasShunt)
            {
                var cs = Bar("Cshunt");
                string csCell = $"{nm}_csh_{t}";
                cells.Add(Cap(s, csCell, cs, "  C:C1 T 0 C=Csh", new() { ["Csh"] = N(o.Cshunt) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {csCell}:CS{T} cs{t}");
                place.Add(Pose($"CS{T}", cs.X, cs.Y, 0));
                loop = LoopOf("shunt");
                PerDie($"H{T}", $"d{t}", $"cs{t}", hc, hd, padD, s.DieTop, cs.Y, s.CapTop, 0.5);
                loop = s.Loop;

                if (o.Decoupling.On)
                {
                    // the decoupling part beside Cshunt, toward the package's end; wires along x to it, then to the video lead
                    double outward = Math.Sign(cs.X) is 0 ? -1 : Math.Sign(cs.X);
                    double dx = cs.X + outward * (cs.W / 2 + Gap + s.DecapSize / 2), dy = cs.Y;
                    var decRect = new PartRect("decap", dx, dy, s.DecapSize, s.DecapSize);
                    string decCell = $"{nm}_dec_{t}";
                    cells.Add(Cap(s, decCell, decRect, "  R:RS T n1 R=max(Rdec,1e-6)\n  C:C1 n1 0 C=Cdec",
                        new() { ["Rdec"] = N(o.Decoupling.TotalR), ["Cdec"] = N(o.Decoupling.C) }));
                    defs.Append(cells[^1].Cnl);
                    body.AppendLine($"  {decCell}:DC{T} dc{t}");
                    place.Add(Pose($"DC{T}", dx, dy, 0));
                    int nc = Math.Max(2, hc / 2);
                    double span = Math.Min(cs.H, s.DecapSize) - 2 * CapInset - 0.1e-3, xs = cs.X + outward * (cs.W / 2 - 0.25e-3);
                    Array($"C{T}", $"cs{t}", $"dc{t}", nc, hd, (i, n) =>
                    {
                        double y = dy - span / 2 + (i + 0.5) * span / n;
                        return (xs, y, s.CapTop, dx, y, s.CapTop);
                    }, nc);
                    if (video is not null)
                    {
                        var ve = pk.InnerEnds[video];
                        double yv = Math.Clamp(dy, ve.Y - ve.H / 2 + 0.3e-3, ve.Y + ve.H / 2 - 0.3e-3);
                        Array($"V{T}", $"dc{t}", Net(video, true), 2, hd, (i, n) =>
                            (dx, dy + (i - 0.5) * 0.3e-3, s.CapTop, ve.X, yv + (i - 0.5) * 0.3e-3, pk.LeadTop), 2);
                    }
                }
            }

            // the board: a line on each lead to the product's pins
            body.AppendLine($"  MLIN:TLG{T} {Net(gate, false)} IN_{T} {s.RfLine}");
            body.AppendLine($"  MLIN:TLD{T} {Net(drain, false)} OUT_{T} {s.RfLine}");
            pins.AddRange([$"IN_{T}", $"OUT_{T}"]);
            if (video is not null && o.HasShunt && o.Decoupling.On)
            {
                body.AppendLine($"  MLIN:TLV{T} {Net(video, false)} VID_{T} {s.VideoLine}");
                pins.Add($"VID_{T}");
            }
        }

        // the package: outer pins, its pad on ground, the inner pins, the inner pad
        string outer = string.Join(" ", pk.Leads.Select(l => Net(l, false))), inner = string.Join(" ", pk.Leads.Select(l => Net(l, true)));
        body.Insert(0, $"  Package:PKG1 {outer} 0 {inner} {pk.Pad.ToLowerInvariant()}i Package={pk.Type}\n");

        var design = new JsonObject
        {
            ["FormatVersion"] = 1, ["GroundPlaneEnabled"] = true, ["IncludeCapacitance"] = true, ["OvermoldEr"] = 1,
            ["ReadoutFrequencyGHz"] = Math.Round(p.Centre / 1e9, 3), ["OperatingTempC"] = 125, ["Arrays"] = arrays,
        };
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(design.ToJsonString())).TrimEnd('=');
        body.AppendLine($"  wBond:W1 {string.Join(" ", pairs.Select(q => $"{q.A} {q.B}"))} Design={payload}");

        var cnl = new StringBuilder();
        cnl.Append(defs);
        pins.Sort((a, b) => Order(a).CompareTo(Order(b)));
        cnl.AppendLine($"define {prod} ({string.Join(" ", pins)})");
        cnl.AppendLine("  parameters F=" + N(p.Centre));
        cnl.Append(body);
        cnl.AppendLine($"end {prod}");
        var derive = new JsonObject
        {
            ["place"] = new JsonArray([.. place.Select(x => (JsonNode)x)]), ["wiresIn"] = "PKG1", ["view3d"] = true,
        };
        if (probe) return (cells, cnl.ToString(), pins);
        cells.Add(new PlacedCell(prod, "product", cnl.ToString(), new Dictionary<string, string>()) { Derive = derive.ToJsonString() });
        cells.AddRange(Wired(ps, prod, cnl.ToString(), pins));
        return (cells, cnl.ToString(), pins);

        static int Order(string pin) => pin.StartsWith("IN") ? 0 : pin.StartsWith("OUT") ? 1 : pin.StartsWith("VID") ? 2 : 3;
        static JsonArray Pt(double x, double y, double z) => new(Nm(x), Nm(y), Nm(z));
    }

    /// <summary>The packaged product inside the amplifier (DOH-12c): each input block and bias block to the product's gate
    /// pin, the rest of each output path (its lines) from the product's drain pin to the combiner, the drain supply through a
    /// choke onto the video lead (onto the drain pin when the path has none), and the drive-up bench around it. The
    /// unpackaged amplifier stays as it is beside it.</summary>
    private static IEnumerable<PlacedCell> Wired(PlaceSpec ps, string prod, string prodCnl, List<string> pins)
    {
        string nm = ps.Name, amp = nm + "_pkgamp";
        var lines = new[] { Placement.LinesBlock(ps, 0, $"{nm}_lines_main"), Placement.LinesBlock(ps, 1, $"{nm}_lines_peak") };
        foreach (var l in lines) yield return l;
        var blocks = Placement.Cells(ps with { Goals = null }).Where(c => c.Role == "block" && !c.Name.StartsWith($"{nm}_dev_", StringComparison.Ordinal)
            && !c.Name.StartsWith($"{nm}_out_", StringComparison.Ordinal)).ToList();
        var b = new StringBuilder();
        foreach (var c in blocks) b.Append(c.Cnl);
        foreach (var l in lines) b.Append(l.Cnl);
        b.Append(prodCnl);
        string[] tag = ["main", "peak"];
        bool split = ps.Splitter is not null;
        bool two = Placement.TwoRails(ps.Problem);
        b.AppendLine($"define {amp} ({(split ? "RF" : "RFMAIN RFPEAK")} OUT VDD {(two ? "VDDP " : "")}VGMAIN VGPEAK)");
        b.AppendLine("  parameters F=" + N(ps.Problem.Centre));
        var nets = new List<string>();
        foreach (string pin in pins)
        {
            string t = pin.EndsWith("_M", StringComparison.Ordinal) ? "main" : "peak";
            nets.Add(pin.StartsWith("IN", StringComparison.Ordinal) ? "g" + t : pin.StartsWith("OUT", StringComparison.Ordinal) ? "d" + t : "v" + t);
        }
        for (int k = 0; k < 2; k++)
        {
            string t = tag[k], T = t.ToUpperInvariant();
            b.AppendLine($"  {nm}_in_{t}:XI{T} {(split ? "sp" + t : "RF" + T)} a{t}");
            b.AppendLine($"  {nm}_bias:XB{T} a{t} g{t} VG{T}");
            // the drain supply, not on the product's board: a choke onto the video lead, or onto the drain pin
            string feed = nets.Contains("v" + t) ? "v" + t : "d" + t;
            b.AppendLine($"  L:LCH{T} {(two && k > 0 ? "VDDP" : "VDD")} c{t} L=1e-5");
            b.AppendLine($"  R:RCH{T} c{t} {feed} R=1e-3");
            b.AppendLine($"  {nm}_lines_{t}:XL{T} d{t} {(two && k > 0 ? "np" : "node")}");
            if (two && k > 0) b.AppendLine(Placement.RailBlock(ps.Problem, "np", "node"));
        }
        b.AppendLine($"  {prod}:XP {string.Join(" ", nets)} F=F");
        b.AppendLine($"  {nm}_comb:XC node OUT");
        if (split) b.AppendLine($"  {nm}_split:XS RF spmain sppeak");
        b.AppendLine($"end {amp}");
        yield return new PlacedCell(amp, "amplifier", b.ToString(), new Dictionary<string, string>());
        yield return Placement.DriveUpAround(ps, amp, b.ToString(), $"{nm}_pkg_driveup");
    }

    private static (int Count, double Diameter) Wire(PackagedSpec s, string array) =>
        s.Wires.TryGetValue(array, out var w) && w.Count > 0 ? w : (8, 2 * 25.4e-6);

    /// <summary>The lead named <paramref name="kind"/>… whose inner end is nearest <paramref name="x"/>.</summary>
    private static string? Nearest(PackageFrame pk, char kind, double x) =>
        pk.InnerEnds.Where(e => e.Key.Length > 0 && char.ToUpperInvariant(e.Key[0]) == kind)
                    .OrderBy(e => Math.Abs(e.Value.X - x)).Select(e => e.Key).FirstOrDefault();

    private static string Pose(string part, double x, double y, double rot) =>
        string.Create(CultureInfo.InvariantCulture, $"{part}={x * 1e3:0.####}mm,{y * 1e3:0.####}mm,{rot:0}");

    /// <summary>A capacitor die: a one-pin block (T, to its grounded back) and its layout, one pad over the whole top.</summary>
    private static PlacedCell Cap(PackagedSpec s, string name, PartRect r, string body, Dictionary<string, string> v)
    {
        var b = Placement.Block(name, "T", v);
        b.AppendLine(body);
        long hw = Nm(r.W / 2), hh = Nm(r.H / 2), inset = Nm(CapInset);
        string clay = Clay(s, hw, hh, [("T", 0, 0, -hw + inset, -hh + inset, hw - inset, hh - inset, 90)]);
        return Placement.End(b, name, "part", v) with { Files = new Dictionary<string, string> { [name + ".clay"] = clay } };
    }

    /// <summary>A die's layout, centred: gate pad along its −y edge, drain pad along its +y edge, back metal under all.</summary>
    private static string DieClay(PackagedSpec s, double w, double h)
    {
        long hw = Nm(w / 2), hh = Nm(h / 2), pin = Nm(PadIn), depth = Nm(PadDepth) / 2, edge = Nm(0.05e-3);
        return Clay(s, hw, hh,
        [
            ("G", 0, -hh + pin, -hw + edge, -hh + pin - depth, hw - edge, -hh + pin + depth, 270),
            ("D", 0, hh - pin, -hw + edge, hh - pin - depth, hw - edge, hh - pin + depth, 90),
        ]);
    }

    private static string Clay(PackagedSpec s, long hw, long hh, (string Name, long X, long Y, long X1, long Y1, long X2, long Y2, int Out)[] pads)
    {
        // DBU are nm here (1000 per µm): the layout's own units
        static JsonObject L(int layer) => new() { ["Layer"] = layer, ["Datatype"] = 0 };
        static JsonObject Rect(long x1, long y1, long x2, long y2, int layer) =>
            new() { ["$type"] = "Rect", ["X1"] = x1, ["Y1"] = y1, ["X2"] = x2, ["Y2"] = y2, ["Layer"] = L(layer) };
        var shapes = new JsonArray(Rect(-hw, -hh, hw, hh, 20), Rect(-hw, -hh, hw, hh, 9));
        var pinList = new JsonArray();
        foreach (var pd in pads)
        {
            shapes.Add(Rect(pd.X1, pd.Y1, pd.X2, pd.Y2, 1));
            shapes.Add(new JsonObject
            {
                ["$type"] = "Label", ["X"] = pd.X, ["Y"] = pd.Y, ["Text"] = pd.Name, ["Height"] = 20000, ["Rotation"] = "R0",
                ["IsPort"] = true, ["PortDirection"] = "R0", ["Style"] = "Regular", ["Layer"] = L(1),
            });
            pinList.Add(new JsonObject
            {
                ["Name"] = pd.Name, ["X"] = pd.X, ["Y"] = pd.Y, ["WidthDbu"] = pd.X2 - pd.X1, ["OutwardDeg"] = pd.Out, ["Layer"] = L(1),
            });
        }
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Um", ["SnapDbu"] = 1000, ["AngleMode"] = "AnyAngle",
            ["TechRef"] = s.DieTechRef, ["Pins"] = pinList, ["Shapes"] = shapes,
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}

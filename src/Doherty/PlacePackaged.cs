using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace CircuitRF.Doherty;

/// <summary>The package as the <c>package</c> host call gives it: the type, its leads in pin order, its pad pin, each lead's
/// inner end (centre and size, m, package frame) and the height a lead's top stands at.</summary>
/// <param name="Lands">How wide each lead's land on the board is, m: the width its board line is drawn at.</param>
public sealed record PackageFrame(string Type, IReadOnlyList<string> Leads, string Pad,
    IReadOnlyDictionary<string, (double X, double Y, double W, double H)> InnerEnds, double LeadTop, IReadOnlyDictionary<string, double> Lands);

/// <summary>The layers a die is drawn on, each a layer and a datatype: its bond pads, and where the technology has them its back metal, its
/// edge and the opening of its passivation.</summary>
public sealed record DieLayers(int[] Pad, int[]? Back, int[]? Edge, int[]? Opening);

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
    /// <summary>The die technology's layers. The dies and capacitors are both drawn in it.</summary>
    public required DieLayers Layers { get; init; }
    /// <summary>How high a bond pad stands over the flange, m.</summary>
    public double DieTop { get; init; } = 0.1e-3;
    /// <summary>What the product's 3D view is fed by: <c>wave</c> or <c>wall</c> ports at the board's edge.</summary>
    public string PortKind { get; init; } = "wave";

    /// <summary>The package's bias leads, and so their board lines and ports: "bent" beside the drain's, or "straight" out of its ends.</summary>
    public string BiasLeads { get; init; } = "bent";
    public double Loop { get; init; } = 0.3e-3;
    /// <summary>Make physical's loop heights by array ("main series", "peaking shunt", …), m; an array not named here
    /// takes <see cref="Loop"/>.</summary>
    public IReadOnlyDictionary<string, double> Loops { get; init; } = new Dictionary<string, double>();
    /// <summary>The decoupling part's side, m (assumed 1 mm).</summary>
    public double DecapSize { get; init; } = 1e-3;
    /// <summary>How far each lead's board line runs, at its land's width, to the board's edge, m (assumed 100 mil).</summary>
    public double LineLength { get; init; } = 2.54e-3;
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
    private const double Gap = 0.2e-3, DieMargin = 0.1e-3, PadDepth = 0.2e-3, FootIn = 0.04e-3, CapInset = 0.05e-3, Landing = 0.4e-3, OpeningIn = 5e-6;

    /// <summary>Where the wires of a series and a shunt array that share a die's drain pad land on it, as fractions of the pad's width: evenly
    /// spaced over it and shared out along it, so no wire of one crosses or touches a wire of the other.</summary>
    public static (double[] Series, double[] Shunt) Share(int series, int shunt)
    {
        int n = series + shunt;
        var (a, b) = (new List<double>(), new List<double>());
        for (int i = 0; i < n; i++)
        {
            bool isShunt = shunt > 0 && (i + 1) * shunt / n > i * shunt / n;
            (isShunt ? b : a).Add((i + 0.5) / n);
        }
        return ([.. a], [.. b]);
    }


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
        // a lead's line is as wide as its land, and all are one length, so every line ends on one edge of the board
        string Line(string lead) => string.Create(CultureInfo.InvariantCulture, $"W={Math.Round((pk.Lands.TryGetValue(lead, out double w) ? w : 1.1e-3) * 1e3, 3):0.###} mm L={s.LineLength * 1e3:0.###} mm");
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
            var die = Placement.End(db, dieCell, "die", dv) with { Arrange = Sheets.Of(["G RIN M1 D"]), Files = new Dictionary<string, string> { [dieCell + ".clay"] = DieClay(s, dw, bar.H) } };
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
            // the feet stand near the pad's outer side: a wedge runs back from its foot, 2·d, and stays on the pad
            double inPad = DieMargin + FootIn, padW = dw - 2 * DieMargin;
            double padG = bar.Y - sign * (bar.H / 2 - inPad), padD = bar.Y + sign * (bar.H / 2 - inPad);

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
            // die's pad, each at its share of the pad's width (Share)
            int OnDie(int count, int j) => Math.Max(1, count / dies + (j < count % dies ? 1 : 0));
            void PerDie(string name, string from, string to, int count, double dia, double y0, double z0, double y1, double z1, Func<int, double[]> at)
            {
                for (int j = 0; j < dies; j++)
                {
                    double[] share = at(j);
                    double xj = dieX[j];
                    Array(dies > 1 ? $"{name}{j + 1}" : name, dies > 1 ? $"{from}{j + 1}" : from, to, count, dia, (i, n) =>
                    {
                        double x = xj + (share[i] - 0.5) * padW;
                        return (x, y0, z0, x, y1, z1);
                    }, share.Length);
                }
            }
            (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Straight(double x, double y0, double z0, double y1, double z1) => (x, y0, z0, x, y1, z1);
            loop = s.Loop;
            double LoopOf(string array) => s.Loops.TryGetValue($"{path[k]} {array}", out var h) && h > 0 ? h : s.Loop;
            var (sc, sd) = Wire(s, $"{path[k]} series");
            var (hc, hd) = Wire(s, $"{path[k]} shunt");
            double[] SeriesAt(int j) => Share(OnDie(sc, j), o.HasShunt ? OnDie(hc, j) : 0).Series;
            double[] ShuntAt(int j) => Share(OnDie(sc, j), OnDie(hc, j)).Shunt;

            PerDie($"G{T}", $"g{t}", Net(gate, true), sc, sd, padG, s.DieTop, ge.Y, pk.LeadTop, j => Share(OnDie(sc, j), 0).Series);
            if (o.HasCmatch)
            {
                var cm = Bar("Cmatch");
                string cmCell = $"{nm}_cm_{t}";
                cells.Add(Cap(s, cmCell, cm, $"  C:C1 T 0 C=Cmatch", new() { ["Cmatch"] = N(o.Cmatch) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {cmCell}:CM{T} cm{t}");
                place.Add(Pose($"CM{T}", cm.X, cm.Y, 0));
                loop = LoopOf("series");
                PerDie($"S{T}", $"d{t}", $"cm{t}", sc, sd, padD, s.DieTop, cm.Y - sign * cm.H / 5, s.DieTop, SeriesAt);
                // the T match's second wires leave the capacitor on its lead side, clear of the feet that arrive
                Array($"K{T}", $"cm{t}", Net(drain, true), sc, sd, (i, n) => Straight(cm.X + ((i + 0.5) / n - 0.5) * (cm.W - 2 * DieMargin), cm.Y + sign * cm.H / 5, s.DieTop, de.Y, pk.LeadTop), sc);
            }
            else { loop = LoopOf("series"); PerDie($"S{T}", $"d{t}", Net(drain, true), sc, sd, padD, s.DieTop, de.Y, pk.LeadTop, SeriesAt); }
            loop = s.Loop;

            if (o.HasShunt)
            {
                // with a decoupling part beside it the capacitor runs on toward that part by a landing of its own, past the last
                // series wire, so the wires that join the two pass under none
                double outward = Math.Sign(Bar("Cshunt").X) is 0 ? -1 : Math.Sign(Bar("Cshunt").X), more = o.Decoupling.On ? Landing : 0;
                var cs = Bar("Cshunt") with { X = Bar("Cshunt").X + outward * more / 2, W = Bar("Cshunt").W + more };
                string csCell = $"{nm}_csh_{t}";
                cells.Add(Cap(s, csCell, cs, "  C:C1 T 0 C=Csh", new() { ["Csh"] = N(o.Cshunt) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {csCell}:CS{T} cs{t}");
                place.Add(Pose($"CS{T}", cs.X, cs.Y, 0));
                loop = LoopOf("shunt");
                PerDie($"H{T}", $"d{t}", $"cs{t}", hc, hd, padD, s.DieTop, cs.Y, s.DieTop, ShuntAt);
                loop = s.Loop;

                if (o.Decoupling.On)
                {
                    // the decoupling part beside Cshunt, toward the package's end; wires along x to it, then to the video lead
                    double dx = cs.X + outward * (cs.W / 2 + Gap + s.DecapSize / 2);
                    // clear of the drain lead's inner end, which runs on past the capacitor
                    double lead = de.Y - sign * (de.H / 2 + Gap + s.DecapSize / 2), dy = sign * Math.Min(sign * cs.Y, sign * lead);
                    var decRect = new PartRect("decap", dx, dy, s.DecapSize, s.DecapSize);
                    string decCell = $"{nm}_dec_{t}";
                    cells.Add(Cap(s, decCell, decRect, "  R:RS T n1 R=max(Rdec,1e-6)\n  C:C1 n1 0 C=Cdec",
                        new() { ["Rdec"] = N(o.Decoupling.TotalR), ["Cdec"] = N(o.Decoupling.C) }));
                    defs.Append(cells[^1].Cnl);
                    body.AppendLine($"  {decCell}:DC{T} dc{t}");
                    place.Add(Pose($"DC{T}", dx, dy, 0));
                    int nc = Math.Max(2, hc / 2);
                    // where both parts have metal at one height along the leads
                    double y0 = Math.Max(cs.Y - cs.H / 2, dy - s.DecapSize / 2) + CapInset + 0.05e-3, y1 = Math.Min(cs.Y + cs.H / 2, dy + s.DecapSize / 2) - CapInset - 0.05e-3;
                    double xs = cs.X + outward * (cs.W / 2 - Landing / 2);
                    Array($"C{T}", $"cs{t}", $"dc{t}", nc, hd, (i, n) =>
                    {
                        double y = y0 + (i + 0.5) * (y1 - y0) / n;
                        return (xs, y, s.DieTop, dx - outward * s.DecapSize / 4, y, s.DieTop);
                    }, nc);
                    if (video is not null)
                    {
                        var ve = pk.InnerEnds[video];
                        double yv = Math.Clamp(dy, ve.Y - ve.H / 2 + 0.3e-3, ve.Y + ve.H / 2 - 0.3e-3);
                        Array($"V{T}", $"dc{t}", Net(video, true), 2, hd, (i, n) =>
                            (dx + outward * s.DecapSize / 4, dy + (i - 0.5) * 0.3e-3, s.DieTop, ve.X, yv + (i - 0.5) * 0.3e-3, pk.LeadTop), 2);
                    }
                }
            }

            // the board: a line on each lead to the product's pins
            body.AppendLine($"  MLIN:TLG{T} {Net(gate, false)} IN_{T} {Line(gate)}");
            body.AppendLine($"  MLIN:TLD{T} {Net(drain, false)} OUT_{T} {Line(drain)}");
            pins.AddRange([$"IN_{T}", $"OUT_{T}"]);
            if (video is not null && o.HasShunt && o.Decoupling.On)
            {
                body.AppendLine($"  MLIN:TLV{T} {Net(video, false)} VID_{T} {Line(video)}");
                pins.Add($"VID_{T}");
            }
        }

        // the package: outer pins, its pad on ground, the inner pins, the inner pad
        string outer = string.Join(" ", pk.Leads.Select(l => Net(l, false))), inner = string.Join(" ", pk.Leads.Select(l => Net(l, true)));
        body.Insert(0, $"  Package:PKG1 {outer} 0 {inner} {pk.Pad.ToLowerInvariant()}i Package={pk.Type}{(s.BiasLeads == "straight" ? " BiasLeads=Straight" : "")}\n");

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
            ["place"] = new JsonArray([.. place.Select(x => (JsonNode)x)]), ["wiresIn"] = "PKG1", ["view3d"] = true, ["ports3d"] = s.PortKind,
        };
        if (probe) return (cells, cnl.ToString(), pins);
        IEnumerable<string> PartsOf(string t) => place.Select(x => x[..x.IndexOf('=')]).Where(x => x.StartsWith("X" + t, StringComparison.Ordinal) || x.Length == 3 && x[2..] == t);
        cells.Add(new PlacedCell(prod, "product", cnl.ToString(), new Dictionary<string, string>())
        {
            Derive = derive.ToJsonString(),
            // the board on top, gates left and drains right of the package; under it the wires with the parts they join by name
            Arrange = Sheets.Of([.. pins.Contains("VID_M") ? new[] { "VID_M TLVM" } : [], "IN_M TLGM PKG1 TLDM OUT_M", "IN_P TLGP . TLDP OUT_P",
                .. pins.Contains("VID_P") ? new[] { "VID_P TLVP" } : [],
                "W1 " + string.Join(" ", PartsOf("M")), ". " + string.Join(" ", PartsOf("P"))],
                (string.Join(" ", pins.Where(p => p.StartsWith("IN"))), string.Join(" ", pins.Where(p => p.StartsWith("OUT"))), string.Join(" ", pins.Where(p => p.StartsWith("VID"))), ""),
                string.Join(" ", pairs.SelectMany(q => new[] { q.A, q.B }).Append(pk.Pad.ToLowerInvariant() + "i").Concat(pk.Leads.Select(l => Net(l, true))).Distinct())),
        });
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
        // the input the product was matched for, in cells of its own beside the bare amplifier's
        bool own = ps.Packaged is not null;
        if (own) ps = ps with { Problem = ps.Packaged! with { Network = ps.Problem.Network }, Splitter = ps.PackagedSplitter };
        string inOf = own ? $"{nm}_pkgin" : $"{nm}_in", splitOf = own ? $"{nm}_pkgsplit" : $"{nm}_split";
        var lines = new[] { Placement.LinesBlock(ps, 0, $"{nm}_lines_main"), Placement.LinesBlock(ps, 1, $"{nm}_lines_peak") };
        foreach (var l in lines) yield return l;
        var blocks = Placement.Cells(ps with { Goals = null }).Where(c => c.Role == "block" && !c.Name.StartsWith($"{nm}_dev_", StringComparison.Ordinal)
            && !c.Name.StartsWith($"{nm}_out_", StringComparison.Ordinal)).ToList();
        var b = new StringBuilder();
        foreach (var c in blocks)
        {
            string name = !own ? c.Name : c.Name.StartsWith($"{nm}_in_", StringComparison.Ordinal) ? inOf + c.Name[$"{nm}_in".Length..] : c.Name == $"{nm}_split" ? splitOf : c.Name;
            var mine = name == c.Name ? c : c with { Name = name, Cnl = c.Cnl.Replace($"define {c.Name} ", $"define {name} ").Replace($"end {c.Name}\n", $"end {name}\n") };
            b.Append(mine.Cnl);
            if (name != c.Name) yield return mine;
        }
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
            b.AppendLine($"  {inOf}_{t}:XI{T} {(split ? "sp" + t : "RF" + T)} a{t}");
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
        if (split) b.AppendLine($"  {splitOf}:XS RF spmain sppeak");
        b.AppendLine($"end {amp}");
        // main over peaking, each supply's choke above the product
        string sheet = Sheets.Of([$"{(split ? "RF XS" : "RFMAIN .")} XIMAIN XBMAIN XP XLMAIN {(two ? ". " : "")}XC OUT", $"{(split ? ". ." : "RFPEAK .")} XIPEAK XBPEAK . XLPEAK{(two ? " CDCP" : "")}"],
            (split ? "RF" : "RFMAIN RFPEAK", "OUT", two ? "VDD VDDP" : "VDD", "VGMAIN VGPEAK"));
        yield return new PlacedCell(amp, "amplifier", b.ToString(), new Dictionary<string, string>()) { Arrange = sheet };
        yield return Placement.DriveUpAround(ps with { Drives = [.. ps.Drives.Where((_, i) => (ps.Drives.Count - 1 - i) % 2 == 0)] }, amp, b.ToString(), $"{nm}_pkg_driveup");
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
        return Placement.End(b, name, "part", v) with { Arrange = Sheets.Of([], ("", "", "T", "")), Files = new Dictionary<string, string> { [name + ".clay"] = clay } };
    }

    /// <summary>A die's layout, centred: gate pad along its −y edge, drain pad along its +y edge, back metal under all. How far a real die runs
    /// past its pads is not known, so its edge is drawn <see cref="DieMargin"/> outside them.</summary>
    private static string DieClay(PackagedSpec s, double w, double h)
    {
        long hw = Nm(w / 2), hh = Nm(h / 2), depth = Nm(PadDepth), edge = Nm(DieMargin);
        return Clay(s, hw, hh,
        [
            ("G", 0, -hh + edge + depth / 2, -hw + edge, -hh + edge, hw - edge, -hh + edge + depth, 270),
            ("D", 0, hh - edge - depth / 2, -hw + edge, hh - edge - depth, hw - edge, hh - edge, 90),
        ]);
    }

    private static string Clay(PackagedSpec s, long hw, long hh, (string Name, long X, long Y, long X1, long Y1, long X2, long Y2, int Out)[] pads)
    {
        // DBU are nm here (1000 per µm): the layout's own units
        static JsonObject L(int[] layer) => new() { ["Layer"] = layer[0], ["Datatype"] = layer[1] };
        static JsonObject Rect(long x1, long y1, long x2, long y2, int[] layer) =>
            new() { ["$type"] = "Rect", ["X1"] = x1, ["Y1"] = y1, ["X2"] = x2, ["Y2"] = y2, ["Layer"] = L(layer) };
        var on = s.Layers;
        var shapes = new JsonArray();
        if (on.Edge is { } edge) shapes.Add(Rect(-hw, -hh, hw, hh, edge));
        if (on.Back is { } back) shapes.Add(Rect(-hw, -hh, hw, hh, back));
        long open = Nm(OpeningIn);
        var pinList = new JsonArray();
        foreach (var pd in pads)
        {
            shapes.Add(Rect(pd.X1, pd.Y1, pd.X2, pd.Y2, on.Pad));
            if (on.Opening is { } opening) shapes.Add(Rect(pd.X1 + open, pd.Y1 + open, pd.X2 - open, pd.Y2 - open, opening));
            shapes.Add(new JsonObject
            {
                ["$type"] = "Label", ["X"] = pd.X, ["Y"] = pd.Y, ["Text"] = pd.Name, ["Height"] = 20000, ["Rotation"] = "R0",
                ["IsPort"] = true, ["PortDirection"] = "R0", ["Style"] = "Regular", ["Layer"] = L(on.Pad),
            });
            pinList.Add(new JsonObject
            {
                ["Name"] = pd.Name, ["X"] = pd.X, ["Y"] = pd.Y, ["WidthDbu"] = pd.X2 - pd.X1, ["OutwardDeg"] = pd.Out, ["Layer"] = L(on.Pad),
            });
        }
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Um", ["SnapDbu"] = 1000, ["AngleMode"] = "AnyAngle",
            ["Pins"] = pinList, ["Shapes"] = shapes,
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}

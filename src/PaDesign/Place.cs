using System.Globalization;
using System.Numerics;
using System.Text;

namespace CircuitRF.PaDesign;

/// <summary>What Place writes (§9.1): a level-1 design, the phase-4 output design whose device sides it expands into
/// parts, the dies of each device (D-9: one instance per die) and the band map the drive-up bench sweeps.</summary>
public sealed record PlaceSpec
{
    /// <summary>The amplifier's cell name; each block is named after it.</summary>
    public required string Name { get; init; }
    /// <summary>The design with level-1 devices (<see cref="InputDesign.FromOutput"/>, <see cref="InputDesign.Apply"/>).</summary>
    public required PaProblem Problem { get; init; }
    /// <summary>The phase-4 output design: a path element that is its device side is written as its parts. Null when the
    /// problem's paths are plain elements.</summary>
    public OutputDesign? Output { get; init; }
    /// <summary>Dies per device; missing entries are one.</summary>
    public IReadOnlyList<int> Dies { get; init; } = [];
    public required IReadOnlyList<double> Frequencies { get; init; }
    public required IReadOnlyList<double> Drives { get; init; }
    /// <summary>The rounding of the HB device's threshold, V (softplus width); the evaluator's has none.</summary>
    public double Soft { get; init; } = 0.02;
    /// <summary>The splitter (DOH-11), placed in front of the input blocks so one source drives the amplifier; null places
    /// each gate's own source, as the evaluator drives a two-drive design. Each output reaches its match through an ideal
    /// transformer to the gate's source resistance, as the evaluator takes it (assumed).</summary>
    public SplitterDesign? Splitter { get; init; }
    /// <summary>The evaluator's model of the packaged product (DOH-13): <see cref="Problem"/> with the product's gate and
    /// drain paths (<see cref="PackagedPaths"/>). Null when no package is chosen.</summary>
    public PaProblem? Packaged { get; init; }
    /// <summary>The splitter of <see cref="Packaged"/>, whose match and lag are its own.</summary>
    public SplitterDesign? PackagedSplitter { get; init; }
    /// <summary>The optimizer bench's goals (R-doh12-5), from the scoreboard: peak power at full drive, W, and drain
    /// efficiency at the back-off; null takes the design's specified peak and the evaluator's efficiency there.</summary>
    public OptimizeGoals? Goals { get; init; }
    /// <summary>A driver stage in front of the splitter (DOH-13, §8.5): with it the amplifier is the lineup, the Doherty
    /// alone is <c>{name}_doh</c> (which the final-stage benches drive), and a <c>{name}_lineup</c> bench is written.</summary>
    public PlacedDriver? Driver { get; init; }
    /// <summary>The DPD bench (DOH-15, §9.3 L3 and L4): the modulated bench with circuitRF's DPD analysis around its
    /// envelope run, at a stated average output power. Null writes none.</summary>
    public DpdBench? Dpd { get; init; }
    /// <summary>Each device's nonlinear model, for the packaged product's dies; null keeps the level-1 generators. The bare amplifier stays at
    /// level 1: it is what the evaluator is checked against.</summary>
    public IReadOnlyList<PlacedModel>? Models { get; init; }
    /// <summary>The die temperature the packaged benches hold the models at, °C: a modulated signal is far quicker than the die, which stays at
    /// what the average power makes it.</summary>
    public double DieTempC { get; init; } = 100;
    /// <summary>Each die's own, where they differ; null for <see cref="DieTempC"/> in all.</summary>
    public DieTemperatures? DieTemps { get; init; }
    internal string Warm(string cnl) => DieTemps is { } t && Models is not null ? t.Put(cnl) : cnl;
    /// <summary>The available input power at full drive, W, where the amplifier's input is not the one the devices' own sources give it (a line-up); 0 takes theirs.</summary>
    public double DrivePower { get; init; }
}

/// <summary>A device's composed model as it is placed: its file (a whole path, forward slashes), the fingers of one die, its gate bias (V) and the
/// resistance added at each die's gate (Ω).</summary>
public sealed record PlacedModel(string File, int Fingers, double Vgs, double GateOhm)
{
    /// <summary>The width of one finger where it is not the model's own, m; 0 for the model's.</summary>
    public double FingerW { get; init; }
    /// <summary>The device's size in its row of a netlist.</summary>
    public string Size => $"N={Fingers}{(FingerW > 0 ? $" W={FingerW.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}" : "")}";
}

/// <summary>What the DPD bench runs: the average output power it drives to (dBm), the learning iterations, the linearizer's model (DPD analysis
/// keys) and the peak to average ratio its reference is held to. One record of <see cref="Carrier"/> is one envelope run, so it sets the cost.</summary>
public sealed record DpdBench(double PoutDbm, int Iterations = 1, string Model = "DVR", double CfrDb = 8)
{
    /// <summary>The signal, which the modulated bench plays too.</summary>
    public NrCarrier Carrier { get; init; } = new(20);
    /// <summary>How it learns, as the DPD analysis names it: ILA, or DLA for an amplifier on which ILA grows from run to run.</summary>
    public string Learning { get; init; } = "ILA";
    /// <summary>The model's size. DVR's is its amplitude zones: a Doherty's gain bends sharply where the peaking amplifier turns on, which straight
    /// pieces follow and one polynomial does not.</summary>
    public int Order => Model == "DVR" ? 10 : 9;
    public int Memory => Model == "Memoryless" ? 1 : 4 * Finer;
    /// <summary>How many times the carrier's own rate it runs at. A line-up with its driver bends in two stages one after the other, and its regrowth is wider
    /// than six times the carrier: what lies beyond folds back as a floor (3 dB of ACPR on a module), so it runs at twelve.</summary>
    public int Finer { get; init; } = 1;
}

/// <summary>What the optimizer bench aims for: at least <see cref="PeakW"/> at full drive and <see cref="Efficiency"/>
/// at the drive that gives the back-off power, at the band's edges and centre.</summary>
public sealed record OptimizeGoals(double PeakW, double Efficiency);

/// <summary>The driver as placed: its level-1 device (one die), the shunt inductance absorbing its drain capacitance, and
/// the interstage from there to the splitter's input.</summary>
public sealed record PlacedDriver(Level1Device Device, Element Absorb, Interstage Net)
{
    /// <summary>The driver drive the lineup bench sweeps to: a little past the Doherty's full drive. The rated gate swing
    /// (1) overdrives the Doherty several times over, where HB does not converge.</summary>
    public double TopDrive { get; init; } = 1;
}

/// <summary>One placed cell: its netlist (a block is one <c>define</c> named as the cell and nothing at the top), its role
/// (block, amplifier or bench) and the values written into it by name — what Update Schematic compares (X7).</summary>
public sealed record PlacedCell(string Name, string Role, string Cnl, IReadOnlyDictionary<string, string> Values)
{
    /// <summary>Other files of the cell, by file name (a die's <c>.clay</c>).</summary>
    public IReadOnlyDictionary<string, string> Files { get; init; } = new Dictionary<string, string>();
    /// <summary>What about the cell does not match the design, for Place to say.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>A board's size; null for any other cell.</summary>
    public BoardSize? Size { get; init; }
    /// <summary>What circuitRF makes from the placed schematic (<c>plugins.md</c> §6.3 <c>derive</c>), as JSON; null for none.</summary>
    public string? Derive { get; init; }
    /// <summary>How the schematic is laid out and which side of its symbol each port is on (<c>plugins.md</c> §6.3 <c>arrange</c>), as
    /// JSON; null for one row from the first port to the second.</summary>
    public string? Arrange { get; init; }
}

/// <summary>The arrangements of the placed schematics: the RF from left to right, the main path above the peaking one, the supplies
/// above and the gate biases below.</summary>
internal static class Sheets
{
    /// <param name="rows">Each row's instance and port names, left to right, separated by spaces; <c>.</c> leaves a column free.</param>
    /// <param name="sides">The ports on the symbol's left, right, top and bottom, or null for the default box.</param>
    public static string Of(IEnumerable<string> rows, (string Left, string Right, string Top, string Bottom)? sides = null, string labels = "")
    {
        static System.Text.Json.Nodes.JsonArray Names(string s)
            => new([.. s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(n == "." ? "" : n)!)]);
        var o = new System.Text.Json.Nodes.JsonObject { ["rows"] = new System.Text.Json.Nodes.JsonArray([.. rows.Select(r => (System.Text.Json.Nodes.JsonNode)Names(r))]) };
        if (sides is { } s)
            o["pins"] = new System.Text.Json.Nodes.JsonObject { ["left"] = Names(s.Left), ["right"] = Names(s.Right), ["top"] = Names(s.Top), ["bottom"] = Names(s.Bottom) };
        if (labels.Length > 0) o["labels"] = Names(labels);
        return o.ToJsonString();
    }

    /// <summary>A bench: the supplies' probes on rows of their own on top, then each source's resistor (or none, for a port or a
    /// modulated source, which stand at the amplifier's input) into the amplifier and its load.</summary>
    public static string Bench(bool two, params string[] drives)
        => Of([.. two ? new[] { "IDDP" } : [], "IDD", $"{(drives.Length > 0 ? drives[0] : ".")} X1 IOUT", .. drives.Skip(1)]);
}

/// <summary>Place (§9.1): the cells of a level-1 design as circuitRF netlists, leaves first. Each block's values are named
/// variables of that block, so a value can be changed later without redrawing it. Level 1 is SDD current generators with
/// an ideal harmonic short at each drain (the evaluator shorts harmonics there); the inputs are each gate's source, as the
/// evaluator drives them.</summary>
public static class Placement
{
    /// <summary>Whether the devices are on two supplies: the amplifier then has a VDDP pin for the peaking device's and a DC block in its
    /// path. On one supply the cells are as they were.</summary>
    internal static bool TwoRails(PaProblem p) => p.Devices.Any(d => Math.Abs(d.Vdd - p.Devices[0].Vdd) > 1e-9);

    /// <summary>The DC block between the peaking path and the node: a thousandth of the node's load at the centre.</summary>
    internal static string RailBlock(PaProblem p, string from, string to)
        => $"  C:CDCP {from} {to} C={N(1000 / (2 * Math.PI * p.Centre * Architecture.NodeLoad((StarNetwork)p.Network, p.Centre).Magnitude))}";

    /// <summary>The bench's drain supplies, each through its current probe, and the DC power they give.</summary>
    private static void Rails(StringBuilder b, bool two)
    {
        b.AppendLine("Vdc:VD sup 0 Vdc=Vdd");
        b.AppendLine("IProbe:IDD sup vdd");
        if (!two) return;
        b.AppendLine("Vdc:VDP supp 0 Vdc=VddP");
        b.AppendLine("IProbe:IDDP supp vddp");
    }

    /// <summary>What a designer reads a drive-up in: the available input power (each source's V²/8R), the output power, both in dBm,
    /// the gain, and AM/PM as the output's phase against the drive's, zero at the lowest drive.</summary>
    private static void DriveUpMeasures(StringBuilder b, params (string Net, double R)[] sources)
    {
        string Avail((string Net, double R) s) => $"mag(HB1.V(\"{s.Net}\",1))^2/{N(8 * s.R)}";
        b.AppendLine($"measure Pin_dBm = dBm({string.Join("+", sources.Select(Avail))})");
        b.AppendLine("measure Pout_dBm = dBm(Pout_W)");
        b.AppendLine("measure Gain_dB = Pout_dBm-Pin_dBm");
        string turn = $"unwrap(HB1.V(\"out\",1)/HB1.V(\"{sources[0].Net}\",1),\"vn\")";
        b.AppendLine($"measure AMPM_deg = {turn}-at({turn},\"vn\",0)");
        b.AppendLine("measure Eff_pct = 100*Eff");
    }

    private static string DcPower(bool two) => "measure Pdc_W = Vdd*real(HB1.I(\"IDD\",0))" + (two ? "+VddP*real(HB1.I(\"IDDP\",0))" : "");

    /// <summary>A value as the schematics show it: eight significant digits (a rounding of parts in 10⁸, far under any
    /// part's tolerance), so a designer reads 6.3095734E-12 rather than seventeen digits.</summary>
    internal static string N(double v)
    {
        if (v == 0 || !double.IsFinite(v)) return v == 0 ? "0" : v.ToString("R", CultureInfo.InvariantCulture);
        return double.Parse(v.ToString("E7", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
    }

    public static IReadOnlyList<PlacedCell> Cells(PlaceSpec s)
    {
        var p = s.Problem;
        if (p.Network is not StarNetwork star) throw new ArgumentException("Place needs a network of element chains.");
        var devs = p.Devices.Select(d => d as Level1Device
            ?? throw new ArgumentException("Place writes level-1 devices; choose a level under Model and Level 2 first.")).ToArray();
        int n = devs.Length;
        string[] tag = Tags(n);
        var cells = new List<PlacedCell>();
        string nm = s.Name;

        for (int k = 0; k < n; k++)
        {
            var d = devs[k];
            var (b, v) = Device($"{nm}_dev_{tag[k]}", "G D VDD", d, Dies(s, k), s.Soft, p.Centre, supply: true);
            cells.Add(End(b, $"{nm}_dev_{tag[k]}", "block", v) with { Arrange = DeviceSheet });

            var iv = new Dictionary<string, string>();
            var ib = new StringBuilder();
            // a packaged product's gate path is the product's own (DOH-13): the block holds what comes before it
            // one device needs no splitter: its input starts at 50 Ω, an ideal transformer to its source resistance (assumed, as a splitter's outputs have)
            Chain(ib, [.. n == 1 ? [FromFifty(d)] : Array.Empty<Element>(), .. d.Input.Elements.TakeWhile(e => e.Kind != ElementKind.Custom)], "IN", "G", p.Centre, iv, "");
            cells.Add(End(Prefix(Block($"{nm}_in_{tag[k]}", "IN G", iv), ib), $"{nm}_in_{tag[k]}", "block", iv));

            var ov = new Dictionary<string, string>();
            var ob = new StringBuilder();
            var path = star.Paths[k];
            var outPath = s.Output is { } od && k < od.Paths.Count ? od.Paths[k] : null;
            string from = "D";
            var rest = path;
            if (path.Count > 0 && path[0].Kind == ElementKind.Custom)
            {
                if (outPath is null) throw new ArgumentException($"The {d.Name} path starts with {path[0].Label}, which Place cannot draw without its output design.");
                from = DeviceSide(ob, outPath, p.Centre, ov);
                rest = [.. path.Skip(1)];
            }
            if (n == 1)
            {
                Chain(ob, [.. rest, .. star.LoadChain], from, "nb", p.Centre, ov, "");
                ov["Cout"] = N(1000 / (2 * Math.PI * p.Centre * star.Termination.R));
                ob.AppendLine("  C:COUT nb N C=Cout");
            }
            else Chain(ob, rest, from, "N", p.Centre, ov, "");
            cells.Add(End(Prefix(Block($"{nm}_out_{tag[k]}", "D N", ov), ob), $"{nm}_out_{tag[k]}", "block", ov));
        }

        var cv = new Dictionary<string, string>();
        var cb = new StringBuilder();
        // the drains share the supply through the lines; the termination is kept off it by a block (a thousandth of
        // the termination's resistance at the centre)
        if (n > 1)
        {
            Chain(cb, star.LoadChain, "N", "nb", p.Centre, cv, "");
            cv["Cout"] = N(1000 / (2 * Math.PI * p.Centre * star.Termination.R));
            cb.AppendLine("  C:COUT nb OUT C=Cout");
            cells.Add(End(Prefix(Block($"{nm}_comb", "N OUT", cv), cb), $"{nm}_comb", "block", cv));
        }

        // the gate's DC block: a ten-thousandth of the smallest source resistance at the centre (a gate is under an ohm)
        double rmin = devs.Min(d => Math.Max(d.Input.SourceR, 1e-3));
        var bv = new Dictionary<string, string> { ["Lch"] = "1e-5", ["Cblk"] = N(1e4 / (2 * Math.PI * p.Centre * rmin)) };
        var bias = Block($"{nm}_bias", "RF G VG", bv);
        bias.AppendLine("  C:CB RF G C=Cblk");
        bias.AppendLine("  L:LCH VG G L=Lch");
        cells.Add(End(bias, $"{nm}_bias", "block", bv) with { Arrange = Sheets.Of(["RF CB G"], ("RF", "G", "", "VG")) });

        if (s.Splitter is { } sp) cells.Add(SplitterCell($"{nm}_split", sp, devs));

        // the amplifier: every block's definition, then the amplifier around them. With a splitter the gates' side is its
        // own cell ({nm}_core, one RF pin per device), so the map bench can drive the gates from two sources (DOH-12c)
        // with a driver the final stage alone is {nm}_doh (one device: {nm}_final) and {nm} is the lineup: driver, interstage, then the final
        string doh = FinalStage(s), core = s.Splitter is null ? doh : $"{nm}_core";
        string vgPins = string.Join(" ", tag.Select(t => "VG" + t.ToUpperInvariant()));
        bool two = TwoRails(p);
        string vdd = two ? "VDD VDDP" : "VDD";
        // main on top, each further die of a device on a row under it, the peaking path below
        var rows = new List<string>();
        for (int k = 0; k < n; k++)
        {
            string T = tag[k].ToUpperInvariant();
            string Die(int j) => $"XD{T}{j} RW{T}{j} WS{T}{j}";
            rows.Add($"{In(k)} XI{T} XB{T} {Die(1)} XO{T}" + (n == 1 ? " OUT" : k == 0 ? " . XC OUT" : two && k > 0 ? " CDCP" : ""));
            for (int j = 2; j <= Dies(s, k); j++) rows.Add($". . . {Die(j)}");
        }
        string pinsIn = string.Join(" ", tag.Select((_, k) => In(k)));
        string In(int k) => n == 1 ? "RF" : "RF" + tag[k].ToUpperInvariant();
        string coreSheet = Sheets.Of(rows, (pinsIn, "OUT", vdd, vgPins));
        var amp = new StringBuilder();
        foreach (var c in cells) amp.Append(c.Cnl);
        amp.AppendLine($"define {core} ({pinsIn} OUT {vdd} {vgPins})");
        amp.AppendLine("  parameters F=" + N(p.Centre));
        for (int k = 0; k < n; k++)
        {
            string t = tag[k], T = t.ToUpperInvariant();
            amp.AppendLine($"  {nm}_in_{t}:XI{T} {In(k)} a{t}");
            amp.AppendLine($"  {nm}_bias:XB{T} a{t} g{t} VG{T}");
            // a WSProbe at every die (§9.1), die side first: the stability benches read them, and they carry no voltage
            for (int j = 1; j <= Dies(s, k); j++)
            {
                // 10 µΩ between each die and its probe: dies joined by nothing at all make the envelope's port matrix
                // singular (DOH-12b); 1 mΩ already moved gate 1's worst power by 0.03 %, 10 µΩ does not move it
                amp.AppendLine($"  {nm}_dev_{t}:XD{T}{j} g{t} dd{t}{j} {(two && k > 0 ? "VDDP" : "VDD")} F=F");
                amp.AppendLine($"  R:RW{T}{j} dd{t}{j} w{t}{j} R=1e-5");
                amp.AppendLine($"  WSProbe:WS{T}{j} w{t}{j} d{t}");
            }
            amp.AppendLine($"  {nm}_out_{t}:XO{T} d{t} {(n == 1 ? "OUT" : two && k > 0 ? "np" : "node")}");
            if (two && k > 0) amp.AppendLine(RailBlock(p, "np", "node"));
        }
        if (n > 1) amp.AppendLine($"  {nm}_comb:XC node OUT");
        amp.AppendLine($"end {core}");
        if (s.Splitter is not null)
        {
            cells.Add(new PlacedCell(core, "amplifier", amp.ToString(), new Dictionary<string, string>()) { Arrange = coreSheet });
            amp.AppendLine($"define {doh} (RF OUT {vdd} {vgPins})");
            amp.AppendLine("  parameters F=" + N(p.Centre));
            amp.AppendLine($"  {nm}_split:XS RF sp{tag[0]} sp{tag[1]}");
            amp.AppendLine($"  {core}:XA {string.Join(" ", tag.Select(t => "sp" + t))} OUT {vdd} {vgPins} F=F");
            amp.AppendLine($"end {doh}");
        }
        string topSheet = s.Splitter is null ? coreSheet : Sheets.Of(["RF XS XA OUT"], ("RF", "OUT", vdd, vgPins));
        if (doh != nm && s.Driver is { } drv)
        {
            cells.Add(new PlacedCell(doh, "amplifier", amp.ToString(), new Dictionary<string, string>()) { Arrange = topSheet });
            topSheet = Sheets.Of(["RF XID XBD XDD RWD WSD IIS XIS XDH OUT"], ("RF", "OUT", vdd, vgPins + " VGDRV"));
            foreach (var c in DriverCells(s, drv)) { cells.Add(c); amp.Append(c.Cnl); }
            amp.AppendLine($"define {nm} (RF OUT {vdd} {vgPins} VGDRV)");
            amp.AppendLine("  parameters F=" + N(p.Centre));
            amp.AppendLine($"  {nm}_drv_in:XID RF ad");
            amp.AppendLine($"  {nm}_bias:XBD ad gd VGDRV");
            amp.AppendLine($"  {nm}_drv_dev:XDD gd dd VDD F=F");
            amp.AppendLine("  R:RWD dd wd R=1e-5");
            amp.AppendLine("  WSProbe:WSD wd dw");
            amp.AppendLine($"  {nm}_drv_out:XAB dw");
            // the plane the driver's contours are drawn at: beyond the absorbing inductance, before the interstage
            amp.AppendLine("  IProbe:IIS dw it");
            amp.AppendLine($"  {nm}_inter:XIS it rfd");
            amp.AppendLine($"  {doh}:XDH rfd OUT {vdd} {vgPins} F=F");
            amp.AppendLine($"end {nm}");
        }
        cells.Add(new PlacedCell(nm, "amplifier", amp.ToString(), new Dictionary<string, string>()) { Arrange = topSheet });
        if (doh != nm && s.Driver is { } drv2) cells.Add(LineupBench(s, drv2, tag, star.Termination, amp.ToString(), devs));

        string[] kinds = n == 1 ? ["driveup", "device", "idq", "im3", "stab", "env", "opt"] : ["driveup", "device", "map", "stab", "env", "opt"];
        foreach (string kind in s.Dpd is null ? kinds : [.. kinds, "dpd"])
            if (Bench(s, devs, tag, star.Termination, amp.ToString(), kind, cells) is { } bench) cells.Add(bench);
        return cells;
    }

    /// <summary>A device's sheet: the gate to the generator to the drain, the supply above.</summary>
    /// <summary>The names the devices' cells and nets have.</summary>
    internal static string[] Tags(int devices) => devices switch
    {
        1 => [.. PaPath.SinglePath.Select(q => q.Tag)], 2 => [.. PaPath.DohertyPaths.Select(q => q.Tag)],
        _ => [.. Enumerable.Range(1, devices).Select(k => "d" + k)],
    };

    /// <summary>The cell of the final stage alone: the amplifier itself, unless a driver stands before it.</summary>
    private static string FinalStage(PlaceSpec s) => s.Driver is null ? s.Name : s.Problem.Devices.Count == 1 ? $"{s.Name}_final" : s.Splitter is not null ? $"{s.Name}_doh" : s.Name;

    /// <summary>From 50 Ω to the resistance one device's input was matched to.</summary>
    internal static Element FromFifty(Level1Device d) => Element.IdealTransformer(Math.Sqrt(50 / Math.Max(d.Input.SourceR, 1e-3)));

    private static readonly string DeviceSheet = Sheets.Of(["G RIN M1 D"], ("G", "D", "VDD", ""));

    /// <summary>The amplifier as the modulated benches simulate it (DOH-15): each drain's harmonic short a 1 Ω tank rather
    /// than 30 mΩ. A tank that is a short at 2F has a bandwidth at F of its impedance over the die's load: 30 mΩ gives a few
    /// megahertz, so a 20 MHz signal's own sidebands were cut by the stand-in (gain 12 dB down at ±8 MHz), not by the
    /// design. 1 Ω keeps the gain within 0.6 dB over ±8 MHz and moves HB by about 1 %. A wider carrier takes as much more.</summary>
    internal static string EnvelopeShort(string amp, NrCarrier carrier)
    {
        string x = N(Math.Max(1, Math.Round(carrier.ChannelMHz / 20, 2)));
        return amp.Replace("  L:LT D dt L=0.03/(2*pi*F)", $"  L:LT D dt L={x}/(2*pi*F)")
            .Replace("  C:CT D 0 C=1/(2*pi*F*0.03)", $"  C:CT D 0 C=1/(2*pi*F*{x})");
    }

    /// <summary>A level-1 device block, one die of <paramref name="dies"/>: the SDD generator, its input and output
    /// elements and the ideal harmonic short; with <paramref name="supply"/>, the drain fed from VDD through a choke.</summary>
    internal static (StringBuilder B, Dictionary<string, string> V) Device(string name, string pins, Level1Device d, int dies, double soft,
        double centre, bool supply)
    {
        var v = new Dictionary<string, string>
        {
            ["W"] = N(d.WidthMm / dies), ["Gm"] = N(d.PerMm.Gm), ["Cgs"] = N(d.PerMm.Cgs), ["Cgd"] = N(d.PerMm.Cgd),
            ["Cds"] = N(d.PerMm.Cds), ["Rin"] = N(d.PerMm.RinOhmMm), ["Roff"] = N(d.PerMm.RoffOhmMm),
            ["Kn"] = N(d.Knee > 0 ? Math.Min(d.Knee, 0.5) : 0.05), ["Ke"] = N(d.Knee > 0 ? d.Knee - Math.Min(d.Knee, 0.5) : 0),
            ["Ss"] = N(soft),
        };
        var b = Block(name, pins, v, "parameters F=" + N(centre));
        b.AppendLine("  R:RIN G gi R=max(Rin/W,1e-6)");
        b.AppendLine("  C:CGS gi 0 C=Cgs*W");
        if (d.PerMm.Cgd > 0) b.AppendLine("  C:CGD gi D C=Cgd*W");
        b.AppendLine("  SDD:M1 gi 0 D 0 I[1,0]=_v1/1e6 I[2,0]=Gm*W*Ss*ln(1+exp(_v1/Ss))*tanh((_v2-Ke)/Kn)");
        if (d.PerMm.Cds > 0) b.AppendLine("  C:CDS D 0 C=Cds*W");
        if (d.PerMm.RoffOhmMm > 0) b.AppendLine("  R:ROFF D 0 R=Roff/W");
        // the harmonic short: a 30 mΩ tank resonant at F, its inductor to ground through a block; the supply through
        // a choke with a milliohm in it, so the dies' chokes in parallel are not a loop of shorts at DC. With a supply the
        // block returns to VDD rather than ground (DOH-15): the same at every harmonic, since VDD is an AC ground, but in an
        // envelope run the supply then carries the die's baseband current, so its DC power is the die's at every step
        // rather than a choke's that cannot move in a short record
        b.AppendLine("  L:LT D dt L=0.03/(2*pi*F)");
        b.AppendLine($"  C:CTB dt {(supply ? "VDD" : "0")} C=1e6/(2*pi*F*0.03)");
        b.AppendLine("  C:CT D 0 C=1/(2*pi*F*0.03)");
        if (supply)
        {
            b.AppendLine("  L:LCH VDD dc L=1e-5");
            b.AppendLine("  R:RCH dc D R=1e-3");
        }
        return (b, v);
    }

    /// <summary>One die as its composed model: the resistance at its gate, then the model with its source on the flange.</summary>
    internal static (StringBuilder B, Dictionary<string, string> V) ModelDie(string name, string pins, PlacedModel m, double centre)
    {
        var v = new Dictionary<string, string> { ["Rg"] = N(Math.Max(m.GateOhm, 1e-6)) };
        var b = Block(name, pins, v, "parameters F=" + N(centre) + " Heat=1");
        b.AppendLine("  R:RIN G gi R=Rg");
        b.AppendLine($"  ComposedFET:M1 gi D 0 tj File=\"{m.File}\" {m.Size} SelfHeating=Heat");
        return (b, v);
    }

    /// <summary>The splitter as parts (<see cref="Splitter.S"/>'s circuit): the uneven Wilkinson or branch line, the delay
    /// line, and an ideal transformer from each output to its gate's source resistance (assumed).</summary>
    private static PlacedCell SplitterCell(string name, SplitterDesign sd, Level1Device[] devs)
    {
        if (sd.Kind == SplitterKind.Lumped)
        {
            string[] nodes = ["IN", "w1", "w2", "OM", "OP"];
            var parts = Splitter.Parts(sd);
            var values = parts.ToDictionary(q => q.Name, q => N(q.Value));
            var lb = Block(name, "IN OM OP", values);
            foreach (var q in parts) lb.AppendLine($"  {q.Kind}:{q.Name} {nodes[q.A]} {(q.B < 0 ? "0" : nodes[q.B])} {q.Kind}={q.Name}");
            string One(params string[] any) => parts.First(q => any.Contains(q.Name)).Name;
            return End(lb, name, "block", values) with
            {
                Arrange = Sheets.Of([$"IN La {One("Lm", "Cm")} OM", $". Lb {One("Lp", "Cp")} OP"], ("IN", "OM OP", "", "")),
            };
        }
        double z0 = sd.Z0, k2 = sd.PowerRatio, k = Math.Sqrt(k2);
        var v = new Dictionary<string, string> { ["F0"] = N(sd.Centre), ["Line"] = N(sd.LineDeg) };
        var b = Block(name, "IN OM OP", v);
        if (sd.Kind == SplitterKind.Wilkinson)
        {
            double z03 = z0 * Math.Sqrt((1 + k2) / (k2 * k)), z02 = k2 * z03;
            b.AppendLine($"  TLIN:TA IN w1 Z={N(z02)} E=90 deg F=F0");
            b.AppendLine($"  TLIN:TB IN w2 Z={N(z03)} E=90 deg F=F0");
            b.AppendLine($"  R:RW w1 w2 R={N(z0 * (k + 1 / k))}");
            b.AppendLine($"  TLIN:TC w1 m0 Z={N(z0 * Math.Sqrt(k))} E=90 deg F=F0");
            b.AppendLine($"  TLIN:TD w2 p0 Z={N(z0 / Math.Sqrt(k))} E=90 deg F=F0");
        }
        else
        {
            double zs = z0 / Math.Sqrt(1 + k2), zp = z0 / k;
            b.AppendLine($"  TLIN:TA IN m0 Z={N(zs)} E=90 deg F=F0");
            b.AppendLine($"  TLIN:TB iso p0 Z={N(zs)} E=90 deg F=F0");
            b.AppendLine($"  TLIN:TC IN iso Z={N(zp)} E=90 deg F=F0");
            b.AppendLine($"  TLIN:TD m0 p0 Z={N(zp)} E=90 deg F=F0");
            b.AppendLine($"  R:RISO iso 0 R={N(z0)}");
        }
        string m = "m0", pk = "p0";
        if (sd.LineDeg > 1e-9) { b.AppendLine($"  TLIN:TL p0 p1 Z={N(z0)} E=Line deg F=F0"); pk = "p1"; }
        else if (sd.LineDeg < -1e-9) { b.AppendLine($"  TLIN:TL m0 m1 Z={N(z0)} E=-Line deg F=F0"); m = "m1"; }
        // an ideal transformer from each port to its gate's source resistance, as the evaluator takes it (assumed): a
        // single quarter-wave line across a ratio of a hundred or more is too narrow (DOH-12b measured it, brief Findings)
        v["Nm"] = N(Math.Sqrt(z0 / Math.Max(devs[0].Input.SourceR, 1e-3)));
        v["Np"] = N(Math.Sqrt(z0 / Math.Max(devs[1].Input.SourceR, 1e-3)));
        b.AppendLine($"  Transformer:TQM {m} 0 OM 0 N=Nm");
        b.AppendLine($"  Transformer:TQP {pk} 0 OP 0 N=Np");
        // the VAR rows go above the parts: rebuild the head with the transformer values in it
        var head = Block(name, "IN OM OP", v);
        string text = b.ToString();
        text = head + text[text.IndexOf("  TLIN:TA", StringComparison.Ordinal)..];
        string line = sd.LineDeg > 1e-9 ? "p" : sd.LineDeg < -1e-9 ? "m" : "";
        string mainRow = $"{(line == "m" ? "TL " : "")}TQM OM", peakRow = $"{(line == "p" ? "TL " : "")}TQP OP";
        return End(new StringBuilder(text), name, "block", v) with
        {
            Arrange = Sheets.Of(sd.Kind == SplitterKind.Wilkinson ? [$"IN TA TC {mainRow}", $". TB TD {peakRow}"] : [$"IN TA {mainRow}", $". TB {peakRow}"],
                ("IN", "OM OP", "", "")),
        };
    }

    /// <summary>A network value the Optimizer may move: an inductance, capacitance, line impedance or length; not the
    /// device's Cds, a reference frequency, a loss resistance or the DC block.</summary>
    private static bool Tunable(string key) => key.Length > 0 && "LCZE".Contains(key[0]) && key != "Cds" && key != "Cout" && key != "Cblk";

    /// <summary>The map bench's axes (§8.1), outermost first: the peaking phase offset (°), the split (the peaking EMF over
    /// the design's), the peaking gate bias offset (V); then the drive. The design's point is the middle of each.</summary>
    public static readonly double[] MapPhases = [-20, -10, 0, 10, 20], MapSplits = [0.8, 1.0, 1.2], MapBiases = [-0.4, -0.2, 0, 0.2, 0.4];

    /// <summary>The output path of device <paramref name="k"/> after its device side (D to N): what follows the packaged
    /// product's drain pin. A path with no device side is written whole.</summary>
    internal static PlacedCell LinesBlock(PlaceSpec s, int k, string name, double onProduct = 0, BiasFeed? feed = null)
    {
        var p = s.Problem;
        var star = (StarNetwork)p.Network;
        var path = star.Paths[k];
        IReadOnlyList<Element> rest = path.Count > 0 && path[0].Kind == ElementKind.Custom ? PackagedPaths.Rest(path.Skip(1), onProduct) : path;
        var v = new Dictionary<string, string>();
        var b = new StringBuilder();
        if (star.Paths.Count == 1)      // one path: the lines after the node, if any, and the block at the output are its own
        {
            Chain(b, [.. rest, .. star.LoadChain], "D", "nb", p.Centre, v, "");
            v["Cout"] = N(1000 / (2 * Math.PI * p.Centre * star.Termination.R));
            b.AppendLine("  C:COUT nb N C=Cout");
        }
        else Chain(b, rest, "D", "N", p.Centre, v, "");
        if (feed is not null) FeedLine(b, v, feed, "D", p.Centre);
        if (b.Length == 0) b.AppendLine("  R:RTHRU D N R=1e-6");
        return End(Prefix(Block(name, "D N", v), b), name, "block", v);
    }

    /// <summary>The lines after the node as a block of their own, from the first on: what stands before it is in the package.</summary>
    internal static PlacedCell CommonBlock(PlaceSpec s, string name, double onProduct)
    {
        var v = new Dictionary<string, string>();
        var b = new StringBuilder();
        Chain(b, PackagedPaths.Rest(((StarNetwork)s.Problem.Network).LoadChain.SkipWhile(e => e.Kind != ElementKind.Line), onProduct), "D", "nb", s.Problem.Centre, v, "");
        v["Cout"] = N(1000 / (2 * Math.PI * s.Problem.Centre * ((StarNetwork)s.Problem.Network).Termination.R));
        b.AppendLine("  C:COUT nb N C=Cout");
        return End(Prefix(Block(name, "D N", v), b), name, "block", v);
    }

    /// <summary>The drives of a finished amplifier's bench, over its rated drive: past it, so that the peak power is in the sweep. The design review
    /// runs the bench as it is placed, so its numbers come again when the bench is run.</summary>
    public static readonly IReadOnlyList<double> BenchDrives = [.. Enumerable.Range(1, 32).Select(i => i / 20.0)];

    /// <summary>The drive-up bench around another amplifier cell with the same pins (the packaged amplifier).</summary>
    internal static PlacedCell? DriveUpAround(PlaceSpec s, string ampName, string ampText, string benchName, string kind = "driveup")
    {
        var p = s.Problem;
        var devs = p.Devices.Cast<Level1Device>().ToArray();
        return Bench(s, devs, Tags(devs.Length), ((StarNetwork)p.Network).Termination, ampText, kind, [], ampName, benchName);
    }

    /// <summary>A path's bias lines as one, with the RF capacitor at their end.</summary>
    private static void FeedLine(StringBuilder b, Dictionary<string, string> v, BiasFeed f, string at, double centre)
    {
        v["Zb"] = N(f.Z0 / f.Lines); v["Eb"] = N(f.Degrees); v["Crf"] = N(f.RfC * f.Lines); v["Lrf"] = N(f.RfLAt(centre) / f.Lines);
        b.AppendLine($"  TLIN:TB {at} bb Z=Zb E=Eb deg F={N(centre)}");
        b.AppendLine($"  R:RRF bb bb1 R={N(Math.Max(f.RfR / f.Lines, 1e-6))}");
        b.AppendLine("  L:LRF bb1 bb2 L=Lrf");
        b.AppendLine("  C:CRF bb2 0 C=Crf");
    }

    internal static int Dies(PlaceSpec s, int k) => k < s.Dies.Count && s.Dies[k] > 0 ? s.Dies[k] : 1;

    /// <summary>The benches of §9.1, each a cell around the amplifier with the design's supplies and termination:
    /// <c>driveup</c> (HB over drive inside the band), <c>device</c> (the same, read at each device's first die: drain
    /// voltage and current through its WSProbe and the load at the current generator), <c>map</c> (HB at the centre over
    /// drive, the peaking gate bias and, with two drives, the peaking phase), <c>stab</c> (S-parameters, K and μ; the amplifier
    /// holds a WSProbe at every die; no NDF: a level-1 die's generator cannot be passivated through the hierarchy) and <c>env</c> (envelope with a modulated source; through the splitter only).</summary>
    private static PlacedCell? Bench(PlaceSpec s, Level1Device[] devs, string[] tag, Termination term, string amp, string kind,
        IReadOnlyList<PlacedCell> blocks, string? ampName = null, string? benchName = null)
    {
        var p = s.Problem;
        string nm = s.Name, bn = benchName ?? $"{nm}_{kind}";
        bool modulated = kind is "env" or "dpd";
        bool single = devs.Length == 1;     // one device has one input whatever it is, at 50 Ω
        if (modulated && s.Splitter is null && !single) return null;
        var carrier = s.Dpd?.Carrier ?? new NrCarrier(20);
        if (modulated) amp = EnvelopeShort(amp, carrier);
        // the map drives the gates from two sources even with a splitter: split and phase are its axes (§8.1), and the
        // splitter is then designed to give the best of them
        var sp = kind is "map" or "opt" ? null : s.Splitter;
        string target = ampName ?? (s.Splitter is not null && sp is null ? $"{nm}_core" : FinalStage(s));
        var v = new Dictionary<string, string> { ["RFfreq"] = N(p.Centre), ["vn"] = N(Math.Min(1, s.Drives[^1])), ["Vdd"] = N(devs[0].Vdd), ["f0"] = N(p.Centre) };
        bool two = TwoRails(p);
        double z0 = sp?.Z0 ?? 50;
        bool fed = sp is not null || single;
        string sheet = !fed ? Sheets.Bench(two, kind == "stab" ? [] : [.. tag.Select(t => "RS" + t.ToUpperInvariant())])
            : Sheets.Bench(two, kind == "stab" || modulated ? [] : ["RSRC"]);
        if (two) v["VddP"] = N(devs[1].Vdd);
        for (int k = 0; k < devs.Length; k++) v[$"Vg_{tag[k]}"] = N(ampName is not null && s.Models is { } placed ? placed[k].Vgs : devs[k].GateBias);
        bool models = ampName is not null && s.Models is not null;
        if (models) v["temp"] = N(s.DieTempC);
        if (!fed) { v["split"] = "1"; v["dph"] = "0"; }
        var b = new StringBuilder();
        b.AppendLine($"; {bn}: {kind switch { "driveup" => "drive-up over the band", "device" => "the devices' load lines", "map" => "bias, split and phase map", "opt" => "optimizer setup", "idq" => "drive-up at several quiescent currents", "im3" => "two tones at several quiescent currents", "stab" => "small-signal stability", "dpd" => "modulated, linearized by DPD", _ => "modulated" }}, written by the PA Designer");
        b.Append(amp);
        double pin = 0;
        if (fed)
        {
            var m = devs[0].Input;
            pin = s.DrivePower > 0 ? s.DrivePower : (1 + (sp?.PowerRatio ?? 0)) * m.Emf * m.Emf / (8 * m.SourceR);
            if (modulated) v["Pavg"] = N(Math.Round(10 * Math.Log10(pin * 1000) - 8, 2));
        }
        foreach (var (k, val) in v) b.AppendLine($"{k}={val}");
        var inst = new List<string>();
        if (fed)
        {
            // one source at the splitter's impedance, its available power what gives the main its design EMF (the
            // peaking device's follows from the split): Pin = (1 + k²)·E²/(8·Rs), V = √(8·Z0·Pin)
            if (kind == "stab") b.AppendLine($"Port:P1 rf 0 Num=1 Z={N(z0)} Ohm");
            else if (kind == "im3")
            {
                // two tones with the peak envelope power of one, so a drive means the same peak
                string half = $"{N(Math.Sqrt(8 * z0 * pin) / 2)}*vn";
                b.AppendLine($"V_nTone:SRC src 0 NumFreqs=2 Freq[1]=RFfreq-df/2 V[1]={half} Phase[1]=0 Freq[2]=RFfreq+df/2 V[2]={half} Phase[2]=0");
                b.AppendLine($"R:RSRC src rf R={N(z0)}");
            }
            else if (modulated)
                b.AppendLine($"MOD_Source:SRC rf 0 Fc=RFfreq Pavg=Pavg dBm Z={N(z0)} Ohm Carrier[1]=\"{carrier.Text}\" Record={(kind == "dpd" ? "0.0005" : "0.001")} Shaping=-80");
            else
            {
                b.AppendLine($"V_1Tone:SRC src 0 Freq=RFfreq V={N(Math.Sqrt(8 * z0 * pin))}*vn Phase=0 deg Vdc=0");
                b.AppendLine($"R:RSRC src rf R={N(z0)}");
            }
            inst.Add("rf");
        }
        for (int k = 0; k < devs.Length; k++)
        {
            var d = devs[k];
            var law = p.Drives[k];
            string t = tag[k], T = t.ToUpperInvariant();
            b.AppendLine($"Vdc:VG{T} vg{t} 0 Vdc=Vg_{t}");
            if (fed) continue;
            if (d.Input.Feed is not null) throw new ArgumentException("A splitter's feed is placed as the splitter: give Place the splitter's design and the two-drive problem.");
            inst.Add("rf" + t);
            if (kind == "stab")
            {
                // the main's input is the port; the peaking input stays on its source resistance
                b.AppendLine(k == 0 ? $"Port:P1 rf{t} 0 Num=1 Z={N(d.Input.SourceR)} Ohm" : $"R:RS{T} rf{t} 0 R={N(d.Input.SourceR)}");
                continue;
            }
            double ph = law.PhaseDeg;
            string lag = law.PhaseScales ? $"{N(ph)}*RFfreq/f0+{N(law.PhaseSlopeDeg)}*(RFfreq/f0-1)" : $"{N(ph)}+{N(law.PhaseSlopeDeg)}*(RFfreq/f0-1)";
            string mine = k == 0 ? "" : "*split", turn = k == 0 ? "" : "+dph";
            b.AppendLine($"V_1Tone:S{T} s{t} 0 Freq=RFfreq V={N(d.Input.Emf)}*vn{mine} Phase=-({lag}{turn}) deg Vdc=0");
            b.AppendLine($"R:RS{T} s{t} rf{t} R={N(d.Input.SourceR)}");
        }
        Rails(b, two);
        b.AppendLine($"{target}:X1 {string.Join(" ", inst)} out {(two ? "vdd vddp" : "vdd")} {string.Join(" ", tag.Select(t => "vg" + t))} F=RFfreq{(models ? " Heat=0" : "")}");
        b.AppendLine("IProbe:IOUT out o2");
        string rl = kind == "stab" ? $"Port:P2 o2 {(term.X == 0 ? "0" : "o3")} Num=2 Z={N(term.R)} Ohm" : $"R:RL o2 {(term.X == 0 ? "0" : "o3")} R={N(term.R)}";
        b.AppendLine(rl);
        if (term.X > 0) b.AppendLine($"L:XL o3 0 L={N(term.X)}/(2*pi*f0)");
        else if (term.X < 0) b.AppendLine($"C:XL o3 0 C=1/(2*pi*f0*{N(-term.X)})");

        double x0 = s.Drives[0], x1 = s.Drives[^1];
        double step = s.Drives.Count > 1 ? (x1 - x0) / (s.Drives.Count - 1) : 1;
        var fs = s.Frequencies;
        double fstep = fs.Count > 1 ? (fs[^1] - fs[0]) / (fs.Count - 1) : 1;
        string hb = "analysis HB1 type=hb Tone=RFfreq MaxHarm=6 FFTOverSample=8 Tol=1e-7 DriveStepping=IfNecessary";
        string drive = $"analysis SWD type=parametric_sweep Var=vn Start={N(x0)} Stop={N(x1)} Step={N(step)} Inner=HB1";
        switch (kind)
        {
            case "stab":
                b.AppendLine($"analysis SP1 type=sparam start={N(0.05 * p.Centre)} stop={N(3 * p.Centre)} npts=300");
                b.AppendLine("measure K_ = K(SP1.S)");
                b.AppendLine("measure mu_ = mu(SP1.S)");
                return new PlacedCell(bn, "bench", b.ToString(), v) { Arrange = sheet };
            case "env":
                b.AppendLine("analysis ENV1 type=env Stop=50e-6 Step=auto Accuracy=standard MaxHarm=5 MaxMixOrder=7 Segments=auto Warmup=auto Start=0 Tol=1e-6");
                b.AppendLine("measure Pout_W = ENV1.P(\"IOUT\")");
                b.AppendLine("measure Pdc_W = ENV1.P(\"IDD\", 0)" + (two ? "+ENV1.P(\"IDDP\", 0)" : ""));
                b.AppendLine("measure Eff = Pout_W/Pdc_W");
                return new PlacedCell(bn, "bench", b.ToString(), v) { Arrange = sheet };
            case "dpd":
                {
                    // L3 and L4 (§9.3): the DPD analysis runs the envelope without DPD, then learns and applies a
                    // linearizer, both at the stated average output power; one record is one envelope run, at five to six times the
                    // carrier (half the analysis's auto rate, half the cost; ACPR1 and ACPR2 still lie inside it). The warm-up is
                    // stated: auto takes five of the circuit's slowest time constants when it splits the run, and the choke
                    // with the drain block (10 µH, 1 mΩ) is a 10 ms loop that the drain does not see, which made it 50 ms
                    var d = s.Dpd!;
                    b.AppendLine($"analysis ENV1 type=env Stop={N(d.Carrier.RecordS)} Step=auto Accuracy=standard MaxHarm=3 MaxMixOrder=7 Segments=auto Warmup=1e-5 Start=0 Tol=1e-6");
                    b.AppendLine($"analysis DPD1 type=dpd Envelope=ENV1 Source=SRC Output=IOUT Drive=pout PoutTol=0.1 Pout={N(Math.Round(d.PoutDbm, 2))} Iterations={d.Iterations} Model={d.Model} K={d.Order} M={d.Memory}{(d.Learning == "ILA" ? "" : " Learning=" + d.Learning)} Cfr={N(d.CfrDb)} Rate={N(d.Carrier.RateHz * d.Finer)}");
                    return new PlacedCell(bn, "bench", b.ToString(), v) { Arrange = sheet };
                }
            case "opt":
                {
                    // §9.1's order: bias, split and phase first (opt=1), the networks offered to the Optimizer (tune=1),
                    // goals at the band's edges and centre from the scoreboard; full drive and the back-off drive only
                    var ev = Evaluator.Solve(p, [p.Centre], Evaluator.Linspace(0.02, 1, 50));
                    double backW = p.SpecifiedPeak / TwoWay.Lambda(p.OboDb), xbo = 1;
                    for (int xi = 1; xi < ev.Nx; xi++)
                        if (ev.Pout[xi] >= backW) { double w = (backW - ev.Pout[xi - 1]) / (ev.Pout[xi] - ev.Pout[xi - 1]); xbo = ev.Drives[xi - 1] + w * (ev.Drives[xi] - ev.Drives[xi - 1]); break; }
                    xbo = Math.Round(Math.Clamp(xbo, 0.05, 0.95), 3);
                    var goals = s.Goals ?? new OptimizeGoals(p.SpecifiedPeak, Math.Floor(100 * ev.EfficiencyAtPower(0, backW).Efficiency) / 100);
                    b.AppendLine(hb);
                    b.AppendLine($"analysis SWD type=parametric_sweep Var=vn Start={N(xbo)} Stop=1 Step={N(1 - xbo)} Inner=HB1");
                    double f0 = fs[0], f1 = fs[^1];
                    b.AppendLine($"analysis SWF type=parametric_sweep Var=RFfreq Start={N(f0)} Stop={N(f1)} Step={N(f1 > f0 ? (f1 - f0) / 2 : 1)} Inner=SWD");
                    b.AppendLine("measure Pout_W = real(0.5*HB1.V(\"out\",1)*conj(HB1.I(\"IOUT\",1)))");
                    b.AppendLine(DcPower(two));
                    b.AppendLine("measure Eff = Pout_W/Pdc_W");
                    double vgp = devs[^1].GateBias;
                    b.AppendLine($"tune Vg_{tag[^1]} min={N(vgp - 0.5)} max={N(vgp + 0.5)} tune=1 opt=1");
                    if (!single)
                    {
                        b.AppendLine("tune split min=0.7 max=1.4 tune=1 opt=1");
                        b.AppendLine("tune dph min=-30 max=30 tune=1 opt=1");
                    }
                    foreach (var c in blocks.Where(c => c.Name.StartsWith($"{nm}_out_", StringComparison.Ordinal) || c.Name == $"{nm}_comb"))
                        foreach (var (key, val) in c.Values)
                            if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && x > 0 && Tunable(key))
                                b.AppendLine($"tune {c.Name}:{key} min={N(0.7 * x)} max={N(1.3 * x)} tune=1");
                    b.AppendLine($"goal Peak = Pout_W analysis=SWF over=vn lo=1 hi=1 ge {N(Math.Round(goals.PeakW, 1))}");
                    if (single) b.AppendLine($"goal EffPeak = Eff analysis=SWF over=vn lo=1 hi=1 ge {N(Math.Floor(100 * ev.Efficiency(0, ev.Nx - 1)) / 100)}");
                    else b.AppendLine($"goal EffBackoff = Eff analysis=SWF over=vn lo={N(xbo)} hi={N(xbo)} ge {N(goals.Efficiency)}");
                    b.AppendLine("optimize algorithm=pattern maxevals=60 seed=1");
                    return new PlacedCell(bn, "bench", b.ToString(), v) { Arrange = sheet };
                }
            case "idq" or "im3":
                {
                    var vgs = BiasSweep(s, devs[0], ampName is not null);
                    string gate = $"Vg_{tag[0]}", stepped = $"analysis SWB type=parametric_sweep Var={gate} Start={N(vgs[0])} Stop={N(vgs[^1])} Step={N((vgs[^1] - vgs[0]) / (vgs.Length - 1))} Inner=SWD";
                    if (kind == "idq") { b.AppendLine(hb); b.AppendLine(drive); b.AppendLine(stepped); break; }
                    b.Insert(b.ToString().IndexOf("\nRFfreq=", StringComparison.Ordinal) + 1, "df=1e6\n");
                    v["df"] = "1e6";
                    b.AppendLine("analysis HB1 type=hb NumFreqs=2 Tone[1]=RFfreq-df/2 Tone[2]=RFfreq+df/2 MaxMixOrder=7 MaxHarm=5 Tol=1e-6 DriveStepping=IfNecessary");
                    b.AppendLine($"analysis SWD type=parametric_sweep Var=vn Start=0.1 Stop=1 Step=0.1 Inner=HB1");
                    b.AppendLine(stepped);
                    static string At(int m, int n) => $"HB1.V(\"out\",\"({m},{n})\")";
                    b.AppendLine($"measure Pout_W = {string.Join("+", new[] { (1, 0), (0, 1) }.Select(q => $"real(0.5*{At(q.Item1, q.Item2)}*conj(HB1.I(\"IOUT\",\"({q.Item1},{q.Item2})\")))"))}");
                    b.AppendLine("measure Pout_dBm = dBm(Pout_W)");
                    b.AppendLine($"measure IM3L_dBc = dB({At(2, -1)}/{At(1, 0)})");
                    b.AppendLine($"measure IM3U_dBc = dB({At(1, -2)}/{At(0, 1)})");
                    b.AppendLine(DcPower(false).Replace(",0)", ",\"(0,0)\")", StringComparison.Ordinal));
                    b.AppendLine("measure Eff = Pout_W/Pdc_W");
                    b.AppendLine("measure Eff_pct = 100*Eff");
                    return new PlacedCell(bn, "bench", b.ToString(), v) { Files = new Dictionary<string, string> { [bn + ".cdd"] = BenchDisplay.Bias(bn, true, gate) }, Arrange = sheet };
                }
            case "map":
                b.AppendLine(hb);
                b.AppendLine(drive);
                double vg = devs[^1].GateBias;
                b.AppendLine($"analysis SWB type=parametric_sweep Var=Vg_{tag[^1]} Start={N(vg - 0.4)} Stop={N(vg + 0.4)} Step=0.2 Inner=SWD");
                b.AppendLine($"analysis SWS type=parametric_sweep Var=split Start={N(MapSplits[0])} Stop={N(MapSplits[^1])} Step={N(MapSplits[1] - MapSplits[0])} Inner=SWB");
                b.AppendLine($"analysis SWP type=parametric_sweep Var=dph Start={N(MapPhases[0])} Stop={N(MapPhases[^1])} Step={N(MapPhases[1] - MapPhases[0])} Inner=SWS");
                break;
            default:
                b.AppendLine(hb);
                b.AppendLine(drive);
                b.AppendLine($"analysis SWF type=parametric_sweep Var=RFfreq Start={N(fs[0])} Stop={N(fs[^1])} Step={N(fstep)} Inner=SWD");
                break;
        }
        b.AppendLine("measure Pout_W = real(0.5*HB1.V(\"out\",1)*conj(HB1.I(\"IOUT\",1)))");
        b.AppendLine(DcPower(two));
        b.AppendLine("measure Eff = Pout_W/Pdc_W");
        DriveUpMeasures(b, fed ? [("src", z0)] : [.. devs.Select((d, k) => ("s" + tag[k], d.Input.SourceR))]);
        // the output's phasor, for AM-AM and AM-PM read as the evaluator reads them (D-1)
        b.AppendLine("measure Vo_re = real(HB1.V(\"out\",1))");
        b.AppendLine("measure Vo_im = imag(HB1.V(\"out\",1))");
        if (kind == "device")
            for (int k = 0; k < devs.Length; k++)
            {
                // at the first die's drain: the WSProbe's current is the die's, out of it; the generator also feeds the
                // die's own Cds and off-state loss (its harmonic tank is open at the fundamental)
                var d = devs[k];
                string t = tag[k], T = t.ToUpperInvariant();
                double w = d.WidthMm / Dies(s, k);
                string vd = $"HB1.V(\"X1.dd{t}1\",1)", id = $"HB1.I(\"X1.WS{T}1\",1)";
                string y = $"{id}/{vd}" + (d.PerMm.Cds > 0 ? $"+j*2*pi*RFfreq*{N(d.PerMm.Cds * w)}" : "") + (d.PerMm.RoffOhmMm > 0 ? $"+{N(w / d.PerMm.RoffOhmMm)}" : "");
                b.AppendLine($"measure Vd_{t} = mag({vd})");
                b.AppendLine($"measure Id_{t} = mag({id})");
                b.AppendLine($"measure Rgen_{t} = real(1/({y}))");
                b.AppendLine($"measure Xgen_{t} = imag(1/({y}))");
            }
        return new PlacedCell(bn, "bench", b.ToString(), v) { Files = kind == "driveup" ? new Dictionary<string, string> { [bn + ".cdd"] = BenchDisplay.DriveUp(bn) } : kind == "idq" ? new Dictionary<string, string> { [bn + ".cdd"] = BenchDisplay.Bias(bn, false, $"Vg_{tag[0]}") } : [], Arrange = sheet };
    }

    /// <summary>The gate voltages a bias sweep steps through, evenly spaced: from class B to twice the bias chosen with the ideal law, or 0.3 V to either side of a model's own.</summary>
    public static double[] BiasSweep(PlaceSpec s, Level1Device d, bool packaged) =>
        packaged && s.Models is [{ } m, ..] ? Evaluator.Linspace(m.Vgs - 0.3, m.Vgs + 0.3, 5) : Evaluator.Linspace(0, 2 * Math.Max(d.GateBias, 0.05), 5);

    /// <summary>The driver's blocks: its device (one die, fed from VDD), its input (an ideal transformer from 50 Ω to its
    /// source resistance, assumed as the splitter's are, then its match), the absorbing inductance and the interstage with
    /// a DC block in front of the splitter (a ten-thousandth of 50 Ω at the centre).</summary>
    private static IEnumerable<PlacedCell> DriverCells(PlaceSpec s, PlacedDriver drv)
    {
        string nm = s.Name;
        double f0 = s.Problem.Centre;
        var d = drv.Device;
        var (db, dv) = Device($"{nm}_drv_dev", "G D VDD", d, 1, s.Soft, f0, supply: true);
        yield return End(db, $"{nm}_drv_dev", "block", dv) with { Arrange = DeviceSheet };
        var iv = new Dictionary<string, string>();
        var ib = new StringBuilder();
        Chain(ib, [Element.IdealTransformer(Math.Sqrt(50 / Math.Max(d.Input.SourceR, 1e-3))), .. d.Input.Elements], "IN", "G", f0, iv, "");
        yield return End(Prefix(Block($"{nm}_drv_in", "IN G", iv), ib), $"{nm}_drv_in", "block", iv);
        var av = new Dictionary<string, string>();
        var ab = new StringBuilder();
        Branch(ab, drv.Absorb, 1, "D", "0", av, f0);
        yield return End(Prefix(Block($"{nm}_drv_out", "D", av), ab), $"{nm}_drv_out", "block", av) with { Arrange = Sheets.Of([], ("", "", "D", "")) };
        var nv = new Dictionary<string, string>();
        var nb = new StringBuilder();
        Chain(nb, drv.Net.Elements, "D", "nk", f0, nv, "");
        nv["Cbi"] = N(1e4 / (2 * Math.PI * f0 * 50));
        nb.AppendLine("  C:CBI nk IN C=Cbi");
        yield return End(Prefix(Block($"{nm}_inter", "D IN", nv), nb), $"{nm}_inter", "block", nv);
    }

    /// <summary>The lineup bench (DOH-13): the whole amplifier driven at the driver's input from 50 Ω, its available power
    /// the driver's at the rated gate swing times vn², over drive and the band. It reads the load at the contours' plane
    /// (Zt, the voltage over the current into the interstage) beside the output, the supply and the output's phasor.</summary>
    private static PlacedCell LineupBench(PlaceSpec s, PlacedDriver drv, string[] tag, Termination term, string amp, Level1Device[] devs)
    {
        var p = s.Problem;
        string nm = s.Name, bn = $"{nm}_lineup";
        var v = new Dictionary<string, string> { ["RFfreq"] = N(p.Centre), ["vn"] = "1", ["Vdd"] = N(devs[0].Vdd), ["f0"] = N(p.Centre) };
        bool two = TwoRails(p);
        if (two) v["VddP"] = N(devs[1].Vdd);
        for (int k = 0; k < devs.Length; k++) v[$"Vg_{tag[k]}"] = N(devs[k].GateBias);
        v["Vg_drv"] = N(drv.Device.GateBias);
        var b = new StringBuilder();
        b.AppendLine($"; {bn}: the driver and the {(devs.Length == 1 ? "final stage" : "Doherty")} together over drive and the band, written by the PA Designer");
        b.Append(amp);
        foreach (var (k, val) in v) b.AppendLine($"{k}={val}");
        b.AppendLine($"V_1Tone:SRC src 0 Freq=RFfreq V={N(Math.Sqrt(8 * 50 * drv.Device.Input.AvailablePower))}*vn Phase=0 deg Vdc=0");
        b.AppendLine("R:RSRC src rf R=50");
        for (int k = 0; k < devs.Length; k++) b.AppendLine($"Vdc:VG{tag[k].ToUpperInvariant()} vg{tag[k]} 0 Vdc=Vg_{tag[k]}");
        b.AppendLine("Vdc:VGD vgdrv 0 Vdc=Vg_drv");
        Rails(b, two);
        b.AppendLine($"{nm}:X1 rf out {(two ? "vdd vddp" : "vdd")} {string.Join(" ", tag.Select(t => "vg" + t))} vgdrv F=RFfreq");
        b.AppendLine("IProbe:IOUT out o2");
        b.AppendLine($"R:RL o2 {(term.X == 0 ? "0" : "o3")} R={N(term.R)}");
        if (term.X > 0) b.AppendLine($"L:XL o3 0 L={N(term.X)}/(2*pi*f0)");
        else if (term.X < 0) b.AppendLine($"C:XL o3 0 C=1/(2*pi*f0*{N(-term.X)})");
        var fs = s.Frequencies;
        b.AppendLine("analysis HB1 type=hb Tone=RFfreq MaxHarm=6 FFTOverSample=8 Tol=1e-7 DriveStepping=IfNecessary");
        double top = Math.Clamp(drv.TopDrive, 0.05, 1);
        b.AppendLine($"analysis SWD type=parametric_sweep Var=vn Start={N(top / 20)} Stop={N(top)} Step={N(top / 20)} Inner=HB1");
        b.AppendLine($"analysis SWF type=parametric_sweep Var=RFfreq Start={N(fs[0])} Stop={N(fs[^1])} Step={N(fs.Count > 1 ? (fs[^1] - fs[0]) / (fs.Count - 1) : 1)} Inner=SWD");
        b.AppendLine("measure Pout_W = real(0.5*HB1.V(\"out\",1)*conj(HB1.I(\"IOUT\",1)))");
        b.AppendLine(DcPower(two));
        b.AppendLine("measure Eff = Pout_W/Pdc_W");
        DriveUpMeasures(b, ("src", 50));
        b.AppendLine("measure Vo_re = real(HB1.V(\"out\",1))");
        b.AppendLine("measure Vo_im = imag(HB1.V(\"out\",1))");
        b.AppendLine("measure Zt_re = real(HB1.V(\"X1.it\",1)/HB1.I(\"X1.IIS\",1))");
        b.AppendLine("measure Zt_im = imag(HB1.V(\"X1.it\",1)/HB1.I(\"X1.IIS\",1))");
        b.AppendLine("measure Pdrv_W = real(0.5*HB1.V(\"X1.it\",1)*conj(HB1.I(\"X1.IIS\",1)))");
        return new PlacedCell(bn, "bench", b.ToString(), v) { Files = new Dictionary<string, string> { [bn + ".cdd"] = BenchDisplay.DriveUp(bn) }, Arrange = Sheets.Bench(two, "RSRC") };
    }

    internal static StringBuilder Block(string name, string pins, IReadOnlyDictionary<string, string> v, string? parameters = null)
    {
        var b = new StringBuilder();
        b.AppendLine($"define {name} ({pins})");
        if (parameters is not null) b.AppendLine("  " + parameters);
        foreach (var (k, val) in v) b.AppendLine($"  {k}={val}");
        return b;
    }

    private static StringBuilder Prefix(StringBuilder head, StringBuilder body) => head.Append(body);

    internal static PlacedCell End(StringBuilder b, string name, string role, IReadOnlyDictionary<string, string> v)
    {
        b.AppendLine($"end {name}");
        return new PlacedCell(name, role, b.ToString(), v);
    }

    /// <summary>A chain of elements from <paramref name="a"/> to <paramref name="z"/>, each value a named variable. An
    /// empty chain is a short (a 1 µΩ resistor, so the two pins stay two nets).</summary>
    private static void Chain(StringBuilder b, IReadOnlyList<Element> chain, string a, string z, double centre,
        Dictionary<string, string> v, string pre)
    {
        if (chain.Count == 0) { b.AppendLine($"  R:R0 {a} {z} R=1e-6"); return; }
        string at = a;
        for (int i = 0; i < chain.Count; i++)
        {
            var e = chain[i];
            string to = i == chain.Count - 1 ? z : $"{pre}n{i + 1}";
            int j = i + 1;
            switch (e.Kind)
            {
                case ElementKind.Line:
                    v[$"Z{j}"] = N(e.Z0); v[$"E{j}"] = N(e.Degrees); v[$"F{j}"] = N(e.AtFrequency > 0 ? e.AtFrequency : centre);
                    // a line's Q is its loss: θ/(2Q) nepers at its frequency
                    string loss = e.Q > 0 ? $" A={N(8.685889638065035 * e.Degrees * Math.PI / 180 / (2 * e.Q))}" : "";
                    b.AppendLine($"  TLIN:T{j} {at} {to} Z=Z{j} E=E{j} deg F=F{j}{loss}");
                    break;
                case ElementKind.Series:
                    Branch(b, e, j, at, to, v, centre);
                    break;
                case ElementKind.Shunt:
                    Branch(b, e, j, at, "0", v, centre);
                    to = at;
                    if (i == chain.Count - 1) b.AppendLine($"  R:R{j}J {at} {z} R=1e-6");
                    break;
                case ElementKind.Transformer:
                    v[$"N{j}"] = N(e.Ratio);
                    b.AppendLine($"  Transformer:X{j} {at} 0 {to} 0 N=N{j}");
                    break;
                default:
                    throw new ArgumentException($"Place cannot draw '{e.Label}' as parts.");
            }
            at = to;
        }
    }

    /// <summary>A series R, L, C branch between two nets; a missing part is left out, and a branch of none is a short.</summary>
    private static void Branch(StringBuilder b, Element e, int j, string a, string z, Dictionary<string, string> v, double centre)
    {
        var parts = new List<(string Kind, string Name, string Val)>();
        if (e.R > 0) { v[$"R{j}"] = N(e.R); parts.Add(("R", $"R{j}", $"R=R{j}")); }
        if (e.L > 0) { v[$"L{j}"] = N(e.L); parts.Add(("L", $"L{j}", $"L=L{j}")); }
        if (e.C > 0) { v[$"C{j}"] = N(e.C); parts.Add(("C", $"C{j}", $"C=C{j}")); }
        // a shunt inductor to ground would short the supply: it goes to ground through a block (a millionth of its
        // reactance at the centre: a drain tank's reactance is milliohms, so a thousandth already detunes it), as on a board
        else if (z == "0" && e.L > 0) { v[$"Cb{j}"] = N(1e6 / (Math.Pow(2 * Math.PI * centre, 2) * e.L)); parts.Add(("C", $"CB{j}", $"C=Cb{j}")); }
        if (parts.Count == 0) { b.AppendLine($"  R:R{j} {a} {z} R=1e-6"); return; }
        string at = a;
        for (int i = 0; i < parts.Count; i++)
        {
            string to = i == parts.Count - 1 ? z : $"b{j}_{i}";
            b.AppendLine($"  {parts[i].Kind}:{parts[i].Name} {at} {to} {parts[i].Val}");
            at = to;
        }
    }

    /// <summary>The device side of a phase-4 path as parts (<see cref="OutputPath.DeviceSide"/>): Cds, the shunt wires to
    /// Cshunt with the decoupling behind it, the series wires, Cmatch, the lead with its capacitance, a shunt capacitance
    /// at the lead and the bias lines. An inductor's loss is its resistance at the centre (Q). Returns the net it ends on.</summary>
    private static string DeviceSide(StringBuilder b, OutputPath o, double centre, Dictionary<string, string> v)
    {
        double w0 = 2 * Math.PI * centre;
        string Rq(string l) => o.QL > 0 ? $"2*pi*{N(centre)}*({l})/{N(o.QL)}" : "1e-6";
        v["Cds"] = N(o.Cds);
        b.AppendLine("  C:CDS D 0 C=Cds");
        string pad = "D";
        if (o.HasShunt && o.WireM != 0)
        {
            // the wires' mutual inductance: before both, and out of each
            v["Mw"] = N(o.WireM); pad = "dw";
            b.AppendLine("  L:LMW D dw L=Mw");
        }
        if (o.HasShunt)
        {
            v["Lsh"] = N(o.ShuntL); v["Csh"] = N(o.Cshunt);
            b.AppendLine($"  L:LSH {pad} s1 L={(o.WireM != 0 ? "Lsh-Mw" : "Lsh")}");
            b.AppendLine($"  R:RSH s1 s2 R={Rq("Lsh")}");
            b.AppendLine("  C:CSH s2 0 C=Csh");
            if (o.Decoupling.On)
            {
                v["Rdec"] = N(o.Decoupling.TotalR); v["Ldec"] = N(o.Decoupling.TotalL); v["Cdec"] = N(o.Decoupling.C);
                b.AppendLine("  R:RDEC s2 s3 R=max(Rdec,1e-6)");
                b.AppendLine("  L:LDEC s3 s4 L=Ldec");
                b.AppendLine("  C:CDEC s4 0 C=Cdec");
            }
        }
        string at = pad;
        void Series(string name, string l, string to)
        {
            b.AppendLine($"  L:{name} {at} {to}a L={l}{(at == "dw" ? "-Mw" : "")}");
            b.AppendLine($"  R:{name}R {to}a {to} R={Rq(l)}");
            at = to;
        }
        if (o.HasCmatch)
        {
            v["Lser"] = N(o.SeriesL); v["Cmatch"] = N(o.Cmatch); v["Lcm"] = N(o.CmatchL);
            Series("LSER", "Lser", "m1");
            b.AppendLine("  C:CMATCH m1 0 C=Cmatch");
            Series("LCM", "Lcm", "m2");
            v["Llead"] = N(o.LeadL);
        }
        else
        {
            v["Lser"] = N(o.SeriesL);
            v["Llead"] = N(o.LeadL);
            if (o.LeadC <= 0) { Series("LSER", "Lser+Llead", "m2"); goto lead; }
            Series("LSER", "Lser", "m1");
        }
        if (o.LeadC > 0)
        {
            v["Clead"] = N(o.LeadC);
            b.AppendLine($"  C:CL1 {at} 0 C=Clead/2");
            Series("LLEAD", "Llead", "m3");
            b.AppendLine($"  C:CL2 {at} 0 C=Clead/2");
        }
        else Series("LLEAD", "Llead", "m3");
        lead:
        if (o.LeadShuntC > 0) { v["Cpad"] = N(o.LeadShuntC); b.AppendLine($"  C:CPAD {at} 0 C=Cpad"); }
        if (o.Bias.On && o.Bias.Lines > 0) FeedLine(b, v, o.Bias, at, centre);
        _ = w0;
        return at;
    }
}

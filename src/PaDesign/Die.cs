using System.Globalization;
using System.Numerics;
using System.Text;

namespace CircuitRF.PaDesign;

/// <summary>What a die is designed on, from its technology. A number the technology does not state is null and named in
/// <see cref="Missing"/>.</summary>
public sealed record DieProcess
{
    public required string Ref { get; init; }
    /// <summary>The capacitor's density, F/m², and the most it may hold, V.</summary>
    public required double Density { get; init; }
    public double? Volts { get; init; }
    /// <summary>The lines' metal, by its stackup name, and the most current each metre of its width carries, A/m.</summary>
    public required string Metal { get; init; }
    public double? Current { get; init; }
    /// <summary>The least width and spacing of that metal, and its distance from the die's edge, m.</summary>
    public double Least { get; init; } = 5e-6;
    public double Edge { get; init; } = 50e-6;
    /// <summary>The substrate's height, m, and its dielectric constant.</summary>
    public double Height { get; init; } = 100e-6;
    public double Er { get; init; } = 9.7;
    public IReadOnlyList<string> Missing { get; init; } = [];
}

/// <summary>What the series part of a match is made of: a spiral, a line with a capacitor, or a line with an open stub.</summary>
public enum DieMatch { Lumped, Loaded, Distributed }

/// <summary>Where a block of the amplifier is.</summary>
public enum DiePlace { Die, Package, Board }

/// <summary>One part of a die, as circuitRF names it, with its values in base SI.</summary>
public sealed record DiePart(string Block, string Name, string Type, IReadOnlyDictionary<string, double> Values, string Nets, bool Line = false);

/// <summary>A block of a die: its two nets, the end of its cells' names, what it is called with its like in the other path, and the path it is in.</summary>
public sealed record DieBlock(string Block, string A, string B, string Tail, string Group, int Path = 0)
{
    public void Deconstruct(out string block, out string a, out string b, out string tail) => (block, a, b, tail) = (Block, A, B, Tail);
}

/// <summary>One or two paths on a die: the process, the kind of each match, the widths the currents ask for, and every value by name.</summary>
public sealed record DieSpec
{
    public required PlaceSpec Place { get; init; }
    public required DieProcess Process { get; init; }
    public DieMatch Output { get; init; }
    public DieMatch Input { get; init; }
    /// <summary>The blocks that are not on the die, by <see cref="DieBlock.Group"/>: of ideal parts until the die is mounted.</summary>
    public IReadOnlyCollection<string> Off { get; init; } = [];
    /// <summary>The width of the drain feed and of the series part at the output, m.</summary>
    public double FeedW { get; init; } = 20e-6;
    public double SeriesW { get; init; } = 20e-6;
    /// <summary>The width of a Doherty's combiner, which carries its main transistor's supply as well, m; a distributed one is as wide as its impedance asks, and no less.</summary>
    public double CombinerW { get; init; } = 20e-6;
    /// <summary>The most a capacitor of the output holds, V: the supply and the swing at its node.</summary>
    public double OutVolts { get; init; }
    public required IReadOnlyDictionary<string, double> Set { get; init; }
    public IReadOnlyList<DiePad> Pads { get; init; } = [];
    /// <summary>From the middle of a pad with a ground pad on each side to the middle of those, m.</summary>
    public double PadPitch { get; init; } = DieFloor.Pitch;
    /// <summary>The lines between its blocks, as its floor plan has them; null where they are left out of the circuit.</summary>
    public DieWays? Ways { get; init; }
    internal string Node(DieBlock b, bool second) => second ? Ways?.Node($"X_{b.Tail}.2", b.B) ?? b.B : Ways?.Node($"X_{b.Tail}.1", b.A) ?? b.A;
    /// <summary>The sections whose metal is taken from an EM solve (<see cref="DieEm"/>), in place of the parts' own models.</summary>
    public IReadOnlyList<DieSolve> Solves { get; init; } = [];
    /// <summary>The values those sections were solved with, which a rematch keeps near; null where nothing is solved.</summary>
    public IReadOnlyDictionary<string, double>? Around { get; init; }
    /// <summary>Whether it is a Doherty.</summary>
    public bool Two => Place.Problem.Devices.Count > 1;
    public IReadOnlyList<DieBlock> Blocks => Two ? Output != DieMatch.Lumped && Set.GetValueOrDefault("Hm") > 0 ? PaDie.DohertyOfLines : PaDie.DohertyBlocks : PaDie.Blocks;
    public DieBlock Of(string block) => Blocks.FirstOrDefault(b => b.Block == block) ?? throw new ArgumentException($"A die has no block '{block}'.");
    /// <summary>Its transistors: what each is called, its part's name and its two nets.</summary>
    public IReadOnlyList<(string Block, string Name, string Gate, string Drain)> Transistors =>
        Two ? [(PaDie.Transistor, "Q1", "G", "D"), (PaDie.Transistor2, "Q2", "GP", "DP")] : [(PaDie.Transistor, "Q1", "G", "D")];
    public bool On(string block) => !Off.Contains(Blocks.FirstOrDefault(b => b.Block == block)?.Group ?? block);
    /// <summary>The solve a block's metal is in, or null.</summary>
    public DieSolve? Solved(string block) => On(block) ? Solves.FirstOrDefault(e => e.Section.Blocks.Contains(block)) : null;
}

/// <summary>An amplifier on a die, a single path or a Doherty, in the process's own parts: spirals, MIM capacitors, thin-film resistors, lines and ground vias, and
/// transistors that ground their own sources.</summary>
public static class PaDie
{
    public const string InputMatch = "input match", GateFeed = "gate feed", OutputMatch = "output match", DrainFeed = "drain feed", Transistor = "transistor";
    public const string Splitter = "splitter", MainArm = "main arm", PeakingArm = "peaking arm", Isolation = "isolation", Delay = "delay", Combiner = "combiner",
        MainShunt = "main shunt", InputMatch2 = "peaking input match", GateFeed2 = "peaking gate feed", Transistor2 = "peaking transistor";
    /// <summary>The blocks a path is made of, from its input to its output.</summary>
    public static readonly IReadOnlyList<DieBlock> Blocks =
        [new(InputMatch, "RF", "G", "in", InputMatch), new(GateFeed, "G", "VG", "gfeed", GateFeed), new(OutputMatch, "D", "OUT", "out", OutputMatch), new(DrainFeed, "D", "VDD", "dfeed", DrainFeed)];
    /// <summary>A Doherty's: a Wilkinson of two arms with its resistor, the peaking path's delay, each path's match and gate feed, the inverter between the drains, and from
    /// the peaking transistor's drain, where the two meet, the output match and the one drain feed.</summary>
    public static readonly IReadOnlyList<DieBlock> DohertyBlocks =
    [
        new(MainArm, "RF", "SM", "arm", Splitter), new(PeakingArm, "RF", "WP", "arm2", Splitter, 1), new(Isolation, "SM", "WP", "iso", Splitter), new(Delay, "WP", "SP", "delay", Splitter, 1),
        new(InputMatch, "SM", "G", "in", InputMatch), new(InputMatch2, "SP", "GP", "in2", InputMatch, 1), new(GateFeed, "G", "VG", "gfeed", GateFeed), new(GateFeed2, "GP", "VGP", "gfeed2", GateFeed, 1),
        new(Combiner, "D", "DP", "comb", Combiner), new(OutputMatch, "DP", "OUT", "out", OutputMatch), new(DrainFeed, "DP", "VDD", "dfeed", DrainFeed),
    ];
    /// <summary>Where the matches are lines, what resonates the main transistor's capacitance is a block of its own: it has to stand at the drain.</summary>
    public static readonly IReadOnlyList<DieBlock> DohertyOfLines = [.. DohertyBlocks.SelectMany(b => b.Block == Combiner ? new[] { b, new(MainShunt, "D", "DQ", "shunt", Combiner) } : [b])];
    /// <summary>The nets that leave the amplifier.</summary>
    public static readonly string[] Outside = ["RF", "OUT", "VDD", "VG", "VGP"];
    private static bool Supply(string net) => net is "VDD" or "VG" or "VGP";

    /// <summary>The inductance of a supply's wire to the die, H (assumed until the die is mounted).</summary>
    public const double SupplyWire = 1e-9;
    /// <summary>The spacing of a spiral's turns, and the least opening in its middle, m.</summary>
    public const double Spacing = 10e-6, LeastOpening = 50e-6;

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static Dictionary<string, double> V(params (string, double)[] v) => v.ToDictionary(q => q.Item1, q => q.Item2);

    public static string Name(string amp) => amp + "_die";

    /// <summary>The names of the values the blocks named are tuned with. A spiral moves by its opening, off the die by its inductance; solved metal stays, and its capacitors move.</summary>
    public static string[] Tuned(DieSpec s, params string[] blocks) => [.. blocks.SelectMany(b => TunedOf(s, b)).Where(n => s.Set.GetValueOrDefault(n) > 0).Distinct()];

    private static string[] TunedOf(DieSpec s, string block)
    {
        bool on = s.On(block), solved = s.Solved(block) is not null;
        string Series(DieMatch how, string spiral, string line, string henry) => !on ? henry : how == DieMatch.Lumped ? spiral : line;
        switch (block)
        {
            case OutputMatch when solved: return s.Output == DieMatch.Distributed ? ["Cbo", "Cby"] : ["Co", "Cbo"];
            case OutputMatch: return [Series(s.Output, "Do", "Lo", "Hs"), on && s.Output == DieMatch.Distributed ? "So" : "Co"];
            case DrainFeed: return solved ? [] : [Series(s.Output, "Df", "Lf", "Hf")];
            case Combiner when solved: return ["Cm", "Cmb"];
            case MainShunt: return solved ? ["Cmb"] : [Series(s.Output, "Dm", "Lm", "Hm")];
            case Combiner: return [Series(s.Output, "Dc", "Lc", "Hc"), on && s.Output == DieMatch.Distributed ? "Wc" : "", "Cm", .. s.Output == DieMatch.Lumped ? new[] { Series(s.Output, "Dm", "Lm", "Hm") } : []];
            case InputMatch or InputMatch2:
            {
                string n = s.Of(block).Path == 1 ? "2" : "";
                if (solved) return s.Input == DieMatch.Distributed ? ["Cbi" + n, .. n == "" ? new[] { "Cgb" } : []] : ["Ci" + n, "Cbi" + n];
                return [Series(s.Input, "Di", "Li", "Hi") + n, (on && s.Input == DieMatch.Distributed ? "Si" : "Ci") + n];
            }
            case MainArm: return solved ? ["Csi", "Csm"] : on && s.Input == DieMatch.Distributed ? ["La", "Wa"] : [Series(s.Input, "Da", "La", "Ha"), "Csi", "Csm"];
            case PeakingArm: return solved ? ["Csp"] : on && s.Input == DieMatch.Distributed ? ["Lb", "Wb"] : [Series(s.Input, "Db", "Lb", "Hb"), "Csp"];
            case Delay: return solved ? ["Csd"] : on && s.Input == DieMatch.Distributed ? ["Ld", "Wd"] : [Series(s.Input, "Dd", "Ld", "Hd"), "Csd"];
            default: return [];
        }
    }

    /// <summary>The blocks on the output's side of the transistors, or on the input's.</summary>
    public static string[] Side(DieSpec s, bool output) => [.. s.Blocks.Where(b => (b.Group is Combiner or OutputMatch or DrainFeed) == output).Select(b => b.Block)];

    /// <summary>The least width for a current, m, whole micrometres; twice the metal's least where the process states no limit.</summary>
    public static double Width(DieProcess p, double dc, double rfPeak) =>
        Math.Max(2 * p.Least, p.Current is { } a ? Math.Ceiling(1e6 * Math.Sqrt(dc * dc + rfPeak * rfPeak / 2) / a) * 1e-6 : 0);

    /// <summary>Whether a capacitor is drawn as two in series: the process states what one holds, and it is less than this.</summary>
    public static bool InTwo(DieProcess p, double volts) => p.Volts is { } most && volts > most;

    /// <summary>A square spiral's inductance, H, and the frequency its wire is a quarter wave long at, Hz: where to start from, the drawn part's
    /// own model has the last word.</summary>
    public static (double L, double Resonance, double Outer) Spiral(double turns, double opening, double w, double er)
    {
        double outer = opening + 2 * turns * (w + Spacing) - 2 * Spacing, mean = (outer + opening) / 2, fill = (outer - opening) / (outer + opening);
        return (2.34 * 4e-7 * Math.PI * turns * turns * mean / (1 + 2.75 * fill), 299792458 / (4 * 4 * turns * mean * Math.Sqrt((er + 1) / 2)), outer);
    }

    /// <summary>The smallest spiral of an inductance: its turns and its opening, m.</summary>
    public static (double Turns, double Opening) SpiralFor(double l, double w, double er)
    {
        (double Turns, double Opening, double Outer) best = (1.5, LeastOpening, double.PositiveInfinity);
        foreach (double turns in (double[])[1.5, 2.5, 3.5, 4.5, 5.5])
        {
            double low = LeastOpening, high = 1e-3;
            if (Spiral(turns, low, w, er).L > l || Spiral(turns, high, w, er).L < l) continue;
            for (int i = 0; i < 40; i++) { double mid = (low + high) / 2; if (Spiral(turns, mid, w, er).L < l) low = mid; else high = mid; }
            double outer = Spiral(turns, low, w, er).Outer;
            if (outer < best.Outer) best = (turns, low, outer);
        }
        return (best.Turns, best.Opening);
    }

    /// <summary>A capacitor of <paramref name="c"/> farads as the square plates it is drawn as.</summary>
    private static IEnumerable<DiePart> Cap(DieSpec s, string block, string name, double c, string a, string b, double volts)
    {
        if (!s.On(block)) return [new(block, name, "C", V(("C", c)), $"{a} {b}")];
        bool two = InTwo(s.Process, volts);
        double side = Math.Max(10e-6, Math.Round(Math.Sqrt((two ? 2 : 1) * c / s.Process.Density) * 1e7) / 1e7);
        var v = V(("W", side), ("L", side));
        if (!two) return [new(block, name, "MIMCAP", v, $"{a} {b}")];
        return [new(block, name + "a", "MIMCAP", v, $"{a} {name}m"), new(block, name + "b", "MIMCAP", v, $"{name}m {b}")];
    }

    /// <summary>A capacitor to a ground via of its own.</summary>
    private static IEnumerable<DiePart> Grounded(DieSpec s, string block, string name, double c, string a, double volts)
    {
        if (!s.On(block)) return Cap(s, block, name, c, a, "0", volts);
        return [.. Cap(s, block, name, c, a, name + "g", volts), new(block, "G" + name, "VIAGND", V(), $"{name}g 0")];
    }

    /// <summary>A match's series part: a spiral or a line on the die, an inductor off it. The values' names end the same way: <c>o</c> is No, Do and Lo.</summary>
    private static DiePart Series(DieSpec s, string block, DieMatch how, double w, string end, string henry, string nets, string name = "x")
    {
        double Of(string n) => Math.Round(s.Set[n] * 1e7) / 1e7;
        return !s.On(block) ? new(block, "L" + name, "L", V(("L", s.Set[henry])), nets)
            : how == DieMatch.Lumped ? new(block, "L" + name, "SPIRAL", V(("N", s.Set["N" + end]), ("W", w), ("S", Spacing), ("Din", Of("D" + end))), nets)
            : new(block, "T" + name, "MLIN", V(("W", w), ("L", Of("L" + end))), nets, true);
    }

    /// <summary>What a match has across it: an open stub in a distributed one, else a capacitor.</summary>
    private static IEnumerable<DiePart> Across(DieSpec s, string block, DieMatch how, double w, string stub, string c, double volts)
    {
        if (!s.On(block) || how != DieMatch.Distributed) return Grounded(s, block, "Cp", s.Set[c], "m", volts);
        return [new(block, "Ts", "MLIN", V(("W", w), ("L", Math.Round(s.Set[stub] * 1e7) / 1e7)), "m open", true)];
    }

    /// <summary>A line's width for an impedance on the die's substrate, m (Hammerstad's fit, without the metal's thickness).</summary>
    public static double WidthOf(DieProcess p, double z0)
    {
        double a = z0 / 60 * Math.Sqrt((p.Er + 1) / 2) + (p.Er - 1) / (p.Er + 1) * (0.23 + 0.11 / p.Er), u = 8 * Math.Exp(a) / (Math.Exp(2 * a) - 2);
        if (u > 2)
        {
            double b = 377 * Math.PI / (2 * z0 * Math.Sqrt(p.Er));
            u = 2 / Math.PI * (b - 1 - Math.Log(2 * b - 1) + (p.Er - 1) / (2 * p.Er) * (Math.Log(b - 1) + 0.39 - 0.61 / p.Er));
        }
        return Math.Max(2 * p.Least, u * p.Height);
    }

    /// <summary>The parts of a block, between its two nets.</summary>
    public static IReadOnlyList<DiePart> Parts(DieSpec s, string block)
    {
        double Of(string n) => s.Set[n];
        double Wide(string n) => Math.Max(2 * s.Process.Least, Math.Round(s.Set[n] * 1e7) / 1e7);
        double wi = Math.Max(2 * s.Process.Least, 10e-6), vdd = s.Place.Problem.Devices[0].Vdd;
        var (_, a, z, _) = s.Of(block);
        string n = s.Of(block).Path == 1 ? "2" : "";
        // a splitter's or a delay's section: its series part, and a capacitor at each end named; lines alone need none
        IReadOnlyList<DiePart> Section(string end, params (string C, string Net)[] across) => s.On(block) && s.Input == DieMatch.Distributed
            ? [Series(s, block, s.Input, Wide("W" + end), end, "H" + end, $"{a} {z}")]
            : [Series(s, block, s.Input, wi, end, "H" + end, $"{a} {z}"), .. across.SelectMany(q => Grounded(s, block, q.C, Of(q.C), q.Net, 0))];
        switch (block)
        {
            case DrainFeed: return [Series(s, block, s.Output, s.FeedW, "f", "Hf", $"{a} {z}"), .. Grounded(s, block, "Cby", Of("Cby"), z, vdd)];
            case OutputMatch:
                return [Series(s, block, s.Output, s.SeriesW, "o", "Hs", $"{a} m"), .. Across(s, block, s.Output, s.SeriesW, "So", "Co", s.OutVolts), .. Cap(s, block, "Cs", Of("Cbo"), "m", z, s.OutVolts)];
            case InputMatch or InputMatch2:
            {
                bool film = GateFilm(s, n);
                return [.. Cap(s, block, "Cs", Of("Cbi" + n), a, "m", 0), .. Across(s, block, s.Input, 2 * wi, "Si" + n, "Ci" + n, 0),
                    Series(s, block, s.Input, s.Input == DieMatch.Lumped ? wi : 2 * wi, "i" + n, "Hi" + n, film ? "m r" : $"m {z}"), .. film ? new[] { Film(s, block, "Rg", Of("Rg" + n), $"r {z}") } : []];
            }
            case GateFeed or GateFeed2: return [Film(s, block, "Rb", Of("Rb"), $"{a} {z}"), .. Grounded(s, block, "Cby", Of("Cgb"), z, 0)];
            case MainArm: return Section("a", ("Csi", a), ("Csm", z));
            case PeakingArm: return Section("b", ("Csp", z));
            case Delay: return Section("d", ("Csd", z));
            case Isolation: return [Film(s, block, "Ri", Of("Ri"), $"{a} {z}")];
            case Combiner:
            {
                // the main transistor's own capacitance is the inverter's first capacitor: what it lacks is drawn, and what it has too much is resonated
                List<DiePart> parts = [Series(s, block, s.Output, s.On(block) && s.Output == DieMatch.Distributed ? Math.Max(s.CombinerW, Wide("Wc")) : s.CombinerW, "c", "Hc", $"{a} {z}")];
                if (s.Set.GetValueOrDefault("Cm") > 0) parts.AddRange(Grounded(s, block, "Cm", Of("Cm"), a, 2 * vdd));
                else if (s.Output == DieMatch.Lumped && s.Set.ContainsKey("Hm")) { parts.Add(Series(s, block, s.Output, s.CombinerW, "m", "Hm", $"{a} q", "m")); parts.AddRange(Grounded(s, block, "Cmb", Of("Cmb"), "q", vdd)); }
                return parts;
            }
            case MainShunt: return [Series(s, block, s.Output, s.CombinerW, "m", "Hm", $"{a} {z}", "m"), .. Grounded(s, block, "Cmb", Of("Cmb"), z, vdd)];
            default: throw new ArgumentException($"A die has no block '{block}'.");
        }
    }

    /// <summary>Ohms of one square of the film.</summary>
    public const string Sheet = "Rs";
    /// <summary>The widest film resistor: one fed at its middle is no resistor far from there.</summary>
    private const double WidestFilm = 200e-6;
    /// <summary>Whether the gate resistor can be a film; one of too few ohms is left out.</summary>
    public static bool GateFilm(DieSpec s, string path = "") => !s.On(InputMatch) || s.Set["Rg" + path] >= SmallestFilm(s) * (1 - 1e-9);
    /// <summary>The fewest ohms a gate's film resistor has.</summary>
    public static double SmallestFilm(DieSpec s) => 10e-6 * s.Set[Sheet] / WidestFilm;
    private static DiePart Film(DieSpec s, string block, string name, double ohm, string nets)
    {
        if (!s.On(block)) return new(block, name, "R", V(("R", ohm)), nets);
        // as wide as it is long asks for less than a square
        double squares = ohm / s.Set[Sheet];
        double w = squares >= 1 ? 10e-6 : 1e-6 * Math.Ceiling(10 / squares);
        return new(block, name, "TFR", V(("N", 1), ("W", w), ("L", Math.Max(1, Math.Round(squares * w * 1e7)) / 1e7)), nets);
    }

    internal static string Row(DieSpec s, DiePart q)
    {
        bool drawn = q.Type is not ("L" or "C" or "R");
        return $"  {q.Type}:{q.Name} {q.Nets}{string.Concat(q.Values.Select(v => $" {v.Key}={(!drawn || v.Key == "N" ? N(v.Value) : N(Math.Round(v.Value * 1e6, 4)) + "um")}"))}{(q.Line ? $" SignalLayer=\"{s.Process.Metal}\"" : "")}\n";
    }

    /// <summary>One block as a cell.</summary>
    public static PlacedCell Block(DieSpec s, string block, string? name = null)
    {
        var (_, a, z, tail) = s.Of(block);
        name ??= $"{Name(s.Place.Name)}_{tail}";
        return new(name, "die", $"define {name} ({a} {z})\n{string.Concat(Parts(s, block).Select(q => Row(s, q)))}end {name}\n", new Dictionary<string, string>());
    }

    /// <summary>The transistors on the die: the model, its source on the ground vias it draws itself; without a model the level-1 device. Their cells, and their rows.</summary>
    private static (IReadOnlyList<PlacedCell> Cells, string Rows) Devices(DieSpec s, string name)
    {
        var p = s.Place;
        List<PlacedCell> cells = [];
        string rows = "";
        foreach (var ((_, q, g, d), k) in s.Transistors.Select((t, k) => (t, k)))
        {
            if (p.Models is { } m) { rows += $"  ComposedFET:{q} {g} {d} 0 tj{(k > 0 ? "2" : "")} File=\"{m[k].File}\" {m[k].Size} SelfHeating=Heat\n"; continue; }
            string cell = name + "_dev" + (k > 0 ? "2" : "");
            var (b, v) = Placement.Device(cell, $"{g} {d}", (Level1Device)p.Problem.Devices[k], 1, p.Soft, p.Problem.Centre, false);
            cells.Add(Placement.End(b, cell, "block", v));
            rows += $"  {cell}:{q} {g} {d} F=F\n";
        }
        return (cells, rows);
    }

    /// <summary>The nets that leave the die: each block's own end, and what a block off the die shares with it.</summary>
    public static IReadOnlyList<string> Pins(DieSpec s)
    {
        HashSet<string> on = [.. s.Blocks.Where(b => s.On(b.Block)).SelectMany(b => (string[])[b.A, b.B]), .. s.Transistors.SelectMany(t => (string[])[t.Gate, t.Drain])];
        return [.. s.Blocks.Where(b => s.On(b.Block)).SelectMany(b => (string[])[b.A, b.B]).Where(Outside.Contains)
            .Concat(s.Blocks.Where(b => !s.On(b.Block)).SelectMany(b => (string[])[b.A, b.B]).Where(on.Contains)).Distinct()];
    }

    /// <summary>What pad <paramref name="k"/> is made of: itself, and for a probe a ground pad on each side of it (<c>Row</c> −1 and 1) on a via; a ground pad has a via too.</summary>
    public static IReadOnlyList<(string Name, string Net, int Row, bool Via, string Line)> PadParts(DieSpec s, int k)
    {
        var p = s.Pads[k];
        int same = s.Pads.Take(k).Count(q => q.Net == p.Net);
        string name = "P" + p.Net + (same > 0 ? $"_{same + 1}" : ""), size = N(Math.Round(p.Size * 1e6, 4)) + "um";
        (string, string, int, bool, string) Pad(string n, string net, int row) => (n, net, row, false, $"  BONDPAD:{n} {net} W={size} L={size} SignalLayer=\"{s.Process.Metal}\"\n");
        (string, string, int, bool, string) Via(string n, string net, int row) => (n, net, row, true, $"  VIAGND:{n} {net} 0\n");
        if (p.Net == DiePad.Ground) return [Pad(name, name.ToLowerInvariant(), 0), Via("V" + name, name.ToLowerInvariant(), 0)];
        if (p.Net == DiePad.Unused) return [Pad(name, name.ToLowerInvariant(), 0)];
        if (!p.Probe) return [Pad(name, p.Net, 0)];
        string g = name.ToLowerInvariant();
        return [Pad(name, p.Net, 0), Pad(name + "a", g + "a", -1), Via("V" + name + "a", g + "a", -1), Pad(name + "b", g + "b", 1), Via("V" + name + "b", g + "b", 1)];
    }

    /// <summary>The lines between the blocks, on the nets asked for.</summary>
    private static string WayRows(DieSpec s, Func<string, bool> on, Func<string, string> node, string tag = "") =>
        string.Concat((s.Ways?.Lines ?? []).Where(w => on(w.Net)).Select(w => Row(s, new("", w.Name + tag, "MLIN", V(("W", w.W), ("L", w.L)), $"{node(w.A)} {node(w.B)}", true))));

    /// <summary>The supplies' pins of the amplifier the die is in, and their wires to it.</summary>
    private static (string Pins, string Wires) Supplies(DieSpec s)
    {
        string[] gates = s.Two ? ["VG", "VGP"] : ["VG"];
        return ("RF OUT VDD " + string.Join(" ", gates), $"  L:LVD VDD vd L={N(SupplyWire)}\n{string.Concat(gates.Select(g => $"  L:L{g} {g} {g.ToLowerInvariant()} L={N(SupplyWire)}\n"))}");
    }
    private static string Wired(string net) => net == "VDD" ? "vd" : Supply(net) ? net.ToLowerInvariant() : net;

    /// <summary>The die's blocks, the die, the die on its supplies' wires with what is off it, and its drive-up bench.</summary>
    /// <param name="floor">Where everything stands, for the blocks' layouts and the die's; null for the schematics alone.</param>
    /// <param name="keep">What of the die's own layout is kept when it was changed since it was placed (<c>derive.keep</c>).</param>
    public static IReadOnlyList<PlacedCell> Cells(DieSpec s, DieFloor? floor = null, FloorLayers? layers = null, string keep = "changes")
    {
        if (floor is not null) s = s with { Ways = floor.Ways };
        string name = Name(s.Place.Name), amp = name + "amp", f = N(s.Place.Problem.Centre);
        var none = new Dictionary<string, string>();
        var blocks = s.Blocks.ToDictionary(b => b.Block, b => Block(s, b.Block));
        string Of(bool on, Func<string, string> net) => string.Concat(s.Blocks.Where(b => s.On(b.Block) == on).Select(b => $"  {blocks[b.Block].Name}:X_{b.Tail} {net(s.Node(b, false))} {net(s.Node(b, true))}\n"));
        var (devices, rows) = Devices(s, name);
        string pins = string.Join(" ", Pins(s));
        string inside = string.Concat(blocks.Where(b => s.On(b.Key)).Select(b => b.Value.Cnl)) + string.Concat(devices.Select(d => d.Cnl)), outside = string.Concat(blocks.Where(b => !s.On(b.Key)).Select(b => b.Value.Cnl));
        string die = $"define {name} ({pins})\n  parameters F={f} Heat=1\n{Of(true, n => n)}{WayRows(s, _ => true, n => n)}{rows}{string.Concat(s.Pads.SelectMany((_, k) => PadParts(s, k)).Select(p => p.Line))}end {name}\n";
        var (outer, wires) = Supplies(s);
        string on = $"define {amp} ({outer})\n  parameters F={f} Heat=1\n{wires}"
            + $"  {name}:X1 {string.Join(" ", Pins(s).Select(Wired))} F=F Heat=Heat\n{Of(false, Wired)}end {amp}\n";
        string whole = inside + die + outside + on;
        var bench = Placement.DriveUpAround(s.Place, amp, whole, name + "_driveup")!;
        List<PlacedCell> cells = [.. blocks.Select(b => s.On(b.Key) ? b.Value : b.Value with { Role = "block" }), .. devices.Select(d => d with { Values = none })];
        var whole1 = new PlacedCell(name, "die", inside + die, none);
        if (floor is not null && layers is not null)
        {
            cells = [.. cells.Select(c => floor.Laid.Values.FirstOrDefault(l => blocks[l.Block].Name == c.Name) is { } l && s.On(l.Block)
                ? DieFloor.Drawn(c, layers, l.Place.Select(q => (q.Part, q.At)), l.Joins.Select((j, k) => ($"{j.Net}.{l.Joins.Take(k).Count(o => o.Net == j.Net)}", j.Box)), [l.A, l.B], null, keep == "nothing" ? keep : "changes") : c)];
            // a level-1 device has no layout, and a die without its transistor is none
            if (s.Place.Models is not null)
                whole1 = DieFloor.Drawn(whole1, layers, floor.Blocks.Select(b => (Part(s, b.Key), b.Value.At)).Concat(floor.Ways.Lines.Select(w => (w.Name, w.At))).Concat(floor.Pads.Select(p => (p.Name, p.At))), floor.Routes, floor.Pins, floor.Die, keep);
        }
        cells.AddRange([whole1, new(amp, "amplifier", whole, none), bench]);
        return [.. cells.Select(c => c with { Cnl = s.Place.Warm(c.Cnl) })];
    }

    /// <summary>What a block or a transistor is called in the die's schematic.</summary>
    public static string Part(DieSpec s, string block) => s.Transistors.FirstOrDefault(t => t.Block == block).Name ?? "X_" + s.Of(block).Tail;

    /// <summary>A solve's port on a transistor's pin, as the net it is on: <c>Q1.1</c> is the first one's gate.</summary>
    private static string? PinNet(DieSpec s, string port) => s.Transistors.Where(t => port.StartsWith(t.Name + ".", StringComparison.Ordinal)).Select(t => port.EndsWith(".1", StringComparison.Ordinal) ? t.Gate : t.Drain).FirstOrDefault();

    /// <summary>The die with its solved sections (<see cref="DieSpec.Solves"/>) in place of their parts' models, the same on its supplies' wires, and its
    /// drive-up bench with <paramref name="harmonics"/> harmonics. Leaves first, the bench last.</summary>
    public static IReadOnlyList<PlacedCell> OnEm(DieSpec s, int harmonics)
    {
        string own = Name(s.Place.Name), name = own + "_em", amp = own + "amp_em", f = N(s.Place.Problem.Centre);
        var none = new Dictionary<string, string>();
        string[] transistors = [.. s.Transistors.SelectMany(t => (string[])[t.Gate, t.Drain])];
        DieSolve? Solved(string net) => s.Solves.FirstOrDefault(e => s.Blocks.Any(b => e.Section.Blocks.Contains(b.Block) && (b.A == net || b.B == net)));
        // a transistor's pin that is a pad too is two ports of the solve
        string Pin(string n) => transistors.Contains(n) && Solved(n) is not null ? n + "x" : n;
        string Instance(DieBlock b, Func<string, string> net) => $"  {own}_{b.Tail}:X_{b.Tail} {net(s.Node(b, false))} {net(s.Node(b, true))}\n";
        var left = s.Blocks.Where(b => s.Solved(b.Block) is null).ToDictionary(b => b.Block, b => Block(s, b.Block));
        var (devices, rows) = Devices(s, own);
        string inside = string.Concat(left.Where(b => s.On(b.Key)).Select(b => b.Value.Cnl)) + string.Concat(devices.Select(d => d.Cnl)), outside = string.Concat(left.Where(b => !s.On(b.Key)).Select(b => b.Value.Cnl));
        string body = string.Concat(s.Solves.Select(e => DieEm.Rows(s, e, n => PinNet(s, n) ?? Pin(n))))
            + string.Concat(s.Blocks.Where(b => s.On(b.Block) && left.ContainsKey(b.Block)).Select(b => Instance(b, n => n))) + WayRows(s, n => Solved(n) is null, n => n) + rows
            + string.Concat(s.Pads.SelectMany((p, k) => Solved(p.Net) is null ? PadParts(s, k) : []).Select(p => p.Line));
        string die = $"define {name} ({string.Join(" ", Pins(s).Select(Pin))})\n  parameters F={f} Heat=1\n{body}end {name}\n";
        var (outer, wires) = Supplies(s);
        string on = $"define {amp} ({outer})\n  parameters F={f} Heat=1\n{wires}"
            + $"  {name}:X1 {string.Join(" ", Pins(s).Select(Wired))} F=F Heat=Heat\n{string.Concat(s.Blocks.Where(b => !s.On(b.Block)).Select(b => Instance(b, Wired)))}end {amp}\n";
        string whole = inside + die + outside + on;
        var bench = Placement.DriveUpAround(s.Place, amp, whole, name + "_driveup")!;
        bench = bench with { Cnl = System.Text.RegularExpressions.Regex.Replace(bench.Cnl, @"\bMaxHarm=\d+", $"MaxHarm={harmonics}") };
        return [.. new PlacedCell[] { new(name, "die", inside + die, none), new(amp, "amplifier", whole, none), bench }.Select(c => c with { Cnl = s.Place.Warm(c.Cnl) })];
    }

    /// <summary>The nets one side's network is seen from, in the order of <see cref="Alone"/>'s ports: each drain and the load, or the source and each gate.</summary>
    public static string[] Ports(DieSpec s, bool output) => output ? [.. s.Transistors.Select(t => t.Drain), "OUT"] : ["RF", .. s.Transistors.Select(t => t.Gate)];

    /// <summary>Some of the blocks alone, <paramref name="sets"/> of them side by side, each with a port of 50 Ω on every net of <paramref name="ports"/> and its supplies on
    /// their wires. Blocks that are solved are taken from their solve.</summary>
    /// <param name="sweeps">The frequencies, Hz: first, last and how many, of each part of the sweep.</param>
    public static string Alone(DieSpec s, IReadOnlyList<string> mine, IReadOnlyList<string> ports, IReadOnlyList<IReadOnlyDictionary<string, double>> sets, params (double Low, double High, int Points)[] sweeps)
    {
        StringBuilder cells = new(), rows = new();
        int pad = 0;
        HashSet<string> nets = [.. mine.Select(s.Of).SelectMany(b => (string[])[b.A, b.B])];
        for (int k = 0; k < sets.Count; k++)
        {
            var one = s with { Set = sets[k] };
            var solve = mine.Select(one.Solved).FirstOrDefault(e => e is not null);
            string At(string net) => $"n{k}_{net}";
            // the pin's own pad is another port of the solve, for a feed that is off the die
            string Node(string port) => PinNet(s, port) is { } net ? At(net) : s.Transistors.Any(t => t.Gate == port || t.Drain == port) ? At(port) + "x" : At(port.Replace('.', '_').Replace('/', '_'));
            if (solve is not null)
            {
                rows.Append(DieEm.Rows(one, solve, Node, $"_{k}"));
                // of a solve of the whole die, the other side as an amplifier has it
                foreach (string port in solve.Ports.Where(q => !q.Contains('/') && !nets.Contains(PinNet(s, q) ?? q)))
                    rows.Append(Supply(port) ? $"L:LZ{k}{port} {Node(port)} 0 L={N(SupplyWire)}\n" : $"R:RZ{k}{port.Replace('.', '_')} {Node(port)} 0 R={(PinNet(s, port) is null ? 50 : port.EndsWith(".1", StringComparison.Ordinal) ? 5 : 20)}\n");
            }
            foreach (var b in mine.Where(b => one.Solved(b) is null).Select(s.Of))
            {
                cells.Append(Block(one, b.Block, $"b{k}_{b.Tail}").Cnl);
                string Joined(string net) => solve is not null && solve.Ports.Contains(net) ? Node(net) : At(net);
                rows.Append($"b{k}_{b.Tail}:X{b.Tail}{k} {Joined(one.Node(b, false))} {Joined(one.Node(b, true))}\n");
            }
            rows.Append(WayRows(one, n => nets.Contains(n) && !(solve is not null && solve.Section.Blocks.Select(s.Of).Any(b => b.A == n || b.B == n)), At, $"_{k}"));
            foreach (var p in s.Pads.Where(p => solve is null && nets.Contains(p.Net)))
                rows.Append($"BONDPAD:B{k}{p.Net}{pad++} {At(p.Net)} W={N(p.Size)} L={N(p.Size)} SignalLayer=\"{s.Process.Metal}\"\n");
            foreach (string net in nets.Where(Supply)) rows.Append($"L:LW{k}{net} {At(net)} 0 L={N(SupplyWire)}\n");
            foreach (var (net, j) in ports.Select((n, j) => (n, k * ports.Count + j + 1))) rows.Append($"Port:P{j} {At(net)} 0 Num={j} Z=50 Ohm\n");
        }
        return $"{cells}{rows}{Sweep(sweeps)}";
    }

    /// <summary>One analysis over every part of a sweep: lines of one name are one analysis.</summary>
    private static string Sweep(IReadOnlyList<(double Low, double High, int Points)> at) =>
        string.Concat(at.Select(q => $"analysis SP1 type=sparam start={N(q.Low)} stop={N(q.High)} npts={q.Points}\n"));

    /// <summary>A two-port's chain matrix from its scattering parameters at 50 Ω.</summary>
    public static Abcd Chain(Complex s11, Complex s12, Complex s21, Complex s22)
    {
        var d = 2 * s21;
        return new(((1 + s11) * (1 - s22) + s12 * s21) / d, 50 * ((1 + s11) * (1 + s22) - s12 * s21) / d,
                   ((1 - s11) * (1 - s22) - s12 * s21) / d / 50, ((1 - s11) * (1 + s22) + s12 * s21) / d);
    }

    /// <summary>What a two-port shows its first port with <paramref name="z"/> at its second, and the share of the power into it that arrives there.</summary>
    public static (Complex Z, double Through) Into(Abcd m, Complex z)
    {
        Complex v = m.A * z + m.B, i = m.C * z + m.D;
        return (v / i, z.Real / (v * Complex.Conjugate(i)).Real);
    }

    /// <summary>A design's devices with their own output capacitance, F, which a phase-4 design has in its network and a die has in its transistors.</summary>
    public static PaProblem Whole(PaProblem p, IReadOnlyList<double> cds) =>
        p with { Devices = [.. p.Devices.Cast<Level1Device>().Select((d, k) => d with { PerMm = d.PerMm with { Cds = cds[k] / d.WidthMm } })] };

    /// <summary>What loads a device's generator inside the device, F.</summary>
    public static double Inside(IDevice d) => d is Level1Device q ? q.Cds + q.Cgd : 0;

    /// <summary>The load the output network must show the drain pin at <paramref name="f"/>, Ω: what the design asks of the generator at the
    /// centre, with the device's own capacitance taken off at each frequency.</summary>
    public static Complex Wanted(PaProblem p, double f) => 1 / (1 / p.Network.At(p.Centre).Z[0, 0] - new Complex(0, 2 * Math.PI * f * Inside(p.Devices[0])));

    /// <summary>How far a load is from the one wanted, as the reflection between them (zero where they are equal): its VSWR is (1+|s|)/(1−|s|).</summary>
    public static Complex Between(Complex z, Complex wanted) => (z - wanted) / (z + Complex.Conjugate(wanted));

    /// <summary>What the transistors' generators see through an output network, and the voltage across the load for each ampere of theirs, from the network's scattering
    /// parameters at 50 Ω, a port a drain and the load last.</summary>
    /// <param name="inside">The capacitance across each generator, F.</param>
    public static NetworkPoint Seen(Complex[,] s, double f, IReadOnlyList<double> inside)
    {
        int n = s.GetLength(0) - 1;
        // v = 50·(1 + S)·a', i = (1 − S)·a' with a' = a/√50, and the capacitance takes its own share of the current
        var i = new Complex[n, n];
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
            {
                Complex own = r == c ? 1 : 0;
                i[r, c] = own - s[r, c] + new Complex(0, 2 * Math.PI * f * inside[r]) * 50 * (own + s[r, c]);
            }
        var lu = new ComplexLu(i);
        var z = new Complex[n, n];
        var t = new Complex[n];
        for (int k = 0; k < n; k++)
        {
            var unit = new Complex[n];
            unit[k] = 1;
            var a = lu.Solve(unit);
            for (int r = 0; r < n; r++) { z[r, k] = 50 * a[r]; for (int c = 0; c < n; c++) z[r, k] += 50 * s[r, c] * a[c]; }
            for (int c = 0; c < n; c++) t[k] += 50 * s[n, c] * a[c];
        }
        return new(z, t, 1 / 50.0);
    }

    /// <summary>What a Doherty asks its output network to show: the main generator where the peaking one turns on, and both at the peak, Ω; and the peaking current over the main's there.</summary>
    public static (double Break, double Main, double Peaking, double Ratio, double TurnOn) Wanted(PaProblem p)
    {
        var (m, k) = (p.Devices[0], p.Devices[1]);
        double main = m.SwingLimit / m.PeakCurrent, on = Math.Max(0.05, p.Drives[1].TurnOn);
        return (main / on, main, k.SwingLimit / k.PeakCurrent, k.PeakCurrent / m.PeakCurrent, on);
    }

    /// <summary>A Doherty's loads on a network against those wanted, as reflections between them: the main's where the peaking one turns on, then both at the peak with the
    /// peaking current's phase behind the main's that suits them best, degrees; and the share of the generators' power that reaches the load at both.</summary>
    public static (Complex Break, Complex Main, Complex Peaking, double LagDeg, double ThroughBreak, double ThroughPeak) Loads(NetworkPoint n, PaProblem p)
    {
        var w = Wanted(p);
        (Complex M, Complex P) At(double lag)
        {
            var i = Complex.FromPolarCoordinates(w.Ratio, -lag * Math.PI / 180);
            return (Between(n.Z[0, 0] + n.Z[0, 1] * i, w.Main), Between(n.Z[1, 1] + n.Z[1, 0] / i, w.Peaking));
        }
        double Miss(double lag) { var (m, k) = At(lag); return m.Real * m.Real + m.Imaginary * m.Imaginary + k.Real * k.Real + k.Imaginary * k.Imaginary; }
        double best = Enumerable.Range(0, 72).Select(k => 5.0 * k).MinBy(Miss);
        for (double step = 2.5; step > 0.01; step /= 2) best = new[] { best - step, best, best + step }.MinBy(Miss);
        var (main, peaking) = At(best);
        double Through(Complex ip)
        {
            Complex v1 = n.Z[0, 0] + n.Z[0, 1] * ip, v2 = n.Z[1, 0] + n.Z[1, 1] * ip, o = n.T[0] + n.T[1] * ip;
            return o.Magnitude * o.Magnitude * n.LoadConductance / (v1 + v2 * Complex.Conjugate(ip)).Real;
        }
        return (Between(n.Z[0, 0], w.Break), main, peaking, best, Through(0), Through(Complex.FromPolarCoordinates(w.Ratio, -best * Math.PI / 180)));
    }

    /// <summary>The problem on the die's own output network, its scattering parameters at each solved frequency; a Doherty's peaking current lags as suits it at the
    /// centre and, in a straight line between them, at the band's ends.</summary>
    public static PaProblem On(PaProblem p, double low, double high, Func<double, Complex[,]> output)
    {
        var net = new PinNetwork(p.Devices.Count, f => Seen(output(f), f, new double[p.Devices.Count]));
        if (p.Devices.Count == 1) return p with { Network = net };
        double[] inside = [.. p.Devices.Select(Inside)];
        double[] fs = [low, p.Centre, high], wanted = [.. fs.Select(f => Loads(Seen(output(f), f, inside), p).LagDeg)], lag = [.. wanted];
        PaProblem With() => p with { Network = net, Drives = [p.Drives[0], p.Drives[1] with { PhaseDeg = lag[1], PhaseScales = false, PhaseSlopeDeg = Math.IEEERemainder(lag[2] - lag[0], 360) / ((high - low) / p.Centre) }] };
        // the currents' phase is the drives' and what each gate turns it by
        for (int round = 0; round < 3; round++)
        {
            var grid = Evaluator.Solve(With(), fs, [0.5, 0.75, 1]);
            for (int k = 0; k < 3; k++) lag[k] += Math.IEEERemainder(wanted[k] + (grid.Current[grid.Index(k, 2) * 2 + 1] / grid.Current[grid.Index(k, 2) * 2]).Phase * 180 / Math.PI, 360);
        }
        return With();
    }

    private sealed class PinNetwork(int ports, Func<double, NetworkPoint> at) : INetwork
    {
        public int Ports => ports;
        public NetworkPoint At(double f) => at(f);
    }
}

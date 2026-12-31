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
    public IReadOnlyList<string> Missing { get; init; } = [];
}

/// <summary>What the series part of a match is made of: a spiral, a line with a capacitor, or a line with an open stub.</summary>
public enum DieMatch { Lumped, Loaded, Distributed }

/// <summary>Where a block of the amplifier is.</summary>
public enum DiePlace { Die, Package, Board }

/// <summary>One part of a die, as circuitRF names it, with its values in base SI.</summary>
public sealed record DiePart(string Block, string Name, string Type, IReadOnlyDictionary<string, double> Values, string Nets, bool Line = false);

/// <summary>One path on a die: the process, the kind of each match, the widths the currents ask for, and every value by name.</summary>
public sealed record DieSpec
{
    public required PlaceSpec Place { get; init; }
    public required DieProcess Process { get; init; }
    public DieMatch Output { get; init; }
    public DieMatch Input { get; init; }
    /// <summary>The blocks that are not on the die (<see cref="PaDie.Blocks"/>): of ideal parts until the die is mounted.</summary>
    public IReadOnlyCollection<string> Off { get; init; } = [];
    /// <summary>The width of the drain feed and of the series part at the output, m.</summary>
    public double FeedW { get; init; } = 20e-6;
    public double SeriesW { get; init; } = 20e-6;
    /// <summary>The most a capacitor of the output holds, V: the supply and the swing at its node.</summary>
    public double OutVolts { get; init; }
    public required IReadOnlyDictionary<string, double> Set { get; init; }
    public IReadOnlyList<DiePad> Pads { get; init; } = [];
    /// <summary>The sections whose metal is taken from an EM solve (<see cref="DieEm"/>), in place of the parts' own models.</summary>
    public IReadOnlyList<DieSolve> Solves { get; init; } = [];
    public bool On(string block) => !Off.Contains(block);
    /// <summary>The solve a block's metal is in, or null.</summary>
    public DieSolve? Solved(string block) => On(block) ? Solves.FirstOrDefault(e => e.Section.Blocks.Contains(block)) : null;
}

/// <summary>A single path on a die, in the process's own parts: spirals, MIM capacitors, thin-film resistors, lines and ground vias, and a
/// transistor that grounds its own source.</summary>
public static class PaDie
{
    public const string InputMatch = "input match", GateFeed = "gate feed", OutputMatch = "output match", DrainFeed = "drain feed", Transistor = "transistor";
    /// <summary>The blocks a path is made of, from its input to its output, with their two nets and the end of their cells' names.</summary>
    public static readonly IReadOnlyList<(string Block, string A, string B, string Tail)> Blocks =
        [(InputMatch, "RF", "G", "in"), (GateFeed, "G", "VG", "gfeed"), (OutputMatch, "D", "OUT", "out"), (DrainFeed, "D", "VDD", "dfeed")];

    /// <summary>The inductance of a supply's wire to the die, H (assumed until the die is mounted).</summary>
    public const double SupplyWire = 1e-9;
    /// <summary>The spacing of a spiral's turns, and the least opening in its middle, m.</summary>
    public const double Spacing = 10e-6, LeastOpening = 50e-6;

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static Dictionary<string, double> V(params (string, double)[] v) => v.ToDictionary(q => q.Item1, q => q.Item2);

    public static string Name(string amp) => amp + "_die";

    /// <summary>The names of the values a match is tuned with. A spiral moves by its opening, off the die by its inductance; solved metal stays, and its capacitors move.</summary>
    public static string[] Tuned(DieSpec s, bool output) => s.Solved(output ? OutputMatch : InputMatch) is not null
        ? output ? s.Output == DieMatch.Distributed ? ["Cbo", "Cby"] : ["Co", "Cbo"] : s.Input == DieMatch.Distributed ? ["Cbi", "Cgb"] : ["Ci", "Cbi"]
        : output
        ? [!s.On(OutputMatch) ? "Hs" : s.Output == DieMatch.Lumped ? "Do" : "Lo", s.On(OutputMatch) && s.Output == DieMatch.Distributed ? "So" : "Co",
           !s.On(DrainFeed) ? "Hf" : s.Output == DieMatch.Lumped ? "Df" : "Lf"]
        : [!s.On(InputMatch) ? "Hi" : s.Input == DieMatch.Lumped ? "Di" : "Li", s.On(InputMatch) && s.Input == DieMatch.Distributed ? "Si" : "Ci"];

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

    /// <summary>A match's series part: a spiral or a line on the die, an inductor off it.</summary>
    private static DiePart Series(DieSpec s, string block, DieMatch how, double w, (string Turns, string Opening, string Length, string Henry) names, string nets)
    {
        double Of(string n) => Math.Round(s.Set[n] * 1e7) / 1e7;
        return !s.On(block) ? new(block, "Lx", "L", V(("L", s.Set[names.Henry])), nets)
            : how == DieMatch.Lumped ? new(block, "Lx", "SPIRAL", V(("N", s.Set[names.Turns]), ("W", w), ("S", Spacing), ("Din", Of(names.Opening))), nets)
            : new(block, "Tx", "MLIN", V(("W", w), ("L", Of(names.Length))), nets, true);
    }

    /// <summary>What a match has across it: an open stub in a distributed one, else a capacitor.</summary>
    private static IEnumerable<DiePart> Across(DieSpec s, string block, DieMatch how, double w, string stub, string c, double volts)
    {
        if (!s.On(block) || how != DieMatch.Distributed) return Grounded(s, block, "Cp", s.Set[c], "m", volts);
        return [new(block, "Ts", "MLIN", V(("W", w), ("L", Math.Round(s.Set[stub] * 1e7) / 1e7)), "m open", true)];
    }

    /// <summary>The parts of a block, between its two nets.</summary>
    public static IReadOnlyList<DiePart> Parts(DieSpec s, string block)
    {
        double Of(string n) => s.Set[n];
        double wi = Math.Max(2 * s.Process.Least, 10e-6);
        return block switch
        {
            DrainFeed => [Series(s, block, s.Output, s.FeedW, ("Nf", "Df", "Lf", "Hf"), "D VDD"), .. Grounded(s, block, "Cby", Of("Cby"), "VDD", s.Place.Problem.Devices[0].Vdd)],
            OutputMatch => [Series(s, block, s.Output, s.SeriesW, ("No", "Do", "Lo", "Hs"), "D m"),
                .. Across(s, block, s.Output, s.SeriesW, "So", "Co", s.OutVolts),
                .. Cap(s, block, "Cs", Of("Cbo"), "m", "OUT", s.OutVolts)],
            InputMatch => [.. Cap(s, block, "Cs", Of("Cbi"), "RF", "m", 0),
                .. Across(s, block, s.Input, 2 * wi, "Si", "Ci", 0),
                Series(s, block, s.Input, s.Input == DieMatch.Lumped ? wi : 2 * wi, ("Ni", "Di", "Li", "Hi"), GateFilm(s) ? "m r" : "m G"),
                .. GateFilm(s) ? new[] { Film(s, block, "Rg", Of("Rg"), "r G") } : []],
            GateFeed => [Film(s, block, "Rb", Of("Rb"), "G VG"), .. Grounded(s, block, "Cby", Of("Cgb"), "VG", 0)],
            _ => throw new ArgumentException($"A die has no block '{block}'."),
        };
    }

    /// <summary>Ohms of one square of the film.</summary>
    public const string Sheet = "Rs";
    /// <summary>The widest film resistor: one fed at its middle is no resistor far from there.</summary>
    private const double WidestFilm = 200e-6;
    /// <summary>Whether the gate resistor can be a film; one of too few ohms is left out.</summary>
    public static bool GateFilm(DieSpec s) => !s.On(InputMatch) || 10e-6 / (s.Set["Rg"] / s.Set[Sheet]) <= WidestFilm;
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
        var (_, a, z, tail) = Blocks.First(b => b.Block == block);
        name ??= $"{Name(s.Place.Name)}_{tail}";
        return new(name, "die", $"define {name} ({a} {z})\n{string.Concat(Parts(s, block).Select(q => Row(s, q)))}end {name}\n", new Dictionary<string, string>());
    }

    /// <summary>The transistor on the die: the model, its source on the ground vias it draws itself; without a model the level-1 device.</summary>
    private static (string Cell, string Row) Device(DieSpec s, string name)
    {
        var p = s.Place;
        if (p.Models is { } m) return ("", $"  ComposedFET:Q1 G D 0 tj File=\"{m[0].File}\" N={m[0].Fingers} SelfHeating=Heat\n");
        var d = (Level1Device)p.Problem.Devices[0];
        var (b, v) = Placement.Device(name + "_dev", "G D", d, 1, p.Soft, p.Problem.Centre, false);
        return (Placement.End(b, name + "_dev", "block", v).Cnl, $"  {name}_dev:Q1 G D F=F\n");
    }

    /// <summary>The nets that leave the die: each block's own end, and the transistor's pin where a block of it is off the die.</summary>
    public static IReadOnlyList<string> Pins(DieSpec s) =>
        [.. Blocks.Where(b => s.On(b.Block)).Select(b => b.A is "G" or "D" ? b.B : b.A), .. Blocks.Where(b => !s.On(b.Block)).Select(b => b.A is "G" or "D" ? b.A : b.B).Distinct()];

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

    /// <summary>The die's blocks, the die, the die on its supplies' wires with what is off it, and its drive-up bench.</summary>
    /// <param name="floor">Where everything stands, for the blocks' layouts and the die's; null for the schematics alone.</param>
    /// <param name="keep">What of the die's own layout is kept when it was changed since it was placed (<c>derive.keep</c>).</param>
    public static IReadOnlyList<PlacedCell> Cells(DieSpec s, DieFloor? floor = null, FloorLayers? layers = null, string keep = "changes")
    {
        string name = Name(s.Place.Name), amp = name + "amp", f = N(s.Place.Problem.Centre);
        var none = new Dictionary<string, string>();
        var blocks = Blocks.ToDictionary(b => b.Block, b => Block(s, b.Block));
        string Of(bool on, Func<string, string> net) => string.Concat(Blocks.Where(b => s.On(b.Block) == on).Select(b => $"  {blocks[b.Block].Name}:X_{b.Tail} {net(b.A)} {net(b.B)}\n"));
        var (cell, row) = Device(s, name);
        string pins = string.Join(" ", Pins(s));
        string inside = string.Concat(blocks.Where(b => s.On(b.Key)).Select(b => b.Value.Cnl)) + cell, outside = string.Concat(blocks.Where(b => !s.On(b.Key)).Select(b => b.Value.Cnl));
        string die = $"define {name} ({pins})\n  parameters F={f} Heat=1\n{Of(true, n => n)}{row}{string.Concat(s.Pads.SelectMany((_, k) => PadParts(s, k)).Select(p => p.Line))}end {name}\n";
        static string Wired(string n) => n switch { "VDD" => "vd", "VG" => "vg", _ => n };
        string on = $"define {amp} (RF OUT VDD VG)\n  parameters F={f} Heat=1\n  L:LVD VDD vd L={N(SupplyWire)}\n  L:LVG VG vg L={N(SupplyWire)}\n"
            + $"  {name}:X1 {string.Join(" ", Pins(s).Select(Wired))} F=F Heat=Heat\n{Of(false, Wired)}end {amp}\n";
        string whole = inside + die + outside + on;
        var bench = Placement.DriveUpAround(s.Place, amp, whole, name + "_driveup")!;
        List<PlacedCell> cells = [.. blocks.Select(b => s.On(b.Key) ? b.Value : b.Value with { Role = "block" })];
        if (cell.Length > 0) cells.Add(new(name + "_dev", "block", cell, none));
        var whole1 = new PlacedCell(name, "die", inside + die, none);
        if (floor is not null && layers is not null)
        {
            cells = [.. cells.Select(c => floor.Laid.Values.FirstOrDefault(l => blocks[l.Block].Name == c.Name) is { } l && s.On(l.Block)
                ? DieFloor.Drawn(c, layers, l.Place.Select(q => (q.Part, q.At)), l.Joins.Select((j, k) => ($"{j.Net}.{l.Joins.Take(k).Count(o => o.Net == j.Net)}", j.Box)), [l.A, l.B], null, keep == "nothing" ? keep : "changes") : c)];
            // a level-1 device has no layout, and a die without its transistor is none
            if (s.Place.Models is not null)
                whole1 = DieFloor.Drawn(whole1, layers, floor.Blocks.Select(b => (b.Key == Transistor ? "Q1" : "X_" + Blocks.First(q => q.Block == b.Key).Tail, b.Value.At)).Concat(floor.Pads.Select(p => (p.Name, p.At))),
                    floor.Routes, floor.Pins, floor.Die, keep);
        }
        cells.AddRange([whole1, new(amp, "amplifier", whole, none), bench]);
        return [.. cells.Select(c => c with { Cnl = s.Place.Warm(c.Cnl) })];
    }

    /// <summary>The die with its solved sections (<see cref="DieSpec.Solves"/>) in place of their parts' models, the same on its supplies' wires, and its
    /// drive-up bench with <paramref name="harmonics"/> harmonics. Leaves first, the bench last.</summary>
    public static IReadOnlyList<PlacedCell> OnEm(DieSpec s, int harmonics)
    {
        string own = Name(s.Place.Name), name = own + "_em", amp = own + "amp_em", f = N(s.Place.Problem.Centre);
        var none = new Dictionary<string, string>();
        DieSolve? Side(string net) => s.Solves.FirstOrDefault(e => Blocks.Any(b => e.Section.Blocks.Contains(b.Block) && (b.A == net || b.B == net)));
        // a transistor's pin that is a pad too is two ports of the solve
        string Pin(string n) => n is "D" or "G" && Side(n) is not null ? n + "p" : n;
        string Instance(string b, string tail, string x, string y) => $"  {own}_{tail}:X_{tail} {x} {y}\n";
        var left = Blocks.Where(b => s.Solved(b.Block) is null).ToDictionary(b => b.Block, b => Block(s, b.Block));
        var (cell, row) = Device(s, own);
        string inside = string.Concat(left.Where(b => s.On(b.Key)).Select(b => b.Value.Cnl)) + cell, outside = string.Concat(left.Where(b => !s.On(b.Key)).Select(b => b.Value.Cnl));
        string body = string.Concat(s.Solves.Select(e => DieEm.Rows(s, e, n => n switch { "Q1.1" => "G", "Q1.2" => "D", _ => Pin(n) })))
            + string.Concat(Blocks.Where(b => s.On(b.Block) && left.ContainsKey(b.Block)).Select(b => Instance(b.Block, b.Tail, b.A, b.B))) + row
            + string.Concat(s.Pads.SelectMany((p, k) => Side(p.Net) is null ? PadParts(s, k) : []).Select(p => p.Line));
        string die = $"define {name} ({string.Join(" ", Pins(s).Select(Pin))})\n  parameters F={f} Heat=1\n{body}end {name}\n";
        static string Wired(string n) => n switch { "VDD" => "vd", "VG" => "vg", _ => n };
        string on = $"define {amp} (RF OUT VDD VG)\n  parameters F={f} Heat=1\n  L:LVD VDD vd L={N(SupplyWire)}\n  L:LVG VG vg L={N(SupplyWire)}\n"
            + $"  {name}:X1 {string.Join(" ", Pins(s).Select(Wired))} F=F Heat=Heat\n{string.Concat(Blocks.Where(b => !s.On(b.Block)).Select(b => Instance(b.Block, b.Tail, Wired(b.A), Wired(b.B))))}end {amp}\n";
        string whole = inside + die + outside + on;
        var bench = Placement.DriveUpAround(s.Place, amp, whole, name + "_driveup")!;
        bench = bench with { Cnl = System.Text.RegularExpressions.Regex.Replace(bench.Cnl, @"\bMaxHarm=\d+", $"MaxHarm={harmonics}") };
        return [.. new PlacedCell[] { new(name, "die", inside + die, none), new(amp, "amplifier", whole, none), bench }.Select(c => c with { Cnl = s.Place.Warm(c.Cnl) })];
    }

    /// <summary>The output's or the input's blocks alone, <paramref name="sets"/> of them side by side, each on two ports of 50 Ω and its supply on its wire:
    /// for the output the drain and the load, for the input the source and the gate. Blocks that are solved are taken from their solve.</summary>
    /// <param name="sweeps">The frequencies, Hz: first, last and how many, of each part of the sweep.</param>
    public static string Alone(DieSpec s, bool output, IReadOnlyList<IReadOnlyDictionary<string, double>> sets, params (double Low, double High, int Points)[] sweeps)
    {
        string[] mine = output ? [OutputMatch, DrainFeed] : [InputMatch, GateFeed];
        string pin = output ? "D" : "G";
        StringBuilder cells = new(), rows = new();
        int pad = 0;
        for (int k = 0; k < sets.Count; k++)
        {
            var one = s with { Set = sets[k] };
            var solve = mine.Select(one.Solved).FirstOrDefault(e => e is not null);
            // the pin's own pad is another port of the solve, for a feed that is off the die
            string Node(string net) => net switch { "OUT" when output => $"o{k}", "RF" when !output => $"o{k}", "VDD" when output => $"v{k}", "VG" when !output => $"v{k}", "Q1.2" when output => $"d{k}", "Q1.1" when !output => $"d{k}",
                "D" when output => $"q{k}", "G" when !output => $"q{k}", _ => $"z{k}_{net.Replace('.', '_')}" };
            if (solve is not null)
            {
                rows.Append(DieEm.Rows(one, solve, Node, $"_{k}"));
                // of a solve of the whole die, the other side as an amplifier has it
                foreach (string net in solve.Ports.Where(q => Node(q).StartsWith('z') && !q.Contains('/')))
                    rows.Append(net is "VDD" or "VG" ? $"L:LZ{k}{net} {Node(net)} 0 L={N(SupplyWire)}\n" : $"R:RZ{k}{net.Replace('.', '_')} {Node(net)} 0 R={(net == "Q1.1" ? 5 : net == "Q1.2" ? 20 : 50)}\n");
            }
            foreach (string block in mine.Where(b => one.Solved(b) is null))
            {
                var (_, a, _, tail) = Blocks.First(b => b.Block == block);
                cells.Append(Block(one, block, $"b{k}_{tail}").Cnl);
                string at = solve is not null && solve.Ports.Contains(pin) ? $"q{k}" : $"d{k}", far = block is OutputMatch or InputMatch ? $"o{k}" : $"v{k}";
                rows.Append(a == pin ? $"b{k}_{tail}:X{tail}{k} {at} {far}\n" : $"b{k}_{tail}:X{tail}{k} {far} {at}\n");
            }
            foreach (var p in s.Pads.Where(_ => solve is null))
                if ((p.Net switch { "OUT" when output => "o", "RF" when !output => "o", "D" when output => "d", "G" when !output => "d", "VDD" when output => "v", "VG" when !output => "v", _ => null }) is { } at)
                    rows.Append($"BONDPAD:B{k}{p.Net}{pad++} {at}{k} W={N(p.Size)} L={N(p.Size)} SignalLayer=\"{s.Process.Metal}\"\n");
            rows.Append($"L:LW{k} v{k} 0 L={N(SupplyWire)}\nPort:P{2 * k + 1} {(output ? 'd' : 'o')}{k} 0 Num={2 * k + 1} Z=50 Ohm\nPort:P{2 * k + 2} {(output ? 'o' : 'd')}{k} 0 Num={2 * k + 2} Z=50 Ohm\n");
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

    /// <summary>The load the output network must show the drain pin at <paramref name="f"/>, Ω: what the design asks of the generator at the
    /// centre, with the device's own capacitance taken off at each frequency.</summary>
    public static Complex Wanted(PaProblem p, double f)
    {
        double c = ((Level1Device)p.Devices[0]).Cds;
        var y = 1 / p.Network.At(p.Centre).Z[0, 0] + new Complex(0, 2 * Math.PI * p.Centre * c);
        return 1 / (y - new Complex(0, 2 * Math.PI * f * c));
    }

    /// <summary>How far a load is from the one wanted, as the reflection between them (zero where they are equal): its VSWR is (1+|s|)/(1−|s|).</summary>
    public static Complex Between(Complex z, Complex wanted) => (z - wanted) / (z + Complex.Conjugate(wanted));

    /// <summary>The problem on the die's own output network, a chain matrix at each solved frequency.</summary>
    public static PaProblem On(PaProblem p, Func<double, Abcd> output) =>
        p with { Network = new StarNetwork([[Element.Custom("the die's output network", output)]], [], new Termination(50), p.Centre) };
}

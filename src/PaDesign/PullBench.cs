// Load-pull benches (brief-pa-designer.md, R-pa-13), cut out of the design's own drive-up bench: one device at its drain pads or at its package's lead with
// the other device taken away, or the whole amplifier at its connector. What the design presents at each plane is read in the whole amplifier.
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>Where a load is pulled: at the drain pads, at the package lead's end on the board, or at the amplifier's connector.</summary>
public enum PullPlane { Die, Package, Connector }

/// <summary>What stands round a pulled device at one frequency, Ω: the source at f0, 2f0 and 3f0, and the load at 2f0 and 3f0 (its first entry is the design's own at f0, where the search's grid is not).</summary>
public sealed record PullTerms(double F, Complex[] Source, Complex[] Load);

/// <summary>One device's load-pull.</summary>
/// <param name="Tag">The device's cells' suffix: <c>main</c>, <c>peak</c>, <c>final</c> or <c>driver</c>. Nothing at the connector.</param>
/// <param name="Grid">The grid as the directive takes it, or null for the search alone.</param>
/// <param name="FromDbm">The lowest drive, dBm, and <paramref name="ToDbm"/> the highest one tried; a load stops where its gain is down by the compression.</param>
public sealed record PullSpec(string Name, string Tag, PullPlane Plane, IReadOnlyList<PullTerms> Terms, double CompressionDb, string? Grid, double FromDbm, double ToDbm)
{
    /// <summary>The gate voltage, V; null for the design's.</summary>
    public double? Vgs { get; init; }
}

public static partial class PullBench
{
    [GeneratedRegex(@"^\s*\S+_(?:die|dev)_(\w+):(\S+) ")] private static partial Regex Die();
    [GeneratedRegex(@"^define (\S+) \(([^)]*)\)")] private static partial Regex Head();
    [GeneratedRegex(@"Design=(\S+)")] private static partial Regex Wires();

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static string Z(Complex z) => $"{z.Real.ToString("G6", CultureInfo.InvariantCulture)}{(z.Imaginary < 0 ? "-" : "+")}j*{Math.Abs(z.Imaginary).ToString("G6", CultureInfo.InvariantCulture)}";

    // ── a bench as its cells and its top level ─────────────────────────────────

    private sealed class Cell(string name, List<string> pins, List<string> lines)
    {
        public string Name { get; } = name;
        public List<string> Pins { get; } = pins;
        public List<string> Lines { get; } = lines;
        public Cell Copy() => new(Name, [.. Pins], [.. Lines]);
        public string Text => $"define {Name} ({string.Join(" ", Pins)})\n{string.Join("\n", Lines)}\nend {Name}\n";
    }

    private static (List<Cell> Cells, List<string> Top) Read(string bench)
    {
        var cells = new List<Cell>();
        var top = new List<string>();
        Cell? at = null;
        foreach (string raw in bench.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (Head().Match(line) is { Success: true } h) at = new(h.Groups[1].Value, [.. h.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)], []);
            else if (at is not null && line == $"end {at.Name}") { cells.Add(at); at = null; }
            else if (at is not null) at.Lines.Add(line);
            else if (line.Length > 0 && line[0] != ';') top.Add(line);
        }
        return (cells, top);
    }

    /// <summary>An instance line in its type, its name, its nets and the rest.</summary>
    private static (string Type, string Name, string[] Nets, string Set)? Instance(string line)
    {
        string t = line.Trim();
        int colon = t.IndexOf(':');
        if (colon < 1 || t.IndexOf('=') is var eq && eq >= 0 && eq < colon || t.StartsWith("analysis ", StringComparison.Ordinal) || t.StartsWith("measure ", StringComparison.Ordinal)) return null;
        string[] w = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int n = 1;
        while (n < w.Length && !w[n].Contains('=')) n++;
        return (w[0][..colon], w[0][(colon + 1)..], w[1..n], string.Join(" ", w[n..]));
    }

    private static string Line(string type, string name, IEnumerable<string> nets, string rest) => $"  {type}:{name} {string.Join(" ", nets)}{(rest.Length > 0 ? " " + rest : "")}";
    private static Cell? Of(List<Cell> cells, string name) => cells.FirstOrDefault(c => c.Name == name);

    /// <summary>The cell a device's dies stand in, and their lines there. A module's driver die is of its own kind; the bare amplifier's is <c>_drv_dev</c>.</summary>
    private static (Cell In, List<string> Lines)? DiesOf(List<Cell> cells, string tag)
    {
        foreach (var c in cells)
        {
            List<string> at = [.. c.Lines.Where(l => Die().Match(l) is { Success: true } m && m.Groups[1].Value == tag || tag == "driver" && Instance(l) is { } d && d.Type.EndsWith("_drv_dev", StringComparison.Ordinal))];
            if (at.Count > 0) return (c, at);
        }
        return null;
    }

    /// <summary>The product's own instance: the cell it stands in and its line.</summary>
    private static (Cell In, string Line)? ProductOf(List<Cell> cells)
    {
        foreach (var c in cells)
            if (c.Lines.FirstOrDefault(l => Instance(l) is { } i && i.Type.EndsWith("_pkg", StringComparison.Ordinal)) is { } line) return (c, line);
        return null;
    }

    /// <summary>The planes a device of this bench can be pulled at.</summary>
    public static bool Has(string bench, string tag, PullPlane plane)
    {
        var (cells, _) = Read(bench);
        return plane switch
        {
            PullPlane.Die => DiesOf(cells, tag) is not null,
            PullPlane.Package => ProductOf(cells) is { } p && Instance(p.Line) is { } i && Of(cells, i.Type)!.Pins is var pins && pins.Contains("IN_" + Letter(tag)) && pins.Contains("OUT_" + Letter(tag)),
            _ => true,
        };
    }

    private static string Letter(string tag) => tag switch { "driver" => "D", _ => PaPath.DohertyPaths.Concat(PaPath.SinglePath).First(p => p.Tag == tag).Upper };

    // ── what the design presents ───────────────────────────────────────────────

    /// <summary>The bench with a probe at each die and at each lead of the package: what stands at every plane while the whole amplifier works.</summary>
    public static string InPlace(string bench, IReadOnlyList<double> fs, int harmonics)
    {
        var (cells, top) = Read(bench);
        foreach (var c in cells.Where(c => Regex.IsMatch(c.Name, @"_(die|dev)_\w+$|_drv_dev$")))
        {
            string g = c.Pins[0], d = c.Pins[1];
            for (int i = 0; i < c.Lines.Count; i++)
                if (Instance(c.Lines[i]) is { } q) c.Lines[i] = Line(q.Type, q.Name, q.Nets.Select(n => n == g ? "lpg" : n == d ? "lpd" : n), q.Set);
            c.Lines.Add($"  IProbe:LPG {g} lpg");
            c.Lines.Add($"  IProbe:LPD {d} lpd");
        }
        if (ProductOf(cells) is { } p && Instance(p.Line) is { } at)
        {
            var pins = Of(cells, at.Type)!.Pins;
            string[] nets = [.. at.Nets];
            int row = p.In.Lines.IndexOf(p.Line);
            for (int k = 0; k < pins.Count; k++)
                if (pins[k].StartsWith("OUT_", StringComparison.Ordinal) || pins[k].StartsWith("IN_", StringComparison.Ordinal)) { p.In.Lines.Add($"  IProbe:LP{pins[k]} {nets[k]} lp{pins[k]}"); nets[k] = "lp" + pins[k]; }
            p.In.Lines[row] = Line(at.Type, at.Name, nets, at.Set);
        }
        var b = new StringBuilder();
        foreach (var c in cells) b.Append(c.Text);
        foreach (string l in top.Where(l => !l.StartsWith("analysis ", StringComparison.Ordinal) && (!l.StartsWith("measure ", StringComparison.Ordinal) || l.StartsWith("measure Pout_W", StringComparison.Ordinal))))
            b.AppendLine(l.StartsWith("RFfreq", StringComparison.Ordinal) ? $"RFfreq={N(fs[0])}" : l);
        b.AppendLine($"analysis HB1 type=hb Tone=RFfreq MaxHarm={harmonics} FFTOverSample=4 Tol=1e-6 DriveStepping=IfNecessary");
        b.AppendLine("analysis SWD type=parametric_sweep Var=vn Start=0.05 Stop=1.6 Step=0.05 Inner=HB1");
        b.AppendLine($"analysis SWF type=parametric_sweep Var=RFfreq Values=\"{string.Join(",", fs.Select(N))}\" Inner=SWD");
        return b.ToString();
    }

    /// <summary>What a device sees and shows at a plane, from a run of <see cref="InPlace"/>, at one point of it: the load and the device's own input, harmonic by harmonic, Ω.</summary>
    /// <param name="rowsV">The run's voltages' names, and <paramref name="rowsI"/> its currents'.</param>
    public static (Complex[] Load, Complex[] Input) Seen(string tag, PullPlane plane, string[] rowsV, string[] rowsI, Func<string, int, Complex> v, Func<string, int, Complex> i, int harmonics)
    {
        string letter = Letter(tag);
        // XF1, XF2 …; the bare amplifier's are XDFINAL1, and its driver has a name of its own
        var die = new Regex(tag == "driver" ? @"\.X(D\d*|DRV\w*|\w*DRV\w*)\.LPD$" : $@"\.X({letter}\d*|D{tag.ToUpperInvariant()}\d*)\.LPD$");
        string[] outs = plane == PullPlane.Die ? [.. rowsI.Where(r => die.IsMatch("." + r))] : [.. rowsI.Where(r => r.EndsWith($".LPOUT_{letter}", StringComparison.Ordinal))];
        if (outs.Length == 0) throw new ArgumentException($"The bench has no {tag} device at this plane.");
        string Net(string probe, bool input) => plane == PullPlane.Die ? probe[..^3] + (input ? "lpg" : "lpd") : probe[..^("LPOUT_" + letter).Length] + (input ? "lpIN_" : "lpOUT_") + letter;
        string In(string probe) => plane == PullPlane.Die ? probe[..^3] + "LPG" : probe[..^("LPOUT_" + letter).Length] + "LPIN_" + letter;
        Complex Of(int k, bool input) => outs.Aggregate(Complex.Zero, (s, r) => s + v(Net(r, input), k)) / outs.Length / outs.Aggregate(Complex.Zero, (s, r) => s + i(input ? In(r) : r, k));
        return ([.. Enumerable.Range(1, harmonics).Select(k => -Of(k, false))], [.. Enumerable.Range(1, harmonics).Select(k => Of(k, true))]);
    }

    /// <summary>
    /// The amplifier without its devices at a plane, S-parameters: port 1 its input, 2 its output, then each device's gate side and drain side, in the order of <paramref name="tags"/>. <c>analysis SP1</c>.
    /// </summary>
    public static string Around(string bench, PullPlane plane, IReadOnlyList<string> tags, double f0, double f1, int points)
    {
        var (cells, top) = Read(bench);
        var ports = new List<string>();
        void Expose(Cell c, List<string> nets)
        {
            c.Pins.AddRange(nets);
            foreach (var up in cells)
                for (int i = 0; i < up.Lines.Count; i++)
                    if (Instance(up.Lines[i]) is { } q && q.Type == c.Name)
                    {
                        List<string> mine = [.. nets.Select(n => up == c ? n : "lp" + n)];
                        up.Lines[i] = Line(q.Type, q.Name, q.Nets.Concat(mine), q.Set);
                        Expose(up, mine);
                        return;
                    }
        }
        if (plane == PullPlane.Die)
            foreach (string tag in tags)
            {
                var (at, lines) = DiesOf(cells, tag) ?? throw new ArgumentException($"The bench has no {tag} device.");
                var nets = lines.Select(l => Instance(l)!.Value.Nets).ToList();
                foreach (string l in lines) at.Lines.Remove(l);
                for (int k = 1; k < nets.Count; k++)
                    for (int side = 0; side < 2; side++)
                        if (nets[k][side] != nets[0][side]) at.Lines.Add($"  R:LPJ{tag}{k}{side} {nets[0][side]} {nets[k][side]} R=1e-6");
                // under a name of their own, so no cell above has one like it
                at.Lines.Add($"  R:LPG{tag} {nets[0][0]} lg{tag} R=1e-6");
                at.Lines.Add($"  R:LPD{tag} {nets[0][1]} ld{tag} R=1e-6");
                Expose(at, [$"lg{tag}", $"ld{tag}"]);
                ports.AddRange([$"g{tag}", $"d{tag}"]);
            }
        else
        {
            var (at, line) = ProductOf(cells) ?? throw new ArgumentException("The bench has no package.");
            var q = Instance(line)!.Value;
            var pins = Of(cells, q.Type)!.Pins;
            at.Lines.Remove(line);
            var nets = new List<string>();
            foreach (string tag in tags)
                foreach (string pin in new[] { "IN_", "OUT_" })
                {
                    int k = pins.IndexOf(pin + Letter(tag));
                    nets.Add($"l{pin.ToLowerInvariant()}{tag}");
                    at.Lines.Add(k < 0 ? $"  R:LPN{pin}{tag} {nets[^1]} 0 R=50" : $"  R:LPN{pin}{tag} {q.Nets[k]} {nets[^1]} R=1e-6");
                    ports.Add(pin + tag);
                }
            Expose(at, nets);
        }
        var amp = Instance(top.First(l => Instance(l) is { Name: "X1" }))!.Value;
        int own = amp.Nets.Length;
        var b = new StringBuilder("; the amplifier without its devices\n");
        foreach (var c in cells) b.Append(c.Text);
        foreach (string l in top.Where(l => Regex.IsMatch(l, @"^\w+\s*="))) b.AppendLine(l);
        b.AppendLine($"{amp.Type}:X1 {string.Join(" ", amp.Nets.Select(n => n is "rf" or "out" ? n : "0"))} {string.Join(" ", ports.Select((_, k) => "q" + k))} {amp.Set}");
        b.AppendLine("Port:P1 rf 0 Num=1 Z=50 Ohm\nPort:P2 out 0 Num=2 Z=50 Ohm");
        for (int k = 0; k < ports.Count; k++) b.AppendLine($"Port:P{k + 3} q{k} 0 Num={k + 3} Z={(k % 2 == 0 ? 5 : 10)} Ohm");
        b.AppendLine($"analysis SP1 type=sparam start={N(f0)} stop={N(f1)} npts={points}");
        return b.ToString();
    }

    /// <summary>What a port of an S-matrix sees looking in, Ω, with each other port ended in its own impedance.</summary>
    /// <param name="reference">Each port's reference, Ω, and <paramref name="ends"/> what stands on it.</param>
    public static Complex SeenAt(Complex[,] s, int port, IReadOnlyList<double> reference, IReadOnlyList<Complex> ends)
    {
        int n = s.GetLength(0);
        // b = S a, a = Γ b at every other port, a = 1 at this one
        var m = new Complex[n, n];
        var y = new Complex[n];
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                Complex g = c == port ? 0 : (ends[c] - reference[c]) / (ends[c] + reference[c]);
                m[r, c] = (r == c ? 1 : 0) - s[r, c] * g;
            }
            y[r] = s[r, port];
        }
        for (int k = 0; k < n; k++)
        {
            int p = Enumerable.Range(k, n - k).MaxBy(r => m[r, k].Magnitude);
            if (p != k) { for (int c = 0; c < n; c++) (m[k, c], m[p, c]) = (m[p, c], m[k, c]); (y[k], y[p]) = (y[p], y[k]); }
            for (int r = k + 1; r < n; r++)
            {
                var f = m[r, k] / m[k, k];
                for (int c = k; c < n; c++) m[r, c] -= f * m[k, c];
                y[r] -= f * y[k];
            }
        }
        for (int k = n - 1; k >= 0; k--) { for (int c = k + 1; c < n; c++) y[k] -= m[k, c] * y[c]; y[k] /= m[k, k]; }
        return reference[port] * (1 + y[port]) / (1 - y[port]);
    }

    // ── the placed benches ─────────────────────────────────────────────────────

    /// <summary>A plane in a cell's name.</summary>
    public static string Said(PullPlane plane) => plane switch { PullPlane.Die => "die", PullPlane.Package => "package", _ => "connector" };

    /// <summary>The bench's cell name: the design's, then the device and the plane.</summary>
    public static string CellName(string design, string tag, PullPlane plane) => plane == PullPlane.Connector ? $"{design}_pull_connector" : $"{design}_pull_{tag}_{Said(plane)}";

    /// <summary>One device between two tuners, or the whole amplifier between its connectors: the search for the loads of most power and most efficiency
    /// (<c>LPP</c>), and the grid's loadpull (<c>LP1</c>), over the frequencies.</summary>
    public static string Bench(string bench, PullSpec s)
    {
        var (cells, top) = Read(bench);
        double[] fs = [.. s.Terms.Select(t => t.F)];
        var b = new StringBuilder($"; {s.Name}: load-pull {s.Plane switch { PullPlane.Die => $"of the {s.Tag} device at its drain pads", PullPlane.Package => $"of the {s.Tag} device at its package's drain lead", _ => "of the whole amplifier at its connector" }}, written by the PA Designer\n");
        b.AppendLine($"; the load looks away from the device; {N(s.CompressionDb)} dB compression");
        var body = new StringBuilder();
        string gate = Regex.Replace(s.Tag, "^driver$", "drv");
        string vgs = s.Vgs is { } typed ? N(typed) : $"Vg_{gate}";
        string source = "g", load = "d";
        List<Cell> uses;
        if (s.Plane == PullPlane.Connector)
        {
            uses = cells;
            var amp = Instance(top.First(l => Instance(l) is { Name: "X1" }))!.Value;
            // one supply: the load tuner's, through a choke, so the efficiency counts what the whole amplifier draws
            foreach (string l in top.Where(l => l.StartsWith("Vdc:VG", StringComparison.Ordinal) || l.StartsWith("Vdc:VB", StringComparison.Ordinal))) body.AppendLine(l);
            if (top.Count(l => l.StartsWith("Vdc:VD", StringComparison.Ordinal)) != 1) throw new ArgumentException("Load-pull at the connector needs one supply voltage for every device.");
            body.AppendLine($"{amp.Type}:X1 {string.Join(" ", amp.Nets)} {amp.Set}");
            body.AppendLine("L:LSUP out vdd L=1");
            (source, load, vgs) = ("rf", "out", "0");
        }
        else if (s.Plane == PullPlane.Die)
        {
            var (_, lines) = DiesOf(cells, s.Tag) ?? throw new ArgumentException($"The bench has no {s.Tag} device.");
            var kinds = lines.Select(l => Instance(l)!.Value).ToList();
            uses = [Of(cells, kinds[0].Type)!];
            foreach (var d in kinds) body.AppendLine($"{d.Type}:{d.Name} {string.Join(" ", d.Nets.Select((_, k) => k == 0 ? "g" : k == 1 ? "d" : "vdd"))} {OnTop(d.Set)}");
            if (kinds[0].Nets.Length > 2) body.AppendLine("L:LSUP d vdd L=1");
        }
        else
        {
            var (_, line) = ProductOf(cells) ?? throw new ArgumentException("The bench has no package.");
            var q = Instance(line)!.Value;
            var alone = Alone(cells, Of(cells, q.Type)!, s.Tag, ProductName(s.Name, s.Tag));
            uses = [.. cells.Where(c => alone.Lines.Any(l => Instance(l) is { } i && i.Type == c.Name)), alone];
            body.AppendLine($"{alone.Name}:XP {string.Join(" ", alone.Pins.Select(p => p.StartsWith("IN_", StringComparison.Ordinal) ? "g" : p.StartsWith("OUT_", StringComparison.Ordinal) ? "d" : p.ToLowerInvariant()))} {OnTop(q.Set)}");
            foreach (string p in alone.Pins.Where(p => p.StartsWith("VID_", StringComparison.Ordinal))) body.AppendLine($"R:R{p} {p.ToLowerInvariant()} 0 R=1 MOhm");
        }
        foreach (var c in uses) b.Append(c.Text);
        b.AppendLine($"RFfreq={N(fs[fs.Length / 2])}");
        foreach (string l in top.Where(l => Regex.IsMatch(l, @"^\w+\s*=") && !Regex.IsMatch(l, @"^(RFfreq|vn|f0)\s*="))) b.AppendLine(l);
        string At(Func<PullTerms, Complex> of)
        {
            string e = Z(of(s.Terms[^1]));
            for (int k = s.Terms.Count - 2; k >= 0; k--) e = $"if(RFfreq<{N((fs[k] + fs[k + 1]) / 2)},{Z(of(s.Terms[k]))},{e})";
            return e;
        }
        for (int k = 0; k < 3; k++) b.AppendLine($"ZS{k + 1}={At(t => t.Source[k])}");
        for (int k = 0; k < 3; k++) b.AppendLine($"ZL{k + 1}={At(t => t.Load[k])}");
        b.AppendLine($"Tuner:Source {source} 0 Z[1]=ZS1 Z[2]=ZS2 Z[3]=ZS3 Zdefault=ZS3 BiasTee=on Vbias={vgs}");
        b.Append(body);
        b.AppendLine($"Tuner:Load {load} 0 Z[1]=ZL1 Z[2]=ZL2 Z[3]=ZL3 Zdefault=ZL3 BiasTee=on Vbias=Vdd");
        string run = $"Tone=RFfreq MaxHarm=5 LoadTuner=Load SourceTuner=Source Compression={N(s.CompressionDb)} PinStart={N(s.FromDbm)} PinStep=1 PinMax={N(s.ToDbm)} Tickle={N(s.FromDbm - 10)} FFTOverSample=4 Tol=1e-6 DriveStepping=IfNecessary";
        string over = $"type=parametric_sweep Var=RFfreq Values=\"{string.Join(",", fs.Select(N))}\"";
        if (s.Grid is not null) b.AppendLine($"analysis LP1 type=loadpull {run} Grid=\"{s.Grid}\"\nanalysis SWF {over} Inner=LP1");
        // half the samples in time find the same loads (0.003 dB, 0.04 points) in half the time
        b.AppendLine($"analysis LPP type=loadpull_pursuit {run.Replace("FFTOverSample=4", "FFTOverSample=2")} SearchMethod=IteratedQuadratic Zstart=ZL1 CreateLoadpullResult=false\nanalysis SWP {over} Inner=LPP");
        return b.ToString();
    }

    /// <summary>The package with one device in it, as a cell of its own, which a bench at the package's lead uses: its name and its netlist, or null at another plane.</summary>
    public static (string Name, string Cnl)? Product(string bench, string design, string tag, PullPlane plane)
    {
        var (cells, _) = Read(bench);
        if (plane != PullPlane.Package || ProductOf(cells) is not { } at) return null;
        var alone = Alone(cells, Of(cells, Instance(at.Line)!.Value.Type)!, tag, ProductName(design, tag));
        return (alone.Name, string.Concat(cells.Where(c => alone.Lines.Any(l => Instance(l) is { } i && i.Type == c.Name)).Append(alone).Select(c => c.Text)));
    }

    private static string ProductName(string design, string tag) => $"{design}_pull_{tag}_pkg";

    /// <summary>A die's or a product's settings where it stands at the top level.</summary>
    private static string OnTop(string rest) => Regex.Replace(Regex.Replace(rest, @"\bF=F\b", "F=RFfreq"), @"\bHeat=Heat\b", "Heat=0");

    /// <summary>The product with one device in it: its wires, its dies and what they reach. The other device's leads stay on the package, with nothing on them.</summary>
    private static Cell Alone(List<Cell> cells, Cell product, string tag, string name)
    {
        string letter = Letter(tag);
        var c = new Cell(name, [], [.. product.Lines]);
        c.Lines.RemoveAll(l => Die().Match(l) is { Success: true } m && m.Groups[1].Value != tag);
        for (int i = 0; i < c.Lines.Count; i++)
            if (Instance(c.Lines[i]) is { Type: "wBond" } w && Wires().Match(w.Set) is { Success: true } d)
            {
                var design = JsonNode.Parse(Convert.FromBase64String(d.Groups[1].Value.PadRight((d.Groups[1].Value.Length + 3) / 4 * 4, '=')))!.AsObject();
                var arrays = design["Arrays"]!.AsArray();
                int[] keep = [.. Enumerable.Range(0, arrays.Count).Where(k => Regex.IsMatch((string)arrays[k]!["Name"]!, $@"^{letter}[GDB]\d"))];
                design["Arrays"] = new JsonArray([.. keep.Select(k => arrays[k]!.DeepClone())]);
                string mine = Convert.ToBase64String(Encoding.UTF8.GetBytes(design.ToJsonString())).TrimEnd('=');       // no equals sign in a value
                c.Lines[i] = Line("wBond", w.Name, keep.SelectMany(k => w.Nets[(2 * k)..(2 * k + 2)]), w.Set.Replace(d.Groups[1].Value, mine));
            }
        // from the dies along everything they reach; through the package only along a lead, from its inner end to its outer
        var parts = c.Lines.Select(l => (Line: l, Part: Instance(l))).ToList();
        var nets = parts.Where(p => p.Part is { } q && Die().IsMatch(p.Line)).SelectMany(p => p.Part!.Value.Nets).ToHashSet();
        nets.Remove("0");
        for (bool more = true; more;)
        {
            more = false;
            foreach (var (_, part) in parts)
            {
                if (part is not { } q) continue;
                int leads = Array.IndexOf(q.Nets, "0");
                if (q.Type != "Package") { if (q.Nets.Any(nets.Contains)) foreach (string n in q.Nets) more |= n != "0" && nets.Add(n); }
                else for (int k = 0; k < leads; k++) if (nets.Contains(q.Nets[leads + 1 + k])) more |= nets.Add(q.Nets[k]);
            }
        }
        c.Lines.Clear();
        c.Lines.AddRange(parts.Where(p => p.Part is not { } q || q.Type == "Package" || q.Nets.Any(nets.Contains)).Select(p => p.Line));
        c.Pins.AddRange(product.Pins.Where(p => p.EndsWith("_" + letter, StringComparison.Ordinal) && nets.Contains(p)));
        if (parts.FirstOrDefault(p => p.Part is { Type: "Package" }).Part is { } body)
            foreach (var (k, n) in body.Nets.Where(n => n != "0" && !nets.Contains(n)).Distinct().Index()) c.Lines.Add($"  R:RFREE{k + 1} {n} 0 R=1 MOhm");
        return c;
    }

    // ── what a run says ────────────────────────────────────────────────────────

    /// <summary>One load's figures at the compression asked for, or at its highest drive where it did not get there.</summary>
    /// <param name="Watts">Output power, W.</param><param name="Gain">Transducer gain, dB.</param><param name="AmPm">Phase against small signal, degrees.</param><param name="Input">The device's own input, Ω.</param>
    public sealed record Pulled(Complex Z, double Watts, double Efficiency, double Gain, double AmPm, Complex Input, bool Compressed);

    /// <summary>A load's figures from its drive-up: where its gain has fallen by <paramref name="db"/> from its most, between the two drives round it.</summary>
    public static Pulled? At(Complex z, double db, IReadOnlyList<double> gain, IReadOnlyList<double> watts, IReadOnlyList<double> efficiency, IReadOnlyList<double> ampm, IReadOnlyList<Complex> input)
    {
        int n = 0;
        while (n < gain.Count && double.IsFinite(gain[n]) && double.IsFinite(watts[n])) n++;
        if (n < 2) return null;
        double most = gain[0];
        for (int k = 1; k < n; k++)
        {
            if (gain[k] <= most - db)
            {
                double t = (gain[k - 1] - (most - db)) / (gain[k - 1] - gain[k]);
                double L(IReadOnlyList<double> v) => v[k - 1] + t * (v[k] - v[k - 1]);
                return new(z, watts[k - 1] * Math.Pow(watts[k] / watts[k - 1], t), L(efficiency), most - db, L(ampm), input[k - 1] + t * (input[k] - input[k - 1]), true);
            }
            most = Math.Max(most, gain[k]);
        }
        return new(z, watts[n - 1], efficiency[n - 1], gain[n - 1], ampm[n - 1], input[n - 1], false);
    }

    /// <summary>A grid's figures on the lattice it was made on.</summary>
    /// <param name="Smith">The lattice is even in reflection against <paramref name="Z0"/>; otherwise in R and X.</param>
    public sealed record Lattice(bool Smith, double Z0, double[] X, double[] Y, Pulled?[] At)
    {
        /// <summary>An impedance where the lattice has it.</summary>
        public Complex Place(Complex z) => Smith ? (z - Z0) / (z + Z0) : z;
        public Complex Back(Complex p) => Smith ? Z0 * (1 + p) / (1 - p) : p;

        /// <summary>The pulled loads put on their lattice: every value of the two axes that a load has.</summary>
        public static Lattice Of(bool smith, double z0, IReadOnlyList<Pulled> loads)
        {
            Complex P(Complex z) => smith ? (z - z0) / (z + z0) : z;
            static double[] Axis(IEnumerable<double> v)
            {
                double[] s = [.. v.Order()];
                double tol = 1e-4 * (s[^1] - s[0] + 1e-12);
                return [.. s.Where((q, i) => i == 0 || q - s[i - 1] > tol)];
            }
            double[] x = Axis(loads.Select(l => P(l.Z).Real)), y = Axis(loads.Select(l => P(l.Z).Imaginary));
            var at = new Pulled?[x.Length * y.Length];
            foreach (var l in loads)
            {
                var p = P(l.Z);
                at[Near(y, p.Imaginary) * x.Length + Near(x, p.Real)] = l;
            }
            return new(smith, z0, x, y, at);
        }

        private static int Near(double[] v, double q) => Enumerable.Range(0, v.Length).MinBy(i => Math.Abs(v[i] - q));

        /// <summary>A figure at any load inside the lattice, between its four neighbours; NaN outside.</summary>
        public double Value(Func<Pulled, double> of, Complex z)
        {
            var p = Place(z);
            int i = Cell(X, p.Real), j = Cell(Y, p.Imaginary);
            if (i < 0 || j < 0) return double.NaN;
            double V(int a, int b) => At[b * X.Length + a] is { } q ? of(q) : double.NaN;
            double u = (p.Real - X[i]) / (X[i + 1] - X[i]), w = (p.Imaginary - Y[j]) / (Y[j + 1] - Y[j]);
            // a missing corner with no share in the answer is no reason to have none
            double S(double share, double v) => share < 1e-9 ? 0 : share * v;
            return S((1 - u) * (1 - w), V(i, j)) + S(u * (1 - w), V(i + 1, j)) + S((1 - u) * w, V(i, j + 1)) + S(u * w, V(i + 1, j + 1));
        }

        private static int Cell(double[] v, double q)
        {
            double tol = 1e-6 * (v[^1] - v[0]);
            if (v.Length < 2 || q < v[0] - tol || q > v[^1] + tol) return -1;
            return Math.Clamp(Array.FindLastIndex(v, a => a <= q), 0, v.Length - 2);
        }

        /// <summary>A contour as impedances, its pieces separated by NaN (marching squares on a lattice made <paramref name="finer"/> times as fine by a smooth curve through its points).</summary>
        public Complex[] Contour(Func<Pulled, double> of, double level, int finer = 5)
        {
            double[] v = [.. At.Select(q => q is null ? double.NaN : of(q))];
            var (fx, fy, fv) = Finer(X, Y, v, finer);
            var o = new List<Complex>();
            int nx = fx.Length;
            for (int j = 0; j + 1 < fy.Length; j++)
                for (int i = 0; i + 1 < nx; i++)
                {
                    double a = fv[j * nx + i], b = fv[j * nx + i + 1], c = fv[(j + 1) * nx + i + 1], d = fv[(j + 1) * nx + i];
                    if (!(double.IsFinite(a) && double.IsFinite(b) && double.IsFinite(c) && double.IsFinite(d))) continue;
                    var cut = new List<Complex>();
                    void Edge(double v1, double v2, Complex p1, Complex p2) { if (v1 < level != v2 < level) cut.Add(p1 + (level - v1) / (v2 - v1) * (p2 - p1)); }
                    Complex G(int k, int m) => new(fx[k], fy[m]);
                    Edge(a, b, G(i, j), G(i + 1, j)); Edge(b, c, G(i + 1, j), G(i + 1, j + 1)); Edge(c, d, G(i + 1, j + 1), G(i, j + 1)); Edge(d, a, G(i, j + 1), G(i, j));
                    for (int k = 0; k + 1 < cut.Count; k += 2) { o.Add(Back(cut[k])); o.Add(Back(cut[k + 1])); o.Add(new(double.NaN, double.NaN)); }
                }
            return Joined(o);
        }

        /// <summary>The pieces that share an end made one line, so a legend, a dash and a drawing have few of them.</summary>
        private static Complex[] Joined(List<Complex> pieces)
        {
            var left = new List<(Complex A, Complex B)>();
            for (int i = 0; i + 1 < pieces.Count; i += 3) left.Add((pieces[i], pieces[i + 1]));
            var o = new List<Complex>();
            static bool Same(Complex a, Complex b) => (a - b).Magnitude <= 1e-9 * (1 + a.Magnitude);
            while (left.Count > 0)
            {
                var line = new LinkedList<Complex>([left[^1].A, left[^1].B]);
                left.RemoveAt(left.Count - 1);
                for (bool more = true; more;)
                {
                    more = false;
                    for (int i = left.Count - 1; i >= 0; i--)
                    {
                        var (a, b) = left[i];
                        if (Same(a, line.Last!.Value)) line.AddLast(b); else if (Same(b, line.Last!.Value)) line.AddLast(a);
                        else if (Same(a, line.First!.Value)) line.AddFirst(b); else if (Same(b, line.First!.Value)) line.AddFirst(a); else continue;
                        left.RemoveAt(i);
                        more = true;
                    }
                }
                o.AddRange(line);
                o.Add(new(double.NaN, double.NaN));
            }
            return [.. o];
        }

        /// <summary>The lattice's values between its points by cubics through four of them, or straight lines beside a gap.</summary>
        private static (double[] X, double[] Y, double[] V) Finer(double[] x, double[] y, double[] v, int k)
        {
            static double[] Points(double[] a, int k) => [.. Enumerable.Range(0, (a.Length - 1) * k + 1).Select(i => i / k < a.Length - 1 ? a[i / k] + (a[i / k + 1] - a[i / k]) * (i % k) / k : a[^1])];
            static double Between(Func<int, double> q, int n, int at, double t)
            {
                if (t == 0) return q(at);
                double b = q(at), c = q(at + 1), a = at > 0 ? q(at - 1) : 2 * b - c, d = at + 2 < n ? q(at + 2) : 2 * c - b;
                if (!double.IsFinite(a)) a = 2 * b - c;
                if (!double.IsFinite(d)) d = 2 * c - b;
                return b + 0.5 * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
            }
            double[] fx = Points(x, k), fy = Points(y, k);
            var rows = new double[y.Length][];
            for (int j = 0; j < y.Length; j++) { int row = j; rows[j] = [.. Enumerable.Range(0, fx.Length).Select(i => Between(m => v[row * x.Length + m], x.Length, Math.Min(i / k, x.Length - 1), (double)(i % k) / k))]; }
            var o = new double[fx.Length * fy.Length];
            for (int i = 0; i < fx.Length; i++) for (int j = 0; j < fy.Length; j++) o[j * fx.Length + i] = Between(m => rows[m][i], y.Length, Math.Min(j / k, y.Length - 1), (double)(j % k) / k);
            return (fx, fy, o);
        }
    }

    /// <summary>A step of 1, 2 or 5 times a power of ten that takes a range in about <paramref name="n"/>, and the range on it.</summary>
    public static (double From, double Step, double To) Even(double lo, double hi, int n)
    {
        double raw = Math.Max(hi - lo, 1e-3) / n, ten = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = new[] { 1.0, 2, 5, 10 }.Select(m => m * ten).First(q => q >= 0.999 * raw);
        return (Math.Round(Math.Floor(lo / step + 1e-9) * step, 9), step, Math.Round(Math.Ceiling(hi / step - 1e-9) * step, 9));
    }
}

using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>
/// The placed board's bench asked what its transistors see round DC: from the dies' pads outward with the transistors taken out, the same with
/// them in, from the package's leads as a coaxial probe there reads it, and as the voltage over the current of two tones' difference frequency.
/// </summary>
public static partial class BasebandBench
{
    /// <summary>The pads of a design's paths, in the order every bench here reports them: the drains, then the gates.</summary>
    public static string[] Pads(IEnumerable<PaPath> paths) => [.. Drains(paths), .. paths.Select(p => "G" + p.Upper)];

    /// <summary>The pads whose voltage over current is read under a signal: the drains. A gate's own current round DC is small, so most of its voltage
    /// can come from elsewhere and the ratio is then no impedance.</summary>
    public static string[] Drains(IEnumerable<PaPath> paths) => [.. paths.Select(p => "D" + p.Upper)];

    /// <summary>The paths whose dies a bench has.</summary>
    private static PaPath[] In(IEnumerable<string> lines) =>
        lines.Select(l => Die().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToArray() is var tags && tags.Contains(PaPath.SinglePath[0].Tag) ? [.. PaPath.SinglePath]
            : [.. PaPath.DohertyPaths.Where(p => tags.Contains(p.Tag))];
    private static string Letter(string tag) => PaPath.SinglePath.Concat(PaPath.DohertyPaths).FirstOrDefault(p => p.Tag == tag)?.Upper ?? "D";

    [GeneratedRegex(@"^\s*\w+_die_(main|peak|final):(\S+) (\S+) (\S+)(.*)$")] private static partial Regex Die();
    [GeneratedRegex(@"^\s*\w+_die_(main|peak|final|driver):(\S+) (\S+) (\S+)(.*)$")] private static partial Regex AnyDie();
    [GeneratedRegex(@"^(analysis|measure|V_1Tone:SRC|MOD_Source:SRC|R:RSRC)\b")] private static partial Regex Bench();

    /// <summary>One sweep of the pads and their leads: the first ports are the pads in <see cref="Pads"/>'s order, and with the devices in as many again are their leads.</summary>
    public static string Network(string bench, string package, bool devices, double from, double to, int points)
    {
        var (lines, dies) = Read(bench, package);
        string[] pads = Pads(In(lines));
        if (!devices) lines.RemoveAll(l => Die().IsMatch(l));
        var nets = Lift(lines, package, [.. pads.Select(p => dies.Where(d => d.Pad == p).Select(d => d.Net).ToArray()), .. devices ? pads.Select(p => new[] { Lead(lines, package, p) }) : []]);
        lines.Add("R:RSRC rf 0 R=50");
        for (int i = 0; i < nets.Length; i++) lines.Add($"Port:PB{i + 1} {nets[i]} 0 Num={i + 1} Z=50 Ohm");
        lines.Add($"analysis SP1 type=sparam start={N(from)} stop={N(to)} npts={points} log");
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>Two equal tones round <c>RFfreq</c>, <paramref name="emf"/> volts each behind 50 Ω, stepped through <paramref name="spacings"/>.</summary>
    public static string TwoTone(string bench, string package, double emf, IReadOnlyList<double> spacings)
    {
        var (lines, _) = Read(bench, package);
        Probe(lines);
        var paths = In(lines);
        lines.AddRange([$"df={N(spacings[0])}",
            $"V_nTone:SRC bbsrc 0 NumFreqs=2 Freq[1]=RFfreq-df/2 Freq[2]=RFfreq+df/2 V[1]={N(emf)} V[2]={N(emf)} Vdc=0", "R:RSRC bbsrc rf R=50",
            "analysis HB1 type=hb NumFreqs=2 Tone[1]=RFfreq-df/2 Tone[2]=RFfreq+df/2 MaxHarm=3 MaxMixOrder=3 FFTOverSample=2 Tol=1e-6 DriveStepping=IfNecessary",
            $"analysis SWT type=parametric_sweep Var=df Values={string.Join(",", spacings.Select(N))} Inner=HB1"]);
        // ponytail: with several dies to a device its first one is measured; the dies of one device share their current
        foreach (string p in Drains(paths))
            lines.Add($"measure Vb_{p} = HB1.V(\"{Path(lines, package)}.bb{p}1\",\"(1,-1)\")\nmeasure Ib_{p} = HB1.I(\"{Path(lines, package)}.IB{p}1\",\"(1,-1)\")");
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>A DPD bench with a probe in series with every drain pad and the DPD asked for the impedance there.</summary>
    public static string Probed(string bench)
    {
        var lines = bench.Split('\n').ToList();
        var dies = Probe(lines);
        string key = string.Join(",", Drains(In(lines)).Select(p => string.Join("+", Enumerable.Range(1, dies.Count(d => d == p)).Select(j => $"IB{p}{j}"))));
        return string.Join('\n', lines.Select(l => l.StartsWith("analysis DPD1 ", StringComparison.Ordinal) ? l + $" Baseband=\"{key}\"" : l));
    }

    /// <summary>The bench with each device's heat measured, W, as <c>Heat_main</c>, <c>Heat_peak</c> (or <c>Heat_final</c>) and, in a line-up, <c>Heat_driver</c>: what goes into its dies at drain and gate, DC and
    /// every harmonic, less what comes out. Losses in the wires, the package and the board are not in it.</summary>
    public static string Heated(string bench, string package, int harmonics)
    {
        var lines = bench.TrimEnd('\n').Split('\n').ToList();
        var dies = Probe(lines, gates: true);
        string at = Path(lines, package);
        foreach (var (name, k) in new[] { ("main", "M"), ("peak", "P"), ("final", "F"), ("driver", "D") })
        {
            if (!dies.Any(d => d[1..] == k)) continue;
            var terms = dies.Where(d => d[1..] == k).GroupBy(d => d).SelectMany(g => g.Select((d, i) => (V: $"{at}.bb{d}{i + 1}", I: $"{at}.IB{d}{i + 1}")))
                .SelectMany(p => Enumerable.Range(0, harmonics + 1).Select(n => $"{(n == 0 ? "" : "0.5*")}real(HB1.V(\"{p.V}\",{n})*conj(HB1.I(\"{p.I}\",{n})))"));
            lines.Add($"measure Heat_{name} = {string.Join("+", terms)}");
        }
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>|Z| at each port with the others open, from S at 50 Ω.</summary>
    public static double[] Open(Complex[,] s) => [.. Impedance(s).Select(z => z.Magnitude)];

    /// <summary>The impedance at each port with the others open, from S at 50 Ω: with the transistors out, what a pad sees looking back.</summary>
    public static Complex[] Impedance(Complex[,] s)
    {
        int n = s.GetLength(0);
        var a = new Complex[n, n];
        var b = new Complex[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) { a[i, j] = (i == j ? 1 : 0) - s[i, j]; b[i, j] = (i == j ? 1 : 0) + s[i, j]; }
        var inv = InputSource.Inverse(a);
        return [.. Enumerable.Range(0, n).Select(i => 50 * Enumerable.Range(0, n).Aggregate(Complex.Zero, (t, k) => t + inv[i, k] * b[k, i]))];
    }

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>The bench without its source and analyses, and each die's pads by the package's own nets.</summary>
    private static (List<string> Lines, List<(string Pad, string Net)> Dies) Read(string bench, string package)
    {
        var lines = bench.Split('\n').Where(l => !Bench().IsMatch(l)).ToList();
        var dies = new List<(string, string)>();
        foreach (string l in lines)
            if (Die().Match(l) is { Success: true } m)
                foreach (var (t, g) in new[] { ("G", 3), ("D", 4) }) dies.Add((t + Letter(m.Groups[1].Value), m.Groups[g].Value));
        if (dies.Select(d => d.Item1).Distinct().Count() is not (2 or 4) || !lines.Any(l => l.StartsWith($"define {package} (", StringComparison.Ordinal))) throw new ArgumentException("The bench has no packaged dies.");
        return (lines, dies);
    }

    /// <summary>The package's own net at a lead: where its line starts, or its pin.</summary>
    private static string Lead(List<string> lines, string package, string pad)
    {
        string k = pad[1..], line = $"  MLIN:TL{pad} ";
        return lines.FirstOrDefault(l => l.StartsWith(line, StringComparison.Ordinal)) is { } l ? l[line.Length..].Split(' ')[0] : (pad[0] == 'G' ? "IN_" : "OUT_") + k;
    }

    /// <summary>A probe between each drain pad, and with <paramref name="gates"/> each gate pad, and its die; the pad each stands at.</summary>
    private static List<string> Probe(List<string> lines, bool gates = false)
    {
        var at = new List<string>();
        for (int i = 0; i < lines.Count; i++)
        {
            if ((gates ? AnyDie() : Die()).Match(lines[i]) is not { Success: true } m) continue;
            string k = Letter(m.Groups[1].Value), g = m.Groups[3].Value, d = m.Groups[4].Value;
            int n = at.Count(a => a == "D" + k) + 1;
            string cell = lines[i].TrimStart()[..lines[i].TrimStart().IndexOf(' ')];
            lines[i] = $"  {cell} {(gates ? $"bbG{k}{n}" : g)} bbD{k}{n}{m.Groups[5].Value}";
            lines.Insert(i++, $"  IProbe:IBD{k}{n} {d} bbD{k}{n}");
            if (gates) lines.Insert(i++, $"  IProbe:IBG{k}{n} {g} bbG{k}{n}");
            at.Add("D" + k);
            if (gates) at.Add("G" + k);
        }
        return at;
    }

    /// <summary>Where the package stands from the top of the bench.</summary>
    private static string Path(List<string> lines, string cell)
    {
        var names = new List<string>();
        for (string? of = cell; of is not null;)
        {
            int at = lines.FindIndex(l => l.TrimStart().StartsWith(of + ":", StringComparison.Ordinal));
            if (at < 0) throw new ArgumentException($"The bench does not use {of}.");
            names.Insert(0, lines[at].TrimStart()[(of.Length + 1)..].Split(' ')[0]);
            of = Owner(lines, at);
        }
        return string.Join('.', names);
    }

    private static string? Owner(List<string> lines, int at)
    {
        for (int i = at; i >= 0; i--)
        {
            if (lines[i].StartsWith("end ", StringComparison.Ordinal)) return null;
            if (lines[i].StartsWith("define ", StringComparison.Ordinal)) return lines[i].Split(' ')[1];
        }
        return null;
    }

    /// <summary>Brings nets of a cell out to the top of the bench as pins, each group joined to one; their names there.</summary>
    private static string[] Lift(List<string> lines, string cell, string[][] groups)
    {
        string[] pins = [.. groups.Select((_, i) => $"bb{i + 1}")];
        int head = lines.FindIndex(l => l.StartsWith($"define {cell} (", StringComparison.Ordinal));
        int body = lines[head + 1].TrimStart().StartsWith("parameters", StringComparison.Ordinal) ? head + 2 : head + 1;
        lines.InsertRange(body, groups.SelectMany((g, i) => g.Select((net, j) => $"  R:RBB{i + 1}_{j + 1} {net} {pins[i]} R=1e-6")));
        string add = string.Join(' ', pins);
        for (string? of = cell; of is not null;)
        {
            int def = lines.FindIndex(l => l.StartsWith($"define {of} (", StringComparison.Ordinal));
            lines[def] = lines[def].TrimEnd()[..^1] + $" {add})";
            int at = lines.FindIndex(l => l.TrimStart().StartsWith(of + ":", StringComparison.Ordinal));
            if (at < 0) throw new ArgumentException($"The bench does not use {of}.");
            string[] w = lines[at].Split(' ');
            int key = Array.FindIndex(w, x => x.Contains('='));
            lines[at] = string.Join(' ', key < 0 ? [.. w, add] : [.. w[..key], add, .. w[key..]]);
            of = Owner(lines, at);
        }
        return pins;
    }
}

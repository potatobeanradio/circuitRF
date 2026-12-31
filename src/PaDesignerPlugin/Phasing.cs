// What the output side does to phase: each path from its transistor's channel, Cds included, to the node where the two meet. The S-parameters are of
// the board's own bench with the channel taken out and a port in its place; the voltages and currents at the same two planes are harmonic balance's.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Plugin;

internal static class Phasing
{
    /// <summary>One path at the band's centre, angles in degrees, a delay negative.</summary>
    /// <param name="S">S21's phase over the sweep, continuous, from −360 to 0 at the centre.</param>
    /// <param name="R">What its two ends are terminated in: the resistive part of the channel's load near full power, and of what the node is to this path, Ω.</param>
    /// <param name="Volts">Node voltage over channel voltage, near full power.</param>
    /// <param name="Amps">Current into the node over the channel's current, near full power.</param>
    internal sealed record PathPhase(double[] F, double[] S, double At, (double Channel, double Node) R, double Volts, double Amps);

    /// <summary>What two output paths make: the quarter turns of the type nearest them, and how much longer each is than that, degrees.</summary>
    internal sealed record Combiner(int Main, int Peaking, string Name, double MainOver, double PeakingOver);

    /// <summary>The bench with a port across one device's channel and another at the combining node, the other path cut off there and the output line too.</summary>
    /// <param name="path">0 for the main.</param>
    /// <exception cref="ArgumentException">The bench has no board with a combining tee, or a device is not where it should be.</exception>
    internal static string Bench(string driveup, int path, JsonObject main, JsonObject peak, double from, double to, int points)
    {
        var lines = driveup.Split('\n').Where(l => !Regex.IsMatch(l, @"^(analysis|measure|labelednets|V_1Tone:SRC|R:RSRC)\b")).ToList();
        int tee = Find(l => l.StartsWith("  MTEE:TEE ", StringComparison.Ordinal), "combining tee");
        string board = Owner(tee);
        for (int i = tee; !lines[i].StartsWith("end ", StringComparison.Ordinal); i++)
            if (i != tee) lines[i] = lines[i].Replace(" cn ", " after ");
        for (int i = tee - 1; !lines[i].StartsWith("define ", StringComparison.Ordinal); i--) lines[i] = lines[i].Replace(" cn ", " after ");
        lines[tee] = lines[tee].Replace(" cn ", " PNODE ").Replace(path == 0 ? " pn " : " mn ", " cut ");
        Up(board, "PNODE");
        foreach (var (name, device, k) in new[] { ("main", main, 0), ("peak", peak, 1) })
        {
            int at = Find(l => Regex.IsMatch(l, $@"^define \S*_die_{name} "), $"{name} die");
            string cell = Owner(at);
            while (!lines[at].StartsWith("  ComposedFET:", StringComparison.Ordinal)) if (lines[++at].StartsWith("end ", StringComparison.Ordinal)) throw new ArgumentException($"The {name} die has no fitted transistor.");
            string[] on = [.. lines[at].Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).TakeWhile(t => !t.Contains('='))];
            string[] pins = [.. device["pins"]!.AsArray().Select(p => (string)p!)];
            string Net(string n) => Array.IndexOf(pins, n) is var i and >= 0 ? on[i] : n switch { "di" when k == path => "PCH", "si" when k == path => "PCS", "0" => n, _ => "ch_" + n };
            var c = device["capacitance"]!;
            lines[at] = string.Join('\n', [.. device["network"]!.AsArray().Select(l =>
                {
                    string[] t = ((string)l!).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    // the nets come before the first setting
                    int nets = Array.FindIndex(t, 1, x => x.Contains('=')) is var e and > 0 ? e : t.Length;
                    return "  " + string.Join(' ', t.Select((x, i) => i > 0 && i < nets ? Net(x) : x));
                }),
                $"  C:CCHGS {Net("gi")} {Net("si")} C={N((double)c["cgs"]!)}", $"  C:CCHGD {Net("gi")} {Net("di")} C={N((double)c["cgd"]!)}", $"  C:CCHDS {Net("di")} {Net("si")} C={N((double)c["cds"]!)}"]);
            if (k == path) Up(cell, "PCH PCS");
        }
        lines.AddRange(["R:RRFIN rf 0 R=50", "Port:P1 PCH PCS Num=1 Z=50 Ohm", "Port:P2 PNODE 0 Num=2 Z=50 Ohm", $"analysis SP1 type=sparam start={N(from)} stop={N(to)} npts={points}"]);
        return string.Join('\n', lines) + "\n";

        int Find(Predicate<string> is_, string what) => lines.FindIndex(is_) is var i and >= 0 ? i : throw new ArgumentException($"The bench has no {what}.");
        string Owner(int at)
        {
            while (at >= 0 && !lines[at].StartsWith("define ", StringComparison.Ordinal)) at--;
            return at < 0 ? throw new ArgumentException("The combining tee is not in a cell.") : lines[at].Split(' ')[1];
        }
        // the nets become pins of the cell and of every cell around it
        void Up(string cell, string nets)
        {
            for (string? c = cell; c is not null;)
            {
                int at = Find(l => l.StartsWith($"define {c} (", StringComparison.Ordinal), c);
                lines[at] = lines[at].TrimEnd().TrimEnd(')') + $" {nets})";
                int used = Find(l => l.TrimStart().StartsWith(c + ":", StringComparison.Ordinal), c);
                lines[used] = new Regex(@" (?=\w+=)").Replace(lines[used], $" {nets} ", 1);
                c = lines[used].StartsWith(' ') ? Owner(used) : null;
            }
        }
    }

    /// <summary>A path's phases from its S-parameters (50 Ω) and harmonic balance's phasors near full power.</summary>
    internal static PathPhase Of(double[] f, IReadOnlyList<Complex[,]> s, (Complex V, Complex I, Complex? Node, Complex Into) hb)
    {
        int mid = f.Length / 2;
        Complex node = hb.Node ?? throw new ArgumentException("The run has no combining node.");
        var r = (Parallel(hb.V / hb.I), Parallel(node / hb.Into));
        double[] phase = [.. s.Select(m => Degrees(Through(Impedance(m), r.Item1, r.Item2)))];
        for (int i = 1; i < phase.Length; i++) phase[i] -= 360 * Math.Round((phase[i] - phase[i - 1]) / 360);
        double turn = 360 * Math.Ceiling(phase[mid] / 360);
        phase = [.. phase.Select(p => p - turn)];
        return new PathPhase(f, phase, phase[mid], r, Degrees(node / hb.V), Degrees(hb.Into / hb.I));
    }

    // main and peaking, quarter turns from channel to node: one path inverts and the other does not, or there is no Doherty action
    private static readonly (int Main, int Peaking, string Name)[] Types =
        [(90, 0, "Classic Doherty"), (90, 180, "Doherty"), (270, 0, "Doherty"), (270, 180, "Doherty"), (0, 90, "Inverted Doherty"), (180, 90, "Inverted Doherty"), (0, 270, "Inverted Doherty"), (180, 270, "Inverted Doherty")];

    /// <summary>The Doherty type nearest the two paths' phases, by the larger of their two misses.</summary>
    internal static Combiner Classify(double main, double peaking)
    {
        static double Over(double phase, int turns) => Math.IEEERemainder(-phase - turns, 360);
        var t = Types.MinBy(t => Math.Max(Math.Abs(Over(main, t.Main)), Math.Abs(Over(peaking, t.Peaking))));
        return new Combiner(t.Main, t.Peaking, $"{t.Name}, {t.Main}/{t.Peaking}", Over(main, t.Main), Over(peaking, t.Peaking));
    }

    /// <summary>S21 with a resistance at each end.</summary>
    private static Complex Through(Complex[,] z, double r1, double r2) => 2 * Math.Sqrt(r1 * r2) * z[1, 0] / ((z[0, 0] + r1) * (z[1, 1] + r2) - z[0, 1] * z[1, 0]);
    private static double Parallel(Complex z) => 1 / (1 / z).Real is var r && r > 0 && double.IsFinite(r) ? r : z.Magnitude;
    internal static double Degrees(Complex v) => v.Phase * 180 / Math.PI;

    private static Complex[,] Impedance(Complex[,] s)
    {
        var d = (1 - s[0, 0]) * (1 - s[1, 1]) - s[0, 1] * s[1, 0];
        return new[,]
        {
            { 50 * ((1 + s[0, 0]) * (1 - s[1, 1]) + s[0, 1] * s[1, 0]) / d, 100 * s[0, 1] / d },
            { 100 * s[1, 0] / d, 50 * ((1 - s[0, 0]) * (1 + s[1, 1]) + s[0, 1] * s[1, 0]) / d },
        };
    }

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}

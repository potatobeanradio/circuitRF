using System.Globalization;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>One path of the placed board as a two-port, from the 50 Ω line behind its input match. The main ends at the 50 Ω line after the combiner, with the
/// peaking path left on the node or cut from it at the tee. The peaking path ends where it joins the main, whatever the line there. Joined inside the package,
/// both end at the one output.</summary>
public static class PathStability
{
    /// <summary>Where the ports stand on the board's layout: at the package end of its 50 Ω lines, and at the tee's end of the peaking path's last line.</summary>
    public static IReadOnlyList<(string At, string Label)> Planes(string driveup)
    {
        var last = Regex.Match(driveup, @"^  MLIN:(\w+) (?:pn \S+|\S+ pn) ", RegexOptions.Multiline);
        return [("TLRM", "Main input"), ("TLRP", "Peaking input"), ("TLO", "Main output"), .. last.Success ? new[] { (last.Groups[1].Value + "@TEE", "Peaking output") } : []];
    }

    /// <summary>The bench, from the board's drive-up bench. <paramref name="path"/> is 0 for the main; the gate voltages are the two devices', V.</summary>
    /// <exception cref="ArgumentException">The bench has no board with a line behind each match.</exception>
    public static string Bench(string driveup, int path, bool other, double vgMain, double vgPeak, double from, double to, int points)
    {
        var lines = driveup.Split('\n').Where(l => !Regex.IsMatch(l, @"^(analysis|measure|V_1Tone:SRC|R:RSRC|IProbe:IOUT|R:RL)\b")).ToList();
        string t = path == 0 ? "m" : "p", T = t.ToUpperInvariant();
        if (lines.Any(l => l.StartsWith("  SRLC:CHM wm ", StringComparison.Ordinal))) return Module();

        // the path's two lines leave its nodes, which become pins of the board and of the amplifier around it
        // all that meets the input's line comes off it: the DC block, or the parts of a damper after it
        int behind = Find($"  MLIN:TLR{T} "), cut = 0;
        for (int i = 0; i < lines.Count; i++)
            if (i != behind && lines[i].StartsWith("  ", StringComparison.Ordinal) && lines[i].Contains($" q{t} ", StringComparison.Ordinal)) { lines[i] = lines[i].Replace($" q{t} ", " PLANEIN "); cut++; }
        if (cut == 0) throw new ArgumentException($"Nothing meets the line behind the {(path == 0 ? "main" : "peaking")} input.");
        // joined inside the package, nothing can be cut: each path is seen at the one output, with the other device on it as it is biased
        bool joined = !lines.Any(l => l.StartsWith("  MTEE:TEE ", StringComparison.Ordinal));
        if (path == 0 || joined) Edit("  C:COUT ", " co ", " PLANEOUT ");
        if (!joined && (path == 1 || !other)) Edit("  MTEE:TEE ", " pn ", " cut ");
        // a main with no shunt wires has its supply through the node: a choke carries it past the cut
        if (!joined && (path == 1 || !other) && !lines.Any(l => l.StartsWith("define ", StringComparison.Ordinal) && l.Contains(" VID_M", StringComparison.Ordinal))) lines.Insert(Find("  MTEE:TEE ") + 1, "  L:LCUT pn cut L=1E-05");
        // the node carries the drain supply, which the port must not load
        if (path == 1 && !joined) lines.Insert(Find("  MTEE:TEE ") + 1, "  C:CPLANE pn PLANEOUT C=1E-06");
        string board = Owner(Find(joined ? "  MLIN:TLO " : "  MTEE:TEE ")), amp = Owner(Find($"  {board}:"));
        foreach (string cell in new[] { board, amp })
        {
            int at = Find($"define {cell} (");
            lines[at] = lines[at].TrimEnd().TrimEnd(')') + " PLANEIN PLANEOUT)";
            int used = lines.FindIndex(l => l.TrimStart().StartsWith(cell + ":", StringComparison.Ordinal));
            lines[used] = new Regex(@" (?=\w+=)").Replace(lines[used], " PLANEIN PLANEOUT ", 1);
        }
        string[] top = lines[lines.FindIndex(l => l.StartsWith(amp + ":", StringComparison.Ordinal))].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Set("Vg_main", vgMain);
        Set("Vg_peak", vgPeak);
        lines.AddRange([$"R:RRFIN {top[1]} 0 R=50", $"R:RRFOUT {top[2]} 0 R=50", "Port:P1 PLANEIN 0 Num=1 Z=50 Ohm", "Port:P2 PLANEOUT 0 Num=2 Z=50 Ohm",
            $"analysis SP1 type=sparam start={N(from)} stop={N(to)} npts={points}"]);
        return string.Join('\n', lines) + "\n";

        // in a module each path runs from its arm of the splitter, where both have the splitter's impedance, to the output's pad; the other is cut at the tee
        string Module()
        {
            Edit(path == 0 ? "  SRLC:CHM " : "  SRL:LLP ", $" w{t} ", " PLANEIN ");
            if (!other) Edit("  MTEE:TEE ", path == 0 ? " pn " : " mn ", " cut ");
            for (string cell = Owner(Find("  MTEE:TEE ")); ;)
            {
                int at = Find($"define {cell} ("), used = lines.FindIndex(l => l.TrimStart().StartsWith(cell + ":", StringComparison.Ordinal));
                lines[at] = lines[at].TrimEnd().TrimEnd(')') + " PLANEIN)";
                lines[used] = new Regex(@" (?=\w+=)").Replace(lines[used], " PLANEIN ", 1);
                if (lines[used].StartsWith(' ')) { cell = Owner(used); continue; }
                string[] top = lines[used].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Set("Vg_main", vgMain);
                Set("Vg_peak", vgPeak);
                lines.AddRange([$"R:RRFIN {top[1]} 0 R=50", "Port:P1 PLANEIN 0 Num=1 Z=50 Ohm", $"Port:P2 {top[2]} 0 Num=2 Z=50 Ohm", $"analysis SP1 type=sparam start={N(from)} stop={N(to)} npts={points}"]);
                return string.Join('\n', lines) + "\n";
            }
        }

        // a chip capacitor may have its own R and L
        int Find(string start) => lines.FindIndex(l => l.StartsWith(start, StringComparison.Ordinal) || start.StartsWith("  C:", StringComparison.Ordinal) && l.StartsWith("  SRLC:" + start[4..], StringComparison.Ordinal)) is var i and >= 0 ? i : throw new ArgumentException($"The bench has no {start.Trim()}.");
        void Edit(string start, string was, string now)
        {
            int i = Find(start), at = lines[i].IndexOf(was, StringComparison.Ordinal);
            if (at < 0) throw new ArgumentException($"{start.Trim()} is not on{was}.");
            lines[i] = lines[i][..at] + now + lines[i][(at + was.Length)..];
        }
        string Owner(int at)
        {
            while (at >= 0 && !lines[at].StartsWith("define ", StringComparison.Ordinal)) at--;
            return at < 0 ? throw new ArgumentException("The board is not in a cell.") : lines[at].Split(' ')[1];
        }
        void Set(string name, double v)
        {
            int i = lines.FindIndex(l => Regex.IsMatch(l, $@"^{name}\s*="));
            if (i < 0) throw new ArgumentException($"The bench has no {name}.");
            lines[i] = $"{name}={N(v)}";
        }
    }

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}

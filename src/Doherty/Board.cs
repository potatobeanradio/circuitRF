using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace CircuitRF.Doherty;

/// <summary>A straight microstrip line as it is cut, m.</summary>
public readonly record struct Strip(double Width, double Length);

/// <summary>What the amplifier's board is cut from: each device's output lines from its drain lead to the node, the lines after the node, and each gate's
/// match from its lead back to 50 Ω. The first line of each output path and each gate line start on the packaged product (<see cref="PackagedSpec.LineLength"/>).</summary>
public sealed record BoardSpec
{
    public required IReadOnlyList<Strip> Main { get; init; }
    public required IReadOnlyList<Strip> Peaking { get; init; }
    public required IReadOnlyList<Strip> Common { get; init; }
    /// <summary>Each gate's match, main then peaking: a 50 Ω line from the wide line under the lead to where the impedance is lowest and real, and the
    /// quarter-wave line from there to 50 Ω.</summary>
    public required IReadOnlyList<Strip> Runs { get; init; }
    public required IReadOnlyList<Strip> Gates { get; init; }
    /// <summary>How much longer the peaking input is than the main's between the splitter and the matches, degrees; negative, the main's.</summary>
    public required double LagDeg { get; init; }
    /// <summary>Width of a 50 Ω line, and what a degree of one is long.</summary>
    public required double Fifty { get; init; }
    public required double PerDegree { get; init; }
    /// <summary>The splitter's quarter-wave arms, main then peaking, and the lines that bring its outputs back to 50 Ω (none for an even split).</summary>
    public required IReadOnlyList<Strip> Arms { get; init; }
    public IReadOnlyList<Strip> Outs { get; init; } = [];
    /// <summary>The line under each gate lead on the product, main then peaking, m wide.</summary>
    public required IReadOnlyList<double> GateWidths { get; init; }
    public double OutputCap { get; init; } = 33e-12;
    public double SupplyCap { get; init; } = 10e-6;
    public double SupplyBypass { get; init; } = 12e-12;
    /// <summary>The gates' bias line, a quarter wave of thin line, and the bypass capacitor behind its resistor.</summary>
    public required Strip GateFeed { get; init; }
    public double GateShort { get; init; } = 12e-12;
    /// <summary>Between the line and that capacitor, Ω: the line turns it into a high impedance in band, and either side of the band it damps the gates.</summary>
    public double GateDamp { get; init; } = 2;
}

/// <summary>The damped least squares the board's trim is solved with: its variables are factors near one, each step of the Jacobian a simulation.</summary>
public static class TwoWayFit
{
    public static double Solve(Func<double[], double[]> f, double[] x, double[] lo, double[] hi) => TwoWay.DampedLeastSquares(f, x, lo, hi, 6, 5e-3, 4);

    /// <summary>The damped step from residuals and their slopes, one row per variable; null where it has none.</summary>
    public static double[]? Step(double[][] slope, double[] miss, double damping)
    {
        int n = slope.Length;
        var a = new double[n, n + 1];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++) a[i, j] = slope[i].Zip(slope[j], (p, q) => p * q).Sum();
            a[i, i] += damping;
            a[i, n] = -slope[i].Zip(miss, (p, q) => p * q).Sum();
        }
        // symmetric and positive with any damping: no pivoting
        for (int c = 0; c < n; c++)
        {
            if (!(a[c, c] > 0)) return null;
            for (int r = 0; r < n; r++)
                if (r != c) { double m = a[r, c] / a[c, c]; for (int j = c; j <= n; j++) a[r, j] -= m * a[c, j]; }
        }
        return [.. Enumerable.Range(0, n).Select(i => a[i, n] / a[i, i])];
    }
}

/// <summary>
/// The amplifier on its board: the packaged product with its splitter, input matches, combiner, output line and bias parts, all in microstrip and chip
/// parts, as one cell with a schematic and a layout. The schematic is the circuit that is simulated and the layout is made from it, so there is one
/// board and not two. The main's lines run straight from its drain lead to the node on its own axis; the peaking lines come up to the node from beside it.
/// </summary>
public static class DohertyBoard
{
    private const double Edge = 3e-3;

    /// <summary>The parts of the board in netlist lines, each with where its layout stands.</summary>
    private sealed class Artwork
    {
        public readonly StringBuilder Body = new();
        public readonly List<string> Place = [];
        public double Left, Right, Top, Bottom;

        public void Put(string line, string name, double x, double y, double turn)
        {
            (x, y) = (Grid(x), Grid(y));
            Body.AppendLine("  " + line);
            Place.Add(string.Create(CultureInfo.InvariantCulture, $"{name}={x * 1e3:0.####}mm,{y * 1e3:0.####}mm,{(turn % 360 + 360) % 360:0}"));
            Reach(x, y);
        }

        public void Reach(double x, double y) => (Left, Right, Top, Bottom) = (Math.Min(Left, x), Math.Max(Right, x), Math.Max(Top, y), Math.Min(Bottom, y));

        /// <summary>A line of one width through right-angle corners, from <paramref name="a"/> to <paramref name="z"/>: its runs are signed lengths,
        /// along x and y in turn. Returns its length on the centre line.</summary>
        public double Path(string name, string a, string z, double w, double x, double y, bool alongX, params double[] runs)
        {
            // each corner on the grid, so the last run still ends where it was sent
            (x, y) = (Grid(x), Grid(y));
            var (gx, gy) = (x, y);
            var (ex, ey) = (x, y);
            bool along = alongX;
            double[] whole = new double[runs.Length];
            for (int i = 0; i < runs.Length; i++, along = !along)
            {
                if (along) { ex += runs[i]; whole[i] = Grid(ex) - gx; gx = Grid(ex); }
                else { ey += runs[i]; whole[i] = Grid(ey) - gy; gy = Grid(ey); }
            }
            runs = whole;
            double total = 0;
            string at = a;
            for (int i = 0; i < runs.Length; i++, alongX = !alongX)
            {
                bool last = i == runs.Length - 1;
                double run = runs[i], sign = Math.Sign(run), before = i > 0 ? w / 2 : 0, after = last ? 0 : w / 2;
                double heading = alongX ? (sign > 0 ? 0 : 180) : sign > 0 ? 90 : 270, straight = Math.Abs(run) - before - after;
                (double dx, double dy) = alongX ? (sign, 0.0) : (0.0, sign);
                string next = last ? z : $"{name.ToLowerInvariant()}{i}a";
                Put($"MLIN:{name}{i + 1} {at} {next} W={Mm(w)} L={Mm(straight)}", $"{name}{i + 1}", x + dx * before, y + dy * before, heading);
                (x, y, at) = (x + dx * (Math.Abs(run)), y + dy * (Math.Abs(run)), next);
                total += Math.Abs(run);
                if (last) break;
                double to = !alongX ? (runs[i + 1] > 0 ? 0 : 180) : runs[i + 1] > 0 ? 90 : 270, turn = ((to - heading) % 360 + 540) % 360 - 180;
                next = $"{name.ToLowerInvariant()}{i}b";
                Put($"MMITER:{name}B{i + 1} {at} {next} W={Mm(w)} Angle={turn:0} deg M=0.5", $"{name}B{i + 1}", x - dx * w / 2, y - dy * w / 2, heading);
                at = next;
            }
            Reach(x, y);
            return total;
        }
    }

    // Everything stands on whole micrometres, and a width is an even number of them: pieces rounded each for itself part by a hair where they meet
    private static double Grid(double m) => Math.Round(m * 1e6) / 1e6;
    private static double Even(double m) => Math.Round(m * 5e5) / 5e5;

    internal static string Mm(double m) => (m * 1e3).ToString("0.####", CultureInfo.InvariantCulture) + " mm";

    /// <summary>Half the span between a chip part's pads, m, on the footprint this board gives it.</summary>
    private static double Half(string chip) => chip switch { "0402" => 0.4e-3, "0603" => 0.725e-3, "0805" => 0.95e-3, _ => 1.5e-3 };

    /// <summary>The board's cell; <paramref name="notes"/> takes what of it does not match the design.</summary>
    /// <param name="product">The packaged product and its pins, in order; <paramref name="pin"/> where each is on its layout and which way out it faces.</param>
    public static PlacedCell Cell(string name, string product, string productText, IReadOnlyList<string> pins, Func<string, (double X, double Y)> pin, BoardSpec s,
        SplitterDesign split, bool models, List<string> notes)
    {
        static Strip Whole(Strip l) => new(Even(l.Width), Grid(l.Length));
        s = s with
        {
            Main = [.. s.Main.Select(Whole)], Peaking = [.. s.Peaking.Select(Whole)], Common = [.. s.Common.Select(Whole)], Runs = [.. s.Runs.Select(Whole)], Gates = [.. s.Gates.Select(Whole)],
            Arms = [.. s.Arms.Select(Whole)], Outs = [.. s.Outs.Select(Whole)], GateFeed = Whole(s.GateFeed), Fifty = Even(s.Fifty), GateWidths = [.. s.GateWidths.Select(Even)],
        };
        var a = new Artwork();
        string[] tag = ["M", "P"];
        double w50 = s.Fifty;
        a.Put($"{product}:XP {string.Join(" ", pins.Select(p => p.ToLowerInvariant()))} F=F{(models ? " Heat=Heat" : "")}", "XP", 0, 0, 0);

        // the output: main straight to the node, peaking beside it and up
        var (mx, my) = pin("OUT_M");
        var (px, py) = pin("OUT_P");
        double wm = s.Main[^1].Width, wp = s.Peaking[^1].Width, half = wp / 2;
        double node = mx + s.Main.Sum(l => l.Length), x = mx;
        for (int i = 0; i < s.Main.Count; i++)
        {
            bool last = i == s.Main.Count - 1;
            double l = s.Main[i].Length - (last ? half : 0);
            a.Put($"MLIN:TLM{i + 1} {(i == 0 ? "out_m" : $"m{i}")} {(last ? "mn" : $"m{i + 1}")} W={Mm(s.Main[i].Width)} L={Mm(l)}", $"TLM{i + 1}", x, my, 0);
            x += l;
        }
        double wc = s.Common[0].Width, arm = Math.Max(wm, wc) / 2 + 0.5e-3;
        a.Put($"MTEE:TEE mn cn pn W1={Mm(wm)} W2={Mm(wc)} W3={Mm(wp)} L1={Mm(half)} L2={Mm(half)} L3={Mm(arm)}", "TEE", node - half, my, 0);
        x = px;
        for (int i = 0; i < s.Peaking.Count - 1; i++)
        {
            a.Put($"MLIN:TLP{i + 1} {(i == 0 ? "out_p" : $"p{i}")} p{i + 1} W={Mm(s.Peaking[i].Width)} L={Mm(s.Peaking[i].Length)}", $"TLP{i + 1}", x, py, 0);
            x += s.Peaking[i].Length;
        }
        {
            string from = s.Peaking.Count > 1 ? $"p{s.Peaking.Count - 1}" : "out_p";
            // to the tee's branch, its length counted to the edge of the line it meets
            double dx = node - x, up = my - arm - py, want = s.Peaking[^1].Length - 0.5e-3, spare = want - dx - up, least = 2.25 * wp;   // half of it holds two bends' halves, and a little line between
            if (dx < 1.2 * wp) notes.Add("The peaking lines are longer than the main's, so the board cannot bring them to the node.");
            if (spare < least) spare = spare > least / 2 ? least : 0;
            double got = spare > 0 ? a.Path("TPN", from, "pn", wp, x, py, true, dx / 2, -spare / 2, dx / 2, up + spare / 2) : a.Path("TPN", from, "pn", wp, x, py, true, dx, up);
            if (Math.Abs(got - want) > 0.5e-3) notes.Add(string.Create(CultureInfo.InvariantCulture, $"The board's last peaking line is {(got - want) * 1e3:+0.0;−0.0} mm from the design's."));
        }
        x = node + half;
        for (int i = 0; i < s.Common.Count; i++)
        {
            double l = s.Common[i].Length - (i == 0 ? half : 0);
            a.Put($"MLIN:TLC{i + 1} {(i == 0 ? "cn" : $"c{i}")} c{i + 1} W={Mm(s.Common[i].Width)} L={Mm(l)}", $"TLC{i + 1}", x, my, 0);
            x += l;
        }
        x = Series(a, $"C:COUT c{s.Common.Count} co C={Placement.N(s.OutputCap)}", "COUT", x, my, 0, "0805");
        a.Put($"MLIN:TLO co RFOUT W={Mm(w50)} L={Mm(Edge + 1e-3)}", "TLO", x, my, 0);
        a.Reach(x + Edge + 1e-3, my);

        // the drain supplies on the bias leads: a line, its bypass and its baseband capacitor to ground beside it
        for (int k = 0; k < 2; k++)
        {
            string vid = $"VID_{tag[k]}";
            if (!pins.Contains(vid)) continue;
            var (vx, vy) = pin(vid);
            double out1 = k == 0 ? 1 : -1, wide = 2.1e-3;
            a.Put($"MLIN:TLS{tag[k]} {vid.ToLowerInvariant()} VDD{tag[k]} W={Mm(wide)} L=9 mm", $"TLS{tag[k]}", vx, vy, 0);
            Shunt(a, $"CS{tag[k]}", vid.ToLowerInvariant(), "C", s.SupplyBypass, vx + 1.2e-3, vy + out1 * wide / 2, out1, "0603");
            Shunt(a, $"CB{tag[k]}", vid.ToLowerInvariant(), "C", s.SupplyCap, vx + 5e-3, vy + out1 * wide / 2, out1, "1210");
        }

        // the gates: a chip part in the line, the quarter-wave line, and 50 Ω back to the splitter, the longer way round for the device that waits
        double gap = 2 * Half("0603"), port = Grid((gap + w50) / 2);
        double[] back = new double[2];
        for (int k = 0; k < 2; k++)
        {
            string t = tag[k], g = $"in_{t.ToLowerInvariant()}";
            var (gx, gy) = pin($"IN_{t}");
            string n = t.ToLowerInvariant();
            double q = Series(a, $"C:CG{t} {g} q{n} C={Placement.N(s.OutputCap)}", $"CG{t}", gx, gy, 180, "0805");
            a.Put($"MLIN:TLR{t} q{n} u{n} W={Mm(s.Runs[k].Width)} L={Mm(s.Runs[k].Length)}", $"TLR{t}", q, gy, 180);
            a.Put($"MLIN:TLQ{t} u{n} s{n} W={Mm(s.Gates[k].Width)} L={Mm(s.Gates[k].Length)}", $"TLQ{t}", q - s.Runs[k].Length, gy, 180);
            back[k] = q - s.Runs[k].Length - s.Gates[k].Length;
            // the gate bias: a quarter wave of thin line off the lead's own, up and back beside the match, a resistor, then a capacitor to ground. The
            // line turns the resistor into a high impedance in band; either side of it, and against the ring of the line and the gate's capacitance, it damps the gate
            double out1 = k == 0 ? 1 : -1, by = gy + out1 * s.GateWidths[k] / 2, wf = s.GateFeed.Width, rise = Math.Min(4e-3, s.GateFeed.Length / 3);
            a.Path($"TLB{t}", g, $"vr{n}", wf, gx + wf / 2 + 0.2e-3, by, false, out1 * rise, -(s.GateFeed.Length - rise));
            double vx = gx + wf / 2 + 0.2e-3 - (s.GateFeed.Length - rise), vy = by + out1 * rise;
            vx = Series(a, $"R:RG{t} vr{n} vb{n} R={Placement.N(s.GateDamp)}", $"RG{t}", vx, vy, 180, "0603");
            a.Put($"MLIN:TLV{t} vb{n} VG{t} W=1.6 mm L=9 mm", $"TLV{t}", vx, vy, 180);
            Shunt(a, $"CV{t}", $"vb{n}", "C", s.GateShort, vx - 0.9e-3, vy + out1 * 0.8e-3, out1, "0603");         // clear of the resistor's body
            Shunt(a, $"CW{t}", $"vb{n}", "C", s.SupplyCap, vx - 3.4e-3, vy + out1 * 0.8e-3, out1, "1210");
        }
        var (_, gm) = pin("IN_M");
        var (_, gp) = pin("IN_P");
        double from50 = Math.Min(back[0], back[1]), lag = s.LagDeg * s.PerDegree;         // + in the peaking output, − in the main's
        double reach = 14e-3, start = Grid(from50 - reach), mid = Grid((gm + gp) / 2);
        // each output's length back to the splitter, but for the detour: the one that waits goes round by as much again
        double straightM = back[0] - start + Math.Abs(gm - mid - port), straightP = back[1] - start + Math.Abs(mid - port - gp), need = lag - (straightP - straightM);
        double[] detour = need >= 0 ? [0, need / 2] : [-need / 2, 0];
        for (int k = 0; k < 2; k++)
        {
            double out1 = k == 0 ? 1 : -1, y0 = mid + out1 * port, rise = Math.Abs((k == 0 ? gm : gp) - y0), wide = back[k] - start;
            string n = tag[k].ToLowerInvariant();
            if (detour[k] > w50 * 1.2) a.Path($"TS{tag[k]}", $"w{n}", $"s{n}", w50, start, y0, true, 3e-3, out1 * (rise + detour[k]), wide - 6e-3, -out1 * detour[k], 3e-3);
            else a.Path($"TS{tag[k]}", $"w{n}", $"s{n}", w50, start, y0, true, 3e-3, out1 * rise, wide - 3e-3);
            a.Reach(start, y0 + out1 * (rise + detour[k]));
        }
        // the splitter: a tee, an arm each way round a rectangle, and the resistor across the gap they close on
        const double High = 6.5e-3;
        double root = Math.Sqrt(split.PowerRatio), wa = Math.Max(s.Arms[0].Width, s.Arms[1].Width), stub = wa / 2 + 0.5e-3;
        double last1 = s.Outs.Count > 0 ? Math.Max(s.Outs[0].Length, s.Outs[1].Length) : 0, across = Math.Min(s.Arms[0].Length, s.Arms[1].Length) - 2 * High + port;
        double joint = Grid(start - last1 - stub), tee = Grid(joint - across);
        a.Put($"MTEE:PDT am ap rfi W1={Mm(s.Arms[0].Width)} W2={Mm(s.Arms[1].Width)} W3={Mm(w50)} L1={Mm(w50 / 2)} L2={Mm(w50 / 2)} L3={Mm(stub)}", "PDT", tee, mid + w50 / 2, 270);
        for (int k = 0; k < 2; k++)
        {
            double out1 = k == 0 ? 1 : -1, wk = s.Arms[k].Width, more = (s.Arms[k].Length - Math.Min(s.Arms[0].Length, s.Arms[1].Length)) / 2;
            string t = tag[k], n = t.ToLowerInvariant();
            a.Path($"PDA{t}", $"a{n}", $"e{n}", wk, tee, mid + out1 * w50 / 2, false, out1 * (High + more - w50 / 2), across, -out1 * (High + more - port - w50 / 2));
            string branch = s.Outs.Count > 0 ? $"o{n}" : $"w{n}";
            a.Put($"MTEE:PDO{t} {(k == 0 ? $"r{n} e{n}" : $"e{n} r{n}")} {branch} W1={Mm(wk)} W2={Mm(wk)} W3={Mm(w50)} L1={Mm(w50 / 2)} L2={Mm(w50 / 2)} L3={Mm(stub)}", $"PDO{t}",
                joint, mid + out1 * port - w50 / 2, 90);
            if (s.Outs.Count > 0) a.Put($"MLIN:PDQ{t} o{n} w{n} W={Mm(s.Outs[k].Width)} L={Mm(last1)}", $"PDQ{t}", joint + stub, mid + out1 * port, 0);
        }
        a.Put($"R:RW rp rm R={Placement.N(split.Z0 * (root + 1 / root))} Footprint=smt:0603@N", "RW", joint, mid, 90);
        a.Put($"MLIN:TLI RF rfi W={Mm(w50)} L={Mm(Edge + 1e-3)}", "TLI", tee - stub - Edge - 1e-3, mid, 0);
        a.Reach(tee, mid + High); a.Reach(tee, mid - High);

        var supplies = tag.Where(t => pins.Contains($"VID_{t}")).Select(t => "VDD" + t);
        var b = new StringBuilder(productText);
        b.AppendLine($"define {name} (RF RFOUT {string.Join(" ", supplies)} VGM VGP)");
        b.AppendLine("  parameters F=" + Placement.N(split.Centre) + (models ? " Heat=1" : ""));
        b.Append(a.Body);
        b.AppendLine($"end {name}");
        return new PlacedCell(name, "board", b.ToString(), new Dictionary<string, string>())
        {
            Derive = new JsonObject { ["frame"] = "layout", ["place"] = new JsonArray([.. a.Place.Select(p => (JsonNode)p)]), ["view3d"] = true }.ToJsonString(),
            Files = new Dictionary<string, string> { [name + ".clay"] = Outline(a.Left, a.Bottom - 7e-3, a.Right, a.Top + 7e-3) },
        };
    }

    /// <summary>A chip part in a line that runs along <paramref name="turn"/> (0 or 180), from the line's end at x: where the line goes on.</summary>
    private static double Series(Artwork a, string line, string name, double x, double y, double turn, string chip)
    {
        double sign = turn == 0 ? 1 : -1, h = Half(chip);
        a.Put($"{line} Footprint=smt:{chip}@N", name, x + sign * h, y, turn);
        return x + sign * 2 * h;
    }

    /// <summary>A chip part from a line's edge out to a ground via.</summary>
    private static void Shunt(Artwork a, string name, string net, string kind, double value, double x, double edge, double out1, string chip)
    {
        double h = Half(chip);
        a.Put($"{kind}:{name} {net} {name.ToLowerInvariant()} {kind}={Placement.N(value)} Footprint=smt:{chip}@N", name, x, edge + out1 * h, out1 > 0 ? 90 : 270);
        a.Put($"VIAGND:V{name} {name.ToLowerInvariant()} 0", "V" + name, x, edge + out1 * (2 * h + 0.6e-3), 0);
    }

    private static string Outline(double x0, double y0, double x1, double y1)
    {
        static long D(double m) => (long)Math.Round(m * 1e9 / 1e5) * 100000;
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 10000, ["Pins"] = new JsonArray(),
            ["Shapes"] = new JsonArray(new JsonObject
            {
                ["$type"] = "Rect", ["X1"] = D(x0), ["Y1"] = D(y0), ["X2"] = D(x1), ["Y2"] = D(y1), ["Layer"] = new JsonObject { ["Layer"] = 8, ["Datatype"] = 0 },
            }),
            ["Instances"] = new JsonArray(),
        }.ToJsonString();
    }
}

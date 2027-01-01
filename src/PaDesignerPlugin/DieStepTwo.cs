// A Doherty on one die (form factor MMIC): its first values, and the two paths matched together. The output is tuned to what each transistor is to see where the
// peaking one turns on and at the peak; harmonic balance then says which phase and which peaking gate voltage suit the transistors, and the splitter, the delay and
// both input matches are tuned to give that phase.
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static partial class DieStep
{
    /// <summary>The peaking transistor's gate voltage, V.</summary>
    internal static double Gate(DieSpec s) => s.Place.Models is { } m ? m[1].Vgs : ((Level1Device)s.Place.Problem.Devices[1]).GateBias;
    private static PlaceSpec Gated(PlaceSpec place, double volts) => place.Models is { } m ? place with { Models = [m[0], m[1] with { Vgs = volts }] }
        : place with { Problem = place.Problem with { Devices = [place.Problem.Devices[0], (Level1Device)place.Problem.Devices[1] with { GateBias = volts }] } };

    private static (DieSpec Spec, string Why) SpecOfTwo(Inputs inp, Phase4 p4, PlaceSpec place, DieProcess process)
    {
        var p = place.Problem;
        var (main, peaking) = ((Level1Device)p.Devices[0], (Level1Device)p.Devices[1]);
        double w0 = 2 * Math.PI * p.Centre, er = DieTechnology.Er(inp), quarter = Quarter(er, p.Centre), vdd = main.Vdd;
        // one input whatever the rest of the design has; more than 4 dB to one side and a splitter's arms cannot be made, and the peaking gate voltage makes up for it
        double split = inp.DieSplit is { } typed ? Math.Pow(10, typed / 10) : place.Splitter?.PowerRatio ?? peaking.Input.AvailablePower / main.Input.AvailablePower;
        place = place with { Splitter = new() { Kind = SplitterKind.Wilkinson, Centre = p.Centre, PowerRatio = double.IsFinite(split) ? Math.Clamp(split, 0.5, 2.5) : 1 } };
        var want = PaDie.Wanted(p);
        // where the two drains meet: the whole peak power at the peaking transistor's swing; and the quarter wave that shows the main what it asks for there
        double node = peaking.SwingLimit * peaking.SwingLimit / (2 * inp.PeakPower), z0 = Math.Sqrt(want.Break * node), inverter = z0 / w0, own = 1 / (w0 * z0);
        double c1 = PaDie.Inside(main), c2 = PaDie.Inside(peaking);

        double power = inp.TempAt == "CW peak" ? inp.PeakPower : inp.AveragePower;
        double eff = Math.Max(0.1, p4.Grid.EfficiencyAtPower(p4.Grid.Nf / 2, Math.Min(power, 0.999 * p4.Grid.PeakPower(p4.Grid.Nf / 2))).Efficiency);
        double dc = power / eff / vdd, swing = Math.Sqrt(2 * power * node);
        double keep = node > 50 ? Math.Sqrt(node / 50 - 1) / (w0 * node) : 0, feed = Math.Min(1 / (w0 * w0 * Math.Max(c2 + own - keep, 0.2 * c2)), 6e-9);
        double q = Math.Sqrt(Math.Max(node, 50) / Math.Min(node, 50) - 1), series = Math.Max(q * Math.Min(node, 50) / w0, 0.05e-9);
        double wf = PaDie.Width(process, dc, swing / (w0 * feed)), ws = PaDie.Width(process, 0, Math.Sqrt(2 * power / node)), wc = PaDie.Width(process, dc, swing / z0);
        // the main transistor's surplus over the inverter's own capacitor, resonated
        double over = c1 - own, shunt = Math.Min(1 / (w0 * w0 * Math.Max(over, 1e-15)), 6e-9);

        double Added(int k, double mm, double perMm) => place.Models is { } m && m[k].GateOhm > 0.01 ? m[k].GateOhm : Math.Max(0.5, perMm / mm);
        (double R, double Q, double L) Input(Level1Device d, double rg) { double r = d.Rin + rg, qi = Math.Sqrt(Math.Max(50 / r - 1, 0.1)); return (r, qi, (qi * r + 1 / (w0 * d.Cgs)) / w0); }
        double rg = Added(0, main.WidthMm, inp.GateRMm), rg2 = Added(1, peaking.WidthMm, inp.GateRPeakMm > 0 ? inp.GateRPeakMm : inp.GateRMm);
        var (i1, i2) = (Input(main, rg), Input(peaking, rg2));
        // the uneven Wilkinson at 50 Ω, its arms and the delay as sections of a spiral between two capacitors
        double k2 = place.Splitter.PowerRatio, kr = Math.Sqrt(k2), zb = 50 * Math.Sqrt((1 + k2) / (k2 * kr)), za = k2 * zb, turn = Math.PI / 2, delay = 50 * Math.Sin(turn) / w0, half = Math.Tan(turn / 2) / 50 / w0;

        const double Wi = 10e-6;
        var (no, dO) = PaDie.SpiralFor(series, ws, er);
        var auto = Choose(quarter, Math.Max(inp.DieW, inp.DieH), new[] { (series, ws), (inverter, wc) }.Min(l => { var (n, d) = PaDie.SpiralFor(l.Item1, l.Item2, er); return PaDie.Spiral(n, d, l.Item2, er).Resonance; }), p.Centre, true);
        DieMatch How(string choice) => choice switch { "Lumped" => DieMatch.Lumped, "Loaded line" => DieMatch.Loaded, "Distributed" => DieMatch.Distributed, _ => auto.How };
        var (output, input) = (How(inp.DieOut), How(inp.DieIn));
        double Line(double l, double z) => Math.Min(l * w0 / z * quarter * 2 / Math.PI, quarter);
        var set = new Dictionary<string, double>
        {
            ["Hc"] = inverter, ["Lc"] = output == DieMatch.Distributed ? quarter : Line(inverter, 60), ["Wc"] = PaDie.WidthOf(process, z0),
            ["Hs"] = series, ["Lo"] = Line(series, 55), ["Co"] = node < 50 ? q / 50 / w0 : 0.05e-12, ["So"] = 0.4 * quarter, ["Cbo"] = 1 / (w0 * 5),
            ["Hf"] = feed, ["Lf"] = quarter * 2 / Math.PI * Math.Atan(w0 * feed / 50), ["Cby"] = 1 / (w0 * 3),
            ["Cbi"] = 1 / (w0 * 5), ["Cbi2"] = 1 / (w0 * 5), ["Hi"] = i1.L, ["Hi2"] = i2.L, ["Li"] = Line(i1.L, 80), ["Li2"] = Line(i2.L, 80),
            ["Ci"] = i1.Q / 50 / w0, ["Ci2"] = i2.Q / 50 / w0, ["Si"] = 0.6 * quarter, ["Si2"] = 0.6 * quarter,
            ["Ha"] = za / w0, ["Hb"] = zb / w0, ["Hd"] = delay, ["Wa"] = PaDie.WidthOf(process, za), ["Wb"] = PaDie.WidthOf(process, zb), ["Wd"] = PaDie.WidthOf(process, 50),
            ["La"] = input == DieMatch.Distributed ? quarter : Line(za / w0, 80), ["Lb"] = input == DieMatch.Distributed ? quarter : Line(zb / w0, 80), ["Ld"] = input == DieMatch.Distributed ? quarter : Line(delay, 80),
            ["Csi"] = (1 / za + 1 / zb) / w0, ["Csm"] = 1 / (za * w0), ["Csp"] = 1 / (zb * w0) + half, ["Csd"] = half, ["Ri"] = 50 * (kr + 1 / kr),
            ["Rg"] = rg, ["Rg2"] = rg2, ["Rb"] = 50, ["Cgb"] = 1 / (w0 * 5), [PaDie.Sheet] = (double)inp.DieTechnology!["constants"]!["TfrSheetResistance"]!,
        };
        void Spiral(string end, double l, double w) => (set["N" + end], set["D" + end]) = PaDie.SpiralFor(l, w, er);
        Spiral("c", inverter, wc); (set["No"], set["Do"]) = (no, dO); Spiral("f", feed, wf); Spiral("i", i1.L, Wi); Spiral("i2", i2.L, Wi); Spiral("a", za / w0, Wi); Spiral("b", zb / w0, Wi); Spiral("d", delay, Wi);
        if (over <= 0) set["Cm"] = Math.Max(-over, 0.03e-12);
        else { set["Hm"] = shunt; set["Lm"] = quarter * 2 / Math.PI * Math.Atan(w0 * shunt / 50); set["Cmb"] = 1 / (w0 * 3); Spiral("m", shunt, wc); }
        foreach (var (part, value) in inp.DieParts) set[part] = value * One(part);
        var s = new DieSpec
        {
            Place = Driven(inp, inp.DieGate != 0 ? Gated(place, inp.DieGate) : place), Process = process, Output = output, Input = input, Off = inp.DieOff,
            FeedW = wf, SeriesW = ws, CombinerW = wc, OutVolts = vdd + Math.Sqrt(2 * inp.PeakPower * 50), Set = set,
        };
        return (s with { Pads = FloorStep.Pads(inp, s), PadPitch = inp.PadPitch }, auto.Why);
    }

    /// <summary>What a splitter with its two matches gives two gates, from its scattering parameters at 50 Ω: the reflection at its input, each path's share of the power with
    /// the film resistor in front of its gate, which alone may have a resistance to take any in, and the peaking gate's voltage over the main's.</summary>
    internal static (Complex In, double Main, double Peaking, Complex Ratio) Split(Complex[,] s, Complex main, Complex peaking, double film1, double film2)
    {
        Complex g1 = (main - 50) / (main + 50), g2 = (peaking - 50) / (peaking + 50);
        // b = S·a with each gate sending back Γ·b
        Complex a11 = 1 - s[1, 1] * g1, a12 = -s[1, 2] * g2, a21 = -s[2, 1] * g1, a22 = 1 - s[2, 2] * g2, d = a11 * a22 - a12 * a21;
        Complex b1 = (s[1, 0] * a22 - a12 * s[2, 0]) / d, b2 = (a11 * s[2, 0] - a21 * s[1, 0]) / d;
        static double Power(Complex b, Complex g, double r) => Math.Pow((b * (1 - g)).Magnitude, 2) * r / 50;
        return (s[0, 0] + s[0, 1] * g1 * b1 + s[0, 2] * g2 * b2, Power(b1, g1, main.Real + film1), Power(b2, g2, peaking.Real + film2), b2 * (1 + g2) / (b1 * (1 + g1)));
    }

    private static DieSpec? MatchTwo(Inputs inp, JsonNode? id, DieSpec s, double[] fs, int harmonics, JsonArray messages)
    {
        const int Points = 13;
        var p = s.Place.Problem;
        double peak = inp.PeakPower, average = inp.AveragePower, k2 = s.Place.Splitter!.PowerRatio;
        double[] inside = [.. p.Devices.Select(PaDie.Inside)];

        // the efficiency at the average power over the band, and no peak power given away for it: 1 dB short costs as much as 15 points
        double Merit(Drive d) => fs.Select((_, f) => d.EffAt(f, average) - 0.15 * Math.Max(0, 10 * Math.Log10(peak / Math.Max(d.Peak(f), 1e-3)))).Average();
        // the best die that was simulated, which is what it ends with: on solved metal the one it starts from too
        (DieSpec Die, double Merit)? kept = null;
        void Seen(DieSpec d, Drive of) { if (Merit(of) is var m && double.IsFinite(m) && m > (kept?.Merit ?? double.NegativeInfinity)) kept = (d, m); }
        if (s.Around is not null)
        {
            if (DriveUp(inp, id, s, fs, Points, messages, harmonics) is not { } was) return null;
            Seen(s, was);
        }
        // what the metal loses counts for more there: a few capacitors can show a fair load through a network that takes the power itself
        double loss = s.Around is null ? 0.1 : 0.2;

        Designer.Say("Tuning the combiner and the output", 0.05);
        // a line between two blocks is a part of theirs that is there already
        var first = s.Set;
        for (int k = 0; k < 3 && s.Ways is { } w && s.Solves.Count == 0; k++)
        {
            double Less(string name, double by) => first.TryGetValue(name, out double l) ? Math.Max(0.2 * l, l - by) : 0;
            var set = new Dictionary<string, double>(s.Set);
            void Shorten(string name, double by) { if (set.ContainsKey(name)) set[name] = Less(name, by); }
            if (s.Output != DieMatch.Lumped) { Shorten("Lc", w.Between("D", "Q1.2", "X_comb.1") + w.Between("DP", "X_comb.2", "Q2.2")); Shorten("Lf", w.Between("DP", "Q2.2", "X_dfeed.1")); Shorten("Lm", w.Between("D", "Q1.2", "X_shunt.1")); }
            if (s.Input != DieMatch.Lumped) Shorten("Ld", w.Between("WP", "X_arm2.2", "X_delay.1") + w.Between("SP", "X_delay.2", "X_in2.1"));
            s = Joined(inp, s with { Set = set }, id);
        }
        for (int pass = 0; pass < Passes(s, s.Output); pass++)
        {
        if (Tune(inp, id, s, PaDie.Side(s, true), PaDie.Ports(s, true), fs, m => [.. m.SelectMany((x, k) =>
            {
                var l = PaDie.Loads(PaDie.Seen(x, fs[k], inside), p);
                return new[] { l.Break.Real, l.Break.Imaginary, 0.7 * l.Main.Real, 0.7 * l.Main.Imaginary, 0.7 * l.Peaking.Real, 0.7 * l.Peaking.Imaginary, loss * Db(l.ThroughBreak), loss * Db(l.ThroughPeak) };
            })], messages) is not { } tuned) return null;
        s = Joined(inp, s with { Set = tuned }, id);
        }

        double drive = s.Place.DrivePower;
        // a run whose smallest drive is already past the average has no efficiency there: it is taken last, the one nearest the middle first
        double Of(Drive[] runs, int k) => Merit(runs[k]) is var m && double.IsFinite(m) ? m : -100 - Math.Abs(k - runs.Length / 2);
        for (int round = 0; round < 3; round++)
        {
            double at = 0.15 + 0.25 * round;
            s = s with { Place = s.Place with { DrivePower = drive } };
            // the phase, then the peaking transistor's gate voltage
            Designer.Say("Harmonic balance: the phase between the paths", at);
            double[] turns = s.On(PaDie.InputMatch) ? round == 0 ? [.. Enumerable.Range(0, 12).Select(k => 30.0 * k)] : [.. Enumerable.Range(-3, 7).Select(k => (round == 1 ? 15.0 : 8) * k)] : [0, 1];
            if (DriveUps(inp, id, s, fs, Points, messages, harmonics, ("turn", turns)) is not { } phases) return null;
            // a first drive that leaves every phase short of the peak says nothing of them: at a high frequency there is less gain than the device promises
            for (int more = 0; round == 0 && more < 3 && phases.Max(d => d.Peak(1)) is var got && got < 0.7 * peak; more++)
            {
                drive *= Math.Clamp(1.5 * peak / Math.Max(got, 1e-3), 1.5, 6);
                s = s with { Place = s.Place with { DrivePower = drive } };
                if ((phases = DriveUps(inp, id, s, fs, Points, messages, harmonics, ("turn", turns))!) is null) return null;
            }
            int best = Enumerable.Range(0, phases.Length).MaxBy(k => Of(phases, k));
            var ran = phases[best];

            Complex[] Gates(Func<Drive, Complex[]> of, double part) => [.. fs.Select((_, f) => of(ran)[ran.At(f, Math.Min(peak, ran.Peak(f)) * part)])];
            Complex[] g1 = Gates(d => d.Gate, 0.5), g2 = Gates(d => d.Gate2, 0.9);
            double f1 = PaDie.GateFilm(s) ? s.Set["Rg"] : 0, f2 = PaDie.GateFilm(s, "2") ? s.Set["Rg2"] : 0;
            if (!g1.All(z => Matchable(z, f1)) || !g2.All(z => Matchable(z, f2))) { messages.Add(NoGate(s, [g1, g2])); return null; }

            // the gates' phase as the network gives it now and the line that suited them best behind it: what the network is to give itself
            string[] mine = PaDie.Side(s, false), ports = PaDie.Ports(s, false);
            if (Networks(inp, id, s, mine, ports, [s.Set], fs[0], fs[^1], fs.Length, messages) is not { } now) return null;
            double[] wanted = [.. fs.Select((f, k) => Split(now[0][k], g1[k], g2[k], f1, f2).Ratio.Phase - turns[best] * Math.PI / 180 * f / p.Centre)];
            Designer.Say("Tuning the splitter and the inputs", at + 0.1);
            if (Tune(inp, id, s, mine, ports, fs, m => [.. m.SelectMany((x, k) =>
                {
                    var q = Split(x, g1[k], g2[k], f1, f2);
                    double off = Math.IEEERemainder(q.Ratio.Phase - wanted[k], 2 * Math.PI);
                    return new[] { q.In.Real, q.In.Imaginary, 0.5 * off, 0.25 * Math.Log(Math.Max(q.Peaking, 1e-6) / Math.Max(q.Main, 1e-6) / k2), 0.1 * Db(q.Main + q.Peaking) };
                })], messages) is not { } matched) return null;
            s = Joined(inp, s with { Set = matched }, id);

            Designer.Say("Harmonic balance: the peaking gate voltage", at + 0.17);
            double step = round == 0 ? 0.5 : 0.2, mid = Gate(s);
            double[] volts = [.. Enumerable.Range(-3, 7).Select(k => mid + step * k)];
            if (DriveUps(inp, id, s, fs, Points, messages, harmonics, ("Vg_peak", volts)) is not { } gates) return null;
            int v = Enumerable.Range(0, gates.Length).MaxBy(k => Of(gates, k));
            ran = gates[v];
            s = s with { Place = Gated(s.Place, volts[v]) };
            Seen(s, ran);

            // the bench's full drive a little past the peak at every frequency, from the gain near it; transistors that give no more are not driven harder for it
            drive = Math.Clamp(1.4 * fs.Select((_, f) =>
            {
                double most = ran.Peak(f), before = Enumerable.Range(0, Points - 3).Max(x => ran.Pout[f * Points + x]);
                int c = ran.At(f, Math.Min(peak, 0.97 * most));
                return drive * Math.Pow(Evaluator.Linspace(0.1, 1, Points)[c % Points], 2) * (most < 1.06 * before ? 1 : Math.Max(1, peak / most));
            }).Max(), drive / 4, 4 * drive);
        }
        return s.Around is not null && kept is { } best1 ? best1.Die : s with { Place = s.Place with { DrivePower = drive } };
    }
}

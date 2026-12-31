using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>One row of §8.1's theory: what the peaking device must do for a design, from its turn-on alone.</summary>
/// <param name="TurnOn">βB, the drive at which the peaking device turns on, (1 + α)/λ.</param>
/// <param name="ConductionDeg">Its conduction angle at peak, 2·arccos βB.</param>
/// <param name="K">Its drive-times-size product relative to the main, πα/(φ − sin φ).</param>
/// <param name="CapabilityNeeded">Peak current it needs, × the main's: k(1 − βB).</param>
/// <param name="Used">The share of its current capability that uses, at <paramref name="SizeRatio"/>.</param>
/// <param name="InputRatioDb">Its input power over the main's (drive power ∝ W·V²): k²/r.</param>
/// <param name="GainGivenUpDb">Total input over the main's alone: 1 + k²/r.</param>
public sealed record SplitTheory(double OboDb, double Alpha, double SizeRatio, double TurnOn, double ConductionDeg, double K,
    double CapabilityNeeded, double Used, double InputRatioDb, double GainGivenUpDb);

/// <summary>The peaking device's turn-on moved to <paramref name="Scale"/> of nominal: efficiency at the back-off, average
/// efficiency over the signal, and the gain spread (AM-AM) over drive.</summary>
public sealed record BiasRow(double Scale, double BreakEfficiency, double AverageEfficiency, double AmAmDb);

/// <summary>§8.1, what theory needs: the split and the gate bias.</summary>
public static class InputTheory
{
    public static double TurnOn(double oboDb, double alpha, double nu = 1) => (1 + alpha * nu) / TwoWay.Lambda(TwoWay.DipDb(oboDb, alpha, nu));

    /// <summary>The row for a design of <paramref name="oboDb"/>, power ratio <paramref name="alpha"/> and peaking
    /// periphery <paramref name="sizeRatio"/> × the main's.</summary>
    public static SplitTheory Split(double oboDb, double alpha, double sizeRatio, double nu = 1)
    {
        double b = Math.Clamp(TurnOn(oboDb, alpha, nu), 1e-6, 1 - 1e-9);
        double phi = 2 * Math.Acos(b);
        double k = Math.PI * alpha / (phi - Math.Sin(phi));
        double cap = k * (1 - b), ratio = k * k / sizeRatio;
        return new SplitTheory(oboDb, alpha, sizeRatio, b, phi * 180 / Math.PI, k, cap, cap / sizeRatio,
            10 * Math.Log10(ratio), 10 * Math.Log10(1 + ratio));
    }

    /// <summary>The peaking turn-on moved to each of <paramref name="scales"/> × nominal (an ideal device's turn-on, or a
    /// level-1 device's gate bias), at the centre. Efficiency at <see cref="PaProblem.OboDb"/> below the specified
    /// peak, average over <paramref name="signal"/> at the same back-off, and the gain spread above a fifth of full drive.</summary>
    public static IReadOnlyList<BiasRow> Bias(PaProblem p, IReadOnlyList<double> scales, SignalDistribution signal, int peaking = 1)
    {
        var rows = new List<BiasRow>();
        var xs = Evaluator.Linspace(0.02, 1, 60);
        foreach (double s in scales)
        {
            var q = WithBias(p, peaking, s);
            var g = Evaluator.Solve(q, [p.Centre], xs);
            double target = p.SpecifiedPeak / TwoWay.Lambda(p.OboDb);
            var (amam, _) = InputDesign.Spread(g, 0, 0.2);
            rows.Add(new BiasRow(s, g.EfficiencyAtPower(0, target).Efficiency,
                g.AverageEfficiency(0, p.SpecifiedPeak / TwoWay.Lambda(signal.PaprDb), signal).Efficiency, amam));
        }
        return rows;
    }

    /// <summary>Every level-1 device's threshold moved up by <paramref name="dv"/> volts (§8.1, threshold spread): the
    /// same as its gate bias moved down.</summary>
    public static PaProblem ThresholdShift(PaProblem p, double dv)
        => p with { Devices = [.. p.Devices.Select(d => d is Level1Device l ? l with { GateBias = l.GateBias - dv } : d)] };

    /// <summary>The peaking device's gate bias rising by <paramref name="volts"/> at full drive (envelope tracking).</summary>
    public static PaProblem WithEnvelopeBias(PaProblem p, double volts, int peaking = 1)
    {
        var devs = p.Devices.ToArray();
        if (devs[peaking] is Level1Device d) devs[peaking] = d with { EnvelopeBias = volts };
        return p with { Devices = devs };
    }

    /// <summary>The problem with the peaking device's turn-on scaled by <paramref name="scale"/>.</summary>
    public static PaProblem WithBias(PaProblem p, int peaking, double scale)
    {
        var devs = p.Devices.ToArray();
        var drives = p.Drives.ToArray();
        if (devs[peaking] is Level1Device d) devs[peaking] = d with { GateBias = d.GateBias * scale };
        else drives[peaking] = drives[peaking] with { TurnOn = drives[peaking].TurnOn * scale };
        return p with { Devices = devs, Drives = drives };
    }
}

/// <summary>The input side's free values (§8.8's redesign): the reactance of each device's match as a multiple of the
/// matched one (detuning), the common drive, the split (peaking source EMF over its matched value), the phase offset
/// added to the peaking lag, and the peaking gate bias as a multiple of its value.</summary>
public sealed record InputVars(double MainDetune = 1, double PeakingDetune = 1, double Drive = 1, double Split = 1,
    double PhaseDeg = 0, double Bias = 1)
{
    public double[] ToArray() => [MainDetune, PeakingDetune, Drive, Split, PhaseDeg, Bias];
    public static InputVars From(double[] v) => new(v[0], v[1], v[2], v[3], v[4], v[5]);
}

/// <summary>What the input search is held to. Defaults are §8.8's: peak at least 95 % of the specified, the drains no
/// more than 2.5 % past the supply; with <see cref="AmPmDeg"/> set, AM-PM held to it and AM-AM to <see cref="AmAmDb"/>.</summary>
public sealed record InputGoal
{
    public double PeakFloor { get; init; } = 0.95;
    public double SwingMargin { get; init; } = 0.025;
    /// <summary>AM-PM limit, degrees; zero for none.</summary>
    public double AmPmDeg { get; init; }
    public double AmAmDb { get; init; } = 2;
    /// <summary>The most extra drive either device may be given over its matched design, dB (assumed: 10 dB, which
    /// covers §8.8's 9 dB).</summary>
    public double MaxDriveDb { get; init; } = 10;
    public int Evaluations { get; init; } = 260;
}

/// <summary>An input design judged: worst efficiency at the back-off over the frequencies, the lowest peak, the largest
/// AM-AM and AM-PM, the drive it costs (transducer gain at full drive, worst), and the merit searched on.</summary>
public sealed record InputResult(InputVars Vars, PaProblem Problem, Grid Grid, double WorstEfficiency, double PeakW,
    double AmAmDb, double AmPmDeg, double GainDb, double MaxSwing, double Merit);

/// <summary>§8.8 item 3 and D-12: the input designed for the whole load trajectory, with the output solved with it.</summary>
public static class InputDesign
{
    /// <summary>The level-1 problem of a phase-4 output design: its ideal devices become level-1 devices of the same
    /// widths, peak currents and turn-on (Cds stays in the network, so the devices carry Cgd, Cgs and Rin), and the inputs
    /// are matched <paramref name="how"/> (at drive <paramref name="matchDrive"/> for a break-point or drive match).</summary>
    public static PaProblem FromOutput(OutputDesign d, PerMm perMm, InputMatch how, double matchDrive, PackagedPaths? package = null)
    {
        var p = Level1.FromIdeal(d.Problem(), [.. d.Paths.Select(q => q.Mm)], perMm with { Cds = 0 }, absorbOutput: false);
        // packaged (DOH-13): the product's drain paths in the network, and each match made at the product's input pin,
        // through the board line, the gate lead and the gate wires
        return package is null ? InputMatching.Match(p, how, matchDrive)
            : InputMatching.Match(package.Network(p, d), how, matchDrive, package.GateSegments);
    }

    /// <summary>Applies <paramref name="v"/> to a problem whose inputs are matched (each input path's first element is
    /// its series match).</summary>
    public static PaProblem Apply(PaProblem matched, InputVars v, int peaking = 1)
    {
        var devs = matched.Devices.ToArray();
        var drives = matched.Drives.ToArray();
        for (int k = 0; k < devs.Length; k++)
        {
            if (devs[k] is not Level1Device d) continue;
            bool pk = k == peaking;
            var el = d.Input.Elements.ToList();
            if (el.Count > 0) el[0] = Detune(el[0], pk ? v.PeakingDetune : v.MainDetune);
            devs[k] = d with
            {
                Input = d.Input with { Elements = el, Emf = d.Input.Emf * v.Drive * (pk ? v.Split : 1) },
                GateBias = pk ? d.GateBias * v.Bias : d.GateBias,
            };
            if (pk) drives[k] = drives[k] with { PhaseDeg = drives[k].PhaseDeg + v.PhaseDeg };
        }
        return matched with { Devices = devs, Drives = drives };
    }

    /// <summary>A series element's reactance times <paramref name="s"/>: L × s, C ÷ s.</summary>
    private static Element Detune(Element e, double s)
        => e.Kind != ElementKind.Series || s == 1 ? e : e with { L = e.L * s, C = e.C > 0 ? e.C / s : 0 };

    /// <summary>Gain spread (dB) and phase spread (degrees, unwrapped) of the output over drives above
    /// <paramref name="from"/> of full drive: AM-AM and AM-PM as §8.8 reads them.</summary>
    public static (double AmAm, double AmPm) Spread(Grid g, int fi, double from = 0.1)
    {
        double gMin = double.PositiveInfinity, gMax = double.NegativeInfinity, pMin = double.PositiveInfinity, pMax = double.NegativeInfinity;
        double prev = double.NaN, off = 0;
        for (int xi = 0; xi < g.Nx; xi++)
        {
            double x = g.Drives[xi];
            if (x <= from + 1e-9) continue;
            var v = g.LoadVoltage[g.Index(fi, xi)];
            if (!double.IsFinite(v.Real) || v.Magnitude <= 0) continue;
            double gd = 20 * Math.Log10(v.Magnitude / x), ph = v.Phase * 180 / Math.PI;
            if (!double.IsNaN(prev)) { while (ph + off - prev > 180) off -= 360; while (ph + off - prev < -180) off += 360; }
            ph += off; prev = ph;
            gMin = Math.Min(gMin, gd); gMax = Math.Max(gMax, gd); pMin = Math.Min(pMin, ph); pMax = Math.Max(pMax, ph);
        }
        return double.IsFinite(gMax) ? (gMax - gMin, pMax - pMin) : (double.NaN, double.NaN);
    }

    public static InputResult Judge(PaProblem matched, InputVars v, InputGoal goal, double[] fs, double[] drives)
    {
        var p = Apply(matched, v);
        var g = Evaluator.Solve(p, fs, drives);
        double target = p.SpecifiedPeak / TwoWay.Lambda(p.OboDb);
        double worst = double.PositiveInfinity, peak = double.PositiveInfinity, amam = 0, ampm = 0, gain = double.PositiveInfinity, swing = 0;
        for (int fi = 0; fi < fs.Length; fi++)
        {
            var (e, reached) = g.EfficiencyAtPower(fi, target);
            worst = Math.Min(worst, reached && double.IsFinite(e) ? e : 0);
            peak = Math.Min(peak, g.PeakPower(fi));
            var (a, b) = Spread(g, fi);
            amam = Math.Max(amam, double.IsFinite(a) ? a : 99); ampm = Math.Max(ampm, double.IsFinite(b) ? b : 999);
            gain = Math.Min(gain, g.TransducerGainDb(fi, g.Nx - 1));
            for (int xi = 0; xi < g.Nx; xi++)
                for (int k = 0; k < g.Nd; k++)
                    swing = Math.Max(swing, g.Voltage[g.Index(fi, xi) * g.Nd + k].Magnitude / p.Devices[k].Vdd);
        }
        double m = 100 * worst
                   - 0.95 * Math.Max(0, 100 * goal.PeakFloor - 100 * peak / p.SpecifiedPeak)
                   - 1.2 * Math.Max(0, 100 * (swing - 1 - goal.SwingMargin));
        double extra = 20 * Math.Log10(Math.Max(v.Drive, v.Drive * v.Split));
        m -= 5 * Math.Max(0, extra - goal.MaxDriveDb);
        if (goal.AmPmDeg > 0) m -= 3 * Math.Max(0, ampm - goal.AmPmDeg) + 5 * Math.Max(0, amam - goal.AmAmDb);
        if (!double.IsFinite(m)) m = -1e3;
        return new InputResult(v, p, g, worst, peak, amam, ampm, gain, swing, m);
    }

    /// <summary>The input search: Nelder-Mead on the six values (the scales in log), from the matched design and from a
    /// detuned, harder-driven start, then once more from the best. Returns the best judged design.</summary>
    public static InputResult Search(PaProblem matched, InputGoal goal, double[] fs, double[] drives, CancellationToken ct = default)
    {
        if (matched.Devices.Count == 1) return SearchOne(matched, goal, fs, drives, ct);
        InputResult? best = null;
        InputResult Eval(double[] u)
        {
            var v = new InputVars(Math.Exp(u[0]), Math.Exp(u[1]), Math.Exp(u[2]), Math.Exp(u[3]), 90 * u[4], Math.Exp(u[5]));
            var r = Judge(matched, v, goal, fs, drives);
            if (best is null || r.Merit > best.Merit) best = r;
            return r;
        }
        double[] U(InputVars v) => [Math.Log(v.MainDetune), Math.Log(v.PeakingDetune), Math.Log(v.Drive), Math.Log(v.Split), v.PhaseDeg / 90, Math.Log(v.Bias)];
        int each = Math.Max(30, goal.Evaluations / 3);
        foreach (var start in Starts(matched, goal, fs, drives, ct))
        {
            ct.ThrowIfCancellationRequested();
            NelderMead(u => -Eval(u).Merit, U(start), 0.12, each, ct);
        }
        NelderMead(u => -Eval(u).Merit, U(best!.Vars), 0.06, each, ct);
        return best!;
    }

    /// <summary>One path's: its match's reactance and its drive, from the match as made and from a detuned one.</summary>
    private static InputResult SearchOne(PaProblem matched, InputGoal goal, double[] fs, double[] drives, CancellationToken ct)
    {
        InputResult? best = null;
        double Cost(double[] u)
        {
            var r = Judge(matched, new InputVars(Math.Exp(u[0]), Drive: Math.Exp(u[1])), goal, fs, drives);
            if (best is null || r.Merit > best.Merit) best = r;
            return -r.Merit;
        }
        int each = Math.Max(30, goal.Evaluations / 3);
        foreach (double detune in new[] { 1, 0.85, 1.15 }) NelderMead(Cost, [Math.Log(detune), 0.1], 0.12, each, ct);
        NelderMead(Cost, [Math.Log(best!.Vars.MainDetune), Math.Log(best.Vars.Drive)], 0.04, each, ct);
        return best;
    }

    /// <summary>Where the search starts: round the circle of peaking phases, as matched and detuned, each with the drive and split that give both
    /// gates the swing their peak currents need at the centre; the two best judged, at least 60° apart, beside the matched design itself.</summary>
    private static List<InputVars> Starts(PaProblem matched, InputGoal goal, double[] fs, double[] drives, CancellationToken ct)
    {
        var devs = matched.Devices.Cast<Level1Device>().ToArray();
        double[] want = [.. devs.Select(Swing)];
        var tried = new System.Collections.Concurrent.ConcurrentBag<(double Merit, InputVars V)>();
        var from = new[] { (1.0, 1.0), (0.8, 0.9) }.SelectMany(t => Enumerable.Range(0, 12).Select(i => new InputVars(t.Item1, t.Item2, 1, 1, 30 * i - 180))).ToArray();
        Parallel.ForEach(from, new ParallelOptions { CancellationToken = ct }, start =>
        {
            var v = start;
            for (int round = 0; round < 5; round++)
            {
                var g = Evaluator.Solve(Apply(matched, v), [matched.Centre], [1]);
                double Up(int k) => Math.Clamp(want[k] / Math.Max(g.GateVoltage[k].Magnitude, 1e-9), 0.3, 3);
                double main = v.Drive * Up(0), peaking = v.Drive * v.Split * Up(1);
                if (!double.IsFinite(main) || !double.IsFinite(peaking)) return;
                v = v with { Drive = main, Split = peaking / main };
            }
            tried.Add((Judge(matched, v, goal, fs, drives).Merit, v));
        });
        var order = tried.OrderByDescending(t => t.Merit).ThenBy(t => t.V.PhaseDeg).Select(t => t.V).ToList();
        var picked = new List<InputVars> { new() };
        if (order.Count > 0) picked.Add(order[0]);
        if (order.Skip(1).FirstOrDefault(v => Math.Abs(Math.IEEERemainder(v.PhaseDeg - order[0].PhaseDeg, 360)) >= 60) is { } other) picked.Add(other);
        return picked;
    }

    /// <summary>The gate swing at which a device gives its peak current, V.</summary>
    private static double Swing(Level1Device d)
    {
        double lo = 0, hi = 1;
        while (d.Current(hi).Fundamental < d.PeakCurrent && hi < 1e3) hi *= 2;
        for (int i = 0; i < 50; i++) { double m = 0.5 * (lo + hi); if (d.Current(m).Fundamental < d.PeakCurrent) lo = m; else hi = m; }
        return hi;
    }

    private static void NelderMead(Func<double[], double> f, double[] x0, double step, int evaluations, CancellationToken ct)
    {
        int n = x0.Length;
        var pts = new double[n + 1][];
        var val = new double[n + 1];
        pts[0] = (double[])x0.Clone(); val[0] = f(pts[0]);
        for (int i = 0; i < n; i++) { var p = (double[])x0.Clone(); p[i] += step; pts[i + 1] = p; val[i + 1] = f(p); }
        int used = n + 1;
        while (used < evaluations)
        {
            ct.ThrowIfCancellationRequested();
            var order = Enumerable.Range(0, n + 1).OrderBy(i => val[i]).ToArray();
            pts = [.. order.Select(i => pts[i])]; val = [.. order.Select(i => val[i])];
            if (Math.Abs(val[n] - val[0]) < 1e-4) break;
            var c = new double[n];
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) c[j] += pts[i][j] / n;
            double[] At(double t) => [.. c.Select((v, j) => v + t * (pts[n][j] - v))];
            var r = At(-1); double fr = f(r); used++;
            if (fr < val[0])
            {
                var e = At(-2); double fe = f(e); used++;
                if (fe < fr) { pts[n] = e; val[n] = fe; } else { pts[n] = r; val[n] = fr; }
            }
            else if (fr < val[n - 1]) { pts[n] = r; val[n] = fr; }
            else
            {
                var k = fr < val[n] ? At(-0.5) : At(0.5); double fk = f(k); used++;
                if (fk < Math.Min(fr, val[n])) { pts[n] = k; val[n] = fk; }
                else
                {
                    for (int i = 1; i <= n; i++) { pts[i] = [.. pts[i].Select((v, j) => pts[0][j] + 0.5 * (v - pts[0][j]))]; val[i] = f(pts[i]); used++; }
                }
            }
        }
    }

    /// <summary>The peaking lag behind the main wanted at each frequency (§8.1, phase alignment): at each, the extra lag
    /// within ±90° that gives the best efficiency at the back-off while keeping the peak floor, added to the lag the
    /// problem has there. The splitter is then fitted to it.</summary>
    public static double[] WantedLag(PaProblem p, double[] fs, double[] drives, InputGoal goal, int peaking = 1)
    {
        var wanted = new double[fs.Length];
        double target = p.SpecifiedPeak / TwoWay.Lambda(p.OboDb);
        for (int i = 0; i < fs.Length; i++)
        {
            double Score(double delta)
            {
                var drv = p.Drives.ToArray();
                drv[peaking] = drv[peaking] with { PhaseDeg = drv[peaking].PhaseDeg + delta };
                var g = Evaluator.Solve(p with { Drives = drv }, [fs[i]], drives);
                var (e, reached) = g.EfficiencyAtPower(0, target);
                return (reached && double.IsFinite(e) ? 100 * e : 0) - 0.95 * Math.Max(0, 100 * goal.PeakFloor - 100 * g.PeakPower(0) / p.SpecifiedPeak);
            }
            double best = 0, bs = Score(0);
            for (double d = -90; d <= 90; d += 10) { double v = Score(d); if (v > bs) { bs = v; best = d; } }
            for (double step = 4; step >= 1; step /= 2)
                foreach (double d in new[] { best - step, best + step }) { double v = Score(d); if (v > bs) { bs = v; best = d; } }
            wanted[i] = p.Drives[peaking].Lag(fs[i] / p.Centre, 1) * 180 / Math.PI + best;
        }
        return wanted;
    }

    /// <summary>One device's input from the break point to peak: the reflection its source sees (0 at the drive the match
    /// was made at), the transducer gain and the phase of the output, each against drive.</summary>
    public static (double[] Drive, Complex[] Gamma, double[] GainDb, double[] PhaseDeg) Trajectory(Grid g, int fi, int k, double from)
    {
        var d = (Level1Device)g.Problem.Devices[k];
        double f = g.Frequencies[fi];
        var c = Element.Chain(d.Input.Elements, f, g.Problem.Centre);
        var xs = new List<double>(); var gs = new List<Complex>(); var gn = new List<double>(); var ph = new List<double>();
        double ref0 = double.NaN;
        for (int xi = 0; xi < g.Nx; xi++)
        {
            if (g.Drives[xi] < from - 1e-9) continue;
            var zpin = g.InputImpedance[g.Index(fi, xi) * g.Nd + k];
            if (zpin == Complex.Zero) continue;
            var z = (c.A * zpin + c.B) / (c.C * zpin + c.D);
            var v = g.LoadVoltage[g.Index(fi, xi)];
            double p = v.Phase * 180 / Math.PI;
            if (double.IsNaN(ref0)) ref0 = p;
            xs.Add(g.Drives[xi]);
            gs.Add((z - d.Input.SourceR) / (z + d.Input.SourceR));
            gn.Add(g.TransducerGainDb(fi, xi));
            ph.Add(Math.IEEERemainder(p - ref0, 360));
        }
        return ([.. xs], [.. gs], [.. gn], [.. ph]);
    }

    /// <summary>θPM of §6.2 from the solve: the peaking current's lag behind the main's just after turn-on, less its lag at
    /// full drive, degrees. Positive brings the two nearer to quadrature at turn-on on the usual branch.</summary>
    public static double ThetaPm(Grid g, int fi, double turnOn, int peaking = 1)
    {
        double Lag(int xi)
        {
            int i = g.Index(fi, xi) * g.Nd;
            return (g.Current[i].Phase - g.Current[i + peaking].Phase) * 180 / Math.PI;
        }
        int on = Enumerable.Range(0, g.Nx).FirstOrDefault(xi => g.Drives[xi] > turnOn + 0.05 && g.Current[g.Index(fi, xi) * g.Nd + peaking].Magnitude > 0, g.Nx - 1);
        return Math.IEEERemainder(Lag(on) - Lag(g.Nx - 1), 360);
    }
}

/// <summary>§8.1, two inputs as a benchmark: at each frequency, the efficiency at the back-off when the peaking current's
/// amplitude and phase relative to the main's are free (ideal devices, class-B DC, each drain held to its swing limit).
/// It is never a design: it says how much the output network could give with a perfect drive.</summary>
public static class TwoDrives
{
    /// <summary>Efficiency at the back-off and the peaking lag behind the main that gives it, at each frequency.</summary>
    public static (double[] Efficiency, double[] LagDeg) AtBackoff(PaProblem p, double[] fs, int peaking = 1)
    {
        double pt = p.SpecifiedPeak / TwoWay.Lambda(p.OboDb);
        int main = 1 - peaking;
        var eff = new double[fs.Length];
        var lag = new double[fs.Length];
        const int nr = 601, nph = 360;
        for (int i = 0; i < fs.Length; i++)
        {
            var net = p.Network.At(fs[i]);
            double best = 0, bl = double.NaN;
            double lm = p.Devices[main].SwingLimit, lp = p.Devices[peaking].SwingLimit;
            double vm = p.Devices[main].Vdd, vp = p.Devices[peaking].Vdd;
            for (int a = 0; a < nph; a++)
            {
                var e = Complex.FromPolarCoordinates(1, -a * Math.PI / 180);
                for (int b = 0; b < nr; b++)
                {
                    double r = 6.0 * b / (nr - 1);
                    var ip = r * e;
                    var t = net.T[main] + net.T[peaking] * ip;
                    double q = 0.5 * (t.Real * t.Real + t.Imaginary * t.Imaginary) * net.LoadConductance;
                    if (q <= 0) continue;
                    double im = Math.Sqrt(pt / q);
                    if (im * (net.Z[main, main] + net.Z[main, peaking] * ip).Magnitude > lm) continue;
                    if (im * (net.Z[peaking, main] + net.Z[peaking, peaking] * ip).Magnitude > lp) continue;
                    double pdc = 2 / Math.PI * im * (vm + vp * r);
                    double v = pt / pdc;
                    if (v > best) { best = v; bl = a; }
                }
            }
            eff[i] = best; lag[i] = bl;
        }
        return (eff, lag);
    }
}

/// <summary>§8.8's two checks on the input as built, for one device at one drive.</summary>
/// <param name="FeedthroughPct">Gate swing over drain swing through Cgd with the device's source and match behind the gate, %.</param>
/// <param name="GateSwing">The gate swing the solve gives there, V; <paramref name="TurnOn"/> is the swing that turns it on.</param>
/// <param name="LoopGain">The loop Cgd closes, drain to gate and back through the device and its load: |gain| and phase.</param>
public sealed record InputCheck(string Device, double Drive, double FeedthroughPct, double GateSwing, double TurnOn, double LoopGain, double LoopDeg);

public static class InputChecks
{
    public static IReadOnlyList<InputCheck> At(Grid g, int fi, double drive)
    {
        var p = g.Problem;
        double f = g.Frequencies[fi], w = 2 * Math.PI * f;
        int xi = Enumerable.Range(0, g.Nx).OrderBy(i => Math.Abs(g.Drives[i] - drive)).First();
        var net = p.Network.At(f);
        var rows = new List<InputCheck>();
        for (int k = 0; k < p.Devices.Count; k++)
        {
            if (p.Devices[k] is not Level1Device d) continue;
            var c = Element.Chain(d.Input.Elements, f, p.Centre);
            double rs = d.Input.SourceR;
            var yin = 1 / ((c.B + rs * c.D) / (c.A + rs * c.C) + d.Rin);
            var ygg = yin + new Complex(0, w * (d.Cgs + d.Cgd));
            var beta = new Complex(0, w * d.Cgd) / ygg;
            int i = g.Index(fi, xi) * g.Nd + k;
            var vg = g.GateVoltage[i];
            double h = vg.Magnitude > 0 ? g.Current[i].Magnitude / vg.Magnitude : d.Describing(0);
            var yd = new Complex(d.Goff, w * (d.Cds + d.Cgd));
            var zl = 1 / (1 / net.Z[k, k] + yd);
            var loop = -h * zl * beta;
            rows.Add(new InputCheck(d.Name, g.Drives[xi], 100 * beta.Magnitude, vg.Magnitude, Math.Max(0, -d.GateBias), loop.Magnitude, loop.Phase * 180 / Math.PI));
        }
        return rows;
    }
}

/// <summary>§8.4, the second harmonic at the gates with the drains shorted: what it costs or gives, at its best and worst
/// phase, on the design's own devices made level 1 with nothing but gm (the instant counterpart of the HB table).</summary>
public static class GateHarmonics
{
    /// <summary>The ideal problem's devices as gm-only level-1 devices (1 S, the gate swing that gives the same peak
    /// current and turn-on, a 1 Ω source straight onto the gate), each with <paramref name="h"/> at its gate.</summary>
    public static PaProblem Problem(PaProblem ideal, Complex h, double knee = 0.5)
    {
        var devs = new IDevice[ideal.Devices.Count];
        for (int k = 0; k < devs.Length; k++)
        {
            var d = ideal.Devices[k];
            var law = ideal.Drives[k];
            double b = law.Law == ConductionLaw.ClassB ? 0 : law.TurnOn;
            double vg = d.PeakCurrent / DriveLaw.Fundamental(1, b);
            devs[k] = new Level1Device
            {
                Name = d.Name, WidthMm = 1, Vdd = d.Vdd, Knee = knee, GateBias = -b * vg, PeakCurrent = d.PeakCurrent, GateHarmonic = h,
                PerMm = new PerMm { Gm = 1, Cgs = 0, Cgd = 0, Cds = 0, RinOhmMm = 0 },
                Input = new InputPath { SourceR = 1, Emf = vg },
            };
        }
        return ideal with { Devices = devs };
    }

    /// <summary>Peak power and average efficiency at the centre for a second harmonic of <paramref name="level"/> at
    /// phase <paramref name="phaseDeg"/>.</summary>
    public static (double PeakW, double Average) At(PaProblem ideal, double level, double phaseDeg, SignalDistribution signal)
    {
        var p = Problem(ideal, Complex.FromPolarCoordinates(level, phaseDeg * Math.PI / 180));
        var g = Evaluator.Solve(p, [p.Centre], Evaluator.Linspace(0.02, 1, 50));
        return (g.PeakPower(0), g.AverageEfficiency(0, p.SpecifiedPeak / TwoWay.Lambda(signal.PaprDb), signal).Efficiency);
    }

    /// <summary>§8.4's gate table: none, then each level's best and worst phase (by average efficiency) in 15° steps.</summary>
    public static IReadOnlyList<(double Level, double PhaseDeg, double PeakDb, double Average)> Table(PaProblem ideal, double[] levels, SignalDistribution signal)
    {
        var (p0, a0) = At(ideal, 0, 0, signal);
        var rows = new List<(double, double, double, double)> { (0, 0, 0, a0) };
        foreach (double lv in levels)
        {
            var scan = Enumerable.Range(0, 24).Select(i => (Phase: 15.0 * i, R: At(ideal, lv, 15.0 * i, signal))).ToList();
            foreach (var pick in new[] { scan.MaxBy(s => s.R.Average), scan.MinBy(s => s.R.Average) })
                rows.Add((lv, pick.Phase, 10 * Math.Log10(pick.R.PeakW / p0), pick.R.Average));
        }
        return rows;
    }
}

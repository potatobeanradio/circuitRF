// The input tuned on the devices' nonlinear model (Input, Tune on model): the capacitors in the package put the input resonance where it is
// asked for, both matches are made to the gates' impedance in harmonic balance, and the peaking phase is the one that gives the best
// efficiency at the average power with the peak still there. Level 1 designs the output well; a gate's capacitance over drive is the model's.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>What Tune on model found: each gate's source (Ω, reactance at the centre, EMF at full drive) and the peaking lag, degrees at the centre.</summary>
internal sealed record Tuned((double R, double X, double Emf)[] Source, double Lag, double Ratio, JsonObject Table)
{
    public SplitterFit Split(Inputs inp, OutputSpec spec)
    {
        var fs = Evaluator.Linspace(spec.Low, spec.High, 7);
        double centre = Math.Sqrt(spec.Low * spec.High);
        return Splitter.Fit(inp.Splitter.StartsWith("coupler") ? SplitterKind.Coupler : inp.Splitter.StartsWith("lumped") ? SplitterKind.Lumped : SplitterKind.Wilkinson,
            centre, Ratio, fs, [.. fs.Select(f => Lag * f / centre)], (Source[0].R, Source[1].R));
    }

    public PaProblem Apply(PaProblem p)
    {
        double w0 = 2 * Math.PI * p.Centre;
        return p with
        {
            Devices = [.. p.Devices.Cast<Level1Device>().Select((d, k) => (IDevice)(d with
            {
                Input = new InputPath
                {
                    SourceR = Source[k].R, Emf = Source[k].Emf,
                    Elements = [Source[k].X >= 0 ? Element.SeriesBranch(l: Source[k].X / w0) : Element.SeriesBranch(c: -1 / (w0 * Source[k].X))],
                },
            }))],
        };
    }
}

internal static class TuneStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    // the drive range is laid out for the gain with little drive less this: far enough past the peak to find it, not so far that the solve is lost in overdrive
    private const double PeakCompressionDb = 6;

    public static string Key(Inputs inp, Phase4 p4, JsonNode? state) =>
        string.Join("|", InputStep.TuneKey(inp, p4, state), Path.GetFileName(inp.Model), F(inp.GateRMm, "R") + (inp.GateRPeakMm > 0 ? "/" + F(inp.GateRPeakMm, "R") : ""), F(inp.First.Vgs, "R"), F(inp.Paths[^1].Vgs, "R"), Warm(inp), F(inp.TuneRatio, "R"))
            + (inp.OwnHeat || inp.PadTempC == PackagedPlacement.PadTempC ? "" : "|" + F(inp.PadTempC, "R"));   // absent from the key of a design saved before it could be set

    /// <summary>What a key says of the dies' temperatures: as typed, and in own heat where the heat sink is, since a die's own moves a little with every change.</summary>
    private static string Warm(Inputs inp) => inp.OwnHeat ? "own" + F(inp.SinkC, "R") : inp.OnePath || inp.DieC[1] == inp.DieC[0] ? F(inp.DieC[0], "R") : F(inp.DieC[0], "R") + "/" + F(inp.DieC[1], "R");

    /// <summary>A key without the dies' and the wire feet's temperatures: a design keeps its tuning when they change.</summary>
    private static string? Cold(string? key)
    {
        if (key?.Split('|') is not { } p || Array.FindLastIndex(p, v => v.EndsWith(".cmodel", StringComparison.OrdinalIgnoreCase)) is not (>= 0 and var m) || p.Length < m + 6) return key;
        p[m + 4] = "";
        return string.Join('|', p[..(m + 6)]);
    }

    /// <summary>The input was tuned with the dies at other temperatures, and is kept.</summary>
    public static bool FromOtherHeat(Inputs inp, Phase4 p4, JsonNode? state) => (string?)state?["tuned"]?["key"] is { } was && Key(inp, p4, state) is var now && Holds(was, now) && Warmth(was) != Warmth(now);
    private static string Warmth(string key) => key.Split('|') is var p && Array.FindLastIndex(p, v => v.EndsWith(".cmodel", StringComparison.OrdinalIgnoreCase)) is >= 0 and var m && p.Length >= m + 6 ? p[m + 4] : "";

    /// <summary>Whether a design is still the one that was tuned. The peaking gate's voltage is a knob on the bench, so another one keeps the input and the
    /// board; <paramref name="gate"/> is then the voltage they were tuned at.</summary>
    internal static bool Kept(string? was, string now, out string? gate)
    {
        gate = null;
        if (was == now) return true;
        string[] a = was?.Split('|') ?? [], b = now.Split('|');
        int k = Array.FindLastIndex(b, v => v.EndsWith(".cmodel", StringComparison.OrdinalIgnoreCase)) + 3;     // the model, gate R, main's voltage, peaking's
        if (a.Length != b.Length || k < 3 || k >= b.Length || a.Where((v, i) => i != k && v != b[i]).Any()) return false;
        gate = a[k];
        return true;
    }

    /// <summary>The peaking gate's voltage at the last tuning, where the design now has another; else null.</summary>
    public static string? TunedGate(Inputs inp, Phase4 p4, JsonNode? state) => Kept(Cold((string?)state?["tuned"]?["key"]), Cold(Key(inp, p4, state))!, out string? gate) ? gate : null;

    /// <summary>The input was tuned with other wires, input parts or gate resistance, and is kept.</summary>
    public static bool FromOther(Inputs inp, Phase4 p4, JsonNode? state) => (string?)state?["tuned"]?["key"] is { } was && Key(inp, p4, state) is var now && !Kept(Cold(was), Cold(now)!, out _) && Holds(was, now);

    internal static bool Holds(string? was, string now)
    {
        (was, now) = (Cold(was), Cold(now)!);
        if (Kept(was, now, out _)) return true;
        int k = Array.FindLastIndex(now.Split('|'), v => v.EndsWith(".cmodel", StringComparison.OrdinalIgnoreCase));
        return k >= 0 && InputStep.Near(was, now, k + 1, k + 3);     // the gate R, the peaking gate's voltage
    }

    /// <summary>The input was tuned, and the design has changed since.</summary>
    public static bool Stale(Inputs inp, Phase4 p4, JsonNode? state) => state?["tuned"] is JsonObject && inp.Model.Length > 0 && Read(inp, p4, state) is null;

    public static Tuned? Read(Inputs inp, Phase4 p4, JsonNode? state)
    {
        if (state?["tuned"] is not JsonObject o || inp.Model.Length == 0 || !Holds((string?)o["key"], Key(inp, p4, state))) return null;
        double[] A(string n) => [.. ((JsonArray)o[n]!).Select(v => (double)v!)];
        var (r, x, e) = (A("r"), A("x"), A("emf"));
        return new Tuned([.. r.Select((_, k) => (r[k], x[k], e[k]))], (double)o["lag"]!, (double)o["ratio"]!, (JsonObject)o["table"]!.DeepClone());
    }

    /// <summary>One simulation of <paramref name="cnl"/> by circuitRF, or null with its error said.</summary>
    internal static Npy? Run(Inputs inp, JsonNode? id, string cnl, string stem, JsonArray messages, string what = "Tune on model", bool partial = false)
    {
        File.WriteAllText(Path.Combine(Designer.Staging!, stem + ".cnl"), cnl);
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = stem + ".cnl" };
        if (inp.PcbTech.Length > 0) call["technology"] = inp.PcbTech;
        if (partial) call["partial"] = true;
        var reply = Designer.Host!(id, Designer.OnBar(call));
        if ((string?)reply["result"] is not { } result) { messages.Add(Designer.Msg("error", $"{what}: {(string?)reply["error"] ?? "no result"}")); return null; }
        var npy = new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging!, result));
        // a sweep taken with points missing has no measurements at all where none of them solved
        if (partial && cnl.Contains("measure Pout_W", StringComparison.Ordinal) && !npy.Has("Pout_W")) { messages.Add(Designer.Msg("error", $"{what}: harmonic balance did not converge anywhere.")); return null; }
        return npy;
    }

    /// <summary>μ and μ′ of a two-port: how far the nearest unstable load, and the nearest unstable source, is from the middle of the Smith chart.
    /// Above 1 is unconditionally stable, and the two pass 1 together.</summary>
    internal static (double Load, double Source) Mu(Complex[,] m)
    {
        var det = m[0, 0] * m[1, 1] - m[0, 1] * m[1, 0];
        double through = (m[0, 1] * m[1, 0]).Magnitude;
        double One(Complex a, Complex b) => (1 - Math.Pow(a.Magnitude, 2)) / ((b - det * Complex.Conjugate(a)).Magnitude + through);
        return (One(m[0, 0], m[1, 1]), One(m[1, 1], m[0, 0]));
    }

    /// <summary>The loss a matched pad at the input needs, dB, for the two-port behind it to be unconditionally stable at every frequency, and where
    /// it needs the most; 0 when it already is, infinite when no pad is enough, as with an output that reflects all of what reaches it.</summary>
    internal static (double Db, double At) InputLoss(double[] f, IReadOnlyList<Complex[,]> s, double most = 40)
    {
        var worst = (Db: 0.0, At: f[0]);
        for (int i = 0; i < s.Count; i++)
        {
            bool Steady(double db)
            {
                double a = Math.Pow(10, -db / 20);
                var m = s[i];
                var (load, source) = Mu(new Complex[,] { { m[0, 0] * a * a, m[0, 1] * a }, { m[1, 0] * a, m[1, 1] } });
                return load >= 1 && source >= 1;
            }
            if (Steady(worst.Db)) continue;
            if (!Steady(most)) return (double.PositiveInfinity, f[i]);
            double low = worst.Db, high = most;
            while (high - low > 0.005) { double mid = (low + high) / 2; if (Steady(mid)) high = mid; else low = mid; }
            worst = (high, f[i]);
        }
        return worst;
    }

    /// <summary>The highest VSWR both ports can see at once, at any phase, without oscillation: up to there what one port reflects, times its
    /// termination's reflection, stays below 1. <paramref name="most"/> when no mismatch up to it oscillates.</summary>
    internal static double Withstands(IReadOnlyList<Complex[,]> s, double most = 20)
    {
        const int Phases = 180;
        bool Holds(double vswr)
        {
            double r = (vswr - 1) / (vswr + 1);
            foreach (var m in s)
            {
                if (m[0, 0].Magnitude * r >= 1) return false;
                var loop = m[0, 1] * m[1, 0];
                for (int i = 0; i < Phases; i++)
                {
                    var g = Complex.FromPolarCoordinates(r, 2 * Math.PI * i / Phases);
                    if ((m[1, 1] + loop * g / (1 - m[0, 0] * g)).Magnitude * r >= 1) return false;
                }
            }
            return true;
        }
        double v = 1;
        while (v < most && Holds(v + 0.1)) v += 0.1;
        return Math.Min(v, most);
    }

    // the board's gate feed resistor steadies a device below the band; above it only the package can
    private const double SteadyFrom = 0.85, SteadyTo = 2.5;
    // the MOS capacitors an input match is built with, F, the peaking device's larger as its gate is; a small device takes as little as its own gate capacitance
    private static readonly (double Least, double Most)[] Mcap = [(20e-12, 35e-12), (30e-12, 50e-12)];

    /// <summary>What an input capacitor is worth, dB: the device's least gain over the band, against its least μ over frequency, a tenth of which is
    /// worth a decibel. One that leaves the band itself short of steady loses a decibel for each hundredth.</summary>
    internal static double Worth(double[] f, IReadOnlyList<Complex[,]> s, IReadOnlyList<double> gain, double low, double high)
    {
        int[] band = [.. Enumerable.Range(0, f.Length).Where(i => f[i] >= low && f[i] <= high)];
        if (band.Length == 0) band = [Enumerable.Range(0, f.Length).MinBy(i => Math.Abs(f[i] - (low + high) / 2))];
        double inBand = band.Min(i => Math.Min(Mu(s[i]).Load, Mu(s[i]).Source));
        return band.Min(i => gain[i]) + 10 * Math.Min(1, Steadiness(f, s).Mu) - 100 * Math.Max(0, 1.05 - inBand);
    }

    /// <summary>The least μ or μ′ of a device over frequency, and where it is.</summary>
    internal static (double Mu, double At) Steadiness(double[] f, IReadOnlyList<Complex[,]> s)
        => Enumerable.Range(0, s.Count).Select(i => (Math.Min(Mu(s[i]).Load, Mu(s[i]).Source), f[i])).Min();

    /// <summary>One device at the package's leads: its frequencies, Zin and Zout with the other port at 50 Ω, K and gain (dB: MAG, or MSG below K = 1).</summary>
    /// <param name="on">Puts its bench on the package's 3D EM solve.</param>
    public static (double[] F, Complex[] Zin, Complex[] Zout, double[] K, double[] Gain, List<Complex[,]> S, string Path)? Device(Inputs inp, JsonNode? id, PackagedSpec s, int k, double vgs, double f0, double f1, int n, JsonArray messages, string stem = "pa-device", Func<string, string>? on = null)
    {
        string bench = PackagedPlacement.DeviceBench(s, k, vgs, f0, f1, n);
        if (Run(inp, id, on?.Invoke(bench) ?? bench, $"{stem}-{inp.Paths[k].Path.Id}", messages) is not { } npy) return null;
        var (f, sm) = npy.SMatrix("S", 2);
        if (f.Length != sm.Count) f = Evaluator.Linspace(f0, f1, sm.Count);
        static Complex Z(Complex g) => 50 * (1 + g) / (1 - g);
        var kk = new double[sm.Count]; var gain = new double[sm.Count];
        for (int i = 0; i < sm.Count; i++)
        {
            var q = sm[i];
            var det = q[0, 0] * q[1, 1] - q[0, 1] * q[1, 0];
            double a = q[0, 0].Magnitude, b = q[1, 1].Magnitude, c = det.Magnitude, m = q[1, 0].Magnitude / q[0, 1].Magnitude;
            kk[i] = (1 - a * a - b * b + c * c) / (2 * (q[0, 1] * q[1, 0]).Magnitude);
            gain[i] = 10 * Math.Log10(kk[i] > 1 ? m * (kk[i] - Math.Sqrt(kk[i] * kk[i] - 1)) : m);
        }
        return (f, [.. sm.Select(q => Z(q[0, 0]))], [.. sm.Select(q => Z(q[1, 1]))], kk, gain, sm, npy.File);
    }

    /// <summary>One device's quiescent drain current, A, at that gate voltage and the die temperature its S-parameters are taken at; NaN where it did not solve.</summary>
    public static double Quiescent(Inputs inp, JsonNode? id, PackagedSpec s, int k, double vgs, JsonArray messages)
        => Run(inp, id, PackagedPlacement.DeviceBench(s, k, vgs, 1e9, 2e9, 2, bias: true), $"pa-device-bias-{k}", messages) is { } npy && npy.Has("Idq") ? npy.Reals("Idq").Values[0] : double.NaN;

    /// <summary>Where the resistance has its highest peak, Hz: the resonance as a match sees it. With no peak between the ends it lies past the end the
    /// resistance rises toward: zero below, infinity above.</summary>
    public static double Resonance(double[] f, Complex[] z)
    {
        int at = -1;
        for (int i = 1; i < z.Length - 1; i++)
            if (z[i].Real > z[i - 1].Real && z[i].Real >= z[i + 1].Real && (at < 0 || z[i].Real > z[at].Real)) at = i;
        return at >= 0 ? f[at] : z[0].Real > z[^1].Real ? 0 : double.PositiveInfinity;
    }

    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        if (ModelStep.Placed(inp, inp.OnePath ? [1] : [1, 1]) is null) { messages.Add(Designer.Msg("error", "Pick a model in Model first.")); return null; }
        if (Networks.PackagedPlan(inp, h, id) is not { } plan) { messages.Add(Designer.Msg("error", "Tuning needs a package.")); return null; }
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Tuning runs inside circuitRF.")); return null; }
        var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        void Keep(JsonObject? more) { if (more is not null) foreach (var (key, v) in more) merged[key] = v?.DeepClone(); }
        ModelStep.Bias(inp, h, id, set, messages);

        // a resonator with no capacitor typed starts from the usual one, which is then the design's
        for (int i = 0; i < inp.Gate2f0.Count; i++)
            if (inp.Trap(inp.Gate2f0[i].Device) is { C: <= 0 } none) inp.Gate2f0[i] = none with { C = Networks.UsualTrap(inp, Networks.Compute(inp, h, merged).Design, none.Device) };
        // the gate wires as the match wants them, then the capacitors that put the resonance there on the model itself
        if (Networks.GatesStale(inp, Networks.Compute(inp, h, merged), merged)) Keep(Networks.Physical(inp, h, id, merged, set, messages, design: true, gatesOnly: true));
        var p4 = Networks.Compute(inp, h, merged);
        double lo = p4.Spec.Low, hi = p4.Spec.High, f0 = p4.Design.Centre, want = inp.InputResonance;
        double[] vgs = [.. inp.Paths.Select(q => q.Vgs)], k0 = new double[inp.Paths.Count];
        var zin = new Complex[inp.Paths.Count];
        var (inAt, outAt) = (new double[inp.Paths.Count], new double[inp.Paths.Count]);
        double[] steady = [.. inp.Paths.Select(_ => double.NaN)], steadyAt = new double[inp.Paths.Count];
        PackagedSpec Product() => Networks.Packaged(inp, p4, merged, plan, CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, merged) with { Tuned = null }));
        bool Capacitors()
        {
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                string path = inp.Paths[k].Path.Id;
                int part = inp.InParts.FindIndex(r => r.Device == path);
                if (inp.InPkg != "none" && part >= 0 && inp.KeepInputC && inp.InParts[part].C > 0)
                {
                    Designer.Say($"Tuning on the model: the {path} device's input", 0.05 + 0.05 * k);
                    if (Device(inp, id, Product(), k, inp.First.Vgs, 0.6 * f0, 1.7 * f0, 331, messages) is not { } held) return false;
                    int centre = Enumerable.Range(0, held.F.Length).MinBy(i => Math.Abs(held.F[i] - f0));
                    (zin[k], k0[k], inAt[k], outAt[k]) = (held.Zin[centre], held.K[centre], Resonance(held.F, held.Zin), Resonance(held.F, held.Zout));
                    continue;
                }
                if (inp.InPkg != "none" && part >= 0 && inp.InRes <= 0)
                {
                    Designer.Say($"Tuning on the model: the {path} device's input capacitor", 0.05 + 0.05 * k);
                    double mm = p4.Design.Paths[k].Mm, unit = Math.Max(inp.CgsMm, 0.1) * 1e-12 * mm;
                    double cLeast = Math.Min(Mcap[k].Least, unit), cMost = Math.Min(Mcap[k].Most, 1.6 * unit);
                    (double C, double Mu, double At, double Worth)? best = null;
                    bool Take(double c)
                    {
                        c = Math.Round(c * 1e13) / 1e13;
                        inp.InParts[part] = inp.InParts[part] with { C = c };
                        if (Device(inp, id, Product(), k, inp.First.Vgs, SteadyFrom * f0, SteadyTo * f0, 191, messages) is not { } d) return false;
                        var (mu, at) = Steadiness(d.F, d.S);
                        double worth = Worth(d.F, d.S, d.Gain, lo, hi);
                        if (best is not { } b || worth > b.Worth) best = (c, mu, at, worth);
                        return true;
                    }
                    // the loop it closes with the gate through the gate wires is where the feedback regenerates: those wires place that resonance
                    for (int i = 0; i < 6; i++) if (!Take(cLeast * Math.Pow(cMost / cLeast, i / 5.0))) return false;
                    double c0 = best!.Value.C;
                    foreach (double x in (double[])[0.95, 1.05]) if (x * c0 >= cLeast && x * c0 <= cMost && !Take(x * c0)) return false;
                    inp.InParts[part] = inp.InParts[part] with { C = best.Value.C };
                    (steady[k], steadyAt[k]) = (best.Value.Mu, best.Value.At);
                    if (Device(inp, id, Product(), k, inp.First.Vgs, 0.6 * f0, 1.7 * f0, 331, messages) is not { } w) return false;
                    int mid = Enumerable.Range(0, w.F.Length).MinBy(i => Math.Abs(w.F[i] - f0));
                    (zin[k], k0[k], inAt[k], outAt[k]) = (w.Zin[mid], w.K[mid], Resonance(w.F, w.Zin), Resonance(w.F, w.Zout));
                    continue;
                }
                Designer.Say($"Tuning on the model: the {path} device's input resonance", 0.05 + 0.05 * k);
                double small = 1e-12, large = 300e-12;      // a larger capacitor resonates lower: bisected
                for (int it = 0; it < 9; it++)
                {
                    // both at the main's bias: the peaking device's own shows no gain to resonate with
                    if (Device(inp, id, Product(), k, inp.First.Vgs, 0.6 * f0, 1.7 * f0, 331, messages) is not { } d) return false;
                    double at = Resonance(d.F, d.Zin);
                    int i0 = Enumerable.Range(0, d.F.Length).MinBy(i => Math.Abs(d.F[i] - f0));
                    (zin[k], k0[k], inAt[k], outAt[k]) = (d.Zin[i0], d.K[i0], at, Resonance(d.F, d.Zout));
                    int row = inp.InParts.FindIndex(r => r.Device == path);
                    if (inp.InPkg == "none" || row < 0 || it == 8 || Math.Abs(at / want - 1) < 0.01) break;
                    double c = Networks.InputMatch(inp, p4, merged)[k]!.CGate;
                    if (at > want) small = Math.Max(small, c); else large = Math.Min(large, c);
                    double next = double.IsFinite(at) && at > 0 ? c * Math.Pow(at / want, 2) : 0;
                    if (!(next > small && next < large)) next = Math.Sqrt(small * large);
                    inp.InParts[row] = inp.InParts[row] with { C = Math.Round(next * 1e13) / 1e13 };
                }
            }
            return true;
        }
        if (!Capacitors()) return null;
        if (inp.InPkg != "none") Networks.SetInParts(inp, set);
        Networks.SetTraps(inp, set);

        // level 1 on what the package now is: the bare amplifier's input and the paths
        Keep(InputStep.Act("designInput", inp, h, id, p4, merged, []));
        var product = Product();
        double peakW = inp.AveragePower * Math.Pow(10, inp.Distribution.PaprDb / 10), pav = 1e-3 * p4.Design.SpecifiedPeak;
        double[] share = inp.OnePath ? [1] : [1 / (1 + inp.TuneRatio), inp.TuneRatio / (1 + inp.TuneRatio)], drives = [0.1, 0.25, 0.4, 0.55, 0.7, 0.85, 1];
        (double R, double X, double Emf) Source(int k, Complex z) { double r = Math.Max(z.Real, 0.5); return (r, -z.Imaginary, Math.Sqrt(8 * r * pav * share[k])); }
        var src = zin.Select((z, k) => Source(k, z)).ToArray();

        (double Score, double Eff, double Peak, int Lost) Judge(double[] p, double[] dc, double[] drive)
        {
            // a drive that did not converge is left out, for two points: a phase or bias with few left is not one to choose
            var good = Enumerable.Range(0, p.Length).Where(i => double.IsFinite(p[i]) && double.IsFinite(dc[i])).ToArray();
            if (good.Length < 4) return (double.NegativeInfinity, double.NaN, double.NaN, p.Length);
            int lost = p.Length - good.Length;
            (p, dc, drive) = ([.. good.Select(i => p[i])], [.. good.Select(i => dc[i])], [.. good.Select(i => drive[i])]);
            double e = 100 * Averaged(p, dc, inp.AveragePower, inp.Distribution), top = p.Max();
            // a gain that moves more than 2 dB over drive costs a point and a half of efficiency a dB: DPD spends its peak power on it
            double[] g = [.. p.Select((v, i) => (P: v, G: 10 * Math.Log10(v / (drive[i] * drive[i])))).Where(q => q.P <= 1.05 * peakW).Select(q => q.G).DefaultIfEmpty(0)];
            // short of the gain asked for at the average, three points a decibel: a peaking device biased further off adds efficiency and takes gain
            double gain = 10 * Math.Log10(AtPower(p, [.. p.Select((v, i) => v / (pav * drive[i] * drive[i]))], inp.AveragePower));
            return (e - 2 * lost - 3 * (double.IsFinite(gain) ? Math.Max(0, inp.TuneGainDb - gain) : 0) - 0.1 * Math.Max(0, 110 - 100 * top / peakW) - 1.5 * Math.Max(0, g.Max() - g.Min() - 2), e, top, lost);
        }
        (double Bias, double Lag, double Score, Npy N, int At)? Best(IReadOnlyList<double> biases, IReadOnlyList<double> lags, double fraction)
        {
            Designer.Say(inp.OnePath ? "Tuning on the model: the match" : "Tuning on the model: the peaking phase and bias", fraction);
            if (Run(inp, id, PackagedPlacement.TuneBench(product, src, [f0], biases, lags, drives), "pa-tune", messages, partial: true) is not { } n) return null;
            var (p, _) = n.Reals("Pout_W"); var (dc, _) = n.Reals("Pdc_W");
            int nd = drives.Length;
            var best = Enumerable.Range(0, biases.Count * lags.Count).Select(i => (biases[i / lags.Count], lags[i % lags.Count], Judge(p[(i * nd)..((i + 1) * nd)], dc[(i * nd)..((i + 1) * nd)], drives).Score, N: n, At: i)).MaxBy(q => q.Item3);
            if (double.IsFinite(best.Item3)) return best;
            messages.Add(Designer.Msg("error", $"Tune on model: harmonic balance did not converge{(inp.OnePath ? "" : " at any peaking phase")}. Less gate feed R, or other gate wires, may help."));
            return null;
        }
        void Rematch((double Bias, double Lag, double Score, Npy N, int At) b)
        {
            int nd = drives.Length;
            var power = b.N.Reals("Pout_W").Values[(b.At * nd)..((b.At + 1) * nd)];
            int[] solved = [.. Enumerable.Range(0, nd).Where(i => double.IsFinite(power[i]))];
            Drive(power[solved[0]] / (pav * drives[solved[0]] * drives[solved[0]]));
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                // the main where the average power is, the peaking device where it works, and a design's only one: at peak
                string t = inp.Paths[k].Path.Letter;
                int i = b.At * nd + solved.MinBy(j => Math.Abs(j - (k == 0 && !inp.OnePath ? 1 : nd - 2)));
                src[k] = Source(k, new Complex(b.N.Reals($"Zr_{t}").Values[i], b.N.Reals($"Zi_{t}").Values[i]));
            }
        }
        // one resonator's capacitor and resonance, by the worst score over the band; the wires are not drawn for each try, so what they are short of is
        // put in with the capacitor. True when it chose others than there were.
        bool Second(int k, (double Bias, double Lag, double Score, Npy N, int At) from)
        {
            string path = inp.Paths[k].Path.Id;
            if (Networks.Trap(inp, p4.Design, path) is not { } was || Networks.WireL(p4, merged, $"{path} 2f0") is not { } drawn) return false;
            double usual = Networks.UsualTrap(inp, p4.Design, path), f2 = 2 * p4.Design.Centre;
            var (keptProduct, keptSource, keptPav) = (product, src, pav);
            int tries = 0, nd = drives.Length;
            double Worst(double c, double at)
            {
                Designer.Say($"Tuning on the model: the {path} gate's 2nd harmonic", 0.62 + 0.05 * k + 0.005 * tries++);
                GateTrap?[] traps = [.. keptProduct.Gate2f0];
                traps[k] = c > 0 ? new GateTrap(c, GateTrap.L(c, at * f2) - drawn) : new GateTrap(1e-18);
                (product, src, pav) = (keptProduct with { Gate2f0 = traps }, [.. keptSource], keptPav);
                double worst = double.NegativeInfinity;
                var quiet = new JsonArray();
                double[] lags = inp.OnePath ? [from.Lag] : [from.Lag - 15, from.Lag, from.Lag + 15], over = [lo, f0, hi];
                (double[] P, double[] Dc)? Of(IReadOnlyList<double> fs, IReadOnlyList<double> at) =>
                    Run(inp, id, PackagedPlacement.TuneBench(product, src, fs, [from.Bias], at, drives), "pa-2f0", quiet, partial: true) is { } n ? (n.Reals("Pout_W").Values, n.Reals("Pdc_W").Values) : null;
                // what a lost drive costs a phase or a bias is more than one resonator gains on another: one is let go here, more end the trial
                double Score((double[] P, double[] Dc) q, int i) => Judge(q.P[(i * nd)..((i + 1) * nd)], q.Dc[(i * nd)..((i + 1) * nd)], drives) is { Lost: <= 1 } j ? j.Score + 2 * j.Lost : double.NegativeInfinity;
                // matched again at the centre first: it loads the gate at the fundamental
                if (Run(inp, id, PackagedPlacement.TuneBench(product, src, [f0], [from.Bias], lags, drives), "pa-2f0", quiet, partial: true) is { } first)
                {
                    var (p, dc) = (first.Reals("Pout_W").Values, first.Reals("Pdc_W").Values);
                    int best = Enumerable.Range(0, lags.Length).MaxBy(i => Score((p, dc), i));
                    if (double.IsFinite(Score((p, dc), best)))
                    {
                        Rematch((from.Bias, lags[best], 0, first, best));
                        if (Of(over, [lags[best]]) is { } band) worst = Enumerable.Range(0, over.Length).Min(i => Score(band, i));
                    }
                }
                (product, src, pav) = (keptProduct, keptSource, keptPav);
                return worst;
            }
            double without = Worst(0, 1);
            var tried = new List<(double C, double At, double Score)>();
            void Try(double c, double at)
            {
                (c, at) = (Math.Round(c * 1e13) / 1e13, Math.Round(at, 2));
                if (c > 0 && tried.All(t => t.C != c || t.At != at)) tried.Add((c, at, Worst(c, at)));
            }
            foreach (double at in (double[])[0.9, 1, 1.1, 1.25]) Try(usual, at);
            foreach (double c in (double[])[0.5, 1.5]) Try(c * usual, tried.MaxBy(t => t.Score).At);
            // the capacitor's size matters little once it is matched: another than the usual one has to earn it
            const double Clearly = 0.2;
            (double C, double At, double Score) Top() => tried.MaxBy(t => t.Score - (Math.Abs(t.C / usual - 1) < 0.02 ? 0 : Clearly));
            var top = Top();
            foreach (double step in (double[])[-0.05, 0.05]) Try(top.C, top.At + step);
            top = Top();
            if (!double.IsFinite(top.Score)) { messages.Add(Designer.Msg("warning", $"{Designer.Cap(path)} gate, 2nd harmonic: harmonic balance did not converge with any capacitor, so it is as it was.")); return false; }
            string gain = double.IsFinite(without) ? $", {F(top.Score - without, "+0.0;-0.0;0.0")} points against none" : "";
            messages.Add(Designer.Msg(top.Score > without ? "info" : "warning", $"{Designer.Cap(path)} gate, 2nd harmonic: {F(top.C * 1e12, "0.#")} pF resonant at {F(top.At, "0.00")} × 2f0{gain}."));
            var shown = merged["tried2f0"] as JsonArray ?? [];
            merged["tried2f0"] = shown;
            foreach (var t in tried.OrderBy(t => t.C).ThenBy(t => t.At))
                shown.Add(new JsonArray(Designer.Cap(path), F(t.C * 1e12, "0.#"), F(t.At, "0.00"), F(t.Score - without, "+0.0;-0.0;0.0"), t == top ? "✓" : ""));
            int row = inp.Gate2f0.FindIndex(q => q.Device == path);
            inp.Gate2f0[row] = inp.Gate2f0[row] with { C = top.C, At = top.At };
            return top.C != was.C || top.At != was.At;
        }
        // full drive, from the gain (a ratio) measured with little of it
        void Drive(double gain) => pav = p4.Design.SpecifiedPeak / (gain * Math.Pow(10, -PeakCompressionDb / 10));
        double vgp = inp.Paths[^1].Vgs;       // one path keeps its own, which its quiescent current set
        double[] Near(double v, double step) => inp.OnePath ? [v] : Around(v, step);
        Designer.Say("Tuning on the model: how much drive it takes", 0.15);
        if (Run(inp, id, PackagedPlacement.TuneBench(product, src, [f0], [vgp], [0], [0.5, 1]), "pa-drive", messages) is not { } pilot) return null;
        Drive(pilot.Reals("Pout_W").Values[1] / pav);
        src = [.. zin.Select((z, k) => Source(k, z))];
        if (Best([vgp], inp.OnePath ? [0] : [0, 90, 180, 270], 0.2) is not { } b0) return null;
        Rematch(b0);
        if (Best(Near(vgp, 0.1 * Math.Abs(vgp)), Near(b0.Lag, 30), 0.4) is not { } b1) return null;
        Rematch(b1);
        if (Best(Near(b1.Bias, 0.05 * Math.Abs(vgp)), Near(b1.Lag, 10), 0.6) is not { } b2) return null;

        // the second harmonic's resonators on the devices as tuned so far; what they load the gates with is matched and phased again after
        merged.Remove("tried2f0");
        if (inp.Gate2Free && Enumerable.Range(0, inp.Paths.Count).Count(k => Second(k, b2)) > 0)
        {
            Networks.SetTraps(inp, set);
            if (Networks.GatesStale(inp, p4, merged)) Keep(Networks.Physical(inp, h, id, merged, set, messages, design: true, gatesOnly: true));
            p4 = Networks.Compute(inp, h, merged);
            if (!Capacitors()) return null;
            if (inp.InPkg != "none") Networks.SetInParts(inp, set);
            Keep(InputStep.Act("designInput", inp, h, id, p4, merged, []));
            product = Product();
            if (Best([b2.Bias], Near(b2.Lag, 15), 0.74) is not { } c0) return null;
            Rematch(c0);
            if (Best(Near(b2.Bias, 0.05 * Math.Abs(vgp)), Near(c0.Lag, 10), 0.77) is not { } c1) return null;
            b2 = c1;
        }
        if (!inp.OnePath)
        {
            inp.Peaking.Vgs = Math.Round(b2.Bias, 2);
            set["peakVgs"] = $"{F(inp.Peaking.Vgs, "0.##")} V";
        }
        double lag = Math.IEEERemainder(b2.Lag, 360);

        // over the band, with the drive finely enough for AM-AM and AM-PM
        Designer.Say("Tuning on the model: over the band", 0.8);
        double[] fs = [lo, f0, hi], fine = Evaluator.Linspace(0.15, 1, 9);
        if (Run(inp, id, PackagedPlacement.TuneBench(product, src, fs, [inp.Paths[^1].Vgs], [lag], fine), "pa-tuned", messages) is not { } all) return null;
        var rows = new List<string[]>();
        var (pw, _) = all.Reals("Pout_W"); var (pd, _) = all.Reals("Pdc_W"); var (ph, _) = all.Reals("Ph_deg");
        double worst = double.PositiveInfinity, least = double.PositiveInfinity;
        for (int fi = 0; fi < fs.Length; fi++)
        {
            int a = fi * fine.Length;
            double[] p = pw[a..(a + fine.Length)], dc = pd[a..(a + fine.Length)], g = [.. p.Select((v, i) => 10 * Math.Log10(v / (pav * fine[i] * fine[i])))];
            var (_, eff, top, _) = Judge(p, dc, fine);
            var used = Enumerable.Range(0, p.Length).Where(i => p[i] <= 1.05 * peakW).ToArray();
            double[] turned = Unwrap(ph[a..(a + fine.Length)]);
            double am = used.Length > 1 ? used.Max(i => g[i]) - used.Min(i => g[i]) : 0, pm = used.Length > 1 ? used.Max(i => turned[i]) - used.Min(i => turned[i]) : 0;
            (worst, least) = (Math.Min(worst, eff), Math.Min(least, top));
            rows.Add([F(fs[fi] / 1e6, "0"), F(eff, "0.0"), F(100 * AtPower(p, [.. p.Select((v, i) => v / dc[i])], inp.AveragePower), "0.0"), F(AtPower(p, g, inp.AveragePower), "0.0"), F(10 * Math.Log10(top * 1000), "0.0"), F(am, "0.0"), F(pm, "0")]);
        }
        messages.Add(Designer.Msg("info", $"Tuned on {Path.GetFileName(inp.Model)}: η {F(worst, "0")} % with the signal at {F(inp.AveragePower, "0")} W, peak {F(10 * Math.Log10(least * 1000), "0.0")} dBm, worst in band{(inp.OnePath ? "" : $", peaking Vgs {F(inp.Peaking.Vgs, "0.00")} V")}. K {string.Join(" / ", k0.Select(v => F(v, "0.00")))}."));
        string G(double f) => double.IsFinite(f) && f > 0 ? F(f / 1e9, "0.00") : "none";
        messages.Add(Designer.Msg("info", $"Resonances at the package, GHz: {string.Join("; ", inp.Paths.Select((q, k) => $"{(inp.OnePath ? "" : q.Path.Id + " ")}{G(inAt[k])} in, {G(outAt[k])} out"))}."));
        if (inp.InPkg != "none")
            for (int k = 0; k < inp.Paths.Count; k++)
                if (double.IsFinite(steady[k])) messages.Add(Designer.Msg("info", $"{inp.Paths[k].Path.Label} input capacitor {F(inp.InParts[inp.InParts.FindIndex(r => r.Device == inp.Paths[k].Path.Id)].C * 1e12, "0.#")} pF: least μ {F(steady[k], "0.00")} at {G(steadyAt[k])} GHz."));
                else if (!(Math.Abs(inAt[k] / want - 1) < 0.05)) messages.Add(Designer.Msg("warning", $"The {inp.Paths[k].Path.Id} input does not resonate at {G(want)} GHz: less added gate R sharpens it."));
        if (k0.Min() < 1) messages.Add(Designer.Msg("warning", $"K below 1 at the package ({string.Join(", ", inp.Paths.Select((q, k) => F(k0[k], "0.00") + (inp.OnePath ? "" : " " + q.Path.Id)))}): more added gate R steadies it."));
        merged["tuned"] = new JsonObject
        {
            ["key"] = Key(inp, p4, merged), ["r"] = Each(src.Select(q => q.R)), ["x"] = Each(src.Select(q => q.X)), ["emf"] = Each(src.Select(q => q.Emf)),
            ["lag"] = lag, ["ratio"] = inp.OnePath ? 1 : inp.TuneRatio,
            ["table"] = Designer.Table(["MHz", $"η, signal at {F(inp.AveragePower, "0")} W %", "η, CW there %", "Gain dB", "Peak dBm", "AM-AM dB", "AM-PM °"], ["", "", "", "", "", "", ""], [.. rows]),
        };
        return merged;
        static JsonArray Each(IEnumerable<double> v) => new([.. v.Select(x => (JsonNode)x)]);
    }

    /// <summary>Efficiency over the signal, its peaks clipped at the most there is: the DC power follows the output amplitude between the drives.</summary>
    public static double Averaged(double[] p, double[] dc, double average, SignalDistribution signal)
    {
        int top = Array.IndexOf(p, p.Max());
        double[] a = [.. p[..(top + 1)].Select(Math.Sqrt)];
        double idle = top > 0 ? Math.Max(0, dc[0] - (dc[1] - dc[0]) / (a[1] - a[0]) * a[0]) : 0, sum = 0, dcs = 0;
        for (int i = 0; i < signal.Ratio.Length; i++)
        {
            double v = Math.Min(Math.Sqrt(signal.Ratio[i] * average), a[top]);
            int j = Array.FindIndex(a, x => x >= v);
            double x0 = j == 0 ? 0 : a[j - 1], d0 = j == 0 ? idle : dc[j - 1];
            sum += signal.Weight[i] * v * v;
            dcs += signal.Weight[i] * (d0 + (a[j] > x0 ? (v - x0) / (a[j] - x0) : 0) * (dc[j] - d0));
        }
        return dcs > 0 ? sum / dcs : 0;
    }

    /// <summary>A temperature over the signal, its peaks clipped at the most there is: it follows the output amplitude between the drives, from
    /// <paramref name="cold"/> with none. A drive with no steady temperature is left out, so the last one that has stands for those above it.</summary>
    public static double OverSignal(double[] p, double[] v, double cold, double average, SignalDistribution signal)
    {
        var at = Enumerable.Range(0, Array.IndexOf(p, p.Max()) + 1).Where(i => double.IsFinite(v[i])).Select(i => (A: Math.Sqrt(p[i]), V: v[i])).Prepend((A: 0, V: cold)).ToArray();
        double sum = 0, weight = 0;
        for (int i = 0; i < signal.Ratio.Length; i++)
        {
            double a = Math.Min(Math.Sqrt(signal.Ratio[i] * average), at[^1].A);
            int j = Math.Max(1, Array.FindIndex(at, q => q.A >= a));
            double t = at.Length > 1 && at[j].A > at[j - 1].A ? (a - at[j - 1].A) / (at[j].A - at[j - 1].A) : 0;
            sum += signal.Weight[i] * (at.Length > 1 ? at[j - 1].V + t * (at[j].V - at[j - 1].V) : cold);
            weight += signal.Weight[i];
        }
        return weight > 0 ? sum / weight : cold;
    }

    private static double[] Around(double at, double step) => [at - 2 * step, at - step, at, at + step, at + 2 * step];

    internal static double AtPower(double[] p, double[] v, double at)
    {
        for (int i = 1; i < p.Length; i++)
            if (p[i] >= at && p[i - 1] < at)
            {
                double t = (Math.Sqrt(at) - Math.Sqrt(p[i - 1])) / (Math.Sqrt(p[i]) - Math.Sqrt(p[i - 1]));
                return v[i - 1] + t * (v[i] - v[i - 1]);
            }
        // below the first drive: an efficiency follows the amplitude, and a gain hardly moves; past the last it is not reached
        return p[0] >= at ? v[0] * (v[0] <= 1 ? Math.Sqrt(at / p[0]) : 1) : 0;
    }

    private static double[] Unwrap(double[] a)
    {
        var u = (double[])a.Clone();
        for (int i = 1; i < u.Length; i++) u[i] = u[i - 1] + Math.IEEERemainder(a[i] - a[i - 1], 360);
        return u;
    }
}

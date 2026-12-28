// The input tuned on the devices' nonlinear model (Input, Tune on model): the capacitors in the package put the input resonance where it is
// asked for, both matches are made to the gates' impedance in harmonic balance, and the peaking phase is the one that gives the best
// efficiency at the average power with the peak still there. Level 1 designs the output well; a gate's capacitance over drive is the model's.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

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

    public DohertyProblem Apply(DohertyProblem p)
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
    private const double StartGainDb = 9;   // what the drive range is laid out for: assumed, low so that the drive reaches past the peak; the search reads powers

    public static string Key(Inputs inp, Phase4 p4, JsonNode? state) =>
        string.Join("|", InputStep.TuneKey(inp, p4, state), Path.GetFileName(inp.Model), F(inp.GateRMm, "R"), F(inp.MainVgs, "R"), F(inp.PeakVgs, "R"), F(inp.DieTempC, "R"), F(inp.TuneRatio, "R"));

    /// <summary>The input was tuned, and the design has changed since.</summary>
    public static bool Stale(Inputs inp, Phase4 p4, JsonNode? state) => state?["tuned"] is JsonObject && inp.Model.Length > 0 && Read(inp, p4, state) is null;

    public static Tuned? Read(Inputs inp, Phase4 p4, JsonNode? state)
    {
        if (state?["tuned"] is not JsonObject o || inp.Model.Length == 0 || (string?)o["key"] != Key(inp, p4, state)) return null;
        double[] A(string n) => [.. ((JsonArray)o[n]!).Select(v => (double)v!)];
        var (r, x, e) = (A("r"), A("x"), A("emf"));
        return new Tuned([(r[0], x[0], e[0]), (r[1], x[1], e[1])], (double)o["lag"]!, (double)o["ratio"]!, (JsonObject)o["table"]!.DeepClone());
    }

    /// <summary>One simulation of <paramref name="cnl"/> by circuitRF, or null with its error said.</summary>
    internal static Npy? Run(Inputs inp, JsonNode? id, string cnl, string stem, JsonArray messages, string what = "Tune on model")
    {
        File.WriteAllText(Path.Combine(Designer.Staging!, stem + ".cnl"), cnl);
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = stem + ".cnl" };
        if (inp.PcbTech.Length > 0) call["technology"] = inp.PcbTech;
        var reply = Designer.Host!(id, call);
        if ((string?)reply["result"] is not { } result) { messages.Add(Designer.Msg("error", $"{what}: {(string?)reply["error"] ?? "no result"}")); return null; }
        return new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging!, result));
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

    /// <summary>One device at the package's leads: its frequencies, Zin and Zout with the other port at 50 Ω, K and gain (dB: MAG, or MSG below K = 1).</summary>
    public static (double[] F, Complex[] Zin, Complex[] Zout, double[] K, double[] Gain, List<Complex[,]> S, string Path)? Device(Inputs inp, JsonNode? id, PackagedSpec s, int k, double vgs, double f0, double f1, int n, JsonArray messages, string stem = "doherty-device")
    {
        if (Run(inp, id, PackagedPlacement.DeviceBench(s, k, vgs, f0, f1, n), $"{stem}-{(k == 0 ? "main" : "peaking")}", messages) is not { } npy) return null;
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
        => Run(inp, id, PackagedPlacement.DeviceBench(s, k, vgs, 1e9, 2e9, 2, bias: true), $"doherty-device-bias-{k}", messages) is { } npy && npy.Has("Idq") ? npy.Reals("Idq").Values[0] : double.NaN;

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
        if (ModelStep.Placed(inp, 1, 1) is null) { messages.Add(Designer.Msg("error", "Pick a model in Model first.")); return null; }
        if (Networks.PackagedPlan(inp, h, id) is not { } plan) { messages.Add(Designer.Msg("error", "Tuning needs a package.")); return null; }
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Tuning runs inside circuitRF.")); return null; }
        var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        void Keep(JsonObject? more) { if (more is not null) foreach (var (key, v) in more) merged[key] = v?.DeepClone(); }

        // the gate wires as the match wants them, then the capacitors that put the resonance there on the model itself
        if (Networks.GatesStale(inp, Networks.Compute(inp, h, merged), merged)) Keep(Networks.Physical(inp, h, id, merged, set, messages, design: true, gatesOnly: true));
        var p4 = Networks.Compute(inp, h, merged);
        double lo = p4.Spec.Low, hi = p4.Spec.High, f0 = p4.Design.Centre, want = inp.InputResonance;
        double[] vgs = [inp.MainVgs, inp.PeakVgs], k0 = new double[2];
        var zin = new Complex[2];
        var (inAt, outAt) = (new double[2], new double[2]);
        PackagedSpec Product() => Networks.Packaged(inp, p4, merged, plan, CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, merged) with { Tuned = null }));
        for (int k = 0; k < 2; k++)
        {
            string path = k == 0 ? "main" : "peaking";
            Designer.Say($"Tuning on the model: the {path} device's input resonance", 0.05 + 0.05 * k);
            double small = 1e-12, large = 300e-12;      // a larger capacitor resonates lower: bisected
            for (int it = 0; it < 9; it++)
            {
                // both at the main's bias: the peaking device's own shows no gain to resonate with
                if (Device(inp, id, Product(), k, inp.MainVgs, 0.6 * f0, 1.7 * f0, 331, messages) is not { } d) return null;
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
        if (inp.InPkg != "none") Networks.SetInParts(inp, set);

        // level 1 on what the package now is: the bare amplifier's input and the paths
        Keep(InputStep.Act("designInput", inp, h, id, p4, merged, []));
        var product = Product();
        double peakW = inp.AveragePower * Math.Pow(10, inp.Distribution.PaprDb / 10), pav = p4.Design.SpecifiedPeak / Math.Pow(10, StartGainDb / 10);
        double[] share = [1 / (1 + inp.TuneRatio), inp.TuneRatio / (1 + inp.TuneRatio)], drives = [0.2, 0.4, 0.6, 0.8, 1];
        (double R, double X, double Emf) Source(int k, Complex z) { double r = Math.Max(z.Real, 0.5); return (r, -z.Imaginary, Math.Sqrt(8 * r * pav * share[k])); }
        var src = new[] { Source(0, zin[0]), Source(1, zin[1]) };

        (double Score, double Eff, double Peak) Judge(double[] p, double[] dc, double[] drive)
        {
            double e = 100 * Averaged(p, dc, inp.AveragePower, inp.Distribution), top = p.Max();
            // a gain that moves more than 2 dB over drive costs a point and a half of efficiency a dB: DPD spends its peak power on it
            double[] g = [.. p.Select((v, i) => (P: v, G: 10 * Math.Log10(v / (drive[i] * drive[i])))).Where(q => q.P <= 1.05 * peakW).Select(q => q.G).DefaultIfEmpty(0)];
            return (e - 0.1 * Math.Max(0, 110 - 100 * top / peakW) - 1.5 * Math.Max(0, g.Max() - g.Min() - 2), e, top);
        }
        (double Bias, double Lag, double Score, Npy N, int At)? Best(IReadOnlyList<double> biases, IReadOnlyList<double> lags, double fraction)
        {
            Designer.Say("Tuning on the model: the peaking phase and bias", fraction);
            if (Run(inp, id, PackagedPlacement.TuneBench(product, src, [f0], biases, lags, drives), "doherty-tune", messages) is not { } n) return null;
            var (p, _) = n.Reals("Pout_W"); var (dc, _) = n.Reals("Pdc_W");
            int nd = drives.Length;
            return Enumerable.Range(0, biases.Count * lags.Count).Select(i => (biases[i / lags.Count], lags[i % lags.Count], Judge(p[(i * nd)..((i + 1) * nd)], dc[(i * nd)..((i + 1) * nd)], drives).Score, n, i)).MaxBy(q => q.Score);
        }
        void Rematch((double Bias, double Lag, double Score, Npy N, int At) b)
        {
            int nd = drives.Length;
            for (int k = 0; k < 2; k++)
            {
                // the main where the average power is, the peaking device where it works: at peak
                string t = k == 0 ? "m" : "p";
                int i = b.At * nd + (k == 0 ? 1 : nd - 2);
                src[k] = Source(k, new Complex(b.N.Reals($"Zr_{t}").Values[i], b.N.Reals($"Zi_{t}").Values[i]));
            }
        }
        double vgp = inp.PeakVgs;
        if (Best([vgp], [0, 90, 180, 270], 0.2) is not { } b0) return null;
        Rematch(b0);
        if (Best(Around(vgp, 0.1 * Math.Abs(vgp)), Around(b0.Lag, 30), 0.4) is not { } b1) return null;
        Rematch(b1);
        if (Best(Around(b1.Bias, 0.05 * Math.Abs(vgp)), Around(b1.Lag, 10), 0.6) is not { } b2) return null;
        inp.PeakVgs = Math.Round(b2.Bias, 2);
        set["peakVgs"] = $"{F(inp.PeakVgs, "0.##")} V";
        double lag = Math.IEEERemainder(b2.Lag, 360);

        // over the band, with the drive finely enough for AM-AM and AM-PM
        Designer.Say("Tuning on the model: over the band", 0.8);
        double[] fs = [lo, f0, hi], fine = Evaluator.Linspace(0.15, 1, 9);
        if (Run(inp, id, PackagedPlacement.TuneBench(product, src, fs, [inp.PeakVgs], [lag], fine), "doherty-tuned", messages) is not { } all) return null;
        var rows = new List<string[]>();
        var (pw, _) = all.Reals("Pout_W"); var (pd, _) = all.Reals("Pdc_W"); var (ph, _) = all.Reals("Ph_deg");
        double worst = double.PositiveInfinity, least = double.PositiveInfinity;
        for (int fi = 0; fi < fs.Length; fi++)
        {
            int a = fi * fine.Length;
            double[] p = pw[a..(a + fine.Length)], dc = pd[a..(a + fine.Length)], g = [.. p.Select((v, i) => 10 * Math.Log10(v / (pav * fine[i] * fine[i])))];
            var (_, eff, top) = Judge(p, dc, fine);
            var used = Enumerable.Range(0, p.Length).Where(i => p[i] <= 1.05 * peakW).ToArray();
            double[] turned = Unwrap(ph[a..(a + fine.Length)]);
            double am = used.Length > 1 ? used.Max(i => g[i]) - used.Min(i => g[i]) : 0, pm = used.Length > 1 ? used.Max(i => turned[i]) - used.Min(i => turned[i]) : 0;
            (worst, least) = (Math.Min(worst, eff), Math.Min(least, top));
            rows.Add([F(fs[fi] / 1e6, "0"), F(eff, "0.0"), F(100 * AtPower(p, [.. p.Select((v, i) => v / dc[i])], inp.AveragePower), "0.0"), F(AtPower(p, g, inp.AveragePower), "0.0"), F(10 * Math.Log10(top * 1000), "0.0"), F(am, "0.0"), F(pm, "0")]);
        }
        messages.Add(Designer.Msg("info", $"Tuned on {Path.GetFileName(inp.Model)}: η {F(worst, "0")} % with the signal at {F(inp.AveragePower, "0")} W, peak {F(10 * Math.Log10(least * 1000), "0.0")} dBm, worst in band, peaking Vgs {F(inp.PeakVgs, "0.00")} V. K {F(k0[0], "0.00")} / {F(k0[1], "0.00")}."));
        string G(double f) => double.IsFinite(f) && f > 0 ? F(f / 1e9, "0.00") : "none";
        messages.Add(Designer.Msg("info", $"Resonances at the package, GHz: main {G(inAt[0])} in, {G(outAt[0])} out; peaking {G(inAt[1])} in, {G(outAt[1])} out."));
        if (inp.InPkg != "none")
            for (int k = 0; k < 2; k++)
                if (!(Math.Abs(inAt[k] / want - 1) < 0.05)) messages.Add(Designer.Msg("warning", $"The {(k == 0 ? "main" : "peaking")} input does not resonate at {G(want)} GHz: less added gate R sharpens it."));
        if (k0.Min() < 1) messages.Add(Designer.Msg("warning", $"K below 1 at the package ({F(k0[0], "0.00")} main, {F(k0[1], "0.00")} peaking): more added gate R steadies it."));
        merged["tuned"] = new JsonObject
        {
            ["key"] = Key(inp, p4, merged), ["r"] = new JsonArray(src[0].R, src[1].R), ["x"] = new JsonArray(src[0].X, src[1].X), ["emf"] = new JsonArray(src[0].Emf, src[1].Emf),
            ["lag"] = lag, ["ratio"] = inp.TuneRatio,
            ["table"] = Designer.Table(["MHz", $"η, signal at {F(inp.AveragePower, "0")} W %", "η, CW there %", "Gain dB", "Peak dBm", "AM-AM dB", "AM-PM °"], ["", "", "", "", "", "", ""], [.. rows]),
        };
        return merged;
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

// The diode fit (brief PK-6 R-pk6-4): circuitRF's own junction diode (the Diode component, Core's DiodeModel) fitted to a
// diode's DC I–V and its multi-bias S-parameters, with the extrinsic elements a measured diode carries round it.
//
//   DC     forward: ln I against V − I·Rs, for Is, N and Rs, and Isr, Nr when a second exponential pays for itself at
//          low bias; reverse: Bv, Ibv and Nbv when the data reaches breakdown, else none. Points within the
//          instrument's floor are not fitted — their current is noise, and a log residual would give it the most weight.
//   S      a series two-port, anode on port 1 and cathode on port 2: the junction (Rs from the DC fit, then g and the
//          charge's C at the bias the DC fit solves for) behind a series inductance Ls, a pad capacitance from each port
//          to ground (Cpa, Cpc) and one across the device (Cp); the fit is Cj0, Vj, M, Tt and the four extrinsics.
//
// Every current, conductance and capacitance comes from DiodeModel itself — the fit evaluates the component a design
// will place, so its parameters mean what the simulator does with them, and there is no second copy of the equations.
// Numbers are base SI; temperature is in °C, the data's own.

using System.Globalization;
using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Devices;

namespace CircuitRF.Design.Modeling.Diode;

/// <summary>One DC point: the diode voltage (anode − cathode) and the anode current.</summary>
public sealed record DiodeDcPoint(string Id, double V, double I);

/// <summary>One S-parameter bias: the diode voltage, and S at each frequency as [f, i, j] in C order.</summary>
public sealed record DiodeSPoint(string Id, double V, double[] FrequenciesHz, Complex[] S, double Z0)
{
    /// <summary>The magnitude of the current the bias states, A; 0 when it states none.</summary>
    public double I { get; init; }
}

/// <summary>How a fit compares with one data set.</summary>
public sealed record DiodeSetMetrics(string Set, string Kind, double TemperatureC, IReadOnlyList<string> Lines)
{
    /// <summary>Which of <see cref="Lines"/> states the comparison the tolerance is judged on; the others are notes.</summary>
    public int MetricLine { get; init; }
    /// <summary>DC: the RMS of the current's relative error over the points above the floor; NaN for S.</summary>
    public double DcRmsRelative { get; init; } = double.NaN;
    /// <summary>S: the worst VSWR between model and data in S11 and in S22, and the median and 95th-percentile |ΔS|.</summary>
    public double WorstVswr11 { get; init; } = double.NaN;
    public double WorstVswr22 { get; init; } = double.NaN;
    public double MedianDeltaS { get; init; } = double.NaN;
    public double P95DeltaS { get; init; } = double.NaN;
}

public static class DiodeFit
{
    /// <summary>The Diode component's parameters a fit sets, in the order a report lists them.</summary>
    public static readonly IReadOnlyList<string> JunctionNames = ["Is", "N", "Rs", "Isr", "Nr", "Bv", "Ibv", "Nbv", "Cj0", "Vj", "M", "Fc", "Tt"];
    /// <summary>The extrinsic elements round the junction.</summary>
    public static readonly IReadOnlyList<string> ExtrinsicNames = ["Ls", "Cpa", "Cpc", "Cp"];

    /// <summary>The forward-bias capacitance coefficient the fit holds: the component's own default.</summary>
    public const double Fc = 0.5;

    // ── The model, through DiodeModel ────────────────────────────────────────

    /// <summary>The junction alone (no Rs) as the Diode component builds it from <paramref name="p"/>, at
    /// <paramref name="tempC"/> with its card at <paramref name="tnomC"/>.</summary>
    internal static DiodeModel Junction(IReadOnlyDictionary<string, double> p, double tempC, double tnomC)
    {
        double P(string k, double d) => p.TryGetValue(k, out double v) ? v : d;
        return new DiodeModel(
            saturationCurrent: P("Is", 1e-14), emissionCoefficient: P("N", 1), zeroBiasCapacitance: P("Cj0", 0),
            junctionPotential: P("Vj", 1), gradingCoefficient: P("M", 0.5), forwardBiasCapCoeff: P("Fc", Fc),
            breakdownVoltage: P("Bv", 0), breakdownCurrent: P("Ibv", 1e-3), transitTime: P("Tt", 0),
            temperatureK: Temperature.ToKelvin(tempC), seriesResistance: 0,
            recombinationCurrent: P("Isr", 0), recombinationEmission: P("Nr", 2), breakdownEmission: P("Nbv", 1),
            nominalTemperatureK: Temperature.ToKelvin(tnomC));
    }

    /// <summary>The junction's current, conductance and capacitance at junction voltage <paramref name="vj"/>.</summary>
    internal static (double I, double G, double C) At(DiodeModel d, double vj)
    {
        var r = d.Evaluate(new PortVoltages([vj]));
        return (r.I[0], r.Dg[0, 0], r.Dc[0, 0]);
    }

    /// <summary>The junction voltage at terminal voltage <paramref name="v"/>: <c>v = vj + Rs·I(vj)</c>, which is monotone in vj
    /// and has its root between 0 and v.</summary>
    internal static double JunctionVoltage(DiodeModel d, double rs, double v)
    {
        if (rs <= 0 || v == 0) return v;
        double lo = Math.Min(0, v), hi = Math.Max(0, v), x = v;
        for (int k = 0; k < 200; k++)
        {
            var (i, g, _) = At(d, x);
            double f = x + rs * i - v;
            if (Math.Abs(f) < 1e-13) return x;
            if (f > 0) hi = x; else lo = x;
            double next = x - f / (1 + rs * g);
            x = next > lo && next < hi ? next : 0.5 * (lo + hi);
            if (hi - lo < 1e-14) break;
        }
        return x;
    }

    /// <summary>The terminal current at <paramref name="v"/>.</summary>
    public static double Current(IReadOnlyDictionary<string, double> p, double tempC, double tnomC, double v)
    {
        var d = Junction(p, tempC, tnomC);
        return At(d, JunctionVoltage(d, p.GetValueOrDefault("Rs"), v)).I;
    }

    /// <summary>The model's S at <paramref name="v"/>, for each of <paramref name="freqs"/>, [f, i, j] in C order.</summary>
    public static Complex[] S(IReadOnlyDictionary<string, double> p, double tempC, double tnomC, double v, double[] freqs, double z0)
    {
        var d = Junction(p, tempC, tnomC);
        double rs = p.GetValueOrDefault("Rs");
        var (_, g, c) = At(d, JunctionVoltage(d, rs, v));
        var s = new Complex[freqs.Length * 4];
        for (int k = 0; k < freqs.Length; k++) Write(s, k, Branch(g, c, rs, p, freqs[k], z0));
        return s;
    }

    /// <summary>S of the series two-port at one frequency: junction g ∥ C behind Rs and Ls, Cp across, Cpa and Cpc to ground.</summary>
    private static (Complex S11, Complex S12, Complex S21, Complex S22) Branch(double g, double c, double rs,
                                                                               IReadOnlyDictionary<string, double> p, double f, double z0)
    {
        double w = 2 * Math.PI * f;
        Complex zj = 1 / new Complex(g, w * c);
        Complex ys = 1 / (zj + rs + new Complex(0, w * p.GetValueOrDefault("Ls"))) + new Complex(0, w * p.GetValueOrDefault("Cp"));
        Complex y11 = ys + new Complex(0, w * p.GetValueOrDefault("Cpa"));
        Complex y22 = ys + new Complex(0, w * p.GetValueOrDefault("Cpc"));
        Complex y12 = -ys;
        // S = (I − z0·Y)(I + z0·Y)⁻¹ for a two-port.
        Complex a11 = 1 + z0 * y11, a12 = z0 * y12, a21 = z0 * y12, a22 = 1 + z0 * y22;
        Complex det = a11 * a22 - a12 * a21;
        Complex i11 = a22 / det, i12 = -a12 / det, i21 = -a21 / det, i22 = a11 / det;
        Complex b11 = 1 - z0 * y11, b12 = -z0 * y12, b21 = -z0 * y12, b22 = 1 - z0 * y22;
        return (b11 * i11 + b12 * i21, b11 * i12 + b12 * i22, b21 * i11 + b22 * i21, b21 * i12 + b22 * i22);
    }

    private static void Write(Complex[] s, int k, (Complex S11, Complex S12, Complex S21, Complex S22) m)
    {
        s[4 * k] = m.S11; s[4 * k + 1] = m.S12; s[4 * k + 2] = m.S21; s[4 * k + 3] = m.S22;
    }

    // ── The DC fit ───────────────────────────────────────────────────────────

    /// <summary>The current below which a point is the instrument's, not the diode's: ten times the median magnitude of the
    /// fifth of the forward points at the lowest voltage, or 1 pA, whichever is larger.</summary>
    internal static double Floor(IReadOnlyList<DiodeDcPoint> dc)
    {
        var fwd = dc.Where(p => p.V > 0).OrderBy(p => p.V).ToList();
        if (fwd.Count < 5) return 1e-12;
        var low = fwd.Take(Math.Max(2, fwd.Count / 5)).Select(p => Math.Abs(p.I)).OrderBy(x => x).ToList();
        return Math.Max(1e-12, 10 * low[low.Count / 2]);
    }

    /// <summary>The forward exponential's points: down from the largest forward voltage while the current stays above
    /// <paramref name="floor"/>. A lone point that rises above the floor at a low bias is the instrument's noise, not the
    /// diode's; counted, one such spike pulls the fitted N up to reach it.</summary>
    internal static List<DiodeDcPoint> ForwardRun(IReadOnlyList<DiodeDcPoint> dc, double floor)
    {
        var run = new List<DiodeDcPoint>();
        foreach (var p in dc.Where(p => p.V > 0).OrderByDescending(p => p.V))
        {
            if (p.I <= floor) break;
            run.Add(p);
        }
        run.Reverse();
        return run;
    }

    /// <summary>
    /// The points held at the instrument's compliance: at each end of the sweep, three or more points whose current is the
    /// largest of that polarity to within 0.2 % — the current an analyser stops at, not the device's. A diode's reverse
    /// sweep run into breakdown ends that way, flat at the compliance, and a fit that took those points would draw a
    /// breakdown that stops growing.
    /// </summary>
    internal static IReadOnlyList<DiodeDcPoint> Compliance(IReadOnlyList<DiodeDcPoint> dc)
    {
        var held = new List<DiodeDcPoint>();
        foreach (int sign in new[] { 1, -1 })
        {
            var side = dc.Where(p => sign * p.V > 0 && sign * p.I > 0).ToList();
            if (side.Count < 3) continue;
            double max = side.Max(p => Math.Abs(p.I));
            var at = side.Where(p => Math.Abs(p.I) >= 0.998 * max).ToList();
            if (at.Count >= 3) held.AddRange(at);
        }
        return held;
    }

    /// <summary><paramref name="dc"/> without its points at compliance, and a sentence for each polarity that had some.</summary>
    internal static IReadOnlyList<DiodeDcPoint> WithoutCompliance(IReadOnlyList<DiodeDcPoint> dc, List<string>? lines)
    {
        var held = Compliance(dc);
        if (held.Count == 0) return dc;
        var ids = held.ToHashSet();
        lines?.Add($"compliance: {held.Count} point(s) at {Si(Math.Abs(held[0].I), "A")}, from {G(held.Max(p => p.V))} to {G(held.Min(p => p.V))} V, " +
                   "are the instrument's limit, not the diode's, and are left out.");
        return [.. dc.Where(p => !ids.Contains(p))];
    }

    /// <summary>
    /// Fits the junction's DC parameters to <paramref name="dc"/>, measured at <paramref name="tempC"/>; the card's Tnom is that
    /// temperature. Lines say what was fitted, what was not and why.
    /// </summary>
    public static Dictionary<string, double> FitDc(IReadOnlyList<DiodeDcPoint> dc, double tempC, List<string> lines)
    {
        double vt = Temperature.ThermalVoltage(Temperature.ToKelvin(tempC));
        dc = WithoutCompliance(dc, lines);
        double floor = Floor(dc);
        var fwd = ForwardRun(dc, floor);
        if (fwd.Count < 4)
            throw new ModelingException("DcIv", $"only {fwd.Count} forward point(s) carry current above the instrument's floor ({Si(floor, "A")}); " +
                                                "the forward exponential needs at least 4.");

        // The slope of ln I in the decades before series resistance bends it: from ten times the floor to a thirtieth of the
        // largest current, or the lower two thirds of the points when that range is too thin.
        double top = fwd[^1].I;
        var straight = fwd.Where(p => p.I >= 10 * floor && p.I <= top / 30).ToList();
        if (straight.Count < 3) straight = fwd.Take(Math.Max(3, 2 * fwd.Count / 3)).ToList();
        var (slope, intercept) = Line(straight.Select(p => p.V).ToArray(), straight.Select(p => Math.Log(p.I)).ToArray());
        double n0 = slope > 0 ? Math.Clamp(1 / (slope * vt), 0.8, 6) : 1.2;
        double is0 = Math.Exp(intercept);
        double rs0 = Median(fwd.Skip(4 * fwd.Count / 5).Select(p => (p.V - n0 * vt * Math.Log(p.I / is0)) / p.I).Where(double.IsFinite)
                               .DefaultIfEmpty(0).ToList());
        rs0 = Math.Max(rs0, 0);

        double[] Residuals(IReadOnlyDictionary<string, double> p)
        {
            var d = Junction(p, tempC, tempC);
            double rs = p["Rs"];
            var r = new double[fwd.Count];
            for (int k = 0; k < fwd.Count; k++)
            {
                double im = At(d, fwd[k].V - fwd[k].I * rs).I;
                r[k] = Math.Log(Math.Max(im, 1e-30)) - Math.Log(fwd[k].I);
            }
            return r;
        }

        var basic = new[] { new Coord("Is", is0, 1e-40, 1e-3, Log: true), new("N", n0, 0.5, 10), new("Rs", rs0, 0, 1e5) };
        var p1 = Lm(basic, Residuals, new Dictionary<string, double>());
        double rms1 = Rms(Residuals(p1));

        // A second exponential where the low-bias points ask for one: kept only when it cuts the error by a quarter, with Nr
        // between 1 and 5 (outside that it is fitting noise, not recombination).
        var low = fwd.Take(Math.Max(3, fwd.Count / 3)).ToList();
        var d1 = Junction(p1, tempC, tempC);
        double isr0 = Median(low.Select(pt =>
        {
            double vj = pt.V - pt.I * p1["Rs"];
            double extra = pt.I - At(d1, vj).I;
            return extra > 0 ? extra / Math.Exp(vj / (2 * vt)) : double.NaN;
        }).Where(double.IsFinite).DefaultIfEmpty(p1["Is"]).ToList());
        var withR = basic.Select(c => c with { Start = p1[c.Name] })
                         .Concat([new Coord("Isr", Math.Max(isr0, 1e-40), 1e-40, 1e-3, Log: true), new("Nr", 2, 1, 5)]).ToArray();
        var p2 = Lm(withR, Residuals, new Dictionary<string, double>());
        double rms2 = Rms(Residuals(p2));
        Dictionary<string, double> p;
        if (rms2 < 0.75 * rms1 && p2["Nr"] > 1.05 && p2["Nr"] < 4.95 && p2["Nr"] > p2["N"])
        {
            p = p2;
            lines.Add($"forward: Is {Si(p["Is"], "A")}, N {G(p["N"])}, Rs {Si(p["Rs"], "Ω")}; recombination Isr {Si(p["Isr"], "A")}, Nr {G(p["Nr"])} " +
                      $"(it cuts the error from {Pct(Math.Exp(rms1) - 1)} to {Pct(Math.Exp(rms2) - 1)}); {fwd.Count} points above the floor of {Si(floor, "A")}.");
        }
        else
        {
            p = p1;
            p["Isr"] = 0;
            p["Nr"] = 2;
            lines.Add($"forward: Is {Si(p["Is"], "A")}, N {G(p["N"])}, Rs {Si(p["Rs"], "Ω")}; no recombination term (a second exponential " +
                      $"cut the error from {Pct(Math.Exp(rms1) - 1)} to only {Pct(Math.Exp(rms2) - 1)}); {fwd.Count} points above the floor of {Si(floor, "A")}.");
        }

        FitBreakdown(dc, floor, vt, p, lines);
        return p;
    }

    /// <summary>Bv, Ibv and Nbv from the reverse points that rise above the leakage: the steepest part of the reverse curve, as
    /// ln|I| linear in V. None when the data never leaves its leakage, and the lines say so.</summary>
    /// <summary>The reverse leakage: the median |I| of the half of the reverse sweep nearer 0 V, and at least the floor. A
    /// reverse point within thirty times it is leakage, which the diode has no term for; beyond it, breakdown.</summary>
    internal static double Leakage(IReadOnlyList<DiodeDcPoint> dc, double floor)
    {
        var rev = dc.Where(x => x.V < 0).OrderByDescending(x => x.V).ToList();
        return rev.Count == 0 ? floor : Math.Max(floor, Median(rev.Take(Math.Max(1, rev.Count / 2)).Select(x => Math.Abs(x.I)).ToList()));
    }

    private static void FitBreakdown(IReadOnlyList<DiodeDcPoint> dc, double floor, double vt, Dictionary<string, double> p, List<string> lines)
    {
        p["Bv"] = 0;
        p["Ibv"] = 1e-3;
        p["Nbv"] = 1;
        var rev = dc.Where(x => x.V < 0).OrderByDescending(x => x.V).ToList();          // from 0 V downwards
        if (rev.Count < 5) { lines.Add("reverse: too few points for breakdown; none modelled (Bv = 0)."); return; }
        // Breakdown is where the current leaves the leakage behind: beyond thirty times the median of the nearer half of the
        // sweep. The leakage before it is not something this diode draws — it has no term for it — and is reported, not fitted.
        double leak = Leakage(dc, floor);
        var knee = rev.Where(x => -x.I > 30 * leak).ToList();
        if (knee.Count < 3)
        {
            lines.Add($"reverse: the data stays within {Si(30 * leak, "A")} down to {G(rev[^1].V)} V; no breakdown modelled (Bv = 0).");
            return;
        }
        // In junction voltage: deep in breakdown the current is large enough that Rs carries a good part of the terminal's.
        double rs = p["Rs"];
        double[] vj = [.. knee.Select(x => x.V - x.I * rs)];
        var (slope, intercept) = Line(vj, knee.Select(x => Math.Log(-x.I)).ToArray());
        if (!(slope < 0))
        {
            lines.Add("reverse: the current does not grow towards breakdown; none modelled (Bv = 0).");
            return;
        }
        var b = (Start: 0, K: -slope, A: intercept);
        // ln|I| = a − k·vj below −Bv, which the model writes Ibv·exp(−(Bv + vj)/(Nbv·Vt)): k = 1/(Nbv·Vt) and Ibv = e^(a + k·Bv).
        // Bv sits just inside the start, so every point fitted is one the breakdown branch draws.
        // The branch switches on at −Bv carrying Ibv, from nothing: Bv is put where the line falls to the leakage, so that
        // step is the size of the current the data already has there, and no larger — any Bv on the line draws the same
        // curve beyond it. Never past the knee's first point, and never at or below 0 V.
        double bv = Math.Min(-vj[0] - 1e-6, (Math.Log(leak) - b.A) / b.K);
        if (!(bv > 0.05)) bv = -vj[0] - 1e-6;
        double ibv = Math.Exp(b.A + b.K * bv);
        p["Bv"] = bv;
        p["Ibv"] = ibv;
        p["Nbv"] = 1 / (b.K * vt);
        lines.Add($"reverse: breakdown Bv {G(bv)} V at Ibv {Si(ibv, "A")}, Nbv {G(p["Nbv"])}, from {knee.Count} points beyond {Si(30 * leak, "A")}; " +
                  $"the leakage nearer 0 V (about {Si(leak, "A")}) has no term in the model and is not fitted.");
    }

    // ── The S fit ────────────────────────────────────────────────────────────

    /// <summary>
    /// Fits the charge and the extrinsics to <paramref name="sp"/> with the DC parameters in <paramref name="p"/> held, and
    /// writes them into it. At most <paramref name="maxFrequencies"/> frequencies of each bias are fitted, spread evenly.
    /// </summary>
    public static void FitS(IReadOnlyList<DiodeSPoint> sp, double tempC, Dictionary<string, double> p, List<string> lines, int maxFrequencies = 40)
    {
        if (sp.Count == 0) throw new ModelingException("SParams", "no S-parameter bias to fit the charge to.");
        var d0 = Junction(p, tempC, tempC);
        double rs = p["Rs"];
        var gOf = sp.Select(b => At(d0, JunctionVoltage(d0, rs, b.V))).ToArray();
        var vjOf = sp.Select(b => JunctionVoltage(d0, rs, b.V)).ToArray();
        var picks = sp.Select(b => Spread(b.FrequenciesHz.Length, maxFrequencies)).ToArray();

        // Starts from the lowest frequency of the biases that do not conduct: the pad capacitances from Y11 + Y12 and
        // Y22 + Y12, the device's from −Y12, and a depletion law through it with Cp the constant part.
        var cold = Enumerable.Range(0, sp.Count).Where(k => gOf[k].G * 50 < 1e-3).ToList();
        if (cold.Count == 0) cold = [Enumerable.Range(0, sp.Count).MinBy(k => sp[k].V)];
        var cpa = new List<double>(); var cpc = new List<double>();
        var cs = new List<(double V, double C)>();
        foreach (int k in cold)
        {
            var b = sp[k];
            int f = picks[k][0];
            double w = 2 * Math.PI * b.FrequenciesHz[f];
            var (y11, y12, y22) = Y(b, f);
            cpa.Add((y11 + y12).Imaginary / w);
            cpc.Add((y22 + y12).Imaginary / w);
            cs.Add((vjOf[k], -y12.Imaginary / w));
        }
        var (cj0, vj, m, cp) = Depletion(cs);
        double cj0s = Math.Max(cj0, 1e-18);

        var coords = new[]
        {
            new Coord("Cj0", cj0s, 0, 1e-9, Scale: cj0s), new("Vj", vj, 0.05, 3), new("M", m, 0.05, 3),
            new("Tt", 1e-13, 0, 1e-7, Scale: 1e-12), new("Ls", 1e-12, 0, 1e-7, Scale: 1e-11),
            new("Cpa", Math.Max(Median(cpa), 0), 0, 1e-10, Scale: Math.Max(cj0s, 1e-15)),
            new("Cpc", Math.Max(Median(cpc), 0), 0, 1e-10, Scale: Math.Max(cj0s, 1e-15)),
            new("Cp", Math.Max(cp, 0), 0, 1e-10, Scale: Math.Max(cj0s, 1e-15)),
        };
        double[] Residuals(IReadOnlyDictionary<string, double> q)
        {
            var all = new Dictionary<string, double>(p);
            foreach (var (k, v) in q) all[k] = v;
            var d = Junction(all, tempC, tempC);
            double rsNow = rs;
            var r = new List<double>();
            for (int k = 0; k < sp.Count; k++)
            {
                var (_, g, c) = At(d, JunctionVoltage(d, rsNow, sp[k].V));
                foreach (int f in picks[k])
                {
                    var m4 = Branch(g, c, rsNow, all, sp[k].FrequenciesHz[f], sp[k].Z0);
                    Complex[] mm = [m4.S11, m4.S12, m4.S21, m4.S22];
                    for (int e = 0; e < 4; e++)
                    {
                        Complex delta = mm[e] - sp[k].S[4 * f + e];
                        r.Add(delta.Real);
                        r.Add(delta.Imaginary);
                    }
                }
            }
            return [.. r];
        }
        var fitted = Lm(coords, Residuals, new Dictionary<string, double>(), iterations: 300);
        foreach (var (k, v) in fitted) p[k] = v;
        p["Fc"] = Fc;
        lines.Add($"charge: Cj0 {Si(p["Cj0"], "F")}, Vj {G(p["Vj"])} V, M {G(p["M"])}, Tt {Si(p["Tt"], "s")}; " +
                  $"extrinsic: Ls {Si(p["Ls"], "H")}, Cpa {Si(p["Cpa"], "F")}, Cpc {Si(p["Cpc"], "F")}, Cp {Si(p["Cp"], "F")}; " +
                  $"{sp.Count} biases, {picks.Sum(x => x.Length)} frequency points.");
    }

    /// <summary>Y11, Y12 and Y22 of a bias at one frequency.</summary>
    private static (Complex Y11, Complex Y12, Complex Y22) Y(DiodeSPoint b, int f)
    {
        Complex s11 = b.S[4 * f], s12 = b.S[4 * f + 1], s21 = b.S[4 * f + 2], s22 = b.S[4 * f + 3];
        Complex det = (1 + s11) * (1 + s22) - s12 * s21;
        double y0 = 1 / b.Z0;
        return (y0 * ((1 - s11) * (1 + s22) + s12 * s21) / det, y0 * (-2 * s12) / det, y0 * ((1 + s11) * (1 - s22) + s12 * s21) / det);
    }

    /// <summary>C(V) = Cp + Cj0·(1 − V/Vj)^−M through the cold biases: Vj and M on a grid, Cp ≥ 0 and Cj0 by least squares.</summary>
    private static (double Cj0, double Vj, double M, double Cp) Depletion(List<(double V, double C)> cs)
    {
        if (cs.Count < 3) return (Math.Max(Median(cs.Select(x => x.C).ToList()), 1e-18), 0.8, 0.5, 0);
        (double, double, double, double) best = (0, 0.8, 0.5, 0);
        double bestCost = double.PositiveInfinity;
        for (double vj = 0.1; vj <= 1.5001; vj += 0.05)
            for (double m = 0.1; m <= 2.5001; m += 0.025)
            {
                double[] u = [.. cs.Select(x => Math.Pow(Math.Max(1 - Math.Min(x.V, Fc * vj) / vj, 1e-6), -m))];
                double[] c = [.. cs.Select(x => x.C)];
                var (a, cp) = Line(u, c);
                if (cp < 0) { cp = 0; a = u.Zip(c, (x, y) => x * y).Sum() / u.Sum(x => x * x); }
                if (a <= 0) continue;
                double cost = u.Zip(c, (x, y) => Math.Pow(cp + a * x - y, 2)).Sum();
                if (cost < bestCost) { bestCost = cost; best = (a, vj, m, cp); }
            }
        return best;
    }

    // ── Comparing a model with data ──────────────────────────────────────────

    /// <summary>
    /// How <paramref name="p"/> compares with DC data at <paramref name="tempC"/>: the RMS relative current error over the
    /// points above the floor that the model draws — forward, and reverse in breakdown — and the worst point. Reverse points
    /// within thirty times the leakage (<see cref="Leakage"/>) are leakage, which the diode has no term for: they are
    /// reported in their own sentence and not counted — the same points the fit leaves out.
    /// </summary>
    public static DiodeSetMetrics CompareDc(string set, IReadOnlyList<DiodeDcPoint> dc, IReadOnlyDictionary<string, double> p,
                                            double tempC, double tnomC)
    {
        dc = WithoutCompliance(dc, null);
        double floor = Floor(dc);
        double knee = 30 * Leakage(dc, floor);
        // A point at zero bias carries the instrument's offset, which is leakage as much as the reverse side's.
        bool IsLeakage(DiodeDcPoint x) => x.V <= 0 && -x.I <= knee;
        var run = ForwardRun(dc, floor).ToHashSet();
        var noise = dc.Count(x => x.V > 0 && x.I > floor && !run.Contains(x));
        var all = dc.Where(x => Math.Abs(x.I) > floor && (x.V <= 0 || run.Contains(x)))
                    .Select(x => (x, e: Math.Log(Math.Max(Math.Abs(Current(p, tempC, tnomC, x.V)), 1e-30) / Math.Abs(x.I)))).ToList();
        var err = all.Where(t => !IsLeakage(t.x)).ToList();
        var leak = all.Where(t => IsLeakage(t.x)).ToList();
        if (err.Count == 0)
            return new DiodeSetMetrics(set, "DcIv", tempC, [$"{set}: no forward or breakdown point above the floor of {Si(floor, "A")}."]);
        double rms = Math.Exp(Math.Sqrt(err.Average(t => t.e * t.e))) - 1;
        var worst = err.MaxBy(t => Math.Abs(t.e));
        var fwd = err.Where(t => t.x.V > 0).ToList();
        double rmsF = fwd.Count > 0 ? Math.Exp(Math.Sqrt(fwd.Average(t => t.e * t.e))) - 1 : double.NaN;
        var lines = new List<string>
        {
            $"{set}: DC current within {Pct(rms)} RMS over {err.Count} points above {Si(floor, "A")}" +
            (fwd.Count > 0 && fwd.Count < err.Count ? $" (forward {Pct(rmsF)})" : "") +
            $"; the worst, {Pct(Math.Exp(Math.Abs(worst.e)) - 1)}, at {G(worst.x.V)} V" + At(tempC, tnomC) + ".",
        };
        if (leak.Count > 0)
            lines.Add($"{set}: {leak.Count} reverse or zero-bias point(s) before breakdown carry leakage, {Si(leak.Min(t => Math.Abs(t.x.I)), "A")} to " +
                      $"{Si(leak.Max(t => Math.Abs(t.x.I)), "A")}, which the diode has no term for; not counted.");
        if (noise > 0)
            lines.Add($"{set}: {noise} forward point(s) below where the exponential starts rise above the floor alone, the instrument's noise; not counted.");
        return new DiodeSetMetrics(set, "DcIv", tempC, lines) { DcRmsRelative = rms };
    }

    /// <summary>How <paramref name="p"/> compares with S data: per bias the worst VSWR between model and data in S11 and S22, and
    /// over everything the median and 95th-percentile |ΔS|.</summary>
    public static DiodeSetMetrics CompareS(string set, IReadOnlyList<DiodeSPoint> sp, IReadOnlyDictionary<string, double> p,
                                           double tempC, double tnomC)
    {
        var deltas = new List<double>();
        double w11 = 1, w22 = 1;
        string at11 = "", at22 = "";
        foreach (var b in sp)
        {
            var m = S(p, tempC, tnomC, b.V, b.FrequenciesHz, b.Z0);
            for (int f = 0; f < b.FrequenciesHz.Length; f++)
            {
                for (int e = 0; e < 4; e++) deltas.Add((m[4 * f + e] - b.S[4 * f + e]).Magnitude);
                double v11 = RfCore.RfHelpers.VswrFromGamma(b.S[4 * f], m[4 * f]);
                double v22 = RfCore.RfHelpers.VswrFromGamma(b.S[4 * f + 3], m[4 * f + 3]);
                if (v11 > w11) { w11 = v11; at11 = $"{G(b.V)} V, {G(b.FrequenciesHz[f] / 1e9)} GHz"; }
                if (v22 > w22) { w22 = v22; at22 = $"{G(b.V)} V, {G(b.FrequenciesHz[f] / 1e9)} GHz"; }
            }
        }
        deltas.Sort();
        double med = deltas[deltas.Count / 2], p95 = deltas[Math.Min(deltas.Count - 1, (int)(0.95 * deltas.Count))];
        string line = $"{set}: S at {sp.Count} biases, |ΔS| median {G3(med)}, 95 % {G3(p95)}; worst VSWR between model and data " +
                      $"S11 {w11.ToString("0.00", CultureInfo.InvariantCulture)} ({at11}), S22 {w22.ToString("0.00", CultureInfo.InvariantCulture)} ({at22})";
        return new DiodeSetMetrics(set, "SParams", tempC, [line + At(tempC, tnomC) + "."])
        {
            WorstVswr11 = w11, WorstVswr22 = w22, MedianDeltaS = med, P95DeltaS = p95,
        };
    }

    private static string At(double tempC, double tnomC) =>
        Math.Abs(tempC - tnomC) < 1e-9 ? ""
        : $"; at {G(tempC)} °C, through the model's temperature relations from its {G(tnomC)} °C (Xti 3 and Eg 1.11 eV, the component's defaults, which this fit does not set)";

    // ── Least squares ────────────────────────────────────────────────────────

    /// <summary>One fitted value: its start and bounds; a log coordinate for a value spanning decades, else scaled by
    /// <see cref="Scale"/> (or by the larger of |start| and 1).</summary>
    internal sealed record Coord(string Name, double Start, double Min, double Max, bool Log = false, double Scale = 0);

    /// <summary>
    /// Levenberg–Marquardt over <paramref name="coords"/> on <paramref name="residuals"/>, with a forward-difference Jacobian,
    /// each step clamped to the bounds. Returns every coordinate's value.
    /// </summary>
    internal static Dictionary<string, double> Lm(IReadOnlyList<Coord> coords, Func<IReadOnlyDictionary<string, double>, double[]> residuals,
                                                  Dictionary<string, double> held, int iterations = 200)
    {
        int n = coords.Count;
        double[] scale = [.. coords.Select(c => c.Log ? 1 : c.Scale > 0 ? c.Scale : Math.Max(Math.Abs(c.Start), 1))];
        double Enc(Coord c, double v, int i) => c.Log ? Math.Log(Math.Clamp(v, c.Min, c.Max)) : Math.Clamp(v, c.Min, c.Max) / scale[i];
        double Dec(Coord c, double u, int i) => c.Log ? Math.Clamp(Math.Exp(u), c.Min, c.Max) : Math.Clamp(u * scale[i], c.Min, c.Max);
        double[] x = [.. coords.Select((c, i) => Enc(c, c.Start, i))];
        Dictionary<string, double> Values(double[] u)
        {
            var d = new Dictionary<string, double>(held, StringComparer.Ordinal);
            for (int i = 0; i < n; i++) d[coords[i].Name] = Dec(coords[i], u[i], i);
            return d;
        }
        double[] Clamp(double[] u) => [.. u.Select((v, i) => Enc(coords[i], Dec(coords[i], v, i), i))];
        double Cost(double[] r) => r.Sum(v => double.IsFinite(v) ? v * v : 1e30);

        double[] r0 = residuals(Values(x));
        double cost = Cost(r0), lambda = 1e-3;
        for (int it = 0; it < iterations; it++)
        {
            var jac = new double[r0.Length, n];
            for (int j = 0; j < n; j++)
            {
                double h = 1e-6 * Math.Max(Math.Abs(x[j]), 1);
                var xp = (double[])x.Clone();
                xp[j] += h;
                if (Dec(coords[j], xp[j], j) == Dec(coords[j], x[j], j)) { xp[j] = x[j] - h; h = -h; }   // at the upper bound
                double[] rp = residuals(Values(xp));
                for (int k = 0; k < r0.Length; k++) jac[k, j] = (rp[k] - r0[k]) / h;
            }
            var jtj = new double[n, n];
            var jtr = new double[n];
            for (int a = 0; a < n; a++)
            {
                for (int k = 0; k < r0.Length; k++) jtr[a] += jac[k, a] * (double.IsFinite(r0[k]) ? r0[k] : 0);
                for (int b = a; b < n; b++)
                {
                    double s = 0;
                    for (int k = 0; k < r0.Length; k++) s += jac[k, a] * jac[k, b];
                    jtj[a, b] = jtj[b, a] = s;
                }
            }
            bool improved = false;
            for (int tries = 0; tries < 12 && !improved; tries++)
            {
                var m = new double[n, n];
                for (int a = 0; a < n; a++)
                    for (int b = 0; b < n; b++) m[a, b] = jtj[a, b] + (a == b ? lambda * Math.Max(jtj[a, a], 1e-30) : 0);
                double[]? step = Solve(m, [.. jtr.Select(v => -v)]);
                if (step is null) { lambda *= 10; continue; }
                double[] xn = Clamp([.. x.Zip(step, (a, b) => a + b)]);
                double[] rn = residuals(Values(xn));
                double cn = Cost(rn);
                if (cn < cost)
                {
                    bool small = cost - cn < 1e-12 * cost;
                    x = xn; r0 = rn; cost = cn; lambda = Math.Max(lambda / 10, 1e-12);
                    improved = true;
                    if (small) return Values(x);
                }
                else lambda *= 10;
            }
            if (!improved) break;
        }
        return Values(x);
    }

    private static double[]? Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        var m = (double[,])a.Clone();
        var x = (double[])b.Clone();
        for (int c = 0; c < n; c++)
        {
            int piv = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[piv, c])) piv = r;
            if (!(Math.Abs(m[piv, c]) > 1e-300)) return null;
            if (piv != c)
            {
                for (int k = 0; k < n; k++) (m[c, k], m[piv, k]) = (m[piv, k], m[c, k]);
                (x[c], x[piv]) = (x[piv], x[c]);
            }
            for (int r = c + 1; r < n; r++)
            {
                double f = m[r, c] / m[c, c];
                for (int k = c; k < n; k++) m[r, k] -= f * m[c, k];
                x[r] -= f * x[c];
            }
        }
        for (int c = n - 1; c >= 0; c--)
        {
            double s = x[c];
            for (int k = c + 1; k < n; k++) s -= m[c, k] * x[k];
            x[c] = s / m[c, c];
        }
        return x.All(double.IsFinite) ? x : null;
    }

    // ── Small helpers ────────────────────────────────────────────────────────

    private static (double Slope, double Intercept) Line(double[] x, double[] y)
    {
        double mx = x.Average(), my = y.Average();
        double sxx = x.Sum(v => (v - mx) * (v - mx)), sxy = x.Zip(y, (a, b) => (a - mx) * (b - my)).Sum();
        double slope = sxx > 0 ? sxy / sxx : 0;
        return (slope, my - slope * mx);
    }

    private static int[] Spread(int count, int max) =>
        count <= max ? [.. Enumerable.Range(0, count)]
        : [.. Enumerable.Range(0, max).Select(k => (int)Math.Round(k * (count - 1) / (double)(max - 1))).Distinct()];

    private static double Median(List<double> v)
    {
        if (v.Count == 0) return 0;
        v.Sort();
        return v[v.Count / 2];
    }

    private static double Rms(double[] r) => Math.Sqrt(r.Average(v => v * v));

    internal static string G(double v) => v.ToString("G4", CultureInfo.InvariantCulture);
    private static string G3(double v) => v.ToString("G2", CultureInfo.InvariantCulture);
    internal static string Pct(double rel) => (100 * rel).ToString(rel < 0.01 ? "0.00" : "0.0", CultureInfo.InvariantCulture) + " %";
    /// <summary>A value with an SI prefix; below an atto, as a power of ten — a wide-bandgap junction's Is is far below one.</summary>
    internal static string Si(double v, string unit) =>
        v != 0 && Math.Abs(v) < 1e-18 ? v.ToString("0.00e0", System.Globalization.CultureInfo.InvariantCulture) + " " + unit : ConservationCheck.Si(v, unit);
}

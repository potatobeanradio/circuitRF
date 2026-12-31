using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>The driver stage of §8.5: one class-AB level-1 device from per-mm values (§15 q2 is open, so the final
/// stage's process values stand in for the driver's, assumed). Its drain capacitance (Cds + Cgd) is absorbed by a shunt
/// inductance at the centre, and every load here is the impedance beyond it: the plane the contours are drawn at and the
/// interstage network starts from.</summary>
public sealed record DriverSpec
{
    public required double WidthMm { get; init; }
    public required double Vdd { get; init; }
    public required double Centre { get; init; }
    public PerMm PerMm { get; init; } = new();
    /// <summary>Knee, V; at least the 0.5 V soft knee the level-1 device draws (assumed).</summary>
    public double Knee { get; init; } = 0.5;
    public double RoptOhmMm { get; init; } = 80;
    public double DensityWPerMm { get; init; } = 10;
    /// <summary>Gate bias above threshold as a fraction of the rated gate swing: class AB (assumed 5 %).</summary>
    public double Quiescent { get; init; } = 0.05;

    /// <summary>What it is called.</summary>
    public string Name { get; init; } = "driver";
    /// <summary>When set, a load is read at this much compression, dB, as a load-pull at constant compression is: the drive rises until the drain's swing takes that off
    /// the current, or until the device gives the current it has at that compression (<see cref="ClassCStep.OfRated"/>), whichever is first, with a knee in proportion to the current. NaN reads a load at
    /// <see cref="DriverStage.CompressionDb"/> below the small-signal gain, up to the rated gate swing.</summary>
    public double ConstantCompressionDb { get; init; } = double.NaN;

    /// <summary>The input as matched (<see cref="DriverStage.MatchInput"/>); null is Rin and Cgs matched at the centre.</summary>
    public InputPath? Input { get; init; }

    public double Ropt => RoptOhmMm / WidthMm;
    /// <summary>The power the periphery is rated for, W: the density times the width.</summary>
    public double RatedW => DensityWPerMm * WidthMm;
}

/// <summary>One load on the driver's contours: the power and efficiency at full drive (the rated gate swing), and the
/// small-signal transducer gain.</summary>
public readonly record struct DriverPoint(Complex Gamma, Complex Z, double PowerW, double Efficiency, double GainDb);

/// <summary>The driver's load contours at one frequency on a Γ lattice referred to its Ropt (NaN outside |Γ| ≤ edge).</summary>
public sealed record DriverContours(double Ropt, double Frequency, int N, double[] Axis, DriverPoint[] Points,
    DriverPoint MaxPower, DriverPoint MaxEfficiency, DriverPoint MaxGain)
{
    /// <summary>The same contours for a driver <paramref name="k"/> times as wide: every value per mm scales, so Γ, the
    /// efficiency and the gain stay and the power scales with the width.</summary>
    public DriverContours Scaled(double k)
    {
        DriverPoint S(DriverPoint p) => p with { Z = p.Z / k, PowerW = p.PowerW * k };
        return this with { Ropt = Ropt / k, Points = [.. Points.Select(S)], MaxPower = S(MaxPower), MaxEfficiency = S(MaxEfficiency), MaxGain = S(MaxGain) };
    }

    /// <summary>A contour of one quantity at <paramref name="level"/> as polyline pieces separated by NaN (marching squares).</summary>
    public Complex[] Contour(Func<DriverPoint, double> of, double level)
    {
        var o = new List<Complex>();
        var nan = new Complex(double.NaN, double.NaN);
        double V(int i, int j) => of(Points[i * N + j]);
        Complex G(int i, int j) => new(Axis[j], Axis[i]);
        for (int i = 0; i + 1 < N; i++)
            for (int j = 0; j + 1 < N; j++)
            {
                double a = V(i, j), b = V(i, j + 1), c = V(i + 1, j + 1), d = V(i + 1, j);
                if (!(double.IsFinite(a) && double.IsFinite(b) && double.IsFinite(c) && double.IsFinite(d))) continue;
                var cut = new List<Complex>();
                void Edge(double v1, double v2, Complex p1, Complex p2)
                {
                    if ((v1 < level) == (v2 < level)) return;
                    double t = (level - v1) / (v2 - v1);
                    cut.Add(p1 + t * (p2 - p1));
                }
                Edge(a, b, G(i, j), G(i, j + 1)); Edge(b, c, G(i, j + 1), G(i + 1, j + 1));
                Edge(c, d, G(i + 1, j + 1), G(i + 1, j)); Edge(d, a, G(i + 1, j), G(i, j));
                for (int k = 0; k + 1 < cut.Count; k += 2) { o.Add(cut[k]); o.Add(cut[k + 1]); o.Add(nan); }
            }
        return [.. o];
    }
}

/// <summary>The interstage network (§8.5 item 3): elements from the driver's load plane to the splitter's input.</summary>
public sealed record Interstage(IReadOnlyList<Element> Elements, double Centre)
{
    /// <summary>The load the driver sees when the Doherty's input is <paramref name="zIn"/> at <paramref name="f"/>.</summary>
    public Complex LoadAt(Complex zIn, double f)
    {
        var m = Element.Chain(Elements, f, Centre);
        return (m.A * zIn + m.B) / (m.C * zIn + m.D);
    }

    /// <summary>The Doherty input's voltage over the driver plane's voltage.</summary>
    public Complex VoltageRatio(Complex zIn, double f)
    {
        var m = Element.Chain(Elements, f, Centre);
        return 1 / (m.A + m.B / zIn);
    }
}

/// <summary>The lineup at one frequency and Doherty drive: what the driver must give, the load it sees there, and both
/// stages together. <see cref="DriverLimits"/> is a point the driver cannot reach at its rated gate swing.</summary>
public readonly record struct LineupPoint(double Drive, double DriverDrive, Complex DriverLoad, double PoutW, double PdcW, double DriverPdcW,
    double PinW, double GainDb, double DriverGainDb, double PhaseDeg, double DriverPhaseDeg, bool DriverLimits);

/// <summary>The whole lineup over the final stage's grid (§8.5 item 4). <see cref="Total"/> reads the lineup by the
/// grid's own rules (efficiency at a power, average efficiency): the final's output over both stages' DC power.</summary>
public sealed record Lineup(Grid Final, Grid Total, LineupPoint[] Points)
{
    public LineupPoint At(int fi, int xi) => Points[Final.Index(fi, xi)];
}

public static class DriverStage
{
    /// <summary>Drive of the small-signal gain point: below the class-AB bias, so the device is linear there.</summary>
    public const double SmallDrive = 0.02;

    /// <summary>The driver as a level-1 device whose rated gate swing (drive 1) gives the rated power at Ropt.</summary>
    public static Level1Device Device(DriverSpec s)
    {
        double i1 = Math.Sqrt(2 * s.RatedW / s.Ropt);
        double gm = s.PerMm.Gm * s.WidthMm;
        double vg = i1 / (gm * DriveLaw.Fundamental(1, -s.Quiescent));
        return new Level1Device
        {
            Name = s.Name, WidthMm = s.WidthMm, Vdd = s.Vdd, Knee = Math.Max(s.Knee, 0.5), PerMm = s.PerMm,
            GateBias = s.Quiescent * vg, PeakCurrent = i1, Input = s.Input ?? Level1.MatchedInput(s.PerMm, s.WidthMm, s.Centre, vg),
        };
    }

    /// <summary>The driver's input matched conjugately at full drive into Ropt, Cgd in (§8.8 item 3's "at peak"), with the
    /// available power kept: matched to Rin and Cgs alone, the Miller capacitance detunes the gate at every load above a
    /// few ohms and the contours show the input's mismatch rather than the drain's load.</summary>
    public static DriverSpec MatchInput(DriverSpec s)
    {
        var p = InputMatching.Match(Problem(s with { Input = null }, s.Ropt), InputMatch.Peak, 1);
        return s with { Input = ((Level1Device)p.Devices[0]).Input };
    }

    /// <summary>The shunt inductance that absorbs the driver's Cds + Cgd at the centre (the first element of the interstage).</summary>
    public static Element Absorb(DriverSpec s)
    {
        double w0 = 2 * Math.PI * s.Centre, c = (s.PerMm.Cds + s.PerMm.Cgd) * s.WidthMm;
        return c > 0 ? Element.ShuntBranch(l: 1 / (w0 * w0 * c)) : Element.SeriesBranch();
    }

    /// <summary>The driver alone into load <paramref name="z"/> (beyond the absorbing inductance).</summary>
    public static PaProblem Problem(DriverSpec s, Complex z) => new()
    {
        Name = s.Name, Centre = s.Centre, Devices = [Device(s)], Drives = [DriveLaw.Main()],
        Network = new StarNetwork([[Absorb(s)]], [], new Termination(Math.Max(z.Real, 1e-6), z.Imaginary), s.Centre),
        SpecifiedPeak = s.RatedW,
    };

    /// <summary>Gain compression the contours are read at, dB (assumed): a driver's P1dB.</summary>
    public const double CompressionDb = 1;
    private static readonly double[] ContourDrives = [SmallDrive, .. Evaluator.Linspace(0.3, 1, 11)];

    /// <summary>Power and efficiency at <see cref="CompressionDb"/> of gain compression or at the rated gate swing,
    /// whichever comes first (the level-1 current has no limit of its own, so the gate swing stands for it), and the
    /// small-signal gain. At fixed full drive the efficiency only rises into the knee at ever higher loads.</summary>
    public static DriverPoint At(DriverSpec s, Complex z, double f)
    {
        if (!double.IsNaN(s.ConstantCompressionDb)) return AtCompression(s, z, f);
        var g = Evaluator.Solve(Problem(s, z), [f], ContourDrives);
        var gam = (z - s.Ropt) / (z + s.Ropt);
        double g0 = g.TransducerGainDb(0, 0);
        for (int xi = 1; xi < g.Nx; xi++)
        {
            double c = g0 - g.TransducerGainDb(0, xi);
            if (c < CompressionDb) continue;
            double cp = g0 - g.TransducerGainDb(0, xi - 1), t = c > cp ? Math.Clamp((CompressionDb - cp) / (c - cp), 0, 1) : 1;
            double p = g.Pout[xi - 1] + t * (g.Pout[xi] - g.Pout[xi - 1]), e = g.Efficiency(0, xi - 1) + t * (g.Efficiency(0, xi) - g.Efficiency(0, xi - 1));
            return new DriverPoint(gam, z, p, e, g0);
        }
        return new DriverPoint(gam, z, g.Pout[^1], g.Efficiency(0, g.Nx - 1), g0);
    }

    private static readonly double[] CompressionDrives = Evaluator.Linspace(0.2, 4, 39);

    private static DriverPoint AtCompression(DriverSpec s, Complex z, double f)
    {
        double knee = s.Knee, most = ClassCStep.OfRated(s.ConstantCompressionDb);
        DriverPoint at = default;
        for (int round = 0; round < 4; round++)
        {
            var p = Problem(s with { Knee = knee }, z);
            var d = (Level1Device)p.Devices[0];
            var g = Evaluator.Solve(p, [f], CompressionDrives);
            double Compressed(int xi) => 20 * Math.Log10(d.Current(g.GateVoltage[xi].Magnitude).Fundamental / Math.Max(g.Current[xi].Magnitude, 1e-12));
            int x = 0;
            while (x < g.Nx - 1 && Compressed(x) < s.ConstantCompressionDb && g.CurrentRatio(0, x, 0) < most) x++;
            double t = 1;
            if (x > 0)
            {
                double c1 = Compressed(x), c0 = Compressed(x - 1), i1 = g.CurrentRatio(0, x, 0), i0 = g.CurrentRatio(0, x - 1, 0);
                if (c1 >= s.ConstantCompressionDb && c1 > c0) t = Math.Min(t, (s.ConstantCompressionDb - c0) / (c1 - c0));
                if (i1 >= most && i1 > i0) t = Math.Min(t, (most - i0) / (i1 - i0));
            }
            double Read(Func<int, double> of) => x == 0 ? of(0) : of(x - 1) + t * (of(x) - of(x - 1));
            at = new DriverPoint((z - s.Ropt) / (z + s.Ropt), z, Read(i => g.Pout[i]), Read(i => g.Efficiency(0, i)), Read(i => g.TransducerGainDb(0, i)));
            double next = s.Knee * Math.Min(1, Read(i => g.CurrentRatio(0, i, 0)));
            if (Math.Abs(next - knee) < 0.01) break;
            knee = next;
        }
        return at;
    }

    /// <summary>The contours on an <paramref name="n"/> × <paramref name="n"/> Γ lattice (referred to Ropt) within |Γ| ≤ <paramref name="edge"/>.</summary>
    public static DriverContours Contours(DriverSpec s, double f, int n = 21, double edge = 0.9)
    {
        var axis = Evaluator.Linspace(-edge, edge, n);
        var pts = new DriverPoint[n * n];
        var nan = new DriverPoint(Complex.Zero, Complex.Zero, double.NaN, double.NaN, double.NaN);
        Parallel.For(0, n * n, ij =>
        {
            var gam = new Complex(axis[ij % n], axis[ij / n]);
            pts[ij] = gam.Magnitude > edge + 1e-9 ? nan : At(s, s.Ropt * (1 + gam) / (1 - gam), f);
        });
        var ok = pts.Where(p => double.IsFinite(p.PowerW)).ToArray();
        return new DriverContours(s.Ropt, f, n, axis, pts, ok.MaxBy(p => p.PowerW), ok.MaxBy(p => p.Efficiency), ok.MaxBy(p => p.GainDb));
    }

    /// <summary>§8.5 item 2: the load set by one slider, 0 at maximum efficiency and 1 at maximum power, along the line between them.</summary>
    public static Complex Between(DriverContours c, double slider)
    {
        var g = c.MaxEfficiency.Gamma + Math.Clamp(slider, 0, 1) * (c.MaxPower.Gamma - c.MaxEfficiency.Gamma);
        return c.Ropt * (1 + g) / (1 - g);
    }

    /// <summary>A lossless L-section, as the driver sees it, that turns <paramref name="zIn"/> (the Doherty's input) into
    /// <paramref name="wanted"/> at the centre. Low-pass (series L, shunt C) when one exists, else the smaller reactances;
    /// with <paramref name="cost"/>, the one it rates lowest.</summary>
    public static Interstage Match(double centre, Complex zIn, Complex wanted, Func<Interstage, double>? cost = null)
    {
        double w = 2 * Math.PI * centre;
        var cands = new List<(Element[] E, double Score)>();
        Element Ser(double x) => x >= 0 ? Element.SeriesBranch(l: x / w) : Element.SeriesBranch(c: -1 / (w * x));
        Element Sh(double b) => b >= 0 ? Element.ShuntBranch(c: b / w) : Element.ShuntBranch(l: -1 / (w * b));
        double Score(double x, double b) => (x >= 0 ? 0 : 1) + (b >= 0 ? 0 : 1) + 1e-3 * (Math.Abs(x) / Math.Max(wanted.Magnitude, 1e-9) + Math.Abs(b) * zIn.Magnitude);
        // series at the driver, shunt at the Doherty: Z = jX + 1/(jB + Yin)
        var y = 1 / zIn;
        double r = y.Real / wanted.Real - y.Real * y.Real;
        if (r >= 0)
            foreach (double sg in new[] { 1.0, -1.0 })
            {
                double bt = sg * Math.Sqrt(r), b = bt - y.Imaginary;
                double x = wanted.Imaginary - (1 / new Complex(y.Real, bt)).Imaginary;
                cands.Add(([Ser(x), Sh(b)], Score(x, b)));
            }
        // shunt at the driver, series at the Doherty: Y = jB + 1/(Zin + jX)
        var yt = 1 / wanted;
        double q = zIn.Real / yt.Real - zIn.Real * zIn.Real;
        if (q >= 0)
            foreach (double sg in new[] { 1.0, -1.0 })
            {
                double xt = sg * Math.Sqrt(q), x = xt - zIn.Imaginary;
                double b = yt.Imaginary - (1 / new Complex(zIn.Real, xt)).Imaginary;
                cands.Add(([Sh(b), Ser(x)], Score(x, b)));
            }
        if (cands.Count == 0) return new Interstage([], centre);
        // with a cost (the band's worst mismatch, say), the cheapest of the up to four L-sections; else the low-pass one
        return cost is null ? new Interstage([.. cands.MinBy(c => c.Score).E], centre)
                            : cands.Select(c => new Interstage([.. c.E], centre)).MinBy(cost)!;
    }

    /// <summary>The final stage's input reflection at each drive of frequency fi: one device's own, to its source resistance; a Doherty's at the splitter's input (its Z0), each gate's
    /// reflection (referred to its source resistance, as the splitter's ideal transformers carry it) through the splitter,
    /// Γin = S11 + S1o (I − Γ S_oo)⁻¹ Γ So1. Without a splitter design, an unloaded ideal split (Γin from the gates alone).</summary>
    public static Complex[] FinalInput(Grid g, int fi, SplitterDesign split)
    {
        double f = g.Frequencies[fi];
        Complex Gate(int xi, int k)
        {
            var d = (Level1Device)g.Problem.Devices[k];
            var c = Element.Chain(d.Input.Elements, f, g.Problem.Centre);
            var zp = g.InputImpedance[g.Index(fi, xi) * g.Nd + k];
            var z = (c.A * zp + c.B) / (c.C * zp + c.D);
            return (z - d.Input.SourceR) / (z + d.Input.SourceR);
        }
        if (g.Nd == 1) return [.. Enumerable.Range(0, g.Nx).Select(xi => Gate(xi, 0))];
        var s = Splitter.S(split, f);
        var o = new Complex[g.Nx];
        for (int xi = 0; xi < g.Nx; xi++)
        {
            Complex a = Gate(xi, 0), b = Gate(xi, 1);
            // (I − Γ S_oo) w = Γ So1, Γin = S11 + S1o w
            Complex m11 = 1 - a * s[1, 1], m12 = -a * s[1, 2], m21 = -b * s[2, 1], m22 = 1 - b * s[2, 2];
            Complex r1 = a * s[1, 0], r2 = b * s[2, 0], det = m11 * m22 - m12 * m21;
            Complex w1 = (r1 * m22 - m12 * r2) / det, w2 = (m11 * r2 - m21 * r1) / det;
            o[xi] = s[0, 0] + s[0, 1] * w1 + s[0, 2] * w2;
        }
        return o;
    }

    /// <summary>The splitter the lineup is read through: the fitted one, or an ideal Wilkinson at the devices' split.</summary>
    public static SplitterDesign SplitOf(PaProblem p, SplitterDesign? fitted)
    {
        if (fitted is not null) return fitted;
        var d = p.Devices.Cast<Level1Device>().ToArray();
        // one device needs none: only the impedance its source is referred to is read
        if (d.Length == 1) return new SplitterDesign { Centre = p.Centre, PowerRatio = 1 };
        return new SplitterDesign { Centre = p.Centre, PowerRatio = d[1].Input.AvailablePower / d[0].Input.AvailablePower };
    }

    /// <summary>The lineup over the final's grid with the level-1 driver of <paramref name="s"/>, solved at each moving load.</summary>
    public static Lineup Solve(Grid fin, SplitterDesign split, DriverSpec s, Interstage net, double lossDb, int driverDrives = 60)
    {
        var ys = Evaluator.Linspace(SmallDrive, 1, driverDrives);
        return Solve(fin, split, net, lossDb, (f, load) => (Evaluator.Solve(Problem(s, load), [f], ys), 0));
    }

    /// <summary>The lineup over the final's grid: at each frequency and drive the power the Doherty takes in (available
    /// times 1 − |Γin|², which sets its state whatever the source), the load the driver sees through the interstage, the
    /// driver drive that delivers that power plus the interstage loss, and both stages' DC power. The phase is the final's
    /// plus the driver's transfer to the Doherty's incident wave. <paramref name="driverAt"/> gives the driver's own grid
    /// (over its drives) and the frequency row to read for a frequency and a load: a level-1 driver is solved at that load;
    /// another Doherty (§8.6) is read at its own termination.</summary>
    public static Lineup Solve(Grid fin, SplitterDesign split, Interstage net, double lossDb, Func<double, Complex, (Grid G, int Fi)> driverAt)
    {
        double loss = Math.Pow(10, lossDb / 10), z0 = split.Z0;
        int np = fin.Nf * fin.Nx;
        var pts = new LineupPoint[np];
        var pdc = new double[np];
        for (int fi = 0; fi < fin.Nf; fi++)
        {
            double f = fin.Frequencies[fi];
            var gin = FinalInput(fin, fi, split);
            double ref0 = double.NaN, refD = double.NaN;
            var zin = gin.Select(g => z0 * (1 + g) / (1 - g)).ToArray();
            var loads = zin.Select(z => net.LoadAt(z, f)).ToArray();
            var dgr = new (Grid G, int Fi)[fin.Nx];
            Parallel.For(0, fin.Nx, xi => dgr[xi] = driverAt(f, loads[xi]));
            for (int xi = 0; xi < fin.Nx; xi++)
            {
                int i = fin.Index(fi, xi);
                double need = fin.AvailableInput[i] * (1 - gin[xi].Magnitude * gin[xi].Magnitude) * loss;
                var (dg, df) = dgr[xi];
                int b0 = dg.Index(df, 0), n = dg.Nx;
                double Po(int j) => dg.Pout[b0 + j];
                bool limits = need > Po(n - 1);
                double y, pd, pav;
                Complex vdrv;
                if (limits) { y = dg.Drives[n - 1]; pd = dg.Pdc[b0 + n - 1]; pav = dg.AvailableInput[b0 + n - 1]; vdrv = dg.LoadVoltage[b0 + n - 1]; }
                else if (need <= Po(0))
                {
                    // below the first drive the driver is linear: scale it
                    double sc = Math.Sqrt(need / Math.Max(Po(0), 1e-30));
                    y = dg.Drives[0] * sc; pd = dg.Pdc[b0]; pav = dg.AvailableInput[b0] * sc * sc; vdrv = dg.LoadVoltage[b0] * sc;
                }
                else
                {
                    int j = 1;
                    while (j < n - 1 && Po(j) < need) j++;
                    double t = Po(j) > Po(j - 1) ? Math.Clamp((need - Po(j - 1)) / (Po(j) - Po(j - 1)), 0, 1) : 1;
                    // one path's driver is often far larger than it needs, so it works at a few steps of its drive: between them power goes as the drive squared
                    if (fin.Problem.Devices.Count == 1 && Po(j) > Po(j - 1)) t = Math.Clamp((Math.Sqrt(need) - Math.Sqrt(Po(j - 1))) / (Math.Sqrt(Po(j)) - Math.Sqrt(Po(j - 1))), 0, 1);
                    double L(double[] v) => v[b0 + j - 1] + t * (v[b0 + j] - v[b0 + j - 1]);
                    y = dg.Drives[j - 1] + t * (dg.Drives[j] - dg.Drives[j - 1]); pd = L(dg.Pdc); pav = L(dg.AvailableInput);
                    vdrv = dg.LoadVoltage[b0 + j - 1] + t * (dg.LoadVoltage[b0 + j] - dg.LoadVoltage[b0 + j - 1]);
                }
                // the incident wave at the Doherty's input from the driver plane's voltage: a1 ∝ V_D·(1 + Z0/Zin)
                var a1 = vdrv * net.VoltageRatio(zin[xi], f) * (1 + z0 / zin[xi]);
                double phD = vdrv.Phase * 180 / Math.PI, ph = (a1.Phase + fin.LoadVoltage[i].Phase) * 180 / Math.PI;
                if (double.IsNaN(ref0)) { ref0 = ph; refD = phD; }
                pdc[i] = fin.Pdc[i] + pd;
                double pdel = Math.Min(need, Po(n - 1));
                pts[i] = new LineupPoint(fin.Drives[xi], y, loads[xi], fin.Pout[i], pdc[i], pd, pav,
                    // a point the driver cannot reach has no lineup gain: the final's output there is not what it would give
                    !limits && pav > 0 && fin.Pout[i] > 0 ? 10 * Math.Log10(fin.Pout[i] / pav) : double.NaN,
                    pav > 0 && pdel > 0 ? 10 * Math.Log10(pdel / pav) : double.NegativeInfinity,
                    Math.IEEERemainder(ph - ref0, 360), Math.IEEERemainder(phD - refD, 360), limits);
            }
        }
        var total = Grid.FromRuns(fin.Problem, fin.Frequencies, fin.Drives, [.. fin.Pout], pdc, [.. fin.LoadVoltage]);
        return new Lineup(fin, total, pts);
    }

    /// <summary>The driver's small-signal Rollett K and μ at <paramref name="f"/> (Rin, Cgs, Cgd, Cds, gm, off-state loss).</summary>
    public static (double K, double Mu) Stability(DriverSpec s, double f)
    {
        var d = Device(s);
        double w = 2 * Math.PI * f;
        var j = Complex.ImaginaryOne;
        // intrinsic Y, then Rin in series with the gate
        Complex y11 = j * w * (d.Cgs + d.Cgd), y12 = -j * w * d.Cgd, y21 = d.Gm - j * w * d.Cgd, y22 = j * w * (d.Cds + d.Cgd) + d.Goff;
        var dy = y11 * y22 - y12 * y21;
        Complex z11 = y22 / dy + d.Rin, z12 = -y12 / dy, z21 = -y21 / dy, z22 = y11 / dy;
        double r0 = 50;
        var dz = (z11 + r0) * (z22 + r0) - z12 * z21;
        Complex s11 = ((z11 - r0) * (z22 + r0) - z12 * z21) / dz, s22 = ((z11 + r0) * (z22 - r0) - z12 * z21) / dz;
        Complex s12 = 2 * z12 * r0 / dz, s21 = 2 * z21 * r0 / dz;
        var ds = s11 * s22 - s12 * s21;
        double k = (1 - s11.Magnitude * s11.Magnitude - s22.Magnitude * s22.Magnitude + ds.Magnitude * ds.Magnitude) / (2 * (s12 * s21).Magnitude);
        double mu = (1 - s11.Magnitude * s11.Magnitude) / ((s22 - ds * Complex.Conjugate(s11)).Magnitude + (s12 * s21).Magnitude);
        return (k, mu);
    }

    /// <summary>§8.5 item 6: the driver's second harmonic delivered into the Doherty's input at full rated drive, dBc of the
    /// fundamental it delivers there. The drain current's harmonic from its conduction angle; at 2f the drain sees Cds + Cgd,
    /// the absorbing inductance and the interstage ending in <paramref name="zIn2"/> (the Doherty's input at 2f).</summary>
    public static double SecondHarmonicDbc(DriverSpec s, Interstage net, Complex zLoad, Complex zIn2)
    {
        var d = Device(s);
        double vg = d.PeakCurrent / (d.Gm * DriveLaw.Fundamental(1, -s.Quiescent));
        // the current's fundamental and second harmonic over one period (256 points)
        Complex h1 = 0, h2 = 0;
        for (int k = 0; k < 256; k++)
        {
            double t = 2 * Math.PI * k / 256, i = d.Gm * Math.Max(0, vg * Math.Cos(t) + d.GateBias);
            h1 += i * Complex.FromPolarCoordinates(2.0 / 256, -t);
            h2 += i * Complex.FromPolarCoordinates(2.0 / 256, -2 * t);
        }
        double f2 = 2 * s.Centre, w2 = 2 * Math.PI * f2;
        var zt2 = net.LoadAt(zIn2, f2);
        var ab = Absorb(s);
        var yDrain = new Complex(0, w2 * (d.Cds + d.Cgd)) + (ab.L > 0 ? 1 / new Complex(0, w2 * ab.L) : 0) + 1 / zt2;
        var v2 = h2.Magnitude / yDrain.Magnitude;
        double p2 = 0.5 * v2 * v2 * (1 / zt2).Real;
        double p1 = 0.5 * h1.Magnitude * h1.Magnitude * (zLoad.Real > 0 ? zLoad.Real : s.Ropt);
        return p2 > 0 && p1 > 0 ? 10 * Math.Log10(p2 / p1) : double.NegativeInfinity;
    }

    /// <summary>The final stage's small-signal input at frequency <paramref name="f"/> (2f for the harmonic): each gate's chain
    /// ending in Rin + Cgs (Cgd left out) referred to its source resistance, through the splitter.</summary>
    public static Complex FinalInputSmall(PaProblem p, SplitterDesign split, double f)
    {
        var g = new Complex[p.Devices.Count];
        for (int k = 0; k < g.Length; k++)
        {
            var d = (Level1Device)p.Devices[k];
            var c = Element.Chain(d.Input.Elements, f, p.Centre);
            var zp = new Complex(d.Rin, -1 / (2 * Math.PI * f * d.Cgs));
            var z = (c.A * zp + c.B) / (c.C * zp + c.D);
            g[k] = (z - d.Input.SourceR) / (z + d.Input.SourceR);
        }
        if (g.Length == 1) return split.Z0 * (1 + g[0]) / (1 - g[0]);
        var s = Splitter.S(split, f);
        Complex m11 = 1 - g[0] * s[1, 1], m12 = -g[0] * s[1, 2], m21 = -g[1] * s[2, 1], m22 = 1 - g[1] * s[2, 2];
        Complex r1 = g[0] * s[1, 0], r2 = g[1] * s[2, 0], det = m11 * m22 - m12 * m21;
        var gin = s[0, 0] + s[0, 1] * (r1 * m22 - m12 * r2) / det + s[0, 2] * (m11 * r2 - m21 * r1) / det;
        return split.Z0 * (1 + gin) / (1 - gin);
    }
}

/// <summary>The lineup as one amplifier block for the RF Chain Budget (R-doh13-3): at one frequency its AM-AM, input power
/// (the driver's available input) against output power, both dBm, Pin strictly increasing and only where the driver
/// reaches; the small-signal gain; and the input and DC power at the average output power, since a block's DC power is
/// one number.</summary>
public sealed record ChainBlock(double Frequency, double[] PinDbm, double[] PoutDbm, double GainDb, double PdcAverageW, double PinAverageDbm)
{
    private static double Dbm(double w) => 10 * Math.Log10(w) + 30;

    public static ChainBlock From(Lineup lu, int fi, double averageW)
    {
        var pin = new List<double>();
        var pout = new List<double>();
        double pdcAvg = double.NaN, pinAvg = double.NaN;
        LineupPoint? prev = null;
        for (int xi = 0; xi < lu.Final.Nx; xi++)
        {
            var pt = lu.At(fi, xi);
            if (pt.DriverLimits || pt.PinW <= 0 || pt.PoutW <= 0) continue;
            if (double.IsNaN(pdcAvg) && prev is { } a && pt.PoutW >= averageW)
            {
                double t = (averageW - a.PoutW) / Math.Max(1e-30, pt.PoutW - a.PoutW);
                pdcAvg = a.PdcW + t * (pt.PdcW - a.PdcW);
                pinAvg = Dbm(a.PinW + t * (pt.PinW - a.PinW));
            }
            if (pin.Count == 0 || Dbm(pt.PinW) > pin[^1]) { pin.Add(Dbm(pt.PinW)); pout.Add(Dbm(pt.PoutW)); }
            prev = pt;
        }
        if (pin.Count < 2) throw new InvalidOperationException("The lineup has fewer than two points the driver reaches.");
        return new ChainBlock(lu.Final.Frequencies[fi], [.. pin], [.. pout], pout[0] - pin[0], pdcAvg, pinAvg);
    }
}

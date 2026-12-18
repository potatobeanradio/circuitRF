using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>A level-1 device's values per mm of gate periphery (§7.2). The defaults are the round numbers §7.5 and
/// §8.8 use: 0.25 S/mm, Cgs 1.2, Cgd 0.04 and Cds 0.35 pF/mm, and 0.5 Ω of input resistance at 25 mm.</summary>
public sealed record PerMm
{
    /// <summary>Transconductance, S/mm.</summary>
    public double Gm { get; init; } = 0.25;
    /// <summary>Gate to source capacitance, F/mm.</summary>
    public double Cgs { get; init; } = 1.2e-12;
    /// <summary>Feedback (gate to drain) capacitance, F/mm.</summary>
    public double Cgd { get; init; } = 0.04e-12;
    /// <summary>Drain to source capacitance, F/mm.</summary>
    public double Cds { get; init; } = 0.35e-12;
    /// <summary>Input resistance in series with the intrinsic gate, Ω·mm.</summary>
    public double RinOhmMm { get; init; } = 12.5;
    /// <summary>Off-state loss as a resistance across the drain, Ω·mm; zero is lossless.</summary>
    public double RoffOhmMm { get; init; }
}

/// <summary>The input path of one device: a source of resistance <see cref="SourceR"/> and EMF <see cref="Emf"/> at
/// full drive, then a chain of elements to the gate pin (source side first). The common drive scales the EMF; the
/// device's <see cref="DriveLaw"/> gives its phase.</summary>
public sealed record InputPath
{
    public required double SourceR { get; init; }
    /// <summary>Open-circuit source voltage at full drive, V peak.</summary>
    public required double Emf { get; init; }
    public IReadOnlyList<Element> Elements { get; init; } = [];

    /// <summary>Available power at full drive, W.</summary>
    public double AvailablePower => Emf * Emf / (8 * SourceR);
}

/// <summary>Level 1 of §7.2: a conduction-angle current generator, gm·max(0, vg − threshold), with its knee, Cds,
/// Cgd, Cgs, input resistance and off-state loss, all from per-mm values. The evaluator solves its gate and drain
/// together (D-12): the drain reaches the gate through Cgd, so the input match moves with the load.</summary>
public sealed record Level1Device : IDevice
{
    public required string Name { get; init; }
    public required double WidthMm { get; init; }
    public required double Vdd { get; init; }
    public double Knee { get; init; }
    public PerMm PerMm { get; init; } = new();
    /// <summary>Gate bias above threshold, V. Zero is class B; negative is class C, turning on when the gate swing passes
    /// −<see cref="GateBias"/>; positive is class AB.</summary>
    public double GateBias { get; init; }
    public required InputPath Input { get; init; }
    /// <summary>The fundamental current the design asks of it at full drive, A. Only ratios are read from it.</summary>
    public double PeakCurrent { get; init; }

    public int Level => 1;
    public double SwingLimit => Vdd - Knee;
    public double Gm => PerMm.Gm * WidthMm;
    public double Cgs => PerMm.Cgs * WidthMm;
    public double Cgd => PerMm.Cgd * WidthMm;
    public double Cds => PerMm.Cds * WidthMm;
    public double Rin => PerMm.RinOhmMm / WidthMm;
    public double Goff => PerMm.RoffOhmMm > 0 ? WidthMm / PerMm.RoffOhmMm : 0;

    /// <summary>Fundamental and DC drain current for a gate swing of amplitude <paramref name="vg"/>, before the knee.</summary>
    public (double Fundamental, double Dc) Current(double vg) =>
        (Gm * DriveLaw.Fundamental(vg, -GateBias), Gm * DriveLaw.Dc(vg, -GateBias));

    /// <summary>Fundamental current over gate amplitude: the device's large-signal transconductance at that swing.</summary>
    public double Describing(double vg)
    {
        double v = Math.Max(vg, 1e-9 * Math.Max(1, Math.Abs(GateBias)));
        return Gm * DriveLaw.Fundamental(v, -GateBias) / v;
    }
}

/// <summary>Turning an architecture's ideal devices into level-1 ones (§7.2) with the same peak currents and turn-on.</summary>
public static class Level1
{
    /// <summary>Main gate swing at full drive the conversion asks for, V peak: §8.8's 4 V.</summary>
    public const double MainGateSwing = 4.0;

    /// <summary>Replaces each ideal device of <paramref name="p"/> by a level-1 device of width <paramref name="widthsMm"/>.
    /// The gate swing is set so the device gives the same fundamental at full drive with the same turn-on, the input is
    /// conjugately matched to Rin and Cgs at the centre (Cgd left out, as a design made before it was known), and the
    /// output path starts with a shunt inductance that absorbs Cds + Cgd at the centre (§8.8 item 2).</summary>
    public static DohertyProblem FromIdeal(DohertyProblem p, IReadOnlyList<double> widthsMm, PerMm perMm, bool absorbOutput = true)
    {
        if (p.Network is not StarNetwork star) throw new ArgumentException("Level 1 needs a network of element chains.");
        int n = p.Devices.Count;
        var devices = new IDevice[n];
        var paths = new List<IReadOnlyList<Element>>();
        double w0 = 2 * Math.PI * p.Centre;
        for (int k = 0; k < n; k++)
        {
            var d = p.Devices[k];
            var law = p.Drives[k];
            double width = widthsMm[k];
            double gm = perMm.Gm * width;
            double b = law.Law == ConductionLaw.ClassB ? 0 : law.TurnOn;
            double vg = d.PeakCurrent / (gm * DriveLaw.Fundamental(1, b));
            double knee = d is IdealDevice id ? id.Knee : d.Vdd - d.SwingLimit;
            var dev = new Level1Device
            {
                Name = d.Name, WidthMm = width, Vdd = d.Vdd, Knee = knee, PerMm = perMm,
                GateBias = -b * vg, PeakCurrent = d.PeakCurrent,
                Input = MatchedInput(perMm, width, p.Centre, vg),
            };
            devices[k] = dev;
            var path = new List<Element>();
            double c = dev.Cds + dev.Cgd;
            if (absorbOutput && c > 0) path.Add(Element.ShuntBranch(l: 1 / (w0 * w0 * c)));
            path.AddRange(star.Paths[k]);
            paths.Add(path);
        }
        return p with
        {
            Devices = devices,
            Network = new StarNetwork(paths, star.LoadChain, star.Termination, star.Centre),
        };
    }

    /// <summary>An input conjugately matched to Rin and Cgs at <paramref name="centre"/>: a source of resistance Rin
    /// and a series inductance resonating Cgs, with the EMF that gives <paramref name="gateSwing"/> at the gate.</summary>
    public static InputPath MatchedInput(PerMm perMm, double widthMm, double centre, double gateSwing)
    {
        double w0 = 2 * Math.PI * centre;
        double rin = perMm.RinOhmMm / widthMm;
        double xgs = 1 / (w0 * perMm.Cgs * widthMm);
        return new InputPath
        {
            SourceR = rin,
            Emf = gateSwing * 2 * rin / xgs,
            Elements = [Element.SeriesBranch(l: xgs / w0)],
        };
    }
}

/// <summary>Where the input match is made (§8.8 item 3): the gate matched as if Cgd were absent, or conjugately at the
/// break point or at peak with Cgd in. The load moves between them, and with it the input.</summary>
public enum InputMatch { CgsOnly, BreakPoint, Peak }

public static class InputMatching
{
    /// <summary>Rebuilds each level-1 device's input as a source of resistance Re Zin and one series L or C cancelling
    /// Im Zin, with Zin read at the plane where the match sits (outside <paramref name="segments"/>, the input chain from
    /// the match to the gate pin) at the chosen drive and the centre. The available power is kept, so a drive means the
    /// same input power whatever the match. Zin depends on the gate swing through Cgd, so it is repeated to a fixed point.</summary>
    public static DohertyProblem Match(DohertyProblem p, InputMatch how, double breakDrive, IReadOnlyList<IReadOnlyList<Element>>? segments = null)
    {
        int n = p.Devices.Count;
        var devs = p.Devices.Cast<Level1Device>().ToArray();
        var seg = segments ?? [.. Enumerable.Range(0, n).Select(_ => (IReadOnlyList<Element>)[])];
        double f0 = p.Centre, w0 = 2 * Math.PI * f0, x = how == InputMatch.Peak ? 1 : breakDrive;
        var pav = devs.Select(d => d.Input.AvailablePower).ToArray();
        var cur = p;
        for (int round = 0; round < 6; round++)
        {
            var probe = how == InputMatch.CgsOnly
                ? cur with { Devices = [.. cur.Devices.Cast<Level1Device>().Select(d => d with { PerMm = d.PerMm with { Cgd = 0 } })] }
                : cur;
            var g = Evaluator.Solve(probe, [f0], [x]);
            var next = new IDevice[n];
            for (int k = 0; k < n; k++)
            {
                var zpin = g.InputImpedance[k];
                var m = Element.Chain(seg[k], f0, f0);
                var z = (m.A * zpin + m.B) / (m.C * zpin + m.D);
                double r = Math.Max(z.Real, 1e-6), xs = -z.Imaginary;
                var match = xs >= 0 ? Element.SeriesBranch(l: xs / w0) : Element.SeriesBranch(c: 1 / (w0 * -xs));
                var d = (Level1Device)cur.Devices[k];
                next[k] = d with
                {
                    Input = new InputPath { SourceR = r, Emf = Math.Sqrt(8 * r * pav[k]), Elements = [match, .. seg[k]] },
                };
            }
            cur = cur with { Devices = next };
        }
        return cur;
    }

    /// <summary>The same problem with the peaking device's off state at its generator — Cds + Cgd, the shunt inductance
    /// that absorbs them at the centre and the off-state loss — around an ideal current generator: the ledger's "peaking
    /// off-state loading" row (§3.1) on its own.</summary>
    public static DohertyProblem WithOffState(DohertyProblem ideal, int peaking, double widthMm, PerMm perMm)
    {
        if (ideal.Network is not StarNetwork star) return ideal;
        double c = (perMm.Cds + perMm.Cgd) * widthMm, w0 = 2 * Math.PI * ideal.Centre;
        var path = new List<Element>();
        if (c > 0) { path.Add(Element.ShuntBranch(c: c)); path.Add(Element.ShuntBranch(l: 1 / (w0 * w0 * c))); }
        if (perMm.RoffOhmMm > 0) path.Add(Element.ShuntBranch(r: perMm.RoffOhmMm / widthMm));
        path.AddRange(star.Paths[peaking]);
        var paths = star.Paths.ToList();
        paths[peaking] = path;
        return ideal with { Network = new StarNetwork(paths, star.LoadChain, star.Termination, star.Centre) };
    }
}

/// <summary>The joint input and output solve for level-1 devices (D-12). Unknowns are each intrinsic gate and drain
/// voltage; each generator is the describing-function conductance h·vg, iterated to its own gate swing, and the swing
/// limit (D-6) lowers h until the drain is within its limit.</summary>
internal static class JointEvaluator
{
    public static void Solve(DohertyProblem p, Grid grid, SolveOptions o)
    {
        int n = p.Devices.Count, m = 2 * n;
        var dev = new Level1Device[n];
        for (int k = 0; k < n; k++)
            dev[k] = p.Devices[k] as Level1Device
                ?? throw new ArgumentException("A problem with a level-1 device needs every device at level 1.");

        var yin = new Complex[n];
        var eth = new Complex[n];
        var e = new Complex[n];
        var h = new double[n];
        var vg = new Complex[n];
        var vd = new Complex[n];
        for (int fi = 0; fi < grid.Nf; fi++)
        {
            double f = grid.Frequencies[fi], fn = f / p.Centre, w = 2 * Math.PI * f;
            var net = p.Network.At(f);
            for (int k = 0; k < n; k++)
            {
                var c = Element.Chain(dev[k].Input.Elements, f, p.Centre);
                double rs = dev[k].Input.SourceR;
                var zback = (c.B + rs * c.D) / (c.A + rs * c.C);
                eth[k] = 1 / (c.A + rs * c.C);
                yin[k] = 1 / (zback + dev[k].Rin);
                h[k] = dev[k].Describing(0);
            }
            for (int xi = 0; xi < grid.Nx; xi++)
            {
                double x = grid.Drives[xi];
                for (int k = 0; k < n; k++)
                    e[k] = x * dev[k].Input.Emf * eth[k] * Complex.FromPolarCoordinates(1, -p.Drives[k].Lag(fn, x));

                Iterate(dev, net, w, yin, e, h, vg, vd, limit: false, o);
                double unclipped = Output(dev, net, w, h, vg, vd).P;
                bool over = false;
                for (int k = 0; k < n; k++) over |= vd[k].Magnitude > dev[k].SwingLimit * (1 + 1e-9);
                if (o.SwingLimit && over) Iterate(dev, net, w, yin, e, h, vg, vd, limit: true, o);

                var (pout, vt) = Output(dev, net, w, h, vg, vd);
                var cur = new Complex[n];
                var pdc = new double[n];
                var zin = new Complex[n];
                for (int k = 0; k < n; k++)
                {
                    cur[k] = -h[k] * vg[k];
                    var (fund, dc) = dev[k].Current(vg[k].Magnitude);
                    double scale = fund > 0 ? cur[k].Magnitude / fund : 0;
                    pdc[k] = dev[k].Vdd * dc * scale;
                    var iin = (e[k] - vg[k]) * yin[k];
                    zin[k] = iin.Magnitude > 0 ? (vg[k] + dev[k].Rin * iin) / iin : Complex.Zero;
                }
                double pav = 0;
                for (int k = 0; k < n; k++) pav += x * x * dev[k].Input.AvailablePower;
                grid.StoreJoint(fi, xi, cur, vd, vg, zin, pdc, vt, pout, unclipped, pav);
            }
        }
    }

    /// <summary>Damped fixed point on each device's h. Without the limit h follows its own gate swing; with it, h is also
    /// held to the value that keeps the drain at its limit.</summary>
    private static void Iterate(Level1Device[] dev, NetworkPoint net, double w, Complex[] yin, Complex[] e, double[] h,
        Complex[] vg, Complex[] vd, bool limit, SolveOptions o)
    {
        int n = dev.Length;
        for (int it = 0; it < o.MaxIterations; it++)
        {
            Linear(dev, net, w, yin, e, h, vg, vd);
            double moved = 0, scale = 0;
            for (int k = 0; k < n; k++)
            {
                double target = dev[k].Describing(vg[k].Magnitude);
                if (limit)
                {
                    double v = vd[k].Magnitude;
                    if (v > 0) target = Math.Min(target, Math.Max(h[k], 1e-6 * target) * dev[k].SwingLimit / v);
                }
                double next = 0.5 * h[k] + 0.5 * target;
                moved = Math.Max(moved, Math.Abs(next - h[k]));
                scale = Math.Max(scale, Math.Abs(next));
                h[k] = next;
            }
            if (moved <= 1e-10 * Math.Max(scale, 1e-30)) break;
        }
        Linear(dev, net, w, yin, e, h, vg, vd);
    }

    /// <summary>Gate rows: (Yin + jω(Cgs + Cgd))·vg − jωCgd·vd = Yin·E. Drain rows: vd + Z·(Yd·vd + (h − jωCgd)·vg) = 0,
    /// Yd = jω(Cds + Cgd) + Goff, Z the network at the generators.</summary>
    private static void Linear(Level1Device[] dev, NetworkPoint net, double w, Complex[] yin, Complex[] e, double[] h,
        Complex[] vg, Complex[] vd)
    {
        int n = dev.Length, m = 2 * n;
        var a = new Complex[m, m];
        var rhs = new Complex[m];
        for (int k = 0; k < n; k++)
        {
            var jcgd = new Complex(0, w * dev[k].Cgd);
            a[k, k] = yin[k] + new Complex(0, w * (dev[k].Cgs + dev[k].Cgd));
            a[k, n + k] = -jcgd;
            rhs[k] = yin[k] * e[k];
            a[n + k, n + k] += 1;
            for (int j = 0; j < n; j++)
            {
                var yd = new Complex(dev[j].Goff, w * (dev[j].Cds + dev[j].Cgd));
                a[n + k, n + j] += net.Z[k, j] * yd;
                a[n + k, j] += net.Z[k, j] * (h[j] - new Complex(0, w * dev[j].Cgd));
            }
        }
        var u = new ComplexLu(a).Solve(rhs);
        for (int k = 0; k < n; k++) { vg[k] = u[k]; vd[k] = u[n + k]; }
    }

    /// <summary>Output power and the termination voltage from the current the devices put into the network.</summary>
    private static (double P, Complex Vt) Output(Level1Device[] dev, NetworkPoint net, double w, double[] h, Complex[] vg, Complex[] vd)
    {
        var vt = Complex.Zero;
        for (int k = 0; k < dev.Length; k++)
        {
            var yd = new Complex(dev[k].Goff, w * (dev[k].Cds + dev[k].Cgd));
            var inet = -yd * vd[k] - (h[k] - new Complex(0, w * dev[k].Cgd)) * vg[k];
            vt += net.T[k] * inet;
        }
        return (0.5 * (vt.Real * vt.Real + vt.Imaginary * vt.Imaginary) * net.LoadConductance, vt);
    }
}

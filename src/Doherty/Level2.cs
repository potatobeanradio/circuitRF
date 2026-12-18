using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>One point of an extraction sweep (§7.3): the fundamental phasors at the device's plane — gate and drain
/// voltage, the current into the gate and into the drain — and the DC drain current, as harmonic balance gives them.</summary>
public sealed record SweepPoint(Complex Vg, Complex Vd, Complex Ig, Complex Id, double Idc);

/// <summary>A drive sweep into one load, at one bias: the points in rising drive.</summary>
public sealed record LoadSweep(Complex Load, IReadOnlyList<SweepPoint> Points);

/// <summary>Level 2 of §7.2: a reduced device whose laws were taken from a nonlinear model. Its drain and gate currents,
/// with the gate voltage as phase reference, are I = G(|vg|, |vd|)·vg + Y·vd: the small-signal Y12 and Y22 at the bias
/// carry the linear feedback and the drain's own admittance, and the large-signal part G follows the gate swing AND the
/// drain swing, which is how the load enters (§8.8): the knee, and charges that are not linear, turn the current with the
/// swing the load makes. All per mm, at <see cref="Frequency"/>; at another frequency each admittance keeps its real part
/// and scales its imaginary part by f/f0, which is only a first guess away from f0.</summary>
public sealed record Level2Laws
{
    /// <summary>What it was extracted from: the model's file name, or "level 1" for a level-1 device written as laws.</summary>
    public required string Source { get; init; }
    /// <summary>"pins" (the access plane: load lines are extrinsic) or "generator" (the current-generator plane).</summary>
    public string Plane { get; init; } = "pins";
    public required double Frequency { get; init; }
    public required double Vdd { get; init; }
    /// <summary>Gate bias the sweeps were run at, V.</summary>
    public double GateBias { get; init; }
    /// <summary>The width the sweeps were run at, mm; every law below is per mm.</summary>
    public required double WidthMm { get; init; }
    /// <summary>The loads the sweeps were run into, Ω at <see cref="WidthMm"/>. With one load the laws do not move with
    /// the drain swing: they are right at that load only.</summary>
    public required Complex[] Loads { get; init; }
    /// <summary>Gate swing, V peak, rising.</summary>
    public required double[] Swing { get; init; }
    /// <summary>Drain swing, V peak, at each gate swing and load, rising along each row.</summary>
    public required double[][] DrainSwing { get; init; }
    /// <summary>Large-signal drain and gate admittances, S/mm, at each gate swing and load.</summary>
    public required Complex[][] G21 { get; init; }
    public required Complex[][] G11 { get; init; }
    /// <summary>DC drain current, A/mm, at each gate swing and load.</summary>
    public required double[][] Dc { get; init; }
    /// <summary>Small-signal feedback and drain admittances at the bias, S/mm.</summary>
    public required Complex Y12 { get; init; }
    public required Complex Y22 { get; init; }
    /// <summary>The same two with the gate held at its bias and the drain driven, against drain swing (V peak, rising):
    /// what an off peaking device presents while the main swings its drain (§7.3, off-state admittance). Empty when
    /// not extracted; then <see cref="Y12"/> and <see cref="Y22"/> hold at every swing.</summary>
    public double[] DrainDriven { get; init; } = [];
    public Complex[] Y12Driven { get; init; } = [];
    public Complex[] Y22Driven { get; init; } = [];
    /// <summary>Series resistance between the source network and the plane, Ω·mm (zero at the pins: G11 holds it).</summary>
    public double RinOhmMm { get; init; }
    /// <summary>The drain capacitance, F/mm, a shunt inductance resonated at the pins in every load bench, so that
    /// <see cref="Loads"/> are what the current generator saw (as in the design, whose first shunt inductance does the
    /// same). Zero: the loads were at the pins as given.</summary>
    public double AbsorbedF { get; init; }

    /// <summary>The load at the pins, Ω·mm, that presents <paramref name="z"/> Ω·mm to the generator at
    /// <paramref name="f"/>: <paramref name="z"/> in parallel with the inductance that resonates <see cref="AbsorbedF"/>
    /// at <see cref="Frequency"/>.</summary>
    public Complex AtPins(Complex z, double f)
    {
        if (AbsorbedF <= 0 || z == Complex.Zero) return z;
        double w = 2 * Math.PI * f, w0 = 2 * Math.PI * Frequency;
        return 1 / (1 / z + new Complex(0, -w0 * w0 * AbsorbedF / w));
    }

    private static Complex AtF(Complex v, double r) => new(v.Real, v.Imaginary * r);

    /// <summary>The four admittances per mm at gate swing <paramref name="swing"/>, drain swing <paramref name="vd"/> and
    /// frequency <paramref name="f"/>, interpolated linearly and held at the ends: Y11 = G11, Y21 = G21.</summary>
    public (Complex Y11, Complex Y12, Complex Y21, Complex Y22) At(double swing, double vd, double f)
    {
        var (i, w) = Locate(Swing, swing);
        int j = Math.Min(i + 1, Swing.Length - 1);
        // Past the largest drain swing the sweeps reached, the knee holds the drain: the large-signal current falls as
        // 1/|vd|, so a design cannot ask the laws for a swing the device never showed (D-6).
        Complex Row(Complex[][] t, int k)
        {
            var (c, u) = Locate(DrainSwing[k], vd);
            int c2 = Math.Min(c + 1, t[k].Length - 1);
            double top = DrainSwing[k][^1], hold = DrainSwing[k].Length > 1 && top > 0 && vd > top ? top / vd : 1;
            return (t[k][c] + u * (t[k][c2] - t[k][c])) * (ReferenceEquals(t, G21) ? hold : 1);
        }
        double r = f / Frequency;
        var g21 = Row(G21, i) + w * (Row(G21, j) - Row(G21, i));
        var g11 = Row(G11, i) + w * (Row(G11, j) - Row(G11, i));
        var (y12, y22) = Driven(vd);
        return (AtF(g11, r), AtF(y12, r), AtF(g21, r), AtF(y22, r));
    }

    /// <summary>Y12 and Y22 per mm at drain swing <paramref name="vd"/>, at <see cref="Frequency"/>.</summary>
    public (Complex Y12, Complex Y22) Driven(double vd)
    {
        if (DrainDriven.Length == 0) return (Y12, Y22);
        var (c, u) = Locate(DrainDriven, vd);
        int c2 = Math.Min(c + 1, DrainDriven.Length - 1);
        return (Y12Driven[c] + u * (Y12Driven[c2] - Y12Driven[c]), Y22Driven[c] + u * (Y22Driven[c2] - Y22Driven[c]));
    }

    /// <summary>DC drain current per mm at gate swing <paramref name="swing"/> and drain swing <paramref name="vd"/>.</summary>
    public double DcAt(double swing, double vd)
    {
        var (i, w) = Locate(Swing, swing);
        int j = Math.Min(i + 1, Swing.Length - 1);
        double Row(int k) { var (c, u) = Locate(DrainSwing[k], vd); int c2 = Math.Min(c + 1, Dc[k].Length - 1); return Dc[k][c] + u * (Dc[k][c2] - Dc[k][c]); }
        return Math.Max(0, Row(i) + w * (Row(j) - Row(i)));
    }

    private static (int I, double W) Locate(double[] x, double s)
    {
        if (x.Length == 1 || s <= x[0]) return (0, 0);
        if (s >= x[^1]) return (x.Length - 1, 0);
        int i = 0;
        while (i < x.Length - 2 && x[i + 1] < s) i++;
        return (i, x[i + 1] > x[i] ? (s - x[i]) / (x[i + 1] - x[i]) : 0);
    }

    /// <summary>The largest drain swing any sweep reached, driven or loaded: beyond it the laws are extrapolation.</summary>
    public double MaxDrainSwing => Math.Max(DrainSwing.SelectMany(c => c).DefaultIfEmpty(0).Max(), DrainDriven.DefaultIfEmpty(0).Max());

    /// <summary>The drain current per mm the laws give into load <paramref name="z"/> Ω·mm at gate swing
    /// <paramref name="swing"/>, with the gate voltage as phase reference: the drain swing it makes is found by repeating.</summary>
    public Complex CurrentInto(Complex z, double swing, double f)
    {
        // The drain swing t solves |z·i(t)| = t; i falls with t, so the difference changes sign once: bisect.
        Complex I(double t) { var y = At(swing, t, f); return y.Y21 * swing / (1 + z * y.Y22); }
        double lo = 0, hi = Math.Max(1, 4 * Vdd);
        if ((z * I(hi)).Magnitude >= hi) return I(hi);
        for (int it = 0; it < 60; it++)
        {
            double mid = 0.5 * (lo + hi);
            if ((z * I(mid)).Magnitude > mid) lo = mid; else hi = mid;
        }
        return I(0.5 * (lo + hi));
    }

    /// <summary>Input capacitance per mm at a gate swing and drain swing, and the small-signal feedback and drain
    /// capacitances, drain conductance and input resistance at the bias: Im G11/ω, −Im Y12/ω, Im(Y22 + Y12)/ω,
    /// Re(Y22 + Y12), Re(1/G11) + Rin.</summary>
    public (double Cin, double Cgd, double Cds, double Goff, double Rin) Effective(double swing, double vd = 0)
    {
        var y = At(swing, vd, Frequency);
        double w = 2 * Math.PI * Frequency;
        return (y.Y11.Imaginary / w, -Y12.Imaginary / w, (Y22 + Y12).Imaginary / w, (Y22 + Y12).Real,
            y.Y11.Magnitude > 0 ? (1 / y.Y11).Real + RinOhmMm : RinOhmMm);
    }

    /// <summary>A level-1 device written as laws, so the two levels run in one problem and lay over each other (D-1).
    /// Rin stays in series; the generator is the describing function, real, with −jωCgd beside it.</summary>
    public static Level2Laws FromLevel1(Level1Device d, double f)
    {
        const int n = 241;
        double top = Math.Max(30, 4 * Math.Abs(d.GateBias) + 10);
        double w = 2 * Math.PI * f, mm = d.WidthMm;
        var s = new double[n];
        var g21 = new Complex[n][]; var g11 = new Complex[n][]; var dc = new double[n][]; var vd = new double[n][];
        for (int i = 0; i < n; i++)
        {
            s[i] = top * i / (n - 1);
            vd[i] = [0];
            g11[i] = [new Complex(0, w * (d.Cgs + d.Cgd) / mm)];
            g21[i] = [new Complex(d.Describing(s[i]) / mm, -w * d.Cgd / mm)];
            dc[i] = [d.Current(s[i]).Dc / mm];
        }
        return new Level2Laws
        {
            Source = "level 1", Plane = "generator", Frequency = f, Vdd = d.Vdd, GateBias = d.GateBias, WidthMm = mm, Loads = [],
            Swing = s, DrainSwing = vd, G21 = g21, G11 = g11, Dc = dc,
            Y12 = new Complex(0, -w * d.Cgd / mm), Y22 = new Complex(d.Goff / mm, w * (d.Cds + d.Cgd) / mm),
            RinOhmMm = d.PerMm.RinOhmMm, AbsorbedF = (d.Cds + d.Cgd) / mm,
        };
    }
}

/// <summary>Level-2 extraction (§7.2, §7.3): from harmonic-balance drive sweeps into several loads, at one bias. The
/// small-signal Y12 and Y22 come from the lowest drive of two loads; at each gate swing, each load gives the large-signal
/// G21 and G11 at the drain swing that load made. One load is not enough (§8.8): its laws cannot move with the drain
/// swing, so they are right at that load only.</summary>
public static class Extraction
{
    /// <summary>Fits laws per mm to <paramref name="sweeps"/> (each a drive sweep into one load, at one bias), at
    /// frequency <paramref name="f"/> and width <paramref name="widthMm"/>. <paramref name="smallSignal"/> gives Y12 and
    /// Y22 per mm when the sweeps cannot (one load); otherwise they come from the sweeps' lowest drives.
    /// <paramref name="absorbedF"/> is the drain capacitance, F, the benches resonated (<see cref="Level2Laws.AbsorbedF"/>).</summary>
    public static Level2Laws Fit(IReadOnlyList<LoadSweep> sweeps, double f, double widthMm, double vdd, double gateBias,
        string source, string plane = "pins", (Complex Y12, Complex Y22)? smallSignal = null, IReadOnlyList<SweepPoint>? drainDriven = null,
        double absorbedF = 0)
    {
        if (sweeps.Count == 0 || sweeps.Any(s => s.Points.Count < 2)) throw new ArgumentException("Each load needs a sweep of two drives or more.");
        var norm = sweeps.Select(s => s.Points
            .Select(p => { var r = Complex.Conjugate(p.Vg) / Math.Max(p.Vg.Magnitude, 1e-30); return (A: p.Vg.Magnitude, Vd: p.Vd * r, Ig: p.Ig * r, Id: p.Id * r, Dc: p.Idc); })
            .OrderBy(p => p.A).ToArray()).ToArray();
        var (y12, y22) = smallSignal is { } ss ? (ss.Y12 * widthMm, ss.Y22 * widthMm)
            : sweeps.Count >= 2 ? Small(norm[0][0], norm[^1][0])
            : throw new ArgumentException("One load needs the small-signal Y12 and Y22 given.");
        // The drain-driven sweep: each point with the drain voltage as phase reference, Y = I/vd.
        var dd = (drainDriven ?? []).Where(p => p.Vd.Magnitude > 0).OrderBy(p => p.Vd.Magnitude)
            .Select(p => (V: p.Vd.Magnitude, Y12: p.Ig / p.Vd, Y22: p.Id / p.Vd)).ToArray();
        (Complex, Complex) Yd(double v)
        {
            if (dd.Length == 0) return (y12, y22);
            int c = 0;
            while (c < dd.Length - 2 && dd[c + 1].V < v) c++;
            int c2 = Math.Min(c + 1, dd.Length - 1);
            double u = dd[c2].V > dd[c].V ? Math.Clamp((v - dd[c].V) / (dd[c2].V - dd[c].V), 0, 1) : 0;
            return (dd[c].Y12 + u * (dd[c2].Y12 - dd[c].Y12), dd[c].Y22 + u * (dd[c2].Y22 - dd[c].Y22));
        }
        double lo = norm.Max(s => s[0].A), hi = norm.Min(s => s[^1].A);
        var grid = norm[0].Select(p => p.A).Where(a => a >= lo * (1 - 1e-9) && a <= hi * (1 + 1e-9)).ToArray();
        if (grid.Length < 2) throw new ArgumentException("The sweeps share fewer than two gate swings.");

        int n = grid.Length;
        var vd = new double[n][]; var g21 = new Complex[n][]; var g11 = new Complex[n][]; var dc = new double[n][];
        double k = 1 / widthMm;
        for (int i = 0; i < n; i++)
        {
            double a = grid[i];
            var row = norm.Select(s => Interp(s, a))
                .Select(p => { var (b12, b22) = Yd(p.Vd.Magnitude); return (Vd: p.Vd.Magnitude, G21: (p.Id - b22 * p.Vd) / a * k, G11: (p.Ig - b12 * p.Vd) / a * k, Dc: p.Dc * k); })
                .OrderBy(p => p.Vd).ToArray();
            vd[i] = [.. row.Select(p => p.Vd)];
            g21[i] = [.. row.Select(p => p.G21)];
            g11[i] = [.. row.Select(p => p.G11)];
            dc[i] = [.. row.Select(p => p.Dc)];
        }
        return new Level2Laws
        {
            Source = source, Plane = plane, Frequency = f, Vdd = vdd, GateBias = gateBias, WidthMm = widthMm,
            Loads = [.. sweeps.Select(s => s.Load)], Swing = grid, DrainSwing = vd, G21 = g21, G11 = g11, Dc = dc,
            Y12 = y12 * k, Y22 = y22 * k,
            DrainDriven = [.. dd.Select(p => p.V)], Y12Driven = [.. dd.Select(p => p.Y12 * k)], Y22Driven = [.. dd.Select(p => p.Y22 * k)],
            AbsorbedF = absorbedF * k,
        };
    }

    /// <summary>Y12 and Y22 from two small-signal points into different loads at the same gate drive.</summary>
    private static (Complex Y12, Complex Y22) Small((double A, Complex Vd, Complex Ig, Complex Id, double Dc) p, (double A, Complex Vd, Complex Ig, Complex Id, double Dc) q)
    {
        // i = y·a + Y·vd at two loads, each per unit gate voltage: Y = (i1/a1 − i2/a2) / (vd1/a1 − vd2/a2).
        var dv = p.Vd / p.A - q.Vd / q.A;
        if (dv.Magnitude < 1e-12) throw new ArgumentException("The two loads give the same drain voltage; Y22 cannot be separated.");
        return ((p.Ig / p.A - q.Ig / q.A) / dv, (p.Id / p.A - q.Id / q.A) / dv);
    }

    /// <summary>The device's Y12 and Y22 per mm from two small-signal points into different loads (the pinched-off
    /// device, for the off state; or the device at its bias).</summary>
    public static (Complex Y12, Complex Y22) SmallSignal(SweepPoint a, SweepPoint b, double widthMm)
    {
        (double, Complex, Complex, Complex, double) N(SweepPoint p) { var r = Complex.Conjugate(p.Vg) / Math.Max(p.Vg.Magnitude, 1e-30); return (p.Vg.Magnitude, p.Vd * r, p.Ig * r, p.Id * r, p.Idc); }
        var (y12, y22) = Small(N(a), N(b));
        return (y12 / widthMm, y22 / widthMm);
    }

    private static (double A, Complex Vd, Complex Ig, Complex Id, double Dc) Interp((double A, Complex Vd, Complex Ig, Complex Id, double Dc)[] s, double a)
    {
        int j = 0;
        while (j < s.Length - 2 && s[j + 1].A < a) j++;
        double w = s[j + 1].A > s[j].A ? Math.Clamp((a - s[j].A) / (s[j + 1].A - s[j].A), 0, 1) : 0;
        return (a, s[j].Vd + w * (s[j + 1].Vd - s[j].Vd), s[j].Ig + w * (s[j + 1].Ig - s[j].Ig),
            s[j].Id + w * (s[j + 1].Id - s[j].Id), s[j].Dc + w * (s[j + 1].Dc - s[j].Dc));
    }
}

/// <summary>A level-2 device: <see cref="Level2Laws"/> at a width, with its input path. The laws carry its knee, so the
/// level-1 swing limit (D-6) is not applied to it; <see cref="Knee"/> stays for the readouts that quote Vdd − knee.</summary>
public sealed record Level2Device : IDevice
{
    public required string Name { get; init; }
    public required double WidthMm { get; init; }
    public required Level2Laws Laws { get; init; }
    public required InputPath Input { get; init; }
    public double Knee { get; init; }
    public double PeakCurrent { get; init; }

    public int Level => 2;
    public double Vdd => Laws.Vdd;
    public double SwingLimit => Vdd - Knee;
    public double Rin => Laws.RinOhmMm / WidthMm;

    public (Complex Y11, Complex Y12, Complex Y21, Complex Y22) Y(double swing, double vd, double f)
    {
        var y = Laws.At(swing, vd, f);
        return (y.Y11 * WidthMm, y.Y12 * WidthMm, y.Y21 * WidthMm, y.Y22 * WidthMm);
    }

    public double Dc(double swing, double vd) => Laws.DcAt(swing, vd) * WidthMm;

    /// <summary>A level-1 device as a level-2 one: the same device, so both levels can be solved in one problem.</summary>
    public static Level2Device FromLevel1(Level1Device d, double f) => new()
    {
        Name = d.Name, WidthMm = d.WidthMm, Laws = Level2Laws.FromLevel1(d, f), Input = d.Input, Knee = d.Knee, PeakCurrent = d.PeakCurrent,
    };
}

/// <summary>The joint input and output solve (D-12) for devices given as two-ports at a gate swing. Unknowns are each
/// device's gate and drain voltage at its plane; each device's Y follows its own gate and drain swing, found by Newton
/// with a damped iteration behind it. No swing limit: the laws already fall with the drain swing.</summary>
internal static class Level2Evaluator
{
    public static void Solve(DohertyProblem p, Grid grid, SolveOptions o)
    {
        int n = p.Devices.Count;
        var dev = new Level2Device[n];
        for (int k = 0; k < n; k++)
            dev[k] = p.Devices[k] switch
            {
                Level2Device d => d,
                Level1Device d => Level2Device.FromLevel1(d, p.Centre),
                _ => throw new ArgumentException("A problem with a level-2 device needs every device at level 1 or 2."),
            };
        var zt = new Complex[n];
        var eth = new Complex[n];
        var e = new Complex[n];
        var s = new double[n];
        var t = new double[n];
        var lam = new double[n];
        var vg = new Complex[n];
        var vd = new Complex[n];
        var y = new (Complex Y11, Complex Y12, Complex Y21, Complex Y22)[n];
        for (int fi = 0; fi < grid.Nf; fi++)
        {
            double f = grid.Frequencies[fi], fn = f / p.Centre;
            var net = p.Network.At(f);
            for (int k = 0; k < n; k++)
            {
                var c = Element.Chain(dev[k].Input.Elements, f, p.Centre);
                double rs = dev[k].Input.SourceR;
                zt[k] = (c.B + rs * c.D) / (c.A + rs * c.C) + dev[k].Rin;
                eth[k] = 1 / (c.A + rs * c.C);
            }
            for (int xi = 0; xi < grid.Nx; xi++)
            {
                double x = grid.Drives[xi];
                for (int k = 0; k < n; k++)
                {
                    e[k] = x * dev[k].Input.EmfAt(f) * eth[k] * Complex.FromPolarCoordinates(1, -p.Drives[k].Lag(fn, x));
                    // Each drive starts from the one below it: the joint state is continuous in drive, and a cold start
                    // at full drive can settle on the wrong branch of the knee.
                    double up = xi > 0 && grid.Drives[xi - 1] > 0 ? x / grid.Drives[xi - 1] : 0;
                    if (up > 0 && vg[k].Magnitude > 0) { s[k] = vg[k].Magnitude * up; t[k] = vd[k].Magnitude * up; }
                    else { s[k] = e[k].Magnitude; t[k] = 0; }
                    lam[k] = 1;
                }
                // Level 2 carries its own knee (the laws fall with the drain swing), so the level-1 swing limit is not
                // applied: imposed on top of the laws it settled on a wrong branch above drive 0.9 (DOH-6).
                bool settled = Newton(dev, net, f, zt, e, s, t, lam, y, vg, vd)
                               || Iterate(dev, net, f, zt, e, s, t, lam, y, vg, vd, o);
                var (pout, vt) = Output(dev, net, y, lam, vg, vd);
                double unclipped = pout;
                var cur = new Complex[n];
                var pdc = new double[n];
                var zin = new Complex[n];
                for (int k = 0; k < n; k++)
                {
                    cur[k] = -(lam[k] * y[k].Y21 * vg[k] + y[k].Y22 * vd[k]);
                    pdc[k] = dev[k].Vdd * lam[k] * dev[k].Dc(vg[k].Magnitude, vd[k].Magnitude);
                    var ig = y[k].Y11 * vg[k] + y[k].Y12 * vd[k];
                    zin[k] = ig.Magnitude > 0 ? (vg[k] + dev[k].Rin * ig) / ig : Complex.Zero;
                }
                double pav = 0;
                for (int k = 0; k < n; k++) pav += x * x * dev[k].Input.AvailablePower;
                // A point the joint solve did not settle, or one whose drain swing runs past anything the extraction
                // showed the device, is not a result: it is left out (NaN) rather than drawn.
                for (int k = 0; k < n; k++) settled &= vd[k].Magnitude <= 1.1 * dev[k].Laws.MaxDrainSwing;
                if (!settled) { pout = double.NaN; unclipped = double.NaN; for (int k = 0; k < n; k++) pdc[k] = double.NaN; }
                grid.StoreJoint(fi, xi, cur, vd, vg, zin, pdc, vt, pout, unclipped, pav);
            }
        }
    }

    /// <summary>Newton on each device's gate and drain swing: the residual is the swing the linear solve gives at the
    /// swings assumed, less the swings assumed; the Jacobian by differences, each step halved until the residual falls.
    /// The laws are tables, so the residual is piecewise smooth and a step that crosses a kink can stall: false then, and
    /// the damped iteration takes over from where Newton left the swings.</summary>
    private static bool Newton(Level2Device[] dev, NetworkPoint net, double f, Complex[] zt, Complex[] e, double[] s, double[] t, double[] lam,
        (Complex Y11, Complex Y12, Complex Y21, Complex Y22)[] y, Complex[] vg, Complex[] vd)
    {
        int n = dev.Length, m = 2 * n;
        var x = new double[m];
        for (int k = 0; k < n; k++) { x[k] = s[k]; x[n + k] = t[k]; }
        double[] R(double[] u)
        {
            for (int k = 0; k < n; k++) y[k] = dev[k].Y(Math.Max(u[k], 0), Math.Max(u[n + k], 0), f);
            Linear(dev, net, zt, e, lam, y, vg, vd);
            var r = new double[m];
            for (int k = 0; k < n; k++) { r[k] = vg[k].Magnitude - u[k]; r[n + k] = (vd[k].Magnitude - u[n + k]) * 0.1; }
            return r;
        }
        static double Norm(double[] r) => r.Max(Math.Abs);
        var r0 = R(x);
        double scale = Math.Max(1, x.Take(n).DefaultIfEmpty(0).Max()), tol = 1e-10 * scale;
        bool ok = false;
        for (int it = 0; it < 60 && !ok; it++)
        {
            double nr = Norm(r0);
            if (nr <= tol) { ok = true; break; }
            var jac = new Complex[m, m];
            for (int c = 0; c < m; c++)
            {
                double h = 1e-6 * Math.Max(1, Math.Abs(x[c]));
                var xp = (double[])x.Clone(); xp[c] += h;
                var rp = R(xp);
                for (int r = 0; r < m; r++) jac[r, c] = (rp[r] - r0[r]) / h;
            }
            Complex[] dx;
            try { dx = new ComplexLu(jac).Solve([.. r0.Select(v => (Complex)(-v))]); }
            catch (InvalidOperationException) { break; }
            if (dx.Any(d => !double.IsFinite(d.Real))) break;
            double step = 1;
            double[] xn = x, rn = r0;
            for (; step >= 1.0 / 1024; step *= 0.5)
            {
                xn = [.. x.Select((v, i) => Math.Max(0, v + step * dx[i].Real))];
                rn = R(xn);
                if (Norm(rn) < (1 - 1e-4 * step) * nr) break;
            }
            if (step < 1.0 / 1024) break;
            x = xn; r0 = rn;
        }
        ok |= Norm(r0) <= tol;
        for (int k = 0; k < n; k++) { s[k] = x[k]; t[k] = x[n + k]; }
        for (int k = 0; k < n; k++) y[k] = dev[k].Y(s[k], t[k], f);
        Linear(dev, net, zt, e, lam, y, vg, vd);
        return ok;
    }

    private static bool Iterate(Level2Device[] dev, NetworkPoint net, double f, Complex[] zt, Complex[] e, double[] s, double[] t, double[] lam,
        (Complex Y11, Complex Y12, Complex Y21, Complex Y22)[] y, Complex[] vg, Complex[] vd, SolveOptions o)
    {
        int n = dev.Length;
        double beta = 0.5, last = double.MaxValue;
        bool settled = false;
        for (int it = 0; it < 4 * o.MaxIterations; it++)
        {
            for (int k = 0; k < n; k++) y[k] = dev[k].Y(s[k], t[k], f);
            Linear(dev, net, zt, e, lam, y, vg, vd);
            double moved = 0, scale = 0;
            for (int k = 0; k < n; k++)
            {
                double ns = (1 - beta) * s[k] + beta * vg[k].Magnitude, nt = (1 - beta) * t[k] + beta * vd[k].Magnitude;
                moved = Math.Max(moved, Math.Max(Math.Abs(ns - s[k]), Math.Abs(nt - t[k]) * 0.1)); scale = Math.Max(scale, ns);
                s[k] = ns; t[k] = nt;
            }
            if (moved <= 1e-10 * Math.Max(scale, 1e-30)) { settled = true; break; }
            // A drain law that falls steeply with the drain swing (the knee) makes the plain half step oscillate:
            // shorten the step whenever a step moved more than the one before it.
            if (moved > last) beta = Math.Max(0.02, 0.5 * beta);
            last = moved;
        }
        for (int k = 0; k < n; k++) y[k] = dev[k].Y(s[k], t[k], f);
        Linear(dev, net, zt, e, lam, y, vg, vd);
        return settled || last <= 1e-6 * Math.Max(1, s.Max());
    }

    /// <summary>Gate rows: vg + Zt·(Y11·vg + Y12·vd) = E. Drain rows: vd + Z·(λY21·vg + Y22·vd) = 0.</summary>
    private static void Linear(Level2Device[] dev, NetworkPoint net, Complex[] zt, Complex[] e, double[] lam,
        (Complex Y11, Complex Y12, Complex Y21, Complex Y22)[] y, Complex[] vg, Complex[] vd)
    {
        int n = dev.Length, m = 2 * n;
        var a = new Complex[m, m];
        var rhs = new Complex[m];
        for (int k = 0; k < n; k++)
        {
            a[k, k] = 1 + zt[k] * y[k].Y11;
            a[k, n + k] = zt[k] * y[k].Y12;
            rhs[k] = e[k];
            a[n + k, n + k] += 1;
            for (int j = 0; j < n; j++)
            {
                a[n + k, n + j] += net.Z[k, j] * y[j].Y22;
                a[n + k, j] += net.Z[k, j] * lam[j] * y[j].Y21;
            }
        }
        var u = new ComplexLu(a).Solve(rhs);
        for (int k = 0; k < n; k++) { vg[k] = u[k]; vd[k] = u[n + k]; }
    }

    private static (double P, Complex Vt) Output(Level2Device[] dev, NetworkPoint net,
        (Complex Y11, Complex Y12, Complex Y21, Complex Y22)[] y, double[] lam, Complex[] vg, Complex[] vd)
    {
        var vt = Complex.Zero;
        for (int k = 0; k < dev.Length; k++) vt += net.T[k] * -(lam[k] * y[k].Y21 * vg[k] + y[k].Y22 * vd[k]);
        return (0.5 * (vt.Real * vt.Real + vt.Imaginary * vt.Imaginary) * net.LoadConductance, vt);
    }
}

/// <summary>Level 2 in a design (D-1): the level-1 problem with each device replaced by its extracted laws at the same
/// width, so the two levels describe one design and can be laid over each other.</summary>
public static class Level2
{
    /// <summary>Each level-1 device of <paramref name="l1"/> becomes a level-2 device with <paramref name="laws"/>[k] at
    /// its width. Its input is matched at the centre to the laws' input at full drive into Ropt, and driven so it gives the level-1
    /// device's peak current into Ropt (<paramref name="roptOhmMm"/>) at full drive; the output's first shunt inductance
    /// absorbs the laws' own drain capacitance instead of level 1's Cds + Cgd. Returns the problem and, per device, the
    /// gate swing at full drive and whether the laws reach that current at all.</summary>
    public static (DohertyProblem Problem, double[] Swing, bool[] Reached) FromLevel1(DohertyProblem l1, IReadOnlyList<Level2Laws> laws, double roptOhmMm)
    {
        if (l1.Network is not StarNetwork star) throw new ArgumentException("Level 2 needs a network of element chains.");
        int n = l1.Devices.Count;
        double f0 = l1.Centre, w0 = 2 * Math.PI * f0;
        var devs = new IDevice[n];
        var paths = star.Paths.Select(p => p.ToList()).ToList();
        var swing = new double[n];
        var reached = new bool[n];
        for (int k = 0; k < n; k++)
        {
            var d = l1.Devices[k] as Level1Device ?? throw new ArgumentException("Level 2 replaces level-1 devices.");
            var law = laws[k];
            double mm = d.WidthMm, ropt = roptOhmMm;
            // The swing that gives the level-1 peak current into Ropt.
            double want = d.PeakCurrent / mm, lo = law.Swing[0], hi = law.Swing[^1];
            // Ropt placed at the pins, as DOH-6 gated it. Placing it at the generator (law.AtPins(ropt, f0), with the
            // generator current |vd|/Ropt) is the truer reading, but on the default design it moved the input match so
            // the joint solve found the peaking device on at back-off at the low band edge (DOH-6b): left as an open item.
            var zp = ropt;
            reached[k] = law.CurrentInto(zp, hi, f0).Magnitude >= want;
            if (reached[k])
                for (int it = 0; it < 60; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (law.CurrentInto(zp, mid, f0).Magnitude < want) lo = mid; else hi = mid;
                }
            swing[k] = reached[k] ? 0.5 * (lo + hi) : law.Swing[^1];
            // The input is matched where the device works hardest: at that swing, into Ropt, with the feedback the drain
            // swing brings through Y12 (§8.8: a match made without it is detuned under drive).
            var id = law.CurrentInto(zp, swing[k], f0);
            var vd = -zp * id;
            var y = law.At(swing[k], vd.Magnitude, f0);
            var ig = y.Y11 * swing[k] + y.Y12 * vd;
            var zin = (ig.Magnitude > 0 ? swing[k] / ig / mm : 1 / (y.Y11 * mm)) + law.RinOhmMm / mm;
            double r = Math.Max(zin.Real, 1e-6), x = -zin.Imaginary;
            var match = x >= 0 ? Element.SeriesBranch(l: x / w0) : Element.SeriesBranch(c: 1 / (w0 * -x));
            devs[k] = new Level2Device
            {
                Name = d.Name, WidthMm = mm, Laws = law, Knee = d.Knee, PeakCurrent = d.PeakCurrent,
                Input = new InputPath { SourceR = r, Emf = 2 * swing[k] * r / zin.Magnitude, Elements = [match] },
            };
            double c = law.Y22.Imaginary / w0 * mm;
            if (paths[k].Count > 0 && paths[k][0].Kind == ElementKind.Shunt && paths[k][0].L > 0)
            {
                if (c > 0) paths[k][0] = Element.ShuntBranch(l: 1 / (w0 * w0 * c)); else paths[k].RemoveAt(0);
            }
        }
        var net = new StarNetwork([.. paths.Select(p => (IReadOnlyList<Element>)p)], star.LoadChain, star.Termination, star.Centre);
        return (l1 with { Devices = devs, Network = net }, swing, reached);
    }
}

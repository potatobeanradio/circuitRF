using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>An architecture: its devices, the drive law of each, and the network at each frequency (§11.1). Nothing
/// here knows how many devices a Doherty has; a family function (<see cref="TwoWay"/>) writes the description.</summary>
public sealed record DohertyProblem
{
    public string Name { get; init; } = "";
    /// <summary>Centre frequency, Hz. Line lengths and phase laws are referred to it.</summary>
    public required double Centre { get; init; }
    public required IReadOnlyList<IDevice> Devices { get; init; }
    public required IReadOnlyList<DriveLaw> Drives { get; init; }
    public required INetwork Network { get; init; }
    /// <summary>The specified peak output power, W. Back-off is measured from it (D-4), and gain is referred to it.</summary>
    public required double SpecifiedPeak { get; init; }
    /// <summary>The output back-off the design targets, dB.</summary>
    public double OboDb { get; init; } = 8;
    /// <summary>The drive's source as the gates see it, at frequency f: its reflection matrix at the devices' source planes,
    /// each port referred to its device's <see cref="InputPath.SourceR"/>, coupling included (a splitter's outputs, §8.1).
    /// The gates' reflections then load it and move both drives. Null is each device driven by its own matched source.</summary>
    public Func<double, Complex[,]>? SourceReflection { get; init; }
}

/// <summary>Settings of one solve.</summary>
public sealed record SolveOptions
{
    /// <summary>Apply the swing limit (D-6). Off only to show what an unlimited calculation would claim.</summary>
    public bool SwingLimit { get; init; } = true;
    public int MaxIterations { get; init; } = 400;
    public double Tolerance { get; init; } = 1e-12;
}

/// <summary>The instant evaluator (§11.1): one small linear solve per frequency and drive, then the swing limit.</summary>
public static class Evaluator
{
    public static double[] Linspace(double start, double stop, int count)
    {
        var v = new double[count];
        for (int i = 0; i < count; i++) v[i] = count == 1 ? start : start + (stop - start) * i / (count - 1);
        return v;
    }

    public static Grid Solve(DohertyProblem problem, IReadOnlyList<double> frequencies, IReadOnlyList<double> drives, SolveOptions? options = null)
    {
        options ??= new SolveOptions();
        int nd = problem.Devices.Count;
        if (problem.Drives.Count != nd) throw new ArgumentException("One drive law per device is needed.");
        if (problem.Network.Ports != nd) throw new ArgumentException("The network needs one port per device.");

        var grid = new Grid(problem, [.. frequencies], [.. drives]);
        if (problem.Devices.Any(d => d.Level >= 2))
        {
            Level2Evaluator.Solve(problem, grid, options);
            return grid;
        }
        if (problem.Devices.Any(d => d.Level >= 1))
        {
            JointEvaluator.Solve(problem, grid, options);
            return grid;
        }
        var want = new double[nd];
        var dcr = new double[nd];
        var rot = new Complex[nd];
        var amp = new double[nd];
        var lim = new double[nd];
        for (int k = 0; k < nd; k++) lim[k] = problem.Devices[k].SwingLimit;

        for (int fi = 0; fi < grid.Nf; fi++)
        {
            double f = grid.Frequencies[fi], fn = f / problem.Centre;
            var net = problem.Network.At(f);
            for (int xi = 0; xi < grid.Nx; xi++)
            {
                double x = grid.Drives[xi];
                for (int k = 0; k < nd; k++)
                {
                    var (fraction, ratio) = problem.Drives[k].Amplitude(x);
                    want[k] = problem.Devices[k].PeakCurrent * fraction;
                    dcr[k] = ratio;
                    rot[k] = Complex.FromPolarCoordinates(1, -problem.Drives[k].Lag(fn, x));
                    amp[k] = want[k];
                }
                double unclipped = OutputPower(net, amp, rot);
                if (options.SwingLimit && OverLimit(net, amp, rot, lim))
                    Limit(net, want, rot, lim, amp, options);
                grid.Store(fi, xi, net, amp, rot, dcr, unclipped);
            }
        }
        return grid;
    }

    private static Complex Voltage(NetworkPoint net, int k, double[] a, Complex[] rot)
    {
        var v = Complex.Zero;
        for (int j = 0; j < a.Length; j++) v += net.Z[k, j] * (a[j] * rot[j]);
        return v;
    }

    internal static double OutputPower(NetworkPoint net, double[] a, Complex[] rot)
    {
        var vt = Complex.Zero;
        for (int j = 0; j < a.Length; j++) vt += net.T[j] * (a[j] * rot[j]);
        return 0.5 * (vt.Real * vt.Real + vt.Imaginary * vt.Imaginary) * net.LoadConductance;
    }

    private static bool OverLimit(NetworkPoint net, double[] a, Complex[] rot, double[] lim)
    {
        for (int k = 0; k < a.Length; k++)
            if (Voltage(net, k, a, rot).Magnitude > lim[k] * (1 + 1e-12)) return true;
        return false;
    }

    /// <summary>D-6: each current is reduced, in turn, to the largest value at or below what the drive asks for that keeps
    /// its own drain within its limit given the others, damped by half, until nothing moves.</summary>
    private static void Limit(NetworkPoint net, double[] want, Complex[] rot, double[] lim, double[] a, SolveOptions o)
    {
        int n = a.Length;
        for (int it = 0; it < o.MaxIterations; it++)
        {
            double moved = 0, scale = 0;
            for (int k = 0; k < n; k++)
            {
                var other = Complex.Zero;
                for (int j = 0; j < n; j++) if (j != k) other += net.Z[k, j] * (a[j] * rot[j]);
                var zk = net.Z[k, k] * rot[k];
                double qa = zk.Real * zk.Real + zk.Imaginary * zk.Imaginary;
                double qb = (zk * Complex.Conjugate(other)).Real;
                double qc = other.Real * other.Real + other.Imaginary * other.Imaginary - lim[k] * lim[k];
                double disc = qb * qb - qa * qc;
                double root = disc > 0 && qa > 1e-300 ? (-qb + Math.Sqrt(disc)) / qa : 0;
                double target = Math.Max(0, Math.Min(want[k], Math.Max(root, 0)));
                double next = 0.5 * a[k] + 0.5 * target;
                moved = Math.Max(moved, Math.Abs(next - a[k]));
                scale = Math.Max(scale, Math.Abs(next));
                a[k] = next;
            }
            if (moved <= o.Tolerance * Math.Max(scale, 1e-30)) break;
        }
    }
}

/// <summary>What the evaluator returns: every quantity over a frequency × drive grid. Index (fi, xi) is point
/// fi·Nx + xi; per-device arrays add · Nd + k.</summary>
public sealed class Grid
{
    internal Grid(DohertyProblem problem, double[] frequencies, double[] drives)
    {
        Problem = problem;
        Frequencies = frequencies;
        Drives = drives;
        Nf = frequencies.Length;
        Nx = drives.Length;
        Nd = problem.Devices.Count;
        int np = Nf * Nx;
        Pout = new double[np];
        Pdc = new double[np];
        ClipLoss = new double[np];
        LoadVoltage = new Complex[np];
        Current = new Complex[np * Nd];
        Voltage = new Complex[np * Nd];
        DevicePdc = new double[np * Nd];
        GateVoltage = new Complex[np * Nd];
        InputImpedance = new Complex[np * Nd];
        AvailableInput = new double[np];
    }

    public DohertyProblem Problem { get; }
    public double[] Frequencies { get; }
    public double[] Drives { get; }
    public int Nf { get; }
    public int Nx { get; }
    public int Nd { get; }

    /// <summary>Output power into the termination, W.</summary>
    public double[] Pout { get; }
    /// <summary>Total DC power, W.</summary>
    public double[] Pdc { get; }
    /// <summary>Output power the swing limit took away: what the unlimited currents would have delivered, less what was, W.</summary>
    public double[] ClipLoss { get; }
    /// <summary>Voltage across the termination; its angle is the transfer phase.</summary>
    public Complex[] LoadVoltage { get; }
    /// <summary>Fundamental current of each generator, after the swing limit.</summary>
    public Complex[] Current { get; }
    /// <summary>Fundamental voltage at each generator.</summary>
    public Complex[] Voltage { get; }
    public double[] DevicePdc { get; }
    /// <summary>Level 1 and up: the intrinsic gate voltage of each device; zero for ideal devices.</summary>
    public Complex[] GateVoltage { get; }
    /// <summary>Level 1 and up: the impedance looking into each gate pin, Rin included, at this drive (§8.8 item 3).</summary>
    public Complex[] InputImpedance { get; }
    /// <summary>Level 1 and up: the power the sources make available, W; zero for ideal devices.</summary>
    public double[] AvailableInput { get; }

    /// <summary>Output power over available input power, dB; level 1 and up only.</summary>
    public double TransducerGainDb(int fi, int xi)
    {
        int i = Index(fi, xi);
        return AvailableInput[i] > 0 && Pout[i] > 0 ? 10 * Math.Log10(Pout[i] / AvailableInput[i]) : double.NegativeInfinity;
    }

    public int Index(int fi, int xi) => fi * Nx + xi;

    /// <summary>A circuit's own answers (HB of the placed design) as a grid, so they are read by exactly the rules the
    /// evaluator's are — efficiency at a power, average efficiency, AM-AM and AM-PM — and the two can be laid over each
    /// other (D-1). Arrays are frequency-major; what the circuit does not report stays zero.</summary>
    public static Grid FromRuns(DohertyProblem problem, double[] frequencies, double[] drives, double[] pout, double[] pdc, Complex[] loadVoltage)
    {
        var g = new Grid(problem, frequencies, drives);
        int np = frequencies.Length * drives.Length;
        if (pout.Length != np || pdc.Length != np || loadVoltage.Length != np) throw new ArgumentException("One value per frequency and drive.");
        Array.Copy(pout, g.Pout, np); Array.Copy(pdc, g.Pdc, np); Array.Copy(loadVoltage, g.LoadVoltage, np);
        return g;
    }

    public double Efficiency(int fi, int xi) { int i = Index(fi, xi); return Pdc[i] > 0 ? Pout[i] / Pdc[i] : 0; }

    /// <summary>Gain relative to the gain that would give the specified peak at full drive, dB.</summary>
    public double GainDb(int fi, int xi)
    {
        double x = Drives[xi], p = Pout[Index(fi, xi)];
        return x > 0 && p > 0 ? 10 * Math.Log10(p / (Problem.SpecifiedPeak * x * x)) : double.NegativeInfinity;
    }

    public double PhaseDeg(int fi, int xi) => LoadVoltage[Index(fi, xi)].Phase * 180 / Math.PI;

    /// <summary>The load the generator sees: its voltage over its current.</summary>
    public Complex LoadAt(int fi, int xi, int k)
    {
        int i = Index(fi, xi) * Nd + k;
        return Current[i].Magnitude > 0 ? Voltage[i] / Current[i] : Complex.Zero;
    }

    /// <summary>Drain swing over its limit (1 at the limit).</summary>
    public double SwingRatio(int fi, int xi, int k) => Voltage[Index(fi, xi) * Nd + k].Magnitude / Problem.Devices[k].SwingLimit;

    /// <summary>Fundamental current over the device's peak current.</summary>
    public double CurrentRatio(int fi, int xi, int k) => Current[Index(fi, xi) * Nd + k].Magnitude / Problem.Devices[k].PeakCurrent;

    public double PeakPower(int fi)
    {
        double m = 0;
        for (int xi = 0; xi < Nx; xi++) m = Math.Max(m, Pout[Index(fi, xi)]);
        return m;
    }

    /// <summary>Efficiency where the output first reaches <paramref name="power"/>, interpolated along the drive; not
    /// reached gives efficiency 0 and <c>Reached</c> false.</summary>
    public (double Efficiency, bool Reached) EfficiencyAtPower(int fi, double power)
    {
        var (m, b) = Envelope(fi, withOrigin: false);
        if (m[^1] < power) return (0, false);
        double pdc = Interp(power, m, b);
        return (pdc > 0 ? power / pdc : 0, true);
    }

    /// <summary>Efficiency at drive <paramref name="x"/>, interpolated on the grid's drives.</summary>
    public double EfficiencyAtDrive(int fi, double x)
    {
        var xs = Drives;
        var po = new double[Nx];
        var pd = new double[Nx];
        for (int xi = 0; xi < Nx; xi++) { po[xi] = Pout[Index(fi, xi)]; pd[xi] = Pdc[Index(fi, xi)]; }
        double p = Interp(x, xs, po), d = Interp(x, xs, pd);
        return d > 0 ? p / d : 0;
    }

    /// <summary>Average efficiency for a signal of mean power <paramref name="averagePower"/> with the distribution
    /// <paramref name="signal"/>. Instantaneous power above the amplifier's peak is clipped to it, and the power then
    /// delivered on average is returned beside the efficiency.</summary>
    public (double Efficiency, double Delivered) AverageEfficiency(int fi, double averagePower, SignalDistribution signal)
    {
        var (m, b) = Envelope(fi, withOrigin: true);
        double top = m[^1], delivered = 0, dc = 0;
        for (int i = 0; i < signal.Ratio.Length; i++)
        {
            double p = Math.Min(signal.Ratio[i] * averagePower, top);
            delivered += signal.Weight[i] * p;
            dc += signal.Weight[i] * Interp(p, m, b);
        }
        return (dc > 0 ? delivered / dc : 0, delivered);
    }

    /// <summary>Output power made monotone in drive (its running maximum, kept strictly rising by a negligible ramp so
    /// it can be inverted) and the DC power beside it.</summary>
    private (double[] P, double[] Dc) Envelope(int fi, bool withOrigin)
    {
        int o = withOrigin ? 1 : 0;
        var m = new double[Nx + o];
        var b = new double[Nx + o];
        double run = 0, ramp = 1e-12 * Math.Max(PeakPower(fi), 1e-30);
        for (int xi = 0; xi < Nx; xi++)
        {
            int i = Index(fi, xi);
            run = Math.Max(run, Pout[i]);
            m[xi + o] = run;
            b[xi + o] = Pdc[i];
        }
        for (int i = 0; i < m.Length; i++) m[i] += i * ramp;
        return (m, b);
    }

    internal static double Interp(double x, double[] xs, double[] ys)
    {
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        int j = Array.BinarySearch(xs, x);
        if (j >= 0) return ys[j];
        j = ~j;
        double w = (x - xs[j - 1]) / (xs[j] - xs[j - 1]);
        return ys[j - 1] + w * (ys[j] - ys[j - 1]);
    }

    internal void StoreJoint(int fi, int xi, Complex[] current, Complex[] drain, Complex[] gate, Complex[] zin, double[] pdc,
        Complex vt, double pout, double unclipped, double available)
    {
        int i = Index(fi, xi);
        double total = 0;
        for (int k = 0; k < Nd; k++)
        {
            Current[i * Nd + k] = current[k];
            Voltage[i * Nd + k] = drain[k];
            GateVoltage[i * Nd + k] = gate[k];
            InputImpedance[i * Nd + k] = zin[k];
            DevicePdc[i * Nd + k] = pdc[k];
            total += pdc[k];
        }
        LoadVoltage[i] = vt;
        Pout[i] = pout;
        Pdc[i] = total;
        ClipLoss[i] = Math.Max(0, unclipped - pout);
        AvailableInput[i] = available;
    }

    internal void Store(int fi, int xi, NetworkPoint net, double[] a, Complex[] rot, double[] dcr, double unclipped)
    {
        int i = Index(fi, xi);
        var vt = Complex.Zero;
        double pdc = 0;
        for (int k = 0; k < Nd; k++)
        {
            var cur = a[k] * rot[k];
            var v = Complex.Zero;
            for (int j = 0; j < Nd; j++) v += net.Z[k, j] * (a[j] * rot[j]);
            Current[i * Nd + k] = cur;
            Voltage[i * Nd + k] = v;
            vt += net.T[k] * cur;
            double d = Problem.Devices[k].Vdd * a[k] * dcr[k];
            DevicePdc[i * Nd + k] = d;
            pdc += d;
        }
        LoadVoltage[i] = vt;
        Pout[i] = 0.5 * (vt.Real * vt.Real + vt.Imaginary * vt.Imaginary) * net.LoadConductance;
        Pdc[i] = pdc;
        ClipLoss[i] = Math.Max(0, unclipped - Pout[i]);
    }
}

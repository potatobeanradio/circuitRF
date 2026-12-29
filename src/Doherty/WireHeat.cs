using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>The currents one wire array carries (§8.9): at average power with the signal (DC and RF, each as the root mean
/// square of its value over the signal, since heat goes as the square), and in a CW test at full peak. RF is a peak
/// amplitude for the whole array, A.</summary>
public sealed record ArrayCurrent(string Array, double Frequency, double AverageDc, double AverageRf, double PeakDc, double PeakRf);

/// <summary>The geometry of one wire array, for the temperature host call (X9): count, diameter and length, metal and
/// the temperatures at its ends.</summary>
public sealed record WireArray(string Name, int Count, double Diameter, double Length, string Material = "Gold", double StartC = 150, double EndC = 110);

/// <summary>Currents in the wire arrays of a phase-4 design, from the evaluator's grid: the shunt wires carry the drain
/// voltage over their branch, the series wires the generator current less what Cds and the shunt wires take, plus the DC.</summary>
public static class WireHeat
{
    /// <summary>Series and shunt wire currents of each path, at the frequency of the grid where each is largest.</summary>
    public static IReadOnlyList<ArrayCurrent> Currents(OutputDesign d, Grid g, SignalDistribution signal, double averagePower)
    {
        var list = new List<ArrayCurrent>();
        var paths = new[] { d.Main, d.Peaking };
        for (int k = 0; k < 2; k++)
        {
            var p = paths[k];
            ArrayCurrent? series = null, shunt = null;
            bool joined = d.Joined && k == 1;
            for (int fi = 0; fi < g.Nf; fi++)
            {
                double f = g.Frequencies[fi], w = 2 * Math.PI * f;
                var ish = new double[g.Nx]; var iser = new double[g.Nx]; var idc = new double[g.Nx];
                for (int xi = 0; xi < g.Nx; xi++)
                {
                    int i = g.Index(fi, xi) * g.Nd + k;
                    var v = g.Voltage[i];
                    var sh = p.HasShunt ? v / p.ShuntBranchZ(f) : Complex.Zero;
                    ish[xi] = sh.Magnitude;
                    iser[xi] = (g.Current[i] - v * new Complex(0, w * p.Cds) - sh).Magnitude;
                    idc[xi] = g.DevicePdc[i] / d.Vdd;
                    // joined inside the package, the peaking's wires to the lead carry both devices, and no direct current: the shunt wires bring that
                    if (d.Joined && k == 1) (iser[xi], idc[xi]) = ((v / d.NodeLoad(f)).Magnitude, (g.DevicePdc[i] + g.DevicePdc[i - 1]) / d.Vdd);
                }
                var (avgSer, pkSer) = OverSignal(g, fi, iser, signal, averagePower);
                var (avgSh, pkSh) = OverSignal(g, fi, ish, signal, averagePower);
                var (avgDc, pkDc) = OverSignal(g, fi, idc, signal, averagePower);
                if (series is null || avgSer > series.AverageRf) series = new($"{p.Name} series", f, joined ? 0 : avgDc, avgSer, joined ? 0 : pkDc, pkSer);
                if (p.HasShunt && (shunt is null || avgSh > shunt.AverageRf)) shunt = new($"{p.Name} shunt", f, joined ? avgDc : 0, avgSh, joined ? pkDc : 0, pkSh);
            }
            if (series is not null) list.Add(series);
            if (shunt is not null) list.Add(shunt);
        }
        return list;
    }

    /// <summary>The root mean square over the signal of a quantity tabulated against drive, and its value at full peak.</summary>
    public static (double Average, double Peak) OverSignal(Grid g, int fi, double[] q, SignalDistribution signal, double averagePower)
    {
        int n = g.Nx, top = 0;
        var env = new double[n + 1];
        var val = new double[n + 1];
        double m = 0;
        for (int xi = 0; xi < n; xi++)
        {
            double po = g.Pout[g.Index(fi, xi)];
            if (po > m) { m = po; top = xi; }
            env[xi + 1] = m + (xi + 1) * 1e-9;
            val[xi + 1] = q[xi];
        }
        double sum = 0, wsum = 0;
        for (int i = 0; i < signal.Ratio.Length; i++)
        {
            double p = Math.Min(signal.Ratio[i] * averagePower, m);
            double v = Interp(p, env, val);
            sum += signal.Weight[i] * v * v;
            wsum += signal.Weight[i];
        }
        return (Math.Sqrt(sum / Math.Max(wsum, 1e-300)), q[top]);
    }

    private static double Interp(double x, double[] xs, double[] ys)
    {
        if (x <= xs[0]) return ys[0];
        for (int i = 1; i < xs.Length; i++)
            if (x <= xs[i]) { double t = (x - xs[i - 1]) / (xs[i] - xs[i - 1]); return ys[i - 1] + t * (ys[i] - ys[i - 1]); }
        return ys[^1];
    }

    /// <summary>The cure the scoreboard offers for an array over its limit.</summary>
    public static string Cure(WireArray a, bool shunt) => shunt
        ? $"{a.Name}: more wires, or thicker; at average power they carry most of their peak current."
        : $"{a.Name}: more or thicker wires, or shorter.";
}

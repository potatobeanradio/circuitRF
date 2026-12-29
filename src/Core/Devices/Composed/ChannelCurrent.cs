namespace CircuitRF.Core.Devices.Composed;

/// <summary>
/// What a composed FET's channel conducts along a known waveform of its intrinsic voltages: conduction only, no charge current, so it is
/// the current a loadline is drawn with. The core's slow states (traps, dispersion) are held where the waveform holds them, the
/// value at which each one's own current averages to zero over the period, and IV curves at the same held states lie under the loadline.
/// </summary>
public static class ChannelCurrent
{
    /// <summary>The internal states over one period of <paramref name="vgs"/>, <paramref name="vds"/> (evenly spaced samples), in the order
    /// the core has them. A transit delay's node is left at zero: the current is the one before the delay.</summary>
    public static double[] Hold(ComposedCoreModel core, IReadOnlyList<double> vgs, IReadOnlyList<double> vds)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentOutOfRangeException.ThrowIfZero(vgs.Count);
        ArgumentOutOfRangeException.ThrowIfNotEqual(vds.Count, vgs.Count);
        var held = new double[core.InternalStateNodeCount];
        int slow = core.Loaded.Program.TransitTime != 0 && core.StateName(held.Length - 1) == "w" ? held.Length - 1 : held.Length;
        for (int j = 0; j < slow; j++)
        {
            // a state's own current rises with it, so its average has one zero
            double Mean(double at)
            {
                held[j] = at;
                double sum = 0;
                for (int s = 0; s < vgs.Count; s++) sum += Evaluate(core, held, vgs[s], vds[s])[2 + j];
                return sum / vgs.Count;
            }
            double low = -1, high = 1;
            while (Mean(low) > 0 && low > -1e6) low *= 2;
            while (Mean(high) < 0 && high < 1e6) high *= 2;
            for (int n = 0; n < 60 && high - low > 1e-9 * Math.Max(1, Math.Abs(high)); n++)
            {
                double mid = (low + high) / 2;
                if (Mean(mid) < 0) low = mid; else high = mid;
            }
            held[j] = (low + high) / 2;
        }
        return held;
    }

    /// <summary>The drain's conduction current, A, with the states held.</summary>
    public static double Drain(ComposedCoreModel core, IReadOnlyList<double> held, double vgs, double vds) => Evaluate(core, held, vgs, vds)[1];

    /// <summary>The core's capacitances, F, as the fundamental meets them with the states held: each is the charge it moves at the fundamental over the
    /// voltage that moves it. At a large swing that is not the average over the period, by a quarter for a drain near full power.</summary>
    public static (double Gs, double Gd, double Ds) Capacitance(ComposedCoreModel core, IReadOnlyList<double> held, IReadOnlyList<double> vgs, IReadOnlyList<double> vds)
    {
        ArgumentNullException.ThrowIfNull(core);
        double gd = 0;
        System.Numerics.Complex qg = 0, qd = 0, vg = 0, vd = 0;
        for (int s = 0; s < vgs.Count; s++)
        {
            var r = core.Evaluate(new PortVoltages(At(core, held, vgs[s], vds[s])));
            var turn = System.Numerics.Complex.FromPolarCoordinates(2.0 / vgs.Count, -2 * Math.PI * s / vgs.Count);
            gd -= r.Dc[0, 1] / vgs.Count;
            qg += r.Q[0] * turn; qd += r.Q[1] * turn; vg += vgs[s] * turn; vd += vds[s] * turn;
        }
        return (((qg - gd * (vg - vd)) / vg).Real, gd, ((qd - gd * (vd - vg)) / vd).Real);
    }

    private static IReadOnlyList<double> Evaluate(ComposedCoreModel core, IReadOnlyList<double> held, double vgs, double vds)
        => core.Evaluate(new PortVoltages(At(core, held, vgs, vds))).I;

    private static double[] At(ComposedCoreModel core, IReadOnlyList<double> held, double vgs, double vds)
    {
        var v = new double[core.PortCount];
        v[0] = vgs;
        v[1] = vds;
        for (int k = 0; k < held.Count; k++) v[2 + k] = held[k];
        return v;
    }
}

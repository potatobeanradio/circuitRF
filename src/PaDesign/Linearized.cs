namespace CircuitRF.PaDesign;

/// <summary>The linearity a product is bought on: ACLR no worse than <see cref="AclrDbc"/> and EVM no worse than
/// <see cref="EvmPercent"/>, after linearization (§5, §9.3).</summary>
public sealed record LinearityLimits(double AclrDbc = -45, double EvmPercent = 3.5);

/// <summary>One frequency of §9.3's L2: the signal driven through the CW AM-AM and AM-PM with a perfect memoryless inverse,
/// clipped at the amplifier's peak (P3dB). AM-PM and gain compression are then taken out entirely, so what is left is the
/// clipping, and its ACLR and EVM are the clipping table's (§5.1).</summary>
/// <param name="Average">The average output power asked for, W.</param>
/// <param name="ClipDb">The signal's peak over the amplifier's actual peak, dB; zero or less is no clipping.</param>
/// <param name="Beyond">The clip is past the clipping table's last row, and its ACLR and EVM are extended from it.</param>
/// <param name="ShortfallDb">How far the clip passes what the limits allow, dB; zero when met.</param>
/// <param name="Efficiency">Average efficiency at <paramref name="Average"/>, the clipped peaks delivered at the peak.</param>
/// <param name="Delivered">The average power delivered at <paramref name="Average"/>, W, after clipping.</param>
/// <param name="AllowanceDb">How far the peak may pass P3dB under the limits (the clipping table's allowance).</param>
/// <param name="MaxAverage">The highest average output power that meets the limits, W: the actual peak plus the
/// allowance, over the signal's PAPR.</param>
/// <param name="EfficiencyAtMax">Average efficiency at <paramref name="MaxAverage"/>.</param>
/// <param name="AtP3dB">The highest average with the peak held at P3dB (the allowance unused), and its efficiency: what is
/// left if the linearizer leaves behind the whole allowance (§15 q6's assumed answer).</param>
public sealed record L2Point(
    double Frequency, double PeakPower, double Average, double ClipDb, double AclrDbc, double EvmPercent, bool Beyond, bool Met,
    double ShortfallDb, double Efficiency, double Delivered, double AllowanceDb, double MaxAverage, double EfficiencyAtMax,
    double DeliveredAtMax, (double Average, double Efficiency) AtP3dB);

/// <summary>§9.3's first two steps of linearized efficiency, from the CW curves of a grid (the evaluator's, or a circuit's
/// own read back as a grid): L1 averages the CW curve over the signal's power distribution and sees nothing of linearity;
/// L2 adds the clipping at the amplifier's peak and judges it against the limits. L3 and L4 are envelope runs in circuitRF.</summary>
public static class Linearized
{
    /// <summary>The signal's PAPR, dB: its largest power over its mean.</summary>
    public static double PaprDb(SignalDistribution s) => 10 * Math.Log10(s.Ratio.Max());

    /// <summary>L1 at each frequency: average efficiency for the signal at <paramref name="average"/> W.</summary>
    public static double[] L1(Grid g, SignalDistribution signal, double average)
        => [.. Enumerable.Range(0, g.Nf).Select(fi => g.AverageEfficiency(fi, average, signal).Efficiency)];

    /// <summary>L2 at each frequency for the average <paramref name="average"/> W; <c>null</c> is §9.2's second view, each
    /// frequency at its own actual peak less the PAPR (no clipping, by construction).</summary>
    public static L2Point[] L2(Grid g, SignalDistribution signal, double? average, LinearityLimits limits)
    {
        double papr = PaprDb(signal), crest = signal.Ratio.Max();
        double allow = PeakAllowance.Compute(papr, limits.AclrDbc, limits.EvmPercent).Db;
        var o = new L2Point[g.Nf];
        for (int fi = 0; fi < g.Nf; fi++)
        {
            double pk = g.PeakPower(fi), avg = average ?? pk / crest;
            double clip = 10 * Math.Log10(avg * crest / pk);
            var (evm, aclr, beyond) = PeakAllowance.Quality(clip, papr);
            bool met = aclr <= limits.AclrDbc && evm <= limits.EvmPercent;
            var (eff, del) = g.AverageEfficiency(fi, avg, signal);
            double max = pk * Math.Pow(10, allow / 10) / crest;
            var (effMax, delMax) = g.AverageEfficiency(fi, max, signal);
            double p3 = pk / crest;
            o[fi] = new L2Point(g.Frequencies[fi], pk, avg, clip, aclr, evm, beyond, met, met ? 0 : Math.Max(0, clip - allow), eff, del,
                allow, max, effMax, delMax, (p3, g.AverageEfficiency(fi, p3, signal).Efficiency));
        }
        return o;
    }

    /// <summary>L2 swept over average power at one frequency (§9.3: the result is a curve of linearized ACLR against
    /// efficiency): each average in <paramref name="averages"/> W with its efficiency, ACLR and EVM.</summary>
    public static (double Average, double Efficiency, double AclrDbc, double EvmPercent)[] L2Curve(Grid g, int fi, SignalDistribution signal, IReadOnlyList<double> averages)
    {
        double papr = PaprDb(signal), crest = signal.Ratio.Max(), pk = g.PeakPower(fi);
        return [.. averages.Select(a =>
        {
            var (evm, aclr, _) = PeakAllowance.Quality(10 * Math.Log10(a * crest / pk), papr);
            return (a, g.AverageEfficiency(fi, a, signal).Efficiency, aclr, evm);
        })];
    }
}

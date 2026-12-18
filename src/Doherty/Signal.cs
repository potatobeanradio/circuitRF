namespace CircuitRF.Doherty;

/// <summary>A signal's instantaneous power as a distribution: power over the mean, and the weight of each value.
/// Weights sum to 1 and the mean of <see cref="Ratio"/> under them is 1.</summary>
public sealed record SignalDistribution(double[] Ratio, double[] Weight, double PaprDb, string Description)
{
    /// <summary>A Gaussian (Rayleigh-envelope) signal hard-limited at <paramref name="paprDb"/> above its mean, the
    /// usual stand-in for a modulated carrier after crest-factor reduction. Its spread is chosen so the clipped mean is
    /// still 1.</summary>
    public static SignalDistribution ClippedRayleigh(double paprDb, int points = 600)
    {
        double pk = Math.Pow(10, paprDb / 10);
        double lo = 0.9, hi = 3;
        static double G(double s, double pk) => s * (1 - Math.Exp(-pk / s)) - 1;
        for (int i = 0; i < 200; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (G(mid, pk) > 0) hi = mid; else lo = mid;
        }
        double sigma = 0.5 * (lo + hi);
        var u = Evaluator.Linspace(0, pk, points);
        double du = u[1] - u[0];
        var w = new double[points];
        for (int i = 0; i < points; i++) w[i] = Math.Exp(-u[i] / sigma) / sigma * du;
        w[0] *= 0.5;
        w[^1] = w[^1] * 0.5 + Math.Exp(-pk / sigma);
        return new SignalDistribution(u, w, paprDb, $"Rayleigh envelope clipped at {paprDb:0.##} dB PAPR");
    }

    /// <summary>A distribution from a histogram of power over mean; weights are normalised.</summary>
    public static SignalDistribution FromHistogram(double[] ratio, double[] weight, string description)
    {
        double s = weight.Sum();
        double peak = ratio.Max();
        return new SignalDistribution(ratio, [.. weight.Select(x => x / s)], 10 * Math.Log10(peak), description);
    }

    /// <summary>A constant envelope: average efficiency is then the CW efficiency.</summary>
    public static SignalDistribution Cw => new([1.0], [1.0], 0, "CW");
}

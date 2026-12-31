namespace CircuitRF.PaDesign;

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

/// <summary>The NR carrier the modulated and DPD benches play, 30 kHz subcarriers: what a netlist states for it, and the record and the sample rate it
/// needs. A run costs time per sample, so the record is just long enough: 0.5 ms at 20 MHz, and as many samples of a wider carrier.</summary>
public sealed record NrCarrier(double ChannelMHz)
{
    /// <summary>The channel widths there are, MHz, and the resource blocks of each at 30 kHz.</summary>
    public static readonly IReadOnlyDictionary<int, int> Blocks = new Dictionary<int, int>
        { [10] = 24, [15] = 38, [20] = 51, [25] = 65, [30] = 78, [40] = 106, [50] = 133, [60] = 162, [70] = 189, [80] = 217, [90] = 245, [100] = 273 };

    /// <summary>What its subcarriers fill, MHz: the channel power's bandwidth, and its neighbour's.</summary>
    public double OccupiedMHz => Blocks.TryGetValue((int)Math.Round(ChannelMHz), out int n) ? n * 0.36
        : throw new ArgumentException($"NR has no {ChannelMHz:0.#} MHz channel at 30 kHz: use {string.Join(", ", Blocks.Keys)} MHz.");

    /// <summary>The OFDM symbols of a record, null for whole 0.5 ms slots of 14: at 20 MHz and below the slot itself is the shortest good record.</summary>
    public int? Symbols => ChannelMHz <= 20 ? null : (int)Math.Ceiling(14 * 20 / ChannelMHz);

    /// <summary>The record, s, close enough to size a run by (the source's is exact).</summary>
    public double RecordS => Symbols is { } n ? n * 35.68e-6 + 0.52e-6 : 0.5e-3;

    /// <summary>The DPD's sample rate, Hz: the fewest steps of 61.44 MHz, which every record here divides, that make six times the channel. Five times holds
    /// the two neighbours on each side and no more: at 100 MHz it left ACPR1 1.4 dB and ACPR2 2.9 dB worse after DPD, for 5 % less time.</summary>
    public double RateHz => 61.44e6 * Math.Ceiling(6 * ChannelMHz / 61.44);

    /// <summary>The carrier as a MOD_Source takes it.</summary>
    public string Text => FormattableString.Invariant($"NR;BW={ChannelMHz:0.#}MHz;SCS=30kHz;Mod=64QAM;{(Symbols is { } n ? $"Symbols={n};" : "")}Off=0;P=0;Seed=1");
}

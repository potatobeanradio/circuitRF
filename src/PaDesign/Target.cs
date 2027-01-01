using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>A process as phase 1 uses it (§5, §5.4): supply, rated density and the load it was rated into. The knee is
/// worked out, never entered: supply − √(2 · W/mm · Ropt·mm). It is an effective knee, with the compression and loss of
/// the rating measurement in it.</summary>
/// <param name="Density">Rated W/mm at the device, under the conditions it was measured in.</param>
/// <param name="RoptMm">The load for maximum power times the periphery, Ω·mm.</param>
/// <param name="CdsPfPerMm">Drain-source capacitance, pF/mm.</param>
/// <param name="MaxCurrentPerMm">Peak drain current the process allows, A/mm. Null takes the current the rated density
/// implies in class B (§15 question 7: not known separately), and is shown as assumed.</param>
/// <param name="Approximate">The values are working values (§15 question 10), shown as assumed.</param>
public sealed record ProcessSpec(string Name, double Supply, double Density, double RoptMm, double CdsPfPerMm,
    double? MaxCurrentPerMm = null, bool Approximate = false)
{
    /// <summary>The 48 V GaN reference process of §5: 10 W/mm into 80 Ω·mm, 0.35 pF/mm.</summary>
    public static ProcessSpec Gan48 => new("48 V GaN", 48, 10, 80, 0.35);
    /// <summary>§5.4's 28 V GaN entry: 4 W/mm into 70 Ω·mm. Approximate; Cds per mm is assumed equal to 48 V's.</summary>
    public static ProcessSpec Gan28 => new("28 V GaN", 28, 4, 70, 0.35, null, Approximate: true);

    /// <summary>The effective fundamental swing the rating implies, V: √(2 · W/mm · Ropt·mm).</summary>
    public double Swing => Math.Sqrt(2 * Density * RoptMm);
    public double Knee => Supply - Swing;
    /// <summary>Fundamental current per mm at the rating, A/mm: swing / Ropt·mm.</summary>
    public double FundamentalPerMm => Swing / RoptMm;
    /// <summary>The peak current class B needs for that fundamental, A/mm: twice it.</summary>
    public double ImpliedPeakPerMm => 2 * FundamentalPerMm;
    public double PeakCurrentPerMm => MaxCurrentPerMm ?? ImpliedPeakPerMm;
    public bool CurrentAssumed => MaxCurrentPerMm is null;
    /// <summary>ω·Cds·Ropt for one mm at frequency f: independent of periphery.</summary>
    public double CdsRopt(double f) => 2 * Math.PI * f * CdsPfPerMm * 1e-12 * RoptMm;

    /// <summary>The same process biased at <paramref name="volts"/>: the current per mm, the knee and Cds stay, so W/mm and Ropt·mm go with
    /// the swing that is left.</summary>
    public ProcessSpec At(double volts)
    {
        double s = (volts - Knee) / Swing;
        return Math.Abs(volts - Supply) < 1e-9 ? this : this with { Supply = volts, Density = Density * s, RoptMm = RoptMm * s };
    }

    /// <summary>A process from its supply and any two of W/mm, Ropt·mm and knee; the third is worked out (§5.4).</summary>
    public static ProcessSpec FromAnyTwo(string name, double supply, double? density, double? roptMm, double? knee, double cds, double? imax = null)
    {
        if (density is { } d && roptMm is { } r) return new(name, supply, d, r, cds, imax);
        if (density is { } d2 && knee is { } k) { double sw = supply - k; return new(name, supply, d2, sw * sw / (2 * d2), cds, imax); }
        if (roptMm is { } r2 && knee is { } k2) { double sw = supply - k2; return new(name, supply, sw * sw / (2 * r2), r2, cds, imax); }
        throw new ArgumentException("Two of W/mm, Ropt·mm and knee are needed.");
    }
}

/// <summary>Cellular downlink bands, for picking bands by name (§5.3). Frequencies in Hz.</summary>
public static class CellularBands
{
    public static readonly IReadOnlyList<(string Name, double Low, double High)> Downlink =
    [
        ("B1", 2110e6, 2170e6), ("B2", 1930e6, 1990e6), ("B3", 1805e6, 1880e6), ("B4", 2110e6, 2155e6),
        ("B5", 869e6, 894e6), ("B7", 2620e6, 2690e6), ("B8", 925e6, 960e6), ("B12", 729e6, 746e6),
        ("B13", 746e6, 756e6), ("B14", 758e6, 768e6), ("B20", 791e6, 821e6), ("B25", 1930e6, 1995e6),
        ("B28", 758e6, 803e6), ("B30", 2350e6, 2360e6), ("B32", 1452e6, 1496e6), ("B38", 2570e6, 2620e6),
        ("B40", 2300e6, 2400e6), ("B41", 2496e6, 2690e6), ("B42", 3400e6, 3600e6), ("B66", 2110e6, 2200e6),
        ("B71", 617e6, 652e6), ("n77", 3300e6, 4200e6), ("n78", 3300e6, 3800e6), ("n79", 4400e6, 5000e6),
        ("n257", 26.5e9, 29.5e9), ("n258", 24.25e9, 27.5e9), ("n261", 27.5e9, 28.35e9),
    ];

    public static (double Low, double High)? Find(string name)
    {
        foreach (var b in Downlink) if (string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) return (b.Low, b.High);
        return null;
    }
}

/// <summary>The first numbers phase 1 shows for a target (§5's table), before any loss or derating.</summary>
/// <param name="PeakPower">Average power times the back-off, W.</param>
/// <param name="PeripheryMm">Total periphery at the rated density, mm.</param>
/// <param name="MainMm">The main device's share, by current.</param>
/// <param name="MainRopt">Its Ropt, Ω.</param>
/// <param name="MainBackoffLoad">The load it sees at the back-off, Ropt/βB, Ω.</param>
/// <param name="PeakingMm">The peaking device by power, before its class-C step.</param>
/// <param name="NodeLoad">The combining-node load with the peaking device straight on the node: V²/2P, Ω.</param>
public sealed record FirstNumbers(double AveragePower, double OboDb, double PeakPower, double PeripheryMm, double MainMm, double MainRopt,
    double MainBackoffLoad, double PeakingMm, double NodeLoad, double NodeRatioTo50, double Alpha, double SupplyRatio, double Swing)
{
    public double PeakDbm => 10 * Math.Log10(PeakPower * 1000);

    /// <summary>§5's first numbers for a two-way: the main and peaking devices by current at the rated density.</summary>
    public static FirstNumbers TwoWay(double averagePower, double oboDb, ProcessSpec process, double? alpha = null, double supplyRatio = 1)
    {
        double lam = PaDesign.TwoWay.Lambda(oboDb);
        double a = alpha ?? PaDesign.TwoWay.ClassicAlpha(oboDb, supplyRatio);
        double pk = averagePower * lam;
        double total = pk / process.Density;
        // A supply ratio ν lowers the main's supply (§6.3), so the main swings swing/ν and the peaking device the full
        // swing: P = ½·(swing/ν)·Im·(1 + αν), and both devices carry the process's current per mm.
        double main = pk * supplyRatio / ((1 + a * supplyRatio) * process.Density);
        double bb = (1 + a * supplyRatio) / PaDesign.TwoWay.Lambda(PaDesign.TwoWay.DipDb(oboDb, a, supplyRatio));
        double ropt = process.RoptMm / (main * supplyRatio);
        double v = process.Swing;      // the peaking device's, straight on the node
        double rl = v * v / (2 * pk);
        return new FirstNumbers(averagePower, oboDb, pk, total, main, ropt, ropt / bb, a * main, rl, 50 / rl, a, supplyRatio, process.Swing);
    }
}

/// <summary>The class-C step (§5.1): how much more periphery the peaking device needs than its power share, worked from
/// peak current per mm.</summary>
public static class ClassCStep
{
    /// <summary>Peak over fundamental of a class-B device clipped at its peak current and driven to 3 dB compression
    /// (current clipping only).</summary>
    public static double ClippedClassB { get; } = Clipped(0, 1, compressionDb: 3);

    /// <summary>A class B device's fundamental current at <paramref name="compressionDb"/> over that at 3 dB, where a process is rated, with its peak current held.</summary>
    public static double OfRated(double compressionDb) => ClippedClassB / (compressionDb <= 0 ? 2 : Clipped(0, 1, compressionDb));

    /// <summary>The step factor (periphery ratio, ≥ 1 for the device) and its peak-over-fundamental ratios.</summary>
    /// <param name="alpha">Peaking peak fundamental current over the main's.</param>
    /// <param name="turnOn">βB, the class-C turn-on drive.</param>
    /// <param name="bothCompressed">Both devices at 3 dB compression; otherwise neither is.</param>
    /// <param name="currentSpare">The process's peak current per mm over what its rating uses (≥ 1). Spare current lets
    /// the peaking device draw its narrow pulse from fewer mm.</param>
    public static (double Factor, double Db, double MainRatio, double PeakingRatio, double PeakingFactor) Compute(
        double alpha, double turnOn, bool bothCompressed = false, double currentSpare = 1)
    {
        double km = bothCompressed ? ClippedClassB : 2;
        double kp = bothCompressed ? Clipped(turnOn, 1, 3) : (1 - turnOn) / DriveLaw.Fundamental(1, turnOn);
        // The peaking device is sized by the larger of its power share and its current.
        double pf = Math.Max(1, kp / km / Math.Max(currentSpare, 1));
        double factor = (1 + alpha * pf) / (1 + alpha);
        return (factor, 10 * Math.Log10(factor), km, kp, pf);
    }

    /// <summary>Peak over fundamental of gm·max(0, v cos t − b), clipped at the peak the nominal drive reaches, with v
    /// raised until the clipping takes <paramref name="compressionDb"/> off the fundamental.</summary>
    private static double Clipped(double b, double nominal, double compressionDb)
    {
        double g = 1 / (nominal - b);
        double target = Math.Pow(10, -compressionDb / 20);
        double lo = nominal, hi = 40;
        for (int it = 0; it < 100; it++)
        {
            double v = 0.5 * (lo + hi);
            double ratio = ClippedFundamental(g, v, b, true) / ClippedFundamental(g, v, b, false);
            if (ratio > target) lo = v; else hi = v;
        }
        return 1 / ClippedFundamental(g, 0.5 * (lo + hi), b, true);
    }

    private static double ClippedFundamental(double g, double v, double b, bool clip)
    {
        const int n = 4000;
        double s = 0;
        for (int i = 0; i < n; i++)
        {
            double t = Math.PI * (i + 0.5) / n;
            double c = Math.Max(0, g * (v * Math.Cos(t) - b));
            if (clip) c = Math.Min(1, c);
            s += c * Math.Cos(t);
        }
        return 2 * s / n;
    }
}

/// <summary>One row's spread for the range (§5.1): one sigma, in the row's own terms.</summary>
public sealed record LedgerSpread(double DensityFraction = 0.05, double LossDb = 0.12, double RollOffDb = 0.2);

/// <summary>The power plan of §5.1: the ledger, its range at a confidence, and which row causes most of the range.</summary>
/// <param name="Low">Total periphery at (1 − confidence) / 2, mm.</param>
/// <param name="High">At (1 + confidence) / 2.</param>
/// <param name="Ranking">Each spread row and its share of the range (one-sigma in ln periphery), largest first.</param>
public sealed record PowerPlan(PowerLedger Ledger, double ClassCDb, double Low, double High, double Confidence,
    IReadOnlyList<(string Row, double Sigma)> Ranking, double DieSizeDb, bool CurrentAssumed)
{
    /// <summary>§5.1's ledger with its optional rows. The class-C step follows the compression setting and the process's
    /// current; the die-size row takes 0.02 W/mm off per mm of the largest device above 25 mm when on (§5.1's working value:
    /// 0.5 W/mm from 25 to 50 mm); the temperature row is 0 dB until a hot measurement or a thermal resistance is given.</summary>
    public static PowerPlan Compute(double peakPower, ProcessSpec process, double lossDb, double rollOffDb, double alpha,
        double turnOn, bool bothCompressed, bool dieSizeRow, LedgerSpread spread, double confidence = 0.8,
        LedgerSource rollOffSource = LedgerSource.Estimate, double supplyRatio = 1)
    {
        var rows = new List<PowerLedgerRow>();
        double mm = peakPower / process.Density;
        rows.Add(new("Peak power at the rated density", 0, mm, peakPower / mm, LedgerSource.Calculated));
        mm *= Math.Pow(10, lossDb / 10);
        rows.Add(new("Output loss beyond the rating's plane", lossDb, mm, peakPower / mm, LedgerSource.Estimate));
        mm *= Math.Pow(10, rollOffDb / 10);
        rows.Add(new("Roll-off at the worst frequency", rollOffDb, mm, peakPower / mm, rollOffSource));
        if (Math.Abs(supplyRatio - 1) > 1e-9)
        {
            // The main runs at 1/ν of the swing (§6.3): the same power needs ν(1 + α)/(1 + αν) of the periphery.
            double sdb = 10 * Math.Log10(supplyRatio * (1 + alpha) / (1 + alpha * supplyRatio));
            mm *= Math.Pow(10, sdb / 10);
            rows.Add(new("Supply ratio", sdb, mm, peakPower / mm, LedgerSource.Calculated));
        }
        double spare = process.PeakCurrentPerMm / process.ImpliedPeakPerMm;
        var step = ClassCStep.Compute(alpha, turnOn, bothCompressed, spare);
        double dieDb = 0;
        if (dieSizeRow)
        {
            double largest = mm / (1 + alpha) * Math.Max(1, alpha * step.PeakingFactor);
            dieDb = SizeDb(largest, process);
            mm *= Math.Pow(10, dieDb / 10);
            rows.Add(new("Die size", dieDb, mm, peakPower / mm, LedgerSource.Estimate));
        }
        double main = mm / (1 + alpha);
        double total = mm * step.Factor;
        rows.Add(new("Class-C peaking device", step.Db, total, peakPower / total, LedgerSource.Calculated));
        rows.Add(new("Temperature (no hot data)", 0, total, peakPower / total, LedgerSource.Estimate));
        return Ranged(new PowerLedger(rows, peakPower, [main, main * alpha * step.PeakingFactor]), step.Db, dieDb, process, spread, confidence);
    }

    /// <summary>One path's ledger: the periphery for the power, its load and compression, the losses, and the most heat a millimetre may carry.</summary>
    /// <param name="densityAtLoad">W/mm at the chosen load and compression (<see cref="SinglePath.Class"/>).</param>
    /// <param name="heatW">What the device turns to heat for the signal, W; the periphery is raised to keep it at or below <paramref name="maxHeat"/> W/mm (0: no limit).</param>
    public static PowerPlan OnePath(double peakPower, ProcessSpec process, double densityAtLoad, double lossDb, double rollOffDb, bool dieSizeRow, LedgerSpread spread,
        double heatW, double maxHeat, double confidence = 0.8, LedgerSource rollOffSource = LedgerSource.Estimate)
    {
        var rows = new List<PowerLedgerRow>();
        double mm = peakPower / process.Density, dieDb = 0;
        void Row(string step, double db, LedgerSource source) { mm *= Math.Pow(10, db / 10); rows.Add(new(step, db, mm, peakPower / mm, source)); }
        Row("Peak power at the rated density", 0, LedgerSource.Calculated);
        Row("Load and compression", 10 * Math.Log10(process.Density / densityAtLoad), LedgerSource.Calculated);
        Row("Output loss beyond the rating's plane", lossDb, LedgerSource.Estimate);
        Row("Roll-off at the worst frequency", rollOffDb, rollOffSource);
        if (dieSizeRow) Row("Die size", dieDb = SizeDb(mm, process), LedgerSource.Estimate);
        if (maxHeat > 0 && heatW / mm is var per && per > maxHeat) Row($"Heat: {per:0.0} W/mm, limit {maxHeat:0.#}", 10 * Math.Log10(per / maxHeat), LedgerSource.Calculated);
        return Ranged(new PowerLedger(rows, peakPower, [mm]), 0, dieDb, process, spread, confidence);
    }

    /// <summary>0.02 W/mm off per mm of the largest device above 25 mm (§5.1's working value).</summary>
    private static double SizeDb(double largest, ProcessSpec process) => 10 * Math.Log10(process.Density / (process.Density - 0.02 * (Math.Clamp(largest, 25, 50) - 25) * process.Density / 10));

    private static PowerPlan Ranged(PowerLedger ledger, double classCDb, double dieDb, ProcessSpec process, LedgerSpread spread, double confidence)
    {
        double total = ledger.TotalMm;

        // Each spread acts on ln(periphery): density directly, the dB rows through ln10/10. Normal, independent.
        double l10 = Math.Log(10) / 10;
        var rank = new List<(string, double)>
        {
            ("Density", spread.DensityFraction),
            ("Roll-off", spread.RollOffDb * l10),
            ("Output loss", spread.LossDb * l10),
        };
        rank.Sort((a, b) => b.Item2.CompareTo(a.Item2));
        double sigma = Math.Sqrt(rank.Sum(r => r.Item2 * r.Item2));
        double z = InverseNormal(0.5 + confidence / 2);
        return new PowerPlan(ledger, classCDb, total * Math.Exp(-z * sigma), total * Math.Exp(z * sigma), confidence, rank, dieDb, process.CurrentAssumed);
    }

    /// <summary>The standard normal quantile, by bisection on the error function.</summary>
    internal static double InverseNormal(double p)
    {
        double lo = -8, hi = 8;
        for (int i = 0; i < 80; i++)
        {
            double m = 0.5 * (lo + hi);
            if (NormalCdf(m) < p) lo = m; else hi = m;
        }
        return 0.5 * (lo + hi);
    }

    private static double NormalCdf(double x)
    {
        // Abramowitz–Stegun 7.1.26 on erf, ample for a quantile shown to a millimetre.
        double t = 1 / (1 + 0.3275911 * Math.Abs(x) / Math.Sqrt(2));
        double y = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x / 2);
        return x >= 0 ? 0.5 * (1 + y) : 0.5 * (1 - y);
    }
}

/// <summary>Heat at average power (§5.1): what each device dissipates for the signal, from a grid.</summary>
public static class Dissipation
{
    /// <summary>Average dissipation per device, W, for a signal of mean power <paramref name="averagePower"/> at the
    /// generators, at frequency index <paramref name="fi"/>. Each instantaneous power is mapped to the drive that gives it
    /// on the grid, and each device's DC power less its own output power is averaged over the signal.</summary>
    public static double[] Average(Grid g, int fi, double averagePower, SignalDistribution signal)
    {
        int nx = g.Nx, nd = g.Nd;
        var env = new double[nx + 1];
        var dev = new double[nd][];
        for (int k = 0; k < nd; k++) dev[k] = new double[nx + 1];
        double run = 0;
        for (int xi = 0; xi < nx; xi++)
        {
            int i = g.Index(fi, xi);
            run = Math.Max(run, g.Pout[i]);
            env[xi + 1] = run + (xi + 1) * 1e-12 * Math.Max(run, 1e-30);
            for (int k = 0; k < nd; k++)
            {
                var v = g.Voltage[i * nd + k];
                var c = g.Current[i * nd + k];
                double pk = 0.5 * (v * Complex.Conjugate(c)).Real;
                dev[k][xi + 1] = g.DevicePdc[i * nd + k] - pk;
            }
        }
        var o = new double[nd];
        for (int s = 0; s < signal.Ratio.Length; s++)
        {
            double p = Math.Min(signal.Ratio[s] * averagePower, env[^1]);
            for (int k = 0; k < nd; k++) o[k] += signal.Weight[s] * Grid.Interp(p, env, dev[k]);
        }
        return o;
    }
}

/// <summary>How far the signal's peak may pass P3dB (§5.1), from the ACLR and EVM limits: the note's clipping table for a
/// 100 MHz 256-QAM signal reduced to 8 or 9 dB PAPR, interpolated. The default design keeps the peak at P3dB and shows this
/// as margin.</summary>
public static class PeakAllowance
{
    private static readonly double[] Above = [0, 0.5, 1.0, 1.5];
    private static readonly double[] Evm8 = [2.0, 2.2, 2.6, 3.1], Aclr8 = [-82, -55, -45, -40];
    private static readonly double[] Evm9 = [0.8, 1.0, 1.2, 1.5], Aclr9 = [-78, -57, -49, -44];

    /// <summary>The largest peak above P3dB, dB, at which both limits hold, and which limit binds.</summary>
    public static (double Db, string Binding) Compute(double paprDb, double aclrLimitDbc, double evmLimitPercent)
    {
        var (evm, aclr) = Rows(paprDb);
        double a = Limit(aclr, aclrLimitDbc), e = Limit(evm, evmLimitPercent);
        return a <= e ? (a, "ACLR") : (e, "EVM");
    }

    /// <summary>EVM (%) and ACLR (dBc) of the clipping table with the signal's peak <paramref name="aboveDb"/> past P3dB
    /// (DOH-15, L2): at or below P3dB the first row (the peak reduction's own error); past the table's last row the last
    /// step is extended, and <c>Beyond</c> says so.</summary>
    public static (double EvmPercent, double AclrDbc, bool Beyond) Quality(double aboveDb, double paprDb)
    {
        var (evm, aclr) = Rows(paprDb);
        if (aboveDb <= 0) return (evm[0], aclr[0], false);
        int j = 1;
        while (j < Above.Length - 1 && aboveDb > Above[j]) j++;
        double t = (aboveDb - Above[j - 1]) / (Above[j] - Above[j - 1]);
        return (evm[j - 1] + t * (evm[j] - evm[j - 1]), aclr[j - 1] + t * (aclr[j] - aclr[j - 1]), aboveDb > Above[^1]);
    }

    private static (double[] Evm, double[] Aclr) Rows(double paprDb)
    {
        double w = Math.Clamp(paprDb - 8, 0, 1);
        return (Above.Select((_, i) => Evm8[i] + w * (Evm9[i] - Evm8[i])).ToArray(),
                Above.Select((_, i) => Aclr8[i] + w * (Aclr9[i] - Aclr8[i])).ToArray());
    }

    private static double Limit(double[] v, double limit)
    {
        if (v[0] > limit) return 0;
        for (int i = 1; i < v.Length; i++)
            if (v[i] > limit) return Above[i - 1] + (limit - v[i - 1]) / (v[i] - v[i - 1]) * (Above[i] - Above[i - 1]);
        return Above[^1];
    }
}

/// <summary>The driver budget of §8.5 item 1: what one class-AB driver stage costs, from an assumed final-stage gain.</summary>
/// <param name="AverageW">Driver average output, W.</param>
/// <param name="PeakLowW">Peak capability needed with the smaller headroom, W.</param>
/// <param name="LineupLow">Lineup drain efficiency with the less efficient driver.</param>
public sealed record DriverBudget(double GainDb, double AverageW, double PeakLowW, double PeakHighW, double MmLow, double MmHigh,
    double LineupLow, double LineupHigh, double FinalEfficiency)
{
    /// <summary>The Doherty's input power plus the interstage loss is the driver's output; its peak is the signal's peak
    /// over the gain with 1 to 3 dB of headroom; <paramref name="averageGainDb"/> is the gain at the average power when the
    /// final stage's real gain is known (DOH-13), else the peak gain (3 dB is what the linearizer asks for with the final at P3dB); the lineup
    /// is the output over both stages' DC power.</summary>
    public static DriverBudget Compute(double averagePower, double peakPower, double gainDb, double finalEfficiency,
        double interstageDb = 0.5, double headroomLowDb = 1, double headroomHighDb = 3, double effLow = 0.18, double effHigh = 0.22,
        double density = 10, double? averageGainDb = null)
    {
        double loss = Math.Pow(10, interstageDb / 10), g = Math.Pow(10, gainDb / 10), ga = Math.Pow(10, (averageGainDb ?? gainDb) / 10);
        double avg = averagePower / ga * loss, pk = peakPower / g * loss;
        double pl = pk * Math.Pow(10, headroomLowDb / 10), ph = pk * Math.Pow(10, headroomHighDb / 10);
        double pdcFinal = averagePower / finalEfficiency;
        double lo = averagePower / (pdcFinal + avg / effLow), hi = averagePower / (pdcFinal + avg / effHigh);
        return new DriverBudget(gainDb, avg, pl, ph, pl / density, ph / density, lo, hi, finalEfficiency);
    }
}

namespace CircuitRF.PaDesign;

/// <summary>Where a ledger row's number came from (§5.1): an estimate until a phase calculates it.</summary>
public enum LedgerSource { Estimate, Calculated }

/// <summary>One step of the power ledger: what it adds in dB, the total periphery after it, and the W/mm the amplifier
/// then delivers at its connector.</summary>
public sealed record PowerLedgerRow(string Step, double AddsDb, double PeripheryMm, double WPerMmAtConnector, LedgerSource Source);

/// <summary>The power ledger of §5.1: from the power at the connector back to periphery, one effect per row, in order.</summary>
/// <param name="Mm">Each path's periphery, in the order of <see cref="PaPath.Of"/>.</param>
public sealed record PowerLedger(IReadOnlyList<PowerLedgerRow> Rows, double PeakPower, IReadOnlyList<double> Mm)
{
    public double MainMm => Mm[0];
    public double PeakingMm => Mm[1];
    public double TotalMm => Rows[^1].PeripheryMm;

    /// <summary>§5.1's rows for a two-way: rated density, output loss, roll-off at the worst frequency, and the class-C
    /// step of the peaking device. The class-C step is worked from peak current per mm: the peaking device needs its
    /// peak-over-fundamental ratio over class B's, for its share of the current.</summary>
    /// <param name="peakPower">Peak power at the connector, W.</param>
    /// <param name="density">The process's rated W/mm, under the conditions it was measured in.</param>
    /// <param name="alpha">Peaking peak fundamental current over the main's.</param>
    /// <param name="peaking">The peaking device's drive law; its peak over fundamental sets the class-C step.</param>
    public static PowerLedger TwoWay(double peakPower, double density, double lossDb, double rollOffDb, double alpha, DriveLaw peaking,
        LedgerSource lossSource = LedgerSource.Estimate, LedgerSource rollOffSource = LedgerSource.Estimate)
    {
        var rows = new List<PowerLedgerRow>();
        double mm = peakPower / density;
        rows.Add(new("Peak power at the rated density", 0, mm, peakPower / mm, LedgerSource.Calculated));
        mm *= Math.Pow(10, lossDb / 10);
        rows.Add(new("Output loss beyond the point where the density was measured", lossDb, mm, peakPower / mm, lossSource));
        mm *= Math.Pow(10, rollOffDb / 10);
        rows.Add(new("Peak power roll-off at the worst frequency", rollOffDb, mm, peakPower / mm, rollOffSource));
        double main = mm / (1 + alpha);
        double k = peaking.PeakOverFundamental / 2;
        double step = (1 + alpha * k) / (1 + alpha);
        double total = mm * step;
        rows.Add(new("Class-C peaking device", 10 * Math.Log10(step), total, peakPower / total, LedgerSource.Calculated));
        return new PowerLedger(rows, peakPower, [main, main * alpha * k]);
    }
}

/// <summary>One row of the efficiency ledger: the value after this effect is added, and what it changed.</summary>
public sealed record LedgerRow(string Label, double Value, double Change, LedgerSource Source);

/// <summary>The efficiency ledger of §3.1: each row the average efficiency after one more real effect, in a fixed order,
/// so the rows add up from the first value to the last.</summary>
public sealed record EfficiencyLedger(IReadOnlyList<LedgerRow> Rows)
{
    public double Final => Rows[^1].Value;

    /// <summary>A ledger from values in their order; each change is that value less the one before it.</summary>
    public static EfficiencyLedger FromValues(IEnumerable<(string Label, double Value, LedgerSource Source)> steps)
    {
        var rows = new List<LedgerRow>();
        double prev = double.NaN;
        foreach (var (label, value, source) in steps)
        {
            rows.Add(new LedgerRow(label, value, rows.Count == 0 ? value : value - prev, source));
            prev = value;
        }
        return new EfficiencyLedger(rows);
    }

    /// <summary>The rows this library can calculate today for a problem: the ideal architecture at band centre, over the
    /// band, and with each device's knee. Each value is the average efficiency for the signal at the specified average
    /// power, worst over the frequencies given. Later effects (off-state, loss, harmonics, models, linearization) append
    /// rows in §3.1's order.</summary>
    /// <param name="ideal">The problem with ideal devices (no knee).</param>
    /// <param name="knee">The same problem with the devices' knees.</param>
    public static EfficiencyLedger Compute(PaProblem ideal, PaProblem knee, IReadOnlyList<double> bandFrequencies, IReadOnlyList<double> drives, SignalDistribution signal)
    {
        double Worst(PaProblem p, IReadOnlyList<double> fs)
        {
            var g = Evaluator.Solve(p, fs, drives);
            return EfficiencyViews.AtOutputPower(g, signal).Min(v => v.AverageEfficiency);
        }
        return FromValues(
        [
            ("ideal architecture at band centre", Worst(ideal, [ideal.Centre]), LedgerSource.Calculated),
            ("over the band", Worst(ideal, bandFrequencies), LedgerSource.Calculated),
            ("knee voltage", Worst(knee, bandFrequencies), LedgerSource.Calculated),
        ]);
    }
}

using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>One resonance of the baseband impedance: where, and how high.</summary>
public sealed record BasebandPeak(double Frequency, double Ohms);

/// <summary>The baseband impedance at one current generator (§8.7 item 4, D-7), and what it costs.</summary>
public sealed record BasebandReport(
    double[] Frequencies, double[] Ohms,
    /// <summary>The highest frequency up to which |Z| stays below the limit (1 Ω), Hz; +∞ when it never passes it.</summary>
    double BelowLimitUpTo,
    IReadOnlyList<BasebandPeak> Peaks,
    /// <summary>The first peak above the limit, or null.</summary>
    BasebandPeak? FirstAboveLimit,
    /// <summary>The RF current in the decoupling branch at the centre, as a share of the current in the shunt wires.</summary>
    double RfShare,
    /// <summary>The RF power lost in the decoupling branch at average power, W, for the shunt-wire current given.</summary>
    double LossW,
    /// <summary>What <see cref="LossW"/> costs in average efficiency, points.</summary>
    double CostPoints);

/// <summary>Baseband impedance at a current generator, from the same elements as the RF network: Cds, the shunt wires
/// with Cshunt and the decoupling part behind it, the bias lines with their capacitors, and an optional feed to a perfect
/// decoupler, all of them at the lead behind the series wires. The path on to the board to the board is DC-blocked by the matching network and is left out, as is the RF load
/// (which damps the peaks).</summary>
public static class Baseband
{
    /// <summary>The impedance at the generator at <paramref name="f"/>. <paramref name="feedL"/> &gt; 0 adds a drain feed of
    /// that inductance (and <paramref name="feedR"/>) to a perfect decoupler.</summary>
    public static Complex At(OutputPath p, double f, double centre, double feedL = 0, double feedR = 0.02, bool feedsAtLead = true)
    {
        double w = 2 * Math.PI * f;
        var y = new Complex(0, w * p.Cds);
        if (p.HasShunt) y += 1 / (new Complex(p.WireR, w * p.ShuntL) + p.BlockZ(w));
        var feeds = Complex.Zero;
        if (p.Bias.On) feeds += p.Bias.Admittance(f, centre, baseband: true);
        if (feedL > 0) feeds += 1 / new Complex(feedR, w * feedL);
        // the feeds are at the lead, behind the series wires and the lead's inductance
        if (feeds != Complex.Zero) y += feedsAtLead ? 1 / (new Complex(0, w * (p.SeriesL + p.CmatchL + p.LeadL)) + 1 / feeds) : feeds;
        return y == Complex.Zero ? new Complex(double.PositiveInfinity, 0) : 1 / y;
    }

    /// <summary>The impedance from <paramref name="low"/> to <paramref name="high"/> on a fine linear grid, the limit
    /// crossing, the resonances, and the decoupling branch's RF current and its cost. <paramref name="shuntCurrent"/> is the
    /// shunt wires' RF current at average power (peak amplitude, rms over the signal), A; <paramref name="averagePower"/>
    /// and <paramref name="averageEfficiency"/> turn the loss into points.</summary>
    public static BasebandReport Report(OutputPath p, double centre, double low = 1e6, double high = 1.3e9, int points = 26000,
        double limitOhms = 1.0, double feedL = 0, double shuntCurrent = 0, double averagePower = 0, double averageEfficiency = 0,
        bool feedsAtLead = true)
    {
        var fs = Evaluator.Linspace(low, high, points);
        var z = new double[points];
        for (int i = 0; i < points; i++) z[i] = At(p, fs[i], centre, feedL, feedsAtLead: feedsAtLead).Magnitude;
        double below = double.PositiveInfinity;
        for (int i = 0; i < points; i++) if (z[i] > limitOhms) { below = fs[i]; break; }
        var peaks = new List<BasebandPeak>();
        for (int i = 1; i < points - 1; i++)
            if (z[i] > z[i - 1] && z[i] > z[i + 1] && fs[i] > 2e6) peaks.Add(new(fs[i], z[i]));
        var first = peaks.FirstOrDefault(q => q.Ohms > limitOhms);

        double share = 0, loss = 0, cost = 0;
        if (p.HasShunt && p.Decoupling.On)
        {
            double w = 2 * Math.PI * centre;
            var yb = 1 / p.Decoupling.Z(w);
            share = yb.Magnitude / (new Complex(0, w * p.Cshunt) + yb).Magnitude;
            loss = 0.5 * Math.Pow(shuntCurrent * share, 2) * p.Decoupling.TotalR;
            if (averagePower > 0 && averageEfficiency > 0)
                cost = 100 * averageEfficiency - 100 * averagePower / (averagePower / averageEfficiency + loss);
        }
        return new BasebandReport(fs, z, below, peaks, first, share, loss, cost);
    }
}

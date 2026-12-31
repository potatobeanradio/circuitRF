// §8.4 at phase 4 (DOH-10b, R-doh10-9): the instant evaluator works at the fundamental only, so what a second harmonic at the
// drains costs comes from one HB table, taken once and stored here: the ideal 8 dB two-way (class-B main, class-C peaking,
// current-generator devices), every harmonic shorted but the second, which both drains see as a reactance X. The cost is in
// points of average efficiency (clipped Rayleigh, 8 dB), against |X| over each device's Ropt (Vdd over its peak current).
// The numbers and the deck are in brief-doh-10-output-network.md's findings. Cds alone, at 0.35 pF/mm and 80 Ω·mm, is
// 1.4 Ropt at 4 GHz: about 9 points by this table, on every design. So phase 4 reports what the NETWORK adds to that
// (CostOverCds): a harmonic trap belongs to phase 5, where harmonic terminations are free variables.

namespace CircuitRF.PaDesign;

/// <summary>What a second harmonic at the current generators costs, from the HB table.</summary>
public static class DrainHarmonics
{
    // |X2| / Ropt → points of average efficiency lost. Beyond the last row the table says nothing more.
    private static readonly (double X, double Points)[] Table =
    [
        (0.0, 0.0), (0.080, 0.0), (0.134, 0.2), (0.173, 0.3), (0.268, 1.2), (0.289, 1.4), (0.300, 1.5), (0.500, 3.9),
        (0.577, 4.7), (1.000, 7.7), (1.5, 9.4), (2.0, 10.2), (3.0, 10.9), (5.0, 11.2), (10.0, 11.5),
    ];

    /// <summary>The largest ratio the table holds: an open, near enough; held there above it.</summary>
    public const double MaxRatio = 10.0;

    /// <summary>Points of average efficiency a second-harmonic impedance <paramref name="z2"/> at a generator costs, for a
    /// device whose Ropt is <paramref name="ropt"/>. |Z| is used, not its reactance alone: a resistive part costs at least
    /// as much as a reactive one of the same size. Held at the table's last row above it.</summary>
    public static double Cost(System.Numerics.Complex z2, double ropt)
    {
        if (double.IsNaN(z2.Magnitude)) return Table[^1].Points;
        double x = Math.Min(z2.Magnitude / ropt, MaxRatio);
        for (int i = 1; i < Table.Length; i++)
            if (x <= Table[i].X)
            {
                double t = (x - Table[i - 1].X) / (Table[i].X - Table[i - 1].X);
                return Table[i - 1].Points + t * (Table[i].Points - Table[i - 1].Points);
            }
        return Table[^1].Points;
    }

    /// <summary>What the network adds to the cost of Cds alone at the second harmonic <paramref name="f2"/>: the bare
    /// die's own harmonic load is where every phase-4 design starts.</summary>
    public static double CostOverCds(System.Numerics.Complex z2, double ropt, double cds, double f2)
        => Cost(z2, ropt) - Cost(new System.Numerics.Complex(0, -1 / (2 * Math.PI * f2 * cds)), ropt);
}

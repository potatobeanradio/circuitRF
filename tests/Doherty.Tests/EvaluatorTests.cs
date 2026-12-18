namespace CircuitRF.Doherty.Tests;

/// <summary>DOH-2 keeps two tests (brief-doh-0-overview.md, "Minimal testing"); every other gate value was checked once
/// and is written in brief-doh-2-evaluator-library.md's findings.</summary>
public sealed class EvaluatorTests
{
    private const double Peak = 631.0;

    /// <summary>§5.3, B3 + B1: worst efficiency at 8 dB below the specified peak with ideal lossless devices and the
    /// centre chosen for the best result: 67 % for the quarter-wave inverter, 76 % with a 180° peaking path. It holds
    /// the network solve, the drive and phase laws, the interpolation at fixed output power and D-4's reference.</summary>
    [Fact]
    public void QuarterWaveInverter_WorstOverB3B1_IsTheNotesValue()
    {
        double Best(bool halfWave)
        {
            double best = 0;
            foreach (double f0 in Evaluator.Linspace(1.805e9, 2.17e9, 23))
            {
                var p = TwoWay.Classic(new TwoWaySpec { Centre = f0, PeakPower = Peak, PeakingLaw = ConductionLaw.Linear, HalfWavePeakingPath = halfWave });
                var g = Evaluator.Solve(p, Evaluator.Linspace(1.805e9, 2.17e9, 15), Evaluator.Linspace(0.02, 1, 80));
                double worst = Enumerable.Range(0, g.Nf).Min(fi => g.EfficiencyAtPower(fi, Peak / TwoWay.Lambda(8)).Efficiency);
                best = Math.Max(best, worst);
            }
            return best;
        }

        Assert.InRange(Best(halfWave: false), 0.66, 0.68);
        Assert.InRange(Best(halfWave: true), 0.75, 0.77);
    }

    /// <summary>§11.3: at band centre, 8 dB below the specified peak, the evaluator gives the ideal 78.5 % and circuitRF's
    /// harmonic balance a little less, the difference being the knee its devices have (0.5 V wide, against none in the
    /// evaluator; with a 0.05 V knee the two come within 0.3 points).</summary>
    [Fact]
    public void Evaluator_AgreesWithHarmonicBalance_AtBandCentre()
    {
        var p = TwoWay.Classic(new TwoWaySpec { Centre = 2e9, PeakPower = Peak, PeakingLaw = ConductionLaw.ClassC });
        double backoff = Peak / TwoWay.Lambda(8);

        var g = Evaluator.Solve(p, [2e9], Evaluator.Linspace(0.02, 1, 50));
        double evaluator = g.EfficiencyAtPower(0, backoff).Efficiency;
        double hb = DohertyHb.EfficiencyAtPower(p, 2e9, Evaluator.Linspace(0.30, 0.50, 11), backoff);

        Assert.InRange(evaluator, 0.780, 0.790);
        Assert.InRange(evaluator - hb, 0.0, 0.035);
    }
}

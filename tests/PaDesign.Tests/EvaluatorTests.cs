namespace CircuitRF.PaDesign.Tests;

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

    /// <summary>One path, one ideal device biased at class B: 78.5 % at its peak and, into its one load, falling as the square root of the power.</summary>
    [Fact]
    public void ASinglePathAtClassB_FallsAsTheSquareRootOfPower()
    {
        var ctx = new ArchitectureContext(100, ProcessSpec.Gan48, [(1.99e9, 2.01e9)], SignalDistribution.ClippedRayleigh(8), new BandwidthRule());
        var p = Architecture.Build(new ArchitectureSpec { Family = ArchitectureFamily.SinglePath, OboDb = 8 }, ctx, 2e9).Problem!;
        var g = Evaluator.Solve(p, [2e9], Architecture.Drives);
        foreach (double db in new[] { 0.0, 3, 6, 10 })
            Assert.InRange(g.EfficiencyAtPower(0, g.PeakPower(0) / TwoWay.Lambda(db)).Efficiency, Math.PI / 4 * Math.Pow(10, -db / 20) - 0.001, Math.PI / 4 * Math.Pow(10, -db / 20) + 0.001);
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
        double hb = PaHb.EfficiencyAtPower(p, 2e9, Evaluator.Linspace(0.30, 0.50, 11), backoff);

        Assert.InRange(evaluator, 0.780, 0.790);
        Assert.InRange(evaluator - hb, 0.0, 0.035);
    }

    /// <summary>§8.8, D-12 (DOH-5's one test): with 0.04 pF/mm of Cgd and the inputs matched as if it were absent, the
    /// joint input and output solve gives HB's 187 W peak and 38 % at 8 dB to within 5 %. It holds the Miller feedback
    /// through Cgd, the input match moving with the load, and the conduction law driven by the solved gate swing.</summary>
    [Fact]
    public void Level1WithFeedbackCapacitance_AgreesWithHarmonicBalance()
    {
        var xs = Evaluator.Linspace(0.02, 1, 50);
        var g = Evaluator.Solve(PaHb.Feedback(0.04), [2e9], xs);
        double backoff = Peak / TwoWay.Lambda(8);
        int j = Enumerable.Range(0, xs.Length).First(i => g.Pout[i] >= backoff);

        var (top, _) = PaHb.RunFeedback(0.04, 1.0);
        var (pa, da) = PaHb.RunFeedback(0.04, xs[j - 1]);
        var (pb, db) = PaHb.RunFeedback(0.04, xs[j]);
        double hb = backoff / (da + (backoff - pa) / (pb - pa) * (db - da));

        Assert.InRange(g.PeakPower(0) / top, 0.95, 1.05);
        Assert.InRange(g.EfficiencyAtPower(0, backoff).Efficiency / hb, 0.95, 1.05);
        Assert.InRange(top, 178, 197);
    }

    /// <summary>§8.8 item 3, DOH-11: the inputs matched at the break point with 0.04 pF/mm of Cgd. The peaking gate is
    /// resonant with its drain through Cgd, so the drive has two operating states near peak; lowering the generator to hold
    /// the swing once settled on the dead one and gave 0 W above drive 0.9. With the knee's describing function, continued
    /// from the drive below, full drive gives circuitRF's HB value on the same deck (399.6 W, measured once).</summary>
    [Fact]
    public void InputMatchedAtBreakPoint_KeepsItsPowerAtFullDrive()
    {
        var p = InputMatching.Match(PaHb.Feedback(0.04), InputMatch.BreakPoint, 0.398);
        var g = Evaluator.Solve(p, [2e9], Evaluator.Linspace(0.02, 1, 50));
        Assert.InRange(g.Pout[^1], 0.95 * 399.6, 1.05 * 399.6);
    }
}

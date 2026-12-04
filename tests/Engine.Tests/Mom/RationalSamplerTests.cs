using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

/// <summary>
/// <see cref="PlanarAaa"/> and <see cref="PlanarRationalSampler"/>, one test per claim. The bit-for-bit node
/// promise of the AAA interpolant is <c>AdaptiveSweepTests.T0_5</c>'s.
/// The <c>Product_</c> tests run the sampler inside <c>PlanarSolve.Run</c> on the coarse FR-4 line
/// (milliseconds a point); the rest are pure arithmetic on analytic data.
/// </summary>
public sealed class RationalSamplerTests
{
    private static double[] Grid(double f0, double f1, int n) =>
        Enumerable.Range(0, n).Select(i => f0 + (f1 - f0) * i / (n - 1)).ToArray();

    // A degree-3 rational shared by two entries: three poles just off the real axis.
    private static readonly Complex[] Poles = [new(1.4e9, 0.03e9), new(2.0e9, 0.01e9), new(2.7e9, 0.2e9)];

    private static Complex Rational(double f, int entry)
    {
        Complex sum = entry == 0 ? new Complex(0.2, -0.1) : Complex.Zero;
        for (int k = 0; k < Poles.Length; k++)
            sum += new Complex(0.01e9 * (k + 1 + entry), 0.005e9 * entry) / (f - Poles[k]);
        return sum;
    }

    private static Mat<Complex> TwoPort(double f)
    {
        var m = new Mat<Complex>(2, 2);
        m[0, 0] = Rational(f, 0);
        m[1, 1] = 0.5 * Rational(f, 0);
        m[0, 1] = m[1, 0] = Rational(f, 1);
        return m;
    }

    [Fact]
    public void Aaa_RecoversAKnownRationalOfDegreeWithinTheCap_ToRoundOff()
    {
        var nodes = Grid(1e9, 3e9, 21);                                  // cap ⌊20/2⌋ = 10 ≥ 3
        Complex[][] series = [nodes.Select(f => Rational(f, 0)).ToArray(), nodes.Select(f => Rational(f, 1)).ToArray()];
        var aaa = PlanarAaa.Fit(nodes, series, relTol: 1e-13);

        Assert.Equal(3, aaa.Degree);
        foreach (double f in Grid(1.01e9, 2.99e9, 97))
            for (int e = 0; e < 2; e++)
                Assert.True((aaa.Evaluate(e, f) - Rational(f, e)).Magnitude < 1e-10, $"f={f} e={e}");
    }

    [Fact]
    public void Aaa_SameInputGivesTheSameBits()
    {
        var nodes = Grid(1e9, 3e9, 15);
        var values = nodes.Select(TwoPort).ToArray();
        var a = PlanarAaa.FitMatrices(nodes, values, 1e-6);
        var b = PlanarAaa.FitMatrices(nodes, values, 1e-6);

        Assert.Equal(a.Support, b.Support);
        for (int j = 0; j < a.Weights.Count; j++)
        {
            Assert.Equal(a.Weights[j].Real,      b.Weights[j].Real);
            Assert.Equal(a.Weights[j].Imaginary, b.Weights[j].Imaginary);
        }
        foreach (double f in Grid(1.05e9, 2.95e9, 11))
        {
            var x = a.Evaluate(f);
            var y = b.Evaluate(f);
            for (int e = 0; e < x.Length; e++)
            {
                Assert.Equal(x[e].Real,      y[e].Real);
                Assert.Equal(x[e].Imaginary, y[e].Imaginary);
            }
        }
    }

    private static (List<int> Solved, PlanarSamplerStop Stop) RunSampler(double[] grid, PlanarRationalSettings st)
    {
        var solved = new List<int>();
        var values = new List<Mat<Complex>>();
        while (true)
        {
            var d = PlanarRationalSampler.Next(grid, solved, values, st);
            if (d.Stop != PlanarSamplerStop.None) return (solved, d.Stop);
            Assert.InRange(d.Next, 0, grid.Length - 1);
            Assert.DoesNotContain(d.Next, solved);
            solved.Add(d.Next);
            values.Add(TwoPort(grid[d.Next]));
        }
    }

    [Fact]
    public void Sampler_NeverNamesAnIndexOffTheGrid()
    {
        var grid = Grid(1e9, 3e9, 201);
        foreach (var second in Enum.GetValues<PlanarSecondModel>())
        {
            // RunSampler asserts every index it is handed; the stop must be a real one.
            var (solved, stop) = RunSampler(grid, new PlanarRationalSettings(Tolerance: 1e-3, Second: second));
            Assert.NotEqual(PlanarSamplerStop.Budget, stop);
            Assert.InRange(solved.Count, 3, grid.Length);
        }
    }

    [Fact]
    public void Sampler_WithToleranceZero_SolvesEveryPoint()
    {
        var grid = Grid(1e9, 3e9, 25);
        var (solved, stop) = RunSampler(grid, new PlanarRationalSettings(Tolerance: 0));
        Assert.Equal(PlanarSamplerStop.Exhausted, stop);
        Assert.Equal(Enumerable.Range(0, grid.Length), solved.Order());
    }

    [Fact]
    public void Aaa_FroissartCleanupRemovesAnInjectedDoublet()
    {
        var nodes = Grid(1e9, 3e9, 21);
        Complex[][] series = [nodes.Select(f => Rational(f, 0)).ToArray()];
        var clean = PlanarAaa.Fit(nodes, series, relTol: 1e-13);
        var support = clean.Support.Select(f => Array.IndexOf(nodes, f)).ToList();

        // A support point with a negligible weight is a pole–zero pair right beside it.
        int injected = Enumerable.Range(0, nodes.Length).First(k => !support.Contains(k));
        var w = clean.Weights.Append(new Complex(1e-15, 0)).ToArray();
        var dirty = PlanarAaa.Cleanup(nodes, series, [.. support, injected], w);

        Assert.Equal([nodes[injected]], dirty.RemovedDoublets);
        Assert.Equal(clean.Support, dirty.Support);
        foreach (double f in Grid(1.01e9, 2.99e9, 41))
            Assert.True((dirty.Evaluate(0, f) - Rational(f, 0)).Magnitude < 1e-10, $"f={f}");
    }

    // ── in the product: PlanarSolve.Run with PlanarAdaptiveSettings.Sampler = Rational ─────────────

    private static PlanarSolveResult Run(double[] freqs, PlanarAdaptiveSettings? ad, double lineM = 8e-3, double z0 = 50)
    {
        var line = PlanarLineFixtures.Fr4Line(lineM, 6e9);
        var (mesh, ports) = PlanarLineFixtures.MeshAndPorts(line, PlanarLineFixtures.Coarse, z0: z0);
        return PlanarSolve.Run(line, mesh, ports, freqs, new PlanarSolveSettings(Deembed: false, Adaptive: ad));
    }

    [Fact]
    public void Product_SolvesASubset_SolvedPointsAreTheSolversOwn_ModelledOnesTrackTheTolerance()
    {
        var freqs = Grid(2e9, 6e9, 33);
        var truth = Run(freqs, null);
        var run = Run(freqs, new PlanarAdaptiveSettings(Tolerance: 1e-3, Sampler: PlanarFrequencySampler.Rational));

        Assert.Equal(freqs, run.Points.Select(p => p.FrequencyHz));
        Assert.InRange(run.SolvedPointCount, 4, freqs.Length - 1);
        Assert.True(run.AdaptiveConverged);
        Assert.True(run.WorstAdaptiveDisagreement < 1e-3);
        double worst = 0;
        for (int i = 0; i < freqs.Length; i++)
        {
            if (run.SolvedFrequencies.Contains(freqs[i]))
            {
                Assert.Equal(truth.Points[i].S[1, 0].Real,      run.Points[i].S[1, 0].Real);
                Assert.Equal(truth.Points[i].S[1, 0].Imaginary, run.Points[i].S[1, 0].Imaginary);
            }
            worst = Math.Max(worst, PlanarAdaptiveSweep.WorstAbsDiff(run.Points[i].S, truth.Points[i].S));
        }
        Assert.True(worst < 1e-2, $"worst |ΔS| against the fully solved sweep {worst:E3}");
        Assert.Contains(run.Notes, n => n.StartsWith("Adaptive frequency sampling CONVERGED", StringComparison.Ordinal)
                                        && n.Contains("rational sampler", StringComparison.Ordinal));
    }

    [Fact]
    public void Product_ABudgetStop_IsNotConverged_AndSaysSo()
    {
        var run = Run(Grid(2e9, 6e9, 33),
                      new PlanarAdaptiveSettings(Tolerance: 1e-9, MaxSolves: 5, Sampler: PlanarFrequencySampler.Rational));

        Assert.Equal(5, run.SolvedPointCount);
        Assert.False(run.AdaptiveConverged);
        Assert.Contains(run.Notes, n => n.Contains("solve budget was reached", StringComparison.Ordinal));
    }

    [Fact]
    public void Product_TheResonanceSearchSeedsFromTheRationalModel_AndFlagsWhatItAdds()
    {
        // The mismatched 22 mm line of ResonanceSearchTests.B2: Im(Z_in) crosses zero between grid points.
        var freqs = Grid(2e9, 6e9, 11);
        var run = Run(freqs, new PlanarAdaptiveSettings(
                          Tolerance: 1e-2, Sampler: PlanarFrequencySampler.Rational,
                          Search: PlanarResonanceSettings.Default with { MaxAddedPoints = 4 }),
                      lineM: 22e-3, z0: 15.0);

        Assert.Equal(freqs, run.Points.Where(p => !p.AddedBySearch).Select(p => p.FrequencyHz));
        Assert.NotEmpty(run.AddedFrequencies);
        Assert.Equal(run.AddedFrequencies, run.Points.Where(p => p.AddedBySearch).Select(p => p.FrequencyHz));
    }
}

using System.Numerics;
using CircuitRF.Engine.Mom;
using NumFlat;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

/// <summary>
/// <see cref="PlanarAaa"/> and <see cref="PlanarRationalSampler"/>, one test per claim. The bit-for-bit node
/// promise of the AAA interpolant is <c>AdaptiveSweepTests.T0_5</c>'s.
/// Pure arithmetic on analytic data; no solve.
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
}

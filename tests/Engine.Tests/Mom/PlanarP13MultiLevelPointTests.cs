// P13 — what makes a multi-level planar point cheap, and what let its sweep converge. One test per claim:
//
//   1. a fill evaluates the smooth remainder once per (translation class, level pair), counted, and agrees with the per-pair
//      reference to round-off;
//   2. the offset rule for near and mid classes is the product rule's integral, within the fill's own 5e-6, on fewer samples;
//   3. the supplied γ below the crossover carries the metal's internal reactance;
//   4. the sampler's spline is exact on a cubic up to both ends, so a smooth sweep is not refined at its ends for nothing.
//   5. a port's calibration standards integrate their shared port end one way, whatever their middles' cells are.
//
// Nothing here is timed: the seconds are in HISTORY.md, and the counter in 1 is what a regression would move.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class PlanarP13MultiLevelPointTests(ITestOutputHelper output)
{
    private const double F = 10e9;

    private static PlanarProblem TwoLevelLine()
    {
        var stack = LayerStacks.MmicTwoLevel;
        var lower = new PlanarConductorLayer("M1", [PlanarLineFixtures.Rect(0, 0, 100e-6, 30e-6)], 4.1e7, 2e-6, stack.InterfaceZ[1]);
        var upper = new PlanarConductorLayer("M2", [PlanarLineFixtures.Rect(0, 0, 100e-6, 30e-6)], 4.1e7, 3e-6, stack.TopZ);
        return new PlanarProblem([lower, upper], GroundedSlab.GaAsStarter, F, null, stack);
    }

    private static (Mat<Complex> Z, long Evaluations, PlanarFillCores Cores) Fill(PlanarProblem p, PlanarMesh mesh, PlanarFillSettings st)
    {
        var cores = PlanarFill.BuildCores(mesh, st);
        var set   = new PlanarKernelSet(new LayeredSpectralGreens(p.EffectiveStack, F), st.Order).For(cores);
        var diag  = new PlanarFillDiagnostics();
        var z     = PlanarFill.FillMultiLevel(cores, set, PlanarLevels.From(p), 2 * Math.PI * F, diag);
        return (z, diag.RemainderEvaluations, cores);
    }

    private static double WorstRelative(Mat<Complex> a, Mat<Complex> b)
    {
        double worst = 0;
        for (int i = 0; i < a.RowCount; i++)
            for (int j = 0; j <= i; j++)
                worst = Math.Max(worst, (a[i, j] - b[i, j]).Magnitude / Math.Sqrt(a[i, i].Magnitude * a[j, j].Magnitude));
        return worst;
    }

    [Fact]
    public void AFill_EvaluatesTheRemainder_OncePerClassAndLevelPair()
    {
        var p    = TwoLevelLine();
        var mesh = SurfaceMesher.Mesh(p, PlanarLineFixtures.Coarse).Mesh;
        var st   = PlanarFillSettings.Default;
        var (byClass, evals, cores) = Fill(p, mesh, st);
        var (byPair, pairEvals, _)  = Fill(p, mesh, st with { PairwiseRemainders = true });

        // The product rule takes n⁴ samples a key, and the class key says n.
        long Samples(int[][] classes) => classes.Sum(c => c.Sum(k =>
        {
            long n = PairClassifier.RemainderNodes(cores.ClassKey![k], st);
            return n * n * n * n;
        }));
        var map = cores.LevelClasses;
        long expected = Samples(map.ScalarClasses) + Samples(map.VectorClasses);
        int m = mesh.Cells.Count, n = mesh.Bases.Count;
        output.WriteLine($"N = {n}, {m} cells: {map.ScalarKeys} scalar and {map.VectorKeys} vector keys against " +
                         $"{(long)m * (m + 1) / 2} cell pairs; {evals:N0} evaluations by class, {pairEvals:N0} by pair; " +
                         $"worst |ΔZ| {WorstRelative(byPair, byClass):E2}");
        Assert.Equal(expected, evals);
        Assert.True(evals * 4 < pairEvals, $"{evals:N0} by class against {pairEvals:N0} by pair");
        Assert.True(WorstRelative(byPair, byClass) < 1e-9);
    }

    [Fact]
    public void TheOffsetRule_IsTheProductRulesIntegral_OnFewerSamples()
    {
        var p    = TwoLevelLine();
        var mesh = SurfaceMesher.Mesh(p, PlanarLineFixtures.Coarse).Mesh;
        Assert.False(PlanarFillSettings.Default.OffsetRemainders);
        var (product, productEvals, _) = Fill(p, mesh, PlanarFillSettings.Default);
        var (offset, offsetEvals, _)   = Fill(p, mesh, PlanarFillSettings.Default with { OffsetRemainders = true });
        double worst = WorstRelative(product, offset);
        output.WriteLine($"worst |ΔZ| {worst:E2}; {offsetEvals:N0} evaluations against {productEvals:N0}");
        Assert.InRange(worst, 1e-15, 5e-6);
        Assert.True(2 * offsetEvals < productEvals);
    }

    [Fact]
    public void TheSuppliedGamma_CarriesTheMetalsInternalReactance()
    {
        // 3 µm gold at 26 GHz is over six skin depths thick, so Im(Z_s) = Re(Z_s): the series arm has to gain as much reactance
        // as resistance. It is read back through γ, which is what the error box is solved against.
        // The line is electrostatic, so the band the standards are sized for does not matter to what is asked at 26 GHz.
        var problem    = PlanarLineFixtures.GaAsLine(400e-6, 8e9);
        var slab       = problem.Slab;
        var (_, ports) = PlanarLineFixtures.MeshAndPorts(problem, PlanarLineFixtures.Coarse);
        var plan       = PlanarCalibration.SeparationPlan(slab, 2e9, 8e9, ports[0]);
        var set        = PlanarCalibration.BuildSet(ports[0], slab, plan, PlanarCalibration.SuggestLengths(slab, 2e9, 8e9).Short);
        PlanarQuasiStaticLine Line(PlanarFillSettings st) => PlanarQuasiStaticLine.Extract(set[0], set[^1], slab, st);
        var lossy = Line(PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) });
        var pec   = Line(PlanarFillSettings.Default with { PerfectConductor = true });

        double w = 2 * Math.PI * 26e9;
        Complex shunt = Complex.ImaginaryOne * w * lossy.CPerMetre;
        Complex gained = (lossy.GammaAt(26e9) * lossy.GammaAt(26e9) - pec.GammaAt(26e9) * pec.GammaAt(26e9)) / shunt;
        output.WriteLine($"series arm gains {gained.Real:F1} + j{gained.Imaginary:F1} Ω/m");
        Assert.True(gained.Real > 0);
        Assert.InRange(gained.Imaginary / gained.Real, 0.9, 1.1);
    }

    /// <summary>
    /// Two standards of one port differ only in their middle, whose cells are longer in the longer one. Under a thin film each
    /// took its shallow images by its own longest cell, so the port end they share came out two ways and a series gap's two
    /// standards, whose S21 is 1e-5 apart, gave a γ of nothing like the line's.
    /// </summary>
    [Fact]
    public void TheStandards_IntegrateTheirSharedPortEnd_OneWay()
    {
        const double z = 100e-6, film = 0.5e-6;
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(z, new EmMaterial(12.9, 0.0006)), new MediumLayer(film, new EmMaterial(6.8, 0.001))], Termination.Air);
        PlanarMesh Line(params double[] middle)
        {
            var x = new List<double> { 0, 4e-6, 8e-6, 12e-6 };
            foreach (double m in middle) x.Add(x[^1] + m);
            double[] y = [0, 7e-6, 14e-6];
            var cells = new List<PlanarCell>();
            var bases = new List<PlanarBasis>();
            for (int j = 0; j < 2; j++)
                for (int i = 0; i + 1 < x.Count; i++)
                {
                    if (i > 0) bases.Add(new PlanarBasis(0, cells.Count - 1, cells.Count, PlanarBasisDirection.X));
                    cells.Add(new PlanarCell(0, i, j, x[i], y[j], x[i + 1], y[j + 1]));
                }
            return new PlanarMesh(cells, bases, ["M1"], x.ToArray(), y);
        }
        var shorter = Line(20e-6);
        var longer  = Line(500e-6);
        double Apart(PlanarFillSettings st)
        {
            Complex End(PlanarMesh mesh)
            {
                var cores = PlanarFill.BuildCores(mesh, st);
                var set   = new PlanarKernelSet(new LayeredSpectralGreens(stack, F), st.Order).For(cores);
                return PlanarFill.FillMultiLevel(cores, set, new PlanarLevels([z]), 2 * Math.PI * F, new PlanarFillDiagnostics())[0, 0];
            }
            Complex a = End(shorter), b = End(longer);
            return (a - b).Magnitude / a.Magnitude;
        }
        double own = Apart(PlanarFillSettings.Default), shared = Apart(PlanarFillSettings.Default.WithShallowCellsOf(longer, 0));
        output.WriteLine($"the shared end's entry, short against long: {own:E2} by each mesh's own cells, {shared:E2} by one cell");
        Assert.True(shared < 1e-10, $"{shared:E2}");
        Assert.True(own > 1e4 * shared, $"{own:E2} against {shared:E2}");
    }

    [Fact]
    public void TheSpline_IsExactOnACubic_UpToBothEnds()
    {
        static Complex Cubic(double x) => new(0.3 - x + 2 * x * x - 0.7 * x * x * x, 0.1 + 0.5 * x - x * x + x * x * x);
        double[] nodes = [0, 0.3, 1, 1.4, 2];
        var y = nodes.Select(Cubic).ToArray();
        foreach (double at in new[] { 0.1, 0.6, 1.2, 1.9 })
            Assert.True((PlanarAdaptiveSweep.PredictSeriesAt(nodes, y, at, PlanarInterpolant.CubicSpline) - Cubic(at)).Magnitude < 1e-13);

        // Three nodes have one condition too few for a cubic, and take the parabola.
        static Complex Parabola(double x) => new(1 - x + x * x, 2 * x * x);
        double[] three = [0, 0.4, 1];
        Assert.True((PlanarAdaptiveSweep.PredictSeriesAt(three, [.. three.Select(Parabola)], 0.7, PlanarInterpolant.CubicSpline)
                     - Parabola(0.7)).Magnitude < 1e-13);
    }
}

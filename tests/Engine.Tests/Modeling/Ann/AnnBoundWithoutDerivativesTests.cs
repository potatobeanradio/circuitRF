using CircuitRF.Core.Devices.Composed;
using CircuitRF.Engine.Modeling.Ann;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Modeling.Ann;

/// <summary>
/// A bound on a slope holds with no derivative data to scale it — the current fit's gm floor, on a drain current trained on
/// I–V values alone. The slope is then measured against the values' span per input span.
/// </summary>
public sealed class AnnBoundWithoutDerivativesTests(ITestOutputHelper output)
{
    [Fact]
    public void ASlopeFloor_HoldsAgainstValuesThatFall()
    {
        // Values falling along a over part of the span; the floor asks for ∂f/∂a ≥ 0 everywhere.
        static double F(double a, double b) => Math.Sin(3 * a) * (1 + b);
        var xs = AnnTestData.Scatter(200, 5, (-1.0, 1.0), (0.0, 1.0));
        var values = new AnnValueData(xs, [.. xs.Select(p => F(p[0], p[1]))]);
        var floor = new AnnBoundData(xs, [0], [[1.0]], [.. xs.Select(_ => new[] { 0.0 })]);
        var settings = new AnnTrainingSettings { Restarts = 1 };

        double MinSlope(AnnTrainingProblem problem)
        {
            var net = AnnTrainer.Train(problem, settings).Network;
            var g = new double[2];
            return xs.Min(p => { net.Evaluate(p, g); return g[0]; });
        }
        double free = MinSlope(new AnnTrainingProblem(2) { Values = values });
        double held = MinSlope(new AnnTrainingProblem(2) { Values = values, Bounds = floor });
        output.WriteLine($"smallest slope: {free:G3} free, {held:G3} with the floor");
        Assert.True(free < -2.0);     // the data's own: −3·cos(3a)·(1+b) reaches −6
        Assert.True(held > -0.1, $"held {held:G3}");
    }
}

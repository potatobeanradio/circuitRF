using CircuitRF.Core.Devices.Composed;
using CircuitRF.Engine.Modeling.Ann;
using CircuitRF.Engine.Optimization;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Modeling.Ann;

/// <summary><see cref="AnnTrainingProblem.ZeroAt"/>: the network is trained as <c>f(x) − f(x with one input held)</c>, the
/// function a constituent with <c>ZeroAt</c> evaluates — the exact weight-gradient of that loss, and a fit through it.</summary>
public sealed class AnnZeroedTrainingTests(ITestOutputHelper output)
{
    [Fact]
    public void TheZeroedWeightGradient_EqualsAFiniteDifference()
    {
        var rng = new SplitMix64(7);
        double[] R() => [2 * rng.NextDouble() - 1, 2 * rng.NextDouble() - 1, 2 * rng.NextDouble() - 1];
        double[] Held(double[] x) { var h = (double[])x.Clone(); h[1] = -0.4; return h; }
        var points = new List<AnnTrainingPoint>();
        for (int k = 0; k < 4; k++)
        {
            var x = R();
            points.Add(AnnTrainingPoint.Value(x, 0.3 + rng.NextDouble(), rng.NextDouble()) with { XZero = Held(x), ZeroInput = 1 });
        }
        for (int k = 0; k < 4; k++)   // one direction along the held input, which the held point does not see
        {
            var x = R();
            points.Add(new AnnTrainingPoint(x, 0.4, 0.1, [0, 1, 2], [0.7, 1.3, 0.5], [1.1, 0.4, 0.9], [rng.NextDouble(), -rng.NextDouble(), 0.2])
                       { XZero = Held(x), ZeroInput = 1 });
        }
        for (int k = 0; k < 2; k++)
        {
            var x = R();
            points.Add(new AnnTrainingPoint(x, 0.0, 0.0, [0, 1], [0.0, 0.0], [1.2, 0.8], [0.0, 0.0])
            {
                Bound = [[1.0, 1.0], [0.0, -1.0]], BoundLower = [5.0, 5.0], BoundCoef = 0.6, XZero = Held(x), ZeroInput = 1,
            });
        }
        points.Add(AnnTrainingPoint.Value(R(), 0.5, 0.3));   // an ordinary point beside them

        foreach (var activation in new[] { AnnActivation.Tanh, AnnActivation.Sigmoid })
        {
            var obj = new AnnObjective([3, 4, 3, 1], activation, [.. points], l2: 0.01, parallel: false);
            var p = obj.Initial(new SplitMix64(9));
            for (int i = 0; i < p.Length; i++) p[i] += 0.3 * (rng.NextDouble() - 0.5);
            var grad = new double[p.Length];
            obj.Evaluate(p, grad);

            const double h = 1e-5;
            double worst = 0.0, scale = grad.Max(Math.Abs);
            for (int i = 0; i < p.Length; i++)
            {
                double keep = p[i];
                p[i] = keep + h; double up = obj.Evaluate(p, null);
                p[i] = keep - h; double down = obj.Evaluate(p, null);
                p[i] = keep;
                worst = Math.Max(worst, Math.Abs((up - down) / (2 * h) - grad[i]));
            }
            output.WriteLine($"{activation}: worst |adjoint − FD| / max|gradient| = {worst / scale:E2}");
            Assert.True(worst / scale < 1e-6, $"{activation}: {worst / scale:E2}");
        }
    }

    [Fact]
    public void ZeroedTraining_FitsAFunctionZeroOnTheLine_AndIsExactlyZeroThere()
    {
        // A channel-like current, zero at b = 0, trained on scattered values; the line itself carries no data point.
        static double F(double a, double b) => Math.Tanh(1.5 * b) * (1.2 + Math.Tanh(a)) + 0.05 * a * b;
        var xs = AnnTestData.Scatter(300, 13, (-1.5, 1.5), (0.05, 2.0));
        var problem = new AnnTrainingProblem(2)
        {
            Values = new AnnValueData(xs, [.. xs.Select(p => F(p[0], p[1]))]),
            ZeroAt = new AnnZero(1, 0.0),
        };
        var result = AnnTrainer.Train(problem, new AnnTrainingSettings { Restarts = 1 });
        var g = new ZeroedOutput(result.Network, 1, 0.0);

        var grad = new double[2];
        double worst = 0, range = 0;
        for (double a = -1.5; a <= 1.5; a += 0.25)
        {
            Assert.Equal(0.0, g.Evaluate([a, 0.0], grad));
            for (double b = 0.1; b <= 2.0; b += 0.3)
            {
                worst = Math.Max(worst, Math.Abs(g.Evaluate([a, b], grad) - F(a, b)));
                range = Math.Max(range, Math.Abs(F(a, b)));
            }
        }
        output.WriteLine($"worst error {worst:E3} of {range:G3}; reported held-out {result.Values!.HeldOutRelative:P3}");
        Assert.True(worst < 0.02 * range, $"worst error {worst:E3}");
        Assert.True(result.Values.TrainRelative < 0.01);   // the reported error is of the zeroed function, not of f
    }
}

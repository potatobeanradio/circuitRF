using CircuitRF.Core.Devices.Composed;
using CircuitRF.Engine.Modeling.Ann;
using CircuitRF.Engine.Optimization;
using Xunit;

namespace CircuitRF.Engine.Tests.Modeling.Ann;

/// <summary>The trainer's finishing stage: its normal equations are the loss's own, and it lowers the loss, reproducibly.</summary>
public sealed class AnnFinishTests
{
    [Fact]
    public void TheNormalEquations_GiveTheLossAndHalfItsGradient_ForValuesDerivativesBoundsAndAZeroedPoint()
    {
        var pts = AnnTestData.Scatter(300, 5, (-1, 1), (-1, 1)).Select((x, k) => (k % 3) switch
        {
            0 => AnnTrainingPoint.Value(x, 0.01, Math.Sin(2 * x[0]) * x[1]),
            1 => new AnnTrainingPoint(x, 0, 0, [0, 1], [0.02, 0.01], [1.5, 0.5], [x[1], -x[0]]) { XZero = [x[0], 0.0], ZeroInput = 1 },
            _ => new AnnTrainingPoint(x, 0, 0, [0, 1], [0, 0], [1, 1], [0, 0]) { Bound = [[1, 0], [0.5, 1]], BoundLower = [0.3, 0.2], BoundCoef = 0.05 },
        }).ToArray();
        var objective = new AnnObjective([2, 6, 5, 1], AnnActivation.Tanh, pts, 1e-3, parallel: false);
        var p = objective.Initial(new SplitMix64(3));
        int n = objective.ParameterCount;
        double[] gradient = new double[n], jtj = new double[n * n], jtr = new double[n];

        double loss = objective.Evaluate(p, gradient);
        double normal = objective.Normal(p, jtj, jtr);

        Assert.Equal(loss, normal, 1e-12 * loss);
        double largest = gradient.Max(Math.Abs);
        for (int i = 0; i < n; i++) Assert.Equal(gradient[i], 2 * jtr[i], 1e-11 * largest);
    }

    [Fact]
    public void Finishing_LowersTheErrorIterationsLeave_AndGivesTheSameWeightsOnEveryThreadCount()
    {
        // A knee a hundredth of the axis wide, over three inputs: slow for L-BFGS.
        var xs = AnnTestData.Scatter(1500, 11, (-1, 1), (0, 100), (-1, 1));
        var problem = new AnnTrainingProblem(3)
        {
            Values = new AnnValueData(xs, [.. xs.Select(x => (1 + Math.Tanh(2 * x[0] + 0.5 * x[2])) * Math.Tanh(x[1] / 3))]),
        };
        AnnTrainingResult Train(int finish, bool parallel) => AnnTrainer.Train(problem,
            new() { Hidden = [8, 8], MaxIterations = 300, Restarts = 1, HeldOutFraction = 0.1, FinishSteps = finish, Parallel = parallel });

        var plain = Train(0, true);
        var finished = Train(60, true);
        var serial = Train(60, false);

        Assert.Equal(0, plain.FinishSteps);
        Assert.InRange(finished.FinishSteps, 1, 60);
        Assert.True(finished.Values!.HeldOutRms < 0.5 * plain.Values!.HeldOutRms, $"{finished.Values.HeldOutRms} after, {plain.Values.HeldOutRms} before");
        Assert.Equal(serial.Weights.SelectMany(w => w.Cast<double>()), finished.Weights.SelectMany(w => w.Cast<double>()));
    }
}

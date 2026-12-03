// A frequency sampler that solves where two models of S(f) disagree.
//
// Bisection (PlanarSolve.Run's adaptive branch) spends one confirming solve on every final interval
// and needs several nodes per resonance for its local per-entry spline. This sampler fits ONE
// vector-valued AAA model to every solved point and asks a second model where it disagrees; the
// largest disagreement over the unsolved grid is where the next solve goes.
//
// The stopping criterion is still an ERROR on solved S, never a fit residual (PlanarAdaptiveSweep's
// header): disagreement decides WHERE, never WHEN. The stop needs solved points that agreed with the
// prediction made without them — the last m solves each — plus a disagreement below the tolerance
// everywhere unsolved.
//
// The never-add property holds structurally: the only thing this file can return is an index of the
// grid it was given.
//
// Defaults are the variant chosen by replaying samplers offline on dense solved sweeps of thirteen
// example layouts (tools/SweepReplay): AAA published, the cubic spline as the second model, 3 seeds,
// m = 2. It was the only family with no failed stop claim at 1e-2, 1e-3 and 1e-4, and it never needed
// more solves than bisection on any of them.
//
// Pure: no solve, no clock. The caller owns the loop; this owns the decision.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>The second model the primary AAA fit is compared with to decide where to solve next.</summary>
public enum PlanarSecondModel
{
    /// <summary>The same AAA fit capped one degree lower.</summary>
    AaaLowerDegree,

    /// <summary>The same AAA fit without the most recent solve.</summary>
    AaaLeaveOutLast,

    /// <summary>Today's per-entry natural cubic spline over the solved points.</summary>
    Spline,
}

/// <summary>Why <see cref="PlanarRationalSampler.Next"/> said stop, or <see cref="None"/> when it did not.</summary>
public enum PlanarSamplerStop
{
    None,

    /// <summary>The last m solves agreed with their predictions and the models agree everywhere unsolved.</summary>
    Converged,

    /// <summary>Every grid point is solved.</summary>
    Exhausted,

    /// <summary><see cref="PlanarRationalSettings.MaxSolves"/> reached; the tolerance was not shown to be met.</summary>
    Budget,
}

/// <param name="Tolerance">Absolute |ΔS|, as in <see cref="PlanarAdaptiveSettings.Tolerance"/>. Both tests are strict
/// (&lt;), so a tolerance of 0 solves every point.</param>
/// <param name="InitialPoints">Seeds, by <see cref="PlanarAdaptiveSweep.SeedIndices"/>: ends and evenly spaced by index.</param>
/// <param name="Second">The model the primary is compared with.</param>
/// <param name="Agree">m: how many of the latest solves must each have agreed with the prediction made without them.</param>
/// <param name="MaxSolves">Hard ceiling, same meaning as <see cref="PlanarAdaptiveSettings.MaxSolves"/>.</param>
/// <param name="FitFraction">AAA's relative fit tolerance is this fraction of <paramref name="Tolerance"/>: fitting the
/// nodes much tighter than the error asked for only fits the solver's noise.</param>
public sealed record PlanarRationalSettings(
    double            Tolerance     = 1e-3,
    int               InitialPoints = 3,
    PlanarSecondModel Second        = PlanarSecondModel.Spline,
    int               Agree         = 2,
    int               MaxSolves     = int.MaxValue,
    double            FitFraction   = 0.1);

/// <summary>One decision: the next grid index to solve, or a stop with its reason.</summary>
/// <param name="Next">Grid index to solve next; −1 with a stop.</param>
/// <param name="Disagreement">Largest |ΔS| between the two models over the unsolved grid (0 before the seeds are in).</param>
/// <param name="AgreedRun">How many of the latest post-seed solves agreed, counting back from the newest.</param>
public readonly record struct PlanarSamplerDecision(
    int Next, PlanarSamplerStop Stop, double Disagreement, int AgreedRun);

public static class PlanarRationalSampler
{
    /// <summary>
    /// The next decision. <paramref name="solved"/> lists grid indices IN SOLVE ORDER and
    /// <paramref name="values"/> their S, one each; the order is what "the prediction made without
    /// it" refers to. The seeds come out of this call first, in ascending index order.
    /// </summary>
    public static PlanarSamplerDecision Next(
        IReadOnlyList<double> grid, IReadOnlyList<int> solved, IReadOnlyList<Mat<Complex>> values,
        PlanarRationalSettings st)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(solved);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(st);
        if (solved.Count != values.Count) throw new ArgumentException("one value per solved index", nameof(values));
        var isSolved = new bool[grid.Count];
        foreach (int i in solved)
        {
            if (i < 0 || i >= grid.Count) throw new ArgumentOutOfRangeException(nameof(solved), i, "not a grid index");
            if (isSolved[i]) throw new ArgumentException($"index {i} solved twice", nameof(solved));
            isSolved[i] = true;
        }

        int budget = Math.Min(Math.Max(st.MaxSolves, 2), grid.Count);
        if (solved.Count >= grid.Count) return new(-1, PlanarSamplerStop.Exhausted, 0, 0);
        if (solved.Count >= budget) return new(-1, PlanarSamplerStop.Budget, double.NaN, 0);

        var seeds = PlanarAdaptiveSweep.SeedIndices(grid.Count, st.InitialPoints);
        foreach (int s in seeds)
            if (!isSolved[s]) return new(s, PlanarSamplerStop.None, 0, 0);

        double fitTol = st.FitFraction * st.Tolerance;
        var nodes = solved.Select(i => grid[i]).ToArray();

        // ── where next: the two models over the unsolved grid ────────────────────────────────────
        var primary = PlanarAaa.FitMatrices(nodes, values, fitTol);
        Func<double, Mat<Complex>> second = st.Second switch
        {
            PlanarSecondModel.AaaLowerDegree => MatrixOf(
                PlanarAaa.FitMatrices(nodes, values, fitTol, Math.Max(0, primary.Degree - 1)), values),
            PlanarSecondModel.AaaLeaveOutLast => MatrixOf(
                PlanarAaa.FitMatrices(nodes[..^1], values.Take(values.Count - 1).ToArray(), fitTol), values),
            _ => SplineOf(nodes, values),
        };

        int next = -1;
        double worst = -1;
        for (int i = 0; i < grid.Count; i++)
        {
            if (isSolved[i]) continue;
            double d = PlanarAdaptiveSweep.WorstAbsDiff(primary.EvaluateMatrix(grid[i], values), second(grid[i]));
            if (d > worst) { worst = d; next = i; }
        }

        // ── when to stop: the latest m solves each agreed with the prediction made without them ──
        var seedSet = seeds.ToHashSet();
        int agreed = 0;
        for (int p = solved.Count - 1; p >= 0 && agreed < st.Agree; p--)
        {
            if (seedSet.Contains(solved[p])) break;
            if (!(PredictionError(nodes, values, p, fitTol) < st.Tolerance)) break;
            agreed++;
        }

        if (agreed >= st.Agree && worst < st.Tolerance)
            return new(-1, PlanarSamplerStop.Converged, worst, agreed);
        return new(next, PlanarSamplerStop.None, worst, agreed);
    }

    /// <summary>|ΔS| between solve <paramref name="p"/> and the primary model fitted to the solves before it.</summary>
    public static double PredictionError(
        IReadOnlyList<double> nodes, IReadOnlyList<Mat<Complex>> values, int p, double fitTol)
    {
        var prior = values.Take(p).ToArray();
        var before = PlanarAaa.FitMatrices(nodes.Take(p).ToArray(), prior, fitTol);
        return PlanarAdaptiveSweep.WorstAbsDiff(values[p], before.EvaluateMatrix(nodes[p], prior));
    }

    /// <summary>
    /// The stop's own evidence, an ERROR: the largest |ΔS| between each of the latest m post-seed solves
    /// and the AAA prediction made without it, and the grid index it was at (−1 before any post-seed solve).
    /// </summary>
    public static (double Error, int Index) LatestError(
        IReadOnlyList<double> grid, IReadOnlyList<int> solved, IReadOnlyList<Mat<Complex>> values,
        PlanarRationalSettings st)
    {
        var seeds = PlanarAdaptiveSweep.SeedIndices(grid.Count, st.InitialPoints).ToHashSet();
        var nodes = solved.Select(i => grid[i]).ToArray();
        double worst = 0;
        int at = -1;
        for (int p = solved.Count - 1, n = 0; p >= 0 && n < st.Agree && !seeds.Contains(solved[p]); p--, n++)
        {
            double e = PredictionError(nodes, values, p, st.FitFraction * st.Tolerance);
            if (at < 0 || e > worst) { worst = e; at = solved[p]; }
        }
        return (worst, at);
    }

    /// <summary>The published model: each solved index returns its own matrix, every other point the primary fit.</summary>
    public static Mat<Complex>[] Model(
        IReadOnlyList<double> grid, IReadOnlyList<int> solved, IReadOnlyList<Mat<Complex>> values,
        PlanarRationalSettings st)
        => PlanarAdaptiveSweep.Model(solved.Select(i => grid[i]).ToArray(), values, grid,
                                     PlanarInterpolant.Aaa, st.FitFraction * st.Tolerance);

    private static Func<double, Mat<Complex>> MatrixOf(PlanarAaa aaa, IReadOnlyList<Mat<Complex>> like)
        => f => aaa.EvaluateMatrix(f, like);

    private static Func<double, Mat<Complex>> SplineOf(double[] nodes, IReadOnlyList<Mat<Complex>> values)
    {
        var order = Enumerable.Range(0, nodes.Length).OrderBy(k => nodes[k]).ToArray();
        var x = order.Select(k => nodes[k]).ToArray();
        var v = order.Select(k => values[k]).ToArray();
        return f => PlanarAdaptiveSweep.PredictAt(x, v, f, PlanarInterpolant.CubicSpline);
    }
}

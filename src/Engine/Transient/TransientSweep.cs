using System.Numerics;
using RfCore.Data;

namespace CircuitRF.Engine.Transient;

/// <summary>
/// The points of a sweep around a transient put on one shape when the step floor stopped some of them. Such a run keeps its output
/// up to the time it stopped, so its time axis is the first part of a finished point's, and the points could not be stacked.
/// </summary>
internal static class TransientSweep
{
    /// <summary>The indices of the points that stopped before Stop (in a nested sweep, that hold a run that did).</summary>
    public static List<int> Stopped(IReadOnlyList<DataSet> points) =>
        [.. Enumerable.Range(0, points.Count).Where(i =>
            points[i].Contains(TransientRunner.StoppedCube) && points[i][TransientRunner.StoppedCube].RealValues.Any(double.IsFinite))];

    /// <summary>
    /// <paramref name="points"/> with every cube of one shape: a stopped point is NaN past the time it stopped, and
    /// <see cref="TransientRunner.StoppedCube"/> is NaN where the run reached Stop. A cube whose shorter axis is not the start of the
    /// longer one (a spectrum of a shorter record) holds no comparable values, so it is all NaN at the stopped point. Unchanged
    /// when no point stopped.
    /// </summary>
    public static List<DataSet> Align(List<DataSet> points)
    {
        var stopped = Stopped(points).ToHashSet();
        if (stopped.Count == 0) return points;

        var names = new List<string>();
        foreach (var ds in points)
            foreach (string name in ds.Cubes.Keys)
                if (!names.Contains(name)) names.Add(name);

        var result = points.Select(_ => new DataSet()).ToList();
        foreach (string name in names)
        {
            // metadata is not stacked: each point keeps its own
            if (name.StartsWith("__", StringComparison.Ordinal))
            {
                for (int i = 0; i < points.Count; i++) if (points[i].Contains(name)) result[i].Add(name, points[i][name]);
                continue;
            }
            var having = Enumerable.Range(0, points.Count).Where(i => points[i].Contains(name)).ToList();
            var cubes = having.ToDictionary(i => i, i => points[i][name]);
            var axes = CommonAxes([.. cubes.Values]);
            // no common axes: the shape of a point that finished, else of the longest one
            var reference = cubes[having.Where(i => !stopped.Contains(i)).Concat(having.OrderByDescending(i => cubes[i].BufferLength)).First()];
            for (int i = 0; i < points.Count; i++)
            {
                DataCube? own = cubes.GetValueOrDefault(i);
                DataCube cube =
                    own is null ? Filled([.. axes ?? [.. reference.Axes]], reference)
                    : axes is not null ? Extended(own, axes)
                    : stopped.Contains(i) && !SameShape(own, reference) ? Filled([.. reference.Axes], reference)
                    : own;
                result[i].Add(name, cube);
            }
        }
        return result;
    }

    /// <summary>The longest axis of each dimension, when every other point's is the start of it; null when one is not.</summary>
    private static Axis[]? CommonAxes(IReadOnlyList<DataCube> cubes)
    {
        var first = cubes[0];
        if (cubes.Any(c => c.Rank != first.Rank || c.DataKind != first.DataKind)) return null;
        var axes = new Axis[first.Rank];
        for (int d = 0; d < first.Rank; d++)
        {
            var longest = cubes.Select(c => c.Axes[d]).MaxBy(a => a.Length)!;
            foreach (var c in cubes)
                if (c.Axes[d].Length != longest.Length && !IsStartOf(c.Axes[d], longest)) return null;
            axes[d] = longest;
        }
        return axes;
    }

    private static bool IsStartOf(Axis part, Axis whole)
    {
        if (part.Labels is not null || whole.Labels is not null) return false;
        double tol = 1e-9 * Math.Abs(whole.Values[^1] - whole.Values[0]);
        for (int i = 0; i < part.Length; i++) if (!(Math.Abs(part.Values[i] - whole.Values[i]) <= tol)) return false;
        return true;
    }

    private static bool SameShape(DataCube a, DataCube b) =>
        a.Rank == b.Rank && a.DataKind == b.DataKind && a.Axes.Zip(b.Axes).All(p => p.First.Length == p.Second.Length);

    private static DataCube Filled(Axis[] axes, DataCube like)
    {
        int n = axes.Aggregate(1, (t, a) => t * a.Length);
        return like.DataKind == DataKind.Complex
            ? new DataCube(axes, Enumerable.Repeat(new Complex(double.NaN, double.NaN), n).ToArray()) { Unit = like.Unit }
            : new DataCube(axes, Enumerable.Repeat(double.NaN, n).ToArray()) { Unit = like.Unit };
    }

    /// <summary><paramref name="cube"/> on the longer <paramref name="axes"/>, NaN past its own end.</summary>
    private static DataCube Extended(DataCube cube, Axis[] axes)
    {
        int rank = axes.Length;
        if (Enumerable.Range(0, rank).All(d => axes[d].Length == cube.Axes[d].Length)) return cube;

        int total = axes.Aggregate(1, (t, a) => t * a.Length);
        var re = cube.DataKind == DataKind.Real ? cube.RealValues : null;
        var cx = cube.DataKind == DataKind.Complex ? cube.ComplexValues : null;
        var reOut = re is null ? null : Enumerable.Repeat(double.NaN, total).ToArray();
        var cxOut = cx is null ? null : Enumerable.Repeat(new Complex(double.NaN, double.NaN), total).ToArray();
        var at = new int[rank];
        for (int s = 0, n = cube.BufferLength; s < n; s++)
        {
            int t = 0;
            for (int d = 0; d < rank; d++) t = t * axes[d].Length + at[d];
            if (re is not null) reOut![t] = re[s]; else cxOut![t] = cx![s];
            for (int d = rank - 1; d >= 0 && ++at[d] == cube.Axes[d].Length; d--) at[d] = 0;
        }
        return reOut is not null ? new DataCube(axes, reOut) { Unit = cube.Unit } : new DataCube(axes, cxOut!) { Unit = cube.Unit };
    }
}

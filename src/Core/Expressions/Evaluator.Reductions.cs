using System.Globalization;
using RfCore.Data;

namespace CircuitRF.Core.Expressions;

/// <summary>
/// Reductions over one axis of a cube (docs/design/measurements.md "Reductions over an axis"): the band worst cases
/// <c>max_over</c>/<c>min_over</c>, and the statistics of a sample — <c>mean_over</c>, <c>std_over</c>,
/// <c>median_over</c>, <c>pctl_over</c>, <c>skew_over</c>, <c>kurt_over</c>, <c>yield_over</c>, <c>cpk</c>,
/// <c>sigma_to</c> — plus four that build a new axis: <c>histogram</c>, <c>cdf</c>, <c>normq</c> and <c>yield_sens</c>.
///
/// <para><b>One operand rule.</b> <c>f(x [, fixed…] [, lo, hi] [, "axis"])</c>: the axis defaults to <c>trial</c>
/// (a Monte Carlo run's, docs/design/yield.md §8), then <c>freq</c>, then a rank-1 cube's only axis; a range keeps
/// the points whose axis value lies in [lo, hi]. The axis is reduced away and every other axis is kept, so a swept
/// run gives one value per point.</para>
///
/// <para><b>NaN.</b> The statistics skip a NaN — over trials it is a trial with no value — while
/// <c>max_over</c>/<c>min_over</c> propagate it, so a bad grid point in a band is never hidden (SampleStatistics).</para>
///
/// <para><b>Companions.</b> A function that builds an axis has more to say than one cube holds: the bin width of a
/// histogram, the trial count per bin of a yield sensitivity. It leaves them in <see cref="TakeCompanions"/>, and the
/// measurement evaluator stores each beside the measurement as <c>&lt;name&gt;:&lt;companion&gt;</c>.</para>
/// </summary>
public sealed partial class Evaluator
{
    /// <summary>The axis a Monte Carlo or yield run stacks its trials on, and the reductions' default.</summary>
    public const string TrialAxis = "trial";

    /// <summary>Every function here: each reads a WHOLE cube along one axis, so an expression calling one cannot be
    /// evaluated a sample at a time — a trace expression evaluates it once over the cubes it names (YA-5 R-ya5-6).</summary>
    public static IReadOnlySet<string> AxisFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "max_over", "min_over", "mean_over", "std_over", "median_over", "pctl_over", "skew_over", "kurt_over",
        "yield_over", "cpk", "sigma_to", "histogram", "cdf", "normq", "yield_sens", "unwrap", "deriv",
        "value_at", "outage_over",
        "waveform",   // a spectrum along its harmonic/mixIndex axis, as a waveform (Evaluator.Waveform.cs)
        "impulse", "step", "tdr", "timegate",   // S-parameter data along freq, in time (Evaluator.SParamTime.cs)
    };

    /// <summary>Whether <paramref name="expression"/> calls one of <see cref="AxisFunctions"/> — a name followed by
    /// <c>(</c>, not part of a longer identifier.</summary>
    public static bool CallsAxisFunction(string expression)
        => CallsAny(expression, n => AxisFunctions.Contains(n) || TimeDomainFunctions.Contains(n));

    /// <summary>Whether <paramref name="expression"/> calls a network metric, a noise function or a circle function
    /// (Evaluator.Network.cs, Evaluator.Circles.cs): each reads a whole S cube and the analysis it came from, so a trace
    /// evaluates it once over the cubes rather than one sample at a time.</summary>
    public static bool CallsNetworkFunction(string expression)
        => CallsAny(expression, n => IsNetworkBuiltin(n) || IsCircleBuiltin(n));

    private static bool CallsAny(string expression, Func<string, bool> named)
    {
        for (int i = 0; i < expression.Length; i++)
        {
            if (!(char.IsLetter(expression[i]) || expression[i] == '_') || (i > 0 && IsNamePart(expression[i - 1]))) continue;
            int end = i;
            while (end < expression.Length && IsNamePart(expression[end])) end++;
            int open = end;
            while (open < expression.Length && expression[open] == ' ') open++;
            if (open < expression.Length && expression[open] == '(' && named(expression[i..end])) return true;
            i = end;
        }
        return false;

        static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or ':';
    }

    private Dictionary<string, DataCube>? _companions;

    /// <summary>The companions the last axis-building call left (<c>width</c>, <c>count</c>), cleared by taking.</summary>
    public IReadOnlyDictionary<string, DataCube> TakeCompanions()
    {
        var c = _companions ?? [];
        _companions = null;
        return c;
    }

    // ── The band worst cases ───────────────────────────────────────────────────────

    /// <summary>
    /// <c>max_over(x [, lo, hi] [, "axis"])</c> / <c>min_over(…)</c>: the largest (smallest) value of a REAL quantity
    /// over the points of one axis whose values lie in <c>[lo, hi]</c>, inclusive to a relative 1e-9 so a band edge
    /// that IS a grid point is inside it. A complex cube is refused (complex numbers have no order); a range holding
    /// no grid point is refused with the axis's extent, because an empty band in a spec check is a mistyped limit. A
    /// NaN in the band propagates.
    /// </summary>
    private Value EvalReduceOver(CallExpr cl, Scope scope, string name, bool max)
    {
        var (cube, axis, lo, hi) = ReduceOperand(cl, scope, name, 0, out _);
        return ReduceAlong(cube, axis, lo, hi, name, cube.Unit,
                           max ? xs => xs.Aggregate(Math.Max) : xs => xs.Aggregate(Math.Min));
    }

    // ── One point, by its value ──────────────────────────────────────────────────────────

    /// <summary>
    /// <c>value_at(x, v [, "axis"])</c>: x at the point whose axis value is <c>v</c>, read straight off the grid when
    /// <c>v</c> is a grid point and interpolated linearly between the two either side of it when it is not. The axis
    /// defaults to <c>freq</c>, then <c>time</c> (a transient's waveform), then a rank-1 cube's only axis. Every other axis is kept, so a swept run gives one
    /// value per sweep point; real and complex values alike (a complex one is interpolated as a complex number).
    /// </summary>
    /// <remarks>
    /// <c>at</c>'s companion. <c>at(x, "freq", 19)</c> names a POSITION, which means something else as soon as the
    /// sweep changes; <c>value_at(x, 2.45GHz)</c> means 2.45 GHz on any grid that reaches it. A value outside the
    /// axis is refused with the axis's extent — extrapolating a measurement past the data is a wrong number that
    /// looks right.
    /// </remarks>
    private Value EvalValueAt(CallExpr cl, Scope scope)
    {
        if (cl.Args.Length is < 2 or > 3) throw new ArityException("value_at", 2, cl.Args.Length);
        var v      = EvalExpr(cl.Args[0], scope);
        var target = EvalExpr(cl.Args[1], scope);
        if (target.Kind != ValueKind.Real)
            throw new ExpressionException(ValueAtDiagnostics.PointNotNumber());
        double t = target.AsReal();

        if (v.Kind != ValueKind.Cube)
            throw new ExpressionException(ValueAtDiagnostics.Scalar());
        var cube = v.AsCube();
        string axes = string.Join(", ", cube.Axes.Select(a => a.Name));

        string? axisName = null;
        if (cl.Args.Length == 3)
        {
            var a = EvalExpr(cl.Args[2], scope);
            axisName = a.Kind == ValueKind.String ? a.AsString() : a.ToString()!;
        }
        else if (cube.Axes.Any(a => a.Name == "freq")) axisName = "freq";
        else if (cube.Axes.Any(a => a.Name == TimeAxisName)) axisName = TimeAxisName;   // a transient's waveform (brief TRN-5)
        else if (cube.Rank == 1)                       axisName = cube.Axes[0].Name;
        else throw new ExpressionException(ValueAtDiagnostics.NoFreqAxis(axes));
        if (!cube.Axes.Any(a => a.Name == axisName))
            throw new ExpressionException(ValueAtDiagnostics.NoSuchAxis(axisName, axes));

        var xs = cube.Axis(axisName).Values;
        if (xs.Length == 0) throw new ExpressionException(ValueAtDiagnostics.EmptyAxis(axisName));

        // A grid point, to the tolerance max_over uses for a band edge.
        double tol = 1e-9 * Math.Max(Math.Abs(t), xs.Max(Math.Abs));
        for (int k = 0; k < xs.Length; k++)
            if (Math.Abs(xs[k] - t) <= tol) return Collapse(cube.At(axisName, k));

        // Between two neighbouring points, in whichever direction the axis runs.
        for (int k = 0; k + 1 < xs.Length; k++)
        {
            double x0 = xs[k], x1 = xs[k + 1];
            if (!((t > x0 && t < x1) || (t < x0 && t > x1))) continue;
            double s = (t - x0) / (x1 - x0);
            var a = cube.At(axisName, k);
            var b = cube.At(axisName, k + 1);
            if (cube.DataKind == DataKind.Complex)
            {
                var ca = a.ComplexValues; var cb = b.ComplexValues;
                var r = new System.Numerics.Complex[ca.Length];
                for (int e = 0; e < r.Length; e++) r[e] = ca[e] + (cb[e] - ca[e]) * s;
                return a.Rank == 0 ? new Value(r[0]) : new Value(new DataCube([.. a.Axes], r) { Unit = cube.Unit });
            }
            var ra = a.RealValues; var rb = b.RealValues;
            var rr = new double[ra.Length];
            for (int e = 0; e < rr.Length; e++) rr[e] = ra[e] + (rb[e] - ra[e]) * s;
            return a.Rank == 0 ? new Value(rr[0]) : new Value(new DataCube([.. a.Axes], rr) { Unit = cube.Unit });
        }

        string extent = string.Create(CultureInfo.InvariantCulture,
            $"{xs.Min():G6} to {xs.Max():G6} {cube.Axis(axisName).Unit}").TrimEnd();
        throw new ExpressionException(ValueAtDiagnostics.Outside(t, axisName, extent));

        static Value Collapse(DataCube slice)
        {
            if (slice.Rank > 0) return new Value(slice);
            return slice.DataKind == DataKind.Complex ? new Value(slice.ComplexValues[0]) : new Value(slice.RealValues[0]);
        }
    }

    // ── The statistics of a sample ───────────────────────────────────────────────────

    private Value EvalStatisticOver(CallExpr cl, Scope scope)
    {
        string name = cl.Name;
        var (cube, axis, lo, hi) = ReduceOperand(cl, scope, name, 0, out _);
        return name switch
        {
            "mean_over"   => ReduceAlong(cube, axis, lo, hi, name, cube.Unit, SampleStatistics.Mean),
            "std_over"    => ReduceAlong(cube, axis, lo, hi, name, cube.Unit, SampleStatistics.StdDev),
            "median_over" => ReduceAlong(cube, axis, lo, hi, name, cube.Unit, SampleStatistics.Median),
            "skew_over"   => ReduceAlong(cube, axis, lo, hi, name, "", SampleStatistics.Skewness),
            "kurt_over"   => ReduceAlong(cube, axis, lo, hi, name, "", SampleStatistics.ExcessKurtosis),
            _             => ReduceAlong(cube, axis, lo, hi, name, "", SampleStatistics.FractionTrue),
        };
    }

    /// <summary><c>pctl_over(x, p [, lo, hi] [, "axis"])</c> — the p-th percentile, p from 0 to 100.</summary>
    private Value EvalPercentileOver(CallExpr cl, Scope scope)
    {
        var (cube, axis, lo, hi) = ReduceOperand(cl, scope, "pctl_over", 1, out var fixedArgs);
        double p = fixedArgs[0].Kind == ValueKind.Real ? fixedArgs[0].AsReal() : double.NaN;
        if (!(p >= 0 && p <= 100))
            throw new ExpressionException("pctl_over(): the percentile must be a number from 0 to 100, e.g. pctl_over(x, 95).");
        return ReduceAlong(cube, axis, lo, hi, "pctl_over", cube.Unit, xs => SampleStatistics.Percentile(xs, p));
    }

    /// <summary>
    /// <c>outage_over(x, threshold [, lo, hi] [, "axis"])</c> — the fraction of the present values below <c>threshold</c> (brief PCH-10
    /// R-pch10-5: the outage over a drop axis), with its exact (Clopper–Pearson) 95 % binomial interval as the companions <c>lo</c> and
    /// <c>hi</c>. The axis rule is every reduction's; name a sweep over drops by its variable, e.g. <c>outage_over(p, -95, "drop")</c>.
    /// </summary>
    /// <para>A NaN value — a drop whose metric could not be read, often exactly because the receiver lost the signal — is not a
    /// value, so the fraction is over the present ones; but it is not ignored either: the interval takes it both ways, as no
    /// outage for <c>lo</c> and as an outage for <c>hi</c>, over every drop, and the measurement warns how many there were.
    /// Dropped from both counts, a metric that reads NaN in a deep fade under-counted the outage it was meant to find.</para>
    private Value EvalOutageOver(CallExpr cl, Scope scope)
    {
        var (cube, axis, lo, hi) = ReduceOperand(cl, scope, "outage_over", 1, out var fixedArgs);
        if (fixedArgs[0].Kind != ValueKind.Real)
            throw new ExpressionException("outage_over(): the threshold must be a number, e.g. outage_over(x, -95).");
        double threshold = fixedArgs[0].AsReal();
        int missing = 0;
        (int Below, int N, int Missing) Count(double[] xs)
        {
            int n = 0, below = 0, nan = 0;
            foreach (double x in xs) { if (double.IsNaN(x)) { nan++; continue; } n++; if (x < threshold) below++; }
            return (below, n, nan);
        }
        var fraction = ReduceAlong(cube, axis, lo, hi, "outage_over", "", xs =>
        {
            var (b, n, nan) = Count(xs);
            missing += nan;
            return n == 0 ? double.NaN : (double)b / n;
        });
        var low = ReduceAlong(cube, axis, lo, hi, "outage_over", "", xs => { var (b, n, nan) = Count(xs); return RfCore.Statistics.BetaFunction.BinomialInterval(b, n + nan).Low; });
        var high = ReduceAlong(cube, axis, lo, hi, "outage_over", "", xs => { var (b, n, nan) = Count(xs); return RfCore.Statistics.BetaFunction.BinomialInterval(b + nan, n + nan).High; });
        if (missing > 0)
            (_notes ??= []).Add($"outage_over(): {missing} value(s) are NaN (a drop whose metric could not be read); the fraction is over the " +
                         "values present, and the interval counts them as no outage at its low end and as outages at its high end.");
        static DataCube AsCube(Value v) => v.Kind == ValueKind.Cube ? v.AsCube() : DataCube.Scalar(v.AsReal());
        _companions = new() { ["lo"] = AsCube(low), ["hi"] = AsCube(high) };
        return fraction;
    }

    /// <summary><c>cpk(x, lo, hi [, "axis"])</c> — the process capability index; either limit may be written
    /// <c>"none"</c>, not both.</summary>
    private Value EvalCpk(CallExpr cl, Scope scope)
    {
        var (cube, axis, rlo, rhi) = ReduceOperand(cl, scope, "cpk", 2, out var limits);
        double? Limit(Value v) => v.Kind switch
        {
            ValueKind.Real   => v.AsReal(),
            ValueKind.String when v.AsString() is "" or "none" => null,
            _ => throw new ExpressionException("cpk(): a limit must be a number, or \"none\" for a one-sided specification."),
        };
        double? lo = Limit(limits[0]), hi = Limit(limits[1]);
        if (lo is null && hi is null)
            throw new ExpressionException("cpk(): give at least one limit, e.g. cpk(x, \"none\", 5).");
        return ReduceAlong(cube, axis, rlo, rhi, "cpk", "", xs => SampleStatistics.Cpk(xs, lo, hi));
    }

    /// <summary><c>sigma_to(x, limit [, "axis"])</c> — (limit − mean)/σ.</summary>
    private Value EvalSigmaTo(CallExpr cl, Scope scope)
    {
        var (cube, axis, lo, hi) = ReduceOperand(cl, scope, "sigma_to", 1, out var fixedArgs);
        if (fixedArgs[0].Kind != ValueKind.Real)
            throw new ExpressionException("sigma_to(): the limit must be a number, e.g. sigma_to(x, 14).");
        double limit = fixedArgs[0].AsReal();
        return ReduceAlong(cube, axis, lo, hi, "sigma_to", "", xs => SampleStatistics.SigmaTo(xs, limit));
    }

    // ── Functions that build an axis ────────────────────────────────────────────────────

    /// <summary><c>histogram(x, bins [, lo, hi] [, "count"|"percent"])</c> — counts (or the percent of the present
    /// values) over a <c>bin</c> axis of bin centres; companion <c>width</c>.</summary>
    private Value EvalHistogram(CallExpr cl, Scope scope)
    {
        if (cl.Args.Length is < 2 or > 5) throw new ArityException("histogram", 2, cl.Args.Length);
        var x = OneAxis(EvalExpr(cl.Args[0], scope), "histogram");
        int bins = Bins(EvalExpr(cl.Args[1], scope), "histogram");
        int rest = cl.Args.Length - 2;
        bool percent = false;
        if (rest is 1 or 3)
        {
            var mode = EvalExpr(cl.Args[^1], scope);
            string m = mode.Kind == ValueKind.String ? mode.AsString() : "";
            percent = m switch
            {
                "count"   => false,
                "percent" => true,
                _ => throw new ExpressionException("histogram(): the last argument is \"count\" or \"percent\", e.g. histogram(x, 20, \"percent\")."),
            };
        }
        double? lo = null, hi = null;
        if (rest >= 2)
        {
            var (a, b) = (EvalExpr(cl.Args[2], scope), EvalExpr(cl.Args[3], scope));
            if (a.Kind != ValueKind.Real || b.Kind != ValueKind.Real)
                throw new ExpressionException("histogram(): the range ends must be numbers, e.g. histogram(x, 20, 10, 20).");
            (lo, hi) = (a.AsReal(), b.AsReal());
        }

        var (centres, width, index) = SampleStatistics.Bin(x.RealValues, bins, lo, hi);
        var counts = new double[bins];
        foreach (int k in index) if (k >= 0) counts[k]++;
        if (percent)
        {
            // Of every value that is a number, inside the range or not — so bars outside [lo, hi] are missing
            // percent rather than the rest being rescaled to sum to 100.
            int n = SampleStatistics.Present(x.RealValues).Length;
            for (int k = 0; k < bins; k++) counts[k] = n == 0 ? double.NaN : 100.0 * counts[k] / n;
        }
        var axis = new Axis("bin", centres, x.Unit);
        _companions = new() { ["width"] = new DataCube([axis], [.. centres.Select(_ => width)]) { Unit = x.Unit } };
        return new Value(new DataCube([axis], counts) { Unit = percent ? "%" : "" });
    }

    /// <summary>The most points a <c>cdf</c> over several axes evaluates each curve at: every value present when there are
    /// no more than this, otherwise this many evenly spaced from the smallest to the largest.</summary>
    internal const int CdfGridPoints = 1024;

    /// <summary><c>cdf(x [, "axis"])</c> — the empirical CDF: the present values sorted, as a <c>value</c> axis, against the
    /// fraction of values at or below each (i/n).
    /// <para>Over several axes the trials are one of them — the named one, else the last (the innermost sweep, which is
    /// where a drop or trial sweep sits) — and the result is one CDF per point of the others, every curve evaluated on one
    /// shared <c>value</c> axis (<see cref="CdfGridPoints"/>): a family a plot draws with value along x. A distance swept
    /// around a drop sweep gives one coverage curve per distance instead of an error.</para></summary>
    private Value EvalCdf(CallExpr cl, Scope scope)
    {
        if (cl.Args.Length is < 1 or > 2) throw new ArityException("cdf", 1, cl.Args.Length);
        var v = EvalExpr(cl.Args[0], scope);
        string? named = null;
        if (cl.Args.Length == 2)
        {
            var a = EvalExpr(cl.Args[1], scope);
            named = a.Kind == ValueKind.String ? a.AsString()
                : throw new ExpressionException("cdf(): the second argument names the trials' axis, e.g. cdf(x, \"drop\").");
        }
        if (v.Kind == ValueKind.Cube && v.AsCube() is { Rank: > 1 } many)
            return CdfAlong(many, named ?? many.Axes[^1].Name);
        var x = OneAxis(v, "cdf");
        if (named is not null && x.Axes[0].Name != named)
            throw new ExpressionException($"cdf(): this value's only axis is '{x.Axes[0].Name}', not '{named}'.");
        var sorted = SampleStatistics.Present(x.RealValues);
        Array.Sort(sorted);
        if (sorted.Length == 0) throw new ExpressionException("cdf(): the value has no points that are numbers.");
        var fraction = new double[sorted.Length];
        for (int i = 0; i < sorted.Length; i++) fraction[i] = (i + 1.0) / sorted.Length;
        return new Value(new DataCube([new Axis("value", sorted, x.Unit)], fraction));
    }

    /// <summary>One empirical CDF along <paramref name="trials"/> per point of the cube's other axes, on a shared value axis.</summary>
    private static Value CdfAlong(DataCube cube, string trials)
    {
        RequireReal(cube, "cdf");
        if (!cube.Axes.Any(a => a.Name == trials))
            throw new ExpressionException($"cdf(): this value has the axes {string.Join(", ", cube.Axes.Select(a => a.Name))}; there is no '{trials}'.");
        int n = cube.Axis(trials).Length;
        var columns = new double[n][];
        IReadOnlyList<Axis> rest = [];
        for (int i = 0; i < n; i++)
        {
            var slice = cube.At(trials, i);
            columns[i] = slice.RealValues;
            if (i == 0) rest = slice.Axes;
        }
        int curves = columns[0].Length;

        var all = SampleStatistics.Present([.. columns.SelectMany(c => c)]);
        if (all.Length == 0) throw new ExpressionException("cdf(): the value has no points that are numbers.");
        Array.Sort(all);
        var distinct = all.Distinct().ToArray();
        double[] grid = distinct.Length <= CdfGridPoints
            ? distinct
            : [.. Enumerable.Range(0, CdfGridPoints).Select(g => all[0] + (all[^1] - all[0]) * g / (CdfGridPoints - 1.0))];

        var data = new double[curves * grid.Length];
        var sample = new double[n];
        for (int e = 0; e < curves; e++)
        {
            for (int i = 0; i < n; i++) sample[i] = columns[i][e];
            var present = SampleStatistics.Present(sample);
            Array.Sort(present);
            int below = 0;
            for (int g = 0; g < grid.Length; g++)
            {
                // A curve whose trials were all refused (NaN) is NaN, as the reductions leave such a slice.
                if (present.Length == 0) { data[e * grid.Length + g] = double.NaN; continue; }
                while (below < present.Length && present[below] <= grid[g]) below++;
                data[e * grid.Length + g] = (double)below / present.Length;
            }
        }
        return new Value(new DataCube([.. rest, new Axis("value", grid, cube.Unit)], data));
    }

    /// <summary><c>normq(x)</c> — the normal probability plot: the present values sorted, as a <c>value</c> axis,
    /// against the standard normal quantile of each one's plotting position (<see cref="SampleStatistics.NormalScores"/>).
    /// A Gaussian sample draws a straight line.</summary>
    private Value EvalNormq(CallExpr cl, Scope scope)
    {
        if (cl.Args.Length != 1) throw new ArityException("normq", 1, cl.Args.Length);
        var x = OneAxis(EvalExpr(cl.Args[0], scope), "normq");
        var (sorted, z) = SampleStatistics.NormalScores(x.RealValues);
        if (sorted.Length == 0) throw new ExpressionException("normq(): the value has no points that are numbers.");
        return new Value(new DataCube([new Axis("value", sorted, x.Unit)], z));
    }

    /// <summary><c>yield_sens(pass, x, bins)</c> — per bin of x, the fraction of trials that pass; companions
    /// <c>count</c> (trials in the bin) and <c>width</c>. A bin with no trial is NaN.</summary>
    private Value EvalYieldSens(CallExpr cl, Scope scope)
    {
        if (cl.Args.Length != 3) throw new ArityException("yield_sens", 3, cl.Args.Length);
        var pass = OneAxis(EvalExpr(cl.Args[0], scope), "yield_sens");
        var x    = OneAxis(EvalExpr(cl.Args[1], scope), "yield_sens");
        int bins = Bins(EvalExpr(cl.Args[2], scope), "yield_sens");
        if (pass.Axes[0].Length != x.Axes[0].Length)
            throw new ExpressionException(
                $"yield_sens(): the pass/fail value has {pass.Axes[0].Length} points and the parameter {x.Axes[0].Length}; give both over the same trials.");

        var p = pass.RealValues;
        var v = x.RealValues;
        // A trial counts only where both are present: one with no pass/fail did not take part.
        var xs = new double[v.Length];
        for (int i = 0; i < v.Length; i++) xs[i] = double.IsNaN(p[i]) ? double.NaN : v[i];
        var (centres, width, index) = SampleStatistics.Bin(xs, bins);
        var counts = new double[bins];
        var passes = new double[bins];
        for (int i = 0; i < index.Length; i++)
        {
            if (index[i] < 0) continue;
            counts[index[i]]++;
            if (p[i] != 0) passes[index[i]]++;
        }
        var fraction = new double[bins];
        for (int k = 0; k < bins; k++) fraction[k] = counts[k] == 0 ? double.NaN : passes[k] / counts[k];

        var axis = new Axis("bin", centres, x.Unit);
        _companions = new()
        {
            ["count"] = new DataCube([axis], counts),
            ["width"] = new DataCube([axis], [.. centres.Select(_ => width)]) { Unit = x.Unit },
        };
        return new Value(new DataCube([axis], fraction));
    }

    // ── Along an axis, keeping it ───────────────────────────────────────────────────────

    /// <summary>
    /// <c>unwrap(x [, "axis"])</c> — a phase in degrees continued across ±180° (GitHub discussion 27): of a complex
    /// quantity, its phase; of a real one, the value read as a phase in degrees, as <c>phase()</c> returns it. The axis
    /// defaults to <c>freq</c>, then a rank-1 cube's only axis — never to <c>trial</c>, since trials are not a sequence
    /// a phase runs along. Every other axis is kept, so a swept run unwraps each sweep point's curve on its own.
    /// </summary>
    private Value EvalUnwrap(CallExpr cl, Scope scope)
    {
        if (cl.Args.Length is < 1 or > 2) throw new ArityException("unwrap", 1, cl.Args.Length);
        var v = EvalExpr(cl.Args[0], scope);
        string? axisName = null;
        if (cl.Args.Length == 2)
        {
            var a = EvalExpr(cl.Args[1], scope);
            axisName = a.Kind == ValueKind.String ? a.AsString() : a.ToString()!;
        }

        if (v.Kind == ValueKind.Real)    return v;
        if (v.Kind == ValueKind.Complex) return new Value(v.AsComplex().Phase * (180.0 / Math.PI));
        if (v.Kind != ValueKind.Cube)
            throw new ExpressionException("unwrap(): give it a phase in degrees, or a complex quantity to take the phase of.");

        var cube = v.AsCube();
        string axes = string.Join(", ", cube.Axes.Select(x => x.Name));
        if (axisName is null)
        {
            if (cube.Axes.Any(x => x.Name == "freq")) axisName = "freq";
            else if (cube.Rank == 1)                  axisName = cube.Axes[0].Name;
            else throw new ExpressionException(
                $"unwrap(): this value has no 'freq' axis; name the axis to unwrap along as the last argument. Its axes are: {axes}.");
        }
        int dim = -1;
        for (int d = 0; d < cube.Rank; d++) if (cube.Axes[d].Name == axisName) { dim = d; break; }
        if (dim < 0) throw new ExpressionException($"unwrap(): no axis named '{axisName}'. Its axes are: {axes}.");

        bool complex = cube.DataKind == DataKind.Complex;
        double[] degrees = complex ? cube.Phase(degrees: true).RealValues : cube.RealValues;
        PhaseUnwrap.DegreesAlong(degrees, [.. cube.Axes.Select(x => x.Length)], dim);
        return new Value(new DataCube([.. cube.Axes], degrees) { Unit = complex ? "" : cube.Unit });
    }

    /// <summary>
    /// <c>deriv(y [, "axis"])</c> — the derivative of <c>y</c> along one of its axes, per unit of that axis's values (brief NZ-9:
    /// a tuning curve's slope, Kvco = <c>deriv(SW1.Fosc)</c>). Second-order differences on the interior, exact for a parabola
    /// on an uneven grid, and first-order at the two ends. The axis defaults to a rank-1 cube's only axis, then <c>freq</c>.
    /// Every other axis is kept. Real stays real, complex complex.
    /// </summary>
    private Value EvalDeriv(CallExpr cl, Scope scope)
    {
        if (cl.Args.Length is < 1 or > 2) throw new ArityException("deriv", 1, cl.Args.Length);
        var v = EvalExpr(cl.Args[0], scope);
        string? axisName = null;
        if (cl.Args.Length == 2)
        {
            var a = EvalExpr(cl.Args[1], scope);
            axisName = a.Kind == ValueKind.String ? a.AsString() : a.ToString()!;
        }
        if (v.Kind != ValueKind.Cube)
            throw new ExpressionException(Diag("expr.deriv.scalar",
                "deriv(): give it a result that runs along an axis — a swept Fosc, or a cube over freq — not a single number."));

        var cube = v.AsCube();
        string axes = string.Join(", ", cube.Axes.Select(x => x.Name));
        if (axisName is null)
        {
            if (cube.Rank == 1)                            axisName = cube.Axes[0].Name;
            else if (cube.Axes.Any(x => x.Name == "freq")) axisName = "freq";
            else throw new ExpressionException(Diag("expr.deriv.which-axis",
                "deriv(): name the axis to differentiate along as the last argument. This value's axes are: {axes}.", ("axes", axes)));
        }
        int dim = -1;
        for (int d = 0; d < cube.Rank; d++) if (cube.Axes[d].Name == axisName) { dim = d; break; }
        if (dim < 0) throw new ExpressionException(Diag("expr.deriv.no-axis",
            "deriv(): no axis named '{axis}'. Its axes are: {axes}.", ("axis", axisName), ("axes", axes)));
        var x = cube.Axes[dim].Values;
        int n = x.Length;
        if (n < 2) throw new ExpressionException(Diag("expr.deriv.one-point",
            "deriv(): the axis '{axis}' has one point, so there is no slope along it.", ("axis", axisName)));

        int stride = 1;
        for (int d = cube.Rank - 1; d > dim; d--) stride *= cube.Axes[d].Length;
        int block = stride * n;

        // Weights of y[i-1], y[i], y[i+1] at each point i.
        var w = new (double M, double Z, double P)[n];
        w[0]     = (0, -1 / (x[1] - x[0]), 1 / (x[1] - x[0]));
        w[n - 1] = (-1 / (x[n - 1] - x[n - 2]), 1 / (x[n - 1] - x[n - 2]), 0);
        for (int i = 1; i < n - 1; i++)
        {
            double h1 = x[i] - x[i - 1], h2 = x[i + 1] - x[i], den = h1 * h2 * (h1 + h2);
            w[i] = (-h2 * h2 / den, (h2 * h2 - h1 * h1) / den, h1 * h1 / den);
        }

        if (cube.DataKind == DataKind.Complex)
        {
            var y = cube.ComplexValues;
            var r = new System.Numerics.Complex[y.Length];
            for (int outer = 0; outer + block <= y.Length; outer += block)
                for (int inner = 0; inner < stride; inner++)
                    for (int i = 0; i < n; i++)
                    {
                        int at = outer + inner + i * stride;
                        r[at] = w[i].Z * y[at] + (i > 0 ? w[i].M * y[at - stride] : 0) + (i < n - 1 ? w[i].P * y[at + stride] : 0);
                    }
            return new Value(new DataCube([.. cube.Axes], r));
        }
        var yr = cube.RealValues;
        var rr = new double[yr.Length];
        for (int outer = 0; outer + block <= yr.Length; outer += block)
            for (int inner = 0; inner < stride; inner++)
                for (int i = 0; i < n; i++)
                {
                    int at = outer + inner + i * stride;
                    rr[at] = w[i].Z * yr[at] + (i > 0 ? w[i].M * yr[at - stride] : 0) + (i < n - 1 ? w[i].P * yr[at + stride] : 0);
                }
        return new Value(new DataCube([.. cube.Axes], rr));
    }

    /// <summary>A <c>deriv()</c> refusal, as a coded diagnostic's sentence.</summary>
    private static string Diag(string id, string template, params (string Name, object? Value)[] args)
        => CircuitRF.Diagnostics.Diagnostic.Create(id, CircuitRF.Diagnostics.DiagnosticSeverity.Error, template, args).Render();

    // ── The operand rule ───────────────────────────────────────────────────────────

    /// <summary>
    /// Reads <c>f(x, fixed₁ … fixedₖ [, lo, hi] [, "axis"])</c>: x as a real cube, the k fixed arguments as given,
    /// the optional range and axis. The axis defaults to <see cref="TrialAxis"/>, then <c>freq</c>, then a rank-1
    /// cube's only axis.
    /// </summary>
    private (DataCube Cube, string Axis, double? Lo, double? Hi) ReduceOperand(
        CallExpr cl, Scope scope, string name, int fixedCount, out Value[] fixedArgs)
    {
        int rest = cl.Args.Length - 1 - fixedCount;
        if (rest is < 0 or > 3) throw new ArityException(name, 1 + fixedCount, cl.Args.Length);

        var v = EvalExpr(cl.Args[0], scope);
        fixedArgs = new Value[fixedCount];
        for (int i = 0; i < fixedCount; i++) fixedArgs[i] = EvalExpr(cl.Args[1 + i], scope);

        double? lo = null, hi = null;
        int at = 1 + fixedCount;
        if (rest >= 2)
        {
            var loVal = EvalExpr(cl.Args[at], scope);
            var hiVal = EvalExpr(cl.Args[at + 1], scope);
            if (loVal.Kind != ValueKind.Real || hiVal.Kind != ValueKind.Real)
                throw new ExpressionException($"{name}(): the range ends must be numbers, e.g. {name}(x, 0.1GHz, 3GHz).");
            (lo, hi) = (loVal.AsReal(), hiVal.AsReal());
            if (lo > hi)
                throw new ExpressionException(string.Create(CultureInfo.InvariantCulture, $"{name}(): the range is empty — {lo:G6} is above {hi:G6}. Give the low end first."));
            at += 2;
        }
        string? axisName = null;
        if (rest is 1 or 3)
        {
            var a = EvalExpr(cl.Args[at], scope);
            axisName = a.Kind == ValueKind.String ? a.AsString() : a.ToString()!;
        }

        if (v.Kind != ValueKind.Cube)
            throw new ExpressionException($"{name}(): this value is a single number, so it has no axis to reduce over.");
        var cube = v.AsCube();
        if (cube.DataKind != DataKind.Real)
            throw new ExpressionException(
                $"{name}(): the values are complex, which have no order. Reduce a real quantity: dB(…), mag(…) or real(…) of it.");

        string axes = string.Join(", ", cube.Axes.Select(x => x.Name));
        if (axisName is null)
        {
            if (cube.Axes.Any(x => x.Name == TrialAxis))   axisName = TrialAxis;
            else if (cube.Axes.Any(x => x.Name == "freq")) axisName = "freq";
            else if (cube.Rank == 1)                       axisName = cube.Axes[0].Name;
            else throw new ExpressionException(
                $"{name}(): this value has no 'trial' or 'freq' axis; name the axis to reduce as the last argument. Its axes are: {axes}.");
        }
        if (!cube.Axes.Any(x => x.Name == axisName))
            throw new ExpressionException($"{name}(): no axis named '{axisName}'. Its axes are: {axes}.");
        return (cube, axisName, lo, hi);
    }

    /// <summary>
    /// Applies <paramref name="reduce"/> to the values along <paramref name="axisName"/> (those in [lo, hi] when a
    /// range is given) at every point of the other axes. A scalar when no other axis remains.
    /// </summary>
    private static Value ReduceAlong(DataCube cube, string axisName, double? lo, double? hi, string name, string unit,
                                     Func<double[], double> reduce)
    {
        var axis = cube.Axis(axisName);
        var picked = new List<int>(axis.Length);
        double tol = lo is null ? 0 : 1e-9 * Math.Max(Math.Abs(lo.Value), Math.Abs(hi!.Value));
        for (int k = 0; k < axis.Length; k++)
        {
            double x = axis.Values[k];
            if (lo is null || (x >= lo - tol && x <= hi + tol)) picked.Add(k);
        }
        if (picked.Count == 0)
        {
            if (lo is null)
                throw new ExpressionException($"{name}(): the '{axisName}' axis has no points.");
            string extent = string.Create(CultureInfo.InvariantCulture, $"{axis.Values.Min():G6} to {axis.Values.Max():G6} {axis.Unit}").TrimEnd();
            throw new ExpressionException(string.Create(CultureInfo.InvariantCulture,
                $"{name}(): no '{axisName}' point lies in [{lo:G6}, {hi:G6}]; the axis runs from {extent}."));
        }

        var columns = new double[picked.Count][];
        IReadOnlyList<Axis> rest = [];
        for (int i = 0; i < picked.Count; i++)
        {
            var slice = cube.At(axisName, picked[i]);
            columns[i] = slice.RealValues;
            if (i == 0) rest = slice.Axes;
        }
        var result = new double[columns[0].Length];
        var sample = new double[columns.Length];
        for (int e = 0; e < result.Length; e++)
        {
            for (int i = 0; i < columns.Length; i++) sample[i] = columns[i][e];
            result[e] = reduce(sample);
        }
        if (rest.Count == 0) return new Value(result[0]);
        return new Value(new DataCube([.. rest], result) { Unit = unit });
    }

    /// <summary>A real cube with exactly one axis — what a function that builds a new axis takes.</summary>
    private static DataCube OneAxis(Value v, string name)
    {
        if (v.Kind != ValueKind.Cube)
            throw new ExpressionException($"{name}(): this value is a single number; it needs a cube over one axis (the trials).");
        var cube = RequireReal(v.AsCube(), name);
        if (cube.Rank != 1)
            throw new ExpressionException(
                $"{name}(): this value has the axes {string.Join(", ", cube.Axes.Select(a => a.Name))}; reduce it to one first, e.g. max_over(x, \"freq\").");
        return cube;
    }

    /// <summary>The cube, when its values are real — what a statistic over the trials needs.</summary>
    private static DataCube RequireReal(DataCube cube, string name)
        => cube.DataKind == DataKind.Real ? cube
            : throw new ExpressionException($"{name}(): the values are complex. Take a real quantity: dB(…), mag(…) or real(…) of it.");

    private static int Bins(Value v, string name)
    {
        double b = v.Kind == ValueKind.Real ? v.AsReal() : double.NaN;
        if (!(b >= 1) || b != Math.Floor(b))
            throw new ExpressionException($"{name}(): the bin count must be a whole number of at least 1, e.g. {name}(…, 20).");
        return (int)b;
    }
}

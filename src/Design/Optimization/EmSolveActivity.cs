// ================================================================
//  EmSolveActivity.cs  —  what an optimization by EM is doing between
//  its iterations: one EM solve is minutes or hours, and until it has
//  scored the run has nothing else to say. The panel, the command line
//  and a host's run all word it from here.
// ================================================================

using System.Diagnostics;
using System.Globalization;
using CircuitRF.Diagnostics;
using CircuitRF.Engine;

namespace CircuitRF.Design.Optimization;

/// <summary>One report of an optimization by EM: the layout check before the first solve (<paramref name="Solve"/> 0), an EM
/// solve starting (no <paramref name="Progress"/>), under way, or over (<paramref name="Outcome"/>).</summary>
/// <param name="Solve">Which solve, counted from 1 over the run; every attempt counts, as it does against the budget.</param>
/// <param name="Budget">The most solves the run may make.</param>
/// <param name="What">The optimized values the solve is at, or what is being checked.</param>
/// <param name="Outcome">What the solve gave (<c>cost 0.034, 1 of 2 goals met · 1:12</c>), once it is over.</param>
public sealed record EmSolveActivity(int Solve, int Budget, string What, RunProgress? Progress = null, string? Outcome = null, bool Failed = false)
{
    /// <summary><c>EM solve 3 of at most 30 at L90 = 5.02 mm</c> — the same for all of one solve.</summary>
    public string Title => Solve == 0 ? What : $"EM solve {Solve} of at most {Budget}{(What.Length > 0 ? " at " + What : "")}";

    /// <summary>What the solver is on: <c>9.5 GHz — Green's function</c>.</summary>
    public string Stage => Progress is not { } p ? "" : p.StageDetail.Length > 0 ? $"{p.Stage} · {p.StageDetail}" : p.Stage;

    /// <summary>How far it is: <c>3 of 11 points</c>, or <c>3 points done</c> where the solver picks them itself.</summary>
    public string Points => Progress switch
    {
        { Total: > 0 } p => $"{p.Completed} of {p.Total} points",
        { Completed: > 0 } p => $"{p.Completed} point{(p.Completed == 1 ? "" : "s")} done",
        _ => "",
    };

    /// <summary>The part done, 0 to 100; null where there is no telling.</summary>
    public double? Percent => Progress is { Total: > 0 } p ? 100.0 * p.Completed / p.Total : null;

    /// <summary>One line with all of it.</summary>
    public string Text => Solve == 0 ? What + "…"
        : Outcome is { } o ? $"{Title}: {o}"
        : string.Join(" · ", new[] { $"EM solve {Solve} of at most {Budget}", Points, Stage }.Where(t => t.Length > 0));
}

/// <summary>Words one run's EM solves as they start, go on and are scored.</summary>
internal sealed class EmSolveReporter(Action<EmSolveActivity> tell, Func<int> budget)
{
    private readonly Lock _gate = new();
    private int _solves;
    private EmSolveActivity? _open;
    private Stopwatch _clock = new();

    public void Checking(string what) => tell(new EmSolveActivity(0, 0, what));

    /// <summary>A solve begins, at <paramref name="values"/>. A point that solves several geometries ends one as it starts the next.</summary>
    public IProgress<RunProgress> Started(string cell, IReadOnlyDictionary<string, string> values)
    {
        lock (_gate)
        {
            Close("solved", failed: false);
            _open = new EmSolveActivity(++_solves, budget(), At(values, cell));
            _clock = Stopwatch.StartNew();
            tell(_open);
            return new Sink(this, _open);
        }
    }

    /// <summary>The point the last solve was for is scored. Nothing when it needed no solve.</summary>
    public void Scored(bool failed, Diagnostic? error, double cost, int met, int goals)
    {
        lock (_gate)
            Close(failed ? "failed: " + (error?.Render() ?? "no result")
                         : $"cost {cost.ToString("G4", CultureInfo.InvariantCulture)}, {met} of {goals} goal{(goals == 1 ? "" : "s")} met", failed);
    }

    private void Close(string outcome, bool failed)
    {
        if (_open is not { } open) return;
        _open = null;
        var t = _clock.Elapsed;
        string took = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        tell(open with { Outcome = $"{outcome} ({took})", Failed = failed });
    }

    // Four values at most, to five figures: a line a reader takes in, not the record (the history has every digit).
    private static string At(IReadOnlyDictionary<string, string> values, string cell)
    {
        if (values.Count == 0) return cell;
        var shown = values.Take(4).Select(kv => $"{kv.Key} = " +
            (TunableValue.TryParse(kv.Value, out double n, out string unit, out _) ? TunableValue.Format(n, unit, "G5") : kv.Value));
        return string.Join(", ", shown) + (values.Count > 4 ? ", …" : "");
    }

    private sealed class Sink(EmSolveReporter owner, EmSolveActivity solve) : IProgress<RunProgress>
    {
        public void Report(RunProgress p)
        {
            lock (owner._gate)
                if (owner._open is { } open && open.Solve == solve.Solve) owner.Tell(solve with { Progress = p });
        }
    }

    private void Tell(EmSolveActivity a) => tell(a);
}

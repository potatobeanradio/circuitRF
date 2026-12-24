namespace CircuitRF.Render;

/// <summary>How finely a field is solved for a picture that follows the mouse.</summary>
/// <param name="Rows">Of the picture's grid.</param>
/// <param name="FullMesh">The conductors are cut as finely as for the finished picture.</param>
/// <param name="Cost">Time against the others of <see cref="LineFieldPace.Details"/>, on the high side for the finer ones.</param>
public sealed record LineFieldDetail(int Rows, bool FullMesh, double Cost);

/// <summary>
/// Chooses how finely to solve each field of a drag, from how long this computer took over the ones before: the finest that keeps the pictures coming.
/// The first is the coarsest there is, so that something moves at once.
/// </summary>
public sealed class LineFieldPace
{
    /// <summary>Time for one picture.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(40);

    public static readonly IReadOnlyList<LineFieldDetail> Details =
        [new(36, false, 0.4), new(60, false, 1), new(84, false, 2), new(120, false, 4), new(120, true, 10)];

    // Going finer waits for a few quick ones, or the picture would keep changing its grain
    private const int Patience = 3;

    private int _at, _quick;
    private bool _first = true;

    public LineFieldDetail Next => Details[_at];

    /// <summary>The picture asked for as <see cref="Next"/> took <paramref name="time"/>.</summary>
    public void Took(TimeSpan time)
    {
        double unit = time.TotalMilliseconds / Next.Cost;
        int fits = Enumerable.Range(0, Details.Count).LastOrDefault(i => unit * Details[i].Cost <= Budget.TotalMilliseconds);
        if (_first || fits < _at && time > 1.25 * Budget) (_at, _quick) = (fits, 0);
        else if (fits <= _at) _quick = 0;
        else if (++_quick >= Patience) (_at, _quick) = (_at + 1, 0);
        _first = false;
    }
}

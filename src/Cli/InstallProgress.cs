using System.Diagnostics;
using CircuitRF.Engine;

namespace CircuitRF.Cli;

/// <summary>
/// What <c>solver</c> says on stderr while it works: a row per step, the step's live figure at most every two seconds, and,
/// when nothing has been printed for <paramref name="quiet"/>, one row saying it is still going. Every row carries the time so
/// far. One package of a source build, a download by git, or the first answer of the Linux subsystem can each take minutes
/// without a word, and a command that says nothing for minutes reads as one that has hung.
/// </summary>
internal sealed class InstallProgress : IProgress<RunProgress>, IDisposable
{
    /// <summary>The longest silence. Below the shortest time after which a person or an agent gives a command up.</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);

    private readonly TextWriter _to;
    private readonly TimeSpan _quiet;
    private readonly Action<RunProgress>? _observer = RunHost.Observer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Stopwatch _sinceRow = Stopwatch.StartNew();
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private string _stage = "", _detail = "";
    private string? _opening;
    private bool _done;

    public InstallProgress(TextWriter? to = null, TimeSpan? quiet = null)
    {
        _to    = to ?? Console.Error;
        _quiet = quiet ?? Quiet;
        var step = TimeSpan.FromTicks(Math.Max(_quiet.Ticks / 10, TimeSpan.TicksPerMillisecond * 10));
        _timer = new Timer(_ => StillRunning(), null, step, step);
    }

    /// <summary>Names what is happening when it is not an installer's step.</summary>
    public void Say(string what)
    {
        lock (_gate)
        {
            (_stage, _detail) = (what, "");
            Row($"[circuitRF] {what}…");
        }
    }

    /// <summary>Starts the clock over, with what to print before the first step — and not at all when there is none, as for
    /// a program that is already installed.</summary>
    public void Start(string opening)
    {
        lock (_gate) { _opening = opening; _clock.Restart(); _sinceRow.Restart(); }
    }

    public void Report(RunProgress p)
    {
        _observer?.Invoke(p);
        lock (_gate)
        {
            if (_done) return;
            if (_opening is { } opening) { _opening = null; Row($"[circuitRF] {opening}"); }
            // Keyed on the stage's NAME: a step finishing moves the counter without starting anything, and a second row
            // for the same stage would read as the step having run twice.
            if (p.Stage != _stage)
            {
                (_stage, _detail) = (p.Stage, p.StageDetail);
                Row($"{(p.Total > 0 ? $"[{Math.Min(p.Completed + 1, p.Total)}/{p.Total}] " : "")}{Elapsed}  {p.Stage}");
                return;
            }
            if (p.StageDetail.Length == 0 || p.StageDetail == _detail) return;
            _detail = p.StageDetail;
            if (_sinceRow.Elapsed.TotalSeconds >= 2) Row($"      {Elapsed}  {p.StageDetail}");
        }
    }

    private void StillRunning()
    {
        lock (_gate)
            if (!_done && _stage.Length > 0 && _sinceRow.Elapsed >= _quiet)
                Row($"      {Elapsed}  still running: {(_detail.Length > 0 ? _detail : _stage)}");
    }

    private void Row(string text)
    {
        _sinceRow.Restart();
        _to.WriteLine(text);
    }

    private string Elapsed => _clock.Elapsed.TotalHours >= 1 ? _clock.Elapsed.ToString(@"h\:mm\:ss") : _clock.Elapsed.ToString(@"m\:ss");

    public void Dispose()
    {
        lock (_gate) _done = true;
        _timer.Dispose();
    }
}

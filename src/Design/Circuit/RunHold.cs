namespace CircuitRF.Design.Circuit;

/// <summary>
/// Pause, Resume and Stop for a run made in batches (the Optimizer, and Yield's runs but the corner sweep): the run asks
/// <see cref="Wait"/> between two batches, and whoever shows the run gives the orders. For a run on another computer
/// (brief-em3d-146 R-em3d146-27) the object here is told, and passes each order on through <see cref="Told"/>.
/// </summary>
public sealed class RunHold
{
    private readonly ManualResetEventSlim _go = new(true), _held = new(false);
    private volatile bool _stop;

    /// <summary>False for a run that can only be stopped early, such as an EM sweep.</summary>
    public bool CanPause { get; init; } = true;

    /// <summary>An order, as it is given: <c>pause</c>, <c>resume</c> or <c>stop</c>.</summary>
    public event Action<string>? Told;

    /// <summary>The run began (true) or ended holding.</summary>
    public event Action<bool>? HeldChanged;

    public void Pause()  { _go.Reset(); Told?.Invoke("pause"); }
    public void Resume() { _go.Set(); Told?.Invoke("resume"); }

    /// <summary>Ends the run after the batch in flight. It stays stopped until <see cref="Again"/>.</summary>
    public void Stop() { _stop = true; _go.Set(); Told?.Invoke("stop"); }

    public bool Stopped => _stop;

    /// <summary>For work that goes on after a stopped run, such as a snap.</summary>
    public void Again() => _stop = false;

    public bool IsHeld => _held.IsSet;

    /// <summary>Set while the run holds, the batch in flight done.</summary>
    public WaitHandle Held => _held.WaitHandle;

    /// <summary>Holds here while the run is paused. True: it was stopped.</summary>
    public bool Wait(CancellationToken ct)
    {
        if (!_stop && !_go.IsSet)
        {
            Holding(true);
            WaitHandle.WaitAny([_go.WaitHandle, ct.WaitHandle]);
            Holding(false);
            ct.ThrowIfCancellationRequested();
        }
        return _stop;
    }

    /// <summary>What the run says of itself, when it is somewhere else.</summary>
    internal void Holding(bool held)
    {
        if (held) _held.Set(); else _held.Reset();
        HeldChanged?.Invoke(held);
    }
}

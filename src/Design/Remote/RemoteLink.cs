using CircuitRF.Diagnostics;
using CircuitRF.Engine;

namespace CircuitRF.Design.Remote;

/// <summary>A run that cannot go on, or cannot start, on its host: the sentence to show.</summary>
public sealed class RemoteRefusalException(Diagnostic diagnostic) : Exception(diagnostic.Render())
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>
/// brief-em3d-145 D6, R-em3d145-18 — a run's connection to its host, which may come and go. Once a run has started there, a
/// connection that fails is only a pause: the question is asked again, at first within seconds and then once a minute, and at
/// once when this computer wakes. The run's row says so meanwhile.
/// </summary>
public sealed class RemoteLink(SshSession session, RunControl? control, Action<RunNote>? notes)
{
    /// <summary>How long to wait before each try; the last repeats.</summary>
    internal static IReadOnlyList<TimeSpan> Pace { get; set; } = [.. new[] { 1, 2, 5, 10, 20, 30, 60 }.Select(s => TimeSpan.FromSeconds(s))];

    private string? _label;
    private int _tries;
    private bool _told;

    public SshSession Session => session;
    public string Host => session.Name;
    public Action<RunNote>? Notes => notes;

    /// <summary>When the host last said anything.</summary>
    public DateTimeOffset LastHeard { get; private set; } = DateTimeOffset.Now;

    /// <summary>When the present outage began, or null.</summary>
    public DateTimeOffset? AwaySince { get; private set; }

    /// <summary>Asks until the host answers. Only <paramref name="ct"/> ends it.</summary>
    public SshOutput Ask(Func<CancellationToken, SshOutput> question, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var answer = question(ct);
            if (answer.Connection is not { } failure) { Heard(); return answer; }
            Away(failure, ct);
        }
    }

    /// <summary>The host said something: an outage, if there was one, is over.</summary>
    public void Heard()
    {
        LastHeard = DateTimeOffset.Now;
        _tries = 0;
        if (AwaySince is null) return;
        AwaySince = null;
        _told = false;
        if (_label is not null) control?.SetStageLabel(_label);
        _label = null;
        notes?.Invoke(new(false, $"Connected to {Host} again."));
    }

    /// <summary>The connection failed: says so, and waits before the next try.</summary>
    public void Away(SshFailure failure, CancellationToken ct)
    {
        if (AwaySince is null)
        {
            AwaySince = DateTimeOffset.Now;
            _label = control?.Stage;
            notes?.Invoke(new(false, $"The connection to {Host} was lost. The run goes on there; circuitRF is reconnecting."));
        }
        // Something only the user can put right is said once, and tried on: an agent may be given its key again.
        if (!failure.Passes && !_told) { _told = true; notes?.Invoke(new(true, failure.Sentence)); }
        control?.SetStageLabel($"Reconnecting to {Host}… (last heard {LastHeard:HH:mm})");
        var wait = Pace[Math.Min(_tries++, Pace.Count - 1)];
        var until = DateTimeOffset.Now + wait;
        var last = DateTimeOffset.Now;
        while (last < until)
        {
            if (ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(Math.Min(250, Math.Max(1, (until - last).TotalMilliseconds))))) ct.ThrowIfCancellationRequested();
            var now = DateTimeOffset.Now;
            if (now - last > Slept) { _tries = 0; return; }
            last = now;
        }
    }

    /// <summary>A pause between two looks at the clock that only a sleeping computer makes.</summary>
    internal static readonly TimeSpan Slept = TimeSpan.FromSeconds(10);
}

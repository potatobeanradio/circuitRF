using System.Globalization;

namespace CircuitRF.Design.Remote;

public enum RemoteRunState { Waiting, Running, Finished, Failed, Gone }

/// <summary>One run this computer started on a host, and how it stands there.</summary>
/// <param name="Words">The state as it is shown: "running", "waiting, 2 ahead", "failed: stopped for memory".</param>
public sealed record RemoteRunRow(RemoteRunRecord Record, RemoteRunState State, string Words, DateTimeOffset? Finished)
{
    /// <summary>How the command line names it.</summary>
    public string Id => Record.Key[..Math.Min(8, Record.Key.Length)];

    /// <summary>A circuitRF on this computer is following it now, and brings its results back itself.</summary>
    public bool Followed { get; } = Record.Followed;

    /// <summary>Whether there is something to bring back, now or when it is done.</summary>
    public bool CanCollect => State is not RemoteRunState.Gone && !Followed;
}

/// <summary>brief-em3d-145 R-em3d145-19 — the runs this computer has on a host.</summary>
public static class RemoteRuns
{
    private sealed class Block
    {
        public bool Alive, Boot;
        public string State = "";
        public long Finished;
        public readonly List<RemoteStepResult> Steps = [];
    }

    public static IReadOnlyList<RemoteRunRow>? List(SshSession session, HostStatus status, out SshFailure? failure, CancellationToken ct = default)
    {
        var mine = RemoteRunRecord.All().Where(r => r.Host.Destination == session.Host.Destination && r.Debt == RemoteDebt.None).ToList();
        failure = null;
        if (mine.Count == 0) return [];
        // Folders a changed work_folder left behind are still where their records say.
        var folders = mine.Select(r => r.Folder.Contains('/') ? r.Folder[..r.Folder.LastIndexOf('/')] : status.WorkFolder).Distinct(StringComparer.Ordinal);
        var blocks = new Dictionary<string, Block>(StringComparer.Ordinal);
        foreach (string folder in folders)
        {
            var run = session.Script("runs.sh", [folder], ct);
            if ((failure = run.Connection) is not null) return null;
            Block? b = null;
            foreach (string line in run.Text.Split('\n'))
            {
                string[] f = line.Split(' ', 2);
                if (f.Length < 2) continue;
                if (f[0] == "run")
                {
                    string[] v = f[1].Split(' ');
                    blocks[v[0]] = b = new Block { Alive = v.ElementAtOrDefault(1) == "1", Finished = Number(v.ElementAtOrDefault(3)), Boot = v.ElementAtOrDefault(4) != "0" };
                }
                else if (f[0] == "state" && b is not null) b.State = f[1].Trim();
                else if (f[0] == "step" && b is not null && f[1].Split(' ', 2) is [_, var exit]) b.Steps.Add(RemoteJob.ReadExit(exit));
            }
        }
        return [.. mine.Select(r => Row(r, blocks.GetValueOrDefault(r.Folder[(r.Folder.LastIndexOf('/') + 1)..]), status))];
    }

    private static long Number(string? text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long v) ? v : 0;

    private static RemoteRunRow Row(RemoteRunRecord r, Block? b, HostStatus status)
    {
        if (b is null)
            return new(r, RemoteRunState.Gone, $"gone: its folder was removed there, or kept for its {status.Conf.Value("keep_results_days")} days", null);
        DateTimeOffset? at = b.Finished > 0 ? status.Here(b.Finished) : null;
        if (b.Alive && b.State.StartsWith("running", StringComparison.Ordinal)) return new(r, RemoteRunState.Running, "running", null);
        if (b.Alive && b.State.StartsWith("waiting", StringComparison.Ordinal))
        {
            long ahead = Number(b.State.Split(' ').ElementAtOrDefault(1));
            return new(r, RemoteRunState.Waiting, ahead > 0 ? $"waiting, {ahead} ahead" : "waiting for room", null);
        }
        if (b.Alive && b.Steps.Count == 0 && b.State is "idle" or "parked")
            return new(r, RemoteRunState.Waiting, "sent, and not started yet: Collect starts it", null);
        // A step ended with "kill" had given what was wanted of it.
        var ended = b.Steps.Where(s => s.Why != "kill").ToList();
        if (ended.FirstOrDefault(s => !s.ByItself) is { } stopped) return new(r, RemoteRunState.Failed, "failed: " + Why(stopped.Why), at);
        if (ended.FirstOrDefault(s => s.ExitCode != 0) is { } bad) return new(r, RemoteRunState.Failed, $"failed: the solver ended with exit code {bad.ExitCode}", at);
        if (!b.Alive && (b.Steps.Count == 0 || b.State.StartsWith("running", StringComparison.Ordinal) || b.State.StartsWith("waiting", StringComparison.Ordinal)))
            return new(r, RemoteRunState.Failed, b.Boot ? "failed: it ended there without finishing" : "failed: that computer was restarted", at);
        return new(r, RemoteRunState.Finished, "finished", at);
    }

    private static string Why(string why) => why switch
    {
        "memory" => "stopped for memory", "disk" => "stopped for disk space", "unattended" => "stopped, nobody had connected to it",
        "stop" => "stopped", _ => why,
    };

    /// <summary>Stops a run if it is going and removes it from its host; here too. The connection's failure when it could not be asked:
    /// the stop is then kept and delivered later.</summary>
    public static SshFailure? Remove(RemoteRunRecord record, CancellationToken ct = default)
    {
        var failure = new SshSession(record.Host).Script("lost.sh", [record.Folder], ct).Connection;
        // The circuitRF that follows it sees it go, and forgets it itself.
        if (failure is null && record.Followed) return null;
        if (failure is null) { record.Forget(); return null; }
        (record with { Debt = RemoteDebt.Remove }).Write();
        RemoteRunRecord.DeliverStops();
        return failure;
    }

    /// <summary>R-em3d145-26 — puts a run of this account's that waits its turn behind the others.</summary>
    public static SshOutput Later(RemoteRunRecord record, CancellationToken ct = default)
        => new SshSession(record.Host).Run(["sh", record.Folder + "/order.sh", record.Folder, Guid.NewGuid().ToString("N")[..12] + "-1", "later", ""], ct: ct);

    /// <summary>The runs <paramref name="text"/> names: an id, the start of one, a setup's name, or <c>all</c>.</summary>
    public static IReadOnlyList<RemoteRunRow> Named(IReadOnlyList<RemoteRunRow> rows, string text)
        => text == "all" ? rows
         : rows.Where(r => r.Record.Key.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } byKey ? byKey
         : [.. rows.Where(r => string.Equals(r.Record.Title, text, StringComparison.OrdinalIgnoreCase))];
}

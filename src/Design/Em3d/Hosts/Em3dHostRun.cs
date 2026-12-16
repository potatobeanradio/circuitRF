// brief-em3d-145 — one 3D EM run on a remote host, whichever solver does it: the connection, the job, what is asked before it is
// sent, and one solver process run there as if it ran here. It is the only part of the remote code that knows both sides; the
// solvers' own runners are beside it.

using System.Globalization;
using System.Text;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;

namespace CircuitRF.Design.Em3d;

/// <summary>The answer to a host that is busy.</summary>
public enum RemoteAnswer { Send, RunHere, Cancel }

/// <summary>What a design sets and a host's circuitRF does not have.</summary>
public sealed record RemoteLacks(RemoteHost Host, string Version, IReadOnlyList<string> What, string Sentence);

/// <summary>A run that would wait: what to ask, in a sentence, and the figures behind it.</summary>
public sealed record RemoteBusy(RemoteHost Host, string Sentence, HostForecast Forecast);

/// <summary>Where a run goes when it does not stay here, and the questions it may have on the way.</summary>
public sealed class RemoteRunRequest(RemoteHost host)
{
    public RemoteHost Host { get; } = host;

    /// <summary>The kind of work this is, which is what its record says.</summary>
    public RemoteWork Work { get; init; } = RemoteWork.Em3d;

    /// <summary>Asked before a run goes without settings that host's circuitRF does not have. Null: it does not go.</summary>
    public Func<RemoteLacks, RemoteAnswer>? Lacks { get; init; }

    /// <summary>Asked before a process kit's files are copied to the host. Null: they are not.</summary>
    public Func<RunKit, bool>? SendKit { get; init; }

    /// <summary>Asked before a run that would wait its turn is sent. Null: it is sent, and waits.</summary>
    public Func<RemoteBusy, RemoteAnswer>? Busy { get; init; }

    /// <summary>Asked before an earlier, different run of the same setup that is still going is stopped. Null: it is stopped.</summary>
    public Func<string, bool>? Replace { get; init; }

    /// <summary>Takes up the run this record is of, as it was sent, and starts nothing. Null: an ordinary run.</summary>
    public RemoteRunRecord? Collect { get; init; }

    public bool CollectOnly => Collect is not null;

    /// <summary>The run, once it is on the host.</summary>
    public RemoteRunRecord? Following { get; internal set; }

    /// <summary>An answer the user gave is remembered; one a command line's flag gave is for that run.</summary>
    public bool KeepsAnswers { get; init; } = true;

    /// <summary>Where a file the run reads is to be read from.</summary>
    internal string Reading(string path) => Collect?.Reading(path) ?? path;
    internal string OriginalOf(string path) => Collect?.OriginalOf(path) ?? path;

    /// <summary>The run was told to stay here after all: run it again without a host.</summary>
    public bool RunHere { get; internal set; }

    /// <summary>The host did not take the run, or could not finish it, and that is not the design's doing: it can be run here instead.</summary>
    public bool NotRun { get; internal set; }

    /// <summary>The document's other setups have been checked against this host: once a request, though it may run several.</summary>
    internal bool OthersChecked { get; set; }

    /// <summary>What the run says before anything else of itself: which way a 3D run went.</summary>
    internal string? FirstNote { get; set; }

    private int _leave;

    /// <summary>circuitRF is closing and the run goes on: a cancelled token then leaves everything on the host as it is.</summary>
    public void LeaveRunning() => Interlocked.Exchange(ref _leave, 1);

    /// <summary>It is not closing after all: a Stop is a Stop again.</summary>
    public void KeepFollowing() => Interlocked.Exchange(ref _leave, 0);

    /// <summary>circuitRF closes before the host took the order to stop: it is kept, and delivered when a workspace is next opened.</summary>
    public void StopLater()
    {
        if (Following is { } r && RemoteRunRecord.Load(r.Key) is { } kept) (kept with { Debt = RemoteDebt.Remove }).Write();
    }

    /// <summary>The run is on the host, so closing circuitRF loses nothing of it.</summary>
    public bool Sent { get; internal set; }

    internal bool Leaving => Volatile.Read(ref _leave) != 0;

    /// <summary>Keeps this computer's record of the run, once it is known what it was built from.</summary>
    internal Func<RemoteRunRecord, RemoteRunRecord>? Record { get; set; }
}

/// <summary>The host's side of one run of <see cref="Em3dRunService"/>.</summary>
internal sealed class Em3dHostRun : IDisposable
{
    public const string Source = "remote-host";

    private readonly RemoteRunRequest _request;
    private readonly RunControl? _control;
    private readonly CancellationToken _ct;
    private readonly Em3dRunService.RunLog _log;
    private readonly string _title, _key;
    private RemoteJob? _job;
    private RemoteRunRecord? _record;
    private bool _finished;
    private IDisposable? _hold;

    public SshSession Session { get; }
    public HostStatus Status { get; private set; }
    public RemoteLink Link { get; }
    public string Host => Session.Name;

    private Em3dHostRun(RemoteRunRequest request, SshSession session, HostStatus status, string title, string key, RunControl? control, CancellationToken ct, Em3dRunService.RunLog log)
    {
        (_request, Session, Status, _title, _key, _control, _ct, _log) = (request, session, status, title, key, control, ct, log);
        Link = new RemoteLink(session, control, n =>
        {
            (n.Warning ? log.Warnings : log.Notes).Add(n.Text);
        });
    }

    /// <summary>Reaches the host and asks whether it takes runs at all. Null with the sentence when it does not.</summary>
    public static Em3dHostRun? Open(RemoteRunRequest request, string title, string runDirectory, RunControl? control, CancellationToken ct,
                                    Em3dRunService.RunLog log, out string? refusal)
    {
        control?.BeginStage($"connecting to {request.Host.Display}");
        var session = new SshSession(request.Host);
        var status = session.Status(out var failure, ct);
        // Collecting happens wherever the network allows: it waits for the host as a run going on there does.
        if (status is null && request.CollectOnly)
        {
            var link = new RemoteLink(session, control, n => (n.Warning ? log.Warnings : log.Notes).Add(n.Text));
            while (status is null) { link.Away(failure!, ct); status = session.Status(out failure, ct); }
            link.Heard();
        }
        refusal = failure?.Sentence ?? status?.Unusable
            ?? (status is { Conf.Accepts: false } && !request.CollectOnly
                ? $"{request.Host.Display} is not taking new runs now (accept = no in its {(status.Conf.Locked("accept") ? HostConf.AdminPath : status.Conf.UserPath)}). Runs already there go on."
                : null);
        if (refusal is not null || status is null) return null;
        foreach (string p in status.Conf.Problems) log.Warnings.Add($"{request.Host.Display}'s limits: {p}");
        var run = new Em3dHostRun(request, session, status, title, RemoteJob.KeyFor(runDirectory), control, ct, log);
        if (control is not null) control.ShownStage = run.Placed;
        return run;
    }

    private volatile bool _solving;

    /// <summary>A stage with the computer it is on, unless it names the host already: the solver's while it runs, and the meshing,
    /// reading and checking here.</summary>
    private string Placed(string stage)
        => stage.Length == 0 || stage.Contains(" " + Host, StringComparison.Ordinal) ? stage : $"{stage} · {(_solving ? Host : "this computer")}";

    /// <summary>The answers the memory question had: a run collected later is told them again rather than asked.</summary>
    public Em3dRunService.MemoryGate? Gate { get; set; }

    /// <summary>What identifies the problem being solved: the solvers' own inputs, as they were written.</summary>
    public string Fingerprint { get; set; } = "";

    public bool CollectOnly => _request.CollectOnly;

    /// <summary>The record's word for a run whose mesh was made on the host.</summary>
    public const string MeshedThere = "meshedThere";

    /// <summary>Whether the run already there, if one is, was meshed there: taken up again it must go the same way, whatever mesh is here by now.</summary>
    public bool WasMeshedThere => RemoteRunRecord.Load(_key)?.Options.GetValueOrDefault(MeshedThere) == "1";

    /// <summary>The memory a run there can have, for the check a local run makes of this computer's.</summary>
    public Em3dMemoryScope Memory => new(Math.Max(1, Status.CapBytes), Host + "'s", null) { Firm = true };

    /// <summary>The run's job on the host, made at the first step: by then the mesh, where there is one, has said how large it is.</summary>
    public RemoteJob Job(HostAsk ask)
    {
        if (_job is { } open) return open;
        var job = new RemoteJob(Link, Status.WorkFolder, _key);
        var sized = Expected(ask);
        for (int i = 0; _hold is null && (_hold = RemoteRunRecord.Hold(_key)) is null; i++)
        {
            if (i >= 20) throw new RemoteRefusalException(RemoteDiagnostics.FollowedElsewhere(Host));
            _ct.ThrowIfCancellationRequested();
            Thread.Sleep(250);
        }
        bool there = job.Look(_ct) is { Exists: true } found && found.Print == Fingerprint;
        if (!there && !CollectOnly)
        {
            // Asked again now: meshing here may have taken minutes.
            Status = Session.Status(out _, _ct) ?? Status;
            var forecast = HostForecast.For(Status, sized);
            if (!forecast.Now)
            {
                string busy = BusySentence(Host, forecast);
                var answer = _request.Busy?.Invoke(new(Session.Host, busy, forecast)) ?? RemoteAnswer.Send;
                if (answer != RemoteAnswer.Send)
                {
                    _request.RunHere = answer == RemoteAnswer.RunHere;
                    throw new OperationCanceledException();
                }
                _log.Notes.Add(busy);
            }
        }
        // Kept before anything is sent, so there is no moment at which a run is on the host and this computer does not know it.
        var record = new RemoteRunRecord(_key, Session.Host, _request.Work, _title, DateTimeOffset.Now)
        {
            Folder = job.Folder,
            Options = new Dictionary<string, string>
            {
                ["asked"] = AsksLater ? "0" : "1",
                ["iterative"] = Gate?.UseIterative == true ? "1" : "", ["processes"] = Gate?.ProcessCap?.ToString(CultureInfo.InvariantCulture) ?? "",
            },
        };
        var earlier = RemoteRunRecord.Load(_key);
        _record = there && earlier is { Debt: RemoteDebt.None } ? earlier : CollectOnly ? earlier : _request.Record?.Invoke(record) ?? record;
        _job = job;
        try { job.Open(new(sized, Fingerprint), _request.Replace ?? (_ => true), CollectOnly, _control, _ct); }
        catch (RemoteRefusalException)
        {
            // What is there is somebody else's, or an earlier run the user kept: it is not this run's to remove.
            _job = null;
            if (!CollectOnly && earlier is not null && earlier.Folder == job.Folder) earlier.Write(); else _record?.Forget();
            throw;
        }
        (_request.Sent, _request.Following) = (true, _record);
        if (job.Joined)
            _log.Notes.Add($"This run was already on {Host}, started {(_record?.Started ?? DateTimeOffset.Now).ToLocalTime():yyyy-MM-dd HH:mm}: its results are collected, and nothing is solved twice.");
        else if (!Status.Lingers && RemoteSettings.Load().EndsAtLogout.Contains(Session.Host.Destination))
            _log.Notes.Add(RemoteTest.EndsAtLogout(Session.Host));
        _solving = true;
        return job;
    }

    /// <summary>Keeps what a run collected later needs to know of how it was sent.</summary>
    public void Note(Dictionary<string, string> options)
    {
        if (_record is not { } r || CollectOnly) return;
        _record = r with { Options = new Dictionary<string, string>([.. r.Options.Where(o => !options.ContainsKey(o.Key)), .. options]) };
        _record.Write();
    }

    /// <summary>The solver asks about its memory on the host, once it has meshed there: until <see cref="Answered"/>, the run's record says
    /// that nobody has answered it yet.</summary>
    public bool AsksLater { get; set; }

    /// <summary>The memory question's answer is kept, so a run collected later is not asked again.</summary>
    public void Answered()
    {
        if (_record is not { } r || CollectOnly && r.Options.GetValueOrDefault("asked") == "1") return;
        _record = r with
        {
            Options = new Dictionary<string, string>(r.Options)
            {
                ["asked"] = "1", ["iterative"] = Gate?.UseIterative == true ? "1" : "",
            },
        };
        _record.Write();
    }

    /// <summary>A run's saved fields, brought last: they only feed the field plots, so a failure is a warning beside results that stand,
    /// and <paramref name="undo"/> leaves nothing partial behind.</summary>
    /// <param name="sets">Each folder of the run's files, what of it to bring, and the folder here it goes to.</param>
    public PalaceFieldCopy BringFields(RemoteJob job, IReadOnlyList<(string Slot, string To, IReadOnlyList<(string Relative, long Length)> Files)> sets, Action undo,
                                       RunControl? control, CancellationToken ct)
    {
        const string Lost = "The results are written; the 3D view has no field to plot from this run.";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            foreach (var (slot, to, files) in sets)
                if (job.Bring(slot, files, to, control, $"copying the saved fields from {Host}", ct) is { } why)
                {
                    undo();
                    return new(null, $"The saved fields could not be copied from {Host} ({why}). {Lost}");
                }
            return new($"The saved fields ({MachineMemory.Format(sets.Sum(s => s.Files.Sum(f => f.Length)))} in {sets.Sum(s => s.Files.Count)} files) were copied from {Host} in {PalaceRun.Took(clock.Elapsed)}.", null);
        }
        catch (OperationCanceledException)
        {
            undo();
            return new(null, $"The saved fields were not copied from {Host}: the run was stopped while they were. {Lost}");
        }
    }

    private readonly Dictionary<string, (RemoteJob Job, string Folder)> _meshes = new(StringComparer.Ordinal);

    /// <summary>The mesh of the run in <paramref name="runDirectory"/> is in <paramref name="folder"/> of the run's files there.</summary>
    public void MeshIn(string runDirectory, RemoteJob job, string folder) => _meshes[runDirectory] = (job, folder);

    /// <summary>Brings the mesh home last, when nothing waits for it any more: the 3D view draws it, and the next run of an unchanged geometry
    /// uses it. Not when it was asked for during the run and is here already.</summary>
    public void BringMesh(string runDirectory, RunControl? control, CancellationToken ct)
    {
        if (!_meshes.Remove(runDirectory, out var at) || File.Exists(Path.Combine(runDirectory, GmshGeoWriter.MeshFile))) return;
        string? why;
        try { why = HostMesh.Bring(at.Job, at.Folder, runDirectory, Host, control, ct); }
        catch (OperationCanceledException) { why = "the run was stopped while it was"; }
        if (why is not null) _log.Warnings.Add($"The mesh was not copied from {Host} ({why.TrimEnd('.')}). The 3D view has no mesh to draw from this run.");
    }

    /// <summary>The ask with its time, and its memory where nobody else knows it, from this host's earlier runs.</summary>
    public HostAsk Expected(HostAsk ask)
    {
        var (seconds, memory) = HostForecast.FromPast(Status.Past, ask.What, ask.Size, ask.Cores);
        return ask with
        {
            ExpectedSeconds = ask.ExpectedSeconds > 0 ? ask.ExpectedSeconds : seconds,
            // What others needed can be more than the host lets runs have now, and a run that asked for that would wait for ever.
            MemoryBytes = ask.MemoryBytes > 0 ? ask.MemoryBytes : Math.Min(memory, Memory.Bytes),
        };
    }

    /// <summary>"lab-box is busy: 1 running, 2 waiting. Yours would start in about 3 h 20 min and take about 40 min."</summary>
    internal static string BusySentence(string host, HostForecast f)
        => $"{host} is busy: {f.Running} running, {f.Ahead} waiting. Yours would start in {(f.Start.Unknown ? "a time nobody knows" : f.Start)}" +
           (f.Takes.Unknown ? "; how long it would take is unknown." : $" and take {f.Takes}.");

    /// <summary>A folder of the run's files, and the start of a step's name, for each run directory here: a comparison and a wall
    /// port's standards are several in one job.</summary>
    public static string Slot(string runDir) => "r" + RemoteJob.Hash([Path.GetFullPath(runDir).TrimEnd('\\', '/')])[..8];

    // ── one process ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs one solver process on the host as <see cref="PalaceRun.RunProcess"/> runs one here: its log is written to
    /// <paramref name="logPath"/> as it arrives, its lines go to the same watcher, and what it returns means the same.
    /// </summary>
    public PalaceRun.ProcessRun Run(RemoteJob job, RemoteStep step, string solver, string logPath, RunControl? control, CancellationToken ct,
                                    Action<string>? onLine, Action? onTick = null, IReadOnlyList<(string, string)>? files = null,
                                    Action? onStarted = null, IReadOnlyList<RemoteStep>? then = null)
    {
        var tail = new Queue<string>();
        long lines = 0, reported = 0;
        string running = control?.Stage ?? "";
        bool waited = false;
        Task? asking = null;
        (int Ahead, string Text) place = (-1, "");
        var asked = DateTimeOffset.MinValue;
        using var log = new StreamWriter(logPath, append: false, new UTF8Encoding(false)) { NewLine = "\n" };
        void Stamp(string words) { log.WriteLine(PalaceRun.LogStamp(DateTimeOffset.Now, words)); log.Flush(); }
        Stamp($"{solver} is on {Host}, in {job.Folder}.");
        var flushed = System.Diagnostics.Stopwatch.StartNew();

        void AskPlace(int ahead)
        {
            // How long is asked in the background and shown when it comes; the number waiting is known at once.
            asked = DateTimeOffset.Now;
            asking = Task.Run(() =>
            {
                if (Session.Status(out _, CancellationToken.None) is not { } s) return;
                var me = s.Waiting.FirstOrDefault(j => j.Mine);
                var f = HostForecast.For(s, new("", "", 0, me?.Cores ?? 1, me?.MemoryBytes ?? 0, me?.ExpectedSeconds ?? 0), me?.Number);
                place = (ahead, f.Start.Unknown ? "for how long is unknown" : f.Start.ToString());
            }, CancellationToken.None);
        }
        string shown = "";
        int waiting = -1;
        var since = DateTimeOffset.MaxValue;
        void Place()
        {
            // A run whose turn it is passes through here for a moment, and is not shown waiting.
            if (waiting < 0 || (DateTimeOffset.Now - since).TotalSeconds < 2) return;
            string text = (waiting == 0 ? $"Waiting on {Host} for room" : $"Waiting on {Host}: {waiting} ahead") + (place.Ahead == waiting && place.Text.Length > 0 ? ", " + place.Text : "");
            if (text != shown) control?.SetStageLabel(shown = text);
            if (asking is null or { IsCompleted: true } && (DateTimeOffset.Now - asked).TotalSeconds > 60) AskPlace(waiting);
        }

        var result = job.Run(step, new RemoteStepWatch
        {
            OnLine = line =>
            {
                log.WriteLine(line);
                tail.Enqueue(line);
                if (tail.Count > 60) tail.Dequeue();
                lines++;
                onLine?.Invoke(line);
            },
            OnWaiting = ahead =>
            {
                if (!waited) { waited = true; since = DateTimeOffset.Now; Stamp($"Waiting its turn on {Host}."); }
                waiting = ahead;
                Place();
            },
            OnStarted = () =>
            {
                waiting = -1;
                _solving = true;
                onStarted?.Invoke();
                Stamp($"{solver} started.");
                if (waited && running.Length > 0) control?.SetStageLabel(running);
            },
            OnUsed = used => control?.SetStageDetail($"{MachineMemory.Format(used)} in use on {Host}"),
            OnTick = () =>
            {
                Place();
                if (onLine is null && lines > reported) { control?.TickStage(lines - reported); reported = lines; }
                if (flushed.ElapsedMilliseconds >= 1000) { flushed.Restart(); log.Flush(); }
                onTick?.Invoke();
            },
            Files = files ?? [],
        }, CollectOnly, control, ct, then);
        _solving = false;

        if (result.Cancelled) { Stamp($"{solver} was stopped: circuitRF had what it wanted of it."); return new(-1, true, null, []); }
        if (!result.ByItself)
        {
            string why = Why(solver, result);
            Stamp(why);
            return new(-1, false, null, [.. tail], result.PeakBytes, Stopped: new ProcessStop(ProcessStopReason.Host, 0, 0, false) { Words = why });
        }
        Stamp($"{solver} ended with exit code {result.ExitCode} after {PalaceRun.Took(TimeSpan.FromSeconds(result.Seconds))}.");
        return new(result.ExitCode, false, null, [.. tail], result.PeakBytes > 0 ? result.PeakBytes : null, PeakFootprint: result.PeakBytes > 0 ? result.PeakBytes : null);
    }

    private string Why(string solver, RemoteStepResult r)
    {
        long[] kb = [.. r.Detail.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out long v) ? v * 1024 : 0)];
        string Gb(int i) => MachineMemory.Format(i < kb.Length ? kb[i] : 0);
        return r.Why switch
        {
            "memory" when kb.Length > 1 && kb[0] > kb[1] =>
                $"{solver} was stopped on {Host}: it reached {Gb(0)}, past the {Gb(1)} that host lets runs use (max_memory_gb in its limits). Coarsen the mesh, or make the problem smaller.",
            "memory" => $"{solver} was stopped on {Host}: that computer had {Gb(0)} of memory left, and below {Gb(1)} it would swap or fail. It was using {MachineMemory.Format(r.PeakBytes)}. " +
                        "Coarsen the mesh, make the problem smaller, or run it when nothing else is using that computer.",
            "disk" => $"{solver} was stopped on {Host}: the disk its run folder is on has {Gb(0)} free, below the {Gb(1)} that is kept free. Free some space there, or name a folder on " +
                      "a larger disk: work_folder in that host's limits.",
            "unattended" => $"{solver} was stopped on {Host} because nobody had connected to this run for {Status.Conf.Value("unattended_days")} days (unattended_days in that host's limits).",
            "restart" => $"{Host} was restarted while {solver} was running, so the run is lost. Simulate starts it again.",
            "gone" => $"The run is no longer on {Host}: it was removed there, or its time ran out (keep_results_days in that host's limits).",
            _ => $"The run was stopped on {Host}.",
        };
    }

    // ── the end ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Everything the run had on the host is here.</summary>
    public void Finished() => _finished = true;

    private bool _kept;

    /// <summary>The results are there and did not come here: the run's folder stays on the host, and its record here, so nothing has to be
    /// solved again for a full disk or a copy that failed. What the user is told of it.</summary>
    public string Kept()
    {
        _kept = true;
        return $"They are kept on {Host}: run it again, or collect it in Settings ▸ Remote, and nothing is solved twice.";
    }

    /// <summary>
    /// The run is over here: its folder on the host goes, and whatever is still going there stops first. Not when circuitRF is
    /// closing and the run was left going; and when the host cannot be reached, that is kept and delivered later.
    /// </summary>
    public void Dispose()
    {
        _solving = false;
        if (_control is not null) _control.ShownStage = null;
        try { Close(); }
        finally { _hold?.Dispose(); _hold = null; }
    }

    private void Close()
    {
        if (_job is not { } job) return;
        _job = null;
        if (_kept || _request.Leaving && !_finished) return;
        if (job.TryRemove() is null) { _record?.Forget(); return; }
        ((_record ?? new(_key, Session.Host, _request.Work, _title, DateTimeOffset.Now)) with { Folder = job.Folder, Debt = RemoteDebt.Remove }).Write();
        _log.Notes.Add(_finished ? $"The run's folder on {Host} is removed when that computer can be reached again."
                                 : $"{Host} cannot be reached, so the run goes on there for now: Stop is kept, and delivered when it can be reached again.");
        _hold?.Dispose();
        _hold = null;
        RemoteRunRecord.DeliverStops();
    }
}

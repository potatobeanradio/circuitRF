using System.Text.Json.Nodes;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// What the panel's update loop needs of a running plugin — <see cref="PluginSession"/> is the real one; a test hands
/// the controller a fake, so the loop is tested with no window and no process (brief-plg-2 §3).
/// </summary>
public interface IPluginPanelSession : IAsyncDisposable
{
    /// <summary>A <c>progress</c> frame, from any thread.</summary>
    event Action<PluginProgress>? Progress;
    /// <summary>The session ended by failing — the process exited, broke the protocol or ran past a deadline.</summary>
    event Action<PluginFailure>? Ended;
    /// <summary>The failure that ended the session, or null while it is alive.</summary>
    PluginFailure? Fatal { get; }
    /// <summary>The folder this session's plugin writes into — where a view's files resolve.</summary>
    string StagingDirectory { get; }

    Task<PluginOutcome<PluginHello>> HelloAsync(CancellationToken ct = default);
    /// <summary><c>update</c>. Cancelling <paramref name="ct"/> sends <c>cancel</c> and drops the reply on arrival.</summary>
    Task<PluginOutcome<PluginReply>> UpdateAsync(JsonObject parameters, CancellationToken ct = default);
    Task<PluginOutcome<PluginReply>> ActionAsync(string name, JsonObject parameters, CancellationToken ct = default);
    /// <summary><c>event</c>: a view gesture (brief-plg-3) — a bound marker or handle dragged, an image clicked.</summary>
    Task<PluginOutcome<PluginReply>> EventAsync(string view, string kind, JsonObject fields, JsonObject parameters, CancellationToken ct = default);
    Task<PluginOutcome<PluginPlaced>> CommitAsync(JsonObject parameters, CancellationToken ct = default);

    // X1 (DOH-3): the document's state rides beside the parameters. A session that knows nothing of documents answers
    // these as the plain requests, which is what a plugin without a document type receives anyway.
    Task<PluginOutcome<PluginReply>> UpdateAsync(JsonObject parameters, JsonNode? state, CancellationToken ct = default)
        => UpdateAsync(parameters, ct);
    Task<PluginOutcome<PluginReply>> ActionAsync(string name, JsonObject parameters, JsonNode? state, CancellationToken ct = default)
        => ActionAsync(name, parameters, ct);
    Task<PluginOutcome<PluginReply>> EventAsync(string view, string kind, JsonObject fields, JsonObject parameters, JsonNode? state, CancellationToken ct = default)
        => EventAsync(view, kind, fields, parameters, ct);
    Task<PluginOutcome<PluginPlaced>> CommitAsync(JsonObject parameters, JsonNode? state, CancellationToken ct = default)
        => CommitAsync(parameters, ct);
    /// <summary>DOH-12: the state the last <c>placed</c> carried, taken once; false when it carried none.</summary>
    bool TakePlacedState(out JsonNode? state) { state = null; return false; }
    /// <summary>A newer live value waits: asks the plugin to give up on the <c>update</c> it is answering. Its answer still counts where it is a
    /// whole one; an empty one is reported as <see cref="PluginFailureKind.Cancelled"/>.</summary>
    void AbandonUpdate() { }
    /// <summary>True once every cancelled request has been answered, false if <paramref name="within"/> passes first.</summary>
    Task<bool> SettledAsync(TimeSpan within);
    /// <summary><c>bye</c>, then the process is gone.</summary>
    Task ByeAsync();
}

/// <summary>What the panel says about the process itself, beside the plugin's own messages.</summary>
public enum PluginHostLineKind
{
    /// <summary>The process ended; the next change starts it again.</summary>
    Stopped,
    /// <summary>A request has had no answer within its deadline; Stop is offered.</summary>
    NoAnswer,
    /// <summary>Stop was pressed.</summary>
    StoppedByUser,
    /// <summary>The plugin could not be started, or refused a request in a way that leaves it running.</summary>
    Failed,
}

/// <summary>The host's line: what happened, and the details under it (the failure's sentence, the last stderr lines).</summary>
public sealed record PluginHostLine(PluginHostLineKind Kind, string Text, IReadOnlyList<string> Details)
{
    public const string StoppedText = "The plugin stopped. Change a value to restart it.";
    public bool OffersStop => Kind == PluginHostLineKind.NoAnswer;
}

/// <summary>
/// One view as the last reply that carried it left it (brief-plg-3): its body, the frame payload its geometry indexes,
/// the parameters that reply answered (a bound marker sits at one of them, <c>"technology": "self"</c> names one), and a
/// serial that changes only when a reply carries the view again — so a window redraws a view only when it changed.
/// </summary>
public sealed record PluginViewBody(string Name, JsonNode Body, ReadOnlyMemory<long> Payload, JsonObject Params, long Serial)
{
    /// <summary>The staging folder of the session that sent it — a restarted plugin has a new one.</summary>
    public string StagingDir { get; init; } = "";
}

/// <summary>
/// Everything the panel shows, as one value. The controller builds a new one off the UI thread and applies it
/// whole on it, so readouts, views, messages and <c>enabled</c> always come from the same reply.
/// </summary>
public sealed record PluginPanelState
{
    /// <summary>The last reply applied, or null before the first.</summary>
    public PluginReply? Reply { get; init; }
    /// <summary>Each readout parameter's value from the last reply, formatted for display.</summary>
    public IReadOnlyDictionary<string, PluginReadoutValue> Readouts { get; init; } = new Dictionary<string, PluginReadoutValue>();
    /// <summary>Every view the plugin has shown, by name: a view absent from a reply keeps what it showed, one set to
    /// null is gone (<c>plugins.md</c> §5).</summary>
    public IReadOnlyDictionary<string, JsonNode> Views { get; init; } = new Dictionary<string, JsonNode>();
    /// <summary>The same views with what drawing them needs beside each body (<see cref="PluginViewBody"/>).</summary>
    public IReadOnlyDictionary<string, PluginViewBody> ViewBodies { get; init; } = new Dictionary<string, PluginViewBody>();
    /// <summary>The plugin's messages for the current parameters, then a placement's own.</summary>
    public IReadOnlyList<PluginMessage> Messages { get; init; } = [];
    /// <summary>Parameters and buttons the last reply named, and whether each is enabled. Absent means enabled.</summary>
    public IReadOnlyDictionary<string, bool> Enabled { get; init; } = new Dictionary<string, bool>();
    public PluginHostLine? Host { get; init; }
    /// <summary>A request is out (Stop applies).</summary>
    public bool InFlight { get; init; }
    /// <summary>A request has been out long enough to show the busy bar.</summary>
    public bool Busy { get; init; }
    /// <summary>Placement is running; buttons are disabled.</summary>
    public bool Committing { get; init; }
    public PluginProgress? Progress { get; init; }
    /// <summary>Parameters whose text cannot be sent, and why — marked on the control.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>();
    /// <summary>Values a reply <c>set</c>, by parameter, as control text; <see cref="SetSerial"/> counts them so a
    /// control is updated once, not on every later state.</summary>
    public IReadOnlyDictionary<string, string> Set { get; init; } = new Dictionary<string, string>();
    public long SetSerial { get; init; }
    /// <summary>Each step's state from the last reply that named steps (X3): <c>notStarted</c>, <c>inProgress</c>,
    /// <c>done</c> or <c>attention</c>. A step absent is not started.</summary>
    public IReadOnlyDictionary<string, string> Steps { get; init; } = new Dictionary<string, string>();
    /// <summary>What each slider shows, from the last reply that named sliders.</summary>
    public IReadOnlyDictionary<string, PluginSliderMarks> Sliders { get; init; } = new Dictionary<string, PluginSliderMarks>();
    /// <summary>The lines each picker offers, from the last reply that named pickers.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Pickers { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
    /// <summary>The documents the parameters last sent refer to, at any depth (X1) — what the window watches.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    public bool IsEnabled(string name) => !Enabled.TryGetValue(name, out bool on) || on;
}

/// <summary>Places what a plugin staged — the workspace's half of <b>Place in workspace</b>, which asks questions in
/// windows and so is supplied by the caller. Returns the lines to show.</summary>
public delegate Task<IReadOnlyList<PluginMessage>> PluginCommitter(IPluginPanelSession session, JsonObject parameters, CancellationToken cancel);

/// <summary>How a <see cref="PluginPanelController"/> is wired. Every time is an argument so a test can shorten it.</summary>
public sealed record PluginPanelOptions
{
    /// <summary>Where parameters resolve.</summary>
    public PluginParamContext Context { get; init; } = new(null);
    /// <summary>The text each parameter starts with (the last used); a missing one takes its default.</summary>
    public IReadOnlyDictionary<string, string>? Initial { get; init; }
    /// <summary>Runs an action on the UI thread, in order. Null runs it at once, on the calling thread.</summary>
    public Action<Action>? Post { get; init; }
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(150);
    /// <summary>How long an <c>update</c> or <c>action</c> may go unanswered before the panel says so; null takes the
    /// manifest's <c>timeouts</c>, else 30 s and 10 min.</summary>
    public TimeSpan? UpdateDeadline { get; init; }
    public TimeSpan? ActionDeadline { get; init; }
    /// <summary>How long Stop waits for the plugin to answer its <c>cancel</c> before restarting it.</summary>
    public TimeSpan StopGrace { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>How long the panel waits for an answer before the busy bar and Stop show, so quick ones do not flicker them.</summary>
    public TimeSpan BusyDelay { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>How long an <c>update</c> may take while a newer slider value waits before the plugin is asked to give it up. A quicker one is
    /// finished and drawn, so a drag shows every frame a fast plugin can make.</summary>
    public TimeSpan LiveAbandon { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>Hears the parameter text each time an <c>update</c> is sent — what is remembered as the last used.</summary>
    public Action<IReadOnlyDictionary<string, string>>? Sent { get; init; }
    /// <summary><b>Place in workspace</b>; null refuses it with a message.</summary>
    public PluginCommitter? Commit { get; init; }
    /// <summary>The plugin's state a document opened with (X1); null for none.</summary>
    public JsonNode? InitialState { get; init; }
    /// <summary>The document the panel holds, or null: a <c>document</c> parameter's relative path resolves beside it.</summary>
    public string? DocumentPath { get; init; }
}

/// <summary>
/// The panel's update loop (brief-plg-2 §3, <c>plugins.md</c> §6.2). UI-free: the window calls
/// <see cref="SetValue"/>, <see cref="RunAction"/>, <see cref="Commit"/> and <see cref="Stop"/>, each of which returns
/// at once, and draws <see cref="State"/> whenever <see cref="StateChanged"/> says it changed.
///
/// <list type="bullet">
/// <item>A change waits 150 ms for the next; only then is <c>update</c> sent, with every parameter's current text.</item>
/// <item>A newer request cancels the one in flight, and only the reply to the newest request is ever applied.</item>
/// <item>Text that does not resolve is marked on its control and not sent; the last good reply stays shown.</item>
/// <item>A crashed process keeps the last reply shown, says so, and the next change starts it again.</item>
/// <item>A request past its deadline says so and offers Stop; Stop cancels, and restarts a plugin that does not
/// answer the cancel within 2 s.</item>
/// </list>
/// </summary>
public sealed class PluginPanelController : IAsyncDisposable
{
    private readonly PluginManifest _manifest;
    private readonly Func<PluginOutcome<IPluginPanelSession>> _start;
    private readonly PluginPanelOptions _options;
    private readonly Action<Action> _post;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    private PluginPanelState _state = new();
    private IPluginPanelSession? _session;
    private Task<IPluginPanelSession?>? _starting;
    private long _seq;
    private (long Seq, CancellationTokenSource Cts)? _inflight;
    private long _inflightSince, _waitingSince;
    private bool _inflightIsUpdate;
    private CancellationTokenSource? _debounce;
    private CancellationTokenSource? _commit;
    private bool _closed;
    private bool _livePending;
    private JsonNode? _docState;
    private string? _documentPath;

    public PluginPanelController(PluginManifest manifest, Func<PluginOutcome<IPluginPanelSession>> start, PluginPanelOptions? options = null)
    {
        _manifest = manifest;
        _start = start;
        _options = options ?? new PluginPanelOptions();
        _post = _options.Post ?? (a => a());
        _docState = _options.InitialState?.DeepClone();
        _documentPath = _options.DocumentPath;
        foreach (var p in manifest.Params)
            if (p.Kind != PluginParamKind.Readout)
                _values[p.Name] = PluginParams.StartingText(p, _options.Initial?.TryGetValue(p.Name, out var given) == true ? given : null,
                                                            _options.Context.WorkspaceDir);
    }

    public PluginManifest Manifest => _manifest;

    /// <summary>The state last applied. Read it on the UI thread.</summary>
    public PluginPanelState State { get { lock (_gate) return _state; } }

    /// <summary>Raised on the UI thread (through <see cref="PluginPanelOptions.Post"/>) after each change of state.</summary>
    public event Action<PluginPanelState>? StateChanged;

    /// <summary>A parameter's current text.</summary>
    public string Value(string name) { lock (_gate) return _values.TryGetValue(name, out var v) ? v : ""; }

    /// <summary>The type of the document as it is now, or null for a plugin with none (<see cref="PluginManifest.TypeParam"/>).</summary>
    public string? DocumentType { get { lock (_gate) return _manifest.TypeOf(_values); } }

    /// <summary>Every parameter's current text.</summary>
    public IReadOnlyDictionary<string, string> Values { get { lock (_gate) return new Dictionary<string, string>(_values); } }

    /// <summary>The state the plugin owns (X1): what its last reply gave as <c>state</c>, sent back with every request
    /// and saved in the document. Null until a plugin gives one.</summary>
    public JsonNode? DocumentState { get { lock (_gate) return _docState?.DeepClone(); } }

    /// <summary>The document the panel holds, or null.</summary>
    public string? DocumentPath { get { lock (_gate) return _documentPath; } set { lock (_gate) _documentPath = value; } }

    /// <summary>
    /// A value or the state changed (X1): the parameter's name when the user changed one — typed, picked, dragged — or
    /// null when a reply set values or gave a new state. Raised on the thread the change was made on, which is the UI
    /// thread for both. The document's undo history and dirty mark hear it here.
    /// </summary>
    public event Action<string?>? ValuesChanged;

    /// <summary>Every parameter's text and the state, as one value — an undo step, a saved document.</summary>
    public PluginDocumentSnapshot Snapshot()
    {
        lock (_gate) return new PluginDocumentSnapshot(new Dictionary<string, string>(_values, StringComparer.Ordinal), _docState?.DeepClone());
    }

    /// <summary>
    /// Puts <paramref name="snapshot"/> back — undo, redo, a document opened — and asks the plugin about it. Every control
    /// shows its value as a reply's <c>set</c> would; nothing here is the user's change, so <see cref="ValuesChanged"/>
    /// is not raised. A name the plugin does not declare is ignored.
    /// </summary>
    public void Restore(PluginDocumentSnapshot snapshot)
    {
        var set = new Dictionary<string, string>(StringComparer.Ordinal);
        lock (_gate)
        {
            if (_closed) return;
            foreach (var (name, text) in snapshot.Values)
                if (_values.ContainsKey(name)) { _values[name] = text; set[name] = text; }
            _docState = snapshot.State?.DeepClone();
            _debounce?.Cancel();
        }
        Change(s => s with { Set = set, SetSerial = s.SetSerial + 1 });
        Send(Request.Update);
    }

    /// <summary>A document the parameters refer to changed on disk (X1). Sends <c>event {kind: "reference", path}</c>
    /// with the parameters resolved again, so the plugin reads the new content; nothing follows it.</summary>
    public void ReferenceChanged(string path)
    {
        lock (_gate) if (_closed) return;
        Send(new Request(null, "", "reference", new JsonObject { ["path"] = path }));
    }

    /// <summary>How many sessions have been started — what a restart test counts.</summary>
    public int Starts { get; private set; }

    // ── What the window calls ───────────────────────────────────────────────────

    /// <summary>Opens the panel: <c>hello</c>, then <c>update</c> with the starting values.</summary>
    public void Open() => Send(Request.Update);

    /// <summary>The user changed <paramref name="name"/>. Debounced; text equal to the current value is not a change,
    /// which is how a value a reply <c>set</c> reaches its control without sending another <c>update</c>.</summary>
    public void SetValue(string name, string text)
    {
        CancellationTokenSource debounce;
        Dictionary<string, string>? fresh = null;
        lock (_gate)
        {
            if (_closed || !_values.ContainsKey(name) || _values[name] == text) return;
            string? was = _manifest.TypeOf(_values);
            _values[name] = text;
            if (_manifest.TypeParam?.Name == name)
            {
                // what both types have is kept, and what only the new one has starts from its defaults
                string? now = _manifest.TypeOf(_values);
                fresh = _manifest.Params.Where(p => p.Kind != PluginParamKind.Readout && p.Belongs(now) && !p.Belongs(was))
                    .ToDictionary(p => p.Name, p => PluginParams.StartingText(p, null, _options.Context.WorkspaceDir), StringComparer.Ordinal);
                foreach (var (other, start) in fresh) _values[other] = start;
            }
            _debounce?.Cancel();
            _debounce = debounce = new CancellationTokenSource();
        }
        if (fresh is not null) Change(s => s with { Set = fresh, SetSerial = s.SetSerial + 1 });
        ValuesChanged?.Invoke(name);
        _ = Task.Delay(_options.Debounce, debounce.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Send(Request.Update);
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// A slider moved (DOH-1, the prototype of X4): sent at once, with no debounce. While a request is out the newest value waits, and a value
    /// still waiting when a newer one arrives is dropped, so the last value of a drag is always sent and at most one request is ever
    /// queued. A quick request is answered and drawn, so a drag shows frames; a slow <c>update</c>, out for
    /// <see cref="PluginPanelOptions.LiveAbandon"/>, is asked to give up (<see cref="IPluginPanelSession.AbandonUpdate"/>) and the newest value follows it.
    /// </summary>
    /// <param name="echo">Show the value on the parameter's own control too, as a reply's <c>set</c> would — a cursor
    /// or marker dragged on a plot moves the slider that holds the same parameter.</param>
    public void SetValueLive(string name, string text, bool echo = false)
    {
        bool waiting;
        lock (_gate)
        {
            if (_closed || !_values.ContainsKey(name) || _values[name] == text) return;
            _values[name] = text;
            _debounce?.Cancel();
            waiting = _inflight is not null;
            if (waiting && !_livePending && _inflightIsUpdate) AbandonWhenSlow(_inflight!.Value.Seq, _options.LiveAbandon - Elapsed(_inflightSince));
            if (waiting) _livePending = true;
        }
        if (echo) Change(s => s with { Set = new Dictionary<string, string>(StringComparer.Ordinal) { [name] = text }, SetSerial = s.SetSerial + 1 });
        ValuesChanged?.Invoke(name);
        if (!waiting) Send(Request.Update);
    }

    private void AbandonWhenSlow(long seq, TimeSpan left)
        => _ = Task.Delay(left > TimeSpan.Zero ? left : TimeSpan.Zero).ContinueWith(_ =>
        {
            IPluginPanelSession? session;
            lock (_gate) session = _livePending && IsCurrent(seq) ? _session : null;
            session?.AbandonUpdate();
        }, TaskScheduler.Default);

    private static TimeSpan Elapsed(long since) => System.Diagnostics.Stopwatch.GetElapsedTime(since);

    /// <summary>Sends the value a slider left waiting, once the request in flight has been answered; false when none waits.</summary>
    private bool SendLivePending()
    {
        lock (_gate)
        {
            if (!_livePending || _closed) return false;
            _livePending = false;
        }
        Send(Request.Update);
        return true;
    }

    /// <summary>A button: <c>commit</c> runs placement, any other name sends <c>action</c>.</summary>
    public void RunAction(string name)
    {
        if (name == PluginButtonLeaf.CommitAction) { Commit(); return; }
        Send(new Request(name, null, null, null));
    }

    /// <summary>
    /// A view gesture (brief-plg-3, <c>plugins.md</c> §6.2): sends <c>event {view, kind, …fields, params}</c> at once, with
    /// no debounce, superseding whatever is in flight. With <paramref name="param"/>, the gesture changed that parameter —
    /// a bound marker or a handle — so its text becomes <paramref name="text"/> first (the control shows it, as a reply's
    /// <c>set</c> would), the event carries the new value, and the ordinary <c>update</c> follows the event's reply,
    /// exactly as typing the value would have asked. An image click changes nothing, so nothing follows it.
    /// </summary>
    public void SendEvent(string view, string kind, JsonObject fields, string? param = null, string? text = null)
    {
        if (param is not null)
        {
            lock (_gate)
            {
                if (_closed || !_values.ContainsKey(param)) return;
                _values[param] = text ?? "";
                _debounce?.Cancel();     // the event carries this value; a pending update would only repeat it
            }
            ValuesChanged?.Invoke(param);
            Change(s => s with
            {
                Set = new Dictionary<string, string>(StringComparer.Ordinal) { [param] = text ?? "" },
                SetSerial = s.SetSerial + 1,
            });
        }
        Send(new Request(null, view, kind, fields) { FollowWithUpdate = param is not null });
    }

    /// <summary>What a request asks: <c>update</c> (no action, no view), <c>action</c> (a name) or <c>event</c> (a view).</summary>
    private sealed record Request(string? Action, string? View, string? Kind, JsonObject? Fields)
    {
        public static readonly Request Update = new(null, null, null, null);
        public bool IsUpdate => Action is null && View is null;
        public bool FollowWithUpdate { get; init; }
    }

    /// <summary>Stop: cancels what is in flight; a plugin that has not answered its <c>cancel</c> within the grace is
    /// restarted (<c>hello</c> only — the next change asks again).</summary>
    public void Stop()
    {
        (long Seq, CancellationTokenSource Cts)? inflight;
        IPluginPanelSession? session;
        lock (_gate)
        {
            inflight = _inflight;
            if (inflight is null && _commit is null) return;
            (_inflight, _waitingSince) = (null, 0);
            _seq++;                  // anything still on its way is now stale
            session = _session;
            _commit?.Cancel();
        }
        inflight?.Cts.Cancel();
        Change(s => s with { InFlight = false, Busy = false, Progress = null,
                             Host = new PluginHostLine(PluginHostLineKind.StoppedByUser, "Stopped.", []) });

        if (session is null) return;
        _ = Task.Run(async () =>
        {
            if (await session.SettledAsync(_options.StopGrace)) return;
            lock (_gate)
            {
                if (_closed || !ReferenceEquals(_session, session)) return;
                _session = null;
            }
            await session.ByeAsync();
            var fresh = await EnsureSessionAsync();
            if (fresh is not null)
                Change(s => s with { Host = new PluginHostLine(PluginHostLineKind.StoppedByUser,
                    "Stopped, and the plugin was restarted. Change a value to ask again.", []) });
        });
    }

    /// <summary><b>Place in workspace</b>. Buttons are disabled while it runs.</summary>
    public void Commit()
    {
        var (values, errors) = Resolve();
        if (values is null) { Change(s => s with { FieldErrors = errors }); return; }

        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_closed || _commit is not null) return;
            _commit = cts = new CancellationTokenSource();
        }
        Change(s => s with { Committing = true, Progress = null, FieldErrors = errors });

        _ = Task.Run(async () =>
        {
            IReadOnlyList<PluginMessage> lines;
            try
            {
                var session = await EnsureSessionAsync();
                if (session is null) lines = [];
                else if (_options.Commit is null) lines = [new PluginMessage("error", "This panel cannot place anything here.")];
                else lines = await _options.Commit(session, values, cts.Token);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                lines = [new PluginMessage("error", $"Placing failed: {e.Message}")];
            }
            bool changed = false;
            lock (_gate)
            {
                _commit = null;
                if (_session is { } placedBy && placedBy.TakePlacedState(out var placedState) && !JsonNode.DeepEquals(_docState, placedState))
                { _docState = placedState?.DeepClone(); changed = true; }
            }
            cts.Dispose();
            if (changed) _post(() => ValuesChanged?.Invoke(null));
            Change(s => s with
            {
                Committing = false, Progress = null,
                Messages = [.. (s.Reply?.Messages ?? []), .. lines],
            });
            (string Name, string Text)? renamed;
            lock (_gate) (renamed, _afterCommit) = (_afterCommit, null);
            // what the plugin shows is of the state before it placed: it is asked again, and what placing said stays beside its answer
            if (changed) lock (_gate) _placedLines = lines;
            if (renamed is { } r) _post(() => SetValueLive(r.Name, r.Text, echo: true));
            else if (changed) Send(Request.Update);
        });
    }

    private (string Name, string Text)? _afterCommit;

    /// <summary>What the last placement said, for the answer that follows it.</summary>
    private IReadOnlyList<PluginMessage> _placedLines = [];
    private IReadOnlyList<PluginMessage> TakePlacedLines() { lock (_gate) { var said = _placedLines; _placedLines = []; return said; } }

    /// <summary>A parameter the placement changed (another name for its cells): shown and sent once the placement's own state is kept.</summary>
    public void SetAfterCommit(string name, string text) { lock (_gate) _afterCommit = (name, text); }

    /// <summary>Closes the panel: <c>bye</c>, and nothing more is sent.</summary>
    public async Task CloseAsync()
    {
        IPluginPanelSession? session;
        Task<IPluginPanelSession?>? starting;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _debounce?.Cancel();
            _inflight?.Cts.Cancel();
            _inflight = null;
            _commit?.Cancel();
            session = _session;
            starting = _starting;
            _session = null;
        }
        if (session is null && starting is not null) session = await starting;
        if (session is not null) await session.ByeAsync();
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    // ── The loop ────────────────────────────────────────────────────────────────

    /// <summary>Sends <c>update</c> (or <c>action</c> when <paramref name="action"/> is named) with the current text,
    /// superseding whatever is in flight — or marks the fields that cannot be sent and sends nothing.</summary>
    private void Send(Request request)
    {
        var (values, errors) = Resolve();
        Change(s => s with { FieldErrors = errors });
        if (values is null) return;

        long seq;
        CancellationTokenSource cts;
        (long Seq, CancellationTokenSource Cts)? prior;
        IReadOnlyDictionary<string, string> sentText;
        lock (_gate)
        {
            if (_closed) return;
            _livePending = false;     // this request carries every current value, the waiting slider's included
            prior = _inflight;
            seq = ++_seq;
            _inflightSince = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_waitingSince == 0) _waitingSince = _inflightSince;      // since the last answer drawn, however many requests that takes
            _inflightIsUpdate = request.IsUpdate;
            cts = new CancellationTokenSource();
            _inflight = (seq, cts);
            sentText = new Dictionary<string, string>(_values);
        }
        prior?.Cts.Cancel();      // the session sends cancel for it, and drops its reply when it comes
        if (request.IsUpdate) try { _options.Sent?.Invoke(sentText); } catch { }

        Change(s => s with { InFlight = true, Progress = null });
        _ = RunAsync(seq, cts, request, values);
    }

    private async Task RunAsync(long seq, CancellationTokenSource cts, Request request, JsonObject values)
    {
        string? action = request.Action;
        var deadline = action is null
            ? _options.UpdateDeadline ?? Secs(_manifest.Timeouts.Update) ?? TimeSpan.FromSeconds(30)
            : _options.ActionDeadline ?? Secs(_manifest.Timeouts.Action) ?? TimeSpan.FromMinutes(10);

        // Neither watcher holds the request: each only posts a line if the request is still the newest when it fires.
        TimeSpan busyIn;
        lock (_gate) busyIn = _options.BusyDelay - Elapsed(_waitingSince);
        _ = Task.Delay(busyIn > TimeSpan.Zero ? busyIn : TimeSpan.Zero, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Change(s => s with { Busy = true }, () => IsCurrent(seq));
        }, TaskScheduler.Default);
        _ = Task.Delay(deadline, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                Change(s => s with { Host = new PluginHostLine(PluginHostLineKind.NoAnswer, $"No answer in {Describe(deadline)}.", []) },
                       () => IsCurrent(seq));
        }, TaskScheduler.Default);

        var session = await EnsureSessionAsync();
        if (session is null) { Finish(seq); return; }
        if (cts.IsCancellationRequested) return;

        PluginOutcome<PluginReply> outcome;
        JsonNode? state;
        lock (_gate) state = _docState?.DeepClone();
        try
        {
            outcome = request.View is { } view ? await session.EventAsync(view, request.Kind!, request.Fields!, values, state, cts.Token)
                    : action is null ? await session.UpdateAsync(values, state, cts.Token)
                    : await session.ActionAsync(action, values, state, cts.Token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            outcome = PluginOutcome<PluginReply>.Fail(new PluginFailure(PluginFailureKind.Protocol, e.Message, []));
        }

        if (!IsCurrent(seq)) return;   // superseded or stopped: never applied

        if (outcome.Failure is { } f)
        {
            if (f.Kind == PluginFailureKind.Cancelled)
            {
                // Given up for the value that waits; the panel stays as it is, busy if it was, until that one is answered.
                lock (_gate) if (_inflight?.Seq == seq) _inflight = null;
                _post(() => { if (!SendLivePending()) Change(s => s with { InFlight = false, Busy = false, Progress = null }); });
                return;
            }
            Finish(seq, session.Fatal is not null || IsFatal(f.Kind)
                ? Stopped(f)
                : new PluginHostLine(PluginHostLineKind.Failed, f.Sentence, []));
            // The parameter did change; the plugin is asked about it as typing would have asked.
            if (request.FollowWithUpdate && session.Fatal is null) Send(Request.Update);
            else _post(() => SendLivePending());
            return;
        }

        // The model is built here, off the UI thread; the post only swaps it in.
        var reply = outcome.Value!;
        var readouts = new Dictionary<string, PluginReadoutValue>(StringComparer.Ordinal);
        foreach (var p in _manifest.Params.Where(p => p.Kind == PluginParamKind.Readout))
            readouts[p.Name] = reply.Readouts.TryGetPropertyValue(p.Name, out var rv) ? PluginValueFormat.Readout(rv, p.Unit) : PluginReadoutValue.Empty;
        var enabled = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (name, node) in reply.Enabled)
            if (node is JsonValue b && b.TryGetValue<bool>(out bool on)) enabled[name] = on;
        var set = new Dictionary<string, string>(StringComparer.Ordinal);
        string? type = _manifest.TypeParam is { } kind ? (string?)values[kind.Name] : null;      // the type it answered for; a reply never changes it
        if (reply.Set is { } setObj)
            foreach (var (name, node) in setObj)
                if (_manifest.ParamsOf(type).FirstOrDefault(p => p.Name == name && p.Kind != PluginParamKind.Readout && !p.IsDocumentType) is { } p)
                    set[name] = PluginValueFormat.ControlText(p, node);
        // What the reply's views were drawn for: the values sent, with whatever the reply set — a bound marker sits at a
        // set value, and placement compares a layout view's parameters with the ones it commits.
        var answered = (JsonObject)values.DeepClone();
        foreach (var (name, text) in set)
            if (_manifest.Params.FirstOrDefault(p => p.Name == name) is { } p
                && PluginParams.ResolveValue(p, text, Context) is { Node: { } node, Error: null })
                answered[name] = node;

        var steps = new Dictionary<string, string>(StringComparer.Ordinal);
        if (reply.Steps is { } stepsObj)
            foreach (var (id, node) in stepsObj)
                if (node is JsonValue sv && sv.TryGetValue<string>(out var st) && PluginStepStates.IsKnown(st)) steps[id] = st;
        var references = PluginParams.ReferencedDocuments(_manifest, values);

        // Copied here, off the UI thread, once for every state that will hold them: neither is ever changed.
        var drawn = reply.Views.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!.DeepClone(), StringComparer.Ordinal);

        bool applied = false, changedDocument = false;
        var said = TakePlacedLines();
        Change(s =>
        {
            applied = true;
            var views = new Dictionary<string, JsonNode>(s.Views, StringComparer.Ordinal);
            var bodies = new Dictionary<string, PluginViewBody>(s.ViewBodies, StringComparer.Ordinal);
            foreach (var (name, body) in reply.Views)
            {
                if (body is null) { views.Remove(name); bodies.Remove(name); }
                else
                {
                    views[name] = drawn[name];
                    bodies[name] = new PluginViewBody(name, drawn[name], reply.Payload, answered,
                                                      (bodies.TryGetValue(name, out var was) ? was.Serial : 0) + 1)
                    { StagingDir = session.StagingDirectory };
                }
            }
            lock (_gate)
            {
                foreach (var (name, text) in set) changedDocument |= _values.TryGetValue(name, out var was) && was != text;
                foreach (var (name, text) in set) _values[name] = text;
                if (reply.HasState && !JsonNode.DeepEquals(_docState, reply.State)) { _docState = reply.State?.DeepClone(); changedDocument = true; }
                if (_inflight?.Seq == seq) _inflight = null;
                _waitingSince = 0;
            }
            return s with
            {
                Reply = reply, Readouts = readouts, Views = views, ViewBodies = bodies, Messages = [.. reply.Messages, .. said], Enabled = enabled,
                // A plugin may answer and then exit: the answer is shown, and so is the exit.
                Host = session.Fatal is { } gone ? Stopped(gone) : null,
                InFlight = false, Busy = false, Progress = null,
                Set = set.Count > 0 ? set : s.Set, SetSerial = set.Count > 0 ? s.SetSerial + 1 : s.SetSerial,
                Steps = reply.Steps is null ? s.Steps : steps,
                Sliders = reply.Sliders is null ? s.Sliders : reply.Sliders.ToDictionary(kv => kv.Key, kv => PluginSliderMarks.Read(kv.Value), StringComparer.Ordinal),
                Pickers = reply.Pickers is null ? s.Pickers : reply.Pickers.ToDictionary(kv => kv.Key,
                    kv => (IReadOnlyList<string>)[.. (kv.Value as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue(out string? t) ? t : "")], StringComparer.Ordinal),
                References = references,
            };
        }, () => IsCurrent(seq));
        if (changedDocument) _post(() => ValuesChanged?.Invoke(null));

        // A dragged marker or handle changed its parameter: the ordinary update follows the event's reply. Posted, so it
        // runs after the reply above is applied and is not superseded by it.
        if (request.FollowWithUpdate) _post(() => { if (applied) Send(Request.Update); });
        else _post(() => SendLivePending());
    }

    /// <summary>The running session, starting one (and saying <c>hello</c>) when there is none or it has ended.
    /// Concurrent callers share one start.</summary>
    private Task<IPluginPanelSession?> EnsureSessionAsync()
    {
        lock (_gate)
        {
            if (_closed) return Task.FromResult<IPluginPanelSession?>(null);
            if (_session is { Fatal: null } live) return Task.FromResult<IPluginPanelSession?>(live);
            if (_starting is { } pending) return pending;
            var old = _session;
            _session = null;
            if (old is not null) _ = old.ByeAsync();
            return _starting = Task.Run(StartAsync);
        }

        async Task<IPluginPanelSession?> StartAsync()
        {
            try
            {
                var started = _start();
                Starts++;
                if (started.Failure is { } refused)
                {
                    Change(s => s with { Host = new PluginHostLine(PluginHostLineKind.Failed, refused.Sentence, []) });
                    return null;
                }
                var session = started.Value!;
                session.Progress += OnProgress;
                session.Ended += f => OnEnded(session, f);
                var hello = await session.HelloAsync();
                if (hello.Failure is { } hf)
                {
                    await session.ByeAsync();
                    Change(s => s with { Host = Stopped(hf), InFlight = false, Busy = false });
                    return null;
                }
                lock (_gate)
                {
                    if (_closed) { _ = session.ByeAsync(); return null; }
                    _session = session;
                }
                return session;
            }
            finally
            {
                lock (_gate) _starting = null;
            }
        }
    }

    private void OnProgress(PluginProgress p)
    {
        lock (_gate) if (_inflight is null && _commit is null) return;
        Change(s => s with { Progress = p });
    }

    /// <summary>What circuitRF itself is doing for this panel (placing a cell), on the busy bar as the plugin's own progress is.</summary>
    public void Say(string text, double? fraction = null) => OnProgress(new PluginProgress(-1, fraction, text));

    /// <summary>The process ended. A request still out is answered by the session with this failure (or had its
    /// reply already), so it finishes itself; this only says so — and the last reply stays shown.</summary>
    private void OnEnded(IPluginPanelSession session, PluginFailure failure)
    {
        lock (_gate) if (_closed || !ReferenceEquals(_session, session)) return;
        Change(s => s with { Host = Stopped(failure) });
    }

    private static PluginHostLine Stopped(PluginFailure f)
        => new(PluginHostLineKind.Stopped, PluginHostLine.StoppedText, [f.Sentence, .. f.StderrTail.TakeLast(5)]);

    private static bool IsFatal(PluginFailureKind k)
        => k is PluginFailureKind.Exited or PluginFailureKind.Timeout or PluginFailureKind.Protocol or PluginFailureKind.StartFailed;

    private bool IsCurrent(long seq) { lock (_gate) return !_closed && _inflight?.Seq == seq && seq == _seq; }

    private void Finish(long seq, PluginHostLine? host = null)
    {
        lock (_gate) { if (_inflight?.Seq != seq) return; (_inflight, _waitingSince) = (null, 0); }
        Change(s => s with { InFlight = false, Busy = false, Progress = null, Host = host ?? s.Host });
    }

    /// <summary>Where parameters resolve: the options' context, with this plugin and the document it holds.</summary>
    public PluginParamContext Context => _options.Context with { Manifest = _manifest, DocumentPath = DocumentPath };

    private (JsonObject? Values, IReadOnlyDictionary<string, string> Errors) Resolve()
    {
        Dictionary<string, string> texts;
        lock (_gate) texts = new Dictionary<string, string>(_values);
        var values = new JsonObject();
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in _manifest.ParamsOf(_manifest.TypeOf(texts)))
        {
            if (p.Kind == PluginParamKind.Readout) continue;
            var (node, error) = PluginParams.ResolveValue(p, texts.GetValueOrDefault(p.Name, ""), Context);
            if (error is not null) errors[p.Name] = error;
            else values[p.Name] = node;
        }
        return (errors.Count == 0 ? values : null, errors);
    }

    /// <summary>Builds the next state from the current one and applies it on the UI thread — unless
    /// <paramref name="still"/>, asked there, says the change no longer applies.</summary>
    private void Change(Func<PluginPanelState, PluginPanelState> next, Func<bool>? still = null)
    {
        _post(() =>
        {
            PluginPanelState s;
            lock (_gate)
            {
                if (_closed) return;
                // _gate is re-entrant, so the predicate and the builder may take it too.
                if (still is not null && !still()) return;
                s = _state = next(_state);
            }
            StateChanged?.Invoke(s);
        });
    }

    private static TimeSpan? Secs(double? s) => s is { } v ? TimeSpan.FromSeconds(v) : null;

    private static string Describe(TimeSpan t)
        => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0.#} min" : t.TotalSeconds >= 1 ? $"{t.TotalSeconds:0.#} s" : $"{t.TotalMilliseconds:0} ms";
}

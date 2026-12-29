// brief-em3d-145 — 3D EM runs on another computer, from this window: which host a run goes to and the questions it asks, a run
// taken up again when its workspace opens, and what quitting does to one.

using Avalonia.Controls;
using Avalonia.Threading;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.ViewModels;

/// <summary>Where one EM run goes and what it may use there: the limits in Settings ▸ Solvers are this computer's, and a host has its own.</summary>
internal sealed record EmRunPlace(RemoteRunRequest? Remote)
{
    public int? Cores => Remote is null ? EmSolveCorePreference.Preferred : null;
    public EmergeDevice EmergeOn => Remote is null ? EmEmergeDevicePreference.Preferred : EmergeDevice.Auto;
    public long? MemoryCeiling => Remote is null ? EmMemoryLimitPreference.CeilingBytes : null;
}

public partial class WorkspaceViewModel
{
    /// <summary>The runs going on a host, by the descriptor <see cref="_emWorkInFlight"/> has for them, with what ends each.</summary>
    private readonly Dictionary<string, (RemoteRunRequest Request, Action Cancel)> _remoteRuns = [];

    /// <summary>The host a run of <paramref name="setup"/> goes to: Settings ▸ Remote's choice for its kind. Meshing alone stays here.</summary>
    private RemoteRunRequest? RemoteFor(EmSetup setup, bool meshOnly) => meshOnly ? null : RemoteFor(Em3dHostSolvers.WorkOf(setup));

    /// <summary>The host a run goes to, with the questions it may have; null for this computer.</summary>
    private RemoteRunRequest? RemoteFor(RemoteWork work)
        => EmRunHost.For(work) is { } host ? RemoteTo(host, work) : null;

    private RemoteRunRequest RemoteTo(RemoteHost host, RemoteWork work)
        => new(host) { Work = work, Busy = AskAboutBusyHost, Replace = AskAboutEarlierRun, Lacks = AskAboutWhatIsLacking, SendKit = kit => AskAboutKit(host, kit) };

    /// <summary>R-em3d146-9 — that circuitRF does not have settings this design uses.</summary>
    private RemoteAnswer AskAboutWhatIsLacking(RemoteLacks lacks)
        => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (ResolveOwner(null) is not { } owner) return RemoteAnswer.Cancel;
            var answer = await new SaveChangesDialog(lacks.Sentence, saveLabel: "Run Anyway", dontSaveLabel: "Run Here", cancelLabel: "Cancel",
                                                     title: $"circuitRF {lacks.Version} on {lacks.Host.Display}").ShowDialog<SaveChangesResult>(owner);
            return answer switch { SaveChangesResult.Save => RemoteAnswer.Send, SaveChangesResult.DontSave => RemoteAnswer.RunHere, _ => RemoteAnswer.Cancel };
        }).GetAwaiter().GetResult();

    /// <summary>R-em3d146-14 — asked once for each kit and host.</summary>
    private bool AskAboutKit(RemoteHost host, RunKit kit)
        => Dispatcher.UIThread.InvokeAsync(async () => ResolveOwner(null) is { } owner &&
            await new SaveChangesDialog($"This run reads files of the process kit '{kit.Name}', which {host.Display} does not have. Copy {(kit.Whole ? "the kit" : "the files the run reads")} there? " +
                                        "Check first that the kit's licence allows it.", saveLabel: "Copy", dontSaveLabel: null, cancelLabel: "Cancel",
                                        title: "Copy a Process Kit").ShowDialog<SaveChangesResult>(owner) == SaveChangesResult.Save)
           .GetAwaiter().GetResult();

    /// <summary>R-em3d146-7 — a run by the host's own circuitRF, taken up again: its result is shown as if it had just finished.</summary>
    private async Task<bool> CollectCircuitRunAsync(RemoteRunRecord record)
    {
        string O(string key) => record.Options.GetValueOrDefault(key) ?? "";
        if (O("study") is { Length: > 0 } study) return TakeUpStudy(record, study);
        string host = record.Host.Display, label = $"{record.Title} on {host}", inFlight = $"the simulation '{record.Title}'";
        if (_remoteRuns.ContainsKey(inFlight)) return false;
        Messages.Info($"'{record.Title}' was sent to {host} on {record.Started.ToLocalTime():yyyy-MM-dd HH:mm}. Its results are collected now.");
        var live = Messages.BeginProgress($"Running '{label}'…");
        using var cts = new CancellationTokenSource();
        var cancellation = new RunCancellation($"the run of '{label}'", cts.Cancel);
        live.BindCancellation(cancellation);
        var control = new RunControl { Token = cts.Token, Progress = new Progress<RunProgress>(p => ReportRunProgress(live, label, p)) };
        var request = new RemoteRunRequest(record.Host) { Collect = record, Work = record.Work };
        _emWorkInFlight.Add(inFlight);
        _remoteRuns[inFlight] = (request, cancellation.Cancel);
        try
        {
            if (O("verb") == "1")
            {
                var answer = await Task.Run(() => HostServe.Collect(request, null, control, cts.Token));
                foreach (string n in answer.Notes) Messages.Info(n);
                foreach (string w in answer.Warnings) Messages.Warning(w);
                if (answer.Refusal is { } why) { live.Finish(MessageLevel.Error, why, keepBar: false); return false; }
                if (answer.Cancelled) { live.Finish(MessageLevel.Warning, "cancelled, no results written", keepBar: false); return false; }
                var files = answer.Publish(w => Messages.Warning(w));
                live.Finish(answer.Exit == 0 ? MessageLevel.Success : MessageLevel.Warning, answer.Exit == 0 ? "finished" : $"ended with exit code {answer.Exit}", keepBar: false);
                foreach (string f in files) Messages.Success("Wrote", f);
                return true;
            }
            var result = await Task.Run(() => HostCircuitRun.Collect(request, control));
            var open = _factory.DocumentDock?.VisibleDockables?.OfType<SchematicDocument>().FirstOrDefault(d => d.FilePath is { } f && SamePath(f, record.DocumentPath));
            await ShowCircuitRunAsync(result, live, label, record.ResultsRoot, O("results"), O("file") is { Length: > 0 } file ? file : null, open, null, 0);
            return true;
        }
        finally
        {
            cancellation.Finish();
            _remoteRuns.Remove(inFlight);
            _emWorkInFlight.Remove(inFlight);
        }
    }

    /// <summary>Simulate ▸ Run On: what its choice is for, which is the run the active document makes.</summary>
    internal RemoteWork RunOnWork => _factory.DocumentDock?.ActiveDockable switch
    {
        CircuitRF.Ui.ThreeD.C3dEditorDocument c3d => c3d.ViewModel.HostWork ?? RemoteWork.Em3d,
        EmSetupDocument em => em.ViewModel.HostWork,
        _ => RemoteWork.Circuit,
    };

    /// <summary>The Run button's tooltip: it names the host while runs go to one.</summary>
    public string RunToolTip => EmRunHost.For(RunOnWork) is { } host ? $"Run Analysis on {host.Display} (Ctrl+R)" : "Run Analysis (Ctrl+R)";

    /// <summary>Raised when the active document, and with it what Run On's choice is for, may have changed.</summary>
    internal event Action? RunOnChanged;

    internal void RaiseRunOn()
    {
        OnPropertyChanged(nameof(RunToolTip));
        RunOnChanged?.Invoke();
    }

    private RemoteAnswer AskAboutBusyHost(RemoteBusy busy)
        => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (ResolveOwner(null) is not { } owner) return RemoteAnswer.Send;
            var answer = await new SaveChangesDialog(busy.Sentence, saveLabel: "Send", dontSaveLabel: "Run Here", cancelLabel: "Cancel",
                                                     title: $"{busy.Host.Display} Is Busy").ShowDialog<SaveChangesResult>(owner);
            return answer switch { SaveChangesResult.Save => RemoteAnswer.Send, SaveChangesResult.DontSave => RemoteAnswer.RunHere, _ => RemoteAnswer.Cancel };
        }).GetAwaiter().GetResult();

    private bool AskAboutEarlierRun(string question)
        => Dispatcher.UIThread.InvokeAsync(async () => ResolveOwner(null) is { } owner &&
            await new SaveChangesDialog(question, saveLabel: "Stop It and Start This One", dontSaveLabel: null, cancelLabel: "Cancel",
                                        title: "An Earlier Run Is Still Going").ShowDialog<SaveChangesResult>(owner) == SaveChangesResult.Save)
           .GetAwaiter().GetResult();

    // ── taking a run up again ────────────────────────────────────────────────────────────────

    /// <summary>R-em3d145-15 — the runs left going when this workspace was last closed are followed again, and a Stop that could
    /// not be delivered then is delivered.</summary>
    private void TakeUpRemoteRuns(string cwsPath)
    {
        RemoteRunRecord.DeliverStops(text => Dispatcher.UIThread.Post(() => Messages.Info(text)));
        foreach (var record in RemoteRunRecord.All().Where(r => r.Debt == RemoteDebt.None && r.WorkspaceCws is { } ws && SamePath(ws, cwsPath)))
            _ = CollectRemoteRunAsync(record);
    }

    /// <summary>Follows <paramref name="record"/>'s run as if Simulate had just been pressed on what was sent. False when another
    /// circuitRF on this computer already does.</summary>
    internal async Task<bool> CollectRemoteRunAsync(RemoteRunRecord record)
    {
        if (record.Followed) return false;
        if (record.Work == RemoteWork.Circuit) return await CollectCircuitRunAsync(record);
        EmSetup setup;
        try { setup = EmSetupPersistence.Deserialize(record.SetupText); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or FormatException)
        {
            Messages.Error($"The run '{record.Title}' on {record.Host.Display} could not be taken up again: {e.Message}");
            return false;
        }
        if (setup.Name.Length == 0) setup.Name = record.Title;
        Messages.Info($"'{record.Title}' was sent to {record.Host.Display} on {record.Started.ToLocalTime():yyyy-MM-dd HH:mm}. Its results are collected now.");
        var panel = new EmSetupEditorViewModel(record.DocumentPath, setup.Clone(), embedded: true);
        var request = new RemoteRunRequest(record.Host) { Collect = record, Work = record.Work };
        return await RunEmSetupAsync(panel, setup, (_, control, _, place) => Em3dCollect.Run(record, control, default, place.Remote, ConfirmEmMemory),
                                     resultsRootOverride: record.ResultsRoot, takenUp: request);
    }

    // ── quitting ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// R-em3d145-18 — closing circuitRF while every run in flight is on a host loses none of them, so the question is another one:
    /// leave them running, stop them, or stay. Null when a run here is in flight too, or one that is not on its host yet.
    /// </summary>
    internal async Task<bool?> ConfirmDespiteRemoteRunsAsync(Window window)
    {
        if (_emWorkInFlight.Count == 0 || _emWorkInFlight.Any(w => !_remoteRuns.TryGetValue(w, out var r) || !r.Request.Sent)) return null;
        string hosts = string.Join(" and ", _remoteRuns.Values.Select(r => r.Request.Host.Display).Distinct());
        bool one = _emWorkInFlight.Count == 1;
        string what = DescribeEmWorkInFlight(_emWorkInFlight);
        var answer = await new SaveChangesDialog(
            $"{char.ToUpperInvariant(what[0])}{what[1..]} {(one ? "is" : "are")} still going on {hosts}, and can go on there after circuitRF closes. " +
            $"The results are collected when this workspace is next opened.",
            saveLabel: one ? "Leave It Running" : "Leave Them Running", dontSaveLabel: one ? "Stop It" : "Stop Them", cancelLabel: "Cancel",
            title: $"Running on {hosts}").ShowDialog<SaveChangesResult>(window);
        switch (answer)
        {
            case SaveChangesResult.Save:
                foreach (var (request, _) in _remoteRuns.Values) request.LeaveRunning();
                return true;
            case SaveChangesResult.DontSave:
                foreach (var (_, cancel) in _remoteRuns.Values.ToList()) cancel();
                // Each tells its host, or keeps the order for when the host can be reached again.
                for (int i = 0; i < 100 && _remoteRuns.Count > 0; i++) await Task.Delay(100);
                foreach (var (request, _) in _remoteRuns.Values) request.StopLater();
                _remoteRuns.Clear();
                return true;
            default: return false;
        }
    }

    /// <summary>A run here is lost by closing and the user accepted that; the ones on a host are not, and go on.</summary>
    internal void LeaveRemoteRunsGoing()
    {
        foreach (var (request, _) in _remoteRuns.Values) if (request.Sent) request.LeaveRunning();
    }

    /// <summary>The window stays open after all.</summary>
    internal void FollowRemoteRuns()
    {
        foreach (var (request, _) in _remoteRuns.Values) request.KeepFollowing();
    }

    /// <summary>Settings on its Remote page, from the host beside Simulate.</summary>
    internal void OpenRemoteSettings()
    {
        if (ResolveOwner(null) is not { } owner) return;
        var settings = new SettingsView(CurrentWorkspacePath is { } ws ? Path.GetDirectoryName(ws) : null);
        settings.SelectTab("Remote");
        settings.Show(owner);
    }
}

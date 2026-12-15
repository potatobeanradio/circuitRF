// brief-em3d-145 — 3D EM runs on another computer, from this window: which host a run goes to and the questions it asks, a run
// taken up again when its workspace opens, and what quitting does to one.

using Avalonia.Controls;
using Avalonia.Threading;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.Messages;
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

    /// <summary>The host a run of <paramref name="setup"/> goes to: Settings ▸ Remote's choice for 3D EM. Meshing stays here.</summary>
    private RemoteRunRequest? RemoteFor(EmSetup setup, bool meshOnly)
        => meshOnly || !EmRunHost.Applies(setup) || EmRunHost.Current is not { } host ? null
         : new RemoteRunRequest(host) { Busy = AskAboutBusyHost, Replace = AskAboutEarlierRun };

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
        var request = new RemoteRunRequest(record.Host) { Collect = record };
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
                return true;
            default: return false;
        }
    }

    /// <summary>A run here is lost by closing and the user accepted that; the ones on a host are not, and go on.</summary>
    internal void LeaveRemoteRunsGoing()
    {
        foreach (var (request, _) in _remoteRuns.Values) if (request.Sent) request.LeaveRunning();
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

// brief-em3d-146 M3 — the Optimizer's and the Yield view's runs on another computer: which host one goes to, what quitting knows
// of it, and one taken up again when its workspace opens. The panels keep everything else.

using Avalonia.Threading;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Ui.Docking;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Optimization;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Views.Dialogs;
using CircuitRF.Ui.Yield;

namespace CircuitRF.Ui.ViewModels;

public partial class WorkspaceViewModel
{
    private void WireStudyHost(OptimizerPanelViewModel panel)
    {
        panel.OnHost = (tuned, ask) => StudyOnHost(tuned, ask, panel.RunHere);
        panel.ConfirmPush = AskToPushAsync;
    }

    private void WireStudyHost(YieldPanelViewModel panel)
    {
        panel.OnHost = (tuned, ask) => StudyOnHost(tuned, ask, panel.RunHere);
        panel.ConfirmPush = AskToPushAsync;
    }

    private async Task<bool> AskToPushAsync(string question)
        => ResolveOwner(null) is not { } owner ||
           await new SaveChangesDialog(question, saveLabel: "Push", dontSaveLabel: null, cancelLabel: "Cancel", title: "Changed Since the Run Was Sent")
               .ShowDialog<SaveChangesResult>(owner) == SaveChangesResult.Save;

    /// <summary>The host a panel's run goes to, or null for this computer.</summary>
    private HostStudy? StudyOnHost(SchematicViewModel tuned, HostStudyAsk ask, Action runHere)
    {
        var request = ask.Same is { } same ? RemoteTo(same, RemoteWork.Circuit) : RemoteFor(RemoteWork.Circuit);
        if (request is null || !FindSchematicDocumentWithFrame(tuned, out var doc, out _)) return null;
        string name = doc.FilePath is { } path ? Path.GetFileNameWithoutExtension(path) : doc.Id, key = RunResultsWriter.SchematicKey(doc.FilePath, doc.Id);
        var what = new HostCircuit(Path.Combine(RunBaseDirectory(), key + ".cnl"), null, doc.FilePath)
        {
            Verb = ask.Verb, Title = name, WorkspaceCws = CurrentWorkspacePath, ResultsKey = key, ResultsFile = tuned.EditModel.ResultsFileName,
        };
        return StudyOn(request, what, ask, ask.Drawn, ask.Same is null ? runHere : null);
    }

    private HostStudy StudyOn(RemoteRunRequest request, HostCircuit what, HostStudyAsk ask, IReadOnlyDictionary<string, string>? drawn, Action? runHere)
    {
        string host = request.Host.Display, inFlight = StudyInFlight(ask.Verb, what.Title);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ask.Cancellation);
        bool going = false;
        string last = "";
        var control = new RunControl
        {
            Token = cts.Token,
            // Until the run is going, what it waits for; from then on the run's own reports say more.
            Progress = new Progress<RunProgress>(p => { if (!going && p.Stage.Length > 0 && p.Stage != last) { last = p.Stage; ask.Stage($"{host}: {p.Stage}"); } }),
        };
        _emWorkInFlight.Add(inFlight);
        _remoteRuns[inFlight] = (request, cts.Cancel);
        return new HostStudy(request, what, control)
        {
            Drawn = drawn,
            Stage = text => { going = true; ask.Stage(text); },
            Say = (warning, text) => Dispatcher.UIThread.Post(() => { if (warning) Messages.Warning(text); else Messages.Info(text); }),
            Over = () => Dispatcher.UIThread.Post(() =>
            {
                _emWorkInFlight.Remove(inFlight);
                _remoteRuns.Remove(inFlight);
                cts.Dispose();
                // R-em3d146-18 — never moved here by itself: it could be hours of work nobody asked this computer to do.
                if (request.NotRun && runHere is not null)
                    Messages.PostAction(MessageLevel.Info, $"{char.ToUpperInvariant(inFlight[0])}{inFlight[1..]} was not run on {host}.", "Run Here", () => { runHere(); return Task.CompletedTask; });
            }),
        };
    }

    private static string StudyInFlight(string verb, string name) => verb switch
    {
        "optimize" => $"the optimization of '{name}'",
        "sensitivity" => $"the sensitivity run of '{name}'",
        _ => $"the yield run of '{name}'",
    };

    /// <summary>R-em3d146-28 — the panel follows the run again from where it is, on the design as it was sent.</summary>
    private bool TakeUpStudy(RemoteRunRecord record, string kind)
    {
        string O(string key) => record.Options.GetValueOrDefault(key) ?? "";
        string verb = kind == "optimize" ? "optimize" : kind == "sensitivity" ? "sensitivity" : "yield", host = record.Host.Display;
        string what = StudyInFlight(verb, record.Title);
        if (_remoteRuns.ContainsKey(what)) return false;
        if (kind == "optimize" && O("do") == "sensitivity")
        {
            // A few minutes of work on a result that was on the panel when circuitRF closed, and is not now.
            (record with { Debt = RemoteDebt.Remove }).Write();
            RemoteRunRecord.DeliverStops(text => Dispatcher.UIThread.Post(() => Messages.Info(text)));
            return false;
        }
        if (!File.Exists(record.DocumentPath))
        {
            Messages.Warning($"{char.ToUpperInvariant(what[0])}{what[1..]} is on {host}, and its schematic is no longer here: {record.DocumentPath}. Settings ▸ Remote lists the run.");
            return false;
        }
        OpenOrActivateSchematic(record.DocumentPath);
        if (_factory.DocumentDock?.VisibleDockables?.OfType<SchematicDocument>().FirstOrDefault(d => d.FilePath is { } f && SamePath(f, record.DocumentPath)) is not { } doc) return false;

        var request = new RemoteRunRequest(record.Host) { Collect = record, Work = record.Work };
        var circuit = new HostCircuit(O("netlist") is { Length: > 0 } n ? n : record.DocumentPath, record.DocumentText, record.DocumentPath)
        {
            Verb = verb, Title = record.Title, WorkspaceCws = record.WorkspaceCws, ResultsKey = O("results"), ResultsFile = O("file") is { Length: > 0 } file ? file : null,
        };
        HostStudy? Host(SchematicViewModel _, HostStudyAsk ask) => StudyOn(request, circuit, ask, HostStudy.DrawnOf(record), null);
        var bench = doc.NavFrames[0].Session;
        string? header = InstancesRootHeaderOf(doc);
        Messages.Info($"{char.ToUpperInvariant(what[0])}{what[1..]} was sent to {host} on {record.Started.ToLocalTime():yyyy-MM-dd HH:mm}. It is followed again now.");
        if (kind == "optimize")
        {
            WireOptimizerPanel();
            ShowToolPanelCore(DockPanelIds.Optimizer);
            if (_factory.OptimizerTool?.Panel is not { } optimizer) return false;
            if (!ReferenceEquals(optimizer.Tuned, bench)) optimizer.SetActiveSchematic(bench, header);
            return optimizer.TakeUp(record, Host);
        }
        WireYieldPanel();
        ShowToolPanelCore(kind == "sensitivity" ? DockPanelIds.Sensitivity : DockPanelIds.Yield);
        if ((kind == "sensitivity" ? _factory.SensitivityTool?.Panel : _factory.YieldTool?.Panel) is not { } panel) return false;
        if (!ReferenceEquals(panel.Tuned, bench)) panel.SetActiveSchematic(bench, header);
        return panel.TakeUp(kind, record, Host);
    }
}

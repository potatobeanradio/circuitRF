using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Plugins;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.ViewModels;

// brief-plg-1 — Tools ▸ Plugins: ask once, open the parameter dialog, run the plugin, place what it staged. Every step
// that is not drawing — the session, the parameters, the placement — is src/Design/Plugins, which the command line
// calls too.
public partial class WorkspaceViewModel : IPluginInstanceHost
{
    /// <summary>A schematic instance's right-click row: the plugin starts with <paramref name="context"/> in <c>hello</c> (brief S2L-1).</summary>
    public void OpenPluginOnInstance(PluginEntry entry, JsonObject context) => _ = OpenPluginAsync(entry, null, context);

    /// <summary>
    /// <b>Revert to S-Parameters</b> (brief S2L-2 R-s2l2-5): the instance goes back to the part its cell replaced, under its own restore point,
    /// and the schematic's tab is read again. The cell stays in the workspace.
    /// </summary>
    public void RevertToSParameters(string schematicPath, string instanceName)
    {
        if (WorkspaceRootDir is not { } root) { Messages.Warning("Revert to S-Parameters needs an open workspace."); return; }
        _ = Task.Run(async () =>
        {
            var result = PluginRevert.Revert(root, schematicPath, instanceName);
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (!result.Ok) { Messages.Warning($"{instanceName} was not reverted: {result.Refusal}"); return; }
                Messages.Info($"{instanceName} is an S-parameter block again. The cell is still in the workspace." + (result.Checkpoint is null ? "" : " One restore undoes it."), schematicPath);
                await ReloadDocumentsAt([Path.GetFullPath(schematicPath)]);
            });
        });
    }

    /// <summary>The instance menu's "get this plugin" row: Settings ▸ Plugins, on that listed plugin.</summary>
    public void OpenPluginSettingsAt(string pluginId)
    {
        if (ResolveOwner(null) is not { } owner) return;
        var settings = new SettingsView(CurrentWorkspacePath is { } ws ? Path.GetDirectoryName(ws) : null);
        settings.SelectPlugin(pluginId);
        settings.Show(owner);
    }

    /// <summary>Opens <paramref name="entry"/> from the menu: refuses what cannot run here, asks permission the first
    /// time, then opens a <c>panel</c> plugin's window (brief-plg-2) or an <c>action</c> plugin's parameter dialog.</summary>
    /// <param name="documentPath">A plugin document to open in the panel (X1), or null.</param>
    /// <param name="context">What <c>hello.context</c> carries when the plugin was offered from a schematic instance (brief S2L-1), or null.</param>
    internal async Task OpenPluginAsync(PluginEntry entry, string? documentPath = null, JsonObject? context = null)
    {
        if (ResolveOwner(null) is not { } window) return;
        // Re-read, so a plugin edited in a linked folder starts as it now stands.
        entry = PluginCatalog.Read(entry.Directory, entry.Source);
        if (PluginHost.UnavailableReason(entry) is { } unavailable) { Messages.Warning($"{entry.DisplayName} {unavailable}."); return; }

        var policy = PluginHost.Policy;
        if (!policy.Allowed) { Messages.Warning(policy.Reason); return; }

        var trust = PluginHost.Trust();
        if (trust.Decide(entry.Directory) == PluginTrustDecision.Unknown)
        {
            if (await PluginTrustDialog.AskAsync(window, entry) is not { } answer) return;
            // Allow goes through the one allowing step — it makes an outside install's Python environment first.
            if (!answer) PluginHost.RecordPermission(entry.Directory, false);
            else if (await PluginAllow.AllowAsync(window, entry) is { } notAllowed)
            {
                Messages.Warning($"{entry.DisplayName} was not allowed: {notAllowed}");
                return;
            }
            trust = PluginHost.Trust();
        }
        if (trust.Decide(entry.Directory) != PluginTrustDecision.Allowed)
        {
            Messages.Warning($"{entry.DisplayName} is not allowed to run on this machine. Settings ▸ Plugins changes that.");
            return;
        }
        if (await PluginAllow.PrepareLinkedAsync(window, entry) is { } notReady) { Messages.Warning($"{entry.DisplayName} cannot start: {notReady}"); return; }

        string? workspaceDir = CurrentWorkspacePath is { } cws ? Path.GetDirectoryName(cws) : null;
        if (entry.Manifest!.Kind == PluginKind.Panel) { await OpenPluginDocumentAsync(window, window, entry, trust, workspaceDir, documentPath, context); return; }
        if (entry.Manifest.Kind == PluginKind.Window) { await OpenWindowPluginAsync(window, entry, trust, workspaceDir, context); return; }
        await PluginActionDialog.ShowAsync(window, entry, workspaceDir,
            (values, keep, progress, cancel) => RunPluginAsync(window, entry, trust, workspaceDir, values, keep, progress, cancel, context));
    }

    /// <summary>
    /// Settings ▸ On Launch ▸ Action on a plugin: opens it as the menu does, permission included. One that is not installed any more
    /// is said, and the shell stays on Welcome.
    /// </summary>
    private void OpenLaunchPlugin(string? pluginId)
    {
        IReadOnlyList<PluginEntry> entries;
        try { entries = PluginHost.Discover(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { entries = []; }
        if (entries.FirstOrDefault(e => e.Manifest?.Id == pluginId && pluginId is not null) is { } entry) _ = OpenPluginAsync(entry);
        else Messages.Warning($"The plugin set to open on launch, {pluginId ?? "none named"}, is not installed. Settings ▸ General ▸ On Launch changes that.");
    }

    /// <summary>Tools ▸ Plugins ▸ Manage Plugins… — Settings, open on its Plugins tab (brief-plg-6 §4).</summary>
    internal void OpenPluginSettings()
    {
        if (ResolveOwner(null) is not { } owner) return;
        var settings = new SettingsView(CurrentWorkspacePath is { } ws ? Path.GetDirectoryName(ws) : null);
        settings.SelectTab("Plugins");
        settings.Show(owner);
    }

    /// <summary>The <c>unsaved</c> host call's answer, asked for on a plugin's thread and read on the window's.</summary>
    private Task<IReadOnlyList<string>> UnsavedFilesForPluginAsync(CancellationToken ct)
        => Dispatcher.UIThread.InvokeAsync(UnsavedFiles, DispatcherPriority.Normal, ct).GetTask();

    /// <summary>Asks about files a run is about to read as last saved: Save, Use Saved or Cancel, once for all of them. A cell edited inside another's tab is saved from its session.</summary>
    internal async Task<bool> SaveBeforeRunAsync(IReadOnlyList<string> files, Window owner)
    {
        var dialog = new Views.Dialogs.SaveChangesDialog(UnsavedRunText(files), dontSaveLabel: "Use Saved", title: "Unsaved Changes");
        await dialog.ShowDialog(owner);
        if (dialog.Result == Views.Dialogs.SaveChangesResult.DontSave) return true;
        if (dialog.Result != Views.Dialogs.SaveChangesResult.Save) return false;
        foreach (string file in files)
        {
            if (FindOpenDocument(file) is { } open && IsOwnWorkUnsaved(open)) { if (!await SaveDockableForClose(open, owner)) return false; }
            else if (_registry.TryGet(file, out var drawn) && drawn is not null)
            {
                SchematicPersistence.SaveToFile(file, drawn.EditModel, Path.GetFileNameWithoutExtension(file));
                NotifySessionSaved(file);
            }
            else if (_layoutRegistry.TryGet(file, out var laid) && laid is not null)
            {
                CircuitRF.Design.Layout.LayoutPersistence.SaveToFile(file, laid.Model);
                laid.MarkSaved();
                NotifyLayoutSessionSaved(file);
            }
        }
        return !UnsavedFiles().Intersect(files, StringComparer.OrdinalIgnoreCase).Any();
    }

    internal static string UnsavedRunText(IReadOnlyList<string> files)
        => (files.Count == 1 ? $"'{Path.GetFileName(files[0])}' has" : $"{string.Join(", ", files.Take(5).Select(f => $"'{Path.GetFileName(f)}'"))}{(files.Count > 5 ? $" and {files.Count - 5} more" : "")} have")
         + $" unsaved changes, and the run reads files as saved. Save {(files.Count == 1 ? "it" : "them")} first?";

    /// <summary>The <c>schematic</c> host call's answer, likewise.</summary>
    private Task<PluginSchematic?> OpenSchematicForPluginAsync(string? path, CancellationToken ct)
        => Dispatcher.UIThread.InvokeAsync(() => OpenSchematicForPlugin(path), DispatcherPriority.Normal, ct).GetTask();

    /// <summary>
    /// A plugin's <c>open</c> (<c>plugins.md</c> §8): <see cref="OpenDocumentByPath"/>, but a document already open here is
    /// read again with <c>reload</c>, through <see cref="ReloadDocumentsAt"/> as a restore is, unless it has unsaved changes,
    /// which are never dropped. With <c>focus: false</c> its tab is selected, or a reloaded one keeps whether it was, and no
    /// window comes forward: a plugin that refreshes a preview on every edit must not take its own window's keyboard away.
    /// One at a time, and answered once the document is open: a layout is read off the UI thread, and a plugin's next
    /// <c>open</c> of it, sent as soon as this one is answered, must find its tab.
    /// </summary>
    internal async Task<(string? Error, bool Reloaded)> OpenForPluginAsync(PluginOpen open)
    {
        await _pluginOpens.WaitAsync();
        try
        {
            string path = Path.GetFullPath(open.Path), name = Path.GetFileName(path);
            if (FindOpenDocument(path) is not { } tab)
            {
                if (!path.EndsWith(".clay", StringComparison.OrdinalIgnoreCase))
                    return (OpenDocumentByPath(path) ? null : $"circuitRF could not open {name}.", false);
                if (!File.Exists(path)) return ($"{name} is not on disk.", false);
                await OpenOrActivateLayoutAsync(path);
                return (FindOpenDocument(path) is null && !IsOpenInAnotherWindow(path) ? $"circuitRF could not open {name}." : null, false);
            }
            if (open.Reload)
            {
                if (UnsavedFiles().Contains(path, StringComparer.OrdinalIgnoreCase))
                    return ($"{name} has unsaved changes in circuitRF, so it was not read again.", false);
                // the tab is closed to be read again, so with the file gone it would take the last copy with it
                if (!File.Exists(path)) return ($"{name} is not on disk, so it was not read again.", false);
                await ReloadDocumentsAt([path]);
                if (FindOpenDocument(path) is not { } again) return ($"circuitRF could not read {name} again.", false);
                // the same tab: a kind ReloadDocumentsAt does not reopen (a Smith chart, harmonicaRF, wBond), or a close that failed
                if (ReferenceEquals(again, tab)) return ($"circuitRF cannot read {name} again while it is open.", false);
                if (open.Focus) ActivateOpenDocument(again);
                return (null, true);
            }
            if (open.Focus) ActivateOpenDocument(tab);
            else _factory.SetActiveDockable(tab);
            return (null, false);
        }
        finally { _pluginOpens.Release(); }
    }

    private readonly SemaphoreSlim _pluginOpens = new(1, 1);

    private bool IsOpenInAnotherWindow(string path)
        => Views.WorkspaceLocator.AllWindows().Any(w => w.DataContext is WorkspaceViewModel other && !ReferenceEquals(other, this)
                                                     && other.FindOpenDocument(path) is not null);

    /// <summary>
    /// The schematic at <paramref name="path"/>, or the one in front for null, extracted as Simulate extracts it: from the open session where
    /// there is one, and with the open sessions of the cells under it. Nothing is saved, and netlist.cnl is not written. A file open nowhere is
    /// read without opening it. Null when none is named and none is in front.
    /// </summary>
    internal PluginSchematic? OpenSchematicForPlugin(string? path)
    {
        SchematicEditModel model;
        if (path is not null)
        {
            path = Path.GetFullPath(path);
            if (_registry.TryGet(path, out var open)) model = open!.EditModel;
            else
            {
                model = SchematicPersistence.LoadFromFile(path).model;
                model.HostWorkspaceRoot = CurrentWorkspaceRoot;
            }
        }
        else
        {
            if ((ActiveSchematicDocument ?? _lastActiveSchematicDoc) is not { } doc) return null;
            (model, path) = (doc.ViewModel.EditModel, doc.FilePath is { } f ? Path.GetFullPath(f) : null);
        }
        string name = path is null ? "untitled" : Path.GetFileNameWithoutExtension(path);
        var (extracted, problems) = ExtractForRun(model, name);
        return PluginSchematic.Of(model, extracted, problems, path, name);
    }

    private async Task<PluginRunAnswer> RunPluginAsync(
        Window window, PluginEntry entry, PluginTrustStore trust, string? workspaceDir,
        JsonObject values, bool keepStaging, Action<PluginProgress> progress, CancellationToken cancel, JsonObject? context = null)
    {
        var manifest = entry.Manifest!;
        using var log = PluginLog.Open(manifest.Id);
        var started = PluginSession.Start(entry, new PluginStartOptions
        {
            Trust = trust, Policy = PluginHost.Policy, WorkspaceDir = workspaceDir, KeepStaging = keepStaging,
            Log = log.Write, Verbs = CircuitRF.Cli.PluginVerbs.Instance, UnsavedFiles = UnsavedFilesForPluginAsync, OpenSchematic = OpenSchematicForPluginAsync, ShowHelp = page => Task.FromResult(DocLauncher.OpenPlugin(manifest, page)), Context = context, FrequencyUnit = CircuitRF.Ui.Theming.PreferredUnits.Frequency,
        });
        if (started.Failure is { } refused) return Failed(refused);

        await using var session = started.Value!;
        session.Progress += progress;
        if (keepStaging) Messages.Info($"{manifest.Name} stages its files in {session.StagingDirectory}; they are kept.", session.StagingDirectory);

        var hello = await session.HelloAsync(cancel);
        if (hello.Failure is { } hf) return Failed(hf);

        var reply = await session.UpdateAsync(values, cancel);
        if (reply.Failure is { } uf) return Failed(uf);
        if (reply.Value!.HasError) return new PluginRunAnswer(false, reply.Value.Messages);

        return await PlacePluginAsync(window, entry, workspaceDir, session, values, reply.Value.Messages, cancel, null, context);

        PluginRunAnswer Failed(PluginFailure f) => PluginFailedAnswer(manifest, f);
    }

    /// <summary>A failure as the dialog or panel shows it, and posted to Messages.</summary>
    private PluginRunAnswer PluginFailedAnswer(PluginManifest manifest, PluginFailure f)
    {
        if (f.Kind == PluginFailureKind.Cancelled) return new PluginRunAnswer(false, [new PluginMessage("info", "Stopped.")]);
        var lines = new List<PluginMessage> { new("error", f.Sentence) };
        if (f.Kind is PluginFailureKind.Exited or PluginFailureKind.Protocol or PluginFailureKind.Timeout)
            lines.AddRange(f.StderrTail.TakeLast(5).Select(l => new PluginMessage("info", l)));
        Messages.Error($"{manifest.Name}: {f.Sentence}");
        return new PluginRunAnswer(false, lines);
    }

    /// <summary>
    /// <b>Place in workspace</b> — <c>commit</c>, then each staged cell through <see cref="PluginPlacement"/>, asking
    /// Replace or New name when a cell exists. The action dialog's OK and the panel's commit button both come here.
    /// </summary>
    /// <param name="layoutView">A panel's layout view by name, read from the reply it last drew — what a placed cell's
    /// <c>layout</c> names (brief-plg-3 §3). Null for an action plugin, which has no views.</param>
    private async Task<PluginRunAnswer> PlacePluginAsync(
        Window window, PluginEntry entry, string? workspaceDir, IPluginPanelSession session, JsonObject values,
        IReadOnlyList<PluginMessage> replyMessages, CancellationToken cancel, Func<string, PluginLayoutView?>? layoutView = null,
        JsonObject? context = null, Action<string, double?>? say = null)
    {
        var manifest = entry.Manifest!;
        if (workspaceDir is null)
            return new PluginRunAnswer(false, [.. replyMessages, new PluginMessage("error", "Open a workspace to place what this plugin makes.")]);

        var placed = await session.CommitAsync(values, cancel);
        if (placed.Failure is { } cf) return PluginFailedAnswer(manifest, cf);
        (string Name, string Text)? renamed = null;
        var answer = await PlaceStagedAsync(window, entry, workspaceDir, placed.Value!, layoutView, context, say, cancel, async (param, name) =>
        {
            var other = (JsonObject)values.DeepClone();
            other[param] = name;
            renamed = (param, name);
            return await session.CommitAsync(other, cancel);
        });
        return answer with { Renamed = answer.Close ? renamed : null };
    }

    /// <summary>§6.3's placement of cells a plugin staged — a commit's answer, or a <c>window</c> plugin's own
    /// <c>placed</c> (brief-plg-4 §3).</summary>
    private async Task<PluginRunAnswer> PlaceStagedAsync(
        Window window, PluginEntry entry, string workspaceDir, PluginPlaced placed, Func<string, PluginLayoutView?>? layoutView,
        JsonObject? context = null, Action<string, double?>? say = null, CancellationToken cancel = default,
        Func<string, string, Task<PluginOutcome<PluginPlaced>>>? rename = null)
    {
        var manifest = entry.Manifest!;
        if (placed.HasError) return new PluginRunAnswer(false, placed.Messages);
        if (placed.Cells.Count == 0) return new PluginRunAnswer(false, [.. placed.Messages, new PluginMessage("warning", $"{manifest.Name} placed nothing.")]);

        // Cells that go in one folder are asked about once, together (§6.3): replace them all, or all under another name.
        bool over = false;
        while (!over && placed.Folder is { } folder && PluginPlacement.FolderState(workspaceDir, placed) is not PlacedFolderState.Free and var state)
        {
            bool can = state == PlacedFolderState.Taken;
            var (choice, chosen) = await CellExistsDialog.AskAsync(window, workspaceDir, folder, "Place in Workspace",
                CellExistsDialog.FolderQuestion(placed.Cells.Count, can), heading: $"{folder} already exists", canReplace: can);
            if (choice == CellExistsChoice.Cancel) return new PluginRunAnswer(false, [new PluginMessage("info", "Nothing was placed.")]);
            if (choice == CellExistsChoice.Replace)
            {
                if (OpenDocumentIn(Path.Combine(workspaceDir, folder)) is { } open)
                    return new PluginRunAnswer(false, [new PluginMessage("error", $"{Path.GetFileName(open)} is open, so nothing was replaced. Close it and place again.")]);
                if (UnsavedIn(Path.Combine(workspaceDir, folder)) is { } edited)
                    return new PluginRunAnswer(false, [new PluginMessage("error", $"{Path.GetFileName(edited)} has unsaved changes, so nothing was replaced. Save it and place again.")]);
                over = true;
            }
            else if (rename is null || placed.NameParam is null) placed = placed with { Folder = chosen };
            else
            {
                var again = await rename(placed.NameParam, chosen);
                if (again.Failure is { } f) return PluginFailedAnswer(manifest, f);
                placed = again.Value!;
                if (placed.HasError) return new PluginRunAnswer(false, placed.Messages);
                if (placed.Folder == folder) return new PluginRunAnswer(false, [new PluginMessage("error", $"{manifest.Name} kept the name {folder}, so nothing was placed.")]);
            }
        }

        var names = new List<string>();
        var swapped = new List<string>();
        string? last = null;
        // Convert Again (brief S2L-2 R-s2l2-5): the plugin was opened on a derived cell's instance, and what it places goes over that cell
        string? placeOver = context?["convertAgain"]?["cell"]?.GetValue<string>();
        foreach (var cell in placed.Cells)
        {
            if (cancel.IsCancellationRequested)
                return new PluginRunAnswer(false, [new PluginMessage("info", $"Stopped after {names.Count} of {placed.Cells.Count} cells.")]);
            say?.Invoke($"Placing {cell.Name ?? manifest.IdTail}, {names.Count + 1} of {placed.Cells.Count}", (double)names.Count / placed.Cells.Count);
            // A cell that replaces an instance rewrites that schematic: an unsaved edit in its tab would be lost to the reload, so it is saved first.
            if (cell.Replaces is { } replaces)
            {
                string target = Path.GetFullPath(Path.IsPathRooted(replaces.Schematic) ? replaces.Schematic : Path.Combine(workspaceDir, replaces.Schematic));
                if (_openDocsByPath.FirstOrDefault(kv => string.Equals(Path.GetFullPath(kv.Key), target, StringComparison.OrdinalIgnoreCase)).Value
                        is CircuitRF.Ui.Schematic.SchematicDocument { IsDirty: true })
                    return new PluginRunAnswer(false, [new PluginMessage("error",
                        $"Save {Path.GetFileName(target)} first: placing {cell.Name ?? manifest.IdTail} replaces {replaces.Instance} in it, and the file is read again afterwards.")]);
            }
            var request = new PluginPlacementRequest(workspaceDir, manifest, cell, placed.Messages,
                Layout: cell.LayoutView is { } lv ? layoutView?.Invoke(lv) : null,
                CellName: placeOver is not null && placed.Cells.Count == 1 ? placeOver : null,
                Replace: over || placeOver is not null && placed.Cells.Count == 1) { Folder = placed.Folder, RestorePoint = names.Count == 0 };
            var result = await Task.Run(() => PluginPlacement.Place(request));
            while (result.Outcome == PluginPlacementOutcome.NameTaken)
            {
                var (choice, chosen) = await CellExistsDialog.AskAsync(window, workspaceDir, result.CellName, "Place in Workspace",
                    $"Replace writes {manifest.Name}'s files over that cell's views of the same kinds; its other files stay as they are. " +
                    "A restore point is taken first. Or place it under another name:");
                if (choice == CellExistsChoice.Cancel) return new PluginRunAnswer(false, [new PluginMessage("info", "Nothing was placed.")]);
                if (choice == CellExistsChoice.Replace && OpenDocumentIn(Path.Combine(workspaceDir, result.CellName)) is { } open)
                    return new PluginRunAnswer(false, [new PluginMessage("error", $"{Path.GetFileName(open)} is open, so cell {result.CellName} was not replaced. Close it and try again.")]);
                if (choice == CellExistsChoice.Replace && UnsavedIn(Path.Combine(workspaceDir, result.CellName)) is { } edited)
                    return new PluginRunAnswer(false, [new PluginMessage("error", $"{Path.GetFileName(edited)} has unsaved changes, so cell {result.CellName} was not replaced. Save it and try again.")]);
                request = request with { Replace = choice == CellExistsChoice.Replace, CellName = choice == CellExistsChoice.NewName ? chosen : result.CellName };
                result = await Task.Run(() => PluginPlacement.Place(request));
            }
            if (result.Outcome == PluginPlacementOutcome.Refused)
                return new PluginRunAnswer(false, [.. result.Refusals.Select(r => new PluginMessage("error", r))]);
            names.Add(result.CellName);
            swapped.AddRange(result.Written.Where(w => w.EndsWith(".csch", StringComparison.OrdinalIgnoreCase)
                                                       && cell.Replaces is not null && w == Path.GetFullPath(Path.IsPathRooted(cell.Replaces.Schematic) ? cell.Replaces.Schematic : Path.Combine(workspaceDir, cell.Replaces.Schematic))));
            foreach (string note in result.Notes)
                Messages.Post(CircuitRF.Ui.Messages.MessageLevel.Warning, $"{manifest.Name}, {result.CellName}: {note}");
            foreach (string bad in result.Shorts)
                Messages.Post(CircuitRF.Ui.Messages.MessageLevel.Error, $"{manifest.Name}, {result.CellName}: {bad}");
            last = result.CellDir;
        }

        _factory.ProjectTreeTool?.Refresh();
        if (last is not null) _factory.ProjectTreeTool?.Reveal(last);
        // the schematic the swap rewrote is read again, so its tab shows the cell where the part was
        if (swapped.Count > 0) await ReloadDocumentsAt(swapped);
        foreach (var m in placed.Messages.Where(m => !m.IsError))
            Messages.Post(m.Severity == "warning" ? CircuitRF.Ui.Messages.MessageLevel.Warning : CircuitRF.Ui.Messages.MessageLevel.Info, $"{manifest.Name}: {m.Text}");
        string done = placed.Folder is { } into ? $"{manifest.Name} {manifest.Version} placed {names.Count} cells in {into}."
            : $"{manifest.Name} {manifest.Version} placed {(names.Count == 1 ? "cell" : "cells")} {string.Join(", ", names)}.";
        Messages.Info(done, last);
        return new PluginRunAnswer(true, [new PluginMessage("info", done)]) { Cells = names };
    }

    /// <summary>
    /// Starts a <c>window</c> plugin (brief-plg-4 §3): <c>hello</c>, then circuitRF draws nothing and answers what it
    /// sends — <c>placed</c> places as a commit does, <c>open</c> opens a document, <c>host</c> calls are answered — until
    /// it exits. One at a time per plugin; a second start says it is running, since its window is not ours to raise.
    /// While it starts, a "Starting" row in Messages (once the start is slow) has a Cancel that ends it; when that row
    /// settles is <see cref="WindowPluginStart"/>'s rule.
    /// </summary>
    private async Task OpenWindowPluginAsync(Window owner, PluginEntry entry, PluginTrustStore trust, string? workspaceDir, JsonObject? context = null)
    {
        var manifest = entry.Manifest!;
        // Not opened for a plugin already running, which Start refuses: opening empties the file that session is writing.
        var log = PluginWindows.IsRunning(manifest.Id) ? null : PluginLog.Open(manifest.Id);
        string title = $"Starting {manifest.Name}", running = $"{manifest.Name} {manifest.Version} is running in its own window.";
        var stop = new CancellationTokenSource();
        var cancellation = new RunCancellation($"starting {manifest.Name}", stop.Cancel);
        var row = new DeferredProgressRow(Messages, title, TimeSpan.FromMilliseconds(LayoutOpenProgressAppearsAfterMs), cancellation);
        var start = new WindowPluginStart();
        void Settle(MessageLevel level, string text)   // UI thread: the row says it, or Messages does when the row never appeared
        {
            cancellation.Finish();
            if (!row.Finish(level, text)) Messages.Post(level, text);
        }
        void Started() { if (start.Settle()) Settle(MessageLevel.Info, running); }
        var started = PluginWindows.Start(entry, new PluginStartOptions
        {
            Trust = trust, Policy = PluginHost.Policy, WorkspaceDir = workspaceDir, Log = log is null ? null : log.Write,
            Verbs = CircuitRF.Cli.PluginVerbs.Instance, UnsavedFiles = UnsavedFilesForPluginAsync, OpenSchematic = OpenSchematicForPluginAsync, ShowHelp = page => Task.FromResult(DocLauncher.OpenPlugin(manifest, page)), Context = context, FrequencyUnit = CircuitRF.Ui.Theming.PreferredUnits.Frequency,
            WindowPlaced = placed => Dispatcher.UIThread.InvokeAsync(async () =>
            {
                Started();
                if (workspaceDir is null) return new PluginWindowAnswer([], "Open a workspace to place what this plugin makes.");
                var answer = await PlaceStagedAsync(owner, entry, workspaceDir, placed, null, context);
                foreach (var m in answer.Messages.Where(m => m.IsError)) Messages.Error($"{manifest.Name}: {m.Text}");
                return answer.Close
                    ? new PluginWindowAnswer(answer.Cells, null)
                    : new PluginWindowAnswer([], string.Join(" ", answer.Messages.Select(m => m.Text)));
            }),
            WindowOpen = open => Dispatcher.UIThread.InvokeAsync(() =>
            {
                Started();
                return OpenForPluginAsync(open);
            }),
        });
        if (started.Failure is { } refused)
        {
            log?.Dispose();
            start.Settle();
            if (refused.Kind == PluginFailureKind.AlreadyRunning) Settle(MessageLevel.Info, refused.Sentence);
            else Settle(MessageLevel.Warning, $"{manifest.Name}: {refused.Sentence}");
            return;
        }

        var session = started.Value!;
        bool reported = false;
        void Closed(PluginFailure f)   // UI thread: said once, whether Ended or a failed hello gets here first
        {
            if (reported) return;
            reported = true;
            var (level, text, file) = WindowPluginEnded(manifest, f, session.ExitCode);
            // A row still up says the start ended; the line under it says why, and links the log (a settled row has no link).
            if (start.Settle()) { cancellation.Finish(); row.Finish(level, $"{manifest.Name} closed while it was starting."); }
            Messages.Post(level, text, file);
        }
        session.Ended += f =>
        {
            Dispatcher.UIThread.Post(() => Closed(f));
            _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => log?.Dispose(), TaskScheduler.Default);
        };
        // Counted here, on the session's reader, so a progress sent before hello is counted before hello's answer is,
        // whatever order the UI thread then runs the two in.
        string? said = null;
        session.Progress += p =>
        {
            bool settles = start.Progress(p.Fraction, p.Text);
            Dispatcher.UIThread.Post(() =>
            {
                if (settles) { Settle(MessageLevel.Info, running); return; }
                said = p.Text ?? (p.Fraction is null ? null : said);   // a clear empties the row's text
                row.Report(title, said, p.Fraction * 100, p.Fraction is null);   // a no-op once the row has settled
            });
        };
        // Cancel, before hello or after it: hello stops waiting, and the plugin is sent bye and then killed.
        stop.Token.Register(() =>
        {
            if (start.Settle()) Settle(MessageLevel.Info, $"{manifest.Name} was stopped while it was starting.");
            _ = session.ByeAsync().ContinueWith(_ => log?.Dispose(), TaskScheduler.Default);
        });
        var hello = await session.HelloAsync(stop.Token);
        if (hello.Failure is { } hf)
        {
            if (hf.Kind != PluginFailureKind.Cancelled) Closed(hf);
            await session.ByeAsync();
            return;
        }
        if (start.Hello()) Settle(MessageLevel.Info, running);
    }

    /// <summary>What Messages says when a window plugin's session ends. A clean exit is its one sentence. Any other end
    /// (a non-zero exit code, a protocol error, a deadline) adds the last five stderr lines, as
    /// <see cref="PluginFailedAnswer"/> does, and links the session's log (<see cref="PluginLog"/>) so one click opens
    /// the rest.</summary>
    internal static (CircuitRF.Ui.Messages.MessageLevel Level, string Text, string? Log) WindowPluginEnded(PluginManifest manifest, PluginFailure f, int? exitCode)
    {
        if (f.Kind == PluginFailureKind.Exited && exitCode is null or 0) return (CircuitRF.Ui.Messages.MessageLevel.Info, f.Sentence, null);
        string log = PluginLog.PathOf(manifest.Id);
        // "<name> closed (exit code 3)." names the plugin already; other sentences ("The plugin exited …") do not
        string head = f.Sentence.StartsWith(manifest.Name, StringComparison.Ordinal) ? f.Sentence : $"{manifest.Name}: {f.Sentence}";
        string text = string.Join("\n  ", f.StderrTail.TakeLast(5).Select(OneLine).Prepend(head));
        return (CircuitRF.Ui.Messages.MessageLevel.Warning, text, File.Exists(log) ? log : null);
    }

    /// <summary>A stderr line as Messages shows it: at most 300 characters, with no terminal colour codes and no control
    /// or text-direction characters. The log keeps the line as the plugin wrote it.</summary>
    private static string OneLine(string line)
    {
        line = System.Text.RegularExpressions.Regex.Replace(line, @"\x1B\[[0-?]*[ -/]*[@-~]", "").Replace('\t', ' ');
        line = string.Concat(line.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format));
        return line.Length > 300 ? line[..300] + "…" : line;
    }

    /// <summary>The open panel windows, by plugin id — choosing an open plugin again raises its window.</summary>
    private readonly Dictionary<string, PluginWindow> _pluginWindows = new(StringComparer.Ordinal);

    /// <summary>
    /// Opens a <c>panel</c> plugin's window (brief-plg-2): one process per open window, started now and restarted after
    /// a crash by the controller. Its deadlines are the panel's, not the process host's — past one the panel says so
    /// and offers Stop rather than killing the plugin — so the session waits indefinitely for an update or action.
    /// </summary>
    private void OpenPluginPanel(Window owner, PluginEntry entry, PluginTrustStore trust, string? workspaceDir, string? documentPath = null, JsonObject? context = null, string? documentType = null)
    {
        var manifest = entry.Manifest!;
        // One window per document, and one per plugin with no document type. An untitled document is a window of its own. A plugin
        // opened on a schematic instance is one window per instance: the same plugin on another instance is not the window already open.
        string key = context?["instance"] is JsonObject inst ? $"{manifest.Id}|instance|{inst["schematic"]}#{inst["name"]}"
                   : manifest.Document is null ? manifest.Id
                   : documentPath is not null ? $"{manifest.Id}|{Path.GetFullPath(documentPath)}"
                   : $"{manifest.Id}|untitled-{++_untitledPluginDocuments}";
        if (_pluginWindows.TryGetValue(key, out var open)) { open.Activate(); return; }

        var (layout, diagnostics) = PluginLayoutReader.Read(manifest);
        if (layout is null)
        {
            Messages.Error($"{manifest.Name}'s panel cannot be drawn: {string.Join("; ", diagnostics.Where(d => d.IsError))}");
            return;
        }

        // X1: a document opens with its own values and state; an untitled one starts where the panel last left off.
        PluginDocumentContent? doc = null;
        if (documentPath is not null)
        {
            var (read, error) = PluginDocument.Read(documentPath);
            if (read is null) { Messages.Error($"{Path.GetFileName(documentPath)} {error}"); return; }
            if (read.PluginId != manifest.Id) { Messages.Error($"{Path.GetFileName(documentPath)} is a {read.PluginId} document, not {manifest.Name}'s."); return; }
            doc = PluginDocument.Against(read, manifest);
            if (doc.Unknown.Count > 0)
                Messages.Warning($"{Path.GetFileName(documentPath)} sets {string.Join(", ", doc.Unknown)}, which {manifest.Name} {manifest.Version} no longer has; saving drops {(doc.Unknown.Count == 1 ? "it" : "them")}.");
        }

        var log = PluginLog.Open(manifest.Id);
        PluginWindow? window = null;
        IReadOnlyDictionary<string, string>? lastSent = null;   // remembered on close: the last values used, not unsent text
        PluginPanelController controller = null!;   // read by the commit below, which runs only after it is assigned
        controller = new PluginPanelController(manifest, () =>
        {
            // The trust store is read again at every (re)start: a plugin revoked while its panel is open — in Settings or by
            // `circuitRF plugin deny` — must not come back with the next restart after a crash.
            var started = PluginSession.Start(entry, new PluginStartOptions
            {
                Trust = PluginHost.Trust(), Policy = PluginHost.Policy, WorkspaceDir = workspaceDir, Log = log.Write,
                Deadlines = new PluginDeadlines(Update: Timeout.InfiniteTimeSpan, Action: Timeout.InfiniteTimeSpan),
                Verbs = CircuitRF.Cli.PluginVerbs.Instance, UnsavedFiles = UnsavedFilesForPluginAsync, OpenSchematic = OpenSchematicForPluginAsync, ShowHelp = page => Task.FromResult(DocLauncher.OpenPlugin(manifest, page)), Context = context, FrequencyUnit = CircuitRF.Ui.Theming.PreferredUnits.Frequency,
                Ask = (question, _) => Dispatcher.UIThread.InvokeAsync(() => window is null ? Task.FromResult(false)
                    : CircuitRF.Ui.Views.Dialogs.TextConfirmDialog.AskAsync(window, manifest.Name, question.Heading, question.Text, question.Confirm)),
                AskMemory = verdict => ConfirmEmMemory(verdict, window), AskRun = q => ConfirmRun(q.Heading, q.Text, manifest.Name, window), AskUnsaved = window is null ? null : (files, ct) => Dispatcher.UIThread.InvokeAsync(() => SaveBeforeRunAsync(files, window)), MemoryLimitBytes = () => CircuitRF.Ui.Layout.Em.EmMemoryLimitPreference.CeilingBytes,
                WindowOpen = open => Dispatcher.UIThread.InvokeAsync(() => OpenForPluginAsync(open)),
            });
            return started.Ok ? PluginOutcome<IPluginPanelSession>.Of(started.Value!) : PluginOutcome<IPluginPanelSession>.Fail(started.Failure!);
        }, new PluginPanelOptions
        {
            Context = new PluginParamContext(workspaceDir),
            Initial = doc?.Texts ?? OfType(PluginHost.LastParams(manifest.Id, workspaceDir)),
            InitialState = doc?.State,
            DocumentPath = documentPath is null ? null : Path.GetFullPath(documentPath),
            // below input: a slider under the pointer is never behind the replies it asks for
            Post = a => Dispatcher.UIThread.Post(a, DispatcherPriority.Background),
            Sent = values => lastSent = values,
            Commit = (session, values, cancel) => Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (window is null) return (IReadOnlyList<PluginMessage>)[];
                var answer = await PlacePluginAsync(window, entry, workspaceDir, session, values, [], cancel, name =>
                    PluginPlacement.LayoutViewFor(controller.State.ViewBodies.GetValueOrDefault(name), name, manifest, workspaceDir, values), context, controller.Say);
                if (answer.Renamed is { } r) controller.SetAfterCommit(r.Name, r.Text);
                return answer.Messages;
            }),
        });

        PluginDocumentCommands? commands = manifest.Document is null ? null : new PluginDocumentCommands(
            New: () => OpenPluginDocumentAsync(owner, window ?? owner, entry, trust, workspaceDir, null, context),
            Open: async () =>
            {
                if (window is null || await PickPluginDocumentAsync(window, manifest, workspaceDir) is not { } path) return;
                await OpenPluginAsync(entry, path);
            },
            Save: async () => window is not null && await SavePluginDocumentAsync(window, controller, manifest, workspaceDir, saveAs: false),
            SaveAs: async () => window is not null && await SavePluginDocumentAsync(window, controller, manifest, workspaceDir, saveAs: true));

        window = new PluginWindow(layout, controller, workspaceDir, PluginHost.WindowMemory(manifest.Id), OpenDocumentByPath, commands)
        {
            OwningWorkspace = this,
            Remember = (memory, _) =>
            {
                PluginHost.RecordWindowMemory(manifest.Id, memory);
                if (lastSent is not null) PluginHost.RecordLastParams(manifest.Id, workspaceDir, lastSent);
            },
        };
        _pluginWindows[key] = window;
        window.Closed += (_, _) =>
        {
            _pluginWindows.Remove(key);
            owner.Closed -= CloseWithOwner;
            // The log outlives the window by the plugin's 2 s to say goodbye.
            _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => log.Dispose(), TaskScheduler.Default);
        };
        owner.Closed += CloseWithOwner;
        window.FrameIn(owner);
        window.Show();
        controller.Open();

        void CloseWithOwner(object? _, EventArgs __) => window.Close();
        // a new document of a chosen type starts with what the last one had, of what that type has
        IReadOnlyDictionary<string, string>? OfType(IReadOnlyDictionary<string, string>? last) => documentType is null || manifest.TypeParam is not { } type ? last
            : new Dictionary<string, string>(last ?? new Dictionary<string, string>(), StringComparer.Ordinal) { [type.Name] = documentType };
    }

    /// <summary>A panel on a document, or on a new one: that is asked its type first, where the plugin's documents have several.</summary>
    private async Task OpenPluginDocumentAsync(Window owner, Window asker, PluginEntry entry, PluginTrustStore trust, string? workspaceDir, string? documentPath, JsonObject? context)
    {
        string? type = null;
        if (documentPath is null && context?["instance"] is null && entry.Manifest!.TypeParam is not null && (type = await PluginTypeDialog.AskAsync(asker, entry.Manifest)) is null) return;
        OpenPluginPanel(owner, entry, trust, workspaceDir, documentPath, context, type);
    }

    private int _untitledPluginDocuments;

    /// <summary>
    /// Opens <paramref name="path"/> as a plugin document (X1) when an installed plugin declares its extension: the
    /// plugin is asked about as Tools ▸ Plugins asks, and its panel opens on the document. False when none does.
    /// </summary>
    internal bool TryOpenPluginDocument(string path)
    {
        var entries = PluginHost.Discover();
        if (!PluginDocument.IsPluginDocument(entries, path) && PluginDocument.PluginFor(entries, path) is null) return false;
        if (PluginDocument.PluginFor(entries, path) is not { } entry)
        {
            Messages.Warning($"{Path.GetFileName(path)} belongs to a plugin that is not installed here.");
            return true;
        }
        _ = OpenPluginAsync(entry, path);
        return true;
    }

    /// <summary>A plugin document picked to open, or null.</summary>
    private static async Task<string?> PickPluginDocumentAsync(Window window, PluginManifest manifest, string? workspaceDir)
    {
        var type = manifest.Document!;
        var start = workspaceDir is null ? null : await window.StorageProvider.TryGetFolderFromPathAsync(new Uri(workspaceDir));
        var files = await window.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            AllowMultiple = false, SuggestedStartLocation = start,
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(type.Name) { Patterns = ["*" + type.Extension] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>
    /// Save and Save As for a plugin document (X1): the parameters as their controls hold them and the plugin's state,
    /// written whole by <see cref="PluginDocument.Write"/> — the function <c>circuitRF plugin run</c> writes with. An
    /// untitled document, and Save As, ask where; the window then holds the new path.
    /// </summary>
    private async Task<bool> SavePluginDocumentAsync(PluginWindow window, PluginPanelController controller, PluginManifest manifest,
                                                     string? workspaceDir, bool saveAs)
    {
        var type = manifest.Document!;
        string? path = saveAs ? null : controller.DocumentPath;
        if (path is null)
        {
            var start = controller.DocumentPath is { } dp ? Path.GetDirectoryName(dp) : workspaceDir;
            var folder = start is null ? null : await window.StorageProvider.TryGetFolderFromPathAsync(new Uri(start));
            var file = await window.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                SuggestedStartLocation = folder, DefaultExtension = type.Extension.TrimStart('.'),
                SuggestedFileName = PluginDocument.Stem(controller.DocumentPath is { } cur ? Path.GetFileNameWithoutExtension(cur) : manifest.IdTail, type.Extension),
                FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType(type.Name) { Patterns = ["*" + type.Extension] }],
            });
            if (file?.TryGetLocalPath() is not { } picked) return false;
            path = Path.Combine(Path.GetDirectoryName(picked)!, PluginDocument.Stem(Path.GetFileName(picked), type.Extension) + type.Extension);
        }
        try
        {
            var snap = controller.Snapshot();
            PluginDocument.Write(path, manifest, snap.Values, snap.State);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Messages.Error($"{Path.GetFileName(path)} could not be written: {e.Message}");
            return false;
        }
        string? was = controller.DocumentPath;
        controller.DocumentPath = Path.GetFullPath(path);
        if (was is null || !string.Equals(was, controller.DocumentPath, StringComparison.OrdinalIgnoreCase))
        {
            string? oldKey = _pluginWindows.FirstOrDefault(kv => ReferenceEquals(kv.Value, window)).Key;
            if (oldKey is not null) _pluginWindows.Remove(oldKey);
            _pluginWindows[$"{manifest.Id}|{controller.DocumentPath}"] = window;
        }
        window.History?.MarkSaved();
        window.UpdateTitle();
        return true;
    }

    /// <summary>A file in <paramref name="dir"/> with unsaved changes and no tab of its own, or null: a cell edited inside the tab of one that stands elsewhere.</summary>
    private string? UnsavedIn(string dir)
    {
        string prefix = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
        return UnsavedFiles().FirstOrDefault(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A document open from inside <paramref name="cellDir"/>, or null — Replace would change it under its editor.</summary>
    private string? OpenDocumentIn(string cellDir)
    {
        string prefix = Path.GetFullPath(cellDir) + Path.DirectorySeparatorChar;
        return _openDocsByPath.Keys.FirstOrDefault(p => Path.GetFullPath(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// When a window plugin's "Starting" row settles. At <c>hello</c>, unless the plugin has sent a <c>progress</c> by
    /// then: that row stays up until a <c>progress</c> with <c>fraction</c> 1, the plugin's first <c>placed</c> or
    /// <c>open</c>, or its end (<see cref="Settle"/>). A clear (neither text nor fraction), which is how circuitRF's own
    /// "Simulating" ends, never settles it. Any thread: a <c>progress</c> is counted on the session's reader.
    /// </summary>
    internal sealed class WindowPluginStart
    {
        private readonly object _gate = new();
        private bool _answered, _waiting, _settled;

        /// <summary>The plugin answered <c>hello</c>. True when the row settles now.</summary>
        public bool Hello()
        {
            lock (_gate) { _answered = true; return !_waiting && Settle(); }
        }

        /// <summary>A <c>progress</c>. True when it settles the row.</summary>
        public bool Progress(double? fraction, string? text)
        {
            lock (_gate)
            {
                if (_settled || fraction is null && text is null) return false;
                _waiting = fraction is not >= 1;
                return _answered && !_waiting && Settle();
            }
        }

        /// <summary>Settles the row, whatever it waits for. True when this call did, false when it had settled already.</summary>
        public bool Settle()
        {
            lock (_gate) { if (_settled) return false; return _settled = true; }
        }
    }

    /// <summary>A plugin session's stderr, as its run log: <c>logs/plugin-&lt;id&gt;.log</c>, one session per file, capped
    /// so a plugin that floods stderr cannot fill the disk.</summary>
    internal sealed class PluginLog : IDisposable
    {
        private const long Cap = 1024 * 1024;
        private readonly StreamWriter? _writer;
        private long _written;
        private readonly object _gate = new();

        private PluginLog(StreamWriter? writer) => _writer = writer;

        /// <summary>Where plugin <paramref name="id"/>'s log is: <c>logs/</c> in the per-user state directory.</summary>
        public static string PathOf(string id) => Path.Combine(AppDataRoot.SubDir(CircuitRF.Ui.Messages.MessagesLog.DirName), $"plugin-{id}.log");

        public static PluginLog Open(string id)
        {
            try
            {
                string path = PathOf(id);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return new PluginLog(new StreamWriter(path, append: false) { AutoFlush = true });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new PluginLog(null); }
        }

        public void Write(string line)
        {
            lock (_gate)
            {
                if (_writer is null || _written > Cap) return;
                _written += line.Length + 1;
                try { _writer.WriteLine(_written > Cap ? "… the rest of this session's output was not kept." : line); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }
        }

        public void Dispose() { lock (_gate) _writer?.Dispose(); }
    }
}

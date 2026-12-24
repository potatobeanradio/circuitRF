using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels.ProjectTree;

namespace CircuitRF.Ui.ViewModels.Dock;

/// <summary>
/// Dock Tool for the Project Tree region.  Owns the scanned VM tree and the
/// category-toggle filter (§3.3).  Refresh = re-scan; no FileSystemWatcher (deferred §9).
/// </summary>
public partial class ProjectTreeTool : Tool, IActivatableTool
{

    // ── Activation focus (owner, 2026-08-25) ──────────────────────────────────
    //
    //  Clicking this panel's TAB leaves keyboard focus on the tab — Dock's chrome, outside this
    //  panel's view — so the view's key handler is not on the event's route and Page Up/Down never
    //  arrive. The view listens here and focuses its own content instead. Same mechanism document
    //  tabs have had all along (IActivatableDocument); tools were never given it.

    private readonly ActivationFocusRelay _activationFocus = new();

    public event Action? ActivationFocusRequested
    {
        add    => _activationFocus.Requested += value;
        remove => _activationFocus.Requested -= value;
    }

    public void RequestActivationFocus() => _activationFocus.Request();

    public bool ConsumeActivationFocus() => _activationFocus.Consume();

    /// <summary>Dock's own "this tab was chosen" hook.</summary>
    public override void OnSelected()
    {
        base.OnSelected();
        RequestActivationFocus();
    }

    private WorkspaceModel? _workspaceModel;
    private ITreeActions?   _actions;

    // ── Filter (§3.3) ─────────────────────────────────────────────────────────

    public ProjectTreeFilterState FilterState { get; } = new();

    // ── Tree data ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Full VM tree (one root = the workspace node). Kept for expand-state collection
    /// and refresh; not bound as the TreeView's ItemsSource — use TopLevelItems instead.
    /// </summary>
    public ObservableCollection<ProjectTreeNodeViewModel> RootItems { get; } = new();

    /// <summary>
    /// The workspace root's filtered children, exposed as the TreeView's ItemsSource so
    /// the root "Workspace" row is omitted (the header already names the workspace).
    /// Null when no workspace is loaded.
    /// </summary>
    [ObservableProperty] private ObservableCollection<ProjectTreeNodeViewModel>? _topLevelItems;

    [ObservableProperty] private ProjectTreeNodeViewModel? _selectedItem;

    /// <summary>
    /// Every selected row — the TreeView's <c>SelectedItems</c>, which it fills and empties itself
    /// (<c>SelectionMode="Multiple"</c>). <see cref="SelectedItem"/> stays the one row the
    /// inspector follows.
    /// </summary>
    public ObservableCollection<object> SelectedNodes { get; } = new();

    /// <summary>
    /// The selection as rows, nested ones folded into their selected ancestor. Read from
    /// <see cref="SelectedNodes"/> ONLY — never <see cref="SelectedItem"/>, which a rebuild leaves
    /// pointing at a discarded row (the TreeView nulls it on a Remove, not on a Reset).
    /// </summary>
    public IReadOnlyList<ProjectTreeNodeViewModel> Selection =>
        ProjectTreeSelection.TopMost(SelectedNodes.OfType<ProjectTreeNodeViewModel>());

    /// <summary>Delete/Backspace, and the multi-selection menu's Remove.</summary>
    public Task RemoveSelectionAsync()
    {
        var selection = Selection;
        return selection.Count == 0 || _actions is null
            ? Task.CompletedTask
            : _actions.RemoveSelectionAsync(selection);
    }

    /// <summary>The multi-selection menu's Open: each row opens as a double-click would open it.</summary>
    public void OpenSelection()
    {
        foreach (var node in Selection.Where(ProjectTreeSelection.CanOpen))
            node.ActivateCommand.Execute(null);
    }

    /// <summary>
    /// Workspace folder name shown in the in-view header; resets to "No workspace open" when
    /// no workspace is open.  A separate [ObservableProperty] because Tool.Title (Dock base)
    /// fires its own PropertyChanged which Avalonia compiled bindings don't reliably pick up.
    /// </summary>
    [ObservableProperty] private string _workspaceName = "No workspace open";

    /// <summary>True when a workspace is loaded; drives placeholder visibility in the view.</summary>
    public bool HasWorkspace => _workspaceModel is not null;

    // ── Recent workspaces (Item 1) ────────────────────────────────────────────

    /// <summary>
    /// Name + path pair for the no-workspace recent list.
    ///
    /// <para><b>It carries its own reveal label and command, and that is a binding constraint rather
    /// than a design preference.</b> A <c>ContextMenu</c> lives in its own popup visual tree, so an
    /// <c>$parent[ItemsControl]</c> walk out to the tool VM — which is how the row's own Open button
    /// reaches <see cref="OpenRecentCommand"/> — resolves to nothing from inside a menu item. What
    /// the menu item CAN see is the entry it was opened on, so the entry is what carries them.</para>
    /// </summary>
    public sealed record RecentEntry(string Name, string Path)
    {
        /// <summary>Platform-correct "Reveal in …", supplied by the tool that built this entry so
        /// there is one spelling of it per surface rather than one per row.</summary>
        public string RevealLabel { get; init; } = "";

        public IRelayCommand<string>? RevealCommand { get; init; }

        /// <summary>
        /// Opens this workspace — the same command the row's own click runs, carried here for the same
        /// reason <see cref="RevealCommand"/> is: the context menu is a separate popup tree and cannot
        /// walk out to the tool view model.
        /// </summary>
        public IRelayCommand<string>? OpenCommand { get; init; }

        /// <summary>
        /// Opens this workspace in a SECOND window, leaving the current one alone — carried on the
        /// entry for the same popup-tree reason as the others.
        /// </summary>
        public IRelayCommand<string>? OpenInNewWindowCommand { get; init; }

        /// <summary>Copy Path — the workspace's folder onto the clipboard; carried on the entry for the
        /// same popup-tree reason as the others.</summary>
        public IAsyncRelayCommand<string>? CopyPathCommand { get; init; }

        /// <summary>
        /// Forgets this entry — same popup-tree constraint as the two above, so it is carried here
        /// rather than reached for. The workspace is not touched.
        /// </summary>
        public IRelayCommand<string>? RemoveCommand { get; init; }
    }

    public ObservableCollection<RecentEntry> RecentWorkspaces { get; } = new();
    public bool HasRecentWorkspaces => RecentWorkspaces.Count > 0;

    /// <summary>Re-reads the recent list from the actions — after a background look at the recent
    /// workspaces' folders has found which of them are really gone.</summary>
    public void RefreshRecentWorkspaces() => RefreshRecent();

    private void RefreshRecent()
    {
        RecentWorkspaces.Clear();
        if (_actions is not null)
            foreach (var (n, p) in _actions.GetRecentWorkspaces())
                RecentWorkspaces.Add(new RecentEntry(n, p)
                {
                    RevealLabel   = RevealLabel,
                    RevealCommand = RevealRecentCommand,
                    OpenCommand   = OpenRecentCommand,
                    OpenInNewWindowCommand = OpenRecentInNewWindowCommand,
                    CopyPathCommand = CopyRecentPathCommand,
                    RemoveCommand = RemoveRecentCommand,
                });
        OnPropertyChanged(nameof(HasRecentWorkspaces));
    }

    [RelayCommand]
    private void OpenRecent(string path) => _actions?.OpenWorkspacePath(path);

    /// <summary>A dropped workspace: into this window when it has none open, otherwise a window of its own.</summary>
    public void OpenDroppedWorkspace(string cwsPath)
    {
        if (!HasWorkspace && _actions is { } actions) actions.OpenWorkspacePath(cwsPath);
        else WorkspaceViewModel.OpenDroppedWorkspace(cwsPath);
    }

    /// <summary>
    /// Opens a recent workspace in a window of its own — the recent list's counterpart to
    /// File ▸ Open Workspace in New Window…, without the picker, since the row already names the path.
    /// </summary>
    [RelayCommand]
    private void OpenRecentInNewWindow(string path) => _actions?.OpenWorkspacePathInNewWindow(path);

    /// <summary>
    /// Shows a recent workspace in the platform's file manager without opening it.
    ///
    /// <para>The FOLDER is revealed, not the <c>.cws</c> inside it: a workspace IS its folder, and
    /// the file that marks one is a dotfile the file manager may well be configured not to show at
    /// all — revealing it would open a window with nothing selected in it.</para>
    /// </summary>
    [RelayCommand]
    private void RevealRecent(string? cwsPath)
    {
        if (string.IsNullOrWhiteSpace(cwsPath)) return;
        string dir = Path.GetDirectoryName(cwsPath) ?? cwsPath;
        _actions?.RevealPath(dir);
    }

    /// <summary>
    /// Copy Path on a recent row: the workspace FOLDER, the same thing Reveal shows — a workspace IS its
    /// folder, and the entry's <c>.cws</c> is a fixed filename inside it. It is
    /// <see cref="PathClipboard"/>'s Copy Path (the enclosing folder of the path it is given), so it means
    /// what Copy Path means on a tree row or a document tab.
    /// </summary>
    [RelayCommand]
    private Task CopyRecentPath(string? cwsPath) => PathClipboard.CopyAsync(cwsPath, full: false);

    /// <summary>
    /// Drops one row from the recent list. The workspace folder is left exactly as it is — this is a
    /// "forget this path" verb, not a delete — and the list is re-read afterwards so the row goes away
    /// without waiting for the next workspace open.
    /// </summary>
    [RelayCommand]
    private void RemoveRecent(string? cwsPath)
    {
        if (string.IsNullOrWhiteSpace(cwsPath)) return;
        _actions?.RemoveRecentWorkspace(cwsPath);
        RefreshRecent();
    }

    [RelayCommand]
    private void ClearRecent()
    {
        _actions?.ClearRecentWorkspaces();
        RefreshRecent();
    }

    // ── Workspace reveal (Item 3) ─────────────────────────────────────────────

    /// <summary>Platform-correct label for "Reveal in …" on the workspace title.</summary>
    public string RevealLabel =>
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX)      ? "Reveal in Finder"
        : RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Reveal in Explorer"
        : "Reveal in File Manager";

    [RelayCommand]
    private void RevealWorkspace()
    {
        if (RootItems.Count > 0) RootItems[0].RevealCommand.Execute(null);
    }

    // ── Workspace-level header items (owner request, 2026-08-15) ──────────────
    //  On the workspace NAME when one is open, and on the "No workspace open" text when none is —
    //  the header is where a user looks for something that acts on the workspace as a whole, and
    //  when nothing is open it is the only thing on the panel to right-click at all.

    [RelayCommand]
    private Task CloseWorkspace() => _actions?.CloseWorkspaceFromTreeAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task ArchiveWorkspace() => _actions?.ArchiveWorkspaceFromTreeAsync() ?? Task.CompletedTask;

    /// <summary>Rename the workspace — its FOLDER, which is the whole of a workspace's name. On the
    /// header rather than on a tree row because the workspace root row is not rendered at all: the
    /// header is what names the workspace here.</summary>
    [RelayCommand]
    private Task RenameWorkspace() => _actions?.RenameWorkspaceAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task OpenWorkspace() => _actions?.OpenWorkspaceFromTreeAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task UnarchiveWorkspace() => _actions?.UnarchiveWorkspaceFromTreeAsync() ?? Task.CompletedTask;

    // ── Construction ──────────────────────────────────────────────────────────

    public ProjectTreeTool()
    {
        Id    = "ProjectTree";
        // The pane is titled "Workspace", not "Project" (owner, 2026-09-03): the two words named
        // the same thing and the difference was a question users had to ask. The Id stays
        // "ProjectTree" — it is the dock persistence key, not a label.
        Title = "Workspace";   // static — never updated per workspace
        _activationFocus.Follow(this);
        FilterState.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProjectTreeFilterState.NewestFirst)) Reorder(); };
    }

    // ── Order: by name, or newest first ───────────────────────────────────────

    [RelayCommand]
    private void ToggleNewestFirst() => FilterState.NewestFirst = !FilterState.NewestFirst;

    /// <summary>Puts the rows in the chosen order, keeping the selection, which a moved row would lose.</summary>
    private void Reorder()
    {
        if (_workspaceModel is not { } model || RootItems.Count == 0) return;
        FilterState.ModifiedTimes = TimesOf(model.RootNode);
        RowsInOrder();
        Watch();
    }

    private void RowsInOrder()
    {
        var selected = SelectedNodes.ToList();
        RootItems[0].ApplyFilter();
        foreach (var node in selected)
            if (!SelectedNodes.Contains(node)) SelectedNodes.Add(node);
    }

    private IReadOnlyDictionary<string, DateTime> TimesOf(ProjectTreeNode root)
        => FilterState.NewestFirst ? ProjectTreeTimes.Read(root) : new Dictionary<string, DateTime>();

    // While the order is newest first, a file written in the workspace re-orders it. Watched on disk because a document is saved by a dozen
    // different writers and windows; only while that order is on, because by name nothing depends on it.
    private FileSystemWatcher? _watcher;
    private bool _reorderQueued;
    private DateTime _reordered;

    private void Watch()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!FilterState.NewestFirst || _workspaceModel is not { } model) return;
        try
        {
            var watcher = new FileSystemWatcher(model.WorkspaceRootDir)
                { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
            watcher.Changed += OnWritten;
            watcher.Created += OnWritten;
            watcher.Renamed += OnWritten;   // how an atomic save ends
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        // Not every folder can be watched, a share's for one. A save the tree hears of itself, and a return to the window, still re-order it.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException) { }

        void OnWritten(object sender, FileSystemEventArgs e)
        {
            // The workspace's own bookkeeping (.cws, .ccell, .git) is no edit
            if (Path.GetRelativePath(model.WorkspaceRootDir, e.FullPath).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.') && part != "..")) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(QueueReorder);
        }
    }

    /// <summary>Re-reads the times shortly, once for however many files are written together, and at most every two seconds through a run.</summary>
    private async void QueueReorder()
    {
        if (_reorderQueued || !FilterState.NewestFirst) return;
        _reorderQueued = true;
        try
        {
            do await Task.Delay(DateTime.UtcNow - _reordered < TimeSpan.FromSeconds(2) ? 2000 : 250);
            while (_scanInFlight);
        }
        finally { _reorderQueued = false; }
        if (!FilterState.NewestFirst) return;
        _reordered = DateTime.UtcNow;
        await RefreshAsync();
    }

    // ── Actions wiring ────────────────────────────────────────────────────────

    /// <summary>
    /// Called by WorkspaceViewModel to inject the open/create/reveal callback interface.
    /// Must be called before SetWorkspace so actions are available during the first scan.
    /// </summary>
    public void SetActions(ITreeActions actions)
    {
        _actions = actions;
        RefreshRecent();
    }

    /// <summary>The injected actions — read by the view's blank-space menu, which offers the
    /// workspace's own File-menu commands rather than a second copy of them.</summary>
    public ITreeActions? Actions => _actions;

    /// <summary>New Cell in the workspace root — bound to the tree-header button.</summary>
    [RelayCommand]
    private Task NewCellInWorkspace() => _actions?.NewCellInWorkspaceAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task NewFolderInWorkspace() => _actions?.NewFolderInWorkspaceAsync() ?? Task.CompletedTask;

    // ── Name search (owner, 2026-08-25) ───────────────────────────────────────
    //
    //  TWO properties, on purpose. SearchText is what the TextBox is bound to, so the box itself is
    //  never waiting on anything. FilterState.SearchQuery is what the whole tree re-filters on, and
    //  it is written from a COALESCED callback — a burst of keystrokes costs one filter pass, not one
    //  per character.
    //
    //  Coalesced at Background priority rather than debounced on a timer: input is dispatched at a
    //  higher priority, so the keystroke always renders first and the filter runs in whatever gap
    //  follows — no arbitrary delay to tune, and no lag added when the user types a single character
    //  and stops. This is the same idiom ProjectTreeView already uses to coalesce its on-focus
    //  rescan.

    /// <summary>
    /// Whether the search FIELD is showing. Off by default: the magnifier button is the affordance,
    /// and a field that is always present spends the whole session eating the width the workspace
    /// name and the toolbar buttons need, for a control most sessions never touch (owner, 2026-08-25).
    /// </summary>
    [ObservableProperty] private bool _isSearchOpen;

    [RelayCommand]
    private void ToggleSearch() => IsSearchOpen = !IsSearchOpen;

    partial void OnIsSearchOpenChanged(bool value)
    {
        // Closing the field CLEARS the query, always. A filter that is still applied with nothing on
        // screen to say so is the worst state this panel can be in — the tree silently hides cells and
        // the only affordance that would explain it has just been put away.
        if (!value) SearchText = "";
    }

    /// <summary>What the user has typed, updated on every keystroke. Bound directly by the view.</summary>
    [ObservableProperty] private string _searchText = "";

    /// <summary>Drives the clear button's visibility off the TYPED text, so the X appears and
    /// disappears with the caret rather than with the filter pass behind it.</summary>
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchText));
        ScheduleFilterApply();

        // Emptying the field deliberately does NOT close it (owner, 2026-08-25, revising an earlier
        // round that did): clearing the text and putting the field away are two different intentions,
        // and backspacing to the start of a re-typed query is the common one. There are exactly two
        // ways to collapse the field — Escape, and the X inside it — and both are explicit.
    }

    /// <summary>
    /// How a coalesced filter pass gets scheduled. Overridable so a headless test can run it inline —
    /// there is no dispatcher loop in the test host, and a posted callback would simply never fire.
    /// </summary>
    internal Action<Action> FilterScheduler { get; set; } =
        a => Avalonia.Threading.Dispatcher.UIThread.Post(a, Avalonia.Threading.DispatcherPriority.Background);

    private bool _filterApplyPending;

    private void ScheduleFilterApply()
    {
        if (_filterApplyPending) return;
        _filterApplyPending = true;
        FilterScheduler(() =>
        {
            _filterApplyPending = false;
            // Read SearchText HERE, not when the pass was scheduled — that is what makes several
            // keystrokes collapse into one pass against the latest text.
            FilterState.SearchQuery = SearchText;
        });
    }

    /// <summary>The X inside the field — one of the two ways to collapse it (Escape, handled by the
    /// view, is the other). Clears AND closes: emptying the text on its own leaves the field open, so
    /// both halves have to be spelled out here or the X would only do half its job.</summary>
    [RelayCommand]
    private void ClearSearch()
    {
        SearchText   = "";
        IsSearchOpen = false;
    }

    /// <summary>
    /// Register a file or directory path as a Known File in the workspace .cws.
    /// Called by the tree drag-drop handler in ProjectTreeView.axaml.cs.
    /// </summary>
    public void AddKnownFile(string path) => _actions?.AddKnownFile(path);

    // ── Cross-workspace drag-drop (MW3) ───────────────────────────────────────

    /// <summary>This tree's own workspace root, or null when no workspace is open. The drop handler
    /// compares it against the DRAGGED cell's owning workspace: a same-workspace drag did nothing
    /// before this feature and must go on doing nothing (R-mw3-4).</summary>
    public string? WorkspaceRootDir => _workspaceModel?.WorkspaceRootDir;

    /// <summary>A cell from another workspace was dropped here — ask, then copy or reference it
    /// (MW3 §1). <paramref name="destFolderDir"/> is the folder node it landed on, or null for the
    /// workspace root.</summary>
    public Task AcceptCellFromOtherWorkspaceAsync(string sourceCellDir, string? destFolderDir)
        => _actions?.AcceptCellFromOtherWorkspaceAsync(sourceCellDir, destFolderDir) ?? Task.CompletedTask;

    /// <summary>A loose file from another workspace's tree was dropped here — copy it in
    /// (R-mw3-11). No Reference option: a file has no reference semantics in a <c>.cws</c>.</summary>
    public Task AcceptDroppedFileAsync(string sourceFile, string? destFolderDir)
        => _actions?.AcceptDroppedFileAsync(sourceFile, destFolderDir) ?? Task.CompletedTask;

    /// <summary>A schematic design file dropped here from outside — the Import Schematic dialog, into that folder.</summary>
    public Task ImportSchematicFileAsync(string sourceFile, string? destFolderDir)
        => _actions?.ImportSchematicFileAsync(sourceFile, destFolderDir) ?? Task.CompletedTask;

    // ── In-workspace move (TM1) ───────────────────────────────────────────────

    /// <summary>Something from this tree's own workspace was dropped on a folder in it — move it
    /// there and repoint what the move breaks.</summary>
    public Task MoveInsideWorkspaceAsync(string sourcePath, string? destFolderDir)
        => _actions?.MoveInsideWorkspaceAsync(sourcePath, destFolderDir) ?? Task.CompletedTask;

    /// <summary>
    /// The row a move-drop would land in, as an absolute folder path — or null when the drag is not
    /// over a folder that will accept it.
    ///
    /// <para><b>It is the row that will RECEIVE the drop, which for a hover over a cell is that
    /// cell's PARENT</b> (R-tm1-13). An indicator that highlights what is under the cursor rather
    /// than what will receive the drop is worse than none, because it teaches a rule that is
    /// false.</para>
    ///
    /// <para>Set from <c>DragOver</c> and cleared on leave and on drop. One property rather than an
    /// adorner layer: the nodes bind their own <c>IsDropTarget</c> from it, in the same shape as the
    /// existing warning/bold styles.</para>
    /// </summary>
    public string? DropTargetFolder
    {
        get => _dropTargetFolder;
        set
        {
            if (string.Equals(_dropTargetFolder, value, StringComparison.Ordinal)) return;
            _dropTargetFolder = value;
            ApplyDropTarget(RootItems, value);
        }
    }
    private string? _dropTargetFolder;

    private static void ApplyDropTarget(IEnumerable<ProjectTreeNodeViewModel> nodes, string? folder)
    {
        foreach (var node in nodes)
        {
            node.IsDropTarget = folder is not null
                && string.Equals(node.AbsolutePath, folder, StringComparison.OrdinalIgnoreCase)
                && node.Kind is NodeKind.Workspace or NodeKind.UserFolder;
            ApplyDropTarget(node.Children, folder);
        }
    }

    // ── Workspace wiring ──────────────────────────────────────────────────────

    /// <summary>
    /// Called by WorkspaceViewModel when a workspace file is opened.
    /// The workspace root dir is the folder containing the .cws file.
    /// </summary>
    public void SetWorkspace(string rootDir)
    {
        if (_workspaceModel?.WorkspaceRootDir != rootDir) FilterState.NewestFirst = false;   // each workspace opens by name
        _workspaceModel = new WorkspaceModel(rootDir);
        var name = Path.GetFileName(rootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        WorkspaceName = name;   // header shows the workspace name; Title stays "Project"
        FilterState.ModifiedTimes = TimesOf(_workspaceModel.RootNode);
        RebuildVmTree(expandedPaths: []);
        _renderedSignature = SignatureOf(_workspaceModel.RootNode);
        OnPropertyChanged(nameof(HasWorkspace));
    }

    /// <summary>Called when the workspace is closed or reset.</summary>
    public void ClearWorkspace()
    {
        _workspaceModel = null;
        FilterState.NewestFirst = false;
        Watch();
        _renderedSignature = 0;
        WorkspaceName = "No workspace open";
        TopLevelItems = null;
        RootItems.Clear();
        OnPropertyChanged(nameof(HasWorkspace));
        RefreshRecent();
    }

    // Notifies ITreeActions of selection changes (Item 5 — file info inspector routing).
    partial void OnSelectedItemChanged(ProjectTreeNodeViewModel? value)
        => _actions?.OnTreeSelectionChanged(value);

    // ── Refresh ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Re-scans the workspace folder and rebuilds the VM tree, preserving expanded paths.
    /// Called by the Refresh button and by every action that has just changed the tree on disk.
    /// No FileSystemWatcher — manual + on-focus only (FileSystemWatcher deferred per §9).
    ///
    /// <para>SL4 R-sl4-10: this is one of the three gestures that DOES walk the referenced
    /// sub-trees. Pressing Refresh is the user asking for the library to be re-read; alt-tabbing back
    /// to the window is not.</para>
    /// </summary>
    [RelayCommand]
    public void Refresh()
    {
        if (_workspaceModel is null) return;
        var scanned = _workspaceModel.ScanDetached();
        ApplyScan(scanned, TimesOf(scanned));
    }

    /// <summary>
    /// The same refresh with the SCAN off the UI thread. Used by the on-focus re-entry, which is the
    /// frequent one and the one nothing waits on — an explicit Refresh keeps the synchronous
    /// <see cref="Refresh"/> so its many callers still see a finished tree when it returns.
    ///
    /// <para><b>SL4 R-sl4-10: this one does NOT walk the referenced sub-trees.</b> It fires on open,
    /// on every alt-tab back and on every dialog close, and after SL1 that walk includes every folder
    /// of a referenced library — ~2,800 filesystem round trips for a 200-cell one, measured, on a
    /// share, for a tree that changes on someone else's schedule. The workspace's OWN folders are
    /// still walked in full, every time: they are local almost always, they are what the user is
    /// editing, and they are the reason this rescan exists.</para>
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_workspaceModel is not { } model) return;
        if (_scanInFlight) return;      // a focus storm must not queue N scans of the same folder

        _scanInFlight = true;
        try
        {
            var (scanned, times) = await Task.Run(() =>
            {
                var root = model.ScanDetachedReusingReferenced();
                return (root, TimesOf(root));
            }).ConfigureAwait(true);

            // The workspace can be closed or swapped while a scan is in flight; a result for a folder
            // nobody is looking at any more must not be installed over the one that is.
            if (!ReferenceEquals(_workspaceModel, model)) return;

            ApplyScan(scanned, times);
        }
        catch (Exception)
        {
            // A rescan is best-effort and unattended — a folder that vanished mid-walk is not worth an
            // error box on a window activation. The tree simply keeps what it had.
        }
        finally
        {
            _scanInFlight = false;
        }
    }

    private bool _scanInFlight;

    /// <summary>
    /// SL4 R-sl4-10's third trigger: the user expanded a referenced library or workspace whose
    /// contents have not been read yet, so read them now.
    ///
    /// <para>It is a full <see cref="Refresh"/> rather than a walk of that one sub-tree, because
    /// walking one sub-tree and splicing it into a tree the rest of which was scanned at a different
    /// moment is a second way to build the tree — and the reason a caching rule brought the empty
    /// library back in the first place is that there was more than one way to build it. Refresh is
    /// synchronous and already restores expansion by path, so the node the user just clicked comes
    /// back open with its real contents in it.</para>
    /// </summary>
    public void WalkReferencedSubtrees() => Refresh();

    /// <summary>
    /// Signature of the node tree currently rendered — see <see cref="SignatureOf"/> for why this
    /// exists at all.
    /// </summary>
    private ulong _renderedSignature;

    /// <summary>
    /// Installs a scan result, and — the whole point — <b>does nothing at all when it describes the
    /// same tree that is already on screen.</b>
    ///
    /// <para><b>Owner, 2026-08-25: "when I open a large workspace, I can see the workspace flash a
    /// little bit."</b> <see cref="RebuildVmTree"/> throws every node VM away and assigns a NEW
    /// collection to <see cref="TopLevelItems"/>, so the TreeView tears down and rebuilds every
    /// realized container — and Avalonia's TreeView does not virtualize, so that is every row.
    /// <c>ProjectTreeView</c> runs this on the workspace window's <c>Activated</c>, which fires on
    /// open, on every alt-tab back, and on every dialog close. The overwhelming majority of those
    /// found nothing changed on disk and rebuilt the whole tree anyway.</para>
    ///
    /// <para>Expansion and dirty marks survive a rebuild anyway — <see cref="CollectExpandedPaths"/>
    /// and <see cref="RestoreDirtyFlags"/> exist precisely to reinstate them. The SELECTION does not:
    /// a rebuild replaces every node VM, so the selected one is no longer in the tree and the choice
    /// is dropped. Skipping keeps it.</para>
    /// </summary>
    private void ApplyScan(ProjectTreeNode scanned, IReadOnlyDictionary<string, DateTime> times)
    {
        if (_workspaceModel is null) return;
        FilterState.ModifiedTimes = times;

        ulong signature = SignatureOf(scanned);
        if (signature == _renderedSignature && RootItems.Count > 0)
        {
            // Adopt the fresh nodes anyway so later reads see current objects; nothing rendered
            // differs, so nothing is rebuilt and nothing flashes.
            _workspaceModel.Adopt(scanned);
            if (FilterState.NewestFirst) RowsInOrder();   // the same rows, but one may be newer now
            return;
        }

        var expandedPaths = CollectExpandedPaths();
        _workspaceModel.Adopt(scanned);
        RebuildVmTree(expandedPaths);
        _renderedSignature = signature;
    }

    /// <summary>
    /// A 64-bit FNV-1a over everything about the scanned tree that can change what is RENDERED —
    /// shape, order, path, kind, name, primacy, test-bench flag and warning text.
    ///
    /// <para>64-bit rather than <c>HashCode</c>'s 32: the cost of a collision here is a real change on
    /// disk that never appears in the tree until an unrelated one comes along, and 32 bits is not a
    /// margin worth taking for that. A full string comparison would be exact and allocates a copy of
    /// the whole tree's text on every window activation, which is the thing being avoided.</para>
    ///
    /// <para>Everything the node VM derives at build time (a cell's openable views) derives from files
    /// that ARE nodes here, so a change to any of it moves this number.</para>
    /// </summary>
    private static ulong SignatureOf(ProjectTreeNode root)
    {
        ulong h = 14695981039346656037UL;   // FNV-1a 64 offset basis
        Fold(root, ref h);
        return h;

        static void Fold(ProjectTreeNode n, ref ulong h)
        {
            Mix(n.RelativePath, ref h);
            Mix(n.Name, ref h);
            Mix(((int)n.Kind).ToString(), ref h);
            Mix(n.IsPrimary ? "P" : "-", ref h);
            Mix(n.IsTestBench ? "T" : "-", ref h);
            Mix(n.IsDirectory ? "D" : "-", ref h);
            Mix(n.WarningReason ?? "", ref h);
            Mix("(", ref h);                 // shape delimiters: two flat lists must not collide
            foreach (var c in n.Children) Fold(c, ref h);
            Mix(")", ref h);
        }

        static void Mix(string s, ref ulong h)
        {
            foreach (char c in s)
            {
                h ^= c;
                h *= 1099511628211UL;        // FNV-1a 64 prime
            }
            h ^= 0xFF;
            h *= 1099511628211UL;            // field separator — "ab"+"c" must not equal "a"+"bc"
        }
    }

    // ── Dirty-cell notifications ──────────────────────────────────────────────

    /// <summary>
    /// Sets (or clears) the dirty indicator on the cell node that owns <paramref name="cellAbsDir"/>.
    /// Called by WorkspaceViewModel when a session for that cell's .csch changes dirty state.
    /// No-op when the cell node is not present in the tree (workspace not loaded or different workspace).
    /// </summary>
    public void SetCellDirty(string cellAbsDir, bool isDirty)
    {
        if (RootItems.Count == 0) return;
        var node = FindNodeByPath(RootItems[0], cellAbsDir);
        if (node is not { Kind: NodeKind.Cell }) return;
        if (node.IsDirty && !isDirty) QueueReorder();
        node.IsDirty = isDirty;
    }

    /// <summary>
    /// Sets (or clears) the dirty indicator on the FILE node at <paramref name="fileAbsPath"/> — a
    /// <c>.ctech</c>, <c>.cem</c> or <c>.cdd</c> node, or a cell view file. Called by
    /// WorkspaceViewModel whenever the corresponding open editor's dirty state changes, including the
    /// clear a save performs. No-op when no such node is in the tree (no workspace, a different
    /// workspace, or a file written since the last scan).
    /// </summary>
    /// <remarks>
    /// <b>One method for every file kind, deliberately</b> — this used to be one method PER kind, each
    /// guarding <c>node.Kind</c>, and two owner reports came straight out of that shape:
    ///
    /// <list type="bullet">
    /// <item><description><b>2026-08-21:</b> <i>"a dirty .cem does not show as dirty in the Project
    /// tree /em folder."</i> <c>HookEmSetupDirty</c> called the <c>.ctech</c> setter — a copy of the
    /// tech hook, correct in every respect except that a <c>.cem</c> node is
    /// <see cref="NodeKind.EmSetupFile"/>, so the <see cref="NodeKind.TechFile"/> guard threw the push
    /// away in silence. Nothing errored and nothing logged; the mark simply never appeared.</description></item>
    /// <item><description><b>2026-08-21:</b> <i>"after I saved a .cdd file to my results directory, the
    /// project tree view still indicated it was dirty in the tree."</i> A <c>.cdd</c> had no setter at
    /// all, so its mark was written only by <see cref="RestoreDirtyFlags"/> during a rebuild — and a
    /// save raises no window <c>Activated</c>, so the stale mark stood until an unrelated focus change
    /// rebuilt the tree.</description></item>
    /// </list>
    ///
    /// <para>The path already identifies the node uniquely, so a per-kind parameter added nothing but a
    /// way to pick the wrong one. The kind test that remains is only about what a mark MEANS on a node
    /// — a folder is marked through <see cref="SetCellDirty"/>, which owns the one node kind that is a
    /// directory.</para>
    /// </remarks>
    public void SetFileDirty(string? fileAbsPath, bool isDirty)
    {
        if (RootItems.Count == 0 || string.IsNullOrEmpty(fileAbsPath)) return;
        var node = FindNodeByPath(RootItems[0], Path.GetFullPath(fileAbsPath));
        if (node is null || !IsDirtyableFile(node.Kind)) return;
        if (node.IsDirty && !isDirty) QueueReorder();
        node.IsDirty = isDirty;
    }

    // ── brief-em3d-98 R-em3d98-5 item 3 — the "solved" glyphs on .c3d rows ─────────────────────

    /// <summary>Raised (with the tool) after every rebuild of the tree's rows, so the workspace can fill in the glyphs of
    /// rows it has no answer for yet. Static because the tool is replaced on a layout rebuild; a listener compares the sender
    /// with its own tool.</summary>
    public static event Action<ProjectTreeTool>? RowsRebuilt;

    private readonly Dictionary<string, CircuitRF.Ui.ThreeD.SolveBadgeSet?> _solveBadges = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts <paramref name="badges"/> on the <c>.c3d</c> row at <paramref name="fileAbsPath"/> and remembers it, so a
    /// rescan (which builds new rows) shows it again at once.</summary>
    public void SetSolveBadges(string fileAbsPath, CircuitRF.Ui.ThreeD.SolveBadgeSet? badges)
    {
        string full = Path.GetFullPath(fileAbsPath);
        _solveBadges[full] = badges;
        if (RootItems.Count > 0 && FindNodeByPath(RootItems[0], full) is { } node) node.SolveBadges = badges;
    }

    /// <summary>Every <c>.c3d</c> file row in the tree, by absolute path.</summary>
    public IReadOnlyList<string> C3dFilePaths()
    {
        var paths = new List<string>();
        void Walk(ProjectTreeNodeViewModel n)
        {
            if (!n.IsDirectory && n.AbsolutePath.EndsWith(CircuitRF.Design.ThreeD.C3dPersistence.Extension, StringComparison.OrdinalIgnoreCase))
                paths.Add(Path.GetFullPath(n.AbsolutePath));
            foreach (var c in n.Children) Walk(c);
        }
        foreach (var r in RootItems) Walk(r);
        return [.. paths.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private void RestoreSolveBadges(ProjectTreeNodeViewModel node)
    {
        if (!node.IsDirectory && node.AbsolutePath.Length > 0 && _solveBadges.TryGetValue(Path.GetFullPath(node.AbsolutePath), out var b))
            node.SolveBadges = b;
        foreach (var child in node.Children) RestoreSolveBadges(child);
    }

    /// <summary>File node kinds that can carry a dirty mark — every kind this application can open in
    /// an editor. A kind absent here is one nothing can make dirty yet.</summary>
    private static bool IsDirtyableFile(NodeKind kind) => kind is
        NodeKind.ViewFile or NodeKind.DataDisplayFile or NodeKind.TechFile
        or NodeKind.EmSetupFile or NodeKind.HarmonicaFile or NodeKind.WBondFile
        or NodeKind.PartLibraryFile or NodeKind.MaterialLibraryFile;

    private static ProjectTreeNodeViewModel? FindNodeByPath(
        ProjectTreeNodeViewModel root, string absPath)
    {
        if (string.Equals(root.AbsolutePath, absPath, StringComparison.OrdinalIgnoreCase))
            return root;
        foreach (var child in root.Children)
        {
            var found = FindNodeByPath(child, absPath);
            if (found is not null) return found;
        }
        return null;
    }

    // ── Reveal in Workspace Tree ──────────────────────────────────────────────

    /// <summary>Raised with the row <see cref="Reveal"/> selected, so the view can focus it and scroll it into sight
    /// once the expanded rows have containers.</summary>
    public event Action<ProjectTreeNodeViewModel>? RevealRequested;

    /// <summary>True when the file at <paramref name="absPath"/> has a row in this tree, filtered out or not.</summary>
    public bool HasNodeFor(string? absPath)
        => !string.IsNullOrEmpty(absPath) && RootItems.Count > 0
           && FindNodeByPath(RootItems[0], Path.GetFullPath(absPath)) is not null;

    /// <summary>
    /// The document tab menu's Reveal in Workspace Tree: expands every folder, cell and view folder above the file's row,
    /// selects the row, and asks the view to focus it and scroll to it.
    ///
    /// <para>A file saved since the last scan has no row yet, and a referenced library's contents are read on demand, so a
    /// path not found is looked for again after a full <see cref="Refresh"/>. A row the search or a category filter is
    /// hiding cannot be shown without them, so both are cleared — that is what the user asked to see.</para>
    /// </summary>
    /// <returns>False when the file has no row in this tree at all.</returns>
    public bool Reveal(string absPath)
    {
        if (RootItems.Count == 0) return false;
        string full = Path.GetFullPath(absPath);
        var node = FindNodeByPath(RootItems[0], full);
        if (node is null)
        {
            Refresh();
            if (RootItems.Count == 0 || FindNodeByPath(RootItems[0], full) is not { } found) return false;
            node = found;
        }

        if (!IsListed(node))
        {
            // Synchronously, before any expansion is set: a search restores the expansion it overrode as it clears.
            SearchText = "";
            IsSearchOpen = false;
            FilterState.SearchQuery = "";
            if (!IsListed(node)) FilterState.SetAll(true);
        }

        // A row the tree folds into its parent (never listed under any filter) is revealed as its nearest listed ancestor.
        var target = node;
        while (target.Parent is { } p && !IsListed(target)) target = p;
        if (target.Parent is null) return false;   // the workspace root: the header, not a row

        for (var a = target.Parent; a is not null; a = a.Parent) a.IsExpanded = true;

        SelectedNodes.Clear();
        SelectedItem = target;
        RevealRequested?.Invoke(target);
        return true;
    }

    /// <summary>True when every row from the workspace root down to <paramref name="node"/> lists the next one.</summary>
    private static bool IsListed(ProjectTreeNodeViewModel node)
    {
        for (var n = node; n.Parent is { } p; n = p)
            if (!p.FilteredChildren.Contains(n)) return false;
        return true;
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private void RebuildVmTree(HashSet<string> expandedPaths)
    {
        if (_workspaceModel is null) return;
        // The rows about to be thrown away must not stay SELECTED: nothing on screen would show it,
        // and Delete would then remove a row the user can no longer see is chosen.
        SelectedNodes.Clear();
        RootItems.Clear();
        var root = new ProjectTreeNodeViewModel(
            _workspaceModel.RootNode, FilterState, expandedPaths, _actions,
            parent: null, onExpandUnreadReference: _ => WalkReferencedSubtrees());
        RootItems.Add(root);
        RestoreDirtyFlags(root);
        RestoreSolveBadges(root);
        // Point the tree at the workspace root's children — the header already names the workspace,
        // so the root row itself is omitted from the rendered tree.
        TopLevelItems = root.FilteredChildren;
        RowsRebuilt?.Invoke(this);
    }

    /// <summary>
    /// Re-asks <see cref="ITreeActions.IsNodeDirty"/> for every node of a freshly-built tree.
    /// </summary>
    /// <remarks>
    /// <b>Owner-reported, 2026-08-20:</b> <i>"when I closed my Match Designer, the schematic document
    /// became dirty, but the cell in the project tree indicated that it was not dirty — as soon as I
    /// closed the Match Designer window, the indicator on the cell changed from dirty to not
    /// dirty."</i>
    ///
    /// <para>Nothing about the Match Designer did that; <b>closing any window did</b>. The dirty
    /// indicator is PUSHED onto a node (<see cref="SetCellDirty"/>, <see cref="SetFileDirty"/>) and
    /// therefore lives only on the node object. <see cref="ProjectTreeView"/> re-scans on the
    /// workspace window's <c>Activated</c>, which is exactly what closing a second window raises, and
    /// <see cref="RebuildVmTree"/> throws every node away and builds new ones whose <c>IsDirty</c> is
    /// the field default. Every unsaved cell in the tree therefore went clean on a focus change, with
    /// the document tab still correctly showing its dot — the two disagreeing is the whole
    /// report.</para>
    ///
    /// <para>The fix is here rather than at the push sites because the state was never lost by any of
    /// them: <see cref="ITreeActions.IsNodeDirty"/> already answers the same question for the Save
    /// context menu, from the session registry and the open documents, which SURVIVE the rescan. A
    /// rebuilt tree simply has to ask it. Cheap, too — it is the same walk the build itself just
    /// did.</para>
    /// </remarks>
    private void RestoreDirtyFlags(ProjectTreeNodeViewModel node)
    {
        if (_actions is null) return;
        node.IsDirty = _actions.IsNodeDirty(node);
        foreach (var child in node.Children)
            RestoreDirtyFlags(child);
    }

    private HashSet<string> CollectExpandedPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in RootItems)
            CollectExpandedPathsRecursive(root, paths);
        return paths;
    }

    private static void CollectExpandedPathsRecursive(ProjectTreeNodeViewModel vm, HashSet<string> paths)
    {
        if (vm.IsExpanded) paths.Add(vm.AbsolutePath);
        foreach (var child in vm.Children)
            CollectExpandedPathsRecursive(child, paths);
    }
}

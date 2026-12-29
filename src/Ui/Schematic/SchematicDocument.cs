using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Dock.Model.Mvvm.Controls;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Schematic;

/// <summary>
/// Dock Document representing an open schematic in a Content tab.
/// A scratch document has <see cref="FilePath"/> == null: it is in-memory only,
/// dirty from creation, and invisible to the project tree.
/// A materialized document has a real on-disk path (set at save time, step 2+).
///
/// A document holds a navigation stack of frames; the view renders the active (top) frame's
/// session VM.  Push In / Pop Out change which frame is active without opening a new tab.
/// </summary>
public sealed class SchematicDocument : Document, IUndoableDocument, IActivatableDocument, IFileBackedDocument, IReferenceMarkedDocument
{
    /// <summary>
    /// RC-2 R-rc2-5: true when this file lives in a workspace the open one references EDITABLY —
    /// the state that is marked in the tab, because it is one somebody explicitly opted out of
    /// §7A.2's read-only default for. Set by <c>WorkspaceViewModel</c>, which is the only side that
    /// knows which workspace is asking.
    /// </summary>
    public bool IsEditableReference
    {
        get => _isEditableReference;
        set { if (_isEditableReference == value) return; _isEditableReference = value; OnPropertyChanged(); }
    }
    private bool _isEditableReference;

    // ── Activation focus — view grabs keyboard focus on tab-switch (Select All etc. without a click) ──
    private bool _activationFocusPending;
    public event Action? ActivationFocusRequested;
    public void RequestActivationFocus() { _activationFocusPending = true; ActivationFocusRequested?.Invoke(); }
    public bool ConsumeActivationFocus() { var p = _activationFocusPending; _activationFocusPending = false; return p; }

    // ── Canvas interaction — see LayoutDocument.CanvasInteracted, which this mirrors exactly ────────
    //
    // Added 2026-08-29 for the side-by-side split: clicking back into THIS document's canvas changes
    // no dock's ActiveDockable when it is already the active tab of its own pane, so nothing told the
    // workspace which pane the user had moved to. The layout and symbol editors had this hook; the
    // schematic did not, which is why a docked .csch beside a .clay would not save on ⌘S — the save
    // command went on targeting the other pane's document.
    public event Action? CanvasInteracted;
    public void NotifyCanvasInteracted() => CanvasInteracted?.Invoke();

    // ── Zoom To Fit request — the View->Zoom to Fit workspace command has no canvas reference of its
    // own, so it raises this and the already-subscribed view (see ActivationFocusRequested above) runs
    // the real ZoomToFit() on its canvas.
    public event Action? ZoomToFitRequested;
    public void RequestZoomToFit() => ZoomToFitRequested?.Invoke();

    /// <summary>File ▸ Export ▸ Picture…, which draws what the canvas shows, so the view runs it.</summary>
    public event Action? ExportPictureRequested;
    public void RequestExportPicture() => ExportPictureRequested?.Invoke();

    // ── Frame a world rectangle — ZoomToFitRequested's shape, carrying the rectangle. The Instances
    // panel's double-click (brief-find-instance-panel.md R-fi-10) is the first caller: it FRAMES the
    // component, where Sort Placement's RevealWorldRect only pans. Coordinates are schematic world units.
    public event Action<double, double, double, double>? ZoomToWorldRectRequested;
    public void RequestZoomToWorldRect(double minX, double minY, double maxX, double maxY)
        => ZoomToWorldRectRequested?.Invoke(minX, minY, maxX, maxY);

    // ── Design ▸ Place Cell Instance… — mirrors ZoomToFitRequested exactly. The cell picker is a
    // Window and lives in the view's code-behind (UI firewall); the menu item is bound to
    // WorkspaceViewModel, which has no view reference, so it raises this instead.
    public event Action? PlaceCellInstanceRequested;
    public void RequestPlaceCellInstance() => PlaceCellInstanceRequested?.Invoke();

    // ── Navigation frame ──────────────────────────────────────────────────────

    private readonly record struct NavFrame(SchematicViewModel Session, string Label);

    private readonly List<NavFrame> _frames;

    /// <summary>
    /// The current navigation depth: 0 = at the base cell, N = N levels pushed in.
    /// </summary>
    public int NavDepth => _frames.Count - 1;

    /// <summary>True when there is at least one level to pop back to.</summary>
    public bool CanPopOut => NavDepth > 0;

    /// <summary>
    /// The session VM the canvas should render and bind to.
    /// Equals <see cref="ViewModel"/> when at the base level; advances into sub-cells on Push In.
    /// </summary>
    public SchematicViewModel ActiveViewModel => _frames[^1].Session;

    /// <summary>Read-only view of the frame stack; index 0 = base. Used by the breadcrumb (hier4).</summary>
    public IReadOnlyList<(SchematicViewModel Session, string Label)> NavFrames
        => _frames.Select(f => (f.Session, f.Label)).ToList();

    // Sub-cells popped back out of with unsaved edits: still this tab's to ask about when it closes.
    private readonly List<SchematicViewModel> _poppedDirty = [];

    /// <summary>Every sub-cell session edited through this tab: those it is pushed into, and those it was popped out of with
    /// unsaved edits. Closing the tab asks about the ones no other tab holds.</summary>
    public IReadOnlyList<SchematicViewModel> SubCellSessions
        => _frames.Skip(1).Select(f => f.Session).Concat(_poppedDirty).Distinct().ToList();

    /// <summary>Unsaved edits to this document's OWN cell, whichever level is on screen. <see cref="IsDirty"/> is the level on
    /// screen, so a tab pushed into a clean sub-cell reads clean there with its own edits still unsaved.</summary>
    public bool HasOwnUnsavedWork => NavDepth == 0 ? IsDirty : ViewModel.UndoRedo.IsModified;

    private void NotePopped(SchematicViewModel popped)
    {
        popped.PropertyChanged -= OnFrameSessionChanged;
        _poppedDirty.RemoveAll(s => !s.UndoRedo.IsModified || ReferenceEquals(s, popped));
        if (popped.UndoRedo.IsModified) _poppedDirty.Add(popped);
    }

    /// <summary>
    /// Ordered breadcrumb items for the hier4 breadcrumb bar.
    /// Rebuilt on every <see cref="PushIn"/>, <see cref="PopOut"/>, or <see cref="PopTo"/>.
    /// The last item has <see cref="BreadcrumbItem.IsCurrent"/> = true; all others are clickable.
    /// </summary>
    public IReadOnlyList<BreadcrumbItem> Breadcrumbs
    {
        get
        {
            var items = new List<BreadcrumbItem>(_frames.Count);
            for (int i = 0; i < _frames.Count; i++)
                items.Add(new BreadcrumbItem(i, _frames[i].Label, i == _frames.Count - 1));
            return items;
        }
    }

    // ── View ▸ Show DC Operating Point ───────────────────────────────────────
    //
    // Held by the tab, not by the sessions: a cell's session is shared by every tab and instance showing it, and only the
    // way it was reached says which instance's values belong on it. So a cell opened on its own shows none.

    private DcOpRun? _dcOpRun;
    private IReadOnlyList<DcOpLabel>? _dcOpLabels;   // _dcOpRun's, for the frame on screen
    private bool _showDcOp;

    /// <summary>View ▸ Show DC Operating Point for this tab, at every level; off by default.</summary>
    public bool ShowDcOp
    {
        get => _showDcOp;
        set { if (SetProperty(ref _showDcOp, value)) OnPropertyChanged(nameof(DcOp)); }
    }

    /// <summary>The operating point on the schematic on screen: the test bench this tab ran, or a cell pushed into from it.
    /// Greyed once a drawing on the way down to it has changed since the run. Null when off or there is none.</summary>
    public DcOpText? DcOp => ShowDcOp && _dcOpLabels is { } labels && _dcOpRun is { } run
        ? new DcOpText(labels, _frames.Any(f => f.Session.LastEdited > run.Taken)) : null;

    /// <summary>This tab's test bench was run (null, a run with no single-point DC, leaves the previous one).</summary>
    public void SetDcOperatingPoint(DcOpRun? run)
    {
        if (run is null) return;
        _dcOpRun = run;
        RefreshDcOp();
    }

    private void RefreshDcOp()
    {
        _dcOpLabels = _dcOpRun?.LabelsAt([.. _frames.Skip(1).Select(f => f.Label)]);
        OnPropertyChanged(nameof(DcOp));
    }

    private void OnFrameSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SchematicViewModel.LastEdited)) OnPropertyChanged(nameof(DcOp));
    }

    /// <summary>Raised whenever the active frame changes (push, pop, popTo).</summary>
    public event EventHandler? ActiveViewModelChanged;

    // ── Active-VM subscriptions ────────────────────────────────────────────────

    private SchematicViewModel? _activeSubscribedVm;

    private void OnActiveUndoRedoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UndoRedoStack.IsModified))
            IsDirty = ActiveViewModel.UndoRedo.IsModified;
    }

    private void OnActiveVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SchematicViewModel.RenderModel))
            OnPropertyChanged(nameof(Model));
    }

    private void RebindActiveVm(SchematicViewModel newVm)
    {
        if (_activeSubscribedVm is not null)
        {
            _activeSubscribedVm.UndoRedo.PropertyChanged -= OnActiveUndoRedoChanged;
            _activeSubscribedVm.PropertyChanged           -= OnActiveVmPropertyChanged;
        }

        _activeSubscribedVm = newVm;
        newVm.UndoRedo.PropertyChanged += OnActiveUndoRedoChanged;
        newVm.PropertyChanged           += OnActiveVmPropertyChanged;

        // Recompute dirty and title from the new active session.
        _isDirty = newVm.UndoRedo.IsModified;
        UpdateTitle();
    }

    // ── Navigation ops ────────────────────────────────────────────────────────

    /// <summary>
    /// Pushes a sub-cell session onto the navigation stack; the tab now renders it.
    /// <paramref name="label"/> is the instance designator (e.g. "X1") shown in the breadcrumb.
    /// </summary>
    public void PushIn(SchematicViewModel session, string label)
    {
        _frames.Add(new NavFrame(session, label));
        session.PropertyChanged += OnFrameSessionChanged;
        session.PlacementActivationRequested += OnPlacementActivationRequested;
        RebindActiveVm(session);
        RaiseRetargetEvents();
    }

    /// <summary>
    /// Pops the top frame and returns the popped session (for retirement).
    /// Returns null when already at the base level.
    /// </summary>
    public SchematicViewModel? PopOut()
    {
        if (!CanPopOut) return null;
        var popped = _frames[^1].Session;
        _frames.RemoveAt(_frames.Count - 1);
        NotePopped(popped);
        RebindActiveVm(ActiveViewModel);
        RaiseRetargetEvents();
        return popped;
    }

    /// <summary>
    /// Pops down to <paramref name="frameIndex"/> (clamped; 0 = base) and returns the popped
    /// sessions in pop order (outermost first).  Used by the breadcrumb (hier4).
    /// </summary>
    public IReadOnlyList<SchematicViewModel> PopTo(int frameIndex)
    {
        frameIndex = Math.Clamp(frameIndex, 0, _frames.Count - 1);
        var popped = new List<SchematicViewModel>();
        while (_frames.Count - 1 > frameIndex)
        {
            popped.Add(_frames[^1].Session);
            _frames.RemoveAt(_frames.Count - 1);
            NotePopped(popped[^1]);
        }
        if (popped.Count > 0)
        {
            RebindActiveVm(ActiveViewModel);
            RaiseRetargetEvents();
        }
        return popped;
    }

    private void RaiseRetargetEvents()
    {
        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(ActiveViewModel));
        OnPropertyChanged(nameof(NavDepth));
        OnPropertyChanged(nameof(CanPopOut));
        OnPropertyChanged(nameof(NavFrames));
        OnPropertyChanged(nameof(Breadcrumbs));
        RefreshDcOp();
        ActiveViewModelChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Base title + dirty ───────────────────────────────────────────────────

    private string _baseTitle;

    /// <summary>The base session VM (what the document was opened on); never changes.</summary>
    public SchematicViewModel ViewModel { get; }

    /// <summary>
    /// The undo stack the workspace's global Undo/Redo routes through. Must follow the ACTIVE
    /// frame, not the base — otherwise Undo/Redo operate on the top-level cell while the user is
    /// pushed into a sub-cell (the reported bug). Changes on every Push In / Pop Out / Pop To.
    /// </summary>
    public UndoRedoStack UndoRedo => ActiveViewModel.UndoRedo;

    /// <summary>Message sink for posting save/error messages; null if no sink was provided at construction.</summary>
    public IMessageSink? Messages { get; init; }

    /// <summary>Workspace-level hierarchy service for Push In / Pop Out / Open Cell in New Tab. Injected at creation; null in tests.</summary>
    public IHierarchyHost? Hierarchy { get; init; }

    /// <summary>Current render snapshot from the active session (convenience alias for canvas binding).</summary>
    public SchematicModel? Model => ActiveViewModel.RenderModel;

    // ── Scratch / dirty identity ───────────────────────────────────────────────

    /// <summary>
    /// Absolute on-disk path of the .csch file, or null for a scratch document.
    /// Set once at materialization (step 2); null = scratch.
    /// </summary>
    public string? FilePath { get; private set; }

    /// <summary>True when this document has no on-disk path yet (scratch mode).</summary>
    public bool IsScratch => FilePath is null;

    private bool _isDirty;

    /// <summary>
    /// True when the active session has unsaved content.
    /// Driven by the active frame's <c>UndoRedoStack.CanUndo</c>; recomputed on every retarget.
    /// </summary>
    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (_isDirty == value) return;
            _isDirty = value;
            UpdateTitle();
        }
    }

    private void UpdateTitle()
    {
        string activeLabel = NavDepth == 0 ? _baseTitle : _frames[^1].Label;
        Title = _isDirty ? $"• {activeLabel}" : activeLabel;
    }

    // ── Constructor ───────────────────────────────────────────────────────────

    /// <param name="cellName">Display name / base title for the tab.</param>
    /// <param name="viewModel">The schematic view model (base session).</param>
    /// <param name="filePath">
    /// Absolute path of the .csch file on disk, or null for a scratch (in-memory) document.
    /// </param>
    public SchematicDocument(string cellName, SchematicViewModel viewModel, string? filePath = null)
    {
        _baseTitle = cellName;
        Id         = cellName;
        FilePath   = filePath;
        ViewModel  = viewModel;

        // Initialize the frame stack with the base frame.
        _frames = new List<NavFrame> { new(viewModel, cellName) };
        viewModel.PropertyChanged += OnFrameSessionChanged;

        // Start clean; first undoable edit on the active VM makes this dirty.
        _isDirty = false;
        Title    = _baseTitle;

        // Wire up the initial active-VM subscriptions.
        RebindActiveVm(viewModel);
        viewModel.PlacementActivationRequested += OnPlacementActivationRequested;
    }

    /// <summary>
    /// A frame of this document was handed a fragment to place from another window (the Filter
    /// Designer): bring this document forward so the ghost is where the user will look.
    /// </summary>
    private void OnPlacementActivationRequested() => Hierarchy?.BringToFront(this);

    // ── Materialization ───────────────────────────────────────────────────────

    /// <summary>
    /// Transitions this scratch document to materialized: sets its on-disk path and
    /// clears the dirty flag. Called by the plan executor (L2) after the .csch is written.
    /// After this call IsScratch is false and the tab title loses its bullet.
    /// Must only be called once per document (from scratch to materialized is one-way).
    /// </summary>
    internal void Materialize(string filePath, string? cellName = null)
    {
        FilePath = filePath;
        if (cellName is not null) Id = cellName;
        SyncTitleToPath();
        IsDirty = false;   // only calls UpdateTitle() when the flag actually CHANGES…
        UpdateTitle();     // …so refresh unconditionally — a rename of an already-clean document
                           // would otherwise leave the tab showing the old title.
    }

    /// <summary>
    /// Updates path and title after "Save As" on an already-materialized document.
    /// Unlike <see cref="Materialize"/>, this may be called repeatedly.
    /// </summary>
    internal void OnSavedAs(string filePath, string? cellName = null)
    {
        FilePath = filePath;
        if (cellName is not null) Id = cellName;
        SyncTitleToPath();
        UpdateTitle();
    }

    /// <summary>
    /// The tab reads the FILE NAME, extension and all — the same thing
    /// <c>WorkspaceViewModel.OpenOrActivateSchematic</c> titles a document opened from disk,
    /// and what <c>LayoutDocument</c>/<c>SymbolEditorDocument</c>'s own SyncTitleToPath already do.
    ///
    /// <para>Owner report, 2026-09-01: saving a scratch schematic left the tab reading "01" while
    /// closing and reopening the same file read "01.csch". The save paths were retitling from the
    /// CELL name (the plan executor) or the file STEM (Save As), so the one name a document showed
    /// depended on how it had last been opened.</para>
    ///
    /// <para><c>Id</c> is deliberately NOT this: it stays the cell/stem name, which
    /// is what the save picker suggests and what gets written into the <c>.csch</c> as its
    /// <c>CellName</c>.</para>
    /// </summary>
    private void SyncTitleToPath()
    {
        if (FilePath is { Length: > 0 } path) _baseTitle = System.IO.Path.GetFileName(path);
    }
}

/// <summary>
/// Single item in the hierarchy breadcrumb bar shown by <see cref="SchematicDocument.Breadcrumbs"/>.
/// Promoted to top-level so Avalonia compiled bindings can reference it via <c>x:DataType</c>.
/// </summary>
public sealed record BreadcrumbItem(int FrameIndex, string Text, bool IsCurrent)
{
    /// <summary>True for all crumbs except the first (base) one; drives separator glyph visibility.</summary>
    public bool IsNotFirst => FrameIndex > 0;
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Core.Design;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Analysis;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Views.Dialogs;
using CircuitRF.Ui.Clipboard;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// The single VM for the Analyses list — hosted both in the dock tool and in the
/// "Setup Analyses…" modal (one VM, two hosts).
///
/// Operates on the active schematic's <see cref="SchematicEditModel.Analyses"/> list via the
/// schematic's undo stack so mutations mark the document dirty and are undoable.
/// </summary>
public sealed partial class AnalysesListViewModel : ObservableObject
{
    private SchematicViewModel? _schematicVm;

    // ── List state ────────────────────────────────────────────────────────────

    public ObservableCollection<AnalysisRowViewModel> Rows { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private AnalysisRowViewModel? _selectedRow;

    // Full selection list for multi-select copy — maintained by code-behind SelectionChanged.
    private IReadOnlyList<AnalysisRowViewModel> _selectedRows = [];

    // Current workspace dir — set by WorkspaceViewModel via AnalysesTool.SetWorkspaceDir.
    private string? _workspaceDir;

    /// <summary>True when no schematic is active (neutral "open a schematic" state).</summary>
    [ObservableProperty] private bool _noActiveSchematic = true;

    /// <summary>Header text — filename of the active schematic, or "Analyses" when none/unsaved.</summary>
    [ObservableProperty] private string _headerLabel = "Analyses";

    /// <summary>True when a schematic is active but has no analyses (HIG empty state).</summary>
    public bool IsEmpty => !NoActiveSchematic && Rows.Count == 0;

    // ── Results file override (R-res-2/3) ─────────────────────────────────────
    //
    // One file per RUN (not per analysis), so this is a single schematic-level setting shown once
    // near the analyses list — never a field on each analysis card, which would wrongly imply a
    // per-analysis file. Blank means the §1 default (<schematicKey>.npy).

    /// <summary>Staged text for the "Results file" field. Committed via CommitResultsFileName
    /// (view code-behind LostFocus/Enter), mirroring every other staged text field in this codebase.</summary>
    [ObservableProperty] private string _resultsFileNameText = "";

    /// <summary>Set by the view while the results-file TextBox has focus, so an unrelated model
    /// change (e.g. adding an analysis) never clobbers text the user is mid-typing.</summary>
    public bool ResultsFileNameFocused { get; set; }

    private void RefreshResultsFileNameText()
        => ResultsFileNameText = _schematicVm?.EditModel.ResultsFileName ?? "";

    /// <summary>Commits the results-file field: sanitizes (strips path separators and any other
    /// character the filesystem disallows in a plain file name — R-res-2's "reject or sanitize path
    /// separators"), appends ".npy" when absent so the text box always shows the EXACT file name a run
    /// writes (never just the stem the user happened to type), then pushes an undoable
    /// SetResultsFileNameCommand only when the resulting value actually differs from what's stored.
    /// Blank commits null (→ the default).</summary>
    public void CommitResultsFileName(string text)
    {
        if (_schematicVm is null) return;
        var sanitized = RunResultsWriter.SanitizeFileNameComponent(text);
        if (sanitized.Length > 0 && !sanitized.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
            sanitized += ".npy";
        var newValue  = sanitized.Length == 0 ? null : sanitized;
        var current   = _schematicVm.EditModel.ResultsFileName;
        if (!string.Equals(newValue, current, StringComparison.Ordinal))
            ExecuteEdit(new SetResultsFileNameCommand(_schematicVm.EditModel, newValue));
        ResultsFileNameText = sanitized;   // reflect the sanitized+extended form even on a same-value commit
    }

    // ── Run event (panel → WorkspaceViewModel) ────────────────────────────────

    /// <summary>Raised when the Run button is pressed; WorkspaceViewModel runs the retained schematic.</summary>
    public event Action? RunRequested;

    /// <summary>Raised by a card's Run item; WorkspaceViewModel runs the retained schematic
    /// with the run narrowed to this analysis's chain.</summary>
    public event Action<Analysis>? RunOneRequested;

    // ── Every edit this panel makes ──────────────────────────────────────────

    /// <summary>
    /// Raised after an edit has been pushed onto a schematic session's undo stack, carrying the
    /// session it landed on. <b>This is what makes Undo work from this panel.</b> The panel is a tool,
    /// so it is never the document dock's active dockable; it RETAINS its schematic when focus moves
    /// (its analyses stay readable beside the Data Display a run just opened); and it edits the BASE
    /// session even while that tab is pushed into a sub-cell. The shell's Undo follows the active
    /// DOCUMENT, so without being told, it had nothing to do with the edit the user just made here.
    /// </summary>
    public event Action<SchematicViewModel>? EditCommitted;

    /// <summary>
    /// The one place this panel mutates a schematic. Pushes the command onto the session's undo stack
    /// — which is what makes it undoable and marks the document dirty — and then says which session it
    /// landed on, because nothing else in the shell can work that out for a tool panel.
    /// </summary>
    internal void ExecuteEdit(IUiCommand cmd)
    {
        if (_schematicVm is null) return;
        _schematicVm.Execute(cmd);
        EditCommitted?.Invoke(_schematicVm);
    }

    [RelayCommand(CanExecute = nameof(HasActiveSchematic))]
    private void Run() => RunRequested?.Invoke();

    // ── Card context menu (right-click on a row) ─────────────────────────────
    //
    // Every item takes the ROW as its parameter rather than reading SelectedRow: a right-click does
    // not move a ListBox's selection, so a menu that acted on the selection would run or delete a
    // card the user was not pointing at — the one mistake a Delete item must not make.

    /// <summary>Card menu ▸ "Run All Analyses" — the panel's Run button, reached from the card.</summary>
    [RelayCommand(CanExecute = nameof(HasActiveSchematic))]
    private void RunAll() => RunRequested?.Invoke();

    /// <summary>
    /// Card menu ▸ Run (named after the card) — only this card's CHAIN runs, and the other chains in the
    /// schematic do not. The chain is the whole of it: every enabled parametric sweep wrapping the
    /// card runs too, whichever card of the chain was pointed at. Dispatching the bare card instead
    /// would drop those sweep axes and still produce a converged, complete-looking result — a
    /// one-frequency loadpull is indistinguishable on screen from the swept one that was asked for.
    /// </summary>
    [RelayCommand]
    private void RunThis(AnalysisRowViewModel? row)
    {
        if (row is null || _schematicVm is null) return;
        RunOneRequested?.Invoke(row.Analysis);
    }

    /// <summary>Card menu ▸ "Delete" — removes this card, undoably, exactly as the toolbar's Remove
    /// does for the selected one.</summary>
    [RelayCommand]
    private void DeleteRow(AnalysisRowViewModel? row)
    {
        if (row is null || _schematicVm is null) return;
        ExecuteEdit(new RemoveAnalysisCommand(_schematicVm.EditModel, row.Analysis));
    }

    // ── Active-schematic binding ──────────────────────────────────────────────

    /// <summary>Called by the dock tool (and modal host) when the active schematic changes.</summary>
    public void SetActiveSchematic(SchematicViewModel? vm, string? schematicName = null)
    {
        if (_schematicVm is not null)
            _schematicVm.EditModel.Changed -= OnModelChanged;

        _schematicVm      = vm;
        NoActiveSchematic = vm is null;
        HeaderLabel       = string.IsNullOrEmpty(schematicName) ? "Analyses" : schematicName;

        if (vm is not null)
            vm.EditModel.Changed += OnModelChanged;

        RefreshResultsFileNameText();
        RebuildRows();
        RebuildCornerRows();
    }

    // ── Corners ───────────────────────────────────────────────────────────────
    //
    // Per testbench, like the results-file field beside it: a corner is a statement about THIS run.
    // The block is absent — not greyed — when no referenced kit declares a corner, which is the
    // ordinary case; a permanently-empty picker in front of every user who will never need one is
    // clutter, not information.

    /// <summary>The axes the workspace offers. Set by <see cref="Dock.AnalysesTool.SetCornerAxes"/>.</summary>
    private IReadOnlyList<WorkspaceCornerAxis> _cornerAxes = [];

    public ObservableCollection<CornerAxisRowViewModel> CornerRows { get; } = new();

    /// <summary>True when the workspace offers at least one corner axis AND a schematic is open to
    /// set it on. Drives the block's visibility — absent, never disabled.</summary>
    public bool HasCorners => !NoActiveSchematic && CornerRows.Count > 0;

    /// <summary>
    /// Whether the corner rows are showing. <b>Collapsed by default, and that is the point.</b> A kit
    /// declares one corner file per device family per simulator flavour — a real one ships twelve —
    /// so an always-open block pushes the analyses themselves off the panel, which is exactly what it
    /// did. Session state only: which corners are SET belongs to the design, whether the list is open
    /// does not.
    /// </summary>
    [ObservableProperty] private bool _cornersExpanded;

    /// <summary>One line standing in for the collapsed rows, so the header still answers "is anything
    /// set here?" without being expanded.</summary>
    public string CornersSummaryText
    {
        get
        {
            int set   = CornerRows.Count(r => r.SelectedOption?.Section is not null);
            int stale = CornerRows.Count(r => r.IsStale);

            string head = set == 0
                ? $"{CornerRows.Count} available · using kit defaults"
                : $"{CornerRows.Count} available · {set} set";

            return stale > 0 ? $"{head} · {stale} no longer offered" : head;
        }
    }

    /// <summary>
    /// How the panel body scrolls. <b>Enabled only when there are corners</b>, which is what keeps
    /// the ordinary case free of a scroller wrapping the analyses list's own one.
    ///
    /// <para><c>Disabled</c> is not "no scrolling" — it constrains the body to the viewport height,
    /// so the list area's star row still works and the list scrolls itself, exactly as it did before
    /// corners existed. <c>Auto</c> measures the body at its natural height instead, so an expanded
    /// corner list and the analyses below it are both reachable by scrolling the panel.</para>
    /// </summary>
    public ScrollBarVisibility BodyScrollMode =>
        HasCorners ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;

    public void SetCornerAxes(IReadOnlyList<WorkspaceCornerAxis> axes)
    {
        _cornerAxes = axes ?? [];
        RebuildCornerRows();
    }

    private void RebuildCornerRows()
    {
        CornerRows.Clear();

        if (_schematicVm is not null)
            foreach (var axis in _cornerAxes)
                CornerRows.Add(new CornerAxisRowViewModel(
                    axis,
                    _schematicVm.EditModel.CornerSelections.TryGetValue(axis.Key, out var sel) ? sel : null,
                    CommitCornerSelection));

        OnPropertyChanged(nameof(HasCorners));
        OnPropertyChanged(nameof(BodyScrollMode));
        OnPropertyChanged(nameof(CornersSummaryText));
    }

    private void CommitCornerSelection(string axisKey, string? section)
    {
        if (_schematicVm is null) return;

        var current = _schematicVm.EditModel.CornerSelections.TryGetValue(axisKey, out var v) ? v : null;
        if (string.Equals(current, section, StringComparison.Ordinal)) return;

        ExecuteEdit(new SetCornerSelectionCommand(_schematicVm.EditModel, axisKey, section));
    }

    private void OnModelChanged(object? sender, EventArgs e)
    {
        RebuildRows();
        // Never clobber text the user is mid-typing (mirrors the Layout editor's staged-field
        // focus guard) — an unrelated edit (add/remove analysis, undo elsewhere) still refreshes it.
        if (!ResultsFileNameFocused)
            RefreshResultsFileNameText();

        // In place, not rebuilt: this is what makes Undo of a corner change move the combo, without
        // the row being torn down underneath the user mid-selection.
        if (_schematicVm is not null)
            foreach (var row in CornerRows)
                row.SyncFromModel(
                    _schematicVm.EditModel.CornerSelections.TryGetValue(row.Axis.Key, out var sel) ? sel : null);

        OnPropertyChanged(nameof(CornersSummaryText));
    }

    private void RebuildRows()
    {
        SelectedRow = null;
        Rows.Clear();
        if (_schematicVm is null) return;

        foreach (var a in _schematicVm.EditModel.Analyses)
            Rows.Add(new AnalysisRowViewModel(a, _schematicVm) { Owner = this });

        OnPropertyChanged(nameof(IsEmpty));
        RefreshCommandStates();
    }

    // ── Commands ──────────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(HasActiveSchematic))]
    private async Task Add(Window? owner)
    {
        if (_schematicVm is null) return;
        var vm     = new AnalysisEditorViewModel(_schematicVm.EditModel,
                         workspaceRoot: _schematicVm.WorkspaceRoot, preferredSolver: CircuitSolverPreference.Current);
        var result = await AnalysisEditorDialog.ShowAsync(owner, vm, isEdit: false);
        if (result is null) return;
        ExecuteEdit(new AddAnalysesCommand(_schematicVm.EditModel, result));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Edit(Window? owner)
    {
        if (SelectedRow is null || _schematicVm is null) return;
        var vm = new AnalysisEditorViewModel(_schematicVm.EditModel, SelectedRow.Analysis,
                     workspaceRoot: _schematicVm.WorkspaceRoot);

        // Collect the old chain before opening the dialog.
        var oldChainNames = vm.EditingChainNames;
        var oldChain = _schematicVm.EditModel.Analyses
            .Where(a => oldChainNames.Contains(a.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var result = await AnalysisEditorDialog.ShowAsync(owner, vm, isEdit: true);
        if (result is null) return;
        ExecuteEdit(new EditAnalysisChainCommand(_schematicVm.EditModel, oldChain, result));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        if (SelectedRow is null || _schematicVm is null) return;
        ExecuteEdit(new RemoveAnalysisCommand(_schematicVm.EditModel, SelectedRow.Analysis));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        if (SelectedRow is null || _schematicVm is null) return;
        ExecuteEdit(new DuplicateAnalysisCommand(_schematicVm.EditModel, SelectedRow.Analysis));
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => MoveSelected(up: true);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => MoveSelected(up: false);

    // Moves the selected card (sweep → reorder within chain; base → move whole chain), then
    // re-selects it. Execute fires EditModel.Changed → RebuildRows, which nulls SelectedRow and
    // replaces every row instance, so we re-find the moved card by name to keep its highlight.
    private void MoveSelected(bool up)
    {
        if (SelectedRow is null || _schematicVm is null) return;
        var    moved     = SelectedRow.Analysis;
        string movedName = moved.Name;

        if (moved is ParametricSweepAnalysis psa)
            ExecuteEdit(new ReorderSweepInChainCommand(_schematicVm.EditModel, psa, moveInner: up));
        else
            ExecuteEdit(new MoveAnalysisChainCommand(_schematicVm.EditModel, moved, moveUp: up));

        SelectedRow = Rows.FirstOrDefault(r =>
            string.Equals(r.Analysis.Name, movedName, StringComparison.OrdinalIgnoreCase));
    }

    // ── Copy / Paste (clipboard, §5.2) ───────────────────────────────────────

    /// <summary>Copies selected analyses to the clipboard via the step-2 shared serializer.</summary>
    [RelayCommand(CanExecute = nameof(CanCopy))]
    private async Task Copy(Window? window)
    {
        if (_schematicVm is null) return;
        // Use all selected rows; fall back to SelectedRow for single-select.
        IReadOnlyList<Analysis> toCopy;
        if (_selectedRows.Count > 0)
            toCopy = _selectedRows.Select(r => r.Analysis).ToList();
        else if (SelectedRow is not null)
            toCopy = [SelectedRow.Analysis];
        else
            return;
        await CopyToClipboard(window, ExpandSelectionToChains(toCopy));
    }

    /// <summary>Expands a selection so any selected base analysis also carries the parametric sweeps
    /// that (transitively) wrap it. Result is ordered by position in the model so chains stay contiguous
    /// (base first, then its sweeps inner→outer). Selected sweeps with no selected base come along alone.</summary>
    internal IReadOnlyList<Analysis> ExpandSelectionToChains(IEnumerable<Analysis> selected)
    {
        if (_schematicVm is null) return selected.ToList();
        var all  = _schematicVm.EditModel.Analyses;
        var keep = new HashSet<Analysis>(selected);

        // Map inner name → its wrapping sweep (follow InnerAnalysisName forward).
        var sweepsByInner = all.OfType<ParametricSweepAnalysis>()
            .ToLookup(p => p.InnerAnalysisName, StringComparer.OrdinalIgnoreCase);

        foreach (var a in keep.ToList())
            if (a is not ParametricSweepAnalysis)   // a base — pull its chain outward
            {
                var cursor = a.Name;
                while (sweepsByInner[cursor].FirstOrDefault() is { } sw)
                { keep.Add(sw); cursor = sw.Name; }
            }

        return all.Where(keep.Contains).ToList();   // model order → contiguous chains
    }

    /// <summary>Copies all schematic analyses to the clipboard.</summary>
    [RelayCommand(CanExecute = nameof(HasActiveSchematic))]
    private async Task CopyAll(Window? window)
    {
        if (_schematicVm is null) return;
        await CopyToClipboard(window, _schematicVm.EditModel.Analyses);
    }

    /// <summary>
    /// Pastes analyses from the clipboard, appending with name-collision resolution.
    /// Non-analysis clipboard content is a safe no-op.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasActiveSchematic))]
    private async Task Paste(Window? window)
    {
        if (_schematicVm is null) return;
        var clipboard = TopLevel.GetTopLevel(window)?.Clipboard;
        if (clipboard is null) return;

        string? json = await ClipboardRead.TextAsync(clipboard);
        if (string.IsNullOrWhiteSpace(json)) return;

        List<Analysis> toPaste;
        try
        {
            (toPaste, _) = AnalysisSerialization.Deserialize(json);
        }
        catch
        {
            return; // non-analysis clipboard — safe no-op
        }

        if (toPaste.Count == 0) return;
        ExecuteEdit(new PasteAnalysesCommand(
            _schematicVm.EditModel, toPaste, retargetInner: SelectedRow?.Analysis.Name));
    }

    // ── Templates (§5.3) ─────────────────────────────────────────────────────

    /// <summary>
    /// Saves selected analyses (or all when nothing is selected) as a named <c>.canl</c> template.
    /// Writes to the workspace templates dir when a workspace is open, otherwise to the user templates dir.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasActiveSchematic))]
    private async Task SaveAsTemplate(Window? window)
    {
        if (_schematicVm is null) return;

        IReadOnlyList<Analysis> toSave = _selectedRows.Count > 0
            ? _selectedRows.Select(r => r.Analysis).ToList()
            : _schematicVm.EditModel.Analyses;

        if (toSave.Count == 0) return;

        var result = await SaveAsTemplateDialog.ShowAsync(window, toSave);
        if (result is null) return;

        var targetDir = (_workspaceDir is not null
            ? TemplateManager.WorkspaceTemplatesDir(_workspaceDir)
            : null) ?? TemplateManager.UserTemplatesDir;

        // Collision guard
        if (window is not null && TemplateManager.TemplateExists(targetDir, result.Name))
        {
            var confirm = new SaveChangesDialog(
                $"A template named \"{result.Name}\" already exists. Overwrite it?",
                saveLabel:     "Overwrite",
                dontSaveLabel: null,
                cancelLabel:   "Cancel",
                title:         "Overwrite Template");
            var cr = await confirm.ShowDialog<SaveChangesResult>(window);
            if (cr != SaveChangesResult.Save) return;
        }

        try
        {
            var path = TemplateManager.SaveTemplate(targetDir, result.Name, result.Description, toSave, []);
            _schematicVm.MessageSink?.Success(path, path);
        }
        catch (Exception ex)
        {
            _schematicVm.MessageSink?.Error($"Failed to save template: {ex.Message}");
        }
    }

    /// <summary>
    /// Opens the Insert-from-Template picker; appending the selected bundle (collision-resolved)
    /// as one undoable action.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasActiveSchematic))]
    private async Task InsertFromTemplate(Window? window)
    {
        if (_schematicVm is null) return;
        var template = await InsertFromTemplateDialog.ShowAsync(window, _workspaceDir);
        if (template is null) return;
        ExecuteEdit(new PasteAnalysesCommand(_schematicVm.EditModel, template.Analyses));
    }

    // ── Multi-select support (updated by code-behind SelectionChanged) ────────

    /// <summary>Called by AnalysesListView code-behind when ListBox selection changes.</summary>
    internal void UpdateSelection(IReadOnlyList<AnalysisRowViewModel> rows)
    {
        _selectedRows = rows;
        CopyCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Called by WorkspaceViewModel (via AnalysesTool) when the open workspace changes.</summary>
    public void SetWorkspaceDir(string? workspaceDir) => _workspaceDir = workspaceDir;

    // ── CanExecute guards ─────────────────────────────────────────────────────

    private bool HasActiveSchematic() => _schematicVm is not null;
    private bool HasSelection()       => SelectedRow is not null && _schematicVm is not null;
    private bool CanCopy()            => _schematicVm is not null && (_selectedRows.Count > 0 || SelectedRow is not null);

    private bool CanMoveUp()
    {
        if (SelectedRow is null || _schematicVm is null) return false;
        var list = _schematicVm.EditModel.Analyses;
        int idx = list.IndexOf(SelectedRow.Analysis);
        if (idx < 0) return false;

        if (SelectedRow.Analysis is ParametricSweepAnalysis)
        {
            // Not at the innermost slot ⇒ can move inward (the slot above it is also a sweep).
            return idx > 0 && list[idx - 1] is ParametricSweepAnalysis;
        }
        // Base: a chain block exists above.
        int b = idx;
        while (b > 0 && list[b] is ParametricSweepAnalysis) b--;
        return b > 0;
    }

    private bool CanMoveDown()
    {
        if (SelectedRow is null || _schematicVm is null) return false;
        var list = _schematicVm.EditModel.Analyses;
        int idx = list.IndexOf(SelectedRow.Analysis);
        if (idx < 0) return false;

        if (SelectedRow.Analysis is ParametricSweepAnalysis)
        {
            // Not at the outermost slot ⇒ can move outward (the slot below it is also a sweep).
            return idx + 1 < list.Count && list[idx + 1] is ParametricSweepAnalysis;
        }
        // Base: compute this chain's end; a block exists below.
        int b = idx;
        while (b > 0 && list[b] is ParametricSweepAnalysis) b--;
        int end = b;
        while (end + 1 < list.Count && list[end + 1] is ParametricSweepAnalysis) end++;
        return end + 1 < list.Count;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void RefreshCommandStates()
    {
        RunCommand.NotifyCanExecuteChanged();
        RunAllCommand.NotifyCanExecuteChanged();
        AddCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        CopyAllCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        SaveAsTemplateCommand.NotifyCanExecuteChanged();
        InsertFromTemplateCommand.NotifyCanExecuteChanged();
    }

    private static async Task CopyToClipboard(Window? window, IReadOnlyList<Analysis> analyses)
    {
        var clipboard = TopLevel.GetTopLevel(window)?.Clipboard;
        if (clipboard is null) return;
        string json = AnalysisSerialization.Serialize(analyses, []);
        await clipboard.SetTextAsync(json);
    }
}

// VM for the .cem EM setup editor (brief-L6-L7-em-ui.md U3).
//
// D3 — every EM setting is controlled here. Nothing that affects the answer lives in a transient
// dialog, a canvas mode, or a hardcoded panel default.
//
// R-em-13 — CanSolve is called on every settings change and its reason is shown LIVE, not on the
// Simulate click. The kernel already words every problem-level refusal; surfacing it as you type is
// free, and it is what makes the panel feel bounded rather than broken.
//
// R-em-21 — no physics in src/Ui. Every number this panel shows comes from the extractor's readback,
// from EmMeshReport, or from the returned DataSet. If a quantity is wanted that the engine does not
// return, add it to the engine and its "tline" group — do not compute it here.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Engine;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Commands;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.Layout.Em;

// EmLayoutSource moved to CircuitRF.Design.Layout.Em — EmRunService.Run takes one, so the record had
// to cross the firewall with the run service. Only the record moved; this editor stays (§5).

/// <summary>One read-only stackup row for R-em-12's "the stackup is SHOWN, not edited" panel.</summary>
public sealed record EmStackupRow(
    string Kind,
    string Name,
    string Thickness,
    string Electrical,
    string DrawingLayers,
    bool   IsSignal,
    bool   IsGround);

/// <summary>
/// RP-1: one row of the "Return plane" combobox. <see cref="Name"/> is the stackup entry name the
/// <c>.cem</c> stores (empty for the "(automatic)" row); <see cref="Display"/> is what the list
/// shows. They are separate because the list MARKS the ground-designated entries and a display
/// string parsed back into a name would break on the first technology whose layer is called
/// "Inner 1 (ground reference)".
/// </summary>
public sealed record EmReturnPlaneChoice(string Name, string Display);

public sealed partial class EmSetupEditorViewModel : ObservableObject
{
    /// <summary>Absolute path of the <c>.cem</c>. Never null — R-em-9: a <c>.cem</c> is
    /// workspace-scoped and never scratch, mirroring <c>TechDocument</c>.</summary>
    public string FilePath { get; private set; }

    public EmSetup Working { get; private set; }

    public UndoRedoStack UndoRedo { get; } = new();
    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }
    public IRelayCommand SaveCommand { get; }

    [ObservableProperty] private bool _isDirty;

    /// <summary>Wired by the workspace. Returns null when the reference does not resolve — which
    /// degrades to a stated message, never a throw (Tier D).</summary>
    public Func<string, EmLayoutSource?>? ResolveLayout { get; set; }

    /// <summary>
    /// Turns an absolute <c>.clay</c> path into the form <see cref="EmSetup.LayoutRef"/> stores —
    /// workspace-relative when the layout is inside the workspace, absolute otherwise. The rule is
    /// the workspace's (it owns the root), and it must be the exact inverse of the resolution
    /// <see cref="ResolveLayout"/> performs, or Change Layout would write a reference that then
    /// fails to resolve. Unset falls back to the absolute path, which always resolves.
    /// </summary>
    public Func<string, string>? MakeLayoutRef { get; set; }

    /// <summary>
    /// Wired by the workspace: show the <c>.clay</c> this setup analyses, given its ABSOLUTE path and
    /// whether the user asked for a window of its own. Unset (a headless view model, a test) simply
    /// means the two context-menu items do nothing, which is why
    /// <see cref="CanOpenLayout"/> gates them on the reference having resolved rather than on this.
    ///
    /// <para>The panel hands over a path and nothing else. Whether that layout is already open, which
    /// window it is in, and what "a new window" means in a docking layout are all the shell's
    /// questions, and they have one answer each already — a second one here would be the copy that
    /// drifts.</para>
    /// </summary>
    public Action<string, bool>? OpenLayoutRequested { get; set; }

    /// <summary>What <see cref="EmGeometry.Flatten"/> had to say about the last refresh's geometry —
    /// carried on a field because <c>RefreshPlanar</c> builds its own note list and both paths must
    /// report the same thing about the same artwork.</summary>
    private IReadOnlyList<string> _geometryNotes = [];

    public event Action<string>? SaveError;
    public event Action<string>? EmSetupSaved;

    /// <summary>Raised after a successful <see cref="SaveAs"/>, with the NEW absolute path. Distinct
    /// from <see cref="EmSetupSaved"/> because the workspace has to re-key its open-document map and
    /// the document has to retitle — neither is needed for an ordinary save.</summary>
    public event Action<string>? EmSetupSavedAs;

    /// <summary>
    /// D2 — <b>Simulate</b> runs the EM simulation; <b>Mesh</b> computes the mesh only. The Mesh
    /// button never solves. This seam is what the workspace wires the run path onto (R-em-18: the
    /// same five steps as <c>RunSchematicDocAsync</c> with a different middle) — the VM itself owns
    /// no dispatcher, no results writer and no Data Display.
    /// </summary>
    public Func<EmSetupEditorViewModel, Task>? RunRequested { get; set; }

    /// <summary>
    /// Cancels the run currently in flight. Set by the host alongside <see cref="IsRunning"/>, and
    /// cleared with it — so the Cancel button can only ever exist while there is something to cancel.
    ///
    /// <para>The cancellation SOURCE stays with the host, not here: this view model has no business
    /// owning a <c>CancellationTokenSource</c>, and keeping it out is what lets this whole file stay
    /// framework-free.</para>
    /// </summary>
    public Action? CancelRequested { get; set; }

    /// <summary>
    /// Finishes the run in flight early, keeping everything solved so far. Set and cleared by the
    /// host exactly as <see cref="CancelRequested"/> is, and null when the host offers no such thing
    /// — a run with no stop simply has an inert menu item rather than a second code path.
    /// </summary>
    public Action? StopRequested { get; set; }

    /// <summary>
    /// Runs the Mesh button's work off the UI thread, with a progress row and a Cancel. Set by the
    /// host; when it is null the command falls back to meshing synchronously, which is what every
    /// headless caller and test does.
    ///
    /// <para><b>Why Mesh gets the same treatment as Simulate</b> (owner, 2026-08-09: "I've seen
    /// geometry in commercial MoM take 2 min to mesh or longer — it depends on geometry"). Measured
    /// on this codebase's own single-polygon line fixture, meshing is 0.1-0.4 ms — but that fixture
    /// is one polygon, and the mesher's dominant term is layers x grid rows x POLYGONS in the span
    /// scan. R17's ceiling bounds the cell count, not the polygon count, so real artwork is exactly
    /// the case the measurement does not cover.</para>
    /// </summary>
    public Func<EmSetupEditorViewModel, Task>? MeshRequested { get; set; }

    /// <summary>Cancels the mesh in flight. Set and cleared by the host alongside
    /// <see cref="IsMeshing"/>.</summary>
    public Action? CancelMeshRequested { get; set; }

    /// <summary>True while a mesh is in flight. Drives the toolbar's Mesh/Cancel swap.</summary>
    [ObservableProperty] private bool _isMeshing;

    partial void OnIsMeshingChanged(bool value)
    {
        BuildActiveMeshCommand.NotifyCanExecuteChanged();
        CancelMeshCommand.NotifyCanExecuteChanged();
        SimulateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowMeshButton));
    }

    /// <summary>True while either long operation is in flight — the one gate that stops a Mesh and a
    /// Simulate overlapping, which would have them both meshing the same problem at once.</summary>
    public bool IsBusy => IsRunning || IsMeshing;

    /// <summary>
    /// True from the moment a stop is asked for until the operation actually ends.
    ///
    /// <para><b>It has to be a state rather than an instant</b>: cancellation lands at a work
    /// boundary — a frequency point, a grid row — so a full-wave run can keep going for tens of
    /// seconds after Cancel. A button that still reads "Cancel" through all of that reads as a button
    /// whose press was missed, which is exactly what makes a user press it again. Set by the host
    /// (the run owns the token, this view model deliberately owns no
    /// <c>CancellationTokenSource</c>), and cleared with <see cref="IsRunning"/>/<see cref="IsMeshing"/>.</para>
    ///
    /// <para>ONE flag for both operations, because <see cref="IsBusy"/> already guarantees a mesh and a
    /// simulate can never overlap.</para>
    /// </summary>
    [ObservableProperty] private bool _isCancelling;

    partial void OnIsCancellingChanged(bool value)
    {
        CancelMeshCommand.NotifyCanExecuteChanged();
        CancelSimulateCommand.NotifyCanExecuteChanged();
        StopSimulateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CancelButtonText));
        OnPropertyChanged(nameof(StopButtonText));
    }

    /// <summary>
    /// True from the moment a STOP is asked for until the run actually ends — the same
    /// state-not-instant argument <see cref="IsCancelling"/> makes, for the other kind of halt.
    ///
    /// <para>Separate from <see cref="IsCancelling"/> because the two are different promises and the
    /// button has to say which one was made: a stop KEEPS what has been solved, a cancel throws it
    /// away. "Cancelling…" over a run that is about to publish its points would be the wrong
    /// sentence.</para>
    /// </summary>
    [ObservableProperty] private bool _isStopping;

    partial void OnIsStoppingChanged(bool value)
    {
        StopSimulateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StopButtonText));
    }

    /// <summary>What the MESH Cancel says. Meshing has no stop — there is no partial mesh worth
    /// keeping — so this one is unchanged.</summary>
    public string CancelButtonText => IsCancelling ? "Cancelling…" : "Cancel";

    /// <summary>
    /// What the running SIMULATE button says. <b>Stop, not Cancel</b> (owner request, 2026-09-11):
    /// the button offered while a sweep is running is the one a user presses because they have seen
    /// enough, and finishing now with the solved points kept is what they mean by it. Cancel is
    /// still reachable — it is the button's context menu — because "this should not have been
    /// started" is a real second case, just the rarer one.
    ///
    /// <para>An escalation reads correctly: a cancel asked for after a stop says "Cancelling…",
    /// because the stronger request is the one that will happen.</para>
    /// </summary>
    public string StopButtonText => IsCancelling ? "Cancelling…" : IsStopping ? "Stopping…" : StopIsCancel ? "Cancel" : "Stop";

    /// <summary>
    /// brief-em3d-21 R-em3d21-6b — true while the run in flight is a 3D one. Palace cannot finish
    /// early and keep what it has, and neither can the rest of the 3D path, so its running button is
    /// labelled <b>Cancel</b> and does what Cancel does: the panel never shows a Stop that behaves like
    /// Cancel. Set by the host alongside <see cref="IsRunning"/>.
    /// </summary>
    [ObservableProperty] private bool _stopIsCancel;

    partial void OnStopIsCancelChanged(bool value)
    {
        OnPropertyChanged(nameof(StopButtonText));
        OnPropertyChanged(nameof(StopButtonTip));
    }

    /// <summary>The running button's tooltip, which says which of the two halts it is.</summary>
    public string StopButtonTip => StopIsCancel
        ? "Cancel the 3D run: stop the solver now and write nothing. A 3D solver cannot finish early and keep what it has."
        : "Finish the EM run now and KEEP the points already solved. It stops at the next work boundary. Right-click to cancel instead, which throws the run away.";

    [RelayCommand(CanExecute = nameof(CanCancelMesh))]
    public void CancelMesh() => CancelMeshRequested?.Invoke();

    private bool CanCancelMesh() => IsMeshing && !IsCancelling;

    /// <summary>True while an EM run is in flight. Drives the toolbar's Simulate/Cancel swap and
    /// gates both commands, so the two can never both be available.</summary>
    [ObservableProperty] private bool _isRunning;

    partial void OnIsRunningChanged(bool value)
    {
        SimulateCommand.NotifyCanExecuteChanged();
        CancelSimulateCommand.NotifyCanExecuteChanged();
        StopSimulateCommand.NotifyCanExecuteChanged();
        BuildActiveMeshCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsBusy));
    }

    /// <summary>Raised when the extraction/mesh state changed — the layout canvas's cue to
    /// re-render (or drop) the mesh overlay (R-em-17).</summary>
    public event Action? AnalysisRefreshed;

    // ── Resolved state, recomputed on every settings change ────────────────────────────────────

    [ObservableProperty] private EmCrossSectionReadback? _readback;
    [ObservableProperty] private string? _extractionRefusal;
    [ObservableProperty] private string? _kernelRefusal;
    [ObservableProperty] private ObservableCollection<string> _notes = [];

    /// <summary>
    /// <b>EM-SEV R-emsev-1, one surface earlier than the Messages panel — the findings that say
    /// the answer will not be what was drawn, kept OUT of the note list.</b>
    ///
    /// <para>The run already ranks: <c>EmRunService</c> splits the kernel's findings by class and
    /// <c>WorkspaceViewModel</c> posts errors, then warnings, then notes. This panel did not. It
    /// joined every sentence into one block, so the three that said a user's MIM capacitor was not
    /// in the solve read as three paragraphs of eighteen, in the dialog that is open while the tick
    /// box that fixes them is on screen. Reported 2026-09-16 after it cost two runs in two days.
    /// </para>
    ///
    /// <para><b>A second block, not a per-note list.</b> The owner's 2026-09-09 instruction stands
    /// — one selectable block per list, so a single drag copies the lot — and two blocks keep it
    /// while separating the classes. The cross-section extractor's notes carry no class and its
    /// list is always empty here, which is correct: it has nothing to rank.</para>
    /// </summary>
    [ObservableProperty] private ObservableCollection<string> _warnings = [];

    /// <inheritdoc cref="Warnings"/>
    [ObservableProperty] private ObservableCollection<string> _planarMeshWarnings = [];

    /// <summary>Gates the notes list, so nothing is left standing over an empty one — the failure a
    /// bare "Cross-section" heading over a null readback already produced once (owner report,
    /// 2026-08-11).</summary>
    public bool HasNotes => Notes.Count > 0;

    /// <summary>Gates the whole Notes group: a circuitRF-kernel setup with a readback or notes to
    /// show. Its analysis-type picker moved beside the solver (2026-09-25), so without the content
    /// half of this gate the group heading would stand over an empty box.</summary>
    public bool ShowNotesGroup => ShowCircuitRfSolverControls && (Readback is not null || HasNotes);

    /// <summary>Gates the warning block, which takes no height when there is nothing to rank.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <inheritdoc cref="HasWarnings"/>
    public bool HasPlanarMeshWarnings => PlanarMeshWarnings.Count > 0;

    /// <inheritdoc cref="NotesText"/>
    public string WarningsText => string.Join("\n\n", Warnings);

    /// <inheritdoc cref="NotesText"/>
    public string PlanarMeshWarningsText => string.Join("\n\n", PlanarMeshWarnings);

    partial void OnNotesChanged(ObservableCollection<string> value)
    {
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(ShowNotesGroup));
        OnPropertyChanged(nameof(NotesText));
    }

    partial void OnReadbackChanged(EmCrossSectionReadback? value) => OnPropertyChanged(nameof(ShowNotesGroup));

    partial void OnWarningsChanged(ObservableCollection<string> value)
    {
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningsText));
    }

    partial void OnPlanarMeshWarningsChanged(ObservableCollection<string> value)
    {
        OnPropertyChanged(nameof(HasPlanarMeshWarnings));
        OnPropertyChanged(nameof(PlanarMeshWarningsText));
    }

    // ── ONE selectable block per notes list, not one per note ──────────────────────────────────
    //
    // Owner instruction, 2026-09-09: an ItemsControl of SelectableTextBlocks selects ONE LINE AT A
    // TIME, so copying a mesh report out of the panel — to put in a mail, a ticket, or a message to
    // whoever wrote the mesher — means selecting and copying every line separately. These join the
    // notes into a single string so one drag takes the lot. The lists stay as they are: they are
    // what the tests read, and what a future per-note severity would hang off.
    //
    // A BLANK LINE between notes, not one newline. Each note is its own sentence or two and they run
    // together otherwise; the panel is narrow enough that every note wraps.
    public string NotesText => string.Join("\n\n", Notes);

    /// <inheritdoc cref="NotesText"/>
    public string MeshNotesText => string.Join("\n\n", MeshNotes);

    /// <inheritdoc cref="NotesText"/>
    public string PlanarMeshNotesText => string.Join("\n\n", PlanarMeshNotes);

    /// <summary>Gates the planar notes block, so an empty one takes no height at all.</summary>
    public bool HasPlanarMeshNotes => PlanarMeshNotes.Count > 0;

    /// <summary>As <see cref="HasPlanarMeshNotes"/>, for the cross-section mesh's own notes.</summary>
    public bool HasMeshNotes => MeshNotes.Count > 0;

    partial void OnMeshNotesChanged(ObservableCollection<string> value)
    {
        OnPropertyChanged(nameof(MeshNotesText));
        OnPropertyChanged(nameof(HasMeshNotes));
    }

    partial void OnPlanarMeshNotesChanged(ObservableCollection<string> value)
    {
        OnPropertyChanged(nameof(PlanarMeshNotesText));
        OnPropertyChanged(nameof(HasPlanarMeshNotes));
    }
    [ObservableProperty] private ObservableCollection<EmStackupRow> _stackupRows = [];
    [ObservableProperty] private string _layoutStatus = "";

    /// <summary>
    /// The absolute <c>.clay</c> the reference resolved to on the last refresh, or null when it
    /// resolved to nothing. <b>Set from the resolution itself</b> rather than re-derived from
    /// <see cref="EmSetup.LayoutRef"/>: the reference rule is a walk-up with an absolute-path case,
    /// and a second reading of it here could name a different file from the one being analysed.
    /// </summary>
    [ObservableProperty] private string? _resolvedLayoutPath;

    partial void OnResolvedLayoutPathChanged(string? value)
    {
        OnPropertyChanged(nameof(CanOpenLayout));
        DrawSolveRegionCommand.NotifyCanExecuteChanged();
        NewThreeDViewFromLayoutCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Whether there is a layout to show — what the Layout row's context menu is gated on.</summary>
    public bool CanOpenLayout => ResolvedLayoutPath is { Length: > 0 };

    /// <summary>Layout row ▸ Open… — show the <c>.clay</c> this setup analyses.</summary>
    [RelayCommand]
    private void OpenLayout()
    {
        if (ResolvedLayoutPath is { Length: > 0 } p) OpenLayoutRequested?.Invoke(p, false);
    }

    /// <summary>Layout row ▸ Open in New Window… — the same layout, in a window of its own.</summary>
    [RelayCommand]
    private void OpenLayoutInNewWindow()
    {
        if (ResolvedLayoutPath is { Length: > 0 } p) OpenLayoutRequested?.Invoke(p, true);
    }

    // ── Solve region (round-7 designer feedback, 2026-09-24) ───────────────────────────────────

    /// <summary>Asks the host to open this setup's layout and arm a drag on it whose rectangle comes
    /// back through <see cref="SetSolveRegion"/>. The host owns the canvas; this file is
    /// framework-free and draws nothing.</summary>
    public Action? DrawSolveRegionRequested { get; set; }

    /// <summary>True when the setup solves only part of its layout.</summary>
    public bool HasSolveRegion => Working.SolveRegion is not null;

    /// <summary>What the Solve region row says: the box, or that the whole layout is solved.</summary>
    public string SolveRegionText => Working.SolveRegion?.Describe() ?? "Whole layout";

    /// <summary>
    /// Sets (or, with null, clears) the region — one undo entry, then a refresh, so the panel's notes
    /// report what the region kept and the layout's outline follows at once.
    /// </summary>
    public void SetSolveRegion(EmSolveRegion? region)
    {
        if (Equals(region, Working.SolveRegion)) return;
        var before = SnapshotJson();
        Working.SolveRegion = region;
        CommitEdit(before, region is null ? "Clear EM solve region" : "Set EM solve region");
        RaiseSolveRegion();
        Refresh();
    }

    /// <summary>Solve region ▸ Draw on layout… — the user drags the box on the canvas.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenLayout))]
    private void DrawSolveRegion() => DrawSolveRegionRequested?.Invoke();

    /// <summary>Solve region ▸ Clear — back to solving the whole layout.</summary>
    [RelayCommand]
    private void ClearSolveRegion() => SetSolveRegion(null);

    private void RaiseSolveRegion()
    {
        OnPropertyChanged(nameof(HasSolveRegion));
        OnPropertyChanged(nameof(SolveRegionText));
    }
    [ObservableProperty] private string _technologyName = "";

    /// <summary>The mesh, when the Mesh button has been pressed and nothing has invalidated it
    /// since. R-em-17: an edited layout CLEARS this; it never keeps showing a stale mesh.</summary>
    [ObservableProperty] private EmMeshReport? _meshReport;

    [ObservableProperty] private ObservableCollection<string> _meshNotes = [];

    // ── L8b: the PLANAR mesh, alongside the cross-section one rather than instead of it ────────
    //
    // D7 — the .cem says which analysis it is and there is no automatic kernel selection here; the
    // registry that would make one is L8e's. So this VM carries BOTH meshes, the button that builds
    // each is separate, and which overlay the canvas shows follows from which report is non-null.

    /// <summary>The surface mesh, when Mesh has been pressed on a planar setup. R-em-17 applies:
    /// an edited layout clears it.</summary>
    [ObservableProperty] private PlanarMeshReport? _planarMeshReport;

    [ObservableProperty] private ObservableCollection<string> _planarMeshNotes = [];

    /// <summary>The planar extractor's own refusal, when it has one. Separate from
    /// <see cref="ExtractionRefusal"/> because the two extractors refuse for different reasons and
    /// merging them would put one's wording on the other's path.</summary>
    [ObservableProperty] private string? _planarExtractionRefusal;

    /// <summary>R-msh-7 — the R17 verdict, surfaced so the panel can disable Simulate with the
    /// engine's own words rather than re-deriving the budget rule.</summary>
    public string? PlanarBudgetRefusal => PlanarMeshReport?.Refusal;

    // ── Output file (owner request, 2026-08-09) ────────────────────────────────────────────────

    /// <summary>
    /// Staged text for <see cref="EmSetupModel.SnpOutputPathOverride"/> — the result's name, which decides every file a run writes.
    /// Committed on LostFocus/Enter like every other typed field in this panel, so a half-typed path
    /// never reaches the model.
    ///
    /// <para><b>Blank means the default</b>, which is shown as the box's placeholder rather than
    /// pre-filled: pre-filling would turn "follow the layout's name" into a frozen literal the moment
    /// anyone renamed anything, which is the same trap <c>TechRef = null</c> avoids by meaning
    /// "the workspace default" rather than a copied path.</para>
    /// </summary>
    [ObservableProperty] private string _snpOutputPathText = "";

    /// <summary>brief-cosim-pattern-1 R-cp1-8 — the bare name a blank box resolves to, by the rule the run reads: the setup's name
    /// and, in 3D, the solver's token. Shown as the placeholder.</summary>
    public string SnpOutputPlaceholder => EmResultNames.BlankStem(Working);

    /// <summary>Commits the staged path. Same value is a no-op, so tabbing through pushes no undo
    /// entry.</summary>
    public void CommitSnpOutputPath()
    {
        // A suffix is the run's to add, so a typed or browsed .sNp, .npy or .cemr is removed here too and the box shows the name.
        string v = EmResultNames.Clean((SnpOutputPathText ?? "").Trim());
        SnpOutputPathText = v;
        if (v == Working.SnpOutputPathOverride) return;

        var before = SnapshotJson();
        Working.SnpOutputPathOverride = v;
        CommitEdit(before, "Set output name");
        SnpOutputPathText = Working.SnpOutputPathOverride;
    }

    /// <summary>Discards the staged text — Escape's half of the contract.</summary>
    public void RevertSnpOutputPath() => SnpOutputPathText = Working.SnpOutputPathOverride;

    /// <summary>Where this workspace writes results, supplied by the host (this file is
    /// framework-free and has no workspace of its own). Null when no workspace is open.</summary>
    public Func<string?>? ResultsRootProvider { get; set; }

    /// <summary>
    /// Turns a browsed absolute path into the form the setup stores: RELATIVE to the results folder
    /// when it sits inside it, absolute otherwise.
    ///
    /// <para>Same rule <c>EmRunService.ResolveSnpBasePath</c> already reads it by, and the same
    /// reasoning <c>WorkspaceRefs</c> applies to data sources: a path inside the workspace must
    /// survive that workspace being moved, and one outside it cannot be made portable by any
    /// encoding — so it is stored plainly rather than as a <c>../../..</c> chain that breaks on the
    /// first move.</para>
    /// </summary>
    public string MakeOutputPathRef(string absolutePath)
    {
        if (ResultsRootProvider?.Invoke() is not { Length: > 0 } root) return absolutePath;
        try
        {
            string rel = Path.GetRelativePath(root, absolutePath);
            return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)
                ? absolutePath
                : rel.Replace(Path.DirectorySeparatorChar, '/');
        }
        catch { return absolutePath; }
    }

    /// <summary>The mesh row's own outcome, appended to the end of the row it already owns — so the
    /// finished line still says WHAT was meshed rather than collapsing to a bare "done".
    ///
    /// <para><b>A REFUSED report carries its refusal, and it used to be silently swallowed</b> (user
    /// report, 2026-09-18). <c>SurfaceMesher</c>'s pre-build guard — the one that fires when the
    /// grid would be millions of cells before a single one is tested against metal — returns a
    /// report with <c>CellCount</c> and <c>UnknownCount</c> at ZERO and the reason in
    /// <c>Refusal</c>. Reading the counters first turned that into "0 unknown(s) over 0 cell(s)",
    /// which reads like a mesh that ran and found nothing rather than a mesh that was refused, and
    /// it went out at <c>MessageLevel.Success</c>. See <see cref="MeshWasRefused"/>, which the
    /// Messages row reads to pick its level.</para></summary>
    public string MeshOutcomeText()
    {
        if (PlanarMeshReport is { } pr)
            return pr.Refusal ?? $"{pr.UnknownCount:N0} unknown(s) over {pr.CellCount:N0} cell(s)";
        if (MeshReport is { } mr)
            return $"{mr.UnknownCount:N0} unknown(s)";
        return PlanarExtractionRefusal ?? ExtractionRefusal ?? "nothing to mesh";
    }

    /// <summary>Whether <see cref="MeshOutcomeText"/> is a refusal rather than a mesh — so the
    /// Messages row that prints it can say so at the right level instead of reporting every outcome
    /// as a success.</summary>
    public bool MeshWasRefused =>
        PlanarMeshReport is { } pr ? pr.Refusal is not null
        : MeshReport is null;

    /// <summary>R-msh-8's numbers, in the engine's own units, formatted once. The panel prints this;
    /// it computes nothing.
    ///
    /// <para><b>The λ_g ratio is of the cell that was BUILT, not of the cap</b> (owner report,
    /// 2026-09-09). It used to divide λ_g by <c>MaxCellSizeM</c> — the λ_g/N cap — so the parenthetical
    /// read "λ_g/5" whatever the mesh actually was, beside a max cell it did not describe. On the
    /// reported connector cutout the largest cell is 185 µm and the cap is 2.86 mm: the line claimed
    /// λ_g/5 for a mesh that is λ_g/77. Where the cap binds the two agree by construction and this
    /// changes nothing; where it does not, this is the number that moves when the mesh moves — which is
    /// the whole reason a user reads it.</para></summary>
    public string PlanarMeshSummary => PlanarMeshReport is not { } r
        ? ""
        : $"{r.UnknownCount:N0} unknowns · {r.CellCount:N0} cells · " +
          $"max cell {r.MaxCellEdgeM * 1e6:G4} µm (λ_g/{(r.MaxCellEdgeM > 0 ? r.GuidedWavelengthM / r.MaxCellEdgeM : 0):G3} " +
          $"at {r.FrequencyHz / 1e9:G4} GHz) · " +
          $"{r.CellsAcrossNarrowestConductor} across the narrowest conductor ({r.NarrowestConductorWidthM * 1e6:G4} µm) · " +
          (r.LocalGrid ? $"{r.RefinementSteps:N0} refinement steps · " : "") +
          (r.BandElements > 0 ? $"{r.BandElements:N0} band elements · " : "") +
          (r.WallVias > 0 ? $"{r.WallVias:N0} wall vias · " : "") +
          (r.PostVerticalsDropped > 0 ? $"{r.PostVerticalsKept:N0} of {r.PostVerticalsKept + r.PostVerticalsDropped:N0} post verticals · " : "") +
          r.Verdict;

    /// <summary>The planar problem, when the planar extractor last succeeded.</summary>
    public PlanarProblem? PlanarProblem { get; private set; }

    // ── L8e: the registry's choice, surfaced live (R-res-1, R-em-13) ───────────────────────────

    /// <summary>Which kernel the registry chose for the CURRENT geometry and setting — never
    /// <see cref="EmAnalysisKind.Auto"/>, which is a request rather than an outcome.</summary>
    [ObservableProperty] private EmAnalysisKind _selectedKernel = EmAnalysisKind.CrossSection;

    partial void OnSelectedKernelChanged(EmAnalysisKind value)
    {
        OnPropertyChanged(nameof(PortsHelpText));
        // ShowPortList and ShowNearFarPortZ0 both read SelectedKernel, and a setup that switches
        // kernels without its port COUNT changing would otherwise leave the wrong one of the two
        // port controls on screen — RebuildPortRows is the only other place they are published.
        OnPropertyChanged(nameof(ShowPortList));
        OnPropertyChanged(nameof(ShowNearFarPortZ0));
        RaiseSolverKindVisibility();
    }

    [ObservableProperty] private string _selectedKernelName = "";

    /// <summary>R-res-1 — the reason, in the registry's own words, shown as you type rather than
    /// only in the run's notes. A user who gets the slow kernel must be able to see why in one
    /// line.</summary>
    [ObservableProperty] private string _kernelChoiceReason = "";

    /// <summary>D3/R-res-5 — the port extractor's refusal, live. Separate from the two extractor
    /// refusals because a perfectly extractable layout can still have an ambiguous port label, and
    /// merging them would put one's wording on the other's path.</summary>
    [ObservableProperty] private string? _portRefusal;

    /// <summary>L9d/D5 — one row per signal conductor entry; checked rows are the analysis levels.
    /// None checked means "infer", which is every level that carries artwork.</summary>
    [ObservableProperty] private ObservableCollection<EmAnalysisLevelRow> _analysisLevelRows = [];

    /// <summary>One row per conductor level that can be solved with both faces and its side walls (<c>EmSetup.ThickMetalLayers</c>).</summary>
    [ObservableProperty] private ObservableCollection<EmAnalysisLevelRow> _thickMetalRows = [];

    /// <summary>EM-SEV R-emsev-6 — null when nothing drawn is being left out, otherwise the one
    /// sentence naming what is. Shown under the analysis-level list; see
    /// <see cref="UpdateExcludedArtworkNote"/>.</summary>
    [ObservableProperty] private string? _excludedArtworkNote;

    /// <summary>
    /// <b>Whether the Analysis-levels expander is open. Two-way, and this side opens it.</b>
    ///
    /// <para>R-emsev-6 put one sentence under the level list so the user would see it "while the
    /// tick boxes that fix it are on screen". They were not on screen: the expander ships
    /// collapsed, an Expander does not realise its content until it is opened, and the header —
    /// <see cref="AnalysisLevelsSummary"/> — reads "Analysis levels — 2 of 3 included", which is
    /// true and says nothing about which one is missing or what it costs. So the line that names
    /// the excluded level rendered nowhere, and the whole requirement was satisfied in the source
    /// and not in the window. User-reported 2026-09-16, twice in two days, both times a MIM
    /// capacitor silently absent from the answer.</para>
    ///
    /// <para><b>It is only ever set TRUE from here.</b> Collapsing is the user's, and it stays
    /// collapsed once they collapse it — re-opening on every refresh would fight a deliberate
    /// gesture, and a panel that will not stay shut is worse than one that never opened. The note
    /// itself does not go away, and neither does the warning the run posts.</para>
    /// </summary>
    [ObservableProperty] private bool _analysisLevelsExpanded;

    /// <summary>The ports the layout's own <c>IsPort</c> labels resolved to, for the panel's port
    /// list and for the R18 readback. Empty for a cross-section setup, whose two ports ARE the two
    /// ends of the extracted line by construction.</summary>
    public IReadOnlyList<PlanarPort> PlanarPorts { get; private set; } = [];

    /// <summary>The user-facing choices for the analysis-kind selector, in the order they are
    /// offered: Auto first, because D2's rule is conservative and correct for the overwhelming
    /// majority of setups.</summary>
    public static IReadOnlyList<EmAnalysisKind> AnalysisKindChoices { get; } =
        [EmAnalysisKind.Auto, EmAnalysisKind.CrossSection, EmAnalysisKind.Planar];

    [ObservableProperty] private EmAnalysisKind _analysisKind = EmAnalysisKind.CrossSection;

    /// <summary>
    /// One line saying what the SELECTED analysis is for, in the user's terms rather than ours
    /// (owner request, 2026-08-09). It answers the question the dropdown alone cannot — "why would
    /// I ever pick the other one?" — which for the cross-section analysis has a concrete answer:
    /// it is exact for a uniform line and roughly a thousand times faster, which on a 101-point
    /// sweep is the difference between under a second and over an hour.
    /// </summary>
    public string AnalysisKindDescription => AnalysisKind switch
    {
        EmAnalysisKind.Auto =>
            "Picks the analysis from the geometry, preferring the faster one whenever it applies, " +
            "and always says which it picked and why.",
        EmAnalysisKind.CrossSection =>
            "For a straight, constant-width line: solves its cross-section for Z₀, ε_eff, " +
            "loss and delay. Exact for that geometry and effectively instant, because the answer " +
            "does not change with frequency.",
        EmAnalysisKind.Planar =>
            "For arbitrary artwork: bends, stubs, gaps, coupled structures and multi-level metal " +
            "with vias. It sees discontinuities, coupling and radiation — and costs a full " +
            "solve at every frequency.",
        _ => "",
    };

    public bool IsPlanarAnalysis => SelectedKernel == EmAnalysisKind.Planar;

    /// <summary>Latest successfully-extracted problem — the one thing Mesh and Simulate both
    /// consume, so they can never disagree about what is being solved.</summary>
    public EmProblem? Problem { get; private set; }

    /// <summary>
    /// The one sentence the panel shows for why Simulate is off — the FIRST of the refusals that
    /// apply, so their order decides which one a user with two problems ever reads.
    ///
    /// <para><b><see cref="PortRefusal"/> comes before <see cref="KernelRefusal"/>, and that is the
    /// order, not an accident</b> (user report, 2026-09-18). A board with no port labels at all was
    /// shown the kernel's via electrical-length paragraph — a correct, dense statement about a
    /// physics limit — and nothing whatever about the ports it did not have, so the reader went
    /// looking for a stackup mistake. A port refusal is about something the user did or did not
    /// draw; the kernel's verdict is a limit on solving a structure there is no reason to solve
    /// yet. <c>EmRunService.RunPlanar</c> and <c>Preview</c> order the two the same way.</para>
    /// </summary>
    public string? BlockingReason =>
        // brief-em3d-7 — a 3D setup is not refused by the planar extractors it does not use; its run
        // reports its own refusals (the solver checks, the 3D problem, the mesh's entity check). A comparison the panel can
        // tell will not run says so on Simulate's tooltip only (SimulateTip), never in this banner (brief-emi-6: tooltips only).
        Is3DSetup ? null
        : SelectedKernel == EmAnalysisKind.Planar
            ? PlanarExtractionRefusal ?? PortRefusal ?? KernelRefusal ?? PlanarBudgetRefusal
            : InternalPortOnTheWrongKernel ?? ExtractionRefusal ?? KernelRefusal;

    /// <summary>
    /// R-em-13, applied to the one refusal a user would otherwise meet only after pressing Simulate:
    /// an internal delta-gap port on a setup that resolved to the uniform-line kernel.
    ///
    /// <para>The run refuses it (<see cref="EmRunService.InternalPortNeedsFullWave"/>, whose wording
    /// this shares rather than paraphrases). Showing it live matters more here than for most, because
    /// the user did not choose that kernel — <c>Auto</c> did, on the grounds that the geometry
    /// reduces to a uniform cross-section, which a line with a gap on it does. Nothing on screen
    /// would otherwise connect "I set port 3 to Internal delta gap" to "the answer has two ports".
    /// The same applies to an internal port, whose via the cross-section kernel does not model either.</para>
    /// </summary>
    public string? InternalPortOnTheWrongKernel =>
        SelectedKernel == EmAnalysisKind.CrossSection && _layoutHasNonEdgePort
            ? EmRunService.InternalPortNeedsFullWave(SelectedKernelName is { Length: > 0 } n
                                                        ? n : "uniform-line (quasi-static) kernel")
            : null;

    /// <summary>Simulate's tooltip: why it is off — the banner's reason, or (brief-emi-6) a comparison with fewer than two
    /// solvers that can run here, which has no banner. brief-em3d-145 — or what the chosen host does not have for this setup;
    /// Simulate stays on then, because the run's own refusal says where it looked and what to do.</summary>
    public string? SimulateTip => BlockingReason ?? CompareBlockingReason ??
        (EmRunHost.Is3DEm(Working) ? CircuitRF.Design.Em3d.Em3dSolvers.Of(Working.Solver3D).Select(Em3dSolverInstallState.MissingOnHost).FirstOrDefault(w => w is not null) : null);

    public bool CanRun =>
        !IsBusy &&
        (Is3DSetup ? CompareBlockingReason is null :
         (SelectedKernel == EmAnalysisKind.Planar
            ? PlanarProblem is not null && BlockingReason is null
            : Problem is not null && BlockingReason is null));

    // ── Frequency (R-em-11: reuse FrequencySpecViewModel, never a second frequency editor) ─────

    public ViewModels.FrequencySpecViewModel Frequency { get; private set; }

    /// <summary>GitHub discussion 26 — the frequency plan, one row per segment, <see cref="Frequency"/> first. Every
    /// row is the same <c>FrequencySpecViewModel</c> R-em-11 asks for, offered the Single mode a plan's single points
    /// need; the run takes the union of them all (<see cref="EmSetup.ExpandFrequencies"/>).</summary>
    public ObservableCollection<ViewModels.FrequencySpecViewModel> FrequencySegments { get; } = [];

    /// <summary>Adds a segment, as a single point at the plan's first frequency — the commonest addition is one
    /// frequency of interest, and a single point is one click from a sweep.</summary>
    [RelayCommand]
    private void AddFrequencySegment()
    {
        var first = Working.Frequency;
        AddFrequencyRow(new FrequencySpec(first.StartExpr, first.StartExpr, 1, SweepKind.Linear, first.StartUnit, first.StartUnit));
        CommitFrequency();
    }

    // ── Port Z0, as staged text so a complex value can be typed ────────────────────────────────

    [ObservableProperty] private string _port1Z0Text = "50";
    [ObservableProperty] private string _port2Z0Text = "50";
    [ObservableProperty] private string? _port1Z0Error;
    [ObservableProperty] private string? _port2Z0Error;

    /// <summary>
    /// R-cpl-6 — the per-port list, one row per extracted port in D3 order. Rebuilt from the
    /// extraction on every <see cref="Refresh"/>, because the port COUNT is a property of the
    /// geometry (2N for N conductors), not something the user types.
    ///
    /// <para><b>Shown only when there are more than two ports.</b> A single line's two ports are
    /// fully described by the near/far pair above, and putting a two-row list beside those same two
    /// fields would be two controls for one value. The list is what a coupled pair needs.</para>
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<EmPortZ0Row> PortRows { get; } = [];

    /// <summary>True once the cross-section resolves to more than a single line's two ports.</summary>
    public bool ShowPortList => PortRows.Count > 2 || SelectedKernel == EmAnalysisKind.Planar;

    /// <summary>
    /// <b>The fixed "Port 1 Z₀ / Port 2 Z₀" pair, shown only when the per-port list is NOT.</b>
    ///
    /// <para>Owner report, 2026-08-25: "I don't see a Port 3 Z₀ option in the .cem editor." The panel
    /// was drawing BOTH — a grid captioned <i>Port 1</i> and <i>Port 2</i>, and beneath it a list
    /// with a row for every port including those same two. A user reads the captioned pair as the
    /// port list, finds it stops at two, and has no reason to read the unlabelled rows below it as
    /// the same thing continued. Worse, the two really are one value: a row shows
    /// <see cref="EmSetup.ResolvePortZ0"/>, which falls back to exactly this pair until the row is
    /// overridden, so editing the caption changed the row and editing the row then shadowed the
    /// caption.</para>
    ///
    /// <para><see cref="ShowPortList"/>'s own note already said this pair and the list must never
    /// appear together — "putting a two-row list beside those same two fields would be two controls
    /// for one value". That held while the list was cross-section-only and needed three ports to
    /// appear; the planar kernel shows the list unconditionally, and the rule was never extended to
    /// match.</para>
    /// </summary>
    public bool ShowNearFarPortZ0 => !ShowPortList;

    /// <summary>
    /// The Ports group's own explanation, shown as the header's tooltip rather than as two paragraphs
    /// in the panel (owner request, 2026-08-11). It follows the CHOSEN kernel because the two
    /// analyses answer "where is the port?" completely differently — one has no meshed port at all.
    ///
    /// <para>The de-embedding reference plane's position is deliberately NOT restated here: it is a
    /// property of the method rather than a setting, so it belongs in the documentation, and every
    /// resolved port already carries its own note.</para>
    /// </summary>
    public string PortsHelpText => SelectedKernel == EmAnalysisKind.Planar
        ? "Each port is a port LABEL in the layout — place them with the layout editor's Port tool. " +
          "Which end of a conductor a label names is inferred from the geometry and reported in the " +
          "notes; an ambiguous one is refused rather than guessed.\n\n" +
          "The list below sets each port's reference impedance individually. Ports may sit on " +
          "different conductors — that is what a coupled or multi-port structure is."
        : "The uniform-line analysis has no meshed port, so the ports ARE the ends of the extracted " +
          "conductors by construction — there is nothing to place, and de-embedding is a no-op.\n\n" +
          "Port 2k−1 is conductor k's near end and port 2k its far end, so two conductors give four " +
          "ports. The list below sets each one's reference impedance individually.";

    /// <summary>
    /// The Analysis-levels expander's header — it answers the question the collapsed list would, so
    /// the list itself only has to be opened when a level is actually being changed.
    /// </summary>
    public string AnalysisLevelsSummary
    {
        get
        {
            int total = AnalysisLevelRows.Count;
            int on    = AnalysisLevelRows.Count(r => r.IsIncluded);
            return on == 0
                ? $"Analysis levels — every level with artwork ({total} available)"
                : $"Analysis levels — {on} of {total} included";
        }
    }

    // ── Mesh settings, staged as text (all six — R-em-11) ──────────────────────────────────────

    [ObservableProperty] private string _minCellsAcrossWidthText = "";
    [ObservableProperty] private string _edgeCellsText           = "";
    [ObservableProperty] private string _edgeFractionText        = "";
    [ObservableProperty] private string _edgeGrowthText          = "";
    [ObservableProperty] private string _truncationHeightsText   = "";
    [ObservableProperty] private string _truncationTailCellsText = "";

    /// <summary>
    /// Bug report, 2026-08-14: "EM setup has a couple of text boxes that are not validated properly."
    /// These six shared one silent failure mode the Port Z0 fields above never had: an unparseable or
    /// out-of-range value fell through <see cref="CommitMeshField"/>'s switch to the unchanged-model
    /// arm, which called <see cref="RefreshMeshText"/> and silently overwrote whatever the user had
    /// just typed back to the last-committed value — no message, no red text, nothing. Mirrors
    /// <see cref="Port1Z0Error"/>'s own contract: set on an invalid commit (and the bad text is left
    /// in place rather than reverted, so there is something to fix), cleared on the next valid one.
    /// </summary>
    [ObservableProperty] private string? _meshFieldError;

    // ── L8b's D3 planar mesh controls — THREE, plus the conformal FOURTH ──────────────────────
    //
    // D3 said "exactly three user controls, and no more"; the conformal-boundary-cells brief adds a
    // fourth on the owner's explicit instruction, and D3's reasoning still stands for everything
    // else. Cells per wavelength and Edge cells change how FINELY the same structure is discretised;
    // Boundary cells changes WHICH STRUCTURE is discretised at all, which is a modelling decision.

    [ObservableProperty] private string _planarCellsPerWavelengthText = "";
    [ObservableProperty] private string _planarEdgeCellsText          = "";
    [ObservableProperty] private bool   _planarEdgeMesh;

    /// <summary>Cells across the narrowest conductor — the transverse pitch, and the one that binds
    /// on geometry-driven artwork. A control since 2026-09-09 on the owner's instruction that mesh
    /// density is the user's responsibility; see
    /// <see cref="PlanarMeshSettings.DefaultMinCellsAcrossConductor"/> for what the mesher warns
    /// about and why it never refuses.</summary>
    [ObservableProperty] private string _planarMinCellsAcrossText     = "";

    /// <summary>
    /// <b>What the current on this metal DOES</b> — the SEVENTH control (as a transmission-line
    /// checkbox) and, since ANT-3, a three-way choice, because the same question has a second
    /// answer.
    ///
    /// <para>Owner report, 2026-09-09, three times: lowering Cells per wavelength or Mesh frequency
    /// did not reduce the cell count. It could not — the pitch is
    /// <c>min(λ_g/CellsPerWavelength, narrowest/CellsAcross)</c> in BOTH axes, so on artwork whose
    /// metal is narrower than a λ cell the geometry term wins everywhere and both wavelength knobs
    /// are inert at every value. On a transmission line the two become ORTHOGONAL — λ along the
    /// current, narrowness across it — and each always moves the mesh in its own direction. Measured
    /// on the owner's own connector cutout: N = 3,521 at cells/λ = 20, 10 and 5 alike at
    /// <c>None</c>; 1,971 / 1,715 / 1,652 at <c>TransmissionLine</c>.</para>
    ///
    /// <para><b>ANT-3 added the sheet</b>, which is the case the transmission-line mesh declines by
    /// construction: a patch has no single current direction and does not want one. λ_g/N in both
    /// axes, the metal's own width only where the metal is genuinely narrow.</para>
    ///
    /// <para><b>It is ONE combo rather than two checkboxes</b>, because the two intents are mutually
    /// exclusive and a pair of flags that can both be true is a state nothing downstream could act
    /// on.</para></summary>
    [ObservableProperty] private PlanarCurrentModel _planarCurrentModel =
        PlanarMeshSettings.DefaultCurrentModel;

    /// <summary>
    /// ANT-2's detail floor — the EIGHTH control. Metal narrower than λ_g ÷ this does not set the
    /// pitch; 0 switches it off.
    ///
    /// <para>Staged as text like the other whole-number fields here, and it does NOT clear Auto: Auto
    /// chooses a resolution, and which drawn geometry is electrically real is not a resolution. It is
    /// the answer to "my imported board wants 704,482 unknowns" — on the patch board this was measured
    /// on, the narrowest metal was 310 µm of connector via land, λ_g/265, nine millimetres from
    /// anything that matters.</para></summary>
    [ObservableProperty] private string _planarDetailFloorText = "";

    // There is no per-setup memory limit: Settings ▸ Solvers is the one memory limit, and the planar run is
    // sized on it (or on physical memory) through PlanarMemoryCheck.WithMachineCeiling.

    /// <summary>
    /// M0's mesh-frequency control, staged as text like every other dimensioned field in this panel.
    /// <b>Blank means "max sweep"</b> — the model stores <c>null</c>, the mesher sizes at the
    /// sweep's own top, and that is exactly the behaviour every existing <c>.cem</c> already has.
    /// </summary>
    [ObservableProperty] private string _planarMeshFrequencyText = "";
    [ObservableProperty] private PlanarBoundaryCells _planarBoundaryCells =
        EmSetup.DefaultPlanarMesh.BoundaryCells;

    /// <summary>PM-3 — "Mesh as Merged Shapes" (<see cref="PlanarMeshSettings.RooftopMerging"/>),
    /// ON by default in the product (<see cref="EmSetup.DefaultPlanarMesh"/>) while the engine's own
    /// default stays off. Committed on toggle like the boundary-cell combo.</summary>
    [ObservableProperty] private bool _meshAsMergedShapes = EmSetup.DefaultPlanarMesh.RooftopMerging;

    /// <summary>PMS-7 — "Stacked regions" (<see cref="PlanarMeshSettings.StackedRegions"/>), ON by default in the
    /// product. Committed on toggle like Merged shapes.</summary>
    [ObservableProperty] private bool _planarStackedRegions = EmSetup.DefaultPlanarMesh.StackedRegions;

    /// <summary>PMS-7 — "Local grid" (<see cref="PlanarMeshSettings.LocalGrid"/>), ON by default in the product.
    /// Committed on toggle like Merged shapes, which it greys while on.</summary>
    [ObservableProperty] private bool _planarLocalGrid = EmSetup.DefaultPlanarMesh.LocalGrid;

    /// <summary>Same contract as <see cref="MeshFieldError"/>, for this group's three staged-text
    /// fields (Cells per wavelength, Edge cells, Mesh frequency) — kept separate because the two
    /// groups are never both visible at once (<c>IsPlanarAnalysis</c> toggles which one shows).</summary>
    [ObservableProperty] private string? _planarMeshFieldError;

    /// <summary>The boundary models the engine offers, for the panel's combo — the engine's list rather than a
    /// hand-written one, so a model the mesher builds cannot silently fail to appear.</summary>
    public static IReadOnlyList<PlanarBoundaryCells> BoundaryCellsChoices { get; } =
        PlanarMeshSettings.OfferedBoundaryCells;

    /// <summary>The three current models, for the panel's combo. Sourced from the enum rather than
    /// hand-listed so a fourth member cannot silently fail to appear — the same rule
    /// <see cref="BoundaryCellsChoices"/> follows.</summary>
    public static IReadOnlyList<PlanarCurrentModel> CurrentModelChoices { get; } =
        Enum.GetValues<PlanarCurrentModel>();

    /// <summary>
    /// The unit the mesh-frequency field is edited in — <b>the sweep's own top-frequency unit</b>,
    /// never a second unit choice of its own. The mesh frequency is only ever read against the
    /// sweep's top, so giving it an independent unit selector would be one more thing to keep in
    /// step for no gain.
    /// </summary>
    public string MeshFrequencyUnit => Frequency.StopUnit;

    /// <summary>Blank means "max sweep", and the placeholder says so rather than leaving the
    /// user to infer it from an empty box.</summary>
    public string MeshFrequencyPlaceholder
    {
        get
        {
            double top = TryMaxFrequency();
            if (!(top > 0)) return "max sweep";
            double mult = ViewModels.FreqUnitHelper.Multiplier(MeshFrequencyUnit);
            return $"max sweep ({(top / mult).ToString("G6", CultureInfo.InvariantCulture)})";
        }
    }

    // ── Signal layer + dispersion ──────────────────────────────────────────────────────────────

    [ObservableProperty] private ObservableCollection<string> _conductorLayerChoices = [];
    [ObservableProperty] private string _signalLayerChoice = InferSignalLayer;

    /// <summary>RP-1: the conductor every port returns through. The first row is "(automatic)",
    /// which writes the empty string and is R-em-4's inferred answer.</summary>
    [ObservableProperty] private ObservableCollection<EmReturnPlaneChoice> _returnPlaneChoices = [];
    [ObservableProperty] private EmReturnPlaneChoice? _returnPlaneChoice;
    [ObservableProperty] private bool   _dispersionCorrection;
    [ObservableProperty] private bool   _adaptiveSampling = true;
    [ObservableProperty] private bool   _resonanceSearch;
    [ObservableProperty] private PlanarFrequencySampler _adaptiveSampler;

    /// <summary>The adaptive sampler's two choices, for the combo under the Adaptive sampling check box.</summary>
    public static IReadOnlyList<PlanarFrequencySampler> AdaptiveSamplerChoices { get; } = Enum.GetValues<PlanarFrequencySampler>();
    [ObservableProperty] private bool   _directVerticalKernel;
    [ObservableProperty] private bool   _acceleratedSolve;
    [ObservableProperty] private bool   _simdFactor;
    [ObservableProperty] private bool   _wallDerivativeTable;
    [ObservableProperty] private bool   _reuseViaWeights;
    [ObservableProperty] private bool   _shareShallowImages;
    [ObservableProperty] private bool   _conductorThicknessCorrection;
    [ObservableProperty] private bool   _autoThickMetal;
    [ObservableProperty] private bool   _robustMeshing;
    [ObservableProperty] private bool   _thinMetalCorrection;
    [ObservableProperty] private bool   _ribbonWires;
    [ObservableProperty] private bool   _groundedEdgePorts = EmSetup.DefaultEdgePortReturn == PlanarEdgePortReturn.Ground;
    [ObservableProperty] private bool   _deembedOutsideCalibrationValidity;
    [ObservableProperty] private bool   _radiationPattern;

    /// <summary>brief-dfr31-4 — <see cref="EmSetup.CreateSnpSchematic"/>.</summary>
    [ObservableProperty] private bool   _createSnpSchematic;

    /// <summary>brief-isc-1 — <see cref="EmSetup.IncludeSchematicComponents"/>: how the cell is made, after a run with
    /// <see cref="CreateSnpSchematic"/> on and by Create now alike.</summary>
    [ObservableProperty] private bool   _includeSchematicComponents;

    /// <summary>The dBm TRP and peak EIRP are referenced to — see
    /// <c>EmSetup.ReferenceInputPowerDbm</c>. Live only while the pattern is on, because it is read
    /// by nothing else.</summary>
    [ObservableProperty] private double _referenceInputPowerDbm;

    /// <summary>brief-dfr34-2 — <see cref="EmSetup.PatternFrequencyGHz"/> as typed, GHz; blank is none. Committed on Enter or
    /// lost focus (<see cref="CommitPatternFrequency"/>), never per keystroke: a commit can re-centre the sweep.</summary>
    [ObservableProperty] private string _patternFrequencyText = "";

    /// <summary>Why the typed pattern frequency was not taken; null when it was.</summary>
    [ObservableProperty] private string? _patternFrequencyError;

    /// <summary><see cref="EmSetup.MeshFrequencyGHz"/> as typed, GHz; blank is the sweep's top. Committed on Enter or lost focus.</summary>
    [ObservableProperty] private string _meshFrequency3DText = "";

    /// <summary>Why the typed mesh frequency was not taken; null when it was.</summary>
    [ObservableProperty] private string? _meshFrequency3DError;

    /// <summary>A driven setup on a solver that meshes for it. openEMS's grid has to carry the sweep's top, and a static or eigenmode
    /// problem has no sweep to size against.</summary>
    public bool ShowMeshFrequency3D => (IsPalaceSetup || IsEmergeSetup) && Problem3DChoice.Value == Em3dProblemType.Driven;

    /// <summary>The box's unit: the stop unit of the segment holding the sweep's top, since segments may differ. A segment that does not
    /// parse yet, mid-typing, holds nothing; with none that does, the first segment's unit.</summary>
    public string MeshFrequency3DUnit
    {
        get
        {
            double top = 0;
            string unit = Frequency.StopUnit;
            foreach (var row in FrequencySegments)
            {
                try
                {
                    var spec = row.Build();
                    foreach (double f in spec.Expand())
                        if (f > top && double.IsFinite(f)) (top, unit) = (f, spec.StopUnit);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or OverflowException or CircuitRF.Core.Expressions.ExpressionException) { }
            }
            return unit;
        }
    }

    /// <summary>Blank means the sweep's top, so the grey text is that frequency, in the unit beside the box, following the sweep; empty
    /// while no sweep parses, rather than a number from a sweep that is not there.</summary>
    public string MeshFrequency3DPlaceholder
        => TryMaxFrequency() is > 0 and var top
            ? (top / ViewModels.FreqUnitHelper.Multiplier(MeshFrequency3DUnit)).ToString("G6", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>The stored GHz in the box's unit; blank when none is stated.</summary>
    private string FormatMeshFrequency3D()
        => Working.MeshFrequencyGHz is { } ghz
            ? (ghz * 1e9 / ViewModels.FreqUnitHelper.Multiplier(MeshFrequency3DUnit)).ToString("G6", System.Globalization.CultureInfo.InvariantCulture) : "";

    public const string MeshFrequency3DTip =
        "The frequency the mesh is sized at. Blank sizes it for the top of the sweep. The solve still covers the whole sweep. " +
        "Type your fundamental to put the elements where the accuracy matters: the harmonics above it are solved with fewer elements per " +
        "wavelength, and the mesh and the run are much smaller. Palace and EMerge read it; openEMS's grid stays sized at the sweep's top.";

    /// <summary>Non-null when the dispersion opt-in must be disabled, with the reason. The panel
    /// ASKS <see cref="QuasiStaticKernel.TryMicrostripDispersion"/> rather than re-deriving the
    /// condition (R-em-11).</summary>
    [ObservableProperty] private string? _dispersionDisabledReason;

    public const string InferSignalLayer = "(infer from the drawn geometry)";

    /// <summary>RP-1: the "(automatic)" row's label — the one that writes an empty
    /// <see cref="EmSetup.GroundStackupLayerName"/> and leaves R-em-4 to resolve the plane.</summary>
    public const string AutomaticReturnPlane = "(automatic — the technology's own ground reference)";

    private bool _suppressCommit;

    /// <summary>brief-lcp-3 — the layout the last refresh resolved (a <c>.cem</c>'s Component ports list reads it), and the planar
    /// port rows and component-port build it produced, so the rows can be rebuilt when the parts' pins arrive.</summary>
    private EmLayoutSource? _componentSource;
    private IReadOnlyList<EmPortRow>? _lastPlanarPortRows;
    private EmPlanarComponentPortBuild? _lastComponentBuild;

    public EmSetupEditorViewModel(string filePath, EmSetup setup) : this(filePath, setup, embedded: false) { }

    /// <summary>
    /// brief-em3d-49 R-em3d49-1a — the same panel on a setup EMBEDDED in a <c>.c3d</c> (<paramref name="embedded"/>):
    /// <paramref name="filePath"/> is the <c>.c3d</c>, the geometry-reference rows are hidden (the document is the
    /// geometry), the planar analysis is not offered (a 3D view is solved by the 3D solvers), and every edit is handed to
    /// <see cref="EmbeddedCommit"/> as a document edit of the <c>.c3d</c> rather than pushed on this panel's own stack.
    /// One editor, two containers: a field a <c>.cem</c> gains appears here with no change.
    /// </summary>
    public EmSetupEditorViewModel(string filePath, EmSetup setup, bool embedded)
    {
        FilePath = filePath;
        Working  = setup;
        IsEmbedded = embedded;
        // brief-lcp-3 R-lcp3-1 — a .cem's Component ports list reads the layout this panel resolves; a 3D view sets its own host.
        if (!embedded) _componentPortsHost = new LayoutComponentPortsHost(() => _componentSource, () => PostMessage);

        UndoCommand = new RelayCommand(() => UndoRedo.Undo(), () => UndoRedo.CanUndo);
        RedoCommand = new RelayCommand(() => UndoRedo.Redo(), () => UndoRedo.CanRedo);
        SaveCommand = new RelayCommand(Save);

        UndoRedo.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UndoRedoStack.CanUndo))    UndoCommand.NotifyCanExecuteChanged();
            if (e.PropertyName is nameof(UndoRedoStack.CanRedo))    RedoCommand.NotifyCanExecuteChanged();
            if (e.PropertyName is nameof(UndoRedoStack.IsModified)) IsDirty = UndoRedo.IsModified;
        };

        Frequency = NewFrequencyVm();
        RebuildAll();
    }

    /// <summary>
    /// <c>FrequencySpecViewModel</c> takes a <c>SchematicEditModel</c> only so its inline "≈"
    /// previews can resolve variable references. A <c>.cem</c> has no schematic and no variables —
    /// an EM sweep is literal numbers — so an empty model is the honest argument, and it is what
    /// lets R-em-11's "reuse it, do not write a second frequency editor" actually hold.
    /// </summary>
    private ViewModels.FrequencySpecViewModel NewFrequencyVm()
    {
        FrequencySegments.Clear();
        foreach (var segment in Working.FrequencyPlan) AddFrequencyRow(segment);
        return FrequencySegments[0];
    }

    private void AddFrequencyRow(FrequencySpec segment)
    {
        var vm = new ViewModels.FrequencySpecViewModel(new SchematicEditModel(), segment);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ViewModels.FrequencySpecViewModel.CanRemoveSelf)) CommitFrequency();
        };
        vm.SetRemoveCallback(RemoveFrequencyRow);
        FrequencySegments.Add(vm);
        foreach (var row in FrequencySegments) row.CanRemoveSelf = FrequencySegments.Count > 1;
    }

    private void RemoveFrequencyRow(ViewModels.FrequencySpecViewModel row)
    {
        if (FrequencySegments.Count <= 1 || !FrequencySegments.Remove(row)) return;
        foreach (var r in FrequencySegments) r.CanRemoveSelf = FrequencySegments.Count > 1;
        Frequency = FrequencySegments[0];
        OnPropertyChanged(nameof(Frequency));
        CommitFrequency();
    }

    // ── Save ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Set by the view: puts the text of the field being typed in into the setup, as leaving that field would.
    /// Save is a key press, so the focus has not moved and nothing else has committed it.</summary>
    public Action? CommitFocusedField { get; set; }

    /// <summary>Set by the 3D editor on an embedded panel: Save here saves the document holding the setup.</summary>
    public Action? EmbeddedSave { get; set; }

    private void Save()
    {
        CommitFocusedField?.Invoke();
        // Embedded, FilePath names the container and the setup is one record in it: writing Working there replaces the whole
        // .c3d with a lone setup.
        if (IsEmbedded) { EmbeddedSave?.Invoke(); return; }
        try
        {
            EmSetupPersistence.SaveToFile(FilePath, Working);
        }
        catch (Exception ex)
        {
            SaveError?.Invoke($"Couldn't save EM setup to '{FilePath}': {ex.Message}");
            return;
        }
        UndoRedo.MarkSaved();
        EmSetupSaved?.Invoke(FilePath);
    }

    /// <summary>
    /// Write this setup to a DIFFERENT <c>.cem</c> and follow it from then on (owner request,
    /// 2026-08-09). The original file is left exactly as it was on disk — Save As is not a move.
    ///
    /// <para>The file picker itself lives in the view's code-behind, not here: everything under
    /// <c>src/Ui/Layout/</c> is framework-free, so this method takes a resolved path and does the
    /// I/O. <see cref="FilePath"/> is the one piece of mutable identity, and it moves only here.
    /// </para>
    /// </summary>
    public void SaveAs(string newPath)
    {
        if (string.IsNullOrWhiteSpace(newPath)) return;
        try
        {
            EmSetupPersistence.SaveToFile(newPath, Working);
        }
        catch (Exception ex)
        {
            SaveError?.Invoke($"Couldn't save EM setup to '{newPath}': {ex.Message}");
            return;
        }
        FilePath = newPath;
        UndoRedo.MarkSaved();
        EmSetupSavedAs?.Invoke(newPath);
    }

    // ── Snapshot undo plumbing ─────────────────────────────────────────────────────────────────

    internal string SnapshotJson() => EmSetupPersistence.Serialize(Working);

    internal void CommitEdit(string beforeJson, string description)
    {
        var afterJson = SnapshotJson();
        if (afterJson == beforeJson) return;
        OnPropertyChanged(nameof(SnpOutputPlaceholder));     // it follows the setup's name and solver
        // brief-em3d-49 — embedded, the edit is the .c3d's: its editor pushes one entry that writes the setup back.
        if (EmbeddedCommit is { } commit) commit(beforeJson, afterJson, description);
        else UndoRedo.Execute(new EmSetupSnapshotCommand(this, beforeJson, afterJson, description));
        SetupChanged?.Invoke();
    }

    /// <summary>brief-em3d-49 — true when this panel edits a setup embedded in a <c>.c3d</c>.</summary>
    public bool IsEmbedded { get; }

    /// <summary>brief-em3d-49 — the geometry-reference rows (Layout, Solve region) are the <c>.cem</c>'s; embedded, the
    /// document is the geometry.</summary>
    public bool ShowGeometryReference => !IsEmbedded;

    /// <summary>brief-em3d-49 — a setup shown for reading only: a <c>.cem</c> pointing at the <c>.c3d</c>, which keeps its
    /// own panel.</summary>
    [ObservableProperty] private bool _isReadOnly;

    public bool IsEditable => !IsReadOnly;

    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(IsEditable));

    /// <summary>The solver choices this panel offers: a 3D view is never solved by the planar kernels, and may be solved by
    /// circuitRF's own thermal solver (R-em3d75-3 D1: a .cem may not).</summary>
    public IReadOnlyList<Em3dSolverPickerRow> Solver3DChoiceList => IsEmbedded
        ? EmergeOnly ? [.. _solverRows.Where(c => !c.IsCompare && c.Value.Runs(CircuitRF.Design.Em3d.EmergeSolver.Id))]
                     : [.. _solverRows.Where(c => !c.Value.IsNone), ThermalSolverChoice]
        : _solverRows;

    /// <summary>HZN-7 — a setup of a design held in a Hertzon project is written for EMerge, and translating it to another solver's
    /// settings is not offered: the picker lists EMerge alone.</summary>
    public bool EmergeOnly { get; init; }

    /// <summary>brief-em3d-49 — set by the 3D editor for an embedded setup: an edit's before and after (the full <c>.cem</c>
    /// spelling) and its description. The editor pushes the undo entry; this panel's own stack stays empty.</summary>
    public Action<string, string, string>? EmbeddedCommit { get; set; }

    /// <summary>brief-em3d-49 — the 3D editor's undo or redo put a setup back: shown as it now reads, no entry.</summary>
    public void ShowSnapshot(string json) => ApplySnapshot(json);

    internal void ApplySnapshot(string json)
    {
        Working = EmSetupPersistence.Deserialize(json);
        if (!_frequencyRowsAreTheEdit)
        {
            Frequency = NewFrequencyVm();
            OnPropertyChanged(nameof(Frequency));
        }
        RebuildAll();
        SetupChanged?.Invoke();
    }

    /// <summary>brief-em3d-28 R-em3d28-2d — the working setup changed (an edit, an undo or a redo). A 3D
    /// view of this setup regenerates on it.</summary>
    public event Action? SetupChanged;

    /// <summary>brief-em3d-28 R-em3d28-5 — Show 3D: the shell opens the 3D view beside this panel.</summary>
    public Action? Show3DRequested { get; set; }

    /// <summary>Show 3D is offered for every setup: a 3D one shows what is about to be solved, before any
    /// solve; a planar one shows its layout through the stackup, for a look in 3D.</summary>
    [RelayCommand]
    private void Show3D() => Show3DRequested?.Invoke();

    /// <summary>brief-dfr26-1 R-dfr26-1-6 — New 3D View from Layout, for this setup's layout: the shell's one command.</summary>
    public Action<string>? NewThreeDViewRequested { get; set; }

    [RelayCommand(CanExecute = nameof(CanOpenLayout))]
    private void NewThreeDViewFromLayout()
    {
        if (ResolvedLayoutPath is { Length: > 0 } p) NewThreeDViewRequested?.Invoke(p);
    }

    // ── Field commits ──────────────────────────────────────────────────────────────────────────

    private bool _frequencyRowsAreTheEdit;

    private void CommitFrequency()
    {
        if (_suppressCommit) return;
        var spec = FrequencySegments[0].Build();
        var more = FrequencySegments.Skip(1).Select(r => r.Build()).ToList();
        var before = SnapshotJson();
        Working.Frequency = spec;
        Working.AdditionalFrequencies = more;
        // A field commits on every keystroke and the undo stack applies the snapshot it is given, so rebuilding the rows
        // here would destroy the text box being typed in. They already show this edit; an undo or a redo still rebuilds them.
        _frequencyRowsAreTheEdit = true;
        try { CommitEdit(before, "Change EM frequency sweep"); }
        finally { _frequencyRowsAreTheEdit = false; }

        // The mesh-frequency field is edited in the SWEEP's own unit and stored in hertz, so a
        // change to the sweep's top-frequency unit has to re-render it. Without this, a stored
        // 10 GHz would silently read as "10" beside an "MHz" label — a factor of a thousand,
        // reported by nothing.
        RefreshMeshText();
        Refresh();
    }

    /// <summary>
    /// Point this setup at a different <c>.clay</c> (owner request, 2026-08-09: "user needs an
    /// elegant way to change which .clay file the EM Setup is for").
    ///
    /// <para>Undoable like every other field here, and it runs the SAME <see cref="Refresh"/> a
    /// frequency or port edit does — so the cross-section readback, the extraction refusal, the port
    /// list and the mesh state all re-derive against the new artwork immediately, and a previously
    /// computed mesh is dropped rather than left on screen belonging to a layout that is no longer
    /// the subject.</para>
    /// </summary>
    public void SetLayoutRef(string absoluteClayPath)
    {
        if (_suppressCommit || string.IsNullOrWhiteSpace(absoluteClayPath)) return;

        string layoutRef = MakeLayoutRef?.Invoke(absoluteClayPath) ?? absoluteClayPath;
        if (string.Equals(layoutRef, Working.LayoutRef, StringComparison.Ordinal)) return;

        var before = SnapshotJson();
        Working.LayoutRef = layoutRef;
        CommitEdit(before, "Change EM setup layout");
        Refresh();
    }

    public void CommitPortZ0(int port)
    {
        if (_suppressCommit) return;
        string text = port == 1 ? Port1Z0Text : Port2Z0Text;
        if (!TryParseComplexOhms(text, out var z))
        {
            const string msg = "Enter a resistance in ohms, or a complex value like 50+10j.";
            if (port == 1) Port1Z0Error = msg; else Port2Z0Error = msg;
            return;
        }
        if (port == 1) Port1Z0Error = null; else Port2Z0Error = null;

        var before = SnapshotJson();
        if (port == 1) Working.Port1Z0 = z; else Working.Port2Z0 = z;
        CommitEdit(before, $"Change port {port} reference impedance");
        Refresh();
    }

    /// <summary>
    /// Commits one row of the per-port list (R-cpl-6). Writes through
    /// <see cref="EmSetup.PortZ0s"/>, padding it from the near/far defaults so a list that is
    /// shorter than the port count stays meaningful — an override on port 4 must not silently
    /// change ports 1–3.
    ///
    /// <para><paramref name="index"/> is the ROW's position, which is what the panel's item
    /// container knows. The SLOT written is the row's port number, not its position — see
    /// <see cref="EmSetup.ResolvePortKind"/>.</para>
    /// </summary>
    public void CommitPortRow(int index)
    {
        if (_suppressCommit) return;
        if (index < 0 || index >= PortRows.Count) return;

        var row = PortRows[index];
        if (row.ComponentRefdes is not null) { CommitComponentPortZ0(row); return; }
        CommitPortZ0Slot(row.PortNumber, row.Text, e => row.Error = e);
    }

    /// <summary>The one writer of a port's <see cref="EmSetup.PortZ0s"/> slot, shared by the planar
    /// list and the 3D port table so the two can never write it differently.</summary>
    private void CommitPortZ0Slot(int portNumber, string text, Action<string?> setError)
    {
        if (_suppressCommit) return;
        if (!TryParseComplexOhms(text, out var z))
        {
            setError("Enter a resistance in ohms, or a complex value like 50+10j.");
            return;
        }
        setError(null);

        int slot = portNumber - 1;
        if (slot < 0) return;

        var before = SnapshotJson();
        var list = Working.PortZ0s;
        while (list.Count <= slot) list.Add(Working.ResolvePortZ0(list.Count));
        if (list[slot] == z) return;                        // no-change guard: no undo entry
        list[slot] = z;

        CommitEdit(before, $"Change port {portNumber} reference impedance");
        Refresh();
    }

    /// <summary>
    /// <b>Fulfils a port-type change made in this panel — by editing the LAYOUT.</b>
    ///
    /// <para>Set by the workspace, which is the only thing that can reach the <c>.clay</c>'s own
    /// editor and undo stack. Null (a panel with no workspace behind it — a test, a doc fixture)
    /// makes the type read-only here rather than writing somewhere nobody is saving.</para>
    /// </summary>
    public Action<LabelShape, PlanarPortKind>? SetPortKind { get; set; }

    /// <summary>
    /// Commits one row's port TYPE — <b>onto the port LABEL, in the layout</b>.
    ///
    /// <para><b>This panel no longer OWNS the type; it edits it</b> (2026-09-14). It lived in the
    /// <c>.cem</c> until then, and an unstated slot answered "edge port", so placing a port in the
    /// middle of a trace drew an internal port under the cursor and an edge port one frame after the
    /// click (owner report). The type is on the label now — see <see cref="LabelShape.PortKind"/> —
    /// and this method, the layout's port context menu and the Properties Inspector are three
    /// spellings of one edit. So there is no list to pad here, no snapshot of this document to take,
    /// and no undo entry on the <c>.cem</c>: the edit belongs to the <c>.clay</c>'s own undo stack,
    /// which is where a user will look for it.</para>
    ///
    /// <para><b>It calls <see cref="InvalidateMesh"/> and every other per-port setting does not.</b>
    /// The impedance beside it is a renormalisation applied to the answer; the type decides WHERE
    /// the excitation is cut and therefore which rooftops are driven, so a mesh report computed
    /// under the other type is about a different excitation and must not go on being shown.</para>
    /// </summary>
    /// <summary>
    /// Empties the legacy <c>EmSetup.PortKinds</c> list once its values have reached the layout's port
    /// labels — see <c>WorkspaceViewModel.MigrateLegacyPortKinds</c>. Marks this document dirty,
    /// because the file on disk still carries the list.
    /// </summary>
    public void ClearLegacyPortKinds()
    {
        if (Working.PortKinds.Count == 0) return;
        var before = SnapshotJson();
        Working.PortKinds.Clear();
        CommitEdit(before, "Move port types onto the layout");
        Refresh();
    }

    public void CommitPortKind(int index)
    {
        if (_suppressCommit) return;
        if (index < 0 || index >= PortRows.Count) return;

        var row = PortRows[index];
        if (row.PortLabel is not { } label) return;   // an unresolved row has no label to write to
        if (label.PortKind == row.Kind) return;       // no-change guard

        if (SetPortKind is null)
        {
            SaveError?.Invoke(
                $"Port {row.PortNumber}'s type could not be changed: a port's type lives on its label " +
                "in the layout, and this EM setup has no workspace behind it to make that edit in.");
            return;
        }

        SetPortKind(label, row.Kind);
        InvalidateMesh();
        OnPropertyChanged(nameof(InternalPortOnTheWrongKernel));
        Refresh();
    }

    /// <summary>Rebuilds <see cref="PortRows"/> from the extracted problem — the port count comes
    /// from the geometry, never from the user.</summary>
    private void RebuildPortRows(EmProblem? problem)
    {
        PortRows.Clear();
        ShiftedPlanes = [];
        if (problem is not null)
        {
            var ordered = new List<EmPort>(problem.Ports);
            ordered.Sort((a, b) => a.Number.CompareTo(b.Number));
            foreach (var p in ordered)
            {
                PortRows.Add(new EmPortZ0Row
                {
                    PortNumber = p.Number,
                    // D3 in the user's own terms, so the numbering is legible without the brief.
                    // Read off the port NUMBER, not its position in the list: D3 says port 2k−1 is
                    // conductor k's near end and 2k its far end, and that is what ResolvePortZ0's
                    // own near/far default reads too. The two agree for contiguous 1..N numbering
                    // and came apart the moment a gap was possible — this row would then have said
                    // "near" over a far-end default impedance.
                    Label      = $"Port {p.Number} — '{p.Conductor}', " +
                                 $"{((p.Number - 1) % 2 == 0 ? "near" : "far")} end",
                    Text       = FormatComplexOhms(Working.ResolvePortZ0(p.Number - 1)),
                    PlaneShiftUnit    = LayoutUnits.Suffix(_planeShiftUnits.Unit),
                });
            }
        }
        OnPropertyChanged(nameof(ShowPortList));
        OnPropertyChanged(nameof(ShowNearFarPortZ0));
        RebuildPort3DRows();
    }

    public void CommitMeshField(string field)
    {
        if (_suppressCommit) return;
        var m  = Working.Mesh;
        var pm = Working.PlanarMesh;

        EmMeshSettings     updated       = m;
        PlanarMeshSettings updatedPlanar = pm;
        string?            error         = null;

        switch (field)
        {
            case nameof(EmMeshSettings.MinCellsAcrossWidth):
                if (TryInt(MinCellsAcrossWidthText, 1, out int minCells)) updated = m with { MinCellsAcrossWidth = minCells };
                else error = "Enter a whole number of 1 or more.";
                break;
            case nameof(EmMeshSettings.EdgeCells):
                if (TryInt(EdgeCellsText, 0, out int edgeCells)) updated = m with { EdgeCells = edgeCells };
                else error = "Enter a whole number of 0 or more.";
                break;
            case nameof(EmMeshSettings.EdgeFractionOfWidth):
                if (TryDouble(EdgeFractionText, out double edgeFrac) && edgeFrac > 0) updated = m with { EdgeFractionOfWidth = edgeFrac };
                else error = "Enter a number greater than 0 (a fraction of the conductor width, e.g. 0.15).";
                break;
            case nameof(EmMeshSettings.EdgeGrowthRatio):
                if (TryDouble(EdgeGrowthText, out double growth) && growth > 1) updated = m with { EdgeGrowthRatio = growth };
                else error = "Enter a number greater than 1.";
                break;
            case nameof(EmMeshSettings.TruncationHeights):
                if (TryDouble(TruncationHeightsText, out double trunc) && trunc > 0) updated = m with { TruncationHeights = trunc };
                else error = "Enter a number greater than 0 (in substrate heights).";
                break;
            case nameof(EmMeshSettings.TruncationTailCells):
                if (TryInt(TruncationTailCellsText, 1, out int tail)) updated = m with { TruncationTailCells = tail };
                else error = "Enter a whole number of 1 or more.";
                break;

            // D3's three planar controls share this one committer rather than growing a second: they
            // are the same kind of staged-text edit and the same undo entry, and two committers would
            // be two places to forget InvalidateMesh().
            case "CellsPerWavelength":
                if (TryInt(PlanarCellsPerWavelengthText, 1, out int cpw)) updatedPlanar = pm with { Auto = false, CellsPerWavelength = cpw };
                else error = "Enter a whole number of 1 or more.";
                break;
            case "PlanarEdgeCells":
                if (TryInt(PlanarEdgeCellsText, 0, out int pec)) updatedPlanar = pm with { Auto = false, EdgeCells = pec };
                else error = "Enter a whole number of 0 or more.";
                break;

            // Cells across the narrowest conductor. Owner instruction, 2026-09-09: the user owns mesh
            // density, so 1 is accepted here and the mesher NOTES what it did rather than clamping or
            // refusing. It clears Auto like the two above it — it is a resolution, not a performance
            // knob, so leaving Auto on beside it would be the silently-ignored-setting failure.
            case "PlanarMinCellsAcross":
                if (TryInt(PlanarMinCellsAcrossText, 1, out int mca))
                    updatedPlanar = pm with { Auto = false, MinCellsAcrossConductor = mca };
                else error = "Enter a whole number of 1 or more.";
                break;

            // ANT-2's detail floor. It does NOT clear Auto, for the same reason Mesh frequency does
            // not: Auto chooses a resolution and this is not one — it says which drawn geometry is
            // electrically real enough to size a mesh on. 0 is a real value (off), not a blank.
            case "PlanarDetailFloor":
                if (TryInt(PlanarDetailFloorText, 0, out int dfd))
                    updatedPlanar = pm with { DetailFloorDivisor = dfd };
                else error = "Enter a whole number of 0 or more (0 turns the floor off).";
                break;

            // M0 / R-emp-5 — the mesh frequency. Two things here are deliberate and easy to get
            // wrong: BLANK is a real value (null = max sweep), not "leave it alone"; and this
            // control does NOT clear Auto, unlike the two above it. Auto decides cells/λ and edge
            // cells — a resolution — and has no opinion about which frequency that resolution is
            // applied at. Clearing Auto here would silently pin the cell size the moment a user
            // touched a performance knob.
            case "MeshFrequency":
                if (PlanarMeshFrequencyText.Trim().Length == 0)
                    updatedPlanar = pm with { MeshFrequencyHz = null };
                else if (TryDouble(PlanarMeshFrequencyText, out double freq) && freq > 0)
                    updatedPlanar = pm with { MeshFrequencyHz = freq * ViewModels.FreqUnitHelper.Multiplier(MeshFrequencyUnit) };
                else
                    error = "Enter a positive frequency, or leave it blank to use the sweep's maximum.";
                break;
        }

        bool isPlanarField = field is "CellsPerWavelength" or "PlanarEdgeCells" or "MeshFrequency"
                                   or "PlanarMinCellsAcross" or "PlanarDetailFloor";
        if (isPlanarField) PlanarMeshFieldError = error; else MeshFieldError = error;

        // Bug report, 2026-08-14: an invalid commit used to fall through to RefreshMeshText(), which
        // silently overwrote the box back to the last-good value — the user's typed text vanished
        // with no explanation. It now stays exactly as typed, beside the message above, so there is
        // something to fix — matching how Port1Z0Error/Port2Z0Error already behave.
        if (error is not null) return;

        if (updated == m && updatedPlanar == pm) { RefreshMeshText(); return; }

        var before = SnapshotJson();
        Working.Mesh       = updated;
        Working.PlanarMesh = updatedPlanar;
        CommitEdit(before, $"Change mesh setting {field}");
        InvalidateMesh();
        Refresh();
    }

    partial void OnPlanarEdgeMeshChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.PlanarMesh.EdgeMesh) return;
        var before = SnapshotJson();
        Working.PlanarMesh = Working.PlanarMesh with { Auto = false, EdgeMesh = value };
        CommitEdit(before, "Change planar edge mesh");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>
    /// <b>The current model, committed on selection like the boundary-cell combo.</b>
    ///
    /// <para><b><see cref="PlanarMeshSettings.Auto"/> is NOT cleared here</b>, and the reason is
    /// <see cref="OnPlanarBoundaryCellsChanged"/>'s: this is not a resolution, it says what the
    /// resolutions are FOR, and Auto has no opinion about whether this metal is a line or a
    /// radiator. Clearing Auto would also pin the cell size the instant a user chose one, which is a
    /// different mesh for a reason they never asked for.</para></summary>
    partial void OnPlanarCurrentModelChanged(PlanarCurrentModel value)
    {
        if (_suppressCommit) return;
        if (value == Working.PlanarMesh.CurrentModel) return;
        var before = SnapshotJson();
        Working.PlanarMesh = Working.PlanarMesh with { CurrentModel = value };
        CommitEdit(before, "Change mesh current model");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>The conformal-boundary-cells control. Deliberately NOT routed through
    /// <see cref="CommitMeshField"/> — that committer is for staged TEXT fields, and this is a
    /// closed choice that commits on selection, exactly like the edge-mesh checkbox above.
    ///
    /// <para><b><see cref="PlanarMeshSettings.Auto"/> is NOT cleared here, unlike every sibling.</b>
    /// The other three controls change how finely Auto's own sizing is applied, so setting one by
    /// hand means "stop deciding this for me". The boundary model is orthogonal to sizing: Auto has
    /// no opinion about whether a cell follows the metal, and <c>Resolved</c> carries it through
    /// rather than throwing it away. Clearing Auto here would silently pin the cell size the moment
    /// a user changed the boundary model, which is a different mesh for a reason they never
    /// asked for.</para></summary>
    partial void OnPlanarBoundaryCellsChanged(PlanarBoundaryCells value)
    {
        if (_suppressCommit) return;
        if (value == Working.PlanarMesh.BoundaryCells) return;
        var before = SnapshotJson();
        Working.PlanarMesh = Working.PlanarMesh with { BoundaryCells = value };
        CommitEdit(before, "Change planar boundary cells");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>PM-3 — Mesh as Merged Shapes, committed on toggle. One undo entry and
    /// <see cref="InvalidateMesh"/>, because the unknown count the panel shows is the SOLVED count and
    /// that is what this changes. <b><see cref="PlanarMeshSettings.Auto"/> is NOT cleared</b>, on
    /// <see cref="OnPlanarBoundaryCellsChanged"/>'s reasoning: the grid is the same either way, so
    /// this is not a resolution and Auto has no opinion about it.</summary>
    partial void OnMeshAsMergedShapesChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.PlanarMesh.RooftopMerging) return;
        var before = SnapshotJson();
        Working.PlanarMesh = Working.PlanarMesh with { RooftopMerging = value };
        CommitEdit(before, "Change mesh as merged shapes");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>PMS-7 — Stacked regions, committed on toggle: one undo entry and <see cref="InvalidateMesh"/>. Auto is
    /// not cleared — the setting survives Auto in the mesher, so it is not a resolution.</summary>
    partial void OnPlanarStackedRegionsChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.PlanarMesh.StackedRegions) return;
        var before = SnapshotJson();
        Working.PlanarMesh = Working.PlanarMesh with { StackedRegions = value };
        CommitEdit(before, "Change stacked regions");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>PMS-7 — Local grid, committed on toggle, on <see cref="OnPlanarStackedRegionsChanged"/>'s terms.</summary>
    partial void OnPlanarLocalGridChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.PlanarMesh.LocalGrid) return;
        var before = SnapshotJson();
        Working.PlanarMesh = Working.PlanarMesh with { LocalGrid = value };
        CommitEdit(before, "Change local grid");
        InvalidateMesh();
        Refresh();
        OnPropertyChanged(nameof(MeshAsMergedShapesDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesToolTip));
    }

    /// <summary>
    /// <para><b>A null here is the CONTROL talking, never the user.</b> A ComboBox clears its
    /// selection when its item source changes under it, and the two-way binding writes that null
    /// straight back. Committing it would record an edit nobody made, blank a document field whose
    /// own type says it is never null, and re-enter <see cref="Refresh"/> from inside the control's
    /// own selection update. The collection is no longer replaced (see
    /// <see cref="BuildConductorChoices"/>), so this should not be reachable — it stays because the
    /// cost of being wrong about that is an unbounded recursion, not a wrong value.</para>
    /// </summary>
    partial void OnSignalLayerChoiceChanged(string value)
    {
        if (_suppressCommit) return;
        if (value is null) return;
        string wanted = value == InferSignalLayer ? "" : value;
        if (wanted == Working.SignalStackupLayerName) return;
        var before = SnapshotJson();
        Working.SignalStackupLayerName = wanted;
        CommitEdit(before, "Change EM signal conductor layer");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>RP-1: the return plane is a per-RUN answer, so it commits to the document exactly as
    /// the signal-conductor combo does — and it invalidates the mesh, because the medium the mesh was
    /// sized against changed.</summary>
    partial void OnReturnPlaneChoiceChanged(EmReturnPlaneChoice? value)
    {
        if (_suppressCommit) return;
        // A cleared selection is the control talking — see OnSignalLayerChoiceChanged. Here it
        // would read as "(automatic)" and silently discard a named return plane, which is the one
        // answer R-rp1-2 exists to keep visible.
        if (value is null) return;
        string wanted = value.Name;
        if (wanted == Working.GroundStackupLayerName) return;
        var before = SnapshotJson();
        Working.GroundStackupLayerName = wanted;
        CommitEdit(before, "Change EM return plane");
        InvalidateMesh();
        Refresh();
    }

    partial void OnAnalysisKindChanged(EmAnalysisKind value)
    {
        // The description follows the SELECTION, not the commit — a suppressed or no-op change
        // still has to relabel the line under the dropdown.
        OnPropertyChanged(nameof(AnalysisKindDescription));

        if (_suppressCommit) return;
        if (value == Working.AnalysisKind) return;
        var before = SnapshotJson();
        Working.AnalysisKind = value;
        CommitEdit(before, "Change EM analysis kind");
        InvalidateMesh();
        Refresh();
    }

    partial void OnDispersionCorrectionChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.DispersionCorrection) return;
        var before = SnapshotJson();
        Working.DispersionCorrection = value;
        CommitEdit(before, "Change dispersion correction");
    }

    partial void OnAdaptiveSamplingChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.AdaptiveSampling) return;
        var before = SnapshotJson();
        Working.AdaptiveSampling = value;
        CommitEdit(before, "Change adaptive frequency sampling");
        // ANT-9 — the resonance search is only available while this is on, so its own reason has to
        // be re-asked here or the checkbox below stays enabled after the one it depends on is
        // cleared.
        OnPropertyChanged(nameof(ResonanceSearchDisabledReason));
    }

    partial void OnAdaptiveSamplerChanged(PlanarFrequencySampler value)
    {
        if (_suppressCommit) return;
        if (value == Working.AdaptiveSampler) return;
        var before = SnapshotJson();
        Working.AdaptiveSampler = value;
        CommitEdit(before, "Change adaptive sampler");
    }

    partial void OnResonanceSearchChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.ResonanceSearch) return;
        var before = SnapshotJson();
        Working.ResonanceSearch = value;
        CommitEdit(before, "Change resonance search");
    }

    partial void OnDirectVerticalKernelChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.DirectVerticalKernel) return;
        var before = SnapshotJson();
        Working.DirectVerticalKernel = value;
        CommitEdit(before, "Change vertical-kernel integration");
    }

    partial void OnRadiationPatternChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.RadiationPattern) return;
        var before = SnapshotJson();
        Working.RadiationPattern = value;
        CommitEdit(before, "Change radiation pattern");
        OnPropertyChanged(nameof(ReferenceInputPowerEnabled));
        // Deliberately NO InvalidateMesh(): the pattern is a post-process of the currents the solve
        // already produced on the SAME mesh, so no cell moves and no s-parameter changes.
    }

    partial void OnCreateSnpSchematicChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.CreateSnpSchematic) return;
        var before = SnapshotJson();
        Working.CreateSnpSchematic = value;
        CommitEdit(before, "Change Create SnP schematic");
        // No InvalidateMesh: it decides what happens after a run, never what the run solves.
    }

    partial void OnIncludeSchematicComponentsChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.IncludeSchematicComponents) return;
        var before = SnapshotJson();
        Working.IncludeSchematicComponents = value;
        CommitEdit(before, "Change Include pre-existing schematic components");
    }

    /// <summary>brief-isc-1 — Create now: the workspace makes the schematic the run would, from the setup's existing Touchstone (or
    /// naming the one the run will write). Set by the host; the button is hidden without it.</summary>
    public Func<EmSetupEditorViewModel, Task>? CreateSchematicRequested
    {
        get => _createSchematicRequested;
        set { _createSchematicRequested = value; OnPropertyChanged(nameof(CanCreateSchematicNow)); }
    }
    private Func<EmSetupEditorViewModel, Task>? _createSchematicRequested;

    /// <summary>Whether the panel offers Create now: a host that can make the cell.</summary>
    public bool CanCreateSchematicNow => CreateSchematicRequested is not null;

    [RelayCommand]
    private async Task CreateSchematicNow()
    {
        if (CreateSchematicRequested is { } make) await make(this);
    }

    /// <summary>The check box is shown only where a run writes a Touchstone: a driven setup.</summary>
    public bool ShowCreateSnpSchematic => !IsStaticSetup && !IsEigenmodeSetup && !IsThermalSetup;

    partial void OnReferenceInputPowerDbmChanged(double value)
    {
        if (_suppressCommit) return;
        if (value == Working.ReferenceInputPowerDbm) return;
        var before = SnapshotJson();
        Working.ReferenceInputPowerDbm = value;
        CommitEdit(before, "Change reference input power");
        // No InvalidateMesh, and nothing beyond the two absolute-power cubes changes: it is the
        // reference a dBm is a dBm ABOVE, and every other metric here is a ratio.
    }

    /// <summary>
    /// brief-dfr34-2 R-dfr34-2-1/-2 — the frequency the pattern is read at, which a 3D run sizes its air box for (λ/4 there).
    /// Blank clears it. When the sweep is still the new-setup default (0.5-8 GHz), it moves to
    /// <see cref="EmSetup.SweepAround"/> the typed frequency in the same undo entry: that default starts a decade below a
    /// 2.4 GHz antenna, and its lowest frequency is what every face of the box would otherwise be padded for.
    /// </summary>
    public void CommitPatternFrequency()
    {
        if (_suppressCommit) return;
        string t = (PatternFrequencyText ?? "").Trim();
        double? ghz = null;
        if (t.Length > 0)
        {
            if (!TryDouble(t, out double v) || !(v > 0) || !double.IsFinite(v))
            {
                PatternFrequencyError = "Enter a frequency in GHz greater than 0, or leave it blank.";
                return;
            }
            ghz = v;
        }
        PatternFrequencyError = null;
        if (ghz == Working.PatternFrequencyGHz) return;
        var before = SnapshotJson();
        Working.PatternFrequencyGHz = ghz;
        bool recentre = ghz is { } g && EmSetup.IsNewSetupFrequency(Working.Frequency) && Working.AdditionalFrequencies.Count == 0;
        if (recentre) Working.Frequency = EmSetup.SweepAround(ghz!.Value);
        CommitEdit(before, recentre ? "Change pattern frequency and sweep" : "Change pattern frequency");
        if (recentre)
        {
            _suppressCommit = true;
            try { Frequency = NewFrequencyVm(); }
            finally { _suppressCommit = false; }
            OnPropertyChanged(nameof(Frequency));
            RefreshMeshText();
        }
        PatternFrequencyText = FormatPatternFrequency(Working.PatternFrequencyGHz);
        Refresh();
    }

    /// <summary>The mesh frequency as typed, in one undo entry; blank clears it.</summary>
    public void CommitMeshFrequency3D()
    {
        if (_suppressCommit) return;
        string t = (MeshFrequency3DText ?? "").Trim();
        double? ghz = null;
        if (t.Length > 0)
        {
            if (!TryDouble(t, out double v) || !(v > 0) || !double.IsFinite(v))
            {
                MeshFrequency3DError = $"Enter a frequency in {MeshFrequency3DUnit} greater than 0, or leave it blank for the sweep's top.";
                return;
            }
            // In GHz on disk whatever the box's unit; rounded, so 2450 MHz is stored as 2.45 and not 2.4500000000000002.
            ghz = Math.Round(v * ViewModels.FreqUnitHelper.Multiplier(MeshFrequency3DUnit) / 1e9, 9);
        }
        MeshFrequency3DError = null;
        if (ghz == Working.MeshFrequencyGHz) return;
        var before = SnapshotJson();
        Working.MeshFrequencyGHz = ghz;
        CommitEdit(before, "Change mesh frequency");
        MeshFrequency3DText = FormatMeshFrequency3D();
        Refresh();
    }

    private static string FormatPatternFrequency(double? ghz)
        => ghz is { } g ? g.ToString("G6", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>Gates the reference-power box: nothing reads it with the pattern off.</summary>
    public bool ReferenceInputPowerEnabled
        => RadiationPattern && RadiationPatternDisabledReason is null;

    partial void OnSimdFactorChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.SimdFactor) return;
        var before = SnapshotJson();
        Working.SimdFactor = value;
        CommitEdit(before, "Change dense factor");
        // No InvalidateMesh(): how the matrix is factored, never the mesh it comes from.
    }

    partial void OnWallDerivativeTableChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.WallDerivativeTable) return;
        var before = SnapshotJson();
        Working.WallDerivativeTable = value;
        CommitEdit(before, "Change wall derivative table");
        // No InvalidateMesh(): how the wall rows are filled, never the mesh.
    }

    partial void OnReuseViaWeightsChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.ReuseViaWeights) return;
        var before = SnapshotJson();
        Working.ReuseViaWeights = value;
        CommitEdit(before, "Change via weight reuse");
        // No InvalidateMesh(): how the via entries are filled, never the mesh.
    }

    partial void OnShareShallowImagesChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.ShareShallowImages) return;
        var before = SnapshotJson();
        Working.ShareShallowImages = value;
        CommitEdit(before, "Change shallow-image sharing");
        // No InvalidateMesh(): how the shallow images' entries are filled, never the mesh.
    }

    partial void OnAcceleratedSolveChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.AcceleratedSolve) return;
        var before = SnapshotJson();
        Working.AcceleratedSolve = value;
        CommitEdit(before, "Change accelerated solve");
        // Deliberately NO InvalidateMesh(): this chooses a SOLVER for a mesh, and the mesh it would
        // be solving is the same one either way. Every mesh control in this panel invalidates; this
        // one is not a mesh control, which is why it sits under Solver options beside the vertical
        // kernel and the core cap rather than in the Surface-mesh group.
        //
        // PM-3 — ONE exception, and it is the merge's, not this control's: merged shapes apply to the
        // dense solve only, so when the displayed mesh WAS merged, the count on screen is not the
        // count the accelerated run would solve. Invalidate exactly then; a report that merged nothing
        // (every line fixture) is the same report under either solver and stays.
        if (PlanarMeshReport?.Mesh.Merge is not null) InvalidateMesh();
        OnPropertyChanged(nameof(MeshAsMergedShapesDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesToolTip));
    }

    partial void OnConductorThicknessCorrectionChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.ConductorThicknessCorrection) return;
        var before = SnapshotJson();
        Working.ConductorThicknessCorrection = value;
        CommitEdit(before, "Change conductor-thickness correction");
        // It changes the GEOMETRY the mesher is handed (each outline grows by its sheet-equivalent
        // width), so unlike the solver options beside it this one does invalidate the mesh.
        InvalidateMesh();
    }

    /// <summary>Thick metal chosen by the run. It changes what the mesher is handed, so it invalidates the mesh.</summary>
    partial void OnAutoThickMetalChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.AutoThickMetal) return;
        var before = SnapshotJson();
        Working.AutoThickMetal = value;
        CommitEdit(before, value ? "Turn automatic thick metal on" : "Turn automatic thick metal off");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>brief-dfr28-3 — Robust meshing. It changes the outlines a 3D mesher is handed, so it invalidates the mesh.</summary>
    partial void OnRobustMeshingChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.RobustMeshing) return;
        var before = SnapshotJson();
        Working.RobustMeshing = value;
        CommitEdit(before, value ? "Turn on robust meshing" : "Turn off robust meshing");
        InvalidateMesh();
    }

    /// <summary>brief-em3d-139 — Thin Metal Correction. The mesh is the same either way, so unlike Robust meshing it leaves the mesh valid.</summary>
    partial void OnThinMetalCorrectionChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.ThinMetalCorrection) return;
        var before = SnapshotJson();
        Working.ThinMetalCorrection = value;
        CommitEdit(before, value ? "Turn on thin metal correction" : "Turn off thin metal correction");
    }

    /// <summary>The bond wires' section. It changes what is meshed, so it invalidates the mesh.</summary>
    partial void OnRibbonWiresChanged(bool value)
    {
        if (_suppressCommit) return;
        var want = value ? CircuitRF.Engine.Em3d.Em3dBondWires.Ribbon : CircuitRF.Engine.Em3d.Em3dBondWires.Round;
        if (want == Working.BondWires) return;
        var before = SnapshotJson();
        Working.BondWires = want;
        CommitEdit(before, value ? "Solve bond wires as ribbons" : "Solve bond wires as round");
        InvalidateMesh();
    }

    partial void OnGroundedEdgePortsChanged(bool value)
    {
        if (_suppressCommit) return;
        var want = value ? PlanarEdgePortReturn.Ground : PlanarEdgePortReturn.SeriesGap;
        if (want == Working.EdgePortReturn) return;
        var before = SnapshotJson();
        Working.EdgePortReturn = want;
        CommitEdit(before, "Change edge-port return");
        // A PORT choice, not a mesh one: the cells are the same either way, so no InvalidateMesh().
    }

    partial void OnDeembedOutsideCalibrationValidityChanged(bool value)
    {
        if (_suppressCommit) return;
        if (value == Working.DeembedOutsideCalibrationValidity) return;
        var before = SnapshotJson();
        Working.DeembedOutsideCalibrationValidity = value;
        CommitEdit(before, "Change de-embed outside validity");
    }

    /// <summary>
    /// PCAL2/R-pcal2-3 — why this panel has no port-calibration controls, or null when it does.
    /// Only the planar kernel has a calibration step at all; kernel A's ports are the ends of a
    /// uniform line by construction and there is nothing to remove.
    ///
    /// <para>The checkbox that used to be gated on this is gone — de-embedding is no longer
    /// optional, because its "off" setting published an open circuit at every edge port. This still
    /// gates the OUTSIDE-VALIDITY override below, which is a real choice.</para>
    /// </summary>
    public string? DeembedDisabledReason =>
        Working.AnalysisKind == EmAnalysisKind.CrossSection
            ? "Port de-embedding is part of the planar (full-wave) analysis. The cross-section " +
              "kernel solves a uniform line per unit length and has no calibration step to turn off."
            : null;

    /// <summary>
    /// PCAL2/R-pcal2-2 — the override only means anything where there is a de-embedding to apply
    /// outside its validity, which is now exactly "the planar kernel is running". It used to also
    /// require the de-embedding checkbox; that checkbox is gone and de-embedding is always on.
    /// </summary>
    public bool DeembedOutsideValidityEnabled => DeembedDisabledReason is null;

    /// <summary>
    /// R13a, for PCAL2's override. Null when it applies.
    /// </summary>
    public string? DeembedOutsideValidityDisabledReason => DeembedDisabledReason;

    /// <summary>
    /// R13a — why adaptive sampling is unavailable, or null when it is. It only ever applies to the
    /// planar kernel: a cross-section solve is a closed form per frequency, so modelling one to save
    /// it would save nothing.
    /// </summary>
    public string? AdaptiveSamplingDisabledReason =>
        Working.AnalysisKind == EmAnalysisKind.CrossSection
            ? "Adaptive sampling applies to the planar (full-wave) analysis; a cross-section solve " +
              "is closed-form per frequency and every point is already cheap."
            : null;

    /// <summary>
    /// ANT-9 — why the resonance search is unavailable, or null when it is. TWO reasons, and the
    /// second is the one worth having a control say out loud: the search bisects toward a zero
    /// crossing it finds in the interpolant adaptive refinement builds, so with adaptive sampling
    /// off there is nothing for it to seed from. Disabling it there rather than letting it be
    /// ticked and inert is the same rule the vertical kernel follows on a via-less layout.
    /// </summary>
    public string? ResonanceSearchDisabledReason =>
        Working.AnalysisKind == EmAnalysisKind.CrossSection
            ? "The resonance search is part of the planar (full-wave) analysis; a cross-section " +
              "solve is closed-form per frequency and resolves a resonance from the grid you asked for."
            : !AdaptiveSampling
                ? "The resonance search needs adaptive frequency sampling: it seeds itself from the " +
                  "model that refinement builds, and with every point solved there is nothing to " +
                  "seed from."
                : null;

    /// <summary>
    /// R13a — why the direct ẑẑ kernel is unavailable, or null when it is. It only ever affects
    /// G_A^zz, which is evaluated in exactly one place (pairs of VERTICAL bases), so on a layout
    /// with no vias it would change nothing at all and is disabled rather than silently inert.
    /// </summary>
    public string? DirectVerticalKernelDisabledReason =>
        Working.AnalysisKind == EmAnalysisKind.CrossSection
            ? "The direct vertical kernel is part of the planar (full-wave) analysis; this setup uses " +
              "the cross-section kernel."
            : PlanarProblem is { } pp && pp.ViaList.Count == 0
                ? "This layout has no vias, so there is no vertical current and G_A^zz is never " +
                  "evaluated — this setting would change nothing."
                : null;

    /// <summary>
    /// R13a, for M5's accelerator — why it is unavailable, or null when it is.
    ///
    /// <para><b>MIM-13 — the multi-level arm was STALE and it disabled the control on a premise P12
    /// retired.</b> It read "This layout needs the multi-level kernel … the accelerator models the
    /// single-level horizontal basis family only", and its own remark cited an engine refusal in
    /// <c>PlanarSolve.SolveAt</c> as the authority for it. That refusal is gone: P12 built
    /// <c>PlanarBorderedAimOperator</c> for exactly this class of mesh (the horizontal prefix
    /// projected per level pairing on one shared grid, the ẑ unknowns a dense border) and measured it
    /// healthy to N = 15,192 at ~2.5 s a point and 327 MB against 4,927 MB dense. So the panel was
    /// refusing to let a user arm a run that starts, runs and is faster — and telling them why in a
    /// sentence that is no longer true. It is what a spiral-plus-capacitor report on 2026-09 reads
    /// like from the user's side.</para>
    ///
    /// <para><b>BST-8 widened the CEILING as well</b> (owner decision): a multi-level mesh is judged on the accelerated
    /// one when the accelerator is on (<see cref="SurfaceMesher.UsesAcceleratedCeiling"/> — one function, so the
    /// pre-solve verdict and the run cannot disagree), and past this machine's memory by the operator's own estimate
    /// the run asks.</para>
    /// </summary>
    public string? AcceleratedSolveDisabledReason =>
        Working.AnalysisKind == EmAnalysisKind.CrossSection
            ? "The accelerated solve is part of the planar (full-wave) analysis; this setup uses the " +
              "cross-section kernel, whose solve is closed-form per frequency."
            : null;

    /// <summary>
    /// PM-3 — why Mesh as Merged Shapes cannot apply here, or null when it can. The two exclusions
    /// are the mesher's own (<see cref="PlanarRooftopMerge.CanApplyTo"/> and the accelerated solve),
    /// asked here so the checkbox is greyed with the reason rather than ticked and inert — the mesher
    /// writes the matching "not applied" note either way. <b>Greyed, never hidden</b>: nothing in the
    /// Surface-mesh group shifts when a user turns the accelerated solve on.
    /// </summary>
    public string? MeshAsMergedShapesDisabledReason =>
        Working.AnalysisKind == EmAnalysisKind.CrossSection
            ? "Merged shapes are part of the planar (full-wave) analysis; this setup uses the " +
              "cross-section kernel."
            : Working.AcceleratedSolve
                ? "Merged shapes are for the dense solve. This setup uses the accelerated solve, which " +
                  "solves the elemental mesh; turn the accelerated solve off to use them."
                : Working.PlanarMesh.LocalGrid
                ? "The local grid is on, and it already coarsens the cells merged shapes would join. Turn " +
                  "Local grid off to use them."
                : PlanarProblem is { } mp && !PlanarRooftopMerge.CanApplyTo(mp)
                    ? "This layout carries more than one metal level, or a via. Merged shapes are built " +
                      "for a single conductor level with no vias, so the elemental mesh is solved here."
                    : null;

    /// <summary>The checkbox's tooltip: what the setting does and costs when it is live, and why it
    /// is greyed when it is not — the same control, so the row never changes shape.</summary>
    public string MeshAsMergedShapesToolTip =>
        MeshAsMergedShapesDisabledReason ??
        "Where the mesh is much finer than the field needs — the graded fan one edge raises runs the " +
        "length of its gridline across the whole part — rooftops along one direction are solved as " +
        "merged shapes rather than one unknown each, on the same grid, for fewer unknowns and a " +
        "smaller dense solve. Only rooftops transverse to the current merge, and nothing within one " +
        "conductor width of a corner does, so the answer stays the elemental mesh's: measured at " +
        "3e-5 in S11 on the patch example and 0.000 in every entry on an internal test board, for " +
        "7 and 5 percent fewer unknowns. Applies to a single conductor level solved densely; the " +
        "mesh notes say what was merged.";

    /// <summary>PMS-7 — the Stacked regions checkbox's tooltip.</summary>
    public string PlanarStackedRegionsToolTip =>
        "Where a via joins two metal levels across a whole region (a via-joined plate, a MIM window), the region's " +
        "interior is meshed as one sheet on the lower level, carrying both levels' metal in parallel, inside a " +
        "one-cell rim that keeps every level. Fewer unknowns for the same answer: 3.7e-4 in S at 10 GHz on a test " +
        "block, and about 3 % on a DC resistance through the region. Small vias and posts are left as they are.";

    /// <summary>PMS-7 — the Local grid checkbox's tooltip.</summary>
    public string PlanarLocalGridToolTip =>
        "Each gridline is kept near the feature that asked for it, and elsewhere a cell is a block of the grid's " +
        "own cells. On a chip or a crowded board this is several times fewer unknowns (6× on a 1.4 mm test " +
        "chip); on a simple line it changes nothing. The answer moves by less than one step of mesh refinement. " +
        "Where a port's calibration takes in a neighbouring conductor or a coupled port, that run is meshed on the " +
        "shared grid instead, and its notes say so.";

    // BST-8 — MIM-13's note that a multi-level mesh keeps the DENSE ceiling under the accelerated solve was retired with
    // that rule: such a mesh is judged on the accelerated ceiling now, and past this machine's memory the run asks.

    /// <summary>CAP-1 follow-up — the accelerated ceiling a single-level mesh of this setup would get on this
    /// machine: the machine's memory limit (Settings ▸ Solvers, else physical memory) raises it as it raises the
    /// dense one.</summary>
    public int AcceleratedUnknownCeilingHere
    {
        get
        {
            var m = PlanarMemoryCheck.WithMachineCeiling(Working.PlanarMesh, MachineMemoryLimitBytes(),
                                                         PhysicalMemoryBytes());
            return SurfaceMesher.CeilingFor(true, m.MemoryLimitBytes, 0);
        }
    }

    /// <summary>
    /// ANT-12 — why the radiation pattern is unavailable, or null when it is. <b>Two reasons, and
    /// both are things the user set in THIS panel and can undo in this panel.</b> Everything else the
    /// far field refuses — a via's vertical current, a stack with no ground plane under it, a closed
    /// top — is the engine's own refusal, arrives as a run note in its own words, and is not
    /// second-guessed here: re-deriving it would be a copy of a judgement that can drift.
    /// </summary>
    public string? RadiationPatternDisabledReason =>
        // brief-em3d-31 R-em3d31-4 — a 3D setup reads the checkbox too: disabled only where nothing radiates in a
        // driven sense. The AnalysisKind and boundary-cell reasons below are the planar kernel's and a 3D run
        // reads neither. What a 3D run can refuse only once the problem exists — an air box too tight for the
        // equivalence surface (openEMS), a conducting floor or a wave port (Palace) — is said by the run and by
        // `circuitrf check`, in the same words, rather than re-derived here.
        Is3DSetup
            ? (Working.Problem3D != Em3dProblemType.Driven
                ? $"The radiation pattern needs a Driven 3D problem: this setup is " +
                  $"{(Working.Problem3D == Em3dProblemType.Eigenmode ? "an eigenmode" : "a static")} one, which drives no port at a " +
                  "frequency, so nothing radiates in the sense a pattern describes."
                : Working.PlaneWave is not null
                ? "A plane-wave setup's result is its radar cross-section, read from the same far field; a radiation pattern is a " +
                  "port-driven run's."
                : null)
            : Working.AnalysisKind == EmAnalysisKind.CrossSection
            ? "The radiation pattern is part of the planar (full-wave) analysis; a cross-section solve " +
              "returns a uniform line's RLGC and has no radiating artwork to transform."
            : Working.PlanarMesh.BoundaryCells == PlanarBoundaryCells.Conformal
                ? "The radiation pattern needs Staircase boundary cells. A conformal cell's metal is " +
                  "not its rectangle, so the rectangle's transform is not the cell's own, and using " +
                  "it would give a smooth, plausible, WRONG pattern. Set Boundary cells to Staircase."
                : null;

    // ── M1 — the solver's core cap: SHOWN here, STORED in AppPreferences (R-emp-6) ──────────────
    //
    // This is the one control in this panel that is NOT part of the design. A core count is a
    // property of the MACHINE, and a `.cem` travels with the workspace — opening a colleague's EM
    // setup must not pin your core count to theirs. So it carries no undo entry, does not dirty the
    // document, and does not call InvalidateMesh(): it cannot change a mesh, and R-emp-8 asserts it
    // cannot change an answer either. It is here because this is where the user is standing when the
    // cost lands.

    /// <summary>The machine's own choice list — Automatic, then powers of two up to the core count.</summary>
    public IReadOnlyList<EmSolveCoreChoice> SolveCoreChoices { get; } = EmSolveCores.ChoiceRows();

    [ObservableProperty] private EmSolveCoreChoice _selectedSolveCores =
        EmSolveCores.ChoiceRows().FirstOrDefault(c => c.Cap == EmSolveCorePreference.Preferred)
        ?? EmSolveCores.ChoiceRows()[0];

    partial void OnSelectedSolveCoresChanged(EmSolveCoreChoice value)
    {
        // Written straight to the preference. No CommitEdit, deliberately — see the block comment
        // above; an undo stack that could revert a machine setting would be undoing the wrong thing.
        if (EmSolveCorePreference.Preferred != value.Cap) EmSolveCorePreference.Preferred = value.Cap;
    }

    // ── brief-em3d-136 — where Palace solves: a machine setting beside Cores, on Cores' terms ──────────────
    //
    // Stored in AppPreferences (EmPalaceDevicePreference), never in the .cem: no undo entry, no dirty mark, no mesh
    // invalidation. GPU stays selectable when this Palace cannot use one — the run's refusal says why, and a disabled
    // item would need a note under it to explain itself.

    /// <summary>The Device row's two choices.</summary>
    public static IReadOnlyList<string> PalaceDeviceChoices { get; } = ["CPU", "GPU"];

    [ObservableProperty] private string _selectedPalaceDevice =
        EmPalaceDevicePreference.Preferred == CircuitRF.Design.Em3d.PalaceDevice.Gpu ? "GPU" : "CPU";

    partial void OnSelectedPalaceDeviceChanged(string value)
    {
        var device = value == "GPU" ? CircuitRF.Design.Em3d.PalaceDevice.Gpu : CircuitRF.Design.Em3d.PalaceDevice.Cpu;
        if (EmPalaceDevicePreference.Preferred != device) EmPalaceDevicePreference.Preferred = device;
    }

    /// <summary>The one-line note R-emp-6 asks for: this is a machine setting, not part of the design.</summary>
    public string SolveCoresNote => !CoresApply ? $"For this computer only. {EmRunHost.For(HostWork)?.Display} has its own limits." :
        $"A machine setting, not part of this design — it is not saved in the .cem, and it changes no " +
        $"answer. This machine reports {EmSolveCores.ProcessorCount} core(s).";

    // ── Refresh: extract, ask CanSolve, project the readback ───────────────────────────────────

    private void RebuildAll()
    {
        _suppressCommit = true;
        Port1Z0Text = FormatComplexOhms(Working.Port1Z0);
        Port2Z0Text = FormatComplexOhms(Working.Port2Z0);
        DispersionCorrection = Working.DispersionCorrection;
        AdaptiveSampling     = Working.AdaptiveSampling;
        ResonanceSearch      = Working.ResonanceSearch;
        AdaptiveSampler      = Working.AdaptiveSampler;
        DirectVerticalKernel = Working.DirectVerticalKernel;
        AcceleratedSolve     = Working.AcceleratedSolve;
        SimdFactor           = Working.SimdFactor;
        WallDerivativeTable  = Working.WallDerivativeTable;
        ReuseViaWeights      = Working.ReuseViaWeights;
        ShareShallowImages   = Working.ShareShallowImages;
        ConductorThicknessCorrection = Working.ConductorThicknessCorrection;
        AutoThickMetal       = Working.AutoThickMetal;
        RobustMeshing        = Working.RobustMeshing;
        ThinMetalCorrection  = Working.ThinMetalCorrection;
        RibbonWires          = Working.BondWires == CircuitRF.Engine.Em3d.Em3dBondWires.Ribbon;
        ShowSections();
        GroundedEdgePorts    = Working.EdgePortReturn == PlanarEdgePortReturn.Ground;
        DeembedOutsideCalibrationValidity = Working.DeembedOutsideCalibrationValidity;
        RadiationPattern     = Working.RadiationPattern;
        CreateSnpSchematic   = Working.CreateSnpSchematic;
        IncludeSchematicComponents = Working.IncludeSchematicComponents;
        ReferenceInputPowerDbm = Working.ReferenceInputPowerDbm;
        PatternFrequencyText = FormatPatternFrequency(Working.PatternFrequencyGHz);
        PatternFrequencyError = null;
        MeshFrequency3DText = FormatMeshFrequency3D();
        MeshFrequency3DError = null;
        AnalysisKind = Working.AnalysisKind;
        SyncSolver3DFields();
        _suppressCommit = true;
        SignalLayerChoice = Working.SignalStackupLayerName is { Length: > 0 } s ? s : InferSignalLayer;
        SyncReturnPlaneChoice();
        SnpOutputPathText = Working.SnpOutputPathOverride;
        OnPropertyChanged(nameof(SnpOutputPlaceholder));
        RaiseSolveRegion();
        RefreshMeshText();
        _suppressCommit = false;
        SyncThermalFields();
        RaiseThermalVisibility();
        SyncComponentPortRows();
        Refresh();
    }

    private void RefreshMeshText()
    {
        _suppressCommit = true;
        var m = Working.Mesh;
        MinCellsAcrossWidthText = m.MinCellsAcrossWidth.ToString(CultureInfo.InvariantCulture);
        EdgeCellsText           = m.EdgeCells.ToString(CultureInfo.InvariantCulture);
        EdgeFractionText        = m.EdgeFractionOfWidth.ToString("G6", CultureInfo.InvariantCulture);
        EdgeGrowthText          = m.EdgeGrowthRatio.ToString("G6", CultureInfo.InvariantCulture);
        TruncationHeightsText   = m.TruncationHeights.ToString("G6", CultureInfo.InvariantCulture);
        TruncationTailCellsText = m.TruncationTailCells.ToString(CultureInfo.InvariantCulture);

        var pm = Working.PlanarMesh;
        PlanarCellsPerWavelengthText = pm.CellsPerWavelength.ToString(CultureInfo.InvariantCulture);
        PlanarEdgeCellsText          = pm.EdgeCells.ToString(CultureInfo.InvariantCulture);
        PlanarMinCellsAcrossText     = pm.MinCellsAcrossConductor.ToString(CultureInfo.InvariantCulture);
        PlanarDetailFloorText        = pm.DetailFloorDivisor.ToString(CultureInfo.InvariantCulture);
        PlanarEdgeMesh               = pm.EdgeMesh;
        PlanarCurrentModel           = pm.CurrentModel;
        PlanarBoundaryCells          = pm.BoundaryCells;
        MeshAsMergedShapes           = pm.RooftopMerging;
        PlanarStackedRegions         = pm.StackedRegions;
        PlanarLocalGrid              = pm.LocalGrid;
        PlanarMeshFrequencyText      = pm.MeshFrequencyHz is { } mf
            ? (mf / ViewModels.FreqUnitHelper.Multiplier(MeshFrequencyUnit))
                .ToString("G6", CultureInfo.InvariantCulture)
            : "";
        _suppressCommit = false;
        OnPropertyChanged(nameof(MeshFrequencyUnit));
        OnPropertyChanged(nameof(MeshFrequencyPlaceholder));
        OnPropertyChanged(nameof(MeshFrequency3DUnit));
        OnPropertyChanged(nameof(MeshFrequency3DPlaceholder));
        // A stated value keeps its frequency when the sweep's unit changes; what is typed and refused stays for the user to fix.
        if (MeshFrequency3DError is null) MeshFrequency3DText = FormatMeshFrequency3D();
    }

    /// <summary>Re-resolve the layout, re-extract, re-ask the kernel. Cheap enough to run on every
    /// settings change, which is exactly what R-em-13 asks for.</summary>
    public void Refresh()
    {
        int mine = ++_refreshGeneration;
        // brief-icp-2 R-icp2-8 — a setup with component ports builds them (on a chip: every cell, every level's schematic and the
        // cut's booleans) OFF this thread, from a copy taken here; the refresh proper runs when it lands, reading the build from
        // the cache every caller shares. A build already made — by this panel, Check, the marks or the mesh preview — is used at once.
        if (PrepareComponentBuild() is { } job)
        {
            LayoutStatus = "Building component ports…";
            WhenRefreshed = BuildThenRefreshAsync(mine, job);
            return;
        }
        WhenRefreshed = Task.CompletedTask;
        RefreshNow();
    }

    /// <summary>brief-icp-2 R-icp2-8 — the refresh the last <see cref="Refresh"/> started, for a caller that must wait for it (the
    /// mesh preview, a test). Complete when nothing is being built.</summary>
    public Task WhenRefreshed { get; private set; } = Task.CompletedTask;

    /// <summary>brief-icp-2 R-icp2-8 — what builds the component ports off the UI thread: the run's own builder, which caches the
    /// build for every later caller. A seam so a test can hold a build open.</summary>
    internal Func<EmSetup, EmLayoutSource, EmPlanarComponentPortBuild?> ComponentBuilder { get; set; } = EmPlanarComponentPorts.Build;

    /// <summary>brief-icp-2 R-icp2-8 — the component-port build the last applied refresh read.</summary>
    internal EmPlanarComponentPortBuild? LastComponentBuild => _lastComponentBuild;

    /// <summary>brief-icp-2 R-icp2-8 — how many refreshes have been applied (a stale build's never is).</summary>
    internal int RefreshesApplied { get; private set; }

    private int _refreshGeneration;

    /// <summary>One off-thread build: the copy it reads, and what the live layout and setup were when it was taken.</summary>
    private sealed record ComponentBuildJob(Func<EmPlanarComponentPortBuild?> Build, LayoutView View, long EditCount, string SetupKey);

    /// <summary>The setup's terms a component-port build reads.</summary>
    private static string ComponentBuildKey(EmSetup setup)
        => string.Join("|", setup.ComponentPorts) + "#" + string.Join(",", setup.AnalysisLevelNames) + "#" + setup.SolveRegion?.Describe()
         + "#" + setup.AnalysisKind;

    /// <summary>On the UI thread: a copy of the layout and the setup to build from, or null when there is nothing to build or it is
    /// built already.</summary>
    private ComponentBuildJob? PrepareComponentBuild()
    {
        // brief-icp-3 — a 3D setup's cut (EmPlanarComponentPorts.Of) is read by this refresh's geometry and labels too, on the same terms.
        if (IsEmbedded || Working.ComponentPorts.Count == 0 || EmComponentPorts.Inapplicable(Working) is not null) return null;
        if (Working.LayoutRef is not { Length: > 0 } r || ResolveLayout?.Invoke(r) is not { Technology: not null } source) return null;
        if (EmPlanarComponentPorts.IsBuilt(Working, source)) return null;
        string text = LayoutPersistence.Serialize(source.View);
        var copy = Working.Clone();
        var builder = Working.Is3D ? EmPlanarComponentPorts.Of : ComponentBuilder;
        string path = source.AbsolutePath;
        var tech = source.Technology;
        int dpm = source.DbuPerMicron;
        return new ComponentBuildJob(() => builder(copy, new EmLayoutSource(path, LayoutPersistence.Deserialize(text), tech, dpm)),
                                     source.View, source.View.EditCount, ComponentBuildKey(Working));
    }

    private async Task BuildThenRefreshAsync(int mine, ComponentBuildJob job)
    {
        try { await Task.Run(job.Build); }
        // What the build cannot read, the refresh that follows says (it builds again, on this thread, and reports).
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or FormatException) { }
        if (mine != _refreshGeneration) return;                       // a later refresh owns the panel now
        // The layout or the setup moved on while it built: the build is history; take a fresh copy rather than apply it.
        if (job.View.EditCount != job.EditCount || ComponentBuildKey(Working) != job.SetupKey) { Refresh(); return; }
        RefreshNow();
    }

    private void RefreshNow()
    {
        RefreshesApplied++;
        _geometryCheckSource = null;
        RefreshCore();
        // brief-lcp-3 — the section follows the setup's type, and the list the parts placed (read again only when they may
        // have changed: a board's projection is seconds of work).
        OnPropertyChanged(nameof(ShowComponentPorts));
        OnPropertyChanged(nameof(ComponentPortsTip));
        RefreshComponentParts();
        // brief-lcp-4 R-lcp4-4 — and the marks the layout draws, once the layout and the setup have settled, off this thread.
        ScheduleComponentPortMarks();
        // brief-dfr35-1 R-dfr35-1-7 — off this thread, once this refresh has set the warnings it joins.
        if (_geometryCheckSource is { } checkedSource) GeometryCheck = RefreshGeometryCheckAsync(checkedSource);
    }

    private void RefreshCore()
    {
        Problem            = null;
        PlanarProblem      = null;
        OnPropertyChanged(nameof(DirectVerticalKernelDisabledReason));
        OnPropertyChanged(nameof(AcceleratedSolveDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesToolTip));
        OnPropertyChanged(nameof(DeembedDisabledReason));
        OnPropertyChanged(nameof(DeembedOutsideValidityEnabled));
        OnPropertyChanged(nameof(DeembedOutsideValidityDisabledReason));
        OnPropertyChanged(nameof(AdaptiveSamplingDisabledReason));
        OnPropertyChanged(nameof(ResonanceSearchDisabledReason));
        OnPropertyChanged(nameof(RadiationPatternDisabledReason));
        OnPropertyChanged(nameof(ReferenceInputPowerEnabled));
        Readback           = null;
        ExtractionRefusal  = null;
        KernelRefusal      = null;
        PlanarExtractionRefusal = null;
        PortRefusal        = null;
        PlanarPorts        = [];
        Notes              = [];
        // Cleared with Notes for the same reason and by the same rule: a refresh that returns early
        // must not leave the PREVIOUS extraction's warnings standing over the current one. The
        // planar list is cleared here too — PreparePlanarMesh fills it, and a refresh that never
        // reaches the mesher would otherwise keep whatever the last geometry said.
        Warnings           = [];
        PlanarMeshWarnings = [];
        _geometryCheck++;    // brief-dfr35-1 R-dfr35-1-7 — one still running is about what this refresh replaces
        // EM-SEV R-emsev-6 — cleared with the rest, so a refresh that returns early (no layout, no
        // technology) cannot leave the previous layout's sentence under the tick boxes.
        ExcludedArtworkNote = null;
        StackupRows        = [];
        TechnologyName     = "";
        DispersionDisabledReason = "The cross-section has not resolved yet.";

        ResolvedLayoutPath = null;
        _labelledPortNumbers = [];
        _componentSource = null;
        _lastPlanarPortRows = null;
        _lastComponentBuild = null;

        if (IsEmbedded)
        {
            LayoutStatus = "The 3D view is the geometry.";
            RaiseState();
            return;
        }

        if (Working.LayoutRef is not { Length: > 0 })
        {
            LayoutStatus = "No layout selected. Pick the layout this EM setup analyses.";
            RaiseState();
            return;
        }

        var source = ResolveLayout?.Invoke(Working.LayoutRef);
        if (source is null)
        {
            LayoutStatus = $"The layout '{Working.LayoutRef}' could not be found. Pick it again, or " +
                            "restore the file — this EM setup references its layout by path and reads " +
                            "the geometry when it runs, so the reference has to resolve.";
            RaiseState();
            return;
        }

        LayoutStatus       = Working.LayoutRef;
        ResolvedLayoutPath = source.AbsolutePath;
        _componentSource   = source;

        // Asked of the ARTWORK, and asked HERE rather than in the planar half — the whole point of
        // InternalPortOnTheWrongKernel is to fire when the CROSS-SECTION kernel has been chosen, and
        // the planar refresh does not run then. It needs no problem and no mesh: whether a port is an
        // internal one is a question about the label and the metal under it.
        // brief-dfr26-7 R-dfr26-7-3: a placed component's EM port counts, as it does in the run.
        // brief-lcp-1 R-lcp1-4: and the setup's component ports, as the run reads them.
        var labelled = EmComponentPorts.Collect(source, Working).Shapes;
        _layoutHasNonEdgePort = EmPortExtraction.AnyNonEdgePort(labelled);
        // brief-dfr28-4 — the 3D port table's rows are the port labels as the 3D generator numbers them, read here off
        // the artwork: the planar rows below come from an extraction that refuses a board of many levels, and with
        // them alone such a board's table was empty.
        _labelledPortNumbers = [.. EmPortExtraction.NumberPorts(labelled).Select(p => p.Number)];
        RebuildPort3DRows();

        if (source.Technology is null)
        {
            ExtractionRefusal =
                $"The layout '{Working.LayoutRef}' has no technology resolved, so nothing says how " +
                "thick its metal is, what is underneath it, or where the ground plane sits. Set a " +
                "workspace default technology, or give the layout its own.";
            RaiseState();
            return;
        }

        TechnologyName = source.Technology.Name;
        BuildStackupRows(source.Technology);
        BuildConductorChoices(source.Technology);
        _geometryCheckSource = source;

        // Same two fields PreparePlanarMesh sets, reused here for BuildMesh's own (kernel A) length
        // formatter — Refresh() runs entirely on the UI thread, so this could read source.View
        // directly at the point of use, but keeping ONE place these are captured is what keeps the
        // two mesh paths from drifting onto two different ideas of "the current display unit".
        _pendingDisplayUnit  = source.View.DisplayUnit;
        _pendingDbuPerMicron = source.DbuPerMicron;

        // ── R-res-1: the registry chooses, here as at run time, from the same two verdicts ─────
        double fMax = TryMaxFrequency();

        // Flattened, not source.View.Shapes: a schematic-generated layout carries every piece of
        // metal inside a placed instance and nothing at top level (owner report, 2026-08-09).
        // And clipped to the solve region, through the same door the run takes (EmGeometry.ForSetup).
        var geometry = EmGeometry.ForSetup(Working, source);
        _geometryNotes = geometry.Notes;

        if (geometry.RegionRefusal is { } regionRefusal)
        {
            // Both refusal slots, because BlockingReason reads the one of whichever kernel the last
            // refresh chose — and the region refuses before a kernel is chosen at all.
            Notes = [.. _geometryNotes];
            ExtractionRefusal       = regionRefusal;
            PlanarExtractionRefusal = regionRefusal;
            RaiseState();
            return;
        }

        // EM-SEV R-emsev-6 — the one line the user would have seen BEFORE spending eleven minutes.
        // Flattened shapes, for the reason above: the artwork of a schematic-generated layout is all
        // inside placed instances.
        UpdateExcludedArtworkNote(geometry.Shapes, source.Technology);

        var crossSection = CrossSectionExtractor.Extract(
            geometry.Shapes, source.Technology, source.DbuPerMicron,
            Working.ToExtractionSettings(Working.LayoutRef));

        var planar = PlanarExtractor.Extract(
            geometry.Shapes, source.Technology, source.DbuPerMicron, fMax,
            Working.ToExtractionSettings(Working.LayoutRef), geometry.GeneratorIds);

        var choice = EmKernelRegistry.Choose(
            Working.AnalysisKind,
            crossSection.Ok ? EmExtractorVerdict.Yes : EmExtractorVerdict.No(crossSection.Refusal ?? ""),
            planar.Ok       ? EmExtractorVerdict.Yes : EmExtractorVerdict.No(planar.Refusal ?? ""));

        SelectedKernel     = choice.Kind;
        SelectedKernelName = choice.KernelName;
        KernelChoiceReason = choice.Reason;
        OnPropertyChanged(nameof(IsPlanarAnalysis));

        if (choice.Kind == EmAnalysisKind.Planar)
        {
            RefreshPlanar(source, planar, choice);
            return;
        }

        Notes = [.. _geometryNotes, .. crossSection.Notes];

        if (!choice.Ok)
        {
            ExtractionRefusal = choice.Refusal;
            RaiseState();
            return;
        }

        Problem  = crossSection.Problem;
        Readback = crossSection.Readback;
        MarkSignalGroundRows();
        RebuildPortRows(crossSection.Problem);

        // R-em-13: ask the kernel now, not at Simulate time.
        var verdict = new QuasiStaticKernel().CanSolve(crossSection.Problem!);
        KernelRefusal = verdict.Ok ? null : verdict.Reason;

        DispersionDisabledReason = QuasiStaticKernel.TryMicrostripDispersion(crossSection.Problem!) is null
            ? "Kirschning–Jansen is derived for a single microstrip — one conductor over a ground " +
              "plane on one substrate — so it does not apply to this cross-section."
            : null;

        RaiseState();
    }

    /// <summary>
    /// The planar half of <see cref="Refresh"/>: R-em-13's "ask live, not at Simulate time" applied
    /// to kernel B, including the PORT refusals — an ambiguous port label is exactly the kind of
    /// thing a user wants to hear about while placing it, not after a three-minute sweep.
    /// </summary>
    private void RefreshPlanar(EmLayoutSource source, PlanarExtractionResult planar, EmKernelChoice choice)
    {
        // NoteTexts, not Notes: `Notes` is every finding's text with the class discarded, so
        // taking it here would print each warning twice once Warnings is populated below.
        Notes         = [.. EmFindings.NoteTexts(planar.Findings)];
        Warnings      = [.. EmFindings.WarningTexts(planar.Findings)];
        PlanarPorts   = [];
        DispersionDisabledReason =
            "The Kirschning–Jansen correction belongs to the cross-section analysis, where it is " +
            "applied on top of a quasi-static answer. A full-wave planar solve has dispersion in " +
            "the solve itself, so there is nothing to bolt on.";

        if (!choice.Ok)
        {
            PlanarExtractionRefusal = choice.Refusal;
            RaiseState();
            return;
        }

        PlanarProblem = planar.Problem;
        OnPropertyChanged(nameof(DirectVerticalKernelDisabledReason));
        OnPropertyChanged(nameof(AcceleratedSolveDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesToolTip));
        OnPropertyChanged(nameof(DeembedDisabledReason));
        OnPropertyChanged(nameof(DeembedOutsideValidityEnabled));
        OnPropertyChanged(nameof(DeembedOutsideValidityDisabledReason));
        OnPropertyChanged(nameof(AdaptiveSamplingDisabledReason));
        OnPropertyChanged(nameof(ResonanceSearchDisabledReason));
        OnPropertyChanged(nameof(RadiationPatternDisabledReason));
        OnPropertyChanged(nameof(ReferenceInputPowerEnabled));

        var verdict = new PlanarKernel().CanSolve(
            planar.Problem!, EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron));
        KernelRefusal = verdict.Ok ? null : verdict.Reason;

        // brief-dfr26-7 R-dfr26-7-3: the top level's port labels and every port a placed component declares —
        // the set the run extracts, so the panel lists the ports the run solves.
        // brief-lcp-1 R-lcp1-4: and the setup's component ports, a delta gap across each part's strip.
        var portLabels = EmComponentPorts.Collect(source, Working);
        var ports = portLabels.Refusal is { } duplicate
            ? EmPortExtractionResult.No(duplicate)
            : EmPortExtraction.Extract(
                portLabels.Shapes, planar.Problem!, source.DbuPerMicron, portLabels.Z0For(Working),
                source.View.DisplayUnit,
                EmPortExtraction.DefaultGroundPathWidthM(source.Technology), source.Technology);

        // brief-em-port-plane-shift — judged here as the run judges it, so what it would refuse is on the panel first.
        _planeShiftUnits = (source.View.DisplayUnit, source.DbuPerMicron);
        ports = EmPlaneShifts.Apply(ports, source.DbuPerMicron, out var unusedDeembed);
        var planes = PlanarPlaneShift.Check(planar.Problem!, ports.Ports, true, PlanarSolveSettings.Default.Calibration,
                                            EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron));

        PortRefusal = ports.Ok ? planes.Refusal : ports.Refusal;
        PlanarPorts = ports.Ports;

        // ── THE ROWS COME FROM `Rows`, WHICH SURVIVES A REFUSAL ─────────────────────────────
        //
        // Owner reports, 2026-08-25: "if any ports aren't touching metal, the .cem editor will not
        // list the ports", and "P3 renders as edge port (even though it is a gap port) when P2 is
        // not on a conductor." Both read `ports.Ports`, which is empty on any refusal — so ONE bad
        // label emptied the panel's port list. `Rows` reports every numbered label whether it
        // resolved or not, and carries the type each one RESOLVED to.
        //
        // <b>There is no longer a mark channel to the layout, and that is the point.</b> The panel
        // used to publish an anchor-and-kind list the drawing was told to obey, built from the
        // `.cem`'s own port-kind list — which answered Edge for every port it had never been told
        // about, so a port placed in the middle of a trace was redrawn as an edge port one frame
        // after the click (owner report, 2026-09-14). The type is on the label now: this panel READS
        // it here and WRITES it in CommitPortKind, exactly as the layout's own context menu and
        // Properties Inspector do, and the drawing updates because that is where the value lives.

        var notes = new List<string>(_geometryNotes);
        notes.AddRange(EmFindings.NoteTexts(planar.Findings));
        // brief-lcp-3 R-lcp3-6 — the panel says "component port" (LCP-0 D5): a built one gets the line Check posts, in place of
        // the build's note and the extractor's, which name the construction. Only explain and the docs name it.
        var component = portLabels.ComponentBuild;
        var componentNotes = component?.Notes.ToHashSet(StringComparer.Ordinal) ?? [];
        var componentNumbers = component?.Ports.Where(p => p.Ok).Select(p => $"Port {p.Number} (").ToList() ?? [];
        notes.AddRange(portLabels.Notes.Where(n => !componentNotes.Contains(n)));
        if (component is not null) notes.AddRange(component.Ports.Where(p => p.Ok).Select(LayoutComponentPortsHost.Describe));
        notes.AddRange(ports.Notes.Where(n => !componentNumbers.Any(k => n.StartsWith(k, StringComparison.Ordinal))));   // port extraction carries no class
        notes.AddRange(EmFindings.NoteTexts(planes.Findings));
        Notes    = [.. notes];
        Warnings = [.. EmFindings.WarningTexts(planar.Findings), .. unusedDeembed, .. planes.Warnings];

        _lastComponentBuild = portLabels.ComponentBuild;
        UpdateInstanceVerdicts();     // brief-icp-7 R-icp7-5 — the tree's verdicts, from the build just made off the UI thread
        _lastPlanarPortRows = ports.Rows;
        RebuildPlanarPortRows(ports.Rows);
        RaiseState();
    }

    /// <summary>The highest swept frequency, or 0 when the sweep will not expand — the mesher's D4
    /// input. A broken sweep is a real problem and the panel already says so; it must not stop the
    /// geometry from extracting.</summary>
    private double TryMaxFrequency()
    {
        try
        {
            double f = 0;
            // A sweep divided by zero mid-typing is not a top frequency.
            foreach (double v in Working.ExpandFrequencies()) if (double.IsFinite(v)) f = Math.Max(f, v);
            return f;
        }
        // ExpressionException too: a stop frequency half typed as a name, which reached the panel's placeholder uncaught.
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or OverflowException or CircuitRF.Core.Expressions.ExpressionException)
        {
            return 0;
        }
    }

    /// <summary>The per-port Z₀ list for a planar setup. The port COUNT comes from the layout's own
    /// port labels — the geometry, not something the user types here (R-cpl-6's own rule, applied to
    /// kernel B's ports).</summary>
    private void RebuildPlanarPortRows(IReadOnlyList<EmPortRow> ports)
    {
        PortRows.Clear();
        for (int i = 0; i < ports.Count; i++)
        {
            // brief-lcp-3 R-lcp3-3 — a built component port's row is its part's: Z0, width and reference write the entry.
            // brief-icp-2 — a cut instance's pin port is an ordinary row until ICP-7 gives the instance its own options.
            if (_lastComponentBuild?.Ports.FirstOrDefault(p => p.Ok && !p.Cutout && p.Number == ports[i].Number) is { } built)
            {
                PortRows.Add(ComponentPortRow(ports[i], built));
                continue;
            }
            int slot = ports[i].Number - 1;
            // The EXTRACTOR's own answer for this port, not a second lookup — stated on the label or
            // inferred from the artwork under it. Asking the question a second way here is how the
            // panel and the drawing came to disagree about a port nobody had typed.
            var kind = ports[i].Kind;
            var port = ports[i].Port;
            var row = new EmPortZ0Row
            {
                PortNumber = ports[i].Number,
                PortLabel  = ports[i].Label,
                // An internal gap has no "end" — it is a cut in the middle of the metal, and the
                // side only says which way its current is positive. An internal port has neither: its
                // terminals are the metal and the ground plane, so naming a direction at all would
                // be the panel inventing one. Labelling either as an end would be the panel
                // contradicting the run's own notes.
                //
                // An UNRESOLVED port names no side at all: the side is inferred from the conductor,
                // and there isn't one. It says what it is instead, with the reason carried in
                // `Problem` below — a row captioned "low-x end" for a label sitting on bare
                // dielectric would be the panel asserting the very thing the refusal denies.
                Label      = port is null
                    ? $"Port {ports[i].Number} — not resolved"
                    : kind switch
                    {
                        PlanarPortKind.InternalDeltaGap =>
                            $"Port {ports[i].Number} — gap, current {SideLabel(port.Side)}",
                        PlanarPortKind.Internal =>
                            $"Port {ports[i].Number} — internal, to ground",
                        _ => $"Port {ports[i].Number} — {SideLabel(port.Side)} end",
                    },
                Text       = FormatComplexOhms(Working.ResolvePortZ0(slot)),
                // A 3D run builds lumped edge ports only (and has its own Lumped/Wave kind above),
                // so the planar port type is not offered there.
                ShowKind   = !Is3DSetup,
                Kind       = kind,
                Problem    = ports[i].Problem,
                PlaneShiftText    = DeembedText(ports[i].Label),
                PlaneShiftStored  = DeembedText(ports[i].Label),
                PlaneShiftUnit    = LayoutUnits.Suffix(_planeShiftUnits.Unit),
                PlaneShiftEnabled = port is { Kind: PlanarPortKind.Edge, Uncalibrated: false } || ports[i].Label.PortDeembed is not (null or 0),
            };
            // Wired AFTER construction: the initialiser above seeds Kind from what is already
            // stored, and a seed must not commit an edit or push an undo entry.
            int index = i;
            row.KindChanged += _ => CommitPortKind(index);
            row.PlaneShiftTyped += () => RefreshShiftedPlanes(typed: true);
            PortRows.Add(row);
        }
        RefreshShiftedPlanes(typed: false);
        OnPropertyChanged(nameof(ShowPortList));
        OnPropertyChanged(nameof(ShowNearFarPortZ0));
        RebuildPort3DRows();
    }

    private static string SideLabel(PlanarPortSide s) => s switch
    {
        PlanarPortSide.MinX => "low-x",
        PlanarPortSide.MaxX => "high-x",
        PlanarPortSide.MinY => "low-y",
        _                   => "high-y",
    };

    private void RaiseState()
    {
        // ── THIS GUARD CLEARED THE PLANAR PORT LIST THE INSTANT IT WAS BUILT ──────────────────
        //
        // It exists to drop stale rows when an extraction fails, and it asked only about the
        // CROSS-SECTION problem. A planar refresh leaves `Problem` null by construction — its
        // problem is `PlanarProblem` — so `RebuildPlanarPortRows` filled the list, RaiseState ran
        // one line later, and emptied it again. **The per-port reference-impedance list has
        // therefore never once appeared for a full-wave setup**, from L8e until now: `ShowPortList`
        // is true for a planar analysis, and there was nothing in it to show. Found while wiring the
        // port-type control into the same rows, and it had no test because every existing PortRows
        // test drives the cross-section kernel.
        //
        // Both problems have to be null for the rows to be stale — which is what "no extraction
        // succeeded" actually means now that there are two extractors.
        if (Problem is null && PlanarProblem is null && PortRows.Count > 0) RebuildPortRows(null);
        OnPropertyChanged(nameof(InternalPortOnTheWrongKernel));
        OnPropertyChanged(nameof(BlockingReason));
        OnPropertyChanged(nameof(SimulateTip));
        OnPropertyChanged(nameof(CanRun));
        SimulateCommand.NotifyCanExecuteChanged();
        AnalysisRefreshed?.Invoke();
    }

    /// <summary>R-em-17: an edited layout clears the displayed mesh; it never keeps drawing the old
    /// one. Called by the workspace when the referenced <c>.clay</c> changes, and by every setting
    /// that would change the mesh.</summary>
    public void InvalidateMesh()
    {
        bool any = MeshReport is not null || MeshNotes.Count > 0
                || PlanarMeshReport is not null || PlanarMeshNotes.Count > 0
                || CurrentDensity is not null || ReferencePlanes.Count > 0;
        if (!any) return;

        MeshReport             = null;
        MeshNotes              = [];
        PlanarMeshReport       = null;
        PlanarMeshNotes        = [];
        PlanarExtractionRefusal = null;
        PlanarProblem          = null;
        OnPropertyChanged(nameof(DirectVerticalKernelDisabledReason));
        OnPropertyChanged(nameof(AcceleratedSolveDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesDisabledReason));
        OnPropertyChanged(nameof(MeshAsMergedShapesToolTip));
        OnPropertyChanged(nameof(DeembedDisabledReason));
        OnPropertyChanged(nameof(DeembedOutsideValidityEnabled));
        OnPropertyChanged(nameof(DeembedOutsideValidityDisabledReason));
        OnPropertyChanged(nameof(AdaptiveSamplingDisabledReason));
        OnPropertyChanged(nameof(ResonanceSearchDisabledReason));
        // R-em-17, and it matters MORE for the heat map than for the mesh: a current map drawn over
        // edited artwork looks like it still matches the artwork underneath it.
        CurrentDensity         = null;
        ReferencePlanes        = [];
        OnPropertyChanged(nameof(PlanarMeshSummary));
        OnPropertyChanged(nameof(PlanarBudgetRefusal));
        AnalysisRefreshed?.Invoke();
    }

    /// <summary>
    /// L8b — the planar counterpart of <see cref="BuildMesh"/>: extract the planar problem and mesh
    /// it, and <b>nothing else</b>. §10.5 puts the mesh viewer before the solver on purpose, and this
    /// slice has no solver at all; the N report IS the product. R17's verdict comes back with it.
    ///
    /// <para>The mesh is frequency-dependent (D4) but computed ONCE per sweep, from the sweep's
    /// HIGHEST frequency alone — the Green's function is the genuinely per-frequency thing, and that
    /// must not leak into the mesher.</para>
    /// </summary>
    [RelayCommand]
    public void BuildPlanarMesh() => BuildPlanarMesh(null);

    /// <param name="control">Progress and cancellation for the mesher, or null for neither.</param>
    public void BuildPlanarMesh(RunControl? control)
    {
        if (PreparePlanarMesh() is not { } problem) return;
        AdoptPlanarMeshReport(ComputePlanarMesh(problem, control));
    }

    /// <summary>
    /// The UI-THREAD half of a planar mesh: resolve the layout, flatten it, extract the problem, and
    /// assign every piece of view-model state that follows from those. Returns the problem to mesh,
    /// or null when there is nothing to mesh — in which case the state it just wrote already says why.
    ///
    /// <para><b>This split exists because of a real crash, and the boundary is where it is on purpose</b>
    /// (owner report, 2026-08-09: <i>"I pressed the mesh button but got: the calling thread cannot
    /// access this object because a different thread owns it"</i>). The Mesh button had been moved
    /// onto the thread pool wholesale — but this method does far more than mesh: it writes
    /// <see cref="PlanarMeshNotes"/>, <see cref="PlanarProblem"/> and friends, every one of which
    /// raises <c>PropertyChanged</c> straight into bound Avalonia controls, and it fires
    /// <see cref="AnalysisRefreshed"/>, which the workspace turns into opening a layout document.
    /// None of that may happen off the UI thread.</para>
    ///
    /// <para><b>Flatten and extract stay HERE rather than joining the mesher on the pool, and that is
    /// deliberate rather than laziness.</b> They read <c>source.View</c> — the LIVE
    /// <see cref="LayoutView"/> of an open layout document, which the user can be editing. Reading it
    /// from a background thread would be a data race, which is a worse bug than a button that is
    /// briefly slow. Only <see cref="SurfaceMesher.Mesh"/> is offloaded, because it works on the
    /// already-extracted <see cref="PlanarProblem"/> — a snapshot nothing else can mutate.</para>
    /// </summary>
    public PlanarProblem? PreparePlanarMesh()
    {
        PlanarMeshReport        = null;
        PlanarMeshNotes         = [];
        PlanarExtractionRefusal = null;
        PlanarProblem           = null;

        var source = Working.LayoutRef is { Length: > 0 } r ? ResolveLayout?.Invoke(r) : null;
        if (source?.Technology is null)
        {
            PlanarExtractionRefusal =
                "The layout this EM setup analyses could not be resolved, or has no technology, so " +
                "there is nothing to say how thick its metal is or what is underneath it.";
            OnPropertyChanged(nameof(PlanarMeshSummary));
            // (display unit / DBU-per-micron are left at their prior value here — nothing was
            // resolved, so ComputePlanarMesh is never reached for this attempt)
            RaiseState();   // PlanarExtractionRefusal feeds BlockingReason/CanRun — see AdoptPlanarMeshReport's note
            return null;
        }

        // Held so ComputePlanarMesh — run off the UI thread — can build the length formatter without
        // touching the live LayoutView itself: these are plain value types, unlike source.View, so
        // copying them here carries none of PreparePlanarMesh's own data-race concern (see its header).
        _pendingDisplayUnit  = source.View.DisplayUnit;
        _pendingDbuPerMicron = source.DbuPerMicron;
        // CAP-1 — the machine's memory, read here on the UI thread like the two above, so the preview
        // sizes its dense ceiling on what the run will (PlanarMemoryCheck.WithMachineCeiling).
        _pendingMachineLimit   = MachineMemoryLimitBytes();
        _pendingPhysicalMemory = PhysicalMemoryBytes();

        double fMax = 0;
        _pendingFrequencies = [];
        try
        {
            var freqs = Working.ExpandFrequencies();
            for (int i = 0; i < freqs.Length; i++) fMax = Math.Max(fMax, freqs[i]);
            _pendingFrequencies = freqs;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            // A frequency sweep that will not expand is a real problem, but it is the sweep's, and
            // the panel already says so. Mesh on geometry alone rather than refusing to draw one.
            fMax = 0;
        }

        var meshGeometry = EmGeometry.ForSetup(Working, source);
        if (meshGeometry.RegionRefusal is { } regionRefusal)
        {
            PlanarMeshNotes         = [.. meshGeometry.Notes];
            PlanarExtractionRefusal = regionRefusal;
            OnPropertyChanged(nameof(PlanarMeshSummary));
            RaiseState();
            return null;
        }
        var extraction = PlanarExtractor.Extract(
            meshGeometry.Shapes, source.Technology, source.DbuPerMicron, fMax, Working.ToExtractionSettings(),
            meshGeometry.GeneratorIds);

        PlanarMeshNotes    = [.. meshGeometry.Notes, .. EmFindings.NoteTexts(extraction.Findings)];
        PlanarMeshWarnings = [.. EmFindings.WarningTexts(extraction.Findings)];
        if (!extraction.Ok)
        {
            PlanarExtractionRefusal = extraction.Refusal;
            OnPropertyChanged(nameof(PlanarMeshSummary));
            RaiseState();   // PlanarExtractionRefusal feeds BlockingReason/CanRun — see AdoptPlanarMeshReport's note
            return null;
        }

        PlanarProblem = extraction.Problem;
        // Held so AdoptPlanarMeshReport can prepend them to the mesher's own — the notes are built in
        // two places and must read in one order.
        _pendingPlanarNotes = [.. meshGeometry.Notes, .. EmFindings.NoteTexts(extraction.Findings)];
        // ── The mesh PREVIEW is of the problem that will be SOLVED, vias included ───────────────
        //
        // An internal port with no via drawn under it grows its own path to the plane before meshing
        // (PlanarGroundPath), so a preview of the bare extraction would be a picture of a structure
        // the run does not solve — and, worse, the port's own mark would have no footprint to
        // measure and would silently stay at its glyph size. The ports here are the ones the last
        // refresh resolved; with none, this is exactly the old behaviour.
        _pendingPlanarPorts = PlanarPorts.Count > 0 ? [.. PlanarPorts] : [];

        return PlanarPorts.Count > 0
            ? PlanarGroundPath.Extend(extraction.Problem!, PlanarPorts).Problem
            : extraction.Problem;
    }

    private IReadOnlyList<string> _pendingPlanarNotes = [];

    // The length-formatter's own two inputs, captured by PreparePlanarMesh (see its own comment
    // there) — plain value types, so reading them from ComputePlanarMesh's background thread carries
    // none of the live-LayoutView data race PreparePlanarMesh's own split exists to avoid.
    private LayoutUnit _pendingDisplayUnit  = LayoutUnit.Um;
    private int        _pendingDbuPerMicron = LayoutUnits.DefaultDbuPerMicron;

    /// <summary>The ports the mesh preview is computed against — a snapshot taken on the UI thread
    /// beside the two format inputs above, for the same reason: <see cref="ComputePlanarMesh"/> runs
    /// on a pool thread and may not read live view-model state.</summary>
    private IReadOnlyList<PlanarPort> _pendingPlanarPorts = [];

    private long? _pendingMachineLimit;
    private long  _pendingPhysicalMemory;

    /// <summary>CAP-1 — the machine-wide memory limit (Settings ▸ Solvers), or null for none. A seam so a
    /// test can state the machine rather than inherit the one it runs on.</summary>
    public Func<long?> MachineMemoryLimitBytes { get; init; } = () => EmMemoryLimitPreference.CeilingBytes;

    /// <summary>CAP-1 — this machine's physical memory, bytes (0: unreadable, the shipped ceiling). A seam
    /// for the same reason as <see cref="MachineMemoryLimitBytes"/>.</summary>
    public Func<long> PhysicalMemoryBytes { get; init; } = () => CircuitRF.Design.Em3d.MachineMemory.PhysicalBytes;

    /// <summary>CAP-1 — the dense unknown ceiling this setup is judged against on this machine: the machine's
    /// memory limit (Settings ▸ Solvers, else physical memory — <see cref="PlanarMemoryCheck.WithMachineCeiling"/>),
    /// through the one function the run asks. A setup carries no memory limit of its own.</summary>
    public int DenseUnknownCeiling
    {
        get
        {
            var m = PlanarMemoryCheck.WithMachineCeiling(Working.PlanarMesh, MachineMemoryLimitBytes(),
                                                         PhysicalMemoryBytes());
            return SurfaceMesher.CeilingFor(false, m.MemoryLimitBytes, 0);
        }
    }

    /// <summary>The POOLABLE half: pure, and touches no view-model state. Safe on any thread because
    /// <paramref name="problem"/> is an already-extracted snapshot.</summary>
    public PlanarMeshReport ComputePlanarMesh(PlanarProblem problem, RunControl? control)
    {
        var mesh = PlanarMemoryCheck.WithMachineCeiling(Working.PlanarMesh, _pendingMachineLimit, _pendingPhysicalMemory);
        // CAP-1 follow-up — priced with the calibration standards the run will solve beside it, through the
        // function the run and the pre-solve check ask, so the three agree on a de-embedded run.
        // brief-icp-10 — and as the run decides it: past memory only for its calibration, its drawn ports go Uncalibrated.
        return PlanarMemoryCheck.PriceStandardsAsRun(
            ComputeBarePlanarMesh(problem, mesh, control), problem, _pendingPlanarPorts, _pendingFrequencies,
            mesh, Working.AcceleratedSolve, control, Working.ReuseViaWeights);
    }

    private double[] _pendingFrequencies = [];

    private PlanarMeshReport ComputeBarePlanarMesh(PlanarProblem problem, PlanarMeshSettings meshSettings,
                                                   RunControl? control)
        => SurfaceMesher.Mesh(problem,
                              meshSettings,
                              PlanarEdgeReference.LocalConductorWidth, control,
                              accelerated: SurfaceMesher.UsesAcceleratedCeiling(
                                  Working.AcceleratedSolve, problem.RequiresGeneralKernel),
                              lengthFormat: EmLengthFormat.For(_pendingDisplayUnit, _pendingDbuPerMicron),
                              // M2 — the transmission-line mesh CHECKS the direction against the
                              // ports, so the preview must be handed the same ones the run will use
                              // or the panel's unknown count and Simulate's would disagree. Captured
                              // by PreparePlanarMesh on the UI thread, like the two format inputs.
                              ports: _pendingPlanarPorts,
                              aimOn: Working.AcceleratedSolve && problem.HasThickMetal);   // the run's refusal, said on Mesh

    /// <summary>The UI-THREAD half again: adopt the report and everything that follows from it.</summary>
    public void AdoptPlanarMeshReport(PlanarMeshReport report)
    {
        PlanarMeshReport = report;

        // R-em-16, unchanged for kernel B: surface the engine's own notes VERBATIM. The mesher wrote
        // the λ_g sentence, the staircasing sentence and the R-msh-8a analytic-model sentence
        // carefully; print them, do not re-word them.
        var notes = new List<string>(_pendingPlanarNotes);
        notes.AddRange(report.Notes);
        PlanarMeshNotes = [.. notes];

        OnPropertyChanged(nameof(PlanarMeshSummary));

        // Bug report, 2026-08-14: "Simulate button was disabled once when it should have been
        // enabled. Had to change a parameter for it to update. (After clicking Mesh)." CanRun's
        // planar branch folds in PlanarBudgetRefusal (R17's ceiling verdict), and this is the ONLY
        // place that becomes known — it comes back WITH the mesh, not with extraction. The bare
        // OnPropertyChanged(PlanarBudgetRefusal) this used to end on told the panel's disabled-reason
        // TEXT to refresh, but nothing told SimulateCommand its CanExecute might have flipped, so a
        // mesh that newly cleared (or newly hit) the budget left the button showing its PRE-mesh
        // state until an unrelated field edit called RaiseState() for an unrelated reason.
        RaiseState();
    }

    /// <summary>
    /// The header Mesh button: mesh whichever kernel this setup is ACTUALLY going to use.
    ///
    /// <para><b>Owner report, 2026-08-09: "I pressed Mesh for my EM Setup (full wave) but nothing
    /// happened and no messages were displayed."</b> The header button was bound straight to
    /// <see cref="BuildMesh"/> — the CROSS-SECTION mesher — whose second line is
    /// <c>if (Problem is null) return;</c>. On a full-wave setup <c>Problem</c> is null by
    /// construction (the planar problem lives in <see cref="PlanarProblem"/>), so the most prominent
    /// button in the editor returned silently. Meanwhile the planar mesher sat on a SECOND button,
    /// also labelled "Mesh", buried inside the Surface mesh group. Two identical labels, one of them
    /// inert in the mode the user was in.</para>
    ///
    /// <para>Dispatch after <see cref="Refresh"/>, never before: the refresh is what settles which
    /// kernel the registry chose, and therefore which mesher this button means.</para>
    /// </summary>
    /// <summary>
    /// Dispatches to the host's background mesh when one is wired (progress row + Cancel button), and
    /// meshes inline otherwise — so every headless caller and every existing test keeps the exact
    /// synchronous behaviour it had.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanMesh))]
    public async Task BuildActiveMesh()
    {
        if (MeshRequested is { } mesh) await mesh(this);
        else if (!Is3DSetup) BuildActiveMesh(null);    // a 3D setup's mesh is Gmsh's, which only the host can run
    }

    private bool CanMesh() => !IsBusy && MeshBlockedReason is null;

    /// <param name="control">Progress and cancellation, or null. The host supplies one when it runs
    /// this off the UI thread; a headless caller passes none and meshes inline exactly as before.</param>
    public void BuildActiveMesh(RunControl? control)
    {
        Refresh();
        if (IsPlanarAnalysis) BuildPlanarMesh(control);
        else BuildMesh();
    }

    /// <summary>R-em-14: the Mesh button calls <see cref="IEmKernel.Mesh"/> and nothing else. No
    /// solve, no RLGC, no s-parameters — the cheap "is my mesh sane?" answer §10.5 says should land
    /// before the solver, and it must stay cheap enough to press repeatedly.
    ///
    /// <para>Reached through <see cref="BuildActiveMesh"/> for the cross-section kernel. A null
    /// <see cref="Problem"/> here is REPORTED rather than returned from silently — that silence is
    /// exactly what made the full-wave case above read as a dead button.</para></summary>
    [RelayCommand]
    public void BuildMesh()
    {
        Refresh();
        if (Problem is null)
        {
            MeshReport = null;
            MeshNotes  = [ExtractionRefusal ?? KernelRefusal ??
                "There is no cross-section to mesh yet. The panel above says why the geometry has " +
                "not resolved; fix that and press Mesh again."];
            AnalysisRefreshed?.Invoke();
            return;
        }

        var report = new QuasiStaticKernel().Mesh(Problem, Working.Mesh,
            EmLengthFormat.For(_pendingDisplayUnit, _pendingDbuPerMicron));
        MeshReport = report;
        // R-em-16: surface the engine's own report VERBATIM. The engine already wrote those
        // sentences carefully — including the R-mom-13 Wheeler-crossover note, which is the one
        // that tells a user sweeping down to 1 MHz that conductor loss is on the DC floor. Print
        // them; do not re-word them.
        MeshNotes = [.. report.Notes];
        AnalysisRefreshed?.Invoke();
    }

    /// <summary>D2: Simulate. Runs the whole EM analysis and lands the result. Disabled with the
    /// live <see cref="BlockingReason"/> visible, per R-em-13 and the established R-L1h-3
    /// disabled-with-a-reason pattern.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task Simulate()
    {
        if (RunRequested is { } run) await run(this);
    }

    /// <summary>
    /// Stops the run in flight (owner request, 2026-08-09: "we need a Stop simulation for EM, just
    /// like we have for circuit simulation. Perhaps the Simulate button changes to Cancel?").
    ///
    /// <para><b>Cancellation lands at a work boundary, never inside a solve</b> — the same contract
    /// <c>RunControl</c> already states for the circuit engines. A full-wave point is checked between
    /// the Green's-function fit, the structure solve and each calibration standard, so Cancel is
    /// answered within one of those rather than instantly. Finer would mean a token check inside the
    /// numerical loops, which is exactly where this engine cannot afford one.</para>
    ///
    /// <para><b>A cancelled run writes nothing.</b> Every file this run would produce is written
    /// after the solve it belongs to, so abandoning the solve abandons the write by construction —
    /// there is no half-written <c>.snp</c> to clean up.</para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCancelSimulate))]
    public void CancelSimulate() => CancelRequested?.Invoke();

    private bool CanCancelSimulate() => IsRunning && !IsCancelling;

    /// <summary>
    /// <b>Finishes the run now and KEEPS what it has solved</b> (owner request, 2026-09-11) — the
    /// primary button while a sweep is running, where Cancel used to be.
    ///
    /// <para>The two are not alternatives and the difference is the whole point. Cancel throws the
    /// run away, which is right when it should not have been started. Stop publishes: the requested
    /// frequency grid comes out of the points already solved, exactly as adaptive sampling always
    /// publishes it, and the notes say how far the refinement actually got. An EM sweep is the one
    /// operation in the application where "I have seen enough" is an ordinary thing to want — a
    /// resonance search keeps adding full-wave points, tens of seconds each, long after the
    /// resonance a user came for is on screen.</para>
    ///
    /// <para>Like Cancel, it lands at a work boundary rather than instantly, which is why the button
    /// goes to "Stopping…" rather than waiting silently.</para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStopSimulate))]
    public void StopSimulate()
    {
        if (StopIsCancel) CancelRequested?.Invoke();
        else StopRequested?.Invoke();
    }

    // A cancel after a stop is still allowed — the stronger request wins and the host's own
    // RunCancellation enforces the ordering — so this is gated on the stop, not on both.
    private bool CanStopSimulate() => IsRunning && !IsCancelling && !IsStopping;

    /// <summary>A Simulate run meshes as a side effect, so its report is adopted here rather than
    /// making the user press Mesh again to see the same mesh the answer came from.</summary>
    public void AdoptMeshReport(EmMeshReport report)
    {
        MeshReport = report;
        MeshNotes  = [.. report.Notes];
        AnalysisRefreshed?.Invoke();
    }

    // ── L8e/D5: the current-density heat map, and its scale ───────────────────────────────────

    /// <summary>The per-cell |J| map a planar run produced, or null. R-em-17 applies unchanged, and
    /// it matters MORE here than for the mesh overlay: a current map drawn over edited artwork looks
    /// like it still matches.</summary>
    [ObservableProperty] private PlanarCurrentDensityMap? _currentDensity;

    /// <summary>R-res-8 — the scale, with its units and its normalisation, in the engine's own
    /// words. The panel prints this; it computes nothing.</summary>
    public string CurrentDensityScale => CurrentDensity?.ScaleCaption ?? "";

    /// <summary>The resolved ports of the last planar run, so the layout can draw the de-embedding
    /// reference planes §10.6 asks to be shown — over a location the ENGINE reports
    /// (<c>PlanarPortResolution.ReferencePlaneM</c>), never one this layer derives.</summary>
    [ObservableProperty] private IReadOnlyList<PlanarPortResolution> _referencePlanes = [];

    /// <summary>Whether the referenced layout carries any port the uniform-line kernel cannot
    /// represent — refreshed with everything else, and read by
    /// <see cref="InternalPortOnTheWrongKernel"/>. It asks the ARTWORK
    /// (<c>EmPortExtraction.AnyNonEdgePort</c>) rather than a list of stated types, because a port is
    /// an internal port by virtue of where it is DRAWN when nothing says otherwise — and routing
    /// exactly that port to the kernel that cannot carry it is what this warning exists to
    /// prevent.</summary>
    private bool _layoutHasNonEdgePort;

    partial void OnCurrentDensityChanged(PlanarCurrentDensityMap? value)
        => OnPropertyChanged(nameof(CurrentDensityScale));

    /// <summary>A planar Simulate run meshes and solves as a side effect; its report, its heat map
    /// and its resolved ports are adopted here so the layout overlay shows the mesh the ANSWER came
    /// from rather than whatever Mesh was last pressed on.</summary>
    public void AdoptPlanarResult(PlanarMeshReport report, PlanarSolveResult? solve)
    {
        PlanarMeshReport = report;
        PlanarMeshNotes  = [.. report.Notes];
        _ = solve;   // reserved: the sweep's own diagnostics already ride the run's warnings.
        OnPropertyChanged(nameof(PlanarMeshSummary));
        OnPropertyChanged(nameof(PlanarBudgetRefusal));
        AnalysisRefreshed?.Invoke();
    }

    /// <summary>Adopts the heat map and the reference planes a planar run produced.</summary>
    public void AdoptCurrentDensity(
        PlanarCurrentDensityMap? map, IReadOnlyList<PlanarPortResolution> ports)
    {
        CurrentDensity  = map;
        ReferencePlanes = ports;
        AnalysisRefreshed?.Invoke();
    }

    // ── Read-only projections ──────────────────────────────────────────────────────────────────

    private void BuildStackupRows(Technology tech)
    {
        // R-em-12: the stackup is SHOWN, not edited — two editors for one piece of process data is
        // how they diverge. The panel links out to the .ctech instead.
        var rows = new ObservableCollection<EmStackupRow>();
        foreach (var l in tech.Stackup.Layers)
        {
            string electrical = l.Kind switch
            {
                // MIM-7: a TIED dielectric is not always in the medium, and this panel is the one
                // place a user reads the stack a run is about to use. Showing its εᵣ with no hint
                // that this particular band may be air for this run would be the same class of
                // silence the run note exists to break.
                StackupKind.Dielectric =>
                    $"εr {l.Epsr.ToString("G4", CultureInfo.InvariantCulture)} · " +
                    $"tanδ {l.TanD.ToString("G4", CultureInfo.InvariantCulture)} · " +
                    $"µr {l.Mur.ToString("G4", CultureInfo.InvariantCulture)}" +
                    // MIM-11 — which namespace the tie resolved in decides what would switch the
                    // film on, and the two remedies are different actions: a conductor tie wants a
                    // LEVEL added to this setup, a mask tie wants the mask DRAWN. One sentence for
                    // both would send half the readers to the wrong control.
                    (l.PresentWithLayer is { Length: > 0 } plate
                        ? tech.Stackup.Layers.Any(c => c.Kind == StackupKind.Conductor &&
                                                       c.Name == plate)
                            ? $" · patterned with {plate} (air unless that level is analysed)"
                            : $" · patterned by the {plate} mask (air unless the layout draws it)"
                        : "") +
                    // PSV-2 — as the stackup drawing tags it; a tie beside it wins, so it is not shown then.
                    (l.OpenWithLayer is { Length: > 0 } opening && l.PresentWithLayer is not { Length: > 0 }
                        ? $" · opened by {opening}"
                        : "") +
                    // PSV-1b — only where it acts, as the stackup drawing says it.
                    (l.Conformal == true &&
                     tech.Stackup.BandBeneath(tech.Stackup.Layers.IndexOf(l)) is { } beneath &&
                     Stackup.LeavesBandAsAir(beneath, l)
                        ? $" · conformal (starts on top of {beneath.Name})"
                        : ""),
                StackupKind.Conductor =>
                    $"σ {l.SigmaSm.ToString("G4", CultureInfo.InvariantCulture)} S/m" +
                    (l.IsGroundReference ? " · ground reference" : ""),
                _ => l.Fill is { } f ? f.ToString() : "",
            };
            string layers = l.DrawingLayers.Count == 0
                ? "—"
                : string.Join(", ", l.DrawingLayers.Select(k => $"{k.Layer}/{k.Datatype}"));
            // A via has no z band of its own (PlanarExtractor.BuildStack skips every
            // StackupKind.Via entry, and the barrel's length comes from SpanFrom/SpanTo), so its
            // ThicknessDbu is read by nothing. Rendering it as "0 m" here read as a real dimension
            // someone had failed to fill in — show the span, which is the quantity that IS used.
            string thickness = l.Kind == StackupKind.Via
                ? (l.SpanFromLayer is { Length: > 0 } sf && l.SpanToLayer is { Length: > 0 } st
                    ? $"{sf} → {st}"
                    : "span not set")
                : CrossSectionExtractor.FormatMeters(l.ThicknessDbu / (LayoutUnits.DefaultDbuPerMicron * 1e6));

            rows.Add(new EmStackupRow(
                l.Kind.ToString(), l.Name, thickness,
                electrical, layers, false, l.Kind == StackupKind.Conductor && l.IsGroundReference));
        }
        StackupRows = rows;
    }

    private void MarkSignalGroundRows()
    {
        if (Readback is null) return;
        for (int i = 0; i < StackupRows.Count; i++)
        {
            var r = StackupRows[i];
            bool sig = string.Equals(r.Name, Readback.SignalLayerName, StringComparison.Ordinal);
            bool gnd = Readback.GroundLayerName is { } g && string.Equals(r.Name, g, StringComparison.Ordinal);
            if (sig != r.IsSignal || gnd != r.IsGround)
                StackupRows[i] = r with { IsSignal = sig, IsGround = gnd };
        }
    }

    // ── THESE TWO LISTS ARE SYNCED IN PLACE, AND NEVER REPLACED ────────────────────────────────
    //
    // Both feed a ComboBox's ItemsSource, and Refresh() runs on every edit — so the obvious
    // spelling, building a fresh ObservableCollection and assigning it, hands the bound ComboBox a
    // NEW SelectionModel.Source each time. Avalonia clears the selection when that happens, the
    // two-way SelectedItem binding writes the cleared value straight back into the view model, the
    // setter commits it and calls Refresh(), and Refresh() replaces the collection again: an
    // unbounded recursion through the control. It surfaced as red text under the "Signal conductor"
    // combo reading "Cannot change source while update is in progress." — Avalonia's own guard,
    // thrown out of SelectionModel.SetSource and rendered by the ComboBox's DataValidationErrors —
    // the moment the analysis kind was changed from full-wave planar to uniform transmission line
    // (owner report, 2026-09-12).
    //
    // Syncing in place fixes it at both ends: an unchanged list (the overwhelmingly common case,
    // since these depend only on the technology's stackup) touches the collection NOT AT ALL, so
    // there is no selection change to write back; and a genuinely changed one arrives as ordinary
    // CollectionChanged, which the SelectionModel is built to absorb and which never reassigns its
    // Source.
    private void BuildConductorChoices(Technology tech)
    {
        var wanted = new List<string> { InferSignalLayer };
        foreach (var l in tech.Stackup.Layers)
            if (l.Kind == StackupKind.Conductor && !l.IsGroundReference)
                wanted.Add(l.Name);
        SyncInPlace(ConductorLayerChoices, wanted);
        BuildReturnPlaneChoices(tech);
        BuildPort3DReturnChoices(tech);
        BuildAnalysisLevelRows(tech);
    }

    /// <summary>Makes <paramref name="live"/> hold exactly <paramref name="wanted"/>, and — the part
    /// that matters — leaves it completely untouched when it already does. See the note above
    /// <see cref="BuildConductorChoices"/> for why replacing the instance instead is not an
    /// option.</summary>
    private static void SyncInPlace<T>(ObservableCollection<T> live, IReadOnlyList<T> wanted)
    {
        var eq = EqualityComparer<T>.Default;

        if (live.Count == wanted.Count)
        {
            bool same = true;
            for (int i = 0; i < wanted.Count; i++)
                if (!eq.Equals(live[i], wanted[i])) { same = false; break; }
            if (same) return;
        }

        for (int i = live.Count - 1; i >= wanted.Count; i--) live.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i >= live.Count) live.Add(wanted[i]);
            else if (!eq.Equals(live[i], wanted[i])) live[i] = wanted[i];
        }
    }

    // ── RP-1 — which conductor every port returns through ──────────────────────────────────────
    //
    // NOTHING IS FILTERED OUT of this list, and that is the point. R-rp1-4 permits a conductor the
    // technology does not designate as a ground reference — that is the whole reason the field
    // exists, since the alternative is un-ticking "Ground reference" in a technology every other
    // design shares — so a list that showed only the designated ones would hide the legal choices
    // and teach the wrong rule. They are MARKED instead, so the user can see which way the
    // technology already leans.
    //
    // Deliberately NOT the same list as the "Signal conductor" combo above, which excludes ground
    // entries: that control asks which single conductor a uniform cross-section is about, and this
    // one asks what the medium terminates on. Their legal sets are near-complements.
    private void BuildReturnPlaneChoices(Technology tech)
    {
        var rows = new List<EmReturnPlaneChoice> { new("", AutomaticReturnPlane) };
        foreach (var l in tech.Stackup.Layers)
            if (l.Kind == StackupKind.Conductor)
                rows.Add(new EmReturnPlaneChoice(
                    l.Name, l.IsGroundReference ? $"{l.Name}  — ground reference" : l.Name));

        // The row SyncReturnPlaneChoice would otherwise append is built here instead, so that an
        // in-place sync does not delete it and put it straight back on every refresh. Its reason is
        // that method's own: R-rp1-2 refuses a name the technology no longer has BY NAME, and a
        // panel that quietly dropped the setting back to "(automatic)" would hide the disagreement
        // the refusal exists to report.
        string want = Working.GroundStackupLayerName;
        if (want.Length > 0 && !rows.Any(c => string.Equals(c.Name, want, StringComparison.Ordinal)))
            rows.Add(new EmReturnPlaneChoice(want, $"{want}  — not in this technology"));

        SyncInPlace(ReturnPlaneChoices, rows);
        SyncReturnPlaneChoice();
    }

    /// <summary>Projects <see cref="EmSetup.GroundStackupLayerName"/> onto the combobox. A name the
    /// technology no longer has is NOT silently dropped back to "(automatic)" — the run refuses it
    /// by name (R-rp1-2), and a panel that quietly cleared the setting would hide the very
    /// disagreement the refusal exists to report — so a row is added for it.</summary>
    private void SyncReturnPlaneChoice()
    {
        bool wasSuppressed = _suppressCommit;
        _suppressCommit = true;

        string want = Working.GroundStackupLayerName;
        var match = ReturnPlaneChoices.FirstOrDefault(
            c => string.Equals(c.Name, want, StringComparison.Ordinal));
        // Guarded on a NON-EMPTY list: an empty one means no technology has been read yet (the
        // layout has not resolved, or this ran before Refresh built the rows), which is not the same
        // claim as "the technology lacks this name" and must not be reported as one.
        if (match is null && want.Length > 0 && ReturnPlaneChoices.Count > 0)
        {
            match = new EmReturnPlaneChoice(want, $"{want}  — not in this technology");
            ReturnPlaneChoices.Add(match);
        }
        ReturnPlaneChoice = match ?? ReturnPlaneChoices.FirstOrDefault();

        _suppressCommit = wasSuppressed;
    }

    // ── L9d/D5 — which conductor levels the PLANAR analysis includes ───────────────────────────
    //
    // A row per signal conductor entry, checked when the setup names it. None checked means "infer",
    // which is every level that carries artwork — the pre-L9d behaviour and what every existing .cem
    // asks for. This deliberately does NOT replace the single "Signal conductor" combo above: that is
    // the cross-section kernel's own control (R-em-4b) and means something different — WHICH single
    // conductor a uniform cross-section is about, not which set of levels a full-wave solve meshes.
    private void BuildAnalysisLevelRows(Technology tech)
    {
        var rows = new ObservableCollection<EmAnalysisLevelRow>();
        foreach (var l in tech.Stackup.Layers.AsEnumerable().Reverse())      // Layers are TOP-to-bottom
            if (l.Kind == StackupKind.Conductor && !l.IsGroundReference)
            {
                var row = new EmAnalysisLevelRow(l.Name)
                {
                    IsIncluded = Working.AnalysisLevelNames.Contains(l.Name, StringComparer.Ordinal),
                };
                row.Toggled += OnAnalysisLevelToggled;
                rows.Add(row);
            }
        AnalysisLevelRows = rows;
        OnPropertyChanged(nameof(AnalysisLevelsSummary));

        var thick = new ObservableCollection<EmAnalysisLevelRow>();
        foreach (var l in tech.Stackup.Layers.AsEnumerable().Reverse())
            if (l.Kind == StackupKind.Conductor && !l.IsGroundReference && !ResistiveFilms.IsFilmLevel(l))
            {
                var row = new EmAnalysisLevelRow(l.Name) { IsIncluded = Working.ThickMetalLayers.Contains(l.Name, StringComparer.Ordinal) };
                row.Toggled += OnThickMetalToggled;
                thick.Add(row);
            }
        ThickMetalRows = thick;
    }

    private void OnThickMetalToggled(EmAnalysisLevelRow row)
    {
        if (_suppressCommit) return;
        var before = SnapshotJson();
        Working.ThickMetalLayers.RemoveAll(n => string.Equals(n, row.Name, StringComparison.Ordinal));
        if (row.IsIncluded) Working.ThickMetalLayers.Add(row.Name);
        CommitEdit(before, $"{(row.IsIncluded ? "Solve" : "Stop solving")} '{row.Name}' as thick metal");
        InvalidateMesh();
        Refresh();
    }

    /// <summary>
    /// <b>EM-SEV R-emsev-6 — one line under the analysis-level list, while the dialog is still
    /// open.</b>
    ///
    /// <para>Everything else in this brief improves a REPORT the user reads after the run. This is
    /// the only part that reaches them before it, and on the design that prompted the brief that is
    /// the difference between one tick box and eleven minutes followed by a flat open across the
    /// band and no idea why.</para>
    ///
    /// <para><b>It only fires when the setup NAMES its levels.</b> With the list empty the extractor
    /// includes every level that carries artwork, so there is nothing excluded to warn about — and a
    /// line that appeared on every untouched setup would be noise on the overwhelmingly common
    /// case.</para>
    ///
    /// <para>The survey is <see cref="PlanarExtractor.SurveyArtwork"/>'s, not this file's: how a
    /// drawing layer binds to a stackup entry is the extractor's rule, and a second copy here would
    /// be a second answer to it. Names are matched against <see cref="AnalysisLevelRows"/> so the
    /// line can only ever name a level the user can see a checkbox for.</para>
    /// </summary>
    private void UpdateExcludedArtworkNote(IReadOnlyList<LayoutShape> shapes, Technology tech)
    {
        if (Working.AnalysisLevelNames.Count == 0) { ExcludedArtworkNote = null; return; }

        var survey    = PlanarExtractor.SurveyArtwork(shapes, tech);
        var tickable  = AnalysisLevelRows.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var included  = Working.AnalysisLevelNames.ToHashSet(StringComparer.Ordinal);

        // Two different statements, so they are counted apart: metal that is drawn and not solved,
        // and a connection that is drawn and not made. A via landing on an excluded level is the
        // sharper of the two — it severs the structure rather than thinning it.
        var drawn = survey.ConductorsWithArtwork
            .Where(n => tickable.Contains(n) && !included.Contains(n))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        var viaEnds = survey.ConductorsDrawnViasSpan
            .Where(n => tickable.Contains(n) && !included.Contains(n) && !drawn.Contains(n))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

        if (drawn.Count == 0 && viaEnds.Count == 0) { ExcludedArtworkNote = null; return; }

        var parts = new List<string>();
        if (drawn.Count > 0)
            parts.Add($"{string.Join(", ", drawn.Select(n => $"'{n}'"))} " +
                      $"{(drawn.Count == 1 ? "carries" : "carry")} artwork in this layout and " +
                      $"{(drawn.Count == 1 ? "is" : "are")} not ticked");
        if (viaEnds.Count > 0)
            parts.Add($"a drawn via lands on {string.Join(", ", viaEnds.Select(n => $"'{n}'"))}, " +
                      "which is not ticked");

        ExcludedArtworkNote =
            string.Join("; ", parts) +
            " — that metal is not meshed and contributes nothing to the answer.";

        // The note is inside the expander, so producing it is not the same as showing it.
        AnalysisLevelsExpanded = true;
    }

    private void OnAnalysisLevelToggled(EmAnalysisLevelRow row)
    {
        if (_suppressCommit) return;
        var before = SnapshotJson();
        if (row.IsIncluded)
        {
            if (!Working.AnalysisLevelNames.Contains(row.Name, StringComparer.Ordinal))
                Working.AnalysisLevelNames.Add(row.Name);
        }
        else Working.AnalysisLevelNames.RemoveAll(n => string.Equals(n, row.Name, StringComparison.Ordinal));

        CommitEdit(before, $"{(row.IsIncluded ? "Include" : "Exclude")} EM analysis level '{row.Name}'");
        OnPropertyChanged(nameof(AnalysisLevelsSummary));
        InvalidateMesh();
        Refresh();
    }

    // ── Parsing helpers ────────────────────────────────────────────────────────────────────────

    private static bool TryInt(string s, int min, out int v)
        => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= min;

    private static bool TryDouble(string s, out double v)
        => NumericText.TryParseDouble(s.Trim(), out v);

    /// <summary>Accepts <c>50</c>, <c>50+10j</c>, <c>50 - 10j</c>. Complex is permitted because
    /// <c>RFNetwork.ZToS</c> already handles a complex per-port reference — refusing it here would
    /// be the UI narrowing a capability the engine has.</summary>
    public static bool TryParseComplexOhms(string text, out Complex z)
    {
        z = default;
        string s = text.Replace(" ", "").Replace("Ω", "").Replace("ohm", "", StringComparison.OrdinalIgnoreCase);
        if (s.Length == 0) return false;

        int jAt = s.IndexOf('j');
        if (jAt < 0) jAt = s.IndexOf('i');
        if (jAt < 0)
            return NumericText.TryParseDouble(s, out double re)
                   && Finish(re, 0, out z);

        // Split at the sign that begins the imaginary term (never the leading sign, never an
        // exponent's sign).
        int split = -1;
        for (int i = 1; i < s.Length; i++)
        {
            if (s[i] is not ('+' or '-')) continue;
            if (s[i - 1] is 'e' or 'E') continue;
            split = i;
        }
        if (split < 0)
        {
            string imagOnly = s.Remove(jAt, 1);
            if (imagOnly is "" or "+" ) imagOnly = "1";
            if (imagOnly is "-") imagOnly = "-1";
            return NumericText.TryParseDouble(imagOnly, out double im)
                   && Finish(0, im, out z);
        }

        string realPart = s[..split];
        string imagPart = s[split..].Remove(s[split..].IndexOf('j') >= 0 ? s[split..].IndexOf('j') : s[split..].IndexOf('i'), 1);
        if (imagPart is "+") imagPart = "1";
        if (imagPart is "-") imagPart = "-1";

        return NumericText.TryParseDouble(realPart, out double r)
            && NumericText.TryParseDouble(imagPart, out double i2)
            && Finish(r, i2, out z);

        static bool Finish(double re, double im, out Complex outZ)
        {
            outZ = new Complex(re, im);
            return true;
        }
    }

    public static string FormatComplexOhms(Complex z)
        => z.Imaginary == 0
            ? z.Real.ToString("G6", CultureInfo.InvariantCulture)
            : $"{z.Real.ToString("G6", CultureInfo.InvariantCulture)}" +
              $"{(z.Imaginary < 0 ? "-" : "+")}" +
              $"{Math.Abs(z.Imaginary).ToString("G6", CultureInfo.InvariantCulture)}j";
}

/// <summary>
/// One row of the panel's per-port reference-impedance list (R-cpl-6). Staged text, like every other
/// typed field in this panel, so a complex value can be typed and a bad one reverts rather than
/// throwing.
/// </summary>
public sealed partial class EmPortZ0Row : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public int    PortNumber { get; init; }
    public string Label      { get; init; } = "";

    /// <summary>The port LABEL in the layout this row is about, or null for a row whose label could
    /// not be resolved to a conductor. It is what <c>CommitPortKind</c> writes the type onto — the
    /// type lives on the drawing (<see cref="LabelShape.PortKind"/>), and this panel is one of its
    /// three editors rather than its owner.</summary>
    public LabelShape? PortLabel { get; init; }

    /// <summary>
    /// Whether this row offers a port TYPE at all. <b>Planar rows only</b> — the cross-section
    /// kernel's ports are the two ends of a uniform line by construction, so there is nothing an
    /// internal gap could mean there and offering the choice would be offering a setting that does
    /// nothing.
    /// </summary>
    public bool ShowKind { get; init; }

    /// <summary>The two port types, from the enum rather than hand-listed, so a third cannot
    /// silently fail to appear in the panel — the same rule <c>BoundaryCellsChoices</c> follows.</summary>
    public static IReadOnlyList<PlanarPortKind> KindChoices { get; } = Enum.GetValues<PlanarPortKind>();

    [ObservableProperty] private string  _text = "50";
    [ObservableProperty] private string? _error;

    /// <summary>
    /// Why this port could not be resolved from the geometry, or null when it was. <b>Separate from
    /// <see cref="Error"/>, which is about the TEXT in the impedance box</b> — the two have
    /// different lifetimes and would otherwise clobber each other: a successful impedance commit
    /// clears <c>Error</c>, and it must not thereby erase "this port is not on any conductor",
    /// which is still true and is not the user's typing.
    /// </summary>
    public string? Problem { get; init; }

    /// <summary>True when this row has anything to warn about, from either source.</summary>
    public bool HasProblem => Problem is not null;

    /// <summary>
    /// Edge or internal delta gap. <b>Raised through <see cref="KindChanged"/> rather than committed
    /// here</b>, because a row knows nothing about the document, the undo stack or which index it
    /// is — the panel owns all three, exactly as it does for the impedance text beside it.
    /// </summary>
    [ObservableProperty] private PlanarPortKind _kind = PlanarPortKind.Edge;

    /// <summary>Raised when the user picks a different type. Wired by the panel AFTER the row is
    /// constructed, so seeding <see cref="Kind"/> from the stored setup raises nothing.</summary>
    public event Action<EmPortZ0Row>? KindChanged;

    public bool HasError => Error is not null;

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));

    partial void OnKindChanged(PlanarPortKind value) => KindChanged?.Invoke(this);

    // ── brief-lcp-3 R-lcp3-3: a built component port's row ──────────────────────────────────────

    /// <summary>The part this row's port is built on, or null for a port drawn in the layout. A component port's Z0, width and
    /// reference write the part's entry in the setup, never <see cref="EmSetup.PortZ0s"/>.</summary>
    public string? ComponentRefdes { get; init; }

    public bool IsComponent => ComponentRefdes is not null;

    /// <summary>What a blank Z0 box means: the setup's reference impedance for this port.</summary>
    public string Z0Placeholder { get; init; } = "";

    /// <summary>The port's width across its gap, µm; blank is the width the two pads share.</summary>
    [ObservableProperty] private string _widthText = "";

    /// <summary>The width a blank box builds, µm.</summary>
    public string WidthPlaceholder { get; init; } = "";

    /// <summary>A part of more than two pads: which pad is the port's negative end.</summary>
    public bool ShowReference { get; init; }

    public IReadOnlyList<EmPinChoice> ReferenceChoices { get; init; } = [];

    [ObservableProperty] private EmPinChoice? _referenceChoice;

    /// <summary>Raised when the user picks another reference pad. Wired after construction, so seeding raises nothing.</summary>
    public event Action<EmPortZ0Row>? ReferenceChanged;

    partial void OnReferenceChoiceChanged(EmPinChoice? value) => ReferenceChanged?.Invoke(this);
}

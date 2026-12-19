using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Ui.Layout;
using CircuitRF.Design.Layout.Recognition;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.Recognition;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Theming;
using CircuitRF.Ui.WBond;
using CircuitRF.Ui.ViewModels.Dock;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// docs/sonnet-briefs/brief-L5-schematic-to-layout.md §2.1/§3A/§3B — the two "Design" menu commands:
/// **Update Layout from Schematic** (§2, the schematic→layout generator already wired) and
/// **Update Schematic from Layout** (§3A, its mechanical inverse). Both are symmetric in every way
/// the brief asks for: same file-targeting shape (create-if-absent, open, focus, leave a differently-
/// named primary alone and report it — R-L5-17/21), same change-report shape (capped at 20 instances,
/// overwritten-count always visible, silent when nothing changed — R-L5-13/14/22), one undoable action
/// each (R-L5-12/22), and — the one guardrail that is NOT negotiable — neither ever runs except from
/// an explicit user invocation (R-L5-23): no save hook, no open hook, no document-activation hook
/// anywhere near either method.
/// </summary>
public partial class WorkspaceViewModel
{
    /// <summary>Posts <see cref="TechnologyDivergenceReport"/>'s sentence, when it has one. The RULE
    /// and the wording live there, framework-free and therefore testable; what stays here is the
    /// decision to say it at this moment, and the two resolutions it needs — each half's own
    /// <c>TechRef</c> first, the workspace default only without one.</summary>
    private void ReportTechnologyDivergence(
        SchematicEditModel schematic, string schematicDir, LayoutEditorViewModel layoutVm)
    {
        if (TechnologyDivergenceReport.Describe(
                schematic,
                SchematicTechnology.Resolve(schematicDir, schematic.TechRef) is { Error: null, Path: { } p } ? p : null,
                layoutVm.ResolvedTechPath) is { } warning)
            Messages.Warning(warning);
    }

    // ── Update Layout from Schematic (§2/§2.1) ───────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(IsSchematicDocumentActive))]
    private void UpdateLayoutFromSchematic()
    {
        if (ResolveActiveDocumentForCommands() is SchematicDocument doc)
            RunLayoutUpdate(doc, onlyWBond: null);
    }

    /// <summary>
    /// The wBond parameter dialog's own <b>Update Layout</b> button (owner, 2026-08-17): the same command
    /// as far as the layout and the wires are concerned, but it touches <b>only this wBond</b> — every
    /// other component in the schematic is left exactly as the layout already has it.
    ///
    /// <para>Why the restriction is worth having its own entry point: a user editing a wBond's arrays
    /// wants to see the wires, not to have every instance in the layout re-resolved, re-placed and
    /// re-reported around them. The full command is one menu item away when that IS what they want.</para>
    ///
    /// <para>The document is found from the VIEW MODEL rather than from the active dockable: this is
    /// raised by a NON-MODAL dialog, so the user may well have clicked another tab since it opened, and
    /// "the active document" would then be the wrong schematic — or not a schematic at all.</para>
    /// </summary>
    internal void UpdateLayoutForWBond(SchematicViewModel schematic, EditableComponent comp)
    {
        var doc = _openDocsByPath.Values.OfType<SchematicDocument>().Concat(_scratchDocs)
            .FirstOrDefault(d => ReferenceEquals(d.ViewModel, schematic));

        if (doc is null)
        {
            Messages.Error("Update Layout: this schematic is no longer open.");
            return;
        }

        RunLayoutUpdate(doc, onlyWBond: comp);
    }

    /// <summary>
    /// brief-sdl-7 R-sdl7-8 — the Optimizer's Push has written an EM-verified best point into this schematic's VAR block
    /// (one undo step there); this runs Update Layout from Schematic as the menu does (one undo step in the layout,
    /// hand edits kept) and checks that the layout is now the geometry EM solved, by its EM cache key. A mismatch is said.
    /// </summary>
    /// <param name="emSetup">The EM setup that solved the verified point (the run's), so a cell with several setups is
    /// keyed by the one it was solved with; null resolves the cell's only setup.</param>
    internal string? UpdateLayoutAfterEmPush(SchematicViewModel schematic, string? expectedKey, string? emSetup = null)
    {
        if (!FindSchematicDocumentWithFrame(schematic, out var doc, out _) || doc.FilePath is not { } path)
            return "the layout was not updated: the schematic is not open from a file";
        RunLayoutUpdate(doc, onlyWBond: null);
        var sibling = CellFolder.SiblingView(path, ViewType.Schematic, ViewType.Layout);
        if (sibling.CellDir is not { } cellDir) return "layout updated; its geometry could not be checked";
        var layoutVm = GetOrCreateLayoutSession(Path.GetFullPath(sibling.TargetPath));
        string key;
        if (CircuitRF.Design.Layout.Em.ParametricEm.EmCapability.Resolve(cellDir, emSetup, Path.GetDirectoryName(path), out _) is { } target)
            key = CircuitRF.Design.Optimization.EmApply.KeyOfLayout(target, layoutVm.Model, layoutVm.Technology);
        else
        {
            // brief-sdl-10 D7 — a schematic placing EM components: each placement's geometry, its variant's or its cell's own.
            string layoutDir = Path.GetDirectoryName(Path.GetFullPath(sibling.TargetPath))!;
            var placed = CircuitRF.Design.Optimization.EmApply.PlacedKeys(layoutVm.Model, layoutDir);
            var nested = CircuitRF.Design.Optimization.EmApply.NestedEmComponents(layoutVm.Model, layoutDir);
            string notChecked = "";
            if (nested.Count > 0)
            {
                string sentence = CircuitRF.Design.Optimization.EmApply.UncheckedSentence(nested);
                Messages.Info("Optimizer: " + sentence, sibling.TargetPath);
                notChecked = $" ({nested.Count} nested EM component{(nested.Count == 1 ? "" : "s")} not checked)";
            }
            // brief-sdl-10 — nothing schematic-driven is placed: there is no geometry to compare, which is not a mismatch.
            if (placed.Count == 0) return "layout updated; it places no schematic-driven EM component, so there is no geometry to check" + notChecked;
            bool all = expectedKey is null || placed.All(k => expectedKey.Split('+').Contains(k, StringComparer.Ordinal));
            if (!all)
                Messages.Warning($"Optimizer: a placed EM component's geometry in the updated layout ({string.Join("+", placed)}) is not one " +
                                 $"EM verified ({expectedKey}); what is drawn was not solved.", sibling.TargetPath);
            return (all ? "layout updated: every placed EM component is the geometry EM verified" : "layout updated, but it is NOT the geometry EM verified") + notChecked;
        }
        bool same = expectedKey is null || expectedKey.Split('+').Contains(key, StringComparer.Ordinal);
        if (!same)
            Messages.Warning($"Optimizer: the updated layout's geometry {key} is not the one EM verified ({expectedKey}); what is drawn " +
                             "was not solved. Re-run the optimisation from these values, or simulate the analysis by EM.", sibling.TargetPath);
        return same ? $"layout updated to the geometry EM verified ({key})" : $"layout updated, but it is NOT the geometry EM verified";
    }

    /// <param name="onlyWBond">
    /// When non-null, ONLY this wBond component is written — the instance generator does not run at all.
    /// Null is the ordinary whole-schematic command.
    /// </param>
    /// <summary>
    /// The layout file was deleted on disk while its tab held unsaved edits: the same Save / Don't Save / Cancel
    /// closing the tab offers. Save writes the edits back to the file and the run updates THAT; Don't Save closes the
    /// tab and the run starts a new layout; Cancel runs nothing.
    /// </summary>
    private async Task AskThenRerunLayoutUpdate(SchematicDocument doc, EditableComponent? onlyWBond, string targetPath,
                                                Layout.LayoutDocument tab, Avalonia.Controls.Window owner)
    {
        var dlg = new Views.Dialogs.SaveChangesDialog(
            $"'{Path.GetFileName(targetPath)}' was deleted on disk, but its open tab has unsaved changes. " +
            "Save them before updating the layout?",
            title: "Unsaved Changes");
        await dlg.ShowDialog(owner);

        switch (dlg.Result)
        {
            case Views.Dialogs.SaveChangesResult.Save:
                await SaveSingleLayoutDocument(tab, owner);
                if (tab.IsDirty) return;   // the save was cancelled
                break;
            case Views.Dialogs.SaveChangesResult.DontSave:
                _factory.ForceCloseDockable(tab);
                DiscardLayoutSessionIfUnreferenced(targetPath);
                break;
            default:
                return;
        }
        RunLayoutUpdate(doc, onlyWBond);
    }

    /// <param name="resnap">brief-sdl-4 R-sdl4-2: linked parts to Re-snap, or null.</param>
    /// <param name="restoreRemoved">brief-sdl-4 R-sdl4-2: Restore Removed Parts.</param>
    private void RunLayoutUpdate(SchematicDocument doc, EditableComponent? onlyWBond,
                                 IReadOnlySet<string>? resnap = null, bool restoreRemoved = false)
    {
        if (doc.IsScratch)
        {
            Messages.Error("Update Layout from Schematic: save the schematic first — a scratch schematic has no cell to write into.");
            return;
        }

        string schematicPath = doc.FilePath!;
        string schematicDir  = Path.GetDirectoryName(schematicPath)!;
        string schematicName = Path.GetFileNameWithoutExtension(schematicPath);

        // A schematic in a cell's schematic/ folder writes that cell's layout/; one saved loose — at a
        // workspace's root, say — writes the layout beside it. Null cellDir is the loose case, which
        // has no .ccell and so no primary to maintain (CellFolder.SiblingView).
        var sibling          = CellFolder.SiblingView(schematicPath, ViewType.Schematic, ViewType.Layout);
        string? cellDir      = sibling.CellDir;
        string layoutDir     = sibling.TargetDir;
        string targetPath    = sibling.TargetPath;

        // R-L5-17: capture primacy BEFORE touching anything.
        var primaryBefore = cellDir is null ? null : CellFolder.ResolvePrimary(cellDir, ViewType.Layout);
        bool hadNoRealPrimary = primaryBefore?.State is not (PrimaryState.SoleFile or PrimaryState.NamedPresent);
        string? primaryBeforeName = primaryBefore?.ResolvedName;

        bool createdNewFile = !File.Exists(targetPath);

        // DESIGNER REPORT (round 12): the layout file deleted outside circuitRF while its tab was still open, and
        // every later run wrote into the OPEN copy — the old artwork and the ground vias it remembered placing, so
        // "deleted, not put back" survived the file being gone. The disk is what the designer changed, so the open
        // copy is the stale one. A clean one is closed without asking — the designer deleted the file, so there is
        // nothing of theirs to lose (owner, 2026-10-02). One with unsaved edits is the only copy of them, so it is
        // offered Save / Don't Save / Cancel exactly as closing its tab would be, and the run then carries on.
        if (createdNewFile && _layoutRegistry.TryGet(Path.GetFullPath(targetPath), out var staleSession) && staleSession is not null)
        {
            if (staleSession.IsDirty)
            {
                if (_openDocsByPath.GetValueOrDefault(targetPath) is Layout.LayoutDocument dirtyTab
                    && ResolveOwner(null) is { } owner)
                {
                    _ = AskThenRerunLayoutUpdate(doc, onlyWBond, targetPath, dirtyTab, owner);
                    return;
                }
                Messages.Error(
                    $"Update Layout from Schematic: '{Path.GetFileName(targetPath)}' is open with unsaved changes but " +
                    "no longer exists on disk. Save it to keep those changes, or close it without saving to start a " +
                    "new layout — then run Update Layout again.", targetPath);
                return;
            }
            if (_openDocsByPath.TryGetValue(targetPath, out var staleTab)) _factory.ForceCloseDockable(staleTab);
            DiscardLayoutSessionIfUnreferenced(targetPath);
        }

        if (createdNewFile)
        {
            Directory.CreateDirectory(layoutDir);
            // Designer report (round 15): a schematic that names its own technology — Create Schematic from Artwork
            // writes the artwork's — had its new layout drawn on the workspace default, and the divergence warning
            // fired on the very first run. The new layout takes the schematic's technology instead.
            string? techRef = doc.ViewModel.EditModel.TechRef is { Length: > 0 }
                              && SchematicTechnology.Resolve(doc.ViewModel.EditModel) is { Error: null, Source: SchematicTechSource.DocumentRef, Path: { } schTech }
                ? SchematicTechnology.StoredRef(schTech, layoutDir) : null;
            var techRes = ResolveTechFor(techRef, targetPath);
            var seedModel = new LayoutView
            {
                TechRef      = techRef,
                DbuPerMicron = LayoutUnits.DefaultDbuPerMicron,
                DisplayUnit  = PreferredUnits.Length ?? techRes.Tech?.DefaultDisplayUnit ?? LayoutUnit.Um,
                SnapDbu      = techRes.Tech?.DefaultSnapDbu ?? 1000,
                AngleMode    = AngleMode.AnyAngle,
            };
            LayoutPersistence.SaveToFile(targetPath, seedModel);
            _factory.ProjectTreeTool?.Refresh();
        }

        // Asked BEFORE opening it: a layout already on screen has a zoom the user chose, and this
        // command must leave it alone (see the reveal below).
        bool layoutWasOpen = _openDocsByPath.ContainsKey(targetPath);

        // R-L5-16: open it and make it the active document — no prompt, whether created or pre-existing.
        OpenOrActivateLayout(targetPath);
        var layoutVm = GetOrCreateLayoutSession(targetPath);

        // OWNER REPORT (2026-09-15): three kit cells written into a layout and only one of them
        // visible. All three were there and all three resolved — they were at x = 0, 10 mm and 20 mm,
        // forty cell-widths apart, because the generator's placement pitch was a fixed 10 mm. That is
        // fixed at its source (SchematicLayoutPlanner.GridPitchDbu), and this is the other half:
        // **an instance is the one thing a user cannot find by looking.** It lands where the command
        // puts it, not where they clicked, so saying where it went is part of writing it.
        //
        // Two cases, and they are different sentences. Instances added: bring THOSE on screen — on a
        // large board that walks the camera to the new part instead of re-framing work in progress.
        // Nothing added but the layout was empty: fit it, which is the wBond case, where the only
        // content is an overlay of wires and there is no instance region to speak of. An empty layout
        // is framed by LayoutViewport.Default on 200 of its own SNAP STEPS — on this MMIC starter
        // technology's 5 DBU snap, one micrometre across the whole canvas — so leaving the camera
        // there shows nothing whatever was written.
        bool layoutWasEmpty = layoutVm.Model.Shapes.Count == 0 && layoutVm.Model.Instances.Count == 0;
        var addedRegion = Bbox.Empty;

        // The INSTANCE half is skipped entirely for a wBond-only update: nothing else in the schematic
        // is re-resolved, so nothing else can move, be re-parameterised, or be reported.
        if (onlyWBond is null)
        {
            if (layoutVm.WorkspaceRootDir is not { Length: > 0 } workspaceRoot)
            {
                Messages.Error("Update Layout from Schematic: no workspace is open — generated PCell cells need a workspace to live in.");
                return;
            }

            // The two halves of one cell can be on DIFFERENT technologies, and until now nothing said
            // so — see ReportTechnologyDivergence.
            ReportTechnologyDivergence(doc.ViewModel.EditModel, schematicDir, layoutVm);

            var prefs = CircuitRF.Ui.Theming.AppPreferencesIo.Load();
            var result = SchematicToLayoutGenerator.Run(
                doc.ViewModel.EditModel, layoutVm.Model, schematicDir, workspaceRoot, layoutDir,
                layoutVm.Technology, layoutVm.ResolvedTechPath, this, targetLayoutPath: targetPath,
                linkOrientation: prefs.LinkSchematicLayoutOrientation ?? true,
                pourMarginHeights: ReadGroundPourMarginHeights(Path.Combine(workspaceRoot, ".cws")),
                connectParts: prefs.ConnectPartsOnUpdateLayout ?? true,
                resnap: resnap, restoreRemoved: restoreRemoved);

            if (result.Command is not null)
                layoutVm.Execute(result.Command);
            if (result.OrientationLinksRecorded)
                layoutVm.MarkBookkeepingDirty();

            ReportGenerationResult(result.Command, result.Lines, result.NoLayoutWarnings,
                result.AddedCount, result.UpdatedCount, result.UnchangedCount, result.RemovedCount,
                result.OverwrittenParameterCount, "Update Layout from Schematic",
                deleted: result.DeletedCount,
                select: ids =>
                {
                    layoutVm.SelectLayoutDevices(ids);
                    layoutVm.SelectSchematicDevices(ids);
                });

            addedRegion = result.AddedRegion;

            // R-dfr22-3-5: the guide to which part goes where — on after every run, from the schematic just used.
            layoutVm.ShowRatsnestFrom(CircuitRF.Design.Layout.Pdn.PdnSchematicNets.Of(doc.ViewModel.EditModel, schematicPath));
            OnPropertyChanged(nameof(IsRatsnestShown));

            // Designer feedback round 11: the ground vias and the pour, drawn by the run itself (inside its command).
            foreach (var line in SchematicLayoutPlanner.GroundArtworkReport(result.GroundArtwork, layoutVm.Model,
                                                                                layoutVm.DisplayUnit))
                Messages.Post(line.Severity == SchematicLayoutPlanner.ReportSeverity.Warning
                                  ? MessageLevel.Warning : MessageLevel.Info, line.Text);

            // brief-sdl-5 R-sdl5-2b: Create or update EM setup (Settings, off by default). Files, not layout edits, so it
            // runs after the command and is not part of its undo.
            if (prefs.EmSetupOnUpdateLayout == true && CurrentWorkspacePath is { } cws)
            {
                try
                {
                    var em = EmSetupFromSchematic.Run(doc.ViewModel.EditModel, cws, targetPath,
                                                      cellDir is not null ? Path.GetFileName(cellDir) : schematicName,
                                                      isOpen: path => _openDocsByPath.ContainsKey(path));
                    foreach (var line in em.Lines)
                        Messages.Post(line.Severity == SchematicLayoutPlanner.ReportSeverity.Warning
                                          ? MessageLevel.Warning : MessageLevel.Info, line.Text, em.Written.FirstOrDefault());
                    if (em.Written.Count > 0) _factory.ProjectTreeTool?.Refresh();
                }
                catch (Exception ex)
                {
                    Messages.Error($"Update Layout from Schematic: the EM setup could not be written: {ex.Message}");
                }
            }
        }

        SeedWBondSidecar(doc.ViewModel.EditModel, cellDir ?? layoutDir, schematicName, layoutVm, onlyWBond,
                         looseDir: cellDir is null ? layoutDir : null);

        // …and now say where it went. Harmless if the canvas has not been laid out yet — neither zoom
        // does anything without valid bounds, and the canvas's own initial fit then runs against a
        // model that is by this point populated.
        //
        // Field report (2026-09-22): going schematic -> layout with Update Layout re-zoomed a layout
        // that was already open, so the user's working zoom was lost on every round trip. An OPEN
        // layout keeps its zoom and is only panned, and only when what was added is off screen; a
        // layout this command just opened has no zoom of its own yet and is framed as before.
        if (!addedRegion.IsEmpty && layoutWasOpen)
            layoutVm.RequestRevealRegion(addedRegion);
        else if (!addedRegion.IsEmpty)
            layoutVm.RequestZoomToRegion(addedRegion);
        else if (layoutWasEmpty
                 && (layoutVm.Model.Shapes.Count > 0 || layoutVm.Model.Instances.Count > 0)
                 && _openDocsByPath.GetValueOrDefault(targetPath) is Layout.LayoutDocument filled)
            filled.RequestZoomToFit();

        // R-L5-17: primacy — new file with no prior real primary becomes primary automatically
        // (CellFolder's own SoleFile branch handles the common case for free); only the ambiguous
        // multi-file/no-named-primary case needs an explicit .ccell write. A differently-named primary
        // is left untouched and reported.
        if (createdNewFile && cellDir is not null)
        {
            if (hadNoRealPrimary)
            {
                var afterCreate = CellFolder.ResolvePrimary(cellDir, ViewType.Layout);
                if (afterCreate.State is not (PrimaryState.SoleFile or PrimaryState.NamedPresent))
                    SetPrimaryLayout(cellDir, Path.GetFileName(targetPath));
            }
            else
            {
                Messages.Warning($"'{primaryBeforeName}' remains this cell's primary layout — '{Path.GetFileName(targetPath)}' was written but not made primary.");
            }
        }
    }

    /// <summary>
    /// wbond.md §9.5/WB41 — the wBond half of Update Layout from Schematic.
    ///
    /// <para>A wBond has no layout view to place, so the generator above emits nothing for it (WB23: no
    /// wire enters a <c>.clay</c>). Its wires are the CELL's own <c>.wBond</c> sidecar instead, which is
    /// the same file <see cref="WBondCell"/> already loads for any cell that has one — so writing it
    /// here is what makes both halves of the owner's report work: the wires appear after Update Layout
    /// from Schematic, and they appear again every later time that <c>.clay</c> is opened.</para>
    ///
    /// <para><b>The session has to be told, not just the disk.</b> The layout document is already open
    /// by this point — created moments ago by the branch above, or long since — and a session built
    /// before the sidecar existed has no wire overlay on it. Attaching here is what puts the wires on
    /// screen now rather than on the next reopen.</para>
    /// </summary>
    /// <param name="looseDir">The folder a LOOSE schematic and its layout share, or null in a cell
    /// folder — see <see cref="WBondCellSeeding.Seed"/>.</param>
    private void SeedWBondSidecar(SchematicEditModel model, string cellDir, string cellName,
                                  LayoutEditorViewModel layoutVm, EditableComponent? only = null,
                                  string? looseDir = null)
    {
        // The LIVE design when this cell's layout is already open with wires on it. Passing it is what
        // makes the merge correct rather than merely visible: an open editor holds its own design object
        // and writes it back on save, so merging through the file would change nothing on screen and be
        // overwritten moments later (owner, 2026-08-17, with the workspace attached — the `.wBond` held
        // G1 and G2 while the layout showed only G1).
        //
        // One undo step on the open layout's wires, recorded BEFORE the merge: it adds, reshapes and
        // (since 2026-10-05) deletes arrays, and ⌘Z in the layout has to be able to put them back.
        bool undoPoint = layoutVm.BeginExternalWireEdit();
        var seeded = WBondCellSeeding.Seed(model, cellDir, cellName, only, layoutVm.WireDesign, looseDir);

        // Before the messages, so a repaint is not waiting behind a message sink.
        layoutVm.EndExternalWireEdit(undoPoint, seeded.LiveDesignChanged);
        if (seeded.Outcome == WBondCellSeeding.Outcome.NoWBond) return;

        foreach (string line in seeded.Messages)
        {
            // The written file rides along on the success line so the Messages pane's own reveal
            // affordance points at it — the same shape every other "wrote a file" report here uses.
            // A MERGE is an ordinary success too (an array the schematic added arrived in the layout,
            // and nothing already drawn was touched); the lines it emits about what could NOT be
            // resolved are the ones that read as warnings, and they are worded to say so.
            if (seeded.Outcome is WBondCellSeeding.Outcome.Created or WBondCellSeeding.Outcome.Merged)
                Messages.Success(line, seeded.Path);
            else Messages.Warning(line);
        }

        if (!seeded.HasSidecar) return;

        // Already attached (this cell was opened after the sidecar existed) — nothing to do, and
        // re-attaching would replace the live editor the user may have unsaved wire edits in.
        if (layoutVm.WireDesign is not null) return;

        if (WBondCellAttach.TryAttach(layoutVm, layoutVm.CurrentLayoutPath, m => Messages.Warning(m)))
        {
            layoutVm.AssemblyRules = ResolveWorkspaceAssemblyRules(layoutVm.CurrentLayoutPath!);
            _factory.WBondProfileTool?.SetActiveLayout(layoutVm);
            _factory.WBondInductanceTool?.SetActiveLayout(layoutVm);
        }

        // §10.1's two panels, shown the FIRST time a cell's wires reach its layout — and only then
        // (owner, 2026-08-17). Someone who has just generated wires has no reason to know two panels
        // exist, and the layout toolbar's own P/A buttons are how they are reached from then on. A
        // re-run deliberately leaves the arrangement exactly as the user has since set it: nothing is
        // more irritating than a command that re-opens a panel you closed on purpose.
        //
        // ARRANGED, not merely opened, the first time this installation ever needs them (owner,
        // 2026-08-17) — see ShowWBondPanels, which transcribes the owner's own placement for the two
        // of them and leaves everything else in the workspace alone.
        if (seeded.Outcome == WBondCellSeeding.Outcome.Created) ShowWBondPanelsOnNewWires();

        _factory.ProjectTreeTool?.Refresh();
    }

    // ── Update Schematic from Layout (§3A) ───────────────────────────────────────────────────────

    /// <summary>
    /// Set by the shell's code-behind to the same "generate a symbol?" prompt the schematic canvas
    /// already shows (<c>SchematicView.ShowAutoGenPromptAsync</c>) — a dialog needs a Window, which this
    /// view model deliberately does not have. Null headless, where nothing is generated and the empty
    /// placeholder is reported instead of being left to speak for itself.
    /// </summary>
    public Func<string, Task<bool>>? AutoGenSymbolPrompt { get; set; }

    /// <summary>Design ▸ Draw Ground Pour: the plane the active layout's microstrip lines return through, drawn as
    /// copper where the lines are now (designer feedback round 10; <see cref="LayoutEditorViewModel.DrawGroundPour"/>).</summary>
    /// <summary>Design ▸ Draw Wirebond: the active layout's wire tool, armed (<see cref="LayoutEditorViewModel.ArmWireDraw"/>);
    /// in a 3D editor, exactly 3D ▸ Draw ▸ Wire, offered here too for someone who looks for it where a layout has it.</summary>
    [RelayCommand(CanExecute = nameof(CanDrawWirebond))]
    private void DrawWirebond()
    {
        if (ResolveActiveDocumentForCommands() is LayoutDocument layout) layout.ActiveViewModel.ArmWireDraw();
        else ThreeDDraw(nameof(CircuitRF.Ui.ThreeD.Tools.C3dToolKind.Wire));
    }

    private bool CanDrawWirebond() => IsLayoutDocumentActive() || HasActiveC3dEditor();

    [RelayCommand(CanExecute = nameof(IsLayoutDocumentActive))]
    private void DrawGroundPour() => ActiveLayoutDocument?.ActiveViewModel.DrawGroundPour();

    /// <summary>Edit ▸ Flip to Other Side (brief-bsp-2): the active layout's selection to the other face of the board —
    /// <see cref="LayoutEditorViewModel.FlipSelection"/>, which says why when it refuses.</summary>
    [RelayCommand(CanExecute = nameof(IsLayoutDocumentActive))]
    private void FlipLayoutSelection() => ActiveLayoutDocument?.ActiveViewModel.FlipSelection();

    /// <summary>Edit ▸ Bring to Front: the active layout's selected placements over the others.</summary>
    [RelayCommand(CanExecute = nameof(IsLayoutDocumentActive))]
    private void BringLayoutSelectionToFront() => ActiveLayoutDocument?.ActiveViewModel.BringSelectionToFront();

    /// <summary>Edit ▸ Send to Back: the active layout's selected placements under the others.</summary>
    [RelayCommand(CanExecute = nameof(IsLayoutDocumentActive))]
    private void SendLayoutSelectionToBack() => ActiveLayoutDocument?.ActiveViewModel.SendSelectionToBack();

    /// <summary>View ▸ Show Ratsnest (R-dfr22-3-5): the active layout's guide lines between pins that share a net and
    /// are not yet joined by copper, on or off. An overlay — nothing is drawn into the layout.</summary>
    [RelayCommand(CanExecute = nameof(IsLayoutDocumentActive))]
    private void ToggleRatsnest()
    {
        if (ActiveLayoutDocument?.ActiveViewModel is not { } vm) return;
        vm.ShowRatsnest = !vm.ShowRatsnest;
        OnPropertyChanged(nameof(IsRatsnestShown));
    }

    /// <summary>Edit ▸ Select Locked Items: whether clicks, drag boxes and Select All pick up locked shapes, parts and
    /// wires. One value for every layout this session (<see cref="LockedSelection"/>); the toolbar padlock is the same.</summary>
    [RelayCommand]
    private void ToggleSelectLockedItems() => LockedSelection.Selectable = !LockedSelection.Selectable;

    /// <summary>The menu item's check.</summary>
    public bool IsSelectLockedItems => LockedSelection.Selectable;

    /// <summary>Called by the window when the value changed anywhere (the menu, a layout's toolbar).</summary>
    public void RaiseSelectLockedItems() => OnPropertyChanged(nameof(IsSelectLockedItems));

    /// <summary>Whether the active layout shows its ratsnest — the menu item's check.</summary>
    public bool IsRatsnestShown => ActiveLayoutDocument?.ActiveViewModel.ShowRatsnest == true;

    /// <summary>The ground pour's margin this workspace records (R-dfr22-3-4), or the planner's default.</summary>
    internal double GroundPourMarginHeights => ReadGroundPourMarginHeights(CurrentWorkspacePath);

    /// <summary>The <c>.cws</c>'s <c>GroundPourMarginHeights</c>, or the default where it states none or cannot be
    /// read. Static so the layout editor's Draw Ground Pour reads the same file the same way.</summary>
    internal static double ReadGroundPourMarginHeights(string? cwsPath)
    {
        try
        {
            if (cwsPath is { Length: > 0 } && File.Exists(cwsPath)
                && WorkspacePersistence.LoadFromFile(cwsPath).GroundPourMarginHeights is { } h && h >= 0 && double.IsFinite(h))
                return h;
        }
        catch { }   // a .cws we cannot read is the workspace's problem, not the pour's
        return CircuitRF.Design.Layout.PCells.GroundPourPlanner.DefaultMarginHeights;
    }

    /// <summary>
    /// Design ▸ Ground Pour Margin… (R-dfr22-3-4): sets how far the pour Update Layout and Draw Ground Pour draw reaches
    /// beyond what it covers, in substrate heights, and records it in the <c>.cws</c> straight away — the next run
    /// reads it, and re-running updates only the pour it drew last time.
    /// </summary>
    /// <summary>
    /// brief-sdl-6 D3 — Layout ▸ Clear EM Cache: removes every EM result the workspace keeps for schematics simulated by EM
    /// of their own layout (<c>results/em-cache/</c>). Nothing else is touched; the next run solves what it needs again.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasWorkspaceOpen))]
    private void ClearEmCache()
    {
        if (CurrentWorkspacePath is not { } cwsPath || Path.GetDirectoryName(cwsPath) is not { } ws) return;
        int held = CircuitRF.Design.Layout.Em.ParametricEm.EmCellCache.Count(ws);
        int removed = CircuitRF.Design.Layout.Em.ParametricEm.EmCellCache.Clear(ws);
        Messages.Info(removed == 0
            ? "The EM cache is empty."
            : $"Cleared the EM cache: {held} EM result{(held == 1 ? "" : "s")} removed. The next run by EM solves what it needs again.");
    }

    [RelayCommand(CanExecute = nameof(HasWorkspaceOpen))]
    private async Task SetGroundPourMargin(Avalonia.Controls.Window? owner)
    {
        if (CurrentWorkspacePath is not { } cwsPath || ResolveOwner(owner) is not { } window) return;
        double current = GroundPourMarginHeights;
        if (await Views.Dialogs.GroundPourMarginDialog.AskAsync(window, current) is not { } chosen || chosen == current) return;
        try
        {
            var cws = TryLoadCws(cwsPath);
            cws.GroundPourMarginHeights =
                chosen == CircuitRF.Design.Layout.PCells.GroundPourPlanner.DefaultMarginHeights ? null : chosen;
            if (!WorkspacePersistence.SaveToFileAtomic(cwsPath, cws))
            {
                Messages.Info("This workspace is read-only on this machine, so the ground pour margin was not recorded.");
                return;
            }
            Messages.Info($"Ground pour margin set to {chosen:0.##} substrate heights. Update Layout from Schematic and " +
                          "Design ▸ Draw Ground Pour redraw the pour they drew with it.");
        }
        catch (Exception ex)
        {
            Messages.Warning($"The ground pour margin could not be recorded: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(IsLayoutDocumentActive))]
    private async Task UpdateSchematicFromLayout()
    {
        if (ResolveActiveDocumentForCommands() is not LayoutDocument doc) return;

        if (doc.FilePath is not { Length: > 0 } layoutPath)
        {
            Messages.Error("Update Schematic from Layout: save the layout first — a scratch layout has no cell to write into.");
            return;
        }

        string layoutDir     = Path.GetDirectoryName(layoutPath)!;

        // The target, made empty when the cell has none, and the primary as it was before: SchematicFromLayout's, which
        // `circuitrf new schematic --from-layout` runs too.
        var target           = SchematicFromLayout.PrepareTarget(layoutPath);
        string? cellDir      = target.CellDir;
        string schematicDir  = target.Dir;
        string targetPath    = target.Path;
        if (target.Created) _factory.ProjectTreeTool?.Refresh();

        OpenOrActivateSchematic(targetPath);
        var schematicVm = GetOrCreateSession(targetPath);

        var layoutVm = GetOrCreateLayoutSession(layoutPath);
        var result = LayoutToSchematicGenerator.Run(layoutVm.Model, schematicVm.EditModel, layoutDir, layoutVm.Technology,
                                                    layoutChanged: layoutVm.MarkBookkeepingDirty);

        if (result.Command is not null)
            schematicVm.Execute(result.Command);
        // The link lives on the LAYOUT's instances, and this command's undoable edit is on the
        // schematic — so the layout has to be told it has something to save.
        if (result.OrientationLinksRecorded)
            layoutVm.MarkBookkeepingDirty();

        ReportGenerationResult(result.Command, result.Lines, [],
            result.CreatedCount, result.UpdatedCount, result.UnchangedCount, 0,
            result.OverwrittenParameterCount, "Update Schematic from Layout", overwrittenNoun: "schematic edits");

        // Designer feedback round 21: an imported board is ARTWORK — copper, no placed parts — and the walk above
        // reads placed parts only, so on such a board this command did nothing and said nothing. With nothing placed
        // and nothing drawn yet, the artwork is read as a circuit (the recognition Create ▸ Schematic from Artwork
        // runs, at its defaults) and drawn into this schematic as one undoable edit. A schematic the user has drawn is
        // never touched: there, the copper between the placed parts is reported with the command that models it.
        bool walkedNothing = result.Command is null && result.CreatedCount + result.UpdatedCount + result.UnchangedCount == 0;
        int artworkCopper = TopLevelConductorShapes(layoutVm);
        if (walkedNothing && artworkCopper > 0 && RecognitionTarget.IsEmptyDrawing(schematicVm.EditModel))
            await DrawArtworkIntoSchematic(layoutPath, layoutVm, schematicVm, schematicDir);
        else if (!walkedNothing && artworkCopper > 0 && schematicVm.EditModel.ArtworkSource is null)
            Messages.Info($"Update Schematic from Layout: {artworkCopper} copper shape{(artworkCopper == 1 ? "" : "s")} outside the placed " +
                          "parts — traces, pours and vias — are not modelled by this command, which places and updates parts. " +
                          "Design ▸ Create ▸ Schematic from Artwork… reads them as lines and vias, with the placed parts' kinds " +
                          "and values taken from this schematic.");

        await OfferSymbolsForPlacedCells(result.CellsWithoutSymbols);

        // §9.6/WB42 — the WIRE layer, which this command had no knowledge of at all (owner,
        // 2026-08-17: "if I change loop height in layout editor, the component in the schematic is not
        // updated. Even if I use Update Schematic from Layout"). Separate from the instance walk above
        // because it is a separate layer: LayoutToSchematicGenerator reads LayoutInstances, and no wire
        // is ever one of those (WB23 — no wire enters a .clay).
        //
        // The LIVE design, not the file on disk, so an unsaved wire edit reconciles too — matching the
        // instance half, which reads layoutVm.Model rather than re-reading the .clay.
        var wires = WBondSchematicReconcile.Run(schematicVm.EditModel, layoutVm.WireDesign);
        if (wires.Command is not null) schematicVm.Execute(wires.Command);

        foreach (string line in wires.Messages)
        {
            if (wires.ArraysMoved) Messages.Warning(line);
            else Messages.Success(line);
        }

        if (target.Created && cellDir is not null)
        {
            if (SchematicFromLayout.AdoptAsPrimary(target)) _factory.ProjectTreeTool?.Refresh();
            else if (!target.HadNoRealPrimary)
                Messages.Warning($"'{target.PrimaryBeforeName}' remains this cell's primary schematic — '{Path.GetFileName(targetPath)}' was written but not made primary.");
        }
    }

    /// <summary>The layout's own copper — shapes and vias on a conductor of its stackup, outside any placed cell.</summary>
    private static int TopLevelConductorShapes(LayoutEditorViewModel layoutVm)
    {
        if (layoutVm.Technology?.Stackup is not { } stackup) return 0;
        var copper = stackup.Layers.Where(l => l.Kind == StackupKind.Conductor)
                                   .SelectMany(l => l.DrawingLayers).ToHashSet();
        return copper.Count == 0 ? 0 : layoutVm.Model.Shapes.Count(s => copper.Contains(s.Layer));
    }

    /// <summary>
    /// Update Schematic from Layout on artwork with nothing placed (designer feedback round 21): the saved layout's
    /// artwork read as a circuit — <see cref="ArtworkRecognition.Draw"/>, the recognition Create ▸ Schematic from
    /// Artwork runs, at its defaults — and put into the open, empty schematic as one undoable edit. The report goes to
    /// Messages exactly as that command's does; a refusal says why nothing was drawn.
    /// </summary>
    private async Task DrawArtworkIntoSchematic(string layoutPath, LayoutEditorViewModel layoutVm,
                                                SchematicViewModel schematicVm, string schematicDir)
    {
        const string label = "Update Schematic from Layout";
        if (layoutVm.IsDirty)
            Messages.Warning($"{label} reads the saved layout's artwork; save it to include the edits made since.");

        var options = new RecognitionRunOptions
        {
            Emit = new RecognitionEmitOptions
            {
                ArtworkSides = CircuitRF.Ui.Theming.AppPreferencesIo.Load().LinkSchematicLayoutOrientation ?? true,
                // As on the board, Create's default (brief-dfr22-2): this path only ever draws into an EMPTY schematic,
                // so no part already in it can be moved.
                Arrange = ArtworkArrange.Board,
            },
        };
        RecognitionRun run;
        try
        {
            run = await Task.Run(() => ArtworkRecognition.Draw(ArtworkRecognitionRunner.Instance.Load(layoutPath), schematicDir, options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Messages.Error($"{label}: the layout could not be read: {ex.Message}");
            return;
        }

        if (run.Schematic is not { } drawn)
        {
            Messages.Warning($"{label}: the layout has no placed parts, and its artwork could not be read as a circuit: {run.Refusal}");
            return;
        }
        // Read off the editor's thread: the schematic may have gained content meanwhile, and is then left alone.
        if (!RecognitionTarget.IsEmptyDrawing(schematicVm.EditModel))
        {
            Messages.Warning($"{label}: the schematic was drawn in while the artwork was being read, so nothing was added to it.");
            return;
        }

        schematicVm.Execute(new FillEmptySchematicCommand(schematicVm.EditModel, drawn, "Update Schematic from Layout (artwork)"));
        foreach (var finding in run.Report.Findings)
        {
            var items = finding.Anchors
                .Select(a => new MessageItem(CreateSchematicFromArtworkViewModel.AnchorText(run.Result.Parts, a),
                                             () => ProbeArtworkAt(layoutPath, a)))
                .ToList();
            if (items.Count > 0) Messages.PostItems(MessageLevel.Info, $"{label}: {finding.Sentence}", items, null);
            else Messages.Post(MessageLevel.Info, $"{label}: {finding.Sentence}");
        }
        int lines = drawn.Components.Count(c => c.FromArtwork && LineTypeSwap.IsLineKind(c.Symbol));
        int parts = drawn.Components.Count(c => c.FromArtwork) - lines;
        Messages.Success($"{label}: the layout has no placed parts, so its artwork was read as a circuit and drawn into the " +
                         $"schematic — {lines} line element{(lines == 1 ? "" : "s")} and {parts} other component{(parts == 1 ? "" : "s")}. " +
                         "Undo takes it back off.");
    }

    /// <summary>
    /// Owner, 2026-08-17: an instance this command placed "does not render the pins" — because the cell
    /// it names has no symbol, so it draws as a bare placeholder.
    ///
    /// <para><b>This is the offer the Library palette already makes, arriving at the same cell by a
    /// different route.</b> Dropping a symbol-less cell from the palette asks "a symbol for X has not
    /// been created. Do you want one to be auto-generated?"; the same cell reaching the schematic
    /// through Update Schematic from Layout used to place silently and leave the user with a blank box.
    /// Asked ONCE for the whole run rather than per cell — this command places many instances at a time,
    /// and a prompt per cell would be a queue of dialogs where the palette has a single click.</para>
    ///
    /// <para><b>The pin count comes from <see cref="CellPortCount"/>, not from <c>.ccell NumPorts</c>
    /// alone.</b> Nothing derives that field, so a cell whose schematic the user drew with N pins — and
    /// whose cell editor they never opened — declares zero, and the fixed fallback of 2 would generate a
    /// two-pin symbol for it. Reading the cell's own schematic is what makes the generated symbol match
    /// the cell it stands for.</para>
    /// </summary>
    internal async Task OfferSymbolsForPlacedCells(IReadOnlyList<string> cellDirs)
    {
        if (cellDirs.Count == 0) return;

        var names = cellDirs.Select(d => Path.GetFileName(d)).ToList();
        string subject = names.Count == 1
            ? $"A symbol for \"{names[0]}\" has not been created"
            : $"{names.Count} cells placed from this layout have no symbol ({string.Join(", ", names)})";

        // Declined, or no host window to ask through (headless). Either way the instances ARE on the
        // schematic and the user has to be told why they look empty — the whole defect being fixed here
        // is that this case said nothing at all.
        bool generate = AutoGenSymbolPrompt is { } prompt
                     && await prompt($"{subject}. Do you want one to be auto-generated? Without a symbol " +
                                     "the instance draws as an empty box with no pins.");
        if (!generate)
        {
            Messages.Warning(names.Count == 1
                ? $"\"{names[0]}\" was placed without a symbol — it draws as an empty box with no pins until one exists."
                : $"{names.Count} instances were placed without symbols — they draw as empty boxes with no pins until symbols exist.");
            return;
        }

        foreach (string cellDir in cellDirs)
        {
            try
            {
                string cellName = Path.GetFileName(cellDir);
                var sym = AutoSymbolGenerator.Generate(cellName, CellPortCount.Resolve(cellDir));
                string symDir = CellFolder.SubFolderPath(cellDir, ViewType.Symbol);
                Directory.CreateDirectory(symDir);
                string path = Path.Combine(symDir, cellName + CellFolder.ViewExtension(ViewType.Symbol));
                SymbolPersistence.SaveToFile(path, sym);

                // Through the SAME handler the palette's own auto-generation calls, not a second copy
                // of it: the placed component was already drawn against the absence of this file, so it
                // keeps rendering the placeholder until the resolver cache is dropped and every open
                // schematic rebuilds. Getting that wrong looks exactly like the symbol not being there.
                OnCellSymbolAutoGenerated(cellDir);
                Messages.Success($"Generated a {sym.Pins.Count}-pin symbol for \"{cellName}\".", path);
            }
            catch (Exception ex)
            {
                Messages.Error($"Could not generate a symbol for \"{Path.GetFileName(cellDir)}\": {ex.Message}");
            }
        }
    }

    // ── Shared file-primacy helpers (mirrors MakePrimary's own .ccell write) ────────────────────────

    private void SetPrimaryLayout(string cellDir, string fileName) => SetPrimary(cellDir, ccell => ccell.PrimaryLayout = fileName);

    private void SetPrimary(string cellDir, Action<CcellFile> apply)
    {
        string ccellPath = Path.Combine(cellDir, CellFolder.CcellFileName);
        if (!File.Exists(ccellPath)) return;
        try
        {
            var ccell = CellPersistence.LoadFromFile(ccellPath);
            apply(ccell);
            CellPersistence.SaveToFile(ccellPath, ccell);
            _factory.ProjectTreeTool?.Refresh();
        }
        catch (Exception ex)
        {
            Messages.Error($"Could not set primary view: {ex.Message}");
        }
    }

    // ── Shared change report (R-L5-13/14/22) ─────────────────────────────────────────────────────

    /// <summary>
    /// R-L5-13: one line per INSTANCE (grouped — an instance's several changed parameters share one
    /// group), capped at <paramref name="cap"/> instances, with a trailing summary that keeps the
    /// overwritten-parameter count visible even when details are truncated. R-L5-14: posts NOTHING
    /// (not even a summary) when <paramref name="command"/> is null AND there is nothing else to say.
    /// Shared verbatim by both directions (R-L5-22: "same cap, same silence, same single undoable
    /// action").
    /// </summary>
    private void ReportGenerationResult(
        Commands.IUiCommand? command,
        IReadOnlyList<SchematicLayoutPlanner.ReportLine> lines,
        IReadOnlyList<string> extraWarnings,
        int addedOrCreated, int updated, int unchanged, int removed, int overwrittenParamCount,
        string commandLabel, int cap = 20, string overwrittenNoun = "layout edits", int deleted = 0,
        Action<IReadOnlyList<string>>? select = null)
    {
        foreach (var w in extraWarnings) Messages.Warning(w);

        // brief-sdl-3 R-sdl3-2: the connected-placement lines go out grouped by kind — loop gaps, unjoined
        // connections, overlaps, footprint notes — one expandable message per kind, so a large design's report is
        // readable. A double-click on a line selects the parts it names in the layout and, when it is open, the
        // schematic (the LVS cross-probe's own selection). Posted whether or not anything changed, as the run-level
        // lines below are: a re-run that moves nothing still has a loop that does not close.
        foreach (var group in SchematicLayoutPlanner.GroupConnectionReport(lines))
        {
            var items = group.Lines
                .Select(l => new MessageItem(l.Text, select is null || l.Ids.Count == 0 ? null : () => select(l.Ids)))
                .ToList();
            Messages.PostItems(group.Severity == SchematicLayoutPlanner.ReportSeverity.Warning
                                   ? MessageLevel.Warning : MessageLevel.Info,
                               $"{commandLabel}: {group.Heading}", items);
        }
        lines = lines.Where(l => l.Kind == SchematicLayoutPlanner.ReportKind.General).ToList();

        // brief-footprint-6 R-fp6-1b/1c: a line with no instance name is about the RUN — an aggregate
        // count, or the closing statement of what the command did and did not do — and is posted
        // whether or not anything changed. The case that needs it is a board of hand-placed land
        // patterns, where Update Schematic from Layout correctly creates NOTHING: a command that then
        // says nothing at all is indistinguishable from a command that is broken.
        foreach (var line in lines)
            if (string.IsNullOrEmpty(line.InstanceName))
                Messages.Post(line.Severity == SchematicLayoutPlanner.ReportSeverity.Warning
                                  ? MessageLevel.Warning : MessageLevel.Info, line.Text);

        if (command is null)
            return; // R-L5-14 — nothing changed, say nothing (the extra warnings above, if any, are a
                     // separate, persistent concern and are not silenced by "nothing changed this run").

        var byInstance = lines
            .Where(l => !string.IsNullOrEmpty(l.InstanceName))
            .GroupBy(l => l.InstanceName)
            .ToList();

        int shown = Math.Min(cap, byInstance.Count);
        for (int i = 0; i < shown; i++)
            foreach (var line in byInstance[i])
                Messages.Post(line.Severity == SchematicLayoutPlanner.ReportSeverity.Warning ? MessageLevel.Warning : MessageLevel.Info, line.Text);

        if (byInstance.Count > cap)
        {
            int remaining = byInstance.Count - cap;
            Messages.Info($"…and {remaining} more instance(s) updated. {overwrittenParamCount} had {overwrittenNoun} overwritten.");
        }

        string removedSuffix = removed > 0 ? $", {removed} no longer in the schematic" : "";
        // R-fp3-4b's own count. Separate from `removed`, which means "the schematic component is gone
        // and the artwork was LEFT IN PLACE" — the opposite outcome, and reporting the two as one
        // number would make a deletion read like something that was preserved.
        string deletedSuffix = deleted > 0 ? $", {deleted} removed (footprint set to None)" : "";
        Messages.Success($"{commandLabel}: {addedOrCreated} added, {updated} updated, {unchanged} unchanged{removedSuffix}{deletedSuffix}.");
    }

    /// <summary>
    /// Points a layout editor at the SCHEMATIC of its own cell, when that drawing happens to be open
    /// — brief-lvs-12-gui.md R-lvs12-3a's second half.
    /// </summary>
    /// <remarks>
    /// <b>Cross-probing needs both views and only one of them can own the code.</b> The layout
    /// editor does (see <c>LayoutEditorViewModel.LvsSchematic</c>), so the workspace's job is the
    /// one thing only it knows: which documents are open, and which of them is this cell's drawing.
    ///
    /// <para>Null is the ordinary case and is not a failure — the drawing is simply not open, and
    /// every probe says so rather than highlighting nothing. Matched by CELL FOLDER rather than by
    /// name, because two cells in different libraries may well share one.</para>
    /// </remarks>
    private void InstallLvsSchematic(LayoutEditorViewModel? layout)
    {
        if (layout is null) return;

        if (layout.CurrentCellDir is not { Length: > 0 } cell) { layout.LvsSchematic = null; return; }

        layout.LvsSchematic = _openDocsByPath.Values.OfType<SchematicDocument>()
            .Concat(_scratchDocs)
            .Where(d => d.FilePath is { Length: > 0 })
            .FirstOrDefault(d => SameCell(d.FilePath!, cell))
            ?.ActiveViewModel;
    }

    /// <summary>Whether a view file lives in <paramref name="cellDir"/>'s own cell folder — its view
    /// sub-folder's parent, or the folder itself for a document sitting loose in one.</summary>
    private static bool SameCell(string viewFile, string cellDir)
    {
        try
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(viewFile));
            if (dir is null) return false;
            string target = Path.GetFullPath(cellDir).TrimEnd(Path.DirectorySeparatorChar);

            return string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), target, StringComparison.Ordinal)
                || string.Equals(Path.GetDirectoryName(dir)?.TrimEnd(Path.DirectorySeparatorChar),
                                 target, StringComparison.Ordinal);
        }
        catch (Exception) { return false; }
    }
}

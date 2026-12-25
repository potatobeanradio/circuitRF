using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Ui.Commands;

namespace CircuitRF.Ui.Layout;

/// <summary>
/// Phase L3c — Flatten Hierarchy, one level and all levels (docs/sonnet-briefs/brief-L3c-flatten-and-
/// group.md §2/§3). Mirrors how <c>.Booleans.cs</c>/<c>.Clipboard.cs</c>/<c>.Retarget.cs</c> split
/// concerns out of the main VM file. All the actual geometry/recursion math lives in
/// <see cref="LayoutFlatten"/> (framework-free); this file is selection/availability/undo/Messages
/// plumbing plus the cross-technology reconciliation seam (R-L3c-3), reusing L1g's
/// <see cref="LayoutLayerMapping"/> exactly as paste and retarget already do.
/// <br/><br/>
/// <b>Scoped to a SINGLE selected instance, deliberately</b> — every gate in the brief (§6, gates 2-7)
/// describes one instance's own hierarchy; multi-instance flatten with independent per-instance
/// cross-technology reconciliation is real added scope the brief never asks for, so it is not built
/// here (Group Into Cell, by contrast, explicitly needs a full mixed multi-item selection — that one
/// lives in <c>.Group.cs</c>).
/// </summary>
public sealed partial class LayoutEditorViewModel
{
    /// <summary>R-L3c-1a: "confirm above a modest threshold in either unit — shapes because of what
    /// L2c measured, instances because 2,500 objects is still a large selection to land on someone
    /// unannounced." 500 is comfortably below L2c's own 2,000-shape merge-tier threshold (where
    /// per-shape darkening feedback already becomes visual noise) and comfortably below R-L3a-3's own
    /// 2,500-instance array-explode example — large enough that a small, everyday flatten never nags,
    /// small enough that neither unit's "large selection" case slips through unconfirmed.</summary>
    public const int FlattenConfirmThreshold = 500;

    /// <summary>Instance-only, single-selection gate shared by Flatten Hierarchy / Flatten All Levels /
    /// Explode Array — mirrors <c>ShapeOnlyBlockReason</c>'s "state why, never silently vanish" rule
    /// (R13a) for the inverse case (these ops are instance-only; a shape in the selection blocks them).</summary>
    private LayoutCommandAvailability SingleInstanceOnlyAvailability(string opLabel)
    {
        if (_selectedIndices.Count > 0)
            return LayoutCommandAvailability.Disabled($"{opLabel} apply to a single instance; shape(s) are selected.");
        if (_selectedInstanceIndices.Count == 0)
            return LayoutCommandAvailability.Disabled($"{opLabel}: select one instance.");
        if (_selectedInstanceIndices.Count > 1)
            return LayoutCommandAvailability.Disabled($"{opLabel} applies to exactly one instance at a time; {_selectedInstanceIndices.Count} are selected.");
        return LayoutCommandAvailability.Enabled;
    }

    public LayoutCommandAvailability FlattenHierarchyAvailability => SingleInstanceOnlyAvailability("Flatten Hierarchy");

    public LayoutCommandAvailability FlattenAllLevelsAvailability => SingleInstanceOnlyAvailability("Flatten All Levels");

    public LayoutCommandAvailability ExplodeArrayAvailability
    {
        get
        {
            var basic = SingleInstanceOnlyAvailability("Explode Array");
            if (!basic.CanExecute) return basic;
            var inst = Model.Instances[_selectedInstanceIndices[0]];
            return inst.Rows > 1 || inst.Cols > 1
                ? LayoutCommandAvailability.Enabled
                : LayoutCommandAvailability.Disabled("Explode Array: the selected instance is not an array.");
        }
    }

    /// <summary>R-L3c-1a's outcome preview — "→ 2,500 instances" for an array, "→ 20 shapes" for a
    /// plain instance. The shape count comes from <see cref="LayoutFlatten.CountOneLevelShapes"/>,
    /// which shares its "does this survive a flatten" predicate with the emit loop itself — this
    /// getter previously read <c>res.View.Shapes.Count</c> directly and claimed in this very comment
    /// not to re-derive the count, which is exactly what it was doing; the day the emit learned to
    /// drop a sub-cell's own port labels, the menu went on promising three shapes for a one-shape
    /// result. Null when nothing is selected or the instance does not resolve — the enablement gate
    /// already reports those cases on its own.</summary>
    public string? FlattenOneLevelOutcomeText
    {
        get
        {
            if (_selectedIndices.Count > 0 || _selectedInstanceIndices.Count != 1) return null;
            var inst = Model.Instances[_selectedInstanceIndices[0]];
            if (inst.Rows > 1 || inst.Cols > 1)
                return $"→ {(long)Math.Max(1, inst.Rows) * Math.Max(1, inst.Cols):N0} instance(s)";
            return LayoutFlatten.CountOneLevelShapes(inst, InstanceBaseDir) is { } n
                ? $"→ {n + DesignatorShapeCount(inst):N0} shape(s)"
                : null;
        }
    }

    /// <summary>The all-levels analogue of <see cref="FlattenOneLevelOutcomeText"/> — R-L3c-4's
    /// pre-computed count, shown before anything is mutated. Reads "→ over N,NNN shapes — refused" when
    /// the count would exceed <see cref="LayoutFlatten.FlattenAllLevelsHardCeiling"/>.</summary>
    public string? FlattenAllLevelsOutcomeText
    {
        get
        {
            if (_selectedIndices.Count > 0 || _selectedInstanceIndices.Count != 1) return null;
            var inst = Model.Instances[_selectedInstanceIndices[0]];
            long count = LayoutFlatten.CountResultingShapes(inst, InstanceBaseDir, tech: FlattenIn(inst).Tech);
            return count < 0
                ? $"→ over {LayoutFlatten.FlattenAllLevelsHardCeiling:N0} shapes — refused"
                : $"→ {count + DesignatorShapeCount(inst):N0} shape(s)";
        }
    }

    /// <summary>True once either unit of the outcome preview crosses <see cref="FlattenConfirmThreshold"/>
    /// — the view uses this to decide whether to show a confirm dialog before committing.</summary>
    public bool FlattenOneLevelNeedsConfirmation
    {
        get
        {
            if (_selectedInstanceIndices.Count != 1) return false;
            var inst = Model.Instances[_selectedInstanceIndices[0]];
            if (inst.Rows > 1 || inst.Cols > 1)
                return (long)Math.Max(1, inst.Rows) * Math.Max(1, inst.Cols) > FlattenConfirmThreshold;
            // Same count the menu label shows — a confirm dialog that fires on a threshold the
            // preview beside it never crossed reads as the app disagreeing with itself.
            return LayoutFlatten.CountOneLevelShapes(inst, InstanceBaseDir) + DesignatorShapeCount(inst) > FlattenConfirmThreshold;
        }
    }

    /// <summary>0 or 1 — whether the flatten will also emit this placement's own designator
    /// (<see cref="FlattenedDesignatorShape"/>). Every outcome preview adds it, because the emit
    /// does: this file's own history says a preview that promises N and produces N+1 is its own
    /// bug, and it is the same bug in either direction.</summary>
    private int DesignatorShapeCount(LayoutInstance inst) => FlattenedDesignatorShape(inst) is null ? 0 : 1;

    /// <summary>Resolves the technology the currently selected instance's OWN sub-cell uses — the
    /// first place this codebase resolves a sub-cell's technology rather than inheriting the
    /// embedding document's (L3a's stated simplification; R-L3c-3 is the first consumer that needs to
    /// look past it). Null when nothing is resolvable, or when <see cref="ResolveTechAt"/> was never
    /// wired (a scratch document with no workspace, matching every other seam's null-safe fallback).</summary>
    private Technology? ResolveSubCellTechnology(LayoutInstance inst)
    {
        var res = CellLayoutResolver.Resolve(inst, InstanceBaseDir, Technology);
        if (res.State != CellLayoutState.Resolved) return null;
        var subCellLayoutDir = CellHierarchy.LayoutBaseDirOf(res.ResolvedCellDir!);
        return ResolveTechAt?.Invoke(res.View!.TechRef, subCellLayoutDir).Tech;
    }

    /// <summary>Public accessor for the currently selected instance's sub-cell technology — used only
    /// to label the cross-technology confirmation dialog (the canvas has no other way to reach it;
    /// <see cref="ResolveSubCellTechnology"/> itself stays private since every other caller already
    /// has the instance in hand).</summary>
    public Technology? FlattenSelectedSubCellTechnology() =>
        _selectedIndices.Count > 0 || _selectedInstanceIndices.Count != 1
            ? null
            : ResolveSubCellTechnology(Model.Instances[_selectedInstanceIndices[0]]);

    /// <summary>
    /// R-L3c-3: proposes L1g's cross-technology layer mapping for the currently selected instance's
    /// DIRECT sub-cell, exactly as paste/retarget already do (never a second reconciliation
    /// implementation). Returns <c>null</c> when no confirmation is needed — an array (nothing to
    /// remap; explode never touches shapes), an unresolvable instance (the flatten itself will report
    /// that), a document with no technology on either side, or a mapping where every row is a
    /// confident same-key-same-name/exact-name match. The view calls this BEFORE committing and, when
    /// non-null, shows the SAME <c>LayerMappingDialog</c> the paste/retarget flows use.
    /// </summary>
    /// <param name="allLevels">Every level's shapes, which is what Flatten All Levels then maps; else the sub-cell's own.</param>
    public IReadOnlyList<LayerMappingRow>? CheckFlattenCrossTechMapping(bool allLevels = false)
    {
        if (_selectedIndices.Count > 0 || _selectedInstanceIndices.Count != 1) return null;
        var inst = Model.Instances[_selectedInstanceIndices[0]];
        if (inst.Rows > 1 || inst.Cols > 1) return null;

        var res = CellLayoutResolver.Resolve(inst, InstanceBaseDir, Technology);
        if (res.State != CellLayoutState.Resolved) return null;

        if (ProposedMapping(inst, res, allLevels) is not { } mapping) return null;
        return LayoutLayerMapping.RequiresConfirmation(mapping) ? mapping : null;
    }

    private IReadOnlyList<LayerMappingRow>? ProposedMapping(LayoutInstance inst, CellLayoutResolution res, bool allLevels)
    {
        if (ResolveSubCellTechnology(inst) is not { } subTech) return null;
        var (upright, tech) = FlattenIn(inst);
        var shapes = allLevels ? LayoutFlatten.FlattenAllLevels(upright, InstanceBaseDir, tech).Shapes
                   : LayoutFlatten.FlattenOneLevel(upright, InstanceBaseDir, tech)?.Shapes ?? res.View!.Shapes;
        return LayoutLayerMapping.Propose(shapes, subTech.Layers, Technology);
    }

    /// <summary>The placement and the technology a flatten reads it in: as it is, in this layout's — or, for a chip, in the chip's own, where
    /// its layers have no bottom side to be moved to.</summary>
    private (LayoutInstance Inst, Technology? Tech) FlattenIn(LayoutInstance inst)
    {
        if (inst.Rows > 1 || inst.Cols > 1) return (inst, Technology);   // an array explodes to placements, which stay as they are
        var res = CellLayoutResolver.Resolve(inst, InstanceBaseDir, Technology);
        if (res.State != CellLayoutState.Resolved || ChipCells.OwnTechnologyOfChip(inst, res.SourceView!, res.ResolvedCellDir!, Technology) is not { } own)
            return (inst, Technology);
        var upright = LayoutGeometry.AsArtwork(inst);   // flattened, it is this layout's artwork
        if (!ReferenceEquals(own, Technology)) upright.Side = PlacementSide.Top;
        return (upright, own);
    }

    /// <summary>What a flatten kept of a cell read upright (<see cref="FlattenIn"/>), on the side, and the way up, the cell itself was placed.</summary>
    private static LayoutInstance OnSideOf(LayoutInstance placed, LayoutInstance read, LayoutInstance kept)
    {
        if (placed.Side == read.Side && placed.FaceDown == read.FaceDown) return kept;
        var turned = LayoutGeometry.Clone(kept);
        if (placed.Side != read.Side) turned.Side = kept.Side == PlacementSide.Top ? PlacementSide.Bottom : PlacementSide.Top;
        turned.FaceDown = kept.FaceDown != (placed.FaceDown != read.FaceDown);
        return turned;
    }

    /// <summary>Applies a resolved cross-tech mapping to a just-flattened shape list, reusing the SAME
    /// <see cref="ApplyFragmentReconciliation"/> paste already uses (Add-to-technology choices install
    /// through the identical live-tech seam). A no-op (returns <paramref name="shapes"/> verbatim) when
    /// there is nothing to reconcile against.</summary>
    private IReadOnlyList<LayoutShape> ApplyFlattenReconciliation(
        LayoutInstance sourceInst, IReadOnlyList<LayoutShape> shapes, IReadOnlyList<LayerMappingRow>? resolvedMapping)
    {
        if (shapes.Count == 0) return shapes;
        var subTech = ResolveSubCellTechnology(sourceInst);
        if (subTech is null) return shapes;
        // Nothing to confirm is not nothing to map: a layer of the same name can have another number here.
        resolvedMapping ??= LayoutLayerMapping.Propose(shapes, subTech.Layers, Technology);
        var choices = LayoutLayerMapping.BuildChoices(resolvedMapping);
        return ApplyFragmentReconciliation(shapes, subTech.Layers, choices);
    }

    /// <summary>
    /// <b>The designator the flattened instance was drawing, as ARTWORK</b> — owner report,
    /// 2026-09-20: "I flattened a footprint and the Designator text (Silk Top) disappeared."
    ///
    /// <para>It disappeared because a designator is not a shape of the sub-cell — it is the PARENT's
    /// own data, derived from the placement and drawn by the parent
    /// (<see cref="FootprintLabel"/>'s "the parent emits them" rule, R-fp4b-5). Flatten deletes the
    /// placement, so the one thing that knew the part was called C1 went with it, and the sub-cell
    /// had nothing of its own to contribute in its place. Everything else the placement drew became
    /// geometry; this alone was simply removed.</para>
    ///
    /// <para><b>Made through <see cref="FootprintLabel.ShapeFor"/>, which is the function the
    /// renderer, the whole-design flatten and both hierarchical exports already call</b> — so what
    /// lands in the document is the label that was on the screen, in the same place, at the same
    /// height and angle, on the same silkscreen role, and not a fourth opinion about where a
    /// designator goes. <see cref="LayoutDesignFlatten"/> already emits these for the Gerber/DRC
    /// path; the editor's own Flatten Hierarchy was the one path that did not.</para>
    ///
    /// <para>Null when there is nothing to draw — no designator, the placement's own Show turned off,
    /// or a technology with no silkscreen role, which draws no designator anywhere else either and
    /// does NOT get the text relocated to another layer (R-fp4b-4c).</para>
    ///
    /// <para><b>Deliberately NOT applied to an array.</b> Exploding an array leaves N placements
    /// standing, and one designator cannot belong to all of them — that case needs an answer about
    /// identity, not about artwork, and inventing one here would put the same refdes on N parts.</para>
    /// </summary>
    private LabelShape? FlattenedDesignatorShape(LayoutInstance inst)
    {
        if (inst.Rows > 1 || inst.Cols > 1) return null;
        var roles = LandPatternLayers.Resolve(Technology, PCellLayerSelection.Default, []);
        if (roles.Silkscreen is not { } silk) return null;

        // A stored offset needs no cell at all; only the auto position reads it — the same split the
        // renderer makes, and the reason a broken reference still draws its designator.
        var cellView = inst.LabelDx is not null && inst.LabelDy is not null
            ? null
            : CellLayoutResolver.Resolve(inst, InstanceBaseDir, Technology).SourceView;   // measured as stored, as FootprintLabel.ShapesFor does
        return FootprintLabel.ShapeFor(inst, cellView, roles, Model.DbuPerMicron,
                                       FootprintLabel.SilkFor(inst.Side, silk, Technology));
    }

    /// <summary>Appends <see cref="FlattenedDesignatorShape"/> to an already-reconciled shape list.
    /// AFTER the reconciliation, never through it: the cross-technology mapping translates the
    /// SUB-CELL's layers into this document's, and this label was built on this document's own
    /// silkscreen role to begin with — putting it through the mapping would look for a layer it never
    /// came from.</summary>
    private IReadOnlyList<LayoutShape> WithFlattenedDesignator(LayoutInstance inst, IReadOnlyList<LayoutShape> shapes)
    {
        if (FlattenedDesignatorShape(inst) is not { } label) return shapes;
        var list = new List<LayoutShape>(shapes.Count + 1);
        list.AddRange(shapes);
        list.Add(label);
        return list;
    }

    /// <summary>
    /// Commits Flatten Hierarchy — ONE level (R-L3c-1) — for the currently selected instance. On an
    /// array this yields N plain instances (Explode Array is the same command under a second, array-
    /// only-enabled menu entry — §2's explicit "must route through the same command" requirement); on
    /// a plain instance it yields the sub-cell's own shapes plus its own nested instances, unchanged.
    /// One <see cref="CompositeCommand"/> — delete the original instance, add the new shapes, add the
    /// new instances — is a single undo entry regardless of how many of each kind resulted, mirroring
    /// <c>InsertPastedMixed</c>'s exact shape. <paramref name="resolvedMapping"/> is the (possibly null)
    /// result of a prior <see cref="CheckFlattenCrossTechMapping"/> + confirmation dialog round trip.
    /// </summary>
    public void CommitFlattenOneLevel(IReadOnlyList<LayerMappingRow>? resolvedMapping = null)
    {
        if (_selectedIndices.Count > 0 || _selectedInstanceIndices.Count != 1) return;
        int index = _selectedInstanceIndices[0];
        if (index < 0 || index >= Model.Instances.Count) return;
        var inst = Model.Instances[index];

        var (read, readIn) = FlattenIn(inst);
        var result = LayoutFlatten.FlattenOneLevel(read, InstanceBaseDir, readIn);
        if (result is not null && !result.WasArray && !ReferenceEquals(readIn, Technology))
        {
            // A generated cell is drawn in the technology of the layout placing it, which is about to be this one: it goes to shapes too.
            var (shapesToo, kept) = (result.Shapes.ToList(), new List<LayoutInstance>());
            foreach (var nested in result.Instances)
                if (CellLayoutResolver.Resolve(nested, InstanceBaseDir, readIn).View is { PCellOrigin: not null })
                    shapesToo.AddRange(LayoutFlatten.FlattenAllLevels(nested, InstanceBaseDir, readIn).Shapes);
                else kept.Add(OnSideOf(inst, read, nested));
            result = result with { Shapes = shapesToo, Instances = kept };
        }
        if (result is null)
        {
            _messageSink?.Error(CellLayoutResolver.Resolve(inst, InstanceBaseDir, Technology).Refusal is { } refusal
                ? $"Flatten Hierarchy: {refusal} Nothing was changed."
                : $"Flatten Hierarchy: '{inst.CellRef}' could not be resolved — nothing was changed.");
            return;
        }

        var shapes = WithFlattenedDesignator(inst, ApplyFlattenReconciliation(inst, result.Shapes, resolvedMapping));

        int shapeInsertAt = Model.Shapes.Count;
        int instanceInsertAt = Model.Instances.Count;

        IUiCommand combined = new Commands.Layout.DeleteInstancesCommand(Model, [index]);
        if (shapes.Count > 0)
            combined = new CompositeCommand(combined, new Commands.Layout.ReplaceShapesCommand(Model, [], shapes, "Flatten Hierarchy"));
        foreach (var subInst in result.Instances)
            combined = new CompositeCommand(combined, new Commands.Layout.AddInstanceCommand(Model, subInst));

        Execute(combined);
        ReplaceMixedSelection(Enumerable.Range(shapeInsertAt, shapes.Count), Enumerable.Range(instanceInsertAt, result.Instances.Count));

        _messageSink?.Success(result.WasArray
            ? $"Flatten Hierarchy: exploded array into {result.Instances.Count} instance(s)."
            : result.Instances.Count > 0
                ? $"Flatten Hierarchy: replaced instance with {shapes.Count} shape(s) and {result.Instances.Count} nested instance(s)."
                : $"Flatten Hierarchy: replaced instance with {shapes.Count} shape(s).");
        ReportRotationNotes(result.Notes);
    }

    /// <summary>Surfaces what a non-cardinal placement angle cost the flatten (R-L3d-6). A Warning
    /// rather than Info: every line is geometry that changed type or did not survive, which is
    /// exactly the class of thing a user must see before building on the result. Silent for a
    /// cardinal flatten, which loses nothing.</summary>
    private void ReportRotationNotes(IReadOnlyList<string>? notes)
    {
        if (notes is null) return;
        foreach (var note in notes) _messageSink?.Warning($"Flatten Hierarchy: {note}");
    }

    /// <summary>
    /// Commits Flatten Hierarchy — ALL levels (§3) — for the currently selected instance. Refuses
    /// outright, unmutated, when <see cref="LayoutFlatten.CountResultingShapes"/> would exceed
    /// <see cref="LayoutFlatten.FlattenAllLevelsHardCeiling"/> (R-L3c-4, the ceiling named in the
    /// message). A broken/unresolvable instance anywhere in the tree survives as one of
    /// <see cref="LayoutFlatten.AllLevelsResult.SurvivingInstances"/> and is reported, never dropped.
    /// Cross-technology reconciliation (R-L3c-3) is applied against the selected instance's technology; a cell of a
    /// third technology inside it keeps its own and stays a placement.
    /// </summary>
    public void CommitFlattenAllLevels(IReadOnlyList<LayerMappingRow>? resolvedMapping = null)
    {
        if (_selectedIndices.Count > 0 || _selectedInstanceIndices.Count != 1) return;
        int index = _selectedInstanceIndices[0];
        if (index < 0 || index >= Model.Instances.Count) return;
        var inst = Model.Instances[index];

        long count = LayoutFlatten.CountResultingShapes(inst, InstanceBaseDir, tech: FlattenIn(inst).Tech);
        if (count < 0)
        {
            _messageSink?.Error(
                $"Flatten All Levels: the result would exceed {LayoutFlatten.FlattenAllLevelsHardCeiling:N0} shapes — refused. Nothing was changed.");
            return;
        }

        var (read, readIn) = FlattenIn(inst);
        var result = LayoutFlatten.FlattenAllLevels(read, InstanceBaseDir, readIn);
        // A chip inside keeps its own technology, so it stays a placement.
        IReadOnlyList<LayoutInstance> left = [.. result.SurvivingInstances.Concat(result.Chips.Select(c => c.Instance)).Select(k => OnSideOf(inst, read, k))];
        var shapes = WithFlattenedDesignator(inst, ApplyFlattenReconciliation(inst, result.Shapes, resolvedMapping));

        int shapeInsertAt = Model.Shapes.Count;
        int instanceInsertAt = Model.Instances.Count;

        IUiCommand combined = new Commands.Layout.DeleteInstancesCommand(Model, [index]);
        if (shapes.Count > 0)
            combined = new CompositeCommand(combined, new Commands.Layout.ReplaceShapesCommand(Model, [], shapes, "Flatten All Levels"));
        foreach (var surviving in left)
            combined = new CompositeCommand(combined, new Commands.Layout.AddInstanceCommand(Model, surviving));

        Execute(combined);
        ReplaceMixedSelection(Enumerable.Range(shapeInsertAt, shapes.Count), Enumerable.Range(instanceInsertAt, left.Count));

        if (result.SurvivingInstances.Count > 0)
            _messageSink?.Warning(
                $"Flatten All Levels: {shapes.Count} shape(s) created; {result.SurvivingInstances.Count} unresolvable instance(s) left in place.");
        else
            _messageSink?.Success($"Flatten All Levels: replaced instance with {shapes.Count} shape(s)."
                + (result.Chips.Count > 0 ? $" {result.Chips.Count} separate part(s) were kept." : ""));
        ReportRotationNotes(result.Notes);
    }
}

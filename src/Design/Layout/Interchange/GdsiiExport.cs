// GDSII export orchestrator (docs/sonnet-briefs/brief-L4a-gdsii-interchange.md §2.3, R-L4a-3). Walks
// a design's cell hierarchy from a root cell folder into InterchangeStructures, then lowers them with
// the SAME StreamLowering.Lower every write runs first, to produce the pre-flight fidelity plan the
// export dialog shows BEFORE any bytes are written — the preview can never disagree with the real
// write because the write serialises exactly what the preview counted. The plan is format-agnostic
// (brief-oasis-gdstk §6b): GdstkExport writes the same plan through the gdstk worker.


using CircuitRF.Design.Cells;

using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Design.Layout.Interchange;

public static class GdsiiExport
{
    /// <summary>What the export dialog shows before writing (R-L4a-3): curve/hole/bitmap counts,
    /// the structure-name mapping, any coordinate overflow that must block the write entirely, and
    /// any instance whose <c>CellRef</c> does not resolve within this design (it still exports — as a
    /// dangling reference to a structure name absent from the file, which every GDSII viewer shows as
    /// an unresolved-reference placeholder — but never silently).</summary>
    public sealed record ExportPlan(
        int CurvedShapesFlattened,
        int HolesKeyholed,
        int BitmapsSkipped,
        IReadOnlyList<string> CoordinateOverflowOffenders,
        IReadOnlyList<string> UnresolvedInstanceReferences,
        IReadOnlyDictionary<string, string> StructureNameByCellName,
        IReadOnlyList<InterchangeStructure> Structures,
        GdsiiUnits Units,
        Technology? Tech,
        /// <summary>item 6/R-fix-5: the number of TEXT records the write will produce — see
        /// <see cref="GdsiiExportSummary.LabelRecordsWritten"/>'s own doc comment.</summary>
        int LabelRecordsWritten = 0,
        /// <summary>§4.3/R-via-9: vias with no <see cref="ViaShape.LandingLayer"/> set — see
        /// <see cref="GdsiiExportSummary.ViaPadsSkipped"/>'s own doc comment.</summary>
        int ViaPadsSkipped = 0,
        /// <summary>D7: placeholder layers given a free GDSII number — see
        /// <see cref="GdsiiExportSummary.LayersRenumbered"/>'s own doc comment.</summary>
        IReadOnlyList<string>? LayersRenumbered = null,
        /// <summary>brief-bsp-3 R-bsp3-4: what the bottom-side placements did to the file — the variant
        /// structures written for them (a format limit: they read back as cells of their own), a role a
        /// bottom placement's technology has no bottom layer for, a refused placement.</summary>
        IReadOnlyList<string>? Notes = null)
    {
        public bool CanWrite => CoordinateOverflowOffenders.Count == 0;

        public IReadOnlyList<string> SideNotes => Notes ?? [];

        public IReadOnlyList<string> LayerRenumberings => LayersRenumbered ?? [];

        /// <summary>R-via-10: any via at all means this export is geometry-only, never a manufacturable
        /// PCB deliverable (neither format carries a drill table) — the dialog notes this whenever it
        /// is true, regardless of whether any pad was skipped.</summary>
        public bool HasVias => Structures.Any(s => s.Shapes.Any(sh => sh is ViaShape));

        /// <summary>brief-layout-testing-fixes.md item 4/R-fix-3: true when the dialog would have
        /// nothing to report (no curves flattened, no holes keyholed, no bitmaps skipped, no
        /// unresolved references) — the caller should skip straight to the save picker rather than
        /// showing a dialog that says nothing changed, which only trains users to dismiss dialogs
        /// unread. A blocking coordinate overflow always still needs the dialog, since it must stop
        /// the write and explain why. R-via-10's fabrication note and a skipped via pad both count as
        /// "something to report" too.</summary>
        public bool HasNothingToReport =>
            CurvedShapesFlattened == 0 && HolesKeyholed == 0 && BitmapsSkipped == 0 &&
            UnresolvedInstanceReferences.Count == 0 && ViaPadsSkipped == 0 && !HasVias &&
            LayerRenumberings.Count == 0 && SideNotes.Count == 0 && CanWrite;
    }

    /// <summary>Walks <paramref name="rootCellDir"/>'s hierarchy and computes the fidelity plan — no
    /// bytes written yet. <paramref name="dbuPerMicron"/> is the resolution every reachable cell's
    /// coordinates are assumed to already share (this codebase's own per-`.clay` <c>DbuPerMicron</c>
    /// convention; a design mixing resolutions across cells is a stated, narrower scope this brief
    /// does not resolve). <paramref name="rootView"/> (brief-layout-testing-fixes.md item 5/R-fix-4):
    /// when the root cell is open in the editor, pass its live, possibly-unsaved <c>LayoutView</c>
    /// here so the export reflects what is on screen rather than the last save — never re-read the
    /// root's own primary <c>.clay</c> from disk when the caller already holds it in memory. Null
    /// (the project-tree/no-open-document path) reads from disk as before.</summary>
    public static ExportPlan Analyze(string rootCellDir, Technology? tech, int dbuPerMicron, LayoutView? rootView = null)
    {
        var (structures, nameByCellName, unresolvedRefs, notes) = CollectHierarchy(rootCellDir, rootView, tech);
        var units = new GdsiiUnits(1e-6, 1e-6 / dbuPerMicron);

        try
        {
            var lowered = StreamLowering.Lower(structures, tech);
            return new ExportPlan(
                lowered.CurvedShapesFlattened, lowered.HolesKeyholed, lowered.BitmapsSkipped,
                [], unresolvedRefs, nameByCellName, structures, units, tech, lowered.LabelRecordsWritten,
                lowered.ViaPadsSkipped, lowered.LayersRenumbered, notes);
        }
        catch (GdsiiExportException ex)
        {
            return new ExportPlan(0, 0, 0, ex.Offenders, unresolvedRefs, nameByCellName, structures, units, tech, Notes: notes);
        }
    }

    /// <summary>Writes a previously-analyzed plan. Throws <see cref="GdsiiExportException"/> (never
    /// writes a partial file) if <see cref="ExportPlan.CanWrite"/> is false — callers should check
    /// that first and block the write in the UI rather than relying on this exception alone.</summary>
    public static GdsiiExportSummary Write(string filePath, ExportPlan plan)
    {
        if (!plan.CanWrite) throw new GdsiiExportException(plan.CoordinateOverflowOffenders);
        using var stream = File.Create(filePath);
        return GdsiiWriter.Write(stream, plan.Structures, plan.Units, plan.Tech);
    }

    private static (List<InterchangeStructure> Structures, IReadOnlyDictionary<string, string> NameByCellName,
        IReadOnlyList<string> UnresolvedRefs, IReadOnlyList<string> Notes) CollectHierarchy(
            string rootCellDir, LayoutView? rootView, Technology? tech)
    {
        // brief-bsp-3 R-bsp3-4: every reachable cell as stored, plus a bottom variant of each cell a
        // bottom placement uses — and only of those. InterchangeHierarchy is the walk DxfExport shares.
        var walk = InterchangeHierarchy.Collect(Path.GetFullPath(rootCellDir), rootView, tech, LoadPrimaryLayout);

        var cellNames = walk.Tops.Select(n => n.CellName).ToList();
        var structureNameByCellName = GdsiiStructureNaming.MangleForExport(cellNames);

        var nameOf = new Dictionary<InterchangeHierarchy.Node, string>();
        foreach (var node in walk.Tops) nameOf[node] = structureNameByCellName[node.CellName];

        // A variant is named after its cell's structure, and after every real structure has its name,
        // so a cell that happens to be called "<name>_B" keeps its own and the variant takes the suffix.
        var mapping = new Dictionary<string, string>(structureNameByCellName);
        if (walk.Variants.Count > 0)
        {
            var used = new HashSet<string>(nameOf.Values, StringComparer.Ordinal);
            foreach (var node in walk.Variants)
            {
                nameOf[node] = InterchangeHierarchy.VariantName(
                    structureNameByCellName[node.CellName], used, GdsiiStructureNaming.MaxLength);
                mapping[$"{node.CellName} (bottom)"] = nameOf[node];
            }
        }

        var unresolvedRefs = new List<string>();
        var structures = new List<InterchangeStructure>();
        var designators = InterchangeHierarchy.WithDesignators(walk, tech);
        foreach (var node in walk.All)
        {
            var view = node.View;
            var layoutDir = node.LayoutDir;
            var instances = new List<LayoutInstance>(view.Instances.Count);
            for (int i = 0; i < view.Instances.Count; i++)
            {
                if (node.LeftOut.Contains(i)) continue;
                var inst = view.Instances[i];
                if (node.Targets[i] is not { } target || !nameOf.TryGetValue(target, out var targetStructureName))
                {
                    // Genuinely unresolved within this design — exports as a dangling reference
                    // (every GDSII viewer shows this as an unresolved-reference placeholder), but
                    // reported here so the export dialog can surface it BEFORE writing rather than
                    // leaving the user to discover it as a mysterious placeholder in a third-party tool.
                    targetStructureName = inst.CellRef;
                    // Said once per cell, not again for its bottom variant's copy of the same reference.
                    if (node.Side == PlacementSide.Top)
                        unresolvedRefs.Add($"{node.CellName}: instance referencing \"{inst.CellRef}\" does not resolve.");
                }
                instances.Add(InterchangeHierarchy.Exported(inst, targetStructureName));
            }

            // brief-footprint-4b R-fp4b-4b: each structure carries the designators of ITS OWN
            // placements, as ordinary silkscreen artwork, out of the one function the whole-design
            // flatten and the renderer also use. Per structure rather than only at the root because
            // GDSII keeps the hierarchy, and the parent of a placement is the structure that holds it.
            // A variant's placements carry their composed side, so their designators land on its face.
            var shapes = new List<LayoutShape>(view.Shapes);
            shapes.AddRange(BumpLands.Of(view.Instances, layoutDir, tech));
            if (designators.Contains(node)) shapes.AddRange(FootprintLabel.ShapesFor(view, layoutDir, tech, null));

            structures.Add(new InterchangeStructure(nameOf[node], shapes, instances));
        }

        var notes = new List<string>(walk.Notes);
        if (walk.Variants.Count > 0) notes.Add(InterchangeHierarchy.VariantNote(walk.Variants.Count, "structure"));
        return (structures, mapping, unresolvedRefs, notes);
    }

    private static LayoutView LoadPrimaryLayout(string cellDir)
    {
        var res = CellFolder.ResolvePrimary(cellDir, ViewType.Layout);
        if (res.State is not (PrimaryState.SoleFile or PrimaryState.NamedPresent) || res.ResolvedName is null)
            return new LayoutView(); // no resolvable primary — an empty structure, not a crash

        var layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        try
        {
            return LayoutPersistence.LoadFromFile(Path.Combine(layoutDir, res.ResolvedName));
        }
        catch
        {
            return new LayoutView();
        }
    }
}

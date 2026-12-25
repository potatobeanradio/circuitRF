// Board-format export orchestrator — the only piece of the board WRITE stack that touches
// CellFolder/Technology/hierarchy, exactly as PcbImport is for the read stack and GdsiiExport/DxfExport
// are for theirs. PcbWriter itself sees a finished model and emits tokens.
//
// Analyze() then Write(), the same two-step every other export here uses, and for the same reason: the
// preview a dialog shows must BE the write, discarded, so it can never disagree with what lands on disk.


using CircuitRF.Design.Cells;

namespace CircuitRF.Design.Layout.Interchange;

public static class PcbExport
{
    /// <summary>The same class of ceiling the import path applies (R-L4d-20) — a write that dies
    /// partway leaves a half-written board file that opens and is wrong.</summary>
    public const long ShapeHardCeiling = LayoutFlatten.FlattenAllLevelsHardCeiling;

    public sealed record ExportPlan(
        PcbExportModel Model,
        PcbWriteSummary Summary,
        string? Refusal,
        /// <summary>Instances whose cell declares no <see cref="LayoutPin"/>s. A footprint with no pads
        /// is a footprint nothing can route to, so those are FLATTENED into board geometry instead —
        /// the artwork survives, the component does not, and this is the count that says so.</summary>
        int CellsFlattenedForLackOfPins,
        int UnresolvedInstanceReferences)
    {
        public bool CanWrite => Refusal is null;

        /// <summary>True when the write carries everything at full fidelity and there is nothing a
        /// dialog would usefully say.</summary>
        public bool HasNothingToReport =>
            CanWrite && CellsFlattenedForLackOfPins == 0 && UnresolvedInstanceReferences == 0 &&
            Summary.CubicsFlattened == 0 && Summary.BitmapsSkipped == 0 &&
            Summary.PinsWithNoArtwork == 0 && Summary.UnmappedLayerNames.Count == 0 &&
            Summary.Notes.Count == 0;
    }

    /// <summary>
    /// Builds the model and runs the real write into <see cref="TextWriter.Null"/> to produce the
    /// plan. <paramref name="rootView"/> is the live, possibly-unsaved view when the root cell is open
    /// in the editor (the same convention <c>GdsiiExport.Analyze</c> takes, and for the same reason).
    /// </summary>
    public static ExportPlan Analyze(string rootCellDir, Technology? tech, int dbuPerMicron, LayoutView? rootView = null)
    {
        var model = new PcbExportModel
        {
            Tech = tech,
            DbuPerMicron = dbuPerMicron,
            BoardTitle = Path.GetFileName(Path.TrimEndingDirectorySeparator(rootCellDir)),
        };

        var view = rootView ?? LoadPrimaryLayout(rootCellDir);
        var layoutDir = CellFolder.SubFolderPath(rootCellDir, ViewType.Layout);

        model.BoardShapes.AddRange(view.Shapes);
        model.BoardShapes.AddRange(Footprints.BumpLands.Of(view.Instances, layoutDir, tech));

        int flattenedCells = 0, unresolved = 0;
        long shapeCount = view.Shapes.Count;
        var chips = new List<string>();
        void LeftOut(string cellDir) { if (Path.GetFileName(cellDir) is var name && !chips.Contains(name)) chips.Add(name); }

        foreach (var inst in view.Instances)
        {
            // Through the run's generated-cell overlay, as the hierarchical writers resolve (brief-gdf-5).
            if (InterchangeHierarchy.ResolveTarget(inst.CellRef, layoutDir) is not { } targetDir)
            { unresolved++; continue; }

            LayoutView cellView;
            try { cellView = InterchangeHierarchy.LoadPrimary(targetDir, LoadPrimaryLayout); }
            catch { unresolved++; continue; }

            if (Footprints.ChipCells.IsChip(inst, cellView, targetDir, tech)) { LeftOut(targetDir); continue; }

            // A cell that draws nothing but two or more pins and their labels (a series gap, MGAP) is drawn by its neighbours: the pins
            // mark where the lines around it end. Written as a footprint, each pin would become a pad of its own
            // invention, and two pads S apart overlap whenever S is less than the line width — copper across the gap.
            // It is flattened like a pinless cell instead, which writes nothing.
            if (cellView.Pins.Count == 0 || (cellView.Pins.Count >= 2 && cellView.Instances.Count == 0
                                              && cellView.Shapes.All(sh => sh is LabelShape)))
            {
                // No pins means no pads. Flatten the artwork onto the board rather than writing a
                // component with nothing to connect to — every board tool would show it as an
                // unroutable graphic anyway, and this way it at least lands on the right layers.
                var flattened = LayoutFlatten.FlattenAllLevels(inst, layoutDir, tech);
                foreach (var chip in flattened.Chips) LeftOut(chip.CellDir);
                model.BoardShapes.AddRange(flattened.ShapesAndLands);
                shapeCount += flattened.Shapes.Count;
                flattenedCells++;
                continue;
            }

            string defName = Path.GetFileName(Path.TrimEndingDirectorySeparator(targetDir));
            if (!model.Definitions.ContainsKey(defName))
            {
                var shapes = new List<LayoutShape>(cellView.Shapes);
                // A cell that itself places sub-cells: this format's footprints do not nest, so the
                // sub-levels are flattened INTO the definition. Reported through the same shape count.
                var cellLayoutDir = CellFolder.SubFolderPath(targetDir, ViewType.Layout);
                // With the technology, so a sub-part the cell itself puts on the bottom lands on the
                // bottom roles in the cell's own frame (brief-bsp-3); the placement's face is applied after.
                shapes.AddRange(Footprints.BumpLands.Of(cellView.Instances, cellLayoutDir, tech));
                foreach (var sub in cellView.Instances)
                {
                    var below = LayoutFlatten.FlattenAllLevels(sub, cellLayoutDir, tech);
                    shapes.AddRange(below.ShapesAndLands);
                    foreach (var chip in below.Chips) LeftOut(chip.CellDir);
                }

                model.Definitions[defName] = new PcbFootprintDef(defName, shapes, cellView.Pins);
                shapeCount += shapes.Count;
            }

            // An array instance is N placements — this format has no array primitive.
            for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                {
                    model.Placements.Add(new PcbFootprintPlacement(
                        defName,
                        inst.X + col * inst.PitchX,
                        inst.Y + row * inst.PitchY,
                        inst.RotationDegrees,
                        inst.MirrorX,
                        // brief-footprint-4b R-fp4b-8b — the designator the PLACEMENT carries, which
                        // PcbWriter writes as (property "Reference" …). Never an invented one: an
                        // instance that corresponds to no schematic component and was given no
                        // designator writes null and the receiving tool shows an unnamed footprint,
                        // which is recoverable. A fabricated R1/C2 silently is not (R-fp4b-8c).
                        //
                        // Written as a property, not as flattened outlines: the receiving tool owns how
                        // it draws its own silkscreen text, and a designator baked into geometry could
                        // not be edited, moved or renamed there.
                        Reference: inst.DisplayRefDes,
                        // brief-bsp-3 R-bsp3-5: the face picks the layers, the mirror the geometry.
                        Side: inst.Side));
                    shapeCount += model.Definitions[defName].Shapes.Count;
                }
        }

        if (shapeCount > ShapeHardCeiling)
            return new ExportPlan(model, Empty(), 
                $"This layout would write about {shapeCount:N0} shapes, above the {ShapeHardCeiling:N0} " +
                "export ceiling — nothing was written. Export a cropped region instead.",
                flattenedCells, unresolved);

        var summary = PcbWriter.Write(TextWriter.Null, model);
        // A cell whose layers are another technology's is no artwork of this board.
        if (chips.Count > 0)
            summary = summary with { Notes = [.. chips.Select(c => $"\"{c}\" is a separate part and is not in this file. Export its own cell."), .. summary.Notes] };
        return new ExportPlan(model, summary, null, flattenedCells, unresolved);
    }

    /// <summary>Writes a previously-analyzed plan. Never writes a partial file — a refused plan throws
    /// rather than producing a board file that opens and is wrong.</summary>
    public static PcbWriteSummary Write(string filePath, ExportPlan plan)
    {
        if (!plan.CanWrite) throw new InvalidOperationException(plan.Refusal);
        using var writer = new StreamWriter(filePath, append: false, System.Text.Encoding.UTF8);
        return PcbWriter.Write(writer, plan.Model) with { Notes = plan.Summary.Notes };
    }

    /// <summary>The human-readable report — what came out, and everything the format could not carry.</summary>
    public static IReadOnlyList<string> Describe(ExportPlan plan)
    {
        var messages = new List<string>();
        if (plan.Refusal is { } refusal) return [refusal];

        var s = plan.Summary;
        messages.Add(
            $"Wrote {s.Footprints:N0} footprint(s), {s.Segments:N0} track segment(s), {s.Arcs:N0} track arc(s), " +
            $"{s.Vias:N0} via(s), {s.Zones:N0} copper zone(s), {s.Graphics:N0} graphic(s) and {s.Texts:N0} text item(s), " +
            $"at format epoch {PcbLayerNaming.TargetVersion}.");

        if (plan.CellsFlattenedForLackOfPins > 0)
            messages.Add(
                $"{plan.CellsFlattenedForLackOfPins:N0} placed cell(s) declare no pins, so their artwork was " +
                "flattened onto the board rather than written as components — a footprint with no pads is one " +
                "nothing can route to. Give those cells pins (import or a PCell does this) to export them as parts.");

        if (plan.UnresolvedInstanceReferences > 0)
            messages.Add($"{plan.UnresolvedInstanceReferences:N0} instance(s) reference a cell that could not be resolved — not written.");

        if (s.PinsWithNoArtwork > 0)
            messages.Add(
                $"{s.PinsWithNoArtwork:N0} pin(s) sit on no copper shape, so their pads were written at the pin's " +
                "own stated width. Check those pads before fabricating.");

        if (s.CubicsFlattened > 0)
            messages.Add($"{s.CubicsFlattened:N0} cubic curve(s) were flattened to line segments — this format carries no cubic on a track.");

        if (s.HolesKeyholed > 0)
            messages.Add($"{s.HolesKeyholed:N0} hole(s) were written as zero-width slits, which is this format's own representation of a hole.");

        if (s.UnnamedDrills > 0)
            messages.Add(
                $"{s.UnnamedDrills:N0} drilled hole(s) inside a placed cell belong to no pin, so they were written " +
                "as unnamed through-hole pads — mounting and thermal holes survive, but with no pad number.");

        if (s.BitmapsSkipped > 0)
            messages.Add($"{s.BitmapsSkipped:N0} bitmap(s) skipped — this format carries no raster artwork.");

        if (s.UnmappedLayerNames.Count > 0)
            messages.Add(
                $"{s.UnmappedLayerNames.Count:N0} layer(s) had nothing saying where they belong and were written to " +
                $"{PcbLayerNaming.FallbackName}: {string.Join(", ", s.UnmappedLayerNames)}. Set each one's board " +
                "layer name in the technology editor to place it properly.");

        messages.AddRange(s.Notes);
        return messages;
    }

    private static PcbWriteSummary Empty() => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], []);

    private static LayoutView LoadPrimaryLayout(string cellDir)
    {
        var primary = CellFolder.ResolvePrimary(cellDir, ViewType.Layout);
        if (primary.State is not (PrimaryState.SoleFile or PrimaryState.NamedPresent) || primary.ResolvedName is null)
            return new LayoutView();
        var layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        return LayoutPersistence.LoadFromFile(Path.Combine(layoutDir, primary.ResolvedName));
    }
}

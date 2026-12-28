// Flatten Hierarchy (brief-L3c-flatten-and-group.md §2/§3) — framework-free math for turning an
// instance into copies of its sub-cell's contents, transformed into the parent's coordinates.
// Deliberately named "Flatten HIERARCHY" everywhere, never bare "Flatten" — §1's own warning that
// "Flatten" alone collides with Flatten to Polygon (L1e/L1h, a curve becoming a polygon; an unrelated
// operation on an unrelated shape kind).

using CircuitRF.Design.Cells;

namespace CircuitRF.Design.Layout;

public static class LayoutFlatten
{
    /// <summary>
    /// Result of flattening ONE instance by exactly one level (R-L3c-1). Never both non-empty:
    /// an ARRAYED instance (<c>Rows &gt; 1 || Cols &gt; 1</c>) yields <see cref="Instances"/> only
    /// (N = Rows×Cols plain instances, no sub-cell resolution needed at all — R-L3c-1's headline
    /// rule, "an array is a level"); a PLAIN instance yields the sub-cell's own <see cref="Shapes"/>
    /// (transformed into the parent's frame) plus its own <see cref="Instances"/> (composed into the
    /// parent's frame via <see cref="LayoutInstanceTransform.ComposeInstances"/>, CellRef rebased —
    /// "the sub-cell's own instances still become instances of the parent").
    /// </summary>
    /// <para><see cref="Notes"/> carries what a NON-CARDINAL placement angle cost, one line per kind
    /// with a count (brief-L3d-arbitrary-angle-instances.md R-L3d-6) — a promoted rect or rounded
    /// rect, a skipped bitmap, a label whose four-way rotation had to be rounded. Empty for a cardinal
    /// flatten, which loses nothing and therefore says nothing.</para>
    public sealed record OneLevelResult(
        IReadOnlyList<LayoutShape> Shapes,
        IReadOnlyList<LayoutInstance> Instances,
        bool WasArray,
        IReadOnlyList<string>? Notes = null)
    {
        /// <summary>brief-icp-2 — each of <see cref="Instances"/>' LVS path segment (<see cref="LayoutDesignFlatten.PathOf"/>
        /// of the placement in its own cell), index-aligned; null for an array's exploded cells, which carry no path.
        /// A composed instance drops its designator, so the segment is taken from the source placement here.</summary>
        public IReadOnlyList<string>? InstancePaths { get; init; }
    }

    /// <summary>
    /// Flattens <paramref name="inst"/> by exactly one level. <paramref name="parentBaseDir"/> is the
    /// CURRENT document's own <c>layout/</c> directory (<c>LayoutEditorViewModel.InstanceBaseDir</c>)
    /// — both the base <paramref name="inst"/>.CellRef resolves against AND the base any rebased
    /// nested CellRefs are expressed relative to. Returns <c>null</c> when the instance does not
    /// resolve (caller leaves it in place as an instance, per §3's "broken instance survives and is
    /// reported" rule — this same null contract serves both the one-level and all-levels callers).
    /// A bottom-side placement on a technology with no bottom copper is refused the same way
    /// (brief-bsp-1 R-bsp1-4/R-bsp1-10).
    /// </summary>
    /// <param name="tech">The technology the parent is drawn in — what a bottom-side placement's
    /// surface roles are swapped against (R-bsp1-7). Null flattens a bottom placement unswapped and
    /// says so in <see cref="OneLevelResult.Notes"/>.</param>
    /// <param name="elements">Every array inside comes back as its elements, each named as it is in its own cell.</param>
    public static OneLevelResult? FlattenOneLevel(LayoutInstance inst, string parentBaseDir, Technology? tech = null, bool elements = false)
    {
        if (inst.Rows > 1 || inst.Cols > 1)
        {
            var expanded = new List<LayoutInstance>(inst.Rows * inst.Cols);
            for (int row = 0; row < inst.Rows; row++)
            for (int col = 0; col < inst.Cols; col++)
            {
                var (x, y) = LayoutInstanceTransform.ArrayCellOrigin(inst, row, col);
                expanded.Add(new LayoutInstance
                {
                    CellRef = inst.CellRef,
                    X = x, Y = y,
                    RotationDegrees = inst.RotationDegrees, MirrorX = inst.MirrorX, Mag = inst.Mag,
                    Side = inst.Side,   // brief-bsp-1 R-bsp1-1: an array of bottom parts is bottom parts
                    Rows = 1, Cols = 1, PitchX = 0, PitchY = 0,
                    CellInterfaceHash = inst.CellInterfaceHash,   // SL3: exploding an array is not a re-placement
                    StackedDie = inst.StackedDie, FaceDown = inst.FaceDown, StandsOn = inst.StandsOn, StandoffDbu = inst.StandoffDbu, GapFill = inst.GapFill, Lands = inst.Lands,
                });
            }
            return new OneLevelResult([], expanded, WasArray: true);
        }

        var res = CellLayoutResolver.Resolve(inst, parentBaseDir, tech);
        if (res.State != CellLayoutState.Resolved) return null;

        // R-bsp1-10: the shapes of a bottom placement come out of the side-swapped view, already on
        // the bottom roles; its own instances are composed from the view as STORED, because the
        // swapped view's have the placement's side composed into them already and ComposeInstances
        // composes it again.
        var subView = res.View!;
        var subBaseDir = CellHierarchy.LayoutBaseDirOf(res.ResolvedCellDir!);

        // R-L3d-6/7. A cardinal placement maps axes onto axes and every shape survives as its own
        // type, exactly as it did before L3d — `rotates` is false and nothing below changes. A
        // non-cardinal one does not, so the shapes whose TYPE presumes axis alignment are promoted
        // first (or, for a bitmap, skipped), and the walk itself refuses them if this is ever got
        // wrong rather than emitting a bounding box that looks like artwork.
        double instDeg = inst.RotationDegrees;
        bool rotates = !LayoutAngle.TryCardinal(instDeg, out _);

        var shapes = new List<LayoutShape>(subView.Shapes.Count);
        var pointTransform = new LayoutCoordinateTransform(
            (x, y) => LayoutInstanceTransform.TransformPoint(x, y, inst, 0, 0),
            m => (long)Math.Round(m * inst.Mag),
            RotatesAxes: rotates);

        int promoted = 0, bitmapsSkipped = 0;
        foreach (var shape in subView.Shapes)
        {
            if (IsCellBoundaryMarker(shape)) continue;
            if (rotates && LayoutRotationPromotion.CannotRotate(shape)) { bitmapsSkipped++; continue; }

            var clone = LayoutGeometry.Clone(shape);
            if (rotates)
            {
                var carrier = LayoutRotationPromotion.Promote(clone);
                if (!ReferenceEquals(carrier, clone)) { promoted++; clone = carrier; }
            }
            // R-bsp1-9: text in a mirrored placement keeps its reading direction — its centre is
            // carried through the mirror and the glyphs are not reflected.
            if (inst.MirrorX && clone is LabelShape mirroredLabel)
            {
                shapes.Add(LayoutInstanceTransform.TransformLabel(mirroredLabel, inst, 0, 0));
                continue;
            }
            LayoutCoordinateWalk.Transform(clone, pointTransform);
            if (inst.MirrorX) FlipBulgeSigns(clone);
            // A label's own angle carries the placement's exactly — LabelShape.RotationDegrees was
            // widened past the cardinals on 2026-08-25, so this no longer rounds and no longer needs
            // to report that it did. (LayoutCoordinateWalk moves the anchor; the angle is not a
            // coordinate, so it is composed here.)
            if (rotates && clone is LabelShape lbl)
                lbl.RotationDegrees += instDeg;
            shapes.Add(clone);
        }

        var notes = RotationNotes(instDeg, promoted, bitmapsSkipped);
        if (res.SideNotes.Count > 0) notes = [.. notes ?? [], .. res.SideNotes];

        var instances = new List<LayoutInstance>(subView.Instances.Count);
        var paths = new List<string>(subView.Instances.Count);
        int index = 0;
        foreach (var subInst in res.SourceView!.Instances)
        {
            string path = LayoutDesignFlatten.PathOf(subInst, index++);
            foreach (var (composed, element) in LayoutInstanceTransform.ComposeEach(inst, 0, 0, subInst, elements))
            {
                composed.CellRef = RebaseCellRef(subInst.CellRef, subBaseDir, parentBaseDir);
                paths.Add(path + element);
                instances.Add(composed);
            }
        }

        return new OneLevelResult(shapes, instances, WasArray: false, notes) { InstancePaths = paths };
    }

    /// <summary>One line per KIND with a count, never one line per shape — the same reporting shape
    /// every interchange path in §8 already uses. Null when a cardinal flatten lost nothing.</summary>
    private static IReadOnlyList<string>? RotationNotes(double deg, int promoted, int bitmapsSkipped)
    {
        if (promoted == 0 && bitmapsSkipped == 0) return null;
        var notes = new List<string>(3);
        string at = $"at {deg:0.###}°";
        if (promoted > 0)
            notes.Add($"{promoted} rectangle(s)/rounded rectangle(s) became polygons or curves {at} — a rotated rectangle is not a rectangle.");
        if (bitmapsSkipped > 0)
            notes.Add($"{bitmapsSkipped} reference image(s) skipped {at} — a bitmap cannot be rotated.");
        return notes;
    }

    /// <summary>
    /// R-L3c-2: rotation alone leaves an Arc edge's bulge unchanged (it is a dimensionless
    /// sweep-angle descriptor, not a coordinate — <see cref="LayoutCoordinateWalk"/> never touches
    /// it), but a MIRROR reverses which side of the chord the arc bulges toward, so the sign must
    /// flip. Applies to every Arc-kind edge on a <see cref="CurveShape"/> or <see cref="PathShape"/>;
    /// a no-op for every other shape kind (nothing else has edges).
    /// </summary>
    public static void FlipBulgeSigns(LayoutShape shape)
    {
        List<LayoutEdge>? edges = shape switch
        {
            CurveShape c => c.Edges,
            PathShape p  => p.Edges,
            _            => null,
        };
        if (edges is null) return;
        foreach (var e in edges)
            if (e.Kind == EdgeKind.Arc)
                e.Bulge = -e.Bulge;
    }

    /// <summary>Rebases a CellRef known relative to <paramref name="fromDir"/> so it is relative to
    /// <paramref name="toDir"/> instead — mirrors <c>LayoutFragment.RebaseInstances</c>'s exact
    /// algorithm and fallback (keep the original string on any path-resolution failure, e.g. a
    /// different drive on Windows, rather than throwing or silently producing a wrong path).</summary>
    internal static string RebaseCellRef(string cellRef, string fromDir, string toDir)
    {
        if (string.IsNullOrEmpty(cellRef) || string.IsNullOrEmpty(fromDir) || string.IsNullOrEmpty(toDir))
            return cellRef;
        // A ws:// reference does not MEAN anything relative to a directory — it is an alias plus a
        // path inside the workspace that alias names — so rebasing it is both unnecessary and
        // destructive. It survives a move within one workspace untouched (MW2 R-mw2-2).
        if (Workspace.ExternalCellRef.IsExternalRef(cellRef)) return cellRef;
        try
        {
            string abs = CircuitRF.Core.RefPath.Resolve(fromDir, cellRef);
            return Path.GetRelativePath(Path.GetFullPath(toDir), abs);
        }
        catch
        {
            return cellRef;
        }
    }

    // ── Flatten Hierarchy — all levels (§3) ─────────────────────────────────────────────────────

    /// <summary>Refuse a Flatten-All-Levels operation outright above this many resulting shapes,
    /// per R-L3c-4 — "rather than producing a layout the editor cannot open." 500,000 matches the
    /// "pathological/full chip" scale this codebase already treats as the outer edge of what the
    /// editor is expected to open at all (see the L2a/L2b/L2c 500k benchmark rows in src/Ui/CLAUDE.md);
    /// there is nothing sacred about the exact number beyond "the same order of magnitude as the
    /// largest layout this editor has ever been asked to hold."</summary>
    public const long FlattenAllLevelsHardCeiling = 500_000;

    /// <summary>Result of recursively flattening every level of an instance's hierarchy (§3). A
    /// broken or unresolvable instance ANYWHERE in the tree — including <c>inst</c> itself — is left
    /// in place as one entry of <see cref="SurvivingInstances"/> rather than dropped; partial success
    /// with a clear report beats an all-or-nothing failure on a large design (§3's own wording).</summary>
    public sealed record AllLevelsResult(
        IReadOnlyList<LayoutShape> Shapes,
        IReadOnlyList<LayoutInstance> SurvivingInstances,
        IReadOnlyList<string>? Notes = null)
    {
        /// <summary>The placements left out because their cell is a chip where it is placed (<see cref="Footprints.ChipCells"/>): its
        /// shapes are on its own technology's layers and are no artwork of this one's. In the parent's frame, as
        /// <see cref="SurvivingInstances"/> are.</summary>
        public IReadOnlyList<LeftOutChip> Chips { get; init; } = [];

        /// <summary>The lands under the bumps of those that are inside the flattened cell (<see cref="Footprints.BumpLands"/>). They are the
        /// placement's, so whoever keeps the placements must not keep these too. The flattened instance's own are its parent's to add.</summary>
        public IReadOnlyList<LayoutShape> Lands { get; init; } = [];

        /// <summary>Everything the instance puts on the layers of the layout that places it.</summary>
        public IReadOnlyList<LayoutShape> ShapesAndLands => Lands.Count == 0 ? Shapes : [.. Shapes, .. Lands];
    }

    /// <summary>A chip a flatten left out, and the cell it places.</summary>
    public readonly record struct LeftOutChip(LayoutInstance Instance, string CellDir);

    /// <summary>
    /// R-L3c-4: computes the FULL resulting shape count before anything is mutated, honouring the
    /// same array-multiplies-a-level and depth-cap (<see cref="CellHierarchy.MaxDepth"/>) rules
    /// <see cref="FlattenAllLevels"/> itself uses, WITHOUT ever materializing more than one array
    /// cell's worth of shapes — an array's per-cell count is computed exactly once and multiplied by
    /// <c>Rows×Cols</c>, so this stays cheap even for a design whose true resulting count would be in
    /// the millions. Returns <c>-1</c> the moment the running total would exceed <paramref
    /// name="ceiling"/> (a sentinel, not an exact over-ceiling count — the caller only needs to know
    /// "too big," never by how much) rather than continuing to accumulate a number that could overflow
    /// <see cref="long"/> for a sufficiently large nested-array design.
    /// </summary>
    public static long CountResultingShapes(LayoutInstance inst, string parentBaseDir, long ceiling = FlattenAllLevelsHardCeiling,
                                            Technology? tech = null)
    {
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return CountRecursive(inst, parentBaseDir, visiting, 0, ceiling, 0.0, tech);
    }

    /// <param name="accumulatedDeg">The composed placement angle of every level ABOVE this one. Only
    /// its cardinality matters here (a bitmap survives a chain of cardinal placements and no other
    /// kind), and mirroring only flips the sign of a summand — which cannot turn a cardinal sum into a
    /// non-cardinal one — so this accumulates by plain addition rather than reproducing
    /// <see cref="LayoutInstanceTransform.ComposeInstances"/>'s mirror-sensitive rule.</param>
    private static long CountRecursive(LayoutInstance inst, string baseDir, HashSet<string> visiting, int depth, long ceiling,
                                       double accumulatedDeg, Technology? tech)
    {
        if (depth >= CellHierarchy.MaxDepth) return 0;   // depth-capped instance contributes no shapes, survives as-is

        if (inst.Rows > 1 || inst.Cols > 1)
        {
            long mult = (long)Math.Max(1, inst.Rows) * Math.Max(1, inst.Cols);
            var oneCell = new LayoutInstance
            {
                CellRef = inst.CellRef, RotationDegrees = inst.RotationDegrees, MirrorX = inst.MirrorX, Mag = inst.Mag,
                Side = inst.Side, Rows = 1, Cols = 1, StackedDie = inst.IsOwnDie,
            };
            long perCell = CountRecursive(oneCell, baseDir, visiting, depth + 1, ceiling, accumulatedDeg, tech);
            if (perCell < 0) return -1;
            if (perCell == 0) return 0;
            try
            {
                long total = checked(perCell * mult);
                return total > ceiling ? -1 : total;
            }
            catch (OverflowException) { return -1; }
        }

        var res = CellLayoutResolver.Resolve(inst, baseDir, tech);
        if (res.State != CellLayoutState.Resolved) return 0;   // unresolvable → survives, contributes no shapes
        if (Footprints.ChipCells.IsChip(inst, res.SourceView!, res.ResolvedCellDir!, tech)) return 0;   // left out whole

        if (!visiting.Add(res.ResolvedCellDir!)) return 0;      // cycle → treated the same as unresolvable

        // res.View.Instances' own CellRefs are stored relative to the SUB-CELL's own layout/ folder
        // (CellHierarchy.LayoutBaseDirOf), never the caller's baseDir — the exact one-level-too-shallow
        // pitfall R-L3a-2's own history already names once. FlattenAllRecursive avoids this because it
        // reads FlattenOneLevel's ALREADY-REBASED oneLevel.Instances instead of these raw ones; this
        // count-only walk resolves the raw list directly, so it must rebase the base dir itself.
        string subBaseDir = CellHierarchy.LayoutBaseDirOf(res.ResolvedCellDir!);
        // Counted the same way FlattenOneLevel emits (below) — a preview that promised three shapes
        // and produced one would be a worse bug than the one being fixed.
        double effectiveDeg = accumulatedDeg + inst.RotationDegrees;
        bool rotates = !LayoutAngle.TryCardinal(effectiveDeg, out _);
        long count = 0;
        foreach (var s in res.View!.Shapes)
        {
            if (IsCellBoundaryMarker(s)) continue;
            if (rotates && LayoutRotationPromotion.CannotRotate(s)) continue;
            count++;
        }
        foreach (var subInst in res.View.Instances)
        {
            long sub = CountRecursive(subInst, subBaseDir, visiting, depth + 1, ceiling, effectiveDeg, tech);
            if (sub < 0) { visiting.Remove(res.ResolvedCellDir!); return -1; }
            count += sub;
            if (count > ceiling) { visiting.Remove(res.ResolvedCellDir!); return -1; }
        }
        visiting.Remove(res.ResolvedCellDir!);
        return count;
    }

    /// <summary>
    /// A shape that describes the sub-cell's own BOUNDARY rather than its artwork, and therefore does
    /// not survive the cell being dissolved (owner report, 2026-08-09: "when I flatten an MLIN
    /// component, ports appear in the flattened geometry and it says 3 shapes — flattening only
    /// creates geometry").
    ///
    /// <para>Today that is exactly one thing: an <see cref="LabelShape.IsPort"/> label. A port is a
    /// statement about a cell's TERMINALS — where something connects to it. Flatten dissolves the
    /// cell, so its terminals stop existing as terminals; carrying them up turns them into ports of
    /// the PARENT, which is not merely untidy but actively wrong: <c>EmPortExtraction</c> reads the
    /// top level's own <c>IsPort</c> labels, so a flattened MLIN would contribute two extra EM ports
    /// named after its pins, and (because a generated PCell names its pins "1" and "2") collide with
    /// the parent's own P1/P2 numbering — a collision that is refused by name at Simulate, far from
    /// the Flatten that caused it.</para>
    ///
    /// <para><b>An ordinary (non-port) label is deliberately NOT dropped.</b> It is real annotation
    /// the author drew, and <c>GerberExport</c> converts one into silkscreen artwork — dropping it
    /// here would silently delete silkscreen text from every sub-cell on a Gerber export, which is a
    /// worse failure than the one this fixes. A generated PCell cell contains no ordinary labels, so
    /// this distinction costs the reported case nothing.</para>
    ///
    /// <para><b>A component-declared EM port is not a boundary marker</b> (brief-dfr26-7 R-dfr26-7-3): a label
    /// flagged <see cref="LabelShape.EmPort"/> is a port the component asks to be in its PARENT's EM problem, so it
    /// is carried up, transformed, like artwork.</para>
    /// </summary>
    private static bool IsCellBoundaryMarker(LayoutShape shape) => shape is LabelShape { IsPort: true, EmPort: false };

    /// <summary>
    /// How many shapes <see cref="FlattenOneLevel"/> would emit for a plain (non-array) instance —
    /// the outcome preview R-L3c-1a bakes into the Flatten Hierarchy menu item's own label. Null when
    /// the instance is an array (that preview counts INSTANCES, not shapes) or does not resolve.
    ///
    /// <para><b>It shares <see cref="IsCellBoundaryMarker"/> with the emit loop, and that is the whole
    /// point of it existing</b> (owner report, 2026-08-09: "the Flatten Hierarchy menu says 3 shapes,
    /// Flatten All says 1"). The preview previously read <c>subView.Shapes.Count</c> directly while its
    /// own doc comment claimed to be "computed from the SAME FlattenOneLevel path the commit uses" — it
    /// was re-deriving the count a second way, so the day the emit gained a rule the preview did not,
    /// the two silently disagreed. Any future rule about what does or does not survive a flatten goes
    /// in that one predicate and both sides pick it up.</para>
    /// </summary>
    public static long? CountOneLevelShapes(LayoutInstance inst, string parentBaseDir, Technology? tech = null)
    {
        ArgumentNullException.ThrowIfNull(inst);
        if (inst.Rows > 1 || inst.Cols > 1) return null;

        var res = CellLayoutResolver.Resolve(inst, parentBaseDir, tech);
        if (res.State != CellLayoutState.Resolved) return null;

        // R-L3d-6: a non-cardinal placement drops bitmaps, so the PREVIEW must drop them too — the
        // whole reason this method exists is that a preview promising N and emitting N-1 is its own bug.
        bool rotates = !LayoutAngle.TryCardinal(inst.RotationDegrees, out _);
        long count = 0;
        foreach (var shape in res.View!.Shapes)
        {
            if (IsCellBoundaryMarker(shape)) continue;
            if (rotates && LayoutRotationPromotion.CannotRotate(shape)) continue;
            count++;
        }
        return count;
    }

    /// <summary>
    /// brief-em3d-87 R-em3d87-1 — the <c>.clay</c> files flattening <paramref name="view"/> (at <paramref name="clayPath"/>) reads:
    /// every sub-cell's primary layout, at every level, each once, resolved exactly as <see cref="FlattenAllLevels"/> resolves
    /// it. <paramref name="clayPath"/> itself is not in the list. A cell held only in memory (a headless run's generated cell)
    /// has no file and is left out.
    /// </summary>
    public static IReadOnlyList<string> FilesRead(LayoutView view, string clayPath) => Files(view, clayPath, held: false);

    /// <summary>The files the cells <see cref="FilesRead"/> leaves out would be: each cell held only in memory, by its layout's path.</summary>
    internal static IReadOnlyList<string> FilesHeld(LayoutView view, string clayPath)
        => GeneratedCellOverlay.IsEmpty ? [] : Files(view, clayPath, held: true);

    private static IReadOnlyList<string> Files(LayoutView view, string clayPath, bool held)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(LayoutView v, string baseDir, int depth)
        {
            if (depth >= CellHierarchy.MaxDepth) return;
            foreach (var inst in v.Instances)
            {
                // Which FILES are read does not depend on a placement's side; no technology is needed.
                var res = CellLayoutResolver.Resolve(inst, baseDir, tech: null);
                if (res.State != CellLayoutState.Resolved || res.ResolvedCellDir is not { } dir || !seen.Add(dir)) continue;
                string? file = CellFolder.ResolvePrimary(dir, ViewType.Layout).ResolvedName is { } name
                    ? Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Layout), name) : null;
                bool onDisk = file is not null && File.Exists(file);
                if (!held && onDisk) files.Add(Path.GetFullPath(file!));
                if (held && !onDisk && GeneratedCellOverlay.TryGetView(dir, out _))
                    files.Add(Path.GetFullPath(Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Layout),
                                                            Path.GetFileName(dir) + CellFolder.ViewExtension(ViewType.Layout))));
                if (res.View is { } sub) Walk(sub, CellHierarchy.LayoutBaseDirOf(dir), depth + 1);
            }
        }
        Walk(view, Path.GetDirectoryName(Path.GetFullPath(clayPath)) ?? "", 0);
        return files;
    }

    /// <summary>
    /// Recursively flattens EVERY level of <paramref name="inst"/>'s hierarchy — the one-shot path for
    /// users who genuinely want geometry (§2's R-L3c-1 note: "Flatten All Levels still goes all the
    /// way in one action"). Reuses <see cref="FlattenOneLevel"/> at every step (never a second
    /// traversal), recursing into both an array's exploded cells and a plain instance's own nested
    /// instances — both already come back rebased to <paramref name="parentBaseDir"/> by
    /// <see cref="FlattenOneLevel"/>, so every recursive call shares that same base dir. A cycle-guard
    /// stack (<c>visiting</c>, scoped to the current recursion branch — NOT global, so two SIBLING
    /// instances referencing the same cell are not mistaken for a cycle) mirrors
    /// <see cref="CellHierarchy.ResolveForWalk"/>'s own pattern; <see cref="CellHierarchy.MaxDepth"/>
    /// is the depth backstop, same as everywhere else in this codebase a hierarchy is walked.
    /// <b>Always succeeds</b> — including when <paramref name="inst"/> itself cannot be resolved, in
    /// which case the result is simply "no shapes, one surviving instance: <paramref name="inst"/>
    /// itself" — because per §3, a broken instance ANYWHERE in the tree, not excluding the root, is
    /// left in place and reported rather than failing the whole operation.
    /// </summary>
    /// <param name="tech">The technology the parent is drawn in (brief-bsp-1 R-bsp1-7), passed to every
    /// level's <see cref="FlattenOneLevel"/>. A chip of another technology, <paramref name="inst"/> included, is left out and listed in
    /// <see cref="AllLevelsResult.Chips"/>; to read one, pass its own technology.</param>
    public static AllLevelsResult FlattenAllLevels(LayoutInstance inst, string parentBaseDir, Technology? tech = null)
        => FlattenAllLevels(inst, parentBaseDir, tech, null, null);

    /// <summary>
    /// brief-icp-2 R-icp2-1 — <see cref="FlattenAllLevels(LayoutInstance, string, Technology?)"/>, leaving out every instance
    /// whose LVS path (<paramref name="path"/> for <paramref name="inst"/>, its children's joined below it by <c>/</c>) is in
    /// <paramref name="exclude"/>: an EM setup's cut instances, which leave the solved problem and never the file. With no
    /// exclusion (or no path) the walk is exactly the one above. An array's elements are <c>path[row,col]</c>, as the parts and
    /// packages in them are named; a component port is refused on an arrayed placement.
    /// </summary>
    public static AllLevelsResult FlattenAllLevels(LayoutInstance inst, string parentBaseDir, Technology? tech, string? path,
                                                   IReadOnlySet<string>? exclude)
    {
        var shapes = new List<LayoutShape>();
        var surviving = new List<LayoutInstance>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();
        var chips = new List<LeftOutChip>();
        var lands = new List<LayoutShape>();
        FlattenAllRecursive(inst, parentBaseDir, visiting, 0, shapes, surviving, chips, lands, notes, tech,
                            exclude is { Count: > 0 } ? path : null, exclude);
        return new AllLevelsResult(shapes, surviving, notes.Count > 0 ? notes : null) { Chips = chips, Lands = lands };
    }

    private static void FlattenAllRecursive(LayoutInstance inst, string baseDir, HashSet<string> visiting, int depth,
        List<LayoutShape> shapes, List<LayoutInstance> surviving, List<LeftOutChip> chips, List<LayoutShape> lands,
        List<string> notes, Technology? tech,
        string? path = null, IReadOnlySet<string>? exclude = null)
    {
        if (path is not null && exclude!.Contains(path)) return;
        if (depth >= CellHierarchy.MaxDepth) { surviving.Add(inst); return; }

        bool isArray = inst.Rows > 1 || inst.Cols > 1;
        string? resolvedDir = null;
        if (!isArray)
        {
            var res = CellLayoutResolver.Resolve(inst, baseDir, tech);
            if (res.Refusal is { } refusal) notes.Add(refusal);
            if (res.State != CellLayoutState.Resolved) { surviving.Add(inst); return; }
            resolvedDir = res.ResolvedCellDir;
            if (Footprints.ChipCells.IsChip(inst, res.SourceView!, resolvedDir!, tech)) { chips.Add(new LeftOutChip(inst, resolvedDir!)); return; }
            if (!visiting.Add(resolvedDir!)) { surviving.Add(inst); return; }   // cycle — leave in place
        }

        var oneLevel = FlattenOneLevel(inst, baseDir, tech, elements: path is not null);
        if (oneLevel is null)
        {
            surviving.Add(inst);
            if (resolvedDir is not null) visiting.Remove(resolvedDir);
            return;
        }

        shapes.AddRange(oneLevel.Shapes.Where(s => s.Generated != BoardShape.ModuleEdgeTag));
        if (oneLevel.Notes is { } levelNotes) notes.AddRange(levelNotes);
        if (!isArray) lands.AddRange(Footprints.BumpLands.Of(oneLevel.Instances, baseDir, tech));
        for (int i = 0; i < oneLevel.Instances.Count; i++)
        {
            string? sub = path is null ? null : isArray ? path + LayoutInstanceTransform.ElementName(i / Math.Max(1, inst.Cols), i % Math.Max(1, inst.Cols))
                        : oneLevel.InstancePaths is { } segs ? $"{path}/{segs[i]}" : null;
            FlattenAllRecursive(oneLevel.Instances[i], baseDir, visiting, depth + 1, shapes, surviving, chips, lands, notes, tech, sub, exclude);
        }

        if (resolvedDir is not null) visiting.Remove(resolvedDir);
    }
}

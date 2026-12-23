namespace CircuitRF.Engine.Mom;

/// <summary>R17's three outcomes. <see cref="Refused"/> means the mesh was built and counted but the
/// problem must not be solved — the count is the whole point of building it.</summary>
public enum PlanarBudgetVerdict
{
    Ok,
    Warn,
    Refused,
}

/// <summary>
/// R-msh-8 — <b>everything the panel shows, computed in the engine</b>, the same rule
/// <see cref="EmMeshReport"/> already follows: report it from the layer that knows, so the UI has
/// nothing to recompute and the two cannot disagree.
/// </summary>
/// <param name="Mesh">The cells, their order, and the rooftop pairs.</param>
/// <param name="CellCount">Rectangles. <b>Not N</b> — see <paramref name="UnknownCount"/>.</param>
/// <param name="UnknownCount">
/// R-msh-6 — <b>N, the number of BASIS FUNCTIONS L8c will produce, which is not the cell count.</b>
/// A rooftop spans a <i>pair</i> of adjacent cells, so N is the number of shared internal edges. On
/// a rectangular grid that is roughly 2× the cell count, and reporting cells while budgeting basis
/// functions would be a factor-of-two error in the one number this whole slice exists to produce.
/// <b>R17's ceiling is about this number</b>, because it is the matrix dimension: N unknowns cost
/// N² × 16 bytes.
/// </param>
/// <param name="CellsPerLayer">Parallel to <c>Mesh.LayerNames</c>.</param>
/// <param name="UnknownsPerLayer">Parallel to <c>Mesh.LayerNames</c>.</param>
/// <param name="MinCellEdgeM">Shortest cell edge anywhere, metres.</param>
/// <param name="MaxCellEdgeM">Longest cell edge anywhere, metres — the quantity λ_g/N caps.</param>
/// <param name="CellsAcrossNarrowestConductor">
/// R-msh-4, measured on the mesh that was actually produced: the fewest cells in any contiguous run
/// along a grid row or column. On Manhattan artwork this is exactly "cells across the narrowest
/// conductor". On staircased artwork a one-cell run can also come from the tip of a staircased
/// diagonal, which is honest information rather than a defect — the number is reported, never
/// silently enforced.
/// </param>
/// <param name="NarrowestConductorWidthM">The narrowest conductor dimension the mesher measured from
/// the geometry, before any grid existed — what the transverse cell size was derived from.</param>
/// <param name="FrequencyHz">
/// D4 — <b>the frequency λ_g was taken at, named in the report</b>, so a user who widens the sweep
/// and sees N change is not left guessing why.
///
/// <para><b>This is the MESH frequency, not the sweep's top</b> — the two coincide only while
/// <see cref="PlanarMeshSettings.MeshFrequencyHz"/> is unset (the default). Reporting the sweep's
/// top once that control exists would claim a mesh was sized somewhere it was not.</para>
/// </param>
/// <param name="GuidedWavelengthM">λ_g in the local dielectric at that frequency.</param>
/// <param name="MaxCellSizeM">The λ_g/N cap that produced <paramref name="MaxCellEdgeM"/>.</param>
/// <param name="EdgeReferenceLengthM">R-msh-5 — the length the edge cell is a fraction OF.</param>
/// <param name="StaircasedPolygons">How many input polygons were not Manhattan. <b>Under
/// <see cref="PlanarBoundaryCells.Staircase"/> they are approximated by a staircase (D2) and zero
/// means the mesh tiles its input exactly; under <see cref="PlanarBoundaryCells.Conformal"/> they are
/// CUT rather than staircased, so this counts the polygons the cut cells were built for</b> and the
/// tiling question is answered by <paramref name="StaircaseFallbackCells"/> instead.</param>
/// <param name="ViaUnknownCount">L9c — how many of <paramref name="UnknownCount"/> are VERTICAL
/// (via) bases. They sit at the END of the unknown vector (R-via-5), so the horizontal unknowns are
/// <c>UnknownCount − ViaUnknownCount</c> and their indices are unchanged by adding a via.</param>
/// <param name="Verdict">R17.</param>
/// <param name="Refusal">Non-null only when <paramref name="Verdict"/> is
/// <see cref="PlanarBudgetVerdict.Refused"/>. Names the predicted N, the ceiling, and what to change.</param>
/// <param name="Notes">Human-readable remarks: the staircasing note, the R-msh-8a analytic-model
/// notes, the warning band, anything auto-derived a user would otherwise have to guess at.</param>
/// <param name="BoundaryCells">
/// <b>Which boundary model produced this mesh.</b> Reported rather than inferred, because every
/// number in this report means a different thing under the two and a <c>.snp</c> produced under one
/// is not current for the other (<c>EmSnpProvenance.MeshHash</c> hashes it for exactly that reason).
/// </param>
/// <param name="CutCellCount">How many cells follow the metal rather than the grid — i.e. carry a
/// <see cref="PlanarCell.Region"/>. Zero on a Manhattan layout under either model.</param>
/// <param name="MergedSliverCount">R-cut-3 — how many sliver cells were absorbed into a neighbour. A
/// mesher that silently re-shapes cells is worse than one that says it did.</param>
/// <param name="StaircaseFallbackCells">
/// <b>How many cells the conformal pass refused to cut and left on L8b's staircase decision</b> —
/// a cell touched by two drawn shapes, by a hole ring, or whose clipped region is met by the outline
/// in more than one run in BOTH directions at once. §2 requires each of those be a refusal or a
/// refinement instruction and never a silently-wrong cell; this is the count that makes it the
/// latter, and refining the mesh drives it to zero.
///
/// <para><b>Its meaning NARROWED at brief-convex-decomposition.md's M1</b> and the count is a
/// strictly smaller set than before: it used to include every cell whose clipped region was
/// non-convex, and convexity turned out to be a sufficient test being used as a necessary one. A
/// cell that is describable in one direction only is now CUT and counted by
/// <paramref name="OneDirectionCells"/> instead.</para>
/// </param>
/// <param name="OneDirectionCells">R-cvx-2 — cells that follow the metal but carry a basis in ONE
/// current direction only, because the outline crosses them twice along the other axis. A different
/// event from a staircased cell and reported apart from it.</param>
/// <param name="DetailFloorM">ANT-2's detail floor in metres — λ_g ÷
/// <see cref="PlanarMeshSettings.DetailFloorDivisor"/>, at the same λ_g the cell-size cap uses. 0
/// when the control is off, or when there is no frequency for it to be relative to.</param>
/// <param name="ShapesBelowDetailFloor">How many drawn shapes measure narrower than
/// <paramref name="DetailFloorM"/> in at least one axis, and so were not allowed to set the pitch.
/// They are still meshed — the floor changes what the geometry may ASK for, never what is drawn.</param>
/// <param name="LongestEdgeFanCells">
/// <b>The longest edge fan, in cells</b> — the quantity that actually costs, because a tensor product
/// turns one graded cell into a gridline across the whole part. It is what M2 shortens, and reporting
/// the growth ratio without it leaves the arithmetic to the reader.
/// </param>
/// <param name="MeshedAreaM2">Σ of the cells' areas — <b>the tiling gate's own quantity</b> (R-cut-1).
/// Against the drawn artwork's area it is the mesh's area error, which L8b measured at 0.47–0.59% on
/// the shipping tapers and which conformal cells are meant to take to round-off.</param>
/// <param name="Budget">
/// <b>MIM-13 — the whole budget in one paragraph, written BEFORE anything is solved.</b> Cells and
/// unknowns, split per level and bulk-against-fan, against BOTH ceilings with the one that governs
/// named.
///
/// <para>It exists because the three things a user conflates into "the mesh is bad" are separate and
/// only one of them is visible today: the count, where the count came from, and which ceiling the
/// count is judged against. A refusal after a minute of waiting says the first; this says all three
/// in the second it takes to mesh, so "I can see this is 1.9× over, let me coarsen" replaces "I
/// waited and then it refused". Emitted from the MESH — the fill has not run and must not have to.</para>
/// </param>
/// <param name="Findings">
/// <b>EM-SEV, for the mesher's own sentences.</b> <paramref name="Notes"/> is every finding's text
/// in order and stays the spelling most call sites read; this is the same list WITH each sentence's
/// class, so a mesher warning survives the trip to the Messages panel instead of arriving at the
/// weight of the core count. Null on a report built before this existed — <see cref="AllFindings"/>
/// is what to read, and it falls back to "every note is a Note".
/// </param>
/// <param name="CeilingUnknowns">The ceiling this verdict was judged against — <c>UnknownCeiling</c>
/// or <c>AcceleratedUnknownCeiling</c>. Reported rather than re-derived: which one applies is
/// <c>SurfaceMesher.UsesAcceleratedCeiling</c>'s answer and a second copy of it would drift.</param>
/// <param name="AcceleratedCeiling">Whether <paramref name="CeilingUnknowns"/> is the accelerated
/// one.</param>
/// <param name="GridLinesX">Gridlines in x, the grid that was actually built.</param>
/// <param name="GridLinesY">Gridlines in y.</param>
/// <param name="BulkGridLinesX">
/// <b>What x would have been with no edge fan</b>, from the same <c>BuildGridLines</c> call with
/// grading off — measured, not estimated, and equal to <paramref name="GridLinesX"/> when the edge
/// mesh is off. A tensor product turns one graded cell into a gridline across the whole part, so the
/// difference between these two numbers IS what the edge mesh costs, in the only unit a tensor grid
/// has one in.
/// </param>
/// <param name="BulkGridLinesY">The same in y.</param>
/// <param name="RimFraction">
/// <b>How much of this artwork is rim</b> — the metal's own perimeter times the bulk pitch, over the
/// metal's area, clamped to 1. A three-turn spiral of 10 µm metal meshed at a 5 µm pitch is 1.0:
/// every cell across it touches an edge and there is no interior at all. A patch is a few percent.
/// It is the discriminator for whether turning the edge mesh off is a small approximation or the
/// whole current distribution, and it is measured from the polygons rather than from the mesh so it
/// means the same thing with the edge mesh on or off.
/// </param>
public sealed record PlanarMeshReport(
    PlanarMesh            Mesh,
    int                   CellCount,
    int                   UnknownCount,
    IReadOnlyList<int>    CellsPerLayer,
    IReadOnlyList<int>    UnknownsPerLayer,
    double                MinCellEdgeM,
    double                MaxCellEdgeM,
    int                   CellsAcrossNarrowestConductor,
    double                NarrowestConductorWidthM,
    double                FrequencyHz,
    double                GuidedWavelengthM,
    double                MaxCellSizeM,
    double                EdgeReferenceLengthM,
    int                   StaircasedPolygons,
    int                   ViaUnknownCount,
    PlanarBudgetVerdict   Verdict,
    string?               Refusal,
    IReadOnlyList<string> Notes,
    PlanarBoundaryCells   BoundaryCells          = PlanarBoundaryCells.Staircase,
    int                   CutCellCount           = 0,
    int                   MergedSliverCount      = 0,
    int                   StaircaseFallbackCells = 0,
    double                MeshedAreaM2           = 0,
    int                   OneDirectionCells      = 0,
    double                DetailFloorM           = 0,
    int                   ShapesBelowDetailFloor = 0,
    int                   LongestEdgeFanCells    = 0,
    string                Budget                 = "",
    IReadOnlyList<EmFinding>? Findings           = null,
    int                   CeilingUnknowns        = 0,
    bool                  AcceleratedCeiling     = false,
    int                   GridLinesX             = 0,
    int                   GridLinesY             = 0,
    int                   BulkGridLinesX         = 0,
    int                   BulkGridLinesY         = 0,
    double                RimFraction            = 0)
{
    /// <summary>True when the problem may be handed to a solver — R17's gate, asked once.</summary>
    public bool CanSolve => Verdict != PlanarBudgetVerdict.Refused;

    /// <summary>
    /// <b>CAP-1 follow-up — the run is past the MACHINE's own memory</b> (the limit the run service took from
    /// physical memory or Settings ▸ Solvers, <see cref="SurfaceMesher.LimitOwner"/>). Not a refusal:
    /// <see cref="CanSolve"/> stays true, the report carries a warning, and the run asks before it starts.
    /// </summary>
    public bool PastMachineLimit { get; init; }

    /// <summary>
    /// <b>PMS-3 — the via-joined stacked regions this mesh qualifies</b>, whether or not
    /// <see cref="PlanarMeshSettings.StackedRegions"/> merged them (<see cref="PlanarMesh.Stacks"/> is non-empty only
    /// when it did).
    /// </summary>
    public int StackedRegionCount { get; init; }

    /// <summary>PMS-3 — the unknowns merging those regions removes (removed, when the setting is on).</summary>
    public int StackedUnknownsSaved { get; init; }

    /// <summary><b>PMS-4 — this mesh was built on the local grid</b> (<see cref="PlanarMeshSettings.LocalGrid"/>). Its cells
    /// may be blocks of the shared grid; <see cref="PlanarMesh.HasBlocks"/> says whether any is.</summary>
    public bool LocalGrid { get; init; }

    /// <summary>PMS-4 — faces meeting more than one neighbouring face on the local grid: the coarse side of every
    /// refinement step, counted once per (cell, side). 0 on a tensor grid.</summary>
    public int RefinementSteps { get; init; }

    /// <summary>PMS-4 — the local grid's blocks, empty ones included; 0 on a tensor grid.</summary>
    public int LocalGridBlocks { get; init; }

    /// <summary>PMS-4 — of every crossing of an interior x-line with metal, the share where the line is a cell boundary
    /// on the local grid. 1 on a tensor grid, where every line runs across the whole part.</summary>
    public double ActiveLineFractionX { get; init; } = 1.0;

    /// <summary>PMS-4 — <see cref="ActiveLineFractionX"/> for the y-lines.</summary>
    public double ActiveLineFractionY { get; init; } = 1.0;

    /// <summary>
    /// <b>PMS-1 — the dense matrix ALONE is past the memory limit</b>: judged with cores of zero bytes, so no count of
    /// this mesh's cores and no pricing of its calibration standards can bring the run back under the limit. The
    /// verdict is decided, and the steps that would only refine the figure quoted beside it are skipped
    /// (<see cref="PlanarRunMemory.NotPriced"/>). False with no limit, and on the accelerated path.
    /// </summary>
    public bool MatrixAlonePastLimit { get; init; }

    /// <summary>
    /// <b>CAP-1 follow-up — what a de-embedded run's calibration standards hold beside the structure</b>, at
    /// the peak of one frequency point (they are solved concurrently with it). 0 for a run that de-embeds
    /// nothing, an accelerated run, or a report nothing has priced them for
    /// (<see cref="PlanarRunMemory.WithStandards"/>).
    /// </summary>
    public long StandardResidentBytes { get; init; }

    /// <summary>EMB-4 R-emb4-2 — the accelerated solve's own estimate when it is on and this mesh is judged on the dense
    /// ceiling anyway (more than one metal level, or a via); null otherwise.</summary>
    public PlanarNearFieldEstimate? AcceleratedEstimate { get; init; }

    /// <summary>EMB-4 R-emb4-3 — the bytes of this mesh's cores the ceiling was sized beside, when a memory limit judged
    /// it (0 otherwise). Past the limit on their own they make the ceiling 0, and the sentences say this instead.</summary>
    public long CoreBytes { get; init; }

    /// <summary>What a run that reuses its grid vias' weights holds for them beside the cores, from its first frequency
    /// on (<see cref="PlanarFill.ViaWeightBytes"/>); 0 when the run does not, or nothing has priced them.</summary>
    public long ViaWeightBytes { get; init; }

    /// <summary>What thick metal holds beside the matrix and the cores (<see cref="PlanarThickMesh.PairBytes"/>), when a memory
    /// limit judged the mesh; 0 on sheets.</summary>
    public long ThickPairBytes { get; init; }

    /// <summary>The dense structure's own <see cref="PlanarSystem.ResidentBytes"/> plus
    /// <see cref="StandardResidentBytes"/>, <see cref="ViaWeightBytes"/> and <see cref="ThickPairBytes"/>: one frequency point of the whole run.</summary>
    /// <remarks>CAP-3 — the structure's cores are this mesh's own, counted (<see cref="PlanarCoreFootprint.For"/>).</remarks>
    public long RunResidentBytes =>
        PlanarSystem.ResidentBytes(UnknownCount,
            PlanarCoreFootprint.For(PlanarBandMesh.HasBand(Mesh) ? null : Mesh, UnknownCount, CellCount))
        + StandardResidentBytes + ViaWeightBytes + ThickPairBytes;

    /// <summary>
    /// <b>PCM-5 R-pcm5-7 — the conforming band, per level</b>: what <see cref="PlanarBoundaryCells.Band"/> built on each
    /// level that has an oblique edge. Empty when the band did not run (another boundary model, or no oblique edge).
    /// The unknowns it counts are already in <see cref="UnknownCount"/> and <see cref="UnknownsPerLayer"/>.
    /// </summary>
    public IReadOnlyList<PlanarBandLevelCounts> BandLevels { get; init; } = [];

    /// <summary>PCM-5 — the smallest interior angle of any band element, degrees; NaN with no band.</summary>
    public double BandSmallestAngleDeg { get; init; } = double.NaN;

    /// <summary>PCM-5 — the largest size ratio across any band basis (the square root of the larger half's cell area
    /// over the smaller's, PCM-2's measure); NaN with no band.</summary>
    public double BandLargestNeighbourRatio { get; init; } = double.NaN;

    /// <summary>PCM-5 R-pcm5-5 — the band regions cut back to the grid: an oblique edge, a stack or a run of curved-row
    /// columns that would have entered a port's feed window, a via footprint (or the cell around it), a stacked region or
    /// a film, plus any region whose triangulation failed.</summary>
    public int BandCutBacks { get; init; }

    /// <summary>PCM-9 — every band element on every level (rotated rectangles, curved-row cells, triangles); 0 with no band.</summary>
    public int BandElements => BandLevels.Sum(l => l.Elements);

    /// <summary>PCM-9 — the band's edge bases on every level; already in <see cref="UnknownCount"/>.</summary>
    public int BandBases => BandLevels.Sum(l => l.Bases);

    /// <summary>PCM-7 / PCM-9 — via footprints meshed as WALLS (their current on the outline); 0 with no wall.</summary>
    public int WallVias { get; init; }

    /// <summary>PCM-7 / PCM-9 — the wall bases, one per outline edge of every wall; already in <see cref="UnknownCount"/>.</summary>
    public int WallBases { get; init; }

    /// <summary>BST-8 — the solid posts' vertical bases kept (<see cref="PlanarMeshSettings.PostVerticalsPerWavelength"/>);
    /// 0 when the setting is off or nothing was dropped. Already in <see cref="UnknownCount"/>.</summary>
    public int PostVerticalsKept { get; init; }

    /// <summary>BST-8 — the solid posts' vertical bases not created; 0 when the setting is off.</summary>
    public int PostVerticalsDropped { get; init; }

    /// <summary>
    /// <see cref="Findings"/>, or every note at <see cref="EmSeverity.Note"/> when a producer
    /// predates the class. <b>Read this, never <see cref="Notes"/>, when the class matters</b> — the
    /// fallback is what keeps a report built by an older call site from losing its sentences.
    /// </summary>
    public IReadOnlyList<EmFinding> AllFindings
        => Findings ?? [.. EmFindings.AsNotes(Notes)];
}

/// <summary>
/// <b>PCM-5 — what the band built on one level.</b> Rotated rectangles are the edge rows along straight oblique edges,
/// curved-row cells the trapezoids on concentric circular arcs, triangles everything else (transitions, joints, and the
/// end columns of each curved row); <see cref="Bases"/> counts the level's band (Edge) bases.
/// </summary>
public sealed record PlanarBandLevelCounts(int LayerIndex, int RotatedRectangles, int CurvedRowCells, int Triangles,
                                           int Bases, int ArcPairs, int CutBacks)
{
    /// <summary>All band elements of the level.</summary>
    public int Elements => RotatedRectangles + CurvedRowCells + Triangles;

    /// <summary>PCM-5b R-pcm5b-3 — the triangulators' work on this level: triangles examined (point location, cavity
    /// search, edge walks, quality checks), subsegments read by encroachment tests, how many such tests, and how many
    /// points refinement inserted. Counted, never timed, so a test can say the work grows linearly.</summary>
    public long TrianglesExamined { get; init; }
    public long ConstraintsExamined { get; init; }
    public long EncroachmentTests { get; init; }
    public long RefinementInsertions { get; init; }

    /// <summary>PCM-5b R-pcm5b-9 — the bad triangles refinement left on this level, by reason: the circumcentre would
    /// encroach only a protected face (a curved row's cut); every subsegment it would encroach is at the length floor;
    /// the circumcentre falls outside the region; and skinny triangles the length floor declined outright.</summary>
    public int LeftProtected { get; init; }
    public int LeftShort { get; init; }
    public int LeftOutside { get; init; }
    public int DeclinedByFloor { get; init; }

    /// <summary>PCM-5b R-pcm5b-9 — the level's triangulated-region triangles under 20°, by what forces each: beside a
    /// curved row's cut (a protected face, which may not be split), at a small drawn angle, under the length floor (a
    /// quarter of the local c₀), or none of these.</summary>
    public int SliversAtProtectedFace { get; init; }
    public int SliversAtInputAngle { get; init; }
    public int SliversAtFloor { get; init; }
    public int SliversOther { get; init; }
}

/// <summary>
/// <b>R17's refusal, carrying the report that produced it.</b>
///
/// <para>It exists because of a measured failure, not for tidiness. The refusal leaves
/// <see cref="PlanarKernel.Solve"/> as an exception, and every caller upstream can see is
/// <c>ex.Message</c> — so the mesh report's own <see cref="PlanarMeshReport.Notes"/> were built,
/// filled with exactly the sentences that explain the number (the narrowest conductor and how many
/// cells it was meshed across, whether the edge mesh acted on anything at all, R-msh-8a's note about
/// what full-wave is adding on this part), and then dropped on the floor. A user who ran the
/// owner's 6.9 Ω Klopfenstein taper on 2026-08-14 got the ceiling and the megabytes and none of the
/// diagnosis, and turned the one knob the message named — which on that geometry moves the unknown
/// count by exactly zero.</para>
///
/// <para><b>A refusal is not an engine error and must not be reported as one.</b> The report rides
/// along so the caller can surface the notes beside the message and classify the outcome correctly.</para>
/// </summary>
public sealed class PlanarMeshRefusedException : InvalidOperationException
{
    public PlanarMeshReport Report { get; }

    public PlanarMeshRefusedException(PlanarMeshReport report)
        : base(report.Refusal ?? "The mesh is over the R17 budget.")
        => Report = report;
}

// L8b — the 2-D surface mesher.
//
// THIS FILE ADDS NO PHYSICS. Its entire job is to turn drawn geometry into cells, count them, and
// hand the count back before anything is solved. If you find yourself evaluating a Green's function
// here, stop — that is L8c.
//
// Two properties everything downstream silently assumes, both asserted by SurfaceMesherTests rather
// than by inspection:
//
//  * R-msh-1 — the mesh TILES its input. The union of the cells is the input geometry, to the last
//    DBU, for Manhattan artwork: no gaps, no overlaps, no cell straying outside the metal. A fill
//    over a mesh with a sliver gap solves a slightly different structure and reports a smooth,
//    plausible, wrong s-parameter. Non-Manhattan artwork is STAIRCASED (D2) and the deviation is
//    measured rather than hidden — see PlanarMeshReport.StaircasedPolygons and Tier 6.
//  * R-msh-2 — cell ORDER is a permanent contract; see PlanarMesh.cs.
//
// D9 — THE MESH IS A THIRD DISCRETIZATION AND MUST NOT INHERIT EITHER OF THE OTHER TWO. R-tap-2
// already settled that there are two: the ELECTRICAL sectioning MicrostripCascadeSectioning answers,
// and the ARTWORK tessellation a PCell emits (MKlopfPCell's fixed 96-point outline, "fixed geometric
// fidelity, independent of electrical N"). A mesher that snapped cell boundaries to input polygon
// VERTICES would silently inherit that 96 — a mesh derived from a drawing decision rather than from
// the analysis, which on the §10.7 taper happens to land near λ_g/20 at 10 GHz and over-refines by
// ~10× at 1 GHz.
//
// The rule that avoids it, stated once: **a gridline comes from an AXIS-PARALLEL boundary edge, never
// from a vertex.** A Manhattan polygon's every edge is axis-parallel, so its grid is conformal and the
// tiling is exact. A smooth 96-point tessellation has axis-parallel edges only at its two end caps,
// so it contributes exactly two gridlines however finely it was tessellated. Vertices are geometry to
// be COVERED, not gridlines to be ADOPTED.

namespace CircuitRF.Engine.Mom;

/// <summary>
/// R-msh-5's measurement seam. <b>Not a user control</b> — D3 permits exactly three and this is not
/// one of them; it exists so the two candidate reference lengths can be measured against each other
/// and the answer recorded, exactly as R-mom-8 records kernel A's.
/// </summary>
public enum PlanarEdgeReference
{
    /// <summary>The narrowest conductor dimension in the layout — the in-plane analogue of §10.5's
    /// "a small fraction of the width".</summary>
    ConductorWidth,

    /// <summary>The wavelength-derived cell size. A mesh-relative reference: the edge cell is a fixed
    /// fraction of what the bulk cell would have been, so it scales with frequency rather than with
    /// geometry.</summary>
    CellSize,

    /// <summary>
    /// <b>The width of the metal AT EACH EDGE, rather than the narrowest metal anywhere — the
    /// shipping default since 2026-09-09.</b>
    ///
    /// <para><b>Why it exists.</b> <see cref="ConductorWidth"/> is one global scalar: the edge cell
    /// is 3% of the narrowest conductor in the layout, and that same cell is then placed at EVERY
    /// conductor edge. So one narrow feature anywhere makes the fan at every WIDE trace's rim ten
    /// times finer than that rim needs, and a fan's length is log_r(bulk/c0) cells — so the extra
    /// refinement is spent on gridlines that cross the whole tensor grid. Owner report, 2026-09-09:
    /// on a connector cutout carrying a 360 µm feature beside 3.6 mm metal, the edge fans WERE the
    /// mesh — 513 cells, of which 442 vanished when the edge mesh was switched off.</para>
    ///
    /// <para><b>What it does.</b> Each attractor carries its own c0, 3% of the metal run measured
    /// PERPENDICULAR to that edge, at that edge. The grading rate g is unchanged — it is still
    /// derived from the global narrowest conductor — so the size field
    /// <c>h(x) = min_i [c0_i + g·|x − a_i|]</c> differs from <see cref="ConductorWidth"/>'s only in
    /// its floors.</para>
    ///
    /// <para><b>The invariant that makes it safe: every c0_i is floored at the global c0, so it can
    /// only COARSEN.</b> h is then pointwise ≥ the global field's, the cell count is bounded above
    /// by <see cref="ConductorWidth"/>'s, and no local width measurement — which is a SAMPLED
    /// quantity — can drive the mesh finer than a measurement of the actual polygons. Same
    /// reasoning as <c>PlanarMeshPitchField</c>'s own floor, and for the same reason.</para>
    ///
    /// <para><b>It does not, and cannot, stop a fan crossing the part.</b> An x-attractor refines a
    /// COLUMN over the full height of the grid — that is what a tensor product is. This makes each
    /// fan shorter; localising it in the other axis would need T-junctions, which the rooftop basis
    /// (a pair sharing a cell edge) and <c>RectangleIntegrals</c>' closed forms do not admit.</para>
    /// </summary>
    LocalConductorWidth,
}

/// <summary>
/// One edge attractor: where it is, and the metal run measured PERPENDICULAR to the edge that
/// raised it. <see cref="LocalWidthM"/> is 0 when the width could not be measured — the caller
/// floors it, so 0 means "use the global reference" rather than "zero wide".
/// </summary>
internal readonly record struct EdgeAttractor(double Coord, double LocalWidthM)
{
    /// <summary>PMS-2 — the stretch, along the edge, of the boundary that raised this attractor. The tensor grid does not read
    /// it; the local grid keeps a fan's cells only beside it.</summary>
    public double AlongLo { get; init; }
    /// <inheritdoc cref="AlongLo"/>
    public double AlongHi { get; init; }
    /// <summary>The conductor level the edge is on.</summary>
    public int Layer { get; init; }
    /// <summary>The other edges at the same coordinate this attractor also stands for (<c>MergeFiner</c>).</summary>
    public (double Lo, double Hi, int Layer)[]? Also { get; init; }
    /// <summary>Every edge this attractor stands for, each with its own stretch and level.</summary>
    public (double Lo, double Hi, int Layer)[] Edges => [(AlongLo, AlongHi, Layer), .. Also ?? []];
}

/// <summary>
/// An attractor resolved against a reference: its coordinate, its OWN finest cell, and its OWN
/// growth rate. This is what the size field is built from, and the only place the edge reference
/// choice reaches the marcher.
///
/// <para><b><see cref="Growth"/> is r − 1 for THIS attractor, and making it per-attractor is ANT-2's
/// M2.</b> A fan's length is <c>log_r(bulk / c0)</c>, and until 2026-09-10 <c>r</c> was one global
/// number derived from the global narrowest conductor against <c>min(hx, hy)</c> — which, with the
/// transmission-line mesh on, is the FINEST pitch the field asks for anywhere. The fan then had to
/// climb from c0 all the way to the LOCAL bulk pitch at a rate sized for a target it had already
/// passed. Measured on an imported patch board whose field spans 78 µm to 3.485 mm: r came out 2.03
/// against a climb of 375×, i.e. <b>eight graded cells</b>, and a tensor product turns each of those
/// into a gridline crossing the whole 41 × 49 mm part. Deriving r from the attractor's own c0 and the
/// bulk pitch AT the attractor is what makes the fan short.</para>
///
/// <para><b>It is floored at the global rate, so the field can only COARSEN</b> — h is monotone
/// non-decreasing in both c0 and (for d ≥ c0) g, so flooring both against the global pair makes
/// <c>h_local(x) ≥ h_global(x)</c> pointwise and the cell count bounded above by today's. Same
/// invariant, and the same reason, as <see cref="PlanarEdgeReference.LocalConductorWidth"/>'s c0
/// floor.</para>
/// </summary>
internal readonly record struct GradedAttractor(double Coord, double C0, double Growth);

/// <summary>
/// Whether an OBLIQUE boundary run contributes edge attractors, and how many.
///
/// <para><b>Not a user control</b> — D3 permits exactly three and this is not a fourth. It is a
/// measurement seam of the same kind as <see cref="PlanarEdgeReference"/>: brief-edge-mesh-on-curved-
/// geometry.md §2 asks whether a graded fan on a STAIRCASED rim buys anything at all, and that
/// question cannot be answered without being able to build both meshes.</para>
///
/// <para><b>The default is <see cref="None"/>, and that is a MEASURED answer rather than an
/// omission</b> — see the "edge mesh on curved geometry" section of this directory's own
/// <c>CLAUDE.md</c> for the convergence table that decided it.</para>
/// </summary>
public enum PlanarRimGrading
{
    /// <summary>L8b's rule as shipped: an oblique edge contributes neither a hard gridline nor an
    /// attractor. D9's guarantee, by exclusion.</summary>
    None,

    /// <summary>
    /// One attractor per oblique RUN per axis at each end of the run's own coordinate range in that
    /// axis — a run being a maximal chain of consecutive oblique edges. D9 then holds NUMERICALLY:
    /// a 96-point disc is one run and contributes at most four attractors however finely it was
    /// tessellated.
    /// </summary>
    PerRun,

    /// <summary>
    /// <see cref="PerRun"/> plus three interior samples spread along the run's own ARC LENGTH, each
    /// contributing one attractor in the axis TRANSVERSE to the local tangent. Spreading by
    /// coordinate rather than by arc length is wrong for a closed curve — the midpoint of a disc's
    /// y-range is the disc's centre, which is not on the rim at all.
    /// </summary>
    PerRunSampled,
}

public static class SurfaceMesher
{
    /// <summary>
    /// R-msh-7 / R17 — <b>the DENSE path's default ceiling</b>. Above it the mesher refuses by name
    /// unless the run is handed a memory limit (<see cref="PlanarMeshSettings.MemoryLimitBytes"/>).
    ///
    /// <para><b>It was 5,000 until 2026-10-29.</b> §10.7 chose that when one frequency point held the
    /// matrix AND a general LU's two factors, 1.31 GB at 5,000 (P1). P7's in-place LDLᵀ took the
    /// factors away, and 10,000 now holds about what 5,000 did then: ~2 GB at the peak of one point,
    /// measured 6.5 s to fill and 37 s to factor at N = 11,210 in Release on a 10-core machine. It is
    /// a DEFAULT, not a property of the kernel: a memory limit replaces it, and the run checks the estimate
    /// against the machine's memory before it starts (<c>EmRunService</c>), which is the question a
    /// fixed number could only answer the same way on every machine.</para>
    /// <para><b>CAP-1 (2026-10-31) — now the FALLBACK only.</b> A run through the run service with no
    /// limit of its own is handed the machine's (the machine-wide limit, else physical memory) as a
    /// <see cref="PlanarMemoryLimitSource"/>-tagged limit, and its dense ceiling comes from that. This
    /// number is what a caller that states nothing gets — every engine test, every direct solve.</para>
    /// See <see cref="AcceleratedUnknownCeiling"/> for the accelerated solver's own, separately
    /// measured ceiling.
    /// </summary>
    public const int UnknownCeiling = 10_000;

    /// <summary>
    /// brief-em-aim-ceiling.md's answer to "does R17's ceiling move for the accelerated solver, and to
    /// what" — **YES, to this, on a SINGLE-LEVEL mesh (no vias, no second metal level).** M5 shipped
    /// the AIM accelerator measured only to N = 3,731; this is the number the ladder built past it.
    ///
    /// <para><b>Chosen from two ladder constructions that told two different stories, and the number
    /// sits with margin under the worse one.</b> Growing the LENGTH of the §10.7 hero at the shipping
    /// mesh (cells/λ = 20 — the construction that actually matches how a real board gets big, a
    /// wide-to-narrow taper included) stayed flat all the way to N = 12,894: near-field entries per row
    /// 392 → 399, GMRES 6 → 7 iterations, accelerator working set 53 → 188 MB (against a dense matrix
    /// that was never built — 16N² there is 2.66 GB, structurally unreachable through
    /// <see cref="UnknownCeiling"/>). REFINING the RESOLUTION at a FIXED 64 mm footprint instead — the
    /// brief's own trap check — is a genuinely different regime: iterations held at 5-8 through
    /// N = 3,454, then climbed 21 → 143 → 372 as cells/λ went 80 → 100 → 120 (N = 5,437 → 10,708,
    /// still converging, just slower), and FAILED TO CONVERGE at cells/λ = 140 (N = 13,967, residual
    /// 9.1e-5 against a 1e-8 tolerance, GMRES's own cap of 400 iterations reached). A non-converged
    /// GMRES throws rather than returning a smooth-but-wrong current distribution
    /// (<see cref="PlanarAimOperator.Solve"/>) — that is the backstop this ceiling leans on for the
    /// residual risk an over-refined mesh still carries above it.</para>
    ///
    /// <para><b>12,000 sits at the top of the construction that is actually representative</b> (measured
    /// healthy there) <b>and with real margin under the construction that broke</b> (measured failing at
    /// 13,967). It covers the 2026-08-14 owner report (N = 7,749) with 1.55× headroom. A conformally CUT
    /// mesh carries no penalty of its own — measured on a straight-flanked taper, 4-5 GMRES iterations
    /// and |Δcurrent| 1.6e-6 to 5.5e-5 across N = 1,538 to 2,232 — so this ceiling does not depend on
    /// <see cref="PlanarBoundaryCells"/>.</para>
    ///
    /// <para><b>Never applied to a multi-level or via-bearing mesh</b> — <c>PlanarAimGeometry.Build</c>
    /// refuses that class by name regardless, so the effective ceiling for such a mesh is always
    /// <see cref="UnknownCeiling"/> even when the accelerator is requested. See
    /// <c>SurfaceMesher.Mesh</c>'s own <c>accelerated</c> parameter and
    /// <c>PlanarSolveContext</c>'s constructor, the two places (with <see cref="UnknownCeiling"/>'s own
    /// dense-path call sites) this is enforced.</para>
    /// </summary>
    public const int AcceleratedUnknownCeiling = 12_000;

    /// <summary>
    /// <b>Whether a run is judged against <see cref="AcceleratedUnknownCeiling"/> rather than
    /// <see cref="UnknownCeiling"/> — asked in exactly ONE place, so the pre-solve verdict and the
    /// solve cannot disagree about it.</b>
    ///
    /// <para><b>P12 (2026-08-29) made this a function because the two HAD disagreed.</b>
    /// <c>PlanarKernel.Solve</c> and the EM panel passed <c>Aim is not null</c> with no level
    /// condition, while <c>PlanarSolveContext</c>'s constructor asked <c>Aim is not null &amp;&amp;
    /// levels is null</c> — so a via-bearing mesh between the two ceilings passed the report the
    /// user reads before pressing Simulate and was then refused by the run, quoting the DENSE
    /// ceiling. Invisible until P12 only because the accelerator refused a via mesh outright a few
    /// lines later and that refusal was the message the user saw.</para>
    ///
    /// <para><b>BST-8 (2026-12-04, owner decision): a multi-level mesh is judged on the accelerated ceiling too</b>, and
    /// past this machine's memory it is ASKED about (Simulate Anyway, <c>--force</c>) like every other memory warning. The
    /// border's cost is set by its vertical unknowns, not by N, so the mesher judges such a mesh by the accelerated
    /// operator's own estimated peak (<see cref="PlanarNearFieldEstimate"/>, border included) as well as by the count.
    /// What follows is the history of the exclusion this replaced.</para>
    ///
    /// <para><b>The multi-level exclusion was the conservative half of an OPEN owner decision, not a
    /// technical limit.</b> P12 removed the refusal — a via-bearing mesh runs accelerated
    /// (<c>PlanarBorderedAimOperator</c>) — and measured the ladder that would justify widening the
    /// ceiling to it: healthy to N = 15,192, near entries per row flat, GMRES 4 → 6, a whole point
    /// ~2.5 s and 327 MB against 4,927 MB dense. Widening it is <c>return aimOn;</c> here and
    /// nothing else. It is not taken because the border's TIME is set by N_z rather than by N, so a
    /// ceiling stated in N alone promises something a via FIELD does not deliver — see
    /// <c>RESOLVED.md</c> §P12.</para>
    /// </summary>
    /// <param name="aimOn">Whether <c>PlanarFillSettings.Aim</c> is set for this run.</param>
    /// <param name="multiLevel">Whether the problem needs the general (multi-level) kernel.</param>
    public static bool UsesAcceleratedCeiling(bool aimOn, bool multiLevel) => aimOn;

    private static bool IsSlanted(PlanarPolygon p)
    {
        for (int i = 0, j = p.Outer.Count - 1; i < p.Outer.Count; j = i++)
            if (Math.Min(Math.Abs(p.Outer[i].X - p.Outer[j].X), Math.Abs(p.Outer[i].Y - p.Outer[j].Y)) > 1e-9) return true;
        return false;
    }

    /// <summary>
    /// The mesh with its cells kept short enough for the closest pair of levels. Along the current a cell is a fraction of a
    /// wavelength long, and over a capacitor's film that is far past <see cref="PlanarLevels.FullWaveCellOverSeparation"/>, which
    /// the solve refuses. On the local grid Cells per wavelength sets the longest cell and nothing else, so it is raised by as much
    /// as that pair needs, and the mesh says so. A mesh already inside the limit is returned as it was.
    /// </summary>
    private static PlanarMeshReport ResolvingCloseLevels(PlanarProblem problem, PlanarMeshSettings asked, PlanarLengthFormat fmt,
                                                         Func<PlanarMeshSettings, PlanarMeshReport> mesh)
    {
        var first = mesh(asked with { CloseLevelsCellsPerWavelength = -1 });
        if (first.Mesh.Cells.Count == 0 || PlanarSolve.WorstLevelPair(problem, first.Mesh) is not { } pair
            || pair.CellOverSeparation <= PlanarLevels.FullWaveCellOverSeparation
            || !(first.GuidedWavelengthM > 0) || double.IsInfinity(first.GuidedWavelengthM)) return first;
        int was = asked.Resolved.CellsPerWavelength;
        double longest = 0.95 * PlanarLevels.FullWaveCellOverSeparation * pair.SeparationM;
        for (int attempt = 0; attempt < 3; attempt++, longest *= 0.7)
        {
            double need = Math.Ceiling(first.GuidedWavelengthM / longest);
            if (need > 1e7) break;
            var finer = mesh(asked with { CloseLevelsCellsPerWavelength = (int)need });
            if (finer.Mesh.Cells.Count == 0) break;
            if (PlanarSolve.WorstLevelPair(problem, finer.Mesh) is { } p && p.CellOverSeparation > PlanarLevels.FullWaveCellOverSeparation) continue;
            var note = EmFinding.Note($"Cells per wavelength raised from {was} to {need:0}: '{problem.Layers[pair.Lower].Name}' and " +
                                      $"'{problem.Layers[pair.Lower + 1].Name}' are {fmt(pair.SeparationM)} apart, so no cell may be longer than {fmt(longest)}.");
            List<EmFinding> findings = [note, .. finer.AllFindings];
            return finer with { Findings = findings, Notes = EmFindings.Texts(findings) };
        }
        return first;
    }

    /// <summary>M0 — the mesh frequency (the sweep's top unless stated), λ_g there and the wave cell λ_g/N, for resolved
    /// <paramref name="s"/>.</summary>
    private static (double MeshFreqHz, double LambdaG, double HWave) WaveCell(PlanarProblem problem, PlanarMeshSettings s)
    {
        double meshFreqHz = s.MeshFrequencyHz is { } mf && mf > 0 ? mf : problem.MaxFrequencyHz;
        double lambdaG = meshFreqHz == problem.MaxFrequencyHz
            ? problem.GuidedWavelengthM
            : (problem with { MaxFrequencyHz = meshFreqHz }).GuidedWavelengthM;
        return (meshFreqHz, lambdaG, double.IsInfinity(lambdaG) ? double.PositiveInfinity : lambdaG / s.CellsPerWavelength);
    }

    /// <summary>
    /// brief-icf-4 R-icf4-1 — whether <paramref name="problem"/>'s local grid can start an axis from one block across the artwork
    /// (<see cref="PlanarLocalGrid.StartsFromArtwork"/>), asked of the drawn artwork and the wave cell: what the provenance hash
    /// reads, so a result whose partition the rule may have moved reads as stale and no other does. Conservative by
    /// construction — the mesher asks it of a grid that is never narrower (a grown feed lead only widens it) and of a base step
    /// never coarser (a pitch field's coarsest is at most the wave cell), so every mesh the rule moves is flagged.
    /// </summary>
    public static bool LocalGridStartsFromArtwork(PlanarProblem problem, PlanarMeshSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var s = (settings ?? PlanarMeshSettings.Default).Resolved;
        if (!s.LocalGrid || problem.PolygonCount == 0) return false;
        double hWave = WaveCell(problem, s).HWave;
        var (x0, y0, x1, y1) = problem.Bounds();
        return PlanarLocalGrid.StartsFromArtwork(x1 - x0, hWave) || PlanarLocalGrid.StartsFromArtwork(y1 - y0, hWave);
    }

    /// <summary>
    /// PCM-9 — whether <see cref="PlanarBoundaryCells.Band"/> can make <paramref name="problem"/>'s mesh differ from the
    /// staircase's: an oblique edge on some level (the band's own gate below), or a via footprint that qualifies as a wall
    /// (<see cref="PlanarViaWallPlan"/>, with <see cref="PlanarMeshSettings.ViaWalls"/> on). False means the two meshes are
    /// the same, bit for bit (D3, PCM-7's walls-off identity), which is what the provenance hash reads so that a Manhattan,
    /// wall-free result stamped on the staircase does not read stale when the product default moved to the band.
    /// Conservative: a band whose every edge is cut back to the grid still answers true.
    /// </summary>
    public static bool BandActsOn(PlanarProblem problem, PlanarMeshSettings? settings,
                                  IReadOnlyList<PlanarPort>? ports = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var s = (settings ?? PlanarMeshSettings.Default).Resolved;
        if (s.BoundaryCells != PlanarBoundaryCells.Band) return false;
        return ObliqueLevelCount(problem) > 0 || WallViaCount(problem, s, ports) > 0;
    }

    /// <summary>
    /// BST-6 — whether <see cref="PlanarMeshSettings.PostSheet"/> can change <paramref name="problem"/>'s mesh: it is not
    /// <see cref="PlanarPostSheet.None"/> and some via joins two METAL levels and is not a wall under these settings. What
    /// the provenance hash reads, so a result on artwork with no such post stays current when the term is turned on.
    /// Conservative: a post whose footprint meshes to nothing still answers true.
    /// </summary>
    public static bool PostSheetActsOn(PlanarProblem problem, PlanarMeshSettings? settings,
                                       IReadOnlyList<PlanarPort>? ports = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var s = (settings ?? PlanarMeshSettings.Default).Resolved;
        if (s.PostSheet == PlanarPostSheet.None) return false;
        return HasSolidMetalPost(problem, s, ports);
    }

    /// <summary>
    /// BST-8 — whether <see cref="PlanarMeshSettings.PostVerticalsPerWavelength"/> can change <paramref name="problem"/>'s
    /// mesh: it is on and some via joins two METAL levels and is not a wall (<see cref="PostSheetActsOn"/>'s question).
    /// What the provenance hash reads. Conservative: a post too short to lose a vertical still answers true.
    /// </summary>
    public static bool PostThinningActsOn(PlanarProblem problem, PlanarMeshSettings? settings,
                                          IReadOnlyList<PlanarPort>? ports = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var s = (settings ?? PlanarMeshSettings.Default).Resolved;
        return s.PostVerticalsPerWavelength > 0 && HasSolidMetalPost(problem, s, ports);
    }

    /// <summary>
    /// BST-12 — whether <see cref="PlanarMeshSettings.TwoLevelBand"/> can change <paramref name="problem"/>'s mesh: it is
    /// on, the band is, and some via joining two METAL levels has a level with an oblique edge (the band's own test,
    /// <see cref="PlanarBandMesher.HasOblique"/>) on either side. What the provenance hash reads, so a result on artwork
    /// with no such post stays current when it is turned on. Conservative: a post far from the oblique edge answers true.
    /// </summary>
    public static bool TwoLevelBandActsOn(PlanarProblem problem, PlanarMeshSettings? settings,
                                          IReadOnlyList<PlanarPort>? ports = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var s = (settings ?? PlanarMeshSettings.Default).Resolved;
        if (!s.TwoLevelBand || s.BoundaryCells != PlanarBoundaryCells.Band) return false;
        foreach (var v in problem.ViaList)
        {
            if (v.ToGround) continue;
            foreach (int li in new[] { v.LowerLayerIndex, v.UpperLayerIndex })
                if (li >= 0 && li < problem.Layers.Count && PlanarBandMesher.HasOblique(problem.Layers[li].Polygons)) return true;
        }
        return false;
    }

    private static bool HasSolidMetalPost(PlanarProblem problem, PlanarMeshSettings s, IReadOnlyList<PlanarPort>? ports)
    {
        var vias = problem.ViaList;
        if (!vias.Any(v => !v.ToGround)) return false;
        if (s.BoundaryCells != PlanarBoundaryCells.Band || !s.ViaWalls) return true;
        var solid = PlanarViaWallPlan.UnderInternalPorts(problem, ports);
        var walls = PlanarViaWallPlan.For(problem, solid.Count > 0 ? solid : null).Walls
                        .Select(w => (w.ViaIndex, w.PolygonIndex)).ToHashSet();
        for (int vi = 0; vi < vias.Count; vi++)
        {
            if (vias[vi].ToGround) continue;
            for (int pi = 0; pi < vias[vi].Polygons.Count; pi++)
                if (!walls.Contains((vi, pi))) return true;
        }
        return false;
    }

    /// <summary>PCM-9 — the levels of <paramref name="problem"/> that carry an oblique or curved edge (the band's gate).</summary>
    public static int ObliqueLevelCount(PlanarProblem problem)
        => problem.Layers.Count(l => PlanarBandMesher.HasOblique(l.Polygons));

    /// <summary>PCM-9 — the via footprints that qualify as walls under <paramref name="settings"/> (R-pcm7-3); 0 unless the
    /// settings ask for the band with <see cref="PlanarMeshSettings.ViaWalls"/> on. With <paramref name="ports"/>, a via an
    /// internal port stands on is not counted: the mesher keeps it solid.</summary>
    public static int WallViaCount(PlanarProblem problem, PlanarMeshSettings? settings,
                                   IReadOnlyList<PlanarPort>? ports = null)
    {
        var s = (settings ?? PlanarMeshSettings.Default).Resolved;
        if (s.BoundaryCells != PlanarBoundaryCells.Band || !s.ViaWalls) return 0;
        var solid = PlanarViaWallPlan.UnderInternalPorts(problem, ports);
        return PlanarViaWallPlan.For(problem, solid.Count > 0 ? solid : null).Walls.Count;
    }

    /// <summary>
    /// <b>The unknown ceiling a mesh is judged against, in ONE place.</b> With no memory limit it is
    /// the shipped ceiling of the path <paramref name="accelerated"/> names. With one, it is the
    /// largest count whose dense peak (<see cref="PlanarSystem.ResidentBytes"/>, for
    /// <paramref name="cellCount"/> cells, or a count derived from N when 0) fits it — and on the
    /// accelerated path never less than <see cref="AcceleratedUnknownCeiling"/>, since the accelerator
    /// holds far less than the dense matrix that count is sized on.
    /// </summary>
    /// <remarks>
    /// <b>A memory limit is ADVISORY.</b> Past the count it allows a mesh is a warning and the run asks
    /// (Simulate Anyway, <c>--force</c>); nothing below the mesher refuses on it. Whose number it is
    /// (<see cref="PlanarMemoryLimitSource"/>) changes only the sentences, never the count, so it is not
    /// asked here.
    /// </remarks>
    public static int CeilingFor(bool accelerated, long? memoryLimitBytes, int cellCount = 0)
    {
        if (memoryLimitBytes is not { } bytes)
            return accelerated ? AcceleratedUnknownCeiling : UnknownCeiling;
        int lo = 0, hi = 4_000_000;
        while (lo < hi)
        {
            int mid = lo + (hi - lo + 1) / 2;
            if (PlanarSystem.ResidentBytes(mid, cellCount) <= bytes) lo = mid; else hi = mid - 1;
        }
        return accelerated ? Math.Max(lo, AcceleratedUnknownCeiling) : lo;
    }

    /// <summary>
    /// <b>CAP-3 — the ceiling for a mesh in hand</b>: the largest count whose dense peak fits beside THIS
    /// mesh's cores (<paramref name="cores"/>, counted by <see cref="PlanarCoreFootprint.Count"/>). So
    /// <c>n ≤ CeilingFor(…, cores, …)</c> is exactly <c>PlanarSystem.ResidentBytes(n, cores) ≤ limit</c>, and
    /// the mesh verdict, the guards and the sentences quoting a ceiling agree with the bytes they quote.
    /// </summary>
    public static int CeilingFor(bool accelerated, long? memoryLimitBytes, PlanarCoreFootprint cores)
    {
        if (memoryLimitBytes is not { } bytes)
            return accelerated ? AcceleratedUnknownCeiling : UnknownCeiling;
        int lo = 0, hi = 4_000_000;
        while (lo < hi)
        {
            int mid = lo + (hi - lo + 1) / 2;
            if (PlanarSystem.ResidentBytes(mid, cores) <= bytes) lo = mid; else hi = mid - 1;
        }
        return accelerated ? Math.Max(lo, AcceleratedUnknownCeiling) : lo;
    }

    /// <summary>Bytes the way the memory limit is typed: decimal gigabytes, "4.2 GB".</summary>
    public static string FormatBytes(double bytes)
        => (bytes / 1e9).ToString(bytes < 1e10 ? "0.0" : "0", System.Globalization.CultureInfo.CurrentCulture) + " GB";

    /// <summary>
    /// <b>EMB-4 R-emb4-3 — what a ceiling of 0 means, in words</b>: this mesh's cores alone need
    /// <paramref name="coreBytes"/> of the <paramref name="limitBytes"/>, so no unknown count fits beside them. Said
    /// wherever <see cref="CeilingFor(bool, long?, PlanarCoreFootprint)"/> returns 0, in place of the count.
    /// </summary>
    public static string CoresAlone(long coreBytes, long limitBytes)
        => $"this mesh's cores alone need {FormatBytes(coreBytes)} of the {FormatBytes(limitBytes)} limit, so no " +
           "unknown count fits beside them";

    /// <summary>
    /// <b>EMB-4 R-emb4-2 — the dense figure a multi-level or via mesh is judged on, beside what the accelerated solve
    /// that will actually run holds</b>. The ceiling decision is unchanged (<see cref="UsesAcceleratedCeiling"/>); only
    /// the sentence says both numbers. Starts with "; " so it continues the sentence it is appended to.
    /// </summary>
    public static string AcceleratedClause(long denseBytes, PlanarNearFieldEstimate estimate)
        => $"; that is judged on the dense ceiling ({FormatBytes(denseBytes)}), because this mesh has more than one " +
           "metal level or a via, and the accelerated solve this run uses peaks at " +
           (estimate.FactorNonZeros is null ? "at least " : "about ") +
           $"{PlanarNearFieldEstimate.Size(estimate.PeakBytes)} a frequency point while it factors, and holds " +
           $"{PlanarNearFieldEstimate.Size(estimate.ResidentBytes)} after, estimated " +
           $"({PlanarNearFieldEstimate.Size(estimate.FactorBytes)} of it the " +
           "near-field factor)";

    /// <summary>
    /// <b>Whose number a memory limit is, in one phrase</b> ("this machine's 17.2 GB of physical memory",
    /// "the 8.0 GB memory limit set for this machine (Settings ▸ Solvers)").
    ///
    /// <para><b>A memory limit is ADVISORY, whoever stated it.</b> Past it a run is warned about and asked
    /// about — Simulate Anyway in the panel, <c>--force</c> on <c>circuitrf em</c> — and never refused by
    /// the engine: the mesher reports it as a warning with <see cref="PlanarMeshReport.PastMachineLimit"/>
    /// set, and every guard below the mesher lets it through. The one memory limit a user states is the
    /// machine's own, in Settings ▸ Solvers; an EM setup carries none.</para>
    /// </summary>
    public static string LimitOwner(long limitBytes, PlanarMemoryLimitSource source) => source switch
    {
        PlanarMemoryLimitSource.PhysicalMemory =>
            $"this machine's {FormatBytes(limitBytes)} of physical memory",
        PlanarMemoryLimitSource.HostLimit => $"the {FormatBytes(limitBytes)} that computer lets runs use",
        _ => $"the {FormatBytes(limitBytes)} memory limit set for this machine (Settings ▸ Solvers)",
    };

    /// <summary>
    /// <b>CAP-1 — seconds to factor one dense frequency point, per unknown cubed.</b> Measured in
    /// Release on a 10-core machine (P7's in-place LDLᵀ): 37 s at N = 11,210 on the full square (CAP-1),
    /// and <b>24.5 s at N = 11,201 since CAP-2</b> stores the lower triangle in block-column panels —
    /// the same arithmetic, ~30 % less wall clock (mean of three runs against 33.7–35.1 s for the
    /// square in the same harness; <c>RESOLVED.md</c> §CAP-2). Not scaled by the core count: nothing
    /// measured says how it scales on a machine with a different one.
    /// </summary>
    public const double FactorSecondsPerUnknownCubed = 24.5 / (11_201.0 * 11_201.0 * 11_201.0);

    /// <summary>EMB-5 R-emb5-2 — <see cref="EstimatedFactorTime"/>'s number, in seconds, for a caller that states it as
    /// one (<c>em --dry-run</c>): <c>c·N³</c> with <see cref="FactorSecondsPerUnknownCubed"/>.</summary>
    public static double EstimatedFactorSeconds(int n) => FactorSecondsPerUnknownCubed * n * (double)n * n;

    /// <summary>The estimated factorisation time of one frequency point, as the budget states it
    /// ("about 4 min"): <c>c·N³</c> with <see cref="FactorSecondsPerUnknownCubed"/>.</summary>
    public static string EstimatedFactorTime(int n)
    {
        double s = EstimatedFactorSeconds(n);
        var c = System.Globalization.CultureInfo.CurrentCulture;
        return s < 90 ? $"{s.ToString("0", c)} s"
             : s < 90 * 60 ? $"{(s / 60).ToString("0", c)} min"
             : $"{(s / 3600).ToString("0.0", c)} h";
    }

    /// <summary>Warn — do not refuse — from this fraction of the ceiling upward.</summary>
    public const double WarnFraction = 0.6;

    /// <summary>
    /// <b>MIM-13 — at or above this rim fraction, turning the edge mesh off stops being an
    /// approximation and becomes the answer</b>, so the edge-mesh-off sentence is a WARNING rather
    /// than one note among thirty (<c>PlanarMeshReport.RimFraction</c> is the quantity).
    ///
    /// <para>0.5 is the literal reading of "mostly rim" — at or above it, more of the metal is
    /// within one cell of an edge than is not — and it is not a tuned number: the two populations
    /// are nowhere near it from either side. The shipped three-turn spiral reads <b>1.00</b> (10 µm
    /// of metal at a 5 µm pitch: both cells across it are rim cells and there is no interior at
    /// all), and a patch or a plate reads a few percent. A threshold anywhere in 0.15–0.85 would
    /// classify both the same way, which is what makes the discriminator worth having rather than
    /// the constant worth arguing about.</para>
    /// </summary>
    public const double MostlyRimFraction = 0.5;

    /// <summary>
    /// A guard on the GRID, not on N: past this many candidate grid cells the mesh cannot be built
    /// at all, so the report is a refusal carrying the estimate rather than an out-of-memory. It sits
    /// far above anything R17 would let through, so in practice R17 refuses first and this never
    /// fires.
    /// </summary>
    public const long MaxGridCells = 4_000_000;

    /// <summary>
    /// R-fil-10's defense-in-depth, for the ONE call site that is not <see cref="Mesh"/> itself:
    /// <c>PlanarSolveContext</c>'s constructor, before it decides which cores to build. Solving is
    /// asked to mesh first and check <see cref="PlanarMeshReport.CanSolve"/> — this exists for the
    /// same reason <c>PlanarSystem.GuardCeiling</c> and <c>PlanarFill</c>'s own copy exist: so a caller
    /// that skips the report cannot reach an allocation past either ceiling. Throws the same wording
    /// <see cref="Mesh"/>'s own refusal would have used, minus the mesh-specific "why" clause, which
    /// this call site has no mesh geometry left to derive.
    /// </summary>
    /// <param name="limit">The run's memory limit. ADVISORY: a run that carries one was asked about its size
    /// before it started (<see cref="LimitOwner"/>'s note), so this guard lets it through.</param>
    public static void GuardCeiling(int n, bool accelerated, int cellCount = 0, long? limit = null)
    {
        // A memory limit is a QUESTION the run service asks, never a refusal here (LimitOwner's note).
        if (limit is not null) return;
        int ceiling = accelerated ? AcceleratedUnknownCeiling : UnknownCeiling;
        if (n <= ceiling) return;
        throw new InvalidOperationException(
            $"This mesh has {n:N0} unknowns, which is past the {ceiling:N0}-unknown " +
            (accelerated ? "ACCELERATED " : "") + "ceiling this kernel is built for" +
            (accelerated
                ? " (brief-em-aim-ceiling.md; the accelerator's own working set stays under 200 MB " +
                  "even at this ceiling — it is not a memory limit either)."
                : $" ({PlanarSystem.ResidentPhrase(n, cellCount)}).") +
            // MIM-13 item 1 — BOTH numbers, always, and which path each governs. This guard is the
            // one a caller that skipped the report reaches, so it is often the only sentence anyone
            // sees; naming only the ceiling that happened to refuse leaves them with no scale.
            $" The dense path's ceiling is {UnknownCeiling:N0} unknowns and the accelerated solve's " +
            $"is {AcceleratedUnknownCeiling:N0}; mesh this problem through " +
            "SurfaceMesher.Mesh for the budget, the remedies and which of the two governs it.");
    }

    /// <summary>
    /// Builds the surface mesh and the N report. <b>Nothing is solved</b>; nothing here evaluates a
    /// Green's function.
    /// </summary>
    /// <param name="edgeReference">R-msh-5's measurement seam — leave at the default.</param>
    /// <param name="edgeRefinementCap">
    /// <b>EFAN's measurement seam — leave at the default.</b> How many times finer than the bulk
    /// pitch an edge cell is allowed to be; <see cref="double.NaN"/> (the default) is
    /// <see cref="PlanarMeshSettings.MaxEdgeRefinement"/>, the measured shipping constant, and
    /// <see cref="double.PositiveInfinity"/> is the un-floored field every mesh had before that
    /// constant existed. It is <b>not</b> a tenth user control and must not become one — it is a
    /// RESOLUTION, and <see cref="PlanarMeshSettings.MinCellsAcrossConductor"/> is already the
    /// control for how finely this metal is meshed; the whole point of the floor is that the edge
    /// fan should OBEY that control rather than ignore it. Same kind of seam, for the same reason,
    /// as <paramref name="edgeReference"/> and <paramref name="rimGrading"/>.
    /// </param>
    /// <param name="control">Progress and cancellation, or null for neither.
    ///
    /// <para><b>The mesher reports through the STAGE counter only — never the outer one.</b> It runs
    /// inside a sweep as well as on its own, and the outer counter means "frequency points" there;
    /// ticking it from here would count meshing as points solved. Owner, 2026-08-09: "I've seen
    /// geometry in commercial MoM take 2 min to mesh (or longer). It depends on geometry." Ours is
    /// sub-millisecond on a single-polygon line (measured: 0.1-0.4 ms, N = 552 and N = 6,497), but
    /// the dominant term is layers x grid rows x polygons in the span scan, and only the CELL count
    /// is bounded by R17's unknown ceiling — the polygon count is not. So the row scan is where the
    /// ticks go, and cancellation is answered there too.</para></param>
    /// <param name="rimGrading">brief-edge-mesh-on-curved-geometry.md's measurement seam — leave at
    /// the default. See <see cref="PlanarRimGrading"/> for why the default is the one it is.</param>
    /// <param name="sliverAreaFraction">R-cut-3's MEASURED threshold — the fraction of a grid
    /// rectangle below which a cut cell is absorbed into a neighbour rather than solved. Only reachable
    /// so the sweep that chose it can be re-run; see <see cref="DefaultSliverAreaFraction"/>.</param>
    /// <param name="diagnostics">brief-convex-decomposition.md's M0 instrument, or null for none.
    /// <b>The mesh is bit-identical either way</b> — nothing on it feeds back.</param>
    /// <param name="accelerated">
    /// brief-em-aim-ceiling.md — whether the run this report is FOR would use the AIM accelerator
    /// (<c>PlanarFillSettings.Aim</c> non-null). <b>Affects only which ceiling the verdict is judged
    /// against</b> — <see cref="AcceleratedUnknownCeiling"/> in place of <see cref="UnknownCeiling"/> —
    /// never the mesh itself, which is identical either way. Ignored (falls back to
    /// <see cref="UnknownCeiling"/>) whenever <c>problem.RequiresGeneralKernel</c>, because the
    /// accelerator refuses a multi-level or via-bearing mesh by name regardless of this flag
    /// (<c>PlanarAimGeometry.Build</c>) — asking for the wider ceiling there would promise a run that
    /// cannot start.
    /// </param>
    /// <param name="lengthFormat">Owner request, 2026-08-15 — every distance this report's notes and
    /// refusal quote goes through this. <c>null</c> (the default) is SI engineering notation, byte for
    /// byte what every caller got before this parameter existed; a UI caller supplies one built from
    /// the open layout's own display unit.</param>
    /// <param name="ports">M2 — read ONLY by <see cref="PlanarCurrentModel.TransmissionLine"/>, and
    /// only to CHECK the direction the metal itself gave (<c>PlanarMeshPitchField</c>);
    /// <see cref="PlanarCurrentModel.Sheet"/> does not read them at all, because the question they
    /// answer is about a direction and a sheet has none. Null or
    /// empty is a first-class case: a setup with no port labels yet must still produce a mesh, and
    /// the field is measured from the artwork regardless. <b>It never changes the mesh with the
    /// current model at <see cref="PlanarCurrentModel.None"/></b>, which is what keeps the pre-solve
    /// report and the run in step —
    /// the panel and <c>PlanarKernel.Mesh</c> reach this from different places.</param>
    /// <param name="gridDiagnostics">PMS-2 — filled with every gridline's attributed source and the requests behind it,
    /// or null for none. Never read here: the mesh is identical with it attached.</param>
    public static PlanarMeshReport Mesh(
        PlanarProblem       problem,
        PlanarMeshSettings? settings      = null,
        PlanarEdgeReference edgeReference = PlanarEdgeReference.ConductorWidth,
        RunControl?         control       = null,
        PlanarRimGrading    rimGrading    = PlanarRimGrading.None,
        double              sliverAreaFraction = DefaultSliverAreaFraction,
        ConformalDiagnostics? diagnostics = null,
        bool                accelerated   = false,
        PlanarLengthFormat? lengthFormat  = null,
        IReadOnlyList<PlanarPort>? ports  = null,
        double              edgeRefinementCap = double.NaN,
        IReadOnlyList<PlanarFeedLead>? leads = null,
        bool                aimOn         = false,
        PlanarGridDiagnostics? gridDiagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var s = (settings ?? PlanarMeshSettings.Default).Resolved;
        if (s.LocalGrid && s.CloseLevelsCellsPerWavelength == 0 && problem.Layers.Count > 1)
            return ResolvingCloseLevels(problem, settings ?? PlanarMeshSettings.Default, lengthFormat ?? DefaultLengthFormat,
                own => Mesh(problem, own, edgeReference, control, rimGrading, sliverAreaFraction, diagnostics,
                            accelerated, lengthFormat, ports, edgeRefinementCap, leads, aimOn, gridDiagnostics));
        // §PCM review — a ground via an INTERNAL port stands on stays solid: the port is resolved over its footprint's grid
        // positions, which a wall does not have. Through the same recursion a failed wall region takes, so the note counts it.
        if (s.BoundaryCells == PlanarBoundaryCells.Band && s.ViaWalls &&
            PlanarViaWallPlan.UnderInternalPorts(problem, ports) is { Count: > 0 } portVias &&
            (t_wallForceSolid is not { } forced || !portVias.IsSubsetOf(forced)))
        {
            var prev = t_wallForceSolid;
            var prevWhy = t_wallReasons;
            var union = new HashSet<(int Via, int Polygon)>(portVias);
            if (prev is not null) union.UnionWith(prev);
            var why = new Dictionary<string, int>(prevWhy ?? []);
            int added = portVias.Count(p => prev?.Contains(p) != true);
            why[InternalPortWallReason] = why.GetValueOrDefault(InternalPortWallReason) + added;
            t_wallForceSolid = union;
            t_wallReasons = why;
            try
            {
                return Mesh(problem, settings, edgeReference, control, rimGrading, sliverAreaFraction, diagnostics,
                            accelerated, lengthFormat, ports, edgeRefinementCap, leads, aimOn, gridDiagnostics);
            }
            finally { t_wallForceSolid = prev; t_wallReasons = prevWhy; }
        }
        // PCM-7 — with the band on, a via footprint that qualifies (R-pcm7-3) is a WALL via: it draws no gridline and
        // gets no grid vertical basis, so everything that builds the grid reads the problem without it.
        var wallPlan = s.BoundaryCells == PlanarBoundaryCells.Band && s.ViaWalls
            ? PlanarViaWallPlan.For(problem, t_wallForceSolid) : PlanarViaWallPlan.None;
        var gridProblem = wallPlan.SolidProblem ?? problem;
        // PMS-4 — the local grid is decided from the lines' own provenance, so it needs the instrument PMS-2 built; it
        // is filled and never read by the grid itself, so the lines are identical whoever supplies it.
        var gridDiag = gridDiagnostics ?? (s.LocalGrid ? new PlanarGridDiagnostics() : null);
        double edgeCap = double.IsNaN(edgeRefinementCap)
            ? PlanarMeshSettings.MaxEdgeRefinement
            : edgeRefinementCap;
        bool accel = UsesAcceleratedCeiling(accelerated, problem.RequiresGeneralKernel);
        // CAP-1 — `limit` is what this mesh is judged against and `limitSource` says whose number it is.
        // A memory limit is advisory: past it the mesh is a warning, not a refusal (LimitOwner's note).
        var   limitSource = s.MemoryLimitSource;
        long? limit = s.MemoryLimitBytes;
        int  ceiling = CeilingFor(accel, limit, 0);
        var  fmt = lengthFormat ?? DefaultLengthFormat;

        // EM-SEV — the mesher's sentences carry their CLASS from here on. A plain string still
        // converts implicitly to a Note, so every existing `notes.Add("…")` is unchanged and only the
        // one sentence that is genuinely a warning has to say so (MIM-13 item 3).
        var notes = new List<EmFinding>();

        // ── M0: the mesh is sized at MeshFrequencyHz, which defaults to the sweep's own top ───────
        //
        // The `with` pattern is PlanarKernel.cs:197's, reused rather than re-derived — there is one
        // way to ask a problem for λ_g at some other frequency, and this is it.
        var (meshFreqHz, lambdaG, hWave) = WaveCell(problem, s);

        var layerNames = new List<string>(problem.Layers.Count);
        foreach (var l in problem.Layers) layerNames.Add(l.Name);

        if (problem.PolygonCount == 0)
        {
            notes.Add("This EM setup's layout holds no conductor artwork, so there is nothing to mesh.");
            return Empty(layerNames, meshFreqHz, lambdaG, hWave, notes);
        }

        var (x0, y0, x1, y1) = problem.Bounds();
        if (!(x1 > x0) || !(y1 > y0))
        {
            notes.Add("The conductor artwork has zero extent in x or y, so it encloses no area to mesh.");
            return Empty(layerNames, meshFreqHz, lambdaG, hWave, notes);
        }

        // ── M1 — THE DETAIL FLOOR (ANT-2): metal narrower than this does not get to set the pitch ──
        //
        // Three separate width measurements drive the mesh — MeasureNarrowness' global 5th percentile,
        // PlanarMeshPitchField's local across-chord, and LocalConductorWidth's per-edge run — and none
        // of them has any notion of a feature being too small to matter electrically. On an imported
        // board that is the normal case rather than a corner one: on a 1.74 GHz patch the narrowest
        // metal was 310 µm of connector via land and aperture-rounded corner, λ_g/265 in size and
        // ~9 mm from anything electrically interesting, and deleting only those features moved the
        // default mesh from 704,482 unknowns to 51,031.
        //
        // It is λ-RELATIVE and taken at the SAME λ_g the cell-size cap uses, so it is one decision on
        // a 1.7 GHz board and on a 40 GHz one rather than two. It FLOORS and never refines, so every
        // field it touches is pointwise ≥ what it was and no configuration gets worse. With no
        // frequency there is no λ_g and therefore no floor — geometry is all there is to go on.
        //
        // ── AND IT IS CAPPED AT A FRACTION OF THE ARTWORK'S OWN EXTENT, WHICH IS NOT A GUARD ─────
        //
        // The floor's whole premise is that a feature is small RELATIVE TO THE PART, so it has no
        // meaning at all when the part itself is smaller than a wavelength by orders of magnitude —
        // and that is an ordinary structure here, not a pathology: `MimThinLayerTests`' plates are
        // 0.8 µm square at 10 GHz on GaAs, where λ_g/200 is 41.8 µm, fifty times the whole thing.
        // Uncapped, the floor discarded every width on the artwork and the mesh came back EMPTY
        // ("'rowCount' must be a positive value"). `CapMinFractionOfExtent` is already this file's
        // constant for "one cell at the finest mesh this kernel can afford", and the argument carries
        // over unchanged: a floor coarser than one such cell is not declining to size on a detail, it
        // is declining to mesh the part.
        double detailFloorAsked = s.DetailFloorDivisor > 0 && !double.IsInfinity(lambdaG) && lambdaG > 0
            ? lambdaG / s.DetailFloorDivisor
            : 0.0;
        // ── ICF-5 R-icf5-2 — A STATED DIVISOR IS APPLIED AS STATED ───────────────────────────────
        //
        // The 2 % cap is a guard for the DEFAULT, which nobody chose for this part. On a small IC cell it held the floor at
        // 2 % of the extent whatever the divisor said (0.735 µm on a 37 µm cell), so no divisor could reach a useful
        // value. A divisor the setup states (any value but the default) is taken as the user's statement of what is
        // electrically real; only the empty-mesh guard stays — a floor at or past half the part's smallest extent would
        // discard every width on it, which is the failure the cap was written for.
        bool   detailStated   = s.DetailFloorDivisor != PlanarMeshSettings.DefaultDetailFloorDivisor;
        double detailFloorCap = detailStated
            ? StatedDetailFloorMaxFractionOfExtent * Math.Min(x1 - x0, y1 - y0)
            : CapMinFractionOfExtent * Math.Min(x1 - x0, y1 - y0);
        double detailFloor    = Math.Min(detailFloorAsked, detailFloorCap);

        // Sampling every polygon on every layer — the one pre-grid pass whose cost scales with the
        // ARTWORK rather than with the cell count, and therefore the one R17's ceiling does not bound.
        control?.BeginStage("measuring the artwork");
        // ── R-msh-4: the transverse cell size, from the NARROWEST conductor, per axis ──────────
        var narrowness = MeasureNarrowness(problem, detailFloor);
        double narrowX = narrowness.NarrowX, narrowY = narrowness.NarrowY;
        double narrowest = Math.Min(narrowX, narrowY);

        // ── ICF-5 R-icf5-1 — THE IC RULE: AUTO ON A SMALL CELL OF THICK, NARROW METAL ────────────────
        //
        // The two resolution defaults are board-scale: 4 cells across the narrowest conductor and a 3-cell graded edge
        // fan. On a cell tens of micrometres across whose metal is thicker than it is wide, a 1.5 µm pin stub sets a
        // 0.375 µm pitch and the fan multiplies it. 2 across with ONE graded cell was the measured choice: on a 40 × 100
        // µm cell it meshes 3,152 unknowns against 5,559 and stays within 1-3× the reference's own refinement step,
        // where turning the fan off (297) was 5-6× it (RESOLVED.md §ICF-5). Auto only, and only
        // for what the setup does not state: a cells-across or edge-mesh value away from its default wins, as it does
        // everywhere else under Auto (Resolved). The mesh note says the rule applied and what it chose.
        var asked = settings ?? PlanarMeshSettings.Default;
        if (asked.Auto && asked.MinCellsAcrossConductor == PlanarMeshSettings.DefaultMinCellsAcrossConductor &&
            asked.EdgeMesh == PlanarMeshSettings.DefaultEdgeMesh &&
            IcRuleApplies(problem, x1 - x0, y1 - y0, lambdaG, narrowest, out double extentOverLambda, out double wOverT))
        {
            s = s with { MinCellsAcrossConductor = IcCellsAcross, EdgeCells = IcEdgeCells };
            notes.Add($"IC rule: this artwork is {extentOverLambda:0.###} λ_g across at the mesh frequency and its " +
                      $"narrowest metal is {wOverT:0.##} times as wide as the thickest level is thick, so Auto meshes it " +
                      $"{IcCellsAcross} cells across the narrowest conductor with {IcEdgeCells} graded edge cell. State " +
                      "Cells across a conductor or Edge mesh in the setup to choose otherwise.");
        }
        // Thick metal carries the crowding on its side walls, so the graded fan that resolves it on a sheet buys nothing.
        else if (asked.Auto && asked.EdgeMesh == PlanarMeshSettings.DefaultEdgeMesh &&
                 problem.HasThickMetal && problem.Layers.All(l => l.Faces is not null || l.Polygons.Count == 0))
        {
            bool stated = asked.MinCellsAcrossConductor != PlanarMeshSettings.DefaultMinCellsAcrossConductor;
            s = s with { EdgeCells = IcEdgeCells, MinCellsAcrossConductor = stated ? s.MinCellsAcrossConductor : IcCellsAcross };
            notes.Add($"Thick metal: Auto meshes it {s.MinCellsAcrossConductor} cells across the narrowest conductor with " +
                      $"{IcEdgeCells} graded edge cell, because the side walls carry the current at its edges.");
        }

        // What the pitch WOULD have been with no floor — the report's own quantity, because a floor
        // that silently coarsens a mesh is the same failure mode as a control that silently does
        // nothing, and the only way to see it acted is to be shown both numbers.
        double unflooredPitch = Math.Min(
            Math.Min(hWave, narrowness.RawNarrowX / s.MinCellsAcrossConductor),
            Math.Min(hWave, narrowness.RawNarrowY / s.MinCellsAcrossConductor));

        double hx = Math.Min(hWave, narrowX / s.MinCellsAcrossConductor);
        double hy = Math.Min(hWave, narrowY / s.MinCellsAcrossConductor);
        if (!(hx > 0) || double.IsInfinity(hx)) hx = (x1 - x0) / 8.0;
        if (!(hy > 0) || double.IsInfinity(hy)) hy = (y1 - y0) / 8.0;

        // ── M2 — the transmission-line mesh: the two settings become ORTHOGONAL ──────────────────
        //
        // Owner instruction, 2026-09-09, given three times before it was understood. The `min` above
        // is the SAME min in both axes, so on artwork whose metal is narrower than a λ cell the
        // geometry term wins in BOTH directions and Cells per wavelength and Mesh frequency cannot
        // move the mesh AT ALL — not "less than expected"; not at all, at any value. The owner's own
        // .cem is the case: cells/λ = 5 at a mesh frequency of 100 MHz puts λ_g/5 at ~0.37 m against
        // 360 µm of metal, four orders of magnitude apart, and both knobs are dead.
        //
        // With this on, each setting governs its own direction — λ ALONG the current, narrowness
        // ACROSS it — and the direction is measured per point so a bend is followed rather than
        // averaged. See PlanarMeshPitchField, which is where all of it lives.
        //
        // ── ANT-3 — AND THE SECOND INTENT, WHICH IS THE CASE THE FIRST DECLINES BY CONSTRUCTION ──
        //
        // A wide radiating sheet has no single current direction and does not want one: the current
        // varies on the scale of a wavelength in BOTH axes and the interior carries no singularity.
        // `PlanarCurrentModel.Sheet` asks the same field builder for λ_g/N in both directions,
        // floored locally by the metal's own width only where that is finer. Same field, same
        // grading, same one-way floor — see PlanarMeshPitchField's header.
        PlanarPitchField? pitch = null;
        string? pitchNote = null;
        if (s.CurrentModel != PlanarCurrentModel.None)
        {
            // The field is graded at the EDGE FAN's own ratio, so the bulk field and the fan cannot
            // disagree about how fast a cell size may change. Derived from the pitch the per-axis
            // rule would have used, which is the only cell size available before the field exists.
            double c0Probe = s.EdgeMesh && s.EdgeCells > 0
                ? PlanarMeshSettings.EdgeFractionOfReference *
                  EdgeReferenceLength(edgeReference, narrowest, Math.Min(hx, hy))
                : 0.0;
            double probeRatio = GrowthRatioFor(c0Probe, Math.Min(hx, hy), s.EdgeCells);
            double fieldGrowth = probeRatio > 1.0 ? probeRatio - 1.0 : MinGrowthRatio - 1.0;

            // hx/hy here are still the per-axis rule's own pitches, and they go in as the FLOOR:
            // neither intent may refine anything.
            pitch = PlanarMeshPitchField.Build(problem, hWave, s.MinCellsAcrossConductor,
                                               fieldGrowth, hx, hy, ports, detailFloor,
                                               s.CurrentModel);
            if (pitch.Ok)
            {
                // The scalar pitches become the field's own FINEST value, because everything derived
                // from them — the edge reference length, the ceiling estimate, the refusal's own
                // arithmetic — must describe the smallest cell the mesh will actually contain.
                hx = pitch.MinPitchX;
                hy = pitch.MinPitchY;
                pitchNote = pitch.Note;
            }
            else
            {
                pitchNote = pitch.Note;
                pitch = null;   // declined: mesh exactly as the setting had never been set
            }
        }

        // ── R-msh-5: the edge reference length and the grading ratio ──────────────────────────
        double edgeRef = EdgeReferenceLength(edgeReference, narrowest, Math.Min(hx, hy));
        double c0      = s.EdgeMesh && s.EdgeCells > 0
            ? PlanarMeshSettings.EdgeFractionOfReference * edgeRef
            : 0.0;

        // ── EFAN — how much of the 3% survives, once the user's own density control is read ─────
        //
        // The edge cell may be at most MaxEdgeRefinement times finer than the pitch the metal's own
        // WIDTH asks for — which is that width ÷ MinCellsAcrossConductor — so the realised fraction
        // is max(3%, 1/(MinCellsAcross · MaxEdgeRefinement)). One scale factor, ≥ 1, applied to
        // every attractor's c0 alike, so it is the same statement whichever edge reference is in
        // use and it cannot depend on where the attractor sits.
        //
        // IT IS DELIBERATELY NOT FLOORED AGAINST THE AXIS'S OWN BULK PITCH, and that is a measured
        // decision rather than a simplification (RESOLVED.md §EFAN). Two things go wrong with the
        // per-axis bulk. (1) On any part whose ALONG pitch is set by λ rather than by the metal,
        // the climb is λ_g/(N·c0) and a floor against it makes c0 depend on Cells per wavelength —
        // which is exactly the coupling ANT-2's own "lever 2" was BUILT with and REMOVED for,
        // because it broke the transmission-line mesh's orthogonality gate. (2) That long climb
        // belongs to the fan at a conductor's END FACE, and the outermost cell there is what the
        // port's error box is solved on: 1/a₂₁² amplification means coarsening it is measurably
        // WORSE, while the rim fan the singularity actually needs is flat well above the default.
        double edgeFloorFraction = edgeCap > 0 && !double.IsPositiveInfinity(edgeCap)
            ? 1.0 / (s.MinCellsAcrossConductor * edgeCap)
            : 0.0;
        double c0Scale = Math.Max(1.0, edgeFloorFraction / PlanarMeshSettings.EdgeFractionOfReference);

        // Thick metal: the crowding is spread over about its thickness, so an edge cell finer than twice that adds unknowns
        // and no accuracy. Only when every level is thick, because the grid's lines are shared with any sheet.
        double thickEdge = problem.HasThickMetal && c0 > 0
            ? problem.Layers.Min(l => l.Polygons.Count == 0 ? double.PositiveInfinity : l.Faces is { } tf ? 2 * tf.ThicknessM : 0) : 0;
        double ThickEdge(double widthM) => thickEdge > 0 ? Math.Min(thickEdge, 0.25 * (widthM > 0 ? widthM : edgeRef)) : 0;

        // The growth ratio is DERIVED from the requested cell count rather than fixed, so that the
        // geometric run c₀, c₀r, c₀r², … reaches the bulk cell size in exactly EdgeCells cells.
        //
        // The alternative — fix r at §10.5's 1.7 and stop grading at the accumulated distance
        // c₀(rⁿ−1)/(r−1) — was written first and is WRONG in a way that only shows up under
        // translation: the marcher lands EXACTLY on that accumulation point (its own steps are that
        // same geometric series), so whether the next cell is graded or bulk is decided by the last
        // bit of a floating-point comparison. Moving the same rectangle 3.7 mm flipped it and changed
        // the mesh by 33%. Deriving r instead makes the size field continuous, and the knife edge
        // disappears rather than being tolerated. The realised ratio is reported in the notes.
        double ratioX = GrowthRatioFor(c0, hx, s.EdgeCells);
        double ratioY = GrowthRatioFor(c0, hy, s.EdgeCells);

        // ── The grid (D8: one tensor-product grid, shared by every layer) ─────────────────────
        control?.BeginStage("building the grid");
        var (hardX, hardY, attractX, attractY, staircased, reentrantCorners) =
            CollectBoundaryLines(gridProblem, x0, y0, x1, y1, rimGrading, detailFloor,
                                 reentrantFans: s.EdgeMesh && s.EdgeCells > 0,
                                 diag: gridDiag, ports: ports);

        // brief-port-width-planar-and-c3d R-pw1-1 — an edge port narrower than its edge is cut on cell boundaries: a hard
        // gridline at each end of its span, across the port's current. A span-width feed lead (PlanarFeedExtension)
        // already draws these as its own sides; a port whose lead could not be grown needs them here.
        if (ports is not null)
            foreach (var p in ports)
                if (p.EdgeSpan is { } sp)
                {
                    var (lines, lo, hi) = p.Direction == PlanarBasisDirection.X ? (hardY, y0, y1) : (hardX, x0, x1);
                    foreach (double t in new[] { sp.LoM, sp.HiM })
                        if (t > lo && t < hi)
                        {
                            lines.Add(t);
                            // PMS-2 — the span line serves the port's own neighbourhood: one span width either side.
                            double w = sp.HiM - sp.LoM;
                            double along = p.Direction == PlanarBasisDirection.X ? p.Location.X : p.Location.Y;
                            (p.Direction == PlanarBasisDirection.X ? gridDiag?.Y : gridDiag?.X)
                                ?.HardOrigins.Add(new(t, PlanarGridLineSource.PortSpan, along - w, along + w, -1));
                        }
                }

        long estX = EstimateLineCount(x0, x1, hardX, hx);
        long estY = EstimateLineCount(y0, y1, hardY, hy);
        if (estX * estY > MaxGridCells)
        {
            notes.Add($"The mesh this geometry demands is about {estX * estY:N0} grid cells before " +
                      "any of them are tested against the metal, which is past what can be built at all.");
            return Refused(layerNames, meshFreqHz, lambdaG, hWave, narrowest, edgeRef, staircased, notes,
                $"This geometry needs on the order of {estX * estY:N0} mesh cells, far past the " +
                $"{ceiling:N0}-unknown ceiling this run is judged against — the grid alone cannot " +
                "be built, let alone solved. " +
                // Same branch, and the same ANT-2 §7 correction, as BuildRefusal's: with the pitch
                // FIELD on the λ knobs are NOT inert, and this refusal fires on exactly the boards
                // most likely to have it turned on.
                (pitch is not null
                    ? (s.CurrentModel == PlanarCurrentModel.Sheet
                        ? $"The sheet mesh is on, so λ_g/{s.CellsPerWavelength} = {fmt(hWave)} sets " +
                          "the pitch in BOTH axes and the metal's own width sets it only where the " +
                          "metal is narrower than that: lower Cells per wavelength, size the mesh at " +
                          "a lower Mesh frequency, coarsen the Detail floor (a SMALLER divisor), or " +
                          "analyse a smaller region."
                        : $"The transmission-line mesh is on, so λ_g/{s.CellsPerWavelength} = {fmt(hWave)} " +
                          "sets the pitch along the current and the metal's width sets it across: lower " +
                          "Cells per wavelength, size the mesh at a lower Mesh frequency, coarsen the Detail " +
                          "floor (a SMALLER divisor), or analyse a smaller region.")
                 : hWave <= Math.Min(narrowX, narrowY) / s.MinCellsAcrossConductor
                    ? $"The cell size is set by wavelength (λ_g/{s.CellsPerWavelength} = {fmt(hWave)}): " +
                      "lower Cells per wavelength, size the mesh at a lower Mesh frequency, or analyse " +
                      "a smaller region."
                    : $"The cell size is set by the narrowest metal ({fmt(Math.Min(narrowX, narrowY))}, " +
                      $"meshed {s.MinCellsAcrossConductor} cells across), not by " +
                      "wavelength, so Cells per wavelength will not reduce it — narrow the range of " +
                      "widths in the analysed region, coarsen the Detail floor (a SMALLER divisor) if " +
                      "that metal is import detail, or analyse a smaller region."));
        }

        // ── The edge reference, per attractor ────────────────────────────────────────────────
        //
        // ConductorWidth and CellSize hand every attractor the SAME c0 and are bit-identical to what
        // they always were. LocalConductorWidth gives each edge 3% of the metal at THAT edge,
        // floored at the global c0 so the field can only coarsen — see the enum's own note.
        //
        // ── M2 (ANT-2) — THE GRADING RATE IS PER-ATTRACTOR, AND AGAINST THE BULK IT MUST REACH ──
        //
        // `ratioX`/`ratioY` above are derived against hx/hy, which with the pitch field on are its
        // FINEST pitch anywhere. The fan, though, has to climb to the BULK — `hMaxX`/`hMaxY`, the
        // same number `BuildGridLines` caps at — so the rate was sized for a target the fan had
        // already passed, and on the measured patch board the climb ran eight cells against the
        // three requested. Each attractor now derives its own r from its own c0 against the bulk it
        // actually has to reach.
        //
        // THE BULK HERE IS THE AXIS'S COARSEST PITCH, NOT THE FIELD'S VALUE AT THE ATTRACTOR'S OWN
        // COORDINATE. The latter was written first and is wrong twice over: the pitch field is the
        // BULK CAP, so at a rim — which is where every attractor is — it sits near its FINEST value,
        // which is not the bulk any fan climbs to; and it makes a fan's rate read a field that
        // depends weakly on Cells per wavelength through the direction blend at an end cap, so a
        // control the transmission-line mesh exists to keep ORTHOGONAL began moving the other axis's
        // gridline count (measured: 9 → 8 in y on a 50 mm line when cells/λ went 20 → 5).
        //
        // Both are FLOORED at the global pair (c0, ratio). h(x) = min_i[c0_i + g_i·|x − a_i|] is
        // non-decreasing in c0_i, and in g_i wherever the field is the binding one (d ≥ c0), so
        // flooring both makes the field pointwise ≥ the old one and the cell count bounded above by
        // it. That is a structural invariant, not a hope, and it is what MeshGradingTests asserts.
        double hMaxX = pitch is null ? hx : pitch.MaxPitchX;
        double hMaxY = pitch is null ? hy : pitch.MaxPitchY;
        var gradedX = Resolve(attractX, ratioX, hMaxX, pitch?.AtX, PlanarBasisDirection.X);
        var gradedY = Resolve(attractY, ratioY, hMaxY, pitch?.AtY, PlanarBasisDirection.Y);
        double c0Coarsest = c0;
        int fanCells = 0;
        Measure(gradedX, hMaxX, pitch?.AtX);
        Measure(gradedY, hMaxY, pitch?.AtY);

        // MEASURED AGAINST THE SAME BULK THE RATE WAS DERIVED FROM, which is the pitch cap where
        // this fan starts — a fan climbs to the cap it meets, and with a field that is a LOCAL
        // quantity. Reading every fan against the axis's coarsest pitch instead was tried and
        // over-reports on exactly the artwork this brief is about: a connector land's fan reaches its
        // own ~80 µm neighbourhood in three cells and never climbs to the 2.9 mm bulk out on the
        // patch, but that reading called it eight.
        void Measure(List<GradedAttractor> g, double hMaxAxis, Func<double, double>? bulkAt)
        {
            foreach (var a in g)
            {
                c0Coarsest = Math.Max(c0Coarsest, a.C0);
                double bulk = bulkAt is null ? hMaxAxis : Math.Min(hMaxAxis, bulkAt(a.Coord));
                fanCells = Math.Max(fanCells, EffectiveEdgeCells(a.C0, bulk, 1.0 + a.Growth));
            }
        }

        List<GradedAttractor> Resolve(List<EdgeAttractor> raw, double globalRatio, double hMaxAxis,
                                      Func<double, double>? bulkAt, PlanarBasisDirection axis)
        {
            // An edge port's reference plane is one cell in from the end it stands on, so that end keeps the sheet's fine cell:
            // thick metal's would publish the part short by as much as twice the metal's thickness at each port.
            var portEnds = new HashSet<double>();
            if (thickEdge > 0 && ports is not null && raw.Count > 0)
                foreach (var p in ports)
                    if (p.Kind == PlanarPortKind.Edge && p.Direction == axis)
                    {
                        double at = axis == PlanarBasisDirection.X ? p.Location.X : p.Location.Y;
                        portEnds.Add(raw.MinBy(a => Math.Abs(a.Coord - at)).Coord);
                    }
            double globalGrowth = globalRatio > 1.0 ? globalRatio - 1.0 : 0.0;
            var outList = new List<GradedAttractor>(raw.Count);
            // c0 IS ZERO WHEN THE EDGE MESH IS OFF, AND THE LOCAL BRANCH MUST NOT REVIVE IT. The
            // per-edge width is a real number whatever the setting says, so `max(c0, 0.03·w)` is
            // 0.03·w even at c0 = 0 — which used to be harmless only because the old `growth > 0`
            // gate was false there and the attractors were never read. With a per-attractor rate
            // that gate reads the attractors themselves, so an edge mesh the user turned OFF came
            // back on: measured on the ANT-2 patch fixture, 40,952 unknowns against 11,754 with the
            // edge mesh ON, which is not merely wrong but the wrong way round.
            if (!(c0 > 0))
            {
                foreach (var a in raw) outList.Add(new GradedAttractor(a.Coord, 0, 0));
                return outList;
            }

            foreach (var a in raw)
            {
                // M1 reaches the per-edge width here too: an edge bounding metal below the detail
                // floor asks for a fan sized on the floor, not on the artefact.
                double w = Math.Max(a.LocalWidthM, detailFloor);
                double c0i = edgeReference == PlanarEdgeReference.LocalConductorWidth && w > 0
                    ? Math.Max(c0, PlanarMeshSettings.EdgeFractionOfReference * w)
                    : c0;

                // §4's two SECONDARY levers were both measured and neither is here. Lever 1, a
                // λ-relative floor on c0, cannot be sized: the value that closes an imported patch
                // board is λ_g/540, five times COARSER than the legitimate 6 µm edge cell of a plain
                // 200 µm × 10 mm line at 10 GHz, whose bit-identity is one of this brief's own
                // gates — no number does both, because what is wrong is the RATIO bulk/c0 (390 on
                // the feed rim against 8.3 on the plain line) rather than the size of either. Lever
                // 2, its backstop, was BUILT as c0 ≥ bulk / r_max^EdgeCells and removed: with the
                // rate derived against the real bulk it changed not one cell on the board this brief
                // is about, while it did make c0 depend on Cells per wavelength — which broke the
                // transmission-line mesh's own orthogonality gate (a 50 mm line's y gridline count
                // moving 9 → 8 when cells/λ went 20 → 5). A lever that buys nothing and costs a
                // guarantee is not a backstop, so the overrun is REPORTED instead — see the fan
                // note in the caller.
                // THE RATE IS DERIVED AGAINST THE BULK CAP WHERE THE FAN STARTS, and taking the
                // axis's coarsest pitch instead was tried and is worse twice over: it drives r to its
                // 3× clamp on any board where the two differ, so the fan stops responding to
                // MinCellsAcrossConductor at all — `OnAStraightLine_TheTwoAxesAreGovernedByDifferent
                // Settings` catches that as a y gridline count that will not move when Cells across
                // does — and it over-states the climb a fan in a fine region actually makes.
                double bulk = bulkAt is null ? hMaxAxis : Math.Min(hMaxAxis, bulkAt(a.Coord));
                double ri = GrowthRatioFor(c0i, bulk, s.EdgeCells);
                double gi = Math.Max(ri > 1.0 ? ri - 1.0 : 0.0, globalGrowth);

                // ── EFAN — AND THE FLOOR THAT TIES c0 TO THE DENSITY THE USER ASKED FOR ────────
                //
                // Everything above sizes c0 as a fraction of the METAL and says nothing about the
                // mesh that metal is being meshed at. The bulk pitch across a conductor is that
                // same metal divided by MinCellsAcrossConductor, so the climb the fan has to make
                // is h/c0 = 1/(EdgeFractionOfReference · MinCellsAcross) — 8.3 at the default and
                // 33.3 at 1 across. THE USER'S OWN DENSITY CONTROL MAKES THE FAN LONGER THE COARSER
                // THEY ASK FOR, which is backwards, and it is why MinCellsAcrossConductor bought
                // 2.2x on the reported coil with the edge mesh on where it bought 28x with it off.
                // `c0Scale` caps that climb at PlanarMeshSettings.MaxEdgeRefinement; see the
                // constant for the measurement, and RESOLVED.md §EFAN for the full sweep.
                //
                // THE RATE IS LEFT AT THE ONE DERIVED FROM THE UNFLOORED c0, and that is what makes
                // this safe rather than merely cheap: h(x) = min_i [c0_i + g_i·|x − a_i|] is monotone
                // non-decreasing in c0_i, so with g_i untouched the field is pointwise ≥ today's and
                // the cell count is bounded above by today's. Re-deriving the rate against the
                // RAISED c0 would GENTLE it — a shallower ramp reaches the bulk further out — and
                // the field would then be FINER than today's over the band between the two fans'
                // ends, which is the whole invariant this floor rests on. Same argument, and the
                // same reason, as PlanarEdgeReference.LocalConductorWidth's own c0 floor.
                c0i *= c0Scale;
                if (!portEnds.Contains(a.Coord)) c0i = Math.Max(c0i, ThickEdge(w));

                outList.Add(new GradedAttractor(a.Coord, c0i, gi));
            }
            return outList;
        }

        bool anyGrowthX = ratioX > 1.0 || gradedX.Exists(static a => a.Growth > 0);
        bool anyGrowthY = ratioY > 1.0 || gradedY.Exists(static a => a.Growth > 0);

        double[] gx = BuildGridLines(x0, x1, hardX, gradedX, hMaxX, anyGrowthX, pitch?.AtX);
        double[] gy = BuildGridLines(y0, y1, hardY, gradedY, hMaxY, anyGrowthY, pitch?.AtY);

        // PMS-2 R-pms2-2 — attribute every final line. Reads what the grid was built from and writes nothing back.
        if (gridDiag is not null)
        {
            gridDiag.DetailFloorM = detailFloor;
            gridDiag.PitchField = pitch is not null;
            double CapX(double v) => pitch is null ? hMaxX : Math.Min(hMaxX, pitch.AtX(v));
            double CapY(double v) => pitch is null ? hMaxY : Math.Min(hMaxY, pitch.AtY(v));
            gridDiag.AttributeAxis(gridDiag.X, gx, CapX, gradedX, attractX, anyGrowthX,
                                          hWave, narrowX / s.MinCellsAcrossConductor, hMaxX);
            gridDiag.AttributeAxis(gridDiag.Y, gy, CapY, gradedY, attractY, anyGrowthY,
                                          hWave, narrowY / s.MinCellsAcrossConductor, hMaxY);
        }

        // ── MIM-13 — WHERE THE GRIDLINES WENT: BULK AGAINST FAN, MEASURED RATHER THAN ESTIMATED ──
        //
        // The grid is a tensor product, so a graded cell at one rim is a gridline across the WHOLE
        // part and the fan's cost is a line count, not a cell size. The honest way to split that is
        // to ask this same function for the grid it would have built with no grading at all — which
        // is exactly the grid the edge mesh being off produces, since `hardX`/`hardY` (the conductor
        // edges themselves) do not depend on the edge mesh and `gradedX`/`gradedY` feed nothing else.
        // Estimating it instead (log_r of the pitch ratio, times the attractor count) was the first
        // thing written and is wrong wherever the marcher's rescale or the cap enforcement moved a
        // line, which on real artwork is most of them.
        //
        // It costs one ungraded partition per axis — O(lines), no polygon scan, no cell assembly —
        // and only when grading is on at all. The scan below is where meshing's time actually goes.
        int bulkLinesX = anyGrowthX
            ? BuildGridLines(x0, x1, hardX, gradedX, hMaxX, false, pitch?.AtX).Length : gx.Length;
        int bulkLinesY = anyGrowthY
            ? BuildGridLines(y0, y1, hardY, gradedY, hMaxY, false, pitch?.AtY).Length : gy.Length;

        // ── MIM-13 — HOW MUCH OF THIS ARTWORK IS RIM ─────────────────────────────────────────────
        //
        // Perimeter x bulk pitch, over area: the fraction of the metal that lies within one cell of
        // an edge. On a strip of width w at pitch p it is 2p/w, so the shipped 10 um spiral at a 5 um
        // pitch reads 1.0 — every cell across it touches an edge and there is no interior at all —
        // while a patch reads a few percent. That is the discriminator item 3 needs and the ONE
        // number that separates "the edge mesh is a local correction here" from "the edge mesh is the
        // current distribution here".
        //
        // MEASURED FROM THE POLYGONS, NOT FROM THE MESH, on purpose: it has to mean the same thing
        // with the edge mesh on (where the rim cells are finer than the bulk pitch) and off, or the
        // note that fires only in the OFF case would be discriminating on a quantity it changed.
        // The pitch is the finest bulk value, which under-states the fraction — a warning raised on
        // it is never raised on artwork that is not really rim.
        double rimFraction = RimFraction(problem, Math.Min(hx, hy));

        // ── Cells ─────────────────────────────────────────────────────────────────────────────
        var cells  = new List<PlanarCell>();
        var bases  = new List<PlanarBasis>();
        var perLayerCells    = new int[problem.Layers.Count];
        var perLayerUnknowns = new int[problem.Layers.Count];

        int nx = gx.Length - 1, ny = gy.Length - 1;

        // PMS-1 R-pms1-5 — each via footprint polygon is tested only over the cells its bounding box spans, so the
        // scan is the footprints' own area rather than (via groups × the whole grid × every polygon of the group).
        // Planned here, before the stage opens, so the stage can declare the rows it will really scan.
        var footprints = ViaFootprintPlan.For(gridProblem.ViaList, gx, gy);

        // One continuous stage bar across the whole scan: every conductor layer's rows, then every
        // via's. Declared up front so the bar is honest from the first row rather than restarting
        // per layer, which would read as progress going backwards on a multi-level design.
        long scanRows = (long)ny * problem.Layers.Count + footprints.Rows;
        control?.BeginStage($"testing {ny:N0} row(s) against the metal", scanRows);

        var cellAtPerLayer = new int[problem.Layers.Count][];
        var mergedAfterLayer = new int[problem.Layers.Count];
        var conformal = new ConformalCounts();
        for (int li = 0; li < problem.Layers.Count; li++)
        {
            var layer = problem.Layers[li];
            control?.SetStageLabel($"scanning '{layer.Name}' ({li + 1} of {problem.Layers.Count})");

            // cellAt is a plain int[] indexed by (iy * nx + ix), never a dictionary: R-msh-2 forbids
            // any set/dictionary ITERATION on this path, and an array also makes the adjacency scan
            // that produces the rooftop pairs an exact integer question.
            var cellAt = new int[nx * ny];
            Array.Fill(cellAt, -1);
            cellAtPerLayer[li] = cellAt;

            int firstCell = cells.Count;
            if (s.BoundaryCells == PlanarBoundaryCells.Conformal)
            {
                BuildConformalCells(problem, layer, li, gx, gy, nx, ny, sliverAreaFraction,
                                    cells, cellAt, conformal, control, diagnostics);
            }
            else
            {
                // L8b's own loop, unchanged and deliberately not merged with the conformal one:
                // R-cut-2 asks for a Manhattan mesh to be BIT-IDENTICAL, and the cheapest way to
                // promise that is for the shipped path to be the same expressions in the same order.
                for (int iy = 0; iy < ny; iy++)
                {
                    control?.TickStage();
                    double yc = 0.5 * (gy[iy] + gy[iy + 1]);
                    var spans = RowSpans(layer, yc);
                    if (spans.Count == 0) continue;

                    int si = 0;
                    for (int ix = 0; ix < nx; ix++)
                    {
                        double xc = 0.5 * (gx[ix] + gx[ix + 1]);
                        while (si < spans.Count && spans[si].Hi < xc) si++;
                        if (si >= spans.Count) break;
                        if (xc < spans[si].Lo) continue;

                        cellAt[iy * nx + ix] = cells.Count;
                        cells.Add(new PlanarCell(li, ix, iy, gx[ix], gy[iy], gx[ix + 1], gy[iy + 1])
                        {
                            Film = FilmAt(problem, li, xc, yc),
                        });
                    }
                }
            }
            perLayerCells[li] = cells.Count - firstCell;
            mergedAfterLayer[li] = conformal.Merged;
        }

        // ── PCM-7 — WALL VIAS: what the oblique band must leave alone ───────────────────────────────────────────
        //
        // The walls are built after the local grid (below), on whatever cells it leaves, so their regions are made of the
        // coarse blocks a footprint touches rather than of the elementary grid every other feature's lines cut fine. The
        // band, which runs first, is kept off each footprint's positions and two rings round them.
        bool[]? wallKeep = null;
        if (wallPlan.Any)
        {
            wallKeep = new bool[nx * ny];
            foreach (var wv in wallPlan.Walls)
            {
                double bx0 = wv.Ring.Min(p => p.X), bx1 = wv.Ring.Max(p => p.X), by0 = wv.Ring.Min(p => p.Y), by1 = wv.Ring.Max(p => p.Y);
                int ix0 = Math.Max(0, LowerCell(gx, bx0) - 2), ix1 = Math.Min(nx - 1, LowerCell(gx, bx1) + 2);
                int iy0 = Math.Max(0, LowerCell(gy, by0) - 2), iy1 = Math.Min(ny - 1, LowerCell(gy, by1) + 2);
                for (int iy = iy0; iy <= iy1; iy++) for (int ix = ix0; ix <= ix1; ix++) wallKeep[iy * nx + ix] = true;
            }
        }

        // ── PMS-3 — STACKED REGIONS: decided once every level's cells exist, applied before any rooftop ────────
        //
        // Off, the plan is still found so the budget can say what turning it on would save; nothing is removed and
        // the cells and bases are exactly the setting-off mesh. On, the upper levels' interior cells are removed here,
        // on the cell lists, and the kept level's cell names the stack — so R-msh-2's (LayerIndex, IY, IX) order and
        // R-via-5's horizontal-then-vertical order hold unchanged on what remains.
        control?.SetStageLabel("finding via-joined stacked regions");
        // BST-12 — under the two-level band, PMS-3 runs on what the band leaves (RESOLVED.md §BST-12 §1, rule P2): a band
        // built first, with no stacked region, says which positions a stacked region may not take
        bool[]? stackExclude = null;
        if (s.TwoLevelBand && s.StackedRegions && s.BoundaryCells == PlanarBoundaryCells.Band
            && TwoLevelBandActsOn(gridProblem, s, ports))
        {
            var dry = BuildBand(gridProblem, s, gx, gy, x0, y0, cells, cellAtPerLayer, footprints, null, ports, leads,
                                edgeReference, edgeCap, null, wallKeep);
            stackExclude = new bool[nx * ny];
            foreach (var bl in dry)
                if (bl is not null)
                    for (int p = 0; p < bl.Removed.Length; p++) if (bl.Removed[p]) stackExclude[p] = true;
        }
        var stacked = PlanarStackedRegions.Find(gridProblem, gx, gy, cells, cellAtPerLayer, footprints,
                                                s.StackedRegionMinCells, s.StackedRegionRimCells, ports,
                                                s.StackedRegionMinSideM, stackExclude);
        bool stackApplied = s.StackedRegions && stacked is { Any: true } && !problem.HasThickMetal;     // thick metal keeps every level's faces
        if (stackApplied)
        {
            var oldToNew = new int[cells.Count];
            var kept = new List<PlanarCell>(cells.Count - stacked!.DroppedCells);
            Array.Clear(perLayerCells);
            for (int ci = 0; ci < cells.Count; ci++)
            {
                if (stacked.DropCell[ci]) { oldToNew[ci] = -1; continue; }
                oldToNew[ci] = kept.Count;
                var c = cells[ci];
                kept.Add(stacked.StackOfCell[ci] >= 0 && s.StackedRegionParallelSheet
                    ? c with { Stack = stacked.StackOfCell[ci] } : c);
                perLayerCells[c.LayerIndex]++;
            }
            foreach (var at in cellAtPerLayer)
                for (int k = 0; k < at.Length; k++)
                    if (at[k] >= 0) at[k] = oldToNew[at[k]];
            cells.Clear();
            cells.AddRange(kept);
        }

        // ── PCM-5 — THE CONFORMING BAND: metal near an oblique or curved edge leaves the grid ─────────────────────
        //
        // Built on the elementary grid every level shares, after any stacked region and before the local grid coarsens
        // it, so the band's inner boundary is made of elementary faces; the positions around it are kept elementary
        // below (R-pcm5-2). With no oblique edge on any level nothing here runs and the mesh is Staircase's, bit for bit.
        PlanarBandLevel?[]? band = null;
        int bandCutBacks = 0, bandFailedRegions = 0;
        var bandKeepElementary = new bool[]?[problem.Layers.Count];
        if (s.BoundaryCells == PlanarBoundaryCells.Band &&
            problem.Layers.Any(l => PlanarBandMesher.HasOblique(l.Polygons)))
        {
            band = BuildBand(gridProblem, s, gx, gy, x0, y0, cells, cellAtPerLayer, footprints,
                             stackApplied ? stacked : null, ports, leads, edgeReference, edgeCap, control, wallKeep);
            var drop = new bool[cells.Count];
            for (int li = 0; li < band.Length; li++)
            {
                if (band[li] is not { } bl) continue;
                bandCutBacks += bl.CutBacks;
                bandFailedRegions += bl.FailedRegions;
                var at = cellAtPerLayer[li];
                var keepHere = bandKeepElementary[li] = new bool[nx * ny];
                for (int p = 0; p < bl.Removed.Length; p++)
                {
                    if (!bl.Removed[p]) continue;
                    if (at[p] >= 0) { drop[at[p]] = true; at[p] = -1; }
                    int ix = p % nx, iy = p / nx;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int jx = ix + dx, jy = iy + dy;
                            if (jx >= 0 && jx < nx && jy >= 0 && jy < ny) keepHere[jy * nx + jx] = true;
                        }
                }
            }
            if (drop.Any(d => d))
            {
                var oldToNew = new int[cells.Count];
                var keptCells = new List<PlanarCell>(cells.Count);
                for (int ci = 0; ci < cells.Count; ci++)
                {
                    if (drop[ci]) { oldToNew[ci] = -1; continue; }
                    oldToNew[ci] = keptCells.Count;
                    keptCells.Add(cells[ci]);
                }
                foreach (var at in cellAtPerLayer)
                    for (int k = 0; k < at.Length; k++)
                        if (at[k] >= 0) at[k] = oldToNew[at[k]];
                cells.Clear();
                cells.AddRange(keptCells);
            }
            Array.Clear(perLayerCells);
            foreach (var c in cells) perLayerCells[c.LayerIndex]++;
        }

        // ── PMS-4 — THE LOCAL GRID: today's cells, coarsened into blocks where no line inside is needed ────────────
        //
        // Decided on the cells the tensor grid just built (after any stacked region), so a block is a union of whole
        // elementary cells and tiles exactly what they tile. Off, nothing here runs and every line below is the
        // tensor grid's own path.
        PlanarLocalGridResult? local = null;
        if (s.LocalGrid)
        {
            control?.SetStageLabel("coarsening the grid away from the features");
            // A block may not span a gap: it would join the metal on its two sides (RemoveJoinsAcrossGaps).
            for (int li = 0; li < problem.Layers.Count; li++)
                KeepGapsElementary(problem.Layers[li], cellAtPerLayer[li], gx, gy, nx, ny, ref bandKeepElementary[li]);
            local = PlanarLocalGrid.Coarsen(new PlanarLocalGrid.Inputs(
                    gridProblem, gx, gy, gridDiag!,
                    CapX: v => pitch is null ? hWave : pitch.AtX(v),
                    CapY: v => pitch is null ? hWave : pitch.AtY(v),
                    BaseStepX: pitch is null ? hWave : pitch.MaxPitchX,
                    BaseStepY: pitch is null ? hWave : pitch.MaxPitchY,
                    DetailFloorM: detailFloor,
                    MinCellsAcross: s.MinCellsAcrossConductor,
                    Reach: s.LocalReachCells,
                    Balance: s.LocalGridBalance,
                    ForceElementary: s.LocalGridForceElementary,
                    Ports: ports,
                    Footprints: footprints,
                    KeepElementary: bandKeepElementary,
                    EdgeCells: s.EdgeMesh && s.EdgeCells > 0),
                cells, cellAtPerLayer, control);
            Array.Clear(perLayerCells);
            foreach (var c in cells) perLayerCells[c.LayerIndex]++;
        }

        // ── PCM-7 — WALL VIAS: each qualifying footprint is a small band region of its own on every level it joins ─────
        //
        // Built after the local grid, on the cells it leaves (whole blocks where it coarsened), and after the oblique band,
        // which was kept off them. A region that cannot be built sends its via back to the solid model: the mesh is built
        // again with it solid, so it gets its gridlines.
        PlanarWallLevel?[]? wallLevels = null;
        if (wallPlan.Any)
        {
            control?.SetStageLabel("meshing the wall vias");
            wallLevels = new PlanarWallLevel?[problem.Layers.Count];
            // the positions a solid footprint's vertical bases stand on: a wall region may not take one
            var solidViaPos = new bool[nx * ny];
            foreach (var group in footprints.Vias)
                foreach (var box in group.Boxes)
                    for (int iy = box.Y0; iy <= box.Y1; iy++)
                        for (int ix = box.X0; ix <= box.X1; ix++) solidViaPos[iy * nx + ix] = true;
            var failedWalls = new HashSet<(int Via, int Polygon)>();
            var failedWhy = new Dictionary<string, int>(t_wallReasons ?? []);
            for (int li = 0; li < problem.Layers.Count; li++)
            {
                var on = Enumerable.Range(0, wallPlan.Walls.Count)
                    .Where(w => wallPlan.Walls[w].Upper == li || (!wallPlan.Walls[w].ToGround && wallPlan.Walls[w].Lower == li))
                    .ToList();
                if (on.Count == 0) continue;
                var wl = PlanarViaWalls.BuildLevel(li, wallPlan, on, gx, gy, cellAtPerLayer[li], cells, x0, y0, control, solidViaPos,
                                                 PlanarPorts.FacePositions(ports, li, gx, gy, cellAtPerLayer[li]));
                foreach (int f in wl.Failed) failedWalls.Add((wallPlan.Walls[f].ViaIndex, wallPlan.Walls[f].PolygonIndex));
                foreach (var (why, cnt) in wl.Reasons) failedWhy[why] = failedWhy.GetValueOrDefault(why) + cnt;
                wallLevels[li] = wl;
            }
            if (failedWalls.Count > 0)
            {
                var prev = t_wallForceSolid;
                var prevWhy = t_wallReasons;
                var union = new HashSet<(int, int)>(failedWalls);
                if (prev is not null) union.UnionWith(prev);
                t_wallForceSolid = union;
                t_wallReasons = failedWhy;
                try
                {
                    return Mesh(problem, settings, edgeReference, control, rimGrading, sliverAreaFraction, diagnostics,
                                accelerated, lengthFormat, ports, edgeRefinementCap, leads, aimOn, gridDiagnostics);
                }
                finally { t_wallForceSolid = prev; t_wallReasons = prevWhy; }
            }
            var dropW = new bool[cells.Count];
            for (int li = 0; li < wallLevels.Length; li++)
            {
                if (wallLevels[li] is not { } wl) continue;
                var at = cellAtPerLayer[li];
                for (int p = 0; p < wl.Removed.Length; p++)
                {
                    if (!wl.Removed[p]) continue;
                    if (at[p] >= 0) { dropW[at[p]] = true; at[p] = -1; }
                }
            }
            var oldToNewW = new int[cells.Count];
            var keptW = new List<PlanarCell>(cells.Count);
            for (int ci = 0; ci < cells.Count; ci++)
            {
                if (dropW[ci]) { oldToNewW[ci] = -1; continue; }
                oldToNewW[ci] = keptW.Count;
                keptW.Add(cells[ci]);
            }
            foreach (var at in cellAtPerLayer)
                for (int k = 0; k < at.Length; k++)
                    if (at[k] >= 0) at[k] = oldToNewW[at[k]];
            cells.Clear();
            cells.AddRange(keptW);
            Array.Clear(perLayerCells);
            foreach (var c in cells) perLayerCells[c.LayerIndex]++;
        }

        // PCM-5 / D4 — each level's band elements follow that level's grid cells, so every grid cell index is
        // renumbered by the elements of the levels below it and nothing else moves.
        var bandFirstElement = new int[problem.Layers.Count];
        var wallFirstElement = new int[problem.Layers.Count];
        if (band is not null || wallLevels is not null)
        {
            var withBand = new List<PlanarCell>(cells.Count + (band?.Sum(b => b?.Elements.Count ?? 0) ?? 0)
                                                + (wallLevels?.Sum(w => w?.Elements.Count ?? 0) ?? 0));
            var oldToNew = new int[cells.Count];
            int ci = 0;
            for (int li = 0; li < problem.Layers.Count; li++)
            {
                while (ci < cells.Count && cells[ci].LayerIndex == li) { oldToNew[ci] = withBand.Count; withBand.Add(cells[ci]); ci++; }
                bandFirstElement[li] = withBand.Count;
                if (band?[li] is { } bl) withBand.AddRange(bl.Elements);
                // PCM-7 — a level's wall elements follow its band elements
                wallFirstElement[li] = withBand.Count;
                if (wallLevels?[li] is { } wl) withBand.AddRange(wl.Elements);
            }
            foreach (var at in cellAtPerLayer)
                for (int k = 0; k < at.Length; k++)
                    if (at[k] >= 0) at[k] = oldToNew[at[k]];
            cells.Clear();
            cells.AddRange(withBand);
            Array.Clear(perLayerCells);
            foreach (var c in cells) perLayerCells[c.LayerIndex]++;
        }

        // The metal runs a level's gap test looks up; null where the level has no slanted edge and so no gap without a row of its own.
        Dictionary<(bool Row, double At), List<Span>>? GapRuns(int li) => HasSlantedEdge(problem.Layers[li]) ? [] : null;

        // PCM-7 — the wall regions' horizontal bases of level li, after its band's.
        void AddWallBases(int li)
        {
            if (wallLevels?[li] is not { } wl) return;
            int first = wallFirstElement[li];
            var at = cellAtPerLayer[li];
            var gaps = GapRuns(li);
            foreach (var spec in wl.Bases)
            {
                int a = spec.ElementA >= 0 ? first + spec.ElementA : at[spec.GridPositionA];
                if (a < 0) continue;
                if (gaps is not null && spec.ElementA < 0
                    && JoinsAcrossGap(problem.Layers[li], gaps, cells[a], cells[first + spec.ElementB], spec.Start, spec.End)) continue;
                bases.Add(new PlanarBasis(li, a, first + spec.ElementB, PlanarBasisDirection.Edge)
                    { EdgeStart = spec.Start, EdgeEnd = spec.End });
            }
        }

        // The band's bases of level li, after the level's grid bases (D4).
        void AddBandBases(int li)
        {
            if (band?[li] is not { } bl) return;
            int first = bandFirstElement[li];
            var at = cellAtPerLayer[li];
            var gaps = GapRuns(li);
            foreach (var spec in bl.Bases)
            {
                int a = spec.ElementA >= 0 ? first + spec.ElementA : at[spec.GridPositionA];
                if (a < 0) continue;
                if (gaps is not null && spec.ElementA < 0
                    && JoinsAcrossGap(problem.Layers[li], gaps, cells[a], cells[first + spec.ElementB], spec.Start, spec.End)) continue;
                bases.Add(new PlanarBasis(li, a, first + spec.ElementB, PlanarBasisDirection.Edge)
                    { EdgeStart = spec.Start, EdgeEnd = spec.End });
            }
        }

        for (int li = 0; li < problem.Layers.Count; li++)
        {
            var cellAt = cellAtPerLayer[li];

            if (local is not null)
            {
                int first = bases.Count;
                LocalGridRooftops(li, cellAt, cells, gx, gy, nx, ny, mergedAfterLayer[li] > 0, conformal, bases);
                RemoveJoinsAcrossGaps(problem.Layers[li], cells, bases, first);
                AddBandBases(li);
                AddWallBases(li);
                perLayerUnknowns[li] = bases.Count - first;
                continue;
            }

            // R-msh-6: N is the number of SHARED INTERNAL EDGES — one rooftop per adjacent pair.
            //
            // R-cut-4 — TWO THINGS A MERGED CELL BREAKS, and both are decided HERE, in the mesher,
            // where the basis set is built, rather than in the fill where they would be a guard on a
            // division. A cell that absorbed a sliver covers TWO grid positions, so (a) the two can be
            // "adjacent" to each other, which is a rooftop from a cell to itself and is not a basis at
            // all; and (b) both can be adjacent to the same third cell, which would be the SAME
            // unknown counted twice and a singular matrix. The `seen` set is a MEMBERSHIP test only —
            // it is never iterated, so R-msh-2's ordering contract is untouched — and it is allocated
            // only when a merge actually happened.
            var seen = mergedAfterLayer[li] > 0 ? new HashSet<(int, int, int)>() : null;
            int firstBasis = bases.Count;
            for (int iy = 0; iy < ny; iy++)
                for (int ix = 0; ix < nx; ix++)
                {
                    int a = cellAt[iy * nx + ix];
                    if (a < 0) continue;
                    if (ix + 1 < nx && cellAt[iy * nx + ix + 1] is var bx && bx >= 0 && bx != a &&
                        (seen is null || seen.Add((Math.Min(a, bx), Math.Max(a, bx), 0))))
                    {
                        if (FaceCarriesABasis(cells[a], cells[bx], PlanarBasisDirection.X, gx[ix + 1], conformal))
                            bases.Add(new PlanarBasis(li, a, bx, PlanarBasisDirection.X));
                    }
                    if (iy + 1 < ny && cellAt[(iy + 1) * nx + ix] is var by && by >= 0 && by != a &&
                        (seen is null || seen.Add((Math.Min(a, by), Math.Max(a, by), 1))))
                    {
                        if (FaceCarriesABasis(cells[a], cells[by], PlanarBasisDirection.Y, gy[iy + 1], conformal))
                            bases.Add(new PlanarBasis(li, a, by, PlanarBasisDirection.Y));
                    }
                }
            RemoveJoinsAcrossGaps(problem.Layers[li], cells, bases, firstBasis);
            AddBandBases(li);
            AddWallBases(li);
            perLayerUnknowns[li] = bases.Count - firstBasis;
        }

        // ── L9c — VERTICAL (via) bases, AFTER every horizontal basis of every level ────────────
        //
        // R-via-5, and the ordering is the contract rather than a consequence: adding a via
        // renumbers no horizontal unknown and adding a level renumbers no via. Interleaving them per
        // level would destroy both, and ports, the current-density map and de-embedding all index by
        // this vector. Within the vertical block the order is (via as given, IY, IX) — integers
        // throughout, exactly as R-msh-2 requires, with no dictionary or set on the path.
        //
        // A vertical basis exists where THREE things coincide: the via's footprint covers the cell,
        // and BOTH levels carry metal there. The third condition is what makes the basis an
        // attachment mode rather than a dangling filament — a via that lands where there is no metal
        // has nothing to conserve charge against, and is dropped and counted rather than solved.
        int firstVia = bases.Count;
        int viaFootprintCells = 0, viaUnattached = 0, stackedVertical = 0;
        int groundUnknowns = 0;
        var rowMark = new int[Math.Max(nx, 0)];
        int rowStamp = 0;
        for (int vi = 0; vi < gridProblem.ViaList.Count; vi++)
        {
            var via = gridProblem.ViaList[vi];
            control?.SetStageLabel($"scanning via footprints ({vi + 1} of {gridProblem.ViaList.Count})");
            // ── The GROUND-ATTACHMENT path (R-gv-5) ───────────────────────────────────────────
            //
            // A via to the plane has only ONE meshed foot, so the three-way coincidence above
            // becomes a two-way one: the footprint covers the cell, and the MESHED level carries
            // metal there. The plane always does — that is what makes it the ground plane.
            //
            // Both of L9c's silent mesher failures apply to this path too and it does NOT inherit
            // their tests: the footprint must still contribute HARD GRIDLINES (or the via vanishes
            // with no error — measured at zero vertical unknowns on a 40 µm footprint) and must
            // still NOT get the edge grading a conductor rim gets (measured at 2,448 unknowns
            // against 424). Both are handled in CollectBoundaryLines, which walks problem.ViaList
            // without caring which terminal a via names — so a ground via is covered by
            // construction, and asserted for this path specifically in SurfaceMesherTests.
            var upper = cellAtPerLayer[via.UpperLayerIndex];
            var lower = via.ToGround ? null : cellAtPerLayer[via.LowerLayerIndex];

            // PMS-1 R-pms1-5 — the SAME cells in the SAME (IY, IX) order as the whole-grid scan this replaced, so the
            // vertical bases are bit-identical: a polygon can contain a cell centre only inside its own bounding box
            // (the even-odd test counts no crossing outside it), so marking each polygon over its box's index range
            // and then walking the union's rows in order visits exactly the cells the old scan found covered. The
            // mark is one reused row of stamps — never a set (R-msh-2).
            var plan = footprints.Vias[vi];
            for (int iy = plan.Y0; iy <= plan.Y1; iy++)
            {
                control?.TickStage();
                double yc = 0.5 * (gy[iy] + gy[iy + 1]);
                int stamp = ++rowStamp;
                int rx0 = int.MaxValue, rx1 = -1;
                foreach (var box in plan.Boxes)
                {
                    if (iy < box.Y0 || iy > box.Y1) continue;
                    var poly = via.Polygons[box.Polygon];
                    for (int ix = box.X0; ix <= box.X1; ix++)
                    {
                        if (rowMark[ix] == stamp) continue;
                        if (!poly.Contains(0.5 * (gx[ix] + gx[ix + 1]), yc)) continue;
                        rowMark[ix] = stamp;
                        if (ix < rx0) rx0 = ix;
                        if (ix > rx1) rx1 = ix;
                    }
                }
                for (int ix = rx0; ix <= rx1; ix++)
                {
                    if (rowMark[ix] != stamp) continue;
                    // PMS-4 — one vertical basis per BLOCK, emitted at its low corner, so the order is (via, IY0, IX0)
                    // and the two feet are the same block on both levels. Every position of a block is covered alike.
                    if (local is not null && !local.IsCorner(via.UpperLayerIndex, iy * nx + ix, nx)) continue;

                    viaFootprintCells++;
                    // PMS-3 — a stacked region's interior carries no vertical basis: its levels are one sheet there.
                    if (stackApplied && stacked!.ChainOfVia[vi] >= 0 &&
                        stacked.InteriorChainAt[iy * nx + ix] == stacked.ChainOfVia[vi])
                    {
                        stackedVertical++;
                        continue;
                    }
                    int b = upper[iy * nx + ix];

                    if (via.ToGround)
                    {
                        if (b < 0) { viaUnattached++; continue; }
                        // Both cells name the ONE meshed foot; the signs come from Halves, and the
                        // grounded half carries Sign = 0 so the fill's four-term sum drops it.
                        bases.Add(new PlanarBasis(via.UpperLayerIndex, b, b,
                                                  PlanarBasisDirection.Z, AttachesToGround: true));
                        groundUnknowns++;
                        continue;
                    }

                    int a = lower![iy * nx + ix];
                    if (a < 0 || b < 0) { viaUnattached++; continue; }
                    bases.Add(new PlanarBasis(via.LowerLayerIndex, a, b, PlanarBasisDirection.Z));
                }
            }
        }
        int viaUnknowns = bases.Count - firstVia;

        // ── PCM-7 — WALL bases, after every grid vertical basis (R-via-5 holds: every horizontal basis comes first). One per
        // outline edge, in ring order from the polygon's own first vertex, walls in (via, polygon) order (R-pcm7-2). Its two
        // cells are the footprint triangles on that edge on the two levels; a ground via's are its one meshed foot, as every
        // ground attachment names it.
        int wallBases = 0;
        if (wallLevels is not null)
            for (int w = 0; w < wallPlan.Walls.Count; w++)
            {
                var wv = wallPlan.Walls[w];
                var up = wallLevels[wv.Upper]!.Foot[w];
                int[]? lo = wv.ToGround ? null : wallLevels[wv.Lower]!.Foot[w];
                for (int k = 0; k < wv.Ring.Length; k++)
                {
                    int b = wallFirstElement[wv.Upper] + up[k];
                    int a = wv.ToGround ? b : wallFirstElement[wv.Lower] + lo![k];
                    bases.Add(new PlanarBasis(wv.ToGround ? wv.Upper : wv.Lower, a, b, PlanarBasisDirection.Z,
                                              AttachesToGround: wv.ToGround)
                        { EdgeStart = wv.Ring[k], EdgeEnd = wv.Ring[(k + 1) % wv.Ring.Length] });
                    wallBases++;
                }
            }
        // ── BST-12 — a post's verticals on the two-level band: a band element inside a metal-to-metal post whose own
        // copy stands on the post's other level (same ring) is joined to it by a vertical basis, after every other one.
        int bandVerticals = 0;
        if (s.TwoLevelBand && band is not null)
            bandVerticals = AddBandVerticals(gridProblem, band, bandFirstElement, cells, bases);
        if (bandVerticals > 0)
            notes.Add($"Two-level band: {bandVerticals:N0} band element pair(s) inside a metal-to-metal post are joined by a " +
                      "vertical basis, so a line drawn on two levels joined by a post is banded on both rather than staircased.");
        if (wallPlan.Any || wallPlan.Declined > 0 || wallPlan.Ineligible.Count > 0)
            notes.Add($"Wall vias: {wallPlan.Walls.Count:N0} via footprint(s) carry their vertical current on their outline — " +
                      $"{wallBases:N0} wall basis function(s), one per outline edge, and no gridline of their own" +
                      (wallPlan.Walls.Count(w => w.Reflattened) is > 0 and var nRound
                          ? $"; {nRound:N0} of them drawn as a circle of more than {PlanarViaWallPlan.MaxWallVertices} vertices, re-flattened to " +
                            $"{PlanarViaWallPlan.RoundWallVertices} vertices of the circle's area"
                          : "") +
                      (wallPlan.Declined > 0
                          ? $"; {wallPlan.Declined:N0} that qualified are meshed solid (" +
                            string.Join(", ", (t_wallReasons ?? []).OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value:N0}: {kv.Key}")) + ")"
                          : "") +
                      // BST-3 R-bst3-4 — and those that never qualified, by Eligible's reason
                      (wallPlan.Ineligible.Count > 0
                          ? $"; {wallPlan.Ineligible.Values.Sum():N0} are not eligible and are meshed solid (" +
                            string.Join(", ", wallPlan.Ineligible.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                                                                 .Select(kv => $"{kv.Value:N0}: {kv.Key}")) + ")"
                          : "") +
                      ".");
        if (gridProblem.ViaList.Count > 0)
        {
            notes.Add($"{gridProblem.ViaList.Count} via(s) resolve onto {viaFootprintCells} cell(s) of the " +
                      $"shared grid and contribute {viaUnknowns} vertical unknown(s) — one per cell " +
                      "that carries metal on BOTH levels. The via mesh is not a separate mesh: L8b's " +
                      "D8 put every level on one tensor grid so that a vertical basis is a cell PAIR " +
                      "in z, exactly as a rooftop is a cell pair in x or y.");
            if (groundUnknowns > 0)
                notes.Add($"{groundUnknowns} of those are GROUND ATTACHMENTS — half rooftops whose " +
                          "lower terminal is the ground plane itself, which is the laterally " +
                          "infinite conductor the Green's function handles analytically and is never " +
                          "a meshed level. Their return charge is that plane's own image rather than " +
                          "a second divergence pulse on the metal, so unlike every other basis here " +
                          "their net charge is not zero.");
            if (viaUnattached > 0 || viaUnknowns == 0)
                notes.Add($"{viaUnattached} via footprint cell(s) were DROPPED because one of the two " +
                          $"levels carries no metal there, and {viaUnknowns} vertical unknown(s) " +
                          "survive. A via that lands on bare dielectric has nothing to conserve charge " +
                          "against; it is counted here rather than solved, because a dangling vertical " +
                          "filament would put a monopole at its foot and the wrongness would look like " +
                          "a bad mesh. A via that resolves onto NO cell at all is outside the meshed " +
                          "extent, which is the union of the conductor artwork.");
        }

        if (band is not null) SpreadOverPartFaces(cells, bases, gx, gy);
        var mesh = new PlanarMesh(cells, bases, layerNames, gx, gy)
        {
            Films  = MeshFilms(problem),
            Stacks = stackApplied && s.StackedRegionParallelSheet ? stacked!.Stacks : [],
            FeedWindows = local?.FeedWindows ?? [],
        };
        // BST-6 — a solid post's own metal, sideways, as a sheet class on its footprint cells. No cell, basis or order
        // moves; None (the engine default) returns the mesh by reference.
        var (postMesh, postCells) = PlanarPostSheets.Apply(mesh, problem,
            problem.HasThickMetal && s.PostSheet != PlanarPostSheet.None ? PlanarPostSheet.Lower : s.PostSheet);   // on the face the post stands on
        mesh = postMesh;
        if (postCells > 0)
            notes.Add($"{postCells:N0} via footprint cell(s) carry their solid post's own metal sideways, in parallel with " +
                      $"the level's sheet ({s.PostSheet switch { PlanarPostSheet.Lower => "on the lower level", PlanarPostSheet.Upper => "on the upper level", _ => "half on each level" }}).");
        // BST-8 — a solid post's verticals kept where current crosses between its levels, and one every λ_g/n between
        // (PlanarPostThinning). No cell or horizontal basis moves; 0 (the engine default) returns the mesh by reference.
        int postVerticalsKept = 0, postVerticalsDropped = 0;
        if (s.PostVerticalsPerWavelength > 0 && !double.IsInfinity(lambdaG) && lambdaG > 0)
        {
            (mesh, postVerticalsKept, postVerticalsDropped) =
                PlanarPostThinning.Apply(mesh, problem, ports, lambdaG / s.PostVerticalsPerWavelength);
            viaUnknowns -= postVerticalsDropped;
            if (postVerticalsDropped > 0)
                notes.Add($"Post verticals: {postVerticalsKept:N0} of {postVerticalsKept + postVerticalsDropped:N0} kept — at each " +
                          "post's ends and bends, at the ports, at joints and beside stacked regions, and one every " +
                          $"λ_g/{s.PostVerticalsPerWavelength} ({fmt(lambdaG / s.PostVerticalsPerWavelength)}) along each run.");
        }
        var bandCounts = band is null ? null : BandStats(mesh, band, bandFirstElement);
        if (stackApplied)
            notes.Add($"Stacked regions: {stacked!.Regions:N0} via-joined region(s), {stacked.AreaM2 * 1e12:N0} µm² in " +
                      $"all, are meshed as one conductor inside a {s.StackedRegionRimCells}-cell rim. Not created: " +
                      $"{stacked.DroppedCells:N0} cell(s) on the joined levels, {stacked.SavedRooftops:N0} rooftop(s) and " +
                      $"{stackedVertical:N0} vertical basis function(s) — {stacked.SavedRooftops + stackedVertical:N0} " +
                      "unknowns. The interior keeps the lowest joined level, which carries every joined level's sheet " +
                      "in parallel" +
                      (stacked.WhollyInsidePieces > 0
                          ? $"; {stacked.WhollyInsidePieces:N0} piece(s) of metal on a dropped level lay wholly inside an " +
                            "interior and went with it"
                          : "") +
                      (stacked.PortProtectedRegions > 0
                          ? $"; {stacked.PortProtectedRegions:N0} region(s) under a port are meshed as before"
                          : "") +
                      ".");
        if (mesh.Films.Count > 0)
        {
            int filmCells = cells.Count(c => c.Film >= 0);
            notes.Add($"{filmCells} of {cells.Count} cell(s) are resistive film (" +
                      string.Join(", ", mesh.Films.Select(f => $"'{f.Name}' {f.SheetResistanceOhmPerSq:G4} Ω/sq on '{layerNames[f.LayerIndex]}'")) +
                      "); each carries the film's sheet resistance as its surface impedance.");
        }

        // ── PM-2 — rooftop merging: the same grid, solved in a coarser basis where it is spread ──
        //
        // Nothing above this line reads the flag, so the cells, the elemental rooftops and every
        // gridline are the ones it off produces; only the unknown count the verdict is asked of
        // changes. Dense and single-level only — see PlanarRooftopMerge's header.
        bool hasBlocks = local is not null && mesh.HasBlocks;
        bool bandBuilt = band is not null && band.Any(b => b is { Any: true });
        if (s.RooftopMerging)
        {
            if (bandBuilt)
                notes.Add("Rooftop merging is on but was not applied: this mesh carries a conforming band " +
                          "(Boundary cells = Band), and merging is written for grid rooftops only.");
            else if (hasBlocks)
                notes.Add("Rooftop merging is on but was not applied: this mesh is on the local grid, which already " +
                          "coarsens where the size field allows.");
            else if (accel)
                notes.Add("Rooftop merging is on but was not applied: it is for the DENSE solve, and " +
                          "this setup uses the accelerated one. Turn the accelerated solve off to use it.");
            else if (!PlanarRooftopMerge.CanApplyTo(problem))
                notes.Add("Rooftop merging is on but was not applied: it is built for a single conductor " +
                          "level with no vias, and this mesh has more. The elemental mesh is solved.");
            else
            {
                var merge = BuildRooftopMerge(problem, mesh, gradedX, gradedY, hMaxX, hMaxY, pitch, ports, narrowest);
                // Nothing merged is the identity map: leave the mesh elemental, so the run is the
                // flag-off run to the bit and pays nothing for the panelled fill.
                if (merge.MergedRunCount == 0)
                    notes.Add("Rooftop merging is on and found nothing to merge: no cell here is more " +
                              $"than {PlanarRooftopMerge.SpreadFactor:G}× finer than the size field asks for " +
                              "outside the ports' calibrated end runs, so the elemental mesh is solved.");
                else
                {
                    mesh = mesh with { Merge = merge };
                    notes.Add($"Rooftop merging: {merge.ElementalCount:N0} elemental rooftops are solved as " +
                              $"{merge.Count:N0} unknowns, in {merge.MergedRunCount:N0} run(s) of rooftops " +
                              "merged along their own direction where the cells are more than " +
                              $"{PlanarRooftopMerge.SpreadFactor:G}× finer than the size field asks for once " +
                              "each edge fan is confined to the feature that raised it" +
                              (merge.PortProtectedCells > 0
                                  ? $"; {merge.PortProtectedCells:N0} cell(s) at the ports' calibrated end " +
                                    "runs are kept as they are"
                                  : "") +
                              ". The grid is unchanged; the fill is still of the elemental rooftops, and the " +
                              "matrix held and factored is the merged one.");
                }
            }
        }

        double minEdge = double.PositiveInfinity, maxEdge = 0, meshedArea = 0;
        foreach (var c in cells)
        {
            // R-msh's own quantities are asked of the GRID rectangle even for a cut cell: they exist
            // to police the λ_g/N cap and the transverse resolution, and both are properties of the
            // grid the cell was carved out of. The METAL's own extent is PlanarCell.Area, and it is
            // what MeshedAreaM2 sums — the tiling gate's quantity, kept separate on purpose.
            minEdge = Math.Min(minEdge, Math.Min(c.Width, c.Height));
            maxEdge = Math.Max(maxEdge, c.LongestEdge);
            meshedArea += c.Area;
        }
        if (cells.Count == 0) { minEdge = 0; maxEdge = 0; }

        int across = local is null
            ? MinCellsAcrossRun(mesh, nx, ny, problem.Layers.Count)
            : MinBlocksAcrossRun(cellAtPerLayer, nx, ny);

        // ── The notes a user would otherwise have to guess at ─────────────────────────────────
        if (double.IsInfinity(lambdaG))
            notes.Add("No sweep frequency was given, so the mesh is driven purely by geometry — " +
                      "the λ_g/N cell-size cap did not apply.");
        else
        {
            // R-emp-2 — the note quotes the MESH frequency, because that is what λ_g was taken at.
            // Leaving it reading "the highest frequency of the sweep" once MeshFrequencyHz exists
            // would produce a report claiming a mesh was sized at 20 GHz when it was sized at 10 —
            // the exact class of silently wrong statement this area keeps finding.
            // A STATED mesh frequency is the one used, above the sweep's top as well as below it (WaveCell), so only an unstated one is
            // "the top of the sweep": a 22 GHz stated over a 16 GHz sweep was reported as the sweep's top, its top moving the mesh.
            bool stated = s.MeshFrequencyHz is { } setF && setF > 0;
            string baseBlock = $"λ_g/{s.CellsPerWavelength} = {fmt(hWave)} at {Eng(meshFreqHz)}Hz, " +
                               (stated ? "as Mesh frequency states" : "the top of the sweep");

            // WHICH quantity actually set the cell size — BuildRefusal's own question, asked here too
            // (owner report, 2026-09-09). hx/hy are Math.Min(hWave, narrow/MinCells), so the cap binds
            // exactly when it is the smaller of the two on at least one axis.
            bool capBinds = hWave <= narrowX / s.MinCellsAcrossConductor
                         || hWave <= narrowY / s.MinCellsAcrossConductor;

            // ── A CAP THAT DID NOT BIND MUST NOT BE REPORTED AS ONE (owner report, 2026-09-09) ──
            //
            // This note said "Cell size capped at λ_g/N = … Changing it changes the unknown count"
            // unconditionally. On the reported connector cutout — 360 µm at its narrowest, so a 90 µm
            // pitch, against a λ_g/5 cap of 2.858 mm — that sentence is false twice over: nothing was
            // capped at 2.858 mm (the largest cell is 185 µm), and changing the mesh frequency changes
            // the unknown count by zero. Measured: 1,997 cells and 3,835 unknowns at 500 MHz, 1, 2, 5,
            // 10 and 20 GHz alike. The user lowered the frequency the note named, pressed Mesh, saw the
            // identical picture and the identical count, and reported it as a bug — which is exactly
            // what BuildRefusal was already rewritten to prevent (see its own header, 2026-08-14), for
            // the same reason, on the same geometry class. The refusal only fires past the unknown
            // ceiling, so a mesh that SOLVES was still being told the inert story.
            //
            // So: say which quantity is binding, and name the knob that moves it — never the one that
            // does not.
            notes.Add(capBinds
                ? $"Cell size capped at λ_g/{s.CellsPerWavelength} = {fmt(hWave)} — λ_g = {fmt(lambdaG)} " +
                  $"in εᵣ = {problem.Slab.Material.EpsR:G4} at {Eng(meshFreqHz)}Hz, " +
                  (!stated
                      ? "the highest frequency of the sweep. Widening the sweep upward will change " +
                        "this, and with it the unknown count."
                      : "the frequency the mesh is sized at. Changing it changes the unknown count.")
                : pitch is not null
                  // ── §7's defect, in the note that shares its wording (ANT-2). With the pitch
                  //    FIELD on, "forces this pitch everywhere" is simply false — the field spans a
                  //    range, the finest value is local to the narrowest neck, and Cells per
                  //    wavelength sets the ALONG pitch at every point of it. Telling a user the λ
                  //    knobs are inert here sends them away from the one that works.
                  //
                  //    ANT-3: a SHEET says the same thing in one direction fewer. λ sets the pitch
                  //    in both axes there, and the width floor is LOCAL to the narrow metal rather
                  //    than a transverse rule — so the sentence about "ACROSS" would be describing
                  //    a decomposition this mesh does not have.
                  ? (s.CurrentModel == PlanarCurrentModel.Sheet
                     ? $"Cells per wavelength sets the pitch in BOTH axes ({fmt(hWave)}); the metal's " +
                       $"own width sets it only where the metal is narrower than that, " +
                       $"{s.MinCellsAcrossConductor} cells over {fmt(narrowest)} at the narrowest. The " +
                       $"field spans {fmt(Math.Min(hx, hy))}–" +
                       $"{fmt(Math.Max(pitch.MaxPitchX, pitch.MaxPitchY))}, so BOTH knobs move this mesh."
                     : $"Cells per wavelength sets the pitch ALONG the current ({fmt(hWave)}); the metal's " +
                       $"own width sets it ACROSS, {s.MinCellsAcrossConductor} cells over " +
                       $"{fmt(narrowest)} at the narrowest. The field spans {fmt(Math.Min(hx, hy))}–" +
                       $"{fmt(Math.Max(pitch.MaxPitchX, pitch.MaxPitchY))}, so BOTH knobs move this mesh, " +
                       "each in its own direction.")
                  // EFAN/M3 — the same sentence BuildRefusal now carries, for the mesh that solves.
                  // The refusal fires only past the ceiling, so without this a user whose mesh is
                  // merely expensive is still sent round the two knobs this note has just called
                  // dead and never told which one is alive.
                  // brief-icf-1 R-icf1-5 — on the local grid the sentence below is false: its base block IS λ_g/N at the mesh
                  // frequency, so both knobs move it. Since R-icf4-1, artwork at most two blocks across on both axes starts from one
                  // block across it (BaseCuts), and there the two knobs set only how wide a block may grow: the note says which.
                  : local is not null
                  ? (PlanarLocalGrid.StartsFromArtwork(gx[^1] - gx[0], hWave) && PlanarLocalGrid.StartsFromArtwork(gy[^1] - gy[0], hWave)
                        ? $"The local grid starts from one block across the artwork: it spans at most {PlanarLocalGrid.ArtworkBaseBlocks:G} " +
                          $"base blocks of {baseBlock}, so Cells per wavelength and Mesh frequency set only how wide a block may grow, not " +
                          "where its first cuts fall"
                        : $"The local grid's base block is {baseBlock}, so Cells per wavelength and Mesh frequency set it" +
                          (stated ? "" : " — and so does the sweep's top frequency")) +
                    $"; the narrowest metal ({fmt(narrowest)}, {s.MinCellsAcrossConductor} across) sets the finest cells, " +
                    $"{fmt(Math.Min(hx, hy))}, near the features."
                  : $"Cells per wavelength and Mesh frequency do NOT set this mesh. The λ_g/" +
                    $"{s.CellsPerWavelength} cap is {fmt(hWave)}; the narrowest metal ({fmt(narrowest)}, " +
                    $"{s.MinCellsAcrossConductor} across) forces {fmt(Math.Min(hx, hy))} — " +
                    $"{hWave / Math.Min(hx, hy):G3}× finer, everywhere. To coarsen: " +
                    (s.MinCellsAcrossConductor > 1 ? "lower Cells across a conductor, " : "") +
                    (s.EdgeMesh && s.EdgeCells > 0
                        ? "turn the edge mesh off, narrow the range of widths, or analyse less."
                        : "narrow the range of widths, or analyse less."));

            // The second note quantifies the trade in the unit the user set, and fires ONLY below the
            // sweep's top — at or above it there is nothing under-resolved to report.
            //
            // …AND ONLY WHEN THE CAP ACTUALLY BINDS (2026-08-14). `effCellsPerLambda` is computed from
            // the CAP, not from the realised cell size, so where MinCellsAcrossConductor sets the
            // pitch instead this note states a flatly false number and then recommends two knobs that
            // change nothing. On the owner's reported taper it read "at 5 GHz the cells are λ_g/1"
            // while the cells were in fact 56 µm — λ_g/1120 — and told the user to raise the very
            // controls the refusal beside it had just said were inert. Same defect as the refusal's
            // own, in a note.
            if (stated && meshFreqHz < problem.MaxFrequencyHz && problem.MaxFrequencyHz > 0 && capBinds)
            {
                double effCellsPerLambda =
                    s.CellsPerWavelength * meshFreqHz / problem.MaxFrequencyHz;
                notes.Add($"Sized at {Eng(meshFreqHz)}Hz, not the sweep's {Eng(problem.MaxFrequencyHz)}Hz " +
                          $"top — so at the top the cells are λ_g/{effCellsPerLambda:G3}, not " +
                          $"λ_g/{s.CellsPerWavelength}.");
            }
        }

        notes.Add($"Narrowest conductor dimension {fmt(narrowest)}, meshed {across} cell(s) across " +
                  $"(target {s.MinCellsAcrossConductor}).");

        // ── M1 — SAY WHAT THE FLOOR DID, AND WHAT THE MESH WOULD HAVE BEEN WITHOUT IT ────────────
        //
        // A floor that silently coarsens a mesh is the same failure mode as a control that silently
        // does nothing: in both cases the number on screen is not the number the geometry asked for
        // and nothing says so. So this names the floor, how many shapes fell below it, and the pitch
        // it displaced — and when nothing fell below it, it says THAT, because "the floor is on and
        // it changed nothing here" is the answer to a question a user reading the count will ask.
        if (detailFloor > 0)
        {
            // …and when the EXTENT CAP is what set it, say the number that is actually in force
            // rather than the one the divisor asks for. On a part that is itself far below a
            // wavelength the two differ by orders of magnitude, and a note quoting λ_g/200 beside a
            // floor of 16 nm is the kind of statement this file keeps having to correct.
            string what = detailFloorCap < detailFloorAsked
                ? $"Detail floor {fmt(detailFloor)} — λ_g/{s.DetailFloorDivisor} would be " +
                  $"{fmt(detailFloorAsked)}, but this artwork is only {fmt(Math.Min(x1 - x0, y1 - y0))} " +
                  $"across, so the floor is held at " +
                  $"{(detailStated ? StatedDetailFloorMaxFractionOfExtent : CapMinFractionOfExtent):P0} of that"
                : $"Detail floor λ_g/{s.DetailFloorDivisor} = {fmt(detailFloor)}";

            notes.Add(narrowness.ShapesBelowFloor > 0
                ? $"{what}: {narrowness.ShapesBelowFloor} shape(s) are narrower than that and do not " +
                  "set the pitch — the narrowest is " +
                  $"{fmt(Math.Min(narrowness.RawNarrowX, narrowness.RawNarrowY))}, which would have " +
                  $"forced {fmt(unflooredPitch)} over the whole layout. They are still meshed; they " +
                  "are no longer what the mesh is sized on."
                : $"{what}: nothing on this artwork is narrower than that, so it changed nothing here.");
        }
        else if (s.DetailFloorDivisor > 0)
        {
            notes.Add("Detail floor: not applied — it is λ-relative and this mesh has no wavelength " +
                      "to be relative to.");
        }

        // ── M2 — SAY WHAT IT DID, always. A control that silently does nothing is the defect this
        //    whole thread started from, and this one is worth nothing unless the user can see that
        //    it acted, which direction it found, and what the two pitches came out as.
        if (pitchNote is not null) notes.Add(pitchNote);

        // ── The user owns mesh density; the mesher's job is to say what their number DID ─────────
        //
        // Owner instruction, 2026-09-09: mesh density is the user's responsibility, and a warning is
        // the most the mesher may do about a choice it dislikes — the run goes ahead regardless. So
        // this is a NOTE and never a refusal, and it never clamps.
        //
        // It CARRIED a second sentence until M0, warning that lowering this could raise the cell
        // count (220/200/180/160/180/200 over 8/6/4/3/2/1 across). That was never a property of this
        // control — it was `BuildGridLines`' grading marcher collapsing into a uniform crawl at the
        // finest cell size on the approach to every attractor, and coarsening the bulk pitch made
        // the crawl longer. `PartitionGraded` fixed it and the same ladder now reads
        // 264/220/198/176/154/154, so the warning is GONE rather than softened: a mesher that keeps
        // apologising for a defect it no longer has is telling the user something false.
        if (s.MinCellsAcrossConductor != PlanarMeshSettings.DefaultMinCellsAcrossConductor)
        {
            notes.Add($"Cells across: {s.MinCellsAcrossConductor} (default " +
                      $"{PlanarMeshSettings.DefaultMinCellsAcrossConductor}) — transverse pitch " +
                      $"{fmt(Math.Min(hx, hy))}.");

            if (s.MinCellsAcrossConductor < 2 && problem.Layers.Any(l => l.Polygons.Any(IsSlanted)))
                notes.Add(EmFinding.Warn("1 cell across a slanted or curved conductor can leave it open or join it to the next one, and the " +
                                         "answer is then another circuit's. Set Cells across conductor to 2 or more."));
            else if (s.MinCellsAcrossConductor < 2)
                notes.Add("At 1 cell across there is no transverse basis function (a rooftop spans a " +
                          "cell PAIR), so the edge singularity is not resolved at all. Fine on a line " +
                          "with uniform current across it.");
        }

        if (s.EdgeMesh && s.EdgeCells > 0)
        {
            // EFAN — the note quotes the fraction that was REALISED, never the 3% that was asked
            // for. A finest cell the floor has just coarsened, reported beside a literal "3%", is
            // the same class of statement as a cap that did not bind being reported as one.
            double c0Realised = Math.Max(c0 * c0Scale, ThickEdge(edgeRef));
            string ofWhat = $"{PlanarMeshSettings.EdgeFractionOfReference * c0Scale * 100:0.##}%";

            // The growth clamp decides how many cells a fan really has, so 1 and 2 can be one mesh: say both numbers.
            string edgeSteps = fanCells > 0 && fanCells != s.EdgeCells
                ? $"{s.EdgeCells} graded cell(s) asked for at each conductor edge, up to {fanCells} made"
                : $"{s.EdgeCells} graded cell(s) per conductor edge";

            notes.Add(edgeReference == PlanarEdgeReference.LocalConductorWidth && c0Coarsest > c0Realised
                ? $"Edge mesh on: {edgeSteps}, finest cell " +
                  $"{fmt(c0Realised)}–{fmt(c0Coarsest)} ({ofWhat} of the metal AT each edge), growing " +
                  "{r}× across, {0}× along.".Replace("{r}", $"{ratioX:G3}").Replace("{0}", $"{ratioY:G3}")
                : $"Edge mesh on: {edgeSteps}, finest cell " +
                  $"{fmt(c0Realised)} ({ofWhat} of {fmt(edgeRef)}, {DescribeReference(edgeReference)}), " +
                  $"growing {ratioX:G3}× across, {ratioY:G3}× along.");

            // …and when the floor is what set that fraction, SAY WHICH CONTROL DID IT. The edge cell
            // is the one quantity in this mesh a user cannot see and cannot set, so a number that
            // moved because they lowered Cells across has to name Cells across.
            if (c0Realised > c0 * c0Scale)
            {
                ofWhat = $"{c0Realised / edgeRef * 100:0.##}%";
                notes.Add($"Thick metal: the edge cell is {fmt(c0Realised)}, from the metal's thickness, or a quarter of its width if that is less. Finer cells do not change the answer.");
            }
            if (c0Scale > 1.0)
                notes.Add($"The edge cell is held at {ofWhat} of the metal rather than " +
                          $"{PlanarMeshSettings.EdgeFractionOfReference:P0}, because Cells across a " +
                          $"conductor is {s.MinCellsAcrossConductor}: an edge cell is never more than " +
                          $"{PlanarMeshSettings.MaxEdgeRefinement:G3}× finer than the pitch that " +
                          "setting asks for, so coarsening the mesh shortens the edge fan instead of " +
                          "lengthening it.");

            // ── M2 — THE FAN'S LENGTH, WHICH IS THE QUANTITY THAT ACTUALLY COSTS ────────────────
            //
            // A tensor product turns one graded cell into a gridline across the whole part, so what a
            // fan costs is its LENGTH IN CELLS and not its finest cell. Reporting the growth ratio
            // alone leaves that arithmetic to the reader, and it is the number that was eight on the
            // board this was measured on.
            //
            // …AND WHEN IT OVERRUNS WHAT WAS ASKED FOR, SAY SO RATHER THAN COARSENING THE EDGE CELL
            // TO HIDE IT. The ratio is clamped to MaxGrowthRatio, so a climb steeper than
            // r_max^EdgeCells cannot be made in EdgeCells cells and the fan simply runs longer — a
            // 349 µm feed rim beside a λ_g/20 bulk of 2.9 mm is a 276× climb and takes 5. Flooring
            // c0 to force the requested count back was built, measured to change not one cell on the
            // board this brief is about, and removed for coupling the edge cell to Cells per
            // wavelength (see Resolve). So the honest thing is left: the number, and why.
            if (fanCells > 0)
            {
                notes.Add($"Longest edge fan: {fanCells} cell(s) from its finest cell to the bulk " +
                          "pitch — " + (local is null
                              ? "each one is a gridline across the whole part, so this is what the edge mesh costs."
                              : "on the local grid each one is a row of cells along the edge.") +
                          (fanCells > s.EdgeCells
                              ? $" That is more than the {s.EdgeCells} asked for: the grading ratio is " +
                                $"bounded to {MinGrowthRatio:G3}–{MaxGrowthRatio:G3}×, and this rim's " +
                                "finest cell is further below the bulk pitch than that many steps can " +
                                "cover. What shortens it is a COARSER finest cell — wider metal at " +
                                "that rim, or a coarser Detail floor if the rim is import detail. " +
                                "Edge cells does not: lowering it cannot go below this, and raising " +
                                "it past here only lengthens the fan."
                              : ""));
            }

            // R-pm1-6: said only when it acted, so a mesh with no re-entrant corner reads as before.
            if (reentrantCorners > 0)
                notes.Add($"Edge fans at {reentrantCorners} re-entrant corner(s).");

            // …and when there is no such edge, SAY SO. "at every axis-parallel conductor edge" is
            // accurate and nobody reads the qualifier, so on an all-curved part the note above
            // reports an edge mesh that does not exist anywhere on the artwork. Same class as the
            // EffectiveEdgeCells clamp note below it: a control that silently does nothing is worse
            // than one that says why.
            if (attractX.Count == 0 || attractY.Count == 0)
            {
                bool neither = attractX.Count == 0 && attractY.Count == 0;
                string where = neither             ? "in either direction"
                             : attractX.Count == 0 ? "across (x)"
                                                   : "along (y)";
                notes.Add($"…but NO edge grading was applied {where}: no conductor edge here is both " +
                          "axis-parallel and long enough to carry the 1/√d current. " +
                          (neither ? "Edge cells will not change this mesh at all."
                                   : "Edge cells acts on the other direction only."));
            }

            // The growth ratio is CLAMPED (GrowthRatioFor), so past a geometry-dependent point the
            // requested cell count cannot be honoured and raising it further changes nothing at all.
            // Saying so is the difference between "this control does not do what I expected" and
            // "this control did nothing and never told me" (owner report, 2026-08-09: "I set my Edge
            // cells to 10 and expected the mesh to increase near the edges, but it appeared the same").
            //
            // ANT-2: this is asked of the REALISED fans rather than recomputed from c0 against
            // hx/hy. Those are the finest pitches the mesh contains, not the bulk any fan climbs to,
            // so with the pitch field on this note used to state a number no fan on the artwork had.
            // The OVER-run half moved into the fan-length note above, where the number already is.
            //
            // EFAN — AND WHEN THE FLOOR IS WHAT SHORTENED IT, THE CLAMP IS THE WRONG REASON. A fan
            // that runs short because c0 was held against Cells across a conductor is not a fan the
            // growth ratio could not express, and telling the user to look at Edge cells' bounds
            // sends them to a control that is not what moved.
            if (fanCells > 0 && fanCells < s.EdgeCells)
                notes.Add($"Edge cells: {fanCells} used, not the {s.EdgeCells} requested — " +
                          (c0Scale > 1.0
                              ? $"the edge cell is held at {ofWhat} of the metal because Cells across " +
                                $"a conductor is {s.MinCellsAcrossConductor}, so the climb from it to " +
                                "the bulk pitch takes fewer steps than that."
                              : $"the grading ratio is bounded to {MinGrowthRatio:G3}–{MaxGrowthRatio:G3}×, " +
                                $"so any value above ~{fanCells} meshes the same here.") +
                          " It sets how far the refinement reaches, never how fine the finest cell is.");
        }
        else
        {
            // ── MIM-13 item 3 — THE SAME SENTENCE, PROMOTED WHERE IT IS THE WHOLE ANSWER ─────────
            //
            // "loss and Z₀ will read low" is correct at every rim fraction and reads as one caveat
            // among thirty, which is what it is on a patch: a few percent of the metal is within a
            // cell of an edge and the 1/√d crowding is a local correction to a current the bulk
            // already describes. On a spiral inductor there IS no bulk — every cell across 10 µm of
            // metal touches an edge — and the quantity that reads low is the Q, which is the reason
            // the user is running a spiral through a full-wave kernel at all. A user who turns the
            // edge mesh off to fit under the ceiling is then trading exactly what they came for,
            // silently.
            //
            // So the sentence is a WARNING past the measured fraction and a note below it, with the
            // fraction itself quoted either way — the number is what lets a reader judge their own
            // artwork rather than take the class on trust. 0.5 is "mostly", literally: at or above
            // it more of the metal is rim than is not.
            string cost = "Edge mesh off — the 1/√d edge current is not resolved, so loss and Z₀ " +
                          "will read low.";
            // Thick metal errs the other way: its wall is one narrow cell beside a wide one (RESOLVED.md "Thick metal, Part A").
            if (problem.HasThickMetal)
                notes.Add(EmFinding.Warn("Edge mesh off — thick metal needs one edge cell beside each side wall. Without it, loss reads " +
                                         "up to a third high. Turn Edge mesh on, with one edge cell."));
            else notes.Add(rimFraction >= MostlyRimFraction
                ? EmFinding.Warn(
                    cost + $" {rimFraction:P0} of this artwork is within one cell of a conductor " +
                    "edge, so that is not a correction to the current here — it is most of the " +
                    "current. On a spiral or any other mostly-rim part the quantity it reads low is " +
                    "the Q. Turning the edge mesh on is what resolves it; if it was turned off to " +
                    "fit under the unknown ceiling, coarsening Cells across a conductor costs less " +
                    "accuracy than this does.")
                : cost + $" {rimFraction:P0} of this artwork is within one cell of a conductor " +
                         "edge, so on this part it is a correction rather than the answer.");
        }

        // ── The boundary model, said in the notes because this phase's whole visible effect is here
        //    and in the overlay. StaircasedPolygons must stop CLAIMING a staircase once the cells are
        //    conformal — the count still means "polygons that are not axis-aligned", but what happens
        //    to them is now the opposite of what the old wording said.
        if (staircased > 0 && s.BoundaryCells == PlanarBoundaryCells.Staircase)
            notes.Add($"{staircased} polygon(s) are not axis-aligned and are STAIRCASED — a bend, " +
                      "taper or curve carries a quantisation error that scales with the cell size. " +
                      "Boundary cells = \"Conformal\" cuts the cells to the metal instead.");
        else if (s.BoundaryCells == PlanarBoundaryCells.Band)
            notes.AddRange(BandNotes(band, bandCounts, staircased, bandCutBacks, bandFailedRegions, fmt));
        else if (s.BoundaryCells == PlanarBoundaryCells.Conformal)
        {
            notes.Add(staircased > 0
                ? $"Boundary cells are CONFORMAL: {conformal.Cut} cell(s) on {staircased} " +
                  "non-axis-aligned polygon(s) are cut to follow the metal rather than staircased, so " +
                  "the union of the cells is the drawn outline to round-off rather than to the cell " +
                  "size. The interior of the mesh is unchanged."
                : "Boundary cells are CONFORMAL, but this artwork is entirely axis-aligned so no cell " +
                  "needed cutting — the mesh is identical to the staircased one, which is what an " +
                  "axis-aligned outline means.");

            if (conformal.Merged > 0)
                notes.Add($"{conformal.Merged} sliver cell(s) were absorbed into the neighbour they " +
                          $"share their largest face with (below {DefaultSliverAreaFraction:P0} of a " +
                          "grid cell's area). A sliver is normalised by its own area, so leaving one " +
                          "in puts an enormous row in the matrix and destroys the conditioning " +
                          "silently — the matrix stays symmetric and still factors.");

            if (conformal.UnmergedSlivers > 0)
                notes.Add($"{conformal.UnmergedSlivers} sliver cell(s) had no ordinary neighbour to be " +
                          "absorbed into and were kept as they are. Their rows are poorly scaled; " +
                          "raising Cells per wavelength moves the grid off the outline and usually " +
                          "removes them.");

            if (conformal.RefusedFaces > 0)
                notes.Add($"{conformal.RefusedFaces} grid adjacency(ies) carry NO basis function: the " +
                          "two cells touch on the grid but their shared edge is outside the metal, or " +
                          "one of them is not swept by that edge — a rooftop there would push its unit " +
                          "current out through the metal's rim rather than across the edge. The " +
                          "unknown count already excludes them.");

            if (conformal.Fallback > 0)
                notes.Add($"{conformal.Fallback} cell(s) could NOT be cut and are staircased: " +
                          $"{conformal.FallbackMultiPolygon} touched by more than one drawn shape, " +
                          $"{conformal.FallbackHole} touched by a hole, " +
                          (conformal.FallbackFilmBoundary > 0 ? $"{conformal.FallbackFilmBoundary} straddling a resistive film's boundary, " : "") +
                          $"{conformal.FallbackNotFlowSimple} " +
                          "met by the outline in more than one run in BOTH directions at once. A cell " +
                          "crossed twice along every line through it is a mesh that is too coarse for " +
                          "its own artwork, so raise Cells per wavelength and this count falls.");

            // R-cvx-2 — the second count, kept separate from the first. A mesher that silently drops
            // a basis is as bad as one that silently re-shapes a cell.
            if (conformal.OneDirectionOnly > 0)
                notes.Add($"{conformal.OneDirectionOnly} cell(s) follow the metal but are describable " +
                          $"in ONE current direction only, and {conformal.RefusedFacesNotFlowSimple} " +
                          "basis function(s) across them were declined on that. The cell itself is cut " +
                          "and tiles the metal exactly — what it cannot carry is current running along " +
                          "the axis in which the outline crosses it twice. Raising Cells per wavelength " +
                          "separates the two crossings into different cells and the count falls.");
        }

        // R-msh-8a — and the WORDING here is the owner's correction of 2026-08-14, not a rephrasing.
        //
        // This note used to open "X already has a validated analytic model, which is effectively free"
        // and then argue for it. A user reading it is standing in the EM setup, having deliberately
        // chosen the full-wave kernel for this exact part; being told the cheap model exists is
        // something they already know, and leading with it reads as "you are doing this wrong". The
        // note's real job is the opposite one: say what the expensive run BUYS over the cheap one, so
        // the user can tell whether they want it — and, when the two answers land close together, know
        // that is agreement rather than a wasted afternoon.
        foreach (var alt in problem.Alternatives)
            notes.Add($"{alt.Subject} — {alt.Reason}");

        int n = mesh.SolvedUnknownCount, filledCells = cells.Count;
        // Thick metal: two faces and their walls are what is solved, so they are what is counted. A mesh they cannot be put
        // on is refused here, where the user reads it, rather than at the first frequency.
        string? thickRefusal = null;
        PlanarMesh filled = mesh;
        long thickBytes = 0;
        if (problem.HasThickMetal)
            try
            {
                var thickProblem = PlanarThickProblem.For(problem);
                (filled, n) = PlanarThickMesh.SolvedOn(thickProblem, mesh, PlanarLevels.From(problem));
                filledCells = filled.Cells.Count;
                if (limit is not null) thickBytes = PlanarThickMesh.PairBytes(thickProblem, filled, mesh);
            }
            catch (PlanarThickMetalRefusedException ex) { thickRefusal = ex.Message; }
        if (problem.HasThickMetal && aimOn) thickRefusal ??= PlanarSolveContext.ThickAcceleratedRefusal;
        // A limit the setup states is the user's own number, and the run checks it against the
        // machine's memory before it starts — so nearing it is not a warning of the mesher's.
        // With a memory limit the count it allows depends on THIS mesh's cells, so it is asked again
        // now that they are known.
        // CAP-3 — judged against a memory limit, a mesh in hand on the dense path is judged on its OWN
        // cores, counted (the class count is a property of the artwork). With no limit the ceiling is the
        // fixed count and the bytes beside it are the a-priori figure every guard below quotes too; the
        // accelerated path holds no dense cores and keeps the estimate.
        // Counting is O(band) — 4.5·10⁸ pair classifications at N ≈ 60,000, minutes of `check` on a board
        // that cannot run anyway. When the dense matrix ALONE (cores of zero bytes) is already past the
        // limit, no count can bring the mesh back under it, so the verdict is decided and the estimate
        // stands in for the bytes quoted beside it.
        bool pastWithNoCores = limit is not null && !accel
            && n > CeilingFor(false, limit, new PlanarCoreFootprint(filledCells, 0, 0, 2, 0, Counted: false));
        // PMS-5 — a block mesh's cores are its support mesh's, and PlanarCoreFootprint counts those (R-pms5-3).
        var coreFootprint = new Lazy<PlanarCoreFootprint>(() => (limit is null || pastWithNoCores
            ? PlanarCoreFootprint.Estimate(n, filledCells)
            : PlanarCoreFootprint.For(accel || bandBuilt ? null : filled, n, filledCells)).Beside(thickBytes));
        if (limit is not null) ceiling = CeilingFor(accel, limit, coreFootprint.Value);
        bool pastMachine = n > ceiling && limit is not null;
        // A sweep with no frequency above 0 Hz is solved as a CONDUCTION network on these rooftops (PlanarDcSolve,
        // LF1): no dense matrix is formed, so neither the machine limit nor the dense ceiling describes it. Asked only
        // with a memory limit handed down — the product's path — so an engine-direct caller's verdict is unchanged.
        bool conductionOnly = limit is not null && !(problem.MaxFrequencyHz > 0);
        if (conductionOnly) pastMachine = false;

        // EMB-4 R-emb4-2 — the accelerated solve is ON but this mesh is judged on the DENSE ceiling (before BST-8, a mesh
        // with more than one metal level or a via; now only a caller that asks for it). The sentences below quote
        // the dense bytes, so they also say what the accelerated operator this run actually builds holds — its own
        // estimate, from the near set it will factor (PlanarNearFieldEstimate) — or a run the accelerator holds in
        // well under a gigabyte reads as needing tens.
        // BST-8 — and on a multi-level mesh judged on the accelerated ceiling, whose dense border (16·N_h·N_z bytes) the count
        // alone does not see: past the machine's memory by that estimate it is past the machine, and the run asks.
        bool multiLevelAccel = accel && problem.RequiresGeneralKernel;
        PlanarNearFieldEstimate? aimEstimate = aimOn && (!accel || multiLevelAccel) && !bandBuilt && problem.Slab.HeightM > 0
            ? PlanarNearFieldEstimate.For(mesh, problem.Slab.HeightM, null, control?.Token ?? default)
            : null;
        // An estimate that is only a lower bound (its near set too large to analyse) cannot say the run fits, so it is
        // asked about too: on the stacked Wilkinson it stated 5.3 GB and the run passed 9 GB (RESOLVED.md §BST-8 §6).
        if (multiLevelAccel && !conductionOnly && limit is { } lim && aimEstimate is { } est0
            && (est0.PeakBytes > lim || est0.PeakIsLowerBound))
            pastMachine = true;
        var verdict = conductionOnly ? PlanarBudgetVerdict.Ok
                    : thickRefusal is not null ? PlanarBudgetVerdict.Refused
                    : pastMachine ? PlanarBudgetVerdict.Warn
                    : n > ceiling ? PlanarBudgetVerdict.Refused
                    : limit is null && n >= (int)(ceiling * WarnFraction) ? PlanarBudgetVerdict.Warn
                    : PlanarBudgetVerdict.Ok;

        // ── MIM-13 item 2 — THE BUDGET GOES FIRST, AND IT GOES OUT WHATEVER THE VERDICT ──────────
        //
        // Inserted at index 0 rather than appended: it is the summary of everything below it, and a
        // summary at the bottom of thirty sentences is not a summary. It is written on an Ok mesh
        // too — seeing the headroom before it runs out is most of the point.
        bool sheets = n == mesh.SolvedUnknownCount;      // the per-level counts are the sheet mesh's
        string budget = BuildBudget(n, cells.Count, coreFootprint, sheets ? viaUnknowns : 0, sheets ? mesh.LayerNames : [], perLayerUnknowns,
                                    gx.Length, gy.Length, bulkLinesX, bulkLinesY,
                                    accelerated: accel, multiLevel: problem.RequiresGeneralKernel,
                                    rimFraction: rimFraction,
                                    edgeMesh: s.EdgeMesh && s.EdgeCells > 0,
                                    limit: limit, limitSource: limitSource, aimEstimate: aimEstimate);
        if (n > mesh.SolvedUnknownCount)
            budget += $" Thick metal: {mesh.SolvedUnknownCount:N0} of them as sheets, {n:N0} on both faces and the side walls.";
        // PMS-3 — off, a qualifying region is a remedy that binds: it removes those unknowns and nothing else does.
        if (!s.StackedRegions && !problem.HasThickMetal && stacked is { Any: true })
            budget += $" Stacked regions would save {stacked.SavedUnknowns:N0} of these unknowns " +
                      $"({stacked.SavedRooftops:N0} rooftops, {stacked.SavedVertical:N0} vertical): " +
                      $"{stacked.Regions:N0} via-joined region(s), {stacked.AreaM2 * 1e12:N0} µm², carry metal on " +
                      "every joined level throughout.";
        // PMS-4 R-pms4-3 — the local grid's own count beside the budget's cells and unknowns.
        int steps = local is null ? 0 : RefinementSteps(mesh);
        if (local is not null)
        {
            budget += $" Local grid: {local.CoarseBlocks:N0} of {local.Blocks:N0} block(s) coarser than one grid cell, " +
                      $"{steps:N0} refinement step(s) (faces meeting more than one neighbour).";
            notes.Add($"The grid is local: each gridline is kept within {s.LocalReachCells} cell(s) of the feature that " +
                      "asked for it and wherever the size field needs it, and elsewhere a cell is a block of the shared " +
                      $"grid. Where they cross metal, on average {local.ActiveFractionX * (gx.Length - 2):N0} of the " +
                      $"{Math.Max(gx.Length - 2, 0):N0} candidate x-lines and {local.ActiveFractionY * (gy.Length - 2):N0} " +
                      $"of the {Math.Max(gy.Length - 2, 0):N0} y-lines are active ({local.ActiveFractionX:P0} / " +
                      $"{local.ActiveFractionY:P0}).");
        }
        notes.Insert(0, budget);
        if (conductionOnly)
            notes.Insert(1, "Every frequency in this sweep is 0 Hz, which is solved as a conduction network on these " +
                            "rooftops: no dense matrix is formed, so the memory figure above does not apply to this run.");

        // PMS-7 — the local grid is opt-in, so where it would bring a mesh that cannot run back down it is named as a
        // remedy, with the count it meshes at — and only there (a remedy that does not bind is not named). Asked only
        // of a tensor mesh that is refused or past this machine's memory: it costs a second mesh, which is small next
        // to a run that cannot start.
        int? localN = !s.LocalGrid && (verdict == PlanarBudgetVerdict.Refused || pastMachine)
            ? LocalGridUnknowns(problem, settings, edgeReference, control, rimGrading, sliverAreaFraction, accelerated,
                                lengthFormat, ports, edgeRefinementCap, leads, aimOn)
            : null;
        if (localN is { } ln0 && ln0 >= n) localN = null;

        string? refusal = null;
        if (thickRefusal is not null) refusal = thickRefusal;
        else if (verdict == PlanarBudgetVerdict.Refused)
            refusal = BuildRefusal(n, cells.Count, coreFootprint.Value, s, narrowX, narrowY, hx, hy, hWave, x1 - x0, y1 - y0,
                                   cellsAcrossRealised: across,
                                   accelerated: accel,
                                   acceleratedWouldFit: limit is null && !problem.HasThickMetal
                                                      && !accel
                                                      && n <= AcceleratedUnknownCeiling,
                                   multiLevel: problem.RequiresGeneralKernel,
                                   fmt: fmt,
                                   coarsestPitch: pitch is null
                                       ? 0 : Math.Max(pitch.MaxPitchX, pitch.MaxPitchY),
                                   limit: limit, limitSource: limitSource, localGridUnknowns: localN)
                    + GrownLeadClause(leads, fmt);
        else if (pastMachine)
            // CAP-1 follow-up — past the memory limit is a question at Simulate, not a refusal here. The
            // warning carries the refusal's own diagnosis (which quantity binds, what acts on the count),
            // since a user asked to Simulate Anyway is owed the same remedies a refused one was.
            notes.Add(EmFinding.Warn(
                MachineLimitWarning(n, cells.Count, 0, limit!.Value, limitSource, accel, coreFootprint.Value,
                                    aimEstimate) +
                " " + BuildRefusal(n, cells.Count, coreFootprint.Value, s, narrowX, narrowY, hx, hy, hWave,
                                   x1 - x0, y1 - y0,
                                   cellsAcrossRealised: across,
                                   accelerated: accel,
                                   acceleratedWouldFit: !accel && !problem.HasThickMetal
                                                      && n <= CeilingFor(true, limit, coreFootprint.Value),
                                   multiLevel: problem.RequiresGeneralKernel,
                                   fmt: fmt,
                                   coarsestPitch: pitch is null
                                       ? 0 : Math.Max(pitch.MaxPitchX, pitch.MaxPitchY),
                                   limit: limit, limitSource: limitSource, remediesOnly: true,
                                   localGridUnknowns: localN)
                + GrownLeadClause(leads, fmt)));
        else if (verdict == PlanarBudgetVerdict.Warn)
            notes.Add(accel
                ? $"{n:N0} unknowns is within {1 - WarnFraction:P0} of the {ceiling:N0}-unknown " +
                  "ACCELERATED ceiling (brief-em-aim-ceiling.md). It will solve, but a coarser mesh " +
                  "will solve much faster, and GMRES's own iteration count grows well before this " +
                  "ceiling on a mesh refined mainly by resolution rather than by extent."
                : $"{n:N0} unknowns is within {1 - WarnFraction:P0} of the {ceiling:N0} " +
                  $"ceiling ({PlanarSystem.ResidentBytes(n, coreFootprint.Value) / (1024.0 * 1024.0):N0} MB " +
                  "resident at the peak of one frequency point: matrix + factors + cached cores). " +
                  "It will solve, but a coarser mesh will solve much faster.");

        return new PlanarMeshReport(
            Mesh:                          mesh,
            CellCount:                     cells.Count,
            UnknownCount:                  n,
            CellsPerLayer:                 perLayerCells,
            UnknownsPerLayer:              perLayerUnknowns,
            MinCellEdgeM:                  minEdge,
            MaxCellEdgeM:                  maxEdge,
            CellsAcrossNarrowestConductor: across,
            NarrowestConductorWidthM:      narrowest,
            FrequencyHz:                   meshFreqHz,
            GuidedWavelengthM:             lambdaG,
            MaxCellSizeM:                  hWave,
            EdgeReferenceLengthM:          edgeRef,
            StaircasedPolygons:            staircased,
            ViaUnknownCount:               viaUnknowns,
            Verdict:                       verdict,
            Refusal:                       refusal,
            Notes:                         EmFindings.Texts(notes),
            BoundaryCells:                 s.BoundaryCells,
            CutCellCount:                  conformal.Cut,
            MergedSliverCount:             conformal.Merged,
            StaircaseFallbackCells:        conformal.Fallback,
            MeshedAreaM2:                  meshedArea,
            OneDirectionCells:             conformal.OneDirectionOnly,
            DetailFloorM:                  detailFloor,
            ShapesBelowDetailFloor:        narrowness.ShapesBelowFloor,
            LongestEdgeFanCells:           fanCells,
            Budget:                        budget,
            Findings:                      notes,
            CeilingUnknowns:               ceiling,
            AcceleratedCeiling:            accel,
            GridLinesX:                    gx.Length,
            GridLinesY:                    gy.Length,
            BulkGridLinesX:                bulkLinesX,
            BulkGridLinesY:                bulkLinesY,
            RimFraction:                   rimFraction)
        {
            PastMachineLimit    = pastMachine,
            MatrixAlonePastLimit = pastWithNoCores,
            StackedRegionCount  = stacked?.Regions ?? 0,
            StackedUnknownsSaved = stackApplied ? stacked!.SavedRooftops + stackedVertical : stacked?.SavedUnknowns ?? 0,
            LocalGrid           = local is not null,
            RefinementSteps     = steps,
            LocalGridBlocks     = local?.Blocks ?? 0,
            ActiveLineFractionX = local?.ActiveFractionX ?? 1.0,
            ActiveLineFractionY = local?.ActiveFractionY ?? 1.0,
            AcceleratedEstimate = aimEstimate,
            CoreBytes           = limit is null ? 0 : coreFootprint.Value.Bytes,
            ThickPairBytes      = thickBytes,
            BandLevels          = bandCounts?.Levels ?? [],
            BandSmallestAngleDeg = bandCounts?.SmallestAngleDeg ?? double.NaN,
            BandLargestNeighbourRatio = bandCounts?.LargestRatio ?? double.NaN,
            BandCutBacks        = bandCutBacks + bandFailedRegions,
            WallVias            = wallPlan.Walls.Count,
            WallBases           = wallBases,
            PostVerticalsKept   = postVerticalsKept,
            PostVerticalsDropped = postVerticalsDropped,
        };
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // PCM-5 — the conforming band
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>PCM-7 — (via, polygon) pairs the mesh being built again keeps solid; set only around that recursive call.</summary>
    [ThreadStatic] private static HashSet<(int Via, int Polygon)>? t_wallForceSolid;

    /// <summary>PCM-7 — why those were sent back, by reason, for the mesher's note.</summary>
    [ThreadStatic] private static Dictionary<string, int>? t_wallReasons;

    /// <summary>§PCM review — the reason a qualifying ground via under an internal port is meshed solid.</summary>
    internal const string InternalPortWallReason = "an internal port stands on it";

    private static int LowerCell(double[] g, double v)
    {
        int k = Array.BinarySearch(g, v);
        k = k >= 0 ? k : ~k - 1;
        return Math.Clamp(k, 0, g.Length - 2);
    }

    private static bool[]? KeepBoth(bool[]? a, bool[]? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        var r = new bool[a.Length];
        for (int i = 0; i < r.Length; i++) r[i] = a[i] || b[i];
        return r;
    }

    /// <summary>
    /// <b>PCM-5 — every level's band</b>, built on the elementary grid. Each oblique edge's rows are read off a strip
    /// meshed by this mesher with the run's own settings (RESOLVED.md §PCM-2), so an oblique edge gets the fan a
    /// Manhattan edge in its place would get. The VETO is what the band may not take (R-pcm5-5, R-pcm5-6): each port's
    /// feed window (the chord across the port, and the calibrated end run along it — the grown lead and the drawn uniform
    /// metal behind it), every via footprint and the cell around it, a stacked region's interior, and a film.
    /// </summary>
    private static PlanarBandLevel?[] BuildBand(
        PlanarProblem problem, PlanarMeshSettings s, double[] gx, double[] gy, double x0, double y0,
        List<PlanarCell> cells, int[][] cellAtPerLayer, ViaFootprintPlan footprints, PlanarStackedPlan? stacked,
        IReadOnlyList<PlanarPort>? ports, IReadOnlyList<PlanarFeedLead>? leads, PlanarEdgeReference edgeReference,
        double edgeCap, RunControl? control, bool[]? wallVeto = null)
    {
        int nx = gx.Length - 1, ny = gy.Length - 1, L = problem.Layers.Count;
        var veto = new bool[nx * ny];
        // PCM-7 — a wall via's region and the ring around it are the walls', exactly as a solid footprint's cell and ring
        if (wallVeto is not null) for (int p = 0; p < veto.Length; p++) veto[p] = wallVeto[p];

        // ports: the feed window — the chord across the port, and along it the calibrated END RUN: the lead the run grew
        // (outward from the drawn edge) and whatever uniform metal the drawing already had there, EndRunHeights in all,
        // inward from the lead's far end. With no lead the end run is the drawn metal's own, inward from the port.
        double endRun = PlanarCalibrationSettings.Default.EndRunHeights * Math.Max(0, problem.Slab.HeightM);
        double tol = 1e-9 * Math.Max(gx[^1] - gx[0], gy[^1] - gy[0]);
        if (ports is not null)
            foreach (var port in ports)
                foreach (var loc in port.NegativeLocation is { } neg ? new[] { port.Location, neg } : new[] { port.Location })
                {
                    bool alongX = port.Side is PlanarPortSide.MinX or PlanarPortSide.MaxX;
                    var levels = port.LayerIndex is { } pl ? new[] { pl } : Enumerable.Range(0, L).ToArray();
                    foreach (int li in levels)
                    {
                        if (li < 0 || li >= L) continue;
                        foreach (var poly in problem.Layers[li].Polygons)
                        {
                            var (bx0, by0, bx1, by1) = poly.Bounds();
                            if (loc.X < bx0 - tol || loc.X > bx1 + tol || loc.Y < by0 - tol || loc.Y > by1 + tol) continue;
                            double inward = port.Side is PlanarPortSide.MinX or PlanarPortSide.MinY ? 1 : -1;
                            double step = Math.Max(tol, 1e-3 * (alongX ? bx1 - bx0 : by1 - by0));
                            double at = (alongX ? loc.X : loc.Y) + inward * step;
                            var (c0, c1) = PortChord(poly, at, alongX, alongX ? loc.Y : loc.X);
                            if (!(c1 > c0)) (c0, c1) = alongX ? (by0, by1) : (bx0, bx1);
                            double a = alongX ? loc.X : loc.Y;
                            double grown = leads?.FirstOrDefault(l => l.PortNumber == port.Number)?.LengthM ?? 0;
                            double outer = a - inward * grown, inner = a + inward * Math.Max(0, endRun - grown);
                            double lo = Math.Min(outer, inner), hi = Math.Max(outer, inner);
                            if (!(hi > lo)) continue;
                            var (w0, w1, v0, v1) = alongX ? (lo, hi, c0, c1) : (c0, c1, lo, hi);
                            MarkBox(veto, gx, gy, Math.Max(w0, bx0), Math.Min(w1, bx1), Math.Max(v0, by0), Math.Min(v1, by1));
                        }
                    }
                }

        // via footprints and the cell around each
        var viaPos = new bool[nx * ny];
        for (int gvi = 0; gvi < footprints.Vias.Count; gvi++)
        {
            var group = footprints.Vias[gvi];
            // BST-12 — under the two-level band a metal-to-metal post no longer keeps the band off: both its levels take it
            if (s.TwoLevelBand && gvi < problem.ViaList.Count && !problem.ViaList[gvi].ToGround) continue;
            foreach (var box in group.Boxes)
                for (int iy = box.Y0; iy <= box.Y1; iy++)
                    for (int ix = box.X0; ix <= box.X1; ix++)
                        viaPos[iy * nx + ix] = true;
        }
        VetoWithRing(viaPos);

        // a stacked region's interior
        if (stacked is not null)
            for (int p = 0; p < veto.Length && p < stacked.InteriorChainAt.Length; p++)
                if (stacked.InteriorChainAt[p] >= 0) veto[p] = true;
        for (int li = 0; li < L; li++)
        {
            var at = cellAtPerLayer[li];
            for (int p = 0; p < at.Length; p++)
                if (at[p] >= 0 && cells[at[p]].Stack >= 0) veto[p] = true;   // BST-4: a film no longer vetoes
        }

        // the strip a straight edge of length L and width W would be meshed as, on this run's settings
        var stripSettings = s with
        {
            Auto = false, BoundaryCells = PlanarBoundaryCells.Staircase, LocalGrid = false, RooftopMerging = false,
            StackedRegions = false, MemoryLimitBytes = null,
        };
        var stripCache = new Dictionary<(long, long, bool, int), (double[] Ys, double[] Xs)>();

        var sharedArcs = s.TwoLevelBand && !PlanarBandMesh.PostOutlinesIgnoredForTest ? new PlanarBandSharedArcs() : null;
        var result = BuildLevels();
        // A post joins its two levels only where both are on the grid, or both carry the same band elements. An air bridge's landing
        // is neither: the metal below ends where the bridge starts, so the band meshes the two differently. The band is kept off a
        // post it would leave unjoined, and the grid joins it. Asked again of each new band, which can reach a post the last one did
        // not; what it is kept off only grows, so this ends.
        while (s.TwoLevelBand && KeepBandOffUnjoinedPosts()) result = BuildLevels();
        return result;

        bool KeepBandOffUnjoinedPosts()
        {
            var off = new bool[nx * ny];
            bool any = false;
            for (int vi = 0; vi < footprints.Vias.Count && vi < problem.ViaList.Count; vi++)
            {
                var via = problem.ViaList[vi];
                if (via.ToGround || (result[via.LowerLayerIndex] is null && result[via.UpperLayerIndex] is null)) continue;
                var (lo, hi) = (result[via.LowerLayerIndex], result[via.UpperLayerIndex]);
                var (loAt, hiAt) = (cellAtPerLayer[via.LowerLayerIndex], cellAtPerLayer[via.UpperLayerIndex]);
                var pairs = lo is not null && hi is not null ? BandPairs(lo, hi) : [];
                foreach (var box in footprints.Vias[vi].Boxes)
                {
                    var post = via.Polygons[box.Polygon];
                    var inPost = new List<int>();
                    double metal = 0, joined = 0;
                    for (int iy = box.Y0; iy <= box.Y1; iy++)
                        for (int ix = box.X0; ix <= box.X1; ix++)
                        {
                            int p = iy * nx + ix;
                            // a stacked region's interior is one sheet: joined without a basis
                            bool stackedHere = stacked is not null && stacked.ChainOfVia[vi] >= 0 && stacked.InteriorChainAt[p] == stacked.ChainOfVia[vi];
                            if (!stackedHere && (loAt[p] < 0 || hiAt[p] < 0)) continue;
                            if (!post.Contains(0.5 * (gx[ix] + gx[ix + 1]), 0.5 * (gy[iy] + gy[iy + 1]))) continue;
                            inPost.Add(p);
                            double area = (gx[ix + 1] - gx[ix]) * (gy[iy + 1] - gy[iy]);
                            metal += area;
                            if (stackedHere || (lo?.Removed[p] != true && hi?.Removed[p] != true)) joined += area;
                        }
                    foreach (var (a, _) in pairs)
                        if (post.Contains(lo!.Elements[a].CentroidX, lo.Elements[a].CentroidY)) joined += lo.Elements[a].Area;
                    if (joined >= 0.5 * metal) continue;
                    foreach (int p in inPost) if (!veto[p]) any = off[p] = true;
                }
            }
            if (any) VetoWithRing(off);
            return any;
        }

        PlanarBandLevel?[] BuildLevels()
        {
            sharedArcs?.Restart();
            var built = BuildEach();
            // a level that asked for more of an arc than the one before it had: that one again, as both now take it
            for (int again = 0; again < 2 && sharedArcs is { Changed: true }; again++) { sharedArcs.Restart(); built = BuildEach(); }
            return built;
        }

        PlanarBandLevel?[] BuildEach()
        {
            var levels = new PlanarBandLevel?[L];
            control?.BeginStage("building the conforming band", L, "level");
            for (int li = 0; li < L; li++)
            {
                var layer = problem.Layers[li];
                if (!PlanarBandMesher.HasOblique(layer.Polygons)) { control?.TickStage(); continue; }
                int level = li;
                (double[] Ys, double[] Xs) Strip(double lenUm, double wUm, bool fan)
                {
                    var key = ((long)Math.Round(lenUm * 1e3), (long)Math.Round(wUm * 1e3), fan, level);
                    if (stripCache.TryGetValue(key, out var hit)) return hit;
                    double lm = lenUm * 1e-6, wm = wUm * 1e-6;
                    var rect = new PlanarPolygon([new EmPoint(0, 0), new EmPoint(lm, 0), new EmPoint(lm, wm), new EmPoint(0, wm)]);
                    var strip = problem with
                    {
                        Layers = [layer with { Polygons = [rect], Films = [] }],
                        Vias = null, GroundOutline = null, AnalyticAlternatives = null,
                    };
                    PlanarMesh m;
                    try
                    {
                        m = Mesh(strip, fan ? stripSettings : stripSettings with { EdgeMesh = false }, edgeReference,
                                 edgeRefinementCap: edgeCap).Mesh;
                    }
                    catch (PlanarMeshRefusedException ex) { m = ex.Report.Mesh; }
                    double sy0 = m.GridY[0], sx0 = m.GridX[0];
                    var ys = m.GridY.Select(v => (v - sy0) * 1e6).Where(v => v <= wUm + 1e-6).ToList();
                    if (ys.Count < 2) ys = [0, wUm]; else ys[^1] = wUm;     // the strip's top edge is the metal's own width
                    var xs = m.GridX.Select(v => (v - sx0) * 1e6).ToArray();
                    return stripCache[key] = ([.. ys], xs);
                }
                // BST-4 — the level's films, each with its index in MeshFilms, so the band can keep its elements off their outlines
                List<(int, PlanarPolygon)>? films = null;
                if (layer.Films.Count > 0)
                {
                    int first = 0;
                    for (int l = 0; l < li; l++) first += problem.Layers[l].Films.Count;
                    films = [];
                    for (int f = 0; f < layer.Films.Count; f++)
                        foreach (var fp in layer.Films[f].Polygons) films.Add((first + f, fp));
                }
                // BST-12 — the outlines of the metal-to-metal posts on this level: no band element straddles one
                List<PlanarPolygon>? posts = null;
                if (s.TwoLevelBand && !PlanarBandMesh.PostOutlinesIgnoredForTest)
                    foreach (var via in problem.ViaList)
                        if (!via.ToGround && (via.LowerLayerIndex == li || via.UpperLayerIndex == li))
                            (posts ??= []).AddRange(via.Polygons);
                var built = PlanarBandMesher.Build(new PlanarBandLevelInputs(
                    li, layer.Polygons, gx, gy, cellAtPerLayer[li], veto, x0, y0, Strip, control, films, posts, sharedArcs));
                // BST-4 R-bst4-2 — a band element on a film carries the film, read at its centroid as a grid cell's is
                if (films is not null)
                    for (int k = 0; k < built.Elements.Count; k++)
                    {
                        var ring = built.Elements[k].Shape!.Ring;
                        var (cx, cy) = PolygonCentroid(ring);
                        int film = FilmAt(problem, li, cx, cy);
                        if (film >= 0) built.Elements[k] = built.Elements[k] with { Film = film };
                    }
                levels[li] = built;
                control?.TickStage();
            }
            return levels;
        }

        // the marked positions and the cell around each
        void VetoWithRing(bool[] marked)
        {
            for (int p = 0; p < marked.Length; p++)
            {
                if (!marked[p]) continue;
                int ix = p % nx, iy = p / nx;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int jx = ix + dx, jy = iy + dy;
                        if (jx >= 0 && jx < nx && jy >= 0 && jy < ny) veto[jy * nx + jx] = true;
                    }
            }
        }
    }

    /// <summary>Where the band meets only part of a grid cell's face, and could not take the cell, its currents there leave over the
    /// whole face (<see cref="PlanarBasis.OverWholeFace"/>).</summary>
    private static void SpreadOverPartFaces(List<PlanarCell> cells, List<PlanarBasis> bases, double[] gx, double[] gy)
    {
        var faces = new Dictionary<(int Cell, double X, double Y), (double Covered, double Length, List<int> Edges)>();   // looked up; each entry changes only its own bases
        void Cover(int c, EmPoint from, EmPoint to, double covered, int edge)
        {
            var key = (c, 0.5 * (from.X + to.X), 0.5 * (from.Y + to.Y));
            var f = faces.TryGetValue(key, out var had) ? had : (0, Math.Abs(to.X - from.X) + Math.Abs(to.Y - from.Y), []);
            if (edge >= 0) f.Edges.Add(edge);
            faces[key] = (f.Covered + covered, f.Length, f.Edges);
        }
        for (int i = 0; i < bases.Count; i++)
        {
            var b = bases[i];
            if (b.Direction == PlanarBasisDirection.Z) continue;
            var a = cells[b.CellA]; var c = cells[b.CellB];
            if (b.IsEdge)
            {
                var (e0, e1) = (b.EdgeStart!.Value, b.EdgeEnd!.Value);
                foreach (int k in new[] { b.CellA, b.CellB })
                    if (cells[k].Shape is null)
                    {
                        var (from, to) = PlanarBasisFunctions.FaceOf(cells[k], e0, e1);
                        Cover(k, from, to, Math.Abs(e1.X - e0.X) + Math.Abs(e1.Y - e0.Y), i);
                    }
                continue;
            }
            bool x = b.Direction == PlanarBasisDirection.X;
            var (lo, hi) = b.IsSegment ? x ? (gy[b.SegmentLo], gy[b.SegmentHi]) : (gx[b.SegmentLo], gx[b.SegmentHi])
                         : x ? (Math.Max(a.YMin, c.YMin), Math.Min(a.YMax, c.YMax)) : (Math.Max(a.XMin, c.XMin), Math.Min(a.XMax, c.XMax));
            double at = x ? a.XMax : a.YMax;
            foreach (int k in new[] { b.CellA, b.CellB })
                Cover(k, x ? new(at, cells[k].YMin) : new(cells[k].XMin, at), x ? new(at, cells[k].YMax) : new(cells[k].XMax, at), hi - lo, -1);
        }
        foreach (var (covered, length, edges) in faces.Values)
            if (edges.Count > 0 && covered < length * (1 - 1e-6))
                foreach (int i in edges) bases[i] = bases[i] with { OverWholeFace = true };
    }

    /// <summary>The elements of two levels' bands with one ring: what a post's vertical basis can join. By element index, lower first.</summary>
    private static List<(int Lower, int Upper)> BandPairs(PlanarBandLevel lower, PlanarBandLevel upper)
    {
        static (long, long) Key(PlanarCell c) => ((long)Math.Round(c.CentroidX * 1e10), (long)Math.Round(c.CentroidY * 1e10));
        var at = new Dictionary<(long, long), int>();   // looked up, never iterated (R-msh-2)
        for (int k = 0; k < upper.Elements.Count; k++) at[Key(upper.Elements[k])] = k;
        var pairs = new List<(int, int)>();
        for (int k = 0; k < lower.Elements.Count; k++)
        {
            var a = lower.Elements[k];
            if (!at.TryGetValue(Key(a), out int j)) continue;
            var b = upper.Elements[j];
            if (a.Shape!.Ring.Count == b.Shape!.Ring.Count && Math.Abs(a.Area - b.Area) <= 1e-9 * a.Area) pairs.Add((k, j));
        }
        return pairs;
    }

    /// <summary>BST-12 — the vertical bases of every metal-to-metal post on the band elements it covers: an element of
    /// the post's lower level whose centroid lies inside the post, matched to the element of the upper level with the same
    /// ring. Returns how many were added.</summary>
    private static int AddBandVerticals(PlanarProblem problem, PlanarBandLevel?[] band, int[] firstElement,
                                        List<PlanarCell> cells, List<PlanarBasis> bases)
    {
        int added = 0;
        var done = new HashSet<(int, int)>();
        foreach (var via in problem.ViaList)
        {
            if (via.ToGround) continue;
            int lo = via.LowerLayerIndex, hi = via.UpperLayerIndex;
            if (band[lo] is not { } bl || band[hi] is not { } bh) continue;
            foreach (var (k, j) in BandPairs(bl, bh))
            {
                int a = firstElement[lo] + k, b = firstElement[hi] + j;
                if (!via.Polygons.Any(p => p.Contains(cells[a].CentroidX, cells[a].CentroidY)) || !done.Add((a, b))) continue;
                bases.Add(new PlanarBasis(lo, a, b, PlanarBasisDirection.Z));
                added++;
            }
        }
        return added;
    }

    private static void MarkBox(bool[] mark, double[] gx, double[] gy, double x0, double x1, double y0, double y1)
    {
        if (!(x1 > x0) || !(y1 > y0)) return;
        int nx = gx.Length - 1;
        for (int iy = 0; iy < gy.Length - 1; iy++)
        {
            if (gy[iy + 1] <= y0 || gy[iy] >= y1) continue;
            for (int ix = 0; ix < nx; ix++)
                if (gx[ix + 1] > x0 && gx[ix] < x1) mark[iy * nx + ix] = true;
        }
    }

    /// <summary>The interval of a polygon's metal on the line across a port (x = at, transverse y, or y = at, transverse
    /// x) containing <paramref name="near"/>, or the nearest one; (0, 0) when the line misses it.</summary>
    private static (double Lo, double Hi) PortChord(PlanarPolygon poly, double at, bool transverseIsY, double near)
    {
        var xs = new List<double>();
        foreach (var ring in new[] { poly.Outer }.Concat(poly.HoleRings))
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                var (pa, pb) = (ring[j], ring[i]);
                double ua = transverseIsY ? pa.X : pa.Y, ub = transverseIsY ? pb.X : pb.Y;
                if ((ua > at) == (ub > at)) continue;
                double va = transverseIsY ? pa.Y : pa.X, vb = transverseIsY ? pb.Y : pb.X;
                xs.Add(va + (at - ua) * (vb - va) / (ub - ua));
            }
        xs.Sort();
        (double, double) best = (0, 0);
        double bestD = double.PositiveInfinity;
        for (int k = 0; k + 1 < xs.Count; k += 2)
        {
            double d = near < xs[k] ? xs[k] - near : near > xs[k + 1] ? near - xs[k + 1] : 0;
            if (d < bestD) { bestD = d; best = (xs[k], xs[k + 1]); }
        }
        return best;
    }

    private sealed record BandSummary(IReadOnlyList<PlanarBandLevelCounts> Levels, double SmallestAngleDeg, double LargestRatio);

    /// <summary>PCM-5 R-pcm5-7 — the band's counts per level, its smallest angle and its largest neighbour ratio, read off
    /// the finished mesh.</summary>
    private static BandSummary BandStats(PlanarMesh mesh, PlanarBandLevel?[] band, int[] firstElement)
    {
        var levels = new List<PlanarBandLevelCounts>();
        var basesPerLevel = new int[band.Length];
        double worstRatio = double.NaN;
        foreach (var b in mesh.Bases)
        {
            if (!b.IsEdge) continue;
            basesPerLevel[b.LayerIndex]++;
            double r = Math.Sqrt(mesh.Cells[b.CellA].Area / mesh.Cells[b.CellB].Area);
            if (r < 1) r = 1 / r;
            if (double.IsNaN(worstRatio) || r > worstRatio) worstRatio = r;
        }
        double minAngle = double.NaN;
        foreach (var c in mesh.Cells)
        {
            if (c.Shape is not { } sh) continue;
            var ring = sh.Ring;
            for (int i = 0; i < ring.Count; i++)
            {
                var p = ring[(i + ring.Count - 1) % ring.Count]; var v = ring[i]; var q = ring[(i + 1) % ring.Count];
                double ux = p.X - v.X, uy = p.Y - v.Y, wx = q.X - v.X, wy = q.Y - v.Y;
                double ang = Math.Abs(Math.Atan2(ux * wy - uy * wx, ux * wx + uy * wy)) * 180 / Math.PI;
                if (double.IsNaN(minAngle) || ang < minAngle) minAngle = ang;
            }
        }
        for (int li = 0; li < band.Length; li++)
        {
            if (band[li] is not { } bl || !bl.Any) continue;
            levels.Add(new PlanarBandLevelCounts(li, bl.RotatedRectangles, bl.Trapezoids, bl.Triangles, basesPerLevel[li],
                                                 bl.ArcPairs, bl.CutBacks + bl.FailedRegions)
            {
                TrianglesExamined = bl.TrianglesExamined, ConstraintsExamined = bl.ConstraintsExamined,
                EncroachmentTests = bl.EncroachmentTests, RefinementInsertions = bl.RefinementInsertions,
                LeftProtected = bl.LeftProtected, LeftShort = bl.LeftShort, LeftOutside = bl.LeftOutside,
                DeclinedByFloor = bl.DeclinedByFloor,
                SliversAtProtectedFace = bl.SliversAtProtectedFace, SliversAtInputAngle = bl.SliversAtInputAngle,
                SliversAtFloor = bl.SliversAtFloor, SliversOther = bl.SliversOther,
            });
        }
        _ = firstElement;
        return new BandSummary(levels, minAngle, worstRatio);
    }

    /// <summary>PCM-5 — what the band did, said in the mesh notes.</summary>
    private static IEnumerable<EmFinding> BandNotes(PlanarBandLevel?[]? band, BandSummary? counts, int staircased,
                                                    int cutBacks, int failedRegions, PlanarLengthFormat fmt)
    {
        _ = fmt;
        if (band is null || counts is null || counts.Levels.Count == 0)
        {
            if (failedRegions > 0) { yield return FailedBand(); yield break; }
            yield return staircased > 0
                ? $"Boundary cells = \"Band\": {staircased} polygon(s) are not axis-aligned, but every place the band " +
                  "would have gone is a port's feed window, a via footprint, a stacked region or a film, so they are " +
                  "STAIRCASED there, as under \"Staircase\"."
                : "Boundary cells = \"Band\", but this artwork is entirely axis-aligned, so no band was needed — the mesh " +
                  "is identical to the staircased one.";
            yield break;
        }
        int rects = counts.Levels.Sum(l => l.RotatedRectangles), traps = counts.Levels.Sum(l => l.CurvedRowCells);
        int tris = counts.Levels.Sum(l => l.Triangles), bases = counts.Levels.Sum(l => l.Bases);
        int arcs = counts.Levels.Sum(l => l.ArcPairs);
        yield return $"Boundary cells = \"Band\": the metal near every oblique or curved edge is meshed as drawn — " +
                     $"{rects:N0} rectangle(s) in rows along straight oblique edges, " +
                     (traps > 0 ? $"{traps:N0} curved-row cell(s) on {arcs:N0} circular arc pair(s), " : "") +
                     $"{tris:N0} triangle(s), {bases:N0} unknown(s); the interior stays on the grid. Smallest angle " +
                     $"{counts.SmallestAngleDeg:0.#}°, largest neighbour size ratio {counts.LargestRatio:0.#}.";
        if (arcs > 0)
            yield return $"{arcs:N0} circular arc pair(s) were re-flattened at one angular step, so both edges' chords are " +
                         "parallel and the rows across follow the curve. The step gives the arc the columns a straight line of " +
                         "its length gets, and no chord sags by more than half the first row or 5 % of the width, which bounds how " +
                         "far the outline moves.";
        if (cutBacks > 0)
            yield return $"{cutBacks:N0} band region(s) were cut back to the grid because they would have entered a port's " +
                         "feed window, a via footprint (or the cell around it), a stacked region or a film; the oblique metal " +
                         "there is staircased.";
        if (failedRegions > 0) yield return FailedBand();

        EmFinding FailedBand()
            => EmFinding.Warn($"{failedRegions:N0} band region(s) could not be triangulated, or failed the band's own check, and were left on the grid " +
                              "(staircased): " + string.Join("; ", band!.Where(b => b is not null)
                                  .SelectMany(b => b!.Failures).Distinct().Take(3)) + ".");
    }

    /// <summary>
    /// <b>CAP-1 follow-up — the one sentence for a run past the machine's own memory</b>, said by the mesh
    /// report, the pre-solve check and the panel alike. It is a WARNING: Simulate asks before starting such
    /// a run (Simulate Anyway), and <c>circuitrf em</c> starts it only with <c>--force</c>.
    /// <paramref name="standardBytes"/> is what a de-embedded run's calibration standards add, solved at
    /// the same time as the structure (<see cref="PlanarRunMemory"/>).
    /// </summary>
    /// <param name="cores">CAP-3 — the mesh's own counted cores when the caller has them; null states the
    /// a-priori figure for <paramref name="cellCount"/>.</param>
    /// <param name="aimEstimate">EMB-4 R-emb4-2 — the accelerated solve's own estimate when it is on and the mesh is
    /// judged on the dense ceiling anyway (more than one metal level, or a via); the sentence then says both figures.</param>
    public static string MachineLimitWarning(int n, int cellCount, long standardBytes, long limitBytes,
                                             PlanarMemoryLimitSource source, bool accelerated,
                                             PlanarCoreFootprint? cores = null,
                                             PlanarNearFieldEstimate? aimEstimate = null)
    {
        var fp = cores ?? PlanarCoreFootprint.Estimate(n, cellCount);
        long dut = PlanarSystem.ResidentBytes(n, fp);
        string need = accelerated && aimEstimate is { PeakIsLowerBound: true } low
            ? $"This mesh has {n:N0} unknowns, {low.VerticalUnknowns:N0} of them vertical, and the accelerated solve needs " +
              $"at least {FormatBytes(low.PeakBytes)} at each frequency point; its near field is too large to estimate more " +
              $"closely, and a run like this can need several times that. Judged against {LimitOwner(limitBytes, source)}"
            : accelerated && aimEstimate is { } est && est.PeakBytes > limitBytes
            ? $"This mesh has {n:N0} unknowns, {est.VerticalUnknowns:N0} of them vertical, and the accelerated solve needs " +
              $"about {FormatBytes(est.PeakBytes)} at each frequency point (estimated), past {LimitOwner(limitBytes, source)}"
            : accelerated
            ? $"This mesh has {n:N0} unknowns, past the {CeilingFor(true, limitBytes, fp):N0} " +
              $"the accelerated solve is judged against in {LimitOwner(limitBytes, source)}"
            : standardBytes > 0
            ? $"This mesh has {n:N0} unknowns and, with its calibration standards solved beside it, needs " +
              $"about {FormatBytes(dut + standardBytes)} at each frequency point " +
              $"({FormatBytes(dut)} for the structure, {FormatBytes(standardBytes)} for the standards), past " +
              LimitOwner(limitBytes, source)
            : $"This mesh has {n:N0} unknowns and needs about {FormatBytes(dut)} at each frequency point, " +
              $"past {LimitOwner(limitBytes, source)}";
        if (!accelerated && aimEstimate is not null) need += AcceleratedClause(dut + standardBytes, aimEstimate);
        if (source == PlanarMemoryLimitSource.HostLimit) return need + ".";
        return need + ". Simulate asks before starting it (Simulate Anyway); `circuitrf em` starts it only " +
               "with --force." +
               (source == PlanarMemoryLimitSource.PhysicalMemory
                   ? " Past this machine's memory a run is likely to swap heavily or be stopped by the " +
                     "operating system."
                   : "");
    }


    /// <summary>
    /// PM-2 — the per-cell run limits and the cells that may not merge, then the merge itself. A
    /// cell may sit in a run only along an axis where the localised field is more than
    /// <see cref="PlanarRooftopMerge.SpreadFactor"/>× its own extent, read at its centre. Cut cells,
    /// cells that absorbed a sliver, their neighbours and every port's calibrated end run stay
    /// elemental.
    /// </summary>
    private static PlanarRooftopMerge BuildRooftopMerge(
        PlanarProblem problem, PlanarMesh mesh, List<GradedAttractor> gradedX, List<GradedAttractor> gradedY,
        double hMaxX, double hMaxY, PlanarPitchField? pitch, IReadOnlyList<PlanarPort>? ports,
        double narrowestM = 0)
    {
        var field = new PlanarRooftopMerge.LocalSizeField(problem, gradedX, gradedY, hMaxX, hMaxY,
                                                          pitch?.AtX, pitch?.AtY);
        // PM-3 Part 1 — CORNER ZONES: nothing within one narrowest-conductor width of a polygon
        // vertex merges. Where the artwork turns — a junction, a bend drawn as an arc and flattened to
        // vertices, a jog — the thin fan rows that cross it carry the current itself rather than its
        // transverse part, and a merged ramp over them cannot follow a current that turns cell by cell
        // along a staircase. Measured on the internal test geometry (RESOLVED.md §PM-3): the merges
        // inside the bends and the S-jog turned both output reflections 4–7°; with this zone the merged
        // solve is the elemental one to three decimals, at a 5 % saving instead of 23 %. On the Patch
        // Antenna example it costs 1,769 → 1,850 unknowns and keeps |ΔS11| at 2.6e-5.
        var corners = new List<(double X, double Y)>();
        double cornerR = PlanarRooftopMerge.CornerZoneWidths * narrowestM;
        if (narrowestM > 0)
            foreach (var l in problem.Layers) foreach (var p in l.Polygons)
            { foreach (var v in p.Outer) corners.Add((v.X, v.Y)); foreach (var h in p.HoleRings) foreach (var v in h) corners.Add((v.X, v.Y)); }
        var gx = mesh.GridX; var gy = mesh.GridY;
        int nx = gx.Count - 1, ny = gy.Count - 1, m = mesh.Cells.Count;
        var tx = new double[m]; var ty = new double[m];
        var plain = new bool[m];
        var at = new int[mesh.LayerNames.Count][];
        for (int l = 0; l < at.Length; l++) { at[l] = new int[nx * ny]; Array.Fill(at[l], -1); }
        for (int c = 0; c < m; c++)
        {
            var cell = mesh.Cells[c];
            at[cell.LayerIndex][cell.IY * nx + cell.IX] = c;
            plain[c] = cell.Region is null &&
                       cell.XMin == gx[cell.IX] && cell.XMax == gx[cell.IX + 1] &&
                       cell.YMin == gy[cell.IY] && cell.YMax == gy[cell.IY + 1];
            double hx = field.X(cell.CenterX, cell.CenterY), hy = field.Y(cell.CenterX, cell.CenterY);
            tx[c] = hx > PlanarRooftopMerge.SpreadFactor * cell.Width  ? hx : cell.Width;
            ty[c] = hy > PlanarRooftopMerge.SpreadFactor * cell.Height ? hy : cell.Height;

            // PM-3 Part 1 — ONLY ROOFTOPS TRANSVERSE TO THE CURRENT MERGE. Where the current model
            // states a direction, an x-run (x-rooftops merged along x) is allowed only where the
            // current flows along y, and a y-run only where it flows along x; an oblique current
            // merges nothing. Measured on the internal test geometry: the y-runs in the straight
            // output branches, where y is transverse, moved no entry by 0.001; the same thin rows
            // through the staircased bends, where the y-rooftops carry the current itself, turned the
            // output reflections. On its own this rule took the turn from 6.7° to 1.3°; the corner
            // zones below take the rest — a jog shallower than the field's 15° direction step reads
            // as straight here, and only its vertices give it away. Both act; each covers what the
            // other cannot see (a long oblique line has four vertices and a measured direction).
            if (pitch?.AlongAngle is { } along)
            {
                double a = along(cell.CenterX, cell.CenterY);
                if (!double.IsNaN(a))
                {
                    double cx = Math.Abs(Math.Cos(a)), sy = Math.Abs(Math.Sin(a));
                    if (!(sy >= PlanarRooftopMerge.TransverseCos)) tx[c] = cell.Width;    // x-runs need current along y
                    if (!(cx >= PlanarRooftopMerge.TransverseCos)) ty[c] = cell.Height;   // y-runs need current along x
                }
            }
        }
        var mergeable = new bool[m];
        for (int c = 0; c < m; c++)
        {
            var cell = mesh.Cells[c];
            bool ok = plain[c];
            for (int d = 0; d < 4 && ok; d++)
            {
                int ix = cell.IX + (d == 0 ? -1 : d == 1 ? 1 : 0), iy = cell.IY + (d == 2 ? -1 : d == 3 ? 1 : 0);
                if (ix < 0 || ix >= nx || iy < 0 || iy >= ny) continue;
                int nb = at[cell.LayerIndex][iy * nx + ix];
                if (nb >= 0 && nb != c && !plain[nb]) ok = false;
            }
            mergeable[c] = ok;
        }
        if (corners.Count > 0)
        {
            double r2 = cornerR * cornerR;
            for (int c = 0; c < m; c++)
            {
                var cell = mesh.Cells[c];
                foreach (var (vx, vy) in corners)
                    if ((vx - cell.CenterX) * (vx - cell.CenterX) + (vy - cell.CenterY) * (vy - cell.CenterY) < r2) { mergeable[c] = false; break; }
            }
        }
        double endRun = PlanarCalibrationSettings.Default.EndRunHeights * problem.Slab.HeightM;
        int protectedCells = PlanarRooftopMerge.ProtectPorts(mesh, ports, endRun, mergeable);
        return PlanarRooftopMerge.Build(mesh, tx, ty, mergeable, protectedCells);
    }

    /// <summary>
    /// <b>MIM-13 — the fraction of the drawn metal that lies within one bulk cell of a conductor
    /// edge</b>, clamped to 1. Perimeter × pitch ÷ area, over every conductor layer's outer rings
    /// AND hole rings (a hole's rim is a conductor edge and carries the same 1/√d current).
    ///
    /// <para><b>From the POLYGONS, never from the mesh</b>, so it means the same thing with the edge
    /// mesh on and off — a rim-fraction computed from realised cell sizes would fall the moment the
    /// fan refined the rim, which is the one change it has to be independent of. On a strip of width
    /// <c>w</c> at pitch <c>p</c> it is exactly <c>2p/w</c>, which is the arithmetic that makes 1.0
    /// the right answer for metal meshed two cells across.</para>
    /// </summary>
    /// <param name="bulkPitchM">The bulk cell size — the finest of the two axes, which UNDER-states
    /// the fraction, so a warning raised on it is never raised on artwork that is not really rim.</param>
    internal static double RimFraction(PlanarProblem problem, double bulkPitchM)
    {
        if (!(bulkPitchM > 0) || double.IsInfinity(bulkPitchM)) return 0;

        double perimeter = 0, area = 0;
        foreach (var layer in problem.Layers)
            foreach (var poly in layer.Polygons)
            {
                perimeter += RingLength(poly.Outer);
                foreach (var h in poly.HoleRings) perimeter += RingLength(h);
                area += poly.Area();
            }

        if (!(area > 0)) return 0;
        return Math.Min(1.0, perimeter * bulkPitchM / area);

        static double RingLength(IReadOnlyList<EmPoint> ring)
        {
            double L = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                L += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            }
            return L;
        }
    }

    /// <summary>
    /// <b>MIM-13 item 2 — the budget, before the solve.</b> What the mesh costs, where it went, and
    /// which ceiling it is judged against — the three things a user conflates into "the mesh is bad".
    ///
    /// <para>It is written whatever the verdict, including <see cref="PlanarBudgetVerdict.Ok"/>,
    /// because the value of the number is largely in seeing it BEFORE it is a problem. It states
    /// both ceilings every time and names which governs and why, so nobody has to infer from a
    /// refusal quoting 5,000 that a mesh of 9,316 is hopeless when the other ceiling is 12,000.</para>
    /// </summary>
    private static string BuildBudget(
        int n, int cellCount, Lazy<PlanarCoreFootprint> cores, int viaUnknowns,
        IReadOnlyList<string> layerNames, IReadOnlyList<int> unknownsPerLayer,
        int gxLines, int gyLines, int bulkXLines, int bulkYLines,
        bool accelerated, bool multiLevel, double rimFraction, bool edgeMesh, long? limit = null,
        PlanarMemoryLimitSource limitSource = PlanarMemoryLimitSource.MachineLimit,
        PlanarNearFieldEstimate? aimEstimate = null)
    {
        int ceiling = limit is null ? CeilingFor(accelerated, null, cellCount)
                                    : CeilingFor(accelerated, limit, cores.Value);

        var sb = new System.Text.StringBuilder();
        sb.Append($"Mesh budget: {cellCount:N0} cells, {n:N0} unknowns");

        // PER LEVEL, because on a multi-level part "where did the unknowns go" is usually answered
        // by one level carrying nearly all of them, and that is invisible in the total.
        if (layerNames.Count > 1)
        {
            var parts = new List<string>(layerNames.Count);
            for (int i = 0; i < layerNames.Count && i < unknownsPerLayer.Count; i++)
                parts.Add($"{unknownsPerLayer[i]:N0} on {layerNames[i]}");
            sb.Append(" (").Append(string.Join(", ", parts));
            if (viaUnknowns > 0) sb.Append($", {viaUnknowns:N0} vertical");
            sb.Append(')');
        }
        else if (viaUnknowns > 0)
        {
            sb.Append($" ({viaUnknowns:N0} of them vertical)");
        }

        sb.Append(". ");

        // THE CEILING, BOTH NUMBERS, AND WHICH ONE GOVERNS — every time, not only on a refusal.
        // EMB-4 R-emb4-3 — a ceiling of 0 is not a count to quote: it means this mesh's cores ALONE are past the
        // limit, so no unknown count fits beside them. "Allows 0 unknowns here — ∞× OVER" said neither.
        sb.Append(limit is { } own && ceiling == 0
            ? $"About {FormatBytes(PlanarSystem.ResidentBytes(n, cores.Value))} at each frequency point on the " +
              $"dense path. Judged against {LimitOwner(own, limitSource)}: {CoresAlone(cores.Value.Bytes, own)}"
            : limit is { } own2
            ? $"About {FormatBytes(PlanarSystem.ResidentBytes(n, cores.Value))} at each frequency point on the " +
              $"dense path. Judged against {LimitOwner(own2, limitSource)}, " +
              $"which allows {ceiling:N0} unknowns here"
            : accelerated
            ? $"Judged against the ACCELERATED ceiling, {AcceleratedUnknownCeiling:N0} unknowns " +
              $"(the dense path's is {UnknownCeiling:N0})"
            : $"Judged against the DENSE ceiling, {UnknownCeiling:N0} unknowns (the accelerated " +
              $"solve's is {AcceleratedUnknownCeiling:N0}, reached by turning the accelerated solve on)");
        sb.Append(ceiling == 0 ? " — OVER. "
                : n > ceiling ? $" — {(double)n / ceiling:G3}× OVER. "
                : $" — {(double)n / ceiling:P0} of it. ");
        if (!accelerated && aimEstimate is not null)
        {
            string clause = AcceleratedClause(PlanarSystem.ResidentBytes(n, cores.Value), aimEstimate)[2..];
            sb.Append(char.ToUpperInvariant(clause[0])).Append(clause[1..]).Append(". ");
        }
        // BST-8 — a multi-level mesh on the accelerated ceiling: what the operator it builds holds, border included.
        if (accelerated && multiLevel && aimEstimate is { } est)
            sb.Append($"The accelerated solve needs {(est.PeakIsLowerBound ? "at least" : "about")} " +
                      $"{FormatBytes(est.PeakBytes)} at each frequency point, estimated, " +
                      $"{est.VerticalUnknowns:N0} vertical unknowns in its dense border. ");

        // CAP-1 — past the old fixed ceiling a dense point is minutes, and growing as N³, so the cost
        // is said before the run starts. One figure, labelled as the estimate it is.
        if (!accelerated && n > UnknownCeiling && (n <= ceiling || limit is not null))
            sb.Append($"Factoring takes about {EstimatedFactorTime(n)} per frequency point, estimated. ");

        // BULK AGAINST FAN, in gridlines, which is the unit a tensor product's cost has.
        sb.Append($"Grid {gxLines:N0} × {gyLines:N0} lines");
        if (edgeMesh && (gxLines > bulkXLines || gyLines > bulkYLines))
            sb.Append($", of which {gxLines - bulkXLines:N0} × {gyLines - bulkYLines:N0} are edge-fan " +
                      $"lines — with the edge mesh off the grid is {bulkXLines:N0} × {bulkYLines:N0}, " +
                      $"about {(double)bulkXLines * bulkYLines / ((double)gxLines * gyLines):P0} of " +
                      "the cells");
        else
            sb.Append(edgeMesh ? ", none of them from the edge fan" : " (no edge fan — edge mesh off)");

        sb.Append($". {rimFraction:P0} of the artwork is within one cell of a conductor edge.");
        return sb.ToString();
    }

    /// <summary>
    /// R-msh-7's wording, in one place: <b>the predicted N, the ceiling, and WHAT TO CHANGE</b>. A
    /// refusal that names only the first two leaves the user with nothing to do about it.
    ///
    /// <para><b>It named the wrong things to change, and a real user turned one of them (owner report,
    /// 2026-08-14).</b> The old text said "Lower Cells per wavelength, turn the edge mesh off, or
    /// analyse a smaller region" unconditionally. On the reported geometry — a 6.9 → 100 Ω
    /// Klopfenstein taper, 13.1 mm of metal at one end and 299 µm at the other — <b>Cells per
    /// wavelength does not move the unknown count by one</b>, and neither does Mesh frequency:
    /// <see cref="s.MinCellsAcrossConductor"/> sets the pitch from the NARROWEST run
    /// (74.6 µm) and the λ_g cap sits 42× coarser at 3.13 mm, so it never binds. Measured:
    /// 7,749 unknowns at 5, 10 and 20 cells/λ alike; 5,772 with the edge mesh off; still refused. The
    /// user halved the knob the message named, saw the identical number, and stopped.
    ///
    /// <para>So the refusal now asks which quantity is actually binding and names only remedies that
    /// act on THAT one — and, when the wavelength cap is not binding, says so outright rather than
    /// leaving the user to discover it by experiment. The megabytes moved to the end and lost the
    /// lead, because quoting them first reads as a memory limit and invites "does my machine need
    /// more RAM". (Since 2026-10-29 the ceiling is a default a memory limit replaces, and the machine's
    /// memory is asked about at Simulate, so the closing sentence now names that as the last remedy.)</para>
    ///
    /// <para><b>brief-em-aim-ceiling.md, 2026-08-14 — the accelerated solve moved from an inert remedy
    /// to a real one, and the wording has to tell the three resulting cases apart.</b> When this mesh
    /// would fit under <see cref="AcceleratedUnknownCeiling"/> but was checked against the dense one
    /// (<paramref name="acceleratedWouldFit"/>), turning the accelerator on is named FIRST — it is the
    /// only remedy here that changes nothing about the drawn geometry or the mesh settings. When the
    /// accelerator is already what was asked for and this mesh is STILL past its own, higher, ceiling
    /// (<paramref name="accelerated"/>), the old "does not move this ceiling" sentence is false on its
    /// face — it moved, and the mesh is past the new one too — so it is replaced with that ceiling's
    /// own number instead of the dense path's.</para>
    /// </summary>
    /// <param name="coarsestPitch">
    /// <b>The coarsest bulk pitch the transmission-line mesh's FIELD asks for, or 0 when no field
    /// built this mesh</b> — and it is here because the refusal was stale exactly when it was on
    /// (ANT-2 §7). The text below tells a user, in capitals, that lowering Cells per wavelength or
    /// Mesh frequency will not reduce the count; on the measured patch board it said that while the
    /// field it had just built spanned 78 µm to 3.485 mm, and lowering cells/λ was what took the same
    /// board from 23,416 unknowns to 1,909. The sentence is correct for the per-axis rule and wrong
    /// for the field — a field's finest pitch is LOCAL to the narrowest neck, and λ still sets the
    /// pitch along the current everywhere — so it must branch on which rule actually produced this
    /// mesh rather than on the settings.
    /// </param>
    private static string BuildRefusal(
        int n, int cellCount, PlanarCoreFootprint cores, PlanarMeshSettings s,
        double narrowX, double narrowY, double hx, double hy, double hWave,
        double extentX, double extentY, int cellsAcrossRealised,
        bool accelerated, bool acceleratedWouldFit, bool multiLevel,
        PlanarLengthFormat fmt, double coarsestPitch = 0, long? limit = null,
        PlanarMemoryLimitSource limitSource = PlanarMemoryLimitSource.MachineLimit,
        bool remediesOnly = false, int? localGridUnknowns = null)
    {
        double pitch     = Math.Min(hx, hy);
        double narrowest = Math.Min(narrowX, narrowY);
        int    ceiling   = CeilingFor(accelerated, limit, cores);
        bool   field     = coarsestPitch > 0;

        // WHICH quantity set the cell size. This is the whole difference between a refusal a user can
        // act on and one they can only argue with: hx/hy are Math.Min(hWave, narrow/MinCells), so the
        // wavelength cap is binding exactly when it is the smaller of the two on at least one axis.
        // With a FIELD, hx/hy are its finest values and the question has a third answer — both bind,
        // in their own directions — so `waveBinds` is asked only of the per-axis rule.
        bool waveBinds = !field
                      && (hWave <= narrowX / s.MinCellsAcrossConductor
                       || hWave <= narrowY / s.MinCellsAcrossConductor);

        var why = field && s.CurrentModel == PlanarCurrentModel.Sheet
            ? $" The sheet mesh is on, so λ_g/{s.CellsPerWavelength} = {fmt(hWave)} sets the pitch in " +
              $"BOTH axes and {s.MinCellsAcrossConductor} cells across the metal binds only where the " +
              $"metal is narrower than that — {fmt(narrowest)} at its narrowest here. The pitch field " +
              $"that came out spans {fmt(pitch)} to {fmt(coarsestPitch)} over {fmt(extentX)} × " +
              $"{fmt(extentY)} of artwork — the finest value is local to the narrowest metal, not the " +
              "pitch of the whole grid, and both controls move this count."
            : field
            ? $" The transmission-line mesh is on, so the two controls act in DIFFERENT directions " +
              $"and both of them move this count: λ_g/{s.CellsPerWavelength} = {fmt(hWave)} along the " +
              $"current, and {s.MinCellsAcrossConductor} cells across metal {fmt(narrowest)} wide at " +
              $"its narrowest. The pitch field that came out spans {fmt(pitch)} to " +
              $"{fmt(coarsestPitch)} over {fmt(extentX)} × {fmt(extentY)} of artwork — the finest " +
              "value is local to the narrowest metal, not the pitch of the whole grid."
            : waveBinds
            ? $" The cell size is set by wavelength here — λ_g/{s.CellsPerWavelength} = {fmt(hWave)} " +
              $"across {fmt(extentX)} × {fmt(extentY)} of artwork."
            : $" The cell size is set by the NARROWEST metal, not by wavelength: the narrowest " +
              $"conductor run is {fmt(narrowest)}, and meshing it " +
              $"{s.MinCellsAcrossConductor} cells across forces a {fmt(pitch)} " +
              $"pitch over all {fmt(extentX)} × {fmt(extentY)} of the artwork — the grid is one " +
              $"tensor product over the whole layout, so the narrow end is paid for everywhere. The " +
              $"λ_g/{s.CellsPerWavelength} cap is {fmt(hWave)}, {hWave / pitch:G3}× coarser, so " +
              "LOWERING CELLS PER WAVELENGTH OR MESH FREQUENCY WILL NOT REDUCE THIS COUNT." +
              // ── M3/EFAN — NAME THE SETTING THE SENTENCE ABOVE HAS JUST DESCRIBED ──────────────
              //
              // "meshing it 4 cells across" reads as a property of the mesher. It is a NUMBER THE
              // USER TYPED, it is the largest lever on a part like this, and the refusal never said
              // so — which is the shape memory `em-refusal-must-name-a-binding-remedy` is about: a
              // remedy list that omits the binding constraint sends the user round the inert ones.
              // The second half is the other thing only the mesher knows: the graded edge fan puts
              // MORE cells across that metal than were asked for, so the number the user typed is
              // not the number they got. Both are already computed — the realised count is the
              // mesh's own R-msh-4 metric — so this costs no second mesh and no estimate.
              $" That {s.MinCellsAcrossConductor} is a SETTING — Cells across a conductor — and it " +
              "is the largest lever on this part: the pitch above is the narrowest metal divided by " +
              "it, so every step down coarsens the whole grid." +
              (cellsAcrossRealised > s.MinCellsAcrossConductor && s.EdgeMesh && s.EdgeCells > 0
                  ? $" (The mesh actually puts {cellsAcrossRealised} cells across that metal rather " +
                    $"than {s.MinCellsAcrossConductor}: the graded edge fan is the rest, which is " +
                    "what turning the edge mesh off removes.)"
                  : "") +
              (s.CurrentModel != PlanarCurrentModel.None
                  ? $" (The {ModelName(s.CurrentModel)} is on but DECLINED on this artwork — see the " +
                    "notes beside this message for why — so the per-axis rule is what meshed it.)"
                  : " Telling the mesher what this metal IS makes the two controls act separately, and " +
                    "then Cells per wavelength does reduce it: the transmission-line mesh for a line, " +
                    "which puts λ along the current and the width across it; the sheet mesh for a " +
                    "radiator, which puts λ in both axes and resolves the width only where the metal " +
                    "is actually narrow.");

        // Short imperatives only. An action carrying its own explanatory clause reads as part of the
        // NEXT action once the list is joined ("…its narrowest, turn the edge mesh off or analyse a
        // smaller region"), so the explanation goes in its own sentence after the list.
        var acts = new List<string>();
        // FIRST, when it is real: the one remedy that touches neither the drawn geometry nor the mesh
        // settings — see the class-level note on AcceleratedUnknownCeiling for the measurement.
        if (acceleratedWouldFit)
            acts.Add("turn on the accelerated solve (Solver options)");
        // PMS-7 — present only when the local grid is off and was measured to mesh this artwork at fewer unknowns.
        if (localGridUnknowns is not null)
            acts.Add("turn on Local grid (Surface mesh)");
        if (waveBinds || field)
        {
            acts.Add("lower Cells per wavelength");
            acts.Add("size the mesh at a lower Mesh frequency");
        }
        if (!waveBinds)
        {
            // FIRST of this branch's remedies, because it is the one that acts on the binding
            // quantity directly and the only one that is a number the user already typed.
            if (s.MinCellsAcrossConductor > 1) acts.Add("lower Cells across a conductor");
            acts.Add("narrow the range of widths in the analysed region");
            acts.Add("coarsen the Detail floor — a SMALLER divisor — if the narrowest metal here " +
                     "is import detail rather than a conductor");
        }
        if (s.EdgeMesh && s.EdgeCells > 0)
            acts.Add("turn the edge mesh off");
        acts.Add("analyse a smaller region");

        string how = (localGridUnknowns is { } ln
                         ? $" The local grid meshes this artwork at {ln:N0} unknowns, {(double)n / ln:G3}× fewer: " +
                           "it keeps each gridline near the feature that asked for it rather than across the whole layout."
                         : "") +
                     (waveBinds || field
            ? ""
            : " Splitting the structure at a uniform-width plane, analysing the pieces separately and " +
              "cascading them is the usual way through a part whose widest metal is many times its " +
              "narrowest.");

        // ── THE TWO CEILINGS, BOTH NAMED, AND THE PATH EACH GOVERNS (MIM-13 item 1) ─────────────
        //
        // Every branch below states 5,000 AND 12,000 and says which path each belongs to. It used to
        // state only the one that refused, which leaves a reader with 30,000 and one number to judge
        // it by and no way to tell 2.5× over from 6× over.
        //
        // TWO CLAUSES WERE FALSE AND ARE GONE.
        //
        // (a) "…needs matrix compression, which is not built." That was true when it was written and
        //     has not been since M5. AIM is matrix compression, it is built, it is a checkbox, and on
        //     the ACCELERATED branch it was being said about a run that had it turned ON. A user who
        //     reads it concludes the tool cannot do this at all.
        //
        // (b) "…the accelerated solve would not help either — this mesh is past its 12,000-unknown
        //     ceiling too." Reached in TWO cases and true in only one of them. `acceleratedWouldFit`
        //     is false both when N really is past 12,000 and when the mesh is MULTI-LEVEL — where
        //     `UsesAcceleratedCeiling` withheld the wider ceiling (until BST-8) by an open owner decision rather
        //     than because the accelerator cannot run it (P12 built `PlanarBorderedAimOperator` for
        //     exactly that mesh). Measured on the shipped three-turn spiral with the edge mesh on:
        //     N = 9,316, two levels, one via — the refusal told the user their mesh was past a
        //     ceiling that is 12,000, about a mesh of 9,316. `multiLevel` splits the two apart and
        //     each gets the sentence that is true of it.
        string ceilingPair =
            $"There are two default ceilings: the DENSE path's, {UnknownCeiling:N0} unknowns, and the " +
            $"ACCELERATED solve's, {AcceleratedUnknownCeiling:N0}.";

        // 2026-10-29 — the ceilings became DEFAULTS. A setup can state its own limit, and the run
        // checks the estimate against the machine's memory before it starts; every branch below
        // ends by saying so, because "a fixed property of this kernel, not of your machine" — which
        // these sentences used to end on — stopped being true.
        string need = FormatBytes(PlanarSystem.ResidentBytes(n, cores));
        // Reached only with no memory limit at all — a caller that stated none, or a machine whose memory
        // could not be read — since past a limit the mesh is a warning rather than this refusal.
        string raise =
            $" Or, if this machine can give the run {need}, set the memory limit in Settings ▸ Solvers " +
            "to at least that: Simulate then sizes the run on it and asks before starting one past it.";

        string costNote = accelerated
            ? // The dense byte count is meaningless here — this mesh will never see a dense matrix —
              // and the accelerator's own working set has no closed form (it depends on geometry), so
              // this states the measured ballpark rather than a number nothing computed for this run.
              $"({ceilingPair} This run is already on the accelerated one — {AcceleratedUnknownCeiling:N0} " +
              "unknowns, measured healthy on a wide-to-narrow taper's own growth pattern and, " +
              "separately, on a conformally cut mesh. A mesh refined mainly by RESOLUTION rather than " +
              "by extent can fail to converge before reaching this ceiling — GMRES throws rather than " +
              "returning a wrong answer when that happens, so it is reported at solve time, not here." +
              raise + ")"
            : acceleratedWouldFit
              ? // The remedy above already says what to do; this says WHY it works, in the same terms
                // the dense-only sentence used, so a user comparing the two ceilings sees real numbers.
                $"({ceilingPair} {n:N0} unknowns is " +
                $"{PlanarSystem.ResidentPhrase(n, cores)}. The accelerated solve's ceiling is higher " +
                "because its working set is a near-field sparse correction plus a uniform auxiliary " +
                "grid rather than the full N×N matrix, and this mesh fits under it — which is why " +
                "turning it on is the first remedy above rather than a change to this mesh." + raise + ")"
                : $"({ceilingPair} This mesh is past BOTH, so the accelerated solve would not lift " +
                  $"this refusal either — it is {(double)n / AcceleratedUnknownCeiling:G3}× over the " +
                  $"accelerated ceiling as well; {n:N0} unknowns is " +
                  $"{PlanarSystem.ResidentPhrase(n, cores)}." + raise + ")";

        // Past a memory limit the caller has already said what the mesh needs and that Simulate asks; what it
        // adds is the diagnosis — which quantity binds and what acts on the count.
        if (remediesOnly)
            return why.TrimStart() + " What acts on the count here: " + JoinOr(acts) + "." + how;

        return $"This geometry needs {n:N0} unknowns, past the {ceiling:N0}-unknown " +
               "ceiling this kernel is built for." + why +
               " What acts on the count here: " + JoinOr(acts) + "." + how + " " + costNote;
    }

    /// <summary>
    /// <b>PMS-7 — the unknown count this artwork meshes at on the local grid</b>, for the remedy above; null when that
    /// mesh cannot be built. Meshed with no memory limit, so it counts no cores and recurses no further.
    /// </summary>
    private static int? LocalGridUnknowns(
        PlanarProblem problem, PlanarMeshSettings? settings, PlanarEdgeReference edgeReference, RunControl? control,
        PlanarRimGrading rimGrading, double sliverAreaFraction, bool accelerated, PlanarLengthFormat? lengthFormat,
        IReadOnlyList<PlanarPort>? ports, double edgeRefinementCap, IReadOnlyList<PlanarFeedLead>? leads, bool aimOn)
    {
        var local = (settings ?? PlanarMeshSettings.Default) with { LocalGrid = true, MemoryLimitBytes = null };
        try
        {
            control?.SetStageLabel("measuring the local grid");
            return Mesh(problem, local, edgeReference, control, rimGrading, sliverAreaFraction, diagnostics: null,
                        accelerated: accelerated, lengthFormat: lengthFormat, ports: ports,
                        edgeRefinementCap: edgeRefinementCap, leads: leads, aimOn: aimOn).UnknownCount;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// <b>M4/R-pcal7-2 — when a lead this run GREW is part of why the count is over the ceiling, the
    /// refusal has to say so.</b>
    ///
    /// <para>Every remedy in <see cref="BuildRefusal"/> is a setting or a piece of the user's own
    /// artwork. A lead is neither: it is metal the solver added, it does not appear in the layout,
    /// and a user measuring their part against the refusal's own numbers would be measuring the
    /// wrong structure. It is appended rather than woven in because the refusal's remedies are
    /// unchanged by it — a lead cannot be shortened without giving up the calibration it exists to
    /// make valid, which is the trade this whole area refuses to make silently.</para>
    /// </summary>
    private static string GrownLeadClause(IReadOnlyList<PlanarFeedLead>? leads, PlanarLengthFormat fmt)
    {
        if (leads is null || leads.Count == 0) return "";

        var parts = leads.Where(l => l.LengthM > 0)
                         .Select(l => $"port {l.PortNumber} {fmt(l.LengthM)}")
                         .ToList();
        if (parts.Count == 0) return "";

        return $" Part of this mesh is NOT your artwork: {string.Join(", ", parts)} of uniform feed " +
               "was added by the solver before meshing, because the calibration standard is an " +
               "isolated line of the port's own width and your feed either changes width or has " +
               "other metal beside it inside the run the standard replaces. The lead is peeled off " +
               "the answer again, so it does not move your reference planes — but it is meshed, and " +
               "on a tensor grid its gridlines are paid for across the whole layout. Shortening it " +
               "is not offered as a remedy: it is the length that makes the de-embedding valid, and " +
               "trading that for mesh size silently is exactly what produces a published open " +
               "circuit. Move the metal beside the port, or draw the feed at one width, and no lead " +
               "is needed at all.";
    }


    /// <summary>What to CALL a current model in a sentence a user reads. One place, because the mesher
    /// names it in a refusal and in two notes, and three spellings of one control is how a user ends
    /// up believing there are three. <b>The PANEL has its own labels</b>
    /// (<c>PlanarCurrentModelNameConverter</c>) and deliberately so: a combo item names the STRUCTURE
    /// ("Radiating sheet") while a sentence about the mesh names what is meshing it.</summary>
    internal static string ModelName(PlanarCurrentModel m) => m switch
    {
        PlanarCurrentModel.TransmissionLine => "transmission-line mesh",
        PlanarCurrentModel.Sheet            => "sheet mesh",
        _                                   => "per-axis rule",
    };

    /// <summary>"a, b or c" — a remedy list reads as prose, and a bare comma list reads as a checklist
    /// the user has to do all of.</summary>
    private static string JoinOr(IReadOnlyList<string> parts)
        => parts.Count switch
        {
            0 => "",
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " or " + parts[^1],
        };

    private static double MatrixMegabytes(int n) => (double)n * n * 16.0 / (1024.0 * 1024.0);

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // CONFORMAL (CUT) BOUNDARY CELLS — brief-conformal-boundary-cells.md, M1
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>R-cut-3's sliver threshold, as a fraction of the grid rectangle's area.</b>
    ///
    /// <para>A cut that leaves a vanishing fraction of a cell is the classic cut-cell failure: the
    /// basis normalisation is 1/Area, so a sliver puts an enormous row in the matrix and destroys the
    /// conditioning — <i>silently</i>, because the matrix is still symmetric and still factors. Below
    /// this fraction the sliver is absorbed into the neighbour it shares its largest face with, giving
    /// one cell whose region has two pieces rather than two cells one of which is degenerate.</para>
    ///
    /// <para><b>The value is CONSERVATIVE, and that is a narrower claim than an optimum.</b>
    /// <c>ConformalSliverTests</c> sweeps it and reports the matrix condition number and the answer
    /// either side; see this directory's <c>CLAUDE.md</c> for the table. What the sweep establishes
    /// is that 0.05 sits on a wide plateau (0.02 … 0.10 produce the identical mesh on the disc) and
    /// comfortably above the thinnest cut cell the mesher was observed to produce — <b>4.4e-4 of a
    /// grid rectangle, at cells/λ = 250</b>, a 1/Area factor of ~2,270. It is NOT claimed to be the
    /// point where conditioning turns over; nothing here located such a point.</para>
    /// </summary>
    public const double DefaultSliverAreaFraction = 0.05;

    /// <summary>What the conformal pass did, carried out of the per-layer loop so the notes and the
    /// report say it once. Mutable and single-threaded on purpose — the cell scan is sequential.</summary>
    internal sealed class ConformalCounts
    {
        public int Cut;
        public int Merged;
        public int UnmergedSlivers;
        public int FallbackMultiPolygon;
        public int FallbackHole;

        /// <summary>M1's own meaning: the clipped region is flow-simple in NEITHER direction, so no
        /// basis through it can be described by strips and the cell is staircased. This is what the
        /// old <c>FallbackNonConvex</c> became, and it is a strictly smaller set.</summary>
        public int FallbackNotFlowSimple;

        /// <summary>EM-TFR — a cut cell whose metal straddled a film boundary.</summary>
        public int FallbackFilmBoundary;

        /// <summary>R-cvx-2's SECOND count, and a different event: the cell is CUT and kept, but one
        /// of its two directions is refused a basis. A user reading the notes needs the two apart.</summary>
        public int OneDirectionOnly;

        public int RefusedFaces;
        public int RefusedFacesNotFlowSimple;
        public int Fallback => FallbackMultiPolygon + FallbackHole + FallbackNotFlowSimple + FallbackFilmBoundary;
    }

    /// <summary>
    /// One conductor level's cells, following the METAL rather than the grid.
    ///
    /// <para>Three passes, and the middle one is the reason it cannot be a single scan: cells are
    /// CLASSIFIED, then slivers are ABSORBED into neighbours (R-cut-3), then the survivors are EMITTED
    /// in (IY, IX) order — R-msh-2's contract, which an in-place merge would break by removing a cell
    /// that had already been numbered.</para>
    /// </summary>
    private static void BuildConformalCells(
        PlanarProblem problem, PlanarConductorLayer layer, int li,
        double[] gx, double[] gy, int nx, int ny, double sliverFraction,
        List<PlanarCell> cells, int[] cellAt, ConformalCounts counts, RunControl? control,
        ConformalDiagnostics? diagnostics = null)
    {
        const byte Absent = 0, Whole = 1, Cut = 2;

        var kind    = new byte[nx * ny];
        var regions = new PlanarCellRegion?[nx * ny];

        var polys  = layer.Polygons;
        var bounds = new (double X0, double Y0, double X1, double Y1)[polys.Count];
        for (int p = 0; p < polys.Count; p++) bounds[p] = polys[p].Bounds();

        // ── Pass 1: classify every grid position ──────────────────────────────────────────────
        for (int iy = 0; iy < ny; iy++)
        {
            control?.TickStage();
            double ry0 = gy[iy], ry1 = gy[iy + 1];

            for (int ix = 0; ix < nx; ix++)
            {
                double rx0 = gx[ix], rx1 = gx[ix + 1];
                double xc = 0.5 * (rx0 + rx1), yc = 0.5 * (ry0 + ry1);
                double rectArea = (rx1 - rx0) * (ry1 - ry0);
                double tol      = 1e-9 * Math.Min(rx1 - rx0, ry1 - ry0);

                int touching = 0, touchIndex = -1;
                bool holeTouched = false, coveredWhole = false;

                for (int p = 0; p < polys.Count; p++)
                {
                    var (bx0, by0, bx1, by1) = bounds[p];
                    if (bx1 < rx0 || bx0 > rx1 || by1 < ry0 || by0 > ry1) continue;

                    bool touches = RingTouchesRect(polys[p].Outer, rx0, ry0, rx1, ry1);
                    bool hole    = false;
                    foreach (var h in polys[p].HoleRings)
                        if (RingTouchesRect(h, rx0, ry0, rx1, ry1)) { hole = true; break; }

                    if (touches || hole)
                    {
                        touching++;
                        touchIndex  = p;
                        holeTouched |= hole;
                    }
                    else if (polys[p].Contains(xc, yc))
                    {
                        // No boundary of this polygon meets the rectangle and its centre is inside, so
                        // the WHOLE rectangle is inside it — whatever else touches, the union covers
                        // the cell and there is nothing to cut.
                        coveredWhole = true;
                        break;
                    }
                }

                int q = iy * nx + ix;

                if (coveredWhole) { kind[q] = Whole; continue; }
                if (touching == 0) { kind[q] = Absent; continue; }

                // ── The three configurations §2 requires be a refinement instruction rather than a
                //    silently-wrong cell. All fall back to L8b's own staircase decision for this cell
                //    alone, and all are counted so a user can refine and watch the count reach zero.
                if (touching > 1 || holeTouched)
                {
                    if (touching > 1) counts.FallbackMultiPolygon++;
                    else              counts.FallbackHole++;
                    kind[q] = InMetal(polys, xc, yc) ? Whole : Absent;
                    continue;
                }

                var clipped = PlanarCellRegion.Simplify(
                    PlanarCellRegion.ClipToRect(polys[touchIndex].Outer, rx0, ry0, rx1, ry1), tol);
                if (clipped.Count < 3) { kind[q] = Absent; continue; }

                var region = PlanarCellRegion.FromPiece(clipped);
                double area = Math.Abs(region.Area);

                // Round-off either way is the UNCUT answer, and taking it keeps the interior of the
                // mesh bit-identical to the staircase's — an edge that runs exactly along a gridline
                // (every Manhattan edge does) clips to the whole rectangle.
                if (area <= 1e-12 * rectArea) { kind[q] = Absent; continue; }
                if (area >= (1.0 - 1e-12) * rectArea) { kind[q] = Whole; continue; }

                // ── M1 — THE PREDICATE IS FLOW-SIMPLICITY, NOT CONVEXITY ──────────────────────
                //
                // brief-convex-decomposition.md §1: what the strip construction in RooftopSupport
                // needs is that the region meet EVERY transverse line in ONE interval, because Build
                // spans one trapezoid from the crossing set's outer hull — a region that meets the
                // line twice therefore carries source over a gap where there is no metal. Convexity
                // implies that in both directions and is much stronger; a merged L-shaped cell has
                // never been convex and has always worked, which is the standing counter-example.
                //
                // It is asked PER DIRECTION and the refusal moves with it: a cell simple in x only
                // is CUT and contributes an x basis, and FaceCarriesABasis declines its y one. Only a
                // cell simple in NEITHER direction is staircased, and M0 measured zero of those over
                // three shipping PCells × two starters × three densities.
                // EM-TFR — one cell takes one sheet class, so a cut cell whose metal straddles a film
                // boundary cannot be kept as cut: it falls back to the staircase like the other three
                // configurations, and is counted with them.
                if (layer.Films.Count > 0 && StraddlesFilmBoundary(problem, li, region, clipped))
                {
                    counts.FallbackFilmBoundary++;
                    kind[q] = InMetal(polys, xc, yc) ? Whole : Absent;
                    continue;
                }

                bool xSimple = RooftopSupport.IsFlowSimple(region, alongX: true,  tol);
                bool ySimple = RooftopSupport.IsFlowSimple(region, alongX: false, tol);

                if (!xSimple && !ySimple)
                {
                    counts.FallbackNotFlowSimple++;
                    diagnostics?.Fallbacks.Add(Classify(li, ix, iy, "flow-simple in neither direction",
                                                        region, clipped, area / rectArea, tol));
                    kind[q] = InMetal(polys, xc, yc) ? Whole : Absent;
                    continue;
                }

                if (!xSimple || !ySimple)
                {
                    counts.OneDirectionOnly++;
                    diagnostics?.OneDirectionOnly.Add(Classify(li, ix, iy, "one direction only",
                                                               region, clipped, area / rectArea, tol));
                }

                // M0's table, kept live: which of the admitted cells the OLD convexity predicate would
                // have turned away. Computed only when the instrument is attached.
                if (diagnostics is not null && !PlanarCellRegion.IsConvex(clipped, 1e-9 * rectArea))
                    diagnostics.AdmittedNonConvex.Add(Classify(li, ix, iy, "non-convex, admitted",
                                                               region, clipped, area / rectArea, tol));

                kind[q]    = Cut;
                regions[q] = region;
            }
        }

        // ── Pass 2: R-cut-3 — absorb slivers ──────────────────────────────────────────────────
        //
        // A sliver merges only into a NON-sliver neighbour, which is what keeps a chain of slivers
        // from collapsing into one enormous cell: at most one absorption per surviving cell per side,
        // and a sliver with no ordinary neighbour is left alone and REPORTED rather than dropped.
        var absorbedInto = new int[nx * ny];
        Array.Fill(absorbedInto, -1);

        for (int iy = 0; iy < ny; iy++)
            for (int ix = 0; ix < nx; ix++)
            {
                int q = iy * nx + ix;
                if (kind[q] != Cut) continue;
                double rectArea = (gx[ix + 1] - gx[ix]) * (gy[iy + 1] - gy[iy]);
                if (regions[q]!.Area >= sliverFraction * rectArea) continue;

                double tol = 1e-9 * Math.Min(gx[ix + 1] - gx[ix], gy[iy + 1] - gy[iy]);
                int best = -1; double bestFace = 0;
                Consider(ix - 1, iy, true,  gx[ix]);
                Consider(ix + 1, iy, true,  gx[ix + 1]);
                Consider(ix, iy - 1, false, gy[iy]);
                Consider(ix, iy + 1, false, gy[iy + 1]);

                if (best < 0) { counts.UnmergedSlivers++; continue; }
                absorbedInto[q] = best;
                counts.Merged++;

                void Consider(int jx, int jy, bool vertical, double line)
                {
                    if (jx < 0 || jy < 0 || jx >= nx || jy >= ny) return;
                    int t = jy * nx + jx;
                    if (kind[t] == Absent) return;
                    // EM-TFR — a sliver never joins a cell of another sheet class: one cell takes one Z_s.
                    if (layer.Films.Count > 0 && FilmOfPosition(jx, jy, t) != FilmOfPosition(ix, iy, q)) return;
                    // Only into an ORDINARY cell: a sliver absorbing a sliver is a chain.
                    if (kind[t] == Cut)
                    {
                        double ta = (gx[jx + 1] - gx[jx]) * (gy[jy + 1] - gy[jy]);
                        if (regions[t]!.Area < sliverFraction * ta) return;
                    }
                    double face = FaceLength(regions[q]!, vertical, line, tol);
                    if (face > bestFace) { bestFace = face; best = t; }
                }
            }

        // The film of one grid position: a whole rectangle's at its centre, a cut cell's at its metal's centroid.
        int FilmOfPosition(int jx, int jy, int t)
            => regions[t] is { } r
                ? FilmAt(problem, li, r.CentroidX, r.CentroidY)
                : FilmAt(problem, li, 0.5 * (gx[jx] + gx[jx + 1]), 0.5 * (gy[jy] + gy[jy + 1]));

        // ── Pass 3: emit, in (IY, IX) order ───────────────────────────────────────────────────
        for (int iy = 0; iy < ny; iy++)
            for (int ix = 0; ix < nx; ix++)
            {
                int q = iy * nx + ix;
                if (kind[q] == Absent || absorbedInto[q] >= 0) continue;

                double x0 = gx[ix], y0 = gy[iy], x1 = gx[ix + 1], y1 = gy[iy + 1];
                var region = kind[q] == Cut ? regions[q] : null;

                // The four neighbours are the only positions that could have chosen this cell.
                for (int side = 0; side < 4; side++)
                {
                    int tx = ix + (side == 0 ? -1 : side == 1 ? 1 : 0);
                    int ty = iy + (side == 2 ? -1 : side == 3 ? 1 : 0);
                    if (tx < 0 || ty < 0 || tx >= nx || ty >= ny) continue;
                    int t = ty * nx + tx;
                    if (absorbedInto[t] != q) continue;

                    region = (region ?? PlanarCellRegion.WholeRectangle(x0, y0, x1, y1))
                             .Absorb(regions[t], gx[tx], gy[ty], gx[tx + 1], gy[ty + 1]);
                    x0 = Math.Min(x0, gx[tx]); y0 = Math.Min(y0, gy[ty]);
                    x1 = Math.Max(x1, gx[tx + 1]); y1 = Math.Max(y1, gy[ty + 1]);
                    cellAt[t] = cells.Count;
                }

                if (region is not null) counts.Cut++;

                cellAt[q] = cells.Count;
                cells.Add(new PlanarCell(li, ix, iy, x0, y0, x1, y1, region)
                {
                    Film = FilmOfPosition(ix, iy, q),
                });
            }
    }

    /// <summary>EM-TFR — every film of the problem, in the order a cell's <see cref="PlanarCell.Film"/> counts them.</summary>
    private static IReadOnlyList<PlanarMeshFilm> MeshFilms(PlanarProblem problem)
    {
        List<PlanarMeshFilm>? films = null;
        for (int li = 0; li < problem.Layers.Count; li++)
            foreach (var f in problem.Layers[li].Films)
                (films ??= []).Add(new PlanarMeshFilm(li, f.Name, f.SheetResistanceOhmPerSq) { Polygons = f.Polygons });
        return films is null ? [] : films;
    }

    /// <summary>BST-4 — the area centroid of a simple polygon.</summary>
    private static (double X, double Y) PolygonCentroid(IReadOnlyList<EmPoint> ring)
    {
        double a = 0, cx = 0, cy = 0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            double c = ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
            a += c; cx += (ring[j].X + ring[i].X) * c; cy += (ring[j].Y + ring[i].Y) * c;
        }
        return a == 0 ? (ring.Average(p => p.X), ring.Average(p => p.Y)) : (cx / (3 * a), cy / (3 * a));
    }

    /// <summary>EM-TFR — which film covers a point of one level, as an index into <see cref="MeshFilms"/>, or −1.
    /// The extractor has clipped the metal away, so being in a film's polygon IS being film.</summary>
    private static int FilmAt(PlanarProblem problem, int li, double x, double y)
    {
        if (problem.Layers[li].Films.Count == 0) return -1;
        int first = 0;
        for (int l = 0; l < li; l++) first += problem.Layers[l].Films.Count;
        var films = problem.Layers[li].Films;
        for (int f = 0; f < films.Count; f++)
            foreach (var p in films[f].Polygons)
                if (p.Contains(x, y)) return first + f;
        return -1;
    }

    /// <summary>EM-TFR — true when a cut region is part film and part not, judged at points just inside each of
    /// its vertices against its centroid.</summary>
    private static bool StraddlesFilmBoundary(PlanarProblem problem, int li, PlanarCellRegion region,
                                              IReadOnlyList<EmPoint> ring)
    {
        double cx = region.CentroidX, cy = region.CentroidY;
        int at = FilmAt(problem, li, cx, cy);
        foreach (var v in ring)
            if (FilmAt(problem, li, v.X + 0.1 * (cx - v.X), v.Y + 0.1 * (cy - v.Y)) != at) return true;
        return false;
    }

    /// <summary>
    /// <b>R-cut-4, decided in the MESHER because that is where the basis set is built.</b>
    ///
    /// <para>Three ways a grid adjacency fails to be a rooftop once cells follow the metal, and all
    /// three are silent if they are not asked here: the shared edge can be entirely outside the metal
    /// (adjacent on the grid, not connected on the conductor); it can be a sliver, which is R-cut-3's
    /// problem in the other axis; and a half can fail to be SWEPT by the face, in which case the unit
    /// current leaks out through the rim instead of crossing the edge — see
    /// <see cref="RooftopSupport"/>'s header. A whole-rectangle pair passes all three by construction,
    /// which is why the staircase path does not pay for this at all.</para>
    /// </summary>
    private static bool FaceCarriesABasis(PlanarCell a, PlanarCell b, PlanarBasisDirection dir,
                                          double sharedCoord, ConformalCounts counts)
    {
        if (a.Region is null && b.Region is null) return true;

        var sa = RooftopSupport.Build(a, dir, sharedIsHigh: true,  sharedCoord);
        var sb = RooftopSupport.Build(b, dir, sharedIsHigh: false, sharedCoord);

        double face = Math.Min(sa.SharedFaceLength, sb.SharedFaceLength);
        double refLen = dir == PlanarBasisDirection.X
            ? Math.Min(a.Height, b.Height) : Math.Min(a.Width, b.Width);

        // M1's R-cvx-2 — the FOURTH way, and the one the predicate swap introduced. A cell may be cut
        // and still be describable by strips in one direction only; the basis across the other one
        // would integrate source over a gap in the metal. Counted apart from the other three,
        // because "this cell was staircased" and "this cell kept one of its two bases" are different
        // events and a user reading the notes has to be able to tell them apart.
        bool simple = sa.FlowSimple && sb.FlowSimple;

        bool sound = simple
                  && sa.Anchored && sb.Anchored
                  && face > 1e-9 * refLen
                  && Math.Abs(sa.Area - a.Area) <= 1e-9 * a.Area
                  && Math.Abs(sb.Area - b.Area) <= 1e-9 * b.Area;

        if (!sound)
        {
            if (simple) counts.RefusedFaces++;
            else        counts.RefusedFacesNotFlowSimple++;
        }
        return sound;
    }

    /// <summary>M0's classification of one refused cell — see <see cref="ConformalFallbackCell"/>.</summary>
    private static ConformalFallbackCell Classify(int li, int ix, int iy, string reason,
                                                  PlanarCellRegion region,
                                                  IReadOnlyList<EmPoint> ring,
                                                  double areaFraction, double tol)
    {
        int reflex = 0;
        for (int i = 0, n = ring.Count; i < n; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % n]; var c = ring[(i + 2) % n];
            // ClipToRect returns counter-clockwise, so a NEGATIVE turn is the reflex one.
            if ((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X) < 0) reflex++;
        }
        return new ConformalFallbackCell(li, ix, iy, reason, areaFraction, reflex,
                                         RooftopSupport.IsFlowSimple(region, alongX: true,  tol),
                                         RooftopSupport.IsFlowSimple(region, alongX: false, tol));
    }

    private static bool InMetal(IReadOnlyList<PlanarPolygon> polys, double x, double y)
    {
        foreach (var p in polys) if (p.Contains(x, y)) return true;
        return false;
    }

    /// <summary>The length of the region's boundary lying on one grid line — R-cut-3's "the face it
    /// shares". Because the cells tile, this same segment IS the neighbour's face, so only one of the
    /// two has to be measured.</summary>
    private static double FaceLength(PlanarCellRegion region, bool vertical, double line, double tol)
    {
        double total = 0;
        foreach (var piece in region.Pieces)
            for (int i = 0, n = piece.Count, j = n - 1; i < n; j = i++)
            {
                var a = piece[j];
                var b = piece[i];
                double ca = vertical ? a.X : a.Y, cb = vertical ? b.X : b.Y;
                if (Math.Abs(ca - line) > tol || Math.Abs(cb - line) > tol) continue;
                total += vertical ? Math.Abs(b.Y - a.Y) : Math.Abs(b.X - a.X);
            }
        return total;
    }

    /// <summary>
    /// Whether any part of the ring lies in or on the rectangle: a vertex inside, or an edge crossing
    /// it. <b>Both halves are needed</b> — an edge can cross a cell with neither endpoint in it, and a
    /// whole hole ring can sit inside a cell with no edge crossing its sides.
    /// </summary>
    private static bool RingTouchesRect(IReadOnlyList<EmPoint> ring,
                                        double x0, double y0, double x1, double y1)
    {
        int n = ring.Count;
        for (int i = 0; i < n; i++)
        {
            var p = ring[i];
            if (p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1) return true;
        }
        for (int i = 0, j = n - 1; i < n; j = i++)
            if (SegmentMeetsRect(ring[j].X, ring[j].Y, ring[i].X, ring[i].Y, x0, y0, x1, y1))
                return true;
        return false;
    }

    /// <summary>Liang–Barsky: does the segment intersect the closed rectangle?</summary>
    private static bool SegmentMeetsRect(double ax, double ay, double bx, double by,
                                         double x0, double y0, double x1, double y1)
    {
        double dx = bx - ax, dy = by - ay;
        double t0 = 0, t1 = 1;

        return Clip(-dx, ax - x0) && Clip(dx, x1 - ax) && Clip(-dy, ay - y0) && Clip(dy, y1 - ay);

        bool Clip(double p, double q)
        {
            if (p == 0) return q >= 0;
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else       { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
    }

    // ── R-msh-5: the reference length ─────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The 1/√d edge singularity is the same physics kernel A meshes for, and R-mom-8's cell-size
    /// FIELD formulation is reused verbatim (<see cref="BoundaryMesher.PartitionFractions"/> and the
    /// linear h(x) = min over attractors of [c₀ + (r−1)|x − a|]) — it was written against segment
    /// geometry rather than "the microstrip case", and that claim holds.</b>
    ///
    /// <para><b>But R-mom-8's headline FINDING does not carry over, and must not be assumed to.</b>
    /// Kernel A's edge cell is a fraction of the conductor's smallest bounding-box dimension — the
    /// metal THICKNESS — because in a cross-section the charge singularity lives at the 90° corner,
    /// whose scale is the thickness. <b>A planar surface mesh sits on a sheet with no thickness in the
    /// model at all</b> (D2 puts the metal on the slab's top surface as a zero-thickness sheet), so
    /// there is no thickness to be a fraction of, and the analogous scale is an in-plane one. §10.5's
    /// original "a small fraction of the width (~2–5%)" is therefore the RIGHT rule here — kernel A's
    /// deviation from it existed only because a cross-section has a second, much smaller dimension,
    /// and this geometry does not.</para>
    ///
    /// <para><b>Measured</b> — see <c>SurfaceMesherTests</c>'s Tier 2 reference comparison, which
    /// reports N under both candidates for both starter technologies. The conductor-width reference
    /// is the default because it is the one that tracks the physics (the singularity's scale is the
    /// conductor's own transverse size, not the frequency); the cell-size reference is retained as a
    /// seam because it is the one that keeps the edge-cell count constant as the frequency changes,
    /// and that is the property a future adaptive-frequency path would want. <b>What is NOT available
    /// at L8b is the convergence half of R-mom-8's measurement</b> — kernel A could compare ε_eff
    /// against its own converged limit because it had a solver; this slice has none, by design. That
    /// comparison belongs to L8c and is named here rather than faked.</para>
    /// </summary>
    /// <remarks><see cref="PlanarEdgeReference.LocalConductorWidth"/> answers with the NARROWEST
    /// conductor here, exactly as <see cref="PlanarEdgeReference.ConductorWidth"/> does, and that is
    /// load-bearing rather than a convenience: this is the GLOBAL reference, and the local mode uses
    /// it for the two things that must stay global — the floor every per-edge c0 is raised to, and
    /// the grading rate g. Only the per-attractor c0 is local. Falling through to
    /// <paramref name="cellSizeM"/> instead is the defect the local mode's own uniform-line gate
    /// caught: g was then derived from a c0 four times finer, and a UNIFORM line — which has no
    /// local widths to find — meshed differently from itself.</remarks>
    public static double EdgeReferenceLength(PlanarEdgeReference kind, double narrowestWidthM, double cellSizeM)
        => Math.Max(kind == PlanarEdgeReference.CellSize ? cellSizeM : narrowestWidthM, 1e-15);

    /// <summary>
    /// The edge ATTRACTOR coordinates this artwork contributes, per axis — the quantity D9 is
    /// actually about.
    ///
    /// <para>Public because D9's guarantee ("a 96-point smooth outline cannot inflate the grid")
    /// has to be asserted on the COUNT and not on N: N is a consequence of the marcher, the growth
    /// ratio and the λ_g cap all at once, so a test written on it would pass or fail for reasons
    /// that have nothing to do with how many fans the geometry demanded.</para>
    /// </summary>
    /// <param name="reentrantFans">Include R-pm1-3's re-entrant corner attractors, as
    /// <see cref="Mesh"/> does whenever the edge mesh is on. Off by default, so D9's counts — which are
    /// about the EDGE rule — read the edge rule alone.</param>
    public static (IReadOnlyList<double> X, IReadOnlyList<double> Y) EdgeAttractors(
        PlanarProblem problem, PlanarRimGrading rimGrading = PlanarRimGrading.None,
        bool reentrantFans = false)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var (x0, y0, x1, y1) = problem.Bounds();
        var (_, _, attX, attY, _, _) = CollectBoundaryLines(problem, x0, y0, x1, y1, rimGrading, 0, reentrantFans);
        // D9's guarantee is about HOW MANY fans the geometry demanded, so the coordinates alone are
        // what this answers with — the per-edge width each one carries is the reference's business.
        return (attX.ConvertAll(a => a.Coord), attY.ConvertAll(a => a.Coord));
    }

    private static string DescribeReference(PlanarEdgeReference kind) => kind switch
    {
        PlanarEdgeReference.ConductorWidth      => "the narrowest conductor",
        PlanarEdgeReference.LocalConductorWidth => "the metal at each edge",
        _                                       => "the wavelength cell size",
    };

    // ── Narrowness ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>What <see cref="MeasureNarrowness(PlanarProblem, double, int)"/> found</b> — the answer, and
    /// enough of the working for the report to say what the detail floor did.
    /// </summary>
    /// <param name="NarrowX">The narrowest conductor dimension in x, floored at the detail floor.</param>
    /// <param name="NarrowY">The same in y.</param>
    /// <param name="RawNarrowX">The same, unfloored — what the artwork actually measures.</param>
    /// <param name="RawNarrowY">The same in y.</param>
    /// <param name="ShapesBelowFloor">How many drawn shapes measure narrower than the floor in at
    /// least one axis. <b>Shapes, not runs</b>: "17 shape(s) are below the floor" is the sentence a
    /// user can go and look at, and a run count is a property of the sampling.</param>
    public readonly record struct PlanarNarrowness(
        double NarrowX, double NarrowY, double RawNarrowX, double RawNarrowY, int ShapesBelowFloor);

    /// <summary>
    /// The narrowest conductor dimension along each axis, measured from the geometry <b>before any
    /// grid exists</b>. Scan lines are cast through every polygon and the run lengths collected; the
    /// answer is the 5th percentile rather than the outright minimum, because the outright minimum on
    /// a staircased or mitred outline is a corner sliver a few nanometres long and would drive the
    /// mesh to absurdity for a feature that carries no current. A genuinely narrow feature — a 100 µm
    /// stub 2 mm long — contributes hundreds of runs at its own width and is picked up exactly.
    /// </summary>
    public static (double NarrowX, double NarrowY) MeasureNarrowness(PlanarProblem problem, int samples = 128)
    {
        var m = MeasureNarrowness(problem, 0.0, samples);
        return (m.NarrowX, m.NarrowY);
    }

    /// <summary>
    /// <inheritdoc cref="MeasureNarrowness(PlanarProblem, int)"/>
    ///
    /// <para><b>…with <see cref="PlanarMeshSettings.DetailFloorDivisor"/>'s floor applied per SHAPE,
    /// not to the finished answer, and the difference is the whole point.</b> Flooring the global
    /// minimum afterwards would be arithmetic on one number; flooring each shape's own measurement
    /// first is what lets a 310 µm via land stop driving the pitch while a 349 µm feed beside it goes
    /// on being measured as it is drawn. A shape narrower than the floor still contributes its floored
    /// width rather than being dropped, so the mesh still has to cover it — this changes what the
    /// geometry is allowed to ASK for, never what is drawn (that is the user's decision, and ANT-2 §6
    /// says so).</para>
    /// </summary>
    /// <param name="detailFloorM">λ_g ÷ the divisor, in metres. 0 switches the floor off, which is
    /// bit-identical to what this measured before the floor existed.</param>
    public static PlanarNarrowness MeasureNarrowness(
        PlanarProblem problem, double detailFloorM, int samples = 128)
    {
        ArgumentNullException.ThrowIfNull(problem);
        double nx = double.PositiveInfinity, ny = double.PositiveInfinity;
        double rawX = double.PositiveInfinity, rawY = double.PositiveInfinity;
        int below = 0;

        foreach (var layer in problem.Layers)
            foreach (var poly in layer.Polygons)
            {
                var (px0, py0, px1, py1) = poly.Bounds();
                if (!(px1 > px0) || !(py1 > py0)) continue;

                // Runs measured ALONG x (a horizontal scan) tell how narrow the metal is in x.
                var runsX = new List<double>();
                for (int i = 0; i < samples; i++)
                {
                    double y = py0 + (py1 - py0) * (i + 0.5) / samples;
                    foreach (var span in Spans(poly, y, horizontal: true)) runsX.Add(span.Hi - span.Lo);
                }
                var runsY = new List<double>();
                for (int i = 0; i < samples; i++)
                {
                    double x = px0 + (px1 - px0) * (i + 0.5) / samples;
                    foreach (var span in Spans(poly, x, horizontal: false)) runsY.Add(span.Hi - span.Lo);
                }

                double wx = Percentile(runsX, 0.05, px1 - px0);
                double wy = Percentile(runsY, 0.05, py1 - py0);
                rawX = Math.Min(rawX, wx);
                rawY = Math.Min(rawY, wy);

                if (detailFloorM > 0 && (wx < detailFloorM || wy < detailFloorM)) below++;
                nx = Math.Min(nx, Math.Max(wx, detailFloorM));
                ny = Math.Min(ny, Math.Max(wy, detailFloorM));
            }

        var (bx0, by0, bx1, by1) = problem.Bounds();
        double fallX = Math.Max(bx1 - bx0, 1e-12), fallY = Math.Max(by1 - by0, 1e-12);
        if (double.IsInfinity(nx)   || !(nx > 0))   nx   = fallX;
        if (double.IsInfinity(ny)   || !(ny > 0))   ny   = fallY;
        if (double.IsInfinity(rawX) || !(rawX > 0)) rawX = fallX;
        if (double.IsInfinity(rawY) || !(rawY > 0)) rawY = fallY;
        return new PlanarNarrowness(nx, ny, rawX, rawY, below);
    }

    private static double Percentile(List<double> values, double p, double fallback)
    {
        if (values.Count == 0) return fallback;
        values.Sort();
        int i = (int)Math.Floor(p * (values.Count - 1));
        double v = values[Math.Clamp(i, 0, values.Count - 1)];
        return v > 0 ? v : fallback;
    }

    // ── Scan lines ────────────────────────────────────────────────────────────────────────────

    internal readonly record struct Span(double Lo, double Hi);

    /// <summary>
    /// Even–odd crossings of one scan line with a polygon (outer + every hole), paired into spans.
    /// Holes fall out of the even–odd rule with no special case, which is exactly why the rule is
    /// used rather than a winding one.
    /// </summary>
    private static List<Span> Spans(PlanarPolygon poly, double at, bool horizontal)
    {
        var xs = new List<double>();
        Cross(poly.Outer, at, horizontal, xs);
        foreach (var h in poly.HoleRings) Cross(h, at, horizontal, xs);
        xs.Sort();

        var spans = new List<Span>(xs.Count / 2);
        for (int i = 0; i + 1 < xs.Count; i += 2)
            if (xs[i + 1] > xs[i]) spans.Add(new Span(xs[i], xs[i + 1]));
        return spans;
    }

    private static void Cross(IReadOnlyList<EmPoint> ring, double at, bool horizontal, List<double> outCrossings)
    {
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double a = horizontal ? ring[j].Y : ring[j].X;
            double b = horizontal ? ring[i].Y : ring[i].X;
            if (a > at == b > at) continue;               // half-open: a vertex on the line counts once
            double t  = (at - a) / (b - a);
            double ca = horizontal ? ring[j].X : ring[j].Y;
            double cb = horizontal ? ring[i].X : ring[i].Y;
            outCrossings.Add(ca + t * (cb - ca));
        }
    }

    /// <summary>The merged x-spans of a whole LAYER at height <paramref name="y"/> — the union, so
    /// two overlapping shapes on one layer produce one covered run and therefore one set of cells
    /// (R-msh-1's "no overlaps" holds by construction rather than by a check).</summary>
    private static List<Span> RowSpans(PlanarConductorLayer layer, double y) => MetalRuns(layer, y, row: true);

    /// <summary><see cref="RowSpans"/>, or the same along a column: the merged y-spans at x = <paramref name="at"/>.</summary>
    private static List<Span> MetalRuns(PlanarConductorLayer layer, double at, bool row)
    {
        var all = new List<Span>();
        foreach (var poly in layer.Polygons)
        {
            var (px0, py0, px1, py1) = poly.Bounds();
            if (row ? at < py0 || at > py1 : at < px0 || at > px1) continue;
            all.AddRange(Spans(poly, at, horizontal: row));
        }
        if (all.Count <= 1) return all;

        all.Sort(static (p, q) => p.Lo.CompareTo(q.Lo));
        var merged = new List<Span> { all[0] };
        for (int i = 1; i < all.Count; i++)
        {
            var last = merged[^1];
            if (all[i].Lo <= last.Hi) merged[^1] = new Span(last.Lo, Math.Max(last.Hi, all[i].Hi));
            else merged.Add(all[i]);
        }
        return merged;
    }

    /// <summary>
    /// Takes out the rooftops that carry current across a gap in the metal. A grid cell is metal when its centre is, so where
    /// a slanted or curved gap is narrower than a cell, the cells on its two sides are neighbours, and joining them shorts
    /// the two conductors: a coil's turns, at any mesh whose cells do not fit between them. Two cells are joined only when ONE run
    /// of metal, along the line through the middle of their shared face, holds both centres.
    ///
    /// <para>Asked only of a level with a slanted edge: every axis-parallel edge is a gridline, so a Manhattan gap has a row
    /// of its own and its mesh is unchanged. A convex piece of metal never loses a join, so a slanted trace does not break.</para>
    /// </summary>
    private static void RemoveJoinsAcrossGaps(PlanarConductorLayer layer, List<PlanarCell> cells, List<PlanarBasis> bases, int first)
    {
        if (!HasSlantedEdge(layer)) return;

        var runs = new Dictionary<(bool Row, double At), List<Span>>();   // looked up, never iterated (R-msh-2)
        int kept = first;
        for (int i = first; i < bases.Count; i++)
        {
            var q = bases[i];
            var (a, b) = (cells[q.CellA], cells[q.CellB]);
            if (a.Region is null && b.Region is null)
            {
                bool row = q.Direction == PlanarBasisDirection.X;
                double at = row ? 0.5 * (Math.Max(a.YMin, b.YMin) + Math.Min(a.YMax, b.YMax))
                                : 0.5 * (Math.Max(a.XMin, b.XMin) + Math.Min(a.XMax, b.XMax));
                if (!runs.TryGetValue((row, at), out var spans)) runs[(row, at)] = spans = MetalRuns(layer, at, row);
                if (row ? Apart(spans, 0.5 * (a.XMin + a.XMax), 0.5 * (b.XMin + b.XMax))
                        : Apart(spans, 0.5 * (a.YMin + a.YMax), 0.5 * (b.YMin + b.YMax))) continue;
            }
            bases[kept++] = q;
        }
        bases.RemoveRange(kept, bases.Count - kept);
    }

    /// <summary>
    /// <see cref="RemoveJoinsAcrossGaps"/>'s question of a face between a grid cell and a band or wall element, which are joined
    /// after it. The element stands on its own metal exactly; the grid cell is metal because its centre is, and that can be the
    /// next conductor's. Asked along the line through the middle of the face, and through the cell's centre.
    /// </summary>
    private static bool JoinsAcrossGap(PlanarConductorLayer layer, Dictionary<(bool Row, double At), List<Span>> runs,
                                       PlanarCell cell, PlanarCell element, EmPoint start, EmPoint end)
    {
        bool row = Math.Abs(start.X - end.X) < Math.Abs(start.Y - end.Y);   // current crosses the face along x
        double face = row ? 0.5 * (start.X + end.X) : 0.5 * (start.Y + end.Y);
        var (centre, across) = row ? (cell.CentroidX, cell.CentroidY) : (cell.CentroidY, cell.CentroidX);
        double inElement = face + 1e-3 * ((row ? element.CentroidX : element.CentroidY) - face);
        foreach (double at in new[] { row ? 0.5 * (start.Y + end.Y) : 0.5 * (start.X + end.X), across })
        {
            if (!runs.TryGetValue((row, at), out var spans)) runs[(row, at)] = spans = MetalRuns(layer, at, row);
            if (Apart(spans, centre, inElement)) return true;
        }
        return false;
    }

    /// <summary>Marks the filled grid positions on the two sides of a gap that has no row or column of its own.</summary>
    private static void KeepGapsElementary(PlanarConductorLayer layer, int[] cellAt, double[] gx, double[] gy, int nx, int ny,
                                           ref bool[]? keep)
    {
        if (!HasSlantedEdge(layer)) return;
        for (int pass = 0; pass < 2; pass++)
        {
            bool row = pass == 0;
            var (lines, along, step, stride) = row ? (gy, gx, 1, nx) : (gx, gy, nx, 1);
            for (int k = 0; k + 1 < lines.Length; k++)
            {
                var spans = MetalRuns(layer, 0.5 * (lines[k] + lines[k + 1]), row);
                if (spans.Count < 2) continue;
                for (int m = 0; m + 2 < along.Length; m++)
                {
                    int p = k * stride + m * step;
                    if (cellAt[p] < 0 || cellAt[p + step] < 0 || cellAt[p] == cellAt[p + step]) continue;
                    if (!Apart(spans, 0.5 * (along[m] + along[m + 1]), 0.5 * (along[m + 1] + along[m + 2]))) continue;
                    keep ??= new bool[nx * ny];
                    keep[p] = keep[p + step] = true;
                }
            }
        }
    }

    /// <summary>True when the two points on one line are both in metal and in different runs of it.</summary>
    private static bool Apart(List<Span> runs, double a, double b)
    {
        if (runs.Count < 2) return false;
        int ra = runs.FindIndex(s => s.Lo <= a && a <= s.Hi), rb = runs.FindIndex(s => s.Lo <= b && b <= s.Hi);
        return ra >= 0 && rb >= 0 && ra != rb;
    }

    private static bool HasSlantedEdge(PlanarConductorLayer layer)
        => layer.Polygons.Any(p => HasSlantedEdge(p.Outer) || p.HoleRings.Any(HasSlantedEdge));

    private static bool HasSlantedEdge(IReadOnlyList<EmPoint> ring)
    {
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if (ring[i].X != ring[j].X && ring[i].Y != ring[j].Y) return true;
        return false;
    }

    // ── Gridlines ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The boundary coordinates that become HARD gridlines, plus the subset that also becomes an EDGE
    /// ATTRACTOR, plus a count of polygons that are not axis-aligned.
    ///
    /// <para><b>Hard lines make the tiling exact</b> (R-msh-1): every axis-parallel boundary edge's
    /// own coordinate is a gridline, so a Manhattan polygon is covered by whole cells with no gap and
    /// no overhang. <b>Attractors drive the edge grading</b> (R-msh-5): only edges long enough to
    /// carry the 1/√d crowding qualify, so a staircase's individual treads do not each demand their
    /// own graded fan. A non-axis-parallel edge contributes NEITHER — which is D9's guarantee that a
    /// 96-point smooth outline cannot inflate the grid.</para>
    /// </summary>
    /// <param name="detailFloorM">
    /// <b>ANT-2's detail floor — an edge SHORTER than this raises no attractor.</b> 0 is off.
    ///
    /// <para>It is the same decision M1 makes about the pitch, applied to the fan, and it has to be
    /// made in both places or it is only half made: a 310 µm connector via land the mesher has just
    /// decided is too small to size the mesh on still asked for four graded fans, and on the ANT-2
    /// patch fixture nine of them accounted for 72 of the 148 x gridlines and 61 of the 122 in y.
    /// A fan is charged across the WHOLE tensor grid, so a feature not worth resolving is a feature
    /// not worth a fan.</para>
    ///
    /// <para><b>Only the fan goes; the HARD GRIDLINES stay</b>, so R-msh-1's exact tiling is
    /// untouched and the feature is still meshed. This is the same argument
    /// <see cref="CapMinFractionOfExtent"/> already makes about an edge the mesh cannot represent,
    /// stated in wavelengths instead of in fractions of a bounding box — which is the only form of it
    /// that means the same thing on a 1.7 GHz board and a 40 GHz one.</para>
    /// </param>
    /// <param name="reentrantFans">
    /// <b>Brief PM-1 R-pm1-3 — a fan at every re-entrant MANHATTAN corner.</b> The caller passes the
    /// edge mesh's own on/off, so with the edge mesh off nothing here runs and the attractor lists are
    /// exactly what they were.
    ///
    /// <para>A re-entrant corner is where the current is most strongly singular, and until this the
    /// mesher graded only at convex caps and long edges. A patch's inset feed drawn as its own
    /// rectangle got a fan at its top edge only because that edge's two corners were convex; merged
    /// with the patch (R-pm1-2), the same edge is the bottom of the inset notch, its corners are
    /// re-entrant, and the fan was gone — measured to drift S11 by up to 0.087 on doubling the mesh,
    /// against 0.020 for the drawing that happened to have it.</para>
    ///
    /// <para>Each corner whose two edges are one vertical and one horizontal raises an x-attractor at
    /// its x and a y-attractor at its y, each carrying <see cref="LocalWidthAt"/> of the adjacent edge
    /// on that axis. A corner either of whose edges is shorter than the detail floor raises nothing,
    /// the rule every edge already follows. An attractor that lands on an existing one keeps the
    /// FINER of the two rather than adding a duplicate. <b>Oblique corners are excluded on
    /// purpose</b>: a staircased rim gains nothing from a fan (CLAUDE.md §6).</para>
    /// </param>
    private static (List<double> HardX, List<double> HardY, List<EdgeAttractor> AttractX, List<EdgeAttractor> AttractY, int Staircased, int ReentrantCorners)
        CollectBoundaryLines(PlanarProblem problem, double x0, double y0, double x1, double y1,
                             PlanarRimGrading rimGrading = PlanarRimGrading.None,
                             double detailFloorM = 0, bool reentrantFans = false,
                             PlanarGridDiagnostics? diag = null, IReadOnlyList<PlanarPort>? ports = null)
    {
        var hardX = new List<double> { x0, x1 };
        var hardY = new List<double> { y0, y1 };
        // PMS-2 — the extent lines are conductor extremes; they carry no stretch of their own.
        diag?.X.HardOrigins.Add(new(x0, PlanarGridLineSource.Conductor, double.PositiveInfinity, double.NegativeInfinity, -1));
        diag?.X.HardOrigins.Add(new(x1, PlanarGridLineSource.Conductor, double.PositiveInfinity, double.NegativeInfinity, -1));
        diag?.Y.HardOrigins.Add(new(y0, PlanarGridLineSource.Conductor, double.PositiveInfinity, double.NegativeInfinity, -1));
        diag?.Y.HardOrigins.Add(new(y1, PlanarGridLineSource.Conductor, double.PositiveInfinity, double.NegativeInfinity, -1));
        var attX  = new List<EdgeAttractor>();
        var attY  = new List<EdgeAttractor>();
        var cornerX = new List<EdgeAttractor>();
        var cornerY = new List<EdgeAttractor>();
        int staircased = 0, reentrantCorners = 0;

        double spanX = x1 - x0, spanY = y1 - y0;
        double tolX = spanX * 1e-12, tolY = spanY * 1e-12;

        // L9c — A VIA'S FOOTPRINT IS ARTWORK AND CONTRIBUTES GRIDLINES EXACTLY AS A CONDUCTOR EDGE
        // DOES, and this is the one thing that makes the shared-grid via basis actually work.
        //
        // R-msh-1's rule is "a gridline comes from an AXIS-PARALLEL boundary edge", and a via
        // footprint is nothing but axis-parallel boundary edges. Leaving it out is not a small loss
        // of resolution — it is a via that vanishes: measured on the two-level MMIC fixture, a 40 µm
        // footprint sat between bulk cell centres at 169.6 µm and 269.3 µm and produced ZERO vertical
        // unknowns, silently. With the footprint in the hard set the grid tiles it exactly and the
        // basis count is a property of the geometry rather than of where the via happened to fall.
        // …but it does NOT get the EDGE GRADING a conductor rim gets, and that distinction is
        // measured rather than stylistic. The graded cells exist to resolve the 1/√d edge current at
        // a metal RIM; a via footprint is an interior feature of continuous metal and has no such
        // singularity. Grading it anyway measured 2,448 unknowns against 424 for the same fixture —
        // a 5.8× cost for one 40 µm via, from four graded edges at 3% of the reference length. Hard
        // gridlines only: the footprint is tiled exactly and nothing else changes.
        var artwork = new List<(IReadOnlyList<PlanarPolygon> Polys, bool Grade, PlanarGridLineSource Source, int Layer)>();
        for (int li = 0; li < problem.Layers.Count; li++)
            artwork.Add((problem.Layers[li].Polygons, true, PlanarGridLineSource.Conductor, li));
        foreach (var via in problem.ViaList) artwork.Add((via.Polygons, false, PlanarGridLineSource.ViaFootprint, -1));
        // EM-TFR — a film's boundary with the metal is the same kind of line a via footprint is: an
        // interior feature of continuous conductor, with no charge singularity, so hard gridlines and
        // no graded fan. The film's OUTER edges are conductor edges, and they are graded because they
        // are in the level's own outline above.
        for (int li = 0; li < problem.Layers.Count; li++)
            foreach (var film in problem.Layers[li].Films)
                artwork.Add((film.Polygons, false, PlanarGridLineSource.Film, li));

        foreach (var (group, grade, groupSource, groupLayer) in artwork)
            foreach (var poly in group)
            {
                var (pbx0, pby0, pbx1, pby1) = poly.Bounds();
                // PMS-2 — a conductor polygon a port sits on is that port's feed. Asked only for the diagnostic.
                var lineSource = groupSource;
                if (diag is not null && ports is not null && groupSource == PlanarGridLineSource.Conductor)
                    foreach (var p in ports)
                        if ((p.LayerIndex is null || p.LayerIndex == groupLayer) &&
                            p.Location.X >= pbx0 - tolX && p.Location.X <= pbx1 + tolX &&
                            p.Location.Y >= pby0 - tolY && p.Location.Y <= pby1 + tolY)
                        { lineSource = PlanarGridLineSource.PortFeed; break; }
                double extX = Math.Max(pbx1 - pbx0, 1e-30);
                double extY = Math.Max(pby1 - pby0, 1e-30);
                bool anyOblique = false;
                bool isHole = false;

                foreach (var ring in Rings(poly))
                {
                    int n = ring.Count;
                    var oblique = new bool[n];
                    var convex  = ConvexCorners(ring);
                    if (grade && reentrantFans)
                        reentrantCorners += AddReentrantCorners(poly, ring, isHole, tolX, tolY,
                                                                detailFloorM, groupLayer, cornerX, cornerY);
                    isHole = true;
                    for (int i = 0, j = n - 1; i < n; j = i++)
                    {
                        double ax = ring[j].X, ay = ring[j].Y, bx = ring[i].X, by = ring[i].Y;
                        bool vertical   = Math.Abs(bx - ax) <= tolX;
                        bool horizontal = Math.Abs(by - ay) <= tolY;
                        bool cap        = convex[j] && convex[i];

                        if (vertical && !horizontal)
                        {
                            double at = 0.5 * (ax + bx);
                            hardX.Add(at);
                            diag?.X.HardOrigins.Add(new(at, lineSource, Math.Min(ay, by), Math.Max(ay, by), groupLayer));
                            if (diag is not null && grade && Math.Abs(by - ay) < detailFloorM
                                && Crowds(Math.Abs(by - ay), extY, cap))
                                diag.FansSuppressedByDetailFloor++;
                            if (grade && Math.Abs(by - ay) >= detailFloorM
                                      && Crowds(Math.Abs(by - ay), extY, cap))
                                attX.Add(new EdgeAttractor(
                                    at, LocalWidthAt(poly, at, Math.Min(ay, by), Math.Max(ay, by), vertical: true))
                                    { AlongLo = Math.Min(ay, by), AlongHi = Math.Max(ay, by), Layer = groupLayer });
                        }
                        else if (horizontal && !vertical)
                        {
                            double at = 0.5 * (ay + by);
                            hardY.Add(at);
                            diag?.Y.HardOrigins.Add(new(at, lineSource, Math.Min(ax, bx), Math.Max(ax, bx), groupLayer));
                            if (diag is not null && grade && Math.Abs(bx - ax) < detailFloorM
                                && Crowds(Math.Abs(bx - ax), extX, cap))
                                diag.FansSuppressedByDetailFloor++;
                            if (grade && Math.Abs(bx - ax) >= detailFloorM
                                      && Crowds(Math.Abs(bx - ax), extX, cap))
                                attY.Add(new EdgeAttractor(
                                    at, LocalWidthAt(poly, at, Math.Min(ax, bx), Math.Max(ax, bx), vertical: false))
                                    { AlongLo = Math.Min(ax, bx), AlongHi = Math.Max(ax, bx), Layer = groupLayer });
                        }
                        else if (!horizontal && !vertical)
                        {
                            anyOblique  = true;
                            oblique[i]  = true;
                        }
                    }

                    // Asked of THIS ring's own oblique flags, not of the polygon's `anyOblique` —
                    // a hole ring must not inherit the outer ring's classification.
                    if (grade && rimGrading != PlanarRimGrading.None)
                        AddRunAttractors(poly, ring, oblique, extX, extY, rimGrading, attX, attY,
                                         detailFloorM);
                }

                if (anyOblique && grade) staircased++;
            }

        MergeFiner(attX, cornerX, tolX);
        MergeFiner(attY, cornerY, tolY);
        return (hardX, hardY, attX, attY, staircased, reentrantCorners);
    }

    /// <summary>
    /// R-pm1-3: the attractors one ring's re-entrant Manhattan corners raise, appended to
    /// <paramref name="cornerX"/>/<paramref name="cornerY"/>. Returns how many corners qualified.
    /// </summary>
    /// <param name="isHole">A hole ring is re-entrant for the METAL where it is convex for itself —
    /// the metal wraps 270° around each corner of a rectangular hole.</param>
    private static int AddReentrantCorners(PlanarPolygon poly, IReadOnlyList<EmPoint> ring, bool isHole,
                                           double tolX, double tolY, double detailFloorM, int layer,
                                           List<EdgeAttractor> cornerX, List<EdgeAttractor> cornerY)
    {
        int n = ring.Count;
        if (n < 3) return 0;
        var turns = CornerTurns(ring);
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            if (turns[i] != (isHole ? 1 : -1)) continue;

            var p0 = ring[(i + n - 1) % n];
            var p1 = ring[i];
            var p2 = ring[(i + 1) % n];

            // One edge vertical and the other horizontal, in either order; anything else is oblique.
            EmPoint vEnd, hEnd;
            if (Math.Abs(p1.X - p0.X) <= tolX && Math.Abs(p2.Y - p1.Y) <= tolY)      { vEnd = p0; hEnd = p2; }
            else if (Math.Abs(p1.Y - p0.Y) <= tolY && Math.Abs(p2.X - p1.X) <= tolX) { hEnd = p0; vEnd = p2; }
            else continue;

            double vLen = Math.Abs(vEnd.Y - p1.Y), hLen = Math.Abs(hEnd.X - p1.X);
            if (vLen < detailFloorM || hLen < detailFloorM) continue;

            cornerX.Add(new EdgeAttractor(
                p1.X, LocalWidthAt(poly, p1.X, Math.Min(p1.Y, vEnd.Y), Math.Max(p1.Y, vEnd.Y), vertical: true))
                { AlongLo = Math.Min(p1.Y, vEnd.Y), AlongHi = Math.Max(p1.Y, vEnd.Y), Layer = layer });
            cornerY.Add(new EdgeAttractor(
                p1.Y, LocalWidthAt(poly, p1.Y, Math.Min(p1.X, hEnd.X), Math.Max(p1.X, hEnd.X), vertical: false))
                { AlongLo = Math.Min(p1.X, hEnd.X), AlongHi = Math.Max(p1.X, hEnd.X), Layer = layer });
            count++;
        }
        return count;
    }

    /// <summary>
    /// Adds each of <paramref name="extra"/> to <paramref name="into"/> unless one already sits at its
    /// coordinate (within <paramref name="tol"/>), in which case that one keeps the FINER width — the
    /// smaller, with 0 ("no local answer, use the global edge cell") the finest of all. An attractor
    /// already in <paramref name="into"/> keeps its place, so an empty <paramref name="extra"/> leaves
    /// the list exactly as it was.
    /// </summary>
    private static void MergeFiner(List<EdgeAttractor> into, List<EdgeAttractor> extra, double tol)
    {
        if (extra.Count == 0) return;
        var byCoord = new List<(double Coord, int Index)>(into.Count + extra.Count);
        for (int k = 0; k < into.Count; k++) byCoord.Add((into[k].Coord, k));
        byCoord.Sort(static (a, b) => a.Coord.CompareTo(b.Coord));

        foreach (var e in extra)
        {
            int k = Nearest(e.Coord);
            if (k >= 0)
            {
                if (e.LocalWidthM < into[k].LocalWidthM) into[k] = into[k] with { LocalWidthM = e.LocalWidthM };
                // The merged attractor serves both edges, each over its own stretch.
                into[k] = into[k] with { Also = [.. into[k].Also ?? [], (e.AlongLo, e.AlongHi, e.Layer)] };
                continue;
            }
            into.Add(e);
            int at = byCoord.BinarySearch((e.Coord, into.Count - 1), CoordOrder);
            byCoord.Insert(at < 0 ? ~at : at, (e.Coord, into.Count - 1));
        }

        int Nearest(double c)
        {
            int lo = 0, hi = byCoord.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (byCoord[mid].Coord < c) lo = mid + 1; else hi = mid - 1;
            }
            // lo is the first entry ≥ c; the nearest is it or the one before it.
            if (lo < byCoord.Count && byCoord[lo].Coord - c <= tol) return byCoord[lo].Index;
            if (lo > 0 && c - byCoord[lo - 1].Coord <= tol) return byCoord[lo - 1].Index;
            return -1;
        }
    }

    private static readonly Comparer<(double Coord, int Index)> CoordOrder =
        Comparer<(double Coord, int Index)>.Create(static (a, b) => a.Coord.CompareTo(b.Coord));

    /// <summary>
    /// <b>"LONG ENOUGH TO CROWD" — and it is asked TWO ways, because one of them was measured wrong
    /// on a part whose two ends differ in scale.</b>
    ///
    /// <para>The original test is the first clause: an axis-parallel edge earns a graded fan when it
    /// is at least a fifth of the POLYGON's own extent across it. Its purpose is to stop a drawn
    /// staircase from demanding a fan per tread, and for that it works. <b>But the polygon's extent is
    /// the wrong yardstick for a part whose features differ in size, and a shipping PCell shows it:</b>
    /// on the reported MKlopf (Z1 = 50 → Z2 = 12, offset), the 12 Ω end cap is 20.292 mm and the 50 Ω
    /// end cap is 2.998 mm against a threshold of 0.2 × 21.989 = 4.398 mm — so the wide end got a
    /// graded fan (357 → 237 → 142 → 94 µm) and the narrow end, where the crowding is STRONGEST and
    /// where the user's port sits, got none. Same taper, same physics, opposite treatment, decided by
    /// the bounding box of the other end.</para>
    ///
    /// <para><b>The second clause is the geometric statement the first one was reaching for: an edge
    /// that terminates the conductor has BOTH its corners convex, and an edge that is part of a longer
    /// boundary chain does not.</b> A staircase alternates convex and reflex, so every tread and every
    /// riser has one of each and is still excluded — which is the property the first clause exists to
    /// protect, now held for a reason rather than by a proxy. It is O(1) per edge and purely local.</para>
    ///
    /// <para><b>The floor on the second clause is DERIVED rather than picked.</b> R17 caps this kernel
    /// at ~5,000 unknowns, i.e. ~2,500 cells, i.e. roughly a 50 × 50 grid — so one cell is about 2% of
    /// the extent per axis at the finest mesh this kernel can afford, and an edge shorter than that is
    /// sub-cell however the mesh is refined. Grading it would spend gridlines across the WHOLE tensor
    /// grid on a feature the mesh cannot represent. It also bounds the one pathological case: artwork
    /// with hundreds of small Manhattan features (a meshed pour, a via farm drawn as conductor) would
    /// otherwise ask for four fans each.</para>
    ///
    /// <para><b>This can only ADD attractors, never remove one</b> — it is an OR — so no mesh loses
    /// grading it had, and §10.7's hero is untouched because all four of its edges already pass the
    /// first clause (2.9 mm ≥ 0.58 mm and 20 mm ≥ 4 mm). N = 552 is asserted, not assumed.</para>
    /// </summary>
    /// <summary>
    /// <b>The metal run PERPENDICULAR to an edge, measured AT that edge</b> — the length
    /// <see cref="PlanarEdgeReference.LocalConductorWidth"/> makes the edge cell a fraction of.
    ///
    /// <para>A vertical edge's fan grades in x, so what it must resolve is how far the metal
    /// extends in x from that edge; the scan is therefore horizontal, and the span taken is the one
    /// the edge is an END of. Same in the transpose.</para>
    ///
    /// <para><b>The answer is the SMALLER of that run and the edge's own length, and that second
    /// term is not a guard — it is the end-cap case.</b> On a W x L patch the two side edges'
    /// perpendicular run is W, which is the scale the 1/sqrt(d) crowding decays over and the right
    /// answer. The two END CAPS' perpendicular run is L, and taking it would say a long line's end
    /// cap needs a fan sized on the line's LENGTH — but the current crowds into an end cap's corners
    /// over a scale set by the width, not the length. min(run, edgeLength) is W in both cases and
    /// needs no test for which kind of edge this is.</para>
    ///
    /// <para><b>Sampled at several points and reduced by MEDIAN, not by minimum.</b> A rim carries
    /// notches, staircase treads and corner slivers, and a single sample — or the minimum of
    /// several — lands in one of them and reports a width the metal does not have. The median of
    /// interior samples reports the run the edge actually bounds. It cannot cause a refinement
    /// either way: the caller floors every result at the global reference, so an under-measurement
    /// costs nothing and an over-measurement is what the mode is for.</para>
    ///
    /// <para>Returns 0 when no span contains the edge — a degenerate ring, or an edge that scan
    /// lines miss entirely. 0 means "no local answer, use the global one" at the call site.</para>
    /// </summary>
    /// <param name="coord">The edge's own coordinate: x for a vertical edge, y for a horizontal one.</param>
    /// <param name="lo">Start of the edge ALONG itself (its y range when vertical).</param>
    /// <param name="hi">End of the same.</param>
    private static double LocalWidthAt(PlanarPolygon poly, double coord, double lo, double hi, bool vertical)
    {
        if (!(hi > lo)) return 0;

        double tol = Math.Max((hi - lo) * 1e-9, 1e-15);
        var runs = new List<double>(LocalWidthSamples);

        for (int i = 0; i < LocalWidthSamples; i++)
        {
            // Interior samples only — an endpoint is a corner, where the scan line is degenerate.
            double at = lo + (hi - lo) * (i + 0.5) / LocalWidthSamples;
            foreach (var span in Spans(poly, at, horizontal: vertical))
            {
                // The edge is an END of the run it bounds, not somewhere in the middle of it.
                if (Math.Abs(span.Lo - coord) <= tol || Math.Abs(span.Hi - coord) <= tol)
                {
                    if (span.Hi > span.Lo) runs.Add(span.Hi - span.Lo);
                    break;
                }
            }
        }

        if (runs.Count == 0) return 0;
        runs.Sort();
        return Math.Min(runs[runs.Count / 2], hi - lo);
    }

    /// <summary>Scan lines per edge for <see cref="LocalWidthAt"/>. Five is enough for a median to
    /// survive a notch or two and is O(1) per edge against a polygon that is already being walked.</summary>
    private const int LocalWidthSamples = 5;

    private static bool Crowds(double edgeLength, double extentAcross, bool cap)
        => edgeLength >= 0.2 * extentAcross
        || (cap && edgeLength >= CapMinFractionOfExtent * extentAcross);

    /// <summary>See <see cref="Crowds"/> — one cell at R17's own ceiling, as a fraction of the part.</summary>
    private const double CapMinFractionOfExtent = 0.02;

    /// <summary>ICF-5 R-icf5-1 — the IC rule applies to artwork smaller than λ_g ÷ this at the mesh frequency.</summary>
    public const double IcExtentDivisor = 10.0;

    /// <summary>ICF-5 R-icf5-1 — …whose narrowest metal is narrower than this many times the thickest level's thickness.</summary>
    public const double IcWidthOverThickness = 1.0;

    /// <summary>ICF-5 R-icf5-1 — the cells across the narrowest conductor the IC rule chooses.</summary>
    public const int IcCellsAcross = 2;

    /// <summary>ICF-5 R-icf5-1 — the graded edge cells the IC rule keeps (the edge mesh stays on).</summary>
    public const int IcEdgeCells = 1;

    /// <summary>ICF-5 R-icf5-1 — whether the IC rule's two conditions hold, and the two numbers it judged them on.</summary>
    internal static bool IcRuleApplies(PlanarProblem problem, double width, double height, double lambdaG,
                                       double narrowest, out double extentOverLambda, out double wOverT)
    {
        extentOverLambda = double.NaN;
        wOverT = double.NaN;
        if (!(lambdaG > 0) || double.IsInfinity(lambdaG) || !(narrowest > 0) || double.IsInfinity(narrowest)) return false;
        double tMax = 0;
        foreach (var l in problem.Layers) tMax = Math.Max(tMax, l.ThicknessM);
        if (!(tMax > 0)) return false;
        extentOverLambda = Math.Max(width, height) / lambdaG;
        wOverT = narrowest / tMax;
        return extentOverLambda < 1.0 / IcExtentDivisor && wOverT < IcWidthOverThickness;
    }

    /// <summary>ICF-5 R-icf5-2 — the only hold on a STATED detail divisor: half the artwork's smallest extent, past which the
    /// floor would discard every width on the part (the empty-mesh failure <see cref="CapMinFractionOfExtent"/>'s
    /// note describes).</summary>
    internal const double StatedDetailFloorMaxFractionOfExtent = 0.5;

    /// <summary>
    /// Which of the ring's corners turn the same way the ring itself winds. <b>Collinear counts as NOT
    /// a corner</b>, deliberately: a vertex sitting mid-edge means the edge either side of it is a
    /// sub-segment of a longer straight boundary, which is exactly not a cap.
    /// </summary>
    private static bool[] ConvexCorners(IReadOnlyList<EmPoint> ring)
    {
        var turns = CornerTurns(ring);
        var convex = new bool[turns.Length];
        for (int i = 0; i < turns.Length; i++) convex[i] = turns[i] > 0;
        return convex;
    }

    /// <summary>
    /// Each corner's turn against the ring's own winding: +1 convex, −1 reflex, 0 collinear (within
    /// the same tolerance <see cref="ConvexCorners"/> has always used).
    /// </summary>
    private static int[] CornerTurns(IReadOnlyList<EmPoint> ring)
    {
        int n = ring.Count;
        var turns = new int[n];
        if (n < 3) return turns;

        double signed = 0, scale = 0;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            signed += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
            scale   = Math.Max(scale, Math.Abs(ring[i].X) + Math.Abs(ring[i].Y));
        }
        double sign = Math.Sign(signed);
        double tol  = 1e-12 * scale * scale;

        for (int i = 0; i < n; i++)
        {
            var p0 = ring[(i + n - 1) % n];
            var p1 = ring[i];
            var p2 = ring[(i + 1) % n];
            double cross = (p1.X - p0.X) * (p2.Y - p1.Y) - (p1.Y - p0.Y) * (p2.X - p1.X);
            turns[i] = cross * sign > tol ? 1 : cross * sign < -tol ? -1 : 0;
        }
        return turns;
    }

    private static IEnumerable<IReadOnlyList<EmPoint>> Rings(PlanarPolygon poly)
    {
        yield return poly.Outer;
        foreach (var h in poly.HoleRings) yield return h;
    }

    // ── Rim grading: attractors decimated by RUN rather than by VERTEX ────────────────────────

    /// <summary>
    /// Emits edge attractors for the ring's oblique RUNS — a run being a maximal chain of
    /// consecutive oblique edges, so a 96-point disc is ONE run and a taper is one per flank.
    ///
    /// <para><b>This is what makes D9 hold numerically rather than by exclusion.</b> The rule it
    /// replaces threw the physics out with the cost: a curved metal rim has the same 1/√d current
    /// crowding a straight one has (R-msh-5), and an attractor per VERTEX would put 96 graded fans on
    /// one part. An attractor per RUN is O(1) however finely the artwork was tessellated.</para>
    ///
    /// <para>The "long enough to crowd" filter is the SAME test the axis-parallel path applies, asked
    /// of a run: an x-attractor is qualified by the run's own y-extent (that being the length of the
    /// rim the fan has to serve) and a y-attractor by its x-extent, each against a fifth of the
    /// polygon's own extent. A staircase tread cannot reach that, exactly as before.</para>
    /// </summary>
    private static void AddRunAttractors(
        PlanarPolygon poly, IReadOnlyList<EmPoint> ring, bool[] oblique, double extX, double extY,
        PlanarRimGrading mode, List<EdgeAttractor> attX, List<EdgeAttractor> attY,
        double detailFloorM = 0)
    {
        int n = ring.Count;
        int count = 0;
        for (int i = 0; i < n; i++) if (oblique[i]) count++;
        if (count == 0) return;

        // Edge i runs from ring[i-1] to ring[i]. A run is a maximal cyclic chain of oblique ones;
        // when EVERY edge is oblique the ring is a single closed run (the 96-point disc's case).
        if (count == n)
        {
            EmitRun(poly, BuildRun(ring, 0, n), extX, extY, mode, attX, attY, detailFloorM);
            return;
        }

        for (int i = 0; i < n; i++)
        {
            if (!oblique[i] || oblique[(i + n - 1) % n]) continue;   // not the START of a run
            int len = 0;
            while (len < n && oblique[(i + len) % n]) len++;
            EmitRun(poly, BuildRun(ring, i, len), extX, extY, mode, attX, attY, detailFloorM);
        }
    }

    /// <summary>The run's polyline: the first edge's start vertex, then every edge's end vertex.</summary>
    private static List<EmPoint> BuildRun(IReadOnlyList<EmPoint> ring, int firstEdge, int edgeCount)
    {
        int n = ring.Count;
        var pts = new List<EmPoint>(edgeCount + 1) { ring[(firstEdge + n - 1) % n] };
        for (int k = 0; k < edgeCount; k++) pts.Add(ring[(firstEdge + k) % n]);
        return pts;
    }

    private static void EmitRun(PlanarPolygon poly, List<EmPoint> run, double extX, double extY,
                                PlanarRimGrading mode, List<EdgeAttractor> attX, List<EdgeAttractor> attY,
                                double detailFloorM = 0)
    {
        double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity;
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        foreach (var p in run)
        {
            xMin = Math.Min(xMin, p.X); xMax = Math.Max(xMax, p.X);
            yMin = Math.Min(yMin, p.Y); yMax = Math.Max(yMax, p.Y);
        }

        // The rim a fan would serve, against the same detail floor the axis-parallel path uses.
        bool gradeX = (yMax - yMin) >= 0.2 * extY && (yMax - yMin) >= detailFloorM;
        bool gradeY = (xMax - xMin) >= 0.2 * extX && (xMax - xMin) >= detailFloorM;

        // An oblique run's own extent ACROSS the attractor's axis is the local width here: a disc's
        // left rim bounds metal one diameter wide, and that is (xMax - xMin). Measuring with
        // LocalWidthAt instead would scan through the run's own curvature and report a chord.
        if (gradeX)
        {
            attX.Add(new EdgeAttractor(xMin, xMax - xMin) { AlongLo = yMin, AlongHi = yMax });
            if (xMax > xMin) attX.Add(new EdgeAttractor(xMax, xMax - xMin) { AlongLo = yMin, AlongHi = yMax });
        }
        if (gradeY)
        {
            attY.Add(new EdgeAttractor(yMin, yMax - yMin) { AlongLo = xMin, AlongHi = xMax });
            if (yMax > yMin) attY.Add(new EdgeAttractor(yMax, yMax - yMin) { AlongLo = xMin, AlongHi = xMax });
        }

        if (mode != PlanarRimGrading.PerRunSampled || (!gradeX && !gradeY)) return;

        // Three interior samples spread along the run's own ARC LENGTH, each contributing one
        // attractor in the axis TRANSVERSE to the local tangent — which is the direction the
        // crowding has to be resolved in. Spreading by COORDINATE instead is wrong for a closed
        // curve: the midpoint of a disc's y-range is the disc's centre, and not on the rim at all.
        double total = 0;
        for (int i = 1; i < run.Count; i++) total += Length(run[i - 1], run[i]);
        if (!(total > 0)) return;

        foreach (double f in new[] { 0.25, 0.5, 0.75 })
        {
            double want = f * total, walked = 0;
            for (int i = 1; i < run.Count; i++)
            {
                double seg = Length(run[i - 1], run[i]);
                if (walked + seg < want) { walked += seg; continue; }

                double t  = seg > 0 ? (want - walked) / seg : 0;
                double px = run[i - 1].X + t * (run[i].X - run[i - 1].X);
                double py = run[i - 1].Y + t * (run[i].Y - run[i - 1].Y);
                double tx = Math.Abs(run[i].X - run[i - 1].X), ty = Math.Abs(run[i].Y - run[i - 1].Y);

                if (tx >= ty) { if (gradeY) attY.Add(new EdgeAttractor(py, yMax - yMin) { AlongLo = xMin, AlongHi = xMax }); }
                else          { if (gradeX) attX.Add(new EdgeAttractor(px, xMax - xMin) { AlongLo = yMin, AlongHi = yMax }); }
                break;
            }
        }

        static double Length(EmPoint a, EmPoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
    }

    private static long EstimateLineCount(double lo, double hi, List<double> hard, double h)
    {
        double span = hi - lo;
        if (!(h > 0) || double.IsInfinity(h)) return Math.Max(2, hard.Count);
        return (long)Math.Min(MaxGridCells, Math.Ceiling(span / h) + hard.Count + 2);
    }

    /// <summary>
    /// One axis's gridlines: the hard lines, with each interval between them subdivided by the
    /// cell-size field. <b>Kernel A's own marcher is reused</b>
    /// (<see cref="BoundaryMesher.PartitionFractions"/>) rather than re-written — R-mom-8 says the
    /// field formulation was deliberately written against geometry rather than against the microstrip
    /// case so that B and C could reuse it, and this is B doing so.
    ///
    /// <para>A final enforcement pass splits anything still longer than <paramref name="hMax"/>, so
    /// R-msh-3's cap holds by construction and not by the marcher's rescale step happening to be
    /// well-behaved.</para>
    /// </summary>
    /// <param name="bulkAt">M2 — the transmission-line mesh's per-axis bulk pitch FIELD, or null for
    /// the single scalar cap every mesh had before it. <b>Null is bit-identical</b>: the local
    /// function below returns <paramref name="hMax"/> unchanged, so no arithmetic differs.</param>
    /// <param name="anyGrowth">Whether ANY grading is asked for at all — the gate that switches the
    /// graded branch on. The RATE is <see cref="GradedAttractor.Growth"/>, per attractor, since
    /// ANT-2's M2; this parameter no longer carries one.</param>
    internal static double[] BuildGridLines(
        double lo, double hi,
        List<double> hard, IReadOnlyList<GradedAttractor> attractors,
        double hMax, bool anyGrowth,
        Func<double, double>? bulkAt = null)
    {
        // The bulk cap at x. With no field this IS hMax, to the bit.
        double Cap(double x) => bulkAt is null ? hMax : Math.Min(hMax, bulkAt(x));

        double span = hi - lo;
        double tol  = Math.Max(span * 1e-12, 1e-18);

        hard.Sort();
        var anchors = new List<double>();
        foreach (double v in hard)
        {
            if (v < lo - tol || v > hi + tol) continue;
            double c = Math.Clamp(v, lo, hi);
            if (anchors.Count == 0 || c - anchors[^1] > tol) anchors.Add(c);
        }
        if (anchors.Count == 0 || anchors[0] > lo + tol) anchors.Insert(0, lo);
        if (anchors[^1] < hi - tol) anchors.Add(hi);

        bool graded = anyGrowth && attractors.Count > 0;
        IReadOnlyList<GradedAttractor> atts = graded ? attractors : [];

        var lines = new List<double> { anchors[0] };
        for (int k = 0; k + 1 < anchors.Count; k++)
        {
            double a = anchors[k], b = anchors[k + 1];
            double len = b - a;
            if (len <= tol) continue;

            // THE CELL FLOOR IS THE FIELD'S OWN INTEGRAL, ∫dx/h(x), NOT len ÷ the finest h IN IT.
            //
            // This floor exists so an interval the marcher under-fills is still subdivided finely
            // enough to honour the cap, and it is applied by DISCARDING the marched partition for a
            // uniform one. With a constant cap len/hMax IS that integral and the two readings agree.
            // With a FIELD they do not, and taking the finest value is catastrophic: on the owner's
            // connector cutout it read the 92 µm pin next to a 476 µm bulk, demanded 65 cells where
            // the field asked for 20, threw the graded partition away and re-subdivided the whole
            // interval uniformly at 92 µm — which is exactly the mesh the setting was turned on to
            // avoid. The integral is what the field actually asks for.
            int minCells;
            if (bulkAt is null)
            {
                minCells = double.IsInfinity(hMax) || !(hMax > 0)
                    ? 1
                    : Math.Max(1, (int)Math.Ceiling(len / hMax - 1e-9));
            }
            else
            {
                // WITH A FIELD THERE IS NO FLOOR AT ALL, and that is deliberate. The floor's job is
                // to guarantee the cap when the marcher under-fills an interval, and it does that by
                // DISCARDING the marched partition for a uniform one — which throws the field away.
                // Any single number computed from a varying field is wrong somewhere: the finest
                // value re-subdivides the whole interval at the narrowest neck (measured on the
                // owner's cutout: 65 cells where the field asked for 20), and the field's integral
                // over-counts whenever the marcher legitimately places fewer. The enforcement pass
                // below already guarantees the cap cell by cell against the field's own value at
                // each cell, which is the guarantee this floor exists to provide — so the floor is
                // redundant here rather than merely awkward.
                minCells = 1;
            }

            if (!graded)
            {
                for (int i = 1; i <= minCells; i++) lines.Add(a + len * i / minCells);
                continue;
            }

            var fr = PartitionGraded(a, len, atts, hMax, minCells, bulkAt);
            foreach (double f in fr) lines.Add(a + len * f);
        }

        // Enforcement: nothing longer than the cap survives, whatever the marcher's rescale did.
        // With a field the cap is read at the cell's own midpoint, which is the only place a single
        // number can honestly describe a cell.
        if (hMax > 0 && !double.IsInfinity(hMax))
        {
            var final = new List<double> { lines[0] };
            for (int i = 1; i < lines.Count; i++)
            {
                double a = final[^1], b = lines[i];
                double len = b - a;
                if (len <= tol) continue;
                double cap = bulkAt is null ? hMax : Cap(0.5 * (a + b));
                int n = !(cap > 0) ? 1 : Math.Max(1, (int)Math.Ceiling(len / cap - 1e-9));
                for (int k = 1; k <= n; k++) final.Add(a + len * k / n);
            }
            lines = final;
        }

        // Guarantee monotone, strictly increasing, and exactly on the ends.
        var outLines = new List<double> { lo };
        foreach (double v in lines)
            if (v - outLines[^1] > tol && v < hi - tol) outLines.Add(v);
        outLines.Add(hi);
        return [.. outLines];
    }

    /// <summary>
    /// <b>M0 — the graded marcher, and the reason it is not
    /// <see cref="BoundaryMesher.PartitionFractions"/>.</b> Same field, same rescale, same
    /// <paramref name="minCells"/> floor; the one difference is how the step is chosen, and that
    /// difference was worth ~2.3× the grid lines on a long thin trace.
    ///
    /// <para><b>The defect it replaces.</b> Kernel A's marcher takes a HALF-STEP LOOK-AHEAD,
    /// <c>s = min(h(x), h(x + s/2))</c>, with the look-ahead clamped to the end of the interval. The
    /// far end of an interval is very often an attractor — a conductor edge is both a hard gridline
    /// and an edge-mesh attractor — and the size field AT an attractor is <c>c₀</c> by definition.
    /// So the first step whose look-ahead reaches the end reads <c>c₀</c>, and so does every step
    /// after it: the whole approach to the far edge becomes a uniform crawl at the FINEST cell size
    /// with no grading in it at all. With the derived growth ratio at or above 3 (r − 1 ≥ 2) the
    /// clamp fires from the moment the remaining distance falls below half a cell, which on a graded
    /// fan is immediately. <b>Measured, 100 µm × 50 mm FR-4 at 10 GHz, cells/λ = 20: 184 gridlines
    /// in x, of which 110 were consecutive 3 µm steps over the last 330 µm.</b> The near end graded
    /// correctly (3, 9, 27, 81, 243, bulk) because the field GROWS away from it; only the approach
    /// failed. That is also the whole of <see cref="PlanarMeshSettings.MinCellsAcrossConductor"/>'s
    /// non-monotonicity — coarsening the bulk pitch lengthens the gap the crawl has to cover.</para>
    ///
    /// <para><b>The step this takes instead, in closed form.</b> The field
    /// <c>h(x) = c₀ + g·d</c> is Lipschitz in <c>g</c>, so the largest step whose OWN far end the
    /// field still admits can be solved for rather than probed: for an attractor at distance
    /// <c>d</c> ahead, <c>s = (c₀ + g·d) / (1 + g)</c> is the s satisfying <c>s = h(x + s)</c>.
    /// Once <c>d ≤ c₀</c> that formula returns more than <c>d</c> — the step crosses the attractor —
    /// and the binding constraint becomes the field's own floor, so the branch is <c>c₀</c> there.
    /// The two agree at <c>d = c₀</c>, so the constraint is continuous and the marcher inherits the
    /// translation invariance the continuous field was chosen for (see <see cref="Mesh"/>'s
    /// growth-ratio derivation for the knife edge a discontinuity introduced last time).
    /// <b>Attractors BEHIND need no term at all</b> — stepping forward only increases their
    /// distance, so the field they impose only grows. No iteration, no look-ahead, no clamp.
    /// On the same trace: <b>184 → 79 gridlines</b>, the tail reading 714.6, 232, 77.5, 25.8, 8.6,
    /// 2.9 µm — the ratio-3 fan the design asks for, running the other way.</para>
    ///
    /// <para><b><see cref="BoundaryMesher.PartitionFractions"/> is deliberately left alone.</b> It is
    /// kernel A's cross-section mesher and every kernel-A number in <c>HISTORY.md</c> was taken on
    /// it; this is kernel B's own, and only kernel B's numbers move.</para>
    /// </summary>
    /// <param name="a">Absolute coordinate of the interval's start — the attractors are absolute,
    /// so the walk must be too, or a translated copy of the same artwork meshes differently.</param>
    /// <returns>Cumulative fractions in (0, 1], last element exactly 1 — the same contract
    /// <see cref="BoundaryMesher.PartitionFractions"/> returns.</returns>
    internal static double[] PartitionGraded(
        double a, double length, IReadOnlyList<GradedAttractor> attractors,
        double hMax, int minCells,
        Func<double, double>? bulkAt = null)
    {
        var xs = new List<double>();
        double x = 0;
        int guard = 0;
        while (x < length && guard++ < 20_000)
        {
            double cap = bulkAt is null ? hMax : Math.Min(hMax, bulkAt(a + x));
            double s = SizeAt(a + x, attractors, cap);
            for (int i = 0; i < attractors.Count; i++)
            {
                double c0 = attractors[i].C0;
                double g  = attractors[i].Growth;
                double d  = attractors[i].Coord - (a + x);
                if (d <= 0) continue;
                double cand = d <= c0 ? c0 : (c0 + g * d) / (1.0 + g);
                if (cand < s) s = cand;
            }
            if (!(s > 0)) break;
            x += s;
            xs.Add(x);
        }
        if (xs.Count == 0) xs.Add(length);

        double last = xs[^1];
        if (last > 0)
            for (int i = 0; i < xs.Count; i++) xs[i] = xs[i] * length / last;

        if (xs.Count < minCells)
        {
            xs.Clear();
            for (int i = 1; i <= minCells; i++) xs.Add(length * i / minCells);
        }

        var fr = new double[xs.Count];
        for (int i = 0; i < fr.Length; i++) fr[i] = xs[i] / length;
        fr[^1] = 1.0;
        return fr;
    }

    /// <summary>
    /// R-mom-8's field, verbatim: h(x) = min over attractors of [c₀ + (r−1)|x − a|], clamped to
    /// h_max. That linear form <i>is</i> the geometric progression — cell k starts at
    /// d_k = c₀(rᵏ−1)/(r−1) and has size c₀rᵏ = c₀ + (r−1)d_k — and stating it as a field rather than
    /// as a per-end loop is what makes it compose over any number of attractors and both-ended
    /// intervals. <b>It is CONTINUOUS, and that matters</b>: see the growth-ratio derivation in
    /// <see cref="Mesh"/> for the knife edge a hard cutoff introduced instead.
    /// </summary>
    private static double SizeAt(double x, IReadOnlyList<GradedAttractor> attractors, double hMax)
    {
        double best = double.IsInfinity(hMax) ? double.MaxValue : hMax;
        for (int i = 0; i < attractors.Count; i++)
        {
            double h = attractors[i].C0 + attractors[i].Growth * Math.Abs(x - attractors[i].Coord);
            if (h < best) best = h;
        }
        return Math.Max(best, 1e-18);
    }

    /// <summary>
    /// The growth ratio r for which c₀·r^<paramref name="edgeCells"/> = <paramref name="hMax"/>, so
    /// the graded run reaches the bulk cell size in exactly the requested number of cells. Clamped to
    /// keep it near §10.5's own "~1.5–2": below 1.2 the grading barely grades, above 3 it jumps.
    /// Returns 0 when there is no grading to do, which is what switches the field off.
    /// </summary>
    /// <summary>Bounds on the derived grading ratio. Below the floor the ramp is so gentle it is not
    /// grading at all; above the ceiling it jumps from the edge cell to the bulk in one step, which is
    /// the discontinuity grading exists to remove.</summary>
    public const double MinGrowthRatio = 1.2;
    public const double MaxGrowthRatio = 3.0;

    private static double GrowthRatioFor(double c0, double hMax, int edgeCells)
    {
        if (!(c0 > 0) || edgeCells <= 0 || !(hMax > c0)) return 0.0;
        return Math.Clamp(Math.Pow(hMax / c0, 1.0 / edgeCells), MinGrowthRatio, MaxGrowthRatio);
    }

    /// <summary>
    /// How many cells the ramp from <paramref name="c0"/> actually takes to reach the bulk size at
    /// the REALISED <paramref name="ratio"/> — which is the requested count only while the clamp in
    /// <see cref="GrowthRatioFor"/> is not binding. Zero when nothing is being graded.
    /// </summary>
    public static int EffectiveEdgeCells(double c0, double hMax, double ratio)
    {
        if (!(c0 > 0) || !(hMax > c0) || !(ratio > 1.0)) return 0;
        return Math.Max(1, (int)Math.Round(Math.Log(hMax / c0) / Math.Log(ratio)));
    }

    // ── PMS-4: rooftops on the local grid ─────────────────────────────────────────────────────

    /// <summary>
    /// <b>D-pms4-4 / D-pms4-5 — one rooftop per face SEGMENT</b>: a maximal run of positions along a shared gridline with
    /// the same cell on each side. Emitted at the segment's low end, scanning positions in (IY, IX) order, X face before
    /// Y face — integers throughout, and exactly the tensor grid's own order when every block is 1 × 1 (each run is then
    /// one position long and the merged-cell membership set is today's). A segment shorter than either cell's face is a
    /// refinement step and carries its span (<see cref="PlanarBasis.SegmentLo"/>); a whole-face rooftop carries none.
    /// </summary>
    private static void LocalGridRooftops(int li, int[] cellAt, List<PlanarCell> cells, double[] gx, double[] gy,
                                          int nx, int ny, bool merged, ConformalCounts conformal, List<PlanarBasis> bases)
    {
        var seen = merged ? new HashSet<(int, int, int)>() : null;   // membership only, never iterated (R-msh-2)
        for (int iy = 0; iy < ny; iy++)
            for (int ix = 0; ix < nx; ix++)
            {
                int p = iy * nx + ix;
                int a = cellAt[p];
                if (a < 0) continue;

                if (ix + 1 < nx && cellAt[p + 1] is var bx && bx >= 0 && bx != a
                    && !(iy > 0 && cellAt[p - nx] == a && cellAt[p - nx + 1] == bx)
                    && (seen is null || seen.Add((Math.Min(a, bx), Math.Max(a, bx), 0))))
                {
                    int k = iy + 1;
                    while (k < ny && cellAt[k * nx + ix] == a && cellAt[k * nx + ix + 1] == bx) k++;
                    if (FaceCarriesABasis(cells[a], cells[bx], PlanarBasisDirection.X, gx[ix + 1], conformal))
                    {
                        var ca = cells[a]; var cb = cells[bx];
                        bool step = k - iy < ca.IY1 - ca.IY || k - iy < cb.IY1 - cb.IY;
                        bases.Add(step
                            ? new PlanarBasis(li, a, bx, PlanarBasisDirection.X) { SegmentLo = iy, SegmentHi = k }
                            : new PlanarBasis(li, a, bx, PlanarBasisDirection.X));
                    }
                }
                if (iy + 1 < ny && cellAt[p + nx] is var by && by >= 0 && by != a
                    && !(ix > 0 && cellAt[p - 1] == a && cellAt[p - 1 + nx] == by)
                    && (seen is null || seen.Add((Math.Min(a, by), Math.Max(a, by), 1))))
                {
                    int k = ix + 1;
                    while (k < nx && cellAt[iy * nx + k] == a && cellAt[(iy + 1) * nx + k] == by) k++;
                    if (FaceCarriesABasis(cells[a], cells[by], PlanarBasisDirection.Y, gy[iy + 1], conformal))
                    {
                        var ca = cells[a]; var cb = cells[by];
                        bool step = k - ix < ca.IX1 - ca.IX || k - ix < cb.IX1 - cb.IX;
                        bases.Add(step
                            ? new PlanarBasis(li, a, by, PlanarBasisDirection.Y) { SegmentLo = ix, SegmentHi = k }
                            : new PlanarBasis(li, a, by, PlanarBasisDirection.Y));
                    }
                }
            }
    }

    /// <summary>PMS-4 — faces meeting more than one neighbour: one per (cell, side) that carries a step rooftop.</summary>
    private static int RefinementSteps(PlanarMesh mesh)
    {
        var faces = new HashSet<(int Cell, int Side)>();   // counted, never iterated
        foreach (var b in mesh.Bases)
        {
            if (!b.IsSegment) continue;
            var ca = mesh.Cells[b.CellA]; var cb = mesh.Cells[b.CellB];
            int len = b.SegmentHi - b.SegmentLo;
            bool x = b.Direction == PlanarBasisDirection.X;
            if ((x ? ca.IY1 - ca.IY : ca.IX1 - ca.IX) > len) faces.Add((b.CellA, x ? 0 : 1));
            if ((x ? cb.IY1 - cb.IY : cb.IX1 - cb.IX) > len) faces.Add((b.CellB, x ? 2 : 3));
        }
        return faces.Count;
    }

    // ── Metrics ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The fewest cells in any contiguous run along a grid row or column — R-msh-4 measured on the
    /// mesh that was actually produced rather than on the geometry it came from.
    /// </summary>
    private static int MinCellsAcrossRun(PlanarMesh mesh, int nx, int ny, int layerCount)
    {
        if (mesh.Cells.Count == 0) return 0;

        int best = int.MaxValue;
        for (int li = 0; li < layerCount; li++)
        {
            var present = new bool[nx * ny];
            foreach (var c in mesh.Cells)
                if (c.LayerIndex == li && !c.IsBand) present[c.IY * nx + c.IX] = true;

            for (int iy = 0; iy < ny; iy++)
            {
                int run = 0;
                for (int ix = 0; ix <= nx; ix++)
                {
                    bool on = ix < nx && present[iy * nx + ix];
                    if (on) run++;
                    else { if (run > 0) best = Math.Min(best, run); run = 0; }
                }
            }
            for (int ix = 0; ix < nx; ix++)
            {
                int run = 0;
                for (int iy = 0; iy <= ny; iy++)
                {
                    bool on = iy < ny && present[iy * nx + ix];
                    if (on) run++;
                    else { if (run > 0) best = Math.Min(best, run); run = 0; }
                }
            }
        }
        return best == int.MaxValue ? 0 : best;
    }

    /// <summary>PMS-4 — <see cref="MinCellsAcrossRun"/> on the local grid: the fewest CELLS (blocks) in any contiguous
    /// run of metal along a grid row or column, a block counted once however many positions it spans.</summary>
    private static int MinBlocksAcrossRun(int[][] cellAtPerLayer, int nx, int ny)
    {
        int best = int.MaxValue;
        foreach (var at in cellAtPerLayer)
        {
            for (int iy = 0; iy < ny; iy++)
            {
                int run = 0, prev = -1;
                for (int ix = 0; ix <= nx; ix++)
                {
                    int c = ix < nx ? at[iy * nx + ix] : -1;
                    if (c >= 0) { if (c != prev) run++; }
                    else if (run > 0) { best = Math.Min(best, run); run = 0; }
                    prev = c;
                }
            }
            for (int ix = 0; ix < nx; ix++)
            {
                int run = 0, prev = -1;
                for (int iy = 0; iy <= ny; iy++)
                {
                    int c = iy < ny ? at[iy * nx + ix] : -1;
                    if (c >= 0) { if (c != prev) run++; }
                    else if (run > 0) { best = Math.Min(best, run); run = 0; }
                    prev = c;
                }
            }
        }
        return best == int.MaxValue ? 0 : best;
    }

    // ── Degenerate reports ────────────────────────────────────────────────────────────────────

    private static PlanarMeshReport Empty(
        List<string> layerNames, double meshFreqHz, double lambdaG, double hWave, List<EmFinding> notes)
        => new(new PlanarMesh([], [], layerNames, [], []),
               0, 0, new int[layerNames.Count], new int[layerNames.Count],
               0, 0, 0, 0, meshFreqHz, lambdaG, hWave, 0, 0, 0,
               PlanarBudgetVerdict.Ok, null, EmFindings.Texts(notes), Findings: notes);

    private static PlanarMeshReport Refused(
        List<string> layerNames, double meshFreqHz, double lambdaG, double hWave,
        double narrowest, double edgeRef, int staircased, List<EmFinding> notes, string refusal)
        => new(new PlanarMesh([], [], layerNames, [], []),
               0, 0, new int[layerNames.Count], new int[layerNames.Count],
               0, 0, 0, narrowest, meshFreqHz, lambdaG, hWave, edgeRef, staircased, 0,
               PlanarBudgetVerdict.Refused, refusal, EmFindings.Texts(notes), Findings: notes);

    // ── Formatting ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Formats a DISTANCE for a message a user reads. <c>null</c> everywhere below means SI
    /// engineering notation (<see cref="Eng"/> plus a bare "m") — the shipped behaviour before this
    /// existed, and what a headless run (no <c>.clay</c>, no display unit) still gets. A UI caller
    /// with a layout open supplies one that reads in the layout's own display unit instead (owner
    /// request, 2026-08-15). <b>A plain delegate over a double, never a UI type</b> — <c>src/Ui</c>'s
    /// <c>LayoutUnits</c> cannot be referenced from here, so the conversion is built on the other
    /// side of the firewall and handed down as this.
    /// </summary>
    public delegate string PlanarLengthFormat(double metres);

    /// <summary>The default <see cref="PlanarLengthFormat"/> — every call site below falls back to
    /// this when handed <c>null</c>, so passing no formatter reproduces the exact pre-2026-08-15
    /// text.</summary>
    internal static string DefaultLengthFormat(double metres) => Eng(metres) + "m";

    /// <summary>Engineering notation for a note. The report carries raw doubles; this is only ever
    /// used inside a note string.</summary>
    internal static string Eng(double v)
    {
        if (double.IsInfinity(v) || double.IsNaN(v) || v == 0) return v.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
        double a = Math.Abs(v);
        (double scale, string suffix) =
            a >= 1e9  ? (1e9,  "G") :
            a >= 1e6  ? (1e6,  "M") :
            a >= 1e3  ? (1e3,  "k") :
            a >= 1    ? (1.0,  "")  :
            a >= 1e-3 ? (1e-3, "m") :
            a >= 1e-6 ? (1e-6, "µ") :
                        (1e-9, "n");
        return (v / scale).ToString("G4", System.Globalization.CultureInfo.InvariantCulture) + " " + suffix;
    }
}

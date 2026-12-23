// L8e — kernel B's own entry point, and D4's "no new result type" for the fifth phase running.
//
// D1 — THIS DOES NOT IMPLEMENT IEmKernel, AND THAT IS THE DECISION, NOT AN OMISSION. IEmKernel takes
// an EmProblem (a cross-section) and an EmMeshSettings (kernel A's six boundary-mesh controls);
// kernel B takes a PlanarProblem (a plan view), a PlanarMeshSettings (D3's three surface controls)
// and a PORT LIST, which kernel A does not have because for a uniform cross-section the two ports
// ARE the two ends of the line by construction (R-mom-15). Widening IEmKernel to cover both would
// mean either the base class L8b's D1 rejected or nullable fields threaded through every call site.
// What the two share is the OUTPUT, and EmKernelRegistry.EmKernelOutcome is where that is stated.
//
// R-res-6 — NO NEW RESULT TYPE. A planar run produces the same DataSet shape kernel A's does: an S
// cube plus a per-port Z0 cube, through DataSetBuilder.FromSnp, written by the existing EmRunService
// path to the existing predictable .snp location. What is ADDED is one group of diagnostics — γ, Z_c,
// ε_eff per port and L8d's own de-embedding residuals — under its own name so nothing collides with
// the "tline" group's meaning. The eight tline scalars are what make a wrong kernel-A answer
// diagnosable (R-em-18's own words); this group plays exactly the same role for kernel B, and must
// not be filtered out on the way to Data Display either.
//
// R-res-15 / R-em-21 — NO PHYSICS HERE. Every number this file puts in a cube came out of
// PlanarSolve, PlanarCalibration or PlanarDeembed. The one derived quantity is ε_eff, and it is
// GammaResult.EffectivePermittivity's own method, called rather than re-derived.

using System.Numerics;
using NumFlat;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Engine.Mom;

/// <summary>What a planar solve produced: the house-convention <see cref="DataSet"/>, plus the
/// engine objects behind it so a caller (or a test) can look at the mesh and the calibration without
/// re-deriving anything from the cubes.</summary>
public sealed record PlanarKernelResult(
    DataSet                              Data,
    PlanarMeshReport                     MeshReport,
    PlanarSolveResult                    Solve,
    IReadOnlyList<PlanarPortResolution>  Ports,
    /// <summary>EM-SEV R-emsev-1: every sentence this run produced, each carrying whether it changed
    /// what was solved. Stored; <see cref="Notes"/> is a view of it.</summary>
    IReadOnlyList<EmFinding>             Findings,
    /// <summary>D5's heat map, for the one port and one frequency the solve was asked to keep
    /// currents for. Null when none was requested or the sweep produced none.</summary>
    PlanarCurrentDensityMap?             CurrentDensity = null)
{
    /// <summary>Every finding's text, class discarded — DERIVED, so it cannot drift from
    /// <see cref="Findings"/>.</summary>
    public IReadOnlyList<string> Notes => EmFindings.Texts(Findings);

    /// <summary>Just the findings that say the answer is not what was drawn.</summary>
    public IReadOnlyList<string> Warnings => EmFindings.WarningTexts(Findings);
}

/// <summary>
/// Kernel B — the full-wave planar (MoM) solve on one grounded slab (§10.3, phase L8).
///
/// <para>Everything numerical already exists: L8a's Green's function, L8b's mesher, L8c's fill and
/// L8d's ports and de-embedding. This is the seam that turns them into the house result convention,
/// and it is deliberately thin.</para>
/// </summary>
public sealed class PlanarKernel
{
    /// <summary>Worded once so the registry, the panel and the notes cannot drift.
    /// <b>No "kernel B" (owner request, 2026-08-09)</b> — see <see cref="QuasiStaticKernel.KernelName"/>.</summary>
    public const string KernelName = "Full-wave planar";

    /// <summary>
    /// <b>The PHYSICS this kernel solves, as a token stamped into every <c>.snp</c> it writes.</b>
    /// It exists because a provenance hash answers "did the DOCUMENT change" and cannot answer "did
    /// the SOLVER change" — and the conductor-loss series changed the solver by more than any edit a
    /// user could make to the document.
    ///
    /// <para>Before it, an <c>.snp</c> written when kernel B's metal was a perfect conductor hashed
    /// to exactly what the same design hashes to today (σ and thickness have been in
    /// <c>EmSnpProvenance.GeometryHash</c> since L9d — they simply were not read by the fill), so it
    /// went on reading as CURRENT while carrying numbers taken with 92-99% of the MMIC starter's
    /// loss missing. The ground plane's own metal is the same story one surface over.</para>
    ///
    /// <para><b>Bump it whenever a change moves a published s-parameter for an unchanged document</b>
    /// — a new loss mechanism, a default that flips, a formulation replaced — and NOT for a
    /// performance change, a refactor or a refusal's wording, which are exactly the changes that
    /// must not invalidate anyone's cache. The date is the ship date of the change that last moved
    /// it, so a stamped file says in plain text which physics wrote it.</para>
    ///
    /// <para>Kernel A has no such token: nothing in this series touched it, and giving it one would
    /// mark every cross-section <c>.snp</c> stale to record nothing.</para>
    /// </summary>
    // LFE (2026-10-14): the shipped edge port now returns through the ground plane (EmSetup's
    // default EdgePortReturn), which moves every de-embedded planar answer — at the bottom of a band
    // by a great deal. The engine's own default stays SeriesGap, so engine-level numbers did not move.
    // P13 (2026-12-22): below the quasi-static crossover a port's γ carries the metal's internal inductance, and the
    // crossover itself is a third of what it was, so every de-embedded answer below the old one moves.
    // Later the same day: the potential near a film beside a second thin region, thick metal's walls beside one, and what closes a
    // current on a band's strips. A capacitor's or a curved coil's answer moves.
    public const string ModelRevision = "film-potential-2026-12-22";

    /// <summary>The diagnostics group D4 adds. <b>Not "tline"</b> — kernel A's eight scalars are
    /// per-unit-length properties of a uniform line, and a planar structure has none; overloading the
    /// name would make a Data Display trace mean two different things depending on which kernel
    /// happened to run.</summary>
    public const string DiagnosticsGroup = "planar";

    public string Name => KernelName;

    /// <summary>
    /// <b>L9d/M5 — <see cref="EmCapabilities.LayeredWithVias"/> is finally declared, and only now.</b>
    ///
    /// <para>The flag has existed since L6 and was read by nothing. L9c deliberately still did not
    /// set it, and said why: the mesh, the basis and the kernel existed but nothing could SOLVE a
    /// two-level structure, so declaring it would have been the advance-refusal mistake in reverse.
    /// After L9d there is a solve, ports on a level, and de-embedding against single-level standards,
    /// so it is declared — and what it means is stated here rather than left to be inferred:
    /// <b>N conductor levels on an arbitrary stratified medium, with vias carrying z-directed current
    /// between adjacent levels.</b> Its own limits (the midpoint rule's kℓ ≤ 0.05, G_A^zz's
    /// ρ/λ ≤ 0.1, single-level calibration standards on the slab's own top surface) are refusals on
    /// this kernel, not qualifications on the flag.</para>
    /// </summary>
    public EmCapabilities Capabilities => EmCapabilities.Planar | EmCapabilities.LayeredWithVias;

    /// <summary>
    /// R-mom-17's shape, for the problem-level refusals kernel B can see from a
    /// <see cref="PlanarProblem"/> alone. The GEOMETRIC refusals — no ground plane at all, artwork on
    /// a layer the technology does not describe — are the Ui-side <c>PlanarExtractor</c>'s and are
    /// worded there; this is the split §10.3.4 already describes for kernel A, applied unchanged.
    /// </summary>
    /// <param name="lengthFormat">How a refusal spells a LENGTH. Null is SI engineering notation
    /// (<see cref="SurfaceMesher.DefaultLengthFormat"/>); a caller with a layout open passes that
    /// layout's own display unit, the same rule every other EM message follows. See
    /// <see cref="PlanarLevels.CanRepresentVias"/>' own parameter for why this exists.</param>
    public EmSuitability CanSolve(PlanarProblem problem,
                                  SurfaceMesher.PlanarLengthFormat? lengthFormat = null)
    {
        ArgumentNullException.ThrowIfNull(problem);

        if (problem.Layers.Count == 0)
            return EmSuitability.No("This problem has no conductor layers; there is nothing to solve.");

        if (problem.PolygonCount == 0)
            return EmSuitability.No(
                "The conductor layer encloses no filled region, so there is no metal to mesh. A " +
                "planar solver needs areas, not centrelines or markers.");

        // L9c's own three earned refusals on the problem TYPE: a level off every interface, levels
        // out of order, a via skipping a level. Asked here rather than restated.
        var own = problem.CanSolve();
        if (!own.Ok) return own;

        if (!problem.RequiresGeneralKernel)
        {
            // L8's shipped path, unchanged: one level on the slab's own top surface.
            var host = GroundedSlab.CanHost(1, problem.Slab.HeightM, problem.Slab.HeightM);
            return host.Ok
                ? EmSuitability.Yes
                : EmSuitability.No(host.Reason ?? "This stackup is not one the full-wave planar analysis supports.");
        }

        // ── The general path's own structural limits ──────────────────────────────────────────────
        var fit = Dcim.CanFit(problem.EffectiveStack);
        if (!fit.Ok) return fit;

        if (problem.MaxFrequencyHz > 0)
        {
            var midpoint = MidpointRuleVerdict(problem, problem.MaxFrequencyHz, lengthFormat);
            if (!midpoint.Ok) return midpoint;
        }

        // PSV-3 — a via may cross any number of dielectric interfaces: the fill splits its z-integral
        // at each one (ViaZIntegral.SubSpans / SplitTerms), with the direct term transmitted across
        // an interface taken out in closed form as the same-region one is. The basis is one uniform
        // current and its charge is its two end pulses, whatever the via crosses.
        return EmSuitability.Yes;
    }

    /// <summary>
    /// R-via-6's refusal, asked at whatever the top of the sweep actually is. The wavenumber is taken
    /// in the fastest-slowing medium anywhere in the stack — the same rule R-msh-3 uses for the mesh —
    /// because that is the shortest wavelength any part of the via can see.
    /// </summary>
    private static EmSuitability MidpointRuleVerdict(
        PlanarProblem problem, double fHiHz, SurfaceMesher.PlanarLengthFormat? lengthFormat = null)
    {
        // A GROUND via needs only ONE meshed level, so the two-level guard below is not the right
        // question for it: its span is the plane up to its own metal.
        bool ground = false;
        foreach (var v in problem.ViaList) if (v.ToGround) { ground = true; break; }
        if (problem.ViaList.Count == 0 || (problem.Layers.Count < 2 && !ground))
            return EmSuitability.Yes;
        double lambdaG = problem.MaxFrequencyHz > 0 && fHiHz == problem.MaxFrequencyHz
            ? problem.GuidedWavelengthM
            : (problem with { MaxFrequencyHz = fHiHz }).GuidedWavelengthM;
        if (double.IsInfinity(lambdaG) || !(lambdaG > 0)) return EmSuitability.Yes;
        // L9e's GEOMETRIC arm (and with it NarrowestViaFootprint) is gone: the z-integral it bounded
        // is resolved, and the ℓ/w curve it was measured on is flat. What is left is electrical and
        // is about the BASIS — see PlanarLevels.CanRepresentVias.
        return PlanarLevels.From(problem).CanRepresentVias(2.0 * Math.PI / lambdaG, ground, fHiHz,
                                                           lengthFormat);
    }

    /// <summary>The pre-solve mesh and R17's verdict — §10.5's "report the unknown count before
    /// solving", which is L8b's own product and is simply forwarded.</summary>
    /// <param name="accelerated">brief-em-aim-ceiling.md — whether the accelerated solve will be used,
    /// so the verdict is judged against the right ceiling. See <see cref="SurfaceMesher.Mesh"/>'s own
    /// parameter of the same name.</param>
    /// <param name="lengthFormat">Owner request, 2026-08-15 — see <see cref="SurfaceMesher.Mesh"/>'s
    /// own parameter of the same name.</param>
    /// <param name="ports">M2 — read only by <see cref="PlanarMeshSettings.TransmissionLineMesh"/>,
    /// and only to CHECK the direction the metal gave. <b>Optional, and it must stay optional</b>:
    /// the EM panel calls this before any port has resolved, and a pre-solve unknown count that
    /// disagreed with the run's would be exactly the defect P12 fixed in the ceiling.</param>
    /// <param name="leads">M4/R-pcal7-2 — the uniform feed this run GREW, so a ceiling refusal can
    /// say that part of the mesh is not the user's own artwork. Optional for the same reason
    /// <paramref name="ports"/> is: the panel asks for a count before anything has been grown, and
    /// the leads change no gridline the mesher would otherwise have laid down.</param>
    public PlanarMeshReport Mesh(PlanarProblem problem, PlanarMeshSettings settings,
                                RunControl? control = null, bool accelerated = false,
                                SurfaceMesher.PlanarLengthFormat? lengthFormat = null,
                                IReadOnlyList<PlanarPort>? ports = null,
                                IReadOnlyList<PlanarFeedLead>? leads = null,
                                bool aimOn = false)
        => SurfaceMesher.Mesh(problem, settings, PlanarEdgeReference.LocalConductorWidth, control,
                              accelerated: accelerated, lengthFormat: lengthFormat, ports: ports,
                              leads: leads, aimOn: aimOn);

    /// <summary>
    /// Mesh → resolve ports → sweep → <see cref="DataSet"/>.
    ///
    /// <para>Throws with the engine's own wording on a refused port or an over-budget mesh; the Ui
    /// run path catches and reports, exactly as it already does for kernel A.</para>
    /// </summary>
    /// <para><b>Calibrations are shared only where <see cref="PlanarPortCalibrator.SameCrossSection"/>
    /// says they may be</b>, which <see cref="PlanarSolve"/> already decides port by port. Sharing one
    /// across two DIFFERENT feed cross-sections is the trap L8d's own D4 exists for — it moved a
    /// supposedly invariant answer by 1.8e-1 — so nothing here shares one on its own initiative.</para>
    /// <param name="lengthFormat">Owner request, 2026-08-15 — every distance any message from this
    /// run quotes goes through this. See <see cref="SurfaceMesher.Mesh"/>'s own parameter of the same
    /// name.</param>
    public PlanarKernelResult Solve(
        PlanarProblem              problem,
        PlanarMeshSettings         meshSettings,
        IReadOnlyList<PlanarPort>  ports,
        IReadOnlyList<double>      freqsHz,
        PlanarSolveSettings?       settings = null,
        CancellationToken          ct       = default,
        RunControl?                control  = null,
        SurfaceMesher.PlanarLengthFormat? lengthFormat = null)
    {
        // ── PMS-7 — THE LOCAL GRID STEPS ASIDE WHERE A PORT'S CALIBRATION NEEDS THE SHARED GRID ─────────────────
        //
        // A passive neighbour in a standard (PCAL3) and a coupled-port group (PCAL4) read the metal beside a feed
        // gridline by gridline, which a block mesh does not have (PlanarPorts.LocalGridProfileDecline). With the local
        // grid ON by default in the product, a setup that calibrated that way would otherwise be refused by the
        // clearance rule it never met before; instead it is solved once more on the shared grid, and said so.
        // The clearance check runs at setup, before any fill, so the first attempt costs a mesh and a port resolution.
        try
        {
            return SolveOnce(problem, meshSettings, ports, freqsHz, settings, ct, control, lengthFormat);
        }
        catch (PlanarFeedClearanceRefusedException ex)
            when (meshSettings.LocalGrid && ex.Message.Contains(PlanarPorts.LocalGridDeclineMarker, StringComparison.Ordinal))
        {
            // Through Solve, not SolveOnce: on the shared grid the band may still meet the window (PCM-6, below).
            var shared = Solve(problem, meshSettings with { LocalGrid = false }, ports, freqsHz, settings, ct, control,
                               lengthFormat);
            return shared with
            {
                Findings = [EmFinding.Note(LocalGridSteppedAsideNote), .. shared.Findings],
            };
        }
        // PCM-6 R-pcm6-7 — the same step aside for the conforming band: a profile or group read gridline by gridline beside
        // a feed cannot read the band's elements, so the run is meshed with the staircase and says so, first.
        // Any feed-clearance refusal of a band run, not only one carrying the band's decline: the profile probe reads the
        // metal beside a feed gridline by gridline, so band metal along a neighbour's end run reads as the neighbour ENDING,
        // which declines the profile without the band's words (Schiffman, PCM-6). A genuine clearance breach is refused by
        // the staircase run too, with its own sentence.
        catch (PlanarFeedClearanceRefusedException)
            when (meshSettings.BoundaryCells == PlanarBoundaryCells.Band)
        {
            var stair = Solve(problem, meshSettings with { BoundaryCells = PlanarBoundaryCells.Staircase }, ports, freqsHz,
                              settings, ct, control, lengthFormat);
            return stair with { Findings = [EmFinding.Note(BandSteppedAsideNote), .. stair.Findings] };
        }
    }

    /// <summary>PCM-6 — the note a run carries when the band stepped aside for a port's calibration.</summary>
    public const string BandSteppedAsideNote =
        "This run is meshed with the staircase rather than the conforming band: a port's calibration takes in a " +
        "neighbouring conductor or a coupled port, which reads the metal beside the feed gridline by gridline, and the " +
        "band reaches that window.";

    /// <summary>PMS-7 — the note a run carries when the local grid stepped aside for a port's calibration.</summary>
    public const string LocalGridSteppedAsideNote =
        "This run is meshed on the shared grid rather than the local grid: a port's calibration takes in a neighbouring " +
        "conductor or a coupled port, which reads the metal beside the feed gridline by gridline.";

    private PlanarKernelResult SolveOnce(
        PlanarProblem              problem,
        PlanarMeshSettings         meshSettings,
        IReadOnlyList<PlanarPort>  ports,
        IReadOnlyList<double>      freqsHz,
        PlanarSolveSettings?       settings,
        CancellationToken          ct,
        RunControl?                control,
        SurfaceMesher.PlanarLengthFormat? lengthFormat)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(freqsHz);

        if (ports.Count == 0)
            throw new InvalidOperationException(
                "A planar solve needs at least one port. Place port labels on the conductor ends in " +
                "the layout editor's Port tool, or check that they resolved onto the metal.");

        var st = settings ?? PlanarSolveSettings.Default;

        // The run's memory limit reaches every guard below the mesher through the fill settings, so a
        // standard or a context knows the run was sized on it and asked about.
        if (meshSettings.MemoryLimitBytes is { } limit)
            st = st with
            {
                Fill = (st.Fill ?? PlanarFillSettings.Default) with
                {
                    MemoryLimitBytes = limit, MemoryLimitSource = meshSettings.MemoryLimitSource,
                },
            };

        // ── R-fed-1 — grow whatever uniform feed the calibration needs, BEFORE meshing ───────────
        //
        // A port whose metal changes cross-section at the reference plane makes the error box a
        // measurement of the wrong structure, and D6's peel divides that mismatch by a₂₁² (~10⁴ at
        // 1 GHz). It is not a small error: the owner's Klopfenstein taper came back non-passive and
        // reading as an open circuit. The lead is real metal for the solve and is removed exactly
        // afterwards, so the user's reference planes stay on the user's own drawn edges — and a feed
        // that is already uniform grows nothing, which is what keeps every recorded number
        // reproducible. See PlanarFeedExtension's header.
        // ── And the path an INTERNAL port needs, by the same rule ───────────────────────────
        //
        // A port to ground needs a conductor to ground; where the artwork has none, one cell of via
        // is built for it and reported. A board that draws its own vias reaches the mesher by
        // reference, exactly as an already-uniform feed does. See PlanarGroundPath's header.
        // PCM-6 R-pcm6-7 — under Band a port's feed is on the grid (D5), and an edge port drawn on an OBLIQUE edge has no
        // grid feed to stand on: refused by name, with the edge and the remedy.
        if (meshSettings.BoundaryCells == PlanarBoundaryCells.Band)
            foreach (var port in ports)
                if (PlanarFeedExtension.ObliqueEndFace(problem, port) is var (ea, eb))
                    throw PlanarBandMesh.ObliquePortRefusal(port.Number, ea, eb, lengthFormat);

        // brief-em-port-plane-shift — asked of the artwork as drawn, before a lead or a mesh.
        var planes = PlanarPlaneShift.Check(problem, ports, st.Deembed, st.Calibration, lengthFormat);
        if (planes.Refusal is { } noPlane) throw new PlanarPlaneShiftRefusedException(noPlane);

        var (grounded, _, groundNotes) = PlanarGroundPath.Extend(problem, ports);

        var feed = PlanarFeedExtension.ExtendDetailed(grounded, ports, st.Calibration, lengthFormat);
        if (PlanarPlaneShift.DeclinedRefusal(ports, feed.NotDeembedded, lengthFormat) is { } noFeed)
            throw new PlanarPlaneShiftRefusedException(noFeed);
        var (meshed, leads, feedNotes) = (feed.Problem, feed.Leads, feed.Notes);

        // Meshing is fast next to the sweep but is not instant, and it is the first thing that
        // happens after the user presses Simulate — so it gets its own named stage rather than
        // leaving the row saying nothing until the first frequency lands.
        var report = Mesh(meshed, meshSettings, control,
                          accelerated: SurfaceMesher.UsesAcceleratedCeiling(
                              st.Fill?.Aim is not null, meshed.RequiresGeneralKernel),
                          lengthFormat: lengthFormat, ports: ports, leads: leads,
                          aimOn: st.Fill?.Aim is not null);
        if (!report.CanSolve) throw new PlanarMeshRefusedException(report);
        // PCM-6b — a band mesh solves through PlanarBandFill on every kernel and in the accelerated solve; nothing about the
        // band is refused after meshing any more (an edge port on an oblique edge still is, before it).

        ct.ThrowIfCancellationRequested();

        control?.BeginStage("resolving ports onto the mesh");
        var resolved = PlanarPorts.ResolveAll(report.Mesh, ports);

        // ── LF3 — A MESH THAT SEVERS A CONDUCTOR RE-MESHES ITSELF, CHEAPEST REMEDY FIRST ───────
        //
        // PCAL5's refusal offers two remedies and a user cannot be expected to know which. On a real
        // board the wrong one (the edge mesh) costs 4x the DUT's unknowns AND 4x every calibration
        // standard, because a standard reproduces the DUT's own gridlines verbatim; staircasing the
        // same artwork cost 2%. But staircase does not always work — on the mitred pair in
        // ConformalConductionTests only resolving the rim does — so both are tried, in cost order,
        // and the first that actually restores conduction is kept.
        //
        // This is not a quality trade. A cut cell that carries no rooftop is a MESHING artefact:
        // staircasing removes it and the edge mesh resolves it, and neither is an approximation of
        // the severed answer, which is simply wrong. If neither clears it, nothing is kept and
        // PlanarSolve.Run raises PCAL5's refusal exactly as before.
        var severedNote = (string?)null;
        {
            var severed = PlanarConductors.FindSeveredConductors(meshed, report.Mesh, resolved);
            if (severed.Count > 0)
            {
                var s0 = severed[0];
                string who = string.Join(" and ", s0.Islands.Select(
                    g => g.Count == 1 ? $"port {g[0]}" : "ports " + string.Join(", ", g)));
                int was = report.Mesh.Bases.Count;

                // The refusal's own two remedies, and both together — nothing else. Each is MESHED
                // and re-asked, and the CHEAPEST that actually restores conduction wins. Trying them
                // in a guessed order would take the edge mesh on a board where staircase alone was
                // enough, which is the expensive mistake this exists to stop; and on the mitred pair
                // in ConformalConductionTests neither alone is enough and the pair of them is.
                // Meshing is milliseconds against a fill, and this only runs on a sweep that would
                // otherwise have refused outright.
                (string What, PlanarMeshSettings Settings)[] candidates =
                [
                    ("staircased the boundary",
                     meshSettings with { BoundaryCells = PlanarBoundaryCells.Staircase }),
                    ("turned the edge mesh on", meshSettings with { EdgeMesh = true }),
                    ("staircased the boundary and turned the edge mesh on",
                     meshSettings with { BoundaryCells = PlanarBoundaryCells.Staircase,
                                         EdgeMesh = true }),
                ];

                string?           bestWhat = null;
                PlanarMeshReport? bestMesh = null;
                IReadOnlyList<PlanarPortResolution>? bestPorts = null;

                foreach (var (what, candidate) in candidates)
                {
                    if (candidate.EdgeMesh == meshSettings.EdgeMesh &&
                        candidate.BoundaryCells == meshSettings.BoundaryCells) continue;

                    PlanarMeshReport retry;
                    try
                    {
                        retry = Mesh(meshed, candidate, control,
                                     accelerated: SurfaceMesher.UsesAcceleratedCeiling(
                                         st.Fill?.Aim is not null, meshed.RequiresGeneralKernel),
                                     lengthFormat: lengthFormat, ports: ports, leads: leads,
                                     aimOn: st.Fill?.Aim is not null);
                    }
                    catch (PlanarMeshRefusedException) { continue; }
                    if (!retry.CanSolve) continue;
                    if (bestMesh is not null &&
                        retry.Mesh.Bases.Count >= bestMesh.Mesh.Bases.Count) continue;

                    var retryPorts = PlanarPorts.ResolveAll(retry.Mesh, ports);
                    if (PlanarConductors.FindSeveredConductors(meshed, retry.Mesh, retryPorts).Count > 0)
                        continue;

                    bestWhat = what; bestMesh = retry; bestPorts = retryPorts;
                }

                if (bestMesh is not null)
                {
                    severedNote =
                        $"The mesh severed '{meshed.Layers[s0.LayerIndex].Name}' between {who}, so " +
                        $"this run {bestWhat} instead (N = {bestMesh.Mesh.Bases.Count:N0} against " +
                        $"{was:N0}). A cut cell carries no rooftop where its metal reaches only one " +
                        "side of a shared edge, and across an oblique rim that can cut a conductor " +
                        "in two.";
                    report   = bestMesh;
                    resolved = bestPorts!;
                }
            }
        }

        // R-pw1-2 — a port narrower than its edge whose span-width feed could not be grown is reported at its cut.
        if (feed.NotDeembedded.Count > 0)
            resolved = [.. resolved.Select(r => feed.NotDeembedded.Contains(r.Number) ? r with { DeembedDeclined = true } : r)];

        // ── CAP-1 follow-up — A DE-EMBEDDED RUN IS JUDGED WITH ITS STANDARDS ───────────────────────
        //
        // They are solved concurrently with the structure at every point, so the memory a limit is asked
        // about is both together — the same function the pre-solve check and the panel ask.
        // Priced only when something reads the figure — a limit to judge it against, or a size check to
        // hand it to — since it meshes every standard and counts their cores, which no other caller wants.
        bool aimOn = st.Fill?.Aim is not null;
        // A sweep of 0 Hz alone is the conduction solve (LF1): no dense matrix and no calibration standard, so there is
        // nothing for a memory limit or a size check to judge.
        bool conductionOnly = freqsHz.All(f => !(f > 0));
        // PMS-1 R-pms1-2 — not when the structure's matrix alone is already past the limit: the verdict is decided, and
        // on a chip-scale grid pricing was the step that never finished.
        if (conductionOnly) { }
        else if (report.MatrixAlonePastLimit && !aimOn)
            report = PlanarRunMemory.NotPriced(report);
        else if (meshSettings.MemoryLimitBytes is not null || st.Admit is not null)
        {
            // The grid vias' weights, when the run keeps them, are held beside the cores from the first point on.
            if (!aimOn) report = report with { ViaWeightBytes = PlanarFill.ViaWeightBytes(report.Mesh, st.Fill) };
            report = PlanarRunMemory.WithStandards(
                report, PlanarRunMemory.StandardBytes(meshed, resolved, freqsHz, st, report.Mesh, control),
                meshSettings, aimOn);
        }

        control?.PlanarMeshMade?.Invoke(report);

        // D5 — the heat map rides along with the sweep the panel already pays for: default to port 1
        // at the lowest swept frequency, which is where a user starts looking. Both are selectable
        // (PlanarSolveSettings), and a caller that wants no map passes 0.
        if (st.CurrentDensityPortNumber == 0)
            st = st with { CurrentDensityPortNumber = resolved[0].Number };

        // R-via-6 at the sweep's ACTUAL top, which CanSolve can only guess at from MaxFrequencyHz.
        double fHi = 0;
        foreach (double f in freqsHz) fHi = Math.Max(fHi, f);
        var midpoint = MidpointRuleVerdict(meshed, fHi, lengthFormat);
        if (!midpoint.Ok) throw new InvalidOperationException(midpoint.Reason);

        // ── LF3 — AND A DE-EMBEDDING CEILING THE ACCELERATOR WOULD CLEAR TURNS IT ON ────────────
        //
        // Caught here because this is where the settings live. One retry, on the one signal that
        // means "recoverable"; everything the accelerator cannot fix still refuses as before. The
        // work repeated is the setup up to the first oversized standard — sub-second — against a
        // run the user would otherwise have had to start again by hand anyway.
        // The caller's own question about this run's size, once the mesh it will solve is final.
        if (st.Admit is { } admit && !conductionOnly)
        {
            bool aim = aimOn;
            var size = new PlanarRunSize(report.UnknownCount, report.CellCount, aim,
                aim ? null : report.RunResidentBytes)
            {
                StandardBytes       = aim ? 0 : report.StandardResidentBytes,
                PastMachineCeiling  = report.PastMachineLimit,
                CeilingUnknowns     = report.CeilingUnknowns,
                // EMB-4 — an accelerated run on a multi-level or via mesh is judged on the DENSE ceiling; the
                // sentence says so, says what the accelerator holds, and never quotes a ceiling of 0.
                DenseCeiling             = aim && !report.AcceleratedCeiling,
                AcceleratedResidentBytes = report.AcceleratedEstimate?.PeakBytes,
                AcceleratedLowerBound    = report.AcceleratedEstimate?.PeakIsLowerBound ?? false,
                CoreBytes                = report.CoreBytes,
            };
            if (admit(size) is { } declined) throw new PlanarRunDeclinedException(declined);
        }

        string? acceleratorNote = null;
        PlanarSolveResult sweep;
        try
        {
            sweep = PlanarSolve.Run(meshed, report.Mesh, resolved, freqsHz, st, control, leads,
                                    lengthFormat);
        }
        catch (PlanarAcceleratorWouldFitException ex)
        {
            st = st with
            {
                Fill = (st.Fill ?? PlanarFillSettings.Default) with { Aim = PlanarAimSettings.Default },
            };
            acceleratorNote =
                $"Port {ex.PortNumber}'s de-embedding standard needs {ex.StandardUnknowns:N0} " +
                $"unknowns, past the {ex.DenseCeiling:N0} a dense solve allows, so this " +
                $"run turned the ACCELERATED solve on (ceiling {SurfaceMesher.AcceleratedUnknownCeiling:N0}). " +
                "A standard reproduces the port's own gridlines and grows as the frequency falls, so " +
                "it is usually larger than the board itself.";
            sweep = PlanarSolve.Run(meshed, report.Mesh, resolved, freqsHz, st, control, leads,
                                    lengthFormat);
        }

        sweep.PlaneShiftWarnings = planes.Warnings;

        // MIM-13 item 3 — the mesher classes its own sentences; keep the class.
        var notes = new List<EmFinding>(report.AllFindings);
        notes.AddRange(planes.Findings);
        if (severedNote is not null) notes.Add(severedNote);
        if (acceleratorNote is not null) notes.Add(acceleratorNote);
        notes.AddRange(EmFindings.AsNotes(groundNotes));
        notes.AddRange(EmFindings.AsNotes(feedNotes));
        // The sweep's own findings keep their class — LevelSeparationNotes' warning rides here.
        notes.AddRange(sweep.Findings);
        notes.Add(QuasiStaticNote);

        PlanarCurrentDensityMap? density = null;
        if (sweep.CapturedCurrents is { } currents)
        {
            density = PlanarCurrentDensity.MarkDrawnMetal(
                PlanarCurrentDensity.Compute(
                    report.Mesh, currents, sweep.CapturedPortNumber, sweep.CapturedFrequencyHz),
                report.Mesh, problem, meshed);
            notes.Add(density.ScaleCaption);
        }

        return new PlanarKernelResult(
            BuildDataSet(sweep, resolved), report, sweep, resolved, notes, density);
    }

    /// <summary>
    /// D5's "selectable" half: recompute the heat map for a DIFFERENT port or frequency. This is a
    /// fresh fill + factorisation at that one point, which is what changing either genuinely costs —
    /// there is no cached matrix to re-excite, because a sweep keeps none (L8c's Tier 8 measured the
    /// matrix at 4.6 MB on §10.7's hero and 371 MB at R17's ceiling; keeping one per frequency is not
    /// a trade this kernel makes).
    /// </summary>
    /// <param name="lengthFormat">Owner request, 2026-08-15 — see <see cref="SurfaceMesher.Mesh"/>'s
    /// own parameter of the same name.</param>
    public PlanarCurrentDensityMap CurrentDensityAt(
        PlanarProblem              problem,
        PlanarMeshSettings         meshSettings,
        IReadOnlyList<PlanarPort>  ports,
        double                     fHz,
        int                        drivenPortNumber,
        PlanarSolveSettings?       settings = null,
        SurfaceMesher.PlanarLengthFormat? lengthFormat = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(ports);

        var st0 = settings ?? PlanarSolveSettings.Default;

        // R-fed-1 applies HERE TOO, and leaving it out is how a heat map ends up being a map of a
        // different structure than the sweep beside it: Solve() meshes the extended problem, so a
        // recomputed map that meshed the drawn one would disagree with the currents the sweep kept,
        // cell for cell, for no visible reason.
        var (meshed, heatLeads, _) = PlanarFeedExtension.Extend(
            PlanarGroundPath.Extend(problem, ports).Problem, ports, st0.Calibration, lengthFormat);

        var report   = Mesh(meshed, meshSettings,
                            accelerated: SurfaceMesher.UsesAcceleratedCeiling(
                                st0.Fill?.Aim is not null, meshed.RequiresGeneralKernel),
                            lengthFormat: lengthFormat, ports: ports, leads: heatLeads);
        if (!report.CanSolve) throw new PlanarMeshRefusedException(report);

        var resolved = PlanarPorts.ResolveAll(report.Mesh, ports);
        int j = -1;
        for (int i = 0; i < resolved.Count; i++)
            if (resolved[i].Number == drivenPortNumber) { j = i; break; }
        if (j < 0)
            throw new InvalidOperationException(
                $"This layout has no port {drivenPortNumber} to drive; it has " +
                string.Join(", ", resolved.Select(p => p.Number)) + ".");

        var st      = st0;
        var context = new PlanarSolveContext(
            report.Mesh, resolved, st.Fill,
            meshed.RequiresGeneralKernel ? PlanarLevels.From(meshed) : null,
            meshed.Slab.HeightM, PlanarThickProblem.For(meshed));
        var kernel  = PlanarFrequencyKernel.Fit(
            meshed, fHz, (st.Fill ?? PlanarFillSettings.Default).Order, st.Dcim);

        var solution = context.SolveAt(kernel, fHz);
        return PlanarCurrentDensity.MarkDrawnMetal(
            PlanarCurrentDensity.Compute(report.Mesh, solution.Currents[j], drivenPortNumber, fHz),
            report.Mesh, problem, meshed);
    }

    /// <summary>
    /// §0's third finding, surfaced to the user as a note rather than published as if it were
    /// dispersion. Z_c here is <c>γ/(jωC_pul)</c> with C_pul differenced between the two calibration
    /// standards, so C is held at its quasi-static value; Z_c therefore rises with frequency as
    /// √ε_eff(f). Measured against kernel A's own static value on §10.7's hero: +0.40% at 1 GHz,
    /// +2.33% at 5 GHz, +6.34% at 20 GHz (L8d Tier 5). That is the γ-and-C route's honest cost, and a
    /// dispersive C needs a field integral this kernel does not have.
    ///
    /// <para><b>§PEEL (2026-09-14) — rewritten for the person reading the run, on the owner's
    /// instruction.</b> It used to give the formula, the √ε_eff(f) scaling, the fixture the
    /// percentages were taken on and the reason a dispersive C is unavailable. A designer wants to
    /// know whether the Z_c in front of them is trustworthy and whether their s-parameters are — the
    /// rest is this doc comment's job. No block capitals, and the percentages stay because "a little
    /// high" is not something anyone can design against.</para>
    /// </summary>
    internal const string QuasiStaticNote =
        "The reported Z_c is a quasi-static estimate, so it reads slightly high as frequency rises — " +
        "by roughly 0.4% at 1 GHz, 2% at 5 GHz and 6% at 20 GHz. Your s-parameters are not affected.";

    // ── D4: the DataSet, in the house convention plus one diagnostics group ────────────────────

    private static DataSet BuildDataSet(
        PlanarSolveResult sweep, IReadOnlyList<PlanarPortResolution> ports)
    {
        int nf = sweep.Points.Count, np = ports.Count;

        var freqs = new double[nf];
        var sMats = new Mat<Complex>[nf];
        for (int i = 0; i < nf; i++)
        {
            freqs[i] = sweep.Points[i].FrequencyHz;
            sMats[i] = sweep.Points[i].S;
        }

        var z0 = new Complex[np];
        for (int p = 0; p < np; p++) z0[p] = ports[p].Z0;

        // The house convention, exactly as RlgcToSparams and SParameterEngine end (R-mom-14).
        var snp = new SNP(freqs, sMats, MatrixType.S, MatrixFormat.RI, z0[0]);
        var ds  = DataSetBuilder.FromSnp(snp);
        ds.Add("Z0", DataSetBuilder.BuildZ0Cube(z0));

        // ── The per-port diagnostics: [freq, port] ────────────────────────────────────────────
        //
        // A fresh Axis[] per cube, for the same reason RlgcToSparams gives: a DataCube keeps its
        // axes, and sharing one mutable instance across several cubes is aliasing that only bites
        // much later.
        Axis[] Ax2() =>
        [
            new Axis("freq", freqs, "Hz"),
            new Axis("port", PortNumbers(ports), ""),
        ];
        Axis[] Ax1() => [new Axis("freq", freqs, "Hz")];

        // Row-major [freq, port], flat — the shape DataCube takes, and the same indexing
        // RlgcToSparams' own [freq, mode] cubes use.
        var gamma  = new Complex[nf * np];
        var zc     = new Complex[nf * np];
        var eeff   = new double[nf * np];
        var atten  = new double[nf * np];
        var cpul   = new double[nf * np];
        var elDeg  = new double[nf * np];
        var resid  = new double[nf * np];
        var rejct  = new double[nf * np];
        var floor  = new double[nf * np];
        var quasi  = new double[nf * np];
        var usable = new double[nf];

        // PCAL4 — a port calibrated as part of a MODAL group has no per-port γ, Z_c or C_pul: those
        // quantities belong to the group's MODES, and there are as many of them as there are
        // conductors. Its slot is filled with NaN rather than left at zero, because a zero in a
        // diagnostics cube reads as a measurement; the per-mode numbers are in the run's notes.
        Array.Fill(eeff,  double.NaN);
        Array.Fill(atten, double.NaN);
        Array.Fill(cpul,  double.NaN);
        Array.Fill(elDeg, double.NaN);
        Array.Fill(resid, double.NaN);
        Array.Fill(rejct, double.NaN);
        Array.Fill(floor, double.NaN);
        Array.Fill(quasi, double.NaN);
        for (int i = 0; i < gamma.Length; i++) { gamma[i] = Complex.NaN; zc[i] = Complex.NaN; }

        // …and the slot a calibration lands in is its own PORT NUMBER's, not its position in the
        // list. That was always an assumption — an internal delta gap owns no calibration and is
        // skipped, so the list has never been one entry per port — and PCAL4 is where it becomes
        // wrong rather than merely fragile: a run with one group and one ordinary port hands back
        // ONE calibration, whose numbers would otherwise be filed under the group's first port.
        var slotOf = new Dictionary<int, int>(np);
        for (int p = 0; p < np; p++) slotOf[ports[p].Number] = p;

        for (int i = 0; i < nf; i++)
        {
            var pt = sweep.Points[i];
            int flagged = 0;
            foreach (var c in pt.Calibrations)
            {
                if (!slotOf.TryGetValue(c.PortNumber, out int p)) continue;
                int o = i * np + p;
                gamma[o] = c.Gamma.Gamma;
                zc[o]    = c.Zc;
                eeff[o]  = c.Gamma.EffectivePermittivity(pt.FrequencyHz);
                atten[o] = c.Gamma.Alpha * NeperToDb;
                cpul[o]  = c.CPerMetre;
                elDeg[o] = c.Gamma.ElectricalDegrees;
                resid[o] = c.Box.ConsistencyResidual;
                rejct[o] = c.Box.RejectedResidual;
                floor[o] = c.Box.DeembedErrorFloor;
                quasi[o] = c.Source == PlanarCalibrationSource.QuasiStatic ? 1 : 0;
                if (!c.Gamma.Usable) flagged++;
            }
            // LF1 — the 0 Hz point is NaN, not 1. The comment twenty lines up says a zero in a
            // diagnostics cube reads as a measurement; a ONE reads as one just as hard, and DC is
            // solved as a conduction network with no calibration in it at all (PlanarDcSolve), so
            // "nothing was flagged" and "nothing was measured" must not arrive here as one value.
            //
            // …AND A POINT THAT RAN NO CALIBRATION IS THE SAME CASE, which this used to get wrong.
            // It asked only about the FREQUENCY, so a run with de-embedding off — which carries no
            // calibrations at all — published 1 at every point while Gamma, Zc, Eeff, Cpul,
            // AttenDbPerM and CalElectricalDeg beside it were NaN. That is the one flag a reader
            // checks before trusting the file, and it said "usable" for a run in which nothing was
            // calibrated and every edge port read as an open circuit. The narrow question was left
            // in place deliberately at L8e as "a separate decision about a cube people already
            // read"; this is that decision, and it goes the other way.
            usable[i] = pt.FrequencyHz <= 0 || pt.Calibrations.Count == 0
                ? double.NaN
                : flagged == 0 ? 1 : 0;
        }

        ds.AddToGroup(DiagnosticsGroup, "Gamma",              new DataCube(Ax2(), gamma));
        ds.AddToGroup(DiagnosticsGroup, "Zc",                 new DataCube(Ax2(), zc));
        ds.AddToGroup(DiagnosticsGroup, "Eeff",               new DataCube(Ax2(), eeff));
        ds.AddToGroup(DiagnosticsGroup, "AttenDbPerM",        new DataCube(Ax2(), atten));
        ds.AddToGroup(DiagnosticsGroup, "Cpul",               new DataCube(Ax2(), cpul));
        ds.AddToGroup(DiagnosticsGroup, "CalElectricalDeg",   new DataCube(Ax2(), elDeg));
        ds.AddToGroup(DiagnosticsGroup, "DeembedResidual",    new DataCube(Ax2(), resid));
        ds.AddToGroup(DiagnosticsGroup, "DeembedRejected",    new DataCube(Ax2(), rejct));

        // ── PEEL — WHAT THE DE-EMBEDDING IS EXPECTED TO BE WRONG BY, AND WHY IT IS A SEPARATE CUBE
        //    FROM THE RESIDUAL BESIDE IT ──────────────────────────────────────────────────────────
        //
        // DeembedResidual is the two standards' agreement with each other, and at the bottom of a
        // band two standards that are becoming identical agree better and better while determining
        // the error box less and less — on the series' own board it reads 1.95e-10 at 10 MHz and
        // 9.38e-9 at 500 MHz, i.e. SMALLEST exactly where the answer is worst. A reader checking
        // de-embedding quality by that number is told the bottom of the band is the best-calibrated
        // part of the sweep.
        //
        // This is that residual multiplied by the peel's own amplification |a11|/|a21|^2, and it is
        // in |ΔS| — the same units as the answer, so it can be read against a tolerance directly.
        // Measured against the uniform-line control it tracks the realised error to a ratio of
        // 0.73-1.06 over three stacks, three mesh densities and three decades (RESOLVED.md §PEEL).
        // Emitted unconditionally, like CalQuasiStatic and PointAddedBySearch: a reader can always
        // ask the question and gets an answer rather than a missing cube to interpret.
        ds.AddToGroup(DiagnosticsGroup, "DeembedErrorFloor",   new DataCube(Ax2(), floor));
        ds.AddToGroup(DiagnosticsGroup, "CalibrationUsable",  new DataCube(Ax1(), usable));

        // ── QSC — WHICH CALIBRATION PRODUCED THIS POINT'S γ ───────────────────────────────────
        //
        // 1 = quasi-static (PlanarQuasiStaticLine: γ = jω√(LC) from the standards' own
        // electrostatics), 0 = D5's two-line extraction, NaN = this port was not calibrated at this
        // frequency. A sweep that crosses PlanarCalibration.QuasiStaticCrossoverHz takes BOTH paths,
        // so it is per (freq, port) and not a property of the run.
        //
        // Emitted unconditionally, exactly as PointAddedBySearch is and for the same reason: a
        // reader of the file can always ask the question and gets an answer rather than a missing
        // cube to interpret. RAW1 §5 is what a flag that cannot distinguish "measured" from "not
        // measured" costs.
        ds.AddToGroup(DiagnosticsGroup, "CalQuasiStatic",      new DataCube(Ax2(), quasi));

        // ── ANT-9: which published points the user did not ask for ────────────────────────────
        //
        // 1 = FOUND by the resonance search, 0 = a frequency that was requested. All zeros unless
        // the search ran, which is what makes it free to emit unconditionally — and emitting it
        // unconditionally is the point: a reader of the file can always ask the question, and gets
        // "none" rather than a missing cube they have to interpret.
        var addedBySearch = new double[nf];
        for (int i = 0; i < nf; i++) addedBySearch[i] = sweep.Points[i].AddedBySearch ? 1 : 0;
        ds.AddToGroup(DiagnosticsGroup, "PointAddedBySearch", new DataCube(Ax1(), addedBySearch));

        // ── Which published points were SOLVED, and which came out of the interpolant ──────────
        //
        // 1 = the full-wave kernel produced this matrix, 0 = it was modelled from the points that
        // were. All ones when adaptive sampling is off, which is why this is emitted
        // unconditionally — see SampleProvenance for what the silence used to cost. A point the
        // resonance search ADDED was solved, so it reads 1 here and 1 in the cube above; the two
        // answer different questions and neither implies the other.
        var solvedF = new List<double>(sweep.SolvedFrequencies);
        foreach (double f in sweep.AddedFrequencies) solvedF.Add(f);
        ds.AddToGroup(DiagnosticsGroup, SampleProvenance.SolvedCubeName,
                      SampleProvenance.BuildSolvedCube(new Axis("freq", freqs, "Hz"), solvedF));

        AddResonances(ds, sweep.Resonances);

        // brief-em3d-31 — the far-field group is written by the solver-agnostic stage, which the 3D
        // solvers drive too; the three publishers moved there unchanged.
        FarFieldStage.Publish(ds, sweep.FarField, sweep.Metrics, sweep.Polarization);
        PlanarPortBoxes.Publish(ds, sweep, ports);

        return ds;
    }

    /// <summary>
    /// <b>ANT-9 — the resonances the search located, as their own cubes on a <c>resonance</c> axis.</b>
    ///
    /// <para>The axis carries f0 itself, so a reader that wants only "where is it" needs no cube at
    /// all — and the cubes beside it answer "how sharp", "how resistive" and "how wide". Emitted
    /// ONLY when something was found: a zero-length axis is not a shape the rest of the stack is
    /// prepared for, and "the group is absent" is unambiguous where an empty one would not be. The
    /// sweep's notes carry the sentence saying whether the search RAN at all, which is the part an
    /// absent group cannot express.</para>
    /// </summary>
    private static void AddResonances(DataSet ds, IReadOnlyList<PlanarResonance> found)
    {
        if (found.Count == 0) return;

        var f0 = found.Select(r => r.FrequencyHz).ToArray();
        Axis[] Ax() => [new Axis("resonance", f0, "Hz")];

        ds.AddToGroup(DiagnosticsGroup, "ResonanceFrequency",
                      new DataCube(Ax(), f0));
        ds.AddToGroup(DiagnosticsGroup, "ResonanceQ",
                      new DataCube(Ax(), found.Select(r => r.Q).ToArray()));
        ds.AddToGroup(DiagnosticsGroup, "ResonanceResistance",
                      new DataCube(Ax(), found.Select(r => r.ResistanceOhm).ToArray()));
        ds.AddToGroup(DiagnosticsGroup, "ResonanceHalfPowerBandwidth",
                      new DataCube(Ax(), found.Select(r => r.HalfPowerBandwidthHz).ToArray()));
        ds.AddToGroup(DiagnosticsGroup, "ResonanceMatchedBandwidth",
                      new DataCube(Ax(), found.Select(r => r.MatchedBandwidthHz).ToArray()));
        ds.AddToGroup(DiagnosticsGroup, "ResonanceReturnLossDb",
                      new DataCube(Ax(), found.Select(r => r.ReturnLossDb).ToArray()));
        ds.AddToGroup(DiagnosticsGroup, "ResonanceLocatedTo",
                      new DataCube(Ax(), found.Select(r => r.LocatedToHz).ToArray()));
        // 0 = series, 1 = parallel. A number rather than a string because a DataCube is numeric;
        // the sweep's own note spells both out in words.
        ds.AddToGroup(DiagnosticsGroup, "ResonanceIsParallel",
                      new DataCube(Ax(), found.Select(
                          r => r.Kind == PlanarResonanceKind.Parallel ? 1.0 : 0.0).ToArray()));
    }

    private static double[] PortNumbers(IReadOnlyList<PlanarPortResolution> ports)
    {
        var n = new double[ports.Count];
        for (int i = 0; i < ports.Count; i++) n[i] = ports[i].Number;
        return n;
    }

    /// <summary>Nepers → dB, the same constant <c>RlgcToSparams</c> uses, restated rather than made
    /// public there — it is one number and two files that both mean 20/ln 10.</summary>
    private const double NeperToDb = 8.685889638065035;
}

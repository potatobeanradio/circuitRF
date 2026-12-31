// R-em-18 — the Simulate path is RunSchematicDocAsync's five steps with a different middle.
// Background Task.Run, Messages for warnings first, then ResultsWriter.WriteRun →
// RefreshOpenDataDisplaysAsync → AutoOpenOrCreateDataDisplayAsync.
//
// **No new results plumbing and no new result type — and L8e did not add one either.** Whichever
// kernel runs, the DataSet carries S, per-port Z0, and ONE diagnostics group:
//
//   kernel A (cross-section) → "tline"   Zc, Gamma, Eeff, AttenDbPerM, Rpul, Lpul, Gpul, Cpul
//   kernel B (planar)        → "planar"  Gamma, Zc, Eeff, AttenDbPerM, Cpul, CalElectricalDeg,
//                                        DeembedResidual, DeembedRejected, DeembedErrorFloor,
//                                        CalibrationUsable, CalQuasiStatic
//
// The two groups are deliberately NOT the same name (L8e D4): a per-unit-length quantity from a 2-D
// quasi-static solve and one back-solved from a de-embedded full-wave S-matrix are different claims,
// and a plot that silently mixes them is the failure this separation exists to prevent. Everything
// after S is what makes a wrong answer diagnosable, so this file must not filter any of it out on
// the way to Data Display.
//
// Which kernel runs is EmKernelRegistry.Choose's answer, not this file's (L8e D2). This file runs
// both extractors, hands their verdicts to the registry, and reports the registry's reason.
//
// R-em-21 — no physics here. This file extracts, calls the kernel, writes files, and reports. Every
// number it touches came from the engine.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Results;
using RfCore;
using RfCore.Data;
using RfCore.Export;
using CircuitRF.Engine;
using CircuitRF.Engine.Mom;

using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Layout.Em;

/// <summary><see cref="Cancelled"/> means the user pressed Cancel: the run was abandoned at a work
/// boundary and NOTHING was written. It is deliberately distinct from <see cref="EngineError"/> —
/// a stopped run is a normal outcome and must not be reported as a failure.</summary>
public enum EmRunStatus { Ok, Refused, NoLayout, EngineError, Cancelled }

public sealed record EmRunResult(
    EmRunStatus           Status,
    DataSet?              Data,
    EmCrossSectionReadback? Readback,
    EmMeshReport?         MeshReport,
    string?               NpyPath,
    string?               SnpPath,
    string?               Error,
    /// <summary><b>Genuine warnings only</b> — something the user should act on, shown with the
    /// warning icon. Owner report, 2026-08-09: "a lot of the Messages after the EM sim have the
    /// yellow warning icon; change those to info." They were all coming out of this one list, which
    /// had become a grab-bag of the engine's own descriptive NOTES (which kernel ran and why, the
    /// mesh's own sentences, RLGC, ports, how many shapes came from instances), a couple of real
    /// warnings, and outright write FAILURES. A channel that says "warning" about everything teaches
    /// people to ignore it, which costs exactly the ones that matter. Three lists now, by what the
    /// reader is expected to DO about each.</summary>
    IReadOnlyList<string> Warnings,
    /// <summary>Which kernel actually ran (or was refused) — never
    /// <see cref="EmAnalysisKind.Auto"/>, which is a request rather than an outcome.</summary>
    EmAnalysisKind        Kind           = EmAnalysisKind.CrossSection,
    string                KernelName     = "",
    PlanarMeshReport?     PlanarMesh     = null,
    PlanarSolveResult?    PlanarSolve    = null,
    /// <summary>The engine's own descriptive output — shown with the info icon. Not a problem, and
    /// not something to act on: it is the run explaining itself.</summary>
    IReadOnlyList<string>? Notes = null,
    /// <summary>Things that genuinely failed while the run itself succeeded — a results file that
    /// could not be written. Shown with the error icon, because the user asked for a file and did
    /// not get one.</summary>
    IReadOnlyList<string>? Errors = null,
    /// <summary>D5's heat map, when a planar run produced one — port 1 at the lowest swept
    /// frequency unless the setup asked for another.</summary>
    PlanarCurrentDensityMap? CurrentDensity = null,
    /// <summary>The resolved ports, so the layout can draw the de-embedding reference planes over
    /// the location the ENGINE reports rather than one the Ui re-derives (§10.6).</summary>
    IReadOnlyList<PlanarPortResolution>? PlanarPorts = null,
    /// <summary>
    /// The coded form of <see cref="Error"/> — an id plus typed arguments plus the English template
    /// (brief-localization-groundwork.md R-loc-5). Non-null for every non-Ok status.
    ///
    /// <para><b><see cref="Error"/> is not deprecated by this and is not going away.</b> It is
    /// exactly <c>Diagnostic.Render()</c>, kept as a plain string because that is what the CLI
    /// writes to stderr — permanently, in English, regardless of any future language setting, so
    /// that nobody's grep or CI job breaks. The two are redundant on purpose: the string is the
    /// contract, the diagnostic is the structure. See docs/design/cli.md §8.</para>
    ///
    /// <para>What the id buys the Messages window is what a sentence cannot give it: grouping and
    /// filtering by kind, dedup of a refusal repeated at every sweep point, and a place to hang an
    /// action.</para>
    /// </summary>
    Diagnostic? Diagnostic = null,
    /// <summary>
    /// Every file the run wrote, when it wrote more than one Touchstone — a 3D setup run through
    /// both solvers (brief-em3d-10 R-em3d10-5): each solver's <c>.sNp</c> and <c>.npy</c>, and the
    /// comparison. Null otherwise, and then <see cref="SnpPath"/> and <see cref="NpyPath"/> are the
    /// whole list. Carried on a non-Ok status too: a result one solver produced is kept and listed
    /// when the other fails or is cancelled (R-em3d10-4).
    /// </summary>
    IReadOnlyList<EmRunOutput>? Outputs = null,
    /// <summary>
    /// The file a sentence in <see cref="Warnings"/>, <see cref="Notes"/> or <see cref="Errors"/> names,
    /// keyed by that sentence — designer feedback round 11: a 3D run's memory warning names the Linux
    /// subsystem's <c>.wslconfig</c>. The Messages panel shows it as a reveal link beside the sentence; the
    /// CLI prints it after the sentence. Null when no sentence names one.
    /// </summary>
    IReadOnlyDictionary<string, string>? MessageFiles = null,
    /// <summary>
    /// brief-emdc-2 R-emdc2-2 — the tool a sentence in <see cref="Warnings"/> offers to install, keyed by that sentence: a 3D
    /// run's DC row refused for want of Gmsh. The Messages panel puts <i>Install …</i> on that row, as on a solver's refusal
    /// (<see cref="CircuitRF.Design.Em3d.Install.SolverInstaller.OfferFor"/>'s rule). Null when no sentence offers one.
    /// </summary>
    IReadOnlyDictionary<string, string>? MessageInstalls = null,
    /// <summary>
    /// brief-dfr34-4 — what a sentence in <see cref="Notes"/> offers beside it, keyed by that sentence: an
    /// <see cref="CircuitRF.Design.Layout.Em3d.Em3dViaNetFix"/> (a via a static solve gave its copper's net, which the Messages
    /// panel offers to write into the layout, R-dfr34-4-4) or an <see cref="EmDocLink"/> (the page that explains the sentence,
    /// R-dfr34-4-5). Null when no sentence offers anything.
    /// </summary>
    IReadOnlyDictionary<string, object>? MessageOffers = null,
    /// <summary>
    /// brief-dfr31-4 R-dfr31-4-4 — what the setup's <see cref="EmSetup.CreateSnpSchematic"/> did once the run had written its
    /// Touchstone: the cell made, found current, re-pointed or left alone. Null when the setup does not ask.
    /// </summary>
    EmSnpSchematicResult? SnpSchematic = null,
    /// <summary>
    /// brief-emb-1 R-emb1-7 — the co-simulation netlist a finished driven run with component ports wrote beside the
    /// <c>_sim</c> cell: the board's N-port with each part across its own port. Null when the setup names no component ports.
    /// </summary>
    EmCoSimResult? CoSim = null,
    /// <summary>brief-dfr35-1 R-dfr35-1-5 — what <c>em --mesh-only</c> meshed; a run with this has no data and wrote no result.</summary>
    CircuitRF.Design.Em3d.Em3dMeshOnlyReport? MeshOnly = null,
    /// <summary>brief-cosim-pattern-1 — the result record a finished driven run wrote; a comparison's are in <see cref="Outputs"/>.</summary>
    string? RecordPath = null)
{
    /// <summary>brief-em3d-146 — every port the run solved, in its order, which a schematic cell is made from; null when the route gives none.</summary>
    internal IReadOnlyList<EmCoSimPort>? ResultPorts { get; init; }

    private readonly int? _solvedPoints;

    /// <summary>How many of the sweep's points an adaptive planar run solved; the rest are modelled from them.</summary>
    public int? SolvedPoints { get => PlanarSolve?.SolvedFrequencies.Count ?? _solvedPoints; init => _solvedPoints = value; }
}

/// <summary>brief-dfr34-4 R-dfr34-4-5 — a page of the user documentation a run's sentence links to: the page under the docs
/// root, the section's anchor, and what the link says.</summary>
public sealed record EmDocLink(string Page, string? Anchor, string Label);

/// <summary>One file a run wrote: what it is (<c>touchstone</c>, <c>npy</c>) and where.</summary>
public sealed record EmRunOutput(string Kind, string Path);

/// <summary>
/// <b>What <see cref="EmRunService.Preflight"/> found</b> — the extract-and-mesh phase of a run,
/// with nothing solved and nothing written (EM-SEV R-emsev-5).
///
/// <para>There is no <c>Status</c> here and deliberately so: the only two outcomes this phase has
/// are "it would run, here is what it would solve" and "it was refused, here is why", and a
/// <see cref="Refusal"/> that is null or not says which. Everything else a run reports — a file that
/// could not be written, a cancelled sweep — belongs to the half this does not perform.</para>
/// </summary>
/// <param name="Kind">Which kernel the registry chose, never <see cref="EmAnalysisKind.Auto"/>.</param>
/// <param name="KernelName">Its name, for a report that has to say which one answered.</param>
/// <param name="Findings">Every sentence produced, in report order, each carrying its class.</param>
/// <param name="Refusal">Null when this setup would run; otherwise the sentence saying why not,
/// exactly as the run itself would word it.</param>
/// <param name="PlanarMesh">The mesh that was built, when the planar kernel was chosen and got that
/// far — so a caller can report the unknown count it would have solved.</param>
public sealed record EmPreflightResult(
    EmAnalysisKind           Kind,
    string                   KernelName,
    IReadOnlyList<EmFinding> Findings,
    string?                  Refusal = null,
    PlanarMeshReport?        PlanarMesh = null)
{
    public bool Ok => Refusal is null;

    /// <summary>The findings that say the answer would not be what was drawn.</summary>
    public IReadOnlyList<string> Warnings => EmFindings.WarningTexts(Findings);

    /// <summary>The findings that are the run explaining itself.</summary>
    public IReadOnlyList<string> Notes => EmFindings.NoteTexts(Findings);

    /// <summary>EMB-5 R-emb5-2 — the accelerated solve's near-field estimate this preflight described (EMB-4 R-emb4-5),
    /// kept so <c>em --dry-run</c> can state its numbers rather than only its sentence; null when none was made.</summary>
    public PlanarNearFieldEstimate? NearField { get; init; }

    /// <summary>BST-7 — the estimated seconds a frequency point the direct ẑẑ tables cost, when some via span pairs are past
    /// the fit's validated range and take the direct kernel; null when none do.</summary>
    public double? DirectVerticalSecondsPerPoint { get; init; }
}

/// <summary>
/// Headless. Everything the Simulate button does that is not dispatcher work, so it is testable
/// without a document, a canvas or a workspace — the same rule R-em-1 puts on the extractor.
/// </summary>
public static class EmRunService
{
    /// <summary>
    /// brief-artsch-8 R-as8-6: the one sentence the unknown-ceiling refusal gains. A board refused here is very often
    /// ordinary lines and parts that never needed an EM run, and the command that models it without one is named.
    /// <b>Only on this refusal</b>: every other refusal is about the setup or the geometry, and pointing a user who
    /// mislabelled a port at a different command would be wrong advice.
    /// </summary>
    public const string WithoutEmPointer =
        "A board of ordinary lines and parts can be modelled without EM: Design \u25B8 Create Schematic from Artwork (circuitrf recognize).";

    /// <summary>The mesh-ceiling refusal as reported: the kernel's own sentence, then <see cref="WithoutEmPointer"/>.</summary>
    internal static string MeshCeilingRefusal(string kernelRefusal) => $"{kernelRefusal} {WithoutEmPointer}";

    // ── EM-SEV R-emsev-5 — THE EXTRACT-AND-MESH PHASE, AS A THING A CALLER CAN ASK FOR ────────
    //
    // Every finding in a run's report is produced BEFORE the first frequency point is solved. On the
    // design that prompted this brief the extraction and mesh completed in a second or two and the
    // solve took eleven minutes — so "did this run keep my whole circuit?" is answerable in seconds,
    // and until now the only way to ask was to run the eleven minutes.
    //
    // It is FACTORED OUT of RunCore rather than written beside it. A second copy of this sequence
    // would be a second account of which extractor is chosen and what each one is handed, and
    // nothing would report the drift — which is the same rule `circuitrf check` itself is built on
    // (R-aut4-2: a validator that exists only in the checker is a rule the application does not
    // enforce).

    /// <summary>What <see cref="Extract"/> found: both extractors, the registry's choice, and every
    /// finding produced up to that point, in report order.</summary>
    private readonly record struct EmExtractPhase(
        EmGeometry.Result       Geometry,
        EmExtractionResult      CrossSection,
        PlanarExtractionResult  Planar,
        EmKernelChoice          Choice,
        List<EmFinding>         Findings,
        Diagnostic?             EarlyRefusal);

    /// <summary>
    /// Flatten, run BOTH extractors, and let the registry choose — the first half of every run.
    ///
    /// <para>Both extractors run on every launch because the registry needs BOTH verdicts to word
    /// either outcome (R-res-1): an explicit cross-section setup that gets refused has to be told
    /// that the planar kernel accepts the geometry, and an explicit planar one has to be told when
    /// the cheap kernel would have done. Extraction is geometry-only and costs nothing next to a
    /// solve; this is not the expensive half.</para>
    ///
    /// <para>The geometry is flattened exactly as the editor's own Refresh does — the run and the
    /// panel must never disagree about what geometry the setup is pointed at.</para>
    /// </summary>
    /// <summary>
    /// brief-isc-1 — the ports a run of <paramref name="setup"/> on <paramref name="source"/> would solve, in its order, found the way the
    /// run finds them and with nothing solved or meshed: what Create now wires a schematic by when there is no run to read. Null when
    /// the setup's ports cannot be found (the run would refuse) or the route is the cross-section kernel's.
    /// </summary>
    public static EmResultPorts? PlannedPorts(EmSetup setup, EmLayoutSource? source)
    {
        if (source?.Technology is null || setup.IsThermal) return null;
        try
        {
            if (setup.Is3D)
            {
                var g = CircuitRF.Design.ThreeD.Em3dSetupProblem.Of(setup, source, source.Technology);
                var ports = g.ResultPorts ?? (g.Problem is { } p ? EmCoSimNetlist.PortsOf(p.Ports) : null);
                return ports is null ? null : new EmResultPorts(ports, g.CoSimPorts is not null);
            }
            EmPortKindMigration.ApplyInMemory(source.View.Shapes, setup.PortKinds);
            double[] freqs = setup.ExpandFrequencies();
            if (freqs.Length == 0) return null;
            var pre = Extract(setup, source, freqs.Max());
            if (pre.EarlyRefusal is not null || !pre.Choice.Ok || pre.Choice.Kind != EmAnalysisKind.Planar || pre.Planar.Problem is not { } problem)
                return null;
            var portLabels = EmComponentPorts.Collect(source, setup);
            if (portLabels.Refusal is not null) return null;
            var extracted = EmPortExtraction.Extract(
                portLabels.Shapes, problem, source.DbuPerMicron, portLabels.Z0For(setup), source.View.DisplayUnit,
                EmPortExtraction.DefaultGroundPathWidthM(source.Technology), source.Technology);
            if (!extracted.Ok) return null;
            bool built = portLabels.ComponentBuild is { WritesCoSim: true };
            return new EmResultPorts(EmCoSimNetlist.PortsOf(extracted.Ports, extracted.SourceLabels, portLabels.ComponentBuild), built);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static EmExtractPhase Extract(EmSetup setup, EmLayoutSource source, double fMax)
    {
        var findings = new List<EmFinding>();

        // Flattened, then clipped to the setup's solve region when it has one — the one door every
        // path to an extractor goes through (EmGeometry.ForSetup).
        var geometry = EmGeometry.ForSetup(setup, source);
        findings.AddRange(EmFindings.AsNotes(geometry.Notes));

        // A solve region that leaves a port outside it (or encloses nothing) is refused BEFORE either
        // extractor runs: the question is about what the user drew, an extractor's refusal of
        // clipped geometry would describe the symptom rather than the cause, and extracting a whole
        // board only to refuse it is the cost the region exists to avoid.
        if (geometry.RegionRefusal is { } regionRefusal)
        {
            var noCross  = EmExtractionResult.No(regionRefusal);
            var noPlanar = PlanarExtractionResult.No(regionRefusal);
            var refused  = EmKernelRegistry.Choose(setup.AnalysisKind,
                EmExtractorVerdict.No(regionRefusal), EmExtractorVerdict.No(regionRefusal));
            return new EmExtractPhase(geometry, noCross, noPlanar, refused, findings,
                                      EmDiagnostics.Forwarded("solve-region", regionRefusal));
        }

        var crossSection = CrossSectionExtractor.Extract(
            geometry.Shapes, source.Technology!, source.DbuPerMicron,
            setup.ToExtractionSettings(setup.LayoutRef));

        var planar = PlanarExtractor.Extract(
            geometry.Shapes, source.Technology!, source.DbuPerMicron, fMax,
            setup.ToExtractionSettings(setup.LayoutRef), geometry.GeneratorIds);

        var choice = EmKernelRegistry.Choose(
            setup.AnalysisKind,
            crossSection.Ok ? EmExtractorVerdict.Yes : EmExtractorVerdict.No(crossSection.Refusal ?? ""),
            planar.Ok       ? EmExtractorVerdict.Yes : EmExtractorVerdict.No(planar.Refusal ?? ""));

        // ── AN INTERNAL DELTA GAP IS A FULL-WAVE PORT, AND Auto WOULD SILENTLY DROP IT ───────────
        //
        // A uniform line carrying an interior gap is still a uniform CROSS-SECTION, so kernel A
        // accepts it and Auto prefers A whenever A accepts. Kernel A never meshes the plane — its two
        // ports are the ends of the extracted line by construction — so there is nowhere for the gap
        // to be and nothing that would report its absence: the run would publish a complete,
        // plausible s-matrix for the line WITHOUT the port the user asked for.
        //
        // Refused by name rather than silently re-routed to the planar kernel. Re-routing would be a
        // guess at intent that costs minutes of solve time, and the remedy is one dropdown.
        if (choice.Ok && choice.Kind == EmAnalysisKind.CrossSection
            && EmPortExtraction.AnyNonEdgePort(EmComponentPorts.Collect(source, setup).Shapes))
            return new EmExtractPhase(geometry, crossSection, planar, choice, findings,
                                      EmPlanarComponentPorts.Build(setup, source) is { Labels.Count: > 0 }
                                          ? EmDiagnostics.ComponentPortsNeedFullWave(choice.KernelName)
                                          : EmDiagnostics.InternalPortNeedsFullWave(choice.KernelName));

        findings.Add(choice.Reason);
        if (choice.Ok && choice.Kind == EmAnalysisKind.CrossSection
            && EmPlaneShifts.UnusedByCrossSection(EmComponentPorts.Collect(source, setup).Shapes, choice.KernelName) is { } unused)
            findings.Add(EmFinding.Warn(unused));

        // The CHOSEN extractor's findings, whichever way it went and whether or not it accepted —
        // the "N shapes were ignored" lines are as useful next to a refusal as next to an answer.
        findings.AddRange(choice.Kind == EmAnalysisKind.Planar
                              ? planar.Findings
                              : EmFindings.AsNotes(crossSection.Notes));

        return new EmExtractPhase(geometry, crossSection, planar, choice, findings, null);
    }

    /// <summary>
    /// <b>The extract-and-mesh phase alone: what this setup would solve, and everything wrong with
    /// it that is knowable before a matrix is filled</b> (EM-SEV R-emsev-5).
    ///
    /// <para><b>It never solves and it writes nothing</b>, so it runs on a read-only tree, on a
    /// workspace another process has open, and in the seconds a build machine can spare. That is the
    /// whole of its value: the three findings that told the user their capacitor had been removed
    /// from the run were all produced here, minutes before the answer that hid them.</para>
    ///
    /// <para>It owns no analysis of its own — every finding comes from <see cref="EmGeometry"/>,
    /// the two extractors, <see cref="SurfaceMesher"/> and
    /// <see cref="PlanarSolve.LevelSeparationNotes"/>, which is what the GUI's own Simulate calls.
    /// </para>
    /// </summary>
    /// <param name="control">Cancellation for the mesh, which on a large board is the one part of
    /// this that takes noticeable time. Progress is reported through it as a run's would be.</param>
    /// <param name="memoryCeilingBytes">CAP-1 — the machine-wide memory limit, on <see cref="Run"/>'s own
    /// terms (null: this machine's physical memory). A setup with no memory limit of its own has its
    /// dense ceiling sized on it, exactly as the run will (<see cref="PlanarMemoryCheck.WithMachineCeiling"/>).</param>
    public static EmPreflightResult Preflight(
        EmSetup setup, EmLayoutSource? source, RunControl? control = null, long? memoryCeilingBytes = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (setup.IsThermal)
            return new EmPreflightResult(EmAnalysisKind.CrossSection, "", [], CircuitRF.Design.ThreeD.C3dThermal.CemRefusal);

        if (source is null)
            return new EmPreflightResult(EmAnalysisKind.CrossSection, "", [],
                                         EmDiagnostics.NoLayout(setup.LayoutRef).Render());
        if (source.Technology is null)
            return new EmPreflightResult(EmAnalysisKind.CrossSection, "", [],
                                         EmDiagnostics.NoTechnology(setup.LayoutRef).Render());
        if (setup.Is3D)
            return new EmPreflightResult(EmAnalysisKind.CrossSection, "", [],
                                         EmDiagnostics.ThreeDSolverNotBuilt(setup.Solver3D.ToString()).Render());

        var findings = new List<EmFinding>();

        // ── THE SAME PORT-TYPE MIGRATION THE RUN APPLIES, FOR THE SAME REASON ────────────────────
        //
        // In memory, writing nothing — which is exactly what RunCore does with it, so "this writes
        // nothing" is no reason to skip it. Skipping it was the drift R-aut4-2 exists to prevent: on
        // a legacy .cem the type lives in the SETUP and the labels are silent, so without this
        // `AnyNonEdgePort` below reads false, the internal-delta-gap refusal the run produces is not
        // reported, and `check` passes a setup the run refuses.
        if (EmPortKindMigration.ApplyInMemory(source.View.Shapes, setup.PortKinds) is > 0 and var moved)
            findings.Add($"{moved} port type(s) in this EM setup were carried onto the layout's own " +
                         "port labels, which is where a port's type lives. Open the layout to see " +
                         "them; saving it makes the move permanent.");

        double fMax = 0;
        double[] freqs = [];
        try { freqs = setup.ExpandFrequencies(); }
        catch (Exception ex)
        {
            return new EmPreflightResult(EmAnalysisKind.CrossSection, "", [],
                                         EmDiagnostics.FrequencySweepUnresolvable(ex.Message).Render());
        }
        if (freqs.Length == 0)
            return new EmPreflightResult(EmAnalysisKind.CrossSection, "", [],
                                         EmDiagnostics.FrequencySweepEmpty().Render());
        foreach (double f in freqs) fMax = Math.Max(fMax, f);

        var pre = Extract(setup, source, fMax);
        findings.AddRange(pre.Findings);

        if (pre.EarlyRefusal is { } internalPort)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                                         internalPort.Render());

        if (!pre.Choice.Ok)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                                         pre.Choice.Refusal);

        // Kernel A has no mesh to build ahead of its solve — its two ports are the ends of the
        // extracted line by construction — so the extraction IS the whole of its preflight.
        if (pre.Choice.Kind != EmAnalysisKind.Planar || pre.Planar.Problem is not { } problem)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings, null);

        var kernel  = new PlanarKernel();
        var previewFmt = EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron);

        // The ports, then the ground paths they grow — the same order and the same arguments
        // RunPlanar uses, INCLUDING its reason for asking them before the kernel's verdict. A
        // preview of the bare extraction would be a preview of a structure the run does not solve,
        // and the port's own footprint would be missing from the mesh.
        // brief-dfr26-7 R-dfr26-7-3: the top level's port labels and every port a placed component declares.
        // brief-lcp-1 R-lcp1-4: and the setup's component ports, a delta gap across each part's strip.
        var portLabels = EmComponentPorts.Collect(source, setup);
        findings.AddRange(portLabels.Warnings.Select(EmFinding.Warn));
        if (portLabels.Refusal is { } duplicate)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings, duplicate);
        findings.AddRange(EmFindings.AsNotes(portLabels.Notes));
        var ports = EmPortExtraction.Extract(
            portLabels.Shapes, problem, source.DbuPerMicron, portLabels.Z0For(setup),
            source.View.DisplayUnit,
            EmPortExtraction.DefaultGroundPathWidthM(source.Technology), source.Technology);

        findings.AddRange(EmFindings.AsNotes(ports.Notes));
        if (!ports.Ok)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                                         ports.Refusal);

        var verdict = kernel.CanSolve(problem, previewFmt);
        if (!verdict.Ok)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                                         verdict.Reason);

        // brief-em-port-plane-shift — the kernel's own question, before the mesh, as the run asks it.
        ports = EmPlaneShifts.Apply(ports, source.DbuPerMicron, out var unusedDeembed);
        findings.AddRange(unusedDeembed.Select(EmFinding.Warn));
        var planes = PlanarPlaneShift.Check(problem, ports.Ports, true, PlanarSolveSettings.Default.Calibration, previewFmt);
        findings.AddRange(planes.Findings);
        if (planes.Refusal is { } noPlane)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings, noPlane);

        var meshed = ports.Ports.Count > 0
            ? PlanarGroundPath.Extend(problem, ports.Ports).Problem
            : problem;
        // PCM-5 R-pcm5-7 — and the feed leads the run grows before it meshes (PlanarKernel.Solve, R-fed-1), with the
        // run's own calibration settings, so the count this reports is the count the run builds. Without them a port on
        // a non-uniform feed (a curve, a taper, a pad) was previewed without the lead the run adds to it.
        IReadOnlyList<PlanarFeedLead>? leads = null;
        if (ports.Ports.Count > 0)
        {
            var feed = PlanarFeedExtension.ExtendDetailed(meshed, ports.Ports, PlanarSolveSettings.Default.Calibration,
                                                          previewFmt);
            meshed = feed.Problem;
            leads  = feed.Leads;
            if (PlanarPlaneShift.DeclinedRefusal(ports.Ports, feed.NotDeembedded, previewFmt) is { } noFeed)
                return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings, noFeed);
        }

        // PCM-6 R-pcm6-7 — what PlanarKernel.Solve refuses before it meshes, refused here too: an edge port drawn on an
        // oblique edge under Band.
        if (setup.PlanarMesh.BoundaryCells == PlanarBoundaryCells.Band)
            foreach (var port in ports.Ports)
                if (PlanarFeedExtension.ObliqueEndFace(problem, port) is var (ea, eb))
                    return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                        PlanarBandMesh.ObliquePortRefusal(port.Number, ea, eb, previewFmt).Message);

        PlanarMeshReport report;
        var preMesh = PlanarMemoryCheck.WithMachineCeiling(setup.PlanarMesh, memoryCeilingBytes,
                                                           CircuitRF.Design.Em3d.Em3dMemoryScope.Physical);
        try
        {
            report = SurfaceMesher.Mesh(
                meshed,
                preMesh,
                PlanarEdgeReference.LocalConductorWidth, control,
                accelerated: SurfaceMesher.UsesAcceleratedCeiling(
                    setup.AcceleratedSolve, meshed.RequiresGeneralKernel),
                lengthFormat: EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron),
                ports: ports.Ports,
                leads: leads,
                aimOn: setup.AcceleratedSolve);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                                         EmDiagnostics.SolveFailed(ex.Message).Render());
        }

        // CAP-1 follow-up — priced with its calibration standards and judged again, as the run judges it. A sweep of 0 Hz
        // alone is the conduction solve: no standard and no dense matrix, so nothing is priced and no memory is judged.
        bool conductionOnly = !(fMax > 0);
        if (!conductionOnly)
            report = PlanarMemoryCheck.PriceStandardsAsRun(report, meshed, ports.Ports, freqs, preMesh, setup.AcceleratedSolve, control,
                                                            setup.ReuseViaWeights);

        // MIM-13 item 3 — AllFindings, not AsNotes(Notes): the mesher classes its own sentences
        // now, and flattening them here is what put a warning at the weight of the core count.
        findings.AddRange(report.AllFindings);

        // What thick metal cannot be solved with (the accelerated solve, cut cells) is refused by the run, so it is refused here.
        if (meshed.HasThickMetal && !report.CanSolve && report.Refusal is { } noThick)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings, noThick, report);

        // A port the mesh cannot drive is refused by the run after its first fill, so it is said here. A calibrated edge port may
        // be given a feed by the run, which is not on this mesh: that one is a warning.
        if (report.CanSolve && !conductionOnly && ports.Ports.Count > 0)
        {
            try { PlanarPorts.ResolveAll(report.Mesh, ports.Ports); }
            catch (InvalidOperationException ex)
            {
                if (ports.Ports.Any(p => p.Kind == PlanarPortKind.Edge && !p.Uncalibrated))
                    findings.Add(EmFinding.Warn(ex.Message));
                else
                    return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings, ex.Message, report);
            }
        }

        // The memory check a run makes before it fills anything, said here as a warning (a check
        // asks no one). The run's own mesh also carries any feed it grows, so it can be a little larger.
        // A run past the machine's own memory already carries the mesh's warning, which says it more exactly.
        if (report.CanSolve && !setup.AcceleratedSolve && !report.PastMachineLimit && !conductionOnly &&
            PlanarMemoryCheck.Evaluate(
                new PlanarRunSize(report.UnknownCount, report.CellCount, false, report.RunResidentBytes)
                { StandardBytes = report.StandardResidentBytes },
                memoryCeilingBytes ?? CircuitRF.Design.Em3d.Em3dMemoryScope.Physical,
                machineLimit: memoryCeilingBytes is not null).Text is { } memory)
            findings.Add(EmFinding.Warn(memory));

        // MIM-3/MIM-8's question, which is a property of the MESH against the STACKUP and needs no
        // solve to answer — and which, past the measured bound, is EM-SEV R-emsev-4's warning.
        var lengthFmt = EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron);
        findings.AddRange(PlanarSolve.LevelSeparationNotes(meshed, report.Mesh, fMax, lengthFmt));
        findings.AddRange(PlanarMeshConnectivity.Check(meshed, report.Mesh));

        // MIM-9 item 3 — and past the FULL-WAVE floor it is R-emsev-4's REFUSAL, which this has to
        // report for the same reason it reports every other one: a preflight that passed a setup the
        // run refuses is the drift R-aut4-2 exists to prevent. Asked after the notes so the scale
        // sentence is in `findings` beside it.
        if (PlanarSolve.LevelSeparationVerdict(meshed, report.Mesh, lengthFmt) is { Ok: false } thin)
            return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                                         thin.Reason, report);

        // EMB-4 R-emb4-4 — G_A^zz's validated range over the via footprints at the sweep's top, asked exactly as the
        // solve asks it (PlanarSolve.Run's `general` arm, the same fill switch), so a setup the run refuses after
        // minutes of meshing and setup is refused here, with the same remedies. Its notes are not repeated: the
        // level-separation sentences in them are already above.
        // Asked at a frequency the run solves full-wave: a 0 Hz-only sweep has none, and solves no ẑẑ block.
        double? directVerticalSeconds = null;
        if (report.CanSolve && meshed.RequiresGeneralKernel && !conductionOnly)
        {
            var vertical = PlanarSolve.VerticalRange(
                meshed, report.Mesh, fMax,
                PlanarFillSettings.Default with { DirectVerticalKernel = setup.DirectVerticalKernel }, lengthFmt);
            if (!vertical.Verdict.Ok)
                return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings,
                                             vertical.Verdict.Reason, report);
            // BST-7 — span pairs past their range take the direct kernel; the note that names them and their cost is the one
            // of these notes a reader needs before the run, and its seconds go into the dry run's estimate.
            if (vertical.DirectPairs is { Count: > 0 })
            {
                findings.AddRange(vertical.Notes.Where(n => n.Text.Contains("direct Sommerfeld integration", StringComparison.Ordinal)));
                directVerticalSeconds = vertical.DirectSecondsPerPoint;
            }
        }

        // EMB-4 R-emb4-5(a) — the accelerated solve's near field and its exact sparse factor, which is single-threaded
        // and runs at every frequency point before GMRES does; a warning past a minute a point.
        PlanarNearFieldEstimate? nearField = null;
        if (report.CanSolve && setup.AcceleratedSolve && meshed.Slab.HeightM > 0)
        {
            var near = report.AcceleratedEstimate
                       ?? PlanarNearFieldEstimate.For(report.Mesh, meshed.Slab.HeightM, null, control?.Token ?? default);
            string said = near.Describe(lengthFmt);
            findings.Add(near.Large ? EmFinding.Warn(said) : said);
            nearField = near;
        }

        return new EmPreflightResult(pre.Choice.Kind, pre.Choice.KernelName, findings, null,
                                     report) { NearField = nearField, DirectVerticalSecondsPerPoint = directVerticalSeconds };
    }

    /// <summary>
    /// <b>EM-SEV R-emsev-1 — the one place a finding's class decides which list it goes out on.</b>
    ///
    /// <para>The three lists on <see cref="EmRunResult"/> already asked the right question — what is
    /// the reader expected to DO about this? — and had no way to answer it except by where a call
    /// site chose to append. So every sentence an extractor or a sweep produced went out as a note,
    /// including the ones saying that part of the drawn structure is not in the answer. The class
    /// travels with the sentence now, and this is where it is read.</para>
    ///
    /// <para>Order within each list is preserved, which matters: the producers write in a deliberate
    /// order (the crossing note before the warning it qualifies, the mesh's own sentences in mesh
    /// order) and interleaving or sorting them would break sentences that refer to each other.</para>
    /// </summary>
    private static void AddFindings(
        IEnumerable<EmFinding> findings, List<string> notes, List<string> warnings)
    {
        foreach (var f in findings)
            (f.IsWarning ? warnings : notes).Add(f.Text);
    }

    /// <summary>
    /// R-em-19: the <c>.snp</c> lands at a PREDICTABLE path derived from the layout and setup names,
    /// mirroring <see cref="ResultsWriter"/>'s own convention, so a schematic's SnP reference is stable
    /// across runs. A run must never mint a new filename, or every re-run would orphan the reference.
    /// </summary>
    public static string ResolveSnpPath(string resultsRoot, EmSetup setup, int ports)
        => ResolveSnpBasePath(resultsRoot, setup) + $".s{ports}p";

    /// <summary>The path WITHOUT the <c>.sNp</c> suffix — what <c>TouchstoneExporter.Export</c>
    /// takes, since it appends the extension itself from the port count it finds in the cube.</summary>
    public static string ResolveSnpBasePath(string resultsRoot, EmSetup setup)
    {
        if (setup.SnpOutputPathOverride is { Length: > 0 } o)
        {
            // A suffix the user typed is removed: the run adds each file's own.
            return EmResultNames.Clean(Path.IsPathRooted(o) ? o : Path.Combine(resultsRoot, o));
        }
        return Path.Combine(resultsRoot, ResolveResultKey(setup));
    }

    /// <summary>The <c>.snp</c>'s own stem, derived from the setup (or, failing that, the layout)
    /// name — R-em-19's predictable path, so a schematic's SnP reference survives a re-run.</summary>
    public static string ResolveResultKey(EmSetup setup)
        => ResultsWriter.SanitizeFileNameComponent(
            setup.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(setup.LayoutRef));

    /// <summary>
    /// The <c>.npy</c>'s stem, and the reason it is NOT <see cref="ResolveResultKey"/>.
    ///
    /// <para><b>Owner report, 2026-08-11: "running an EM sim also over-writes the .npy file — that
    /// file is for schematic simulation results, not EM results."</b> Correct, and the mechanism is a
    /// NAME COLLISION rather than anything EM-specific. <c>results/</c> is one flat, shared folder
    /// (R-res-0), a schematic writes <c>results/&lt;schematicKey&gt;.npy</c>, and an EM setup created
    /// beside a cell is named after that same cell — so cell <c>MLin</c>'s schematic and its EM setup
    /// both resolved to <c>results/MLin.npy</c> and the second run silently replaced the first.
    /// <c>RunResultsWriter</c>'s own note records that its <c>.source</c> collision
    /// marker was dropped because two SCHEMATICS can no longer collide; an EM setup is a third
    /// producer that convention never accounted for.</para>
    ///
    /// <para><b>The <c>.npy</c> is NOT dropped, because it carries results the <c>.sNp</c> cannot.</b>
    /// Touchstone holds S and nothing else; the <c>.npy</c> holds the whole <c>DataSet</c> including
    /// the diagnostics group that makes a wrong answer diagnosable — <c>tline</c>'s Zc / Gamma /
    /// Eeff / AttenDbPerM / Rpul / Lpul / Gpul / Cpul for the cross-section kernel, and
    /// <c>planar</c>'s Cpul / CalElectricalDeg / DeembedResidual / DeembedRejected /
    /// DeembedErrorFloor / CalibrationUsable and CalQuasiStatic for the full-wave one. Not writing it would lose every
    /// one of those.</para>
    ///
    /// <para>The <c>.sNp</c> keeps its own unsuffixed name deliberately: it is the artifact a
    /// schematic REFERENCES by path, and renaming it would orphan every existing reference.</para>
    /// </summary>
    public const string NpyKeySuffix = "_em";

    /// <inheritdoc cref="NpyKeySuffix"/>
    public static string ResolveNpyKey(EmSetup setup) => ResolveResultKey(setup) + NpyKeySuffix;

    /// <summary>
    /// Extract → CanSolve → Solve → write. Never throws: an engine failure is captured into
    /// <see cref="EmRunStatus.EngineError"/>, matching <c>SchematicRunService.RunNetlist</c>.
    /// </summary>
    /// <param name="control">Progress and cancellation, or null for neither. Threaded straight
    /// through to the kernel: a full-wave sweep is the longest thing this application does, so it
    /// reports the point count AND what the current point is doing (see <see cref="RunControl"/>'s
    /// own note on why one counter is not enough here).</param>
    /// <summary>
    /// The refusal a setup gets when it declares an internal port — a delta gap or a via to ground
    /// — and the chosen analysis is the uniform-line kernel. Shared by the run and by the panel's
    /// live blocking reason, so the two cannot word it differently.
    /// </summary>
    /// <summary>Kept as the name the tests and call sites already use; the sentence itself now
    /// lives once, in <see cref="EmDiagnostics"/>.</summary>
    internal static string InternalPortNeedsFullWave(string kernelName) =>
        EmDiagnostics.InternalPortNeedsFullWave(kernelName).Render();

    /// <param name="maxCores">The solver's core cap, or null for Automatic (unbounded — the
    /// behaviour every run had before the control existed). <b>An argument rather than a preference
    /// read</b> (brief-cli-em-verb.md R-emcli-3): the GUI passes
    /// <c>EmSolveCorePreference.Preferred</c>, a headless run passes nothing, and this file stays on
    /// the far side of the UI firewall. Clamped by <see cref="EmSolveCores.Sanitise"/> exactly as a
    /// stored value is, so a caller cannot ask for more cores than the machine has. It enters no
    /// provenance hash (R-emp-7), because it cannot change an answer (R-emp-8).</param>
    /// <param name="confirmMemory">brief-em3d-21 R-em3d21-2b — asked, with the verdict (its sentence, and since
    /// brief-em3d-97 the <c>.wslconfig</c> it names, which the panel offers to raise instead), when
    /// a 3D Palace run's memory estimate is past 150 % of this machine's: true starts it anyway. The
    /// panel shows a dialog; the CLI answers with <c>--force</c>. Null refuses such a run. Called on the
    /// run's own thread, before Gmsh and again before Palace (once the mesh's size is known).</param>
    /// <param name="device">brief-em3d-136 — where a 3D run's Palace solves. A machine setting and an ARGUMENT, on
    /// <paramref name="maxCores"/>' terms: the GUI passes its preference, <c>em --device</c> its flag, everything else
    /// the CPU. It enters no provenance hash.</param>
    /// <param name="memoryCeilingBytes">brief-emi-10 R-emi10-4 — the user's memory limit for a 3D solver, or null for this
    /// machine's memory. A machine setting and an ARGUMENT, on <paramref name="maxCores"/>' terms: the GUI passes its
    /// preference, <c>em --memory-limit</c> its flag, everything else nothing. It can lower the ceiling, never raise it past
    /// physical memory. It enters no provenance hash.</param>
    /// <param name="emergeDevice">brief-emi-9 — where an EMerge leg factorises; Palace's <paramref name="device"/>'s terms.</param>
    public static EmRunResult Run(
        EmSetup            setup,
        EmLayoutSource?    source,
        string             resultsRoot,
        CancellationToken  ct = default,
        RunControl?        control = null,
        int?               maxCores = null,
        Func<CircuitRF.Design.Em3d.Em3dMemoryVerdict, bool>? confirmMemory = null,
        CircuitRF.Design.Em3d.PalaceDevice device = CircuitRF.Design.Em3d.PalaceDevice.Cpu,
        long?              memoryCeilingBytes = null,
        CircuitRF.Design.Em3d.EmergeDevice emergeDevice = CircuitRF.Design.Em3d.EmergeDevice.Auto,
        EmRunTarget?       target = null)
    {
        try
        {
            if (target?.Remote is { } away && source is { Technology: not null } && control?.MeshOnly != true)
            {
                if (CircuitRF.Design.Em3d.HostEmRun.Run(away, new(setup, resultsRoot, target) { Layout = source, Device = device, EmergeDevice = emergeDevice }, control, ct) is { } there)
                    return there;
                if (away.RunHere) target = target with { Remote = null };
            }
            EmResultPorts? resultPorts = null;
            if (target?.Remote is { } remote && source is { Technology: not null })
                remote.Record = r => CircuitRF.Design.Em3d.Em3dCollect.KeepLayout(r, setup, source, resultsRoot, target, device, emergeDevice, maxCores);
            var result = RunCore(setup, source, resultsRoot, ct, control, maxCores, confirmMemory, device, memoryCeilingBytes, emergeDevice, target,
                                 ports => resultPorts = ports);
            // brief-lcp-7 R-lcp7-2 — a run that built component ports writes its _cosim netlist, Planar and 3D alike, and with Create
            // schematic on makes the _cosim cell in place of _sim: a TermG on a part's port has no part on it.
            result = WithCoSim(WithPassivity(result), setup, resultsRoot, target?.WriteCoSim == false ? null : resultPorts is { ComponentPorts: true } built ? built.Ports : null);
            string? cellDir = source is null ? null : CellFolder.SiblingView(target?.Remote?.OriginalOf(source.AbsolutePath) ?? source.AbsolutePath, ViewType.Layout, ViewType.Schematic).CellDir;
            return WithCell(result with { ResultPorts = resultPorts?.Ports }, setup, resultsRoot, cellDir, resultPorts?.Ports,
                            () => source is null ? new Dictionary<int, EmPortFace>() : EmSnpSchematic.FacesOf(source, setup));
        }
        catch (OperationCanceledException)
        {
            // A stopped run is a normal outcome, not a failure — and it wrote nothing, because every
            // write in this file happens after the solve it belongs to. Reported as its own status so
            // the caller can say "stopped" rather than "the EM solve failed".
            var cancelled = EmDiagnostics.Cancelled();
            return new EmRunResult(EmRunStatus.Cancelled, null, null, null, null, null,
                cancelled.Render(), [], Diagnostic: cancelled);
        }
    }

    /// <summary>
    /// brief-em3d-42 R-em3d42-6 — a setup run on a <c>.c3d</c>: an embedded setup (named by
    /// <see cref="CircuitRF.Design.ThreeD.C3dSetups.ForRun"/>), or a <c>.cem</c> whose LayoutRef names the
    /// document (<paramref name="fromCem"/>). THIS door, beside <see cref="Run"/>, because a 3D run goes behind
    /// one door only: the same discovery, lowering, memory check, execution and results as a layout's, from
    /// the same body — only what builds the problem differs. A planar setup is refused: a <c>.c3d</c> has no
    /// stackup for a planar kernel.
    /// </summary>
    /// <summary>brief-dfr36-1 R-dfr36-1-3 — the mesh in <paramref name="setup"/>'s run folder against the document as it is now, by
    /// the door a run takes: the problem it would assemble, or the thermal lowering, and the script that gives.</summary>
    public static CircuitRF.Design.Em3d.Em3dMeshCurrency MeshCurrency(EmSetup setup, CircuitRF.Design.ThreeD.C3dDocument document, string documentPath,
                                                                      string? workspaceCws, string resultsRoot,
                                                                      CircuitRF.Design.ThreeD.C3dElaborator? elaborator = null, bool fromCem = false)
    {
        if (setup.IsThermal)
            return CircuitRF.Design.Thermal.ThermalRunService.MeshCurrency(setup, document, documentPath, workspaceCws, resultsRoot, elaborator);
        var generated = CircuitRF.Design.ThreeD.C3dProblemAssembly.Assemble(setup, document, documentPath, workspaceCws, elaborator, fromCem);
        return generated.Problem is { } problem ? CircuitRF.Design.Em3d.Em3dRunService.MeshCurrency(problem, setup, resultsRoot)
                                                : CircuitRF.Design.Em3d.Em3dMeshCurrency.Stale;
    }

    public static EmRunResult RunThreeDView(
        EmSetup            setup,
        CircuitRF.Design.ThreeD.C3dDocument document,
        string             documentPath,
        string?            workspaceCws,
        string             resultsRoot,
        CancellationToken  ct = default,
        RunControl?        control = null,
        int?               maxCores = null,
        Func<CircuitRF.Design.Em3d.Em3dMemoryVerdict, bool>? confirmMemory = null,
        bool               fromCem = false,
        IReadOnlyList<(string Name, string Expr)>? circuitSets = null,
        CircuitRF.Design.Em3d.PalaceDevice device = CircuitRF.Design.Em3d.PalaceDevice.Cpu,
        long?              memoryCeilingBytes = null,
        CircuitRF.Design.Em3d.EmergeDevice emergeDevice = CircuitRF.Design.Em3d.EmergeDevice.Auto,
        CircuitRF.Design.ThreeD.C3dElaborator? elaborator = null,
        EmRunTarget?       target = null)
    {
        if (control is { Token: var t } && t.CanBeCanceled) ct = t;
        if (target?.Remote is { } elsewhere && control?.MeshOnly != true && !(setup.IsThermal && fromCem))
        {
            if (CircuitRF.Design.Em3d.HostEmRun.Run(elsewhere, new(setup, resultsRoot, target)
                { Document = document, DocumentPath = documentPath, WorkspaceCws = workspaceCws, FromCem = fromCem, Sets = circuitSets ?? [], Device = device, EmergeDevice = emergeDevice },
                control, ct) is { } there)
                return there;
            if (elsewhere.RunHere) target = target with { Remote = null };
        }
        // brief-em3d-73 R-em3d73-5a — a thermal setup is never run as an EM one: from a .cem it is refused outright (D1).
        // brief-em3d-74 — embedded, circuitRF's own thermal solver runs it, behind this same door (D2).
        if (setup.IsThermal)
        {
            if (!fromCem)
                return CircuitRF.Design.Thermal.ThermalRunService.Run(setup, document, documentPath, workspaceCws, resultsRoot, ct, control, circuitSets);
            var d = EmDiagnostics.Forwarded("thermal", CircuitRF.Design.ThreeD.C3dThermal.CemRefusal);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null, d.Render(), [], Diagnostic: d);
        }
        if (!setup.Is3D)
        {
            var d = EmDiagnostics.Forwarded("c3d-planar", $"This setup is a planar analysis, and {CircuitRF.Design.ThreeD.C3dSetups.PlanarRefusal}.");
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null, d.Render(), [], Diagnostic: d);
        }
        if (fromCem && CemCylindricalRefusal(setup) is { } cemCylinder) return cemCylinder;
        // brief-em3d-114 R-em3d114-2e — a multi-terminal wave port is refused by its solver before anything is looked for or
        // meshed, as every capability refusal is (a static solve reads no wave port, so it is not asked).
        if (!setup.IsStatic3D && CircuitRF.Design.Em3d.Em3dRunService.TerminalPortRefusal(setup.Solver3D,
                [.. document.Ports.Where(p => p.Model && p.Kind == CircuitRF.Engine.Em3d.Em3dPortKind.Wave && p.Terminals is { Count: >= 2 })
                                  .Select(p => (CircuitRF.Design.ThreeD.C3dPorts.Label(p), p.Terminals!.Count))],
                lumpedPorts: document.Ports.Any(p => p.Model && p.Kind == CircuitRF.Engine.Em3d.Em3dPortKind.Lumped) || setup.ComponentPorts.Count > 0) is { } terminalPorts)
        {
            var d = EmDiagnostics.Forwarded(CircuitRF.Design.Em3d.Em3dRunService.TerminalPortsSource, terminalPorts);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null, d.Render(), [], Diagnostic: d);
        }
        // brief-sdl-8 R-sdl8-2 — an EM-cell evaluation hands its own: placed layouts regenerated in memory, VARs at the point.
        elaborator ??= new CircuitRF.Design.ThreeD.C3dElaborator();
        try
        {
            // brief-em3d-87 R-em3d87-2 — the inputs are hashed when the problem is assembled (an edit during the solve makes its
            // result stale) and kept beside the result once it exists: here, so Simulate and `circuitrf em` keep the same record
            // through the one door. brief-em3d-98 R-em3d98-2 — per LEG, as each completes (or does not converge), so a Both run
            // whose openEMS leg is cancelled still keeps Palace's record; a leg that did not finish keeps none.
            CircuitRF.Design.ThreeD.C3dRunInputs? inputs = null;
            CircuitRF.Design.Layout.Em3d.Em3dGenerationResult? assembled = null;
            var notKept = new List<string>();
            // brief-em3d-145 R-em3d145-15 — a run collected later is built again from what was sent.
            var away = target?.Remote;
            string readPath = away?.Reading(documentPath) ?? documentPath;
            string? readCws = workspaceCws is null ? null : away?.Reading(workspaceCws) ?? workspaceCws;
            if (away is not null)
                away.Record = r => CircuitRF.Design.Em3d.Em3dCollect.KeepDocument(r, setup, document, documentPath, workspaceCws, assembled?.FilesRead ?? [], fromCem,
                                                                                 resultsRoot, target!, device, emergeDevice, maxCores);
            var result = CircuitRF.Design.Em3d.Em3dRunService.Run(setup, s =>
                {
                    var generated = CircuitRF.Design.ThreeD.C3dProblemAssembly.Assemble(s, document, readPath, readCws, elaborator, fromCem);
                    if (generated.Ok) inputs = CircuitRF.Design.ThreeD.C3dRunInputs.Take(document, documentPath, generated.FilesRead, away is null ? null : away.OriginalOf);
                    assembled = generated;
                    return generated;
                },
                resultsRoot, ct, control, maxCores, confirmMemory, (_, dir) =>
                {
                    try { inputs?.KeepIn(dir); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { notKept.Add(e.Message); }
                }, device, memoryCeilingBytes, emergeDevice, target,
                CircuitRF.Design.ThreeD.C3dPersistence.Serialize(document));
            foreach (string why in notKept)
                result = result with { Warnings = [.. result.Warnings, $"The run's inputs could not be kept, so its result cannot be called stale: {why}"] };
            result = WithCoSim(WithPassivity(result), setup, resultsRoot, target?.WriteCoSim == false ? null : assembled?.CoSimPorts);
            // R-cp6-2 — a run with component ports makes its _cosim cell: a TermG on a part's port has no part on it.
            return WithCell(result with { ResultPorts = assembled?.ResultPorts }, setup, resultsRoot, CellFolder.SiblingView(documentPath, ViewType.ThreeD, ViewType.Schematic).CellDir,
                            assembled?.ResultPorts, () => EmSnpSchematic.FacesOf(document));
        }
        catch (OperationCanceledException)
        {
            var cancelled = EmDiagnostics.Cancelled();
            return new EmRunResult(EmRunStatus.Cancelled, null, null, null, null, null,
                cancelled.Render(), [], Diagnostic: cancelled);
        }
    }

    /// <summary>
    /// brief-dfr31-4 — a finished run whose setup asks for it makes <c>&lt;setup&gt;_sim</c> in the workspace the results
    /// root belongs to (its parent: <c>&lt;workspace&gt;/results</c> in the GUI and headless alike). Only a run that wrote a
    /// Touchstone has anything to make it from; any other says why nothing was made.
    /// </summary>
    /// <summary>
    /// The cell a finished run's Create SnP schematic makes: with Include pre-existing schematic components on and a Primary
    /// schematic in <paramref name="cellDir"/>, <c>&lt;stem&gt;_sch</c> built from it (brief-isc-1); otherwise the <c>_cosim</c> cell of a
    /// run with component ports, or the <c>_sim</c> cell. One cell per run.
    /// </summary>
    /// <param name="cellDir">The cell the EM document belongs to; null for a loose document.</param>
    /// <param name="ports">Every port the run solved, in its order; null when the route gives none (a cross-section run).</param>
    internal static EmRunResult WithCell(EmRunResult result, EmSetup setup, string resultsRoot, string? cellDir,
                                        IReadOnlyList<EmCoSimPort>? ports, Func<IReadOnlyDictionary<int, EmPortFace>> faces)
    {
        if (!setup.CreateSnpSchematic || result.Status != EmRunStatus.Ok || result.MeshOnly is not null) return result;
        string? fallback = null;
        string? snp = result.SnpPath ?? result.Outputs?.FirstOrDefault(o => o.Kind == "touchstone")?.Path;
        bool hasSnp = snp is not null && File.Exists(snp);
        // A run with component ports and no Touchstone has said so through its netlist's sentence, and makes no cell.
        if (result.CoSim is not null && !hasSnp) return result;
        // brief-icp-5 R-icp5-5 — a nested cut instance is not in the top schematic, and an abutting pin's node is not one of its
        // nets: the cell is drawn from the co-simulation netlist, which holds both, and the run says so.
        if (setup.IncludeSchematicComponents && result.CoSim is { Text: not null } && ports is not null && EmCoSimNetlist.DrawnFromNetlist(ports))
            fallback = $"The cell is drawn from {EmCoSimNetlist.FileNameFor(setup)} rather than from the schematic: a part on a component port " +
                       "or a cell instance cut out of the run is inside a sub-cell, or a cut instance joins another directly, and the top " +
                       "schematic holds neither.";
        else if (setup.IncludeSchematicComponents)
        {
            if (!hasSnp)
                return result with
                {
                    SnpSchematic = new EmSnpSchematicResult(EmSnpSchematicOutcome.NotCreated, EmSchematicWithParts.CellNameFor(setup), null,
                        "No schematic was created: this run wrote no Touchstone, and an SnP block reads one."),
                };
            string workspace = Path.GetDirectoryName(Path.GetFullPath(resultsRoot))!;
            if (EmSchematicWithParts.Create(workspace, setup, cellDir, snp!, ports, SafeFaces(faces), out fallback) is { } made)
                return result with { SnpSchematic = made };
        }
        var withCell = result.CoSim is { } cosim
            ? result with
            {
                SnpSchematic = cosim.Text is { } text
                    ? EmCoSimNetlist.CreateCell(Path.GetDirectoryName(Path.GetFullPath(resultsRoot))!, setup, text, snp!, result.RecordPath)
                    : new EmSnpSchematicResult(EmSnpSchematicOutcome.NotCreated, EmCoSimNetlist.CellNameFor(setup), null, $"No schematic was created for this run. {cosim.Sentence}"),
            }
            : WithSnpSchematic(result, setup, resultsRoot, faces);
        return fallback is not null && withCell.SnpSchematic is { } r ? withCell with { SnpSchematic = r with { Sentence = fallback + " " + r.Sentence } } : withCell;
    }

    private static IReadOnlyDictionary<int, EmPortFace> SafeFaces(Func<IReadOnlyDictionary<int, EmPortFace>> faces)
    {
        try { return faces(); }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { return new Dictionary<int, EmPortFace>(); }
    }

    private static EmRunResult WithSnpSchematic(EmRunResult result, EmSetup setup, string resultsRoot,
                                                Func<IReadOnlyDictionary<int, EmPortFace>> faces)
    {
        if (!setup.CreateSnpSchematic || result.Status != EmRunStatus.Ok || result.MeshOnly is not null) return result;
        string cellName = EmSnpSchematic.CellNameFor(setup);
        string? snp = result.SnpPath ?? result.Outputs?.FirstOrDefault(o => o.Kind == "touchstone")?.Path;
        if (snp is null || !File.Exists(snp))
            return result with
            {
                SnpSchematic = new EmSnpSchematicResult(EmSnpSchematicOutcome.NotCreated, cellName, null,
                    "No SnP schematic was created: this run wrote no Touchstone, and an SnP block reads one."),
            };
        string workspace = Path.GetDirectoryName(Path.GetFullPath(resultsRoot))!;
        IReadOnlyDictionary<int, EmPortFace> portFaces;
        try { portFaces = faces(); }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { portFaces = new Dictionary<int, EmPortFace>(); }
        return result with { SnpSchematic = EmSnpSchematic.Create(workspace, setup, snp, portFaces) };
    }

    /// <summary>
    /// brief-emb-1 R-emb1-7 — a finished driven run whose setup built component ports writes <c>&lt;setup&gt;_cosim.cnl</c> in the
    /// workspace the results root belongs to, whatever else the setup asks, and with its Create schematic on the same circuit as a
    /// <c>&lt;setup&gt;_cosim</c> cell (R-cp6-2).
    /// </summary>
    /// <param name="ports">The result's ports with their parts (<see cref="EmCoSimNetlist.PortsOf(IReadOnlyList{CircuitRF.Engine.Em3d.Em3dPort}, CircuitRF.Design.ThreeD.C3dDocument, CircuitRF.Design.ThreeD.C3dComponentPortBuild)"/>
    /// for a 3D run, brief-lcp-7's Planar overload for a planar one); null when the run built no component port.</param>
    /// <summary>The share of σ_max(S) above 1 a row may carry before it is called not passive: an open structure's own
    /// discretisation noise lands below it (the planar solve's own tolerance).</summary>
    internal const double PassivityTolerance = 1e-3;

    /// <summary>
    /// The written Touchstone's rows that are not a passive network (σ_max(S) above 1 + <see cref="PassivityTolerance"/>, measured
    /// against a uniform real reference), as a warning on the run naming each frequency and the worst value. The planar solve says
    /// this of its de-embedded points itself, with its cause, and that run is left as it is; every other run (a 3D solver's, a
    /// planar run that was not de-embedded) used to publish such rows in silence.
    /// </summary>
    internal static EmRunResult WithPassivity(EmRunResult result)
    {
        if (result.Status != EmRunStatus.Ok || result.SnpPath is not { } path || !File.Exists(path)
            || result.Warnings.Any(w => w.StartsWith("NOT PASSIVE", StringComparison.Ordinal))) return result;
        SNP snp;
        try { snp = TouchstoneIO.ReadFile(path, readComments: false); }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or UnauthorizedAccessException) { return result; }
        var mats = NetworkMetrics.FullUniformReal(snp.Matrices, [.. Enumerable.Repeat(snp.Z0, snp.Ports)]);
        var over = new List<(double Hz, double Sigma)>();
        for (int f = 0; f < mats.Length && f < snp.Frequencies.Length; f++)
            if (RFNetwork.Passivity(mats[f]) is var sigma && sigma > 1 + PassivityTolerance) over.Add((snp.Frequencies[f], sigma));
        if (over.Count == 0) return result;
        var worst = over.MaxBy(o => o.Sigma);
        return result with
        {
            Warnings = [.. result.Warnings,
                $"NOT PASSIVE: {over.Count} of {snp.Frequencies.Length} row(s) of {Path.GetFileName(path)} have σ_max(S) > 1, at " +
                $"{PlanarSolve.FrequencyList(over.Select(o => o.Hz).ToList())}; worst {worst.Sigma:F4} at {PlanarSolve.FrequencyList([worst.Hz])}. " +
                "A passive structure cannot do that, so the excess is the solve, not the design: do not use those rows."],
        };
    }

    private static EmRunResult WithCoSim(EmRunResult result, EmSetup setup, string resultsRoot, IReadOnlyList<EmCoSimPort>? ports)
    {
        if (ports is null || result.Status != EmRunStatus.Ok || result.MeshOnly is not null ||
            setup.Is3D && setup.Problem3D != CircuitRF.Engine.Em3d.Em3dProblemType.Driven)
            return result;
        string? snp = result.SnpPath ?? result.Outputs?.FirstOrDefault(o => o.Kind == "touchstone")?.Path;
        if (snp is null || !File.Exists(snp))
            return result with { CoSim = new EmCoSimResult(EmSnpSchematicOutcome.NotCreated, null,
                "No co-simulation netlist was written: this run wrote no Touchstone, and its board block reads one.") };
        string workspace = Path.GetDirectoryName(Path.GetFullPath(resultsRoot))!;
        // The cell, when Create schematic asks for one, is WithCell's: brief-isc-1 makes it from the schematic in its place.
        var cosim = EmCoSimNetlist.Write(workspace, setup, snp, result.RecordPath, ports);
        // brief-icp-5 — a cut instance's terminal left open or a placeholder in its place is the run's warning too.
        var extra = cosim.Warnings.Where(w => !result.Warnings.Contains(w)).ToList();
        return extra.Count == 0 ? result with { CoSim = cosim } : result with { CoSim = cosim, Warnings = [.. result.Warnings, .. extra] };
    }

    /// <summary>brief-em3d-120 C5 — a .cem's openEMS setup asking for a cylindrical grid, refused before anything is looked for.</summary>
    private static EmRunResult? CemCylindricalRefusal(EmSetup setup)
    {
        if (CircuitRF.Design.Em3d.Em3dSolvers.Of(setup.Solver3D).Select(s => s.CemRefusal(setup)).FirstOrDefault(r => r is not null) is not { } why)
            return null;
        var d = EmDiagnostics.Forwarded("openems-cylindrical-cem", why);
        return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null, d.Render(), [], Diagnostic: d);
    }

    private static EmRunResult RunCore(
        EmSetup            setup,
        EmLayoutSource?    source,
        string             resultsRoot,
        CancellationToken  ct,
        RunControl?        control,
        int?               maxCores,
        Func<CircuitRF.Design.Em3d.Em3dMemoryVerdict, bool>? confirmMemory,
        CircuitRF.Design.Em3d.PalaceDevice device,
        long?              memoryCeilingBytes,
        CircuitRF.Design.Em3d.EmergeDevice emergeDevice,
        EmRunTarget?       target,
        Action<EmResultPorts>? coSimPorts = null)
    {
        // One token, not two. RunControl bundles cancellation WITH progress precisely so a caller
        // wires both once; where a control is supplied its token is authoritative and the bare `ct`
        // parameter is the fallback for callers (tests, headless drivers) that pass neither.
        if (control is { Token: var t } && t.CanBeCanceled) ct = t;

        var warnings = new List<string>();
        var notes    = new List<string>();
        var errors   = new List<string>();

        // brief-em3d-73 D1 — a .cem holds no thermal setup.
        if (setup.IsThermal)
        {
            var d = EmDiagnostics.Forwarded("thermal", CircuitRF.Design.ThreeD.C3dThermal.CemRefusal);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null, d.Render(), warnings, Diagnostic: d);
        }

        if (source is null)
        {
            var d = EmDiagnostics.NoLayout(setup.LayoutRef);
            return new EmRunResult(EmRunStatus.NoLayout, null, null, null, null, null,
                d.Render(), warnings, Diagnostic: d);
        }

        if (source.Technology is null)
        {
            var d = EmDiagnostics.NoTechnology(setup.LayoutRef);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                d.Render(), warnings, Diagnostic: d);
        }

        // brief-em3d-3 — a 3D setup never falls through to a planar kernel (overview §1g).
        // brief-em3d-7 R-em3d7-1a — it is run behind this door, which stays the only one: the discovery
        // checks (brief 6) come first there, then the backend. Nothing below this line changes for a
        // planar setup.
        if (setup.Is3D && CemCylindricalRefusal(setup) is { } cemCylinder) return cemCylinder;
        if (setup.Is3D)
            return CircuitRF.Design.Em3d.Em3dRunService.Run(setup, source, resultsRoot, ct, control, maxCores, confirmMemory, device,
                                                            memoryCeilingBytes, emergeDevice, target,
                                                            g =>
                                                            {
                                                                var p = g.ResultPorts ?? (g.Problem is { } solved ? EmCoSimNetlist.PortsOf(solved.Ports) : null);
                                                                if (p is not null) coSimPorts?.Invoke(new EmResultPorts(p, g.CoSimPorts is not null));
                                                            });

        // ── A .cem WRITTEN BEFORE THE TYPE MOVED TO THE DRAWING ─────────────────────────────────
        //
        // In memory, writing nothing: a build machine handed an un-migrated pair must produce the
        // answer the application produces, and it must not modify the tree it was given to analyse.
        // The editor applies the SAME migration as a real, undoable layout edit — see
        // EmPortKindMigration for why one door rather than two readers.
        if (EmPortKindMigration.ApplyInMemory(source.View.Shapes, setup.PortKinds) is > 0 and var moved)
            notes.Add($"{moved} port type(s) in this EM setup were carried onto the layout's own port " +
                      "labels, which is where a port's type lives. Open the layout to see them; saving " +
                      "it makes the move permanent.");

        double[] freqs;
        try
        {
            freqs = setup.ExpandFrequencies();
        }
        catch (Exception ex)
        {
            var d = EmDiagnostics.FrequencySweepUnresolvable(ex.Message);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                d.Render(), warnings, Diagnostic: d);
        }

        if (freqs.Length == 0)
        {
            var d = EmDiagnostics.FrequencySweepEmpty();
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                d.Render(), warnings, Diagnostic: d);
        }

        double fMax = 0;
        foreach (double f in freqs) fMax = Math.Max(fMax, f);

        // ── R-res-1: the ONE place a kernel is chosen, and its reason is in the notes ──────────
        //
        // Both extractors run on every launch, because the registry needs BOTH verdicts to word
        // either outcome — an explicit cross-section setup that gets refused has to be told that the
        // planar kernel accepts the geometry, and an explicit planar one has to be told when the
        // cheap kernel would have done. Extraction is geometry-only and costs nothing next to a
        // solve; this is not the expensive half.
        // Flattened, exactly as the editor's own Refresh does — the run and the panel must never
        // disagree about what geometry the setup is pointed at.
        var pre = Extract(setup, source, fMax);
        var (geometry, crossSection, planar, choice) =
            (pre.Geometry, pre.CrossSection, pre.Planar, pre.Choice);

        if (pre.EarlyRefusal is { } internalPort)
        {
            // The geometry notes are the only ones worth carrying to a refusal this early — the
            // choice's reason names a kernel that is not going to run.
            AddFindings(EmFindings.AsNotes(geometry.Notes), notes, warnings);
            return new EmRunResult(EmRunStatus.Refused, null, crossSection.Readback, null, null, null,
                internalPort.Render(), warnings, Notes: notes, Errors: errors,
                Kind: choice.Kind, KernelName: choice.KernelName, Diagnostic: internalPort);
        }

        // EM-SEV R-emsev-1 — the findings are SPLIT here, by the class the producer attached, into
        // the two lists this result has carried since the 2026-08-09 report that most of the EM run's
        // Messages rows were wearing the warning icon and should be information. That split was made
        // with the only tool available then — which list a call site happened to append to —
        // and every extraction sentence landed in `notes` regardless of what it said. A run that
        // deleted half the user's circuit reported it three times, correctly, at the weight of the
        // core count.
        AddFindings(pre.Findings, notes, warnings);

        if (!choice.Ok)
        {
            var d = EmDiagnostics.Forwarded("analysis-choice", choice.Refusal);
            return new EmRunResult(EmRunStatus.Refused, null, crossSection.Readback, null, null, null,
                choice.Refusal, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }

        // ANT-12 — the one combination the panel can express and this kernel cannot honour. The far
        // field belongs to the planar kernel; a cross-section solve returns a uniform line's RLGC and
        // has no currents on artwork to transform. Said out loud rather than silently ignored, which
        // is the same rule the resonance search follows in RunPlanar below.
        if (setup.RadiationPattern && choice.Kind == EmAnalysisKind.CrossSection)
            warnings.Add("The radiation pattern is on but this run used the cross-section " +
                         "(quasi-static) kernel, which solves a uniform transmission-line " +
                         "cross-section and has no radiating artwork to transform. No pattern was " +
                         "computed. Set Analysis to the planar (full-wave) kernel.");

        if (choice.Kind == EmAnalysisKind.Planar)
            return RunPlanar(setup, source, resultsRoot, planar, freqs, choice, warnings, notes, errors, ct, control, maxCores,
                             confirmMemory, memoryCeilingBytes, target, coSimPorts);

        var extraction = crossSection;
        var problem = extraction.Problem!;
        var kernel  = new QuasiStaticKernel(setup.DispersionCorrection);
        var paths = EmResultPaths.Planar(resultsRoot, setup, target?.TouchstoneDestination);
        EmResultStaging.RemoveLeftovers(paths);

        var verdict = kernel.CanSolve(problem);
        if (!verdict.Ok)
        {
            var d = EmDiagnostics.Forwarded("kernel", verdict.Reason);
            return new EmRunResult(EmRunStatus.Refused, null, extraction.Readback, null, null, null,
                verdict.Reason, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }

        EmSolveResult solved;
        try
        {
            control?.BeginStage("solving the cross-section");
            solved = kernel.SolveDetailed(problem, setup.Mesh, freqs, ct,
                EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron));
            control?.Tick(freqs.Length);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var d = EmDiagnostics.SolveFailed(ex.Message);
            return new EmRunResult(EmRunStatus.EngineError, null, extraction.Readback, null, null, null,
                d.Render(), warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }

        // R-em-16: the engine's own report is surfaced verbatim, never re-worded.
        notes.AddRange(solved.MeshReport.Notes);
        notes.AddRange(solved.Rlgc.Notes);
        // R-gen-5: the mode-coupling residual is a per-SOLVE number — the extractor could not have
        // made it, because it does not know the frequencies.
        if (solved.SolveNotes is { } sn) notes.AddRange(sn);

        // R-em-20: compare BEFORE overwriting — the whole point is to tell the user their schematic
        // has been reading stale s-parameters, which is only knowable from the file about to be replaced.
        string snpPath = paths.SnpPath(problem.Ports.Count);
        if (EmSnpProvenance.DescribeStaleness(snpPath, problem, setup.Mesh) is { } staleWarning)
            warnings.Add(staleWarning);

        // R-cp1-3 — staged, then renamed into place, so a write that fails leaves the previous result as it was.
        var published = EmResultStaging.PublishRun(new EmPublishRequest(
            paths, problem.Ports.Count, solved.Data, setup, target, choice.KernelName, "", "cpu",
            new EmResultMesh(solved.MeshReport.SegmentsPerConductor.Sum() + solved.MeshReport.SegmentsPerInterface.Sum(), "segments",
                             solved.MeshReport.UnknownCount),
            [.. problem.Ports.Select(p => new EmResultPort
            {
                Number = p.Number, Name = p.Conductor, Z0Re = p.Z0.Real, Z0Im = p.Z0.Imaginary, Kind = EmResultPort.Plane,
            })],
            (stagedBase, stamp) => { WriteSnp(solved.Data, stagedBase, problem, setup, stamp); return null; }), errors);

        return new EmRunResult(EmRunStatus.Ok, solved.Data, extraction.Readback, solved.MeshReport,
                               published.Npy, published.Snp, null, warnings, Notes: notes, Errors: errors, Kind: choice.Kind, KernelName: choice.KernelName,
                               RecordPath: published.Record);
    }

    // ── The planar branch, behind the registry (R-res-1) ───────────────────────────────────────

    /// <summary>
    /// Kernel B's run, structurally identical to kernel A's: extract → ports → CanSolve → solve →
    /// staleness → <c>.npy</c> → <c>.snp</c>. <b>R-res-6: the same <c>DataSet</c> shape, the same
    /// predictable <c>.snp</c> path, the same writer.</b> Nothing new is minted here — a second
    /// naming convention would orphan every schematic reference the first one made.
    ///
    /// <para><b>PORTS ARE ASKED BEFORE <c>CanSolve</c>, AND THE ORDER IS THE POINT</b> (user report,
    /// 2026-09-18). Both are prerequisites, so whichever is asked first is the one a user with two
    /// problems ever reads — and a board with NO PORT LABELS AT ALL got the kernel's via
    /// electrical-length paragraph instead of "this layout has no port labels". The port refusal is
    /// about something the user did or did not draw; the kernel's verdict is a physics limit on a
    /// structure there is, as yet, no reason to solve. Port extraction is geometry-only and costs
    /// nothing, and by this line <c>PlanarExtractor</c> has already refused every no-metal case, so
    /// nothing is lost by asking it first. <see cref="Preview"/> and the EM panel's own
    /// <c>BlockingReason</c> order the two the same way for the same reason.</para>
    /// </summary>
    /// <summary>brief-icp-2 R-icp2-5 — a cut instance's pin port as the record carries it: the instance's path, the pin, the cell.</summary>
    private static EmResultPort CutRecord(EmResultPort r, EmPlanarComponentPort cut)
    {
        r.Part = cut.Refdes;
        // brief-icp-4 — a pin-referenced port records its reference pin after its own, as a footprint part's gap port does.
        r.Pins = cut.Pin is { } pin ? [pin, .. cut.ReferencePin is { } rp ? new[] { rp } : []] : null;
        r.Cell = cut.Cell;
        return r;
    }

    /// <summary>Each Planar port as its header line says it (<see cref="EmPortHeader"/>): a component port by what it is built on, a
    /// drawn port by its label, with the net the layout's schematic gives it.</summary>
    private static List<EmPortHeaderRow> PlanarHeaderRows(IReadOnlyList<PlanarPort> ports, IReadOnlyList<LabelShape> labels,
                                                          EmPlanarComponentPortBuild? build, string clayPath,
                                                          IReadOnlyList<string>? levelNames = null)
    {
        var nets = EmPortHeader.SchematicNets(clayPath);
        return [.. ports.Select((p, i) =>
        {
            var label = i < labels.Count ? labels[i] : null;
            var c = build?.Ports.FirstOrDefault(c => c.Ok && c.Number == p.Number);
            string what = c?.Name ?? (label?.Text is { Length: > 0 } t ? t : $"P{p.Number}");
            // A nested cut instance's SchematicId names a part of its parent's schematic, not this one's.
            string? net = c is null ? label?.Net is { Length: > 0 } ln ? ln : nets(label?.SchematicId, null)
                        : c.Cutout ? (c.Refdes.Contains('/') ? null : nets(c.SchematicId, c.Pin))
                        : c.Nets.Positive;
            string reference = c is { ReferencePin: { } rp } ? $"{c.Refdes}.{rp}"
                             : p.IsConductorReferenced ? "second conductor"
                             : p.IsBetweenLevels && levelNames is not null && p.NegativeLayerIndex is int neg && neg < levelNames.Count
                                 ? $"level {levelNames[neg]}"
                             : "ground";
            return new EmPortHeaderRow(p.Number, what, net, reference, p.Kind == PlanarPortKind.Edge && !p.Uncalibrated);
        })];
    }

    /// <summary>brief-icp-10 — the signal that a planar run is past memory only because of its calibration standards.</summary>
    private sealed class StandardsPastMemoryException(string message) : Exception(message);

    /// <summary>
    /// brief-icp-10 — <paramref name="admit"/>, except that a run the memory check would stop (or ask about) while it calibrates
    /// drawn edge ports is solved once more with those ports Uncalibrated (<see cref="StandardsPastMemoryException"/>, caught by
    /// <see cref="RunPlanar"/>): an Uncalibrated Port grows no feed lead and builds no calibration standard, and on a die over a
    /// thick substrate with its ground on the back those two are what the memory goes on — a lead and a standard are several
    /// substrate heights long, millimetres against a layout of micrometres. Measured on an open SiGe kit's cascode: 87,692
    /// unknowns with the leads against 1,940 without. The retry is admitted as before, so a structure too large on its own is
    /// still refused, by its own figure. A run with no calibrated drawn edge port is untouched.
    /// </summary>
    private static Func<PlanarRunSize, string?> StandardsFallback(bool already, IReadOnlyList<LayoutShape> labels,
                                                                  Func<PlanarRunSize, string?> admit, long limitBytes, bool machineLimit)
        => size =>
        {
            if (!already && PlanarMemoryCheck.Evaluate(size, limitBytes, machineLimit).Level == CircuitRF.Design.Em3d.Em3dMemoryLevel.Severe)
            {
                UncalibratedCopies(labels, out var switched);
                if (switched.Count > 0)
                {
                    string need = size.DenseResidentBytes is { } total
                        ? $"about {CircuitRF.Design.Em3d.MachineMemory.Format(total)} at each frequency point" +
                          (size.StandardBytes > 0 ? $", {CircuitRF.Design.Em3d.MachineMemory.Format(size.StandardBytes)} of it for the calibration standards" : "")
                        : $"{size.Unknowns:N0} unknowns";
                    throw new StandardsPastMemoryException(
                        $"Port(s) {string.Join(", ", switched)} are solved as Uncalibrated Ports: driven against the ground plane at their " +
                        "cut and not de-embedded, so each launch is in the result. Calibrated, with the feed leads and calibration " +
                        $"standards that takes, this run has {size.Unknowns:N0} unknowns and needs {need}, past " +
                        $"{(machineLimit ? "this machine's memory limit of" : "this machine's")} {CircuitRF.Design.Em3d.MachineMemory.Format(limitBytes)}; " +
                        "a lead and a standard are several substrate heights long, which on a die over a thick substrate is far larger " +
                        "than the layout. Mark a port Uncalibrated yourself to keep this choice, or solve on a machine with the memory " +
                        "for its calibration.");
                }
            }
            return admit(size);
        };

    /// <summary>
    /// The sentence a run gives when its calibrated drawn ports are refused for their feeds' clearance, but the pre-solve check
    /// (<see cref="Preflight"/>, what <c>check</c> and the EM panel say) predicted those ports Uncalibrated for the memory their
    /// calibration standards need: the run then solves them Uncalibrated, as said, rather than refusing what the check passed.
    /// Null when the check predicted no such thing, and the refusal stands.
    /// </summary>
    internal static string? ClearanceFallback(EmSetup setup, EmLayoutSource source, RunControl? control, long? memoryCeilingBytes,
                                             PlanarFeedClearanceRefusedException refused)
    {
        string? predicted;
        try
        {
            predicted = Preflight(setup, source, control, memoryCeilingBytes).Warnings
                .FirstOrDefault(w => w.Contains(PlanarMemoryCheck.WillBeUncalibrated, StringComparison.Ordinal));
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
        if (predicted is null) return null;
        var fmt = EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron);
        string breaches = string.Join("; ", refused.Breaches.Select(b => b.Breach(fmt)));
        return predicted.Replace(PlanarMemoryCheck.WillBeUncalibrated, "are solved as Uncalibrated Ports, as the pre-solve check said", StringComparison.Ordinal) +
               (breaches.Length > 0 ? $" Calibrated, their feeds are not isolated either ({breaches}), which would have refused the run." : "");
    }

    /// <summary>brief-icp-10 — <paramref name="shapes"/> with each drawn edge port that returns through the ground plane replaced by a
    /// copy marked Uncalibrated; <paramref name="switched"/> names them by their label text.</summary>
    private static IReadOnlyList<LayoutShape> UncalibratedCopies(IReadOnlyList<LayoutShape> shapes, out List<string> switched)
    {
        var list = new List<string>();
        var copied = shapes.Select(s =>
        {
            if (s is not LabelShape { IsPort: true, PortUncalibrated: false } l
                || l.PortKind is { } k && k != CircuitRF.Engine.Mom.PlanarPortKind.Edge
                || l.PortReference == LayoutPortReference.SecondConductor) return s;
            var c = (LabelShape)LayoutGeometry.Clone(l);
            c.PortUncalibrated = true;
            list.Add(l.Text);
            return (LayoutShape)c;
        }).ToList();
        switched = list;
        return copied;
    }

    private static EmRunResult RunPlanar(
        EmSetup setup, EmLayoutSource source, string resultsRoot,
        PlanarExtractionResult extraction, double[] freqs, EmKernelChoice choice,
        List<string> warnings, List<string> notes, List<string> errors,
        CancellationToken ct, RunControl? control = null, int? maxCores = null,
        Func<CircuitRF.Design.Em3d.Em3dMemoryVerdict, bool>? confirmMemory = null,
        long? memoryCeilingBytes = null, EmRunTarget? target = null,
        Action<EmResultPorts>? coSimPorts = null, bool drawnPortsUncalibrated = false)
    {
        int warningsAt = warnings.Count, notesAt = notes.Count, errorsAt = errors.Count;
        var problem = extraction.Problem!;
        var kernel  = new PlanarKernel();
        var paths = EmResultPaths.Planar(resultsRoot, setup, target?.TouchstoneDestination);
        EmResultStaging.RemoveLeftovers(paths);
        var lengthFmt = EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron);

        // D3 — the ports come from the layout's own IsPort labels, and an ambiguous one is refused
        // by name rather than guessed (R-res-5).
        // brief-dfr26-7 R-dfr26-7-3: the top level's port labels and every port a placed component declares.
        // brief-lcp-1 R-lcp1-4: and the setup's component ports, a delta gap across each part's strip.
        var portLabels = EmComponentPorts.Collect(source, setup);
        notes.AddRange(portLabels.Notes);
        warnings.AddRange(portLabels.Warnings);
        // brief-icp-10 — the retry below: every drawn edge port solved Uncalibrated, on COPIES of its label (the layout is not touched).
        var portShapes = drawnPortsUncalibrated ? UncalibratedCopies(portLabels.Shapes, out _) : portLabels.Shapes;
        var ports = portLabels.Refusal is { } duplicate
            ? EmPortExtractionResult.No(duplicate)
            : EmPortExtraction.Extract(
                portShapes, problem, source.DbuPerMicron, portLabels.Z0For(setup),
                source.View.DisplayUnit,
                EmPortExtraction.DefaultGroundPathWidthM(source.Technology), source.Technology);

        notes.AddRange(ports.Notes);
        if (!ports.Ok)
        {
            var d = EmDiagnostics.Forwarded("ports", ports.Refusal);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                ports.Refusal, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }

        ports = EmPlaneShifts.Apply(ports, source.DbuPerMicron, out var unusedDeembed, switched: drawnPortsUncalibrated);
        warnings.AddRange(unusedDeembed);

        string partialPath = EmPartialPoints.PathFor(paths, ports.Ports.Count);
        // Other solves on this machine share its cores and memory: said before the sweep starts, and this run registered so
        // the next one started here says so too.
        // Streamed rather than kept with the result: it is about this machine at this moment, not about the answer. A run
        // started over with its ports uncalibrated is still inside the first one, which is registered: it is not another solve.
        if (!drawnPortsUncalibrated && control?.Notes is { } say && control.MeshOnly != true
            && CircuitRF.Design.Em3d.ActiveSolves.RunningWarning(CircuitRF.Design.Em3d.MachineMemory.PhysicalBytes) is { } busy)
            say(new RunNote(true, busy));
        using var running = control?.MeshOnly == true || drawnPortsUncalibrated ? null
            : CircuitRF.Design.Em3d.ActiveSolves.RegisterHere("planar", Path.GetDirectoryName(Path.GetFullPath(paths.SnpBase))!);
        var verdict = kernel.CanSolve(problem, lengthFmt);
        if (!verdict.Ok)
        {
            var d = EmDiagnostics.Forwarded("kernel", verdict.Reason);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                verdict.Reason, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }

        PlanarKernelResult solved;
        try
        {
            // Until M2 this passed `null`, so NOTHING in PlanarSolveSettings/PlanarFillSettings was
            // reachable from the EM panel — including adaptive frequency sampling, which exists
            // precisely so the default 101-point sweep is not 80 minutes to three hours (L8d/L9d
            // measured 48 s and 71.9 s per de-embedded point). It is ON by default; see
            // EmSetup.AdaptiveSampling for the accuracy measurement that makes that safe.
            // M1 (R-emp-6): the core cap is a MACHINE preference, so it is never read from the .cem.
            // It arrives as an ARGUMENT (R-emcli-3) — the GUI passes EmSolveCorePreference.Preferred,
            // a headless run passes nothing. Null (Automatic) reproduces the unbounded behaviour every
            // run had before the control existed, and it enters no provenance hash (R-emp-7) because
            // it cannot change an answer (R-emp-8).
            // M5 (2026-08-14): the accelerator is a SECOND fill-settings term, so the two are composed
            // through one base rather than each branching off `PlanarSolveSettings.Default.Fill` —
            // written as two independent ternaries, turning on the accelerator would silently discard
            // the direct vertical kernel, which is exactly the sort of quiet setting loss this panel
            // has been bitten by before.
            var fill = PlanarSolveSettings.Default.Fill ?? PlanarFillSettings.Default;
            if (setup.DirectVerticalKernel) fill = fill with { DirectVerticalKernel = true };
            if (setup.AcceleratedSolve)     fill = fill with { Aim = PlanarAimSettings.Default };
            if (setup.SimdFactor)           fill = fill with { FactorKernel = PlanarFactorKernel.Simd };
            if (setup.WallDerivativeTable)  fill = fill with { TabulateWallDerivative = true };
            if (setup.ReuseViaWeights)      fill = fill with { ReuseViaWeights = true };
            if (setup.ShareShallowImages)   fill = fill with { ShareShallowImages = true };
            fill = fill with { ReducedNearMixed = true };   // the same integral as the direct rule's, ~100× fewer samples
            fill = fill with { OffsetRemainders = true };   // P13, likewise: ~8× fewer samples on a near pair

            var solveSettings = PlanarSolveSettings.Default with
            {
                Adaptive = setup.AdaptiveSampling
                    ? PlanarAdaptiveSettings.Default with
                      {
                          // ANT-9. Nested inside the adaptive settings because the search seeds
                          // itself from the interpolant refinement already built — see the combo
                          // note below for what happens when the panel asks for one without the
                          // other.
                          Search = setup.ResonanceSearch ? PlanarResonanceSettings.Default : null,
                          Sampler = setup.AdaptiveSampler,
                      }
                    : null,
                MaxDegreeOfParallelism = EmSolveCores.Sanitise(maxCores),
                // ANT-12 — the far field's FIRST user-reachable switch. Null (off) is the behaviour
                // every run had before this line existed; set, the pattern rides along with the
                // solve the sweep already pays for at every point that was actually solved.
                // PlanarFarFieldSettings.Default is a 1 degree x 1 degree hemisphere and the whole
                // metric registry, which is deliberately not tunable from the panel: a pattern with
                // no numbers attached is half an answer, and the metrics cost a fraction of one
                // frequency point's own solve.
                // A pattern at EVERY frequency the sweep asked for, not at one. Left to its own
                // default the far field produces a single pattern at freqs[0] — the BOTTOM of the
                // sweep, which on an antenna is the one frequency nobody wants: measured on the
                // shipped 5.8 GHz example, 5.3 GHz reports 22.6 % radiation efficiency against 60 %
                // at resonance, and both numbers are correct about different questions. Each request
                // is mapped to the nearest point that was actually SOLVED and the set is deduplicated
                // by index, so with adaptive sampling on this is a pattern at every solved point
                // rather than one per requested point.
                //
                // AND IT IS NOT FREE — say the real number rather than the comfortable one. A
                // pattern is an exact O(N) sum per direction with no second fill and no second
                // factorisation, but a 1 degree x 1 degree hemisphere is 32,760 directions and at
                // N = 1,611 that measured ~6.4 s against ~4.6 s for the de-embedded solve it rides
                // on — MORE than the point it is attached to, not a fraction of it. End to end on
                // the shipped 5.8 GHz example: the same 21-point sweep took 1 m 37 s with one
                // pattern and 3 m 45 s with twenty-one. That is the price of the switch, and it is
                // paid only when the user asks for it.
                //
                // The reference power rides along because TRP and peak EIRP are the only ABSOLUTE
                // quantities in the metric registry — every other one is a ratio and needs no
                // excitation to be absolute against. See PlanarMetricSettings for the whole of why.
                FarField = setup.RadiationPattern
                    ? PlanarFarFieldSettings.Default with
                      {
                          FrequenciesHz = freqs,
                          Metrics = PlanarMetricSettings.Default with
                                    { ReferenceInputPowerDbm = setup.ReferenceInputPowerDbm },
                      }
                    : null,
                // LFE — the edge port's return reaches the DUT and every calibration standard
                // through the fill settings (PlanarFillSettings.EdgePortReturn says why there). Only
                // the SeriesGap spelling keeps the pre-LFE object, so that path stays the arithmetic
                // it always was.
                Fill = setup.DirectVerticalKernel || setup.AcceleratedSolve || setup.SimdFactor || setup.WallDerivativeTable ||
                       setup.ReuseViaWeights || setup.ShareShallowImages ||
                       setup.EdgePortReturn != PlanarEdgePortReturn.SeriesGap
                    ? fill with { EdgePortReturn = setup.EdgePortReturn }
                    : PlanarSolveSettings.Default.Fill,
                // PCAL2 — `Deembed` is DELIBERATELY NOT SET from the setup any more, and the .cem
                // field that used to set it is gone. It stays at the engine default (on). For an
                // edge port the raw solve is an open circuit rather than a degraded answer, and for
                // every other port kind de-embedding is already inert, so there was no third case
                // the switch preserved — EmSetup.LegacyRawSolveRequested carries the whole finding
                // and the measurement behind it. The engine flag itself is untouched and is still
                // how the far-field and resonance paths ask for the raw current distribution.
                //
                // The one that remains is the explicit, self-declaring way past the clearance
                // refusal below — it publishes a de-embedded answer, not an uncalibrated one.
                DeembedOutsideCalibrationValidity = setup.DeembedOutsideCalibrationValidity,
                // The run's size against this machine, once the mesh it will solve is final: a warning
                // past 75 %, and past 100 % the question Simulate asks (--force headless). Against the
                // machine's own memory limit when one is set (Settings ▸ Solvers, `em --memory-limit`),
                // which every solver is held to.
                Admit = StandardsFallback(drawnPortsUncalibrated, portLabels.Shapes,
                    PlanarMemoryCheck.Admitter(confirmMemory, warnings,
                                               memoryCeilingBytes ?? CircuitRF.Design.Em3d.Em3dMemoryScope.Physical,
                                               machineLimit: memoryCeilingBytes is not null, firm: CircuitRF.Design.Em3d.Em3dMemoryScope.Hosted is not null),
                    memoryCeilingBytes ?? CircuitRF.Design.Em3d.Em3dMemoryScope.Physical, memoryCeilingBytes is not null),
            };
            // A sweep of several points keeps each solved one on disk as it goes, so a run killed part way keeps them.
            if (freqs.Length > 1 && control?.MeshOnly != true)
            {
                EmPartialPoints.Remove(partialPath);
                // Said with the first point it holds, not before: a run declined for its size writes none.
                var write = EmPartialPoints.Writer(partialPath, [.. ports.Ports.Select(p => p.Z0)]);
                bool said = false;
                solveSettings = solveSettings with
                {
                    SolvedSoFar = points =>
                    {
                        write(points);
                        if (said || points.Count == 0) return;
                        said = true;
                        control?.Notes?.Invoke(new RunNote(false, EmPartialPoints.Note(partialPath)));
                    },
                };
            }
            // ANT-9 — the one combination the panel can express and the engine cannot honour. The
            // search bisects toward a zero crossing of Im(Z_in) that it finds in the interpolant
            // adaptive refinement builds; with adaptive sampling off there is no interpolant and
            // nothing to seed from. Left off, and SAID, rather than quietly doing nothing — which
            // is the failure mode this repository has been bitten by more than once.
            // A legacy `.cem` asked for something this no longer does. Said, rather than honoured
            // and rather than ignored: the file's stored answer was an open circuit at every edge
            // port, so running it as written is not an option — but changing what a document asks
            // for without saying so is the failure mode this repository keeps paying for.
            if (setup.LegacyRawSolveRequested)
                warnings.Add("This EM setup carries \"Deembed\": false, a setting that has been " +
                             "REMOVED, and the run below is de-embedded. That switch published the " +
                             "raw delta-gap solve, which is not the structure's response with a " +
                             "launch included — at an edge port the cut sits one cell inside the " +
                             "drawn metal, so the port drives an isolated sliver and reads as an " +
                             "OPEN. Measured on a plain 3.8 mm microstrip it gave S11 = +1 and " +
                             "S21 = -107 dB, and doubling the line's length moved S11 in the fourth " +
                             "decimal. Saving this setup drops the field.");

            if (setup.ResonanceSearch && !setup.AdaptiveSampling)
                warnings.Add("The resonance search is on but adaptive frequency sampling is off, so " +
                             "the search has been left off too: it seeds itself from the interpolant " +
                             "adaptive sampling builds, and with every point solved there is nothing " +
                             "for it to seed from. Turn adaptive sampling on to use it.");

            var lengthFormat = EmLengthFormat.For(source.View.DisplayUnit, source.DbuPerMicron);
            // CAP-1 — with no memory limit of its own, the setup's DENSE ceiling is sized on this
            // machine (the machine-wide limit, else physical memory) rather than on a constant. Handed
            // down in the mesh settings, so the engine stays a pure function of what it is given; the
            // provenance stamp below still reads setup.PlanarMesh, and a limit is in no hash anyway.
            var meshSettings = PlanarMemoryCheck.WithMachineCeiling(
                setup.PlanarMesh, memoryCeilingBytes, CircuitRF.Design.Em3d.Em3dMemoryScope.Physical);
            solved = kernel.Solve(problem, meshSettings, ports.Ports, freqs, solveSettings, ct, control,
                                  lengthFormat);
        }
        catch (OperationCanceledException) { throw; }
        catch (PlanarFeedClearanceRefusedException ex)
        {
            // The pre-solve check said these drawn ports are solved Uncalibrated, because their calibration standards are past memory;
            // the run asks the clearance question first and would refuse what the check passed. It does what the check said.
            if (!drawnPortsUncalibrated && ClearanceFallback(setup, source, control, memoryCeilingBytes, ex) is { } fallback)
            {
                warnings.RemoveRange(warningsAt, warnings.Count - warningsAt);
                notes.RemoveRange(notesAt, notes.Count - notesAt);
                errors.RemoveRange(errorsAt, errors.Count - errorsAt);
                warnings.Add(fallback);
                return RunPlanar(setup, source, resultsRoot, extraction, freqs, choice, warnings, notes, errors, ct, control, maxCores,
                                 confirmMemory, memoryCeilingBytes, target, coSimPorts, drawnPortsUncalibrated: true);
            }
            // PCAL2/R-pcal2-1 — a REFUSAL, reported the way the mesh ceiling directly below is
            // reported and for the same reason: it reads as "this geometry cannot be de-embedded,
            // and here is the quantity that says so", not as "circuitRF broke". No .sNp is written
            // because nothing past this point runs, which is the whole point — a note does not
            // survive onto the file and the file is what the next person opens.
            var d = EmDiagnostics.Forwarded("port-clearance", ex.Message);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                ex.Message, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }
        catch (StandardsPastMemoryException ex)
        {
            // brief-icp-10 — the run is past memory only because of its calibration standards, and fits without them: solved again
            // with every drawn edge port Uncalibrated, and said, rather than refused (or swapping) for a de-embedding that cannot run
            // here. The usual case is a die over a thick substrate with its ground on the back, where a standard's feed is hundreds of
            // micrometres against a layout of tens.
            warnings.RemoveRange(warningsAt, warnings.Count - warningsAt);
            notes.RemoveRange(notesAt, notes.Count - notesAt);
            errors.RemoveRange(errorsAt, errors.Count - errorsAt);
            warnings.Add(ex.Message);
            return RunPlanar(setup, source, resultsRoot, extraction, freqs, choice, warnings, notes, errors, ct, control, maxCores,
                             confirmMemory, memoryCeilingBytes, target, coSimPorts, drawnPortsUncalibrated: true);
        }
        catch (PlanarRunDeclinedException ex)
        {
            // The memory check declined the run (not confirmed, or no one to ask): a refusal, with
            // the check's own sentence, and nothing was filled. It is what a board past the memory limit
            // meets now that no memory limit refuses at the mesh, so it carries the ceiling's pointer
            // (R-as8-6) — the case that pointer exists for.
            string declined = MeshCeilingRefusal(ex.Message);
            var d = EmDiagnostics.Forwarded("memory", declined);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                declined, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }
        catch (PlanarPortCollisionRefusedException ex)
        {
            // Two of the user's port labels landed on one cut. The user's geometry, so a refusal
            // rather than an EngineError — the same treatment, and for the same reason, as the feed
            // clearance above. See PlanarPorts.ResolveAll.
            var d = EmDiagnostics.Forwarded("ports", ex.Message);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                ex.Message, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }
        catch (PlanarPlaneShiftRefusedException ex)
        {
            // The setup's own statement on a port that cannot carry it: a refusal, and nothing was filled. A run started over with
            // its drawn ports uncalibrated has no measured line either, and the reason it was is already in its warnings.
            string refused = drawnPortsUncalibrated
                ? ex.Message + " This run solves the drawn ports uncalibrated, for the reason in its warnings."
                : ex.Message;
            var d = EmDiagnostics.Forwarded("ports", refused);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                refused, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }
        catch (PlanarThickMetalRefusedException ex)
        {
            // Never a fall-back to the sheet: the setup asked for thick metal, so a run that cannot carry it says so.
            var d = EmDiagnostics.Forwarded("mesh", ex.Message);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                ex.Message, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }
        catch (PlanarBandRefusedException ex)
        {
            // PCM-6 — Boundary cells = Band on a run the band cannot serve (the accelerated solve, a multi-level or layered
            // layout, a port on an oblique edge). The user's setting, so a refusal naming it, carrying the mesh when one was
            // built so its count is still reported.
            if (ex.Report is { } r) notes.AddRange(r.Notes);
            var d = EmDiagnostics.Forwarded("mesh", ex.Message);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                ex.Message, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, PlanarMesh: ex.Report, Diagnostic: d);
        }
        catch (PlanarLocalGridRefusedException ex)
        {
            // PMS-4 — the local grid built a mesh the solve cannot read yet. The user's setting, so a refusal naming it.
            var d = EmDiagnostics.Forwarded("mesh", ex.Message);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                ex.Message, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }
        catch (PlanarMeshRefusedException ex)
        {
            // R17's ceiling is a REFUSAL, not a crash, and its diagnosis lives in the mesh report's
            // notes rather than in its one-sentence message (owner report, 2026-08-14: a user was
            // handed the ceiling and the megabytes with none of the sentences that say why the count
            // is what it is, and turned the one knob the message named — which on that geometry
            // changes nothing). Reporting it as EngineError was the second half of the same problem:
            // it reads as "circuitRF broke" when the answer is "this mesh is too big, and here is the
            // quantity that made it that big".
            notes.AddRange(ex.Report.Notes);
            string refusal = MeshCeilingRefusal(ex.Message);
            var d = EmDiagnostics.Forwarded("mesh-ceiling", refusal);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null,
                refusal, warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }
        catch (Exception ex)
        {
            var d = EmDiagnostics.SolveFailed(ex.Message);
            return new EmRunResult(EmRunStatus.EngineError, null, null, null, null, null,
                d.Render(), warnings, Notes: notes, Errors: errors, Kind: choice.Kind,
                KernelName: choice.KernelName, Diagnostic: d);
        }

        // R-em-16, unchanged for kernel B: the engine's own notes go out verbatim — and, since
        // EM-SEV, into the list its own class names. The level-separation warning rides here.
        AddFindings(solved.Findings, notes, warnings);
        AddFindings(PlanarMeshConnectivity.Check(problem, solved.MeshReport.Mesh), notes, warnings);

        // D9/R-res-9 — compare BEFORE overwriting, exactly as kernel A does.
        string snpPath = paths.SnpPath(ports.Ports.Count);
        if (EmSnpProvenance.DescribeStaleness(snpPath, problem, setup.PlanarMesh, ports.Ports, SamplerUsed(setup), SolveTerms(setup))
            is { } staleWarning)
            warnings.Add(staleWarning);

        // R-cp1-3 — staged, then renamed into place, so a write that fails leaves the previous result as it was.
        var published = EmResultStaging.PublishRun(new EmPublishRequest(
            paths, ports.Ports.Count, solved.Data, setup, target, choice.KernelName, PlanarKernel.ModelRevision, "cpu",
            new EmResultMesh(solved.MeshReport.CellCount, "cells", solved.MeshReport.UnknownCount),
            [.. ports.Ports.Select((p, i) => new EmResultPort
            {
                Number = p.Number,
                Name = i < ports.SourceLabels.Count && ports.SourceLabels[i].Text is { Length: > 0 } label ? label : $"P{p.Number}",
                Z0Re = p.Z0.Real, Z0Im = p.Z0.Imaginary,
                // LVP-1 — a port between two levels has a pad for its negative end, as a delta gap does.
                Kind = p.Kind == PlanarPortKind.InternalDeltaGap || p.IsBetweenLevels ? EmResultPort.Gap : EmResultPort.Plane,
                Uncalibrated = p.Uncalibrated,
                // brief-paa-2 R-paa2-8 — where the run placed the port, in the layout's metres.
                Position = new EmResultPortPosition { X = p.Location.X, Y = p.Location.Y },
            }).Select(r => portLabels.ComponentBuild?.Ports.FirstOrDefault(c => c.Ok && c.Cutout && c.Number == r.Number) is { } cutPort
                ? CutRecord(r, cutPort) : r)],
            (stagedBase, stamp) =>
            {
                WritePlanarSnp(solved.Data, stagedBase,
                               problem, setup, ports.Ports, solved.Solve,
                               // MIM-10 — the port map goes on the FILE, built from the extraction's own
                               // index-aligned labels rather than re-derived from the numbers.
                               [.. EmSnpProvenance.PortMap([.. problem.Layers.Select(l => l.Name)],
                                                           ports.Ports, ports.SourceLabels,
                                                           source.DbuPerMicron, source.View.DisplayUnit),
                                .. EmPortHeader.Lines(PlanarHeaderRows(ports.Ports, ports.SourceLabels, portLabels.ComponentBuild, source.AbsolutePath, [.. problem.Layers.Select(l => l.Name)]),
                                                      EmPortHeader.FrequenciesOf(solved.Data))], stamp);
                return null;
            })
            {
                PartPorts = EmPartsOpen.PositionsOf(ports.Ports, p => portLabels.ComponentBuild?.Ports.Any(c => c.Ok && !c.Connector && c.Number == p.Number) == true),
            }, errors);

        // brief-lcp-7 R-lcp7-2 — the component ports this run solved, for its co-simulation netlist; R-lcp7-4 — and why that netlist
        // reads the Touchstone when a pattern was asked for and none could be stored.
        // brief-isc-1 — every solved port goes to the caller, so a cell made from the schematic can wire them by number; only a run
        // that built a component port writes the _cosim netlist.
        bool componentPortsBuilt = portLabels.ComponentBuild is { WritesCoSim: true };
        coSimPorts?.Invoke(new EmResultPorts(EmCoSimNetlist.PortsOf(ports.Ports, ports.SourceLabels, portLabels.ComponentBuild), componentPortsBuilt));
        if (componentPortsBuilt)
        {
            if (setup.RadiationPattern && solved.Solve?.FarField is null &&
                solved.MeshReport.Mesh.Bases.Any(b => b.Direction == PlanarBasisDirection.Z || b.AttachesToGround))
                notes.Add(PlanarCoSimNoPatternNote);
        }

        if (published.Snp is not null) EmPartialPoints.Remove(partialPath);

        return new EmRunResult(EmRunStatus.Ok, solved.Data, null, null, published.Npy, published.Snp, null,
                               warnings, Notes: notes, Errors: errors,
                               Kind: choice.Kind, KernelName: choice.KernelName,
                               PlanarMesh: solved.MeshReport, PlanarSolve: solved.Solve,
                               CurrentDensity: solved.CurrentDensity, PlanarPorts: solved.Ports,
                               RecordPath: published.Record);
    }

    /// <summary>brief-lcp-7 R-lcp7-4 — a Planar run with component ports asked for a radiation pattern on a board with vias: the planar far
    /// field does not radiate vertical current, so no pattern is stored and the co-simulation netlist's board is an SnP block.</summary>
    public const string PlanarCoSimNoPatternNote =
        "No radiation pattern was stored, so the co-simulation netlist's board block reads the Touchstone rather than EM Field Data: " +
        "the planar far field does not radiate vertical current, and this board's mesh carries some (a via or a ground attachment).";

    /// <summary>The same exporter, the same options, the planar provenance stamp (D9).</summary>
    private static void WritePlanarSnp(
        DataSet data, string snpBasePath, PlanarProblem problem, EmSetup setup,
        IReadOnlyList<PlanarPort> ports, PlanarSolveResult? solve = null,
        IReadOnlyList<string>? portMap = null, string? stamp = null)
    {
        string? group = null;
        foreach (var g in data.Groups)
            if (data.CubesIn(g).ContainsKey("S")) { group = g; break; }
        if (group is null) throw new InvalidOperationException("the solved DataSet carries no S cube");

        var opts = new TouchstoneExportOptions(
            Z0Ohms:         EmPartialPoints.FileReferenceOhms([.. ports.Select(p => p.Z0)]),
            Digits:         10,
            DigitFormat:    'g',
            MatrixFormat:   MatrixFormat.RI,
            HeaderComments: EmSnpProvenance.BuildHeader(
                problem, setup.PlanarMesh, ports,
                setup.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(snpBasePath),
                ProvenanceLayout(setup), DateTimeOffset.Now,
                // PCAL2/R-pcal2-2 — the caveat rides on the FILE, because the finding was that the
                // file outlives the notes. Empty on every run that did not de-embed outside the
                // calibration's validity, so an ordinary .sNp is byte-identical to one written
                // before this existed.
                EmSnpProvenance.ValidityCaveats(solve),
                portMap, stamp, solve?.UnknownCount, SamplerUsed(setup), SolveTerms(setup)));

        Directory.CreateDirectory(Path.GetDirectoryName(snpBasePath)!);

        var result = TouchstoneExporter.Export(
            data, group, opts,
            pinnedIndexByAxis:    new Dictionary<string, int>(),
            allSweepFiles:        false,
            baseFilePathNoSuffix: snpBasePath);

        if (result.Status != TouchstoneExportStatus.Ok)
            throw new InvalidOperationException($"Touchstone export returned {result.Status}.");
    }

    /// <summary>The sampler a planar run actually used, which the provenance hash carries: bisection whenever adaptive
    /// sampling is off, because then no sampler chose anything.</summary>
    private static PlanarFrequencySampler SamplerUsed(EmSetup setup) =>
        setup.AdaptiveSampling ? setup.AdaptiveSampler : PlanarFrequencySampler.Bisection;

    /// <summary>The solver options that move S by round-off and ride on the provenance hash, each only when off its default.</summary>
    private static PlanarSolveTerms SolveTerms(EmSetup setup) =>
        new(setup.SimdFactor, !setup.WallDerivativeTable, setup.ReuseViaWeights, !setup.ShareShallowImages);

    /// <summary>The layout line of the provenance stamp — the reference alone, as it always was, or the
    /// reference and the solve region when one is set, so a Touchstone file read months later still
    /// says it describes part of the board. A setup with no region writes the same bytes as before.</summary>
    private static string ProvenanceLayout(EmSetup setup) =>
        setup.SolveRegion is { } r ? $"{setup.LayoutRef} (solve region {Ascii(r.Describe())})" : setup.LayoutRef;

    /// <summary>The Touchstone header is written in an encoding that loses "µ", "–" and "×" (the
    /// reason the header's own first line is ASCII), so the region is spelled in ASCII there.</summary>
    private static string Ascii(string s) => s.Replace("µm", "um").Replace("–", "-").Replace("×", "x");

    /// <summary>R-em-19: uses the existing <c>RfCore.Export.TouchstoneExporter</c>, with the
    /// provenance stamp riding on its new additive <c>HeaderComments</c> option.</summary>
    private static void WriteSnp(DataSet data, string snpBasePath, EmProblem problem, EmSetup setup, string? stamp = null)
    {
        string? group = null;
        foreach (var g in data.Groups)
            if (data.CubesIn(g).ContainsKey("S")) { group = g; break; }
        if (group is null) throw new InvalidOperationException("the solved DataSet carries no S cube");

        var opts = new TouchstoneExportOptions(
            Z0Ohms:         EmPartialPoints.FileReferenceOhms([.. problem.Ports.Select(p => p.Z0)]),
            Digits:         10,
            DigitFormat:    'g',
            MatrixFormat:   MatrixFormat.RI,
            HeaderComments: EmSnpProvenance.BuildHeader(
                problem, setup.Mesh,
                setup.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(snpBasePath),
                ProvenanceLayout(setup), DateTimeOffset.Now, stamp));

        Directory.CreateDirectory(Path.GetDirectoryName(snpBasePath)!);

        var result = TouchstoneExporter.Export(
            data, group, opts,
            pinnedIndexByAxis:    new Dictionary<string, int>(),
            allSweepFiles:        false,
            baseFilePathNoSuffix: snpBasePath);

        if (result.Status != TouchstoneExportStatus.Ok)
            throw new InvalidOperationException($"Touchstone export returned {result.Status}.");
    }
}

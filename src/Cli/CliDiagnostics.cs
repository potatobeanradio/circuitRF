using System.Globalization;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Diagnostics;

namespace CircuitRF.Cli;

/// <summary>
/// The CLI's own refusals, argument errors and forwarded run notes, as coded diagnostics
/// (brief-automation-1-structured-output.md R-aut1-6/R-aut1-7).
///
/// <para><b>Every template here renders to the sentence stderr already printed, character for
/// character.</b> That is the whole constraint: R-aut0-3 says a script parsing stderr today must not
/// notice this landing, and the way to be sure of it is to make the diagnostic the SOURCE of the
/// sentence rather than a second copy of it. Where a call site wrote a prefix (<c>warning: </c>,
/// <c>note: </c>, <c>[circuitRF] </c>) the prefix stays at the call site, because it is a channel
/// convention rather than part of the message.</para>
///
/// <para><b>The ids are permanent.</b> <see cref="Diagnostic"/>'s own remarks are explicit: reword a
/// template freely, change an id and you have made a new diagnostic. <c>CliDiagnosticIdTests</c>
/// exists to turn an accidental id change into a failing test rather than a silently broken caller.
/// The first segment scopes to the producing area — <c>cli.</c> for this program's own argument and
/// file handling, <c>elab.</c> for what elaboration said, <c>lp.</c> for the loadpull verbs,
/// <c>convert.</c> for the interchange verb. <c>em.</c> is not minted here: those already exist in
/// <c>EmDiagnostics</c> and arrive on <c>EmRunResult.Diagnostic</c>.</para>
///
/// <para><b>What is deliberately NOT converted.</b> R-aut1-7 draws the line at the sites this
/// brief's verbs actually reach. Warnings authored deep in the engines still cross as finished
/// English and are wrapped here argument-free, with an honest id, rather than being re-authored or —
/// worse — having arguments invented by parsing the prose back apart. The count that remains is
/// reported in <c>src/Cli/RESOLVED.md</c> rather than left as a guess.</para>
/// </summary>
internal static class CliDiagnostics
{
    // ── arguments and files ──────────────────────────────────────────────────

    /// <summary>A verb invoked with no input file.</summary>
    public static Diagnostic InputRequired(string verb, string what) => Diagnostic.Create(
        "cli.args.input-required",
        DiagnosticSeverity.Error,
        "{verb}: input {what} file required",
        ("verb", verb), ("what", what));

    /// <summary>The input path does not exist.</summary>
    public static Diagnostic FileNotFound(string path) => Diagnostic.Create(
        "cli.input.not-found",
        DiagnosticSeverity.Error,
        "File not found: {path}",
        ("path", path));

    /// <summary><c>--set</c> without an <c>=</c>.</summary>
    /// <summary>
    /// An option the run verb does not read.
    ///
    /// <para><b>Refused rather than ignored, for the reason every other refusal in this file
    /// exists.</b> The five run verbs used to drop an unrecognised flag in silence, and the silence
    /// was not the whole cost: a verb that finds its input by "the first token that does not start
    /// with a dash" then takes the DROPPED flag's VALUE as its input path, so
    /// <c>lp x.cnl --maxmix 3</c> answered <c>File not found: 3</c> — a refusal naming neither the
    /// real problem nor the file the caller actually gave. Where the value was not swallowed, as in
    /// <c>dc x.cnl --set Vg=1</c>, nothing was reported at all and the run answered a different
    /// question than the one asked. <c>convert</c>, <c>new</c>, <c>import</c>, <c>check</c>,
    /// <c>explain</c> and <c>read</c> have refused an unknown option since they were written; this
    /// is the same rule reaching the verbs that predate it.</para>
    /// </summary>
    public static Diagnostic RunUnknownOption(string verb, string option) => Diagnostic.Create(
        "cli.args.unknown-option",
        DiagnosticSeverity.Error,
        "{verb}: unknown option '{option}'.",
        ("verb", verb), ("option", option));

    /// <summary>A second positional where the verb takes one. <c>convert</c>, <c>check</c>,
    /// <c>explain</c> and <c>read</c> have said this since they were written.</summary>
    public static Diagnostic RunMultipleInputs(string verb, string extra) => Diagnostic.Create(
        "cli.args.multiple-inputs",
        DiagnosticSeverity.Error,
        "{verb}: one input file, please — '{extra}' is a second one.",
        ("verb", verb), ("extra", extra));

    public static Diagnostic SetMalformed(string verb, string text) => Diagnostic.Create(
        "cli.args.set-malformed",
        DiagnosticSeverity.Error,
        "{verb}: --set expects name=expr, got '{text}'",
        ("verb", verb), ("text", text));

    /// <summary><c>--pin</c> that is not three parseable numbers.</summary>
    public static Diagnostic PinMalformed(string verb, string text) => Diagnostic.Create(
        "cli.args.pin-malformed",
        DiagnosticSeverity.Error,
        "{verb}: --pin expects start:step:max in dBm, got '{text}'",
        ("verb", verb), ("text", text));

    /// <summary>A Γ grid handed to a pursuit, which searches for its terminations instead of
    /// reading them. Refused rather than ignored: a grid silently not applied is a run that answers
    /// a different question and reports nothing about it.</summary>
    public static Diagnostic GridNotForPursuit() => new(
        "cli.args.grid-not-for-pursuit",
        DiagnosticSeverity.Error,
        "lpp: --grid does not apply to a pursuit — a pursuit SEARCHES for its terminations rather " +
        "than reading a grid. Use --out-grid to say where the terminations it finds are written.");

    /// <summary><c>--out-grid</c> on a loadpull, which reads a grid rather than writing one.</summary>
    public static Diagnostic OutGridNotForLoadpull() => new(
        "cli.args.out-grid-not-for-loadpull",
        DiagnosticSeverity.Error,
        "lp: --out-grid applies to lpp (the pursuit writes a grid; a loadpull reads one).");

    /// <summary>A workspace named by <c>--workspace</c> that is not there.</summary>
    public static Diagnostic WorkspaceNotFound(string path) => Diagnostic.Create(
        "cli.workspace.not-found",
        DiagnosticSeverity.Error,
        "Workspace file not found: {path}",
        ("path", path));

    /// <summary>No verb, or one this program does not have.</summary>
    public static Diagnostic UnknownVerb(string verb) => Diagnostic.Create(
        "cli.verb.unknown",
        DiagnosticSeverity.Error,
        "No such command: '{verb}'",
        ("verb", verb));

    /// <summary>Invoked with nothing at all.</summary>
    public static Diagnostic NoCommand() => new(
        "cli.verb.none",
        DiagnosticSeverity.Error,
        "No command given.");

    // ── running ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The chain selection said no — the netlist declares no analysis of the verb's kind, its chain
    /// is disabled, or the name asked for is not there. The reason is <c>SelectTop</c>'s own
    /// sentence, forwarded rather than re-authored: it names the declared analyses, which is the
    /// part that is actually actionable.
    /// </summary>
    public static Diagnostic NoAnalysis(string verb, string reason) => Diagnostic.Create(
        "cli.analysis.not-selected",
        DiagnosticSeverity.Error,
        "{verb}: {reason}",
        ("verb", verb), ("reason", reason));

    /// <summary>The run threw. The message is the exception's, which is where the only detail is.</summary>
    public static Diagnostic RunFailed(string message) => Diagnostic.Create(
        "cli.run.failed",
        DiagnosticSeverity.Error,
        "Error: {message}",
        ("message", message));

    /// <summary>A <c>.cem</c> that could not be read at all.</summary>
    public static Diagnostic SetupUnreadable(string path, string message) => Diagnostic.Create(
        "cli.em.setup-unreadable",
        DiagnosticSeverity.Error,
        "Could not read '{path}': {message}",
        ("path", path), ("message", message));

    // ── what the shape of a loadpull result says about the run (AUT-9 R-aut9-4/5/6) ──
    //
    // All three are WARNINGS and none of them changes an exit code. A loadpull grid with dead points
    // in it is an ordinary, useful result (LoadpullExitCode says so and gives the reason), and these
    // exist because `status` alone was not a diagnosis — not to turn a report into a failure.

    /// <summary>
    /// Every converged drive step delivered the engine's floor power (R-aut9-4).
    ///
    /// <para><b>This is the run that persuaded a client a working component was broken.</b> A
    /// mis-wired tuner left the bias tee delivering nothing; the run returned
    /// <c>Pout = -300.00 dBm</c> at all 56 drive points, exited <c>status: ok</c> with no
    /// diagnostic, and the client wrote up the model as defective with a minimal reproduction case.
    /// <c>-300 dBm</c> is a sentinel — what <c>10·log10(P)</c> is replaced by when P is zero — and
    /// nothing in the document said so.</para>
    /// </summary>
    public static Diagnostic LoadpullDeviceInert(int steps) => Diagnostic.Create(
        "lp.device-inert",
        DiagnosticSeverity.Warning,
        "The device delivered no power at any drive: all {steps} converged drive step(s) report the " +
        "engine's floor (-300 dBm), which is a sentinel and not a measurement. That usually means " +
        "the device is unbiased or off — check the bias network and the tuner/port wiring before " +
        "reading these figures as a measurement of the device.",
        ("steps", steps));

    /// <summary>
    /// Not one grid point converged a real drive step (R-aut9-5). The counts and the stop-code
    /// distribution are what stderr already carried and the document did not.
    /// </summary>
    public static Diagnostic LoadpullNothingConverged(int attempted, int steps, string stops) => Diagnostic.Create(
        "lp.nothing-converged",
        DiagnosticSeverity.Warning,
        "No grid point converged a drive step: {attempted} point(s) attempted, {steps} drive step(s) " +
        "walked, 0 converged. Stop codes: {stops}.",
        ("attempted", attempted), ("steps", steps), ("stops", stops));

    /// <summary>
    /// The first drive step is far above the tickle, on a run where nothing past the tickle
    /// converged (R-aut9-6). A blanket non-convergence that one parameter fixes should not look
    /// like a broken circuit.
    /// </summary>
    public static Diagnostic LoadpullTickleGap(double tickleDbm, double firstDbm) => Diagnostic.Create(
        "lp.tickle-gap",
        DiagnosticSeverity.Warning,
        "The first drive step is {gap} dB above the tickle ({tickle} dBm to {first} dBm), and " +
        "nothing past the tickle converged. A jump that large breaks the harmonic-balance warm " +
        "start; lower PinStart towards the tickle (--pin <start>:<step>:<max>) and try again before " +
        "concluding the circuit is at fault.",
        ("gap",    (firstDbm - tickleDbm).ToString("G4", System.Globalization.CultureInfo.InvariantCulture)),
        ("tickle", tickleDbm.ToString("G4", System.Globalization.CultureInfo.InvariantCulture)),
        ("first",  firstDbm.ToString("G4",  System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>A <c>.spl</c>/<c>.lpcwave</c> asked of a result that carries no Γ surface.</summary>
    public static Diagnostic NoLoadpullSurface(string extension) => Diagnostic.Create(
        "lp.export.no-surface",
        DiagnosticSeverity.Error,
        "Cannot write {extension}: this result carries no loadpull surface (no GammaLoad cube). " +
        "A pursuit that found no optimum has no follow-on grid to export — use .npy/.mat to " +
        "keep what it did produce.",
        ("extension", extension));

    /// <summary>
    /// An <c>-o</c> whose extension names no format <c>sparam</c> can write (R-aut9-1).
    ///
    /// <para>The alternative this replaces was worse than a refusal: every <c>-o</c> was written as
    /// Touchstone whatever it was called, so a caller who asked for <c>.npy</c> was handed a file
    /// beginning <c>! NOTE:</c> under that name and learned about it only from a later reader's
    /// accurate "expected magic \x93NUMPY". Writing format A to a path named B is the one option
    /// worth removing.</para>
    /// </summary>
    public static Diagnostic SparamSweepNeedsDataFormat(string sweep, string suggestion) => Diagnostic.Create(
        "sparam.sweep.needs-data-format", DiagnosticSeverity.Error,
        "'{sweep}' sweeps this S-parameter analysis, and a Touchstone file has no axis for the sweep. " +
        "Write the result as cubes: -o {suggestion} (.npy, .mat or .txt).", ("sweep", sweep), ("suggestion", suggestion));

    /// <summary><c>dc -o</c> with an extension naming no cube format (brief MC-30 R-mc30-1).</summary>
    public static Diagnostic DcUnsupportedExportFormat(string path, string extension) => Diagnostic.Create(
        "dc.export.unsupported-format",
        DiagnosticSeverity.Error,
        "dc: '{path}' — '{extension}' names no format this verb writes. Write .npy, .mat or .txt.",
        ("path", path), ("extension", extension));

    public static Diagnostic SparamUnsupportedExportFormat(string path, string extension) => Diagnostic.Create(
        "sparam.export.unsupported-format",
        DiagnosticSeverity.Error,
        "sparam: '{path}' — '{extension}' names no format this verb writes. Write a Touchstone " +
        "(.s1p … .s99p, and the default with no -o; .ts for version 2.1), or .npy, .mat, .txt for the cubes.",
        ("path", path), ("extension", extension));

    /// <summary>
    /// A Touchstone was asked for from a run that produced no S — a port-less WSProbe run
    /// (brief-wsprobe-1 R-wsp1-6, R-wsp1-12(a)). Refused naming the spellings that DO carry the
    /// result, because the run is not empty: its wsp cubes are exactly what a cube file holds.
    /// </summary>
    /// <summary>
    /// DFR27-2 R-dfr27-2-3: the result's ports are the Terms' own numbers, and they are not 1…N.
    /// Touchstone numbers ports by position, so writing one would renumber them in silence; the
    /// sentence is <see cref="RfCore.Data.DataSetBuilder.GappedPortsRefusal"/>, shared with every
    /// other Touchstone writer.
    /// </summary>
    public static Diagnostic SparamGappedPorts(string path, string reason) => Diagnostic.Create(
        "sparam.export.gapped-ports",
        DiagnosticSeverity.Error,
        "sparam: {reason} Nothing was written to '{path}'.",
        ("reason", reason), ("path", path));

    public static Diagnostic SparamNoSParameters(string path) => Diagnostic.Create(
        "sparam.export.no-s-parameters",
        DiagnosticSeverity.Error,
        "sparam: the run has no S-parameters (no Port/Term — only WSProbe outputs), so there is no " +
        "Touchstone to write for '{path}'. Write the cubes instead: -o out.npy, out.mat or out.txt.",
        ("path", path));

    /// <summary>
    /// An <c>--at</c> or a <c>--range</c> whose SPELLING is wrong. Refused before the run, which is
    /// the whole reason it is a separate diagnostic from the one below: the axis names cannot be
    /// checked until there is a result, but <c>--at freq</c> with no value can be, and there is no
    /// reason to make a caller wait for a solve to learn it.
    /// </summary>
    public static Diagnostic NarrowingMalformed(string option, string text) => Diagnostic.Create(
        "cli.narrow.malformed",
        DiagnosticSeverity.Error,
        "{option} '{text}' is malformed. Write --at <axis>=<value> (--at freq=2GHz), " +
        "--range <axis>=<lo>:<hi> (--range freq=1GHz:3GHz), or --format summary|full.",
        ("option", option), ("text", text));

    // A narrowing that could not be honoured against the result that came back — an axis no cube
    // has, or a value that is not one — is NOT declared here: those are
    // RfCore.Export.NarrowingDiagnostics' own (narrow.axis.unknown, narrow.value.malformed,
    // narrow.value.missing, narrow.range.empty, narrow.axis.picked-twice), because the rule about which axes exist belongs
    // where the axes do. They fail the invocation: any file the run wrote is still named in
    // `outputs` and the result's SHAPE still comes back, so nothing is lost — what a caller must
    // not receive is the whole un-narrowed result under the impression that it answers the
    // question asked.

    // ── forwarded, argument-free ─────────────────────────────────────────────
    //
    // R-aut1-7's last clause: where the producing site does not have typed values to hand, wrap the
    // existing sentence with an honest id rather than inventing arguments by parsing prose. Each of
    // these is a whole English sentence authored somewhere below, and the id says only where it came
    // from — which is still enough to filter, group and deduplicate on, and is the entire point.

    /// <summary>Something elaboration reported about itself. Not a problem.</summary>
    public static Diagnostic ElaborationNote(string text) => Diagnostic.Create(
        "elab.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    /// <summary>Something elaboration or an engine wants looked at.</summary>
    public static Diagnostic ElaborationWarning(string text) => Diagnostic.Create(
        "elab.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>Which cell a loose schematic's instance runs with, when the <c>--workspace</c> it is run
    /// from was asked (<c>NetExtractor.HostCellChoice</c>): a warning for two candidate cells, a note
    /// when the workspace's one cell was used because the stored path named nothing.</summary>
    public static Diagnostic HostCellChoice(string text, bool isWarning) =>
        isWarning ? HostCellAmbiguous(text) : HostCellUsed(text);

    /// <summary>Two candidate cells for one loose-schematic instance. See <see cref="HostCellChoice"/>.</summary>
    public static Diagnostic HostCellAmbiguous(string text) => Diagnostic.Create(
        "schematic.host-cell.ambiguous", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>Pins of different types on one net; the sentence is <c>PinTypes</c>'.</summary>
    public static Diagnostic PinTypesDiffer(string text) => Diagnostic.Create(
        "schematic.pin-types-differ", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>The <c>--workspace</c>'s one cell was used. See <see cref="HostCellChoice"/>.</summary>
    public static Diagnostic HostCellUsed(string text) => Diagnostic.Create(
        "schematic.host-cell.used", DiagnosticSeverity.Info, "{text}", ("text", text));

    /// <summary><c>--workspace</c> names neither a folder holding a <c>.cws</c> nor a <c>.cws</c>.</summary>
    public static Diagnostic HostWorkspaceNotAWorkspace(string path) => Diagnostic.Create(
        "cli.workspace.not-a-workspace", DiagnosticSeverity.Error,
        "--workspace {path}: not a workspace — name a folder holding a .cws, or the .cws itself.", ("path", path));

    /// <summary>A <c>measure</c> line that would not evaluate.</summary>
    public static Diagnostic MeasurementFailed(string text) => Diagnostic.Create(
        "cli.measurement.failed", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>A warning from the EM setup resolver — a technology that would not resolve, say.</summary>
    /// <summary>brief-em3d-7 R-em3d7-1b — <c>em --solver</c> names a 3D solver, and only those. brief-emi-6 R-emi6-5 —
    /// <paramref name="why"/>: the parse's own sentence (a list, <c>compare</c>, <c>--reference</c>).</summary>
    public static Diagnostic EmUnknownSolver(string value, string? why = null) => Diagnostic.Create(
        "cli.em.unknown-solver",
        DiagnosticSeverity.Error,
        "em: {why}",
        ("value", value), ("why", why ?? $"--solver takes {CircuitRF.Design.Em3d.Em3dSolvers.CliWordList}, not '{value}'."));

    /// <summary>brief-em3d-136 R-em3d136-4c — <c>em --device</c> takes cpu or gpu.</summary>
    public static Diagnostic EmUnknownDevice(string value) => Diagnostic.Create(
        "cli.em.unknown-device",
        DiagnosticSeverity.Error,
        "em: --device takes auto, cpu or gpu, not '{value}'.",
        ("value", value));

    /// <summary><c>em --cores</c>: not a whole number of at least 1. One past this machine's cores is the run's own refusal.</summary>
    public static Diagnostic EmCores(string value) => Diagnostic.Create(
        "cli.em.cores",
        DiagnosticSeverity.Error,
        "em: --cores takes a whole number of at least 1, not '{value}'.",
        ("value", value));

    /// <summary>brief-emi-10 R-emi10-4 — <c>em --memory-limit</c>: not a number, not positive, or not below this machine's
    /// memory (the panel refuses it with the same sentence).</summary>
    public static Diagnostic EmMemoryLimit(string why) => Diagnostic.Create(
        "cli.em.memory-limit",
        DiagnosticSeverity.Error,
        "em: {why}",
        ("why", why));

    /// <summary>brief-em3d-136 — <c>em --device gpu</c> on a run that starts no Palace: refused, never ignored.</summary>
    public static Diagnostic EmDeviceWithoutPalace(string what) => Diagnostic.Create(
        "cli.em.device-without-palace",
        DiagnosticSeverity.Error,
        "em: --device gpu chooses where Palace or EMerge solves, and this run is {what}, which uses neither. Leave --device " +
        "out, or set the setup's Solver3D to Palace or EMerge.",
        ("what", what));

    /// <summary>brief-em3d-21 R-em3d21-6a — <c>em --solver</c> on a PLANAR setup is refused, naming the
    /// field that makes a setup 3D. It used to convert the run silently, and a demonstration that
    /// switches solvers without saying so is the wrong kind of surprise.</summary>
    public static Diagnostic EmSolverOnPlanar(string value, string setup) => Diagnostic.Create(
        "cli.em.solver-on-planar",
        DiagnosticSeverity.Error,
        "em: --solver {value} was given, but '{setup}' is a planar setup (it has no Solver3D). --solver chooses " +
        "between 3D solvers only; to run this setup in 3D, set its Solver3D field (Palace, OpenEms or Both) in the " +
        ".cem or the panel's Solver picker.",
        ("value", value), ("setup", setup));

    /// <summary>PCM-6 — <c>em --mesh</c> that is not Key=Value.</summary>
    public static Diagnostic EmMeshMalformed(string text) => Diagnostic.Create(
        "cli.em.mesh-malformed",
        DiagnosticSeverity.Error,
        "em: --mesh expects Key=Value, a key of the .cem's PlanarMesh block (BoundaryCells=Band, CellsPerWavelength=40, " +
        "Auto=false), got '{text}'.",
        ("text", text));

    /// <summary>PCM-6 — <c>em --mesh</c> that cannot be applied: an unknown key or value (the reason lists the keys and
    /// their values), or a setup that has no planar mesh.</summary>
    public static Diagnostic EmMeshOverride(string why) => Diagnostic.Create(
        "cli.em.mesh-override",
        DiagnosticSeverity.Error,
        "em: --mesh: {why}",
        ("why", why));

    /// <summary>PCM-6 — the overrides a run carried, said on every run that has any, so a result is never taken for the
    /// saved setup's.</summary>
    public static Diagnostic EmMeshOverridden(string list) => Diagnostic.Create(
        "cli.em.mesh-overridden",
        DiagnosticSeverity.Info,
        "The planar mesh was set for this run only (the .cem is not saved): {list}.",
        ("list", list));

    /// <summary>brief-emb-1 R-emb1-8 — <c>em --component-ports</c> that cannot be applied.</summary>
    public static Diagnostic EmComponentPorts(string why) => Diagnostic.Create(
        "em.component-ports.refused", DiagnosticSeverity.Error, "{why}", ("why", why));

    public static Diagnostic EmSetupWarning(string text) => Diagnostic.Create(
        "em.setup.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>An <see cref="Diagnostic"/>-free entry from one of <c>EmRunResult</c>'s three
    /// lists. The lists are strings — only the top-level refusal carries a coded form — so the id
    /// records which of the three it was, which is exactly the distinction the split exists for.</summary>
    public static Diagnostic EmRunNote(string text) => Diagnostic.Create(
        "em.run.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    /// <inheritdoc cref="EmRunNote"/>
    public static Diagnostic EmRunWarning(string text) => Diagnostic.Create(
        "em.run.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <inheritdoc cref="EmRunNote"/>
    public static Diagnostic EmRunError(string text) => Diagnostic.Create(
        "em.run.error", DiagnosticSeverity.Error, "{text}", ("text", text));

    /// <summary>A device worker's own log, which holds facts stated nowhere else.</summary>
    public static Diagnostic WorkerOutput(string provider, string text) => Diagnostic.Create(
        "cli.worker.output",
        DiagnosticSeverity.Info,
        "{text}",
        ("provider", provider), ("text", text));

    // ── convert ──────────────────────────────────────────────────────────────
    //
    // Named one by one rather than through a generic `Convert(kind, text)` factory, because an id is
    // a permanent contract (R-aut1-8) and a factory that MINTS ids from a caller's string is a
    // contract nobody can enumerate, review or hold still.

    public static Diagnostic ConvertUnknownDxfVersion(string version) => Diagnostic.Create(
        "convert.args.dxf-version", DiagnosticSeverity.Error,
        "Unknown DXF version '{version}'. Known: AC1015, AC1018, AC1032.", ("version", version));

    public static Diagnostic ConvertUnknownDrillUnit(string unit) => Diagnostic.Create(
        "convert.args.drill-units", DiagnosticSeverity.Error,
        "Unknown drill unit '{unit}'. Known: mm, inch.", ("unit", unit));

    public static Diagnostic ConvertUnknownDrillZeros(string zeros) => Diagnostic.Create(
        "convert.args.drill-zeros", DiagnosticSeverity.Error,
        "Unknown zero suppression '{zeros}'. Known: leading, trailing.", ("zeros", zeros));

    public static Diagnostic ConvertBadArcTolerance(string text) => Diagnostic.Create(
        "convert.args.arc-tolerance", DiagnosticSeverity.Error,
        "--arc-tolerance wants a length with its unit, from 1 nm to 100 um, e.g. 1um — got '{text}'.", ("text", text));

    public static Diagnostic ConvertBadDrillFormat(string text) => Diagnostic.Create(
        "convert.args.drill-format", DiagnosticSeverity.Error,
        "--drill-format wants integer:decimal digits, e.g. 2:4 — got '{text}'.", ("text", text));

    /// <summary>
    /// Distinct from <see cref="FileNotFound"/>, and not merged with it: <c>convert</c>'s input may be
    /// a FOLDER (a Gerber file set), so it has always said "Input not found" rather than "File not
    /// found". Changing the word would change stderr, which R-aut0-3 forbids — and it would be the
    /// wrong word besides.
    /// </summary>
    public static Diagnostic ConvertInputNotFound(string path) => Diagnostic.Create(
        "convert.input.not-found", DiagnosticSeverity.Error,
        "Input not found: {path}", ("path", path));

    public static Diagnostic ConvertUnknownOption(string option) => Diagnostic.Create(
        "convert.args.unknown-option", DiagnosticSeverity.Error,
        "Unknown option: {option}", ("option", option));

    public static Diagnostic ConvertMultipleInputs() => new(
        "convert.args.multiple-inputs", DiagnosticSeverity.Error,
        "convert takes one input.");

    public static Diagnostic ConvertOutputRequired() => new(
        "convert.args.output-required", DiagnosticSeverity.Error,
        "convert needs an output: -o <path>.");

    public static Diagnostic ConvertUnknownFormat(string format) => Diagnostic.Create(
        "convert.args.unknown-format", DiagnosticSeverity.Error,
        "Unknown format '{format}'. Known: clay, gdsii, oasis, dxf, gerber, board, step, gltf, ipc2581, abl.", ("format", format));

    /// <summary>The usage text itself, recorded so a document says what stderr said. Both lines,
    /// because both were printed.</summary>
    public static Diagnostic ConvertUsage() => new(
        "convert.args.usage", DiagnosticSeverity.Error,
        "Usage: circuitrf convert <input> -o <output> [--from f] [--to f] [--cell name]\n" +
        "       formats: clay | gdsii | oasis | dxf | gerber | board; step (a source: -o <new>.c3d)\n" +
        "       step:  --material <part>=<name> (repeatable)  --part <path> (repeatable)  --tech <path.ctech>\n" +
        "       gltf:  -o <file>.glb from a .c3d  --gltf-assembly  --gltf-field <plot>  --region <name>  --gltf-no-lights\n" +
        "       --engine native|gdstk  the GDSII reader or writer for a gdsii source or target (default native)\n" +
        "       oasis:  --oas-compression 0-9  --oas-validation none|crc32|checksum32  --oas-standard-properties\n" +
        "       --no-coalesce  keep a painted pour's individual strokes\n" +
        "       --arc-tolerance <len>  a gerber source's arc flattening (default 1um)\n" +
        "       --layer-map <map>  a dxf source's layers: LAYER=target,... (needs --tech)\n" +
        "       --join-tolerance <len>  with --layer-map: how far apart two open ends may close (default 1um)");

    // ── brief-oasis-gdstk.md §7d — --engine ──────────────────────────────────────────────────────────

    public static Diagnostic ConvertUnknownEngine(string value) => Diagnostic.Create(
        "convert.args.engine", DiagnosticSeverity.Error, "--engine takes native or gdstk, not '{value}'.", ("value", value));

    /// <summary>--engine picks a GDSII reader or writer: with no GDSII end there is nothing for it to pick.</summary>
    public static Diagnostic ConvertEngineNeedsGdsii() => new(
        "convert.engine.not-gdsii", DiagnosticSeverity.Error,
        "--engine applies to a gdsii source or target only, and this conversion has neither.");

    /// <summary>D6 — the gdstk route without the worker. <paramref name="reason"/> is discovery's sentence.</summary>
    public static Diagnostic ConvertEngineUnavailable(string reason) => Diagnostic.Create(
        "convert.engine.unavailable", DiagnosticSeverity.Error, "--engine gdstk cannot run: {reason}", ("reason", reason));

    /// <summary>brief-em3d-68 R-em3d68-7a — a STEP file becomes a NEW .c3d and nothing else.</summary>
    public static Diagnostic ConvertStepTarget(string output) => Diagnostic.Create(
        "convert.step.target", DiagnosticSeverity.Error,
        "A STEP file converts to a new 3D view: name a .c3d as the output ('{output}' is not one).", ("output", output));

    public static Diagnostic ConvertStepExportFlagsWithoutStep() => new(
        "convert.step.export-flags", DiagnosticSeverity.Error,
        "--assembly, --as-drawn, --thicken-sheets, --include-airbox, --schema and --view apply to a STEP target (-o <file>.step) only.");

    // ── brief-em3d-111 — glTF export ──────────────────────────────────────────────────────────────────────

    /// <summary>R-em3d111-3c — a glTF source: circuitRF writes the format and reads none of it.</summary>
    public static Diagnostic ConvertGltfImport(string path) => Diagnostic.Create(
        "convert.gltf.import", DiagnosticSeverity.Error,
        "circuitRF exports glTF; it does not import it. '{path}' cannot be converted.", ("path", path));

    /// <summary>D1 — binary glTF only: one file is what gets emailed.</summary>
    public static Diagnostic ConvertGltfBinaryOnly(string output) => Diagnostic.Create(
        "convert.gltf.binary-only", DiagnosticSeverity.Error,
        "circuitRF writes binary glTF only: name a .glb file as the output ('{output}' is not one).", ("output", output));

    /// <summary>D3 — a glTF is exported from a 3D view, not from a layout or an interchange file.</summary>
    public static Diagnostic ConvertGltfSource(string path, string kind) => Diagnostic.Create(
        "convert.gltf.source", DiagnosticSeverity.Error,
        "A glTF is exported from a 3D view (.c3d): '{path}' is not one (it reads as {kind}).", ("path", path), ("kind", kind));

    public static Diagnostic ConvertGltfFlagsWithoutGltf() => new(
        "convert.gltf.flags", DiagnosticSeverity.Error,
        "--gltf-assembly, --gltf-field, --gltf-no-lights and --region apply to a glTF target (-o <file>.glb) only.");

    /// <summary>The .c3d does not elaborate: its first refusal, and how many there are.</summary>
    public static Diagnostic ConvertGltfDoesNotElaborate(string first, int count) => Diagnostic.Create(
        "convert.gltf.elaboration", DiagnosticSeverity.Error, "{first}{more}",
        ("first", first), ("more", count > 1 ? $" ({count - 1} more refusal{(count == 2 ? "" : "s")}: `check` lists them.)" : ""));

    /// <summary>R-em3d111-2a — a ClipPlane plot is a section through the volume: there is no surface of the model to carry it.</summary>
    public static Diagnostic ConvertGltfFieldClipPlane(string plot) => Diagnostic.Create(
        "convert.gltf.field-clip-plane", DiagnosticSeverity.Error,
        "'{plot}' is a ClipPlane plot, a section through the volume. --gltf-field takes a Surfaces or Faces plot.", ("plot", plot));

    public static Diagnostic ConvertGltfNothing(string path) => Diagnostic.Create(
        "convert.gltf.nothing", DiagnosticSeverity.Error,
        "There is nothing to export from '{path}': no shown object has a material.", ("path", path));

    public static Diagnostic ConvertUnknownSchema(string value) => Diagnostic.Create(
        "convert.step.schema", DiagnosticSeverity.Error, "--schema takes ap214 or ap242, not '{value}'.", ("value", value));

    public static Diagnostic ConvertUnknownView(string value) => Diagnostic.Create(
        "convert.step.view", DiagnosticSeverity.Error, "--view takes 3d or layout, not '{value}'.", ("value", value));

    public static Diagnostic ConvertStepListCells() => new(
        "convert.step.list-cells", DiagnosticSeverity.Error,
        "A STEP file holds parts, not cells — --list-cells does not apply. --part names the parts to import.");

    public static Diagnostic ConvertStepFlagsWithoutStep() => new(
        "convert.step.flags", DiagnosticSeverity.Error,
        "--material, --part, --group and --list-parts apply to a STEP source only.");

    public static Diagnostic ConvertBadMaterialMapping(string text) => Diagnostic.Create(
        "convert.step.material", DiagnosticSeverity.Error,
        "--material takes <part>=<material>; '{text}' is not that.", ("text", text));

    // ── brief-oasis-gdstk.md §10a — the oasis format ─────────────────────────────────────────────────

    public static Diagnostic ConvertBadOasisCompression(string value) => Diagnostic.Create(
        "convert.args.oas-compression", DiagnosticSeverity.Error,
        "--oas-compression takes a level from 0 (stored) to 9, not '{value}'.", ("value", value));

    public static Diagnostic ConvertUnknownOasisValidation(string value) => Diagnostic.Create(
        "convert.args.oas-validation", DiagnosticSeverity.Error,
        "--oas-validation takes none, crc32 or checksum32, not '{value}'.", ("value", value));

    /// <summary>The --oas-* flags are the OASIS writer's: with no OASIS target there is nothing for them to set.</summary>
    public static Diagnostic ConvertOasisFlagsWithoutOasis() => new(
        "convert.oasis.flags-not-oasis", DiagnosticSeverity.Error,
        "--oas-compression, --oas-validation and --oas-standard-properties apply to an oasis target only, and this " +
        "conversion writes none.");

    /// <summary>D6 — OASIS without the worker. <paramref name="reason"/> is discovery's sentence.</summary>
    public static Diagnostic ConvertOasisUnavailable(string reason) => Diagnostic.Create(
        "convert.oasis.unavailable", DiagnosticSeverity.Error,
        "OASIS is read and written by the gdstk worker, which cannot run: {reason}", ("reason", reason));

    public static Diagnostic ConvertListCellsNotApplicable() => new(
        "convert.args.list-cells-not-applicable", DiagnosticSeverity.Error,
        "A .clay names one cell — --list-cells applies to a file that can hold several.");

    public static Diagnostic ConvertSourceUnrecognised(string fileName) => Diagnostic.Create(
        "convert.source.unrecognised", DiagnosticSeverity.Error,
        "Could not tell what '{fileName}' is from its name or its content. " +
        "Name it with --from clay|gdsii|oasis|dxf|gerber|board|step.", ("fileName", fileName));

    public static Diagnostic ConvertDrawingRefused(string why) => Diagnostic.Create(
        "convert.drawing.refused", DiagnosticSeverity.Error, "{why}", ("why", why));

    public static Diagnostic ConvertDrawingChoose(string pictures) => Diagnostic.Create(
        "convert.drawing.choose", DiagnosticSeverity.Error,
        "Say which picture with --picture <name>: {pictures}.", ("pictures", pictures));

    public static Diagnostic ConvertDrawingFlag() => new(
        "convert.drawing.flag", DiagnosticSeverity.Error,
        "--picture chooses a picture in an SVG, a PDF or a document; this source is none of them.");

    public static Diagnostic ConvertDrawnCellTarget(string kind) => Diagnostic.Create(
        "convert.drawing.cell-target", DiagnosticSeverity.Error,
        "The picture is of a {kind}, which becomes a cell: give a folder for it with -o.", ("kind", kind));

    public static Diagnostic ConvertDrawingWarning(string warning) => Diagnostic.Create(
        "convert.drawing.warning", DiagnosticSeverity.Warning, "{warning}", ("warning", warning));

    public static Diagnostic ConvertTargetUnrecognised(string output) => Diagnostic.Create(
        "convert.target.unrecognised", DiagnosticSeverity.Error,
        "'{output}' does not name a format. Give it a known extension " +
        "(.clay, .gds, .oas, .dxf, .kicad_pcb) or say --to clay|gdsii|oasis|dxf|gerber|board|abl.", ("output", output));

    public static Diagnostic ConvertClayToClay() => new(
        "convert.clay-to-clay", DiagnosticSeverity.Error,
        "clay to clay is a file copy, not a conversion — nothing to do.");

    public static Diagnostic ConvertCropNeedsImport() => new(
        "convert.crop.needs-import", DiagnosticSeverity.Error,
        "--crop cuts what an import produced; a .clay source is your own document, which convert never rewrites. " +
        "Crop it with the layout editor's Crop to Rectangle, or crop while importing the Gerber, GDSII, DXF or board file.");

    public static Diagnostic ConvertCropMalformed(string text) => Diagnostic.Create(
        "convert.crop.malformed", DiagnosticSeverity.Error,
        "--crop '{text}' is not a rectangle. Give x0,y0,x1,y1 with a unit on each, e.g. 124mm,114.5mm,129.3mm,119.5mm.",
        ("text", text));

    public static Diagnostic ConvertCropNeedsUnit(string text) => Diagnostic.Create(
        "convert.crop.needs-unit", DiagnosticSeverity.Error,
        "--crop '{text}': every coordinate carries its unit (um, mm, mil), zero included — a bare number could be DBU, um or mm.",
        ("text", text));

    /// <summary>
    /// R-aut12-4. A <c>clay</c> target is a DIRECTORY of cell folders, and asking for
    /// <c>out/board.clay</c> used to produce a directory of exactly that name with the real
    /// <c>.clay</c> two levels inside it. The result document did report the true paths, so nothing
    /// was lost — but a path that names a file and yields a directory of that name is a surprise, and
    /// the answer is to say what shape the argument has rather than to invent a collapse that would
    /// discard a hierarchy the moment an import produced one.
    /// </summary>
    public static Diagnostic ConvertClayTargetIsADirectory(string output, string suggestion)
        => Diagnostic.Create(
            "convert.target.clay-needs-directory", DiagnosticSeverity.Error,
            "An import produces one cell FOLDER per structure plus a technology beside them, so a "
          + "clay target is a directory, not a file: '{output}' would have become a directory of that "
          + "name with the .clay two levels inside it. Write `-o {suggestion} --to clay`.",
            ("output", output), ("suggestion", suggestion));

    /// <summary>R-aut12-4's other half: the named directory is an existing FILE. Nothing here
    /// overwrites, so this is a refusal rather than a delete.</summary>
    public static Diagnostic ConvertClayTargetIsAFile(string output) => Diagnostic.Create(
        "convert.target.clay-is-a-file", DiagnosticSeverity.Error,
        "'{output}' is an existing file, and a clay target is a directory of cell folders. "
      + "Name a directory.", ("output", output));

    public static Diagnostic ConvertFailed(string message) => Diagnostic.Create(
        "convert.failed", DiagnosticSeverity.Error, "{message}", ("message", message));

    /// <summary>brief-gerber-import-target-technology R-gt-7 — <c>--into-tech</c> and <c>--tech</c> say two different
    /// things about one technology (use it as it is; or donate from it to a new one), so the pair is refused rather
    /// than ordered.</summary>
    public static Diagnostic ConvertBadJoinTolerance(string text) => Diagnostic.Create(
        "convert.args.join-tolerance", DiagnosticSeverity.Error,
        "--join-tolerance wants a length with its unit, e.g. 1um — got '{text}'.", ("text", text));

    public static Diagnostic ConvertLayerMapNeedsTech() => new(
        "convert.layer-map.needs-tech", DiagnosticSeverity.Error,
        "--layer-map needs --tech: its targets are layers of a technology, and copper is what the stackup says it is.");

    public static Diagnostic ConvertLayerMapRefused(string reason) => Diagnostic.Create(
        "convert.layer-map.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    public static Diagnostic ConvertIntoTechWithTech() => new(
        "convert.into-tech.with-tech", DiagnosticSeverity.Error,
        "--into-tech and --tech cannot be given together: --into-tech imports into that technology and writes none, " +
        "--tech donates layer names to a technology the import writes. Give one.");

    /// <summary>R-gt-7 — every other importer already keeps the destination's stackup, so the flag has nothing to do. The id
    /// predates the board import taking the same choice (issue #34) and is kept: it is a stable diagnostic code.</summary>
    public static Diagnostic ConvertIntoTechNotGerber(string format) => Diagnostic.Create(
        "convert.into-tech.not-gerber", DiagnosticSeverity.Error,
        "--into-tech applies to a gerber, board or ipc2581 source, and this one is {format}. Its importer already keeps the stackup of " +
        "the technology given with --tech.", ("format", format));

    /// <summary>R-gt-7 — a technology is referenced by the cells an import leaves behind; an export target keeps none.</summary>
    public static Diagnostic ConvertIntoTechNotClay() => new(
        "convert.into-tech.not-clay", DiagnosticSeverity.Error,
        "--into-tech needs a clay target (a directory): the cells it writes are what reference that technology.");

    public static Diagnostic ConvertTechnologyUnreadable(string path, string message) => Diagnostic.Create(
        "convert.technology.unreadable", DiagnosticSeverity.Error,
        "Could not read technology '{path}': {message}", ("path", path), ("message", message));

    public static Diagnostic ConvertLayoutUnreadable(string path, string message) => Diagnostic.Create(
        "convert.layout.unreadable", DiagnosticSeverity.Error,
        "Could not read layout '{path}': {message}", ("path", path), ("message", message));

    public static Diagnostic ConvertNoCell() => new(
        "convert.import.no-cell", DiagnosticSeverity.Error,
        "The Gerber import produced no cell.");

    public static Diagnostic ConvertNothingConverted() => new(
        "convert.import.cancelled", DiagnosticSeverity.Error,
        "Nothing was converted.");

    /// <summary>
    /// The one refusal that exists because a guess would be worse than a stop: leading vs trailing
    /// zero suppression differ by four orders of magnitude on identical text. The evidence lines stay
    /// on stderr where they were; the typed half is here.
    /// </summary>
    public static Diagnostic ConvertDrillFormatUnstated(string fileName, string inferred) => Diagnostic.Create(
        "convert.drill.format-unstated", DiagnosticSeverity.Error,
        "{fileName} does not state its coordinate format, and the inference had to guess.",
        ("fileName", fileName), ("inferred", inferred));

    /// <summary>GI4 R-gi4-10: a folder whose only artwork is inside an archive, and the flag that
    /// opens it. An offer in the GUI is a refusal naming a flag here.</summary>
    public static Diagnostic ConvertArchiveNotOpened(string archives) => Diagnostic.Create(
        "convert.gerber.archive-not-opened", DiagnosticSeverity.Error,
        "This folder holds no Gerber artwork of its own, only {archives}. Pass --open-archives to look inside.",
        ("archives", archives));

    public static Diagnostic ConvertCellHasNoLayout(string cellName) => Diagnostic.Create(
        "convert.cell.no-layout", DiagnosticSeverity.Error,
        "'{cellName}' holds no layout view to convert.", ("cellName", cellName));

    public static Diagnostic ConvertCellNotFound(string wanted, string held) => Diagnostic.Create(
        "convert.cell.not-found", DiagnosticSeverity.Error,
        "No cell named '{wanted}' in this file. It holds: {held}", ("wanted", wanted), ("held", held));

    public static Diagnostic ConvertCellAmbiguous(int count, string what) => Diagnostic.Create(
        "convert.cell.ambiguous", DiagnosticSeverity.Error,
        "This file holds {count} cells and none of them is an unambiguous top ({what} definitions " +
        "are all referenced by something else). Name one with --cell, or list them with --list-cells.",
        ("count", count), ("what", what));

    /// <summary>The stream export plan's refusal. GDSII and OASIS share one plan (brief-oasis-gdstk.md §6b), so
    /// <paramref name="format"/> names which file was not written; the limits are the plan's either way.</summary>
    public static Diagnostic ConvertGdsiiCoordinateOverflow(string format) => Diagnostic.Create(
        "convert.gdsii.coordinate-overflow", DiagnosticSeverity.Error,
        "values do not fit the {format} export (a coordinate beyond 32 bits, a layer or datatype beyond 0–65535, or an " +
        "array count beyond 32767) — nothing written.", ("format", format));

    public static Diagnostic ConvertGerberDiagnostic(string text) => Diagnostic.Create(
        "convert.gerber.refused", DiagnosticSeverity.Error, "{text}", ("text", text));

    public static Diagnostic ConvertGerberHierarchyCeiling() => new(
        "convert.gerber.hierarchy-ceiling", DiagnosticSeverity.Error,
        "The design's cell hierarchy exceeds what the Gerber export can flatten.");

    public static Diagnostic ConvertGerberCrossTechnology() => new(
        "convert.gerber.cross-technology-mapping", DiagnosticSeverity.Error,
        "this design instantiates cells from another technology, and the layer mapping " +
        "has to be confirmed. Open it in circuitRF and export once, or flatten the design first.");

    public static Diagnostic ConvertIpc2581Target() => new(
        "convert.ipc2581.target", DiagnosticSeverity.Error,
        "IPC-2581 is import only: circuitRF reads it and does not write it. Nothing was written.");

    public static Diagnostic ConvertAblTarget(string format) => Diagnostic.Create(
        "convert.abl.target", DiagnosticSeverity.Error,
        "An ABL library is imported as cells with schematics, and circuitRF reads no layout from one, so it cannot become {format}. "
        + "Give -o a folder. Nothing was written.", ("format", format));

    public static Diagnostic ConvertAblFlags() => new(
        "convert.abl.flags", DiagnosticSeverity.Error,
        "An ABL source takes -o <folder>, --cell, --map and --list-cells; the layout and technology flags do not apply to it. Nothing was written.");

    public static Diagnostic ConvertAblNoCell(string cell, string input) => Diagnostic.Create(
        "convert.abl.no-cell", DiagnosticSeverity.Error,
        "{input} has no cell named '{cell}'. Nothing was written.", ("input", input), ("cell", cell));

    public static Diagnostic ConvertPartMapWrongKind() => new(
        "convert.abl.map", DiagnosticSeverity.Error,
        "--map says what a part of an ABL library becomes, and this source is not one. Nothing was written.");

    public static Diagnostic ConvertAblBadMap(string text) => Diagnostic.Create(
        "convert.abl.bad-map", DiagnosticSeverity.Error,
        "--map takes PART=COMPONENT, for example FET=VCCS, and '{text}' is not that. Nothing was written.", ("text", text));

    public static Diagnostic ImportAblFlags() => new(
        "import.abl.flags", DiagnosticSeverity.Error,
        "--port, --symbol-cell and --codepage do not apply to an ABL library. Nothing was written.");

    public static Diagnostic AblRefused(string reason) => Diagnostic.Create(
        "convert.abl.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    public static Diagnostic AblNotMatched() => new(
        "convert.abl.not-matched", DiagnosticSeverity.Error,
        "An imported schematic does not have the nets the file names. The cells were written; the differences are listed above.");

    public static Diagnostic ConvertStepsNeedIpc2581(string format) => Diagnostic.Create(
        "convert.ipc2581.step-flags", DiagnosticSeverity.Error,
        "--step and --list-steps apply to an IPC-2581 source, and this one is {format}.", ("format", format));

    public static Diagnostic ConvertStepListed(string step, int layers, int nets) => Diagnostic.Create(
        "convert.ipc2581.step-listed", DiagnosticSeverity.Info,
        "{step}: {layers} layer(s), {nets} net(s).",
        ("step", step), ("layers", layers.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("nets", nets.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public static Diagnostic ConvertBoardRefused(string reason) => Diagnostic.Create(
        "convert.board.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    public static Diagnostic ConvertTargetUnsupported(string format) => Diagnostic.Create(
        "convert.target.unsupported", DiagnosticSeverity.Error,
        "Cannot write {format}.", ("format", format));

    /// <summary>
    /// One of the import's own messages — a layer that was mapped, a zone that was not imported, a
    /// stackup section the file did not carry. On stderr since the verb was written, and in the
    /// document since AUT-4: they are how a caller learns what was DROPPED, and a `--json` caller
    /// that could not read them would be reading a conversion report that omits the losses.
    ///
    /// <para>Argument-free by the same rule the forwarded block above follows: an importer hands over
    /// a finished English sentence and has no typed values to give, so the id says where it came from
    /// and nothing is invented by parsing the prose apart.</para>
    /// </summary>
    public static Diagnostic ConvertNote(string text) => Diagnostic.Create(
        "convert.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    /// <summary>
    /// What <c>--list-cells</c> found. The listing is the RESULT of that invocation — the whole
    /// answer to "what does this file hold?" — so under `--json` it belongs in the document rather
    /// than only on the stdout the flag replaces (R-aut1-3).
    /// </summary>
    public static Diagnostic ConvertCellListed(string cell) => Diagnostic.Create(
        "convert.cell.listed", DiagnosticSeverity.Info, "{cell}", ("cell", cell));

    // ── new / import part (brief-automation-3-authoring-verbs.md) ─────────────
    //
    // The authoring verbs' whole contract is "it was created, or it was refused and the sentence says
    // what would fix it" (§7.5), so every refusal here NAMES the flag or the value that answers it.
    // Ids are `new.` and `import.`, and permanent like every other one.

    public static Diagnostic NewNounRequired() => new(
        "new.args.noun-required", DiagnosticSeverity.Error,
        "new: say what to create — 'new workspace', 'new cell', 'new view3d' or 'new example'.");

    public static Diagnostic NewUnknownNoun(string noun) => Diagnostic.Create(
        "new.args.unknown-noun", DiagnosticSeverity.Error,
        "new: there is nothing called '{noun}' to create. Known: workspace, cell, view3d, example.", ("noun", noun));

    public static Diagnostic NewUnknownOption(string option) => Diagnostic.Create(
        "new.args.unknown-option", DiagnosticSeverity.Error,
        "new: unknown option '{option}'.", ("option", option));

    public static Diagnostic NewMultipleDirectories() => new(
        "new.args.multiple-directories", DiagnosticSeverity.Error,
        "new workspace: one directory, please — use --name to give the workspace a name inside it.");

    public static Diagnostic NewWorkspaceDirRequired() => new(
        "new.args.directory-required", DiagnosticSeverity.Error,
        "new workspace: a directory is required.");

    public static Diagnostic NewCellArgsRequired() => new(
        "new.args.cell-args-required", DiagnosticSeverity.Error,
        "new cell: a workspace (or a folder inside one) and a cell name are required.");

    /// <summary>brief-emb-1 R-emb1-1 — <c>new view3d</c> with no cell, or without saying what the view is made from.</summary>
    public static Diagnostic NewView3dArgs(string why) => Diagnostic.Create(
        "new.args.view3d", DiagnosticSeverity.Error, "new view3d: {why}", ("why", why));

    public static Diagnostic NewView3dNote(string text) => Diagnostic.Create(
        "new.view3d.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    public static Diagnostic NewLayoutArgs(string why) => Diagnostic.Create(
        "new.args.layout", DiagnosticSeverity.Error, "new layout: {why}", ("why", why));

    /// <summary>One line of Update Layout from Schematic's report, as the Messages panel shows it: a note, or a warning.</summary>
    public static Diagnostic NewLayoutNote(string text) => Diagnostic.Create(
        "new.layout.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    public static Diagnostic NewLayoutWarning(string text) => Diagnostic.Create(
        "new.layout.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    public static Diagnostic NewSchematicArgs(string why) => Diagnostic.Create(
        "new.args.schematic", DiagnosticSeverity.Error, "new schematic: {why}", ("why", why));

    /// <summary>One line of Update Schematic from Layout's report, as the Messages panel shows it: a note, or a warning.</summary>
    public static Diagnostic NewSchematicNote(string text) => Diagnostic.Create(
        "new.schematic.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    public static Diagnostic NewSchematicWarning(string text) => Diagnostic.Create(
        "new.schematic.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    public static Diagnostic NewView3dPortsLeftOut(string text) => Diagnostic.Create(
        "new.view3d.ports-left-out", DiagnosticSeverity.Warning, "Ports left out: {text}.", ("text", text));

    public static Diagnostic NewCellExtraArgument(string arg) => Diagnostic.Create(
        "new.args.cell-extra-argument", DiagnosticSeverity.Error,
        "new cell: unexpected argument '{arg}' — it takes a workspace and one cell name.", ("arg", arg));

    /// <summary>R-aut3-9: NameValidator's reason, never a second rule set — a headless caller must
    /// not be able to create a name the GUI would reject.</summary>
    public static Diagnostic NewInvalidName(string kind, string name, string reason) => Diagnostic.Create(
        "new.name.invalid", DiagnosticSeverity.Error,
        "Invalid {kind} name '{name}': {reason}", ("kind", kind), ("name", name), ("reason", reason));

    /// <summary>R-aut3-5: an unknown technology id lists the ones that exist — the shipped ones and
    /// whatever this machine has installed under Settings ▸ Technology. Not a fallback to the default
    /// — a caller that asked for a specific process and silently got another has a wrong design and
    /// no way to know.</summary>
    public static Diagnostic NewUnknownTechnology(string id, string known) => Diagnostic.Create(
        "new.tech.unknown", DiagnosticSeverity.Error,
        "No technology named '{id}'. The available technologies are: {known}. "
        + "Use --tech none for a workspace with no technology.", ("id", id), ("known", known));

    public static Diagnostic NewUnknownLengthUnit(string unit) => Diagnostic.Create(
        "new.length-unit.unknown", DiagnosticSeverity.Error,
        "No length unit named '{unit}'. The length units are: um, mm, mil.", ("unit", unit));

    public static Diagnostic NewLengthUnitWithoutTechnology() => Diagnostic.Create(
        "new.length-unit.no-technology", DiagnosticSeverity.Error,
        "--length-unit sets the unit of the workspace's technology, and --tech none creates none. "
        + "Name a technology, or leave --length-unit out.");

    public static Diagnostic NewParentNotFound(string path) => Diagnostic.Create(
        "new.parent.not-found", DiagnosticSeverity.Error,
        "No such directory: {path}", ("path", path));

    /// <summary>R-aut11-4: a missing parent is CREATED, and saying so is what keeps that from being
    /// a surprise — a caller that mistyped a path gets a directory rather than a refusal, and the
    /// note is where it finds out.</summary>
    public static Diagnostic NewParentCreated(string path) => Diagnostic.Create(
        "new.parent.created", DiagnosticSeverity.Info,
        "Created the parent directory {path}.", ("path", path));

    public static Diagnostic NewParentNotCreated(string path, string why) => Diagnostic.Create(
        "new.parent.not-created", DiagnosticSeverity.Error,
        "The parent directory {path} could not be created: {why}", ("path", path), ("why", why));

    /// <summary>R-aut3-6, and the read-only-parent refusal: the capability's own sentence, forwarded
    /// rather than re-worded, so the GUI and the verb refuse in the same words.</summary>
    public static Diagnostic NewRefused(string reason) => Diagnostic.Create(
        "new.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    /// <summary>brief-pk-2: <c>new process-kit</c> without its folder.</summary>
    public static Diagnostic NewProcessKitDirRequired() => new(
        "new.args.process-kit-required", DiagnosticSeverity.Error,
        "new process-kit: a folder for the kit is required (it must be empty or not exist yet).");

    /// <summary>brief-pk-2: <c>--process-kit</c> and <c>--tech</c> together — a workspace on a kit takes the kit's technology.</summary>
    public static Diagnostic NewProcessKitWithTech() => new(
        "new.process-kit.with-tech", DiagnosticSeverity.Error,
        "A workspace on a process kit takes the kit's own technology; pass --process-kit or --tech, not both.");

    /// <summary>brief-pk-2: what creating a workspace on a kit noted (a kit with no published device yet).</summary>
    public static Diagnostic NewProcessKitNote(string text) => Diagnostic.Create(
        "new.process-kit.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    /// <summary>The kit was started from another process kit: what came across with the layers.</summary>
    public static Diagnostic NewProcessKitFromKit(string id, int rules, int devices) => Diagnostic.Create(
        "new.process-kit.from-kit", DiagnosticSeverity.Warning,
        "'{id}' is itself a process kit added on this computer. Its technology was copied whole: {rules} design rules, "
      + "{devices} devices and their sources. If this is a different process, delete the new kit and start from a "
      + "technology whose origin is shipped.",
        ("id", id), ("rules", rules), ("devices", devices));

    /// <summary><c>new example</c> without its two arguments.</summary>
    public static Diagnostic NewExampleArgsRequired() => new(
        "new.args.example-args-required", DiagnosticSeverity.Error,
        "new example: a folder to put the example in and the example's name are required. "
      + "'circuitrf reference examples' lists them.");

    /// <summary><c>new example</c> naming an example that does not ship — refused LISTING the real ones.</summary>
    public static Diagnostic NewExampleUnknown(string name, string known) => Diagnostic.Create(
        "new.example.unknown", DiagnosticSeverity.Error,
        "No example '{name}'. Examples: {known}", ("name", name), ("known", known));

    /// <summary>One file of an example that did not arrive in the copy. Reported, never rolled back.</summary>
    public static Diagnostic NewExampleFileNotCopied(string failure) => Diagnostic.Create(
        "new.example.not-copied", DiagnosticSeverity.Error, "Not copied: {failure}", ("failure", failure));

    /// <summary>This installation carries no examples (a supported state, not a defect).</summary>
    public static Diagnostic ExamplesNotInstalled() => new(
        "examples.not-installed", DiagnosticSeverity.Error,
        "This copy of circuitRF has no example workspaces installed.");

    public static Diagnostic NewCellExists(string name) => Diagnostic.Create(
        "new.cell.exists", DiagnosticSeverity.Error,
        "A cell named '{name}' already exists there. Nothing was created.", ("name", name));

    public static Diagnostic NewUnknownView(string view) => Diagnostic.Create(
        "new.views.unknown", DiagnosticSeverity.Error,
        "--views: '{view}' is not a view. Known: schematic, symbol, layout, 3d.", ("view", view));

    public static Diagnostic ImportNounRequired() => new(
        "import.args.noun-required", DiagnosticSeverity.Error,
        "import: say what to import — 'import part', 'import pdk', 'import schematic', 'import voxels' or 'import surfaces'.");

    public static Diagnostic ImportUnknownNoun(string noun) => Diagnostic.Create(
        "import.args.unknown-noun", DiagnosticSeverity.Error,
        "import: there is nothing called '{noun}' to import. Known: part, netlist, model, pdk, schematic, library, bump-map, voxels, surfaces. "
        + "For layout interchange (GDSII, DXF, Gerber, boards) use `convert`.", ("noun", noun));

    /// <summary>brief-sar-11 — an anatomy import's argument that is missing or does not parse; the sentence is whole.</summary>
    public static Diagnostic ImportAnatomyArgs(string noun, string why) => Diagnostic.Create(
        "import.anatomy.args", DiagnosticSeverity.Error, "import {noun}: {why}", ("noun", noun), ("why", why));

    /// <summary>brief-schimp-5 R-si5-5 — an `import schematic` argument missing or malformed; the sentence is whole.</summary>
    public static Diagnostic ImportSchematicArgs(string why) => Diagnostic.Create(
        "import.schematic.args", DiagnosticSeverity.Error, "import schematic: {why}", ("why", why));

    /// <summary>R-si5-5: the cell WAS written, and its connectivity does not match the source's — exit 1, so a build
    /// machine cannot read the mismatch as success. The differences are in the import's own notes above it.</summary>
    public static Diagnostic ImportSchematicNotMatched(string summary) => Diagnostic.Create(
        "import.schematic.not-matched", DiagnosticSeverity.Error,
        "{summary} The cell was written; the differences are listed above.", ("summary", summary));

    public static Diagnostic ImportUnknownOption(string option) => Diagnostic.Create(
        "import.args.unknown-option", DiagnosticSeverity.Error,
        "import: unknown option '{option}'.", ("option", option));

    public static Diagnostic ImportMultipleSources() => new(
        "import.args.multiple-sources", DiagnosticSeverity.Error,
        "import part: one file or folder, please.");

    public static Diagnostic ImportSourceRequired() => new(
        "import.args.source-required", DiagnosticSeverity.Error,
        "import part: a component file or folder is required.");

    public static Diagnostic ImportIntoRequired() => new(
        "import.args.into-required", DiagnosticSeverity.Error,
        "import part: --into <workspace-or-dir> says where the cell is created.");

    public static Diagnostic ImportSourceNotFound(string path) => Diagnostic.Create(
        "import.source.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    /// <summary>A reader's or a scan's own refusal, forwarded whole.</summary>
    public static Diagnostic ImportRefused(string reason) => Diagnostic.Create(
        "import.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    // ── import netlist ─────────────────────────────────────────────────────────────────────────

    public static Diagnostic ImportNetlistIntoRequired() => new(
        "import.netlist.into-required", DiagnosticSeverity.Error,
        "import netlist: --into <workspace-or-dir> says where the cell is created.");

    public static Diagnostic ImportNetlistWarning(string text) => Diagnostic.Create(
        "import.netlist.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    public static Diagnostic ImportNetlistAmbiguous(string file, string names) => Diagnostic.Create(
        "import.netlist.ambiguous", DiagnosticSeverity.Error,
        "{file} holds definitions and no circuit of its own. Say which with --cell: {names}.", ("file", file), ("names", names));

    public static Diagnostic ImportNetlistNoDefinition(string file, string name, string names) => Diagnostic.Create(
        "import.netlist.no-definition", DiagnosticSeverity.Error,
        "{file} defines no '{name}'. It defines: {names}.", ("file", file), ("name", name), ("names", names));

    public static Diagnostic ImportNetlistSection(string file, string names) => Diagnostic.Create(
        "import.netlist.section", DiagnosticSeverity.Error,
        "{file}: say which section with --section. It has: {names}.", ("file", file), ("names", names.Length > 0 ? names : "none"));

    public static Diagnostic ImportNetlistNotDefinitions(string file, string flag) => Diagnostic.Create(
        "import.netlist.not-definitions", DiagnosticSeverity.Error,
        "{file} is one circuit, so {flag} does not apply: it picks from a file that holds only definitions.", ("file", file), ("flag", flag));

    public static Diagnostic ImportNetlistNothing(string file, string why) => Diagnostic.Create(
        "import.netlist.nothing", DiagnosticSeverity.Error,
        "circuitRF can build nothing from {file}. {why}", ("file", file), ("why", why));

    public static Diagnostic ImportNetlistNameForSeveral() => new(
        "import.netlist.name-for-several", DiagnosticSeverity.Error,
        "import netlist: --name names one cell; with several definitions each keeps its own name.");

    // ── import pdk (brief-gdf-1 R-gdf1-4b) ─────────────────────────────────────────────────────

    public static Diagnostic ImportPdkIntoRequired() => new(
        "import.pdk.into-required", DiagnosticSeverity.Error,
        "import pdk: --into <workspace> says which workspace references the kit.");

    public static Diagnostic ImportPdkNotAWorkspace(string path) => Diagnostic.Create(
        "import.pdk.not-a-workspace", DiagnosticSeverity.Error,
        "'{path}' is not in a workspace (no .cws there or above it). A kit is referenced from a "
        + "workspace's .cws.", ("path", path));

    /// <summary>The import's own refusal — an unreadable kit, a kit with nothing usable — whole.</summary>
    public static Diagnostic ImportPdkRefused(string reason) => Diagnostic.Create(
        "import.pdk.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    /// <summary>One sentence of the import report or the install, forwarded at its own level — an id per
    /// level, so a caller can key on what kind of finding it is.</summary>
    public static Diagnostic ImportPdkFinding(DiagnosticSeverity severity, string text) => severity switch
    {
        DiagnosticSeverity.Error   => Diagnostic.Create("import.pdk.blocker", DiagnosticSeverity.Error,   "{text}", ("text", text)),
        DiagnosticSeverity.Warning => Diagnostic.Create("import.pdk.warning", DiagnosticSeverity.Warning, "{text}", ("text", text)),
        _                          => Diagnostic.Create("import.pdk.note",    DiagnosticSeverity.Info,    "{text}", ("text", text)),
    };

    /// <summary>R-gdf1-4b: the kit's generators were declared but not started — consent decides, and the
    /// sentence says which decision and how to give one.</summary>
    public static Diagnostic ImportPdkGeneratorsNotStarted(string text) => Diagnostic.Create(
        "import.pdk.generators-not-started", DiagnosticSeverity.Info, "{text}", ("text", text));

    /// <summary>Something the extraction of a schematic could not build — the sentence the GUI posts after
    /// Simulate, whole (brief-gdf-1).</summary>
    public static Diagnostic RunExtractionConflict(string text) => Diagnostic.Create(
        "run.extraction.conflict", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>A kit the schematic's workspace references that could not be loaded for this run; parts
    /// placed from it are unresolved. The loader's own sentence, whole.</summary>
    public static Diagnostic KitNotLoaded(string text) => Diagnostic.Create(
        "run.kit.not-loaded", DiagnosticSeverity.Warning, "{text}", ("text", text));

    // ── import library / new workspace --vendor-library (brief vendorlib-1 R-vl1-5a) ──────────

    public static Diagnostic ImportLibraryIntoRequired() => new(
        "import.library.into-required", DiagnosticSeverity.Error,
        "import library: --into <workspace> says which workspace references the library.");

    public static Diagnostic ImportLibraryNotAWorkspace(string path) => Diagnostic.Create(
        "import.library.not-a-workspace", DiagnosticSeverity.Error,
        "'{path}' is not in a workspace (no .cws there or above it). A vendor library is referenced "
        + "from a workspace's .cws.", ("path", path));

    /// <summary>The index's refusal (a folder with no readable part) or the reference's own problem, whole.</summary>
    public static Diagnostic ImportLibraryRefused(string reason) => Diagnostic.Create(
        "import.library.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    // ── export part (brief vendorlib-10 R-vl10-4) ──────────────────────────────────────────────

    public static Diagnostic ExportNounRequired() => new(
        "export.args.noun-required", DiagnosticSeverity.Error,
        "export: say what to export — 'export part <cell folder> --library <dir>'.");

    public static Diagnostic ExportUnknownNoun(string noun) => Diagnostic.Create(
        "export.args.unknown-noun", DiagnosticSeverity.Error,
        "export: there is nothing called '{noun}' to export. Known: part. "
        + "For layout interchange (GDSII, DXF, Gerber, boards) use `convert`.", ("noun", noun));

    public static Diagnostic ExportUnknownOption(string option) => Diagnostic.Create(
        "export.args.unknown-option", DiagnosticSeverity.Error,
        "export part: '{option}' is not an option of this verb.", ("option", option));

    public static Diagnostic ExportBadValue(string option, string value, string allowed) => Diagnostic.Create(
        "export.args.bad-value", DiagnosticSeverity.Error,
        "export part: {option} takes {allowed}, not '{value}'.", ("option", option), ("value", value), ("allowed", allowed));

    public static Diagnostic ExportCellRequired() => new(
        "export.args.cell-required", DiagnosticSeverity.Error,
        "export part: name the cell folder to export.");

    public static Diagnostic ExportCellNotFound(string path) => Diagnostic.Create(
        "export.cell.not-found", DiagnosticSeverity.Error,
        "export part: '{path}' is not a cell folder.", ("path", path));

    public static Diagnostic ExportLibraryRequired() => new(
        "export.args.library-required", DiagnosticSeverity.Error,
        "export part: --library <dir> says which model library the part goes into (an empty folder starts a new one).");

    /// <summary>One of <c>ModelLibraryExport</c>'s refusals, whole, with the flag that answers it when one does.</summary>
    public static Diagnostic ExportRefused(string reason) => Diagnostic.Create(
        "export.refused", DiagnosticSeverity.Error, "{reason}", ("reason", reason));

    public static Diagnostic ExportWarning(string text) => Diagnostic.Create(
        "export.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    public static Diagnostic ExportCancelled() => new(
        "export.cancelled", DiagnosticSeverity.Error, "export part: cancelled; nothing was written.");

    /// <summary>A placed vendor part the run's analyses take outside its characterised frequency range
    /// (brief vendorlib-3 R-vl3-3) — <c>VendorPartRange</c>'s sentence, whole.</summary>
    public static Diagnostic VendorPartOutOfRange(string text) => Diagnostic.Create(
        "run.vendor-part.out-of-range", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>A placed vendor part the extraction could not read, so the run goes without it (brief
    /// vendorlib-3 R-vl3-2c) — the extraction's own sentence, naming the part and the library.</summary>
    public static Diagnostic VendorPartUnreadable(string text) => Diagnostic.Create(
        "run.vendor-part.unreadable", DiagnosticSeverity.Warning, "{text}", ("text", text));

    public static Diagnostic NewVendorLibraryMalformed(string text) => Diagnostic.Create(
        "new.vendor-library.malformed", DiagnosticSeverity.Error,
        "--vendor-library '{text}' is not <name>=<folder>.", ("text", text));

    /// <summary>R-aut3-12: one import message, on stderr and in the document. They are how a caller
    /// learns a pin was inferred, a layer was dropped or a variant was skipped.</summary>
    /// <summary>A run's device-limit summary line (<c>LimitCheck.Summary</c>).</summary>
    public static Diagnostic LimitsSummary(string text) => Diagnostic.Create(
        "limits.summary", DiagnosticSeverity.Info, "{text}", ("text", text));

    public static Diagnostic ImportMessage(string text) => Diagnostic.Create(
        "import.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    /// <summary>R-aut3-11: the chooser dialog's question, refused rather than guessed at.</summary>
    public static Diagnostic ImportAmbiguous(int count, string listing) => Diagnostic.Create(
        "import.part.ambiguous", DiagnosticSeverity.Error,
        "{count} parts here, and nothing said which. Name one with --cell (and --variant when two "
        + "share a name), or run with --list-parts:\n{listing}", ("count", count), ("listing", listing));

    public static Diagnostic ImportPartNotFound(string wanted, string held) => Diagnostic.Create(
        "import.part.not-found", DiagnosticSeverity.Error,
        "No part named '{wanted}' here. This holds: {held}.", ("wanted", wanted), ("held", held));

    public static Diagnostic ImportVariantNotFound(string variant) => Diagnostic.Create(
        "import.variant.not-found", DiagnosticSeverity.Error,
        "No part variant '{variant}' here — --variant takes the key in --list-parts' second column.",
        ("variant", variant));

    public static Diagnostic ImportNothingCreated() => new(
        "import.nothing-created", DiagnosticSeverity.Error,
        "The part was read but no cell was created.");

    /// <summary>The layers a part needs that its technology does not define. Reported ALWAYS, and
    /// written only when --add-layers says so — the GUI's own install is session-only and says in as
    /// many words that nothing was written to disk.</summary>
    public static Diagnostic ImportLayersNotInstalled(int count, string names) => Diagnostic.Create(
        "import.layers.not-installed", DiagnosticSeverity.Warning,
        "{count} layer(s) this part uses are not in the technology: {names}. The cell was created "
        + "with them; the technology was not changed. Pass --add-layers to write them into it.",
        ("count", count), ("names", names));

    /// <summary>No destination technology resolved at all. The reconciliation has nothing to compare
    /// the part's layers against, so it reports none as new and they land with numeric keys and no
    /// names — the same state the GUI is in with a technology-less workspace, said out loud rather
    /// than left to be discovered when the layout opens grey.</summary>
    public static Diagnostic ImportNoTechnology() => new(
        "import.no-technology", DiagnosticSeverity.Warning,
        "No technology resolved for this destination, so the part's layers arrive unnamed and none "
        + "is reported as new. Name one with --tech, or set the workspace's default technology.");

    public static Diagnostic ImportNoTechnologyToAddTo(string names) => Diagnostic.Create(
        "import.layers.no-technology", DiagnosticSeverity.Error,
        "--add-layers was given but no technology file resolved, so there is nowhere to put "
        + "{names}. Name one with --tech.", ("names", names));

    // ── check (brief-automation-4-check-and-explain.md) ───────────────────────
    //
    // R-aut4-2: `check` writes no validation logic of its own. Every id below names an EXISTING
    // validator's finding, and the typed arguments are that validator's own values, not a sentence
    // parsed back apart (R-aut4-4). Where a validator hands over only prose — the `.wasm` predicate
    // parser, the technology resolver, the EM setup resolver — the sentence is forwarded whole under
    // an honest id, exactly as the forwarded block above does for the engines.
    //
    // Two of these are deliberately NOT errors. A cell sub-folder holding several views and no named
    // primary is `PrimaryState.NoPrimary`, which that enum's own remarks call "not an error"; a
    // technology that resolves to nothing is `TechResolutionSource.None`, which layout-view.md §2.4
    // calls a normal, fully-supported state. Reporting either as an error would make `check` refuse
    // designs the application opens happily, which is the one thing it must never do.

    public static Diagnostic CheckPathRequired() => new(
        "check.args.path-required", DiagnosticSeverity.Error,
        "check: a path is required — a workspace, a cell folder, or one document.");

    public static Diagnostic CheckUnknownOption(string option) => Diagnostic.Create(
        "check.args.unknown-option", DiagnosticSeverity.Error,
        "check: unknown option '{option}'.", ("option", option));

    public static Diagnostic CheckMultiplePaths() => new(
        "check.args.multiple-paths", DiagnosticSeverity.Error,
        "check: one path, please.");

    public static Diagnostic CheckUnknownSeverity(string text) => Diagnostic.Create(
        "check.args.unknown-severity", DiagnosticSeverity.Error,
        "check: --severity takes warning or error, got '{text}'.", ("text", text));

    public static Diagnostic CheckPathNotFound(string path) => Diagnostic.Create(
        "check.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    /// <summary>A path circuitRF has no reader for. Not silence: a caller that pointed `check` at
    /// the wrong file learns that here rather than from a clean exit that checked nothing.</summary>
    public static Diagnostic CheckUnknownKind(string path) => Diagnostic.Create(
        "check.path.unknown-kind", DiagnosticSeverity.Error,
        "Nothing circuitRF reads is named '{path}' — check takes a workspace, a cell folder, or a "
        + ".csch, .csym, .clay, .c3d, .ctech, .cem, .cnl, .wasm or a Touchstone .sNp.", ("path", path));

    /// <summary>An interchange file. Reported rather than checked, because there is nothing to check
    /// it AGAINST: a GDSII or Gerber file is not a circuitRF document and has no primacy, no
    /// technology reference and no analysis chain. `convert` is what reads it.</summary>
    public static Diagnostic CheckInterchangeNotADocument(string path, string format) => Diagnostic.Create(
        "check.path.interchange", DiagnosticSeverity.Info,
        "'{path}' is {format} interchange, not a circuitRF document — there is nothing to validate "
        + "until it is imported. Read it with `circuitrf convert`.", ("path", path), ("format", format));

    // ── OASIS (brief-oasis-gdstk.md §10b) ────────────────────────────────────
    //
    //  The one interchange format `check` reads rather than only names: an OASIS file is opened by the
    //  gdstk worker, which parses all of it (and checks its CRC or checksum), so a damaged file is an
    //  error here exactly as the import would refuse it.

    /// <summary>What the worker's <c>open</c> listed. No geometry crosses: the counts are gdstk's.</summary>
    public static Diagnostic CheckOasisSummary(
        string path, int cells, string top, long polygons, long paths, long labels, long references, string grid,
        string layers) => Diagnostic.Create(
        "check.oasis.summary", DiagnosticSeverity.Info,
        "{path}: OASIS, {cells} cell(s) (top: {top}); {polygons} polygon(s), {paths} path(s), {labels} label(s), "
        + "{references} reference(s); {grid} DBU/µm; {layers}. Import it with `circuitrf convert` or File ▸ Import ▸ OASIS (gdstk)….",
        ("path", path), ("cells", cells), ("top", top), ("polygons", polygons), ("paths", paths), ("labels", labels),
        ("references", references), ("grid", grid), ("layers", layers));

    /// <summary>D6 — an OASIS file in a build with no gdstk worker: named, not read.</summary>
    public static Diagnostic CheckOasisNoWorker(string path, string reason) => Diagnostic.Create(
        "check.oasis.no-worker", DiagnosticSeverity.Warning,
        "{path} is OASIS, and reading it needs the gdstk worker, which cannot run: {reason}",
        ("path", path), ("reason", reason));

    // ── Touchstone (`.sNp`) ──────────────────────────────────────────────────
    //
    //  Every finding here carries the NUMBER it measured and the frequency it measured it at. That
    //  is the whole point of checking a data file rather than a design: "not passive" is not
    //  actionable, "σmax = 1.04 at 6.2 GHz" sends someone to a plot. The measurements themselves are
    //  `RfCore.Data.TouchstoneHealth`'s — nothing is computed in the CLI.

    /// <summary>The facts, always reported, so a clean file still tells the caller what it read.</summary>
    public static Diagnostic CheckTouchstoneSummary(
        string path, int ports, int points, string band, string z0) => Diagnostic.Create(
        "check.touchstone.summary", DiagnosticSeverity.Info,
        "{path}: {ports}-port, {points} points, {band}, reference {z0}.",
        ("path", path), ("ports", ports), ("points", points), ("band", band), ("z0", z0));

    /// <summary>The extension claims one port count and the data holds another.</summary>
    public static Diagnostic CheckTouchstonePortMismatch(string path, int declared, int actual) =>
        Diagnostic.Create(
            "check.touchstone.port-mismatch", DiagnosticSeverity.Error,
            "{path}: the extension declares {declared} ports and the data holds {actual}.",
            ("path", path), ("declared", declared), ("actual", actual));

    /// <summary>
    /// A repeated or out-of-order frequency. An unambiguous defect and an error: every interpolator
    /// in circuitRF assumes a sorted axis, and on one that is not sorted each returns a plausible
    /// wrong number rather than refusing.
    /// </summary>
    public static Diagnostic CheckTouchstoneFrequencyOrder(string path, int index, string freq) =>
        Diagnostic.Create(
            "check.touchstone.frequency-order", DiagnosticSeverity.Error,
            "{path}: the frequency axis is not strictly increasing — point {index} is {freq}.",
            ("path", path), ("index", index), ("freq", freq));

    /// <summary>Re(Z0) ≤ 0. The power-wave renormalisation divides by √Re(Z0).</summary>
    public static Diagnostic CheckTouchstoneBadZ0(string path, string z0) => Diagnostic.Create(
        "check.touchstone.bad-z0", DiagnosticSeverity.Error,
        "{path}: reference impedance {z0} has Re(Z0) ≤ 0, which no renormalisation can use.",
        ("path", path), ("z0", z0));

    /// <summary>
    /// A reference impedance other than 50 Ω. Not a defect — 75 Ω parts exist — but reported
    /// because it is the assumption most often carried silently into a comparison against a 50 Ω
    /// model, where it shifts every curve and looks like a modelling error.
    /// </summary>
    public static Diagnostic CheckTouchstoneNonStandardZ0(string path, string z0) => Diagnostic.Create(
        "check.touchstone.z0-not-50", DiagnosticSeverity.Info,
        "{path}: the reference impedance is {z0}, not 50 Ω — anything compared against this "
        + "file must be renormalised to match.", ("path", path), ("z0", z0));

    /// <summary>
    /// σ_max(S) &gt; 1: the network has gain. A WARNING and never an error, because nothing in a
    /// Touchstone file says whether the part is meant to be passive — an amplifier's file is
    /// supposed to look like this. For a capacitor or a de-embedded fixture it is a defect.
    /// </summary>
    public static Diagnostic CheckTouchstoneNotPassive(string path, string sigma, string freq) =>
        Diagnostic.Create(
            "check.touchstone.not-passive", DiagnosticSeverity.Warning,
            "{path}: σmax = {sigma} at {freq} — this network has gain. Expected for an active "
            + "device; a defect in anything that should be passive.",
            ("path", path), ("sigma", sigma), ("freq", freq));

    /// <summary>
    /// A non-reciprocal file. Same framing as passivity: a circulator or an isolator is supposed to
    /// look like this, a two-terminal part is not.
    /// </summary>
    public static Diagnostic CheckTouchstoneNotReciprocal(string path, string err, string freq) =>
        Diagnostic.Create(
            "check.touchstone.not-reciprocal", DiagnosticSeverity.Warning,
            "{path}: max |Sij − Sji| = {err} at {freq} — this network is not reciprocal. Expected "
            + "for a ferrite part or an active one; a defect in a passive two-terminal component.",
            ("path", path), ("err", err), ("freq", freq));

    /// <summary>
    /// Pre-cursor energy well above the band-truncation floor.
    ///
    /// <para><b>Reports the measurement and both of its readings, and does not pick one.</b> A file
    /// fitted without a causality constraint and a file whose uniform sweep is too coarse to
    /// resolve its own response produce the same number, and nothing available here separates them
    /// — a ferrite bead sampled on a grid too coarse for its own corner reads 37 %, on the same
    /// side of the line as a delay running backwards at 56 %. Both readings matter to anyone using the file in the time domain,
    /// so the finding is worth making; asserting the first would be a claim the number does not
    /// support.</para>
    /// </summary>
    public static Diagnostic CheckTouchstoneNotCausal(string path, string ratio) => Diagnostic.Create(
        "check.touchstone.not-causal", DiagnosticSeverity.Warning,
        "{path}: {ratio} of the impulse-response energy lands before t = 0. Either this file is not "
        + "causal — the usual cause is a model fitted without a causality constraint — or this "
        + "sweep is too coarse to resolve its own low-frequency behaviour. Either way it will "
        + "misbehave in time-domain use.", ("path", path), ("ratio", ratio));

    /// <summary>
    /// The causality test did not run, and why. Reported rather than skipped in silence: "could not
    /// be checked" and "was checked and is fine" are different answers, and the common reason — a
    /// log-spaced sweep, which is what most vendor passive files are — is not a defect.
    /// </summary>
    public static Diagnostic CheckTouchstoneCausalitySkipped(string path, string reason) =>
        Diagnostic.Create(
            "check.touchstone.causality-skipped", DiagnosticSeverity.Info,
            "{path}: causality not evaluated — {reason}.", ("path", path), ("reason", reason));

    /// <summary><c>CellViewFileValidator.DescribeDefect</c>'s own sentence, which is written to be
    /// shown verbatim.</summary>
    public static Diagnostic CheckViewDefect(string path, string view, string defect) => Diagnostic.Create(
        "check.view.defect", DiagnosticSeverity.Error,
        "{path}: {defect}", ("path", path), ("view", view), ("defect", defect));

    // ── data display (`.cdd`) ────────────────────────────────────────────────

    /// <summary>What the display holds, so a clean check is a statement rather than a silence.</summary>
    public static Diagnostic CheckDataDisplaySummary(
        string path, int tabs, int plots, int traces, int sources) => Diagnostic.Create(
        "check.cdd.summary", DiagnosticSeverity.Info,
        "{path}: {plots} plot(s) on {tabs} tab(s), {traces} trace(s), {sources} result file(s) referenced.",
        ("path", path), ("tabs", tabs), ("plots", plots), ("traces", traces), ("sources", sources));

    /// <summary>A display that draws nothing. It opens, which is why nothing else reports it.</summary>
    public static Diagnostic CheckDataDisplayEmpty(string path) => Diagnostic.Create(
        "check.cdd.empty", DiagnosticSeverity.Warning,
        "{path}: the display holds no plots, so opening it shows an empty canvas.", ("path", path));

    /// <summary>
    /// A result the display names that is not on disk. <b>A note, deliberately.</b> A display is a
    /// view of a run and a run is not a document — the analysis has simply not been made yet, which
    /// is the normal state of a design somebody has just been handed. Nothing is wrong with the
    /// display, so nothing here may fail the check.
    /// </summary>
    public static Diagnostic CheckDataDisplaySourceNotRun(
        string path, string reference, string searched) => Diagnostic.Create(
        "check.cdd.source-not-run", DiagnosticSeverity.Info,
        "{path}: reads '{reference}', which is not in {searched} — run the analysis and it appears.",
        ("path", path), ("reference", reference), ("searched", searched));

    /// <summary>A trace bound to nothing at all: it draws no curve and reports no reason.</summary>
    public static Diagnostic CheckDataDisplayEmptyTrace(string path, string where) => Diagnostic.Create(
        "check.cdd.trace-unbound", DiagnosticSeverity.Warning,
        "{path}: a trace on '{where}' names no cube and no expression, so it draws nothing.",
        ("path", path), ("where", where));

    public static Diagnostic CheckUnreadable(string path, string message) => Diagnostic.Create(
        "check.file.unreadable", DiagnosticSeverity.Error,
        "{path}: could not be read ({message}).", ("path", path), ("message", message));

    // ── Composed FET model (`.cmodel`) ───────────────────────────────────────

    /// <summary>The <c>.cmodel</c> validator's own sentence, which names the field.</summary>
    public static Diagnostic CheckComposedModelRefused(string path, string message) => Diagnostic.Create(
        "check.cmodel.refused", DiagnosticSeverity.Error,
        "{path}: {message}", ("path", path), ("message", message));

    /// <summary>What a valid <c>.cmodel</c> is: its base periphery and the temperatures it covers.</summary>
    public static Diagnostic CheckComposedModelSummary(string path, int fingers, string unitWidth, string temperature)
        => Diagnostic.Create(
            "check.cmodel.summary", DiagnosticSeverity.Info,
            "{path}: a composed FET model of {fingers} finger(s) × {unitWidth}, valid at {temperature}.",
            ("path", path), ("fingers", fingers), ("unitWidth", unitWidth), ("temperature", temperature));

    // ── Model library (`library.clib`) — brief vendorlib-6 ────────────────────

    /// <summary>The manifest reader's own sentence.</summary>
    public static Diagnostic CheckModelLibraryRefused(string path, string message) => Diagnostic.Create(
        "check.model.library-unreadable", DiagnosticSeverity.Error,
        "{path}: {message}", ("path", path), ("message", message));

    /// <summary>What a valid <c>library.clib</c> heads: the library's name and how many models it holds.</summary>
    public static Diagnostic CheckModelLibrarySummary(string path, string name, int models) => Diagnostic.Create(
        "check.model.library-summary", DiagnosticSeverity.Info,
        "{path}: model library '{name}', {models} model folder(s).",
        ("path", path), ("name", name), ("models", models));

    // ── Model Composer document (`.cmc`) ─────────────────────────────────────

    /// <summary>The <c>.cmc</c> validator's own sentence, which names the field.</summary>
    public static Diagnostic CheckComposerDocumentRefused(string path, string message) => Diagnostic.Create(
        "check.cmc.refused", DiagnosticSeverity.Error,
        "{path}: {message}", ("path", path), ("message", message));

    /// <summary>A well-formed <c>.cmc</c> that still deserves a word — the sentence names the field.</summary>
    public static Diagnostic CheckComposerDocumentWarning(string path, string message) => Diagnostic.Create(
        "check.cmc.warning", DiagnosticSeverity.Warning,
        "{path}: {message}", ("path", path), ("message", message));

    /// <summary>What a valid <c>.cmc</c> is: its kind and how many data sets it names.</summary>
    public static Diagnostic CheckComposerDocumentSummary(string path, string kind, int dataSets) => Diagnostic.Create(
        "check.cmc.summary", DiagnosticSeverity.Info,
        "{path}: a Model Composer document ({kind}) with {dataSets} data set(s).",
        ("path", path), ("kind", kind), ("dataSets", dataSets));

    // ── railRF (`.crail`) ────────────────────────────────────────────────────

    /// <summary>What the document holds, and the ORDER its rails solve in — the one thing about a
    /// rail set that is not visible by reading it, since a regulator's two rows are linked by nothing
    /// but a shared refdes.</summary>
    public static Diagnostic CheckRailSummary(string path, int rails, string order) => Diagnostic.Create(
        "check.rail.summary", DiagnosticSeverity.Info,
        "{path}: {rails} rail(s), solved in the order {order}.",
        ("path", path), ("rails", rails), ("order", order));

    /// <summary>A cycle in the rail order, reported in <c>RailOrder</c>'s own words. Load-bearing and
    /// not a limitation to be lifted (railrf.md §9): solving the rails together needs a regulator's
    /// forward transfer and its PSRR, which §8.2 records as frequently impossible to obtain.</summary>
    public static Diagnostic CheckRailOrder(string path, string refusal) => Diagnostic.Create(
        "check.rail.order", DiagnosticSeverity.Error,
        "{path}: {refusal}", ("path", path), ("refusal", refusal));

    // ── Smith Chart (`.csmith`) ──────────────────────────────────────────────

    /// <summary>What the design holds. <c>SmithDesignIo.LoadFromFile</c> is what REFUSES a malformed
    /// one, so reaching this line means the document is well formed and the summary is the whole
    /// answer.</summary>
    public static Diagnostic CheckSmithSummary(string path, int elements, int rows, double designHz)
        => Diagnostic.Create(
            "check.smith.summary", DiagnosticSeverity.Info,
            "{path}: {elements} element(s), {rows} generator row(s), design frequency {freq} Hz.",
            ("path", path), ("elements", elements), ("rows", rows), ("freq", designHz));

    /// <summary>A rail with no reference layer. A WARNING rather than an error: the document is well
    /// formed and simply not yet ready to solve, and the reference plane is asked for and never
    /// inferred (railrf.md §2.2, Q-8) — so nothing here may propose one.</summary>
    public static Diagnostic CheckRailNoReferenceLayer(string path, string rail) => Diagnostic.Create(
        "check.rail.no-reference-layer", DiagnosticSeverity.Warning,
        "{path}: rail '{rail}' names no reference layer, so it cannot be solved yet. The reference "
        + "is asked for and never inferred.", ("path", path), ("rail", rail));


    /// <summary>R-aut4-2's <c>MissingNamedPrimary</c> — the `.ccell` names a primary that is not
    /// there. <c>PrimaryState</c>'s own remarks say do not collapse this into NoPrimary.</summary>
    public static Diagnostic CheckPrimaryMissing(string cellDir, string view, string named) => Diagnostic.Create(
        "check.cell.primary-missing", DiagnosticSeverity.Error,
        "{cellDir}: the {view} view names '{named}' as primary and that file is not there.",
        ("cellDir", cellDir), ("view", view), ("named", named));

    public static Diagnostic CheckNoPrimary(string cellDir, string view, int count) => Diagnostic.Create(
        "check.cell.no-primary", DiagnosticSeverity.Warning,
        "{cellDir}: the {view} view holds {count} files and none is primary, so nothing resolves it.",
        ("cellDir", cellDir), ("view", view), ("count", count));

    /// <summary>R-aut3-9's rule, read the other way: a name the GUI would reject must not be
    /// reported clean here either. <c>NameValidator</c>'s own reason, never a second rule set.</summary>
    public static Diagnostic CheckInvalidName(string path, string kind, string name, string reason) =>
        Diagnostic.Create(
            "check.name.invalid", DiagnosticSeverity.Error,
            "{path}: invalid {kind} name '{name}' — {reason}",
            ("path", path), ("kind", kind), ("name", name), ("reason", reason));

    /// <summary><c>TechValidation.Analyze</c>'s finding, with its <c>TechProblemArea</c> kept as an
    /// argument rather than flattened into the sentence (R-aut4-4).
    ///
    /// <para>brief-em3d-2: at the severity the VALIDATOR states — warning for every problem that
    /// predates severities, so nothing earlier moves — and with the validator's own rule id
    /// (<c>tech.material.unknown</c>) as the <c>rule</c> argument, null where the problem has
    /// none. One id for every technology finding, as before; a caller filtering on a rule reads
    /// <c>rule</c>.</para></summary>
    public static Diagnostic CheckTechProblem(
        string path, string area, string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning, string? rule = null) => Diagnostic.Create(
        "check.tech.problem", DiagnosticSeverity.Warning,
        "{path}: {message}", ("path", path), ("area", area), ("message", message), ("rule", rule))
        with { Severity = severity };

    /// <summary>Whatever <c>TechnologyResolver</c> or <c>EmSetupResolver</c> had to say. Both return
    /// diagnostics as strings and neither has typed values to hand, so the sentence is forwarded.</summary>
    public static Diagnostic CheckResolverNote(string path, string text) => Diagnostic.Create(
        "check.resolver.note", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A layout that resolves no technology at all. A WARNING, not an error — see this
    /// region's own header for why.</summary>
    /// <summary>brief-em3d-41: a 3D view's own finding, from <c>C3dValidation</c> — the validator the
    /// editor uses — with the file it belongs to in front. The id is the validator's, so a caller can
    /// filter on it.</summary>
    public static Diagnostic CheckThreeDFinding(string path, Diagnostic finding)
    {
        var args = new Dictionary<string, object?>(finding.Arguments, StringComparer.Ordinal) { ["path"] = path };
        return new Diagnostic(finding.Id, finding.Severity, "{path}: " + finding.DefaultTemplate, args);
    }

    /// <summary>brief-em3d-42 — a .c3d's embedded setup could not be chosen or read.</summary>
    public static Diagnostic EmThreeDSetup(string path, string reason) => Diagnostic.Create(
        "em.c3d.setup", DiagnosticSeverity.Error, "{path}: {reason}", ("path", path), ("reason", reason));

    /// <summary>brief-em3d-42 — --setup names a .c3d's embedded setup; a .cem is its own setup.</summary>
    /// <summary>AA-1 — <c>em --component</c> refused before anything ran: the component line, the
    /// technology, the sweep or the output, each named in <paramref name="reason"/>.</summary>
    public static Diagnostic EmComponentRefused(string reason) => Diagnostic.Create(
        "cli.em.component-refused", DiagnosticSeverity.Error, "em --component: {reason}", ("reason", reason));

    /// <summary>AA-1 — <c>--freq</c> given to a <c>.cem</c> run, which states its own sweep.</summary>
    /// <summary>EMB-5 R-emb5-2 — what <c>em --dry-run</c> would cost, in one line: the kernel, unknowns, memory and time per
    /// point and in total (planar), or each 3D backend's size row as <c>explain</c> prints it. Info: nothing to act on.</summary>
    public static Diagnostic EmDryRunEstimate(string estimate) => Diagnostic.Create(
        "em.dry-run.estimate", DiagnosticSeverity.Info,
        "estimate: {estimate}", ("estimate", estimate));

    /// <summary>EM solves already running on this machine, in any circuitRF process (<c>ActiveSolves</c>): the estimate is
    /// against the whole machine, and they hold part of it.</summary>
    public static Diagnostic EmSolvesRunning(string text) => Diagnostic.Create(
        "em.solves-running", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary>brief-sdl-6 R-sdl6-7 — <c>check</c>: an analysis or instance asked to run by EM that cannot be.</summary>
    public static Diagnostic CheckEmRefused(string path, string analysis, string reason) => Diagnostic.Create(
        "check.em.model-refused", DiagnosticSeverity.Error,
        "{path}: '{analysis}' cannot run by EM: {reason}", ("path", path), ("analysis", analysis), ("reason", reason));

    /// <summary>brief-sdl-6 D4 — <c>check</c>: a variable that does not reach the copper it drives.</summary>
    public static Diagnostic CheckEmUnreached(string path, string sentence) => Diagnostic.Create(
        "check.em.unreached", DiagnosticSeverity.Warning, "{path}: {message}", ("path", path), ("message", sentence));

    /// <summary>brief-sdl-10 D1 — <c>check</c>: a cell that is an EM component, and which of the three kinds.</summary>
    public static Diagnostic CheckEmKind(string path, string sentence) => Diagnostic.Create(
        "check.em.kind", DiagnosticSeverity.Info, "{path}: {kind}", ("path", path), ("kind", sentence));

    /// <summary>brief-sdl-6 D5 — <c>check</c>: the EM evaluations a chain makes, counted.</summary>
    public static Diagnostic CheckEmCount(string path, string analysis, string sentence) => Diagnostic.Create(
        "check.em.count", DiagnosticSeverity.Info,
        "{path}: '{analysis}' by EM: {count}", ("path", path), ("analysis", analysis), ("count", sentence));

    /// <summary>brief-sdl-6 R-sdl6-1/2 — an analysis asked to run by EM that cannot be: the cell is not EM-capable, or a
    /// part cannot be connected to the EM result. EM never falls back to circuit models silently.</summary>
    public static Diagnostic EmModelRefused(string analysis, string reason) => Diagnostic.Create(
        "cli.em.model-refused", DiagnosticSeverity.Error,
        "'{analysis}' cannot run by EM: {reason}", ("analysis", analysis), ("reason", reason));

    /// <summary>brief-sdl-6 D5 — the count, before anything is solved.</summary>
    public static Diagnostic EmSolveCount(string sentence) => Diagnostic.Create(
        "em.solve-count", DiagnosticSeverity.Info, "{count}", ("count", sentence));

    /// <summary>brief-sdl-6 D5 — more uncached solves than <c>--em-max-solves</c> allows; nothing was solved.</summary>
    public static Diagnostic EmTooManySolves(string sentence) => Diagnostic.Create(
        "cli.em.too-many-solves", DiagnosticSeverity.Error, "{message}", ("message", sentence));

    /// <summary>brief-sdl-6 D4 — a variable that does not reach the copper it drives in the schematic.</summary>
    public static Diagnostic EmUnreached(string sentence) => Diagnostic.Create(
        "em.variable-unreached", DiagnosticSeverity.Warning, "{message}", ("message", sentence));

    /// <summary>brief-sdl-8 D2/D7 — what a 3D EM view says of its evaluations.</summary>
    public static Diagnostic EmThreeDNote(string sentence) => Diagnostic.Create(
        "em.3d-note", DiagnosticSeverity.Info, "{message}", ("message", sentence));

    /// <summary><c>--em</c> takes <c>on</c> or <c>off</c>.</summary>
    public static Diagnostic EmSwitchMalformed(string verb, string value) => Diagnostic.Create(
        "cli.args.em-malformed", DiagnosticSeverity.Error,
        "{verb}: --em takes on or off, not '{value}'.", ("verb", verb), ("value", value));

    /// <summary>brief-dfr35-1 R-dfr35-1-5 — <c>--mesh-only</c> makes one setup's mesh and writes no result.</summary>
    public static Diagnostic EmMeshOnlyTakes(string flag) => Diagnostic.Create(
        "cli.em.mesh-only-takes", DiagnosticSeverity.Error,
        "em: --mesh-only makes one 3D setup's mesh and writes no result, so it does not take {flag}.", ("flag", flag));

    /// <summary>brief-dfr35-1 R-dfr35-1-5 — a setup whose mesh is not the step this option stops after.</summary>
    public static Diagnostic EmMeshOnlyNeeds3D(string file) => Diagnostic.Create(
        "cli.em.mesh-only-needs-3d", DiagnosticSeverity.Error,
        "em: --mesh-only makes a 3D EM or thermal setup's mesh, and '{file}' is a planar setup, which --dry-run meshes.", ("file", file));

    /// <summary>brief-dfr35-1 R-dfr35-1-5 — the mesh's size, for a caller reading diagnostics.</summary>
    public static Diagnostic EmMeshed(long elements, long estimated, int warnings) => Diagnostic.Create(
        "em.mesh-only.meshed", DiagnosticSeverity.Info,
        "Meshed {elements} tetrahedra against {estimated} estimated, with {warnings} warning(s).",
        ("elements", elements), ("estimated", estimated), ("warnings", warnings));

    /// <summary>brief-dfr35-1 R-dfr35-1-5 — one of Gmsh's warnings, in its words.</summary>
    public static Diagnostic EmMeshWarning(string warning) => Diagnostic.Create(
        "em.mesh-only.warning", DiagnosticSeverity.Warning, "Gmsh: {warning}", ("warning", warning));

    /// <summary>EMB-5 R-emb5-2 — <c>--dry-run</c> estimates one setup file; an extracted part or a band sweep is not one.</summary>
    public static Diagnostic EmDryRunNeedsSetup(string flag) => Diagnostic.Create(
        "cli.em.dry-run-needs-setup", DiagnosticSeverity.Error,
        "em: --dry-run estimates one .cem or .c3d setup and does not take {flag}. Drop {flag} to estimate the setup, " +
        "or drop --dry-run to run it.", ("flag", flag));

    public static Diagnostic EmFreqWithoutComponent() => Diagnostic.Create(
        "cli.em.freq-without-component", DiagnosticSeverity.Error,
        "em: --freq sets the sweep of an --component extraction; a .cem states its own frequency sweep.");

    public static Diagnostic EmSetupOnCem(string file) => Diagnostic.Create(
        "em.setup.on-cem", DiagnosticSeverity.Error,
        "--setup chooses one of a .c3d's embedded setups; '{file}' is a .cem, which is its own setup.", ("file", file));

    /// <summary>brief-em3d-42 — what elaboration refused, through the elaborator the GUI will use.</summary>
    public static Diagnostic CheckThreeDElaboration(string path, string reason) => Diagnostic.Create(
        "check.c3d.elaboration", DiagnosticSeverity.Error, "{path}: {reason}", ("path", path), ("reason", reason));

    /// <summary>brief-em3d-42 — an embedded setup that cannot be run.</summary>
    public static Diagnostic CheckThreeDSetup(string path, string reason) => Diagnostic.Create(
        "check.c3d.setup", DiagnosticSeverity.Error, "{path}: {reason}", ("path", path), ("reason", reason));

    /// <summary>brief-em3d-49 — a port's inferred polarity, and why.</summary>
    public static Diagnostic CheckThreeDPort(string path, string text) => Diagnostic.Create(
        "check.c3d.port", DiagnosticSeverity.Info, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-em3d-49 — a port that cannot be built, naming what it touches.</summary>
    public static Diagnostic CheckThreeDPortRefused(string path, string text) => Diagnostic.Create(
        "check.c3d.port-refused", DiagnosticSeverity.Error, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>PWL-3 R-pwl3-6 — a conductor a wall-port face shorts to ground, named.</summary>
    public static Diagnostic CheckThreeDWallGrounds(string path, string text) => Diagnostic.Create(
        "check.c3d.wall-grounds", DiagnosticSeverity.Warning, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-emb-1 R-emb1-4/7 — a component port's own warning: a part with no model on the board's schematic.</summary>
    public static Diagnostic CheckThreeDComponentPortWarning(string path, string text) => Diagnostic.Create(
        "check.c3d.component-port", DiagnosticSeverity.Warning, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-lcp-2 R-lcp2-3 — a <c>.cem</c>'s component port, built: what <c>check.c3d.port</c> says of a <c>.c3d</c>'s.</summary>
    public static Diagnostic CheckCemComponentPort(string path, string text) => Diagnostic.Create(
        "check.cem.component-port", DiagnosticSeverity.Info, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-lcp-2 R-lcp2-3 — a <c>.cem</c>'s component port's warning: a part left out of the run, or (on a 3D view) a
    /// part with no model on the board's schematic.</summary>
    public static Diagnostic CheckCemComponentPortWarning(string path, string text) => Diagnostic.Create(
        "check.cem.component-port-warning", DiagnosticSeverity.Warning, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-lcp-2 R-lcp2-3 — a <c>.cem</c>'s component ports that cannot be built at all, which the run refuses.</summary>
    public static Diagnostic CheckCemComponentPortRefused(string path, string text) => Diagnostic.Create(
        "check.cem.component-port-refused", DiagnosticSeverity.Error, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-em3d-49 — a face boundary that cannot be placed.</summary>
    public static Diagnostic CheckThreeDFaceBoundary(string path, string reason) => Diagnostic.Create(
        "check.c3d.face-boundary", DiagnosticSeverity.Error, "{path}: {reason}", ("path", path), ("reason", reason));

    /// <summary>brief-em3d-65 R-em3d65-4d — what a setup's solver will not respect of a kernel solid (a warning), or will
    /// respect at a cost (a note). Never an error: the run is not blocked by it.</summary>
    public static Diagnostic CheckThreeDFidelity(string path, string setup, string solver, string sentence, bool warning) => Diagnostic.Create(
        "check.c3d.fidelity", warning ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
        "{path}: setup '{setup}' ({solver}): {sentence}", ("path", path), ("setup", setup), ("solver", solver), ("sentence", sentence));

    /// <summary>brief-em3d-42 — what elaboration noted.</summary>
    public static Diagnostic CheckThreeDNote(string path, string note) => Diagnostic.Create(
        "check.c3d.note", DiagnosticSeverity.Info, "{path}: {note}", ("path", path), ("note", note));

    public static Diagnostic CheckThreeDNoTechnology(string path) => Diagnostic.Create(
        "check.technology.none-3d", DiagnosticSeverity.Warning,
        "{path}: no technology resolves for this 3D view — its own reference names none and the "
        + "workspace states no default, so its materials could not be checked.",
        ("path", path));

    /// <summary>A file with circuitRF's extension and another program's content (overview §1c).</summary>
    /// <summary>brief-cosim-pattern-1 — what a result record holds, in one line.</summary>
    public static Diagnostic CheckEmResultSummary(string path, string solver, int ports, int points, string settings) => Diagnostic.Create(
        "check.em-result.summary", DiagnosticSeverity.Info,
        "{path}: a {solver} result, {ports} port(s), {points} frequency point(s), {settings}.",
        ("path", path), ("solver", solver), ("ports", ports), ("points", points), ("settings", settings));

    /// <summary>brief-cosim-pattern-1 R-cp1-3 — a file the record names is missing or from another run.</summary>
    public static Diagnostic CheckEmResultDisagrees(string path, string sentence) => Diagnostic.Create(
        "check.em-result.disagrees", DiagnosticSeverity.Error,
        "{path}: {sentence}. Run the EM setup again to get a whole result.", ("path", path), ("sentence", sentence));

    /// <summary>brief-cosim-pattern-1 R-cp1-6 — an older result could not be given a record.</summary>
    public static Diagnostic EmAdoptRefused(string reason) => Diagnostic.Create(
        "cli.em.adopt-refused", DiagnosticSeverity.Error, "em --adopt: {reason}", ("reason", reason));

    /// <summary>One id for both foreign kinds, a .hzn that is not a Hertzon project and a .c3d that is not a 3D view: a
    /// caller relays them the same way, and only the sentence names which.</summary>
    public static Diagnostic CheckForeignFile(string path) => Diagnostic.Create(
        "check.path.foreign", DiagnosticSeverity.Info,
        string.Equals(System.IO.Path.GetExtension(path), ".hzn", StringComparison.OrdinalIgnoreCase)
            ? "'{path}' is not a Hertzon project: it is JSON, but its format is not 'hertzon-project'. There is nothing here to check."
            : "'{path}' is not a circuitRF 3D view: it has the .c3d extension but not a 3D view's content "
              + "(a motion-capture program uses the same extension). There is nothing here to check.",
        ("path", path));

    /// <summary>brief-img-2 R-im2-6 — a picture, named by the kind of drawing it reads as. Info: a picture is not a
    /// circuitRF document and nothing in it can be wrong; Create Schematic/Layout from Image is what reads it.</summary>
    public static Diagnostic CheckPictureKind(string path, string format, int width, int height, string kind,
                                              double confidence) => Diagnostic.Create(
        "check.picture.kind", DiagnosticSeverity.Info,
        "'{path}' is a picture ({format}, {width} × {height} px) that reads as a {kind} (confidence {confidence}). "
        + "Create Schematic from Image reads it; `circuitrf explain` gives the evidence.",
        ("path", path), ("format", format), ("width", Inv(width)), ("height", Inv(height)), ("kind", kind),
        ("confidence", confidence.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>brief-img-2 R-im2-6, D16 — a picture holding no drawing, with the phrase saying what was seen. Still
    /// Info: the kind is a suggestion, and a forced read is not refused for it (R-im2-3).</summary>
    public static Diagnostic CheckPictureNoDrawing(string path, string format, int width, int height, string reason,
                                                   double confidence) => Diagnostic.Create(
        "check.picture.no-drawing", DiagnosticSeverity.Info,
        "'{path}' is a picture ({format}, {width} × {height} px) with no drawing in it: {reason} "
        + "(confidence {confidence}). It can still be read as a schematic or a layout by choosing the kind.",
        ("path", path), ("format", format), ("width", Inv(width)), ("height", Inv(height)), ("reason", reason),
        ("confidence", confidence.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));

    private static string Inv(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static Diagnostic CheckNoTechnology(string path) => Diagnostic.Create(
        "check.technology.none", DiagnosticSeverity.Warning,
        "{path}: no technology resolves for this layout — its own reference names none and the "
        + "workspace states no default, so its layers have no names and no rules to check against.",
        ("path", path));

    /// <summary>
    /// EM-SEV R-emsev-5 — one finding from the extract-and-mesh phase of an EM setup, at the class
    /// the producer attached to it. <b>Nothing here re-words and nothing here re-classifies</b>: the
    /// sentence is <c>PlanarExtractor</c>'s or <c>PlanarSolve</c>'s, and so is the severity. A rule
    /// that lived in <c>check</c> would be a rule the GUI does not enforce (R-aut4-2).
    /// </summary>
    public static Diagnostic CheckEmFinding(string path, string text, bool warning)
        => warning ? CheckEmWarning(path, text) : CheckEmNote(path, text);

    /// <summary>
    /// A planar-mesh field stated in the <c>.cem</c> that <c>Auto</c> discards. A warning, not a note:
    /// the mesh that runs is not the one the file asks for, and the mesh notes report only the value
    /// used, so nothing else says why.
    /// </summary>
    public static Diagnostic CheckEmMeshAutoOverride(string path, string fields, string stated, string used) =>
        Diagnostic.Create(
            "check.em.mesh-auto-override", DiagnosticSeverity.Warning,
            "{path}: PlanarMesh has \"Auto\": true, which chooses {fields} itself, so the stated " +
            "{stated} {isAre} not read and the mesh uses {used}. Set \"Auto\": false in PlanarMesh for " +
            "the stated {itThem} to take effect.",
            ("path", path), ("fields", fields), ("stated", stated), ("used", used),
            ("isAre", fields.Contains(',') ? "are" : "is"), ("itThem", fields.Contains(',') ? "values" : "value"));

    /// <summary>EMB-4 R-emb4-7 — mesh fields the file states beside <c>"Auto": true</c> that are USED: a stated value
    /// wins and Auto chooses only the rest.</summary>
    public static Diagnostic CheckEmMeshAutoKept(string path, string fields, string stated) =>
        Diagnostic.Create(
            "check.em.mesh-auto-kept", DiagnosticSeverity.Info,
            "{path}: PlanarMesh has \"Auto\": true and states {stated}; {itThey} {isAre} used as stated, and Auto " +
            "chooses only cells per wavelength and edge cells.",
            ("path", path), ("fields", fields), ("stated", stated),
            ("itThey", fields.Contains(',') ? "they" : "it"), ("isAre", fields.Contains(',') ? "are" : "is"));

    /// <summary>A finding whose class says the answer would not be what was drawn.</summary>
    public static Diagnostic CheckEmWarning(string path, string text) => Diagnostic.Create(
        "check.em.warning", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A finding that is the run explaining itself.</summary>
    public static Diagnostic CheckEmNote(string path, string text) => Diagnostic.Create(
        "check.em.note", DiagnosticSeverity.Info,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>The extract-and-mesh phase refused. A run would not have produced an answer either,
    /// so this is an error rather than a warning — and it is the run service's own sentence.</summary>
    public static Diagnostic CheckEmRefused(string path, string reason) => Diagnostic.Create(
        "check.em.refused", DiagnosticSeverity.Error,
        "{path}: {reason}", ("path", path), ("reason", reason));

    /// <summary>What the setup would solve, when it would solve: the kernel and the unknown count.
    /// A note — it is the answer to "what does this run do", not a problem with it.</summary>
    public static Diagnostic CheckEmWouldRun(string path, string kernel, int unknowns) =>
        Diagnostic.Create(
            "check.em.would-run", DiagnosticSeverity.Info,
            unknowns > 0
                ? "{path}: extracts and meshes — {kernel}, {unknowns} unknowns. Not solved."
                : "{path}: extracts — {kernel}. Not solved.",
            ("path", path), ("kernel", kernel), ("unknowns", unknowns));

    /// <summary>A <c>.cem</c> that resolves no layout: <c>EmSetupResolver</c> returned no source.</summary>
    public static Diagnostic CheckEmUnresolved(string path, string reason) => Diagnostic.Create(
        "check.em.unresolved", DiagnosticSeverity.Error,
        "{path}: {reason}", ("path", path), ("reason", reason));

    /// <summary>A cell reference on a schematic that resolves to nothing. The three states
    /// <c>CellSymbolResolver</c> keeps distinct stay distinct: this is <c>NotFound</c>.</summary>
    public static Diagnostic CheckRefNotFound(string path, string component, string cellRef) =>
        Diagnostic.Create(
            "check.ref.not-found", DiagnosticSeverity.Error,
            "{path}: '{component}' references '{cellRef}', which resolves to no cell folder.",
            ("path", path), ("component", component), ("cellRef", cellRef));

    /// <summary><c>CellSymbolResolver</c>'s <c>PrimaryMissing</c> — the cell is there, its symbol is
    /// not.</summary>
    public static Diagnostic CheckRefPrimaryMissing(string path, string component, string cellRef) =>
        Diagnostic.Create(
            "check.ref.primary-missing", DiagnosticSeverity.Error,
            "{path}: '{component}' references '{cellRef}', which resolves to a cell with no primary symbol.",
            ("path", path), ("component", component), ("cellRef", cellRef));

    /// <summary>
    /// A kit part reference that did not resolve, which headlessly is usually not a broken reference
    /// at all: a kit lives in a REGISTRY the GUI populates when it opens a workspace, and nothing
    /// populates it here. Reported as a warning naming that, rather than as the missing-cell-folder
    /// error a path reference gets — the two have completely different repairs, and calling every
    /// kit part in a PDK design a missing cell is exactly the noise that makes a check stop being run.
    /// </summary>
    public static Diagnostic CheckKitRefUnresolved(string path, string component, string cellRef) =>
        Diagnostic.Create(
            "check.ref.kit-not-loaded", DiagnosticSeverity.Warning,
            "{path}: '{component}' references the kit part '{cellRef}', and no kit registry is "
            + "loaded headlessly — the reference was not checked.",
            ("path", path), ("component", component), ("cellRef", cellRef));

    /// <summary>A reference that only resolved through the workspace's own move record. Not a
    /// failure — the cell was found — but the stored spelling is stale and will not survive the
    /// record being pruned.</summary>
    public static Diagnostic CheckRefRedirected(string path, string cellRef, string movedTo) =>
        Diagnostic.Create(
            "check.ref.redirected", DiagnosticSeverity.Warning,
            "{path}: '{cellRef}' resolved only through a recorded move, to '{movedTo}'. "
            + "Re-save the document to write the current path.",
            ("path", path), ("cellRef", cellRef), ("movedTo", movedTo));

    // ── footprints (brief-footprint-4 R-fp4-4a) ──────────────────────────────
    //
    // WARNING, NOT ERROR, on both: the design is still simulable and what is missing is the
    // ARTWORK. A warning is always reported and still exits 0 — a check that hid it to keep the
    // exit code clean makes the exit code useless, and a check that failed on it would stop a build
    // machine over a land pattern nothing in the run touches.
    //
    // Neither sentence is `check`'s own. Both come out of FootprintCatalog, which is the same
    // resolution Update Layout performs — a rule living only here is a rule the application does
    // not enforce, so a design would pass headlessly and be refused when somebody opened it.

    /// <summary>A stored <c>Footprint</c> that resolves to nothing.</summary>
    /// <summary>brief-pk-2 R-pk2-3: a placed process-kit device with a parameter outside the range its kit validates.</summary>
    public static Diagnostic CheckProcessDeviceRange(string path, string message) => Diagnostic.Create(
        "check.process-device.range", DiagnosticSeverity.Error, "{path}: {message}", ("path", path), ("message", message));

    public static Diagnostic CheckFootprintUnresolved(
        string path, string component, string stored, string why) => Diagnostic.Create(
        "check.footprint.unresolved", DiagnosticSeverity.Warning,
        "{path}: '{component}' states footprint '{stored}', which does not resolve. {why}",
        ("path", path), ("component", component), ("stored", stored), ("why", why));

    /// <summary>A stored <c>Footprint</c> that resolves, to artwork with the wrong number of pads —
    /// the pad-count contract (R-fp3-5), which Update Layout reports and refuses to place.</summary>
    public static Diagnostic CheckFootprintPadCount(
        string path, string component, string stored, int pads, int ports) => Diagnostic.Create(
        "check.footprint.pad-count", DiagnosticSeverity.Warning,
        "{path}: '{component}' states footprint '{stored}', which is for {pads} port(s), and the "
        + "component has {ports} port(s). Update Layout would report it and place nothing.",
        ("path", path), ("component", component), ("stored", stored),
        ("pads", pads), ("ports", ports));

    /// <summary><c>NetExtractor</c>'s own non-fatal naming conflicts.</summary>
    /// <summary>A schematic names its own technology (<c>TechRef</c>) and it does not resolve (brief-artsch-6
    /// R-as6-1). An ERROR: its lines would otherwise be computed on no stackup at all, and quietly taking the
    /// workspace default instead is the wrong substrate the reference exists to avoid.</summary>
    public static Diagnostic CheckSchematicTechnologyUnresolved(string path, string text) => Diagnostic.Create(
        "check.schematic.technology-unresolved", DiagnosticSeverity.Error,
        "{path}: {text}", ("path", path), ("text", text));

    public static Diagnostic CheckExtractionConflict(string path, string text) => Diagnostic.Create(
        "check.schematic.conflict", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary><see cref="HostCellChoice"/>, as a <c>check</c> finding on the schematic.</summary>
    public static Diagnostic CheckHostCellChoice(string path, string text, bool isWarning) =>
        isWarning
            ? Diagnostic.Create("check.schematic.host-cell.ambiguous", DiagnosticSeverity.Warning,
                                "{path}: {text}", ("path", path), ("text", text))
            : Diagnostic.Create("check.schematic.host-cell.used", DiagnosticSeverity.Info,
                                "{path}: {text}", ("path", path), ("text", text));

    /// <summary>An end of a wBond array whose feet stand over the plane with no landing stated (<c>WBondDesign.LandingNotes</c>).</summary>
    public static Diagnostic CheckWBondLanding(string path, string instance, string text) => Diagnostic.Create(
        "check.wbond.landing", DiagnosticSeverity.Warning,
        "{path}: wBond '{instance}': {text} Set Landing to Die or chip, which counts the current's path down through it, or to Line or lead.",
        ("path", path), ("instance", instance), ("text", text));

    /// <summary><see cref="PinTypesDiffer"/>, as a <c>check</c> finding on the schematic.</summary>
    public static Diagnostic CheckPinTypesDiffer(string path, string text) => Diagnostic.Create(
        "check.schematic.pin-types-differ", DiagnosticSeverity.Warning, "{path}: {text}", ("path", path), ("text", text));

    /// <summary>Elaboration threw. This is the one that answers "does it resolve?" for parameters,
    /// expressions and cycles — all three arrive here as the expression engine's own message.</summary>
    public static Diagnostic CheckElaborationFailed(string path, string message) => Diagnostic.Create(
        "check.elaboration.failed", DiagnosticSeverity.Error,
        "{path}: elaboration failed — {message}", ("path", path), ("message", message));

    public static Diagnostic CheckElaborationWarning(string path, string text) => Diagnostic.Create(
        "check.elaboration.warning", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A rule of the tuning setup (TuningValidator, whose own diagnostic this carries under a
    /// <c>check.</c> prefix): an error, or a key that names nothing, which is a warning
    /// (tuning-optimization.md D3).</summary>
    public static Diagnostic CheckTuningFinding(string path, Diagnostic finding) => Diagnostic.Create(
        "check." + finding.Id, finding.Severity,
        "{path}: {text}", ("path", path), ("text", finding.Render()));

    public static Diagnostic CheckElaborationNote(string path, string text) => Diagnostic.Create(
        "check.elaboration.note", DiagnosticSeverity.Info,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-paa-3 R-paa3-7 — a parametric sweep that would change an Elements-mode Phased Antenna Array's pin count: the run's
    /// own refusal (PhasedArrayChecks.SweptStructure).</summary>
    public static Diagnostic CheckPhasedArraySwept(string path, string sweep, string why) => Diagnostic.Create(
        "check.phased-array.swept-structure", DiagnosticSeverity.Error,
        "{path}: parametric sweep '{sweep}': {why}", ("path", path), ("sweep", sweep), ("why", why));

    /// <summary><c>EvmSplit=yes</c> with nothing to split (brief NZ-8).</summary>
    /// <summary>brief-pch-6 — a Propagation Channel's model refused at the bench's carrier: its own sentence.</summary>
    public static Diagnostic CheckChannelModel(string path, string part, string why) => Diagnostic.Create(
        "check.channel.model", DiagnosticSeverity.Error,
        "{path}: Propagation Channel '{part}': {why}", ("path", path), ("part", part), ("why", why));

    /// <summary>brief-pch-6 — a cycle of Propagation Channels in an envelope bench, refused naming every instance in it.</summary>
    public static Diagnostic CheckChannelCycle(string path, IReadOnlyList<string> instances) => Diagnostic.Create(
        "check.channel.cycle", DiagnosticSeverity.Error,
        "{path}: {sentence}", ("path", path), ("instances", instances), ("sentence", CircuitRF.Core.Devices.PropagationChannelDiagnostics.Cycle(instances).Render()));

    /// <summary>brief-pch-6 — a receive pin two Propagation Channels drive.</summary>
    public static Diagnostic CheckChannelSharedReceivePin(string path, string net, IReadOnlyList<string> channels) => Diagnostic.Create(
        "check.channel.shared-receive-pin", DiagnosticSeverity.Error,
        "{path}: {sentence}", ("path", path), ("net", net), ("channels", channels),
        ("sentence", CircuitRF.Core.Devices.PropagationChannelDiagnostics.SharedReceivePin(net, channels).Render()));

    public static Diagnostic CheckEvmSplitNothing(string path, string analysis, string why) => Diagnostic.Create(
        "check.noise.evm-split-nothing", DiagnosticSeverity.Info,
        "{path}: envelope '{analysis}' has EvmSplit=yes, but {why}.", ("path", path), ("analysis", analysis), ("why", why));

    /// <summary>brief TRN-5 R-trn5-6 — a waveform source whose DC value differs from its value at t = 0: the operating point and
    /// the first step disagree, on purpose.</summary>
    public static Diagnostic CheckWaveformDcDiffers(string path, string part, double dc, double atZero) => Diagnostic.Create(
        "check.tran.dc-differs", DiagnosticSeverity.Info,
        "{path}: '{part}' is {dc} in the DC point and every steady-state analysis, and {at0} at t = 0 in a transient: " +
        "the operating point and the first step disagree.",
        ("path", path), ("part", part), ("dc", dc.ToString("G6", System.Globalization.CultureInfo.InvariantCulture)),
        ("at0", atZero.ToString("G6", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>brief TRN-5 R-trn5-6 — a measurement calling a time-domain function over a result with no time axis.</summary>
    public static Diagnostic CheckTimeFunctionNoTime(string path, string measure, string function, string analysis, string kind) => Diagnostic.Create(
        "check.measure.time-function", DiagnosticSeverity.Error,
        "{path}: measure '{measure}' calls {function}(), which reads a waveform over time, on {analysis}, a {kind} result with no " +
        "time axis. Time-domain functions read a transient (or envelope) result.",
        ("path", path), ("measure", measure), ("function", function), ("analysis", analysis), ("kind", kind));

    /// <summary><c>Noise=yes</c> on an ideal source (brief NZ-7 follow-up): it has no impedance to be noisy.</summary>
    public static Diagnostic CheckNoisySourceIdeal(string path, string part) => Diagnostic.Create(
        "check.noise.source-ideal", DiagnosticSeverity.Info,
        "{path}: '{part}' has Noise=yes and no impedance to be noisy: an ideal source is noiseless. A P1Tone, PnTone or " +
        "MOD_Source with Noise=yes has a thermal impedance in an envelope run.",
        ("path", path), ("part", part));

    /// <summary>
    /// <c>Noise=yes</c> on a source with an impedance, beside noise analyses that keep it noiseless (brief NZ-7 follow-up):
    /// their noise figure already counts the source termination at T0, so only an envelope run makes it thermal.
    /// </summary>
    public static Diagnostic CheckNoisySourceSteadyState(string path, string part, IReadOnlyList<string> analyses) => Diagnostic.Create(
        "check.noise.source-steady-state", DiagnosticSeverity.Info,
        "{path}: '{part}' has Noise=yes, which makes its impedance thermal in an envelope run. {names} {verb} it " +
        "noiseless: a noise figure already counts the source termination at T0.",
        ("path", path), ("part", part), ("names", string.Join(", ", analyses)),
        ("verb", analyses.Count == 1 ? "keeps" : "keep"));

    /// <summary>A source's <c>PhaseNoise=</c> mask that does not read (brief NZ-7): the run would refuse it.</summary>
    public static Diagnostic CheckPhaseNoiseMask(string path, string part, string why) => Diagnostic.Create(
        "check.noise.phase-mask", DiagnosticSeverity.Error,
        "{path}: '{part}': {why}", ("path", path), ("part", part), ("why", why));

    /// <summary>
    /// A source's phase-noise mask under analyses that run at steady state (brief NZ-7): they ignore it, which is said and
    /// is not an error, since the same source drives the envelope run that uses it.
    /// </summary>
    public static Diagnostic CheckPhaseNoiseSteadyState(string path, string part, IReadOnlyList<string> analyses) => Diagnostic.Create(
        "check.noise.phase-steady-state", DiagnosticSeverity.Info,
        "{path}: '{part}' has a PhaseNoise mask, which only an envelope run simulates; {names} {verb} at steady state and " +
        "{pronoun} it.",
        ("path", path), ("part", part), ("names", string.Join(", ", analyses)),
        ("verb", analyses.Count == 1 ? "runs" : "run"), ("pronoun", analyses.Count == 1 ? "ignores" : "ignore"));

    /// <summary>
    /// <c>Noise=no</c> on a part that can never be noisy (brief NZ-1): accepted, does nothing, and said so.
    /// </summary>
    public static Diagnostic CheckNoiseSwitchInert(string path, string part) => Diagnostic.Create(
        "check.noise.inert-switch", DiagnosticSeverity.Info,
        "{path}: '{part}' has Noise=no and has no noise to switch off: a port, an independent source or an ideal element " +
        "is noiseless in the noise analysis already.",
        ("path", path), ("part", part));

    /// <summary>
    /// A WSProbe whose two terminals are the same net (brief-wsprobe-1 R-wsp1-12(b)). In the GUI
    /// the series-probe insertion cut makes this impossible for an IProbe; a hand-written
    /// <c>.cnl</c> has no such cut, and a probe across one net measures a loop of nothing — every
    /// output it reports is about a circuit that is not the one drawn.
    /// </summary>
    /// <summary>Brief NZ-9 — an oscillator analysis whose OscProbe is missing, ambiguous or misnamed: the run's own refusal, as a
    /// finding.</summary>
    public static Diagnostic CheckOscProbe(string path, string analysis, string why) => Diagnostic.Create(
        "check.osc.probe", DiagnosticSeverity.Error,
        "{path}: {why}",
        ("path", path), ("analysis", analysis), ("why", why));

    /// <summary>Brief NZ-9 — an oscillator's search keys (Fguess, Fstart, Fstop, Unit) that do not resolve: the run's own
    /// refusal, as a finding.</summary>
    public static Diagnostic CheckOscKeys(string path, string analysis, string why) => Diagnostic.Create(
        "check.osc.keys", DiagnosticSeverity.Error,
        "{path}: {why}",
        ("path", path), ("analysis", analysis), ("why", why));

    /// <summary>A transient analysis whose keys do not resolve (Stop, Step, Method, IC, an ngspice-only key under the native
    /// solver): the run's own refusal, as a finding.</summary>
    public static Diagnostic CheckTranKeys(string path, string analysis, string why) => Diagnostic.Create(
        "check.tran.keys", DiagnosticSeverity.Error,
        "{path}: {why}",
        ("path", path), ("analysis", analysis), ("why", why));

    /// <summary>Briefs NZ-5/NZ-6 — an HB or loadpull noise run whose keys do not resolve, or whose NoiseIn/NoiseOut names no
    /// port or Tuner: the run's own refusal, as a finding.</summary>
    public static Diagnostic CheckNoiseKeys(string path, string analysis, string why) => Diagnostic.Create(
        "check.noise.keys", DiagnosticSeverity.Error,
        "{path}: {why}",
        ("path", path), ("analysis", analysis), ("why", why));

    /// <summary>An HB analysis' SParams=yes with no port to read, or a port with no positive resistance: the run's own
    /// refusal, as a finding.</summary>
    public static Diagnostic CheckHbSParams(string path, string analysis, string why) => Diagnostic.Create(
        "check.hb.sparams", DiagnosticSeverity.Error,
        "{path}: {why}",
        ("path", path), ("analysis", analysis), ("why", why));

    /// <summary>Brief NZ-10 — an oscillator's phase-noise keys that do not resolve, or name nowhere to read: the run's own
    /// refusal, as a finding.</summary>
    public static Diagnostic CheckOscPhaseNoise(string path, string analysis, string why) => Diagnostic.Create(
        "check.osc.phase-noise", DiagnosticSeverity.Error,
        "{path}: {why}",
        ("path", path), ("analysis", analysis), ("why", why));

    public static Diagnostic CheckWsProbeShorted(string path, string probe, string net) => Diagnostic.Create(
        "wsprobe.shorted", DiagnosticSeverity.Warning,
        "{path}: WSProbe '{probe}' has both terminals on net '{net}'. A WSProbe splits a node into a " +
        "G side and an L side; with one net on both it measures nothing. Give it two nets, G first.",
        ("path", path), ("probe", probe), ("net", net));

    /// <summary>
    /// brief-cosim-pattern-6 R-cp6-5 — a part between two gap ports' nodes is in series with the port references, so it is not the board.
    /// </summary>
    public static Diagnostic CheckPartBetweenGapPorts(string path, string part, string block, string portA, string portB) => Diagnostic.Create(
        "fields.part-between-gap-ports", DiagnosticSeverity.Warning,
        "{path}: '{part}' joins ports '{portA}' and '{portB}' of EM Field Data '{block}', and both are gap ports. A gap port's negative end is a pad " +
        "and not ground, so this part is in series with both ports' references and is not the board. It belongs from one port's node to ground.",
        ("path", path), ("part", part), ("block", block), ("portA", portA), ("portB", portB));

    /// <summary>
    /// No analysis of any kind will dispatch. <c>SelectTop</c>'s own sentence per kind, forwarded.
    /// A WARNING: a cell's schematic is not supposed to declare an analysis, and a `.cnl` written to
    /// be included by another is not either.
    /// </summary>
    public static Diagnostic CheckNoRunnableAnalysis(string path, string reasons) => Diagnostic.Create(
        "check.analysis.none", DiagnosticSeverity.Warning,
        "{path}: no analysis will dispatch. {reasons}", ("path", path), ("reasons", reasons));

    /// <summary>One DRC violation, at the severity the RULE states. The rule's own name, layer and
    /// measurement travel as arguments — a caller filtering on "every clearance violation" reads
    /// them, never the sentence.</summary>
    /// <summary>
    /// One DRC violation, and WHERE it is. The layer is spelled the way the technology names it, the
    /// region is the violation's marker box in the layout's own display unit, and a spacing violation
    /// says which nets it is between and how far apart they are. Two conductors on different nets that
    /// touch are a SHORT, and are said to touch in so many words — "0 um, needs 4 um" reads as a
    /// near miss.
    /// </summary>
    public static Diagnostic CheckDrcViolation(
        string path, string rule, string kind, DiagnosticSeverity severity,
        string? layer, string? layerName, string? measured, string? required,
        string? netA, string? netB, bool touching,
        string unit, double minX, double minY, double maxX, double maxY, string region,
        bool waived) => Diagnostic.Create(
        "check.drc.violation", severity,
        "{path}: {rule} ({kind}){onLayer}{measurement}{nets}{where}{waiver}",
        ("path", path), ("rule", rule), ("kind", kind),
        ("layer", layer), ("layerName", layerName), ("measured", measured), ("required", required),
        ("netA", netA), ("netB", netB), ("touching", touching),
        ("unit", unit), ("minX", minX), ("minY", minY), ("maxX", maxX), ("maxY", maxY),
        ("waived", waived),
        // The rendered fragments are separate arguments from the TYPED ones above, and named
        // differently: a consumer reads `layer`, a reader reads `onLayer`. Reusing one name for both
        // would mean the typed value could not be read back without re-parsing the prose, which is
        // the exact thing R-aut4-4 exists to prevent.
        ("onLayer", layerName is { Length: > 0 } ? $" on {layerName} ({layer})"
                  : layer is { Length: > 0 }     ? $" on {layer}" : ""),
        ("measurement", touching ? ""
                      : measured is { Length: > 0 } && required is { Length: > 0 } ? $" — {measured}, needs {required}"
                      : measured is { Length: > 0 } ? $" — {measured}"
                      : required is { Length: > 0 } ? $" — needs {required}" : ""),
        ("nets", touching ? $" — shapes on nets '{netA}' and '{netB}' touch"
               : netA is not null && netB is not null ? $" between nets '{netA}' and '{netB}'"
               : netA is not null ? $" on net '{netA}'" : ""),
        ("where", $" at {region}"),
        ("waiver", waived ? " (waived)" : ""));

    /// <summary>Anything the DRC run could not do — an unresolved instance, an unmapped
    /// cross-technology sub-cell, the flatten ceiling. Stated rather than dropped.</summary>
    /// <summary>
    /// What <c>LayoutPersistence</c> noticed while reading a layout and did not refuse it for — the
    /// same sentence the GUI posts on a fresh load (<c>LayoutLoadAudit</c>), so the two cannot
    /// disagree. An ignored key is a WARNING, because a file from a newer circuitRF carries keys this
    /// build does not know and is not broken for it; a shape with too few vertices is an ERROR, because
    /// nothing circuitRF writes produces one — the F0 spike's hand-written ground plane (<c>"Points"</c>
    /// for <c>"Xy"</c>) loaded with no vertices and this command used to pass it clean.
    /// </summary>
    public static Diagnostic CheckLayoutLoadFinding(string path, LayoutLoadFinding finding) =>
        finding.Kind == LayoutLoadFindingKind.DegenerateShape
            ? CheckLayoutDegenerateShape(path, finding.Message)
            : CheckLayoutUnknownField(path, finding.Message);

    /// <summary>
    /// What reading a <c>.csch</c> found wrong without refusing it (<see cref="SchematicLoadAudit"/>) —
    /// the sentence is the audit's, which the GUI's Messages line also says. One id per kind, so a
    /// caller can tell "a misspelt key" from "this component became a resistor".
    /// </summary>
    public static Diagnostic CheckSchematicLoadFinding(string path, SchematicLoadFinding finding)
    {
        var (id, severity) = finding.Kind switch
        {
            SchematicLoadFindingKind.MissingSymbol   => ("check.schematic.missing-symbol",   DiagnosticSeverity.Error),
            SchematicLoadFindingKind.UnknownSymbol   => ("check.schematic.unknown-symbol",   DiagnosticSeverity.Error),
            SchematicLoadFindingKind.WrongShape      => ("check.schematic.wrong-shape",      DiagnosticSeverity.Error),
            SchematicLoadFindingKind.AnalysisSkipped => ("check.schematic.analysis-skipped", DiagnosticSeverity.Warning),
            SchematicLoadFindingKind.MeasurementsNotEvaluated
                => ("check.schematic.measurements-not-evaluated", DiagnosticSeverity.Warning),
            _                                        => ("check.schematic.unknown-field",    DiagnosticSeverity.Warning),
        };
        return Diagnostic.Create(id, severity, "{path}: {text}", ("path", path), ("text", finding.Message));
    }

    private static Diagnostic CheckLayoutDegenerateShape(string path, string text) => Diagnostic.Create(
        "check.layout.degenerate-shape", DiagnosticSeverity.Error,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A key of a <c>.csym</c> the reader ignored; the sentence is <c>SymbolPersistence.UnknownFields</c>'.</summary>
    public static Diagnostic CheckSymbolUnknownField(string path, string text) => Diagnostic.Create(
        "check.symbol.unknown-field", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A pin off its symbol's connection grid; the sentence is <c>SymbolPersistence.OffGridPins</c>'.</summary>
    public static Diagnostic CheckSymbolPinOffGrid(string path, string text) => Diagnostic.Create(
        "check.symbol.pin-off-grid", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    private static Diagnostic CheckLayoutUnknownField(string path, string text) => Diagnostic.Create(
        "check.layout.unknown-field", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    // ── Generated cells (brief-generated-cells-2 R-gc2-3, cli.md §21) ─────────────────────────
    //
    // The sentence is GeneratedCellsLifecycle.CouldNotRebuild's, which the application's Messages line
    // also says — one wording, so a user who has seen one has already read the other.

    public static Diagnostic CheckGeneratedCellUnbuildable(string path, string sentence) => Diagnostic.Create(
        "check.generated-cell.unbuildable", DiagnosticSeverity.Error,
        "{path}: {sentence}", ("path", path), ("sentence", sentence));

    public static Diagnostic CheckGeneratedCellKitNotAllowed(string path, string sentence) => Diagnostic.Create(
        "check.generated-cell.kit-not-allowed", DiagnosticSeverity.Info,
        "{path}: {sentence}", ("path", path), ("sentence", sentence));

    public static Diagnostic CheckGeneratedCellNote(string path, string note) => Diagnostic.Create(
        "check.generated-cell.note", DiagnosticSeverity.Info,
        "{path}: {note}", ("path", path), ("note", note));

    /// <summary>brief-icp-10 — <see cref="GeneratedCellWarning"/> as a <c>check</c> finding.</summary>
    public static Diagnostic CheckGeneratedCellWarning(string path, string said) => Diagnostic.Create(
        "check.generated-cell.warning", DiagnosticSeverity.Warning,
        "{path}: {said}", ("path", path), ("said", said));

    /// <summary>brief-bsp-3 R-bsp3-10 — a bottom-side placement on a technology with no bottom copper: there is
    /// nothing to solder it to, and every flat output leaves it out. The sentence is the resolver's.</summary>
    public static Diagnostic CheckLayoutSideRefused(string path, string text) => Diagnostic.Create(
        "check.layout.side-refused", DiagnosticSeverity.Error,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-bsp-3 R-bsp3-10 — a bottom-side placement whose technology has no bottom layer for one of
    /// its roles, which every output omits. The sentence is the resolver's and names the part and the role.</summary>
    public static Diagnostic CheckLayoutSideRoleOmitted(string path, string text) => Diagnostic.Create(
        "check.layout.side-role-omitted", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    public static Diagnostic CheckDrcNote(string path, string text) => Diagnostic.Create(
        "check.drc.note", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A part placed as no real part can be: mirrored without being turned over, or turned over without being mirrored.</summary>
    public static Diagnostic CheckMount(string path, string text) => Diagnostic.Create(
        "check.mount", DiagnosticSeverity.Error,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A bump of a mounted part that is short of its land, on two nets, or over none.</summary>
    public static Diagnostic CheckBump(string path, string text, bool fault) => Diagnostic.Create(
        "check.bump", fault ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>brief-pk-3 R-pk3-3 — the process's rules the design-rule check could not check, by name and reason. A
    /// warning: a run that passes every checked rule has still not shown the layout meets these.</summary>
    public static Diagnostic CheckDrcUnchecked(string path, string text) => Diagnostic.Create(
        "check.drc.unchecked", DiagnosticSeverity.Warning,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>What the design-rule check says about what it checked (the labels it skips), which is not a finding.</summary>
    public static Diagnostic CheckDrcInfo(string path, string text) => Diagnostic.Create(
        "check.drc.info", DiagnosticSeverity.Info,
        "{path}: {text}", ("path", path), ("text", text));

    /// <summary>A `.cws` entry — a library, a bookmarked file, the default technology — that names
    /// nothing. The GUI shows these as warning nodes in the project tree; this is the same finding.</summary>
    /// <summary>A referenced vendor library that is missing, or holds nothing readable (brief vendorlib-3 R-vl3-4c).</summary>
    public static Diagnostic CheckVendorLibraryMissing(string path, string library, string problem) =>
        Diagnostic.Create("check.workspace.vendor-library.missing", DiagnosticSeverity.Error,
            "{path}: vendor library '{library}': {problem}", ("path", path), ("library", library), ("problem", problem));

    /// <summary>A part placed in this workspace that its vendor library no longer holds.</summary>
    public static Diagnostic CheckVendorPartMissing(string path, string library, string problem) =>
        Diagnostic.Create("check.workspace.vendor-library.part-missing", DiagnosticSeverity.Error,
            "{path}: vendor library '{library}': {problem}", ("path", path), ("library", library), ("problem", problem));

    /// <summary>Files in a referenced vendor library that could not be read — said once per library.</summary>
    public static Diagnostic CheckVendorLibraryUnreadable(string path, string library, string note) =>
        Diagnostic.Create("check.workspace.vendor-library.unreadable", DiagnosticSeverity.Warning,
            "{path}: vendor library '{library}': {note}", ("path", path), ("library", library), ("note", note));

    /// <summary>Anything else Validate noticed (duplicate part names, header fields that did not parse).</summary>
    public static Diagnostic CheckVendorLibraryNote(string path, string library, string note) =>
        Diagnostic.Create("check.workspace.vendor-library.note", DiagnosticSeverity.Info,
            "{path}: vendor library '{library}': {note}", ("path", path), ("library", library), ("note", note));

    public static Diagnostic CheckWorkspaceRefUnresolved(string path, string what, string reference) =>
        Diagnostic.Create(
            "check.workspace.ref-unresolved", DiagnosticSeverity.Warning,
            "{path}: its {what} '{reference}' does not resolve.",
            ("path", path), ("what", what), ("reference", reference));

    /// <summary>The `.wasm` rule file would not read, or holds a rule its own parser rejects.</summary>
    public static Diagnostic CheckAssemblyRuleInvalid(string path, string rule, string message) =>
        Diagnostic.Create(
            "check.wasm.rule-invalid", DiagnosticSeverity.Error,
            "{path}: rule '{rule}' does not parse — {message}",
            ("path", path), ("rule", rule), ("message", message));

    // ── explain ──────────────────────────────────────────────────────────────
    //
    // R-aut4-8: `explain` never guesses and never falls back silently. Where resolution failed, the
    // failure IS the answer, and it names what was looked for and where it was looked — which is the
    // whole reason a caller reaches for this verb.

    public static Diagnostic ExplainPathRequired() => new(
        "explain.args.path-required", DiagnosticSeverity.Error,
        "explain: a path is required — a document, a cell folder or a workspace.");

    /// <summary>Designer feedback round 11 — <c>explain/render --setup</c> chooses a .c3d's embedded setup; nothing else embeds one.</summary>
    public static Diagnostic SetupNotAThreeDView(string verb, string path) => Diagnostic.Create(
        verb + ".setup.not-3d", DiagnosticSeverity.Error,
        "--setup chooses one of a 3D view's (.c3d's) embedded setups; '{path}' is not a 3D view.", ("path", path));

    /// <summary>The interpreter a gdsfactory kit resolves to, and where that came from (brief-gdf-2 R-gdf2-5c).</summary>
    public static Diagnostic ExplainPdkInterpreter(string module, string interpreter, string source) => Diagnostic.Create(
        "explain.pdk.interpreter", DiagnosticSeverity.Info,
        "'{module}' runs in '{interpreter}' ({source}).", ("module", module), ("interpreter", interpreter), ("source", source));

    /// <summary>No interpreter resolves for a gdsfactory kit — the sentence a run would refuse with.</summary>
    public static Diagnostic ExplainPdkNoInterpreter(string sentence) => Diagnostic.Create(
        "explain.pdk.no-interpreter", DiagnosticSeverity.Error, "{sentence}", ("sentence", sentence));

    /// <summary>A fact about a gdsfactory kit's declaration or environment.</summary>
    public static Diagnostic ExplainPdkNote(string text) => Diagnostic.Create(
        "explain.pdk.note", DiagnosticSeverity.Info, "{text}", ("text", text));

    public static Diagnostic ExplainUnknownOption(string option) => Diagnostic.Create(
        "explain.args.unknown-option", DiagnosticSeverity.Error,
        "explain: unknown option '{option}'.", ("option", option));

    /// <summary>brief-emi-10 — <c>explain --memory-limit</c>, refused as <c>em --memory-limit</c> is.</summary>
    public static Diagnostic ExplainMemoryLimit(string why) => Diagnostic.Create(
        "cli.explain.memory-limit", DiagnosticSeverity.Error, "explain: {why}", ("why", why));

    /// <summary>brief-em3d-136 — <c>explain --device</c> takes cpu or gpu, as <c>em --device</c> does.</summary>
    public static Diagnostic ExplainUnknownDevice(string value) => Diagnostic.Create(
        "explain.args.unknown-device", DiagnosticSeverity.Error,
        "explain: --device takes auto, cpu or gpu, not '{value}'.", ("value", value));

    public static Diagnostic ExplainMultiplePaths() => new(
        "explain.args.multiple-paths", DiagnosticSeverity.Error,
        "explain: one path, please.");

    /// <summary>More than one of the SIX questions this verb answers. Refused rather than ordered:
    /// each asks something different and a document answering two of them at once would have to invent
    /// a precedence nobody stated. RND-3's three join the rule rather than getting an exception from it
    /// (R-rnd3-2).</summary>
    public static Diagnostic ExplainOneQuestion() => new(
        "explain.args.one-question", DiagnosticSeverity.Error,
        "explain: --expr, --analysis, --ref, --cells, --layers, --extents, --nets, --footprints, --object, --look, --tunables and --materials ask " +
        "different questions — pass one.");

    /// <summary><c>--all</c> is <c>--cells</c>' own modifier and means nothing beside anything else.
    /// Named rather than ignored, on §3.3's terms.</summary>
    public static Diagnostic ExplainAllNeedsCells() => new(
        "explain.args.all-needs-cells", DiagnosticSeverity.Error,
        "explain: --all includes generated cells in --cells, and applies to nothing else.");

    public static Diagnostic ExplainPathNotFound(string path) => Diagnostic.Create(
        "explain.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    public static Diagnostic ExplainUnknownKind(string path) => Diagnostic.Create(
        "explain.path.unknown-kind", DiagnosticSeverity.Error,
        "Nothing circuitRF reads is named '{path}'.", ("path", path));

    public static Diagnostic ExplainUnreadable(string path, string message) => Diagnostic.Create(
        "explain.file.unreadable", DiagnosticSeverity.Error,
        "Could not read '{path}': {message}", ("path", path), ("message", message));

    /// <summary>The question needs a netlist or a schematic and this document is neither. Named
    /// rather than answered emptily.</summary>
    public static Diagnostic ExplainNotApplicable(string option, string kind) => Diagnostic.Create(
        "explain.option.not-applicable", DiagnosticSeverity.Error,
        "{option} asks about analyses and expressions, which a {kind} does not hold.",
        ("option", option), ("kind", kind));

    /// <summary>
    /// The question is about geometry, drawing layers or cell folders and the path names none.
    ///
    /// <para>Separate from <see cref="ExplainNotApplicable"/> because the two name different reasons:
    /// that one is "a technology holds no analyses", this one is "a Touchstone file has no extents".
    /// One sentence covering both would have to say neither.</para>
    /// </summary>
    /// <summary>brief-em3d-105 — <c>--object</c> naming nothing the 3D view elaborates to.</summary>
    public static Diagnostic ExplainObjectNotFound(string name, string path) => Diagnostic.Create(
        "explain.object.not-found", DiagnosticSeverity.Error,
        "'{name}' is no object of '{path}' that has an appearance. Name a top-level object, or an object inside an instance by " +
        "its path (U1/trace); air has no appearance.", ("name", name), ("path", path));

    public static Diagnostic ExplainOptionNotApplicable(string option, string kind, string appliesTo) =>
        Diagnostic.Create(
            "explain.option.wrong-kind", DiagnosticSeverity.Error,
            "{option} does not apply to a {kind} — it asks about {appliesTo}.",
            ("option", option), ("kind", kind), ("appliesTo", appliesTo));

    /// <summary><c>--cells</c> or <c>--extents</c> on a cell folder whose views resolve to nothing.
    /// The folder IS the answer; there is simply no document under it to measure.</summary>
    public static Diagnostic ExplainCellHasNoView(string cellDir, string view) => Diagnostic.Create(
        "explain.cell.no-view", DiagnosticSeverity.Error,
        "'{cellDir}' holds no {view} view to measure.", ("cellDir", cellDir), ("view", view));

    /// <summary>A cell folder holding more than one view, asked a question about ONE of them.
    /// R-rnd0-6's rule: the dialog's own question becomes a refusal LISTING the choices and naming the
    /// flag that answers it.</summary>
    public static Diagnostic ExplainViewRequired(string cellDir, string views) => Diagnostic.Create(
        "explain.cell.view-required", DiagnosticSeverity.Error,
        "'{cellDir}' holds more than one view ({views}) — name one with --view.",
        ("cellDir", cellDir), ("views", views));

    /// <summary>A <c>--view</c> naming a view the cell folder does not hold.</summary>
    public static Diagnostic ExplainNoSuchView(string cellDir, string view) => Diagnostic.Create(
        "explain.cell.no-such-view", DiagnosticSeverity.Error,
        "'{cellDir}' has no {view} view.", ("cellDir", cellDir), ("view", view));

    /// <summary>A <c>--view</c> that is not one of the three view types at all.</summary>
    public static Diagnostic ExplainViewUnknown(string view) => Diagnostic.Create(
        "explain.args.view-unknown", DiagnosticSeverity.Error,
        "explain: --view takes schematic, symbol or layout — not '{view}'.", ("view", view));

    /// <summary>
    /// A hierarchical shape count that stopped before it finished.
    ///
    /// <para>Reported rather than absorbed for <c>sweep-unit-scale-and-mark</c>'s reason: a number
    /// that quietly stopped counting is indistinguishable from one that finished, and a caller would
    /// read a floor as a total.</para>
    /// </summary>
    public static Diagnostic ExplainLayerCountTruncated(string path) => Diagnostic.Create(
        "explain.layers.count-truncated", DiagnosticSeverity.Warning,
        "{path}: the hierarchy is larger than this count walks — the per-layer shape counts are a " +
        "floor, not a total.", ("path", path));

    /// <summary>The expression would not evaluate. The engine's own message — an unresolved name, a
    /// cycle, a parse error — which is the whole content of the answer.</summary>
    public static Diagnostic ExplainExpressionFailed(string expression, string message) =>
        Diagnostic.Create(
            "explain.expr.failed", DiagnosticSeverity.Error,
            "'{expression}' does not evaluate here: {message}",
            ("expression", expression), ("message", message));

    /// <summary>A relative reference that resolved to nothing. Names what was looked for and the
    /// directory it was looked in (R-aut4-8).</summary>
    /// <summary>A file reference (a ComposedFET's <c>.cmodel</c>) that resolves, by elaboration's rule, to no file.</summary>
    public static Diagnostic ExplainRefFileNotFound(string reference, string resolved) => Diagnostic.Create(
        "explain.ref.file-not-found", DiagnosticSeverity.Error,
        "'{reference}' resolves to '{resolved}', which does not exist.",
        ("reference", reference), ("resolved", resolved));

    /// <summary>A <c>vendorlib://</c> reference that does not resolve, with the walk's own reason.</summary>
    public static Diagnostic ExplainRefVendorUnresolved(string reference, string why) => Diagnostic.Create(
        "explain.ref.vendor-unresolved", DiagnosticSeverity.Error,
        "'{reference}' does not resolve: {why}", ("reference", reference), ("why", why));

    public static Diagnostic ExplainRefNotFound(string reference, string from) => Diagnostic.Create(
        "explain.ref.not-found", DiagnosticSeverity.Error,
        "'{reference}' resolves to no cell folder from '{from}'.",
        ("reference", reference), ("from", from));

    public static Diagnostic ExplainRefPrimaryMissing(string reference, string resolved) =>
        Diagnostic.Create(
            "explain.ref.primary-missing", DiagnosticSeverity.Error,
            "'{reference}' resolves to '{resolved}', which has no primary symbol.",
            ("reference", reference), ("resolved", resolved));

    /// <summary>The netlist declares nothing this verb would dispatch. <c>SelectTop</c>'s own
    /// sentences, one per analysis kind, forwarded rather than re-authored.</summary>
    public static Diagnostic ExplainNoRunnableAnalysis(string reasons) => Diagnostic.Create(
        "explain.analysis.none", DiagnosticSeverity.Warning,
        "No analysis will dispatch. {reasons}", ("reasons", reasons));

    /// <summary>A named analysis that is not declared at all.</summary>
    public static Diagnostic ExplainAnalysisNotFound(string name, string declared) => Diagnostic.Create(
        "explain.analysis.not-found", DiagnosticSeverity.Error,
        "No analysis named '{name}'. Declared: {declared}", ("name", name), ("declared", declared));

    // ── read (brief-automation-5-protocol-adapter.md §3) ─────────────────────

    public static Diagnostic ReadPathRequired() => new(
        "read.args.path-required", DiagnosticSeverity.Error,
        "read: a file is required. Give a result file (.npy or a Touchstone .sNp) or one of " +
        "circuitRF's own documents (.cws .csch .csym .clay .ctech .cem .cnl).");

    public static Diagnostic ReadUnknownOption(string option) => Diagnostic.Create(
        "read.args.unknown-option", DiagnosticSeverity.Error,
        "read: unknown option '{option}'", ("option", option));

    public static Diagnostic ReadMultiplePaths() => new(
        "read.args.multiple-paths", DiagnosticSeverity.Error,
        "read: one file at a time.");

    public static Diagnostic ReadPathNotFound(string path) => Diagnostic.Create(
        "read.path.not-found", DiagnosticSeverity.Error,
        "File not found: {path}", ("path", path));

    /// <summary>A directory. Refused rather than walked — what a workspace holds is what `check`
    /// and `explain` answer, and walking one here would return an unbounded document.</summary>
    public static Diagnostic ReadPathIsAFolder(string path) => Diagnostic.Create(
        "read.path.is-a-folder", DiagnosticSeverity.Error,
        "read: '{path}' is a folder. read takes one file; use check or explain for a workspace or a cell.",
        ("path", path));

    /// <summary>R-bds-4 — what a binary simulation dataset's load did not do as plainly as a <c>.npy</c>'s (text
    /// variables that are not cubes, a <c>PortZ</c> that varies), said once each.</summary>
    public static Diagnostic ReadFileNote(string text) => Diagnostic.Create(
        "read.file.note", DiagnosticSeverity.Info, "note: {text}", ("text", text));

    public static Diagnostic ReadFileUnreadable(string path, string message) => Diagnostic.Create(
        "read.file.unreadable", DiagnosticSeverity.Error,
        "Cannot read '{path}': {message}", ("path", path), ("message", message));

    public static Diagnostic ReadUnsupported(string path, string extension) => Diagnostic.Create(
        "read.file.unsupported", DiagnosticSeverity.Error,
        "read: nothing in circuitRF reads '{extension}' ({path}).",
        ("path", path), ("extension", extension.Length == 0 ? "(no extension)" : extension));

    /// <summary>An interchange file. Named rather than refused blankly, and pointed at the verb that
    /// does read it: half of these formats are binary, and handing back a GDSII stream as a JSON
    /// string would be an encoding decision this verb has no business making.</summary>
    public static Diagnostic ReadInterchange(string path, string format) => Diagnostic.Create(
        "read.file.interchange", DiagnosticSeverity.Error,
        "read: '{path}' is {format}, which convert reads. read takes a result file or one of " +
        "circuitRF's own documents.",
        ("path", path), ("format", format));

    /// <summary>
    /// The one document kind of circuitRF's own that is BINARY (AUT-10 R-aut10-5). A compiled
    /// assembly-rule module read as text comes back as whatever the bytes decode to and reaches a
    /// caller as a plausible-looking string, which is the failure class this surface exists to
    /// remove — so it is a refusal that names what the file is.
    /// </summary>
    public static Diagnostic ReadBinaryDocument(string path, string kind) => Diagnostic.Create(
        "read.file.binary", DiagnosticSeverity.Error,
        "read: '{path}' is a {kind} module, which is compiled binary rather than text. read returns " +
        "a document's own bytes as text, and there is no text here to return.",
        ("path", path), ("kind", kind));

    /// <summary>brief-img-2 R-im2-6 — a picture is pixels, not a document's text; `explain` is what says what is in one.</summary>
    public static Diagnostic ReadPicture(string path) => Diagnostic.Create(
        "read.file.picture", DiagnosticSeverity.Error,
        "read: '{path}' is a picture, and read returns a document's text. `circuitrf explain` says what kind of "
        + "drawing it reads as.", ("path", path));

    // ── reference (brief-automation-6-reference-and-components.md) ───────────

    /// <summary>An unknown topic, LISTING the real ones — <c>--tech</c>'s precedent (AUT-3): never
    /// a fallback, because a fallback answers a different question than the one asked and says
    /// nothing about it.</summary>
    public static Diagnostic ReferenceUnknownTopic(string topic, string known) => Diagnostic.Create(
        "reference.topic.unknown", DiagnosticSeverity.Error,
        "No reference topic '{topic}'. Topics: {known}", ("topic", topic), ("known", known));

    /// <summary>A primitive nobody has heard of. The list is the whole catalogue, which is exactly
    /// the thing the caller was missing.</summary>
    public static Diagnostic ReferenceUnknownComponent(string type, string known) => Diagnostic.Create(
        "reference.component.unknown", DiagnosticSeverity.Error,
        "No primitive type '{type}'. Types: {known}", ("type", type), ("known", known));

    /// <summary>An <c>analysis type=</c> token nothing understands, listing every one that IS
    /// understood — the same shape as the reader's own refusal (AUT-8 R-aut8-2), because a caller
    /// that reaches this one is about to write the line the reader will refuse.</summary>
    public static Diagnostic ReferenceUnknownAnalysis(string type, string known) => Diagnostic.Create(
        "reference.analysis.unknown", DiagnosticSeverity.Error,
        "No analysis type '{type}'. Types: {known}", ("type", type), ("known", known));

    /// <summary>A technology id that does not ship, listing the ones that do — the same list
    /// <c>new workspace --tech</c>'s refusal prints.</summary>
    public static Diagnostic ReferenceUnknownExample(string name, string known) => Diagnostic.Create(
        "reference.example.unknown", DiagnosticSeverity.Error,
        "No example '{name}'. Examples: {known}", ("name", name), ("known", known));

    public static Diagnostic ReferenceUnknownPackage(string name, string known) => Diagnostic.Create(
        "reference.package.unknown", DiagnosticSeverity.Error,
        "No package type '{name}'. Package types: {known}", ("name", name), ("known", known));

    public static Diagnostic ReferenceUnknownTechnology(string id, string known) => Diagnostic.Create(
        "reference.technology.unknown", DiagnosticSeverity.Error,
        "No shipped technology '{id}'. Technologies: {known}", ("id", id), ("known", known));

    /// <summary>A second argument on a topic that does not have items. Only <c>components</c>,
    /// <c>analyses</c>, <c>technologies</c> and <c>examples</c> do.</summary>
    public static Diagnostic ReferenceItemNotForTopic(string topic) => Diagnostic.Create(
        "reference.args.item-not-for-topic", DiagnosticSeverity.Error,
        "reference: '{topic}' is one page and names nothing inside it. Only 'components', " +
        "'analyses', 'technologies' and 'examples' take a name.",
        ("topic", topic));

    /// <summary>A type named with no topic. Reachable from a tool call, where the two arguments are
    /// named rather than positional — refused rather than silently promoted to a topic, which would
    /// run a different query than the one asked.</summary>
    public static Diagnostic ReferenceItemWithoutTopic() => new(
        "reference.args.item-without-topic", DiagnosticSeverity.Error,
        "reference: a type was named with no topic. Ask for 'components' and the type.");

    public static Diagnostic ReferenceTooManyArguments() => new(
        "reference.args.too-many", DiagnosticSeverity.Error,
        "reference: at most a topic and one name. Usage: circuitrf reference [topic] [type]");

    /// <summary>A <c>resources/read</c> for a URI this server does not publish. Answered with a
    /// document naming the ones it does, not a protocol error frame — an unknown resource is the same
    /// mistake as an unknown topic and gets the same answer (R-aut-7).</summary>
    public static Diagnostic ReferenceUnknownResource(string uri, string known) => Diagnostic.Create(
        "reference.resource.unknown", DiagnosticSeverity.Error,
        "No reference resource '{uri}'. Resources: {known}", ("uri", uri), ("known", known));

    public static Diagnostic ReferenceUnknownOption(string option) => Diagnostic.Create(
        "reference.args.unknown-option", DiagnosticSeverity.Error,
        "reference: unknown option '{option}'", ("option", option));

    /// <summary>EMB-5 R-emb5-12: <c>--tables</c> takes text or schema.</summary>
    public static Diagnostic ReferenceTablesValue(string value) => Diagnostic.Create(
        "reference.args.tables", DiagnosticSeverity.Error,
        "reference: --tables takes text (the page with its field tables) or schema (the tables as reference.schema), not '{value}'.",
        ("value", value));

    // ── serve (brief-automation-5-protocol-adapter.md) ───────────────────────

    /// <summary>No <c>--root</c>. Required at startup rather than defaulted: the server runs with
    /// the invoking user's authority, and a default of "the current directory" would be a policy
    /// nobody stated (R-aut5-8).</summary>
    public static Diagnostic ServeRootRequired() => new(
        "serve.args.root-required", DiagnosticSeverity.Error,
        "serve: --root <dir> is required. Every path a client names resolves under it, and there " +
        "is no default.");

    /// <summary><c>--json</c> on <c>serve</c>. It would take the stdout the protocol framing needs,
    /// and every tool call already returns a document.</summary>
    public static Diagnostic ServeJsonNotApplicable() => new(
        "serve.args.json-not-applicable", DiagnosticSeverity.Error,
        "serve: --json does not apply — stdout carries the protocol, and every tool call returns a " +
        "document of its own.");

    /// <summary><c>--json</c> with <c>--print-config</c>. What it prints is already a JSON document,
    /// and a second envelope around it would be one more thing to unwrap before pasting it.</summary>
    public static Diagnostic ServePrintConfigJson() => new(
        "serve.args.print-config-json", DiagnosticSeverity.Error,
        "serve: --json does not apply to --print-config — what it prints is already the client's " +
        "JSON configuration.");

    /// <summary>The running executable's path is unknown, so there is no command to print — and a
    /// guessed one is exactly the hand-typed path <c>--print-config</c> exists to replace.</summary>
    public static Diagnostic ServePrintConfigNoProcessPath() => new(
        "serve.print-config.no-process-path", DiagnosticSeverity.Error,
        "serve: --print-config cannot tell which executable is running, so it has no command to " +
        "print. Configure the client with the full path to circuitRF and the arguments " +
        "serve --root <dir>.");

    public static Diagnostic ServeRootNotFound(string path) => Diagnostic.Create(
        "serve.root.not-found", DiagnosticSeverity.Error,
        "serve: --root '{path}' is not a directory.", ("path", path));

    public static Diagnostic ServeUnknownOption(string option) => Diagnostic.Create(
        "serve.args.unknown-option", DiagnosticSeverity.Error,
        "serve: unknown option '{option}'", ("option", option));

    /// <summary>A path that leaves the root. Names the root, because that is the fact the caller is
    /// missing — and it is a refusal rather than a silent clamp, which would run a different
    /// operation than the one asked for and say nothing about it.</summary>
    /// <remarks>EMB-5 R-emb5-5 — and it says where the caller CAN write: an agent with a temp directory of its own needs a
    /// place under the root for a render or a result, and <paramref name="scratch"/> is one the server made and accepts.
    /// A relative path resolves under the root, so the sentence says that too.</remarks>
    public static Diagnostic ServePathOutsideRoot(string path, string root, string scratch) => Diagnostic.Create(
        "serve.path.outside-root", DiagnosticSeverity.Error,
        "'{path}' is outside the server root '{root}'. Every path must be under it; a relative path is taken from it. " +
        "For a file of your own (a picture, a result, a scratch netlist) write under '{scratch}', which this server " +
        "keeps for that.",
        ("path", path), ("root", root), ("scratch", scratch));

    public static Diagnostic ServeUnknownTool(string tool, string known) => Diagnostic.Create(
        "serve.tool.unknown", DiagnosticSeverity.Error,
        "No tool named '{tool}'. Tools: {known}", ("tool", tool), ("known", known));

    /// <summary>A required tool argument that was not given. The adapter refuses rather than
    /// choosing for the client (R-aut-1).</summary>
    public static Diagnostic ServeArgumentRequired(string tool, string argument) => Diagnostic.Create(
        "serve.args.required", DiagnosticSeverity.Error,
        "{tool}: '{argument}' is required.", ("tool", tool), ("argument", argument));

    public static Diagnostic ServeArgumentUnknownValue(string tool, string argument, string value, string allowed) =>
        Diagnostic.Create(
            "serve.args.unknown-value", DiagnosticSeverity.Error,
            "{tool}: '{argument}' does not take '{value}'. One of: {allowed}",
            ("tool", tool), ("argument", argument), ("value", value), ("allowed", allowed));

    /// <summary>An argument that belongs to another mode of the same tool. Named as such, because
    /// "unknown option grid" is a worse answer than "grid is lp's, not lpp's".</summary>
    public static Diagnostic ServeArgumentNotForMode(string tool, string argument, string mode) =>
        Diagnostic.Create(
            "serve.args.not-for-mode", DiagnosticSeverity.Error,
            "{tool}: '{argument}' does not apply to {mode}.",
            ("tool", tool), ("argument", argument), ("mode", mode));

    public static Diagnostic ServeArgumentWrongType(string tool, string argument, string expected) =>
        Diagnostic.Create(
            "serve.args.wrong-type", DiagnosticSeverity.Error,
            "{tool}: '{argument}' expects {expected}.",
            ("tool", tool), ("argument", argument), ("expected", expected));

    /// <summary>The invocation threw. A server survives it and reports it; the alternative is a
    /// client whose connection simply ends.</summary>
    public static Diagnostic ServeToolFailed(string tool, string message) => Diagnostic.Create(
        "serve.tool.failed", DiagnosticSeverity.Error,
        "{tool} failed: {message}", ("tool", tool), ("message", message));

    /// <summary>The client cancelled. Its own exit code is 130, the one `em` already uses for a run
    /// stopped at a work boundary (cli.md §7).</summary>
    /// <summary>EMB-5 R-emb5-1 — a <c>job</c> id this server never issued. Names the ones it did.</summary>
    public static Diagnostic ServeJobUnknown(string id, string known) => Diagnostic.Create(
        "serve.job.unknown", DiagnosticSeverity.Error,
        "job: no job '{id}'. Jobs: {known}. A job lasts as long as the server that started it.",
        ("id", id), ("known", known.Length == 0 ? "none" : known));

    /// <summary>EMB-5 R-emb5-1 — <c>result</c> asked of a job still going. Says what to ask instead.</summary>
    public static Diagnostic ServeJobNotFinished(string id, string state) => Diagnostic.Create(
        "serve.job.not-finished", DiagnosticSeverity.Error,
        "job: '{id}' is {state} and has no result yet. Ask job action=status id={id} for its progress, or " +
        "job action=cancel id={id} to stop it.", ("id", id), ("state", state));

    /// <summary>brief-em3d-146 — <c>stop</c>, <c>pause</c> or <c>resume</c> of a run that has none of them.</summary>
    public static Diagnostic ServeJobCannotHold(string id, string action) => Diagnostic.Create(
        "serve.job.cannot-hold", DiagnosticSeverity.Error,
        "job: '{id}' cannot be told to {action}. A running optimization or yield run takes stop, pause and resume, a corner " +
        "sweep excepted; a planar EM sweep takes stop. job action=cancel ends any run.", ("id", id), ("action", action));

    public static Diagnostic ServeCancelled(string tool) => Diagnostic.Create(
        "serve.tool.cancelled", DiagnosticSeverity.Error,
        "{tool} was cancelled.", ("tool", tool));

    /// <summary>
    /// The picture was drawn and written, and it is too large to hand back inside the tool result
    /// (R-rnd5-4).
    ///
    /// <para><b>It is a refusal and never a truncation, and never a silent omission.</b> Half a PNG
    /// is not a smaller PNG, and a client that asked for a picture and got nothing back with nothing
    /// said simply asks again — so the useful answer is the size it came to, the cap it passed, and
    /// the arguments that would bring it under. The FILE is still written and still named in
    /// <c>outputs</c>; only the attachment is withheld.</para>
    ///
    /// <para>The four named arguments are the ones that actually move the number, in the order they
    /// move it by: on a real board an SVG is 23.5 MB at <c>--detail full</c> and 6.2 MB at
    /// <c>--detail screen</c>, and a PNG of the same board is 1.4 MB because a raster's size is set
    /// by its pixels rather than by the geometry behind them (<c>src/Cli/RESOLVED.md</c>, RND-2).
    /// </para>
    /// </summary>
    public static Diagnostic ServeImageTooLarge(string path, long bytes, long cap) => Diagnostic.Create(
        "serve.image.too-large", DiagnosticSeverity.Warning,
        "'{path}' is {bytes} bytes, over the {cap}-byte attachment cap, so it is not attached — the " +
        "file is written and named in outputs. Narrow it with --detail screen, --layers, --window " +
        "or a smaller --size, or ask for .png rather than a vector format.",
        ("path", path), ("bytes", bytes), ("cap", cap));

    /// <summary>The run said it wrote a file and the adapter could not read it back. Reported rather
    /// than swallowed: the alternative is a result that silently carries no picture and looks exactly
    /// like one that was never asked for an attachment.</summary>
    public static Diagnostic ServeImageUnreadable(string path, string message) => Diagnostic.Create(
        "serve.image.unreadable", DiagnosticSeverity.Warning,
        "'{path}' could not be read back to attach: {message}", ("path", path), ("message", message));

    // ── history (RC-3) ────────────────────────────────────────────────────────────────────────────

    public static Diagnostic HistoryNounRequired() => new(
        "history.args.noun-required", DiagnosticSeverity.Error,
        "history: say what to do — 'history checkpoint <workspace>'.");

    public static Diagnostic HistoryUnknownNoun(string noun) => Diagnostic.Create(
        "history.args.unknown-noun", DiagnosticSeverity.Error,
        "history: there is nothing called '{noun}'. Known: checkpoint, list, restore, commit, "
      + "versions, clone, pins, pin, unpin, fetch, send.", ("noun", noun));

    /// <summary>RC-5 R-rc5-23. <c>restore</c> needs to be told WHICH one, and the answer is a
    /// sequence out of <c>history list</c> — never an object identity, which is the vocabulary this
    /// surface does not use.</summary>
    public static Diagnostic HistoryRestoreNeedsAPoint() => new(
        "history.restore.point-required", DiagnosticSeverity.Error,
        "history restore: say which restore point, as --point <number> from 'history list'.");

    public static Diagnostic HistoryNoSuchPoint(long sequence) => Diagnostic.Create(
        "history.restore.no-such-point", DiagnosticSeverity.Error,
        "This workspace has no restore point {sequence}. 'history list' shows the ones it has.",
        ("sequence", sequence));

    /// <summary>
    /// RC-10 R-rc10-21. <c>--kinds</c> was given something that is not one of the five the panel's own
    /// filter has. <b>Named, with the list</b>, rather than silently ignored: a caller who mistyped
    /// <c>save-point</c> would otherwise get a shorter list and no reason for it, which is the same
    /// wrong answer R-rc10-10 exists to prevent one panel over.
    /// </summary>
    public static Diagnostic HistoryUnknownKind(string kind) => Diagnostic.Create(
        "history.list.unknown-kind", DiagnosticSeverity.Error,
        "history list: there is nothing to show called '{kind}'. Known: versions, save-points, "
      + "ai-batches, automatic, tidied-away.",
        ("kind", kind));

    /// <summary>
    /// RC-10 R-rc10-10. <b>A search whose answer is incomplete says so.</b> Returning fewer results
    /// than exist would be a wrong answer rather than a short one, and the caller would have no way to
    /// tell the two apart.
    /// </summary>
    public static Diagnostic HistoryThinnedAlsoMatch(int count) => Diagnostic.Create(
        "history.list.thinned-also-match", DiagnosticSeverity.Info,
        "{count} entries that were tidied away also match. Add 'tidied-away' to --kinds to see them.",
        ("count", count.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The list is empty. Not a failure — it is the ordinary state of a workspace no
    /// boundary has reached yet.</summary>
    public static Diagnostic HistoryNothingKeptYet(string path) => Diagnostic.Create(
        "history.list.empty", DiagnosticSeverity.Info,
        "'{path}' has no restore points yet.", ("path", path));

    public static Diagnostic HistoryNotAWorkspace(string path) => Diagnostic.Create(
        "history.input.not-a-workspace", DiagnosticSeverity.Error,
        "'{path}' is not a workspace folder — there is no .cws in it.", ("path", path));

    /// <summary>R-rc3-3 makes absence SILENT on every automatic path. This one is not automatic: the
    /// caller typed the command, so they are told rather than left with a no-op.</summary>
    public static Diagnostic HistoryNoGit() => new(
        "history.git.unavailable", DiagnosticSeverity.Error,
        "circuitRF could not find a git to use on this machine, so it cannot keep a history. "
      + "Install one, or name it in Settings ▸ Revision Control.");

    /// <summary>
    /// RC-5 R-rc5-15. <b>The dialog's question, as a refusal naming the flags that answer it</b> —
    /// the rule <c>new</c> and <c>import</c> already follow: anything the GUI would have ASKED is a
    /// refusal here, never a guess. §9A.1 decides why it is a refusal rather than a default:
    /// including a file is irreversible and leaving it out is not, and a headless run has nobody to
    /// undo the wrong answer.
    /// </summary>
    public static Diagnostic HistoryLargeFilesNeedAnAnswer(string names, int count) => Diagnostic.Create(
        "history.large-files.unanswered", DiagnosticSeverity.Error,
        "{count} file(s) here are much larger than a design document and have never been kept: "
      + "{names}. Say what they are: --include-large to keep them (one copy now, one more whenever "
      + "they change), or --leave-out <path> for each one to leave out. Nothing was recorded.",
        ("count", (object?)count), ("names", names));

    // ── the batch, on `serve` (RC-5 §5.3a, §5.3b) ─────────────────────────────────────────────────

    /// <summary>R-rc5-6g. The state, advertised rather than inferred — an agent left to deduce it
    /// from the filesystem will deduce it wrongly.</summary>
    public static Diagnostic BatchState(string state, bool open, string? intent, string root)
        => Diagnostic.Create(
            "batch.state", DiagnosticSeverity.Info,
            "This workspace keeps a history: {state}. A change is currently open: {open}{intent}. "
          + "Its folder is {root}.",
            ("state", state), ("open", open ? "yes" : "no"),
            ("intent", open && intent is { Length: > 0 } ? $" (\"{intent}\")" : ""),
            ("root", root));

    /// <summary>R-rc5-6h. One entry per rule, so a client that reads only sentences still gets them.</summary>
    public static Diagnostic BatchRule(int number, string text) => Diagnostic.Create(
        "batch.rule", DiagnosticSeverity.Info, "Rule {n}. {text}",
        ("n", number), ("text", text));

    /// <summary>
    /// R-rc5-6i. <b>Said with every refusal</b>, because the failure this pair exists to prevent is
    /// the HELPFUL one: an agent that, finding no mechanism available, makes its own arrangements and
    /// reports success — leaving the designer told they are protected by something they cannot go back
    /// through.
    /// </summary>
    public static Diagnostic BatchImproviseNothing() => new(
        "batch.improvise-nothing", DiagnosticSeverity.Warning,
        "Stop and say this to the designer. Do not commit anything of your own, do not copy the "
      + "folder, and do not arrange any other backup: circuitRF would not know about it and the "
      + "designer could not go back through it.");

    public static Diagnostic BatchClosed(int modified) => Diagnostic.Create(
        "batch.closed", DiagnosticSeverity.Info,
        "The change is closed. {n} file(s) in the workspace differ from how it was when it opened.",
        ("n", modified));

    /// <summary>R-rc5-6d. Not an error: an agent that died and restarted must be able to say so, and
    /// the restore point it needed was taken before any of that.</summary>
    public static Diagnostic BatchWasNotOpen() => new(
        "batch.was-not-open", DiagnosticSeverity.Info,
        "No change was open. Nothing needed closing.");

    // ── the narrative half (RC-7 R-rc7-22) ────────────────────────────────────────────────────────

    /// <summary>
    /// The list is empty. <b>Not a failure</b> — a workspace with restore points and no versions is
    /// the ordinary state of one nobody has deliberately kept a version of, which is most of them.
    /// </summary>
    public static Diagnostic HistoryNoVersionsYet(string path) => Diagnostic.Create(
        "history.versions.empty", DiagnosticSeverity.Info,
        "You have not kept a version of '{path}' yet.", ("path", path));

    /// <summary>
    /// R-rc7-4. <b>This surface names a version by its identity, and only this one.</b> The
    /// restore-point nouns beside it take an ordering number instead, because those are circuitRF's
    /// own and nobody outside it has an identifier for one.
    /// </summary>
    public static Diagnostic HistoryNoSuchVersion(string wanted) => Diagnostic.Create(
        "history.versions.no-such-version", DiagnosticSeverity.Error,
        "This workspace has no version starting {wanted}. 'history versions' shows the ones it has.",
        ("wanted", wanted));

    public static Diagnostic HistoryNoRepository(string path) => Diagnostic.Create(
        "history.repository.absent", DiagnosticSeverity.Error,
        "'{path}' is not keeping a history yet. Pass --create-repository to start one.",
        ("path", path));

    // ── clone and the pin (RC-9 R-rc9-20) ─────────────────────────────────────────────────────────

    /// <summary>
    /// <c>clone</c> takes two positions and neither can be guessed. <b>Not a default destination</b>:
    /// git would derive one from the address, and a folder appearing somewhere the caller did not name
    /// is the surprise §0 forbids — the more so on a build machine, where nobody is watching.
    /// </summary>
    public static Diagnostic CloneNeedsSourceAndDestination() => new(
        "history.clone.args", DiagnosticSeverity.Error,
        "history clone: say where to copy from and where to put it — "
      + "'history clone <address> <folder>'.");

    /// <summary>
    /// R-rc9-9. The pin is on the ALIAS, so an alias is what names one. There is deliberately no way
    /// to pin a cell: one referenced workspace is one repository with one identity, and a per-cell
    /// spelling would let one design reference two mutually inconsistent versions of one library.
    /// </summary>
    public static Diagnostic PinNeedsAnAlias() => new(
        "history.pin.alias-required", DiagnosticSeverity.Error,
        "history pin: say which referenced workspace, as --alias <name>. 'history pins <workspace>' "
      + "lists them. A pin is per referenced workspace, never per cell.");

    /// <summary>This workspace references nothing, so there is nothing to pin.</summary>
    public static Diagnostic NoWorkspaceReferencesHere(string path) => Diagnostic.Create(
        "history.pins.none", DiagnosticSeverity.Info,
        "'{path}' does not reference any other workspace.", ("path", path));

    // ── render (brief-render-2-render-verb.md) ────────────────────────────────────────────────────
    //
    // R-rnd0-6, unchanged from the authoring verbs: anything the GUI would have ASKED in a dialog is a
    // refusal naming the flag that answers it, never a default chosen on the caller's behalf. Two of
    // these are worth reading for the reason rather than the sentence:
    //
    //   * `render.viewport.unit-required` — R-rnd2-4. `--window 0,0,500,300` on a layout could mean
    //     DBU, micrometres or millimetres. Those are three pictures six orders of magnitude apart and
    //     all three are plausible, so the refusal prints what it WOULD have accepted rather than
    //     guessing. This is `sweep-unit-scale-and-mark`'s failure class, and it is the same shape of
    //     argument.
    //   * `render.layers.unknown` — R-rnd2-7. A misspelled layer that was silently skipped produces a
    //     picture without that layer, which a caller cannot tell apart from a layer that is genuinely
    //     empty. The refusal names the verb that answers the question instead.
    //
    // And one that is deliberately NOT a warning: `render.tech.unresolved` is Info. An orphan `.clay`
    // handed over by a converter has no workspace above it BY CONSTRUCTION and renders on the fallback
    // palette exactly as the layout editor does — a first-class input, not a degraded one (R-rnd2-1).

    public static Diagnostic RenderPathRequired() => new(
        "render.args.path-required", DiagnosticSeverity.Error,
        "render: a path is required — a .csch, .csym, .clay or .cdd, a cell folder, or a workspace "
      + "with --cell.");

    public static Diagnostic RenderUnknownOption(string option) => Diagnostic.Create(
        "render.args.unknown-option", DiagnosticSeverity.Error,
        "render: unknown option '{option}'.", ("option", option));

    public static Diagnostic RenderMultiplePaths() => new(
        "render.args.multiple-paths", DiagnosticSeverity.Error,
        "render: one path, please.");

    public static Diagnostic RenderOutputRequired() => new(
        "render.args.output-required", DiagnosticSeverity.Error,
        "render: -o <file.svg|.pdf|.png> is required. There is no picture on stdout — stdout carries "
      + "the result document, which has to be able to co-exist with the file that was written.");

    public static Diagnostic RenderPathNotFound(string path) => Diagnostic.Create(
        "render.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    /// <summary>A path circuitRF can read but cannot DRAW — a `.ctech`, a `.cnl`, a Touchstone. Named
    /// rather than called unreadable: `check` reads all of those and this verb does not draw them.</summary>
    public static Diagnostic RenderNotDrawable(string path, string kind) => Diagnostic.Create(
        "render.path.not-drawable", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and render draws a schematic, a symbol or a layout. "
      + "`circuitrf check` reads it; `circuitrf convert` reads an interchange file.",
        ("path", path), ("kind", kind));

    public static Diagnostic RenderUnknownOutputFormat(string path, string extension) => Diagnostic.Create(
        "render.output.unknown-format", DiagnosticSeverity.Error,
        "render: '{path}' has extension '{extension}', which this verb does not write — it writes "
      + ".svg, .pdf and .png. Say --format svg|pdf|png to write one of those to that path anyway.",
        ("path", path), ("extension", extension));

    public static Diagnostic RenderUnknownFormatName(string text) => Diagnostic.Create(
        "render.args.unknown-format", DiagnosticSeverity.Error,
        "render: --format takes svg, pdf or png, got '{text}'.", ("text", text));

    /// <summary>R-rnd2-1 / R-rnd0-6: a cell folder holding more than one view is the dialog's own
    /// question, so it is a refusal that LISTS them and names the flag.</summary>
    public static Diagnostic RenderViewRequired(string path, string views) => Diagnostic.Create(
        "render.cell.view-required", DiagnosticSeverity.Error,
        "'{path}' holds {views}. Say which with --view schematic|symbol|layout.",
        ("path", path), ("views", views));

    public static Diagnostic RenderNoSuchView(string path, string view) => Diagnostic.Create(
        "render.cell.no-view", DiagnosticSeverity.Error,
        "'{path}' has no {view} view.", ("path", path), ("view", view));

    /// <summary>Primacy is <c>CellFolder.ResolvePrimary</c>'s answer and no other — a view sub-folder
    /// holding several files with none named primary is the same question, asked of the `.ccell`.</summary>
    public static Diagnostic RenderNoPrimary(string path, string view, string state) => Diagnostic.Create(
        "render.cell.no-primary", DiagnosticSeverity.Error,
        "'{path}': the {view} sub-folder does not resolve to one file ({state}). Name the file "
      + "directly, or record a primary in its .ccell.",
        ("path", path), ("view", view), ("state", state));

    public static Diagnostic RenderCellRequired(string path) => Diagnostic.Create(
        "render.workspace.cell-required", DiagnosticSeverity.Error,
        "'{path}' is a workspace. Say which cell with --cell <name> — rendering \"the workspace\" is "
      + "not a picture of anything.", ("path", path));

    public static Diagnostic RenderNoSuchCell(string workspace, string cell, string known) => Diagnostic.Create(
        "render.workspace.no-such-cell", DiagnosticSeverity.Error,
        "'{workspace}' has no cell called '{cell}'. It holds: {known}",
        ("workspace", workspace), ("cell", cell), ("known", known));

    public static Diagnostic RenderAmbiguousCell(string cell, string paths) => Diagnostic.Create(
        "render.workspace.ambiguous-cell", DiagnosticSeverity.Error,
        "More than one cell is called '{cell}': {paths}. Give the cell folder's path instead.",
        ("cell", cell), ("paths", paths));

    /// <summary>R-rnd2-3: the three viewport modes are refused TOGETHER rather than ordered, because a
    /// precedence nobody stated is an invention. <c>explain</c>'s own three questions do the same.</summary>
    public static Diagnostic RenderViewportModes(string modes) => Diagnostic.Create(
        "render.viewport.multiple-modes", DiagnosticSeverity.Error,
        "render: {modes} ask for different viewports. Pass one of --fit, --window or --center/--span.",
        ("modes", modes));

    public static Diagnostic RenderWindowMalformed(string text) => Diagnostic.Create(
        "render.viewport.malformed", DiagnosticSeverity.Error,
        "render: --window expects x0,y0,x1,y1, got '{text}'.", ("text", text));

    public static Diagnostic RenderCenterMalformed(string text) => Diagnostic.Create(
        "render.viewport.center-malformed", DiagnosticSeverity.Error,
        "render: --center expects x,y, got '{text}'.", ("text", text));

    public static Diagnostic RenderSpanRequired() => new(
        "render.viewport.span-required", DiagnosticSeverity.Error,
        "render: --center needs --span <width>, and --span needs --center <x,y>. The height follows "
      + "from the output's aspect.");

    /// <summary>R-rnd2-4, and the place the unit rule bites.</summary>
    public static Diagnostic RenderCoordinateNeedsUnit(string option, string text, string examples)
        => Diagnostic.Create(
            "render.viewport.unit-required", DiagnosticSeverity.Error,
            "render: {option} '{text}' is a bare number, and a layout coordinate carries a unit — "
          + "DBU, micrometres and millimetres differ by orders of magnitude on identical text. "
          + "Write it as {examples}.",
            ("option", option), ("text", text), ("examples", examples));

    public static Diagnostic RenderCoordinateMalformed(string option, string text) => Diagnostic.Create(
        "render.viewport.coordinate-malformed", DiagnosticSeverity.Error,
        "render: {option} '{text}' is not a length — write a number with a unit (nm, um, mm, mil, in).",
        ("option", option), ("text", text));

    public static Diagnostic RenderWindowEmpty(string text) => Diagnostic.Create(
        "render.viewport.empty", DiagnosticSeverity.Error,
        "render: --window '{text}' has no area.", ("text", text));

    public static Diagnostic RenderSizeMalformed(string text) => Diagnostic.Create(
        "render.size.malformed", DiagnosticSeverity.Error,
        "render: --size expects <width>x<height> in whole units, got '{text}'.", ("text", text));

    // ── render, a `.cdd` (RND-4) ─────────────────────────────────────────────
    //
    // R-rnd4-4's rule runs through all of these: an UNRESOLVED source is a refusal naming --data,
    // never an empty plot. An empty plot is the single most dangerous output in this brief — it is a
    // valid picture, it exports cleanly, and it looks exactly like a measurement that came back
    // empty.

    public static Diagnostic RenderPlotMalformed(string text) => Diagnostic.Create(
        "render.plot.malformed", DiagnosticSeverity.Error,
        "render: --plot expects a 1-based plot number, got '{text}'.", ("text", text));

    public static Diagnostic RenderCddUnreadable(string path, string reason) => Diagnostic.Create(
        "render.cdd.unreadable", DiagnosticSeverity.Error,
        "render: '{path}' is not a readable data display — {reason}.",
        ("path", path), ("reason", reason));

    public static Diagnostic RenderCddEmpty(string path) => Diagnostic.Create(
        "render.cdd.empty", DiagnosticSeverity.Error,
        "render: '{path}' holds no plots.", ("path", path));

    /// <summary>The sentinel with nothing bound to it. Names BOTH the sentinel and the flag, because
    /// a caller reading only the flag would not know which of its sources the document wanted.</summary>
    public static Diagnostic RenderCddSelectedUnbound(string sentinel) => Diagnostic.Create(
        "render.cdd.selected-unbound", DiagnosticSeverity.Error,
        "render: this display's traces read the selected dataset ('{sentinel}'), and headlessly there "
      + "is no selection to read. Name the file with --data <path>.", ("sentinel", sentinel));

    public static Diagnostic RenderCddSourceUnresolved(string sourceRef, string tried) => Diagnostic.Create(
        "render.cdd.source-unresolved", DiagnosticSeverity.Error,
        "render: this display reads '{sourceRef}', which is not here (looked at {tried}). Name it with "
      + "--data <path>.", ("sourceRef", sourceRef), ("tried", tried));

    /// <summary>
    /// A source the DOCUMENT names was found and could not be read (AUT-9 R-aut9-7).
    ///
    /// <para><b>Three different problems, three different sentences.</b> This used to be reported
    /// through <see cref="RenderCddUnreadable"/> — "'&lt;path&gt;' is not a readable data display" —
    /// with the RESULT file's path substituted into it. A caller reasonably concluded the
    /// <c>.cdd</c> it had just written was malformed and rewrote it, when the malformed file was the
    /// <c>.npy</c> the display points at. So this one names the source, says which document
    /// referenced it, and stays distinct from a bad <c>--data</c> argument
    /// (<see cref="RenderDataUnreadable"/>) and from a bad document
    /// (<see cref="RenderCddUnreadable"/>).</para>
    /// </summary>
    public static Diagnostic RenderCddSourceUnreadable(
        string sourceRef, string sourcePath, string document, string reason) => Diagnostic.Create(
        "render.cdd.source-unreadable", DiagnosticSeverity.Error,
        "render: '{document}' reads '{sourceRef}', and that file could not be read — {reason} "
      + "({sourcePath}). The data display itself is fine; name a readable result with --data <path>.",
        ("sourceRef", sourceRef), ("sourcePath", sourcePath),
        ("document", document), ("reason", reason));

    public static Diagnostic RenderDataNotFound(string path) => Diagnostic.Create(
        "render.data.not-found", DiagnosticSeverity.Error,
        "render: --data '{path}' does not exist.", ("path", path));

    public static Diagnostic RenderDataUnreadable(string path, string reason) => Diagnostic.Create(
        "render.data.unreadable", DiagnosticSeverity.Error,
        "render: --data '{path}' could not be read — {reason}.", ("path", path), ("reason", reason));

    /// <summary>R-rnd4-4's last clause: a <c>--data</c> that binds nothing is a refusal, not a shrug.</summary>
    public static Diagnostic RenderDataBindsNothing(string path, string referenced) => Diagnostic.Create(
        "render.data.binds-nothing", DiagnosticSeverity.Error,
        "render: --data '{path}' matches nothing this display reads. It reads {referenced}.",
        ("path", path), ("referenced", referenced));

    public static Diagnostic RenderNoSuchTab(string asked, string available) => Diagnostic.Create(
        "render.tab.not-found", DiagnosticSeverity.Error,
        "render: no tab '{asked}'. This display has {available}.", ("asked", asked), ("available", available));

    /// <summary>brief-ddl-1 R-ddl1-10: a <c>--marker</c> that is not <c>name=value</c> or <c>name=#index</c>.</summary>
    public static Diagnostic RenderMarkerMalformed(string text) => Diagnostic.Create(
        "render.marker.malformed", DiagnosticSeverity.Error,
        "render: --marker '{text}' — write name=value with its unit (m1=2.4GHz) or name=#index (m1=#17).",
        ("text", text));

    /// <summary>brief-ddl-1 R-ddl1-10: a <c>--marker</c> naming no marker, or one the display cannot tell apart —
    /// the reason lists the markers, or the tabs the name is on.</summary>
    public static Diagnostic RenderMarkerUnresolved(string name, string reason) => Diagnostic.Create(
        "render.marker.not-found", DiagnosticSeverity.Error,
        "render: --marker {name}: {reason}", ("name", name), ("reason", reason));

    /// <summary>brief-ddl-1 R-ddl1-10: the marker exists but cannot be put where <c>--marker</c> asked.</summary>
    public static Diagnostic RenderMarkerNotPlaced(string text, string reason) => Diagnostic.Create(
        "render.marker.not-placed", DiagnosticSeverity.Error,
        "render: --marker {text} — {reason}", ("text", text), ("reason", reason));

    /// <summary>brief-ddl-5 R-ddl5-10: a <c>--control</c> that is not <c>name=value</c> or <c>name=#stop</c>.</summary>
    public static Diagnostic RenderControlMalformed(string text) => Diagnostic.Create(
        "render.control.malformed", DiagnosticSeverity.Error,
        "render: --control '{text}' — write name=value with its unit (slider1=2.4GHz) or name=#stop (slider1=#5).",
        ("text", text));

    /// <summary>brief-ddl-5 R-ddl5-10: a <c>--control</c> naming no control, or a value it cannot take.</summary>
    public static Diagnostic RenderControlUnresolved(string text, string reason) => Diagnostic.Create(
        "render.control.not-set", DiagnosticSeverity.Error,
        "render: --control {text} — {reason}", ("text", text), ("reason", reason));

    public static Diagnostic RenderNoSuchPlot(int asked, int count) => Diagnostic.Create(
        "render.plot.not-found", DiagnosticSeverity.Error,
        "render: --plot {asked} — this tab has {count} plot(s).", ("asked", asked), ("count", count));

    public static Diagnostic RenderTracesNotApplicable() => Diagnostic.Create(
        "render.trace.not-applicable", DiagnosticSeverity.Error,
        "render: --require-traces needs a .cdd data display.");

    public static Diagnostic RenderTracesNotLoaded(int tab, int plot, int expected, int loaded) => Diagnostic.Create(
        "render.trace.not-loaded", DiagnosticSeverity.Error,
        "render: tab {tab}, plot {plot} loaded {loaded} of {expected} curves. Check the saved source references.",
        ("tab", tab), ("plot", plot), ("loaded", loaded), ("expected", expected));

    public static Diagnostic RenderTraceUnresolved(int tab, int plot, int trace, string reason) => Diagnostic.Create(
        "render.trace.unresolved", DiagnosticSeverity.Error,
        "render: tab {tab}, plot {plot}, trace {trace} could not resolve — {reason}",
        ("tab", tab), ("plot", plot), ("trace", trace), ("reason", reason));

    public static Diagnostic RenderTraceNoData(int tab, int plot, int trace) => Diagnostic.Create(
        "render.trace.no-data", DiagnosticSeverity.Error,
        "render: tab {tab}, plot {plot}, trace {trace} has no point with finite X and Y.",
        ("tab", tab), ("plot", plot), ("trace", trace));

    /// <summary>R-rnd4-5: multi-page is PDF's alone. SVG and PNG are single-page formats, and
    /// inventing out-1.svg, out-2.svg from one -o is a filename this tool made up (R-rnd0-6).</summary>
    public static Diagnostic RenderAllTabsNotMultiPage(string format) => Diagnostic.Create(
        "render.all-tabs.single-page", DiagnosticSeverity.Error,
        "render: --all-tabs writes one page per tab and {format} is a single-page format. Write a "
      + ".pdf, or pick one tab with --tab.", ("format", format));

    /// <summary>Both spellings of "which tab", refused together rather than ordered — R-rnd2-3's rule
    /// for the viewport modes, applied to the one other place this verb takes two answers to one
    /// question.</summary>
    public static Diagnostic RenderTabAndAllTabs() => Diagnostic.Create(
        "render.tab.conflict", DiagnosticSeverity.Error,
        "render: --tab names one tab and --all-tabs writes every one of them. Pass one or the other.");

    /// <summary>
    /// An option that means something for a drawing and nothing for a data display. Named rather
    /// than ignored: a caller that passed --window expecting a crop would otherwise get a full
    /// picture back with no hint that its flag did nothing.
    /// </summary>
    public static Diagnostic RenderCddViewportUnsupported(string option) => Diagnostic.Create(
        "render.cdd.not-applicable", DiagnosticSeverity.Error,
        "render: {option} describes a drawing — a viewport in world coordinates, a layer, a level of "
      + "detail — and a data display has none of those; its plots carry their own axis windows and "
      + "its page is laid out to fit them. Use --tab, --plot and --size.", ("option", option));

    /// <summary>
    /// A colour theme asked of a data display, whose colours do not come from a <c>.ccolor</c>.
    ///
    /// <para>Its own refusal rather than <see cref="RenderCddViewportUnsupported"/>'s because the
    /// reason is different and the remedy is different: the flag is not describing a drawing, it is
    /// naming a palette a plot does not read. A display's two palettes are the light and dark
    /// <c>RenderTheme</c>s, chosen by <c>--variant</c>.</para>
    /// </summary>
    public static Diagnostic RenderCddThemeUnsupported(string name) => Diagnostic.Create(
        "render.cdd.theme-not-applicable", DiagnosticSeverity.Error,
        "render: a data display draws on its own plot palette, not on a .ccolor theme, so --theme "
      + "'{name}' would have been ignored. Its two palettes are chosen with --variant light or "
      + "--variant dark.", ("name", name));

    // ── render, a 3D EM setup (brief-em3d-5) ─────────────────────────────────

    /// <summary>R-em3d5-2a: a planar `.cem` has no 3D problem to draw, and what a picture of it would
    /// show is its layout — so the refusal names the file to render instead.</summary>
    public static Diagnostic RenderEm3dPlanar(string path, string layout) => Diagnostic.Create(
        "render.em3d.planar", DiagnosticSeverity.Error,
        "render: '{path}' is a planar EM setup (it sets no Solver3D), so it has no 3D problem to draw. "
      + "What it solves is its layout: render '{layout}'.",
        ("path", path), ("layout", layout));

    /// <summary>R-em3d5-2b: which of the three pictures is the caller's question, never defaulted.</summary>
    public static Diagnostic RenderEm3dViewRequired(string path) => Diagnostic.Create(
        "render.em3d.view-required", DiagnosticSeverity.Error,
        "render: '{path}' is a 3D EM setup. Say which picture: --section z=<length> (the XY plane at "
      + "that height), --section xz@y=<length> or --section yz@x=<length> (vertical cuts), or --iso "
      + "(an isometric outline).", ("path", path));

    /// <summary>R-em3d5-2b: refused together rather than ordered, as --fit/--window are.</summary>
    public static Diagnostic RenderEm3dMultipleViews(string views) => Diagnostic.Create(
        "render.em3d.multiple-views", DiagnosticSeverity.Error,
        "render: {views} ask for different pictures. Pass exactly one --section or --iso per render.",
        ("views", views));

    public static Diagnostic RenderEm3dSectionMalformed(string text) => Diagnostic.Create(
        "render.em3d.section-malformed", DiagnosticSeverity.Error,
        "render: --section '{text}' is not a plane. Write z=<length>, xz@y=<length> or yz@x=<length>, "
      + "for example z=35um.", ("text", text));

    /// <summary>R-em3d5-2b: every length carries an SI unit, for the reason a layout coordinate does.</summary>
    public static Diagnostic RenderEm3dUnitRequired(string text, string examples) => Diagnostic.Create(
        "render.em3d.unit-required", DiagnosticSeverity.Error,
        "render: --section '{text}' gives a bare number, and a 3D length carries a unit — nanometres, "
      + "micrometres and millimetres are three plausible planes. Write it as {examples}.",
        ("text", text), ("examples", examples));

    /// <summary>An option that describes a layout drawing and nothing a 3D picture has. Named rather
    /// than ignored, on R-rnd0-6's rule.</summary>
    public static Diagnostic RenderEm3dNotApplicable(string option) => Diagnostic.Create(
        "render.em3d.not-applicable", DiagnosticSeverity.Error,
        "render: {option} describes a layout or a data display, and a 3D setup's picture has neither "
      + "its viewport nor its layers: it is framed on the model and drawn whole. Use --section or --iso, "
      + "with --size, --margin, --theme, --variant and --background.", ("option", option));

    public static Diagnostic RenderEm3dNotA3dSetup(string option, string path, string kind) => Diagnostic.Create(
        "render.em3d.not-3d", DiagnosticSeverity.Error,
        "render: {option} draws a 3D EM setup (a .cem with a Solver3D), and '{path}' is {kind}.",
        ("option", option), ("path", path), ("kind", kind));

    // ── render --transparency (brief-em3d-92 D5) ─────────────────────────────────────────────

    public static Diagnostic RenderTransparencyNotA3dView(string path, string kind) => Diagnostic.Create(
        "render.transparency.not-3d-view", DiagnosticSeverity.Error,
        "render: --transparency sets how see-through an object of a 3D view (.c3d) is drawn, and '{path}' is {kind}. Render the "
      + ".c3d itself.", ("path", path), ("kind", kind));

    public static Diagnostic RenderTransparencyMalformed(string text) => Diagnostic.Create(
        "render.transparency.malformed", DiagnosticSeverity.Error,
        "render: --transparency takes name=percent, a whole number (lid=60, or a group's path: pa/match=40); '{text}' is not that.",
        ("text", text));

    /// <summary>The range refusal, its sentence built from C3dTransparency.Max.</summary>
    public static Diagnostic RenderTransparencyRange(string name, long percent) => Diagnostic.Create(
        "render.transparency.range", DiagnosticSeverity.Error, "render: --transparency: {why}",
        ("why", CircuitRF.Design.ThreeD.C3dTransparency.OutOfRange($"'{name}'", percent)));

    public static Diagnostic RenderTransparencyUnknown(string name, string path, string names) => Diagnostic.Create(
        "render.transparency.unknown", DiagnosticSeverity.Error,
        "render: --transparency names '{name}', which is no object, instance or group of '{path}'. It has: {names}.",
        ("name", name), ("path", path), ("names", names));

    // ── brief-em3d-110: render --look realistic ──────────────────────────────────────────────────

    public static Diagnostic RenderLookUnknown(string text) => Diagnostic.Create(
        "render.look.unknown", DiagnosticSeverity.Error,
        "render: --look is plain (the default: the outline and section pictures) or realistic (the 3D view's realistic view); '{text}' is neither.",
        ("text", text));

    /// <summary>--look-set or --supersample typed without --look realistic: refused rather than ignored.</summary>
    public static Diagnostic RenderLookOptionNeedsRealistic(string option) => Diagnostic.Create(
        "render.look.needs-realistic", DiagnosticSeverity.Error,
        "render: {option} changes the realistic picture, and this render is not one: add --look realistic.", ("option", option));

    /// <summary>--look realistic on anything but a .c3d: only a 3D view has appearances and a Look.</summary>
    public static Diagnostic RenderLookNotA3dView(string path, string kind) => Diagnostic.Create(
        "render.look.not-a-3d-view", DiagnosticSeverity.Error,
        "render: --look realistic draws a 3D view's materials as they look, and '{path}' is a {kind}, which has no appearances and no Look. "
      + "Render the .c3d it draws.", ("path", path), ("kind", kind));

    public static Diagnostic RenderLookNotPng(string format) => Diagnostic.Create(
        "render.look.not-png", DiagnosticSeverity.Error,
        "render: a realistic picture is pixels; use .png. A {format} page is drawn by --look plain.", ("format", format));

    public static Diagnostic RenderLookOptionNotApplicable(string option, string why) => Diagnostic.Create(
        "render.look.not-applicable", DiagnosticSeverity.Error,
        "render: {option} is not drawn on a realistic picture: {why}", ("option", option), ("why", why));

    public static Diagnostic RenderLookDirectionRequired(string path) => Diagnostic.Create(
        "render.look.direction-required", DiagnosticSeverity.Error,
        "render: a realistic picture of '{path}' needs a camera: --iso, or --view-dir top|bottom|front|back|left|right|x,y,z (orthographic), "
      + "or a Look.Camera in the file (the Look panel's \"Set Camera\" writes one).", ("path", path));

    public static Diagnostic RenderLookSetMalformed(string text) => Diagnostic.Create(
        "render.look-set.malformed", DiagnosticSeverity.Error,
        "render: --look-set takes Key=value, a key of the .c3d's Look as the file spells it (Exposure=1.5, FieldStyle=Lit, "
      + "Background=#ffffff); '{text}' is not one.", ("text", text));

    public static Diagnostic RenderLookSetUnknownKey(string key, string keys) => Diagnostic.Create(
        "render.look-set.unknown-key", DiagnosticSeverity.Error,
        "render: --look-set names '{key}', which is no key of a Look. It has: {keys}.", ("key", key), ("keys", keys));

    /// <summary>The value read as the file reads it and refused as the file's reader refuses it.</summary>
    public static Diagnostic RenderLookSetUnreadable(string entry, string why) => Diagnostic.Create(
        "render.look-set.unreadable", DiagnosticSeverity.Error,
        "render: --look-set {entry} is not a value the Look's reader takes: {why}", ("entry", entry), ("why", why));

    /// <summary>The value read, and refused by the same validation `check` runs on the file (C3dValidation's Look rules).</summary>
    public static Diagnostic RenderLookSetInvalid(string entry, string why) => Diagnostic.Create(
        "render.look-set.invalid", DiagnosticSeverity.Error,
        "render: --look-set {entry} is refused: {why}", ("entry", entry), ("why", why));

    public static Diagnostic RenderLookSupersampleMalformed(string text) => Diagnostic.Create(
        "render.look.supersample-malformed", DiagnosticSeverity.Error,
        "render: --supersample is 1, 2 or 4 (the picture is drawn that many times its size each way and brought down); '{text}' is none of them.",
        ("text", text));

    /// <summary>A ClipPlane plot is a section; the realistic picture is a view of the whole model.</summary>
    public static Diagnostic RenderLookClipPlanePlot(string name) => Diagnostic.Create(
        "render.look.clip-plane-plot", DiagnosticSeverity.Error,
        "render: field plot '{name}' is a ClipPlane plot, which is a section: draw it with --look plain. --look realistic draws a Surfaces or "
      + "Faces plot on the model.", ("name", name));

    /// <summary>A NOTE: the Look's .hdr could not be read, so the picture is lit with Studio — as the 3D view lights it, and says so.</summary>
    public static Diagnostic RenderLookEnvironmentFallback(string why) => Diagnostic.Create(
        "render.look.environment-fallback", DiagnosticSeverity.Warning, "render: {why}.", ("why", why));

    /// <summary>A NOTE: a Look shows the reference images, which a headless realistic picture does not draw.</summary>
    public static Diagnostic RenderLookImagesNotDrawn(int count) => Diagnostic.Create(
        "render.look.images-not-drawn", DiagnosticSeverity.Warning,
        "render: the Look shows reference images (ShowImages), and a realistic picture drawn headlessly does not draw them yet: "
      + "{count} image draw(s) left out.", ("count", count));

    /// <summary>brief-em3d-88 — an isometric outline shortens each axis differently, so no one bar measures it.</summary>
    public static Diagnostic RenderEm3dScaleBarIso() => Diagnostic.Create(
        "render.em3d.scale-bar-iso", DiagnosticSeverity.Error,
        "render: --scale-bar measures a section, and an isometric outline has no one scale: each axis is shortened differently. "
      + "Draw a section (--section) for a bar, or --axes alone on the outline.");

    public static Diagnostic RenderEm3dUnbuildable(string path, string reason) => Diagnostic.Create(
        "render.em3d.unbuildable", DiagnosticSeverity.Error,
        "render: the 3D problem of '{path}' could not be built, so there is nothing to draw: {reason}",
        ("path", path), ("reason", reason));

    /// <summary>brief-em3d-135 follow-up — a 3D view refused as a whole is drawn from what resolved: one of these per thing
    /// it left out, so the picture's gaps are said.</summary>
    public static Diagnostic RenderEm3dPartial(string path, string reason) => Diagnostic.Create(
        "render.em3d.partial", DiagnosticSeverity.Warning,
        "'{path}' does not build as a whole, so the picture is what resolved; left out: {reason}",
        ("path", path), ("reason", reason));

    /// <summary>A picture of a problem that fails its own validation is still drawn — it is often
    /// the fastest way to see why — and says so.</summary>
    public static Diagnostic RenderEm3dProblems(string path, int count) => Diagnostic.Create(
        "render.em3d.problems", DiagnosticSeverity.Info,
        "'{path}': the 3D problem drawn has {count} structural problem(s) a backend would refuse; "
      + "`circuitrf check` lists them.", ("path", path), ("count", count.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // ── render --field, a 3D view's field plot (brief-em3d-84) ────────────────

    /// <summary>R-em3d84-2 — a field plot is a record of a <c>.c3d</c>; nothing else has one.</summary>
    public static Diagnostic RenderFieldNotA3dView(string option, string path, string kind) => Diagnostic.Create(
        "render.field.not-3d-view", DiagnosticSeverity.Error,
        "render: {option} draws a field plot of a 3D view (.c3d), and '{path}' is {kind}.",
        ("option", option), ("path", path), ("kind", kind));

    /// <summary>§6 — a <c>.cem</c> has no plots: they live in the <c>.c3d</c> it solves.</summary>
    public static Diagnostic RenderFieldOnCem(string option, string path) => Diagnostic.Create(
        "render.field.on-cem", DiagnosticSeverity.Error,
        "render: {option} draws a field plot, and '{path}' is an EM setup, which holds none: a field plot is a record of the "
      + "3D view (.c3d) a setup solves. Render that .c3d with --field, or --list-fields to see its plots.",
        ("option", option), ("path", path));

    /// <summary>An unknown plot name, refused LISTING the plots, as --view lists views.</summary>
    public static Diagnostic RenderFieldUnknown(string name, string path, string plots) => Diagnostic.Create(
        "render.field.unknown", DiagnosticSeverity.Error,
        "render: '{path}' has no field plot named '{name}'. Its field plots: {plots}.",
        ("name", name), ("path", path), ("plots", plots));

    // ── brief-em3d-89: a Surfaces or Faces plot ──────────────────────────────────────────────

    /// <summary>The 3D view's camera is not saved with a plot: a picture of surfaces needs a stated direction.</summary>
    public static Diagnostic RenderFieldDirectionRequired(string name, string on) => Diagnostic.Create(
        "render.field.direction-required", DiagnosticSeverity.Error,
        "render: field plot '{name}' is drawn on {on}, and the 3D view's camera is not saved with it. Say which way to look: --iso, "
      + "--view-dir top|bottom|front|back|left|right, or --view-dir x,y,z (the direction from the model toward the viewer).",
        ("name", name), ("on", on));

    /// <summary>A Surfaces or Faces plot lies on no plane, so a section of it is a different picture.</summary>
    public static Diagnostic RenderFieldNotASection(string name, string on, string asked) => Diagnostic.Create(
        "render.field.not-a-section", DiagnosticSeverity.Error,
        "render: field plot '{name}' is drawn on {on}, not on a plane, and {asked} asks for a section. Look at it with --iso or "
      + "--view-dir, or draw a ClipPlane plot for a section.", ("name", name), ("on", on), ("asked", asked));

    public static Diagnostic RenderFieldViewDirMalformed(string text) => Diagnostic.Create(
        "render.field.view-dir-malformed", DiagnosticSeverity.Error,
        "render: --view-dir '{text}' is not a direction. Write top, bottom, front, back, left, right or isometric, or three numbers "
      + "x,y,z — the direction from the model toward the viewer, for example 1,-1,1.", ("text", text));

    /// <summary>Owner decision Q2 — PNG first: the hidden surfaces are removed by a depth buffer, which is pixels.</summary>
    public static Diagnostic RenderFieldSurfacePngOnly(string name, string on, string format) => Diagnostic.Create(
        "render.field.surface-png-only", DiagnosticSeverity.Error,
        "render: field plot '{name}' is drawn on {on}, and its hidden surfaces are removed by a depth buffer, which is a picture in "
      + "pixels: write a .png. A {format} page of a surface plot is not drawn yet.", ("name", name), ("on", on), ("format", format));

    /// <summary>A volume quantity on Surfaces is drawn on the region SELECTED in the 3D view's tree — selection is not saved.</summary>
    public static Diagnostic RenderFieldRegionRequired(string name, string quantity, string regions) => Diagnostic.Create(
        "render.field.region-required", DiagnosticSeverity.Error,
        "render: field plot '{name}' draws {quantity} on the boundary of the region selected in the 3D view's tree, and nothing "
      + "is selected headlessly. Name one with --region: {regions}.", ("name", name), ("quantity", quantity), ("regions", regions));

    public static Diagnostic RenderFieldRegionUnknown(string region, string regions) => Diagnostic.Create(
        "render.field.region-unknown", DiagnosticSeverity.Error,
        "render: --region '{region}' is not a dielectric, air or body of this 3D view. Its regions: {regions}.",
        ("region", region), ("regions", regions));

    /// <summary>An option that describes nothing of this plot's picture, named rather than ignored.</summary>
    public static Diagnostic RenderFieldOptionNotApplicable(string option, string name, string why) => Diagnostic.Create(
        "render.field.option-not-applicable", DiagnosticSeverity.Error,
        "render: {option} has nothing to apply to in field plot '{name}': {why}", ("option", option), ("name", name), ("why", why));

    /// <summary>A face a Faces plot names that the model no longer has: left out, as the 3D view leaves it out, and said.</summary>
    public static Diagnostic RenderFieldFacesMissing(string name, string faces) => Diagnostic.Create(
        "render.field.faces-missing", DiagnosticSeverity.Warning,
        "field plot '{name}' names {faces}, which this 3D view does not have; the picture leaves them out, as the 3D view does.",
        ("name", name), ("faces", faces));

    /// <summary>An oblique projection shortens each axis differently: no one bar measures it (the isometric outline's rule).</summary>
    public static Diagnostic RenderFieldScaleBarOblique(string view) => Diagnostic.Create(
        "render.field.scale-bar-oblique", DiagnosticSeverity.Error,
        "render: --scale-bar measures a picture with one scale, and a view {view} shortens each axis differently. Look along an "
      + "axis (--view-dir top, front, right …) for a bar, or use --axes alone.", ("view", view));

    /// <summary>A boundary quantity (J_s) lives on the conductors: a plane through the volume holds none of it.</summary>
    public static Diagnostic RenderFieldOnBoundary(string name, string quantity) => Diagnostic.Create(
        "render.field.boundary-quantity", DiagnosticSeverity.Error,
        "render: field plot '{name}' cuts {quantity} on a plane, and that quantity lives on the conductors' surfaces, not in the "
      + "volume a plane cuts. Draw it on surfaces in the 3D view.", ("name", name), ("quantity", quantity));

    /// <summary>R-em3d84-2 — a ClipPlane plot IS a section: another plane is a different picture, never a silent re-cut.</summary>
    public static Diagnostic RenderFieldViewDisagrees(string name, string plane, string asked) => Diagnostic.Create(
        "render.field.view-disagrees", DiagnosticSeverity.Error,
        "render: field plot '{name}' is cut at {plane}, and {asked} asks for a different picture. Leave the view out to draw "
      + "the plot's own section, or change the plot's plane in the .c3d.",
        ("name", name), ("plane", plane), ("asked", asked));

    /// <summary>R-em3d83-5's sentence, verbatim: never a fallback to the nearest solution, never an outline drawn instead.</summary>
    public static Diagnostic RenderFieldMissingData(string name, string why) => Diagnostic.Create(
        "render.field.missing-data", DiagnosticSeverity.Error,
        "render: field plot '{name}' has nothing to draw. {why}", ("name", name), ("why", why));

    public static Diagnostic RenderFieldUnreadable(string name, string why) => Diagnostic.Create(
        "render.field.unreadable", DiagnosticSeverity.Error,
        "render: the fields field plot '{name}' reads could not be read: {why}", ("name", name), ("why", why));

    /// <summary>Owner decision Q3 — a phase means something only for a quantity read at an instant.</summary>
    public static Diagnostic RenderFieldPhaseNotAnimated(string name, string quantity) => Diagnostic.Create(
        "render.field.phase-not-animated", DiagnosticSeverity.Error,
        "render: --phase picks an instant of the cycle, and field plot '{name}' shows {quantity}, which does not change over "
      + "one. A plot reading a quantity instantaneously (Re{E}) takes a phase.", ("name", name), ("quantity", quantity));

    /// <summary>brief-sar-6 R-sar6-8 — <c>--mip</c> names no axis.</summary>
    public static Diagnostic RenderFieldMipMalformed(string text) => Diagnostic.Create(
        "render.field.mip-malformed", DiagnosticSeverity.Error,
        "render: --mip takes the axis the projection runs along — x, y or z — got '{text}'.", ("text", text));

    /// <summary>brief-sar-6 R-sar6-5 — a maximum-intensity projection of anything but SAR.</summary>
    public static Diagnostic RenderFieldMipNotSar(string name, string quantity) => Diagnostic.Create(
        "render.field.mip-not-sar", DiagnosticSeverity.Error,
        "render: field plot '{name}' shows {quantity}, and a maximum-intensity projection is drawn for SAR only: the largest SAR "
      + "along a line is where tissue is hottest, which no other quantity's projection says. Name a SAR plot, or leave --mip off.",
        ("name", name), ("quantity", quantity));

    public static Diagnostic RenderFieldPhaseMalformed(string text) => Diagnostic.Create(
        "render.field.phase-malformed", DiagnosticSeverity.Error,
        "render: --phase expects an angle in degrees, got '{text}'.", ("text", text));

    /// <summary>A field option with no plot named to apply it to.</summary>
    public static Diagnostic RenderFieldOptionNeedsField(string option) => Diagnostic.Create(
        "render.field.needs-field", DiagnosticSeverity.Error,
        "render: {option} describes a field plot's picture, and no --field names one.", ("option", option));

    /// <summary>--list-fields draws nothing, so an option about a picture has nothing to apply to.</summary>
    public static Diagnostic RenderFieldListAlone(string option) => Diagnostic.Create(
        "render.field.list-alone", DiagnosticSeverity.Error,
        "render: --list-fields lists a 3D view's field plots and draws nothing, so {option} has nothing to apply to. "
      + "Run it alone, then render one with --field.", ("option", option));

    /// <summary>R-em3d84-2 — a stale run still draws (as in the 3D view), and says so.</summary>
    /// <param name="what">brief-em3d-87 — what moved on, with its verb: <c>the model has</c>, <c>'Board.clay' has</c>.</param>
    public static Diagnostic RenderFieldStale(string name, string what, string when) => Diagnostic.Create(
        "render.field.stale", DiagnosticSeverity.Info,
        "field plot '{name}': {what} changed since the run at {when}; the field is drawn on the geometry that run solved.",
        ("name", name), ("what", what), ("when", when));

    public static Diagnostic RenderMarginMalformed(string text) => Diagnostic.Create(
        "render.margin.malformed", DiagnosticSeverity.Error,
        "render: --margin expects a fraction of the extent per side, between 0 and 0.45, got '{text}'.",
        ("text", text));

    /// <summary>A raster multiplier asked of a format that has no pixels to multiply.</summary>
    public static Diagnostic RenderScaleOnVector(string option, string format) => Diagnostic.Create(
        "render.scale.vector", DiagnosticSeverity.Error,
        "render: {option} is a raster multiplier and {format} has no pixels to multiply. Use --size "
      + "to change a vector page.", ("option", option), ("format", format));

    /// <summary><c>--outline-text</c> on a format with no live text to outline: a PDF embeds its fonts
    /// and a PNG is pixels. Refused rather than ignored, so a caller never believes it outlined something.</summary>
    public static Diagnostic OutlineTextNotSvg(string verb, string format) => Diagnostic.Create(
        verb + ".outline-text.not-svg", DiagnosticSeverity.Error,
        "{verb}: --outline-text applies to svg only; {format} {why}.",
        ("verb", verb), ("format", format),
        ("why", format == "pdf" ? "already embeds its fonts" : "has no text to outline"));

    /// <summary>A text run whose family is not a face circuitRF embeds, so it was left as live text.</summary>
    public static Diagnostic OutlineTextUnresolved(string verb, string family) => Diagnostic.Create(
        verb + ".outline-text.unresolved", DiagnosticSeverity.Warning,
        "{verb}: --outline-text left text in '{family}' as text: it is not a face circuitRF embeds, so a viewer "
      + "without that font will substitute one.",
        ("verb", verb), ("family", family.Length == 0 ? "(no family)" : family));

    /// <summary>The drawing's data block is over the size limit, so the file says so instead of carrying part of it.</summary>
    public static Diagnostic RenderMetadataTooLarge(int limitMb) => Diagnostic.Create(
        "render.metadata.too-large", DiagnosticSeverity.Warning,
        "render: the drawing's metadata is over {limit} MB and was left out, so the drawing cannot be rebuilt from this "
      + "picture. A smaller --window or fewer --layers may fit.",
        ("limit", limitMb));

    public static Diagnostic RenderScaleAndDpi() => new(
        "render.scale.conflict", DiagnosticSeverity.Error,
        "render: --scale and --dpi are two spellings of one number (--dpi is relative to 96). Pass one.");

    public static Diagnostic RenderScaleMalformed(string option, string text) => Diagnostic.Create(
        "render.scale.malformed", DiagnosticSeverity.Error,
        "render: {option} expects a positive number, got '{text}'.", ("option", option), ("text", text));

    public static Diagnostic RenderLayersNotApplicable(string option, string kind) => Diagnostic.Create(
        "render.layers.not-applicable", DiagnosticSeverity.Error,
        "render: {option} selects drawing layers, which a {kind} does not have.",
        ("option", option), ("kind", kind));

    public static Diagnostic RenderLayersConflict() => new(
        "render.layers.conflict", DiagnosticSeverity.Error,
        "render: --layers and --hide-layers are the two directions of one choice. Pass one.");

    /// <summary>R-rnd2-7. Not a silent skip, and it names the verb that answers the question.</summary>
    public static Diagnostic RenderUnknownLayer(string name, string known) => Diagnostic.Create(
        "render.layers.unknown", DiagnosticSeverity.Error,
        "The resolved technology defines no layer called '{name}'. It defines: {known}. "
      + "`circuitrf explain --layers` lists them for a document.",
        ("name", name), ("known", known));

    public static Diagnostic RenderNoTechnologyForLayers() => new(
        "render.layers.no-technology", DiagnosticSeverity.Error,
        "No technology resolved for this layout, so there are no layer names to select by. "
      + "`circuitrf explain` reports the walk that found none.");

    // ── AUT-12: layer colour, and framing on a subset ────────────────────────

    /// <summary>R-aut12-1. The entry did not read as <c>name=colour</c> at all — a missing <c>=</c>,
    /// or nothing on one side of it.</summary>
    public static Diagnostic RenderLayerColorMalformed(string text) => Diagnostic.Create(
        "render.layer-colors.malformed", DiagnosticSeverity.Error,
        "render: --layer-colors takes name=colour entries, got '{text}'. "
      + "For example --layer-colors \"Top Copper=#e04030,Bottom Copper=#3060e0\".",
        ("text", text));

    /// <summary>R-aut12-1. The name was a layer; the value was not a colour. Refused rather than
    /// left at the layer's own colour, which is a picture that looks exactly like the override
    /// having worked on a layer that already happened to be near that shade.</summary>
    public static Diagnostic RenderLayerColorBadValue(string name, string value) => Diagnostic.Create(
        "render.layer-colors.bad-color", DiagnosticSeverity.Error,
        "render: '{value}' is not a colour for layer '{name}'. Write #rgb, #rrggbb, or #rrggbbaa — "
      + "the eight-digit form sets the layer's fill opacity, which is the alpha the renderer actually "
      + "paints through.",
        ("name", name), ("value", value));

    /// <summary>R-aut12-2. <c>--fit-layers</c> chooses what a FIT frames on, and this render was
    /// given its frame outright. Named rather than ignored: a flag that silently did nothing is the
    /// same failure as a plausible wrong picture.</summary>
    public static Diagnostic RenderFitLayersNotFitting(string mode) => Diagnostic.Create(
        "render.fit-layers.not-fitting", DiagnosticSeverity.Error,
        "render: --fit-layers chooses what a fit is framed on, and {mode} states the frame outright. "
      + "Pass one.", ("mode", mode));

    /// <summary>R-aut12-2. Framing on nothing is not a page — and an empty picture is
    /// indistinguishable from a viewport that missed.</summary>
    /// <summary>brief-icp-10 — <c>render --component-ports</c> / <c>--solver-geometry</c> cannot draw the setup's marks, and why.</summary>
    public static Diagnostic RenderComponentPorts(string why) => Diagnostic.Create(
        "render.component-ports", DiagnosticSeverity.Error, "render: {why}", ("why", why));

    public static Diagnostic RenderFitLayersEmpty(string names) => Diagnostic.Create(
        "render.fit-layers.empty", DiagnosticSeverity.Error,
        "render: nothing is drawn on {names}, so there is no box for --fit-layers to frame on. "
      + "`circuitrf explain --extents` reports which layers have geometry.", ("names", names));

    public static Diagnostic RenderDetailNotApplicable(string kind) => Diagnostic.Create(
        "render.detail.not-applicable", DiagnosticSeverity.Error,
        "render: --detail governs the layout renderer's level-of-detail tiers, which a {kind} does "
      + "not use.", ("kind", kind));

    public static Diagnostic RenderDetailMalformed(string text) => Diagnostic.Create(
        "render.detail.malformed", DiagnosticSeverity.Error,
        "render: --detail takes full, screen, or a pixel budget, got '{text}'.", ("text", text));

    /// <summary>R-rnd2-9. <c>ThemeResolver.Resolve</c> cannot fail — its last step is the built-in
    /// palette — so a name that resolves to NOTHING has to be detected before it, or a misspelling
    /// silently produces a differently-coloured picture reported as a success.</summary>
    public static Diagnostic RenderThemeUnresolved(string name, string lookedIn) => Diagnostic.Create(
        "render.theme.unresolved", DiagnosticSeverity.Error,
        "No theme called '{name}'. Looked in {lookedIn}.", ("name", name), ("lookedIn", lookedIn));

    public static Diagnostic RenderThemeFileUnreadable(string path, string why) => Diagnostic.Create(
        "render.theme.unreadable", DiagnosticSeverity.Error,
        "'{path}' is not a readable .ccolor: {why}", ("path", path), ("why", why));

    public static Diagnostic RenderUnknownVariant(string text) => Diagnostic.Create(
        "render.args.unknown-variant", DiagnosticSeverity.Error,
        "render: --variant takes light or dark, got '{text}'.", ("text", text));

    public static Diagnostic RenderUnknownBackground(string text) => Diagnostic.Create(
        "render.args.unknown-background", DiagnosticSeverity.Error,
        "render: --background takes opaque or transparent, got '{text}'.", ("text", text));

    public static Diagnostic RenderDocumentUnreadable(string path, string why) => Diagnostic.Create(
        "render.document.unreadable", DiagnosticSeverity.Error,
        "'{path}' could not be read: {why}", ("path", path), ("why", why));

    /// <summary>Nothing to frame. A refusal rather than an empty page: a caller that got a blank
    /// picture cannot tell "this document is empty" from "the viewport missed everything".</summary>
    public static Diagnostic RenderNothingToDraw(string path) => Diagnostic.Create(
        "render.document.empty", DiagnosticSeverity.Error,
        "'{path}' has nothing in it to draw.", ("path", path));

    public static Diagnostic RenderDrawing(string why) => Diagnostic.Create("render.drawing", DiagnosticSeverity.Error, "render --drawing: {why}", ("why", why));

    public static Diagnostic RenderHideNeedsFilled() => Diagnostic.Create("render.hide.needs-filled", DiagnosticSeverity.Error,
        "render: --hide, --focus and --heat belong to a --filled picture of a .c3d; use them with --filled.");
    public static Diagnostic RenderHeatUnreadable(string path, string why) => Diagnostic.Create("render.heat.unreadable", DiagnosticSeverity.Error,
        "render: --heat '{path}' cannot be drawn: {why}.", ("path", path), ("why", why));
    public static Diagnostic RenderHideUnknown(string name, string names) => Diagnostic.Create("render.hide.unknown", DiagnosticSeverity.Error,
        "render: --hide or --focus names nothing here: '{name}'. An object's name, or one of {names}.", ("name", name), ("names", names));

    public static Diagnostic ReportNeedsPdf() => Diagnostic.Create("cli.report.needs-pdf", DiagnosticSeverity.Error, "report writes a .pdf: name it with -o.");
    public static Diagnostic ReportDeckUnreadable(string path, string why) => Diagnostic.Create(
        "cli.report.deck-unreadable", DiagnosticSeverity.Error, "'{path}' could not be read as a deck: {why}", ("path", path), ("why", why));
    public static Diagnostic ReportPictureFailed(string command, string why) => Diagnostic.Create(
        "cli.report.picture-failed", DiagnosticSeverity.Error, "A slide's picture failed: {why} ({command})", ("why", why), ("command", command));

    public static Diagnostic RenderWriteFailed(string path, string why) => Diagnostic.Create(
        "render.output.write-failed", DiagnosticSeverity.Error,
        "Could not write '{path}': {why}", ("path", path), ("why", why));

    /// <summary>R-rnd2-1: a NOTE. An orphan document is a first-class input.</summary>
    public static Diagnostic RenderNoTechnology(string path) => Diagnostic.Create(
        "render.tech.unresolved", DiagnosticSeverity.Info,
        "No technology resolved for '{path}' — no workspace above it defines one, so it is drawn on "
      + "the fallback palette, exactly as the layout editor draws it.", ("path", path));

    public static Diagnostic RenderResolverNote(string path, string message) => Diagnostic.Create(
        "render.tech.note", DiagnosticSeverity.Info,
        "{path}: {message}", ("path", path), ("message", message));

    /// <summary>§7's 130. A cancelled run abandons its result rather than publishing a partial one —
    /// a half-written png that a caller reads as a finished one is the failure this prevents.</summary>
    public static Diagnostic RenderCancelled() => new(
        "render.cancelled", DiagnosticSeverity.Warning,
        "Cancelled. Nothing was written.");

    // ── netlist (brief-automation-11-missing-verbs.md R-aut11-1) ─────────────

    public static Diagnostic NetlistPathRequired() => new(
        "netlist.args.path-required", DiagnosticSeverity.Error,
        "netlist: a path is required. Give a .csch, a cell folder, or a workspace with --cell.");

    public static Diagnostic NetlistUnknownOption(string option) => Diagnostic.Create(
        "netlist.args.unknown-option", DiagnosticSeverity.Error,
        "netlist: unknown option '{option}'", ("option", option));

    public static Diagnostic NetlistMultiplePaths() => new(
        "netlist.args.multiple-paths", DiagnosticSeverity.Error,
        "netlist: one path at a time.");

    public static Diagnostic NetlistPathNotFound(string path) => Diagnostic.Create(
        "netlist.path.not-found", DiagnosticSeverity.Error,
        "No such file or directory: {path}", ("path", path));

    /// <summary>The extension picks the format everywhere else on this surface; here there is one
    /// format, so an extension that is not it is a caller who meant a different verb.</summary>
    public static Diagnostic NetlistOutputNotCnl(string path, string extension) => Diagnostic.Create(
        "netlist.output.not-cnl", DiagnosticSeverity.Error,
        "netlist: '{path}' has extension '{extension}', and this verb writes a .cnl, a .cir (a SPICE deck of the bench's "
      + "transient analysis) or a .sim (a VACASK deck). `circuitrf render` writes a picture.",
        ("path", path), ("extension", extension));

    /// <summary>brief TRN-6 R-trn6-11 — the deck could not be written: every refusal, all at once; nothing written.</summary>
    public static Diagnostic NetlistDeckRefused(string path, int count, string refusals) => Diagnostic.Create(
        "netlist.deck.untranslatable", DiagnosticSeverity.Error,
        "netlist: {count} element(s) of '{path}' have no exact translation into the SPICE dialect, so nothing was written:\n{refusals}",
        ("path", path), ("count", count), ("refusals", refusals));

    /// <summary>brief TRN-6 — which transient analysis the deck is for could not be decided.</summary>
    public static Diagnostic NetlistDeckNoAnalysis(string path, string why) => Diagnostic.Create(
        "netlist.deck.no-analysis", DiagnosticSeverity.Error,
        "netlist: '{path}': {why}", ("path", path), ("why", why));

    /// <summary>brief VCK-2 R-vck2-4 — <c>--dialect</c> named something that is not a dialect.</summary>
    public static Diagnostic NetlistDialectUnknown(string value) => Diagnostic.Create(
        "netlist.args.dialect", DiagnosticSeverity.Error,
        "netlist: --dialect is vacask or ngspice, not '{value}'.", ("value", value));

    /// <summary>brief VCK-2 R-vck2-4 — <c>--dialect</c> or <c>--analysis</c> with nothing to write a deck into.</summary>
    public static Diagnostic NetlistDialectNeedsOutput() => new(
        "netlist.args.dialect-output", DiagnosticSeverity.Error,
        "netlist: --dialect writes a deck, and a deck needs -o.");

    /// <summary>brief VCK-2 R-vck2-4 — the VACASK deck could not be written: every refusal, all at once; nothing written.</summary>
    public static Diagnostic NetlistVacaskRefused(string path, int count, string refusals) => Diagnostic.Create(
        "netlist.deck.vacask-untranslatable", DiagnosticSeverity.Error,
        "netlist: {count} element(s) of '{path}' have no exact translation into VACASK's dialect, so nothing was written:\n{refusals}",
        ("path", path), ("count", count), ("refusals", refusals));

    /// <summary>brief VCK-2 R-vck2-4 — no analysis of the bench is one a VACASK deck can hold.</summary>
    public static Diagnostic NetlistVacaskNoAnalysis(string path, string why) => Diagnostic.Create(
        "netlist.deck.vacask-no-analysis", DiagnosticSeverity.Error,
        "netlist: '{path}': no analysis a VACASK deck can hold ({why}).", ("path", path), ("why", why));

    /// <summary>brief VCK-2 — the bench could not be read or elaborated for the VACASK deck.</summary>
    public static Diagnostic NetlistVacaskFailed(string path, string why) => Diagnostic.Create(
        "netlist.deck.vacask-failed", DiagnosticSeverity.Error,
        "netlist: '{path}' could not be written as a VACASK deck: {why}", ("path", path), ("why", why));

    /// <summary>brief TRN-6 — the bench could not be read or elaborated for the deck.</summary>
    public static Diagnostic NetlistDeckFailed(string path, string why) => Diagnostic.Create(
        "netlist.deck.failed", DiagnosticSeverity.Error,
        "netlist: '{path}' could not be written as a SPICE deck: {why}", ("path", path), ("why", why));

    /// <summary>brief TRN-6 R-trn6-11 — under Solver=ngspice, an element the deck writer would refuse.</summary>
    public static Diagnostic CheckTranUntranslatable(string path, string analysis, string refusal) => Diagnostic.Create(
        "check.tran.untranslatable", DiagnosticSeverity.Error,
        "{path}: transient '{analysis}' runs on ngspice, and the SPICE dialect has no exact translation of {refusal}",
        ("path", path), ("analysis", analysis), ("refusal", refusal));

    /// <summary>brief VCK-4 R-vck4-3/5 — an AC analysis a run would refuse: no source states an AcMag, or the external solver's deck
    /// cannot say the bench or its sweep exactly.</summary>
    public static Diagnostic CheckAcRefused(string path, string analysis, string refusal) => Diagnostic.Create(
        "check.ac.refused", DiagnosticSeverity.Error,
        "{path}: AC '{analysis}' would be refused: {refusal}", ("path", path), ("analysis", analysis), ("refusal", refusal));

    /// <summary>brief VCK-3 R-vck3-1 — a Solver value the analysis type cannot use.</summary>
    public static Diagnostic CheckSolverInvalid(string path, string analysis, string refusal) => Diagnostic.Create(
        "check.solver.invalid", DiagnosticSeverity.Error,
        "{path}: {refusal}", ("path", path), ("analysis", analysis), ("refusal", refusal));

    /// <summary>brief VCK-3 R-vck3-6 — an analysis that runs on VACASK, and the VACASK a run would use.</summary>
    public static Diagnostic CheckVacaskFound(string path, string analyses, string version, string program) => Diagnostic.Create(
        "check.vacask.found", DiagnosticSeverity.Info,
        "{path}: '{analyses}' runs on VACASK {version} ({program}).",
        ("path", path), ("analyses", analyses), ("version", version), ("program", program));

    /// <summary>brief VCK-3 R-vck3-6 — an analysis that runs on VACASK, with none found: a run is refused, never run natively.</summary>
    public static Diagnostic CheckVacaskNotFound(string path, string analyses, string installVerb) => Diagnostic.Create(
        "check.vacask.not-found", DiagnosticSeverity.Warning,
        "{path}: '{analyses}' runs on VACASK, and none was found on this machine; a run is refused and never falls back to the native solver. Install it: {installVerb}",
        ("path", path), ("analyses", analyses), ("installVerb", installVerb));

    /// <summary>brief VCK-2 R-vck2-4 — under Solver=vacask, an element the deck writer would refuse.</summary>
    public static Diagnostic CheckVacaskUntranslatable(string path, string analysis, string refusal) => Diagnostic.Create(
        "check.vacask.untranslatable", DiagnosticSeverity.Error,
        "{path}: '{analysis}' runs on VACASK, and VACASK's dialect has no exact translation of {refusal}",
        ("path", path), ("analysis", analysis), ("refusal", refusal));

    /// <summary>brief VCK-7 R-vck7-8 — how an external solver's deck will write an S-parameter block.</summary>
    public static Diagnostic CheckTouchstone(string path, string analysis, string outlook) => Diagnostic.Create(
        "check.touchstone", DiagnosticSeverity.Info,
        "{path}: '{analysis}': {outlook}.", ("path", path), ("analysis", analysis), ("outlook", outlook));

    /// <summary>What ngspice is known to misread in a Touchstone file it is given: the run goes ahead, and this is its warning.</summary>
    public static Diagnostic CheckTouchstoneMisread(string path, string analysis, string bug) => Diagnostic.Create(
        "check.touchstone.misread", DiagnosticSeverity.Warning,
        "{path}: '{analysis}': the result will be wrong: {bug}", ("path", path), ("analysis", analysis), ("bug", bug));

    /// <summary>Under Solver=ngspice, an element of a DC or S-parameter analysis its deck cannot say: the run's own refusal, said first.</summary>
    public static Diagnostic CheckNgspiceUntranslatable(string path, string analysis, string refusal) => Diagnostic.Create(
        "check.ngspice.untranslatable", DiagnosticSeverity.Error,
        "{path}: '{analysis}' cannot run on ngspice: {refusal}", ("path", path), ("analysis", analysis), ("refusal", refusal));

    /// <summary>A placed SPICE part circuitRF cannot translate, under an analysis ngspice does not solve.</summary>
    public static Diagnostic CheckNgspiceOnlyPart(string path, string analysis, string sentence) => Diagnostic.Create(
        "check.spice.ngspice-only", DiagnosticSeverity.Error,
        "{path}: '{analysis}': {sentence}", ("path", path), ("analysis", analysis), ("sentence", sentence));

    /// <summary>brief TRN-6 R-trn6-9 — under Solver=ngspice with SpiceLines=rlgc, how far a fitted line drifts.</summary>
    public static Diagnostic CheckTranLineFit(string path, string analysis, string sentence) => Diagnostic.Create(
        "check.tran.line-fit", DiagnosticSeverity.Info,
        "{path}: transient '{analysis}': {sentence}.", ("path", path), ("analysis", analysis), ("sentence", sentence));

    public static Diagnostic NetlistNotASchematic(string path, string kind) => Diagnostic.Create(
        "netlist.path.not-a-schematic", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and netlist extracts a schematic — a .csch, a cell folder, or a "
      + "workspace with --cell.",
        ("path", path), ("kind", kind));

    /// <summary>Re-emitting a `.cnl` through the reader and the writer would hand back a file that
    /// is not the one given — comments gone, directives reordered — and call it an extraction.</summary>
    public static Diagnostic NetlistAlreadyANetlist(string path) => Diagnostic.Create(
        "netlist.path.already-a-netlist", DiagnosticSeverity.Error,
        "'{path}' is already a netlist. Run it directly, `circuitrf read` it, or draw it as a "
      + "schematic with --to-schematic.", ("path", path));

    // ── netlist --flatten: every top-level Match as its L and C elements ──────

    public static Diagnostic NetlistFlattenNoMatch(string path) => Diagnostic.Create(
        "netlist.flatten.no-match", DiagnosticSeverity.Error,
        "netlist --flatten: '{path}' places no Match, so there is nothing to flatten.", ("path", path));

    public static Diagnostic NetlistFlattenNested(string instance) => Diagnostic.Create(
        "netlist.flatten.nested", DiagnosticSeverity.Warning,
        "netlist --flatten: Match '{instance}' is inside a cell definition and was left as it is.",
        ("instance", instance));

    // ── netlist --to-schematic (brief-agent-authoring-overview.md AA-6) ──────

    public static Diagnostic NetlistToSchematicNotANetlist(string path, string kind) => Diagnostic.Create(
        "netlist.to-schematic.not-a-netlist", DiagnosticSeverity.Error,
        "--to-schematic draws a NETLIST, and '{path}' is {kind}. Give a .cnl, a SPICE or VACASK deck, or a 'define … end' netlist.",
        ("path", path), ("kind", kind));

    public static Diagnostic NetlistToSchematicOutputNotCsch(string path, string extension) => Diagnostic.Create(
        "netlist.to-schematic.output-not-csch", DiagnosticSeverity.Error,
        "netlist --to-schematic: '{path}' has extension '{extension}', and a drawing is a .csch.",
        ("path", path), ("extension", extension));

    /// <summary>One per conflicting flag: the board tables and <c>--cell</c> both name a document this
    /// mode does not read.</summary>
    public static Diagnostic NetlistToSchematicConflictingFlag(string flag) => Diagnostic.Create(
        "netlist.to-schematic.conflicting-flag", DiagnosticSeverity.Error,
        "netlist --to-schematic: {flag} does not apply — the input is one netlist and the output one .csch.",
        ("flag", flag));

    public static Diagnostic NetlistToSchematicUnreadable(string path, string why) => Diagnostic.Create(
        "netlist.to-schematic.unreadable", DiagnosticSeverity.Error,
        "'{path}' did not read as a netlist: {why}", ("path", path), ("why", why));

    /// <summary>The drawing's OWN sentence. A drawing that leaves out one instance is a different
    /// circuit, so nothing is written when any instance cannot be drawn.</summary>
    public static Diagnostic NetlistToSchematicRefused(string path, string why) => Diagnostic.Create(
        "netlist.to-schematic.refused", DiagnosticSeverity.Error,
        "'{path}': {why} Nothing was written.", ("path", path), ("why", why));

    public static Diagnostic NetlistToSchematicNote(string note) => Diagnostic.Create(
        "netlist.to-schematic.note", DiagnosticSeverity.Warning, "{note}", ("note", note));

    public static Diagnostic NetlistCellRequired(string path) => Diagnostic.Create(
        "netlist.workspace.cell-required", DiagnosticSeverity.Error,
        "'{path}' is a workspace. Say which cell with --cell <name> — a workspace has no one "
      + "netlist.", ("path", path));

    public static Diagnostic NetlistNoSuchCell(string workspace, string cell, string known) => Diagnostic.Create(
        "netlist.workspace.no-such-cell", DiagnosticSeverity.Error,
        "'{workspace}' has no cell called '{cell}'. It holds: {known}",
        ("workspace", workspace), ("cell", cell), ("known", known));

    public static Diagnostic NetlistAmbiguousCell(string cell, string paths) => Diagnostic.Create(
        "netlist.workspace.ambiguous-cell", DiagnosticSeverity.Error,
        "More than one cell is called '{cell}': {paths}. Give the cell folder's path instead.",
        ("cell", cell), ("paths", paths));

    public static Diagnostic NetlistNoSchematicView(string path) => Diagnostic.Create(
        "netlist.cell.no-schematic", DiagnosticSeverity.Error,
        "'{path}' has no schematic view, and a netlist comes out of a schematic.", ("path", path));

    /// <summary>Primacy is <c>CellFolder.ResolvePrimary</c>'s answer and no other.</summary>
    public static Diagnostic NetlistNoPrimary(string path, string state) => Diagnostic.Create(
        "netlist.cell.no-primary", DiagnosticSeverity.Error,
        "'{path}': the schematic sub-folder does not resolve to one file ({state}). Name the file "
      + "directly, or record a primary in its .ccell.",
        ("path", path), ("state", state));

    public static Diagnostic NetlistExtractionFailed(string path, string why) => Diagnostic.Create(
        "netlist.extract.failed", DiagnosticSeverity.Error,
        "'{path}' could not be extracted: {why}", ("path", path), ("why", why));

    public static Diagnostic NetlistWriteFailed(string path, string why) => Diagnostic.Create(
        "netlist.output.write-failed", DiagnosticSeverity.Error,
        "Could not write '{path}': {why}", ("path", path), ("why", why));

    // ── netlist, the BOARD half (brief-authored-board-3-companion-writers.md R-ab3-2) ─────────

    /// <summary>R-ab3-2b. Two of the three tables are `.csv` and the extension cannot say which, so
    /// "which table" is the one question a dialog would ask and a flag has to answer. Naming all
    /// three is the whole point of the refusal — and more than one in a run is ordinary, because one
    /// invocation is one projection and three files that cannot disagree.</summary>
    public static Diagnostic NetlistBoardWhichTable(string path, string? output) => Diagnostic.Create(
        "netlist.board.which-table", DiagnosticSeverity.Error,
        "'{path}' is a board, and a board projects THREE tables: a netlist, a placement and a bill "
      + "of materials. Two of them are .csv, so {said} cannot say which you want. Name them: "
      + "--ipc out.ipc --placement out.csv --bom out.csv. More than one in a run is encouraged — "
      + "they come from one projection and cannot disagree.",
        ("path", path),
        ("said", output is { Length: > 0 } ? $"'-o {output}'" : "the command line"));

    public static Diagnostic NetlistBoardFlagsOnNonBoard(string path, string kind) => Diagnostic.Create(
        "netlist.board.not-a-board", DiagnosticSeverity.Error,
        "--ipc / --placement / --bom project a BOARD, and '{path}' is {kind}. Give the .clay, or "
      + "the cell folder holding it.",
        ("path", path), ("kind", kind));

    public static Diagnostic NetlistNoLayoutView(string path) => Diagnostic.Create(
        "netlist.cell.no-layout", DiagnosticSeverity.Error,
        "'{path}' has no layout view, and a board netlist comes out of artwork.", ("path", path));

    public static Diagnostic NetlistBoardUnreadable(string path, string why) => Diagnostic.Create(
        "netlist.board.unreadable", DiagnosticSeverity.Error,
        "'{path}' did not read: {why}", ("path", path), ("why", why));

    /// <summary>R-ab3-2e. The projection's OWN sentence, unchanged — collapsing it into "the board
    /// was not projected" throws away the only part a caller can act on. Nothing was written.</summary>
    public static Diagnostic NetlistBoardRefused(string path, string why) => Diagnostic.Create(
        "netlist.board.refused", DiagnosticSeverity.Error,
        "'{path}': {why} Nothing was written.", ("path", path), ("why", why));

    public static Diagnostic NetlistBoardNote(string note) => Diagnostic.Create(
        "netlist.board.note", DiagnosticSeverity.Warning, "{note}", ("note", note));

    /// <summary>R-ab3-3c, headless. A thin table is written and SAID to be thin — it does not
    /// refuse, because a placement file with no nets in it is a perfectly useful placement file.</summary>
    public static Diagnostic NetlistBoardThin(string note) => Diagnostic.Create(
        "netlist.board.thin", DiagnosticSeverity.Warning, "{note}", ("note", note));

    /// <summary>
    /// R-aut11-1's refusal BY KIND. A run verb takes a netlist or a schematic; anything else used to
    /// be handed to <c>CnlReader</c>, which parsed a JSON layout as netlist text and reported its
    /// first key as a missing cell name — a message that sent a caller looking for a library.
    /// </summary>
    public static Diagnostic RunWrongDocumentKind(string verb, string path, string kind) => Diagnostic.Create(
        "cli.input.wrong-kind", DiagnosticSeverity.Error,
        "{verb}: '{path}' is {kind}. {verb} takes a .cnl netlist or a .csch schematic — extract one "
      + "with `circuitrf netlist`.",
        ("verb", verb), ("path", path), ("kind", kind));

    // ── plot (brief-automation-11-missing-verbs.md R-aut11-2) ────────────────

    public static Diagnostic PlotResultRequired() => new(
        "plot.args.result-required", DiagnosticSeverity.Error,
        "plot: a result file is required — a .npy or a Touchstone .sNp.");

    public static Diagnostic PlotOutputRequired() => new(
        "plot.args.output-required", DiagnosticSeverity.Error,
        "plot: -o is required. Its extension picks the format: .svg, .pdf or .png.");

    /// <summary>R-rnd4-4's rule at the one place this verb could break it: a plot with no trace is a
    /// valid picture that exports cleanly and looks exactly like a measurement that came back
    /// empty.</summary>
    public static Diagnostic PlotTraceRequired() => new(
        "plot.args.trace-required", DiagnosticSeverity.Error,
        "plot: at least one --trace is required. A spec is comma-separated key=value — "
      + "cube=S,i=2,j=1,y=db20.");

    public static Diagnostic PlotUnknownOption(string option) => Diagnostic.Create(
        "plot.args.unknown-option", DiagnosticSeverity.Error,
        "plot: unknown option '{option}'", ("option", option));

    public static Diagnostic PlotMultipleResults() => new(
        "plot.args.multiple-results", DiagnosticSeverity.Error,
        "plot: one result file at a time. Bind a second one by writing a .cdd and calling render.");

    public static Diagnostic PlotResultNotFound(string path) => Diagnostic.Create(
        "plot.result.not-found", DiagnosticSeverity.Error,
        "No such file: {path}", ("path", path));

    public static Diagnostic PlotResultUnreadable(string path, string why) => Diagnostic.Create(
        "plot.result.unreadable", DiagnosticSeverity.Error,
        "'{path}' could not be read as a result: {why}", ("path", path), ("why", why));

    public static Diagnostic PlotUnknownOutputFormat(string path, string extension) => Diagnostic.Create(
        "plot.output.unknown-format", DiagnosticSeverity.Error,
        "plot: '{path}' has extension '{extension}', which this verb does not write — it writes "
      + ".svg, .pdf and .png. Say --format to override the extension.",
        ("path", path), ("extension", extension));

    public static Diagnostic PlotUnknownFormatName(string name) => Diagnostic.Create(
        "plot.output.unknown-format-name", DiagnosticSeverity.Error,
        "plot: --format '{name}' is not one of svg, pdf, png.", ("name", name));

    public static Diagnostic PlotUnknownType(string name) => Diagnostic.Create(
        "plot.type.unknown", DiagnosticSeverity.Error,
        "plot: --type '{name}' is not one of rect, smith, polar, table, surface.", ("name", name));

    public static Diagnostic PlotUnknownFreqUnit(string name) => Diagnostic.Create(
        "plot.frequnit.unknown", DiagnosticSeverity.Error,
        "plot: --freq-unit '{name}' is not one of Hz, kHz, MHz, GHz.", ("name", name));

    // ── ANT-7 §2/§3 — the dB radial mode and the pattern spellings ──────────────────────────────

    public static Diagnostic PlotUnknownRadial(string name) => Diagnostic.Create(
        "plot.radial.unknown", DiagnosticSeverity.Error,
        "plot: --radial '{name}' is not one of linear, db.", ("name", name));

    public static Diagnostic PlotRadialNeedsPolar(string type) => Diagnostic.Create(
        "plot.radial.needs-polar", DiagnosticSeverity.Error,
        "plot: --radial db is a property of a POLAR plot's radius, and --type is '{type}'. "
      + "A pattern CUT is drawn with --type polar --radial db; the 3D surface is --type surface, "
      + "whose radius is already dB above a floor and has no mode to set; a rectangular cut needs "
      + "neither.",
        ("type", type));

    public static Diagnostic PlotWholePlaneNeedsPattern(string type) => Diagnostic.Create(
        "plot.whole-plane.needs-pattern", DiagnosticSeverity.Error,
        "plot: --whole-plane draws both halves of a pattern CUT as one curve, which needs "
      + "--type polar --radial db; --type is '{type}'. On a linear polar plot the negative half of "
      + "an angle is not a place on the disc, and on a rectangular plot the whole plane is an "
      + "x-range rather than a second slice.",
        ("type", type));

    public static Diagnostic PlotAngleLabelsNeedPolar(string type) => Diagnostic.Create(
        "plot.angle-labels.needs-polar", DiagnosticSeverity.Error,
        "plot: --angle-labels prints the bearing around the rim of a POLAR disc, and --type is "
      + "'{type}'. It applies to either radial mode — a locus has a bearing too — but only to a "
      + "polar plot; a Smith chart carries its own angle scale already, and the 3D surface states "
      + "its orientation with the drawn axes in the scene.",
        ("type", type));

    // ── ANT-10 §2/§3 — the 3D pattern surface ───────────────────────────────────────────────────

    public static Diagnostic PlotUnknownView(string name) => Diagnostic.Create(
        "plot.view.unknown", DiagnosticSeverity.Error,
        "plot: --view '{name}' is not one of iso, broadside, phi0, phi90.", ("name", name));

    public static Diagnostic PlotViewNeedsSurface(string type) => Diagnostic.Create(
        "plot.view.needs-surface", DiagnosticSeverity.Error,
        "plot: {name} frames the 3D pattern surface and --type is '{type}'. A surface is drawn with "
      + "--type surface; a principal-plane CUT is --type polar --radial db, which is the view that "
      + "tells an engineer more about an antenna.",
        ("type", type), ("name", "--view/--rotate/--zoom"));

    public static Diagnostic PlotRotateMalformed(string value) => Diagnostic.Create(
        "plot.rotate.malformed", DiagnosticSeverity.Error,
        "plot: --rotate '{value}' is not 'azimuth,elevation' in degrees, as in --rotate 35,25.",
        ("value", value));

    public static Diagnostic PlotUnknownColorMap(string name, string all) => Diagnostic.Create(
        "plot.colormap.unknown", DiagnosticSeverity.Error,
        "plot: --color-map '{name}' is not one of {all}.", ("name", name), ("all", all));

    public static Diagnostic PlotZoomMalformed(string value) => Diagnostic.Create(
        "plot.zoom.malformed", DiagnosticSeverity.Error,
        "plot: --zoom '{value}' is not a positive number.", ("value", value));

    public static Diagnostic PlotDbOptionWithoutRadial(string options) => Diagnostic.Create(
        "plot.radial.db-option-without-radial", DiagnosticSeverity.Error,
        "plot: {options} set the dB pattern scale and this plot has none, so they would do nothing. "
      + "Add --radial db (a polar cut), or use --type surface (whose radius is dB already), or drop "
      + "them.", ("options", options));

    public static Diagnostic PlotDbFloorMalformed(string value) => Diagnostic.Create(
        "plot.radial.floor-malformed", DiagnosticSeverity.Error,
        "plot: --db-floor '{value}' is not a negative number of decibels. It is measured RELATIVE "
      + "TO THE OUTER RING, so -40 puts the centre 40 dB below it; a positive value would put the "
      + "centre above the rim.", ("value", value));

    public static Diagnostic PlotDbRingMalformed(string value) => Diagnostic.Create(
        "plot.radial.ring-malformed", DiagnosticSeverity.Error,
        "plot: --db-ring '{value}' is not a positive ring spacing in decibels (10 is the default).",
        ("value", value));

    public static Diagnostic PlotTitleSizeMalformed(string value) => Diagnostic.Create(
        "plot.title-size.malformed", DiagnosticSeverity.Error,
        "plot: --title-size '{value}' is not a percentage from 30 to 200 (100 is the ordinary size).", ("value", value));

    public static Diagnostic PlotBadTextScale(string value) => Diagnostic.Create(
        "plot.text-scale.malformed", DiagnosticSeverity.Error,
        "plot: --text-scale '{value}' is not a number from 0.5 to 3 (1 is the ordinary size).", ("value", value));

    public static Diagnostic PlotLegendMalformed(string value) => Diagnostic.Create(
        "plot.legend.malformed", DiagnosticSeverity.Error,
        "plot: --legend '{value}' is not one of 'off', 'inside' or 'below'. 'inside' draws it in the "
      + "plot box's top-right corner; 'below' in a band under the plot.", ("value", value));

    public static Diagnostic PlotDbRefMalformed(string value) => Diagnostic.Create(
        "plot.radial.ref-malformed", DiagnosticSeverity.Error,
        "plot: --db-ref '{value}' is neither 'peak' nor a number. 'peak' normalises the outer ring "
      + "to the data's own maximum; a number puts it at that absolute level.", ("value", value));

    public static Diagnostic PlotCutNeedsPatternAxes(string trace, string cube, string axes) => Diagnostic.Create(
        "plot.trace.cut-needs-pattern-axes", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', cut= is a PATTERN cut and needs a cube with both a 'theta' and "
      + "a 'phi' axis. Cube '{cube}' has: {axes}. Write the slice instead — cube={cube}[...].",
        ("trace", trace), ("cube", cube), ("axes", axes));

    public static Diagnostic PlotCutMalformed(string trace, string value) => Diagnostic.Create(
        "plot.trace.cut-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', cut='{value}' is neither a phi in degrees nor 'all'.",
        ("trace", trace), ("value", value));

    public static Diagnostic PlotTraceFreqMalformed(string trace, string value) => Diagnostic.Create(
        "plot.trace.freq-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', freq='{value}' is not a frequency (2.45G and 2.45e9 both work).",
        ("trace", trace), ("value", value));

    public static Diagnostic PlotTraceAxisValueMalformed(string trace, string axis, string value) => Diagnostic.Create(
        "plot.trace.axis-value-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', {axis}='{value}' is neither a value of that axis (3n and 3e-9 both work) nor 'all'.",
        ("trace", trace), ("axis", axis), ("value", value));

    public static Diagnostic PlotUnknownVariant(string name) => Diagnostic.Create(
        "plot.variant.unknown", DiagnosticSeverity.Error,
        "plot: --variant '{name}' is not light or dark.", ("name", name));

    public static Diagnostic PlotUnknownBackground(string name) => Diagnostic.Create(
        "plot.background.unknown", DiagnosticSeverity.Error,
        "plot: --background '{name}' is not opaque or transparent.", ("name", name));

    public static Diagnostic PlotSizeMalformed(string text) => Diagnostic.Create(
        "plot.size.malformed", DiagnosticSeverity.Error,
        "plot: --size '{text}' is not WxH within 8..20000.", ("text", text));

    public static Diagnostic PlotScaleMalformed(string option, string text) => Diagnostic.Create(
        "plot.scale.malformed", DiagnosticSeverity.Error,
        "plot: {option} '{text}' is not a positive number in range.", ("option", option), ("text", text));

    public static Diagnostic PlotScaleAndDpi() => new(
        "plot.scale.and-dpi", DiagnosticSeverity.Error,
        "plot: --scale and --dpi are two spellings of one multiplier. Give one.");

    public static Diagnostic PlotScaleOnVector(string option, string format) => Diagnostic.Create(
        "plot.scale.on-vector", DiagnosticSeverity.Error,
        "plot: {option} multiplies raster pixels and {format} is a vector format.",
        ("option", option), ("format", format));

    public static Diagnostic PlotRangeMalformed(string option, string text) => Diagnostic.Create(
        "plot.range.malformed", DiagnosticSeverity.Error,
        "plot: {option} '{text}' is not lo:hi with hi greater than lo.",
        ("option", option), ("text", text));

    /// <summary>A Smith or Polar chart's window is the complex plane framed on the unit circle;
    /// there is no X and no Y for a range to be a range of. Refused rather than dropped, for
    /// <c>render</c>'s reason.</summary>
    public static Diagnostic PlotWindowOnComplex(string type) => Diagnostic.Create(
        "plot.window.on-complex", DiagnosticSeverity.Error,
        "plot: --x/--y/--y2 do not apply to a {type} chart, which has no x and no y axis — a "
      + "smith or polar chart's window is the complex plane, and a surface's framing is its camera "
      + "(--view/--rotate/--zoom). Use --type rect, or leave them out.", ("type", type));

    public static Diagnostic PlotWriteFailed(string path, string why) => Diagnostic.Create(
        "plot.output.write-failed", DiagnosticSeverity.Error,
        "Could not write '{path}': {why}", ("path", path), ("why", why));

    // ── plot: one trace ──────────────────────────────────────────────────────

    public static Diagnostic PlotTraceFieldMalformed(string trace, string field) => Diagnostic.Create(
        "plot.trace.field-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', '{field}' is not key=value.", ("trace", trace), ("field", field));

    public static Diagnostic PlotTraceUnknownKey(string trace, string key) => Diagnostic.Create(
        "plot.trace.unknown-key", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', '{key}' is not one of cube, i, j, y, axis, probe, with, set, "
      + "metric, z0, side, gi, ref, style, stat, bins, percent, over, param, fit.",
        ("trace", trace), ("key", key));

    // brief-yield-8 R-ya8-6 — the statistical pictures, rewritten exactly as the trace card's menu does.

    public static Diagnostic PlotTraceStyleUnknown(string trace, string value) => Diagnostic.Create(
        "plot.trace.style-unknown", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', style='{value}' is not line, bars or step.", ("trace", trace), ("value", value));

    public static Diagnostic PlotTraceLineUnknown(string trace, string field, string value, string takes) => Diagnostic.Create(
        "plot.trace.line-unknown", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', {field}='{value}' is not {takes}.", ("trace", trace), ("field", field), ("value", value), ("takes", takes));

    public static Diagnostic PlotTraceStatUnknown(string trace, string value) => Diagnostic.Create(
        "plot.trace.stat-unknown", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', stat='{value}' is not histogram, cdf, quantile or yieldsens.",
        ("trace", trace), ("value", value));

    /// <summary>A trial-view option (brief-yield-9 R-ya9-7) whose value is not one it takes.</summary>
    public static Diagnostic PlotTraceTrialOptionMalformed(string trace, string key, string value, string takes) => Diagnostic.Create(
        "plot.trace.trial-option-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', {key}='{value}' is not what it takes: {takes}.",
        ("trace", trace), ("key", key), ("value", value), ("takes", takes));

    public static Diagnostic PlotTraceStatOptionMalformed(string trace, string key, string value) => Diagnostic.Create(
        "plot.trace.stat-option-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', {key}='{value}' is not what it takes: bins= a whole number of at least 1, "
      + "percent=0|1, fit=normal.",
        ("trace", trace), ("key", key), ("value", value));

    /// <summary>A statistics option with no <c>stat=</c> to apply to — a flag that did nothing would leave a picture
    /// the caller cannot tell from the one asked for.</summary>
    public static Diagnostic PlotTraceStatOptionWithoutStat(string trace, string key) => Diagnostic.Create(
        "plot.trace.stat-option-without-stat", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', {key}= applies to a statistic; add stat=histogram, cdf, quantile or yieldsens.",
        ("trace", trace), ("key", key));

    public static Diagnostic PlotTraceStatRefused(string trace, string reason) => Diagnostic.Create(
        "plot.trace.stat-refused", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}': {reason}", ("trace", trace), ("reason", reason));

    public static Diagnostic PlotSpecLinesNoGoals(string result) => Diagnostic.Create(
        "plot.spec-lines.no-goals", DiagnosticSeverity.Error,
        "plot: --spec-lines draws the limits of the goals a result records, and '{result}' records none. "
      + "A Monte Carlo or yield run's .yield.npy records the goals it scored.",
        ("result", result));

    public static Diagnostic PlotTraceRefMalformed(string trace, string value) => Diagnostic.Create(
        "plot.trace.ref-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', ref='{value}' is not a number. It is the conducted power in "
      + "dBm that a dBm LEVEL — an antenna's TrpDbm or PeakEirpDbm — is read against, and it "
      + "replaces the reference the run itself published. The correction is an exact dB shift, so "
      + "it needs no re-run.",
        ("trace", trace), ("value", value));

    public static Diagnostic PlotTraceCubeRequired(string trace) => Diagnostic.Create(
        "plot.trace.cube-required", DiagnosticSeverity.Error,
        "plot: --trace '{trace}' names no cube. Add cube=<name>; `circuitrf read` lists what the "
      + "result holds.", ("trace", trace));

    public static Diagnostic PlotTracePortMalformed(string trace, string key, string value) => Diagnostic.Create(
        "plot.trace.port-malformed", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', {key}='{value}' is not a port number from 1.",
        ("trace", trace), ("key", key), ("value", value));

    /// <summary>A bare <c>y=db</c>. On a trace card <c>db</c> is 10·log10, a POWER ratio, while the
    /// measurement function <c>dB()</c> is 20·log10 — so <c>y=db</c> on an S-parameter drew every curve
    /// at half its true depth, a plausible picture with nothing to say it was wrong. The CLI refuses
    /// the ambiguous word and names the two it could have meant; an existing .cdd's <c>db</c> keeps
    /// its meaning, because that document already says which one it is drawn as.</summary>
    public static Diagnostic PlotTraceDbAmbiguous(string trace) => Diagnostic.Create(
        "plot.trace.db-ambiguous", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', y=db is ambiguous. Use y=db20 (20·log10) for S-parameters, " +
        "voltages and currents, or y=db10 (10·log10) for powers.",
        ("trace", trace));

    public static Diagnostic PlotTraceAxisUnknown(string trace, string value) => Diagnostic.Create(
        "plot.trace.axis-unknown", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', axis='{value}' is not left (y), right (y2), y3 or y4.",
        ("trace", trace), ("value", value));

    public static Diagnostic PlotTraceXAxisUnknown(string trace, string value) => Diagnostic.Create(
        "plot.trace.xaxis-unknown", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', xaxis='{value}' is not x or x2.",
        ("trace", trace), ("value", value));

    public static Diagnostic PlotAxisMalformed(string text, string why) => Diagnostic.Create(
        "plot.axis.malformed", DiagnosticSeverity.Error,
        "plot: --axis '{text}': {why}.", ("text", text), ("why", why));

    public static Diagnostic PlotAxisUnused(string text, string axis) => Diagnostic.Create(
        "plot.axis.unused", DiagnosticSeverity.Error,
        "plot: --axis '{text}': no trace is on {axis}, so it is not drawn. Put one there with --trace …,"
      + "axis=y2|y3|y4 or xaxis=x2.", ("text", text), ("axis", axis));

    public static Diagnostic PlotAxisNeedsRect(string option, string type) => Diagnostic.Create(
        "plot.axis.needs-rect", DiagnosticSeverity.Error,
        "plot: {option} sets an axis a {type} plot does not have. Use --type rect, or leave it out.",
        ("option", option), ("type", type));

    /// <summary>Two ways of saying which entry, given at once. Refused rather than ordered, because
    /// the one that would have lost is silently the caller's own slice.</summary>
    public static Diagnostic PlotTracePortsWithSlice(string trace) => Diagnostic.Create(
        "plot.trace.ports-with-slice", DiagnosticSeverity.Error,
        "plot: --trace '{trace}' gives both a bracketed slice and i=/j=. Give one — i and j are the "
      + "convenience over writing the slice.", ("trace", trace));

    // ── WSProbe traces (WSP-4 R-wsp4-12) ─────────────────────────────────────

    public static Diagnostic PlotWspMetricUnknown(string trace, string metric, string known)
        => Diagnostic.Create(
            "plot.trace.wsp-metric-unknown", DiagnosticSeverity.Error,
            "plot: in --trace '{trace}', metric='{metric}' is not a WSProbe quantity. They are: {known}",
            ("trace", trace), ("metric", metric), ("known", known));

    /// <summary>A probe field on a cube that is not a wsp matrix. Refused rather than dropped: the
    /// picture would be of the cube named, which is not what was asked for.</summary>
    public static Diagnostic PlotWspNotAWspCube(string trace, string cube) => Diagnostic.Create(
        "plot.trace.wsp-not-a-wsp-cube", DiagnosticSeverity.Error,
        "plot: --trace '{trace}' asks for a WSProbe quantity of '{cube}', which is not a wsp matrix "
      + "({{…, freq, row, col}}, square). A run with a WSProbe in it writes one as `<analysis>.wsp`.",
        ("trace", trace), ("cube", cube));

    /// <summary>Only a metric names a probe quantity; a probe without one would draw the raw
    /// matrix entry and look like an answer.</summary>
    public static Diagnostic PlotWspMetricRequired(string trace) => Diagnostic.Create(
        "plot.trace.wsp-metric-required", DiagnosticSeverity.Error,
        "plot: --trace '{trace}' names a probe but no metric. Add metric=<name> — for example "
      + "metric=invY0, metric=SM_Y0 or metric=LGM.", ("trace", trace));

    /// <summary>The library's own sentence, forwarded — it names the run's probes.</summary>
    public static Diagnostic PlotWspUnresolved(string trace, string why) => Diagnostic.Create(
        "plot.trace.wsp-unresolved", DiagnosticSeverity.Error,
        "plot: --trace '{trace}' does not resolve: {why}", ("trace", trace), ("why", why));

    public static Diagnostic PlotWspSideUnknown(string trace, string value) => Diagnostic.Create(
        "plot.trace.wsp-side-unknown", DiagnosticSeverity.Error,
        "plot: in --trace '{trace}', side='{value}' is not G or L.",
        ("trace", trace), ("value", value));

    public static Diagnostic PlotNoSuchCube(string cube, string known) => Diagnostic.Create(
        "plot.trace.no-such-cube", DiagnosticSeverity.Error,
        "No cube '{cube}' in the result. It holds: {known}", ("cube", cube), ("known", known));

    public static Diagnostic PlotNoPortAxis(string cube, string axis, string axes) => Diagnostic.Create(
        "plot.trace.no-port-axis", DiagnosticSeverity.Error,
        "Cube '{cube}' has no '{axis}' axis, so {axis}= means nothing on it. Its axes are: {axes}. "
      + "Write the slice instead — cube={cube}[...].",
        ("cube", cube), ("axis", axis), ("axes", axes));

    /// <summary>The parser's OWN sentence, forwarded rather than re-worded — it is the same one the
    /// trace card shows for the same text.</summary>
    public static Diagnostic PlotTraceUnresolved(string trace, string spec, string why) => Diagnostic.Create(
        "plot.trace.unresolved", DiagnosticSeverity.Error,
        "plot: --trace '{trace}' resolved to the spec '{spec}', which does not read: {why}",
        ("trace", trace), ("spec", spec), ("why", why));

    public static Diagnostic PlotCubeIsScalar(string cube) => Diagnostic.Create(
        "plot.trace.cube-is-scalar", DiagnosticSeverity.Error,
        "Cube '{cube}' is one number, and a curve needs a swept axis. A scalar belongs on a table.",
        ("cube", cube));

    // ── find (brief-automation-11-missing-verbs.md R-aut11-3) ────────────────

    public static Diagnostic FindRootRequired() => new(
        "find.args.root-required", DiagnosticSeverity.Error,
        "find: a root directory is required.");

    public static Diagnostic FindUnknownOption(string option) => Diagnostic.Create(
        "find.args.unknown-option", DiagnosticSeverity.Error,
        "find: unknown option '{option}'", ("option", option));

    public static Diagnostic FindMultipleRoots() => new(
        "find.args.multiple-roots", DiagnosticSeverity.Error,
        "find: one root at a time.");

    public static Diagnostic FindRootNotFound(string path) => Diagnostic.Create(
        "find.root.not-found", DiagnosticSeverity.Error,
        "No such directory: {path}", ("path", path));

    // ── find --parts (brief vendorlib-1 R-vl1-5b) ────────────────────────────

    public static Diagnostic FindPartsNotAWorkspace(string path) => Diagnostic.Create(
        "find.parts.not-a-workspace", DiagnosticSeverity.Error,
        "find --parts searches a workspace's vendor libraries, and '{path}' is not in a workspace.",
        ("path", path));

    public static Diagnostic FindPartsNoLibrary(string wanted, string known) => Diagnostic.Create(
        "find.parts.no-library", DiagnosticSeverity.Error,
        "This workspace references no vendor library named '{wanted}'. It references: {known}.",
        ("wanted", wanted), ("known", known));

    /// <summary>A referenced library that could not be searched — named, never silently skipped.</summary>
    public static Diagnostic FindPartsLibraryUnavailable(string reason) => Diagnostic.Create(
        "find.parts.library-unavailable", DiagnosticSeverity.Warning, "{reason}", ("reason", reason));

    public static Diagnostic FindPartsLimited(int shown, int matched) => Diagnostic.Create(
        "find.parts.limited", DiagnosticSeverity.Info,
        "Showing {shown} of {matched} matching parts. Narrow the query, or raise --limit.",
        ("shown", shown.ToString(CultureInfo.InvariantCulture)), ("matched", matched.ToString(CultureInfo.InvariantCulture)));

    public static Diagnostic FindLimitMalformed(string text) => Diagnostic.Create(
        "find.parts.limit-malformed", DiagnosticSeverity.Error,
        "find: --limit '{text}' is not a positive whole number.", ("text", text));

    public static Diagnostic FindDepthMalformed(string text, int max) => Diagnostic.Create(
        "find.depth.malformed", DiagnosticSeverity.Error,
        "find: --depth '{text}' is not a whole number from 0 to {max}.",
        ("text", text), ("max", max.ToString()));

    /// <summary>A listing that quietly stopped short is read as "it is not here". Said out loud.</summary>
    public static Diagnostic FindTruncated(int depth) => Diagnostic.Create(
        "find.walk.truncated", DiagnosticSeverity.Warning,
        "The walk stopped at --depth {depth} with directories still below it. Raise --depth to see "
      + "further.", ("depth", depth.ToString()));

    public static Diagnostic FindNothingHere(string path, int depth) => Diagnostic.Create(
        "find.nothing", DiagnosticSeverity.Info,
        "No workspace under '{path}' within {depth} level(s). A workspace is a directory holding "
      + "a .cws; `circuitrf create` makes one.", ("path", path), ("depth", depth.ToString()));

    /// <summary>A cell folder that belongs to no workspace is a real state, and an empty answer
    /// would read as "there is nothing here". It is reported rather than invented into a workspace:
    /// a workspace decides the default technology, and attributing a cell to one it is not in is
    /// worse than not listing it.</summary>
    public static Diagnostic FindRootIsACell(string path) => Diagnostic.Create(
        "find.root.is-a-cell", DiagnosticSeverity.Info,
        "'{path}' is a cell folder and no workspace is above it. `circuitrf check` and "
      + "`circuitrf explain --cells` answer what is in one.", ("path", path));

    public static Diagnostic FindCellUnreadable(string path, string why) => Diagnostic.Create(
        "find.cell.unreadable", DiagnosticSeverity.Info,
        "'{path}': its analyses could not be read ({why}), so none are listed for it. "
      + "`circuitrf check` says why.", ("path", path), ("why", why));

    // ── `rail` (brief-railrf-10-cli-verb.md) ─────────────────────────────────
    //
    // Every one of these is a REFUSAL the window answers with a control rather than a sentence
    // (R-rail7-4), and a terminal has no control to turn red — so each of them NAMES THE FLAG that
    // supplies what is missing. R-rail10-3's table is the list, and the two entries that are
    // deliberately absent are the load with no current and the plating thickness nobody stated:
    // those are not refusals in the window either, and inventing one here would make the headless
    // answer stricter than the one a user gets, which is the same defect as making it laxer.

    public static Diagnostic RailPathRequired() => new(
        "rail.args.path-required", DiagnosticSeverity.Error,
        "rail: a path is required — a .crail, or a .clay / .csch / cell folder with one beside it.");

    public static Diagnostic RailPathNotFound(string path) => Diagnostic.Create(
        "rail.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    /// <summary>R-rail10-2: refused BY KIND, naming what was handed over. A `.cnl` is refused as a
    /// netlist rather than as an unreadable file, because the caller very likely meant a run verb.</summary>
    public static Diagnostic RailNotARailDocument(string path, string kind) => Diagnostic.Create(
        "rail.path.not-a-rail", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and rail runs a railRF document. Give it the .crail, or the .clay, "
      + ".csch or cell folder that has one beside it.", ("path", path), ("kind", kind));

    /// <summary>
    /// R-rail10-2's interesting case: there is a board and no rail declaration.
    /// </summary>
    /// <remarks>
    /// <b>The verb does not author one.</b> `new`'s own rule, stated for the document that would have
    /// to be invented here: once a document exists, the way to change it is to WRITE it, because the
    /// format is the contract. So this names the four things a `.crail` would have to say and stops.
    /// </remarks>
    public static Diagnostic RailNoDocumentBeside(string path, string kind) => Diagnostic.Create(
        "rail.document.none-beside", DiagnosticSeverity.Error,
        "'{path}' is {kind} and there is no .crail beside it, so there is a board and no rail "
      + "declaration. Write one — it states the rail (--rail), the reference return's layer "
      + "(--reference), the sources (--source) and the loads (--load). rail runs a document; it "
      + "does not author one.", ("path", path), ("kind", kind));

    public static Diagnostic RailDocumentUnreadable(string path, string why) => Diagnostic.Create(
        "rail.document.unreadable", DiagnosticSeverity.Error,
        "'{path}' did not read: {why}", ("path", path), ("why", why));

    public static Diagnostic RailDocumentRefused(string path, string why) => Diagnostic.Create(
        "rail.document.refused", DiagnosticSeverity.Error,
        "'{path}' is not well formed once the overrides are applied: {why}",
        ("path", path), ("why", why));

    public static Diagnostic RailNoSuchRail(string rail, string known) => Diagnostic.Create(
        "rail.rail.unknown", DiagnosticSeverity.Error,
        "--rail '{rail}' names no rail of this document. It holds: {known}. Omit --rail to run them "
      + "all, in dependency order.", ("rail", rail), ("known", known));

    public static Diagnostic RailNoRails(string document) => Diagnostic.Create(
        "rail.rail.none", DiagnosticSeverity.Error,
        "'{document}' declares no rails, so there is nothing for an override to land on. A rail is "
      + "a power net with a reference layer, its sources and its loads.", ("document", document));

    /// <summary>R-rail10-3, row 1 — and railRF never infers one (Q-8).</summary>
    public static Diagnostic RailNoReferenceLayer(string rail) => Diagnostic.Create(
        "rail.reference.unstated", DiagnosticSeverity.Error,
        "Rail '{rail}' states no reference layer, so there is nothing to return current through. "
      + "Name the reference return's drawing layer with --reference; railRF never infers one "
      + "(railrf.md §2.2, Q-8).", ("rail", rail));

    public static Diagnostic RailUnknownLayer(string name, string known) => Diagnostic.Create(
        "rail.reference.unknown-layer", DiagnosticSeverity.Error,
        "--reference '{name}' is not a layer of the resolved technology. It defines: {known}. "
      + "`circuitrf explain --layers` lists what the artwork draws on.",
        ("name", name), ("known", known));

    public static Diagnostic RailUnknownExtent(string text) => Diagnostic.Create(
        "rail.extent.unknown", DiagnosticSeverity.Error,
        "--extent '{text}' is not one of as-imported, filled or infinite. as-imported is the only "
      + "one that is not optimistic.", ("text", text));

    public static Diagnostic RailOrderRefused(string why) => Diagnostic.Create(
        "rail.order.refused", DiagnosticSeverity.Error,
        "{why}", ("why", why));

    /// <summary>The run service's own sentence, kept whole — `em`'s rule (§8.4).</summary>
    public static Diagnostic RailRefused(string why) => Diagnostic.Create(
        "rail.run.refused", DiagnosticSeverity.Error,
        "{why}", ("why", why));

    public static Diagnostic RailRunNote(string note) => Diagnostic.Create(
        "rail.run.note", DiagnosticSeverity.Info, "{note}", ("note", note));

    public static Diagnostic RailFinding(string rail, string finding) => Diagnostic.Create(
        "rail.run.finding", DiagnosticSeverity.Warning,
        "[{rail}] {finding}", ("rail", rail), ("finding", finding));

    public static Diagnostic RailCancelled() => new(
        "rail.run.cancelled", DiagnosticSeverity.Error,
        "The run was cancelled. Nothing was written — a partial table of a half-solved board is "
      + "worse than no file.");

    // ── the artwork and the stackup ──────────────────────────────────────────

    public static Diagnostic RailNoArtwork(string path) => Diagnostic.Create(
        "rail.artwork.unstated", DiagnosticSeverity.Error,
        "'{path}' names no artwork, so there is no copper to solve. A .crail refers to a CELL in "
      + "the workspace rather than carrying a copy of the geometry; point rail at the .clay or the "
      + "cell folder instead, or state the reference in the document.", ("path", path));

    public static Diagnostic RailArtworkNotFound(string path, string reference, string resolved)
        => Diagnostic.Create(
            "rail.artwork.not-found", DiagnosticSeverity.Error,
            "'{path}' names artwork '{reference}', which resolves to '{resolved}' and is not there. "
          + "The reference is relative to the document, so an archived workspace still resolves.",
            ("path", path), ("reference", reference), ("resolved", resolved));

    public static Diagnostic RailArtworkUnreadable(string path, string why) => Diagnostic.Create(
        "rail.artwork.unreadable", DiagnosticSeverity.Error,
        "The artwork '{path}' did not read: {why}", ("path", path), ("why", why));

    /// <summary>
    /// A run with no technology is refused, where <c>render</c>'s orphan `.clay` is only a NOTE.
    /// </summary>
    /// <remarks>
    /// The difference is what each verb does with the answer. <c>render</c> falls back to the palette
    /// and draws a picture that is honestly a picture of geometry; railRF prices copper against a
    /// stackup — thicknesses and conductivities — so the same fallback would produce numbers with no
    /// physics behind them, and they would look exactly like numbers with physics behind them.
    /// </remarks>
    public static Diagnostic RailNoTechnology(string path) => Diagnostic.Create(
        "rail.technology.unresolved", DiagnosticSeverity.Error,
        "No technology resolved for '{path}', so there are no copper thicknesses and no "
      + "conductivities to price the drop against. Name one on the .crail, on the layout, or as the "
      + "workspace default.", ("path", path));

    public static Diagnostic RailTechnologyWarning(string why) => Diagnostic.Create(
        "rail.technology.warning", DiagnosticSeverity.Warning, "{why}", ("why", why));

    public static Diagnostic RailPartLibraryUnreadable(string path, string why) => Diagnostic.Create(
        "rail.parts.unreadable", DiagnosticSeverity.Warning,
        "The part library '{path}' did not read: {why}. The report says the coverage is unknown "
      + "rather than reporting it as zero.", ("path", path), ("why", why));

    /// <summary>
    /// The board netlist a <c>.crail</c> names and that did not read.
    /// </summary>
    /// <remarks>
    /// <b>A warning with teeth, because the failure it reports is otherwise invisible.</b> With no
    /// pads, every source and load anchored by refdes resolves to nothing and every part's mounting
    /// loop falls back to whatever was typed — which is exactly what a board that never had a
    /// netlist does, so nothing on the report distinguishes the two.
    /// </remarks>
    public static Diagnostic RailBoardNetlistUnreadable(string path, string why) => Diagnostic.Create(
        "rail.netlist.unreadable", DiagnosticSeverity.Warning,
        "The board netlist '{path}' did not read: {why}. Every port anchored by refdes is "
      + "unresolved and no mounting loop was computed from geometry; typed values are unaffected.",
        ("path", path), ("why", why));

    // ── the overrides ────────────────────────────────────────────────────────

    /// <summary>
    /// <c>--set</c> on a document that declares no variables.
    /// </summary>
    /// <remarks>
    /// <b>A refusal rather than a silent no-op</b>, which is §3.3's own finding applied to a flag the
    /// brief's option table lists: a `.crail` holds stated quantities in base SI and no expression
    /// scope, so there is nothing for an override to replace — and a run that accepted the flag and
    /// answered a different question than the one asked is exactly what that section records the cost
    /// of.
    /// </remarks>
    public static Diagnostic RailSetNotApplicable(string name) => Diagnostic.Create(
        "rail.set.not-applicable", DiagnosticSeverity.Error,
        "--set {name}=… : a .crail declares no variables — every quantity in it is stated in base "
      + "SI and nothing is an expression. The flags that state these quantities are --source, "
      + "--load, --target-drop, --target-z, --reference and --extent.", ("name", name));

    /// <summary>
    /// The frequency-domain flags this verb reads and this PHASE cannot answer with.
    /// </summary>
    /// <remarks>
    /// <b>A note rather than a refusal, and never silence.</b> <c>--target-z</c>, <c>--mask</c> and
    /// <c>--aggressor</c> state a Z(f) target, a per-port ceiling and an excitation set; every one of
    /// them is read, validated against the document and written onto the rail, and every one of them
    /// is then invisible in a DC answer. That is <c>cli.md</c> §3.3's accepted-and-dropped defect —
    /// <i>the run answered a different question than the one asked</i> — and it is the same defect
    /// <see cref="RailSetNotApplicable"/> refuses one flag along. It is a note here rather than a
    /// refusal because a caller running one `.crail` headlessly wants the DC answer out of a document
    /// that legitimately states both halves; what they may not have is the flag going by in silence.
    /// </remarks>
    public static Diagnostic RailFrequencyFlagsNotInThisPhase(string flags) => Diagnostic.Create(
        "rail.frequency-flags.not-in-this-phase", DiagnosticSeverity.Warning,
        "{flags} state the FREQUENCY answer — Z(f) against a target, and what excites it — and this "
      + "verb answers the DC question. They were read and validated and are not in this result. The "
      + "rail's own window is where Z(f) is run today.", ("flags", flags));

    /// <summary>Round 11 — <c>--target-transient</c> that cannot be used, with the reason.</summary>
    public static Diagnostic RailTargetTransientMalformed(string text, string why) => Diagnostic.Create(
        "rail.target-transient.malformed", DiagnosticSeverity.Error,
        "--target-transient '{text}': {why}. It takes dV=<volts> or ripple=<percent>%, and optionally "
      + "dI=<amps> (else the loads' current) and tr=<seconds> (else the rail's own band) — "
      + "ripple=5%,dI=35mA,tr=10ns, for instance.", ("text", text), ("why", why));

    /// <summary>Round 11 — the transient target <c>--target-transient</c> derived, arithmetic included.</summary>
    public static Diagnostic RailTargetDerived(string rail, string description) => Diagnostic.Create(
        "rail.target.derived", DiagnosticSeverity.Info,
        "Rail '{rail}' target: {description}.", ("rail", rail), ("description", description));

    public static Diagnostic RailValueMalformed(string option, string text, string example)
        => Diagnostic.Create(
            "rail.value.malformed", DiagnosticSeverity.Error,
            "{option} '{text}' is not a number with a unit — {example}, for instance. A bare number "
          + "is taken as base SI.", ("option", option), ("text", text), ("example", example));

    public static Diagnostic RailRowsMalformed(string text) => Diagnostic.Create(
        "rail.args.rows-malformed", DiagnosticSeverity.Error,
        "rail: --rows '{text}' is not a whole number. --all prints every row.", ("text", text));

    public static Diagnostic RailUnknownOutputFormat(string path, string extension) => Diagnostic.Create(
        "rail.output.unknown-format", DiagnosticSeverity.Error,
        "rail: '{path}' has extension '{extension}', which this verb does not write — it writes "
      + ".csv, .npy, .mat, .txt, .svg and .pdf.", ("path", path), ("extension", extension));

    public static Diagnostic RailWriteFailed(string path, string why) => Diagnostic.Create(
        "rail.output.write-failed", DiagnosticSeverity.Error,
        "rail: '{path}' was not written: {why}", ("path", path), ("why", why));

    /// <summary>Z(f) is the FREQUENCY answer and this is the DC phase. Refused rather than written
    /// empty: a `.sNp` of a rail is the file a caller would go on to plot, and one holding the DC
    /// point repeated would look like a measurement.</summary>
    public static Diagnostic RailTouchstoneNotYet(string path) => Diagnostic.Create(
        "rail.output.touchstone-not-yet", DiagnosticSeverity.Error,
        "rail: '{path}' asks for Z(f) at the observation ports, which is the frequency answer and "
      + "arrives with the impedance phase. This phase answers DC — write .csv, .npy or .svg. "
      + "--accurate changes which reading of the geometry the DC answer comes from, not which "
      + "question is asked.", ("path", path));

    public static Diagnostic RailAnchorMalformed(string option, string text) => Diagnostic.Create(
        "rail.anchor.malformed", DiagnosticSeverity.Error,
        "{option} '{text}' is not an anchor. Give REFDES, REFDES.PIN, or @x,y in DBU where there is "
      + "no placement file to name a pad.", ("option", option), ("text", text));

    public static Diagnostic RailSourceMalformed(string spec) => Diagnostic.Create(
        "rail.source.malformed", DiagnosticSeverity.Error,
        "--source '{spec}' is not REFDES.PIN=<model>. A model is a voltage and optionally a series "
      + "R and L (3.7V,50mOhm,10nH), or a Touchstone file that measures the output impedance.",
        ("spec", spec));

    public static Diagnostic RailSourceFieldMalformed(string field, string spec) => Diagnostic.Create(
        "rail.source.field-malformed", DiagnosticSeverity.Error,
        "--source '{spec}': '{field}' is not a number with a unit.", ("field", field), ("spec", spec));

    /// <summary>An untagged bare number could be any of three quantities, and choosing one silently
    /// is how a series inductance becomes an open-circuit voltage.</summary>
    public static Diagnostic RailSourceFieldUntagged(string field, string spec) => Diagnostic.Create(
        "rail.source.field-untagged", DiagnosticSeverity.Error,
        "--source '{spec}': '{field}' states no unit, so it could be the open-circuit voltage, the "
      + "series resistance or the series inductance. Give the unit (3.7V, 50mOhm, 10nH) or the key "
      + "(v=, r=, l=).", ("field", field), ("spec", spec));

    public static Diagnostic RailSourceFieldUnknown(string key, string spec) => Diagnostic.Create(
        "rail.source.field-unknown", DiagnosticSeverity.Error,
        "--source '{spec}': '{key}=' is not a source field. They are v (open-circuit volts), "
      + "r (series ohms), l (series henries) and file (a Touchstone).", ("key", key), ("spec", spec));

    public static Diagnostic RailMaskNotFound(string path) => Diagnostic.Create(
        "rail.mask.not-found", DiagnosticSeverity.Error,
        "--mask '{path}' is not there.", ("path", path));

    public static Diagnostic RailMaskUnreadable(string path, string why) => Diagnostic.Create(
        "rail.mask.unreadable", DiagnosticSeverity.Error,
        "--mask '{path}' did not read: {why}. A row is a frequency and a limit, each with its unit; "
      + "# starts a comment.", ("path", path), ("why", why));

    public static Diagnostic RailMaskTooShort(string path, int points) => Diagnostic.Create(
        "rail.mask.too-short", DiagnosticSeverity.Error,
        "--mask '{path}' holds {points} point(s). A piecewise mask needs at least two so it spans a "
      + "band.", ("path", path), ("points", points.ToString()));

    /// <summary>A mask that landed on no port reads on the report exactly like a mask that was
    /// honoured, which is why it is a refusal rather than a note.</summary>
    public static Diagnostic RailMaskNoPort(string path, string port, string known) => Diagnostic.Create(
        "rail.mask.no-port", DiagnosticSeverity.Error,
        "--mask '{path}' names port '{port}', which is not an observation port of the selected "
      + "rail(s). They are: {known}. A mask is per observation port (railrf.md §2.2).",
        ("path", path), ("port", port), ("known", known));

    public static Diagnostic RailAggressorMalformed(string spec) => Diagnostic.Create(
        "rail.aggressor.malformed", DiagnosticSeverity.Error,
        "--aggressor '{spec}' is not NAME=<frequency>[xN] — 'converter=2.2MHz x5', for instance. "
      + "N is how many harmonics to draw and check, and 1 is the fundamental alone.", ("spec", spec));

    // ── line (the Line Calculator) ───────────────────────────────────────────

    /// <summary>An argument that cannot be read, or that asks for what the line does not have.</summary>
    public static Diagnostic LineArgument(string why) => Diagnostic.Create(
        "line.args.refused", DiagnosticSeverity.Error, "line: {why}", ("why", why));

    /// <summary>The calculator's own sentence: dimensions that make no line, or an impedance it cannot reach.</summary>
    public static Diagnostic LineRefused(string why) => Diagnostic.Create(
        "line.refused", DiagnosticSeverity.Error, "line: {why}", ("why", why));

    public static Diagnostic LineWarning(string text) => Diagnostic.Create(
        "line.warning", DiagnosticSeverity.Warning, "{text}", ("text", text));

    public static Diagnostic LineWriteFailed(string why) => Diagnostic.Create(
        "line.write.failed", DiagnosticSeverity.Error, "line: the file could not be written. {why}", ("why", why));

    public static Diagnostic LineCancelled() => new("line.cancelled", DiagnosticSeverity.Error, "line: cancelled; nothing was written.");

    // ── smith (brief-smith-10-cli-verb.md R-smith10-4) ───────────────────────
    //
    //  THE SHORT LIST IS THE POINT. Every refusal about the DOCUMENT — a generator table that does
    //  not span the design frequency, an element whose file does not resolve, a band that goes
    //  nowhere, a Q that is not a finite positive number — is SmithDesign.Refusal's or
    //  SmithCascade's, and is surfaced verbatim by the two wrappers below. What is minted here is
    //  argument handling and nothing else, which is the whole of what R-smith10-1 leaves this verb.

    public static Diagnostic SmithPathRequired() => new(
        "smith.args.path-required", DiagnosticSeverity.Error,
        "smith: a path is required — a .csmith, which is what the Smith Chart tool writes.");

    public static Diagnostic SmithPathNotFound(string path) => Diagnostic.Create(
        "smith.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    /// <summary>Refused BY KIND, naming what was handed over — `rail`'s rule and `check`'s
    /// inference, so a `.csch` is refused as a schematic rather than as an unreadable file.</summary>
    // ── chain (the RF Chain Budget, headless) ─────────────────────────────────

    public static Diagnostic ChainNotAChain(string path, string kind) => Diagnostic.Create(
        "chain.path.not-a-chain", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and chain budgets an RF chain document. Give it the .cchain.",
        ("path", path), ("kind", kind));

    public static Diagnostic ChainUnknownOption(string option) => Diagnostic.Create(
        "chain.option.unknown", DiagnosticSeverity.Error,
        "chain does not take '{option}'. It takes a .cchain, -o, --to-schematic [dir], --name and --replace.",
        ("option", option));

    public static Diagnostic ChainUnreadable(string path, string why) => Diagnostic.Create(
        "chain.document.unreadable", DiagnosticSeverity.Error,
        "'{path}' did not read: {why}", ("path", path), ("why", why));

    /// <summary><see cref="CircuitRF.Design.Chain.ChainDesign.Refusals"/>' own sentence, carried through unchanged.</summary>
    public static Diagnostic ChainRefused(string path, string why) => Diagnostic.Create(
        "chain.document.refused", DiagnosticSeverity.Error,
        "'{path}' cannot be budgeted: {why}", ("path", path), ("why", why));

    /// <summary>What the budget or the drawing has to say that is not a refusal: a blank NF, a drawn net joined by label.</summary>
    public static Diagnostic ChainNote(string note) => Diagnostic.Create(
        "chain.note", DiagnosticSeverity.Info, "{note}", ("note", note));

    /// <summary>A bench Transfer leaves out because no run can hold it, and why: the cap of the analysis it needs.</summary>
    public static Diagnostic ChainBenchLeftOut(string path, string why) => Diagnostic.Create(
        "chain.bench.left-out", DiagnosticSeverity.Warning, "'{path}': {why}", ("path", path), ("why", why));

    /// <summary>Why the transfer wrote nothing: a cell already there, a bench the drawing refused.</summary>
    public static Diagnostic ChainTransferRefused(string why) => Diagnostic.Create(
        "chain.transfer.refused", DiagnosticSeverity.Error, "Transfer to schematic: {why}", ("why", why));

    // ── filter (filter synthesis, headless) ─────────────────────────────────────

    public static Diagnostic FilterUnknownOption(string option) => Diagnostic.Create(
        "filter.args.unknown-option", DiagnosticSeverity.Error,
        "filter does not take '{option}'. It takes --response, --band, --order, --f1, --f2, --ripple, --stop, --z0, --zeros, "
      + "--tech, --signal, --ground, --realiser, --points, -o, --to-schematic, --em and --extract.",
        ("option", option));

    public static Diagnostic FilterBadValue(string option, string value, string wants) => Diagnostic.Create(
        "filter.args.bad-value", DiagnosticSeverity.Error,
        "{option} takes {wants}; '{value}' is not one.", ("option", option), ("value", value), ("wants", wants));

    /// <summary>What the specification lacks, or why it cannot be a filter: an edge missing, an order below one.</summary>
    public static Diagnostic FilterSpecRefused(string why) => Diagnostic.Create(
        "filter.spec.refused", DiagnosticSeverity.Error, "The specification is refused: {why}", ("why", why));

    public static Diagnostic FilterTechNotFound(string tech, string ids) => Diagnostic.Create(
        "filter.tech.not-found", DiagnosticSeverity.Error,
        "'{tech}' is no technology: not a .ctech, nor a folder in a workspace, nor a shipped id ({ids}).",
        ("tech", tech), ("ids", ids));

    /// <summary>The technology has no microstrip between the layers asked for; a realiser then gets no substrate.</summary>
    public static Diagnostic FilterNoSubstrate(string why) => Diagnostic.Create(
        "filter.tech.no-substrate", DiagnosticSeverity.Warning,
        "No substrate: {why}. A realiser that needs one refuses.", ("why", why));

    /// <summary>One realiser of the list, and whether it can build the specification.</summary>
    public static Diagnostic FilterRealiserListed(string name, bool supports, string why) => Diagnostic.Create(
        "filter.realiser.listed", DiagnosticSeverity.Info,
        supports ? "{name}: can build it." : "{name}: {why}", ("name", name), ("supports", supports), ("why", why));

    public static Diagnostic FilterRealiserUnknown(string name, string names) => Diagnostic.Create(
        "filter.realiser.unknown", DiagnosticSeverity.Error,
        "No realiser is named '{name}'. The realisers: {names}.", ("name", name), ("names", names));

    /// <summary>The realiser's own refusal: its <c>Supports</c> sentence, or what <c>Realise</c> threw.</summary>
    public static Diagnostic FilterRealiserRefused(string name, string why) => Diagnostic.Create(
        "filter.realiser.refused", DiagnosticSeverity.Error, "{name} cannot build it: {why}", ("name", name), ("why", why));

    public static Diagnostic FilterOutputRequired() => Diagnostic.Create(
        "filter.output.required", DiagnosticSeverity.Error,
        "filter --realiser writes a netlist: name it with -o <file.cnl>.");

    /// <summary>Why <c>--em</c> wrote nothing: no substrate, or the solve's own failure (a mesh past its ceiling). The
    /// service's coded refusals (<c>filter.em.sites</c>, <c>filter.em.part</c>) are reported as they are.</summary>
    public static Diagnostic FilterEmRefused(string why) => Diagnostic.Create(
        "filter.em.refused", DiagnosticSeverity.Error, "--em wrote nothing: {why}", ("why", why));

    /// <summary>Why <c>--extract</c> read nothing: the reader's own failure, or a file that is not a two-port's S.</summary>
    public static Diagnostic FilterExtractUnreadable(string path, string why) => Diagnostic.Create(
        "filter.extract.unreadable", DiagnosticSeverity.Error,
        "--extract cannot read '{path}': {why}", ("path", path), ("why", why));

    /// <summary>One extracted metric of one column (the file, EM or circuit) against the specification's value.</summary>
    public static Diagnostic FilterExtracted(string column, string name, double value, double target, bool pass) => Diagnostic.Create(
        "filter.extract.metric", DiagnosticSeverity.Info, "{column} {name}: {value} against {target}, {verdict}.",
        ("column", column), ("name", name), ("value", value), ("target", target), ("pass", pass),
        ("verdict", pass ? "pass" : "fail"));

    /// <summary>A realisation's note for the designer, or a site the bench left to the user.</summary>
    public static Diagnostic FilterNote(string note) => Diagnostic.Create(
        "filter.note", DiagnosticSeverity.Info, "{note}", ("note", note));

    public static Diagnostic CheckChainSummary(string path, int stages, double gainDb, double nfDb) => Diagnostic.Create(
        "check.chain.summary", DiagnosticSeverity.Info,
        "{path}: {stages} stage(s), gain {gain} dB, NF {nf} dB.",
        ("path", path), ("stages", stages), ("gain", Math.Round(gainDb, 3)), ("nf", Math.Round(nfDb, 3)));

    public static Diagnostic SmithNotASmithDocument(string path, string kind) => Diagnostic.Create(
        "smith.path.not-a-smith", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and smith evaluates a Smith Chart document. Give it the .csmith.",
        ("path", path), ("kind", kind));

    public static Diagnostic SmithDocumentUnreadable(string path, string why) => Diagnostic.Create(
        "smith.document.unreadable", DiagnosticSeverity.Error,
        "'{path}' did not read: {why}", ("path", path), ("why", why));

    /// <summary><see cref="CircuitRF.Design.Smith.SmithDesign.Refusal"/>'s own sentence, carried
    /// through unchanged. It is where an out-of-span design frequency is caught, with the span in
    /// it.</summary>
    public static Diagnostic SmithDocumentRefused(string path, string why) => Diagnostic.Create(
        "smith.document.refused", DiagnosticSeverity.Error,
        "'{path}' is not well formed: {why}", ("path", path), ("why", why));

    /// <summary>What the cascade itself could not proceed past — a file that does not resolve, a
    /// port count that is not the element's, a line quoting its length at a non-positive reference
    /// frequency. The evaluator's own words.</summary>
    public static Diagnostic SmithCascadeRefused(string path, string why) => Diagnostic.Create(
        "smith.cascade.refused", DiagnosticSeverity.Error,
        "'{path}' could not be evaluated: {why}", ("path", path), ("why", why));

    public static Diagnostic SmithAtMalformed(string text) => Diagnostic.Create(
        "smith.at.malformed", DiagnosticSeverity.Error,
        "smith: --at '{text}' is not a frequency — '2.4 GHz', '2.4e9' or '900 MHz', for instance. A "
      + "bare number is hertz.", ("text", text));

    /// <summary>
    /// <c>--set</c> on a document that declares no variables.
    /// </summary>
    /// <remarks>
    /// <b>A refusal rather than a silent no-op</b>, exactly as <see cref="RailSetNotApplicable"/>
    /// is: a `.csmith` states every quantity as a number in base SI and holds no expression scope,
    /// so there is nothing for an override to replace — and `cli.md` §3.3's accepted-and-dropped
    /// defect is a run that answered a different question than the one asked. The remedy named is
    /// the standing one: once a document exists, the way to change it is to WRITE it.
    /// </remarks>
    public static Diagnostic SmithSetNotApplicable(string name) => Diagnostic.Create(
        "smith.set.not-applicable", DiagnosticSeverity.Error,
        "--set {name}=… : a .csmith declares no variables — every element value is stated as a "
      + "number in base SI and nothing is an expression. --at moves the design frequency; anything "
      + "else is a change to the document, which is written rather than overridden.", ("name", name));

    public static Diagnostic SmithUnknownOutputFormat(string path, string extension)
        => Diagnostic.Create(
            "smith.output.unknown-format", DiagnosticSeverity.Error,
            "smith: '{path}' has extension '{extension}', which this verb does not write — it "
          + "writes .s1p, .svg, .pdf and .png.", ("path", path), ("extension", extension));

    /// <summary>A load is a one-port. Refused rather than padded: a `.s2p` of one reflection
    /// coefficient would be three quarters invented, and it would plot.</summary>
    public static Diagnostic SmithTouchstoneNotOnePort(string path, int ports) => Diagnostic.Create(
        "smith.output.not-one-port", DiagnosticSeverity.Error,
        "smith: '{path}' asks for a {ports}-port, and what this verb has is the LOAD — one "
      + "reflection coefficient. Write .s1p.", ("path", path), ("ports", ports.ToString()));

    public static Diagnostic SmithWriteFailed(string path, string why) => Diagnostic.Create(
        "smith.output.write-failed", DiagnosticSeverity.Error,
        "smith: '{path}' was not written: {why}", ("path", path), ("why", why));

    /// <summary>A band NARROWED to what the generator table can answer for. The one place in this
    /// tool where an out-of-span frequency is not a refusal — a band is a viewing choice where a
    /// design frequency is a design input — and it is said out loud rather than left to be noticed
    /// in the picture.</summary>
    public static Diagnostic SmithBandClamped(string start, string stop) => Diagnostic.Create(
        "smith.band.clamped", DiagnosticSeverity.Warning,
        "The swept band was clamped to the generator table's span, {start} to {stop} — the "
      + "generator impedance is interpolated between rows, never extrapolated past them.",
        ("start", start), ("stop", stop));

    /// <summary>An overlay row that did not resolve. <b>A warning and not a refusal</b>
    /// (R-smith8-2): reference material that is missing must not take the work down with it, and the
    /// chart still draws everything that did resolve.</summary>
    public static Diagnostic SmithOverlayUnresolved(string label, string why) => Diagnostic.Create(
        "smith.overlay.unresolved", DiagnosticSeverity.Warning,
        "The overlay '{label}' is not on this picture: {why}", ("label", label), ("why", why));

    public static Diagnostic SmithCancelled() => new(
        "smith.cancelled", DiagnosticSeverity.Error,
        "smith: cancelled. Nothing was written.");

    // ── snp (the S-Parameter Viewer, headless) ───────────────────────────────
    //
    // Refusals of the verb's own arguments only. What the FILE says about itself is
    // RfCore.Data.TouchstoneDiagnostics', the sentences the viewer window shows.

    public static Diagnostic SnpPathRequired() => new(
        "snp.args.path-required", DiagnosticSeverity.Error,
        "snp: a path is required — a Touchstone file (.s1p, .s2p … .sNp).");

    public static Diagnostic SnpPathNotFound(string path) => Diagnostic.Create(
        "snp.path.not-found", DiagnosticSeverity.Error,
        "No such file: {path}", ("path", path));

    /// <summary>Refused BY KIND, as `smith` refuses, so a `.csch` is named as a schematic.</summary>
    public static Diagnostic SnpNotATouchstone(string path, string kind) => Diagnostic.Create(
        "snp.path.not-touchstone", DiagnosticSeverity.Error,
        "snp: '{path}' is a {kind}, not a Touchstone file. The S-Parameter Viewer reads .s1p, .s2p … .sNp.",
        ("path", path), ("kind", kind));

    public static Diagnostic SnpUnknownOutputFormat(string path, string extension) => Diagnostic.Create(
        "snp.output.unknown-format", DiagnosticSeverity.Error,
        "snp: '{path}' has extension '{extension}', which this verb does not write — it writes .svg, .pdf, .png, "
      + ".cdd (a Data Display of the same plots) and .cir, .sp or .sub (a SPICE subcircuit of the file's rational fit).",
        ("path", path), ("extension", extension));

    public static Diagnostic SnpWriteFailed(string path, string why) => Diagnostic.Create(
        "snp.output.write-failed", DiagnosticSeverity.Error,
        "snp: '{path}' was not written: {why}", ("path", path), ("why", why));

    public static Diagnostic SnpCancelled() => new(
        "snp.cancelled", DiagnosticSeverity.Error,
        "snp: cancelled. Nothing was written.");

    // ── lvs (brief-lvs-11-cli-verb.md) ───────────────────────────────────────
    //
    // Every id here is a REFUSAL of this verb's own — an argument it cannot read, a path it cannot
    // compare, a file it could not write. Not one of them is a finding: the findings are the
    // `lvs.` catalogue in `src/Design/Layout/Lvs/LvsFindings.cs`, which is the contract the panel
    // and `--json` share, and a refusal reported as a finding would make a run that could not
    // happen look like one that concluded something (R-lvs11-4c).

    public static Diagnostic LvsPathRequired() => new(
        "lvs.args.path-required", DiagnosticSeverity.Error,
        "lvs: a path is required — a cell folder, a workspace, a .clay or a .csch.");

    public static Diagnostic LvsUnknownOption(string option) => Diagnostic.Create(
        "lvs.args.unknown-option", DiagnosticSeverity.Error,
        "lvs: unknown option '{option}'.", ("option", option));

    public static Diagnostic LvsMultiplePaths() => new(
        "lvs.args.multiple-paths", DiagnosticSeverity.Error,
        "lvs: one path at a time. A workspace compares every cell in it.");

    public static Diagnostic LvsUnknownSeverity(string text) => Diagnostic.Create(
        "lvs.args.unknown-severity", DiagnosticSeverity.Error,
        "lvs: --severity takes warning or error, got '{text}'.", ("text", text));

    public static Diagnostic LvsPathNotFound(string path) => Diagnostic.Create(
        "lvs.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    /// <summary>A path circuitRF can read but cannot COMPARE — a `.cem`, a `.ctech`, a GDSII file,
    /// a plain folder. Named rather than called unreadable (R-lvs11-2c): `check` reads several of
    /// those and `convert` reads the rest, and a refusal that says which is a refusal a caller can
    /// act on.</summary>
    public static Diagnostic LvsNotComparable(string path, string kind) => Diagnostic.Create(
        "lvs.path.not-comparable", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and lvs compares a cell's layout against its schematic. Give a cell "
      + "folder, a workspace, a .clay or a .csch.",
        ("path", path), ("kind", kind));

    /// <summary>A view document that is not inside a cell folder. The unit of comparison is the
    /// CELL (note R-lvs-29) — a `.clay` is compared against its SIBLING schematic — so a drawing
    /// with no cell around it has no other half to be compared with.</summary>
    public static Diagnostic LvsNotInACellFolder(string path, string kind) => Diagnostic.Create(
        "lvs.path.no-cell-folder", DiagnosticSeverity.Error,
        "'{path}' is {kind} but is not inside a cell folder, so there is no sibling view to "
      + "compare it against.",
        ("path", path), ("kind", kind));

    public static Diagnostic LvsOutputFailed(string path, string why) => Diagnostic.Create(
        "lvs.output.write-failed", DiagnosticSeverity.Error,
        "lvs: '{path}' was not written: {why}", ("path", path), ("why", why));

    public static Diagnostic LvsCancelled() => new(
        "lvs.cancelled", DiagnosticSeverity.Error,
        "lvs: cancelled. Nothing was written.");

    // ── recognize (brief-artsch-7-cli-and-mcp.md) ────────────────────────────
    //
    // Refusals of the verb's own: an argument it cannot read, a path holding no layout, a target it may not
    // write. The recognition's OWN refusal (no technology, no copper in scope, no port) arrives as one id
    // carrying the recognition's sentence, never re-authored here.

    public static Diagnostic RecognizePathRequired() => new(
        "recognize.args.path-required", DiagnosticSeverity.Error,
        "recognize: a path is required — a .clay, a cell folder, or a workspace with --cell.");

    public static Diagnostic RecognizeUnknownOption(string option) => Diagnostic.Create(
        "recognize.args.unknown-option", DiagnosticSeverity.Error,
        "recognize: unknown option '{option}'.", ("option", option));

    public static Diagnostic RecognizeMultiplePaths() => new(
        "recognize.args.multiple-paths", DiagnosticSeverity.Error,
        "recognize: one layout at a time.");

    public static Diagnostic RecognizeBadValue(string option, string text, string expected) => Diagnostic.Create(
        "recognize.args.value", DiagnosticSeverity.Error,
        "recognize: {option} takes {expected}, got '{text}'.",
        ("option", option), ("text", text), ("expected", expected));

    /// <summary><c>--region</c> or <c>--ground-at</c> given a bare number — <c>render --window</c>'s rule: DBU,
    /// micrometres and millimetres are all plausible readings of the same text.</summary>
    public static Diagnostic RecognizeCoordinateNeedsUnit(string option, string text) => Diagnostic.Create(
        "recognize.args.unit-required", DiagnosticSeverity.Error,
        "recognize: {option} '{text}' is a bare number, and a layout coordinate carries a unit — DBU, "
      + "micrometres and millimetres differ by orders of magnitude on identical text. Write it as '{text}um' "
      + "or '{text}mm'.",
        ("option", option), ("text", text));

    public static Diagnostic RecognizePathNotFound(string path) => Diagnostic.Create(
        "recognize.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    /// <summary>A path whose KIND holds no layout — named, so the caller knows what it pointed at.</summary>
    public static Diagnostic RecognizeNoLayout(string path, string kind) => Diagnostic.Create(
        "recognize.path.no-layout", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and recognize reads a layout. Give a .clay, a cell folder holding a layout view, "
      + "or a workspace with --cell.",
        ("path", path), ("kind", kind));

    public static Diagnostic RecognizeCellRequired(string path) => Diagnostic.Create(
        "recognize.cell.required", DiagnosticSeverity.Error,
        "'{path}' is a workspace. Say which cell's layout to read with --cell <name>.", ("path", path));

    public static Diagnostic RecognizeNoSuchCell(string workspace, string cell, string known) => Diagnostic.Create(
        "recognize.cell.not-found", DiagnosticSeverity.Error,
        "'{workspace}' has no cell called '{cell}'. It holds: {known}",
        ("workspace", workspace), ("cell", cell), ("known", known));

    public static Diagnostic RecognizeAmbiguousCell(string cell, string paths) => Diagnostic.Create(
        "recognize.cell.ambiguous", DiagnosticSeverity.Error,
        "More than one cell is called '{cell}': {paths}. Give the cell folder's path instead.",
        ("cell", cell), ("paths", paths));

    /// <summary>A cell folder with several layout files and no primary — <c>render</c>'s rule: list them.</summary>
    public static Diagnostic RecognizeLayoutAmbiguous(string cell, string files) => Diagnostic.Create(
        "recognize.cell.layout-ambiguous", DiagnosticSeverity.Error,
        "'{cell}' holds more than one layout ({files}) and names none as primary. Give the .clay's path.",
        ("cell", cell), ("files", files));

    public static Diagnostic RecognizeFileNotFound(string option, string path) => Diagnostic.Create(
        "recognize.file.not-found", DiagnosticSeverity.Error,
        "recognize: {option} '{path}' does not exist or cannot be read.", ("option", option), ("path", path));

    /// <summary>The recognition refused — its own sentence, unchanged.</summary>
    public static Diagnostic RecognizeRefused(string why) => Diagnostic.Create(
        "recognize.refused", DiagnosticSeverity.Error,
        "recognize: {why} Nothing was written.", ("why", why));

    /// <summary>The target holds a schematic this command wrote. The GUI asks; a build machine cannot be asked.</summary>
    public static Diagnostic RecognizeReplaceRequired(string cell) => Diagnostic.Create(
        "recognize.target.replace-required", DiagnosticSeverity.Error,
        "recognize: {cell} already holds a schematic created from artwork. Pass --replace to replace it (a "
      + "history checkpoint is taken first), or write into another cell with --into new:<name>.",
        ("cell", cell));

    /// <summary><c>--into artwork</c> on a cell that already has a schematic view the command did not write.</summary>
    public static Diagnostic RecognizeArtworkHasSchematic(string cell) => Diagnostic.Create(
        "recognize.target.artwork-has-schematic", DiagnosticSeverity.Error,
        "recognize: {cell} already has a schematic view, and --into artwork writes only into a cell without one. "
      + "Write into a new cell with --into new:<name>.",
        ("cell", cell));

    public static Diagnostic RecognizeOutputNotCnl(string path) => Diagnostic.Create(
        "recognize.output.not-cnl", DiagnosticSeverity.Error,
        "recognize: -o writes the circuit as a .cnl, and '{path}' is not one.", ("path", path));

    /// <summary>brief-img-14 R-im14-14: plot pictures write a Touchstone, never a circuit.</summary>
    public static Diagnostic RecognizeOutputNotTouchstone(string path) => Diagnostic.Create(
        "recognize.output.not-touchstone", DiagnosticSeverity.Error,
        "recognize: plot pictures make a Touchstone file, and '{path}' is not one (.s1p … .s4p); --csv writes the digitised traces.",
        ("path", path));

    /// <summary>The reading makes a different port count from the one -o names.</summary>
    public static Diagnostic RecognizeOutputPorts(string path, int ports, string extension) => Diagnostic.Create(
        "recognize.output.ports", DiagnosticSeverity.Error,
        "recognize: the traces make a {ports}-port file, written as {extension}, and -o names '{path}'. Nothing was written.",
        ("path", path), ("ports", ports.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("extension", extension));

    /// <summary>brief-img-14 R-im14-9: the Touchstone waits for something only the caller can answer — the sentence,
    /// then the flag that answers it.</summary>
    public static Diagnostic RecognizePlotRefused(string why, string flag) => Diagnostic.Create(
        "recognize.plot.refused", DiagnosticSeverity.Error,
        "recognize: no Touchstone yet: {why}. {flag} answers it. Nothing was written but the overlay and the CSV asked for.",
        ("why", why), ("flag", flag));

    /// <summary>EMB-5 R-emb5-10: what one <c>--follow</c> followed — the colour, or why nothing — and the grey or black
    /// ink (a gridline or the frame, as a rule) that was also within reach of the click, so a caller can click again
    /// knowingly rather than discover it in the overlay.</summary>
    public static Diagnostic RecognizeFollowed(string name, int rgb, string? refusal, (int Rgb, int DistancePx)? other)
    {
        string also = other is { } o
            ? $"; #{o.Rgb:x6} (grey or black: a gridline or the frame) was also {o.DistancePx} px from the click and was passed over"
            : "";
        return refusal is null
            ? Diagnostic.Create("recognize.plot.followed", DiagnosticSeverity.Info,
                "recognize: --follow {name} followed the #{colour} curve{also}.",
                ("name", name), ("colour", $"{rgb:x6}"), ("also", also))
            : Diagnostic.Create("recognize.plot.follow-failed", DiagnosticSeverity.Warning,
                "recognize: --follow {name}: {why}{also}.", ("name", name), ("why", refusal), ("also", also));
    }

    /// <summary>brief-pdg-4 §4: a plot read by hand needs its box and both of its scales.</summary>
    public static Diagnostic RecognizeManualNeeds(string missing) => Diagnostic.Create(
        "recognize.plot.manual-needs", DiagnosticSeverity.Error,
        "recognize: a plot read by hand needs {missing}: the box is the plot area and the ranges are the values at its edges — "
        + "no tick label is read.", ("missing", missing));

    /// <summary>brief-pdg-4 §4: the box and scales typed cannot calibrate the plot.</summary>
    public static Diagnostic RecognizeManualRefused(string why) => Diagnostic.Create(
        "recognize.plot.manual-refused", DiagnosticSeverity.Error, "recognize: the plot cannot be read by hand: {why}.", ("why", why));

    /// <summary>brief-pdg-4 §4: a flag of the automatic reading given with the by-hand one.</summary>
    public static Diagnostic RecognizeManualConflict(string flag, string instead) => Diagnostic.Create(
        "recognize.plot.manual-conflict", DiagnosticSeverity.Error,
        "recognize: {flag} belongs to the automatic reading; a plot read by hand takes {instead}.", ("flag", flag), ("instead", instead));

    /// <summary>brief-img-14 R-im14-14: several paths are a plot session, and only pictures make one.</summary>
    public static Diagnostic RecognizeSeveralPictures(string why) => Diagnostic.Create(
        "recognize.args.several-pictures", DiagnosticSeverity.Error,
        "recognize: several paths are plot pictures read into one session, and {why}.", ("why", why));

    public static Diagnostic RecognizeOutputFailed(string path, string why) => Diagnostic.Create(
        "recognize.output.write-failed", DiagnosticSeverity.Error,
        "recognize: '{path}' was not written: {why}", ("path", path), ("why", why));

    public static Diagnostic RecognizeCancelled() => new(
        "recognize.cancelled", DiagnosticSeverity.Error,
        "recognize: cancelled. Nothing was written.");
    // ── a picture, read by convert or recognize (brief-img-11-cli-and-mcp.md) ─────────────────
    //
    // One family for both verbs: the refusals are about the INPUT (a picture's scale, its pixels, its kind), and
    // they read the same whichever verb was handed it. The verb is an argument so the sentence still names it. The
    // reading's OWN refusals (no copper at the mapped colours, no wires) arrive as picture.refused with the reading's
    // sentence, never re-authored here.

    public static Diagnostic PictureBadValue(string verb, string option, string text, string expected) => Diagnostic.Create(
        "picture.args.value", DiagnosticSeverity.Error,
        "{verb}: {option} takes {expected}, got '{text}'.",
        ("verb", verb), ("option", option), ("text", text), ("expected", expected));

    /// <summary>A picture coordinate given as a bare number — <c>render --window</c>'s rule, in pixels.</summary>
    public static Diagnostic PictureCoordinateNeedsPx(string verb, string option, string text) => Diagnostic.Create(
        "picture.args.px-required", DiagnosticSeverity.Error,
        "{verb}: {option} '{text}' is a bare number. On a picture a coordinate is in pixels and says so: write '{text}px'.",
        ("verb", verb), ("option", option), ("text", text));

    /// <summary>A flag that belongs to the other kind of input — never a silent no-op.</summary>
    public static Diagnostic PictureFlagWrongKind(string verb, string option, string reads, string given) => Diagnostic.Create(
        "picture.args.wrong-kind", DiagnosticSeverity.Error,
        "{verb}: {option} applies to {reads}, and this input is {given}.",
        ("verb", verb), ("option", option), ("reads", reads), ("given", given));

    public static Diagnostic PictureUnreadable(string verb, string path, string why) => Diagnostic.Create(
        "picture.unreadable", DiagnosticSeverity.Error,
        "{verb}: '{path}' could not be read as a picture: {why}", ("verb", verb), ("path", path), ("why", why));

    /// <summary>IM-2's None, with the flag that overrides it.</summary>
    public static Diagnostic PictureNoDrawing(string verb, string path, string reason) => Diagnostic.Create(
        "picture.kind.none", DiagnosticSeverity.Error,
        "{verb}: No drawing found in '{path}': {reason}. If it is one, say which with --image-kind schematic or "
      + "--image-kind layout.",
        ("verb", verb), ("path", path), ("reason", reason));

    /// <summary>D6 — no scale stated and none inferred: the dialog's sentence, then the flags that state one.</summary>
    public static Diagnostic PictureScaleUnstated(string verb, string sentence) => Diagnostic.Create(
        "picture.scale.unstated", DiagnosticSeverity.Error,
        "{verb}: {sentence} State it with --scale <length>/px (25.4um/px), --dpi <n> or --scale-points "
      + "x0,y0,x1,y1=<length>.",
        ("verb", verb), ("sentence", sentence));

    /// <summary>The land patterns gave a scale, and a command line does not take an inference it was not asked to.</summary>
    public static Diagnostic PictureScaleNotAccepted(string verb, string scale, string evidence) => Diagnostic.Create(
        "picture.scale.inferred-unaccepted", DiagnosticSeverity.Error,
        "{verb}: the picture states no scale. Its land patterns give {scale} ({evidence}); accept that with "
      + "--scale auto, or state the scale with --scale <length>/px, --dpi <n> or --scale-points x0,y0,x1,y1=<length>.",
        ("verb", verb), ("scale", scale), ("evidence", evidence));

    /// <summary><c>--scale auto</c> with too little parts evidence — every candidate listed, with its support.</summary>
    public static Diagnostic PictureScaleAutoRefused(string verb, int minimum, string candidates) => Diagnostic.Create(
        "picture.scale.auto-refused", DiagnosticSeverity.Error,
        "{verb}: --scale auto takes the land-pattern evidence only when at least {minimum} parts agree, and this picture "
      + "offers {candidates}. State the scale with --scale <length>/px, --dpi <n> or --scale-points x0,y0,x1,y1=<length>.",
        ("verb", verb), ("minimum", Inv(minimum)), ("candidates", candidates));

    public static Diagnostic PictureTechnologyUnknown(string verb, string id, string known) => Diagnostic.Create(
        "picture.tech.unknown", DiagnosticSeverity.Error,
        "{verb}: --tech '{id}' is neither a .ctech file nor a technology circuitRF knows. Known: {known}",
        ("verb", verb), ("id", id), ("known", known));

    public static Diagnostic PictureTechnologyUnreadable(string verb, string path, string why) => Diagnostic.Create(
        "picture.tech.unreadable", DiagnosticSeverity.Error,
        "{verb}: could not read technology '{path}': {why}", ("verb", verb), ("path", path), ("why", why));

    public static Diagnostic PictureLayerUnknown(string verb, string layer, string technology, string known) => Diagnostic.Create(
        "picture.layer-map.layer-unknown", DiagnosticSeverity.Error,
        "{verb}: --layer-map names '{layer}', and {technology} has no such layer. Its layers: {known}",
        ("verb", verb), ("layer", layer), ("technology", technology), ("known", known));

    public static Diagnostic PicturePresetNotFound(string verb, string name, string known) => Diagnostic.Create(
        "picture.preset.not-found", DiagnosticSeverity.Error,
        "{verb}: no image-trace preset is called '{name}'. Saved presets: {known}",
        ("verb", verb), ("name", name), ("known", known));

    /// <summary>The reading refused — its own sentence, unchanged.</summary>
    public static Diagnostic PictureRefused(string verb, string why) => Diagnostic.Create(
        "picture.refused", DiagnosticSeverity.Error,
        "{verb}: {why} Nothing was written.", ("verb", verb), ("why", why));

    /// <summary><c>--into artwork</c> on a picture: there is no artwork cell to write into.</summary>
    public static Diagnostic PictureIntoArtwork() => new(
        "picture.target.artwork", DiagnosticSeverity.Error,
        "recognize: a picture has no artwork cell, so --into artwork has nowhere to write. Write a new cell with "
      + "--into new:<name>.");

    public static Diagnostic PictureOverlayFailed(string verb, string path, string why) => Diagnostic.Create(
        "picture.overlay.write-failed", DiagnosticSeverity.Warning,
        "{verb}: the overlay '{path}' was not written: {why}", ("verb", verb), ("path", path), ("why", why));

    // ── impedance (Trace Impedance Analysis) ──────────────────────────────────────────────────
    //
    // Every id here is a REFUSAL of the verb's own. What the analysis FOUND — a trace out of band,
    // a broken return — is the report, not a diagnostic: a failing trace is the verb working.

    public static Diagnostic ImpedancePathRequired() => new(
        "impedance.args.path-required", DiagnosticSeverity.Error,
        "impedance: a layout is required — a .clay, or a cell folder holding one.");

    public static Diagnostic ImpedanceUnknownOption(string option) => Diagnostic.Create(
        "impedance.args.unknown-option", DiagnosticSeverity.Error,
        "impedance: unknown option '{option}'.", ("option", option));

    public static Diagnostic ImpedanceMultiplePaths() => new(
        "impedance.args.multiple-paths", DiagnosticSeverity.Error,
        "impedance: one layout at a time.");

    public static Diagnostic ImpedanceBadNumber(string option, string text, string wanted) => Diagnostic.Create(
        "impedance.args.bad-number", DiagnosticSeverity.Error,
        "impedance: {option} takes {wanted}, got '{text}'.",
        ("option", option), ("text", text), ("wanted", wanted));

    /// <summary>A --region or --pick coordinate with no unit — refused, render --window's rule: a bare
    /// number could be DBU, µm or mm.</summary>
    public static Diagnostic ImpedanceCoordinateNeedsUnit(string option, string text, string suggestion) => Diagnostic.Create(
        "impedance.args.coordinate-needs-unit", DiagnosticSeverity.Error,
        "impedance: {option} coordinate '{text}' has no unit, and a layout coordinate could be DBU, µm or mm. "
      + "Write it with its unit — {suggestion}.",
        ("option", option), ("text", text), ("suggestion", suggestion));

    public static Diagnostic ImpedanceBadRegion(string text) => Diagnostic.Create(
        "impedance.args.bad-region", DiagnosticSeverity.Error,
        "impedance: --region takes two opposite corners of a rectangle, x0,y0,x1,y1, each with its unit, "
      + "after an optional layer (e.g. \"Bottom@10mm,5mm,30mm,20mm\"), got '{text}'.", ("text", text));

    public static Diagnostic ImpedanceBadPick(string text) => Diagnostic.Create(
        "impedance.args.bad-pick", DiagnosticSeverity.Error,
        "impedance: --pick takes <layer>@<x>,<y>[:connected], each coordinate with its unit "
      + "(e.g. \"Top Copper@12.5mm,4mm:connected\"), got '{text}'.", ("text", text));

    public static Diagnostic ImpedanceUnknownSeverity(string text) => Diagnostic.Create(
        "impedance.args.unknown-severity", DiagnosticSeverity.Error,
        "impedance: --severity takes warning or fail, got '{text}'.", ("text", text));

    public static Diagnostic ImpedanceUnknownReportStyle(string text) => Diagnostic.Create(
        "impedance.args.unknown-report-style", DiagnosticSeverity.Error,
        "impedance: --report takes full or summary, got '{text}'.", ("text", text));

    public static Diagnostic ImpedanceFullReportLong(int fullPages, int summaryPages) => Diagnostic.Create(
        "impedance.report.long", DiagnosticSeverity.Warning,
        "impedance: the Full report is {fullPages} pages; --report summary writes it in {summaryPages}.",
        ("fullPages", fullPages.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)),
        ("summaryPages", summaryPages.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)));

    public static Diagnostic ImpedanceOutputNotPdf(string path) => Diagnostic.Create(
        "impedance.args.output-not-pdf", DiagnosticSeverity.Error,
        "impedance: the report is a PDF — give -o a path ending in .pdf, got '{path}'.", ("path", path));

    public static Diagnostic ImpedancePathNotFound(string path) => Diagnostic.Create(
        "impedance.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    public static Diagnostic ImpedanceNotALayout(string path, string kind) => Diagnostic.Create(
        "impedance.path.not-a-layout", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and impedance analyses a layout's copper. Give a .clay, or a cell folder "
      + "that holds one.",
        ("path", path), ("kind", kind));

    public static Diagnostic ImpedanceLayoutUnreadable(string path, string why) => Diagnostic.Create(
        "impedance.path.unreadable", DiagnosticSeverity.Error,
        "impedance: '{path}' could not be read: {why}", ("path", path), ("why", why));

    public static Diagnostic ImpedanceNoTechnology(string path) => Diagnostic.Create(
        "impedance.layout.no-technology", DiagnosticSeverity.Error,
        "impedance: '{path}' resolves no technology, so it has no copper layers to name.", ("path", path));

    /// <summary>A --layers name that is not a copper layer of the layout's technology — refused with
    /// the names that are, never skipped: a review that quietly analysed fewer layers than it was
    /// asked for reads exactly like one that found nothing wrong on them.</summary>
    public static Diagnostic ImpedanceUnknownLayer(string name, string known) => Diagnostic.Create(
        "impedance.layers.unknown", DiagnosticSeverity.Error,
        "impedance: '{name}' is not a copper layer of this layout's technology. Its copper layers are: {known}.",
        ("name", name), ("known", known));

    public static Diagnostic ImpedanceRefused(string path, string why) => Diagnostic.Create(
        "impedance.refused", DiagnosticSeverity.Error,
        "impedance: '{path}' was not analysed: {why}", ("path", path), ("why", why));

    public static Diagnostic ImpedanceOutputFailed(string path, string why) => Diagnostic.Create(
        "impedance.output.write-failed", DiagnosticSeverity.Error,
        "impedance: '{path}' was not written: {why}", ("path", path), ("why", why));

    public static Diagnostic ImpedanceCancelled() => new(
        "impedance.cancelled", DiagnosticSeverity.Error,
        "impedance: cancelled before the first layer finished. Nothing was written.");

    public static Diagnostic ImpedanceCancelledPartial(int done, int asked) => Diagnostic.Create(
        "impedance.cancelled-partial", DiagnosticSeverity.Warning,
        "impedance: cancelled after {done} of {asked} layers; the report holds the layers that finished.",
        ("done", done.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("asked", asked.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // ── review (Layout Review, brief-review-2) ─────────────────────────────────────────────────
    //
    // Every id here is a REFUSAL of the verb's own. What the review FOUND is the report, not a
    // diagnostic: a finding is advice, and a run that finds things is the verb working.

    public static Diagnostic ReviewPathRequired() => new(
        "review.args.path-required", DiagnosticSeverity.Error,
        "review: a layout is required — a .clay, a cell folder holding one, or a workspace with --cell.");

    public static Diagnostic ReviewUnknownOption(string option) => Diagnostic.Create(
        "review.args.unknown-option", DiagnosticSeverity.Error,
        "review: unknown option '{option}'.", ("option", option));

    public static Diagnostic ReviewMultiplePaths() => new(
        "review.args.multiple-paths", DiagnosticSeverity.Error,
        "review: one layout at a time.");

    public static Diagnostic ReviewUnknownCheck(string id, string known) => Diagnostic.Create(
        "review.args.unknown-check", DiagnosticSeverity.Error,
        "review: '{id}' is not a review check. The checks are: {known}.", ("id", id), ("known", known));

    public static Diagnostic ReviewSettingsElsewhere(string check, string owner) => Diagnostic.Create(
        "review.args.settings-elsewhere", DiagnosticSeverity.Error,
        "review: the check '{check}' has no thresholds of its own: its target, bands and scope are the Impedance review's, set in {owner} or with circuitrf impedance.",
        ("check", check), ("owner", owner));

    public static Diagnostic ReviewUnknownThreshold(string check, string id, string known) => Diagnostic.Create(
        "review.args.unknown-threshold", DiagnosticSeverity.Error,
        "review: the check '{check}' has no threshold '{id}'. Its thresholds are: {known}.",
        ("check", check), ("id", id), ("known", known));

    public static Diagnostic ReviewBadSet(string text) => Diagnostic.Create(
        "review.args.bad-set", DiagnosticSeverity.Error,
        "review: --set takes <check>.<threshold>=<value>, e.g. edge-copper.pullback=0.3mm, got '{text}'.",
        ("text", text));

    /// <summary>A length threshold with no unit — refused, render --window's rule: a bare number could
    /// be DBU, µm or mm, and a threshold read at the wrong one marks nothing or everything.</summary>
    public static Diagnostic ReviewSetNeedsUnit(string key, string text, string suggestion,
                                                string kind = "a length", string could = "DBU, µm or mm") => Diagnostic.Create(
        "review.args.set-needs-unit", DiagnosticSeverity.Error,
        "review: {key} is {kind} and '{text}' has no unit, which could be {could}. Write it with its "
      + "unit — {suggestion}.",
        ("key", key), ("text", text), ("suggestion", suggestion), ("kind", kind), ("could", could));

    public static Diagnostic ReviewBadNumber(string key, string text, string wanted) => Diagnostic.Create(
        "review.args.bad-number", DiagnosticSeverity.Error,
        "review: {key} takes {wanted}, got '{text}'.", ("key", key), ("text", text), ("wanted", wanted));

    public static Diagnostic ReviewUnknownSeverity(string text) => Diagnostic.Create(
        "review.args.unknown-severity", DiagnosticSeverity.Error,
        "review: --severity takes warning or none, got '{text}'.", ("text", text));

    public static Diagnostic ReviewUnknownTarget(string text) => Diagnostic.Create(
        "review.args.unknown-target", DiagnosticSeverity.Error,
        "review: --as takes pcb or mmic, got '{text}'.", ("text", text));

    /// <summary>A check named that the review's target does not run — refused rather than silently not run.</summary>
    public static Diagnostic ReviewCheckNotForTarget(string id, string target, string known) => Diagnostic.Create(
        "review.args.check-not-for-target", DiagnosticSeverity.Error,
        "review: '{id}' is not a check of a {target} review, so it would not run. A {target} review's checks are: {known}. "
      + "Review as the other kind with --as.",
        ("id", id), ("target", target), ("known", known));

    public static Diagnostic ReviewPathNotFound(string path) => Diagnostic.Create(
        "review.path.not-found", DiagnosticSeverity.Error,
        "No such file or folder: {path}", ("path", path));

    public static Diagnostic ReviewNotALayout(string path, string kind) => Diagnostic.Create(
        "review.path.not-a-layout", DiagnosticSeverity.Error,
        "'{path}' is {kind}, and review reads a layout's artwork. Give a .clay, a cell folder that holds one, "
      + "or a workspace with --cell.",
        ("path", path), ("kind", kind));

    public static Diagnostic ReviewLayoutUnreadable(string path, string why) => Diagnostic.Create(
        "review.path.unreadable", DiagnosticSeverity.Error,
        "review: '{path}' could not be read: {why}", ("path", path), ("why", why));

    public static Diagnostic ReviewCellRequired(string path) => Diagnostic.Create(
        "review.cell.required", DiagnosticSeverity.Error,
        "review: '{path}' is a workspace; say which cell's layout to review with --cell <name>.", ("path", path));

    public static Diagnostic ReviewNoSuchCell(string path, string cell, string known) => Diagnostic.Create(
        "review.cell.not-found", DiagnosticSeverity.Error,
        "review: the workspace '{path}' has no cell '{cell}'. Its cells are: {known}.",
        ("path", path), ("cell", cell), ("known", known));

    public static Diagnostic ReviewAmbiguousCell(string cell, string found) => Diagnostic.Create(
        "review.cell.ambiguous", DiagnosticSeverity.Error,
        "review: more than one cell is named '{cell}': {found}. Give the cell folder itself.",
        ("cell", cell), ("found", found));

    public static Diagnostic ReviewRefused(string path, string why) => Diagnostic.Create(
        "review.refused", DiagnosticSeverity.Error,
        "review: '{path}' was not reviewed: {why}", ("path", path), ("why", why));

    public static Diagnostic ReviewOutputNotPdf(string path) => Diagnostic.Create(
        "review.args.output-not-pdf", DiagnosticSeverity.Error,
        "review: the report is a PDF — give -o a path ending in .pdf, got '{path}'.", ("path", path));

    public static Diagnostic ReviewOutputFailed(string path, string why) => Diagnostic.Create(
        "review.output.write-failed", DiagnosticSeverity.Error,
        "review: '{path}' was not written: {why}", ("path", path), ("why", why));

    public static Diagnostic ReviewCancelled(int done, int asked) => Diagnostic.Create(
        "review.cancelled", DiagnosticSeverity.Warning,
        "review: cancelled after {done} of {asked} checks; the findings are those of the checks that finished.",
        ("done", done.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("asked", asked.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // ── impedance --tech: the line calculator (AA-3) ────────────────────────────────────────────
    //
    // Refusals of the calculator's own. A column with no answer for one row (a coplanar line has no
    // circuit model) is said in the row; `impedance.line.unanswered` is the warning for a row that
    // asked a column which could not answer it.

    public static Diagnostic ImpedanceLineTechRequired(string option) => Diagnostic.Create(
        "impedance.line.tech-required", DiagnosticSeverity.Error,
        "impedance: {option} belongs to the line calculator, which needs --tech: a .ctech, a workspace or a "
      + "document inside one, or a shipped technology id.", ("option", option));

    public static Diagnostic ImpedanceLinePathNotUsed(string path) => Diagnostic.Create(
        "impedance.line.path-not-used", DiagnosticSeverity.Error,
        "impedance: with --tech the line calculator draws its own line and analyses no layout, so '{path}' "
      + "would be ignored. Give the layout without --tech to review it, or drop the path.", ("path", path));

    public static Diagnostic ImpedanceLineOptionNotUsed(string option) => Diagnostic.Create(
        "impedance.line.option-not-used", DiagnosticSeverity.Error,
        "impedance: {option} reviews a drawn layout and means nothing to the line calculator (--tech).",
        ("option", option));

    public static Diagnostic ImpedanceLineLayerRequired(string known) => Diagnostic.Create(
        "impedance.line.layer-required", DiagnosticSeverity.Error,
        "impedance: the line calculator needs one copper layer, --layer <name>. This technology's copper layers are: {known}.",
        ("known", known));

    public static Diagnostic ImpedanceLineOneLayer() => new(
        "impedance.line.one-layer", DiagnosticSeverity.Error,
        "impedance: the line calculator takes one layer at a time.");

    public static Diagnostic ImpedanceLineNothingAsked() => new(
        "impedance.line.nothing-asked", DiagnosticSeverity.Error,
        "impedance: say what to calculate — --width <w>[,<w>…] for the line a width gives, or --z0 <ohms>[,<ohms>…] "
      + "for the width an impedance needs.");

    public static Diagnostic ImpedanceTechNotFound(string verb, string text, string shipped) => Diagnostic.Create(
        "impedance.tech.not-found", DiagnosticSeverity.Error,
        "{verb}: --tech '{text}' is not a file or folder here, and no shipped technology has that id. "
      + "Shipped technologies: {shipped}.", ("verb", verb), ("text", text), ("shipped", shipped));

    public static Diagnostic ImpedanceTechNone(string verb, string path) => Diagnostic.Create(
        "impedance.tech.none", DiagnosticSeverity.Error,
        "{verb}: '{path}' resolves no technology — it is in no workspace, or its workspace names no default "
      + "technology. Give the .ctech itself to --tech.", ("verb", verb), ("path", path));

    public static Diagnostic ImpedanceTechUnreadable(string verb, string path) => Diagnostic.Create(
        "impedance.tech.unreadable", DiagnosticSeverity.Error,
        "{verb}: the technology '{path}' could not be read.", ("verb", verb), ("path", path));

    public static Diagnostic ImpedanceLineRefused(string why) => Diagnostic.Create(
        "impedance.line.refused", DiagnosticSeverity.Error,
        "impedance: no line was calculated: {why}", ("why", why));

    public static Diagnostic ImpedanceLineUnanswered(string row, string column, string why) => Diagnostic.Create(
        "impedance.line.unanswered", DiagnosticSeverity.Warning,
        "impedance: {row}: the {column} has no answer — {why}", ("row", row), ("column", column), ("why", why));

    // ── remote (brief-em3d-145) ───────────────────────────────────────────────────────────────────────

    /// <summary>What was asked of <c>remote</c>, or of <c>--host</c>, cannot be: nothing was contacted or changed.</summary>
    public static Diagnostic RemoteArgs(string text) => Diagnostic.Create("remote.args", DiagnosticSeverity.Error, "{text}", ("text", text));

    /// <summary>The host was asked and could not answer, or refused.</summary>
    public static Diagnostic RemoteFailed(string text) => Diagnostic.Create("remote.failed", DiagnosticSeverity.Error, "{text}", ("text", text));

    public static Diagnostic RemoteWarning(string text) => Diagnostic.Create("remote.host", DiagnosticSeverity.Warning, "{text}", ("text", text));

    /// <summary><c>em --dry-run --host</c>: what the host would do with the run.</summary>
    public static Diagnostic RemoteEstimate(string text) => Diagnostic.Create("remote.estimate", DiagnosticSeverity.Info, "{text}", ("text", text));

    // ── solver (brief-em3d-24 R-em3d24-7) ─────────────────────────────────────────────────────────────

    public static Diagnostic SolverNounRequired() => Diagnostic.Create(
        "solver.args.noun-required", DiagnosticSeverity.Error,
        "solver: say what to do — 'solver list', 'solver install <{tools}>' or 'solver remove <tool>|--all'.",
        ("tools", string.Join("|", Solver.ToolIds)));

    public static Diagnostic SolverUnknownNoun(string noun) => Diagnostic.Create(
        "solver.args.unknown-noun", DiagnosticSeverity.Error,
        "solver: there is nothing called '{noun}'. Known: list, install, remove.", ("noun", noun));

    public static Diagnostic SolverUnknownOption(string noun, string option) => Diagnostic.Create(
        "solver.args.unknown-option", DiagnosticSeverity.Error,
        "solver {noun}: '{option}' is not an option here.", ("noun", noun), ("option", option));

    /// <summary>brief-em3d-136 — <c>solver list --capability</c> asks for the one capability not always reported.</summary>
    public static Diagnostic SolverUnknownCapability(string value) => Diagnostic.Create(
        "solver.args.unknown-capability", DiagnosticSeverity.Error,
        "solver list: --capability takes gpu, not '{value}'. Driven solves, wave ports and eigenmode solves are always " +
        "reported.", ("value", value));

    public static Diagnostic SolverToolRequired() => Diagnostic.Create(
        "solver.install.tool-required", DiagnosticSeverity.Error,
        "solver install: say which tool — {tools}.", ("tools", Solver.ToolIdSentence));

    public static Diagnostic SolverUnknownTool(string tool) => Diagnostic.Create(
        "solver.install.unknown-tool", DiagnosticSeverity.Error,
        "solver install: '{tool}' is not a tool circuitRF installs. Known: {tools}.", ("tool", tool),
        ("tools", string.Join(", ", Solver.ToolIds)));

    /// <summary>No recipe for this tool (and version) on this platform — the list of platforms that DO
    /// have one says whether the answer is "not here" or "not at all".</summary>
    public static Diagnostic SolverNoRecipe(string tool, string? version, string here, string platforms, string? byHand = null) => Diagnostic.Create(
        "solver.install.no-recipe", DiagnosticSeverity.Error,
        "solver install: circuitRF has no install recipe for {tool}{version} on {here}. Recipes exist for: {platforms}.{byHand}",
        ("tool", tool), ("version", version is null ? "" : " " + version), ("here", here), ("platforms", platforms),
        ("byHand", byHand is null ? "" : " " + byHand));

    /// <summary>R-em3d24-2a: without --yes nothing is fetched. The consent text has already been printed
    /// above this line.</summary>
    public static Diagnostic SolverConsentRequired(string tool) => Diagnostic.Create(
        "solver.install.consent-required", DiagnosticSeverity.Error,
        "solver install: nothing was downloaded. To go ahead, run 'circuitrf solver install {tool} --yes'.",
        ("tool", tool));

    public static Diagnostic SolverInstallRefused(string report) => Diagnostic.Create(
        "solver.install.refused", DiagnosticSeverity.Error, "{report}", ("report", report));

    public static Diagnostic SolverInstallFailed(string report, string step, string log) => Diagnostic.Create(
        "solver.install.failed", DiagnosticSeverity.Error, "{report}", ("report", report), ("step", step), ("log", log));

    public static Diagnostic SolverInstallCancelled(string report) => Diagnostic.Create(
        "solver.install.cancelled", DiagnosticSeverity.Warning, "{report}", ("report", report));

    // ── solver remove (brief-em3d-25) ─────────────────────────────────────────────────────────────────

    public static Diagnostic SolverRemoveTargetRequired() => Diagnostic.Create(
        "solver.remove.target-required", DiagnosticSeverity.Error,
        "solver remove: say what to remove — {tools}, or --all for every solver circuitRF installed.",
        ("tools", Solver.ToolIdSentence));

    public static Diagnostic SolverRemoveAllWithTool(string tool) => Diagnostic.Create(
        "solver.remove.all-with-tool", DiagnosticSeverity.Error,
        "solver remove: --all removes every solver circuitRF installed, so it takes no tool ('{tool}').", ("tool", tool));

    /// <summary>R-em3d25-1a/1c — not ours, several versions, in use, an install running: nothing removed.</summary>
    public static Diagnostic SolverRemoveRefused(string report) => Diagnostic.Create(
        "solver.remove.refused", DiagnosticSeverity.Error, "{report}", ("report", report));

    /// <summary>Gate 8: without --yes nothing is removed. The confirmation has been printed above this line.</summary>
    public static Diagnostic SolverRemoveConsentRequired(string command) => Diagnostic.Create(
        "solver.remove.consent-required", DiagnosticSeverity.Error,
        "solver remove: nothing was removed. To go ahead, run '{command} --yes'.", ("command", command));

    /// <summary>R-em3d25-1d — out of discovery's sight, but files remained; the report lists them by path.</summary>
    public static Diagnostic SolverRemoveIncomplete(string report) => Diagnostic.Create(
        "solver.remove.incomplete", DiagnosticSeverity.Error, "{report}", ("report", report));

    // ── Generated cells, for every geometry verb that USES the artwork (R-gc2-3) ──────────────

    public static Diagnostic GeneratedCellUnbuildable(string sentence, string placedIn) => Diagnostic.Create(
        "cli.generated-cell.unbuildable", DiagnosticSeverity.Error,
        "error: {sentence} It is placed in '{placedIn}', and a result computed without it would describe a "
      + "design with that part missing, so nothing was run.",
        ("sentence", sentence), ("placedIn", placedIn));

    public static Diagnostic GeneratedCellKitNotAllowed(string sentence) => Diagnostic.Create(
        "cli.generated-cell.kit-not-allowed", DiagnosticSeverity.Info, "note: {sentence}", ("sentence", sentence));

    /// <summary>brief-gdf-6 R-gdf6-4 — <c>--python module=interp</c> for a module no kit in the run asked about.
    /// A warning, never a refusal.</summary>
    public static Diagnostic PythonModuleUnused(string module, string interpreter) => Diagnostic.Create(
        "cli.python.module-unused", DiagnosticSeverity.Warning,
        "warning: --python {module}={interpreter} was not used: no gdsfactory kit in this run is the module '{module}'.",
        ("module", module), ("interpreter", interpreter));

    public static Diagnostic GeneratedCellNote(string note) => Diagnostic.Create(
        "cli.generated-cell.note", DiagnosticSeverity.Info, "note: {note}", ("note", note));

    /// <summary>brief-icp-10 — what a generator said when it ran (a kit cell that drew nothing on a layer the technology lacks).</summary>
    public static Diagnostic GeneratedCellWarning(string said) => Diagnostic.Create(
        "cli.generated-cell.warning", DiagnosticSeverity.Warning, "warning: {said}", ("said", said));

    // ── opt (brief-tuneopt-11) ─────────────────────────────────────────────────

    /// <summary>A flag of <c>opt</c> whose value is not one it takes.</summary>
    public static Diagnostic OptFlagValue(string flag, string text, string expected) => Diagnostic.Create(
        "cli.opt.flag-value", DiagnosticSeverity.Error,
        "opt: {flag} expects {expected}, got '{text}'.",
        ("flag", flag), ("text", text), ("expected", expected));

    /// <summary><c>--save-preset</c> on a netlist: a <c>.cnl</c> is text the caller writes, so the
    /// preset is a line the caller adds (overview D14).</summary>
    /// <summary>brief-sdl-7 R-sdl7-8.</summary>
    public static Diagnostic OptApplyNeedsSchematic(string path) => Diagnostic.Create(
        "cli.opt.apply-needs-schematic", DiagnosticSeverity.Error,
        "opt: --apply writes the best values into a schematic's VAR block and updates its layout, and '{path}' is a netlist.",
        ("path", path));

    public static Diagnostic OptApplyNotEm() => Diagnostic.Create(
        "cli.opt.apply-not-em", DiagnosticSeverity.Warning,
        "opt: --apply writes an EM-verified result into the schematic and its layout; this run was by circuit models, so " +
        "nothing was applied. Write the values back with the Optimizer's Push, or --save-preset.");

    public static Diagnostic OptSavePresetNeedsSchematic(string path) => Diagnostic.Create(
        "cli.opt.preset-needs-schematic", DiagnosticSeverity.Error,
        "opt: --save-preset adds a preset to a schematic's tuning block, and '{path}' is a netlist. " +
        "Add a preset line to it instead: preset \"<name>\" <key>=<value> ...",
        ("path", path));

    /// <summary>A preset name the Optimizer's own Lock in would refuse.</summary>
    public static Diagnostic OptPresetName(string problem) => Diagnostic.Create(
        "cli.opt.preset-name", DiagnosticSeverity.Error,
        "opt: --save-preset: {problem}.",
        ("problem", problem));

    /// <summary><c>-o</c>/<c>--history</c> naming anything but a <c>.npy</c> — the one format that
    /// carries the run's groups.</summary>
    public static Diagnostic OptOutputNotNpy(string flag, string path) => Diagnostic.Create(
        "cli.opt.output-not-npy", DiagnosticSeverity.Error,
        "opt: {flag} writes a .npy, which keeps the results and the opt history as groups; got '{path}'.",
        ("flag", flag), ("path", path));

    /// <summary><c>--vars</c> naming a key the file does not optimize.</summary>
    public static Diagnostic OptVarsNotOptimized(string key, string optimized) => Diagnostic.Create(
        "cli.opt.vars-not-optimized", DiagnosticSeverity.Error,
        "opt: --vars names '{key}', which the file does not optimize (no opt=1 on its tune line). It optimizes: {optimized}.",
        ("key", key), ("optimized", optimized));

    /// <summary><c>--vars</c> naming a whole complex value (overview D18): it is optimized by its parts.</summary>
    public static Diagnostic OptVarsWholeComplex(string key, string parts) => Diagnostic.Create(
        "cli.opt.vars-whole-complex", DiagnosticSeverity.Error,
        "opt: '{key}' is a complex value, which is optimized by its parts — name them in --vars: {parts}.",
        ("key", key), ("parts", parts));

    /// <summary><c>--goals</c> naming a goal the file does not hold enabled.</summary>
    public static Diagnostic OptGoalsUnknown(string name, string enabled) => Diagnostic.Create(
        "cli.opt.goals-unknown", DiagnosticSeverity.Error,
        "opt: --goals names '{name}', which is not an enabled goal of this design. Enabled: {enabled}.",
        ("name", name), ("enabled", enabled));

    /// <summary>The run was cancelled: nothing was written (exit 130).</summary>
    public static Diagnostic OptCancelled() => Diagnostic.Create(
        "cli.opt.cancelled", DiagnosticSeverity.Error,
        "opt: cancelled — nothing was written.");

    // ── `yield` (brief-yield-5) ──────────────────────────────────────────────────

    /// <summary>The noun is missing or is not one of the verb's.</summary>
    public static Diagnostic YieldNoun(string noun) => Diagnostic.Create(
        "cli.yield.noun", DiagnosticSeverity.Error,
        "yield: expected mc, estimate, trial, corners, center, doe or sens before the path, got '{noun}'.", ("noun", noun));

    public static Diagnostic YieldFlagValue(string flag, string text, string expected) => Diagnostic.Create(
        "cli.yield.flag-value", DiagnosticSeverity.Error,
        "yield: {flag} expects {expected}, got '{text}'.",
        ("flag", flag), ("text", text), ("expected", expected));

    /// <summary>A Monte Carlo has no target: <c>--target</c>/<c>--autostop</c> belong to <c>estimate</c>.</summary>
    public static Diagnostic YieldMcHasNoTarget(string flag) => Diagnostic.Create(
        "cli.yield.mc-no-target", DiagnosticSeverity.Error,
        "yield mc: {flag} belongs to a yield estimate — a Monte Carlo has no target. Use 'yield estimate'.", ("flag", flag));

    public static Diagnostic YieldTrialRequired() => Diagnostic.Create(
        "cli.yield.trial-required", DiagnosticSeverity.Error,
        "yield trial: name the trial to re-run with --trial n.");

    /// <summary>A write that saves a trial needs the trial named.</summary>
    public static Diagnostic YieldSaveNeedsTrial(string flag) => Diagnostic.Create(
        "cli.yield.save-needs-trial", DiagnosticSeverity.Error,
        "yield: {flag} saves one trial — name it with --trial n.", ("flag", flag));

    /// <summary>brief-yield-16 R-ya16-1: a statistical corner records the trial's seed, sampling and trial count and
    /// nothing else, so a flag that changed what the run drew would be lost from it.</summary>
    public static Diagnostic YieldSaveCornerCannotCarry(string flag) => Diagnostic.Create(
        "cli.yield.save-corner-uncarried", DiagnosticSeverity.Error,
        "yield: --save-corner cannot be used with {flag}. A statistical corner records only the trial, seed, sampling "
      + "and trial count, and replays the trial under the design's own statistics line, so it would replay different "
      + "values from the ones this run drew. Save the values as a preset with --save-preset instead, or drop {flag}.",
        ("flag", flag));

    /// <summary>The two writes go to a schematic's tuning block; a netlist is text the caller writes (D12).</summary>
    public static Diagnostic YieldSaveNeedsSchematic(string flag, string path) => Diagnostic.Create(
        "cli.yield.save-needs-schematic", DiagnosticSeverity.Error,
        "yield: {flag} writes to a schematic's tuning block, and '{path}' is a netlist. Add the line to it instead " +
        "(a preset line, or corner <name> trial=<n> seed=<s> sampling=<m> trials=<N>).",
        ("flag", flag), ("path", path));

    public static Diagnostic YieldSaveName(string flag, string problem) => Diagnostic.Create(
        "cli.yield.save-name", DiagnosticSeverity.Error,
        "yield: {flag}: {problem}.", ("flag", flag), ("problem", problem));

    public static Diagnostic YieldOutputNotNpy(string path) => Diagnostic.Create(
        "cli.yield.output-not-npy", DiagnosticSeverity.Error,
        "yield: -o writes a .npy DataSet, and '{path}' is not one.", ("path", path));

    public static Diagnostic YieldVarsNotStatistical(string key, string statistical) => Diagnostic.Create(
        "cli.yield.vars-not-statistical", DiagnosticSeverity.Error,
        "yield: --vars names '{key}', which is not a statistical entry. The statistical entries are: {statistical}.",
        ("key", key), ("statistical", statistical));

    public static Diagnostic YieldGoalsUnknown(string name, string enabled) => Diagnostic.Create(
        "cli.yield.goals-unknown", DiagnosticSeverity.Error,
        "yield: --goals names '{name}', which is not an enabled goal. The enabled goals are: {enabled}.",
        ("name", name), ("enabled", enabled));

    /// <summary>A trial whose values could not be drawn has nothing to save as a preset.</summary>
    public static Diagnostic YieldTrialHasNoValues(int trial) => Diagnostic.Create(
        "cli.yield.trial-no-values", DiagnosticSeverity.Error,
        "yield: trial {trial} drew no values, so there is no preset to save.", ("trial", trial));

    /// <summary>The run was cancelled: nothing was written (exit 130).</summary>
    public static Diagnostic YieldCancelled() => Diagnostic.Create(
        "cli.yield.cancelled", DiagnosticSeverity.Error,
        "yield: cancelled — nothing was written.");

    // ── model (brief-modelcomposer-13) ──────────────────────────────────────────
    //
    // The verb's own refusals: a noun, a flag, a missing argument. What the Model Composer itself refuses arrives as one id
    // carrying its sentence (cli.model.refused), never re-authored here.

    public static Diagnostic ModelNoun(string noun) => Diagnostic.Create(
        "cli.model.noun", DiagnosticSeverity.Error,
        "model: expected new, import, deembed, fit, check-charge, explain, export, validate, report, sweep or scale before the path, got '{noun}'.",
        ("noun", noun));

    public static Diagnostic ModelUnknownOption(string option) => Diagnostic.Create(
        "cli.model.args.unknown-option", DiagnosticSeverity.Error,
        "model: unknown option '{option}'.", ("option", option));

    public static Diagnostic ModelFlagValue(string flag, string text, string expected) => Diagnostic.Create(
        "cli.model.flag-value", DiagnosticSeverity.Error,
        "model: {flag} expects {expected}, got '{text}'.", ("flag", flag), ("text", text), ("expected", expected));

    public static Diagnostic ModelFlagNotForNoun(string flag, string noun, string nouns) => Diagnostic.Create(
        "cli.model.flag-not-for-noun", DiagnosticSeverity.Error,
        "model {noun}: {flag} belongs to model {nouns}.", ("flag", flag), ("noun", noun), ("nouns", nouns));

    public static Diagnostic ModelPathRequired(string noun) => Diagnostic.Create(
        "cli.model.path-required", DiagnosticSeverity.Error,
        "model {noun}: name the document, e.g. circuitrf model {noun} fet.cmc.", ("noun", noun));

    public static Diagnostic ModelExtraPath(string noun, string path) => Diagnostic.Create(
        "cli.model.extra-path", DiagnosticSeverity.Error,
        "model {noun}: takes one document; '{path}' is a second.", ("noun", noun), ("path", path));

    public static Diagnostic ModelNotFound(string path) => Diagnostic.Create(
        "cli.model.not-found", DiagnosticSeverity.Error,
        "model: '{path}' does not exist.", ("path", path));

    /// <summary>A choice the window would ask for, refused naming the flag that answers it (R-mc13-4).</summary>
    public static Diagnostic ModelMissing(string noun, string flag, string why) => Diagnostic.Create(
        "cli.model.missing", DiagnosticSeverity.Error,
        "model {noun}: {why} ({flag}).", ("noun", noun), ("flag", flag), ("why", why));

    /// <summary>The Model Composer's own refusal, its sentence unchanged.</summary>
    public static Diagnostic ModelRefused(string noun, string message) => Diagnostic.Create(
        "cli.model.refused", DiagnosticSeverity.Error,
        "model {noun}: {message}", ("noun", noun), ("message", message));

    /// <summary>D16's exit 3: the run finished and a check failed.</summary>
    public static Diagnostic ModelCheckFailed(string noun, string what) => Diagnostic.Create(
        "cli.model.check-failed", DiagnosticSeverity.Warning,
        "model {noun}: {what}.", ("noun", noun), ("what", what));

    public static Diagnostic ModelCancelled() => Diagnostic.Create(
        "cli.model.cancelled", DiagnosticSeverity.Error,
        "model: cancelled — nothing was written.");

    // ── `yield corners` (brief-yield-6) ─────────────────────────────────────────

    /// <summary>A corners flag on a noun that does not take it.</summary>
    public static Diagnostic YieldCornerFlag(string flag, string takes) => Diagnostic.Create(
        "cli.yield.corner-flag", DiagnosticSeverity.Error,
        "yield: {flag} belongs to {takes}.", ("flag", flag), ("takes", takes));

    /// <summary><c>--write</c> on a netlist: the generated corners are lines its author adds (D12).</summary>
    public static Diagnostic YieldGenerateWriteNeedsSchematic(string path) => Diagnostic.Create(
        "cli.yield.generate-write-needs-schematic", DiagnosticSeverity.Error,
        "yield corners: --write appends to a schematic's tuning block, and '{path}' is a netlist. Add the printed corner lines to it instead.",
        ("path", path));

    public static Diagnostic YieldGenerateNamesTaken(string names) => Diagnostic.Create(
        "cli.yield.generate-names-taken", DiagnosticSeverity.Error,
        "yield corners: the design already has corners named {names}; nothing was written. Rename or remove those first.",
        ("names", names));
    // ── `plugin` (brief-plg-5) ──────────────────────────────────────────────────

    public static Diagnostic PluginUsage(string why) => Diagnostic.Create(
        "cli.plugin.usage", DiagnosticSeverity.Error, "plugin: {why}", ("why", why));

    public static Diagnostic PluginUnknownOption(string noun, string option, string takes) => Diagnostic.Create(
        "plugin.args.unknown-option", DiagnosticSeverity.Error,
        "plugin {noun} does not take '{option}'. It takes {takes}.", ("noun", noun), ("option", option), ("takes", takes));

    /// <summary>brief DOH-9 — a host call answered from the command line with a refusal: its own sentence.</summary>
    public static Diagnostic PluginHostRefused(string call, string sentence) => Diagnostic.Create(
        "cli.plugin.host-refused", DiagnosticSeverity.Error, "plugin host {call}: {sentence}", ("call", call), ("sentence", sentence));

    public static Diagnostic PluginNotFound(string id, string known) => Diagnostic.Create(
        "cli.plugin.not-found", DiagnosticSeverity.Error,
        "No plugin '{id}' is installed or linked here. {known}", ("id", id), ("known", known));

    /// <summary>A listed plugin that cannot run on this build and machine, and why.</summary>
    public static Diagnostic PluginUnavailable(string id, string why) => Diagnostic.Create(
        "cli.plugin.unavailable", DiagnosticSeverity.Error, "{id} cannot run here: {why}", ("id", id), ("why", why));

    /// <summary>
    /// Not yet allowed, or refused — written for an agent to relay: only the person can grant it, and only in the window.
    /// <c>decision</c> is <c>not-asked</c> or <c>denied</c>.
    /// </summary>
    public static Diagnostic PluginNotPermitted(string id, string name, string decision, string directory) => Diagnostic.Create(
        "plugin.permission.needs-user", DiagnosticSeverity.Error,
        decision == "denied"
            ? "{name} ({id}) is installed, and the person has refused it permission to run on this machine. Only they can " +
              "change that, in circuitRF's Settings ▸ Plugins; nothing else can grant it."
            : "{name} ({id}) is installed but the person has not allowed it to run on this machine. Only they can, in " +
              "circuitRF: open it from Tools ▸ Plugins, which asks, or allow it in Settings ▸ Plugins. Nothing else can " +
              "grant it — not the command line, not a tool call. Ask them to, then try again.",
        ("id", id), ("name", name), ("decision", decision), ("directory", directory));

    /// <summary>
    /// After <c>plugin install</c> (brief-plg-6 §5): installed, and not allowed — the same id as a refused run, at warning
    /// severity, so an agent relays it. An install never allows.
    /// </summary>
    public static Diagnostic PluginInstalledNeedsUser(string id, string name, string directory) => Diagnostic.Create(
        "plugin.permission.needs-user", DiagnosticSeverity.Warning,
        "{name} ({id}) is installed, and it will not run until the person allows it in circuitRF: Settings ▸ Plugins lists " +
        "it as installed outside circuitRF, or Tools ▸ Plugins asks when they open it. Nothing else can grant it — not the " +
        "command line, not a tool call.",
        ("id", id), ("name", name), ("directory", directory));

    /// <summary>An install, update, roll back or uninstall that did nothing, and why. Nothing is left half-done.</summary>
    public static Diagnostic PluginInstallRefused(string noun, string why) => Diagnostic.Create(
        "cli.plugin.install-refused", DiagnosticSeverity.Error, "plugin {noun}: {why}", ("noun", noun), ("why", why));

    public static Diagnostic PluginInstallCancelled(string noun) => Diagnostic.Create(
        "cli.plugin.install-cancelled", DiagnosticSeverity.Error, "plugin {noun}: cancelled; nothing was installed.", ("noun", noun));

    /// <summary><c>plugin allow</c>: there is no such noun, on purpose.</summary>
    public static Diagnostic PluginAllowOnlyInTheWindow() => Diagnostic.Create(
        "plugin.permission.window-only", DiagnosticSeverity.Error,
        "Permission to run a plugin is granted only in circuitRF itself — open the plugin from Tools ▸ Plugins, which " +
        "asks, or use Settings ▸ Plugins. A command line can only take it away: 'circuitRF plugin deny <id>'.");

    public static Diagnostic PluginDisabled(string reason) => Diagnostic.Create(
        "cli.plugin.disabled", DiagnosticSeverity.Error,
        "{reason} That overrides any plugin's permission, so nothing was run.", ("reason", reason));

    public static Diagnostic PluginPermissionNotRecorded(string id, string why) => Diagnostic.Create(
        "cli.plugin.permission-not-recorded", DiagnosticSeverity.Error,
        "The decision about {id} could not be recorded: {why}", ("id", id), ("why", why));

    /// <summary>A parameter that does not resolve, or a plugin with no headless form — refused before it is started.</summary>
    public static Diagnostic PluginRefused(string id, string why) => Diagnostic.Create(
        "cli.plugin.refused", DiagnosticSeverity.Error, "{id}: {why}", ("id", id), ("why", why));

    /// <summary>The plugin failed: exited, broke the protocol, ran past a deadline, would not start.</summary>
    public static Diagnostic PluginFailed(string id, string kind, string sentence) => Diagnostic.Create(
        "cli.plugin.failed", DiagnosticSeverity.Error, "{id}: {sentence}", ("id", id), ("kind", kind), ("sentence", sentence));

    /// <summary>One of the plugin's last stderr lines, under a failure.</summary>
    public static Diagnostic PluginStderr(string line) => Diagnostic.Create(
        "cli.plugin.stderr", DiagnosticSeverity.Info, "  {line}", ("line", line));

    /// <summary>One of the plugin's own messages, at its own severity.</summary>
    public static Diagnostic PluginMessage(string id, string severity, string text) => Diagnostic.Create(
        "cli.plugin.message",
        severity == "error" ? DiagnosticSeverity.Error : severity == "warning" ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
        "{id}: {text}", ("id", id), ("severity", severity), ("text", text));

    /// <summary>A view the reply carried that cannot be written as a file.</summary>
    public static Diagnostic PluginViewNotWritten(string view, string why) => Diagnostic.Create(
        "cli.plugin.view-not-written", DiagnosticSeverity.Warning,
        "The {view} view was not written: {why}", ("view", view), ("why", why));

    /// <summary><c>--place</c> into a workspace that already has the cell, with neither answer given.</summary>
    public static Diagnostic PluginCellExists(string cell, string workspace) => Diagnostic.Create(
        "cli.plugin.cell-exists", DiagnosticSeverity.Error,
        "Nothing was placed: {workspace} already has a cell {cell}. --replace writes over its views of the same kinds " +
        "(a restore point is taken first); --new-name <name> places it under another name.",
        ("cell", cell), ("workspace", workspace));

    /// <param name="before">How many cells of the same placement were written before this one was refused.</param>
    public static Diagnostic PluginPlacementRefused(string why, int before) => before == 0
        ? Diagnostic.Create("cli.plugin.placement-refused", DiagnosticSeverity.Error, "Nothing was placed: {why}", ("why", why))
        : Diagnostic.Create("cli.plugin.placement-stopped", DiagnosticSeverity.Error,
            "Placing stopped after {before} cells, which are in the workspace: {why}", ("before", before.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("why", why));

    public static Diagnostic PluginPlacedNothing(string id) => Diagnostic.Create(
        "cli.plugin.placed-nothing", DiagnosticSeverity.Error, "{id} placed nothing.", ("id", id));

    public static Diagnostic PluginCancelled() => Diagnostic.Create(
        "cli.plugin.cancelled", DiagnosticSeverity.Error, "plugin run: cancelled.");

    /// <summary><c>check</c> on a manifest: one field's refusal or note, as the manifest reader states it.</summary>
    public static Diagnostic CheckPluginManifest(string path, string field, string message, bool isError) => Diagnostic.Create(
        "check.plugin.manifest", isError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
        "{path}: {field}: {message}", ("path", path), ("field", field), ("message", message));

    /// <summary><c>check</c> on a plugin's own documentation: a page, a heading or a picture a reader would not find.</summary>
    public static Diagnostic CheckPluginDocs(string path, string message) => Diagnostic.Create(
        "check.plugin.docs", DiagnosticSeverity.Warning, "{path}: {message}", ("path", path), ("message", message));

    /// <summary><c>check</c> on a manifest that reads: what it is, and whether it can run here.</summary>
    public static Diagnostic CheckPluginSummary(string path, string id, string version, string kind, int parameters, int views) => Diagnostic.Create(
        "check.plugin.summary", DiagnosticSeverity.Info,
        "{path}: plugin {id} {version}, a {kind} plugin with {parameters} parameter(s) and {views} view(s).",
        ("path", path), ("id", id), ("version", version), ("kind", kind), ("parameters", parameters), ("views", views));

    public static Diagnostic CheckPluginCannotRunHere(string path, string why) => Diagnostic.Create(
        "check.plugin.cannot-run-here", DiagnosticSeverity.Info,
        "{path}: it cannot run on this machine: {why}", ("path", path), ("why", why));
}

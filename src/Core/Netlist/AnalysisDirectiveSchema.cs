using System.Linq;
namespace CircuitRF.Core.Netlist;

/// <summary>
/// One key an <c>analysis</c> directive may carry: what it is called in a <c>.cnl</c>, whether the
/// directive is incomplete without it, and what the reader falls back to when it is absent.
///
/// <para><b>The default is stated here as documentation, not as behaviour</b> — the reader's own
/// <c>GetValueOrDefault</c> calls remain the thing that applies it. Two copies of a default would
/// be a second place to change, and this table would go stale in exactly the way it exists to
/// prevent. What this table IS authoritative about is the key's NAME and whether it is required.</para>
/// </summary>
/// <param name="Name">The canonical <c>.cnl</c> spelling, as the reader reads it and the writer writes it.</param>
/// <param name="Required">
/// True when the directive cannot run without it. A required key absent is refused at PARSE time,
/// which is the whole point: the engine already refuses a missing <c>LoadTuner=</c>, but it does so
/// one key per run, after a process launch and an elaboration — see AUT-8 R-aut8-1.
/// </param>
/// <param name="Default">The reader's fallback when the key is absent, for the generated reference. Null when required.</param>
/// <param name="Summary">One line, for the generated reference page (AUT-10 R-aut10-1).</param>
/// <param name="Indexed">
/// True for a key written <c>Name[i]</c> — HB's per-tone <c>Tone[1]</c>/<c>ToneUnit[1]</c>. The base
/// name alone is then not a legal key unless it is separately listed (HB lists <c>Tone</c> too,
/// because the single-tone spelling is the ordinary one).
/// </param>
public sealed record AnalysisDirectiveKey(
    string  Name,
    bool    Required = false,
    string? Default  = null,
    string  Summary  = "",
    bool    Indexed  = false);

/// <summary>
/// One <c>analysis type=</c> token and the complete set of keys its directive may carry.
///
/// <para><b>This is the registry the reader validates against, not a document about it.</b>
/// <see cref="CnlReader"/> refuses an unknown type token and an unknown key by consulting this
/// table, so a key that is not here is refused rather than accepted-and-discarded, and a key that
/// is here but that no parser reads is caught by <c>NetlistContractTests</c>. There is no third
/// category — which is the failure mode AUT-8 exists to remove.</para>
/// </summary>
/// <param name="Type">The canonical token, exactly as <c>type=</c> must be written for the reader to be unambiguous.</param>
/// <param name="TypeAliases">
/// Other spellings accepted for <c>type=</c>. These are the <c>.csch</c> serialisation's own tags
/// ("sp", "hb", "sweep", "lp", "lpp") — the two serialisations of one concept diverging is what
/// cost an out-of-process client eight guesses to find <c>loadpull_pursuit</c> (AUT-8 R-aut8-2).
/// </param>
/// <param name="Keys">Every key legal on the directive, in the order the reference page should list them.</param>
/// <param name="BareWords">Bare keywords (no <c>=</c>) the directive accepts, beyond a trailing unit token.</param>
/// <param name="RequiredOneOf">
/// Groups where exactly one member must be present. HB needs a tone, but a multi-tone HB spells it
/// <c>Tone[1]</c> and never writes a bare <c>Tone=</c>; a parametric sweep needs either an explicit
/// <c>Values=</c> list or a <c>Start=</c>/<c>Stop=</c> range. Neither is expressible as a per-key flag.
/// </param>
public sealed record AnalysisDirectiveSpec(
    string                              Type,
    IReadOnlyList<string>               TypeAliases,
    IReadOnlyList<AnalysisDirectiveKey> Keys,
    IReadOnlyList<string>               BareWords     = null!,
    IReadOnlyList<string[]>             RequiredOneOf = null!)
{
    public IReadOnlyList<string>   BareWords     { get; init; } = BareWords     ?? [];
    public IReadOnlyList<string[]> RequiredOneOf { get; init; } = RequiredOneOf ?? [];
}

/// <summary>
/// What the <c>.cnl</c> reader understands on an <c>analysis</c> line — every legal <c>type=</c>
/// token and, for each, every legal key.
///
/// <para><b>Why this exists (AUT-8 §R-aut8-1/2/3).</b> The reader used to collect a directive's
/// <c>key=value</c> pairs into a dictionary and read the ones it knew. A key it did not know was
/// accepted and discarded in silence: <c>check</c> was clean, <c>explain</c> was clean, and the run
/// then failed one missing key at a time — or, worse, did not fail. <c>Unit=GHz</c> on a
/// <c>sparam</c> directive was discarded and the sweep ran in Hz, producing a completely plausible
/// flat S11 nine orders of magnitude from the band that was asked for. Refusing what the reader does
/// not understand converts each of those into one line of output.</para>
///
/// <para><b>Aliases are computed, not tabulated</b> — see <see cref="Canonicalise"/>. The schematic's
/// own key names are these names with an <c>Lp</c>/<c>Lpp</c>/<c>Psa</c> prefix and an
/// <c>Expr</c>/<c>Name</c>/<c>Path</c> suffix, so the rule that maps one to the other is three
/// string operations and cannot fall out of step the way a hand-written table of ~60 pairs would.</para>
/// </summary>
public static partial class AnalysisDirectiveSchema
{
    /// <summary>Keys legal on every directive regardless of type.</summary>
    private static readonly AnalysisDirectiveKey[] _universal =
    [
        new("type",    Required: true,  Summary: "The analysis kind. One of the tokens this page lists."),
        new("enabled", Default: "true", Summary: "false skips the analysis at run time without deleting it."),
        new("model",   Default: "circuit", Summary: "circuit runs on the circuit models; em runs on the EM result of the schematic's own layout at the variables' values, and switches every EM-capable cell instance to EM. A fields analysis already reads an EM result, so em there switches only those instances."),
        new("emSetup", Summary: "The EM view that solves a model=em analysis when the cell has several: a .cem (a path relative to the netlist, or its name), or a driven setup embedded in the cell's 3D view as <view>#<setup> (C1#Driven1; a path to the .c3d before the # from a netlist that is not the cell's). Palace, EMerge or openEMS, as that setup says."),
    ];

    /// <summary>The loadpull noise keys (brief NZ-6), on loadpull and loadpull_pursuit alike. Declared before
    /// <see cref="_specs"/>, which reads it while it is being initialised.</summary>
    private static readonly AnalysisDirectiveKey[] _loadpullNoise =
    [
        new("Noise",      Default: "no",  Summary: "yes adds NF [gridPoint, pinStep] (dB, SSB) beside Pout, Gt and PAE: harmonic-balance noise read at every converged rung of each grid point's drive ladder, the compression rung included, on that rung's own large-signal waveform, so the contour plot draws NF at any drive. The source tuner's termination is at T0 = 290 K; the tuners are otherwise noiseless, like ports. Costs about one Newton iteration per rung. A pursuit reads it on its follow-on loadpull only."),
        new("NoiseFreq",  Default: "",    Summary: "The output frequency the noise is read at. Absent = 1 % above the tone: a small signal beside the drive (an LNA under drive). The tone itself is not a reading - under drive, noise close to the carrier is baseband noise carried up by the drive, and depends on how close. A stated frequency where a sideband and the negative of another coincide - the tone, or any half-multiple of it - is read 1e-6 of the tone above it, and the run says so."),
        new("NoiseFreqUnit", Default: "Hz", Summary: "Unit for NoiseFreq."),
        new("NoiseIn",    Default: "",    Summary: "The termination the noise figure is referred to. Absent = the source tuner; else a Tuner's instance name, or the Num of a top-level Port, Term or P1Tone."),
        new("NoiseOut",   Default: "",    Summary: "The termination the output noise is read at. Absent = the load tuner; else a Tuner's instance name or a port Num."),
        new("NoiseSideband", Default: "0",Summary: "The input sideband carrying the signal: the input frequency is NoiseFreq + k*Tone. 0 for an amplifier."),
    ];

    private static readonly AnalysisDirectiveSpec[] _specs =
    [
        new("dc", ["operating_point", "op"],
        [
            // DcAnalysis carries nothing but its name and its solver — the bias point is a property of the circuit,
            // not of the directive. Listing no other keys is the honest statement of that, and it is what
            // makes `type=dc Start=0` a refusal rather than a silently ignored line.
            new("Solver", Default: "native", Summary: "native (circuitRF's own engine), ngspice (.op) or vacask (the bench written as a deck and run there)."),
            new("SnpAs", Default: "", Summary: "External solver only: what stands for each S-parameter block (an SnP, or an EM cell run from its result). file (the default on ngspice): ngspice reads the block's own file, as it is; it makes no noise. snp2le (the default on VACASK): the snp2le plugin's model of its file, converted once and kept under the workspace's results. fit: circuitRF's own rational fit, which makes no noise. refuse: the run is refused, naming the blocks."),
        ]),

        new("sparam", ["sp", "s_param", "sparameter", "s_parameters"],
        [
            new("start",     Required: true,  Summary: "First frequency. Bare number in Hz unless a unit follows or Unit=/startUnit= is given."),
            new("stop",      Required: true,  Summary: "Last frequency, same spelling rules as start."),
            new("step",      Default: "1e8",  Summary: "Step size. Mutually exclusive with npts; npts wins when both are given."),
            new("npts",                       Summary: "Point count. Selects the point-count sweep mode."),
            new("Unit",                       Summary: "Sets startUnit, stopUnit and stepUnit at once. Any one of those given individually overrides it."),
            new("startUnit", Default: "Hz",   Summary: "Unit for start, when it is not written inline."),
            new("stopUnit",  Default: "Hz",   Summary: "Unit for stop."),
            new("stepUnit",  Default: "Hz",   Summary: "Unit for step."),
            new("log",       Default: "false",Summary: "Logarithmic spacing. Also accepted as the bare word 'log'."),
            new("MarginThreshold", Default: "-15", Summary: "WSProbe stability margin, in dB, below which the run reports a probe as worth looking at. 'none' disables the report."),
            new("NDF", Default: "no", Summary: "yes emits the normalized determinant function over the sweep, and with it the right-half-plane pole count of the whole network. Refuses, naming the instance, on any device circuitRF cannot render passive."),
            new("PassiveVars", Summary: "Global variables the passive (Delta-0) assembly re-elaborates at 0 — how an SDD declares which of its terms is the controlled source. Comma- or space-separated."),
            new("PassiveParams", Summary: "Instance parameters, spelled <instance>.<parameter>, that the passive assembly re-elaborates at 0 — the only route into a compiled or external model."),
            new("Noise", Default: "no", Summary: "yes adds small-signal noise: the noise-wave correlation Cs (W/Hz) of the outgoing waves with every port in its own noiseless Z0, and for a two-port NF and NFmin (dB, at T0 = 290 K), Fn and Fmin (the same, linear), Te and Tmin (K), Rn (ohm), Sopt (on Re Z0 of port 1) and Zopt (ohm). Passive parts are thermal at their own temperature (Temp, Dtemp, else the ambient); a part with no noise model is noiseless and named in a warning, and a part with its own Noise=no is noiseless and not warned about. A two-port also gets NFc [freq, part] (each part's share of F - 1, so F - 1 is their sum) and NFpct (the same as a percentage of F - 1), the part axis labelled by instance path. Needs every port Z0 with a positive real part."),
            new("NoiseContrib", Default: "no", Summary: "yes adds NCs [freq, part, i, j] (W/Hz) to a Noise=yes run: each noisy part's share of Cs, labelled by instance path (a Mutual and its inductors are one entry, joined by '+'); the shares sum to Cs. Its size is parts x frequencies x ports^2 complex values, which explain --analysis states."),
            new("Solver", Default: "native", Summary: "native (circuitRF's own engine), ngspice (.sp) or vacask (acsp): the bench written as a deck and run there."),
            new("SnpAs", Default: "", Summary: "External solver only: what stands for each S-parameter block (an SnP, or an EM cell run from its result). file (the default on ngspice): ngspice reads the block's own file, as it is; it makes no noise. snp2le (the default on VACASK): the snp2le plugin's model of its file, converted once and kept under the workspace's results. fit: circuitRF's own rational fit, which makes no noise. refuse: the run is refused, naming the blocks."),
        ], BareWords: ["log"]),

        // brief VCK-4 — the native AC analysis (docs/design/vacask-and-snp2le.md §3); the frequency keys are sparam's own
        new("ac", ["ac_analysis", "small_signal"],
        [
            new("start",     Required: true,  Summary: "First frequency. Bare number in Hz unless a unit follows or Unit=/startUnit= is given."),
            new("stop",      Required: true,  Summary: "Last frequency, same spelling rules as start."),
            new("Points",                     Summary: "Point count (spaced linearly, or logarithmically with log). Wins over step."),
            new("step",      Default: "1e8",  Summary: "Step size of a linear sweep, used when Points is absent."),
            new("Unit",                       Summary: "Sets startUnit, stopUnit and stepUnit at once. Any one of those given individually overrides it."),
            new("startUnit", Default: "Hz",   Summary: "Unit for start, when it is not written inline."),
            new("stopUnit",  Default: "Hz",   Summary: "Unit for stop."),
            new("stepUnit",  Default: "Hz",   Summary: "Unit for step."),
            new("log",       Default: "no",   Summary: "yes (or the bare word log) spaces the points logarithmically; Log=no is linear."),
            new("Solver", Default: "native", Summary: "native (circuitRF's own engine: the DC operating point, then the linear solve with every source's AcMag/AcPhase as the excitation), ngspice (.ac) or vacask (ac)."),
            new("SnpAs", Default: "", Summary: "External solver only: what stands for each S-parameter block (an SnP, or an EM cell run from its result). file (the default on ngspice): ngspice reads the block's own file, as it is; it makes no noise. snp2le (the default on VACASK): the snp2le plugin's model of its file, converted once and kept under the workspace's results. fit: circuitRF's own rational fit, which makes no noise. refuse: the run is refused, naming the blocks."),
        ], BareWords: ["log"]),

        new("env", ["envelope", "circuit_envelope"],
        [
            new("Stop",      Default: "100e-6",  Summary: "Simulated time after the start point (s)."),
            new("Step",      Default: "auto",    Summary: "Envelope time step (s), or auto: the signal rate times the Accuracy oversampling."),
            new("Accuracy",  Default: "standard",Summary: "draft (1x the signal rate), standard (4x) or fine (8x), finer for a carrier off the envelope's centre. 1x reads ACPR2 ~0.4 dB and bias-node memory poorly; 4x is converged on measured cases."),
            new("MaxHarm",   Default: "5",       Summary: "Highest harmonic of the fundamental carried by every envelope step."),
            new("Envelope",  Default: "auto",    Summary: "auto: the faster of the other two that holds the signal, single in most cases. single: one envelope around Fc spanning every carrier and their IM3 - the step shrinks with the spacing; IM5 between carriers far apart can be several dB off. lattice: carriers farther apart than 3x their bandwidth each get their own fundamental, and so does a P1Tone off the carriers' frequencies (an LO); a P1Tone within 3x a carrier's bandwidth but off its frequency is refused."),
            new("MaxMixOrder", Default: "7",     Summary: "Mixing order kept when widely spaced carriers get their own fundamentals (|k1|+|k2| <= order). 7 converges IM5; at 5, IM5 sits on the truncation edge (measured 0.5-1 dB off)."),
            new("Probes",    Default: "",        Summary: "DEPRECATED. A run records every labeled net's voltage and every IProbe's power; the nodes listed here join the recorded voltages, with a note."),
            new("Zmeas",     Default: "50",      Summary: "DEPRECATED. A run reports voltages at labeled nets and power at IProbes; any value other than 50 earns a warning. Place an IProbe in series with a load to measure the power into it."),
            new("Segments",  Default: "auto",    Summary: "Parallel-in-time segments: auto (one per core, none shorter than 4x the warm-up; one when the circuit's memory is too long to warm up in parallel) or a count; 1 runs sequentially."),
            new("Warmup",    Default: "auto",    Summary: "Warm-up simulated and discarded before each segment (s), or auto: 5 us, or with Segments auto five of the circuit's slowest time constants (a trap, thermal pole or the linear network's slowest pole) when longer."),
            new("Start",     Default: "0",       Summary: "Signal-record time of t = 0 (s)."),
            new("Tol",       Default: "1e-6",    Summary: "Newton residual tolerance per envelope step (A), at most 1e-4 of the run's RF excitation at its RMS drive, so a small signal is solved as closely as a large one."),
            new("SaveWaveforms", Default: "yes", Summary: "yes keeps the probe envelopes as a time cube; no keeps the measurements only."),
            new("Noise",     Default: "no",      Summary: "yes injects thermal noise: every part the S-parameter noise analysis makes noisy (passive parts at their own temperature, S-parameter blocks with noise data, system amplifiers with NF=), and a Mixer's NF= as a source at its RF port, adds a seeded white Gaussian current on its nodes at every step of every harmonic band, with the part's noise correlation at the band's centre. The PSD then shows the noise floor and ACLR includes it. Nonlinear devices' own noise is not injected (they are named in a warning), and sources and ports are noiseless unless a source says Noise=yes."),
            new("Seed",      Default: "1",       Summary: "The seed of every random draw: thermal noise and every source's PhaseNoise mask. The same seed gives the same draws on every platform and in every segment split."),
            new("SeedPerPoint", Default: "no",   Summary: "yes gives each point of a parametric sweep its own seed. By default every point draws the same noise, so a swept result's differences are the circuit's."),
            new("EvmSplit",  Default: "no",      Summary: "yes runs the record a second time with Noise and every PhaseNoise mask off: each carrier's error then splits into distortion and noise (EVMdist_pct / EVMnoise_pct, FSKerrDist_pct / FSKerrNoise_pct, CSSerrDist_pct / CSSerrNoise_pct), and SNR_dB (in-channel signal over the noise the first run added) is written. Twice the run time. Only with Noise=yes or a PhaseNoise mask; otherwise the run says so and runs once."),
            new("Equalizer", Default: "none",    Summary: "How every probe's carriers are read at the far end. none: one complex gain over the record (a circuit's ripple is EVM; the frequency offset is reported, not removed). genie: the frequency offset removed, then OFDM per subcarrier from the response of the received against the played record (single carrier: an MMSE equalizer from it), an upper bound. pilot: the offset removed, then OFDM from a pilot comb only (Pilots=), EVM on the other elements; single carrier an FIR of Taps= taps trained on the first Training= symbols. Every mode adds CFO_Hz, CFOdrift_Hzps, SER, BER, BitErrors, Bits, BERlo/BERhi (exact 95 %), BERest (estimated, Gaussian) and SINR_dB per element."),
            new("Pilots",    Default: "6,4",     Summary: "Equalizer=pilot on OFDM: the comb, subcarriers,symbols (every 6th subcarrier of every 4th symbol); one number is every symbol."),
            new("Taps",      Default: "11",      Summary: "Equalizer=pilot on a single carrier: the symbol-spaced FIR's taps (odd)."),
            new("Training",  Default: "64",      Summary: "Equalizer=pilot on a single carrier: the symbols the FIR is trained on; EVM and errors are read on the rest."),
        ]),

        // brief-trn-1 — the transient analysis (docs/design/transient.md §3)
        new("tran", ["transient"],
        [
            new("Stop",         Required: true,  Summary: "End time (s)."),
            new("Step",         Default: "Stop/1000", Summary: "Output grid spacing (s): every result is reported on a uniform grid from Start to Stop at this step. Also the largest step unless MaxStep says otherwise."),
            new("Start",        Default: "0",    Summary: "First reported time (s); the run still starts at 0."),
            new("MaxStep",      Default: "auto", Summary: "Largest accepted step (s), or auto: the smaller of Step and 1/(20 f) for the highest frequency any source carries."),
            new("Method",       Default: "trap", Summary: "trap (trapezoidal: second order, no numerical damping) or gear2 (second-order backward difference: damps ringing). Either takes two backward-Euler steps at the start and after every source corner."),
            new("RelTol",       Default: "1e-3", Summary: "Relative tolerance on Newton updates and on each step's local error estimate."),
            new("VTol",         Default: "1e-6", Summary: "Absolute voltage tolerance (V)."),
            new("ITol",         Default: "1e-12",Summary: "Absolute current tolerance (A)."),
            new("InitialState", Default: "op",   Summary: "op: start from the DC operating point, with every IC net held during the solve and released at t = 0. zero: every unknown starts at 0 except the IC nets, with no DC solve."),
            new("IC",           Default: "",     Summary: "Net voltages held during the operating-point solve, comma-separated: IC=\"out=0, bias=1.2\"."),
            new("Solver",       Default: "native", Summary: "native (circuitRF's transient engine), ngspice or vacask."),
            new("SnpAs", Default: "snp2le", Summary: "External solver only: what stands for each S-parameter block (an SnP, or an EM cell run from its result). snp2le: the snp2le plugin's model of its file, converted once and kept under the workspace's results. fit: circuitRF's own rational fit, which makes no noise. refuse: the run is refused, naming the blocks."),
            new("SaveSteps",    Default: "no",   Summary: "yes adds the engine's own accepted steps (Steps.time, Steps.V) beside the output grid."),
            new("MaxSteps",     Default: CircuitRF.Core.Design.TransientAnalysis.MaxStepsDefault, Summary: "A refusal before the run when Stop/MaxStep exceeds it."),
            new("SpiceOptions", Default: "",     Summary: "ngspice only: written verbatim as one .options line."),
            new("SpiceLines",   Default: "refuse", Summary: "ngspice only: rlgc writes lines as ngspice's lossy lines fitted at SpiceLineFreq, each with its error reported."),
            new("SpiceLineFreq",Default: "auto", Summary: "ngspice only: the frequency rlgc lines match circuitRF's model at; auto is the highest source frequency."),
            new("SpiceFit",     Default: "no",   Summary: "ngspice and VACASK: yes writes frequency-defined elements (a filter, a bend, a lossy line) as circuitRF's own fit, labelled. An S-parameter block follows SnpAs, and SpiceFit=yes with no SnpAs is SnpAs=fit."),
            new("Noise",        Default: "no",   Summary: "VACASK only: yes injects the devices' own noise in the time domain. Refused with native and ngspice."),
            new("NoiseFMax",    Default: "",     Summary: "VACASK only, with Noise=yes: the highest frequency of the generated noise; blank is the highest frequency the output grid resolves."),
            new("NoiseSeed",    Default: "0",    Summary: "VACASK only, with Noise=yes: the random seed; the same seed repeats the record."),
            new("Store",        Default: "auto", Summary: "auto, baseband or rf. baseband keeps the envelopes about a MOD_Source's Fc at the signal's rate and measures them as the envelope analysis does (PSD, ACLR, EVM); rf keeps every output point. auto is baseband when the bench has a MOD_Source."),
            new("StoreHarm",    Default: "3",    Summary: "Baseband storage: the harmonics of Fc kept, 0 to this."),
            new("MeasureFrom",  Default: "auto", Summary: "Baseband storage: where the measurements start (s); auto is after the largest MOD_Source Ramp."),
        ]),

        // docs/design/dpd.md §7 — digital predistortion around an envelope analysis; the keys are DpdAnalysis.Keys
        new("dpd", ["predistortion"],
            [.. CircuitRF.Core.Design.DpdAnalysis.Keys.Select(k => new AnalysisDirectiveKey(k.Name, Default: k.Default, Summary: k.Summary))]),

        new("hb", ["harmonic_balance", "harmonicbalance"],
        [
            new("Tone",                       Summary: "Fundamental frequency expression. Single-tone spelling; a multi-tone run writes Tone[1], Tone[2], …"),
            new("ToneUnit",   Default: "Hz",  Summary: "Unit for Tone."),
            new("Tone",       Indexed: true,  Summary: "Tone[i] — the i-th tone of a multi-tone run, 1-based and contiguous."),
            new("ToneUnit",   Indexed: true,  Summary: "ToneUnit[i] — unit for Tone[i]. Default Hz."),
            new("NumFreqs",   Default: "1",   Summary: "Number of independent tones."),
            new("MaxMixOrder",Default: "5",   Summary: "Highest mixing order retained in a multi-tone spectrum."),
            new("MaxHarm",    Default: "7",   Summary: "Highest harmonic of each tone."),
            new("FFTOverSample", Default: "1",Summary: "Oversampling factor for the time-domain transform."),
            new("Tol",        Default: "1e-6",Summary: "Newton convergence tolerance."),
            new("DriveStepping", Default: "IfNecessary", Summary: "Drive-ladder policy: Always | IfNecessary | Never."),
            new("GuardHarmonic", Default: "0",Summary: "Extra harmonics carried above MaxHarm as an aliasing guard."),
            new("Lambda",     Default: "1",   Summary: "Newton damping factor."),
            new("MaxIter",    Default: "100", Summary: "Newton iteration cap."),
            new("VRelTol",    Default: "1e-3", Summary: "Relative tolerance of the Newton voltage-update test: a solve is converged when its residual is under Tol AND its last update is under VRelTol times each node's largest phasor plus 1 uV. 0 turns the test off, leaving Tol alone."),
            new("Sweep",                      Summary: "DEPRECATED and ignored by the engine. Wrap the analysis in a parametric_sweep instead."),
            new("ThermalDevices",             Summary: "Closes the electrothermal loop: the instance paths heated by each other's dissipation, in Rth's order (\"X1 X2\"; nested X1.Q1 allowed). With an Rth file, device=source pairs (\"X1=F1 X2=F2\"). Absent means no loop. Single-tone only. Adds DeviceTemp (°C) and DevicePdiss (W) on the axis device, ThermalIter and ThermalResidual (K)."),
            new("Rth",                        Summary: "The thermal-resistance matrix in °C/W, rows separated by ';' (\"52.9 20.5; 20.5 53.2\"; one number per device is a diagonal), or a thermal result's .npy, whose Rth cube is read by source name and divided by its Rth:Symmetry. Required with ThermalDevices."),
            new("ThermalTol", Default: "0.1", Summary: "The loop has converged when no device's temperature moves by more than this many K."),
            new("ThermalMaxIter", Default: "20", Summary: "Most outer (thermal) iterations; each is one harmonic-balance solve."),
            new("ThermalDamping", Default: "1", Summary: "Relaxation factor in (0, 1]: each iteration moves the temperatures this fraction of the way to the new estimate."),
            new("MarginThreshold", Default: "-15", Summary: "WSProbe stability margin, in dB, below which the run reports a probe as worth looking at. 'none' disables the report. Read over the small-signal sweep of a probed HB run."),
            new("SSStart",                    Summary: "First probe (tickle) frequency of the small-signal sweep around the converged HB operating point. Absent means no small-signal solve at all."),
            new("SSStop",                     Summary: "Last probe frequency, same spelling rules as SSStart."),
            new("SSStep",                     Summary: "Probe-frequency step size. Mutually exclusive with SSNpts; SSNpts wins when both are given."),
            new("SSNpts",                     Summary: "Probe-frequency point count. Selects the point-count sweep mode."),
            new("SSUnit",     Default: "Hz",  Summary: "Unit for SSStart, SSStop and SSStep alike."),
            new("SSLog",      Default: "false", Summary: "Logarithmic probe-frequency spacing."),
            new("SSMaxHarm",                  Summary: "Sideband order K_ss retained in the conversion matrix. Defaults to MaxHarm; a lower value is reported in the run summary."),
            new("Noise",      Default: "no",  Summary: "yes adds noise over the small-signal sweep, whose frequencies are the OUTPUT frequencies (needs SSStart/SSStop and SSNpts or SSStep): NF and Fn (SSB, dB and linear), Te (K, SSB), Nout (W/Hz, the outgoing wave at NoiseOut with NoiseIn's termination at T0 = 290 K), Gc (dB, the transducer gain from the input sideband to the output: F = Nout/(kT0*Gc)), NFsb [ssfreq, sideband] (%, the share of output noise arriving through each input sideband from the stationary sources - the input termination, passive parts, a Mixer's NF; a nonlinear device's correlated noise is not split by sideband, so NFsb sums to 100 % less the devices' share), and NFdsb/Fndsb when the input and output frequencies differ. Passive parts are thermal at their own temperature at every sideband; a nonlinear device's noise is evaluated at every sample of its large-signal waveform, so it is correlated between sidebands; a Mixer's NF is a stationary source at its RF port. Ports other than NoiseIn are noiseless terminations."),
            new("NoiseIn",    Default: "1",   Summary: "The port (Num of a top-level Port, Term or P1Tone) whose termination the noise figure is referred to."),
            new("NoiseOut",   Default: "2",   Summary: "The port the output noise is read at."),
            new("NoiseSideband", Default: "0",Summary: "The input sideband carrying the signal: the input frequency is f_out + k*f0. 0 for an amplifier; +1 for f_IF = f_RF - f_LO; -1 for f_IF = f_LO - f_RF. A multi-tone run takes one integer per tone, comma-separated (k1,k2). The image is the negated sideband. explain prints the input frequency at the first and last output point."),
            new("NoiseContrib", Default: "no",Summary: "yes adds NFc [ssfreq, part] (each part's share of F - 1, SSB; the input termination's other sidebands are one entry, so F - 1 is their sum) and NFpct (the same as a percentage of F - 1) to a Noise=yes run."),
            new("InitialGuess", Default: "dc", Summary: "Where the Newton starts: dc (the DC point, the drive stepped up as DriveStepping says), transient (the last period of a native transient run from rest at full drive, no drive stepping; one tone, or tones on a common fundamental) or fallback (dc, then the transient seed if that does not converge). In a parametric sweep only the first point and a point that fails are seeded. Adds Seed.Periods, Seed.Settled, Seed.HbIterations and Seed.ScaledElements."),
            new("SeedTol",    Default: "1e-3", Summary: "The seed runs until consecutive periods of every interface waveform agree within this, relative to its peak, with the change still to come (extrapolated from how fast it shrinks) included."),
            new("SeedPeriods",Default: "auto", Summary: "auto runs the seed until it settles, at most 200 periods; a number runs that many."),
            new("SeedFastBias",Default: "yes", Summary: "yes scales each RF choke whose |X| is more than 50x the impedance it sees at the fundamental (at the DC point), and each block whose |X| is less than 1/50 of it, in the seed run only, to exactly 50x (1/50), so it settles in about eight periods. Harmonic balance solves the unscaled circuit."),
            new("SParams",    Default: "no",  Summary: "yes adds S [ssfreq, i, j] and Z0 [port]: the ports' S-parameters under drive at each small-signal frequency (needs SSStart/SSStop), each port referred to the termination it presents there, every other port and sideband terminated as the run terminates it. K(), mu() and the other two-port metrics read it. Offset the grid from f0: at f0 the answer depends on the small wave's phase and is NaN."),
            new("Solver",     Default: "native", Summary: "native (circuitRF's harmonic balance) or vacask (the bench written as a deck and solved by VACASK's hb or, with Method=shooting, its pss)."),
            new("SnpAs", Default: "snp2le", Summary: "External solver only: what stands for each S-parameter block (an SnP, or an EM cell run from its result). snp2le: the snp2le plugin's model of its file, converted once and kept under the workspace's results. fit: circuitRF's own rational fit, which makes no noise. refuse: the run is refused, naming the blocks."),
            new("Method",     Default: "",       Summary: "VACASK only: hb (the default) or shooting, the periodic steady state found by integrating one period in time, which suits hard-switching circuits. Refused with Solver=native."),
            new("TStab",      Default: "",       Summary: "VACASK, Method=shooting: the stabilisation transient's length, s. Blank is ten periods of the fundamental. Refused with Solver=native."),
        ], RequiredOneOf: [["Tone", "Tone[1]"]]),

        new("loadpull", ["lp"],
        [
            new("Tone",       Required: true, Summary: "Fundamental frequency expression."),
            new("ToneUnit",   Default: "Hz",  Summary: "Unit for Tone."),
            new("LoadTuner",  Required: true, Summary: "Instance name of the load Tuner in this design."),
            new("SourceTuner",Required: true, Summary: "Instance name of the source Tuner in this design."),
            new("Grid",       Required: true, Summary: "Path to the .gam termination grid, relative to the netlist, or the grid itself: rect(R=2:0.5:6,X=-4:0.5:4) in ohms, start:step:stop, or smith(Z0=5,C=4+j*1,R=0.6,N=13), a lattice of reflections round C."),
            new("MaxHarm",    Default: "5",   Summary: "Highest harmonic."),
            new("Sweep",      Default: "Load",Summary: "Which tuner the grid sweeps: Load | Source."),
            new("TuneHarm",   Default: "1",   Summary: "Harmonic the grid tunes."),
            new("Compression",Default: "3",   Summary: "Gain compression in dB that defines the reported operating point."),
            new("GainType",   Default: "Gt",  Summary: "Gt (transducer) or Gp (power)."),
            new("PinStart",   Default: "-20", Summary: "First drive level, dBm."),
            new("PinStep",    Default: "1",   Summary: "Drive ladder step, dB."),
            new("PinMax",     Default: "10",  Summary: "Highest drive level, dBm."),
            new("Tickle",     Default: "-50", Summary: "Small-signal probe level, dBm, or 'off'."),
            new("MaxIter",    Default: "100", Summary: "Newton iteration cap."),
            new("FFTOverSample", Default: "1",Summary: "Oversampling factor."),
            new("Tol",        Default: "1e-6",Summary: "Newton convergence tolerance."),
            new("DriveStepping", Default: "IfNecessary", Summary: "Drive-ladder policy."),
            new("GuardHarmonic", Default: "0",Summary: "Aliasing guard harmonics."),
            new("ContinuityMargin", Default: "3", Summary: "dB margin the continuity gate allows between adjacent grid points."),
            new("Workers",    Default: "0",   Summary: "Loads solved at once: 0 = one per core, 1 = serial, n = at most n. Same result at any value."),
            new("ToneSpacing",                Summary: "Two-tone run: the spacing between the tones, which sit at Tone -/+ ToneSpacing/2. PinStart, PinStep, PinMax and Tickle are then per tone; Pout, Gt and PAE sum both carriers; IM3L_dBc, IM3U_dBc, IM3L_dBm, IM3U_dBm and OIP3_dBm are added. Absent or 0 is the single-tone run."),
            new("ToneSpacingUnit", Default: "Hz", Summary: "Unit for ToneSpacing."),
            new("MaxMixOrder",Default: "5",   Summary: "Two-tone run: highest mixing order retained (|k1|+|k2| <= order); 3 or more."),
            .. _loadpullNoise,
        ]),

        new("loadpull_pursuit", ["lpp", "loadpullpursuit", "pursuit"],
        [
            new("Tone",       Required: true, Summary: "Fundamental frequency expression."),
            new("ToneUnit",   Default: "Hz",  Summary: "Unit for Tone."),
            new("LoadTuner",  Required: true, Summary: "Instance name of the load Tuner in this design."),
            new("SourceTuner",Required: true, Summary: "Instance name of the source Tuner in this design."),
            new("MaxHarm",    Default: "5",   Summary: "Highest harmonic."),
            new("Sweep",      Default: "Load",Summary: "Which tuner the pursuit moves: Load | Source."),
            new("TuneHarm",   Default: "1",   Summary: "Harmonic the pursuit tunes."),
            new("Compression",Default: "3",   Summary: "Gain compression in dB defining the operating point."),
            new("GainType",   Default: "Gt",  Summary: "Gt (transducer) or Gp (power)."),
            new("PinStart",   Default: "-20", Summary: "First drive level, dBm."),
            new("PinStep",    Default: "1",   Summary: "Drive ladder step, dB."),
            new("PinMax",     Default: "10",  Summary: "Highest drive level, dBm."),
            new("Tickle",     Default: "-50", Summary: "Small-signal probe level, dBm, or 'off'."),
            new("MaxIter",    Default: "100", Summary: "Newton iteration cap."),
            new("FFTOverSample", Default: "1",Summary: "Oversampling factor."),
            new("Tol",        Default: "1e-6",Summary: "Newton convergence tolerance."),
            new("DriveStepping", Default: "IfNecessary", Summary: "Drive-ladder policy."),
            new("GuardHarmonic", Default: "0",Summary: "Aliasing guard harmonics."),
            new("ContinuityMargin", Default: "3", Summary: "dB margin the continuity gate allows."),
            new("Workers",    Default: "0",   Summary: "Loads the follow-on loadpull solves at once: 0 = one per core, 1 = serial, n = at most n."),
            new("EffType",    Default: "DE",  Summary: "Efficiency the pursuit maximises: DE | PAE."),
            new("ZsourceOBO", Default: "5",   Summary: "Output back-off, dB, at which the source impedance is recommended."),
            new("SearchMethod", Default: "SteepestAscent", Summary: "SteepestAscent | IteratedQuadratic."),
            new("Zstart",     Default: "50",  Summary: "The impedance the search starts at, ohms, real or complex: 2+j*5. Near the expected load finds it in fewer steps."),
            new("OutputGrid",                 Summary: "Path to write the recommended-termination .gam. Absent = write no file; the pursuit still runs."),
            new("VSWR1",      Default: "1.5", Summary: "First recommended-termination VSWR circle."),
            new("VSWR1_resolution", Default: "4", Summary: "Points on the VSWR1 circle."),
            new("VSWR2",      Default: "3",   Summary: "Second VSWR circle."),
            new("VSWR2_resolution", Default: "4", Summary: "Points on the VSWR2 circle."),
            new("keepNonconvergingPoints", Default: "false", Summary: "Keep points the HB solve did not converge on."),
            new("nonconvergentVSWR", Default: "1.05", Summary: "VSWR circle used to replace a non-converging point."),
            new("CreateLoadpullResult", Default: "true", Summary: "Also produce the loadpull result cubes the Data Display reads."),
            new("LoadpullResultZsource", Default: "MXE", Summary: "Source impedance the loadpull result is computed at: MXE | MXP | None."),
            .. _loadpullNoise,
        ]),

        new("parametric_sweep", ["sweep", "parametricsweep", "param_sweep"],
        [
            new("Var",   Required: true, Summary: "Name of the global variable this sweep drives."),
            new("Inner", Required: true, Summary: "Name of the analysis this sweep wraps."),
            new("Values",                Summary: "Explicit comma-separated list. Mutually exclusive with Start/Stop."),
            new("Start",                 Summary: "First value of the swept range."),
            new("Stop",                  Summary: "Last value of the swept range."),
            new("Step",                  Summary: "Step size. Mutually exclusive with Npts; Npts wins when both are given."),
            new("Npts",                  Summary: "Point count."),
            new("Unit",  Default: "",    Summary: "Unit the Start/Stop/Step numbers, or the Values list, are written in. Absent = base SI."),
            new("log",   Default: "false", Summary: "Logarithmic spacing. Also accepted as the bare word 'log'."),
        ], BareWords: ["log"], RequiredOneOf: [["Values", "Start"], ["Values", "Stop"]]),

        // brief-sar-9 R-sar9-3 — an EM block's per-port fields recombined by this circuit's port waves
        new("fields", ["field_cosim", "cosim"],
        [
            new("block",    Required: true,  Summary: "Instance path of the EM Field Data block whose result record holds a far field (a 3D run with Radiation pattern), a field set (Sar.PerPortFields), or both, or of a Phased Antenna Array. A plain SnP is refused."),
            new("freq",                      Summary: "The frequency the fields are recombined at: one the 3D run kept (its Sar.FrequenciesGHz, or a frequency of its far field), or all for every frequency of the far field. A frequency between them is refused. Bare number in Hz unless freqUnit= or Unit= says otherwise. Not used with waves=, whose frequency is harmonic= times the HB analysis's fundamental."),
            new("freqUnit", Default: "Hz",   Summary: "Unit for freq."),
            new("Unit",                      Summary: "Same as freqUnit."),
            new("drive",    Default: "1",    Summary: "The circuit port that drives the circuit, by number or by the name of its Term, TermG or P1Tone; every other circuit port is terminated in its Z0. Several, comma-separated (1,2), drive at once. A source that is not a port (VTone, ITone, PnTone, MOD_Source) is refused."),
            new("weights",                   Summary: "Each driven port's relative incident-wave amplitude, with no units, comma-separated in drive='s order: complex expressions over the globals (W1,W2 or 1,polar(1,-90)), so tune mag(W2)/phase(W2) steer a channel. Only the ratios matter. Empty, or an empty item: 1, or a P1Tone's Pavl and Phase; a P1Tone doing that cannot be compared with a drive that does not, and is refused."),
            new("norm",     Default: "accepted", Summary: "accepted | available: the drive power every SAR and B1 result is per watt of."),
            new("average",  Default: "yes",  Summary: "yes: averaged SAR too (the setup's masses). no: local SAR and B1 only — the fast path."),
            new("waves",                     Summary: "The name of a harmonic-balance or envelope analysis of this bench. HB: the pattern is formed from the block's terminal voltages in its solution, with the currents from the block's own S at that frequency, instead of from a linear solve, so a compressed amplifier on each port shows in the beam. Envelope: the modulated signal radiated in each of dirs= (radiated.Etheta/Ephi/EIRP_t_dBm over time, and PSD, ACLR, PAPR, CCDF and EVM of its co-polar component), each element's active reflection over the record, and the time-averaged pattern farfield.U. drive= and weights= are not used. A parametric_sweep around that analysis gives a result at each of its points. Far field only; a multi-tone HB or a multi-fundamental envelope is refused."),
            new("harmonic", Default: "1",    Summary: "With waves=: the harmonic of the HB solution, or of the envelope's carrier, the pattern is formed at. Its frequency, harmonic times the fundamental, must be one the record holds."),
            new("dirs",     Default: "peak", Summary: "With waves= naming an envelope analysis: the directions its radiated envelope is formed in, at most 16, separated by semicolons: peak (the time-averaged pattern's maximum) or theta,phi in degrees (30,0; a negative theta is the other side of the plane). A direction between the record's grid points is interpolated for a Phased Antenna Array at level isolated or embedded, and refused otherwise, naming the nearest."),
            new("cuts",     Default: "0,90", Summary: "On a Phased Antenna Array: the planes, in degrees and comma-separated, that the fine pattern cuts farfield.CutU, CutEtheta and CutEphi are formed in, over a signed angle from -90 to +90 degrees (a negative angle is the plane's other side, phi + 180). Their step is a tenth of the array's beamwidth or finer, so they draw the beam the record's grid is too coarse for."),
        ], RequiredOneOf: [["freq", "waves"]]),

        // brief-de-4 — Thru-Reflect-Line calibration from three measured standards on the bench; solves no circuit
        new("trl", ["calibration", "trl_calibration"],
        [
            new("thru",        Required: true, Summary: "Instance name of the SnP block on this bench that holds the measured Thru, a two-port. Its middle is the reference plane."),
            new("reflect",     Required: true, Summary: "Instance name of the SnP block that holds the measured Reflect: the same standard on both ports, port 1's in S11 and port 2's in S22."),
            new("line",        Required: true, Summary: "Instance name of the SnP block that holds the measured Line, on the Thru's frequency grid. Its extra length over the Thru should be 20-160 degrees across the band; its impedance becomes the reference impedance."),
            new("reflectType", Required: true, Summary: "open | short: which side of the Smith chart the Reflect is on. Its exact value is solved for."),
            new("fixtureA",    Summary: "Where fixture A is written (port 1 the instrument side, port 2 the part's), resolved as an SnP's File. Default <analysis name>_A.s2p."),
            new("fixtureB",    Summary: "Where fixture B is written (port 1 the part's side, port 2 the instrument's), resolved as an SnP's File. Default <analysis name>_B.s2p."),
        ]),

        // brief NZ-9 — harmonic balance with the fundamental frequency as an unknown: a free-running oscillator
        new("osc", ["oscillator"],
        [
            new("Probe",         Summary: "Instance name of the OscProbe the auxiliary generator is inserted at (X1, or CORE.X1 inside a cell). Blank when the circuit holds exactly one."),
            new("Fguess",        Summary: "Where the start-up search is centred, in Unit. Required unless InitialGuess=transient."),
            new("Fstart",        Summary: "Low end of the start-up search, in Unit. Default half of Fguess."),
            new("Fstop",         Summary: "High end of the start-up search, in Unit. Default 1.5 x Fguess."),
            new("Unit",          Default: "GHz", Summary: "Unit for Fguess, Fstart and Fstop."),
            new("MaxHarm",       Default: "7",   Summary: "Highest harmonic of the oscillation, as HB's."),
            new("FFTOverSample", Default: "1",   Summary: "Oversampling factor for the time-domain transform, as HB's."),
            new("Tol",           Default: "1e-6",Summary: "Newton convergence tolerance of every harmonic-balance solve, in amperes, as HB's. The search tightens it to a billionth of the probe generator's own current where that is smaller."),
            new("Aguess",        Summary: "The probe generator's amplitude to start from: volts for a shunt OscProbe, amperes for a series one. Blank ramps it up from a small one until the circuit's negative resistance runs out."),
            // brief NZ-10 — phase noise from the circuit's own noise sources
            new("PhaseNoise",    Default: "no",     Summary: "yes: the oscillation's phase noise PN and amplitude noise AN (dBc/Hz, single-sided) over PnStart-PnStop, each part's share (PNc, PNpct) and the flicker corner PNcorner. Close to the carrier from the frequency's sensitivity to each noise source, far from it from the conversion matrix, joined a decade below the rate at which the amplitude settles."),
            new("PnStart",       Default: "100 Hz", Summary: "Lowest offset from the carrier, with an optional mHz, Hz, kHz, MHz or GHz (Hz when bare; the m of mHz and the M of MHz are read by their case)."),
            new("PnStop",        Default: "10 MHz", Summary: "Highest offset from the carrier, as PnStart. Offsets at or beyond half the carrier are NaN."),
            new("PnNpts",        Default: "61",     Summary: "Number of offsets."),
            new("PnLog",         Default: "yes",    Summary: "yes: offsets evenly spaced in log-frequency; no: linearly."),
            new("PnPort",        Summary: "Num of the Port or Term the noise is read at. Blank reads it across a shunt OscProbe, or at the circuit's one Port or Term when the OscProbe is in series."),
            new("InitialGuess",  Default: "dc", Summary: "dc: the start-up search about Fguess, then the amplitude ramp. transient: a native transient run kicked at the OscProbe's node until the oscillation is steady; its frequency (level crossings), amplitude and waveforms start the solve, and Fguess is optional (without it the start-up search spans 1 kHz to 1 THz). fallback: dc, then transient if that fails."),
            new("SeedTol",       Default: "1e-3", Summary: "As HB's: consecutive periods of the seed must agree within this, relative."),
            new("SeedPeriods",   Default: "auto", Summary: "As HB's: auto runs until steady, at most 200 periods after the oscillation has grown; a number runs that many periods in all."),
            new("SeedFastBias",  Default: "yes", Summary: "As HB's, at the small-signal start-up frequency."),
            new("KickV",         Default: "auto", Summary: "The kick at the OscProbe's node, held through the DC solve and released at t = 0+, volts. auto is 1 % of the largest DC supply."),
            new("Solver",        Default: "native", Summary: "native (circuitRF's oscillator analysis) or vacask (the bench written as a deck and solved by VACASK's pss of a free-running circuit, kicked at the OscProbe's node by KickV)."),
            new("SnpAs", Default: "snp2le", Summary: "External solver only: what stands for each S-parameter block (an SnP, or an EM cell run from its result). snp2le: the snp2le plugin's model of its file, converted once and kept under the workspace's results. fit: circuitRF's own rational fit, which makes no noise. refuse: the run is refused, naming the blocks."),
            new("Method",        Default: "",       Summary: "VACASK only, and only shooting: the one method VACASK has for a free-running circuit. Refused with Solver=native."),
            new("TStab",         Default: "",       Summary: "VACASK only: the stabilisation transient that lets the oscillation build up, s. Blank is a hundred periods of Fguess. Refused with Solver=native."),
        ]),
    ];

    /// <summary>Every directive spec, in the order the reference page should list them.</summary>
    public static IReadOnlyList<AnalysisDirectiveSpec> Specs => _specs;

    /// <summary>The canonical <c>type=</c> tokens, for a refusal message and for the generated page.</summary>
    public static IReadOnlyList<string> TypeTokens { get; } = [.. _specs.Select(s => s.Type)];

    /// <summary>Keys legal on every directive whatever its type.</summary>
    public static IReadOnlyList<AnalysisDirectiveKey> UniversalKeys => _universal;

    private static readonly Dictionary<string, AnalysisDirectiveSpec> _byToken = BuildTokenIndex();

    private static Dictionary<string, AnalysisDirectiveSpec> BuildTokenIndex()
    {
        var map = new Dictionary<string, AnalysisDirectiveSpec>(StringComparer.Ordinal);
        foreach (var spec in _specs)
        {
            map[NormaliseTypeToken(spec.Type)] = spec;
            foreach (var alias in spec.TypeAliases)
                map[NormaliseTypeToken(alias)] = spec;
        }
        return map;
    }

    /// <summary>
    /// Lower-cases and drops separators, so <c>loadpull_pursuit</c>, <c>loadpull-pursuit</c> and
    /// <c>LoadpullPursuit</c> are one token rather than three near-misses.
    /// </summary>
    private static string NormaliseTypeToken(string token)
    {
        Span<char> buf = stackalloc char[token.Length];
        int n = 0;
        foreach (char c in token)
            if (c is not ('_' or '-' or ' '))
                buf[n++] = char.ToLowerInvariant(c);
        return new string(buf[..n]);
    }

    /// <summary>
    /// The directive spec for a <c>type=</c> token, or null when nothing here understands it.
    /// Null is what makes R-aut8-2 a refusal: the reader used to fall through to a raw directive and
    /// then report "the document declares no analysis", which named neither the token nor the problem.
    /// </summary>
    public static AnalysisDirectiveSpec? Find(string typeToken)
        => _byToken.GetValueOrDefault(NormaliseTypeToken(typeToken));

    // ── Key canonicalisation ─────────────────────────────────────────────────

    /// <summary>
    /// Reduces a key to the form both serialisations agree on: case-folded, underscores dropped, an
    /// <c>Lp</c>/<c>Lpp</c>/<c>Psa</c> prefix removed and an <c>Expr</c>/<c>Name</c>/<c>Path</c>
    /// suffix removed.
    ///
    /// <para><b>This IS the alias table.</b> The schematic serialises the same concepts under
    /// <c>LpLoadTunerName</c>, <c>LpToneExpr</c>, <c>LppOutputGridPath</c> and about twenty more; the
    /// <c>.cnl</c> spelling is each of those with the prefix and the suffix taken off. An out-of-process
    /// client that copied key names out of a schematic's own analysis block had every one of them
    /// accepted and discarded (AUT-8 R-aut8-1). Deriving the mapping rather than tabulating ~60 pairs
    /// is what keeps it true after the next key is added.</para>
    ///
    /// <para>Applied to the legal names too, so the comparison is canonical-to-canonical. On a legal
    /// name it is a no-op beyond case and underscores — no <c>.cnl</c> key carries any of the three
    /// prefixes or the three suffixes, which <c>NetlistContractTests</c> asserts so that adding one
    /// that does is a failing test rather than a collision.</para>
    /// </summary>
    public static string Canonicalise(string key)
    {
        string s = key.Replace("_", "", StringComparison.Ordinal);

        foreach (var prefix in _prefixes)
            if (s.Length > prefix.Length && s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            { s = s[prefix.Length..]; break; }

        foreach (var suffix in _suffixes)
            if (s.Length > suffix.Length && s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            { s = s[..^suffix.Length]; break; }

        return s.ToLowerInvariant();
    }

    // Longest first: "Lpp" must win over "Lp", or LppEffType canonicalises to "peff".
    private static readonly string[] _prefixes = ["Lpp", "Psa", "Lp"];
    private static readonly string[] _suffixes = ["Expr", "Name", "Path"];

    /// <summary>
    /// Every legal key of one directive, canonical spelling → the key. Indexed keys appear under
    /// their base name; <see cref="AnalysisDirectiveKey.Indexed"/> says whether the <c>[i]</c> form
    /// is the legal one.
    /// </summary>
    public static IReadOnlyDictionary<string, AnalysisDirectiveKey> LegalKeys(AnalysisDirectiveSpec spec)
        => _legalKeyCache.TryGetValue(spec.Type, out var m) ? m : BuildLegalKeys(spec);

    // Concurrent: netlists are read on several threads at once (brief-tuneopt-2 R-to2-5), and a plain
    // Dictionary written by two of them can corrupt itself.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyDictionary<string, AnalysisDirectiveKey>> _legalKeyCache = new();

    private static IReadOnlyDictionary<string, AnalysisDirectiveKey> BuildLegalKeys(AnalysisDirectiveSpec spec)
    {
        var map = new Dictionary<string, AnalysisDirectiveKey>(StringComparer.Ordinal);
        foreach (var k in _universal.Concat(spec.Keys))
        {
            // HB lists Tone twice — plain and indexed. The plain entry is the one a bare "Tone="
            // must resolve to, so it wins; the indexed entry is found through IndexedKeys.
            var c = Canonicalise(k.Name);
            if (!map.TryGetValue(c, out var existing) || (existing.Indexed && !k.Indexed))
                map[c] = k;
        }
        _legalKeyCache[spec.Type] = map;
        return map;
    }

    /// <summary>Whether <paramref name="baseName"/> may legally be written <c>Name[i]</c> on this directive.</summary>
    public static bool AllowsIndexed(AnalysisDirectiveSpec spec, string baseName)
    {
        var c = Canonicalise(baseName);
        return spec.Keys.Any(k => k.Indexed && Canonicalise(k.Name) == c);
    }

    /// <summary>Whether <paramref name="key"/> may legally be written plainly (no <c>[i]</c>) on this directive.</summary>
    public static bool AllowsPlain(AnalysisDirectiveSpec spec, string key)
    {
        var c = Canonicalise(key);
        return _universal.Any(k => Canonicalise(k.Name) == c)
            || spec.Keys.Any(k => !k.Indexed && Canonicalise(k.Name) == c);
    }

    /// <summary>
    /// The canonical <c>.cnl</c> spelling of a key the caller may have written in the schematic's
    /// serialisation, or null when this directive has no such key. <c>"LpLoadTunerName"</c> →
    /// <c>"LoadTuner"</c>; <c>"Tone[2]"</c> → <c>"Tone[2]"</c>; <c>"nonsense"</c> → null.
    /// </summary>
    public static string? ResolveKey(AnalysisDirectiveSpec spec, string writtenKey)
    {
        if (TrySplitIndexed(writtenKey, out var baseName, out int index))
        {
            if (!AllowsIndexed(spec, baseName)) return null;
            var canon = LegalKeys(spec).GetValueOrDefault(Canonicalise(baseName));
            var name  = spec.Keys.FirstOrDefault(k => k.Indexed && Canonicalise(k.Name) == Canonicalise(baseName))?.Name
                        ?? canon?.Name ?? baseName;
            return $"{name}[{index}]";
        }

        if (!AllowsPlain(spec, writtenKey)) return null;
        var plain = _universal.FirstOrDefault(k => Canonicalise(k.Name) == Canonicalise(writtenKey))
                 ?? spec.Keys.First(k => !k.Indexed && Canonicalise(k.Name) == Canonicalise(writtenKey));
        return plain.Name;
    }

    /// <summary>
    /// The legal key names of a directive, in declaration order, for a refusal message. Indexed keys
    /// are shown in the form they are written, so a reader of the message can copy them.
    /// </summary>
    public static IReadOnlyList<string> KeyNamesForMessage(AnalysisDirectiveSpec spec)
        => [.. _universal.Select(k => k.Name)
                .Concat(spec.Keys.Select(k => k.Indexed ? k.Name + "[i]" : k.Name))
                .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// Splits <c>Tone[2]</c> into ("Tone", 2). Returns false for a plain key. An index that is not a
    /// positive integer is NOT silently treated as a plain key — <c>Tone[x]</c> comes back as base
    /// "Tone[x]" with index 0, which fails the key lookup and is refused by name.
    /// </summary>
    public static bool TrySplitIndexed(string key, out string baseName, out int index)
    {
        baseName = key; index = 0;
        int open = key.IndexOf('[');
        if (open <= 0 || key[^1] != ']') return false;
        var inner = key[(open + 1)..^1];
        if (!int.TryParse(inner, System.Globalization.NumberStyles.None,
                          System.Globalization.CultureInfo.InvariantCulture, out int n) || n < 1)
            return false;
        baseName = key[..open];
        index    = n;
        return true;
    }
}

using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Netlist.Vacask;

/// <summary>The refusals of an HB or oscillator analysis run on VACASK (brief VCK-5), as coded diagnostics: the resolver's, which the
/// deck writer and <c>check</c> say alike, and the runner's, for a result it will not make.</summary>
public static class PeriodicDiagnostics
{
    public static Diagnostic SmallSignalShooting(string who) => Diagnostic.Create("vacask.periodic.small-signal-shooting", DiagnosticSeverity.Error,
        "{who}: a small-signal sweep around a shooting solution is VACASK's pac, which VACASK 0.3.4 does not have (it has hbac, around harmonic balance). " +
        "Use Method=hb, remove SSStart/SSStop and SParams, or run it native.", ("who", who));

    public static Diagnostic NoiseMissing(string who, bool shooting) => Diagnostic.Create("vacask.periodic.noise-missing", DiagnosticSeverity.Error,
        "{who}: noise around a periodic steady state is VACASK's {analysis}, which VACASK 0.3.4 does not have, and circuitRF does not estimate what it does not report. " +
        "Remove Noise, or run it native.", ("who", who), ("analysis", shooting ? "pnoise" : "hbnoise"));

    public static Diagnostic SweepNeedsSParams(string who) => Diagnostic.Create("vacask.periodic.sweep-needs-sparams", DiagnosticSeverity.Error,
        "{who}: with VACASK the small-signal sweep gives the S-parameters under drive and nothing else; a WSProbe's stability read over it is circuitRF's own. " +
        "Add SParams=yes, remove SSStart/SSStop, or run it native.", ("who", who));

    public static Diagnostic SParamsNoSweep(string who) => Diagnostic.Create("vacask.periodic.sparams-no-sweep", DiagnosticSeverity.Error,
        "{who}: SParams=yes needs the small-signal sweep (SSStart, SSStop and SSStep or SSNpts) to read them at.", ("who", who));

    public static Diagnostic SmallSignalSweep(string who, string why) => Diagnostic.Create("vacask.periodic.small-signal-sweep", DiagnosticSeverity.Error,
        "{who}: the small-signal sweep could not be resolved: {why}", ("who", who), ("why", why));

    public static Diagnostic SmallSignalTones(string who) => Diagnostic.Create("vacask.periodic.small-signal-tones", DiagnosticSeverity.Error,
        "{who}: S-parameters under drive are written for one or two tones, as the native run takes them.", ("who", who));

    public static Diagnostic NoPorts(string who) => Diagnostic.Create("vacask.periodic.no-ports", DiagnosticSeverity.Error,
        "{who}: SParams=yes needs at least one top-level Port, Term or P1Tone to excite; this design has none.", ("who", who));

    public static Diagnostic Thermal(string who) => Diagnostic.Create("vacask.periodic.thermal", DiagnosticSeverity.Error,
        "{who}: the electrothermal loop (ThermalDevices) is circuitRF's own and is not run by VACASK. Remove it, or run it native.", ("who", who));

    public static Diagnostic Tone(string who) => Diagnostic.Create("vacask.periodic.tone", DiagnosticSeverity.Error,
        "{who}: every tone must be a positive frequency.", ("who", who));

    public static Diagnostic NotMultiples(string who, string tones) => Diagnostic.Create("vacask.periodic.incommensurate", DiagnosticSeverity.Error,
        "{who}: the tones {tones} are not whole multiples of one fundamental, and shooting integrates one period of it, so one period has to contain the whole drive. " +
        "Use Method=hb for incommensurate tones.", ("who", who), ("tones", tones));

    public static Diagnostic TooManyHarmonics(string who, string fundamentalMhz, int harmonics, int limit) => Diagnostic.Create("vacask.periodic.harmonics", DiagnosticSeverity.Error,
        "{who}: the tones are whole multiples of {mhz} MHz only (incommensurate tones have no period), and the retained products reach its harmonic {harmonics}; " +
        "one period of it would hold more than {limit} harmonics, and shooting integrates one period that has to contain the whole drive. " +
        "Use Method=hb, or tones with a larger common fundamental.", ("who", who), ("mhz", fundamentalMhz), ("harmonics", harmonics), ("limit", limit));

    public static Diagnostic TStab(string who, string value) => Diagnostic.Create("vacask.periodic.tstab", DiagnosticSeverity.Error,
        "{who}: TStab must be a time of zero or more, in seconds; it is '{value}'.", ("who", who), ("value", value));

    public static Diagnostic PhaseNoise(string who) => Diagnostic.Create("vacask.periodic.phase-noise", DiagnosticSeverity.Error,
        "{who}: phase noise on VACASK is its pnoise on the oscillator's orbit, which VACASK 0.3.4 does not have (circuitRF would complete it close to the carrier, but there is nothing to complete). Remove PhaseNoise, or run it native.", ("who", who));

    public static Diagnostic InitialGuess(string who) => Diagnostic.Create("vacask.periodic.initial-guess", DiagnosticSeverity.Error,
        "{who}: InitialGuess is circuitRF's harmonic-balance start and VACASK's shooting has no use for it; remove it.", ("who", who));

    public static Diagnostic NoFguess(string who) => Diagnostic.Create("vacask.periodic.fguess", DiagnosticSeverity.Error,
        "{who}: Fguess is required with Solver=vacask: it is the period shooting starts from.", ("who", who));

    public static Diagnostic BadFguess(string who) => Diagnostic.Create("vacask.periodic.fguess-value", DiagnosticSeverity.Error,
        "{who}: Fguess must be a positive frequency.", ("who", who));

    public static Diagnostic KickV(string who) => Diagnostic.Create("vacask.periodic.kick", DiagnosticSeverity.Error,
        "{who}: KickV must be a non-zero voltage or auto.", ("who", who));

    public static Diagnostic KickNode(string who, string probe) => Diagnostic.Create("vacask.periodic.kick-node", DiagnosticSeverity.Error,
        "{who}: the OscProbe '{probe}' has both terminals on ground, so there is no node to kick.", ("who", who), ("probe", probe));

    // the runner's
    public static Diagnostic Runaway(string who, string net, string volts, string tag) => Diagnostic.Create("vacask.periodic.runaway", DiagnosticSeverity.Error,
        "{who}: {tag} reports success with {volts} V at net {net}, which is not a solution. Raise MaxHarm, lower the drive, or run it native.",
        ("who", who), ("tag", tag), ("volts", volts), ("net", net));

    public static Diagnostic OffGrid(string who, string what, string hz, string tag) => Diagnostic.Create("vacask.periodic.off-grid", DiagnosticSeverity.Error,
        "{who}: {what} ({hz} GHz) is not on {tag}'s frequency grid, and the two grids share only the frequencies they both retain; it is refused, never interpolated.",
        ("who", who), ("what", what), ("hz", hz), ("tag", tag));

    public static Diagnostic WrongPeriod(string who, string tag, string gotNs, string wantNs, string last) => Diagnostic.Create("vacask.periodic.period", DiagnosticSeverity.Error,
        "{who}: {tag}'s period is {got} ns, not the {want} ns of the drive: {last}", ("who", who), ("tag", tag), ("got", gotNs), ("want", wantNs), ("last", last));

    public static Diagnostic NoOscillation(string who, string tag, string level, string kick) => Diagnostic.Create("vacask.periodic.no-oscillation", DiagnosticSeverity.Error,
        "{who}: {tag}'s shooting converged to a state with no oscillation (the largest fundamental on any net is {level} V against a kick of {kick} V). " +
        "Either the circuit does not start, or the kick left it symmetric: the kick is at the OscProbe's net, so a probe across a differential pair kicks one side.",
        ("who", who), ("tag", tag), ("level", level), ("kick", kick));
}

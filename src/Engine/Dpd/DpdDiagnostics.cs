using CircuitRF.Diagnostics;

namespace CircuitRF.Engine.Dpd;

/// <summary>
/// A DPD analysis's refusals (docs/design/dpd.md §7), as coded diagnostics rather than bare sentences
/// (tests/Firewall.Tests/user-facing-text-allowlist.txt says why). Each opens with <c>DPD '&lt;name&gt;'</c>.
/// </summary>
public static class DpdDiagnostics
{
    public static Diagnostic NoEnvelope(string analysis) => Diagnostic.Create(
        "dpd.envelope.missing", DiagnosticSeverity.Error,
        "DPD '{analysis}' needs an envelope analysis on the bench: it is the measurement.", ("analysis", analysis));

    public static Diagnostic EnvelopeNotFound(string analysis, string name) => Diagnostic.Create(
        "dpd.envelope.not-found", DiagnosticSeverity.Error,
        "DPD '{analysis}': Envelope={name} names no envelope analysis on this bench.", ("analysis", analysis), ("name", name));

    public static Diagnostic EnvelopeAmbiguous(string analysis) => Diagnostic.Create(
        "dpd.envelope.ambiguous", DiagnosticSeverity.Error,
        "DPD '{analysis}': the bench has several envelope analyses; name one with Envelope=.", ("analysis", analysis));

    public static Diagnostic NoSource(string analysis) => Diagnostic.Create(
        "dpd.source.missing", DiagnosticSeverity.Error,
        "DPD '{analysis}': the bench has no MOD_Source to predistort.", ("analysis", analysis));

    public static Diagnostic SourceAmbiguous(string analysis) => Diagnostic.Create(
        "dpd.source.ambiguous", DiagnosticSeverity.Error,
        "DPD '{analysis}': the bench has several MOD_Sources; name one with Source=.", ("analysis", analysis));

    public static Diagnostic SourceNotFound(string analysis, string name) => Diagnostic.Create(
        "dpd.source.not-found", DiagnosticSeverity.Error,
        "DPD '{analysis}': Source={name} names no MOD_Source on this bench.", ("analysis", analysis), ("name", name));

    public static Diagnostic OutputUnnamed(string analysis, string what) => Diagnostic.Create(
        "dpd.output.unnamed", DiagnosticSeverity.Error,
        "DPD '{analysis}': name the output with Output=; the bench has {what}.", ("analysis", analysis), ("what", what));

    public static Diagnostic OutputNotFound(string analysis, string name) => Diagnostic.Create(
        "dpd.output.not-found", DiagnosticSeverity.Error,
        "DPD '{analysis}': Output={name} names no IProbe or labeled net.", ("analysis", analysis), ("name", name));

    public static Diagnostic RecordTooShort(string analysis) => Diagnostic.Create(
        "dpd.record.too-short", DiagnosticSeverity.Error,
        "DPD '{analysis}': the envelope record does not hold a whole signal period after the warm-up.", ("analysis", analysis));

    public static Diagnostic NoCompression(string analysis, double compDb, double probeDbm) => Diagnostic.Create(
        "dpd.drive.no-compression", DiagnosticSeverity.Error,
        "DPD '{analysis}': the probe run at {probeDbm} dBm does not reach {compDb} dB of gain compression; raise Probe=.",
        ("analysis", analysis), ("compDb", compDb), ("probeDbm", probeDbm));

    /// <summary>Known from the power sweep, seconds into a run that takes much longer: no predistorter can make these peaks.</summary>
    public static Diagnostic PeaksAboveSaturation(string analysis, double peakDbm, double pavgDbm, double paprDb, double mostDbm) => Diagnostic.Create(
        "dpd.drive.peaks-above-saturation", DiagnosticSeverity.Error,
        "DPD '{analysis}': the signal peaks at {peak} dBm ({pavg} dBm average + {papr} dB), and the most this amplifier gives is {most} dBm. Nothing was run. Set Cfr to {cfr} or less, lower Pout, or run it anyway (--force).",
        ("analysis", analysis), ("peak", Math.Round(peakDbm, 2)), ("pavg", Math.Round(pavgDbm, 2)), ("papr", Math.Round(paprDb, 2)), ("most", Math.Round(mostDbm, 2)),
        ("cfr", Math.Floor(2 * (mostDbm - pavgDbm - 0.5)) / 2));

    /// <summary>The same peaks, run: held at what the amplifier gives.</summary>
    public static Diagnostic PeaksHeld(string analysis, double carrierHz, double shortDb, double mostDbm) => Diagnostic.Create(
        "dpd.drive.peaks-held", DiagnosticSeverity.Warning,
        "DPD '{analysis}': peak power {short} dB short at {f} MHz; the signal's peaks are held at {most} dBm.",
        ("analysis", analysis), ("short", shortDb), ("f", carrierHz / 1e6), ("most", Math.Round(mostDbm, 2)));

    /// <summary>A short trial at the drive's highest peaks failed, so the whole record would have.</summary>
    public static Diagnostic TrialFailed(string analysis, string what, double peakDbm, double atS, string why) => Diagnostic.Create(
        "dpd.trial.not-converged", DiagnosticSeverity.Error,
        "DPD '{analysis}': the trial at the peaks of {what} (up to {peak} dBm in, at {at} µs) did not converge, so the full run was not started. Lower Cfr or Pout. ({why})",
        ("analysis", analysis), ("what", what), ("peak", Math.Round(peakDbm, 1)), ("at", Math.Round(atS * 1e6, 2)), ("why", why));

    /// <summary>The first run came out so far below the target that the drive for it is above what the signal's peaks are held to: the PA's
    /// gain is not what the power sweep has, which is its memory.</summary>
    public static Diagnostic OutOfReach(string analysis, double shortDb, double pinDbm, double mostDbm) => Diagnostic.Create(
        "dpd.drive.out-of-reach", DiagnosticSeverity.Error,
        "DPD '{analysis}': the signal comes out {short} dB below Pout at {pin} dBm in, and the drive for it is above {most} dBm. The PA loses gain that the power sweep keeps: check the bias decoupling, or lower Pout.",
        ("analysis", analysis), ("short", Math.Round(shortDb, 1)), ("pin", Math.Round(pinDbm, 1)), ("most", Math.Round(mostDbm, 1)));

    public static Diagnostic ModelTooLarge(string analysis, string model, int terms, int limit) => Diagnostic.Create(
        "dpd.model.too-large", DiagnosticSeverity.Error,
        "DPD '{analysis}': {model} has {terms} terms, more than {limit}; lower K or M, use DDR or MDDR, or prune with Prune=omp.",
        ("analysis", analysis), ("model", model), ("terms", terms), ("limit", limit));

    public static Diagnostic BasebandNotFound(string analysis, string name) => Diagnostic.Create(
        "dpd.baseband.not-found", DiagnosticSeverity.Error,
        "DPD '{analysis}': Baseband={name} names no IProbe.", ("analysis", analysis), ("name", name));

    public static Diagnostic NodeANotFound(string analysis, string name) => Diagnostic.Create(
        "dpd.node-a.not-found", DiagnosticSeverity.Error,
        "DPD '{analysis}': NodeA={name} names no IProbe or labeled net.", ("analysis", analysis), ("name", name));

    public static Diagnostic MultiBandNeedsCarriers(string analysis, int count) => Diagnostic.Create(
        "dpd.multiband.carriers", DiagnosticSeverity.Error,
        "DPD '{analysis}': MultiBand=yes needs a MOD_Source with 2 to 4 carriers (one per band); it has {count}.", ("analysis", analysis), ("count", count));

    public static Diagnostic LatticeNeedsTwoGroups(string analysis, int groups) => Diagnostic.Create(
        "dpd.plant.lattice-groups", DiagnosticSeverity.Error,
        "DPD '{analysis}': Plant=lattice needs the MOD_Source's carriers to form two widely spaced groups (more than 3 bandwidths apart); they form {groups}. Use Plant=single.",
        ("analysis", analysis), ("groups", groups));

    public static Diagnostic LatticeUnsupported(string analysis, string what) => Diagnostic.Create(
        "dpd.plant.lattice-unsupported", DiagnosticSeverity.Error,
        "DPD '{analysis}': Plant=lattice cannot play {what}: the lattice drives only the two carrier groups. Use Plant=single.",
        ("analysis", analysis), ("what", what));

    public static Diagnostic BadMixOrder(string analysis, string value) => Diagnostic.Create(
        "dpd.plant.mix-order", DiagnosticSeverity.Error,
        "DPD '{analysis}': MixOrder={value} must be env or a whole number of at least 3 (3 carries IM3, 5 adds IM5).", ("analysis", analysis), ("value", value));

    public static Diagnostic BadRfPoints(string analysis, string value) => Diagnostic.Create(
        "dpd.plant.rf-points", DiagnosticSeverity.Error,
        "DPD '{analysis}': RfPoints={value} must be auto (64) or a power of two of at least 16 (16, 32, 64, 128).", ("analysis", analysis), ("value", value));

    public static Diagnostic BadBands(string analysis, string value, string why) => Diagnostic.Create(
        "dpd.bands.bad", DiagnosticSeverity.Error,
        "DPD '{analysis}': Bands={value} cannot be used: {why}.", ("analysis", analysis), ("value", value), ("why", why));

    public static Diagnostic BadValue(string analysis, string key, string value, string why) => Diagnostic.Create(
        "dpd.value.bad", DiagnosticSeverity.Error,
        "DPD '{analysis}': {key}={value} cannot be evaluated: {why}", ("analysis", analysis), ("key", key), ("value", value), ("why", why));

    public static Diagnostic BadList(string analysis, string key, string value) => Diagnostic.Create(
        "dpd.sweep.bad-list", DiagnosticSeverity.Error,
        "DPD '{analysis}': {key}={value} is not a comma-separated list of the expected values.",
        ("analysis", analysis), ("key", key), ("value", value));
}

/// <summary>A DPD analysis refused, carrying its <see cref="Diagnostic"/>; its message is the diagnostic rendered.</summary>
public sealed class DpdRefusalException(Diagnostic diagnostic) : System.InvalidOperationException(diagnostic.Render())
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}

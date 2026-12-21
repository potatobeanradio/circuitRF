using CircuitRF.Diagnostics;

namespace CircuitRF.Engine;

/// <summary>The AC analysis' refusals (brief VCK-4), native and external, as coded diagnostics: the run's own words, which
/// <c>check</c> and the Messages window say alike.</summary>
public static class AcDiagnostics
{
    public static Diagnostic NoPoints(string who) => Diagnostic.Create(
        "ac.no-points", DiagnosticSeverity.Error, "{who}: the sweep has no frequency points.", ("who", who));

    public static Diagnostic BadFrequency(string who, double lowestHz) => Diagnostic.Create(
        "ac.frequency", DiagnosticSeverity.Error,
        "{who}: every frequency must be above 0 Hz and finite (the lowest is {lowest} Hz).", ("who", who), ("lowest", lowestHz.ToString("G4")));

    public static Diagnostic NoStimulus(string who) => Diagnostic.Create(
        "ac.no-stimulus", DiagnosticSeverity.Error,
        "{who}: no source states a stimulus. Give a voltage or current source AcMag (and AcPhase, in degrees, if it is not 0): " +
        "a source with AcMag=0 is not a stimulus.", ("who", who));

    public static Diagnostic PortZ0(string who, int port) => Diagnostic.Create(
        "ac.port-z0", DiagnosticSeverity.Error,
        "{who}: port {port} has Z0 = 0 and cannot terminate the circuit; give it a reference impedance.", ("who", who), ("port", port));

    public static Diagnostic OperatingPoint(string who, string detail) => Diagnostic.Create(
        "ac.operating-point", DiagnosticSeverity.Error,
        "{who}: the DC operating point did not converge ({detail}); the small-signal response is about it, so there is none to compute.",
        ("who", who), ("detail", detail));

    public static Diagnostic NoBranch(string who, string source) => Diagnostic.Create(
        "ac.no-branch", DiagnosticSeverity.Error, "{who}: voltage source '{source}' stamped no branch to excite.", ("who", who), ("source", source));

    /// <summary>An external solver's rawfile or deck lacks something the run reads.</summary>
    public static Diagnostic ExternalMissing(string who, string tag, string what, string last) => Diagnostic.Create(
        "ac.external-missing", DiagnosticSeverity.Error, "{who}: {tag} did not give {what}: {last}",
        ("who", who), ("tag", tag), ("what", what), ("last", last));
}

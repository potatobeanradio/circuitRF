using CircuitRF.Diagnostics;

namespace CircuitRF.Engine.Transient;

/// <summary>What an ngspice run of a DC, S-parameter or AC analysis fails with, as coded diagnostics. Each ends with ngspice's own last words and the folder
/// that holds its deck and log.</summary>
public static class NgspiceDiagnostics
{
    public static Diagnostic Exit(string who, string tag, int code, string last, string dir) => Diagnostic.Create(
        "ngspice.exit", DiagnosticSeverity.Error, "{who}: {tag} stopped with exit code {code}: {last} (its deck and log: {dir})",
        ("who", who), ("tag", tag), ("code", code), ("last", last), ("dir", dir));

    /// <summary>The run ended well and left something out: no rawfile, or one without <paramref name="what"/>.</summary>
    public static Diagnostic Missing(string who, string tag, string what, string last, string dir) => Diagnostic.Create(
        "ngspice.missing", DiagnosticSeverity.Error, "{who}: {tag} gave no {what}: {last} (its deck and log: {dir})",
        ("who", who), ("tag", tag), ("what", what), ("last", last), ("dir", dir));

    public static Diagnostic Unreadable(string who, string tag, string detail, string dir) => Diagnostic.Create(
        "ngspice.unreadable", DiagnosticSeverity.Error, "{who}: {tag}'s rawfile could not be read: {detail} (its deck and log: {dir})",
        ("who", who), ("tag", tag), ("detail", detail), ("dir", dir));

    /// <summary>ngspice could not open or read a Touchstone file. It says so and still exits with code 0.</summary>
    public static Diagnostic Touchstone(string who, string tag, string message, string dir) => Diagnostic.Create(
        "ngspice.touchstone", DiagnosticSeverity.Error, "{who}: {tag} could not read a Touchstone file: {message} (its deck and log: {dir})",
        ("who", who), ("tag", tag), ("message", message), ("dir", dir));
}

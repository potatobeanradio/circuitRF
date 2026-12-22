using System.Globalization;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Elaboration;

/// <summary>What is said about a transient run's starting voltages: the <c>InitC</c> part, and a capacitor's <c>IC</c> against it.</summary>
public static class InitialConditionDiagnostics
{
    public static Diagnostic StatesNothing(string path, string missing) => Diagnostic.Create(
        "initc.states-nothing", DiagnosticSeverity.Warning,
        "InitC '{path}' states no {missing} and sets no initial voltage.", ("path", path), ("missing", missing));

    public static Diagnostic UnreachedNet(string path, string net) => Diagnostic.Create(
        "initc.unreached-net", DiagnosticSeverity.Warning,
        "InitC '{path}' names net '{net}', which nothing else in the design reaches, so it sets no initial voltage.",
        ("path", path), ("net", net));

    public static Diagnostic OnGround(string path) => Diagnostic.Create(
        "initc.on-ground", DiagnosticSeverity.Warning,
        "InitC '{path}' is on the ground net, which is 0 V by definition, so it sets no initial voltage.", ("path", path));

    public static Diagnostic NotAVoltage(string path) => Diagnostic.Create(
        "initc.not-a-voltage", DiagnosticSeverity.Error,
        "InitC '{path}': V must be a finite real voltage.", ("path", path));

    public static Diagnostic Disagree(InitialVoltage a, InitialVoltage b, string net) => Diagnostic.Create(
        "initc.disagree", DiagnosticSeverity.Error,
        "InitC '{a}' ({va} V) and InitC '{b}' ({vb} V) are on the same net, '{net}', with different voltages.",
        ("a", a.Path), ("va", G(a.Volts)), ("b", b.Path), ("vb", G(b.Volts)), ("net", net));

    public static Diagnostic CapacitorDisagrees(string path, string net, double own, double held) => Diagnostic.Create(
        "initc.capacitor-disagrees", DiagnosticSeverity.Error,
        "{path}'s IC starts net '{net}' at {own} V, and the analysis's IC or an InitC at {held} V.",
        ("path", path), ("net", net), ("own", G(own)), ("held", G(held)));

    private static string G(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
}

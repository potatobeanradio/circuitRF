using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Elaboration;

/// <summary>
/// What the width-step pass says (<see cref="MicrostripStepInsertion"/>), as coded diagnostics rather than bare sentences
/// (tests/Firewall.Tests/user-facing-text-allowlist.txt says why).
/// </summary>
public static class StepSwitchDiagnostics
{
    public static Diagnostic NotYesOrNo(string instance, string got) => Diagnostic.Create(
        "elaborate.step.switch", DiagnosticSeverity.Error,
        "'{instance}': Step={got} is not yes or no. Step=no leaves out the width step where this part meets a microstrip " +
        "part of another width; yes, or no Step at all, keeps it.",
        ("instance", instance), ("got", got));

    public static Diagnostic OpenEndNotYesOrNo(string instance, string got) => Diagnostic.Create(
        "elaborate.openend.switch", DiagnosticSeverity.Error,
        "'{instance}': OpenEnd={got} is not yes or no. OpenEnd=no leaves out the open-end capacitance on this part's " +
        "unconnected ends; yes, or no OpenEnd at all, keeps it.",
        ("instance", instance), ("got", got));

    public static Diagnostic DifferentSubstrates(string a, string b, string substrateA, string substrateB) => Diagnostic.Create(
        "elaborate.step.substrates", DiagnosticSeverity.Warning,
        "{a} and {b} are joined but on different substrates ({substrateA} and {substrateB}): no width step between them. " +
        "Step=no on either one silences this.",
        ("a", a), ("b", b), ("substrateA", substrateA), ("substrateB", substrateB));
}

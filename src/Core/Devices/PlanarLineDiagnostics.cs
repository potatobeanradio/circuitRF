using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Devices;

/// <summary>
/// The refusals of a planar line (MLIN, CPWG, SLIN, ...) over how it is stated, as coded diagnostics rather than
/// bare sentences (tests/Firewall.Tests/user-facing-text-allowlist.txt says why).
/// </summary>
public static class PlanarLineDiagnostics
{
    public static Diagnostic ElectricalLengthFrequency(double fHz) => Diagnostic.Create(
        "device.planar-line.angle-frequency", DiagnosticSeverity.Error,
        "A line states its electrical length E at F = {f} Hz. An electrical length is stated at a positive frequency.",
        ("f", fHz));

    public static Diagnostic CutoutNeedsFieldSolve(string part) => Diagnostic.Create(
        "device.planar-line.cutout-by-formula", DiagnosticSeverity.Error,
        "{part}: Cutout is read by the field solver only. Set FieldSolve=yes, or remove Cutout.", ("part", part));

    public static Diagnostic CoverNotSolved(string part) => Diagnostic.Create(
        "device.planar-line.cover-by-field", DiagnosticSeverity.Error,
        "{part}: the field solver has no plane over this pair. Remove Ha, or set FieldSolve=no.", ("part", part));
}

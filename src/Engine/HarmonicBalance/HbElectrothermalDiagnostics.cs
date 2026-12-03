using System.Globalization;
using CircuitRF.Diagnostics;

namespace CircuitRF.Engine.HarmonicBalance;

/// <summary>The electrothermal loop's messages (<see cref="HbElectrothermal"/>), as coded diagnostics.</summary>
public static class HbElectrothermalDiagnostics
{
    private static string G(double x) => x.ToString("G4", CultureInfo.InvariantCulture);

    /// <summary>A ThermalDevices path that matches no instance.</summary>
    public static Diagnostic UnknownDevice(string analysis, string path) => Diagnostic.Create(
        "hb.electrothermal.unknown-device", DiagnosticSeverity.Error,
        "HB '{analysis}': ThermalDevices names '{path}', and no instance has that path.",
        ("analysis", analysis), ("path", path));

    /// <summary>A ThermalDevices path that holds no nonlinear device.</summary>
    public static Diagnostic NoDissipation(string analysis, string path) => Diagnostic.Create(
        "hb.electrothermal.no-dissipation", DiagnosticSeverity.Error,
        "HB '{analysis}': ThermalDevices names '{path}', which holds no nonlinear device, so it has no dissipation the loop " +
        "counts (a linear part's heating, such as a resistor's TC1, is not counted).",
        ("analysis", analysis), ("path", path));

    /// <summary>An Rth matrix that is not n × n.</summary>
    public static Diagnostic RthShape(string analysis, int devices, string shape) => Diagnostic.Create(
        "hb.electrothermal.rth-shape", DiagnosticSeverity.Error,
        "HB '{analysis}': Rth is {shape}, and ThermalDevices names {devices} device(s). Give {devices} rows of {devices} numbers " +
        "separated by ';', or one number per device for a diagonal.",
        ("analysis", analysis), ("devices", devices), ("shape", shape));

    /// <summary>An Rth entry that is not finite, a diagonal entry ≤ 0, or an off-diagonal entry &lt; 0.</summary>
    public static Diagnostic RthInvalid(string analysis, int row, int column, string value) => Diagnostic.Create(
        "hb.electrothermal.rth-invalid", DiagnosticSeverity.Error,
        "HB '{analysis}': Rth({row},{column}) = {value} is not a thermal resistance: every entry is a finite number in °C/W, " +
        "each diagonal entry above 0 and each off-diagonal entry at least 0.",
        ("analysis", analysis), ("row", row), ("column", column), ("value", value));

    /// <summary>An Rth file that cannot be used.</summary>
    public static Diagnostic RthFile(string analysis, string file, string why) => Diagnostic.Create(
        "hb.electrothermal.rth-file", DiagnosticSeverity.Error,
        "HB '{analysis}': Rth file '{file}' cannot be used: {why}",
        ("analysis", analysis), ("file", file), ("why", why));

    /// <summary>ThermalTol ≤ 0, ThermalMaxIter &lt; 1, or ThermalDamping outside (0, 1].</summary>
    public static Diagnostic BadSetting(string analysis, string key, string value, string rule) => Diagnostic.Create(
        "hb.electrothermal.bad-setting", DiagnosticSeverity.Error,
        "HB '{analysis}': {key}={value}; it must be {rule}.",
        ("analysis", analysis), ("key", key), ("value", value), ("rule", rule));

    /// <summary>Multi-tone harmonic balance.</summary>
    public static Diagnostic MultiTone(string analysis) => Diagnostic.Create(
        "hb.electrothermal.multitone", DiagnosticSeverity.Error,
        "HB '{analysis}': the electrothermal loop (ThermalDevices) runs on single-tone harmonic balance only.",
        ("analysis", analysis));

    /// <summary>An absolute-temperature thermal pin the design wires to its own network.</summary>
    public static Diagnostic WiredThermalPin(string analysis, string device, string net) => Diagnostic.Create(
        "hb.electrothermal.wired-thermal-pin", DiagnosticSeverity.Error,
        "HB '{analysis}': '{device}' takes its junction temperature from its thermal pin, and the design wires that pin " +
        "('{net}') to its own thermal network, so the design already closes this device's loop. Leave the pin unconnected, " +
        "or leave the device out of ThermalDevices.",
        ("analysis", analysis), ("device", device), ("net", net));

    /// <summary>The key the not-converged warning is reported once under.</summary>
    public const string NotConvergedKey = "hb.electrothermal.not-converged";

    /// <summary>The loop stopped at ThermalMaxIter.</summary>
    public static Diagnostic NotConverged(int iterations, double residualK, double tolK) => Diagnostic.Create(
        "hb.electrothermal.not-converged", DiagnosticSeverity.Warning,
        "Electrothermal: not converged after {iterations} iteration(s); the temperatures still move by {residual} K (ThermalTol " +
        "{tol} K). Raise ThermalMaxIter, or lower ThermalDamping when they oscillate.",
        ("iterations", iterations), ("residual", G(residualK)), ("tol", G(tolK)));

    /// <summary>A device past the implausible junction temperature: thermal runaway.</summary>
    public static Diagnostic Runaway(string device, double limitC) => Diagnostic.Create(
        "hb.electrothermal.runaway", DiagnosticSeverity.Warning,
        "Electrothermal: '{device}' passes {limit} °C, so this point has no thermal steady state (thermal runaway: the loop " +
        "gain R·dP/dT is at least 1). Its DeviceTemp is NaN.",
        ("device", device), ("limit", G(limitC)));

    /// <summary>A harmonic-balance solve inside the loop that did not converge.</summary>
    public static Diagnostic HbFailed(int iteration) => Diagnostic.Create(
        "hb.electrothermal.hb-failed", DiagnosticSeverity.Warning,
        "Electrothermal: the harmonic-balance solve of iteration {iteration} did not converge, so the loop stopped; DeviceTemp " +
        "is NaN.",
        ("iteration", iteration));

    /// <summary>The run's one line: iterations, residual, and each device's temperature and dissipation.</summary>
    public static Diagnostic Summary(int iterations, double residualK, string[] devices, double[] tempC, double[] powerW, string? rthFile)
        => Diagnostic.Create(
            "hb.electrothermal.summary", DiagnosticSeverity.Info,
            "Electrothermal: {iterations} iteration(s), residual {residual} K; {devices}.{file}",
            ("iterations", iterations), ("residual", G(residualK)),
            ("devices", string.Join(", ", devices.Select((d, i) =>
                $"{d} {tempC[i].ToString("F1", CultureInfo.InvariantCulture)} °C ({G(powerW[i])} W)"))),
            ("file", rthFile is null ? "" : $" Rth from '{rthFile}' is held constant (with k(T) on, the tangent at the thermal setup's first point)."));

    /// <summary>A device that heats itself in its own model, whose diagonal entry the loop does not add.</summary>
    public static Diagnostic SelfHeatingDiagonal(string device, double rthCPerW) => Diagnostic.Create(
        "hb.electrothermal.self-heating-diagonal", DiagnosticSeverity.Info,
        "Electrothermal: '{device}' heats itself in its own model, so Rth's diagonal entry for it ({rth} °C/W) is not added; " +
        "the loop adds only the other devices' heat to it.",
        ("device", device), ("rth", G(rthCPerW)));
}

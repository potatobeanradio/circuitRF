// brief VCK-1 R-vck1-1 — hands the VACASK solver (briefs VCK-2/3) the one thing it needs from this layer: which VACASK to run, as
// discovery finds it (SolverDiscovery.Vacask: Settings, CIRCUITRF_VACASK, circuitRF's own install, PATH, the default
// directories). Beside NgspiceLocator and read the same way — at the moment a run needs it, so an install that has just finished,
// or a path just set in Settings, is the one used, with no restart. There is no module initializer here: NgspiceLocator fills
// a seam src/Engine declares for its runner, and VACASK's runner arrives with VCK-3, which declares its own.

using CircuitRF.Design.Em3d;

namespace CircuitRF.Design.Circuit;

/// <summary>The VACASK a run uses: its path, its version, and the Verilog-A compiler found beside it.</summary>
/// <param name="Path">The <c>vacask</c> program.</param>
/// <param name="Version">What it printed, <c>0.3.4</c>.</param>
/// <param name="CompilerPath">The Verilog-A compiler it would use, or null when it has none or the one it names does not run: such a
/// copy runs every netlist except circuitRF's own Verilog-A devices.</param>
public sealed record VacaskProgram(string Path, string Version, string? CompilerPath);

/// <summary>The VACASK a run with <c>Solver=vacask</c> uses: the one discovery finds and would run.</summary>
public static class VacaskLocator
{
    /// <summary>The VACASK discovery finds, or null when there is none usable: none found, its path gone, or one that does not run
    /// and answer (a missing library, a C library below what it needs).</summary>
    public static VacaskProgram? Find()
    {
        var d = SolverDiscovery.Vacask;
        return d.Find(out _) is { } found
            ? new VacaskProgram(found.Path, found.Version, found.Compiler is { Runs: true } c ? c.Path : null)
            : null;
    }
}

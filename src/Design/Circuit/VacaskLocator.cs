// brief VCK-1 R-vck1-1 — hands the VACASK solver (briefs VCK-2/3) the one thing it needs from this layer: which VACASK to run, as
// discovery finds it (SolverDiscovery.Vacask: Settings, CIRCUITRF_VACASK, circuitRF's own install, PATH, the default
// directories). Beside NgspiceLocator and read the same way — at the moment a run needs it, so an install that has just finished,
// or a path just set in Settings, is the one used, with no restart. brief VCK-3: a MODULE INITIALIZER fills the seam
// VacaskRunner declares in src/Engine, as NgspiceLocator fills its runner's.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Vacask;

namespace CircuitRF.Design.Circuit;

/// <summary>The VACASK a run with <c>Solver=vacask</c> uses: the one discovery finds and would run.</summary>
public static class VacaskLocator
{
    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255:The 'ModuleInitializer' attribute should not be used in libraries",
                     Justification = "Fills a seam src/Engine declares; see the comment above.")]
    internal static void Install() => VacaskRunner.Locator = Find;

    /// <summary>Makes sure the seam is filled. A module initializer runs when the first type of its assembly is touched, and a verb
    /// that reaches the runner without touching this assembly first (the <c>dc</c> and <c>sparam</c> verbs run the engine directly)
    /// would otherwise find no locator.</summary>
    public static void Ensure() => RuntimeHelpers.RunModuleConstructor(typeof(VacaskLocator).Module.ModuleHandle);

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

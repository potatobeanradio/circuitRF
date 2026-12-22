using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// The solver a NEW analysis on a schematic starts with, chosen in Settings ▸ Solvers beside the preferred layout and 3D solvers
/// (<see cref="Layout.Em.EmSolverPreference"/>). Per user, in AppPreferences. An analysis type the solver does not run, or a solver
/// that is not installed, starts on circuitRF instead (<see cref="SolverRowViewModel.StartNew"/>). It never changes a saved analysis.
/// </summary>
public static class CircuitSolverPreference
{
    /// <summary>Test seam: a test never writes the real preferences file.</summary>
    internal static bool TestOverrideActive;
    internal static string? TestStore;

    /// <summary>The solvers the setting lists, in order, by their <c>Solver=</c> key.</summary>
    public static IReadOnlyList<string> Choices { get; } = [Analysis.SolverNative, Analysis.SolverVacask, Analysis.SolverNgspice];

    /// <summary>The preferred solver's <c>Solver=</c> key: circuitRF's own (<see cref="Analysis.SolverNative"/>) when none is stored,
    /// or when what is stored is not one of <see cref="Choices"/>.</summary>
    public static string Current
    {
        get
        {
            string? stored = TestOverrideActive ? TestStore : AppPreferencesIo.Load().CircuitPreferredSolver;
            return Choices.FirstOrDefault(c => c.Equals(stored, StringComparison.OrdinalIgnoreCase)) ?? Analysis.SolverNative;
        }
        set
        {
            string? stored = value == Analysis.SolverNative ? null : value;
            if (TestOverrideActive) TestStore = stored;
            else AppPreferencesIo.Update(p => p.CircuitPreferredSolver = stored);
        }
    }
}

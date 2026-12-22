using CircuitRF.Core.Design;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.Transient;
using CircuitRF.Engine.Vacask;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>Settings ▸ Solvers ▸ Preferred circuit solver: what a new analysis starts on.</summary>
[Collection("VACASK live")]   // its classes stub the same solver discovery
public sealed class CircuitSolverPreferenceTests : IDisposable
{
    private static readonly VacaskProgram Vacask = new("/opt/vacask/bin/vacask", "0.3.4", null);
    private static readonly NgspiceProgram Ngspice = new("/opt/ngspice/bin/ngspice", "47");

    public CircuitSolverPreferenceTests() => (CircuitSolverPreference.TestOverrideActive, CircuitSolverPreference.TestStore) = (true, null);
    public void Dispose()
    {
        (CircuitSolverPreference.TestOverrideActive, CircuitSolverPreference.TestStore) = (false, null);
        Stub(null, null);
    }

    private static void Stub(NgspiceProgram? ng, VacaskProgram? vk) { NgspiceAvailability.Set(ng); VacaskAvailability.Set(vk); }

    /// <summary>The solver of the analysis a new card of this type commits.</summary>
    private static string NewOn(AnalysisEditorViewModel.AnalysisKind kind)
        => Analysis.SolverOf(new AnalysisEditorViewModel(new SchematicEditModel(), kind, preferredSolver: CircuitSolverPreference.Current).BuildAnalyses()![0]);

    [Fact]
    public void TheSettingListsCircuitRfThenVacaskThenNgspice_AndCircuitRfIsStoredAsAbsent()
    {
        Assert.Equal(["circuitRF", "VACASK", "ngspice"], CircuitSolverPreference.Choices.Select(SolverRowViewModel.Name));
        Assert.Equal(Analysis.SolverNative, CircuitSolverPreference.Current);
        CircuitSolverPreference.Current = Analysis.SolverVacask;
        Assert.Equal("vacask", CircuitSolverPreference.TestStore);
        CircuitSolverPreference.Current = Analysis.SolverNative;
        Assert.Null(CircuitSolverPreference.TestStore);
    }

    [Fact]
    public void ANewAnalysisStartsOnThePreferredSolver_OrOnCircuitRfWhereItCannotRun()
    {
        Stub(Ngspice, Vacask);
        CircuitSolverPreference.Current = Analysis.SolverNgspice;
        Assert.Equal("ngspice", NewOn(AnalysisEditorViewModel.AnalysisKind.AC));
        Assert.Equal("ngspice", NewOn(AnalysisEditorViewModel.AnalysisKind.DC));
        Assert.Equal("native", NewOn(AnalysisEditorViewModel.AnalysisKind.HB));     // ngspice does not run it
        CircuitSolverPreference.Current = Analysis.SolverVacask;
        Assert.Equal("vacask", NewOn(AnalysisEditorViewModel.AnalysisKind.DC));
        Stub(Ngspice, null);                                                       // not installed
        Assert.Equal("native", NewOn(AnalysisEditorViewModel.AnalysisKind.DC));
    }

    [Fact]
    public void AnAnalysisOpenedForEditing_KeepsItsOwnSolver()
    {
        Stub(Ngspice, Vacask);
        CircuitSolverPreference.Current = Analysis.SolverVacask;
        var model = new SchematicEditModel();
        var dc = new DcAnalysis("DC1");
        model.Analyses.Add(dc);
        Assert.Equal("native", Analysis.SolverOf(new AnalysisEditorViewModel(model, dc).BuildAnalyses()![0]));
    }
}

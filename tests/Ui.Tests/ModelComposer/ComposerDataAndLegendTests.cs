// Issue #120 — the Model Composer: a loadpull file imported as large-signal data with the importer's defaults, a data set
// removed as one undo step, and a legend that names each look of a plot rather than each trace.

using CircuitRF.Design.Modeling;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.ModelComposer;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

public sealed class ComposerDataAndLegendTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>A loadpull file was refused twice over: the importer stated no large-signal measurement, which the reader
    /// requires, and its preview read the file as fitting data. The measurement now follows the file (a loadpull of many
    /// loads, a power sweep of one) and the preview reads it as the import does.</summary>
    [Theory]
    [InlineData("synthetic.lpcwave", LargeSignalMeasurement.Loadpull)]
    [InlineData("synthetic.satwave", LargeSignalMeasurement.PowerSweep)]
    public void ALoadpullFile_ImportsAsLargeSignal_WithTheDialogsDefaults(string file, LargeSignalMeasurement measured)
    {
        string root = Directory.CreateTempSubdirectory("crf-mc-lp-import-").FullName;
        try
        {
            string source = Path.Combine(root, file);
            File.Copy(Path.Combine(RepoRoot(), "testdata", "lpw", file), source);
            var vm = new ModelImportViewModel(Path.Combine(root, "fet.cmc"), new CmcDocument { Kind = CmcKind.Active });
            vm.SetSources([source]);

            Assert.Equal((DataSetKind.LargeSignal, measured), (vm.Kind, vm.Measurement));
            var set = vm.Build(out string? why);
            Assert.True(set is not null, why);
            Assert.Equal(measured, set.Conditions.LargeSignal!.Measurement);
            Assert.False(vm.Refused, vm.Line);      // the preview reads it as the import does, so Import is not greyed
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>A data set is removed as one undo step, and refused while a step's settings name it.</summary>
    [Fact]
    public async Task ADataSet_IsRemoved_AsOneUndoStep_UnlessAStepNamesIt()
    {
        string cmc = ModelComposerCurrentStepTests.Document();
        var vm = await ComposerFixture.Open(cmc);
        string set = vm.Document.DataSets[0].Name;
        int before = vm.Document.DataSets.Count;

        Assert.True(vm.RemoveDataSet(set));
        Assert.DoesNotContain(vm.DataSetRows, r => r.Name == set);
        vm.UndoCommand.Execute(null);
        Assert.Equal(before, vm.Document.DataSets.Count);

        // The current step trains on the DC set by name: removing it would leave the step naming a set that is not there.
        var doc = CmcFile.Read(cmc);
        string dc = doc.DataSets.First(s => s.Kind == DataSetKind.DcIv).Name;
        var steps = (System.Text.Json.Nodes.JsonObject)doc.Steps!.DeepClone();
        var current = (System.Text.Json.Nodes.JsonObject)(steps["Current"] ??= new System.Text.Json.Nodes.JsonObject());
        var settings = (System.Text.Json.Nodes.JsonObject)(current["Settings"] ??= new System.Text.Json.Nodes.JsonObject());
        settings["DataSets"] = new System.Text.Json.Nodes.JsonArray(dc);
        CmcFile.Write(cmc, doc with { Steps = steps });
        var named = await ComposerFixture.Open(cmc);
        Assert.False(named.RemoveDataSet(dc));
        Assert.Contains(dc, named.Document.DataSets.Select(s => s.Name));
    }

    /// <summary>A one-colour family's legend lists one entry per look — the model's line and the measured symbols — named by
    /// what the members' names share once each family value is taken out.</summary>
    [Fact]
    public async Task AFamilysLegend_NamesEachLook_NotEachMember()
    {
        var vm = await ComposerFixture.Open(ModelComposerCurrentStepTests.Document());
        vm.SelectedStep = vm.Steps.First(s => s.Name == "Current");
        vm.SelectedPlotTab = ModelComposerViewModel.OutputTab;
        Assert.True(await vm.FitAsync("current"), vm.StatusText);
        if (vm.PlotsTask is { } t) await t;

        var listed = LegendRenderer.Listed(vm.RectPlot).ToList();
        Assert.Equal(LegendPlacement.Below, vm.RectPlot.Legend);
        Assert.Equal(["model", "measured"], listed.Select(x => x.LegendLabel));
        Assert.True(vm.RectPlot.Traces.Count > listed.Count);
    }
}

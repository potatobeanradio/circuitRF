using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.Modeling.VerilogA;
using CircuitRF.Design.Symbol;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief-modelcomposer-15 R-mc15-8: Export from the window writes the bytes <c>circuitrf model export</c> writes on the same
/// document; the symbol picker offers no 2-pin symbol; its plots are the exported model's I–V; a stale step blocks Export,
/// and Run stale clears it. MC-28 R-mc28-1: Export Verilog-A beside it, blocked by a table constituent with one line.
/// </summary>
public sealed class ModelComposerExportStepTests
{
    private const string Created = "2026-10-20T00:00:00Z";

    private static void Csym(string dir, string name, int pins) =>
        SymbolPersistence.SaveToFile(Path.Combine(dir, name),
            new Symbol([], [.. Enumerable.Range(0, pins).Select(k => new SymbolPin(0, 100 * k, k, $"p{k + 1}"))]));

    [Fact]
    public async Task Export_IsByteIdenticalToTheVerb_AndThePickerHidesTwoPinSymbols()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        Csym(dir, "two.csym", 2);
        Csym(dir, "three.csym", 3);

        var cli = ModelCliFixture.Run(dir, "model", "export", cmc, "-o", Path.Combine(dir, "cli.cmodel"), "--created", Created);
        Assert.True(cli.ExitCode == 0, cli.StdErr);

        var vm = await ComposerFixture.Open(cmc);
        vm.WorkspaceDirectory = dir;
        vm.ExportCreated = Created;
        vm.ExportPath = Path.Combine(dir, "window.cmodel");
        vm.SelectedStep = vm.Steps.First(s => s.Name == "Export");
        Assert.Contains(vm.Symbols, s => s.Value == "three.csym");
        Assert.DoesNotContain(vm.Symbols, s => s.Value == "two.csym");
        vm.SelectedSymbol = vm.Symbols.First(s => s.Value == "");

        Assert.True(await vm.ExportAsync(), vm.StatusText);
        Assert.Equal(File.ReadAllBytes(Path.Combine(dir, "cli.cmodel")), File.ReadAllBytes(Path.Combine(dir, "window.cmodel")));

        // The plots show what is exported — the model's I–V — and nothing about the bias plane.
        Assert.Equal([Ui.ModelComposer.ModelComposerViewModel.OutputTab, Ui.ModelComposer.ModelComposerViewModel.TransferTab], vm.PlotTabs);
    }

    [Fact]
    public async Task AStaleStep_BlocksExport_AndRunStaleClearsIt()
    {
        string cmc = ExportFixture.Document();
        // The charge step fitted to other data: its stamp no longer matches. Small networks keep the re-fit short.
        var doc = CmcFile.Read(cmc);
        var steps = (JsonObject)JsonNode.Parse(doc.Steps!.ToJsonString())!;
        steps["Charge"]![CmcStamps.DataKey] = "0";
        doc = doc with { Steps = steps };
        var q = ChargeFit.Settings(doc);
        doc = ChargeFit.WithSettings(doc, q with { Restarts = 1, Qg = q.Qg with { Hidden = [4], MaxIterations = 150 }, Qd = q.Qd with { Hidden = [4], MaxIterations = 150 } });
        CmcFile.Write(cmc, doc);

        var vm = await ComposerFixture.Open(cmc);
        vm.SelectedStep = vm.Steps.First(s => s.Name == "Export");
        Assert.Equal(["Charge"], vm.Loaded.Stale);
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.Equal("Charge is stale; run it first.", vm.ExportBlocked);
        Assert.False(await vm.ExportAsync());

        Assert.True(await vm.RunStaleAsync(), vm.StatusText);
        Assert.Empty(vm.Loaded.Stale);
        Assert.Equal("", vm.ExportBlocked);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task ExportVerilogA_SitsBesideExport_AndWritesTheModuleBesideTheCmodelPath()
    {
        string axaml = File.ReadAllText(Path.Combine(ModelCliFixture.RepoRoot(), "src", "Ui", "Views", "ModelComposer", "StepsPanelView.axaml"));
        Assert.Matches(new Regex(@"<Button Classes=""tool"" Command=""\{Binding ExportVerilogACommand\}""[\s\S]{0,1200}?<Button Classes=""tool"" Command=""\{Binding ExportCommand\}"""), axaml);

        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        var vm = await ComposerFixture.Open(cmc);
        vm.ExportCreated = Created;
        vm.ExportPath = Path.Combine(dir, "out", "amp.cmodel");
        vm.SelectedStep = vm.Steps.First(s => s.Name == "Export");
        Assert.True(vm.ExportVerilogACommand.CanExecute(null));
        Assert.Equal("", vm.VerilogATables);

        string? suggested = null;
        string written = Path.Combine(dir, "window.va");
        vm.PickVerilogAPath = s => { suggested = s; return Task.FromResult<string?>(written); };
        Assert.True(await vm.ExportVerilogAAsync(), vm.StatusText);
        Assert.Equal(Path.Combine(dir, "out", "amp.va"), suggested);
        Assert.Equal("window.va: module fet", vm.VerilogAResult);

        var r = CmodelVerilogA.Export(cmc, Path.Combine(dir, "inproc.va"), new VerilogAOptions { Created = Created });
        Assert.Equal(File.ReadAllBytes(r.Path), File.ReadAllBytes(written));
    }

    /// <summary>brief-pk-5a R-pk5a-6: a fit whose arrays are not beside the .cmc — the state of a .cmc copied without its
    /// cache folder — is refused naming that folder, so the copy can be mended by copying it.</summary>
    [Fact]
    public void AFitWhoseArraysAreMissing_IsRefusedNamingTheCacheFolder()
    {
        string cmc = ExportFixture.Document();
        var doc = CmcFile.Read(cmc);
        var current = CurrentFit.Record(doc)!;
        doc = CurrentFit.Apply(doc, new CurrentFitResult(CurrentFitSettings.Default,
            current with { Id = Constituent.Table("Id", [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds],
                                                  CircuitRF.Engine.Tests.Composed.RuntimeTestModels.Pentagon), Arrays = "missing" },
            new Dictionary<string, DataCube>()));
        doc = CmcStamps.Stamp(doc, CurrentFit.StepName, CmcStamps.DataDigest(cmc, doc));
        CmcFile.Write(cmc, doc);
        var ex = Assert.Throws<ModelingException>(() => CmodelExport.Assemble(cmc, doc, Path.GetDirectoryName(cmc)!));
        Assert.Contains("fet.cmc-cache", ex.Message);
    }

    /// <summary>brief-pk-5a: pads are data only to a fit that removes them. With every fitted set at the device plane, pads
    /// stated for a probe-plane loadpull leave the steps current; with a set at the probe plane, they stale it.</summary>
    [Fact]
    public void Pads_StaleTheSteps_OnlyWhenAFittedSetIsMeasuredBeforeThem()
    {
        string cmc = ExportFixture.Document();
        var doc = CmcFile.Read(cmc);
        var withPads = doc with { Pads = System.Text.Json.Nodes.JsonNode.Parse("""{"Kind": "TwoPorts", "Gate": "a.s2p", "Drain": "b.s2p"}""") };
        Assert.Equal(CmcStamps.DataDigest(cmc, doc), CmcStamps.DataDigest(cmc, withPads));

        var probe = withPads with { DataSets = [.. withPads.DataSets.Select(s => s with { Conditions = s.Conditions with { ReferencePlane = ReferencePlane.Probe } })] };
        var probeNoPads = probe with { Pads = null };
        Assert.NotEqual(CmcStamps.DataDigest(cmc, probeNoPads), CmcStamps.DataDigest(cmc, probe));
    }

    [Fact]
    public async Task ATableConstituent_BlocksExportVerilogA_WithOneLine_AndNotExport()
    {
        string cmc = ExportFixture.Document();
        var doc = CmcFile.Read(cmc);
        string[] inputs = [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds];
        var domain = CircuitRF.Engine.Tests.Composed.RuntimeTestModels.Pentagon;
        var current = CurrentFit.Record(doc)!;
        doc = CurrentFit.Apply(doc, new CurrentFitResult(CurrentFitSettings.Default,
            current with { Id = Constituent.Table("Id", inputs, domain) }, new Dictionary<string, DataCube>()));
        var charge = ChargeFit.Record(doc)!;
        doc = ChargeFit.Apply(doc, new ChargeFitResult(ChargeFitSettings.Default,
            charge with { Qg = Constituent.Table("Qg", inputs, domain) }, new Dictionary<string, DataCube>()));
        string digest = CmcStamps.DataDigest(cmc, doc);
        doc = CmcStamps.Stamp(CmcStamps.Stamp(doc, CurrentFit.StepName, digest), ChargeFit.StepName, digest);
        CmcFile.Write(cmc, doc);

        var vm = await ComposerFixture.Open(cmc);
        vm.SelectedStep = vm.Steps.First(s => s.Name == "Export");
        Assert.Equal("Id and Qg are tables; Verilog-A export needs ANN or equation constituents.", vm.VerilogATables);
        Assert.Equal(vm.VerilogATables, vm.ExportVerilogABlocked);
        Assert.False(vm.ExportVerilogACommand.CanExecute(null));
        Assert.False(await vm.ExportVerilogAAsync());
        Assert.True(vm.ExportCommand.CanExecute(null));
    }
}

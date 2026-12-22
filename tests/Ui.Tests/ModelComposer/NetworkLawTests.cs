// A network's size parameters and laws, end to end (docs/design/model-composer.md §4.3): the rules written as laws, what a
// network without them still writes, a law through an export, a family's split of one, the refusals, and Verilog-A.

using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.Modeling.VerilogA;
using CircuitRF.Design.Schematic;
using CircuitRF.Core.Tests.Composed;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

public sealed class NetworkLawTests(ITestOutputHelper output)
{
    private const string Law = "Lfix + Lf*N0/N";

    private static string Schematic(string cmc) => Path.Combine(Path.GetDirectoryName(cmc)!, CmcExtrinsic.Network(CmcFile.Read(cmc)).Schematic!);

    private static void EditVars(string csch, Action<List<EditableParameter>> edit)
    {
        var (model, _, cell) = SchematicPersistence.LoadFromFile(csch);
        edit(model.Components.Single(c => c.Symbol == SymbolKind.Var).Parameters);
        SchematicPersistence.SaveToFile(csch, model, cell);
    }

    /// <summary><paramref name="name"/> drawn as a fixed part and a part per finger.</summary>
    private static void DrawLaw(string csch, string name, string fix, string per) => EditVars(csch, vars =>
    {
        int at = vars.FindIndex(p => p.Name == name);
        vars[at] = new EditableParameter { Name = name, Expression = Law };
        vars.Add(new EditableParameter { Name = "Lfix", Expression = fix, Unit = "pH" });
        vars.Add(new EditableParameter { Name = "Lf", Expression = per, Unit = "pH" });
    });

    private static Dictionary<string, double> Elements(ComposedModel m, int n, double widthRatio)
    {
        var core = new Instance("core", "R", [], []);
        var cell = ComposedNetworkTemplate.Build(m).Synthesize("t", n, m.BasePeriphery.Fingers, 1, core, widthRatio: widthRatio);
        return cell.Instances.Where(i => i != core).SelectMany(i => i.Overrides.Select(o => (Key: $"{i.InstanceName}.{o.Name}", o.Expression)))
                   .Where(x => double.TryParse(x.Expression, out _)).ToDictionary(x => x.Key, x => double.Parse(x.Expression));
    }

    [Fact]
    public void RulesWrittenAsLaws_GiveTheSameNetworkAtEverySize_AndMoveTheSettings()
    {
        string cmc = ExportFixture.Document();
        var doc = CmcFile.Read(cmc);
        var n = CmcExtrinsic.Network(doc);
        CmcFile.Write(cmc, CmcExtrinsic.With(doc, n with
        {
            Variables = n.Variables.ToDictionary(v => v.Key, v => v.Key switch
            {
                "Ld" => v.Value with { Scaling = PeripheryScaling.PerWidth, Lock = true, Max = 1e-10 },
                "Lg" => v.Value with { Tie = new VariableTie("Ls", 7) },
                "Cpgi" => v.Value with { Scaling = PeripheryScaling.PerEffectivePeriphery },
                _ => v.Value,
            }),
        }));
        string dir = Path.GetDirectoryName(cmc)!;
        var before = CmodelExport.Assemble(cmc, CmcFile.Read(cmc), dir);

        NetworkLawRewrite.RunFile(cmc);

        doc = CmcFile.Read(cmc);
        n = CmcExtrinsic.Network(doc);
        Assert.Empty(CmcStamps.StaleSteps(cmc, doc));      // the network is the one the steps were computed through
        Assert.False(n.Variables.ContainsKey("Ld"));
        Assert.True(n.Variables["Ld0"] is { Lock: true, Max: 1e-10 });
        Assert.Equal("Ls0", n.Variables["Lg0"].Tie!.To);
        var after = CmodelExport.Assemble(cmc, doc, dir);
        Assert.Equal(["Cpgi"], after.Network.Scaling.Select(s => s.Variable));   // a law has no width offset to read
        Assert.Equal(NetworkSize.Names, after.Network.SizeParameters);
        foreach (var (fingers, w) in new[] { (4, 1.0), (10, 0.6), (100, 1.7) })
        {
            var (a, b) = (Elements(before, fingers, w), Elements(after, fingers, w));
            Assert.Equal(a.Keys, b.Keys);
            Assert.All(a, x => Assert.Equal(1.0, b[x.Key] / x.Value, 1e-12));
        }
    }

    [Fact]
    public void WithoutASizeParameter_AModelIsVersion1_AndADrawnNIsAnOrdinaryValue()
    {
        string cmc = ExportFixture.Document(), dir = Path.GetDirectoryName(cmc)!;
        string loose = StockNetworks.CopyInto(dir, "gan-two-shell");
        EditVars(loose, vars =>
        {
            vars.Add(new EditableParameter { Name = "N", Expression = "2" });
            vars.Single(p => p.Name == "Ls").Expression = "2.5*N";
        });
        var doc = ModelCommands.UseNetworkFile(CmcFile.Read(cmc), cmc, loose);
        var network = CmodelExport.Network(dir, doc);
        Assert.Empty(network.SizeParameters);
        Assert.Contains(ComposedNetworkTemplate.Build(network).Variables, v => v is { Name: "N", Value: 2 });
        Assert.Equal(1, (CmodelFile.Read(ComposedTestModels.WriteTemp(ComposedTestModels.Model() with { Network = network }, "n.cmodel"))).FormatVersion);

        // Drawn in a cell that declares N, the drawing still wins.
        EditVars(Schematic(cmc), vars => vars.Add(new EditableParameter { Name = "N", Expression = "2" }));
        Assert.DoesNotContain("N", SixPinNetwork.Of(dir, CmcFile.Read(cmc))!.SizeParameters);
    }

    [Fact]
    public void ADrawnLaw_SurvivesTheExport_AndIsEvaluatedWhereTheModelIsPlaced_InVerilogAToo()
    {
        string cmc = ExportFixture.Document(), dir = Path.GetDirectoryName(cmc)!;
        DrawLaw(Schematic(cmc), "Ld", "10", "42");
        var doc = CmcFile.Read(cmc);
        Assert.Contains(CurrentFit.StepName, CmcStamps.StaleSteps(cmc, doc));      // computed through another network
        doc = CmcStamps.Restamp(cmc, doc, []);
        CmcFile.Write(cmc, doc);

        string path = Path.Combine(dir, "gan.cmodel");
        CmodelFile.Write(CmodelExport.Assemble(cmc, doc, dir), path);
        var model = CmodelFile.Read(path);
        Assert.Equal(ComposedModel.SizedNetworkVersion, model.FormatVersion);
        Assert.Contains("Ld=Lfix + Lf*N0/N", model.Network.Netlist.Replace("Ld = ", "Ld="));

        double Placed(int fingers)
        {
            var (lib, tb) = new CnlReader().Read($"V:VD d 0 Vdc=5\nV:VG g 0 Vdc=0\nComposedFET:X1 g d 0 File=\"{path}\" N={fingers}\n");
            using var nl = new Elaborator(lib).Elaborate(tb);
            var l = nl.Components.Single(c => c.InstancePath == "X1.L2");
            return l.Parameters["L"].AsReal();
        }
        Assert.Equal(52e-12, Placed(4), 1e-18);
        Assert.Equal(11.68e-12, Placed(100), 1e-18);

        // The Verilog-A assigns the same law over the module's N.
        string va = CmodelVerilogA.Write(model, new VerilogAOptions { SourceName = "gan.cmodel" });
        string law = Regex.Match(va, @"^\s*Ld = (.+?);", RegexOptions.Multiline).Groups[1].Value;
        var scope = new Scope("va");
        scope.Bind("N", "100");
        foreach (string c in new[] { "Lfix", "Lf" }) scope.Bind(c, Regex.Match(va, $@"parameter real {c} = (\S+?)[ ;]").Groups[1].Value);
        Assert.Equal(11.68e-12, new Evaluator().Eval(law, scope).AsReal(), 1e-18);

        // A law that is no number at the size placed is refused there, by name.
        EditVars(Schematic(cmc), vars => vars.Single(p => p.Name == "Ld").Expression = "Lfix + Lf*N0/(N-8)");
        CmodelFile.Write(CmodelExport.Assemble(cmc, CmcStamps.Restamp(cmc, CmcFile.Read(cmc), []), dir), path);
        var ex = Assert.Throws<ParameterRefusalException>(() => Placed(8));
        output.WriteLine(ex.Message);
        Assert.StartsWith("'X1': the network's Ld = Lfix + Lf*N0/(N-8) is ", ex.Message);
        Assert.Contains("at N = 8, W = 125 um", ex.Message);
    }

    [Fact]
    public void ALawOneSizeCannotSplit_AndARuleOnACoefficient_AreRefused()
    {
        string cmc = ExportFixture.Document(), dir = Path.GetDirectoryName(cmc)!;
        DrawLaw(Schematic(cmc), "Ld", "10", "42");
        var doc = CmcFile.Read(cmc);
        var data = new CmcCache(cmc).Open(doc).Data;
        var ex = Assert.Throws<ModelingException>(() => NetworkFit.Run(cmc, doc, data));
        Assert.Equal("Network: Lfix and Lf cannot be told apart in Ld = Lfix + Lf*N0/N at one size (4 × 125 µm). Lock one of them, or add data of a device with another finger count.", ex.Message);

        var n = CmcExtrinsic.Network(doc);
        var ruled = new Dictionary<string, NetworkVariableSettings>(n.Variables) { ["Lf"] = new() { Scaling = PeripheryScaling.PerFingerInverse } };
        ex = Assert.Throws<ModelingException>(() => SixPinNetwork.Of(dir, CmcExtrinsic.With(doc, n with { Variables = ruled })));
        Assert.Contains("Lf is a coefficient of Ld, which already scales it with the size", ex.Message);
    }

    /// <summary>The switch family with a source and drain lead of a fixed length and a part per finger, 8 pH + 12 pH·N0/N: the
    /// shape no named rule has.</summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public void AFamily_FindsTheSplitOfALaw_WhereNoNamedRuleFits()
    {
        const double Lfix = 8e-12, Lf = 12e-12;
        var b = SyntheticSwitchFamily.Base;
        IReadOnlyDictionary<string, double> Truth(DeviceSize z) => new Dictionary<string, double> { ["Ls"] = Lfix + Lf * b.Fingers / z.Fingers };
        DeviceSize[] sizes = [new(2, 50e-6), b, new(6, 50e-6), new(8, 50e-6)];
        var fit = new NetworkFitSettings { Method = NetworkFitMethod.ColdFet, PinchOffCds = true };
        NetworkFitResult Fit(bool law, out string cmc, out CmcDocument doc, out Dictionary<string, NormalisedData> data)
        {
            (cmc, doc, data) = SyntheticSwitchFamily.Document(sizes, fit, values: Truth, heldOut: "6x50um");
            if (law)
            {
                CmcFile.Write(cmc, doc);
                DrawLaw(Schematic(cmc), "Ls", "12", "12");
                var n = CmcExtrinsic.Network(doc);
                // The other lead is the same law, a tie 1:1 as the others are, drawn rather than stated.
                EditVars(Schematic(cmc), vars => (vars.Single(p => p.Name == "Ld").Expression, vars.Single(p => p.Name == "Ld").Unit) = ("Ls", ""));
                doc = CmcExtrinsic.With(doc, n with { Variables = n.Variables.Where(v => v.Key is not ("Ls" or "Ld")).ToDictionary() });
            }
            var r = NetworkFit.Run(cmc, doc, data);
            foreach (string line in r.FamilyLines) output.WriteLine(line);
            return r;
        }
        double ruled = Fit(law: false, out _, out _, out _).Cost;
        var found = Fit(law: true, out string cmc, out var doc, out _);
        output.WriteLine($"Lfix {found.Values["Lfix"]:G5}, Lf {found.Values["Lf"]:G5}; cost {found.Cost:G4} against {ruled:G4} with the best named rule");
        Assert.Equal(1.0, found.Values["Lfix"] / Lfix, 0.05);
        Assert.Equal(1.0, found.Values["Lf"] / Lf, 0.05);
        Assert.True(found.Cost < ruled / 2, $"cost {found.Cost} against {ruled}");

        // The held-out size, which trained nothing.
        var network = SixPinNetwork.Of(Path.GetDirectoryName(cmc)!, doc)!;
        var held = network.AtSize(found.Values, v => found.Rules!.GetValueOrDefault(v, PeripheryScaling.Fixed), sizes[2]);
        Assert.Equal(1.0, held["Ls"] / Truth(sizes[2])["Ls"], 0.02);
    }
}

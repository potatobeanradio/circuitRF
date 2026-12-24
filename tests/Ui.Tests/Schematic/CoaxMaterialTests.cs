// A COAX that names its materials runs as one that states their numbers, from a schematic and from a netlist, and a name nobody has is refused.

using System.Numerics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Ui.LineCalc;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Tests.Schematic;

public sealed class CoaxMaterialTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-coaxmat-" + Guid.NewGuid().ToString("N")[..12]);

    public CoaxMaterialTests()
    {
        Directory.CreateDirectory(_root);
        var tech = PlanarLineInjectionTests.FourLayer();
        tech.Materials =
        [
            new() { Name = "Solid fill", Epsr = 2.05, TanD = 0.0004 }, new() { Name = "Plain metal", Sigma20 = 1.5e7 },
            new() { Name = "Crystal", Epsr = 9, EpsrTensor = [9, 9, 11] }, new() { Name = "Ferrite", Epsr = 12, Mur = 40 },
        ];
        TechPersistence.SaveToFile(Path.Combine(_root, "four.ctech"), tech);
        MaterialLibraryPersistence.SaveToFile(Path.Combine(_root, "cables.cmat"), [new() { Name = "Solid fill", Epsr = 1.4, TanD = 0.00005 }]);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "four.ctech" });
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private const string Ports = "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\n";

    private Complex[] Run(string line)
    {
        string file = Path.Combine(_root, "run.cnl");
        File.WriteAllText(file, Ports + line + "\n");
        var (lib, tb) = CnlTechnologyBinding.ReadFile(file);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var s = SParameterEngine.Run(nl, [1e9, 6e9])["S"];
        return [(Complex)s[0, 0, 0], (Complex)s[0, 1, 0], (Complex)s[1, 0, 0], (Complex)s[1, 1, 0]];
    }

    private (SchematicEditModel Model, EditableComponent Line) Drawn(params (string Name, string Value)[] names)
    {
        var c = new EditableComponent { InstanceName = "TL1", Symbol = SymbolKind.Coax };
        foreach (var d in ComponentTypeRegistry.DefaultParameters(SymbolKind.Coax, 2))
            c.Parameters.Add(new EditableParameter { Name = d.Name, Expression = d.Expression, Unit = d.Unit, ShowOnSchematic = d.ShowOnSchematic, Dimension = d.Dimension });
        foreach (var (name, value) in names)
            if (CoaxMaterials.IsMaterialRow(name)) c = CoaxMaterials.Choose(c, name, value);
            else c.Parameters.Single(p => p.Name == name).Expression = value;
        var model = new SchematicEditModel { SchematicDirectory = _root };
        model.Components.Add(c);
        return (model, c);
    }

    private static string Line(SchematicEditModel model)
    {
        var i = NetExtractor.Extract(model).TestBench.Instances.Single(x => x.InstanceName == "TL1");
        return "COAX:TL1 a b " + string.Join(" ", i.Overrides.Select(o => $"{o.Name}={o.Expression}{(o.Unit is { } u ? " " + u : "")}"));
    }

    [Fact]
    public void ANamedMaterial_RunsAsItsNumbers_FromASchematicAndANetlist()
    {
        const string Size = "COAX:TL1 a b Di=0.91 mm Do=3.05 mm L=10 mm ";
        var typed = Run(Size + "Er=2.05 TanD=0.0004 Sigma=1.5e7");
        Assert.Equal(typed, Run(Size + "Dielectric=\"Solid fill\" Conductor=\"Plain metal\""));
        Assert.Equal(typed, Run(Line(Drawn((CoaxMaterials.Dielectric, "Solid fill"), (CoaxMaterials.Conductor, "Plain metal")).Model)));

        // The library named is the one looked in, though the technology has that name too
        var foam = Run(Size + "Er=1.4 TanD=0.00005 Sigma=5.8e7");
        Assert.NotEqual(typed, foam);
        Assert.Equal(foam, Run(Size + "Dielectric=\"Solid fill\" MaterialLibrary=cables.cmat Sigma=5.8e7"));
        Assert.Equal(foam, Run(Line(Drawn((CoaxMaterials.Library, "cables.cmat"), (CoaxMaterials.Dielectric, "Solid fill")).Model)));
    }

    [Theory]
    [InlineData("Dielectric=Nothing", "'Nothing' is not in the technology")]
    [InlineData("Dielectric=\"Solid fill\" Er=2", "states Dielectric and Er")]
    [InlineData("Dielectric=Crystal", "depends on direction")]
    [InlineData("Dielectric=Ferrite", "is magnetic")]
    [InlineData("Dielectric=\"Plain metal\"", "has no εr")]
    [InlineData("Conductor=Crystal", "has no conductivity")]
    [InlineData("Dielectric=X MaterialLibrary=gone.cmat", "cannot be read")]
    public void WhatCannotBeUsed_IsRefused(string rows, string why) =>
        Assert.Contains(why, Assert.Throws<InvalidOperationException>(() => Run("COAX:TL1 a b Di=1 mm Do=3 mm L=10 mm " + rows)).Message);

    [Fact]
    public void AnUnknownNameInASchematic_IsReported_AndTheRunIsRefused()
    {
        string line = Line(Drawn((CoaxMaterials.Dielectric, "Nothing")).Model);
        Assert.Contains("'Nothing' is not in", Assert.Throws<InvalidOperationException>(() => Run(line)).Message);
    }

    [Fact]
    public void ChoosingAMaterial_SetsTheTypedNumbersAside_AndTypedBringsThemBack()
    {
        var (_, c) = Drawn(("Er", "2.3"));
        string Rows(EditableComponent x) => string.Join("|", x.Parameters.Select(p => $"{p.Name}={p.Expression}{p.Unit}{p.ShowOnSchematic}"));
        var named = CoaxMaterials.Choose(c, CoaxMaterials.Dielectric, "Solid fill");
        Assert.DoesNotContain(named.Parameters, p => p.Name is "Er" or "TanD");
        Assert.Contains(named.Parameters, p => p is { Name: CoaxMaterials.Dielectric, ShowOnSchematic: true });
        var back = CoaxMaterials.Choose(named, CoaxMaterials.Dielectric, "");
        Assert.Equal(Rows(c), Rows(back));
        Assert.Empty(back.SwapRemembered);

        // And across another line type
        var ctx = new LineTypeSwapContext(PlanarLineInjectionTests.FourLayer(), 6e9);
        var there = LineTypeSwap.Swap(c, SymbolKind.Tline, ctx).Component!;
        Assert.Equal(Rows(c), Rows(LineTypeSwap.Swap(there, SymbolKind.Coax, ctx).Component!));
    }

    [Fact]
    public void TheCalculator_NamesAMaterial_AndTypingOverItsNumberStopsNamingIt()
    {
        var (model, c) = Drawn();
        var sch = new SchematicViewModel(model);
        var calc = new LineCalcViewModel(SchematicTechnology.Of(model), LayoutUnit.Mil, "GHz", LineCalcInstance.Of(sch, c).Instance);
        Assert.Equal(["Typed", "Solid fill"], calc.Dielectrics);
        calc.CableDielectric = "Solid fill";
        Assert.Equal((2.05, 0.0004), (calc["Er"].Value!.Value, calc["TanD"].Value!.Value));
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.Equal("Solid fill", CoaxMaterials.Named(c, CoaxMaterials.Dielectric));

        calc = new LineCalcViewModel(SchematicTechnology.Of(model), LayoutUnit.Mil, "GHz", LineCalcInstance.Of(sch, c).Instance);
        Assert.Equal(("Solid fill", 2.05), (calc.CableDielectric, calc["Er"].Value!.Value));
        calc["Er"].Text = "3";
        Assert.Equal("Typed", calc.CableDielectric);
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.Null(CoaxMaterials.Named(c, CoaxMaterials.Dielectric));
        Assert.Equal(["3", "0.0004"], new[] { "Er", "TanD" }.Select(n => c.Parameters.Single(p => p.Name == n).Expression));
        sch.UndoRedo.Undo();
        sch.UndoRedo.Undo();
        Assert.Equal("2.1", c.Parameters.Single(p => p.Name == "Er").Expression);

        // Placed where the technology has it, by name; elsewhere, by its numbers
        var fresh = new LineCalcViewModel(SchematicTechnology.Of(model)) { Element = LineCalcElements.Of(LineCalcPart.Coaxial) };
        fresh.CableDielectric = "Solid fill";
        Assert.Equal("Solid fill", CoaxMaterials.Named(fresh.NameMaterials(fresh.PartToPlace()!, SchematicTechnology.Of(model)), CoaxMaterials.Dielectric));
        Assert.Equal("2.05", fresh.NameMaterials(fresh.PartToPlace()!, null).Parameters.Single(p => p.Name == "Er").Expression);
        Assert.Contains("Solid fill", CircuitRF.Design.ThreeD.C3dFragment.Serialize(fresh.SolidLine(null).Copy));
    }
}

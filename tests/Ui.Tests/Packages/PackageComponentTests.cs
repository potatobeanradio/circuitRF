using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Packages;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests.Packages;

/// <summary>The Package component: one part whose pins, symbol, model and land pattern follow the type it names.</summary>
public sealed class PackageComponentTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-package-").FullName;

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best-effort */ } }

    private static EditableComponent Package(string type, string name = "PKG1", params (string Name, string Value, string Unit)[] extra)
    {
        var comp = new EditableComponent { Symbol = SymbolKind.Package, InstanceName = name };
        foreach (var p in ComponentTypeRegistry.DefaultParameters(SymbolKind.Package, 0))
            comp.Parameters.Add(new EditableParameter { Name = p.Name, Expression = p.Name == "Package" ? type : p.Expression, Unit = p.Unit });
        foreach (var (n, v, u) in extra) comp.Parameters.Add(new EditableParameter { Name = n, Expression = v, Unit = u });
        return comp;
    }

    /// <summary>Every type: two pins per lead and for the pad, on the grid and apart, named alike on the symbol, in the model and
    /// on the land pattern.</summary>
    [Fact]
    public void EveryTypeHasItsOwnPinsAndTheSameNamesEverywhere()
    {
        foreach (var type in PackageTypes.All)
        {
            var comp = Package(type.Name);
            var pins = SymbolPortDefs.For(comp);
            Assert.Equal(type.PinCount, comp.PortCount);
            Assert.Equal(type.OuterPinCount, comp.EffectivePortCount);
            Assert.Equal(type.PinNames, pins.Select(p => p.Name));
            Assert.Equal(pins.Length, pins.Select(p => (p.LocalX, p.LocalY)).Distinct().Count());
            Assert.All(pins, p => Assert.True(p.LocalX % 100 == 0 && p.LocalY % 100 == 0, $"{type.Name} {p.Name} is off the grid"));
            Assert.Equal(type.PinCount, BuiltInSymbols.PrimitivesForPackage(type).Pins.Count);
            Assert.Equal(type.PinNames, PackageModel.Create(type.Name, _ => null).TerminalNames);
            Assert.All(type.Leads, l => Assert.InRange(l.Inductance, 0.02e-9, 3e-9));
            Assert.All(type.Leads, l => Assert.InRange(l.Capacitance, 0, 10e-12));

            Assert.Equal($"smt:{type.Name}@N", comp.Footprint);
            Assert.True(FootprintRef.TryParse(comp.Footprint, out var lands, out _));
            Assert.Equal(type.BoardPinCount, lands!.PadCount);
            Assert.Equal(comp.BoardPortCount, lands.PadCount);
        }
    }

    /// <summary>The type, blank estimates and one lead's own value survive the netlist and come back as the same part.</summary>
    [Fact]
    public void ThePartExtractsAndComesBackFromItsNetlist()
    {
        var model = new SchematicEditModel();
        model.Components.Add(Package("DFN-4.5x4-6", extra: [("L[2]", "0.3", "nH")]));
        string cnl = CnlWriter.Write(NetExtractor.Extract(model, "t").TestBench);
        string line = cnl.Split('\n').Single(l => l.StartsWith("Package:PKG1", StringComparison.Ordinal));
        Assert.Contains("Package=DFN-4.5x4-6", line);
        Assert.Contains("L[2]=0.3 nH", line);
        Assert.DoesNotContain("L= ", line + " ");
        Assert.DoesNotContain("C=", line);

        var (lib, bench) = new CnlReader().Read(cnl);
        Assert.Equal(14, bench.Instances.Single().NetBindings.Count);
        var drawn = NetlistSchematic.Build(lib, bench).Schematic!.Components.Single(c => c.Symbol == SymbolKind.Package);
        Assert.Equal("DFN-4.5x4-6", drawn.PackageType()!.Name);
    }

    /// <summary>A cutout package's flange has no land, so it is easily left unwired; then every lead's capacitance returns nowhere, and
    /// elaboration says so. Grounded, it says nothing.</summary>
    [Fact]
    public void AnUnwiredFlangeIsReported()
    {
        static IReadOnlyList<string> Warnings(SchematicEditModel m)
        {
            var (lib, bench) = new CnlReader().Read(CnlWriter.Write(NetExtractor.Extract(m, "t").TestBench));
            return new CircuitRF.Core.Elaboration.Elaborator(lib).Elaborate(bench).Warnings;
        }
        var model = new SchematicEditModel();
        var part = Package("CER-780S-4");
        model.Components.Add(part);
        Assert.Contains(Warnings(model), w => w.Contains("PKG1: its flange (pin S) is connected to nothing", StringComparison.Ordinal));

        var flange = model.PortDefsOf(part).Select(d => model.PortWorldOf(part, d)).ElementAt(part.PackageType()!.Leads.Count);
        model.Components.Add(new EditableComponent { Symbol = SymbolKind.Ground, InstanceName = "GND1", X = flange.X, Y = flange.Y });
        Assert.DoesNotContain(Warnings(model), w => w.Contains("PKG1: its flange", StringComparison.Ordinal));
    }

    /// <summary>A DFN's flange: picked on the schematic, it survives the netlist, follows Update Layout, and is the thickness the pad and the
    /// contacts have in 3D.</summary>
    [Fact]
    public void TheFlangePickedOnTheSchematicIsTheOneIn3D()
    {
        var tech = ShippedTechnologies.Load("pcb-2layer_FR-4_70mil_1oz");
        TechPersistence.SaveToFile(Path.Combine(_root, "t.ctech"), tech);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "t.ctech" });
        string cellDir = CellFolder.CreateCellFolder(_root, "Board");
        string schematicDir = CellFolder.SubFolderPath(cellDir, ViewType.Schematic), layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        var model = new SchematicEditModel { SchematicDirectory = schematicDir };
        var part = Package("DFN-6x5-8");
        model.Components.Add(part);
        var target = new LayoutView();

        double before = part.PackageType()!.Leads[0].Inductance;
        foreach (var (flange, mm) in new[] { ("Typical", 0.2), ("10 mil", 0.254), ("20 mil", 0.508) })
        {
            part.Parameters.Single(p => p.Name == "Flange").Expression = flange;
            SchematicToLayoutGenerator.Run(model, target, schematicDir, _root, layoutDir, tech, "t.ctech", null).Command?.Execute();
            var body = Assert.Single(PlacedPackages.Of(target.Instances, layoutDir, tech)).Body;
            var metal = CircuitRF.Design.Layout.Em3d.PackageSolids.Of(body).Where(s => s.IsMetal).Select(s => CircuitRF.Engine.Em3d.Em3dProblem.Bounds(s.Primitive)).ToList();
            Assert.Equal(9, metal.Count);
            Assert.All(metal, m => Assert.Equal((0, mm * 1e-3), (m.Item3, Math.Round(m.Item6, 9))));
        }

        var (lib, bench) = new CnlReader().Read(CnlWriter.Write(NetExtractor.Extract(model, "t").TestBench));
        var back = NetlistSchematic.Build(lib, bench).Schematic!.Components.Single(c => c.Symbol == SymbolKind.Package);
        Assert.Equal("smt:DFN-6x5-8+20mil@N", back.Footprint);
        var model3 = (PackageModel)new CircuitRF.Core.Elaboration.Elaborator(lib).Elaborate(bench).Components.Single(c => c.Model is PackageModel).Model;
        Assert.True(model3.Package.Leads[0].Inductance < before);
    }

    /// <summary>The die and its wires are drawn in the package's open middle: what is there is clicked, not the package.</summary>
    [Fact]
    public void ThePackageIsClickedOnItsLeadsAndNotInItsMiddle()
    {
        var edit = new SchematicEditModel();
        var die = new EditableComponent { Symbol = SymbolKind.Capacitor, InstanceName = "C1" };
        edit.Components.Add(die);
        var package = Package("QFN-4x4-20");
        edit.Components.Add(package);   // after the die, so on top of it
        var (render, index) = edit.BuildRenderModel();

        Assert.Equal(die.Id, SchematicHitTest.Test(edit, render, index, 0, 0).Id);
        Assert.Equal(SchematicHitTest.HitKind.None, SchematicHitTest.Test(edit, render, index, 300, 300).Kind);
        var frame = PackageFrame.Of(package.PackageType()!);
        Assert.Equal(package.Id, SchematicHitTest.Test(edit, render, index, -frame.HalfX - 100, 0).Id);
    }

    /// <summary>Update Layout places the type's land pattern on its outside pins; a cutout package's one line says how deep its carrier's pocket is.</summary>
    [Fact]
    public void UpdateLayoutPlacesTheTypesLandPattern()
    {
        var tech = ShippedTechnologies.Load("pcb-2layer_FR-4_70mil_1oz");
        Directory.CreateDirectory(Path.Combine(_root, "tech"));
        TechPersistence.SaveToFile(Path.Combine(_root, "tech", "t.ctech"), tech);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "tech/t.ctech" });
        CellFolder.CreateCellFolder(_root, "Board");
        string cellDir = Path.Combine(_root, "Board");
        string schematicDir = CellFolder.SubFolderPath(cellDir, ViewType.Schematic), layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);

        var model = new SchematicEditModel { SchematicDirectory = schematicDir };
        model.Components.Add(Package("DFN-4x4-8"));
        model.Components.Add(Package("TO-248-4", "PKG2"));
        var target = new LayoutView();
        var result = SchematicToLayoutGenerator.Run(model, target, schematicDir, _root, layoutDir, tech, "tech/t.ctech", null);
        result.Command!.Execute();

        Assert.Empty(result.NoLayoutWarnings);
        Assert.Equal(["PKG1", "PKG2"], target.Instances.Select(i => i.SchematicId));
        Assert.Contains("DFN-4x4-8@N", target.Instances[0].CellRef);
        Assert.Contains("TO-248-4@N", target.Instances[1].CellRef);
        // 70 mil of board is more than the lead stands above the flange's base.
        Assert.Contains(result.Lines, l => l.Text.Contains("PKG2") && l.Text.Contains("thick") && l.Severity == CircuitRF.Design.Layout.SchematicSync.SchematicLayoutPlanner.ReportSeverity.Warning);
        // The flange's own pin hangs on no ground here, and the board has nothing to join it with.
        Assert.Contains(result.Lines, l => l.Text.Contains("PKG2 pin S") && l.Severity == CircuitRF.Design.Layout.SchematicSync.SchematicLayoutPlanner.ReportSeverity.Warning);
    }
}

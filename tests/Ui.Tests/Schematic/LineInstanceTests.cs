// The Line Calculator opened on a placed line: every part goes there and back unchanged, one change is one undo step, and what is not the
// instance's to change is refused by name.

using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Ui.LineCalc;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Tests.Schematic;

public sealed class LineInstanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-lineinst-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private SchematicViewModel Schematic(bool board = true)
    {
        string dir = Path.Combine(_root, "Cell", "schematic");
        Directory.CreateDirectory(dir);
        if (board) TechPersistence.SaveToFile(Path.Combine(_root, "four.ctech"), PlanarLineInjectionTests.FourLayer());
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = board ? "four.ctech" : null });
        return new SchematicViewModel(new SchematicEditModel { SchematicDirectory = dir });
    }

    private static EditableComponent Add(SchematicViewModel vm, SymbolKind kind, params (string Name, string Expr, string Unit)[] values)
    {
        var c = new EditableComponent { InstanceName = "TL1", Symbol = kind };
        foreach (var dp in ComponentTypeRegistry.DefaultParameters(kind, 2))
            c.Parameters.Add(new EditableParameter
                { Name = dp.Name, Expression = dp.Expression, Unit = dp.Unit, ShowOnSchematic = dp.ShowOnSchematic, Dimension = dp.Dimension });
        foreach (var (name, expr, unit) in values)
        {
            var row = c.Parameters.FirstOrDefault(p => p.Name == name);
            if (row is null) c.Parameters.Add(row = new EditableParameter { Name = name });
            (row.Expression, row.Unit) = (expr, unit);
        }
        vm.EditModel.Components.Add(c);
        return c;
    }

    private static LineCalcViewModel Open(SchematicViewModel vm, EditableComponent c)
    {
        var (instance, refusal) = LineCalcInstance.Of(vm, c);
        Assert.True(instance is not null, refusal);
        return new LineCalcViewModel(SchematicTechnology.Of(vm.EditModel), LayoutUnit.Mil, "MHz", instance);
    }

    private static string Doc(SchematicViewModel vm) => SchematicPersistence.Serialize(vm.EditModel);
    private static string Text(EditableComponent c, string name) => c.Parameters.Single(p => p.Name == name) is var p ? (p.Expression + " " + p.Unit).Trim() : "";

    public static TheoryData<SymbolKind, bool> Kinds()
    {
        var data = new TheoryData<SymbolKind, bool>();
        foreach (var kind in LineCalcParts.Symbols.Values.Distinct()) { data.Add(kind, true); data.Add(kind, false); }
        return data;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryPart_GoesThereAndBack_AndOneChangeIsOneUndoStep(SymbolKind kind, bool board)
    {
        var sch = Schematic(board);
        var c = Add(sch, kind);
        string before = Doc(sch);
        var calc = Open(sch, c);
        Assert.Equal("Line Calculator — TL1", calc.Title);
        Assert.Equal("Update TL1", calc.PlaceText);

        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.Equal(before, Doc(sch));
        Assert.False(sch.UndoRedo.CanUndo);

        var box = calc.Physical.First(b => b.Box.Quantity == LineCalcQuantity.Length && b.Value > 0);
        string row = LineCalcParts.Parameter(kind, box.Key), unit = c.Parameters.Single(p => p.Name == row).Unit;
        double was = box.Value!.Value;
        box.Value = was * 0.75;
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.Equal(unit, c.Parameters.Single(p => p.Name == row).Unit);
        Assert.Equal(was * 0.75, LineInstance.Read(c, sch.EditModel).Reading![box.Key]!.Value, was * 1e-5);
        sch.UndoRedo.Undo();
        Assert.Equal(before, Doc(sch));
    }

    [Fact]
    public void AnotherBoard_IsRefusedByName_UntilItIsReset()
    {
        var sch = Schematic();
        var c = Add(sch, SymbolKind.Mlin);
        string before = Doc(sch);
        var calc = Open(sch, c);
        double er = calc["Er"].Value!.Value;
        calc["Er"].Text = "9.8";
        calc["W"].Text = "20";
        calc.PlaceCommand.Execute(null);
        Assert.True(calc.IsError);
        Assert.StartsWith("εr: not this schematic's substrate", calc.Status);
        Assert.Equal(before, Doc(sch));

        calc.ResetBoardCommand.Execute(null);
        Assert.Equal(er, calc["Er"].Value!.Value);
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.NotEqual(before, Doc(sch));
    }

    [Fact]
    public void ACoaxsDielectric_IsItsOwn()
    {
        var sch = Schematic();
        var c = Add(sch, SymbolKind.Coax);
        var calc = Open(sch, c);
        calc["Er"].Text = "1.4";
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.Equal("1.4", Text(c, "Er"));
    }

    [Fact]
    public void AVariablesRow_ShowsItsValue_AndIsNotWrittenOver()
    {
        var sch = Schematic();
        var var1 = new EditableComponent { InstanceName = "VAR1", Symbol = SymbolKind.Var };
        var1.Parameters.Add(new EditableParameter { Name = "w50", Expression = "0.4", Unit = "mm" });
        sch.EditModel.Components.Add(var1);
        var c = Add(sch, SymbolKind.Mlin, ("W", "w50", ""), ("L", "10", "mm"));
        var calc = Open(sch, c);
        Assert.Equal(0.4e-3, calc["W"].Value!.Value, 1e-12);

        calc["L"].Value = 12e-3;
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.Equal(("w50", "12 mm"), (Text(c, "W"), Text(c, "L")));

        calc["W"].Value = 0.5e-3;
        calc.PlaceCommand.Execute(null);
        Assert.Equal("W is w50. Change it in the schematic.", calc.Status);
        Assert.Equal("w50", Text(c, "W"));
    }

    [Fact]
    public void AnElectricalLength_StaysOne_AndFollowsTheBox()
    {
        var sch = Schematic();
        var c = Add(sch, SymbolKind.Mlin, ("W", "0.4", "mm"));
        c.Parameters.RemoveAll(p => p.Name == "L");
        c.Parameters.Add(new EditableParameter { Name = "E", Expression = "90", Unit = "deg" });
        c.Parameters.Add(new EditableParameter { Name = "F", Expression = "5", Unit = "GHz" });
        string before = Doc(sch);
        var calc = Open(sch, c);
        Assert.Equal(5e9, calc["F"].Value);
        double quarter = calc["L"].Value!.Value;
        calc.PlaceCommand.Execute(null);
        Assert.Equal(before, Doc(sch));

        calc["L"].Value = quarter / 2;
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.DoesNotContain(c.Parameters, p => p.Name == "L");
        Assert.Equal(45, double.Parse(c.Parameters.Single(p => p.Name == "E").Expression, CultureInfo.InvariantCulture), 0.01);
    }

    [Fact]
    public void AnotherLineType_SwapsThePart_AndADifferentPinCountIsRefused()
    {
        var sch = Schematic();
        var c = Add(sch, SymbolKind.Mlin, ("W", "0.4", "mm"), ("L", "10", "mm"));
        string before = Doc(sch);
        var calc = Open(sch, c);
        calc.Element = LineCalcElements.Of(LineCalcPart.GroundedCoplanar);
        Assert.Equal(0.4e-3, calc["W"].Value!.Value, 1e-12);
        calc["G"].Value = 0.3e-3;
        calc.PlaceCommand.Execute(null);
        Assert.False(calc.IsError, calc.Status);
        Assert.Equal((SymbolKind.Cpwg, 0.3e-3), (c.Symbol, LineInstance.Read(c, sch.EditModel).Reading!["G"]!.Value));
        sch.UndoRedo.Undo();
        Assert.Equal(before, Doc(sch));

        calc = Open(sch, c);
        calc.Element = LineCalcElements.Of(LineCalcPart.CoupledMicrostrip);
        calc.PlaceCommand.Execute(null);
        Assert.Contains("its pins differ", calc.Status);
        Assert.Equal(before, Doc(sch));
    }

    [Fact]
    public void EditsOnBothSides_AreKeptApart_AndAMissingPartIsNotWritten()
    {
        var sch = Schematic();
        var c = Add(sch, SymbolKind.Mlin, ("W", "0.4", "mm"), ("L", "10", "mm"));
        var calc = Open(sch, c);
        c.Parameters.Single(p => p.Name == "L").Expression = "20";
        calc["W"].Value = 0.5e-3;
        calc.PlaceCommand.Execute(null);
        Assert.Equal(("0.5 mm", "20 mm"), (Text(c, "W"), Text(c, "L")));

        calc = Open(sch, c);
        c.Parameters.Single(p => p.Name == "W").Expression = "0.7";
        calc["W"].Value = 0.6e-3;
        calc.PlaceCommand.Execute(null);
        Assert.StartsWith("W was changed in the schematic too", calc.Status);

        c.InstanceName = "TL9";
        sch.EditModel.NotifyChanged();
        Assert.Equal("Line Calculator — TL9", calc.Title);
        sch.EditModel.Components.Remove(c);
        calc.PlaceCommand.Execute(null);
        Assert.Equal("TL9 is no longer in an open schematic.", calc.Status);
    }

    [Fact]
    public void TheFieldSolver_ComesFromThePart_AndGoesBackToIt()
    {
        var sch = Schematic();
        var c = Add(sch, SymbolKind.Mlin, (LineFields.Parameter, "yes", ""), (LineFields.EtchParameter, "5", "um"));
        var calc = Open(sch, c);
        Assert.True(calc.Method.Field);
        Assert.Equal(5e-6, calc.Details.Single(d => d.Key == "Etch").Value!.Value, 1e-12);
        calc.Method = calc.Methods.Single(m => !m.Field);
        calc.PlaceCommand.Execute(null);
        Assert.DoesNotContain(c.Parameters, p => p.Name is LineFields.Parameter or LineFields.EtchParameter);
        Assert.False(Open(sch, c).Method.Field);
    }
}

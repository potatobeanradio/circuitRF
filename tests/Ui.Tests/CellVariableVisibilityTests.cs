using System;
using System.IO;
using System.Linq;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>Issue 156: a value set on a placed cell's variable can be shown on the schematic, and is in the unit its row shows.</summary>
public class CellVariableVisibilityTests
{
    /// <summary>A schematic holding X1, a placed cell whose VAR states rr4 as <paramref name="cellValue"/>, and its parameter dialog.</summary>
    private static void With(string cellValue, string expression, string unit, Action<EditableComponent, ParameterEditorViewModel> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "crf-156-" + Guid.NewGuid().ToString("N"));
        try
        {
            string top = Directory.CreateDirectory(Path.Combine(root, "top", "schematic")).FullName, sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(Path.Combine(sub, "schematic"));
            File.WriteAllText(Path.Combine(sub, ".ccell"), """{"FormatVersion":2,"Parameters":[]}""");
            var cell = new SchematicEditModel();
            var var1 = new EditableComponent { Symbol = SymbolKind.Var, InstanceName = "VAR1" };
            var1.Parameters.Add(new EditableParameter { Name = "rr4", Expression = cellValue });
            cell.Components.Add(var1);
            SchematicPersistence.SaveToFile(Path.Combine(sub, "schematic", "sub.csch"), cell);

            var model = new SchematicEditModel { SchematicDirectory = top };
            var x1 = new EditableComponent { Symbol = SymbolKind.Generic, InstanceName = "X1", CellRef = @"..\..\sub" };
            x1.Parameters.Add(new EditableParameter { Name = "rr4", Expression = expression, Unit = unit, ShowOnSchematic = false });
            model.Components.Add(x1);
            var editor = new ParameterEditorViewModel();
            editor.SetTargetDirect(new SchematicViewModel(model), x1, showClose: false);
            check(x1, editor);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void AVariableOfAPlacedCell_CanBeShownOnTheSchematic()
    {
        With("1e6", "300", "", (x1, editor) =>
        {
            var row = Assert.Single(editor.VariableRows);
            Assert.DoesNotContain("rr4 = 300", x1.ToRenderComponent().Labels);
            row.ShowOnSchematic = true;
            Assert.Contains("rr4 = 300", x1.ToRenderComponent().Labels);
            Assert.Equal("sub", x1.ToRenderComponent().Labels[0]);   // a reference saved on Windows, on any system
        });

        // the box itself: the Variables rows have a template of their own
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        string view = File.ReadAllText(Path.Combine(dir!.FullName, "src/Ui/Views/ParameterEditor/ParameterEditorView.axaml"));
        int from = view.IndexOf("{Binding VariableRows}", StringComparison.Ordinal), to = view.IndexOf("</DataTemplate>", from, StringComparison.Ordinal);
        Assert.Contains("IsChecked=\"{Binding ShowOnSchematic}\"", view[from..to]);
    }

    [Theory]
    [InlineData("1 kOhm")]
    [InlineData("1kOhm")]
    public void AValueTypedOverACellsOwn_StartsInTheCellsUnit(string cellValue) => With(cellValue, "", "", (x1, editor) =>
    {
        var p = x1.Parameters.Single(q => q.Name == "rr4");
        ParameterRowViewModel Row() => editor.VariableRows.Single();
        Assert.Equal("kΩ", Row().StagedUnit);
        Assert.Contains("MΩ", Row().UnitOptions);

        Row().StagedExpression = "3"; Row().CommitExpression();
        Assert.Equal(("3", "kΩ"), (p.Expression, p.Unit));
        Row().CommitUnit("Ω");
        Assert.Equal(("3", "Ω"), (p.Expression, p.Unit));
        Row().CommitUnit("None");
        Assert.Equal(("3", ""), (p.Expression, p.Unit));
        Row().StagedExpression = "2 MOhm"; Row().CommitExpression();
        Assert.Equal(("2", "MΩ"), (p.Expression, p.Unit));
        Row().StagedExpression = ""; Row().CommitExpression();   // blank again: the cell's own value
        Assert.Equal(("", ""), (p.Expression, p.Unit));
        Assert.Equal("kΩ", Row().StagedUnit);
    });

    [Fact]
    public void AValueAlreadyStoredWithoutAUnit_IsShownAndKeptWithoutOne() => With("1 kOhm", "300", "", (x1, editor) =>
    {
        var row = editor.VariableRows.Single();
        Assert.Equal("None", row.StagedUnit);
        row.CommitUnit(row.StagedUnit);   // what the list raises as it opens
        Assert.Equal(("300", ""), (x1.Parameters.Single(q => q.Name == "rr4").Expression, x1.Parameters.Single(q => q.Name == "rr4").Unit));
    });
}

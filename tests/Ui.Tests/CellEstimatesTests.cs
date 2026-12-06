using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// A library cell's estimates (<see cref="CcellFile.Estimates"/>): evaluated at an instance's values over the cell's own
/// defaults, in base SI, with an engineering prefix; a stated value with no unit takes the cell's unit; an expression that
/// does not evaluate gives a note rather than a number; and the field is written only when present.
/// </summary>
public sealed class CellEstimatesTests
{
    private static CcellFile Cell() => new()
    {
        Parameters =
        [
            new CcellParameter { Name = "W", DefaultExpression = "20", Unit = "um" },
            new CcellParameter { Name = "L", DefaultExpression = "60", Unit = "um" },
        ],
        Estimates =
        [
            new CcellEstimate { Name = "R", Expression = "37*L/W", Unit = "Ohm" },
            new CcellEstimate { Name = "C", Expression = "2.5e-4*W*L", Unit = "F" },
            new CcellEstimate { Name = "X", Expression = "Q*W", Unit = "H" },
        ],
    };

    [Fact]
    public void Estimates_EvaluateAtTheInstanceOverTheDefaults()
    {
        var rows = CellEstimates.Evaluate(Cell(), []);
        Assert.Equal("≈ 111 Ω", rows[0].Text);           // 37 Ω/sq × 3 sq
        Assert.Equal("≈ 300 fF", rows[1].Text);          // 2.5e-4 F/m² × 1.2e-9 m²
        Assert.Equal("", rows[2].Text);
        Assert.NotNull(rows[2].Note);

        // A stated W, with no unit of its own, is in the cell's unit for it.
        rows = CellEstimates.Evaluate(Cell(), [new EditableParameter { Name = "W", Expression = "10", Unit = "" }]);
        Assert.Equal("≈ 222 Ω", rows[0].Text);
    }

    [Fact]
    public void TheField_IsWrittenOnlyWhenPresent()
    {
        string dir = Directory.CreateTempSubdirectory("crf-est-").FullName;
        string path = Path.Combine(dir, ".ccell");
        CellPersistence.SaveToFile(path, new CcellFile());
        Assert.DoesNotContain("Estimates", File.ReadAllText(path), StringComparison.Ordinal);
        CellPersistence.SaveToFile(path, Cell());
        Assert.Equal("37*L/W", CellPersistence.LoadFromFile(path).Estimates![0].Expression);
    }

    /// <summary>Component Parameters follows what is TYPED into a row, before it commits, and after.</summary>
    [Fact]
    public void TheDialog_FollowsAStagedValue_Live()
    {
        string root = Directory.CreateTempSubdirectory("crf-est-live-").FullName;
        string cellDir = Path.Combine(root, "Film");
        Directory.CreateDirectory(cellDir);
        CellPersistence.SaveToFile(Path.Combine(cellDir, ".ccell"), Cell());
        string schDir = Path.Combine(root, "Top");
        Directory.CreateDirectory(schDir);

        var model = new SchematicEditModel { SchematicDirectory = schDir };
        var comp = new EditableComponent { Symbol = SymbolKind.Generic, InstanceName = "X1", CellRef = "../Film" };
        comp.Parameters.Add(new EditableParameter { Name = "W", Expression = "20", Unit = "um" });
        comp.Parameters.Add(new EditableParameter { Name = "L", Expression = "60", Unit = "um" });
        model.Components.Add(comp);
        var editor = new ParameterEditorViewModel();
        editor.SetTargetDirect(new SchematicViewModel(model), comp, showClose: false);

        Assert.Equal("≈ 111 Ω", editor.CellEstimateRows[0].Text);
        editor.Rows.First(r => r.Name == "W").StagedExpression = "10";      // typed, not committed
        Assert.Equal("≈ 222 Ω", editor.CellEstimateRows[0].Text);
        Assert.Equal("20", comp.Parameters[0].Expression);
    }

    [Theory]
    [InlineData(1.234e-9, "H", "1.23 nH")]
    [InlineData(52.3, "Ohm", "52.3 Ω")]
    [InlineData(4.8e-13, "F", "480 fF")]
    [InlineData(2200, "Ohm", "2.2 kΩ")]
    public void Format_UsesAnEngineeringPrefix(double value, string unit, string expected) =>
        Assert.Equal(expected, CellEstimates.Format(value, unit));
}

using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Layout;
using CircuitRF.WBond;

namespace CircuitRF.Ui.WBond;

/// <summary>
/// wbond.md §9.6/WB42 — Update Schematic from Layout's wire half, as the schematic editor runs it:
/// <see cref="SchematicFromLayout.Wires"/> (in <c>src/Design</c> since brief DOH-8) with its edit made a command.
/// </summary>
public static class WBondSchematicReconcile
{
    public readonly record struct Result(IUiCommand? Command, IReadOnlyList<string> Messages, bool ArraysMoved)
    {
        public static Result None => new(null, [], false);
    }

    public static Result Run(SchematicEditModel schematic, WBondDesign? fromLayout)
    {
        var r = SchematicFromLayout.Wires(schematic, fromLayout);
        return new Result(r.Edit is { } e ? SchematicEditCommands.Of(schematic, [e]) : null, r.Messages, r.ArraysMoved);
    }
}

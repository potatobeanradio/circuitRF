using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.Schematic;

namespace CircuitRF.Ui.Layout;

/// <summary>
/// Update Schematic from Layout's instance walk, as the schematic editor runs it: <see cref="SchematicFromLayout.Plan"/> —
/// the walk itself, in <c>src/Design</c> since brief DOH-8 so the command line runs the same one — with its edits made one
/// undoable command. Nothing here decides anything.
/// </summary>
public static class LayoutToSchematicGenerator
{
    public sealed record GenerationResult(
        IUiCommand? Command,
        IReadOnlyList<SchematicLayoutPlanner.ReportLine> Lines,
        int CreatedCount,
        int UpdatedCount,
        int UnchangedCount,
        int OverwrittenParameterCount,
        IReadOnlyList<string>? CellsWithoutSymbols = null,
        bool OrientationLinksRecorded = false)
    {
        /// <summary>True when this run wrote the orientation baseline onto a LAYOUT instance — the other document, which the
        /// caller must mark modified or the link is lost at close (<see cref="LayoutInstance.OrientationLink"/>).</summary>
        public bool OrientationLinksRecorded { get; init; } = OrientationLinksRecorded;

        /// <summary>Absolute cell directories placed with no symbol view at all (<see cref="SchematicFromLayout.GenerationResult.CellsWithoutSymbols"/>).</summary>
        public IReadOnlyList<string> CellsWithoutSymbols { get; init; } = CellsWithoutSymbols ?? [];

        public bool NothingChanged => Command is null;
    }

    /// <summary>The kind a built-in generator id draws — <see cref="SchematicFromLayout.TryGetSymbolKind"/>.</summary>
    public static bool TryGetSymbolKind(string generatorId, out SymbolKind kind) => SchematicFromLayout.TryGetSymbolKind(generatorId, out kind);

    /// <param name="layoutChanged">Called when the undo entry rewrites the layout's links, so the layout knows to save.</param>
    public static GenerationResult Run(LayoutView source, SchematicEditModel schematic, string layoutBaseDir,
                                       Technology? technology = null, Action? layoutChanged = null)
    {
        var r = SchematicFromLayout.Plan(source, schematic, layoutBaseDir, technology, KitLayoutGenerators.PartRefFor);
        IUiCommand? chain = SchematicEditCommands.Of(schematic, r.Edits);
        if (chain is not null && r.LinksBefore is { } before && r.LinksAfter is { } after)
            chain = new CompositeCommand(new LayoutLinkCommand(source, before, after, layoutChanged), chain);
        return new GenerationResult(chain, r.Lines, r.CreatedCount, r.UpdatedCount, r.UnchangedCount, r.OverwrittenParameterCount,
                                    r.CellsWithoutSymbols, r.OrientationLinksRecorded);
    }

    /// <summary>Puts the layout's links into the schematic's undo entry (<see cref="SchematicFromLayout.LayoutLinkState"/>).</summary>
    private sealed class LayoutLinkCommand(LayoutView source, SchematicFromLayout.LayoutLinkState before,
                                           SchematicFromLayout.LayoutLinkState after, Action? layoutChanged) : IUiCommand
    {
        public string Description => "Update Schematic from Layout";
        public void Execute() { after.Apply(source); layoutChanged?.Invoke(); }
        public void Undo() { before.Apply(source); layoutChanged?.Invoke(); }
    }
}

/// <summary>A list of <see cref="SchematicEdit"/>s as the schematic editor's own commands, chained into one undo entry.</summary>
internal static class SchematicEditCommands
{
    public static IUiCommand? Of(SchematicEditModel schematic, IEnumerable<SchematicEdit> edits)
    {
        IUiCommand? chain = null;
        foreach (var edit in edits)
        {
            IUiCommand next = edit switch
            {
                SchematicEdit.PlaceComponent p => new PlaceComponentCommand(schematic, p.Component),
                SchematicEdit.EditParameter e  => new EditParameterCommand(schematic, e.Parameter, e.Expression, e.Unit),
                SchematicEdit.SetParameters s  => new SetParametersCommand(schematic, s.Component, s.Parameters),
                SchematicEdit.Delete d         => new DeleteCommand(schematic, d.Ids),
                _ => throw new InvalidOperationException($"Unknown schematic edit {edit.GetType().Name}"),
            };
            chain = chain is null ? next : new CompositeCommand(chain, next);
        }
        return chain;
    }
}

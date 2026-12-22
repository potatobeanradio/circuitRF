// Framework-free. No Avalonia, no SkiaSharp.
//
// Design ▸ Update Schematic from Layout with no window: the cell's schematic made (when it has none yet) and brought up to
// date with its layout by Plan and Wires — the two halves the menu item runs — then saved. It is what `circuitrf new
// schematic --from-layout` and the MCP `create what=schematic` call. The GUI's command runs the same two on the open
// documents and puts their edits on the schematic's undo stack; this applies them to the files.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.WBond;
using static CircuitRF.Design.Layout.SchematicSync.SchematicLayoutPlanner;

namespace CircuitRF.Design.Layout.SchematicSync;

public static partial class SchematicFromLayout
{
    /// <summary>What a headless run did.</summary>
    /// <param name="SchematicPath">The schematic written.</param>
    /// <param name="Created">True when the cell had no schematic and one was made.</param>
    /// <param name="Lines">The instance walk's report, then the wires', as the Messages panel shows them.</param>
    /// <param name="Refusal">Why nothing was written; null on success.</param>
    public sealed record Outcome(string SchematicPath, bool Created, IReadOnlyList<ReportLine> Lines,
                                 int Added, int Updated, int Unchanged, int Overwritten, string? Refusal)
    {
        /// <summary>True when the run wrote the layout too: the links it records live on the layout's placements.</summary>
        public bool LayoutWritten { get; init; }

        /// <summary>Cells placed with no symbol view at all. The GUI offers to generate one; headless this is reported.</summary>
        public IReadOnlyList<string> CellsWithoutSymbols { get; init; } = [];
    }

    /// <summary>
    /// Runs Update Schematic from Layout on the layout at <paramref name="layoutPath"/>, writing its cell's schematic (or, for a
    /// layout outside a cell's <c>layout/</c> folder, the <c>.csch</c> beside it). <paramref name="kitPartRef"/> is as
    /// <see cref="Plan"/>'s.
    /// </summary>
    public static Outcome Run(string layoutPath, Func<string?, string, string?>? kitPartRef = null)
    {
        string full = Path.GetFullPath(layoutPath);
        if (!File.Exists(full))
            return new(CellFolder.SiblingView(full, ViewType.Layout, ViewType.Schematic).TargetPath, false, [], 0, 0, 0, 0,
                       $"'{layoutPath}' does not exist.");

        string? cws = WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(full)!);
        var layout = LayoutPersistence.LoadFromFile(full);
        var tech = TechnologyResolver.ResolveForDocument(layout.TechRef, full, cws, new TechnologyCache()).Item1.Tech;

        var t = PrepareTarget(full);
        string target = t.Path;
        bool created = t.Created;
        string cellName = t.CellName;
        var (model, view, storedName) = SchematicPersistence.LoadFromFile(target);
        model.SchematicDirectory = t.Dir;

        var plan = Plan(layout, model, Path.GetDirectoryName(full)!, tech, kitPartRef);
        SchematicEdit.ApplyTo(model, plan.Edits);
        var lines = new List<ReportLine>(plan.Lines);

        // The wire layer, which the instance walk does not see: the cell's .wBond, as the layout editor holds it.
        WBondDesign? wires = null;
        if (WBondCell.FindFor(full) is { } wbondPath && File.Exists(wbondPath))
            wires = WBondIo.ReadFile(wbondPath);
        var wireResult = Wires(model, wires);
        if (wireResult.Edit is { } wireEdit) SchematicEdit.ApplyTo(model, [wireEdit]);
        lines.AddRange(wireResult.Messages.Select(m => new ReportLine("", m, wireResult.ArraysMoved ? ReportSeverity.Warning : ReportSeverity.Info)));

        // Nothing placed and copper drawn: the menu item reads the artwork as a circuit into an empty schematic. That is the
        // recognition `recognize` runs, and it is left to it here rather than run with defaults nobody chose.
        if (plan.Edits.Count == 0 && plan.CreatedCount + plan.UpdatedCount + plan.UnchangedCount == 0 && layout.Shapes.Count > 0
            && model.Components.Count == 0)
            lines.Add(new ReportLine("", "The layout has no placed parts; its artwork is read as a circuit by `recognize`, not here.",
                                     ReportSeverity.Info));

        if (plan.Edits.Count > 0 || wireResult.Edit is not null || created)
            SchematicPersistence.SaveToFile(target, model, storedName.Length > 0 ? storedName : cellName, view.PanX, view.PanY, view.Zoom);
        bool layoutWritten = plan.Edits.Count > 0 || plan.OrientationLinksRecorded;
        if (layoutWritten) LayoutPersistence.SaveToFile(full, layout);

        AdoptAsPrimary(t);

        return new Outcome(target, created, lines, plan.CreatedCount, plan.UpdatedCount, plan.UnchangedCount,
                           plan.OverwrittenParameterCount, null)
            { LayoutWritten = layoutWritten, CellsWithoutSymbols = plan.CellsWithoutSymbols };
    }

    /// <summary>Where a layout's schematic is written, and what the cell's primary was before the run.</summary>
    /// <param name="Path">The schematic: the cell's <c>schematic/</c> folder, or beside a loose layout (<see cref="CellFolder.SiblingView"/>).</param>
    /// <param name="Created">True when it did not exist and <see cref="PrepareTarget"/> wrote it empty.</param>
    public sealed record SchematicTarget(string Path, string Dir, string? CellDir, string CellName, bool Created,
                                         bool HadNoRealPrimary, string? PrimaryBeforeName);

    /// <summary>
    /// The schematic Update Schematic from Layout writes for <paramref name="layoutPath"/>, made empty when it does not exist —
    /// a loose layout's is the one beside it, never a <c>schematic/</c> folder made next to its parent.
    /// </summary>
    public static SchematicTarget PrepareTarget(string layoutPath)
    {
        string full = System.IO.Path.GetFullPath(layoutPath);
        var sibling = CellFolder.SiblingView(full, ViewType.Layout, ViewType.Schematic);
        string? cellDir = sibling.CellDir;
        var before = cellDir is null ? null : CellFolder.ResolvePrimary(cellDir, ViewType.Schematic);
        string cellName = cellDir is null ? System.IO.Path.GetFileNameWithoutExtension(full) : System.IO.Path.GetFileName(cellDir);
        bool created = !File.Exists(sibling.TargetPath);
        if (created)
        {
            Directory.CreateDirectory(sibling.TargetDir);
            SchematicPersistence.SaveToFile(sibling.TargetPath, new SchematicEditModel(), cellName: cellName);
        }
        return new SchematicTarget(sibling.TargetPath, sibling.TargetDir, cellDir, cellName, created,
                                   before?.State is not (PrimaryState.SoleFile or PrimaryState.NamedPresent), before?.ResolvedName);
    }

    /// <summary>
    /// After a run that made the schematic: it becomes the cell's primary when the cell had none. False when the cell already
    /// had a primary, which stays (the caller says so), or when nothing was to be done.
    /// </summary>
    public static bool AdoptAsPrimary(SchematicTarget t)
    {
        if (!t.Created || t.CellDir is not { } cellDir || !t.HadNoRealPrimary) return false;
        if (CellFolder.ResolvePrimary(cellDir, ViewType.Schematic).State is PrimaryState.SoleFile or PrimaryState.NamedPresent)
            return false;
        string ccellPath = System.IO.Path.Combine(cellDir, CellFolder.CcellFileName);
        if (!File.Exists(ccellPath)) return false;
        var ccell = CellPersistence.LoadFromFile(ccellPath);
        ccell.PrimarySchematic = System.IO.Path.GetFileName(t.Path);
        CellPersistence.SaveToFile(ccellPath, ccell);
        return true;
    }
}

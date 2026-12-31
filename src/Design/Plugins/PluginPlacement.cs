using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Symbol;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Revision;
using CircuitRF.Design.Schematic;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Plugins;

/// <summary>One placement, asked for. Every input is an argument, so the dialog and <c>plugin run --place</c>
/// (brief 5) call the same function.</summary>
/// <param name="WorkspaceDir">The workspace folder the cell goes in.</param>
/// <param name="Manifest">The plugin that staged it: its name and version are the checkpoint's intent.</param>
/// <param name="Cell">What <c>placed</c> named, files already resolved inside the staging folder.</param>
/// <param name="PluginMessages">The plugin's own messages with <c>placed</c>. An error among them refuses.</param>
/// <param name="CellName">The name to place under — the user's New name. Null takes the plugin's, else the id's tail.</param>
/// <param name="Replace">Write over an existing cell of that name. Without it an existing cell is a question.</param>
/// <param name="Layout">The layout view <see cref="PluginPlacedCell.LayoutView"/> names, read from the reply the panel
/// last drew — written as the cell's <c>.clay</c>. Null when the cell names none, or the caller could not read it.</param>
/// <param name="Replaces">The schematic instance the cell takes the place of (<c>plugin run --replace-instance</c>), else what <c>placed.replaces</c> named
/// (brief S2L-2). The swap and the cell are one change under the one restore point.</param>
public sealed record PluginPlacementRequest(
    string WorkspaceDir,
    PluginManifest Manifest,
    PluginPlacedCell Cell,
    IReadOnlyList<PluginMessage> PluginMessages,
    string? CellName = null,
    bool Replace = false,
    PluginLayoutView? Layout = null,
    PluginReplaces? Replaces = null)
{
    /// <summary><see cref="PluginPlaced.Folder"/>: the folder of the workspace the cell goes in, or null for the workspace itself.</summary>
    public string? Folder { get; init; }
    /// <summary>False for a placement's later cells: the point taken before the first undoes them all.</summary>
    public bool RestorePoint { get; init; } = true;
    /// <summary>Where the cell's own folder is made.</summary>
    public string ParentDir => Folder is null ? WorkspaceDir : Path.Combine(WorkspaceDir, Folder);
}

/// <summary>Whether <see cref="PluginPlaced.Folder"/> can take the cells.</summary>
public enum PlacedFolderState
{
    Free,
    /// <summary>It holds a cell of one of their names.</summary>
    Taken,
    /// <summary>That name is a cell or a file of the workspace, so no cells can go in it.</summary>
    NotAFolder,
}

/// <summary>How a placement ended.</summary>
public enum PluginPlacementOutcome
{
    Placed,
    /// <summary>A cell of that name exists and the request said neither Replace nor another name — ask.</summary>
    NameTaken,
    /// <summary>Validation, the name, or the checkpoint refused it. Nothing was written.</summary>
    Refused,
}

/// <param name="Refusals">Why it was refused: the plugin's error messages first, then each validator's sentence.</param>
/// <param name="Checkpoint">The restore point taken before writing, or null when the workspace keeps no history.</param>
public sealed record PluginPlacementResult(
    PluginPlacementOutcome Outcome,
    string CellName,
    string? CellDir,
    IReadOnlyList<string> Written,
    RestorePoint? Checkpoint,
    IReadOnlyList<string> Refusals)
{
    /// <summary>DOH-12: what the cell's <see cref="PluginPlacedCell.Derive"/> steps said — a refused step and the warnings
    /// of the ones run. The cell is placed either way.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Parts of the placed layout whose copper lies on another net's: errors, for the layout is not the schematic. The cell is placed all the same.</summary>
    public IReadOnlyList<string> Shorts { get; init; } = [];
}

/// <summary>
/// Moves a plugin's staged documents into a workspace as a cell (brief-plg-1 §7, <c>plugins.md</c> §6.3, P-5):
/// validate every file with its kind's own validator, settle the name, take a history checkpoint, then write through
/// <see cref="CellCreate"/>. Nothing is written unless every step before the write succeeded, so a plugin cannot
/// leave a half-placed cell, and a placed cell is one restore point away from not existing.
/// </summary>
public static class PluginPlacement
{
    /// <summary>The documents a plugin may place, and where each lands inside the cell folder.</summary>
    private static readonly IReadOnlyDictionary<string, string> Homes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".csch"] = CellFolder.SchematicSubFolder,
        [".csym"] = CellFolder.SymbolSubFolder,
        [".clay"] = CellFolder.LayoutSubFolder,
        [".c3d"]  = CellFolder.ThreeDSubFolder,
        [".cem"]  = "em",
        // A netlist is its schematic's: beside it, where primacy (which counts .csch only) never sees it.
        [".cnl"]  = CellFolder.SchematicSubFolder,
        // A bench's load-pull result, as the file a measurement is: the Data Display opens it.
        [".spl"]  = CellFolder.SchematicSubFolder,
    };

    /// <summary>A staged Data Display: a bench's plots. It is the bench's own display (<see cref="CircuitRF.Design.Results.ResultsWriter.AuthoredDisplayPath"/>),
    /// which a run of the cell opens, so it goes beside the cell; one already there is the user's and stays.</summary>
    private const string Display = ".cdd";

    /// <summary>The name a cell is placed under when the user has not typed one: the plugin's, else the id's tail.</summary>
    public static string SuggestedName(PluginManifest manifest, PluginPlacedCell cell) => cell.Name ?? manifest.IdTail;

    /// <summary>True when <paramref name="name"/> is already taken in <paramref name="workspaceDir"/>.</summary>
    public static bool Exists(string workspaceDir, string name)
        => Directory.Exists(Path.Combine(workspaceDir, name)) || File.Exists(Path.Combine(workspaceDir, name));

    /// <summary>Whether the folder a placement names can take its cells as it is.</summary>
    public static PlacedFolderState FolderState(string workspaceDir, PluginPlaced placed)
    {
        if (placed.Folder is not { } folder) return PlacedFolderState.Free;
        string dir = Path.Combine(workspaceDir, folder);
        if (File.Exists(dir) || Directory.Exists(dir) && CircuitRF.Design.Workspace.CellLookup.LooksLikeCellFolder(dir)) return PlacedFolderState.NotAFolder;
        return placed.Cells.Any(c => c.Name is { } n && Exists(dir, n)) ? PlacedFolderState.Taken : PlacedFolderState.Free;
    }

    /// <summary>Every reason the staged files cannot be placed, each naming its file; empty when they can.</summary>
    public static IReadOnlyList<string> Validate(PluginPlacedCell cell, string? workspaceDir = null)
    {
        var why = new List<string>();
        if (cell.Files.Count == 0 && cell.LayoutView is null) why.Add("The plugin placed a cell with no files.");
        if (cell.LayoutView is not null && cell.Files.Any(f => f.EndsWith(".clay", StringComparison.OrdinalIgnoreCase)))
            why.Add($"The plugin placed both a staged .clay and the {cell.LayoutView} view as one cell's layout; a placed cell has one.");

        foreach (var group in cell.Files.GroupBy(f => Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            if (group.Count() > 1)
                why.Add($"The plugin staged {group.Count()} {group.Key} files for one cell; a placed cell has one of each.");

        var cache = new TechnologyCache();
        foreach (string file in cell.Files)
        {
            string name = Path.GetFileName(file);
            string ext = Path.GetExtension(file);
            if (ext.Equals(Display, StringComparison.OrdinalIgnoreCase))
            {
                try { using var _ = JsonDocument.Parse(File.ReadAllText(file)); }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { why.Add($"{name}: {e.Message}"); }
                continue;
            }
            if (!Homes.ContainsKey(ext)) { why.Add($"{name}: a {ext} file is not a document circuitRF places in a cell."); continue; }

            if (CellViewFileValidator.ViewTypeFor(file) is { } view)
            {
                if (CellViewFileValidator.DescribeDefect(file, view) is { } defect) why.Add($"{name}: {defect}");
                continue;
            }
            if (ext.Equals(".cnl", StringComparison.OrdinalIgnoreCase)) { if (NetlistDefect(file, cell, workspaceDir) is { } d) why.Add($"{name}: {d}"); continue; }
            if (ext.Equals(".cem", StringComparison.OrdinalIgnoreCase))
            {
                // A .cem may name the cell's layout VIEW as the .clay it will be beside it (§5.3): that file is written
                // only at placement, so here the setup must read and the reference is taken as the view's.
                string? deferred = cell.LayoutView is { } layoutView ? Path.Combine(Path.GetDirectoryName(file)!, layoutView + ".clay") : null;
                if (EmSetupDefect(file, cache, deferred) is { } d) why.Add($"{name}: {d}");
            }
        }
        return why;
    }

    public static PluginPlacementResult Place(PluginPlacementRequest request)
    {
        var cell = request.Cell;
        string name = (request.CellName ?? SuggestedName(request.Manifest, cell)).Trim();

        // 1. Validate. The plugin's own errors first: it knows best why its output is wrong.
        var refusals = request.PluginMessages.Where(m => m.IsError).Select(m => m.Text).ToList();
        refusals.AddRange(Validate(cell, request.WorkspaceDir));
        if (cell.LayoutView is { } lv && request.Layout is null)
            refusals.Add($"The plugin placed its {lv} view as the layout, and there is no {lv} layout view to place.");
        else if (request.Layout is { Problem: { } lp }) refusals.Add(lp);
        if (NameValidator.Validate(name) is { } badName) refusals.Add($"The cell name '{name}' cannot be used: {badName}");
        if (refusals.Count > 0) return Refused(refusals);

        // 1b. A staged netlist with no schematic is drawn as the cell's schematic (DOH-12): a block with its pins and box
        // symbol, or a circuit whose defined cells are the workspace's. Drawn before anything is written; one the drawing
        // refuses is placed as the netlist alone, as before.
        string cellDir = Path.Combine(request.ParentDir, name);
        PlacedNetlistDrawing? drawing = null;
        string? undrawn = null;
        string? drawnCnl = cell.Files.Any(f => f.EndsWith(".csch", StringComparison.OrdinalIgnoreCase)) ? null
            : cell.Files.FirstOrDefault(f => f.EndsWith(".cnl", StringComparison.OrdinalIgnoreCase));
        if (drawnCnl is not null)
        {
            try { drawing = PlacedNetlist.Draw(drawnCnl, name, request.WorkspaceDir, Path.Combine(cellDir, CellFolder.SchematicSubFolder), cell.Name, cell.Note, cell.Arrange); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException
                                          or ArgumentException or InvalidOperationException or CircuitRF.Core.Netlist.CnlReadException)
            { undrawn = e.Message; }
            // a netlist the drawing refuses is placed as it always was, the netlist alone
            if (drawing is { Schematic: null }) (undrawn, drawing) = (drawing.Refusals.FirstOrDefault(), null);
        }

        // 1c. A cell that replaces an instance (brief S2L-2 R-s2l2-1), or that places over a cell derived before. Everything that can refuse does
        // so here, before the restore point and before a byte is written: the instance must exist, and the cell's ports must be the part's pins.
        var replaces = request.Replaces ?? cell.Replaces;
        string? swapSchematic = null;
        EditableComponent? oldPart = null;
        CircuitRF.Design.Symbol.Symbol? derivedSymbol = null;
        CcellDerivedFrom? previousDerived = null;
        IReadOnlyList<string>? ports = PortNames(drawing, cell);
        if (replaces is not null)
        {
            if (cell.Files.Any(f => f.EndsWith(".csym", StringComparison.OrdinalIgnoreCase)))
                return Refused(["A cell that replaces an instance takes its symbol from that instance, so it stages none."]);
            swapSchematic = Path.GetFullPath(Path.IsPathRooted(replaces.Schematic) ? replaces.Schematic : Path.Combine(request.WorkspaceDir, replaces.Schematic));
            if (!File.Exists(swapSchematic) || !swapSchematic.EndsWith(".csch", StringComparison.OrdinalIgnoreCase))
                return Refused([$"{replaces.Schematic} is not a schematic of this workspace, so {replaces.Instance} cannot be replaced."]);
            if (!CircuitRF.Design.Workspace.WorkspaceTree.IsInside(swapSchematic, request.WorkspaceDir))
                return Refused([$"{replaces.Schematic} is outside the workspace, so {replaces.Instance} in it cannot be replaced."]);
            try { oldPart = SchematicPersistence.LoadFromFile(swapSchematic).model.Components.FirstOrDefault(c => c.InstanceName == replaces.Instance); }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            { return Refused([$"{Path.GetFileName(swapSchematic)} could not be read: {e.Message}"]); }
            if (oldPart is null) return Refused([$"{Path.GetFileName(swapSchematic)} has no instance named {replaces.Instance}."]);
            if (ports is null) return Refused([$"{name} has no ports to give {replaces.Instance}'s pins: stage its netlist as a block whose ports are those pins, the reference pin last."]);
            int pins = InstanceSwap.PinCount(oldPart);
            if (pins != ports.Count)
                return Refused([$"{replaces.Instance} has {pins} pin{(pins == 1 ? "" : "s")} and {name} has {ports.Count} port{(ports.Count == 1 ? "" : "s")}; the cell takes the instance's place only with a port for each pin. Nothing was written."]);
            derivedSymbol = InstanceSwap.DeriveSymbol(oldPart, ports);
            if (derivedSymbol is null) return Refused([$"{replaces.Instance} is drawn by no symbol circuitRF can copy, so {name} cannot take its place."]);
        }
        else if (Exists(request.ParentDir, name) && Directory.Exists(cellDir))
        {
            // A cell a plugin derived keeps its symbol when a plugin places over it (Convert Again): its wires are wherever that symbol's pins are.
            try { previousDerived = CellPersistence.LoadFromFile(Path.Combine(cellDir, CellFolder.CcellFileName)).DerivedFrom; }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { }
            if (previousDerived is not null && ports is not null
                && ExistingSymbol(cellDir) is { } existing && existing.Pins.Count != ports.Count)
                return Refused([$"{name} was derived with {existing.Pins.Count} pin{(existing.Pins.Count == 1 ? "" : "s")} and the plugin placed {ports.Count} port{(ports.Count == 1 ? "" : "s")}; instances of {name} are wired to the pins it has. Nothing was written."]);
        }

        // 2. The name.

        bool exists = Exists(request.ParentDir, name);
        if (exists && !request.Replace) return new PluginPlacementResult(PluginPlacementOutcome.NameTaken, name, cellDir, [], null, []);
        if (exists && !Directory.Exists(cellDir)) return Refused([$"{name} is a file in the workspace, not a cell, so it cannot be replaced."]);

        // 3. A restore point before anything is written — skipped, as every boundary is, when there is no history.
        var (point, pointRefusal) = !request.RestorePoint ? (null, null) : TakeRestorePoint(request.WorkspaceDir, $"Place {request.Manifest.Name} {request.Manifest.Version}");
        if (pointRefusal is not null) return Refused([$"Nothing was placed: {pointRefusal}"]);

        // 4. Write.
        var written = new List<string>();
        bool kept = false;
        LayoutView? was = null;
        CcellPlacedLayout? held = null;
        try
        {
            string? techRef = null;
            if (cell.Technology is { } wanted)
            {
                var (brought, no) = PluginTechnologies.Bring(wanted, cell.Files.Count > 0 ? Path.GetDirectoryName(cell.Files[0]) : null, request.WorkspaceDir);
                if (no is not null) return Refused([no]);
                // every view folder is one level below the cell, so one spelling serves them all
                techRef = Path.GetRelativePath(Path.Combine(cellDir, CellFolder.LayoutSubFolder), brought!).Replace('\\', '/');
                if (drawing?.Schematic is { } sheet) sheet.TechRef = techRef;
            }
            if (!exists)
            {
                Directory.CreateDirectory(request.ParentDir);
                CellCreate.Create(request.ParentDir, name, CellViews.None);
            }

            // what was changed by hand in the layout since it was placed is put into the new one
            if (exists && cell.Derive?.Keep is PlacedDerive.KeepChanges or PlacedDerive.KeepDrawn && File.Exists(PlacedClay(cellDir, name)))
            {
                was = LayoutPersistence.LoadFromFile(PlacedClay(cellDir, name));
                held = File.Exists(Path.Combine(cellDir, CellFolder.CcellFileName)) ? CellPersistence.LoadFromFile(Path.Combine(cellDir, CellFolder.CcellFileName)).PlacedLayout : null;
                kept = held is null;        // nobody recorded it: it was made by hand, all of it
            }

            // read before the old netlist goes: what it declared is how a parameter the new one dropped is known
            string? lastPlaced = exists && drawnCnl is not null && Path.Combine(cellDir, Homes[".cnl"], Path.GetFileName(drawnCnl)) is var old0 && File.Exists(old0) ? File.ReadAllText(old0) : null;
            if (exists)
                foreach (string ext in cell.Files.Select(f => Path.GetExtension(f) ?? "").Where(Homes.ContainsKey).Where(e => !kept || !e.Equals(".clay", StringComparison.OrdinalIgnoreCase)).Concat(request.Layout is null ? [] : [".clay"])
                                                 // a netlist and its drawing are one view: whichever is staged, neither of the old pair stays
                                                 .Concat(drawing is not null ? [".csch"] : [])
                                                 .Concat(cell.Files.Any(f => f.EndsWith(".csch", StringComparison.OrdinalIgnoreCase)) ? [".cnl"] : [])
                                                 .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string home = Path.Combine(cellDir, Homes[ext]);
                    if (Directory.Exists(home))
                        foreach (string old in Directory.GetFiles(home, "*" + ext)) File.Delete(old);
                }

            string? placedLayout = cell.Files.FirstOrDefault(f => f.EndsWith(".clay", StringComparison.OrdinalIgnoreCase));
            if (request.Layout is { } layoutView)
            {
                // The preview's own shapes and port labels, as the cell's layout: what is placed is what was drawn.
                string stem = request.Cell.LayoutView!;
                string home = Path.Combine(cellDir, CellFolder.LayoutSubFolder);
                Directory.CreateDirectory(home);
                string target = Path.Combine(home, stem + ".clay");
                File.WriteAllText(target, LayoutPersistence.Serialize(PlacedLayout(layoutView, home, request.WorkspaceDir)));
                written.Add(target);
                // A staged .cem names it as the file it would have been beside it in the staging folder.
                placedLayout = cell.Files.FirstOrDefault(f => f.EndsWith(".cem", StringComparison.OrdinalIgnoreCase)) is { } cem
                    ? Path.Combine(Path.GetDirectoryName(cem)!, stem + ".clay") : null;
            }
            foreach (string staged in cell.Files)
            {
                string ext = Path.GetExtension(staged) ?? "";
                string stem = Path.GetFileNameWithoutExtension(staged);
                if (kept && ext.Equals(".clay", StringComparison.OrdinalIgnoreCase)) continue;
                if (ext.Equals(Display, StringComparison.OrdinalIgnoreCase))
                {
                    string shown = Path.Combine(request.ParentDir, name + Display);
                    if (!File.Exists(shown)) { File.Copy(staged, shown); written.Add(shown); }
                    continue;
                }
                string home = Path.Combine(cellDir, Homes[ext]);
                Directory.CreateDirectory(home);

                if (drawing is not null && staged == drawnCnl)
                {
                    written.Add(CellCreate.WriteSchematicView(cellDir, name, stem, drawing.Schematic!));
                    if (drawing.Symbol is { } sym && derivedSymbol is null && previousDerived is null) written.Add(CellCreate.WriteSymbolView(cellDir, name, sym));
                    PlacedNetlist.WriteParameters(cellDir, drawing.Parameters, lastPlaced, stem);
                    // and the netlist is kept beside it, as a staged netlist always was
                }
                if (ext.Equals(".csch", StringComparison.OrdinalIgnoreCase))
                {
                    // Through CellCreate's own writer, so the schematic records the cell it now belongs to.
                    written.Add(CellCreate.WriteSchematicView(cellDir, name, stem, SchematicPersistence.LoadFromFile(staged).model));
                    // a sheet with Pins and no symbol anywhere gets the box a drawn netlist gets, or the cell could not be placed
                    if (ports is not null && derivedSymbol is null && ExistingSymbol(cellDir) is null && !cell.Files.Any(f => f.EndsWith(".csym", StringComparison.OrdinalIgnoreCase)))
                        written.Add(CellCreate.WriteSymbolView(cellDir, name, PlacedNetlist.BoxSymbol(name, ports)));
                    continue;
                }

                string target = Path.Combine(home, Path.GetFileName(staged));
                if (ext.Equals(".cem", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(target, RepointLayout(staged, placedLayout, request.Folder is null ? name : $"{request.Folder}/{name}"));
                else if (techRef is not null && ext.Equals(".clay", StringComparison.OrdinalIgnoreCase))
                {
                    var placed = LayoutPersistence.LoadFromFile(staged);
                    placed.TechRef = techRef;
                    LayoutPersistence.SaveToFile(target, placed);
                }
                else if (ext.Equals(".cnl", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(target, PlacedNetlist.FromCell(PlacedNetlist.Located(File.ReadAllText(staged), Path.GetDirectoryName(staged)!, request.WorkspaceDir), request.WorkspaceDir, home));
                else
                    File.Copy(staged, target, overwrite: true);
                written.Add(target);
            }

            // The symbol derived from the replaced instance's own: its outline, its pins where they were, in order, named as the ports.
            if (derivedSymbol is not null) written.Add(CellCreate.WriteSymbolView(cellDir, name, derivedSymbol));

            // Then the swap itself, and the cell's provenance, inside the restore point already taken
            if (replaces is not null && swapSchematic is not null)
            {
                if (InstanceSwap.ReplaceInFile(swapSchematic, replaces.Instance, cellDir) is { } swapRefusal)
                    return new PluginPlacementResult(PluginPlacementOutcome.Refused, name, cellDir, written, point,
                        [$"{name} was placed but {replaces.Instance} was not replaced: {swapRefusal}" + (point is null ? "" : " Restore the point taken just before it to undo what was written.")]);
                written.Add(swapSchematic);
            }
            if (replaces is not null || cell.DerivedFrom is not null || previousDerived is not null)
                WriteProvenance(request, cellDir, name, oldPart, replaces, swapSchematic, previousDerived);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            return new PluginPlacementResult(PluginPlacementOutcome.Refused, name, cellDir, written, point,
                [$"Placing {name} stopped part way: {e.Message}" + (point is null ? "" : " Restore the point taken just before it to undo what was written.")]);
        }

        // 5. What the plugin asked circuitRF to make from the placed schematic (DOH-12): each step the GUI command's own function.
        IReadOnlyList<string> notes = [];
        var shorts = new List<string>();
        if (cell.Derive is { } derive)
        {
            string? schematic = written.FirstOrDefault(f => f.EndsWith(".csch", StringComparison.OrdinalIgnoreCase));
            if (schematic is null) notes = ["Nothing was made from the schematic: " + (undrawn ?? "the cell has none.")];
            else
                try
                {
                    if (kept) notes = PlacedDerivation.Update(schematic, written, shorts);
                    else
                    {
                        notes = PlacedDerivation.Run(cellDir, schematic, derive, written, shorts);
                        if (derive.Keep is not null && Remember(cellDir, name) is { } made && was is not null && held is not null && PlacedDerivation.Merge(was, held, made, derive.Keep == PlacedDerive.KeepChanges))
                        {
                            LayoutPersistence.SaveToFile(PlacedClay(cellDir, name), made);
                            notes = [.. notes, "What was changed in the layout stays."];
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
                                              or ArgumentException or InvalidOperationException)
                { notes = [$"Making {name}'s layout stopped part way: {e.Message}"]; }
        }
        return new PluginPlacementResult(PluginPlacementOutcome.Placed, name, cellDir, written, point, []) { Notes = notes, Shorts = shorts };

        PluginPlacementResult Refused(IReadOnlyList<string> why) => new(PluginPlacementOutcome.Refused, name, null, [], null, why);
    }

    private static string PlacedClay(string cellDir, string name) => Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Layout), name + ".clay");

    /// <summary>Records what the layout just placed holds, and returns it.</summary>
    private static LayoutView? Remember(string cellDir, string name)
    {
        string clay = PlacedClay(cellDir, name), path = Path.Combine(cellDir, CellFolder.CcellFileName);
        if (!File.Exists(clay) || !File.Exists(path)) return null;
        var (layout, ccell) = (LayoutPersistence.LoadFromFile(clay), CellPersistence.LoadFromFile(path));
        ccell.PlacedLayout = PlacedDerivation.Digest(layout);
        CellPersistence.SaveToFile(path, ccell);
        return layout;
    }

    /// <summary>The restore point taken before a plugin's change is written (<c>null</c> when the workspace keeps no history), or why one could not be
    /// taken. One function for a placement and for Revert to S-Parameters, so they undo alike.</summary>
    public static (RestorePoint? Point, string? Refusal) TakeRestorePoint(string workspaceDir, string intent)
    {
        if (WorkspaceRevisionSetting.Read(WorkspaceRevisionSetting.CwsPathFor(workspaceDir)) == false
            || GitCommand.For(workspaceDir) is not { } git || !git.IsRepositoryRoot()) return (null, null);
        var taken = WorkspaceCheckpoints.Take(git, CheckpointOrigin.BeforeBatch, intent, attended: false);
        if (taken.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } failed)
            return (null, $"a restore point could not be taken first ({failed.Render()}).");
        return (taken.Point ?? RestorePoints.Newest(git), null);
    }

    /// <summary>The ports of a placed cell in order, as its drawing, its staged symbol or its staged schematic's Pins name them, or null when it states none.</summary>
    private static IReadOnlyList<string>? PortNames(PlacedNetlistDrawing? drawing, PluginPlacedCell cell)
    {
        if (drawing?.Symbol is { } drawn) return [.. drawn.Pins.OrderBy(p => p.PortIndex).Select(p => p.Name ?? "")];
        if (cell.Files.FirstOrDefault(f => f.EndsWith(".csym", StringComparison.OrdinalIgnoreCase)) is { } csym)
            try { return [.. SymbolPersistence.LoadFromFile(csym).Pins.OrderBy(p => p.PortIndex).Select(p => p.Name ?? "")]; }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException) { }
        if (cell.Files.FirstOrDefault(f => f.EndsWith(".csch", StringComparison.OrdinalIgnoreCase)) is { } csch)
            try { return SheetPorts(SchematicPersistence.LoadFromFile(csch).model); }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException) { }
        return null;
    }

    /// <summary>A schematic's Pins by number, each by its name (its number when it has none), or null when it has no Pins or their numbers are
    /// not 1, 2, 3… — which no port list can be read from.</summary>
    private static IReadOnlyList<string>? SheetPorts(SchematicEditModel sheet)
    {
        var pins = sheet.Components.Where(c => c.Symbol == SymbolKind.Pin).Select(c =>
        {
            string Text(string name) => c.Parameters.FirstOrDefault(p => p.Name == name)?.Expression.Trim() ?? "";
            return (Num: int.TryParse(Text("Num"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 0, Name: Text("Name"));
        }).OrderBy(p => p.Num).ToList();
        if (pins.Count == 0 || pins.Where((p, i) => p.Num != i + 1).Any()) return null;
        return [.. pins.Select(p => p.Name.Length > 0 ? p.Name : p.Num.ToString(System.Globalization.CultureInfo.InvariantCulture))];
    }

    /// <summary>The cell's current primary symbol, or null when it has none that reads.</summary>
    private static CircuitRF.Design.Symbol.Symbol? ExistingSymbol(string cellDir)
    {
        try
        {
            var primary = CellFolder.ResolvePrimary(cellDir, ViewType.Symbol);
            return primary.ResolvedName is { } file ? SymbolPersistence.LoadFromFile(Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Symbol), file)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The cell's <c>.ccell</c> <c>derivedFrom</c> (brief S2L-2 R-s2l2-3), written by circuitRF from the <c>placed</c> message: the file, as the plugin
    /// names it or else as the replaced part reads it, relative to the workspace, with its SHA-256; the plugin and its version from the manifest; the
    /// plugin's own tool version, options and fit; and the part replaced, so Revert can put it back. A cell placed over one derived before keeps the
    /// part it recorded.
    /// </summary>
    private static void WriteProvenance(PluginPlacementRequest request, string cellDir, string cellName, EditableComponent? oldPart,
                                        PluginReplaces? replaces, string? swapSchematic, CcellDerivedFrom? previous)
    {
        var said = request.Cell.DerivedFrom;
        string workspace = Path.GetFullPath(request.WorkspaceDir);
        string kind = said?.Kind ?? previous?.Kind ?? (oldPart is not null ? SchematicKind(oldPart) : "file");

        string? absolute = null;
        if (said?.File is { } named) absolute = Path.GetFullPath(Path.IsPathRooted(named) ? named : Path.Combine(workspace, named));
        else if (oldPart?.Parameters.FirstOrDefault(p => p.Name == "File")?.Expression is { Length: > 0 } fileText && swapSchematic is not null)
            absolute = Path.GetFullPath(fileText.Trim().Trim('"'), SchematicCircuit.ReferenceBaseOf(swapSchematic, workspace)!);
        else if (previous is { File.Length: > 0 }) absolute = Path.GetFullPath(Path.IsPathRooted(previous.File) ? previous.File : Path.Combine(workspace, previous.File));

        string file = "", sha = "";
        if (absolute is not null)
        {
            file = CircuitRF.Design.Workspace.WorkspaceTree.IsInside(absolute, workspace)
                ? Path.GetRelativePath(workspace, absolute).Replace('\\', '/') : absolute;
            if (File.Exists(absolute)) sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(absolute))).ToLowerInvariant();
        }

        string path = Path.Combine(cellDir, CellFolder.CcellFileName);
        var ccell = CellPersistence.LoadFromFile(path);
        ccell.DerivedFrom = new CcellDerivedFrom
        {
            Kind = kind, File = file, Sha256 = sha,
            Plugin = request.Manifest.Id, PluginVersion = request.Manifest.Version,
            ToolVersion = said?.ToolVersion ?? previous?.ToolVersion,
            Options = said?.Options ?? previous?.Options, Fit = said?.Fit ?? previous?.Fit,
            ReplacedType = oldPart is not null ? ComponentTypeRegistry.EngineReference(oldPart.Symbol) : previous?.ReplacedType,
            ReplacedParameters = oldPart is not null
                ? [.. oldPart.Parameters.Select(p => new CcellDerivedParameter { Name = p.Name, Expression = p.Expression, Unit = p.Unit })]
                : previous?.ReplacedParameters,
        };
        CellPersistence.SaveToFile(path, ccell);
    }

    private static string SchematicKind(EditableComponent part) => part.Symbol == SymbolKind.Snp ? "snp" : ComponentTypeRegistry.EngineReference(part.Symbol).ToLowerInvariant();

    /// <summary>
    /// The layout view a placed cell's <c>layout</c> names, read from the reply that carried it — what the panel's Place
    /// in workspace and <c>plugin run --place</c> both hand <see cref="Place"/>. Null when no reply carried a view of that
    /// name; a view that is not a layout, or cannot be read, comes back with its <see cref="PluginView.Problem"/>.
    /// With <paramref name="committed"/> — the parameters <c>commit</c> was sent — a view drawn for other parameters is a
    /// problem too: the panel may not have redrawn since the last change, and placing it beside files staged for the new
    /// values would make one cell out of two designs.
    /// </summary>
    public static PluginLayoutView? LayoutViewFor(PluginViewBody? body, string name, PluginManifest manifest, string? workspaceDir,
                                                  JsonObject? committed = null)
    {
        if (body is null) return null;
        if (committed is not null && !JsonNode.DeepEquals(body.Params, committed))
            return new PluginLayoutView(name, new LayoutView(), null, [], [], body.Params)
                { Problem = $"The {name} view was drawn for other values than the ones placed. Wait for the panel to update, then place again." };
        var view = PluginViews.Read(body, "layout", new PluginViewContext(manifest, workspaceDir));
        if (view is PluginLayoutView { SourcePath: { } there })
            return new PluginLayoutView(name, new LayoutView(), null, [], [], body.Params) { Problem = $"The {name} view is {Path.GetFileName(there)}, already in the workspace." };
        return view as PluginLayoutView
            ?? new PluginLayoutView(name, new LayoutView(), null, [], [], body.Params)
               { Problem = view.Problem ?? $"The {name} view is not a layout." };
    }

    /// <summary>
    /// A layout view as the <c>.clay</c> placed from it: its shapes (port labels among them), its units, and its
    /// technology — named relative to the layout folder only when it is not the workspace's default, which is what a
    /// null <c>TechRef</c> already means. With no <paramref name="workspaceDir"/> (a view written out by
    /// <c>plugin run -o</c>) there is no default, so the technology is always named.
    /// </summary>
    public static LayoutView PlacedLayout(PluginLayoutView view, string layoutDir, string? workspaceDir)
    {
        var placed = new LayoutView { DbuPerMicron = view.Layout.DbuPerMicron, DisplayUnit = view.Layout.DisplayUnit };
        foreach (var s in view.Layout.Shapes) placed.Shapes.Add(s);
        if (view.TechnologyPath is { } tp)
        {
            string? fallback = null;
            if (workspaceDir is not null)
            {
                try
                {
                    var cws = CircuitRF.Design.Workspace.WorkspacePersistence.LoadFromFile(Path.Combine(workspaceDir, ".cws"));
                    if (cws.DefaultTechRef is { Length: > 0 } d) fallback = Path.GetFullPath(CircuitRF.Core.RefPath.Resolve(workspaceDir, d));
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            }
            if (!string.Equals(fallback, Path.GetFullPath(tp), StringComparison.OrdinalIgnoreCase))
                placed.TechRef = Path.GetRelativePath(layoutDir, tp).Replace('\\', '/');
        }
        return placed;
    }

    /// <summary>
    /// A staged <c>.cem</c> names its layout relative to the staging folder (it has no workspace there). Placed, its
    /// <c>LayoutRef</c> is workspace-relative, so a reference to the staged layout becomes the placed one's. Any other
    /// reference is left as the plugin wrote it.
    /// </summary>
    private static string RepointLayout(string cemPath, string? stagedLayout, string cellPath)
    {
        string text = File.ReadAllText(cemPath);
        if (stagedLayout is null || JsonNode.Parse(text) is not JsonObject root) return text;
        if (root["LayoutRef"] is not JsonValue v || !v.TryGetValue<string>(out var reference) || reference.Length == 0) return text;

        string resolved = Path.GetFullPath(reference, Path.GetDirectoryName(cemPath)!);
        if (!string.Equals(resolved, Path.GetFullPath(stagedLayout), StringComparison.OrdinalIgnoreCase)) return text;

        root["LayoutRef"] = $"{cellPath}/{CellFolder.LayoutSubFolder}/{Path.GetFileName(stagedLayout)}";
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>A <c>.cnl</c> must read and elaborate — <c>check</c>'s two questions of a netlist, in counting mode so
    /// nothing is solved. The staging folder lies in no workspace, so a layer a line or a via names is looked up in the technology the
    /// cell will be placed on: its own, else the workspace's. One staged beside it is read once it is in the workspace, with its materials.</summary>
    private static string? NetlistDefect(string path, PluginPlacedCell cell, string? workspaceDir)
    {
        try
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            var (lib, tb) = CircuitRF.Core.Netlist.CnlReader.ReadFile(path, "tb");
            if (tb.Technology is not { Length: > 0 } && workspaceDir is not null)
                tb.Technology = cell.Technology is { Length: > 0 } own ? File.Exists(Path.Combine(dir, own)) ? null : PluginTechnologies.PathOf(own, workspaceDir, dir)
                    : CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(workspaceDir) is { } cws
                    ? TechnologyResolver.ResolveForDocument(null, null, cws, new TechnologyCache()).Resolution.ResolvedPath : null;
            CnlTechnologyBinding.Bind(lib, tb, dir);
            using (Layout.Em.ParametricEm.EmEvaluationScope.Begin(countOnly: true))
            using (new CircuitRF.Core.Elaboration.Elaborator(lib) { BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) }.Elaborate(tb)) { }
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return $"it does not elaborate ({e.Message}).";
        }
    }

    /// <summary>A <c>.cem</c> must read, and its layout must resolve — what <c>check</c> asks before it meshes — unless it
    /// names <paramref name="deferredLayout"/>, the layout view placement is about to write beside it.</summary>
    private static string? EmSetupDefect(string path, TechnologyCache cache, string? deferredLayout)
    {
        EmSetup setup;
        try { setup = EmSetupPersistence.LoadFromFile(path); }
        catch (Exception e) when (e is not OutOfMemoryException) { return $"it could not be read ({e.Message})."; }

        if (deferredLayout is not null && setup.LayoutRef is { Length: > 0 } reference
            && string.Equals(Path.GetFullPath(reference, Path.GetDirectoryName(Path.GetFullPath(path))!), Path.GetFullPath(deferredLayout),
                             OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            return null;

        var resolution = EmSetupResolver.Resolve(Path.GetFullPath(path), setup.LayoutRef, null, cache);
        if (resolution.Source is not null) return null;
        return resolution.Diagnostics.Count > 0 ? string.Join(" ", resolution.Diagnostics) : "its layout reference resolves to nothing.";
    }
}

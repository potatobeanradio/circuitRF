// File ▸ Import ▸ Netlist… — a netlist as a new cell.
//
// NO CONVERSION LIVES HERE. Each netlist is read by the reader circuitRF already has for it and drawn by the function that
// already draws it: a .cnl by CnlReader and NetlistSchematic (what `circuitrf netlist --to-schematic` calls), SPICE by
// SpiceNetlistReader, SubcircuitTranslator and SubcircuitCellBuilder (what Model or Subcircuit… calls), and the
// `define … end` / `Type:Name` dialect by the two readers kits are read with. A VACASK deck is written out again as SPICE by
// VacaskDeckReader and then goes the SPICE way. What is here is which of them a file is for,
// a cell folder per definition, and the rule for a component circuitRF does not recognise: it is drawn as a placeholder
// cell on the nets the line gives it and reported, never left out in silence. A placeholder has no model, so a run refuses it.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic.Import;

namespace CircuitRF.Design.Schematic;

public enum NetlistFileKind
{
    Unknown,
    /// <summary>circuitRF's own <c>.cnl</c>.</summary>
    Cnl,
    /// <summary>A SPICE deck: elements of its own outside any <c>.subckt</c>.</summary>
    SpiceDeck,
    /// <summary>A SPICE file of <c>.subckt</c> and <c>.model</c> definitions and nothing else, whose parts are chosen from it
    /// (<see cref="SpiceCellImport"/>).</summary>
    SpiceLibrary,
    /// <summary>A VACASK deck (<see cref="VacaskDeckReader"/>).</summary>
    Vacask,
    /// <summary>The <c>define … end</c> dialect, one <c>Type:Name net net key=value</c> per line.</summary>
    DefineEnd,
}

/// <summary>A netlist read for import, or why it cannot be.</summary>
public sealed class NetlistImportRead
{
    public required string SourcePath { get; init; }
    public NetlistFileKind Kind { get; init; }
    public string? Refusal { get; init; }
    public bool Ok => Refusal is null;

    /// <summary>The name to offer for the new cell.</summary>
    public string SuggestedName => SubcircuitCellBuilder.SafeCellName(Path.GetFileNameWithoutExtension(SourcePath));

    // SPICE: the deck and everything it calls
    internal SubcircuitTranslation? Deck { get; init; }
    internal IReadOnlyList<SubcircuitTranslation> Definitions { get; init; } = [];
    internal ModelCardTranslation? Card { get; init; }

    // the others: a bench (the file's own top level, or the one definition nothing else calls) and the cells it may call
    internal Library? Library { get; init; }
    internal Cell? Top { get; init; }
    internal TestBench? Bench { get; init; }

    internal IReadOnlyList<string> Warnings { get; init; } = [];
    internal IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>What <see cref="NetlistImport.Import"/> did.</summary>
/// <param name="Warnings">A component not recognised, or a line not read: what the user must act on.</param>
/// <param name="Notes">The rest of the report.</param>
/// <param name="Refusal">Why nothing was written, or null.</param>
public sealed record NetlistImportResult(
    string? CellDir, string? SchematicPath, IReadOnlyList<string> AlsoCreated,
    IReadOnlyList<string> Warnings, IReadOnlyList<string> Notes, string? Refusal)
{
    public bool Ok => Refusal is null;
}

/// <summary>What <see cref="NetlistImport.Draw"/> did.</summary>
/// <param name="AlsoCreated">The cells the drawing calls, written beside it.</param>
public sealed record NetlistDrawing(
    SchematicEditModel? Schematic, IReadOnlyList<string> AlsoCreated,
    IReadOnlyList<string> Warnings, IReadOnlyList<string> Notes, string? Refusal);

public static class NetlistImport
{
    /// <summary>What the file picker lists. A file is then read by its content, whatever it is called.</summary>
    public static readonly IReadOnlyList<string> FileExtensions =
        [".cnl", ".cir", ".sim", ".ckt", ".sp", ".spi", ".spice", ".net", ".netlist", ".cdl", ".subckt", ".sub", ".lib", ".inc", ".mod", ".model", ".txt"];

    /// <summary>The folder beside the new cell that the cells it calls go in, placeholders among them.</summary>
    public static string PartsFolderName(string cellName) => cellName + "_parts";

    // ── reading ─────────────────────────────────────────────────────────────────────────────────

    public static NetlistImportRead Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string full = Path.GetFullPath(path), file = Path.GetFileName(full);
        NetlistImportRead Refused(string why) => new() { SourcePath = full, Refusal = why };
        try
        {
            string text = File.ReadAllText(full);
            return Classify(text, Path.GetExtension(full)) switch
            {
                NetlistFileKind.Cnl       => ReadCnl(full),
                NetlistFileKind.DefineEnd => ReadDefineEnd(full, text),
                NetlistFileKind.SpiceDeck => ReadSpice(full, text),
                NetlistFileKind.Vacask    => ReadVacask(full, text),
                _ => Refused($"{file} is not a netlist circuitRF reads. It reads .cnl, SPICE (ngspice included), VACASK, and "
                           + "netlists of 'define … end' blocks and 'Type:Name' lines."),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CnlReadException or VendorAReadException
                                       or KitNetlistException or SpiceNetlistException or VacaskReadException or ExpressionException
                                       or FormatException or ArgumentException or InvalidOperationException)
        {
            return Refused($"{file} could not be read: {ex.Message}");
        }
    }

    private static readonly Regex TypedInstance = new(@"^(""[^""]+""|[A-Za-z_][\w.]*):[^\s:=]+(\s|$)", RegexOptions.CultureInvariant);
    private static readonly Regex DefineLine = new(@"^define\s+\S+\s*\(", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex AnalysisLine = new(@"^analysis\s+\S+.*\btype\s*=", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    // "simulator lang=…", "subckt x (a b)", "r1 (a b) resistor r=1k": the dialect of bracketed nets, which is VACASK's when the
    // file also has the lines only VACASK has, and otherwise a dialect nothing here reads.
    private static readonly Regex Bracketed = new(@"^(simulator\s+lang\b|(inline\s+)?subckt\s|\w+\s*\([^=()]*\)\s*\w+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex OtherLanguage = new(@"^simulator\s+lang\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex VacaskLine = new(@"^(load\s*""|control\s*$|endc\s*$|embed\s*"")", RegexOptions.CultureInvariant);
    private static readonly Regex VacaskModel = new(@"^model\s+[\w$']+\s+[\w$']+", RegexOptions.CultureInvariant);
    private static readonly Regex SpiceElement = new(@"^[A-Za-z][^\s:=()]*\s+[^\s=()]+\s+[^\s=]+", RegexOptions.CultureInvariant);

    /// <summary>What a netlist's text is, by content; only <c>.cnl</c> is taken at its extension. A SPICE file is
    /// <see cref="NetlistFileKind.SpiceDeck"/> here: whether it has a circuit of its own is known once it is read.</summary>
    internal static NetlistFileKind Classify(string text, string extension)
    {
        if (extension.Equals(".cnl", StringComparison.OrdinalIgnoreCase)) return NetlistFileKind.Cnl;
        if (text.Contains('\0')) return NetlistFileKind.Unknown;
        int typed = 0, dotted = 0, bracketed = 0, elements = 0, vacask = 0, models = 0;
        bool other = false;
        foreach (string raw in text.Split('\n'))
        {
            string s = raw.Trim();
            if (s.Length == 0 || s[0] is '*' or ';' or '#' or '+' or '$' || s.StartsWith("//", StringComparison.Ordinal)) continue;
            if (AnalysisLine.IsMatch(s)) return NetlistFileKind.Cnl;
            other |= OtherLanguage.IsMatch(s);
            if (VacaskLine.IsMatch(s)) { vacask++; continue; }
            if (VacaskModel.IsMatch(s)) { models++; continue; }
            if (s[0] == '.') { if (s.Length > 1 && char.IsLetter(s[1])) dotted++; }
            else if (DefineLine.IsMatch(s) || TypedInstance.IsMatch(s)) typed++;
            else if (Bracketed.IsMatch(s)) bracketed++;
            else if (SpiceElement.IsMatch(s) && "RCLKVIEFGHBDQMJNSWTOUXA".Contains(char.ToUpperInvariant(s[0]))) elements++;
        }
        bool named = extension.Equals(".sim", StringComparison.OrdinalIgnoreCase);
        if (!other && (vacask > 0 || (named && models + bracketed > 0))) return NetlistFileKind.Vacask;
        if (typed > dotted && typed >= bracketed) return NetlistFileKind.DefineEnd;
        if (bracketed > dotted + elements) return NetlistFileKind.Unknown;
        return dotted + elements > 0 ? NetlistFileKind.SpiceDeck : NetlistFileKind.Unknown;
    }

    private static NetlistImportRead ReadCnl(string path)
    {
        var (lib, bench) = CnlReader.ReadFile(path);
        return FromBench(path, NetlistFileKind.Cnl, lib, bench, [.. bench.ReadWarnings], []);
    }

    /// <summary>A file with a circuit of its own goes to the reader that keeps one; a file of definitions alone to the kit
    /// reader, which reads more of what a definition holds and says what it could not.</summary>
    private static NetlistImportRead ReadDefineEnd(string path, string text)
    {
        var reader = new VendorAReader();
        var (lib, bench) = reader.Read(text, Path.GetFileNameWithoutExtension(path), Path.GetDirectoryName(path));
        if (bench.Instances.Count > 0)
            return FromBench(path, NetlistFileKind.DefineEnd, lib, bench,
                             [.. reader.Skipped.Select(s => $"Not imported: line {s.Line}: {s.Text}")], []);

        var kit = KitNetlistReader.ReadFile(path);
        var only = new TestBench(Path.GetFileNameWithoutExtension(path));
        only.GlobalVariables.AddRange(kit.Variables);
        only.Functions.AddRange(kit.Functions);
        return FromBench(path, NetlistFileKind.DefineEnd, kit.Library, only,
                         [.. kit.Notes.Select(n => $"Not imported: line {n.Line}: {n.Message}")], []);
    }

    private static NetlistImportRead FromBench(string path, NetlistFileKind kind, Library lib, TestBench bench,
                                               IReadOnlyList<string> warnings, IReadOnlyList<string> notes)
    {
        NetlistImportRead Refused(string why) => new() { SourcePath = path, Kind = kind, Refusal = why };
        string file = Path.GetFileName(path);
        Cell? top = null;
        if (bench.Instances.Count == 0)
        {
            if (lib.Cells.Count == 0) return Refused($"{file} holds no components.");
            var called = lib.Cells.SelectMany(c => c.Instances).Select(i => i.Reference).ToHashSet(StringComparer.Ordinal);
            var roots = lib.Cells.Where(c => !called.Contains(c.Name)).ToList();
            if (roots.Count != 1)
                return Refused(roots.Count == 0
                    ? $"Every cell {file} defines is called by another of them, so none is the one to import."
                    : $"{file} defines {roots.Count} separate cells ({string.Join(", ", roots.Select(c => c.Name))}) and no circuit that "
                    + "uses them. Keep one, with the cells it calls, and import that.");
            top = roots[0];
        }
        if (Cycle(lib, top?.Instances ?? bench.Instances) is { } loop)
            return Refused($"{file}: the cell '{loop}' contains itself.");
        return new NetlistImportRead
        {
            SourcePath = path, Kind = kind, Library = lib, Bench = bench, Top = top, Warnings = warnings, Notes = notes,
        };
    }

    /// <summary>The first cell reached that contains itself, or null.</summary>
    private static string? Cycle(Library lib, IEnumerable<Instance> from)
    {
        var done = new HashSet<string>(StringComparer.Ordinal);
        var open = new HashSet<string>(StringComparer.Ordinal);
        string? Visit(string name)
        {
            if (lib.Find(name) is not { } cell || done.Contains(name)) return null;
            if (!open.Add(name)) return name;
            foreach (var i in cell.Instances) if (Visit(i.Reference) is { } bad) return bad;
            open.Remove(name);
            done.Add(name);
            return null;
        }
        foreach (var i in from) if (Visit(i.Reference) is { } bad) return bad;
        return null;
    }

    private static NetlistImportRead ReadSpice(string path, string text)
    {
        string file = Path.GetFileName(path);
        var warnings = new List<string>();
        var notes = new List<string>();
        var result = SpiceNetlistReader.ReadDeck(DeckBody(text, warnings, notes), file, Path.GetDirectoryName(path), file, SpiceDistributions.Nominal);

        // The deck's own cell, last in the library: a definition may be called anything, the file's name included.
        var deckCell = result.Library.Cells[^1];
        bool own = deckCell.Instances.Count > 0 || result.Notes.Any(n => n.LostFrom == deckCell.Name);
        if (!own)
            return new NetlistImportRead { SourcePath = path, Kind = NetlistFileKind.SpiceLibrary };
        if (deckCell.Instances.Count == 0)
            return new NetlistImportRead
            {
                SourcePath = path, Kind = NetlistFileKind.SpiceDeck,
                Refusal = $"No component of {file} could be read. " + string.Join(" ", result.Notes.Where(n => n.LostFrom == deckCell.Name).Take(3)),
            };

        var all = SubcircuitTranslator.TranslateAll(result, placeholders: true);
        var deck = all.Where(t => !t.IsPlaceholder).Last();
        var directives = result.Notes.Where(n => n.Directive is not null and not ".end").Select(n => n.Directive!).Distinct().ToList();
        if (directives.Count > 0)
            notes.Add($"Not imported: {string.Join(", ", directives)}. Analyses and simulator options are set in circuitRF.");
        Report(result.Notes.Where(n => n.Line > 0), warnings, notes);
        return FromTranslations(path, NetlistFileKind.SpiceDeck, deck, all, GlobalNets(text), warnings, notes);
    }

    /// <summary>What no cell lost and no directive explains: an include not found, a parameter not read. That a source is a
    /// function of time is worth saying and nothing to act on.</summary>
    private static void Report(IEnumerable<SpiceNetlistNote> said, List<string> warnings, List<string> notes)
    {
        foreach (var n in said.Where(n => n.LostFrom is null && n.Directive is null))
            (n.Message.Contains("the transient time variable", StringComparison.Ordinal) ? notes : warnings)
                .Add(n.Line > 0 ? $"{n.File} line {n.Line}: {n.Message}" : n.Message);
    }

    private static NetlistImportRead FromTranslations(string path, NetlistFileKind kind, SubcircuitTranslation deck,
        IReadOnlyList<SubcircuitTranslation> all, IEnumerable<string> globalNets, List<string> warnings, List<string> notes)
    {
        if (deck.Refusal is { } why)
            return new NetlistImportRead { SourcePath = path, Kind = kind, Refusal = $"{Path.GetFileName(path)} cannot be imported: {why}" };
        foreach (string net in globalNets)
            if (all.Any(t => t != deck && !t.Definition.Ports.Contains(net, StringComparer.OrdinalIgnoreCase)
                             && t.Elements.Any(e => e.Nets.Contains(net, StringComparer.OrdinalIgnoreCase))))
                warnings.Add($"'{net}' is a global net, which circuitRF does not join between cells: inside the imported cells it is a net of "
                           + "their own. Add a pin for it.");
        return new NetlistImportRead
        {
            SourcePath = path, Kind = kind, Deck = deck, Definitions = all, Warnings = warnings, Notes = notes,
        };
    }

    private static NetlistImportRead ReadVacask(string path, string text)
    {
        string file = Path.GetFileName(path);
        var deck = VacaskDeckReader.Read(text, file, Path.GetDirectoryName(path), file);
        if (deck.Refusal is { } nothing) return new NetlistImportRead { SourcePath = path, Kind = NetlistFileKind.Vacask, Refusal = nothing };

        var read = SpiceNetlistReader.ReadDeck(deck.Text, file, null, file, SpiceDistributions.Nominal);
        // what the SPICE reader says is about the lines it was handed: said of the deck's own lines, under the deck's names
        var said = read.Notes.Select(n => n.Line > 0 && n.Line <= deck.Origins.Count
            ? n with { File = deck.Origins[n.Line - 1].File, Line = deck.Origins[n.Line - 1].Line, Message = deck.RestoreNames(n.Message) }
            : n with { Message = deck.RestoreNames(n.Message) });
        var result = read with { Notes = [.. said, .. deck.Notes.Select(n => new SpiceNetlistNote(n.File, n.Line, n.Message) { LostFrom = n.Cell })] };

        var all = SubcircuitTranslator.TranslateAll(result, placeholders: true).Select(t => VacaskNames.Restore(t, deck)).ToList();
        var top = deck.Top is { } only ? all.First(t => t.Name.Equals(only, StringComparison.OrdinalIgnoreCase)) : all.Last(t => !t.IsPlaceholder);

        var notes = new List<string>();
        if (deck.NotImported.Count > 0)
            notes.Add($"Not imported: {string.Join(", ", deck.NotImported)}. Analyses and simulator options are set in circuitRF.");
        var warnings = new List<string>();
        Report(result.Notes, warnings, notes);
        return FromTranslations(path, NetlistFileKind.Vacask, top, all, deck.GlobalNets, warnings, notes);
    }

    private static IEnumerable<string> GlobalNets(string text) =>
        text.Split('\n').Select(l => l.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(w => w.Length > 1 && w[0].Equals(".global", StringComparison.OrdinalIgnoreCase)).SelectMany(w => w.Skip(1))
            .Where(n => n != "0" && !n.Equals("gnd", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The deck as its simulator reads it, line numbers kept: the first line is its title whatever it says, a
    /// <c>.control</c> block is a script and not a circuit, and nothing after <c>.end</c> counts.
    /// </summary>
    private static string DeckBody(string text, List<string> warnings, List<string> notes)
    {
        var lines = text.TrimStart('\uFEFF').Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        if (lines.Length > 0 && lines[0].Trim() is { Length: > 0 } title && title[0] is not ('.' or '*'))
        {
            var words = title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= 4 && SpiceNumber.TryParse(words[3], out _))
                warnings.Add($"Line 1 of a SPICE netlist is its title, so '{title}' was not read as a component.");
            lines[0] = "";
        }
        bool control = false, ended = false, script = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string s = lines[i].Trim();
            if (s.StartsWith(".control", StringComparison.OrdinalIgnoreCase)) control = script = true;
            bool closes = s.StartsWith(".endc", StringComparison.OrdinalIgnoreCase);
            if (!control && s.Equals(".end", StringComparison.OrdinalIgnoreCase)) ended = true;
            if (control || ended) lines[i] = "";
            if (closes) control = false;
        }
        if (script) notes.Add("The .control script was not imported.");
        return string.Join('\n', lines);
    }

    /// <summary>One definition of a <see cref="NetlistFileKind.SpiceLibrary"/>, as the circuit to import or draw.</summary>
    public static NetlistImportRead Choose(NetlistImportRead read, SpiceCellScan scan, SpiceCellCandidate definition)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(definition);
        return new NetlistImportRead
        {
            SourcePath = read.SourcePath, Kind = read.Kind, Deck = definition.Subcircuit, Definitions = scan.Subcircuits, Card = definition.Card,
            Refusal = definition.IsSupported ? null : $"'{definition.Name}' cannot be built: {definition.Detail}",
        };
    }

    /// <summary>Definitions chosen from a file that holds nothing else, each a cell of its own, as the definition picker makes them.</summary>
    public static NetlistImportResult ImportDefinitions(NetlistImportRead read, SpiceCellScan scan,
        IReadOnlyList<(SpiceCellCandidate Definition, string CellName)> chosen, string parentDir)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(chosen);
        NetlistImportResult Refused(string why) => new(null, null, [], read.Warnings, read.Notes, why);
        foreach (var (_, name) in chosen)
            if (NameValidator.Validate(name) is { } bad) return Refused($"Invalid cell name '{name}': {bad}");
        try
        {
            var r = SpiceCellImport.WriteMany(Path.GetFullPath(parentDir), chosen, scan, read.SourcePath);
            return new NetlistImportResult(r.CellDir, r.SchematicPath, r.AlsoCreated, r.Warnings, [.. r.Report.Except(r.Warnings)], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return Refused($"The netlist could not be imported: {ex.Message}");
        }
    }

    // ── importing ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="read"/> as a new cell named <paramref name="cellName"/> under <paramref name="parentDir"/>; the cells it
    /// calls go in <see cref="PartsFolderName"/> beside it. Everything is drawn before anything is written, and a failed write
    /// removes what it had written.
    /// </summary>
    public static NetlistImportResult Import(NetlistImportRead read, string parentDir, string cellName) =>
        Import(read, parentDir, cellName, placeholders: true);

    private static NetlistImportResult Import(NetlistImportRead read, string parentDir, string cellName, bool placeholders)
    {
        ArgumentNullException.ThrowIfNull(read);
        NetlistImportResult Refused(string why) => new(null, null, [], read.Warnings, read.Notes, why);
        if (read.Refusal is { } unreadable) return Refused(unreadable);
        cellName = (cellName ?? "").Trim();
        if (SchematicImport.CellNameRefusal(parentDir, cellName) is { } badName) return Refused(badName);
        string parent = Path.GetFullPath(parentDir), parts = Path.Combine(parent, PartsFolderName(cellName));
        if (Directory.Exists(parts))
            return Refused($"The folder {parts} already exists, and the cells this netlist calls would go there; choose another name.");
        try
        {
            if (read.Library is not null) return ImportBench(read, parent, cellName, parts, placeholders);
            if (WriteCells(read, parent, cellName) is not { } r) return Refused(NothingChosen(read));
            return new NetlistImportResult(r.CellDir, r.SchematicPath, r.AlsoCreated, [.. r.Warnings, .. read.Warnings],
                                           [.. r.Report.Except(r.Warnings), .. read.Notes], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            RemoveIfEmpty(parts);
            return Refused($"The netlist could not be imported: {ex.Message}");
        }
    }

    private static string NothingChosen(NetlistImportRead read) =>
        $"{Path.GetFileName(read.SourcePath)} holds definitions to choose from and no circuit of its own.";

    /// <summary>A SPICE or VACASK circuit's cells, or null when the file is definitions and none was chosen.</summary>
    private static SubcircuitCellResult? WriteCells(NetlistImportRead read, string parent, string cellName) =>
        read.Card is { } card && ModelCardCellBuilder.Write(parent, cellName, card) is var c
            ? new SubcircuitCellResult(c.CellDir, c.SchematicPath, [], c.Report)
            : read.Deck is { } deck
                ? SubcircuitCellBuilder.WriteMany(parent, [(deck, cellName)], read.Definitions, read.SourcePath, PartsFolderName(cellName))
                : null;

    /// <summary>
    /// <paramref name="read"/> drawn as the one schematic <paramref name="cschPath"/>, which is written over; the cells it calls go in
    /// <see cref="PartsFolderName"/> beside it, or beside its cell when it is in a cell's <c>schematic/</c> folder, and that folder must
    /// be new. A path in the <c>schematic/</c> folder of a cell that does not exist makes the cell, as <see cref="Import"/> does.
    /// </summary>
    /// <param name="write">False draws and writes nothing, which a circuit that needs cells of its own refuses.</param>
    /// <param name="placeholders">False refuses a component circuitRF does not recognise.</param>
    public static NetlistDrawing Draw(NetlistImportRead read, string cschPath, bool write = true, bool placeholders = true)
    {
        ArgumentNullException.ThrowIfNull(read);
        NetlistDrawing Refused(string why) => new(null, [], read.Warnings, read.Notes, why);
        if (read.Refusal is { } unreadable) return Refused(unreadable);
        if (read.Library is null && read.Deck is null && read.Card is null) return Refused(NothingChosen(read));

        string full = Path.GetFullPath(cschPath), dir = Path.GetDirectoryName(full)!, name = Path.GetFileNameWithoutExtension(full);
        string? cellDir = Path.GetFileName(dir).Equals(CellFolder.SchematicSubFolder, StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(dir) : null;
        string parent = dir, prefix = "";
        if (cellDir is not null && Path.GetDirectoryName(cellDir) is { } above)
        {
            (parent, prefix) = (above, "../../");
            if (write && !Directory.Exists(cellDir) && name.Equals(Path.GetFileName(cellDir), StringComparison.Ordinal))
            {
                Directory.CreateDirectory(parent);
                var made = Import(read, parent, name, placeholders);
                return new NetlistDrawing(made.SchematicPath is { } at ? SchematicPersistence.LoadFromFile(at).model : null,
                                          made.CellDir is { } cell ? [cell, .. made.AlsoCreated] : [], made.Warnings, made.Notes, made.Refusal);
            }
            name = Path.GetFileName(cellDir);
        }
        string folder = PartsFolderName(name), parts = Path.Combine(parent, folder);

        string? CannotWriteParts(IEnumerable<string> cells) =>
            !write ? $"The circuit needs cells of its own ({string.Join(", ", cells)}), which are written beside the drawing: say where the drawing goes."
            : Directory.Exists(parts) ? $"The folder {parts} already exists, and the cells this netlist calls would go there; choose another name, or remove it."
            : null;

        string? scratch = null;
        bool madeParts = false;
        try
        {
            if (read.Library is not null)
            {
                var plan = DrawBench(read, name, dir, prefix, parts, placeholders);
                if (plan.Refusal is { } why) return Refused(why);
                bool needs = plan.Cells.Count > 0 || plan.Placeholders.Made.Any();
                if (needs && CannotWriteParts(plan.Cells.Select(c => c.Name).Concat(plan.Placeholders.Made.Select(p => p.Name))) is { } no) return Refused(no);
                madeParts = needs;
                var made = needs ? WriteParts(plan, parts) : [];
                if (write) WriteSchematic(full, plan.Top!.Model);
                return new NetlistDrawing(plan.Top!.Model, made, [.. plan.Warnings, .. read.Warnings], [.. plan.Notes, .. read.Notes], null);
            }

            // Built whole in a folder of its own, then the schematic and the parts folder are taken out of it: on the target's own
            // drive when writing, so the folder is moved rather than copied.
            scratch = write ? Path.Combine(parent, $".{Guid.NewGuid():N}") : Path.Combine(Path.GetTempPath(), $"crf-draw-{Guid.NewGuid():N}");
            Directory.CreateDirectory(scratch);
            var r = WriteCells(read, scratch, name)!;
            var model = SchematicPersistence.LoadFromFile(r.SchematicPath).model;
            var also = r.AlsoCreated.Select(d => Path.Combine(parts, Path.GetFileName(d))).ToList();
            if (also.Count > 0 && CannotWriteParts(also.Select(d => Path.GetFileName(d))) is { } cannot) return Refused(cannot);
            string from = $"../../{folder}/";
            foreach (var c in model.Components)
                if (c.CellRef is { } called && called.StartsWith(from, StringComparison.Ordinal)) c.CellRef = $"{prefix}{folder}/{called[from.Length..]}";
            if (write)
            {
                if (also.Count > 0) { Directory.Move(Path.Combine(scratch, folder), parts); madeParts = true; }
                WriteSchematic(full, model);
            }
            return new NetlistDrawing(model, also, [.. r.Warnings, .. read.Warnings], [.. r.Report.Except(r.Warnings), .. read.Notes], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (madeParts) TryDelete(parts);
            return Refused($"The netlist could not be drawn: {ex.Message}");
        }
        finally { if (scratch is not null) TryDelete(scratch); }
    }

    private static void WriteSchematic(string path, SchematicEditModel model)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, SchematicPersistence.Serialize(model, Path.GetFileNameWithoutExtension(path)), new UTF8Encoding(false));
    }

    private sealed record Drawn(string Name, string Dir, Cell? Cell, SchematicEditModel Model);

    private sealed record BenchPlan(Drawn? Top, IReadOnlyList<Drawn> Cells, PlaceholderNames Placeholders,
                                    IReadOnlyList<string> Warnings, IReadOnlyList<string> Notes, string? Refusal);

    private static NetlistImportResult ImportBench(NetlistImportRead read, string parent, string cellName, string parts, bool placeholders)
    {
        string topDir = Path.Combine(parent, cellName);
        var plan = DrawBench(read, cellName, CellFolder.SubFolderPath(topDir, ViewType.Schematic), "../../", parts, placeholders);
        if (plan.Refusal is { } why) return new NetlistImportResult(null, null, [], read.Warnings, read.Notes, why);

        bool madeParts = !Directory.Exists(parts), madeTop = false;
        try
        {
            var also = WriteParts(plan, parts);
            madeTop = true;
            string schematic = WriteCell(parent, plan.Top!);
            string file = Path.GetFileName(read.SourcePath);
            return new NetlistImportResult(topDir, schematic, also, [.. plan.Warnings, .. read.Warnings],
                [$"Imported {file} as {cellName}: {plan.Top!.Model.Components.Count(c => c.Symbol != SymbolKind.Ground)} component(s)"
                 + (plan.Cells.Count > 0 ? $", with a cell for each of {string.Join(", ", plan.Cells.Select(c => c.Name))}" : "") + ".",
                 .. plan.Notes, .. read.Notes], null);
        }
        catch
        {
            if (madeParts) TryDelete(parts);
            if (madeTop) TryDelete(topDir);
            throw;
        }
    }

    private static List<string> WriteParts(BenchPlan plan, string parts)
    {
        var also = new List<string>();
        if (plan.Cells.Count > 0 || plan.Placeholders.Made.Any()) Directory.CreateDirectory(parts);
        foreach (var (name, pins) in plan.Placeholders.Made)
            also.Add(SchematicImport.WriteSymbolOnlyCell(parts, name, AutoSymbolGenerator.Generate(name, pins)));
        foreach (var c in plan.Cells) { WriteCell(parts, c); also.Add(c.Dir); }
        return also;
    }

    /// <param name="topDir">The folder the top schematic will be in, and <paramref name="topPrefix"/> the way from it to the folder
    /// that holds <paramref name="parts"/>.</param>
    private static BenchPlan DrawBench(NetlistImportRead read, string cellName, string topDir, string topPrefix, string parts, bool placeholders)
    {
        var (lib, bench, top) = (read.Library!, read.Bench!, read.Top);
        var warnings = new List<string>();
        var notes = new List<string>();
        var refusals = new List<string>();

        // The cells reached from the top, and the folder each gets.
        var reached = new List<Cell>();
        void Reach(IEnumerable<Instance> instances)
        {
            foreach (var i in instances)
                if (lib.Find(i.Reference) is { } c && !ReferenceEquals(c, top) && !reached.Contains(c)) { reached.Add(c); Reach(c.Instances); }
        }
        Reach(top?.Instances ?? bench.Instances);
        var folder = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in reached)
        {
            string name = SubcircuitCellBuilder.SafeCellName(c.Name), stem = name;
            for (int k = 2; folder.Values.Contains(name, StringComparer.OrdinalIgnoreCase); k++) name = $"{stem}_{k}";
            folder[c.Name] = name;
        }
        var stand = new PlaceholderNames(folder.Values);

        Drawn? Draw(string name, string dir, Cell? cell, TestBench tb, bool isTop)
        {
            string schematicDir = isTop ? topDir : CellFolder.SubFolderPath(dir, ViewType.Schematic);
            string RefTo(string called) => (isTop ? $"{topPrefix}{Path.GetFileName(parts)}/" : "../../") + called;
            static IReadOnlyList<(float, float)> Pins(string called, int n) =>
                [.. AutoSymbolGenerator.Generate(called, n).Pins.OrderBy(p => p.PortIndex).Select(p => ((float)p.LocalX, (float)p.LocalY))];

            var defined = folder.ToDictionary(kv => kv.Key, kv => new ExactCell(RefTo(kv.Value), Pins(kv.Value, lib.Find(kv.Key)!.Ports.Count)), StringComparer.Ordinal);
            var library = new Library("netlist");
            library.Cells.AddRange(reached);
            var stands = new Dictionary<string, ExactCell>(StringComparer.Ordinal);
            var lost = new List<string>();
            foreach (var inst in tb.Instances.ToList())
            {
                if (library.Find(inst.Reference) is { } called && called.Ports.Count == inst.NetBindings.Count) continue;
                string? why = library.Find(inst.Reference) is { } other
                    ? $"The line binds {inst.NetBindings.Count} net(s) and '{other.Name}' has {other.Ports.Count} port(s)."
                    : NetlistSchematic.WhyNotDrawn(inst);
                if (why is null) continue;
                if (!placeholders) { refusals.Add($"{inst.InstanceName}: {why}"); continue; }
                if (inst.NetBindings.Count == 0)
                {
                    tb.Instances.Remove(inst);
                    lost.Add($"Not imported into '{name}': {inst.InstanceName}, which connects to nothing. {why}");
                    continue;
                }
                string placeholder = stand.For(inst.Reference, inst.NetBindings.Count);
                stands[inst.InstanceName] = new ExactCell(RefTo(placeholder), Pins(placeholder, inst.NetBindings.Count));
                lost.Add($"{inst.InstanceName} is not a component circuitRF recognises, so it is drawn as the placeholder cell "
                       + $"'{placeholder}', which has no model. {why}");
                // Drawn by its stand-in whatever the file calls its type, a cell of the file's own name included.
                int at = tb.Instances.IndexOf(inst);
                tb.Instances[at] = new Instance(inst.InstanceName, "placeholder:" + placeholder, inst.NetBindings, inst.Overrides);
            }

            ExactPlacement? exact = stands.Count > 0 ? new ExactPlacement { Arrange = true, Cells = stands } : null;
            if (cell is not null)
            {
                var pins = new Dictionary<string, ExactPart>(StringComparer.Ordinal);
                var ends = NetlistSchematic.AddPorts(tb, pins, cell.Ports);
                exact = new ExactPlacement
                {
                    AutoRoute = true, Cells = stands, Parts = pins, Rows = [], PathEnds = [.. ends.Take(2)],
                    QuietNets = cell.Ports.ToHashSet(StringComparer.Ordinal),   // a port's Pin shows its name
                };
            }
            var drawn = NetlistSchematic.Build(library, tb, schematicDir, exact: exact, existingCells: defined);
            if (drawn.Schematic is not { } model)
            {
                refusals.AddRange(drawn.Refusals.Select(r => $"{name}: {r}"));
                return null;
            }
            warnings.AddRange(lost);
            notes.AddRange(drawn.Notes.Select(n => $"{name}: {n}"));
            var said = new StringBuilder($"{name} — imported from {Path.GetFileName(read.SourcePath)}.");
            foreach (string l in lost) said.Append('\n').Append(l);
            model.CanvasObjects.Add(new EditableText
            {
                Text = said.ToString(),
                X = model.Components.Count > 0 ? model.Components.Min(c => c.X) - 200 : 0,
                Y = model.Components.Count > 0 ? model.Components.Max(c => c.Y) + 1000 : 0,
            });
            return new Drawn(name, dir, cell, model);
        }

        // A definition's own bench: its instances and variables, and the file's constants when no bench will carry them.
        TestBench BenchOf(Cell c)
        {
            var tb = new TestBench(c.Name);
            tb.Instances.AddRange(c.Instances);
            tb.GlobalVariables.AddRange(c.Variables);
            if (top is not null)
            {
                var own = c.Variables.Select(v => v.Name).Concat(c.Parameters.Select(p => p.Name)).ToHashSet(StringComparer.Ordinal);
                tb.GlobalVariables.AddRange(Used(bench.GlobalVariables.Where(g => !own.Contains(g.Name)).ToList(),
                    c.Instances.SelectMany(i => i.Overrides).Select(o => o.Expression)
                     .Concat(c.Variables.Select(v => v.Expression ?? "")).Concat(c.Parameters.Select(p => p.DefaultExpression ?? ""))));
            }
            if (c.Corners.Count > 0) notes.Add($"{c.Name}: its corners are not carried.");
            if (c.Limits.Count > 0) notes.Add($"{c.Name}: its device limits are not carried.");
            return tb;
        }

        var drawnTop = Draw(cellName, topDir, top, top is null ? bench : BenchOf(top), isTop: true);
        var cells = reached.Select(c => Draw(folder[c.Name], Path.Combine(parts, folder[c.Name]), c, BenchOf(c), isTop: false)).OfType<Drawn>().ToList();
        return new BenchPlan(drawnTop, cells, stand, warnings, notes, refusals.Count > 0 ? string.Join(" ", refusals) : null);
    }

    private static string WriteCell(string parentDir, Drawn drawn)
    {
        if (drawn.Cell is not { } cell)
            return CellCreate.Create(parentDir, drawn.Name, CellViews.Schematic, drawn.Model).SchematicPath!;
        string dir = SchematicImport.WriteSymbolOnlyCell(parentDir, drawn.Name, AutoSymbolGenerator.Generate(drawn.Name, cell.Ports.Count));
        string schematic = CellCreate.WriteSchematicView(dir, drawn.Name, drawn.Name, drawn.Model);
        string path = Path.Combine(dir, CellFolder.CcellFileName);
        var ccell = CellPersistence.LoadFromFile(path);
        ccell.PrimarySchematic = Path.GetFileName(schematic);
        foreach (var p in cell.Parameters)
            ccell.Parameters.Add(new CcellParameter { Name = p.Name, DefaultExpression = p.DefaultExpression ?? "", Unit = p.Unit ?? "", ShowOnSchematic = false });
        CellPersistence.SaveToFile(path, ccell);
        return schematic;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the failure itself is what is reported */ }
    }

    private static void RemoveIfEmpty(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The variables <paramref name="expressions"/> read, through one another, in the order they are declared.</summary>
    internal static IReadOnlyList<Variable> Used(IReadOnlyList<Variable> variables, IEnumerable<string> expressions)
    {
        if (variables.Count == 0) return [];
        var byName = new Dictionary<string, Variable>(StringComparer.Ordinal);
        foreach (var v in variables) byName.TryAdd(v.Name, v);
        var used = new HashSet<Variable>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<string>(expressions);
        while (queue.TryDequeue(out string? text))
        {
            IEnumerable<string> refs;
            try { refs = AstWalker.CollectRefs(Parser.Parse(text)); }
            catch (Exception ex) when (ex is ExpressionException or FormatException or ArgumentException) { continue; }   // a name or a path, not an expression
            foreach (string r in refs)
                if (byName.TryGetValue(r, out var v) && used.Add(v)) queue.Enqueue(v.Expression ?? "");
        }
        return [.. variables.Where(used.Contains)];
    }
}

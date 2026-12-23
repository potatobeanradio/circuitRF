using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf import netlist &lt;file&gt; --into &lt;workspace-or-dir&gt;</c> — File ▸ Import ▸ Netlist…, headlessly: a SPICE, ngspice,
/// VACASK, <c>.cnl</c> or <c>define … end</c> netlist as a new cell with a drawn schematic.
///
/// <para><b>It owns no reading and no drawing</b>: both are <see cref="NetlistImport"/> in <c>src/Design</c>, the function the menu
/// calls. What the menu asks in a dialog is a flag here: <c>--name</c> is the cell's name, and <c>--cell</c> and <c>--section</c> are
/// the definition picker's, for a file that holds <c>.subckt</c> and <c>.model</c> definitions and no circuit of its own. Several
/// definitions and no <c>--cell</c> is a refusal listing them.</para>
/// </summary>
internal static class ImportNetlist
{
    public const string UsageText =
        "       circuitrf import netlist <file> --into <workspace-or-dir> [--name N] [--cell DEF[,DEF]] [--section S] [--list]";

    public static int Run(string[] args)
    {
        string? source = null, into = null, name = null, cell = null, section = null;
        bool list = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--into" when i + 1 < args.Length: into = args[++i]; break;
                case "--name" when i + 1 < args.Length: name = args[++i]; break;
                case "--cell" when i + 1 < args.Length: cell = args[++i]; break;
                case "--section" when i + 1 < args.Length: section = args[++i]; break;
                case "--list": list = true; break;
                default:
                    if (args[i].StartsWith('-')) { JsonRun.Report(CliDiagnostics.ImportUnknownOption(args[i])); return Usage(); }
                    if (source is not null) { JsonRun.Report(CliDiagnostics.ImportMultipleSources()); return Usage(); }
                    source = args[i];
                    break;
            }
        }
        if (source is null) { JsonRun.Report(CliDiagnostics.ImportSourceRequired()); return Usage(); }
        JsonRun.InputPath = source;
        if (!File.Exists(source)) return JsonRun.Fail(CliDiagnostics.ImportSourceNotFound(source));

        var read = NetlistImport.Read(source);
        if (!read.Ok) return JsonRun.Fail(CliDiagnostics.ImportRefused(read.Refusal!));
        if (list) return List(read, section);

        IReadOnlyList<SpiceCellCandidate> chosen = [];
        SpiceCellScan? scan = null;
        if (Definitions(read, cell, section, several: true, out scan, out chosen) is { } refusal) return refusal;
        if (name is not null && chosen.Count > 1) return JsonRun.Fail(CliDiagnostics.ImportNetlistNameForSeveral());

        if (into is null) { JsonRun.Report(CliDiagnostics.ImportNetlistIntoRequired()); return Usage(); }
        string parentDir = Path.GetFullPath(into);
        if (File.Exists(parentDir) && Path.GetFileName(parentDir).Equals(".cws", StringComparison.OrdinalIgnoreCase))
            parentDir = Path.GetDirectoryName(parentDir)!;
        if (!Directory.Exists(parentDir)) return JsonRun.Fail(CliDiagnostics.NewParentNotFound(parentDir));
        if (WorkspaceCreate.UnwritableParentRefusal(parentDir, "The netlist was not imported") is { } unwritable)
            return JsonRun.Fail(CliDiagnostics.NewRefused(unwritable));

        var result = scan is null
            ? NetlistImport.Import(read, parentDir, name ?? read.SuggestedName)
            : NetlistImport.ImportDefinitions(read, scan, [.. chosen.Select(c => (c, name ?? SpiceCellImport.SuggestCellName(c)))], parentDir);
        Report(result.Warnings, result.Notes);
        if (!result.Ok) return JsonRun.Fail(CliDiagnostics.ImportRefused(result.Refusal!));

        Console.WriteLine(result.CellDir);
        JsonRun.AddOutput("cell", result.CellDir!);
        Console.WriteLine(result.SchematicPath);
        JsonRun.AddOutput("schematic", result.SchematicPath!);
        foreach (string created in result.AlsoCreated) { Console.WriteLine(created); JsonRun.AddOutput("cell", created); }
        return 0;
    }

    /// <summary>What the caller must act on as warnings, the rest of the report as notes, both on stderr and in the document.</summary>
    internal static void Report(IEnumerable<string> warnings, IEnumerable<string> notes)
    {
        foreach (string n in notes) { Console.Error.WriteLine($"[circuitRF] {n}"); JsonRun.Note(CliDiagnostics.ImportMessage(n)); }
        foreach (string w in warnings) { Console.Error.WriteLine($"warning: {w}"); JsonRun.Note(CliDiagnostics.ImportNetlistWarning(w)); }
    }

    /// <summary>
    /// Which definitions of a file that holds nothing else, on the picker's terms: the only one is taken, and several with no
    /// <paramref name="cell"/> is a refusal that lists them. <paramref name="scan"/> is null for a netlist with a circuit of its own,
    /// where naming a definition is refused.
    /// </summary>
    internal static int? Definitions(NetlistImportRead read, string? cell, string? section, bool several,
                                     out SpiceCellScan? scan, out IReadOnlyList<SpiceCellCandidate> chosen)
    {
        (scan, chosen) = (null, []);
        string file = Path.GetFileName(read.SourcePath);
        if (read.Kind != NetlistFileKind.SpiceLibrary)
            return cell is null && section is null ? null
                : JsonRun.Fail(CliDiagnostics.ImportNetlistNotDefinitions(file, cell is null ? "--section" : "--cell"));

        scan = SpiceCellImport.Scan(read.SourcePath, section, placeholders: true);
        if (section is null ? scan.SectionNames.Count > 0 && scan.Supported.Count == 0 : !scan.SectionNames.Contains(section, StringComparer.OrdinalIgnoreCase))
            return JsonRun.Fail(CliDiagnostics.ImportNetlistSection(file, string.Join(", ", scan.SectionNames)));
        if (scan.Error is { } error) return JsonRun.Fail(CliDiagnostics.ImportRefused(error));
        if (scan.Supported.Count == 0)
            return JsonRun.Fail(CliDiagnostics.ImportNetlistNothing(file, string.Join(" ", scan.Candidates.Select(c => $"{c.Name}: {c.Detail}"))));

        if (cell is null)
        {
            if (scan.Candidates.Count > 1) return JsonRun.Fail(CliDiagnostics.ImportNetlistAmbiguous(file, Listing(scan)));
            chosen = scan.Supported;
            return null;
        }
        var picked = new List<SpiceCellCandidate>();
        foreach (string wanted in cell.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (scan.Candidates.FirstOrDefault(c => c.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is not { } found)
                return JsonRun.Fail(CliDiagnostics.ImportNetlistNoDefinition(file, wanted, Listing(scan)));
            if (!found.IsSupported) return JsonRun.Fail(CliDiagnostics.ImportNetlistNothing(file, $"{found.Name}: {found.Detail}"));
            if (!picked.Contains(found)) picked.Add(found);
        }
        if (picked.Count == 0 || (picked.Count > 1 && !several)) return JsonRun.Fail(CliDiagnostics.ImportNetlistAmbiguous(file, Listing(scan)));
        chosen = picked;
        return null;
    }

    private static string Listing(SpiceCellScan scan) => string.Join(", ", scan.Candidates.Select(c => c.Name));

    private static int List(NetlistImportRead read, string? section)
    {
        string file = Path.GetFileName(read.SourcePath);
        if (read.Kind != NetlistFileKind.SpiceLibrary)
        {
            string line = $"{file} is one circuit; it imports as '{read.SuggestedName}'.";
            Console.WriteLine(line);
            JsonRun.Note(CliDiagnostics.ImportMessage(line));
            return 0;
        }
        var scan = SpiceCellImport.Scan(read.SourcePath, section, placeholders: true);
        var lines = scan.SectionNames.Select(s => $"section {s}").Concat(scan.Candidates.Select(c => $"{c.Name}  {c.TypeLabel}  {c.Detail}"));
        foreach (string line in lines) { Console.WriteLine(line); JsonRun.Note(CliDiagnostics.ImportMessage(line)); }
        return 0;
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Usage:" + UsageText[6..]);
        return 1;
    }
}

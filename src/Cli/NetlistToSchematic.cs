using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf netlist &lt;netlist&gt; --to-schematic [-o out.csch]</c> — the extraction run
/// backwards: a drawn schematic from a netlist (brief-agent-authoring-overview.md AA-6).
///
/// <para><b>It owns no reading, placement or routing.</b> The netlist is read and drawn by
/// <see cref="NetlistSchematic.FromFile"/> in <c>src/Design</c>, below the firewall — the same call a plugin's
/// <c>schematic</c> view makes (brief-plg-3 §4), so the panel and this verb cannot draw one netlist two ways. What is here is argument parsing,
/// refusals and reporting, on <c>src/Cli/Authoring.cs</c>' terms.</para>
///
/// <para><b>Every other netlist</b> — a SPICE or VACASK deck, a <c>define … end</c> netlist, a <c>.cnl</c> that defines cells — is
/// <see cref="NetlistImport.Draw"/>, which writes the cells it calls beside the drawing. A type circuitRF does not know is a placeholder
/// cell and a warning there, and a refusal in a <c>.cnl</c>, where it is a mistake in what was written.</para>
///
/// <para><b>A flag, not an inference from <c>-o</c>'s extension.</b> Everywhere else the verb's
/// direction is "a schematic becomes a netlist", and a <c>.cnl</c> given to it is a refusal; reversing
/// the direction silently because <c>-o</c> happened to end in <c>.csch</c> would make one typo turn
/// an extraction into a drawing. The flag says which way the caller meant.</para>
///
/// <para><b>The netlist is read as written</b>, with <see cref="CnlReader"/> and NOT with the
/// technology binding a run uses: the binding writes the workspace's substrate INTO each microstrip
/// line, and a drawing that carried those numbers would carry them twice once its own extraction
/// bound the same technology again. Left unbound, the drawing means exactly what the netlist meant
/// wherever it is saved.</para>
/// </summary>
internal static class NetlistToSchematic
{
    public static int Run(string path, DocumentKind kind, string? output, string? cell = null, string? section = null)
    {
        bool cnl = kind == DocumentKind.Netlist;
        if (!cnl && (!File.Exists(path) || (kind != DocumentKind.Unknown
                     && !NetlistImport.FileExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))))
            return JsonRun.Fail(CliDiagnostics.NetlistToSchematicNotANetlist(path, DocumentKinds.Name(kind)));

        if (output is not null
            && !string.Equals(Path.GetExtension(output), ".csch", StringComparison.OrdinalIgnoreCase))
            return JsonRun.Fail(CliDiagnostics.NetlistToSchematicOutputNotCsch(
                output, Path.GetExtension(output) is { Length: > 0 } e ? e : "(none)"));

        string full = Path.GetFullPath(path);
        string target = output is not null ? Path.GetFullPath(output) : full;
        string targetDir = Path.GetDirectoryName(target)!;

        if (cnl && cell is not null) return JsonRun.Fail(CliDiagnostics.NetlistToSchematicConflictingFlag("--cell"));
        if (cnl && section is not null) return JsonRun.Fail(CliDiagnostics.NetlistToSchematicConflictingFlag("--section"));
        if (!cnl) return Draw(path, full, output, cell, section, placeholders: true);

        NetlistSchematicResult drawn;
        try
        {
            drawn = NetlistSchematic.FromFile(full, targetDir);
            if (drawn.Schematic is null && CnlReader.ReadFile(full).Library.Cells.Count > 0)
                return Draw(path, full, output, null, null, placeholders: false);
        }
        catch (Exception ex) { return JsonRun.Fail(CliDiagnostics.NetlistToSchematicUnreadable(path, ex.Message)); }

        if (drawn.Schematic is null)
        {
            // Every cause, not the first: a caller who fixes one and runs again to find the next
            // is doing by hand what this loop does for free.
            for (int i = 0; i < drawn.Refusals.Count - 1; i++)
                JsonRun.Report(CliDiagnostics.NetlistToSchematicRefused(path, drawn.Refusals[i]));
            return JsonRun.Fail(CliDiagnostics.NetlistToSchematicRefused(path, drawn.Refusals[^1]));
        }

        foreach (string note in drawn.Notes)
        {
            Console.Error.WriteLine("warning: " + note);
            JsonRun.Note(CliDiagnostics.NetlistToSchematicNote(note));
        }

        if (output is null) return ToStdout(full, path, drawn.Schematic);
        string json = SchematicPersistence.Serialize(drawn.Schematic, Path.GetFileNameWithoutExtension(target));

        if (MakeCell(output, targetDir, drawn.Schematic, out string? newCcell) is { } failed) return failed;

        try
        {
            Directory.CreateDirectory(targetDir);
            File.WriteAllText(target, json, new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex) { return JsonRun.Fail(CliDiagnostics.NetlistWriteFailed(output, ex.Message)); }

        if (newCcell is not null) JsonRun.AddOutput("ccell", newCcell);
        JsonRun.AddOutput("csch", output);
        Console.WriteLine(output);
        Console.Error.WriteLine($"[circuitRF] drew {Path.GetFileName(path)} -> {output}");
        return 0;
    }

    /// <summary>A netlist <see cref="NetlistImport"/> reads: drawn, written with the cells it calls, and reported.</summary>
    private static int Draw(string path, string full, string? output, string? cell, string? section, bool placeholders)
    {
        var read = NetlistImport.Read(full);
        if (!read.Ok) return JsonRun.Fail(CliDiagnostics.NetlistToSchematicRefused(path, read.Refusal!));
        if (ImportNetlist.Definitions(read, cell, section, several: false, out var scan, out var chosen) is { } refusal) return refusal;
        if (scan is not null) read = NetlistImport.Choose(read, scan, chosen[0]);

        var drawing = NetlistImport.Draw(read, output ?? Path.ChangeExtension(full, ".csch"), write: output is not null, placeholders);
        ImportNetlist.Report(drawing.Warnings, drawing.Notes);
        if (drawing.Refusal is { } why) return JsonRun.Fail(CliDiagnostics.NetlistToSchematicRefused(path, why));
        if (output is null) return ToStdout(full, path, drawing.Schematic!);

        if (MakeCell(output, Path.GetDirectoryName(Path.GetFullPath(output))!, drawing.Schematic!, out string? ccell) is { } failed) return failed;
        if (ccell is not null) JsonRun.AddOutput("ccell", ccell);
        JsonRun.AddOutput("csch", output);
        Console.WriteLine(output);
        foreach (string created in drawing.AlsoCreated) { Console.WriteLine(created); JsonRun.AddOutput("cell", created); }
        Console.Error.WriteLine($"[circuitRF] drew {Path.GetFileName(path)} -> {output}");
        return 0;
    }

    /// <summary>The relative references in it were written against the netlist's own folder, which is where
    /// <c>&gt; name.csch</c> beside it puts the file.</summary>
    private static int ToStdout(string full, string path, SchematicEditModel drawn)
    {
        string json = SchematicPersistence.Serialize(drawn, Path.GetFileNameWithoutExtension(full));
        JsonRun.Document = new RfCore.Export.DocumentJson(full, DocumentKinds.Name(DocumentKind.Schematic), json);
        Console.Out.Write(json);
        Console.Error.WriteLine($"[circuitRF] drew {Path.GetFileName(path)} "
                              + $"({drawn.Components.Count} symbol(s), {drawn.Wires.Count} wire(s))");
        return 0;
    }

    /// <summary>
    /// A drawing written into <c>&lt;cell&gt;/schematic/</c> of a cell that has no <c>.ccell</c> yet makes that cell: without one the
    /// folder is not a cell, and the GUI does not list it. Created as New Cell creates one (<c>CellFolder.CreateCellFolder</c>), a test
    /// bench when the drawing carries analyses, as a GUI save marks it.
    /// </summary>
    private static int? MakeCell(string output, string targetDir, SchematicEditModel drawn, out string? newCcell)
    {
        newCcell = null;
        if (string.Equals(Path.GetFileName(targetDir), CellFolder.SchematicSubFolder, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(targetDir) is { } cellDir
            && !File.Exists(Path.Combine(cellDir, CellFolder.CcellFileName))
            && Path.GetDirectoryName(cellDir) is { } parentDir)
        {
            try
            {
                CellFolder.CreateCellFolder(parentDir, Path.GetFileName(cellDir),
                    new CcellFile { Terminals = [], IsTestBench = drawn.Analyses.Count > 0 });
                newCcell = Path.Combine(cellDir, CellFolder.CcellFileName);
            }
            catch (Exception ex) { return JsonRun.Fail(CliDiagnostics.NetlistWriteFailed(output, ex.Message)); }
        }
        return null;
    }
}

// ABL from the command line (brief ABL-1 R-abl-72): `convert` both ways, and `import schematic`. Argument handling and
// reporting only; AblReader, AblImport and AblExport are what the window calls too.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Interchange.Abl;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Cli;

internal static class AblVerb
{
    /// <summary>Every cell of a library, or the one named and those it places, as cell folders under <paramref name="into"/>.</summary>
    /// <param name="partMap">What a part becomes, each as <c>PART=COMPONENT</c> or <c>PART=symbol</c>.</param>
    /// <param name="listParts">With <paramref name="list"/>, what each part would become as well.</param>
    public static int Import(string source, string? into, string? cell, bool list, IReadOnlyList<string> partMap, bool listParts = false)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string m in partMap)
        {
            int eq = m.IndexOf('=');
            if (eq <= 0 || eq + 1 == m.Length) return JsonRun.Fail(CliDiagnostics.ConvertAblBadMap(m));
            map[m[..eq].Trim()] = m[(eq + 1)..].Trim();
        }
        var options = new AblImportOptions { Cells = cell is null ? null : [cell], Map = map };
        var read = AblReader.Read(source);
        if (read.Library is not { } library) return JsonRun.Fail(CliDiagnostics.AblRefused(read.Refusal!));
        Console.Error.WriteLine($"[circuitRF] format: ABL{(library.Version.Length > 0 ? $", version {library.Version}" : "")}");
        if (list)
        {
            foreach (var c in library.Cells)
            {
                Console.WriteLine(c.Name);
                JsonRun.Note(CliDiagnostics.ConvertCellListed(c.Name));
            }
            if (!listParts) return 0;
            var preview = AblImport.Preview(library, source, into is null ? "." : Path.GetFullPath(into), options);
            if (!preview.Ok) return JsonRun.Fail(CliDiagnostics.AblRefused(preview.Refusal!));
            foreach (var t in preview.Types)
            {
                string said = $"{t.Library}/{t.Cell} ({string.Join(", ", t.Instances)}) -> {t.Becomes}{(t.Lost.Count > 0 ? $"; differences: {string.Join("; ", t.Lost)}" : "")}";
                Console.WriteLine(said);
                JsonRun.Note(CliDiagnostics.ConvertNote(said));
            }
            return 0;
        }
        if (into is null) return JsonRun.Fail(CliDiagnostics.ConvertOutputRequired());
        string parent = Path.GetFullPath(into);
        if (File.Exists(parent) && Path.GetFileName(parent).Equals(".cws", StringComparison.OrdinalIgnoreCase)) parent = Path.GetDirectoryName(parent)!;
        bool made = !Directory.Exists(parent);
        AblImportResult result;
        try
        {
            Directory.CreateDirectory(parent);
            result = AblImport.Import(library, source, parent, options);
            if (!result.Ok && made) Directory.Delete(parent);   // only when empty, which a refusal leaves it
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return JsonRun.Fail(CliDiagnostics.AblRefused($"{parent} could not be written: {e.Message}"));
        }
        Report(result.Messages);
        if (!result.Ok) return JsonRun.Fail(CliDiagnostics.AblRefused(result.Refusal!));
        foreach (string dir in result.Cells.Concat(result.SymbolCells))
        {
            Console.WriteLine(dir);
            JsonRun.AddOutput("cell", dir);
        }
        if (result.Technology is { } technology)
        {
            Console.WriteLine(technology);
            JsonRun.AddOutput("technology", technology);
        }
        return result.Matched ? 0 : JsonRun.Fail(CliDiagnostics.AblNotMatched());
    }

    /// <summary>A cell, a schematic file, or every cell of a workspace (or the one <paramref name="cell"/> names) as one library.</summary>
    public static int Export(string input, string? output, string? cell)
    {
        if (output is null) return JsonRun.Fail(CliDiagnostics.ConvertOutputRequired());
        if (Path.GetFileName(input).Equals(".cws", StringComparison.OrdinalIgnoreCase)) input = Path.GetDirectoryName(Path.GetFullPath(input))!;
        if (cell is not null)
        {
            string dir = Path.Combine(input, cell);
            if (!CellLookup.LooksLikeCellFolder(dir)) return JsonRun.Fail(CliDiagnostics.ConvertAblNoCell(cell, input));
            input = dir;
        }
        var result = AblExport.Write([input], output);
        Report(result.Messages);
        if (!result.Ok) return JsonRun.Fail(CliDiagnostics.AblRefused(result.Refusal!));
        Console.WriteLine(output);
        JsonRun.AddOutput("abl", output);
        return 0;
    }

    private static void Report(IReadOnlyList<string> messages)
    {
        foreach (string m in messages)
        {
            Console.Error.WriteLine($"note: {m}");
            JsonRun.Note(CliDiagnostics.ConvertNote(m));
        }
    }
}

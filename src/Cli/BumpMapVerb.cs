using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf import bump-map &lt;table&gt; --into &lt;cell | .clay&gt;</c> draws a bump for each row of a table of name, x, y and net, and
/// <c>circuitrf convert &lt;.clay&gt; -o &lt;.csv&gt;</c> writes that table from a layout. Both are <see cref="BumpTable"/> in <c>src/Design</c>.
/// </summary>
internal static class BumpMapVerb
{
    public const string UsageText =
        "       circuitrf import bump-map <table> --into <cell | file.clay> [--type T] [--on <metal>] [--units um|mm|mil|nm|in]";

    public static int Import(string[] args)
    {
        string? source = null, into = null, typeName = null, onName = null, units = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--into" when i + 1 < args.Length: into = args[++i]; break;
                case "--type" when i + 1 < args.Length: typeName = args[++i]; break;
                case "--on" when i + 1 < args.Length: onName = args[++i]; break;
                case "--units" when i + 1 < args.Length: units = args[++i]; break;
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
        if (into is null) return Refuse("--into <cell or .clay> says which die the bumps are drawn on.");
        if (units is not null && !BumpTable.KnowsUnit(units)) return Refuse($"'{units}' is not a unit. Known: um, mm, mil, nm, in.");
        if (Open(into, out var view, out string clay, out string techPath, out var tech) is { } refusal) return refusal;

        string text;
        try { text = File.ReadAllText(source); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Refuse(e.Message); }
        if (BumpTable.Read(text, units, out string? why) is not { } table)
            return Refuse($"{Path.GetFileName(source)}: {why}{(why!.Contains("unit") && units is null ? " Say --units um, mm, mil, nm or in." : "")}");

        bool had = tech.Bumps.Count > 0 && (typeName is null || BumpTypes.Find(tech, typeName) is not null);
        var metal = onName is null ? BumpPlacer.MetalOf(view, clay, tech)
                                   : tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && string.Equals(l.Name, onName, StringComparison.OrdinalIgnoreCase));
        if (onName is not null && metal is null)
            return Refuse($"there is no metal '{onName}'. Known: {string.Join(", ", tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).Select(l => l.Name))}.");
        string usual = onName is not null && ReferenceEquals(metal, BumpTypes.OuterConductor(tech, PlacementSide.Bottom)) ? BumpTypes.UsualBall : BumpTypes.Usual;
        had &= typeName is not null || onName is null || tech.Bumps.Any(b => b.On == metal!.Name);
        var type = typeName is null && had ? tech.Bumps.First(b => onName is null || b.On == metal!.Name) : BumpTypes.Install(tech, typeName ?? usual, metal: metal);
        if (type is not null && onName is not null && type.On != metal!.Name)
            return Refuse($"{type.Name} is built on {type.On} in {Path.GetFileName(techPath)}, not on {metal.Name}. Name another --type, or change it in the technology's Bumps tab.");
        if (type is null) return Refuse($"there is no bump type '{typeName}'. Known: {string.Join(", ", BumpTypes.Offered(tech).Select(t => t.Name))}.");

        var done = table.Draw(view, clay, tech, type);
        try
        {
            if (!had) TechPersistence.SaveToFile(techPath, tech);
            LayoutPersistence.SaveToFile(clay, view);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Refuse(e.Message); }

        var warnings = new List<string>(done.Said);
        if (table.Skipped.Count > 0) warnings.Add($"No position on line {string.Join(", ", table.Skipped)}: left out.");
        var notes = new List<string> { $"{table.Columns}, in {table.Unit}.", $"{done.Shapes.Count} of {type.Name} drawn{(done.AlreadyThere > 0 ? $", {done.AlreadyThere} already there" : "")}." };
        ImportNetlist.Report(warnings, notes);
        Console.WriteLine(clay);
        JsonRun.AddOutput("layout", clay);
        if (!had) { Console.WriteLine(techPath); JsonRun.AddOutput("technology", techPath); }
        return 0;

        static int Refuse(string why) => JsonRun.Fail(CliDiagnostics.ImportRefused("import bump-map: " + why));
    }

    /// <summary>True for a target <c>convert</c> writes the table to.</summary>
    public static bool IsTarget(string? output) => output is not null && Path.GetExtension(output).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    public static int Export(string input, string output)
    {
        if (Open(input, out var view, out string clay, out _, out var tech) is { } refusal) return refusal;
        var rows = BumpTable.Of(view, clay, tech);
        if (rows.Count == 0) return JsonRun.Fail(CliDiagnostics.ImportRefused($"convert: {Path.GetFileName(clay)} has no bumps to list."));
        try { File.WriteAllText(output, BumpTable.Write(rows)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return JsonRun.Fail(CliDiagnostics.ImportRefused("convert: " + e.Message)); }
        Console.Error.WriteLine($"[circuitRF] {rows.Count} bumps");
        Console.WriteLine(output);
        JsonRun.AddOutput("bump-map", output);
        return 0;
    }

    private static int? Open(string path, out LayoutView view, out string clay, out string techPath, out Technology tech)
    {
        (view, clay, techPath, tech) = (null!, Path.GetFullPath(path), "", null!);
        if (Directory.Exists(clay))
        {
            if (CellFolder.ResolvePrimary(clay, ViewType.Layout).ResolvedName is not { } name) return Fail($"{path} has no layout.");
            clay = Path.Combine(CellFolder.SubFolderPath(clay, ViewType.Layout), name);
        }
        if (!File.Exists(clay) || !Path.GetExtension(clay).Equals(".clay", StringComparison.OrdinalIgnoreCase)) return Fail($"{path} is not a cell or a .clay.");
        try { view = LayoutPersistence.LoadFromFile(clay); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { return Fail($"{path}: {e.Message}"); }
        var resolved = TechnologyResolver.ResolveForDocument(view.TechRef, clay, WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clay)!), new TechnologyCache());
        if (resolved.Resolution is not { Tech: { } found, ResolvedPath: { } at }) return Fail($"{path} has no technology.");
        (tech, techPath) = (found, at);
        return null;

        static int Fail(string why) => JsonRun.Fail(CliDiagnostics.ImportRefused("bump map: " + why));
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Usage:" + UsageText[6..]);
        return 1;
    }
}

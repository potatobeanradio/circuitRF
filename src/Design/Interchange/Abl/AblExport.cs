// Export ABL: the one function File > Export and `convert` call (D7).
//
// Schematics only, and everything in them: every component, the cells they place, their ports, variables and analyses. A
// part ABL's own libraries are known to hold is written as that part; every other is written under circuitRF's name for it,
// as a cell of the library `circuitRF`, with circuitRF's parameters. Nothing is refused for having no counterpart: the
// program that reads the file decides what to make of a name, and AblImport makes the same component of it again.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Schematic.Import;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Interchange.Abl;

/// <param name="Cells">The cells written.</param>
/// <param name="Messages">What was written, and what was not carried.</param>
public sealed record AblExportResult(IReadOnlyList<string> Cells, IReadOnlyList<string> Messages, string? Refusal)
{
    public bool Ok => Refusal is null;
}

public static partial class AblExport
{
    /// <summary>
    /// Writes the schematics of <paramref name="inputs"/> as one library at <paramref name="outputPath"/>: each is a cell
    /// folder, a <c>.csch</c>, or a workspace or folder, which is every cell under it that has a schematic.
    /// </summary>
    public static AblExportResult Write(IReadOnlyList<string> inputs, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        AblExportResult Refused(string why) => new([], [], why);
        var schematics = new List<(string Name, SchematicEditModel Model, string? Folder)>();
        foreach (string input in inputs.Select(i => Path.TrimEndingDirectorySeparator(Path.GetFullPath(i))))
        {
            bool one = !Directory.Exists(input) || CellLookup.LooksLikeCellFolder(input);
            foreach (string item in one ? [input] : CellsUnder(input))
            {
                string path = item;
                if (Directory.Exists(item))
                {
                    if (CellFolder.ResolvePrimary(item, ViewType.Schematic).ResolvedName is not { } file)
                    {
                        if (one) return Refused($"{Path.GetFileName(item)} has no schematic to export.");
                        continue;
                    }
                    path = Path.Combine(CellFolder.SubFolderPath(item, ViewType.Schematic), file);
                }
                try { schematics.Add((Directory.Exists(item) ? Path.GetFileName(item) : Path.GetFileNameWithoutExtension(item), SchematicPersistence.LoadFromFile(path).model, FolderOf(path))); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
                {
                    return Refused($"{path} could not be read: {e.Message}");
                }
            }
        }
        return Write(schematics, outputPath);
    }

    /// <summary>The cell folder a schematic file is in, or null for a file of its own.</summary>
    public static string? FolderOf(string schematic) =>
        Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(schematic))) is { } dir && CellLookup.LooksLikeCellFolder(dir) ? dir : null;

    /// <summary>Writes the schematics, and every cell of the workspace they place, as one library at
    /// <paramref name="outputPath"/>, beside it first and renamed when complete (R-abl-33).</summary>
    /// <param name="schematics">Each with the cell folder it is the schematic of, or null.</param>
    public static AblExportResult Write(IReadOnlyList<(string Name, SchematicEditModel Model, string? Folder)> schematics, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(schematics);
        var messages = new List<string>();
        AblExportResult Refused(string why) => new([], messages, why);
        if (schematics.Count == 0) return Refused("There is no schematic to export.");
        if (schematics.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return Refused($"Two of the schematics are named '{twice.Key}'.");

        string library = Path.GetFileNameWithoutExtension(outputPath);
        if (library.Equals(AblParts.Library, StringComparison.OrdinalIgnoreCase)) library += "_cells";   // that name is the components' library
        var taken = schematics.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byFolder = schematics.Where(s => s.Folder is not null).DistinctBy(s => Path.GetFullPath(s.Folder!)).ToDictionary(s => Path.GetFullPath(s.Folder!), s => s.Name);
        var queue = new Queue<(string Name, SchematicEditModel Model, string? Folder)>(schematics);
        var cells = new List<AblCell>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, model, _) in schematics)
            foreach (var c in model.Components.Where(c => c.CellRef is not null))
                if (DiskCellResolver.Instance.Resolve(c, model) is { } cell) placed.Add(Path.GetFullPath(cell.Key));

        // The name a placed cell has in the file; one with a schematic is written too, whether it was asked for or not.
        string CellNamed(CellResolution cell)
        {
            string folder = Path.GetFullPath(cell.Key);
            placed.Add(folder);
            if (byFolder.TryGetValue(folder, out var name)) return name;
            byFolder[folder] = name = AblSchematicBuild.Unique(cell.CellName, taken);
            queue.Enqueue((name, cell.Schematic, folder));
            return name;
        }
        while (queue.TryDequeue(out var next))
            cells.Add(new AblCell(next.Name, ViewOf(next.Model, next.Name, next.Folder, next.Folder is { } f && placed.Contains(Path.GetFullPath(f)), library, CellNamed, messages), []));

        string text = Text(new AblLibrary(library, AblFixedStrings.Version, cells, []));
        try { AtomicFile.WriteAllText(Path.GetFullPath(outputPath), text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Refused($"{outputPath} could not be written: {e.Message}"); }
        messages.Insert(0, $"Exported {cells.Count} schematic(s) to {Path.GetFileName(outputPath)}: {string.Join(", ", cells.Select(c => c.Name))}.");
        return new AblExportResult([.. cells.Select(c => c.Name)], messages, null);
    }

    /// <summary>The cell folders under a folder, in name order, never looking inside one or in a hidden folder.</summary>
    private static IEnumerable<string> CellsUnder(string folder)
    {
        foreach (string dir in Directory.GetDirectories(folder).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.Ordinal))
            if (CellLookup.LooksLikeCellFolder(dir)) yield return dir;
            else foreach (string below in CellsUnder(dir)) yield return below;
    }

    // ── a schematic as a view ───────────────────────────────────────────────────────────────────

    private static AblSchematicView ViewOf(SchematicEditModel model, string cell, string? folder, bool placed, string library, Func<CellResolution, string> cellNamed, List<string> messages)
    {
        var instanceNames = model.Components.Select(c => c.InstanceName).ToHashSet(StringComparer.Ordinal);
        int nameless = 1, grounds = 1, sweeps = 0, unnamed = 0;
        foreach (var c in model.Components.Where(c => c.InstanceName.Length == 0)) c.InstanceName = Fresh(AblParts.NameOf(c.Symbol), ref nameless, instanceNames);

        // A disabled part keeps its nets in the file and is marked there, so the nets are read with every part enabled.
        var states = model.Components.ToDictionary(c => c, c => c.Disable);
        foreach (var c in model.Components) c.Disable = DisableState.None;
        var extracted = NetExtractor.Extract(model, cell, new ImportConnectivity.BlackBoxCells(model));
        foreach (var (c, state) in states) c.Disable = state;
        var stated = extracted.TestBench.Instances.DistinctBy(i => i.InstanceName).ToDictionary(i => i.InstanceName, i => i.Overrides, StringComparer.Ordinal);

        var scope = new Scope("export");
        foreach (var v in extracted.TestBench.GlobalVariables) scope.Bind(v.Name, v.Expression, v.Unit);
        var evaluator = new Evaluator();
        bool computed = false;

        // What changes from one use of the cell, or one point of a sweep, to the next has no one number.
        var parameters = folder is null ? [] : DiskCellResolver.ParametersOf(folder);
        var varying = parameters.Select(p => p.Name).Concat(model.Analyses.OfType<ParametricSweepAnalysis>().Select(a => a.SweepVarName)).ToHashSet(StringComparer.Ordinal);
        for (bool more = true; more;)
        {
            more = false;
            foreach (var v in extracted.TestBench.GlobalVariables) if (!varying.Contains(v.Name) && Varies(v.Expression)) more = varying.Add(v.Name);
        }
        bool Varies(string expression) => varying.Count > 0 && Name().Matches(expression).Any(m => varying.Contains(m.Value));

        // The value as another program takes it: a number as it is written, anything else worked out, and what cannot be
        // worked out as it is written.
        string ValueOf(string expression, string unit, string baseUnit = "")
        {
            string e = expression.Trim();
            if (e.Length >= 2 && e[0] == '"' && e[^1] == '"') return e[1..^1];
            string engine = UnitNormalizer.ToEngineUnit(unit);
            if (double.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out _) && AblValue.Parse($"{e} {engine}") is not null)
                return AblValue.Format(e, unit);
            if (!Varies(e))
                try
                {
                    var v = evaluator.Eval(e, scope, engine.Length == 0 ? null : engine);
                    string said;
                    if (v.Kind == ValueKind.Real) said = Scaled(v.AsReal(), baseUnit);
                    else
                    {
                        var z = v.AsComplex();
                        said = z.Imaginary == 0 ? Number(z.Real) : $"{Number(z.Real)}{(z.Imaginary < 0 ? "-" : "+")}j*{Number(Math.Abs(z.Imaginary))}";
                    }
                    computed = true;
                    return said;
                }
                catch (Exception x) when (x is ExpressionException or InvalidOperationException) { }
            return AblValue.Format(Log().Replace(e, "ln("), unit);
        }

        // A parameter of circuitRF's own part, as circuitRF writes it.
        static string AsWritten(string expression, string unit) => expression.Length == 0 || unit is "" or "None" ? expression : $"{expression} {unit}";

        // ── nets ──────────────────────────────────────────────────────────────────────────────
        var labelled = extracted.TestBench.LabeledNets.Concat(model.Components.Where(c => c.Symbol == SymbolKind.Pin).Select(c => c.Parameters.FirstOrDefault(p => p.Name == "Name")?.Expression ?? ""))
                                .Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        string Net(string ours) => names.TryGetValue(ours, out var n) ? n
            : names[ours] = ours != "0" && labelled.Contains(ours) ? ours : Fresh("N__", ref unnamed, labelled);
        var netOf = new Dictionary<(string, int), string>();
        foreach (var (instance, order, p) in AblParts.Ordered(extracted.PinNets)) netOf[(instance, order)] = p.Net;
        string NetAt(EditableComponent c, int port) => Net(netOf.GetValueOrDefault((c.InstanceName, port), $"{c.InstanceName}.{port}"));

        var instances = new List<AblInstance>();
        var ignored = new SortedSet<string>(StringComparer.Ordinal);
        var files = new SortedSet<string>(StringComparer.Ordinal);
        var empty = new SortedSet<string>(StringComparer.Ordinal);
        var libraries = new SortedSet<string>(StringComparer.Ordinal);

        AblInstance Ground((double X, double Y) at) =>
            new AblInstance(AblFixedStrings.LumpedLibrary, AblPartMap.GroundCell, "symbol", Fresh("G", ref grounds, instanceNames), [], [new AblPin("P1", 1, "P__0", Net("0"))],
                            AblGeometry.ToFile(at.X, at.Y).X, AblGeometry.ToFile(at.X, at.Y).Y, -90) { IsGround = true };

        if (parameters.Count > 0)
            instances.Add(Block(AblParts.ParametersCell, [.. parameters.Select(p => new AblParameter(p.Name, AsWritten(p.DefaultExpression ?? "", p.Unit ?? ""), !p.Hidden))]));

        // A cell placed by another, with Terms and no Pin, has its Terms for ports: the cell that places it drives them.
        bool termsArePorts = placed && model.Components.All(c => c.Symbol != SymbolKind.Pin);

        foreach (var c in model.Components)
        {
            if (termsArePorts && c.Symbol is (SymbolKind.Term or SymbolKind.TermG))
            {
                string num = c.Parameters.FirstOrDefault(p => p.Name == "Num")?.Expression ?? "", net = netOf.GetValueOrDefault((c.InstanceName, 0), "");
                var pin = AblParts.PinsOf(new EditableComponent { Symbol = SymbolKind.Pin })[0];
                var term = AblParts.PinsOf(c)[0];
                var tip = SchematicGeometry.LocalToWorld(term.X, term.Y, c.X, c.Y, c.Rotation, c.MirrorX);
                var (tx, ty) = AblGeometry.ToFile(tip.X - pin.X, tip.Y - pin.Y);
                instances.Add(new AblInstance(AblParts.Library, AblParts.NameOf(SymbolKind.Pin), "symbol", c.InstanceName,
                    [new AblParameter("Num", num, true), new AblParameter("Name", labelled.Contains(net) ? net : $"P{num}", false)], [new AblPin("P1", 1, "P__0", NetAt(c, 0))], tx, ty, 0));
                continue;
            }
            if (c.Symbol is SymbolKind.Ground) { instances.Add(Ground((c.X, c.Y))); continue; }

            AblInstance State(AblInstance i) => i with { Deactivated = c.Disable == DisableState.Open, DeactivatedShort = c.Disable == DisableState.Short };
            (double X, double Y) At(float x, float y) => SchematicGeometry.LocalToWorld(x, y, c.X, c.Y, c.Rotation, c.MirrorX);
            foreach (var f in c.Parameters.Where(p => p.Name is "File" or "Record" && p.Expression.Trim('"', ' ').Length > 0)) files.Add(f.Expression.Trim('"', ' '));

            bool grounded = c.Symbol == SymbolKind.TermG;
            var kind = grounded ? SymbolKind.Term : c.Symbol;
            if (c.CellRef is null && AblPartMap.Rows.FirstOrDefault(r => r.Kind == kind && r.ExportLibrary is not null) is { } row)
            {
                var values = new List<AblParameter>();
                foreach (var m in row.Parameters)
                    values.Add(new AblParameter(m.Theirs, c.Parameters.FirstOrDefault(p => p.Name == m.Ours) is { Expression.Length: > 0 } mine
                        ? ValueOf(mine.Expression, mine.Unit, m.Ours switch { "C" => "F", "L" => "H", _ => "" }) : "", true));
                foreach (var p in c.Parameters.Where(p => p.Expression.Length > 0 && row.Parameters.All(m => m.Ours != p.Name)))
                    values.Add(new AblParameter(p.Name, AsWritten(p.Expression, p.Unit), p.ShowOnSchematic));

                // Terminal 1 is at the instance's origin and terminal 2 one inch along its x axis.
                var ends = new (double X, double Y)[2];
                var local = AblParts.PinsOf(c);
                for (int k = 0; k < 2; k++) ends[row.Terminals[k] - 1] = k < local.Count ? At(local[k].X, local[k].Y) : At(0, 200);
                var pins = row.Terminals.Select((t, k) => new AblPin($"P{t}", t, $"P__{t - 1}", grounded && k == 1 ? Net("0") : NetAt(c, k))).OrderBy(p => p.Number).ToList();
                var (x, y) = AblGeometry.ToFile(ends[0].X, ends[0].Y);
                double turn = Math.Round(Math.Atan2(-(ends[1].Y - ends[0].Y), ends[1].X - ends[0].X) * 180 / Math.PI);
                instances.Add(State(new AblInstance(row.ExportLibrary!, row.Cell, "symbol", c.InstanceName, values, pins, x, y, turn)));
                if (grounded) instances.Add(Ground(ends[1]));
                continue;
            }

            // Everything else is placed by its own origin, turned as it is turned here.
            var (angle, mirrorX) = AblGeometry.Transform(c.Rotation, c.MirrorX);
            var (px, py) = AblGeometry.ToFile(c.X, c.Y);
            int ports = extracted.PinNets.Count(p => p.Instance == c.InstanceName);
            AblInstance Placed(string lib, string name, IReadOnlyList<AblParameter> with, IReadOnlyList<AblPin> pins, string view = "symbol") =>
                State(new AblInstance(lib, name, view, c.InstanceName, with, pins, px, py, angle, MirrorX: mirrorX));
            List<AblParameter> Written() => [.. c.Parameters.Select(p => new AblParameter(p.Name, AsWritten(p.Expression, p.Unit), p.ShowOnSchematic))];

            if (c.CellRef is { } cellRef)
            {
                var resolved = CellSymbolResolver.Resolve(cellRef, model.SchematicDirectory, model.HostWorkspaceRoot).Symbol;
                if (CellSymbolResolver.ResolveCcell(cellRef, model.SchematicDirectory ?? "", model.HostWorkspaceRoot)?.LibraryPart is { } part)
                {
                    // A part an ABL import brought in is the part it was.
                    var values = new List<AblParameter>();
                    foreach (string p in part.Parameters.Concat(c.Parameters.Select(x => x.Name)).Distinct(StringComparer.Ordinal))
                        values.Add(c.Parameters.FirstOrDefault(x => x.Name == p) is { Expression.Length: > 0 } mine
                            ? new AblParameter(p, ValueOf(mine.Expression, mine.Unit), mine.ShowOnSchematic) : new AblParameter(p, "", false));
                    instances.Add(Placed(part.Library, part.Cell, values, [.. part.Pins.Select((p, i) => new AblPin(p.Terminal, p.Number, p.Pin, NetAt(c, i)))], part.View));
                    continue;
                }
                if (cellRef.IndexOf("://", StringComparison.Ordinal) is > 0 and var scheme)
                {
                    // A part of a library the workspace references is that library's, by its own name.
                    var path = cellRef[(scheme + 3)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
                    libraries.Add(path[0]);
                    instances.Add(Placed(path[0], path[^1], Written(), Pins(c, ports, _ => "")));
                    continue;
                }
                string name;
                if (DiskCellResolver.Instance.Resolve(c, model) is { } child) name = cellNamed(child);
                else empty.Add(name = Path.GetFileName(cellRef.TrimEnd('/', '\\')));
                var symbolPins = resolved?.Pins.OrderBy(p => p.PortIndex).Select(p => p.Name).ToList();
                instances.Add(Placed(library, name, Written(), Pins(c, ports, k => k < symbolPins?.Count ? symbolPins[k] ?? "" : "")));
                continue;
            }

            var own = Written();
            // The cell an array places once per element is named by a parameter, and is no instance here.
            if (c.Symbol == SymbolKind.PhasedArray && model.SchematicDirectory is { } here && own.FindIndex(p => p.Name == AblParts.ChannelParameter) is >= 0 and var at
                && own[at].Value.Trim('"', ' ') is { Length: > 0 } channel && NameValidator.Validate(channel) is null
                && File.Exists(Path.Combine(here, "..", "..", channel, CellFolder.CcellFileName))
                && DiskCellResolver.Instance.Resolve(new EditableComponent { Symbol = SymbolKind.Generic, CellRef = $"../../{channel}" }, model) is { } perElement)
                own[at] = own[at] with { Value = cellNamed(perElement) };
            if (TechnologyBound.Is(c.Symbol))
            {
                // What the part takes from the technology, which the file does not hold.
                var taken = stated.GetValueOrDefault(c.InstanceName, []).GroupBy(o => o.Name).Where(g => g.Count() > c.Parameters.Count(p => p.Name == g.Key && p.Expression.Length > 0))
                                  .Select(g => (Name: g.Key, Value: AsWritten(g.Last().Expression, g.Last().Unit ?? ""))).ToList();
                if (MicrostripSubstrateInjection.IsMicrostripKind(c.Symbol) && taken.Count == 0) taken = [.. AblSubstrate.Default.Values.Select(v => (v.Name, Number(v.Value)))];
                own.AddRange(taken.Select(t => new AblParameter(AblParts.SubstratePrefix + t.Name, t.Value, false)));
            }
            var defs = SymbolPortDefs.For(c);
            instances.Add(Placed(AblParts.Library, AblParts.NameOf(c.Symbol), own, c.Symbol is SymbolKind.Var or SymbolKind.Meas ? [] : Pins(c, ports, k => k < defs.Length ? defs[k].Name : ""))
                          with { IsVariables = c.Symbol == SymbolKind.Var });
        }

        List<AblPin> Pins(EditableComponent c, int count, Func<int, string> name) =>
            [.. Enumerable.Range(0, count).Select(k => new AblPin(name(k) is var n && Name().Match(n) is { Success: true, Length: var all } && all == n.Length ? n : $"P{k + 1}", k + 1, $"P__{k}", NetAt(c, k)))];

        // Blocks with no place of their own go in a row above the drawing.
        AblInstance Block(string kind, IReadOnlyList<AblParameter> with, string? name = null, string lib = AblParts.Library) =>
            new(lib, kind, "symbol", name ?? Fresh(kind, ref nameless, instanceNames), with, [], 2 * ++sweeps, AblGeometry.ToFile(0, model.Components.Select(c => c.Y).DefaultIfEmpty(0).Min()).Y + 1.5);

        // ── analyses and measurements ─────────────────────────────────────────────────────────
        foreach (var analysis in model.Analyses)
        {
            if (analysis is SParameterAnalysis s && Sweeps(s) is { } blocks)
                foreach (var (b, k) in blocks.Select((b, k) => (b, k)))
                    instances.Add(Block(AblPartMap.SweepCell, b, SchematicImportMap.Identifier(s.Name) + (blocks.Count > 1 ? $"_{k + 1}" : ""), AblFixedStrings.SimulationLibrary));
            else
                instances.Add(Block(AblParts.AnalysisCell, [new AblParameter("Name", analysis.Name, true), new AblParameter(AblParts.AnalysisCell, AnalysisSerialization.Serialize([analysis], []), false)]));
        }
        if (model.Measurements.Count > 0)
            instances.Add(Block(AblParts.NameOf(SymbolKind.Meas), [.. model.Measurements.Select(m => new AblParameter(m.Name, AsWritten(m.Expression, m.Unit ?? ""), true))]));

        if (model.CanvasObjects.Count > 0) ignored.Add("text and drawings");
        if (model.Tuning is not null) ignored.Add("tuning, optimization and yield settings");
        if (computed) messages.Add($"{cell}: the values of resistors, inductors, capacitors and terminations written with variables or expressions were written as numbers.");
        if (ignored.Count > 0) messages.Add($"{cell}: not carried: {string.Join(", ", ignored)}.");
        if (files.Count > 0) messages.Add($"{cell}: names files that are not in the library: {string.Join(", ", files)}.");
        if (libraries.Count > 0) messages.Add($"{cell}: has parts of {string.Join(", ", libraries)}, written by name only.");
        if (empty.Count > 0) messages.Add($"{cell}: {string.Join(", ", empty)} has no schematic, so only its instances were written.");
        return new AblSchematicView("schematic", Wires(model, netOf, Net), instances);

        // An S-parameter run that is nothing but frequencies, as the blocks every program reads; null when it says more.
        List<List<AblParameter>>? Sweeps(SParameterAnalysis s)
        {
            if (AnalysisSerialization.Serialize([s], []) != AnalysisSerialization.Serialize([new SParameterAnalysis(s.Name, s.Sweeps)], [])) return null;
            var all = new List<List<AblParameter>>();
            foreach (var f in s.Sweeps)
            {
                if (Varies(f.StartExpr) || Varies(f.StopExpr)) return null;
                string start = ValueOf(f.StartExpr, f.StartUnit, "Hz"), stop = ValueOf(f.StopExpr, f.StopUnit, "Hz");
                if (AblValue.Number(start) is not { } f1 || AblValue.Number(stop) is not { } f2) return null;
                var p = new List<AblParameter> { new("SweepVar", "\"freq\"", false), new("Start", start, true), new("Stop", stop, true) };
                if (f.Mode == FreqSpecMode.StepSize)
                {
                    if (f.Kind == SweepKind.Log || Varies(f.StepExpr)) return null;
                    p.Add(new AblParameter("Step", ValueOf(f.StepExpr, f.StepUnit, "Hz"), true));
                }
                else if (f.NumPoints is not { } points) return null;
                else if (f.Kind == SweepKind.Linear) p.Add(new AblParameter("Lin", points.ToString(CultureInfo.InvariantCulture), true));
                else if (f1 > 0 && f2 > f1) p.Add(new AblParameter("Dec", Number((points - 1) / Math.Log10(f2 / f1)), true));
                else return null;
                all.Add(p);
            }
            return all;
        }

        static string Fresh(string stem, ref int next, IReadOnlySet<string> taken)
        {
            string n;
            do n = $"{stem}{next++}"; while (taken.Contains(n));
            return n;
        }
    }

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    [GeneratedRegex(@"\blog\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex Log();

    /// <summary>Every wire with the net of the pins, grounds and labels its connected piece touches.</summary>
    private static List<AblWire> Wires(SchematicEditModel model, Dictionary<(string, int), string> netOf, Func<string, string> net)
    {
        var wires = model.Wires.Where(w => w.Points.Count >= 2).ToList();
        bool On(EditableWire w, double x, double y)
        {
            for (int i = 0; i + 1 < w.Points.Count; i++)
                if (SchematicGeometry.PointOnSegment(x, y, w.Points[i].X, w.Points[i].Y, w.Points[i + 1].X, w.Points[i + 1].Y, 1.0)) return true;
            return false;
        }
        int[] group = [.. Enumerable.Range(0, wires.Count)];
        int Find(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        for (int i = 0; i < wires.Count; i++)
            for (int k = 0; k < wires.Count; k++)
                if (i != k && wires[i].Points.Any(p => On(wires[k], p.X, p.Y))) group[Find(i)] = Find(k);

        var points = new List<(double X, double Y, string Net)>();
        foreach (var c in model.Components)
        {
            if (c.Symbol == SymbolKind.Ground) { points.Add((c.X, c.Y, "0")); continue; }
            var pins = AblParts.PinsOf(c, model.SchematicDirectory);
            for (int k = 0; k < pins.Count; k++)
                if (netOf.TryGetValue((c.InstanceName, k), out var n))
                {
                    var (x, y) = SchematicGeometry.LocalToWorld(pins[k].X, pins[k].Y, c.X, c.Y, c.Rotation, c.MirrorX);
                    points.Add((x, y, n));
                }
        }
        foreach (var l in model.NetLabels) points.Add((l.X, l.Y, l.Name));

        var result = new List<AblWire>();
        var found = new Dictionary<int, string>();
        for (int i = 0; i < wires.Count; i++)
        {
            int g = Find(i);
            if (!found.TryGetValue(g, out var name))
                found[g] = name = net(points.Where(p => Enumerable.Range(0, wires.Count).Any(k => Find(k) == g && On(wires[k], p.X, p.Y)))
                                            .Select(p => p.Net).FirstOrDefault() ?? $"wire {g}");
            result.Add(new AblWire(name, [.. wires[i].Points.Select(p => AblGeometry.ToFile(p.X, p.Y))]));
        }
        return result;
    }

    // ── the file ────────────────────────────────────────────────────────────────────────────────

    private static string Number(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>40 nH rather than 4E-08, wherever the two are the same number exactly.</summary>
    private static string Scaled(double v, string unit)
    {
        if (unit.Length > 0 && v != 0)
            foreach (var (prefix, scale) in new[] { ("G", 1e9), ("M", 1e6), ("k", 1e3), ("", 1.0), ("m", 1e-3), ("u", 1e-6), ("n", 1e-9), ("p", 1e-12), ("f", 1e-15) })
            {
                double shown = Math.Round(v / scale, 9);
                if (Math.Abs(shown) >= 1 && Math.Abs(shown) < 1000 && shown * scale == v) return $"{Number(shown)} {prefix}{unit}";
            }
        return Number(v);
    }

    private static string Fixed(double v) => (Math.Abs(v) < 5e-6 ? 0 : v).ToString("0.00000", CultureInfo.InvariantCulture);

    private static string Flag(bool v) => v ? "true" : "false";

    private static string Text(AblLibrary library)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        using (var xml = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, IndentChars = "    ", NewLineChars = "\n", OmitXmlDeclaration = true }))
        {
            void Open(string name, params (string Name, string Value)[] attributes)
            {
                xml.WriteStartElement(AblFixedStrings.Prefix, name, AblFixedStrings.NamespaceUri);
                foreach (var (a, v) in attributes) xml.WriteAttributeString(a, v);
            }
            void Leaf(string name, params (string Name, string Value)[] attributes) { Open(name, attributes); xml.WriteEndElement(); }

            Open(AblFixedStrings.RootElement, ("version", library.Version), ("sourceName", AblParts.Library));
            Open("Library", ("name", library.Name));
            Open("Technology");
            Open("TechUnits");
            foreach (string u in new[] { "SchematicUnits", "SymbolUnits" })
                Leaf(u, ("unitsEnabled", "false"), ("oaUserUnits", "inch"), ("userUnits", "in"), ("DBUperUU", "160"));
            xml.WriteEndElement();
            xml.WriteEndElement();
            Open("Cells");
            foreach (var cell in library.Cells)
            {
                Open("Cell", ("name", cell.Name));
                Open("Views");
                Open("SchematicView", ("type", "schematic"), ("name", cell.Schematic!.Name));
                Open("Shapes");
                foreach (var w in cell.Schematic.Wires)
                {
                    Open("Wire", ("layerNum", AblFixedStrings.WireLayer), ("oaType", "Line"), ("purposeNum", AblFixedStrings.WirePurpose),
                         ("hasPin", "false"), ("adsShapeType", "Wire"), ("adsShapeThickness", "Thin"));
                    Leaf("Net", ("name", w.Net));
                    Open("GenPolyline", ("width", "0.00000"));
                    Open("CenterLine", ("hasArcs", "false"));
                    Open("Points");
                    xml.WriteString(string.Join(" ", w.Points.Select(p => $"{Fixed(p.X)},{Fixed(p.Y)}")));
                    for (int i = 0; i < 4; i++) xml.WriteEndElement();
                }
                xml.WriteEndElement();
                Open("Instances");
                foreach (var i in cell.Schematic.Instances)
                {
                    Open("Instance", ("libraryName", i.Library), ("cellName", i.Cell), ("viewName", i.View), ("instanceName", i.Name),
                         ("deactivated", Flag(i.Deactivated)), ("deactivatedShort", Flag(i.DeactivatedShort)), ("isGround", Flag(i.IsGround)),
                         ("specialFlagCode", "0"), ("isVAR", Flag(i.IsVariables)));
                    Open("Parameters");
                    foreach (var p in i.Parameters) Leaf("Parameter", ("name", p.Name), ("value", p.Value), ("visible", Flag(p.Visible)));
                    xml.WriteEndElement();
                    Leaf("PlacementTransform", ("x", Fixed(i.X)), ("y", Fixed(i.Y)), ("angle", Fixed(i.Angle)), ("xScale", Fixed(i.XScale)),
                         ("yScale", Fixed(i.YScale)), ("mirrorX", Flag(i.MirrorX)), ("mirrorY", Flag(i.MirrorY)));
                    Open("InstPins");
                    foreach (var p in i.Pins)
                    {
                        Open("InstPin", ("instTermName", p.TermName), ("instTermNumber", p.Number.ToString(CultureInfo.InvariantCulture)),
                             ("pinName", p.PinName), ("isNetForced", "false"));
                        Leaf("Net", ("name", p.Net));
                        xml.WriteEndElement();
                    }
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }
                for (int i = 0; i < 4; i++) xml.WriteEndElement();
            }
            for (int i = 0; i < 3; i++) xml.WriteEndElement();
        }
        return sb.Append('\n').ToString();
    }
}

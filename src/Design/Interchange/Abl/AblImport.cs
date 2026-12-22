// Import ABL: the one function File > Import, `convert`, `import schematic` and the agent tools call (D7).
//
// Everything is built and checked in a folder of its own inside the target, laid out as the result is, so every relative
// cell reference is already the final one. Only a complete import is moved into place.

using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Schematic.Import;
using CircuitRF.Design.Symbol;

namespace CircuitRF.Design.Interchange.Abl;

public sealed record AblImportOptions
{
    /// <summary>The cells to import, by name in the file; null is every cell that has a schematic. The cells a chosen one
    /// places come with it.</summary>
    public IReadOnlyCollection<string>? Cells { get; init; }

    /// <summary>What a part becomes, by the part's cell name or <c>library/cell</c>: the name of one of circuitRF's components,
    /// or <see cref="AblImport.SymbolOnly"/>. A part not named here becomes what the import suggests for it.</summary>
    public IReadOnlyDictionary<string, string>? Map { get; init; }

    /// <summary>The import's date, for the provenance block; null is now.</summary>
    public DateTime? Now { get; init; }
}

/// <summary>One of the parts the imported cells place, and what it becomes.</summary>
/// <param name="Suggested">What it becomes when nothing is chosen for it.</param>
/// <param name="Choices">The components with as many pins, by name, and <see cref="AblImport.SymbolOnly"/>.</param>
/// <param name="Lost">What of it is not carried, as it is being imported.</param>
public sealed record AblPartType(string Library, string Cell, IReadOnlyList<string> Instances, string Becomes, string Suggested,
                                 IReadOnlyList<string> Choices, IReadOnlyList<string> Lost);

/// <param name="Cells">The cell folders written, in the file's order.</param>
/// <param name="SymbolCells">The folders holding parts with no circuitRF counterpart, new ones only.</param>
/// <param name="Matched">Whether every schematic has the nets the file names.</param>
/// <param name="Refusal">Why nothing was written, or null.</param>
public sealed record AblImportResult(
    IReadOnlyList<string> Cells, IReadOnlyList<string> SymbolCells, IReadOnlyList<AblPartOutcome> Parts, bool Matched,
    IReadOnlyList<string> Messages, string? Refusal)
{
    /// <summary>Every part that is not a cell of the file, once each.</summary>
    public IReadOnlyList<AblPartType> Types { get; init; } = [];

    /// <summary>The technology written for the file's substrates, or null.</summary>
    public string? Technology { get; init; }


    public bool Ok => Refusal is null;
}

public static class AblImport
{
    /// <summary>The choice that makes a part a symbol with no model.</summary>
    public const string SymbolOnly = "symbol";

    /// <param name="OwnPorts">Its ports are Pins in its schematic, rather than only known from where it is placed.</param>
    private sealed record Planned(AblCell Cell, string Name, IReadOnlyList<AblPin> Ports, bool OwnPorts, CircuitRF.Design.Symbol.Symbol? Symbol);

    private sealed record Part(string Name, CircuitRF.Design.Symbol.Symbol Symbol, CcellLibraryPart Source, bool Exists);

    /// <summary>Writes the chosen cells under <paramref name="parentDir"/>, or refuses and writes nothing.</summary>
    public static AblImportResult Import(AblLibrary library, string sourcePath, string parentDir, AblImportOptions? options = null) =>
        Run(library, sourcePath, parentDir, options, write: true);

    /// <summary>What <see cref="Import"/> would do with the same arguments: the same build and check in a scratch folder, and
    /// nothing under <paramref name="parentDir"/>.</summary>
    public static AblImportResult Preview(AblLibrary library, string sourcePath, string parentDir, AblImportOptions? options = null) =>
        Run(library, sourcePath, parentDir, options, write: false);

    private static AblImportResult Run(AblLibrary library, string sourcePath, string parentDir, AblImportOptions? options, bool write)
    {
        ArgumentNullException.ThrowIfNull(library);
        options ??= new AblImportOptions();
        string file = Path.GetFileName(sourcePath), parent = Path.GetFullPath(parentDir);
        var messages = new List<string>();
        AblImportResult Refused(string why) => new([], [], [], false, messages, why);

        // ── what is imported ──────────────────────────────────────────────────────────────────
        var byName = library.Cells.ToDictionary(c => c.Name, StringComparer.Ordinal);
        if (options.Cells?.FirstOrDefault(c => !byName.ContainsKey(c)) is { } missing)
            return Refused($"{file} has no cell named '{missing}'. It holds: {string.Join(", ", library.Cells.Select(c => c.Name))}.");
        bool InFile(AblInstance i) => i.Library == library.Name && byName.TryGetValue(i.Cell, out var c) && c.Schematic is not null;
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(options.Cells ?? library.Cells.Select(c => c.Name));
        while (queue.TryDequeue(out string? n))
            if (chosen.Add(n))
                foreach (var i in byName[n].Schematic?.Instances ?? [])
                    if (InFile(i)) queue.Enqueue(i.Cell);
                    else if (ChannelOf(i) is { } placed && byName.ContainsKey(placed)) queue.Enqueue(placed);
        var cells = library.Cells.Where(c => chosen.Contains(c.Name) && c.Schematic is not null).ToList();
        foreach (var c in library.Cells.Where(c => chosen.Contains(c.Name) && c.Schematic is null)) messages.Add($"{c.Name} has no schematic and was not imported.");
        messages.AddRange(library.Notes);
        if (cells.Count == 0) return Refused($"{file} holds no schematic to import.");

        // ── names and symbols, every refusal before anything is written ──────────────────────────
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var planned = new Dictionary<string, Planned>(StringComparer.Ordinal);
        foreach (var c in cells)
        {
            string name = AblSchematicBuild.Unique(SchematicImportMap.CellNameFor(c.Name), folders);
            if (SchematicImport.CellNameRefusal(parent, name) is { } refusal) return Refused(refusal);
            var ports = PinsIn(c.Schematic!);
            bool own = ports.Count > 0;
            if (!own)
                ports = [.. cells.SelectMany(o => o.Schematic!.Instances).Where(i => InFile(i) && i.Cell == c.Name)
                                 .SelectMany(i => i.Pins).DistinctBy(p => p.Number).OrderBy(p => p.Number)];
            planned[c.Name] = new Planned(c, name, ports, own, ports.Count > 0 ? Box(name, ports) : null);
        }

        // ── what each part becomes ────────────────────────────────────────────────────────────────
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var placedParts = cells.SelectMany(c => c.Schematic!.Instances).Where(i => AblSchematicBuild.IsPart(i) && !InFile(i)).ToList();
        foreach (var (part, becomes) in options.Map ?? new Dictionary<string, string>())
        {
            if (!library.Cells.SelectMany(c => c.Schematic?.Instances ?? []).Any(i => !InFile(i)
                    && (part.Equals(i.Cell, StringComparison.OrdinalIgnoreCase) || part.Equals($"{i.Library}/{i.Cell}", StringComparison.OrdinalIgnoreCase))))
                return Refused($"{file} places no part named '{part}'.");
            if (!becomes.Equals(SymbolOnly, StringComparison.OrdinalIgnoreCase) && AblParts.KindOf(becomes) is null)
                return Refused($"circuitRF has no component named '{becomes}'. `circuitrf reference components` lists them.");
            map[part] = becomes;
        }
        var decided = new Dictionary<AblInstance, AblDecision>(ReferenceEqualityComparer.Instance);
        foreach (var c in cells)
        {
            var grounded = AblSchematicBuild.GroundNets(c.Schematic!);
            foreach (var i in c.Schematic!.Instances.Where(i => AblSchematicBuild.IsPart(i) && !InFile(i)))
            {
                decided[i] = Decide(i, map.GetValueOrDefault($"{i.Library}/{i.Cell}") ?? map.GetValueOrDefault(i.Cell), p => grounded.Contains(p.Net), parent, library.IsOurs);
                if (ChannelOf(i) is { } placed && planned.TryGetValue(placed, out var channel) && decided[i].Part is { } array)
                    AblParts.Put(array, AblParts.ChannelParameter, channel.Name, "");
            }
        }

        string partsName = SchematicImportMap.CellNameFor(Path.GetFileNameWithoutExtension(sourcePath)) + "_parts";
        var parts = new Dictionary<string, Part>(StringComparer.Ordinal);
        var partNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in placedParts)
        {
            if (decided[i].Part is not null || parts.ContainsKey(KeyOf(i))) continue;
            string name = AblSchematicBuild.Unique(SchematicImportMap.CellNameFor(i.Cell), partNames);
            var source = new CcellLibraryPart
            {
                Library = i.Library, Cell = i.Cell, View = i.View, Parameters = [.. i.Parameters.Select(p => p.Name)],
                Pins = [.. i.PinsInOrder.Select(p => new CcellLibraryPin { Terminal = p.TermName, Number = p.Number, Pin = p.PinName })],
            };
            var symbol = Box(name, i.PinsInOrder);
            string dir = Path.Combine(parent, partsName, name);
            bool exists = Directory.Exists(dir);
            if (exists && !IsSame(dir, name, symbol, source))
                return Refused($"The cell {dir} already exists and is not the part '{i.Cell}' this file places. Move or rename it, or import into another folder.");
            parts[KeyOf(i)] = new Part(name, symbol, source, exists);
        }

        var technology = Substrates(cells, decided, parent, partsName, Path.GetFileNameWithoutExtension(sourcePath), messages);

        // ── built, checked, and moved into place ──────────────────────────────────────────────────
        string staging = Path.Combine(write ? parent : Path.GetTempPath(), ".abl-import-" + Guid.NewGuid().ToString("N")[..8]);
        var outcomes = new List<AblPartOutcome>();
        bool matched = true;
        try
        {
            Directory.CreateDirectory(staging);
            if (technology is { } t)
            {
                Directory.CreateDirectory(Path.Combine(staging, partsName));
                TechPersistence.SaveToFile(Path.Combine(staging, partsName, t.File), t.Technology);
            }
            foreach (var part in parts.Values)
                WriteSymbolCell(Path.Combine(staging, partsName), part.Name, part.Symbol, part.Source);
            foreach (var p in planned.Values)
                if (p.Symbol is { } symbol) WriteSymbolCell(staging, p.Name, symbol, null);

            foreach (var p in planned.Values)
            {
                string cellDir = Path.Combine(staging, p.Name);
                string schematicDir = CellFolder.SubFolderPath(cellDir, ViewType.Schematic);
                AblDrawnCell CellOf(AblInstance i)
                {
                    var (dir, symbol, terminals) = InFile(i)
                        ? (Path.Combine(staging, planned[i.Cell].Name), planned[i.Cell].Symbol!, planned[i.Cell].Ports.Select(x => x.Number))
                        : (Path.Combine(staging, partsName, parts[KeyOf(i)].Name), parts[KeyOf(i)].Symbol, parts[KeyOf(i)].Source.Pins.Select(x => x.Number));
                    return new AblDrawnCell(Path.GetRelativePath(schematicDir, dir).Replace('\\', '/'),
                                            [.. symbol.Pins.OrderBy(x => x.PortIndex).Select(x => ((float)x.LocalX, (float)x.LocalY))], [.. terminals]);
                }
                var built = AblSchematicBuild.Build(p.Cell.Schematic!, p.Name, schematicDir, p.OwnPorts ? [] : p.Ports, i => decided[i], CellOf, InFile, library.IsOurs);
                if (built.Refusal is { } why) return Refused($"{p.Name}: {why}");
                outcomes.AddRange(built.Parts);
                messages.AddRange(built.Notes.Select(n => n.StartsWith(p.Name + ":", StringComparison.Ordinal) ? n : $"{p.Name}: {n}"));
                if (built.Connectivity is { } c)
                {
                    matched &= c.Matched;
                    messages.Add(c.Matched ? $"{p.Name}: connectivity matched {c.Against}." : $"{p.Name}: connectivity differs from {c.Against}.");
                    messages.AddRange(c.Differences.Select(d => $"{p.Name}: {d}."));
                }
                built.Model!.SchematicImportSource = new SchematicImportProvenance
                {
                    Format = "ABL", Source = file,
                    ImportedUtc = (options.Now ?? DateTime.UtcNow).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                };
                if (technology is { } tech && built.Model.Components.Any(c => TechnologyBound.Is(c.Symbol)))
                    built.Model.TechRef = SchematicTechnology.StoredRef(Path.Combine(staging, partsName, tech.File), schematicDir);
                FromTechnology(built.Model, p.Cell.Schematic!, p.Name, messages);
                if (p.Symbol is null) CellCreate.Create(staging, p.Name, CellViews.Schematic, built.Model);
                else CellCreate.WriteSchematicView(cellDir, p.Name, p.Name, built.Model);
                Declare(cellDir, p.Cell.Schematic!);
            }
            if (technology is { } made2 && write)
            {
                Directory.CreateDirectory(Path.Combine(parent, partsName));
                File.Move(Path.Combine(staging, partsName, made2.File), Path.Combine(parent, partsName, made2.File));
            }

            foreach (var part in parts.Values.Where(x => write && !x.Exists))
            {
                Directory.CreateDirectory(Path.Combine(parent, partsName));
                Directory.Move(Path.Combine(staging, partsName, part.Name), Path.Combine(parent, partsName, part.Name));
            }
            foreach (var p in planned.Values.Where(_ => write)) Directory.Move(Path.Combine(staging, p.Name), Path.Combine(parent, p.Name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Refused($"The import could not be written: {e.Message}");
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { messages.Add($"{staging} could not be removed: {e.Message}"); }
        }

        var written = planned.Values.Select(p => Path.Combine(parent, p.Name)).ToList();
        var made = parts.Values.Where(x => !x.Exists).Select(x => Path.Combine(parent, partsName, x.Name)).ToList();
        foreach (string dir in written.Concat(made)) CellSymbolResolver.Invalidate(dir);

        messages.InsertRange(0, Summary(file, library.Version, written.Count, outcomes, write));
        return new AblImportResult(written, made, outcomes, matched, messages, null)
        {
            Types = Types(outcomes, placedParts, map), Technology = technology is null ? null : Path.Combine(parent, partsName, technology.Value.File),
        };
    }

    /// <summary>What one part becomes: what was asked for it, else its row, else what its name or its parameters suggest.</summary>
    private static AblDecision Decide(AblInstance part, string? asked, Func<AblPin, bool> onGround, string folder, bool ours)
    {
        if (AblSchematicBuild.IsOwn(part) && asked is null) return AblParts.Own(part, folder);
        if (asked is not null)
        {
            if (asked.Equals(SymbolOnly, StringComparison.OrdinalIgnoreCase)) return AblDecision.Symbol("as chosen");
            var kind = AblParts.KindOf(asked)!.Value;
            return AblPartMap.RowFor(part, onGround, out _, kind) is { } chosen ? AblPartMap.Decide(chosen, part) : AblParts.As(kind, part, "as chosen");
        }
        if (AblPartMap.RowFor(part, onGround, out string why) is { } row) return AblPartMap.Decide(row, part, ours);
        return AblParts.Recommend(part) is { } suggested ? AblParts.As(suggested, part, why) : AblDecision.Symbol(why);
    }

    private static List<AblPartType> Types(IReadOnlyList<AblPartOutcome> outcomes, IReadOnlyList<AblInstance> placed, IReadOnlyDictionary<string, string> map)
    {
        var types = new List<AblPartType>();
        foreach (var g in outcomes.Where(o => o.Becomes != AblBecomes.Cell && o.SourceLibrary != AblParts.Library).GroupBy(o => (o.SourceLibrary, o.SourceCell)))
        {
            string Now(AblPartOutcome o) => o.Becomes == AblBecomes.Native ? o.Detail : SymbolOnly;
            var some = placed.First(i => i.Library == g.Key.SourceLibrary && i.Cell == g.Key.SourceCell);
            string becomes = string.Join(" or ", g.Select(Now).Distinct());
            // What it would be with nothing chosen: what it is, unless something was.
            string suggested = !map.ContainsKey(g.Key.SourceCell) && !map.ContainsKey($"{g.Key.SourceLibrary}/{g.Key.SourceCell}") ? becomes
                : AblPartMap.RowFor(some, _ => true, out _) is { } row ? AblParts.NameOf(row.Kind)
                : AblParts.Recommend(some) is { } kind ? AblParts.NameOf(kind) : SymbolOnly;
            types.Add(new AblPartType(g.Key.SourceLibrary, g.Key.SourceCell, [.. g.Select(o => o.Instance)], becomes, suggested,
                [.. new[] { suggested, SymbolOnly }.Concat(AblParts.Choices(some.Pins.Count).Select(AblParts.NameOf)).Distinct()], [.. g.SelectMany(o => o.Lost).Distinct()]));
        }
        return types;
    }

    // ── what the microstrip parts are on ────────────────────────────────────────────────────────

    /// <summary>The technology that says what the file's substrate blocks say, or null when no part needs one: none is on a
    /// substrate the file states, or the workspace's own technology already gives every part the same.</summary>
    private static (string File, Technology Technology)? Substrates(IReadOnlyList<AblCell> cells, Dictionary<AblInstance, AblDecision> decided, string parent,
                                                                    string partsName, string stem, List<string> messages)
    {
        var blocks = cells.SelectMany(c => c.Schematic!.Instances.Where(i => i.Cell == AblPartMap.SubstrateCell && AblPartMap.IsStandardLibrary(i.Library) && !i.Deactivated)
                                                                 .Select(i => (Block: i, View: c.Schematic!))).ToList();
        var read = new Dictionary<string, AblSubstrate?>(StringComparer.Ordinal);
        var used = new List<(string Name, AblSubstrate Substrate, EditableComponent Part)>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (part, decision) in decided)
        {
            if (decision.Part is not { } component) continue;
            if (AblSchematicBuild.IsOwn(part))
            {
                if (MicrostripSubstrateInjection.IsMicrostripKind(component.Symbol)
                    && AblSubstrate.From(n => AblValue.Number(part.Parameters.FirstOrDefault(p => p.Name == AblParts.SubstratePrefix + n)?.Value ?? "")) is { } carried)
                    used.Add((used.FirstOrDefault(u => u.Substrate.Same(carried)).Name ?? $"Substrate {used.Select(u => u.Name).Distinct().Count() + 1}", carried, component));
                continue;
            }
            if (decision.Substrate is not { } name) continue;
            if (!read.TryGetValue(name, out var substrate))
                read[name] = substrate = blocks.FirstOrDefault(b => b.Block.Name == name) is { Block: not null } b ? AblSubstrate.Read(b.Block, b.View, messages) : null;
            if (substrate is null) missing.Add(name);
            else used.Add((name, substrate, component));
        }
        if (missing.Count > 0)
            messages.Add($"The substrate {string.Join(", ", missing.Select(n => n.Length == 0 ? "of a part that names none" : n))} is not one this file states, so the parts on it take the workspace's technology.");

        // Already so: a design that came from this workspace keeps its own technology.
        var current = MicrostripSubstrateInjection.ResolveWorkspaceTechnology(parent);
        static string? Chosen(EditableComponent c, string parameter) => c.Parameters.FirstOrDefault(p => p.Name == parameter)?.Expression is { Length: > 0 } n ? n : null;
        if (used.All(u =>
        {
            if (u.Part.Symbol == SymbolKind.ViaGnd) return current is not null;
            var here = MicrostripSubstrateInjection.BuildOverrides(current, out _, Chosen(u.Part, "SignalLayer"), Chosen(u.Part, "GroundReference"));
            return AblSubstrate.From(n => here.FirstOrDefault(o => o.Name == n) is { } o ? double.Parse(o.Expression, CultureInfo.InvariantCulture) : null)?.Same(u.Substrate) == true;
        })) return null;

        var distinct = used.DistinctBy(u => u.Name).Select(u => (u.Name, u.Substrate)).ToList();
        foreach (var (name, _, part) in used)
        {
            bool via = part.Symbol == SymbolKind.ViaGnd;
            var (signal, ground) = distinct.Count > 1 ? AblSubstrate.Conductors(name) : ("", "");
            AblParts.Put(part, via ? ViaSubstrateInjection.FromLayerParam : "SignalLayer", signal, "");
            AblParts.Put(part, via ? ViaSubstrateInjection.GroundLayerParam : "GroundReference", ground, "");
        }
        string techName = SchematicImportMap.CellNameFor(stem), file = techName + ".ctech";
        for (int k = 2; File.Exists(Path.Combine(parent, partsName, file)); k++) file = $"{techName}_{k}.ctech";
        messages.Add($"{string.Join(", ", distinct.Select(d => d.Name))}: written as the technology {partsName}/{file}, which the schematics with microstrip parts use.");
        return (file, AblSubstrate.Technology(techName, distinct));
    }

    /// <summary>Gives the parts that take their films and vias from a technology the values the file carries for them, and says
    /// which the technology here gives differently.</summary>
    private static void FromTechnology(SchematicEditModel model, AblSchematicView view, string cell, List<string> messages)
    {
        var carried = new List<(List<AblParameter> Values, EditableComponent Part)>();
        foreach (var i in view.Instances.Where(AblSchematicBuild.IsOwn))
            if (i.Parameters.Where(p => p.Name.StartsWith(AblParts.SubstratePrefix, StringComparison.Ordinal)).ToList() is { Count: > 0 } values
                && model.Components.FirstOrDefault(c => c.InstanceName == SchematicImportMap.Identifier(i.Name)) is { } part
                && !MicrostripSubstrateInjection.IsMicrostripKind(part.Symbol)) carried.Add((values, part));
        if (carried.Count == 0) return;

        static string NameOf(AblParameter value) => value.Name[AblParts.SubstratePrefix.Length..];
        Dictionary<string, Instance> Now() =>
            NetExtractor.Extract(model, cell, new ImportConnectivity.BlackBoxCells(model)).TestBench.Instances.DistinctBy(i => i.InstanceName).ToDictionary(i => i.InstanceName, StringComparer.Ordinal);
        static bool Agrees(Dictionary<string, Instance> now, EditableComponent part, AblParameter value)
        {
            if (now.GetValueOrDefault(part.InstanceName)?.Overrides.LastOrDefault(o => o.Name == NameOf(value)) is not { } o) return false;
            string here = AblValue.Format(o.Expression, o.Unit ?? "");
            return here == value.Value || AblValue.Number(here) is { } a && AblValue.Number(value.Value) is { } b && Math.Abs(a - b) <= 1e-6 * Math.Max(Math.Abs(a), Math.Abs(b));
        }

        var before = Now();
        foreach (var (values, part) in carried)
            foreach (var v in values.Where(v => !Agrees(before, part, v) && part.Parameters.All(p => p.Name != NameOf(v) || p.Expression.Length == 0)))
            {
                var (expression, unit) = AblParts.Verbatim(v.Value);
                AblParts.Put(part, NameOf(v), expression, unit);
            }
        var after = Now();
        var differ = carried.Where(x => x.Values.Any(v => !Agrees(after, x.Part, v))).Select(x => x.Part.InstanceName).ToList();
        if (differ.Count > 0)
            messages.Add($"{cell}: {string.Join(", ", differ)} take their layers from the technology, and the file's values differ from what it gives here. Set the schematic's technology before running.");
    }

    /// <summary>The cell a Phased Array places once per element.</summary>
    private static string? ChannelOf(AblInstance i) =>
        AblSchematicBuild.IsOwn(i) && i.Cell == AblParts.NameOf(SymbolKind.PhasedArray)
        && i.Parameters.FirstOrDefault(p => p.Name == AblParts.ChannelParameter)?.Value.Trim('"', ' ') is { Length: > 0 } name ? name : null;

    // ── a cell circuitRF wrote ──────────────────────────────────────────────────────────────────

    /// <summary>The ports a schematic's own Pins are.</summary>
    private static List<AblPin> PinsIn(AblSchematicView view) =>
        [.. view.Instances.Where(i => AblSchematicBuild.IsOwn(i) && i.Cell == nameof(SymbolKind.Pin) && i.Pins.Count == 1)
                .Select((i, k) => new AblPin(i.Parameters.FirstOrDefault(p => p.Name == "Name")?.Value is { Length: > 0 } n ? n : $"P{k + 1}",
                                             (int)(AblValue.Number(i.Parameters.FirstOrDefault(p => p.Name == "Num")?.Value ?? "") ?? k + 1), "", i.Pins[0].Net))
                .DistinctBy(p => p.Number).OrderBy(p => p.Number).Select((p, k) => p with { Number = k + 1 })];

    /// <summary>Gives a cell the parameters its file says it has.</summary>
    private static void Declare(string cellDir, AblSchematicView view)
    {
        if (view.Instances.FirstOrDefault(i => AblSchematicBuild.IsOwn(i) && i.Cell == AblParts.ParametersCell) is not { } block) return;
        string path = Path.Combine(cellDir, CellFolder.CcellFileName);
        var ccell = CellPersistence.LoadFromFile(path);
        ccell.Parameters = [.. block.Parameters.Select(p =>
        {
            var (expression, unit) = AblParts.Verbatim(p.Value);
            return new CcellParameter { Name = p.Name, DefaultExpression = expression, Unit = unit, ShowOnSchematic = p.Visible };
        })];
        CellPersistence.SaveToFile(path, ccell);
    }

    /// <summary>The <c>.csch</c> of a cell this import wrote.</summary>
    public static string SchematicOf(string cellDir) =>
        Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Schematic), Path.GetFileName(cellDir) + ".csch");

    private static IEnumerable<string> Summary(string file, string version, int cells, IReadOnlyList<AblPartOutcome> parts, bool written)
    {
        yield return $"{(written ? "Imported" : "To import:")} {cells} cell(s) from {file}{(version.Length > 0 ? $" (ABL {version})" : "")}: {parts.Count} part(s), "
                   + $"{parts.Count(p => p.Becomes == AblBecomes.Native)} native, {parts.Count(p => p.Becomes == AblBecomes.Cell)} cell(s) of the file, "
                   + $"{parts.Count(p => p.Becomes == AblBecomes.SymbolCell)} as symbol cells.";
        static string Names(IEnumerable<AblPartOutcome> of) => string.Join(", ", of.Select(p => p.Instance));
        foreach (var g in parts.Where(p => p.Lost.Count > 0).GroupBy(p => (p.SourceCell, p.Detail, Lost: string.Join("; ", p.Lost))).OrderBy(g => g.Key.SourceCell, StringComparer.Ordinal))
            yield return $"{g.Key.SourceCell} ({Names(g)}) became {g.Key.Detail}. Differences: {g.Key.Lost}.";
        var symbols = parts.Where(p => p.Becomes == AblBecomes.SymbolCell).ToList();
        if (symbols.Count == 0) yield break;
        yield return "A symbol cell has no model: a run refuses it until it is given one. Its pins are drawn on a box, because the file does not say where they are.";
        foreach (var g in symbols.GroupBy(p => (p.SourceCell, p.Detail)).OrderBy(g => g.Key.SourceCell, StringComparer.Ordinal))
            yield return $"{g.Key.SourceCell} ({Names(g)}): {g.Key.Detail}.";
    }

    /// <summary>One symbol cell per library part and set of terminals.</summary>
    private static string KeyOf(AblInstance i) =>
        string.Join("\u001f", [i.Library, i.Cell, .. i.PinsInOrder.Select(p => $"{p.Number}:{p.TermName}")]);

    private static CircuitRF.Design.Symbol.Symbol Box(string name, IReadOnlyList<AblPin> pins)
    {
        var symbol = AutoSymbolGenerator.Generate(name, pins.Count);
        foreach (var pin in symbol.Pins) pin.Name = pins[pin.PortIndex].TermName;
        return symbol;
    }

    private static bool IsSame(string dir, string name, CircuitRF.Design.Symbol.Symbol symbol, CcellLibraryPart source)
    {
        string csym = Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Symbol), name + ".csym");
        return File.Exists(csym) && File.ReadAllText(csym) == SymbolPersistence.Serialize(symbol)
            && CellFolder.ReadCcell(dir)?.LibraryPart is { } there && there.Library == source.Library && there.Cell == source.Cell;
    }

    private static void WriteSymbolCell(string parent, string name, CircuitRF.Design.Symbol.Symbol symbol, CcellLibraryPart? source)
    {
        Directory.CreateDirectory(parent);
        string dir = CellFolder.CreateCellFolder(parent, name);
        SymbolPersistence.SaveToFile(Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Symbol), name + ".csym"), symbol);
        string path = Path.Combine(dir, CellFolder.CcellFileName);
        var ccell = CellPersistence.LoadFromFile(path);
        ccell.PrimarySymbol = name + ".csym";
        ccell.NumPorts = symbol.PortCount;
        ccell.LibraryPart = source;
        CellPersistence.SaveToFile(path, ccell);
        CellSymbolResolver.Invalidate(dir);
    }
}

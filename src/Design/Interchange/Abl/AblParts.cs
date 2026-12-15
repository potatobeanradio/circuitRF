using System.Globalization;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CoreUnits = CircuitRF.Core.Expressions.Units;

namespace CircuitRF.Design.Interchange.Abl;

/// <summary>
/// circuitRF's own components as the parts of an ABL file: what each is called there, making one from an instance of that
/// name, and choosing one for a part the table (<see cref="AblPartMap"/>) does not know.
/// </summary>
internal static class AblParts
{
    /// <summary>The library circuitRF's components are cells of in a file it writes.</summary>
    public const string Library = "circuitRF";

    /// <summary>What a substrate value a part took from its technology is named after in the file.</summary>
    public const string SubstratePrefix = "Substrate_";

    /// <summary>The Phased Array's parameter that names the cell it places once per element.</summary>
    public const string ChannelParameter = "Channel";

    /// <summary>The block holding a cell's parameters and their defaults, and the one holding an analysis.</summary>
    public const string ParametersCell = "CellParameters", AnalysisCell = "Analysis";

    /// <summary>Kinds that are not a part somebody could choose: markers, blocks of text, and what is drawn from a file.</summary>
    private static readonly HashSet<SymbolKind> NotChoosable =
        [SymbolKind.Generic, SymbolKind.Var, SymbolKind.Meas, SymbolKind.Pin, SymbolKind.Ground, SymbolKind.SpiceModel, SymbolKind.WBond, SymbolKind.VerilogA,
         SymbolKind.EmFieldData, SymbolKind.Deembed];

    // ── names ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>The engine's own name where it means one kind, else the kind's: several tiles share one engine component.</summary>
    public static string NameOf(SymbolKind kind) => kind == SymbolKind.Term ? "Term"
        : ComponentTypeRegistry.EngineReference(kind) is { Length: > 0 } engine
          && Enum.GetValues<SymbolKind>().Count(k => ComponentTypeRegistry.EngineReference(k).Equals(engine, StringComparison.OrdinalIgnoreCase)) == 1 ? engine : kind.ToString();

    private static readonly Lazy<Dictionary<string, SymbolKind>> Kinds = new(() =>
    {
        var all = Enum.GetValues<SymbolKind>();
        var d = new Dictionary<string, SymbolKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in all) d.TryAdd(NameOf(k), k);
        foreach (var k in all) { d.TryAdd(k.ToString(), k); d.TryAdd(ComponentTypeRegistry.DisplayName(k), k); }
        return d;
    });

    public static SymbolKind? KindOf(string name) =>
        Kinds.Value.TryGetValue(name.Trim(), out var k) ? k : ComponentTypeRegistry.TryParseCode(name, out k, out _) ? k : null;

    // ── a component ─────────────────────────────────────────────────────────────────────────────

    /// <summary>A component as the palette places it.</summary>
    public static EditableComponent New(SymbolKind kind)
    {
        var info = ComponentTypeRegistry.Get(kind);
        var c = new EditableComponent { Symbol = kind, ShowTypeLabel = info.DefaultShowTypeLabel, ShowInstanceName = info.DefaultShowInstanceName };
        foreach (var d in ComponentTypeRegistry.DefaultParameters(kind, 0))
            c.Parameters.Add(new EditableParameter { Name = d.Name, Expression = d.Expression, Unit = d.Unit, ShowOnSchematic = d.ShowOnSchematic, Dimension = d.Dimension });
        return c;
    }

    /// <summary>Sets a parameter, adding it when the palette's part has none of that name. A bare angle is degrees in a file
    /// and radians here, so it is given its unit.</summary>
    public static void Put(EditableComponent c, string name, string expression, string unit)
    {
        var p = c.Parameters.FirstOrDefault(x => x.Name == name);
        if (p is null) c.Parameters.Add(p = new EditableParameter { Name = name, ShowOnSchematic = false });
        if (unit.Length == 0 && p.Dimension == UnitDimension.Angle) unit = "deg";
        (p.Expression, p.Unit) = (expression, unit);
    }

    /// <summary>Every drawn pin by its instance and its place among that instance's pins, which is how <see cref="PinsOf"/>
    /// counts: a pin's own number starts at 0 or at 1, as its symbol was made.</summary>
    internal static IEnumerable<(string Instance, int Order, NetExtractor.PinNet Pin)> Ordered(IReadOnlyList<NetExtractor.PinNet> pins) =>
        pins.GroupBy(p => p.Instance).SelectMany(g => g.OrderBy(p => p.PortIndex).Select((p, k) => (g.Key, k, p)));

    /// <summary>The drawn pins, by port: the symbol the schematic draws, whatever decides its shape.</summary>
    public static IReadOnlyList<(float X, float Y)> PinsOf(EditableComponent c, string? schematicDirectory = null)
    {
        var defs = new SchematicEditModel { SchematicDirectory = schematicDirectory }.PortDefsOf(c, null);
        return defs.Count > 0 ? [.. defs.OrderBy(d => d.PortIndex).Select(d => (d.LocalX, d.LocalY))]
            : [.. SymbolPortDefs.For(c).Select(p => (p.LocalX, p.LocalY))];
    }

    /// <summary>A part circuitRF wrote: the same component again, its parameters as they are written.</summary>
    public static AblDecision Own(AblInstance part, string? schematicDirectory)
    {
        if (KindOf(part.Cell) is not { } kind) return AblDecision.Symbol("no circuitRF component of that name");
        var info = ComponentTypeRegistry.Get(kind);
        var c = new EditableComponent { Symbol = kind, ShowTypeLabel = info.DefaultShowTypeLabel, ShowInstanceName = info.DefaultShowInstanceName };
        var template = ComponentTypeRegistry.DefaultParameters(kind, 0);
        foreach (var p in part.Parameters.Where(p => !p.Name.StartsWith(SubstratePrefix, StringComparison.Ordinal)))
        {
            var t = template.FirstOrDefault(d => d.Name == p.Name);
            var (expression, unit) = p.Value.Length == 0 ? ("", t.Unit ?? "") : Verbatim(p.Value);
            c.Parameters.Add(new EditableParameter { Name = p.Name, Expression = expression, Unit = unit, ShowOnSchematic = p.Visible, Dimension = t.Name is null ? UnitDimension.None : t.Dimension });
        }
        int pins = kind is SymbolKind.Var or SymbolKind.Meas ? 0 : PinsOf(c, schematicDirectory).Count;
        // A part drawn from a file has the pins that file gives it, and the file may not be here yet.
        var terminals = part.PinsInOrder.Select(p => p.Number).Concat(Enumerable.Repeat(AblPartRow.Open, pins)).Take(pins).ToList();
        IReadOnlyList<string> lost = pins == part.Pins.Count ? []
            : [$"drawn with {pins} pins where this one has {part.Pins.Count}" + (c.Parameters.FirstOrDefault(p => p.Name == "File") is { Expression.Length: > 0 } f ? $"; put {f.Expression} in the workspace, then connect the rest" : "")];
        return new AblDecision(c, terminals, new Dictionary<string, string>(), lost, "");
    }

    /// <summary>"&lt;expression&gt; &lt;unit&gt;" as circuitRF wrote it; the unit is the last word when it is one.</summary>
    public static (string Expression, string Unit) Verbatim(string text)
    {
        int space = text.LastIndexOf(' ');
        if (space <= 0 || text.EndsWith('"') || text.Contains(';')) return (text, "");   // after ';' is a comment
        string last = text[(space + 1)..], engine = CircuitRF.Core.Expressions.UnitNormalizer.ToEngineUnit(last);
        return engine.Length > 0 && CoreUnits.IsRecognizedUnit(engine) ? (text[..space], last) : (text, "");
    }

    // ── a part nobody told us about ─────────────────────────────────────────────────────────────

    /// <summary>The kinds a part with so many pins can be, by name.</summary>
    public static IEnumerable<SymbolKind> Choices(int pins) =>
        Enum.GetValues<SymbolKind>().Where(k => !NotChoosable.Contains(k) && Sized(k, pins) is not null).OrderBy(NameOf, StringComparer.OrdinalIgnoreCase);

    /// <summary>The component with so many pins, or null: one whose count is a parameter is given it.</summary>
    private static EditableComponent? Sized(SymbolKind kind, int pins)
    {
        var c = New(kind);
        if (kind == SymbolKind.Snp && pins is < 1 or > 99) return null;
        if (kind is SymbolKind.Snp or SymbolKind.Sdd or SymbolKind.ZPort or SymbolKind.MCLineN or SymbolKind.Combiner)
        {
            var count = c.Parameters.FirstOrDefault(p => p.Name == ComponentTypeRegistry.PortCountParameter(kind));
            if (count is null) return null;
            string first = count.Expression;
            for (int n = 1; n <= pins; n++)
            {
                count.Expression = n.ToString(CultureInfo.InvariantCulture);
                if (PinsOf(c).Count == pins) return c;
            }
            count.Expression = first;
        }
        return PinsOf(c).Count == pins ? c : null;
    }

    /// <summary>
    /// The kind to suggest for a part, or null: one of the same name and pin count, or the one lumped part, line or data file
    /// whose shown parameters the part states in units of the same quantity. Two that fit equally well are none.
    /// </summary>
    public static SymbolKind? Recommend(AblInstance part)
    {
        int pins = part.Pins.Count;
        if (pins == 0) return null;
        var sized = Choices(pins).ToList();
        SymbolKind? One(IEnumerable<SymbolKind> of) => of.Distinct().Take(2).ToList() is [var only] ? only : null;

        string name = part.Cell;
        if (One(sized.Where(k => NameOf(k).Equals(name, StringComparison.OrdinalIgnoreCase) || k.ToString().Equals(name, StringComparison.OrdinalIgnoreCase))) is { } named) return named;
        if (One(sized.Where(k => ComponentTypeRegistry.Get(k).SearchTerms?.Contains(name, StringComparer.OrdinalIgnoreCase) == true)) is { } known) return known;

        var fits = new List<(SymbolKind Kind, int Shown)>();
        foreach (var k in sized.Where(k => ComponentTypeRegistry.Get(k).Category is ComponentCategory.Lumped or ComponentCategory.TransmissionLine or ComponentCategory.DataFiles))
        {
            var shown = ComponentTypeRegistry.DefaultParameters(k, 0).Where(p => p.ShowOnSchematic).ToList();
            if (shown.Count > 0 && shown.All(p => p.Dimension != UnitDimension.None && Stated(part, p.Name) is { } s && Reads(s, p.Dimension, p.Unit, strict: true) is not null)) fits.Add((k, shown.Count));
        }
        int most = fits.Select(f => f.Shown).DefaultIfEmpty(0).Max();
        return One(fits.Where(f => f.Shown == most).Select(f => f.Kind));
    }

    private static string? Stated(AblInstance part, string name) =>
        part.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.Trim().Length > 0)?.Value;

    /// <summary>The value when its unit is one of the quantity the parameter is.</summary>
    private static (string Expression, string Unit)? Reads(string text, UnitDimension dimension, string unit, bool strict = false)
    {
        if (AblValue.Parse(text) is not { } v) return dimension == UnitDimension.None && !strict ? (text.Trim('"'), "") : null;
        if (v.Unit.Length == 0) return strict && dimension == UnitDimension.Length ? null : v;
        string Base(string u) => CoreUnits.BaseUnit(CircuitRF.Core.Expressions.UnitNormalizer.ToEngineUnit(u));
        bool same = dimension == UnitDimension.None ? Base(v.Unit) == Base(unit)
            : ComponentTypeRegistry.UnitOptions(dimension).Any(o => o != "None" && Base(o) == Base(v.Unit));
        return same ? v : null;
    }

    /// <summary>A part as a kind that was chosen for it: terminals in order, and each parameter that has the same name.</summary>
    public static AblDecision As(SymbolKind kind, AblInstance part, string reason)
    {
        var numbers = part.PinsInOrder.Select(p => p.Number).ToList();
        var lost = new List<string>();
        var c = Sized(kind, numbers.Count) ?? New(kind);
        int pins = PinsOf(c).Count;
        foreach (int t in numbers.Skip(pins)) lost.Add($"terminal {t}");
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in part.Parameters.Where(p => p.Value.Trim().Length > 0))
        {
            var mine = c.Parameters.FirstOrDefault(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
            if (mine is not null && Reads(p.Value, mine.Dimension, mine.Unit) is { } v && taken.Add(mine.Name)) Put(c, mine.Name, v.Expression, v.Unit);
            else lost.Add($"{p.Name}={p.Value}");
        }
        var left = c.Parameters.Where(p => p.ShowOnSchematic && p.Expression.Length > 0 && !taken.Contains(p.Name)).Select(p => p.Name).ToList();
        if (left.Count > 0) lost.Add($"circuitRF's own default for {string.Join(", ", left)}");
        return new AblDecision(c, [.. numbers.Take(pins), .. Enumerable.Repeat(AblPartRow.Open, Math.Max(0, pins - numbers.Count))], new Dictionary<string, string>(), lost, reason) { Guessed = true };
    }
}

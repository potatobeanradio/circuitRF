using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// The bump's side of the technology seam, as <see cref="ViaSubstrateInjection"/> is a via's (docs/design/flip-chip.md §6.2): a <c>BUMP</c>
/// names a type, and at extraction the sizes and metals the type states are appended wherever its own rows are empty. The rows a user fills
/// reach the engine as typed, so a swept height sweeps.
/// </summary>
public static class BumpInjection
{
    public const string TypeParam = "Type", MaterialParam = "Material", DiameterParam = "Diameter", HeightParam = "Height";

    /// <summary>The words of a BUMP, consumed here: no numeric layer reads one.</summary>
    public static readonly IReadOnlySet<string> Words = new HashSet<string>(StringComparer.Ordinal) { TypeParam, MaterialParam, "Part", "WarnUnsynced" };

    public static bool IsBumpKind(SymbolKind kind) => kind is SymbolKind.Bump or SymbolKind.Bumps;

    /// <summary>Of a BUMPS: the mounted part it stands for, and whether a run says when the layout's bumps are no longer the ones it lists. Neither
    /// reaches the engine.</summary>
    public const string PartParam = "Part", WarnParam = "WarnUnsynced";

    /// <param name="Type">The type its rows follow, null when it names one nothing has.</param>
    public sealed record Injection(IReadOnlyList<ParameterAssignment> Overrides, string? Message, TechBump? Type);

    /// <param name="technology">The schematic's own technology.</param>
    /// <param name="placed">The technologies of the cells beside it, asked when the schematic's has no such type: a die's bumps are its own.</param>
    public static Injection Build(Technology? technology, IEnumerable<EditableParameter> parameters, Func<IEnumerable<Technology>>? placed = null)
    {
        var list = parameters as IReadOnlyList<EditableParameter> ?? parameters.ToList();
        string? Text(string name) => list.FirstOrDefault(p => p.Name == name)?.Expression.Trim().Trim('"') is { Length: > 0 } t ? t : null;

        string? named = Text(TypeParam);
        Technology? from = technology;
        TechBump? type = technology is null ? null : Named(technology);
        if (type is null)
            foreach (var t in placed?.Invoke() ?? [])
                if (Named(t) is { } found) { (type, from) = (found, t); break; }
        type ??= BumpTypes.BuiltIn.FirstOrDefault(b => string.Equals(b.Name, named ?? BumpTypes.Usual, StringComparison.OrdinalIgnoreCase));

        var overrides = new List<ParameterAssignment>();
        string? message = type is null ? $"no bump type is called '{named}': its {ComponentModelFactory.DefaultBumpDiameterMeters * 1e6:0} × {ComponentModelFactory.DefaultBumpHeightMeters * 1e6:0} µm copper stands in" : null;
        if (Text(DiameterParam) is null && type is not null) Add(DiameterParam, Bumps.Nm(type.DiameterDbu) * 1e-9);
        if (Text(HeightParam) is null && type is not null) Add(HeightParam, HeightNm(type) * 1e-9);
        if ((Text(MaterialParam) ?? type?.Material) is { } metal)
            if (SigmaOf(metal) is { } sigma) Add("Sigma", sigma);
            else message ??= $"'{metal}' has no conductivity: copper stands in";
        if (type is { CapMaterial: { } tip, CapHeightDbu: > 0 and var cap } && SigmaOf(tip) is { } capSigma)
        {
            Add("CapHeight", Bumps.Nm(cap) * 1e-9);
            Add("CapSigma", capSigma);
        }
        if (type?.MaxCurrent is { } most) Add("MaxCurrent", most);
        return new Injection(overrides, message, type);

        TechBump? Named(Technology t) => named is null ? t.Bumps.FirstOrDefault() : BumpTypes.Find(t, named);
        double? SigmaOf(string name) => (from?.FindMaterial(name) ?? technology?.FindMaterial(name) ?? MaterialLibraries.LoadGeneric().FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))?.Sigma20;
        void Add(string name, double value) => overrides.Add(new ParameterAssignment(name, value.ToString("R", CultureInfo.InvariantCulture)));
    }

    /// <summary>A type's height between two of its own lands.</summary>
    public static double HeightNm(TechBump type)
    {
        if (type.BallDiameterDbu is not { } ball) return Bumps.Nm(type.HeightDbu);
        double land = Bumps.Nm(Math.Min(type.LandDbu ?? ball, ball));
        return Bumps.BallHeight(Bumps.Nm(ball), land, land);
    }

    /// <summary>The technologies of the cells a schematic places, each once.</summary>
    public static IEnumerable<Technology> PlacedIn(SchematicEditModel model, Technology? host)
    {
        if (model.SchematicDirectory is not { } at) yield break;
        var seen = new HashSet<Technology>(ReferenceEqualityComparer.Instance);
        foreach (var c in model.Components)
            if (c.CellRef is { Length: > 0 } cell && CellLayoutResolver.Resolve(cell, at) is { State: CellLayoutState.Resolved, View: { } view, ResolvedCellDir: { } dir }
                && ChipCells.TechnologyOf(view, dir, host) is { } tech && seen.Add(tech))
                yield return tech;
    }

    /// <summary>The types a BUMP of <paramref name="model"/> can name: its technology's, those of the cells it places, then the built-in ones.</summary>
    public static IReadOnlyList<string> TypesFor(SchematicEditModel model, Technology? technology)
        => [.. (technology?.Bumps ?? []).Concat(PlacedIn(model, technology).SelectMany(t => t.Bumps)).Concat(BumpTypes.BuiltIn).Select(b => b.Name).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The metals it can be made of.</summary>
    public static IReadOnlyList<string> MetalsFor(Technology? technology)
        => [.. (technology?.Materials ?? []).Concat(MaterialLibraries.LoadGeneric()).Where(m => m.Sigma20 > 0).Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The model a BUMP's rows give, or null when a row is an expression no number can be read from here.</summary>
    public static BumpGeometry? Evaluate(Technology? technology, IReadOnlyList<EditableParameter> parameters, Func<IEnumerable<Technology>>? placed, out string? message)
    {
        var made = Build(technology, parameters, placed);
        message = made.Message;
        var values = new Dictionary<string, Core.Expressions.Value>(StringComparer.Ordinal);
        foreach (var o in made.Overrides) values[o.Name] = new(double.Parse(o.Expression, CultureInfo.InvariantCulture));
        var evaluator = new Core.Expressions.Evaluator();
        var scope = new Core.Expressions.Scope("global");
        try
        {
            foreach (var p in parameters.Where(p => !Words.Contains(p.Name) && p.Expression.Trim().Length > 0))
                values[p.Name] = evaluator.Eval(p.Expression, scope, Core.Expressions.UnitNormalizer.ToEngineUnit(p.Unit) is { Length: > 0 } unit ? unit : null);
            return (ComponentModelFactory.TryCreate(BumpModel.TypeName, values) as BumpModel)?.Geometry;
        }
        catch { return null; }   // the run evaluates it in its own scope
    }
}

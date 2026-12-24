using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Design.Layout;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// A COAX that names what it is made of. <c>Dielectric</c> stands for Er and TanD, <c>Conductor</c> for Sigma. A name is looked up in the
/// <c>.cmat</c> that <c>MaterialLibrary</c> names, else among the technology's materials, and one found in neither is refused: it never
/// falls back to the model's own numbers. A cable states a material or the numbers, not both.
/// </summary>
/// <remarks>One resolver for a schematic's extraction, a hand-written netlist (<see cref="CnlTechnologyBinding"/>), the parameter editor and
/// the Line Calculator. The engine sees numbers only.</remarks>
public static class CoaxMaterials
{
    public const string Dielectric = "Dielectric", Conductor = "Conductor", Library = WBondPlacement.MaterialLibraryParameter;

    public static readonly IReadOnlyList<string> Rows = [Dielectric, Conductor, Library];

    public static bool IsMaterialRow(string name) => name is Dielectric or Conductor;

    /// <summary>The numbers a material row stands for.</summary>
    public static IReadOnlyList<string> Replaces(string row) => row == Dielectric ? ["Er", "TanD"] : ["Sigma"];

    /// <summary>What <see cref="LineTypeSwap"/> and <see cref="Choose"/> keep a COAX's own row under.</summary>
    internal static string RememberedAs(string row) => "COAX@" + row;

    /// <summary>The materials a name is looked up in.</summary>
    /// <param name="library">The .cmat, absolute; null for the technology's.</param>
    public static (IReadOnlyList<TechMaterial> Materials, string? Refusal) From(Technology? technology, string? library)
    {
        if (library is null) return (technology?.ResolvedMaterials ?? [], null);
        try { return (MaterialLibraryPersistence.LoadFromFile(library), null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException)
        {
            return ([], Say("library", "its material library {file} cannot be read: {why}", ("file", library), ("why", e.Message)));
        }
    }

    /// <summary>Those a row can name.</summary>
    public static IReadOnlyList<TechMaterial> Usable(string row, IEnumerable<TechMaterial> materials) => [.. materials.Where(m => WhyNot(row, m) is null)];

    /// <summary>The material as the row uses it: <c>εr 2.1, tan δ 0.0003</c>.</summary>
    public static string Values(string row, TechMaterial m) => row == Dielectric
        ? string.Create(CultureInfo.InvariantCulture, $"εr {m.Epsr:G4}, tan δ {m.TanD ?? 0:G3}")
        : string.Create(CultureInfo.InvariantCulture, $"{m.Sigma20:G4} S/m");

    /// <summary>The numbers for the names stated, or why there are none.</summary>
    /// <param name="stated">The parameters the instance gives a value.</param>
    public static (IReadOnlyList<ParameterAssignment> Overrides, string? Refusal) Build(Technology? technology, string? library, string? dielectric,
        string? conductor, Func<string, bool> stated)
    {
        List<ParameterAssignment> made = [];
        if (dielectric is null && conductor is null) return (made, null);
        var (materials, refusal) = From(technology, library);
        if (refusal is not null) return ([], refusal);
        foreach (var (row, name) in new[] { (Dielectric, dielectric), (Conductor, conductor) })
        {
            if (name is null) continue;
            if (Replaces(row).Where(stated).ToList() is { Count: > 0 } both)
                return ([], Say("states-both", "it states {row} and {numbers}. Keep one", ("row", row), ("numbers", string.Join(", ", both))));
            if (materials.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } m)
                return ([], Say("unknown", "{row} '{name}' is not in {where}", ("row", row), ("name", name),
                    ("where", library ?? (technology is null ? "a technology: there is none here" : $"the technology {technology.Name}"))));
            if (WhyNot(row, m) is { } why) return ([], Say("unusable", "{row} '{name}' {why}", ("row", row), ("name", m.Name), ("why", why)));
            static ParameterAssignment P(string n, double v) => new(n, v.ToString("R", CultureInfo.InvariantCulture));
            if (row == Dielectric) made.AddRange([P("Er", m.Epsr!.Value), P("TanD", m.TanD ?? 0)]);
            else made.Add(P("Sigma", m.Sigma20!.Value));
        }
        return (made, null);
    }

    /// <summary>The same for a placed part, its library relative to <paramref name="directory"/>.</summary>
    public static (IReadOnlyList<ParameterAssignment> Overrides, string? Refusal) Build(EditableComponent comp, Technology? technology, string? directory)
    {
        if (WBondPlacement.MaterialLibraryOf(comp) is { } named && WBondPlacement.ResolveMaterialLibrary(comp, directory) is null && NamesOne(comp))
            return ([], Say("library-unplaced", "its material library '{file}' is relative and the schematic has not been saved", ("file", named)));
        return Build(technology, WBondPlacement.ResolveMaterialLibrary(comp, directory), Named(comp, Dielectric), Named(comp, Conductor),
            n => comp.Parameters.Any(p => p.Name == n && p.Expression.Trim().Length > 0));
    }

    public static bool NamesOne(EditableComponent comp) => Named(comp, Dielectric) is not null || Named(comp, Conductor) is not null;

    /// <summary>The material a row names, or null.</summary>
    public static string? Named(EditableComponent comp, string row) =>
        comp.Parameters.FirstOrDefault(p => p.Name == row)?.Expression.Trim().Trim('"').Trim() is { Length: > 0 } s ? s : null;

    /// <summary>A copy that states numbers for its materials, for what reads no names.</summary>
    public static (EditableComponent? Component, string? Refusal) InNumbers(EditableComponent comp, Technology? technology, string? directory)
    {
        var (made, refusal) = Build(comp, technology, directory);
        if (refusal is not null) return (null, refusal);
        var copy = comp.Clone();
        copy.Parameters.RemoveAll(p => Rows.Contains(p.Name));
        copy.Parameters.AddRange(made.Select(m => new EditableParameter { Name = m.Name, Expression = m.Expression }));
        return (copy, null);
    }

    /// <summary>
    /// <paramref name="comp"/> with <paramref name="row"/> naming <paramref name="material"/>, or typed again when that is empty. The rows it
    /// stands for are set aside with what was typed in them, and come back.
    /// </summary>
    public static EditableComponent Choose(EditableComponent comp, string row, string material)
    {
        material = material.Trim();
        var result = comp.Clone();
        foreach (var (k, v) in comp.SwapRemembered) result.SwapRemembered[k] = v;
        var template = ComponentTypeRegistry.DefaultParameters(SymbolKind.Coax, 2);
        EditableParameter Of(string name)
        {
            if (result.Parameters.FirstOrDefault(p => p.Name == name) is { } have) return have;
            var t = template.First(x => x.Name == name);
            var made = new EditableParameter { Name = name, Expression = t.Expression, Unit = t.Unit, ShowOnSchematic = t.ShowOnSchematic, Dimension = t.Dimension };
            if (result.SwapRemembered.Remove(RememberedAs(name), out var kept)) (made.Expression, made.Unit, made.ShowOnSchematic) = kept;
            // In the order a new part has them
            int before = template.TakeWhile(x => x.Name != name).Select(x => result.Parameters.FindIndex(p => p.Name == x.Name)).DefaultIfEmpty(-1).Max();
            result.Parameters.Insert(before + 1, made);
            return made;
        }

        var named = Of(row);
        bool was = named.Expression.Trim().Length > 0;
        named.Expression = material;
        if (material.Length == 0)
        {
            named.ShowOnSchematic = false;
            foreach (string n in Replaces(row)) Of(n);
            return result;
        }
        foreach (string n in Replaces(row))
        {
            if (result.Parameters.FirstOrDefault(p => p.Name == n) is not { } typed) continue;
            result.SwapRemembered[RememberedAs(n)] = new RememberedParameter(typed.Expression, typed.Unit, typed.ShowOnSchematic);
            result.Parameters.Remove(typed);
        }
        if (!was) named.ShowOnSchematic = true;
        return result;
    }

    private static string? WhyNot(string row, TechMaterial m) =>
        m.Mur is { } mur && mur != 1 ? "is magnetic"
        : row == Conductor ? m.Sigma20 is > 0 ? null : "has no conductivity"
        : m.EpsrTensor is not null ? "has an εr that depends on direction"
        : m.Epsr is >= 1 ? null : "has no εr";

    private static string Say(string id, string template, params (string Name, object? Value)[] args) =>
        Diagnostic.Create("device.coax.material." + id, DiagnosticSeverity.Error, template, args).Render();
}

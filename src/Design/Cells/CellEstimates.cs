// What a library cell's value comes out to at an instance's parameters — SHOWN in Component Parameters, not entered
// (2026-12-05). A process kit's passive takes its geometry (W, L, turns, area) as parameters; a designer reads the
// resistance, inductance or capacitance that geometry gives, to size it without running a simulation, as the built-in
// TFR, MIMCAP and spiral already show theirs (MmicPassiveInjection.Readout). The cell states each estimate as an
// expression over its own parameters in its .ccell; it is evaluated by the one expression engine, in base SI.

using System.Globalization;
using System.Text.Json.Serialization;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Cells;

/// <summary>One estimate a cell shows: its name (R, L, C), an expression over the cell's parameters and variables that
/// gives it in base SI, and its unit (Ohm, H, F).</summary>
public sealed class CcellEstimate
{
    public string Name { get; set; } = "";
    public string Expression { get; set; } = "";
    public string Unit { get; set; } = "";

    /// <summary>What it is, for the tooltip; optional.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}

public static class CellEstimates
{
    /// <summary>
    /// Each of <paramref name="ccell"/>'s estimates at the instance's parameters (its stated values over the cell's
    /// defaults): the name and "≈ value unit", or the reason it has none (a parameter that is not a number, an expression
    /// that does not evaluate). Empty when the cell states none.
    /// </summary>
    public static IReadOnlyList<(string Name, string Text, string? Note, string? Description)> Evaluate(
        CcellFile? ccell, IEnumerable<EditableParameter> instance)
    {
        if (ccell?.Estimates is not { Count: > 0 } estimates) return [];
        var scope = new Scope("cell");
        var stated = instance.Where(p => !string.IsNullOrWhiteSpace(p.Expression))
                             .GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var p in ccell.Parameters)
        {
            // A stated value with no unit of its own is in the cell's unit for it, as the row's unit list shows it.
            var (expression, unit) = stated.TryGetValue(p.Name, out var mine)
                ? (mine.Expression!, string.IsNullOrWhiteSpace(mine.Unit) ? p.Unit : mine.Unit)
                : (p.DefaultExpression, p.Unit);
            if (string.IsNullOrWhiteSpace(expression)) continue;
            scope.Bind(p.Name, expression, Unit(unit));
        }
        var evaluator = new Evaluator();
        var rows = new List<(string, string, string?, string?)>();
        foreach (var e in estimates)
        {
            try
            {
                double v = evaluator.Eval(e.Expression, scope).AsReal();
                rows.Add(double.IsFinite(v)
                    ? (e.Name, "≈ " + Format(v, e.Unit), null, e.Description)
                    : (e.Name, "", "the estimate is not a finite number at these values.", e.Description));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                rows.Add((e.Name, "", $"no estimate: {ex.Message}", e.Description));
            }
        }
        return rows;
    }

    private static string? Unit(string? unit) => UnitNormalizer.ToEngineUnit(unit) is { Length: > 0 } u ? u : null;

    /// <summary>A base-SI value with an engineering prefix and three significant figures: 1.23 nH, 52.3 Ω, 480 fF.</summary>
    public static string Format(double value, string unit)
    {
        string u = unit.Trim() switch { "Ohm" or "ohm" or "Ω" => "Ω", var x => x };
        if (value == 0) return $"0 {u}".TrimEnd();
        (double Scale, string Prefix)[] prefixes =
            [(1e9, "G"), (1e6, "M"), (1e3, "k"), (1, ""), (1e-3, "m"), (1e-6, "µ"), (1e-9, "n"), (1e-12, "p"), (1e-15, "f"), (1e-18, "a")];
        double a = Math.Abs(value);
        var (scale, prefix) = prefixes.FirstOrDefault(p => a >= p.Scale * 0.9995, prefixes[^1]);
        double shown = value / scale;
        string number = Math.Abs(shown) >= 100 ? shown.ToString("0", CultureInfo.InvariantCulture)
                      : Math.Abs(shown) >= 10 ? shown.ToString("0.#", CultureInfo.InvariantCulture)
                      : shown.ToString("0.##", CultureInfo.InvariantCulture);
        return $"{number} {prefix}{u}".TrimEnd();
    }
}

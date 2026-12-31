using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>
/// The dies at temperatures of their own, °C. In a bench each is a variable, <c>Tmain</c>, <c>Tpeak</c> and <c>Tdriver</c> (<c>Tfinal</c> in an amplifier with one path), handed down to the die as its self-heating
/// switch is. With all of them the same the bench has the one <c>temp</c> it always had.
/// </summary>
public sealed partial record DieTemperatures(double Main, double Peaking, double Driver)
{
    private static readonly string[] Kinds = ["main", "peak", "final", "driver"];

    /// <summary>A driver stands with them, which a die's own cell does not show.</summary>
    public bool Driven { get; init; }

    public static DieTemperatures Same(double c) => new(c, c, c);
    public bool One(bool driver) => Main == Peaking && (!driver || Driver == Main);
    private string Of(string kind) => (kind switch { "main" or "final" => Main, "peak" => Peaking, _ => Driver }).ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A netlist as the placing writes it, with each die's temperature brought to it.</summary>
    public string Put(string cnl)
    {
        if (One(Driven || cnl.Contains("_die_driver ", StringComparison.Ordinal))) return cnl;
        var with = new Dictionary<string, string[]>(StringComparer.Ordinal);     // the dies in each cell, its own or below it
        string[] lines = cnl.Split('\n');
        string? cell = null;
        foreach (string l in lines)
            if (Define().Match(l) is { Success: true } d) with[cell = d.Groups[1].Value] = Die().Match(cell) is { Success: true } k ? [k.Groups[1].Value] : [];
            else if (l.StartsWith("end ", StringComparison.Ordinal)) cell = null;
            else if (cell is not null && Call().Match(l) is { Success: true } c && with.TryGetValue(c.Groups[1].Value, out string[]? below)) with[cell] = [.. Kinds.Where(q => with[cell].Contains(q) || below.Contains(q))];
        var o = new StringBuilder();
        cell = null;
        foreach (string line in lines)
        {
            string l = line;
            if (Define().Match(l) is { Success: true } d) cell = d.Groups[1].Value;
            else if (l.StartsWith("end ", StringComparison.Ordinal)) cell = null;
            else if (cell is not null && l.StartsWith("  parameters ", StringComparison.Ordinal) && l.Contains(" Heat=", StringComparison.Ordinal))
                l += string.Concat(with[cell].Select(k => $" {(Die().IsMatch(cell) ? "Tdie" : "T" + k)}={Of(k)}"));
            else if (cell is not null && Die().IsMatch(cell) && l.StartsWith("  ComposedFET:", StringComparison.Ordinal)) l += " Temp=Tdie";
            else if (l.Contains(" Heat=", StringComparison.Ordinal) && Call().Match(l) is { Success: true } c && with.TryGetValue(c.Groups[1].Value, out string[]? below))
                l += string.Concat(below.Select(k => $" {(Die().IsMatch(c.Groups[1].Value) ? "Tdie" : "T" + k)}=T{k}"));
            else if (cell is null && l.StartsWith("temp=", StringComparison.Ordinal))
                l += string.Concat(Kinds.Where(k => with.Values.Any(q => q.Contains(k))).Select(k => $"\nT{k}={Of(k)}"));
            o.Append(l).Append('\n');
        }
        return o.ToString(0, o.Length - 1);
    }

    public PlacedCell Put(PlacedCell cell) => cell with { Cnl = Put(cell.Cnl) };

    /// <summary>A bench with every die at one temperature, whatever it was placed with.</summary>
    public static string All(string bench, double c) => Variable().Replace(bench, $"${{1}}={c.ToString("R", CultureInfo.InvariantCulture)}");

    /// <summary>A text as it is with the dies and the wires' feet at the temperatures they start with: what is drawn, and so what is solved, does not change with them.</summary>
    public static string Without(string cnl) => Feet().Replace(Mine().Replace(cnl, ""), $"${{1}}={PackagedPlacement.PadTempC.ToString("R", CultureInfo.InvariantCulture)}");

    [GeneratedRegex(@"[ \n](Tdie|Tmain|Tpeak|Tfinal|Tdriver)=\S+| Temp=Tdie\b")] private static partial Regex Mine();
    [GeneratedRegex(@"\b(TempStart|TempEnd)=[^\s{}]+")] private static partial Regex Feet();
    [GeneratedRegex(@"^define (\w+) \(")] private static partial Regex Define();
    [GeneratedRegex(@"_die_(main|peak|final|driver)$")] private static partial Regex Die();
    [GeneratedRegex(@"^\s*(\w+):\S+ ")] private static partial Regex Call();
    [GeneratedRegex(@"(?m)^(temp|Tmain|Tpeak|Tfinal|Tdriver)=\S+")] private static partial Regex Variable();
}

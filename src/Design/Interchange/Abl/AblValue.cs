using System.Globalization;
using System.Text.RegularExpressions;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Design.Interchange.Abl;

/// <summary>
/// A parameter's value text, "&lt;expression&gt; &lt;unit&gt;", to circuitRF's expression and unit and back (R-abl-16).
/// </summary>
internal static partial class AblValue
{
    /// <summary>Unit spellings that differ, as the file has them.</summary>
    private static readonly Dictionary<string, string> Units = new(StringComparer.Ordinal)
    {
        ["sec"] = "s", ["msec"] = "ms", ["usec"] = "us", ["nsec"] = "ns", ["psec"] = "ps", ["fsec"] = "fs", ["meter"] = "metre",
    };

    /// <summary>The functions whose meaning is the same on both sides. <c>log</c> is not: there it is base 10 and here it
    /// is the natural one, so it is written <c>log10</c>.</summary>
    private static readonly HashSet<string> Functions = new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "asin", "acos", "atan", "sinh", "cosh", "tanh", "exp", "ln", "log10", "sqrt", "abs",
    };

    [GeneratedRegex(@"\blog\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex Log();

    /// <summary>Null when the text is not one circuitRF can evaluate the same way.</summary>
    public static (string Expression, string Unit)? Parse(string text)
    {
        string t = text.Trim(), unit = "";
        int space = t.LastIndexOf(' ');
        if (space > 0)
        {
            string last = t[(space + 1)..];
            string spelled = Units.GetValueOrDefault(last, last);
            if (CircuitRF.Core.Expressions.Units.IsRecognizedUnit(spelled) && !CircuitRF.Core.Expressions.Units.IsLogarithmic(spelled))
            {
                unit = spelled;
                t = t[..space].TrimEnd();
            }
        }
        t = Log().Replace(t, "log10(");
        if (t.Length == 0) return null;
        try { return Known(Parser.Parse(t)) ? (t, unit) : null; }
        catch (Exception e) when (e is ExpressionException or FormatException or ArgumentException or InvalidOperationException) { return null; }
    }

    public static string Format(string expression, string unit)
    {
        string spelled = UnitNormalizer.ToEngineUnit(unit);
        foreach (var (theirs, ours) in Units) if (ours == spelled) spelled = theirs;
        return spelled.Length == 0 ? expression : $"{expression} {spelled}";
    }

    /// <summary>The value as a plain number in base units, or null.</summary>
    public static double? Number(string text)
    {
        if (Parse(text) is not { } v || !double.TryParse(v.Expression, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return null;
        return d * (CircuitRF.Core.Expressions.Units.Scale(v.Unit) ?? 1);
    }

    private static bool Known(Expr e) => e switch
    {
        NumberExpr or ConstExpr or RefExpr => true,
        UnaryExpr u => Known(u.Operand),
        BinaryExpr b => Known(b.Left) && Known(b.Right),
        CompareExpr c => Known(c.Left) && Known(c.Right),
        LogicExpr l => Known(l.Left) && Known(l.Right),
        ConditionalExpr c => Known(c.Condition) && Known(c.Then) && Known(c.Else),
        CallExpr f => Functions.Contains(f.Name) && f.Args.All(Known),
        _ => false,
    };
}

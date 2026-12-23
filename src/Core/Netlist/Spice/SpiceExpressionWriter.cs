using System.Globalization;
using System.Text;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Netlist.Spice;

/// <summary>
/// circuitRF's expression AST written as the dialect's behavioural-source expression — the inverse of
/// <see cref="SpiceExpression"/>, function by function (brief TRN-6 R-trn6-4). Every spelling here is the SAME function on the
/// same domain; a function with no such spelling is refused by name, never approximated (D7).
///
/// <para><b>Two of the dialect's behavioural-source functions are not the mathematical ones, and each is spelled around:</b>
/// its <c>exp</c> grows linearly once the argument passes 14, so circuitRF's <c>exp(x)</c> is written <c>pow(e, x)</c>; and its
/// <c>pow</c>, <c>**</c> and <c>^</c> all take the magnitude of the base, so <c>x^n</c> with an odd integer <c>n</c> is
/// written <c>x*pow(x, n−1)</c>, which keeps the sign. An exponent that is not a constant could be either, so it is
/// refused. <c>tanh</c> and <c>sign</c> are not behavioural-source functions in the dialect and are written through the exact
/// identities <c>1 − 2/(e^(2x) + 1)</c> and a conditional.</para>
/// </summary>
public static class SpiceExpressionWriter
{
    /// <summary>e as the nearest double, the base every exponential is written over.</summary>
    public const string E = "2.718281828459045";
    private const string Pi = "3.141592653589793";

    /// <summary>
    /// Writes <paramref name="e"/>. <paramref name="reference"/> spells a name the expression reads (a port voltage
    /// <c>_v1</c> as <c>V(a,b)</c>, a control current, <c>time</c>), or returns null for a name the dialect cannot read, which
    /// refuses the expression. Returns null and sets <paramref name="refusal"/> when the expression cannot be written.
    /// </summary>
    public static string? Write(Expr e, Func<string, string?> reference, out string? refusal, DeckDialect dialect = DeckDialect.Ngspice)
    {
        var sb = new StringBuilder();
        refusal = null;
        try { W(e, sb, reference, dialect); }
        catch (Refused r) { refusal = r.Message; return null; }
        return sb.ToString();
    }

    private sealed class Refused(string message) : Exception(message);

    private static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string Num(double v, DeckDialect d) => d == DeckDialect.Vacask ? VacaskNumber(v) : Num(v);

    /// <summary>A number in a VACASK behavioural expression. VACASK compiles the expression as Verilog-A and prints every whole constant below
    /// 1e17 into it as an integer, however the deck spells it, and a Verilog-A integer is 32 bits (measured on 0.3.4: <c>3000000000.0</c> stops
    /// its compiler). A larger whole number is written as a product whose first factor is real; the decimal point keeps VACASK's own
    /// arithmetic on constants real.</summary>
    public static string VacaskNumber(double v)
    {
        if (v != Math.Floor(v)) return Num(v);
        if (Math.Abs(v) is >= 2147483648.0 and < 1e17) return $"(pow(65536.0,2.0)*{VacaskNumber(v / 4294967296.0)})";
        string s = Num(v);
        return s.All(c => char.IsAsciiDigit(c) || c == '-') ? s + ".0" : s;
    }

    /// <summary>Whether <paramref name="e"/> could be an integer in the Verilog-A VACASK makes of it: it reads no voltage, current or time where
    /// its value comes from, and calls no function that returns a real.</summary>
    private static bool MaybeInteger(Expr e, Func<string, string?> reference) => e switch
    {
        NumberExpr or CompareExpr or LogicExpr => true,
        RefExpr r => reference(r.Name) is not { } s || !(s.Contains("v(", StringComparison.Ordinal) || s.Contains("i(", StringComparison.Ordinal)
                                                         || s.Contains('$')),
        UnaryExpr u => u.Op == "!" || MaybeInteger(u.Operand, reference),
        BinaryExpr b => b.Op != "^" && MaybeInteger(b.Left, reference) && MaybeInteger(b.Right, reference),
        ConditionalExpr c => MaybeInteger(c.Then, reference) && MaybeInteger(c.Else, reference),
        CallExpr c => c.Name.ToLowerInvariant() switch
        {
            "sign" => true,
            "abs" or "min" or "max" => c.Args.All(a => MaybeInteger(a, reference)),
            "if" => c.Args.Length == 3 && MaybeInteger(c.Args[1], reference) && MaybeInteger(c.Args[2], reference),
            _ => false,
        },
        _ => false,
    };

    private static void W(Expr e, StringBuilder sb, Func<string, string?> reference, DeckDialect d)
    {
        switch (e)
        {
            case NumberExpr n:
                if (!double.IsFinite(n.Value)) throw new Refused($"its expression holds a non-finite number ({n.Value})");
                sb.Append('(').Append(Num(n.Value, d)).Append(')');
                return;
            case ConstExpr c:
                switch (c.Name)
                {
                    case "pi": sb.Append(Pi); return;
                    case "e": sb.Append(E); return;
                    default: throw new Refused($"its expression reads the constant '{c.Name}', which a time-domain expression cannot hold");
                }
            case RefExpr r:
                sb.Append(reference(r.Name) ?? throw new Refused($"its expression reads '{r.Name}', which the SPICE dialect cannot name"));
                return;
            case UnaryExpr u:
                if (u.Op is not ("-" or "+" or "!")) throw new Refused($"its expression uses the operator '{u.Op}'");
                sb.Append('(').Append(u.Op);
                W(u.Operand, sb, reference, d);
                sb.Append(')');
                return;
            case BinaryExpr b when b.Op == "^":
                Power(b.Left, b.Right, sb, reference, d);
                return;
            case BinaryExpr b:
                if (b.Op is not ("+" or "-" or "*" or "/")) throw new Refused($"its expression uses the operator '{b.Op}'");
                // two integers divide as integers and overflow at 32 bits, so one of them is made real: pow returns a real, and x^1 is x
                if (d == DeckDialect.Vacask && MaybeInteger(b, reference))
                {
                    sb.Append("(pow(");
                    W(b.Left, sb, reference, d);
                    sb.Append(",1.0)").Append(b.Op);
                    W(b.Right, sb, reference, d);
                    sb.Append(')');
                    return;
                }
                Bin(b.Left, b.Op, b.Right, sb, reference, d);
                return;
            case CompareExpr c:
                Bin(c.Left, c.Op, c.Right, sb, reference, d);
                return;
            case LogicExpr l:
                Bin(l.Left, l.Op, l.Right, sb, reference, d);
                return;
            case ConditionalExpr cd:
                Ternary(cd.Condition, cd.Then, cd.Else, sb, reference, d);
                return;
            case CallExpr call:
                Call(call, sb, reference, d);
                return;
            default:
                throw new Refused($"its expression holds a construct the SPICE dialect has no spelling for ({e.GetType().Name})");
        }
    }

    private static void Bin(Expr l, string op, Expr r, StringBuilder sb, Func<string, string?> reference, DeckDialect d)
    {
        sb.Append('(');
        W(l, sb, reference, d);
        sb.Append(op);
        W(r, sb, reference, d);
        sb.Append(')');
    }

    // The dialect's parser needs a space before '?' to tell it from other tokens (its manual says so).
    private static void Ternary(Expr c, Expr a, Expr b, StringBuilder sb, Func<string, string?> reference, DeckDialect d)
    {
        sb.Append('(');
        W(c, sb, reference, d);
        sb.Append(" ? ");
        W(a, sb, reference, d);
        sb.Append(" : ");
        W(b, sb, reference, d);
        sb.Append(')');
    }

    private static void Power(Expr x, Expr n, StringBuilder sb, Func<string, string?> reference, DeckDialect d)
    {
        if (d == DeckDialect.Vacask)
        {
            // Verilog-A's pow is the mathematical one, so there is no sign to spell around.
            sb.Append("pow(");
            W(x, sb, reference, d);
            sb.Append(',');
            W(n, sb, reference, d);
            sb.Append(')');
            return;
        }
        if (Constant(n) is not double k)
            throw new Refused("its expression raises to a power that is not a constant: the SPICE dialect's power takes the magnitude "
                            + "of its base, so the sign of a negative base would depend on the exponent's value");
        bool oddInteger = k == Math.Floor(k) && Math.Abs(k) < 1e15 && Math.Abs(k % 2) == 1;
        if (!oddInteger)
        {
            sb.Append("pow(");
            W(x, sb, reference, d);
            sb.Append(',').Append(Num(k)).Append(')');
            return;
        }
        // x^n = x * |x|^(n-1) for odd n: the dialect's pow takes |x|, and an even power of |x| is the even power of x.
        sb.Append('(');
        W(x, sb, reference, d);
        sb.Append("*pow(");
        W(x, sb, reference, d);
        sb.Append(',').Append(Num(k - 1)).Append("))");
    }

    private static double? Constant(Expr e) => e switch
    {
        NumberExpr n => n.Value,
        UnaryExpr { Op: "-" } u when Constant(u.Operand) is double v => -v,
        UnaryExpr { Op: "+" } u => Constant(u.Operand),
        _ => null,
    };

    private static void Call(CallExpr call, StringBuilder sb, Func<string, string?> reference, DeckDialect d)
    {
        string name = call.Name.ToLowerInvariant();
        void Need(int n)
        {
            if (call.Args.Length != n) throw new Refused($"its expression calls {call.Name} with {call.Args.Length} argument(s)");
        }
        void Plain(string spelling)
        {
            sb.Append(spelling).Append('(');
            for (int i = 0; i < call.Args.Length; i++)
            {
                if (i > 0) sb.Append(',');
                W(call.Args[i], sb, reference, d);
            }
            sb.Append(')');
        }
        switch (name)
        {
            case "exp" when d == DeckDialect.Vacask: Need(1); Plain("exp"); return;
            case "tanh" when d == DeckDialect.Vacask: Need(1); Plain("tanh"); return;
            case "exp":
                Need(1);
                sb.Append("pow(").Append(E).Append(',');
                W(call.Args[0], sb, reference, d);
                sb.Append(')');
                return;
            case "log" or "ln": Need(1); Plain("ln"); return;
            case "log10" or "sqrt" or "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "sinh" or "cosh"
                or "abs" or "floor" or "ceil":
                Need(1); Plain(name); return;
            case "min" or "max": Need(2); Plain(name); return;
            case "pow": Need(2); Power(call.Args[0], call.Args[1], sb, reference, d); return;
            case "tanh":
                Need(1);
                // tanh x = 1 − 2/(e^(2x) + 1): exact, and finite at both ends (e^(2x) overflows to +inf, giving 1).
                sb.Append("(1-2/(pow(").Append(E).Append(",2*");
                W(call.Args[0], sb, reference, d);
                sb.Append(")+1))");
                return;
            case "sign":
                Need(1);
                sb.Append('(');
                W(call.Args[0], sb, reference, d);
                sb.Append(">0 ? ").Append(Num(1, d)).Append(" : (");
                W(call.Args[0], sb, reference, d);
                sb.Append("<0 ? ").Append(Num(-1, d)).Append(" : ").Append(Num(0, d)).Append("))");
                return;
            case "if":
                Need(3);
                Ternary(call.Args[0], call.Args[1], call.Args[2], sb, reference, d);
                return;
            default:
                throw new Refused($"its expression calls {call.Name}(), which has no spelling in the SPICE dialect's behavioural source");
        }
    }
}

using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Netlist.Vacask;

/// <summary>Why one value of a VACASK deck has no circuitRF spelling. Caught by the statement it is in, which reports it.</summary>
internal sealed class VacaskUnreadException(Diagnostic diagnostic) : Exception(diagnostic.Render());

/// <summary>What a name in an expression stands for.</summary>
/// <param name="Text">circuitRF's spelling of it.</param>
/// <param name="IsInteger">It holds a whole number, so <c>/</c> between two of them truncates.</param>
/// <param name="String">Its text, when it holds a string.</param>
internal sealed record VacaskName(string Text, bool IsInteger = false, string? String = null);

/// <summary>
/// Reads one VACASK expression off a statement's tokens and spells it as circuitRF does.
///
/// <para>Not a change of spelling alone, and each difference below simulates if it is missed: unary minus binds tighter than
/// <c>**</c> (−2**2 is 4); <c>/</c> between two whole numbers truncates (7/2 is 3); a comparison is a number (1 or 0) and
/// circuitRF's is not. A construct circuitRF has no form of — a bitwise operator, a vector, <c>idt</c> — throws.</para>
/// </summary>
internal sealed class VacaskExpression(IReadOnlyList<VacaskToken> tokens, int start, Func<string, VacaskName?> name)
{
    /// <summary>An operand: its text, how tightly its outermost operator binds, and what kind of value it is.</summary>
    private readonly record struct Operand(string Text, int Binds, bool IsBool = false, bool IsInteger = false, double? Whole = null, string? String = null);

    private const int Or = 2, And = 3, Compare = 7, Sum = 10, Product = 11, Unary = 12, Power = 13, Atom = 20;

    public int Position { get; private set; } = start;

    /// <summary>In a behavioural source: the net or instance a <c>v()</c> or <c>i()</c> names. Null anywhere else.</summary>
    public Func<string, string>? Net { get; init; }
    public Func<string, string>? Branch { get; init; }

    /// <summary>Set when a statistical function was read as its nominal value.</summary>
    public bool ReadStatistical { get; private set; }

    private VacaskToken? Peek => Position < tokens.Count ? tokens[Position] : null;
    private bool Behavioural => Net is not null;

    /// <summary>The expression at <see cref="Position"/>, up to the first token that cannot continue it.</summary>
    public (string Text, bool IsInteger, string? String) Read()
    {
        var v = Conditional();
        return v.String is { } s ? (s, false, s) : (Number(v).Text, v.IsInteger, null);
    }

    /// <summary>A condition, as circuitRF text that is true or false.</summary>
    public string ReadCondition()
    {
        var v = Conditional();
        return v.String is { } s ? (s.Length > 0 ? "1==1" : "1==0") : Truth(v).Text;
    }

    private bool Take(string op)
    {
        if (Peek is not { } t || !t.Is(op)) return false;
        Position++;
        return true;
    }

    private void Expect(string op)
    {
        if (!Take(op)) throw new VacaskUnreadException(Peek is { } t ? VacaskImportDiagnostics.MissingBefore(op, t.Text) : VacaskImportDiagnostics.Missing(op));
    }

    private static string Wrap(Operand o, int binds) => o.Binds >= binds ? o.Text : $"({o.Text})";
    private static Operand Number(Operand o) =>
        o.String is not null ? throw new VacaskUnreadException(VacaskImportDiagnostics.TextNotNumber(o.String))
        : o.IsBool ? new Operand($"if({o.Text},1,0)", Atom, IsInteger: true) : o;
    private static Operand Truth(Operand o) => o.IsBool ? o : new Operand($"{Wrap(Number(o), Compare + 1)}!=0", Compare, IsBool: true);
    private static Operand Literal(double v, bool integer) =>
        new(SpiceNumber.Normalise(v), v < 0 ? Unary : Atom, IsInteger: integer, Whole: integer ? v : null);

    private Operand Conditional()
    {
        var c = Binary(Or);
        if (!Take("?")) return c;
        var a = Conditional();
        Expect(":");
        var b = Conditional();
        if (a.String is not null || b.String is not null) throw new VacaskUnreadException(VacaskImportDiagnostics.ChoosesText());
        (a, b) = (Number(a), Number(b));
        return new Operand($"if({Truth(c).Text},{a.Text},{b.Text})", Atom, IsInteger: a.IsInteger && b.IsInteger);
    }

    private static int Level(VacaskToken? t) => t is not { Kind: VacaskTokenKind.Op } ? 0 : t.Text switch
    {
        "||" => Or, "&&" => And, "|" => 4, "^" => 5, "&" => 6, "==" or "!=" => Compare, "<" or ">" or "<=" or ">=" => 8,
        "<<" or ">>" => 9, "+" or "-" => Sum, "*" or "/" => Product, _ => 0,
    };

    private Operand Binary(int least)
    {
        var a = Signed();
        while (Level(Peek) is var level && level >= least && level > 0)
        {
            string op = tokens[Position++].Text;
            var b = Binary(level + 1);
            a = Combine(a, op, b);
        }
        return a;
    }

    private static Operand Combine(Operand a, string op, Operand b)
    {
        if (op is "|" or "^" or "&" or "<<" or ">>") throw new VacaskUnreadException(VacaskImportDiagnostics.Bitwise(op));
        if (op is "||" or "&&")
        {
            int binds = op == "||" ? Or : And;
            return new Operand($"{Wrap(Truth(a), binds)}{op}{Wrap(Truth(b), binds + 1)}", binds, IsBool: true);
        }
        if (a.String is not null && b.String is not null && op is "==" or "!=")
            return new Operand((a.String == b.String) == (op == "==") ? "1==1" : "1==0", Compare, IsBool: true);
        (a, b) = (Number(a), Number(b));
        if (op is "==" or "!=" or "<" or ">" or "<=" or ">=")
            return new Operand($"{Wrap(a, 9)}{op}{Wrap(b, 9)}", Compare, IsBool: true);

        bool whole = a.IsInteger && b.IsInteger;
        if (whole && a.Whole is { } x && b.Whole is { } y && !(op == "/" && y == 0))
            return Literal(op switch { "+" => x + y, "-" => x - y, "*" => x * y, _ => Math.Truncate(x / y) }, true);
        if (whole && op == "/") return new Operand($"int({Wrap(a, Product)}/{Wrap(b, Product + 1)})", Atom, IsInteger: true);
        int level = op is "+" or "-" ? Sum : Product;
        return new Operand($"{Wrap(a, level)}{op}{Wrap(b, b.Text.StartsWith('-') ? Atom : level + 1)}", level, IsInteger: whole);
    }

    /// <summary>A power and its operands' signs: the sign binds first, on either side, and the power from the right.</summary>
    private Operand Signed()
    {
        var a = Prefix();
        if (!Take("**")) return a;
        var b = Number(Signed());
        a = Number(a);
        bool whole = a.IsInteger && b.IsInteger;
        if (whole && a.Whole is { } x && b.Whole is { } y and >= 0) return Literal(Math.Pow(x, y), true);
        return new Operand($"{Wrap(a, Atom)}^{Wrap(b, Atom)}", Power, IsInteger: false);
    }

    private Operand Prefix()
    {
        if (Take("-"))
        {
            var a = Number(Prefix());
            return a.Whole is { } v ? Literal(-v, true) : new Operand($"-{Wrap(a, Power)}", Unary, IsInteger: a.IsInteger);
        }
        if (Take("+")) return Number(Prefix());
        if (Take("!")) return new Operand($"if({Truth(Prefix()).Text},0,1)", Atom, IsInteger: true);
        if (Peek is { } t && t.Is("~")) throw new VacaskUnreadException(VacaskImportDiagnostics.Bitwise("~"));
        var p = Primary();
        if (Peek is { } i && i.Is("[")) throw new VacaskUnreadException(VacaskImportDiagnostics.VectorElement());
        return p;
    }

    private Operand Primary()
    {
        if (Peek is not { } t) throw new VacaskUnreadException(VacaskImportDiagnostics.EndsEarly());
        Position++;
        switch (t.Kind)
        {
            case VacaskTokenKind.Number: return Literal(t.Value, t.IsInteger);
            case VacaskTokenKind.String: return new Operand(t.Text, Atom, String: t.Text);
            case VacaskTokenKind.Name:
                if (Peek is { } open && open.Is("(")) { Position++; return Call(t.Text); }
                return Named(t.Text);
        }
        if (t.Is("("))
        {
            var inner = Conditional();
            Expect(")");
            return inner;
        }
        throw new VacaskUnreadException(t.Is("[") || t.Is("{") ? VacaskImportDiagnostics.Vector() : VacaskImportDiagnostics.NotAValue(t.Text));
    }

    /// <summary>The names the dialect defines itself (its math constants, and the physical ones at the values it gives them).</summary>
    private static double? Constant(string s) => s switch
    {
        "M_E" => Math.E, "M_LOG2E" => 1 / Math.Log(2), "M_LOG10E" => 1 / Math.Log(10), "M_LN2" => Math.Log(2), "M_LN10" => Math.Log(10),
        "M_TWO_PI" => 2 * Math.PI, "M_PI_2" => Math.PI / 2, "M_PI_4" => Math.PI / 4, "M_1_PI" => 1 / Math.PI, "M_2_PI" => 2 / Math.PI,
        "M_2_SQRTPI" => 2 / Math.Sqrt(Math.PI), "M_SQRT2" => Math.Sqrt(2), "M_SQRT1_2" => 1 / Math.Sqrt(2), "M_DEGPERRAD" => 180 / Math.PI,
        "P_Q" => 1.6021918e-19, "P_C" => 2.997924562e8, "P_K" => 1.3806226e-23, "P_H" => 6.6260755e-34, "P_EPS0" => 8.854187924e-12,
        "P_U0" => 4e-7 * Math.PI, "P_CELSIUS0" => 273.15,
        _ => null,
    };

    private Operand Named(string s)
    {
        if (name(s) is { } known)
            return known.String is { } text ? new Operand(text, Atom, String: text) : new Operand(known.Text, Atom, IsInteger: known.IsInteger && !Behavioural);
        if (s == "M_PI") return new Operand("pi", Atom);
        if (Constant(s) is { } c) return Literal(c, false);
        if (s.Equals("inf", StringComparison.OrdinalIgnoreCase)) return Literal(1e300, false);
        return s switch
        {
            "$temp" => new Operand(SpiceExpression.TemperatureIdentifier, Atom),
            "$tnom" => Literal(27, false),
            "$scale" => Literal(1, false),
            "$abstime" when Behavioural => new Operand(SpiceExpression.TimeIdentifier, Atom),
            _ => throw new VacaskUnreadException(VacaskImportDiagnostics.Undefined(s)),
        };
    }

    private Operand Call(string f)
    {
        if (f is "v" or "V" or "i" or "I")
        {
            if (!Behavioural) throw new VacaskUnreadException(VacaskImportDiagnostics.ReadsCircuit(f));
            var on = new List<string>();
            do
            {
                if (Peek is not { Kind: VacaskTokenKind.Name or VacaskTokenKind.Number } n) throw new VacaskUnreadException(VacaskImportDiagnostics.NamesNothing(f));
                Position++;
                on.Add(n.Text);
            } while (Take(","));
            Expect(")");
            bool volts = f is "v" or "V";
            if (on.Count > (volts ? 2 : 1)) throw new VacaskUnreadException(VacaskImportDiagnostics.NamesTooMany(f, on.Count));
            return new Operand(volts ? $"V({string.Join(",", on.Select(Net!))})" : $"I({Branch!(on[0])})", Atom);
        }

        var args = new List<Operand>();
        if (!Take(")"))
        {
            do args.Add(Number(Conditional())); while (Take(","));
            Expect(")");
        }
        string Arg(int k) => args[k].Text;
        string Tight(int k) => Wrap(args[k], Atom);
        Operand Plain(string g) => new($"{g}({string.Join(",", args.Select(a => a.Text))})", Atom);
        switch ((f, args.Count))
        {
            case ("sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "sinh" or "cosh" or "tanh" or "exp" or "log10" or "sqrt", 1):
            case ("atan2" or "pow", 2):
                return Plain(f);
            case ("ln" or "log", 1): return Plain("ln");
            case ("abs" or "floor" or "ceil" or "round", 1): return Plain(f) with { IsInteger = args[0].IsInteger };
            case ("min" or "max", 2): return Plain(f) with { IsInteger = args[0].IsInteger && args[1].IsInteger };
            case ("int" or "integer", 1): return Plain("int") with { IsInteger = true };
            case ("real", 1): return args[0] with { IsInteger = false, Whole = null };
            case ("$realparam", 1): return args[0];
            case ("asinh", 1): return new($"ln({Arg(0)}+sqrt({Tight(0)}^2+1))", Atom);
            case ("acosh", 1): return new($"ln({Arg(0)}+sqrt({Tight(0)}^2-1))", Atom);
            case ("atanh", 1): return new($"(0.5*ln((1+{Tight(0)})/(1-{Tight(0)})))", Atom);
            case ("hypot", 2): return new($"sqrt({Tight(0)}^2+{Tight(1)}^2)", Atom);
            case ("sgn", 1): return new($"if({Wrap(args[0], 9)}>=0,1,-1)", Atom);
            case ("sign", 2): return new($"(abs({Arg(0)})*if({Wrap(args[1], 9)}>=0,1,-1))", Atom);
            case ("fmod", 2): return new($"({Wrap(args[0], Sum)}-{Tight(1)}*int({Tight(0)}/{Tight(1)}))", Atom);
            case ("ddt", 1) when Behavioural: return Plain("ddt");
            case ("gauss" or "agauss", 3):
            case ("unif" or "aunif", 2):
                ReadStatistical = true;
                return args[0];
        }
        throw new VacaskUnreadException(VacaskImportDiagnostics.NoFunction(f));
    }
}

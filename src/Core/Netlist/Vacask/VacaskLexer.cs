using System.Globalization;
using System.Text;

namespace CircuitRF.Core.Netlist.Vacask;

internal enum VacaskTokenKind { Name, Number, String, Op }

/// <summary>One token of a VACASK deck. <see cref="Value"/> is a number's value with its suffix applied (M is mega, m milli).</summary>
internal sealed record VacaskToken(VacaskTokenKind Kind, string Text, double Value, bool IsInteger, int Line)
{
    public bool Is(string op) => Kind == VacaskTokenKind.Op && Text == op;
    public bool IsName(string name) => Kind == VacaskTokenKind.Name && Text == name;
}

/// <summary>One statement: a line, with what its open brackets and trailing backslashes carry on to the next ones.</summary>
internal sealed record VacaskStatement(string File, IReadOnlyList<VacaskToken> Tokens)
{
    public int Line => Tokens[0].Line;
}

/// <summary>A VACASK deck that cannot be read at all.</summary>
public sealed class VacaskReadException(string file, int line, string message) : Exception($"{file} line {line}: {message}");

/// <summary>
/// The words of a VACASK deck. A statement ends at its line's end, except inside <c>()</c>, <c>[]</c> or <c>{}</c> and after a
/// backslash. Comments are <c>//</c> and <c>/* */</c>; a name may be quoted in single quotes, whole or in part; a long string
/// runs from <c>&lt;&lt;&lt;MARK</c> to <c>&gt;&gt;&gt;MARK</c>.
/// </summary>
internal static class VacaskLexer
{
    private static readonly string[] Operators = ["**", "==", "!=", "<=", ">=", "&&", "||", "<<", ">>"];

    public static List<VacaskStatement> Read(string text, string file, bool titled)
    {
        var statements = new List<VacaskStatement>();
        var tokens = new List<VacaskToken>();
        int i = 0, line = 1, depth = 0;
        if (text.StartsWith('\uFEFF')) i = 1;
        if (titled)
        {
            int nl = text.IndexOf('\n');
            if (nl < 0) return statements;
            i = nl + 1;
            line = 2;
        }

        void End()
        {
            if (tokens.Count > 0) statements.Add(new VacaskStatement(file, [.. tokens]));
            tokens.Clear();
        }
        void Add(VacaskTokenKind kind, string t, double v = 0, bool integer = false, int at = 0) =>
            tokens.Add(new VacaskToken(kind, t, v, integer, at > 0 ? at : line));

        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\n')
            {
                line++; i++;
                if (depth == 0) End();
                continue;
            }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '\\')
            {
                int j = i + 1;
                while (j < text.Length && text[j] is ' ' or '\t' or '\r') j++;
                if (j < text.Length && text[j] == '\n') { line++; i = j + 1; continue; }
                i++;
                continue;
            }
            if (At(text, i, "//")) { while (i < text.Length && text[i] != '\n') i++; continue; }
            if (At(text, i, "/*"))
            {
                int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int stop = close < 0 ? text.Length : close + 2;
                for (; i < stop; i++) if (text[i] == '\n') line++;
                continue;
            }
            if (At(text, i, "<<<"))
            {
                int j = i + 3;
                while (j < text.Length && IsNamePart(text[j])) j++;
                string mark = ">>>" + text[(i + 3)..j];
                int close = text.IndexOf(mark, j, StringComparison.Ordinal);
                if (close < 0) throw new VacaskReadException(file, line, $"'{text[i..j]}' has no closing '{mark}'.");
                Add(VacaskTokenKind.String, text[j..close].TrimStart('\r', '\n'));
                for (; i < close + mark.Length; i++) if (text[i] == '\n') line++;
                continue;
            }
            if (c == '"')
            {
                var s = new StringBuilder();
                int j = i + 1;
                for (; j < text.Length && text[j] != '"' && text[j] != '\n'; j++)
                {
                    if (text[j] != '\\' || j + 1 >= text.Length) { s.Append(text[j]); continue; }
                    j++;
                    s.Append(text[j] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => text[j] });
                }
                if (j >= text.Length || text[j] != '"') throw new VacaskReadException(file, line, "a string is not closed on its line.");
                Add(VacaskTokenKind.String, s.ToString());
                i = j + 1;
                continue;
            }
            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
            {
                int j = Number(text, i, out double v, out bool integer);
                Add(VacaskTokenKind.Number, text[i..j], v, integer);
                i = j;
                continue;
            }
            if (IsNameStart(c) || c == '\'' || (c == '@' && i + 1 < text.Length && IsNameStart(text[i + 1])))
            {
                var name = new StringBuilder();
                if (c == '@') { name.Append(c); i++; }
                while (i < text.Length)
                {
                    if (IsNamePart(text[i])) { name.Append(text[i++]); continue; }
                    if (text[i] != '\'') break;
                    int j = i + 1;
                    for (; j < text.Length && text[j] != '\n'; j++)
                    {
                        if (text[j] != '\'') { name.Append(text[j]); continue; }
                        if (j + 1 < text.Length && text[j + 1] == '\'') { name.Append('\''); j++; continue; }
                        break;
                    }
                    if (j >= text.Length || text[j] != '\'') throw new VacaskReadException(file, line, "a quoted name is not closed on its line.");
                    i = j + 1;
                }
                Add(VacaskTokenKind.Name, name.ToString());
                continue;
            }

            string op = Operators.FirstOrDefault(o => At(text, i, o)) ?? c.ToString();
            if (op is "(" or "[" or "{") depth++;
            else if (op is ")" or "]" or "}") depth = Math.Max(0, depth - 1);
            Add(VacaskTokenKind.Op, op);
            i += op.Length;
        }
        if (depth > 0 && tokens.Count > 0) throw new VacaskReadException(file, tokens[0].Line, "a bracket opened here is never closed.");
        End();
        return statements;
    }

    private static bool At(string s, int i, string what) => string.CompareOrdinal(s, i, what, 0, what.Length) == 0;
    private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c is '_' or '$';
    private static bool IsNamePart(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$';

    private static int Number(string s, int i, out double value, out bool integer)
    {
        int j = i;
        if (s[i] == '0' && i + 2 < s.Length && s[i + 1] is 'x' or 'X' && char.IsAsciiHexDigit(s[i + 2]))
        {
            for (j = i + 2; j < s.Length && char.IsAsciiHexDigit(s[j]); j++) { }
            integer = true;
            value = long.TryParse(s.AsSpan(i + 2, j - i - 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long h) ? h : 0;
            return j;
        }
        integer = true;
        while (j < s.Length && char.IsAsciiDigit(s[j])) j++;
        if (j < s.Length && s[j] == '.') { integer = false; j++; while (j < s.Length && char.IsAsciiDigit(s[j])) j++; }
        if (j < s.Length && s[j] is 'e' or 'E')
        {
            int k = j + 1;
            if (k < s.Length && s[k] is '+' or '-') k++;
            if (k < s.Length && char.IsAsciiDigit(s[k]))
            {
                integer = false;
                for (j = k; j < s.Length && char.IsAsciiDigit(s[j]); j++) { }
            }
        }
        value = double.Parse(s.AsSpan(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture);
        int suffix = j;
        while (j < s.Length && (char.IsAsciiLetter(s[j]) || s[j] == '_')) j++;
        if (j == suffix) return j;
        string letters = s[suffix..j];
        int power = letters switch
        {
            _ when letters.StartsWith("meg", StringComparison.Ordinal) => 6,
            _ when letters.StartsWith("mil", StringComparison.Ordinal) => 0,
            _ => letters[0] switch
            {
                'a' => -18, 'f' => -15, 'p' => -12, 'n' => -9, 'u' => -6, 'm' => -3, 'k' or 'K' => 3, 'M' or 'x' or 'X' => 6, 'G' => 9, 'T' => 12, _ => 0,
            },
        };
        // read as one number, so 0.4u is the double 4e-7 is; 0.4/1e6 is not
        string digits = s[i..suffix];
        if (letters.StartsWith("mil", StringComparison.Ordinal)) value *= 25.4e-6;
        else if (digits.Contains('e', StringComparison.OrdinalIgnoreCase)) value *= Math.Pow(10, power);
        else value = double.Parse($"{digits}E{power}", NumberStyles.Float, CultureInfo.InvariantCulture);
        integer = false;
        return j;
    }
}

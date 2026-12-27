using System.Text;
using System.Text.RegularExpressions;

namespace CircuitRF.Core.Netlist.Spice;

/// <summary>
/// A SPICE file as a deck of circuitRF's can include it: the file itself when it holds definitions only, and otherwise its
/// definitions alone. A file that carries its own test bench would add its sources and analyses to the deck, and a library of
/// thousands of parts would be read whole for one of them.
/// </summary>
internal sealed partial class SpiceFileText
{
    /// <summary>The text to include in the file's place, or null when the file itself is included.</summary>
    public string? Rewritten { get; private init; }

    /// <summary>What the included text defines at its top level — subcircuits, cards and parameters — each with its own text.</summary>
    public IReadOnlyDictionary<string, string> Defines { get; private init; } = new Dictionary<string, string>();

    /// <summary>The first statistical function the included text calls, or null. ngspice draws from it at random.</summary>
    public string? Statistical { get; private init; }

    /// <summary>The text or a file it includes holds a BSIM3 card written <c>LEVEL=8</c>. The mode the other included files are
    /// read in takes that level for BSIM4, silently.</summary>
    public bool Bsim3 { get; private init; }

    /// <summary>The text or a file it includes uses a temperature word (<c>T_ABS</c>, <c>T_REL_GLOBAL</c>, <c>TEMP</c> as a value) that
    /// ngspice reads only in the compatibility mode a BSIM3 card turns off.</summary>
    public bool NeedsMode { get; private init; }

    /// <param name="block">Take the definition of this name alone.</param>
    public static SpiceFileText Read(string path, string? block)
    {
        string text = File.ReadAllText(path);
        var kept = new StringBuilder();
        var defines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool dropped = false;
        int subckt = 0, frame = 0;
        bool control = false;
        string name = "";
        var body = new StringBuilder();

        foreach (string statement in Statements(text))
        {
            string first = statement.TrimStart();
            if (first.Length == 0 || first[0] == '*')
            {
                if (subckt > 0) body.AppendLine(statement);
                else if (block is null) kept.AppendLine(statement);
                continue;
            }
            var words = first.Split([' ', '\t', '\n', '\r', '('], 3, StringSplitOptions.RemoveEmptyEntries);
            string head = words[0].ToLowerInvariant(), arg = words.Length > 1 ? words[1] : "";

            if (subckt > 0)
            {
                body.AppendLine(statement);
                if (head == ".subckt") subckt++;
                else if (head == ".ends" && --subckt == 0)
                {
                    if (block is null || name.Equals(block, StringComparison.OrdinalIgnoreCase))
                    {
                        kept.Append(body);
                        if (frame == 0) defines.TryAdd("subcircuit " + name, Normalised(body.ToString()));
                    }
                    else dropped = true;
                }
                continue;
            }
            if (control) { control = head != ".endc"; dropped = true; continue; }
            if (head == ".subckt") { subckt = 1; name = arg; body.Clear().AppendLine(statement); continue; }

            bool keep;
            switch (head)
            {
                case ".control": control = true; keep = false; break;
                // `.lib name` opens a section, `.lib file name` includes one
                case ".lib" when words.Length == 2: frame++; keep = block is null; break;
                case ".endl": frame = Math.Max(0, frame - 1); keep = block is null; break;
                case ".include" or ".inc" or ".lib": keep = block is null; break;
                case ".model":
                    keep = block is null || arg.Equals(block, StringComparison.OrdinalIgnoreCase);
                    if (keep && frame == 0) defines.TryAdd("card " + arg, Normalised(statement));
                    break;
                case ".param" or ".params":
                    keep = block is null;
                    if (keep && frame == 0)
                        foreach (Match m in Assignment().Matches(Comments().Replace(statement, ""))) defines.TryAdd("parameter " + m.Groups[1].Value, Normalised(m.Value));
                    break;
                case ".func" or ".global" or ".if" or ".elseif" or ".else" or ".endif": keep = block is null; break;
                default: keep = false; break;
            }
            if (keep) kept.AppendLine(Absolute(statement, head, path));
            else dropped = true;
        }

        string included = dropped ? kept.ToString() : text;
        return new SpiceFileText
        {
            Rewritten = dropped ? included : null, Defines = defines,
            Statistical = First(included, path, [], t => Draws().Match(t) is { Success: true } m ? m.Groups[1].Value : null),
            Bsim3 = First(included, path, [], t => Statements(t).FirstOrDefault(IsBsim3)) is not null,
            NeedsMode = First(included, path, [], t => TemperatureWord().Match(t) is { Success: true } m ? m.Value : null) is not null,
        };
    }

    private static bool IsBsim3(string statement) =>
        MosCard().IsMatch(statement) && LevelEight().IsMatch(statement) && !Bsim4().IsMatch(statement);

    /// <summary>The first thing <paramref name="find"/> finds in <paramref name="text"/> or in a file it includes, at any depth.</summary>
    private static string? First(string text, string path, HashSet<string> seen, Func<string, string?> find)
    {
        text = Comments().Replace(text, "");
        if (find(text) is { } here) return here;
        foreach (string line in text.Split('\n'))
        {
            if (Absolute(line, ".include", path) is not { } full || IncludedFile().Match(full) is not { Success: true } inc
                || inc.Groups[1].Value.ToLowerInvariant() is not (".include" or ".inc" or ".lib")) continue;
            string file = inc.Groups[2].Value.Trim('"', '\'');
            if (Path.IsPathRooted(file) && File.Exists(file) && seen.Add(file) && First(File.ReadAllText(file), file, seen, find) is { } found) return found;
        }
        return null;
    }

    /// <summary>The lines, each with its continuations. A comment between a line and its continuation is part of the statement: taken as
    /// one of its own it carried the continuation away with it.</summary>
    private static IEnumerable<string> Statements(string text)
    {
        var held = new StringBuilder();
        var comments = new List<string>();     // since the held line, which a continuation may yet follow
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r'), start = line.TrimStart();
            if (held.Length > 0 && start.StartsWith('*')) { comments.Add(line); continue; }
            if (held.Length > 0 && start.StartsWith('+'))
            {
                foreach (string c in comments) held.Append('\n').Append(c);
                comments.Clear();
                held.Append('\n').Append(line);
                continue;
            }
            if (held.Length > 0) yield return held.ToString();
            foreach (string c in comments) yield return c;
            held.Clear();
            comments.Clear();
            if (line.Length == 0 || start.StartsWith('*')) yield return line;
            else held.Append(line);
        }
        if (held.Length > 0) yield return held.ToString();
        foreach (string c in comments) yield return c;
    }

    /// <summary>An include written relative to the file, which is no longer beside the text that names it.</summary>
    private static string Absolute(string statement, string head, string path)
    {
        if (head is not (".include" or ".inc" or ".lib")) return statement;
        var m = IncludedFile().Match(statement);
        if (!m.Success) return statement;
        string named = m.Groups[2].Value.Trim('"', '\'');
        if (Path.IsPathRooted(named)) return statement;
        string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path) ?? ".", named));
        return File.Exists(full) ? $"{m.Groups[1].Value} \"{full}\"{statement[(m.Index + m.Length)..]}" : statement;
    }

    private static string Normalised(string s) => Spaces().Replace(Comments().Replace(s, ""), " ").Trim().ToLowerInvariant();

    [GeneratedRegex(@"^\s*\.model\s+\S+\s+[np]mos\b", RegexOptions.IgnoreCase)] private static partial Regex MosCard();
    [GeneratedRegex(@"\blevel[\s+]*=[\s+]*8(\.0*)?(?![\d.])", RegexOptions.IgnoreCase)] private static partial Regex LevelEight();
    [GeneratedRegex(@"\btoxe\b|\bversion[\s+]*=[\s+]*4", RegexOptions.IgnoreCase)] private static partial Regex Bsim4();
    [GeneratedRegex(@"\bt_abs\b|\bt_rel_global\b|\btemp\b(?!\s*=)", RegexOptions.IgnoreCase)] private static partial Regex TemperatureWord();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"([A-Za-z_]\w*)\s*=\s*('[^']*'|\{[^}]*\}|""[^""]*""|\S+)")] private static partial Regex Assignment();
    [GeneratedRegex(@"^\s*(\.\w+)\s+(""[^""]*""|'[^']*'|\S+)")] private static partial Regex IncludedFile();
    [GeneratedRegex(@"\b(agauss|gauss|aunif|unif)\s*\(", RegexOptions.IgnoreCase)] private static partial Regex Draws();
    [GeneratedRegex(@"^\s*\*.*$", RegexOptions.Multiline)] private static partial Regex Comments();
}

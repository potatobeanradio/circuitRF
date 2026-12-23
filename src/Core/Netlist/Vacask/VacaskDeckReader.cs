// Reads a VACASK deck. NOTHING HERE DECIDES WHAT A COMPONENT BECOMES: the deck is written out again, one statement per line,
// in the dialect SpiceNetlistReader reads, and goes on through the reader, translation and drawing every SPICE netlist goes
// through. What is here is what the two dialects say differently: masters instead of leading letters, `ground`, scopes, M for
// mega, each source's parameters, and a port stated by a voltage source and a resistor.
//
// Every instance is written under a made-up name (letter + "crfx" + number), because the SPICE dialect reads a line's kind off
// its name's first letter and does not tell r1 from R1. RestoreNames puts the deck's own names back, in messages too.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist.Spice;

namespace CircuitRF.Core.Netlist.Vacask;

/// <summary>A line of a VACASK deck that was not read, or not whole.</summary>
/// <param name="Cell">The circuit it was left out of, or null when nothing is missing from one.</param>
public sealed record VacaskReadNote(string File, int Line, string Message, string? Cell = null);

/// <summary>A VACASK port whose source also drives a tone: circuitRF's P1Tone. Values are expressions; the phase is a cosine's, in degrees.</summary>
public sealed record VacaskTonePort(string Impedance, string Amplitude, string Frequency, string PhaseDegrees);

/// <summary>A VACASK deck as the SPICE reader takes it, with what is needed to report and name its contents as the deck does.</summary>
public sealed class VacaskDeckText
{
    public required string Text { get; init; }
    /// <summary>Where each line of <see cref="Text"/> comes from, first line first.</summary>
    public required IReadOnlyList<(string File, int Line)> Origins { get; init; }
    /// <summary>The definition to import when the file has no circuit of its own; null when it has one.</summary>
    public string? Top { get; init; }
    public string? Refusal { get; init; }
    public IReadOnlyList<VacaskReadNote> Notes { get; init; } = [];
    /// <summary>The control block's commands, which circuitRF states itself.</summary>
    public IReadOnlyList<string> NotImported { get; init; } = [];
    public IReadOnlyList<string> GlobalNets { get; init; } = [];
    /// <summary>By made-up instance name: why circuitRF has no part for the instance.</summary>
    public IReadOnlyDictionary<string, string> Unknown { get; init; } = new Dictionary<string, string>();
    /// <summary>By made-up instance name.</summary>
    public IReadOnlyDictionary<string, VacaskTonePort> TonePorts { get; init; } = new Dictionary<string, VacaskTonePort>();
    internal IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>();

    private static readonly Regex MadeUp = new(@"[A-Z]crfx\d+", RegexOptions.CultureInvariant);

    /// <summary><paramref name="text"/> with the deck's own instance names in place of the made-up ones.</summary>
    public string RestoreNames(string text) => MadeUp.Replace(text, m => Names.GetValueOrDefault(m.Value, m.Value));
}

public static class VacaskDeckReader
{
    /// <param name="deckCell">What the deck's own circuit is called in a note's <see cref="VacaskReadNote.Cell"/>.</param>
    public static VacaskDeckText Read(string text, string deckCell, string? directory, string file) => new Session(deckCell, directory, file).Run(text);

    // ── what a deck holds ───────────────────────────────────────────────────────────────────────

    private sealed record Setting(string Name, int At);
    private sealed record ModelDef(string Name, string Module, VacaskStatement From, IReadOnlyList<Setting> Settings, string Written);

    private sealed class InstanceDef
    {
        public required string Name;
        public required VacaskStatement From;
        public required IReadOnlyList<string> Nets;
        public string? Master;
        public required IReadOnlyList<Setting> Settings;
        public string Token = "";
        public ModelDef? Model;
        public Definition? Calls;
        /// <summary>The VACASK module it is, or null for a subcircuit call, a behavioural source or an unknown master.</summary>
        public string? Module;
        public bool IsPortResistor;
    }

    /// <summary>One <c>@if</c> … <c>@end</c>: its branches in order, the condition null on <c>@else</c>.</summary>
    private sealed class Choice
    {
        public readonly List<(VacaskStatement? Condition, List<object> Body)> Branches = [];
    }

    /// <summary>A subcircuit, or the deck's own top level.</summary>
    private sealed class Definition(string name, Definition? outer)
    {
        public readonly string Name = name;
        public readonly Definition? Outer = outer;
        public string Written = name;
        public List<string> Ports = [];
        public VacaskStatement? From;
        /// <summary>Statements and <see cref="Choice"/>s, until the conditions are decided.</summary>
        public readonly List<object> Body = [];
        public readonly List<(string Name, VacaskStatement From, int At)> Parameters = [];
        public readonly Dictionary<string, VacaskName> Known = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Definition> Inner = new(StringComparer.Ordinal);
        public readonly Dictionary<string, ModelDef> Models = new(StringComparer.Ordinal);
        public readonly List<InstanceDef> Instances = [];
        public readonly Dictionary<string, string> Nets = new(StringComparer.Ordinal);
        public readonly HashSet<string> NetsTaken = new(StringComparer.OrdinalIgnoreCase) { "0", "gnd" };
        public readonly HashSet<string> InstancesTaken = new(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<Definition> Chain { get { for (var d = this; d is not null; d = d.Outer) yield return d; } }
    }

    private sealed class Session(string deckCell, string? directory, string file)
    {
        private readonly Definition _top = new(deckCell, null);
        private readonly List<Definition> _definitions = [];
        private readonly List<VacaskReadNote> _notes = [];
        private readonly List<string> _notImported = [];
        private readonly List<string> _grounds = [];
        private readonly List<string> _globals = [];
        private readonly List<(string From, string To)> _maps = [];
        private readonly List<string> _portPairs = [];
        private readonly HashSet<string> _open = new(StringComparer.Ordinal);
        private readonly HashSet<string> _written = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _parameterNames = new(StringComparer.Ordinal);
        private readonly HashSet<string> _parametersTaken = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _realByCall = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _unknown = new(StringComparer.Ordinal);
        private readonly Dictionary<string, VacaskTonePort> _tones = new(StringComparer.Ordinal);
        /// <summary>The names circuitRF's own writer lists at the head of its deck: the deck's name, then circuitRF's.</summary>
        private Dictionary<string, string> _ownInstances = [], _ownNets = [];
        private readonly StringBuilder _text = new();
        private readonly List<(string, int)> _origins = [];
        private int _count;
        private bool _statistical;

        // ── the run ─────────────────────────────────────────────────────────────────────────────

        public VacaskDeckText Run(string text)
        {
            ReadOwnNames(text);
            _written.Add(deckCell);
            var at = new Place(_top);
            ReadStatements(VacaskLexer.Read(text, file, titled: true), at, directory);
            if (at.Cell != _top) throw new VacaskReadException(at.Cell.From!.File, at.Cell.From.Line, $"'{at.Cell.Name}' has no 'ends'.");
            if (at.Blocks.Count > 0) throw new VacaskReadException(file, 0, "an '@if' has no '@end'.");

            var all = new List<Definition> { _top };
            all.AddRange(_definitions);
            foreach (var d in all) ReadParameters(d);
            foreach (var d in all) Decide(d, d.Body);
            foreach (var d in all) foreach (var i in d.Instances) Resolve(d, i);
            NameNets(all);
            foreach (var d in all) foreach (var i in d.Instances) NameInstance(d, i);
            FindPorts();

            foreach (var d in all) WriteParameters(d, top: true);
            foreach (var d in _definitions)
            {
                Line(d.From!, $".subckt {d.Written} {string.Join(' ', d.Ports.Select(p => Net(d, p)))}");
                WriteParameters(d, top: false);
                foreach (var i in d.Instances) Write(d, i);
                Line(d.From!, $".ends {d.Written}");
            }
            foreach (var i in _top.Instances) Write(_top, i);
            if (_statistical) _notes.Add(new(file, 1, "Statistical functions were read as their nominal values."));

            var (top, refusal) = TopDefinition();
            return new VacaskDeckText
            {
                Text = _text.ToString(), Origins = _origins, Top = top, Refusal = refusal, Notes = _notes, NotImported = [.. _notImported.Distinct()],
                GlobalNets = _globals.Where(g => !_grounds.Contains(g)).Select(g => Net(_top, g)).ToList(), Names = _names, Unknown = _unknown, TonePorts = _tones,
            };
        }

        private (string? Top, string? Refusal) TopDefinition()
        {
            if (_top.Instances.Count > 0 || _notes.Any(n => n.Cell == deckCell)) return (null, null);
            var called = _definitions.SelectMany(d => d.Instances).Select(i => i.Calls).ToHashSet();
            var roots = _definitions.Where(d => d.Instances.Count > 0 && !called.Contains(d)).ToList();
            return roots.Count switch
            {
                1 => (roots[0].Written, null),
                // a deck that only wraps an include says which file to import instead
                0 => (null, string.Join(" ", _notes.Take(3).Select(n => n.Message).Prepend($"{file} holds no components."))),
                _ => (null, $"{file} defines {roots.Count} separate subcircuits ({string.Join(", ", roots.Select(r => r.Name))}) and no circuit "
                          + "that uses them. Keep one, with the subcircuits it calls, and import that."),
            };
        }

        private void Lost(Definition d, VacaskStatement at, string message) => _notes.Add(new(at.File, at.Line, message, d.Written));
        private void Said(VacaskStatement at, string message) => _notes.Add(new(at.File, at.Line, message));

        private void Line(VacaskStatement from, string text)
        {
            _text.Append(text).Append('\n');
            _origins.Add((from.File, from.Line));
        }

        private static readonly Regex OwnName = new(@"^//\s+(net|instance) (\S+) = ([A-Za-z_]\w*)\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline);

        private void ReadOwnNames(string text)
        {
            int head = text.IndexOf("\n// names (deck = circuitRF):", StringComparison.Ordinal);
            if (head < 0) return;
            foreach (Match m in OwnName.Matches(text[head..].Replace("\r", "")))
                (m.Groups[1].Value == "net" ? _ownNets : _ownInstances).TryAdd(m.Groups[2].Value, m.Groups[3].Value);
        }

        // ── statements ──────────────────────────────────────────────────────────────────────────

        private sealed class Place(Definition top)
        {
            public Definition Cell = top;
            public readonly Stack<Choice> Blocks = new();
            public bool Control;
            public List<object> Into => Blocks.Count > 0 ? Blocks.Peek().Branches[^1].Body : Cell.Body;
        }

        private void ReadStatements(List<VacaskStatement> statements, Place at, string? folder)
        {
            foreach (var s in statements)
            {
                var t = s.Tokens;
                string head = t[0].Kind == VacaskTokenKind.Name ? t[0].Text : "";
                if (at.Control)
                {
                    if (head == "endc") at.Control = false;
                    else ReadControl(s, head);
                    continue;
                }
                switch (head)
                {
                    case "control": at.Control = true; break;
                    case "embed": break;
                    case "load": ReadLoad(s); break;
                    case "ground": _grounds.AddRange(NamesOf(t, 1)); break;
                    case "global": _globals.AddRange(NamesOf(t, 1)); break;
                    case "include": Include(s, at, folder); break;
                    case "subckt":
                    {
                        if (t.Count < 2) throw new VacaskReadException(s.File, s.Line, "'subckt' names nothing.");
                        var d = new Definition(t[1].Text, at.Cell == _top ? null : at.Cell) { From = s, Ports = NamesOf(t, 2) };
                        d.Written = Unique(_written, Safe(d.Name), at.Cell == _top ? null : at.Cell.Written);
                        (at.Cell == _top ? _top : at.Cell).Inner[d.Name] = d;
                        _definitions.Add(d);
                        _enclosing.Push(at.Cell);
                        at.Cell = d;
                        break;
                    }
                    case "ends":
                        if (at.Cell == _top) throw new VacaskReadException(s.File, s.Line, "'ends' closes nothing.");
                        at.Cell = _enclosing.Pop();
                        break;
                    case "@if":
                    {
                        var choice = new Choice();
                        at.Into.Add(choice);
                        choice.Branches.Add((s, []));
                        at.Blocks.Push(choice);
                        break;
                    }
                    case "@elseif": case "@else": case "@end":
                        if (at.Blocks.Count == 0) throw new VacaskReadException(s.File, s.Line, $"'{head}' has no '@if'.");
                        if (head == "@end") at.Blocks.Pop();
                        else at.Blocks.Peek().Branches.Add((head == "@else" ? null : s, []));
                        break;
                    default: at.Into.Add(s); break;
                }
            }
        }

        private readonly Stack<Definition> _enclosing = new();

        private static List<string> NamesOf(IReadOnlyList<VacaskToken> t, int from) =>
            [.. t.Skip(from).Where(x => x.Kind is VacaskTokenKind.Name or VacaskTokenKind.Number).Select(x => x.Text)];

        private void ReadLoad(VacaskStatement s)
        {
            // map=["from", "to", …]: a module under another name
            var words = s.Tokens.Skip(2).Where(x => x.Kind == VacaskTokenKind.String).Select(x => x.Text).ToList();
            for (int i = 0; i + 1 < words.Count; i += 2) _maps.Add((words[i], words[i + 1]));
        }

        private void Include(VacaskStatement s, Place at, string? folder)
        {
            var t = s.Tokens;
            string name = t.Count > 1 && t[1].Kind == VacaskTokenKind.String ? t[1].Text : "";
            string? Option(string key)
            {
                for (int i = 2; i + 2 < t.Count; i++) if (t[i].IsName(key) && t[i + 1].Is("=")) return t[i + 2].Text;
                return null;
            }
            if (Option("lang") is not null)
            {
                Said(s, $"'{name}' is included in another language, so nothing in it was read. Import it on its own.");
                return;
            }
            string path = Path.IsPathRooted(name) || folder is null ? name : Path.Combine(folder, name);
            if (name.Length == 0 || (folder is null && !Path.IsPathRooted(name)) || !File.Exists(path)) { Said(s, $"'{name}' was not found, so nothing in it was read."); return; }
            path = Path.GetFullPath(path);
            string? section = Option("section");
            string key2 = path + "\n" + section;
            if (!_open.Add(key2)) { Said(s, $"'{name}' includes itself; read once."); return; }
            try
            {
                var inside = VacaskLexer.Read(File.ReadAllText(path), Path.GetFileName(path), titled: false);
                if (section is not null)
                {
                    int from = inside.FindIndex(x => x.Tokens[0].IsName("section") && x.Tokens.Count > 1 && x.Tokens[1].Text == section);
                    if (from < 0) { Said(s, $"'{name}' has no section '{section}'."); return; }
                    int to = inside.FindIndex(from, x => x.Tokens[0].IsName("endsection"));
                    inside = inside[(from + 1)..(to < 0 ? inside.Count : to)];
                }
                else if (inside.Any(x => x.Tokens[0].IsName("section"))) { Said(s, $"'{name}' is in sections and the include names none, so nothing in it was read."); return; }
                ReadStatements(inside, at, Path.GetDirectoryName(path));
            }
            finally { _open.Remove(key2); }
        }

        private void ReadControl(VacaskStatement s, string head)
        {
            var t = s.Tokens;
            switch (head)
            {
                case "analysis" when t.Count > 2:
                    _notImported.Add($"analysis {t[1].Text} {t[2].Text}");
                    if (t[2].Text == "acsp" && _portPairs.Count == 0)
                        for (int i = 3; i + 2 < t.Count; i++)
                            if (t[i].IsName("ports") && t[i + 1].Is("="))
                                for (int j = i + 2; j < t.Count && !t[j].Is("]"); j++)
                                    if (t[j].Kind == VacaskTokenKind.String) _portPairs.Add(t[j].Text);
                    break;
                case "options":
                    foreach (var x in Settings(s, 1).Where(x => x.Name is "temp" or "scale"))
                    {
                        // 27 °C is the dialect's own default and circuitRF's to a fraction of a degree
                        double v = t[x.At].Is("-") && x.At + 1 < t.Count ? -t[x.At + 1].Value : t[x.At].Value;
                        if (x.Name == "temp" ? Math.Abs(v - 27) > 0.5 : v != 1)
                            Said(s, $"The deck sets {x.Name}={v.ToString("R", CultureInfo.InvariantCulture)}, which was not carried over{(x.Name == "temp" ? ": set the temperature in circuitRF" : "")}.");
                    }
                    _notImported.Add("options");
                    break;
                case "var":
                    // a circuit variable is a parameter every expression can read
                    foreach (var x in Settings(s, 1)) if (_top.Parameters.All(p => p.Name != x.Name)) _top.Parameters.Add((x.Name, s, x.At));
                    break;
                case "sweep" or "alter" or "elaborate": _notImported.Add(head); break;
            }
        }

        /// <summary>The <c>name=value</c> pairs from <paramref name="from"/> on, whatever each value is; brackets around the list
        /// carry nothing. A value is not read here, only stepped over.</summary>
        private static List<Setting> Settings(VacaskStatement s, int from)
        {
            var list = new List<Setting>();
            int depth = 0;
            for (int i = from; i < s.Tokens.Count; i++)
            {
                var t = s.Tokens[i];
                if (t.Is("(") || t.Is("[") || t.Is("{")) depth++;
                else if (t.Is(")") || t.Is("]") || t.Is("}")) depth--;
                if (t.Kind != VacaskTokenKind.Name || i + 2 >= s.Tokens.Count || !s.Tokens[i + 1].Is("=")) continue;
                if (depth == 0 || (depth == 1 && s.Tokens[from].Is("("))) list.Add(new Setting(t.Text, i + 2));
            }
            return list;
        }

        // ── parameters and conditions ───────────────────────────────────────────────────────────

        /// <summary>circuitRF's spelling of a parameter's name, the same wherever the file writes it.</summary>
        private string ParameterName(string name)
        {
            if (_parameterNames.TryGetValue(name, out var have)) return have;
            string s = Safe(name.TrimStart('$'));
            if (s is "pi" or "e" or "j" or "All" or "freq" or "if" || s.Equals("temp", StringComparison.OrdinalIgnoreCase)
                || s.Equals("time", StringComparison.OrdinalIgnoreCase) || s.Equals("temper", StringComparison.OrdinalIgnoreCase)) s += "_p";
            return _parameterNames[name] = Unique(_parametersTaken, s, null);
        }

        private void ReadParameters(Definition d)
        {
            foreach (var s in d.Body.OfType<VacaskStatement>().Where(s => s.Tokens[0].IsName("parameters")).ToList())
                foreach (var x in Settings(s, 1)) d.Parameters.Add((x.Name, s, x.At));
            foreach (var (name, from, at) in d.Parameters)
            {
                var t = from.Tokens;
                bool alone = at + 1 >= t.Count || t[at + 1].Kind == VacaskTokenKind.Name;
                d.Known[name] = new VacaskName(ParameterName(name), alone && t[at].IsInteger, alone && t[at].Kind == VacaskTokenKind.String ? t[at].Text : null);
            }
        }

        private void WriteParameters(Definition d, bool top)
        {
            if (top != (d == _top)) return;
            foreach (var (name, from, at) in d.Parameters)
            {
                if (d.Known[name].String is not null) continue;
                try { Line(from, $".param {ParameterName(name)}={{{Value(d, from, at)}}}"); }
                catch (VacaskUnreadException ex) { Said(from, $"The parameter '{name}' was not read: {ex.Message}."); }
            }
        }

        /// <summary>Where a name used in <paramref name="d"/> is looked for, nearest first.</summary>
        private IEnumerable<Definition> Scopes(Definition d) => d.Chain.Append(_top).Distinct();

        private VacaskName? Find(Definition d, string name)
        {
            foreach (var c in Scopes(d))
                if (c.Known.TryGetValue(name, out var v)) return v with { IsInteger = v.IsInteger && !_realByCall.Contains(name) };
            return null;
        }

        private string Value(Definition d, VacaskStatement s, int at)
        {
            var e = new VacaskExpression(s.Tokens, at, n => Find(d, n));
            var (text, _, str) = e.Read();
            _statistical |= e.ReadStatistical;
            return str is null ? text : throw new VacaskUnreadException(VacaskImportDiagnostics.TextNotNumber(str));
        }

        /// <summary>A value at the parameters' own defaults, or null when it has none.</summary>
        private double? Evaluate(Definition d, string expression)
        {
            try
            {
                var v = new Evaluator().Eval(expression, ScopeOf(d));
                return v.Kind == ValueKind.Real ? v.AsReal() : v.Kind == ValueKind.Bool ? (v.AsBool() ? 1 : 0) : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }

        private readonly Dictionary<Definition, Scope> _scopes = [];

        private Scope ScopeOf(Definition d)
        {
            if (_scopes.TryGetValue(d, out var have)) return have;
            var scope = new Scope("vacask");
            scope.Bind(SpiceExpression.TemperatureIdentifier, "27");
            foreach (var c in Scopes(d).Reverse())
                foreach (var (name, from, at) in c.Parameters)
                    if (c.Known[name].String is null)
                        try { scope.Bind(ParameterName(name), Value(c, from, at)); }
                        catch (VacaskUnreadException) { }
            return _scopes[d] = scope;
        }

        /// <summary>Takes each condition's branch at the parameters' defaults, and reads the models and instances that leaves.</summary>
        private void Decide(Definition d, List<object> body)
        {
            foreach (object o in body)
            {
                if (o is VacaskStatement s) { ReadPart(d, s); continue; }
                foreach (var (condition, inside) in ((Choice)o).Branches)
                {
                    if (condition is not null)
                    {
                        double? holds = null;
                        string why = "it could not be evaluated";
                        try { holds = Evaluate(d, new VacaskExpression(condition.Tokens, 1, n => Find(d, n)).ReadCondition()); }
                        catch (VacaskUnreadException ex) { why = ex.Message; }
                        if (holds is null) { Lost(d, condition, $"The condition was not read ({why}), so nothing between it and its '@end' was imported."); break; }
                        foreach (string own in d.Parameters.Select(p => p.Name).Where(n => condition.Tokens.Any(t => t.IsName(n))))
                            _decidedBy.Add((condition, own));
                        if (holds == 0) continue;
                    }
                    Decide(d, inside);
                    break;
                }
            }
        }

        private readonly List<(VacaskStatement At, string Parameter)> _decidedBy = [];

        // ── models and instances ────────────────────────────────────────────────────────────────

        private void ReadPart(Definition d, VacaskStatement s)
        {
            var t = s.Tokens;
            if (t[0].IsName("parameters")) return;
            if (t[0].IsName("model"))
            {
                if (t.Count < 3) { Said(s, "The model names no device; not read."); return; }
                d.Models[t[1].Text] = new ModelDef(t[1].Text, ModuleOf(t[2].Text), s, Settings(s, 3), Unique(_written, Safe(t[1].Text), d == _top ? null : d.Written));
                return;
            }
            if (t[0].Kind != VacaskTokenKind.Name) { Lost(d, s, $"Not read: {Shown(t)}"); return; }

            // name (nets) master k=v …: the brackets are the dialect's own requirement, and no master is a behavioural source
            if (t.Count < 3 || !t[1].Is("(")) { Lost(d, s, $"Not read: {Shown(t)}"); return; }
            int close = 2;
            while (close < t.Count && !t[close].Is(")")) close++;
            var nets = NamesOf([.. t.Take(close)], 2);
            int i = close + 1;
            string? master = null;
            if (i < t.Count && t[i].Kind == VacaskTokenKind.Name && !(i + 1 < t.Count && t[i + 1].Is("="))) master = t[i++].Text;
            var settings = Settings(s, i);
            if (master is null && !settings.Any(x => x.Name is "v" or "potential" or "i" or "flow" or "expr")) { Lost(d, s, $"Not read: {Shown(t)}"); return; }
            d.Instances.Add(new InstanceDef { Name = t[0].Text, From = s, Nets = nets, Master = master, Settings = settings });
        }

        private static string Shown(IReadOnlyList<VacaskToken> t)
        {
            string s = string.Join(' ', t.Take(12).Select(x => x.Text));
            return s.Length > 70 ? s[..70] + "…" : s;
        }

        /// <summary>The module a name stands for, where a <c>load</c> gave it another.</summary>
        private string ModuleOf(string name)
        {
            foreach (var (from, to) in _maps)
            {
                if (!to.Contains('*')) { if (to == name && from != "*") return from; continue; }
                string[] ends = to.Split('*', 2);
                if (name.Length > ends[0].Length + ends[1].Length && name.StartsWith(ends[0], StringComparison.Ordinal) && name.EndsWith(ends[1], StringComparison.Ordinal))
                    return name[ends[0].Length..^ends[1].Length];
            }
            return name;
        }

        private void Resolve(Definition d, InstanceDef i)
        {
            if (i.Master is not { } master) return;
            foreach (var c in Scopes(d))
            {
                if (c.Models.TryGetValue(master, out i.Model)) { i.Module = i.Model.Module; return; }
                if (!c.Inner.TryGetValue(master, out i.Calls)) continue;
                foreach (var x in i.Settings)
                {
                    bool alone = x.At + 1 >= i.From.Tokens.Count || i.From.Tokens[x.At + 1].Kind == VacaskTokenKind.Name;
                    if (!(alone && i.From.Tokens[x.At].IsInteger)) _realByCall.Add(x.Name);
                }
                return;
            }
            if (Letter(ModuleOf(master)) is not null) i.Module = ModuleOf(master);
        }

        /// <summary>The SPICE letter a module is written under, or null for one circuitRF has nothing for.</summary>
        private static char? Letter(string module) => module switch
        {
            "resistor" or "sp_resistor" => 'R', "capacitor" or "sp_capacitor" => 'C', "inductor" or "sp_inductor" => 'L',
            "vsource" => 'V', "isource" => 'I', "vcvs" => 'E', "vccs" => 'G', "cccs" => 'F', "ccvs" => 'H', "mutual" => 'K', "tline_ideal" => 'T',
            _ => Card(module)?.Letter,
        };

        /// <summary>A device model's SPICE letter, its card types for <c>type</c> 1 and −1, and its LEVEL.</summary>
        private static (char Letter, string N, string P, int? Level)? Card(string module) => module switch
        {
            "diode" or "sp_diode" => ('D', "D", "D", null),
            "sp_bjt" => ('Q', "NPN", "PNP", null),
            "sp_jfet1" => ('J', "NJF", "PJF", null),
            "sp_jfet2" => ('J', "NJF", "PJF", 2),
            "sp_mes1" => ('J', "NMF", "PMF", null),
            "sp_mos1" => ('M', "NMOS", "PMOS", 1),
            "sp_mos2" => ('M', "NMOS", "PMOS", 2),
            "sp_mos3" => ('M', "NMOS", "PMOS", 3),
            "sp_mos6" => ('M', "NMOS", "PMOS", 6),
            "sp_mos9" => ('M', "NMOS", "PMOS", 9),
            "sp_bsim3v3" => ('M', "NMOS", "PMOS", 8),
            "sp_bsim4v8" => ('M', "NMOS", "PMOS", 14),
            "sp_vdmos" => ('M', "VDMOS", "VDMOS pchan", null),
            _ => null,
        };

        // ── names ───────────────────────────────────────────────────────────────────────────────

        private static string Safe(string name)
        {
            var s = new StringBuilder();
            foreach (char c in name) s.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
            if (s.Length == 0) s.Append('_');
            return s.ToString();
        }

        private static string Unique(HashSet<string> taken, string name, string? inside)
        {
            if (taken.Add(name)) return name;
            if (inside is not null && taken.Add(name = $"{inside}_{name}")) return name;
            string tried = name;
            for (int k = 2; !taken.Add(tried); k++) tried = $"{name}_{k}";
            return tried;
        }

        private void NameNets(List<Definition> all)
        {
            // 0 is ground until the deck says which nets are; then only those are
            if (_grounds.Count == 0) _grounds.Add("0");
            foreach (string g in _globals.Where(g => !_grounds.Contains(g)))
                foreach (var d in all) NameNet(d, g);
            foreach (var d in all)
            {
                foreach (string p in d.Ports) NameNet(d, p);
                foreach (var i in d.Instances) foreach (string n in i.Nets) NameNet(d, n);
            }
        }

        private void NameNet(Definition d, string net)
        {
            if (d.Nets.ContainsKey(net)) return;
            if (_grounds.Contains(net)) { d.Nets[net] = "0"; return; }
            string s = Safe(d == _top ? _ownNets.GetValueOrDefault(net, net) : net);
            if (s == "0") s = "n0";
            if (s.ToLowerInvariant() is "gnd" or "temp" or "temper" or "time") s += "_n";
            string named = d.Nets[net] = Unique(d.NetsTaken, s, null);
            if (named != net && !(d == _top && _ownNets.ContainsKey(net)))
                _notes.Add(new(file, 0, $"The net '{net}'{(d == _top ? "" : $" of '{d.Name}'")} is called '{named}'"
                                      + (net is "0" ? ": this deck's ground is another net."
                                         : d.Nets.Keys.FirstOrDefault(o => o != net && o.Equals(net, StringComparison.OrdinalIgnoreCase)) is { } other ? $": '{other}' is another net." : ".")));
        }

        private string Net(Definition d, string net)
        {
            if (!d.Nets.ContainsKey(net)) NameNet(d, net);
            return d.Nets[net];
        }

        private void NameInstance(Definition d, InstanceDef i)
        {
            char letter = i.Calls is not null ? 'X' : i.Master is null ? 'B' : i.Module is { } m ? Letter(m) ?? 'X' : 'X';
            i.Token = $"{letter}crfx{++_count}";
            _names[i.Token] = Unique(d.InstancesTaken, Safe(d == _top ? _ownInstances.GetValueOrDefault(i.Name, i.Name) : i.Name), null);
        }

        // ── S-parameter ports ───────────────────────────────────────────────────────────────────

        private readonly Dictionary<InstanceDef, (int Number, InstanceDef Resistor, string Far)> _ports = [];

        /// <summary>An S-parameter analysis names a voltage source and a resistor per port. In series with nothing else on the net
        /// between them, the two are circuitRF's Term.</summary>
        private void FindPorts()
        {
            for (int k = 0; k + 1 < _portPairs.Count; k += 2)
            {
                var v = _top.Instances.FirstOrDefault(i => i.Name == _portPairs[k]);
                var r = _top.Instances.FirstOrDefault(i => i.Name == _portPairs[k + 1]);
                int number = k / 2 + 1;
                if (v is not { Module: "vsource", Nets.Count: 2 } || r is not { Module: "resistor" or "sp_resistor", Nets.Count: 2 })
                {
                    _notes.Add(new(file, 0, $"Port {number} ('{_portPairs[k]}', '{_portPairs[k + 1]}') is not a voltage source and a resistor at the top level, so no Term was placed for it."));
                    continue;
                }
                string drive = v.Nets[0];
                int uses = _top.Instances.Sum(i => i.Nets.Count(n => n == drive) + (i.Master is null ? i.From.Tokens.Skip(1 + i.Nets.Count).Count(t => t.Text == drive && !i.Nets.Contains(drive)) : 0));
                // something reads the port's source by name: its current, which a Term has nowhere to give
                bool read = _top.Instances.Any(i => i.From.Tokens.Skip(1).Any(t => t.Text == v.Name && t.Kind != VacaskTokenKind.Number) && i != v && !i.Nets.Contains(v.Name));
                if (read || uses != 2 || !r.Nets.Contains(drive) || r.Nets[0] == r.Nets[1])
                {
                    _notes.Add(new(file, 0, $"Port {number}: '{v.Name}' and '{r.Name}' do more than form a port, so they stay a source and a resistor. Add a Term for an S-parameter run."));
                    continue;
                }
                r.IsPortResistor = true;
                _ports[v] = (number, r, r.Nets[0] == drive ? r.Nets[1] : r.Nets[0]);
            }
        }

        // ── writing ─────────────────────────────────────────────────────────────────────────────

        /// <summary>One instance's parameters: its model's, then its own over them. Asked for by name, so what nobody asked for is known.</summary>
        private sealed class Given(Session session, Definition d, InstanceDef i, bool withModel)
        {
            private readonly HashSet<string> _asked = new(StringComparer.Ordinal);

            private IEnumerable<(string Name, VacaskStatement From, int At)> All =>
                i.Settings.Select(x => (x.Name, i.From, x.At)).Concat(withModel && i.Model is { } m ? m.Settings.Select(x => (x.Name, m.From, x.At)) : []);

            public (VacaskStatement From, int At)? At(string name)
            {
                _asked.Add(name);
                foreach (var x in All) if (x.Name == name) return (x.From, x.At);
                return null;
            }
            public string? Text(params string[] names)
            {
                string? found = null;
                foreach (string n in names) if (At(n) is { } at) found ??= session.Value(d, at.From, at.At);
                return found;
            }
            public string Or(string name, string otherwise) => Text(name) ?? otherwise;
            public string? Word(string name) => At(name) is { } at ? at.From.Tokens[at.At].Text : null;
            public void Ignore(params string[] names) { foreach (string n in names) _asked.Add(n); }
            public List<string> Unasked => [.. All.Select(x => x.Name).Where(n => !_asked.Contains(n)).Distinct()];
        }

        private void Write(Definition d, InstanceDef i)
        {
            if (i.IsPortResistor) return;
            int before = _text.Length, lines = _origins.Count;
            try
            {
                if (i.Master is null) WriteBehavioural(d, i);
                else if (i.Calls is { } called) WriteCall(d, i, called);
                else if (i.Module is { } module && Letter(module) is { } letter) WriteDevice(d, i, module, letter);
                else throw new VacaskUnreadException(i.Module is { } m ? VacaskImportDiagnostics.NoPart(m) : VacaskImportDiagnostics.Undefined(i.Master));
            }
            catch (VacaskUnreadException ex)
            {
                // written again as a call to a definition nothing has, which is drawn as a placeholder on the same nets
                _text.Length = before;
                _origins.RemoveRange(lines, _origins.Count - lines);
                string name = _names[i.Token];
                i.Token = 'X' + i.Token[1..];
                _names[i.Token] = name;
                _unknown[i.Token] = char.ToUpperInvariant(ex.Message[0]) + ex.Message[1..] + ".";
                var shown = new List<string>();
                foreach (var x in i.Settings)
                    try { shown.Add($"{ParameterName(x.Name)}={{{Value(d, i.From, x.At)}}}"); }
                    catch (VacaskUnreadException) { }
                string type = i.Model is { } model ? Letter(model.Module) is null ? model.Module : model.Name : i.Master ?? "behavioural_source";
                if (!_placeholders.TryGetValue(type, out var placeholder)) placeholder = _placeholders[type] = Unique(_written, Safe(type), null);
                Line(i.From, $"{i.Token} {Joined(d, i)} {placeholder} params: {string.Join(' ', shown)}");
            }
        }

        private readonly Dictionary<string, string> _placeholders = new(StringComparer.Ordinal);

        private string Joined(Definition d, InstanceDef i) => string.Join(' ', i.Nets.Select(n => Net(d, n)));

        private void Leftover(InstanceDef i, Given g)
        {
            if (g.Unasked is { Count: > 0 } left)
                Said(i.From, $"'{_names[i.Token]}' sets {string.Join(", ", left)}, which was not carried over.");
        }

        private void WriteCall(Definition d, InstanceDef i, Definition called)
        {
            if (i.Nets.Count > called.Ports.Count) throw new VacaskUnreadException(VacaskImportDiagnostics.CallNets(i.Nets.Count, called.Name, called.Ports.Count));
            var nets = i.Nets.Select(n => Net(d, n)).ToList();
            while (nets.Count < called.Ports.Count) nets.Add(Unique(d.NetsTaken, $"{_names[i.Token]}_{Safe(called.Ports[nets.Count])}", null));
            var settings = i.Settings.Select(x => $"{ParameterName(x.Name)}={{{Value(d, i.From, x.At)}}}");
            foreach (var x in i.Settings)
                if (_decidedBy.Where(c => c.Parameter == x.Name && called.Parameters.Any(p => p.Name == x.Name)).Select(c => c.At).FirstOrDefault() is { } decided)
                    Said(i.From, $"'{_names[i.Token]}' sets {x.Name}, which the '@if' at line {decided.Line} of '{called.Name}' depends on. The branch imported is the one its default takes.");
            Line(i.From, $"{i.Token} {string.Join(' ', nets)} {called.Written} params: {string.Join(' ', settings)}");
        }

        private static string Times(string? m, string value) => m is null or "1" ? value : value is "0" ? "0" : $"({m})*({value})";

        private void WriteDevice(Definition d, InstanceDef i, string module, char letter)
        {
            string nets = Joined(d, i);
            void Count(params int[] allowed)
            {
                if (!allowed.Contains(i.Nets.Count)) throw new VacaskUnreadException(VacaskImportDiagnostics.DeviceNets(i.Nets.Count, module, string.Join(" or ", allowed)));
            }
            if (Card(module) is { } card) { WriteCard(d, i, module, card); return; }

            var g = new Given(this, d, i, withModel: true);
            string? m = g.Text("$mfactor");
            switch (letter)
            {
                case 'R' or 'C' or 'L':
                {
                    Count(2);
                    var (names, otherwise) = letter switch
                    {
                        'R' => (new[] { "r", "resistance" }, "1"), 'C' => (["c", "capacitance"], "1e-12"), _ => (["l", "inductance"], "1e-6"),
                    };
                    string? value = g.Text(names);
                    var extra = new StringBuilder();
                    if (m is not null) extra.Append($" m={{{m}}}");
                    foreach (string t in letter == 'L' ? [] : new[] { "tc1", "tc2", "temp", "dtemp" })
                        if (g.Text(t) is { } v) extra.Append($" {t}={{{v}}}");
                    if (letter == 'R' && g.Text("noisy") is { } noisy) extra.Append($" noisy={noisy}");
                    if (value is null && module.StartsWith("sp_", StringComparison.Ordinal))
                    {
                        if (i.Model is null || letter == 'L') throw new VacaskUnreadException(VacaskImportDiagnostics.NoValue());
                        // a value worked out from the model's sheet values and the part's size: SPICE's own model card
                        var size = i.Settings.Where(x => x.Name is "w" or "l").Select(x => $" {x.Name}={{{Value(d, i.From, x.At)}}}");
                        WriteModel(d, i.Model, letter.ToString(), null, []);
                        Line(i.From, $"{i.Token} {nets} {i.Model.Written}{string.Concat(size)}{extra}");
                        return;
                    }
                    if (value is null) Said(i.From, $"'{_names[i.Token]}' states no value; VACASK's default, {otherwise}, was used.");
                    Line(i.From, $"{i.Token} {nets} {{{value ?? otherwise}}}{extra}");
                    break;
                }
                case 'V' or 'I':
                    Count(2);
                    if (WriteSource(d, i, g, letter, letter == 'I' ? m : null)) return;
                    break;
                case 'E' or 'G':
                    Count(4);
                    Line(i.From, $"{i.Token} {nets} {{{Times(letter == 'G' ? m : null, g.Or("gain", "1"))}}}");
                    break;
                case 'F' or 'H':
                    Count(2);
                    if (g.Word("ctlnode") is { } node and not "flow(br)") throw new VacaskUnreadException(VacaskImportDiagnostics.InternalControl(node));
                    Line(i.From, $"{i.Token} {nets} {Sensor(d, g.Word("ctlinst"))} {{{Times(letter == 'F' ? m : null, g.Or("gain", "1"))}}}");
                    break;
                case 'K':
                {
                    string Coil(string key)
                    {
                        string? name = g.Word(key);
                        return d.Instances.FirstOrDefault(x => x.Name == name) is { Module: { } mod } l && Letter(mod) == 'L'
                            ? l.Token : throw new VacaskUnreadException(VacaskImportDiagnostics.CouplesOther(name ?? ""));
                    }
                    Line(i.From, $"{i.Token} {Coil("ind1")} {Coil("ind2")} {{{g.Or("k", "0")}}}");
                    break;
                }
                case 'T':
                {
                    Count(4);
                    string f = g.Or("f", "1000"), nl = g.Or("nl", "1"), delay = g.Text("td") ?? $"({nl})/({f})";
                    Line(i.From, $"{i.Token} {nets} Z0={{{g.Or("z0", "50")}}} TD={{{delay}}}");
                    break;
                }
            }
            Leftover(i, g);
        }

        /// <summary>The token of the voltage source whose current is read.</summary>
        private string Sensor(Definition d, string? name)
        {
            var v = d.Instances.FirstOrDefault(x => x.Name == name);
            if (v is null) throw new VacaskUnreadException(VacaskImportDiagnostics.CurrentNotBeside(name ?? ""));
            if (v.Module != "vsource") throw new VacaskUnreadException(VacaskImportDiagnostics.CurrentNotSource(name ?? ""));
            return v.Token;
        }

        // ── device models ───────────────────────────────────────────────────────────────────────

        private static readonly HashSet<string> InstanceNames = new(StringComparer.Ordinal)
            { "area", "areab", "areac", "pj", "w", "l", "ad", "as", "pd", "ps", "nrd", "nrs", "temp", "dtemp" };

        private readonly HashSet<ModelDef> _cards = [];

        private void WriteCard(Definition d, InstanceDef i, string module, (char Letter, string N, string P, int? Level) card)
        {
            if (i.Model is not { } model) throw new VacaskUnreadException(VacaskImportDiagnostics.NoModel(module));
            var own = new Given(this, d, i, withModel: false);
            var on = new Given(this, d, i, withModel: true);
            var line = new StringBuilder();
            foreach (string p in InstanceNames) if (on.Text(p) is { } v) line.Append($" {p}={{{v}}}");
            if (on.Text("$mfactor") is { } m) line.Append($" m={{{m}}}");

            double sign = 1;
            if (on.At("type") is { } type)
            {
                string t = Value(d, type.From, type.At);
                sign = Evaluate(d, t) is { } v and (1 or -1) ? v : throw new VacaskUnreadException(VacaskImportDiagnostics.Polarity(t));
            }
            WriteModel(d, model, sign > 0 ? card.N : card.P, card.Level, module == "diode" ? [("eg", "1.12"), ("ibv", "1e-10")] : []);
            Line(i.From, $"{i.Token} {Joined(d, i)} {model.Written}{line}");
            foreach (string p in InstanceNames.Append("$mfactor").Append("type")) own.Ignore(p);
            Leftover(i, own);
        }

        /// <summary>A model as the SPICE card with its parameters, once.</summary>
        private void WriteModel(Definition user, ModelDef model, string type, int? level, (string Name, string Value)[] defaults)
        {
            if (!_cards.Add(model)) return;
            // its expressions are read where it is declared
            var d = _definitions.Append(_top).FirstOrDefault(x => x.Models.ContainsValue(model)) ?? user;
            var words = new List<string>();
            if (level is { } n) words.Add("LEVEL=" + n.ToString(CultureInfo.InvariantCulture));
            foreach (var x in model.Settings)
            {
                if (x.Name is "type" or "$mfactor" or "level" || (InstanceNames.Contains(x.Name) && type is not ("R" or "C"))) continue;
                string v = Value(d, model.From, x.At);
                // circuitRF's writer states "no oxide" as one a million metres thick, the model having no way to say it
                if (x.Name == "tox" && Evaluate(d, v) is >= 1e5) continue;
                words.Add($"{(x.Name.StartsWith("model_", StringComparison.Ordinal) ? x.Name[6..] : x.Name)}={{{v}}}");
            }
            words.AddRange(defaults.Where(k => model.Settings.All(x => x.Name != k.Name)).Select(k => $"{k.Name}={k.Value}"));
            Line(model.From, $".model {model.Written} {type} {string.Join(' ', words)}");
        }

        // ── sources ─────────────────────────────────────────────────────────────────────────────

        private const string Time = SpiceExpression.TimeIdentifier;

        /// <summary>True when the source was written with nothing left to report.</summary>
        private bool WriteSource(Definition d, InstanceDef i, Given g, char letter, string? m)
        {
            string S(string v) => Times(m, v);
            string G(string name, string otherwise) => g.Or(name, otherwise);
            bool Zero(string v) => Evaluate(d, v) == 0;
            string nets = Joined(d, i), type = g.Word("type") ?? "dc", delay = G("delay", "0");
            string? mag = g.Text("mag"), phase = g.Text("phase");
            string ac = mag is null ? "" : $" AC {{{S(mag)}}} {{{phase ?? "0"}}}";
            g.Ignore("break", "slopetol", "sloperel", "slopeglob", "spur", "smag", "sphase", "$mfactor");
            foreach (string unused in new[] { "dc", "sinedc", "ampl", "freq", "tdphase", "theta", "modfreq", "modphase", "modindex", "val0", "val1", "rise", "fall",
                                              "width", "period", "td2", "tau1", "tau2", "wave", "offset", "scale", "stretch" })
                g.Ignore(unused);       // a parameter of another waveform does nothing in VACASK either

            if (_ports.TryGetValue(i, out var port))
            {
                string z = new Given(this, d, port.Resistor, withModel: true).Text("r", "resistance") ?? "1";
                nets = $"{Net(d, port.Far)} {Net(d, i.Nets[1])}";
                if (type == "sine" && Zero(G("sinedc", "0")) && Zero(G("theta", "0")) && Zero(delay))
                    _tones[i.Token] = new VacaskTonePort(z, G("ampl", "1"), G("freq", "1000"), $"{Bracket(G("tdphase", "0"))}-90");
                else if (type != "dc")
                    Said(i.From, $"'{_names[i.Token]}' is an S-parameter port, so its \"{type}\" waveform was not carried over.");
                Line(i.From, $"{i.Token} {nets} DC {{{(type == "dc" ? G("dc", "0") : "0")}}} portnum {port.Number} z0 {{{z}}}");
                return false;
            }

            switch (type)
            {
                case "dc": Line(i.From, $"{i.Token} {nets} DC {{{S(G("dc", "0"))}}}{ac}"); return false;
                case "sine" when Zero(delay) || Zero(G("tdphase", "0")):
                    Line(i.From, $"{i.Token} {nets}{ac} SIN({{{S(G("sinedc", "0"))}}} {{{S(G("ampl", "1"))}}} {{{G("freq", "1000")}}} {{{delay}}} {{{G("theta", "0")}}} {{{G("tdphase", "0")}}})");
                    return false;
                case "pulse":
                {
                    string fall = G("fall", "0"), width = G("width", "0"), period = G("period", "0");
                    string head = $"{i.Token} {nets}{ac} PULSE({{{S(G("val0", "0"))}}} {{{S(G("val1", "1"))}}} {{{delay}}} {{{G("rise", "1e-9")}}}";
                    // a fall of zero is no fall at all: the source stays at its top
                    Line(i.From, Evaluate(d, fall) is <= 0 ? head + ")" : $"{head} {{{fall}}} {{{width}}}{(Evaluate(d, period) is <= 0 ? "" : $" {{{period}}}")})");
                    return false;
                }
                case "exp":
                {
                    string td2 = G("td2", "0");
                    string falls = Evaluate(d, td2) is >= 1e29 ? "" : $" {{{(Zero(delay) ? td2 : $"{delay}+{Bracket(td2)}")}}} {{{G("tau2", "0")}}}";
                    Line(i.From, $"{i.Token} {nets}{ac} EXP({{{S(G("val0", "0"))}}} {{{S(G("val1", "1"))}}} {{{delay}}} {{{G("tau1", "0")}}}{falls})");
                    return false;
                }
                case "pwl": WritePoints(d, i, g, nets, ac, m, delay); return false;
                case "fm" when Zero(delay) && Zero(G("tdphase", "0")) && Zero(G("modphase", "0")):
                    Line(i.From, $"{i.Token} {nets}{ac} SFFM({{{S(G("sinedc", "0"))}}} {{{S(G("ampl", "1"))}}} {{{G("freq", "1000")}}} {{{G("modindex", "0.5")}}} {{{G("modfreq", "1000")}}})");
                    return false;
                case "fm" or "am" or "sine":
                {
                    // no SPICE stimulus has a modulating phase, or AM at all, and circuitRF's tone source is at its offset until its
                    // delay where VACASK's is at its starting phase: written as the equation it is
                    string t = Zero(delay) ? Time : $"max({Time}-{Bracket(delay)},0)";
                    string Angle(string f, string ph) => $"2*pi*{Bracket(G(f, "1000"))}*{t}{(Zero(G(ph, "0")) ? "" : $"+{Bracket(G(ph, "0"))}*pi/180")}";
                    string index = Bracket(G("modindex", "0.5")), mod = $"sin({Angle("modfreq", "modphase")})", carrier = Angle("freq", "tdphase");
                    string wave = type switch
                    {
                        "am" => $"sin({carrier})*(1+{index}*{mod})",
                        "fm" => $"sin({carrier}+{index}*{mod})",
                        _ => $"sin({carrier}){(Zero(G("theta", "0")) ? "" : $"*exp(-{Bracket(G("theta", "0"))}*{t})")}",
                    };
                    if (mag is not null && !Zero(mag)) Said(i.From, $"'{_names[i.Token]}' sets mag, which was not carried over.");
                    string token = 'B' + i.Token[1..];
                    _names[token] = _names[i.Token];
                    Line(i.From, $"{token} {nets} {letter}={S($"{(Zero(G("sinedc", "0")) ? "" : Bracket(G("sinedc", "0")) + "+")}{Bracket(G("ampl", "1"))}*{wave}")}");
                    return false;
                }
                default: throw new VacaskUnreadException(VacaskImportDiagnostics.WaveformType(type));
            }
        }

        private static string Bracket(string v) => v.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_') ? v : $"({v})";

        /// <summary>A piecewise-linear source. circuitRF holds its points as numbers, so each is worked out here.</summary>
        private void WritePoints(Definition d, InstanceDef i, Given g, string nets, string ac, string? m, string delay)
        {
            if (g.At("wave") is not { } wave) throw new VacaskUnreadException(VacaskImportDiagnostics.NoPoints());
            var tokens = wave.From.Tokens;
            if (!tokens[wave.At].Is("[")) throw new VacaskUnreadException(VacaskImportDiagnostics.PointsComputed());
            bool fixedAtDefaults = false;
            double Number(string text)
            {
                double v = Evaluate(d, text) ?? throw new VacaskUnreadException(VacaskImportDiagnostics.PointValue(text));
                fixedAtDefaults |= !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) && d.Parameters.Any(p => text.Contains(ParameterName(p.Name), StringComparison.Ordinal));
                return v;
            }
            var values = new List<double>();
            for (int k = wave.At + 1; k < tokens.Count && !tokens[k].Is("]");)
            {
                var e = new VacaskExpression(tokens, k, n => Find(d, n));
                values.Add(Number(e.Read().Text));
                k = e.Position;
                if (k < tokens.Count && (tokens[k].Is(",") || tokens[k].Is(";"))) k++;
                else if (k < tokens.Count && !tokens[k].Is("]")) throw new VacaskUnreadException(VacaskImportDiagnostics.PointsUnread());
            }
            if (values.Count < 4 || values.Count % 2 != 0) throw new VacaskUnreadException(VacaskImportDiagnostics.PointPairs());
            double scale = Number(g.Or("scale", "1")) * Number(m ?? "1"), offset = Number(g.Or("offset", "0")) * Number(m ?? "1");
            double stretch = Number(g.Or("stretch", "1")), late = Number(delay), period = Number(g.Or("period", "0")), shift = Number(g.Or("tdphase", "0"));
            var points = Enumerable.Range(0, values.Count / 2).Select(k => (T: values[2 * k], V: values[2 * k + 1])).ToList();
            if (period > 0)
            {
                if (late != 0 || shift != 0) throw new VacaskUnreadException(VacaskImportDiagnostics.RepeatShifted());
                if (points[0].T > 0)
                {
                    double gap = period - points[^1].T + points[0].T, at0 = points[^1].V + (points[0].V - points[^1].V) * (period - points[^1].T) / gap;
                    points.Insert(0, (0, at0));
                }
                if (points[^1].T < period) points.Add((period, points[0].V));
            }
            string N(double v) => SpiceNumber.Normalise(v);
            string list = string.Join(' ', points.Select(p => $"{N(late + stretch * p.T)} {N(scale * p.V + offset)}"));
            Line(i.From, $"{i.Token} {nets}{ac} PWL({list}){(period > 0 ? " Repeat=yes" : "")}");
            if (fixedAtDefaults) Said(i.From, $"'{_names[i.Token]}' has points that depend on its cell's parameters; they were worked out at the defaults.");
        }

        // ── behavioural sources ─────────────────────────────────────────────────────────────────

        private void WriteBehavioural(Definition d, InstanceDef i)
        {
            if (i.Nets.Count != 2) throw new VacaskUnreadException(VacaskImportDiagnostics.SourceNets(i.Nets.Count));
            if (i.Settings.Any(x => x.Name is "expr" or "declarations" or "evaluation")) throw new VacaskUnreadException(VacaskImportDiagnostics.VerilogA());
            var x = i.Settings.First(s => s.Name is "v" or "potential" or "i" or "flow");
            char kind = x.Name is "v" or "potential" ? 'V' : 'I';
            if (i.Settings.FirstOrDefault(s => s.Name == "discipline") is { } other && !i.From.Tokens.Skip(other.At).Take(2).Any(t => t.Text == "electrical"))
                throw new VacaskUnreadException(VacaskImportDiagnostics.NotElectrical());
            var e = new VacaskExpression(i.From.Tokens, x.At, n => Find(d, n)) { Net = n => Net(d, n), Branch = n => Sensor(d, n) };
            string text = e.Read().Text;
            if (!text.Contains("ddt(", StringComparison.Ordinal)) { Line(i.From, $"{i.Token} {Joined(d, i)} {kind}={text}"); return; }

            // i = I + ddt(Q): circuitRF's device holds the two apart, so each is written on its own
            if (kind == 'V') throw new VacaskUnreadException(VacaskImportDiagnostics.VoltageDerivative());
            var (still, charge) = SplitCharge(text);
            if (still is not null) Line(i.From, $"{i.Token} {Joined(d, i)} I={still}");
            string token = still is null ? i.Token : $"Bcrfx{++_count}";
            if (still is not null) _names[token] = Unique(d.InstancesTaken, _names[i.Token] + "_q", null);
            Line(i.From, $"{token} {Joined(d, i)} I=ddt({charge})");
        }

        /// <summary>A current as its static part and its charge, when it is a sum of terms each wholly one or the other.</summary>
        private static (string? Still, string Charge) SplitCharge(string text)
        {
            var still = new StringBuilder();
            var charge = new StringBuilder();
            void Put(StringBuilder to, bool minus, Expr e) => to.Append(minus ? "-" : to.Length > 0 ? "+" : "").Append(SpiceBehaviouralSource.Print(e));
            static bool Moves(Expr e) => SpiceBehaviouralSource.Print(e).Contains("ddt(", StringComparison.Ordinal);
            static bool Constant(Expr e) => SpiceBehaviouralSource.Print(e) is var s && !s.Contains("V(", StringComparison.Ordinal) && !s.Contains("I(", StringComparison.Ordinal)
                                            && !s.Contains("ddt(", StringComparison.Ordinal) && !SpiceExpression.ReferencesTime(s);
            Expr? Charge(Expr e) => e switch
            {
                CallExpr { Name: "ddt", Args.Length: 1 } c when !Moves(c.Args[0]) => c.Args[0],
                UnaryExpr { Op: "-" } u when Charge(u.Operand) is { } q => new UnaryExpr("-", q),
                BinaryExpr { Op: "*" } b when Constant(b.Left) && Charge(b.Right) is { } q => new BinaryExpr("*", b.Left, q),
                BinaryExpr { Op: "*" } b when Constant(b.Right) && Charge(b.Left) is { } q => new BinaryExpr("*", b.Right, q),
                BinaryExpr { Op: "/" } b when Constant(b.Right) && Charge(b.Left) is { } q => new BinaryExpr("/", q, b.Right),
                _ => null,
            };
            void Walk(Expr e, bool minus)
            {
                if (e is BinaryExpr { Op: "+" or "-" } sum && Moves(sum)) { Walk(sum.Left, minus); Walk(sum.Right, minus ^ sum.Op == "-"); return; }
                if (!Moves(e)) { Put(still, minus, e); return; }
                Put(charge, minus, Charge(e) ?? throw new VacaskUnreadException(VacaskImportDiagnostics.DdtInside()));
            }
            Expr parsed;
            try { parsed = Parser.Parse(text); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { throw new VacaskUnreadException(VacaskImportDiagnostics.Equation()); }
            Walk(parsed, false);
            return (still.Length > 0 ? still.ToString() : null, charge.ToString());
        }
    }
}

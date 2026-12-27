using System.Text;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Netlist.Spice;

/// <summary>
/// Reads a netlist written in the SPICE dialect into the same <see cref="Library"/> of
/// <see cref="Cell"/>s circuitRF's own <c>.cnl</c> produces — so a subcircuit read from one is
/// treated exactly like a cell the user drew.
///
/// <para><b>This reads a FORMAT, not a kit.</b> Nothing here names a supplier, a product, a kit or a
/// model family. It is deliberately not a general-purpose importer either: it reads what a file
/// needs in order to DEFINE A DEVICE, and everything else is reported by file and line and skipped.
/// Analysis directives, plot commands and simulator options are all recognised well enough to be
/// named and passed over — a file full of them must not read as a file full of mysteries.</para>
///
/// <para><b>It is a sibling of <see cref="KitNetlistReader"/>, not an extension of it.</b> That
/// reader takes a different format; what carries across is its SHAPE — an honest note per line it
/// could not use, an explicit set of cells whose definition was only partly read, and no supplier
/// named anywhere. Bending one reader to cover two formats would put two grammars in one state
/// machine and lose exactly those properties.</para>
///
/// <para><b>The distinction that decides what "incomplete" means.</b> A skipped analysis directive
/// does not make a cell incomplete — the circuit is still the one the file wrote. A line of the
/// definition itself that could not be read does, because what is left is a plausible-looking
/// different circuit. An unfamiliar device type is NOT incompleteness either: it is very often a
/// device a provider supplies, and marking it would report the working case as broken.</para>
/// </summary>
public static class SpiceNetlistReader
{
    /// <summary>Nesting limit for inclusion. A cycle is caught by identity; this catches depth.</summary>
    private const int MaxIncludeDepth = 32;

    [ThreadStatic] private static int t_reads;

    /// <summary>
    /// How many reads (<see cref="ReadFile"/> or <see cref="Read"/>) THIS thread has made. A counter,
    /// so a caller that promises to read no circuit — the vendor-library index scans headers only —
    /// can be held to it by a test. Per thread, so tests running in parallel do not see each other.
    /// </summary>
    public static int ReadsOnThisThread => t_reads;

    /// <summary>
    /// Reads a file, optionally reading only one of the <c>.lib</c> SECTIONS it declares.
    ///
    /// <para><b>The default is no section, which is not the same as "all of them".</b> Sections are
    /// ALTERNATIVES, so a whole-file read skips every one of them and records their names — that
    /// pass is exactly how a caller learns what a file offers before asking for one
    /// (<see cref="SpiceNetlistResult.Sections"/>).</para>
    /// </summary>
    /// <param name="distributions">
    /// What a distribution call becomes (<see cref="SpiceDistributions"/>): kept live for text only circuitRF
    /// regenerates, reduced to its nominal for text a user keeps. docs/design/spice-models.md §8.4 records which.
    /// </param>
    public static SpiceNetlistResult ReadFile(string path, string? section = null,
                                              SpiceDistributions distributions = SpiceDistributions.Live)
    {
        t_reads++;
        string full  = Path.GetFullPath(path);
        var    lines = File.ReadAllLines(full);

        var session = new Session(distributions);
        // The root file is registered as open BEFORE it is read, so a file that includes its way
        // back to the top is caught by the same rule as any other cycle. Registering only what
        // inclusion opens would leave the root as the one file that can be entered twice.
        session.MarkOpen(full, Blank(section));
        session.Run(lines, full, Path.GetDirectoryName(full), Blank(section), depth: 0);
        return session.Finish(lines.Length);
    }

    /// <summary>
    /// Reads from text. Inclusion needs a directory to resolve against, so a caller reading from a
    /// string may supply one; without it an inclusion is reported rather than attempted, because
    /// resolving against the process's working directory would make the result depend on where
    /// circuitRF happened to be started.
    /// </summary>
    public static SpiceNetlistResult Read(
        string text, string? sourceDirectory = null, string fileLabel = "<text>", string? section = null,
        SpiceDistributions distributions = SpiceDistributions.Live)
    {
        t_reads++;
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var session = new Session(distributions);
        session.Run(lines, fileLabel, sourceDirectory, Blank(section), depth: 0);
        return session.Finish(lines.Length);
    }

    /// <summary>
    /// brief TRN-6 — reads a flat DECK: the elements outside any subcircuit go into one cell named <paramref name="deckCell"/>
    /// (with no ports) instead of being noted and skipped. This is how circuitRF reads back a deck its own writer
    /// (<see cref="SpiceDeckWriter"/>) wrote, to check that the translation means what the bench means.
    /// </summary>
    public static SpiceNetlistResult ReadDeck(string text, string deckCell, string? sourceDirectory = null, string fileLabel = "<deck>",
                                              SpiceDistributions distributions = SpiceDistributions.Live)
    {
        t_reads++;
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var session = new Session(distributions) { Deck = new Cell(deckCell) };
        session.Run(lines, fileLabel, sourceDirectory, null, depth: 0);
        return session.Finish(lines.Length);
    }

    /// <summary>
    /// A blank section name is NO section, not a section called "". The value arrives from a stored
    /// component parameter and from a combo box, both of which spell "unset" as an empty string, and
    /// a "" that reached <c>Session.Run</c> would report every section as one the file does not
    /// declare and then read nothing at all.
    /// </summary>
    private static string? Blank(string? section)
        => string.IsNullOrWhiteSpace(section) ? null : section.Trim();

    // ─────────────────────────────────────────────────────────────────────────
    //  the reader's state
    // ─────────────────────────────────────────────────────────────────────────

    private sealed class Session(SpiceDistributions distributions)
    {
        /// <summary>What a distribution call in a VALUE becomes. A condition and a device equation always take
        /// the nominal — see <see cref="RewriteNominal"/>.</summary>
        private readonly SpiceDistributions _distributions = distributions;

        private readonly Library                    _library    = new("spice");
        private readonly List<SpiceNetlistNote>     _notes      = [];
        private readonly List<Variable>             _globals    = [];
        private readonly List<UserFunction>         _functions  = [];
        private readonly List<SpiceModelCard>       _cards      = [];

        /// <summary>
        /// The subcircuit a model card was declared inside, by card name. Absent for a card declared
        /// at file level. Read only to say WHERE a redefinition came from.
        /// </summary>
        private readonly Dictionary<string, string>  _cardOwner  = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string>            _incomplete = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<SpiceStatisticalUse>  _statistics = [];
        private readonly List<string>               _filesRead  = [];

        /// <summary>Section names per file, in declaration order. See SpiceNetlistResult.Sections.</summary>
        private readonly Dictionary<string, List<string>> _sections =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string>            _open       = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Open subcircuits, innermost last. The dialect permits nesting.</summary>
        private readonly List<Cell> _cells = [];

        /// <summary>brief TRN-6 — the cell a deck's top-level elements are read into (<see cref="ReadDeck"/>); null otherwise.</summary>
        public Cell? Deck { get; init; }

        /// <summary>
        /// Every parameter whose value is known so far, for evaluating a conditional. Flat by
        /// design: a conditional is nearly always guarded on a top-level constant, and a scope chain
        /// here would imply a resolution order this reader does not otherwise have.
        /// </summary>
        private readonly Scope _conditionScope = new("spice");

        private Cell?  Current   => _cells.Count > 0 ? _cells[^1] : null;
        private string CurrentName => _cells.Count > 0 ? _cells[^1].Name : "";

        public void MarkOpen(string path, string? section) => _open.Add(OpenKey(path, section));

        /// <summary>
        /// What is open: a file AND the section read from it. A corner file's section commonly reads
        /// another section of the SAME file (<c>.lib typical</c> holding <c>.lib 'self.spice' dio</c>),
        /// which is not a cycle — keyed on the file alone it was refused as one, and every card behind
        /// it went unread. Reading the same section of the same file again still is.
        /// </summary>
        private static string OpenKey(string path, string? section)
            => section is null ? path : path + "\n" + section;

        public SpiceNetlistResult Finish(int lastLine)
        {
            if (Current is not null)
                throw new SpiceNetlistException(
                    _filesRead.Count > 0 ? _filesRead[0] : "<text>", lastLine,
                    $"'{CurrentName}' has no '.ends'.");

            // A card may be declared after — or in a different file from — the subcircuit that uses
            // it, so this cannot be done at the element line without making the result depend on
            // read order. See SpicePassiveModelBinding.
            if (Deck is not null)
            {
                ResolveMutuals(Deck, _filesRead.Count > 0 ? _filesRead[0] : "<deck>");
                _library.Cells.Add(Deck);
            }

            SettlePassiveWords();
            foreach (var cell in _library.Cells) SpiceNetCase.Align(cell);
            SpicePassiveModelBinding.Bind(
                _library, _cards,
                note:           m => Note(_filesRead.Count > 0 ? _filesRead[0] : "<text>", 0, m),
                markIncomplete: n => _incomplete.Add(n));

            SpicePassiveModelBinding.AlignSubcircuitParameterCase(_library);

            return new SpiceNetlistResult(
                _library, _notes, _globals, _cards, _incomplete, _statistics, _filesRead)
            {
                Functions = _functions,
                Sections  = [.. _sections.Where(kv => kv.Value.Count > 0)
                                         .Select(kv => new SpiceSectionSet(kv.Key, kv.Value))],
            };
        }

        /// <summary>
        /// Passive lines naming a model card AND stating a positional value, in either order (<c>R1 a b card 1k</c>,
        /// <c>R1 a b 1k card</c>). Which word is a card is only known once every card is read, so the element is added as it
        /// reads best and settled here: a value beside a word that is no passive card is dropped with its note, as is a word
        /// after a value that names none.
        /// </summary>
        private readonly List<(Cell Cell, Instance Added, string Card, bool CardLast, string Extra, string File, int Line)> _passiveWords = [];

        private void SettlePassiveWords()
        {
            foreach (var p in _passiveWords)
            {
                int at = p.Cell.Instances.IndexOf(p.Added);
                if (at < 0) continue;
                bool isCard = _cards.Any(c => c.Name.Equals(p.Card, StringComparison.OrdinalIgnoreCase)
                                              && SpicePassiveModelBinding.Family(c.ModelType) is not null);
                if (isCard == p.CardLast)
                {
                    char letter = char.ToUpperInvariant(p.Added.InstanceName[0]);
                    p.Cell.Instances[at] = isCard
                        ? new Instance(p.Added.InstanceName, p.Card, p.Added.NetBindings, p.Added.Overrides)
                        : new Instance(p.Added.InstanceName, p.Added.Reference, p.Added.NetBindings,
                                       [.. p.Added.Overrides.Where(o => o.Name != letter.ToString())]);
                }
                if (!isCard) Note(p.File, p.Line, $"'{p.Added.InstanceName}' has 1 unexpected extra word(s), ignored: {p.Extra}");
            }
            _passiveWords.Clear();
        }

        // ── the line loop ─────────────────────────────────────────────────────

        public void Run(
            IReadOnlyList<string> lines, string file, string? directory, string? section, int depth)
        {
            _filesRead.Add(file);

            // Conditional frames are per file. A construct opened in one file and closed in another
            // is not something this dialect expresses, and pretending otherwise would let an
            // unbalanced include silently disable the rest of a netlist.
            var conditions = new List<Condition>();

            // Section state. A file read FOR a section skips everything outside it; a file read
            // whole skips every section, because sections are alternatives and choosing one nobody
            // asked for is a guess.
            bool inSomeSection  = false;
            bool inWantedSection = section is null;

            // Whether the section the caller ASKED for was ever found. A request for one the file
            // does not declare otherwise reads nothing at all and reports nothing at all — and a
            // design elaborated with none of its process constants bound is not an error anywhere,
            // just a set of plausible numbers computed from defaults nobody chose.
            bool foundWanted = section is null;

            foreach (var (text, number) in Join(lines))
            {
                string s = StripComment(text).Trim();
                if (s.Length == 0) continue;

                // ── section framing, which outranks everything including conditionals ──
                if (StartsWithWord(s, ".endl"))
                {
                    inSomeSection = false;
                    inWantedSection = section is null;
                    continue;
                }
                if (StartsWithWord(s, ".lib") && Words(s).Count == 2)
                {
                    string named = Unquote(Words(s)[1]);
                    if (section is not null &&
                        named.Equals(section, StringComparison.OrdinalIgnoreCase)) foundWanted = true;

                    // Recorded whether or not this is the section being read. A file read WHOLE skips
                    // every section deliberately, and that is exactly the pass during which circuitRF
                    // needs to learn what the alternatives ARE — so the names are collected here
                    // rather than anywhere downstream of the skip.
                    if (!_sections.TryGetValue(file, out var namesInFile))
                        _sections[file] = namesInFile = [];
                    if (!namesInFile.Contains(named, StringComparer.OrdinalIgnoreCase))
                        namesInFile.Add(named);

                    inSomeSection = true;
                    inWantedSection = section is not null
                                   && named.Equals(section, StringComparison.OrdinalIgnoreCase);
                    if (section is null)
                        Note(file, number,
                             $"section '{named}' is one of several alternatives in this file and none was " +
                             "requested; skipped rather than chosen.");
                    continue;
                }
                if (inSomeSection && !inWantedSection) continue;

                // ── conditionals, which must be tracked even where nothing is being read ──
                if (StartsWithWord(s, ".if") || StartsWithWord(s, ".elseif") ||
                    StartsWithWord(s, ".else") || StartsWithWord(s, ".endif"))
                {
                    HandleConditional(s, file, number, conditions);
                    continue;
                }
                if (conditions.Any(c => !c.Active)) continue;

                Dispatch(s, file, number, directory, depth);
            }

            if (!foundWanted)
            {
                var offered = _sections.TryGetValue(file, out var names) && names.Count > 0
                    ? $" It offers: {string.Join(", ", names)}."
                    : " It declares no sections at all.";
                Note(file, lines.Count,
                     $"section '{section}' was requested and this file does not declare it, so nothing " +
                     $"was read from it.{offered}");
                MarkIncomplete();
            }

            if (conditions.Count > 0)
                Note(file, lines.Count, $"{conditions.Count} unclosed '.if' — the rest of this file was read as though closed.");
        }

        private void Dispatch(string s, string file, int number, string? directory, int depth)
        {
            if (s[0] == '.')
            {
                DispatchDirective(s, file, number, directory, depth);
                return;
            }

            if (Current is null && Deck is not null)
            {
                // brief TRN-6 — a deck read as a deck: its top level is one cell.
                _cells.Add(Deck);
                try { ReadElement(s, file, number); }
                finally { _cells.RemoveAt(_cells.Count - 1); }
                return;
            }

            if (Current is null)
            {
                // An element outside any subcircuit belongs to a test deck, not to a device
                // definition. Named rather than read: reading it would put somebody's testbench into
                // the library as an anonymous cell.
                Note(file, number, $"element '{FirstWord(s)}' is outside any '.subckt'; skipped.");
                return;
            }

            ReadElement(s, file, number);
        }

        private void DispatchDirective(string s, string file, int number, string? directory, int depth)
        {
            var words = Words(s);
            string head = DirectiveHead(s);

            switch (head)
            {
                case ".subckt":
                    ReadSubcktHeader(s, words, file, number);
                    return;

                case ".ends":
                case ".eom":
                    CloseSubckt(words, file, number);
                    return;

                case ".param":
                case ".params":
                case ".parameter":
                    ReadParams(s, file, number);
                    return;

                case ".func":
                case ".function":
                    ReadFunction(s, file, number);
                    return;

                case ".model":
                    ReadModelCard(s, words, file, number);
                    return;

                case ".include":
                case ".inc":
                    ReadInclude(words, file, number, directory, depth, section: null);
                    return;

                case ".lib":
                    // The one-word form was handled as section framing before dispatch, so this can
                    // only be the two-argument form: a file plus the section wanted from it.
                    if (words.Count >= 3) ReadInclude(words, file, number, directory, depth, section: Unquote(words[2]));
                    else Note(file, number, $"'{s}' names no file to read; skipped.");
                    return;
            }

            if (Ignorable.Contains(head))
            {
                Note(file, number, $"'{head}' is a simulator directive, not part of a device definition; skipped.");
                _notes[^1] = _notes[^1] with { Directive = head };
                return;
            }

            Note(file, number, $"unrecognised directive, skipped: {Shorten(s)}");
            MarkIncomplete();
        }

        // ── .subckt / .ends ───────────────────────────────────────────────────

        private void ReadSubcktHeader(string s, List<string> words, string file, int number)
        {
            if (words.Count < 2) throw new SpiceNetlistException(file, number, "'.subckt' names no cell.");

            var cell = new Cell(words[1]);

            // Ports run until the first parameter binding. `params:` is a separator some files write
            // between the two and is not a port.
            var (bare, assignments) = SplitBareAndAssignments(words.Skip(2));
            foreach (string p in bare)
            {
                if (p.Equals("params:", StringComparison.OrdinalIgnoreCase)) continue;
                cell.Ports.Add(p);
            }

            foreach (var (rawName, value) in assignments)
            {
                string name = NormaliseDeclaredName(rawName);
                string expr = Rewrite(value, file, number);
                cell.Parameters.Add(new ParameterDeclaration(name, expr));
                _conditionScope.Bind(name, expr);
            }

            _cells.Add(cell);
        }

        private void CloseSubckt(List<string> words, string file, int number)
        {
            if (Current is null) throw new SpiceNetlistException(file, number, "'.ends' without '.subckt'.");

            // A named '.ends' whose name does not match is REPORTED, not refused.
            //
            // This was a hard error, on the reasoning that the file is not nested the way it appears
            // and every later cell would be attributed wrongly. That reasoning is wrong: '.ends'
            // closes the innermost open subcircuit whatever name follows it — that is the dialect's
            // own rule, and every simulator reads it that way — so the nesting is not in doubt and
            // the name is decoration. Refusing lost an entire model library over one stray suffix,
            // measured whose own '.ends diodevdd_4kv_mod' closes 'diodevdd_4kv'. The
            // kit is wrong; nothing had noticed, because nothing else reads that name either.
            if (words.Count > 1 && !words[1].Equals(CurrentName, StringComparison.OrdinalIgnoreCase))
                Note(file, number,
                     $"'.ends {words[1]}' closes '{CurrentName}', which is a different name. The " +
                     "subcircuit is closed anyway, as the name after '.ends' carries no meaning.");

            ResolveMutuals(Current, file);
            _library.Cells.Add(Current);
            _cells.RemoveAt(_cells.Count - 1);
        }

        /// <summary>
        /// brief TRN-6 — a K line's coupling coefficient as circuitRF's Mutual states it, M = k·√(L1·L2), once the cell is whole:
        /// the inductors may be written after the K line, and resolving at the line would make the result depend on the order.
        /// </summary>
        private void ResolveMutuals(Cell cell, string file)
        {
            for (int i = 0; i < cell.Instances.Count; i++)
            {
                var inst = cell.Instances[i];
                if (inst.Reference != "Mutual" || inst.Overrides.FirstOrDefault(o => o.Name == CouplingParameter) is not { } k) continue;
                string Ind(string key) => (inst.Overrides.FirstOrDefault(o => o.Name == key)?.Expression ?? "").Trim('"');
                string? L(string name) => cell.Instances
                    .FirstOrDefault(x => x.InstanceName.Equals(name, StringComparison.OrdinalIgnoreCase) && x.Reference == "L")?
                    .Overrides.FirstOrDefault(o => o.Name == "L")?.Expression;
                string a = Ind("Inductor1"), b = Ind("Inductor2");
                if (L(a) is not { } la || L(b) is not { } lb)
                {
                    Note(file, 0, $"'{inst.InstanceName}' couples '{a}' and '{b}', which are not both inductors of '{cell.Name}' with a value; skipped.");
                    cell.Instances.RemoveAt(i--);
                    _incomplete.Add(cell.Name);
                    continue;
                }
                // the inductor names as the cell spells them, so the Mutual finds them by its own case-sensitive rule
                string Spelled(string name) => cell.Instances.First(x => x.InstanceName.Equals(name, StringComparison.OrdinalIgnoreCase)).InstanceName;
                cell.Instances[i] = new Instance(inst.InstanceName, "Mutual", [],
                [
                    new ParameterAssignment("Inductor1", $"\"{Spelled(a)}\""),
                    new ParameterAssignment("Inductor2", $"\"{Spelled(b)}\""),
                    new ParameterAssignment("M", $"({k.Expression})*sqrt(({la})*({lb}))"),
                ]);
            }
        }

        /// <summary>The coupling coefficient a K line states, held until <see cref="ResolveMutuals"/> turns it into M.</summary>
        private const string CouplingParameter = "__K";

        // ── .param / .func / .model ───────────────────────────────────────────

        private void ReadParams(string s, string file, int number)
        {
            var (_, assignments) = SplitBareAndAssignments(Words(s).Skip(1));
            if (assignments.Count == 0)
            {
                Note(file, number, $"'.param' binds nothing; skipped: {Shorten(s)}");
                return;
            }

            foreach (var (rawName, value) in assignments)
            {
                // The function form: `.param f(a,b) = expr`. It is a declaration, not a binding, and
                // reading it as one would put a name with brackets in it into the scope.
                if (TryReadFunctionForm(rawName, value, file, number)) continue;

                string name = NormaliseDeclaredName(rawName);
                string expr = Rewrite(value, file, number);
                _conditionScope.Bind(name, expr);

                if (Current is null) { _globals.Add(new Variable(name, expr)); continue; }

                // A '.param' INSIDE a subcircuit is a declaration with a default, not an internal
                // variable — this dialect lets a call site override one, and a kit relies on it: the
                // MIM capacitor states its width and length exactly this way and there is no other
                // way to set them. Read as a variable the geometry is sealed shut, so a placed part
                // has one size forever, which is the whole point of the part gone.
                //
                // The '.subckt' line's own bindings are the more specific statement of the same
                // thing and win; a name declared twice is the file's own contradiction and is said
                // out loud rather than resolved silently.
                if (Current.Parameters.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    Note(file, number,
                         $"'{name}' was already declared on the '.subckt' line of '{CurrentName}'; " +
                         "that declaration is the one kept.");
                    continue;
                }

                Current.Parameters.Add(new ParameterDeclaration(name, expr));
            }
        }

        private void ReadFunction(string s, string file, int number)
        {
            var (bare, assignments) = SplitBareAndAssignments(Words(s).Skip(1));

            // Both spellings occur: `.func f(a,b) = expr` and `.func f(a,b) {expr}`.
            if (assignments.Count == 1 && TryReadFunctionForm(assignments[0].Name, assignments[0].Value, file, number))
                return;
            if (bare.Count >= 2 && TryReadFunctionForm(bare[0], string.Join(' ', bare.Skip(1)), file, number))
                return;

            Note(file, number, $"'.func' could not be read; skipped: {Shorten(s)}");
            MarkIncomplete();
        }

        private bool TryReadFunctionForm(string lhs, string body, string file, int number)
        {
            int open = lhs.IndexOf('(');
            if (open <= 0 || !lhs.EndsWith(')')) return false;

            string name = lhs[..open].Trim();
            var args = lhs[(open + 1)..^1]
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim())
                .ToArray();
            if (args.Length == 0 || !args.All(IsIdentifier) || !IsIdentifier(name)) return false;

            // The body is the file's, not ours — an unreadable one is reported, never approximated.
            try { _functions.Add(new UserFunction(name, args, Rewrite(body, file, number))); }
            catch (Exception ex)
            {
                Note(file, number, $"'{name}' could not be read as a function ({ex.Message}); skipped.");
                MarkIncomplete();
            }
            return true;
        }

        private void ReadModelCard(string s, List<string> words, string file, int number)
        {
            if (words.Count < 2)
            {
                Note(file, number, $"'.model' names nothing; skipped: {Shorten(s)}");
                MarkIncomplete();
                return;
            }

            string name = words[1];

            // The type and its parameter block are read off the RAW text rather than off the word
            // list, because the block's opening bracket is routinely glued to the type — `nmos(...)`
            // — and the tokeniser deliberately keeps a bracketed run whole. Splitting the word on the
            // bracket afterwards would leave the type spelled `nmos(level` on every such card.
            //
            // The brackets themselves are optional in this dialect and carry no meaning: they group
            // nothing, so they are removed rather than parsed.
            int nameAt = s.IndexOf(name, words[0].Length, StringComparison.Ordinal);   // past ".model", which holds a 'd' of its own
            string rest = nameAt < 0 ? "" : s[(nameAt + name.Length)..].Trim();

            // THE BRACKET ONLY OPENS THE PARAMETER BLOCK WHEN IT IS PART OF THE TYPE'S OWN WORD.
            // Searching the whole line for the first '(' is what a bracket-less card gets wrong, and
            // it gets it wrong silently: a kit writes `.model X mdla_va type=+1 … dlq =
            // '5.2202e-08-((1-pre_layout)*0.0)'`, whose first bracket is hundreds of characters into
            // a parameter VALUE. Everything before it then becomes the "type" and the card is left
            // with NO parameters at all — a model reference that resolves to nothing and a parameter
            // set that vanished, neither of which reports itself.
            var parts = Words(rest);
            string head = parts.Count > 0 ? parts[0] : "";

            string type, body;
            int    open = head.IndexOf('(');
            if (open >= 0)
            {
                type = head[..open].Trim();
                body = rest[(rest.IndexOf('(') + 1)..].TrimEnd();
                if (body.EndsWith(')')) body = body[..^1];
            }
            else
            {
                type = parts.Count > 0 ? parts[0] : "";
                body = parts.Count > 1 ? string.Join(' ', parts.Skip(1)) : "";

                // `type (a=1 b=2)` — the bracket detached from the type. The tokeniser keeps a
                // bracketed run whole, so it arrives as one word that no assignment split can read.
                body = body.Trim();
                if (body.StartsWith('(') && body.EndsWith(')')) body = body[1..^1];
            }

            if (type.Length == 0)
            {
                Note(file, number, $"'.model {name}' names no type; skipped.");
                MarkIncomplete();
                return;
            }

            // The BARE words are kept, not discarded. Several dialects state a device's channel
            // type as a lone keyword on the card (`pchan` on a vertical-MOSFET card is the usual
            // example), and dropping them made an n-channel and a p-channel card read identically —
            // silently, and with no way for anything downstream to tell.
            var (bare, assignments) = SplitBareAndAssignments(Words(body));

            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in assignments) parameters[k] = Rewrite(v, file, number);

            // WHERE EACH CARD WAS DECLARED, so a collision is legible rather than merely reported.
            // This dialect scopes a card declared inside a '.subckt' to that subcircuit; circuitRF
            // holds one global card list, so two subcircuits each declaring their own 'DBODY' land
            // on the same name. The redefinition is already noted — what the note has to say is that
            // the two were LOCAL to different definitions, because "already defined" reads like a
            // duplicated line in a file where nothing is duplicated.
            var existing = _cards.FindIndex(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                _cardOwner.TryGetValue(name, out string? previousOwner);
                string where =
                    previousOwner is not null && Current is not null
                        ? $" Both are local to a subcircuit — the first to '{previousOwner}', this one to '{CurrentName}' — "
                          + "and circuitRF holds one card list for the whole file, so they meet on the name."
                    : previousOwner is not null
                        ? $" The first was local to subcircuit '{previousOwner}'."
                        : Current is not null
                            ? $" This one is local to subcircuit '{CurrentName}'."
                            : "";

                Note(file, number,
                     $"model '{name}' was already defined; the later definition is the one kept, " +
                     "and the two are not necessarily the same parameter set." + where);
            }

            if (Current is not null) _cardOwner[name] = CurrentName;
            else _cardOwner.Remove(name);

            var card = new SpiceModelCard(name, type, parameters, [.. bare]);
            if (existing >= 0) _cards[existing] = card; else _cards.Add(card);
        }

        // ── inclusion ─────────────────────────────────────────────────────────

        private void ReadInclude(
            List<string> words, string file, int number, string? directory, int depth, string? section)
        {
            if (words.Count < 2)
            {
                Note(file, number, "no file named; skipped.");
                return;
            }

            string named = Unquote(words[1]);

            if (directory is null)
            {
                Note(file, number,
                     $"'{named}' cannot be read: this netlist was read from text, so there is no " +
                     "directory to resolve it against.");
                MarkIncomplete();
                return;
            }

            if (depth >= MaxIncludeDepth)
            {
                Note(file, number, $"'{named}' is nested more than {MaxIncludeDepth} deep; not read.");
                MarkIncomplete();
                return;
            }

            string path = Path.IsPathRooted(named) ? named : Path.Combine(directory, named);
            path = Path.GetFullPath(path);

            // Identity, not name: the same file reached by two different relative paths is one file,
            // and a cycle through it would otherwise recurse until the depth limit rather than being
            // reported as what it is.
            string openKey = OpenKey(path, section);
            if (!_open.Add(openKey))
            {
                Note(file, number, $"'{named}' includes itself, directly or through another file; not read again.");
                return;
            }

            try
            {
                if (!File.Exists(path))
                {
                    Note(file, number, $"'{named}' was not found; not read.");
                    MarkIncomplete();
                    return;
                }

                var lines = File.ReadAllLines(path);
                Run(lines, path, Path.GetDirectoryName(path), section, depth + 1);
            }
            catch (IOException ex)
            {
                Note(file, number, $"'{named}' could not be read ({ex.Message}); skipped.");
                MarkIncomplete();
            }
            finally { _open.Remove(openKey); }
        }

        // ── conditionals ──────────────────────────────────────────────────────

        private sealed class Condition
        {
            public bool Active;       // are lines in this branch being read
            public bool AnyTaken;     // has a branch of this construct already been taken
            public bool Unreadable;   // the condition could not be evaluated: take NO branch
        }

        private void HandleConditional(string s, string file, int number, List<Condition> stack)
        {
            switch (DirectiveHead(s))
            {
                case ".if":
                {
                    bool enclosingActive = stack.All(c => c.Active);
                    bool? taken = enclosingActive ? Evaluate(ConditionText(s), file, number) : false;

                    stack.Add(taken is null
                        ? new Condition { Active = false, AnyTaken = true, Unreadable = true }
                        : new Condition { Active = taken.Value, AnyTaken = taken.Value });
                    return;
                }

                case ".elseif":
                {
                    if (stack.Count == 0) { Note(file, number, "'.elseif' without '.if'; skipped."); return; }
                    var top = stack[^1];
                    if (top.Unreadable || top.AnyTaken) { top.Active = false; return; }

                    bool? taken = Evaluate(ConditionText(s), file, number);
                    if (taken is null) { top.Active = false; top.Unreadable = true; return; }
                    top.Active   = taken.Value;
                    top.AnyTaken = taken.Value;
                    return;
                }

                case ".else":
                {
                    if (stack.Count == 0) { Note(file, number, "'.else' without '.if'; skipped."); return; }
                    var top = stack[^1];
                    top.Active = !top.AnyTaken && !top.Unreadable;
                    return;
                }

                default:   // .endif
                    if (stack.Count == 0) { Note(file, number, "'.endif' without '.if'; skipped."); return; }
                    stack.RemoveAt(stack.Count - 1);
                    return;
            }
        }

        /// <summary>The text between the brackets of <c>.if(...)</c>, or the rest of the line.</summary>
        private static string ConditionText(string s)
        {
            int open = s.IndexOf('(');
            int close = s.LastIndexOf(')');
            if (open > 0 && close > open) return s[(open + 1)..close];

            int space = s.IndexOf(' ');
            return space > 0 ? s[(space + 1)..] : "";
        }

        /// <summary>
        /// Evaluates a conditional, or answers null when it cannot be — an unresolved name, a
        /// construct outside this reader's grammar.
        ///
        /// <para>Null is NOT read as false. A false answer silently deletes the guarded block; the
        /// caller of this method skips the whole construct instead, takes no branch at all, and marks
        /// the cell incomplete — so the outcome is "circuitRF could not read this", which is true,
        /// rather than "the file said no", which is a claim nothing here can make.</para>
        /// </summary>
        private bool? Evaluate(string condition, string file, int number)
        {
            string text = SpiceExpression.Rewrite(condition, _statistics, null, SpiceDistributions.Nominal);
            if (text.Length == 0) return null;

            try
            {
                var value = new Evaluator().Eval(text, _conditionScope);
                switch (value.Kind)
                {
                    case ValueKind.Bool: return value.AsBool();
                    case ValueKind.Real: return value.AsReal() != 0.0;
                    default:
                        Note(file, number,
                             $"the condition '{Shorten(condition)}' is {value.Kind}, which is neither " +
                             "true nor false; no branch of this conditional was read.");
                        MarkIncomplete();
                        return null;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Note(file, number,
                     $"the condition '{Shorten(condition)}' could not be evaluated ({ex.Message}); " +
                     "no branch of this conditional was read.");
                MarkIncomplete();
                return null;
            }
        }

        // ── elements ──────────────────────────────────────────────────────────

        /// <summary>How many nets an element's leading letter requires, and whether it names a model.</summary>
        private static readonly Dictionary<char, (int Nets, bool NamesModel)> Elements = new()
        {
            ['R'] = (2, false),
            ['C'] = (2, false),
            ['L'] = (2, false),
            ['D'] = (2, true),
            ['Q'] = (3, true),      // a fourth net is the substrate; handled below
            // The MINIMUM a MOS-family line can have, not the usual four. A lateral MOSFET states
            // drain, gate, source and bulk; a VERTICAL one states three, because the source-to-body
            // short is inside the silicon — and both are written with an 'M'. Requiring four
            // refused every vertical-MOSFET line outright, with a message about a missing net that
            // the file was right not to have. The name-is-the-last-bare-word rule below already
            // separates the nets from the model name at either width, so this needed no other change.
            ['M'] = (3, true),
            // The junction FET. circuitRF has had a JFET model since the model-card work; without a
            // letter for it, a netlist that instantiates one was skipped as an unreadable kind and
            // took the whole subcircuit with it.
            ['J'] = (3, true),
            // How a device backed by a COMPILED model is instantiated. Its terminal count is the
            // model's, not the letter's, so the minimum is the smallest a device can have and the
            // name-is-the-last-bare-word rule covers the rest — which is why that rule was written
            // that way. Observed on a kit as a four-terminal resistor with a thermal node.
            ['N'] = (2, true),
            // The voltage-controlled switch (brief TRN-3): its two switched nets, its two control nets and its .model,
            // which becomes circuitRF's VSwitch (SpiceModelCardTranslation).
            ['S'] = (4, true),
            ['X'] = (0, true),      // a subcircuit call: as many nets as the definition has ports
        };

        /// <summary>
        /// Element letters circuitRF does not implement, and what each one IS.
        ///
        /// <para><b>Named, because the generic message sends the reader looking for the wrong
        /// thing.</b> "A kind this reader does not read" reads like an omission somebody could fix
        /// by extending a table. These are not that: circuitRF is an RF circuit simulator with no
        /// transient analysis, so a switch is a discontinuity it has no analysis for rather than a
        /// device nobody got round to. Saying which device it is, and what circuitRF does not have,
        /// is the whole difference between a refusal a user can act on and one they cannot.</para>
        /// </summary>
        private static readonly Dictionary<char, string> Unimplemented = new()
        {
            ['W'] = "a current-controlled switch, which circuitRF does not have (its VSwitch is voltage-controlled)",
            ['O'] = "a lossy transmission line, which circuitRF does not read from this dialect",
            ['U'] = "a distributed or digital-behavioural element, which circuitRF does not have",
        };

        /// <summary>
        /// Splits a passive's transient initial condition off the value it is glued to —
        /// <c>CQB b 0 1u,IC=0</c>. The tokeniser splits on whitespace, so the comma keeps the value
        /// and the condition in one word; nothing then reads as a value and the component is refused
        /// for having none, which loses a capacitor over a setting circuitRF has no analysis for
        /// anyway.
        ///
        /// <para><b>It splits at <c>,IC=</c> and at nothing else, which is narrower than it looks
        /// like it should be and deliberately so.</b> A top-level comma is not on its own a suffix
        /// marker: a temperature-coefficient list is written <c>TC=0.1,0.2</c> and is ONE
        /// assignment, and splitting it leaves a bare <c>0.2</c> that the element rule then reports
        /// as an unexpected extra word. So the tail has to say what it is.</para>
        ///
        /// <para>Only a TOP-LEVEL comma is even considered: a comma inside brackets or quotes
        /// belongs to an argument list — <c>if(a,b,c)</c> is one word and must stay one.</para>
        /// </summary>
        /// <summary>
        /// Whether what follows a comma is a transient initial condition.
        ///
        /// <para>The <c>=</c> may be a separate word — this dialect allows spaces around one, and
        /// the tokeniser splits on whitespace — so the name on its own is enough, and it is only
        /// ever reached as the tail of a value that something was glued to.</para>
        /// </summary>
        private static bool IsInitialCondition(ReadOnlySpan<char> tail)
            => tail.StartsWith("IC", StringComparison.OrdinalIgnoreCase)
            && (tail.Length == 2 || tail[2] == '=');

        internal static List<string> SplitCommaSuffix(IEnumerable<string> words)
        {
            var result = new List<string>();
            foreach (string w in words)
            {
                int depth = 0;
                char quote = '\0';
                int at = -1;

                for (int i = 0; i < w.Length && at < 0; i++)
                {
                    char c = w[i];
                    if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                    if (c is '"' or '\'') { quote = c; continue; }
                    if (c is '(' or '{') depth++;
                    else if (c is ')' or '}') depth--;
                    else if (c == ',' && depth == 0) at = i;
                }

                if (at <= 0 || at == w.Length - 1) { result.Add(w); continue; }
                if (!IsInitialCondition(w.AsSpan(at + 1))) { result.Add(w); continue; }
                result.Add(w[..at]);
                result.Add(w[(at + 1)..]);
            }
            return result;
        }

        /// <summary>brief TRN-6 — <c>K name L1 L2 k</c>: circuitRF's Mutual between two inductors, M = k·√(L1·L2) resolved when
        /// the cell is whole.</summary>
        private void ReadCoupling(List<string> words, string name, string file, int number)
        {
            var (bare, _) = SplitBareAndAssignments(words.Skip(1));
            if (bare.Count != 3)
            {
                Note(file, number, $"'{name}' gives {bare.Count} word(s); a coupling names two inductors and its coefficient. Skipped.");
                MarkIncomplete();
                return;
            }
            string type = SpiceElementTable.TypeForLetter('K')!;
            Current!.Instances.Add(new Instance(name, type, [],
            [
                new ParameterAssignment("Inductor1", $"\"{bare[0]}\""),
                new ParameterAssignment("Inductor2", $"\"{bare[1]}\""),
                new ParameterAssignment(CouplingParameter, Rewrite(bare[2], file, number)),
            ]));
        }

        /// <summary>brief TRN-6 — <c>T name n1 n2 n3 n4 Z0= TD=</c> (or <c>F= [NL=]</c>): circuitRF's TLIN, E = 2π rad at
        /// F = 1/TD. Both ports must share a reference — the one mode a TLIN carries; four distinct nodes excite two.</summary>
        private void ReadLosslessLine(List<string> words, string name, string file, int number)
        {
            var (bare, assignments) = SplitBareAndAssignments(words.Skip(1));
            string? Get(string key) => assignments.FirstOrDefault(a => a.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
            if (bare.Count != 4 || Get("Z0") is not { } z0)
            {
                Note(file, number, $"'{name}' is read as a lossless line with four nets and Z0=; skipped.");
                MarkIncomplete();
                return;
            }
            if (!bare[1].Equals(bare[3], StringComparison.OrdinalIgnoreCase))
            {
                Note(file, number, $"'{name}' has a different reference at each port ({bare[1]}, {bare[3]}), which excites two "
                                   + "modes; circuitRF's TLIN carries one. Skipped.");
                MarkIncomplete();
                return;
            }
            string? td = Get("TD");
            string? f = Get("F");
            string delay;
            if (td is not null) delay = Rewrite(td, file, number);
            else if (f is not null) delay = $"({Rewrite(Get("NL") ?? "0.25", file, number)})/({Rewrite(f, file, number)})";
            else
            {
                Note(file, number, $"'{name}' states neither TD nor F; skipped.");
                MarkIncomplete();
                return;
            }
            var nets = bare[1] == "0" ? new List<string> { bare[0], bare[2] } : [bare[0], bare[2], bare[1]];
            Current!.Instances.Add(new Instance(name, SpiceElementTable.TypeForLetter('T')!, nets,
            [
                new ParameterAssignment("Z", Rewrite(z0, file, number)),
                new ParameterAssignment("E", "6.283185307179586"),
                new ParameterAssignment("F", $"1/({delay})"),
            ]));
        }

        /// <summary>brief TRN-6 — <c>B name n+ n- I=expr</c> or <c>V=expr</c>: exactly a <c>G</c> or <c>E</c> with that VALUE.</summary>
        private void ReadBehavioural(List<string> words, string name, string file, int number)
        {
            int eq = -1;
            for (int k = 1; k < words.Count; k++)
                if (words[k].StartsWith("I=", StringComparison.OrdinalIgnoreCase) || words[k].StartsWith("V=", StringComparison.OrdinalIgnoreCase))
                { eq = k; break; }
            if (eq < 3)
            {
                Note(file, number, $"'{name}' states neither I= nor V= after its two nets; skipped.");
                MarkIncomplete();
                return;
            }
            char kind = char.ToUpperInvariant(words[eq][0]);
            // the expression runs to the end of the line: the dialect allows spaces in it ("a ? b : c")
            string expr = string.Join(' ', words.Skip(eq))[2..];
            var rewritten = new List<string> { name, words[1], words[2], "VALUE={" + expr + "}" };
            ReadSourceElement(rewritten, name, kind == 'I' ? 'G' : 'E', file, number);
        }

        /// <summary>
        /// The independent and controlled sources — <c>V</c>, <c>I</c>, <c>E</c>, <c>G</c>,
        /// <c>F</c>, <c>H</c>.
        ///
        /// <para><b>Read separately, because their shape is stated by FORM rather than by a fixed
        /// net count.</b> The generic element rule takes the name of what implements a line from the
        /// end of its bare-word run; a source names nothing, and how many of its leading words are
        /// nets depends on whether it was written positionally (<c>E out 0 in 0 2.5</c>, four nets)
        /// or behaviourally (<c>E out 0 VALUE={…}</c>, two).</para>
        ///
        /// <para><b>Every form is normalised to the behavioural one</b> — two nets and one
        /// expression, with any other node or branch it senses named INSIDE that expression. A
        /// positional gain is exactly <c>k*V(c+,c-)</c> and a current-controlled source exactly
        /// <c>k*I(Vname)</c>, so writing them that way is a spelling change and leaves one shape for
        /// the translation to read instead of four.</para>
        /// </summary>
        private void ReadSourceElement(List<string> words, string name, char letter, string file, int number)
        {
            if (letter is 'E' or 'G' && words.Count > 3 && IsTable(words[3]))
            {
                if (TableValue(string.Join(' ', words.Skip(3))["TABLE".Length..], out string? why) is { } table)
                    words = [name, words[1], words[2], "VALUE={" + table + "}"];
                else
                {
                    Note(file, number, $"'{name}' states its transfer as a table circuitRF cannot read: {why}; skipped.");
                    MarkIncomplete();
                    return;
                }
            }

            var (bare, assignments) = SplitBareAndAssignments(SplitCommaSuffix(words.Skip(1)));
            bare.RemoveAll(w => w.Equals("params:", StringComparison.OrdinalIgnoreCase));

            if (bare.Count < 2)
            {
                Note(file, number, $"'{name}' gives {bare.Count} net(s), needs 2; skipped.");
                MarkIncomplete();
                return;
            }

            var nets = bare.Take(2).ToList();
            var rest = bare.Skip(2).ToList();

            // The transfer forms circuitRF has no analysis for, refused BY NAME. Each is a perfectly
            // ordinary thing to write and none of them is an omission somebody could fix by
            // extending a table, so the message says what the form is and what circuitRF does not
            // have rather than reporting an unreadable line.
            foreach (string w in rest.Concat(assignments.Select(a => a.Name)))
            {
                string? why = w.ToUpperInvariant() switch
                {
                    "LAPLACE" => "states its transfer as a Laplace expression, which neither circuitRF "
                               + "nor ngspice reads on an element line — a frequency-domain block is "
                               + "placed from the palette instead",
                    "CHEBYSHEV" => "states its transfer as a Chebyshev filter, which neither circuitRF nor ngspice "
                               + "reads on an element line — a Filter is placed from the palette instead",
                    "FREQ"    => "states its transfer as a tabulated frequency response, which "
                               + "neither circuitRF nor ngspice reads on an element line — circuitRF "
                               + "reads one from a Touchstone file",
                    _         => w.StartsWith("POLY(", StringComparison.OrdinalIgnoreCase)
                               ? "states its transfer as a polynomial in its controlling quantities "
                                 + "(POLY), which this reader does not expand"
                               : null,
                };
                if (why is null) continue;
                Note(file, number, $"'{name}' {why}; skipped.");
                MarkIncomplete();
                if (w.ToUpperInvariant() is "LAPLACE" or "FREQ" or "CHEBYSHEV") _notes[^1] = _notes[^1] with { NoSolver = true };
                return;
            }

            var overrides = new List<ParameterAssignment>();

            if (letter is 'V' or 'I')
            {
                if (!TryReadIndependentSource(name, letter, rest, assignments, overrides, file, number)) return;
            }
            else
            {
                string? value = TryReadControlledSource(name, letter, rest, assignments, file, number);
                if (value is null) return;
                overrides.Add(new ParameterAssignment(SourceValueParameter, RewriteNominal(value, file, number)));
            }

            foreach (var (k, v) in assignments)
            {
                if (k.Equals("VALUE", StringComparison.OrdinalIgnoreCase)) continue;
                if (k.Equals("DC", StringComparison.OrdinalIgnoreCase)) continue;
                overrides.Add(new ParameterAssignment(k, Rewrite(v, file, number)));
            }

            // brief-trn-2 R-trn2-8: a behavioural source that reads the transient time variable is read. A transient
            // analysis evaluates it at the simulated time; a steady-state analysis refuses a `time` outside a condition by
            // name (TimeVariable), so it is noted here rather than refused.
            foreach (var o in overrides)
            {
                if (!SpiceExpression.ReferencesTime(o.Expression)) continue;
                Note(file, number,
                     $"'{name}' reads the transient time variable ('{Shorten(o.Expression)}'). A transient "
                     + "analysis evaluates it at the simulated time; a DC, S-parameter or harmonic-balance run "
                     + "refuses a 'time' outside a condition.");
                break;
            }

            // The reference is the LETTER's own normalised family — 'E' for either behavioural
            // voltage source, 'G' for either behavioural current source — because F and H differ
            // from G and E only in what they sense, and that is now inside the expression.
            string reference = letter switch { 'H' => "E", 'F' => "G", _ => letter.ToString() };
            Current!.Instances.Add(new Instance(name, reference, nets, overrides));
        }

        private static bool IsTable(string word)
            => word.StartsWith("TABLE", StringComparison.OrdinalIgnoreCase) && (word.Length == 5 || word[5] is '{' or '=' or '(');

        /// <summary><c>TABLE {expression} = (x1,y1) (x2,y2) …</c> as one expression, the '=' and the points' brackets and commas
        /// being optional in this dialect.</summary>
        private static string? TableValue(string text, out string? why)
        {
            string s = text.TrimStart(' ', '=');
            int end = -1, depth = 0;
            for (int i = 0; i < s.Length && end < 0; i++)
                if (s[i] is '{' or '(') depth++;
                else if (s[i] is '}' or ')' && --depth == 0) end = i;
            if (end < 0) { why = "it names no expression in brackets"; return null; }
            var points = s[(end + 1)..].Split([' ', '\t', ',', '(', ')', '='], StringSplitOptions.RemoveEmptyEntries);
            return SpiceExpression.PiecewiseLinear(SpiceExpression.Unwrap(s[..(end + 1)]), points, out why);
        }

        /// <summary>
        /// A <c>V</c> or <c>I</c> line: its DC value, and a note for every stimulus circuitRF drives
        /// from its own TestBench instead.
        ///
        /// <para><b>The whole word run is read before anything is decided, and a STATED value beats
        /// what a waveform merely contributes.</b> A line may carry both — <c>V1 a b AC 1 DC 5</c>
        /// is ordinary, and so is the reverse order — and stopping at the first thing that looks
        /// like an answer makes the result depend on which was written first. It read as 0 V, which
        /// is a bias supply silently becoming a short.</para>
        /// </summary>
        private bool TryReadIndependentSource(
            string name, char letter, List<string> rest,
            List<(string Name, string Value)> assignments,
            List<ParameterAssignment> overrides, string file, int number)
        {
            // What the line STATES as its DC value: a `DC=v` binding, a `DC v` keyword pair, or the
            // positional value. Distinct from what a WAVEFORM contributes, which is only the answer
            // when nothing states one.
            string? stated   = null;
            string? fallback = null;
            (string Head, List<string> Args)? wave = null;

            var dcBinding = assignments.FirstOrDefault(a => a.Name.Equals("DC", StringComparison.OrdinalIgnoreCase));
            if (dcBinding.Name is not null) stated = dcBinding.Value;

            for (int i = 0; i < rest.Count; i++)
            {
                string w = rest[i];

                if (w.Equals("DC", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < rest.Count) { stated ??= rest[i + 1]; i++; }
                    continue;
                }

                // A stimulus this dialect states as a waveform. circuitRF drives a design from its
                // own TestBench — a source placed in a subcircuit is part of the DEVICE, and its
                // steady-state contribution is its DC value. Said out loud, because a waveform read
                // as a number is indistinguishable from a source that never had one.
                int paren = w.IndexOf('(');
                string head = paren > 0 ? w[..paren] : w;
                // brief-trn-2 R-trn2-8 — a stimulus circuitRF has a type for is read as that type: its whole argument list,
                // which may run over several words (`PULSE (0 1 1n …)`, `PULSE(0 1` … `10n)`).
                if (Typed.Contains(head) && wave is null)
                {
                    var text = new System.Text.StringBuilder(paren > 0 ? w[paren..] : "");
                    if (paren < 0 && i + 1 < rest.Count && !rest[i + 1].StartsWith('('))
                    {
                        // `PULSE 0 1 0 1n 1n 5n 10n AC 1`: no parentheses, so the arguments are the numbers (or {…}) that follow,
                        // up to the first word that is neither. Gathered "until balanced", the rest of the line was swallowed —
                        // `AC 1` read as arguments and dropped, or a PWL's time-value pair.
                        while (i + 1 < rest.Count && (SpiceNumber.TryParse(rest[i + 1], out _) || rest[i + 1].StartsWith('{')))
                            text.Append(' ').Append(rest[++i]);
                    }
                    else
                        while (!Balanced(text.ToString()) && i + 1 < rest.Count) text.Append(' ').Append(rest[++i]);
                    string inner = text.ToString().Trim();
                    if (inner.StartsWith('(') && inner.EndsWith(')')) inner = inner[1..^1];
                    var args = Words(inner.Replace(',', ' ').Replace('\t', ' '));
                    if (TypedArgsSuffice(head, args.Count))
                    {
                        wave = (head.ToUpperInvariant(), args);
                        fallback ??= args[0];
                        continue;
                    }
                    Note(file, number,
                         $"'{name}' states a {head.ToUpperInvariant()} stimulus with {args.Count} argument(s), fewer than circuitRF "
                         + "reads it from; it contributes its first level and the waveform was dropped.");
                    fallback ??= args.Count > 0 && SpiceNumber.TryParse(args[0], out _) ? args[0] : "0";
                    continue;
                }
                if (Waveforms.Contains(head))
                {
                    // A waveform's FIRST argument is its DC contribution — the initial level of a
                    // pulse, the offset of a sinusoid — so it is read rather than assumed zero. A
                    // shape that states none contributes nothing.
                    string level = "0";
                    if (paren > 0 && w.EndsWith(')'))
                    {
                        string first = SpiceExpression.SplitTopLevelArguments(
                            w[(paren + 1)..^1].Replace('\t', ' ')).FirstOrDefault()?.Trim() ?? "";
                        string firstWord = Words(first).FirstOrDefault() ?? "";
                        if (SpiceNumber.TryParse(firstWord, out _)) level = firstWord;
                    }

                    Note(file, number,
                         $"'{name}' states a {head.ToUpperInvariant()} stimulus. circuitRF drives a "
                         + "design from its own TestBench, not from a source inside a device "
                         + $"definition, so it contributes its DC level ({level}) and the waveform "
                         + "was dropped.");
                    fallback ??= level;
                    continue;
                }

                // In a deck's own circuit the stimulus and the port ARE the bench: AC is the source's AcMag and AcPhase, and
                // `portnum k z0 r` the S-parameter port it stands for. Inside a device definition they are not, and stay dropped.
                bool bench = Deck is not null && ReferenceEquals(Current, Deck);
                if (bench && w.Equals("AC", StringComparison.OrdinalIgnoreCase))
                {
                    bool Value() => i + 1 < rest.Count && (SpiceNumber.TryParse(rest[i + 1], out _) || rest[i + 1][0] is '{' or '\'');
                    overrides.Add(new ParameterAssignment(Elaborator.AcMagParamName, Value() ? Rewrite(rest[++i], file, number) : "1"));
                    if (Value()) overrides.Add(new ParameterAssignment(Elaborator.AcPhaseParamName, Rewrite(rest[++i], file, number)));
                    fallback ??= "0";
                    continue;
                }
                if (bench && i + 1 < rest.Count && w.ToUpperInvariant() is SourcePortParameter or SourceImpedanceParameter)
                {
                    overrides.Add(new ParameterAssignment(w.ToUpperInvariant(), Rewrite(rest[++i], file, number)));
                    fallback ??= "0";
                    continue;
                }

                if (w.Equals("AC", StringComparison.OrdinalIgnoreCase))
                {
                    Note(file, number,
                         $"'{name}' states an AC stimulus. circuitRF drives a design from its own "
                         + "TestBench, so it contributes its DC value and the AC magnitude was dropped.");
                    i++;                                   // the magnitude, and its optional phase
                    if (i + 1 < rest.Count && SpiceNumber.TryParse(rest[i + 1], out _)) i++;
                    fallback ??= "0";                      // an AC-ONLY source sits at zero volts
                    continue;
                }

                stated ??= w;
            }

            string? dc = stated ?? fallback;

            if (wave is { } wv)
            {
                overrides.Add(new ParameterAssignment(SourceWaveformParameter, wv.Head));
                // each argument in circuitRF's spelling first: the keys are built from rewritten numbers, so a PWL's quoted
                // list carries no dialect suffix and a SIN's phase arithmetic wraps a number circuitRF reads
                var argsRewritten = wv.Args.Select(x => Rewrite(x, file, number)).ToList();
                foreach (var (key, expr) in WaveformKeys(wv.Head, argsRewritten, letter == 'I'))
                    overrides.Add(new ParameterAssignment(key, expr));
                if (stated is not null && wv.Head is not ("SIN" or "SINE"))
                    overrides.Add(new ParameterAssignment("Dc", Rewrite(stated, file, number)));
                if (wv.Head is "SIN" or "SINE" && stated is not null)
                    Note(file, number,
                         $"'{name}' states both a DC value and a SIN offset; the SIN offset is the tone source's Vdc in every analysis.");
                overrides.Add(new ParameterAssignment(SourceDcParameter, Rewrite(dc!, file, number)));
                return true;
            }

            if (dc is null)
            {
                Note(file, number,
                     $"'{name}' states no value; circuitRF will not place a source at a default, "
                     + "because zero simulates. Skipped.");
                MarkIncomplete();
                return false;
            }

            overrides.Add(new ParameterAssignment(SourceDcParameter, Rewrite(dc, file, number)));
            return true;
        }

        /// <summary>brief-trn-2 — the stimuli read as a source type: PULSE → V_Pulse, PWL → V_PWL, EXP → V_Exp, SFFM → V_SFFM,
        /// SIN → V_1Tone with Delay and Damping (and the I_ forms).</summary>
        private static readonly HashSet<string> Typed =
            new(StringComparer.OrdinalIgnoreCase) { "PULSE", "PWL", "EXP", "SFFM", "SIN", "SINE" };

        /// <summary>Whether a stimulus states enough arguments to be read as its type. Fewer leaves a default the dialect takes from
        /// the run (its step or stop time), which circuitRF does not invent.</summary>
        private static bool TypedArgsSuffice(string head, int n) => head.ToUpperInvariant() switch
        {
            "PULSE" => n >= 2,
            "PWL" => n >= 2 && n % 2 == 0,
            "EXP" => n >= 4,
            "SFFM" => n == 3 || n >= 5,
            "SIN" or "SINE" => n >= 3,
            _ => false,
        };

        private static bool Balanced(string s)
        {
            int depth = 0;
            bool opened = false;
            foreach (char c in s)
            {
                if (c == '(') { depth++; opened = true; }
                else if (c == ')') depth--;
            }
            return opened && depth <= 0;
        }

        /// <summary>
        /// A stimulus's arguments as circuitRF's keys (docs/design/transient.md §6.1, §7.2). SIN's phase is a SINE's, in degrees,
        /// and a tone source's phase is a COSINE's in radians, so it is written as (φ − 90)·π/180; SIN's damping factor θ is
        /// Damping. Unstated trailing arguments take circuitRF's own defaults (a zero rise or fall, one pulse, no delay).
        /// </summary>
        internal static List<(string Key, string Expr)> WaveformKeys(string head, IReadOnlyList<string> a, bool current)
        {
            var keys = head switch
            {
                "PULSE" => new[] { current ? "I1" : "V1", current ? "I2" : "V2", "Delay", "Rise", "Fall", "Width", "Period" },
                "EXP" => [current ? "I1" : "V1", current ? "I2" : "V2", "Delay1", "Tau1", "Delay2", "Tau2"],
                "SFFM" => ["Offset", "Amplitude", "Carrier", "ModIndex", "Signal"],
                "SIN" or "SINE" => [current ? "Idc" : "Vdc", current ? "I" : "V", "Freq", "Delay", "Damping", "Phase"],
                _ => [],
            };
            var list = new List<(string, string)>();
            if (head == "PWL")
            {
                var pairs = new List<string>();
                for (int i = 0; i + 1 < a.Count; i += 2) pairs.Add(a[i] + " " + a[i + 1]);
                list.Add(("Points", "\"" + string.Join(", ", pairs) + "\""));
                return list;
            }
            for (int i = 0; i < Math.Min(keys.Length, a.Count); i++)
            {
                if (keys[i] == "Phase") continue;
                list.Add((keys[i], a[i]));
            }
            if (head is "SIN" or "SINE")
                list.Add(("Phase", a.Count > 5 ? $"({a[5]}-90)*pi/180" : "-pi/2"));
            return list;
        }

        /// <summary>Stimulus shapes stated as a waveform, all of which reduce to their DC contribution.</summary>
        private static readonly HashSet<string> Waveforms =
            new(StringComparer.OrdinalIgnoreCase) { "PULSE", "SIN", "SINE", "EXP", "PWL", "SFFM", "AM", "NOISE" };

        /// <summary>
        /// An <c>E</c>, <c>G</c>, <c>F</c> or <c>H</c> line, as one behavioural expression.
        /// Returns null when the line was refused (and said so).
        /// </summary>
        private string? TryReadControlledSource(
            string name, char letter, List<string> rest,
            List<(string Name, string Value)> assignments, string file, int number)
        {
            // `VALUE={…}` — one assignment, because the '=' is at bracket depth zero.
            var binding = assignments.FirstOrDefault(a => a.Name.Equals("VALUE", StringComparison.OrdinalIgnoreCase));
            if (binding.Name is not null) return binding.Value;

            // `VALUE {…}` — two bare words, which is how rather more than half of them are written.
            if (rest.Count >= 2 && rest[0].Equals("VALUE", StringComparison.OrdinalIgnoreCase))
                return rest[1];

            if (letter is 'F' or 'H')
            {
                // `F out 0 Vsense 3` — the controlling SOURCE by name, then the gain.
                if (rest.Count < 1)
                {
                    Note(file, number,
                         $"'{name}' names no controlling source; a current-controlled source is "
                         + "written with the name of the voltage source whose branch it senses. Skipped.");
                    MarkIncomplete();
                    return null;
                }
                string gain = rest.Count >= 2 ? rest[1] : "1";
                return $"({gain})*I({rest[0]})";
            }

            // `E out 0 in 0 2.5` — the controlling PAIR, then the gain. Written as the expression it
            // is, so the translation reads one shape.
            if (rest.Count >= 3)
                return $"({rest[2]})*V({rest[0]},{rest[1]})";

            Note(file, number,
                 $"'{name}' states neither a VALUE expression nor a controlling pair and a gain; skipped.");
            MarkIncomplete();
            return null;
        }

        private void ReadElement(string s, string file, int number)
        {
            var words = Words(s);
            string name = words[0];
            char letter = char.ToUpperInvariant(name[0]);

            if (letter is 'V' or 'I' or 'E' or 'G' or 'F' or 'H')
            {
                ReadSourceElement(words, name, letter, file, number);
                return;
            }

            // brief TRN-6 — the three letters a deck circuitRF writes uses beyond the reader's own: K (a coupling, circuitRF's
            // Mutual), T (a lossless line, circuitRF's TLIN) and B (a behavioural source, read exactly as E or G with VALUE).
            if (letter == 'K') { ReadCoupling(words, name, file, number); return; }
            if (letter == 'T') { ReadLosslessLine(words, name, file, number); return; }
            if (letter == 'B') { ReadBehavioural(words, name, file, number); return; }

            if (!Elements.TryGetValue(letter, out var shape))
            {
                Note(file, number, Unimplemented.TryGetValue(letter, out string? what)
                        ? $"'{name}' is {what}; skipped."
                        : $"element '{name}' is of a kind this reader does not read ('{letter}'); skipped.");
                MarkIncomplete();
                return;
            }

            var (bare, assignments) = SplitBareAndAssignments(SplitCommaSuffix(words.Skip(1)));

            // `params:` separates a call's nets from its bindings, exactly as it does on the
            // definition line — which is where the reader already skips it. Left in, it is a bare
            // word like any other, so the name-is-the-LAST-bare-word rule takes it for the name of
            // the subcircuit being called and the line reports a missing definition called
            // 'PARAMS:'. That refusal names the wrong thing entirely, and it is the one the file's
            // own reader would never make.
            bare.RemoveAll(w => w.Equals("params:", StringComparison.OrdinalIgnoreCase));

            // A switch line may end with ON or OFF, the dialect's hint for the state its operating-point search starts from.
            // circuitRF's switch has no such state — its conductance is a function of the control voltage — so the word is
            // noted and dropped rather than read as the model's name.
            if (letter == 'S' && bare.Count > shape.Nets + 1 && bare[^1].ToUpperInvariant() is "ON" or "OFF")
            {
                Note(file, number, $"'{name}' states an initial {bare[^1].ToUpperInvariant()} state; circuitRF's switch "
                                   + "follows its control voltage from the start, so it was dropped.");
                bare.RemoveAt(bare.Count - 1);
            }

            string? area = null;
            if (shape.NamesModel && letter != 'X' && bare.Count > shape.Nets + 1 &&
                SpiceNumber.TryParse(bare[^1], out double areaValue))
            {
                // A bare number in the last position is the device's area, which this dialect allows
                // to be written positionally as well as by name.
                area = SpiceNumber.Normalise(areaValue);
                bare.RemoveAt(bare.Count - 1);
            }

            string reference;
            var    overrides = new List<ParameterAssignment>();
            List<string> nets;
            (string Card, bool CardLast, string Extra)? passiveWord = null;

            if (letter is 'R' or 'C' or 'L')
            {
                if (bare.Count < 2)
                {
                    Note(file, number, $"'{name}' gives {bare.Count} net(s), needs 2; skipped.");
                    MarkIncomplete();
                    return;
                }

                nets = bare.Take(2).ToList();
                var rest = bare.Skip(2).ToList();

                // The third word is the VALUE when it reads as one and the name of a model card when
                // it does not. Both spellings are ordinary, and nothing but the word itself
                // distinguishes them.
                if (rest.Count > 0 && LooksLikeValue(rest[0]))
                {
                    reference = letter.ToString();
                    overrides.Add(new ParameterAssignment(letter.ToString(), Rewrite(rest[0], file, number)));
                    rest.RemoveAt(0);
                    if (rest.Count > 0 && !LooksLikeValue(rest[0]))
                    {
                        passiveWord = (rest[0], true, rest[0]);
                        rest.RemoveAt(0);
                    }
                }
                else if (rest.Count > 0)
                {
                    reference = rest[0];
                    rest.RemoveAt(0);
                    if (rest.Count > 0 && LooksLikeValue(rest[0]) &&
                        !assignments.Any(a => a.Name.Equals(letter.ToString(), StringComparison.OrdinalIgnoreCase)))
                    {
                        passiveWord = (reference, false, rest[0]);
                        overrides.Add(new ParameterAssignment(letter.ToString(), Rewrite(rest[0], file, number)));
                        rest.RemoveAt(0);
                    }
                }
                else
                {
                    // No positional value: it has to have arrived as `R=…`, and if it did not, the
                    // component has no value at all and saying so beats emitting a default.
                    //
                    // A CAPACITOR is the one exception, and it is not a special case so much as the
                    // other thing a capacitor can state: `Q={…}` gives the stored charge directly
                    // instead of the small-signal capacitance, which is how a supplier writes a
                    // nonlinear capacitance when they do not write it as a behavioural source.
                    reference = letter.ToString();
                    bool statesCharge = letter == 'C'
                        && assignments.Any(a => a.Name.Equals("Q", StringComparison.OrdinalIgnoreCase));
                    if (!statesCharge &&
                        !assignments.Any(a => a.Name.Equals(letter.ToString(), StringComparison.OrdinalIgnoreCase)))
                    {
                        Note(file, number, $"'{name}' has no value and names no model; skipped.");
                        MarkIncomplete();
                        return;
                    }
                }

                if (rest.Count > 0)
                    Note(file, number, $"'{name}' has {rest.Count} unexpected extra word(s), ignored: {string.Join(' ', rest)}");
            }
            else
            {
                // Everything else ends with the name of what implements it, whether that is a model
                // card or a subcircuit. Taking it from the END rather than by position is what lets
                // one rule cover a three- and a four-terminal device, and a subcircuit call of any
                // width, without guessing.
                if (bare.Count < shape.Nets + 1)
                {
                    Note(file, number,
                         $"'{name}' gives {bare.Count} word(s) where {shape.Nets + 1} are needed " +
                         $"({shape.Nets} net(s) and a name); skipped.");
                    MarkIncomplete();
                    return;
                }

                reference = bare[^1];
                nets = bare.Take(bare.Count - 1).ToList();
            }

            if (area is not null) overrides.Add(new ParameterAssignment("area", area));
            foreach (var (k, v) in assignments)
            {
                // A transient initial condition (brief TRN-2 R-trn2-8): kept on a capacitor (its voltage) and an inductor
                // (its current), where a transient analysis applies it in the starting-state solve and every other
                // analysis ignores it. On anything else it sets nothing and is noted and dropped.
                if (k.Equals("IC", StringComparison.OrdinalIgnoreCase))
                {
                    if (letter is 'C' or 'L' && reference is "C" or "L")
                    {
                        overrides.Add(new ParameterAssignment("IC", Rewrite(v, file, number)));
                        continue;
                    }
                    Note(file, number,
                         $"'{name}' states an initial condition (IC={v}). circuitRF applies IC= on a capacitor or "
                         + "an inductor; it was dropped here, and the component's own value is unaffected.");
                    continue;
                }

                // brief S2L-3 R-s2l3-2: the solver's own switch for a resistor's thermal noise is circuitRF's Noise=no
                if (letter == 'R' && k.Equals("noisy", StringComparison.OrdinalIgnoreCase))
                {
                    overrides.Add(new ParameterAssignment("Noise", v.Trim() == "0" ? "no" : "yes"));
                    continue;
                }

                string spelling = NormaliseInstanceParameter(k);
                if (letter is 'R' or 'C' or 'L') spelling = NormalisePassiveParameter(letter, spelling);

                // A native inductor reads L, R, C and the multiplier and NOTHING else, so anything
                // more on its line would be carried as an override and silently ignored — a lossy
                // part simulating lossless. Said by name and dropped instead. An inductor that names
                // a model card hands its overrides to the card, which is a different contract.
                if (letter == 'L' && reference == "L" && !InductorParameters.Contains(spelling))
                {
                    Note(file, number,
                         $"'{name}' states {k}={v}, which circuitRF's inductor does not take; dropped. "
                         + "The inductor reads L, R (series resistance), C (series capacitance) and m.");
                    continue;
                }
                overrides.Add(new ParameterAssignment(spelling, Rewrite(v, file, number)));
            }

            // A passive's value is fixed for a run: circuitRF's transient analysis binds `time` in a behavioural source's
            // equation and a waveform source, not in a resistance, capacitance or inductance. Refused by name rather than
            // evaluated at some arbitrary instant.
            foreach (var o in overrides)
            {
                if (!SpiceExpression.ReferencesTime(o.Expression)) continue;
                Note(file, number,
                     $"'{name}' has a value that is a function of the transient time variable ('{Shorten(o.Expression)}'). "
                     + "A passive's value is fixed for a run; a time-varying element is written as a behavioural "
                     + "source (B, E or G with VALUE=); skipped.");
                MarkIncomplete();
                return;
            }

            var added = new Instance(name, reference, nets, overrides);
            Current!.Instances.Add(added);
            if (passiveWord is { } w) _passiveWords.Add((Current, added, w.Card, w.CardLast, w.Extra, file, number));
        }

        /// <summary>
        /// Whether a passive's third word is its VALUE rather than the name of a model card.
        ///
        /// <para><b>Nothing in the word itself settles this, and both spellings are ordinary.</b> A
        /// bracketed expression and a number are values beyond doubt. A bare identifier is the hard
        /// case: strictly it names a model, but a parameter written bare in the value position is
        /// extremely common and reading it as a model produces a component with no value at all,
        /// pointing at a card that does not exist.</para>
        ///
        /// <para>So the deciding question is one this reader can actually answer: <b>is a parameter
        /// of that name in scope?</b> If it is, the word is a reference to it. If it is not, it can
        /// only be a model name. The remaining collision — a parameter and a model card sharing a
        /// name — resolves to the parameter, and is a spelling nobody writes on purpose.</para>
        /// </summary>
        private bool LooksLikeValue(string w)
            => w.Length > 0
            && (w[0] is '\'' or '{'
                || SpiceNumber.TryParse(w, out _)
                || _conditionScope.Lookup(w) is not null);

        /// <summary>
        /// Spells an instance parameter the way circuitRF does where the two dialects disagree on a
        /// name whose CASE carries meaning.
        ///
        /// <para><b>The device multiplier is the whole of it, and it is a genuine trap.</b> This
        /// dialect is case-insensitive, so <c>M=4</c> and <c>m=4</c> on an instance both mean four
        /// copies in parallel. circuitRF compares parameter names ordinally, and reserves upper-case
        /// <c>M</c> for the junction diode's grading coefficient — on a component that can carry
        /// both. Passing the spelling through verbatim would give a diode written <c>M=4</c> a
        /// grading coefficient of 4 and no multiplier at all, and it would simulate.</para>
        ///
        /// <para>Only the INSTANCE spelling is normalised. On a model card <c>M</c> is the grading
        /// coefficient and means exactly what circuitRF means by it, so a card is left alone.</para>
        /// </summary>
        private static string NormaliseInstanceParameter(string name)
            => name.Equals(Elaborator.MultiplierParamName, StringComparison.OrdinalIgnoreCase)
                ? Elaborator.MultiplierParamName
                : name;

        /// <summary>
        /// circuitRF's own spelling for a parameter of a passive it implements natively.
        ///
        /// <para><b>The same case-insensitivity trap as the multiplier, one letter along.</b> This
        /// dialect writes <c>R1 a b r=55m</c> as readily as <c>R=55m</c>, and circuitRF's resistor
        /// reads <c>R</c> ordinally — so passing the spelling through verbatim gives a resistor with
        /// no value at all. Measured: its MIM capacitor's series resistance is written
        /// lower-case, and every part built on it failed to elaborate.</para>
        ///
        /// <para>Applied to the PASSIVES only. A subcircuit's parameters are the subcircuit's own,
        /// and are aligned to the spelling its definition declared instead — see
        /// <see cref="SpicePassiveModelBinding"/>.</para>
        /// </summary>
        private static string NormalisePassiveParameter(char letter, string name)
        {
            if (name.Equals(letter.ToString(), StringComparison.OrdinalIgnoreCase))
                return char.ToUpperInvariant(letter).ToString();

            // One dialect spells an inductor's series resistance `Rser`; circuitRF's inductor reads
            // `R`. Carried through verbatim it was an override nothing read, so a non-zero value
            // simulated as a lossless part (spice-models.md §2 property 2).
            // `r`/`c` on an inductor are the same case trap as `r=55m` on a resistor.
            if (letter is 'L')
            {
                if (name.Equals("Rser", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("R", StringComparison.OrdinalIgnoreCase)) return "R";
                if (name.Equals("C", StringComparison.OrdinalIgnoreCase)) return "C";
            }

            foreach (string canonical in NativePassiveParameters)
                if (name.Equals(canonical, StringComparison.OrdinalIgnoreCase)) return canonical;

            return name;
        }

        private static readonly string[] NativePassiveParameters =
            ["TC1", "TC2", "Tnom", "Temp", "Dtemp"];

        /// <summary>Every override circuitRF's native inductor reads (<c>InductorModel</c> plus the
        /// elaborator's multiplier), in the spelling <see cref="NormalisePassiveParameter"/> produces.</summary>
        private static readonly HashSet<string> InductorParameters =
            new(StringComparer.Ordinal) { "L", "R", "C", "IC", Elaborator.MultiplierParamName };

        // ── shared plumbing ───────────────────────────────────────────────────

        private string Rewrite(string value) => SpiceExpression.Rewrite(value, _statistics, null, _distributions);

        /// <summary>
        /// Rewrites a value and reports every INTERPRETATION it needed at the line it was written
        /// on. The plain overload above is for values whose line is not in hand; prefer this one.
        /// </summary>
        private string Rewrite(string value, string file, int number)
            => Rewrite(value, file, number, _distributions);

        /// <summary>
        /// A value whose distributions are ALWAYS its nominal, whatever the read keeps elsewhere: a conditional,
        /// which this reader decides once at read time and no trial can revisit, and a controlled source's
        /// expression, which becomes a device equation — evaluated by the equation evaluators, which carry a
        /// derivative beside every value and have no trial to draw in.
        /// </summary>
        private string RewriteNominal(string value, string file, int number)
            => Rewrite(value, file, number, SpiceDistributions.Nominal);

        private string Rewrite(string value, string file, int number, SpiceDistributions distributions)
        {
            var notes = new List<string>();
            string expr = SpiceExpression.Rewrite(value, _statistics, notes, distributions);
            foreach (string n in notes) Note(file, number, n);
            return expr;
        }

        /// <summary>
        /// circuitRF's spelling for a name the dialect reserves.
        ///
        /// <para>Only the temperature variable is reserved, and only its CASE differs: circuitRF
        /// holds the ambient under the lower-case name its elaborator already reserves, and
        /// <see cref="SpiceExpression.RewriteIdentifiers"/> rewrites every reference to it that way.
        /// A file that also DECLARES the name has to be aligned to the same spelling, or the
        /// declaration and the references stop meeting — circuitRF's scopes are ordinal.</para>
        /// </summary>
        private static string NormaliseDeclaredName(string name)
            => name.Equals(SpiceExpression.TemperatureIdentifier, StringComparison.OrdinalIgnoreCase)
                ? SpiceExpression.TemperatureIdentifier
                : name;

        private void Note(string file, int line, string message)
            => _notes.Add(new SpiceNetlistNote(file, line, message));

        /// <summary>
        /// Records that the innermost open subcircuit holds something unreadable. Outside any
        /// subcircuit there is no cell to mark, and the note alone carries it.
        /// </summary>
        private void MarkIncomplete()
        {
            if (Current is null) return;
            _incomplete.Add(CurrentName);
            if (_notes.Count > 0) _notes[^1] = _notes[^1] with { LostFrom = CurrentName };
        }

        // Directives that belong to a simulator run rather than to a device's definition. Named and
        // skipped: a file full of them must read as understood, not as a file full of mysteries, and
        // none of them makes a cell incomplete.
        private static readonly HashSet<string> Ignorable = new(StringComparer.OrdinalIgnoreCase)
        {
            ".end", ".title", ".global", ".temp", ".option", ".options", ".op", ".dc", ".ac", ".sp",
            ".tran", ".noise", ".print", ".plot", ".save", ".probe", ".meas", ".measure", ".ic",
            ".nodeset", ".width", ".four", ".disto", ".pz", ".sens", ".tf", ".data", ".enddata",
            ".protect", ".unprotect", ".alter", ".del", ".step", ".control", ".endc", ".csparam",
        };
    }

    /// <summary>The parameter an <c>E</c>/<c>G</c> instance carries its transfer expression in.</summary>
    public const string SourceValueParameter = "VALUE";

    /// <summary>The parameter a <c>V</c>/<c>I</c> instance carries its DC value in.</summary>
    public const string SourceDcParameter = "DC";

    /// <summary>A deck's S-parameter port, on the source that stands for it: its number, and its reference resistance (50 when unstated).</summary>
    public const string SourcePortParameter = "PORTNUM", SourceImpedanceParameter = "Z0";

    /// <summary>The parameter a <c>V</c>/<c>I</c> instance names its stimulus in (PULSE, PWL, EXP, SFFM, SIN), with the stimulus's
    /// arguments beside it under circuitRF's own keys (brief TRN-2).</summary>
    public const string SourceWaveformParameter = "WAVEFORM";

    // ─────────────────────────────────────────────────────────────────────────
    //  line assembly and tokenising — static, and shared by the session
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Joins continued lines, reporting each joined line at the number it STARTED on — which is
    /// where a reader of the file would look for it.
    ///
    /// <para>Continuation is a leading <c>+</c> on the FOLLOWING line, which is the dialect's rule
    /// and is the opposite way round from a trailing marker. Full-line comments between a line and
    /// its continuation do not break it, because that is where people put them.</para>
    ///
    /// <para><b>A trailing comment belongs to its own PHYSICAL line</b>, so it is removed before the
    /// line joins its statement. Stripped after the join, one <c>$ units</c> note on the fifth line
    /// of a <c>.param</c> block cut off every parameter after it — silently, with the ones before it
    /// bound, so the first sign was a process constant "unresolved" in a part that named it
    /// (brief-gdf-1).</para>
    /// </summary>
    internal static IEnumerable<(string Text, int Number)> Join(IReadOnlyList<string> lines)
    {
        var sb = new StringBuilder();
        int start = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (trimmed.Length > 0 && trimmed[0] != '*') trimmed = StripComment(trimmed);
            trimmed = trimmed.Trim();

            if (trimmed.Length == 0 || trimmed[0] == '*') continue;

            if (trimmed[0] == '+')
            {
                if (sb.Length == 0) { start = i + 1; sb.Append(trimmed[1..].Trim()); }
                else sb.Append(' ').Append(trimmed[1..].Trim());
                continue;
            }

            if (sb.Length > 0) yield return (sb.ToString(), start);
            sb.Clear();
            start = i + 1;
            sb.Append(trimmed);
        }

        if (sb.Length > 0) yield return (sb.ToString(), start);
    }

    /// <summary>
    /// Removes a trailing comment. <c>$</c> and <c>;</c> both start one, and neither is honoured
    /// inside a quoted string — a file path is data.
    /// </summary>
    internal static string StripComment(string s)
    {
        bool inQuotes = false;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '"' || s[i] == '\'') inQuotes = !inQuotes;
            else if (!inQuotes && (s[i] == '$' || s[i] == ';')) return s[..i];
        }
        return s;
    }

    /// <summary>
    /// Splits on whitespace, keeping quoted strings and bracketed expressions whole — an expression
    /// in this dialect routinely contains spaces, and splitting one produces a value plus several
    /// words that look exactly like net names.
    /// </summary>
    internal static List<string> Words(string s)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        char quote = '\0';
        int depth = 0;

        foreach (char c in s)
        {
            if (quote != '\0')
            {
                sb.Append(c);
                if (c == quote) quote = '\0';
                continue;
            }

            if (c is '"' or '\'') { quote = c; sb.Append(c); continue; }
            if (c is '(' or '{')  { depth++;  sb.Append(c); continue; }
            if (c is ')' or '}')  { depth--;  sb.Append(c); continue; }

            if (depth <= 0 && char.IsWhiteSpace(c))
            {
                if (sb.Length > 0) { result.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) result.Add(sb.ToString());
        return result;
    }

    /// <summary>
    /// Separates bare words from <c>name=value</c> bindings, accepting the value split from its name
    /// by spaces (<c>w = 1u</c>) as well as glued to it.
    ///
    /// <para>Bare words are returned in order and a binding never becomes one, so a caller reading
    /// positional fields can rely on the leading run being exactly what the file wrote there.</para>
    /// </summary>
    internal static (List<string> Bare, List<(string Name, string Value)> Assignments)
        SplitBareAndAssignments(IEnumerable<string> words)
    {
        var list = words.ToList();
        var bare = new List<string>();
        var assignments = new List<(string, string)>();

        for (int i = 0; i < list.Count; i++)
        {
            string w = list[i];
            int eq = IndexOfBinding(w);

            if (eq < 0)
            {
                // `name = value` written with spaces: three words that are one binding.
                if (i + 2 < list.Count && list[i + 1] == "=" && IndexOfBinding(list[i + 2]) < 0)
                {
                    assignments.Add((w, list[i + 2]));
                    i += 2;
                    continue;
                }

                // `name =value` — the '=' glued to the VALUE rather than to the name. Two words, one
                // binding. Measured this is how it writes every statistical parameter,
                // 75 of them, and without this both halves fall through as bare words and the
                // binding vanishes: the file reads cleanly and declares nothing.
                if (i + 1 < list.Count && list[i + 1].StartsWith('=') && list[i + 1].Length > 1)
                {
                    assignments.Add((w, list[i + 1][1..].Trim()));
                    i++;
                    continue;
                }

                bare.Add(w);
                continue;
            }

            string name  = w[..eq].Trim();
            string value = w[(eq + 1)..].Trim();

            // `name= value`: the value is the next word.
            if (value.Length == 0 && i + 1 < list.Count && IndexOfBinding(list[i + 1]) < 0)
                value = list[++i];

            if (name.Length == 0) { bare.Add(w); continue; }
            assignments.Add((name, value));
        }

        return (bare, assignments);
    }

    /// <summary>Index of a binding <c>=</c> — never one belonging to <c>==</c>, <c>&lt;=</c>, <c>!=</c>.</summary>
    internal static int IndexOfBinding(string s)
    {
        char quote = '\0';
        int depth = 0;

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') { quote = c; continue; }
            if (c is '(' or '{') { depth++; continue; }
            if (c is ')' or '}') { depth--; continue; }
            if (depth > 0 || c != '=') continue;

            if (i + 1 < s.Length && s[i + 1] == '=') { i++; continue; }
            if (i > 0 && s[i - 1] is '=' or '<' or '>' or '!') continue;
            return i;
        }
        return -1;
    }

    /// <summary>
    /// The directive's own name, lower-cased: the leading dot and the letters after it, and nothing
    /// else.
    ///
    /// <para><b>Not the first whitespace-separated word.</b> A condition is written <c>.if(x==1)</c>
    /// as readily as <c>.if (x==1)</c>, and the tokeniser deliberately keeps a bracketed run whole —
    /// so the first "word" of the glued spelling is the whole directive, matches nothing, and falls
    /// through to whatever the last arm of the switch happens to be.</para>
    /// </summary>
    internal static string DirectiveHead(string s)
    {
        int i = 1;                                    // past the leading '.'
        while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
        return s[..i].ToLowerInvariant();
    }

    internal static bool StartsWithWord(string s, string word)
        => s.StartsWith(word, StringComparison.OrdinalIgnoreCase)
        && (s.Length == word.Length || !char.IsAsciiLetterOrDigit(s[word.Length]));

    internal static string FirstWord(string s)
    {
        int i = s.IndexOfAny([' ', '\t']);
        return i < 0 ? s : s[..i];
    }

    internal static string Unquote(string s)
        => s.Length >= 2 && (s[0] == '"' || s[0] == '\'') && s[^1] == s[0] ? s[1..^1] : s;

    internal static bool IsIdentifier(string s)
        => s.Length > 0
        && (char.IsLetter(s[0]) || s[0] == '_')
        && s.All(c => char.IsLetterOrDigit(c) || c == '_');

    internal static string Shorten(string s) => s.Length <= 80 ? s : s[..77] + "…";
}

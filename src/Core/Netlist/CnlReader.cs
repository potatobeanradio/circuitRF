using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Netlist;

/// <summary>
/// Reads a .cnl file and populates a Library + TestBench.
///
/// Line shapes (data-model §10):
///   ; comment                — skipped
///   name = expr [unit]        — global variable
///   define CellName (ports)   — start of cell definition block
///   parameters name=expr ...  — parameter declarations inside a define block
///   Type:Inst nets param=val [unit] ... — primitive component line
///   Cell:Inst nets param=val ...        — cell-instance line
///   end [CellName]            — end of cell definition block
///   analysis Name ...         — raw directive → RawDirective("analysis", ...)
///   measure Name ...          — raw directive → RawDirective("measure", ...)
///   technology "path"         — the netlist's own technology (TestBench.Technology)
///
/// Unknown lines are skipped (real-world exports may have header lines), and each one is recorded in
/// <see cref="TestBench.ReadWarnings"/> so a misspelled statement is reported rather than lost.
/// Analysis/measure directives are stored verbatim — grammar is Phase 2.
/// </summary>
public sealed class CnlReader
{
    private readonly Library   _library   = new("netlist");
    private TestBench?         _testBench;
    private Cell?              _currentCell;
    private int                _lineNumber;
    private string?            _sourceDirectory;

    public (Library Library, TestBench TestBench) Read(string source,
        string testBenchName = "tb",
        string? sourceDirectory = null)
    {
        _testBench       = new TestBench(testBenchName);
        _sourceDirectory = sourceDirectory;
        _lineNumber      = 0;

        // Pre-process: join backslash-continued lines (VendorA convention).
        var joinedLines = JoinContinuationLines(source.Split('\n'));

        foreach (var rawLine in joinedLines)
        {
            _lineNumber++;
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();

            if (trimmed.Length == 0 || trimmed.StartsWith(';'))
                continue;

            try
            {
                if (!TryParseLine(trimmed))
                {
                    // A device equation on a line of its own. Skipping it leaves a device that carries no current
                    // and a run that reports success.
                    if (StrayEquation.IsMatch(trimmed))
                        throw new CnlReadException(_lineNumber, trimmed,
                            "this equation is not on a device's line. Write it on the SDD: or Z_Port: line itself, "
                          + "or end each line before it with a backslash.");

                    // Skipped, as before — an imported netlist may carry header lines — but SAID: a
                    // misspelled or invented statement (`technologies "x.ctech"`) used to vanish and
                    // the run went ahead without it, which `check` then called clean.
                    _testBench!.ReadWarnings.Add(
                        $"line {_lineNumber}: '{(trimmed.Length > 80 ? trimmed[..80] + "…" : trimmed)}' " +
                        "is not a statement the netlist reader knows, and was skipped.");
                }
            }
            catch (Exception ex) when (ex is not CnlReadException)
            {
                throw new CnlReadException(_lineNumber, trimmed, ex.Message, ex);
            }
        }

        return (_library, _testBench);
    }

    public static (Library Library, TestBench TestBench) ReadFile(string path, string testBenchName = "tb")
    {
        var fullPath  = Path.GetFullPath(path);
        var sourceDir = Path.GetDirectoryName(fullPath);
        return new CnlReader().Read(File.ReadAllText(fullPath), testBenchName, sourceDir);
    }

    // ── Line dispatch ─────────────────────────────────────────────────────────

    private static readonly Regex StrayEquation = new(
        @"^(?:[IFQZ]\[\d+(?:\s*,\s*\d+)?\]|(?:H|C|Cport)\[\d+\])\s*=", RegexOptions.Compiled);

    private bool TryParseLine(string line)
    {
        // Raw directive keywords: "analysis" and "measure"
        if (line.StartsWith("analysis ", StringComparison.Ordinal) ||
            line.Equals("analysis",  StringComparison.Ordinal))
        {
            var rawLine = line.Length > "analysis".Length
                ? line["analysis".Length..].TrimStart()
                : "";
            var tb = _currentCell is null ? _testBench! : ThrowDirectiveInCell(line);

            // AUT-8 R-aut8-1/2/3. Everything the reader does not understand on this line is refused
            // HERE, before any TryParse* sees it, and every key that IS understood comes back in its
            // canonical spelling. The parsers below are unchanged: they still read the keys they know
            // and ignore the rest — the difference is that "the rest" is now empty by construction.
            rawLine = PrepareAnalysisDirective(rawLine, line);

            // If this is a type=hb directive, parse it into a typed HarmonicBalanceAnalysis.
            if (TryParseHbDirective(rawLine, out var hbAnalysis))
                tb.Analyses.Add(hbAnalysis!);
            else if (TryParseEnvDirective(rawLine, out var envAnalysis))
                tb.Analyses.Add(envAnalysis!);
            else if (TryParseDcDirective(rawLine, out var dcAnalysis))
                tb.Analyses.Add(dcAnalysis!);
            else if (TryParseLoadpullPursuitDirective(rawLine, _sourceDirectory, out var lppAnalysis))
                tb.Analyses.Add(lppAnalysis!);
            else if (TryParseLoadpullDirective(rawLine, _sourceDirectory, out var lpAnalysis))
                tb.Analyses.Add(lpAnalysis!);
            else if (TryParseParametricSweepDirective(rawLine, out var psAnalysis))
                tb.Analyses.Add(psAnalysis!);
            else if (TryParseFieldsDirective(rawLine, out var fieldsAnalysis))
                tb.Analyses.Add(fieldsAnalysis!);
            else if (TryParseTrlDirective(rawLine, out var trlAnalysis))
                tb.Analyses.Add(trlAnalysis!);
            else if (TryParseTranDirective(rawLine, out var tranAnalysis))
                tb.Analyses.Add(tranAnalysis!);
            else if (TryParseAcDirective(rawLine, out var acAnalysis))
                tb.Analyses.Add(acAnalysis!);
            else if (TryParseDpdDirective(rawLine, out var dpdAnalysis))
                tb.Analyses.Add(dpdAnalysis!);
            else if (TryParseOscDirective(rawLine, out var oscAnalysis))
                tb.Analyses.Add(oscAnalysis!);
            else if (TryParseSParamDirective(rawLine, out var spAnalysis))
            {
                // Multi-segment: merge consecutive segments with the same analysis name.
                var existing = tb.Analyses
                    .OfType<SParameterAnalysis>()
                    .LastOrDefault(a => a.Name == spAnalysis!.Name);
                if (existing is not null)
                {
                    int idx = tb.Analyses.IndexOf(existing);
                    // The merge rebuilds the analysis, so anything the directive carries besides
                    // its sweeps has to be carried across explicitly — a second `type=sparam` line
                    // for the same name would otherwise silently reset it to the default.
                    var merged = new SParameterAnalysis(
                        existing.Name,
                        [.. existing.Sweeps, .. spAnalysis!.Sweeps])
                    {
                        MarginThresholdExpr =
                            spAnalysis.MarginThresholdExpr != Analysis.MarginThresholdDefault
                                ? spAnalysis.MarginThresholdExpr
                                : existing.MarginThresholdExpr,
                        NdfExpr = spAnalysis.NdfExpr != Analysis.NdfDefault
                            ? spAnalysis.NdfExpr : existing.NdfExpr,
                        PassiveVarsExpr = spAnalysis.PassiveVarsExpr.Length > 0
                            ? spAnalysis.PassiveVarsExpr : existing.PassiveVarsExpr,
                        PassiveParamsExpr = spAnalysis.PassiveParamsExpr.Length > 0
                            ? spAnalysis.PassiveParamsExpr : existing.PassiveParamsExpr,
                        NoiseExpr = spAnalysis.NoiseExpr != Analysis.NoiseDefault
                            ? spAnalysis.NoiseExpr : existing.NoiseExpr,
                        NoiseContribExpr = spAnalysis.NoiseContribExpr != Analysis.NoiseContribDefault
                            ? spAnalysis.NoiseContribExpr : existing.NoiseContribExpr,
                        Solver = spAnalysis.Solver != Analysis.SolverNative ? spAnalysis.Solver : existing.Solver,
                    };
                    merged.Enabled = existing.Enabled;
                    merged.Model   = existing.Model;
                    merged.EmSetup = existing.EmSetup;
                    merged.SnpAs   = existing.SnpAs;
                    tb.Analyses[idx] = merged;
                }
                else
                    tb.Analyses.Add(spAnalysis!);
            }
            else
                tb.RawDirectives.Add(new RawDirective("analysis", rawLine));
            ApplyModelTokens(tb, rawLine);
            return true;
        }

        if (line.StartsWith("measure ", StringComparison.Ordinal) ||
            line.Equals("measure", StringComparison.Ordinal))
        {
            var rawLine = line.Length > "measure".Length
                ? line["measure".Length..].TrimStart()
                : "";
            var tb = _currentCell is null ? _testBench! : ThrowDirectiveInCell(line);
            if (!TryParseMeasurementLine(rawLine, tb))
                tb.RawDirectives.Add(new RawDirective("measure", rawLine));
            return true;
        }

        // Inside a define (brief vendorlib-13 R-vl13-2a): "corner <name> <param>=<value> [unit] …" — a named set of the
        // cell's own parameter values — and "part <number>", the library part a placed model came from. Read here,
        // before the tuning keywords, because at top level "corner" is the BENCH's corner line.
        if (_currentCell is not null && FirstWordIs(line, "corner"))
        {
            ParseCellCorner(line, StripInlineComment(line["corner".Length..]).Trim());
            return true;
        }
        // Device limits: "limits Vce_max=4 V Ic_max=6m*Nx A …" inside a define, "limits <path> key=value …" at top level.
        if (FirstWordIs(line, "limits"))
        {
            var bindings = ParseLimits(StripInlineComment(line["limits".Length..]).Trim());
            string? path = null;
            if (_currentCell is null)
            {
                if (bindings.Count == 0 || bindings[0].Expression.Length > 0 || bindings[0].Name.Contains('='))
                    throw new CnlReadException(_lineNumber, line, "a top-level limits line names its instance first — limits X1 Vce_max=3.3 V.");
                path = bindings[0].Name;
                bindings.RemoveAt(0);
            }
            var into = _currentCell?.Limits
                       ?? _testBench!.InstanceLimits.FirstOrDefault(l => l.Path == path)?.Limits
                       ?? AddInstanceLimits(path!);
            foreach (var b in bindings)
            {
                if (b.Expression.Length == 0)
                    throw new CnlReadException(_lineNumber, line, $"'{b.Name}' on a limits line is not a key=value binding — Vce_max=4 V.");
                if (into.Any(x => x.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new CnlReadException(_lineNumber, line, $"limit {b.Name} is given twice.");
                into.Add(b);
            }
            return true;
        }
        if (_currentCell is not null && FirstWordIs(line, "spice"))
        {
            // brief TRN-6 R-trn6-5 — the SPICE file this definition was translated from.
            string file = StripInlineComment(line["spice".Length..]).Trim();
            int close = file.Length > 1 && file[0] == '"' ? file.IndexOf('"', 1) : -1;
            if (close < 0 || file[1..close].Trim().Length == 0)
                throw new CnlReadException(_lineNumber, line, "'spice' names the SPICE file a definition came from, quoted — spice \"part.sp\".");
            _currentCell.SpiceSource = file[1..close];
            foreach (string word in file[(close + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                if (word.StartsWith("section=", StringComparison.OrdinalIgnoreCase) && word.Length > 8) _currentCell.SpiceSection = word[8..];
                else if (word.Equals("block", StringComparison.OrdinalIgnoreCase)) _currentCell.SpiceBlock = true;
                else throw new CnlReadException(_lineNumber, line, $"'{word}' is not read after a 'spice' file: section=<name> or block.");
            return true;
        }
        if (_currentCell is not null && FirstWordIs(line, "part"))
        {
            string number = StripInlineComment(line["part".Length..]).Trim();
            bool quoted = number.Length >= 2 && number[0] == '"' && number[^1] == '"';
            if (quoted) number = number[1..^1].Trim();
            if (number.Length == 0 || !quoted && number.Any(char.IsWhiteSpace) || number.Contains('"'))
                throw new CnlReadException(_lineNumber, line, "'part' names one part number — part TSTFET100.");
            if (_currentCell.Part is { } first)
                throw new CnlReadException(_lineNumber, line, $"a second 'part' line; this define already names part {first}.");
            _currentCell.Part = number;
            return true;
        }

        // Tuning and optimization: "tune …", "preset …", "goal …", "optimize …" (TuningDirectiveText).
        // A line whose next token is '=' is an ASSIGNMENT to a variable that happens to share the
        // word ("tune = 3"), never a directive.
        int firstSpace = line.IndexOfAny([' ', '\t']);
        string firstWord = firstSpace < 0 ? line : line[..firstSpace];
        if (TuningDirectiveText.IsKeyword(firstWord)
            && !(firstSpace >= 0 && line[firstSpace..].TrimStart().StartsWith('=')))
        {
            var tb   = _currentCell is null ? _testBench! : ThrowDirectiveInCell(line);
            var rest = firstSpace < 0 ? "" : line[firstSpace..].Trim();
            TuningDirectiveText.Read(firstWord, StripInlineComment(rest), tb, tb.ReadWarnings, _lineNumber);
            return true;
        }

        // Net-label provenance: "labelednets name1 name2 ..."
        if (line.StartsWith("labelednets ", StringComparison.Ordinal) ||
            line.Equals("labelednets", StringComparison.Ordinal))
        {
            if (_currentCell is not null)
                throw new CnlReadException(_lineNumber, line,
                    "'labelednets' is only valid at top level, not inside a define block.");
            var rest = line.Length > "labelednets".Length
                ? line["labelednets".Length..].Trim()
                : "";
            foreach (var net in rest.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
                _testBench!.LabeledNets.Add(net);
            return true;
        }

        // The netlist's own technology (brief-artsch-6 R-as6-1): "technology "<path>"", relative to the
        // .cnl. Top level only and at most once — a second one would leave which one binds to reading order.
        if ((line.StartsWith("technology ", StringComparison.Ordinal) ||
             line.Equals("technology", StringComparison.Ordinal))
            && !line["technology".Length..].TrimStart().StartsWith('='))   // "technology = 3" is a variable
        {
            if (_currentCell is not null)
                throw new CnlReadException(_lineNumber, line,
                    "'technology' is only valid at top level, not inside a define block.");
            string path = StripInlineComment(line["technology".Length..]).Trim();
            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
            if (path.Length == 0)
                throw new CnlReadException(_lineNumber, line,
                    "'technology' names no file — write technology \"<path to a .ctech>\".");
            if (_testBench!.Technology is { } first)
                throw new CnlReadException(_lineNumber, line,
                    $"a second 'technology' statement; the netlist already names \"{first}\".");
            _testBench.Technology = path;
            return true;
        }

        // Cell definition start: "define CellName ( P1 P2 ... )"
        if (line.StartsWith("define ", StringComparison.Ordinal))
        {
            ParseDefine(line);
            return true;
        }

        // End of cell definition: "end" or "end CellName"
        if (line.Equals("end", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("end ", StringComparison.OrdinalIgnoreCase))
        {
            if (_currentCell is null)
                throw new CnlReadException(_lineNumber, line, "'end' without matching 'define'");
            CheckCellCorners();
            _library.Cells.Add(_currentCell);
            _currentCell = null;
            return true;
        }

        // Parameter declarations inside a define block: "parameters name=expr [unit] ..."
        if (line.StartsWith("parameters ", StringComparison.OrdinalIgnoreCase) ||
            line.Equals("parameters", StringComparison.OrdinalIgnoreCase))
        {
            if (_currentCell is null)
                throw new CnlReadException(_lineNumber, line, "'parameters' outside 'define' block");
            ParseParameterDeclarations(line["parameters".Length..].TrimStart());
            return true;
        }

        // User-defined expression function: "name(a, b, ...) = expr". Checked before the plain
        // assignment case, whose LHS test requires a bare identifier and so never matches this.
        if (TryParseFunctionDeclaration(line))
            return true;

        // Assignment: "name = expr [unit]"  (no colon in line, has "=", not param=val style)
        if (IsVariableAssignment(line))
        {
            ParseVariableAssignment(line);
            return true;
        }

        // Instance line: "Type:InstName net... [param=val [unit]] ..."
        // Detected by the presence of exactly one ':' before any whitespace
        if (IsInstanceLine(line))
        {
            ParseInstanceLine(line);
            return true;
        }

        return false; // unrecognised — caller skips it
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static bool TryParseMeasurementLine(string rawLine, TestBench tb)
    {
        // Format: "Name = expression [unit] [; comment]"
        int eq = rawLine.IndexOf('=');
        if (eq <= 0) return false;
        var name = rawLine[..eq].Trim();
        if (!IsIdentifier(name)) return false;
        var rest = rawLine[(eq + 1)..].Trim();
        // Strip trailing semicolon comment
        int semi = rest.IndexOf(';');
        if (semi >= 0) rest = rest[..semi].Trim();

        // Extract optional trailing unit token — a bare word that follows the expression.
        // Valid units are single tokens like "dB", "V", "dBm", "%", "GHz", etc. Only when the
        // whole text is not already an expression, and the text before the word is: otherwise
        // "Pout_dBm - Pin" loses its last operand to the unit and leaves "Pout_dBm -".
        string expr = rest;
        string? unit = null;
        int lastSpace = rest.LastIndexOf(' ');
        if (lastSpace >= 0 && !ParsesAsExpression(rest))
        {
            var candidate = rest[(lastSpace + 1)..];
            var before = rest[..lastSpace].Trim();
            if (IsMeasurementUnit(candidate) && ParsesAsExpression(before))
            {
                unit = candidate;
                expr = before;
            }
        }

        tb.Measurements.Add(new Measurement(name, expr, unit));
        return true;
    }

    /// <summary>
    /// Returns true when <paramref name="s"/> looks like a measurement unit token
    /// (a simple word containing only letters, digits, and '%', starting with a letter or '%').
    /// </summary>
    private static bool ParsesAsExpression(string s)
    {
        try { Parser.Parse(s); return true; }
        catch (ExpressionException) { return false; }
    }

    private static bool IsMeasurementUnit(string s) =>
        s.Length > 0 &&
        (char.IsLetter(s[0]) || s[0] == '%') &&
        s.All(c => char.IsLetterOrDigit(c) || c == '%');

    private static bool IsVariableAssignment(string line)
    {
        // A variable assignment looks like: "name = expr [unit]"
        // It must have a single '=' not preceded by another '=' or operator char,
        // and no ':' before the '='.
        int eq = line.IndexOf('=');
        if (eq <= 0) return false;
        int colon = line.IndexOf(':');
        if (colon >= 0 && colon < eq) return false; // instance line
        // The left side must be a simple identifier
        var lhs = line[..eq].Trim();
        return IsIdentifier(lhs);
    }

    private static bool IsInstanceLine(string line)
    {
        // A quoted type — a cell whose name holds a space: "Filter Board":X1 … (CnlWriter.TypeToken).
        if (line.StartsWith('"'))
        {
            int close = line.IndexOf('"', 1);
            return close > 1 && close + 1 < line.Length && line[close + 1] == ':';
        }
        // An instance line has a ':' before the first whitespace
        int space = line.IndexOfAny([' ', '\t']);
        int colon = line.IndexOf(':');
        return colon >= 0 && (space < 0 || colon < space);
    }

    private static bool IsIdentifier(string s)
    {
        if (s.Length == 0) return false;
        if (!char.IsLetter(s[0]) && s[0] != '_') return false;
        return s.All(c => char.IsLetterOrDigit(c) || c == '_');
    }

    // ── Parsers ───────────────────────────────────────────────────────────────

    private void ParseDefine(string line)
    {
        // "define CellName ( P1 P2 ... )"  or  "define CellName (P1 P2)"
        var rest = line["define ".Length..].Trim();

        string cellName;
        List<string> ports = [];

        int paren = rest.IndexOf('(');
        if (paren >= 0)
        {
            cellName = rest[..paren].Trim();
            var portSection = rest[(paren + 1)..];
            int close = portSection.IndexOf(')');
            if (close >= 0) portSection = portSection[..close];
            ports.AddRange(portSection.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
        }
        else
        {
            // No port list
            cellName = rest.Trim();
        }

        _currentCell = new Cell(cellName);
        _currentCell.Ports.AddRange(ports);
    }

    private static bool FirstWordIs(string line, string word)
        => line.StartsWith(word, StringComparison.Ordinal)
           && (line.Length == word.Length || char.IsWhiteSpace(line[word.Length]))
           && !line[word.Length..].TrimStart().StartsWith('=');   // "corner = 3" is a variable

    /// <summary>Where each corner of the open define was written, so a binding that names no parameter — known only
    /// once the whole block is read — is refused naming its own line.</summary>
    private readonly List<(CellCorner Corner, int Line, string Text)> _cornerLines = [];

    /// <summary>
    /// <c>corner &lt;name&gt; &lt;param&gt;=&lt;value&gt; [unit] …</c> inside a define. Refused, naming the line: no name,
    /// the reserved name <c>nominal</c>, a second corner of one name, <c>temp=</c> (a part does not choose its
    /// temperature — the bench does), a parameter bound twice, and (at <c>end</c>) a name the cell does not declare.
    /// </summary>
    private void ParseCellCorner(string line, string rest)
    {
        var tokens = MergeSpacedAssignments(MergeParenthesised(TokeniseLine(rest)));
        if (tokens.Count == 0 || tokens[0].Contains('='))
            throw new CnlReadException(_lineNumber, line, "a corner's name comes first — corner min Cg=0.9 pF.");
        string name = tokens[0];
        if (!IsIdentifier(name))
            throw new CnlReadException(_lineNumber, line, $"'{name}' is not a corner name; a corner's name is one word.");
        if (name.Equals(CellCorner.Nominal, StringComparison.OrdinalIgnoreCase))
            throw new CnlReadException(_lineNumber, line,
                "'nominal' is reserved: it is the cell's own defaults, which every cell has. Name the corner something else.");
        if (_currentCell!.Corners.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new CnlReadException(_lineNumber, line, $"a second corner named '{name}' in cell '{_currentCell.Name}'.");

        var corner = new CellCorner(name);
        for (int i = 1; i < tokens.Count; i++)
        {
            string token = tokens[i];
            int eq = token.IndexOf('=');
            if (eq <= 0)
                throw new CnlReadException(_lineNumber, line, $"'{token}' on a corner line is not a parameter=value binding.");
            string key = token[..eq].Trim(), expr = token[(eq + 1)..].Trim();
            if (key.Equals("temp", StringComparison.OrdinalIgnoreCase))
                throw new CnlReadException(_lineNumber, line,
                    $"corner '{name}' sets temp: a part does not choose its temperature — the bench's corner does.");
            if (expr.Length == 0)
                throw new CnlReadException(_lineNumber, line, $"corner '{name}' gives {key} no value.");
            if (corner.Bindings.Any(b => b.Name == key))
                throw new CnlReadException(_lineNumber, line, $"corner '{name}' binds {key} twice.");
            string? unit = null;
            if (i + 1 < tokens.Count && !tokens[i + 1].Contains('=') && Units.IsRecognizedUnit(tokens[i + 1]))
                unit = tokens[++i];
            corner.Bindings.Add(new ParameterAssignment(key, expr, unit));
        }
        _currentCell.Corners.Add(corner);
        _cornerLines.Add((corner, _lineNumber, line));
    }

    private List<ParameterAssignment> AddInstanceLimits(string path)
    {
        var l = new InstanceLimits(path, []);
        _testBench!.InstanceLimits.Add(l);
        return l.Limits;
    }

    /// <summary>
    /// A limits line's bindings, tokenised as a corner line is: <c>key=value [unit]</c>, a bare word after a value its unit
    /// when it is one. A token that is no binding comes back with an empty expression, for the caller to name — the
    /// <c>.ccell</c> <c>Limits</c> key is read through this too, so a run refuses it rather than a reader dropping it.
    /// </summary>
    public static List<ParameterAssignment> ParseLimits(string text)
    {
        var tokens = MergeSpacedAssignments(MergeParenthesised(TokeniseLine(text)));
        var list = new List<ParameterAssignment>();
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            int eq = t.IndexOf('=');
            if (eq <= 0 || eq == t.Length - 1) { list.Add(new ParameterAssignment(t, "")); continue; }
            string? unit = null;
            if (i + 1 < tokens.Count && !tokens[i + 1].Contains('=') && Units.IsRecognizedUnit(tokens[i + 1]))
                unit = tokens[++i];
            list.Add(new ParameterAssignment(t[..eq].Trim(), t[(eq + 1)..].Trim(), unit));
        }
        return list;
    }

    private void CheckCellCorners()
    {
        foreach (var (corner, lineNo, text) in _cornerLines)
            foreach (var b in corner.Bindings)
                if (!_currentCell!.Parameters.Any(p => p.Name == b.Name))
                    throw new CnlReadException(lineNo, text,
                        $"corner '{corner.Name}' binds {b.Name}, which is not a parameter of cell '{_currentCell.Name}'" +
                        (_currentCell.Parameters.Count == 0 ? " (it declares none)." :
                            $"; it declares {string.Join(", ", _currentCell.Parameters.Select(p => p.Name))}."));
        _cornerLines.Clear();
    }

    private void ParseParameterDeclarations(string rest)
    {
        // "name=expr [unit] name2=expr2 [unit2] ..."
        // Parse left-to-right: each "name=expr" token, then optionally a unit identifier.
        //
        // The trailing word is a unit when Units.IsRecognizedUnit says so — the rule the instance-line
        // and variable-assignment sites already follow. This site alone tested Units.IsKnown, which
        // leaves out the scale-1 base symbols and the measurement units (V, A, W, dB, dBm, %), so
        // `parameters Vds=3 V` silently lost its `V`: the value was the same, but the parameter was
        // not unit-bearing, so a site unit that names it scaled it where a variable `Vds = 3 V` would
        // not, and a reader of the cell could not get its unit back. A `;` comment is stripped first
        // and spaces around `=` are rejoined, as on an instance line; any other bare word is SAID.
        var tokens = MergeSpacedAssignments(MergeParenthesised(TokeniseLine(StripInlineComment(rest))));
        int i = 0;
        while (i < tokens.Count)
        {
            var token = tokens[i];
            int eq = token.IndexOf('=');
            if (eq <= 0)
            {
                _testBench!.ReadWarnings.Add(
                    $"line {_lineNumber}: '{token}' on a 'parameters' line is neither a name=value " +
                    "declaration nor a unit, and was skipped.");
                i++;
                continue;
            }
            var name = token[..eq].Trim();
            var expr = token[(eq + 1)..].Trim();
            string? unit = null;
            // peek next token: if it is a unit, consume it
            if (i + 1 < tokens.Count && !tokens[i + 1].Contains('=') && Units.IsRecognizedUnit(tokens[i + 1]))
            {
                unit = tokens[i + 1];
                i++;
            }
            _currentCell!.Parameters.Add(new ParameterDeclaration(name, expr, unit));
            i++;
        }
    }

    /// <summary>
    /// `name(a, b, ...) = expr` — a user-defined expression function. The expression engine has
    /// supported these since v1 (Evaluator.RegisterFunction); this is the netlist syntax for
    /// declaring one. Distinguished from an ordinary assignment by a parenthesised parameter list
    /// immediately after the name and before the '='.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex RxFunctionDecl =
        new(@"^([A-Za-z_]\w*)\s*\(([^)]*)\)\s*=\s*(.+)$",
            System.Text.RegularExpressions.RegexOptions.Compiled);

    private bool TryParseFunctionDeclaration(string line)
    {
        var m = RxFunctionDecl.Match(line);
        if (!m.Success) return false;

        var parameters = m.Groups[2].Value
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.Trim())
            .ToArray();
        if (parameters.Length == 0 || parameters.Any(a => !IsIdentifier(a)))
            return false;                    // `f() = ...` or `g(2*x) = ...` is not a declaration

        if (_currentCell is not null)
            throw new CnlReadException(_lineNumber, line,
                "user-defined expression functions are only valid at top level, not inside a define block.");

        _testBench!.Functions.Add(new CircuitRF.Core.Expressions.UserFunction(
            m.Groups[1].Value, parameters, m.Groups[3].Value.Trim()));
        return true;

        static bool IsIdentifier(string t)
            => t.Length > 0 && (char.IsLetter(t[0]) || t[0] == '_') && t.All(c => char.IsLetterOrDigit(c) || c == '_');
    }

    private void ParseVariableAssignment(string line)
    {
        int eq = line.IndexOf('=');
        var name = line[..eq].Trim();
        var rest = line[(eq + 1)..].Trim();
        var (expr, unit) = SplitExprUnit(rest);
        var v = new Variable(name, expr, unit);
        if (_currentCell is not null)
            _currentCell.Variables.Add(v);
        else
            _testBench!.GlobalVariables.Add(v);
    }

    // ── SDD-specific line parser ──────────────────────────────────────────────

    // Matches SDD-style equation assignments: I[p,w]=, Q[p,w]=, F[p,w]=, V[p]=, C[n]=,
    // Cport[n]=, In[p,w]=, Nc[p,q]= — used for boundary detection.
    // Single-index forms I[p]= and Q[p]= are also accepted (sugar for I[p,0] and Q[p,1]).
    // Optional whitespace around '=' is allowed (spaced form: I[1,0] = expr).
    //
    // V[p] (the BRANCH equation) was missing here until 2026-09-02, and the way it failed hid it:
    // an SDD line whose ONLY assignment is V[p] never reaches this scanner at all — the generic
    // whitespace-token path handles it, which is why every existing V[p] test passes. Add any other
    // equation to the same line and V[p] stops being a boundary, so the PRECEDING equation swallows
    // "…  V[1]=0" into its own expression text and the line dies with a parse error pointing at a
    // column in an expression the user never wrote.
    //
    // The last alternative is a PLAIN NAME — a per-instance constant the equations reference by name
    // (a device width, a scaling factor). The elaborator resolves it to a number and SddModel binds
    // it in the scope the equations evaluate in, so it has always been a supported parameter; it just
    // could not be WRITTEN beside an equation, failing the same way V[p] did. It is guarded on both
    // sides: `(?<![\w\]])` so it can only start a token, and `=(?!=)` so an `==` inside an
    // unparenthesised comparison is not read as the start of a new assignment (a parenthesised one is
    // already at depth > 0, where the scanner does not look).
    private static readonly Regex SddAssignmentHeader = new(
        @"(I|Q|F|In|Nc)\[\d+(,\d+)?\]\s*(=)|(C(?:port)?)\[\d+\]\s*(=)|H\[\d+\]\s*(=)"
        + @"|V\[\d+\]\s*(=)|(?<![\w\]])[A-Za-z_]\w*\s*=(?!=)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Parse a raw SDD instance line.
    /// Equation expressions may contain whitespace; multiple assignments per line are allowed.
    /// Boundary between assignments: the next I[p,w]= or Q[p,w]= (etc.) at parenthesis-depth zero.
    /// </summary>
    private void ParseSddLine(string rawLine)
    {
        // First token: SDD:Name
        int firstSpace = rawLine.IndexOfAny([' ', '\t']);
        if (firstSpace < 0) return;
        var typeAndName  = rawLine[..firstSpace];
        int colon        = typeAndName.IndexOf(':');
        if (colon < 0) return;
        var instanceName = typeAndName[(colon + 1)..];
        var rest         = rawLine[(firstSpace + 1)..].TrimStart();

        // Find first equation assignment in `rest`.
        int eqStart = FindFirstSddEquation(rest);

        // Everything before the first equation is net names OR scalar param=value tokens.
        // Tokens containing '=' are treated as parameter overrides (e.g. Ports=2), not nets.
        var netSection = eqStart >= 0 ? rest[..eqStart].Trim() : rest;
        var nets       = new List<string>();
        var overrides  = new List<ParameterAssignment>();
        if (netSection.Length > 0)
        {
            foreach (var tok in netSection.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = tok.IndexOf('=');
                if (eq > 0 && eq < tok.Length - 1)
                    overrides.Add(new ParameterAssignment(tok[..eq], tok[(eq + 1)..], null));
                else
                    nets.Add(tok);
            }
        }

        // Parse equation assignments from the remainder.
        if (eqStart >= 0)
            overrides.AddRange(ParseSddEquations(rest[eqStart..]));

        var inst = new Instance(instanceName, "SDD", nets, overrides);
        if (_currentCell is not null)
            _currentCell.Instances.Add(inst);
        else
            _testBench!.Instances.Add(inst);
    }

    /// <summary>
    /// Returns the index of the first SDD equation header (I[p,w]=, Q[p,w]=, …)
    /// at parenthesis-depth zero in <paramref name="text"/>, or -1 if none.
    /// </summary>
    private static int FindFirstSddEquation(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(') { depth++; continue; }
            if (c == ')') { depth--; continue; }
            if (depth > 0) continue;
            var m = SddAssignmentHeader.Match(text, i);
            if (m.Success && m.Index == i) return i;
        }
        return -1;
    }

    /// <summary>
    /// Split <paramref name="eqSection"/> into SDD ParameterAssignments.
    /// Boundaries are I[p,w]=, Q[p,w]=, etc. at parenthesis-depth zero.
    /// Whitespace around '=' is accepted: "I[1,0] = expr" is valid.
    /// </summary>
    private static List<ParameterAssignment> ParseSddEquations(string eqSection)
    {
        var result     = new List<ParameterAssignment>();
        var boundaries = new List<(int HeaderStart, int ExprStart, string Name)>();

        int depth = 0;
        int i = 0;
        while (i < eqSection.Length)
        {
            char c = eqSection[i];
            if (c == '(') { depth++; i++; continue; }
            if (c == ')') { depth--; i++; continue; }
            if (depth == 0)
            {
                var m = SddAssignmentHeader.Match(eqSection, i);
                if (m.Success && m.Index == i)
                {
                    // Assignment name: everything before the optional-whitespace + '='
                    // Find the '=' position in the match to determine where the name ends.
                    int eqPos = m.Value.LastIndexOf('=');
                    string assignName = m.Value[..eqPos].TrimEnd(); // e.g. "I[1,0]"
                    int exprStart = m.Index + m.Length;             // expression starts after '='
                    boundaries.Add((i, exprStart, assignName));
                    i = exprStart;  // skip past the header
                    continue;
                }
            }
            i++;
        }

        // Extract expression text between consecutive boundaries.
        for (int k = 0; k < boundaries.Count; k++)
        {
            var (hStart, exprStart, name) = boundaries[k];
            int exprEnd = k + 1 < boundaries.Count ? boundaries[k + 1].HeaderStart : eqSection.Length;
            var expr = eqSection[exprStart..exprEnd].Trim();
            result.Add(new ParameterAssignment(name, expr));
        }

        return result;
    }

    // ── Z_Port line parser ────────────────────────────────────────────────────

    // Z[i,j]= boundary detection (allows spaces inside the expression).
    private static readonly Regex ZPortAssignmentHeader = new(
        @"Z\[\d+,\d+\]\s*=", RegexOptions.Compiled);

    private static readonly Regex ZPortCountToken = new(
        @"^(?:NumPorts|ZPortCount)\s*=\s*(\d{1,4})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // The noise switch, the one named key a Z_Port line takes beside its count. Never "Noise==…" inside an equation.
    private static readonly Regex ZPortNoiseToken = new(
        @"(?<=^|\s)Noise\s*=\s*(""?\w+""?)(?=\s|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private void ParseZPortLine(string rawLine)
    {
        int firstSpace = rawLine.IndexOfAny([' ', '\t']);
        if (firstSpace < 0) return;
        var typeAndName  = rawLine[..firstSpace];
        int colon        = typeAndName.IndexOf(':');
        if (colon < 0) return;
        var instanceName = typeAndName[(colon + 1)..];
        var rest         = rawLine[(firstSpace + 1)..].TrimStart();

        var noise = ZPortNoiseToken.Match(rest);
        if (noise.Success) rest = rest.Remove(noise.Index, noise.Length).Trim();

        // Find first Z[i,j]= at paren-depth 0.
        int eqStart = FindFirstZPortEquation(rest);
        var netSection = eqStart >= 0 ? rest[..eqStart].Trim() : rest;
        var nets = netSection.Length > 0
            ? netSection.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList()
            : new List<string>();

        // The count follows from the nets, so a stated one is a check, not a net.
        int stated = nets.FindIndex(t => t.Contains('='));
        if (stated >= 0)
        {
            var m = ZPortCountToken.Match(string.Join(' ', nets.Skip(stated)));
            if (!m.Success)
                throw new CnlReadException(_lineNumber, "",
                    $"Z_Port '{instanceName}': '{string.Join(' ', nets.Skip(stated))}' is not a Z[i,j]= equation. "
                  + "The line is its nets, two per port, then Z[i,j]=….");
            nets = nets.Take(stated).ToList();
            if (nets.Count != 2 * int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
                throw new CnlReadException(_lineNumber, "",
                    $"Z_Port '{instanceName}': {m.Value} needs {2 * int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)} nets "
                  + $"(+,− per port); got {nets.Count}.");
        }

        var overrides = new List<ParameterAssignment>();
        if (eqStart >= 0)
            overrides = ParseZPortEquations(rest[eqStart..]);
        if (noise.Success) overrides.Add(new ParameterAssignment(Elaboration.Elaborator.NoiseParamName, noise.Groups[1].Value));

        // 2N nets: port1+, port1−, port2+, port2−, … Arity validated in the Elaborator.
        var inst = new Instance(instanceName, "Z_Port", nets, overrides);
        if (_currentCell is not null)
            _currentCell.Instances.Add(inst);
        else
            _testBench!.Instances.Add(inst);
    }

    private static int FindFirstZPortEquation(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(') { depth++; continue; }
            if (c == ')') { depth--; continue; }
            if (depth > 0) continue;
            var m = ZPortAssignmentHeader.Match(text, i);
            if (m.Success && m.Index == i) return i;
        }
        return -1;
    }

    private static List<ParameterAssignment> ParseZPortEquations(string eqSection)
    {
        var result     = new List<ParameterAssignment>();
        var boundaries = new List<(int HeaderStart, int ExprStart, string Name)>();

        int depth = 0;
        int i = 0;
        while (i < eqSection.Length)
        {
            char c = eqSection[i];
            if (c == '(') { depth++; i++; continue; }
            if (c == ')') { depth--; i++; continue; }
            if (depth == 0)
            {
                var m = ZPortAssignmentHeader.Match(eqSection, i);
                if (m.Success && m.Index == i)
                {
                    int eqPos = m.Value.LastIndexOf('=');
                    string assignName = m.Value[..eqPos].TrimEnd(); // e.g. "Z[1,1]"
                    int exprStart = m.Index + m.Length;
                    boundaries.Add((i, exprStart, assignName));
                    i = exprStart;
                    continue;
                }
            }
            i++;
        }

        for (int k = 0; k < boundaries.Count; k++)
        {
            var (hStart, exprStart, name) = boundaries[k];
            int exprEnd = k + 1 < boundaries.Count ? boundaries[k + 1].HeaderStart : eqSection.Length;
            var expr = eqSection[exprStart..exprEnd].Trim();
            result.Add(new ParameterAssignment(name, expr));
        }

        return result;
    }

    // ── Tuner line parser ─────────────────────────────────────────────────────

    // Z[k]= or G[k]= at paren-depth zero (no spaces in the header itself).
    private static readonly Regex TunerHarmonicHeader = new(
        @"[ZG]\[\d+\]\s*=", RegexOptions.Compiled);

    /// <summary>
    /// Parses "Tuner:Name net0 net1  Z[1]=expr  Z[2]=expr  Zdefault=expr  BiasTee=on  Vbias=expr"
    /// The Z[k]= / G[k]= values may be complex expressions (e.g. 80+j*10).
    /// Uses bracket-depth-zero scanning like ParseZPortLine / ParseSddLine.
    /// </summary>
    private void ParseTunerLine(string rawLine)
    {
        int firstSpace = rawLine.IndexOfAny([' ', '\t']);
        if (firstSpace < 0) return;
        var typeAndName  = rawLine[..firstSpace];
        int colon        = typeAndName.IndexOf(':');
        if (colon < 0) return;
        var instanceName = typeAndName[(colon + 1)..];
        var rest         = rawLine[(firstSpace + 1)..].TrimStart();

        // Find first Z[k]= or G[k]= at paren-depth 0.
        int eqStart = FindFirstTunerHarmonic(rest);
        var netSection = eqStart >= 0 ? rest[..eqStart].Trim() : rest;
        // Net tokens never contain '='. The simple params (Zdefault=, Z0=, BiasTee=, Vbias=) may
        // appear in the net section when Z[1]= is written last (the GUI emits this order); they are
        // captured separately by ParseTunerSimpleParams. Drop them here so they never become bogus
        // nets — two tuners sharing the same param strings would otherwise cross-wire their internals.
        var nets = netSection.Length > 0
            ? netSection.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                        .Where(t => !t.Contains('='))
                        .ToList()
            : [];

        // Parse simple key=value pairs before the harmonic entries.
        // Everything after the first harmonic header uses the bracket-depth scanner.
        var overrides = new List<ParameterAssignment>
        {
            new("TunerName", $"\"{instanceName}\""),
        };

        // First, collect plain params (Zdefault, BiasTee, Vbias, Z0) from the net section
        // (they appear before the harmonic expressions in the canonical form, but may appear anywhere).
        // Re-scan rest for non-bracket key=value pairs.
        overrides.AddRange(ParseTunerSimpleParams(rest, eqStart));

        // Then parse Z[k]= / G[k]= with the bracket-depth scanner.
        if (eqStart >= 0)
            overrides.AddRange(ParseTunerHarmonicEquations(rest[eqStart..]));

        var inst = new Instance(instanceName, "Tuner", nets, overrides);
        if (_currentCell is not null)
            _currentCell.Instances.Add(inst);
        else
            _testBench!.Instances.Add(inst);
    }

    private static int FindFirstTunerHarmonic(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(') { depth++; continue; }
            if (c == ')') { depth--; continue; }
            if (depth > 0) continue;
            var m = TunerHarmonicHeader.Match(text, i);
            if (m.Success && m.Index == i) return i;
        }
        return -1;
    }

    private static List<ParameterAssignment> ParseTunerSimpleParams(string rest, int harmonicStart)
    {
        // Extract simple key=value params that appear BEFORE the first harmonic entry.
        // These are Zdefault=, BiasTee=, Vbias=, Z0=.
        var result = new List<ParameterAssignment>();
        var prefix = harmonicStart >= 0 ? rest[..harmonicStart] : rest;
        var tokens = TokeniseLine(prefix);
        foreach (var tok in tokens)
        {
            if (!tok.Contains('=')) continue;
            int eq = tok.IndexOf('=');
            var key = tok[..eq].Trim();
            var val = tok[(eq + 1)..].Trim();
            // Only accept known non-harmonic params.
            if (key.Equals("Zdefault", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("BiasTee",  StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Vbias",    StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Z0",       StringComparison.OrdinalIgnoreCase))
            {
                // BiasTee is a string value ("on"/"off"); wrap in quotes if not already.
                if (key.Equals("BiasTee", StringComparison.OrdinalIgnoreCase) &&
                    !(val.StartsWith('"')))
                    val = $"\"{val}\"";
                result.Add(new ParameterAssignment(key, val));
            }
        }
        return result;
    }

    private static List<ParameterAssignment> ParseTunerHarmonicEquations(string eqSection)
    {
        var result     = new List<ParameterAssignment>();
        var boundaries = new List<(int HeaderStart, int ExprStart, string Name)>();

        int depth = 0;
        int i = 0;
        while (i < eqSection.Length)
        {
            char c = eqSection[i];
            if (c == '(') { depth++; i++; continue; }
            if (c == ')') { depth--; i++; continue; }
            if (depth == 0)
            {
                var m = TunerHarmonicHeader.Match(eqSection, i);
                if (m.Success && m.Index == i)
                {
                    int eqPos = m.Value.LastIndexOf('=');
                    string assignName = m.Value[..eqPos].TrimEnd(); // e.g. "Z[1]"
                    int exprStart = m.Index + m.Length;
                    boundaries.Add((i, exprStart, assignName));
                    i = exprStart;
                    continue;
                }
            }
            i++;
        }

        for (int k = 0; k < boundaries.Count; k++)
        {
            var (_, exprStart, name) = boundaries[k];
            int exprEnd = k + 1 < boundaries.Count ? boundaries[k + 1].HeaderStart : eqSection.Length;

            // The region contains the harmonic expression value plus any trailing simple params.
            // Harmonic values (80+j*10, 1, 1e-6) have no whitespace; everything after the
            // first whitespace is trailing simple params (Zdefault=, BiasTee=, Vbias=, Z0=).
            var region = eqSection[exprStart..exprEnd].TrimStart();

            // Extract the harmonic expression value (first whitespace-delimited token).
            int ws = region.IndexOfAny([' ', '\t']);
            string harmonicExpr  = ws >= 0 ? region[..ws] : region.TrimEnd();
            string trailingText  = ws >= 0 ? region[(ws + 1)..].TrimStart() : "";

            if (!string.IsNullOrEmpty(harmonicExpr))
                result.Add(new ParameterAssignment(name, harmonicExpr));

            // Extract trailing simple params from the region (Zdefault=, BiasTee=, Vbias=, Z0=).
            // These appear between harmonic values in any order.
            if (!string.IsNullOrEmpty(trailingText))
                result.AddRange(ParseTunerSimpleParamsDirect(trailingText));
        }

        return result;
    }

    /// <summary>
    /// Parses space-delimited key=value tokens for the known simple Tuner params
    /// (Zdefault, BiasTee, Vbias, Z0). Used for tokens that appear anywhere in the
    /// Tuner line (before or after harmonic Z[k]/G[k] entries).
    /// </summary>
    private static List<ParameterAssignment> ParseTunerSimpleParamsDirect(string text)
    {
        var result = new List<ParameterAssignment>();
        var tokens = TokeniseLine(text);
        foreach (var tok in tokens)
        {
            if (!tok.Contains('=')) continue;
            int eq = tok.IndexOf('=');
            var key = tok[..eq].Trim();
            var val = tok[(eq + 1)..].Trim();
            if (!key.Equals("Zdefault", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("BiasTee",  StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("Vbias",    StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("Z0",       StringComparison.OrdinalIgnoreCase))
                continue;
            if (key.Equals("BiasTee", StringComparison.OrdinalIgnoreCase) &&
                !val.StartsWith('"'))
                val = $"\"{val}\"";
            result.Add(new ParameterAssignment(key, val));
        }
        return result;
    }

    // ── Analysis directive validation (AUT-8) ─────────────────────────────────

    /// <summary>
    /// Validates one <c>analysis</c> directive against <see cref="AnalysisDirectiveSchema"/> and
    /// returns it with every key in its canonical spelling. Throws <see cref="CnlReadException"/> —
    /// which carries the line number and the line's own text — on anything the reader does not
    /// understand.
    ///
    /// <para><b>Silence was the defect (AUT-7 R-aut7-0).</b> The parsers below collect
    /// <c>key=value</c> pairs into a dictionary and read the ones they know. A key they did not know
    /// used to be accepted and dropped without a word, so a client that wrote a loadpull-pursuit
    /// directive by copying key names out of a schematic's own analysis block had all twenty-odd of
    /// them discarded, <c>check</c> reported zero errors, and the run failed on one missing key per
    /// attempt. Worse, <c>Unit=GHz</c> on a <c>sparam</c> directive was dropped and the sweep ran in
    /// Hz — a flat, entirely plausible S11 nine orders of magnitude from the band asked for.</para>
    ///
    /// <para><b>Everything wrong on the line is reported at once.</b> A caller that must re-run to
    /// discover the second missing key pays the full cost of a run for each one.</para>
    ///
    /// <para>Returns the line unchanged when it carries no <c>type=</c> at all. That is not an
    /// analysis this reader types, and it has always been carried through as a
    /// <see cref="RawDirective"/> — a <c>.cnl</c> written to be included by another may hold one.</para>
    /// </summary>
    private string PrepareAnalysisDirective(string rawLine, string wholeLine)
    {
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return rawLine;

        string? typeVal = null;
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0) continue;
            if (tokens[i][..eq].Equals("type", StringComparison.OrdinalIgnoreCase))
                typeVal = Unquote(tokens[i][(eq + 1)..]);
        }
        if (typeVal is null) return rawLine;

        var spec = AnalysisDirectiveSchema.Find(typeVal);
        if (spec is null)
            throw new CnlReadException(_lineNumber, wholeLine,
                $"'type={typeVal}' is not an analysis circuitRF knows. It understands: " +
                $"{string.Join(", ", AnalysisDirectiveSchema.TypeTokens)}.");

        var rebuilt   = new List<string>(tokens.Count) { tokens[0] };
        var unknown   = new List<string>();
        var supplied  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            int eq  = tok.IndexOf('=');

            if (eq <= 0)
            {
                // Bare words: the 'log' keyword, a trailing frequency unit ("start=1 GHz"), and the
                // value half of the split spelling ("start= 1 GHz"). Anything else on an analysis
                // line is a key the writer forgot the '=' on, and saying so beats dropping it.
                if (spec.BareWords.Any(b => b.Equals(tok, StringComparison.OrdinalIgnoreCase)) ||
                    Units.IsRecognizedUnit(tok) ||
                    double.TryParse(tok, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out _))
                {
                    if (spec.BareWords.Any(b => b.Equals(tok, StringComparison.OrdinalIgnoreCase)))
                        supplied.Add(tok);
                    else if (DropsUnits.Contains(spec.Type) && GiveUnit(spec, rebuilt, tok, tokens, wholeLine)) continue;
                    rebuilt.Add(tok);
                    continue;
                }
                unknown.Add(tok);
                continue;
            }

            var written = tok[..eq];
            var value   = tok[(eq + 1)..];
            if (AnalysisDirectiveSchema.ResolveKey(spec, written) is not { } canonical)
            {
                unknown.Add(written);
                continue;
            }

            // The TYPE's value is canonicalised as well as its key. Resolving `type=lpp` for
            // validation and then handing the parsers the alias would leave every one of them
            // declining it, and the directive would fall through to a RawDirective — which is the
            // exact silence R-aut8-2 is about, moved one step later.
            if (canonical.Equals("type", StringComparison.OrdinalIgnoreCase))
                value = spec.Type;

            supplied.Add(canonical);
            rebuilt.Add(canonical + "=" + value);
        }

        var missing = new List<string>();
        foreach (var key in spec.Keys)
        {
            if (!key.Required || key.Indexed) continue;
            if (!IsSupplied(key.Name)) missing.Add(key.Name);
        }
        foreach (var group in spec.RequiredOneOf)
            if (!group.Any(IsSupplied))
                missing.Add(string.Join(" or ", group));

        if (unknown.Count > 0 || missing.Count > 0)
        {
            var parts = new List<string>();
            if (unknown.Count > 0)
                parts.Add($"analysis '{tokens[0]}' (type={spec.Type}) carries " +
                          (unknown.Count == 1 ? "a key" : $"{unknown.Count} keys") +
                          $" this reader does not understand: {string.Join(", ", unknown)}");
            if (missing.Count > 0)
                parts.Add($"analysis '{tokens[0]}' (type={spec.Type}) needs " +
                          (missing.Count == 1 ? "a key it does not have" : $"{missing.Count} keys it does not have") +
                          $": {string.Join(", ", missing)}");
            parts.Add($"The keys type={spec.Type} takes are: " +
                      $"{string.Join(", ", AnalysisDirectiveSchema.KeyNamesForMessage(spec))}.");
            throw new CnlReadException(_lineNumber, wholeLine, string.Join(". ", parts));
        }

        return string.Join(" ", rebuilt);

        // A key written but left blank is a key the directive does not have. The engine has always
        // treated it that way — an empty LoadTuner= is the refusal LoadpullEngine raises — and
        // reporting it here is what turns that into one line at parse time instead of one run.
        bool IsSupplied(string name)
        {
            if (!supplied.Contains(name)) return false;
            foreach (var t in rebuilt)
            {
                int e = t.IndexOf('=');
                if (e <= 0) continue;
                if (!t[..e].Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                return Unquote(t[(e + 1)..]).Trim().Length > 0;
            }
            return true;   // a bare keyword, which carries no value to be blank
        }
    }

    /// <summary>The types whose own parsers read no unit standing after a number.</summary>
    private static readonly HashSet<string> DropsUnits = new(["hb", "loadpull", "loadpull_pursuit", "parametric_sweep", "env", "trl", "fields"], StringComparer.Ordinal);

    /// <summary>
    /// "Tone=2 GHz" on a type whose parser reads the unit from a key of its own: the unit is put there. Passed on as a bare word it was
    /// dropped without a message, and the run was at 2 Hz. False leaves the word where it is: it scales nothing (V, dBm), or follows no number.
    /// </summary>
    private bool GiveUnit(AnalysisDirectiveSpec spec, List<string> rebuilt, string unit, IReadOnlyList<string> tokens, string wholeLine)
    {
        string last = rebuilt[^1];
        int eq = last.IndexOf('=');
        if (Units.Scale(unit) is null or 1.0 || eq <= 0
            || !double.TryParse(last[(eq + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            return false;
        string key = last[..eq];
        int bracket = key.IndexOf('[');
        string own = bracket > 0 ? key[..bracket] + "Unit" + key[bracket..] : key + "Unit";
        // a key of its own, else the one its sweep shares (SSStart and SSUnit; Start and Unit)
        string? unitKey = AnalysisDirectiveSchema.ResolveKey(spec, own)
                          ?? (key.StartsWith("SS", StringComparison.Ordinal) ? AnalysisDirectiveSchema.ResolveKey(spec, "SSUnit")
                              : key is "Start" or "Stop" or "Step" ? AnalysisDirectiveSchema.ResolveKey(spec, "Unit") : null);
        if (unitKey is null) { rebuilt[^1] = last + unit; return true; }      // read as "10us" is, or refused by name
        string? stated = rebuilt.Concat(tokens).Where(t => t.StartsWith(unitKey + "=", StringComparison.OrdinalIgnoreCase))
                                .Select(t => Unquote(t[(unitKey.Length + 1)..])).FirstOrDefault();
        if (stated is null) rebuilt.Insert(rebuilt.Count - 1, unitKey + "=" + unit);
        else if (!stated.Equals(unit, StringComparison.OrdinalIgnoreCase))
            throw new CnlReadException(_lineNumber, wholeLine, $"analysis '{tokens[0]}' gives {key} in {unit} and {unitKey}={stated}. Write one unit.");
        return true;
    }

    private static string Unquote(string s)
        => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    // ── Shared enabled-flag parser ────────────────────────────────────────────

    /// <summary>
    /// Reads <c>enabled=false</c> from <paramref name="tokens"/>.
    /// Returns <c>false</c> only when the key is present and its value is exactly "false"
    /// (case-insensitive). Absent or any other value → <c>true</c> (default-enabled).
    /// </summary>
    private static bool ParseEnabledToken(IReadOnlyList<string> tokens)
    {
        foreach (var t in tokens)
        {
            int eq = t.IndexOf('=');
            if (eq <= 0) continue;
            if (t[..eq].Equals("enabled", StringComparison.OrdinalIgnoreCase))
                return !t[(eq + 1)..].Trim('"').Equals("false", StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    /// <summary>
    /// brief-sdl-6 R-sdl6-1: <c>model=</c> and <c>emSetup=</c> are legal on every directive, so they are read once here,
    /// onto the analysis the line just added or extended, rather than by each typed parser. Only a key the line states
    /// is applied, so the second segment of a multi-segment S-parameter analysis does not reset the first's.
    /// </summary>
    private static void ApplyModelTokens(TestBench tb, string rawLine)
    {
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return;
        string? model = null, emSetup = null, snpAs = null;
        foreach (var t in tokens)
        {
            int eq = t.IndexOf('=');
            if (eq <= 0) continue;
            string key = t[..eq];
            if (key.Equals("model", StringComparison.OrdinalIgnoreCase)) model = t[(eq + 1)..];
            else if (key.Equals("emSetup", StringComparison.OrdinalIgnoreCase)) emSetup = Unquote(t[(eq + 1)..]);
            else if (key.Equals("SnpAs", StringComparison.OrdinalIgnoreCase)) snpAs = Unquote(t[(eq + 1)..]);
        }
        if (model is null && emSetup is null && snpAs is null) return;
        if (tb.Analyses.LastOrDefault(a => a.Name == tokens[0]) is not { } analysis) return;
        // A value that is neither spelling still runs by circuit models (a mistyped switch must not start EM solves), but
        // it is said: EM is never left out without a word.
        if (model is not null && analysis is not DpdAnalysis && Unquote(model).Trim() is var spelled   // a dpd line's model is its predistorter's
            && !spelled.Equals("em", StringComparison.OrdinalIgnoreCase) && !spelled.Equals("circuit", StringComparison.OrdinalIgnoreCase))
            tb.ReadWarnings.Add($"analysis '{analysis.Name}': model={spelled} is neither circuit nor em; it runs by circuit models.");
        if (model is not null) analysis.Model = Analysis.ParseModel(model);
        if (emSetup is { Length: > 0 }) analysis.EmSetup = emSetup;
        if (snpAs is not null) analysis.SnpAs = snpAs.Trim();
    }

    // ── Loadpull analysis directive parser ────────────────────────────────────

    /// <summary>
    /// Attempts to parse a "Name type=dc ..." directive into a <see cref="DcAnalysis"/>.
    /// Returns false if it is not a type=dc directive.
    /// </summary>
    private static bool TryParseDcDirective(string rawLine, out DcAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;

        string analysisName = tokens[0];
        bool isDc = false;
        string solver = Analysis.SolverNative;
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq > 0)
            {
                string key = tokens[i][..eq];
                string val = tokens[i][(eq + 1)..];
                if (key.Equals("type", StringComparison.OrdinalIgnoreCase) &&
                    val.Equals("dc", StringComparison.OrdinalIgnoreCase))
                    isDc = true;
                else if (key.Equals("Solver", StringComparison.OrdinalIgnoreCase))
                    solver = val.Trim('"');
            }
        }

        if (!isDc) return false;
        result = new DcAnalysis(analysisName) { Enabled = ParseEnabledToken(tokens), Solver = solver };
        return true;
    }

    /// <summary>
    /// brief-sar-9 — a "Name type=fields block=… freq=… …" directive as a <see cref="FieldsAnalysis"/>. Returns false if it is
    /// not a type=fields directive (PrepareAnalysisDirective has already canonicalised every key and refused unknown ones).
    /// </summary>
    private static bool TryParseFieldsDirective(string rawLine, out FieldsAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq > 0) kv[tokens[i][..eq]] = tokens[i][(eq + 1)..].Trim('"');
        }
        if (!kv.TryGetValue("type", out var type) || AnalysisDirectiveSchema.Find(type)?.Type != "fields") return false;
        result = new FieldsAnalysis(tokens[0])
        {
            Block       = kv.GetValueOrDefault("block", ""),
            FreqExpr    = kv.GetValueOrDefault("freq", ""),
            FreqUnit    = kv.GetValueOrDefault("freqUnit") ?? kv.GetValueOrDefault("Unit") ?? "Hz",
            DriveExpr   = kv.GetValueOrDefault("drive", "1"),
            WeightsExpr = kv.GetValueOrDefault("weights", ""),
            Norm        = kv.GetValueOrDefault("norm", FieldsAnalysis.NormAccepted),
            AverageExpr = kv.GetValueOrDefault("average", "yes"),
            Waves       = kv.GetValueOrDefault("waves", ""),
            HarmonicExpr = kv.GetValueOrDefault("harmonic", ""),
            DirsExpr    = kv.GetValueOrDefault("dirs", ""),
            CutsExpr    = kv.GetValueOrDefault("cuts", ""),
            Enabled     = ParseEnabledToken(tokens),
        };
        return true;
    }

    /// <summary>
    /// brief-trn-1 — a "Name type=tran Stop=… [Step=…] …" directive as a <see cref="TransientAnalysis"/>. Every value is kept as
    /// written and resolved at run time (PrepareAnalysisDirective has already canonicalised the keys and refused unknown ones).
    /// </summary>
    private static bool TryParseTranDirective(string rawLine, out TransientAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? last = null;
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0)
            {
                // "Stop=10 ns": a unit standing alone belongs to the number before it. Skipped, it left Stop=10 — ten
                // SECONDS, with no message (PrepareAnalysisDirective lets a recognised unit through as a bare word).
                if (last is not null && Units.IsRecognizedUnit(tokens[i]) &&
                    double.TryParse(kv[last], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                    kv[last] += tokens[i];
                continue;
            }
            string val = tokens[i][(eq + 1)..];
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"') val = val[1..^1];
            kv[last = tokens[i][..eq]] = val;
        }
        if (!kv.TryGetValue("type", out var type) || AnalysisDirectiveSchema.Find(type)?.Type != "tran") return false;
        result = new TransientAnalysis(tokens[0])
        {
            StopExpr      = kv.GetValueOrDefault("Stop", ""),
            StepExpr      = kv.GetValueOrDefault("Step", ""),
            StartExpr     = kv.GetValueOrDefault("Start", "0"),
            MaxStepExpr   = kv.GetValueOrDefault("MaxStep", "auto"),
            Method        = kv.GetValueOrDefault("Method", TransientAnalysis.MethodTrap),
            RelTolExpr    = kv.GetValueOrDefault("RelTol", "1e-3"),
            VTolExpr      = kv.GetValueOrDefault("VTol", "1e-6"),
            ITolExpr      = kv.GetValueOrDefault("ITol", "1e-12"),
            InitialState  = kv.GetValueOrDefault("InitialState", TransientAnalysis.InitialOp),
            IcExpr        = kv.GetValueOrDefault("IC", ""),
            Solver        = kv.GetValueOrDefault("Solver", TransientAnalysis.SolverNative),
            SaveSteps     = kv.GetValueOrDefault("SaveSteps", Analysis.NoiseDefault),
            MaxStepsExpr  = kv.GetValueOrDefault("MaxSteps", TransientAnalysis.MaxStepsDefault),
            SpiceOptions  = kv.GetValueOrDefault("SpiceOptions", ""),
            SpiceLines    = kv.GetValueOrDefault("SpiceLines", TransientAnalysis.SpiceLinesDefault),
            SpiceLineFreq = kv.GetValueOrDefault("SpiceLineFreq", TransientAnalysis.SpiceLineFreqDefault),
            SpiceFit      = kv.GetValueOrDefault("SpiceFit", TransientAnalysis.SpiceFitDefault),
            NoiseExpr     = kv.GetValueOrDefault("Noise", Analysis.NoiseDefault),
            NoiseFMaxExpr = kv.GetValueOrDefault("NoiseFMax", ""),
            NoiseSeedExpr = kv.GetValueOrDefault("NoiseSeed", TransientAnalysis.NoiseSeedDefault),
            Store         = kv.GetValueOrDefault("Store", TransientAnalysis.StoreAuto),
            StoreHarmExpr = kv.GetValueOrDefault("StoreHarm", TransientAnalysis.StoreHarmDefault),
            MeasureFromExpr = kv.GetValueOrDefault("MeasureFrom", TransientAnalysis.MeasureFromDefault),
            Enabled       = ParseEnabledToken(tokens),
        };
        return true;
    }

    /// <summary>
    /// brief VCK-4 — a "Name type=ac Start=… Stop=… (Points=… | Step=…) [Log=yes]" directive as an <see cref="AcAnalysis"/>; the sweep is
    /// read as an S-parameter directive's is.
    /// </summary>
    private static bool TryParseAcDirective(string rawLine, out CircuitRF.Core.Design.AcAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;
        var kv   = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bare = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq > 0)
            {
                string val = tokens[i][(eq + 1)..];
                if (val.Length >= 2 && val[0] == '"' && val[^1] == '"') val = val[1..^1];
                kv[tokens[i][..eq]] = val;
            }
            else bare.Add(tokens[i]);
        }
        if (!kv.TryGetValue("type", out var type) || AnalysisDirectiveSchema.Find(type)?.Type != "ac") return false;
        result = new CircuitRF.Core.Design.AcAnalysis(tokens[0], ReadFrequencySpec(tokens, kv, bare, "Points"))
        {
            Enabled = ParseEnabledToken(tokens),
            Solver  = kv.GetValueOrDefault("Solver", CircuitRF.Core.Design.Analysis.SolverNative),
        };
        return true;
    }

    /// <summary>
    /// docs/design/dpd.md §7 — a "Name type=dpd [Key=value …]" directive as a <see cref="DpdAnalysis"/>: every key of
    /// <see cref="DpdAnalysis.Keys"/> is kept as written and resolved at run time.
    /// </summary>
    private static bool TryParseDpdDirective(string rawLine, out DpdAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? last = null;
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0)
            {
                if (last is not null && Units.IsRecognizedUnit(tokens[i]) &&
                    double.TryParse(kv[last], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                    kv[last] += tokens[i];
                continue;
            }
            string val = tokens[i][(eq + 1)..];
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"') val = val[1..^1];
            kv[last = tokens[i][..eq]] = val;
        }
        if (!kv.TryGetValue("type", out var type) || AnalysisDirectiveSchema.Find(type)?.Type != "dpd") return false;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in DpdAnalysis.Keys)
            if (kv.TryGetValue(k.Name, out var v)) values[k.Name] = v;
        result = new DpdAnalysis(tokens[0]) { Values = values, Enabled = ParseEnabledToken(tokens) };
        return true;
    }

    /// <summary>
    /// brief-de-4 — a "Name type=trl thru=… reflect=… line=… reflectType=… [fixtureA=…] [fixtureB=…]" directive as a
    /// <see cref="TrlAnalysis"/>. The fixture paths are kept as written: they resolve at run time exactly as an SnP's File does.
    /// </summary>
    /// <summary>
    /// Brief NZ-9 — a "Name type=osc Fguess=… [Probe=…] [Fstart=…] [Fstop=…] [Unit=…] [MaxHarm=…] [FFTOverSample=…] [Tol=…]
    /// [Aguess=…]" directive as an <see cref="OscillatorAnalysis"/>. Every value is kept as written and resolved at run time.
    /// </summary>
    private bool TryParseOscDirective(string rawLine, out OscillatorAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? last = null;
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq > 0) kv[last = tokens[i][..eq]] = tokens[i][(eq + 1)..].Trim('"');
            // Brief NZ-10: "PnStart=100 Hz" — a frequency unit standing alone belongs to the offset before it.
            else if (last is not null && last.StartsWith("Pn", StringComparison.OrdinalIgnoreCase) && IsOffsetUnit(tokens[i]))
                kv[last] = kv[last] + " " + tokens[i];
        }
        if (!kv.TryGetValue("type", out var type) || AnalysisDirectiveSchema.Find(type)?.Type != "osc") return false;
        result = new OscillatorAnalysis(tokens[0])
        {
            Probe             = kv.GetValueOrDefault("Probe", ""),
            // brief TRN-8: Fguess is optional with InitialGuess=transient; blank when absent, and the engine refuses a blank one
            // otherwise.
            FguessExpr        = kv.GetValueOrDefault("Fguess", ""),
            FstartExpr        = kv.GetValueOrDefault("Fstart", ""),
            FstopExpr         = kv.GetValueOrDefault("Fstop", ""),
            Unit              = kv.GetValueOrDefault("Unit", "GHz"),
            MaxHarmonicExpr   = kv.GetValueOrDefault("MaxHarm", "7"),
            FFTOverSampleExpr = kv.GetValueOrDefault("FFTOverSample", "1"),
            TolExpr           = kv.GetValueOrDefault("Tol", "1e-6"),
            AguessExpr        = kv.GetValueOrDefault("Aguess", ""),
            PhaseNoise        = IsYes(kv.GetValueOrDefault("PhaseNoise", "no")),
            PnStartExpr       = kv.GetValueOrDefault("PnStart", OscillatorAnalysis.DefaultPnStart),
            PnStopExpr        = kv.GetValueOrDefault("PnStop", OscillatorAnalysis.DefaultPnStop),
            PnNptsExpr        = kv.GetValueOrDefault("PnNpts", OscillatorAnalysis.DefaultPnNpts),
            PnLog             = IsYes(kv.GetValueOrDefault("PnLog", "yes")),
            PnPortExpr        = kv.GetValueOrDefault("PnPort", ""),
            InitialGuess      = kv.GetValueOrDefault("InitialGuess", CircuitRF.Core.Design.Analysis.InitialGuessDc),
            SeedTolExpr       = kv.GetValueOrDefault("SeedTol", CircuitRF.Core.Design.Analysis.SeedTolDefault),
            SeedPeriodsExpr   = kv.GetValueOrDefault("SeedPeriods", CircuitRF.Core.Design.Analysis.SeedPeriodsDefault),
            SeedFastBias      = kv.GetValueOrDefault("SeedFastBias", CircuitRF.Core.Design.Analysis.SeedFastBiasDefault),
            KickVExpr         = kv.GetValueOrDefault("KickV", CircuitRF.Core.Design.Analysis.KickVDefault),
            Solver            = kv.GetValueOrDefault("Solver", CircuitRF.Core.Design.Analysis.SolverNative),
            Method            = kv.GetValueOrDefault("Method", ""),
            TStab             = kv.GetValueOrDefault("TStab", ""),
            Enabled           = ParseEnabledToken(tokens),
        };
        return true;

        static bool IsYes(string v) => v.Trim().ToLowerInvariant() is "yes" or "true" or "1" or "on";
        static bool IsOffsetUnit(string t) => t.Equals("Hz", StringComparison.OrdinalIgnoreCase) || t.Equals("kHz", StringComparison.OrdinalIgnoreCase)
                                              || t.Equals("MHz", StringComparison.OrdinalIgnoreCase) || t.Equals("GHz", StringComparison.OrdinalIgnoreCase);
        // (mHz matches the MHz test above case-insensitively; OscEngine reads the prefix's case.)
    }

    private bool TryParseTrlDirective(string rawLine, out TrlAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq > 0) kv[tokens[i][..eq]] = tokens[i][(eq + 1)..].Trim('"');
        }
        if (!kv.TryGetValue("type", out var type) || AnalysisDirectiveSchema.Find(type)?.Type != "trl") return false;
        string rt = kv.GetValueOrDefault("reflectType", TrlAnalysis.ReflectShort).Trim();
        if (!rt.Equals(TrlAnalysis.ReflectOpen, StringComparison.OrdinalIgnoreCase) && !rt.Equals(TrlAnalysis.ReflectShort, StringComparison.OrdinalIgnoreCase))
            throw new CnlReadException(_lineNumber, rawLine, $"TRL '{tokens[0]}': reflectType={rt}; it is open or short.");
        result = new TrlAnalysis(tokens[0])
        {
            Thru        = kv.GetValueOrDefault("thru", ""),
            Reflect     = kv.GetValueOrDefault("reflect", ""),
            Line        = kv.GetValueOrDefault("line", ""),
            ReflectType = rt.ToLowerInvariant(),
            FixtureA    = kv.GetValueOrDefault("fixtureA", ""),
            FixtureB    = kv.GetValueOrDefault("fixtureB", ""),
            Enabled     = ParseEnabledToken(tokens),
        };
        return true;
    }

    /// <summary>
    /// Attempts to parse a "Name type=loadpull_pursuit key=value ..." directive.
    /// Returns false if it is not a type=loadpull_pursuit directive.
    /// </summary>
    private static bool TryParseLoadpullPursuitDirective(string rawLine, string? sourceDirectory,
        out CircuitRF.Core.Design.LoadpullPursuitAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;

        string analysisName = tokens[0];
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0) continue;
            string key = tokens[i][..eq];
            string val = tokens[i][(eq + 1)..];
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                val = val[1..^1];
            kv[key] = val;
        }

        if (!kv.TryGetValue("type", out var typeVal) ||
            !typeVal.Equals("loadpull_pursuit", StringComparison.OrdinalIgnoreCase))
            return false;

        // Resolve OutputGrid path if provided.
        string? outputGrid = kv.GetValueOrDefault("OutputGrid");
        if (!string.IsNullOrEmpty(outputGrid) && sourceDirectory is not null &&
            !Path.IsPathRooted(outputGrid))
            outputGrid = Path.GetFullPath(Path.Combine(sourceDirectory, outputGrid));

        result = new CircuitRF.Core.Design.LoadpullPursuitAnalysis(analysisName)
        {
            ToneExpr              = kv.GetValueOrDefault("Tone",                "0"),
            ToneUnit              = kv.GetValueOrDefault("ToneUnit",            "Hz"),
            MaxHarmonicExpr       = kv.GetValueOrDefault("MaxHarm",             "5"),
            LoadTunerName         = kv.GetValueOrDefault("LoadTuner",           ""),
            SourceTunerName       = kv.GetValueOrDefault("SourceTuner",         ""),
            SweepExpr             = kv.GetValueOrDefault("Sweep",               "Load"),
            TuneHarmExpr          = kv.GetValueOrDefault("TuneHarm",            "1"),
            CompressionExpr       = kv.GetValueOrDefault("Compression",         "3"),
            GainTypeExpr          = kv.GetValueOrDefault("GainType",            "Gt"),
            PinStartExpr          = kv.GetValueOrDefault("PinStart",            "-20"),
            PinStepExpr           = kv.GetValueOrDefault("PinStep",             "1"),
            PinMaxExpr            = kv.GetValueOrDefault("PinMax",              "10"),
            TickleExpr            = kv.GetValueOrDefault("Tickle",              "-50"),
            MaxIterExpr           = kv.GetValueOrDefault("MaxIter",             "100"),
            FFTOverSampleExpr     = kv.GetValueOrDefault("FFTOverSample",       "1"),
            TolExpr               = kv.GetValueOrDefault("Tol",                 "1e-6"),
            DriveSteppingExpr     = kv.GetValueOrDefault("DriveStepping",       "IfNecessary"),
            GuardHarmonicExpr     = kv.GetValueOrDefault("GuardHarmonic",       "0"),
            ContinuityMarginExpr  = kv.GetValueOrDefault("ContinuityMargin",    "3"),
            WorkersExpr           = kv.GetValueOrDefault("Workers",             "0"),
            // Noise figure at each rung (brief NZ-6): every default leaves the run as it was.
            NoiseExpr         = kv.GetValueOrDefault("Noise",         CircuitRF.Core.Design.Analysis.NoiseDefault),
            NoiseFreqExpr     = kv.GetValueOrDefault("NoiseFreq",     ""),
            NoiseFreqUnit     = kv.GetValueOrDefault("NoiseFreqUnit", "Hz"),
            NoiseInExpr       = kv.GetValueOrDefault("NoiseIn",       ""),
            NoiseOutExpr      = kv.GetValueOrDefault("NoiseOut",      ""),
            NoiseSidebandExpr = kv.GetValueOrDefault("NoiseSideband", CircuitRF.Core.Design.HarmonicBalanceAnalysis.NoiseSidebandDefault),
            EffTypeExpr           = kv.GetValueOrDefault("EffType",             "DE"),
            ZsourceOBOExpr        = kv.GetValueOrDefault("ZsourceOBO",          "5"),
            SearchMethodExpr      = kv.GetValueOrDefault("SearchMethod",         "SteepestAscent"),
            ZstartExpr            = kv.GetValueOrDefault("Zstart",               "50"),
            OutputGridPath        = outputGrid,
            Vswr1Expr             = kv.GetValueOrDefault("VSWR1",               "1.5"),
            Vswr1ResolutionExpr   = kv.GetValueOrDefault("VSWR1_resolution",    "4"),
            Vswr2Expr             = kv.GetValueOrDefault("VSWR2",               "3"),
            Vswr2ResolutionExpr   = kv.GetValueOrDefault("VSWR2_resolution",    "4"),
            KeepNonconvergingExpr        = kv.GetValueOrDefault("keepNonconvergingPoints", "false"),
            NonconvergentVswrExpr        = kv.GetValueOrDefault("nonconvergentVSWR",        "1.05"),
            CreateLoadpullResultExpr     = kv.GetValueOrDefault("CreateLoadpullResult",     "true"),
            LoadpullResultZsourceExpr    = kv.GetValueOrDefault("LoadpullResultZsource",    "MXE"),
            SourceDirectory              = sourceDirectory,
            Enabled                      = ParseEnabledToken(tokens),
        };
        return true;
    }

    /// Attempts to parse a "Name type=loadpull key=value ..." directive.
    /// Returns false if it is not a type=loadpull directive.
    /// </summary>
    private static bool TryParseLoadpullDirective(string rawLine, string? sourceDirectory,
        out CircuitRF.Core.Design.LoadpullAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;

        string analysisName = tokens[0];

        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0) continue;
            string key = tokens[i][..eq];
            string val = tokens[i][(eq + 1)..];
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                val = val[1..^1];
            kv[key] = val;
        }

        if (!kv.TryGetValue("type", out var typeVal) ||
            !typeVal.Equals("loadpull", StringComparison.OrdinalIgnoreCase))
            return false;

        // Resolve Grid path relative to the source directory (like SnP File= resolution).
        string gridPath = kv.GetValueOrDefault("Grid", "");
        if (!string.IsNullOrEmpty(gridPath) && !CircuitRF.Core.Design.LoadpullGridText.Is(gridPath) && sourceDirectory is not null &&
            !Path.IsPathRooted(gridPath))
            gridPath = Path.GetFullPath(Path.Combine(sourceDirectory, gridPath));

        result = new CircuitRF.Core.Design.LoadpullAnalysis(analysisName)
        {
            ToneExpr          = kv.GetValueOrDefault("Tone",           "0"),
            ToneUnit          = kv.GetValueOrDefault("ToneUnit",       "Hz"),
            MaxHarmonicExpr   = kv.GetValueOrDefault("MaxHarm",        "5"),
            LoadTunerName     = kv.GetValueOrDefault("LoadTuner",      ""),
            SourceTunerName   = kv.GetValueOrDefault("SourceTuner",    ""),
            SweepExpr         = kv.GetValueOrDefault("Sweep",          "Load"),
            TuneHarmExpr      = kv.GetValueOrDefault("TuneHarm",       "1"),
            GridPath          = gridPath,
            CompressionExpr   = kv.GetValueOrDefault("Compression",    "3"),
            GainTypeExpr      = kv.GetValueOrDefault("GainType",       "Gt"),
            PinStartExpr      = kv.GetValueOrDefault("PinStart",       "-20"),
            PinStepExpr       = kv.GetValueOrDefault("PinStep",        "1"),
            PinMaxExpr        = kv.GetValueOrDefault("PinMax",         "10"),
            TickleExpr        = kv.GetValueOrDefault("Tickle",         "-50"),
            MaxIterExpr       = kv.GetValueOrDefault("MaxIter",        "100"),
            FFTOverSampleExpr = kv.GetValueOrDefault("FFTOverSample",  "1"),
            TolExpr           = kv.GetValueOrDefault("Tol",            "1e-6"),
            DriveSteppingExpr = kv.GetValueOrDefault("DriveStepping", "IfNecessary"),
            GuardHarmonicExpr = kv.GetValueOrDefault("GuardHarmonic", "0"),
            ContinuityMarginExpr = kv.GetValueOrDefault("ContinuityMargin", "3"),
            WorkersExpr          = kv.GetValueOrDefault("Workers",          "0"),
            ToneSpacingExpr      = kv.GetValueOrDefault("ToneSpacing",      ""),
            ToneSpacingUnit      = kv.GetValueOrDefault("ToneSpacingUnit",  "Hz"),
            MaxMixOrderExpr      = kv.GetValueOrDefault("MaxMixOrder",      "5"),
            // Noise figure at each rung (brief NZ-6): every default leaves the run as it was.
            NoiseExpr         = kv.GetValueOrDefault("Noise",         CircuitRF.Core.Design.Analysis.NoiseDefault),
            NoiseFreqExpr     = kv.GetValueOrDefault("NoiseFreq",     ""),
            NoiseFreqUnit     = kv.GetValueOrDefault("NoiseFreqUnit", "Hz"),
            NoiseInExpr       = kv.GetValueOrDefault("NoiseIn",       ""),
            NoiseOutExpr      = kv.GetValueOrDefault("NoiseOut",      ""),
            NoiseSidebandExpr = kv.GetValueOrDefault("NoiseSideband", CircuitRF.Core.Design.HarmonicBalanceAnalysis.NoiseSidebandDefault),
            SourceDirectory   = sourceDirectory,
            Enabled           = ParseEnabledToken(tokens),
        };
        return true;
    }

    // ── S-parameter analysis directive parser ─────────────────────────────────

    /// <summary>
    /// Attempts to parse a "Name type=sparam [log] start=expr stop=expr (step=expr | npts=N)" directive
    /// into a typed <see cref="SParameterAnalysis"/> with one sweep segment.
    /// Returns false if it is not a type=sparam directive.
    ///
    /// Supported key=value pairs:
    ///   start, stop          — expression strings (Hz) or value + optional unit token (GHz/MHz/kHz/Hz)
    ///   step                 — step-size expression (Hz) or value + optional unit token → StepSize mode
    ///   npts                 — integer point count → PointCount mode
    ///   log                  — bare keyword or log=true → SweepKind.Log
    ///
    /// When both step and npts are absent, defaults to step=1e8 (100 MHz) to match legacy behaviour.
    /// </summary>
    private static bool TryParseSParamDirective(string rawLine,
        out CircuitRF.Core.Design.SParameterAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;

        string analysisName = tokens[0];

        // Collect key=value pairs and bare keywords.
        var kv   = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bare = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq > 0)
            {
                string key = tokens[i][..eq];
                string val = tokens[i][(eq + 1)..];
                // Strip surrounding quotes
                if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                    val = val[1..^1];
                kv[key] = val;
            }
            else
            {
                bare.Add(tokens[i]);
            }
        }

        if (!kv.TryGetValue("type", out var typeVal) ||
            !typeVal.Equals("sparam", StringComparison.OrdinalIgnoreCase))
            return false;

        var freqSpec = ReadFrequencySpec(tokens, kv, bare, "npts");

        result = new CircuitRF.Core.Design.SParameterAnalysis(analysisName, freqSpec)
        {
            Enabled = ParseEnabledToken(tokens),
            MarginThresholdExpr = kv.GetValueOrDefault(
                "MarginThreshold", CircuitRF.Core.Design.Analysis.MarginThresholdDefault),
            NdfExpr = kv.GetValueOrDefault("NDF", CircuitRF.Core.Design.Analysis.NdfDefault),
            PassiveVarsExpr   = kv.GetValueOrDefault("PassiveVars", ""),
            PassiveParamsExpr = kv.GetValueOrDefault("PassiveParams", ""),
            NoiseExpr = kv.GetValueOrDefault("Noise", CircuitRF.Core.Design.Analysis.NoiseDefault),
            NoiseContribExpr = kv.GetValueOrDefault("NoiseContrib", CircuitRF.Core.Design.Analysis.NoiseContribDefault),
            Solver = kv.GetValueOrDefault("Solver", CircuitRF.Core.Design.Analysis.SolverNative),
        };
        return true;
    }

    /// <summary>
    /// The frequency sweep of an <c>sparam</c> or <c>ac</c> directive — one reading, so the two spell a band identically (brief VCK-4
    /// R-vck4-1: "the same units handling"). <paramref name="nptsKey"/> is the point-count key (<c>npts</c>, or <c>Points</c> on ac).
    /// </summary>
    private static FrequencySpec ReadFrequencySpec(IReadOnlyList<string> tokens, Dictionary<string, string> kv,
                                                   HashSet<string> bare, string nptsKey)
    {
        // Resolve optional frequency-unit suffix: "1 GHz" → "1e9"
        // When a key's value is a plain number and the NEXT token is a unit keyword, consume it.
        // (Not applicable here because TokeniseLine splits on whitespace — the unit is a separate
        //  token. We handle this by re-scanning tokens after the key=value pairs.)
        // NormalizeFreqExpr handles old-style unquoted `start=1 GHz` for backward compat.
        // New-style `start="1" startUnit=GHz` gives startExpr="1" and startUnit from kv below.
        string startRaw  = kv.GetValueOrDefault("start", "1e9");
        string stopRaw   = kv.GetValueOrDefault("stop",  "10e9");
        string startExpr = NormalizeFreqExpr(startRaw, tokens, kv.Keys, "start");
        string stopExpr  = NormalizeFreqExpr(stopRaw,  tokens, kv.Keys, "stop");

        // Whether the inline spelling already consumed a unit and produced a Hz literal. A value that
        // has been scaled once must not be scaled again by Unit= below — `start=1 GHz … Unit=GHz`
        // would otherwise sweep at 1e18 Hz, which is the same class of silent wrong answer R-aut8-3
        // is about, arriving from the other direction.
        bool startInline = startExpr != startRaw;
        bool stopInline  = stopExpr  != stopRaw;

        // AUT-8 R-aut8-3 — the highest-severity finding in that brief. `Unit=` was read by the
        // parametric_sweep directive in this same file and NOT by this one, so
        // `analysis SP1 type=sparam Start=0.5 Stop=6 Npts=551 Unit=GHz` swept 0.5 Hz to 6 Hz. Nothing
        // said so: `check` reported zero errors, `explain --analysis` reported the analysis runnable,
        // and the written Touchstone's header said `# GHz` above a first column reading 5E-10. The
        // resulting S11 was flat at the terminations' DC reflection coefficient — a curve a reader has
        // no way to recognise as wrong. Two directives in one format cannot spell one concept two
        // ways, so `Unit=` is the shorthand that sets all three; a unit given individually still wins,
        // because it is the more specific statement.
        // The shorthand applies to a value the DIRECTIVE stated. It must never reach one of this
        // method's own fallbacks — `step`'s is the bare literal 1e8, and reading that as 1e8 GHz
        // because the line happens to carry Unit=GHz would be a 100 MHz step becoming 1e17 Hz.
        string sweepUnit = kv.GetValueOrDefault("Unit", "Hz");
        string startUnit = kv.GetValueOrDefault("startUnit",
            startInline || !kv.ContainsKey("start") ? "Hz" : sweepUnit);
        string stopUnit  = kv.GetValueOrDefault("stopUnit",
            stopInline  || !kv.ContainsKey("stop")  ? "Hz" : sweepUnit);

        // Detect kind: bare "log" keyword OR log=true key.
        bool isLog = bare.Contains("log") ||
                     (kv.TryGetValue("log", out var logVal) &&
                      (logVal.Equals("true", StringComparison.OrdinalIgnoreCase) || logVal.Equals("yes", StringComparison.OrdinalIgnoreCase)));
        var kind = isLog ? SweepKind.Log : SweepKind.Linear;

        // Detect mode: npts → PointCount; step → StepSize; default → StepSize 1e8.
        FrequencySpec freqSpec;
        if (kv.TryGetValue(nptsKey, out var nptsStr) &&
            int.TryParse(nptsStr, out int npts) && npts >= 1)
        {
            freqSpec = new FrequencySpec(startExpr, stopExpr, npts, kind, startUnit, stopUnit);
        }
        else
        {
            string stepRaw  = kv.GetValueOrDefault("step", "1e8");
            string stepExpr = NormalizeFreqExpr(stepRaw, tokens, kv.Keys, "step");
            bool   stepInline = stepExpr != stepRaw;
            string stepUnit = kv.GetValueOrDefault("stepUnit",
                stepInline || !kv.ContainsKey("step") ? "Hz" : sweepUnit);
            freqSpec = new FrequencySpec(startExpr, stopExpr, stepExpr, kind, startUnit, stopUnit, stepUnit);
        }

        return freqSpec;
    }

    /// <summary>
    /// Normalizes a frequency expression string, applying a unit scale when the expression
    /// is a plain numeric literal followed by a unit token in the token list.
    ///
    /// E.g., tokens "start=1" followed by "GHz" → returns "1e9".
    /// If the expression already looks like "1e9" (scientific or no unit), returns it as-is.
    /// For non-literal expressions (e.g., "2*f0"), returns them unchanged.
    /// </summary>
    private static string NormalizeFreqExpr(string valStr,
        IReadOnlyList<string> tokens,
        IEnumerable<string>   usedKeys,
        string                keyName)
    {
        // Try direct numeric → check if the next non-key token after "keyName=valStr" is a unit
        double rawVal = 0;
        bool   isNum  = double.TryParse(valStr, System.Globalization.NumberStyles.Float,
                                         System.Globalization.CultureInfo.InvariantCulture, out rawVal);

        if (isNum)
        {
            // Look for a bare unit token immediately after "keyName=..." in the token stream.
            string? unitToken = FindUnitAfterKey(tokens, keyName, valStr);
            if (unitToken is null) return valStr;  // no unit → bare literal

            double scale = unitToken.ToUpperInvariant() switch
            {
                "GHZ" => 1e9,
                "MHZ" => 1e6,
                "KHZ" => 1e3,
                "HZ"  => 1.0,
                _     => 0.0,
            };
            if (scale == 0.0) return valStr;

            double hz = rawVal * scale;
            return hz.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }

        // Handle fused form: "1GHz", "500MHz", "1kHz", "500Hz".
        // Check longest suffix first so "kHz" wins over "Hz".
        foreach (var unit in new[] { "GHz", "MHz", "kHz", "Hz" })
        {
            if (!valStr.EndsWith(unit, System.StringComparison.OrdinalIgnoreCase)) continue;
            string numPart = valStr[..^unit.Length];
            if (numPart.Length == 0) continue;
            if (!double.TryParse(numPart, System.Globalization.NumberStyles.Float,
                                  System.Globalization.CultureInfo.InvariantCulture, out double fusedVal)) continue;
            double fusedScale = unit.ToUpperInvariant() switch
            {
                "GHZ" => 1e9,
                "MHZ" => 1e6,
                "KHZ" => 1e3,
                "HZ"  => 1.0,
                _     => 0.0,
            };
            if (fusedScale > 0)
                return (fusedVal * fusedScale).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }

        return valStr;  // non-literal expression — return as-is
    }

    private static readonly HashSet<string> _freqUnits =
        new(["GHz", "MHz", "kHz", "Hz"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Scans <paramref name="tokens"/> for the token matching "key=val" and returns the
    /// immediately-following token if it is a frequency-unit keyword; otherwise null.
    /// Also handles split form: "key=", then val as a separate token, then unit.
    /// </summary>
    private static string? FindUnitAfterKey(IReadOnlyList<string> tokens,
                                             string key, string val)
    {
        for (int i = 0; i < tokens.Count - 1; i++)
        {
            var tok = tokens[i];
            // Match "key=val" in one token
            if (tok.Equals($"{key}={val}", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count &&
                _freqUnits.Contains(tokens[i + 1]))
                return tokens[i + 1];
            // Match split: tok == "key=" and next == val and next+1 == unit
            if (tok.Equals($"{key}=", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1] == val &&
                i + 2 < tokens.Count && _freqUnits.Contains(tokens[i + 2]))
                return tokens[i + 2];
        }
        return null;
    }

    // ── HB analysis directive parser ─────────────────────────────────────────

    /// <summary>
    /// Parses: "Name type=parametric_sweep Var=VarName (Values=v1,v2,… | Start=… Stop=… (Step=… | Npts=…) [log]) Inner=InnerName"
    /// </summary>
    private static bool TryParseParametricSweepDirective(string rawLine,
        out CircuitRF.Core.Design.ParametricSweepAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;

        string analysisName = tokens[0];

        // Collect key=value pairs and bare keywords (mirrors TryParseSParamDirective).
        var kv   = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bare = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq > 0)
            {
                string key = tokens[i][..eq];
                string val = tokens[i][(eq + 1)..];
                if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                    val = val[1..^1];
                kv[key] = val;
            }
            else
            {
                bare.Add(tokens[i]);
            }
        }

        if (!kv.TryGetValue("type", out var typeVal) ||
            !typeVal.Equals("parametric_sweep", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!kv.TryGetValue("Var", out var varName) || string.IsNullOrEmpty(varName))
            throw new InvalidOperationException(
                $"Parametric sweep '{analysisName}': missing or empty Var= key.");

        if (!kv.TryGetValue("Inner", out var innerName) || string.IsNullOrEmpty(innerName))
            throw new InvalidOperationException(
                $"Parametric sweep '{analysisName}': missing or empty Inner= key.");

        // Determine which form is present: Values= (explicit list) or Start=+Stop= (spec form).
        bool hasValues    = kv.TryGetValue("Values", out var valuesStr) && !string.IsNullOrEmpty(valuesStr);
        bool hasStart     = kv.TryGetValue("Start",  out var startStr)  && !string.IsNullOrEmpty(startStr);
        bool hasStop      = kv.TryGetValue("Stop",   out var stopStr)   && !string.IsNullOrEmpty(stopStr);

        if (!hasValues && !(hasStart && hasStop))
            throw new InvalidOperationException(
                $"Parametric sweep '{analysisName}': needs Values= or Start=/Stop=.");

        if (hasValues)
        {
            // ── Explicit list form (backward-compat) ──────────────────────────
            double[] values;
            try
            {
                values = valuesStr!.Split(',')
                    .Select(s => double.Parse(s.Trim(),
                        System.Globalization.CultureInfo.InvariantCulture))
                    .ToArray();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Parametric sweep '{analysisName}': cannot parse Values='{valuesStr}': {ex.Message}");
            }

            if (values.Length == 0)
                throw new InvalidOperationException(
                    $"Parametric sweep '{analysisName}': Values= must contain at least one value.");

            // Unit= scales the list as it scales Start/Stop/Step, so `Values=1.9,2.5 Unit=mm` sweeps millimetres. It was
            // accepted and ignored: the list ran as base SI, 1.9 m, with nothing said (designer report, round 26).
            if (kv.TryGetValue("Unit", out var valuesUnit) && !string.IsNullOrEmpty(valuesUnit))
            {
                double m = CircuitRF.Core.Expressions.Units.Scale(valuesUnit) ?? throw new InvalidOperationException(
                    $"Parametric sweep '{analysisName}': Unit={valuesUnit} is not a unit circuitRF knows.");
                values = [.. values.Select(v => v * m)];
            }

            result = new CircuitRF.Core.Design.ParametricSweepAnalysis(
                analysisName, varName, values, innerName);
        }
        else
        {
            // ── Start/Stop/Step|Npts spec form ────────────────────────────────
            if (!double.TryParse(startStr, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double start))
                throw new InvalidOperationException(
                    $"Parametric sweep '{analysisName}': cannot parse Start='{startStr}'.");
            if (!double.TryParse(stopStr, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double stop))
                throw new InvalidOperationException(
                    $"Parametric sweep '{analysisName}': cannot parse Stop='{stopStr}'.");

            bool isLog = bare.Contains("log") ||
                         (kv.TryGetValue("log", out var logVal) &&
                          logVal.Equals("true", StringComparison.OrdinalIgnoreCase));
            var kind = isLog ? CircuitRF.Core.Design.SweepKind.Log : CircuitRF.Core.Design.SweepKind.Linear;

            string unit = kv.TryGetValue("Unit", out var unitStr) ? (unitStr ?? "") : "";

            CircuitRF.Core.Design.SweepSpec spec;
            if (kv.TryGetValue("Npts", out var nptsStr) && !string.IsNullOrEmpty(nptsStr))
            {
                if (!int.TryParse(nptsStr, out int npts) || npts < 1)
                    throw new InvalidOperationException(
                        $"Parametric sweep '{analysisName}': Npts={nptsStr} must be a positive integer.");
                spec = new CircuitRF.Core.Design.SweepSpec(start, stop, npts,
                    CircuitRF.Core.Design.SweepAxisMode.PointCount, kind, unit);
            }
            else if (kv.TryGetValue("Step", out var stepStr) && !string.IsNullOrEmpty(stepStr))
            {
                if (!double.TryParse(stepStr, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double step))
                    throw new InvalidOperationException(
                        $"Parametric sweep '{analysisName}': cannot parse Step='{stepStr}'.");
                if (step <= 0)
                    throw new InvalidOperationException(
                        $"Parametric sweep '{analysisName}': Step= must be > 0 (got {step}).");
                spec = new CircuitRF.Core.Design.SweepSpec(start, stop, step,
                    CircuitRF.Core.Design.SweepAxisMode.StepSize, kind, unit);
            }
            else
            {
                throw new InvalidOperationException(
                    $"Parametric sweep '{analysisName}': Start/Stop form requires Step= or Npts=.");
            }

            result = new CircuitRF.Core.Design.ParametricSweepAnalysis(
                analysisName, varName, spec, innerName);
        }

        result.Enabled = ParseEnabledToken(tokens);
        return true;
    }

    private static bool TryParseEnvDirective(string rawLine, out CircuitRF.Core.Design.EnvelopeAnalysis? result)
    {
        result = null;
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0) continue;
            string val = tokens[i][(eq + 1)..];
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"') val = val[1..^1];
            kv[tokens[i][..eq]] = val;
        }
        if (!kv.TryGetValue("type", out var t) || !t.Equals("env", StringComparison.OrdinalIgnoreCase)) return false;
        result = new CircuitRF.Core.Design.EnvelopeAnalysis(tokens[0])
        {
            // Every other directive reads it; this one did not, so a disabled envelope card ran anyway and its warnings
            // reached a run that never asked for it (designer round 38).
            Enabled = ParseEnabledToken(tokens),
            StopExpr = kv.GetValueOrDefault("Stop", "100e-6"),
            StepExpr = kv.GetValueOrDefault("Step", "auto"),
            Accuracy = kv.GetValueOrDefault("Accuracy", "standard"),
            MaxHarmExpr = kv.GetValueOrDefault("MaxHarm", "5"),
            Envelope = kv.GetValueOrDefault("Envelope", "auto"),
            MaxMixOrderExpr = kv.GetValueOrDefault("MaxMixOrder", "7"),
            Probes = kv.GetValueOrDefault("Probes", ""),
            ZmeasExpr = kv.GetValueOrDefault("Zmeas", "50"),
            SegmentsExpr = kv.GetValueOrDefault("Segments", "auto"),
            WarmupExpr = kv.GetValueOrDefault("Warmup", "auto"),
            StartExpr = kv.GetValueOrDefault("Start", "0"),
            TolExpr = kv.GetValueOrDefault("Tol", "1e-6"),
            SaveWaveforms = kv.GetValueOrDefault("SaveWaveforms", "yes"),
            // Noise (brief NZ-7): every default leaves the run as it was.
            NoiseExpr = kv.GetValueOrDefault("Noise", CircuitRF.Core.Design.Analysis.NoiseDefault),
            SeedExpr = kv.GetValueOrDefault("Seed", CircuitRF.Core.Design.EnvelopeAnalysis.SeedDefault),
            SeedPerPointExpr = kv.GetValueOrDefault("SeedPerPoint", CircuitRF.Core.Design.Analysis.NoiseDefault),
            EvmSplitExpr = kv.GetValueOrDefault("EvmSplit", CircuitRF.Core.Design.Analysis.NoiseDefault),
            EqualizerExpr = kv.GetValueOrDefault("Equalizer", CircuitRF.Core.Design.EnvelopeAnalysis.EqualizerDefault),
            PilotsExpr = kv.GetValueOrDefault("Pilots", CircuitRF.Core.Design.EnvelopeAnalysis.PilotsDefault),
            TapsExpr = kv.GetValueOrDefault("Taps", CircuitRF.Core.Design.EnvelopeAnalysis.TapsDefault),
            TrainingExpr = kv.GetValueOrDefault("Training", CircuitRF.Core.Design.EnvelopeAnalysis.TrainingDefault),
        };
        return true;
    }

    private static bool TryParseHbDirective(string rawLine,
        out CircuitRF.Core.Design.HarmonicBalanceAnalysis? result)
    {
        result = null;
        // Use TokeniseLine (quote-aware) so that Sweep="var: a .. b step s" stays as one token.
        var tokens = TokeniseLine(rawLine);
        if (tokens.Count < 2) return false;

        string analysisName = tokens[0];

        // Collect key=value pairs.
        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < tokens.Count; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0) continue;
            string key = tokens[i][..eq];
            string val = tokens[i][(eq + 1)..];
            // Strip surrounding quotes from string values (e.g. Sweep="...").
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                val = val[1..^1];
            kv[key] = val;
        }

        if (!kv.TryGetValue("type", out var typeVal) ||
            !typeVal.Equals("hb", StringComparison.OrdinalIgnoreCase))
            return false;

        // Parse the Sweep string if present: "varName: start .. stop step s"
        // Sweep= on HB is deprecated — use ParametricSweepAnalysis instead.
        string?  sweepVar = null, sweepStart = null, sweepStop = null, sweepStep = null;
        if (kv.TryGetValue("Sweep", out var sweepStr))
        {
            Console.Error.WriteLine(
                $"[CnlReader] HB '{analysisName}': Sweep= is deprecated. " +
                $"Wrap this analysis in a parametric_sweep to drive sweeps. Sweep= is ignored by the engine.");
            ParseSweepString(sweepStr, out sweepVar, out sweepStart, out sweepStop, out sweepStep);
        }

        // Parse multi-tone fields: NumFreqs and Tone[1..N].
        string numFreqsExpr   = kv.GetValueOrDefault("NumFreqs",      "1");
        string maxMixOrderExpr = kv.GetValueOrDefault("MaxMixOrder",  "5");

        // Collect Tone[i] expressions in order (1-based in the directive, 0-based in the array).
        // Scan the kv dictionary for keys matching "Tone[N]".
        var toneExprs = new List<string>();
        for (int i = 1; ; i++)
        {
            if (kv.TryGetValue($"Tone[{i}]", out var tExpr))
                toneExprs.Add(tExpr);
            else
                break;  // stop at first gap
        }

        // Collect ToneUnit[i] parallel to toneExprs. Default "Hz" for any missing entry.
        var toneUnits = new List<string>();
        for (int i = 1; i <= toneExprs.Count; i++)
            toneUnits.Add(kv.GetValueOrDefault($"ToneUnit[{i}]", "Hz"));

        result = new CircuitRF.Core.Design.HarmonicBalanceAnalysis(analysisName)
        {
            ToneExpr          = kv.GetValueOrDefault("Tone",            "0"),
            ToneUnit          = kv.GetValueOrDefault("ToneUnit",        "Hz"),
            NumFreqsExpr      = numFreqsExpr,
            ToneExprs         = toneExprs.ToArray(),
            ToneUnits         = toneUnits.ToArray(),
            MaxMixOrderExpr   = maxMixOrderExpr,
            MaxHarmonicExpr   = kv.GetValueOrDefault("MaxHarm",         "7"),
            FFTOverSampleExpr = kv.GetValueOrDefault("FFTOverSample",    "1"),
            TolExpr           = kv.GetValueOrDefault("Tol",             "1e-6"),
            DriveSteppingExpr = kv.GetValueOrDefault("DriveStepping",   "IfNecessary"),
            GuardHarmonicExpr = kv.GetValueOrDefault("GuardHarmonic",   "0"),
            LambdaExpr        = kv.GetValueOrDefault("Lambda",          "1"),
            MaxIterExpr       = kv.GetValueOrDefault("MaxIter",         "100"),
            VRelTolExpr       = kv.GetValueOrDefault("VRelTol",         ""),   // brief R-hbv-1
            ThermalDevices     = kv.GetValueOrDefault("ThermalDevices", ""),
            ThermalRthExpr     = kv.GetValueOrDefault("Rth",            ""),
            ThermalTolExpr     = kv.GetValueOrDefault("ThermalTol",     ""),
            ThermalMaxIterExpr = kv.GetValueOrDefault("ThermalMaxIter", ""),
            ThermalDampingExpr = kv.GetValueOrDefault("ThermalDamping", ""),
            MarginThresholdExpr = kv.GetValueOrDefault(
                "MarginThreshold", CircuitRF.Core.Design.Analysis.MarginThresholdDefault),
            // The small-signal (probe-tickle) sweep — WSP-5 R-wsp5-1. Every default is EMPTY, so a
            // document written before WSP-5 declares no sweep and its run is untouched.
            SsStartExpr       = kv.GetValueOrDefault("SSStart",         ""),
            SsStopExpr        = kv.GetValueOrDefault("SSStop",          ""),
            SsStepExpr        = kv.GetValueOrDefault("SSStep",          ""),
            SsNptsExpr        = kv.GetValueOrDefault("SSNpts",          ""),
            SsUnit            = kv.GetValueOrDefault("SSUnit",          "Hz"),
            SsLogExpr         = kv.GetValueOrDefault("SSLog",           ""),
            SsMaxHarmExpr     = kv.GetValueOrDefault("SSMaxHarm",       ""),
            // Noise on the conversion matrix (brief NZ-5): every default leaves the run as it was.
            NoiseExpr         = kv.GetValueOrDefault("Noise",         CircuitRF.Core.Design.Analysis.NoiseDefault),
            NoiseInExpr       = kv.GetValueOrDefault("NoiseIn",       CircuitRF.Core.Design.HarmonicBalanceAnalysis.NoiseInDefault),
            NoiseOutExpr      = kv.GetValueOrDefault("NoiseOut",      CircuitRF.Core.Design.HarmonicBalanceAnalysis.NoiseOutDefault),
            NoiseSidebandExpr = kv.GetValueOrDefault("NoiseSideband", CircuitRF.Core.Design.HarmonicBalanceAnalysis.NoiseSidebandDefault),
            NoiseContribExpr  = kv.GetValueOrDefault("NoiseContrib",  CircuitRF.Core.Design.Analysis.NoiseContribDefault),
            // brief TRN-8: the transient seed; every default is the DC start, so a line without these runs as it did.
            InitialGuess      = kv.GetValueOrDefault("InitialGuess",  CircuitRF.Core.Design.Analysis.InitialGuessDc),
            SeedTolExpr       = kv.GetValueOrDefault("SeedTol",       CircuitRF.Core.Design.Analysis.SeedTolDefault),
            SeedPeriodsExpr   = kv.GetValueOrDefault("SeedPeriods",   CircuitRF.Core.Design.Analysis.SeedPeriodsDefault),
            SeedFastBias      = kv.GetValueOrDefault("SeedFastBias",  CircuitRF.Core.Design.Analysis.SeedFastBiasDefault),
            SParamsExpr       = kv.GetValueOrDefault("SParams",       CircuitRF.Core.Design.Analysis.NoiseDefault),
            Solver            = kv.GetValueOrDefault("Solver",        CircuitRF.Core.Design.Analysis.SolverNative),
            Method            = kv.GetValueOrDefault("Method",        ""),
            TStab             = kv.GetValueOrDefault("TStab",         ""),
            Enabled           = ParseEnabledToken(tokens),
#pragma warning disable CS0618
            SweepVarName      = sweepVar,
            SweepStartExpr    = sweepStart,
            SweepStopExpr     = sweepStop,
            SweepStepExpr     = sweepStep,
#pragma warning restore CS0618
        };
        return true;
    }

    // Parse "varName: start .. stop step s" → parts
    private static void ParseSweepString(string s,
        out string? varName, out string? start, out string? stop, out string? step)
    {
        varName = start = stop = step = null;
        // Split on ':' first to get variable name.
        int colon = s.IndexOf(':');
        if (colon < 0) return;
        varName = s[..colon].Trim();
        var rest = s[(colon + 1)..].Trim();
        // Split on ".." for start/stop.
        int dotDot = rest.IndexOf("..", StringComparison.Ordinal);
        if (dotDot < 0) return;
        start = rest[..dotDot].Trim();
        var afterDotDot = rest[(dotDot + 2)..].Trim();
        // Split on "step" (case-insensitive).
        int stepIdx = afterDotDot.IndexOf("step", StringComparison.OrdinalIgnoreCase);
        if (stepIdx < 0) { stop = afterDotDot; return; }
        stop = afterDotDot[..stepIdx].Trim();
        step = afterDotDot[(stepIdx + 4)..].Trim();
    }

    // ── Line-continuation pre-processor ──────────────────────────────────────

    private static IEnumerable<string> JoinContinuationLines(IEnumerable<string> rawLines)
    {
        var buf = new System.Text.StringBuilder();
        foreach (var raw in rawLines)
        {
            var line = raw.TrimEnd('\r');
            if (line.TrimEnd().EndsWith('\\'))
            {
                buf.Append(line.TrimEnd()[..^1]);  // append without the trailing '\'
            }
            else
            {
                buf.Append(line);
                yield return buf.ToString();
                buf.Clear();
            }
        }
        if (buf.Length > 0) yield return buf.ToString();
    }

    // ── General instance line parser ──────────────────────────────────────────

    private void ParseInstanceLine(string line)
    {
        // "Type:InstName net1 net2 ... [param=val [unit]] ..."
        //
        // A TRAILING ';' COMMENT IS NOT CIRCUIT DATA. It was never stripped here — only
        // SplitExprUnit did it, for variable assignments — so every word of a comment on an
        // instance line was added to the net list. `C:C1 a b C=1m ; near-short at 2 GHz` gave a
        // capacitor with eight nets, six of them named after English words, and it went unnoticed
        // because a two-terminal model reads the first two and ignores the rest. Stripped from the
        // whole line, quote-aware, so a ';' inside a file path is left alone.
        var tokens = TokeniseLine(StripInlineComment(line));
        if (tokens.Count == 0) return;

        var typeAndName = tokens[0];
        // A quoted type ("Filter Board":X1): the colon is the one after the closing quote, and the quotes are not the name.
        int colon = typeAndName.StartsWith('"') && typeAndName.IndexOf('"', 1) is > 1 and var q
            ? (q + 1 < typeAndName.Length && typeAndName[q + 1] == ':' ? q + 1 : -1)
            : typeAndName.IndexOf(':');
        if (colon < 0) return;

        var typeName     = typeAndName[..colon].Trim('"');
        var instanceName = typeAndName[(colon + 1)..];

        // Legacy V:→Vdc remap for backward compatibility.
        if (typeName.Equals("V", StringComparison.OrdinalIgnoreCase))
            typeName = "Vdc";

        // SDD lines: delegate to the whitespace-aware SDD parser.
        if (typeName.Equals("SDD", StringComparison.OrdinalIgnoreCase))
        {
            ParseSddLine(line);
            return;
        }

        // Z_Port lines: expressions in Z[i,j] may contain spaces (if/then/endif) — dedicated parser.
        if (typeName.Equals("Z_Port", StringComparison.OrdinalIgnoreCase))
        {
            ParseZPortLine(line);
            return;
        }

        // Tuner lines: Z[k]=expr or G[k]=expr values may be complex; dedicated parser.
        if (typeName.Equals("Tuner", StringComparison.OrdinalIgnoreCase))
        {
            ParseTunerLine(line);
            return;
        }

        // V_1Tone / V_nTone: V= may reference complex expressions (e.g. Vs_mag) — standard whitespace
        // tokenizer is fine since the values are simple identifiers, but we handle them explicitly
        // so the Elaborator recognises them as parameterized types.

        bool isSnP = typeName.Equals("SnP", StringComparison.OrdinalIgnoreCase);
        // brief-de-2 — a Deembed is an SnP's opposite and reads exactly as one: a Touchstone File resolved against this
        // netlist's folder, the same ignored keys, the same N-or-N+1 nets. Its port count must also be even.
        bool isDeembed = typeName.Equals(CircuitRF.Core.Devices.ComponentModelFactory.DeembedTypeName, StringComparison.OrdinalIgnoreCase);

        // wBond's File names a .wBond design, and a relative one resolves exactly as an SnP's does —
        // against this netlist's source directory. It used to reach the elaborator as written, and
        // the headless run verbs set no elaborator base, so it resolved against the PROCESS's
        // working directory: one .cnl ran from its own folder and failed from anywhere else.
        bool resolvesFile = isSnP || isDeembed || typeName.Equals("wBond", StringComparison.OrdinalIgnoreCase)
                            || typeName.Equals(CircuitRF.Core.Devices.EmFieldDataRecord.TypeName, StringComparison.OrdinalIgnoreCase);
        // brief-paa-3 — a Phased Antenna Array's Record is a path resolved the same way.
        bool isPhasedArray = typeName.Equals(CircuitRF.Core.Devices.PhasedArrayModel.TypeName, StringComparison.OrdinalIgnoreCase);
        // A VerilogA's File is the same (brief vendorlib-15): a model library's .cnl names its compiled device
        // model-relative, and Export's self-check reads that .cnl with the model folder as its source directory. It is
        // rebased by FileReferences' own rule, which leaves a bare word alone — that may be a variable in scope.
        // A ComposedFET's .cmodel is the same (brief vendorlib-17): a model library part that places one names it
        // model-relative, and the self-check could not find it.
        bool isVerilogA = typeName.Equals("VerilogA", StringComparison.OrdinalIgnoreCase)
                       || typeName.Equals(CircuitRF.Core.Devices.ComponentModelFactory.ComposedFetTypeName, StringComparison.OrdinalIgnoreCase)
                       || typeName.Equals(CircuitRF.Core.Devices.ComponentModelFactory.ComposedCoreTypeName, StringComparison.OrdinalIgnoreCase);

        // Tolerate whitespace around '=' in param assignments: "C = 1 uF", "C =1", "C= 1" all become
        // the canonical "C=1" token (the trailing unit stays its own token). Safe here because the
        // expression-bearing lines (Z_Port/SDD/Tuner) were already dispatched above, and quoted
        // values (SnP File="…") are atomic tokens from TokeniseLine.
        tokens = MergeSpacedAssignments(tokens);

        // Remaining tokens: nets (no '=') then param=val pairs
        var nets      = new List<string>();
        var overrides = new List<ParameterAssignment>();

        int i = 1;
        while (i < tokens.Count)
        {
            var tok = tokens[i];
            if (tok.Contains('='))
            {
                int eq = tok.IndexOf('=');
                var pname = tok[..eq];
                var pexpr = tok[(eq + 1)..];

                // SnP: silently ignore CheckPassivity, SaveCurrent, Mode. Temp/Dtemp (the block's temperature, for
                // its thermal noise when passive) and Noise (the part's noise switch) are read like any part's.
                if ((isSnP || isDeembed) && IsIgnoredSnpParam(pname))
                    { i++; continue; }

                // SnP/wBond File: resolve relative path to absolute using source directory
                if (((resolvesFile && pname.Equals("File", StringComparison.OrdinalIgnoreCase))
                     || (isPhasedArray && pname.Equals("Record", StringComparison.OrdinalIgnoreCase))) &&
                    pexpr.Length >= 2 && pexpr[0] == '"' && pexpr[^1] == '"')
                {
                    var rawPath      = pexpr[1..^1];
                    // A BLANK path stays blank. Path.Combine(dir, "") is dir, so an SnP whose File
                    // was never set used to resolve to the netlist's own folder and then be reported
                    // as a Touchstone file "not found" at that folder — a real path, pointing at
                    // nothing the user had typed. Leaving it empty is what lets SnpModel say the file
                    // is missing rather than misplaced.
                    var resolvedPath = _sourceDirectory is not null && !string.IsNullOrWhiteSpace(rawPath)
                        ? Path.GetFullPath(Path.Combine(_sourceDirectory, rawPath))
                        : rawPath;
                    pexpr = "\"" + resolvedPath.Replace('\\', '/') + "\"";
                }

                if (isVerilogA && _sourceDirectory is not null && pname.Equals("File", StringComparison.OrdinalIgnoreCase)
                    && CircuitRF.Core.Elaboration.FileReferences.Rebase(typeName, pname, pexpr, _sourceDirectory) is { } rebased)
                    pexpr = rebased;

                // An artwork-only reference is stored as itself. CnlWriter quotes one only when it
                // carries whitespace, so the quotes are transport and are taken off here — the
                // symmetric half of that rule, and the reason a .cnl round trip returns the string
                // that was chosen rather than a quoted copy of it.
                if (ArtworkParameters.IsArtworkOnly(pname)
                    && pexpr.Length >= 2 && pexpr[0] == '"' && pexpr[^1] == '"')
                    pexpr = pexpr[1..^1];

                string? unit = null;
                bool isStringLit = pexpr.Length >= 2 && pexpr[0] == '"';
                // Unit as a separate token: "C=1 uF" or "Pavl=Pin dBm" or "Vdc=-3.05 V".
                // IsRecognizedUnit covers both linear-scale units and identity/measurement
                // units (V, A, W, dBm, dB, …) that must not leak into the net list.
                if (!isStringLit && i + 1 < tokens.Count && Units.IsRecognizedUnit(tokens[i + 1]))
                {
                    unit = tokens[i + 1];
                    i++;
                }
                // Unit glued to the value: "C=1uF" → value "1", unit "uF". Guarded by IsKnown so a
                // bare number ("50"), scientific literal ("2e9"/"2e-9") or identifier ("Vs_mag")
                // is never split.
                else if (!isStringLit && TrySplitGluedUnit(pexpr, out var gv, out var gu))
                {
                    pexpr = gv;
                    unit  = gu;
                }
                overrides.Add(new ParameterAssignment(pname, pexpr, unit));
            }
            else if (overrides.Count > 0)
            {
                // A BARE WORD ONCE PARAMETERS HAVE STARTED IS NOT A NET — nets come first on the
                // line and are finished by the first assignment. So this is a unit the table does
                // not carry, and the old behaviour of quietly adding it to the net list was silent
                // corruption of the circuit, not of the parse: `R=1 TOhm` became a resistor wired to
                // a node named "TOhm", every such resistor in the kit joined that same phantom node,
                // it had no constraint of its own, and the matrix went singular. Nothing anywhere
                // mentioned a unit. Reported by name, because the fix is one table entry and the
                // message is what makes that obvious.
                throw new CnlReadException(_lineNumber, line,
                    $"'{tok}' follows a parameter, so it can only be a unit — and it is not one " +
                    $"circuitRF knows. Nets must come before the first 'name=value' on the line.");
            }
            else
            {
                nets.Add(tok);
            }
            i++;
        }

        // Legacy V→Vdc param name normalization: if loaded as V: and has V=/Vac= but no Vdc=, rename.
        if (typeName.Equals("Vdc", StringComparison.OrdinalIgnoreCase) &&
            !overrides.Any(o => o.Name.Equals("Vdc", StringComparison.OrdinalIgnoreCase)))
        {
            for (int j = 0; j < overrides.Count; j++)
            {
                var o = overrides[j];
                if (o.Name.Equals("V", StringComparison.OrdinalIgnoreCase) ||
                    o.Name.Equals("Vac", StringComparison.OrdinalIgnoreCase))
                {
                    overrides[j] = new ParameterAssignment("Vdc", o.Expression, o.Unit);
                    break;
                }
            }
        }

        // SnP: validate NumPorts vs net count, extract floating reference if N+1 nets
        string? refNetBinding = null;
        if (isSnP || isDeembed)
            ValidateSnpNets(nets, overrides, isDeembed ? CircuitRF.Core.Devices.ComponentModelFactory.DeembedTypeName : "SnP", out refNetBinding);

        var inst = new Instance(instanceName, typeName, nets, overrides)
                   { RefNetBinding = refNetBinding };
        if (_currentCell is not null)
            _currentCell.Instances.Add(inst);
        else
            _testBench!.Instances.Add(inst);
    }

    private void ValidateSnpNets(List<string> nets, List<ParameterAssignment> overrides, string label,
        out string? refNetBinding)
    {
        refNetBinding = null;

        var numPortsOv = overrides.FirstOrDefault(
            ov => ov.Name.Equals("NumPorts", StringComparison.OrdinalIgnoreCase));
        if (numPortsOv is null)
            throw new CnlReadException(_lineNumber, "", $"{label}: NumPorts parameter is required");
        if (!int.TryParse(numPortsOv.Expression, out int numPorts) || numPorts < 1)
            throw new CnlReadException(_lineNumber, "",
                $"{label}: NumPorts must be a positive integer, got '{numPortsOv.Expression}'");
        if (label != "SnP" && numPorts % 2 != 0)
            throw new CnlReadException(_lineNumber, "",
                $"{label}: NumPorts={numPorts}; a Deembed needs an even number of ports, one side matching the other");

        // Validate Type (hard error on anything other than "touchstone")
        var typeOv = overrides.FirstOrDefault(
            ov => ov.Name.Equals("Type", StringComparison.OrdinalIgnoreCase));
        if (typeOv is not null)
        {
            var typeStr = typeOv.Expression.Trim('"');
            if (!typeStr.Equals("touchstone", StringComparison.OrdinalIgnoreCase))
                throw new CnlReadException(_lineNumber, "",
                    $"{label}: Type must be \"touchstone\" in v1, got \"{typeStr}\"");
        }

        if (nets.Count == numPorts)
        {
            // Ground-referenced: reference is ground (node 0), refNetBinding stays null
        }
        else if (nets.Count == numPorts + 1)
        {
            // Floating reference: last net is the shared reference for all ports
            refNetBinding = nets[numPorts];
            nets.RemoveAt(numPorts);
        }
        else
        {
            throw new CnlReadException(_lineNumber, "",
                $"{label}: NumPorts={numPorts} but {nets.Count} nets (expected {numPorts} or {numPorts + 1})");
        }
    }

    private static bool IsIgnoredSnpParam(string name) =>
        name.Equals("CheckPassivity", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("SaveCurrent",    StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Mode",           StringComparison.OrdinalIgnoreCase);

    // ── Tokenisation helpers ──────────────────────────────────────────────────

    /// <summary>
    /// Split a line into whitespace-separated tokens.
    /// Quoted regions ("...") are kept as a single unit, so
    /// key="value with spaces" stays one token.
    /// </summary>
    private static List<string> TokeniseLine(string line)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;

            var sb = new System.Text.StringBuilder();
            while (i < line.Length && !char.IsWhiteSpace(line[i]))
            {
                if (line[i] == '"')
                {
                    sb.Append(line[i++]); // opening "
                    while (i < line.Length && line[i] != '"')
                        sb.Append(line[i++]);
                    if (i < line.Length)
                        sb.Append(line[i++]); // closing "
                }
                else
                {
                    sb.Append(line[i++]);
                }
            }
            if (sb.Length > 0) tokens.Add(sb.ToString());
        }
        return tokens;
    }

    /// <summary>
    /// Rejoins whitespace-separated assignment tokens so spaces around '=' are tolerated:
    /// ["C","=","1"] / ["C","=1"] / ["C=","1"] all collapse to ["C=1"]. A trailing unit ("uF")
    /// stays a separate token, and quoted values (already atomic from TokeniseLine) are never split.
    /// Applied only on the generic component path (expression lines use dedicated parsers).
    /// </summary>

    /// <summary>
    /// Splits a value with a glued unit suffix ("1uF") into ("1","uF") — but only when the suffix
    /// is a known unit. Bare numbers, scientific literals, and identifiers return false (unchanged).
    ///
    /// <para><c>internal</c> so <see cref="KitNetlistReader"/> can share it: a kit writes glued units
    /// too, and a second splitter would be a second set of guards to keep in step — the guards here
    /// (numeric head, recognised unit) are the whole reason this is safe.</para>
    /// </summary>
    internal static bool TrySplitGluedUnit(string s, out string value, out string unit)
    {
        value = s; unit = "";
        if (!Units.TrySplitGluedNumber(s, out var number, out var u)) return false;
        // ASCII letters only, as this reader always required: a glyph (Ω, µ) or '%' is not a netlist unit spelling.
        if (!u.All(char.IsAsciiLetter)) return false;
        // IsRecognizedUnit covers identity/measurement units (V, A, W, dBm, …) in addition
        // to linear-scale units, so "48V" and "0dBm" split correctly. The regex already
        // requires a numeric head, so identifiers like "Pin" and "Vs_mag" never reach here.
        if (!Units.IsRecognizedUnit(u)) return false;
        value = number;
        unit  = u;
        return true;
    }

    /// <summary>
    /// Rejoins tokens a space split inside parentheses, so a value written <c>gauss(10, 0.05, 3)</c> stays one value
    /// (brief vendorlib-13 R-vl13-1a): a distribution's arguments are what a published tolerance is written with, and
    /// on a <c>parameters</c> or <c>corner</c> line the bare word after a value is its UNIT, so a split argument list
    /// would otherwise have been read as a value, a skipped word and a lost spread. Applied only there — an instance
    /// line keeps its own rule that a value carries no spaces.
    /// </summary>
    private static List<string> MergeParenthesised(List<string> tokens)
    {
        var merged = new List<string>(tokens.Count);
        int depth = 0;
        foreach (var t in tokens)
        {
            if (depth > 0) merged[^1] += " " + t;
            else merged.Add(t);
            bool quoted = false;
            foreach (char c in t)
            {
                if (c == '"') quoted = !quoted;
                else if (!quoted) depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            }
            if (depth < 0) depth = 0;
        }
        return merged;
    }

    private static List<string> MergeSpacedAssignments(List<string> tokens)
    {
        var result = new List<string>();
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (t == "=" && result.Count > 0 && i + 1 < tokens.Count)
                result[^1] += "=" + tokens[++i];            // "key = value"
            else if (t.Length > 1 && t[0] == '=' && result.Count > 0)
                result[^1] += t;                            // "key =value"
            else if (t.Length > 1 && t[^1] == '=' && i + 1 < tokens.Count)
                result.Add(t + tokens[++i]);                // "key= value"
            else
                result.Add(t);
        }
        return result;
    }

    /// <summary>
    /// Given the right-hand side of "name = rhs", split into (expression, unit?).
    /// Strips inline comments (from the first bare ';' not inside quotes).
    /// The unit, if present, is the last token if it matches a known unit.
    /// Public because a schematic VAR read in memory (the co-simulation netlist resolving a part inside a sub-cell) must mean what
    /// it means once written to a .cnl and read back: one rule, not a second copy of it.
    /// </summary>
    public static (string Expression, string? Unit) SplitExprUnit(string rhs)
    {
        // Strip inline comment: first ';' not inside a quoted string.
        var stripped = StripInlineComment(rhs);
        if (stripped.Trim().Length == 0) return ("", null);
        // The trailing-unit rule itself lives in Units so the schematic VAR path applies exactly
        // the same one — "RFfreq = 2 GHz" must mean one thing, not two. Since AUT-8 R-aut8-6 that
        // is LiftInlineUnit rather than the bare table test: identity units (V, A, W, dBm) lift
        // here too, so "VDS = 48 V" means what the reference page says it means instead of being a
        // parse error, and the parse check the wider table needs is inside it.
        return Units.LiftInlineUnit(stripped);
    }

    /// <summary>
    /// Strips the remainder of the string from the first bare ';' (not inside quotes).
    /// </summary>
    private static string StripInlineComment(string s)
    {
        bool inString = false;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') { inString = !inString; continue; }
            if (!inString && s[i] == ';') return s[..i].TrimEnd();
        }
        return s;
    }

    private static TestBench ThrowDirectiveInCell(string line)
        => throw new CnlReadException(0, line, "Analysis/measure directives cannot appear inside a 'define' block");
}

public sealed class CnlReadException : Exception
{
    public int    LineNumber { get; }
    public string RawLine   { get; }

    public CnlReadException(int lineNumber, string rawLine, string message, Exception? inner = null)
        : base($"Line {lineNumber}: {message} → \"{rawLine}\"", inner)
    {
        LineNumber = lineNumber;
        RawLine    = rawLine;
    }
}

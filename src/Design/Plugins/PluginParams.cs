using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Design.Plugins;

/// <summary>Where a parameter's value is resolved: the workspace a dialog or a <c>plugin run</c> is in, and the
/// variables an expression may name. Everything is an argument — nothing here reads a preference.</summary>
/// <param name="WorkspaceDir">The workspace folder, or null outside one (then a substrate, technology or cell
/// has nothing to resolve against).</param>
/// <param name="Scope">The scope a quantity's expression evaluates in; null is a scope of no variables, in
/// which numbers, SI prefixes and arithmetic still work.</param>
/// <param name="Manifest">The plugin the parameters belong to: a <c>document</c> parameter refers to another document of
/// its type, read against these declarations.</param>
/// <param name="DocumentPath">The document the parameters are in, or null: a <c>document</c> parameter's relative path
/// resolves beside it.</param>
/// <param name="Chain">The documents already being resolved, outermost first — what a reference loop is found by.</param>
public sealed record PluginParamContext(string? WorkspaceDir, Scope? Scope = null, PluginManifest? Manifest = null,
                                        string? DocumentPath = null, IReadOnlyList<string>? Chain = null);

/// <summary>
/// A parameter as the user gives it and as the plugin receives it (<c>plugins.md</c> §3.1). One function for the
/// dialog, <c>circuitRF plugin run --set</c> and MCP, so all three send the same message for the same text.
/// </summary>
public static class PluginParams
{
    /// <summary>
    /// Null when <paramref name="unit"/> is one a quantity may be declared in, otherwise why not. A plugin
    /// receives base SI (§3.1), so the unit is a base one circuitRF knows — <c>Hz</c>, not <c>GHz</c>; and the
    /// metre is <c>metre</c>, because <c>m</c> is milli everywhere in circuitRF.
    /// </summary>
    public static string? UnitRefusal(string unit)
    {
        if (unit == "m") return "'m' is milli in circuitRF; a length in metres is declared as 'metre'.";
        if (!Units.IsRecognizedUnit(unit)) return $"'{unit}' is not a unit circuitRF knows.";
        if (Units.Scale(unit) is { } s && s != 1.0)
        {
            string b = Units.BaseUnit(unit);
            return b != unit
                ? $"'{unit}' is scaled; declare the base unit '{b}' (a plugin receives base SI, and a user may still type {unit})."
                : $"'{unit}' is a prefix, not a unit.";
        }
        return null;
    }

    /// <summary>
    /// <paramref name="text"/> as a value in <paramref name="unit"/>'s base SI: a number with an SI prefix or a
    /// unit ("2.4 GHz", "2.4GHz", "2.4e9"), or an expression ("2*fc") evaluated by circuitRF's one expression
    /// engine in <paramref name="scope"/>. A unit typed with it must be of the declared kind — "2 nH" for a
    /// frequency is refused, never reinterpreted.
    /// </summary>
    public static (double? Value, string? Error) EvaluateQuantity(string text, string unit, Scope? scope)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return (null, "a value is required.");

        var (expression, typed) = Units.SplitTrailingUnit(t, includeIdentityUnits: true);
        // "2 * f" ends in the femto prefix: split only when the unsplit text does not read on its own.
        if (typed is not null && Parses(t)) (expression, typed) = (t, null);
        if (typed is not null && Units.BaseUnit(typed) != unit && typed != unit)
            return (null, $"'{typed}' is not a {unit} unit.");

        try
        {
            var v = new Evaluator().Eval(expression, scope ?? new Scope("plugin"), typed);
            if (v.Kind != ValueKind.Real) return (null, $"'{t}' is not a real number.");
            double r = v.AsReal();
            return double.IsFinite(r) ? (r, null) : (null, $"'{t}' is not finite.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return (null, $"'{t}' could not be read ({e.Message}).");
        }

        static bool Parses(string s)
        {
            try { Parser.Parse(s); return true; } catch { return false; }
        }
    }

    /// <summary>The text a control starts with for <paramref name="p"/>: its default as written, or empty.</summary>
    public static string DefaultText(PluginParam p) => p.Default switch
    {
        _ when p.Kind == PluginParamKind.Table => TableText(p.Default is { } d ? TableRowsOf(d) ?? [] : []),
        null => "",
        { ValueKind: JsonValueKind.String } s => s.GetString() ?? "",
        { ValueKind: JsonValueKind.True }  => "true",
        { ValueKind: JsonValueKind.False } => "false",
        { } other => other.GetRawText(),
    };

    /// <summary>
    /// The <c>params</c> object a message carries, from the text the user gave for each parameter (a missing
    /// entry takes the default). Every refusal names its parameter; the object is null when there is any. A
    /// <c>readout</c> is filled by the plugin and never sent.
    /// </summary>
    public static (JsonObject? Values, IReadOnlyList<string> Errors) Resolve(
        IReadOnlyList<PluginParam> declared, IReadOnlyDictionary<string, string> given, PluginParamContext context)
    {
        var values = new JsonObject();
        var errors = new List<string>();

        foreach (var p in declared)
        {
            if (p.Kind == PluginParamKind.Readout) continue;
            string text = given.TryGetValue(p.Name, out var g) ? g : DefaultText(p);
            var (node, error) = ResolveOne(p, text, context);
            if (error is not null) errors.Add($"{p.DisplayLabel}: {error}");
            else values[p.Name] = node;
        }

        var settable = declared.Where(p => p.Kind != PluginParamKind.Readout).Select(p => p.Name).ToList();
        foreach (string name in given.Keys)
            if (declared.FirstOrDefault(p => p.Name == name) is not { } known)
                errors.Add($"{name}: the plugin declares no such parameter. Its parameters are {string.Join(", ", settable)}.");
            else if (known.Kind == PluginParamKind.Readout)
                errors.Add($"{name}: a readout is filled by the plugin, never given. Its parameters are {string.Join(", ", settable)}.");

        return (errors.Count == 0 ? values : null, errors);
    }

    /// <summary>One parameter's text as the plugin receives it, or why it cannot be sent — what a panel marks on the
    /// control before anything is sent (brief-plg-2 §3).</summary>
    public static (JsonNode? Node, string? Error) ResolveValue(PluginParam p, string text, PluginParamContext context)
        => p.Kind == PluginParamKind.Readout ? (null, "a readout is filled by the plugin.") : ResolveOne(p, text, context);

    private static (JsonNode? Node, string? Error) ResolveOne(PluginParam p, string text, PluginParamContext ctx)
    {
        string t = text.Trim();
        switch (p.Kind)
        {
            case PluginParamKind.Quantity:
            {
                var (v, error) = EvaluateQuantity(t, p.Unit!, ctx.Scope);
                if (error is not null) return (null, error);
                if (Bound(p.Min, p.Unit!) is { } lo && v < lo) return (null, $"{t} is below the minimum {Text(p.Min)}{Range()}.");
                if (Bound(p.Max, p.Unit!) is { } hi && v > hi) return (null, $"{t} is above the maximum {Text(p.Max)}{Range()}.");
                return (new JsonObject { ["value"] = v, ["unit"] = p.Unit, ["text"] = t }, null);
            }
            case PluginParamKind.Int:
            {
                if (!long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) return (null, $"'{t}' is not a whole number.");
                if (p.Min is { ValueKind: JsonValueKind.Number } mi && n < mi.GetDouble()) return (null, $"{n} is below the minimum {mi.GetRawText()}{Range()}.");
                if (p.Max is { ValueKind: JsonValueKind.Number } ma && n > ma.GetDouble()) return (null, $"{n} is above the maximum {ma.GetRawText()}{Range()}.");
                return (JsonValue.Create(n), null);
            }
            case PluginParamKind.Real:
            {
                if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) || !double.IsFinite(r)) return (null, $"'{t}' is not a number.");
                if (p.Min is { ValueKind: JsonValueKind.Number } mi && r < mi.GetDouble()) return (null, $"{t} is below the minimum {mi.GetRawText()}{Range()}.");
                if (p.Max is { ValueKind: JsonValueKind.Number } ma && r > ma.GetDouble()) return (null, $"{t} is above the maximum {ma.GetRawText()}{Range()}.");
                return (JsonValue.Create(r), null);
            }
            case PluginParamKind.Bool:
                return t.ToLowerInvariant() switch
                {
                    "true" or "1" or "yes" or "on"   => (JsonValue.Create(true), null),
                    "false" or "0" or "no" or "off" or "" => (JsonValue.Create(false), null),
                    _ => (null, $"'{t}' is not true or false."),
                };
            case PluginParamKind.String:
                return (JsonValue.Create(text), null);
            case PluginParamKind.Choice:
                t = p.Today(t);
                return p.Options.Contains(t) ? (JsonValue.Create(t), null) : (null, $"'{t}' is not one of {string.Join(", ", p.Options)}.");
            case PluginParamKind.File:
            {
                if (t.Length == 0) return (null, p.Optional ? null : "a file is required.");
                string full = Path.GetFullPath(t, ctx.WorkspaceDir ?? Directory.GetCurrentDirectory());
                if (!File.Exists(full)) return (null, $"{full} does not exist.");
                if (p.Extensions.Count > 0 && !p.Extensions.Any(e => full.EndsWith(e.StartsWith('.') ? e : "." + e, StringComparison.OrdinalIgnoreCase)))
                    return (null, $"{Path.GetFileName(full)} is not a {string.Join(" or ", p.Extensions)} file.");
                return (JsonValue.Create(full), null);
            }
            case PluginParamKind.Table:      return Table(p, text, ctx);
            case PluginParamKind.Document:   return Document(t, ctx);
            case PluginParamKind.Technology: return Technology(t, ctx, p);
            case PluginParamKind.Substrate:  return Substrate(t, ctx);
            case PluginParamKind.Cell:       return Cell(t, ctx);
            case PluginParamKind.Result:     return Result(t, ctx);
            case PluginParamKind.Device:     return PluginDevices.Resolve(t, ctx);
            default: return (null, "this kind is not sent.");
        }

        double? Bound(JsonElement? e, string unit)
            => e is { } b ? EvaluateQuantity(b.ValueKind == JsonValueKind.String ? b.GetString()! : b.GetRawText(), unit, null).Value : null;
        static string Text(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString()! : e?.GetRawText() ?? "";
        // The whole valid range, when both ends are declared: a refusal that names one bound leaves a caller guessing
        // the other (brief-plg-5).
        string Range() => p.Min is not null && p.Max is not null ? $"; it takes {Text(p.Min)} to {Text(p.Max)}" : "";
    }

    // ── Tables (X2) ─────────────────────────────────────────────────────────────

    /// <summary>A table's text: its rows as a JSON list of lists of cell text, in column order — what a control holds,
    /// what a document stores and what <c>--set name=[[…]]</c> takes.</summary>
    public static string TableText(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var a = new JsonArray();
        foreach (var row in rows) a.Add(new JsonArray([.. row.Select(c => (JsonNode)JsonValue.Create(c)!)]));
        return a.ToJsonString();
    }

    /// <summary>A table's rows from its text, or null when the text is not a list of lists. A cell given as a number or
    /// a bool is read as its text.</summary>
    public static List<List<string>>? TableRows(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try { return JsonDocument.Parse(text) is var doc ? TableRowsOf(doc.RootElement) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>The rows of a JSON list of lists (a manifest's default, a document's value), or null.</summary>
    public static List<List<string>>? TableRowsOf(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) return null;
        var rows = new List<List<string>>();
        foreach (var r in e.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Array) return null;
            var row = new List<string>();
            foreach (var c in r.EnumerateArray())
                row.Add(c.ValueKind switch
                {
                    JsonValueKind.String => c.GetString() ?? "",
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Null => "",
                    _ => c.GetRawText(),
                });
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>A refusal of one cell, or of the table's row count (<see cref="Column"/> null): row and column as the
    /// panel shows them, the row 1-based.</summary>
    public sealed record TableCellError(int Row, string? Column, string Message);

    /// <summary>Every cell of <paramref name="text"/> that cannot be sent, and a row count outside the declared range.
    /// What a table control marks, row by row, before anything is sent.</summary>
    public static IReadOnlyList<TableCellError> TableErrors(PluginParam p, string text, PluginParamContext ctx)
    {
        var errors = new List<TableCellError>();
        var rows = TableRows(text);
        if (rows is null) { errors.Add(new(0, null, "is not a list of rows, each a list of cells.")); return errors; }
        if (p.MinRows is { } lo && rows.Count < lo) errors.Add(new(0, null, $"needs at least {lo} row{(lo == 1 ? "" : "s")}."));
        if (p.MaxRows is { } hi && rows.Count > hi) errors.Add(new(0, null, $"takes at most {hi} row{(hi == 1 ? "" : "s")}."));
        var cols = p.Columns ?? [];
        for (int r = 0; r < rows.Count; r++)
        {
            if (rows[r].Count > cols.Count) errors.Add(new(r + 1, null, $"has {rows[r].Count} cells; the table has {cols.Count} columns."));
            for (int c = 0; c < cols.Count; c++)
                if (ResolveOne(cols[c], c < rows[r].Count ? rows[r][c] : DefaultText(cols[c]), ctx).Error is { } why)
                    errors.Add(new(r + 1, cols[c].Name, why));
        }
        return errors;
    }

    /// <summary>A table as the plugin receives it: a list of rows, each an object keyed by column name with every cell
    /// resolved as its column's kind would be on its own. A missing trailing cell takes its column's default.</summary>
    private static (JsonNode? Node, string? Error) Table(PluginParam p, string text, PluginParamContext ctx)
    {
        var cols = p.Columns ?? [];
        var errors = TableErrors(p, text, ctx);
        if (errors.Count > 0)
            return (null, string.Join("; ", errors.Take(3).Select(e => e.Row == 0 ? $"the table {e.Message}"
                                                         : $"row {e.Row}{(e.Column is null ? "" : $", {Label(e.Column)}")}: {e.Message}"))
                          + (errors.Count > 3 ? $"; and {errors.Count - 3} more" : ""));
        var rows = TableRows(text)!;
        var a = new JsonArray();
        foreach (var row in rows)
        {
            var o = new JsonObject();
            for (int c = 0; c < cols.Count; c++)
                o[cols[c].Name] = ResolveOne(cols[c], c < row.Count ? row[c] : DefaultText(cols[c]), ctx).Node;
            a.Add(o);
        }
        return (a, null);

        string Label(string column) => cols.FirstOrDefault(c => c.Name == column)?.DisplayLabel ?? column;
    }

    /// <summary>Changes one cell of a table's text: <paramref name="row"/> is 1-based, and one past the last row appends a
    /// row of defaults first. The column is named as declared. Returns the new text, or why not.</summary>
    public static (string? Text, string? Error) SetTableCell(PluginParam p, string text, int row, string column, string value)
    {
        var rows = TableRows(text);
        if (rows is null) return (null, $"{p.DisplayLabel} is not a table of rows.");
        var cols = p.Columns ?? [];
        int c = cols.ToList().FindIndex(x => x.Name == column);
        if (c < 0) return (null, $"{p.DisplayLabel} has no column '{column}'. Its columns are {string.Join(", ", cols.Select(x => x.Name))}.");
        if (row < 1 || row > rows.Count + 1) return (null, $"{p.DisplayLabel} has {rows.Count} rows; row {row} is not one of them (row {rows.Count + 1} adds one).");
        if (row == rows.Count + 1) rows.Add([.. cols.Select(DefaultText)]);
        var cells = rows[row - 1];
        while (cells.Count < cols.Count) cells.Add(DefaultText(cols[cells.Count]));
        cells[c] = value;
        return (TableText(rows), null);
    }

    // ── Documents (X1) ──────────────────────────────────────────────────────────

    /// <summary>
    /// A <c>document</c> parameter: another document of this plugin's type, by a path relative to the document it is in.
    /// It is sent as that document's own content — <c>{path, name, params, state}</c>, its parameters resolved the same
    /// way — so the plugin reads the other design without reading a file. A document that refers back to one already
    /// being resolved is a loop and is refused with the chain named. Empty is no reference, sent as null.
    /// </summary>
    private static (JsonNode? Node, string? Error) Document(string t, PluginParamContext ctx)
    {
        if (t.Length == 0) return (null, null);
        if (ctx.Manifest is not { } manifest) return (null, "a document is resolved only with its plugin.");
        string from = ctx.DocumentPath is { } dp ? Path.GetDirectoryName(Path.GetFullPath(dp))! : ctx.WorkspaceDir ?? Directory.GetCurrentDirectory();
        string full = Path.GetFullPath(t, from);
        if (manifest.Document is { } type && !full.EndsWith(type.Extension, StringComparison.OrdinalIgnoreCase))
            return (null, $"{Path.GetFileName(full)} is not a {type.Extension} file.");
        var chain = (ctx.Chain ?? (ctx.DocumentPath is { } here ? [Path.GetFullPath(here)] : [])).ToList();
        if (chain.Any(c => string.Equals(c, full, StringComparison.OrdinalIgnoreCase)))
            return (null, string.Join(" → ", chain.Append(full).Select(Path.GetFileName)) + " is a loop: the documents refer to each other.");
        if (!File.Exists(full)) return (null, $"{full} does not exist.");
        var (doc, error) = PluginDocument.Read(full);
        if (doc is null) return (null, $"{Path.GetFileName(full)}: {error}");
        if (doc.PluginId != manifest.Id) return (null, $"{Path.GetFileName(full)} is a {doc.PluginId} document, not {manifest.Name}'s.");

        var inner = ctx with { DocumentPath = full, Chain = [.. chain, full] };
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var declared = manifest.ParamsOf(manifest.TypeOf(doc.Texts));
        foreach (var p in declared.Where(p => p.Kind != PluginParamKind.Readout))
            texts[p.Name] = doc.Texts.TryGetValue(p.Name, out var given) ? given : DefaultText(p);
        var (values, errors) = Resolve(declared, texts, inner);
        if (values is null)
            return (null, errors[0].Contains(" is a loop", StringComparison.Ordinal) ? errors[0][(errors[0].IndexOf(": ", StringComparison.Ordinal) + 2)..]
                                                                                     : $"{Path.GetFileName(full)}: {errors[0]}");
        return (new JsonObject
        {
            ["path"] = full, ["name"] = Path.GetFileNameWithoutExtension(full), ["params"] = values, ["state"] = doc.State?.DeepClone(),
        }, null);
    }

    /// <summary>Every document a resolved <c>params</c> object refers to, at any depth — what is watched for changes.</summary>
    public static IReadOnlyList<string> ReferencedDocuments(PluginManifest manifest, JsonObject? values)
    {
        var found = new List<string>();
        Walk(values, 0);
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        void Walk(JsonObject? v, int depth)
        {
            if (v is null || depth > 16) return;
            foreach (var p in manifest.Params.Where(p => p.Kind == PluginParamKind.Document))
                if (v[p.Name] is JsonObject o && o["path"] is JsonValue pv && pv.TryGetValue<string>(out var path))
                {
                    found.Add(path);
                    Walk(o["params"] as JsonObject, depth + 1);
                }
        }
    }

    // ── The workspace kinds ─────────────────────────────────────────────────────

    /// <summary>The options of a choice a reply's <c>pickers</c> leaves in its list: each one named, or matched by a name ending in <c>*</c>, in
    /// the choice's own order, and always the one <paramref name="chosen"/>.</summary>
    public static IReadOnlyList<string> Offered(IReadOnlyList<string> options, IReadOnlyList<string> given, string? chosen) =>
        [.. options.Where(o => o == chosen || given.Any(g => g.EndsWith('*') ? o.StartsWith(g[..^1], StringComparison.Ordinal) : o == g))];

    /// <summary>What a picker offers for <paramref name="p"/>, or null when it is not a picker.</summary>
    public static IReadOnlyList<string>? ChoicesFor(PluginParam p, string? workspaceDir) => p.Kind switch
    {
        PluginParamKind.Choice     => p.Options,
        PluginParamKind.Substrate  => SubstrateChoices(workspaceDir),
        PluginParamKind.Technology => p.Anywhere ? PluginTechnologies.Choices(workspaceDir) : TechnologyChoices(workspaceDir),
        PluginParamKind.Cell       => CellChoices(workspaceDir),
        PluginParamKind.Result     => ResultChoices(workspaceDir),
        PluginParamKind.Device     => PluginDevices.Choices(workspaceDir),
        _                          => null,
    };

    /// <summary>
    /// The text a parameter starts with: <paramref name="given"/> (the last used) or its default — except that a
    /// picker whose text is not one of its choices starts on its first choice, which is what the picker shows. Without
    /// that, a substrate with no default showed a substrate and sent nothing (brief-plg-3).
    /// </summary>
    public static string StartingText(PluginParam p, string? given, string? workspaceDir)
    {
        string text = p.Today(given ?? DefaultText(p));
        // A device may be a model outside the workspace, or none: it is never moved onto a choice.
        if (p.Kind == PluginParamKind.Device || p.Anywhere) return text;
        return ChoicesFor(p, workspaceDir) is { Count: > 0 } items && !items.Contains(text) ? items[0] : text;
    }

    /// <summary>The technologies a picker offers: every <c>.ctech</c> in the workspace, as a path relative to it.
    /// Bounded and dot-folder-free, like every other workspace walk.</summary>
    public static IReadOnlyList<string> TechnologyChoices(string? workspaceDir)
        => workspaceDir is null ? [] : Enumerate(workspaceDir, "*.ctech", 4)
            .Select(p => Path.GetRelativePath(workspaceDir, p).Replace('\\', '/')).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The substrates a picker offers: each technology's conductors, as "conductor : technology" — the
    /// conductor first, because it is the part that differs between rows and a narrow picker truncates the end.</summary>
    public static IReadOnlyList<string> SubstrateChoices(string? workspaceDir)
    {
        var list = new List<string>();
        foreach (string tech in TechnologyChoices(workspaceDir))
            if (TechnologyResolver.LoadForPath(Path.Combine(workspaceDir!, tech)) is { } t)
                foreach (var layer in t.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor && !l.IsGroundReference))
                    list.Add($"{layer.Name} : {tech}");
        return list;
    }

    /// <summary>The cells a picker offers: every folder holding a <c>.ccell</c>, relative to the workspace.</summary>
    public static IReadOnlyList<string> CellChoices(string? workspaceDir)
        => workspaceDir is null ? [] : Enumerate(workspaceDir, "*" + CircuitRF.Design.Cells.CellFolder.CcellFileName, 4)
            .Select(p => Path.GetRelativePath(workspaceDir, Path.GetDirectoryName(p)!).Replace('\\', '/'))
            .Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The results a picker offers: every Touchstone file and run <c>.npy</c> in the workspace.</summary>
    public static IReadOnlyList<string> ResultChoices(string? workspaceDir)
        => workspaceDir is null ? [] : Enumerate(workspaceDir, "*", 5)
            .Where(p => IsTouchstone(p) || p.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
            .Select(p => Path.GetRelativePath(workspaceDir, p).Replace('\\', '/')).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>What is wrong with a technology file that did not load, as it is said after the refusal; empty without a file.</summary>
    private static string Why(string? file)
    {
        if (file is null || !File.Exists(file)) return "";
        try { TechPersistence.LoadFromFile(file); return ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException or NotSupportedException) { return ": " + e.Message.TrimEnd('.'); }
    }

    private static (JsonNode?, string?) Technology(string t, PluginParamContext ctx, PluginParam p)
    {
        Technology? tech;
        string? full;
        if (p.Anywhere)
        {
            if (t.Length == 0) return (null, p.Optional ? null : "a technology is required.");
            (tech, full) = PluginTechnologies.Load(t, ctx.WorkspaceDir);
        }
        else
        {
            if (ctx.WorkspaceDir is null) return (null, "there is no workspace to take a technology from.");
            tech = TechnologyResolver.LoadForPath(full = Path.GetFullPath(t, ctx.WorkspaceDir));
        }
        if (tech is null) return (null, $"{t} is not a technology circuitRF can read{Why(full)}.");
        return (new JsonObject
        {
            ["id"]           = tech.Name,
            ["ref"]          = t,
            ["path"]         = full,
            ["dbuPerMicron"] = LayoutUnits.DefaultDbuPerMicron,
            ["displayUnit"]  = tech.DefaultDisplayUnit.ToString().ToLowerInvariant(),
            ["layers"]       = new JsonArray([.. tech.Layers.Select(l => (JsonNode)new JsonObject
                                   { ["name"] = l.Name, ["layer"] = l.Key.Layer, ["datatype"] = l.Key.Datatype, ["purpose"] = l.Purpose })]),
            ["stackup"]      = Stackup(tech),
            ["constants"]    = Constants(tech),
            ["rules"]        = new JsonArray([.. tech.DrcRules.Where(r => r.ValueDbu > 0).Select(r => (JsonNode)new JsonObject
                                   { ["name"] = r.Name, ["kind"] = r.Kind.ToString(), ["value"] = r.ValueDbu * 1e-6 / LayoutUnits.DefaultDbuPerMicron })]),
            ["outline"]      = new JsonArray([.. Layout.Em3d.Em3dGenerator.BoardOutlineLayers(tech) is { } edge
                                   ? tech.Layers.Where(l => edge.Contains(l.Key)).Select(l => (JsonNode)JsonValue.Create(l.Name)!) : []]),
        }, null);
    }

    /// <summary>The technology's named numbers, in the unit each is written in, with the two its stackup gives.</summary>
    private static JsonObject Constants(Technology tech)
    {
        var o = new JsonObject();
        foreach (var (name, expression) in Layout.PCells.MmicStackResolver.DeckConstants(tech).Select(c => (c.Name, c.Expression))
                     .Concat(tech.Constants.Select(c => (c.Name, c.Expression))))
            if (EvaluateQuantity(expression, "", null).Item1 is { } v) o[name] = v;
        return o;
    }

    private static (JsonNode?, string?) Substrate(string t, PluginParamContext ctx)
    {
        if (ctx.WorkspaceDir is null) return (null, "there is no workspace to take a substrate from.");
        int sep = t.IndexOf(" : ", StringComparison.Ordinal);
        if (sep < 0) return (null, $"'{t}' does not name a conductor and a technology.");
        string conductor = t[..sep].Trim();
        string techText = t[(sep + 3)..].Trim();
        string techPath = Path.GetFullPath(techText, ctx.WorkspaceDir);
        if (TechnologyResolver.LoadForPath(techPath) is not { } tech) return (null, $"{techText} is not a technology circuitRF can read.");

        var (sub, failure, _) = SubstrateResolver.ResolveElectrical(tech, new PCellLayerSelection(conductor, null));
        if (sub is null) return (null, failure?.Reason ?? $"{conductor} does not resolve to a substrate.");
        return (new JsonObject
        {
            ["technology"]   = techPath,
            ["dbuPerMicron"] = LayoutUnits.DefaultDbuPerMicron,   // so a plugin with only a substrate scales shapes right
            ["signal"]       = sub.SignalConductorName,
            ["ground"]       = sub.GroundConductorName,
            ["h"]            = sub.HeightMeters,
            ["er"]           = sub.RelativePermittivity,
            ["tanD"]         = sub.LossTangent,
            ["t"]            = sub.ThicknessMeters,
            ["sigma"]        = sub.ConductivitySPerM,
            ["roughness"]    = sub.RoughnessRmsMeters,
            ["stripline"]    = sub.IsStripline,
            ["stackup"]      = Stackup(tech),
        }, null);
    }

    /// <summary>Every stackup entry in base SI: thickness in metres, and only the fields its kind gives meaning to.</summary>
    private static JsonArray Stackup(Technology tech)
    {
        double metresPerDbu = 1e-6 / LayoutUnits.DefaultDbuPerMicron;
        var a = new JsonArray();
        foreach (var l in tech.Stackup.Layers)
        {
            var o = new JsonObject
            {
                ["kind"] = l.Kind.ToString().ToLowerInvariant(), ["name"] = l.Name, ["thickness"] = l.ThicknessDbu * metresPerDbu,
            };
            // The drawing layers this entry is drawn on, by name — what a layout view's shapes name (brief-plg-3 §3).
            if (l.DrawingLayers.Count > 0)
                o["layers"] = new JsonArray([.. l.DrawingLayers
                    .Select(k => tech.Layers.FirstOrDefault(d => d.Key == k)?.Name)
                    .Where(n => n is not null).Select(n => (JsonNode)JsonValue.Create(n)!)]);
            if (l.Kind == StackupKind.Dielectric) { o["er"] = l.Epsr; o["tanD"] = l.TanD; o["mur"] = l.Mur; if (l.Material is { Length: > 0 } material) o["material"] = material; if (l.OpenWithLayer is { Length: > 0 } open) o["openWith"] = open; }
            if (l.Kind == StackupKind.Conductor)
            {
                o["sigma"] = l.SigmaSm; o["isGround"] = l.IsGroundReference;
                if (l.RoughnessRmsM is { } r) o["roughness"] = r;
            }
            a.Add(o);
        }
        return a;
    }

    private static (JsonNode?, string?) Cell(string t, PluginParamContext ctx)
    {
        if (ctx.WorkspaceDir is null) return (null, "there is no workspace to take a cell from.");
        string dir = Path.GetFullPath(t, ctx.WorkspaceDir);
        if (!File.Exists(Path.Combine(dir, CircuitRF.Design.Cells.CellFolder.CcellFileName))) return (null, $"{t} is not a cell.");
        var views = new JsonObject();
        foreach (var type in Enum.GetValues<CircuitRF.Design.Cells.ViewType>())
        {
            string sub = CircuitRF.Design.Cells.CellFolder.SubFolderPath(dir, type);
            if (!Directory.Exists(sub)) continue;
            var files = Directory.EnumerateFiles(sub, "*" + CircuitRF.Design.Cells.CellFolder.ViewExtension(type)).Order(StringComparer.Ordinal).ToList();
            if (files.Count > 0) views[CircuitRF.Design.Cells.CellFolder.SubFolderName(type)] = new JsonArray([.. files.Select(f => (JsonNode)JsonValue.Create(f)!)]);
        }
        return (new JsonObject { ["path"] = dir, ["name"] = Path.GetFileName(dir), ["views"] = views }, null);
    }

    private static (JsonNode?, string?) Result(string t, PluginParamContext ctx)
    {
        string full = Path.GetFullPath(t, ctx.WorkspaceDir ?? Directory.GetCurrentDirectory());
        if (!File.Exists(full)) return (null, $"{t} does not exist.");
        var o = new JsonObject { ["path"] = full };
        if (IsTouchstone(full))
        {
            try
            {
                var snp = RfCore.TouchstoneIO.ReadFile(full, readComments: false);
                o["ports"] = snp.Matrices.Length > 0 ? snp.Matrices[0].RowCount : 0;
                if (snp.Frequencies.Length > 0) { o["fmin"] = snp.Frequencies[0]; o["fmax"] = snp.Frequencies[^1]; }
            }
            catch (Exception e) when (e is IOException or FormatException or InvalidDataException or UnauthorizedAccessException)
            {
                return (null, $"{Path.GetFileName(full)} could not be read ({e.Message}).");
            }
        }
        return (o, null);
    }

    private static bool IsTouchstone(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Length >= 4 && ext[1] is 's' or 'S' && ext[^1] is 'p' or 'P' && int.TryParse(ext[2..^1], out _);
    }

    internal static IEnumerable<string> Enumerate(string root, string pattern, int depth)
    {
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var (dir, d) = pending.Pop();
            string[] files, dirs;
            try { files = Directory.GetFiles(dir, pattern); dirs = Directory.GetDirectories(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (string f in files) yield return f;
            if (d >= depth) continue;
            foreach (string sub in dirs)
                if (!Path.GetFileName(sub).StartsWith('.') && new DirectoryInfo(sub).LinkTarget is null) pending.Push((sub, d + 1));
        }
    }
}

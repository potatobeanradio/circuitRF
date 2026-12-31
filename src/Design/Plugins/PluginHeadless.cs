using System.Text.Json;
using System.Text.Json.Nodes;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// The plugin settings this installation has recorded, read from a <c>preferences.json</c> with no application running
/// (brief-plg-5): what <c>circuitRF plugin</c> and the MCP tool list, permit and start with. The keys are the ones
/// <c>AppPreferences</c> writes, so the command line and the window answer from one record. A missing or malformed file
/// is no settings, never a throw.
/// </summary>
/// <param name="Path">The preferences file these were read from — where <see cref="Trust"/> records a decision.</param>
public sealed record PluginPreferences(
    string Path,
    bool? Enabled,
    IReadOnlyList<string> LinkedFolders,
    IReadOnlyDictionary<string, string> ActiveVersions)
{
    public const string LinksKey  = "plugin_links";
    public const string ActiveKey = "plugin_active";

    /// <summary>The settings recorded in <paramref name="path"/> (this user's by default).</summary>
    public static PluginPreferences Read(string? path = null)
    {
        path ??= UserStateDirectory.PreferencesPath;
        bool? enabled = null;
        var links = new List<string>();
        var active = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
            {
                if (root[PluginPolicy.PreferenceKey] is JsonValue e && e.TryGetValue<bool>(out bool on)) enabled = on;
                if (root[LinksKey] is JsonArray la)
                    foreach (var l in la)
                        if (l is JsonValue lv && lv.TryGetValue<string>(out var s) && s.Length > 0) links.Add(s);
                if (root[ActiveKey] is JsonObject ao)
                    foreach (var (id, v) in ao)
                        if (v is JsonValue vv && vv.TryGetValue<string>(out var ver)) active[id] = ver;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new PluginPreferences(path, enabled, links, active);
    }

    /// <summary>Where the plugins menu looks, with <c>CRF_PLUGIN_PATH</c> from <paramref name="environment"/>.</summary>
    public PluginCatalogSources Sources(Func<string, string?>? environment = null)
        => new(PluginCatalogSources.DefaultRoot, LinkedFolders,
               (environment ?? Environment.GetEnvironmentVariable)(PluginCatalogSources.EnvironmentVariable), ActiveVersions);

    /// <summary>The policy, the administrator's marker beside <paramref name="installRoot"/> first.</summary>
    public PluginPolicyState Policy(string? installRoot, Func<string, string?>? environment = null)
        => PluginPolicy.Resolve(installRoot, Enabled, environment);

    /// <summary>
    /// The decisions recorded in this file, READ-ONLY. Nothing below the window may grant a plugin permission — the
    /// person does that in circuitRF itself (owner decision, 2026-11-10) — so the store a headless caller gets writes
    /// nothing; <see cref="RecordDenial"/> is the one change it may make.
    /// </summary>
    public PluginTrustStore Trust() => PluginTrustStore.FromRecordedPreferences(Path);

    /// <summary>
    /// Takes a plugin's permission away: records <paramref name="pluginDirectory"/> as denied under
    /// <see cref="PluginTrustStore.PreferenceKey"/>, the key the window's prompt writes, merged so every other setting in
    /// the file is kept. Returns whether the file now says so. There is deliberately no counterpart that allows.
    /// </summary>
    public bool RecordDenial(string pluginDirectory)
    {
        string key = PluginTrustStore.Key(pluginDirectory);
        if (!Edit(Path, root =>
            {
                var table = root[PluginTrustStore.PreferenceKey] as JsonObject ?? new JsonObject();
                table[key] = false;
                root[PluginTrustStore.PreferenceKey] = Sorted(table);
            }))
            return false;
        return PluginTrustStore.FromRecordedPreferences(Path).Decide(pluginDirectory) == PluginTrustDecision.Denied;
    }

    /// <summary>The per-plugin keys circuitRF remembers by id — what an uninstall forgets (brief-plg-6 §1).</summary>
    public const string DialogWidthsKey = "plugin_dialog_widths", WindowsKey = "plugin_windows", LastParamsKey = "plugin_last_params", ToolsMenuKey = "plugin_tools_menu";

    /// <summary>
    /// Changes <paramref name="path"/> by editing its JSON object in place and writing it back whole — every key the edit
    /// does not touch is kept as it was in the file. Returns false, and writes nothing, when the file is not a JSON object
    /// (it holds every other setting, so it is left alone rather than replaced) or cannot be written. A missing file is an
    /// empty object.
    /// </summary>
    public static bool Edit(string path, Action<JsonObject> edit)
    {
        try
        {
            JsonObject root = new();
            if (File.Exists(path))
            {
                try { if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject read) root = read; else return false; }
                catch (JsonException) { return false; }
            }
            edit(root);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Removes the permission recorded for each of <paramref name="directories"/>: an uninstalled plugin's folder
    /// is not asked about again, it is gone. Removing is not allowing — a later install there is <c>not asked</c>.</summary>
    public static void RemoveTrust(JsonObject root, IEnumerable<string> directories)
    {
        if (root[PluginTrustStore.PreferenceKey] is not JsonObject table) return;
        foreach (string dir in directories)
        {
            string key = PluginTrustStore.Key(dir);
            foreach (string k in table.Select(kv => kv.Key).Where(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)).ToList())
                table.Remove(k);
        }
    }

    /// <summary>Forgets what was remembered for plugin <paramref name="id"/>: its dialog width, its window, the parameters
    /// last sent from it in every workspace, and its recorded active version.</summary>
    public static void Forget(JsonObject root, string id)
    {
        (root[DialogWidthsKey] as JsonObject)?.Remove(id);
        (root[WindowsKey] as JsonObject)?.Remove(id);
        if (root[ToolsMenuKey] is JsonArray shown)
            foreach (var one in shown.Where(n => n is JsonValue v && v.TryGetValue<string>(out var s) && s == id).ToList()) shown.Remove(one);
        (root[ActiveKey] as JsonObject)?.Remove(id);
        if (root[LastParamsKey] is JsonObject last)
            foreach (string k in last.Select(kv => kv.Key).Where(k => k.StartsWith(id + "|", StringComparison.Ordinal)).ToList())
                last.Remove(k);
    }

    private static JsonObject Sorted(JsonObject table)
    {
        var sorted = new JsonObject();
        foreach (var (k, v) in table.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList()) sorted[k] = v?.DeepClone();
        return sorted;
    }
}

/// <summary>One headless run, asked for (<c>plugins.md</c> P-7). Every input is an argument.</summary>
/// <param name="Given">Parameter text by name — <c>--set name=value</c>. A parameter not given starts where the panel
/// starts it (<see cref="PluginParams.StartingText"/>).</param>
/// <param name="WorkspaceDir">The workspace parameters resolve against and the plugin is told about.</param>
/// <param name="ContextPath">What the plugin was opened on — a cell, a layout, a result — or null.</param>
/// <param name="PlaceInto">With a workspace, <c>commit</c> follows the <c>update</c> and the cells are placed there.</param>
/// <param name="CellName">The name to place under (one cell); null takes the plugin's.</param>
/// <param name="Replace">Write over an existing cell of that name.</param>
public sealed record PluginHeadlessRequest(
    IReadOnlyDictionary<string, string> Given,
    string? WorkspaceDir = null,
    string? ContextPath = null,
    string? PlaceInto = null,
    string? CellName = null,
    bool Replace = false)
{
    /// <summary>A plugin document the run opens (X1): its values are the starting ones, <see cref="Given"/> changes
    /// them, its state is sent, and a <c>document</c> parameter resolves beside it.</summary>
    public string? DocumentPath { get; init; }
    /// <summary>The schematic instance the run is opened on, <c>&lt;schematic&gt;#&lt;instance&gt;</c> (brief S2L-1 R-s2l1-6): <c>hello.context</c>
    /// carries it as a right-click on that instance would, after the same refusals (<see cref="PluginInstanceTarget"/>). The plugin has to
    /// claim the instance's type.</summary>
    public string? Instance { get; init; }
    /// <summary>With <c>PlaceInto</c>: the schematic instance the placed cell takes the place of, <c>&lt;schematic&gt;#&lt;instance&gt;</c>
    /// (brief S2L-2 R-s2l2-6), as <c>placed.replaces</c> says it; it wins over what the plugin names.</summary>
    public string? ReplaceInstance { get; init; }
    /// <summary>The document's state, sent with the <c>update</c>.</summary>
    public JsonNode? State { get; init; }
    /// <summary>A button's action to send in place of the <c>update</c> (<c>--action</c>, DOH-6): what a panel's button
    /// does, headless — a run the plugin keeps behind a button, such as an extraction, is reachable from the command line.</summary>
    public string? Action { get; init; }
    /// <summary>Asks the plugin for the file it makes rather than a cell (brief S2L-4 R-s2l4-7): <c>commit</c> alone, with nothing placed,
    /// and what its <c>exports</c> name written here. A folder, or a path ending in a separator, takes each under its own name; any other
    /// path is the one file's.</summary>
    public string? ExportTo { get; init; }
    /// <summary>Each parameter's starting text, before <see cref="Given"/> — the document's. Null starts where the panel
    /// starts.</summary>
    public IReadOnlyDictionary<string, string>? Starting { get; init; }
}

/// <summary>What one headless run did. The session stays open — the staging folder its views name with it — until
/// this is disposed, so a caller can write the views out first.</summary>
public sealed class PluginHeadlessRun : IAsyncDisposable
{
    private readonly PluginSession? _session;

    internal PluginHeadlessRun(PluginSession? session) => _session = session;

    /// <summary>Why nothing was asked of the plugin: a parameter that does not resolve, or a plugin that has no headless
    /// form. Empty when it was asked.</summary>
    public IReadOnlyList<string> Refusals { get; init; } = [];
    /// <summary>The process host's refusal or failure — not permitted, disabled, would not start, exited, timed out.</summary>
    public PluginFailure? Failure { get; init; }
    /// <summary>The <c>params</c> the plugin was sent.</summary>
    public JsonObject? Values { get; init; }
    /// <summary>Each parameter's text as sent — what a document run writes back (X1).</summary>
    public IReadOnlyDictionary<string, string>? Texts { get; init; }
    /// <summary>The state after the run: the reply's when it gave one, else the document's (X1).</summary>
    public JsonNode? State { get; init; }
    /// <summary>The <c>update</c>'s reply.</summary>
    public PluginReply? Reply { get; init; }
    /// <summary>Each view of the reply as a panel holds it, ready for <see cref="PluginViews.Read"/>.</summary>
    public IReadOnlyList<PluginViewBody> Views { get; init; } = [];
    /// <summary><c>commit</c>'s answer, when a placement was asked for and the update had no error.</summary>
    public PluginPlaced? Placed { get; init; }
    /// <summary>Each staged cell's placement, in order; the run stops at the first that was not placed.</summary>
    public IReadOnlyList<PluginPlacementResult> Placements { get; init; } = [];
    /// <summary>The files <see cref="PluginHeadlessRequest.ExportTo"/> wrote, in the plugin's order.</summary>
    public IReadOnlyList<string> Exported { get; init; } = [];
    public string? StagingDirectory => _session?.StagingDirectory;
    public IReadOnlyList<string> StderrTail => _session?.StderrTail ?? Failure?.StderrTail ?? [];

    /// <summary>Whether anything stopped the run short of what was asked: a refusal, a failure, a plugin error, or a
    /// placement that did not happen.</summary>
    public bool Failed => Refusals.Count > 0 || Failure is not null || Reply?.HasError == true || Placed?.HasError == true
                          || Placements.Any(p => p.Outcome != PluginPlacementOutcome.Placed)
                          || (Placed is { Cells.Count: 0 } && Exported.Count == 0);

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.ByeAsync();
    }
}

/// <summary>
/// <c>circuitRF plugin run</c> and the MCP <c>plugin</c> tool (brief-plg-5): <c>hello</c> in <c>headless</c> mode, one
/// <c>update</c> with the panel's starting values overridden by what was given, and with a workspace to place into,
/// <c>commit</c> and <see cref="PluginPlacement.Place"/> — the function the panel's Place in workspace calls, handed the
/// layout view the same way (<see cref="PluginPlacement.LayoutViewFor"/>). Nothing here asks a question: an existing
/// cell comes back as <see cref="PluginPlacementOutcome.NameTaken"/>, which the caller turns into its own refusal.
/// </summary>
public static class PluginHeadless
{
    /// <summary>The plugin called <paramref name="id"/>, or null.</summary>
    public static PluginEntry? Find(IReadOnlyList<PluginEntry> entries, string id)
        => entries.FirstOrDefault(e => string.Equals(e.Manifest?.Id, id, StringComparison.Ordinal))
           ?? entries.FirstOrDefault(e => e.Manifest is null && string.Equals(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(e.Directory)), id, StringComparison.Ordinal));

    /// <summary>
    /// <c>hello</c>'s <c>context</c> for a run opened on <paramref name="path"/> (<c>plugins.md</c> §6.2): the path, and
    /// which of the manifest's <c>contexts</c> it is — a folder is a cell, a <c>.clay</c> a layout, a <c>.ctech</c> a
    /// technology, a Touchstone file or run <c>.npy</c> a result.
    /// </summary>
    public static JsonObject Context(string? workspaceDir, string? path)
    {
        var o = new JsonObject();
        if (workspaceDir is not null) o["workspace"] = workspaceDir;
        if (path is null) return o;
        string full = System.IO.Path.GetFullPath(path);
        string ext = System.IO.Path.GetExtension(full).ToLowerInvariant();
        string? kind = Directory.Exists(full) ? "cell"
                     : ext == ".clay" ? "layout"
                     : ext == ".ctech" ? "technology"
                     : ext == ".npy" || System.Text.RegularExpressions.Regex.IsMatch(ext, @"^\.s\d+p$") ? "result"
                     : null;
        if (kind is not null) o[kind] = full;
        o["path"] = full;
        return o;
    }

    /// <summary>The parameters as the plugin receives them: each given text, else where the panel starts it.</summary>
    public static (JsonObject? Values, IReadOnlyList<string> Errors) Resolve(PluginManifest manifest, IReadOnlyDictionary<string, string> given, string? workspaceDir)
    {
        var (values, errors, _) = Resolve(manifest, given, new PluginParamContext(workspaceDir, Manifest: manifest), null);
        return (values, errors);
    }

    /// <summary>
    /// The same, starting from <paramref name="starting"/> (a document's text) where given, and returning each
    /// parameter's text as sent. A table cell is given as <c>name[row].column</c>, the row 1-based as the panel numbers
    /// it, and one past the last row appends a row (X2); a whole table as <c>name</c> with its rows as JSON.
    /// </summary>
    public static (JsonObject? Values, IReadOnlyList<string> Errors, IReadOnlyDictionary<string, string> Texts) Resolve(
        PluginManifest manifest, IReadOnlyDictionary<string, string> given, PluginParamContext context, IReadOnlyDictionary<string, string>? starting)
    {
        string? workspaceDir = context.WorkspaceDir;
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var cells = new List<(string Name, int Row, string Column, string Value)>();
        var plain = new Dictionary<string, string>(StringComparer.Ordinal);
        var cellErrors = new List<string>();
        foreach (var (key, value) in given)
        {
            var m = System.Text.RegularExpressions.Regex.Match(key, @"^([A-Za-z_][A-Za-z0-9_]*)\[(\d+)\]\.([A-Za-z_][A-Za-z0-9_]*)$");
            if (m.Success) cells.Add((m.Groups[1].Value, int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), m.Groups[3].Value, value));
            else plain[key] = value;
        }
        given = plain;
        var errors = new List<string>();
        var refused = new HashSet<string>(StringComparer.Ordinal);
        // the document's type first: it says which parameters there are
        string? type = manifest.TypeParam is { } kind && given.TryGetValue(kind.Name, out var said) ? kind.Today(said) : manifest.TypeOf(starting);
        var declared = manifest.ParamsOf(type);
        foreach (string name in given.Keys.Concat(cells.Select(c => c.Name)).Distinct())
            if (manifest.Params.FirstOrDefault(p => p.Name == name) is { } other && !other.Belongs(type)) { errors.Add(manifest.NotOfType(other, type)); refused.Add(name); }
        foreach (var p in declared.Where(p => p.Kind != PluginParamKind.Readout))
        {
            if (!given.TryGetValue(p.Name, out var g))
            {
                texts[p.Name] = PluginParams.StartingText(p, starting?.GetValueOrDefault(p.Name), workspaceDir);
                continue;
            }
            // A picker's value may be given by its short name — a conductor, a technology or cell folder's name — when
            // that names one choice; a value that names none is refused with every choice listed.
            if (PluginParams.ChoicesFor(p, workspaceDir) is { } choices && p.Kind != PluginParamKind.Choice)
            {
                g = Pick(choices, g) ?? g;
                if (PluginParams.ResolveValue(p, g, context).Error is { } bad)
                {
                    errors.Add($"{p.DisplayLabel}: {bad}" + (workspaceDir is null ? ""
                        : choices.Count == 0 ? " The workspace offers none."
                        : $" The workspace offers: {string.Join("; ", choices)}."));
                    refused.Add(p.DisplayLabel);
                }
            }
            texts[p.Name] = g;
        }
        // Table cells, in the order given, after any whole-table value.
        foreach (var (name, row, column, value) in cells)
        {
            if (refused.Contains(name) && !texts.ContainsKey(name)) continue;
            if (manifest.Params.FirstOrDefault(p => p.Name == name) is not { Kind: PluginParamKind.Table } table)
            {
                errors.Add($"{name}[{row}].{column}: {name} is not a table parameter, so it has no cells.");
                continue;
            }
            var (next, why) = PluginParams.SetTableCell(table, texts[name], row, column, value);
            if (why is not null) errors.Add($"{name}[{row}].{column}: {why}");
            else texts[name] = next!;
        }
        var sent = new Dictionary<string, string>(texts, StringComparer.Ordinal);
        foreach (var (name, text) in given)
            if (!texts.ContainsKey(name) && !refused.Contains(name) && !manifest.Params.Any(p => p.Name == name && p.Kind != PluginParamKind.Readout))
                texts[name] = text;   // unknown or a readout: Resolve refuses it by name
        var (values, more) = PluginParams.Resolve(declared, texts, context with { Manifest = manifest });
        errors.AddRange(more.Where(e => !refused.Any(label => e.StartsWith(label + ": ", StringComparison.Ordinal))));
        return (errors.Count == 0 ? values : null, errors, sent);

        static string? Pick(IReadOnlyList<string> choices, string text)
        {
            string t = text.Trim();
            if (choices.Contains(t)) return t;
            var byName = choices.Where(c => string.Equals(ShortName(c), t, StringComparison.OrdinalIgnoreCase)).ToList();
            return byName.Count == 1 ? byName[0] : null;
        }

        static string ShortName(string choice)
        {
            int sep = choice.IndexOf(" : ", StringComparison.Ordinal);
            if (sep >= 0) return choice[..sep].Trim();
            return System.IO.Path.GetFileNameWithoutExtension(choice.TrimEnd('/'));
        }
    }

    /// <summary><c>&lt;schematic&gt;#&lt;instance&gt;</c> as the swap names it, or null.</summary>
    private static PluginReplaces? ReplacesOf(string? spec)
        => spec is not null && PluginInstanceTarget.TrySplit(spec, out string schematic, out string instance)
            ? new PluginReplaces(Path.GetFullPath(schematic), instance) : null;

    /// <summary>Why <paramref name="manifest"/> cannot be run with no display, or null.</summary>
    public static string? NoHeadlessForm(PluginManifest manifest)
        => manifest.HasHeadlessForm ? null
         : $"{manifest.Name} is a window plugin with no headless form: it declares no parameters, so there is nothing to run without its own window.";

    /// <summary>The commit whose files go where the caller said (<see cref="PluginHeadlessRequest.ExportTo"/>). The plugin writes only its
    /// staging folder; circuitRF does the copying.</summary>
    private static async Task<PluginHeadlessRun> ExportAsync(PluginSession session, JsonObject values, IReadOnlyDictionary<string, string>? texts,
        PluginHeadlessRequest request, string to, CancellationToken ct)
    {
        var made = await session.CommitAsync(values, request.State, ct);
        if (made.Failure is { } failure) return new PluginHeadlessRun(session) { Failure = failure, Values = values, Texts = texts };
        var answer = made.Value!;
        if (answer.HasError) return Done([], []);
        if (answer.Exports.Count == 0) return Done([], [$"{session.Manifest.Name} made nothing to export."]);

        bool folder = Directory.Exists(to) || Path.EndsInDirectorySeparator(to);
        if (!folder && answer.Exports.Count > 1)
            return Done([], [$"{session.Manifest.Name} made {answer.Exports.Count} files; name a folder to export them to."]);
        var written = new List<string>();
        try
        {
            foreach (var export in answer.Exports)
            {
                string target = Path.GetFullPath(folder ? Path.Combine(to, Path.GetFileName(export.File)) : to);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(export.File, target, overwrite: true);
                written.Add(target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Done(written, [$"The export could not be written: {e.Message}"]); }
        return Done(written, []);

        PluginHeadlessRun Done(IReadOnlyList<string> files, IReadOnlyList<string> refusals)
            => new(session) { Values = values, Texts = texts, State = request.State, Placed = answer, Exported = files, Refusals = refusals };
    }

    public static async Task<PluginHeadlessRun> RunAsync(PluginEntry entry, PluginHeadlessRequest request, PluginStartOptions options, CancellationToken ct = default)
    {
        // Policy and permission before anything else is judged, as the process host orders them.
        if (PluginSession.Refusal(entry, options) is { } refused0) return new PluginHeadlessRun(null) { Failure = refused0 };
        if (entry.Manifest is { } m && NoHeadlessForm(m) is { } windowOnly) return new PluginHeadlessRun(null) { Refusals = [windowOnly] };

        // The instance, when the run is opened on one: circuitRF's own refusals come before the plugin has a process (R-s2l1-5)
        JsonObject? instanceContext = null;
        if (request.Instance is { } spec)
        {
            if (!PluginInstanceTarget.TrySplit(spec, out string csch, out string instanceName))
                return new PluginHeadlessRun(null) { Refusals = [$"--instance takes <schematic>#<instance>, not '{spec}'."] };
            var target = PluginInstanceTarget.FromFile(csch, instanceName, request.WorkspaceDir);
            if (!target.Ok) return new PluginHeadlessRun(null) { Refusals = [target.Refusal!] };
            if (entry.Manifest is { } claimant && !claimant.InstanceContexts.Any(c => c.Claims(target.ComponentType!)))
                return new PluginHeadlessRun(null) { Refusals = [$"{claimant.Name} is not offered from a {target.ComponentType} instance: its manifest claims {(claimant.InstanceContexts.Count == 0 ? "no instance type" : string.Join(", ", claimant.InstanceContexts.Select(c => c.Type)))}."] };
            instanceContext = target.Context;
        }

        // Then the parameters: a value that does not resolve is refused before any process exists.
        JsonObject? values = null;
        IReadOnlyDictionary<string, string>? texts = null;
        if (entry.Manifest is { } manifest)
        {
            var (resolved, errors, sent) = Resolve(manifest, request.Given,
                new PluginParamContext(request.WorkspaceDir, Manifest: manifest, DocumentPath: request.DocumentPath), request.Starting);
            if (errors.Count > 0) return new PluginHeadlessRun(null) { Refusals = errors };
            values = resolved;
            texts = sent;
        }

        var started = PluginSession.Start(entry, options with
        {
            Mode = "headless",
            WorkspaceDir = request.WorkspaceDir,
            Context = instanceContext ?? (request.ContextPath is null ? options.Context : Context(request.WorkspaceDir, request.ContextPath)),
        });
        if (started.Failure is { } refused) return new PluginHeadlessRun(null) { Failure = refused };
        var session = started.Value!;

        var hello = await session.HelloAsync(ct);
        if (hello.Failure is { } hf) return new PluginHeadlessRun(session) { Failure = hf, Values = values };

        if (request.ExportTo is { } to) return await ExportAsync(session, values!, texts, request, to, ct);

        var update = request.Action is { } act
            ? await session.ActionAsync(act, values!, request.State, ct)
            : await session.UpdateAsync(values!, request.State, ct);
        if (update.Failure is { } uf) return new PluginHeadlessRun(session) { Failure = uf, Values = values };
        var reply = update.Value!;
        var state = reply.HasState ? reply.State : request.State;
        // what belongs to another type of document is absent, whatever the plugin sent
        if (entry.Manifest is { TypeParam: not null } typed)
        {
            string? type = typed.TypeOf(texts);
            foreach (var p in typed.Params.Where(p => p.Kind == PluginParamKind.Readout && !p.Belongs(type))) reply.Readouts.Remove(p.Name);
        }

        var bodies = new List<PluginViewBody>();
        foreach (var (name, body) in reply.Views)
            if (body is not null)
                bodies.Add(new PluginViewBody(name, body.DeepClone(), reply.Payload, (JsonObject)values!.DeepClone(), 1)
                { StagingDir = session.StagingDirectory });

        // what the reply set is the design placed and saved from here on, as it is in the panel
        if (reply.Set is { Count: > 0 } set && entry.Manifest is { } declared)
        {
            var now = new Dictionary<string, string>(texts ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            foreach (var (name, node) in set)
                if (declared.ParamsOf(declared.TypeOf(texts)).FirstOrDefault(p => p.Name == name && p.Kind != PluginParamKind.Readout && !p.IsDocumentType) is { } p) now[name] = PluginValueFormat.ControlText(p, node);
            var (resolved, errors, sent) = Resolve(declared, now, new PluginParamContext(request.WorkspaceDir, Manifest: declared, DocumentPath: request.DocumentPath), request.Starting);
            if (errors.Count == 0) (values, texts) = (resolved, sent);
            else reply = reply with { Messages = [.. reply.Messages, .. errors.Select(e => new PluginMessage("warning", $"The plugin's values were not taken: {e}"))] };
        }

        if (request.PlaceInto is not { } workspace || reply.HasError)
            return new PluginHeadlessRun(session) { Values = values, Reply = reply, Views = bodies, Texts = texts, State = state };

        var placed = await session.CommitAsync(values!, state, ct);
        // cells that go in one folder are renamed by the parameter that named them, and staged again
        if (placed.Value is { Folder: not null, NameParam: { } by } && request.CellName is { } called && (string?)values![by] != called)
        {
            values[by] = called;
            placed = await session.CommitAsync(values, state, ct);
        }
        if (placed.Failure is { } cf) return new PluginHeadlessRun(session) { Failure = cf, Values = values, Reply = reply, Views = bodies, Texts = texts, State = state };
        var answer = placed.Value!;

        if (answer.HasState) state = answer.State;
        var placements = new List<PluginPlacementResult>();
        var folder = PluginPlacement.FolderState(workspace, answer);
        if (!answer.HasError && (folder == PlacedFolderState.NotAFolder || folder == PlacedFolderState.Taken && !request.Replace))
            placements.Add(new PluginPlacementResult(PluginPlacementOutcome.NameTaken, answer.Folder!, Path.Combine(workspace, answer.Folder!), [], null, []));
        else if (!answer.HasError)
            foreach (var cell in answer.Cells)
            {
                var result = PluginPlacement.Place(new PluginPlacementRequest(workspace, session.Manifest, cell, answer.Messages,
                    CellName: answer.Cells.Count == 1 ? request.CellName : null,
                    Replace: request.Replace,
                    Replaces: ReplacesOf(request.ReplaceInstance),
                    Layout: cell.LayoutView is { } lv
                        ? PluginPlacement.LayoutViewFor(bodies.FirstOrDefault(b => b.Name == lv), lv, session.Manifest, request.WorkspaceDir ?? workspace, values)
                        : null) { Folder = answer.Folder, RestorePoint = placements.Count == 0 });
                placements.Add(result);
                if (result.Outcome != PluginPlacementOutcome.Placed) break;
            }

        return new PluginHeadlessRun(session)
        {
            Values = values, Reply = reply, Views = bodies, Placed = answer, Placements = placements, Texts = texts, State = state,
        };
    }
}

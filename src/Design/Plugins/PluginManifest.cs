using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Design.Plugins;

/// <summary>The plugin contract versions this build speaks (<c>plugins.md</c> §12). A plugin written against a
/// newer one is listed dimmed, never started.</summary>
public static class PluginApi
{
    public const int Min = 1;
    public const int Max = 6;

    /// <summary>The contract version that adds a plugin document type, table and document parameters, the step list,
    /// plot cursors and the settled slider (DOH-3, X1 to X4). A manifest using any of them declares at least this, so an
    /// older circuitRF lists it dimmed rather than misreading it (<c>plugins.md</c> §12).</summary>
    public const int Documents = 2;

    /// <summary>The contract version that lets <c>contexts</c> hold an instance context, <c>{"instance": "SnP", "label": "…"}</c>
    /// (brief S2L-1), and gives <c>hello.context</c> the instance. A manifest using it declares at least this (<c>plugins.md</c> §12).</summary>
    public const int Instance = 3;

    /// <summary>The contract version that adds tabs drawn as a row of glyphs in the toolbar with sliders beside them, the plugin's own
    /// glyphs (<c>ui.glyphs</c>), its own second windows (<c>ui.windows</c>), a step's and a table cell's judged states and a
    /// choice's former names (<c>was</c>). A manifest using any of them declares at least this (<c>plugins.md</c> §12).</summary>
    public const int Toolbar = 4;

    /// <summary>The contract version that adds a whole number picked from a list the plugin sends (<c>"control": "picker"</c>, <c>pickers</c> in a
    /// reply), and a placed cell's drawing (<c>arrange</c>) and 3D ports (<c>derive.ports3d</c>) (<c>plugins.md</c> §12).</summary>
    public const int Picker = 5;

    /// <summary>The contract version that adds a choice marked as the document's type (<c>"documentType": true</c>) and what belongs to some of its
    /// values only (<c>"for"</c>, on a parameter and on a panel's elements) (<c>plugins.md</c> §12).</summary>
    public const int Types = 6;
}

/// <summary>A plugin's offer from a schematic instance (brief S2L-1 R-s2l1-1): the component type it claims, and the menu text.</summary>
public sealed record PluginInstanceContext(string Type, string Label)
{
    /// <summary>Whether this claims <paramref name="componentType"/> (<c>SnP</c>, <c>Deembed</c>…), compared as the elaborator does: ignoring case.</summary>
    public bool Claims(string componentType) => string.Equals(Type, componentType, StringComparison.OrdinalIgnoreCase);

    /// <summary>The instance contexts in a <c>contexts</c> array: the object entries, each needing <c>instance</c> and <c>label</c>. The
    /// plain strings (a cell, a layout…) are not these and are skipped here. A manifest has to declare <paramref name="apiVersion"/>
    /// of at least <see cref="PluginApi.Instance"/> to use one, which is reported against <paramref name="where"/>; a list entry
    /// is read with <paramref name="apiVersion"/> 0 and takes no such check.</summary>
    public static IReadOnlyList<PluginInstanceContext> Read(JsonElement contexts, string where, int apiVersion, List<PluginDiagnostic> d)
    {
        var list = new List<PluginInstanceContext>();
        if (contexts.ValueKind != JsonValueKind.Array) return list;
        int i = 0;
        foreach (var c in contexts.EnumerateArray())
        {
            string at = $"{where}[{i++}]";
            if (c.ValueKind == JsonValueKind.String) continue;
            if (c.ValueKind != JsonValueKind.Object) { d.Add(new(at, "is a string or an object.")); continue; }
            if (apiVersion is > 0 and < PluginApi.Instance)
            {
                d.Add(new(at, $"an instance context needs apiVersion {PluginApi.Instance}."));
                continue;
            }
            string? type = c.TryGetProperty("instance", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()?.Trim() : null;
            string? label = c.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString()?.Trim() : null;
            if (string.IsNullOrEmpty(type)) d.Add(new($"{at}.instance", "is required: the component type it is offered from."));
            if (string.IsNullOrEmpty(label)) d.Add(new($"{at}.label", "is required: the menu text."));
            if (!string.IsNullOrEmpty(type) && !string.IsNullOrEmpty(label)) list.Add(new PluginInstanceContext(type, label));
        }
        return list;
    }
}

/// <summary>What a plugin is shown as (<c>plugins.md</c> §3).</summary>
public enum PluginKind
{
    /// <summary>circuitRF draws a panel from the manifest's <c>ui</c> (brief 2).</summary>
    Panel,
    /// <summary>A parameter dialog, then one run — no panel.</summary>
    Action,
    /// <summary>The plugin opens its own window (brief 4).</summary>
    Window,
}

/// <summary>The kinds a parameter may be (<c>plugins.md</c> §3.1).</summary>
public enum PluginParamKind { Quantity, Int, Real, Bool, String, Choice, File, Substrate, Technology, Cell, Result, Readout, Table, Document, Device }

/// <summary>A plugin's document type (X1, DOH-3): the extension its files carry and what one is called. circuitRF owns
/// New, Open, Save, undo and the window's dirty mark; the file holds the parameters and the plugin's own state.</summary>
public sealed record PluginDocumentType(string Extension, string Name);

/// <summary>One declared parameter. <see cref="Default"/>, <see cref="Min"/> and <see cref="Max"/> are kept as
/// the manifest wrote them — text for a quantity ("2.4 GHz"), a number for an int or real — and evaluated by
/// <see cref="PluginParams"/>. <see cref="Chars"/> is the author's size hint for a typed value: about how many
/// characters its box should hold. circuitRF turns it into a width from the current font and clamps it
/// (<see cref="PluginParam.CharsMin"/>–<see cref="PluginParam.CharsMax"/>), so a hint can never be a pixel size
/// that breaks a theme; without one the box takes the row's width.</summary>
public sealed record PluginParam(
    string Name,
    PluginParamKind Kind,
    string? Label,
    string? Unit,
    IReadOnlyList<string> Options,
    JsonElement? Default,
    JsonElement? Min,
    JsonElement? Max,
    IReadOnlyList<string> Extensions,
    int? Chars = null,
    double? SliderStep = null,
    IReadOnlyList<PluginParam>? Columns = null,
    int? MinRows = null,
    int? MaxRows = null)
{
    /// <summary><c>"optional": true</c> on a <c>file</c> (<c>apiVersion</c> 3): an empty box is sent as null rather than refused, for a
    /// plugin that knows a file of its own, such as the one its instance reads.</summary>
    public bool Optional { get; init; }

    /// <summary><c>"was": {"old": "new"}</c> on a <c>choice</c> (<c>apiVersion</c> 4): options this plugin has renamed. A document or a
    /// command that still says the old one is read as the new one.</summary>
    public IReadOnlyDictionary<string, string> Was { get; init; } = new Dictionary<string, string>();

    /// <summary><c>"tip"</c> (<c>apiVersion</c> 4): one line saying what this is, shown as its label's and control's tooltip.</summary>
    public string? Tip { get; init; }

    /// <summary><c>"tips": {"text": "tip"}</c> on a <c>readout</c> (<c>apiVersion</c> 4): the tooltip of every column heading and first-column
    /// cell that reads that text.</summary>
    public IReadOnlyDictionary<string, string> Tips { get; init; } = new Dictionary<string, string>();

    /// <summary>What <c>"optionsFrom"</c> may name (<c>apiVersion</c> 4): lists circuitRF keeps, added after the choice's own options.</summary>
    public static readonly IReadOnlyDictionary<string, Func<IEnumerable<string>>> OptionLists = new Dictionary<string, Func<IEnumerable<string>>>(StringComparer.Ordinal)
    {
        ["packages"] = () => CircuitRF.Core.Packages.PackageTypes.All.Select(p => p.Name),
    };

    /// <summary>The longest a tip may be: one line.</summary>
    public const int TipMax = 100;

    /// <summary><paramref name="text"/> as this parameter spells it today: a renamed choice under its new name, anything else as it is.</summary>
    public string Today(string text) => Was.TryGetValue(text.Trim(), out var now) ? now : text;

    /// <summary>The kinds a <c>table</c>'s column may be: one value typed or picked in a cell.</summary>
    public static readonly PluginParamKind[] ColumnKinds =
        [PluginParamKind.Quantity, PluginParamKind.Int, PluginParamKind.Real, PluginParamKind.Bool, PluginParamKind.String, PluginParamKind.Choice];

    public const int CharsMin = 2;
    public const int CharsMax = 80;

    /// <summary>The kinds typed into a box, which are the only ones a <c>chars</c> hint applies to — a picker is as
    /// wide as the row, so its choices are never cut short.</summary>
    public bool IsTyped => Kind is PluginParamKind.Quantity or PluginParamKind.Int or PluginParamKind.Real
                                 or PluginParamKind.String or PluginParamKind.File;

    /// <summary><see cref="Chars"/> within the limits, or null when the box should take the row's width.</summary>
    public int? ClampedChars => Chars is { } c ? Math.Clamp(c, CharsMin, CharsMax) : null;

    /// <summary>
    /// <c>"control": "slider"</c> (X4; DOH-1's prototype, settled by DOH-3): a <c>quantity</c> or <c>real</c> with a
    /// <c>min</c> and a <c>max</c>, drawn as a slider whose value is sent WHILE it moves, one request at a time, any value
    /// still waiting dropped when a newer one arrives. <see cref="SliderStep"/> is the step in base SI; 0 when the
    /// manifest gives none.
    /// </summary>
    public bool IsSlider => SliderStep is not null;

    /// <summary><c>"control": "picker"</c> on an <c>int</c> (<c>apiVersion</c> 5): a combo box of the lines a reply's <c>pickers</c> gives it,
    /// its value the line chosen, counted from 1.</summary>
    public bool IsPicker { get; init; }

    /// <summary><c>"anywhere": true</c> on a <c>technology</c> (<c>apiVersion</c> 5): the picker also lists circuitRF's own technologies and
    /// opens any <c>.ctech</c>, and a cell placed with one brings it into the workspace.</summary>
    public bool Anywhere { get; init; }

    /// <summary><c>"none"</c> beside <c>anywhere</c> and <c>optional</c>: what the picker calls choosing nothing.</summary>
    public string? NoneText { get; init; }

    /// <summary><c>"documentType": true</c> on a <c>choice</c> (<c>apiVersion</c> 6): what kind of thing the document describes. Only the user, a
    /// document or a command changes it, never a reply, so what is shown because of it stays while someone works.</summary>
    public bool IsDocumentType { get; init; }

    /// <summary><c>"for": {"kind": ["a"]}</c> (<c>apiVersion</c> 6): the document types this parameter belongs to; null for every one. One that does not belong is
    /// not shown, sent or saved, and a command that sets it is refused.</summary>
    public IReadOnlyList<string>? For { get; init; }

    /// <summary>Whether this parameter is part of a document of <paramref name="type"/>.</summary>
    public bool Belongs(string? type) => For is null || type is not null && For.Contains(type);

    /// <summary>What a control is labelled with: the declared label, else the name.</summary>
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Name : Label!;
}

/// <summary>One way to start the program: an executable relative to the plugin folder, or a Python entry.</summary>
public sealed record PluginRunEntry(string? Exe, string? PythonEntry, string? RequiresPython)
{
    public bool IsPython => PythonEntry is not null;
}

/// <summary>How the program starts on this machine, or why it cannot.</summary>
/// <param name="Platform">The RID that was looked for.</param>
/// <param name="Entry">The entry chosen, or null.</param>
/// <param name="Refusal">"no build for &lt;rid&gt;" when there is none.</param>
public sealed record PluginRunResolution(string Platform, PluginRunEntry? Entry, string? Refusal);

/// <summary>The manifest's deadline overrides, each in seconds; null keeps the default (<c>plugins.md</c> §6.2).</summary>
public sealed record PluginTimeouts(double? Update, double? Action, double? Commit);

/// <summary>A refusal or a note about one field of a manifest. Returned, never posted.</summary>
public sealed record PluginDiagnostic(string Field, string Message, bool IsError = true)
{
    public override string ToString() => $"{Field}: {Message}";
}

/// <summary>
/// A plugin's <c>plugin.json</c>, read (<c>plugins.md</c> §3, §3.1). Everything a list, a dialog, the command line
/// or MCP needs about a plugin without starting it.
/// </summary>
public sealed record PluginManifest
{
    public required int ApiVersion { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string? Summary { get; init; }
    public string? Author { get; init; }
    public string? License { get; init; }
    public string? Homepage { get; init; }
    /// <summary><see cref="Homepage"/> as an address a browser may be sent to: http or https, or null.</summary>
    public System.Uri? WebPage => System.Uri.TryCreate(Homepage, System.UriKind.Absolute, out var u) && u.Scheme is ("https" or "http") ? u : null;
    /// <summary>The plugin's own documentation folder (<see cref="PluginDocs"/>), or null when it has none. Not in the file: found beside it.</summary>
    public string? DocsFolder { get; init; }
    /// <summary>Whether the manifest was read in its folder, so that no <see cref="DocsFolder"/> means there is no documentation.</summary>
    public bool ReadInFolder { get; init; }
    public string? MinCircuitRF { get; init; }
    /// <summary>RID (or <c>python</c>) → entry, as the manifest lists them.</summary>
    public required IReadOnlyDictionary<string, PluginRunEntry> Run { get; init; }
    public required PluginKind Kind { get; init; }
    public string? Menu { get; init; }
    public IReadOnlyList<string> Contexts { get; init; } = [];
    /// <summary>The instance contexts among <c>contexts</c> (brief S2L-1); empty for a manifest that has none.</summary>
    public IReadOnlyList<PluginInstanceContext> InstanceContexts { get; init; } = [];
    public IReadOnlyList<PluginParam> Params { get; init; } = [];
    public PluginTimeouts Timeouts { get; init; } = new(null, null, null);
    /// <summary>The panel's layout tree as written; <see cref="PluginLayoutReader"/> reads it.</summary>
    public string? UiJson { get; init; }
    /// <summary><c>experimental</c>: features this manifest opts into before they are part of the contract. Today only
    /// <see cref="ExperimentalSlider"/>.</summary>
    public IReadOnlyList<string> Experimental { get; init; } = [];
    /// <summary><c>document</c>: the plugin's document type, or null when it has none (X1).</summary>
    public PluginDocumentType? Document { get; init; }

    /// <summary>DOH-1's flag for a <c>"control": "slider"</c> parameter. The slider is part of the contract from
    /// <see cref="PluginApi.Documents"/>; a manifest of version 1 still needs the flag, and a later one may keep it.</summary>
    public const string ExperimentalSlider = "slider";

    /// <summary>The choice that is the document's type, or null (<see cref="PluginParam.IsDocumentType"/>).</summary>
    public PluginParam? TypeParam => Params.FirstOrDefault(p => p.IsDocumentType);

    /// <summary>The type of a document with these texts; its default where they do not say one, null for a plugin with no types.</summary>
    public string? TypeOf(IReadOnlyDictionary<string, string>? texts) => TypeParam is not { } t ? null
        : texts?.GetValueOrDefault(t.Name) is { } said && t.Options.Contains(t.Today(said)) ? t.Today(said) : PluginParams.DefaultText(t) is { Length: > 0 } first ? first : t.Options.FirstOrDefault();

    /// <summary>The parameters of a document of <paramref name="type"/>, in the manifest's order.</summary>
    public IReadOnlyList<PluginParam> ParamsOf(string? type) => TypeParam is null ? Params : [.. Params.Where(p => p.Belongs(type))];

    /// <summary>Why a parameter of another type is not taken, naming both.</summary>
    public string NotOfType(PluginParam p, string? type) =>
        $"{p.Name}: is not part of a design whose {TypeParam?.DisplayLabel} is {type}, only of {string.Join(" or ", p.For ?? [])}.";

    /// <summary>The <c>id</c>'s last dotted part — the cell name a placement falls back to.</summary>
    public string IdTail => Id[(Id.LastIndexOf('.') + 1)..];

    /// <summary>Why this plugin cannot run on this build, or null: a newer contract, or a <c>minCircuitRF</c> above this
    /// release. A missing build for this machine is <see cref="ResolveRun"/>'s.</summary>
    public string? NeedsNewerCircuitRF => ApiVersion > PluginApi.Max ? "needs a newer circuitRF" : PluginVersions.NeedsNewer(MinCircuitRF);

    /// <summary>Whether <c>circuitRF plugin run</c> can drive it (brief-plg-4 §3): a <c>window</c> plugin only when it also
    /// declares <c>params</c>, and then it answers <c>commit</c> without a window when <c>hello</c>'s <c>mode</c> is
    /// <c>headless</c>. Every other kind always can.</summary>
    public bool HasHeadlessForm => Kind != PluginKind.Window || Params.Count > 0;

    /// <summary>
    /// This machine's entry: the RID's own, else <c>python</c>, else the refusal "no build for &lt;rid&gt;". A compiled
    /// build for the platform wins over Python because it is what the author shipped for it.
    /// </summary>
    public PluginRunResolution ResolveRun(string? rid = null)
    {
        rid ??= PluginPlatform.CurrentRid;
        if (Run.TryGetValue(rid, out var native)) return new(rid, native, null);
        if (Run.TryGetValue(PluginManifestReader.PythonKey, out var python)) return new(rid, python, null);
        return new(rid, null, $"no build for {rid}");
    }
}

/// <summary>This machine's RID in the manifest's spelling.</summary>
public static class PluginPlatform
{
    /// <summary>The RIDs a manifest's <c>run</c> may name (<c>plugins.md</c> §3).</summary>
    public static readonly IReadOnlyList<string> Rids =
        ["win-x64", "win-arm64", "win-x86", "osx-x64", "osx-arm64", "linux-x64", "linux-arm64"];

    public static string CurrentRid
    {
        get
        {
            string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
            string arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.Arm64 => "arm64",
                Architecture.X86   => "x86",
                _                  => "x64",
            };
            return $"{os}-{arch}";
        }
    }
}

/// <summary>
/// Reads <c>plugin.json</c>. <b>Never throws and never posts</b> (<c>src/Design/CLAUDE.md</c>): every refusal is a
/// <see cref="PluginDiagnostic"/> naming its field, and the manifest is null when any of them is an error.
/// Unknown optional fields are ignored, so a manifest written for a later minor version still reads.
/// </summary>
public static partial class PluginManifestReader
{
    public const string FileName   = "plugin.json";
    public const string PythonKey  = "python";
    public const double MaxTimeoutSeconds = 86400;

    // Starts and ends with a letter or digit: the id names a folder, so '.', '..' and '.hidden' are not ids.
    [GeneratedRegex("^[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex NamePattern();

    public static (PluginManifest? Manifest, IReadOnlyList<PluginDiagnostic> Diagnostics) ReadFile(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, [new PluginDiagnostic(FileName, $"could not be read ({e.Message}).")]);
        }
        return Read(text, Path.GetDirectoryName(Path.GetFullPath(path)));
    }

    /// <param name="folder">The folder the manifest is in, or null where there is none yet: an archive about to be installed. What it says of
    /// the documentation beside it is then taken on trust, and read again once the folder is there.</param>
    public static (PluginManifest? Manifest, IReadOnlyList<PluginDiagnostic> Diagnostics) Read(string json, string? folder = null)
    {
        var d = new List<PluginDiagnostic>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException e) { return (null, [new PluginDiagnostic(FileName, $"is not valid JSON ({e.Message}).")]); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (null, [new PluginDiagnostic(FileName, "is not a JSON object.")]);

            int api = 0;
            if (!root.TryGetProperty("apiVersion", out var apiEl) || apiEl.ValueKind != JsonValueKind.Number || !apiEl.TryGetInt32(out api) || api < 1)
                d.Add(new("apiVersion", "is required, a whole number from 1."));

            string id = Str(root, "id") ?? "";
            if (id.Length == 0) d.Add(new("id", "is required."));
            else if (!IdPattern().IsMatch(id)) d.Add(new("id", $"'{id}' may hold only lower-case letters, digits, '.' and '-', and starts and ends with a letter or digit."));

            string name = Str(root, "name") ?? "";
            if (name.Trim().Length == 0) d.Add(new("name", "is required."));
            string version = Str(root, "version") ?? "";
            if (version.Trim().Length == 0) d.Add(new("version", "is required."));

            PluginKind kind = PluginKind.Action;
            switch (Str(root, "kind"))
            {
                case "panel":  kind = PluginKind.Panel;  break;
                case "action": kind = PluginKind.Action; break;
                case "window": kind = PluginKind.Window; break;
                case null:     d.Add(new("kind", "is required: panel, action or window.")); break;
                case var other: d.Add(new("kind", $"'{other}' is not one of panel, action or window.")); break;
            }

            var run = ReadRun(root, d);
            var experimental = new List<string>();
            if (root.TryGetProperty("experimental", out var exp) && exp.ValueKind == JsonValueKind.Array)
                foreach (var e in exp.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } es) experimental.Add(es);
            var parameters = ReadParams(root, d, api, experimental.Contains(PluginManifest.ExperimentalSlider) || api >= PluginApi.Documents);
            var document = ReadDocument(root, d, api, kind);

            var contexts = new List<string>();
            IReadOnlyList<PluginInstanceContext> instanceContexts = [];
            if (root.TryGetProperty("contexts", out var ctx) && ctx.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in ctx.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.String && c.GetString() is { Length: > 0 } cs) contexts.Add(cs);
                instanceContexts = PluginInstanceContext.Read(ctx, "contexts", api, d);
            }

            var timeouts = new PluginTimeouts(null, null, null);
            if (root.TryGetProperty("timeouts", out var t) && t.ValueKind == JsonValueKind.Object)
                timeouts = new PluginTimeouts(Seconds(t, "update", d), Seconds(t, "action", d), Seconds(t, "commit", d));

            string? ui = root.TryGetProperty("ui", out var uiEl) && uiEl.ValueKind == JsonValueKind.Object ? uiEl.GetRawText() : null;

            var manifest = new PluginManifest
            {
                ApiVersion   = api,
                Id           = id,
                Name         = name.Trim(),
                Version      = version.Trim(),
                Summary      = Str(root, "summary"),
                Author       = Str(root, "author"),
                License      = Str(root, "license"),
                Homepage     = Str(root, "homepage"),
                MinCircuitRF = Str(root, "minCircuitRF"),
                Run          = run,
                Kind         = kind,
                Menu         = Str(root, "menu"),
                Contexts     = contexts,
                InstanceContexts = instanceContexts,
                Params       = parameters,
                Timeouts     = timeouts,
                UiJson       = ui,
                Experimental = experimental,
                Document     = document,
                DocsFolder   = folder is null ? null : PluginDocs.FolderOf(folder),
                ReadInFolder = folder is not null,
            };

            // A panel's layout is part of the manifest: a tree that names an undeclared parameter is refused here, so
            // the list, the window and the command line all say so the same way (brief-plg-2 §1). Read even when the
            // fields above were refused, against the parameters that did read, so an author running `check` hears about
            // every defect at once rather than one per edit (brief-plg-5).
            if (ui is not null && kind == PluginKind.Panel)
                d.AddRange(PluginLayoutReader.Read(ui, manifest).Diagnostics);
            return d.Any(x => x.IsError) ? (null, d) : (manifest, d);
        }
    }

    private static Dictionary<string, PluginRunEntry> ReadRun(JsonElement root, List<PluginDiagnostic> d)
    {
        var run = new Dictionary<string, PluginRunEntry>(StringComparer.Ordinal);
        if (!root.TryGetProperty("run", out var runEl) || runEl.ValueKind != JsonValueKind.Object)
        {
            d.Add(new("run", "is required: an entry for at least one platform, or python."));
            return run;
        }

        foreach (var p in runEl.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object) { d.Add(new($"run.{p.Name}", "must be an object.")); continue; }
            if (p.Name == PythonKey)
            {
                if (Str(p.Value, "entry") is not { Length: > 0 } entry) { d.Add(new("run.python.entry", "is required.")); continue; }
                if (!Inside(entry)) { d.Add(new("run.python.entry", $"'{entry}' must be a path inside the plugin's folder.")); continue; }
                run[PythonKey] = new PluginRunEntry(null, entry, Str(p.Value, "requiresPython"));
            }
            else if (PluginPlatform.Rids.Contains(p.Name))
            {
                if (Str(p.Value, "exe") is not { Length: > 0 } exe) { d.Add(new($"run.{p.Name}.exe", "is required.")); continue; }
                if (!Inside(exe)) { d.Add(new($"run.{p.Name}.exe", $"'{exe}' must be a path inside the plugin's folder.")); continue; }
                run[p.Name] = new PluginRunEntry(exe, null, null);
            }
            // Any other key is a platform this build does not know: ignored, as every unknown optional field is.
        }

        if (run.Count == 0)
            d.Add(new("run", $"has no entry for any platform circuitRF knows ({string.Join(", ", PluginPlatform.Rids)}) and no python entry."));
        return run;

        static bool Inside(string relative)
            => !Path.IsPathRooted(relative)
               && !relative.Replace('\\', '/').Split('/').Any(part => part == "..");
    }

    private static PluginDocumentType? ReadDocument(JsonElement root, List<PluginDiagnostic> d, int api, PluginKind kind)
    {
        if (!root.TryGetProperty("document", out var doc)) return null;
        if (doc.ValueKind != JsonValueKind.Object) { d.Add(new("document", "must be an object: {\"extension\": \".cname\", \"name\": \"…\"}.")); return null; }
        if (api < PluginApi.Documents) { d.Add(new("document", $"a document type needs apiVersion {PluginApi.Documents}.")); return null; }
        if (kind != PluginKind.Panel) { d.Add(new("document", "only a panel plugin has a document: circuitRF draws its window.")); return null; }
        string ext = Str(doc, "extension") ?? "";
        if (!ExtensionPattern().IsMatch(ext)) { d.Add(new("document.extension", $"'{ext}' is not an extension: a dot, a letter, then letters or digits (.cname).")); return null; }
        if (Reserved.Contains(ext.ToLowerInvariant())) { d.Add(new("document.extension", $"{ext} is one of circuitRF's own document types.")); return null; }
        string name = Str(doc, "name") is { Length: > 0 } n ? n.Trim() : ext[1..];
        return new PluginDocumentType(ext.ToLowerInvariant(), name);
    }

    [GeneratedRegex("^\\.[A-Za-z][A-Za-z0-9]{1,15}$")]
    private static partial Regex ExtensionPattern();

    /// <summary>Extensions circuitRF opens itself: a plugin may not claim one.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        ".cws", ".csch", ".clay", ".csym", ".cdd", ".cddt", ".ctech", ".cem", ".charm", ".wbond", ".crail", ".csmith", ".c3d",
        ".cmc", ".cchain", ".cmat", ".crlib", ".ccell", ".cnl", ".json", ".md", ".npy", ".ccolor",
    };

    private static List<PluginParam> ReadParams(JsonElement root, List<PluginDiagnostic> d, int api, bool sliders)
    {
        var list = new List<PluginParam>();
        if (!root.TryGetProperty("params", out var ps)) return list;
        if (ps.ValueKind != JsonValueKind.Array) { d.Add(new("params", "must be a list.")); return list; }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (var p in ps.EnumerateArray())
        {
            string where = $"params[{index++}]";
            if (p.ValueKind != JsonValueKind.Object) { d.Add(new(where, "must be an object.")); continue; }
            string pname = Str(p, "name") ?? "";
            if (pname.Length == 0) { d.Add(new($"{where}.name", "is required.")); continue; }
            if (!seen.Add(pname)) { d.Add(new($"params.{pname}.name", $"'{pname}' is declared twice.")); continue; }
            if (ReadOne(p, $"params.{pname}", d, api, sliders, column: false) is not { } param) continue;
            bool type = p.TryGetProperty("documentType", out var dt) && dt.ValueKind == JsonValueKind.True;
            if (type && api < PluginApi.Types) d.Add(new($"params.{pname}.documentType", $"needs apiVersion {PluginApi.Types}."));
            else if (type && param.Kind != PluginParamKind.Choice) d.Add(new($"params.{pname}.documentType", "applies to a choice."));
            else if (type && list.Any(x => x.IsDocumentType)) d.Add(new($"params.{pname}.documentType", "is on two parameters; a document has one type."));
            list.Add(param with { IsDocumentType = type });
        }
        // read once every parameter is known: the type may be declared after what depends on it
        index = 0;
        var kind = list.FirstOrDefault(x => x.IsDocumentType);
        foreach (var p in ps.EnumerateArray())
            if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("for", out var only) && list.FindIndex(x => x.Name == Str(p, "name")) is >= 0 and var at)
            {
                if (list[at].IsDocumentType) d.Add(new($"params.{list[at].Name}.for", "the document's type belongs to every type."));
                else list[at] = list[at] with { For = ReadFor(only, $"params.{list[at].Name}.for", kind, api, d) };
            }
        return list;
    }

    /// <summary>One parameter, or one column of a <c>table</c> (<paramref name="column"/>), which may be only one of
    /// <see cref="PluginParam.ColumnKinds"/> and carries no slider.</summary>
    private static PluginParam? ReadOne(JsonElement p, string where, List<PluginDiagnostic> d, int api, bool sliders, bool column)
    {
        string pname = Str(p, "name") ?? "";
        if (!NamePattern().IsMatch(pname)) d.Add(new($"{where}.name", $"'{pname}' is not an identifier."));

        string? kindText = Str(p, "kind");
        if (!TryKind(kindText, out var kind)) { d.Add(new($"{where}.kind", kindText is null ? "is required." : $"'{kindText}' is not a parameter kind.")); return null; }
        if (column && !PluginParam.ColumnKinds.Contains(kind))
        { d.Add(new($"{where}.kind", $"a table's column is one of {string.Join(", ", PluginParam.ColumnKinds.Select(k => k.ToString().ToLowerInvariant()))}.")); return null; }
        if (kind is PluginParamKind.Table or PluginParamKind.Document or PluginParamKind.Device && api < PluginApi.Documents)
        { d.Add(new($"{where}.kind", $"a {kindText} parameter needs apiVersion {PluginApi.Documents}.")); return null; }

        var options = new List<string>();
        if (p.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
            foreach (var o in opts.EnumerateArray())
                if (o.ValueKind == JsonValueKind.String) options.Add(o.GetString()!);

        if (p.TryGetProperty("optionsFrom", out var from))
        {
            if (kind != PluginParamKind.Choice) d.Add(new($"{where}.optionsFrom", "applies to a choice."));
            else if (api < PluginApi.Toolbar) d.Add(new($"{where}.optionsFrom", $"needs apiVersion {PluginApi.Toolbar}."));
            else if (from.ValueKind != JsonValueKind.String || !PluginParam.OptionLists.TryGetValue(from.GetString()!, out var list))
                d.Add(new($"{where}.optionsFrom", $"is one of {string.Join(", ", PluginParam.OptionLists.Keys)}."));
            else options.AddRange(list().Where(o => !options.Contains(o)));
        }

        string? Tip(JsonElement t, string at)
        {
            if (api < PluginApi.Toolbar) { d.Add(new(at, $"needs apiVersion {PluginApi.Toolbar}.")); return null; }
            if (t.ValueKind == JsonValueKind.String && t.GetString()!.Trim() is { Length: > 0 and <= PluginParam.TipMax } line && !line.Contains('\n')) return line;
            d.Add(new(at, $"is one line of at most {PluginParam.TipMax} characters."));
            return null;
        }
        string? tip = p.TryGetProperty("tip", out var tipEl) ? Tip(tipEl, $"{where}.tip") : null;
        var tips = new Dictionary<string, string>(StringComparer.Ordinal);
        if (p.TryGetProperty("tips", out var tipsEl))
        {
            if (kind != PluginParamKind.Readout || tipsEl.ValueKind != JsonValueKind.Object) d.Add(new($"{where}.tips", "is an object on a readout: each text of its table and that text's tooltip."));
            else foreach (var t in tipsEl.EnumerateObject()) if (Tip(t.Value, $"{where}.tips") is { } line) tips[t.Name] = line;
        }

        var extensions = new List<string>();
        if (p.TryGetProperty("extensions", out var exts) && exts.ValueKind == JsonValueKind.Array)
            foreach (var e in exts.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String) extensions.Add(e.GetString()!);

        JsonElement? def = p.TryGetProperty("default", out var de) ? de.Clone() : null;
        JsonElement? min = p.TryGetProperty("min", out var mi) ? mi.Clone() : null;
        JsonElement? max = p.TryGetProperty("max", out var ma) ? ma.Clone() : null;
        string? unit = Str(p, "unit");

        if (kind == PluginParamKind.Choice)
        {
            if (options.Count == 0) d.Add(new($"{where}.options", "a choice needs at least one option."));
            if (def is { ValueKind: JsonValueKind.String } dv && !options.Contains(dv.GetString()!))
                d.Add(new($"{where}.default", $"'{dv.GetString()}' is not one of its options ({string.Join(", ", options)})."));
        }

        if (kind == PluginParamKind.Quantity)
        {
            if (unit is null) d.Add(new($"{where}.unit", "a quantity needs a unit."));
            else if (PluginParams.UnitRefusal(unit) is { } why) d.Add(new($"{where}.unit", why));
            else
            {
                foreach (var (field, value) in new[] { ("default", def), ("min", min), ("max", max) })
                    if (value is { } v && PluginParams.EvaluateQuantity(v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText(), unit, null).Error is { } bad)
                        d.Add(new($"{where}.{field}", bad));
            }
        }

        if (kind is PluginParamKind.Int or PluginParamKind.Real)
            foreach (var (field, value) in new[] { ("default", def), ("min", min), ("max", max) })
                if (value is { } v && (v.ValueKind != JsonValueKind.Number || (kind == PluginParamKind.Int && !v.TryGetInt64(out _))))
                    d.Add(new($"{where}.{field}", kind == PluginParamKind.Int ? "must be a whole number." : "must be a number."));

        int? chars = null;
        if (p.TryGetProperty("chars", out var ch))
        {
            if (ch.ValueKind == JsonValueKind.Number && ch.TryGetInt32(out int n) && n >= 1) chars = n;
            else d.Add(new($"{where}.chars", "must be a whole number of characters, from 1."));
        }

        double? sliderStep = null;
        bool picker = false;
        if (Str(p, "control") is { } control)
        {
            if (control == "picker" && api >= PluginApi.Picker)
            {
                if (kind != PluginParamKind.Int || column) d.Add(new($"{where}.control", "a picker sets an int parameter."));
                else picker = true;
            }
            else if (control != "slider") d.Add(new($"{where}.control", $"'{control}' is not a control circuitRF draws; there are slider and, from apiVersion 5, picker."));
            else if (column) d.Add(new($"{where}.control", "a table's cell is typed or picked, never a slider."));
            else if (!sliders) d.Add(new($"{where}.control", $"a slider needs apiVersion {PluginApi.Documents}, or \"{PluginManifest.ExperimentalSlider}\" under experimental."));
            else if (kind is not (PluginParamKind.Quantity or PluginParamKind.Real)) d.Add(new($"{where}.control", "a slider sets a quantity or a real."));
            else if (min is null || max is null) d.Add(new($"{where}.control", "a slider needs a min and a max."));
            else
            {
                sliderStep = 0;
                if (p.TryGetProperty("step", out var st))
                {
                    if (st.ValueKind == JsonValueKind.Number && st.GetDouble() > 0) sliderStep = st.GetDouble();
                    else d.Add(new($"{where}.step", "must be a positive number, in base SI."));
                }
            }
        }

        List<PluginParam>? columns = null;
        int? minRows = null, maxRows = null;
        if (kind == PluginParamKind.Table)
        {
            columns = [];
            if (!p.TryGetProperty("columns", out var cols) || cols.ValueKind != JsonValueKind.Array || cols.GetArrayLength() == 0)
                d.Add(new($"{where}.columns", "a table needs at least one column."));
            else
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                int ci = 0;
                foreach (var c in cols.EnumerateArray())
                {
                    string cw = $"{where}.columns[{ci++}]";
                    if (c.ValueKind != JsonValueKind.Object) { d.Add(new(cw, "must be an object.")); continue; }
                    string cn = Str(c, "name") ?? "";
                    if (cn.Length == 0) { d.Add(new($"{cw}.name", "is required.")); continue; }
                    if (!names.Add(cn)) { d.Add(new($"{cw}.name", $"'{cn}' is declared twice.")); continue; }
                    if (ReadOne(c, $"{where}.{cn}", d, api, sliders: false, column: true) is { } col) columns.Add(col);
                }
            }
            minRows = WholeAtLeast(p, "minRows", 0, where, d);
            maxRows = WholeAtLeast(p, "maxRows", 1, where, d);
            if (minRows > maxRows) d.Add(new($"{where}.minRows", "is above maxRows."));
            if (def is { } td && PluginParams.TableRowsOf(td) is null)
                d.Add(new($"{where}.default", "a table's default is a list of rows, each a list of cell values in column order."));
        }
        if (kind == PluginParamKind.Document && def is { ValueKind: not JsonValueKind.String })
            d.Add(new($"{where}.default", "a document's default is a relative path, or empty."));

        bool optional = p.TryGetProperty("optional", out var op) && op.ValueKind == JsonValueKind.True;
        bool anywhere = p.TryGetProperty("anywhere", out var aw) && aw.ValueKind == JsonValueKind.True;
        if (anywhere && kind != PluginParamKind.Technology) d.Add(new($"{where}.anywhere", "applies to a technology."));
        else if (anywhere && api < PluginApi.Picker) d.Add(new($"{where}.anywhere", $"needs apiVersion {PluginApi.Picker}."));
        if (optional && kind != PluginParamKind.File && !anywhere) d.Add(new($"{where}.optional", "applies to a file."));
        else if (optional && api < PluginApi.Instance) d.Add(new($"{where}.optional", $"needs apiVersion {PluginApi.Instance}."));

        var was = new Dictionary<string, string>(StringComparer.Ordinal);
        if (p.TryGetProperty("was", out var wasEl))
        {
            if (kind != PluginParamKind.Choice || wasEl.ValueKind != JsonValueKind.Object) d.Add(new($"{where}.was", "is an object on a choice: each former option and the option it is now."));
            else if (api < PluginApi.Toolbar) d.Add(new($"{where}.was", $"needs apiVersion {PluginApi.Toolbar}."));
            else
                foreach (var w in wasEl.EnumerateObject())
                    if (options.Contains(w.Name)) d.Add(new($"{where}.was", $"'{w.Name}' is still one of its options."));
                    else if (w.Value.ValueKind == JsonValueKind.String && options.Contains(w.Value.GetString()!)) was[w.Name] = w.Value.GetString()!;
                    else d.Add(new($"{where}.was", $"'{w.Name}' does not become one of its options ({string.Join(", ", options)})."));
        }

        return new PluginParam(pname, kind, Str(p, "label"), unit, options, def, min, max, extensions, chars, sliderStep, columns, minRows, maxRows) { Optional = optional, Was = was, Tip = tip, Tips = tips, IsPicker = picker, Anywhere = anywhere, NoneText = Str(p, "none") };
    }

    /// <summary>A <c>for</c>: the document's type and the values of it something belongs to; null, with its refusal said, for one that is not that.</summary>
    internal static IReadOnlyList<string>? ReadFor(JsonElement only, string where, PluginParam? type, int api, List<PluginDiagnostic> d)
    {
        if (api < PluginApi.Types) { d.Add(new(where, $"needs apiVersion {PluginApi.Types}.")); return null; }
        if (type is null) { d.Add(new(where, "needs a choice marked \"documentType\": true.")); return null; }
        if (only.ValueKind != JsonValueKind.Object || only.EnumerateObject().ToList() is not [var one] || one.Name != type.Name || one.Value.ValueKind != JsonValueKind.Array)
        { d.Add(new(where, $"is {{\"{type.Name}\": [its values]}}, the document's type and no other parameter.")); return null; }
        var values = one.Value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText()).ToList();
        if (values.Count > 0 && values.All(type.Options.Contains)) return values;
        d.Add(new(where, $"lists values of {type.Name}: {string.Join(", ", type.Options)}."));
        return null;
    }

    private static int? WholeAtLeast(JsonElement p, string key, int least, string where, List<PluginDiagnostic> d)
    {
        if (!p.TryGetProperty(key, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= least) return n;
        d.Add(new($"{where}.{key}", $"must be a whole number from {least}."));
        return null;
    }

    private static bool TryKind(string? text, out PluginParamKind kind)
    {
        kind = default;
        if (text is null) return false;
        foreach (PluginParamKind k in Enum.GetValues<PluginParamKind>())
            if (string.Equals(k.ToString(), text, StringComparison.OrdinalIgnoreCase) && text == text.ToLowerInvariant())
            { kind = k; return true; }
        return false;
    }

    private static double? Seconds(JsonElement t, string key, List<PluginDiagnostic> d)
    {
        if (!t.TryGetProperty(key, out var v)) return null;
        // At most a day: a deadline is a TimeSpan and a timer, and a value past either's range would throw at the first
        // request rather than be refused here.
        if (v.ValueKind == JsonValueKind.Number && v.GetDouble() is > 0 and <= MaxTimeoutSeconds) return v.GetDouble();
        d.Add(new($"timeouts.{key}", $"must be a positive number of seconds, at most {MaxTimeoutSeconds:0} (a day)."));
        return null;
    }

    private static string? Str(JsonElement o, string key)
        => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

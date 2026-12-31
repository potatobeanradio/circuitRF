using System.Text.Json;
using System.Text.Json.Nodes;

namespace CircuitRF.Design.Plugins;

// brief-plg-2 §1 — the panel's layout tree (plugins.md §4.1–4.2), read from a manifest's `ui`. Below the firewall
// because brief 5 lists a plugin's views from it, and so the CLI can refuse a panel the window would refuse.

/// <summary>One node of a panel's layout tree. <see cref="Path"/> is the node's place in the tree ("0.1.2"), which
/// is what the window remembers a split's positions and a tab's selection under.</summary>
public abstract record PluginLayoutNode(string Path)
{
    /// <summary><c>"for"</c> (<c>apiVersion</c> 6): the document types this element is shown for; null for every one.</summary>
    public IReadOnlyList<string>? For { get; init; }

    /// <summary>Whether a document of <paramref name="type"/> shows this: its own <c>for</c>, its parameter's, and for what holds others, any of theirs.</summary>
    public bool Belongs(string? type)
    {
        if (For is not null && (type is null || !For.Contains(type))) return false;
        if (this is PluginParamLeaf p) return p.Param.Belongs(type);
        if (this is PluginReadoutLeaf r) return r.Param.Belongs(type);
        return PluginPanelLayout.ChildrenOf(this) is not { Count: > 0 } kids || kids.Any(c => c.Belongs(type));
    }

    /// <summary>Whether <see cref="Belongs"/> can ever say no.</summary>
    public bool Depends => For is not null || this is PluginParamLeaf { Param.For: not null } or PluginReadoutLeaf { Param.For: not null }
        || PluginPanelLayout.ChildrenOf(this) is { Count: > 0 } kids && kids.All(c => c.Depends);
}

/// <summary>Children side by side (<c>row</c>) or stacked (<c>column</c>).</summary>
public sealed record PluginStackNode(string Path, bool Horizontal, IReadOnlyList<PluginLayoutNode> Children) : PluginLayoutNode(Path)
{
    /// <summary><c>"labels": "above"</c> on a row (brief S2L-4, <c>apiVersion</c> 3): a toolbar, each parameter's label above its
    /// control and each control as wide as its widest value, so nothing beside it moves when one changes.</summary>
    public bool LabelsAbove { get; init; }
}

/// <summary>A titled box, like the analysis editor's groups.</summary>
public sealed record PluginGroupNode(string Path, string Title, IReadOnlyList<PluginLayoutNode> Children) : PluginLayoutNode(Path);

/// <summary>One tab: its title and what it holds.</summary>
public sealed record PluginTab(string Title, PluginLayoutNode Content)
{
    /// <summary>The tab's glyph on a toolbar (<see cref="PluginTabsNode.InToolbar"/>): one of <see cref="PluginPanelLayout.Glyphs"/> or
    /// <see cref="PluginButtonLeaf.Icons"/>, the title then its tooltip. Null draws the title.</summary>
    public string? Icon { get; init; }
}

/// <summary>Tabs. <see cref="FromFirstReply"/> marks the default panel's tabs, which are one per view the plugin's
/// first reply carries rather than any the manifest declared (<c>plugins.md</c> §4).</summary>
public sealed record PluginTabsNode(string Path, IReadOnlyList<PluginTab> Tabs, bool FromFirstReply = false) : PluginLayoutNode(Path)
{
    /// <summary><c>"as": "toolbar"</c> (<c>apiVersion</c> 4): the tabs are buttons in the window's toolbar, and only what the selected one
    /// holds is drawn here.</summary>
    public bool InToolbar { get; init; }
}

/// <summary>One step of a step list (X3): its id — what a reply's <c>steps</c> names — its title, and its panel.</summary>
/// <param name="Shows">The toolbar tab brought forward when the user picks the step, by its title; null for none.</param>
public sealed record PluginStep(string Id, string Title, PluginLayoutNode Content, string? Shows = null);

/// <summary><c>{"steps": [{"id", "title", …leaf or container}]}</c> (X3): the steps down the left, each with the state the
/// plugin last gave it; selecting one shows its panel on the right.</summary>
public sealed record PluginStepsNode(string Path, IReadOnlyList<PluginStep> Steps) : PluginLayoutNode(Path);

/// <summary>A resizable split; <see cref="Sizes"/> are proportions, one per child.</summary>
public sealed record PluginSplitNode(string Path, bool Horizontal, IReadOnlyList<double> Sizes, IReadOnlyList<PluginLayoutNode> Children) : PluginLayoutNode(Path);

/// <summary>A parameter's label and control. <see cref="Label"/> and <see cref="Chars"/> override the declaration's
/// for this placement only.</summary>
public sealed record PluginParamLeaf(string Path, PluginParam Param, string? Label, int? Chars) : PluginLayoutNode(Path)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Param.DisplayLabel : Label!;
    /// <summary>The size hint in force here — this leaf's, else the declaration's — within the limits.</summary>
    public int? ClampedChars => (Chars ?? Param.Chars) is { } c ? Math.Clamp(c, PluginParam.CharsMin, PluginParam.CharsMax) : null;
}

/// <summary>How a readout is drawn.</summary>
public enum PluginReadoutStyle { Value, Table, Text }

/// <summary>A value the plugin fills in each reply.</summary>
public sealed record PluginReadoutLeaf(string Path, PluginParam Param, PluginReadoutStyle As, string? Label) : PluginLayoutNode(Path)
{
    public string DisplayLabel => Label == "" ? "" : string.IsNullOrWhiteSpace(Label) ? Param.DisplayLabel : Label!;
}

/// <summary>A button. <see cref="IsCommit"/> is the reserved placement action.</summary>
public sealed record PluginButtonLeaf(string Path, string Label, string Action) : PluginLayoutNode(Path)
{
    /// <summary>What a button's <c>icon</c> may be (<c>apiVersion</c> 3): what it does, never a glyph's name, so the glyph is circuitRF's.</summary>
    public static readonly string[] Icons = ["run", "place", "external", "update", "help", "copy", "save", "export", "import", "reset", "settings", "plot"];

    /// <summary>One of <see cref="Icons"/>: the button is that toolbar glyph with <see cref="Label"/> as its tooltip. Null is a text button.</summary>
    public string? Icon { get; init; }

    /// <summary>The window (<see cref="PluginPanelLayout.Windows"/>) the button opens instead of asking the plugin anything, or null
    /// (<c>apiVersion</c> 4).</summary>
    public string? Window { get; init; }

    /// <summary><c>"tip"</c>: one line saying what pressing it does, a text button's tooltip.</summary>
    public string? Tip { get; init; }

    /// <summary><c>"page"</c>: the page of the plugin's own documentation the button opens, with a heading after <c>#</c>
    /// (<see cref="PluginDocs"/>). It asks the plugin nothing.</summary>
    public string? Page { get; init; }

    /// <summary>Whether the button is one circuitRF answers itself, by opening help.</summary>
    public bool OpensHelp(PluginManifest plugin) => (Page is not null || Icon == "help") && (plugin.DocsFolder is not null || plugin.WebPage is not null);

    public const string CommitAction = "commit";
    public bool IsCommit => Action == CommitAction;
}

/// <summary>The plugin's messages for the current parameters, and circuitRF's own line about the process.</summary>
public sealed record PluginMessagesLeaf(string Path) : PluginLayoutNode(Path);

/// <summary>A view the plugin fills (brief 3 draws them).</summary>
public sealed record PluginViewLeaf(string Path, string Name, string Kind) : PluginLayoutNode(Path)
{
    /// <summary>The view kinds this build knows (<c>plugins.md</c> §4.2).</summary>
    public static readonly IReadOnlyList<string> Kinds = ["plot", "smith", "layout", "schematic", "image", "table"];
    public bool IsKnownKind => Kinds.Contains(Kind);
}

/// <summary>Fixed text, one or two lines.</summary>
public sealed record PluginNoteLeaf(string Path, string Text) : PluginLayoutNode(Path);

/// <summary>A node this build does not know — written for a newer contract. Drawn as an empty frame saying so, never a
/// refusal of the whole panel.</summary>
public sealed record PluginUnknownNode(string Path, string What) : PluginLayoutNode(Path)
{
    public const string Reason = "needs a newer circuitRF";
}

/// <summary>A second window of the panel's (<c>ui.windows</c>, <c>apiVersion</c> 4), opened by a button: its own title, size and tree over
/// the same parameters, readouts and views.</summary>
public sealed record PluginSubWindow(string Id, string Title, (double Width, double Height)? Size, PluginLayoutNode Root);

/// <summary>A panel: its title, its opening size, and its tree.</summary>
/// <param name="Size">The manifest's <c>ui.size</c>, or null for the default.</param>
/// <param name="IsDefault">True when the manifest had no <c>ui</c> and this is the default panel.</param>
public sealed record PluginPanelLayout(string Title, (double Width, double Height)? Size, PluginLayoutNode Root, bool IsDefault)
{
    /// <summary><c>ui.toolbar</c> (<c>apiVersion</c> 3): the plugin's buttons in the window's toolbar, beside circuitRF's own Stop.</summary>
    public IReadOnlyList<PluginButtonLeaf> Toolbar { get; init; } = [];

    /// <summary>The parameters <c>ui.toolbar</c> places (<c>apiVersion</c> 4), in its second row beside the tabs drawn there.</summary>
    public IReadOnlyList<PluginParamLeaf> ToolbarParams { get; init; } = [];

    /// <summary><c>ui.glyphs</c> (<c>apiVersion</c> 4): the plugin's own glyphs by name, each SVG path data filled in the theme's colour on
    /// a 24 by 24 box.</summary>
    public IReadOnlyDictionary<string, string> Glyphs { get; init; } = new Dictionary<string, string>();

    /// <summary>The panel's further windows.</summary>
    public IReadOnlyList<PluginSubWindow> Windows { get; init; } = [];

    public const double DefaultWidth = 960;
    public const double DefaultHeight = 640;

    /// <summary>Every node, depth first.</summary>
    public IEnumerable<PluginLayoutNode> Nodes => Windows.Select(w => w.Root).Prepend(Root).SelectMany(Walk);

    /// <summary>The views the manifest places, by name — what brief 5 lists.</summary>
    public IReadOnlyList<PluginViewLeaf> Views => Nodes.OfType<PluginViewLeaf>().ToList();

    /// <summary><paramref name="n"/> and everything under it, depth first.</summary>
    public static IEnumerable<PluginLayoutNode> Walk(PluginLayoutNode n)
    {
        yield return n;
        foreach (var c in ChildrenOf(n))
            foreach (var d in Walk(c)) yield return d;
    }

    /// <summary>What a container holds; empty for a leaf.</summary>
    internal static IReadOnlyList<PluginLayoutNode> ChildrenOf(PluginLayoutNode n) => n switch
    {
        PluginStackNode s => s.Children,
        PluginGroupNode g => g.Children,
        PluginSplitNode p => p.Children,
        PluginTabsNode t  => [.. t.Tabs.Select(x => x.Content)],
        PluginStepsNode st => [.. st.Steps.Select(x => x.Content)],
        _ => [],
    };
}

/// <summary>
/// Reads <c>ui</c> into a <see cref="PluginPanelLayout"/> (<c>plugins.md</c> §4). <b>Never throws</b>: every refusal is
/// a <see cref="PluginDiagnostic"/> naming its place in the tree, and the layout is null when any is an error. A node
/// of a kind this build does not know is not an error — it is drawn as an empty frame that says it needs a newer
/// circuitRF, with a note.
/// </summary>
public static class PluginLayoutReader
{
    private static readonly string[] Containers = ["row", "column", "group", "tabs", "steps", "split"];
    private static readonly string[] Leaves = ["param", "readout", "button", "messages", "view", "note"];

    /// <summary>The manifest's panel: its <c>ui</c> read, or the default panel when it has none.</summary>
    public static (PluginPanelLayout? Layout, IReadOnlyList<PluginDiagnostic> Diagnostics) Read(PluginManifest manifest)
        => manifest.UiJson is null ? (Default(manifest), []) : Read(manifest.UiJson, manifest);

    /// <summary>
    /// The default panel for a manifest with no <c>ui</c>: the parameters in one column (a readout drawn as its value),
    /// the messages, a Place in workspace button, and beside them one tab per view the first reply carries.
    /// </summary>
    public static PluginPanelLayout Default(PluginManifest manifest)
    {
        var column = new List<PluginLayoutNode>();
        int i = 0;
        foreach (var p in manifest.Params)
        {
            string path = $"0.0.{i++}";
            column.Add(p.Kind == PluginParamKind.Readout
                ? new PluginReadoutLeaf(path, p, PluginReadoutStyle.Value, null)
                : new PluginParamLeaf(path, p, null, null));
        }
        column.Add(new PluginMessagesLeaf($"0.0.{i++}"));
        column.Add(new PluginButtonLeaf($"0.0.{i}", "Place in workspace", PluginButtonLeaf.CommitAction));
        var root = new PluginSplitNode("0", true, [1, 2],
        [
            new PluginStackNode("0.0", false, column),
            new PluginTabsNode("0.1", [], FromFirstReply: true),
        ]);
        return new PluginPanelLayout(manifest.Name, null, root, IsDefault: true);
    }

    /// <summary>The default panel's tabs, once the first reply names its views: one per view, in the reply's order,
    /// each kind taken from the view's own <c>kind</c> or else from its shape.</summary>
    public static IReadOnlyList<PluginTab> TabsFor(IEnumerable<KeyValuePair<string, JsonNode>> views, string tabsPath)
    {
        var tabs = new List<PluginTab>();
        int i = 0;
        foreach (var (name, body) in views)
        {
            if (body is null) continue;
            tabs.Add(new PluginTab(name, new PluginViewLeaf($"{tabsPath}.{i++}", name, KindOf(body))));
        }
        return tabs;
    }

    /// <summary>A reply's view kind when no manifest declared it: its <c>kind</c>, else what its fields say it is.</summary>
    public static string KindOf(JsonNode body)
    {
        if (body is not JsonObject o) return "image";
        if (o["kind"] is JsonValue k && k.TryGetValue<string>(out var kind)) return kind;
        if (o.ContainsKey("shapes")) return "layout";
        if (o.ContainsKey("cnl") || o.ContainsKey("csch")) return "schematic";
        if (o.ContainsKey("columns")) return "table";
        if (o.ContainsKey("plot") || o.ContainsKey("data")) return "plot";
        return "image";
    }

    public static (PluginPanelLayout? Layout, IReadOnlyList<PluginDiagnostic> Diagnostics) Read(string uiJson, PluginManifest manifest)
    {
        var d = new List<PluginDiagnostic>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(uiJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException e) { return (null, [new PluginDiagnostic("ui", $"is not valid JSON ({e.Message}).")]); }

        using (doc)
        {
            var ui = doc.RootElement;
            if (ui.ValueKind != JsonValueKind.Object) return (null, [new PluginDiagnostic("ui", "must be an object.")]);

            string title = ui.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } ts
                ? ts : manifest.Name;

            var size = Size(ui, "ui.size");

            if (!ui.TryGetProperty("layout", out var layoutEl))
                return (null, [.. d, new PluginDiagnostic("ui.layout", "is required when ui is given; leave ui out for the default panel.")]);

            var glyphs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (ui.TryGetProperty("glyphs", out var gl) && New(gl, "ui.glyphs", JsonValueKind.Object, "an object: a name and its SVG path data."))
                foreach (var g in gl.EnumerateObject())
                {
                    using var path = g.Value.ValueKind == JsonValueKind.String ? SkiaSharp.SKPath.ParseSvgPathData(g.Value.GetString()!) : null;
                    if (path is null || path.IsEmpty) d.Add(new($"ui.glyphs.{g.Name}", "is not SVG path data."));
                    else if (PluginButtonLeaf.Icons.Contains(g.Name)) d.Add(new($"ui.glyphs.{g.Name}", "is one of circuitRF's own icon names."));
                    else glyphs[g.Name] = g.Value.GetString()!;
                }
            var windowIds = new HashSet<string>(StringComparer.Ordinal);
            if (ui.TryGetProperty("windows", out var wins) && New(wins, "ui.windows", JsonValueKind.Array, "a list of windows."))
                foreach (var w in wins.EnumerateArray())
                    if (w.ValueKind != JsonValueKind.Object || Str(w, "id") is not { Length: > 0 } wid) d.Add(new("ui.windows", "each window needs an id."));
                    else if (!windowIds.Add(wid)) d.Add(new("ui.windows", $"'{wid}' is used twice."));

            var reader = new Reader(manifest, d, glyphs, windowIds);
            var root = reader.Node(layoutEl, "0", "ui.layout");

            var windows = new List<PluginSubWindow>();
            if (windowIds.Count > 0)
                foreach (var w in wins.EnumerateArray().Where(w => w.ValueKind == JsonValueKind.Object && Str(w, "id") is { Length: > 0 }))
                {
                    string wid = Str(w, "id")!, at = $"ui.windows.{wid}";
                    if (!w.TryGetProperty("layout", out var tree)) { d.Add(new($"{at}.layout", "is required.")); continue; }
                    if (reader.Node(tree, $"w.{wid}", $"{at}.layout") is { } node)
                        windows.Add(new PluginSubWindow(wid, Str(w, "title") is { Length: > 0 } wt ? wt : title, Size(w, $"{at}.size"), node));
                }

            var toolbar = new List<PluginButtonLeaf>();
            var barParams = new List<PluginParamLeaf>();
            if (ui.TryGetProperty("toolbar", out var tools))
            {
                if (manifest.ApiVersion < PluginApi.Instance) d.Add(new("ui.toolbar", $"needs apiVersion {PluginApi.Instance}."));
                else if (tools.ValueKind != JsonValueKind.Array) d.Add(new("ui.toolbar", "is a list of buttons and parameters."));
                else
                    foreach (var tool in tools.EnumerateArray())
                    {
                        string at = $"ui.toolbar[{toolbar.Count + barParams.Count}]";
                        if (tool.ValueKind == JsonValueKind.Object && tool.TryGetProperty("button", out _))
                        {
                            if (reader.Node(tool, $"t.{toolbar.Count}", at) is not PluginButtonLeaf leaf) break;
                            toolbar.Add(leaf);
                        }
                        else if (tool.ValueKind == JsonValueKind.Object && tool.TryGetProperty("param", out _) && manifest.ApiVersion >= PluginApi.Toolbar)
                        {
                            if (reader.Node(tool, $"b.{barParams.Count}", at) is not PluginParamLeaf leaf) break;
                            if (leaf.Param.Kind == PluginParamKind.Table) { d.Add(new(at, "a table does not fit a toolbar.")); break; }
                            barParams.Add(leaf);
                        }
                        else { d.Add(new(at, manifest.ApiVersion >= PluginApi.Toolbar ? "is not a button or a param." : "is not a button.")); break; }
                    }
            }

            var views = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var v in reader.ViewsSeen)
                if (!views.TryAdd(v.Name, v.Where))
                    d.Add(new(v.Where, $"view '{v.Name}' is placed twice (also at {views[v.Name]}); each view has one name."));

            if (root is not null && PluginPanelLayout.Walk(root).OfType<PluginTabsNode>().Count(x => x.InToolbar) > 1)
                d.Add(new("ui.layout", "holds two tabs drawn as a toolbar; a window has one."));

            if (d.Any(x => x.IsError) || root is null) return (null, d);
            return (new PluginPanelLayout(title, size, root, IsDefault: false) { Toolbar = toolbar, ToolbarParams = barParams, Glyphs = glyphs, Windows = windows }, d);
        }

        bool New(JsonElement e, string where, JsonValueKind kind, string what)
        {
            if (manifest.ApiVersion < PluginApi.Toolbar) d.Add(new(where, $"needs apiVersion {PluginApi.Toolbar}."));
            else if (e.ValueKind != kind) d.Add(new(where, $"is {what}"));
            else return true;
            return false;
        }

        (double, double)? Size(JsonElement of, string where)
        {
            if (!of.TryGetProperty("size", out var s)) return null;
            if (s.ValueKind == JsonValueKind.Array && s.GetArrayLength() == 2
                && s[0].ValueKind == JsonValueKind.Number && s[1].ValueKind == JsonValueKind.Number
                && s[0].GetDouble() > 0 && s[1].GetDouble() > 0)
                return (s[0].GetDouble(), s[1].GetDouble());
            d.Add(new(where, "must be [width, height], two positive numbers."));
            return null;
        }
    }

    private static string? Str(JsonElement o, string key)
        => o.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;

    private sealed class Reader(PluginManifest manifest, List<PluginDiagnostic> d, IReadOnlyDictionary<string, string> glyphs, IReadOnlySet<string> windows)
    {
        /// <summary>Where each parameter is placed, and the document types it is shown for there (null: every type).</summary>
        private readonly List<(string Name, string Where, IReadOnlyList<string>? For)> _placed = [];
        private IReadOnlyList<string>? _for;
        public List<(string Name, string Where)> ViewsSeen { get; } = [];

        public PluginLayoutNode? Node(JsonElement e, string path, string where)
        {
            if (!e.TryGetProperty("for", out var only)) return Read(e, path, where);
            var types = PluginManifestReader.ReadFor(only, $"{where}.for", manifest.TypeParam, manifest.ApiVersion, d);
            var outer = _for;
            _for = types is null ? outer : outer is null ? types : [.. types.Intersect(outer)];
            var node = Read(e, path, where);
            _for = outer;
            if (node is null) return node;
            // the messages come from every type, and a split's panes hold their places
            if (node is PluginMessagesLeaf) { d.Add(new($"{where}.for", "the messages are shown for every type.")); return node; }
            return node with { For = types };
        }

        private PluginLayoutNode? Read(JsonElement e, string path, string where)
        {
            if (e.ValueKind != JsonValueKind.Object) { d.Add(new(where, "must be an object naming one container or leaf.")); return null; }

            string? key = Containers.Concat(Leaves).FirstOrDefault(k => e.TryGetProperty(k, out _));
            if (key is null)
            {
                string first = e.EnumerateObject().Select(p => p.Name).FirstOrDefault() ?? "{}";
                d.Add(new(where, $"'{first}' is not a panel element this circuitRF knows; it is drawn as an empty frame.", IsError: false));
                return new PluginUnknownNode(path, first);
            }
            var v = e.GetProperty(key);

            switch (key)
            {
                case "row" or "column":
                {
                    bool above = Str(e, "labels") == "above";
                    if (e.TryGetProperty("labels", out _))
                    {
                        if (!above || key != "row") d.Add(new($"{where}.labels", "is \"above\", on a row."));
                        else if (manifest.ApiVersion < PluginApi.Instance) d.Add(new($"{where}.labels", $"needs apiVersion {PluginApi.Instance}."));
                    }
                    return new PluginStackNode(path, key == "row", Children(v, path, $"{where}.{key}")) { LabelsAbove = above };
                }

                case "group":
                {
                    if (v.ValueKind != JsonValueKind.String) d.Add(new($"{where}.group", "is the group's title, a string."));
                    var kids = e.TryGetProperty("children", out var c) ? Children(c, path, $"{where}.children") : Missing($"{where}.children");
                    return new PluginGroupNode(path, v.ValueKind == JsonValueKind.String ? v.GetString()! : "", kids);
                }

                case "tabs":
                {
                    if (v.ValueKind != JsonValueKind.Array) { d.Add(new($"{where}.tabs", "must be a list of tabs.")); return null; }
                    bool bar = Str(e, "as") == "toolbar";
                    if (e.TryGetProperty("as", out _))
                    {
                        if (!bar) d.Add(new($"{where}.as", "is \"toolbar\"."));
                        else if (manifest.ApiVersion < PluginApi.Toolbar) d.Add(new($"{where}.as", $"needs apiVersion {PluginApi.Toolbar}."));
                        else if (path.StartsWith("w.", StringComparison.Ordinal)) d.Add(new($"{where}.as", "is for the panel itself: a second window has no toolbar."));
                    }
                    var tabs = new List<PluginTab>();
                    int i = 0;
                    foreach (var tab in v.EnumerateArray())
                    {
                        string tw = $"{where}.tabs[{i}]";
                        string tp = $"{path}.{i++}";
                        if (tab.ValueKind != JsonValueKind.Object) { d.Add(new(tw, "must be an object.")); continue; }
                        string title = tab.TryGetProperty("title", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString()! : "";
                        if (title.Trim().Length == 0) d.Add(new($"{tw}.title", "is required."));
                        // The tab's content is the same object without its title: a leaf or a container.
                        string? icon = bar ? Str(tab, "icon") : null;
                        if (icon is not null && !KnownIcon(icon, $"{tw}.icon")) continue;
                        if (Node(tab, tp, tw) is { } content) tabs.Add(new PluginTab(title, content) { Icon = icon });
                    }
                    return new PluginTabsNode(path, tabs) { InToolbar = bar };
                }

                case "steps":
                {
                    if (manifest.ApiVersion < PluginApi.Documents) { d.Add(new($"{where}.steps", $"a step list needs apiVersion {PluginApi.Documents}.")); return null; }
                    if (v.ValueKind != JsonValueKind.Array) { d.Add(new($"{where}.steps", "must be a list of steps.")); return null; }
                    var steps = new List<PluginStep>();
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    int i = 0;
                    foreach (var step in v.EnumerateArray())
                    {
                        string sw = $"{where}.steps[{i}]";
                        string sp = $"{path}.{i++}";
                        if (step.ValueKind != JsonValueKind.Object) { d.Add(new(sw, "must be an object.")); continue; }
                        string title = Str(step, "title") ?? "";
                        if (title.Trim().Length == 0) d.Add(new($"{sw}.title", "is required."));
                        string id = Str(step, "id") ?? "";
                        if (id.Length == 0) { d.Add(new($"{sw}.id", "is required: what a reply's steps names.")); continue; }
                        if (!ids.Add(id)) { d.Add(new($"{sw}.id", $"'{id}' is used twice.")); continue; }
                        if (Node(step, sp, sw) is { } content) steps.Add(new PluginStep(id, title, content, Str(step, "shows")));
                    }
                    if (steps.Count == 0) d.Add(new($"{where}.steps", "needs at least one step."));
                    return new PluginStepsNode(path, steps);
                }

                case "split":
                {
                    bool horizontal = true;
                    if (v.ValueKind == JsonValueKind.String && v.GetString() is "horizontal" or "vertical") horizontal = v.GetString() == "horizontal";
                    else d.Add(new($"{where}.split", "must be horizontal or vertical."));
                    var kids = e.TryGetProperty("children", out var c) ? Children(c, path, $"{where}.children") : Missing($"{where}.children");
                    var sizes = new List<double>();
                    if (e.TryGetProperty("sizes", out var sz))
                    {
                        if (sz.ValueKind != JsonValueKind.Array || sz.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || x.GetDouble() <= 0))
                            d.Add(new($"{where}.sizes", "must be a list of positive proportions."));
                        else
                        {
                            sizes.AddRange(sz.EnumerateArray().Select(x => x.GetDouble()));
                            if (sizes.Count != kids.Count)
                                d.Add(new($"{where}.sizes", $"has {sizes.Count} {(sizes.Count == 1 ? "size" : "sizes")} for {kids.Count} {(kids.Count == 1 ? "child" : "children")}; give one per child."));
                        }
                    }
                    if (sizes.Count != kids.Count) sizes = [.. kids.Select(_ => 1.0)];
                    if (kids.Any(k => k.For is not null)) d.Add(new($"{where}.children", "a split's own panes are shown for every type; put for on what they hold."));
                    return new PluginSplitNode(path, horizontal, sizes, kids);
                }

                case "param":
                {
                    if (DeclaredParam(v, $"{where}.param") is not { } p) return null;
                    // one control for each document type
                    if (_placed.FirstOrDefault(q => q.Name == p.Name && (q.For is null || _for is null || q.For.Intersect(_for).Any())) is { Where: { } first })
                        d.Add(new($"{where}.param", $"'{p.Name}' is placed twice (also at {first}); a parameter has one control."));
                    else _placed.Add((p.Name, where, _for));
                    int? chars = null;
                    if (e.TryGetProperty("chars", out var ch))
                    {
                        if (ch.ValueKind == JsonValueKind.Number && ch.TryGetInt32(out int n) && n >= 1) chars = n;
                        else d.Add(new($"{where}.chars", "must be a whole number of characters, from 1."));
                    }
                    return new PluginParamLeaf(path, p, Str(e, "label"), chars);
                }

                case "readout":
                {
                    if (DeclaredParam(v, $"{where}.readout") is not { } p) return null;
                    if (p.Kind != PluginParamKind.Readout)
                    {
                        d.Add(new($"{where}.readout", $"'{p.Name}' is a {p.Kind.ToString().ToLowerInvariant()} parameter, not a readout; place it with param."));
                        return null;
                    }
                    var style = PluginReadoutStyle.Value;
                    switch (Str(e, "as"))
                    {
                        case null or "value": break;
                        case "table": style = PluginReadoutStyle.Table; break;
                        case "text":  style = PluginReadoutStyle.Text; break;
                        case var other: d.Add(new($"{where}.as", $"'{other}' is not one of value, table or text.")); break;
                    }
                    return new PluginReadoutLeaf(path, p, style, Str(e, "label"));
                }

                case "button":
                {
                    if (v.ValueKind != JsonValueKind.String || v.GetString()!.Trim().Length == 0) { d.Add(new($"{where}.button", "is the button's label, a string.")); return null; }
                    // circuitRF answers a help button itself when the plugin has documentation, or the manifest states a homepage
                    string? page = Str(e, "page");
                    bool help = (page is not null || Str(e, "icon") == "help") && (manifest.DocsFolder is not null || manifest.WebPage is not null || !manifest.ReadInFolder);
                    if (page is not null && manifest.ReadInFolder && (manifest.DocsFolder is not { } docs || PluginDocs.Find(docs, page.Split('#')[0]) is null))
                        d.Add(new($"{where}.page", $"the plugin's docs/ has no page {page}.", IsError: false));
                    string action = Str(e, "action") ?? "";
                    string? window = Str(e, "window");
                    if (window is not null)
                    {
                        if (manifest.ApiVersion < PluginApi.Toolbar) { d.Add(new($"{where}.window", $"needs apiVersion {PluginApi.Toolbar}.")); return null; }
                        if (!windows.Contains(window)) { d.Add(new($"{where}.window", $"'{window}' is not one of ui.windows.")); return null; }
                    }
                    if (action.Length == 0 && !help && window is null) { d.Add(new($"{where}.action", "is required: the action the button sends, or commit.")); return null; }
                    string? icon = Str(e, "icon");
                    if (icon is not null && !KnownIcon(icon, $"{where}.icon")) return null;
                    if (icon is not null && manifest.ApiVersion < PluginApi.Instance) { d.Add(new($"{where}.icon", $"needs apiVersion {PluginApi.Instance}.")); return null; }
                    return new PluginButtonLeaf(path, v.GetString()!.Trim(), action) { Icon = icon, Window = window, Tip = Str(e, "tip"), Page = page };
                }

                case "messages":
                    return new PluginMessagesLeaf(path);

                case "view":
                {
                    if (v.ValueKind != JsonValueKind.String || v.GetString()!.Trim().Length == 0) { d.Add(new($"{where}.view", "is the view's name, a string.")); return null; }
                    string name = v.GetString()!.Trim();
                    string kind = Str(e, "kind") ?? "";
                    if (kind.Length == 0) { d.Add(new($"{where}.kind", $"is required: one of {string.Join(", ", PluginViewLeaf.Kinds)}.")); return null; }
                    ViewsSeen.Add((name, where));
                    var leaf = new PluginViewLeaf(path, name, kind);
                    if (!leaf.IsKnownKind)
                        d.Add(new($"{where}.kind", $"'{kind}' is not a view kind this circuitRF knows; it is drawn as an empty frame.", IsError: false));
                    return leaf;
                }

                case "note":
                    if (v.ValueKind != JsonValueKind.String) { d.Add(new($"{where}.note", "is the note's text, a string.")); return null; }
                    return new PluginNoteLeaf(path, v.GetString()!);
            }
            return null;
        }

        private List<PluginLayoutNode> Children(JsonElement list, string path, string where)
        {
            var kids = new List<PluginLayoutNode>();
            if (list.ValueKind != JsonValueKind.Array) { d.Add(new(where, "must be a list.")); return kids; }
            int i = 0;
            foreach (var c in list.EnumerateArray())
            {
                if (Node(c, $"{path}.{i}", $"{where}[{i}]") is { } n) kids.Add(n);
                i++;
            }
            return kids;
        }

        private List<PluginLayoutNode> Missing(string where)
        {
            d.Add(new(where, "is required."));
            return [];
        }

        private PluginParam? DeclaredParam(JsonElement v, string where)
        {
            if (v.ValueKind != JsonValueKind.String) { d.Add(new(where, "names a parameter, a string.")); return null; }
            string name = v.GetString()!;
            var p = manifest.Params.FirstOrDefault(x => x.Name == name);
            if (p is null) d.Add(new(where, $"'{name}' is not a declared parameter."));
            return p;
        }

        /// <summary>A glyph's name: circuitRF's own, or one the manifest draws itself.</summary>
        private bool KnownIcon(string icon, string where)
        {
            if (PluginButtonLeaf.Icons.Contains(icon) || glyphs.ContainsKey(icon)) return true;
            d.Add(new(where, $"'{icon}' is not one of {string.Join(", ", PluginButtonLeaf.Icons.Concat(glyphs.Keys))}."));
            return false;
        }
    }
}

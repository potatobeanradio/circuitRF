using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CircuitRF.Design.Plugins;

/// <summary>A plugin document as read (X1, DOH-3): whose it is, each parameter's text as a control holds it, and the
/// state object the plugin owns.</summary>
/// <param name="Texts">Parameter text by name. A table's is its <see cref="PluginParams.TableText"/>.</param>
/// <param name="Unknown">Names the file gives that the plugin no longer declares: kept out of the parameters, and
/// named so the person hears about them once.</param>
public sealed record PluginDocumentContent(
    string PluginId, string? PluginVersion, IReadOnlyDictionary<string, string> Texts, JsonNode? State,
    IReadOnlyList<string> Unknown);

/// <summary>
/// A plugin's document on disk (<c>plugins.md</c> §3.2). One JSON object:
/// <code>
/// { "format": "circuitRF plugin document", "version": 1, "plugin": "&lt;id&gt;", "pluginVersion": "0.1.0",
///   "params": { "f0": "2.4 GHz", "rows": [["a", "50 Ohm"]] }, "state": { … } }
/// </code>
/// A parameter is stored as the text its control holds — "2.4 GHz", not 2.4e9, so an expression stays an expression —
/// and a table as its rows of cell text. The state is the plugin's, stored as it was given. The window, the command line
/// and MCP all read and write through here, so a document saved by one opens in the others.
/// </summary>
public static class PluginDocument
{
    public const string FormatName = "circuitRF plugin document";
    public const int FormatVersion = 1;

    public static (PluginDocumentContent? Doc, string? Error) Read(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, $"could not be read ({e.Message})."); }
        return Parse(text);
    }

    public static (PluginDocumentContent? Doc, string? Error) Parse(string json)
    {
        JsonObject root;
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                is not JsonObject o) return (null, "is not a JSON object.");
            root = o;
        }
        catch (JsonException e) { return (null, $"is not valid JSON ({e.Message})."); }

        if (Str(root["format"]) != FormatName) return (null, $"is not a plugin document (its format is not \"{FormatName}\").");
        if (root["version"] is JsonValue vv && vv.TryGetValue<int>(out int v) && v > FormatVersion)
            return (null, $"was written by a newer circuitRF (document version {v}).");
        if (Str(root["plugin"]) is not { Length: > 0 } id) return (null, "names no plugin.");

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root["params"] is JsonObject ps)
            foreach (var (name, node) in ps)
                texts[name] = node switch
                {
                    JsonArray a => PluginParams.TableText(PluginParams.TableRowsOf(JsonDocument.Parse(a.ToJsonString()).RootElement) ?? []),
                    JsonValue s when s.TryGetValue<string>(out var str) => str,
                    JsonValue b when b.TryGetValue<bool>(out bool on) => on ? "true" : "false",
                    null => "",
                    _ => node.ToJsonString(),
                };
        return (new PluginDocumentContent(id, Str(root["pluginVersion"]), texts, root["state"]?.DeepClone(), []), null);
    }

    /// <summary><paramref name="name"/> without <paramref name="extension"/>, however many times it ends in it. A save panel adds the
    /// extension to the name it is given even when the name has it, so it is given this.</summary>
    public static string Stem(string name, string extension)
    {
        while (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name = name[..^extension.Length];
        return name;
    }

    /// <summary>The document's content with <paramref name="manifest"/>'s view of it: every declared parameter's text
    /// (the default where the file has none), and the names the file gives that are no longer declared.</summary>
    public static PluginDocumentContent Against(PluginDocumentContent doc, PluginManifest manifest)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in manifest.Params.Where(p => p.Kind != PluginParamKind.Readout))
            texts[p.Name] = doc.Texts.TryGetValue(p.Name, out var t) ? Trimmed(p, p.Today(t)) : PluginParams.DefaultText(p);
        var unknown = doc.Texts.Keys.Where(k => !texts.ContainsKey(k)).ToList();
        return doc with { Texts = texts, Unknown = unknown };

        // A table that lost its last columns loses their cells, as a removed parameter loses its value.
        static string Trimmed(PluginParam p, string text)
            => p.Kind == PluginParamKind.Table && PluginParams.TableRows(text) is { } rows && rows.Any(r => r.Count > (p.Columns?.Count ?? 0))
                ? PluginParams.TableText([.. rows.Select(r => r.Take(p.Columns!.Count).ToList())]) : text;
    }

    /// <summary>The file's text: parameters in the manifest's order, a table as its rows, then the state. Byte-identical
    /// for the same content, so a save that changed nothing changes nothing.</summary>
    public static string Serialize(PluginManifest manifest, IReadOnlyDictionary<string, string> texts, JsonNode? state)
    {
        var ps = new JsonObject();
        foreach (var p in manifest.ParamsOf(manifest.TypeOf(texts)).Where(p => p.Kind != PluginParamKind.Readout))
        {
            string t = texts.TryGetValue(p.Name, out var given) ? given : PluginParams.DefaultText(p);
            ps[p.Name] = p.Kind == PluginParamKind.Table && PluginParams.TableRows(t) is { } rows
                ? new JsonArray([.. rows.Select(r => (JsonNode)new JsonArray([.. r.Select(c => (JsonNode)JsonValue.Create(c)!)]))])
                : JsonValue.Create(t);
        }
        var root = new JsonObject
        {
            ["format"] = FormatName,
            ["version"] = FormatVersion,
            ["plugin"] = manifest.Id,
            ["pluginVersion"] = manifest.Version,
            ["params"] = ps,
            ["state"] = state?.DeepClone(),
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    /// <summary>Writes the document whole, through a temporary file beside it, so a reader never sees half of one.</summary>
    public static void Write(string path, PluginManifest manifest, IReadOnlyDictionary<string, string> texts, JsonNode? state)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temp = full + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(temp, Serialize(manifest, texts, state), new UTF8Encoding(false));
        File.Move(temp, full, overwrite: true);
    }

    /// <summary>
    /// The plugin a document belongs to: the one its file names, else — for a file that cannot be read — the one whose
    /// manifest declares its extension. Null when none is installed.
    /// </summary>
    public static PluginEntry? PluginFor(IReadOnlyList<PluginEntry> entries, string path)
    {
        if (Read(path).Doc is { } doc && entries.FirstOrDefault(e => e.Manifest?.Id == doc.PluginId) is { } byId) return byId;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return entries.FirstOrDefault(e => e.Manifest?.Document?.Extension == ext);
    }

    /// <summary>Whether some installed plugin declares <paramref name="path"/>'s extension as its document type.</summary>
    public static bool IsPluginDocument(IReadOnlyList<PluginEntry> entries, string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext.Length > 1 && entries.Any(e => e.Manifest?.Document?.Extension == ext);
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

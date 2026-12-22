// brief-em3d-146 R-em3d146-9 — whether a host's circuitRF understands this design. The version decides nothing: every analysis key,
// component, parameter and document field the run's files use is looked up in what that circuitRF said it knows. What it lacks and the
// design leaves at its default is left out of the copy; what the design sets is asked about; what cannot be left out cannot run there.

using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Remote;

/// <summary>Something a design uses that a host's circuitRF does not have.</summary>
/// <param name="Blocks">It cannot be left out: an analysis, a component, a newer file format.</param>
public sealed record HostGap(string What, bool Blocks);

public sealed partial class HostFit(HostTables there)
{
    private readonly List<HostGap> _gaps = [];

    /// <summary>What the host lacks and the design uses, each named once.</summary>
    public IReadOnlyList<HostGap> Gaps => _gaps;

    public IEnumerable<string> Blocking => _gaps.Where(g => g.Blocks).Select(g => g.What);
    public IEnumerable<string> Ignored => _gaps.Where(g => !g.Blocks).Select(g => g.What);

    private void Lacks(string what, bool blocks = false)
    {
        if (!_gaps.Any(g => g.What == what)) _gaps.Add(new(what, blocks));
    }

    /// <summary>The files as that host can read them: what it does not know is left out.</summary>
    public IReadOnlyList<RemoteFile> Fit(IReadOnlyList<RemoteFile> files) => [.. files.Select(Fit)];

    private RemoteFile Fit(RemoteFile file)
    {
        string ext = Path.GetExtension(file.Name).ToLowerInvariant();
        if (ext != ".cnl" && !Roots.ContainsKey(ext)) return file;
        string text;
        using (var read = file.Open())
        using (var plain = Unzipped(read))
        using (var r = new StreamReader(plain)) text = r.ReadToEnd();
        string fitted = ext == ".cnl" ? Netlist(text) : Document(text, ext, Path.GetFileName(file.Name));
        return fitted == text ? file : RemoteFile.Of(file.Name, fitted);
    }

    private static Stream Unzipped(Stream s)
    {
        int a = s.ReadByte(), b = s.ReadByte();
        s.Position = 0;
        return a == 0x1f && b == 0x8b ? new System.IO.Compression.GZipStream(s, System.IO.Compression.CompressionMode.Decompress) : s;
    }

    // ── a netlist ────────────────────────────────────────────────────────────────────────────

    [GeneratedRegex("""[ \t]+(?<key>[A-Za-z_]\w*(?:\[[^\]\s]*\])?)=(?<value>"[^"]*"(?:[ \t]+[A-Za-zµΩ%]+(?=[ \t]|$))?|(?:[^\s"(]|\((?:[^()]|\([^()]*\))*\))*)""")]
    private static partial Regex Setting();

    internal string Netlist(string text)
    {
        var lines = text.Split('\n');
        var cells = lines.Select(l => Regex.Match(l, @"^\s*define\s+([^\s(]+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i], bare = line.TrimStart();
            if (bare.Length == 0 || bare[0] is ';' or '#') continue;
            if (Regex.Match(bare, @"^analysis\s+(\S+)\b.*?\btype=(\w+)") is { Success: true } a) lines[i] = Analysis(line, a.Groups[1].Value, a.Groups[2].Value);
            else if (Regex.Match(bare, @"^([A-Za-z_]\w*):(\S+)\s") is { Success: true } c && !cells.Contains(c.Groups[1].Value)) lines[i] = Component(line, c.Groups[1].Value, c.Groups[2].Value);
        }
        return string.Join('\n', lines);
    }

    private string Analysis(string line, string name, string type)
    {
        if (there.Analyses.Count == 0 || AnalysisDirectiveSchema.Find(type) is not { } spec) return line;
        if (!there.Analyses.TryGetValue(HostTables.Plain(type), out var keys))
        {
            Lacks($"the analysis type '{spec.Type}' ({name})", blocks: true);
            return line;
        }
        return Setting().Replace(line, m =>
        {
            string key = m.Groups["key"].Value;
            if (keys.Contains(HostTables.Plain(key))) return m.Value;
            // Only what this version knows and that one does not: a spelling neither has is the reader's business.
            var own = spec.Keys.Concat(AnalysisDirectiveSchema.UniversalKeys).FirstOrDefault(k => AnalysisDirectiveSchema.Canonicalise(k.Name) == AnalysisDirectiveSchema.Canonicalise(HostTables.Plain(key)));
            if (own is null || keys.Any(k => AnalysisDirectiveSchema.Canonicalise(k) == AnalysisDirectiveSchema.Canonicalise(own.Name))) return m.Value;
            if (!Same(m.Groups["value"].Value, own.Default)) Lacks($"{key}={m.Groups["value"].Value.Trim('"')} of the analysis '{name}'");
            return "";
        });
    }

    private static readonly Lazy<Dictionary<string, Dictionary<string, HashSet<string>>>> Components = new(() =>
    {
        var all = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.Ordinal);
        foreach (var e in ComponentCatalog.All())
            foreach (var p in e.Symbols.SelectMany(s => s.Parameters))
            {
                if (!all.TryGetValue(e.Type, out var own)) all[e.Type] = own = [];
                if (!own.TryGetValue(HostTables.Plain(p.Name), out var defaults)) own[HostTables.Plain(p.Name)] = defaults = [];
                defaults.Add(p.Expression);
            }
        return all;
    });

    private string Component(string line, string type, string name)
    {
        if (there.Components.Count == 0 || !ComponentCatalog.All().Any(e => e.Type == type)) return line;
        if (!there.Components.TryGetValue(type, out var known))
        {
            Lacks($"the component '{type}' ({name})", blocks: true);
            return line;
        }
        if (!Components.Value.TryGetValue(type, out var own)) return line;
        return Setting().Replace(line, m =>
        {
            string key = m.Groups["key"].Value, plain = HostTables.Plain(key);
            if (known.Contains(plain) || !own.TryGetValue(plain, out var defaults)) return m.Value;
            if (!Drawn().IsMatch(key) && !defaults.Any(d => Same(m.Groups["value"].Value, d))) Lacks($"{key}={m.Groups["value"].Value.Trim('"')} of {name}");
            return "";
        });
    }

    private static bool Same(string written, string? standard)
    {
        static string T(string s) => s.Trim().Trim('"').Trim();
        string a = T(written), b = T(standard ?? "");
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        return double.TryParse(a.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture, out double x) && double.TryParse(b.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture, out double y) && x == y;
    }

    /// <summary>What is only drawn, or only read by a person.</summary>
    [GeneratedRegex("Colou?r|Opacity|^Show|Visible|^Ruler|^Label|Camera|^View|Description|Comment|^Notes?$|Pattern|Hatch", RegexOptions.IgnoreCase)]
    private static partial Regex Drawn();

    // ── a document ───────────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, (string Topic, Type Root)> Roots = new(StringComparer.Ordinal)
    {
        [".ctech"] = ("technology", typeof(CircuitRF.Design.Layout.CtechFile)),
        [".clay"] = ("layout", typeof(CircuitRF.Design.Layout.ClayFile)),
        [".cem"] = ("em-setup", typeof(CircuitRF.Design.Layout.Em.CemFile)),
        [".c3d"] = ("3d-view", typeof(CircuitRF.Design.ThreeD.C3dDocument)),
        [".csch"] = ("schematic", typeof(CschFile)),
        [".cmat"] = ("materials", typeof(CircuitRF.Design.Layout.CmatFile)),
    };

    internal string Document(string text, string ext, string name)
    {
        var (topic, root) = Roots[ext];
        if (!there.Documents.TryGetValue(topic, out var types) || types.Count == 0) return text;
        JsonNode? node;
        try { node = JsonNode.Parse(text, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException) { return text; }
        if (node is not JsonObject document) return text;
        if (there.Formats.TryGetValue(topic, out int most) && document["FormatVersion"] is JsonValue v && v.TryGetValue(out int written) && written > most)
        {
            Lacks($"format {written} of {name} (it reads up to format {most})", blocks: true);
            return text;
        }
        return Walk(document, root, types, name) ? document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) : text;
    }

    private bool Walk(JsonObject node, Type type, Dictionary<string, HashSet<string>> types, string at)
    {
        if (Derived(node, type, types, at) is not { } actual) return false;
        if (!types.TryGetValue(actual.Name, out var known)) return false;
        bool changed = false;
        object? blank = null;
        try { blank = Activator.CreateInstance(actual); } catch (Exception e) when (e is MissingMethodException or MemberAccessException or TargetInvocationException) { }
        foreach (var p in actual.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0) continue;
            string key = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name;
            if (!node.TryGetPropertyValue(key, out var value)) continue;
            if (!known.Contains(key))
            {
                string shown = node["Name"] is JsonValue n && n.TryGetValue(out string? named) ? $"{key} of '{named}' in {at}" : $"{key} in {at}";
                if (!Drawn().IsMatch(key) && !IsDefault(value, p, blank)) Lacks(shown);
                node.Remove(key);
                changed = true;
                continue;
            }
            foreach (var (child, childType) in Children(value, p.PropertyType)) changed |= Walk(child, childType, types, at);
        }
        return changed;
    }

    /// <summary>The type a polymorphic node is written as; a kind the host does not have cannot be left out.</summary>
    private Type? Derived(JsonObject node, Type type, Dictionary<string, HashSet<string>> types, string at)
    {
        var kinds = type.GetCustomAttributes<JsonDerivedTypeAttribute>(inherit: false).ToList();
        if (kinds.Count == 0) return type;
        string key = type.GetCustomAttribute<JsonPolymorphicAttribute>()?.TypeDiscriminatorPropertyName ?? "$type";
        string? kind = node[key]?.ToString();
        if (kinds.FirstOrDefault(d => d.TypeDiscriminator?.ToString() == kind)?.DerivedType is not { } actual) return null;
        if (types.ContainsKey(actual.Name)) return actual;
        Lacks($"the {kind} in {at}", blocks: true);
        return null;
    }

    private static IEnumerable<(JsonObject, Type)> Children(JsonNode? value, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        switch (value)
        {
            case JsonArray list when Element(type) is { } element:
                foreach (var item in list.OfType<JsonObject>()) yield return (item, element);
                break;
            case JsonObject o when Entry(type) is { } entry:
                foreach (var item in o.Select(i => i.Value).OfType<JsonObject>()) yield return (item, entry);
                break;
            case JsonObject o when type.IsClass && type != typeof(string) && type.Assembly != typeof(string).Assembly:
                yield return (o, type);
                break;
        }
    }

    private static Type? Entry(Type t) => t.IsGenericType && t.GetGenericArguments() is [_, var v] && typeof(IEnumerable).IsAssignableFrom(t) ? v : null;
    private static Type? Element(Type t) => t.IsArray ? t.GetElementType() : t.IsGenericType && t.GetGenericArguments() is [var e] ? e : null;

    private static bool IsDefault(JsonNode? value, PropertyInfo p, object? blank)
    {
        if (value is null or JsonArray { Count: 0 } or JsonObject { Count: 0 }) return true;
        if (value is JsonValue s && s.TryGetValue(out string? text) && text.Length == 0) return true;
        object? standard;
        try { standard = blank is null ? null : p.GetValue(blank); } catch (TargetInvocationException) { return false; }
        if (standard is null) return false;
        if (value is JsonValue v)
        {
            if (v.TryGetValue(out bool b)) return standard is bool sb && sb == b;
            if (v.TryGetValue(out double d)) return standard is IConvertible and not string and not bool && standard is not Enum && Convert.ToDouble(standard, System.Globalization.CultureInfo.InvariantCulture) == d;
            return v.TryGetValue(out string? t) && string.Equals(t, standard.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        try { return JsonNode.DeepEquals(value, JsonSerializer.SerializeToNode(standard, standard.GetType())); }
        catch (Exception e) when (e is NotSupportedException or JsonException or InvalidOperationException) { return false; }
    }
}

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CircuitRF.Design.Remote;

/// <summary>
/// brief-em3d-146 R-em3d146-2, 8 — the circuitRF a host has: where it is, its version, and what it says it understands. It answers for
/// itself, from the tables its own readers use, so nothing about older versions is kept here. The answer is remembered by host, path and
/// version, so a later run asks only which one is there.
/// </summary>
public sealed record HostApp(string Path, string Version)
{
    /// <summary>What it says of itself. Empty tables: it could not say, and nothing is held against it.</summary>
    public HostTables Tables { get; init; } = HostTables.None;

    public static string Here { get; } = VersionOf(typeof(HostApp));

    private static string VersionOf(Type t)
        => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(t.Assembly)?.InformationalVersion.Split('+')[0] ?? "";

    /// <summary>"matches", "older" or "newer" than this one.</summary>
    public string Against => Compare(Version, Here) switch { 0 => "matches", < 0 => "older", _ => "newer" };

    /// <summary>Compares two versions: the numbers, then a pre-release below its release.</summary>
    public static int Compare(string a, string b)
    {
        if (a == b) return 0;
        string[] x = a.Split('-', 2), y = b.Split('-', 2);
        int[] m = Numbers(x[0]), n = Numbers(y[0]);
        for (int i = 0; i < Math.Max(m.Length, n.Length); i++)
            if ((i < m.Length ? m[i] : 0).CompareTo(i < n.Length ? n[i] : 0) is not 0 and var c) return c;
        if (x.Length != y.Length) return x.Length > y.Length ? -1 : 1;
        if (x.Length == 1) return 0;
        string[] p = x[1].Split('.'), q = y[1].Split('.');
        for (int i = 0; i < Math.Min(p.Length, q.Length); i++)
            if ((int.TryParse(p[i], out int u) && int.TryParse(q[i], out int v) ? u.CompareTo(v) : string.CompareOrdinal(p[i], q[i])) is not 0 and var c) return c;
        return p.Length.CompareTo(q.Length);

        static int[] Numbers(string t) => [.. t.Split('.').Select(s => int.TryParse(s, out int v) ? v : 0)];
    }

    /// <summary>The host's circuitRF, or null with the reason: none there, or the one its limits name does not run.</summary>
    public static HostApp? Find(SshSession session, out string? why, CancellationToken ct = default)
    {
        why = null;
        var run = session.Script("app.sh", [Here], ct);
        if (run.Connection is { } lost) { why = lost.Sentence; return null; }
        string line = run.Text.Split('\n').FirstOrDefault(l => l.StartsWith("app ", StringComparison.Ordinal) || l.StartsWith("named ", StringComparison.Ordinal)) ?? "";
        if (line.Split(' ', 3) is ["app", var version, var path]) return new HostApp(path, version).WithTables(session, ct);
        why = line.StartsWith("named ", StringComparison.Ordinal)
            ? $"{session.Name}'s limits name {line[6..]} as its circuitRF, and that does not run there."
            : $"{session.Name} has no circuitRF. Circuit simulation, planar EM and thermal run there with that computer's own circuitRF.";
        return null;
    }

    /// <summary>R-em3d146-11: a one-resistor circuit solved there and read here, once for each circuitRF a host has. Null: it answered as it should.</summary>
    public string? Trial(SshSession session, bool again = false, CancellationToken ct = default)
    {
        string mark = System.IO.Path.ChangeExtension(Kept(session), ".tried");
        if (!again && File.Exists(mark)) return null;
        var run = session.Script("trial.sh", [Path], ct);
        if (run.Connection is { } lost) return lost.Sentence;
        string whose = $"circuitRF {Version} on {session.Name}";
        if (!run.Ok)
            return $"{whose} could not solve a one-resistor circuit: {run.Message}";
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "crf-trial-" + Guid.NewGuid().ToString("N")[..8] + ".npy");
        try
        {
            File.WriteAllBytes(file, run.Stdout);
            var data = RfCore.Export.DataSetImporter.Import(file).DataSet;
            if (!data.Groups.SelectMany(g => data.CubesIn(g).Values).Any(Close)) return $"{whose} solved a one-resistor circuit and its answer is wrong. Do not use it for runs.";
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(mark)!);
            File.WriteAllText(mark, "");
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or NotSupportedException or ArgumentException or JsonException)
        {
            return $"A result of {whose} cannot be read by this computer's {Here} ({e.Message}). Update whichever is older.";
        }
        finally { try { File.Delete(file); } catch (IOException) { } }

        // The divider's 0.75 V.
        static bool Close(RfCore.Data.DataCube c) => c.DataKind == RfCore.Data.DataKind.Real ? c.RealValues.Any(x => Math.Abs(x - 0.75) < 1e-6) : c.ComplexValues.Any(x => Math.Abs(x.Real - 0.75) < 1e-6);
    }

    /// <summary>The host's circuitRF, tried, for Settings ▸ Remote and <c>remote check</c>.</summary>
    /// <returns>The one there, or null; what is wrong, or null.</returns>
    public static (HostApp? App, string? Trouble) Check(SshSession session, CancellationToken ct = default)
        => Find(session, out string? why, ct) is not { } app ? (null, why)
         : (app, app.Trial(session, again: true, ct) ?? (app.Tables.Runs.Count > 0 && !app.Tables.Runs.ContainsKey("run simulate")
               ? $"circuitRF {app.Version} on {session.Name} cannot run circuits sent to it: it has no 'simulate'. Install circuitRF {Here} there." : null));

    private string Kept(SshSession session)
        => System.IO.Path.Combine(UserStateDirectory.SubDir("remote"), "hosts", RemoteJob.Hash([session.CacheKey, Path, Version])[..16] + ".json");

    // ── what it understands ──────────────────────────────────────────────────────────────────

    private static readonly string[] Formats = ["technology", "layout", "em-setup", "3d-view", "schematic", "symbol", "materials"];

    private static string Request(string id, string method, JsonObject parameters)
        => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString() + "\n";

    private static string Initialize => Request("init", "initialize", new JsonObject
    {
        ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "circuitrf", ["version"] = Here },
    }) + "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}\n";

    /// <summary>It can solve a thermal run on a mesh sent with it, having no Gmsh of its own.</summary>
    public const string ThermalMesh = "thermalMesh";

    /// <summary>Whether it says it can do <paramref name="what"/>. Asked of it once a connection and not remembered with its tables: a host's
    /// circuitRF may be replaced by another of the same version.</summary>
    public bool Takes(string what, SshSession session, out string? lost, CancellationToken ct = default)
    {
        lost = null;
        string key = "takes:" + Path;
        if (!session.Answers.TryGetValue(key, out string? said))
        {
            byte[] text = Encoding.UTF8.GetBytes(Initialize);
            var run = session.Run([Path, "serve", "--root", "."], input: s => s.Write(text), timeout: TimeSpan.FromMinutes(1), ct: ct);
            if (run.Connection is { } c) { lost = c.Sentence; return false; }
            said = run.Text.Split('\n').FirstOrDefault(l => l.StartsWith('{')) ?? "";
            if (said.Length > 0) session.Answers[key] = said;
        }
        try { return (bool?)JsonNode.Parse(said)?["result"]?["capabilities"]?["experimental"]?["circuitrf"]?[what] == true; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return false; }
    }

    /// <summary>What <c>serve</c> is told to make one call of <paramref name="tool"/>, whose reply is the one called <c>run</c>.</summary>
    public static string Call(string tool, JsonObject arguments)
        => Initialize + Request("run", "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments, ["_meta"] = new JsonObject { ["progressToken"] = "run" } });

    private HostApp WithTables(SshSession session, CancellationToken ct)
    {
        string kept = Kept(session);
        try { if (File.Exists(kept) && HostTables.Read(JsonNode.Parse(File.ReadAllText(kept))) is { IsEmpty: false } known) return this with { Tables = known }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }

        var ask = new StringBuilder(Initialize).Append(Request("tools", "tools/list", []));
        foreach (string topic in (string[])["analyses", "components", .. Formats])
            ask.Append(Request(topic, "tools/call", new JsonObject
            {
                ["name"] = "reference",
                ["arguments"] = topic is "analyses" or "components" ? new JsonObject { ["topic"] = topic } : new JsonObject { ["topic"] = topic, ["tables"] = "schema" },
            }));
        byte[] text = Encoding.UTF8.GetBytes(ask.ToString());
        var run = session.Run([Path, "serve", "--root", "."], input: s => s.Write(text), timeout: TimeSpan.FromMinutes(2), ct: ct);
        var answers = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (string line in run.Text.Split('\n').Where(l => l.StartsWith('{')))
            try { if (JsonNode.Parse(line) is JsonObject o && o["id"]?.ToString() is { } id) answers[id] = o["result"]; }
            catch (JsonException) { }
        var tables = HostTables.From(answers);
        if (tables.IsEmpty) return this;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(kept)!);
            CircuitRF.Design.Cells.AtomicFile.WriteAllText(kept, tables.Write().ToJsonString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return this with { Tables = tables };
    }

    /// <summary>The document a tool's reply holds, or null when it is not one.</summary>
    internal static JsonObject? Document(JsonNode? result)
    {
        try { return (string?)result?["content"]?[0]?["text"] is { } text ? JsonNode.Parse(text) as JsonObject : null; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }
    }
}

/// <summary>The names a circuitRF knows: its runs and their options, its analyses and their keys, its components and their parameters, and
/// the fields of its documents. A table it did not give is absent, and what is looked up in an absent table is taken as known.</summary>
public sealed class HostTables
{
    public static HostTables None { get; } = new();

    /// <summary>Each analysis type with its other spellings' keys, each component with its parameters, each document type with its fields.</summary>
    public Dictionary<string, HashSet<string>> Runs { get; init; } = [];
    public Dictionary<string, HashSet<string>> Analyses { get; init; } = [];
    public Dictionary<string, HashSet<string>> Components { get; init; } = [];
    public Dictionary<string, Dictionary<string, HashSet<string>>> Documents { get; init; } = [];

    /// <summary>The format number each document is written with there.</summary>
    public Dictionary<string, int> Formats { get; init; } = [];

    public bool IsEmpty => Runs.Count == 0 && Analyses.Count == 0 && Components.Count == 0;

    /// <summary>An analysis key or a parameter with its index taken off: <c>Z[2]</c> is there when <c>Z[1]</c> is.</summary>
    public static string Plain(string name)
    {
        int i = name.IndexOf('[');
        return (i < 0 ? name : name[..i]).Replace("_", "").ToLowerInvariant();
    }

    internal static HostTables From(IReadOnlyDictionary<string, JsonNode?> answers)
    {
        var t = new HostTables();
        try
        {
            foreach (var tool in answers.GetValueOrDefault("tools")?["tools"] as JsonArray ?? [])
                if ((string?)tool?["name"] is { } name)
                {
                    var schema = tool["inputSchema"]?["properties"] as JsonObject ?? [];
                    t.Runs[name] = [.. schema.Select(p => p.Key)];
                    if (name == "run") foreach (var a in schema["analysis"]?["enum"] as JsonArray ?? []) t.Runs["run " + a] = [];
                    if (name == "job") foreach (var a in schema["action"]?["enum"] as JsonArray ?? []) t.Runs["job " + a] = [];
                }
            foreach (var a in Reference("analyses")?["analyses"] as JsonArray ?? [])
            {
                var keys = new HashSet<string>(((a!["keys"] as JsonArray ?? []).Select(k => Plain((string)k!["name"]!))).Concat((a["bareWords"] as JsonArray ?? []).Select(w => Plain((string)w!))));
                foreach (string type in (string[])[(string)a["type"]!, .. (a["aliases"] as JsonArray ?? []).Select(x => (string)x!)]) t.Analyses[Plain(type)] = keys;
            }
            foreach (var c in Reference("components")?["components"] as JsonArray ?? [])
                t.Components[(string)c!["type"]!] = [.. (c["symbols"] as JsonArray ?? []).SelectMany(s => s!["parameters"] as JsonArray ?? []).Select(p => Plain((string)p!["name"]!))];
            foreach (var (topic, _) in answers)
                if (Reference(topic)?["schema"] is JsonArray types)
                {
                    var fields = t.Documents[topic] = [];
                    foreach (var type in types)
                        fields[((string)type!["type"]!).Split(' ')[0]] = [.. (type["fields"] as JsonArray ?? []).Select(f => (string)f!["name"]!)];
                    if ((types[0]?["fields"] as JsonArray)?.FirstOrDefault(f => (string?)f?["name"] == "FormatVersion") is { } v && int.TryParse((string?)v["default"], out int n)) t.Formats[topic] = n;
                }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or NullReferenceException or FormatException) { return None; }
        return t;

        JsonNode? Reference(string topic) => HostApp.Document(answers.GetValueOrDefault(topic))?["result"]?["reference"];
    }

    internal JsonNode Write() => JsonSerializer.SerializeToNode(this)!;
    internal static HostTables? Read(JsonNode? json) => json?.Deserialize<HostTables>();
}

// What a solve stands on: the placed 3D view as it is in the workspace, with every layout and wire file under it, changed by hand or not.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static partial class EmStep
{
    [GeneratedRegex("\"CellRef\":\\s*\"((?:[^\"\\\\]|\\\\.)*)\"")] private static partial Regex CellRef();

    /// <summary>The layouts and wires of every cell a drawing holds, at any depth; circuitRF's own generated cells, which nobody edits, left out.</summary>
    internal static IReadOnlyList<string> Under(string drawing)
    {
        var (seen, found) = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new List<string>());
        void Read(string file)
        {
            foreach (Match m in CellRef().Matches(File.ReadAllText(file)))
            {
                string cell = Path.GetFullPath(JsonNode.Parse($"\"{m.Groups[1].Value}\"")!.GetValue<string>(), Path.GetDirectoryName(file)!), layout = Path.Combine(cell, "layout");
                if (cell.Contains(".generated-cells", StringComparison.Ordinal) || !seen.Add(cell) || !Directory.Exists(layout)) continue;
                foreach (string f in Directory.EnumerateFiles(layout).Where(f => Path.GetExtension(f) is ".clay" or ".wBond" or ".cbond").Order(StringComparer.Ordinal))
                {
                    found.Add(f);
                    if (Path.GetExtension(f) == ".clay") Read(f);
                }
            }
        }
        if (File.Exists(drawing)) Read(drawing);
        return found;
    }

    [GeneratedRegex("\\s*\"(?:Start|End)Landing(?:Nm)?\":\\s*(?:\"[^\"]*\"|[0-9]+|null),")] private static partial Regex Landing();

    /// <summary>What a drawing adds to a key: its bytes, less what a wire array says it lands on. That is for the circuit's wire model; a solve sees the metal itself.</summary>
    /// <param name="then">As keys were made before unused cells were left out of them.</param>
    internal static string Geometry(string file, bool then = false) => Geometry(file, File.ReadAllBytes(file), then);

    internal static string Geometry(string file, byte[] bytes, bool then = false)
    {
        if (Versions.Renamed) bytes = Encoding.UTF8.GetBytes(Versions.Plainly(Encoding.UTF8.GetString(bytes)));
        return Hashed(file, then || Path.GetExtension(file) != ".clay" ? bytes : Encoding.UTF8.GetBytes(Used(Encoding.UTF8.GetString(bytes))));
    }

    /// <summary>A layout less the generated cells it keeps from earlier placings, which nothing in it uses any more: the same design placed in a new folder has none.</summary>
    internal static string Used(string layout)
    {
        JsonNode o;
        try { o = JsonNode.Parse(layout)!; } catch (System.Text.Json.JsonException) { return layout; }
        if (o["PCellSnapshots"] is not JsonObject kept) return o.ToJsonString();
        o.AsObject().Remove("PCellSnapshots");
        string rest = o.ToJsonString();
        foreach (string name in kept.Select(k => k.Key).Where(k => !rest.Contains(k, StringComparison.Ordinal)).ToList()) kept.Remove(name);
        o["PCellSnapshots"] = new JsonObject(kept.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => KeyValuePair.Create(k.Key, k.Value?.DeepClone())));
        return o.ToJsonString();
    }

    /// <summary>A geometry's key, with the one it had before unused cells were left out behind it, so a result kept under that one stays valid.</summary>
    private static string Both(Func<bool, string> key) => key(false) + "|" + key(true);

    private static string Hashed(string file, byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(Path.GetExtension(file) == ".wBond" && Encoding.UTF8.GetString(bytes) is var text && Landing().IsMatch(text) ? Encoding.UTF8.GetBytes(Landing().Replace(text, "")) : bytes));

    /// <summary>Every file a block's solve reads.</summary>
    private static IReadOnlyList<string> StandsOn(string folder, EmBlock b, string product)
        => [.. Drawings(folder, b, product).Concat(Under(Path.Combine(folder, ViewOf(b)))).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The cells further down than <see cref="Drawings"/> looks, as the second part of a key: a line changed inside the package is another geometry too.</summary>
    private static string Deeper(string folder, EmBlock b, string product, bool then)
    {
        var near = Drawings(folder, b, product).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var text = new StringBuilder();
        foreach (string f in Under(Path.Combine(folder, ViewOf(b))).Where(f => !near.Contains(Path.GetFullPath(f))))
            text.Append(Versions.Plainly(Path.GetFileName(f))).Append(Geometry(f, then));
        return "+" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>Whether a result is of the geometry <paramref name="key"/>. One kept before keys had their second part goes by the first.</summary>
    internal static bool Is(JsonObject one, string key)
        => (string?)one["key"] is { } was && was.Split('|') is var had && key.Split('|').Any(k => had.Contains(k) || !was.Contains('+') && was == k.Split('+')[0]);

    /// <summary>The cells of a block changed by hand since Place, which writes a cell's netlist with its drawings: a drawing newer than the last netlist was changed after it.</summary>
    internal static string[] Edited(string folder, EmBlock b, string product) => [.. EditedFiles(folder, b, product).Select(CellOf).Distinct()];

    private static string[] EditedFiles(string folder, EmBlock b, string product)
    {
        var netlists = Directory.EnumerateDirectories(folder).Select(d => Path.Combine(d, "schematic", Path.GetFileName(d) + ".cnl")).Where(File.Exists).Select(File.GetLastWriteTimeUtc).ToList();
        if (netlists.Count == 0) return [];
        var placed = netlists.Max() + TimeSpan.FromSeconds(5);
        return [.. StandsOn(folder, b, product).Where(f => File.GetLastWriteTimeUtc(f) > placed)];
    }

    /// <summary>The cells on 3D results in a placed design's folder that this Place does not write: they stand on another design's solves and values, and still simulate.</summary>
    internal static string[] Left3d(string folder, IEnumerable<string> written) => !Directory.Exists(folder) ? [] :
        [.. Directory.EnumerateDirectories(folder).Select(d => Path.GetFileName(d)!).Where(c => On3d().IsMatch(c)).Except(written).Order(StringComparer.Ordinal)];

    [GeneratedRegex("_em(amp|_.*)?$")] private static partial Regex On3d();

    // what a setup says of how it is solved. Everything else in it stands for something in the drawing: ports, boundaries, wires, films left out
    private static readonly string[] HowSolved = ["Frequency", "Mesh", "MeshFrequencyGHz", "DispersionCorrection", "Solver3D", "Palace", "OpenEms", "EMerge"];

    /// <summary>A 3D view without its mesh, solver and sweep settings and its look: two that agree are of the same metal, ports, wires and materials.</summary>
    internal static string Shape(string view)
    {
        var o = (JsonObject)JsonNode.Parse(Versions.Plainly(File.ReadAllText(view)))!;
        o.Remove("Look");
        foreach (var s in (o["Setups"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (string k in HowSolved) s.Remove(k);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(o.ToJsonString())))[..16];
    }

    /// <summary>The <see cref="Shape"/> of every view as Place left it, kept when a solve is asked for: a mesh is made coarser by hand after a run was too large, and by then this is known. True when there was something new to keep.</summary>
    private static bool KeepShapes(string folder, string product, IReadOnlyList<EmBlock> blocks, JsonNode? state, JsonObject em)
    {
        bool kept = false;
        foreach (var b in blocks)
        {
            string view = Path.Combine(folder, ViewOf(b));
            if (EditedFiles(folder, b, product).Contains(Path.GetFullPath(view), StringComparer.OrdinalIgnoreCase)) continue;
            string now = Shape(view) + "|" + (string?)state?["p12"]?["drawn"]?[b.Cell];
            var shapes = em["shapes"] as JsonObject ?? new JsonObject();
            em["shapes"] = shapes;
            kept |= (string?)shapes[b.Cell] != now;
            shapes[b.Cell] = now;
        }
        return kept;
    }

    /// <summary>Whether all that was changed by hand in a block since Place is how its view is solved.</summary>
    internal static bool OnlyMesh(string folder, EmBlock b, string product, JsonNode? state)
    {
        string view = Path.GetFullPath(Path.Combine(folder, ViewOf(b)));
        return EditedFiles(folder, b, product) is [var one] && one.Equals(view, StringComparison.OrdinalIgnoreCase)
            && (string?)state?["em3d"]?["shapes"]?[b.Cell] == Shape(view) + "|" + (string?)state?["p12"]?["drawn"]?[b.Cell];
    }

    /// <summary>Why a solved design cannot be rematched: its drawings were changed by hand, which the design does not hold and Place would write over; null when they were not. Another mesh, solver or sweep moves no metal.</summary>
    internal static string? ByHand(Inputs inp, JsonNode? state)
    {
        if (Folder(state) is not { } folder) return null;
        string name = CircuitStep.Name(inp), product = name + "_pkg";
        string[] cells = [.. Blocks(inp, name).Where(b => File.Exists(Path.Combine(folder, ViewOf(b))) && !OnlyMesh(folder, b, product, state)).SelectMany(b => Edited(folder, b, product)).Distinct()];
        return cells.Length == 0 ? null : $"{string.Join(", ", cells)} edited after Place: Rematch works on the design as placed. Place and Run 3D EM first.";
    }

    /// <summary>The cell a view's file belongs to: cell/layout/file.</summary>
    private static string CellOf(string file) => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file)))!;

    /// <summary>Those of <paramref name="files"/> open with changes not yet saved.</summary>
    private static string[] Unsaved(JsonObject reply, IEnumerable<string> files)
        => [.. (reply["files"] as JsonArray ?? []).Select(f => (string?)f).OfType<string>().Select(Path.GetFullPath).Intersect(files, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Before a solve: drawings with changes not yet saved are asked about, since the solver reads files. False when the user would rather not.</summary>
    private static bool Ready(JsonNode? id, string folder, string product, IReadOnlyList<EmBlock> blocks, JsonArray messages)
    {
        string[] files = [.. blocks.SelectMany(b => StandsOn(folder, b, product)).Distinct(StringComparer.OrdinalIgnoreCase)];
        var reply = Designer.Host!(id, new JsonObject { ["call"] = "unsaved", ["ask"] = new JsonArray([.. files.Select(f => (JsonNode)f)]) });
        string open = string.Join(", ", Unsaved(reply, files).Select(Path.GetFileName));
        if (reply["go"] is { } go ? !(bool)go : open.Length > 0) { messages.Add(Designer.Msg("info", $"Not solved: {open} not saved.")); return false; }
        if (open.Length > 0) messages.Add(Designer.Msg("warning", $"3D EM reads {open} as last saved, without the edits not saved."));
        foreach (var b in blocks)
            if (Edited(folder, b, product) is { Length: > 0 } cells) messages.Add(Designer.Msg("info", $"{b.Title}: {string.Join(", ", cells)} edited after Place, solved as edited."));
        return true;
    }

    /// <summary>The ports a view has: its own, and the parts its setup makes a port of.</summary>
    internal static IReadOnlyCollection<string> PortsOf(string view)
    {
        var o = JsonNode.Parse(File.ReadAllText(view))!;
        return [.. (o["Ports"] as JsonArray ?? []).Select(p => (string?)p!["Name"]).Concat((o["Setups"] as JsonArray ?? []).SelectMany(s => s!["ComponentPorts"] as JsonArray ?? []).Select(p => (string?)p)).OfType<string>()];
    }
}

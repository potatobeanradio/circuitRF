// What a solve stands on: the placed 3D view as it is in the workspace, with every layout and wire file under it, changed by hand or not.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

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
    internal static string Geometry(string file) => Geometry(file, File.ReadAllBytes(file));

    internal static string Geometry(string file, byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(Path.GetExtension(file) == ".wBond" && Encoding.UTF8.GetString(bytes) is var text && Landing().IsMatch(text) ? Encoding.UTF8.GetBytes(Landing().Replace(text, "")) : bytes));

    /// <summary>Every file a block's solve reads.</summary>
    private static IReadOnlyList<string> StandsOn(string folder, EmBlock b, string product)
        => [.. Drawings(folder, b, product).Concat(Under(Path.Combine(folder, ViewOf(b)))).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The cells further down than <see cref="Drawings"/> looks, as the second part of a key: a line changed inside the package is another geometry too.</summary>
    private static string Deeper(string folder, EmBlock b, string product)
    {
        var near = Drawings(folder, b, product).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var text = new StringBuilder();
        foreach (string f in Under(Path.Combine(folder, ViewOf(b))).Where(f => !near.Contains(Path.GetFullPath(f))))
            text.Append(Path.GetFileName(f)).Append(Geometry(f));
        return "+" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>Whether a result is of the geometry <paramref name="key"/>. One kept before keys had their second part goes by the first.</summary>
    internal static bool Is(JsonObject one, string key) => (string?)one["key"] is { } was && (was == key || !was.Contains('+') && was == key.Split('+')[0]);

    /// <summary>The cells of a block changed by hand since Place, which writes a cell's netlist with its drawings: a drawing newer than the last netlist was changed after it.</summary>
    internal static string[] Edited(string folder, EmBlock b, string product)
    {
        var netlists = Directory.EnumerateDirectories(folder).Select(d => Path.Combine(d, "schematic", Path.GetFileName(d) + ".cnl")).Where(File.Exists).Select(File.GetLastWriteTimeUtc).ToList();
        if (netlists.Count == 0) return [];
        var placed = netlists.Max() + TimeSpan.FromSeconds(5);
        return [.. StandsOn(folder, b, product).Where(f => File.GetLastWriteTimeUtc(f) > placed).Select(CellOf).Distinct()];
    }

    /// <summary>Why a solved design cannot be rematched: its drawings were changed by hand, which the design does not hold and Place would write over; null when they were not.</summary>
    internal static string? ByHand(Inputs inp, JsonNode? state)
    {
        if (Folder(state) is not { } folder) return null;
        string name = CircuitStep.Name(inp);
        string[] cells = [.. Blocks(inp, name).Where(b => File.Exists(Path.Combine(folder, ViewOf(b)))).SelectMany(b => Edited(folder, b, name + "_pkg")).Distinct()];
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

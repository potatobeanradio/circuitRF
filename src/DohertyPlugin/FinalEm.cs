// Two stages of 3D EM: the quick solve with the wires picked for it, for the rounds of tuning, and the final one with every wire bond as drawn. Only the
// block that holds the wires has two; both are kept, each for the geometry it was solved from.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static partial class EmStep
{
    /// <summary>What the final solve's view, and so its result, is called after the block's own.</summary>
    private const string Drawn3d = "_drawn";

    /// <summary>The final solve's view: the placed one with its wire bonds as drawn, written beside it when it is solved.</summary>
    private static string FinalOf(EmBlock b) => Path.Combine(b.Cell, "3d", b.Cell + Drawn3d + ".c3d");

    /// <summary>A view with its wire bonds as drawn in every setup.</summary>
    internal static string AsDrawn(string view)
    {
        var o = JsonNode.Parse(view)!;
        foreach (var s in (o["Setups"] as JsonArray ?? []).OfType<JsonObject>()) EmBlocks.Drawn(s);      // as drawn is what a setup without BondWires has
        return o.ToJsonString();
    }

    /// <summary>The geometry of a block's final solve as one key: the placed drawings without what the quick solve makes of the wires, so another choice for the quick one leaves the final valid.</summary>
    private static string FinalKey(string folder, EmBlock block, string product) => Both(then => FinalKey(Drawings(folder, block, product).Select(f => (Path.GetFileName(f), File.ReadAllBytes(f))), then) + Deeper(folder, block, product, then));

    internal static string FinalKey(IEnumerable<(string Name, byte[] Text)> drawings, bool then = false)
    {
        var text = new StringBuilder();
        foreach (var (name, bytes) in drawings)
            text.Append(Versions.Plainly(name)).Append(Geometry(name, Path.GetExtension(name) == ".c3d" ? Encoding.UTF8.GetBytes(AsDrawn(Encoding.UTF8.GetString(bytes))) : bytes, then));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>A block's final solve, where there is one of the geometry as it stands.</summary>
    private static JsonObject? Final(JsonNode? state, string folder, EmBlock b, string product)
        => HasWires(b) && state?["em3d"]?["drawn"]?[b.Part] is JsonObject one && Own(one, Path.Combine(Designer.Workspace!, (string)one["file"]!)) && Is(one, FinalKey(folder, b, product)) ? one : null;

    /// <summary>The quick solves of the design as it stands, whether or not there is a final one; null where they are not all there.</summary>
    internal static Dictionary<string, (string File, IReadOnlyList<string> Ports)>? Quick(Inputs inp, JsonNode? state, Func<string, string> path) => Solved(inp, state, path, quick: true);

    /// <summary>What a press solves: the quick solves, or the final one of the block with the wires. With As drawn picked they are one and the same.</summary>
    private static bool SolveAll(Inputs inp, JsonNode? id, string folder, string product, IReadOnlyList<EmBlock> blocks, JsonObject em, bool final, double share, JsonArray messages, JsonObject? set = null)
        => (final || Solve(inp, id, folder, product, blocks, (JsonObject)em["blocks"]!, share, messages, em["drawn"], set))
           && (!final && Wires(inp) != "Round" || SolveFinal(inp, id, folder, product, blocks, em, share, messages, set));

    /// <summary>Solves the blocks with wires as drawn, and the quick solve's boards where they are missing; false when one gave no result.</summary>
    private static bool SolveFinal(Inputs inp, JsonNode? id, string folder, string product, IReadOnlyList<EmBlock> blocks, JsonObject em, double share, JsonArray messages, JsonObject? set)
    {
        var had = (JsonObject)em["blocks"]!;
        var drawn = em["drawn"] as JsonObject ?? new JsonObject();
        if (em["drawn"] is null) em["drawn"] = drawn;
        if (!Solve(inp, id, folder, product, [.. blocks.Where(b => !HasWires(b))], had, share / 2, messages)) return false;
        foreach (var b in blocks.Where(HasWires))
        {
            string key = FinalKey(folder, b, product);
            if (drawn[b.Part] is JsonObject one && Is(one, key) && Own(one, Path.Combine(Designer.Workspace!, (string)one["file"]!))) continue;
            // a quick solve with its wires as drawn is the final one
            if (Wires(inp) == "Round" && had[b.Part] is JsonObject same && Is(same, Key(folder, b, product)) && Own(same, Path.Combine(Designer.Workspace!, (string)same["file"]!)))
            {
                var copy = (JsonObject)same.DeepClone();
                copy["key"] = key;
                drawn[b.Part] = copy;
                continue;
            }
            string view = Path.Combine(folder, FinalOf(b)), text = AsDrawn(File.ReadAllText(Path.Combine(folder, ViewOf(b))));
            string? made = File.Exists(view) && File.ReadAllText(view) == text ? Left(folder, b, product, Drawn3d) : null;
            if (made is null)
            {
                // said before it is solved: there is no count of elements until it is meshed
                if (Needs(folder, b, product, had[b.Part] as JsonObject ?? drawn[b.Part] as JsonObject) is { } gb)
                {
                    double here = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1e9;
                    // the run asks for itself once it has its mesh
                    messages.Add(Designer.Msg("info", FormattableString.Invariant($"{b.Title}, wires as drawn: about {gb:0} GB of memory, and this computer has {here:0}.")));
                }
                File.WriteAllText(view, text);
                Designer.Say($"Final 3D EM: {b.Title.ToLowerInvariant()}, wires as drawn", share / 2);
                var reply = Designer.Host!(id, new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetRelativePath(Designer.Workspace!, view).Replace('\\', '/'), ["otherwise"] = Otherwise(b) });
                if ((made = (string?)reply["touchstone"]) is null)
                {
                    if (Divided(inp, b, reply, messages, set)) return false;
                    messages.Add(Designer.Msg("error", $"{b.Title}, wires as drawn: {(string?)reply["error"] ?? "no result"}"));
                    return false;
                }
                Warnings(b, reply, messages);
            }
            drawn[b.Part] = Entry(key, made);
        }
        Hold(inp, folder, product, blocks, em);
        return true;
    }

    /// <summary>The tetrahedra a wire as drawn adds to the mesh for each diameter of its length.</summary>
    private const double PerDiameter = 7;

    /// <summary>The memory a solve with the wires as drawn should take, GB, from what the quick one took of the same block; null without one.</summary>
    private static double? Needs(string folder, EmBlock b, string product, JsonObject? quick)
    {
        if (!double.TryParse((string?)quick?["tets"], NumberStyles.Float, CultureInfo.InvariantCulture, out double tets)
            || !double.TryParse(((string?)quick!["peak"])?.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double gb)) return null;
        double along = 0;
        foreach (string f in Drawings(folder, b, product).Where(f => Path.GetExtension(f) == ".wBond"))
            foreach (var w in (JsonNode.Parse(File.ReadAllText(f))?["Arrays"] as JsonArray ?? []).SelectMany(a => a?["Wires"] as JsonArray ?? []))
            {
                double[][] at = [.. (w!["Points"] as JsonArray ?? []).Select(p => p!.AsArray().Select(x => (double)x!).ToArray())];
                along += at.Zip(at.Skip(1), (p, q) => Math.Sqrt(p.Zip(q, (x, y) => (x - y) * (x - y)).Sum())).Sum() / (double)w["DiameterNm"]!;
            }
        return Grown(gb, tets, along);
    }

    /// <summary>A solve's memory with wires <paramref name="along"/> of their diameters long in all put into its mesh: it goes with the elements.</summary>
    internal static double Grown(double gb, double tets, double along) => gb * (1 + PerDiameter * along / tets);

    // ── what the final solve has beside the quick one, kept for the next round ──

    /// <summary>What a held difference is of: the ports and the wires there were. Longer loops keep it, other wires do not.</summary>
    private static string HeldFor(Inputs inp, IEnumerable<string> ports)
        => string.Join(' ', ports) + "|" + inp.Package + "|" + string.Join('|', inp.Wires.Where(w => w.Count > 0).Select(w => FormattableString.Invariant($"{w.Array} {w.Count} {w.Mil:G4}")));

    /// <summary>Notes the two solves of one geometry; their files are copied, since the next round's solves take their names.</summary>
    private static void Hold(Inputs inp, string folder, string product, IReadOnlyList<EmBlock> blocks, JsonObject em)
    {
        if (blocks.FirstOrDefault(HasWires) is not { } b || Wires(inp) == "Round") return;
        string Full(JsonNode one) => Path.Combine(Designer.Workspace!, (string)one["file"]!);
        if (em["blocks"]![b.Part] is not JsonObject quick || !Is(quick, Key(folder, b, product)) || !Own(quick, Full(quick)) || em["drawn"]![b.Part] is not JsonObject final) return;
        var ports = EmBlocks.Ports(File.ReadLines(Full(quick)));
        if (!ports.SequenceEqual(EmBlocks.Ports(File.ReadLines(Full(final))))) return;
        string to = Path.Combine(Designer.Workspace!, "results", $"{b.Cell} quick less drawn.s{ports.Count}p");
        var beside = EmBlocks.Less(File.ReadLines(Full(quick)), File.ReadLines(Full(final)));
        if (beside is null) return;
        File.WriteAllText(to, beside);
        em["held"] = new JsonObject { ["file"] = Path.GetRelativePath(Designer.Workspace!, to).Replace('\\', '/'), ["for"] = HeldFor(inp, ports), ["wires"] = Wires(inp) };
    }

    /// <summary>The package's solve for a rematch: the final one as it is; a quick one with what the last final had beside its quick one in parallel, as long as the wires are the same but for their loops.</summary>
    private static (string File, IReadOnlyList<string> Ports) Truest(Inputs inp, JsonNode? state, (string File, IReadOnlyList<string> Ports) solve, bool final, JsonArray messages)
    {
        if (final || state?["em3d"]?["held"] is not JsonObject held || (string?)held["wires"] != Wires(inp) || (string?)held["for"] != HeldFor(inp, solve.Ports)) return solve;
        string beside = Path.Combine(Designer.Workspace!, (string)held["file"]!);
        if (!File.Exists(beside) || EmBlocks.Less(File.ReadLines(solve.File), File.ReadLines(beside)) is not { } text) return solve;
        string file = Path.GetFullPath(Path.Combine(Designer.Staging!, $"doherty-em-held.s{solve.Ports.Count}p")).Replace('\\', '/');
        File.WriteAllText(file, text);
        messages.Add(Designer.Msg("info", "The package is its quick solve with what the last final solve differed by."));
        return (file, solve.Ports);
    }
}

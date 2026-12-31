// A bench as it stands in the workspace. What the Designer calls a result (the report, DPD, average power, the 3D EM table) is run from the placed schematic,
// the user's own edits in it, so that anyone who runs that schematic reads the same. Only a search writes netlists of its own.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

/// <param name="Cell">The bench's cell.</param>
/// <param name="Cnl">Its netlist, sub-cells included, written as the Designer writes one, with full file names.</param>
/// <param name="Edited">The cells changed after Place, those open with changes not yet saved too; empty for none.</param>
/// <param name="Saved">Whether every one of them is saved.</param>
/// <param name="Signal">Whether the signal and the correction asked for on the page took the place of the bench's own, chosen after Place.</param>
internal sealed partial record PlacedBench(string Cell, string Cnl, string[] Edited, bool Saved = true, bool Signal = false)
{
    /// <summary>What a reader is told of a bench changed by hand; null for one as Place wrote it.</summary>
    public string? Changed => Edited.Length == 0 ? null : $"{string.Join(", ", Edited)} edited after Place{(Saved ? "" : ", not saved")}";

    /// <summary>The folder the design is placed in, or null.</summary>
    internal static string? Folder(JsonNode? state) => (string?)state?["p12"]?["folder"] is { Length: > 0 } f && Designer.Workspace is { } w ? Path.Combine(w, f) : null;

    /// <summary>A placed bench, or in a few words what to press for it.</summary>
    /// <param name="now">The bench on equations as Place would write it now: another design is refused, so that a result is of the design on the page. Its signal and correction, if they
    /// were chosen after Place, are what is run, unless the bench was changed by hand.</param>
    /// <param name="on">The solves its S-parameter blocks have to read.</param>
    internal static (PlacedBench? Bench, string? Why) Read(JsonNode? id, JsonNode? state, string cell, string now, EmStep.Solves? on = null)
    {
        if (Folder(state) is not { } folder || !Directory.Exists(Path.Combine(folder, cell))) return (null, $"Press Place: {cell} is not in the workspace.");
        string netlist = Path.Combine(folder, cell, "schematic", cell + ".cnl");
        string placed = File.Exists(netlist) ? File.ReadAllText(netlist) : "";
        if (on is null && placed.Length > 0 && CircuitStep.DesignOf(placed) != CircuitStep.DesignOf(now)) return (null, "The design has changed: press Place.");
        var reply = Designer.Host!(id, new JsonObject { ["call"] = "schematic", ["path"] = Path.GetRelativePath(Designer.Workspace!, Path.Combine(folder, cell)).Replace('\\', '/') });
        if ((string?)reply["error"] is { } err) return (null, $"{cell}: {err}");
        string staged = (string)reply["cnl"]!;
        string cnl = Tidy(File.ReadAllText(Path.IsPathRooted(staged) ? staged : Path.Combine(Designer.Staging!, staged)), (string?)reply["base"] ?? Designer.Workspace!);
        if (on is not null && !Solved(cnl).SetEquals(on.Files.Select(f => Path.GetFullPath(f.File)))) return (null, $"Press Place: {cell} is not on the latest 3D EM result.");
        // a 3D bench is written only while its solves stand, so one from before the last change can lie beside them
        if (on is not null && placed.Length > 0 && CircuitStep.DesignOf(AsDesigned(placed)) != CircuitStep.DesignOf(on.All(now))) return (null, $"Press Place: {cell} is of an earlier design.");
        var open = Open(id);
        string[] parts = [.. Cells(cnl).Prepend(cell).Distinct()], edited = [.. parts.Where(c => IsEdited(folder, c, open))];
        bool signal = false;
        if (!edited.Contains(cell) && placed.Length > 0) (cnl, signal) = Asked(cnl, placed, now);
        return (new(cell, on is null ? cnl : AsDesigned(cnl), edited, !parts.Any(c => open.Contains(Path.GetFullPath(Path.Combine(folder, c, "schematic", c + ".csch")))), signal), null);
    }

    /// <summary>A bench on 3D EM with its amplifier's cells under the names they have on equations: what adds probes and cuts finds them by those.</summary>
    internal static string AsDesigned(string cnl)
    {
        string[] made = [.. Cells(cnl)];
        foreach (string em in made.Where(c => c.EndsWith("_em", StringComparison.Ordinal) || c.EndsWith("_emamp", StringComparison.Ordinal)))
        {
            // a module's cells and a package's keep their name before _em; a board's is the design's
            string stem = em[..em.LastIndexOf("_em", StringComparison.Ordinal)], amp = em.EndsWith("amp", StringComparison.Ordinal) ? "amp" : "";
            bool board = made.Contains(stem + "_pkg_em");
            cnl = Regex.Replace(cnl, $@"(?m)^(define |end |[ \t]*){Regex.Escape(em)}(?=[ :]|$)", $"$1{stem}{(board ? "_board" : "")}{amp}");
        }
        return cnl;
    }

    /// <summary>The signal and what the DPD analysis is asked, by the first word of each line.</summary>
    private static Dictionary<string, string> Signal1(string cnl) => cnl.Split('\n').Select(l => l.TrimEnd()).Where(l => Regex.IsMatch(l, "^(MOD_Source:|analysis (ENV1|DPD1) )"))
        .ToDictionary(l => string.Join(' ', l.Split(' ').Take(l[0] == 'a' ? 2 : 1)));

    /// <summary>A bench asked what the page asks now, where that is not what it was asked when it was placed.</summary>
    internal static (string Cnl, bool Signal) Asked(string cnl, string placed, string now)
    {
        var (was, wanted) = (Signal1(placed), Signal1(now));
        var changed = wanted.Where(w => was.TryGetValue(w.Key, out string? old) && old != w.Value).ToList();
        foreach (var (key, line) in changed) cnl = Regex.Replace(cnl, $"(?m)^{Regex.Escape(key)} .*$", line.Replace("$", "$$"));
        return (cnl, changed.Count > 0);
    }

    /// <summary>The files open with changes not yet saved.</summary>
    private static HashSet<string> Open(JsonNode? id) =>
        (Designer.Host!(id, new JsonObject { ["call"] = "unsaved" })["files"] as JsonArray ?? []).Select(f => (string?)f).OfType<string>().Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The placed schematics changed by hand, for the page: from the files' times and the open tabs alone, nothing is read.</summary>
    internal static (string[] Cells, bool Saved)? Touched(JsonNode? id, JsonNode? state)
    {
        if (Designer.Host is null || Folder(state) is not { } folder || !Directory.Exists(folder)) return null;
        var open = Open(id);
        string[] cells = [.. Directory.GetDirectories(folder).Select(d => Path.GetFileName(d)!).Where(c => IsEdited(folder, c, open)).Order(StringComparer.Ordinal)];
        return cells.Length == 0 ? null : (cells, !cells.Any(c => open.Contains(Path.GetFullPath(Path.Combine(folder, c, "schematic", c + ".csch")))));
    }

    /// <summary>Place writes both views of a cell at once, so a schematic newer than its netlist was changed since; so was one with edits not yet saved.</summary>
    private static bool IsEdited(string folder, string cell, HashSet<string> open)
    {
        string one = Path.Combine(folder, cell, "schematic", cell);
        return File.Exists(one + ".csch") && (open.Contains(Path.GetFullPath(one + ".csch"))
            || File.Exists(one + ".cnl") && File.GetLastWriteTimeUtc(one + ".csch") - File.GetLastWriteTimeUtc(one + ".cnl") > TimeSpan.FromSeconds(5));
    }

    private static IEnumerable<string> Cells(string cnl) => Regex.Matches(cnl, @"(?m)^define (\w+) \(").Select(m => m.Groups[1].Value);

    /// <summary>The S-parameter files a netlist reads.</summary>
    private static HashSet<string> Solved(string cnl) =>
        Regex.Matches(cnl, "File=\"([^\"]+\\.s\\d+p)\"", RegexOptions.IgnoreCase).Select(m => Path.GetFullPath(m.Groups[1].Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex("\"[^\"]*\"|(?<=\\S)[ \\t]{2,}")] private static partial Regex Spaces();
    [GeneratedRegex(@"^(\s*)(\w+) = ")] private static partial Regex Value();
    [GeneratedRegex("(?<=\\bFile=\"|^technology \")[^\"]+")] private static partial Regex Named();

    /// <summary>An extracted netlist in the Designer's own spelling, which is what adds the measurements to it: one space between fields, no space round a value's =, and file names that
    /// do not depend on where the netlist lies.</summary>
    internal static string Tidy(string cnl, string from) => string.Join('\n', cnl.Replace("\r", "").Split('\n').Select(l =>
    {
        l = Value().Replace(Spaces().Replace(l.TrimEnd(), m => m.Value[0] == '"' ? m.Value : " "), "$1$2=");
        return Named().Replace(l, m => Path.GetFullPath(m.Value, from).Replace('\\', '/'));
    }));
}

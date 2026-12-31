// What each 3D EM solve was, read from the files it left: the result's header, the run's record (.cemr) and the problem beside it. What a file does not
// say stays empty.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Plugin;

/// <param name="MeshAt">The frequency the elements are sized at, GHz.</param>
/// <param name="Edge">The smallest elements at metal of the finest mesh, m, and round the wires where they have their own.</param>
/// <param name="Coarser">How many times as coarse the other mesh was that S is extrapolated from; null for one mesh.</param>
/// <param name="Wires">What was solved for the wire bonds; empty for a block with none.</param>
/// <param name="Sigma">The largest singular value of S at any frequency: over 1 the block would make power.</param>
internal sealed partial record EmSolves(string Title, string Solver, string Tets, string Unknowns, int? Ports, double? MeshAt, (double? Metal, double? Wires) Edge, double? Coarser, (double Low, double High)? Sweep, string Points,
    string Wall, string Peak, double? Sigma, string Wires, string On)
{
    [GeneratedRegex(@"3D mesh: (?:.*?, )?(\d+) (?:tetrahedra|finally)")] private static partial Regex Mesh();
    [GeneratedRegex(@"sized at ([\d.]+) GHz")] private static partial Regex Sized();
    [GeneratedRegex(@"this mesh and one ([\d.]+) times as coarse")] private static partial Regex Two();
    [GeneratedRegex(@"\b(\d+) unknowns")] private static partial Regex Count();
    [GeneratedRegex(@"\b(\d+) frequency sample")] private static partial Regex Samples();
    [GeneratedRegex(@"run cost: wall ([\d.]+ \w+)")] private static partial Regex Time();
    [GeneratedRegex(@"peak memory ([\d.]+ [GM]B)")] private static partial Regex Memory();
    [GeneratedRegex(@"EM model: (.+)$")] private static partial Regex Model();
    [GeneratedRegex(@"EM written: (\d{4}-\d\d-\d\d \d\d:\d\d(?::\d\d)?Z)")] private static partial Regex Written();
    [GeneratedRegex(@"\.s(\d+)p$", RegexOptions.IgnoreCase)] private static partial Regex PortCount();

    public static EmSolves Read(string title, string file)
    {
        string[] head = [.. File.ReadLines(file).TakeWhile(l => l.StartsWith('!'))];
        string Of(Regex r) => head.Select(l => r.Match(l)).FirstOrDefault(m => m.Success) is { } m ? m.Groups[1].Value.Trim() : "";
        double? Number(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
        string stem = PortCount().Replace(file, "");
        JsonNode? Json(string path)
        {
            // one from another run than the result is not its
            try { return File.Exists(path) && File.GetLastWriteTimeUtc(path) <= File.GetLastWriteTimeUtc(file).AddMinutes(1) ? JsonNode.Parse(File.ReadAllText(path)) : null; }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
        }
        var problem = Json(Path.Combine(stem, "problem.json"));
        double[] round = [.. (problem?["meshRegions"] as JsonArray ?? []).Select(r => (double?)r?["sizeM"]).OfType<double>()];
        int? ports = PortCount().Match(file) is { Success: true } n ? int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        var (sweep, sigma) = ports is { } k ? Data(File.ReadLines(file), k) : (null, null);
        return new(title, Of(Model()), Of(Mesh()), Of(Count()), ports, Number(Of(Sized())), ((double?)problem?["settings"]?["edgeSizeM"], round.Length > 0 ? round.Min() : null), Number(Of(Two())), sweep, Of(Samples()),
            Of(Time()), Of(Memory()), sigma, WiresUsed(file),
            DateTimeOffset.TryParse(Of(Written()), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "");
    }

    /// <summary>What was solved for the wire bonds, by the name it has in the panel: the setup's pick, or what its solver takes in place of it. Empty where the run left no record.</summary>
    internal static string WiresUsed(string file)
    {
        string record = PortCount().Replace(file, "") + ".cemr";
        try
        {
            if (!File.Exists(record) || JsonNode.Parse(File.ReadAllText(record))?["Setup"] is not JsonObject setup) return "";
            string solver = (string?)setup["Solver3D"] ?? "";
            bool emerge = solver.Contains("Emerge", StringComparison.OrdinalIgnoreCase), palace = solver.Contains("Palace", StringComparison.OrdinalIgnoreCase);
            string ribbon = (string?)setup["BondWires"] switch { "Row" when emerge => "Ribbon per array", "Row" or "Ribbon" when emerge || palace => "Ribbon per wire", _ => "" };
            if (ribbon.Length == 0) return "As drawn";
            // a loop no ribbon can be stays as drawn, whatever was asked for
            string problem = Path.Combine(PortCount().Replace(file, ""), "problem.json");
            int Wires(string kind) => File.Exists(problem) && JsonNode.Parse(File.ReadAllText(problem))?[kind] is JsonArray all
                ? all.Count(x => (string?)x?["name"] is { } n && ("/" + n).Contains("/wire/", StringComparison.Ordinal) && !n.Contains("/ball/", StringComparison.Ordinal)) : 0;
            int drawn = Wires("solids");
            return drawn == 0 ? ribbon : Wires("sheets") == 0 ? "As drawn" : $"{ribbon}, {drawn} as drawn";
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The first and last frequency of a Touchstone file in real and imaginary parts, and the largest singular value of any of its matrices; that is null in another format.</summary>
    internal static ((double Low, double High)? Sweep, double? Sigma) Data(IEnumerable<string> lines, int ports)
    {
        double unit = 1e9;
        bool ri = false;
        var v = new List<double>();
        foreach (string l in lines)
        {
            string t = l.Split('!')[0].Trim();
            if (t.Length == 0) continue;
            if (t[0] == '#')
            {
                string[] o = t.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                unit = o.Contains("HZ") ? 1 : o.Contains("KHZ") ? 1e3 : o.Contains("MHZ") ? 1e6 : 1e9;
                ri = o.Contains("RI");
                continue;
            }
            foreach (string w in t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) v.Add(double.Parse(w, CultureInfo.InvariantCulture));
        }
        int row = 1 + 2 * ports * ports, rows = v.Count / row;
        if (rows == 0) return (null, null);
        double most = 0;
        for (int r = 0; ri && r < rows; r++)
        {
            // SᴴS as real symmetric of twice the size would do as well; its order (rows or columns of a two-port) does not change its singular values
            var s = new System.Numerics.Complex[ports, ports];
            for (int i = 0; i < ports; i++) for (int j = 0; j < ports; j++) s[i, j] = new(v[r * row + 1 + 2 * (i * ports + j)], v[r * row + 2 + 2 * (i * ports + j)]);
            most = Math.Max(most, Largest(s, most));
        }
        double[] f = [.. Enumerable.Range(0, rows).Select(r => v[r * row] * unit)];
        return ((f[0], f[^1]), ri ? most : null);
    }

    /// <summary>A matrix's largest singular value, or <paramref name="known"/> where it is not over that: s²I − SᴴS is positive definite above it and not below.</summary>
    private static double Largest(System.Numerics.Complex[,] s, double known)
    {
        int n = s.GetLength(0);
        var g = new System.Numerics.Complex[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
                for (int k = 0; k < n; k++) g[i, j] += System.Numerics.Complex.Conjugate(s[k, i]) * s[k, j];
        bool Above(double x)
        {
            var l = new System.Numerics.Complex[n, n];
            for (int j = 0; j < n; j++)
            {
                double d = x * x - g[j, j].Real;
                for (int k = 0; k < j; k++) d -= l[j, k].Real * l[j, k].Real + l[j, k].Imaginary * l[j, k].Imaginary;
                if (!(d > 0)) return false;
                l[j, j] = Math.Sqrt(d);
                for (int i = j + 1; i < n; i++)
                {
                    var t = -g[i, j];
                    for (int k = 0; k < j; k++) t -= l[i, k] * System.Numerics.Complex.Conjugate(l[j, k]);
                    l[i, j] = t / l[j, j].Real;
                }
            }
            return true;
        }
        if (known > 0 && Above(known)) return known;
        double low = known, high = Math.Sqrt(Enumerable.Range(0, n).Sum(i => g[i, i].Real)) * (1 + 1e-9) + 1e-12;
        while (high - low > 1e-6) { double mid = (low + high) / 2; if (Above(mid)) high = mid; else low = mid; }
        return high;
    }

    private static string F(double? v, string fmt) => v is { } x && double.IsFinite(x) ? x.ToString(fmt, CultureInfo.InvariantCulture) : "";
    private static string Thousands(string n) => long.TryParse(n, out long v) ? v.ToString("#,0", CultureInfo.InvariantCulture) : n;

    /// <summary>The columns of <see cref="Row"/>.</summary>
    public static readonly string[] Columns = ["Solve", "Solver", "Tetrahedra", "Unknowns", "Ports", "Mesh at", "At metal / wires", "Meshes", "Wires", "Sweep", "Solved at", "Time", "Memory", "Largest σ", "Solved"];

    /// <summary>One solve to a row, short enough for all of it to stand side by side.</summary>
    public string[] Row() =>
    [
        Title, Solver, Thousands(Tets), Thousands(Unknowns), F(Ports, "0"), MeshAt is null ? "" : F(MeshAt, "0.#") + " GHz", Edge.Metal is null ? "" : F(1e3 * Edge.Metal, "0.00") + (Edge.Wires is null ? "" : $" / {F(1e3 * Edge.Wires, "0.00")}") + " mm",
        Tets.Length == 0 ? "" : Coarser is null ? "1" : "2", Wires.Length == 0 && Title.EndsWith(" board", StringComparison.Ordinal) ? "none" : Wires, Sweep is { } s ? $"{F(s.Low / 1e9, "0.##")}–{F(s.High / 1e9, "0.0#")} GHz" : "", Points.Length > 0 ? Points + " freq." : "", Wall, Peak, F(Sigma, "0.0000"), On,
    ];
}

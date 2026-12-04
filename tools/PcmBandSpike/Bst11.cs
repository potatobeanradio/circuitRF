// BST-11 — overlapping band triangles where removed regions meet (brief-bst-11-band-triangulation-overlap.md).
// Release only; examples on a COPY of examples/ (PCM9_EXAMPLES), PCM9_ONLY filters.
//
//   --bst11 reach      every planar setup meshed at its own settings and at 6 across, PMS-3 on (preflight, no solve):
//                      N, band elements, edge bases, and the edge bases whose halves throw
//   --bst11 fixtures   the BST fixtures under today's band and BST-9's two-level V2, 4 and 6 across, PMS-3 on

using System.Diagnostics;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;

internal static class Bst11
{
    public static void Run(string which)
    {
        if (which == "reach") Reach(Environment.GetEnvironmentVariable("PCM9_ONLY"));
        else if (which == "fixtures") Fixtures();
        else Console.Error.WriteLine("--bst11 reach | fixtures");
    }

    /// <summary>How many edge bases the mesh has, and how many of them throw in HalfSupports (with the first message).</summary>
    internal static (int Edges, int Bad, string? First) Check(PlanarMesh m)
    {
        int edges = 0, bad = 0; string? first = null;
        foreach (var x in m.Bases)
        {
            if (x.Direction == PlanarBasisDirection.Z || !x.IsEdge) continue;
            edges++;
            try { PlanarBasisFunctions.HalfSupports(m, x); }
            catch (ArgumentException e) { bad++; first ??= $"L{x.LayerIndex} {e.Message}"; }
        }
        return (edges, bad, first);
    }

    // the worst |band − metal| / metal of any region of the current mesh, and that region's numbers (BST-11 §3)
    private static (double Rel, string Where) _worst;
    private static void ResetWorst() => _worst = (0, "");
    static Bst11()
    {
        PlanarBandMesher.DomainFixesOffForTest = Environment.GetEnvironmentVariable("BST11_OFF") == "1";
        PlanarBandMesher.AreaProbeForSpike = (layer, c, band, metal, allow) =>
        {
            // the excess over the snap allowance, as a fraction of the metal: what RegionAreaTolerance is held against
            double rel = metal > 0 ? Math.Max(0, Math.Abs(band - metal) - allow) / metal : double.PositiveInfinity;
            if (Environment.GetEnvironmentVariable("BST11_ALL") == "1") Console.WriteLine($"   L{layer} r{c}: band {band:F4} metal {metal:F4} µm², snap allows {allow:F4}, excess {rel:E2}");
            if (rel > _worst.Rel) _worst = (rel, $"L{layer} r{c} {band:F3}/{metal:F3} µm²");
        };
    }

    private static void Reach(string? only)
    {
        Console.WriteLine("| Setup | across | N | band elements | edge bases | throwing | refusal / first throw |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var (_, rel, setup, source) in Pcm9.PlanarSetups(only))
        {
            var drawn = setup.PlanarMesh;
            foreach (int across in new[] { 0, 6 })
            {
                setup.PlanarMesh = across == 0
                    ? drawn with { StackedRegions = true }
                    : drawn with { StackedRegions = true, Auto = false, MinCellsAcrossConductor = across };
                var sw = Stopwatch.StartNew();
                ResetWorst();
                EmPreflightResult pre;
                try { pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L); }
                catch (Exception ex) { Console.WriteLine($"| {rel} | {(across == 0 ? "product" : across)} | threw | | | | {ex.GetType().Name}: {ex.Message.Replace('|', '/')} |"); continue; }
                if (pre.Kind != EmAnalysisKind.Planar) break;
                string a = across == 0 ? "product" : across.ToString();
                if (pre.PlanarMesh is not { Mesh: { } m })
                {
                    Console.WriteLine($"| {rel} | {a} | refused | | | | {pre.Refusal?.Replace('|', '/')} |");
                    continue;
                }
                var (edges, bad, first) = Check(m);
                Console.WriteLine($"| {rel} | {a} | {m.Bases.Count} | {m.Cells.Count(c => c.IsBand)} | {edges} | {bad} | {first?.Replace('|', '/')} | {_worst.Rel:E2} {_worst.Where} |");
            }
            setup.PlanarMesh = drawn;
        }
    }

    private static void Fixtures()
    {
        if (Environment.GetEnvironmentVariable("BST11_SNAP") is { } want)
            PlanarBandMesher.RegionProbeForSpike = (layer, c, segs, outline, tris) =>
            {
                if ($"L{layer}r{c}" != want) return;
                string P(EmPoint p) => $"({p.X * 1e6:F4},{p.Y * 1e6:F4})";
                var have = segs.Select(q => (q.A, q.B)).ToHashSet();
                foreach (var (a, b) in outline)
                    if (!have.Contains((a, b)) && !have.Contains((b, a))) Console.WriteLine($"   raw outline piece not kept as is: {P(a)} → {P(b)}");
                foreach (var q in segs.Where(q => Math.Abs(q.A.X * 1e6 - 501) < 4 && Math.Abs(q.A.Y * 1e6 - 192) < 6)) Console.WriteLine($"   kept {P(q.A)} → {P(q.B)}");
                double area = tris.Sum(t => 0.5 * Math.Abs((t.B.X - t.A.X) * (t.C.Y - t.A.Y) - (t.B.Y - t.A.Y) * (t.C.X - t.A.X))) * 1e12;
                Console.WriteLine($"   {want}: {segs.Count} constraints, {outline.Count} outline pieces, triangles {area:F4} µm²");
            };
        string root = Path.Combine(Bst.Ws);
        foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
        {
            string cell = Path.GetFileName(dir);
            if (!File.Exists(Path.Combine(dir, "em", cell + ".cem"))) continue;
            if (Environment.GetEnvironmentVariable("BST11_ONLY") is { } o && !o.Split(',').Contains(cell)) continue;
            foreach (var cfg in new[] { "today+a4", "today+a6", "v2+a4", "v2+a6" })
            {
                try
                {
                    ResetWorst();
                    var b = Bst9.Build(Bst.Load(cell), Bst9.Parse(cfg), deembed: Environment.GetEnvironmentVariable("BST11_DEEMBED") == "1", out _);
                    var (edges, bad, first) = Check(b.Mesh);
                    if (PlanarBandMesh.Validate(b.Mesh) is { } v) first = (first is null ? "" : first + "; ") + "Validate: " + v;
                    foreach (var f in b.Report.AllFindings.Select(x => x.ToString()).Where(t => t.Contains("BST-11", StringComparison.Ordinal)))
                        Console.WriteLine("   note: " + f);
                    Console.WriteLine($"{cell} [{cfg}]: N {b.Mesh.Bases.Count}, band elements {b.Mesh.Cells.Count(c => c.IsBand)}, {edges} edge bases, {bad} throwing, area {_worst.Rel:E2} {_worst.Where}{(first is null ? "" : "  — " + first)}");
                }
                catch (Exception ex) { Console.WriteLine($"{cell} [{cfg}]: {ex.GetType().Name}: {ex.Message}"); }
            }
        }
    }
}

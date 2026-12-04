// BST-11 gate (c) — a fingerprint of every mesh the census builds: every cell's level, rectangle, ring, stack and film
// and every basis's direction, cells and edge, bit for bit. Uses only the public mesh, so the same file builds against the
// code before BST-11 and after it.
//   --bst11hash    examples (PCM9_EXAMPLES, at their own settings and at 6 across, PMS-3 on) then the BST fixtures

using System.Security.Cryptography;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;

internal static class Bst11Hash
{
    public static void Run()
    {
        foreach (var (_, rel, setup, source) in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM9_ONLY")))
        {
            var drawn = setup.PlanarMesh;
            foreach (int across in new[] { 0, 6 })
            {
                setup.PlanarMesh = across == 0 ? drawn with { StackedRegions = true }
                    : drawn with { StackedRegions = true, Auto = false, MinCellsAcrossConductor = across };
                string h;
                try
                {
                    var pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
                    if (pre.Kind != EmAnalysisKind.Planar) break;
                    h = pre.PlanarMesh is { Mesh: { } m } ? Of(m) : "refused";
                }
                catch (Exception ex) { h = ex.GetType().Name; }
                Console.WriteLine($"{rel} [{(across == 0 ? "product" : across)}] {h}");
            }
            setup.PlanarMesh = drawn;
        }
        foreach (var dir in Directory.EnumerateDirectories(Bst.Ws).OrderBy(d => d, StringComparer.Ordinal))
        {
            string cell = Path.GetFileName(dir);
            if (!File.Exists(Path.Combine(dir, "em", cell + ".cem"))) continue;
            foreach (var cfg in new[] { "today+a4", "today+a6", "v2+a4", "v2+a6" })
            {
                string h;
                try { h = Of(Bst9.Build(Bst.Load(cell), Bst9.Parse(cfg), deembed: false, out _).Mesh); }
                catch (Exception ex) { h = ex.GetType().Name; }
                Console.WriteLine($"{cell} [{cfg}] {h}");
            }
        }
    }

    private static string Of(PlanarMesh m)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        foreach (var c in m.Cells)
        {
            w.Write(c.LayerIndex); w.Write(c.XMin); w.Write(c.XMax); w.Write(c.YMin); w.Write(c.YMax); w.Write(c.Stack); w.Write(c.Film);
            if (c.Shape is { } s) { w.Write((int)s.Kind); foreach (var p in s.Ring) { w.Write(p.X); w.Write(p.Y); } }
        }
        foreach (var b in m.Bases)
        {
            w.Write((int)b.Direction); w.Write(b.CellA); w.Write(b.CellB); w.Write(b.LayerIndex);
            if (b.EdgeStart is { } e0) { w.Write(e0.X); w.Write(e0.Y); }
            if (b.EdgeEnd is { } e1) { w.Write(e1.X); w.Write(e1.Y); }
        }
        w.Flush();
        return $"N {m.Bases.Count} " + Convert.ToHexString(SHA256.HashData(ms.ToArray()))[..16];
    }
}

// PCM-5 — the production band, measured through SurfaceMesher.Mesh and EmRunService.Preflight (brief-pcm-5-rim-band-mesher.md).
//
//   --pcm5 fixtures   PCM-2's table through the mesher: every fixture, Staircase and Band, tensor and local grid
//   --pcm5 examples   every shipped planar example's EM setups, preflighted as drawn and with Boundary cells = Band
//   --pcm5 hash       G3's fresh-process half: the hash Pcm5RimBandMesherTests.G3 prints, from this process

using System.Diagnostics;
using System.Security.Cryptography;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;

internal static class Pcm5
{
    public static void Run(string which, string? only)
    {
        if (which.Contains("fixtures")) FixtureTable(only);
        if (which.Contains("examples")) Examples(only);
        if (which.Contains("hash")) Hashes();
    }

    private static PlanarProblem Problem(Fixture fx) => new(
        [new PlanarConductorLayer("Metal", fx.Rings.Select(r => new PlanarPolygon(r.Select(p => new EmPoint(p.X * 1e-6, p.Y * 1e-6)).ToList())).ToList(), 5.8e7, 4e-6)],
        fx.Slab, fx.FreqHz);

    private static void FixtureTable(string? only)
    {
        Console.WriteLine("| Fixture | Stack | N staircase (tensor / local) | N band (tensor / local) | rects / curved-row / triangles | arcs | smallest angle | largest ratio | area err | pieces | ms (band, tensor) |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var fx in Fixtures.All())
        {
            if (only is not null && !only.Split(',').Any(o => fx.Name.Contains(o, StringComparison.OrdinalIgnoreCase))) continue;
            if (fx.Rings.Count == 0) { Console.WriteLine($"| {fx.Name} | {fx.Stack} | {fx.Note} |"); continue; }
            var problem = Problem(fx);
            int Stair(bool local) => SurfaceMesher.Mesh(problem, new PlanarMeshSettings { LocalGrid = local }, PlanarEdgeReference.LocalConductorWidth).UnknownCount;
            var sw = Stopwatch.StartNew();
            var band = SurfaceMesher.Mesh(problem, new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band }, PlanarEdgeReference.LocalConductorWidth);
            double ms = sw.Elapsed.TotalMilliseconds;
            var bandLocal = SurfaceMesher.Mesh(problem, new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = true }, PlanarEdgeReference.LocalConductorWidth);
            double want = problem.Layers.Sum(l => l.Polygons.Sum(p => p.Area()));
            double err = Math.Abs(band.Mesh.Cells.Sum(c => c.Area) - want) / want;
            string valid = PlanarBandMesh.Validate(band.Mesh) is { } v ? " INVALID: " + v : "";
            Console.WriteLine($"| {fx.Name} | {fx.Stack} | {Stair(false):N0} / {Stair(true):N0} | {band.UnknownCount:N0} / {bandLocal.UnknownCount:N0} | " +
                              $"{band.BandLevels.Sum(l => l.RotatedRectangles):N0} / {band.BandLevels.Sum(l => l.CurvedRowCells):N0} / {band.BandLevels.Sum(l => l.Triangles):N0} | " +
                              $"{band.BandLevels.Sum(l => l.ArcPairs)} | {band.BandSmallestAngleDeg:0.0}° | {band.BandLargestNeighbourRatio:0.0} | {err:E1} | {Pieces(band.Mesh)} | {ms:N0}{valid} |");
        }
    }

    private static void Examples(string? only)
    {
        var cache = new TechnologyCache();
        Console.WriteLine("| Example | Setup | N as drawn | N band | band elements (rects / curved-row / triangles) | arcs | cut-backs | smallest angle | ms band |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var cem in Directory.EnumerateFiles(Path.Combine(Root(), "examples"), "*.cem", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (only is not null && !only.Split(',').Any(o => cem.Contains(o, StringComparison.OrdinalIgnoreCase))) continue;
            string ex = Path.GetRelativePath(Path.Combine(Root(), "examples"), cem);
            EmSetup setup;
            try { setup = EmSetupPersistence.LoadFromFile(cem); } catch (Exception e) { Console.WriteLine($"| {ex} | — | unreadable: {e.Message} |"); continue; }
            if (setup.Is3D || setup.IsThermal) continue;
            string? cws = Ancestor(cem);
            var res = EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, cache);
            if (res.Source is not { } source) { Console.WriteLine($"| {ex} | {setup.Name} | no layout |"); continue; }
            try
            {
                var sw0 = Stopwatch.StartNew();
                var asDrawn = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
                if (asDrawn.PlanarMesh is not { } m0) { Console.WriteLine($"| {ex} | {setup.Name} | {asDrawn.Kind} (not planar){(asDrawn.Refusal is { } r0 ? ": " + Short(r0) : "")} |"); continue; }
                // said before the band starts, so a band that runs past the cap still leaves the as-drawn figure
                Console.Error.WriteLine($"as drawn: {ex}: N {m0.UnknownCount:N0} in {sw0.Elapsed.TotalMilliseconds:N0} ms");
                var sw = Stopwatch.StartNew();
                var drawnMesh = setup.PlanarMesh;
                setup.PlanarMesh = drawnMesh with { BoundaryCells = PlanarBoundaryCells.Band };
                var band = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
                setup.PlanarMesh = drawnMesh;
                double ms = sw.Elapsed.TotalMilliseconds;
                if (band.PlanarMesh is not { } m1) { Console.WriteLine($"| {ex} | {setup.Name} | {m0.UnknownCount:N0} | refused: {Short(band.Refusal)} |"); continue; }
                bool same = m1.BandLevels.Count == 0 && m0.Mesh.Cells.SequenceEqual(m1.Mesh.Cells) && m0.Mesh.Bases.SequenceEqual(m1.Mesh.Bases);
                Console.WriteLine($"| {ex} | {setup.Name} | {m0.UnknownCount:N0} | {m1.UnknownCount:N0} | " +
                                  (m1.BandLevels.Count == 0
                                      ? (same ? "none: no oblique edge, mesh identical" : "none, but the mesh DIFFERS") + " | | | |"
                                      : $"{m1.BandLevels.Sum(l => l.RotatedRectangles):N0} / {m1.BandLevels.Sum(l => l.CurvedRowCells):N0} / {m1.BandLevels.Sum(l => l.Triangles):N0} | " +
                                        $"{m1.BandLevels.Sum(l => l.ArcPairs)} | {m1.BandCutBacks} | {m1.BandSmallestAngleDeg:0.0}° |") +
                                  $" {ms:N0} |");
            }
            catch (Exception e) { Console.WriteLine($"| {ex} | {setup.Name} | failed: {Short(e.Message)} |"); }
        }
    }

    private static string Short(string? s) => s is null ? "" : s.Length > 120 ? s[..120] + "…" : s;

    private static string? Ancestor(string path)
    {
        for (var d = Path.GetDirectoryName(path); d is not null; d = Path.GetDirectoryName(d))
            if (Directory.EnumerateFiles(d, "*.cws").FirstOrDefault() is { } c) return c;
        return null;
    }

    private static string Root()
    {
        for (var d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "circuitRF.slnx"))) return d;
        return Directory.GetCurrentDirectory();
    }

    private static int Pieces(PlanarMesh mesh)
    {
        var parent = Enumerable.Range(0, mesh.Cells.Count).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        foreach (var b in mesh.Bases) parent[Find(b.CellA)] = Find(b.CellB);
        return Enumerable.Range(0, mesh.Cells.Count).Select(Find).Distinct().Count();
    }

    // ── G3: the same hash Pcm5RimBandMesherTests prints ─────────────────────────────────────────────
    private static void Hashes()
    {
        var line = Fixtures.ZLine(72, 45, 3 * 72, 10 * 72);
        var lineProblem = new PlanarProblem([new PlanarConductorLayer("Metal", [new PlanarPolygon(line.Select(p => new EmPoint(p.X * 1e-6, p.Y * 1e-6)).ToList())], 5.8e7, 4e-6)],
                                            GroundedSlab.GaAsStarter, 20e9);
        var band = new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band };
        Console.WriteLine("line 45°: " + Hash(SurfaceMesher.Mesh(lineProblem, band, PlanarEdgeReference.LocalConductorWidth).Mesh));
    }

    private static string Hash(PlanarMesh mesh)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            foreach (var c in mesh.Cells)
            {
                w.Write(c.LayerIndex); w.Write(c.IX); w.Write(c.IY);
                if (c.Shape is { } s) { w.Write((int)s.Kind); foreach (var p in s.Ring) { w.Write(p.X); w.Write(p.Y); } }
                else { w.Write(c.XMin); w.Write(c.YMin); w.Write(c.XMax); w.Write(c.YMax); }
            }
            foreach (var b in mesh.Bases)
            {
                w.Write(b.LayerIndex); w.Write(b.CellA); w.Write(b.CellB); w.Write((int)b.Direction);
                if (b.EdgeStart is { } e0 && b.EdgeEnd is { } e1) { w.Write(e0.X); w.Write(e0.Y); w.Write(e1.X); w.Write(e1.Y); }
            }
        }
        return Convert.ToHexString(SHA256.HashData(ms.ToArray()));
    }
}

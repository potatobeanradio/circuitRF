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
        if (which.Contains("arc")) ArcWithLeads();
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
            if (Environment.GetEnvironmentVariable("PCM5_SLIVERS") is not null)
            {
                Slivers(band.Mesh);
                var L = band.BandLevels;
                Console.Error.WriteLine($"{fx.Name} {fx.Stack} under 20°: protected {L.Sum(l => l.SliversAtProtectedFace)}, input angle {L.Sum(l => l.SliversAtInputAngle)}, floor {L.Sum(l => l.SliversAtFloor)}, other {L.Sum(l => l.SliversOther)}");
            }
            if (Environment.GetEnvironmentVariable("PCM5_AREAS") is not null)
            {
                double drawnA = problem.Layers.Sum(l => l.Polygons.Sum(p => p.Area()));
                double Sum(Func<PlanarCell, bool> f) => band.Mesh.Cells.Where(f).Sum(c => c.Area) * 1e12;
                Console.Error.WriteLine($"{fx.Name} {fx.Stack}: drawn {drawnA * 1e12:F1} µm²; trapezoids {Sum(c => c.Shape?.Kind == PlanarElementKind.CurvedRowTrapezoid):F1}, " +
                    $"triangles {Sum(c => c.Shape?.Kind == PlanarElementKind.Triangle):F1}, rects {Sum(c => c.Shape?.Kind == PlanarElementKind.RotatedRectangle):F1}, grid {Sum(c => c.Shape is null):F1}");
            }
            if (Environment.GetEnvironmentVariable("PCM5_DRAW") is { } drawDir)
                Draw(band.Mesh, Path.Combine(drawDir, (fx.Name + "_" + fx.Stack).Replace(' ', '_').Replace("/", "") + ".png"),
                     problem.Layers.SelectMany(l => l.Polygons).Select(p => p.Outer));
            var bandLocal = SurfaceMesher.Mesh(problem, new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = true }, PlanarEdgeReference.LocalConductorWidth);
            double want = problem.Layers.Sum(l => l.Polygons.Sum(p => p.Area()));
            double err = Math.Abs(band.Mesh.Cells.Sum(c => c.Area) - want) / want;
            string valid = PlanarBandMesh.Validate(band.Mesh) is { } v ? " INVALID: " + v + Explain(band.Mesh, v) : "";
            Console.WriteLine($"| {fx.Name} | {fx.Stack} | {Stair(false):N0} / {Stair(true):N0} | {band.UnknownCount:N0} / {bandLocal.UnknownCount:N0} | " +
                              $"{band.BandLevels.Sum(l => l.RotatedRectangles):N0} / {band.BandLevels.Sum(l => l.CurvedRowCells):N0} / {band.BandLevels.Sum(l => l.Triangles):N0} | " +
                              $"{band.BandLevels.Sum(l => l.ArcPairs)} | {band.BandSmallestAngleDeg:0.0}° | {band.BandLargestNeighbourRatio:0.0} | {err:E1} | {Pieces(band.Mesh)} | {ms:N0}{valid} |");
        }
    }

    private static void Examples(string? only)
    {
        var cache = new TechnologyCache();
        Console.WriteLine("| Example | Setup | N as drawn | N band | band elements (rects / curved-row / triangles) | arcs | cut-backs | smallest angle | under 20° (cut / input angle / floor / other) | ms band |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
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
                if (band.PlanarMesh is { } mq && Environment.GetEnvironmentVariable("PCM5_SLIVERS") is not null)
                {
                    Slivers(mq.Mesh);
                    var L = mq.BandLevels;
                    Console.Error.WriteLine($"left: protected {L.Sum(l => l.LeftProtected)}, short {L.Sum(l => l.LeftShort)}, outside {L.Sum(l => l.LeftOutside)}; declined by floor {L.Sum(l => l.DeclinedByFloor)}; under 20°: protected {L.Sum(l => l.SliversAtProtectedFace)}, input angle {L.Sum(l => l.SliversAtInputAngle)}, other {L.Sum(l => l.SliversOther)}");
                }
                if (band.PlanarMesh is { } md && Environment.GetEnvironmentVariable("PCM5_DRAW") is { } drawDir)
                    Draw(md.Mesh, Path.Combine(drawDir, setup.Name.Replace(' ', '_') + ".png"));
                if (band.PlanarMesh is not { } m1) { Console.WriteLine($"| {ex} | {setup.Name} | {m0.UnknownCount:N0} | refused: {Short(band.Refusal)} |"); continue; }
                bool same = m1.BandLevels.Count == 0 && m0.Mesh.Cells.SequenceEqual(m1.Mesh.Cells) && m0.Mesh.Bases.SequenceEqual(m1.Mesh.Bases);
                Console.WriteLine($"| {ex} | {setup.Name} | {m0.UnknownCount:N0} | {m1.UnknownCount:N0} | " +
                                  (m1.BandLevels.Count == 0
                                      ? (same ? "none: no oblique edge, mesh identical" : "none, but the mesh DIFFERS") + " | | | | |"
                                      : $"{m1.BandLevels.Sum(l => l.RotatedRectangles):N0} / {m1.BandLevels.Sum(l => l.CurvedRowCells):N0} / {m1.BandLevels.Sum(l => l.Triangles):N0} | " +
                                        $"{m1.BandLevels.Sum(l => l.ArcPairs)} | {m1.BandCutBacks} | {m1.BandSmallestAngleDeg:0.0}° | " +
                                        $"{m1.BandLevels.Sum(l => l.SliversAtProtectedFace)} / {m1.BandLevels.Sum(l => l.SliversAtInputAngle)} / {m1.BandLevels.Sum(l => l.SliversAtFloor)} / {m1.BandLevels.Sum(l => l.SliversOther)} |") +
                                  $" {ms:N0}{(PlanarBandMesh.Validate(m1.Mesh) is { } bad ? " INVALID: " + bad + Explain(m1.Mesh, bad) : "")} |");
            }
            catch (Exception e) { Console.WriteLine($"| {ex} | {setup.Name} | failed: {Short(e.Message)} |"); }
        }
    }

    /// <summary>The mesh as a picture: grid cells outlined grey, rotated rectangles blue, curved-row cells green,
    /// triangles red, every element outlined. PCM5_DRAW_WINDOW=x0,y0,x1,y1 (µm) zooms.</summary>
    public static void Draw(PlanarMesh mesh, string file, IEnumerable<IReadOnlyList<EmPoint>>? outline = null)
    {
        double x0 = mesh.Cells.Min(c => c.XMin), y0 = mesh.Cells.Min(c => c.YMin), x1 = mesh.Cells.Max(c => c.XMax), y1 = mesh.Cells.Max(c => c.YMax);
        if (Environment.GetEnvironmentVariable("PCM5_DRAW_WINDOW") is { } win)
        {
            var v = win.Split(',').Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture) * 1e-6).ToArray();
            (x0, y0, x1, y1) = (v[0], v[1], v[2], v[3]);
        }
        if (Environment.GetEnvironmentVariable("PCM5_DRAW_FRAC") is { } frac)
        {
            var f = frac.Split(',').Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            (x0, y0, x1, y1) = (x0 + f[0] * (x1 - x0), y0 + f[1] * (y1 - y0), x0 + f[2] * (x1 - x0), y0 + f[3] * (y1 - y0));
        }
        int W = 3000; double sc = W / (x1 - x0); int H = (int)Math.Ceiling((y1 - y0) * sc);
        H = Math.Clamp(H, 50, 6000);
        using var bmp = new SkiaSharp.SKBitmap(W, H);
        using var cv = new SkiaSharp.SKCanvas(bmp);
        cv.Clear(SkiaSharp.SKColors.White);
        SkiaSharp.SKPoint P(EmPoint p) => new((float)((p.X - x0) * sc), (float)(H - (p.Y - y0) * sc));
        using var line = new SkiaSharp.SKPaint { Style = SkiaSharp.SKPaintStyle.Stroke, StrokeWidth = 1, Color = new SkiaSharp.SKColor(0, 0, 0, 160), IsAntialias = true };
        using var fill = new SkiaSharp.SKPaint { Style = SkiaSharp.SKPaintStyle.Fill };
        foreach (var c in mesh.Cells)
        {
            var ring = c.Shape is { } sh ? sh.Ring.ToArray()
                : [new EmPoint(c.XMin, c.YMin), new EmPoint(c.XMax, c.YMin), new EmPoint(c.XMax, c.YMax), new EmPoint(c.XMin, c.YMax)];
            using var path = new SkiaSharp.SKPath();
            path.MoveTo(P(ring[0])); foreach (var q in ring.Skip(1)) path.LineTo(P(q)); path.Close();
            fill.Color = c.Shape?.Kind switch
            {
                PlanarElementKind.RotatedRectangle => new SkiaSharp.SKColor(120, 160, 255),
                PlanarElementKind.CurvedRowTrapezoid => new SkiaSharp.SKColor(120, 220, 120),
                PlanarElementKind.Triangle => new SkiaSharp.SKColor(255, 140, 140),
                _ => new SkiaSharp.SKColor(225, 225, 225),
            };
            cv.DrawPath(path, fill); cv.DrawPath(path, line);
        }
        if (outline is not null)
        {
            using var red = new SkiaSharp.SKPaint { Style = SkiaSharp.SKPaintStyle.Stroke, StrokeWidth = 3, Color = SkiaSharp.SKColors.Blue, IsAntialias = true };
            foreach (var ring in outline)
            {
                using var path = new SkiaSharp.SKPath();
                path.MoveTo(P(ring[0])); foreach (var q in ring.Skip(1)) path.LineTo(P(q)); path.Close();
                cv.DrawPath(path, red);
            }
        }
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(file); data.SaveTo(fs);
        Console.Error.WriteLine($"drew {file}");
    }

    /// <summary>Every band triangle under 20°: where, its angles and edges, and what lies across each edge.</summary>
    private static void Slivers(PlanarMesh mesh)
    {
        var across = new Dictionary<int, List<string>>();
        foreach (var b in mesh.Bases.Where(b => b.IsEdge))
        {
            foreach (var (me, other) in new[] { (b.CellA, b.CellB), (b.CellB, b.CellA) })
            {
                if (!across.TryGetValue(me, out var l)) across[me] = l = [];
                var oc = mesh.Cells[other];
                l.Add(oc.Shape?.Kind.ToString() ?? "grid");
            }
        }
        var rows = new List<(double A, string S)>();
        for (int i = 0; i < mesh.Cells.Count; i++)
        {
            var c = mesh.Cells[i];
            if (c.Shape is not { Kind: PlanarElementKind.Triangle } sh) continue;
            var r = sh.Ring;
            var ang = new double[3]; var len = new double[3];
            for (int k = 0; k < 3; k++)
            {
                var p = r[(k + 2) % 3]; var v = r[k]; var q = r[(k + 1) % 3];
                double ux = p.X - v.X, uy = p.Y - v.Y, wx = q.X - v.X, wy = q.Y - v.Y;
                ang[k] = Math.Abs(Math.Atan2(ux * wy - uy * wx, ux * wx + uy * wy)) * 180 / Math.PI;
                len[k] = Math.Sqrt(wx * wx + wy * wy) * 1e6;
            }
            if (ang.Min() >= 20) continue;
            rows.Add((ang.Min(), $"  tri {i} at ({r[0].X * 1e6:F2},{r[0].Y * 1e6:F2}) angles {string.Join("/", ang.Select(a => a.ToString("F2")))} edges {string.Join("/", len.Select(a => a.ToString("F3")))} µm; across: {string.Join(",", across.GetValueOrDefault(i) ?? [])}"));
        }
        Console.Error.WriteLine($"{rows.Count} band triangles under 20°");
        foreach (var (_, t) in rows.OrderBy(x => x.A).Take(12)) Console.Error.WriteLine(t);
    }

    /// <summary>For a conformity failure: the basis's two cells, their kinds, areas and smallest angles.</summary>
    private static string Explain(PlanarMesh mesh, string bad)
    {
        var m = System.Text.RegularExpressions.Regex.Match(bad, @"band basis (\d+)");
        if (!m.Success) return "";
        var b = mesh.Bases[int.Parse(m.Groups[1].Value)];
        string Cell(int i)
        {
            var c = mesh.Cells[i];
            if (c.Shape is not { } sh) return $"grid {c.XMax - c.XMin:E3}×{c.YMax - c.YMin:E3}";
            double minA = 180;
            var r = sh.Ring;
            for (int k = 0; k < r.Count; k++)
            {
                var p = r[(k + r.Count - 1) % r.Count]; var v = r[k]; var q = r[(k + 1) % r.Count];
                double ux = p.X - v.X, uy = p.Y - v.Y, wx = q.X - v.X, wy = q.Y - v.Y;
                minA = Math.Min(minA, Math.Abs(Math.Atan2(ux * wy - uy * wx, ux * wx + uy * wy)) * 180 / Math.PI);
            }
            return $"{sh.Kind} area {sh.Area:E3} min angle {minA:F2}°";
        }
        double len = Math.Sqrt(Math.Pow(b.EdgeEnd!.Value.X - b.EdgeStart!.Value.X, 2) + Math.Pow(b.EdgeEnd.Value.Y - b.EdgeStart.Value.Y, 2));
        return $" [A: {Cell(b.CellA)}; B: {Cell(b.CellB)}; edge {len * 1e6:F3} µm]";
    }

    private static string Short(string? s) => s is null ? "" : Environment.GetEnvironmentVariable("PCM5_LONG") is not null ? s : s.Length > 120 ? s[..120] + "…" : s;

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

    /// <summary>PCM-5's G4 fixture (the narrow arc between two leads, one cell across, no edge mesh), drawn.</summary>
    private static void ArcWithLeads()
    {
        double r = 60, w = 10, lead = 300; int n = 16;
        double ro = r + w / 2, ri = r - w / 2;
        var ring = new List<EmPoint> { new(ri, -lead), new(ro, -lead) };
        for (int i = 0; i <= n; i++) { double a = 0.5 * Math.PI * i / n; ring.Add(new(ro * Math.Cos(a), ro * Math.Sin(a))); }
        ring.Add(new(-lead, ro)); ring.Add(new(-lead, ri));
        for (int i = n; i >= 0; i--) { double a = 0.5 * Math.PI * i / n; ring.Add(new(ri * Math.Cos(a), ri * Math.Sin(a))); }
        var pts = ring.Select(p => new EmPoint(p.X * 1e-6, p.Y * 1e-6)).ToList();
        double s = 0; for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++) s += pts[j].X * pts[i].Y - pts[i].X * pts[j].Y;
        if (s < 0) pts.Reverse();
        var problem = new PlanarProblem([new PlanarConductorLayer("Metal", [new PlanarPolygon(pts)], 5.8e7, 4e-6)], GroundedSlab.GaAsStarter, 20e9);
        PlanarPort[] ports = [new PlanarPort(1, new EmPoint(r * 1e-6, -lead * 1e-6), PlanarPortSide.MinY, 50.0),
                              new PlanarPort(2, new EmPoint(-lead * 1e-6, r * 1e-6), PlanarPortSide.MinX, 50.0)];
        var coarse = new PlanarMeshSettings(Auto: false, EdgeMesh: false, MinCellsAcrossConductor: 1) { BoundaryCells = PlanarBoundaryCells.Band };
        var rep = SurfaceMesher.Mesh(problem, coarse, PlanarEdgeReference.LocalConductorWidth, ports: ports);
        Console.WriteLine($"arc with leads: N {rep.UnknownCount}, band {string.Join(",", rep.BandLevels.Select(l => $"{l.RotatedRectangles}/{l.CurvedRowCells}/{l.Triangles}"))}, cut-backs {rep.BandCutBacks}");
        if (Environment.GetEnvironmentVariable("PCM5_DRAW") is { } dir) Draw(rep.Mesh, Path.Combine(dir, "arc_with_leads.png"), [pts]);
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

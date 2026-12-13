// PCM-2 spike — a conforming rim band, meshed standalone, measured against the staircase and cut-cell meshes on the
// same fixtures. Nothing here solves. See docs/briefs/brief-pcm-2-spike-rim-band-mesh.md and Band.cs.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CircuitRF.Engine.Mom;
using SkiaSharp;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
return Spike.Run(args);

internal static class Spike
{
    private static readonly StringBuilder Md = new();
    private static void Say(string s) { Console.WriteLine(s); Md.AppendLine(s); }

    public static int Run(string[] args)
    {
        string outDir = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault() ?? ".";
        string? only = args.SkipWhile(a => a != "--only").Skip(1).FirstOrDefault();
        bool noSweep = args.Contains("--no-sweep");
        Directory.CreateDirectory(outDir);
        if (args.Contains("--illustrate")) { Illustrate.Run(outDir); return 0; }
        if (args.SkipWhile(a => a != "--pcm3").Skip(1).FirstOrDefault() is { } which) { Experiments.Run(outDir, which); return 0; }
        if (args.SkipWhile(a => a != "--pcm5").Skip(1).FirstOrDefault() is { } pcm5) { Pcm5.Run(pcm5, only); return 0; }
        if (args.SkipWhile(a => a != "--pcm6").Skip(1).FirstOrDefault() is { } pcm6) { Pcm6.Run(pcm6); return 0; }
        if (args.SkipWhile(a => a != "--pcm6b").Skip(1).FirstOrDefault() is { } pcm6b) { Pcm6b.Run(pcm6b); return 0; }
        if (args.SkipWhile(a => a != "--pcm7").Skip(1).FirstOrDefault() is { } pcm7) { Pcm7.Run(pcm7); return 0; }
        if (args.SkipWhile(a => a != "--pcm8").Skip(1).FirstOrDefault() is { } pcm8) { Pcm8.Run(pcm8); return 0; }
        if (args.SkipWhile(a => a != "--pcm9").Skip(1).FirstOrDefault() is { } pcm9) { Pcm9.Run(pcm9); return 0; }
        if (args.SkipWhile(a => a != "--pcm10").Skip(1).FirstOrDefault() is { } pcm10) { Pcm10.Run(pcm10); return 0; }
        if (args.SkipWhile(a => a != "--bst3").Skip(1).FirstOrDefault() is { } bst3) { Bst3.Run(bst3); return 0; }
        if (args.Contains("--bst11hash")) { Bst11Hash.Run(); return 0; }
        if (args.SkipWhile(a => a != "--bst11").Skip(1).FirstOrDefault() is { } bst11) { Bst11.Run(bst11); return 0; }
        if (args.SkipWhile(a => a != "--bst10").Skip(1).FirstOrDefault() is { } bst10) { Bst10.Run(bst10, args.SkipWhile(a => a != "--bst10").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst15").Skip(1).FirstOrDefault() is { } bst15) { Bst15.Run(bst15, args.SkipWhile(a => a != "--bst15").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst14").Skip(1).FirstOrDefault() is { } bst14) { Bst14.Run(bst14, args.SkipWhile(a => a != "--bst14").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst13").Skip(1).FirstOrDefault() is { } bst13) { Bst13.Run(bst13, args.SkipWhile(a => a != "--bst13").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst12").Skip(1).FirstOrDefault() is { } bst12) { Bst12.Run(bst12, args.SkipWhile(a => a != "--bst12").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst9").Skip(1).FirstOrDefault() is { } bst9) { Bst9.Run(bst9, args.SkipWhile(a => a != "--bst9").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst8").Skip(1).FirstOrDefault() is { } bst8) { Bst8.Run(bst8, args.SkipWhile(a => a != "--bst8").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst7").Skip(1).FirstOrDefault() is { } bst7) { Bst7.Run(bst7, args.SkipWhile(a => a != "--bst7").Skip(2).ToArray()); return 0; }
        if (args.SkipWhile(a => a != "--bst5").Skip(1).FirstOrDefault() is { } bst5) { Bst5.Run(bst5); return 0; }
        if (args.SkipWhile(a => a != "--bst").Skip(1).FirstOrDefault() is { } bst) { Bst.Run(bst, args.SkipWhile(a => a != "--bst").Skip(2).ToArray()); return 0; }
        if (!args.Contains("--table"))
        {
            Console.Error.WriteLine("usage: --out <dir> (--table [--only a,b] [--no-sweep] | --illustrate | --pcm3 check,lines,bend)");
            return 2;
        }

        Say("## PCM-2 spike output");
        Say("");
        Say("Tensor grid (local grid off), edge reference = local conductor width, product mesh defaults otherwise. " +
            "N is the horizontal basis count. `shape err` is the local shape error across each oblique edge: the length of " +
            "the symmetric difference between mesh and metal along the inward normal, over the local width, at five stations " +
            "per oblique edge (worst / RMS).");
        Say("");
        Say("| Fixture | Stack | oblique edges | N staircase | N cut cells | N band | N staircase, local grid | band: rot. rects / tris | stacks (wall-to-wall) | min angle | max nbr ratio (p99) | area err band | shape err staircase | shape err cut | shape err band | severed S / C / B | band s | det. |");
        Say("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");

        var notes = new List<string>();
        foreach (var fx in Fixtures.All())
        {
            if (only is not null && !only.Split(',').Any(o => fx.Name.Contains(o, StringComparison.OrdinalIgnoreCase))) continue;
            if (fx.Rings.Count == 0) { Say($"| {fx.Name} | {fx.Stack} | — | {fx.Note} |"); continue; }
            try { Row(fx, outDir, notes, Settings(PlanarBoundaryCells.Staircase), render: true); }
            catch (Exception ex) { Say($"| {fx.Name} | {fx.Stack} | FAILED: {ex.GetType().Name}: {ex.Message.Replace('|', '/')} |"); }
        }
        Say("");
        if (notes.Count > 0) { Say("Notes:"); Say(""); foreach (var n in notes) Say("- " + n); Say(""); }

        if (!noSweep)
        {
            Say("### G3 — never severed, across densities");
            Say("");
            Say("| Fixture | cells/λ | min cells across | N staircase | N band | severed staircase | severed band | band min angle |");
            Say("|---|---|---|---|---|---|---|---|");
            foreach (var fx in Fixtures.All().Where(f => f.Rings.Count > 0 &&
                         (f.Name.StartsWith("narrow arc") || (f.Stack == "GaAs" && f.Name == "MMiter"))))
                foreach (int cpl in new[] { 10, 20, 40 })
                    foreach (int mca in new[] { 1, 2, 4 })
                    {
                        var st = new PlanarMeshSettings(Auto: false, CellsPerWavelength: cpl, MinCellsAcrossConductor: mca);
                        try
                        {
                            var r = Measure(fx, st);
                            Say($"| {fx.Name} | {cpl} | {mca} | {r.NStair} | {r.NBand} | {r.SevS} | {r.SevB} | {r.MinAngle:F1}° |");
                        }
                        catch (Exception ex) { Say($"| {fx.Name} | {cpl} | {mca} | FAILED: {ex.Message.Replace('|', '/')} |"); }
                    }
            Say("");
        }

        Say($"Exact-arithmetic fallbacks in the predicates over the whole run: {Predicates.ExactFallbacks}.");
        File.WriteAllText(Path.Combine(outDir, "pcm2-report.md"), Md.ToString());
        Console.Error.WriteLine($"wrote {Path.GetFullPath(outDir)}/pcm2-report.md");
        return 0;
    }

    private static PlanarMeshSettings Settings(PlanarBoundaryCells cells) => new(BoundaryCells: cells);

    private sealed record Measured(int NStair, int NBand, bool SevS, bool SevB, double MinAngle);

    private static Measured Measure(Fixture fx, PlanarMeshSettings st)
    {
        var problem = Problem(fx);
        var stair = Mesh(problem, st with { BoundaryCells = PlanarBoundaryCells.Staircase });
        var band = BuildBand(fx, stair.Mesh, st);
        var m = Metrics(fx, stair.Mesh, band.Band, band.Result);
        return new Measured(stair.UnknownCount, m.N, Severed(fx, stair.Mesh), m.Components > OuterCount(fx), m.MinAngle);
    }

    private static void Row(Fixture fx, string outDir, List<string> notes, PlanarMeshSettings st, bool render)
    {
        var problem = Problem(fx);
        var stair = Mesh(problem, st);
        var cut = Mesh(problem, st with { BoundaryCells = PlanarBoundaryCells.Conformal });
        int nLocal;
        try { nLocal = Mesh(problem, st with { LocalGrid = true }).UnknownCount; } catch { nLocal = -1; }

        var (band, res) = BuildBand(fx, stair.Mesh, st);
        if (res.Failure is not null) notes.Add($"{fx.Name} ({fx.Stack}): band FAILED — {res.Failure}");
        var m = Metrics(fx, stair.Mesh, band, res);
        // determinism: the same band, built again
        var (_, res2) = BuildBand(fx, stair.Mesh, st);
        bool det = Hash(res) == Hash(res2);

        var (wS, rS) = ShapeError(fx, band, p => CoveredStair(stair.Mesh, p, false));
        var (wC, rC) = ShapeError(fx, band, p => CoveredStair(cut.Mesh, p, true));
        var (wB, rB) = ShapeError(fx, band, p => m.Covered(p));
        int sw = res.Stacks.Sum(s => s.Rects.Length);
        Say($"| {fx.Name} | {fx.Stack} | {res.ObliqueEdges} | {stair.UnknownCount} | {cut.UnknownCount} | {m.N} | {(nLocal < 0 ? "—" : nLocal)} | " +
            $"{sw} / {res.Tris.Count} | {res.Stacks.Count} ({res.WallToWall}) | {(res.Tris.Count > 0 ? $"{m.MinAngle:F1}°" : "—")} | " +
            $"{m.MaxRatio:F2} ({m.P99Ratio:F2}) | {m.AreaErr:E1} | {wS:P1} / {rS:P1} | {wC:P1} / {rC:P1} | {wB:P1} / {rB:P1} | " +
            $"{Yn(Severed(fx, stair.Mesh))} / {Yn(Severed(fx, cut.Mesh))} / {Yn(m.Components > OuterCount(fx))} | {res.Seconds:F2} | {(det ? "yes" : "NO")} |");
        if (res.CdtUnfixable > 0) notes.Add($"{fx.Name} ({fx.Stack}): {res.CdtUnfixable} bad triangle(s) left unrefined (circumcentre outside the band).");
        if (m.BadAngles > 0) notes.Add($"{fx.Name} ({fx.Stack}): {m.BadAngles} triangle(s) under 20°, smallest {m.MinAngle:F1}° — {m.BadWhere}.");
        if (fx.Note is not null) notes.Add($"{fx.Name} ({fx.Stack}) parameters: {fx.Note}");
        if (res.Stacks.Count > 0 && fx.Name.StartsWith("line"))
        {
            var st0 = res.Stacks[0];
            var rows = RowWidths(st0);
            notes.Add($"{fx.Name} ({fx.Stack}): stack rows across (µm) = [{string.Join(", ", rows.Select(v => v.ToString("G4")))}], {st0.Along} cuts along.");
        }
        if (fx.Name.StartsWith("line 0°"))
        {
            // the 0° line's own rows across the middle of the line, for comparison with the rotated stacks
            var g = stair.Mesh.GridY.Select(v => v * 1e6).ToArray();
            var ring = fx.Rings[0];
            double y0 = ring.Min(p => p.Y), y1 = ring.Max(p => p.Y);
            var inside = g.Where(v => v >= y0 - 1e-9 && v <= y1 + 1e-9).ToArray();
            notes.Add($"{fx.Name} ({fx.Stack}): gridline rows across (µm) = [{string.Join(", ", inside.Zip(inside.Skip(1), (a, b) => (b - a).ToString("G4")))}].");
        }
        if (render) Render(fx, stair.Mesh, band, res, Path.Combine(outDir, Slug(fx) + ".png"));
    }

    private static string Yn(bool b) => b ? "YES" : "no";

    private static List<double> RowWidths(Stack st)
    {
        var w = new List<double>();
        for (int j = 0; j < st.Rows; j++) { var r = st.Rects[j]; w.Add((r[3] - r[0]).Len); }
        return w;
    }

    // ── meshing ─────────────────────────────────────────────────────────────────────────────────────────
    internal static PlanarProblem Problem(Fixture fx)
    {
        var outers = fx.Rings.Where(r => Area(r) > 0).ToList();
        var holes = fx.Rings.Where(r => Area(r) < 0).ToList();
        var polys = new List<PlanarPolygon>();
        foreach (var o in outers)
        {
            var mine = holes.Where(h => InRing(o, h[0])).Select(h => (IReadOnlyList<EmPoint>)h.Select(M).ToList()).ToList();
            polys.Add(new PlanarPolygon(o.Select(M).ToList(), mine.Count > 0 ? mine : null));
        }
        return new PlanarProblem([new PlanarConductorLayer("Metal", polys, 5.8e7, fx.Stack == "GaAs" ? 4e-6 : 35e-6)], fx.Slab, fx.FreqHz);
    }

    private static EmPoint M(Pt p) => new(p.X * 1e-6, p.Y * 1e-6);

    internal static PlanarMeshReport Mesh(PlanarProblem p, PlanarMeshSettings st)
    {
        try { return SurfaceMesher.Mesh(p, st, PlanarEdgeReference.LocalConductorWidth); }
        catch (PlanarMeshRefusedException ex) { return ex.Report; }
    }

    internal static (Band Band, BandResult Result) BuildBand(Fixture fx, PlanarMesh mesh, PlanarMeshSettings st)
    {
        var cache = new Dictionary<(long, long), (double[], double[])>();
        var band = new Band
        {
            Rings = fx.Rings,
            Gx = mesh.GridX.Select(v => v * 1e6).ToArray(),
            Gy = mesh.GridY.Select(v => v * 1e6).ToArray(),
            CanonicalStrip = (len, w) =>
            {
                var key = ((long)Math.Round(len * 1e3), (long)Math.Round(w * 1e3));
                if (cache.TryGetValue(key, out var hit)) return hit;
                var prob = new PlanarProblem([new PlanarConductorLayer("Metal",
                    [new PlanarPolygon([new EmPoint(0, 0), new EmPoint(len * 1e-6, 0), new EmPoint(len * 1e-6, w * 1e-6), new EmPoint(0, w * 1e-6)])],
                    5.8e7, 4e-6)], fx.Slab, fx.FreqHz);
                var m = Mesh(prob, st with { BoundaryCells = PlanarBoundaryCells.Staircase }).Mesh;
                double y0 = m.GridY[0], x0 = m.GridX[0];
                var ys = m.GridY.Select(v => (v - y0) * 1e6).Where(v => v <= w + 1e-6).ToList();
                ys[^1] = w;
                var xs = m.GridX.Select(v => (v - x0) * 1e6).ToArray();
                return cache[key] = ([.. ys], xs);
            },
        };
        return (band, band.Build());
    }

    // ── metrics ─────────────────────────────────────────────────────────────────────────────────────────
    internal sealed class BandMetrics
    {
        public int N, Components, BadAngles;
        public double MinAngle = 180, MaxRatio, P99Ratio, AreaErr;
        public string BadWhere = "";
        public required Func<Pt, bool> Covered;
    }

    internal static BandMetrics Metrics(Fixture fx, PlanarMesh mesh, Band band, BandResult res)
    {
        double[] gx = band.Gx, gy = band.Gy;
        var cellAt = new Dictionary<(int, int), int>();
        for (int i = 0; i < mesh.Cells.Count; i++) cellAt[(mesh.Cells[i].IX, mesh.Cells[i].IY)] = i;
        bool Kept(int ci) => !res.Removed[mesh.Cells[ci].IX, mesh.Cells[ci].IY];

        // elements: 0..C-1 grid cells (kept only used), then stack rects, then triangles
        int nC = mesh.Cells.Count;
        var rects = res.Stacks.SelectMany(s => s.Rects).ToList();
        int nR = rects.Count, nT = res.Tris.Count;
        var uf = new int[nC + nR + nT];
        for (int i = 0; i < uf.Length; i++) uf[i] = i;
        int Find(int x) { while (uf[x] != x) x = uf[x] = uf[uf[x]]; return x; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) uf[a] = b; }

        int n = 0;
        foreach (var b in mesh.Bases)
            if (!b.AttachesToGround && Kept(b.CellA) && Kept(b.CellB)) { n++; Union(b.CellA, b.CellB); }
        int ri = 0;
        foreach (var st in res.Stacks)
        {
            for (int i = 0; i < st.Along; i++)
                for (int j = 0; j < st.Rows; j++)
                {
                    int me = nC + ri + i * st.Rows + j;
                    if (i + 1 < st.Along) { n++; Union(me, me + st.Rows); }
                    if (j + 1 < st.Rows) { n++; Union(me, me + 1); }
                }
            ri += st.Rects.Length;
        }

        var V = res.Verts;
        var edgeCount = new Dictionary<long, List<int>>();
        for (int t = 0; t < nT; t++)
        {
            var (a, b, c) = res.Tris[t];
            foreach (var (u, w) in new[] { (a, b), (b, c), (c, a) })
            {
                long k = Cdt.EdgeKey(u, w);
                if (!edgeCount.TryGetValue(k, out var l)) edgeCount[k] = l = [];
                l.Add(t);
            }
        }
        // a spatial bucket for triangle lookup
        var tb = new TriBuckets(res.Tris, V);
        var ratios = new List<double>();
        double Size(int t) { var (a, b, c) = res.Tris[t]; return Math.Sqrt(0.5 * Math.Abs((V[b] - V[a]).Cross(V[c] - V[a]))); }
        double RectSize(Pt[] r) => Math.Sqrt(Math.Abs((r[1] - r[0]).Cross(r[3] - r[0])));
        foreach (var (k, l) in edgeCount.OrderBy(kv => kv.Key))
        {
            int u = (int)(k >> 32), w = (int)(k & 0xFFFFFFFF);
            if (l.Count == 2) { n++; Union(nC + nR + l[0], nC + nR + l[1]); ratios.Add(Ratio(Size(l[0]), Size(l[1]))); continue; }
            Pt m = 0.5 * (V[u] + V[w]);
            if (OnOutline(fx, m)) continue;
            // an interface edge: find what lies across it
            int t = l[0];
            var (a, b, c) = res.Tris[t];
            int third = a != u && a != w ? a : b != u && b != w ? b : c;
            Pt nrm = (V[w] - V[u]).Left.Unit;
            if (nrm.Dot(V[third] - m) > 0) nrm = -1 * nrm;
            Pt q = m + 1e-5 * nrm;
            int ix = Band.Cell(gx, q.X), iy = Band.Cell(gy, q.Y);
            if (ix >= 0 && iy >= 0 && !res.Removed[ix, iy] && cellAt.TryGetValue((ix, iy), out int ci))
            {
                n++; Union(nC + nR + t, ci);
                ratios.Add(Ratio(Size(t), Math.Sqrt(mesh.Cells[ci].Area) * 1e6));
                continue;
            }
            int hit = rects.FindIndex(r => Band.InConvex(r, q));
            if (hit >= 0) { n++; Union(nC + nR + t, nC + hit); ratios.Add(Ratio(Size(t), RectSize(rects[hit]))); }
        }

        // components over everything that is part of the mesh
        var roots = new HashSet<int>();
        for (int i = 0; i < nC; i++) if (Kept(i)) roots.Add(Find(i));
        for (int i = 0; i < nR + nT; i++) roots.Add(Find(nC + i));

        // angles
        double minA = 180; int bad = 0;
        var where = new List<string>();
        foreach (var (a, b, c) in res.Tris)
        {
            double ang = MinAngleOf(V[a], V[b], V[c]);
            minA = Math.Min(minA, ang);
            if (ang < 20)
            {
                bad++;
                if (where.Count < 3) where.Add($"at ({V[a].X:F1}, {V[a].Y:F1}) µm");
                if (Environment.GetEnvironmentVariable("PCM2_DEBUG") == "1")
                    Console.Error.WriteLine($"bad {ang:G4}°: ({V[a].X:R},{V[a].Y:R}) ({V[b].X:R},{V[b].Y:R}) ({V[c].X:R},{V[c].Y:R})");
            }
        }

        // area
        double area = 0;
        for (int i = 0; i < nC; i++) if (Kept(i)) area += mesh.Cells[i].Area * 1e12;
        foreach (var r in rects) area += Math.Abs((r[1] - r[0]).Cross(r[3] - r[0]));
        foreach (var (a, b, c) in res.Tris) area += 0.5 * Math.Abs((V[b] - V[a]).Cross(V[c] - V[a]));
        double metal = fx.Rings.Sum(Area);

        ratios.Sort();
        return new BandMetrics
        {
            N = n, Components = roots.Count, BadAngles = bad, MinAngle = minA, BadWhere = string.Join(", ", where),
            MaxRatio = ratios.Count > 0 ? ratios[^1] : 1, P99Ratio = ratios.Count > 0 ? ratios[(int)(0.99 * (ratios.Count - 1))] : 1,
            AreaErr = Math.Abs(area - metal) / metal,
            Covered = p =>
            {
                int ix = Band.Cell(gx, p.X), iy = Band.Cell(gy, p.Y);
                if (ix >= 0 && iy >= 0 && !res.Removed[ix, iy] && cellAt.ContainsKey((ix, iy))) return true;
                if (rects.Any(r => InConvexClosed(r, p))) return true;
                return tb.Contains(p);
            },
        };
    }

    private static bool InConvexClosed(Pt[] h, Pt p)
    {
        for (int i = 0; i < h.Length; i++)
        {
            Pt e = h[(i + 1) % h.Length] - h[i];
            if (e.Cross(p - h[i]) < -1e-9 * e.Len) return false;
        }
        return true;
    }

    private static double Ratio(double a, double b) => Math.Max(a, b) / Math.Max(1e-300, Math.Min(a, b));

    private static bool OnOutline(Fixture fx, Pt m)
    {
        foreach (var r in fx.Rings)
            for (int i = 0; i < r.Length; i++)
            {
                Pt a = r[i], b = r[(i + 1) % r.Length], d = b - a;
                double t = Math.Clamp((m - a).Dot(d) / d.Dot(d), 0, 1);
                if ((m - (a + t * d)).Len < 1e-6) return true;
            }
        return false;
    }

    private static double MinAngleOf(Pt a, Pt b, Pt c)
    {
        double A(Pt p, Pt q, Pt r) { Pt u = q - p, v = r - p; return Math.Abs(Math.Atan2(u.Cross(v), u.Dot(v))) * 180 / Math.PI; }
        return Math.Min(A(a, b, c), Math.Min(A(b, c, a), A(c, a, b)));
    }

    private static int OuterCount(Fixture fx) => fx.Rings.Count(r => Area(r) > 0);

    private static bool Severed(Fixture fx, PlanarMesh mesh)
    {
        var uf = Enumerable.Range(0, mesh.Cells.Count).ToArray();
        int Find(int x) { while (uf[x] != x) x = uf[x] = uf[uf[x]]; return x; }
        foreach (var b in mesh.Bases) if (!b.AttachesToGround) { int a = Find(b.CellA), c = Find(b.CellB); if (a != c) uf[a] = c; }
        return Enumerable.Range(0, mesh.Cells.Count).Select(Find).Distinct().Count() > OuterCount(fx);
    }

    private static bool CoveredStair(PlanarMesh mesh, Pt p, bool regions)
    {
        double x = p.X * 1e-6, y = p.Y * 1e-6;
        int ix = Band.Cell([.. mesh.GridX], x), iy = Band.Cell([.. mesh.GridY], y);
        if (ix < 0 || iy < 0) return false;
        var lookup = Lookup(mesh);
        if (!lookup.TryGetValue((ix, iy), out int ci)) return false;
        var c = mesh.Cells[ci];
        return !regions || c.Region is null || c.Region.Contains(x, y);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanarMesh, Dictionary<(int, int), int>> Lookups = new();
    private static Dictionary<(int, int), int> Lookup(PlanarMesh m) => Lookups.GetValue(m, mm =>
    {
        var d = new Dictionary<(int, int), int>();
        for (int i = 0; i < mm.Cells.Count; i++) d[(mm.Cells[i].IX, mm.Cells[i].IY)] = i;
        return d;
    });

    /// <summary>Worst and RMS of (length of mesh ⊕ metal along the inward normal) / local width, five stations per
    /// oblique edge.</summary>
    private static (double Worst, double Rms) ShapeError(Fixture fx, Band band, Func<Pt, bool> covered)
    {
        var errs = new List<double>();
        foreach (var r in fx.Rings)
            for (int i = 0; i < r.Length; i++)
            {
                Pt a = r[i], b = r[(i + 1) % r.Length];
                if (!Band.IsOblique(a, b)) continue;
                Pt s = (b - a).Unit, nrm = s.Left;
                for (int k = 0; k < 5; k++)
                {
                    Pt p = a + ((k + 0.5) / 5) * (b - a);
                    double w = RayWidth(fx, p, nrm);
                    if (!double.IsFinite(w) || w <= 0) continue;
                    const int samples = 800;
                    double lo = -0.5 * w, hi = w, step = (hi - lo) / samples, diff = 0;
                    for (int q = 0; q < samples; q++)
                    {
                        Pt x = p + (lo + (q + 0.5) * step) * nrm;
                        if (covered(x) != band.InMetal(x)) diff += step;
                    }
                    errs.Add(diff / w);
                }
            }
        if (errs.Count == 0) return (0, 0);
        return (errs.Max(), Math.Sqrt(errs.Average(e => e * e)));
    }

    private static double RayWidth(Fixture fx, Pt from, Pt dir)
    {
        double best = double.PositiveInfinity;
        foreach (var r in fx.Rings)
            for (int i = 0; i < r.Length; i++)
            {
                Pt a = r[i], d = r[(i + 1) % r.Length] - a;
                double den = dir.Cross(d);
                if (Math.Abs(den) < 1e-15) continue;
                Pt ap = a - from;
                double t = ap.Cross(d) / den, u = ap.Cross(dir) / den;
                if (t > 1e-6 && u >= 0 && u <= 1 && t < best) best = t;
            }
        return best;
    }

    private static double Area(Pt[] r)
    {
        double s = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) s += r[j].Cross(r[i]);
        return 0.5 * s;
    }

    private static bool InRing(Pt[] r, Pt p)
    {
        bool inside = false;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
            if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) inside = !inside;
        return inside;
    }

    private static string Hash(BandResult r)
    {
        var sb = new StringBuilder();
        foreach (var (a, b, c) in r.Tris) sb.Append($"{r.Verts[a].X:R},{r.Verts[a].Y:R};{r.Verts[b].X:R},{r.Verts[b].Y:R};{r.Verts[c].X:R},{r.Verts[c].Y:R}|");
        foreach (var s in r.Stacks) foreach (var q in s.Rects) foreach (var p in q) sb.Append($"{p.X:R},{p.Y:R};");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string Slug(Fixture fx) =>
        new string((fx.Stack + "-" + fx.Name).Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-').ToArray()).Replace("--", "-");

    // ── rendering ───────────────────────────────────────────────────────────────────────────────────────
    private static void Render(Fixture fx, PlanarMesh mesh, Band band, BandResult res, string path)
    {
        var all = fx.Rings.SelectMany(r => r).ToList();
        double x0 = all.Min(p => p.X), x1 = all.Max(p => p.X), y0 = all.Min(p => p.Y), y1 = all.Max(p => p.Y);
        double pad = 0.04 * Math.Max(x1 - x0, y1 - y0);
        x0 -= pad; x1 += pad; y0 -= pad; y1 += pad;
        const int size = 1400;
        double sc = size / Math.Max(x1 - x0, y1 - y0);
        int w = (int)Math.Ceiling((x1 - x0) * sc), h = (int)Math.Ceiling((y1 - y0) * sc);
        using var bmp = new SKBitmap(w, h);
        using var cv = new SKCanvas(bmp);
        cv.Clear(SKColors.White);
        SKPoint P(Pt p) => new((float)((p.X - x0) * sc), (float)((y1 - p.Y) * sc));
        using var fillMetal = new SKPaint { Color = new SKColor(0xF4, 0xE4, 0xC8), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var gridLine = new SKPaint { Color = new SKColor(0x88, 0x88, 0x88), Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f, IsAntialias = true };
        using var rectFill = new SKPaint { Color = new SKColor(0xB8, 0xD4, 0xF0), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var rectLine = new SKPaint { Color = new SKColor(0x20, 0x50, 0xA0), Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, IsAntialias = true };
        using var triFill = new SKPaint { Color = new SKColor(0xF8, 0xC8, 0x98), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var triLine = new SKPaint { Color = new SKColor(0xB0, 0x50, 0x10), Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, IsAntialias = true };
        using var outline = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, IsAntialias = true };

        using (var mp = new SKPath()) { foreach (var r in fx.Rings) { mp.MoveTo(P(r[0])); foreach (var p in r.Skip(1)) mp.LineTo(P(p)); mp.Close(); } mp.FillType = SKPathFillType.Winding; cv.DrawPath(mp, fillMetal); }
        foreach (var c in mesh.Cells)
        {
            if (res.Removed[c.IX, c.IY]) continue;
            var a = P(new Pt(c.XMin * 1e6, c.YMin * 1e6)); var b = P(new Pt(c.XMax * 1e6, c.YMax * 1e6));
            cv.DrawRect(new SKRect(a.X, b.Y, b.X, a.Y), gridLine);
        }
        foreach (var st in res.Stacks)
            foreach (var r in st.Rects)
            {
                using var p = new SKPath(); p.MoveTo(P(r[0])); p.LineTo(P(r[1])); p.LineTo(P(r[2])); p.LineTo(P(r[3])); p.Close();
                cv.DrawPath(p, rectFill); cv.DrawPath(p, rectLine);
            }
        foreach (var (a, b, c) in res.Tris)
        {
            using var p = new SKPath(); p.MoveTo(P(res.Verts[a])); p.LineTo(P(res.Verts[b])); p.LineTo(P(res.Verts[c])); p.Close();
            cv.DrawPath(p, triFill); cv.DrawPath(p, triLine);
        }
        using (var op = new SKPath()) { foreach (var r in fx.Rings) { op.MoveTo(P(r[0])); foreach (var p in r.Skip(1)) op.LineTo(P(p)); op.Close(); } cv.DrawPath(op, outline); }
        using var font = new SKFont(SKTypeface.Default, 22);
        using var text = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        cv.DrawText($"{fx.Stack} — {fx.Name}: {res.Stacks.Sum(s => s.Rects.Length)} rotated rectangles, {res.Tris.Count} triangles", 10, 28, font, text);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 92);
        using var f = File.Create(path);
        data.SaveTo(f);
    }
}

/// <summary>Point-in-triangle lookup through a uniform bucket grid.</summary>
internal sealed class TriBuckets
{
    private readonly List<(int A, int B, int C)> _t;
    private readonly List<Pt> _v;
    private readonly Dictionary<(int, int), List<int>> _b = [];
    private readonly double _x0, _y0, _cell;

    public TriBuckets(List<(int A, int B, int C)> tris, List<Pt> v)
    {
        _t = tris; _v = v;
        if (tris.Count == 0) { _cell = 1; return; }
        var pts = tris.SelectMany(t => new[] { v[t.A], v[t.B], v[t.C] }).ToList();
        _x0 = pts.Min(p => p.X); _y0 = pts.Min(p => p.Y);
        double ext = Math.Max(pts.Max(p => p.X) - _x0, pts.Max(p => p.Y) - _y0);
        _cell = Math.Max(ext / Math.Max(1, Math.Sqrt(tris.Count)), 1e-9);
        for (int i = 0; i < tris.Count; i++)
        {
            var (a, b, c) = tris[i];
            int i0 = (int)((Math.Min(v[a].X, Math.Min(v[b].X, v[c].X)) - _x0) / _cell), i1 = (int)((Math.Max(v[a].X, Math.Max(v[b].X, v[c].X)) - _x0) / _cell);
            int j0 = (int)((Math.Min(v[a].Y, Math.Min(v[b].Y, v[c].Y)) - _y0) / _cell), j1 = (int)((Math.Max(v[a].Y, Math.Max(v[b].Y, v[c].Y)) - _y0) / _cell);
            for (int x = i0; x <= i1; x++) for (int y = j0; y <= j1; y++) { if (!_b.TryGetValue((x, y), out var l)) _b[(x, y)] = l = []; l.Add(i); }
        }
    }

    public bool Contains(Pt p)
    {
        if (_t.Count == 0) return false;
        var key = ((int)Math.Floor((p.X - _x0) / _cell), (int)Math.Floor((p.Y - _y0) / _cell));
        if (!_b.TryGetValue(key, out var l)) return false;
        foreach (int i in l)
        {
            var (a, b, c) = _t[i];
            Pt A = _v[a], B = _v[b], C = _v[c];
            double s1 = (B - A).Cross(p - A), s2 = (C - B).Cross(p - B), s3 = (A - C).Cross(p - C);
            if ((s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0)) return true;
        }
        return false;
    }
}

// BST-14 Part A — why the two-level band raises the unknown count (docs/briefs/brief-bst-14-stacked-band-unknowns.md).
// Counts only: nothing here fills or solves. Release.
//
//   --bst14 census <cell> [cfg,cfg]   per level, the unknowns attributed by what made each element (half a basis to each
//                                     side), verticals by kind, and the elements by origin; default cfgs today,v2+p2
//   --bst14 levers <cell>[,cell…]     N with each likely contributor removed or relaxed through a spike seam, one row each
//
// A region triangle's origin is the SET of causes its connected removed region holds (PlanarBandOrigins.cs); the levers
// attribute a count to one cause.

using System.Globalization;
using CircuitRF.Engine.Mom;

internal static class Bst14
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "censusl":   // census under one lever
            {
                Reset(); var lv = Spec(rest[1]); lv.Set();
                try { Census(rest[0], lv.Cfg); } finally { Reset(); }
                break;
            }
            case "census":
                foreach (var cell in rest[0].Split(','))
                    foreach (var c in (rest.Length > 1 ? rest[1] : "today,v2+p2").Split(',')) Census(cell, c);
                break;
            case "diag":
                PlanarBandMesher.DiagnosticForSpike = Console.WriteLine;
                try { Census(rest[0], rest.Length > 1 ? rest[1] : "v2+p2"); }
                finally { PlanarBandMesher.DiagnosticForSpike = null; }
                break;
            case "notes":
            {
                Reset(); var lvn = Spec(rest[1]); lvn.Set();
                if (rest.Length > 2) PlanarBandMesher.DiagnosticForSpike = Console.WriteLine;
                try
                {
                    var r = Build(rest[0], lvn.Cfg);
                    foreach (var f in r.B.Report.AllFindings)
                    {
                        var t = f.ToString();
                        if (t.Contains("band", StringComparison.OrdinalIgnoreCase) || t.Contains("arc", StringComparison.Ordinal)) Console.WriteLine("  " + t[..Math.Min(900, t.Length)]);
                    }
                }
                finally { PlanarBandMesher.DiagnosticForSpike = null; Reset(); }
                break;
            }
            case "solve":   // one RAW solve under a lever spec; the JSON line's cfg is "L<spec>" (or the plain cfg for the product)
            {
                Reset(); var lvs = Spec(rest[1]); lvs.Set();
                try { Bst9.Solve(rest[0], lvs.Cfg + (rest.Length > 3 ? "+" + rest[3] : ""), rest[2], rest[1] == "2" ? null : "L" + rest[1] + (rest.Length > 3 ? "+" + rest[3] : "")); }
                finally { Reset(); }
                break;
            }
            case "dc":   // DC R12 under each lever spec: --bst14 dc <cell> <spec,spec,…> [extra cfg token]
                foreach (var sp in rest[1].Split(','))
                {
                    Reset(); var lvd = Spec(sp); lvd.Set();
                    Console.Write($"{sp,8}: ");
                    try { Bst9.Dc(rest[0], lvd.Cfg + (rest.Length > 2 ? "+" + rest[2] : "")); } finally { Reset(); }
                }
                break;
            case "straddle":   // BST-12's post-straddle count under each lever spec: --bst14 straddle <cells> <spec,…>
                foreach (var cell in rest[0].Split(','))
                    foreach (var sp in rest[1].Split(','))
                    {
                        Reset(); var lvs2 = Spec(sp); lvs2.Set();
                        Console.Write($"{sp,10}: ");
                        try { Bst12Fixtures.Straddle(cell, lvs2.Cfg); } finally { Reset(); }
                    }
                break;
            case "levers": foreach (var cell in rest[0].Split(',')) Levers(cell, rest.Length > 1 ? rest[1] : null); break;
            case "near":   // Part D — the accelerator's near set with and without the cross-level band pairs (counted, nothing solved)
                foreach (var cell in rest[0].Split(',')) Near(cell); break;
            default: Console.Error.WriteLine("--bst14 census <cell> [cfgs] | levers <cells> [lever,…]"); break;
        }
    }

    // ── the build with the origin probe attached ──────────────────────────────────────────────────────────────────

    private sealed record Run1(Bst.Loaded L, Bst.Built B, Dictionary<int, string> Origin);

    private static Run1 Build(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var last = new Dictionary<int, IReadOnlyList<(EmPoint C, string O)>>();
        PlanarBandMesher.OriginProbeForSpike = (layer, list) => last[layer] = list;
        Bst.Built b;
        try { b = Bst9.Build(l, Bst9.Parse(cfg), deembed: false, out _); }
        finally { PlanarBandMesher.OriginProbeForSpike = null; }
        // the last build of each level is the mesh's (a dry band built first for PMS-3's exclusion is overwritten)
        var byKey = new Dictionary<(int, long, long), string>();
        foreach (var (layer, list) in last)
            foreach (var (c, o) in list) byKey[(layer, Key(c.X), Key(c.Y))] = o;
        var origin = new Dictionary<int, string>();
        int missing = 0;
        for (int ci = 0; ci < b.Mesh.Cells.Count; ci++)
        {
            var c = b.Mesh.Cells[ci];
            if (!c.IsBand || c.Shape is not { } sh) continue;
            if (byKey.TryGetValue((c.LayerIndex, Key(sh.CentroidX), Key(sh.CentroidY)), out var o)) origin[ci] = o;
            else { origin[ci] = "via-wall foot (PCM-7)"; missing++; }
        }

        return new Run1(l, b, origin);
    }

    private static long Key(double v) => (long)Math.Round(v * 1e10);   // 0.1 nm

    private static string CellKind(PlanarMesh m, int ci, Dictionary<int, string> origin)
    {
        var c = m.Cells[ci];
        if (c.IsBand && c.Shape is not null) return origin.TryGetValue(ci, out var o) ? o : "?";
        if (c.Stack >= 0) return "grid (on a post)";
        return "grid";
    }

    // ── Part D: the accelerator's near set ─────────────────────────────────────────────────────────────────

    private static void Near(string cell)
    {
        var r = Build(cell, "v2+p2");   // the product's cfg
        var mesh = PlanarLocalGridFill.SupportMesh(r.B.Mesh);   // as PlanarSolveContext fills it
        double h = r.B.Meshed.Slab.HeightM;
        var cores = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default, geometryOnlyGrid: true);
        PlanarAimGeometry.NearCoresOffForTest = true;
        PlanarAimGeometry off, on;
        try
        {
            PlanarAimGeometry.CrossLevelBandNearOffForTest = true;
            try { off = PlanarAimGeometry.Build(cores, h); }
            finally { PlanarAimGeometry.CrossLevelBandNearOffForTest = false; }
            on = PlanarAimGeometry.Build(cores, h);
        }
        finally { PlanarAimGeometry.NearCoresOffForTest = false; }
        Console.WriteLine($"{cell}: N {mesh.Bases.Count} (horizontal {on.HorizontalCount}), near entries {off.NearEntries:N0} -> {on.NearEntries:N0} " +
                          $"(+{on.CrossLevelBandNearEntries:N0}, {100.0 * on.CrossLevelBandNearEntries / off.NearEntries:F2} %), " +
                          $"near index {4.0 * off.NearEntries / 1e6:F1} -> {4.0 * on.NearEntries / 1e6:F1} MB, near exact+correction {32.0 * off.NearEntries / 1e6:F0} -> {32.0 * on.NearEntries / 1e6:F0} MB per frequency; near-set build {off.NearSetMs:F0} -> {on.NearSetMs:F0} ms");
    }

    // ── census ────────────────────────────────────────────────────────────────────────────────────────────────

    private static void Census(string cell, string cfg)
    {
        var r = Build(cell, cfg);
        var m = r.B.Mesh;
        int levels = m.Cells.Count == 0 ? 0 : m.Cells.Max(c => c.LayerIndex) + 1;
        var n = new Dictionary<(int Level, string Kind), double>();
        var elems = new Dictionary<(int Level, string Kind), int>();
        void Add(int lvl, string k, double v) => n[(lvl, k)] = n.GetValueOrDefault((lvl, k)) + v;
        int gz = 0, bz = 0, groundZ = 0, wallZ = 0;
        foreach (var x in m.Bases)
        {
            if (x.Direction == PlanarBasisDirection.Z)
            {
                if (x.IsWall) wallZ++;
                else if (x.AttachesToGround) groundZ++;
                else if (PlanarBandMesh.IsBandVertical(m, x)) bz++;
                else gz++;
                continue;
            }
            Add(x.LayerIndex, CellKind(m, x.CellA, r.Origin), 0.5);
            Add(x.LayerIndex, x.CellB >= 0 ? CellKind(m, x.CellB, r.Origin) : CellKind(m, x.CellA, r.Origin), 0.5);
        }
        // the region triangles by where they sit against the posts: inside or outside one, and how far from its outline
        var posts = r.B.Meshed.ViaList.Where(v => !v.ToGround).SelectMany(v => v.Polygons).ToList();
        var postSegs = posts.SelectMany(p => new[] { p.Outer }.Concat(p.HoleRings))
                            .SelectMany(ring => ring.Select((q, i) => (A: q, B: ring[(i + 1) % ring.Count]))).ToList();
        var where = new Dictionary<string, int>();
        for (int ci = 0; ci < m.Cells.Count; ci++)
        {
            var c = m.Cells[ci];
            if (!c.IsBand || c.Shape is not { } sh || sh.Kind != PlanarElementKind.Triangle || c.LayerIndex != 0) continue;
            if (!r.Origin.TryGetValue(ci, out var o) || !o.StartsWith("region", StringComparison.Ordinal)) continue;
            bool inside = posts.Any(p => p.Contains(sh.CentroidX, sh.CentroidY));
            double d = postSegs.Count == 0 ? double.PositiveInfinity : postSegs.Min(sg => SegDist(sg.A, sg.B, sh.CentroidX, sh.CentroidY)) * 1e6;
            string key = (inside ? "inside a post" : "outside every post") + ", centroid " +
                         (d < 1 ? "< 1 µm" : d < 2.5 ? "1–2.5 µm" : d < 5 ? "2.5–5 µm" : d < 15 ? "5–15 µm" : "≥ 15 µm") + " from a post outline";
            where[key] = where.GetValueOrDefault(key) + 1;
        }
        for (int ci = 0; ci < m.Cells.Count; ci++)
        {
            var k = (m.Cells[ci].LayerIndex, CellKind(m, ci, r.Origin));
            elems[k] = elems.GetValueOrDefault(k) + 1;
        }
        Console.WriteLine($"{cell} [{cfg}]: N {m.Bases.Count} — verticals: grid {gz}, band {bz}, ground {groundZ}, wall {wallZ}");
        for (int lvl = 0; lvl < levels; lvl++)
        {
            double tot = n.Where(kv => kv.Key.Level == lvl).Sum(kv => kv.Value);
            Console.WriteLine($"  level {lvl}: horizontal N {tot:F0}");
            foreach (var kv in n.Where(kv => kv.Key.Level == lvl).OrderByDescending(kv => kv.Value))
                Console.WriteLine($"    {kv.Key.Kind,-44} N {kv.Value,8:F1}   elements {elems.GetValueOrDefault(kv.Key),6}");
        }
        if (where.Count > 0)
        {
            Console.WriteLine("  level 0's region triangles:");
            foreach (var kv in where.OrderBy(kv => kv.Key, StringComparer.Ordinal)) Console.WriteLine($"    {kv.Key,-60} {kv.Value,6}");
        }
        var band = m.Cells.Where(c => c.IsBand && c.Shape is not null).ToList();
        if (band.Count > 0)
            Console.WriteLine($"  smallest band element edge {MinEdge(band) * 1e6:F3} µm; smallest grid cell edge " +
                              $"{m.Cells.Where(c => !c.IsBand).Min(c => Math.Min(c.XMax - c.XMin, c.YMax - c.YMin)) * 1e6:F3} µm");
    }

    private static double SegDist(EmPoint a, EmPoint b, double x, double y)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 > 0 ? Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / l2, 0, 1) : 0;
        double px = a.X + t * dx - x, py = a.Y + t * dy - y;
        return Math.Sqrt(px * px + py * py);
    }

    private static double MinEdge(IEnumerable<PlanarCell> cells)
    {
        double best = double.PositiveInfinity;
        foreach (var c in cells)
        {
            var ring = c.Shape!.Ring;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i]; var b = ring[(i + 1) % ring.Count];
                best = Math.Min(best, Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)));
            }
        }
        return best;
    }

    // ── levers ───────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record Lever(string Name, string Cfg, Action Set);

    private static readonly Lever[] All =
    [
        new("staircase (today)", "today", () => { }),
        new("staircase, PMS-3 off", "today", () => Environment.SetEnvironmentVariable("BST_PMS3", "off")),
        new("two-level band (product)", "v2+p2", () => { }),
        new("post outline not a constraint", "v2+p2+nopost", () => { }),
        new("post row moves the nearest row, never inserts", "v2+p2", () => PlanarBandMesher.PostRowAlwaysMovesForSpike = true),
        new("no edge fan (rows at bulk pitch)", "v2+p2", () => PlanarBandMesher.NoEdgeFanForSpike = true),
        new("along pitch ×2", "v2+p2", () => PlanarBandMesher.AlongPitchScaleForSpike = 2),
        new("along pitch ×4", "v2+p2", () => PlanarBandMesher.AlongPitchScaleForSpike = 4),
        new("along pitch ×8", "v2+p2", () => PlanarBandMesher.AlongPitchScaleForSpike = 8),
        new("triangle field from c₀ ×2", "v2+p2", () => PlanarBandMesher.TriangleC0ScaleForSpike = 2),
        new("triangle field from c₀ ×4", "v2+p2", () => PlanarBandMesher.TriangleC0ScaleForSpike = 4),
        new("triangles at the grid pitch", "v2+p2", () => PlanarBandMesher.TriangleC0ScaleForSpike = double.PositiveInfinity),
        new("no wall-to-wall stacks", "v2+p2", () => PlanarBandMesher.NoWallToWallForSpike = true),
        new("PMS-3 off", "v2+p2", () => Environment.SetEnvironmentVariable("BST_PMS3", "off")),
        new("local grid off", "v2+p2", () => Environment.SetEnvironmentVariable("BST_LOCAL", "off")),
        new("every post vertical (pv0)", "v2+p2+pv0", () => { }),
        new("post verticals every λ_g/8", "v2+p2+pv8", () => { }),
        new("post vertices within 0.01 µm merged", "v2+p2", () => PlanarBandMesher.MergeShortPostEdgesForSpike = true),
        new("post crossing snaps 0.05 µm", "v2+p2", () => PlanarBandMesher.PostCrossingSnapForSpike = 0.05),
        new("end column narrowed beside a veto too", "v2+p2", () => PlanarBandMesher.EndColumnAlwaysNarrowForSpike = true),
        new("fanned column pieces ×2", "v2+p2", () => PlanarBandMesher.FanPieceScaleForSpike = 2),
        new("fanned column pieces ×4", "v2+p2", () => PlanarBandMesher.FanPieceScaleForSpike = 4),
        new("curved-row sag 5 % of width only", "v2+p2", () => PlanarBandMesher.CurvedRowSagWidthOnlyForSpike = true),
        new("BST-13 product (no BST-14 reduction)", "v2+p2", () => PlanarBandMesher.Bst14OffForTest = true),
    ];

    private static Lever Spec(string spec)
    {
        var parts = spec.Split('+').Select(x => All[int.Parse(x, Inv)]).ToList();
        return parts.Count == 1 ? parts[0]
            : new Lever(string.Join(" & ", parts.Select(p => p.Name)), parts.Select(p => p.Cfg).FirstOrDefault(c => c != "v2+p2") ?? "v2+p2",
                        () => { foreach (var p in parts) p.Set(); });
    }

    private static void Reset()
    {
        PlanarBandMesher.PostRowAlwaysMovesForSpike = false;
        PlanarBandMesher.NoEdgeFanForSpike = false;
        PlanarBandMesher.Bst14OffForTest = false;
        PlanarBandMesher.AlongPitchScaleForSpike = 1;
        PlanarBandMesher.TriangleC0ScaleForSpike = 1;
        PlanarBandMesher.NoWallToWallForSpike = false;
        PlanarBandMesher.MergeShortPostEdgesForSpike = false;
        PlanarBandMesher.PostCrossingSnapForSpike = 1e-2;
        PlanarBandMesher.CurvedRowSagWidthOnlyForSpike = false;
        PlanarBandMesher.EndColumnAlwaysNarrowForSpike = false;
        PlanarBandMesher.FanPieceScaleForSpike = 1;
        Environment.SetEnvironmentVariable("BST_PMS3", null);
        Environment.SetEnvironmentVariable("BST_LOCAL", null);
    }

    private static void Levers(string cell, string? only)
    {
        Console.WriteLine($"{cell}");
        Console.WriteLine($"  {"lever",-66} {"N",7} {"lvl0",6} {"lvl1",6} {"gridZ",6} {"bandZ",6} {"band el",7} {"tris",6} {"rects",6} " +
                          $"{"min el µm",9} {"post cells",10}  checks");
        var specs = only is null ? Enumerable.Range(0, All.Length).Select(i => i.ToString(Inv)).ToList() : only.Split(',').ToList();
        foreach (var spec in specs)
        {
            var lv = Spec(spec);
            string i = spec;
            Reset();
            lv.Set();
            try
            {
                var r = Build(cell, lv.Cfg);
                var m = r.B.Mesh;
                int h0 = m.Bases.Count(x => x.Direction != PlanarBasisDirection.Z && x.LayerIndex == 0);
                int h1 = m.Bases.Count(x => x.Direction != PlanarBasisDirection.Z && x.LayerIndex == 1);
                int gzc = m.Bases.Count(x => x.Direction == PlanarBasisDirection.Z && !PlanarBandMesh.IsBandVertical(m, x));
                int bzc = m.Bases.Count(x => PlanarBandMesh.IsBandVertical(m, x));
                var band = m.Cells.Where(c => c.IsBand && c.Shape is not null).ToList();
                int tris = band.Count(c => c.Shape!.Kind == PlanarElementKind.Triangle);
                int rects = band.Count(c => c.Shape!.Kind != PlanarElementKind.Triangle);
                string minEl = band.Count > 0 ? (MinEdge(band) * 1e6).ToString("F3", Inv) : "—";
                int stackedCells = m.Cells.Count(c => c.Stack >= 0);
                string valid = PlanarBandMesh.Validate(m) is { } why ? "INVALID: " + why[..Math.Min(80, why.Length)] : "valid";
                var res = PlanarPorts.ResolveAll(m, r.L.Ports);
                int severed = PlanarConductors.FindSeveredConductors(r.B.Meshed, m, res).Count;
                Console.WriteLine($"  {i,5} {(lv.Name.Length > 60 ? lv.Name[..60] : lv.Name),-60} {m.Bases.Count,7} {h0,6} {h1,6} {gzc,6} {bzc,6} {band.Count,7} {tris,6} {rects,6} " +
                                  $"{minEl,9} {stackedCells,10}  {valid}, severed {severed}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  {i,5} {lv.Name,-60} FAILED: {ex.GetType().Name}: {ex.Message[..Math.Min(160, ex.Message.Length)]}");
            }
        }
        Reset();
    }
}

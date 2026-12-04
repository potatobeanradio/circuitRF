// BST-8 — the unknown count of a stacked line (docs/briefs/brief-bst-8-stacked-line-unknowns.md), Part A.
// Release only; one solve at a time, under a memory watchdog.
//
//   --bst8 count <cell> <cfg>[,<cfg>…]      N (Metal1 / Metal2 / vertical kept / dropped), cells, resident bytes a point
//   --bst8 solve <cell> <cfg> <GHz,..>      one RAW solve (grounded edge ports) plus DC R12; a JSON line to $BST_OUT
//   --bst8 dc <cell> <cfg>[,<cfg>…]         DC R12 only
//
// A cfg is '+'-joined tokens over the PRODUCT mesh (Band, stacked regions, local grid, post sheet Lower, 4 across):
//   a<n>      Min cells across (a4 is the product, a6 the reference's refinement step)
//   tl        C1: CurrentModel = TransmissionLine
//   k<n|inf>  C2: keep a metal-to-metal vertical basis on every n-th cell along the post's run (inf: none along it)
//   d<µm>     C2: and on every cell within that distance of a post corner (≥ 30° turn), a joint (metal on one level
//             of the two only) or a port. Default 10.
//   sr<n>     C3: PMS-3's stacked regions at n cells across (min side 0) — the grid's edge rows kept two-level
//   rim<n>    C3: PMS-3's rim, in cells
//   st        Staircase instead of Band;  nolocal  the local grid off;  nopms3  stacked regions off
//   aim       C4: the accelerated solve (fill Aim on)

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Clipper2Lib;
using CircuitRF.Engine.Mom;

internal static class Bst8
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "count": foreach (var c in rest[1].Split(',')) Count(rest[0], c); break;
            case "solve": Solve(rest[0], rest[1], rest[2]); break;
            case "dc": foreach (var c in rest[1].Split(',')) Dc(rest[0], c); break;
            default: Console.Error.WriteLine("--bst8 count | solve | dc"); break;
        }
    }

    internal sealed record Cfg(string Text, int Across, bool Tl, int? K, double KeepUm, int? Sr, int Rim, bool Staircase,
                               bool Local, bool Pms3, bool Aim, bool M1Only = false, double GapUm = 0)
    {
        public bool Thins => K is not null;
        public int Pv { get; init; }
    }

    internal static Cfg Parse(string s)
    {
        int across = 4; bool tl = false; int? k = null; double d = 10; int? sr = null; int rim = PlanarMeshSettings.DefaultStackedRegionRimCells;
        bool st = false, local = true, pms3 = true, aim = false, m1 = false; double g = 0; int pv = 0;
        foreach (var t in s.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (t == "product") continue;
            if (t == "tl") tl = true;
            else if (t == "st") st = true;
            else if (t == "nolocal") local = false;
            else if (t == "nopms3") pms3 = false;
            else if (t == "aim") aim = true;
            else if (t == "m1") m1 = true;
            else if (t.StartsWith("pv")) pv = int.Parse(t[2..], Inv);
            else if (t[0] == 'g') { g = double.Parse(t[1..], Inv); k ??= int.MaxValue; }
            else if (t.StartsWith("rim", StringComparison.Ordinal)) rim = int.Parse(t[3..], Inv);
            else if (t.StartsWith("sr", StringComparison.Ordinal)) sr = int.Parse(t[2..], Inv);
            else if (t[0] == 'a') across = int.Parse(t[1..], Inv);
            else if (t[0] == 'k') k = t[1..] == "inf" ? int.MaxValue : int.Parse(t[1..], Inv);
            else if (t[0] == 'd') d = double.Parse(t[1..], Inv);
            else throw new ArgumentException("unknown cfg token " + t);
        }
        return new Cfg(s, across, tl, k, d, sr, rim, st, local, pms3, aim, m1, g) { Pv = pv };
    }

    internal static PlanarMeshSettings Settings(Bst.Loaded l, Cfg c)
    {
        var ms = l.Setup.PlanarMesh with
        {
            Auto = false,
            BoundaryCells = c.Staircase ? PlanarBoundaryCells.Staircase : PlanarBoundaryCells.Band,
            MinCellsAcrossConductor = c.Across,
            CurrentModel = c.Tl ? PlanarCurrentModel.TransmissionLine : PlanarCurrentModel.None,
            LocalGrid = c.Local,
            StackedRegions = c.Pms3 || c.Sr is not null,
        };
        ms = ms with { PostSheet = PlanarPostSheet.Lower, PostVerticalsPerWavelength = c.Pv };
        if (c.Sr is { } sr) ms = ms with { StackedRegionMinCells = sr, StackedRegionMinSideM = 0, StackedRegionRimCells = c.Rim };
        // C3: only the cells near a port stay two-level, not the port's whole component (the spike seam)
        // (C3 measured the port guard reduced to 2 cells through a spike seam, since removed; sr now keeps the full guard)
        return ms;
    }

    internal sealed record Built(PlanarProblem Problem, PlanarMeshReport Report, PlanarMesh Mesh, int Kept, int Dropped,
                                 double MeshS, string? PitchNote);

    internal static Built Build(Bst.Loaded l, Cfg c)
    {
        var problem = l.Problem;
        if (c.M1Only)
        {
            var ly = problem.Layers.ToList();
            ly[l.M2] = ly[l.M2] with { Polygons = [] };
            problem = problem with { Layers = ly, Vias = problem.ViaList.Where(v => v.ToGround).ToList() };
        }
        var (grounded, _, _) = PlanarGroundPath.Extend(problem, l.Ports);
        var sw = Stopwatch.StartNew();
        var report = new PlanarKernel().Mesh(grounded, Settings(l, c), ports: l.Ports);
        var mesh = report.Mesh;
        int kept = 0, dropped = 0;
        if (c.Thins) (mesh, kept, dropped) = Thin(grounded, l, mesh, c);
        else kept = mesh.Bases.Count(IsPost);
        string? note = report.AllFindings.Select(x => x.ToString())
            .FirstOrDefault(t => t.Contains("transmission", StringComparison.OrdinalIgnoreCase)
                              || t.Contains("current", StringComparison.OrdinalIgnoreCase) && t.Contains("declin", StringComparison.OrdinalIgnoreCase));
        return new Built(grounded, report, mesh, kept, dropped, sw.Elapsed.TotalSeconds, note);
    }

    private static bool IsPost(PlanarBasis b) => b.Direction == PlanarBasisDirection.Z && !b.AttachesToGround && !b.IsWall;

    // ── C2: drop the post's vertical bases along a uniform run ─────────────────────────────────────

    private const double S = 1e6;   // m → µm

    /// <summary>Keeps every horizontal basis, every ground attachment and wall, and a metal-to-metal vertical basis
    /// whose lower cell's centre is within <see cref="Cfg.KeepUm"/> of a post corner, a joint or a port, or whose cell
    /// spans a lattice line every k × (the line's across pitch) along the post's run there.</summary>
    internal static (PlanarMesh, int Kept, int Dropped) Thin(PlanarProblem p, Bst.Loaded l, PlanarMesh mesh, Cfg c)
    {
        var posts = p.ViaList.Where(v => !v.ToGround).ToList();
        var postRings = posts.SelectMany(v => v.Polygons).SelectMany(q => new[] { q.Outer }.Concat(q.HoleRings)).ToList();

        // The keep zone: corners of the post outlines, the joints, the ports — each grown by the keep distance.
        var seeds = new PathsD();
        foreach (var ring in postRings)
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[(i + ring.Count - 1) % ring.Count]; var b = ring[i]; var d = ring[(i + 1) % ring.Count];
                double ux = b.X - a.X, uy = b.Y - a.Y, vx = d.X - b.X, vy = d.Y - b.Y;
                double nu = Math.Sqrt(ux * ux + uy * uy), nv = Math.Sqrt(vx * vx + vy * vy);
                if (nu == 0 || nv == 0) continue;
                double cos = (ux * vx + uy * vy) / (nu * nv);
                if (cos > Math.Cos(30 * Math.PI / 180)) continue;   // not a real corner
                seeds.Add(Dot(b.X * S, b.Y * S));
            }
        foreach (var port in l.Ports) seeds.Add(Dot(port.Location.X * S, port.Location.Y * S));
        // joints: metal on one of the two joined levels only (Metal1 xor Metal2), slivers dropped
        foreach (var v in posts.Where(v => v.LowerLayerIndex >= 0).DistinctBy(v => (v.LowerLayerIndex, v.UpperLayerIndex)))
        {
            var lo = Paths(p.Layers[v.LowerLayerIndex].Polygons);
            var hi = Paths(p.Layers[v.UpperLayerIndex].Polygons);
            var x = Clipper.Xor(lo, hi, FillRule.NonZero, 6);
            x = Clipper.InflatePaths(Clipper.InflatePaths(x, -0.25, JoinType.Miter, EndType.Polygon, 2, 6), 0.25, JoinType.Miter, EndType.Polygon, 2, 6);
            seeds.AddRange(x);
        }
        var zone = Clipper.InflatePaths(Clipper.Union(seeds, new PathsD(), FillRule.NonZero, 6), c.KeepUm, JoinType.Round, EndType.Polygon, 2, 6);

        // every k-th cell ALONG the run: the post cells' starts along the run's direction (the longer of the post's
        // chords through the cell), ranked; a local-grid block is one cell here, which is what "the k-th cell" means
        var posts2 = mesh.Bases.Where(IsPost).Select(b => mesh.Cells[b.CellA]).ToList();
        bool AlongX(PlanarCell cell)
        {
            double cx = 0.5 * (cell.XMin + cell.XMax), cy = 0.5 * (cell.YMin + cell.YMax);
            return Chord(postRings, cx, cy, alongX: true) >= Chord(postRings, cx, cy, alongX: false);
        }
        var rankX = posts2.Where(AlongX).Select(q => Math.Round(q.XMin * 1e9)).Distinct().Order().Select((v, i) => (v, i)).ToDictionary(t => t.v, t => t.i);
        var rankY = posts2.Where(q => !AlongX(q)).Select(q => Math.Round(q.YMin * 1e9)).Distinct().Order().Select((v, i) => (v, i)).ToDictionary(t => t.v, t => t.i);
        // a PMS-3 stacked region's rim: a post cell touching (edge or corner) a merged cell on its level
        var stackCells = mesh.Cells.Where(q => q.Stack >= 0).ToList();
        bool TouchesStack(PlanarCell q)
        {
            const double tol = 1e-9;
            foreach (var t in stackCells)
                if (t.LayerIndex == q.LayerIndex && t.XMin <= q.XMax + tol && q.XMin <= t.XMax + tol && t.YMin <= q.YMax + tol && q.YMin <= t.YMax + tol)
                    return true;
            return false;
        }
        var bases = new List<PlanarBasis>(mesh.Bases.Count);
        int kept = 0, dropped = 0;
        foreach (var b in mesh.Bases)
        {
            if (!IsPost(b)) { bases.Add(b); continue; }
            var cell = mesh.Cells[b.CellA];
            double cx = 0.5 * (cell.XMin + cell.XMax), cy = 0.5 * (cell.YMin + cell.YMax);
            bool keep = c.K == 1 || InZone(zone, cx * S, cy * S) || (KeepRim && TouchesStack(cell));
            if (!keep && c.GapUm > 0)
            {
                // a lattice every GapUm along the run: keep the cell that contains a lattice point
                double lo = (AlongX(cell) ? cell.XMin : cell.YMin) * 1e6, hi = (AlongX(cell) ? cell.XMax : cell.YMax) * 1e6;
                keep = Math.Floor(hi / c.GapUm) > Math.Floor(lo / c.GapUm);
            }
            if (!keep && c.K != int.MaxValue)
            {
                int rank = AlongX(cell) ? rankX[Math.Round(cell.XMin * 1e9)] : rankY[Math.Round(cell.YMin * 1e9)];
                keep = rank % c.K!.Value == 0;
            }
            if (keep) { bases.Add(b); kept++; } else dropped++;
        }
        var keptX = bases.Where(IsPost).Select(b => mesh.Cells[b.CellA]).Where(AlongX).Select(q => 0.5 * (q.XMin + q.XMax)).Distinct().Order().ToList();
        LastGapUm = keptX.Count > 1 ? keptX.Zip(keptX.Skip(1), (a, b) => (b - a) * 1e6).Max() : double.NaN;
        return (mesh with { Bases = bases }, kept, dropped);
    }

    internal static double LastGapUm = double.NaN;

    /// <summary>C2: keep every vertical basis on a PMS-3 stacked region's rim (BST_KEEPRIM=off to drop them too).</summary>
    private static bool KeepRim => Environment.GetEnvironmentVariable("BST_KEEPRIM") == "on";

    private static PathD Dot(double x, double y) => Clipper.MakePath(new[] { x - 0.01, y - 0.01, x + 0.01, y - 0.01, x + 0.01, y + 0.01, x - 0.01, y + 0.01 });

    private static PathsD Paths(IEnumerable<PlanarPolygon> ps)
    {
        var r = new PathsD();
        foreach (var q in ps)
        {
            r.Add(new PathD(q.Outer.Select(v => new PointD(v.X * S, v.Y * S))));
            foreach (var h in q.HoleRings) r.Add(new PathD(h.Select(v => new PointD(v.X * S, v.Y * S))));
        }
        return Clipper.Union(r, new PathsD(), FillRule.NonZero, 6);
    }

    private static bool InZone(PathsD zone, double x, double y)
    {
        int wind = 0;
        foreach (var path in zone)
            if (Clipper.PointInPolygon(new PointD(x, y), path) != PointInPolygonResult.IsOutside) wind += Clipper.IsPositive(path) ? 1 : -1;
        return wind != 0;
    }

    /// <summary>The length of the post-footprint chord through (x, y) along x or y (crossings of every ring).</summary>
    private static double Chord(List<IReadOnlyList<EmPoint>> rings, double x, double y, bool alongX)
    {
        var cuts = new List<double>();
        foreach (var r in rings)
            for (int i = 0; i < r.Count; i++)
            {
                var a = r[i]; var b = r[(i + 1) % r.Count];
                double a0 = alongX ? a.Y : a.X, b0 = alongX ? b.Y : b.X, t0 = alongX ? y : x;
                if ((a0 <= t0) == (b0 <= t0)) continue;
                double t = (t0 - a0) / (b0 - a0);
                cuts.Add(alongX ? a.X + t * (b.X - a.X) : a.Y + t * (b.Y - a.Y));
            }
        cuts.Sort();
        double at = alongX ? x : y;
        for (int i = 0; i + 1 < cuts.Count; i += 2)
            if (cuts[i] <= at && at <= cuts[i + 1]) return cuts[i + 1] - cuts[i];
        return 0;
    }

    // ── count / dc / solve ────────────────────────────────────────────────────────────────────────

    private static string Counts(Built b)
    {
        var m = b.Mesh;
        int h1 = m.Bases.Count(x => x.Direction != PlanarBasisDirection.Z && x.LayerIndex == 0);
        int h2 = m.Bases.Count(x => x.Direction != PlanarBasisDirection.Z && x.LayerIndex == 1);
        int z = m.Bases.Count(x => x.Direction == PlanarBasisDirection.Z);
        return $"N {m.Bases.Count} (level0 {h1}, level1 {h2}, vertical {z}: post kept {b.Kept}, dropped {b.Dropped})";
    }

    private static void Count(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var c = Parse(cfg);
        var b = Build(l, c);
        long bytes = PlanarSystem.ResidentBytes(b.Mesh);
        Console.WriteLine($"{cell} [{cfg}]: {Counts(b)}, cells {b.Mesh.Cells.Count}, band {b.Report.BandElements}, " +
                          $"stacked regions {b.Report.StackedRegionCount} (saved {b.Report.StackedUnknownsSaved}), " +
                          $"resident {bytes / 1e9:F2} GB a point, mesh {b.MeshS:F1} s");
        {
            var gx = b.Mesh.GridX; var gy = b.Mesh.GridY;
            var wx = gx.Zip(gx.Skip(1), (a, q) => (q - a) * 1e6).ToList(); var wy = gy.Zip(gy.Skip(1), (a, q) => (q - a) * 1e6).ToList();
            var cw = b.Mesh.Cells.Where(q => !q.IsBlock || true).Select(q => (q.XMax - q.XMin) * 1e6).ToList();
            Console.WriteLine($"    grid: {wx.Count} x cells {wx.Min():F2}–{wx.Max():F2} µm, {wy.Count} y cells {wy.Min():F2}–{wy.Max():F2} µm; longest cell along x {cw.Max():F1} µm; " +
                              $"x gridlines {string.Join(" ", gx.Select(v => (v * 1e6).ToString("F0", Inv)))}");
        }
        if (c.Aim)
        {
            var e = PlanarNearFieldEstimate.For(b.Mesh, b.Problem.Slab.HeightM);
            Console.WriteLine($"    accelerated: N_z {e.VerticalUnknowns}, near entries {e.NearEntries:N0}, resident {e.ResidentBytes / 1e9:F2} GB, " +
                              $"peak {e.PeakBytes / 1e9:F2} GB, factor {e.FactorBytes / 1e9:F2} GB" + (e.FactorNonZeros is null ? " (factor a floor)" : ""));
        }
        if (c.Tl)
            foreach (var f in b.Report.AllFindings.Select(x => x.ToString()).Where(t => t.Contains("transmission-line", StringComparison.OrdinalIgnoreCase) || t.Contains("pitch", StringComparison.OrdinalIgnoreCase)).Take(3))
                Console.WriteLine("    " + (f.Length > 600 ? f[..600] + "…" : f));
    }

    private static double DcR12(Built b, Bst.Loaded l)
    {
        var ports = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        var r = PlanarDcSolve.Solve(b.Problem, b.Mesh, ports);
        return -1 / r.Y[0, 1].Real;
    }

    private static void Dc(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var b = Build(l, Parse(cfg));
        Console.WriteLine($"{cell} [{cfg}]: {Counts(b)}, DC R12 {DcR12(b, l) * 1e3:F3} mΩ");
    }

    private static void Solve(string cell, string cfg, string ghz)
    {
        var l = Bst.Load(cell);
        var c = Parse(cfg);
        double[] f = ghz.Split(',').Select(s => double.Parse(s, Inv) * 1e9).ToArray();
        var sw = Stopwatch.StartNew();
        var b = Build(l, c);
        double r12 = DcR12(b, l);
        var st = Bst.SolveSettings(false);
        if (c.Aim) st = st with { Fill = (st.Fill ?? PlanarFillSettings.Default) with { Aim = PlanarAimSettings.Default } };
        var resolved = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        var r = PlanarSolve.Run(b.Problem, b.Mesh, resolved, f, st, null, []);
        double total = sw.Elapsed.TotalSeconds;
        var rec = new Dictionary<string, object?>
        {
            ["cell"] = cell, ["cfg"] = cfg, ["N"] = r.UnknownCount, ["kept"] = b.Kept, ["dropped"] = b.Dropped, ["gapUm"] = double.IsNaN(LastGapUm) ? null : LastGapUm,
            ["residentGB"] = PlanarSystem.ResidentBytes(b.Mesh) / 1e9, ["dcR12"] = r12, ["meshS"] = b.MeshS, ["wallS"] = total,
            ["points"] = r.Points.Select(pt => new Dictionary<string, object?>
            {
                ["f"] = pt.FrequencyHz, ["S"] = Bst.Mat(pt.S), ["dutMs"] = pt.DutMs,
            }).ToList(),
            ["notes"] = r.Notes.Where(t => t.Length < 600).ToList(),
        };
        string outPath = Environment.GetEnvironmentVariable("BST_OUT") ?? Path.Combine(Bst.Ws, "..", "bst8-results.jsonl");
        File.AppendAllText(outPath, JsonSerializer.Serialize(rec) + "\n");
        Console.Error.WriteLine($"{cell} [{cfg}]: {Counts(b)}, DC {r12 * 1e3:F3} mΩ, {total:F1} s");
    }
}

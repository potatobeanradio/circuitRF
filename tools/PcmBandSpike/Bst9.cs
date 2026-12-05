// BST-9 — the band on both levels of a via-stacked line (docs/briefs/brief-bst-9-two-level-band.md), Part A.
// Release only; one solve at a time, under a memory watchdog.
//
//   --bst9 fixtures                       writes the rotated stacked lines R<deg> (1 mm oblique) and R<deg>_05 (0.5 mm)
//   --bst9 count <cell> <cfg>[,<cfg>…]    N (Metal1 / Metal2 / grid verticals / band verticals), band elements, mesh time
//   --bst9 solve <cell> <cfg> <GHz,..>    one de-embedded solve (raw S kept beside it) plus DC R12; a JSON line to $BST_OUT
//   --bst9 dc <cell> <cfg>[,<cfg>…]       DC R12 only
//   --bst9 fillcheck <cell>               on a Manhattan post: the band-vertical fill against the grid fill's own entries
//
// A cfg is '+'-joined tokens over the PRODUCT mesh (Band, stacked regions, local grid, post sheet Lower, post verticals
// every λ_g/15, 4 across):
//   today   the product mesh as shipped (a stacked line's band is vetoed: staircased)
//   v1      the two-level band, verticals on grid cells only
//   v2      the two-level band, verticals on band elements too (BST-8's thinning chooses among them)
//   a<n>    Min cells across;  pv<n>  post verticals per λ_g (0 = every one)
//   p1|p2|p3  BST-12: the band against PMS-3 (PlanarBandMesh.StackedVsBandForSpike)

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Clipper2Lib;
using CircuitRF.Design.Layout;
using CircuitRF.Engine.Mom;

internal static class Bst9
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "fixtures": Fixtures(); break;
            case "count": foreach (var c in rest[1].Split(',')) Count(rest[0], c); break;
            case "solve": Solve(rest[0], rest[1], rest[2]); break;
            case "dc": foreach (var c in rest[1].Split(',')) Dc(rest[0], c); break;
            case "meshcheck": MeshCheck(rest[0], rest[1]); break;
            case "dcatoms": foreach (var c in rest[1].Split(',')) DcAtoms(rest[0], c); break;
            case "quadcheck": QuadCheck(rest[0], rest[1], rest.Length > 2 ? double.Parse(rest[2], Inv) * 1e9 : 30e9); break;
            case "edgecheck": EdgeCheck(rest[0], rest[1]); break;
            case "regions": Regions(rest[0], rest[1], double.Parse(rest[2], Inv), double.Parse(rest[3], Inv)); break;
            case "dcfull": foreach (var c in rest[1].Split(',')) DcFull(rest[0], c); break;
            case "fillcheck": FillCheck(rest[0], rest.Length > 1 ? double.Parse(rest[1], Inv) * 1e9 : 20e9); break;
            default: Console.Error.WriteLine("--bst9 fixtures | count | solve | dc"); break;
        }
    }

    // ── fixtures ──────────────────────────────────────────────────────────────────────────────────

    internal const double W = 20, Feed = 350;

    /// <summary>The centre-line polyline offset by ±h with mitred joints (PCM-3's ZLine), CCW.</summary>
    internal static List<(double X, double Y)> Offset((double X, double Y)[] c, double h)
    {
        var left = new List<(double, double)>(); var right = new List<(double, double)>();
        for (int i = 0; i < c.Length; i++)
        {
            var dIn = i > 0 ? Unit(c[i].X - c[i - 1].X, c[i].Y - c[i - 1].Y) : Unit(c[1].X - c[0].X, c[1].Y - c[0].Y);
            var dOut = i < c.Length - 1 ? Unit(c[i + 1].X - c[i].X, c[i + 1].Y - c[i].Y) : dIn;
            var nIn = (-dIn.Y, dIn.X); var nOut = (-dOut.Y, dOut.X);
            var bis = Unit(nIn.Item1 + nOut.Item1, nIn.Item2 + nOut.Item2);
            double k = h / (bis.X * nIn.Item1 + bis.Y * nIn.Item2);
            left.Add((c[i].X + k * bis.X, c[i].Y + k * bis.Y)); right.Add((c[i].X - k * bis.X, c[i].Y - k * bis.Y));
        }
        right.Reverse();
        return [.. right, .. left];   // CCW: along the right side backwards, then the left side forwards — reversed below
    }

    private static (double X, double Y) Unit(double x, double y) { double n = Math.Sqrt(x * x + y * y); return (x / n, y / n); }

    /// <summary>A Manhattan feed, an oblique stacked section of length <paramref name="len"/> at <paramref name="deg"/>,
    /// a Manhattan feed; Metal1 = Metal2, the post the outline inset by the enclosure everywhere.</summary>
    internal static (double X, double Y)[] Centre(double deg, double len)
    {
        double th = deg * Math.PI / 180;
        var c1 = (Feed, 0.0);
        var c2 = (Feed + len * Math.Cos(th), len * Math.Sin(th));
        var c3 = (c2.Item1 + Feed, c2.Item2);
        return deg == 0 ? [(0, 0), c3] : [(0, 0), c1, c2, c3];
    }

    private static void Fixtures()
    {
        foreach (double deg in new[] { 0.0, 15, 30, 45 })
            foreach (var (suffix, len) in new[] { ("", 1000.0), ("_05", 500.0) })
            {
                string cell = $"R{deg:F0}{suffix}";
                var c = Centre(deg, len);
                var ring = Offset(c, W / 2);
                var path = new PathD(ring.Select(p => new PointD(p.X, p.Y)));
                if (!Clipper.IsPositive(path)) path.Reverse();
                var post = Clipper.InflatePaths(new PathsD { path }, -Bst.Enclosure, JoinType.Miter, EndType.Polygon, 4, 6);
                var v = Bst.View();
                var pts = path.Select(p => (p.x, p.y)).ToArray();
                v.Shapes.Add(Bst.Poly(Bst.M1, pts));
                v.Shapes.Add(Bst.Poly(Bst.M2, pts));
                v.Shapes.Add(Bst.Poly(Bst.Via, post[0].Select(p => (p.x, p.y))));
                v.Shapes.Add(Bst.Port(1, 0, 0, LayoutRotation.R0, Bst.M1));
                v.Shapes.Add(Bst.Port(2, c[^1].X, c[^1].Y, LayoutRotation.R180, Bst.M1));
                Directory.CreateDirectory(Path.Combine(Bst.Ws, cell, "layout"));
                Bst.Save(cell, v, $"F1's stacked cross-section, {Feed} µm feeds along x, {len} µm at {deg}°");
            }
    }

    // ── configurations ────────────────────────────────────────────────────────────────────────────

    internal sealed record Cfg(string Text, int Mode, int Across, int Pv, bool Staircase, int Rule = 0, bool NoPost = false);

    internal static Cfg Parse(string s)
    {
        int mode = 0, across = 4, pv = 15, rule = 0; bool st = false, nopost = false;
        foreach (var t in s.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (t == "today") mode = 0;
            else if (t == "v1") throw new ArgumentException("v1 was BST-9's spike; BST-12 builds V2 only");
            else if (t == "v2") mode = 2;
            else if (t == "st") st = true;
            else if (t == "nopost") nopost = true;   // BST-12: the band ignores the post outlines
            else if (t == "p2") rule = 2;   // BST-12: the band against PMS-3 — P2 is the rule built; P1/P3 were the spike's
            else if (t is "p1" or "p3") throw new ArgumentException("p1/p3 were BST-12's spike; the build is P2");
            else if (t.StartsWith("pv", StringComparison.Ordinal)) pv = int.Parse(t[2..], Inv);
            else if (t[0] == 'a') across = int.Parse(t[1..], Inv);
            else throw new ArgumentException("unknown cfg token " + t);
        }
        return new Cfg(s, mode, across, pv, st, rule, nopost);
    }

    internal static PlanarMeshSettings Settings(Bst.Loaded l, Cfg c)
        => l.Setup.PlanarMesh with
        {
            Auto = false,
            BoundaryCells = c.Staircase ? PlanarBoundaryCells.Staircase : PlanarBoundaryCells.Band,
            MinCellsAcrossConductor = c.Across,
            LocalGrid = Environment.GetEnvironmentVariable("BST_LOCAL") != "off",
            StackedRegions = Environment.GetEnvironmentVariable("BST_PMS3") != "off",
            PostSheet = Enum.Parse<PlanarPostSheet>(Environment.GetEnvironmentVariable("BST_POST") ?? "Lower", ignoreCase: true),
            PostVerticalsPerWavelength = c.Pv,
            TwoLevelBand = c.Mode == 2,   // BST-12: the setting replaced the BST-9 seam
            // the machine limit a run through EmRunService is handed (CAP-1), so a 6-across mesh is not held to the 10,000 fallback
            MemoryLimitBytes = 12_000_000_000,
        };

    internal static Bst.Built Build(Bst.Loaded l, Cfg c, bool deembed, out double meshS)
    {
        PlanarBandMesh.PostOutlinesIgnoredForTest = c.NoPost;
        // BST-13 — BST13_WALLTOL=off: exactly anti-parallel walls only (BST-12's mesh); BST13_METHOD=0: the product rule
        PlanarBandMesher.NearParallelWallsOffForTest = Environment.GetEnvironmentVariable("BST13_WALLTOL") == "off";
        PlanarBandFill.BandScaleImagesOffForTest = Environment.GetEnvironmentVariable("BST13_METHOD") == "0";
        var sw = Stopwatch.StartNew();
        var b = Bst.Build(l, Environment.GetEnvironmentVariable("BST_MODEL") ?? "full", Settings(l, c), deembed);
        meshS = sw.Elapsed.TotalSeconds;
        return b;
    }

    private static string Counts(PlanarMesh m)
    {
        int h0 = m.Bases.Count(x => x.Direction != PlanarBasisDirection.Z && x.LayerIndex == 0);
        int h1 = m.Bases.Count(x => x.Direction != PlanarBasisDirection.Z && x.LayerIndex == 1);
        int gz = m.Bases.Count(x => x.Direction == PlanarBasisDirection.Z && !PlanarBandMesh.IsBandVertical(m, x));
        int bz = m.Bases.Count(x => PlanarBandMesh.IsBandVertical(m, x));
        int be = m.Cells.Count(x => x.IsBand);
        return $"N {m.Bases.Count} (level0 {h0}, level1 {h1}, grid verticals {gz}, band verticals {bz}), band elements {be}";
    }

    private static void Count(string cell, string cfg)
    {
        PlanarBandMesher.NearParallelWallsOffForTest = Environment.GetEnvironmentVariable("BST13_WALLTOL") == "off";
        var l = Bst.Load(cell);
        var c = Parse(cfg);
        var b = Build(l, c, deembed: false, out double meshS);
        string? stair = b.Report.AllFindings.Select(x => x.ToString()).FirstOrDefault(t => t.Contains("STAIRCASED", StringComparison.Ordinal));
        Console.WriteLine($"{cell} [{cfg}]: {Counts(b.Mesh)}, cells {b.Mesh.Cells.Count}, mesh {meshS:F1} s, " +
                          $"resident {PlanarSystem.ResidentBytes(b.Mesh) / 1e9:F2} GB a point, factor ≈ {SurfaceMesher.EstimatedFactorTime(b.Mesh.Bases.Count)}" +
                          (stair is null ? "" : "  — STAIRCASED note"));
        if (Environment.GetEnvironmentVariable("BST_NOTES") == "on")
            foreach (var f in b.Report.AllFindings) Console.WriteLine("    " + f);
    }

    private static double DcR12(Bst.Built b, Bst.Loaded l)
    {
        var ports = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        var r = PlanarDcSolve.Solve(b.Meshed, b.Mesh, ports);
        return -1 / r.Y[0, 1].Real;
    }

    internal static void Dc(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var b = Build(l, Parse(cfg), deembed: false, out _);
        Console.WriteLine($"{cell} [{cfg}]: {Counts(b.Mesh)}, DC R12 {DcR12(b, l) * 1e3:F3} mΩ");
        if (Environment.GetEnvironmentVariable("BST_NOTES") == "on")
            foreach (var t in PlanarDcSolve.Solve(b.Meshed, b.Mesh, PlanarPorts.ResolveAll(b.Mesh, l.Ports)).Notes) Console.WriteLine("   " + t);
    }

    internal static void Solve(string cell, string cfg, string ghz, string? tag = null)
    {
        var l = Bst.Load(cell);
        var c = Parse(cfg);
        double[] f = ghz.Split(',').Select(s => double.Parse(s, Inv) * 1e9).ToArray();
        bool deembed = Environment.GetEnvironmentVariable("BST_RAW") != "on";
        var sw = Stopwatch.StartNew();
        var b = Build(l, c, deembed, out double meshS);
        double r12 = DcR12(b, l);
        var resolved = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        var r = PlanarSolve.Run(b.Meshed, b.Mesh, resolved, f, Bst.SolveSettings(deembed), null, b.Leads);
        double total = sw.Elapsed.TotalSeconds;
        var m = b.Mesh;
        var rec = new Dictionary<string, object?>
        {
            ["cell"] = cell, ["cfg"] = tag ?? cfg, ["N"] = r.UnknownCount, ["deembed"] = deembed,
            ["bandElements"] = m.Cells.Count(x => x.IsBand),
            ["gridVerticals"] = m.Bases.Count(x => x.Direction == PlanarBasisDirection.Z && !PlanarBandMesh.IsBandVertical(m, x)),
            ["bandVerticals"] = m.Bases.Count(x => PlanarBandMesh.IsBandVertical(m, x)),
            ["dcR12"] = r12, ["meshS"] = meshS, ["wallS"] = total,
            ["staircased"] = b.Report.AllFindings.Any(x => x.ToString().Contains("STAIRCASED", StringComparison.Ordinal)),
            ["points"] = r.Points.Select(pt => new Dictionary<string, object?>
            {
                ["f"] = pt.FrequencyHz, ["S"] = Bst.Mat(pt.S), ["Raw"] = Bst.Mat(pt.RawS), ["dutMs"] = pt.DutMs,
                ["fitMs"] = pt.KernelFitMs, ["calMs"] = pt.CalibrationMs,
            }).ToList(),
            ["notes"] = r.Notes.Where(t => t.Length < 600).ToList(),
        };
        string outPath = Environment.GetEnvironmentVariable("BST_OUT") ?? Path.Combine(Bst.Ws, "..", "bst9-results.jsonl");
        File.AppendAllText(outPath, JsonSerializer.Serialize(rec) + "\n");
        Console.Error.WriteLine($"{cell} [{cfg}]: {Counts(m)}, DC {r12 * 1e3:F3} mΩ, {total:F1} s");
    }

    /// <summary>The band-vertical code applied to GRID vias (a Manhattan post, today's mesh, local grid off) against the
    /// grid fill's own entries: ẑẑ (vector + scalar), and ẑ against every horizontal basis.</summary>
    private static void FillCheck(string cell, double f)
    {
        Environment.SetEnvironmentVariable("BST_LOCAL", "off");
        var l = Bst.Load(cell);
        var b = Build(l, Parse("today"), deembed: false, out _);
        var mesh = b.Mesh;
        var cores = PlanarBandFill.BuildCores(mesh);
        var set = PlanarFrequencyKernel.Fit(b.Meshed, f).Set!.For(cores.GridCores);
        var levels = PlanarLevels.From(b.Meshed);
        double w = 2 * Math.PI * f;
        var sw = Stopwatch.StartNew();
        var g = PlanarFill.FillMultiLevelLower(cores.GridCores, set, levels, w);
        double gridS = sw.Elapsed.TotalSeconds;
        var pr = PlanarBandFill.Pairings(cores, set, levels);
        var bv = new PlanarBandFill.BandVerticals(cores, set, levels, pr, w);
        int n = mesh.Bases.Count;
        var vias = Enumerable.Range(0, n).Where(i => mesh.Bases[i].Direction == PlanarBasisDirection.Z).ToArray();
        var hor = Enumerable.Range(0, n).Where(i => mesh.Bases[i].Direction != PlanarBasisDirection.Z).ToArray();
        var rng = new Random(9);
        var zz = (from i in vias from j in vias where j <= i select (i, j)).OrderBy(_ => rng.Next()).Take(400).ToList();
        foreach (int v in vias) zz.Add((v, v));
        var zx = (from v in vias from h in hor select (v, h)).OrderBy(_ => rng.Next()).Take(1500).ToArray();
        double Rel(IEnumerable<(Complex Got, Complex Want)> e, out double scale)
        {
            var list = e.ToList();
            scale = list.Max(t => t.Want.Magnitude);
            return list.Max(t => (t.Got - t.Want).Magnitude) / scale;
        }
        sw.Restart();
        var zzE = zz.AsParallel().Select(t => (bv.VerticalPair(t.i, t.j), g.Lower(cores.GridBasisOf[t.i], cores.GridBasisOf[t.j]))).ToList();
        double zzS = sw.Elapsed.TotalSeconds; sw.Restart();
        var zxE = zx.AsParallel().Select(t => (bv.Entry(t.v, t.h), g.Lower(cores.GridBasisOf[t.v], cores.GridBasisOf[t.h]))).ToList();
        double zxS = sw.Elapsed.TotalSeconds;
        // the diagonal alone, which is where a prism or a self moment would go wrong
        var diag = zzE.Skip(zz.Count - vias.Length).ToList();
        double rz = Rel(zzE, out double sz), rd = Rel(diag, out _), rx = Rel(zxE, out double sx);
        double worstDiag = diag.Max(t => ((t.Item1 - t.Item2) / t.Item2).Magnitude);
        Console.WriteLine($"{cell} @ {f / 1e9:F0} GHz: N {n}, {vias.Length} vias; grid fill {gridS:F1} s");
        Console.WriteLine($"  ẑẑ {zz.Count} pairs: worst |Δ| {rz:E2} of max |Z| {sz:E3}; diagonal worst relative {worstDiag:E2} ({zzS:F1} s)");
        Console.WriteLine($"  ẑ×horizontal {zx.Length} pairs: worst |Δ| {rx:E2} of max |Z| {sx:E3} ({zxS:F1} s)");
    }

    /// <summary>Diagnostics: the longest basis (centroid to centroid) and every element whose sheet resistance reads 0.</summary>
    private static void MeshCheck(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var b = Build(l, Parse(cfg), deembed: false, out _);
        var m = b.Mesh;
        var lens = m.Bases.Select((x, i) =>
        {
            var a = m.Cells[x.CellA]; var c = m.Cells[x.CellB];
            double d = Math.Sqrt(Math.Pow(a.CentroidX - c.CentroidX, 2) + Math.Pow(a.CentroidY - c.CentroidY, 2));
            return (i, d, x);
        }).OrderByDescending(t => t.d).Take(8);
        foreach (var (i, d, x) in lens)
            Console.WriteLine($"basis {i} {x.Direction} L{x.LayerIndex} cells {x.CellA}->{x.CellB} {d * 1e6:F2} µm  A({m.Cells[x.CellA].CentroidX * 1e6:F1},{m.Cells[x.CellA].CentroidY * 1e6:F1}) band {m.Cells[x.CellA].IsBand}/{m.Cells[x.CellB].IsBand}");
        var areas = m.Cells.Where(c => c.IsBand).Select(c => c.Area).ToList();
        Console.WriteLine($"band elements {areas.Count}, area total {areas.Sum() * 1e12:F1} µm², min {areas.Min() * 1e12:G3} µm²; cells total area {m.Cells.Sum(c => c.Area) * 1e12:F0} µm²");
        Console.WriteLine($"films {m.Films.Count}, stacks {m.Stacks.Count}, band elements with Stack ≥ 0: {m.Cells.Count(c => c.IsBand && c.Stack >= 0)}, with Film ≥ 0: {m.Cells.Count(c => c.IsBand && c.Film >= 0)}");
        var cond = PlanarConductors.FindSeveredConductors(b.Meshed, m, PlanarPorts.ResolveAll(m, l.Ports));
        Console.WriteLine($"severed: {cond.Count}");
        // the DC solve's Gram against the fill's, on every pair of bases sharing a band element
        var cores = PlanarBandFill.BuildCores(m);
        var halves = m.Bases.Select(x => x.Direction == PlanarBasisDirection.Z ? ((PlanarBasisHalf, PlanarBasisHalf)?)null : PlanarBasisFunctions.HalfSupports(m, x)).ToArray();
        var on = new Dictionary<int, List<int>>();
        for (int i = 0; i < m.Bases.Count; i++)
            if (m.Bases[i].IsEdge)
                foreach (int cc in new[] { m.Bases[i].CellA, m.Bases[i].CellB })
                    (on.TryGetValue(cc, out var li) ? li : on[cc] = []).Add(i);
        double worst = 0; int pairs = 0; string at = "";
        foreach (var (cc, li) in on)
            foreach (int i in li) foreach (int j in li)
            {
                if (j < i) continue;
                double dc = 0;
                var (ia, ib) = halves[i]!.Value; var (ja, jb) = halves[j]!.Value;
                foreach (var hi in new[] { ia, ib }) foreach (var hj in new[] { ja, jb }) dc += PlanarHalfGram.Overlap(hi, hj);
                double fill = PlanarBandFill.GramEntry(cores, i, j);
                pairs++;
                double d = Math.Abs(dc - fill) / Math.Sqrt(Math.Abs(PlanarBandFill.GramEntry(cores, i, i) * PlanarBandFill.GramEntry(cores, j, j)));
                if (d > worst) { worst = d; at = $"{i},{j}: dc {dc:G5} fill {fill:G5}"; }
            }
        foreach (var (i, d, x) in lens.Take(3))
        {
            var a = m.Cells[x.CellA]; var c = m.Cells[x.CellB];
            double L = d, w = a.Area / d;
            Console.WriteLine($"basis {i}: area A {a.Area * 1e12:F2} µm², B {c.Area * 1e12:F2} µm², ring A {a.Shape!.Ring.Count} vertices, L {L * 1e6:F2} µm, w {w * 1e6:F3} µm; " +
                              $"Gram {PlanarBandFill.GramEntry(cores, i, i):G6} vs 2L/(3w) {2 * L / (3 * w):G6}");
            Console.WriteLine("   ring A: " + string.Join(" ", a.Shape.Ring.Select(p => $"({p.X * 1e6:F2},{p.Y * 1e6:F2})")));
            Console.WriteLine($"   edge {x.EdgeStart!.Value.X * 1e6:F2},{x.EdgeStart.Value.Y * 1e6:F2} → {x.EdgeEnd!.Value.X * 1e6:F2},{x.EdgeEnd.Value.Y * 1e6:F2}");
        }
        Console.WriteLine($"Gram, {pairs} band pairs: worst relative {worst:E2} at {at}");
    }
    /// <summary>An independent DC check: every in-plane basis a Galerkin branch (R = Rs·⟨f_m, f_n⟩ over every cell),
    /// one node per cell, no lumping and no two-point resistors; R between the two ports' terminals.</summary>
    private static void DcFull(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var b = Build(l, Parse(cfg), deembed: false, out _);
        var m = b.Mesh;
        var lay = b.Meshed.Layers[0];
        double rs = 1.0 / (lay.SigmaSm * lay.ThicknessM);
        var br = Enumerable.Range(0, m.Bases.Count)
            .Where(i => m.Bases[i].Direction != PlanarBasisDirection.Z && !m.Bases[i].AttachesToGround && m.Bases[i].LayerIndex == 0).ToArray();
        var halves = br.Select(i => PlanarBasisFunctions.HalfSupports(m, m.Bases[i])).ToArray();
        var on = new Dictionary<int, List<(int K, PlanarBasisHalf H)>>();
        for (int k = 0; k < br.Length; k++)
            foreach (var h in new[] { halves[k].A, halves[k].B })
                (on.TryGetValue(h.CellIndex, out var li) ? li : on[h.CellIndex] = []).Add((k, h));
        // terminals
        var ports = PlanarPorts.ResolveAll(m, l.Ports);
        int[] TermCells(PlanarPortResolution p)
        {
            bool low = p.IncidenceSign > 0;
            return p.BasisIndices.Select(bi => { var x = m.Bases[bi]; return x.AttachesToGround ? x.CellA : (low ? x.CellA : x.CellB); }).Distinct().ToArray();
        }
        var t1 = TermCells(ports[0]).ToHashSet(); var t2 = TermCells(ports[1]).ToHashSet();
        // node unknowns: every cell not in a terminal
        var nodeIx = new int[m.Cells.Count]; int nn = 0;
        for (int c = 0; c < m.Cells.Count; c++) nodeIx[c] = t1.Contains(c) || t2.Contains(c) ? -1 : nn++;
        double Pot(int c) => t1.Contains(c) ? 1.0 : 0.0;
        int n = nn + br.Length;
        var tri = new CSparse.Storage.CoordinateStorage<double>(n, n, br.Length * 40);
        var rhs = new double[n];
        for (int k = 0; k < br.Length; k++)
        {
            var x = m.Bases[br[k]];
            int row = nn + k;
            // branch row: Σ R I − φ_A + φ_B = 0  (fixed potentials to the RHS)
            int ia = nodeIx[x.CellA], ib = nodeIx[x.CellB];
            if (ia >= 0) { tri.At(row, ia, -1); tri.At(ia, row, 1); } else rhs[row] += Pot(x.CellA);
            if (ib >= 0) { tri.At(row, ib, 1); tri.At(ib, row, -1); } else rhs[row] -= Pot(x.CellB);
        }
        foreach (var (c, li) in on)
            foreach (var (k1, h1) in li) foreach (var (k2, h2) in li)
            {
                double g = rs * PlanarHalfGram.Overlap(h1, h2);
                if (g != 0) tri.At(nn + k1, nn + k2, g);
            }
        var csc = CSparse.Double.SparseMatrix.OfIndexed(tri);
        var perm = CSparse.Ordering.AMD.Generate(csc, CSparse.ColumnOrdering.MinimumDegreeAtPlusA);
        var lu = CSparse.Double.Factorization.SparseLU.Create(csc, perm, 1.0);
        var sol = new double[n];
        lu.Solve(rhs, sol);
        // current into terminal 2
        double i2 = 0;
        for (int k = 0; k < br.Length; k++)
        {
            var x = m.Bases[br[k]];
            if (t2.Contains(x.CellB) && !t2.Contains(x.CellA)) i2 += sol[nn + k];
            if (t2.Contains(x.CellA) && !t2.Contains(x.CellB)) i2 -= sol[nn + k];
        }
        if (Environment.GetEnvironmentVariable("BST_PROFILE") == "on")
        {
            var bins = new SortedDictionary<int, (double S, int N, int Band)>();
            for (int c = 0; c < m.Cells.Count; c++)
            {
                if (m.Cells[c].LayerIndex != 0) continue;
                double phi = nodeIx[c] >= 0 ? sol[nodeIx[c]] : Pot(c);
                int key = (int)Math.Floor(m.Cells[c].CentroidX * 1e6 / 50);
                var v = bins.GetValueOrDefault(key);
                bins[key] = (v.S + phi, v.N + 1, v.Band + (m.Cells[c].IsBand ? 1 : 0));
            }
            foreach (var (k, v) in bins) Console.WriteLine($"   x {k * 50,6} µm: φ {v.S / v.N:F4} over {v.N} cells ({v.Band} band)");
        }
        if (Environment.GetEnvironmentVariable("BST_CUT") is { } cutDeg)
        {
            double th = double.Parse(cutDeg, Inv) * Math.PI / 180;
            double len = cell.EndsWith("_05") ? 500 : 1000;
            static bool In(IReadOnlyList<EmPoint> r, double x, double y)
            {
                bool inside = false;
                for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
                    if ((r[i].Y > y) != (r[j].Y > y) && x < (r[j].X - r[i].X) * (y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) inside = !inside;
                return inside;
            }
            bool dump = false; int lastCell = -1;
            double CutCurrent(double px, double py, double nx, double ny)
            {
                double tx = -ny, ty = nx, ds = 0.01e-6, sum = 0;
                for (double sv = -12e-6; sv <= 12e-6; sv += ds)
                {
                    double x = px + sv * tx, y = py + sv * ty;
                    for (int c = 0; c < m.Cells.Count; c++)
                    {
                        var ce = m.Cells[c];
                        if (ce.LayerIndex != 0 || !on.ContainsKey(c)) continue;
                        bool inside = ce.Shape is { } sh ? In(sh.Ring, x, y) : x >= ce.XMin && x < ce.XMax && y >= ce.YMin && y < ce.YMax;
                        if (!inside) continue;
                        if (dump && c != lastCell)
                        {
                            lastCell = c;
                            Console.WriteLine($"     s {sv * 1e6:F2} µm: cell {c} band {ce.IsBand} ring {(ce.Shape?.Ring.Count ?? 4)} area {ce.Area * 1e12:F2} µm² halves " +
                                string.Join(" ", on[c].Select(t => $"[b{br[t.K]} {m.Bases[br[t.K]].Direction} I={sol[nn + t.K]:F3} in={In(t.H.Ring, x, y)} ring{t.H.Ring.Count} A={t.H.Area * 1e12:F2}]")));
                        }
                        foreach (var (k, h) in on[c])
                        {
                            if (!In(h.Ring, x, y)) continue;
                            var (jx, jy) = h.Current.At(x, y);
                            sum += sol[nn + k] * (jx * nx + jy * ny) * ds;
                        }
                        break;
                    }
                }
                return sum;
            }
            dump = Environment.GetEnvironmentVariable("BST_DUMP") == "on";
            if (dump) { double mx0 = (Feed + 0.5 * len * Math.Cos(th)) * 1e-6, my0 = 0.5 * len * Math.Sin(th) * 1e-6; CutCurrent(mx0, my0, Math.Cos(th), Math.Sin(th)); dump = false; }
            double mx = (Feed + 0.5 * len * Math.Cos(th)) * 1e-6, my = 0.5 * len * Math.Sin(th) * 1e-6;
            {
                double nx = Math.Cos(th), ny = Math.Sin(th);
                double Along(int c) => (m.Cells[c].CentroidX - mx) * nx + (m.Cells[c].CentroidY - my) * ny;
                double net = 0; int crossing = 0; var tally = new Dictionary<string, (double I, int N)>();
                for (int k = 0; k < br.Length; k++)
                {
                    var x = m.Bases[br[k]];
                    bool a = Along(x.CellA) < 0, bb = Along(x.CellB) < 0;
                    if (a == bb) continue;
                    double ik = a ? sol[nn + k] : -sol[nn + k];
                    net += ik; crossing++;
                    string kind = $"{(m.Cells[x.CellA].IsBand ? (m.Cells[x.CellA].Shape!.Ring.Count == 3 ? "tri" : "quad") : "grid")}-{(m.Cells[x.CellB].IsBand ? (m.Cells[x.CellB].Shape!.Ring.Count == 3 ? "tri" : "quad") : "grid")}";
                    var t = tally.GetValueOrDefault(kind); tally[kind] = (t.I + ik, t.N + 1);
                }
                Console.WriteLine($"   network flux across the centroid partition at mid: {net:F4} A over {crossing} bases: " + string.Join(", ", tally.Select(e => $"{e.Key} {e.Value.I:F4} A ({e.Value.N})")));
            }
            Console.WriteLine($"   cut current: feed {CutCurrent(175e-6, 0, 1, 0):F4} A, oblique mid {CutCurrent(mx, my, Math.Cos(th), Math.Sin(th)):F4} A, oblique 1/4 {CutCurrent((Feed + 0.25 * len * Math.Cos(th)) * 1e-6, 0.25 * len * Math.Sin(th) * 1e-6, Math.Cos(th), Math.Sin(th)):F4} A; terminal {i2:F4} A");
        }
        Console.WriteLine($"{cell} [{cfg}]: full-Galerkin DC R {1e3 / i2:F3} mΩ (terminals {t1.Count}/{t2.Count} cells, {br.Length} branches, {nn} nodes); engine {DcR12(b, l) * 1e3:F3} mΩ");
    }
    /// <summary>The independent DC solve with one potential per ATOM of a band quad that carries strip halves: the
    /// element cut along its long axis at every strip's ends, each atom a node, the atoms joined by the element's own
    /// sheet resistance along it, and every half's ±1 spread over the atoms its support covers by length.</summary>
    private static void DcAtoms(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var b = Build(l, Parse(cfg), deembed: false, out _);
        var m = b.Mesh;
        var lay = b.Meshed.Layers[0];
        double rs = 1.0 / (lay.SigmaSm * lay.ThicknessM);
        var br = Enumerable.Range(0, m.Bases.Count)
            .Where(i => m.Bases[i].Direction != PlanarBasisDirection.Z && !m.Bases[i].AttachesToGround && m.Bases[i].LayerIndex == 0).ToArray();
        var halves = br.Select(i => PlanarBasisFunctions.HalfSupports(m, m.Bases[i])).ToArray();
        var on = new Dictionary<int, List<(int K, PlanarBasisHalf H)>>();
        for (int k = 0; k < br.Length; k++)
            foreach (var h in new[] { halves[k].A, halves[k].B })
                (on.TryGetValue(h.CellIndex, out var li) ? li : on[h.CellIndex] = []).Add((k, h));
        var ports = PlanarPorts.ResolveAll(m, l.Ports);
        int[] TermCells(PlanarPortResolution p)
        {
            bool low = p.IncidenceSign > 0;
            return p.BasisIndices.Select(bi => { var x = m.Bases[bi]; return x.AttachesToGround ? x.CellA : (low ? x.CellA : x.CellB); }).Distinct().ToArray();
        }
        var t1 = TermCells(ports[0]).ToHashSet(); var t2 = TermCells(ports[1]).ToHashSet();

        // atoms: (cell, u0, u1); per cell the axis and the atom list
        var atomsOf = new Dictionary<int, (double Ox, double Oy, double Ux, double Uy, double[] Cuts, int First)>();
        int nAtoms = 0; int split = 0;
        var atomCell = new List<int>();
        for (int c = 0; c < m.Cells.Count; c++)
        {
            var ce = m.Cells[c];
            double[] cuts = [];
            double ox = 0, oy = 0, ux = 1, uy = 0;
            if (ce.IsBand && ce.Shape!.Ring.Count == 4 && on.TryGetValue(c, out var li) && li.Any(t => t.H.Area < 0.999 * ce.Area))
            {
                var r = ce.Shape.Ring;
                double l01 = double.Hypot(r[1].X - r[0].X, r[1].Y - r[0].Y), l12 = double.Hypot(r[2].X - r[1].X, r[2].Y - r[1].Y);
                var (p, q) = l01 >= l12 ? (r[0], r[1]) : (r[1], r[2]);
                double len = Math.Max(l01, l12);
                ux = (q.X - p.X) / len; uy = (q.Y - p.Y) / len;
                double U(EmPoint e) => e.X * ux + e.Y * uy;
                double lo = r.Min(U), hi = r.Max(U);
                var set = new List<double> { lo, hi };
                foreach (var (_, h) in li) { set.Add(h.Ring.Min(U)); set.Add(h.Ring.Max(U)); }
                set.Sort();
                var merged = new List<double>();
                foreach (var v in set) if (merged.Count == 0 || v - merged[^1] > 1e-6 * (hi - lo)) merged.Add(v);
                cuts = merged.ToArray();
                split++;
            }
            int na = cuts.Length >= 2 ? cuts.Length - 1 : 1;
            atomsOf[c] = (ox, oy, ux, uy, cuts, nAtoms);
            for (int a = 0; a < na; a++) atomCell.Add(c);
            nAtoms += na;
        }
        // a half's weights over its cell's atoms
        IEnumerable<(int Atom, double W)> Weights(PlanarBasisHalf h)
        {
            var (_, _, ux, uy, cuts, first) = atomsOf[h.CellIndex];
            if (cuts.Length < 2) { yield return (first, 1.0); yield break; }
            double U(EmPoint e) => e.X * ux + e.Y * uy;
            double a0 = h.Ring.Min(U), a1 = h.Ring.Max(U);
            for (int a = 0; a + 1 < cuts.Length; a++)
            {
                double ov = Math.Min(a1, cuts[a + 1]) - Math.Max(a0, cuts[a]);
                if (ov > 1e-9 * (a1 - a0)) yield return (first + a, ov / (a1 - a0));
            }
        }
        var nodeIx = new int[nAtoms]; int nn = 0;
        for (int a = 0; a < nAtoms; a++) nodeIx[a] = t1.Contains(atomCell[a]) || t2.Contains(atomCell[a]) ? -1 : nn++;
        double Pot(int a) => t1.Contains(atomCell[a]) ? 1.0 : 0.0;
        int n = nn + br.Length;
        var tri = new CSparse.Storage.CoordinateStorage<double>(n, n, br.Length * 60 + nAtoms * 4);
        var rhs = new double[n];
        for (int k = 0; k < br.Length; k++)
        {
            int row = nn + k;
            foreach (var (h, sgn) in new[] { (halves[k].A, 1.0), (halves[k].B, -1.0) })
                foreach (var (a, w) in Weights(h))
                {
                    if (nodeIx[a] >= 0) { tri.At(row, nodeIx[a], -sgn * w); tri.At(nodeIx[a], row, sgn * w); }
                    else rhs[row] += sgn * w * Pot(a);
                }
        }
        foreach (var (c, li) in on)
            foreach (var (k1, h1) in li) foreach (var (k2, h2) in li)
            {
                double g = rs * PlanarHalfGram.Overlap(h1, h2);
                if (g != 0) tri.At(nn + k1, nn + k2, g);
            }
        // the atoms of one element joined along it
        int internalR = 0;
        foreach (var (c, (_, _, _, _, cuts, first)) in atomsOf)
        {
            if (cuts.Length < 3) continue;
            double width = m.Cells[c].Area / (cuts[^1] - cuts[0]);
            for (int a = 0; a + 2 < cuts.Length; a++)
            {
                double d = 0.5 * (cuts[a + 2] - cuts[a]);
                double g = width / (rs * d);
                int i = nodeIx[first + a], j = nodeIx[first + a + 1];
                if (i >= 0) tri.At(i, i, -g);
                if (j >= 0) tri.At(j, j, -g);
                if (i >= 0 && j >= 0) { tri.At(i, j, g); tri.At(j, i, g); }
                internalR++;
            }
        }
        var csc = CSparse.Double.SparseMatrix.OfIndexed(tri);
        var perm = CSparse.Ordering.AMD.Generate(csc, CSparse.ColumnOrdering.MinimumDegreeAtPlusA);
        var lu = CSparse.Double.Factorization.SparseLU.Create(csc, perm, 1.0);
        var sol = new double[n];
        lu.Solve(rhs, sol);
        double i2 = 0;
        for (int k = 0; k < br.Length; k++)
        {
            var x = m.Bases[br[k]];
            if (t2.Contains(x.CellB) && !t2.Contains(x.CellA)) i2 += sol[nn + k];
            if (t2.Contains(x.CellA) && !t2.Contains(x.CellB)) i2 -= sol[nn + k];
        }
        Console.WriteLine($"{cell} [{cfg}]: atom DC R {1e3 / i2:F3} mΩ ({split} elements split into {nAtoms - m.Cells.Count + split} atoms, {internalR} internal resistors); engine {DcR12(b, l) * 1e3:F3} mΩ");
    }
    /// <summary>The fill at the default rule against every node count raised, entry by entry, by class: grid or band,
    /// same level or cross-level, vector or whole.</summary>
    private static void QuadCheck(string cell, string cfg, double f)
    {
        Environment.SetEnvironmentVariable("BST_LOCAL", "off");
        // BST-13 — BST13_METHOD=0 takes BST-12's product rule on the cross-level remainder
        PlanarBandFill.BandScaleImagesOffForTest = Environment.GetEnvironmentVariable("BST13_METHOD") == "0";
        var l = Bst.Load(cell);
        var b = Build(l, Parse(cfg), deembed: false, out _);
        var mesh = b.Mesh;
        var levels = PlanarLevels.From(b.Meshed);
        double w = 2 * Math.PI * f;
        var def = PlanarFillSettings.Default;
        var q = (Environment.GetEnvironmentVariable("BST_QHI") ?? "16,8,4,16,10,6").Split(',').Select(int.Parse).ToArray();
        var hi = def with
        {
            RemainderNodesNear = q[0], RemainderNodesMid = q[1], RemainderNodesFar = q[2],
            NearNodes = q[3], MidNodes = q[4], FarNodes = q[5],
        };
        if (Environment.GetEnvironmentVariable("BST_QLO") is { } lo)
        {
            var p = lo.Split(',').Select(int.Parse).ToArray();
            def = def with { RemainderNodesNear = p[0], RemainderNodesMid = p[1], RemainderNodesFar = p[2], NearNodes = p[3], MidNodes = p[4], FarNodes = p[5] };
        }
        BlockLowerMatrix FillWith(PlanarFillSettings st, out double secs)
        {
            var sw = Stopwatch.StartNew();
            var cores = PlanarBandFill.BuildCores(mesh, st);
            var set = PlanarFrequencyKernel.Fit(b.Meshed, f).Set!.For(cores.GridCores);
            var z = PlanarBandFill.FillMultiLevelLower(cores, set, levels, w);
            secs = sw.Elapsed.TotalSeconds;
            return z;
        }
        var z0 = FillWith(def, out double s0);
        var z1 = FillWith(hi, out double s1);
        int n = mesh.Bases.Count;
        bool Band(int i) => mesh.Bases[i].IsEdge || mesh.Cells[mesh.Bases[i].CellA].IsBand || mesh.Cells[mesh.Bases[i].CellB].IsBand;
        var cls = new Dictionary<string, (double Max, double SumRel, int N, double Scale)>();
        double scale = 0;
        for (int i = 0; i < n; i++) scale = Math.Max(scale, z1.Lower(i, i).Magnitude);
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
            {
                var bi = mesh.Bases[i]; var bj = mesh.Bases[j];
                string dz = bi.Direction == PlanarBasisDirection.Z || bj.Direction == PlanarBasisDirection.Z ? "z" : "h";
                string lv = bi.LayerIndex == bj.LayerIndex ? "same" : "cross";
                string k = $"{dz} {lv} {(Band(i) || Band(j) ? "band" : "grid")}";
                var a = z0.Lower(i, j); var c = z1.Lower(i, j);
                double d = (a - c).Magnitude;
                var t = cls.GetValueOrDefault(k);
                cls[k] = (Math.Max(t.Max, d), t.SumRel + (c.Magnitude > 0 ? d / c.Magnitude : 0), t.N + 1, Math.Max(t.Scale, c.Magnitude));
            }
        Console.WriteLine($"{cell} [{cfg}] @ {f / 1e9:F0} GHz: N {n}; fill {s0:F1} s default, {s1:F1} s raised");
        foreach (var (k, v) in cls.OrderBy(e => e.Key))
            Console.WriteLine($"  {k,-16} {v.N,9} entries: worst |Δ| {v.Max / scale:E2} of max|Z_ii|, {v.Max / v.Scale:E2} of the class's max; mean relative {v.SumRel / v.N:E2}");
    }
    /// <summary>Every edge basis's halves built; the ones that throw, with their cells and edge.</summary>
    private static void EdgeCheck(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var b = Build(l, Parse(cfg), deembed: false, out _);
        var m = b.Mesh;
        int bad = 0, edges = 0;
        string P(EmPoint p) => $"({p.X * 1e6:F3},{p.Y * 1e6:F3})";
        for (int i = 0; i < m.Bases.Count; i++)
        {
            var x = m.Bases[i];
            // only band (edge) bases: a local-grid rooftop's coarse half is PlanarLocalGrid.Supports', and HalfSupports
            // refuses it by design on the block mesh
            if (x.Direction == PlanarBasisDirection.Z || !x.IsEdge) continue;
            edges++;
            try { PlanarBasisFunctions.HalfSupports(m, x); }
            catch (ArgumentException e)
            {
                if (bad++ < 6)
                {
                    var a = m.Cells[x.CellA]; var c = m.Cells[x.CellB];
                    foreach (var (nm, cl) in new[] { ("A", a), ("B", c) })
                        if (cl.Shape is null)
                            Console.WriteLine($"   {nm} grid cell [{cl.XMin * 1e6:F3},{cl.XMax * 1e6:F3}]×[{cl.YMin * 1e6:F3},{cl.YMax * 1e6:F3}] stack {cl.Stack} block {cl.IsBlock}");
                    Console.WriteLine($"basis {i} {x.Direction} L{x.LayerIndex} cells {x.CellA}(band {a.IsBand}, L{a.LayerIndex}) -> {x.CellB}(band {c.IsBand}, L{c.LayerIndex}): {e.Message}");
                    if (x.IsEdge) Console.WriteLine($"   edge {P(x.EdgeStart!.Value)} → {P(x.EdgeEnd!.Value)}");
                    if (a.Shape is { } sa) Console.WriteLine("   A ring " + string.Join(" ", sa.Ring.Select(P)));
                    if (c.Shape is { } sc) Console.WriteLine("   B ring " + string.Join(" ", sc.Ring.Select(P)));
                    if (bad == 1)
                    {
                        var e0 = x.EdgeStart!.Value; var e1 = x.EdgeEnd!.Value;
                        bool Near(EmPoint p, EmPoint q) => Math.Abs(p.X - q.X) < 1e-8 && Math.Abs(p.Y - q.Y) < 1e-8;
                        for (int k = 0; k < m.Cells.Count; k++)
                            if (m.Cells[k].LayerIndex == x.LayerIndex && m.Cells[k].Shape is { } sk && sk.Ring.Any(p => Near(p, e0) || Near(p, e1) ))
                                Console.WriteLine($"     el {k} {sk.Kind}: " + string.Join(" ", sk.Ring.Select(P)));
                        for (int j = 0; j < m.Bases.Count; j++)
                            if (m.Bases[j].IsEdge && m.Bases[j].LayerIndex == x.LayerIndex && (m.Bases[j].CellA == x.CellA || m.Bases[j].CellB == x.CellA || m.Bases[j].CellA == x.CellB || m.Bases[j].CellB == x.CellB))
                                Console.WriteLine($"     basis {j}: {m.Bases[j].CellA}->{m.Bases[j].CellB} edge {P(m.Bases[j].EdgeStart!.Value)} → {P(m.Bases[j].EdgeEnd!.Value)}");
                    }
                }
            }
        }
        Console.WriteLine($"{cell} [{cfg}]: {edges} edge bases, {bad} whose halves throw");
    }

    /// <summary>BST-11 Part A — every triangulated region with a constraint or triangle within 3 µm of (x, y) µm: its
    /// constraint segments (P = protected), its raw outline pieces and its triangles there.</summary>
    private static void Regions(string cell, string cfg, double x, double y)
    {
        string P(EmPoint p) => $"({p.X * 1e6:F4},{p.Y * 1e6:F4})";
        bool Near(EmPoint p) => Math.Abs(p.X * 1e6 - x) < 3 && Math.Abs(p.Y * 1e6 - y) < 3;
        PlanarBandMesher.RegionProbeForSpike = (layer, c, segs, outline, tris) =>
        {
            var s = segs.Where(q => Near(q.A) || Near(q.B)).ToList();
            var o = outline.Where(q => Near(q.A) || Near(q.B)).ToList();
            var t = tris.Where(q => Near(q.A) || Near(q.B) || Near(q.C)).ToList();
            if (s.Count + o.Count + t.Count == 0) return;
            Console.WriteLine($"L{layer} region {c}: {segs.Count} constraints, {tris.Count} triangles");
            foreach (var q in s) Console.WriteLine($"   seg {(q.Protected ? "P" : " ")} {P(q.A)} → {P(q.B)}");
            foreach (var q in o) Console.WriteLine($"   outline {P(q.A)} → {P(q.B)}");
            foreach (var q in t) Console.WriteLine($"   tri {P(q.A)} {P(q.B)} {P(q.C)}");
        };
        PlanarBandMesher.HullProbeForSpike = (layer, hulls) =>
        {
            foreach (var h in hulls.Where(h => h.Any(Near)))
                Console.WriteLine($"L{layer} hull " + string.Join(" ", h.Select(P)));
        };
        PlanarBandMesher.GridProbeForSpike = (layer, gx, gy, comp, at, veto) =>
        {
            int nx = gx.Length - 1;
            for (int iy = 0; iy + 1 < gy.Length; iy++)
                for (int ix = 0; ix < nx; ix++)
                {
                    double cx = 0.5e6 * (gx[ix] + gx[ix + 1]), cy = 0.5e6 * (gy[iy] + gy[iy + 1]);
                    if (Math.Abs(cx - x) > 8 || Math.Abs(cy - y) > 8) continue;
                    int p = iy * nx + ix;
                    Console.WriteLine($"L{layer} pos [{gx[ix] * 1e6:F3},{gx[ix + 1] * 1e6:F3}]×[{gy[iy] * 1e6:F3},{gy[iy + 1] * 1e6:F3}] comp {comp[p]} cell {at[p]} veto {veto[p]}");
                }
        };
        var l = Bst.Load(cell);
        try
        {
            var b = Build(l, Parse(cfg), deembed: false, out _);
            for (int li = 0; li < b.Meshed.Layers.Count; li++)
                foreach (var poly in b.Meshed.Layers[li].Polygons)
                {
                    var o = poly.Outer;
                    for (int k = 0; k < o.Count; k++)
                        if (Near(o[k]) || Near(o[(k + 1) % o.Count])) Console.WriteLine($"L{li} outline edge {P(o[k])} → {P(o[(k + 1) % o.Count])}");
                }
        }
        finally { PlanarBandMesher.RegionProbeForSpike = null; PlanarBandMesher.HullProbeForSpike = null; PlanarBandMesher.GridProbeForSpike = null; }
    }
}

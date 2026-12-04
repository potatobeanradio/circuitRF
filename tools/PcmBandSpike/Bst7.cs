// BST-7 — ground vias far apart (docs/briefs/brief-bst-7-ground-vias-far-apart.md). Release only; one solve at a time.
//
//   --bst7 fixtures                      writes F5 and F5p under testdata/bst (BST_WS)
//   --bst7 probe <cell> <boundary>       N, vertical bases, spans, ρ/λ and the vertical-range verdict at 10/20/30 GHz
//   --bst7 cost <cell> <GHz>             one EvaluateInterior point per height pair, timed
//   --bst7 a1 <cell|stack spec> <GHz,..> [spans]   A1: G_A^zz's fit against direct integration at the fill's own nodes
//   --bst7 a2 <cell> <boundary> <GHz> <samples,..> A2: the ẑẑ block, fit against direct, per span pair
//   --bst7 a4 <cell> <boundary> <GHz> <samples>    A4: direct-table time and memory per span pair
//
// A3's solves went through --bst solve with BST_DIRECT=<samples> (the direct ẑẑ kernel) against the fit past its range,
// which ran through a scratch seam that was removed with Part B: past the range a run now takes the direct kernel itself.

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout;
using CircuitRF.Engine.Mom;

internal static class Bst7
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "fixtures": Fixtures(); break;
            case "probe": Probe(rest[0], rest[1]); break;
            case "cost": Cost(rest[0], double.Parse(rest[1], Inv)); break;
            case "a1": A1(rest[0], rest[1], rest.Length > 2 ? rest[2] : null); break;
            case "a2": A2(rest[0], rest[1], double.Parse(rest[2], Inv), rest[3].Split(',').Select(int.Parse).ToArray()); break;
            case "a4": A4(rest[0], rest[1], double.Parse(rest[2], Inv), int.Parse(rest[3], Inv)); break;
            default: Console.Error.WriteLine("--bst7 fixtures | probe | cost | a1 | a2 | a4"); break;
        }
    }

    // ── fixtures ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>F5: F1_2mm with a 120 µm Metal1 ground pad and a 60 µm 32-gon backside via beside each port, placed as F3
    /// places them (the pad's near edge 250 µm off the line's centre-line, its centre 60 µm in from the port). F5p: the same
    /// with Metal2 and the post removed.</summary>
    private static void Fixtures()
    {
        const double W = 20, len = 2000;
        foreach (var (cell, stacked) in new[] { ("F5", true), ("F5p", false) })
        {
            Directory.CreateDirectory(Path.Combine(Bst.Ws, cell, "layout"));
            File.Copy(Path.Combine(Bst.Ws, "F1", ".ccell"), Path.Combine(Bst.Ws, cell, ".ccell"), overwrite: true);
            var v = Bst.View();
            if (stacked) foreach (var s in Bst.StackedLine(0, len, W, 0)) v.Shapes.Add(s);
            else v.Shapes.Add(Bst.Rect(Bst.M1, 0, -W / 2, len, W / 2));
            foreach (double cx in new[] { 60.0, len - 60 })
            {
                const double cy = 250 + 60;
                v.Shapes.Add(Bst.Rect(Bst.M1, cx - 60, cy - 60, cx + 60, cy + 60));
                v.Shapes.Add(Bst.Poly(Bst.Bsv, Bst.Circle(cx, cy, 30, 32)));
            }
            v.Shapes.Add(Bst.Port(1, 0, 0, LayoutRotation.R0, Bst.M1));
            v.Shapes.Add(Bst.Port(2, len, 0, LayoutRotation.R180, Bst.M1));
            Bst.Save(cell, v, stacked ? "F1_2mm with a ground pad and backside via beside each port"
                                      : "F5 with Metal2 and the post removed");
        }
    }

    // ── shared ────────────────────────────────────────────────────────────────────────────────────

    internal static Bst.Built Mesh(string cell, string boundary, out Bst.Loaded l)
    {
        l = Bst.Load(cell);
        return Bst.Build(l, "full", Bst.MeshSettings(l.Setup, boundary, 4), deembed: true);
    }

    /// <summary>The z span a vertical basis occupies (PlanarFill.SpanOf's rule).</summary>
    internal static ViaZIntegral.Span SpanOf(PlanarProblem p, PlanarBasis b)
    {
        var lv = PlanarLevels.From(p);
        return b.AttachesToGround ? new(lv.GroundZ, lv.Of(b.LayerIndex)) : new(lv.Of(b.LayerIndex), lv.Of(b.LayerIndex + 1));
    }

    private static string Um(double m) => (m * 1e6).ToString("F1", Inv);

    // ── probe ─────────────────────────────────────────────────────────────────────────────────────

    private static void Probe(string cell, string boundary)
    {
        var b = Mesh(cell, boundary, out var l);
        var mesh = b.Mesh;
        var zs = mesh.Bases.Where(x => x.Direction == PlanarBasisDirection.Z).ToList();
        Console.WriteLine($"{cell} {boundary}: N {mesh.Bases.Count}, cells {mesh.Cells.Count}, vertical {zs.Count} " +
                          $"(walls {zs.Count(x => x.IsWall)}, ground {zs.Count(x => x.AttachesToGround)}), band {b.Report.BandElements}, wall vias {b.Report.WallVias}");
        foreach (var g in zs.GroupBy(x => SpanOf(b.Meshed, x)))
            Console.WriteLine($"  span {Um(g.Key.Lo)}–{Um(g.Key.Hi)} µm: {g.Count()} bases ({g.Count(x => x.IsWall)} wall)");
        double ext = PlanarSolve.VerticalExtent(mesh);
        var (post, groundPair, lim, lo, hi) = PlanarSolve.VerticalBandExtents(b.Meshed, mesh);
        Console.WriteLine($"  vertical extent {Um(ext)} µm, posts {Um(post)} µm, ground pair {Um(groundPair)} µm, band limit {lim} ({Um(lo)}–{Um(hi)} µm)");
        foreach (double ghz in new[] { 10.0, 20, 30 })
        {
            double lam = EmConstants.C0 / (ghz * 1e9);
            var (verdict, _) = PlanarSolve.VerticalRangeVerdict(b.Meshed, mesh, ghz * 1e9);
            Console.WriteLine($"  {ghz} GHz: ρ/λ {ext / lam:F3} (ground pair {groundPair / lam:F3}) — {(verdict.Ok ? "solves" : "REFUSED")}");
        }
    }

    // ── cost ──────────────────────────────────────────────────────────────────────────────────────

    private static void Cost(string cell, double ghz)
    {
        var l = Bst.Load(cell);
        var stack = l.Problem.EffectiveStack;
        var g = new LayeredSpectralGreens(stack, ghz * 1e9);
        double lam = EmConstants.C0 / (ghz * 1e9);
        foreach (var (z, zp) in new[] { (21e-6, 21e-6), (79e-6, 21e-6), (103e-6, 21e-6), (103e-6, 103e-6) })
            foreach (double x in new[] { 1e-3, 0.05, 0.2 })
            {
                var sw = Stopwatch.StartNew();
                var v = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.VerticalVectorPotential, x * lam, z, zp).Value;
                Console.WriteLine($"z {z * 1e6:F0}/{zp * 1e6:F0} µm, ρ/λ {x}: {sw.Elapsed.TotalMilliseconds:F0} ms ({v.Magnitude:E3})");
            }
    }

    // ── A1 ────────────────────────────────────────────────────────────────────────────────────────

    private static readonly double[] Rl = [1e-3, 1e-2, 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5, 0.75, 1.0];

    /// <summary>A1 — the scaled error |ΔG|·4πR of FitAtHeights against EvaluateInterior, at the z nodes the fill itself
    /// asks (ViaZNodes Gauss points of each span) and at each span's middle, for every span pair. <paramref name="src"/> is
    /// a cell (its own stack and spans) or "stack:t_um:eps:tand,…" (bottom to top, air above) with spans "lo-hi,lo-hi" µm.</summary>
    private static void A1(string src, string ghzList, string? spanSpec)
    {
        LayerStack stack;
        List<ViaZIntegral.Span> spans;
        if (src.StartsWith("stack:", StringComparison.Ordinal))
        {
            var layers = src[6..].Split(',').Select(x => x.Split(':')).Select(a => new MediumLayer(
                double.Parse(a[0], Inv) * 1e-6,
                new EmMaterial(double.Parse(a[1], Inv), a.Length > 2 ? double.Parse(a[2], Inv) : 6e-4))).ToList();
            stack = new LayerStack(Termination.Pec, layers, Termination.Air);
            spans = (spanSpec ?? throw new ArgumentException("spans")).Split(',').Select(s => s.Split('-'))
                .Select(a => new ViaZIntegral.Span(double.Parse(a[0], Inv) * 1e-6, double.Parse(a[1], Inv) * 1e-6)).ToList();
        }
        else
        {
            var b = Mesh(src, "staircase", out var l);
            stack = b.Meshed.EffectiveStack;
            spans = b.Mesh.Bases.Where(x => x.Direction == PlanarBasisDirection.Z).Select(x => SpanOf(b.Meshed, x)).Distinct().ToList();
        }
        Console.WriteLine($"{src}: interfaces {string.Join(", ", stack.InterfaceZ.Select(z => Um(z)))} µm; spans " +
                          string.Join(", ", spans.Select(s => $"{Um(s.Lo)}–{Um(s.Hi)}")));
        int nz = PlanarFillSettings.Default.ViaZNodes;
        foreach (double ghz in ghzList.Split(',').Select(x => double.Parse(x, Inv)))
        {
            double f = ghz * 1e9, lam = EmConstants.C0 / f;
            var g = new LayeredSpectralGreens(stack, f);
            for (int i = 0; i < spans.Count; i++)
            for (int j = i; j < spans.Count; j++)
            {
                var (zi, _) = ViaZIntegral.Nodes(spans[i], nz);
                var (zj, _) = ViaZIntegral.Nodes(spans[j], nz);
                var pairs = new List<(string, double, double)>();
                foreach (var a in zi) foreach (var c in zj) pairs.Add(("node", a, c));
                pairs.Add(("mid", spans[i].Mid, spans[j].Mid));
                double worstBand = 0, worstOne = 0, worstIn = 0;
                var rows = new List<string>();
                foreach (var (label, z, zp) in pairs.Distinct())
                {
                    double hi = Math.Max(z, zp), lo = Math.Min(z, zp);
                    var m = Dcim.FitAtHeights(g, GreensKernel.VerticalVectorPotential, hi, lo);
                    var row = new double[Rl.Length];
                    for (int k = 0; k < Rl.Length; k++)
                    {
                        double rho = Rl[k] * lam;
                        Complex exact = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.VerticalVectorPotential, rho, hi, lo).Value;
                        Complex fit = m.EvaluateAtHeights(rho);
                        double r = Math.Sqrt(rho * rho + (hi - lo) * (hi - lo));
                        row[k] = (exact - fit).Magnitude * 4 * Math.PI * r;
                        if (Rl[k] <= 0.1) worstIn = Math.Max(worstIn, row[k]);
                        else if (Rl[k] <= 0.5) worstBand = Math.Max(worstBand, row[k]);
                        else if (Rl[k] == 1.0) worstOne = Math.Max(worstOne, row[k]);
                    }
                    rows.Add($"    {label} {Um(hi)}/{Um(lo)}: " + string.Join(" ", row.Select(x => x.ToString("E1", Inv))));
                }
                Console.WriteLine($"{ghz,4} GHz  {Um(spans[i].Lo)}–{Um(spans[i].Hi)} × {Um(spans[j].Lo)}–{Um(spans[j].Hi)} µm: " +
                                  $"≤0.1 {worstIn:E1} | 0.1–0.5 {worstBand:E1} | 1 {worstOne:E1}");
                if (Environment.GetEnvironmentVariable("BST7_ROWS") == "1") rows.ForEach(Console.WriteLine);
            }
        }
        Console.WriteLine("columns: ρ/λ = " + string.Join(" ", Rl));
    }

    // ── A2 ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The full multi-level matrix (dense) and the vertical bases, at one frequency, filled as PlanarSolve fills
    /// it.</summary>
    private static (Complex[,] Zz, int[] Idx) ZzBlock(Bst.Built b, double f, PlanarFillSettings st)
    {
        var mesh = PlanarLocalGridFill.ForFill(b.Mesh);
        var problem = b.Meshed;
        var set0 = new PlanarKernelSet(new LayeredSpectralGreens(problem.EffectiveStack, f), st.Order);
        var levels = PlanarLevels.From(problem);
        double w = 2 * Math.PI * f;
        PlanarSystem sys;
        if (PlanarBandMesh.HasBand(mesh))
        {
            var cores = PlanarBandFill.BuildCores(mesh, st);
            sys = PlanarSystem.BuildMultiLevel(cores, set0.For(cores.GridCores), levels, w);
        }
        else
        {
            var cores = PlanarFill.BuildCores(mesh, st);
            sys = PlanarSystem.BuildMultiLevel(cores, set0.For(cores), levels, w);
        }
        var z = sys.Lower;
        var idx = Enumerable.Range(0, mesh.Bases.Count).Where(k => mesh.Bases[k].Direction == PlanarBasisDirection.Z).ToArray();
        var blk = new Complex[idx.Length, idx.Length];
        for (int a = 0; a < idx.Length; a++)
            for (int c = 0; c <= a; c++)
                blk[a, c] = blk[c, a] = z[idx[a], idx[c]];
        return (blk, idx);
    }

    private static PlanarFillSettings FillFor(int samples)
    {
        var st = (PlanarSolveSettings.Default.Fill ?? PlanarFillSettings.Default) with { EdgePortReturn = PlanarEdgePortReturn.Ground };
        return samples > 0 ? st with { DirectVerticalKernel = true, VerticalTableSamples = samples } : st;
    }

    /// <summary>A2 — the ẑẑ block filled from the fit against the direct block at each sample count, as the relative
    /// Frobenius difference per span pair; the direct ladder's own convergence beside it. The fit is compared against the
    /// FINEST direct block (M2's rule).</summary>
    private static void A2(string cell, string boundary, double ghz, int[] ladder)
    {
        var b = Mesh(cell, boundary, out _);
        double f = ghz * 1e9;
        var sw = Stopwatch.StartNew();
        var (fit, idx) = ZzBlock(b, f, FillFor(0));
        double tFit = sw.Elapsed.TotalSeconds;
        var spanOf = idx.Select(k => SpanOf(b.Meshed, b.Mesh.Bases[k])).ToArray();
        var spans = spanOf.Distinct().ToList();
        Console.WriteLine($"{cell} {boundary} {ghz} GHz: N {b.Mesh.Bases.Count}, {idx.Length} vertical; fitted fill {tFit:F1} s; " +
                          $"ρ/λ {PlanarSolve.VerticalExtent(b.Mesh) / (EmConstants.C0 / f):F3}");
        var direct = new List<Complex[,]>();
        foreach (int s in ladder)
        {
            sw.Restart();
            direct.Add(ZzBlock(b, f, FillFor(s)).Zz);
            Console.WriteLine($"  direct {s} samples: fill {sw.Elapsed.TotalSeconds:F1} s");
        }
        string Pair(int i, int j) => $"{Um(spans[i].Lo)}–{Um(spans[i].Hi)} × {Um(spans[j].Lo)}–{Um(spans[j].Hi)}";
        double lam = EmConstants.C0 / f;
        var ctr = idx.Select(k => { var c = b.Mesh.Cells[b.Mesh.Bases[k].CellA]; return (c.CenterX, 0.5 * (c.YMin + c.YMax)); }).ToArray();
        double Sep(int p, int q) => Math.Sqrt(Math.Pow(ctr[p].Item1 - ctr[q].Item1, 2) + Math.Pow(ctr[p].Item2 - ctr[q].Item2, 2));
        double minFar = 0.1;
        double Frob(Complex[,] a, Complex[,] c, int si, int sj, bool whole, bool far = false)
        {
            double num = 0, den = 0;
            for (int p = 0; p < idx.Length; p++)
                for (int q = 0; q < idx.Length; q++)
                {
                    if (!whole && !((spanOf[p] == spans[si] && spanOf[q] == spans[sj]) || (spanOf[p] == spans[sj] && spanOf[q] == spans[si])))
                        continue;
                    if (far && Sep(p, q) < minFar * lam) continue;
                    num += (a[p, q] - c[p, q]).Magnitude * (a[p, q] - c[p, q]).Magnitude;
                    den += c[p, q].Magnitude * c[p, q].Magnitude;
                }
            return den > 0 ? Math.Sqrt(num / den) : 0;
        }
        var best = direct[^1];
        for (int i = 0; i < spans.Count; i++)
            for (int j = i; j < spans.Count; j++)
            {
                var conv = string.Join(" / ", Enumerable.Range(0, ladder.Length - 1).Select(k => Frob(direct[k], direct[k + 1], i, j, false).ToString("E2", Inv)));
                var convFar = string.Join(" / ", Enumerable.Range(0, ladder.Length - 1).Select(k => Frob(direct[k], direct[k + 1], i, j, false, true).ToString("E2", Inv)));
                Console.WriteLine($"  {Pair(i, j)} µm: fit vs direct({ladder[^1]}) {Frob(fit, best, i, j, false):E2}; ladder {conv}");
                Console.WriteLine($"      entries past ρ/λ {minFar}: fit vs direct {Frob(fit, best, i, j, false, true):E2}; ladder {convFar}");
            }
        Console.WriteLine($"  whole ẑẑ block: fit vs direct({ladder[^1]}) {Frob(fit, best, 0, 0, true):E2}");
        double maxAll = 0, maxFar = 0;
        for (int p = 0; p < idx.Length; p++)
            for (int q = 0; q < idx.Length; q++)
            {
                maxAll = Math.Max(maxAll, best[p, q].Magnitude);
                if (Sep(p, q) >= minFar * lam) maxFar = Math.Max(maxFar, best[p, q].Magnitude);
            }
        Console.WriteLine($"  largest entry past ρ/λ {minFar} / largest entry: {maxFar / maxAll:E2}");
    }

    // ── A4 ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A4 — one direct table per span pair (n_z² height pairs), timed, with the process working set before and
    /// after; and the fit's cost for the same pairs.</summary>
    private static void A4(string cell, string boundary, double ghz, int samples)
    {
        var b = Mesh(cell, boundary, out _);
        double f = ghz * 1e9;
        var st = FillFor(0);
        var cores = PlanarFill.BuildGeometryOnlyCores(b.Mesh, st);   // the mesh-wide scalars without the dense cores (F3 is 24k N)
        double rhoMax = Math.Max(cores.ExtentM, cores.MinCellEdgeM * 8);
        var spans = b.Mesh.Bases.Where(x => x.Direction == PlanarBasisDirection.Z).Select(x => SpanOf(b.Meshed, x)).Distinct().ToList();
        Console.WriteLine($"{cell} N {b.Mesh.Bases.Count}, {b.Mesh.Bases.Count(x => x.Direction == PlanarBasisDirection.Z)} vertical");
        Console.WriteLine($"{cell} {ghz} GHz: table extent {Um(rhoMax)} µm, {samples} samples, n_z {st.ViaZNodes}");
        for (int i = 0; i < spans.Count; i++)
            for (int j = i; j < spans.Count; j++)
            {
                var set = new PlanarKernelSet(new LayeredSpectralGreens(b.Meshed.EffectiveStack, f), st.Order).For(cores);
                var sw = Stopwatch.StartNew();
                ViaZIntegral.AveragedTerms(set, GreensKernel.VerticalVectorPotential, spans[i], spans[j], st.ViaZNodes, st.Order, cores.RhoFloorM);
                double tFit = sw.Elapsed.TotalSeconds;
                long ws0 = Process.GetCurrentProcess().WorkingSet64;
                sw.Restart();
                ViaZIntegral.AveragedTermsDirect(set, GreensKernel.VerticalVectorPotential, spans[i], spans[j], st.ViaZNodes,
                                                 st.Order, cores.RhoFloorM, rhoMax, samples);
                double tDir = sw.Elapsed.TotalSeconds;
                long ws1 = Process.GetCurrentProcess().WorkingSet64;
                Console.WriteLine($"  {Um(spans[i].Lo)}–{Um(spans[i].Hi)} × {Um(spans[j].Lo)}–{Um(spans[j].Hi)} µm: fit {tFit:F2} s, " +
                                  $"direct {tDir:F1} s, working set {ws0 / 1e6:F0} → {ws1 / 1e6:F0} MB");
            }
    }
}

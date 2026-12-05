// BST-12 — the two-level band on a via-stacked line, built (docs/briefs/brief-bst-12-two-level-band-build.md), Part A.
// Release only; one solve at a time, under a memory watchdog. Configurations are Bst9's (today | v1 | v2, a<n>, p1|p2|p3).
//
//   --bst12 filltime <cell> <cfg>[,<cfg>…] [GHz]   one raw solve at one frequency, the fill's stages timed
//   --bst12 quad <cell> <cfg> [GHz]                 touching band-vertical × half vector terms: candidate rules against geo4×n10

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;

internal static class Bst12
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "filltime":
                foreach (var c in rest[1].Split(',')) FillTime(rest[0], c, rest.Length > 2 ? double.Parse(rest[2], Inv) * 1e9 : 30e9);
                break;
            case "pms3": Bst12Pms3.Run(); break;
            case "fixtures": Bst12Fixtures.Run(); break;
            case "dc":
                foreach (var cfg in rest[1].Split(','))
                {
                    var c = Bst9.Parse(cfg);
                    var l = Bst.Load(rest[0]);
                    PlanarBandMesh.PostOutlinesIgnoredForTest = c.NoPost;
                    var b = Bst.Build(l, "full", Bst9.Settings(l, c), deembed: false);
                    Console.WriteLine($"{rest[0]} [{cfg}]: N {b.Mesh.Bases.Count}, R12 {Bst10.R12(b, l, 2) * 1e3:F4} mΩ");
                }
                break;
            case "oldoverlap":
                foreach (var cell in rest[0].Split(','))
                    foreach (var cfgName in rest[1].Split(','))
                        foreach (bool off in new[] { false, true })
                        {
                            var l = Bst.Load(cell);
                            PlanarBandMesher.DomainFixesOffForTest = off;
                            try
                            {
                                var rep = Bst9.Build(l, Bst9.Parse(cfgName), deembed: false, out _);
                                bool refused = rep.Report.AllFindings.Any(f => f.Text.Contains("BST-11", StringComparison.Ordinal));
                                Console.WriteLine($"{cell} {cfgName} fixes {(off ? "OFF" : "on")}: N {rep.Mesh.Bases.Count}, stacked regions {rep.Report.StackedRegionCount}, refused {refused}");
                            }
                            finally { PlanarBandMesher.DomainFixesOffForTest = false; }
                        }
                break;
            case "nanprobe":
                {
                    static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
                    double len = double.Parse(rest[0], CultureInfo.InvariantCulture);
                    bool air = rest.Length > 1 && rest[1] == "air";
                    var stack = new LayerStack(Termination.Pec,
                        rest.Length > 1 && rest[1] == "none" ? [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002))]
                        : air ? [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, EmMaterial.Air)]
                            : [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, new EmMaterial(6.8, 0.001))],
                        Termination.Air);
                    static PlanarPolygon Diag(double half, double from, double to)
                    {
                        double c = Math.Sqrt(0.5);
                        EmPoint Q(double u, double v) => P(c * (u - v), c * (u + v));
                        return new([Q(from, -half), Q(to, -half), Q(to, half), Q(from, half)]);
                    }
                    var gaas = GroundedSlab.GaAsStarter;
                    var p = new PlanarProblem(
                        [new PlanarConductorLayer("Metal1", [Diag(10, 0, len)], 4.1e7, 3e-6, 100e-6),
                         new PlanarConductorLayer("Metal2", [Diag(10, 0, len)], 4.1e7, 3e-6, 106e-6)],
                        gaas, 10e9, null, stack, [new PlanarVia(0, 1, [Diag(8, 2, len - 2)], 4.1e7)]);
                    var ms = new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = false, Auto = false, EdgeMesh = false,
                                                      MinCellsAcrossConductor = 2, TwoLevelBand = true };
                    var mesh = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
                    var bandV = Enumerable.Range(0, mesh.Bases.Count).Where(b => PlanarBandMesh.IsBandVertical(mesh, mesh.Bases[b])).ToList();
                    Console.WriteLine($"N {mesh.Bases.Count}, band verticals {bandV.Count}, validate {PlanarBandMesh.Validate(mesh) ?? "ok"}");
                    var levels = PlanarLevels.From(p);
                    var set = PlanarFrequencyKernel.Fit(p, 10e9).Set!;
                    var dc = PlanarBandFill.BuildCores(mesh, PlanarFillSettings.Default);
                    {
                        var ks = set.For(dc.GridCores);
                        var pr = PlanarBandFill.BandPairings.Resolve(dc, ks, levels);
                        var bvx = new PlanarBandFill.BandVerticals(dc, ks, levels, pr, 2 * Math.PI * 10e9);
                        foreach (int v in bandV.Take(3).Concat(bandV.Skip(20).Take(3)))
                            Console.WriteLine($"  direct Entry({v}, 0) = {bvx.Entry(v, 0)}, Entry({v}, {v}) = {bvx.Entry(v, v)}");
                        var vbx = new PlanarBandFill.ViaBand(dc, ks, levels, pr, 2 * Math.PI * 10e9);
                        int v0 = bandV[0];
                        var foot = dc.Supports[dc.SupportOfCell[mesh.Bases[v0].CellA]];
                        var dGx = vbx.ExactDGForSpike(v0, mesh.Bases[0].LayerIndex);
                        foreach (double r in new[] { 1e-7, 1e-6, 1e-5, 3e-5, 1e-4 }) Console.WriteLine($"  dG({r:G2}) = {dGx(r)}");
                        for (int hf = 0; hf < 2; hf++)
                        {
                            var h = dc.Halves[hf];
                            var hs = dc.Supports[h.Support];
                            Console.WriteLine($"  half {hf}: touch {PlanarBandFill.Touch(foot, hs)}, tau {PlanarBandFill.Tau(foot, hs):G3}, " +
                                              $"vec(exact) {PlanarBandFill.ViaBandHalf(foot, dc, h, dGx, Math.Max(dc.RhoFloorM, 1e-30), dc.Settings)}, " +
                                              $"scalar moment {PlanarBandFill.ScalarMoment(dc, pr, h.Support, dc.SupportOfCell[mesh.Bases[v0].CellA])}, " +
                                              $"foot area {foot.Area:G3} half area {hs.Area:G3}");
                        }
                        Console.WriteLine($"  extent {dc.ExtentM:G3}, grid min edge {dc.GridCores.MinCellEdgeM:G3}, band min edge {dc.MinEdgeM:G3}, floor {dc.RhoFloorM:G3}, table {dc.Settings.UseRadialTable}");
                    }
                    var sw = Stopwatch.StartNew();
                    var dense = PlanarBandFill.FillMultiLevelLower(dc, set.For(dc.GridCores), levels, 2 * Math.PI * 10e9);
                    Console.WriteLine($"fill {sw.Elapsed.TotalSeconds:F1} s");
                    int nan = 0;
                    for (int i = 0; i < mesh.Bases.Count; i++)
                        for (int j = 0; j <= i; j++)
                        {
                            var z = dense[i, j];
                            if (double.IsFinite(z.Real) && double.IsFinite(z.Imaginary)) continue;
                            if (nan++ < 12)
                            {
                                var bi = mesh.Bases[i]; var bj = mesh.Bases[j];
                                Console.WriteLine($"  non-finite ({i},{j}) {z}: i {bi.Direction} bandV {PlanarBandMesh.IsBandVertical(mesh, bi)} L{bi.LayerIndex}; " +
                                                  $"j {bj.Direction} edge {bj.IsEdge} bandV {PlanarBandMesh.IsBandVertical(mesh, bj)} L{bj.LayerIndex}");
                            }
                        }
                    Console.WriteLine($"{nan} non-finite entries");
                    var bad = bandV.Where(v => !double.IsFinite(dense[v, 0].Real)).ToList();
                    Console.WriteLine($"{bad.Count} bad rows of {bandV.Count}");
                    foreach (int v in bad.Take(4).Concat(bandV.Except(bad).Take(2)))
                    {
                        var b = mesh.Bases[v];
                        foreach (int ci in new[] { b.CellA, b.CellB })
                        {
                            var c = mesh.Cells[ci];
                            Console.WriteLine($"  v{v} {(bad.Contains(v) ? "BAD" : "ok")} cell {ci} L{c.LayerIndex} {c.Shape!.Kind} area {c.Shape.Area * 1e12:G6} µm² diam {c.Shape.Diameter * 1e6:G4} µm: " +
                                              string.Join(" ", c.Shape.Ring.Select(q => $"({q.X * 1e6:F4},{q.Y * 1e6:F4})")));
                        }
                    }
                }
                break;
            case "where":
                foreach (var cfgName in rest[1].Split(','))
                {
                    var l = Bst.Load(rest[0]);
                    var rep = Bst9.Build(l, Bst9.Parse(cfgName), deembed: false, out _);
                    var m = rep.Mesh;
                    Console.WriteLine($"{rest[0]} {cfgName}: N {m.Bases.Count}, stacked regions {rep.Report.StackedRegionCount}");
                    for (int lv = 0; lv < 2; lv++)
                    {
                        // along the oblique run's axis u = (x + y)/√2 (45°), in 50 µm bins: band cells / grid cells
                        var bins = new SortedDictionary<int, (int B, int G)>();
                        foreach (var c in m.Cells.Where(c => c.LayerIndex == lv))
                        {
                            double cx = 0.5 * (c.XMin + c.XMax) * 1e6, cy = 0.5 * (c.YMin + c.YMax) * 1e6;
                            int k = (int)Math.Floor(cx / 50);
                            var v = bins.GetValueOrDefault(k);
                            bins[k] = c.IsBand ? (v.B + 1, v.G) : (v.B, v.G + 1);
                        }
                        Console.WriteLine($"  L{lv} x-bins: " + string.Join(" ", bins.Select(kv => $"{kv.Key * 50}:{kv.Value.B}/{kv.Value.G}")));
                    }
                    foreach (var n in rep.Report.AllFindings) if (n.Text.Contains("and", StringComparison.Ordinal) && (n.Text.Contains("Band", StringComparison.Ordinal) || n.Text.Contains("band", StringComparison.Ordinal))) Console.WriteLine("  - " + n.Text[..Math.Min(300, n.Text.Length)]);
                }
                break;
            case "basis":
                {
                    var l = Bst.Load(rest[0]);
                    var b = Bst9.Build(l, Bst9.Parse(rest[1]), deembed: false, out _);
                    var m = b.Mesh; var bs = m.Bases[int.Parse(rest[2])];
                    Console.WriteLine($"basis {rest[2]}: {bs.Direction} L{bs.LayerIndex} {bs.CellA}->{bs.CellB} edge {bs.EdgeStart} {bs.EdgeEnd}");
                    foreach (int ci in new[] { bs.CellA, bs.CellB })
                    {
                        var c = m.Cells[ci];
                        Console.WriteLine($"  cell {ci} {(c.Shape?.Kind.ToString() ?? "grid")} " + (c.Shape is { } sh ? string.Join(" ", sh.Ring.Select(p => $"({p.X:R},{p.Y:R})")) : $"[{c.XMin * 1e6},{c.XMax * 1e6}]x[{c.YMin * 1e6},{c.YMax * 1e6}]"));
                    }
                    Console.WriteLine(PlanarBandMesh.Validate(m) ?? "valid");
                }
                break;
            case "straddle": foreach (var c in rest[1].Split(',')) Bst12Fixtures.Straddle(rest[0], c); break;
            case "quad": Bst12Quad.Run(rest[0], rest[1], rest.Length > 2 ? double.Parse(rest[2], Inv) * 1e9 : 30e9); break;
            default: Console.Error.WriteLine("--bst12 filltime | quad"); break;
        }
    }

    private static void FillTime(string cell, string cfg, double f)
    {
        var l = Bst.Load(cell);
        PlanarBandFill.ViaBand.AreaRuleForSpike = Environment.GetEnvironmentVariable("BST12_AREA") == "1";
        var b = Bst9.Build(l, Bst9.Parse(cfg), deembed: false, out double meshS);
        var stages = new List<(string, double)>();
        PlanarBandFill.FillStageProbeForSpike = (n, t) => { lock (stages) stages.Add((n, t)); };
        try
        {
            var sw = Stopwatch.StartNew();
            var r = PlanarSolve.Run(b.Meshed, b.Mesh, PlanarPorts.ResolveAll(b.Mesh, l.Ports), [f], Bst.SolveSettings(false), null, b.Leads);
            var m = b.Mesh;
            int bz = m.Bases.Count(x => PlanarBandMesh.IsBandVertical(m, x));
            Console.WriteLine($"{cell} [{cfg}] @ {f / 1e9:F0} GHz: N {r.UnknownCount}, band verticals {bz}, point {sw.Elapsed.TotalSeconds:F1} s " +
                              $"(DUT {r.Points[0].DutMs / 1e3:F1} s, kernel fit {r.Points[0].KernelFitMs / 1e3:F1} s)");
            foreach (var (n, t) in stages) Console.WriteLine($"   {n,-70} {t,8:F2} s");
        }
        finally { PlanarBandFill.FillStageProbeForSpike = null; }
    }
}

internal static class Bst12Quad
{
    /// <summary>Every touching (band vertical, half) pair's vector term on candidate rules against a forced-high one.</summary>
    public static void Run(string cell, string cfg, double f)
    {
        Environment.SetEnvironmentVariable("BST_LOCAL", "off");
        var l = Bst.Load(cell);
        var b = Bst9.Build(l, Bst9.Parse(cfg), deembed: false, out _);
        var mesh = b.Mesh;
        var cores = PlanarBandFill.BuildCores(mesh);
        var set = PlanarFrequencyKernel.Fit(b.Meshed, f).Set!.For(cores.GridCores);
        var levels = PlanarLevels.From(b.Meshed);
        double w = 2 * Math.PI * f;
        var pr = PlanarBandFill.BandPairings.Resolve(cores, set, levels);
        var vb = new PlanarBandFill.ViaBand(cores, set, levels, pr, w);
        vb.TabulateWallDerivatives(set, everyVertical: true);
        int n = mesh.Bases.Count;
        var bandV = Enumerable.Range(0, n).Where(i => PlanarBandMesh.IsBandVertical(mesh, mesh.Bases[i])).ToArray();
        var pairs = new List<(int V, int B, int H)>();
        foreach (int v in bandV)
            for (int bb = 0; bb < n; bb++)
            {
                if (mesh.Bases[bb].Direction == PlanarBasisDirection.Z) continue;
                for (int h = 0; h < 2; h++) if (vb.TouchingHalfForSpike(v, bb, h, -1, 1) is not null) pairs.Add((v, bb, h));
            }
        foreach (int lvl in new[] { 0, 1 })
        {
            var dg = vb.ExactDGForSpike(bandV[0], lvl);
            Console.WriteLine($"   dG against level {lvl}: " + string.Join("  ", new[] { 1e-10, 1e-9, 1e-8, 1e-7, 3e-7, 1e-6, 3e-6, 1e-5, 3e-5, 1e-4 }.Select(r => $"{r:E0}: {dg(r).Real:G4}{(dg(r).Imaginary >= 0 ? "+" : "")}{dg(r).Imaginary:G3}j")));
        }
        int take = int.Parse(Environment.GetEnvironmentVariable("BST12_TAKE") ?? "400");
        var rng = new Random(12);
        var sample = pairs.OrderBy(_ => rng.Next()).Take(take).ToArray();
        Console.WriteLine($"{cell} [{cfg}] @ {f / 1e9:F0} GHz: {bandV.Length} band verticals, {pairs.Count} touching halves, {sample.Length} sampled");
        var sw = Stopwatch.StartNew();
        var hi = sample.AsParallel().AsOrdered().Select(t => vb.TouchingHalfForSpike(t.V, t.B, t.H, 4, 10)!.Value).ToArray();
        Console.WriteLine($"   reference geo4×n10: {sw.Elapsed.TotalSeconds:F1} s");
        double scale = hi.Max(z => z.Magnitude);
        Complex[] Div(int cl, int cn, int en, int el) => sample.AsParallel().AsOrdered().Select(t => vb.TouchingHalfDivergenceForSpike(t.V, t.B, t.H, cl, cn, en, el)!.Value).ToArray();
        sw.Restart();
        var dref = Div(4, 12, 20, 4);
        Console.WriteLine($"   divergence reference geo4×n12, sides n20 geo4: {sw.Elapsed.TotalSeconds:F1} s");
        void Report(string name, Complex[] got, Complex[] refv, double secs)
        {
            double sc = refv.Max(z => z.Magnitude), wa = 0, wr = 0, mr = 0;
            for (int i = 0; i < refv.Length; i++)
            {
                double d = (got[i] - refv[i]).Magnitude;
                wa = Math.Max(wa, d / sc);
                double r = refv[i].Magnitude > 0 ? d / refv[i].Magnitude : 0;
                wr = Math.Max(wr, r); mr += r / refv.Length;
            }
            int wi = 0; double wv = -1;
            for (int i = 0; i < refv.Length; i++) { double d = (got[i] - refv[i]).Magnitude; if (d > wv) { wv = d; wi = i; } }
            var (V, B, H) = sample[wi];
            var fc = mesh.Cells[mesh.Bases[V].CellA]; var hb = mesh.Bases[B]; int hc = H == 0 ? hb.CellA : hb.CellB;
            var cc = mesh.Cells[hc];
            string Desc(PlanarCell q) => q.Shape is { } sh ? $"{sh.Ring.Count}-gon {q.Area * 1e12:F2} µm² L{q.LayerIndex}" : $"grid {(q.XMax - q.XMin) * 1e6:F2}×{(q.YMax - q.YMin) * 1e6:F2} L{q.LayerIndex}";
            Console.WriteLine($"   {name,-40} worst |Δ| {wa:E2} of the largest, worst relative {wr:E2}, mean relative {mr:E2}; {secs:F2} s   [worst: foot {Desc(fc)}, half on {Desc(cc)}, |ref| {refv[wi].Magnitude / sc:E2}]");
        }
        Report("area geo4×n10 against divergence ref", hi, dref, 0);
        Report("divergence geo3×n10 against it", Div(3, 10, 16, 3), dref, 0);
        Complex[] Fan(int sn, int fn, double r0) => sample.AsParallel().AsOrdered().Select(t => vb.TouchingHalfFanForSpike(t.V, t.B, t.H, sn, fn, r0)!.Value).ToArray();
        sw.Restart();
        var fref = Fan(16, 16, 0.25e-6);
        Console.WriteLine($"   fan reference sides n16, fan n16, ρ₀ 0.25 µm: {sw.Elapsed.TotalSeconds:F1} s");
        Report("divergence reference against the fan reference", dref, fref, 0);
        Report("area geo4×n10 against the fan reference", hi, fref, 0);
        foreach (var (sn, fn, r0) in new[] { (12, 12, 0.5e-6), (8, 8, 1e-6), (6, 6, 1e-6), (6, 6, 2e-6), (4, 6, 2e-6), (4, 4, 2e-6) })
        {
            sw.Restart();
            var got = Fan(sn, fn, r0);
            Report($"fan sides n{sn}, fan n{fn}, ρ₀ {r0 * 1e6} µm", got, fref, sw.Elapsed.TotalSeconds);
        }
        foreach (var (cl, cn, en, el) in new[] { (2, 8, 12, 2), (1, 6, 8, 2) })
        {
            sw.Restart();
            var got = Div(cl, cn, en, el);
            Report($"divergence c {(cl < 0 ? "Gauss" : "geo" + cl)}×n{cn}, sides n{en} geo{el}", got, dref, sw.Elapsed.TotalSeconds);
        }
        foreach (var (lv, nn) in new[] { (2, 6), (3, 8) })
        {
            sw.Restart();
            var got = sample.AsParallel().AsOrdered().Select(t => vb.TouchingHalfForSpike(t.V, t.B, t.H, lv, nn)!.Value).ToArray();
            double s = sw.Elapsed.TotalSeconds;
            double worstAbs = 0, worstRel = 0, meanRel = 0;
            for (int i = 0; i < hi.Length; i++)
            {
                double d = (got[i] - hi[i]).Magnitude;
                worstAbs = Math.Max(worstAbs, d / scale);
                double r = hi[i].Magnitude > 0 ? d / hi[i].Magnitude : 0;
                worstRel = Math.Max(worstRel, r); meanRel += r / hi.Length;
            }
            string name = lv < 0 ? $"Gauss n{nn}" : $"geo{lv}×n{nn}";
            Console.WriteLine($"   {name,-12} worst |Δ| {worstAbs:E2} of the sample's largest, worst relative {worstRel:E2}, mean relative {meanRel:E2}; {s:F2} s");
            Report($"area {name} against divergence ref", got, dref, s);
        }
    }
}

internal static class Bst12Pms3
{
    /// <summary>Every shipped planar setup at its own settings, PMS-3 on: N, stacked regions and what they save, band
    /// elements, under today's band, V2, and V2 with each of P1–P3.</summary>
    public static void Run()
    {
        Console.WriteLine("| Setup | cfg | N | stacked regions | unknowns saved | band elements | band verticals |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var (_, rel, setup, source) in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM9_ONLY")))
        {
            var drawn = setup.PlanarMesh;
            setup.PlanarMesh = drawn with { StackedRegions = true };
            string? first = null;
            foreach (var (name, on) in new[] { ("today", false), ("v2+p2", true) })
            {
                setup.PlanarMesh = drawn with { StackedRegions = true, TwoLevelBand = on };
                try
                {
                    var pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
                    if (pre.Kind != EmAnalysisKind.Planar) break;
                    if (pre.PlanarMesh is not { Mesh: { } m } r) { Console.WriteLine($"| {rel} | {name} | refused | | | | |"); continue; }
                    string row = $"{m.Bases.Count} | {r.StackedRegionCount} | {r.StackedUnknownsSaved} | {m.Cells.Count(c => c.IsBand)} | {m.Bases.Count(x => PlanarBandMesh.IsBandVertical(m, x))}";
                    if (name == "today") first = row;
                    if (Environment.GetEnvironmentVariable("BST12_ALL") == "1" || name == "today" || row != first)
                        Console.WriteLine($"| {rel} | {name} | {row} |");
                }
                catch (Exception ex) { Console.WriteLine($"| {rel} | {name} | threw {ex.GetType().Name}: {ex.Message.Replace('|', '/')} | | | | |"); }
            }
            setup.PlanarMesh = drawn;
        }
    }
}

internal static class Bst12Fixtures
{
    /// <summary>P45 (and P45_05): R45 with a 120 µm × 125 µm stacked plate hanging below its far feed, 115–235 µm back from
    /// port 2 — a Manhattan stacked plate PMS-3 merges, joined by one post to an oblique stacked line.</summary>
    public static void Run()
    {
        foreach (var (suffix, len) in new[] { ("", 1000.0), ("_05", 500.0) })
        {
            string cell = $"P45{suffix}";
            var c = Bst9.Centre(45, len);
            double ex = c[^1].X, ey = c[^1].Y;
            var line = new Clipper2Lib.PathD(Bst9.Offset(c, Bst9.W / 2).Select(p => new Clipper2Lib.PointD(p.X, p.Y)));
            if (!Clipper2Lib.Clipper.IsPositive(line)) line.Reverse();
            // the plate hangs below the far feed, 115–235 µm back from its end, clear of port 2's guard
            var plate = new Clipper2Lib.PathD([new(ex - 235, ey - 130), new(ex - 115, ey - 130), new(ex - 115, ey - 5), new(ex - 235, ey - 5)]);
            var metal = Clipper2Lib.Clipper.Union(new Clipper2Lib.PathsD { line }, new Clipper2Lib.PathsD { plate }, Clipper2Lib.FillRule.NonZero);
            var post = Clipper2Lib.Clipper.InflatePaths(metal, -Bst.Enclosure, Clipper2Lib.JoinType.Miter, Clipper2Lib.EndType.Polygon, 4, 6);
            var v = Bst.View();
            var pts = metal[0].Select(p => (p.x, p.y)).ToArray();
            v.Shapes.Add(Bst.Poly(Bst.M1, pts));
            v.Shapes.Add(Bst.Poly(Bst.M2, pts));
            v.Shapes.Add(Bst.Poly(Bst.Via, post[0].Select(p => (p.x, p.y))));
            v.Shapes.Add(Bst.Port(1, 0, 0, CircuitRF.Design.Layout.LayoutRotation.R0, Bst.M1));
            v.Shapes.Add(Bst.Port(2, ex, ey, CircuitRF.Design.Layout.LayoutRotation.R180, Bst.M1));
            Directory.CreateDirectory(Path.Combine(Bst.Ws, cell, "layout"));
            Bst.Save(cell, v, $"R45{suffix} with a 120 µm stacked plate below its far feed");
        }
        // R30w, R30w_05: R30's line with Metal2 24 µm wide (the post still inset 2 µm from Metal1's 20 µm)
        foreach (var (suffix, len) in new[] { ("", 1000.0), ("_05", 500.0) })
        {
            string cell = $"R30w{suffix}";
            var c = Bst9.Centre(30, len);
            Clipper2Lib.PathD Ring(double half)
            {
                var r = new Clipper2Lib.PathD(Bst9.Offset(c, half).Select(p => new Clipper2Lib.PointD(p.X, p.Y)));
                if (!Clipper2Lib.Clipper.IsPositive(r)) r.Reverse();
                return r;
            }
            var m1 = Ring(Bst9.W / 2); var m2 = Ring(Bst9.W / 2 + Bst.Enclosure);
            var post = Clipper2Lib.Clipper.InflatePaths(new Clipper2Lib.PathsD { m1 }, -Bst.Enclosure, Clipper2Lib.JoinType.Miter, Clipper2Lib.EndType.Polygon, 4, 6);
            var v = Bst.View();
            v.Shapes.Add(Bst.Poly(Bst.M1, m1.Select(p => (p.x, p.y))));
            v.Shapes.Add(Bst.Poly(Bst.M2, m2.Select(p => (p.x, p.y))));
            v.Shapes.Add(Bst.Poly(Bst.Via, post[0].Select(p => (p.x, p.y))));
            v.Shapes.Add(Bst.Port(1, 0, 0, CircuitRF.Design.Layout.LayoutRotation.R0, Bst.M1));
            v.Shapes.Add(Bst.Port(2, c[^1].X, c[^1].Y, CircuitRF.Design.Layout.LayoutRotation.R180, Bst.M1));
            Directory.CreateDirectory(Path.Combine(Bst.Ws, cell, "layout"));
            Bst.Save(cell, v, $"R30{suffix} with Metal2 {Bst9.W + 2 * Bst.Enclosure} µm wide");
        }
    }

    /// <summary>A.3 — every band element against every metal-to-metal post on its level: wholly inside, wholly outside, or
    /// straddling (judged at points 1 % in from each vertex, as BST-4's film test); the straddlers' area outside or
    /// inside the post (by the centroid's side), and whether each carries a band vertical.</summary>
    public static void Straddle(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var b = Bst9.Build(l, Bst9.Parse(cfg), deembed: false, out _);
        var m = b.Mesh;
        var vias = b.Meshed.ViaList.Where(v => !v.ToGround).ToList();
        var withVertical = new HashSet<int>();
        foreach (var x in m.Bases) if (PlanarBandMesh.IsBandVertical(m, x)) { withVertical.Add(x.CellA); withVertical.Add(x.CellB); }
        int inside = 0, outside = 0, straddle = 0, straddleV = 0;
        double wrongArea = 0, bandArea = 0;
        for (int ci = 0; ci < m.Cells.Count; ci++)
        {
            var c = m.Cells[ci];
            if (!c.IsBand || c.Shape is not { } sh) continue;
            var posts = vias.Where(v => v.LowerLayerIndex == c.LayerIndex || v.UpperLayerIndex == c.LayerIndex).SelectMany(v => v.Polygons).ToList();
            if (posts.Count == 0) continue;
            bandArea += c.Area;
            var ring = sh.Ring;
            double cx = ring.Average(p => p.X), cy = ring.Average(p => p.Y);
            bool In(double x, double y) => posts.Any(p => p.Contains(x, y));
            var at = ring.Select(p => In(p.X + 0.01 * (cx - p.X), p.Y + 0.01 * (cy - p.Y))).ToList();
            if (at.All(t => t)) inside++;
            else if (at.All(t => !t)) outside++;
            else
            {
                straddle++;
                if (withVertical.Contains(ci)) straddleV++;
                // the part on the other side from the centroid, by a fine sample
                bool centreIn = In(c.CentroidX, c.CentroidY);
                var (x0, x1, y0, y1) = (ring.Min(p => p.X), ring.Max(p => p.X), ring.Min(p => p.Y), ring.Max(p => p.Y));
                int n = 120, hit = 0, tot = 0;
                var poly = new PlanarPolygon(ring);
                for (int i = 0; i < n; i++) for (int j = 0; j < n; j++)
                {
                    double x = x0 + (i + 0.5) / n * (x1 - x0), y = y0 + (j + 0.5) / n * (y1 - y0);
                    if (!poly.Contains(x, y)) continue;
                    tot++;
                    if (In(x, y) != centreIn) hit++;
                }
                if (tot > 0) wrongArea += c.Area * hit / tot;
            }
        }
        Console.WriteLine($"{cell} [{cfg}]: band elements on a post's level {inside + outside + straddle}: inside {inside}, outside {outside}, " +
                          $"STRADDLING {straddle} ({straddleV} with a band vertical); straddlers' area on the far side of their centroid " +
                          $"{wrongArea * 1e12:F2} µm² of {bandArea * 1e12:F0} µm² of band");
    }
}

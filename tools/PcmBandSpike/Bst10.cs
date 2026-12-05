// BST-10 — the band's DC network on long elements (docs/briefs/brief-bst-10-band-dc-network.md), Part A.
// Release only. DC solves only: no fill, seconds each.
//
//   --bst10 fixtures                          writes S<deg> / S<deg>_05: a Metal1 strip, 20 µm wide, at the angle, 1 mm and
//                                             0.5 mm long, its two ends cut VERTICALLY (axis-parallel ports), no feeds
//   --bst10 oracle <R|S> <model> <cfg,..>     per angle, R(θ) − R(θ,05) under each DC model (0 = one node per cell, 2 = atoms
//                                             + rooftops; 1 and 3 were measured in Part A and removed), against R(0) − R(0,05) and against
//                                             Rs·0.5 mm/W; model = m1only | full (two levels; cfg v2 for the two-level band)
//   --bst10 census                            every shipped band example: where strip halves land (cell kind, aspect), the
//                                             cells split and declined
//   --bst10 examples                          every shipped band example's 0 Hz point under model 0 and the shipped model
//   --bst10 lf2 <cell> <cfg>                  S21 at the first fitted point above the fit floor and the substituted one below

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;

internal static class Bst10
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "fixtures": Fixtures(); break;
            case "fixtures15": Fixtures15(); break;
            case "oracle": Oracle(rest[0], rest[1], rest[2]); break;
            case "census": Census(); break;
            case "examples": Examples(); break;
            case "lf2": Lf2(rest[0], rest[1]); break;
            case "shunt": Shunt(rest[0]); break;
            case "probe": Probe(rest[0], rest[1]); break;
            default: Console.Error.WriteLine("--bst10 fixtures | oracle | census | examples | lf2"); break;
        }
    }

    private static void Fixtures()
    {
        const double W = 20;
        foreach (double deg in new[] { 0.0, 15, 30, 45 })
            foreach (var (suffix, len) in new[] { ("", 1000.0), ("_05", 500.0) })
            {
                string cell = $"S{deg:F0}{suffix}";
                double th = deg * Math.PI / 180, h = W / 2 / Math.Cos(th);
                double x1 = len * Math.Cos(th), y1 = len * Math.Sin(th);
                var v = Bst.View();
                v.Shapes.Add(Bst.Poly(Bst.M1, [(0, -h), (x1, y1 - h), (x1, y1 + h), (0, h)]));
                v.Shapes.Add(Bst.Port(1, 0, 0, LayoutRotation.R0, Bst.M1));
                v.Shapes.Add(Bst.Port(2, x1, y1, LayoutRotation.R180, Bst.M1));
                Directory.CreateDirectory(Path.Combine(Bst.Ws, cell, "layout"));
                Bst.Save(cell, v, $"a {W} µm Metal1 strip, {len} µm at {deg}°, ends cut vertically");
            }
    }

    /// <summary>R&lt;deg&gt;_15: BST-9's rotated stacked line with 1.5 mm of oblique run, for a second 0.5 mm difference.</summary>
    private static void Fixtures15()
    {
        foreach (double deg in new[] { 0.0, 15, 30, 45 })
        {
            string cell = $"R{deg:F0}_15";
            var c = Bst9.Centre(deg, 1500);
            var ring = Bst9.Offset(c, Bst9.W / 2);
            var path = new Clipper2Lib.PathD(ring.Select(p => new Clipper2Lib.PointD(p.X, p.Y)));
            if (!Clipper2Lib.Clipper.IsPositive(path)) path.Reverse();
            var post = Clipper2Lib.Clipper.InflatePaths(new Clipper2Lib.PathsD { path }, -Bst.Enclosure, Clipper2Lib.JoinType.Miter, Clipper2Lib.EndType.Polygon, 4, 6);
            var v = Bst.View();
            var pts = path.Select(p => (p.x, p.y)).ToArray();
            v.Shapes.Add(Bst.Poly(Bst.M1, pts));
            v.Shapes.Add(Bst.Poly(Bst.M2, pts));
            v.Shapes.Add(Bst.Poly(Bst.Via, post[0].Select(p => (p.x, p.y))));
            v.Shapes.Add(Bst.Port(1, 0, 0, LayoutRotation.R0, Bst.M1));
            v.Shapes.Add(Bst.Port(2, c[^1].X, c[^1].Y, LayoutRotation.R180, Bst.M1));
            Directory.CreateDirectory(Path.Combine(Bst.Ws, cell, "layout"));
            Bst.Save(cell, v, $"BST-9's stacked line, 1500 µm at {deg}°");
        }
    }

    internal static double R12(Bst.Built b, Bst.Loaded l, int model)
    {
        var ports = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        return -1 / PlanarDcSolve.Solve(b.Meshed, b.Mesh, ports, bandAtoms: model != 0).Y[0, 1].Real;
    }

    private static string AtomStats(PlanarMesh mesh)
    {
        var halves = mesh.Bases.Select(bs => bs.IsEdge || (bs.Direction != PlanarBasisDirection.Z && !bs.AttachesToGround && !bs.IsSegment
                                                     && (mesh.Cells[bs.CellA].IsBand || mesh.Cells[bs.CellB].IsBand))
                                         ? PlanarBasisFunctions.HalfSupports(mesh, bs) : ((PlanarBasisHalf, PlanarBasisHalf)?)null).ToArray();
        var a = PlanarDcAtoms.Build(mesh, halves);
        if (Environment.GetEnvironmentVariable("BST10_WHY") == "on")
            foreach (int c in a.DeclinedCells)
            {
                var ce = mesh.Cells[c];
                var hs = halves.Where(h => h is { } x && (x.Item1.CellIndex == c || x.Item2.CellIndex == c))
                               .SelectMany(h => new[] { h!.Value.Item1, h.Value.Item2 }).Where(h => h.CellIndex == c);
                Console.WriteLine($"   declined cell {c}: {(ce.Shape?.Kind.ToString() ?? "grid")}, ring {PlanarDcAtoms.RingOf(ce).Count}, area {ce.Area * 1e12:F3} µm², halves: " +
                    string.Join(" ", hs.Select(h => $"[{(h.IsWholeCell ? "whole" : "part")} A={h.Area * 1e12:F3} flow={PlanarDcAtoms.FlowOf(h)?.X:F3},{PlanarDcAtoms.FlowOf(h)?.Y:F3}]")));
                Console.WriteLine("      ring " + string.Join(" ", PlanarDcAtoms.RingOf(ce).Select(p => $"({p.X * 1e6:F4},{p.Y * 1e6:F4})")));
            }
        int z = mesh.Bases.Count(bs => (bs.Direction == PlanarBasisDirection.Z || bs.AttachesToGround) && (a.TryGet(bs.CellA, out _) || (!bs.AttachesToGround && a.TryGet(bs.CellB, out _))));
        return $"{a.SplitCells} cells split into {a.AtomCount} atoms, {a.Declined} declined, {z} verticals on them";
    }

    private static readonly int[] Models = (Environment.GetEnvironmentVariable("BST10_MODELS") ?? "0,2").Split(',').Select(int.Parse).ToArray();

    // BST10_PAIR=long,short suffixes (default ",_05"): the two lengths whose difference is 0.5 mm of oblique line
    private static readonly string[] Pairs = (Environment.GetEnvironmentVariable("BST10_PAIR") ?? ",_05").Split(',');

    private static void Oracle(string family, string model, string cfgs)
    {
        double[] angles = [15, 30, 45];
        string ms = string.Join(" / ", Models);
        Console.WriteLine($"| θ | cfg | ΔR model {ms} (mΩ, 0.5 mm) | vs 0° (%) {ms} | vs Rs·L/W (%) {ms} | atoms |");
        Console.WriteLine("|---|---|---|---|---|---|");
        foreach (var cfgText in cfgs.Split(','))
        {
            var cfg = Bst9.Parse(cfgText);
            (double[] R, string Stats, double Rs) Pair(double deg)
            {
                var r = new double[Models.Length];
                string stats = "";
                double rs = 0;
                foreach (var (suffix, sgn) in new[] { (Pairs[0], 1.0), (Pairs[1], -1.0) })
                {
                    var l = Bst.Load($"{family}{deg:F0}{suffix}");
                    PlanarBandMesh.PostOutlinesIgnoredForTest = cfg.NoPost;
                    var b = Bst.Build(l, model, Bst9.Settings(l, cfg), deembed: false);
                    var lay = b.Meshed.Layers[l.M1];
                    rs = 1 / (lay.SigmaSm * lay.ThicknessM);
                    for (int m = 0; m < Models.Length; m++) r[m] += sgn * R12(b, l, Models[m]);
                    stats += (stats.Length > 0 ? "; " : "") + AtomStats(b.Mesh);
                }
                return (r, stats, rs);
            }
            var (r0, _, rs0) = Pair(0);
            double analytic = rs0 * 500e-6 / 20e-6;
            string J(Func<int, string> f) => string.Join(" / ", Enumerable.Range(0, Models.Length).Select(f));
            Console.WriteLine($"| 0 | {cfgText} | {J(m => (r0[m] * 1e3).ToString("F3", Inv))} | — | {J(m => Pct(r0[m], analytic))} | |");
            foreach (double deg in angles)
            {
                var (r, stats, _) = Pair(deg);
                Console.WriteLine($"| {deg:F0} | {cfgText} | {J(m => (r[m] * 1e3).ToString("F3", Inv))} | {J(m => Pct(r[m], r0[m]))} | {J(m => Pct(r[m], analytic))} | {stats} |");
            }
        }
    }

    private static string Pct(double a, double b) { double v = Math.Round(100 * (a / b - 1), 2); return v == 0 ? "0.00" : v.ToString("+0.00;−0.00", Inv); }

    // ── where strip halves land ───────────────────────────────────────────────────────────────────

    private static void Census()
    {
        Console.WriteLine("| Setup | band elements | cells with a strip: grid / rotated rect / trapezoid | longest aspect (rect) | split / atoms / declined | segment rooftops beside a band |");
        Console.WriteLine("|---|---|---|---|---|---|");
        foreach (var (cem, rel, setup, source) in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM9_ONLY")))
        {
            var pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            if (pre.PlanarMesh is not { } pm || !PlanarBandMesh.HasBand(pm.Mesh)) continue;
            var mesh = pm.Mesh;
            if (mesh.BlockSource is { } src) mesh = src;
            var halves = new (PlanarBasisHalf, PlanarBasisHalf)?[mesh.Bases.Count];
            var band = new bool[mesh.Cells.Count];
            foreach (var bs in mesh.Bases) if (bs.IsEdge) band[bs.CellA] = band[bs.CellB] = true;
            int segBeside = 0;
            for (int i = 0; i < mesh.Bases.Count; i++)
            {
                var bs = mesh.Bases[i];
                if (bs.Direction == PlanarBasisDirection.Z || bs.AttachesToGround) continue;
                if (bs.IsSegment || mesh.Cells[bs.CellA].IsBlock || mesh.Cells[bs.CellB].IsBlock)
                {
                    if (band[bs.CellA] || band[bs.CellB]) segBeside++;
                    continue;
                }
                if (mesh.Cells[bs.CellA].IsCut || mesh.Cells[bs.CellB].IsCut) continue;
                if (!bs.IsEdge && !band[bs.CellA] && !band[bs.CellB]) continue;
                halves[i] = PlanarBasisFunctions.HalfSupports(mesh, bs);
            }
            var strip = new HashSet<int>();
            foreach (var h in halves)
                if (h is { } hp)
                    foreach (var x in new[] { hp.Item1, hp.Item2 })
                        if (!x.IsWholeCell && x.Area < (1 - 1e-9) * (mesh.Cells[x.CellIndex].Shape?.Area ?? mesh.Cells[x.CellIndex].Area))
                            strip.Add(x.CellIndex);
            int grid = 0, rect = 0, trap = 0; double aspect = 0;
            foreach (int c in strip)
            {
                var ce = mesh.Cells[c];
                if (ce.Shape is not { } sh) { grid++; continue; }
                if (sh.Kind == PlanarElementKind.CurvedRowTrapezoid) { trap++; continue; }
                rect++;
                var r = sh.Ring;
                double a = Math.Sqrt(Math.Pow(r[1].X - r[0].X, 2) + Math.Pow(r[1].Y - r[0].Y, 2));
                double b = Math.Sqrt(Math.Pow(r[2].X - r[1].X, 2) + Math.Pow(r[2].Y - r[1].Y, 2));
                aspect = Math.Max(aspect, Math.Max(a, b) / Math.Min(a, b));
            }
            var atoms = PlanarDcAtoms.Build(mesh, halves);
            if (Environment.GetEnvironmentVariable("BST10_DUMP") == "on")
                foreach (var plan in atoms.Plans)
                {
                    var ce = mesh.Cells[plan.Cell];
                    Console.WriteLine($"  cell {plan.Cell} L{ce.LayerIndex} band {ce.IsBand} [{ce.XMin * 1e6:F2},{ce.XMax * 1e6:F2}]x[{ce.YMin * 1e6:F2},{ce.YMax * 1e6:F2}] µm atoms {plan.NU}x{plan.NV} cutsU {string.Join(",", plan.CutsU.Select(x => (x * 1e6).ToString("F2")))} cutsV {string.Join(",", plan.CutsV.Select(x => (x * 1e6).ToString("F2")))}");
                    for (int i = 0; i < mesh.Bases.Count; i++)
                    {
                        var bs = mesh.Bases[i];
                        if (bs.CellA != plan.Cell && bs.CellB != plan.Cell) continue;
                        string hs = halves[i] is { } hp ? string.Join(" ", new[] { hp.Item1, hp.Item2 }.Where(x => x.CellIndex == plan.Cell).Select(x => $"half area {x.Area * 1e12:F1} µm² whole {x.IsWholeCell}")) : "";
                        Console.WriteLine($"    basis {i} {bs.Direction} wall {bs.IsWall} gnd {bs.AttachesToGround} A {bs.CellA} B {bs.CellB} {hs}");
                    }
                }
            Console.WriteLine($"| {rel} | {pm.BandElements:N0} ({mesh.Cells.Count(x => x.IsBand)} cells, {mesh.Bases.Count(x => x.IsWall)} wall bases) | {grid} / {rect} / {trap} | {aspect:F0} | {atoms.SplitCells} / {atoms.AtomCount} / {atoms.Declined} | {segBeside} |");
        }
    }

    // ── the shipped examples' 0 Hz points ─────────────────────────────────────────────────────────

    private static void Examples()
    {
        string results = Path.Combine(Path.GetTempPath(), "bst10-results");
        Console.WriteLine("| Setup | band elements | split cells | DC S21 model 0 | DC S21 now | through R model 0 | now | moved |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var (cem, rel, setup, source) in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM9_ONLY")))
        {
            var pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            if (pre.PlanarMesh is not { } pm) continue;
            setup.Frequency = new CircuitRF.Core.Design.FrequencySpec("0", "0", 1, CircuitRF.Core.Design.SweepKind.Linear, "Hz", "Hz");
            (Complex[,]? S, string? Err, double T) At(int m)
            {
                PlanarDcAtoms.Split = m != 0;
                var sw = Stopwatch.StartNew();
                var r = EmRunService.Run(setup, source, results);
                if (r.Data?["S"] is not { } s) return (null, $"{r.Status} {r.Error}", sw.Elapsed.TotalSeconds);
                int n = s.Axes[1].Length;
                var x = new Complex[n, n];
                for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) x[i, j] = s.ComplexValues[i * n + j];
                return (x, null, sw.Elapsed.TotalSeconds);
            }
            var (a, ea, _) = At(0);
            var (b, eb, tb) = At(Environment.GetEnvironmentVariable("BST10_SAME") == "on" ? 0 : 2);
            PlanarDcAtoms.Split = true;
            if (a is null || b is null) { Console.WriteLine($"| {rel} | {pm.BandElements} | | {ea} | {eb} | | | |"); continue; }
            int np = a.GetLength(0);
            double moved = 0;
            for (int i = 0; i < np; i++) for (int j = 0; j < np; j++) moved = Math.Max(moved, (a[i, j] - b[i, j]).Magnitude);
            string s21a = np > 1 ? a[1, 0].Real.ToString("F9", Inv) : a[0, 0].Real.ToString("F9", Inv);
            string s21b = np > 1 ? b[1, 0].Real.ToString("F9", Inv) : b[0, 0].Real.ToString("F9", Inv);
            // the through resistance between the two port references (real at DC): S21 = 2√(Z1Z2)/(Z1 + Z2 + R)
            double z1 = setup.Port1Z0.Real, z2 = setup.Port2Z0.Real;
            string Rof(Complex[,] s) => np > 1 && s[1, 0].Real > 1e-12 ? $"{(2 * Math.Sqrt(z1 * z2) / s[1, 0].Real - z1 - z2) * 1e3:F3} mΩ" : "";
            Console.WriteLine($"| {rel} | {pm.BandElements:N0} | | {s21a} | {s21b} | {Rof(a)} | {Rof(b)} | {moved:E2} |");
            Console.Error.WriteLine($"{rel}: {tb:F1} s");
        }
    }

    /// <summary>A two-port example's DC Z12 (a shunt's resistance) and Z11, through EmRunService, with the via walls on and
    /// off, the atoms on and off, at several cells across.</summary>
    private static void Shunt(string only)
    {
        string results = Path.Combine(Path.GetTempPath(), "bst10-results");
        foreach (var (cem, rel, setup, source) in Pcm9.PlanarSetups(only))
        {
            var drawn = setup.PlanarMesh;
            setup.Frequency = new CircuitRF.Core.Design.FrequencySpec("0", "0", 1, CircuitRF.Core.Design.SweepKind.Linear, "Hz", "Hz");
            foreach (int across in new[] { 4, 6, 8, 12 })
                foreach (bool walls in new[] { true, false })
                {
                    var line = $"{rel} across {across} walls {walls}:";
                    foreach (bool atoms in new[] { false, true })
                    {
                        setup.PlanarMesh = drawn with { Auto = false, MinCellsAcrossConductor = across, ViaWalls = walls };
                        PlanarDcAtoms.Split = atoms;
                        var r = EmRunService.Run(setup, source, results);
                        PlanarDcAtoms.Split = true;
                        if (r.Data?["S"] is not { } sc) { line += $" {r.Status} {r.Error}"; continue; }
                        var S = new Complex[2, 2];
                        for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) S[i, j] = sc.ComplexValues[i * 2 + j];
                        // Z = Z0 (I + S)(I − S)⁻¹
                        var a = new Complex[2, 2] { { 1 - S[0, 0], -S[0, 1] }, { -S[1, 0], 1 - S[1, 1] } };
                        var det = a[0, 0] * a[1, 1] - a[0, 1] * a[1, 0];
                        var inv = new Complex[2, 2] { { a[1, 1] / det, -a[0, 1] / det }, { -a[1, 0] / det, a[0, 0] / det } };
                        var b = new Complex[2, 2] { { 1 + S[0, 0], S[0, 1] }, { S[1, 0], 1 + S[1, 1] } };
                        Complex z11 = 50 * (b[0, 0] * inv[0, 0] + b[0, 1] * inv[1, 0]);
                        Complex z12 = 50 * (b[0, 0] * inv[0, 1] + b[0, 1] * inv[1, 1]);
                        line += $"  atoms {(atoms ? "on " : "off")}: Z12 {z12.Real * 1e3:F4} mΩ, Z11 {z11.Real * 1e3:F4} mΩ;";
                    }
                    Console.WriteLine(line);
                }
            setup.PlanarMesh = drawn;
        }
    }

    private static void Probe(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var c = Bst9.Parse(cfg);
        PlanarBandMesh.PostOutlinesIgnoredForTest = c.NoPost;
        var b = Bst.Build(l, Environment.GetEnvironmentVariable("BST_MODEL") ?? "m1only", Bst9.Settings(l, c), deembed: false);
        var p = b.Meshed;
        Console.WriteLine($"fmax {p.MaxFrequencyHz / 1e9} GHz, general {p.RequiresGeneralKernel}, slab h {p.Slab.HeightM}");
        foreach (var ly in p.Layers) Console.WriteLine($"  layer {ly.Name}: σ {ly.SigmaSm} t {ly.ThicknessM} z {ly.ZM} polys {ly.Polygons.Count}");
        Console.WriteLine($"  vias {p.ViaList.Count}");
        if (p.RequiresGeneralKernel)
        {
            var es = p.EffectiveStack;
            Console.WriteLine($"  stack bottom {es.Bottom} top {es.Top}: " + string.Join(" | ", es.Layers.Select(x => $"{x.ThicknessM * 1e6:F3} µm εr {x.Material.EpsR} tanδ {x.Material.TanD}")));
        }
        var st = Bst9.Settings(l, c);
        foreach (var pi in typeof(PlanarMeshSettings).GetProperties())
        {
            if (pi.GetIndexParameters().Length > 0 || pi.PropertyType == typeof(PlanarMeshSettings)) continue;
            object? x = pi.GetValue(st), y = pi.GetValue(PlanarMeshSettings.Default);
            if (!Equals(x, y)) Console.WriteLine($"  differs: {pi.Name} = {x} (default {y})");
        }
        Console.WriteLine($"  cpw {st.CellsPerWavelength} across {st.MinCellsAcrossConductor} edge {st.EdgeMesh}/{st.EdgeCells} model {st.CurrentModel} merge {st.RooftopMerging} local {st.LocalGrid} stacked {st.StackedRegions} meshf {st.MeshFrequencyHz} floor {st.DetailFloorDivisor}");
        var m = b.Mesh;
        Console.WriteLine($"  cells {m.Cells.Count}, band {m.Cells.Count(x => x.IsBand)}: " + string.Join(", ", m.Cells.Where(x => x.IsBand).GroupBy(x => x.Shape!.Kind).Select(g => $"{g.Key} {g.Count()}")));
        Console.WriteLine("  " + AtomStats(m));
        var ts = PlanarMeshSettings.Default with
        {
            Auto = false, BoundaryCells = PlanarBoundaryCells.Band, MinCellsAcrossConductor = c.Across,
            RooftopMerging = true, StackedRegions = true, LocalGrid = true,
        };
        var m2 = new PlanarKernel().Mesh(p, ts, ports: l.Ports).Mesh;
        Console.WriteLine($"  test settings: cells {m2.Cells.Count}, band " + string.Join(", ", m2.Cells.Where(x => x.IsBand).GroupBy(x => x.Shape!.Kind).Select(g => $"{g.Key} {g.Count()}")));
        string Count(PlanarProblem q) { var mm = new PlanarKernel().Mesh(q, ts, ports: l.Ports).Mesh; return $"cells {mm.Cells.Count}, band " + string.Join(", ", mm.Cells.Where(x => x.IsBand).GroupBy(x => x.Shape!.Kind).Select(g => $"{g.Key} {g.Count()}")); }
        Console.WriteLine("  one level, same slab: " + Count(new PlanarProblem([p.Layers[0]], p.Slab, p.MaxFrequencyHz)));
        Console.WriteLine("  one level, GaAsStarter: " + Count(new PlanarProblem([p.Layers[0]], GroundedSlab.GaAsStarter, p.MaxFrequencyHz)));
        Console.WriteLine("  one level, GaAsStarter, 1 µm metal: " + Count(new PlanarProblem([p.Layers[0] with { ThicknessM = 3e-6, SigmaSm = 4.1e7 }], GroundedSlab.GaAsStarter, p.MaxFrequencyHz)));
        {
            PlanarPort[] tp = [new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0), new(2, l.Ports[1].Location, PlanarPortSide.MaxX, 50.0)];
            var mm = new PlanarKernel().Mesh(new PlanarProblem([p.Layers[0]], GroundedSlab.GaAsStarter, p.MaxFrequencyHz), ts, ports: tp).Mesh;
            Console.WriteLine($"  one level, plain ports: cells {mm.Cells.Count}");
            var mn = new PlanarKernel().Mesh(new PlanarProblem([p.Layers[0]], GroundedSlab.GaAsStarter, p.MaxFrequencyHz), ts).Mesh;
            Console.WriteLine($"  one level, no ports: cells {mn.Cells.Count}");
            var fresh = new PlanarConductorLayer("Metal1", [new PlanarPolygon(p.Layers[0].Polygons[0].Outer.ToList())], 4.1e7, 3e-6, 100e-6);
            var mf = new PlanarKernel().Mesh(new PlanarProblem([fresh], GroundedSlab.GaAsStarter, 30e9), ts, ports: tp).Mesh;
            Console.WriteLine($"  fresh layer: cells {mf.Cells.Count}, band {mf.Cells.Count(x => x.IsBand)}");
            Console.WriteLine($"  fixture layer films {p.Layers[0].Films.Count}, holes {p.Layers[0].Polygons[0].HoleRings.Count}, verts {p.Layers[0].Polygons[0].Outer.Count}");
        }
        Console.WriteLine($"  slab {p.Slab} / starter {GroundedSlab.GaAsStarter}; layer0 {p.Layers[0] with { Polygons = [] }}");
        foreach (var pl in p.Layers[0].Polygons) Console.WriteLine("  ring " + string.Join(" ", pl.Outer.Select(v => $"({v.X * 1e6:F3},{v.Y * 1e6:F3})")));
    }

    // ── LF2's continuity ──────────────────────────────────────────────────────────────────────────

    private static void Lf2(string cell, string cfg)
    {
        var l = Bst.Load(cell);
        var c = Bst9.Parse(cfg);
        PlanarBandMesh.PostOutlinesIgnoredForTest = c.NoPost;
        var b = Bst.Build(l, Environment.GetEnvironmentVariable("BST_MODEL") ?? "full", Bst9.Settings(l, c), deembed: true);
        var ports = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        double h = b.Meshed.RequiresGeneralKernel ? b.Meshed.EffectiveStack.TopZ : b.Meshed.Slab.HeightM;
        double floor = Dcim.LowestFittableFrequency(h);
        double[] f = [0.9 * floor, 1.1 * floor];
        foreach (int m in new[] { 0, 2 })
        {
            PlanarDcAtoms.Split = m != 0;
            var sw = Stopwatch.StartNew();
            var r = PlanarSolve.Run(b.Meshed, b.Mesh, ports, f, Bst.SolveSettings(true), null, b.Leads);
            PlanarDcAtoms.Split = true;
            var s = r.Points.Select(p => p.S![1, 0]).ToArray();
            Console.WriteLine($"{cell} [{cfg}] model {m}: floor {floor / 1e6:F2} MHz; |S21| {f[0] / 1e6:F2} MHz (substituted) {s[0].Magnitude:F7}, " +
                              $"{f[1] / 1e6:F2} MHz (fitted) {s[1].Magnitude:F7}, Δ|S21| {s[1].Magnitude - s[0].Magnitude:E2} " +
                              $"({20 * Math.Log10(s[1].Magnitude / s[0].Magnitude):F5} dB), {sw.Elapsed.TotalSeconds:F0} s");
        }
    }
}

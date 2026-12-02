// PCM-10 — what the conforming-mesh series left open (brief-pcm-10-open-items.md). Release only; one solve at a time, on a
// COPY of examples/ (PCM9_EXAMPLES).
//
//   --pcm10 census     the strip halves of one example's band mesh (PCM10_ONLY, default the Klopfenstein taper): per grid cell
//                      that carries one, how many strips, on which faces, what else the cell carries
//   --pcm10 taper      one example at PCM10_FREQS (GHz), Band, with the strip-charge move restricted to PCM10_CLASS

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using RfCore;
using NumFlat;
using CircuitRF.Engine.Tests.Mom.Support;

internal static class Pcm10
{
    public static void Run(string which)
    {
        if (which == "census") Census();
        else if (which == "taper") Taper();
        else if (which == "censusall") CensusAll();
        else if (which == "ladder") Ladder();
        else if (which == "aimwall") AimWall();
        else if (which == "rim") Rim();
        else Console.Error.WriteLine("--pcm10 census | taper");
    }

    /// <summary>R-pcm10-3 — the bordered accelerated operator against the dense band fill on the backside via at the end of a
    /// feed (PCM10_FEED µm, PCM10_MIN cells across): per block, the largest entry difference and the product's.</summary>
    private static void AimWall()
    {
        double feed = double.Parse(Environment.GetEnvironmentVariable("PCM10_FEED") ?? "600", CultureInfo.InvariantCulture);
        int minc = int.Parse(Environment.GetEnvironmentVariable("PCM10_MIN") ?? "2", CultureInfo.InvariantCulture);
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        static PlanarPolygon R(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", (feed > 0 ? [R(-feed, -20, 1, 20), R(0, -50, 130, 50)] : [R(0, -50, 130, 50)]), 4.1e7, 3e-6, 100e-6)],
            GroundedSlab.GaAsStarter, 10e9, Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [R(50, -30, 110, 30)], 4.1e7)]);
        double omega = 2 * Math.PI * 10e9;
        string cases = Environment.GetEnvironmentVariable("PCM10_CASES") ?? "wst";
        foreach (var (name, bc, walls) in new[] { ("band, walls", PlanarBoundaryCells.Band, true), ("band, solid via", PlanarBoundaryCells.Band, false),
                                                 ("staircase", PlanarBoundaryCells.Staircase, true) })
        {
            if (!cases.Contains(name[0] == 's' ? 't' : walls ? 'w' : 's')) continue;
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: minc) { BoundaryCells = bc, ViaWalls = walls };
            var mesh = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            int n = mesh.Bases.Count;
            var levels = PlanarLevels.From(p);
            var sw = Stopwatch.StartNew();
            var set = PlanarFrequencyKernel.Fit(p, 10e9).Set!;
            Console.WriteLine($"   fit {sw.Elapsed.TotalSeconds:F1} s"); sw.Restart();
            var st = PlanarFillSettings.Default;
            Complex[,] z;
            PlanarBorderedAimOperator op;
            bool band = bc == PlanarBoundaryCells.Band;
            if (band)
            {
                var dc = PlanarBandFill.BuildCores(mesh, st);
                var zm = PlanarSystem.BuildMultiLevel(dc, set.For(dc.GridCores), levels, omega).Matrix;
                z = new Complex[n, n]; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) z[i, j] = zm[i, j];
                Console.WriteLine($"   dense {sw.Elapsed.TotalSeconds:F1} s"); sw.Restart();
                var ac = PlanarBandFill.BuildCores(mesh, st, geometryOnlyGrid: true);
                op = PlanarBorderedAimOperator.Build(PlanarAimGeometry.Build(ac, 100e-6, new PlanarAimSettings { KeepNearExact = true }),
                                                     set.For(ac.GridCores), levels, omega);
            }
            else
            {
                var dc = PlanarFill.BuildCores(mesh, st);
                var zm = PlanarSystem.BuildMultiLevel(dc, set.For(dc), levels, omega).Matrix;
                z = new Complex[n, n]; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) z[i, j] = zm[i, j];
                var ac = PlanarFill.BuildGeometryOnlyCores(mesh, st);
                op = PlanarBorderedAimOperator.Build(PlanarAimGeometry.Build(ac, 100e-6, new PlanarAimSettings { KeepNearExact = true }),
                                                     set.For(ac), levels, omega);
            }
            int nh = op.Report.HorizontalCount;
            double zmax = 0; foreach (var v in z) zmax = Math.Max(zmax, v.Magnitude);
            // border entries, by family of the vertical
            double bWall = 0, bVia = 0, bZz = 0;
            for (int k = nh; k < n; k++)
            {
                bool w = mesh.Bases[k].IsWall;
                for (int j = 0; j < nh; j++) { double d = (op.ExactAt(k, j) - z[k, j]).Magnitude; if (w) bWall = Math.Max(bWall, d); else bVia = Math.Max(bVia, d); }
                for (int j = nh; j < n; j++) bZz = Math.Max(bZz, (op.ExactAt(k, j) - z[k, j]).Magnitude);
            }
            double near = 0;
            for (int i = 0; i < nh; i++) for (int j = 0; j < nh; j++) { var e = op.ExactAt(i, j); if (e != Complex.Zero) near = Math.Max(near, (e - z[i, j]).Magnitude); }
            // the product, x on the horizontal block and on the border
            var rng = new Random(1);
            double Prod(int lo, int hi)
            {
                var x = new Complex[n]; for (int j = lo; j < hi; j++) x[j] = new Complex(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
                var y = op.Multiply(x); double d = 0, m = 0;
                for (int i = 0; i < n; i++) { Complex r = 0; for (int j = lo; j < hi; j++) r += z[i, j] * x[j]; d = Math.Max(d, (y[i] - r).Magnitude); m = Math.Max(m, r.Magnitude); }
                return d / m;
            }
            double ph = Prod(0, nh), pz = n > nh ? Prod(nh, n) : 0;
            // the solve: a gap 100 µm from the feed's open end
            var rhs = new NumFlat.Vec<Complex>(n);
            var xs = Enumerable.Range(0, nh).Where(b => mesh.Bases[b].Direction == PlanarBasisDirection.X)
                               .Select(b => (B: b, X: mesh.Cells[mesh.Bases[b].CellA].XMax)).ToList();
            double gapUm = double.Parse(Environment.GetEnvironmentVariable("PCM10_GAP") ?? (100 - feed).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            double gx = xs.Select(t => t.X).OrderBy(x => Math.Abs(x - gapUm * 1e-6)).First();
            foreach (var (b, x) in xs) if (x == gx) rhs[b] = 1.0;
            var zc = new NumFlat.Mat<Complex>(n, n); for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) zc[i, j] = z[i, j];
            var iDense = zc.Lu().Solve(rhs);
            var iAim = op.Solve(rhs);
            double dI = 0, mI = 0; for (int i = 0; i < n; i++) { dI = Math.Max(dI, (iDense[i] - iAim[i]).Magnitude); mI = Math.Max(mI, iDense[i].Magnitude); }
            var res = op.Multiply(iAim) - rhs; double rr = 0; for (int i = 0; i < n; i++) rr = Math.Max(rr, res[i].Magnitude);
            var resD = new Complex[n]; { var zi = op.Multiply(iDense); for (int i = 0; i < n; i++) resD[i] = zi[i] - rhs[i]; }
            string solveLine = ($"   solve: |ΔI|/max|I| {dI / mI:E2}, {op.LastIterations} iterations, GMRES residual {op.LastResidual:E2}, " +
                              $"max|Z_aim·I_aim − b| {rr:E2}, max|Z_aim·I_dense − b| {resD.Max(c => c.Magnitude):E2}, max|I| {mI:E2}");
            Console.WriteLine($"{name}: N {n} (h {nh}, border {n - nh}, walls {mesh.Bases.Count(b => b.IsWall)}), near {op.Report.NearEntries / ((double)nh * nh):P0}; " +
                              $"entry diff / max|Z|: border wall×h {bWall / zmax:E2}, via×h {bVia / zmax:E2}, zz {bZz / zmax:E2}, near hh {near / zmax:E2}; " +
                              $"product: x on h {ph:E2}, x on border {pz:E2}  [{sw.Elapsed.TotalSeconds:F1} s]");
            Console.WriteLine(solveLine);
            Console.WriteLine($"     gap at x = {gx * 1e6:F2} µm on {rhs.Count(c => c != Complex.Zero)} bases; largest |I|:");
            foreach (int b in Enumerable.Range(0, n).OrderByDescending(b => iDense[b].Magnitude).Take(6))
            {
                var bb = mesh.Bases[b];
                string kind = bb.IsWall ? "wall" : bb.Direction == PlanarBasisDirection.Z ? "via" : bb.IsEdge ? "band edge" : bb.Direction.ToString();
                var ca = mesh.Cells[bb.CellA];
                Console.WriteLine($"     basis {b} {kind} cell A {bb.CellA} ({0.5e6 * (ca.XMin + ca.XMax):F1}, {0.5e6 * (ca.YMin + ca.YMax):F1}) B {bb.CellB}: I {iDense[b]:E3}");
            }
            foreach (int b in Enumerable.Range(0, n).OrderByDescending(b => (iDense[b] - iAim[b]).Magnitude).Take(6))
            {
                var bb = mesh.Bases[b];
                string kind = bb.IsWall ? "wall" : bb.Direction == PlanarBasisDirection.Z ? "via" : bb.IsEdge ? "band edge" : bb.Direction.ToString();
                var ca = mesh.Cells[bb.CellA];
                Console.WriteLine($"     basis {b} {kind} at ({0.5e6 * (ca.XMin + ca.XMax):F1}, {0.5e6 * (ca.YMin + ca.YMax):F1}) µm: |ΔI| {(iDense[b] - iAim[b]).Magnitude:E2}, |I| {iDense[b].Magnitude:E2}");
            }
        }
    }

    /// <summary>R-pcm10-4 — what walls on a stacked region's rim could save: N with the region joints solid (today) against N
    /// with every via-joined region's footprint REMOVED (both plates kept, unjoined) — an upper bound, since rim walls would
    /// add their outline and ring back. PMS fixture S and the MMIC Stage example, at the product's default mesh settings.</summary>
    private static void Rim()
    {
        var ms = CircuitRF.Design.Layout.Em.EmSetup.DefaultPlanarMesh;
        void One(string name, PlanarProblem p, IReadOnlyList<PlanarPort> ports, PlanarMeshSettings st)
        {
            PlanarMeshReport M(PlanarProblem q) => SurfaceMesher.Mesh(q, st, PlanarEdgeReference.LocalConductorWidth, ports: ports);
            var sw = Stopwatch.StartNew();
            var solid = M(p);
            var mesh = solid.Mesh;
            int zAll = mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z);
            int zStack = mesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z && !b.IsWall && mesh.Cells[b.CellA].Stack >= 0);
            int stackCells = mesh.Cells.Count(c => c.Stack >= 0);
            // the via polygons that join a region: those the wall rule rejects (not to ground, wider than 4 × the via's length
            // is the rule; here simply the non-ground polygons over 100 µm, which on both fixtures are the region joints)
            static double Side(PlanarPolygon q) => Math.Max(q.Outer.Max(v => v.X) - q.Outer.Min(v => v.X), q.Outer.Max(v => v.Y) - q.Outer.Min(v => v.Y));
            var region = p.Vias!.SelectMany(v => v.ToGround ? [] : v.Polygons.Where(q => Side(q) >= 100e-6)).ToList();
            double perim = region.Sum(q => q.Outer.Select((v, i) => { var w = q.Outer[(i + 1) % q.Outer.Count]; return Math.Sqrt((w.X - v.X) * (w.X - v.X) + (w.Y - v.Y) * (w.Y - v.Y)); }).Sum());
            var noRegion = p with { Vias = p.Vias!.Select(v => v.ToGround ? v : v with { Polygons = v.Polygons.Where(q => Side(q) < 100e-6).ToList() }).Where(v => v.Polygons.Count > 0).ToList() };
            var nr = M(noRegion);
            Console.WriteLine($"| {name} | {st.BoundaryCells}{(st.LocalGrid ? ", local grid" : "")} | {solid.UnknownCount:N0} | {zAll:N0} ({zStack:N0} in {stackCells:N0} stacked-region cells) | " +
                              $"{region.Count} joint(s), perimeter {perim * 1e6:F0} µm | {nr.UnknownCount:N0} | {100.0 * (solid.UnknownCount - nr.UnknownCount) / solid.UnknownCount:F1} % | {sw.Elapsed.TotalSeconds:F1} |");
        }
        Console.WriteLine("| fixture | mesh | N (joints solid) | vertical bases | region joints | N joints removed | bound on the saving | s |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        var chip = SyntheticMmicChip.Build(SyntheticMmicChipSpec.S);
        foreach (var st in new[] { ms, new PlanarMeshSettings { LocalGrid = true } })
            One("PMS fixture S", chip.ToProblem(10e9), chip.Ports(), st);
        var (problem, ports, _, setup) = Meshed("Stage EM");
        One("MMIC Stage", problem, ports, setup.PlanarMesh);
    }

    private static string Only => Environment.GetEnvironmentVariable("PCM10_ONLY") ?? "Taper-MoM";

    private static double[] Freqs(string dflt) => (Environment.GetEnvironmentVariable("PCM10_FREQS") ?? dflt).Split(',')
        .Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();

    /// <summary>The example's problem and mesh as the run builds them (ground paths, feed leads, the setup's mesh).</summary>
    internal static (PlanarProblem Problem, IReadOnlyList<PlanarPort> Ports, PlanarMesh Mesh, EmSetup Setup) Meshed(string only)
    {
        var x = Pcm9.PlanarSetups(only).First();
        var (problem, ports) = Pcm9.ExtractPublic(x.Setup, x.Source);
        var meshed = PlanarGroundPath.Extend(problem, ports).Problem;
        var feed = PlanarFeedExtension.ExtendDetailed(meshed, ports, PlanarSolveSettings.Default.Calibration, null);
        meshed = feed.Problem;
        var rep = SurfaceMesher.Mesh(meshed, x.Setup.PlanarMesh, PlanarEdgeReference.LocalConductorWidth, ports: ports, leads: feed.Leads);
        return (meshed, ports, rep.Mesh, x.Setup);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // census
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal sealed record StripCell(int Cell, int Strips, int Faces, double StripAreaFraction, int GridHalves, int WholeBandHalves,
                                     bool FaceFullyBand, bool Overlap, bool OnBandElement);

    /// <summary>Every grid cell carrying a strip half, classified.</summary>
    internal static Dictionary<int, StripCell> Classify(PlanarMesh mesh)
    {
        var strips = new Dictionary<int, List<(PlanarBasisHalf H, int Basis)>>();
        var grid = new Dictionary<int, int>();
        var wholeBand = new Dictionary<int, int>();
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bb = mesh.Bases[b];
            if (bb.Direction == PlanarBasisDirection.Z) continue;
            PlanarBasisHalf ha, hb;
            try { (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, bb); }
            catch (ArgumentException) { continue; }                                   // a local-grid rooftop
            foreach (var h in new[] { ha, hb })
            {
                if (!h.IsWholeCell) (strips.TryGetValue(h.CellIndex, out var l) ? l : strips[h.CellIndex] = []).Add((h, b));
                else if (bb.IsEdge) wholeBand[h.CellIndex] = wholeBand.GetValueOrDefault(h.CellIndex) + 1;
                else grid[h.CellIndex] = grid.GetValueOrDefault(h.CellIndex) + 1;
            }
        }
        var outp = new Dictionary<int, StripCell>();
        foreach (var (c, l) in strips)
        {
            var cell = mesh.Cells[c];
            if (cell.Shape is not null)
            {
                outp[c] = new StripCell(c, l.Count, -1, double.NaN, grid.GetValueOrDefault(c), wholeBand.GetValueOrDefault(c), false, false, true);
                continue;
            }
            double area = (cell.XMax - cell.XMin) * (cell.YMax - cell.YMin);
            // the face a strip sits on: its first two ring points
            var faces = l.Select(t => FaceOf(cell, t.H.Ring[0], t.H.Ring[1])).ToList();
            double frac = l.Sum(t => t.H.Area) / area;
            bool full = faces.Distinct().Any(f => l.Where((t, i) => faces[i] == f).Sum(t => t.H.Area) > area * (1 - 1e-9));
            outp[c] = new StripCell(c, l.Count, faces.Distinct().Count(), frac, grid.GetValueOrDefault(c), wholeBand.GetValueOrDefault(c),
                                    full, faces.Distinct().Count() > 1, false);
        }
        return outp;
    }

    private static int FaceOf(PlanarCell c, EmPoint a, EmPoint b)
    {
        double tol = 1e-9 * Math.Max(c.XMax - c.XMin, c.YMax - c.YMin);
        if (Math.Abs(a.X - c.XMin) < tol && Math.Abs(b.X - c.XMin) < tol) return 0;
        if (Math.Abs(a.X - c.XMax) < tol && Math.Abs(b.X - c.XMax) < tol) return 1;
        if (Math.Abs(a.Y - c.YMin) < tol && Math.Abs(b.Y - c.YMin) < tol) return 2;
        if (Math.Abs(a.Y - c.YMax) < tol && Math.Abs(b.Y - c.YMax) < tol) return 3;
        return -1;
    }

    private static void CensusAll()
    {
        Console.WriteLine("| Setup | N | band elements | grid cells with a strip | of them on 2 faces | band elements with a strip | s |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var x in Pcm9.PlanarSetups(Environment.GetEnvironmentVariable("PCM10_ONLY")))
        {
            var sw = Stopwatch.StartNew();
            PlanarMesh mesh;
            try { mesh = Meshed(x.Rel).Mesh; }
            catch (Exception ex) { Console.WriteLine($"| {x.Rel} | {ex.GetType().Name}: {ex.Message[..Math.Min(80, ex.Message.Length)].Replace('|', '/')} |"); continue; }
            if (!PlanarBandMesh.HasBand(mesh)) continue;
            var cls = Classify(mesh);
            Console.WriteLine($"| {x.Rel} | {mesh.Bases.Count:N0} | {mesh.Cells.Count(c => c.Shape is not null):N0} | {cls.Values.Count(c => !c.OnBandElement)} | " +
                              $"{cls.Values.Count(c => !c.OnBandElement && c.Overlap)} | {cls.Values.Count(c => c.OnBandElement)} | {sw.Elapsed.TotalSeconds:F1} |");
        }
    }

    private static void Census()
    {
        var (_, _, mesh, _) = Meshed(Only);
        var cls = Classify(mesh);
        Console.WriteLine($"N {mesh.Bases.Count}, cells {mesh.Cells.Count}, grid cells with a strip {cls.Count}");
        foreach (var s in cls.Values.Where(s => !s.OnBandElement))
        {
            var c = mesh.Cells[s.Cell];
            Console.WriteLine($"  grid cell {s.Cell} [{c.XMin * 1e6:F2}, {c.XMax * 1e6:F2}] × [{c.YMin * 1e6:F2}, {c.YMax * 1e6:F2}] µm: {s}");
            for (int b = 0; b < mesh.Bases.Count; b++)
            {
                var bb = mesh.Bases[b];
                if (!bb.IsEdge || (bb.CellA != s.Cell && bb.CellB != s.Cell)) continue;
                var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, bb);
                var h = ha.CellIndex == s.Cell ? ha : hb;
                int other = ha.CellIndex == s.Cell ? hb.CellIndex : ha.CellIndex;
                Console.WriteLine($"    basis {b}: whole {h.IsWholeCell}, face ({h.Ring[0].X * 1e6:F2},{h.Ring[0].Y * 1e6:F2})–({h.Ring[1].X * 1e6:F2},{h.Ring[1].Y * 1e6:F2}), other side {mesh.Cells[other].Shape?.Kind.ToString() ?? "grid"}");
            }
        }
        foreach (var g in cls.Values.GroupBy(s => (s.OnBandElement, s.Strips, s.Faces, s.GridHalves, s.WholeBandHalves, s.FaceFullyBand))
                             .OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {(g.Key.OnBandElement ? "BAND ELEMENT" : "grid cell")}: strips {g.Key.Strips} on {g.Key.Faces} face(s), grid halves {g.Key.GridHalves}, whole band halves " +
                              $"{g.Key.WholeBandHalves}, a face fully band {g.Key.FaceFullyBand}: {g.Count()} cells; strip area / cell " +
                              $"{g.Min(s => s.StripAreaFraction):F3}–{g.Max(s => s.StripAreaFraction):F3}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // one example, the move restricted to a class of strip cell
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>One example at one frequency, Band, the setup's own mesh refined by each factor in PCM10_SCALE (cells across
    /// and cells per wavelength together); prints S as complex numbers.</summary>
    private static void Ladder()
    {
        var x = Pcm9.PlanarSetups(Only).First();
        double ghz = Freqs("6.25")[0];
        var setup = x.Setup;
        setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(ghz.ToString("R", CultureInfo.InvariantCulture),
            ghz.ToString("R", CultureInfo.InvariantCulture), 1, CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz");
        var drawn = setup.PlanarMesh.Resolved;
        string bc = Environment.GetEnvironmentVariable("PCM10_BC") ?? "Band";
        setup.AcceleratedSolve = Environment.GetEnvironmentVariable("PCM10_AIM") == "1";
        foreach (var k in (Environment.GetEnvironmentVariable("PCM10_SCALE") ?? "1,2").Split(',').Select(int.Parse))
        {
            setup.PlanarMesh = drawn with
            {
                BoundaryCells = Enum.Parse<PlanarBoundaryCells>(bc),
                MinCellsAcrossConductor = drawn.MinCellsAcrossConductor * k, CellsPerWavelength = drawn.CellsPerWavelength * k,
            };
            var sw = Stopwatch.StartNew();
            var r = EmRunService.Run(setup, x.Source, Path.Combine(Path.GetTempPath(), "pcm10"));
            if (r.Data?["S"] is not { } s) { Console.WriteLine($"{x.Rel} {bc} ×{k} protect {PlanarBandMeshPublic()}: {r.Status} {r.Error}"); continue; }
            int n = s.Axes[1].Length;
            Console.WriteLine($"{x.Rel} {bc} ×{k} aim {setup.AcceleratedSolve} N {r.PlanarMesh?.UnknownCount} walls {r.PlanarMesh?.Mesh.Bases.Count(b => b.IsWall)} {sw.Elapsed.TotalSeconds:F0} s @ {ghz} GHz: " +
                string.Join(" ", Enumerable.Range(0, n * n).Select(i => $"{s.ComplexValues[i].Real:R},{s.ComplexValues[i].Imaginary:R}")));
            Console.Out.Flush();
        }
    }

    private static string PlanarBandMeshPublic() => "production";

    private static void Taper()
    {
        var x = Pcm9.PlanarSetups(Only).First();
        var ghz = Freqs("6.25");
        var setup = x.Setup;
        setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(
            ghz[0].ToString("R", CultureInfo.InvariantCulture), ghz[^1].ToString("R", CultureInfo.InvariantCulture), ghz.Length,
            CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz");
        string bc = Environment.GetEnvironmentVariable("PCM10_BC") ?? "Band";
        setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = Enum.Parse<PlanarBoundaryCells>(bc) };
        var sw = Stopwatch.StartNew();
        var r = EmRunService.Run(setup, x.Source, Path.Combine(Path.GetTempPath(), "pcm10"));
        Console.WriteLine($"## {x.Rel} {bc}, protect {PlanarBandMeshPublic()}: {r.Status}, N {r.PlanarMesh?.UnknownCount}, {sw.Elapsed.TotalSeconds:F0} s {r.Error}");
        if (r.Data?["S"] is not { } s) return;
        int n = s.Axes[1].Length;
        for (int fi = 0; fi < s.Axes[0].Length; fi++)
            Console.WriteLine($"{s.Axes[0].Values[fi] / 1e9:F3} GHz " + string.Join("  ", Enumerable.Range(0, n * n).Select(k =>
            {
                var v = s.ComplexValues[fi * n * n + k];
                return $"S{k / n + 1}{k % n + 1} {v.Real:F5}{(v.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(v.Imaginary):F5}";
            })));
    }
}

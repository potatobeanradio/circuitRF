// PCM-6b — the band on the general kernel and in the accelerated solve, measured (brief-pcm-6b-band-on-layered-stacks-and-aim.md).
// Release only; one solve at a time.
//
//   --pcm6b r6         PCM-6's R6 fixture (two levels and a via), Band against Staircase at 10 GHz
//   --pcm6b rotation   gate 3: β and R′ of the 45° line on the band against the 0° line on the grid, on the shipped MMIC
//                      technology's Metal2, at 10 / 20 / 30 GHz
//   --pcm6b mcurve     gate 6: MCurvePCell on the MMIC technology, Band against Staircase at 10 / 20 / 30 GHz
//   --pcm6b examples   gate 7: PCM-6's every-example table for the rows it refused (PCM6_ONLY, PCM6_EXAMPLES as --pcm6)
//   --pcm6b aim        Part B gate 1: accelerated against dense on PCM-6's 45° line and chamfered patch, Band and Staircase
//   --pcm6b board:Band|Staircase   Part B gate 3: one large divider (PCM6_BOARD, a .cem) through EmRunService with the
//                      accelerated solve, one frequency; run once per boundary model so the watchdog's peak is that run's

using System.Diagnostics;
using System.Numerics;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using NumFlat;
using RfCore;

internal static class Pcm6b
{
    public static void Run(string which)
    {
        if (which.Contains("r6")) R6();
        if (which.Contains("rotation")) Rotation();
        if (which.Contains("mcurve")) MCurve();
        if (which.Contains("examples")) Pcm6.Run("examples");
        if (which.Contains("aim")) Aim();
        if (which.StartsWith("board:")) Board(which["board:".Length..]);
    }

    private static EmPoint P(double xUm, double yUm) => new(xUm * 1e-6, yUm * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static void R6()
    {
        var ring = ZLine(72, 45, 500, 720).Select(p => P(p.X, p.Y)).ToList();
        var lower = new PlanarConductorLayer("Metal1", [new PlanarPolygon(ring)], 4.1e7, 3e-6, 100e-6);
        var upper = new PlanarConductorLayer("Metal2", [Rect(0, -36, 300, 36)], 4.1e7, 3e-6, 103e-6);
        var problem = new PlanarProblem([lower, upper], GroundedSlab.GaAsStarter, 10e9,
            Vias: [new PlanarVia(0, 1, [Rect(200, -20, 240, 20)], 4.1e7)]);
        double th = Math.PI / 4;
        PlanarPort[] ports = [new(1, P(0, 0), PlanarPortSide.MinX, 50.0, 1),
                              new(2, P(1000 + 720 * Math.Cos(th), 720 * Math.Sin(th)), PlanarPortSide.MaxX, 50.0, 0)];
        foreach (bool deembed in new[] { false, true })
            foreach (var bc in new[] { PlanarBoundaryCells.Staircase, PlanarBoundaryCells.Band })
            {
                var sw = Stopwatch.StartNew();
                var r = new PlanarKernel().Solve(problem, new PlanarMeshSettings { BoundaryCells = bc, LocalGrid = true }, ports,
                                                 [10e9], new PlanarSolveSettings(Deembed: deembed));
                var s = r.Data["S"].ComplexValues;
                Console.WriteLine($"deembed {deembed} {bc}: N {r.MeshReport.UnknownCount}, {sw.Elapsed.TotalSeconds:F1} s: " +
                                  $"S11 {s[0].Magnitude:F4}∠{s[0].Phase * 180 / Math.PI:F1}° S21 {s[2].Magnitude:F4}∠{s[2].Phase * 180 / Math.PI:F1}° " +
                                  $"S22 {s[3].Magnitude:F4}");
            }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gate 3 — the rotation oracle on the MMIC stack
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Rotation()
    {
        const double W = 72, Feed = 400, L = 2160;
        double[] freqs = [10e9, 20e9, 30e9];
        Console.WriteLine("| θ | mesh | N | β/k₀ @10 | @20 | @30 | fit resid. (worst) | R′ Ω/mm @10 | @20 | @30 | max |Δβ|/β | max |ΔR′|/R′ | s |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        double[]? b0 = null, r0 = null;
        foreach (var (deg, bc) in new[] { (0.0, PlanarBoundaryCells.Staircase), (45.0, PlanarBoundaryCells.Band), (45.0, PlanarBoundaryCells.Staircase) })
        {
            var sw = Stopwatch.StartNew();
            var problem = MmicLine(ZLine(W, deg, Feed, L), 30e9);
            if (Environment.GetEnvironmentVariable("PCM6B_SLAB") is not null)       // the same line on the one-slab path
                problem = new PlanarProblem([problem.Layers[0] with { ZM = double.NaN }], GroundedSlab.GaAsStarter, 30e9);
            var mesh = SurfaceMesher.Mesh(problem, new PlanarMeshSettings { BoundaryCells = bc }, PlanarEdgeReference.LocalConductorWidth).Mesh;
            var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
            var levels = PlanarLevels.From(problem);
            PlanarBandCores? band = PlanarBandMesh.HasBand(mesh) ? PlanarBandFill.BuildCores(mesh, st) : null;
            var grid = band is null ? PlanarFill.BuildCores(mesh, st) : null;
            var beta = new double[freqs.Length]; var rp = new double[freqs.Length]; double worstRes = 0;
            for (int fi = 0; fi < freqs.Length; fi++)
            {
                double w = 2 * Math.PI * freqs[fi];
                var fk = PlanarFrequencyKernel.Fit(problem, freqs[fi]);
                PlanarSystem system;
                if (fk.Set is { } set)
                    system = band is not null
                        ? PlanarSystem.BuildMultiLevel(band, set.For(band.GridCores), levels, w)
                        : PlanarSystem.BuildMultiLevel(grid!, set.For(grid!), levels, w);
                else
                {
                    var k = fk.Pair!.For(band?.GridCores ?? grid!, st.Order);
                    system = band is not null ? PlanarSystem.Build(band, k.VectorPotential, k.Scalar, w)
                                              : PlanarSystem.Build(grid!, k.VectorPotential, k.Scalar, w);
                }
                var (b, r, res) = LineGamma(mesh, system, problem, deg, W, Feed, L, w);
                beta[fi] = b; rp[fi] = r; worstRes = Math.Max(worstRes, res);
            }
            if (deg == 0) { b0 = beta; r0 = rp; }
            double dB = Enumerable.Range(0, 3).Max(i => Math.Abs(beta[i] - b0![i]) / b0[i]);
            double dR = Enumerable.Range(0, 3).Max(i => Math.Abs(rp[i] - r0![i]) / r0[i]);
            Console.WriteLine($"| {deg:F0}° | {bc} | {mesh.Bases.Count:N0} | {beta[0]:F4} | {beta[1]:F4} | {beta[2]:F4} | {worstRes:E1} | " +
                              $"{rp[0]:F4} | {rp[1]:F4} | {rp[2]:F4} | {dB:P3} | {dR:P2} | {sw.Elapsed.TotalSeconds:F0} |");
        }
    }

    /// <summary>A line drawn on the shipped MMIC technology's Metal2, extracted as Simulate extracts it.</summary>
    private static PlanarProblem MmicLine(Pt[] ringUm, double fMax)
    {
        var tech = ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        int u = LayoutUnits.DefaultDbuPerMicron;
        var shape = new PolygonShape
        {
            Layer = tech.Layers.First(l => l.Name == "Metal2").Key,
            Xy = ringUm.SelectMany(p => new[] { (long)Math.Round(p.X * u), (long)Math.Round(p.Y * u) }).ToArray(),
        };
        var res = PlanarExtractor.Extract([shape], tech, u, fMax);
        return res.Problem ?? throw new InvalidOperationException("extraction refused");
    }

    /// <summary>A delta gap 200 µm into the left feed; β by a standing-wave fit of the cut currents along the oblique section;
    /// R′ = Re Z_s·∫|J|²dA / ∫|I|²ds between the first and last cut.</summary>
    private static (double BetaOverK0, double RPrime, double Resid) LineGamma(PlanarMesh mesh, PlanarSystem system, PlanarProblem problem,
                                                                              double deg, double w, double feed, double len, double omega)
    {
        double half = 0.5 * w * 1e-6;
        var xs = new List<(int B, double X)>();
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bb = mesh.Bases[b];
            if (bb.Direction != PlanarBasisDirection.X) continue;
            var c = mesh.Cells[bb.CellA];
            if (c.YMin >= -half - 1e-12 && c.YMax <= half + 1e-12 && c.XMax < feed * 1e-6) xs.Add((b, c.XMax));
        }
        double gapX = xs.Select(t => t.X).OrderBy(x => Math.Abs(x - 200e-6)).First();
        var rhs = new Vec<Complex>(mesh.Bases.Count);
        foreach (var (b, x) in xs) if (x == gapX) rhs[b] = 1.0;
        system.Factor();
        var I = system.Solve(rhs);

        // straight cuts across the oblique section every 0.2 W, more than 2W from either bend, integrated exactly
        // (PlanarCurrentDensity.CutCurrent); R′ = Re Z_s·∫|J|²dA / ∫|I|²ds with every cell CLIPPED to the section the cuts
        // span. PCM-5b G6's stack-aligned cuts need a stack that spans the line wall to wall, which this mesh's does not.
        double th = deg * Math.PI / 180;
        var start = new EmPoint(feed * 1e-6, 0);
        var dir = new EmPoint(Math.Cos(th), Math.Sin(th));
        var nrm = new EmPoint(-dir.Y, dir.X);
        double margin = 2 * w * 1e-6, sectionLen = len * 1e-6, W = w * 1e-6;
        var ss = new List<double>(); var ii = new List<Complex>();
        for (double s = margin; s <= sectionLen - margin; s += 0.2 * W)
        {
            var mid = new EmPoint(start.X + s * dir.X, start.Y + s * dir.Y);
            ss.Add(s);
            ii.Add(PlanarCurrentDensity.CutCurrent(mesh, I, new(mid.X - W * nrm.X, mid.Y - W * nrm.Y),
                                                            new(mid.X + W * nrm.X, mid.Y + W * nrm.Y)));
        }
        double[] sArr = [.. ss]; Complex[] iArr = [.. ii];
        double k0 = omega / 299792458.0;
        var (gamma, resid) = Proto.FitStanding(sArr, iArr, 2.6 * k0);

        double s0 = sArr[0], s1 = sArr[^1];
        var onCell = new Dictionary<int, List<(PlanarBasisHalf H, Complex C)>>();
        for (int bi = 0; bi < mesh.Bases.Count; bi++)
        {
            var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, mesh.Bases[bi]);
            foreach (var h in new[] { ha, hb })
                (onCell.TryGetValue(h.CellIndex, out var l) ? l : onCell[h.CellIndex] = []).Add((h, I[bi]));
        }
        double j2 = 0;
        foreach (var (cell, l) in onCell)
        {
            var c = mesh.Cells[cell];
            IReadOnlyList<EmPoint> ring = c.Shape?.Ring ?? [new(c.XMin, c.YMin), new(c.XMax, c.YMin), new(c.XMax, c.YMax), new(c.XMin, c.YMax)];
            var r = ClipHalf(ClipHalf(ring.ToList(), start, dir, s0, keepAbove: true), start, dir, s1, keepAbove: false);
            r = ClipHalf(ClipHalf(r, start, nrm, -W, keepAbove: true), start, nrm, W, keepAbove: false);
            for (int t = 1; t + 1 < r.Count; t++)
            {
                var p0 = r[0]; var p1 = r[t]; var p2 = r[t + 1];
                double area = Math.Abs(0.5 * ((p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y)));
                // PCM10_INTERIOR (R-pcm10-6 item 4): the same degree-2-exact integral from points strictly INSIDE each of the
                // triangle's four sub-triangles, (2/3, 1/6, 1/6) barycentric, so no point lies on a half's edge
                var pts = Environment.GetEnvironmentVariable("PCM10_INTERIOR") is null
                    ? new[] { (0.5 * (p0.X + p1.X), 0.5 * (p0.Y + p1.Y)), (0.5 * (p1.X + p2.X), 0.5 * (p1.Y + p2.Y)), (0.5 * (p2.X + p0.X), 0.5 * (p2.Y + p0.Y)) }
                    : Interior(p0, p1, p2);
                double wPt = area / pts.Length;
                foreach (var (x, y) in pts)
                {
                    Complex jx = 0, jy = 0;
                    foreach (var (h, cI) in l)
                    {
                        if (!InRing(h.Ring, x, y)) continue;
                        var (fx, fy) = h.Current.At(x, y); jx += cI * fx; jy += cI * fy;
                    }
                    j2 += wPt * (jx.Magnitude * jx.Magnitude + jy.Magnitude * jy.Magnitude);
                }
            }
        }
        double i2 = 0;
        for (int k = 0; k + 1 < sArr.Length; k++)
            i2 += 0.5 * (iArr[k].Magnitude * iArr[k].Magnitude + iArr[k + 1].Magnitude * iArr[k + 1].Magnitude) * (sArr[k + 1] - sArr[k]);
        var layer = problem.Layers[0];
        double rPrime = PlanarSurfaceImpedance.Sheet(layer.SigmaSm, layer.ThicknessM, omega).Real * j2 / i2 / 1000;
        return (gamma.Imaginary / k0, rPrime, resid);
    }

    /// <summary>Twelve points, three strictly inside each of the triangle's four midpoint sub-triangles, (2/3, 1/6, 1/6)
    /// barycentric: equal weights, exact for a quadratic, and never on an edge of the triangle or of a sub-triangle.</summary>
    private static (double, double)[] Interior(EmPoint a, EmPoint b, EmPoint c)
    {
        EmPoint Mid(EmPoint u, EmPoint v) => new(0.5 * (u.X + v.X), 0.5 * (u.Y + v.Y));
        var (ab, bc, ca) = (Mid(a, b), Mid(b, c), Mid(c, a));
        var res = new List<(double, double)>();
        foreach (var (u, v, w) in new[] { (a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca) })
            foreach (var (l0, l1, l2) in new[] { (2.0 / 3, 1.0 / 6, 1.0 / 6), (1.0 / 6, 2.0 / 3, 1.0 / 6), (1.0 / 6, 1.0 / 6, 2.0 / 3) })
                res.Add((l0 * u.X + l1 * v.X + l2 * w.X, l0 * u.Y + l1 * v.Y + l2 * w.Y));
        return [.. res];
    }

    /// <summary>Sutherland–Hodgman against the line (p − o)·d = v, keeping the side above or below.</summary>
    private static List<EmPoint> ClipHalf(List<EmPoint> poly, EmPoint o, EmPoint d, double v, bool keepAbove)
    {
        var res = new List<EmPoint>();
        double F(EmPoint p) => ((p.X - o.X) * d.X + (p.Y - o.Y) * d.Y - v) * (keepAbove ? 1 : -1);
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            double fa = F(a), fb = F(b);
            if (fa >= 0) res.Add(a);
            if ((fa >= 0) != (fb >= 0))
            {
                double t = fa / (fa - fb);
                res.Add(new EmPoint(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y)));
            }
        }
        return res;
    }

    private static bool InRing(IReadOnlyList<EmPoint> ring, double x, double y)
    {
        double eps = 1e-12;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            double cross = (ring[i].X - ring[j].X) * (y - ring[j].Y) - (ring[i].Y - ring[j].Y) * (x - ring[j].X);
            if (cross < -eps) return false;
        }
        return true;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Gate 6 — MCurve on the MMIC technology
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void MCurve()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pcm6b-mcurve");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Pcm6.SnapInputs(dir);   // writes mcurve.clay and its .cem pair
        var tech = ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        var clay = Path.Combine(dir, "mcurve.clay");
        var source = new EmLayoutSource(clay, LayoutPersistence.LoadFromFile(clay), tech, LayoutUnits.DefaultDbuPerMicron);
        var res = new Dictionary<PlanarBoundaryCells, EmRunResult>();
        foreach (var bc in new[] { PlanarBoundaryCells.Staircase, PlanarBoundaryCells.Band })
        {
            var setup = new EmSetup
            {
                Name = "mcurve", LayoutRef = "mcurve.clay", AnalysisKind = EmAnalysisKind.Planar,
                Frequency = new CircuitRF.Core.Design.FrequencySpec("10", "30", 3, CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz"),
                PlanarMesh = EmSetup.DefaultPlanarMesh with { BoundaryCells = bc },
            };
            var sw = Stopwatch.StartNew();
            var r = EmRunService.Run(setup, source, Path.Combine(dir, "results-" + bc), memoryCeilingBytes: 16_000_000_000L);
            Console.WriteLine($"{bc}: {r.Status} {r.Error} N {r.PlanarMesh?.UnknownCount} band elements " +
                              $"{r.PlanarMesh?.Mesh.Cells.Count(c => c.IsBand)} in {sw.Elapsed.TotalSeconds:F0} s");
            foreach (var n in (r.Notes ?? []).Concat(r.Warnings).Where(t => t.Contains("passiv", StringComparison.OrdinalIgnoreCase) || t.Contains("band", StringComparison.OrdinalIgnoreCase)))
                Console.WriteLine("   " + (n.Length > 240 ? n[..240] : n));
            res[bc] = r;
        }
        if (res[PlanarBoundaryCells.Staircase].Data?["S"] is not { } a || res[PlanarBoundaryCells.Band].Data?["S"] is not { } b) return;
        int n2 = a.Axes[1].Length;
        Console.WriteLine("| f | S11 staircase | S11 band | S21 staircase | S21 band | VSWR S11 | VSWR S22 | max |ΔS| | σmax staircase | σmax band |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
        for (int fi = 0; fi < a.Axes[0].Length; fi++)
        {
            Complex A(int i, int j) => a.ComplexValues[(fi * n2 + i) * n2 + j];
            Complex B(int i, int j) => b.ComplexValues[(fi * n2 + i) * n2 + j];
            double dS = 0;
            for (int i = 0; i < n2; i++) for (int j = 0; j < n2; j++) dS = Math.Max(dS, (A(i, j) - B(i, j)).Magnitude);
            double Smax(Func<int, int, Complex> e)
            {
                var m = new Mat<Complex>(n2, n2);
                for (int i = 0; i < n2; i++) for (int j = 0; j < n2; j++) m[i, j] = e(i, j);
                return m.Svd().S.Max();
            }
            Console.WriteLine($"| {a.Axes[0].Values[fi] / 1e9:G3} GHz | {Fmt(A(0, 0))} | {Fmt(B(0, 0))} | {Fmt(A(1, 0))} | {Fmt(B(1, 0))} | " +
                              $"{RfHelpers.VswrFromGamma(A(0, 0), B(0, 0)):F4} | {RfHelpers.VswrFromGamma(A(1, 1), B(1, 1)):F4} | {dS:F4} | {Smax(A):F4} | {Smax(B):F4} |");
        }
        static string Fmt(Complex c) => $"{c.Magnitude:F4}∠{c.Phase * 180 / Math.PI:F1}°";
    }


    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Part B gate 1 — accelerated against dense
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static PlanarAimSettings AimSt() => Environment.GetEnvironmentVariable("PCM6B_TOL") is { } t
        ? new PlanarAimSettings { Tolerance = double.Parse(t), MaxIterations = 2000, KeepNearExact = true }
        : new PlanarAimSettings { KeepNearExact = true };

    private static void Aim()
    {
        Console.WriteLine("| structure | mesh | N | band elements | pitch µm | near radius µm | near entries / row | |ΔI|/max|I| | GMRES iterations | dense s | accelerated s |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|");
        // PCM-6's 45° line: 72 µm GaAs, 500 µm feeds, 720 µm at 45°, 10 GHz, product mesh; the gap 200 µm into the left feed
        var line = new PlanarProblem([new PlanarConductorLayer("Metal",
            [new PlanarPolygon(ZLine(72, 45, 500, 720).Select(q => P(q.X, q.Y)).ToList())], 5.8e7, 4e-6)], GroundedSlab.GaAsStarter, 10e9);
        // PCM-6's corner-chamfered patch: 28.6 mm, corners cut by 4 mm, a 3 × 18 mm feed, FR-4 starter, 2.45 GHz, Sheet, 20 cells/λ
        const double a = 28.6, c = 4.0, w = 3.0, feed = 18.0;
        EmPoint M(double x, double y) => new(x * 1e-3, y * 1e-3);
        var patch = new PlanarProblem([new PlanarConductorLayer("Top", [new PlanarPolygon([M(c, 0), M(a / 2 - w / 2, 0), M(a / 2 - w / 2, -feed),
            M(a / 2 + w / 2, -feed), M(a / 2 + w / 2, 0), M(a, 0), M(a, a - c), M(a - c, a), M(0, a), M(0, c)])], 5.8e7, 35e-6)],
            GroundedSlab.Fr4Starter, 2.45e9);
        foreach (var (name, problem, f, ms, gapAt, alongX) in new (string, PlanarProblem, double, PlanarMeshSettings, double, bool)[]
                 {
                     ("45° line", line, 10e9, new PlanarMeshSettings(), 200e-6, true),
                     ("chamfered patch", patch, 2.45e9, new PlanarMeshSettings { CurrentModel = PlanarCurrentModel.Sheet, Auto = false }, -10e-3, false),
                 })
            foreach (var bc in new[] { PlanarBoundaryCells.Band, PlanarBoundaryCells.Staircase })
            {
                var mesh = SurfaceMesher.Mesh(problem, ms with { BoundaryCells = bc }, PlanarEdgeReference.LocalConductorWidth).Mesh;
                var st = Environment.GetEnvironmentVariable("PCM6B_PEC") is not null
                    ? PlanarFillSettings.Default
                    : PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
                var pair = PlanarKernelPair.Fit(problem.Slab, f);
                double omega = 2 * Math.PI * f;
                // the gap: every rooftop of the gap's direction on the gridline nearest gapAt, within the feed
                var dir = alongX ? PlanarBasisDirection.X : PlanarBasisDirection.Y;
                var cand = new List<(int B, double C)>();
                for (int b = 0; b < mesh.Bases.Count; b++)
                {
                    if (mesh.Bases[b].Direction != dir) continue;
                    var cell = mesh.Cells[mesh.Bases[b].CellA];
                    double coord = alongX ? cell.XMax : cell.YMax;
                    bool inFeed = alongX ? Math.Abs(cell.CentroidY) < 36e-6 : Math.Abs(cell.CentroidX - a / 2 * 1e-3) < w / 2 * 1e-3;
                    if (inFeed) cand.Add((b, coord));
                }
                double g0 = cand.Select(t => t.C).OrderBy(v => Math.Abs(v - gapAt)).First();
                var rhs = new Vec<Complex>(mesh.Bases.Count);
                foreach (var (b, v) in cand) if (v == g0) rhs[b] = 1.0;

                bool band = PlanarBandMesh.HasBand(mesh);
                var sw = Stopwatch.StartNew();
                Vec<Complex> iDense;
                BlockLowerMatrix zDense;
                if (band)
                {
                    var bcd = PlanarBandFill.BuildCores(mesh, st);
                    var k = pair.For(bcd.GridCores, st.Order);
                    zDense = PlanarBandFill.FillLower(bcd, k.VectorPotential, k.Scalar, omega).Copy();
                    var sys = PlanarSystem.Build(bcd, k.VectorPotential, k.Scalar, omega);
                    sys.Factor(); iDense = sys.Solve(rhs);
                }
                else
                {
                    var cores = PlanarFill.BuildCores(mesh, st); var k = pair.For(cores, st.Order);
                    zDense = PlanarFill.FillLower(cores, k.VectorPotential, k.Scalar, omega);
                    var sys = PlanarSystem.Build(cores, k.VectorPotential, k.Scalar, omega); sys.Factor(); iDense = sys.Solve(rhs);
                }
                double tDense = sw.Elapsed.TotalSeconds;
                sw.Restart();
                PlanarAimOperator op;
                if (band)
                {
                    var bcores = PlanarBandFill.BuildCores(mesh, st, geometryOnlyGrid: true);
                    var k = pair.For(bcores.GridCores, st.Order);
                    op = PlanarAimOperator.Build(PlanarAimGeometry.Build(bcores, problem.Slab.HeightM, AimSt()), k.VectorPotential, k.Scalar, omega);
                }
                else
                {
                    var g = PlanarFill.BuildGeometryOnlyCores(mesh, st);
                    var k = pair.For(g, st.Order);
                    op = PlanarAimOperator.Build(g, k.VectorPotential, k.Scalar, omega, problem.Slab.HeightM, AimSt());
                }
                var iAim = op.Solve(rhs);
                if (Environment.GetEnvironmentVariable("PCM6B_ENTRIES") is not null)
                {
                    double gg = 0, gb = 0, scale = 0;
                    for (int i = 0; i < mesh.Bases.Count; i++) scale = Math.Max(scale, zDense.Lower(i, i).Magnitude);
                    for (int i = 0; i < mesh.Bases.Count; i++)
                        for (int j = 0; j < i + 1; j++)
                        {
                            if (!op.IsNear(i, j)) continue;
                            double e = (op.NearExactAt(i, j) - zDense.Lower(i, j)).Magnitude / scale;
                            if (mesh.Bases[i].IsEdge || mesh.Bases[j].IsEdge) gb = Math.Max(gb, e); else gg = Math.Max(gg, e);
                        }
                    Console.Error.WriteLine($"  {name} {bc}: near entries against dense Z, of max|Z_ii|: grid–grid {gg:E2}, with a band half {gb:E2}");
                }
                double tAim = sw.Elapsed.TotalSeconds;
                double d = 0, mx = 0;
                for (int i = 0; i < iDense.Count; i++) { d = Math.Max(d, (iDense[i] - iAim[i]).Magnitude); mx = Math.Max(mx, iDense[i].Magnitude); }
                Console.WriteLine($"| {name} | {bc} | {mesh.Bases.Count:N0} | {mesh.Cells.Count(cl => cl.IsBand):N0} | " +
                                  $"{op.Report.GridPitchM * 1e6:F0} | {op.Report.NearRadiusM * 1e6:F0} | {(double)op.Report.NearEntries / mesh.Bases.Count:F0} | {d / mx:E2} | {op.LastIterations} | {tDense:F1} | {tAim:F1} |");
            }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Part B gate 3 — one large board, accelerated, through EmRunService
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Board(string which)
    {
        var bc = Enum.Parse<PlanarBoundaryCells>(which);
        string cem = Environment.GetEnvironmentVariable("PCM6_BOARD") ?? throw new InvalidOperationException("set PCM6_BOARD to a .cem");
        var setup = EmSetupPersistence.LoadFromFile(cem);
        string? cws = null;
        for (var d = Path.GetDirectoryName(cem); d is not null && cws is null; d = Path.GetDirectoryName(d))
            cws = Directory.EnumerateFiles(d, "*.cws").FirstOrDefault();
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, new TechnologyCache()).Source!;
        var f = setup.Frequency;
        // one frequency: the sweep's centre
        double lo = CircuitRF.Core.Expressions.FreqUnit.ResolveHz(f.StartExpr, f.StartUnit, new Dictionary<string, CircuitRF.Core.Expressions.Value>(), null), hi = CircuitRF.Core.Expressions.FreqUnit.ResolveHz(f.StopExpr, f.StopUnit, new Dictionary<string, CircuitRF.Core.Expressions.Value>(), null);
        double fc = 0.5 * (lo + hi) / 1e9;
        setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(fc.ToString("R"), fc.ToString("R"), 1, CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz");
        setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = bc };
        setup.AcceleratedSolve = true;
        var pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
        var est = pre.NearField;
        var sw = Stopwatch.StartNew();
        var r = EmRunService.Run(setup, source, Path.Combine(Path.GetTempPath(), "pcm6b-board-" + bc), memoryCeilingBytes: 16_000_000_000L);
        double s = sw.Elapsed.TotalSeconds;
        var mesh = r.PlanarMesh?.Mesh;
        Console.WriteLine($"{Path.GetFileName(cem)} {bc} @ {fc:G4} GHz: {r.Status} {r.Error} N {r.PlanarMesh?.UnknownCount:N0}, " +
                          $"band elements {mesh?.Cells.Count(c => c.IsBand):N0}, near entries/row " +
                          $"{(est is null ? "—" : ((double)est.NearEntries / est.HorizontalUnknowns).ToString("F0"))}, {s:F0} s");
        if (r.Data?["S"] is { } sc)
        {
            int n = sc.Axes[1].Length;
            Console.WriteLine("  S = " + string.Join(" ", Enumerable.Range(0, n * n).Select(k => $"{sc.ComplexValues[k].Real:R},{sc.ComplexValues[k].Imaginary:R}")));
        }
        foreach (var t in (r.Notes ?? []).Concat(r.Warnings).Where(t => t.Contains("ccelerat") || t.Contains("GMRES") || t.Contains("near")))
            Console.WriteLine("   " + (t.Length > 260 ? t[..260] : t));
    }

    // PCM-2's mitred Z line, µm
    internal static Pt[] ZLine(double w, double deg, double feed, double len)
    {
        double th = deg * Math.PI / 180;
        Pt c0 = new(0, 0), c1 = new(feed, 0), c2 = c1 + len * new Pt(Math.Cos(th), Math.Sin(th)), c3 = c2 + new Pt(feed, 0);
        var cs = new[] { c0, c1, c2, c3 };
        var left = new List<Pt>(); var right = new List<Pt>();
        for (int i = 0; i < cs.Length; i++)
        {
            Pt dIn = i > 0 ? (cs[i] - cs[i - 1]).Unit : (cs[1] - cs[0]).Unit;
            Pt dOut = i < cs.Length - 1 ? (cs[i + 1] - cs[i]).Unit : dIn;
            Pt bis = (dIn.Left + dOut.Left).Unit;
            double k = 0.5 * w / bis.Dot(dIn.Left);
            left.Add(cs[i] + k * bis); right.Add(cs[i] - k * bis);
        }
        right.Reverse();
        var r = right.Concat(left).ToArray();
        double s = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) s += r[j].Cross(r[i]);
        if (s < 0) Array.Reverse(r);
        return r;
    }
}

// PCM-6 — the band's consumers, measured on solved cases (brief-pcm-6-consumers.md). Release only; one solve at a time.
//
//   --pcm6 farfield   R-pcm6-3 (b): a corner-chamfered (circularly polarised) patch with a Manhattan edge feed, on the PCB
//                     starter, solved on Band (and Staircase) at 10 / 20 / 40 cells/λ under the Sheet current model; peak
//                     directivity, broadside axial ratio and the pattern's change between rungs
//   --pcm6 local      R-pcm6-6's local-grid half: the 45° line through the band fill on the local grid against the tensor grid

using System.Diagnostics;
using System.Numerics;
using CircuitRF.Engine.Mom;
using RfCore;
using RfCore.Data;

internal static class Pcm6
{
    public static void Run(string which)
    {
        if (which.Contains("farfield")) FarField();
        if (which.Contains("local")) LocalGrid();
        if (which.Contains("examples")) Examples(Environment.GetEnvironmentVariable("PCM6_ONLY"));
        if (which.Contains("snapinputs")) SnapInputs(Environment.GetEnvironmentVariable("PCM6_SNAP") ?? ".");
        if (which.Contains("sever")) Sever(Environment.GetEnvironmentVariable("PCM6_EXAMPLES")!, Environment.GetEnvironmentVariable("PCM6_ONLY")!);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm6-2's inputs for tools/UiSnapshot: an MCurve PCell on the shipped MMIC technology and a chamfered pad with a
    // feed on a PCB technology, each a .clay beside a Band .cem (and a Staircase one)
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal static void SnapInputs(string dir)
    {
        Directory.CreateDirectory(dir);
        const int U = CircuitRF.Design.Layout.LayoutUnits.DefaultDbuPerMicron;

        // MCurve, as Pcm5BandPreflightTests.G5 builds it
        var mmic = CircuitRF.Design.Layout.ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        var p = CircuitRF.Design.Layout.SchematicSync.SchematicLayoutPlanner.ResolveDefaultParameters(
            CircuitRF.Design.Schematic.SymbolKind.MCurve, 2, mmic);
        CircuitRF.Design.Layout.PCells.PCellRegistry.TryGet(CircuitRF.Design.Layout.PCells.MCurvePCell.GeneratorId, out var gen);
        var res = gen!(new Dictionary<string, CircuitRF.Design.Layout.PCells.PCellValue>(p), mmic,
                       CircuitRF.Design.Layout.PCells.PCellLayerSelection.Default);
        var curve = new CircuitRF.Design.Layout.LayoutView { DbuPerMicron = U };
        foreach (var sh in res.Shapes) curve.Shapes.Add(sh);
        int n = 0;
        foreach (var pin in res.Pins)
            curve.Shapes.Add(new CircuitRF.Design.Layout.LabelShape
                { Layer = pin.Layer, X = pin.X, Y = pin.Y, Text = $"P{++n}", Height = 4 * U, IsPort = true });
        CircuitRF.Design.Layout.LayoutPersistence.SaveToFile(Path.Combine(dir, "mcurve.clay"), curve);
        Cem(dir, "mcurve", "10", "20");

        // a 2 × 2 mm pad, one corner chamfered by 0.8 mm, fed by a 1.1 mm line 3 mm long, on 20 mil RO4350B
        var pad = new CircuitRF.Design.Layout.LayoutView { DbuPerMicron = U };
        var top = new CircuitRF.Design.Layout.LayerKey(1, 0);
        long M(double mm) => (long)Math.Round(mm * 1000 * U);
        pad.Shapes.Add(new CircuitRF.Design.Layout.PolygonShape
        {
            Layer = top,
            Xy = [M(0), M(0), M(2), M(0), M(2), M(1.2), M(1.2), M(2), M(0), M(2)],
        });
        pad.Shapes.Add(new CircuitRF.Design.Layout.RectShape { Layer = top, X1 = M(-3), Y1 = M(0.45), X2 = M(0), Y2 = M(1.55) });
        pad.Shapes.Add(new CircuitRF.Design.Layout.LabelShape { Layer = top, X = M(-3), Y = M(1.0), Text = "P1", Height = 50 * U, IsPort = true });
        CircuitRF.Design.Layout.LayoutPersistence.SaveToFile(Path.Combine(dir, "pad.clay"), pad);
        Cem(dir, "pad", "5", "5");
        File.WriteAllText(Path.Combine(dir, "README.txt"), "pad.clay uses pcb-2layer_RO4350B_20mil_1oz; mcurve.clay uses mmic-GaAs_2LM_100um\n");
    }

    private static void Cem(string dir, string name, string start, string stop)
    {
        foreach (var bc in new[] { PlanarBoundaryCells.Band, PlanarBoundaryCells.Staircase })
        {
            var setup = new CircuitRF.Design.Layout.Em.EmSetup
            {
                Name = name, LayoutRef = name + ".clay", AnalysisKind = EmAnalysisKind.Planar,
                Frequency = new CircuitRF.Core.Design.FrequencySpec(start, stop, start == stop ? 1 : 2,
                                                                    CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz"),
                PlanarMesh = CircuitRF.Design.Layout.Em.EmSetup.DefaultPlanarMesh with { BoundaryCells = bc },
            };
            CircuitRF.Design.Layout.Em.EmSetupPersistence.SaveToFile(Path.Combine(dir, $"{name}-{bc}.cem"), setup);
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The every-example run: Staircase against Band through EmRunService.Run (what `circuitrf em` calls), one solve at
    // a time, on a COPY of the examples (a run writes its results and may write a schematic cell beside the layout).
    // The sweep is cut to three points — start, centre, stop — so no example runs long (the setting traded away).
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Examples(string? only)
    {
        string root = Environment.GetEnvironmentVariable("PCM6_EXAMPLES") ?? throw new InvalidOperationException("set PCM6_EXAMPLES to a copy of examples/");
        string results = Path.Combine(Path.GetTempPath(), "pcm6-results");
        var cache = new CircuitRF.Design.Layout.TechnologyCache();
        Console.WriteLine("| Example | N staircase | s staircase | N band | s band | band elements | worst VSWR (reflection) | at | worst ΔS | at |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var cem in Directory.EnumerateFiles(root, "*.cem", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (only is not null && !only.Split(',').Any(o => cem.Contains(o, StringComparison.OrdinalIgnoreCase))) continue;
            string ex = Path.GetRelativePath(root, cem);
            CircuitRF.Design.Layout.Em.EmSetup setup;
            try { setup = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(cem); } catch { continue; }
            if (setup.Is3D || setup.IsThermal) continue;
            string? cws = null;
            for (var d = Path.GetDirectoryName(cem); d is not null && cws is null; d = Path.GetDirectoryName(d))
                cws = Directory.EnumerateFiles(d, "*.cws").FirstOrDefault();
            var res = CircuitRF.Design.Layout.Em.EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, cache);
            if (res.Source is not { } source) continue;
            var drawn = setup.PlanarMesh;
            setup.PlanarMesh = drawn with { BoundaryCells = PlanarBoundaryCells.Band };
            var pre = CircuitRF.Design.Layout.Em.EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            if (pre.PlanarMesh is not { BandLevels.Count: > 0 })
            {
                if (Environment.GetEnvironmentVariable("PCM6_PRINTS") is not null)
                    Console.Error.WriteLine($"{ex}: no band on the preflight mesh ({pre.Refusal ?? "not refused"}; " +
                                            $"N {pre.PlanarMesh?.UnknownCount})");
                setup.PlanarMesh = drawn; continue;
            }

            var f = setup.Frequency;
            setup.Frequency = Environment.GetEnvironmentVariable("PCM6_FIRST") is not null
                ? new CircuitRF.Core.Design.FrequencySpec(f.StartExpr, f.StartExpr, 1, f.Kind, f.StartUnit, f.StartUnit)   // the lowest swept point alone
                : new CircuitRF.Core.Design.FrequencySpec(f.StartExpr, f.StopExpr, 3, f.Kind, f.StartUnit, f.StopUnit);
            (CircuitRF.Design.Layout.Em.EmRunResult R, double S) Solve(PlanarBoundaryCells bc)
            {
                setup.PlanarMesh = drawn with { BoundaryCells = bc };
                var sw = Stopwatch.StartNew();
                var r = CircuitRF.Design.Layout.Em.EmRunService.Run(setup, source, results);
                if (Environment.GetEnvironmentVariable("PCM6_ALLNOTES") is not null)
                    foreach (var t in (r.Notes ?? []).Concat(r.Warnings))
                        if (t.Contains("band", StringComparison.OrdinalIgnoreCase) || t.Contains("staircase", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("local grid", StringComparison.OrdinalIgnoreCase) || t.Contains("Mesh budget"))
                            Console.Error.WriteLine("    " + (t.Length > 300 ? t[..300] : t));
                Console.Error.WriteLine($"{ex} {bc}: {r.Status} in {sw.Elapsed.TotalSeconds:F0} s{(r.Error is { } e ? ": " + e : "")}" +
                    ((r.Notes ?? []).Concat(r.Warnings).FirstOrDefault(t => t.Contains("rather than the conforming band") || t.Contains("was not widened")) is { } step
                        ? " — " + step : ""));
                return (r, sw.Elapsed.TotalSeconds);
            }
            var (st, ts) = Solve(PlanarBoundaryCells.Staircase);
            var (bd, tb) = Solve(PlanarBoundaryCells.Band);
            if (Environment.GetEnvironmentVariable("PCM6_REF") is { } refAcross)
            {
                // a finer staircase as a reference: N cells across, the edge mesh on, Auto off
                setup.PlanarMesh = drawn with { BoundaryCells = PlanarBoundaryCells.Staircase, Auto = false, EdgeMesh = true,
                                                MinCellsAcrossConductor = int.Parse(refAcross) };
                var rr = CircuitRF.Design.Layout.Em.EmRunService.Run(setup, source, results);
                setup.PlanarMesh = drawn with { BoundaryCells = PlanarBoundaryCells.Band, Auto = false, EdgeMesh = true,
                                                MinCellsAcrossConductor = int.Parse(refAcross) };
                var rb = CircuitRF.Design.Layout.Em.EmRunService.Run(setup, source, results);
                foreach (var (name, r) in new[] { ("staircase", st), ("band", bd), ($"staircase ref {refAcross} across", rr), ($"band {refAcross} across", rb) })
                {
                    if (r.Data?["S"] is not { } c) { Console.Error.WriteLine($"{name}: {r.Status} {r.Error}"); continue; }
                    int m = c.Axes[1].Length;
                    Console.Error.WriteLine($"{name} N {r.PlanarMesh?.UnknownCount}: " + string.Join("; ", Enumerable.Range(0, c.Axes[0].Length).Select(fi =>
                        $"{c.Axes[0].Values[fi] / 1e9:G4} GHz " + string.Join(" ", Enumerable.Range(0, m * m).Select(k =>
                            $"S{k / m + 1}{k % m + 1} {c.ComplexValues[fi * m * m + k].Real:F4}{(c.ComplexValues[fi * m * m + k].Imaginary >= 0 ? "+" : "-")}j{Math.Abs(c.ComplexValues[fi * m * m + k].Imaginary):F4}")))));
                }
            }
            setup.PlanarMesh = drawn;
            string Cell(CircuitRF.Design.Layout.Em.EmRunResult r) => r.Status == CircuitRF.Design.Layout.Em.EmRunStatus.Ok
                ? $"{r.PlanarMesh?.UnknownCount:N0}" : $"{r.Status}: {Trim(r.Error)}";
            string bandEls = bd.PlanarMesh is { } bm ? $"{bm.Mesh.Cells.Count(c => c.IsBand):N0}" : "—";
            if (st.Data?["S"] is not { } ss || bd.Data?["S"] is not { } sb)
            {
                Console.WriteLine($"| {ex} | {Cell(st)} | {ts:F0} | {Cell(bd)} | {tb:F0} | {bandEls} | — | | — | |");
                continue;
            }
            int n = ss.Axes[1].Length, nf = ss.Axes[0].Length;
            if (Environment.GetEnvironmentVariable("PCM6_PRINTS") is not null)
                for (int fi = 0; fi < nf; fi++)
                    for (int i = 0; i < n; i++)
                        Console.Error.WriteLine($"  {ss.Axes[0].Values[fi] / 1e9:G4} GHz S{i + 1}1 staircase {ss.ComplexValues[(fi * n + i) * n]:F4} band {sb.ComplexValues[(fi * n + i) * n]:F4}");
            if (Environment.GetEnvironmentVariable("PCM6_PRINTS") is not null)
            {
                var bandMesh = bd.PlanarMesh!.Mesh;
                Console.Error.WriteLine($"  band mesh: {bandMesh.Bases.Count(b => b.Direction == PlanarBasisDirection.Z)} vias " +
                    $"({bandMesh.Bases.Count(b => b.AttachesToGround)} ground attachments), levels {string.Join(",", bandMesh.Cells.Select(c => c.LayerIndex).Distinct())}, " +
                    $"band levels {string.Join(",", bandMesh.Cells.Where(c => c.IsBand).Select(c => c.LayerIndex).Distinct())}");
            }
            double vswr = 1, dS = 0; string vAt = "", dAt = "";
            for (int fi = 0; fi < nf; fi++)
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        var a = ss.ComplexValues[(fi * n + i) * n + j]; var b = sb.ComplexValues[(fi * n + i) * n + j];
                        string where = $"S{i + 1}{j + 1} @ {ss.Axes[0].Values[fi] / 1e9:G4} GHz";
                        if (i == j) { double v = RfHelpers.VswrFromGamma(a, b); if (v > vswr) { vswr = v; vAt = where; } }
                        double d = (a - b).Magnitude; if (d > dS) { dS = d; dAt = where; }
                    }
            Console.WriteLine($"| {ex} | {Cell(st)} | {ts:F0} | {Cell(bd)} | {tb:F0} | {bandEls} | {vswr:F4} | {vAt} | {dS:F4} | {dAt} |");
        }
    }

    private static void Sever(string root, string only)
    {
        var cache = new CircuitRF.Design.Layout.TechnologyCache();
        foreach (var cem in Directory.EnumerateFiles(root, "*.cem", SearchOption.AllDirectories).Where(p => p.Contains(only)))
        {
            var setup = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(cem);
            string? cws = null;
            for (var d = Path.GetDirectoryName(cem); d is not null && cws is null; d = Path.GetDirectoryName(d))
                cws = Directory.EnumerateFiles(d, "*.cws").FirstOrDefault();
            var source = CircuitRF.Design.Layout.Em.EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, cache).Source!;
            setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = PlanarBoundaryCells.Band };
            var pre = CircuitRF.Design.Layout.Em.EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            var mesh = pre.PlanarMesh!.Mesh;
            var conn = PlanarConductors.Of(mesh);
            var groups = Enumerable.Range(0, mesh.Cells.Count).Where(conn.CarriesCurrent).GroupBy(conn.LabelOf).OrderByDescending(g => g.Count()).ToList();
            Console.WriteLine($"{cem}: {mesh.Cells.Count} cells, {groups.Count} conductors, band validate: {PlanarBandMesh.Validate(mesh) ?? "ok"}");
            foreach (var g in groups.Take(6))
            {
                var cs = g.Select(i => mesh.Cells[i]).ToList();
                Console.WriteLine($"  {g.Count()} cells ({cs.Count(c => c.IsBand)} band), x {cs.Min(c => c.XMin) * 1e3:F3}…{cs.Max(c => c.XMax) * 1e3:F3} mm, y {cs.Min(c => c.YMin) * 1e3:F3}…{cs.Max(c => c.YMax) * 1e3:F3} mm");
            }
            // cells that carry no basis at all
            int orphan = Enumerable.Range(0, mesh.Cells.Count).Count(i => !conn.CarriesCurrent(i));
            Console.WriteLine($"  {orphan} cells carry no basis");
            if (Environment.GetEnvironmentVariable("PCM5_DRAW") is { } dir) Pcm5.Draw(mesh, Path.Combine(dir, "sever.png"));
        }
    }

    private static string Trim(string? s) => s is null ? "" : (s.Length > 90 ? s[..90] + "…" : s).Replace('|', '/');

    private static EmPoint P(double xMm, double yMm) => new(xMm * 1e-3, yMm * 1e-3);

    private static void FarField()
    {
        const double f = 2.45e9, a = 28.6, c = 4.0, w = 3.0, feed = 18.0;
        // the patch from (0, 0) to (a, a), two opposite corners cut by c, fed at the middle of its lower edge
        var patch = new PlanarPolygon([P(c, 0), P(a / 2 - w / 2, 0), P(a / 2 - w / 2, -feed), P(a / 2 + w / 2, -feed),
                                       P(a / 2 + w / 2, 0), P(a, 0), P(a, a - c), P(a - c, a), P(0, a), P(0, c)]);
        var problem = new PlanarProblem([new PlanarConductorLayer("Top", [patch], 5.8e7, 35e-6)], GroundedSlab.Fr4Starter, f);
        PlanarPort[] ports = [new(1, P(a / 2, -feed), PlanarPortSide.MinY, 50.0)];
        var grid = PlanarFarFieldGrid.Hemisphere(2, 5);
        var st = new PlanarSolveSettings(FarField: new PlanarFarFieldSettings(grid, FrequenciesHz: [f]));
        Console.WriteLine("| Boundary | cells/λ | N | band elements | s | S11 | D peak (dBi) | AR broadside (dB) | max ΔU/Upeak vs previous rung |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var bc in new[] { PlanarBoundaryCells.Band, PlanarBoundaryCells.Staircase })
        {
            double[]? prev = null;
            foreach (int cpw in new[] { 10, 20, 40 })
            {
                var ms = new PlanarMeshSettings
                {
                    BoundaryCells = bc, CellsPerWavelength = cpw, CurrentModel = PlanarCurrentModel.Sheet, Auto = false,
                };
                var sw = Stopwatch.StartNew();
                var r = new PlanarKernel().Solve(problem, ms, ports, [f], st);
                double s = sw.Elapsed.TotalSeconds;
                if (Environment.GetEnvironmentVariable("PCM6_NOTES") is not null)
                    foreach (var n in r.MeshReport.Notes) Console.Error.WriteLine("  " + n);
                var u = r.Data.CubesIn(PlanarFarField.Group)["U"].RealValues.ToArray();
                double peak = u.Max();
                string du = prev is null ? "—" : $"{u.Zip(prev, (x, y) => Math.Abs(x / u.Max() - y / prev.Max())).Max():E2}";
                prev = u;
                var cubes = r.Data.CubesIn(PlanarFarField.Group);
                double d = cubes["DirectivityDbi"].RealValues[0];
                double ar = cubes["AxialRatioDb"].RealValues[0];   // θ = 0 is the first row of the grid
                var s11 = r.Data["S"].ComplexValues[0];
                Console.WriteLine($"| {bc} | {cpw} | {r.MeshReport.UnknownCount:N0} | {r.MeshReport.Mesh.Cells.Count(cl => cl.IsBand):N0} | " +
                                  $"{s:F0} | {20 * Math.Log10(s11.Magnitude):F2} dB | {d:F3} | {ar:F2} | {du} |");
            }
        }
    }

    private static void LocalGrid()
    {
        static Pt[] Z(double deg) => ZLine(72, deg, 500, 720);
        const double f = 10e9;
        var slab = GroundedSlab.GaAsStarter;
        var problem = new PlanarProblem([new PlanarConductorLayer("Metal",
            [new PlanarPolygon(Z(45).Select(p => new EmPoint(p.X * 1e-6, p.Y * 1e-6)).ToList())], 5.8e7, 4e-6)], slab, f);
        double th = Math.PI / 4;
        PlanarPort[] ports = [new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0),
                              new(2, new EmPoint((1000 + 720 * Math.Cos(th)) * 1e-6, 720 * Math.Sin(th) * 1e-6), PlanarPortSide.MaxX, 50.0)];
        foreach (bool local in new[] { false, true })
        {
            var ms = new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = local };
            var r = new PlanarKernel().Solve(problem, ms, ports, [f]);
            var c = r.Data["S"].ComplexValues;
            Console.WriteLine($"local {local}: N {r.MeshReport.UnknownCount}, blocks {r.MeshReport.Mesh.HasBlocks}, " +
                              $"S11 {c[0].Magnitude:F5}∠{c[0].Phase * 180 / Math.PI:F2}°, S21 {c[2].Magnitude:F5}∠{c[2].Phase * 180 / Math.PI:F2}°");
        }
    }

    // PCM-2's mitred Z line, µm (tests/Engine.Tests/Mom/Support/PcmBandMeshes.ZLine)
    private static Pt[] ZLine(double w, double deg, double feed, double len)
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

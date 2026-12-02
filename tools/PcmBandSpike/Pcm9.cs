// PCM-9 — the default, measured (brief-pcm-9-defaults-and-docs.md). Release only; one solve at a time, on a COPY of examples/.
//
//   --pcm9 census     every planar setup meshed (preflight, no solve) at the product default and on the staircase: N, band
//                     elements, wall vias, refusals; whether the file states BoundaryCells
//   --pcm9 examples   every setup the default moves (band elements or wall vias), Staircase against the product default, through
//                     EmRunService.Run, the sweep cut to start, centre and stop (PCM9_ONLY filters; one process per example)
//   --pcm9 stale      every shipped planar result: does the default move its stamp's mesh hash?
//   --pcm9 idsweep    the Interdigital filter, walls on (PCM9_WALLS=on) or off, at PCM9_FREQS (GHz)
//   --pcm9 idvias     the Interdigital filter's vias as extracted
//   --pcm9 idloop     a loop through one of the Interdigital's vias, walls against solid: L at PCM9_FREQS
//   PCM9_EXAMPLES: the copy of examples/.

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using RfCore;

internal static class Pcm9
{
    public static void Run(string which)
    {
        if (which == "census") Census();
        else if (which == "examples") Examples(Environment.GetEnvironmentVariable("PCM9_ONLY"));
        else if (which == "stale") Stale();
        else if (which == "idsweep") IdSweep();
        else if (which == "idvias") IdVias();
        else if (which == "idloop") IdLoop();
        else Console.Error.WriteLine("--pcm9 census | examples | stale | idsweep | idvias | idloop");
    }

    private static string Root => Environment.GetEnvironmentVariable("PCM9_EXAMPLES")
                                  ?? throw new InvalidOperationException("set PCM9_EXAMPLES to a copy of examples/");

    private static readonly CircuitRF.Design.Layout.TechnologyCache Cache = new();

    private static IEnumerable<(string Cem, string Rel, EmSetup Setup, CircuitRF.Design.Layout.Em.EmLayoutSource Source)> Planar(string? only = null)
    {
        foreach (var cem in Directory.EnumerateFiles(Root, "*.cem", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (only is not null && !only.Split(',').Any(o => cem.Contains(o, StringComparison.OrdinalIgnoreCase))) continue;
            EmSetup setup;
            try { setup = EmSetupPersistence.LoadFromFile(cem); } catch { continue; }
            if (setup.Is3D || setup.IsThermal) continue;
            var res = EmSetupResolver.Resolve(cem, setup.LayoutRef, Cws(cem), Cache);
            if (res.Source is not { } source) continue;
            yield return (cem, Path.GetRelativePath(Root, cem), setup, source);
        }
    }

    internal static IEnumerable<(string Cem, string Rel, EmSetup Setup, CircuitRF.Design.Layout.Em.EmLayoutSource Source)> PlanarSetups(string? only)
        => Planar(only);

    internal static (PlanarProblem Problem, IReadOnlyList<PlanarPort> Ports) ExtractPublic(EmSetup setup, CircuitRF.Design.Layout.Em.EmLayoutSource source)
        => Extract(setup, source);

    private static string? Cws(string cem)
    {
        for (var d = Path.GetDirectoryName(cem); d is not null; d = Path.GetDirectoryName(d))
            if (Directory.EnumerateFiles(d, "*.cws").FirstOrDefault() is { } c) return c;
        return null;
    }

    private static string Trim(string? s, int n = 100) => s is null ? "" : (s.Length > n ? s[..n] + "…" : s).Replace('|', '/');

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // census
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Census()
    {
        Console.WriteLine("| Setup | file states | N staircase | N default | band elements | wall vias | default refusal |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var (cem, rel, setup, source) in Planar(Environment.GetEnvironmentVariable("PCM9_ONLY")))
        {
            bool states = File.ReadAllText(cem).Contains("\"BoundaryCells\"", StringComparison.Ordinal);
            var drawn = setup.PlanarMesh;
            var sw = Stopwatch.StartNew();
            var pd = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            setup.PlanarMesh = drawn with { BoundaryCells = PlanarBoundaryCells.Staircase };
            var ps = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            setup.PlanarMesh = drawn;
            if (pd.Kind != EmAnalysisKind.Planar) continue;
            Console.WriteLine($"| {rel} | {(states ? drawn.BoundaryCells.ToString() : "—")} | {ps.PlanarMesh?.UnknownCount.ToString("N0") ?? Trim(ps.Refusal, 60)} | " +
                              $"{pd.PlanarMesh?.UnknownCount.ToString("N0") ?? "—"} | {pd.PlanarMesh?.BandElements ?? 0:N0} | {pd.PlanarMesh?.WallVias ?? 0} | " +
                              $"{(pd.Refusal == ps.Refusal ? (pd.Refusal is null ? "" : "same as staircase") : Trim(pd.Refusal))} |");
            Console.Error.WriteLine($"{rel}: {sw.Elapsed.TotalSeconds:F1} s");
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // the every-example table at the new default
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Examples(string? only)
    {
        string results = Path.Combine(Path.GetTempPath(), "pcm9-results");
        foreach (var (cem, rel, setup, source) in Planar(only))
        {
            var drawn = setup.PlanarMesh;
            var pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            if (pre.PlanarMesh is not { } pm || (pm.BandElements == 0 && pm.WallVias == 0))
            {
                Console.Error.WriteLine($"{rel}: the default builds no band and no wall ({pre.Refusal ?? "not refused"})");
                continue;
            }
            var f = setup.Frequency;
            setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(f.StartExpr, f.StopExpr, 3, f.Kind, f.StartUnit, f.StopUnit);
            (EmRunResult R, double S) Solve(PlanarMeshSettings m, string label)
            {
                setup.PlanarMesh = m;
                var sw = Stopwatch.StartNew();
                var r = EmRunService.Run(setup, source, results);
                Console.Error.WriteLine($"{rel} {label}: {r.Status} in {sw.Elapsed.TotalSeconds:F0} s{(r.Error is { } e ? ": " + Trim(e, 200) : "")}" +
                    ((r.Notes ?? []).Concat(r.Warnings).FirstOrDefault(t => t.Contains("rather than the conforming band") || t.Contains("stepped aside", StringComparison.OrdinalIgnoreCase)) is { } step
                        ? " — " + Trim(step, 200) : ""));
                return (r, sw.Elapsed.TotalSeconds);
            }
            var (st, ts) = Solve(drawn with { BoundaryCells = PlanarBoundaryCells.Staircase }, "Staircase");
            var (bd, tb) = Solve(drawn, drawn.BoundaryCells.ToString());
            setup.PlanarMesh = drawn;
            string Cell(EmRunResult r) => r.Status == EmRunStatus.Ok ? $"{r.PlanarMesh?.UnknownCount:N0}" : $"{r.Status}: {Trim(r.Error, 80)}";
            string els = bd.PlanarMesh is { } bm ? $"{bm.BandElements:N0} / {bm.WallVias}" : "—";
            if (st.Data?["S"] is not { } ss || bd.Data?["S"] is not { } sb)
            {
                Console.WriteLine($"| {rel} | {Cell(st)} | {ts:F0} | {Cell(bd)} | {tb:F0} | {els} | — | | — | |");
                continue;
            }
            int n = ss.Axes[1].Length, nf = ss.Axes[0].Length;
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
            if (Environment.GetEnvironmentVariable("PCM9_PRINTS") is not null)
                for (int fi = 0; fi < nf; fi++)
                    Console.Error.WriteLine($"  {ss.Axes[0].Values[fi] / 1e9:G4} GHz: " + string.Join(" ", Enumerable.Range(0, n * n).Select(k =>
                        $"S{k / n + 1}{k % n + 1} {Fmt(ss.ComplexValues[fi * n * n + k])} / {Fmt(sb.ComplexValues[fi * n * n + k])}")));
            Console.WriteLine($"| {rel} | {Cell(st)} | {ts:F0} | {Cell(bd)} | {tb:F0} | {els} | {vswr:F4} | {vAt} | {dS:F4} | {dAt} |");
            Console.Out.Flush();
        }
    }

    private static string Fmt(Complex c) => $"{c.Magnitude:F4}∠{c.Phase * 180 / Math.PI:F1}°";

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // the shipped results' stamps
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static (PlanarProblem Problem, IReadOnlyList<PlanarPort> Ports) Extract(EmSetup setup, CircuitRF.Design.Layout.Em.EmLayoutSource source)
    {
        var geometry = EmGeometry.ForSetup(setup, source);
        var planar = PlanarExtractor.Extract(geometry.Shapes, source.Technology!, source.DbuPerMicron, setup.ExpandFrequencies().Max(),
                                             setup.ToExtractionSettings(setup.LayoutRef), geometry.GeneratorIds);
        var labels = EmComponentPorts.Collect(source, setup);
        var ports = EmPortExtraction.Extract(labels.Shapes, planar.Problem!, source.DbuPerMicron, labels.Z0For(setup),
                                             source.View.DisplayUnit, EmPortExtraction.DefaultGroundPathWidthM(source.Technology),
                                             source.Technology);
        return (planar.Problem!, ports.Ports);
    }

    private static void Stale()
    {
        foreach (var (cem, rel, setup, source) in Planar())
        {
            string? ws = Cws(cem) is { } c ? Path.GetDirectoryName(c) : null;
            if (ws is null) continue;
            string dir = Path.Combine(ws, "results");
            if (!Directory.Exists(dir)) continue;
            var snp = Directory.EnumerateFiles(dir, setup.Name + ".s*p").FirstOrDefault();
            if (snp is null) continue;
            var stamp = EmSnpProvenance.TryRead(snp);
            var (problem, ports) = Extract(setup, source);
            string band = EmSnpProvenance.MeshHash(setup.PlanarMesh, problem, ports);
            string stair = EmSnpProvenance.MeshHash(setup.PlanarMesh with { BoundaryCells = PlanarBoundaryCells.Staircase }, problem, ports);
            Console.WriteLine($"{rel}: {Path.GetFileName(snp)} stamp mesh {stamp?.MeshHash}; default {band}; staircase {stair}; " +
                              $"band acts {SurfaceMesher.BandActsOn(problem, setup.PlanarMesh)} → the default {(band == stair ? "does not move" : "MOVES")} its hash");
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // the Interdigital filter: walls against solid vias
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static double[] Freqs(string dflt) => (Environment.GetEnvironmentVariable("PCM9_FREQS") ?? dflt).Split(',')
        .Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();

    private static (string Cem, EmSetup Setup, CircuitRF.Design.Layout.Em.EmLayoutSource Source) Interdigital()
    {
        var x = Planar("Interdigital").First();
        return (x.Cem, x.Setup, x.Source);
    }

    private static void IdSweep()
    {
        var (_, setup, source) = Interdigital();
        bool walls = Environment.GetEnvironmentVariable("PCM9_WALLS") != "off";
        var ghz = Freqs("2.0,2.1,2.2,2.3,2.4,2.5,2.6,2.7,2.8");
        // a uniform sweep from the first to the last of the list, as many points as the list has
        setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(
            ghz[0].ToString("R", CultureInfo.InvariantCulture), ghz[^1].ToString("R", CultureInfo.InvariantCulture), ghz.Length,
            CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz");
        setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = PlanarBoundaryCells.Band, ViaWalls = walls };
        var sw = Stopwatch.StartNew();
        var r = EmRunService.Run(setup, source, Path.Combine(Path.GetTempPath(), "pcm9-id"));
        Console.WriteLine($"## Interdigital, walls {(walls ? "on" : "off")}: {r.Status}, N {r.PlanarMesh?.UnknownCount}, wall vias {r.PlanarMesh?.WallVias}, {sw.Elapsed.TotalSeconds:F0} s {Trim(r.Error, 300)}");
        if (r.Data?["S"] is not { } s) return;
        int n = s.Axes[1].Length;
        for (int fi = 0; fi < s.Axes[0].Length; fi++)
        {
            Complex s11 = s.ComplexValues[fi * n * n], s21 = s.ComplexValues[fi * n * n + n], s22 = s.ComplexValues[fi * n * n + n + 1];
            Console.WriteLine($"{s.Axes[0].Values[fi] / 1e9:F3} GHz  S11 {s11.Real:F5}{(s11.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(s11.Imaginary):F5}  " +
                              $"S21 {s21.Real:F5}{(s21.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(s21.Imaginary):F5}  " +
                              $"S22 {s22.Real:F5}{(s22.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(s22.Imaginary):F5}  |S21| {20 * Math.Log10(s21.Magnitude):F3} dB");
        }
    }

    private static void IdVias()
    {
        var (_, setup, source) = Interdigital();
        var (p, ports) = Extract(setup, source);
        Console.WriteLine($"stack: slab {p.Slab}, layers {string.Join(", ", p.Layers.Select(l => $"{l.Name} z={l.ZM * 1e6:F1} µm t={l.ThicknessM * 1e6:F1} σ={l.SigmaSm:E2}"))}");
        foreach (var v in p.ViaList)
            foreach (var poly in v.Polygons)
            {
                var xs = poly.Outer.Select(q => q.X).ToList(); var ys = poly.Outer.Select(q => q.Y).ToList();
                Console.WriteLine($"via {v.LowerLayerIndex}->{v.UpperLayerIndex}: {poly.Outer.Count} vertices, {(xs.Max() - xs.Min()) * 1e6:F1} × {(ys.Max() - ys.Min()) * 1e6:F1} µm at ({xs.Average() * 1e3:F3}, {ys.Average() * 1e3:F3}) mm, σ {v.SigmaSm:E2}");
            }
        foreach (var port in ports) Console.WriteLine($"port {port.Number}: {port.Kind} at ({port.Location.X * 1e3:F3}, {port.Location.Y * 1e3:F3}) mm");
    }

    /// <summary>A loop through one of the filter's vias: the finger's own width of copper on the filter's own stack, a port
    /// sheet (a dented 20 µm ground strip, kept solid) across one end, the via under test near the other, the plane back.
    /// Z_in = R + jωL; walls against solid changes only the via's model, so ΔL is the via's.</summary>
    private static void IdLoop()
    {
        var (_, setup, source) = Interdigital();
        var (p, _) = Extract(setup, source);
        var via = p.ViaList[0];
        var foot = via.Polygons[0];
        double cx = foot.Outer.Average(q => q.X), cy = foot.Outer.Average(q => q.Y);
        double vw = foot.Outer.Max(q => q.X) - foot.Outer.Min(q => q.X);
        double w = 732e-6, len = 2e-3;
        // the strip along x from 0 to len, centred on y = 0; the via's footprint moved to (len − w/2, 0)
        var shift = new EmPoint(len - w / 2 - cx, -cy);
        var moved = new PlanarPolygon(foot.Outer.Select(q => new EmPoint(q.X + shift.X, q.Y + shift.Y)).ToList());
        var layer = p.Layers[via.UpperLayerIndex];
        var strip = new PlanarPolygon([new EmPoint(0, -w / 2), new EmPoint(len, -w / 2), new EmPoint(len, w / 2), new EmPoint(0, w / 2)]);
        // the port sheet: a 20 µm ground strip across the near end, dented so it is never a wall
        var sheet = new PlanarPolygon([new EmPoint(0, -w / 2), new EmPoint(20e-6, -w / 2), new EmPoint(20e-6, -1e-6),
                                       new EmPoint(10e-6, 0), new EmPoint(20e-6, 1e-6), new EmPoint(20e-6, w / 2), new EmPoint(0, w / 2)]);
        var prob = p with
        {
            Layers = [layer with { Polygons = [strip] }],
            Vias = [new PlanarVia(PlanarVia.GroundTerminal, 0, [sheet], 0), new PlanarVia(PlanarVia.GroundTerminal, 0, [moved], via.SigmaSm)],
        };
        Console.WriteLine($"## loop: {w * 1e6:F0} µm × {len * 1e3:F1} mm strip, via footprint {foot.Outer.Count} vertices {vw * 1e6:F0} µm across, at the far end");
        Console.WriteLine("| f GHz | model | N | wall bases | L (pH) | R (mΩ) |");
        Console.WriteLine("|---|---|---|---|---|---|");
        int across = int.Parse(Environment.GetEnvironmentVariable("PCM9_ACROSS") ?? "8");
        foreach (bool walls in new[] { false, true })
        {
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: across)
            { BoundaryCells = PlanarBoundaryCells.Band, ViaWalls = walls };
            var mesh = SurfaceMesher.Mesh(prob, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            var portB = new List<int>();
            for (int b = 0; b < mesh.Bases.Count; b++)
            {
                var bb = mesh.Bases[b];
                if (bb.Direction != PlanarBasisDirection.Z || bb.IsWall) continue;
                if (mesh.Cells[bb.CellA].XMax <= 20e-6 + 1e-9) portB.Add(b);
            }
            foreach (double g in Freqs("0.5,2.4"))
            {
                double f = g * 1e9;
                var z = Pcm7.ZinProd(prob, mesh, f, portB);
                Console.WriteLine($"| {g:G4} | {(walls ? "walls" : "solid")} | {mesh.Bases.Count} | {mesh.Bases.Count(b => b.IsWall)} | " +
                                  $"{z.Imaginary / (2 * Math.PI * f) * 1e12:F2} | {z.Real * 1e3:F3} |");
                Console.Out.Flush();
            }
        }
    }
}

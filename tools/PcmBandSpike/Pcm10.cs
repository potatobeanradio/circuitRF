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

internal static class Pcm10
{
    public static void Run(string which)
    {
        if (which == "census") Census();
        else if (which == "taper") Taper();
        else if (which == "censusall") CensusAll();
        else if (which == "ladder") Ladder();
        else Console.Error.WriteLine("--pcm10 census | taper");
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
            Console.WriteLine($"{x.Rel} {bc} ×{k} protect {PlanarBandMeshPublic()} N {r.PlanarMesh?.UnknownCount} {sw.Elapsed.TotalSeconds:F0} s @ {ghz} GHz: " +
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

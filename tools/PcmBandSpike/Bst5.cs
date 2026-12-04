// BST-5 — where BST-3, BST-4 and BST-6 act on the shipped examples (brief-bst-5-defaults-docs-and-example.md R-bst5-1).
// Release only; on a COPY of examples/ (PCM9_EXAMPLES), PCM9_ONLY filters.
//
//   --bst5 census    every planar setup meshed at its own settings (preflight, no solve): N, band elements, wall vias, and
//                    what the three briefs take — walls re-flattened from a circle or non-convex (BST-3), films on a level
//                    with an oblique edge and band elements on a film (BST-4), whether the post sheet acts (BST-6)
//   --bst5 posts     every setup the post sheet acts on: S with the product's post sheet against PostSheet = None, through
//                    EmRunService.Run, the sweep cut to its start, centre and stop

using System.Diagnostics;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using RfCore;

internal static class Bst5
{
    public static void Run(string which)
    {
        string? only = Environment.GetEnvironmentVariable("PCM9_ONLY");
        if (which == "census") Census(only);
        else if (which == "posts") Posts(only);
        else Console.Error.WriteLine("--bst5 census | posts");
    }

    private static bool Convex(IReadOnlyList<EmPoint> r)
    {
        int sign = 0;
        for (int i = 0; i < r.Count; i++)
        {
            var a = r[i]; var b = r[(i + 1) % r.Count]; var c = r[(i + 2) % r.Count];
            double x = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            if (Math.Abs(x) < 1e-24) continue;
            int s = x > 0 ? 1 : -1;
            if (sign == 0) sign = s; else if (s != sign) return false;
        }
        return true;
    }

    private static void Census(string? only)
    {
        Console.WriteLine("| Setup | N | band elements | wall vias | of them re-flattened / non-convex (BST-3) | films; on an oblique level | band elements on a film (BST-4) | post sheet acts (BST-6) |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var (cem, rel, setup, source) in Pcm9.PlanarSetups(only))
        {
            var sw = Stopwatch.StartNew();
            var pre = EmRunService.Preflight(setup, source, null, 16_000_000_000L);
            if (pre.Kind != EmAnalysisKind.Planar) continue;
            if (pre.PlanarMesh is not { } pm)
            {
                Console.WriteLine($"| {rel} | refused | | | | | | |");
                continue;
            }
            var (problem, ports) = Pcm9.ExtractPublic(setup, source);
            var s = setup.PlanarMesh;
            int round = 0, nonConvex = 0;
            if (s.BoundaryCells == PlanarBoundaryCells.Band)
            {
                var solid = PlanarViaWallPlan.UnderInternalPorts(problem, ports);
                foreach (var w in PlanarViaWallPlan.For(problem, solid.Count > 0 ? solid : null).Walls)
                {
                    if (w.Reflattened) round++;
                    else if (!Convex(problem.ViaList[w.ViaIndex].Polygons[w.PolygonIndex].Outer)) nonConvex++;
                }
            }
            int films = problem.Layers.Sum(l => l.Films.Count);
            int filmsOblique = problem.Layers.Where(l => PlanarBandMesher.HasOblique(l.Polygons)).Sum(l => l.Films.Count);
            int onFilm = pm.Mesh.Cells.Count(c => c.IsBand && c.Film >= 0);
            bool posts = SurfaceMesher.PostSheetActsOn(problem, s, ports);
            Console.WriteLine($"| {rel} | {pm.UnknownCount:N0} | {pm.BandElements:N0} | {pm.WallVias} | {round} / {nonConvex} | {films}; {filmsOblique} | {onFilm} | {(posts ? "yes" : "")} |");
            Console.Error.WriteLine($"{rel}: {sw.Elapsed.TotalSeconds:F1} s");
        }
    }

    private static void Posts(string? only)
    {
        string results = Path.Combine(Path.GetTempPath(), "bst5-results");
        Console.WriteLine("| Setup | N | post sheet s | None s | worst VSWR (reflection) | at | worst \\|ΔS\\| | at |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var (cem, rel, setup, source) in Pcm9.PlanarSetups(only))
        {
            var (problem, ports) = Pcm9.ExtractPublic(setup, source);
            var drawn = setup.PlanarMesh;
            if (!SurfaceMesher.PostSheetActsOn(problem, drawn, ports)) continue;
            var f = setup.Frequency;
            setup.Frequency = new CircuitRF.Core.Design.FrequencySpec(f.StartExpr, f.StopExpr, 3, f.Kind, f.StartUnit, f.StopUnit);
            (EmRunResult R, double S) Solve(PlanarMeshSettings m, string label)
            {
                setup.PlanarMesh = m;
                var sw = Stopwatch.StartNew();
                var r = EmRunService.Run(setup, source, results);
                Console.Error.WriteLine($"{rel} {label}: {r.Status} in {sw.Elapsed.TotalSeconds:F0} s{(r.Error is { } e ? ": " + e : "")}");
                return (r, sw.Elapsed.TotalSeconds);
            }
            var (on, ton) = Solve(drawn, drawn.PostSheet.ToString());
            var (off, toff) = Solve(drawn with { PostSheet = PlanarPostSheet.None }, "None");
            setup.PlanarMesh = drawn;
            if (on.Data?["S"] is not { } sa || off.Data?["S"] is not { } sb)
            {
                Console.WriteLine($"| {rel} | {on.Status} {on.Error} / {off.Status} {off.Error} | | | | | | |");
                continue;
            }
            int n = sa.Axes[1].Length, nf = sa.Axes[0].Length;
            double vswr = 1, dS = 0; string vAt = "", dAt = "";
            for (int fi = 0; fi < nf; fi++)
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        var a = sb.ComplexValues[(fi * n + i) * n + j]; var b = sa.ComplexValues[(fi * n + i) * n + j];
                        string where = $"S{i + 1}{j + 1} @ {sa.Axes[0].Values[fi] / 1e9:G4} GHz";
                        if (i == j) { double v = RfHelpers.VswrFromGamma(a, b); if (v > vswr) { vswr = v; vAt = where; } }
                        double d = (a - b).Magnitude; if (d > dS) { dS = d; dAt = where; }
                    }
            Console.WriteLine($"| {rel} | {on.PlanarMesh?.UnknownCount:N0} | {ton:F0} | {toff:F0} | {vswr:F4} | {vAt} | {dS:F4} | {dAt} |");
        }
    }
}

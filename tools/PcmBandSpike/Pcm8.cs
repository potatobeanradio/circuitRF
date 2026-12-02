// PCM-8 Part A — refinement driven by the solved current (brief-pcm-8-adaptive-refinement.md). Release only; one solve
// at a time, under a memory watchdog.
//
//   --pcm8 census          the three fixtures on the product mesh (Band, local grid): N, element kinds, one production
//                          solve at the mesh frequency, timed
//   --pcm8 check:<fx>      the prototype (Pcm8Proto) against the production fill on the default mesh: raw port Y and S
//   --pcm8 rank:<fx>       A.1/A.2: both indicators per element, the true change of refining each element alone, the
//                          rank correlation and the share of the true change the top 10 % / 20 % carry
//   --pcm8 loop:<fx>       A.3: the adaptive loop against uniform refinement, to the brief's stopping tolerance
//   --pcm8 prod:<fx>       today's way: uniform density (×1, ×2, ×4) through the production mesher and solve, de-embedded
//
// Environment: PCM8_FRAC (share refined per pass, 0.2; 1 = uniform), PCM8_PASSES (6), PCM8_MAXN (largest fill, 9000),
// PCM8_SHOWU (print one more uniform level's S each pass), PCM8_NOFACES (enrichment only: no face splits), PCM8_DUMP (a
// directory for rank's per-element CSV). The model and its fill are Pcm8Proto.cs; RESOLVED.md §PCM-8 has the tables.
//
// Fixtures: stub (the GaAs starter line with an open stub), mcurve (MCurvePCell on the GaAs technology), pad (the
// chamfered pad with a feed). All at 20 GHz on GroundedSlab.GaAsStarter, which is also the mesh frequency.

using System.Diagnostics;
using System.Numerics;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.Mom;

internal static partial class Pcm8
{
    internal const double F = 20e9;
    internal const double Sigma = 4.1e7, Thick = 4e-6;     // gold, 4 µm

    internal sealed record Fx(string Name, PlanarProblem Problem, PlanarPort[] Ports);

    public static void Run(string which)
    {
        if (which == "census") { foreach (var fx in All()) Census(fx); return; }
        string[] parts = which.Split(':');
        var fxs = parts.Length > 1 ? All().Where(f => parts[1].Split(',').Contains(f.Name)).ToList() : All().ToList();
        foreach (var fx in fxs)
        {
            if (parts[0] == "check") Check(fx);
            else if (parts[0] == "rank") Rank(fx);
            else if (parts[0] == "loop") Loop(fx);
            else if (parts[0] == "prod") Prod(fx);
            else Console.Error.WriteLine("--pcm8 census | check:<fx> | rank:<fx> | loop:<fx>");
        }
    }

    internal static IEnumerable<Fx> All()
    {
        yield return Stub();
        yield return MCurve();
        yield return Pad();
    }

    private static EmPoint U(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarProblem Problem(params IReadOnlyList<EmPoint>[] rings) =>
        new([new PlanarConductorLayer("Metal", rings.Select(r => new PlanarPolygon(r)).ToList(), Sigma, Thick)],
            GroundedSlab.GaAsStarter, F);

    /// <summary>A 70 µm line 1.2 mm long with a 600 µm open stub at its middle.</summary>
    internal static Fx Stub()
    {
        var ring = new[] { U(0, -35), U(1200, -35), U(1200, 35), U(635, 35), U(635, 635), U(565, 635), U(565, 35), U(0, 35) };
        return new Fx("stub", Problem(ring),
            [new PlanarPort(1, U(0, 0), PlanarPortSide.MinX, 50), new PlanarPort(2, U(1200, 0), PlanarPortSide.MaxX, 50)]);
    }

    /// <summary>MCurvePCell at the registry's defaults on the GaAs technology, its pins as the two ports.</summary>
    internal static Fx MCurve()
    {
        var tech = ShippedTechnologies.Load(Fixtures.GaAsTech);
        var p = new Dictionary<string, PCellValue>(SchematicLayoutPlanner.ResolveDefaultParameters(SymbolKind.MCurve, 2, tech));
        PCellRegistry.TryGet(MCurvePCell.GeneratorId, out var gen);
        var res = gen!(p, tech, PCellLayerSelection.Default);
        var fx = Fixtures.FromPCell("MCurve", "GaAs", GroundedSlab.GaAsStarter, F, Fixtures.GaAsTech,
                                    SymbolKind.MCurve, 2, MCurvePCell.GeneratorId, []);
        var rings = fx.Rings.Select(r => (IReadOnlyList<EmPoint>)r.Select(q => U(q.X, q.Y)).ToList()).ToArray();
        double s = 1.0 / LayoutUnits.DefaultDbuPerMicron;
        var ports = res.Pins.Select((pin, i) => new PlanarPort(i + 1, U(pin.X * s, pin.Y * s), SideOf(pin.OutwardDirectionDeg), 50)).ToArray();
        return new Fx("mcurve", Problem(rings), ports);
    }

    private static PlanarPortSide SideOf(double deg)
    {
        double a = ((deg % 360) + 360) % 360;
        return a < 45 || a >= 315 ? PlanarPortSide.MaxX : a < 135 ? PlanarPortSide.MaxY : a < 225 ? PlanarPortSide.MinX : PlanarPortSide.MinY;
    }

    /// <summary>PCM-2's chamfered pad (300 × 240 µm, one corner cut 80 µm) with a 70 µm feed 300 µm long on its left.</summary>
    internal static Fx Pad()
    {
        var ring = new[] { U(-300, 85), U(0, 85), U(0, 0), U(220, 0), U(300, 80), U(300, 240), U(0, 240), U(0, 155), U(-300, 155) };
        return new Fx("pad", Problem(ring), [new PlanarPort(1, U(-300, 120), PlanarPortSide.MinX, 50)]);
    }

    internal static PlanarMeshSettings Product => new PlanarMeshSettings
    {
        BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = true, RooftopMerging = true, StackedRegions = true,
    };

    /// <summary>What PlanarKernel.SolveOnce does before the sweep: the calibration feed, the mesh, the ports.</summary>
    internal static (PlanarProblem Meshed, PlanarMeshReport Report, IReadOnlyList<PlanarPortResolution> Ports,
                     IReadOnlyList<PlanarFeedLead> Leads) Prepare(Fx fx, PlanarMeshSettings ms)
    {
        var feed = PlanarFeedExtension.ExtendDetailed(fx.Problem, fx.Ports, PlanarSolveSettings.Default.Calibration);
        var report = new PlanarKernel().Mesh(feed.Problem, ms, ports: fx.Ports, leads: feed.Leads);
        var resolved = PlanarPorts.ResolveAll(report.Mesh, fx.Ports);
        return (feed.Problem, report, resolved, feed.Leads);
    }

    private static void Census(Fx fx)
    {
        var (meshed, report, ports, leads) = Prepare(fx, Product);
        var m = report.Mesh;
        int grid = m.Cells.Count(c => !c.IsBand), blocks = m.Cells.Count(c => c.IsBlock);
        int tri = m.Cells.Count(c => c.Shape?.Kind == PlanarElementKind.Triangle);
        int rr = m.Cells.Count(c => c.Shape?.Kind == PlanarElementKind.RotatedRectangle);
        int tz = m.Cells.Count(c => c.Shape?.Kind == PlanarElementKind.CurvedRowTrapezoid);
        Console.WriteLine($"{fx.Name}: N {m.Bases.Count}, cells {m.Cells.Count} (grid {grid}, of which blocks {blocks}; " +
                          $"triangles {tri}, rotated rects {rr}, trapezoids {tz}); leads {leads.Count}; ports " +
                          string.Join(", ", ports.Select(p => $"{p.Number}: {p.BasisCount} bases")));
        foreach (var r in meshed.Layers[0].Polygons)
        {
            var (x0, y0, x1, y1) = r.Bounds();
            Console.WriteLine($"  polygon {x0 * 1e6:F1}…{x1 * 1e6:F1} × {y0 * 1e6:F1}…{y1 * 1e6:F1} µm, {r.Outer.Count} vertices");
        }
        foreach (var p in fx.Ports) Console.WriteLine($"  port {p.Number} at ({p.Location.X * 1e6:F1}, {p.Location.Y * 1e6:F1}) {p.Side}");
        var sw = Stopwatch.StartNew();
        var r2 = new PlanarKernel().Solve(fx.Problem, Product, fx.Ports, [F]);
        var s = r2.Data["S"].ComplexValues;
        Console.WriteLine($"  production solve {sw.Elapsed.TotalSeconds:F1} s, N {r2.MeshReport.UnknownCount}; S " +
                          string.Join(" ", s.Select(c => $"{c.Real:F4}{(c.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(c.Imaginary):F4}")));
        foreach (var n in r2.Findings.Where(f => f.Text.Contains("band", StringComparison.OrdinalIgnoreCase) || f.Text.Contains("staircase")))
            Console.WriteLine("  note: " + (n.Text.Length > 200 ? n.Text[..200] : n.Text));
    }

}

// PCM-6 — everything that reads the mesh, on a band (brief-pcm-6-consumers.md). One test per reader claim; the
// every-example table is measured through `circuitrf em` and recorded in src/Engine/Mom/RESOLVED.md §PCM-6.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using RfCore;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm6ConsumerTests(ITestOutputHelper output)
{
    private static readonly GroundedSlab GaAs = GroundedSlab.GaAsStarter;

    private static PlanarMeshSettings Band(bool local = false) =>
        new() { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = local };

    // Feeds of 500 µm: longer than the 300 µm end run the calibration replaces on 100 µm GaAs, so the band's port veto
    // (PCM-5) leaves the oblique section to the band.
    private const double Feed = 500, Len = 720;

    private static PlanarProblem ZLineProblem(double deg, double fHz) =>
        PcmBandMeshes.Problem([PcmBandMeshes.ZLine(72, deg, Feed, Len)], GaAs, fHz);

    /// <summary>Edge ports at the two feeds' drawn ends: (0, 0) facing −x and the far end facing +x.</summary>
    private static PlanarPort[] ZLinePorts(double deg)
    {
        double th = deg * Math.PI / 180, l = Len, f = Feed;
        double x2 = (2 * f + l * Math.Cos(th)) * 1e-6, y2 = l * Math.Sin(th) * 1e-6;
        return [new PlanarPort(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0),
                new PlanarPort(2, new EmPoint(x2, y2), PlanarPortSide.MaxX, 50.0)];
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm6-3 — the polygon transform, against direct quadrature
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>∫ f e^{jk·r} on a triangle, a rotated rectangle and a non-convex pentagon, for an arbitrary affine f, in
    /// both branches (|k|R from 1e-4 to 30): the closed form against a 64-point collapsed-Gauss rule on a fan of
    /// triangles. Relative to the integral of |f|, so the k → 0 end compares the dipole moment.</summary>
    [Fact]
    public void R3_PolygonTransform_MatchesDirectQuadrature_InBothBranches()
    {
        var shapes = new List<EmPoint[]>
        {
            new EmPoint[] { new(1e-3, 2e-3), new(1.06e-3, 2.01e-3), new(1.02e-3, 2.07e-3) },
            Rotated(1.5e-3, -0.4e-3, 80e-6, 25e-6, 37),
            new EmPoint[] { new(0, 0), new(60e-6, 0), new(60e-6, 50e-6), new(30e-6, 20e-6), new(0, 50e-6) },
        };
        var f = new PlanarAffineCurrent(1.01e-3, 2.02e-3, 0.7, 1.3e4, -2.1e4, -0.4, 0.9e4, 3.3e4);
        double worst = 0;
        foreach (var ring in shapes)
        {
            double r = 0;
            var (cx, cy) = PlanarPolygonSpectrum.Centroid(ring);
            foreach (var v in ring) r = Math.Max(r, double.Hypot(v.X - cx, v.Y - cy));
            foreach (double kr in new[] { 1e-4, 0.3, 0.99, 1.01, 3.0, 30.0 })
                foreach (double phi in new[] { 0.0, 0.7, 2.9 })
                {
                    double k = kr / r, kx = k * Math.Cos(phi), ky = k * Math.Sin(phi);
                    var (ax, ay) = PlanarPolygonSpectrum.Affine(ring, f, kx, ky);
                    var (qx, qy, norm) = Direct(ring, f, kx, ky);
                    double e = Math.Max((ax - qx).Magnitude, (ay - qy).Magnitude) / norm;
                    if (e > 1e-10) output.WriteLine($"shape {shapes.IndexOf(ring)} kR {kr} φ {phi}: {e:E2}");
                    worst = Math.Max(worst, e);
                }
        }
        output.WriteLine($"worst relative difference, closed form vs quadrature: {worst:E2}");
        Assert.True(worst < 1e-9, $"{worst:E2}");
    }

    private static EmPoint[] Rotated(double cx, double cy, double l, double w, double deg)
    {
        double t = deg * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t);
        EmPoint P(double u, double v) => new(cx + u * c - v * s, cy + u * s + v * c);
        return [P(-l / 2, -w / 2), P(l / 2, -w / 2), P(l / 2, w / 2), P(-l / 2, w / 2)];
    }

    /// <summary>Direct quadrature: the ring fanned from vertex 0 into triangles, each mapped from the unit square by the
    /// collapsed (Duffy) map with a 64 × 64 Gauss–Legendre rule. Also returns ∫|f| for a relative scale.</summary>
    private static (Complex X, Complex Y, double Norm) Direct(EmPoint[] ring, PlanarAffineCurrent f, double kx, double ky)
    {
        var (gx, gw) = Quadrature.Nodes(64);
        Complex sx = 0, sy = 0; double norm = 0;
        for (int i = 1; i + 1 < ring.Length; i++)
        {
            var a = ring[0]; var b = ring[i]; var c = ring[i + 1];
            double j2 = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            for (int p = 0; p < gx.Length; p++)
                for (int q = 0; q < gx.Length; q++)
                {
                    double u = 0.5 * (gx[p] + 1), v = 0.5 * (gx[q] + 1) * (1 - u);
                    double w = 0.25 * gw[p] * gw[q] * (1 - u) * j2;
                    double x = a.X + u * (b.X - a.X) + v * (c.X - a.X);
                    double y = a.Y + u * (b.Y - a.Y) + v * (c.Y - a.Y);
                    var (fx, fy) = f.At(x, y);
                    var e = Complex.FromPolarCoordinates(1, kx * x + ky * y);
                    sx += w * fx * e; sy += w * fy * e;
                    norm += Math.Abs(w) * double.Hypot(fx, fy);
                }
        }
        return (sx, sy, norm);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm6-1 — current density on band elements
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The current crossing a cut through the band (the middle of the 45° section, across rotated rectangles and
    /// triangles) as a fraction of the current crossing a cut through the grid feed beside port 1, at 1 GHz where the line
    /// is electrically short and that fraction is set by the centre-line distance alone. The band line's fraction is the
    /// straight 0° grid line's. And the map samples every band element as its own polygon.</summary>
    [Trait("Category", "Benchmark")]   // two full solves, ~12 s in Debug
    [Fact]
    public void R1_TheCurrentAcrossACutThroughTheBand_MatchesTheFeedCurrent_AsTheGridDoes()
    {
        const double f = 1e9;
        double Ratio(double deg, PlanarMeshSettings ms, out PlanarKernelResult run)
        {
            run = new PlanarKernel().Solve(ZLineProblem(deg, f), ms, ZLinePorts(deg), [f]);
            var mesh = run.MeshReport.Mesh;
            var cur = run.Solve.CapturedCurrents!.Value;
            double th = deg * Math.PI / 180, h = 60e-6;
            EmPoint feedMid = new(251.3e-6, 0.37e-6);
            EmPoint mid = new((Feed + 0.5 * Len * Math.Cos(th)) * 1e-6 + 0.31e-6, 0.5 * Len * Math.Sin(th) * 1e-6 + 0.17e-6);
            Complex iFeed = PlanarCurrentDensity.CutCurrent(mesh, cur, new(feedMid.X, feedMid.Y + h), new(feedMid.X, feedMid.Y - h));
            EmPoint n = new(-Math.Sin(th), Math.Cos(th));
            Complex iMid = PlanarCurrentDensity.CutCurrent(mesh, cur, new(mid.X + h * n.X, mid.Y + h * n.Y),
                                                           new(mid.X - h * n.X, mid.Y - h * n.Y));
            double r = (iMid / iFeed).Magnitude;
            output.WriteLine($"{deg}° {ms.BoundaryCells}: N {run.MeshReport.UnknownCount}, I(feed) {iFeed.Magnitude:E4} A, " +
                             $"I(mid) {iMid.Magnitude:E4} A, I(mid)/I(feed) {r:F5}");
            return r;
        }
        double grid = Ratio(0, new PlanarMeshSettings(), out _);
        double band = Ratio(45, Band(), out var bandRun);
        double e = Math.Abs(band - grid) / grid;
        output.WriteLine($"band against the 0° grid line {e:E2}");
        Assert.True(e < 2e-3, $"{e:E2}");

        var map = bandRun.CurrentDensity!;
        var bandMesh = bandRun.MeshReport.Mesh;
        int elements = bandMesh.Cells.Count(c => c.IsBand);
        Assert.True(elements > 0);
        Assert.Equal(elements, map.Pieces!.Count(p => p.Ring is not null));
        Assert.All(map.Pieces!.Where(p => p.Ring is not null), p => Assert.True(bandMesh.Cells[p.Cell].IsBand));
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm6-4 — the DC point on a band
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The DC resistance between the two ports of the 45° line on the band equals the 0° line's (same centre-line
    /// length) within 0.5 %. The oblique section is long (3 mm against 72 µm) so the two mitres' own correction is small
    /// beside the run; the 45° staircase is reported beside it.</summary>
    [Fact]
    public void R4_TheDcResistanceOfAFortyFiveDegreeLine_OnTheBand_IsTheZeroDegreeLines()
    {
        const double len = 3000;
        double R(double deg, PlanarMeshSettings ms)
        {
            var problem = PcmBandMeshes.Problem([PcmBandMeshes.ZLine(72, deg, Feed, len)], GaAs, 10e9);
            var mesh = SurfaceMesher.Mesh(problem, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            double th = deg * Math.PI / 180;
            PlanarPort[] ports =
            [
                new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0),
                new(2, new EmPoint((2 * Feed + len * Math.Cos(th)) * 1e-6, len * Math.Sin(th) * 1e-6), PlanarPortSide.MaxX, 50.0),
            ];
            var dc = PlanarDcSolve.Solve(problem, mesh, PlanarPorts.ResolveAll(mesh, ports));
            double r = 1.0 / dc.Y[0, 0].Real;
            output.WriteLine($"{deg}° {ms.BoundaryCells}: {mesh.Bases.Count} bases, {mesh.Cells.Count(c => c.IsBand)} band elements, R = {r * 1e3:F4} mΩ");
            return r;
        }
        double r0 = R(0, new PlanarMeshSettings());
        double rs = R(45, new PlanarMeshSettings());
        double rb = R(45, Band());
        double e = Math.Abs(rb - r0) / r0;
        output.WriteLine($"band against 0°: {e:P3}; staircase against 0°: {Math.Abs(rs - r0) / r0:P3}");
        Assert.True(e < 5e-3, $"{e:P3}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm6-3 (a) — the transform on a band mesh, isolated from any solve
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>A 30 × 22 mm patch on 1.6 mm FR-4 turned through 30°, meshed with the band (no ports, so the band runs all
    /// round the rim). The current J = x̂′·cos(πx′/L) — the patch's own TM₁₀ shape along its turned length — is put on the
    /// mesh as each basis's flux through its own edge (no solve), and its plane-wave transform is compared with the exact
    /// transform of that current on the turned rectangle, at 2.4 GHz over the hemisphere. What is left is the mesh's
    /// representation of the current; the staircase cannot follow the turned rim and keeps its error. Both meshes are the
    /// default settings' (Auto resolution).</summary>
    [Fact]
    public void R3a_APrescribedCurrentOnATurnedPatch_TransformsToTheTurnedPatchesOwn()
    {
        const double L = 30e-3, W = 22e-3, deg = 30, f = 2.4e9;
        double th = deg * Math.PI / 180, ca = Math.Cos(th), sa = Math.Sin(th);
        var centre = new EmPoint(20e-3, 15e-3);
        EmPoint Pt(double u, double v) => new(centre.X + u * ca - v * sa, centre.Y + u * sa + v * ca);
        var ring = new PlanarPolygon([Pt(-L / 2, -W / 2), Pt(L / 2, -W / 2), Pt(L / 2, W / 2), Pt(-L / 2, W / 2)]);
        var problem = new PlanarProblem([new PlanarConductorLayer("Metal", [ring], 5.8e7, 35e-6)], GroundedSlab.Fr4Starter, f);
        (double X, double Y) J(double x, double y)
        {
            double u = (x - centre.X) * ca + (y - centre.Y) * sa;
            double c = Math.Cos(Math.PI * u / L);
            return (c * ca, c * sa);
        }
        double k0 = 2 * Math.PI * f / 299792458.0;
        var dirs = new List<(double Kx, double Ky)>();
        foreach (double t in new[] { 0.0, 20, 45, 70, 89 })
            foreach (double p in new[] { 0.0, 37, 110, 200, 300 })
                dirs.Add((k0 * Math.Sin(t * Math.PI / 180) * Math.Cos(p * Math.PI / 180),
                          k0 * Math.Sin(t * Math.PI / 180) * Math.Sin(p * Math.PI / 180)));

        var exact = dirs.Select(d => Exact(d.Kx, d.Ky)).ToArray();
        double peak = exact.Max(e => Math.Sqrt(e.X.Magnitude * e.X.Magnitude + e.Y.Magnitude * e.Y.Magnitude));

        double Error(PlanarMeshSettings ms)
        {
            var mesh = SurfaceMesher.Mesh(problem, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
            var coef = new Complex[mesh.Bases.Count];
            var (gx, gw) = Quadrature.Nodes(8);
            for (int b = 0; b < mesh.Bases.Count; b++)
            {
                var bs = mesh.Bases[b];
                var (p0, p1) = PlanarBandMesh.SharedEdge(mesh, bs);
                double ex = p1.X - p0.X, ey = p1.Y - p0.Y, len = Math.Sqrt(ex * ex + ey * ey);
                double nx = ey / len, ny = -ex / len;
                var (ha, _) = PlanarBasisFunctions.HalfSupports(mesh, bs);
                var fa = ha.Current.At(0.5 * (p0.X + p1.X), 0.5 * (p0.Y + p1.Y));
                if (fa.X * nx + fa.Y * ny < 0) { nx = -nx; ny = -ny; }
                double flux = 0;
                for (int q = 0; q < gx.Length; q++)
                {
                    double t = 0.5 * (gx[q] + 1);
                    var (jx, jy) = J(p0.X + t * ex, p0.Y + t * ey);
                    flux += 0.5 * gw[q] * len * (jx * nx + jy * ny);
                }
                coef[b] = flux;
            }
            var halves = RooftopSpectrum.EdgeHalves(mesh);
            double worst = 0;
            for (int d = 0; d < dirs.Count; d++)
            {
                Complex sx = 0, sy = 0;
                for (int b = 0; b < mesh.Bases.Count; b++)
                {
                    var (tx, ty) = RooftopSpectrum.Vector(mesh, mesh.Bases[b], dirs[d].Kx, dirs[d].Ky, halves?[b]);
                    sx += coef[b] * tx; sy += coef[b] * ty;
                }
                double e = Math.Sqrt((sx - exact[d].X).Magnitude * (sx - exact[d].X).Magnitude +
                                     (sy - exact[d].Y).Magnitude * (sy - exact[d].Y).Magnitude) / peak;
                worst = Math.Max(worst, e);
            }
            output.WriteLine($"{ms.BoundaryCells}, {ms.CellsPerWavelength} cells/λ: N {mesh.Bases.Count}, " +
                             $"{mesh.Cells.Count(c => c.IsBand)} band elements, worst |ΔJ̃|/peak {worst:E2}");
            return worst;
        }

        double s20 = Error(new PlanarMeshSettings());
        double b20 = Error(Band());
        Assert.True(b20 < 1e-3, $"{b20:E2}");
        Assert.True(b20 < 0.1 * s20, "the band is not a decade closer to the turned patch than the staircase");

        (Complex X, Complex Y) Exact(double kx, double ky)
        {
            double ku = kx * ca + ky * sa, kv = -kx * sa + ky * ca;
            var (gx, gw) = Quadrature.Nodes(64);
            Complex iu = 0;
            for (int q = 0; q < gx.Length; q++)
            {
                double u = 0.5 * L * gx[q];
                iu += 0.5 * L * gw[q] * Math.Cos(Math.PI * u / L) * Complex.FromPolarCoordinates(1, ku * u);
            }
            Complex iv = RooftopSpectrum.Pulse(kv, -W / 2, W / 2);
            Complex t = iu * iv * Complex.FromPolarCoordinates(1, kx * centre.X + ky * centre.Y);
            return (t * ca, t * sa);
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm6-5, -6, -7 — what a band run refuses, by name, before anything is solved on the wrong operator
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The accelerated solve does not project a band element: a band run with it on is refused after meshing,
    /// carrying the mesh, and the sentence names both remedies (dense, or Staircase).</summary>
    [Fact]
    public void R5_AnAcceleratedRunOnTheBand_IsRefusedByName_WithTheMesh()
    {
        var st = new PlanarSolveSettings(Fill: PlanarFillSettings.Default with { Aim = new PlanarAimSettings() });
        var ex = Assert.Throws<PlanarBandRefusedException>(() =>
            new PlanarKernel().Solve(ZLineProblem(45, 10e9), Band(), ZLinePorts(45), [10e9], st));
        Assert.NotNull(ex.Report);
        Assert.Contains(ex.Report!.Mesh.Cells, c => c.IsBand);
        Assert.Contains("Accelerated solve off", ex.Message);
        Assert.Contains("Staircase", ex.Message);
    }

    /// <summary>The band's fill is single-level: two levels joined by a via, one with an oblique edge, are refused by
    /// name with the remedy.</summary>
    [Fact]
    public void R6_ABandOnAMultiLevelLayout_IsRefusedByName()
    {
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        var lower = new PlanarConductorLayer("Metal1", [new PlanarPolygon(
            PcmBandMeshes.ZLine(72, 45, Feed, Len).Select(p => P(p.X, p.Y)).ToList())], 4.1e7, 3e-6, 100e-6);
        var upper = new PlanarConductorLayer("Metal2", [new PlanarPolygon([P(0, -36), P(300, -36), P(300, 36), P(0, 36)])],
                                             4.1e7, 3e-6, 103e-6);
        var problem = new PlanarProblem([lower, upper], GaAs, 10e9,
            Vias: [new PlanarVia(0, 1, [new PlanarPolygon([P(200, -20), P(240, -20), P(240, 20), P(200, 20)])], 4.1e7)]);
        PlanarPort[] ports = [new(1, P(0, 0), PlanarPortSide.MinX, 50.0, 1), ZLinePorts(45)[1] with { LayerIndex = 0 }];
        var ex = Assert.Throws<PlanarBandRefusedException>(() => new PlanarKernel().Solve(problem, Band(), ports, [10e9]));
        Assert.Contains("one conductor level", ex.Message);
        Assert.Contains("Staircase", ex.Message);
    }

    /// <summary>An edge port drawn on an oblique edge has no grid feed to stand on: refused before meshing, naming the
    /// port, the edge and the remedy. A square end on the same line is not.</summary>
    [Fact]
    public void R7_APortOnAnObliqueEdge_IsRefusedNamingTheEdge()
    {
        // a 45° line with no feeds: its two ends are the oblique end faces themselves
        double l = 600, w = 72, c = Math.Sqrt(0.5);
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        var ring = new[] { P(0, 0), P(l * c, l * c), P(l * c - w * c, l * c + w * c), P(-w * c, w * c) };
        var problem = new PlanarProblem([new PlanarConductorLayer("Metal", [new PlanarPolygon([.. ring])], 5.8e7, 4e-6)], GaAs, 10e9);
        var end = new EmPoint(-0.5 * w * c * 1e-6, 0.5 * w * c * 1e-6);   // the middle of the lower-left end face
        PlanarPort[] ports = [new(1, end, PlanarPortSide.MinX, 50.0)];
        var ex = Assert.Throws<PlanarBandRefusedException>(() => new PlanarKernel().Solve(problem, Band(), ports, [10e9]));
        Assert.Contains("port 1 sits on an oblique edge", ex.Message);
        Assert.Contains("square to the port's side", ex.Message);
        Assert.Null(ex.Report);                                          // refused before anything was meshed

        Assert.Null(PlanarFeedExtension.ObliqueEndFace(ZLineProblem(45, 10e9), ZLinePorts(45)[0]));
    }
}

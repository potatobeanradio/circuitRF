// BST-4 — resistive films in the band (docs/briefs/brief-bst-4-films-in-the-band.md). One test per gate claim; the
// zig-zag (gate 3) is ResistiveFilmTests' own DC gate, which runs under the band since PCM-9, and the Wilkinson (gate 5)
// is measured, in src/Engine/Mom/RESOLVED.md §BST-4.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using RfCore;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst4FilmsInTheBandTests(ITestOutputHelper output)
{
    private const double Rs = 50, Feed = 500, Len = 400;

    private static PlanarMeshSettings Band() => new() { BoundaryCells = PlanarBoundaryCells.Band };

    private static EmPoint M(double x, double y) => new(x * 1e-6, y * 1e-6);

    /// <summary>A line w wide: a feed along +x, an oblique section at θ, a feed along +x (µm), with a film filling the line
    /// across its whole width for <paramref name="filmLen"/> along the oblique section's middle.</summary>
    private static (PlanarProblem Problem, PlanarPort[] Ports) FilmLine(double deg, double w, double filmLen,
                                                                       double sigma = 4.1e7, double t = 3e-6)
    {
        double th = deg * Math.PI / 180;
        var ring = PcmBandMeshes.ZLine(w, deg, Feed, Len);
        var outline = new PlanarPolygon(ring.Select(p => M(p.X, p.Y)).ToList());
        double ux = Math.Cos(th), uy = Math.Sin(th);
        double cx = Feed + 0.5 * Len * ux, cy = 0.5 * Len * uy;
        EmPoint C(double a, double b) => M(cx + a * ux - b * uy, cy + a * uy + b * ux);
        double h = 0.5 * filmLen, s = 0.5 * w;
        var film = new PlanarPolygon([C(-h, -s), C(h, -s), C(h, s), C(-h, s)]);
        var layer = new PlanarConductorLayer("Metal1", [outline], sigma, t)
        {
            Films = [new PlanarFilmRegion("Resistor", [film], Rs)],
        };
        var problem = new PlanarProblem([layer], GroundedSlab.GaAsStarter, 20e9);
        PlanarPort[] ports =
        [
            new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0),
            new(2, M(2 * Feed + Len * ux, Len * uy), PlanarPortSide.MaxX, 50.0),
        ];
        return (problem, ports);
    }

    /// <summary>Gate 1 (DC) — a 40 × 20 µm, 50 Ω/sq film between two 20 µm lines: at 0° there is no band, at 30° and 45°
    /// the band carries the film on its own elements, and R12 is the 0° line's to within 1 %.</summary>
    [Fact]
    public void Gate1_TheDcResistanceOfATurnedFilm_IsTheZeroDegreeFilms()
    {
        double R(double deg)
        {
            var (problem, ports) = FilmLine(deg, 20, 40);
            var mesh = SurfaceMesher.Mesh(problem, Band(), PlanarEdgeReference.LocalConductorWidth).Mesh;
            int band = mesh.Cells.Count(c => c.IsBand), bandFilm = mesh.Cells.Count(c => c.IsBand && c.Film >= 0);
            if (deg == 0) Assert.Equal(0, band);
            else
            {
                Assert.True(bandFilm > 0, $"{deg}°: no band element carries the film");
                Assert.Null(PlanarBandMesh.Validate(mesh));
            }
            var dc = PlanarDcSolve.Solve(problem, mesh, PlanarPorts.ResolveAll(mesh, ports));
            double r = 1.0 / dc.Y[0, 0].Real;
            output.WriteLine($"{deg}°: {mesh.Bases.Count} bases, {band} band elements ({bandFilm} on film), R12 = {r:F4} Ω");
            return r;
        }
        double r0 = R(0);
        foreach (double deg in new[] { 30.0, 45.0 })
        {
            double e = Math.Abs(R(deg) - r0) / r0;
            output.WriteLine($"{deg}° against 0°: {e:P3}");
            Assert.True(e < 0.01, $"{deg}°: {e:P3}");
        }
    }

    /// <summary>Gate 1 (20 GHz) — the same film, de-embedded S: the VSWR between each reflection and the 0° line's is at
    /// most 1.02, with |ΔS| beside it. Measured 1.0054 / 1.0045 at 30° and 1.0066 / 1.0044 at 45°, |ΔS| 3.4e-3 and 7.5e-3.</summary>
    [Trait("Category", "Benchmark")]   // three de-embedded solves, 51 s in Debug
    [Fact]
    public void Gate1_TheSParametersOfATurnedFilm_AreTheZeroDegreeFilms()
    {
        const double f = 20e9;
        Complex[] S(double deg)
        {
            var (problem, ports) = FilmLine(deg, 20, 40);
            var run = new PlanarKernel().Solve(problem, Band(), ports, [f]);
            var s = run.Data["S"].ComplexValues;
            output.WriteLine($"{deg}°: N {run.MeshReport.UnknownCount}, S11 {s[0]:F5} S21 {s[2]:F5} S22 {s[3]:F5}");
            return [s[0], s[1], s[2], s[3]];
        }
        var s0 = S(0);
        foreach (double deg in new[] { 30.0, 45.0 })
        {
            var s = S(deg);
            double v11 = RfHelpers.VswrFromGamma(s0[0], s[0]), v22 = RfHelpers.VswrFromGamma(s0[3], s[3]);
            double d = Enumerable.Range(0, 4).Max(k => (s[k] - s0[k]).Magnitude);
            output.WriteLine($"{deg}° against 0°: VSWR S11 {v11:F4}, S22 {v22:F4}; max |ΔS| {d:E3}");
            Assert.True(v11 <= 1.02 && v22 <= 1.02, $"{deg}°: VSWR {v11:F4} / {v22:F4}");
        }
    }

    /// <summary>Gate 2 — a film across a 45° line wide enough for a stack of several rows: every band element is wholly
    /// film or wholly metal, and without R-bst4-1's split and constraints some element straddles the boundary.</summary>
    [Fact]
    public void Gate2_AFilmBoundaryAcrossAStack_SplitsIt()
    {
        var (problem, _) = FilmLine(45, 72, 60);
        string? Straddle()
        {
            var mesh = SurfaceMesher.Mesh(problem, Band(), PlanarEdgeReference.LocalConductorWidth).Mesh;
            Assert.Contains(mesh.Cells, c => c.IsBand && c.Shape!.Kind == PlanarElementKind.RotatedRectangle);
            output.WriteLine($"{mesh.Cells.Count(c => c.IsBand)} band elements, {mesh.Cells.Count(c => c.IsBand && c.Film >= 0)} on film");
            return PlanarBandMesh.Validate(mesh);
        }
        Assert.Null(Straddle());
        PlanarBandMesher.FilmOutlinesIgnoredForTest = true;
        try
        {
            string? why = Straddle();
            output.WriteLine("without the split: " + why);
            Assert.NotNull(why);
            Assert.Contains("straddles", why);
        }
        finally { PlanarBandMesher.FilmOutlinesIgnoredForTest = false; }
    }

    /// <summary>Gate 4 — a Manhattan layout with a film, on one level and on two: the band leaves it alone, so its mesh is
    /// the staircase's bit for bit.</summary>
    [Fact]
    public void Gate4_AManhattanFilmLayout_MeshesAsTheStaircaseDoes()
    {
        PlanarConductorLayer Level(string name, double y, double z) =>
            new(name, [PlanarLineFixtures.Rect(0, y - 10e-6, 240e-6, y + 10e-6)], 4.1e7, 1e-6, z)
            {
                Films = [new PlanarFilmRegion("Resistor", [PlanarLineFixtures.Rect(100e-6, y - 10e-6, 140e-6, y + 10e-6)], Rs)],
            };
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(3e-6, new EmMaterial(6.8, 0.001))],
            Termination.Air);
        var one = new PlanarProblem([Level("Metal1", 0, 100e-6)], GroundedSlab.GaAsStarter, 20e9);
        var two = new PlanarProblem([Level("Metal1", 0, 100e-6), Level("Metal2", 60e-6, 103e-6)], GroundedSlab.GaAsStarter,
                                    20e9, null, stack);
        foreach (var p in new[] { one, two })
        {
            var a = SurfaceMesher.Mesh(p, Band(), PlanarEdgeReference.LocalConductorWidth).Mesh;
            var b = SurfaceMesher.Mesh(p, new PlanarMeshSettings(), PlanarEdgeReference.LocalConductorWidth).Mesh;
            Assert.Equal(b.Cells, a.Cells);
            Assert.Equal(b.Bases, a.Bases);
            output.WriteLine($"{p.Layers.Count} level(s): {a.Cells.Count} cells, {a.Bases.Count} bases, identical");
        }
    }
}

// Thick metal: current on both faces of a level and on its side walls. References in testdata/thick-metal; findings in
// src/Engine/Mom/RESOLVED.md, "Thick metal, Part B".

using System.Globalization;
using System.Numerics;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class PlanarThickMetalTests(ITestOutputHelper output)
{
    private const double U = 1e-6;

    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1)
        => new([new(x0 * U, y0 * U), new(x1 * U, y0 * U), new(x1 * U, y1 * U), new(x0 * U, y1 * U)]);

    public static TheoryData<string> Fixtures => new() { "FR-4", "GaAs" };

    /// <summary>The line the calibration reads its loss from, against the committed references. A sheet on the same cells is further off.</summary>
    [Theory, MemberData(nameof(Fixtures))]
    public void LineLoss_MatchesTheVolumeReference(string name)
    {
        double[] v = [.. File.ReadLines(Reference()).First(l => l.StartsWith(name + " ", StringComparison.Ordinal))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(s => double.Parse(s, CultureInfo.InvariantCulture))];
        double w = v[0] * U, h = v[1] * U, t = v[2] * U, f = 10e9;
        var slab = new GroundedSlab(h, new EmMaterial(v[3], 0));
        double R(PlanarThickFaces? faces)
        {
            var problem = new PlanarProblem([new PlanarConductorLayer("Metal", [Rect(0, -v[0] / 2, 4 * v[0], v[0] / 2)], v[4], t) { Faces = faces }], slab, f);
            var mesh = SurfaceMesher.Mesh(problem, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, EdgeMesh: false, EdgeCells: 1)).Mesh;
            var port = PlanarPorts.ResolveAll(mesh, [new PlanarPort(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50)])[0] with
            {
                TransverseLines = [0, 2 * t, w / 2, w - 2 * t, w],
            };
            double guided = EmConstants.C0 / (f * Math.Sqrt(0.6 * v[3]));
            int k = PlanarCalibration.EndRunCellsFor(port, slab);
            var a = PlanarCalibration.BuildLine(port, 0.1 * guided, k, layerName: "Metal");
            var b = PlanarCalibration.BuildLine(port, a.LengthM + 0.1 * guided, k, layerName: "Metal");
            var loss = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
            if (faces is null)
                return PlanarQuasiStaticLine.Extract(a, b, slab, loss).Conductor!.ImpedancePerMetreAt(2 * Math.PI * f).Real;
            var thick = PlanarThickProblem.For(problem); var levels = PlanarLevels.From(problem); var stack = LayerStack.FromGroundedSlab(slab);
            PlanarThickFill Fill(PlanarStandard s) => new(PlanarThickMesh.Build(thick, s.Mesh, levels)!, stack, loss);
            return new PlanarThickLine(a, b, Fill(a), Fill(b), stack).Extract(stack, loss, null, h).Conductor!.ImpedancePerMetreAt(2 * Math.PI * f).Real;
        }

        double got = R(new PlanarThickFaces(0, t)), sheet = R(null);
        output.WriteLine($"{name}: thick {got:F3}, sheet {sheet:F3}, volume {v[5]}, cross-section kernel {v[6]} ohm/m");
        Assert.InRange(got / v[5], 1 - v[7], 1 + v[7]);
        Assert.InRange(got / v[6], 0.88, 1.05);
        Assert.True(sheet < v[5] && Math.Abs(got - v[5]) < v[5] - sheet, $"the sheet reads {sheet:F2}");
    }

    // Two 45-degree bends on GaAs, meshed as the application meshes: a band beside the slanted sides, a local grid elsewhere.
    private static readonly PlanarMeshSettings AppMesh = new(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 1, EdgeMesh: true, EdgeCells: 1)
    {
        LocalGrid = true, BoundaryCells = PlanarBoundaryCells.Band, StackedRegions = true, TwoLevelBand = true, PostSheet = PlanarPostSheet.Lower,
    };

    private static PlanarProblem Jog(PlanarThickFaces? faces, LayerStack? stack = null) => new(
        [new PlanarConductorLayer("Metal", [new([new(0, -5 * U), new(52.07 * U, -5 * U), new(82.07 * U, 25 * U), new(130 * U, 25 * U),
                                                 new(130 * U, 35 * U), new(77.93 * U, 35 * U), new(47.93 * U, 5 * U), new(0, 5 * U)])], 4.1e7, 3 * U) { Faces = faces }],
        new GroundedSlab(100 * U, new EmMaterial(12.9, 0)), 10e9, null, stack);

    // the same line with a film 0.1 µm thick on its top face
    private static readonly LayerStack UnderAFilm = new(Termination.Pec,
        [new MediumLayer(103 * U, new EmMaterial(12.9, 0)), new MediumLayer(0.1 * U, new EmMaterial(6.9, 0))], Termination.Air);

    private static readonly PlanarPort[] JogPorts =
        [new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50), new(2, new EmPoint(130 * U, 30 * U), PlanarPortSide.MaxX, 50)];

    private static (PlanarSolveContext Context, PlanarProblem Problem) Context(PlanarProblem p, PlanarFillSettings st, PlanarPort[]? ports = null, int across = 1)
    {
        var mesh = SurfaceMesher.Mesh(p, AppMesh with { MinCellsAcrossConductor = across }).Mesh;
        return (new PlanarSolveContext(mesh, PlanarPorts.ResolveAll(mesh, ports ?? JogPorts), st with { EdgePortReturn = PlanarEdgePortReturn.Ground },
                                       PlanarLevels.From(p), p.Slab.HeightM, PlanarThickProblem.For(p)), p);
    }

    /// <summary>
    /// The charge of a current that closes on itself cancels only if every pair of surfaces has one potential wherever it is
    /// used, to the last digits: the error in the inductance grows as 1/f². On a mesh with a band and refinement steps, as a
    /// sheet too, and with a film's images on the metal.
    /// </summary>
    [Theory]
    [InlineData(true, false)] [InlineData(true, true)] [InlineData(false, false)] [InlineData(false, true)]
    public void Inductance_HoldsDownToLowFrequency(bool thick, bool film)
    {
        var p = Jog(thick ? new PlanarThickFaces(0, 3 * U) : null, film ? UnderAFilm : null);
        var (ctx, _) = Context(p, PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(p) });
        double L(double f)
        {
            var y = ctx.SolveAt(PlanarFrequencyKernel.Fit(p, f), f).Y;
            return (-1 / y[1, 0]).Imaginary / (2 * Math.PI * f);
        }
        double low = L(50e6), high = L(1e9);
        output.WriteLine($"L {low * 1e9:F5} nH at 50 MHz, {high * 1e9:F5} at 1 GHz");
        Assert.InRange(low / high, 0.99, 1.03);
    }

    /// <summary>
    /// A capacitor's plates in thick metal, a tenth of a micron apart: their capacitance is a hundredth part of either plate's own
    /// potential, so the faces and the walls must all take the film's reflections to that accuracy, at every height of a wall.
    /// </summary>
    [Fact]
    public void ACapacitorInThickMetal_IsItsPlateCapacitance()
    {
        const double f = 2e9;
        var stack = new LayerStack(Termination.Pec, [new MediumLayer(50 * U, new EmMaterial(12.9, 0)), new MediumLayer(1.3 * U, EmMaterial.Air),
                                                     new MediumLayer(0.1 * U, new EmMaterial(6.9, 0))], Termination.Air);
        var p = new PlanarProblem([new PlanarConductorLayer("M1", [Rect(0, -5, 40, 5), Rect(40, -10, 60, 10)], 4.1e7, 1.3 * U, 51.3 * U) { Faces = new PlanarThickFaces(1.3 * U, 0) },
                                   new PlanarConductorLayer("M2", [Rect(40, -10, 60, 10), Rect(60, -5, 100, 5)], 4.1e7, 2 * U, 51.4 * U) { Faces = new PlanarThickFaces(0, 2 * U) }],
                                  new GroundedSlab(51.3 * U, new EmMaterial(12.9, 0)), 10e9, null, stack);
        PlanarPort[] ports = [new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50, 0), new(2, new EmPoint(100 * U, 0), PlanarPortSide.MaxX, 50, 1)];
        double C(int across)
        {
            var (ctx, _) = Context(p, PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(p) }, ports, across);
            return -1 / (2 * Math.PI * f * (-1 / ctx.SolveAt(PlanarFrequencyKernel.Fit(p, f), f).Y[1, 0]).Imaginary);
        }
        double one = C(1), three = C(3), plates = EmConstants.Eps0 * 6.9 * 400e-12 / (0.1 * U);
        output.WriteLine($"{one * 1e15:F2} and {three * 1e15:F2} fF, plates {plates * 1e15:F2} fF");
        Assert.InRange(one / plates, 0.99, 1.06);
        Assert.InRange(three / one, 0.995, 1.005);
    }

    /// <summary>What the ports lose more than the lossless run is what the faces and the walls dissipate.</summary>
    [Fact]
    public void PortLoss_IsTheFacesAndTheWalls()
    {
        const double f = 10e9;
        var p = Jog(new PlanarThickFaces(0, 3 * U));
        var kernel = PlanarFrequencyKernel.Fit(p, f);
        double PortPower(PlanarFillSettings st, out PlanarConductorPower? metal)
        {
            var (ctx, _) = Context(p, st);
            var s = ctx.SolveAt(kernel, f);
            metal = st.ConductorLoss is null ? null : ctx.ThickPowerOf(s.Currents[0], f);
            return 0.5 * s.Y[0, 0].Real;
        }
        double port = PortPower(PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(p) }, out var m);
        double radiated = PortPower(PlanarFillSettings.Default, out _);
        output.WriteLine($"port {port:E5} W, metal {m!.TotalW:E5} (walls {m.WallsW:E3}), lossless {radiated:E3}");
        Assert.InRange(m.TotalW / (port - radiated), 0.99, 1.01);
        Assert.InRange(m.WallsW / m.TotalW, 0.1, 0.6);
    }

    /// <summary>A line shorted by a via to ground loses about what the sheet does. The via's field pushes the current on the side walls
    /// as it pushes the faces'; on the faces alone it drives a current round the metal, and the line read half as much loss again.</summary>
    [Fact]
    public void AViaToGround_DrivesNoCurrentRoundTheMetal()
    {
        const double f = 20e9;
        double R(PlanarThickFaces? faces)
        {
            var via = new PlanarVia(-1, 0, [Rect(-20, -5, -10, 5)], 4.1e7);
            var p = new PlanarProblem([new PlanarConductorLayer("Metal", [Rect(-100, -10, 0, 10)], 4.1e7, 3 * U) { Faces = faces }],
                                      new GroundedSlab(50 * U, new EmMaterial(12.9, 0)), f, Vias: [via]);
            var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(p) };
            var (ctx, _) = Context(p, st, [new(1, new EmPoint(-100 * U, 0), PlanarPortSide.MinX, 50)]);
            return (1 / ctx.SolveAt(PlanarFrequencyKernel.Fit(p, f), f).Y[0, 0]).Real;
        }
        double thick = R(new PlanarThickFaces(0, 3 * U)), sheet = R(null);
        output.WriteLine($"thick {thick:F4}, sheet {sheet:F4} ohm");
        Assert.InRange(thick / sheet, 0.9, 1.35);
    }

    [Fact]
    public void WhatItCannotCarry_IsRefused_NeverSolvedAsASheet()
    {
        var p = Jog(new PlanarThickFaces(0, 3 * U));
        var aim = PlanarSolveSettings.Default with { Fill = PlanarFillSettings.Default with { Aim = PlanarAimSettings.Default } };
        var mesh = SurfaceMesher.Mesh(p, AppMesh).Mesh;
        Assert.Throws<PlanarThickMetalRefusedException>(() => PlanarSolve.Run(p, mesh, PlanarPorts.ResolveAll(mesh, JogPorts), [1e9], aim));

        // two thick levels with no room between them
        var two = p with { Layers = [p.Layers[0] with { ZM = 100 * U }, p.Layers[0] with { Name = "Upper", ZM = 102 * U }] };
        Assert.Throws<PlanarThickMetalRefusedException>(() => PlanarThickProblem.For(two));

        // cells cut by the outline
        var cut = SurfaceMesher.Mesh(p, AppMesh with { BoundaryCells = PlanarBoundaryCells.Conformal, LocalGrid = false });
        Assert.Equal(PlanarBudgetVerdict.Refused, cut.Verdict);
    }

    /// <summary>The report counts what is solved, faces and walls, so the memory check and the budget are about the real matrix.</summary>
    [Fact]
    public void TheMeshReport_CountsFacesAndWalls()
    {
        var thick = SurfaceMesher.Mesh(Jog(new PlanarThickFaces(0, 3 * U)), AppMesh);
        Assert.True(thick.UnknownCount > 2 * thick.Mesh.Bases.Count);
        Assert.Contains(thick.Notes, n => n.Contains("on both faces and the side walls", StringComparison.Ordinal));
    }

    /// <summary>A port's reference plane is one cell in from the metal's end, so that cell stays the sheet's, not thick metal's wide one.</summary>
    [Fact]
    public void ThePortsEndCell_IsAsFineAsTheSheets()
    {
        PlanarMeshReport Mesh(PlanarThickFaces? faces) => SurfaceMesher.Mesh(Jog(faces), AppMesh, ports: JogPorts);
        double Plane(PlanarMeshReport r) => PlanarPorts.ResolveAll(r.Mesh, JogPorts)[0].ReferencePlaneM;
        var thick = Mesh(new PlanarThickFaces(0, 3 * U));
        Assert.Equal(Plane(Mesh(null)), Plane(thick), 9);
        Assert.True(thick.Mesh.GridY[1] - thick.Mesh.GridY[0] > 2 * Plane(thick));       // the sides keep the wide one
    }

    /// <summary>
    /// Two lines whose gap the mesh closed: no two walls stand in one place, and no wall joins one line to the other. Coincident walls
    /// short the lines at every frequency, which took a round coil's inductance to a fifth.
    /// </summary>
    [Fact]
    public void LinesTheMeshDrewTouching_StayApart()
    {
        var faces = new PlanarThickFaces(0, 2 * U);
        var p = new PlanarProblem([new PlanarConductorLayer("Metal", [Rect(0, 0, 60, 10), Rect(20, 10, 80, 20)], 4.1e7, 2 * U) { Faces = faces }],
                                  new GroundedSlab(100 * U, new EmMaterial(12.9, 0)), 10e9);
        var mesh = SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 1, EdgeMesh: false)).Mesh;
        bool Low(int cell) => mesh.Cells[cell].YMax < 10.001 * U;
        mesh = mesh with { Bases = [.. mesh.Bases.Where(b => Low(b.CellA) == Low(b.CellB))] };          // as two conductors mesh
        var t = PlanarThickMesh.Build(PlanarThickProblem.For(p), mesh, PlanarLevels.From(p))!;
        Assert.Equal(40, t.TouchingM / U, 3);
        Assert.DoesNotContain(t.Panels, w => Math.Abs(w.Start.Y - 10 * U) < 1e-12 && Math.Abs(w.End.Y - 10 * U) < 1e-12
                                             && Math.Min(w.Start.X, w.End.X) > 19.9 * U && Math.Max(w.Start.X, w.End.X) < 60.1 * U);
        Assert.All(t.WallUnknowns, w => Assert.Equal(Low(t.Panels[w.PanelA].Cell), Low(t.Panels[w.PanelB].Cell)));
    }

    /// <summary>A bridge lifted by less than its metal is thick stands beside the metal it is joined to: its post runs to its top face,
    /// and every vertical basis still joins one level to the next. The same heights without that arrangement are refused.</summary>
    [Fact]
    public void ABridgeLiftedLessThanItsThickness_IsThickMetalToo()
    {
        PlanarProblem Lifted(bool beside)
        {
            var stack = new LayerStack(Termination.Pec, [new MediumLayer(100 * U, new EmMaterial(12.9, 0)), new MediumLayer(1 * U, new EmMaterial(1, 0))], Termination.Air);
            return new PlanarProblem(
                [new PlanarConductorLayer("M2", [Rect(0, 0, 30, 10), Rect(70, 0, 100, 10)], 4.1e7, 2 * U, 100 * U) { Faces = new(0, 2 * U) },
                 new PlanarConductorLayer("M2 (bridge)", [Rect(20, 0, 80, 10)], 4.1e7, 2 * U, 101 * U) { Faces = new(0, 2 * U, beside) }],
                new GroundedSlab(100 * U, new EmMaterial(12.9, 0)), 10e9, null, stack,
                [new PlanarVia(0, 1, [Rect(20, 0, 30, 10), Rect(70, 0, 80, 10)], 4.1e7)]);
        }
        var p = Lifted(true);
        var mesh = SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, MinCellsAcrossConductor: 1, EdgeMesh: false)).Mesh;
        var t = PlanarThickMesh.Build(PlanarThickProblem.For(p), mesh, PlanarLevels.From(p))!;
        var posts = t.Faces.Bases.Where(b => b.Direction == PlanarBasisDirection.Z).ToList();
        Assert.NotEmpty(posts);
        Assert.All(posts, b => Assert.Equal(b.LayerIndex + 1, t.Faces.Cells[b.CellB].LayerIndex));
        Assert.All(posts, b => Assert.Equal(103, t.Levels.Of(t.Faces.Cells[b.CellB].LayerIndex) / U, 6));
        Assert.Throws<PlanarThickMetalRefusedException>(() => PlanarThickProblem.For(Lifted(false)));
    }

    /// <summary>A plate over a thin film is solved at the default settings: the mesh shortens its cells for the film, and says so.</summary>
    [Fact]
    public void LevelsAFilmApart_AreMeshedFinelyEnoughByThemselves()
    {
        var stack = new LayerStack(Termination.Pec, [new MediumLayer(100 * U, new EmMaterial(12.9, 0)), new MediumLayer(0.1 * U, new EmMaterial(6.9, 0))], Termination.Air);
        var p = new PlanarProblem([new PlanarConductorLayer("M1", [Rect(0, 0, 200, 200)], 4.1e7, 1 * U, 100 * U), new PlanarConductorLayer("M2", [Rect(0, 0, 200, 200)], 4.1e7, 1 * U, 100.1 * U)],
                                  new GroundedSlab(100 * U, new EmMaterial(12.9, 0)), 10e9, null, stack);
        PlanarMeshReport Mesh(bool local) => SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, EdgeMesh: false, MinCellsAcrossConductor: 1) { LocalGrid = local });
        var got = Mesh(true);
        Assert.True(PlanarSolve.LevelSeparationVerdict(p, got.Mesh).Ok);
        Assert.Contains(got.Notes, n => n.StartsWith("Cells per wavelength raised from 20 to", StringComparison.Ordinal));
        Assert.False(PlanarSolve.LevelSeparationVerdict(p, Mesh(false).Mesh).Ok);
    }

    private static string Reference()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string f = Path.Combine(d.FullName, "testdata", "thick-metal", "line-loss.txt");
            if (File.Exists(f)) return f;
        }
        throw new FileNotFoundException("testdata/thick-metal/line-loss.txt");
    }
}

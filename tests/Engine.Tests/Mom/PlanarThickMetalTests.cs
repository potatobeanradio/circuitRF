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

    /// <summary>The line the calibration reads its loss from, against the committed references. A sheet on the same cells is 9 and 20 % low.</summary>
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
        Assert.True(sheet < v[5] && Math.Abs(got - v[5]) < 0.5 * (v[5] - sheet), $"the sheet reads {sheet:F2}");
    }

    // Two 45-degree bends on GaAs, meshed as the application meshes: a band beside the slanted sides, a local grid elsewhere.
    private static readonly PlanarMeshSettings AppMesh = new(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 1, EdgeMesh: true, EdgeCells: 1)
    {
        LocalGrid = true, BoundaryCells = PlanarBoundaryCells.Band, StackedRegions = true, TwoLevelBand = true, PostSheet = PlanarPostSheet.Lower,
    };

    private static PlanarProblem Jog(PlanarThickFaces? faces) => new(
        [new PlanarConductorLayer("Metal", [new([new(0, -5 * U), new(52.07 * U, -5 * U), new(82.07 * U, 25 * U), new(130 * U, 25 * U),
                                                 new(130 * U, 35 * U), new(77.93 * U, 35 * U), new(47.93 * U, 5 * U), new(0, 5 * U)])], 4.1e7, 3 * U) { Faces = faces }],
        new GroundedSlab(100 * U, new EmMaterial(12.9, 0)), 10e9);

    private static readonly PlanarPort[] JogPorts =
        [new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50), new(2, new EmPoint(130 * U, 30 * U), PlanarPortSide.MaxX, 50)];

    private static (PlanarSolveContext Context, PlanarProblem Problem) Context(PlanarProblem p, PlanarFillSettings st)
    {
        var mesh = SurfaceMesher.Mesh(p, AppMesh).Mesh;
        return (new PlanarSolveContext(mesh, PlanarPorts.ResolveAll(mesh, JogPorts), st with { EdgePortReturn = PlanarEdgePortReturn.Ground },
                                       PlanarLevels.From(p), p.Slab.HeightM, PlanarThickProblem.For(p)), p);
    }

    /// <summary>
    /// The charge of a current that closes on itself cancels only if every pair of surfaces has one potential wherever it is
    /// used, to the last digits: the error in the inductance grows as 1/f². On a mesh with a band and refinement steps.
    /// </summary>
    [Fact]
    public void Inductance_HoldsDownToLowFrequency()
    {
        var p = Jog(new PlanarThickFaces(0, 3 * U));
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

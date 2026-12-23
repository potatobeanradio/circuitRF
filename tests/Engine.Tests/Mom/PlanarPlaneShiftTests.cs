// brief-em-port-plane-shift — a calibrated edge port's reference plane moved into its line.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using RfCore;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class PlanarPlaneShiftTests(ITestOutputHelper output)
{
    private static readonly PlanarMeshSettings Mesh = new(Auto: false, CellsPerWavelength: 20);

    private PlanarKernelResult Solve(PlanarProblem p, IReadOnlyList<PlanarPort> ports, params double[] f)
    {
        var clock = Stopwatch.StartNew();
        var r = new PlanarKernel().Solve(p, Mesh, ports, f);
        output.WriteLine($"{r.MeshReport.UnknownCount} unknowns, {clock.Elapsed.TotalSeconds:0.0} s");
        return r;
    }

    private static PlanarPort Shifted(PlanarPort p, double m) => p with { PlaneShiftM = m };

    /// <summary>Worst |ΔS| over every entry and worst VSWR between the two reflections at any port, point by point.</summary>
    private (double DeltaS, double Vswr) Compare(PlanarKernelResult a, PlanarKernelResult b)
    {
        double ds = 0, v = 1;
        for (int k = 0; k < a.Solve.Points.Count; k++)
        {
            var (x, y) = (a.Solve.Points[k].S, b.Solve.Points[k].S);
            double d = 0, w = 1;
            for (int i = 0; i < x.RowCount; i++)
            {
                w = Math.Max(w, RfHelpers.VswrFromGamma(x[i, i], y[i, i]));
                for (int j = 0; j < x.ColCount; j++) d = Math.Max(d, (x[i, j] - y[i, j]).Magnitude);
            }
            output.WriteLine($"{a.Solve.Points[k].FrequencyHz / 1e9:0.##} GHz: |dS| {d:E2}, VSWR {w:0.00000}");
            (ds, v) = (Math.Max(ds, d), Math.Max(v, w));
        }
        return (ds, v);
    }

    /// <summary>Gate 2 — a 20 mm line with port 1's plane 8 mm in is the 12 mm line, on both calibration paths and at 0 Hz.</summary>
    [Fact]
    public void AShiftedLine_IsTheShorterLine()
    {
        double[] f = [0, 1e9, 6e9];
        var longer = PlanarLineFixtures.Fr4Line(20e-3, 6e9);
        var shorter = PlanarLineFixtures.Fr4Line(12e-3, 6e9);
        var ends = PlanarLineFixtures.EndPorts(longer);
        var moved = Solve(longer, [Shifted(ends[0], 8e-3), ends[1]], f);
        var (ds, vswr) = Compare(moved, Solve(shorter, PlanarLineFixtures.EndPorts(shorter), f));
        Assert.True(ds < 1e-2, $"|dS| {ds}");
        Assert.True(vswr < 1.02, $"VSWR {vswr}");
        Assert.Contains(moved.Findings, n => n.Text.StartsWith("Port 1's reference plane is 8 mm into its line", StringComparison.Ordinal));
        Assert.Empty(moved.Solve.PlaneShiftWarnings);
    }

    /// <summary>Gate 3 — a coupled pair calibrated as one group: moved together it is the shorter pair, moved apart it is refused.</summary>
    [Fact]
    public void ACoupledPair_MovesTogether_OrIsRefused()
    {
        var (longer, ports) = Pair(16e-3);
        var (shorter, shortPorts) = Pair(11e-3);
        var moved = Solve(longer, [.. ports.Select(p => p.Number is 1 or 3 ? Shifted(p, 5e-3) : p)], 5e9);
        Assert.Contains(moved.Findings, n => n.Text.Contains("group", StringComparison.OrdinalIgnoreCase));
        var (ds, vswr) = Compare(moved, Solve(shorter, shortPorts, 5e9));
        Assert.True(ds < 1.5e-2, $"|dS| {ds}");
        Assert.True(vswr < 1.05, $"VSWR {vswr}");

        var apart = Assert.Throws<PlanarPlaneShiftRefusedException>(() => Solve(longer, [Shifted(ports[0], 5e-3), .. ports.Skip(1)], 5e9));
        output.WriteLine(apart.Message);
        Assert.Contains("port 1 is moved 5 mm and port 3 is not moved", apart.Message);
    }

    /// <summary>The panel, `check` and `--dry-run` ask <see cref="PlanarPlaneShift.Check"/> of the artwork: it names an unequal pair
    /// itself, and says nothing of a pair past the 4 mm clearance or with ends that are not level.</summary>
    [Theory]
    [InlineData(0.4e-3, 0, true)]
    [InlineData(4.5e-3, 0, false)]
    [InlineData(0.4e-3, 1e-3, false)]
    public void AnUnequalPair_IsRefusedFromTheArtwork(double gap, double step, bool refused)
    {
        var (problem, ports) = Pair(16e-3, gap, step);
        string? why = PlanarPlaneShift.Check(problem, [Shifted(ports[0], 5e-3), .. ports.Skip(1)]).Refusal;
        if (refused) Assert.Contains("Ports 1, 3 are calibrated together", why);
        else Assert.Null(why);
        Assert.Null(PlanarPlaneShift.Check(problem, [.. ports.Select(p => p.Number is 1 or 3 ? Shifted(p, 5e-3) : p)]).Refusal);
    }

    private static (PlanarProblem, PlanarPort[]) Pair(double length, double gap = 0.4e-3, double step = 0)
    {
        const double w = 1e-3;
        var slab = new GroundedSlab(0.8e-3, new EmMaterial(4.4, 0.02));
        var ports = new List<PlanarPort>();
        var lines = new List<PlanarPolygon>();
        foreach (double y in new[] { 0, w + gap })
        {
            double x = y > 0 ? step : 0;
            lines.Add(PlanarLineFixtures.Rect(x, y, length, y + w));
            ports.Add(new PlanarPort(ports.Count + 1, new EmPoint(x, y + w / 2), PlanarPortSide.MinX, 50));
            ports.Add(new PlanarPort(ports.Count + 1, new EmPoint(length, y + w / 2), PlanarPortSide.MaxX, 50));
        }
        return (PlanarLineFixtures.Problem(slab, 5e9, [.. lines]), [.. ports]);
    }

    /// <summary>Gate 4 — every port that has no measured line, a negative shift, and a plane past the metal's end, before any mesh.</summary>
    [Fact]
    public void WhatCannotBeMoved_IsRefusedByName()
    {
        var line = PlanarLineFixtures.Fr4Line(20e-3, 6e9);
        var port = Shifted(PlanarLineFixtures.EndPorts(line)[0], 2e-3);
        string? Why(PlanarPort p, bool deembed = true) => PlanarPlaneShift.Check(line, [p], deembed).Refusal;

        Assert.Null(Why(port));
        foreach (var (p, deembed) in new[]
                 {
                     (port with { Kind = PlanarPortKind.Internal }, true), (port with { Kind = PlanarPortKind.InternalDeltaGap }, true),
                     (port with { Uncalibrated = true }, true), (port, false),
                 })
        {
            Assert.StartsWith("Port 1's reference plane is moved 2 mm into its line", Why(p, deembed));
            Assert.Contains("Clear port 1's De-embed distance", Why(p, deembed));
        }
        Assert.EndsWith(PlanarPlaneShift.InwardOnly, Why(Shifted(port, -1e-3)));
        Assert.Contains("ends 20 mm in", Why(Shifted(port, 21e-3)));
        Assert.Throws<PlanarPlaneShiftRefusedException>(() => new PlanarKernel().Solve(line, Mesh, [Shifted(port, 21e-3)], [1e9]));
    }

    /// <summary>D3 and gate 5's geometry — what each drawing between the edge and the plane is told, and where it changes.</summary>
    [Theory]
    [InlineData("line", 9, null)]
    [InlineData("step", 9, "changes 5 mm in")]
    [InlineData("bend", 9, "changes 5 mm in")]
    [InlineData("tee", 9, "changes 5 mm in")]
    [InlineData("neighbour", 9, "of the line 5 mm in")]
    [InlineData("pair", 9, null)]
    [InlineData("patch", 5, null)]
    [InlineData("patch", 8, "of the line 5 mm in|over the last 3 mm")]
    public void WhatLiesBeforeThePlane_IsSaidWithItsDistance(string shape, double shiftMm, string? expected)
    {
        const double mm = 1e-3;
        static PlanarPolygon Poly(params (double X, double Y)[] v) => new([.. v.Select(p => new EmPoint(p.X * mm, p.Y * mm))]);
        PlanarPolygon[] metal = shape switch
        {
            "step"      => [Poly((0, -1), (5, -1), (5, -2), (20, -2), (20, 2), (5, 2), (5, 1), (0, 1))],
            "bend"      => [Poly((0, -1), (7, -1), (7, 20), (5, 20), (5, 1), (0, 1))],
            "tee"       => [Poly((0, -1), (20, -1), (20, 1), (0, 1)), Poly((5, 1), (7, 1), (7, 10), (5, 10))],
            "neighbour" => [Poly((0, -1), (20, -1), (20, 1), (0, 1)), Poly((5, 1.5), (20, 1.5), (20, 4), (5, 4))],
            "pair"      => [Poly((0, -1), (20, -1), (20, 1), (0, 1)), Poly((0, 1.5), (20, 1.5), (20, 4), (0, 4))],
            // Inset-fed: the feed meets the patch's edge at 5 mm and runs 3 mm into it between two notches.
            "patch"     => [Poly((0, -1), (8, -1), (8, -2), (5, -2), (5, -15), (30, -15), (30, 15), (5, 15), (5, 2), (8, 2), (8, 1), (0, 1))],
            _           => [Poly((0, -1), (20, -1), (20, 1), (0, 1))],
        };
        var problem = PlanarLineFixtures.Problem(GroundedSlab.Fr4Starter, 6e9, metal);
        var port = new PlanarPort(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50) { PlaneShiftM = shiftMm * mm };
        var check = PlanarPlaneShift.Check(problem, [port]);
        foreach (var n in check.Findings) output.WriteLine(n.Text);
        Assert.Null(check.Refusal);
        if (expected is null) { Assert.Empty(check.Warnings); return; }
        string said = Assert.Single(check.Warnings);
        foreach (string part in expected.Split('|')) Assert.Contains(part, said);
    }
}

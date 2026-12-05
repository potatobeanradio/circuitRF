// LVP-1 — an internal port between metal on two adjacent levels: the gap in the via joining them.
//
// The structure is testdata/em-lvp/level-port's, built by hand: a line on the lower level runs into a pad, the same pad
// sits over it on the upper level and a line leaves from it. Ports 1 and 2 are Uncalibrated edge ports at the two ends
// (nothing is de-embedded, so a point is one fill and one factorisation), port 3 is between the pads.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class LevelPortTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _out = output;

    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => PlanarLineFixtures.Rect(x0, y0, x1, y1);

    /// <summary>Ground, 100 µm εᵣ 3, M1, 200 µm εᵣ 3, M2. Lines 1 mm × 200 µm, pads 300 µm square, overlapping.</summary>
    private static PlanarProblem Fixture(bool drawnVia)
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(3.0, 0)), new MediumLayer(200e-6, new EmMaterial(3.0, 0))],
            Termination.Air);
        var m1 = new PlanarConductorLayer("M1", [Rect(0, -100e-6, 1000e-6, 100e-6), Rect(1000e-6, -150e-6, 1300e-6, 150e-6)],
                                          5.8e7, 5e-6, stack.InterfaceZ[1]);
        var m2 = new PlanarConductorLayer("M2", [Rect(1000e-6, -150e-6, 1300e-6, 150e-6), Rect(1300e-6, -100e-6, 2300e-6, 100e-6)],
                                          5.8e7, 5e-6, stack.TopZ);
        PlanarVia[]? vias = drawnVia ? [new PlanarVia(0, 1, [Rect(1075e-6, -75e-6, 1225e-6, 75e-6)], 5.8e7)] : null;
        return new PlanarProblem([m1, m2], new GroundedSlab(100e-6, new EmMaterial(3.0, 0)), 1e9, null, stack, vias);
    }

    private static PlanarPort Edge(int n, double x, PlanarPortSide side, int level)
        => new(n, new EmPoint(x, 0), side, 50.0, level) { Uncalibrated = true };

    private static PlanarPort Level(int plus, int minus, double? grow = 150e-6)
        => new(3, new EmPoint(1150e-6, 0), PlanarPortSide.MinX, 50.0, plus,
               Reference: PlanarPortReference.ViaBetweenLevels, Kind: PlanarPortKind.Internal,
               GroundPathWidthM: grow, NegativeLayerIndex: minus);

    private static PlanarPort[] Ports(int plus = 1, int minus = 0) =>
        [Edge(1, 0, PlanarPortSide.MinX, 0), Edge(2, 2300e-6, PlanarPortSide.MaxX, 1), Level(plus, minus)];

    private static (PlanarMesh Mesh, PlanarProblem Problem) MeshOf(PlanarProblem problem, IReadOnlyList<PlanarPort> ports)
    {
        var grown = PlanarGroundPath.Extend(problem, ports).Problem;
        return (SurfaceMesher.Mesh(grown, PlanarLineFixtures.Coarse, ports: ports).Mesh, grown);
    }

    [Fact]
    [Trait("Category", "Benchmark")]   // a two-level solve: 9-20 s in Debug
    public void APortBetweenLevels_IsTheSeriesPortItsClosedFormSays_WithPlusOnTheLabelsLevel()
    {
        // With ports 1 and 2 in 50 Ω, port 3 drives the two lines in series through their terminations and the plane: it
        // sees 100 Ω, so S33 = 1/3, and with + on M2 (port 2's line) S32 = +2/3 and S31 = −2/3. The polarity is what a
        // termination cannot see; the signs of S31 and S32 are what pin it. Both 0 Hz (the conduction network) and 1 GHz.
        var ports = Ports();
        var (mesh, problem) = MeshOf(Fixture(drawnVia: false), ports);
        var resolved = PlanarPorts.ResolveAll(mesh, ports);
        Assert.Equal(PlanarPortReference.ViaBetweenLevels, resolved[2].Reference);
        Assert.Equal(+1.0, resolved[2].IncidenceSign);
        _out.WriteLine(resolved[2].Describe());

        var run = PlanarSolve.Run(problem, mesh, resolved, [0, 1e9]);
        foreach (var pt in run.Points)
        {
            var s = pt.S;
            _out.WriteLine($"{pt.FrequencyHz / 1e9} GHz  S33 {s[2, 2]}  S31 {s[2, 0]}  S32 {s[2, 1]}");
            Assert.True(Math.Abs(s[2, 2].Magnitude - 1.0 / 3) < 0.01, $"|S33| = {s[2, 2].Magnitude}");
            Assert.True(Math.Abs(s[2, 0].Magnitude - 2.0 / 3) < 0.01, $"|S31| = {s[2, 0].Magnitude}");
            Assert.True(Math.Abs(s[2, 1].Magnitude - 2.0 / 3) < 0.01, $"|S32| = {s[2, 1].Magnitude}");
            Assert.True(s[2, 0].Real < 0 && s[2, 1].Real > 0, $"polarity: S31 = {s[2, 0]}, S32 = {s[2, 1]}");

            double recip = 0;
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) recip = Math.Max(recip, (s[i, j] - s[j, i]).Magnitude);
            Assert.True(recip <= 1e-9, $"reciprocity {recip:e2}");
            double sigma = SigmaMax(s);
            Assert.True(sigma <= 1 + 1e-3, $"σ_max = {sigma}");
        }

        // The same port stated from the other side is the same port with its polarity reversed.
        var flipped = PlanarPorts.Resolve(mesh, Level(plus: 0, minus: 1));
        Assert.Equal(-1.0, flipped.IncidenceSign);
        Assert.Equal(resolved[2].BasisIndices, flipped.BasisIndices);
    }

    /// <summary>The largest singular value of a 3×3 S, by power iteration on SᴴS.</summary>
    private static double SigmaMax(NumFlat.Mat<Complex> s)
    {
        var v = new Complex[] { 1, 0.7, 0.3 };
        double lambda = 0;
        for (int it = 0; it < 500; it++)
        {
            var w = new Complex[3];
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) w[i] += s[i, j] * v[j];
            var u = new Complex[3];
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) u[i] += Complex.Conjugate(s[j, i]) * w[j];
            double n = Math.Sqrt(u.Sum(c => c.Magnitude * c.Magnitude));
            lambda = n;
            for (int i = 0; i < 3; i++) v[i] = u[i] / n;
        }
        return Math.Sqrt(lambda);
    }

    [Fact]
    [Trait("Category", "Benchmark")]   // a two-level solve: 9-20 s in Debug
    public void ShortingThePortBetweenLevels_IsTheDrawnViaTwoPort_ToRoundOff()
    {
        // A port is a gap with a source in it, so a SHORT across it is the via with no gap. On a drawn via the port stands
        // on, one mesh carries both solves, and Γ₃ = −1 must give back the two-port of the same artwork.
        var problem = Fixture(drawnVia: true);
        var three   = Ports();
        Assert.Same(problem, PlanarGroundPath.Extend(problem, three).Problem);   // a drawn via wins: nothing is grown
        var mesh = SurfaceMesher.Mesh(problem, PlanarLineFixtures.Coarse, ports: three).Mesh;

        var sTwo   = PlanarSolve.Run(problem, mesh, PlanarPorts.ResolveAll(mesh, three[..2]), [1e9]).Points[0].S;
        var sThree = PlanarSolve.Run(problem, mesh, PlanarPorts.ResolveAll(mesh, three), [1e9]).Points[0].S;

        var g = new Complex(-1, 0);
        double worst = 0;
        for (int i = 0; i < 2; i++)
            for (int j = 0; j < 2; j++)
            {
                var reduced = sThree[i, j] + sThree[i, 2] * g * sThree[2, j] / (1 - g * sThree[2, 2]);
                worst = Math.Max(worst, (reduced - sTwo[i, j]).Magnitude);
            }
        _out.WriteLine($"worst |ΔS| shorted-port vs via two-port: {worst:e2}; S21 {sTwo[1, 0]}");
        Assert.True(worst < 1e-9, $"worst |ΔS| = {worst:e2}");
    }

    [Fact]
    public void WithNoViaUnderIt_TheRunGrowsOneBetweenTheTwoLevels_AndSaysSo()
    {
        var problem = Fixture(drawnVia: false);
        var (grown, paths, notes) = PlanarGroundPath.Extend(problem, Ports());
        var via = Assert.Single(grown.ViaList);
        Assert.Equal((0, 1), (via.LowerLayerIndex, via.UpperLayerIndex));
        Assert.Equal(150e-6 * 150e-6, via.Polygons[0].Area(), 15);
        Assert.Equal(0, Assert.Single(paths).OtherLayerIndex);
        Assert.Contains("between 'M2' and 'M1'", Assert.Single(notes));
    }

    [Fact]
    public void APortBetweenLevelsIsRefusedByName_OnOneLevel_AndWithNoViaUnderIt()
    {
        var problem = Fixture(drawnVia: false);
        var mesh = SurfaceMesher.Mesh(problem, PlanarLineFixtures.Coarse).Mesh;   // nothing grown

        Assert.False(PlanarPorts.TryResolve(mesh, Level(1, 1), out _, out var same));
        Assert.Contains("both of its terminals name level 1", same);

        Assert.False(PlanarPorts.TryResolve(mesh, Level(1, 0, grow: null), out _, out var none));
        Assert.Contains("nothing in the mesh joins those two levels", none);
    }

    [Fact]
    public void APathToThePlane_ThatWouldPassThroughALowerLevelsMetal_IsFound()
    {
        // R-lvp1-4's question, asked of the footprint: under the pads M1 has metal, beside them it does not.
        var problem = Fixture(drawnVia: false);
        Assert.Equal([0], PlanarGroundPath.LevelsCrossedToGround(problem, Rect(1075e-6, -75e-6, 1225e-6, 75e-6), 1));
        Assert.Empty(PlanarGroundPath.LevelsCrossedToGround(problem, Rect(1800e-6, -75e-6, 1950e-6, 75e-6), 1));
    }

    // ── LVP-2 — levels that are not adjacent ────────────────────────────────────────────────────────────────────

    /// <summary>The same two lines, with a third level between them: ground, 100 µm, M1, 100 µm, M2, 100 µm, M3. M2 carries
    /// a floating 200 µm square well away from the port, so it is an analysis level the port's via has to pass.</summary>
    private static PlanarProblem ThreeLevel(bool drawnChain)
    {
        var e = new EmMaterial(3.0, 0);
        var stack = new LayerStack(Termination.Pec, [new MediumLayer(100e-6, e), new MediumLayer(100e-6, e), new MediumLayer(100e-6, e)],
                                   Termination.Air);
        var m1 = new PlanarConductorLayer("M1", [Rect(0, -100e-6, 1000e-6, 100e-6), Rect(1000e-6, -150e-6, 1300e-6, 150e-6)],
                                          5.8e7, 5e-6, stack.InterfaceZ[1]);
        var m2 = new PlanarConductorLayer("M2", [Rect(1050e-6, 600e-6, 1250e-6, 800e-6)], 5.8e7, 5e-6, stack.InterfaceZ[2]);
        var m3 = new PlanarConductorLayer("M3", [Rect(1000e-6, -150e-6, 1300e-6, 150e-6), Rect(1300e-6, -100e-6, 2300e-6, 100e-6)],
                                          5.8e7, 5e-6, stack.TopZ);
        if (!drawnChain)
            return new PlanarProblem([m1, m2, m3], new GroundedSlab(100e-6, e), 1e9, null, stack);
        // A drawn via M1-M3, as the extractor writes it: one via per gap and the barrel on M2.
        var foot = Rect(1075e-6, -75e-6, 1225e-6, 75e-6);
        m2 = m2 with { Polygons = [.. m2.Polygons, foot] };
        return new PlanarProblem([m1, m2, m3], new GroundedSlab(100e-6, e), 1e9, null, stack,
                                 [new PlanarVia(0, 1, [foot], 5.8e7), new PlanarVia(1, 2, [foot], 5.8e7)]);
    }

    private static PlanarPort[] ThreePorts(int plus = 2, int minus = 0) =>
        [Edge(1, 0, PlanarPortSide.MinX, 0), Edge(2, 2300e-6, PlanarPortSide.MaxX, 2), Level(plus, minus)];

    [Fact]
    public void BetweenLevelsTwoApart_TheRunGrowsAChain_WithTheBarrelOnTheLevelBetween()
    {
        var (grown, paths, notes) = PlanarGroundPath.Extend(ThreeLevel(drawnChain: false), ThreePorts());
        Assert.Equal([(0, 1), (1, 2)], grown.ViaList.Select(v => (v.LowerLayerIndex, v.UpperLayerIndex)));
        Assert.Equal(2, grown.Layers[1].Polygons.Count);       // the floating square and the barrel
        Assert.Equal(0, Assert.Single(paths).OtherLayerIndex);
        Assert.Contains("passing through 'M2'", Assert.Single(notes));

        var mesh = SurfaceMesher.Mesh(grown, PlanarLineFixtures.Coarse, ports: ThreePorts()).Mesh;
        var p = PlanarPorts.Resolve(mesh, ThreePorts()[2]);
        Assert.Equal(+1.0, p.IncidenceSign);
        Assert.All(p.BasisIndices, b => Assert.Equal(1, mesh.Bases[b].LayerIndex));   // the gap is next to M3, the label's level
        var flipped = PlanarPorts.Resolve(mesh, Level(plus: 0, minus: 2));
        Assert.Equal(-1.0, flipped.IncidenceSign);
        Assert.All(flipped.BasisIndices, b => Assert.Equal(0, mesh.Bases[b].LayerIndex));
    }

    [Fact]
    public void BetweenLevelsTwoApart_WithPartOfTheChainMissing_IsRefusedNamingTheGap()
    {
        var problem = ThreeLevel(drawnChain: true);
        problem = problem with { Vias = [problem.ViaList[1]] };     // M2-M3 drawn, M1-M2 not
        var mesh = SurfaceMesher.Mesh(problem, PlanarLineFixtures.Coarse).Mesh;
        Assert.False(PlanarPorts.TryResolve(mesh, Level(2, 0, grow: null), out _, out var why));
        Assert.Contains("nothing in the mesh joins level 0 ('M1') to level 1 ('M2')", why);
    }

    [Fact]
    [Trait("Category", "Benchmark")]   // three-level solves: tens of seconds in Debug
    public void BetweenLevelsTwoApart_IsTheSeriesPort_AndItsShortIsTheDrawnChainVia()
    {
        var ports = ThreePorts();
        var drawn = ThreeLevel(drawnChain: true);
        Assert.Same(drawn, PlanarGroundPath.Extend(drawn, ports).Problem);
        var mesh = SurfaceMesher.Mesh(drawn, PlanarLineFixtures.Coarse, ports: ports).Mesh;
        var sTwo   = PlanarSolve.Run(drawn, mesh, PlanarPorts.ResolveAll(mesh, ports[..2]), [1e9]).Points[0].S;
        var sThree = PlanarSolve.Run(drawn, mesh, PlanarPorts.ResolveAll(mesh, ports), [0, 1e9]).Points;

        foreach (var pt in sThree)
        {
            var s = pt.S;
            _out.WriteLine($"{pt.FrequencyHz / 1e9} GHz  S33 {s[2, 2]}  S31 {s[2, 0]}  S32 {s[2, 1]}");
            Assert.True(Math.Abs(s[2, 2].Magnitude - 1.0 / 3) < 0.01, $"|S33| = {s[2, 2].Magnitude}");
            Assert.True(s[2, 0].Real < 0 && s[2, 1].Real > 0, $"polarity: S31 = {s[2, 0]}, S32 = {s[2, 1]}");
            double recip = 0;
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) recip = Math.Max(recip, (s[i, j] - s[j, i]).Magnitude);
            Assert.True(recip <= 1e-9, $"reciprocity {recip:e2}");
            Assert.True(SigmaMax(s) <= 1 + 1e-3);
        }

        var s3 = sThree[1].S;
        var g = new Complex(-1, 0);
        double worst = 0;
        for (int i = 0; i < 2; i++)
            for (int j = 0; j < 2; j++)
                worst = Math.Max(worst, (s3[i, j] + s3[i, 2] * g * s3[2, j] / (1 - g * s3[2, 2]) - sTwo[i, j]).Magnitude);
        _out.WriteLine($"worst |ΔS| shorted-port vs chain two-port: {worst:e2}; S21 {sTwo[1, 0]}");
        Assert.True(worst < 1e-9, $"worst |ΔS| = {worst:e2}");
    }
}

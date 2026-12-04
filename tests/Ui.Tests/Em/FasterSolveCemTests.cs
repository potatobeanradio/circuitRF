// The dense solve's speed-up switches in the .cem and in the provenance stamp: each is off by default and never written;
// on, it is written, round-trips, adds a hash term, and marks a result made without it stale, naming the solver
// options.

using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Tests.Em;

public class FasterSolveCemTests
{
    private static EmSetup Setup(Action<EmSetup> set)
    {
        var s = new EmSetup { Name = "planar", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar };
        set(s);
        return s;
    }

    [Theory]
    [InlineData("SimdFactor")]
    [InlineData("WallDerivativeTable")]
    [InlineData("ReuseViaWeights")]
    [InlineData("ShareShallowImages")]
    public void Off_IsTheDefault_AndOmitted_AndOn_RoundTrips(string key)
    {
        var prop = typeof(EmSetup).GetProperty(key)!;
        Assert.False((bool)prop.GetValue(new EmSetup())!);
        Assert.DoesNotContain(key, EmSetupPersistence.Serialize(Setup(_ => { })), StringComparison.Ordinal);

        var on = Setup(s => prop.SetValue(s, true));
        string json = EmSetupPersistence.Serialize(on);
        Assert.Contains($"\"{key}\": true", json, StringComparison.Ordinal);
        Assert.True((bool)prop.GetValue(EmSetupPersistence.Deserialize(json))!);
        Assert.True((bool)prop.GetValue(on.Clone())!);
        Assert.Equal(json, EmSetupPersistence.Serialize(EmSetupPersistence.Deserialize(json)));
        Assert.Contains(key, on.PlanarOnlyFieldsSet());
    }

    [Fact]
    public void TheEngineDefaults_AreOff()
    {
        Assert.Equal(PlanarFactorKernel.Scalar, PlanarFillSettings.Default.FactorKernel);
        Assert.False(PlanarFillSettings.Default.TabulateWallDerivative);
        Assert.False(PlanarFillSettings.Default.ReuseViaWeights);
        Assert.False(PlanarFillSettings.Default.ShareShallowImages);
    }

    [Fact]
    public void TheHash_MovesOnlyWhenOn_AndTheStalenessNamesTheSolverOptions()
    {
        var problem = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [new PlanarPolygon([new EmPoint(0, 0), new EmPoint(2e-3, 0), new EmPoint(2e-3, 1e-4),
                                                                    new EmPoint(0, 1e-4)])], 4.1e7, 3e-6)],
            GroundedSlab.GaAsStarter, 40e9);
        var mesh  = EmSetup.DefaultPlanarMesh;
        var ports = new[] { new PlanarPort(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0) };
        const PlanarFrequencySampler bis = PlanarFrequencySampler.Bisection;
        Assert.Equal(EmSnpProvenance.MeshHash(mesh, problem, ports), EmSnpProvenance.MeshHash(mesh, problem, ports, bis, default));
        foreach (var on in PlanarSolveTerms.All.Where(t => t != default))
            Assert.NotEqual(EmSnpProvenance.MeshHash(mesh, problem, ports), EmSnpProvenance.MeshHash(mesh, problem, ports, bis, on));

        string path = Path.Combine(Path.GetTempPath(), "crf-solve-terms-" + Guid.NewGuid().ToString("N") + ".s1p");
        try
        {
            var header = EmSnpProvenance.BuildHeader(problem, mesh, ports, "setup", "layout.clay", DateTimeOffset.UnixEpoch);
            File.WriteAllLines(path, header.Select(l => "! " + l).Append("# HZ S RI R 50"));
            Assert.Null(EmSnpProvenance.DescribeStaleness(path, problem, mesh, ports));
            foreach (var on in PlanarSolveTerms.All.Where(t => t != default))
            {
                string stale = EmSnpProvenance.DescribeStaleness(path, problem, mesh, ports, bis, on)!;
                Assert.Contains("the solver options changed", stale, StringComparison.Ordinal);
            }
        }
        finally { File.Delete(path); }
    }
}

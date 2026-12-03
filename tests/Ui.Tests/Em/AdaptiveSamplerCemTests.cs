// The adaptive sampler choice (EmSetup.AdaptiveSampler) in the .cem, in the provenance stamp and in the run: Bisection is
// the default and never written; Rational is written, round-trips, and marks a result made by the other
// sampler stale, naming the sampler.

using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Tests.Em;

public class AdaptiveSamplerCemTests
{
    private static EmSetup Setup(PlanarFrequencySampler s) => new()
    {
        Name = "planar", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar, AdaptiveSampler = s,
    };

    [Fact]
    public void Bisection_IsTheDefault_AndOmitted_AndRational_RoundTrips()
    {
        Assert.Equal(PlanarFrequencySampler.Bisection, new EmSetup().AdaptiveSampler);
        Assert.Equal(PlanarFrequencySampler.Bisection, PlanarAdaptiveSettings.Default.Sampler);
        Assert.DoesNotContain("AdaptiveSampler", EmSetupPersistence.Serialize(Setup(PlanarFrequencySampler.Bisection)),
                              StringComparison.Ordinal);

        string json = EmSetupPersistence.Serialize(Setup(PlanarFrequencySampler.Rational));
        Assert.Contains("\"AdaptiveSampler\": \"Rational\"", json, StringComparison.Ordinal);
        Assert.Equal(PlanarFrequencySampler.Rational, EmSetupPersistence.Deserialize(json).AdaptiveSampler);
        Assert.Equal(PlanarFrequencySampler.Rational, Setup(PlanarFrequencySampler.Rational).Clone().AdaptiveSampler);
        Assert.Equal(json, EmSetupPersistence.Serialize(EmSetupPersistence.Deserialize(json)));
    }

    [Fact]
    public void TheHash_MovesOnlyForRational_AndTheStalenessNamesTheSampler()
    {
        var problem = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [new PlanarPolygon([new EmPoint(0, 0), new EmPoint(2e-3, 0), new EmPoint(2e-3, 1e-4),
                                                                    new EmPoint(0, 1e-4)])], 4.1e7, 3e-6)],
            GroundedSlab.GaAsStarter, 40e9);
        var mesh    = EmSetup.DefaultPlanarMesh;
        var ports   = new[] { new PlanarPort(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0) };
        Assert.Equal(EmSnpProvenance.MeshHash(mesh, problem, ports),
                     EmSnpProvenance.MeshHash(mesh, problem, ports, PlanarFrequencySampler.Bisection));
        Assert.NotEqual(EmSnpProvenance.MeshHash(mesh, problem, ports),
                        EmSnpProvenance.MeshHash(mesh, problem, ports, PlanarFrequencySampler.Rational));

        string path = Path.Combine(Path.GetTempPath(), "crf-sampler-stamp-" + Guid.NewGuid().ToString("N") + ".s1p");
        try
        {
            var header = EmSnpProvenance.BuildHeader(problem, mesh, ports, "setup", "layout.clay", DateTimeOffset.UnixEpoch);
            File.WriteAllLines(path, header.Select(l => "! " + l).Append("# HZ S RI R 50"));
            Assert.Null(EmSnpProvenance.DescribeStaleness(path, problem, mesh, ports));
            string stale = EmSnpProvenance.DescribeStaleness(path, problem, mesh, ports, PlanarFrequencySampler.Rational)!;
            Assert.Contains("the frequency sampler changed", stale, StringComparison.Ordinal);
        }
        finally { File.Delete(path); }
    }
}

// BST-8 Part B — the post verticals setting in the .cem, the provenance hash and the planar memory question. One test
// per claim: the .cem omits the key at the product default and writes any other count; the mesh hash carries a term only
// where a solid metal-to-metal post exists to take it; an accelerated run past this machine's memory by its operator's
// own estimate, or whose estimate is only a lower bound, is ASKED about (Simulate Anyway / --force), never refused.

using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Tests.Em;

public class Bst8PostVerticalsCemTests
{
    private static EmSetup Setup(int perWavelength) => new()
    {
        Name = "planar", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar,
        PlanarMesh = EmSetup.DefaultPlanarMesh with { PostVerticalsPerWavelength = perWavelength },
    };

    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static PlanarProblem TwoLevel(params PlanarVia[] vias) => new(
        [new PlanarConductorLayer("Metal1", [Rect(0, -10, 1000, 10)], 4.1e7, 3e-6, 100e-6),
         new PlanarConductorLayer("Metal2", [Rect(0, -10, 1000, 10)], 4.1e7, 3e-6, 106e-6)],
        GroundedSlab.GaAsStarter, 30e9, Vias: vias);

    [Fact]
    public void TheProductDefault_IsOmitted_AndAnyOtherCountIsWritten()
    {
        Assert.Equal(PlanarMeshSettings.DefaultPostVerticalsPerWavelength, EmSetup.DefaultPlanarMesh.PostVerticalsPerWavelength);
        Assert.Equal(0, PlanarMeshSettings.Default.PostVerticalsPerWavelength);
        string json = EmSetupPersistence.Serialize(Setup(EmSetup.DefaultPlanarMesh.PostVerticalsPerWavelength));
        Assert.DoesNotContain("PostVerticalsPerWavelength", json, StringComparison.Ordinal);
        foreach (int v in new[] { 0, 8 })
        {
            string j = EmSetupPersistence.Serialize(Setup(v));
            Assert.Contains($"\"PostVerticalsPerWavelength\": {v}", j, StringComparison.Ordinal);
            Assert.Equal(v, EmSetupPersistence.Deserialize(j).PlanarMesh.PostVerticalsPerWavelength);
        }
    }

    [Fact]
    public void TheMeshHash_CarriesTheTerm_OnlyWhereASolidPostTakesIt()
    {
        var noPost = TwoLevel(new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(400, -8, 460, 8)], 4.1e7));
        var post   = TwoLevel(new PlanarVia(0, 1, [Rect(2, -8, 998, 8)], 4.1e7));
        var off = Setup(0).PlanarMesh;
        var on  = Setup(15).PlanarMesh;
        Assert.Equal(EmSnpProvenance.MeshHash(off, noPost), EmSnpProvenance.MeshHash(on, noPost));
        Assert.NotEqual(EmSnpProvenance.MeshHash(off, post), EmSnpProvenance.MeshHash(on, post));
    }

    [Fact]
    public void AnAcceleratedRunPastTheMachineByItsEstimate_IsAskedAbout_WithTheEstimate()
    {
        const long Physical = 16_000_000_000;
        var size = new PlanarRunSize(24_145, 10_950, Accelerated: true, DenseResidentBytes: null)
        {
            PastMachineCeiling = true, AcceleratedResidentBytes = 20_000_000_000, CeilingUnknowns = 120_000,
        };
        var verdict = PlanarMemoryCheck.Evaluate(size, Physical);

        Assert.Equal(Em3dMemoryLevel.Severe, verdict.Level);
        Assert.Contains("with the accelerated solve, estimated", verdict.Text, StringComparison.Ordinal);
        Assert.Contains(MachineMemory.Format(20_000_000_000), verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAcceleratedRunWhoseEstimateIsOnlyALowerBound_IsAskedAbout_EvenUnderTheMachine()
    {
        // F3's case: the near set too large to analyse, so the 5.3 GB stated is a floor (the run passed 9 GB).
        const long Physical = 16_000_000_000;
        var size = new PlanarRunSize(20_912, 10_950, Accelerated: true, DenseResidentBytes: null)
        {
            PastMachineCeiling = true, AcceleratedResidentBytes = 5_300_000_000, AcceleratedLowerBound = true,
            CeilingUnknowns = 120_000,
        };
        var verdict = PlanarMemoryCheck.Evaluate(size, Physical);

        Assert.Equal(Em3dMemoryLevel.Severe, verdict.Level);
        Assert.Contains($"at least {MachineMemory.Format(5_300_000_000)}", verdict.Text, StringComparison.Ordinal);
        Assert.Contains("too large to estimate more closely", verdict.Text, StringComparison.Ordinal);
    }
}

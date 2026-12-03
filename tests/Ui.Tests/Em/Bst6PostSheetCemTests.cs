// BST-6 Part C — the post's lateral sheet in the .cem and in the provenance hash. One test per claim: the .cem omits the
// key at the product default and writes any other value by name; the mesh hash carries a term only where a solid
// metal-to-metal post exists to take it.

using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Tests.Em;

public class Bst6PostSheetCemTests
{
    private static EmSetup Setup(PlanarPostSheet post) => new()
    {
        Name = "planar", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar,
        PlanarMesh = EmSetup.DefaultPlanarMesh with { PostSheet = post },
    };

    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static PlanarProblem TwoLevel(params PlanarVia[] vias) => new(
        [new PlanarConductorLayer("Metal1", [Rect(0, -10, 1000, 10)], 4.1e7, 3e-6, 100e-6),
         new PlanarConductorLayer("Metal2", [Rect(0, -10, 1000, 10)], 4.1e7, 3e-6, 106e-6)],
        GroundedSlab.GaAsStarter, 30e9, Vias: vias);

    [Fact]
    public void TheProductDefault_IsOmitted_AndEveryOtherValueIsWrittenByName()
    {
        string json = EmSetupPersistence.Serialize(Setup(EmSetup.DefaultPlanarMesh.PostSheet));
        Assert.DoesNotContain("PostSheet", json, StringComparison.Ordinal);
        foreach (var v in Enum.GetValues<PlanarPostSheet>().Where(v => v != EmSetup.DefaultPlanarMesh.PostSheet))
        {
            string j = EmSetupPersistence.Serialize(Setup(v));
            Assert.Contains($"\"PostSheet\": \"{v}\"", j, StringComparison.Ordinal);
            Assert.Equal(v, EmSetupPersistence.Deserialize(j).PlanarMesh.PostSheet);
        }
    }

    [Fact]
    public void TheMeshHash_CarriesTheTerm_OnlyWhereASolidPostTakesIt()
    {
        var noPost = TwoLevel(new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(400, -8, 460, 8)], 4.1e7));
        var post   = TwoLevel(new PlanarVia(0, 1, [Rect(2, -8, 998, 8)], 4.1e7));
        var off = Setup(PlanarPostSheet.None).PlanarMesh;
        foreach (var on in new[] { PlanarPostSheet.Lower, PlanarPostSheet.Upper, PlanarPostSheet.Split })
        {
            var m = Setup(on).PlanarMesh;
            Assert.Equal(EmSnpProvenance.MeshHash(off, noPost), EmSnpProvenance.MeshHash(m, noPost));
            Assert.NotEqual(EmSnpProvenance.MeshHash(off, post), EmSnpProvenance.MeshHash(m, post));
        }
    }
}

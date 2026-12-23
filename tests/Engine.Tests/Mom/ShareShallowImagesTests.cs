// PlanarFillSettings.ShareShallowImages: the multi-level P's shallow images (MIM-8 / MIM-12a) are integrated once per
// translation class and image depth (PlanarFillCores.ShallowClassMean) rather than once per near cell pair. Off is the
// per-pair path, untouched; on, P moves by round-off, a class is integrated once however many pairs it holds, a thin
// film's images, whose depths are multiples of its thickness, are read back at the next frequency, and a fitted image
// that moves with frequency leaves nothing behind (DepthMemo.Keep).

using System.Numerics;
using CircuitRF.Engine.Mom;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class ShareShallowImagesTests(ITestOutputHelper output)
{
    private const double Zlow = 103e-6;
    private const double Film = 0.2e-6;

    /// <summary>MimThinLayerTests' stack: GaAs 103 µm | 0.2 µm capacitor dielectric | air to 106 µm, on a ground plane.</summary>
    private static readonly LayerStack Stack = new(
        Termination.Pec,
        [
            new MediumLayer(Zlow, new EmMaterial(12.90, 0.0006)),
            new MediumLayer(Film, new EmMaterial( 6.80, 0.0010)),
            new MediumLayer(106e-6 - Zlow - Film, new EmMaterial(1.0, 1e-6)),
        ],
        Termination.Air);

    private static PlanarPolygon Rect(double w, double h) =>
        new([new EmPoint(0, 0), new EmPoint(w, 0), new EmPoint(w, h), new EmPoint(0, h)]);

    /// <summary>A 20 × 10 µm capacitor: two plates straddling the film, cut into 2.5 µm cells.</summary>
    private static PlanarProblem Capacitor(double fHz) => new(
        [
            new PlanarConductorLayer("bottom plate", [Rect(20e-6, 10e-6)], 4.1e7, 0.25e-6, Zlow),
            new PlanarConductorLayer("top plate",    [Rect(20e-6, 10e-6)], 4.1e7, 0.25e-6, Zlow + Film),
        ],
        GroundedSlab.GaAsStarter, fHz, null, Stack, null);

    private static readonly PlanarMeshSettings Uniform =
        new(Auto: false, CellsPerWavelength: 20, EdgeMesh: false, EdgeCells: 3);

    private static Mat<Complex> P(PlanarFillCores cores, PlanarProblem p, double fHz)
    {
        var set = new PlanarKernelSet(new LayeredSpectralGreens(p.EffectiveStack, fHz), cores.Settings.Order).For(cores);
        return PlanarFill.ScalarPotentialMatrix(cores, set, PlanarLevels.From(p));
    }

    private static double WorstRelative(Mat<Complex> a, Mat<Complex> b)
    {
        double worst = 0, scale = 0;
        for (int i = 0; i < a.RowCount; i++)
            for (int j = 0; j < a.ColCount; j++)
            {
                worst = Math.Max(worst, (a[i, j] - b[i, j]).Magnitude);
                scale = Math.Max(scale, b[i, j].Magnitude);
            }
        return worst / scale;
    }

    [Fact]
    public void On_IsThePerPairP_ToRoundOff_OneIntegralPerClass_AndTheFilmsDepthsCarryToTheNextFrequency()
    {
        Assert.False(PlanarFillSettings.Default.ShareShallowImages);
        var p = Capacitor(10e9);
        var mesh = SurfaceMesher.Mesh(p, Uniform).Mesh;
        var off = PlanarFill.BuildCores(mesh, PlanarFillSettings.Default);
        var on  = PlanarFill.BuildCores(mesh, PlanarFillSettings.Default with { ShareShallowImages = true });

        // At 10 GHz: the same P to round-off, and nothing kept with the setting off.
        double d10 = WorstRelative(P(on, p, 10e9), P(off, p, 10e9));
        Assert.Equal(0, off.ShallowClassCount);
        int kept = on.ShallowClassCount;
        int m = mesh.Cells.Count;
        output.WriteLine($"cells {m}, cell pairs {m * (m + 1) / 2}, (class, depth) integrals kept {kept}, |ΔP|/|P| {d10:E2}");
        Assert.InRange(d10, 0, 1e-12);
        Assert.InRange(kept, 1, m * (m + 1) / 2);

        // At 3 GHz the same cores give the same P to round-off again. The film's images, at multiples of its thickness,
        // are the ones already kept; the one fitted image 10 GHz put below the threshold moves, and its entries are
        // dropped, so the cores hold exactly what a fresh set would after this fill.
        double d3 = WorstRelative(P(on, p, 3e9), P(off, p, 3e9));
        var fresh = PlanarFill.BuildCores(mesh, on.Settings);
        P(fresh, p, 3e9);
        output.WriteLine($"3 GHz: kept {on.ShallowClassCount} (a fresh set {fresh.ShallowClassCount}), |ΔP|/|P| {d3:E2}");
        Assert.InRange(d3, 0, 1e-12);
        Assert.Equal(fresh.ShallowClassCount, on.ShallowClassCount);
        Assert.InRange(on.ShallowClassCount, 1, kept);
    }

    [Fact]
    public void KeepDepths_DropsEveryEntryAtADepthTheNextFillDoesNotAskFor()
    {
        // A fitted image moves with frequency: without this each sweep point would add its own entries for good.
        var memo = new DepthMemo();
        Complex d1 = new(1e-3, -1e-5), d2 = new(0.9e-3, -2e-5);
        int made = 0;
        Complex Read(int slot, Complex d) => memo.GetOrAdd(slot, d, (s, z, _) => { made++; return z * (s + 1); }, 0);
        for (int slot = 0; slot < 300; slot += 100) { Read(slot, d1); Read(slot, d2); }
        Assert.Equal(6, memo.Count);

        memo.Keep([null, [new ComplexImage(1, d2)]]);

        Assert.Equal(3, memo.Count);
        Assert.Equal(d2 * 101, Read(100, d2));
        Assert.Equal(6, made);                      // held, so not computed again
        Assert.Equal(d1 * 101, Read(100, d1));
        Assert.Equal(7, made);
    }
}

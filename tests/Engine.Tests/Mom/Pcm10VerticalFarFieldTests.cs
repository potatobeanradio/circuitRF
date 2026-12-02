// PCM-10 R-pcm10-5 — the radiation pattern with VERTICAL current: the z-current element factor against a closed form, the
// mixed kernel's height order the fill depends on, and the lossless power balance of a probe-fed patch.

using System.Numerics;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class Pcm10VerticalFarFieldTests(ITestOutputHelper output)
{
    private static readonly Complex J = Complex.ImaginaryOne;

    private static EmPoint Mm(double x, double y) => new(x * 1e-3, y * 1e-3);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) =>
        new([Mm(x0, y0), Mm(x1, y0), Mm(x1, y1), Mm(x0, y1)]);

    /// <summary>
    /// <c>∫f_z dz′</c> over a ground via through a grounded slab is the closed form for a unit θ̂ plane wave's E_z inside the
    /// slab integrated over its height (reciprocity): <c>−2 sinθ e^{jk_z0h} k_z0 sin(k_z1h)/k_z1 / [εᵣk_z0 cos(k_z1h) +
    /// jk_z1 sin(k_z1h)]</c>. The two share no algebra — one is the series-source line response of the general kernel, the
    /// other two lines of trigonometry. Over a dielectric the factor is zero at grazing; over bare air it is not.
    /// </summary>
    [Theory]
    [InlineData(2.2, 1.575)]
    [InlineData(10.2, 0.635)]
    public void TheVerticalElementFactor_IsAShortDipoleInAGroundedSlab(double er, double hMm)
    {
        double f = 5e9, h = hMm * 1e-3, k0 = 2 * Math.PI * f / EmConstants.C0;
        var p = new PlanarProblem([new PlanarConductorLayer("M", [Rect(-0.5, -0.5, 0.5, 0.5)], 5.8e7, 1e-6, h)],
                                  new GroundedSlab(h, new EmMaterial(er)), f,
                                  Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(-0.1, -0.1, 0.1, 0.1)], 5.8e7)]);
        var ff = FarFieldElementFactors.For(p, f);
        var levels = PlanarLevels.From(p);

        double peak = 0, worst = 0;
        for (int deg = 0; deg < 90; deg++)
        {
            double th = deg * Math.PI / 180, s = Math.Sin(th), kz0 = k0 * Math.Cos(th);
            Complex kz1 = Complex.Sqrt(k0 * k0 * er - k0 * k0 * s * s);
            Complex oracle = -2 * s * Complex.FromPolarCoordinates(1, kz0 * h) * kz0 * (Complex.Sin(kz1 * h) / kz1)
                           / (er * kz0 * Complex.Cos(kz1 * h) + J * kz1 * Complex.Sin(kz1 * h));
            Complex got = ff.Vertical(th, levels.GroundZ, levels.Of(0));
            peak = Math.Max(peak, oracle.Magnitude);
            worst = Math.Max(worst, (got - oracle).Magnitude);
        }
        output.WriteLine($"εr {er}, h {hMm} mm: worst |Δ|/peak {worst / peak:E2}");
        Assert.True(worst / peak < 1e-10, $"{worst / peak:E2}");
        Assert.Equal(Complex.Zero, ff.Vertical(Math.PI / 2, levels.GroundZ, levels.Of(0)));
    }

    /// <summary>
    /// The fill reads the mixed kernel G_A^zu(z, z′) — A_z at the via height z from a horizontal current at the level z′ —
    /// from <see cref="PlanarKernelSet.Model(GreensKernel, double, double)"/>. The kernel is not symmetric in its heights,
    /// and the cache once sorted them, so a via below its level (every via) was handed the kernel with the via as SOURCE.
    /// Asked in the fill's order it must be the direct integral in that order, and not the swapped one.
    /// </summary>
    [Fact]
    public void TheMixedKernel_TakesTheViaAsObserver()
    {
        double f = 5e9, h = 1.575e-3;
        var p = new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 10, 10)], 5.8e7, 1e-6, h)],
                                  new GroundedSlab(h, new EmMaterial(2.2, 0.01)), f,
                                  Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(4, 4, 5, 5)], 5.8e7)]);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!;
        var g = new LayeredSpectralGreens(p.EffectiveStack, f);
        double zh = PlanarLevels.From(p).Of(0), zv = 0.25 * h, rho = 1e-3;

        Complex fit = set.Model(GreensKernel.MixedVectorPotential, zv, zh).EvaluateAtHeights(rho);
        Complex direct = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zv, zh).Value;
        Complex swapped = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zh, zv).Value;
        double err = (fit - direct).Magnitude / direct.Magnitude, apart = (swapped - direct).Magnitude / direct.Magnitude;
        output.WriteLine($"fit vs direct {err:E2}; the swapped heights differ by {apart:E2}");
        Assert.True(err < 1e-3, $"{err:E2}");
        Assert.True(apart > 0.5, $"{apart:E2}");      // the order is not academic: the swapped kernel is another function
    }

    /// <summary>
    /// R-ant-3 with vertical current: on a lossless slab ½Re(Y) of a probe-fed patch (an internal port on a ground via) is
    /// radiated plus surface-wave power to the same residual as the same patch fed at its edge. The via's own power is a
    /// few per cent of the total; the cross term between it and the patch is what the far field, the surface-wave residues
    /// and the fill's mixed block must all agree on (2.4e-2 while the fill had the mixed kernel's heights swapped).
    /// </summary>
    [Fact]
    public void AProbeFedPatch_BalancesLikeAnEdgeFedOne()
    {
        double f = 5e9, er = 2.2, h = 1.575;
        double l = 300.0 / (2 * f / 1e9 * Math.Sqrt(er)) * 0.97, w = 1.2 * l, x = 0.3 * l, v = 0.6;
        var slab = new GroundedSlab(h * 1e-3, new EmMaterial(er, 0));
        var layer = new PlanarConductorLayer("M", [Rect(0, 0, l, w)], 5.8e7, 1e-6, h * 1e-3);
        double Residual(PlanarProblem prob, PlanarPort port)
        {
            var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 4);
            var mesh = SurfaceMesher.Mesh(prob, ms, PlanarEdgeReference.LocalConductorWidth, ports: [port]).Mesh;
            var ctx = new PlanarSolveContext(mesh, [PlanarPorts.Resolve(mesh, port)], levels: PlanarLevels.From(prob));
            var sol = ctx.SolveAt(PlanarFrequencyKernel.Fit(prob, f), f);
            var pat = PlanarFarField.Compute(prob, mesh, sol.Currents[0], 1, f, PlanarFarFieldGrid.Hemisphere(1, 2));
            var bud = PlanarPowerBudget.For(prob, mesh, sol.Currents[0], pat, sol.Y[0, 0]);
            return bud.DielectricAndGroundW / bud.AcceptedW;
        }
        double edge = Residual(new PlanarProblem([layer], slab, f), new PlanarPort(1, Mm(0, w / 2), PlanarPortSide.MinX, 50.0));
        double probe = Residual(
            new PlanarProblem([layer], slab, f,
                              Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(x - v / 2, w / 2 - v / 2, x + v / 2, w / 2 + v / 2)], 5.8e7)]),
            new PlanarPort(1, Mm(x, w / 2), PlanarPortSide.MinX, 50.0, Kind: PlanarPortKind.Internal));
        output.WriteLine($"lossless residual: edge-fed {edge:E2}, probe-fed {probe:E2}");
        Assert.True(Math.Abs(edge) < 2e-4, $"{edge:E2}");
        Assert.True(Math.Abs(probe) < 2 * Math.Abs(edge), $"probe {probe:E2} against edge {edge:E2}");
    }
}

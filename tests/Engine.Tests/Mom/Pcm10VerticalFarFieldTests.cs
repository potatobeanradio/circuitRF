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
    /// The via's z-averaged mixed derivative NEAR THE AXIS (ρ well below a node's height d from the level) is the direct
    /// integral's: the fitted images cannot follow the poles' small-ρ tail and read 10–2,000× off there, so below 0.6 d each
    /// node is continued in the reflected near field's own shape. A wall's touching pairs sample exactly this range.
    /// </summary>
    [Fact]
    public void TheMixedDerivative_NearTheAxis_IsTheDirectIntegral()
    {
        double f = 5e9, h = 1.575e-3;
        var p = new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 10, 10)], 5.8e7, 1e-6, h)],
                                  new GroundedSlab(h, new EmMaterial(4.4, 1e-3)), f,
                                  Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(4, 4, 5, 5)], 5.8e7)]);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!;
        var g = new LayeredSpectralGreens(p.EffectiveStack, f);
        var lv = PlanarLevels.From(p);
        double zh = lv.Of(0);
        var span = new ViaZIntegral.Span(lv.GroundZ, zh);
        var dG = ViaZIntegral.AveragedMixedDerivative(set, span, zh, 2);
        var (z, w) = ViaZIntegral.Nodes(span, 2);
        double dMin = zh - z[1];
        double worst = 0;
        foreach (double frac in new[] { 0.01, 0.1, 0.3 })
        {
            double rho = frac * dMin, e = 1e-3 * rho;
            Complex direct = Complex.Zero;
            for (int i = 0; i < 2; i++)
                direct += w[i] / span.Length
                        * (SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho + e, z[i], zh).Value
                         - SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho - e, z[i], zh).Value) / (2 * e);
            double err = (dG(rho) - direct).Magnitude / direct.Magnitude;
            output.WriteLine($"ρ/d {frac}: fill {dG(rho)}  direct {direct}  |Δ|/|direct| {err:E2}");
            worst = Math.Max(worst, err);
        }
        Assert.True(worst < 1e-2, $"{worst:E2}");
    }

    /// <summary>
    /// The mixed kernel's fit for a via and a level in the SAME region — a post in air over the slab, its level on the
    /// slab's top, which a level on an interface belongs to — is the direct integral, both for G and its radial derivative.
    /// The log pair the fit subtracts was taken in k_ρ, 0/0 at the path's first sample: the fit kept no images and read
    /// 47–77 % off. It is now taken in k_z: G within 1.5e-4, G′ within 1.2e-2 at ρ/d ≥ 0.6.
    /// </summary>
    [Fact]
    public void TheMixedFit_WithTheLevelInTheViasRegion_IsTheDirectIntegral()
    {
        double f = 5e9, h = 1.575e-3, zv = h + 0.211e-3, d = zv - h;
        var stack = new GroundedSlab(h, new EmMaterial(4.4, 1e-3));
        var g = new LayeredSpectralGreens(new PlanarProblem([new PlanarConductorLayer("M", [], 5.8e7, 1e-6, h)], stack, f).EffectiveStack, f);
        var m = Dcim.FitAtHeights(g, GreensKernel.MixedVectorPotential, zv, h);
        Assert.NotEqual(Complex.Zero, m.MixedLogCoefficient);       // the same-region (log-form) pair
        Assert.True(double.IsFinite(m.FitResidual) && m.Images.Count > 0, $"residual {m.FitResidual}, {m.Images.Count} images");
        double worstG = 0, worstD = 0;
        foreach (double frac in new[] { 0.6, 1.0, 3.0, 10.0 })
        {
            double rho = frac * d, e = 1e-3 * rho;
            Complex direct = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho, zv, h).Value;
            Complex slope = (SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho + e, zv, h).Value
                           - SommerfeldIntegral.EvaluateInterior(g, GreensKernel.MixedVectorPotential, rho - e, zv, h).Value) / (2 * e);
            double eg = (m.EvaluateAtHeights(rho) - direct).Magnitude / direct.Magnitude;
            double ed = (m.DerivativeAtHeights(rho) - slope).Magnitude / slope.Magnitude;
            output.WriteLine($"ρ/d {frac}: G {eg:E2}, G′ {ed:E2}");
            worstG = Math.Max(worstG, eg); worstD = Math.Max(worstD, ed);
        }
        Assert.True(worstG < 1e-3, $"G {worstG:E2}");
        Assert.True(worstD < 2e-2, $"G′ {worstD:E2}");
    }

    /// <summary>
    /// A WALL's current is its panel AND its foot fans (the triangle half whose edge is its segment): the fill has always put
    /// the wall's end charge on that triangle, and a panel alone would end on the segment as a line charge, which is what
    /// the far field then read. On a lossless slab every wall entry — itself, a neighbour, and the horizontal bases farthest
    /// from it, where the two charges differ most — is what the far field and the surface-wave launch read for the same
    /// unit currents (R-ant-3 pair by pair): ≤ 2.6e-3 of 2√(P_a P_j) on this mesh, the far pairs ≤ 3.4e-4. Without the fans
    /// the far pairs miss by 1.6–3.3e-2.
    /// </summary>
    [Fact]
    public void AWallsEntries_AreItsRadiatedAndSurfaceWavePower()
    {
        // a 0.6 mm pin through 1.575 mm of lossless εᵣ 4.4 at 5 GHz: electrically long enough that its radiation is a
        // readable part of its impedance (a 100 µm via at 10 GHz radiates ~1e-6 of its reactance, below any fill's digits)
        double f = 5e9, h = 1.575e-3;
        var p = new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 4, 4)], 5.8e7, 1e-6, h)],
                                  new GroundedSlab(h, new EmMaterial(4.4, 0)), f,
                                  Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(1.7, 1.7, 2.3, 2.3)], 5.8e7)]);
        var mesh = SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 4)
                                         { BoundaryCells = PlanarBoundaryCells.Band }, PlanarEdgeReference.LocalConductorWidth).Mesh;
        int n = mesh.Bases.Count;
        var walls = Enumerable.Range(0, n).Where(i => mesh.Bases[i].IsWall).ToArray();
        Assert.NotEmpty(walls);
        // the wall's entries, from the function both the dense fill and the accelerated solve's border take its row from
        var cores = PlanarBandFill.BuildCores(mesh);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores);
        var levels = PlanarLevels.From(p);
        double omega = 2 * Math.PI * f;
        var band = PlanarBandFill.BandEntryFill.General(cores, set, levels, omega);
        var rows = new PlanarBandFill.WallEntries(cores, set, levels, band.Pairings, omega, bandFill: band);
        double Power(params int[] bases)
        {
            var c = new NumFlat.Vec<Complex>(n);
            foreach (int b in bases) c[b] = 1;
            return PlanarFarField.Compute(p, mesh, c, 1, f, PlanarFarFieldGrid.Hemisphere(3, 6)).RadiatedPowerW
                 + PlanarSurfaceWaveLaunch.Compute(p, mesh, c, f).TotalW;
        }
        output.WriteLine($"N {n}, {walls.Length} walls");
        int a = walls[0], b = walls[1];
        double pa = Power(a);
        // each pair's miss on the Cauchy–Schwarz scale 2√(P_a P_j), the most |Re Z_aj| can be: a plain ratio would read a
        // small cross term's absolute error as a large relative one
        var misses = new List<(string What, double Fill, double Spec, double Miss)>();
        void Pair(string what, int j)
        {
            double pj = j == a ? pa : Power(j);
            double fill = j == a ? 0.5 * rows.Entry(a, a).Real : rows.Entry(Math.Max(a, j), Math.Min(a, j)).Real;
            double spec = j == a ? pa : Power(a, j) - pa - pj;
            misses.Add((what, fill, spec, Math.Abs(fill - spec) / (2 * Math.Sqrt(pa * pj))));
        }
        Pair("self", a);
        Pair($"× wall {b}", b);
        // the horizontal bases farthest from the pin: where a panel-only current missed most (its charge was elsewhere)
        double Dist(int j) { var s0 = cores.Supports[cores.Halves[2 * j].Support]; return Math.Sqrt(Math.Pow(s0.Ox - 2e-3, 2) + Math.Pow(s0.Oy - 2e-3, 2)); }
        foreach (int j in Enumerable.Range(0, n).Where(j => mesh.Bases[j].Direction != PlanarBasisDirection.Z).OrderByDescending(Dist).Take(3))
            Pair($"× horizontal {j}, {Dist(j) * 1e3:F2} mm away", j);
        foreach (var (what, fill, spec, miss) in misses)
            output.WriteLine($"wall {a} {what}: Re Z {fill:E4}, far field + surface wave {spec:E4}, miss / 2√(P_a P_j) {miss:E2}");
        double worst = misses.Max(t => t.Miss);
        Assert.True(worst < 5e-3, $"worst miss {worst:E2} of 2√(P_a P_j)");
    }

    /// <summary>
    /// An INTERIOR via whose levels are both in its own region (a post in air from a pad on the slab to a pad 1 mm above
    /// it): the mixed kernel's fit for such a pair subtracts a logarithm, and while that subtraction was taken in k_ρ it was
    /// 0/0 at the first sample of the fit's path, so the model kept no images and read 15–77 % off the direct integral. On
    /// a lossless slab the post's wall entries against both pads' farthest bases are what the far field and the surface-wave
    /// launch read for the same unit currents: ≤ 5.6e-4 of 2√(P_a P_j); with the k_ρ subtraction 2.1–3.6e-2.
    /// </summary>
    [Fact]
    public void AnInteriorPostsEntries_AreItsRadiatedAndSurfaceWavePower()
    {
        double f = 5e9, h = 1.575e-3, gap = 1e-3;
        var p = new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 3, 3)], 5.8e7, 1e-6, h),
                                   new PlanarConductorLayer("U", [Rect(0, 0, 3, 3)], 5.8e7, 1e-6, h + gap)],
                                  new GroundedSlab(h, new EmMaterial(4.4, 0)), f,
                                  Vias: [new PlanarVia(0, 1, [Rect(1.2, 1.2, 1.8, 1.8)], 5.8e7)]);
        var mesh = SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 4)
                                         { BoundaryCells = PlanarBoundaryCells.Band }, PlanarEdgeReference.LocalConductorWidth).Mesh;
        int n = mesh.Bases.Count;
        var walls = Enumerable.Range(0, n).Where(i => mesh.Bases[i].IsWall).ToArray();
        Assert.NotEmpty(walls);
        var cores = PlanarBandFill.BuildCores(mesh);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores);
        var levels = PlanarLevels.From(p);
        double omega = 2 * Math.PI * f;
        var band = PlanarBandFill.BandEntryFill.General(cores, set, levels, omega);
        var rows = new PlanarBandFill.WallEntries(cores, set, levels, band.Pairings, omega, bandFill: band);
        double Power(params int[] bases)
        {
            var c = new NumFlat.Vec<Complex>(n);
            foreach (int b in bases) c[b] = 1;
            return PlanarFarField.Compute(p, mesh, c, 1, f, PlanarFarFieldGrid.Hemisphere(6, 12)).RadiatedPowerW
                 + PlanarSurfaceWaveLaunch.Compute(p, mesh, c, f).TotalW;
        }
        int a = walls[0];
        double pa = Power(a);
        var misses = new List<(string What, double Miss)>();
        void Pair(string what, int j)
        {
            double pj = j == a ? pa : Power(j);
            double fill = j == a ? 0.5 * rows.Entry(a, a).Real : rows.Entry(Math.Max(a, j), Math.Min(a, j)).Real;
            double spec = j == a ? pa : Power(a, j) - pa - pj;
            misses.Add((what, Math.Abs(fill - spec) / (2 * Math.Sqrt(pa * pj))));
            output.WriteLine($"wall {a} {what}: Re Z {fill:E4}, far field + surface wave {spec:E4}");
        }
        Pair("self", a);
        double Dist(int j) { var s0 = cores.Supports[cores.Halves[2 * j].Support]; return Math.Sqrt(Math.Pow(s0.Ox - 1.5e-3, 2) + Math.Pow(s0.Oy - 1.5e-3, 2)); }
        foreach (int level in new[] { 0, 1 })
            foreach (int j in Enumerable.Range(0, n).Where(j => mesh.Bases[j].Direction != PlanarBasisDirection.Z
                                                              && mesh.Cells[mesh.Bases[j].CellA].LayerIndex == level)
                                                    .OrderByDescending(Dist).Take(2))
                Pair($"× level {level} horizontal {j}, {Dist(j) * 1e3:F2} mm away", j);
        foreach (var (what, miss) in misses) output.WriteLine($"   {what}: miss / 2√(P_a P_j) {miss:E2}");
        double worst = misses.Max(t => t.Miss);
        Assert.True(worst < 5e-3, $"worst miss {worst:E2} of 2√(P_a P_j)");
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

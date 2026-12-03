// The per-frequency table for a wall's exact z-averaged mixed derivative (PlanarWallDerivativeTable),
// behind PlanarFillSettings.TabulateWallDerivative: off is the direct path bit for bit, the table is the direct function
// within its bound, and PCM-10's lossless balance of a wall pin holds with it on.

using System.Numerics;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class WallDerivativeTableTests(ITestOutputHelper output)
{
    private static EmPoint Mm(double x, double y) => new(x * 1e-3, y * 1e-3);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) =>
        new([Mm(x0, y0), Mm(x1, y0), Mm(x1, y1), Mm(x0, y1)]);

    /// <summary>PCM-10's wall pin: a 0.6 mm ground pin through 1.575 mm of lossless εᵣ 4.4 at 5 GHz, Band, with its wall rows.</summary>
    private static (PlanarProblem P, PlanarMesh Mesh, PlanarBandCores Cores, PlanarBandFill.WallEntries Rows) Pin(PlanarFillSettings st)
    {
        double f = 5e9, h = 1.575e-3;
        var p = new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 4, 4)], 5.8e7, 1e-6, h)],
                                  new GroundedSlab(h, new EmMaterial(4.4, 0)), f,
                                  Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(1.7, 1.7, 2.3, 2.3)], 5.8e7)]);
        var mesh = SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 4)
                                         { BoundaryCells = PlanarBoundaryCells.Band }, PlanarEdgeReference.LocalConductorWidth).Mesh;
        var cores = PlanarBandFill.BuildCores(mesh, st);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores);
        var levels = PlanarLevels.From(p);
        double omega = 2 * Math.PI * f;
        var band = PlanarBandFill.BandEntryFill.General(cores, set, levels, omega);
        return (p, mesh, cores, new PlanarBandFill.WallEntries(cores, set, levels, band.Pairings, omega, bandFill: band));
    }

    /// <summary>
    /// With the switch off (the default) a wall's row is the direct path's, bit for bit: the default settings and the switch
    /// set off explicitly give identical entries, and the switch on is what changes them (by the table's error only).
    /// </summary>
    [Fact]
    public void TheSwitchOff_IsTheDirectPath_BitForBit()
    {
        Assert.False(PlanarFillSettings.Default.TabulateWallDerivative);
        var def = Pin(PlanarFillSettings.Default with { TabulateWallDerivative = false });
        var off = Pin(new PlanarFillSettings { TabulateWallDerivative = false });
        var on = Pin(new PlanarFillSettings { TabulateWallDerivative = true });
        int n = def.Mesh.Bases.Count;
        int w = Enumerable.Range(0, n).First(i => def.Mesh.Bases[i].IsWall);
        double worst = 0, scale = 0;
        int moved = 0;
        for (int j = 0; j <= w; j++)
        {
            Complex a = def.Rows.Entry(w, j), b = off.Rows.Entry(w, j), c = on.Rows.Entry(w, j);
            Assert.Equal(a.Real, b.Real);
            Assert.Equal(a.Imaginary, b.Imaginary);
            if (c != a) moved++;
            worst = Math.Max(worst, (c - a).Magnitude);
            scale = Math.Max(scale, a.Magnitude);
        }
        output.WriteLine($"wall {w}'s row, {w + 1} entries: off bit-identical; on moves {moved}, worst |Δ| {worst:E2} of max |Z| {scale:E2}");
        Assert.True(moved > 0, "the switch on changed nothing: the table is not on the path");
        Assert.True(worst < 1e-9 * scale, $"{worst / scale:E2}");
    }

    /// <summary>
    /// The table is the direct function within its bound, on a sweep of ρ from below its start to its end and of heights:
    /// a ground pin (level on its top), an interior post in air against its lower level (the log asymptote's p = 0, the
    /// −ln ρ case) and its upper one, a via split at a dielectric interface, and a thin high-εᵣ film at 10 GHz.
    /// </summary>
    [Fact]
    public void TheTable_IsTheDirectFunction_WithinItsBound()
    {
        var cases = new List<(string Name, PlanarProblem P, double F, int Level, bool Ground)>();
        double h = 1.575e-3;
        var slab = new GroundedSlab(h, new EmMaterial(4.4, 1e-3));
        cases.Add(("pin, εr 4.4 1.575 mm, 5 GHz", new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 4, 4)], 5.8e7, 1e-6, h)], slab, 5e9,
            Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(1.7, 1.7, 2.3, 2.3)], 5.8e7)]), 5e9, 0, true));
        var post = new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 3, 3)], 5.8e7, 1e-6, h),
                                      new PlanarConductorLayer("U", [Rect(0, 0, 3, 3)], 5.8e7, 1e-6, h + 1e-3)], slab, 5e9,
                                     Vias: [new PlanarVia(0, 1, [Rect(1.2, 1.2, 1.8, 1.8)], 5.8e7)]);
        cases.Add(("post in air, lower level", post, 5e9, 0, false));
        cases.Add(("post in air, upper level", post, 5e9, 1, false));
        var two = new LayerStack(Termination.Pec, [new MediumLayer(0.25e-3, new EmMaterial(10.0, 0.002)),
                                                   new MediumLayer(0.25e-3, new EmMaterial(3.0, 0.002))], Termination.Air);
        cases.Add(("split at an interface, εr 10 | 3", new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 2, 2)], 5.8e7, 1e-6, 0.5e-3)],
            new GroundedSlab(0.5e-3, new EmMaterial(10.0)), 5e9, MediumStack: two,
            Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(0.9, 0.9, 1.1, 1.1)], 5.8e7)]), 5e9, 0, true));
        cases.Add(("film, εr 12.9 100 µm, 10 GHz", new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 1, 1)], 5.8e7, 1e-6, 100e-6)],
            new GroundedSlab(100e-6, new EmMaterial(12.9, 1e-3)), 10e9,
            Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(0.45, 0.45, 0.55, 0.55)], 5.8e7)]), 10e9, 0, true));

        double worstAll = 0;
        foreach (var (name, p, f, level, ground) in cases)
        {
            var set = PlanarFrequencyKernel.Fit(p, f).Set!;
            var lv = PlanarLevels.From(p);
            var span = ground ? new ViaZIntegral.Span(lv.GroundZ, lv.Of(0)) : new ViaZIntegral.Span(lv.Of(0), lv.Of(1));
            double zh = lv.Of(level), rhoMax = 10e-3;
            var subs = ViaZIntegral.SubSpans(span, set.Stack);
            var exact = subs.Length == 1
                ? ViaZIntegral.AveragedMixedDerivative(set, span, zh, 2)
                : ViaZIntegral.AveragedMixedDerivativeSplit(set, span, subs, zh, 2);
            var t = PlanarWallDerivativeTable.Build(set, span, zh, 2, exact, rhoMax, 1e-12);
            double worst = 0, at = 0;
            for (int k = 0; k <= 2000; k++)
            {
                double rho = t.RhoMin * 0.1 * Math.Pow(rhoMax * 1.2 / (t.RhoMin * 0.1), k / 2000.0);
                Complex e = exact(rho);
                double err = (t.Evaluate(rho) - e).Magnitude / e.Magnitude;
                if (err > worst) { worst = err; at = rho; }
            }
            output.WriteLine($"{name}: {subs.Length} sub-span(s), ρ {t.RhoMin:E2}–{t.RhoMax:E2} m, {t.Pieces} pieces, {t.Samples} samples; " +
                             $"tail bound {t.TailBound:E2}, worst |Δ|/|dG| {worst:E2} at ρ {at:E3} m");
            worstAll = Math.Max(worstAll, worst);
        }
        Assert.True(worstAll < 1e-12, $"{worstAll:E2}");
    }

    /// <summary>
    /// PCM-10's lossless balance of a wall pin (R-ant-3 pair by pair, Pcm10VerticalFarFieldTests.AWallsEntries_…) holds with
    /// the table on: every wall entry's Re Z is the far field plus surface-wave power for the same unit currents to the same
    /// bound, and the table moves each pair's miss by no more than its own error.
    /// </summary>
    [Fact]
    public void TheLosslessBalance_HoldsWithTheTableOn()
    {
        var (p, mesh, cores, on) = Pin(new PlanarFillSettings { TabulateWallDerivative = true });
        var off = Pin(PlanarFillSettings.Default with { TabulateWallDerivative = false }).Rows;
        double f = p.MaxFrequencyHz;
        int n = mesh.Bases.Count;
        var walls = Enumerable.Range(0, n).Where(i => mesh.Bases[i].IsWall).ToArray();
        double Power(params int[] bases)
        {
            var c = new NumFlat.Vec<Complex>(n);
            foreach (int b in bases) c[b] = 1;
            return PlanarFarField.Compute(p, mesh, c, 1, f, PlanarFarFieldGrid.Hemisphere(3, 6)).RadiatedPowerW
                 + PlanarSurfaceWaveLaunch.Compute(p, mesh, c, f).TotalW;
        }
        int a = walls[0], b = walls[1];
        double pa = Power(a);
        double worst = 0, moved = 0;
        void Pair(string what, int j)
        {
            double pj = j == a ? pa : Power(j);
            double spec = j == a ? pa : Power(a, j) - pa - pj, scale = 2 * Math.Sqrt(pa * pj);
            double Fill(PlanarBandFill.WallEntries r) => j == a ? 0.5 * r.Entry(a, a).Real : r.Entry(Math.Max(a, j), Math.Min(a, j)).Real;
            double mOn = Math.Abs(Fill(on) - spec) / scale, mOff = Math.Abs(Fill(off) - spec) / scale;
            output.WriteLine($"wall {a} {what}: miss / 2√(P_a P_j) table on {mOn:E3}, off {mOff:E3}");
            worst = Math.Max(worst, mOn);
            moved = Math.Max(moved, Math.Abs(mOn - mOff));
        }
        Pair("self", a);
        Pair($"× wall {b}", b);
        double Dist(int j) { var s0 = cores.Supports[cores.Halves[2 * j].Support]; return Math.Sqrt(Math.Pow(s0.Ox - 2e-3, 2) + Math.Pow(s0.Oy - 2e-3, 2)); }
        foreach (int j in Enumerable.Range(0, n).Where(j => mesh.Bases[j].Direction != PlanarBasisDirection.Z).OrderBy(Dist).Take(2)
                                     .Concat(Enumerable.Range(0, n).Where(j => mesh.Bases[j].Direction != PlanarBasisDirection.Z).OrderByDescending(Dist).Take(2)))
            Pair($"× horizontal {j}, {Dist(j) * 1e3:F2} mm away", j);
        Assert.True(worst < 5e-3, $"worst miss {worst:E2} of 2√(P_a P_j)");
        Assert.True(moved < 1e-7, $"the table moved a miss by {moved:E2}");
    }
}

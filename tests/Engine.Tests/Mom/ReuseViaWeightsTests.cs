// PlanarFillSettings.ReuseViaWeights: a grid via's near entries against the horizontal rooftops read quadrature weights
// built once per mesh (PlanarFill.ViaWeights) rather than integrating the radial table afresh at every frequency. Off is
// the direct path bit for bit; on, one set of weights gives the direct fill to round-off at two frequencies.
//
// WHY THE DIGEST IS A LITERAL. It was printed by this fixture on the tree before the setting existed, so it pins the
// off path to the arithmetic it had then; a digest recomputed from the code under test would assert nothing. Like the
// other fill digests here (PlanarP3MultiLevelFillTests) it is the macOS arm64 value: another platform's math library
// rounds differently, so there the same unchanged arithmetic prints another digest.

using System.Numerics;
using System.Security.Cryptography;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class ReuseViaWeightsTests(ITestOutputHelper output)
{
    /// <summary>Four near nodes per axis instead of ten keep the near rule, and the test, cheap; the weights are exact
    /// for any rule.</summary>
    private static readonly PlanarFillSettings Fast = PlanarFillSettings.Default with { NearNodes = 4 };

    /// <summary>The two-level MMIC line with one grid via (PlanarP3MultiLevelFillTests' fixture), 100 µm long.</summary>
    private static PlanarProblem TwoLevel(double fHz)
    {
        var stack = LayerStacks.MmicTwoLevel;
        const double len = 100e-6;
        var lower = new PlanarConductorLayer("M1", [PlanarLineFixtures.Rect(0, 0, len, 100e-6)], 4.1e7, 2e-6, stack.InterfaceZ[1]);
        var upper = new PlanarConductorLayer("M2", [PlanarLineFixtures.Rect(0, 0, len, 100e-6)], 4.1e7, 3e-6, stack.TopZ);
        var via = new PlanarVia(0, 1, [PlanarLineFixtures.Rect(0.45 * len, 30e-6, 0.55 * len, 70e-6)], 4.1e7);
        return new PlanarProblem([lower, upper], GroundedSlab.GaAsStarter, fHz, null, stack, [via]);
    }

    private static string Digest(Mat<Complex> z)
    {
        var buf = new byte[16];
        using var sha = SHA256.Create();
        for (int i = 0; i < z.RowCount; i++)
            for (int j = 0; j < z.ColCount; j++)
            {
                BitConverter.TryWriteBytes(buf.AsSpan(0, 8), z[i, j].Real);
                BitConverter.TryWriteBytes(buf.AsSpan(8, 8), z[i, j].Imaginary);
                sha.TransformBlock(buf, 0, 16, null, 0);
            }
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }

    [Fact]
    public void Off_IsTheDirectFill_BitForBit_AndOn_MatchesIt_AtTwoFrequencies()
    {
        Assert.False(PlanarFillSettings.Default.ReuseViaWeights);
        var p = TwoLevel(10e9);
        var mesh = SurfaceMesher.Mesh(p, PlanarLineFixtures.Coarse).Mesh;
        var levels = PlanarLevels.From(p);
        var off = PlanarFill.BuildCores(mesh, Fast);
        var on = PlanarFill.BuildCores(mesh, Fast with { ReuseViaWeights = true });
        int n = mesh.Bases.Count;

        foreach (double f in new[] { 10e9, 20e9 })
        {
            var set = new PlanarKernelSet(new LayeredSpectralGreens(p.EffectiveStack, f), Fast.Order);
            var zOff = PlanarFill.FillMultiLevel(off, set.For(off), levels, 2 * Math.PI * f);
            var zOn = PlanarFill.FillMultiLevel(on, set.For(on), levels, 2 * Math.PI * f);
            if (f == 10e9)   // re-taken with the film's static images: an upper-level self entry had been 3.5 % off direct integration, and is within 3e-4
                Assert.Equal("EFCBF59221558B79C2836FFFAE1AD6FB43B057C9DCCF1558C18B73A840D57C76", Digest(zOff));

            double worst = 0, scale = 0;
            int moved = 0;
            for (int i = 0; i < n; i++)
                for (int j = 0; j <= i; j++)
                {
                    if (zOn[i, j] != zOff[i, j]) moved++;
                    worst = Math.Max(worst, (zOn[i, j] - zOff[i, j]).Magnitude);
                    scale = Math.Max(scale, zOff[i, j].Magnitude);
                }
            output.WriteLine($"{f / 1e9} GHz, N = {n}: {on.ViaWeights.Pairs} weighted pairs ({on.ViaWeights.Bytes} B); " +
                             $"on moves {moved} entries, worst |ΔZ| {worst:E2} of max |Z| {scale:E2}");
            Assert.True(moved > 0, "the switch on changed nothing: the weights are not on the path");
            Assert.True(worst <= 1e-12 * scale, $"{worst / scale:E2}");
        }
    }

    /// <summary>The memory a run is judged on counts the weights before they exist: the bound is never under what the
    /// build holds and not far over it, the run's own size check sees it, and with the setting off nothing changes.</summary>
    [Fact]
    public void TheRun_IsChargedForTheWeights_BeforeTheyExist()
    {
        var p = TwoLevel(10e9);
        var mesh = SurfaceMesher.Mesh(p, PlanarLineFixtures.Coarse).Mesh;
        var on = Fast with { ReuseViaWeights = true };
        Assert.Equal(0, PlanarFill.ViaWeightBytes(mesh, Fast));
        long bound = PlanarFill.ViaWeightBytes(mesh, on);
        long held = PlanarFill.BuildCores(mesh, on).ViaWeights.Bytes;
        output.WriteLine($"N = {mesh.Bases.Count}: the weights hold {held} B, charged {bound} B ({(double)bound / held:F2}x)");
        Assert.InRange(bound, held, 2 * held);

        // The run's own question about its size: the same mesh, the same answer, plus the weights when they are kept.
        long Asked(PlanarFillSettings fill)
        {
            PlanarRunSize? seen = null;
            var st = new PlanarSolveSettings(Deembed: false) { Fill = fill, Admit = size => { seen = size; return "stop"; } };
            PlanarPort Port(int k, double x, PlanarPortSide side) => new(k, new EmPoint(x, 50e-6), side, 50.0, LayerIndex: 1);
            Assert.Throws<PlanarRunDeclinedException>(() => new PlanarKernel().Solve(
                p, PlanarLineFixtures.Coarse, [Port(1, 0, PlanarPortSide.MinX), Port(2, 100e-6, PlanarPortSide.MaxX)], [10e9], st));
            return seen!.DenseResidentBytes!.Value;
        }
        long off = Asked(Fast), kept = Asked(on);
        output.WriteLine($"the run asked about {off} B off and {kept} B on");
        Assert.True(kept > off, "the run's size check does not count the weights");
    }
}

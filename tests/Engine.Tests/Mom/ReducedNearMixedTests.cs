// PlanarFillSettings.ReducedNearMixed: a grid via's near entries against a whole horizontal half are one integral over
// the two cells' offset (PlanarMixedReduced.cs) rather than a graded four-dimensional rule. Off is the direct path bit for
// bit; on, the via × horizontal block agrees with a refined direct rule as closely as the shipped direct rule does.

using System.Diagnostics;
using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class ReducedNearMixedTests(ITestOutputHelper output)
{
    // Two levels of one strip joined along its length by a via: a stacked line, where every via cell is near the
    // rooftops of both levels.
    private static PlanarProblem StackedLine(double fHz)
    {
        var stack = LayerStacks.MmicTwoLevel;
        var lower = new PlanarConductorLayer("M1", [PlanarLineFixtures.Rect(0, 0, 60e-6, 10e-6)], 4.1e7, 2e-6, stack.InterfaceZ[1]);
        var upper = new PlanarConductorLayer("M2", [PlanarLineFixtures.Rect(0, 0, 60e-6, 10e-6)], 4.1e7, 3e-6, stack.TopZ);
        var via = new PlanarVia(0, 1, [PlanarLineFixtures.Rect(10e-6, 2e-6, 50e-6, 8e-6)], 4.1e7);
        return new PlanarProblem([lower, upper], GroundedSlab.GaAsStarter, fHz, null, stack, [via]);
    }

    private (Mat<Complex> Z, double Seconds) Fill(PlanarProblem p, PlanarMesh mesh, PlanarFillSettings st, double f)
    {
        var sw = Stopwatch.StartNew();
        var cores = PlanarFill.BuildCores(mesh, st);
        var set = new PlanarKernelSet(new LayeredSpectralGreens(p.EffectiveStack, f), st.Order);
        var z = PlanarFill.FillMultiLevel(cores, set.For(cores), PlanarLevels.From(p), 2 * Math.PI * f);
        return (z, sw.Elapsed.TotalSeconds);
    }

    [Fact]
    public void OnAStackedLine_TheViaBlockIsTheDirectRulesIntegral()
    {
        const double f = 10e9;
        var p = StackedLine(f);
        var mesh = SurfaceMesher.Mesh(p, PlanarLineFixtures.Coarse).Mesh;
        var b = mesh.Bases;
        var vert = Enumerable.Range(0, b.Count).Where(i => b[i].Direction == PlanarBasisDirection.Z).ToArray();
        var hor = Enumerable.Range(0, b.Count).Where(i => b[i].Direction != PlanarBasisDirection.Z).ToArray();
        Assert.NotEmpty(vert);

        Assert.False(PlanarFillSettings.Default.ReducedNearMixed);
        var st = PlanarFillSettings.Default with { NearNodes = 4 };   // the direct rule's cost goes as its fourth power
        var (off, tOff) = Fill(p, mesh, st, f);
        var (on, tOn) = Fill(p, mesh, st with { ReducedNearMixed = true }, f);

        double scale = 0, worst = 0, rest = 0;
        for (int i = 0; i < b.Count; i++)
            for (int j = 0; j <= i; j++)
            {
                bool mixed = vert.Contains(i) != vert.Contains(j);
                if (mixed) { scale = Math.Max(scale, off[i, j].Magnitude); worst = Math.Max(worst, (on[i, j] - off[i, j]).Magnitude); }
                else rest = Math.Max(rest, (on[i, j] - off[i, j]).Magnitude);
            }
        output.WriteLine($"N = {b.Count}, {vert.Length} vertical; fill {tOff:F2} s direct, {tOn:F2} s reduced; " +
                         $"via block worst |ΔZ| {worst / scale:E2} of its largest entry");
        Assert.True(worst > 0, "the switch on changed nothing: the reduced rule is not on the path");
        Assert.True(worst <= 1e-8 * scale, $"{worst / scale:E2}");
        Assert.Equal(0, rest);
    }
}

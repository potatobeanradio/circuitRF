// BST-7 Part B — the via span pairs past G_A^zz's validated range take the direct kernel; every other pair keeps the fit
// (docs/briefs/brief-bst-7-ground-vias-far-apart.md, owner's decision (b)). One test per claim; no timing. The measurement
// behind it is src/Engine/Mom/RESOLVED.md §BST-7 (tools/PcmBandSpike --bst7).

using System.Numerics;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst7DirectVerticalTests(ITestOutputHelper output)
{
    private const double Gold = 4.1e7;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);
    private static PlanarPolygon Circle(double cx, double cy, double r, int n = 32) =>
        new([.. Enumerable.Range(0, n).Select(k => P(cx + r * Math.Cos(2 * Math.PI * k / n), cy + r * Math.Sin(2 * Math.PI * k / n)))]);

    private static LayerStack Stack => new(Termination.Pec,
        [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, EmMaterial.Air)], Termination.Air);

    private static readonly PlanarVerticalSpanPair ViaWithVia  = PlanarVerticalSpanPair.Of(0, 100e-6, 0, 100e-6);
    private static readonly PlanarVerticalSpanPair ViaWithPost = PlanarVerticalSpanPair.Of(0, 100e-6, 100e-6, 106e-6);

    /// <summary>A stacked line <paramref name="lengthUm"/> long on Metal1 (100 µm) and Metal2 (106 µm) over 100 µm of GaAs,
    /// with a 60 µm backside via (a 32-gon) under a 120 µm Metal1 pad at each x in <paramref name="viasAtUm"/>, as F5 places
    /// them.</summary>
    private static PlanarProblem Line(double lengthUm, params double[] viasAtUm)
    {
        var m1 = new List<PlanarPolygon> { Rect(0, -10, lengthUm, 10) };
        var vias = new List<PlanarVia> { new(0, 1, [Rect(2, -8, lengthUm - 2, 8)], Gold) };
        foreach (double x in viasAtUm)
        {
            m1.Add(Rect(x - 60, 250, x + 60, 370));
            vias.Add(new PlanarVia(PlanarVia.GroundTerminal, 0, [Circle(x, 310, 30)], Gold));
        }
        return new([new PlanarConductorLayer("Metal1", m1, Gold, 3e-6, 100e-6),
                    new PlanarConductorLayer("Metal2", [Rect(0, -10, lengthUm, 10)], Gold, 3e-6, 106e-6)],
                   GroundedSlab.GaAsStarter, 30e9, null, Stack, vias);
    }

    private static PlanarMesh Mesh(PlanarProblem p, PlanarBoundaryCells cells = PlanarBoundaryCells.Staircase) =>
        SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 2)
                              { BoundaryCells = cells },
                           PlanarEdgeReference.LocalConductorWidth).Mesh;

    [Fact]
    public void InsideTheRange_NoPairTakesTheDirectKernel()
    {
        // R-bst7-1 — nothing reaches the fill: its settings are the ones it always had, so its matrix is.
        var p = Line(2000, 60, 1940);
        var r = PlanarSolve.VerticalRange(p, Mesh(p), 10e9);
        Assert.True(r.Verdict.Ok, r.Verdict.Reason);
        Assert.Null(r.DirectPairs);
        Assert.Equal(0, r.DirectSecondsPerPoint);
        Assert.DoesNotContain(r.Notes, n => n.Text.Contains("direct Sommerfeld integration", StringComparison.Ordinal));
    }

    [Fact]
    public void BacksideViasFarApart_TakeTheDirectKernel_ThePostsKeepTheFit_AndTheNoteNamesThemAndTheirCost()
    {
        // R-bst7-2 — F5's shape at 30 GHz: the vias 1.88 mm apart (ρ/λ 0.19) and each 1.9 mm from the far posts; the posts
        // among themselves are inside BST-6's half wavelength.
        var p = Line(2000, 60, 1940);
        var r = PlanarSolve.VerticalRange(p, Mesh(p), 30e9);
        Assert.True(r.Verdict.Ok, r.Verdict.Reason);
        Assert.True(r.DirectPairs!.SetEquals([ViaWithVia, ViaWithPost]));

        var note = Assert.Single(r.Notes, n => n.Text.Contains("direct Sommerfeld integration", StringComparison.Ordinal));
        output.WriteLine(note.Text);
        Assert.Contains("the vias to the ground plane (up to 100 µm) with each other", note.Text, StringComparison.Ordinal);
        Assert.Contains("the vias to the ground plane (up to 100 µm) with the vias from 100 µm to 106 µm", note.Text, StringComparison.Ordinal);
        Assert.Contains("a frequency for the tables", note.Text, StringComparison.Ordinal);
        Assert.Equal(PlanarSolve.DirectVerticalPlan(p, Mesh(p), 30e9, PlanarFillSettings.Default).Sum(x => x.EstimatedSeconds),
                     r.DirectSecondsPerPoint);
    }

    [Fact]
    public void DirectVerticalKernel_StillTakesEveryPair()
    {
        var p = Line(2000, 60, 1940);
        var r = PlanarSolve.VerticalRange(p, Mesh(p), 30e9, PlanarFillSettings.Default with { DirectVerticalKernel = true });
        Assert.True(r.Verdict.Ok, r.Verdict.Reason);
        Assert.Null(r.DirectPairs);
        Assert.Contains(r.Notes, n => n.Text.Contains("DirectVerticalKernel on", StringComparison.Ordinal));
    }

    [Fact]
    public void PastTheAffordableCost_TheRefusalNamesTheCost_AndTheRemediesCheapestFirst()
    {
        // R-bst7-3 — 65,536 samples a table puts two pairs past MaxDirectVerticalSecondsPerPoint.
        var p = Line(2000, 60, 1940);
        var r = PlanarSolve.VerticalRange(p, Mesh(p), 30e9, PlanarFillSettings.Default with { VerticalTableSamples = 1 << 16 });
        Assert.False(r.Verdict.Ok);
        string why = r.Verdict.Reason!;
        output.WriteLine(why);
        Assert.Contains("would cost about", why, StringComparison.Ordinal);
        int top = why.IndexOf("A sweep top of", StringComparison.Ordinal);
        int direct = why.IndexOf("setting DirectVerticalKernel", StringComparison.Ordinal);
        int closer = why.IndexOf("bringing the vias closer together", StringComparison.Ordinal);
        Assert.True(top >= 0 && top < direct && direct < closer, why);
    }

    // 7.7 s alone in Debug, most of it the kernel set's own fit: past the routine tier's ~5 s.
    [Trait("Category", "Benchmark")]
    [Fact]
    public void ThePairsListedFillFromTheDirectKernel_ThoseNotListedFromTheFit_OnAWall()
    {
        // The fill reads the list per span pair. Asked on a wall (Band, where a round backside via is one), because
        // PlanarWallFill.WallEntries took the fit whatever the settings said before BST-7; the grid's ZzTerms asks the same
        // TakesDirectVertical. One pad and its via, one z node and 8 samples, so the fill is small; listing the pair it
        // has, or one it has not, is the claim.
        const PlanarBoundaryCells cells = PlanarBoundaryCells.Band;
        var p = new PlanarProblem([new PlanarConductorLayer("Metal1", [Rect(0, 0, 120, 120)], Gold, 3e-6, 100e-6)],
                                  GroundedSlab.GaAsStarter, 30e9, null, Stack,
                                  [new PlanarVia(PlanarVia.GroundTerminal, 0, [Circle(60, 60, 30)], Gold)]);
        var mesh = PlanarLocalGridFill.ForFill(Mesh(p, cells));
        Assert.Contains(mesh.Bases, b => b.IsWall);
        const double f = 30e9;
        var baseSt = PlanarFillSettings.Default with { VerticalTableSamples = 8, ViaZNodes = 1 };
        int[] ix = [.. Enumerable.Range(0, mesh.Bases.Count).Where(k => mesh.Bases[k].Direction == PlanarBasisDirection.Z)];

        // One kernel set for all four fills: it caches the direct tables, so they are integrated once.
        var levels = PlanarLevels.From(p);
        var greens = new PlanarKernelSet(new LayeredSpectralGreens(p.EffectiveStack, f), baseSt.Order);

        Complex[] Zz(PlanarFillSettings st)
        {
            var cores = PlanarBandFill.BuildCores(mesh, st);
            var sys = PlanarSystem.BuildMultiLevel(cores, greens.For(cores.GridCores), levels, 2 * Math.PI * f);
            return [.. from a in ix from c in ix where c <= a select sys.Lower[a, c]];
        }

        var fit      = Zz(baseSt);
        var all      = Zz(baseSt with { DirectVerticalKernel = true });
        var listed   = Zz(baseSt with { DirectVerticalSpanPairs = new HashSet<PlanarVerticalSpanPair> { ViaWithVia } });
        var unlisted = Zz(baseSt with { DirectVerticalSpanPairs = new HashSet<PlanarVerticalSpanPair> { ViaWithPost } });
        Assert.Equal(all, listed);
        Assert.Equal(fit, unlisted);
        Assert.NotEqual(fit, all);
        output.WriteLine($"N {mesh.Bases.Count}, {ix.Length} vertical");
    }
}

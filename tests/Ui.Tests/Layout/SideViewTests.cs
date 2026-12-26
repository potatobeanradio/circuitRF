// The side view, on the two boards of the "Flip Chip" example. Stack: three layers of parts on bumps, both bumped rows at y = ±900 µm. Compare: a
// die wired to its lines at y = 900 µm and the same die face down on bumps at y = -900 µm.

using CircuitRF.Design.Layout.SideView;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.Layout;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using CircuitRF.WBond;
using SkiaSharp;
using Xunit;

namespace CircuitRF.Ui.Tests.Layout;

public sealed class SideViewTests
{
    private const double Um = 1e-6;

    private static string Clay(string cell)
        => Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Flip Chip", cell, "layout", cell + ".clay");

    private static LayoutSideView Read(string cell, LayoutView? view = null, WBondDesign? wires = null)
    {
        using var generated = GeneratedCellsRun.Prepare(Clay(cell));
        return LayoutSideView.Build(Clay(cell), view ?? LayoutPersistence.LoadFromFile(Clay(cell)), wires, null);
    }

    private static double Top(IEnumerable<SidePiece> of) => of.SelectMany(p => p.Rings).SelectMany(r => r).Max(q => q.Y);
    private static double Bottom(IEnumerable<SidePiece> of) => of.SelectMany(p => p.Rings).SelectMany(r => r).Min(q => q.Y);

    [Theory, InlineData("Stack"), InlineData("Compare")]
    public void ItStartsAtTheCutThroughTheMostBumps(string cell)
    {
        var side = Read(cell);
        int most = side.Items.Where(i => i.Kind == SideViewKind.Bump)
            .SelectMany(i => new[] { side.AlongX((i.Box.Y0 + i.Box.Y1) / 2), side.AlongY((i.Box.X0 + i.Box.X1) / 2) }).Max(side.BumpsMet);
        Assert.True(most >= 3);
        Assert.Equal(most, side.BumpsMet(side.DefaultCut()));
    }

    [Fact]
    public void EachPartStandsOnItsBumps()
    {
        var side = Read("Stack");
        var met = side.At(side.AlongX(900 * Um));
        foreach (var (part, under) in new[] { ("PKG1/U1", "PKG1"), ("PKG1/U1/D1", "PKG1/U1") })
        {
            var bumps = met.Where(p => p.Item.Part == part && p.Item.Kind == SideViewKind.Bump).ToList();
            Assert.NotEmpty(bumps);
            // They fill the gap between what the part stands on and the part.
            Assert.Equal(Top(met.Where(p => p.Item.Part == under && p.Item.Kind == SideViewKind.Metal)), Bottom(bumps), 7);
            Assert.True(Bottom(met.Where(p => p.Item.Part == part && p.Item.Kind == SideViewKind.Dielectric)) >= Top(bumps) - 20 * Um);
        }
    }

    [Fact]
    public void BondWiresAreShown_FaintWhereTheCutMissesThem()
    {
        var side = Read("Compare");
        bool Wire(SidePiece p) => p.Item.Kind == SideViewKind.Wire;
        var through = side.At(side.AlongX(900 * Um));
        Assert.Equal(2, through.Where(Wire).Select(p => p.Item.Wire).Distinct().Count());
        Assert.All(through.Where(Wire), p => Assert.False(p.Beyond));
        Assert.True(Top(through.Where(Wire)) > Top(through.Where(p => p.Item.Part == "D1")) + 100 * Um);
        Assert.All(side.At(side.AlongX(-900 * Um)).Where(Wire), p => Assert.True(p.Beyond));

        // Across a wire, at its foot on the die: on its way down to the board it is behind the die, which is painted over it.
        var across = side.At(side.AlongY(-500 * Um));
        var down = Assert.Single(across.Where(p => Wire(p) && p.Behind && p.Width > 0));
        Assert.False(down.Beyond);
        Assert.True(across.ToList().IndexOf(down) < across.ToList().FindIndex(p => p.Item.Part == "D1"));
        Assert.All(through.Where(p => Wire(p) && p.Width > 0), p => Assert.False(p.Behind));

        // The wires as they are in the editor, not as last saved.
        Assert.DoesNotContain(Read("Compare", wires: new WBondDesign()).Items, i => i.Kind == SideViewKind.Wire);
    }

    [Fact]
    public async Task WhereItCutsIsKeptInTheLayout_OnceItIsMoved()
    {
        using var generated = GeneratedCellsRun.Prepare(Clay("Stack"));
        var vm = new LayoutEditorViewModel(LayoutPersistence.LoadFromFile(Clay("Stack")), Clay("Stack"));
        Assert.Null(vm.SideCutNow);
        vm.ShowSideView = true;
        await vm.SideViewRead;
        Assert.Equal(900 * Um, vm.SideCutNow!.Value.From.Y, 9);
        Assert.False(vm.IsDirty);
        Assert.DoesNotContain("SideCut", LayoutPersistence.Serialize(vm.Model));

        vm.CommitSideCutPosition("250 um");
        Assert.True(vm.IsDirty);
        var again = new LayoutEditorViewModel(LayoutPersistence.Deserialize(LayoutPersistence.Serialize(vm.Model)), Clay("Stack")) { ShowSideView = true };
        await again.SideViewRead;
        Assert.Equal(250 * Um, again.SideCutNow!.Value.From.Y, 9);

        vm.MoveSideCut(new() { Line = [0, 0, 300_000, 400_000] });
        Assert.Equal([0, 0, 300_000, 400_000], LayoutPersistence.Deserialize(LayoutPersistence.Serialize(vm.Model)).SideCut!.Line!);
        vm.CommitSideCutPosition("");
        Assert.Equal(900 * Um, vm.SideCutNow!.Value.From.Y, 9);
    }

    [Fact]
    public void ACopyWithNoBackground_IsClearAroundTheParts_AndInACavity()
    {
        static SidePiece Block(SideViewKind kind, double x0, double x1, double z0, double z1, int order)
        {
            var shape = new Em3dBox(new(x0 * Um, 0, z0 * Um), new(x1 * Um, 1, z1 * Um));
            return new(new("lid", "", "Alumina", kind, shape, order, Em3dProblem.Bounds(shape)), [[new(x0 * Um, z0 * Um), new(x1 * Um, z0 * Um), new(x1 * Um, z1 * Um), new(x0 * Um, z1 * Um)]]);
        }
        // One micrometer to a pixel, 100 wide and high beside the ruler.
        LayoutViewport to = new(0, 0, 1e-3, 100, 100);
        var frame = new SideViewFrame([Block(SideViewKind.Dielectric, 10, 90, 10, 90, 1), Block(SideViewKind.Air, 30, 70, 30, 70, 2)], to, to, 0, 0, 1000, LayoutUnit.Um, false, null, null);
        using var picture = new SKBitmap(126, 100);
        using (var canvas = new SKCanvas(picture)) { canvas.Clear(SKColors.Transparent); SideViewRenderer.Draw(canvas, (126, 100), frame, LayoutRenderTheme.Light, paper: false); }
        byte At(int x, int y) => picture.GetPixel(26 + x, y).Alpha;
        Assert.Equal((0, 255, 0), (At(4, 50), At(20, 50), At(50, 50)));
    }

    [Fact]
    public async Task AZoomBox_FramesWhatWasDrawnRound_AndTheLayoutStaysLinedUp()
    {
        RailRf.RailBoardViewTests.CursorFactoryShim.Install();
        using var generated = GeneratedCellsRun.Prepare(Clay("Stack"));
        var vm = new LayoutEditorViewModel(LayoutPersistence.LoadFromFile(Clay("Stack")), Clay("Stack")) { ShowSideView = true };
        await vm.SideViewRead;
        var plan = new LayoutCanvas { ViewModel = vm };
        var side = new SideViewCanvas { Plan = plan };
        plan.Measure(new(800, 400)); plan.Arrange(new(0, 0, 800, 400));
        side.Measure(new(800, 150)); side.Arrange(new(0, 0, 800, 150));
        side.Recut();
        side.Fit();
        var before = side.Frame()!;
        double x0 = before.Along.ScreenToWorldX(300 - SideViewRenderer.Left), z1 = before.Up.ScreenToWorldY(20);

        side.ZoomTo(new(300, 20, 200, 60));
        var after = side.Frame()!;
        Assert.Equal((0, 0), (Math.Round(after.Along.WorldToScreenX(x0), 3), Math.Round(after.Up.WorldToScreenY(z1), 3)));
        Assert.Equal(after.Along.Zoom, plan.CurrentZoom);
        Assert.Equal(after.Along.PanX, plan.CurrentPanX);

        side.Fit();
        Assert.Equal((before.Along.Zoom, before.Up.Zoom, before.Up.PanY), (side.Frame()!.Along.Zoom, side.Frame()!.Up.Zoom, side.Frame()!.Up.PanY));
    }
}

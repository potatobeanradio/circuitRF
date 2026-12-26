// The next point of a drawing tool, typed: absolute, "@" relative to the previous point, "<" an angle.

using Avalonia.Input;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.ViewModels;
using static CircuitRF.Ui.Layout.LayoutEditorViewModel;

namespace CircuitRF.Ui.Tests.Layout;

public sealed class LayoutTypedPointTests
{
    // 1 um grid, so 0.5 shows that a typed point is not snapped.
    private static LayoutEditorViewModel Vm(Tool tool) =>
        new(new LayoutView { DbuPerMicron = 1000, DisplayUnit = LayoutUnit.Um, SnapDbu = 1000 }) { ActiveTool = tool };

    /// <summary>The keys of a CAD user: characters into the canvas or the box, "\n" for Enter.</summary>
    private static void Type(LayoutEditorViewModel vm, string keys)
    {
        foreach (char c in keys)
            if (c == '\n') vm.OnKeyDown(Key.Enter, KeyModifiers.None);
            else vm.OnTextInput(c.ToString());
    }

    [Theory]
    [InlineData("2.5,-3\n10,6\n", 2_500, -3_000, 10_000, 6_000)]      // absolute, both corners
    [InlineData("2.5,-3\n@10,6\n", 2_500, -3_000, 12_500, 3_000)]     // its size
    [InlineData("1,1\n@-4,-1mm\n", -3_000, -999_000, 1_000, 1_000)]   // the other way, with a unit
    public void ARectangle(string keys, long x1, long y1, long x2, long y2)
    {
        var vm = Vm(Tool.Rect);
        Type(vm, keys);
        var r = Assert.IsType<RectShape>(Assert.Single(vm.Model.Shapes));
        Assert.Equal((x1, y1, x2, y2), (r.X1, r.Y1, r.X2, r.Y2));
        Assert.False(vm.TypedPointOpen);
    }

    [Theory]
    [InlineData("0,0\n10,0\n10,5\n\n")]           // Enter with no box open finishes, as with the mouse
    [InlineData("0,0\n@10,0\n@5<90\n0,0\n")]      // or the first vertex again
    public void APolygonWithoutTheMouse(string keys)
    {
        var vm = Vm(Tool.Polygon);
        Type(vm, keys);
        Assert.Equal([0, 0, 10_000, 0, 10_000, 5_000], Assert.IsType<PolygonShape>(Assert.Single(vm.Model.Shapes)).Xy);
    }

    [Fact]
    public void ACircleTakesOneNumberForItsRadius()
    {
        var vm = Vm(Tool.Circle);
        Type(vm, "3,4\n10,6\n");
        Assert.Empty(vm.Model.Shapes);                        // never a radius of 10.6
        Assert.True(vm.TypedNoteIsError);
        vm.OnKeyDown(Key.Escape, KeyModifiers.None);
        Type(vm, "2.5\n");
        var c = Assert.IsType<CircleShape>(Assert.Single(vm.Model.Shapes));
        Assert.Equal((3_000, 4_000, 2_500), (c.Cx, c.Cy, c.R));
    }

    [Fact]
    public void AnEmptyFieldFollowsTheMouse_AndATypedOneStays()
    {
        var vm = Vm(Tool.Rect);
        Type(vm, "0,0\n7.5");
        vm.OnPointerMoved(20_200, 9_100, false, KeyModifiers.None);
        var ghost = Assert.IsType<RectShape>(vm.Overlay.InProgressPrimitive);
        Assert.Equal((7_500, 9_000), (ghost.X2, ghost.Y2));

        // Esc goes back to the mouse, with the shape still being drawn; a second one gives it up.
        vm.OnKeyDown(Key.Escape, KeyModifiers.None);
        Assert.True(vm.IsDrawingRect);
        Assert.Equal(20_000, Assert.IsType<RectShape>(vm.Overlay.InProgressPrimitive).X2);
        vm.OnKeyDown(Key.Escape, KeyModifiers.None);
        Assert.Empty(vm.Model.Shapes);
        Assert.Equal(Tool.Select, vm.ActiveTool);
    }

    [Fact]
    public void AShapesFirstPointCanCountFromTheLastOnePlaced()
    {
        var vm = Vm(Tool.Ruler);
        Type(vm, "@1,1\n");
        Assert.True(vm.TypedNoteIsError);                     // nothing placed yet to count from
        vm.OnKeyDown(Key.Escape, KeyModifiers.None);
        Type(vm, "5,5\n@10,0\n@0,2\n@0,8\n");
        Assert.Equal([(5_000, 5_000, 15_000, 5_000), (15_000, 7_000, 15_000, 15_000)],
                     vm.Model.Rulers.Select(r => (r.X1, r.Y1, r.X2, r.Y2)));
    }

    [Fact]
    public void NothingIsTypedWithSelect_NorForAPort()
    {
        foreach (var tool in new[] { Tool.Select, Tool.Port })
        {
            var vm = Vm(tool);
            Type(vm, "@5");
            Assert.False(vm.TypedPointOpen);
        }
    }

    [Fact]
    public void ADoubleClickIsOnTheShapeItsFirstClickSelected()
    {
        var vm = Vm(Tool.Select);
        vm.Model.Shapes.Add(new RectShape { X1 = 0, Y1 = 0, X2 = 100_000, Y2 = 100_000 });
        vm.Model.Shapes.Add(new CircleShape { Cx = 50_000, Cy = 50_000, R = 20_000 });   // on top
        foreach (int click in new[] { 1, 2 })
        {
            vm.OnPointerPressed(55_000, 52_000, KeyModifiers.None, click, 100);
            if (click == 1) vm.OnPointerReleased(55_000, 52_000, KeyModifiers.None);
        }
        Assert.True(vm.SelectDoubleClickedShape());
        Assert.Equal([1], vm.SelectedIndices);

        var panel = new LayoutShapePropertiesViewModel();
        panel.SetContext(vm);
        Assert.Equal(("CircleX", "50"), (panel.FirstCoordinateKey, panel.CircleXText));
        panel.CommitField("CircleX", "12.5");
        Assert.Equal(12_500, ((CircleShape)vm.Model.Shapes[1]).Cx);
    }

    [Fact]
    public void AFieldLeftAsItWasMovesNothing()
    {
        var vm = Vm(Tool.Select);
        vm.Model.DisplayUnit = LayoutUnit.Inch;               // four decimals of an inch are 2.54 um
        vm.Model.Shapes.Add(new RectShape { X1 = 1_111, Y1 = 0, X2 = 50_000, Y2 = 50_000 });
        vm.OnPointerPressed(20_000, 20_000, KeyModifiers.None, 1, 100);
        vm.OnPointerReleased(20_000, 20_000, KeyModifiers.None);
        var panel = new LayoutShapePropertiesViewModel();
        panel.SetContext(vm);
        panel.CommitField("RectX", panel.RectXText);
        Assert.Equal(1_111, ((RectShape)vm.Model.Shapes[0]).X1);
    }
}

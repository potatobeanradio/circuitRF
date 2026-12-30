using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drawings;
using Xunit;

namespace CircuitRF.Ui.Tests.Render;

/// <summary><c>render --drawing die-section</c>: where a die is cut.</summary>
public class DieSectionTests
{
    [Fact]
    public void TheCut_RunsInAStraightWireWithViasUnderIt_AndOtherwiseThroughTheMiddleRow()
    {
        static (double, double)[] Box(double x0, double y0, double x1, double y1) => [(x0, y0), (x1, y0), (x1, y1), (x0, y1)];
        static SectionWire Wire(double y0, double y1) => new("G", 0.025, [(0.1, y0, 0.1), (-0.5, y1, 0)], false);
        SectionLevel vias = new("Bar", StackupKind.Via, 0, -0.1, [Box(0.1, 0, 0.2, 0.6), Box(0.4, 0, 0.5, 0.6), Box(2, 0, 2.1, 0.6)]);
        DieSection Die(params SectionWire[] wires) => new("X", new(0, 0, 0.7, 0.6), 0.1, true, [vias], wires, SheetUnit.Mm, (0, 0));

        Assert.Equal(2, Die().Under(vias).Count);                                   // the third is beside the die
        Assert.Equal(0.2, Die(Wire(0.2, 0.2), Wire(0.3, 0.4)).At(true), 9);         // the second is nearer, and slants out of the cut
        Assert.Equal(0.3, Die(Wire(0.2, 0.3)).At(true), 9);
        Assert.Equal(0.45, Die(Wire(0.2, 0.2)).At(false), 9);
    }
}

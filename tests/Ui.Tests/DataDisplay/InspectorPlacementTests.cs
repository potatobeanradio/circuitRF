using Avalonia;
using CircuitRF.Ui.DataDisplay.Controls;
using Xunit;

namespace CircuitRF.Ui.Tests.DataDisplay;

/// <summary>The flyout inspector opens beside the part of its plot that is on screen, never across the canvas.</summary>
public class InspectorPlacementTests
{
    private static readonly Size Canvas = new(1200, 800);

    [Fact]
    public void RightOfThePlot_WhereItFits()
        => Assert.Equal(new Point(500, 100), PlotControl.InspectorTopLeft(new Rect(100, 100, 400, 300), Canvas, 450));

    [Fact]
    public void PlotHangingOffTheRight_OpensLeftOfItsVisiblePart()
        => Assert.Equal(new Point(450, 100), PlotControl.InspectorTopLeft(new Rect(900, 100, 600, 300), Canvas, 450));

    [Fact]
    public void PlotHangingOffTheTopLeft_OpensBesideWhatIsSeen_AtTheTop()
        => Assert.Equal(new Point(300, 0), PlotControl.InspectorTopLeft(new Rect(-200, -150, 500, 400), Canvas, 450));

    [Fact]
    public void WideVisiblePlot_SitsAgainstTheEdgeWithMoreRoom()
        => Assert.Equal(new Point(750, 50), PlotControl.InspectorTopLeft(new Rect(100, 50, 1000, 300), Canvas, 450));
}

using System;
using System.Numerics;
using CircuitRF.Design.Smith;
using CircuitRF.Ui.DataDisplay.Controls;
using SkiaSharp;

namespace CircuitRF.Ui.Matching;

/// <summary>
/// The Match Designer Smith panel's chrome: the Smith Chart tool's arrowheads and load labels, and
/// the node callouts. Draw-only — the panel has nothing to drag; the Smith Chart tool is where a
/// node is dragged.
/// </summary>
public sealed class MatchSmithOverlay(MatchDesignerViewModel vm) : IPlotOverlay
{
    /// <inheritdoc/>
    public void Draw(SKCanvas canvas, TransformSet tf, RenderTheme theme)
        => CaptureFrame()(canvas, tf, theme);

    /// <inheritdoc/>
    public Action<SKCanvas, TransformSet, RenderTheme> CaptureFrame()
    {
        var scene    = vm.SmithScene;
        var design   = vm.SmithPanelDesign;
        var callouts = vm.SmithCallouts;
        bool ohms    = vm.SmithCalloutsInOhms;
        if (design is null) return static (_, _, _) => { };

        var inputs = SmithChromeInputs.From(scene, design);
        double z0  = design.Chart.Z0Ohm;
        return (canvas, tf, theme) =>
        {
            SmithChartChrome.Draw(canvas, tf, theme, scene, inputs, SmithChromeState.None);
            SmithNodeCallouts.Draw(canvas, tf, theme, scene, z0, callouts, ohms, markNodes: true);
        };
    }

    public object? HitTest(double canvasX, double canvasY, TransformSet tf) => null;
    public void DragBegin(object handle) { }
    public void DragTo(Complex gammaWorld) { }
    public void DragEnd(bool cancelled) { }
}

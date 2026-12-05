using System;
using System.Linq;
using CircuitRF.Design.Smith;
using CircuitRF.Render.Smith;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.Matching;

/// <summary>
/// The Smith panel: the applied solution's path on a Smith chart, one curve per element, and the
/// cascade the "Open in Smith Chart" button hands to the Smith Chart tool.
/// </summary>
/// <remarks>
/// <para><b>Nothing here draws.</b> The cascade is <see cref="SmithMatchCascade"/>'s, the scene, the
/// traces and the band-edge paths are <see cref="SmithPlotBuilder"/>'s, and the arrows and node
/// callouts are <see cref="SmithChartChrome"/>'s and <see cref="SmithNodeCallouts"/>' — the Smith
/// Chart tool's own, so the panel and the tool cannot draw one network two ways.</para>
///
/// <para><b>Rebuilt on every rebuild of the design</b>, slider drags included: the walk is a few
/// closed-form curves, cheap enough to follow the hand, which is the point of watching it.</para>
///
/// <para>The three options are display state, like <see cref="MatchDesignerSettings"/>: they live
/// as long as the window and are not written into the design.</para>
/// </remarks>
public sealed partial class MatchDesignerViewModel
{
    /// <summary>The container holding <see cref="SmithPlot"/>.</summary>
    public PlotContainerViewModel SmithContainer { get; private set; } = null!;

    /// <summary>The Smith panel's chart.</summary>
    public Plot SmithPlot => SmithContainer.PlotVM.Plot;

    /// <summary>What the panel draws over the chart — arrows, labels and the node callouts.</summary>
    public MatchSmithOverlay SmithOverlay { get; private set; } = null!;

    /// <summary>The cascade the panel last drew, or null when there is no network to draw.</summary>
    public SmithDesign? SmithPanelDesign { get; private set; }

    /// <summary>The evaluation the panel last drew — the traces and the overlay read this one.</summary>
    public SmithChartScene SmithScene { get; private set; } = SmithChartScene.Empty;

    /// <summary>Also draw the path at the outer band edges, dashed.</summary>
    [ObservableProperty] private bool _smithBandEdges;

    /// <summary>What each node's callout says on the panel.</summary>
    [ObservableProperty] private SmithNodeCallout _smithCallouts = SmithNodeCallout.Z;

    /// <summary>Callouts in ohms and siemens rather than normalised to Term 2's resistance.</summary>
    [ObservableProperty] private bool _smithCalloutsInOhms;

    partial void OnSmithBandEdgesChanged(bool value) => UpdateSmith();
    partial void OnSmithCalloutsChanged(SmithNodeCallout value) => SmithContainer.RequestPlotRedraw();
    partial void OnSmithCalloutsInOhmsChanged(bool value) => SmithContainer.RequestPlotRedraw();

    /// <summary>The band centre the ladder resonates at, Hz — where the solid path is drawn.</summary>
    public double SmithCentreHz => _design.Omega0 / (2.0 * Math.PI);

    /// <summary>True when the applied network can be handed to the Smith Chart tool: there is one,
    /// and every value in it is a buildable, non-negative number.</summary>
    public bool CanOpenInSmithChart =>
        _rebuild?.Network is { } n && n.Elements.Count > 0
        && n.Elements.All(e => double.IsFinite(e.Value) && e.Value >= 0 && double.IsFinite(e.DcBlock));

    private void BuildSmithPlot()
    {
        SmithContainer = PlotHost.AddPlot(PlotType.Smith, FreqUnit.GHz,
                                          left: 0, top: 2 * PlotHeight, width: PlotWidth, height: PlotWidth);
        SmithPlotBuilder.Configure(SmithPlot);
        // A read-out, like the two Rect plots: the traces are rebuilt on every edit, so nothing a user
        // added through the inspector would survive the next one.
        SmithPlot.AllowUserTraces = false;
        PlotHost.SelectOnly((PlotContainerViewModel?)null);
        SmithOverlay = new MatchSmithOverlay(this);
    }

    /// <summary>
    /// The applied network as a Smith Chart cascade: Term 1 the generator, Term 2's resistance the
    /// chart's Z₀, the elements in drawing order. Generator rows at the band centre, and at the outer
    /// band edges too when <paramref name="bandEdges"/> — the centre is the middle row either way, so
    /// it is the design frequency. Null when there is no network.
    /// </summary>
    public SmithDesign? BuildSmithDesign(bool bandEdges)
    {
        if (_rebuild?.Network is not { } network) return null;
        double f0 = SmithCentreHz;
        var (lo, hi) = _design.Effective.Outer;
        double[] rows = bandEdges && lo < f0 && f0 < hi ? [lo, f0, hi] : [f0];
        return SmithMatchCascade.FromMatch(MatchLadderLayout.DisplayOrder(network.Elements),
                                           network.R1, network.R2, rows, InstanceName);
    }

    /// <summary>What "Open in Smith Chart" opens: the band edges as generator rows, so the Smith tool
    /// shows the load at the edges as well as at the centre, and the panel's callout choice.</summary>
    public SmithDesign? SmithChartDocumentDesign()
    {
        if (!CanOpenInSmithChart || BuildSmithDesign(bandEdges: true) is not { } d) return null;
        d.Chart.Callouts       = SmithCallouts;
        d.Chart.CalloutsInOhms = SmithCalloutsInOhms;
        if (SmithContainer is not null) d.Chart.Look = SmithPlot.SmithLook;   // and the panel's look
        return d;
    }

    /// <summary>Re-evaluates and refills the panel's chart.</summary>
    public void UpdateSmith()
    {
        if (SmithContainer is null) return;   // still constructing
        var plot = SmithPlot;

        var d = CanOpenInSmithChart ? BuildSmithDesign(SmithBandEdges) : null;
        if (d is null)
        {
            SmithPanelDesign = null;
            SmithScene  = SmithChartScene.Empty;
            plot.Traces.Clear();
        }
        else
        {
            // No grippers: the panel shows the walk, and the Smith Chart tool is where it is dragged.
            d.Chart.ShowGrippers = false;
            // The look is the panel's own (Plot Properties, the chart's menu); Fill puts the design's on.
            d.Chart.Look = plot.SmithLook;
            var canvas = (Math.Max(SmithContainer.Width, 100.0), Math.Max(SmithContainer.Height, 100.0));
            var scene  = SmithPlotBuilder.BuildScene(d, null, canvas, plot.Traces.Count > 0 ? plot.Axes.Window : null);
            SmithPlotBuilder.Fill(plot, scene, d, autoscale: true);
            if (SmithBandEdges && d.Generator.Rows.Count == 3)
            {
                SmithPlotBuilder.AddPathsAt(plot, d, d.Generator.Rows[0].FrequencyHz, canvas);
                SmithPlotBuilder.AddPathsAt(plot, d, d.Generator.Rows[2].FrequencyHz, canvas);
            }
            SmithPanelDesign = d;
            SmithScene  = scene;
        }

        SmithContainer.OnPlotChanged(this, EventArgs.Empty);
        OnPropertyChanged(nameof(SmithPlot));
        OnPropertyChanged(nameof(CanOpenInSmithChart));
        SmithContainer.RequestPlotRedraw();
    }
}

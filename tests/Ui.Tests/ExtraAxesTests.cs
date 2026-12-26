// ================================================================
//  ExtraAxesTests.cs — Y3, Y4 and X2: the axes a rectangular plot
//  has while a trace is drawn against them.
// ================================================================

using System;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using RfCore;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class ExtraAxesTests
{
    /// <summary>1–10 GHz; S11 is −20…−6 dB and S21 is 6…20 dB or so.</summary>
    private static Trace Make(int row, DependentVarFormat y, AxisSlot slot)
    {
        var freqs = Enumerable.Range(1, 10).Select(g => g * 1e9).ToArray();
        var snp   = new SNP(freqs, 2);
        for (int f = 0; f < freqs.Length; f++)
        {
            snp.Matrices[f][0, 0] = Complex.FromPolarCoordinates(0.1 + 0.04 * f, 0.3 * f);
            snp.Matrices[f][1, 0] = Complex.FromPolarCoordinates(2.0 + 0.8 * f, 0.2 * f);
        }
        var t = new Trace(snp, MatrixType.S, row, 0, y) { Slot = slot };
        t.BuildPath(PlotType.Rect, FreqUnit.GHz);
        return t;
    }

    private static Plot PlotOf(params Trace[] traces)
    {
        var plot = new Plot(PlotType.Rect, FreqUnit.GHz);
        foreach (var t in traces) plot.Traces.Add(t);
        plot.SyncAxesInUse();
        plot.SetAxesViewport();
        plot.Autoscale(force: true);
        return plot;
    }

    [Fact]
    public void AnAxisExistsOnlyWhileATraceIsOnIt()
    {
        var t = Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true));
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), t);
        Assert.True(plot.Axes.Y3.Show);
        Assert.True(plot.Axes.X2.Show);
        Assert.False(plot.Axes.Y4.Show);

        t.Slot = default;
        plot.SyncAxesInUse();
        Assert.False(plot.Axes.Y3.Show);
        Assert.False(plot.Axes.X2.Show);
    }

    [Fact]
    public void AutoFitsEachAxisToItsOwnTraces_AndX2DoesNotWidenX()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default),
                          Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y4, X2: true)));
        plot.Axes.X2.Autoscale = false;
        plot.Axes.X2.SetRange(4, 5);
        plot.Autoscale();

        Assert.True(plot.Axes.Window.Bottom < 0, "Y holds S11 alone");
        Assert.True(plot.Axes.Y4.Min > 0 && plot.Axes.Y4.Max > 19, "Y4 holds S21 alone");
        Assert.InRange(plot.Axes.Window.Right, 10, 12);
        Assert.Equal((4.0, 5.0), (plot.Axes.X2.Min, plot.Axes.X2.Max));

        // Pinned, it stays on the same frequencies when the plot's unit changes.
        plot.FreqUnits = FreqUnit.MHz;
        Assert.Equal((4000.0, 5000.0), (plot.Axes.X2.Min, plot.Axes.X2.Max));
    }

    /// <summary>With no trace on Y, X took its range from the window it already had, and grew at every fit.</summary>
    [Theory]
    [InlineData(YAxisId.Y2)]
    [InlineData(YAxisId.Y3)]
    public void WithNoTraceOnY_XStillFramesTheData(YAxisId only)
    {
        var plot = PlotOf(Make(1, DependentVarFormat.Db, new AxisSlot(only)));
        plot.Autoscale(force: true);
        Assert.InRange(plot.Axes.Window.Left, 0, 1);
        Assert.InRange(plot.Axes.Window.Right, 10, 12);
    }

    [Fact]
    public void EverySlotMapsToTheCanvasAndBack()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default),
                          Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true)),
                          Make(1, DependentVarFormat.Phase, new AxisSlot(YAxisId.Y4)));
        plot.Axes.X2.SetRange(4, 5);
        var tf  = PlotRenderer.BuildTransforms(plot, (800, 600));
        var box = PlotRenderer.ViewportClipRect(tf.Viewport, (800, 600));
        foreach (var slot in new[] { default, new AxisSlot(YAxisId.Y3, true), new AxisSlot(YAxisId.Y4) })
        {
            var (x0, _) = plot.Axes.XRange(slot);
            var (y0, _) = plot.Axes.YRange(slot);
            var corner  = tf.ToCanvas(x0, y0, slot);
            Assert.Equal(box.Left, corner.X, 0.01f);
            Assert.Equal(box.Bottom, corner.Y, 0.01f);
            var (x, y) = tf.FromCanvas(corner.X, corner.Y, slot);
            Assert.Equal(x0, x, 3);
            Assert.Equal(y0, y, 3);
        }
    }

    /// <summary>A power sweep on the top axis beside a frequency sweep: it keeps its negative values and its own range when
    /// the frequency unit changes, and what a log axis cannot place is said of the axis it is on.</summary>
    [Fact]
    public void APowerSweepOnTheTopAxis_IsNotAFrequency()
    {
        var pin = new Trace(new SNP([1e9], 2), MatrixType.S, 0, 0, DependentVarFormat.Db, false)
            { CubeName = "Pout", Slot = new AxisSlot(YAxisId.Y2, X2: true) };
        pin.SetCubeData([-20, -10, 0, 10], null, [0.1, 0.5, 1.0, 1.4], "Pin", "dBm", PlotType.Rect, FreqUnit.GHz);
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), pin);
        Assert.True(plot.Axes.X2.Min <= -20);

        plot.Axes.X2.Autoscale = false;
        plot.Axes.X2.SetRange(-20, 10);
        plot.FreqUnits = FreqUnit.MHz;
        Assert.Equal((-20.0, 10.0), (plot.Axes.X2.Min, plot.Axes.X2.Max));

        plot.SetXScale(AxisScale.Log);
        Assert.Null(plot.LogXHiddenPointNote);
        Assert.Contains("3 points", plot.LogX2HiddenPointNote);
    }

    /// <summary>The selection outline and the card take in the top axis's numbers and a label wider than the box.</summary>
    [Fact]
    public void TheOutlineTakesInTheTopAxis()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y, X2: true)));
        double right = PlotCanvasGeometry.CardSpan(plot, 560, 400).Right;
        plot.Axes.X2.LabelOn     = true;
        plot.Axes.X2.Label       = new string('W', 60);
        Assert.True(PlotCanvasGeometry.CardSpan(plot, 560, 400).Right > right + 10);
    }

    /// <summary>A document that uses none of them says nothing about them, so it saves the bytes it did before.</summary>
    [Fact]
    public void TheFileSaysAnAxisOnlyWhenItIsUsed()
    {
        string plain = JsonSerializer.Serialize(new TraceConfig { Slot = new AxisSlot(YAxisId.Y2) });
        Assert.DoesNotContain(nameof(TraceConfig.OuterAxis), plain);
        Assert.DoesNotContain(nameof(TraceConfig.OnX2), plain);
        Assert.Null(ExtraAxisConfig.From(new Axes().Y3));

        var slot = new AxisSlot(YAxisId.Y4, X2: true);
        var read = JsonSerializer.Deserialize<TraceConfig>(JsonSerializer.Serialize(new TraceConfig { Slot = slot }))!;
        Assert.Equal(slot, read.Slot);

        var axis = new Axes().X2;
        axis.SetRange(1, 1.3);
        axis.Autoscale = false;
        axis.Step      = 0.05;
        axis.LabelOn   = true;
        axis.Label     = "Passband";
        var saved = JsonSerializer.Deserialize<ExtraAxisConfig>(JsonSerializer.Serialize(ExtraAxisConfig.From(axis)))!;
        var back  = new Axes().X2;
        Assert.True(saved.ApplyTo(back));
        Assert.Equal((1, 1.3, false, 0.05, "Passband"), (back.Min, back.Max, back.Autoscale, back.Step, back.CustomLabel));
    }

    [Fact]
    public void UndoOfAZoom_PutsBackEveryAxis()
    {
        var display = new DataDisplayViewModel(new DataSourceLibraryViewModel(), addEmptyPlot: false)
        {
            CanvasSizeProvider = () => (800.0, 600.0),
        };
        var container = display.AddPlot(PlotType.Rect);
        display.UndoRedo.Clear();
        var axes = container.PlotVM.Plot.Axes;
        axes.X2.SetRange(1, 10);
        var before = axes.Ranges;
        axes.X2.SetRange(4, 5);
        container.PushAxesWindowChange(before);

        display.UndoRedo.Undo();
        Assert.Equal((1.0, 10.0), (axes.X2.Min, axes.X2.Max));
        display.UndoRedo.Redo();
        Assert.Equal((4.0, 5.0), (axes.X2.Min, axes.X2.Max));
    }

    /// <summary>A count of minor ticks splits the spacing the numbers already had; it never moves them.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void MinorTicks_LeaveTheNumbersWhereTheyWere(int count)
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y2)));
        var axes = plot.Axes;
        var before = axes.Ticks(minorTicks: true);
        foreach (var id in new[] { AxisId.X, AxisId.Y, AxisId.Y2 }) axes.SetLook(id, new AxisLook(null, count));
        var after = axes.Ticks(minorTicks: true);

        Assert.Equal(before.MajorX.Select(v => Math.Round(v, 9)), after.MajorX.Select(v => Math.Round(v, 9)));
        Assert.Equal(before.MajorY.Select(v => Math.Round(v.Primary, 9)), after.MajorY.Select(v => Math.Round(v.Primary, 9)));
        double a = after.MajorX[0], b = after.MajorX[1];
        Assert.Equal(count, after.MinorX.Count(v => v > a && v < b));
        (a, b) = (after.MajorY[0].Primary, after.MajorY[1].Primary);
        Assert.Equal(count, after.MinorY.Count(v => v > a && v < b));
        (a, b) = (after.MajorY[0].Secondary, after.MajorY[1].Secondary);
        Assert.Equal(count, after.MinorY2.Count(v => v > a + 1e-9 && v < b - 1e-9));
    }

    /// <summary>A step typed for Y2 spaces Y2's own numbers, whatever the left axis's grid does.</summary>
    [Fact]
    public void AStepOnY2_SpacesItsNumbers()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y2)));
        plot.Axes.Y2Step = 5;
        var at = plot.Axes.Ticks(minorTicks: false).MajorY.Select(v => v.Secondary).Where(double.IsFinite).ToList();
        Assert.True(at.Count > 1);
        Assert.All(at, v => Assert.Equal(0, Math.IEEERemainder(v, 5), 9));
    }

    /// <summary>Under X, X2's label is below X's and above a legend that is below the plot.</summary>
    [Fact]
    public void X2AtTheBottom_StandsBetweenXsLabelAndTheLegend()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true)));
        plot.CustomXLabel  = "X";
        plot.CustomXLabelOn = true;
        plot.Axes.X2.Label = "X2";
        plot.Axes.X2.LabelOn = true;
        plot.Legend = LegendPlacement.Below;
        (double W, double H) size = (560, 400);

        SkiaSharp.SKRect Label(bool bottom, out SkiaSharp.SKRect x)
        {
            plot.Axes.X2AtBottom = bottom;
            plot.SetAxesViewport();
            var rects = AxesRenderer.ComputeLabelHitRects(plot, size);
            x = rects.XLabel;
            return rects.X2Label;
        }

        Assert.True(Label(bottom: false, out var x1).Bottom < x1.Top, "along the top it is above X's");
        var x2 = Label(bottom: true, out var x3);
        Assert.True(x2.Top >= x3.Bottom, $"X2 {x2} overlaps X {x3}");
        Assert.True(x2.Bottom <= size.H - LegendRenderer.BelowBandPx(plot, size), $"X2 {x2} is in the legend's band");
    }

    /// <summary>What the axis's button sets is saved, and an axis left automatic adds nothing to the file.</summary>
    [Fact]
    public async Task ColourMinorTicksAndSide_AreSavedOnlyWhenSet()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true)));
        Assert.Null(AxesConfig.LooksOf(plot.Axes));

        var limits = new AxesLimitsViewModel(plot, () => { })
        {
            ColorPicker = _ => Task.FromResult<CircuitRF.Design.Theming.Rgba?>(new CircuitRF.Design.Theming.Rgba(0x11, 0x22, 0x33, 0xff)),
        };
        var x2 = limits.ExtraAxes.Single(r => r.Name == "X2").Look;
        x2.PutAtBottomCommand.Execute(null);
        await x2.PickColorCommand.ExecuteAsync(null);
        limits.YLook.MinorText = "3";
        limits.YLook.MinorText = "3x";          // not a count: nothing changes
        limits.XLook.MinorText = "4";
        limits.XLook.MinorText = "";            // back to automatic

        var json = JsonSerializer.Serialize(new AxesConfig { Looks = AxesConfig.LooksOf(plot.Axes), X2AtBottom = plot.Axes.X2AtBottom });
        var axes = new Axes();
        JsonSerializer.Deserialize<AxesConfig>(json)!.ApplyLooks(axes);
        Assert.True(axes.X2AtBottom);
        Assert.Equal(new AxisLook(new SkiaSharp.SKColor(0x11, 0x22, 0x33), null), axes.Look(AxisId.X2));
        Assert.Equal(new AxisLook(null, 3), axes.Look(AxisId.Y));
        Assert.Equal(default, axes.Look(AxisId.X));
        Assert.Equal(2, AxesConfig.LooksOf(axes)!.Count);
    }

    /// <summary>X2 in part of the width: its range fills that part, and a point outside the part is not drawn.</summary>
    [Theory]
    [InlineData(AxisScale.Linear)]
    [InlineData(AxisScale.Log)]
    public void X2InPartOfTheWidth_MapsItsRangeToThatPart(AxisScale scale)
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true)));
        plot.Axes.XScale = scale;
        plot.Axes.X2.SetRange(2, 8);
        plot.Axes.X2Width  = 0.4;
        plot.Axes.X2Offset = 0.5;
        var slot = new AxisSlot(YAxisId.Y3, X2: true);
        var tf   = PlotRenderer.BuildTransforms(plot, (560, 400));
        var box  = PlotRenderer.ViewportClipRect(tf.Viewport, tf.CanvasSize);

        Assert.Equal(box.Left + 0.5 * box.Width, tf.ToCanvas(2, 0, slot).X, 1);
        Assert.Equal(box.Left + 0.9 * box.Width, tf.ToCanvas(8, 0, slot).X, 1);
        Assert.True(tf.Draws(slot, tf.ToCanvas(4, 0, slot).X));
        Assert.False(tf.Draws(slot, tf.ToCanvas(1.5, 0, slot).X));
        Assert.All(plot.Axes.ExtraTicks(plot.Axes.X2).Ticks, v => Assert.InRange(v, 2, 8));

        // A width that would run past the right edge stops there.
        plot.Axes.X2Width = 1;
        tf = PlotRenderer.BuildTransforms(plot, (560, 400));
        Assert.Equal(box.Right, tf.ToCanvas(8, 0, slot).X, 1);
    }

    /// <summary>An axis takes the plot's colour or a trace's, whichever is asked for, and the choice is saved.</summary>
    [Fact]
    public void AnAxisMatchesThePlotOrItsTrace()
    {
        var a = Make(0, DependentVarFormat.Db, default);
        var b = Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3));
        var plot = PlotOf(a, b);
        Assert.Null(plot.AxisColor(AxisId.Y));
        Assert.Equal(b.Properties.LineColor, plot.AxisColor(AxisId.Y3));

        var limits = new AxesLimitsViewModel(plot, () => { });
        limits.YLook.TraceColorCommand.Execute(null);
        limits.ExtraAxes.Single().Look.PlotColorCommand.Execute(null);
        var axes = new AxesConfig { Looks = AxesConfig.LooksOf(plot.Axes) };
        var back = PlotOf(a, b);
        JsonSerializer.Deserialize<AxesConfig>(JsonSerializer.Serialize(axes))!.ApplyLooks(back.Axes);
        Assert.Equal(a.Properties.LineColor, back.AxisColor(AxisId.Y));
        Assert.Null(back.AxisColor(AxisId.Y3));
    }

    /// <summary>The axes, their place and their colours are a rectangular plot's: on another type they take no room and move
    /// nothing, and their settings are kept for a return. Smith and Polar put every trace back on X and Y, as they do from
    /// Y2; a table leaves the traces' axes alone.</summary>
    [Theory]
    [InlineData(PlotType.Smith)]
    [InlineData(PlotType.Polar)]
    [InlineData(PlotType.Table)]
    public void OnAnotherPlotType_TheExtraAxesTakeNoRoom(PlotType type)
    {
        Plot Of(AxisSlot slot, bool looks)
        {
            var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, slot));
            if (!looks) return plot;
            plot.Axes.X2AtBottom = true;
            plot.Axes.X2Width  = 0.4;
            plot.Axes.X2Offset = 0.5;
            plot.Axes.X2.Autoscale = false;
            plot.Axes.X2.SetRange(2, 8);
            foreach (var id in Enum.GetValues<AxisId>()) plot.Axes.SetLook(id, new AxisLook(SkiaSharp.SKColors.Red, 3));
            return plot;
        }
        static (Plot, TransformSet) As(Plot plot, PlotType type)
        {
            plot.SetPlotType(type);
            plot.SyncAxesInUse();
            plot.SetAxesViewport();
            plot.Autoscale(force: true);
            return (plot, PlotRenderer.BuildTransforms(plot, (400, 400)));
        }

        var slot = new AxisSlot(YAxisId.Y3, X2: true);
        var (_, plain) = As(Of(default, looks: false), type);
        var (plot, tf) = As(Of(slot, looks: true), type);
        Assert.Equal(plain.Viewport, tf.Viewport);
        Assert.Equal(plain.ToCanvas(0.3, 0.4, default), tf.ToCanvas(0.3, 0.4, slot));
        Assert.Equal(plain.ClipFor(default), tf.ClipFor(slot));

        As(plot, PlotType.Rect);
        Assert.Equal(type == PlotType.Table, plot.Axes.X2.Show);
        Assert.Equal((0.4, 0.5, true), (plot.Axes.X2Width, plot.Axes.X2Offset, plot.Axes.X2AtBottom));
    }

    /// <summary>A grip at an end moves that end alone; the one in the middle keeps the width and stops at the edges.</summary>
    [Fact]
    public void DraggingX2sGrips_SetsItsWidthAndOffset()
    {
        var axes = new Axes();
        axes.DragX2(X2Grip.Left, axes.X2Part, 0.553);
        Assert.Equal((0.55, 0.45), (axes.X2Offset, axes.X2Width));
        axes.DragX2(X2Grip.Right, axes.X2Part, -0.2);
        Assert.Equal((0.55, 0.25), (axes.X2Offset, axes.X2Width));
        axes.DragX2(X2Grip.Move, axes.X2Part, 0.9);
        Assert.Equal((0.75, 0.25), (axes.X2Offset, axes.X2Width));
        axes.DragX2(X2Grip.Left, axes.X2Part, 0.9);
        Assert.Equal(Axes.MinX2Width, axes.X2Width);
        axes.DragX2(X2Grip.Left, axes.X2Part, -1);
        Assert.Equal((0.0, 1.0), (axes.X2Offset, axes.X2Width));
    }

    /// <summary>A log X frames the decades of its own traces, not those of a trace on X2.</summary>
    [Fact]
    public void ALogX_DoesNotFrameWhatIsOnX2()
    {
        var pin = Power(new AxisSlot(YAxisId.Y3, X2: true), [1e-3, 1e-2, 1e-1]);
        var plot = PlotOf(pin, Make(0, DependentVarFormat.Db, default));
        plot.SetXScale(AxisScale.Log);
        Assert.Equal(1.0, plot.Axes.Window.Left, 9);
        Assert.Equal(1e-3, plot.Axes.X2.Min, 9);
    }

    /// <summary>What X is comes from the first trace on X, whatever stands before it on X2: its unit, and whether it stops
    /// at 0 as a frequency does.</summary>
    [Fact]
    public void WhatXIs_IsAskedOfATraceOnX()
    {
        var freq  = Make(0, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true));
        var plot  = PlotOf(freq, Power(default, [-20, -10, 0, 10]));
        Assert.True(plot.Axes.Window.Left < -20, "a power sweep on X keeps its negative values");
        Assert.Equal("(dBm)", plot.XAxisUnitLabel);
    }

    /// <summary>The names of X's categories come from the traces on X.</summary>
    [Fact]
    public void ATraceOnX2_DoesNotTakeAwayXsCategoryNames()
    {
        var stages = new Trace(new SNP([1e9], 2), MatrixType.S, 0, 0, DependentVarFormat.Db, false) { CubeName = "Level" };
        stages.SetCubeData([0, 1, 2], null, [1.0, 2.0, 3.0], "stage", "", PlotType.Rect, FreqUnit.GHz, xLabels: ["IN", "LNA", "OUT"]);
        var plot = PlotOf(stages, Power(new AxisSlot(YAxisId.Y3, X2: true), [-20, -10, 0, 10]));
        Assert.Equal(["IN", "LNA", "OUT"], plot.XCategories()?.Labels);
    }

    /// <summary>A range that starts at or below 0 has no place on a log X2, however it arrives.</summary>
    [Fact]
    public void ALogX2_NeverStartsAtOrBelowZero()
    {
        var saved = new AxesConfig { XScale = AxisScale.Log, X2 = new ExtraAxisConfig { Min = -1, Max = 10, Autoscale = false } };
        var plot  = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true)));
        PlotConfigLoader.RestoreAxes(plot, saved);
        Assert.Equal((1e-3, 10.0), (Math.Round(plot.Axes.X2.Min, 9), plot.Axes.X2.Max));
        Assert.True(new Axes(plot.Axes).X2.SetRange(0, 10));
        Assert.NotEmpty(plot.Axes.ExtraTicks(plot.Axes.X2).Ticks);

        plot.SetXScale(AxisScale.Linear);
        plot.Axes.X2.SetRange(-1, 10);
        Assert.Equal(-1, plot.Axes.X2.Min);
    }

    /// <summary>A Y2 step finer than the range Y2 had before the file was read still spaces its numbers.</summary>
    [Fact]
    public void AStepOnY2_IsReadBackFromAFile()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y2)));
        plot.Axes.WindowSecondary = new PlotRect(0, 0, 10, 1000);
        PlotConfigLoader.RestoreAxes(plot, new AxesConfig
        {
            Y2Step = 0.5, WindowX = 0, WindowWidth = 10, WindowY = -20, WindowHeight = 20,
            WindowSecondaryX = 0, WindowSecondaryWidth = 10, WindowSecondaryY = 0, WindowSecondaryHeight = 5,
        });
        Assert.Equal(11, plot.Axes.Ticks(minorTicks: false).MajorY.Count(v => double.IsFinite(v.Secondary)));
    }

    /// <summary>X's count of minor ticks is X's: a narrow log Y, numbered linearly, keeps its numbers.</summary>
    [Fact]
    public void XsMinorTicks_DoNotMoveALogYsNumbers()
    {
        var axes = new Axes { Window = new PlotRect(0, 1.1, 10, 0.5), YScale = AxisScale.Log };
        var before = axes.Ticks(minorTicks: false).MajorY.Select(v => v.Primary).ToList();
        Assert.True(before.Count > 2);
        axes.SetLook(AxisId.X, new AxisLook(null, 9));
        Assert.Equal(before, axes.Ticks(minorTicks: false).MajorY.Select(v => v.Primary));
    }

    /// <summary>Undo to before an axis was used clears what was set on it, so using it again starts afresh.</summary>
    [Fact]
    public void AFileThatDoesNotMentionAnAxis_ResetsIt()
    {
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3)));
        plot.Axes.Y3.Autoscale = false;
        plot.Axes.Y3.Step      = 7;
        plot.Axes.Y3.SetRange(100, 200);
        PlotConfigLoader.RestoreAxes(plot, new AxesConfig());
        Assert.Equal((true, 0.0), (plot.Axes.Y3.Autoscale, plot.Axes.Y3.Step));
        Assert.True(plot.Axes.Y3.Max < 100, "it is fitted to its trace");
    }

    /// <summary>A limit area gives X its label back when every trace is on X2, so the room under the plot is made again.</summary>
    [Fact]
    public void ALimitArea_MakesRoomForXsLabel()
    {
        var display = new DataDisplayViewModel(new DataSourceLibraryViewModel(), addEmptyPlot: false) { CanvasSizeProvider = () => (800.0, 600.0) };
        var c    = display.AddPlot(PlotType.Rect);
        var plot = c.PlotVM.Plot;
        plot.Traces.Clear();
        plot.Traces.Add(Make(0, DependentVarFormat.Db, new AxisSlot(YAxisId.Y, X2: true)));
        plot.Axes.X2AtBottom = true;
        plot.SetAxesViewport();
        double bottom = plot.Viewport.Bottom;
        c.Inspector.AddLimitAreaCommand.Execute(null);
        Assert.True(plot.Viewport.Bottom < bottom - 0.05);
    }

    /// <summary>A vertical marker's line passes through its marker, on X2 as on X.</summary>
    [Fact]
    public void AVerticalMarkersLine_IsDrawnWhereItsMarkerIs()
    {
        var t = Make(1, DependentVarFormat.Db, new AxisSlot(YAxisId.Y3, X2: true));
        var plot = PlotOf(Make(0, DependentVarFormat.Db, default), t);
        plot.Axes.X2.SetRange(4, 6);
        var marker = new Marker(t, 5e9, true, false, 1, FreqUnit.GHz);
        var tf = PlotRenderer.BuildTransforms(plot, (400, 300));
        using var bitmap = new SkiaSharp.SKBitmap(400, 300);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(SkiaSharp.SKColors.Transparent);
            MarkerRenderer.DrawMultiMarkerLine(canvas, (400, 300), marker, t, tf, RenderTheme.Light);
        }
        int at = (int)Math.Round(tf.ToCanvas(5, 0, t.Slot).X);
        Assert.Contains(Enumerable.Range(0, 300), y => Enumerable.Range(at - 2, 5).Any(x => bitmap.GetPixel(x, y).Alpha > 0));
    }

    private static Trace Power(AxisSlot slot, double[] x)
    {
        var t = new Trace(new SNP([1e9], 2), MatrixType.S, 0, 0, DependentVarFormat.Db, false) { CubeName = "Pout", Slot = slot };
        t.SetCubeData(x, null, [.. x.Select((_, i) => 0.1 + 0.3 * i)], "Pin", "dBm", PlotType.Rect, FreqUnit.GHz);
        return t;
    }
}

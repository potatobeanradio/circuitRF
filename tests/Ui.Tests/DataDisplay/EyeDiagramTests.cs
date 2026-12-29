using System;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using RfCore;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class EyeDiagramTests
{
    private static DataSet Wave(double[] t, double[] y, string axis = "time", string unit = "s")
    {
        var x = new Axis(axis, t, unit);
        var ds = new DataSet();
        ds.Add("V", new DataCube([x], y));
        ds.Add("Z", new DataCube([x], y.Select(v => new Complex(v, 0)).ToArray()));
        var nodes = new Axis("node", [0d, 1d], labels: ["in", "out,2"]);
        ds.Add("Pins", new DataCube([x, nodes], y.SelectMany(v => new[] { 99d, v }).ToArray()));
        return ds;
    }

    private static Trace Resolve(DataSet ds, string spec)
    {
        var trace = new Trace(new SNP([1e9], 1), MatrixType.S, 0, 0, DependentVarFormat.Complex)
        {
            Expression = spec,
        };
        TraceResolve.SetCubeDataFrom(trace, ds, PlotType.Rect, FreqUnit.GHz);
        return trace;
    }

    [Fact]
    public void NonuniformPam4PreservesSeparateSampleTimes()
    {
        var ds = Wave([0, .25, .75, 1.25, 1.7, 2.3, 2.75, 3.25, 4], [-3, -3, -1, 1, 3, 1, -1, -3, -1]);
        var trace = Resolve(ds, "eye(Pins[:, \"out,2\"], 1, 0)");
        Assert.Null(trace.ExpressionError);
        Assert.Null(trace.Slice);
        Assert.True(trace.IsFamily);
        Assert.Empty(trace.Points);
        Assert.Equal(new[] { 6, 6, 5 }, trace.FamilyCurves.Select(c => c.Points.Count).ToArray());
        Assert.All(trace.FamilyCurves, c =>
        {
            Assert.Equal(0d, c.RawX![0]);
            Assert.Equal(2d, c.RawX![^1]);
            Assert.Equal(c.Points.Count, c.RawReal!.Length);
        });
        Assert.Equal(2d, trace.FamilyCurves[0].RawReal![^1], 12);
        Assert.Equal(0d, trace.FamilyCurves[1].RawReal![0], 12);
        Assert.Null(trace.ValueUnit);
    }

    [Fact]
    public void SignedPhaseAndUnitsSurviveAnExpressionRoundTrip()
    {
        const string spec = "eye(V[:], 31.25ps, -7.8125ps)";
        string json = JsonSerializer.Serialize(new TraceConfig { Expression = spec }, DataDisplayJson.Options);
        var saved = JsonSerializer.Deserialize<TraceConfig>(json, DataDisplayJson.Options)!;
        var ds = Wave([0, 31.25e-12, 62.5e-12, 93.75e-12, 125e-12], [-1, 1, 1, -1, 1]);
        var trace = Resolve(ds, saved.Expression!);
        Assert.Equal(spec, trace.Expression);
        Assert.Equal(new[] { 1d, 2d }, trace.FamilyCurves.Select(c => c.AxisValue).ToArray());
        Assert.Equal("V", trace.ValueUnit);
        var plot = new Plot(PlotType.Rect, FreqUnit.GHz);
        plot.Traces.Add(trace);
        var x = trace.FamilyCurves[0].RawX!.ToArray();
        plot.FreqUnits = FreqUnit.MHz;
        Assert.False(plot.XAxisTracksFreqUnit);
        Assert.Equal("Eye phase (UI)", plot.XLabelFor(trace));
        Assert.Equal("(UI)", plot.XAxisUnitLabel);
        Assert.Equal(x, trace.FamilyCurves[0].RawX);
        ds["V"].Unit = "mV";
        TraceResolve.SetCubeDataFrom(trace, ds, PlotType.Rect, FreqUnit.MHz);
        Assert.Equal("mV", trace.ValueUnit);
    }

    [Fact]
    public void AnOldPickerBindingCannotSilentlyRelabelAPlainTrace()
    {
        var ds = Wave([0, 1, 2, 3], [-1, 1, 1, -1]);
        var trace = Resolve(ds, "eye(V, 1, 0)");
        Assert.True(CubeTraceSpecParser.TryParse("V[:]", ds, out var name, out var slice, out _, out _));
        trace.CubeName = name;
        trace.Slice = slice;
        TraceResolve.SetCubeDataFrom(trace, ds, PlotType.Rect, FreqUnit.GHz);
        Assert.NotNull(trace.ExpressionError);
        Assert.Empty(trace.FamilyCurves);
        Assert.Empty(trace.Points);
    }

    [Fact]
    public void AFailedReloadAndAPlainExpressionBothClearTheOverlay()
    {
        var ds = Wave([0, 1, 2, 3], [-1, 1, 1, -1]);
        var trace = Resolve(ds, "eye(V, 1, 0)");
        Assert.True(trace.IsFamily);
        TraceResolve.SetCubeDataFrom(trace, null, PlotType.Rect, FreqUnit.GHz);
        Assert.Empty(trace.FamilyCurves);
        Assert.False(trace.IsFamily);
        Assert.NotNull(trace.ExpressionError);
        TraceResolve.SetCubeDataFrom(trace, ds, PlotType.Rect, FreqUnit.GHz);
        Assert.True(trace.IsFamily);
        trace.Expression = "V[:] + V[:]";
        TraceResolve.SetCubeDataFrom(trace, ds, PlotType.Rect, FreqUnit.GHz);
        Assert.Null(trace.ExpressionError);
        Assert.Empty(trace.FamilyCurves);
        Assert.False(trace.IsFamily);
        Assert.Equal(4, trace.Points.Count);
    }

    [Theory]
    [InlineData(PlotType.Table)]
    [InlineData(PlotType.Smith)]
    [InlineData(PlotType.Polar)]
    public void ChangingPlotTypeRestoresWindowsButChangingTheSourceDiscardsThem(PlotType other)
    {
        var ds = Wave([0, 1, 2, 3, 4], [-1, 1, .25, -.25, 1]);
        const string spec = "eye(V, 1, 0)";
        var trace = Resolve(ds, spec);
        var plot = new Plot(PlotType.Rect, FreqUnit.GHz);
        plot.Traces.Add(trace);
        Assert.NotNull(TrialViews.EnvelopeRefusal(trace, PlotType.Rect));
        plot.SetPlotType(other);
        Assert.Empty(trace.FamilyCurves);
        Assert.False(trace.IsFamily);
        Assert.NotNull(trace.ExpressionError);
        plot.SetPlotType(PlotType.Rect);
        Assert.Null(trace.ExpressionError);
        Assert.Equal(3, trace.FamilyCurves.Count);
        Assert.Equal(-1d, trace.FamilyCurves[0].RawReal![0]);
        Assert.Equal("V", trace.ValueUnit);

        plot.SetPlotType(other);
        TraceResolve.SetCubeDataFrom(trace, ds, other, FreqUnit.GHz);
        var copy = new Trace(trace);
        copy.BuildPath(PlotType.Rect, FreqUnit.MHz);
        Assert.Equal(3, copy.FamilyCurves.Count);
        TraceResolve.SetCubeDataFrom(trace, null, other, FreqUnit.GHz);
        plot.SetPlotType(PlotType.Rect);
        Assert.Empty(trace.FamilyCurves);
        Assert.NotNull(trace.ExpressionError);
        Assert.Equal(3, copy.FamilyCurves.Count);
        Assert.Equal(spec, trace.Expression);
    }

    [Theory]
    [InlineData("eye(V, 0, 0)")]
    [InlineData("eye(V, -1, 0)")]
    [InlineData("eye(V, 1, NaN)")]
    [InlineData("eye(V, 3, 0)")]
    [InlineData("eye(V, 1GHz, 0)")]
    [InlineData("eye(V, 1, 1e15)")]
    [InlineData("eye(V, 1)")]
    [InlineData("eye(Z, 1, 0)")]
    [InlineData("eye(Pins[:, :], 1, 0)")]
    public void InvalidSpecificationsDrawNothing(string spec)
    {
        var trace = Resolve(Wave([0, 1, 2, 3], [-1, 1, 1, -1]), spec);
        Assert.NotNull(trace.ExpressionError);
        Assert.False(trace.IsFamily);
        Assert.Empty(trace.FamilyCurves);
        Assert.Empty(trace.Points);
    }

    [Fact]
    public void CloseButDistinctSamplesAtBothWindowEdgesKeepTheirPeaks()
    {
        double[] time = [0, 1e-15, 1, Math.BitDecrement(2d), 2];
        double[] volts = [0, 1, 0, -1, 0];
        Assert.True(EyeWindows.TryFold(time, volts, 1, 0, out var result, out _));
        var window = Assert.Single(result);
        Assert.Equal(time, window.X);
        Assert.Equal(volts, window.Y);
    }

    [Fact]
    public void ShiftingTimeAndPhaseTogetherPreservesBothAxes()
    {
        double[] t = [0, .31, 1.25, 2.5, 3, 4.5];
        double[] y = [-.2, .1, .3, -.1, .3, 0];
        Assert.True(EyeWindows.TryFold(t, y, 1, -.25, out var a, out _));
        Assert.True(EyeWindows.TryFold(t.Select(x => x + 8).ToArray(), y, 1, 7.75, out var b, out _));
        Assert.Equal(2, a.Count);
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++)
        {
            Assert.Equal(a[i].Index, b[i].Index);
            Assert.Equal(a[i].X.Length, b[i].X.Length);
            for (int j = 0; j < a[i].X.Length; j++)
            {
                Assert.Equal(a[i].X[j], b[i].X[j], 12);
                Assert.Equal(a[i].Y[j], b[i].Y[j], 12);
            }
        }
    }

    [Fact]
    public void RejectsAmbiguousTimeAndExcessOutputInsteadOfDroppingSamples()
    {
        var freq = Wave([0, 1, 2], [0, 1, 0], "freq", "Hz");
        Assert.NotNull(Resolve(freq, "eye(V, 1, 0)").ExpressionError);
        Assert.False(EyeWindows.TryFold([0, 1, 1, 2], [0, 1, 0, 1], 1, 0, out _, out _));
        Assert.False(EyeWindows.TryFold([0, 1, 2], [0, double.NaN, 1], 1, 0, out _, out _));
        Assert.False(EyeWindows.TryFold([0, EyeWindows.MaxWindows + 2], [0, 1], 1, 0, out _, out _));
        int n = EyeWindows.MaxVertices + 1;
        var times = Enumerable.Range(0, n).Select(i => i * 2d / (n - 1)).ToArray();
        Assert.False(EyeWindows.TryFold(times, new double[n], 1, 0, out var windows, out _));
        Assert.Empty(windows);
    }
}

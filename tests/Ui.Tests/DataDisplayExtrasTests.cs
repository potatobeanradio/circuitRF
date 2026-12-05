// ================================================================
//  DataDisplayExtrasTests.cs — Data Display extras (discussion #52):
//  Paste with Display Source, Insert Template, value_at / max_over /
//  min_over as Table traces on a Touchstone file, a marker's Δ to a
//  reference marker, and a log left Y axis.
// ================================================================

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using RfCore;
using RfCore.Data;
using RfCore.Export;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class DataDisplayExtrasTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"crf_ddx_{Guid.NewGuid():N}");

    public DataDisplayExtrasTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Results => Path.Combine(_root, "results");

    private void WriteRun(string name, double gain)
    {
        Directory.CreateDirectory(Results);
        var freq = new Axis("freq", new[] { 1e9, 2e9 }, "Hz");
        var ds   = new DataSet();
        ds.AddToGroup(DataSet.MeasurementsGroup, "Gain", new DataCube(new[] { freq }, new[] { gain, 2 * gain }));
        DataSetExporter.Export(ds, Path.Combine(Results, name), ExportFormat.Npy);
    }

    private async Task<DisplayWindowViewModel> WindowOnAsync(string selected)
    {
        var w = new DisplayWindowViewModel();
        w.DataSourceLibrary.ResultsRootProvider = () => Results;
        await w.DataSourceLibrary.SelectDataSourceAsync(selected);
        return w;
    }

    /// <summary>The window's first plot as a Rect plot with one trace on the selected source.</summary>
    private static (PlotContainerViewModel Container, Trace Trace) RectWithTrace(DisplayWindowViewModel w)
    {
        var c = w.DataDisplay!.Plots[0];
        c.Inspector.PlotType = PlotType.Rect;
        c.Inspector.AddTraceCommand.Execute(null);
        return (c, c.PlotVM.Plot.Traces[0]);
    }

    private static string S2p => Path.Combine(RepoRoot(), "testdata", "ndf", "potentially_unstable_amp.s2p");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VERSION"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found.");
    }

    // ---- Paste with Display Source -------------------------------------------------------------------

    /// <summary>A plot copied in one display and pasted into another showing a different run: plain Paste keeps the file it
    /// was copied with, Paste with Display Source binds every trace to this display's selected source. One undo step.</summary>
    [Fact]
    public async Task PasteWithDisplaySource_BindsTheTracesToThisDisplaysSource_PlainPasteIsUnchanged()
    {
        WriteRun("a.npy", 10);
        WriteRun("b.npy", 20);
        string? clipboard = null;
        void Wire(DisplayWindowViewModel w)
        {
            w.SetRichCopyAction((containers, _) => { clipboard = PlotExporter.BuildContainersJson(containers); return Task.CompletedTask; });
            w.SetGetClipboardTextAction(() => Task.FromResult(clipboard));
        }
        var from = await WindowOnAsync("a.npy");
        var to   = await WindowOnAsync("b.npy");
        Wire(from);
        Wire(to);
        RectWithTrace(from);
        await from.CopyCommand.ExecuteAsync(null);
        var display = to.DataDisplay!;

        await to.PasteCommand.ExecuteAsync(null);
        var plain = display.Plots[^1].PlotVM.Plot.Traces.Single();
        Assert.NotEqual(DataSourceRef.Selected, plain.SourceRef);
        Assert.Equal(10, plain.Points[0].Y, 6);

        int plots = display.Plots.Count;
        Assert.True(to.PasteWithDisplaySourceCommand.CanExecute(null));
        await to.PasteWithDisplaySourceCommand.ExecuteAsync(null);
        Assert.Equal(plots + 1, display.Plots.Count);
        var bound = display.Plots[^1].PlotVM.Plot.Traces.Single();
        Assert.Equal(DataSourceRef.Selected, bound.SourceRef);
        Assert.Equal(20, bound.Points[0].Y, 6);

        display.UndoRedo.Undo();
        Assert.Equal(plots, display.Plots.Count);
    }

    // ---- Insert Template -----------------------------------------------------------------------------

    /// <summary>A template's tab is added after the display's own, its trace on this display's source; its marker, whose
    /// name the display already has, is renamed as a paste renames it; the display's own tab is as it was, and one undo
    /// takes the inserted tab away.</summary>
    [Fact]
    public async Task InsertTemplate_AddsItsTabsBound_RenamesClashingMarkers_LeavesTheRestAsItWas()
    {
        WriteRun("a.npy", 10);
        WriteRun("b.npy", 20);
        var from = await WindowOnAsync("a.npy");
        var (fc, ft) = RectWithTrace(from);
        from.DataDisplay!.InternalAddMarker(new Marker(ft, 1e9, false, false, 1, FreqUnit.GHz), ft, fc);
        string cddt = Path.Combine(_root, "mine" + DataDisplayTemplate.Extension);
        await from.SaveAsTemplateAsync(cddt);

        var to = await WindowOnAsync("b.npy");
        var (tc, tt) = RectWithTrace(to);
        to.DataDisplay!.InternalAddMarker(new Marker(tt, 1e9, false, false, 1, FreqUnit.GHz), tt, tc);
        string before = to.DataDisplay.SavedFormOf(tc);
        int tabs = to.Tabs.Count;

        await to.InsertTemplateAsync(File.ReadAllText(cddt), "mine.cddt");

        Assert.Equal(tabs + 1, to.Tabs.Count);
        Assert.NotEqual(to.Tabs[0].Name, to.Tabs[^1].Name);
        var trace = to.Tabs[^1].DataDisplay.Plots.Single().PlotVM.Plot.Traces.Single();
        Assert.Equal(DataSourceRef.Selected, trace.SourceRef);
        Assert.Equal(20, trace.Points[0].Y, 6);
        Assert.NotEqual("m1", trace.Markers.Single().Name);
        Assert.Equal("m1", tt.Markers.Single().Name);
        Assert.Equal(before, to.Tabs[0].DataDisplay.SavedFormOf(tc));
        Assert.True(to.HasUnsavedChanges());

        to.UndoCommand.Execute(null);
        Assert.Equal(tabs, to.Tabs.Count);
    }

    // ---- Reductions as Table traces on a Touchstone file -----------------------------------------------

    /// <summary><c>value_at</c>, <c>max_over</c> and <c>min_over</c> of dB(S(2,1)), as the traces of a Table plot on a
    /// committed <c>.s2p</c> (a saved display or a template brings them in this way), read the numbers a direct
    /// computation from the file gives.</summary>
    [Fact]
    public async Task Reductions_AsTableTraces_OnATouchstoneFile_EqualTheFile()
    {
        var snp = TouchstoneIO.ReadFile(S2p);
        double[] db = snp.Matrices.Select(m => 20 * Math.Log10(m[1, 0].Magnitude)).ToArray();
        int mid = db.Length / 2;
        string f = snp.Frequencies[mid].ToString("R", CultureInfo.InvariantCulture);
        var cases = new[]
        {
            ($"value_at(dB(S(2,1)), {f})", db[mid]),
            ("max_over(dB(S(2,1)))", db.Max()),
            ("min_over(dB(S(2,1)))", db.Min()),
        };

        var w = new DisplayWindowViewModel();
        await w.DataSourceLibrary.SelectDataSourceAsync(S2p);
        var table = new PlotContainerConfig { PlotType = PlotType.Table, Width = 400, Height = 300 };
        foreach (var (expression, _) in cases)
            table.Traces.Add(new TraceConfig { SourcePath = S2p, Expression = expression });
        await w.DataDisplay!.PasteFromConfigAsync(new DataDisplayConfig { Plots = { table } });

        var traces = w.DataDisplay.Plots[^1].PlotVM.Plot.Traces;
        Assert.Equal(cases.Length, traces.Count);
        for (int i = 0; i < cases.Length; i++)
        {
            var (expression, expected) = cases[i];
            Assert.True(traces[i].ExpressionError is null, $"{expression}: {traces[i].ExpressionError}");
            Assert.True(traces[i].CubeReal is { Count: 1 }, $"{expression}: not one number");
            Assert.Equal(expected, traces[i].CubeReal![0], 9);
        }
    }

    // ---- Δ to a reference marker ---------------------------------------------------------------------

    private static (Plot Plot, Trace Trace) NetworkPlot(PlotType type, int row, int col, DependentVarFormat y)
    {
        var trace = new Trace(TouchstoneIO.ReadFile(S2p), MatrixType.S, row, col, y);
        var plot  = new Plot(type, FreqUnit.GHz);
        plot.Traces.Add(trace);
        trace.BuildPath(type, FreqUnit.GHz);
        return (plot, trace);
    }

    /// <summary>A reference marker m1 and a marker m2 reading its Δ from it, nine digits each.</summary>
    private static (Marker Reference, Marker Delta, int I0, int I1) TwoMarkers(Trace t)
    {
        int i0 = 2, i1 = t.Data.Frequencies.Length - 3;
        var reference = new Marker(t, t.Data.Frequencies[i0], false, false, 1, FreqUnit.GHz) { MaximumFractionDigits = 9 };
        var delta = new Marker(t, t.Data.Frequencies[i1], false, false, 2, FreqUnit.GHz) { MaximumFractionDigits = 9, DeltaTo = "m1" };
        t.Markers.Add(reference);
        t.Markers.Add(delta);
        return (reference, delta, i0, i1);
    }

    private static string[] Lines(Plot plot, Trace t, Marker m)
        => t.BuildMarkerBoxLines(plot.ResolveMarker(t, m), FreqUnit.GHz, false).Select(l => l.Text).ToArray();

    /// <summary>The number a row starting <paramref name="prefix"/> reads, up to its unit.</summary>
    private static double After(string line, string prefix)
    {
        Assert.StartsWith(prefix, line);
        string rest = line[prefix.Length..];
        int end = rest.IndexOfAny([' ', '°', '∠']);
        return double.Parse(end < 0 ? rest : rest[..end], CultureInfo.InvariantCulture);
    }

    [Fact]
    public void DeltaToReference_OnRect_IsTheHandSubtraction_InTheBoxAndTheMarkerTable()
    {
        var (plot, t) = NetworkPlot(PlotType.Rect, 1, 0, DependentVarFormat.Db);
        var (reference, delta, i0, i1) = TwoMarkers(t);
        double Db(int i) => 20 * Math.Log10(t.Data.Matrices[i][1, 0].Magnitude);

        var lines = Lines(plot, t, delta);
        int at = Array.IndexOf(lines, "Δ to m1");
        Assert.True(at > 0, string.Join(" | ", lines));
        Assert.Equal((t.Data.Frequencies[i1] - t.Data.Frequencies[i0]) / 1e9, After(lines[at + 1], "  Δfreq="), 9);
        Assert.Equal(Db(i1) - Db(i0), After(lines[at + 2], $"  Δ{t.ReadoutDescription(false)}="), 6);

        Assert.DoesNotContain(Lines(plot, t, reference), l => l.StartsWith("Δ to", StringComparison.Ordinal));
        var row = MarkerTable.Rows(plot).Single(r => r.Marker.Id == delta.Id);
        Assert.Contains("Δ to m1", row.Readout);
    }

    [Fact]
    public void DeltaToReference_OnSmith_ReadsTheComplexDifference_AndTheMagnitudeAndAngleDifferences()
    {
        var (plot, t) = NetworkPlot(PlotType.Smith, 0, 0, DependentVarFormat.Complex);
        var (_, delta, i0, i1) = TwoMarkers(t);
        Assert.Equal(MatrixFormat.MA, delta.MatrixFormat);
        Complex g0 = t.Data.Matrices[i0][0, 0], g1 = t.Data.Matrices[i1][0, 0], d = g1 - g0;
        string desc = t.ReadoutDescription(false);

        var lines = Lines(plot, t, delta);
        int at = Array.IndexOf(lines, "Δ to m1");
        Assert.True(at > 0, string.Join(" | ", lines));
        Assert.StartsWith("  Δfreq=", lines[at + 1]);
        string complex = lines[at + 2];
        Assert.Equal(d.Magnitude, After(complex, $"  Δ{desc}="), 6);
        Assert.Equal(d.Phase * 180 / Math.PI, After(complex[(complex.IndexOf('∠') + 1)..], ""), 5);
        Assert.Equal(g1.Magnitude - g0.Magnitude, After(lines[at + 3], $"  Δ|{desc}|="), 6);
        Assert.Equal(Math.IEEERemainder((g1.Phase - g0.Phase) * 180 / Math.PI, 360), After(lines[at + 4], $"  Δ∠{desc}="), 5);
    }

    /// <summary>Renaming the reference in its editor takes the Δ along, even past a name another marker has for a moment;
    /// deleting it turns the Δ off without a word, and undoing the delete brings it back.</summary>
    [Fact]
    public async Task RenamingTheReference_TakesTheDeltaAlong_DeletingIt_TurnsTheDeltaOff()
    {
        WriteRun("a.npy", 10);
        var w = await WindowOnAsync("a.npy");
        var (c, trace) = RectWithTrace(w);
        var d = w.DataDisplay!;
        var reference = new Marker(trace, 1e9, false, false, 1, FreqUnit.GHz);
        var delta     = new Marker(trace, 2e9, false, false, 2, FreqUnit.GHz) { DeltaTo = "m1" };
        d.InternalAddMarker(reference, trace, c);
        d.InternalAddMarker(delta, trace, c);
        bool HasDelta(string name) => Lines(c.PlotVM.Plot, trace, delta).Contains($"Δ to {name}");
        Assert.True(HasDelta("m1"));

        var editor = new MarkerEditorViewModel(d.GetOrCreateInfoBoxVm(reference, trace, c));
        editor.Name = "m2";      // for a moment the other marker's name
        editor.Name = "ref";
        Assert.Equal("ref", delta.DeltaTo);
        Assert.True(HasDelta("ref"));

        var deltaEditor = new MarkerEditorViewModel(d.GetOrCreateInfoBoxVm(delta, trace, c));
        Assert.Equal(new[] { "Off", "ref" }, deltaEditor.DeltaToChoices);
        Assert.Equal(1, deltaEditor.DeltaToIndex);

        c.RemoveMarkerWithUndo(reference, trace);
        Assert.False(HasDelta("ref"));
        Assert.DoesNotContain(Lines(c.PlotVM.Plot, trace, delta), l => l.StartsWith("Δ to", StringComparison.Ordinal));
        d.UndoRedo.Undo();
        Assert.True(HasDelta("ref"));

    }

    /// <summary>The Δ picker offers Off and the plot's other markers, sets the reference by name, and is one undo step.</summary>
    [Fact]
    public async Task DeltaToPicker_OffersTheOtherMarkers_SetsTheReference_OneUndoStep()
    {
        WriteRun("a.npy", 10);
        var w = await WindowOnAsync("a.npy");
        var (c, trace) = RectWithTrace(w);
        var d = w.DataDisplay!;
        var delta = new Marker(trace, 2e9, false, false, 2, FreqUnit.GHz);
        d.InternalAddMarker(new Marker(trace, 1e9, false, false, 1, FreqUnit.GHz), trace, c);
        d.InternalAddMarker(delta, trace, c);
        d.UndoRedo.Clear();
        d.RebaseEditHistory();

        var editor = new MarkerEditorViewModel(d.GetOrCreateInfoBoxVm(delta, trace, c));
        Assert.Equal(new[] { "Off", "m1" }, editor.DeltaToChoices);
        Assert.Equal(0, editor.DeltaToIndex);
        editor.DeltaToIndex = 1;
        Assert.Equal("m1", delta.DeltaTo);

        d.CheckpointEdits();
        d.UndoRedo.Undo();
        Assert.Null(c.PlotVM.Plot.Traces[0].Markers.Single(m => m.Id == delta.Id).DeltaTo);
        Assert.False(d.UndoRedo.CanUndo);
    }

    /// <summary>A display that never used either saves exactly as before, and re-saves byte for byte; set, the Δ reference
    /// and the log left Y axis are written and read back.</summary>
    [Fact]
    public async Task DeltaToAndLogY_AreSavedOnlyWhenSet_AndAnOldDisplayResavesUnchanged()
    {
        WriteRun("a.npy", 10);
        var w = await WindowOnAsync("a.npy");
        var (c, trace) = RectWithTrace(w);
        var delta = new Marker(trace, 2e9, false, false, 2, FreqUnit.GHz);
        w.DataDisplay!.InternalAddMarker(new Marker(trace, 1e9, false, false, 1, FreqUnit.GHz), trace, c);
        w.DataDisplay.InternalAddMarker(delta, trace, c);

        string first = Path.Combine(_root, "first.cdd"), again = Path.Combine(_root, "again.cdd");
        await w.SaveAllAsync(first);
        string text = File.ReadAllText(first);
        Assert.DoesNotContain("DeltaTo", text);
        Assert.DoesNotContain("YScale", text);
        var reopened = await WindowOnAsync("a.npy");
        await reopened.LoadAllAsync(first);
        await reopened.SaveAllAsync(again);
        Assert.Equal(text, File.ReadAllText(again));

        delta.DeltaTo = "m1";
        c.PlotVM.Plot.SetYScale(AxisScale.Log);
        string set = Path.Combine(_root, "set.cdd");
        await w.SaveAllAsync(set);
        Assert.Contains("DeltaTo", File.ReadAllText(set));
        Assert.Contains("YScale", File.ReadAllText(set));
        var back = await WindowOnAsync("a.npy");
        await back.LoadAllAsync(set);
        var plot = back.DataDisplay!.Plots[0].PlotVM.Plot;
        Assert.Equal(AxisScale.Log, plot.Axes.YScale);
        Assert.Equal("m1", plot.Traces[0].Markers.Single(m => m.Name == "m2").DeltaTo);
    }

    // ---- Log Y ---------------------------------------------------------------------------------------

    /// <summary>Log Y frames enclosing decades, its major ticks are decades, and a value at or below zero is not drawn —
    /// the polyline breaks there and the X label row says how many. The right axis stays linear.</summary>
    [Fact]
    public void LogY_FramesDecades_HidesNonPositiveValues_AndSaysSo()
    {
        var (plot, t) = NetworkPlot(PlotType.Rect, 1, 0, DependentVarFormat.Real);   // Re(S21) changes sign
        plot.AutoscaleY = true;
        Assert.Null(plot.LogYHiddenPointNote);

        plot.SetYScale(AxisScale.Log);

        var positive = t.Points.Where(p => p.Y > 0).Select(p => (double)p.Y).ToArray();
        int hidden = t.Points.Count(p => p.Y <= 0);
        Assert.True(positive.Length > 0 && hidden > 0);
        var window = plot.Axes.Window;
        Assert.Equal(Math.Pow(10, Math.Floor(Math.Log10(positive.Min()))), window.Top, 12);
        Assert.Equal(Math.Pow(10, Math.Ceiling(Math.Log10(positive.Max()))), window.Bottom, 12);
        var ticks = plot.Axes.Ticks(false).MajorY.Select(y => y.Primary).ToList();
        Assert.NotEmpty(ticks);
        Assert.All(ticks, y => Assert.Equal(Math.Round(Math.Log10(y)), Math.Log10(y), 9));
        Assert.Equal(hidden == 1 ? "— 1 point at Y ≤ 0 hidden by the log axis" : $"— {hidden} points at Y ≤ 0 hidden by the log axis",
                     plot.LogYHiddenPointNote);

        var tf = PlotRenderer.BuildTransforms(plot, (600, 400));
        Assert.True(tf.YLog);
        Assert.False(tf.IsPlottable(1, -0.1, secondary: false));
        Assert.True(tf.IsPlottable(1, -0.1, secondary: true));
        Assert.True(tf.IsPlottable(1, 0.1, secondary: false));

        plot.SetYScale(AxisScale.Linear);
        Assert.Null(plot.LogYHiddenPointNote);
    }

    /// <summary>The inspector's Log Y is one undo step, and with it on a non-positive typed limit is refused as log X
    /// refuses one.</summary>
    [Fact]
    public async Task LogY_FromTheInspector_IsOneUndoStep_AndRefusesANonPositiveLimit()
    {
        WriteRun("a.npy", 10);
        var w = await WindowOnAsync("a.npy");
        var (c, _) = RectWithTrace(w);
        var plot = c.PlotVM.Plot;
        var limits = c.Inspector.Limits;
        Assert.True(limits.ShowYScale);
        w.DataDisplay!.CheckpointEdits();

        limits.YLogScale = true;
        Assert.Equal(AxisScale.Log, plot.Axes.YScale);
        Assert.False(limits.YStepEnabled);
        Assert.Equal(10, plot.Axes.Window.Top, 9);
        Assert.Equal(100, plot.Axes.Window.Bottom, 9);

        w.DataDisplay.CheckpointEdits();
        w.DataDisplay.UndoRedo.Undo();
        Assert.Equal(AxisScale.Linear, plot.Axes.YScale);
        w.DataDisplay.UndoRedo.Redo();
        Assert.Equal(AxisScale.Log, plot.Axes.YScale);

        limits = c.Inspector.Limits;
        limits.RefreshFromPlot();
        limits.YAutoscale = false;
        var before = plot.Axes.Window;
        limits.YMinText = "0";
        Assert.Equal(before, plot.Axes.Window);
        limits.YMinText = "1";
        Assert.Equal(1, plot.Axes.Window.Top, 9);
    }
}

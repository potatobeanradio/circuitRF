// ================================================================
//  MarkerFollowTests.cs — discussion #125: a marker that sits at
//  another marker's frequency and goes where it goes.
//
//  The display under test: a Smith chart of S(1,1) and S(2,2) of one
//  Touchstone file, m1 on the first and m2 on the second, and a Rect plot
//  of a coarser sweep from another file with m3 on it.
// ================================================================

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using RfCore;
using RfCore.Data;
using RfCore.Export;
using Xunit;

namespace CircuitRF.Ui.Tests.DataDisplay;

public sealed class MarkerFollowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"crf_mfollow_{Guid.NewGuid():N}");
    public MarkerFollowTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private static readonly Guid M1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid M2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid M3 = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <param name="m2From">What m2 follows, as the file spells it.</param>
    private string Cdd(string? m2From = null, string? m3From = null, string? m1From = null)
    {
        string s2p = Path.Combine(_dir, "diode.s2p");
        File.WriteAllText(s2p, "# GHz S RI R 50\n" + string.Concat(Enumerable.Range(1, 60).Select(i =>
            FormattableString.Invariant($"{i / 10.0} {0.9 * Math.Cos(i / 20.0)} {-0.9 * Math.Sin(i / 20.0)} 0.1 0 0.1 0 {-0.8 * Math.Cos(i / 25.0)} {0.8 * Math.Sin(i / 25.0)}\n"))));
        string npy = Path.Combine(_dir, "coarse.npy");
        var ds = new DataSet();
        ds.Add("Gain", new DataCube([new Axis("freq", [1e9, 2e9, 3e9, 4e9], "Hz")], new[] { 1.0, 9.0, 3.0, 2.0 }));
        DataSetExporter.Export(ds, npy, ExportFormat.Npy);

        static MarkerConfig M(Guid id, int n, double hz, string? from)
            => new() { Id = id.ToString("D"), Name = $"m{n}", Index = n, Freq = hz, PositionStaticX = (float)(hz / 1e9), FreqFrom = from };
        TraceConfig S(int p, MarkerConfig m) => new() { SourcePath = s2p, Row = p, Col = p, YAxis = DependentVarFormat.Complex, Markers = [m] };
        var config = new DataDisplayConfig
        {
            FormatVersion = DataDisplayConfig.CurrentFormatVersion,
            Tabs = [new TabConfig { Name = "Tab 1", Plots =
            [
                new() { PlotType = PlotType.Smith, Width = 300, Height = 300, Traces = [S(0, M(M1, 1, 1e9, m1From)), S(1, M(M2, 2, 4e9, m2From))] },
                new() { PlotType = PlotType.Rect, Left = 320, Width = 300, Height = 300, Traces = [new()
                {
                    SourcePath = npy, CubeName = "Gain", Expression = "Gain",
                    CubeSlice = [new() { AxisName = "freq", Role = AxisRole.KeepAsX }], Markers = [M(M3, 3, 4e9, m3From)],
                }] },
            ] }],
        };
        string path = Path.Combine(_dir, "d.cdd");
        File.WriteAllText(path, JsonSerializer.Serialize(config, DataDisplayJson.Options));
        return path;
    }

    private static async Task<(DisplayWindowViewModel W, DataDisplayViewModel D)> OpenAsync(string cdd)
    {
        var w = new DisplayWindowViewModel();
        await w.LoadAllAsync(cdd);
        var d = w.Tabs[0].DataDisplay;
        d.RebaseEditHistory();
        d.UndoRedo.Clear();
        return (w, d);
    }

    /// <summary>A marker as it stands now: undo puts new trace and marker objects back.</summary>
    private static (PlotContainerViewModel C, Trace T, Marker M, MarkerInfoBoxViewModel Box) At(DataDisplayViewModel d, Guid id)
    {
        foreach (var c in d.Plots)
            foreach (var t in c.PlotVM.Plot.Traces)
                if (t.Markers.FirstOrDefault(m => m.Id == id) is { } m) return (c, t, m, d.GetOrCreateInfoBoxVm(m, t, c));
        throw new InvalidOperationException("no such marker");
    }

    private static double GHz(DataDisplayViewModel d, Guid id)
    {
        var (_, t, m, _) = At(d, id);
        Assert.True(t.TryGetMarkerFrequency(m, out double hz));
        return Math.Round(hz / 1e9, 6);
    }

    private static string FreqRow(DataDisplayViewModel d, Guid id)
    {
        var (c, t, m, _) = At(d, id);
        return t.BuildMarkerBoxLines(c.PlotVM.Plot.ResolveMarker(t, m), FreqUnit.GHz).Select(l => l.Text).Single(l => l.StartsWith("freq="));
    }

    private static string Id(Guid g) => g.ToString("D");

    /// <summary>What a drag of the marker's glyph does: moves on the canvas, then the release.</summary>
    private static void Drag(DataDisplayViewModel d, Guid id, params double[] ghz)
    {
        d.BeginCanvasGesture();
        foreach (double f in ghz)
        {
            var (c, t, m, _) = At(d, id);
            Assert.True(t.TrySetMarkerFrequency(m, f * 1e9, out _));
            c.OnMarkerMoved();
        }
        d.EndCanvasGesture();
    }

    [Fact]
    public async Task ChoosingAMarker_PutsThisOneAtItsFrequency_SaysWhose_AndIsOneUndoStep()
    {
        var (_, d) = await OpenAsync(Cdd());
        var (c, _, m2, _) = At(d, M2);
        var sources = c.FrequencySourcesFor(m2)!;
        Assert.Equal(["m1 — S(1,1)", "m3 — Gain"], sources.Select(s => s.Label));   // its own plot's first

        c.SetSameFrequencyAs(m2, sources[0].Id);
        Assert.Equal(1.0, GHz(d, M2));
        Assert.Equal("freq=1 GHz @ m1", FreqRow(d, M2));
        Assert.Equal("freq=1 GHz", FreqRow(d, M1));

        d.CheckpointEdits();
        d.UndoRedo.Undo();
        Assert.Equal(4.0, GHz(d, M2));
        Assert.Null(At(d, M2).M.FreqFrom);
        Assert.False(d.UndoRedo.CanUndo);
    }

    /// <summary>The leader's own drag stays one undo step, on one plot with its follower and with one on another plot, and a
    /// follower of a follower goes too, to the nearest sample its own sweep has.</summary>
    [Fact]
    public async Task DraggingTheLeader_TakesItsFollowers_AndUndoTakesThemAllBack()
    {
        var (_, d) = await OpenAsync(Cdd(m2From: Id(M1), m3From: Id(M2)));
        Assert.Equal((1.0, 1.0, 1.0), (GHz(d, M1), GHz(d, M2), GHz(d, M3)));

        Drag(d, M1, 1.5, 2.0, 2.7);
        Assert.Equal((2.7, 2.7, 3.0), (GHz(d, M1), GHz(d, M2), GHz(d, M3)));
        Assert.Equal("freq=3 GHz @ m2", FreqRow(d, M3));

        d.UndoRedo.Undo();
        Assert.Equal((1.0, 1.0, 1.0), (GHz(d, M1), GHz(d, M2), GHz(d, M3)));
        Assert.False(d.UndoRedo.CanUndo);
        d.UndoRedo.Redo();
        Assert.Equal((2.7, 2.7, 3.0), (GHz(d, M1), GHz(d, M2), GHz(d, M3)));
    }

    [Fact]
    public async Task MovingTheFollowerItself_LetsGo_AndUndoTakesItBackToTheLeader()
    {
        var (_, d) = await OpenAsync(Cdd(m2From: Id(M1)));
        Assert.True(At(d, M2).Box.TrySetFrequency(1.01e9));   // the sample it is on already: nothing moved
        Assert.NotNull(At(d, M2).M.FreqFrom);

        Assert.True(At(d, M2).Box.TrySetFrequency(3e9));
        Assert.Equal((1.0, 3.0, "freq=3 GHz"), (GHz(d, M1), GHz(d, M2), FreqRow(d, M2)));
        Drag(d, M1, 2.0);
        Assert.Equal(3.0, GHz(d, M2));

        d.UndoRedo.Undo();
        d.UndoRedo.Undo();
        Assert.Equal((1.0, 1.0, "freq=1 GHz @ m1"), (GHz(d, M1), GHz(d, M2), FreqRow(d, M2)));
    }

    [Fact]
    public async Task ArrowKeys_WithBothSelected_StepTheLeaderOnce_AndTheFollowerStaysOnIt()
    {
        var (_, d) = await OpenAsync(Cdd(m2From: Id(M1)));
        var boxes = d.MarkerInfoBoxes.Where(b => b.Marker.Id == M1 || b.Marker.Id == M2).ToList();
        Assert.Equal(2, boxes.Count);
        foreach (var b in boxes) b.IsSelected = true;
        Assert.True(d.Plots[0].StepSelectedMarkers(+1));
        Assert.Equal((1.1, 1.1, "freq=1.1 GHz @ m1"), (GHz(d, M1), GHz(d, M2), FreqRow(d, M2)));

        boxes[0].IsSelected = boxes[0].Marker.Id == M2;
        boxes[1].IsSelected = boxes[1].Marker.Id == M2;
        Assert.True(d.Plots[0].StepSelectedMarkers(+1));
        Assert.Equal((1.1, 1.2, "freq=1.2 GHz"), (GHz(d, M1), GHz(d, M2), FreqRow(d, M2)));
    }

    [Fact]
    public async Task ALoopIsRefused_AHandWrittenOneStops_AndADeletedLeaderLeavesTheMarkerWhereItWas()
    {
        var (_, d) = await OpenAsync(Cdd(m2From: Id(M1)));
        var (c, t1, m1, _) = At(d, M1);
        var items = c.FrequencySourcesFor(m1)!;
        Assert.Equal("m2 already follows m1", items.Single(s => s.Name == "m2").Refusal);

        c.RemoveMarkerWithUndo(m1, t1);
        Assert.Equal((1.0, "freq=1 GHz"), (GHz(d, M2), FreqRow(d, M2)));
        d.UndoRedo.Undo();
        Assert.Equal("freq=1 GHz @ m1", FreqRow(d, M2));

        var (_, loop) = await OpenAsync(Cdd(m1From: Id(M2), m2From: Id(M1)));
        Assert.Equal(GHz(loop, M1), GHz(loop, M2));
    }

    /// <summary>A Maximum marker's follower sits at the peak the window shows, and goes to the next one when a pan takes
    /// the first out of view.</summary>
    [Fact]
    public async Task AFollowerOfAMaximum_SitsAtThePeakInView()
    {
        var (_, d) = await OpenAsync(Cdd(m2From: Id(M3)));
        var (c, _, m3, box) = At(d, M3);
        m3.Function = MarkerFunction.Maximum;
        box.OnMarkerMoved();
        Assert.Equal(2.0, GHz(d, M2));

        var axes = c.PlotVM.Plot.Axes;
        var w = axes.Window;
        double scale = w.Right > 1e6 ? 1e9 : 1;
        axes.Window = new PlotRect(2.5 * scale, w.Y, 2 * scale, w.Height);
        c.RefreshMarkerReadouts();
        Assert.Equal(3.0, GHz(d, M2));
    }

    /// <summary>The file's round trip, a leader given by name, a display that uses none of it, a pasted pair, and
    /// <c>circuitrf render --marker</c>.</summary>
    [Fact]
    public async Task SavedPastedAndRendered_TheFollowerKeepsItsLeader()
    {
        string cdd = Cdd(m2From: "m1");
        var (w, d) = await OpenAsync(cdd);
        Assert.False(w.HasUnsavedChanges());
        Assert.Equal((1.0, Id(M1)), (GHz(d, M2), At(d, M2).M.FreqFrom));

        var json = PlotExporter.BuildContainersJson([d.Plots[0]]);
        var copy = (await d.PasteFromConfigAsync(JsonSerializer.Deserialize<DataDisplayConfig>(json, DataDisplayJson.Options)!))[0].PlotVM.Plot;
        Assert.Equal(Id(copy.Traces[0].Markers[0].Id), copy.Traces[1].Markers[0].FreqFrom);
        Assert.NotEqual(Id(M1), copy.Traces[1].Markers[0].FreqFrom);

        string svg = Path.Combine(_dir, "x.svg");
        var (exit, _, err) = CircuitRF.Ui.Tests.Optimization.OptCli.Run("render", cdd, "-o", svg, "--marker", "m1=2.5GHz");
        Assert.True(exit == 0, err);
        // m2 was saved at 4 GHz, so both boxes reading 2.5 is the follower having gone with the override.
        string text = File.ReadAllText(svg);
        Assert.Contains("2.5 GHz @ m1", System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", ""));

        Assert.DoesNotContain("FreqFrom", File.ReadAllText(Cdd()));
    }
}

// The de-embedding arrow of a wave or wall port (Em3dDeembedArrow): its geometry, which ports show one, and that a vector export
// holds it only while its port is selected.

using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using CircuitRF.Render.Scene3D;
using CircuitRF.Ui.ThreeD;
using CircuitRF.Ui.Views.Viewer3D;
using Xunit;

namespace CircuitRF.Ui.Tests.ThreeD;

public sealed class DeembedArrowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-deembed-" + Guid.NewGuid().ToString("N")[..12]);
    private readonly List<C3dEditorViewModel> _open = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _posted = new();

    public DeembedArrowTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var vm in _open) vm.Dispose();
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private const double Mm = 1e-3;

    private static Em3dPort Port(Em3dPortKind kind, double shift) =>
        new(1, "port/1", "line", "ground", new Point3(0, -2 * Mm, 0), new Point3(0, 2 * Mm, 3 * Mm), new Point3(0, 0, 1), Complex.One,
            new Em3dReferencePlane(new Point3(0, 0, 1.5 * Mm), new Point3(1, 0, 0), shift)) { Kind = kind };

    private static Em3dDeembedArrow? Arrow(Em3dPort p) => Em3dDeembedArrow.Of(p, m => $"{m * 1e3:0.###} mm");

    /// <summary>From the face's centre along the reference plane's normal by the shift, the outline on the moved plane; negative is
    /// outward; a plane on its face, a lumped port and a Floquet port have no arrow.</summary>
    [Fact]
    public void TheArrow_RunsFromTheFace_AlongTheNormal_ByTheShift()
    {
        var wave = Arrow(Port(Em3dPortKind.Wave, 5 * Mm))!;
        Assert.Equal(new Point3(0, 0, 1.5 * Mm), wave.From);
        Assert.Equal(new Point3(5 * Mm, 0, 1.5 * Mm), wave.To);
        Assert.Equal("5 mm", wave.Label);
        Assert.Equal(4, wave.Outline.Count);
        Assert.All(wave.Outline, s => Assert.Equal((5 * Mm, 5 * Mm), (s.A.X, s.B.X)));

        Assert.Equal(-2 * Mm, Arrow(Port(Em3dPortKind.Wave, -2 * Mm))!.To.X, 12);

        // a wall port: the solved gap on the xmax face, its line from -0.5 to 0.7 mm, 1 mm above its return
        var gap = Port(Em3dPortKind.Lumped, 4 * Mm) with
        {
            ReferencePlane = new Em3dReferencePlane(new Point3(20 * Mm, 0.1 * Mm, 1 * Mm), new Point3(-1, 0, 0), 4 * Mm),
            Wall = new Em3dWallPort("xmax", 0, 20 * Mm, -1, 0.1 * Mm, -0.5 * Mm, 0.7 * Mm, 1 * Mm, 1 * Mm, "line"),
        };
        var wall = Arrow(gap)!;
        Assert.Equal((20 * Mm, 0.1 * Mm, 1 * Mm), (wall.From.X, wall.From.Y, wall.From.Z));
        Assert.Equal(16 * Mm, wall.To.X, 12);
        Assert.Equal((-0.5 * Mm, 0.7 * Mm), (wall.Outline.Min(s => s.A.Y), wall.Outline.Max(s => s.A.Y)));

        Assert.Null(Arrow(Port(Em3dPortKind.Wave, 0)));
        Assert.Null(Arrow(Port(Em3dPortKind.Lumped, 5 * Mm)));
        Assert.Null(Arrow(Port(Em3dPortKind.Wave, 5 * Mm) with { Floquet = (Em3dFloquet)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Em3dFloquet)) }));
    }

    /// <summary>A raw run's note names the wall ports whose distance it did not apply, and only those.</summary>
    [Fact]
    public void ARawRunsNote_NamesTheWallPorts_WhoseDistanceWasNotApplied()
    {
        var wall = new Em3dWallPort("xmax", 0, 20 * Mm, -1, 0, -0.5 * Mm, 0.5 * Mm, 1 * Mm, 1 * Mm, "line");
        Em3dPort[] ports =
        [
            Port(Em3dPortKind.Lumped, 5 * Mm) with { Wall = wall },
            Port(Em3dPortKind.Lumped, 0) with { Number = 2, Wall = wall },
            Port(Em3dPortKind.Wave, 3 * Mm) with { Number = 3 },
        ];
        Assert.EndsWith("De-embed distance not applied: port 1 (5 mm).", CircuitRF.Design.Em3d.Em3dWallCalibration.RawNote(ports));
        Assert.DoesNotContain("De-embed", CircuitRF.Design.Em3d.Em3dWallCalibration.RawNote(ports[1..]));
    }

    private void Settle(C3dEditorViewModel vm)
        => Assert.True(SpinWait.SpinUntil(() =>
                       {
                           while (_posted.TryDequeue(out var a)) a();
                           return vm.AdoptedGeneration == vm.Viewer.Source.Requested;
                       }, TimeSpan.FromSeconds(60)),
                       "the scene never settled");

    /// <summary>testdata/pwl's coupled pair with two wall ports on its xmin face.</summary>
    private C3dEditorViewModel WithWallPorts()
    {
        string dir = FixturePaths.Require("testdata/pwl");
        var doc = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "coupled_line_L20000um.c3d")))!.AsObject();
        foreach (var o in doc["Objects"]!.AsArray())
            if (((string?)o!["Name"])!.StartsWith("strip", StringComparison.Ordinal)) { o["Rect"]!["Min"]![0] = 0; o["Rect"]!["Size"]![0] = 20000000; }
        doc["Ports"] = new JsonArray();
        File.Copy(Path.Combine(dir, "pwl.ctech"), Path.Combine(_root, "pwl.ctech"), overwrite: true);
        string path = Path.Combine(_root, "pair.c3d");
        File.WriteAllText(path, doc.ToJsonString());
        var vm = new C3dEditorViewModel(path, C3dPersistence.LoadFromFile(path), () => new PatchRecordingBackend(), () => null, _posted.Enqueue);
        _open.Add(vm);
        vm.RestoreActiveSetup("Palace");
        vm.Viewer.Resized(400, 300);
        vm.Start();
        Settle(vm);
        vm.SetActiveSetup("Palace");
        Settle(vm);
        Assert.Null(vm.MakeWallPorts(0, vm.ShownAirBox!.Min.X));
        Settle(vm);
        return vm;
    }

    /// <summary>The SVG device numbers its clip paths from one counter per process, so two exports of one picture differ there.</summary>
    private static string Plain(string svg) => System.Text.RegularExpressions.Regex.Replace(svg, "cl_[0-9a-f]+", "cl");

    private static string Svg(C3dEditorViewModel vm) => Plain(Viewer3DVectorExport.Picture(vm.Viewer, 400, 300, out _)!.Svg());

    private static string Sheet(C3dEditorViewModel vm)
        => Plain(Encoding.UTF8.GetString(Em3dDrawingExport.Sheet(vm.Viewer.Scene.Problem!, new Dictionary<string, SkiaSharp.SKColor>(), ColorTheme.BuiltIn,
            new Em3dDrawingRequest { Format = Em3dDrawingFormat.Svg, DeembedArrows = vm.DeembedArrows() }, out _, out _)));

    [Fact]
    public void ASelectedPortWithADistance_ShowsItsArrow_InTheViewAndInAnExport()
    {
        var vm = WithWallPorts();
        void Select(params string[] names)
        {
            if (names.Length == 0) vm.Viewer.SetSelection([]);          // a click on nothing in the view
            vm.TreeSelectionChanged([.. vm.Tree.SelectMany(g => g.Items).Where(t => names.Contains(t.Name))]);
        }
        Assert.Null(vm.SetPortDeembed(vm.Document.Ports[0], 2000));
        Settle(vm);
        Select();
        Assert.Empty(vm.DeembedArrows());
        string plain = Svg(vm), plainSheet = Sheet(vm);

        Select("port/1", "port/2");
        var one = Assert.Single(vm.DeembedArrows());
        Assert.Equal(2 * Mm, one.To.X - one.From.X, 9);
        string ink = $"#{Em3dDeembedArrow.Colour.R:X2}{Em3dDeembedArrow.Colour.G:X2}{Em3dDeembedArrow.Colour.B:X2}";
        Assert.DoesNotContain(ink, plain, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ink, plainSheet, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(ink, Svg(vm), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(ink, Sheet(vm), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<image", Svg(vm), StringComparison.Ordinal);
        Select();
        Assert.Equal(plain, Svg(vm));
        Assert.Equal(plainSheet, Sheet(vm));

        Assert.Null(vm.SetPortDeembed(vm.Document.Ports[1], -500));
        Settle(vm);
        Select("port/1", "port/2");
        Assert.Equal(2, vm.DeembedArrows().Count);

        // the box as it is typed, then a hidden port
        Select("port/1");
        vm.PreviewDeembed(vm.Document.Ports[0], 3000);
        Assert.Equal(3 * Mm, Assert.Single(vm.DeembedArrows()) is var a ? a.To.X - a.From.X : 0, 9);
        vm.PreviewDeembed(null, null);
        vm.Tree.SelectMany(g => g.Items).Single(t => t.Name == "port/1").IsVisible = false;
        Assert.Empty(vm.DeembedArrows());
    }
}

using System.Collections.Concurrent;
using System.Numerics;
using CircuitRF.Design.ThreeD;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Edit;
using CircuitRF.Ui.Tests.Em3d;
using CircuitRF.Ui.ThreeD;
using CircuitRF.Ui.ThreeD.Operations;
using Xunit;

namespace CircuitRF.Ui.Tests.ThreeD;

/// <summary>
/// Select All Objects, then a gizmo drag: every object the commit will move is in the live preview. The 3D Connector's
/// housing is a Boolean that KEEPS its bore as a solid of its own; the bore moved on the drop and stood still while dragged.
/// </summary>
public sealed class SelectAllMovePreviewTests
{
    /// <summary>The placed board is its own row after Select All, not its parts' rows out of sight below it, so Copy takes it too. With a
    /// part hidden it still is, and H then leaves that part hidden. One part picked alone is that part.</summary>
    [KernelFact]
    public void SelectAll_SelectsAPlacedCellsRow()
    {
        using var vm = Open();
        string[] Rows() => [.. vm.SelectedTreeItems.Select(r => r.Name)];
        string[] all = ["B1", "bore", "housing", "pin", "port/1", "port/2"];
        vm.Viewer.SelectAllObjects();
        Assert.Equal(all, Rows().Order());
        Assert.Equal([0], vm.CopySelectionOf(vm.SelectedTreeItems).Selection!.Instances);
        Assert.Equal([0, 1], vm.CopySelectionOf(vm.SelectedTreeItems).Selection!.Ports.Order());

        var laminate = vm.SceneObject("B1/Laminate")!;
        vm.Viewer.SetVisibleEverywhere(laminate.Id, false);
        vm.Viewer.SelectAllObjects();
        Assert.Equal(all, Rows().Order());
        Assert.Equal(C3dSelectionVisibility.AllVisible, vm.SelectionVisibility);

        vm.Viewer.SetSelection([Scene3DItem.OfObject(vm.SceneObject("B1/Top Copper/1")!.Id)]);
        Assert.Equal(["B1/Top Copper/1"], Rows());
    }

    /// <summary>Select All takes the ports, and what follows acts on them with the objects as one entry: a Move carries them by the same
    /// step, and Delete leaves nothing behind.</summary>
    [KernelFact]
    public void AfterSelectAll_MoveAndDelete_TakeThePortsToo()
    {
        using var vm = Open();
        long[] Offsets() => [.. vm.Document.Ports.OrderBy(p => p.Number).Select(p => p.Offset)];
        long BoardX() => vm.Document.Instances.Single().Placement.Origin.X;
        var ports = Offsets();
        long board = BoardX();
        int entries = vm.UndoEntries;

        vm.Viewer.SelectAllObjects();
        vm.StartMove(C3dMoveLock.AxisX);
        var move = Assert.IsType<MoveTool>(vm.Tool);
        move.SetBase(new C3dPoint3(0, 0, 0), exact: true);
        vm.OpenField(null);
        vm.FieldText = "1";
        vm.FieldEnter();
        long d = BoardX() - board;
        Assert.NotEqual(0, d);
        Assert.Equal([ports[0], ports[1] + d], Offsets());      // P1 is on an XZ plane: X moves its rectangle, not its offset
        Assert.Equal(entries + 1, vm.UndoEntries);
        vm.UndoRedo.Undo();
        Assert.Equal(ports, Offsets());
        Assert.Equal(board, BoardX());
        Settle(vm, _posted);

        vm.Viewer.SelectAllObjects();
        Assert.True(vm.DeleteSelection());
        Assert.Empty(vm.Document.Objects);
        Assert.Empty(vm.Document.Instances);
        Assert.Empty(vm.Document.Ports);
        vm.UndoRedo.Undo();
        Assert.Equal((2, 1, 2), (vm.Document.Objects.Count, vm.Document.Instances.Count, vm.Document.Ports.Count));
    }

    /// <summary>G with the cursor on a point off the drawing plane: the selection stays under a still cursor and then follows it at that
    /// point's height, and the grid snap is on that plane. Seen edge-on to the drawing plane, it follows the cursor too.</summary>
    [KernelFact]
    public void G_OffTheDrawingPlane_FollowsTheCursorFromWhereTheSelectionIs()
    {
        using var vm = Open();
        uint housing = vm.SceneObject("housing")!.Id;
        C3dTransform At(float x)
        {
            vm.Viewer.Hover(x, 150);
            vm.Viewer.OnPicked(housing, 0, Vector3.Zero, true);
            return vm.Tool is MoveTool m ? Assert.NotNull(m.Current(vm.CursorInput(), out _)).Transform : default;
        }
        foreach (var view in new[] { StandardView3D.Iso, StandardView3D.Front })
        {
            vm.Viewer.StandardViewCommand.Execute(view);
            vm.Viewer.FitCommand.Execute(null);
            vm.Viewer.SelectAllObjects();
            At(200);
            vm.StartMove();
            var from = Assert.NotNull(Assert.IsType<MoveTool>(vm.Tool).Base);
            Assert.NotEqual(0, from.Z);

            var still = At(200);
            var moved = At(260);
            double Length(C3dTransform t) => Math.Sqrt(t.Tx * t.Tx + t.Ty * t.Ty + t.Tz * t.Tz);
            Assert.True(Length(still) < 0.2 * Length(moved), $"{view}: {Length(still)} of {Length(moved)} with the cursor still");
            if (view == StandardView3D.Iso)
            {
                Assert.Equal(0, moved.Tz);
                Assert.Equal(from.Z, vm.Viewer.SnapGrid.OffsetDbu);
            }
            vm.Disarm();
            Assert.Equal(0, vm.Viewer.SnapGrid.OffsetDbu);
        }
    }

    /// <summary>The ports' numbers and sheets are drawn where the move puts them, with the metal: while it follows the cursor, between the
    /// drop and the rebuilt scene, and after.</summary>
    [KernelFact]
    public void MovingEverything_ThePortNumbersAndSheetsFollow_ThroughTheDrop()
    {
        var posted = new BlockingCollection<Action>();
        using var vm = Open("3D Connector", "Launch", posted);
        vm.Viewer.SelectAllObjects();
        FollowsThroughTheDrop(vm, posted, _ => true, sheets: 2);
    }

    /// <summary>What is drawn on an object follows it: a probe's and a heat source's name, and the tints on its faces. A probe placed by
    /// its own coordinates does not, since the move leaves it where it is.</summary>
    [KernelFact]
    public void MovingAnObject_TheThermalNamesOnItFollow_ThroughTheDrop()
    {
        var posted = new BlockingCollection<Action>();
        using var vm = Open("Thermal Channel vs Surface", "One Finger", posted);
        vm.Viewer.SetSelection([Scene3DItem.OfObject(vm.SceneObject("channel")!.Id)]);
        FollowsThroughTheDrop(vm, posted, text => text.StartsWith("channel_T", StringComparison.Ordinal) || text.StartsWith("hot_spot", StringComparison.Ordinal), sheets: 0);
    }

    private static void FollowsThroughTheDrop(C3dEditorViewModel vm, BlockingCollection<Action> posted, Func<string, bool> follows, int sheets)
    {
        (List<(string Text, double X)> Labels, List<double> Sheets) Drawn()
        {
            var o = new CircuitRF.Ui.Viewer3D.Viewer3DDrawOverlay();
            vm.FillDrawOverlay(o);
            // a symmetry plane spans the model, so its corner goes where the rebuilt model's extent puts it
            return ([.. o.Labels.Where(l => !l.Text.StartsWith("Symmetry", StringComparison.Ordinal)).Select(l => (l.Text, l.At.X * 1e6))], [.. o.Ports.Select(p => p.Corners[0].X * 1e6)]);
        }
        var before = Drawn();
        double gizmo = Assert.NotNull(vm.GizmoPivot).X * 1e6;
        Assert.Contains(before.Labels, l => follows(l.Text));
        Assert.Equal(sheets, before.Sheets.Count);
        void At(double by)
        {
            var now = Drawn();
            Assert.Equal(before.Labels.Select(l => l.Text), now.Labels.Select(l => l.Text));
            Assert.All(before.Labels.Zip(now.Labels), p => Assert.Equal(p.First.X + (follows(p.First.Text) ? by : 0), p.Second.X, 0.05));
            Assert.All(before.Sheets.Zip(now.Sheets), p => Assert.Equal(p.First + by, p.Second, 0.05));
        }

        vm.Viewer.StandardViewCommand.Execute(StandardView3D.Iso);
        vm.Viewer.FitCommand.Execute(null);
        vm.StartMove(C3dMoveLock.AxisX);
        var move = Assert.IsType<MoveTool>(vm.Tool);
        move.SetBase(new C3dPoint3(0, 0, 0), exact: true);
        vm.Viewer.Hover(260, 150);
        vm.Viewer.OnPicked(0, 0, Vector3.Zero, false);
        double by = Assert.NotNull(move.Current(vm.CursorInput(), out _)).Transform.Tx / vm.Document.DbuPerMicron;
        Assert.True(Math.Abs(by) > 1, $"{by} µm");
        At(by);
        var preview = vm.Viewer.View.Preview!;
        foreach (var tint in vm.Viewer.Scene.Objects.Where(o => o.Tint && vm.Viewer.Selection.Any(s => o.Name.Contains(vm.Viewer.Scene.Objects[s.Object - 1].Name + "/", StringComparison.Ordinal))))
            Assert.True(preview.IsMoving(tint.Id), tint.Name);

        vm.DrawClick(Avalonia.Input.KeyModifiers.None, 1);
        Assert.Null(vm.Tool);
        Assert.NotEqual(vm.AdoptedGeneration, vm.Viewer.Source.Requested);
        void Dropped()
        {
            At(by);
            Assert.Equal(gizmo + by, Assert.NotNull(vm.GizmoPivot).X * 1e6, 0.6);       // its pivot is rounded to the snap grid's unit
        }
        Dropped();                                          // the old scene still up
        Settle(vm, posted, Dropped);
        Assert.Null(vm.Viewer.View.Preview);
    }

    /// <summary>A die moved by its part: the wire stuck to its BONDPAD is drawn, as it goes, re-shaped to where the pad is going, its
    /// stale solid hidden until the move ends, and shown again when it is cancelled.</summary>
    [KernelFact]
    public void MovingADie_TheWireOnItsBondPadFollowsLive()
    {
        var posted = new BlockingCollection<Action>();
        using var vm = Open("Passivated Pad", "4 Bonded Pad", posted);
        var wire = vm.SceneObject("w1")!;
        var w1 = vm.Document.Objects.OfType<C3dWire>().Single();
        vm.Viewer.SetSelection([Scene3DItem.OfObject(vm.SceneObject("U1/Metal2/1")!.Id)]);
        vm.Viewer.StandardViewCommand.Execute(StandardView3D.Iso);
        vm.Viewer.FitCommand.Execute(null);
        vm.StartMove(C3dMoveLock.AxisY);
        var move = Assert.IsType<MoveTool>(vm.Tool);
        move.SetBase(new C3dPoint3(0, 0, 0), exact: true);
        vm.Viewer.Hover(260, 150);
        vm.Viewer.OnPicked(0, 0, Vector3.Zero, false);
        var t = Assert.NotNull(move.Current(vm.CursorInput(), out _)).Transform;
        Assert.True(Math.Abs(t.Ty) > 1000, $"{t.Ty} DBU");

        var o = new CircuitRF.Ui.Viewer3D.Viewer3DDrawOverlay();
        vm.FillDrawOverlay(o);
        var (x, y, z) = t.Apply(w1.Points[0]);
        var foot = DrawGeometry.Metres(new C3dPoint3((long)x, (long)y, (long)z), vm.Document.DbuPerMicron);
        var wedge = DrawGeometry.Metres(w1.Points[^1], vm.Document.DbuPerMicron);
        static bool Near(CircuitRF.Engine.Em3d.Point3 a, CircuitRF.Engine.Em3d.Point3 b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z) < 2e-9;
        Assert.Contains(o.Rubber, s => Near(s.A, foot));
        Assert.Contains(o.Rubber, s => Near(s.B, wedge));
        Assert.False(vm.Viewer.View.Visible[wire.Id - 1]);

        Assert.True(vm.DrawKey(Avalonia.Input.Key.Escape, Avalonia.Input.KeyModifiers.None));
        Assert.True(vm.Viewer.View.Visible[wire.Id - 1]);
    }

    /// <summary>Runs what the editor posts until the scene last asked for is adopted; <paramref name="each"/> after every one, as a frame
    /// drawn between them would see it.</summary>
    private static void Settle(C3dEditorViewModel vm, BlockingCollection<Action> posted, Action? each = null)
    {
        while (vm.AdoptedGeneration != vm.Viewer.Source.Requested)
        {
            Assert.True(posted.TryTake(out var run, TimeSpan.FromSeconds(120)));
            run!();
            each?.Invoke();
        }
    }

    private static C3dEditorViewModel Open(string example, string cell, BlockingCollection<Action> posted)
    {
        string ws = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", example), c3d = Path.Combine(ws, cell, "3d", cell + ".c3d");
        var vm = new C3dEditorViewModel(c3d, C3dPersistence.LoadFromFile(c3d), () => new PatchRecordingBackend(), () => Path.Combine(ws, ".cws"), posted.Add);
        vm.Viewer.Resized(400, 300);
        vm.Start();
        Settle(vm, posted);
        return vm;
    }

    /// <summary>What the editor posts from the thread that builds its scenes. Run on the test's own thread, as the application runs it on the
    /// UI thread: run where it is posted, a scene that finishes before its request returns is dropped and never adopted.</summary>
    private readonly BlockingCollection<Action> _posted = [];

    private C3dEditorViewModel Open()
    {
        string ws = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "3D Connector"), c3d = Path.Combine(ws, "Launch", "3d", "Launch.c3d");
        var vm = new C3dEditorViewModel(c3d, C3dPersistence.LoadFromFile(c3d), () => new PatchRecordingBackend(), () => Path.Combine(ws, ".cws"), _posted.Add);
        vm.Viewer.Resized(400, 300);
        vm.Start();
        Settle(vm, _posted);
        return vm;
    }

    [KernelFact]
    public void AGizmoDragAfterSelectAll_PreviewsEverySelectedObject_AndAKeptTool()
    {
        using var vm = Open();
        vm.Viewer.FitCommand.Execute(null);

        vm.Viewer.SelectAllObjects();
        var bore = vm.SceneObject("bore")!;
        Assert.Contains(vm.Viewer.View.Selection, s => s.Object == bore.Id);
        vm.Viewer.Hover(200, 150);
        Assert.True(vm.GizmoDrag(GizmoHandle.AxisX));
        vm.Viewer.Hover(260, 150);
        vm.Viewer.OnPicked(0, 0, Vector3.Zero, false);

        var preview = Assert.IsType<Scene3DPreview>(vm.Viewer.View.Preview);
        Assert.All(vm.Viewer.View.Selection, s => Assert.True(preview.IsMoving(s.Object), vm.Viewer.Scene.Objects[s.Object - 1].Name));
        Assert.True(preview.IsMoving(bore.Id));
        vm.GizmoCancel();
    }
}

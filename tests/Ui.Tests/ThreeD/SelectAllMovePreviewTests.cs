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
        Assert.True(SpinWait.SpinUntil(() => vm.AdoptedGeneration == vm.Viewer.Source.Requested, TimeSpan.FromSeconds(120)));

        vm.Viewer.SelectAllObjects();
        Assert.True(vm.DeleteSelection());
        Assert.Empty(vm.Document.Objects);
        Assert.Empty(vm.Document.Instances);
        Assert.Empty(vm.Document.Ports);
        vm.UndoRedo.Undo();
        Assert.Equal((2, 1, 2), (vm.Document.Objects.Count, vm.Document.Instances.Count, vm.Document.Ports.Count));
    }

    private static C3dEditorViewModel Open()
    {
        string ws = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "3D Connector"), c3d = Path.Combine(ws, "Launch", "3d", "Launch.c3d");
        var vm = new C3dEditorViewModel(c3d, C3dPersistence.LoadFromFile(c3d), () => new PatchRecordingBackend(), () => Path.Combine(ws, ".cws"), a => a());
        vm.Viewer.Resized(400, 300);
        vm.Start();
        Assert.True(SpinWait.SpinUntil(() => vm.AdoptedGeneration == vm.Viewer.Source.Requested, TimeSpan.FromSeconds(120)));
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

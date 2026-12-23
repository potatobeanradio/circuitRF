// brief-em-port-plane-shift — the port's De-embed distance: the .clay key, the stamp, the cell refusal and the two boxes.

using CircuitRF.Core.Expressions;
using CircuitRF.Core.Design;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.ParametricEm;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.Tests.SchematicSync;
using Xunit;

namespace CircuitRF.Ui.Tests.Em;

public sealed class PortPlaneShiftTests : IDisposable
{
    private const int Dbu = 1000;
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-pps-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static long Mm(double mm) => (long)Math.Round(mm * 1000 * Dbu);

    /// <summary>A 20 mm line drawn in millimetres: port 1 an edge port, port 2 an edge port or an Uncalibrated one.</summary>
    private static LayoutView Line(bool secondUncalibrated)
    {
        var top = new LayerKey(1, 0);
        var v = new LayoutView { DbuPerMicron = Dbu, DisplayUnit = LayoutUnit.Mm };
        v.Shapes.Add(new RectShape { Layer = top, X1 = 0, Y1 = Mm(-1.45), X2 = Mm(20), Y2 = Mm(1.45) });
        v.Shapes.Add(new LabelShape { Layer = top, X = 0, Y = 0, Text = "1", Height = Mm(0.5), IsPort = true, PortDirection = LayoutRotation.R0 });
        v.Shapes.Add(new LabelShape { Layer = top, X = Mm(20), Y = 0, Text = "2", Height = Mm(0.5), IsPort = true,
                                      PortDirection = LayoutRotation.R180, PortUncalibrated = secondUncalibrated });
        return v;
    }

    private static EmSetup Setup() => new()
    {
        Name = "s", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar,
    };

    private EmLayoutSource Source(bool secondUncalibrated = false) =>
        new(Path.Combine(_dir, "a.clay"), Line(secondUncalibrated), StarterTechnologies.Pcb2Layer(), Dbu);

    private EmSetupEditorViewModel Panel(EmLayoutSource source)
    {
        var vm = new EmSetupEditorViewModel(Path.Combine(_dir, "s.cem"), Setup()) { ResolveLayout = _ => source };
        vm.Refresh();
        return vm;
    }

    /// <summary>One distance on the port's label serves the run, and a port no planar run calibrates leaves its own unused, with a warning.</summary>
    [Fact]
    public void ThePortsDistance_IsOnItsLabel_AndEveryRunUsesIt()
    {
        var source = Source(secondUncalibrated: true);
        var labels = source.View.Shapes.OfType<LabelShape>().ToList();
        Assert.DoesNotContain("PortDeembed", LayoutPersistence.Serialize(source.View));
        labels[0].PortDeembed = Mm(2);
        labels[1].PortDeembed = Mm(3);
        Assert.Equal(Mm(2), ((LabelShape)LayoutGeometry.Clone(labels[0])).PortDeembed);
        string text = LayoutPersistence.Serialize(source.View);
        Assert.Equal(text, LayoutPersistence.Serialize(LayoutPersistence.Deserialize(text)));

        var panel = Panel(source);
        Assert.Equal([2e-3, 0], panel.PlanarPorts.Select(p => p.PlaneShiftM));
        Assert.Equal(2e-3, Assert.Single(panel.ShiftedPlanes).A.X, 9);
        Assert.Contains(EmRunService.Preflight(Setup(), source).Warnings, w => w.Contains("Port 2's De-embed distance is not used"));
        labels[0].PortDeembed = -1;
        Assert.Contains(PlanarPlaneShift.InwardOnly, EmRunService.Preflight(Setup(), source).Refusal);

        var port = new PlanarPort(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50);
        Assert.NotEqual(EmSnpProvenance.PortHash([port]), EmSnpProvenance.PortHash([port with { PlaneShiftM = 1e-3 }]));
    }

    /// <summary>D6 — a schematic's EM cell takes no moved plane, and says so before its layout is planned.</summary>
    [Fact]
    public void AnEmCell_WithAMovedPlane_IsRefused()
    {
        var fx = EmCellFixture.Create("C1-through-line", _dir, AnalysisModel.Em);
        var target = EmCapability.Resolve(fx.P.CellDir, null, null, out var why)!;
        Assert.True(target is not null, why);
        var layout = LayoutPersistence.LoadFromFile(target.ClayPath);
        layout.Shapes.OfType<LabelShape>().First(l => l.IsPort).PortDeembed = 250 * layout.DbuPerMicron;
        LayoutPersistence.SaveToFile(target.ClayPath, layout);
        Assert.Null(EmEvaluation.Geometry(target, new Dictionary<string, Value>(), out var refusal));
        Assert.Contains("De-embed distance of 250 µm", refusal);
    }

    /// <summary>The setup's box shows the port's distance, moves the dashed plane while typing, and edits the port in the layout: one undo
    /// entry there, nothing in the setup.</summary>
    [Fact]
    public void TheSetupsBox_EditsThePortInTheLayout()
    {
        var source = Source(secondUncalibrated: true);
        var layout = new LayoutEditorViewModel(source.View);
        var port = source.View.Shapes.OfType<LabelShape>().First();
        var vm = Panel(source);
        vm.SetPortDeembed = (label, dbu) => layout.SetPortDeembed(source.View.Shapes.IndexOf(label), dbu);
        var (one, two) = (vm.PortRows[0], vm.PortRows[1]);
        Assert.Equal(("mm", true, false), (one.PlaneShiftUnit, one.PlaneShiftEnabled, two.PlaneShiftEnabled));

        int moved = 0;
        vm.ShiftedPlanesChanged += () => moved++;
        one.PlaneShiftText = "2.5";
        Assert.Equal(1, moved);
        Assert.Equal(2.5e-3, Assert.Single(vm.ShiftedPlanes).A.X, 9);
        Assert.Null(port.PortDeembed);

        vm.CommitPlaneShift(one);
        Assert.Equal((Mm(2.5), "2.5"), (port.PortDeembed, vm.PortRows[0].PlaneShiftText));
        Assert.False(vm.IsDirty);
        vm.PortRows[0].PlaneShiftText = "-1";
        vm.CommitPlaneShift(vm.PortRows[0]);
        Assert.Equal((Mm(2.5), PlanarPlaneShift.InwardOnly), (port.PortDeembed, vm.PortRows[0].PlaneShiftError));

        layout.UndoCommand.Execute(null);
        Assert.Null(port.PortDeembed);
        vm.Refresh();
        Assert.Equal("", vm.PortRows[0].PlaneShiftText);
        Assert.Empty(vm.ShiftedPlanes);
    }

    /// <summary>The Properties box commits one undo entry, takes no negative, and follows the layout's unit as it changes; the open
    /// setup's box shows the same distance in the new unit.</summary>
    [Fact]
    public void ThePropertiesBox_WritesThePort_AndFollowsTheLayoutsUnit()
    {
        var source = Source();
        var layout = new LayoutEditorViewModel(source.View);
        var props = new CircuitRF.Ui.ViewModels.LayoutShapePropertiesViewModel();
        props.SetContext(layout);
        var port = source.View.Shapes.OfType<LabelShape>().First();
        layout.SelectShapes([port]);

        props.CommitPortDeembedText("2.54");
        Assert.Equal(Mm(2.54), port.PortDeembed);
        Assert.Equal(("2.54", "mm"), (props.PortDeembedText, props.LengthUnit));
        props.CommitPortDeembedText("-1");
        Assert.Equal((Mm(2.54), PlanarPlaneShift.InwardOnly), (port.PortDeembed, props.PortDeembedError));

        layout.DisplayUnit = LayoutUnit.Mil;
        Assert.Equal(("100", "mil"), (props.PortDeembedText, props.LengthUnit));
        var panel = Panel(source);
        Assert.Equal(("100", "mil"), (panel.PortRows[0].PlaneShiftText, panel.PortRows[0].PlaneShiftUnit));

        layout.UndoCommand.Execute(null);
        Assert.Null(port.PortDeembed);
    }
}

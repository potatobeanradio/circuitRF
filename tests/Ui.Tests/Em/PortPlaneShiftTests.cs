// brief-em-port-plane-shift — the setup's half: the .cem key, the stamps, the cell refusal and the panel's box.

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

    private static EmSetup Setup(params EmPortPlaneShift[] shifts) => new()
    {
        Name = "s", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar, PortPlaneShifts = [.. shifts],
    };

    private EmLayoutSource Source(bool secondUncalibrated = false) =>
        new(Path.Combine(_dir, "a.clay"), Line(secondUncalibrated), StarterTechnologies.Pcb2Layer(), Dbu);

    private EmSetupEditorViewModel Editor(EmSetup setup)
    {
        string path = Path.Combine(_dir, "s.cem");
        EmSetupPersistence.SaveToFile(path, setup);
        var vm = new EmSetupEditorViewModel(path, setup) { ResolveLayout = _ => Source(secondUncalibrated: true) };
        vm.Refresh();
        return vm;
    }

    [Fact]
    public void TheKey_IsAbsentUntilStated_AndMovesBothStamps()
    {
        string plain = EmSetupPersistence.Serialize(Setup());
        Assert.DoesNotContain("PortPlaneShifts", plain);
        var stated = Setup(new EmPortPlaneShift(1, 1000));
        string text = EmSetupPersistence.Serialize(stated);
        Assert.Equal(text, EmSetupPersistence.Serialize(EmSetupPersistence.Deserialize(text)));
        Assert.Equal(text, EmSetupPersistence.Serialize(stated.Clone()));

        var port = new PlanarPort(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50);
        Assert.NotEqual(EmSnpProvenance.PortHash([port]), EmSnpProvenance.PortHash([port with { PlaneShiftM = 1e-3 }]));
        Assert.NotEqual(EmCellCache.KeyOf(Source(), Setup()), EmCellCache.KeyOf(Source(), stated));
    }

    [Fact]
    public void Preflight_NamesThePort_BeforeAnythingIsSolved()
    {
        string? Refusal(EmSetup s) => EmRunService.Preflight(s, Source(secondUncalibrated: true)).Refusal;
        Assert.Contains(PlanarPlaneShift.InwardOnly, Refusal(Setup(new EmPortPlaneShift(1, -5))));
        Assert.Contains("Clear port 2's plane shift", Refusal(Setup(new EmPortPlaneShift(2, 5))));
        var crossSection = Setup(new EmPortPlaneShift(1, 1000));
        crossSection.AnalysisKind = EmAnalysisKind.CrossSection;
        Assert.Contains("Port 1", EmRunService.Preflight(crossSection, Source()).Refusal);
    }

    /// <summary>D6 — a schematic's EM cell takes no moved plane, and says so before its layout is planned.</summary>
    [Fact]
    public void AnEmCell_WithAMovedPlane_IsRefused()
    {
        var fx = EmCellFixture.Create("C1-through-line", _dir, AnalysisModel.Em);
        var target = EmCapability.Resolve(fx.P.CellDir, null, null, out var why)!;
        Assert.True(target is not null, why);
        target.Setup.PortPlaneShifts = [new EmPortPlaneShift(1, 250)];
        Assert.Null(EmEvaluation.Geometry(target, new Dictionary<string, Value>(), out var refusal));
        Assert.Contains("moves port 1's reference plane 250", refusal);
        Assert.Contains("Clear port 1's plane shift", refusal);
    }

    [Fact]
    public void TheBox_IsInTheLayoutsUnit_FollowsTyping_AndCommitsOnce()
    {
        var vm = Editor(Setup());
        var (one, two) = (vm.PortRows[0], vm.PortRows[1]);
        Assert.Equal(("mm", true, false), (one.PlaneShiftUnit, one.PlaneShiftEnabled, two.PlaneShiftEnabled));

        int moved = 0;
        vm.ShiftedPlanesChanged += () => moved++;
        one.PlaneShiftText = "2.5";
        Assert.Equal(1, moved);
        Assert.Equal(2.5e-3, Assert.Single(vm.ShiftedPlanes).A.X, 9);
        Assert.Empty(vm.Working.PortPlaneShifts);

        vm.CommitPlaneShift(one);
        Assert.Equal(new EmPortPlaneShift(1, 2500), Assert.Single(vm.Working.PortPlaneShifts));
        Assert.Equal("2.5", vm.PortRows[0].PlaneShiftText);

        vm.PortRows[0].PlaneShiftText = "-1";
        vm.CommitPlaneShift(vm.PortRows[0]);
        Assert.Equal(PlanarPlaneShift.InwardOnly, vm.PortRows[0].PlaneShiftError);
        Assert.Equal(2500, vm.Working.PlaneShiftUm(1));

        vm.PortRows[0].PlaneShiftText = "";
        vm.CommitPlaneShift(vm.PortRows[0]);
        Assert.Empty(vm.Working.PortPlaneShifts);
        Assert.Empty(vm.ShiftedPlanes);
    }
}

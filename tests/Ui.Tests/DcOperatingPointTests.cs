using System.Linq;
using CircuitRF.Core.Elaboration;
using CircuitRF.Engine;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using RfCore.Data;

namespace CircuitRF.Ui.Tests;

/// <summary>View ▸ Show DC Operating Point: the labels a DC result puts on the schematic, and their going stale.</summary>
public sealed class DcOperatingPointTests
{
    private static EditableComponent Part(string name, SymbolKind kind, double x, double y, string? param = null, string? value = null)
    {
        var c = new EditableComponent { InstanceName = name, Symbol = kind, X = x, Y = y };
        if (param is not null) c.Parameters.Add(new EditableParameter { Name = param, Expression = value! });
        return c;
    }

    private static EditableWire Wire(params (double X, double Y)[] pts)
    {
        var w = new EditableWire();
        w.Points.AddRange(pts);
        return w;
    }

    /// <summary>12 V into a 200 Ω / 100 Ω divider through a current probe: the rail at 12 V, the midpoint at 4 V,
    /// 40 mA through the probe.</summary>
    private static SchematicEditModel Divider()
    {
        var m = new SchematicEditModel();
        m.Components.Add(Part("V1",  SymbolKind.Vdc,      -1000, 200, "Vdc", "12"));   // + (-1000,0), − (-1000,400)
        m.Components.Add(Part("G1",  SymbolKind.Ground,   -1000, 400));
        m.Components.Add(Part("IP1", SymbolKind.IProbe,    -600, -100));                // np (-600,0), nm (-500,0)
        m.Components.Add(Part("R1",  SymbolKind.Resistor,     0, 200, "R", "200"));     // (0,0) .. (0,400)
        m.Components.Add(Part("R2",  SymbolKind.Resistor,     0, 600, "R", "100"));     // (0,400) .. (0,800)
        m.Components.Add(Part("G2",  SymbolKind.Ground,       0, 800));
        m.Wires.Add(Wire((-1000, 0), (-600, 0)));
        m.Wires.Add(Wire((-500, 0), (0, 0)));
        return m;
    }

    [Fact]
    public void ADividersRun_LabelsEachNetAtAPin_AndTheProbeWithItsCurrent()
    {
        var model = Divider();
        var ext = NetExtractor.Extract(model, "tb");
        var nl  = new Elaborator(ext.Library).Elaborate(ext.TestBench);
        var ds  = DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl);

        var labels = DcOperatingPoint.Build(ext.PinNets, [new AnalysisResult("DC1", ds)])!;

        // The midpoint's first pin is R1's lower end, (0,400); the label sits just up and to the right of it.
        Assert.Contains(new DcOpLabel(30, 370, "4 V"), labels);
        Assert.Contains(labels, l => l.Text == "12 V");
        Assert.Contains(labels, l => l.Text == "40 mA");
        Assert.DoesNotContain(labels, l => l.Text == "0 V");       // ground carries no label
        Assert.Equal(4, labels.Count);                            // rail (both sides of the probe), midpoint, probe
    }

    [Fact]
    public void ADevicesOperatingPointVariables_AreListedBesideIt_OnlyTheOnesWorthAGlance()
    {
        var ds = new DataSet();
        ds.Add("V", new DataCube([new Axis("node", [0.0], "V", ["c"])], [2.5]));
        ds.Add("OP", new DataCube([new Axis("opvar", [0.0, 1, 2], "", ["Q1.cbe", "Q1.gm", "Q1.ic"])], [1e-12, 0.04, 1e-3]));
        NetExtractor.PinNet[] pins = [new("Q1", 0, 0, 0, "c"), new("Q1", 1, -100, 100, "b"), new("Q1", 2, 0, 200, "0")];

        var labels = DcOperatingPoint.Build(pins, [new AnalysisResult("DC1", ds)])!;

        Assert.Equal(["2.5 V", "gm = 40 mS", "ic = 1 mA"], labels.Select(l => l.Text));
        Assert.Equal(labels[1].X, labels[2].X);
        Assert.True(labels[2].Y > labels[1].Y);
    }

    /// <summary>The two sides of a current probe sit at one voltage with their pins a probe's length apart: one label, not
    /// the same text printed over itself.</summary>
    [Fact]
    public void TwoNearbyNetsAtOneVoltage_GetOneLabel()
    {
        var ds = new DataSet();
        ds.Add("V", new DataCube([new Axis("node", [0.0, 1], "V", ["a", "b"])], [10.0, 10.0]));
        NetExtractor.PinNet[] pins = [new("IP1", 0, 0, 0, "a"), new("IP1", 1, 100, 0, "b")];
        var labels = DcOperatingPoint.Build(pins, [new AnalysisResult("DC1", ds)])!;
        Assert.Single(labels, l => l.Text == "10 V");
    }

    [Fact]
    public void ARunWithNoSinglePointDc_GivesNoLabels()
    {
        var ds = new DataSet();
        ds.Add("V", new DataCube([new Axis("node", [0.0], "V", ["a"]), new Axis("harmonic", [0.0, 1], "", null)], [1.0, 0.5]));
        Assert.Null(DcOperatingPoint.Build([], [new AnalysisResult("HB1", ds)]));
    }

    [Fact]
    public void AnEditAfterTheRun_GreysTheLabels_AndTheNextRunFreshensThem()
    {
        var model = Divider();
        var vm = new SchematicViewModel(model);
        Assert.False(vm.ShowDcOp);                                // off until asked for

        vm.EditModel.NotifyChanged();
        Assert.False(vm.DcOpStale);                               // nothing to go stale yet

        vm.SetDcOperatingPoint([new DcOpLabel(0, 0, "4 V")]);
        Assert.False(vm.DcOpStale);

        vm.EditModel.NotifyChanged();
        Assert.True(vm.DcOpStale);
        Assert.NotNull(vm.DcOpLabels);                            // kept, greyed

        vm.SetDcOperatingPoint([new DcOpLabel(0, 0, "5 V")]);
        Assert.False(vm.DcOpStale);
    }
}

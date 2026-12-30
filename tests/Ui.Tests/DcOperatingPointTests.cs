using System.Collections.Generic;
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
    public void AValueOverANetName_IsWrittenClearOfIt_AndTheOthersStay()
    {
        var model = new SchematicModel { NetLabels = [new SchematicNetLabel { Id = "n", Name = "p2", X = 150, Y = -20 }] };
        DcOpLabel over = new(30, -30, "1.667 V"), clear = new(-900, -30, "5 V");

        var drawn = DcOpLabelPlacement.Clear([over, clear], model);

        using var font = new SkiaSharp.SKFont(SkiaFonts.PlexRegular, 70);
        using var nameFont = new SkiaSharp.SKFont(SkiaFonts.PlexItalic, DcOpLabelPlacement.NetNameWorldHeight);
        var name = DcOpLabelPlacement.TextBox(nameFont, "p2", 150, -20);
        Assert.True(name.IntersectsWith(DcOpLabelPlacement.TextBox(font, over.Text, over.X, over.Y)));
        Assert.False(name.IntersectsWith(DcOpLabelPlacement.TextBox(font, over.Text, drawn[0].X, drawn[0].Y)));
        Assert.Equal(clear, drawn[1]);
        // The name dragged away: the value is back at its pin.
        Assert.Equal(over, DcOpLabelPlacement.Clear([over, clear], model, new Dictionary<string, (double X, double Y)> { ["n"] = (150, -200) })[0]);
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
        var bench = Divider();
        var tab = new SchematicDocument("tb", new SchematicViewModel(bench));
        tab.SetDcOperatingPoint(Run(bench));
        Assert.Null(tab.DcOp);                                    // off until asked for

        tab.ShowDcOp = true;
        Assert.False(tab.DcOp!.Stale);

        bench.NotifyChanged();
        Assert.True(tab.DcOp!.Stale);                             // kept, greyed

        tab.SetDcOperatingPoint(null);                            // a run with no single-point DC
        Assert.True(tab.DcOp!.Stale);

        tab.SetDcOperatingPoint(Run(bench));
        Assert.False(tab.DcOp!.Stale);
    }

    // ── Cells placed in the bench ────────────────────────────────────────────

    /// <summary>The placed cells by CellRef, with no cell folder on disk.</summary>
    private sealed class Cells(Dictionary<string, SchematicEditModel> cells) : ICellResolver
    {
        public CellResolution? Resolve(EditableComponent c, SchematicEditModel containing)
            => cells.TryGetValue(c.CellRef!, out var m) ? new CellResolution(c.CellRef!, m, []) : null;
    }

    private static readonly Dictionary<string, SchematicEditModel> NoCells = [];

    private static DcOpRun Run(SchematicEditModel bench, Dictionary<string, SchematicEditModel>? cells = null)
    {
        var ext = NetExtractor.Extract(bench, "tb", new Cells(cells ?? NoCells));
        Assert.Null(ext.RunRefusal);
        var nl = new Elaborator(ext.Library).Elaborate(ext.TestBench);
        var ds = DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl);
        return DcOpRun.Of(ext, [new AnalysisResult("DC1", ds)], System.Diagnostics.Stopwatch.GetTimestamp())!;
    }

    private static EditableComponent Pin(string name, int num, double x, double y)      // connects at (x+100, y)
    {
        var p = Part("P" + num, SymbolKind.Pin, x, y, "Num", num.ToString());
        p.Parameters.Add(new EditableParameter { Name = "Name", Expression = name });
        return p;
    }

    /// <summary>in ─ R1 100 Ω ─ (an unnamed net) ─ R2 100 Ω ─ out.</summary>
    private static SchematicEditModel Halver()
    {
        var m = new SchematicEditModel();
        m.Components.Add(Pin("in", 1, -100, 0));
        m.Components.Add(Part("R1", SymbolKind.Resistor, 0, 200, "R", "100"));   // (0,0) .. (0,400)
        m.Components.Add(Part("R2", SymbolKind.Resistor, 0, 600, "R", "100"));   // (0,400) .. (0,800)
        m.Components.Add(Pin("out", 2, -100, 800));
        return m;
    }

    private static EditableComponent Placed(string name, string cell, double x, double y)   // pins (x, y-200), (x, y+200)
        => new() { InstanceName = name, Symbol = SymbolKind.Resistor, CellRef = cell, X = x, Y = y };

    /// <summary>12 V over X1 then X2, two of the one cell in series to ground: X1 from 12 V to 6 V, X2 from 6 V to 0 V.</summary>
    private static SchematicEditModel Bench(string cell)
    {
        var m = new SchematicEditModel();
        m.Components.Add(Part("V1", SymbolKind.Vdc,    -1000, 200, "Vdc", "12"));
        m.Components.Add(Part("G1", SymbolKind.Ground, -1000, 400));
        m.Components.Add(Placed("X1", cell, 0, 200));
        m.Components.Add(Placed("X2", cell, 0, 600));
        m.Components.Add(Part("G2", SymbolKind.Ground, 0, 800));
        m.Wires.Add(Wire((-1000, 0), (0, 0)));
        return m;
    }

    private static string[] Texts(SchematicDocument tab) => [.. tab.DcOp!.Labels.Select(l => l.Text)];

    [Fact]
    public void PushedIn_EachInstanceShowsItsOwnValues_WithThePortsAtTheParentsNets_AndTheSameCellOpenedShowsNone()
    {
        var cell = new SchematicViewModel(Halver());                 // one session, as the workspace shares it
        var bench = Bench("Halver");
        var tab    = new SchematicDocument("tb", new SchematicViewModel(bench)) { ShowDcOp = true };
        var opened = new SchematicDocument("Halver", cell) { ShowDcOp = true };
        tab.SetDcOperatingPoint(Run(bench, new() { ["Halver"] = cell.EditModel }));

        tab.PushIn(cell, "X1");
        Assert.Equal(["12 V", "9 V", "6 V"], Texts(tab).OrderByDescending(t => t.Length).ThenByDescending(t => t));
        Assert.Contains(new DcOpLabel(30, 370, "9 V"), tab.DcOp!.Labels);   // the unnamed net, at R1's lower pin
        Assert.Null(opened.DcOp);

        tab.PopOut();
        Assert.Equal(["12 V", "6 V"], Texts(tab).Order());
        tab.PushIn(cell, "X2");
        Assert.Equal(["0 V", "3 V", "6 V"], Texts(tab).Order());            // the port the parent grounds says so
        Assert.Null(opened.DcOp);

        cell.EditModel.NotifyChanged();
        Assert.True(tab.DcOp!.Stale);
    }

    [Fact]
    public void TwoLevelsDown_ReadsTheNestedInstance_ItsPortsThroughBothParents_AndItsProbesCurrent()
    {
        var inner = Halver();
        inner.Components.RemoveAll(c => c.InstanceName == "R2");
        inner.Components.Add(Part("IP1", SymbolKind.IProbe, 0, 300));       // (0,400) .. (100,400)
        inner.Components.Add(Part("R2", SymbolKind.Resistor, 100, 600, "R", "100"));
        inner.Wires.Add(Wire((0, 800), (100, 800)));
        var middle = new SchematicEditModel();
        middle.Components.Add(Pin("a", 1, -100, 0));
        middle.Components.Add(Placed("X3", "Inner", 0, 200));
        middle.Components.Add(Pin("b", 2, -100, 400));

        var bench = Bench("Middle");
        var tab = new SchematicDocument("tb", new SchematicViewModel(bench)) { ShowDcOp = true };
        tab.PushIn(new SchematicViewModel(middle), "X2");
        tab.PushIn(new SchematicViewModel(inner), "X3");
        tab.SetDcOperatingPoint(Run(bench, new() { ["Middle"] = middle, ["Inner"] = inner }));   // run while pushed in

        Assert.Equal(["0 V", "3 V", "30 mA", "6 V"], Texts(tab).Order());
        tab.PopOut();
        Assert.Equal(["0 V", "6 V"], Texts(tab).Order());
    }

    [Fact]
    public void AnInstanceTheRunLeftOut_ShowsNothing()
    {
        var bench = Bench("Halver");
        bench.Components.First(c => c.InstanceName == "X2").Disable = DisableState.Short;
        var tab = new SchematicDocument("tb", new SchematicViewModel(bench)) { ShowDcOp = true };
        tab.SetDcOperatingPoint(Run(bench, new() { ["Halver"] = Halver() }));
        tab.PushIn(new SchematicViewModel(Halver()), "X2");
        Assert.Null(tab.DcOp);
    }

    /// <summary>Popped out of, a cell's session is retired; pushed into again it is a new one, with the edit still in it.</summary>
    [Fact]
    public void ACellEditedAfterTheRun_IsStillGreyed_WhenItsSessionIsMadeAgain()
    {
        var registry = new SchematicSessionRegistry();
        var first = new SchematicViewModel(Halver());
        registry.Register("/ws/c.csch", first, _ => { });
        first.EditModel.NotifyChanged();
        registry.RetireIfUnreferenced("/ws/c.csch", _ => false);

        var second = new SchematicViewModel(Halver());
        Assert.Equal(0, second.LastEdited);
        registry.Register("/ws/c.csch", second, _ => { });
        Assert.Equal(first.LastEdited, second.LastEdited);
    }
}

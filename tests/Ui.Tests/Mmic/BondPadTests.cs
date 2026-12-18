// BONDPAD: the part is registered under its name and code, its one pin is the pad's centre, and its layout cell draws
// the opening on the layer the technology opens each cover with, Inset inside the pad's edge — or says which cover it
// cannot open.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.ThreeD;
using CircuitRF.WBond;

namespace CircuitRF.Ui.Tests.Mmic;

public sealed class BondPadTests
{
    private static readonly LayerKey PadOpen = new(60, 0);

    /// <summary>The shipped GaAs process with a nitride passivation over the top metal, opened by PAD_OPEN.</summary>
    private static Technology Passivated(bool opened)
    {
        var tech = ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        tech.Layers.Add(new LayerDef { Key = PadOpen, Name = "PAD_OPEN" });
        tech.Stackup.Layers.Insert(0, new StackupLayer
        {
            Kind = StackupKind.Dielectric, Name = "Passivation", Epsr = 7.0, ThicknessDbu = 1000,
            OpenWithLayer = opened ? "PAD_OPEN" : null,
        });
        return tech;
    }

    private static PCellResult Draw(Technology tech, string opening = BondPadPCell.OpeningYes) =>
        BondPadPCell.Generate(new Dictionary<string, PCellValue>
        {
            ["W"] = 100e-6, ["L"] = 80e-6, ["Inset"] = 5e-6, ["Opening"] = PCellValue.Text(opening),
        }, tech, PCellLayerSelection.Default);

    [Fact]
    public void TheBondPad_IsRegistered_WithOnePinAtItsCentre()
    {
        Assert.True(ComponentTypeRegistry.TryParseCode("BP", out var kind, out _));
        Assert.Equal(SymbolKind.BondPad, kind);
        Assert.True(PCellRegistry.TryGet("BONDPAD", out _));

        var cell = Draw(Passivated(opened: true));
        Assert.Equal((0L, 0L), (cell.Pins.Single().X, cell.Pins.Single().Y));
    }

    [Fact]
    public void TheOpening_IsDrawnOnTheCoversOpeningLayer_InsetInsideThePad()
    {
        var cell = Draw(Passivated(opened: true));
        Assert.Null(cell.Diagnostics);
        var open = cell.Shapes.OfType<RectShape>().Single(r => r.Layer == PadOpen);
        Assert.Equal((-35_000L, -45_000L, 35_000L, 45_000L), (open.X1, open.Y1, open.X2, open.Y2));

        Assert.DoesNotContain(Draw(Passivated(opened: true), BondPadPCell.OpeningNo).Shapes, s => s.Layer == PadOpen);
    }

    [Fact]
    public void TheLayoutEditor_CarriesAFootWithThePadItIsOn()
    {
        string root = Path.Combine(Path.GetTempPath(), "crf-bondpad-" + Guid.NewGuid().ToString("N"));
        string layoutDir = Path.Combine(root, "Die", "layout");
        Directory.CreateDirectory(layoutDir);
        try
        {
            var tech = Passivated(opened: true);
            var p = new Dictionary<string, PCellValue> { ["W"] = 100e-6, ["L"] = 100e-6 };
            string cell = GeneratedCellStore.GetOrCreate(root, "BONDPAD", p, tech, null, PCellLayerSelection.Default, out _);
            var view = new LayoutView();
            view.Instances.Add(new LayoutInstance { CellRef = Path.GetRelativePath(layoutDir, cell), RefDes = "BP1" });
            var vm = new CircuitRF.Ui.Layout.LayoutEditorViewModel(view, Path.Combine(layoutDir, "Die.clay")) { Technology = tech };

            var wire = LoopShape.CreateSeedWire(new Point3(10_000, 0, 0), new Point3(300_000, 0, 0), 25_400, "Gold", loopHeightNm: 150_000);
            var design = new WBondDesign();
            design.Arrays.Add(new WireArray { Name = "A", Wires = [wire] });
            vm.AttachWireDesign(design, Path.Combine(layoutDir, "Die.wBond"));
            Assert.Equal("BP1", wire.StartPad?.Pad);

            // Live: the drag re-shapes the wire and publishes it (the Wire Profile repaints on ReadoutChanged); a cancel
            // leaves it, and the layout, as they were.
            int published = 0;
            vm.WireEditor!.ReadoutChanged += () => published++;
            bool dirty = vm.IsDirty;
            vm.SelectInstance(0);
            vm.BeginCompanionMove();
            published = 0;
            vm.CompanionMoveTo(0, 40_000);
            Assert.Equal(new Point3(10_000, 40_000, 0), wire.Points[0]);
            Assert.True(published > 0);
            vm.CancelCompanionMove();
            Assert.Equal(new Point3(10_000, 0, 0), wire.Points[0]);
            Assert.Equal(dirty, vm.IsDirty);

            vm.BeginCompanionMove();
            vm.CompanionMoveTo(0, 40_000);
            vm.CommitCompanionMove();
            Assert.Equal(new Point3(10_000, 40_000, 0), wire.Points[0]);
            Assert.Equal(150_000, wire.LoopHeightNm);
            Assert.Equal(new Point3(300_000, 0, 0), wire.Points[^1]);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ACoverNoLayerOpens_IsNamed()
    {
        var cell = Draw(Passivated(opened: false));
        Assert.Contains(cell.Diagnostics!, d => d.StartsWith("Passivation covers the pad", StringComparison.Ordinal));
    }
}

// A wire stuck to a bond pad: the die moves and turns, the foot goes with the pad; an end drawn onto a pad is bonded to it.
public sealed class BondPadWireTests
{
    // A 100 µm pad (1 nm per DBU) at (1000, 0) µm in the die; the die placed at the origin of a 3D view, or turned 90°.
    private static PlacedBondPad Pad() => new("BP1", new LayoutInstance { X = 1_000_000, Y = 0 }, new Bbox(-50_000, -50_000, 50_000, 50_000), 0);

    private static C3dBondPad In3D(double turnDeg) => new("U1/BP1", Pad(), 1000,
        new C3dPlacement { Rotate = [new C3dRotation { Axis = C3dAxis.Z, Deg = turnDeg }] }.ToTransform(), 1000);

    [Fact]
    public void InALayout_AFootOnAPadIsBound_AndFollowsItWhenItMoves()
    {
        var wire = new Wire { Points = [new(1_010_000, 0, 0), new(1_210_000, 0, 0)] };
        var design = new WBondDesign();
        design.Arrays.Add(new WireArray { Name = "A", Wires = [wire] });
        BondPads.Bind(design, [Pad()], 1000);
        Assert.Equal(new PadBond("BP1", 10_000, 0), wire.StartPad);
        Assert.Null(wire.EndPad);

        var moved = Pad() with { Placement = new LayoutInstance { X = 1_000_000, Y = 30_000 } };
        Assert.Single(BondPads.Follow(design, [moved], 1000));
        Assert.Equal(new Point3(1_010_000, 30_000, 0), wire.Points[0]);
        Assert.Equal(new Point3(1_210_000, 0, 0), wire.Points[^1]);
    }

    [Fact]
    public void InA3DView_TheFootTurnsWithTheDie()
    {
        var wire = new C3dWire { Name = "w1", Points = [new(1_010_000, 0, 5_000), new(1_210_000, 0, 0)] };
        C3dBondPads.Bind([wire], [In3D(0)]);
        Assert.Equal("U1/BP1", wire.Start.Pad);
        Assert.Equal(new C3dPoint3(10_000, 0, 5_000), wire.Start.PadAt);

        Assert.Single(C3dBondPads.Follow([wire], [In3D(90)], LayoutUnit.Um, 1000));
        Assert.Equal(new C3dPoint3(0, 1_010_000, 5_000), wire.Points[0]);
    }
}

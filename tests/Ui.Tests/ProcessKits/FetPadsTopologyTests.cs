// The FET generator's Pads topology (ProcessDeviceArtwork.Topology): the outer sources are the pads, each finger has its own
// tab under the base metal and an anchor past the island, a cover layer lies over every gate, and the sources are grounded by a
// substrate via each (Via) or joined by bridge-metal air bridges over the drains (Airbridge). An invented process whose rules
// say all of that; one test per claim.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class FetPadsTopologyTests
{
    private static readonly LayerKey Mesa = new(1, 0), Ohmic = new(2, 0), M1 = new(3, 0), Post = new(4, 0), M2 = new(5, 0),
                                     Via = new(6, 0), Lift = new(7, 0), Gate = new(8, 0), Tab = new(9, 0);
    private const string TabRegion = "sized(sized(9/0, -1000), 1000)";            // a tab: the gate-tab layer wider than 2 µm
    private static long Um(double v) => (long)Math.Round(v * LayoutUnits.DefaultDbuPerMicron);

    private static Technology Process()
    {
        var tech = new Technology
        {
            Name = "Pads process",
            Layers =
            [
                new LayerDef { Key = Mesa, Name = "Mesa" }, new LayerDef { Key = Ohmic, Name = "Ohmic" },
                new LayerDef { Key = M1, Name = "Metal1" }, new LayerDef { Key = Post, Name = "Post" },
                new LayerDef { Key = M2, Name = "Metal2" }, new LayerDef { Key = Via, Name = "Via" },
                new LayerDef { Key = Lift, Name = "Lift" }, new LayerDef { Key = Gate, Name = "Gate" },
                new LayerDef { Key = Tab, Name = "Tab" },
            ],
            Devices =
            [
                new ProcessDevice
                {
                    Name = "Q", Kind = "Fet", Layout = "FET",
                    Artwork = new ProcessDeviceArtwork
                    {
                        Gate = "Gate", Ohmic = "Ohmic", Active = "Mesa", GateLength = 0.2, ContactGap = 3,
                        Topology = "Pads", GateTab = "Tab", GateCover = "Lift",
                    },
                },
            ],
        };
        tech.Stackup.Layers =
        [
            new() { Kind = StackupKind.Conductor, Name = "Metal2", ThicknessDbu = Um(2), SigmaSm = 4e7, DrawingLayers = [M2],
                    BridgeWithLayer = "Lift", BridgeHeightDbu = Um(2) },
            new() { Kind = StackupKind.Dielectric, Name = "Nitride", ThicknessDbu = Um(0.2), Epsr = 7, PresentWithLayer = "Metal2" },
            new() { Kind = StackupKind.Conductor, Name = "Metal1", ThicknessDbu = Um(1), SigmaSm = 4e7, DrawingLayers = [M1, Ohmic, Gate, Tab] },
            new() { Kind = StackupKind.Dielectric, Name = "GaAs", ThicknessDbu = Um(75), Epsr = 12.9 },
            new() { Kind = StackupKind.Conductor, Name = "Ground", ThicknessDbu = Um(4), SigmaSm = 4e7, IsGroundReference = true },
            new() { Kind = StackupKind.Via, Name = "Via", DrawingLayers = [Via], SpanFromLayer = "Metal1", SpanToLayer = "Ground" },
            new() { Kind = StackupKind.Via, Name = "Post", DrawingLayers = [Post], SpanFromLayer = "Metal1", SpanToLayer = "Metal2" },
        ];
        DrcRule R(string name, DrcRuleKind kind, LayerKey layer, double um, string? a = null, string? b = null)
            => new() { Name = name, Kind = kind, Layer = layer, RegionA = a, RegionB = b, ValueDbu = Um(um) };
        tech.DrcRules.AddRange([
            R("O.W",  DrcRuleKind.MinWidth,      Ohmic, 4),
            R("O.S",  DrcRuleKind.MinSpacing,    Ohmic, 2.5),
            R("A.E",  DrcRuleKind.MinEnclosure,  Mesa,  1,   "1/0", "2/0"),
            R("M1.W", DrcRuleKind.MinWidth,      M1,    4),
            R("M1.S", DrcRuleKind.MinSpacing,    M1,    2),
            R("M1.O", DrcRuleKind.MinSeparation, M1,    2,   "3/0", "2/0"),
            R("M1.A", DrcRuleKind.MustBeEmpty,   M1,    0,   "not(and(3/0, sized(1/0, -1000)), 2/0)"),
            R("M1.G", DrcRuleKind.MustBeEmpty,   M1,    0,   $"not(and(3/0, or(8/0, 9/0)), sized({TabRegion}, 400))"),
            R("M1.T", DrcRuleKind.MinEnclosure,  M1,    0.4, "3/0", TabRegion),
            R("P.W",  DrcRuleKind.MinWidth,      Post,  2.5),
            R("P.E1", DrcRuleKind.MinEnclosure,  M1,    1.2,   "3/0", "4/0"),
            R("P.E2", DrcRuleKind.MinEnclosure,  M2,    0.6, "5/0", "4/0"),
            R("M2.E", DrcRuleKind.MinEnclosure,  M1,    1.2,   "3/0", "not(5/0, 7/0)"),
            R("V.W",  DrcRuleKind.MinWidth,      Via,   10),
            R("V.Wx", DrcRuleKind.MaxWidth,      Via,   10),
            R("V.L",  DrcRuleKind.MinLength,     Via,   20),
            R("V.S",  DrcRuleKind.MinSpacing,    Via,   25),
            R("V.O",  DrcRuleKind.MinEnclosure,  Ohmic, 7.5,   "2/0", "6/0"),
            R("V.M1", DrcRuleKind.MinEnclosure,  M1,    6.5,   "3/0", "6/0"),
            R("V.P",  DrcRuleKind.MinEnclosure,  Post,  4.5,   "4/0", "6/0"),
            R("V.M2", DrcRuleKind.MinEnclosure,  M2,    5.5,   "5/0", "6/0"),
            R("L.W",  DrcRuleKind.MinWidth,      Lift,  4),
            R("L.S",  DrcRuleKind.MinSpacing,    Lift,  4),
            R("L.P",  DrcRuleKind.MinSeparation, Lift,  0.6, "7/0", "4/0"),
            R("L.P0", DrcRuleKind.MustBeEmpty,   Lift,  0,   "and(7/0, 4/0)"),
            R("L.G",  DrcRuleKind.MustBeEmpty,   Lift,  0,   "not(or(8/0, 9/0), 7/0)"),
            R("G.S",  DrcRuleKind.MinSpacing,    Gate,  6,   "or(8/0, 9/0)"),
            R("T.A",  DrcRuleKind.MinSeparation, Tab,   3,   TabRegion, "1/0"),
            R("B.Wn", DrcRuleKind.MinWidth,      M2,    8,   "and(5/0, 7/0)"),
            R("B.Wx", DrcRuleKind.MaxWidth,      M2,    16,  "and(5/0, 7/0)"),
            R("B.Ln", DrcRuleKind.MinLength,     M2,    8,   "and(5/0, 7/0)"),
            R("B.Lx", DrcRuleKind.MaxLength,     M2,    42,  "and(5/0, 7/0)"),
        ]);
        return tech;
    }

    private static PCellResult Draw(int n, double wUm, string source)
    {
        Assert.True(PCellRegistry.TryGet(FetPCell.GeneratorId, out var generate));
        return generate(new Dictionary<string, PCellValue>
        {
            ["N"] = PCellValue.Int(n), ["W"] = PCellValue.Real(wUm * 1e-6), ["Source"] = PCellValue.Text(source), ["Device"] = PCellValue.Text("Q"),
        }, Process(), PCellLayerSelection.Default);
    }

    /// <summary>Both variants at two sizes meet every rule of a process that asks for this layout.</summary>
    [Theory]
    [InlineData(2, 40, "Via")]
    [InlineData(6, 60, "Via")]
    [InlineData(2, 30, "Airbridge")]
    [InlineData(6, 60, "Airbridge")]
    public void ThePadsLayout_MeetsTheRules(int n, double w, string source)
    {
        var art = Draw(n, w, source);
        var found = DrcEngine.Run(art.Shapes, Process()).Violations;
        Assert.True(found.Count == 0, $"{n}x{w} {source}: " + string.Join("; ", found.Select(v => $"{v.RuleName} at {v.Marker}")));
    }

    /// <summary>Each finger has a tab and an anchor of its own; the Via variant grounds every source through its own via, and
    /// the Airbridge variant draws no via and crosses the drains on the lift.</summary>
    [Theory]
    [InlineData("Via", 4, 0)]
    [InlineData("Airbridge", 0, 1)]
    public void EachFingerHasItsOwnTab_AndTheSourcesAreGroundedAsAsked(string source, int vias, int bridgesOnLift)
    {
        var art = Draw(6, 60, source);
        Assert.Equal(12, art.Shapes.Count(s => s.Layer == Tab));
        Assert.Equal(6, art.Shapes.Count(s => s.Layer == Gate));
        Assert.Equal(vias, art.Shapes.Count(s => s.Layer == Via));
        Assert.Equal(bridgesOnLift > 0, art.Shapes.Any(s => s.Layer == M2 && LayoutGeometry.BboxOf(s) is var b && b.MaxY - b.MinY > Um(60)));
    }

    /// <summary>A source the part grounds through its own via needs no ground via from Update Layout beside it; one whose
    /// pads hold no via (the Airbridge variant) still takes one.</summary>
    [Theory]
    [InlineData("Via", true)]
    [InlineData("Airbridge", false)]
    public void TheSourcePin_IsGroundedInTheCell_OnlyWhenItsPadsHoldAVia(string source, bool grounded)
    {
        var art = Draw(2, 40, source);
        var cell = new LayoutView();
        cell.Shapes.AddRange(art.Shapes);
        var pin = art.Pins.Single(p => p.Name == "3");
        Assert.Equal(grounded, GroundArtwork.GroundedInCell(cell,
            new LayoutPin { Name = pin.Name, X = pin.X, Y = pin.Y, Layer = pin.Layer, WidthDbu = pin.WidthDbu }, Process()));
    }

    /// <summary>An unknown topology word and a tab layer the layer table lacks are errors on the device.</summary>
    [Fact]
    public void TheTopologyAndTabLayer_AreValidated()
    {
        var tech = Process();
        tech.Devices![0].Artwork!.Topology = "pads";
        tech.Devices[0].Artwork!.GateTab = "Nowhere";
        var errors = TechValidation.Analyze(tech).Where(p => p.Id == TechValidation.Ids.DeviceInvalid).Select(p => p.Message).ToList();
        Assert.Contains(errors, m => m.Contains("Topology \"pads\"", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("Nowhere", StringComparison.Ordinal));
    }

    /// <summary>An odd finger count cannot have a source on both sides; it is drawn one finger more, and said.</summary>
    [Fact]
    public void AnOddFingerCount_IsRoundedUp_AndSaid()
    {
        var art = Draw(3, 40, "Via");
        Assert.Equal(4, art.Shapes.Count(s => s.Layer == Gate));
        Assert.Contains(art.Diagnostics ?? [], d => d.Contains("drawn with 4", StringComparison.Ordinal));
    }
}

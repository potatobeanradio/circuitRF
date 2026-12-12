// A via drawn on a layer two via entries share lands on the first metal beneath it (ViaLanding): on a capacitor's top
// plate it joins the plate and nothing under it; off the plate it is the plain via and joins the metal below.

using System.Linq;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Theming;

namespace CircuitRF.Ui.Tests.Layout;

public sealed class ViaLandingTests
{
    private const int Dbu = LayoutUnits.DefaultDbuPerMicron;
    private static readonly LayerKey M2 = new(3, 0), Cap = new(2, 0), M1 = new(1, 0), Via = new(4, 0);
    private static long Um(double v) => (long)Math.Round(v * Dbu);

    /// <summary>M2 over a capacitor plate over M1, top first; one via layer drawn for two entries: M1–M2 (stated first,
    /// and passing the plate) and plate–M2.</summary>
    private static Technology Tech()
    {
        var tech = new Technology { Name = "Plates" };
        tech.Layers =
        [
            new LayerDef { Key = M2,  Name = "M2",  ZOrder = 0, Color = new Rgba(200, 80, 40, 255) },
            new LayerDef { Key = Cap, Name = "CAP", ZOrder = 1, Color = new Rgba(90, 160, 90, 255) },
            new LayerDef { Key = M1,  Name = "M1",  ZOrder = 2, Color = new Rgba(40, 90, 200, 255) },
            new LayerDef { Key = Via, Name = "V",   ZOrder = 3, Color = new Rgba(120, 120, 120, 255) },
        ];
        StackupLayer Metal(string name, LayerKey key) => new()
            { Kind = StackupKind.Conductor, Name = name, ThicknessDbu = Um(1), SigmaSm = 4e7, DrawingLayers = [key] };
        StackupLayer Oxide() => new() { Kind = StackupKind.Dielectric, Name = "OX", ThicknessDbu = Um(0.2), Epsr = 7 };
        tech.Stackup.Layers =
        [
            Metal("M2", M2),
            new StackupLayer { Kind = StackupKind.Via, Name = "V (M1-M2)",  DrawingLayers = [Via], SpanFromLayer = "M2", SpanToLayer = "M1" },
            new StackupLayer { Kind = StackupKind.Via, Name = "V (CAP-M2)", DrawingLayers = [Via], SpanFromLayer = "M2", SpanToLayer = "CAP" },
            Oxide(), Metal("CAP", Cap), Oxide(), Metal("M1", M1),
        ];
        return tech;
    }

    private static RectShape Box(LayerKey layer, double x1, double y1, double x2, double y2) =>
        new() { Layer = layer, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) };

    // The bottom plate (M1) runs out from under the top plate; one via sits on the top plate, one on M1 beside it. Each has
    // its own M2 pad, so which metal each via joins is visible in the nets.
    private static readonly RectShape BottomPlate = Box(M1, 0, 0, 60, 40), TopPlate = Box(Cap, 2, 2, 38, 38);
    private static readonly RectShape OnPlate = Box(Via, 10, 10, 30, 30), BesidePlate = Box(Via, 45, 15, 55, 25);
    private static readonly RectShape PadOnPlate = Box(M2, 5, 5, 35, 35), PadBeside = Box(M2, 42, 12, 58, 28);

    [Fact]
    public void AViaOnTheTopPlate_JoinsThePlateAndNotTheMetalUnderIt()
    {
        var tech = Tech();
        var regions = LayerRegions.Build([BottomPlate, TopPlate, OnPlate, BesidePlate, PadOnPlate, PadBeside], tech);
        var pieces = DrcConnectivity.Extract(regions, tech);

        int NetAt(LayerKey layer, double x, double y) =>
            pieces.Single(p => p.Layer == layer && p.Bounds.MinX <= Um(x) && Um(x) <= p.Bounds.MaxX
                                                && p.Bounds.MinY <= Um(y) && Um(y) <= p.Bounds.MaxY).Net;

        Assert.Equal(NetAt(Cap, 20, 20), NetAt(M2, 20, 20));        // the via on the plate lands on it
        Assert.NotEqual(NetAt(M1, 50, 20), NetAt(Cap, 20, 20));     // and the two plates stay two nets
        Assert.Equal(NetAt(M1, 50, 20), NetAt(M2, 50, 20));         // the via beside it is the plain via, down to M1
    }

    [Fact]
    public void Rebind_GivesEachViaTheEntryItLandsOn()
    {
        var tech = Tech();
        var conductors = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).ToDictionary(l => l.Name);
        var first = tech.Stackup.Layers.First(l => l.Kind == StackupKind.Via);
        var metal = new (LayoutShape, StackupLayer)[]
            { (BottomPlate, conductors["M1"]), (TopPlate, conductors["CAP"]), (PadOnPlate, conductors["M2"]), (PadBeside, conductors["M2"]) };

        var bound = ViaLanding.Rebind([(OnPlate, first), (BesidePlate, first)], metal, tech);

        Assert.Equal("V (CAP-M2)", bound[0].Entry.Name);
        Assert.Equal("V (M1-M2)", bound[1].Entry.Name);
    }
}

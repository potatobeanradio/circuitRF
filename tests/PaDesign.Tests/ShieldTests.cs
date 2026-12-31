using System.Text.Json.Nodes;
using CircuitRF.PaDesign;
using Xunit;

namespace CircuitRF.PaDesign.Tests;

/// <summary>The metal cover on a placed board: its ring, vias, openings and walls, and the lines run on through them.</summary>
public class ShieldTests
{
    private const string Cnl = """
        define DA_board (RF RFOUT VDDP VGM)
          parameters F=3500000000 Heat=1
          Prod:XP in_m out_p F=F Heat=Heat
          MLIN:TLI RF in_m W=1.12 mm L=4 mm
          MLIN:TLO out_p RFOUT W=1.12 mm L=4 mm
          SRLC:CBP out_p cbp R=0.01 L=1.17E-09 C=1E-05 Footprint=smt:1210@N
          VIAGND:VCBP cbp 0
          MLIN:TLSP3 out_p VDDP W=0.938 mm L=4 mm
          MLIN:TLVM3 in_m VGM W=1.6 mm L=2 mm
        end DA_board

        """;

    private static readonly ShieldSpec Spec = new(3e-3, 3e-3, 1e-3, 0.7e-3) { Top = 0.578e-3, BoardHeight = 0.508e-3 };

    private static PlacedCell Board() => new("DA_board", "board", Cnl, new Dictionary<string, string>())
    {
        Derive = new JsonObject
        {
            ["frame"] = "layout", ["view3d"] = true, ["em"] = new JsonObject { ["AirBox"] = new JsonObject(), ["Frequency"] = new JsonObject { ["StepExpr"] = "0.085" } },
            ["place"] = new JsonArray("XP=0mm,0mm,0", "TLI=-10mm,0mm,0", "TLO=6mm,0mm,0", "CBP=6mm,-6mm,270", "VCBP=6mm,-9mm,0", "TLSP3=6mm,-3mm,0", "TLVM3=-6mm,3mm,180"),
        }.ToJsonString(),
        Files = new Dictionary<string, string> { ["DA_board.clay"] = """{"Shapes":[{"$type":"Rect","X1":-10000000,"Y1":-16000000,"X2":10000000,"Y2":10000000,"Layer":{"Layer":8,"Datatype":0}}],"Instances":[]}""" },
        Size = new BoardSize(10e-3, 10e-3, 26e-3),
    };

    private static readonly Area Package = new(-3.5e-3, -5e-3, 3.5e-3, 5e-3);

    private static (PlacedCell Cell, List<JsonObject> Shapes, JsonObject Derive) Made(ShieldSpec? spec = null)
    {
        var cell = Shield.On(Board(), spec ?? Spec, Package, 0.85e-3);
        return (cell, [.. JsonNode.Parse(cell.Files["DA_board.clay"])!["Shapes"]!.AsArray().OfType<JsonObject>()], JsonNode.Parse(cell.Derive!)!.AsObject());
    }

    private static double[] Box(JsonObject o) => [.. new[] { "X1", "Y1", "X2", "Y2" }.Select(k => (double)o[k]! * 1e-6)];

    [Fact]
    public void EveryLineThatLeavesTheBoard_RunsToItsEdge_ThroughAnOpeningOfTheRing()
    {
        var (cell, shapes, derive) = Made();
        double[] edge = Box(shapes[0]);
        var ring = shapes.Where(s => (string)s["$type"]! == "Rect").Skip(1).Select(Box).ToList();
        var vias = shapes.Where(s => (string)s["$type"]! == "Via").Select(s => ((double)s["X"]! * 1e-6, (double)s["Y"]! * 1e-6)).ToList();
        // a pin is on the line that ends at the edge, and what it was on inside goes by another name
        Assert.Contains("define DA_board (RF RFOUT VDDP VGM)", cell.Cnl);
        Assert.Matches(@"MLIN:TLI rfe in_m ", cell.Cnl);
        Assert.Matches(@"MLIN:TXRF RF rfe W=1\.12 mm", cell.Cnl);
        Assert.Matches(@"MMITER:TXVDDPB vddpe vddpf W=0\.938 mm Angle=-90 deg", cell.Cnl);
        Assert.Matches(@"MMITER:TXVGMB vgme vgmf W=1\.6 mm Angle=-90 deg", cell.Cnl);      // it heads left and turns up: clockwise
        var place = derive["place"]!.AsArray().Select(p => (string)p!).ToList();
        Assert.Contains(place, p => p.StartsWith($"TXRF={edge[0]:0.####}mm,0mm,0"));
        // no copper of the ring, and no via, within three board heights of a line that crosses it
        double by = 1.12 / 2 + 3 * 0.508 - 1e-6;
        Assert.DoesNotContain(ring, r => (r[0] < edge[0] + 1 || r[2] > edge[2] - 1) && r[1] < by && r[3] > -by && r[2] - r[0] < 2);
        Assert.NotEmpty(vias);
        Assert.All(vias, v => Assert.Contains(ring, r => v.Item1 >= r[0] + 0.299 && v.Item1 <= r[2] - 0.299 && v.Item2 >= r[1] + 0.299 && v.Item2 <= r[3] - 0.299));
        Assert.All(ring, r => Assert.True(r[0] >= edge[0] - 1e-9 && r[2] <= edge[2] + 1e-9 && r[1] >= edge[1] - 1e-9 && r[3] <= edge[3] + 1e-9));
    }

    [Fact]
    public void LidAndWalls_FollowTheViewsHeight_AndTheSolveEndsAtThem()
    {
        var (_, shapes, derive) = Made();
        double[] edge = Box(shapes[0]);
        var bodies = derive["objects3d"]!.AsArray().OfType<JsonObject>().ToDictionary(o => (string)o["Name"]!);
        Assert.Equal("0.578 + ShieldHeight", (string?)bodies["ShieldLid"]["Min"]![2]!["Expr"]);
        foreach (string wall in new[] { "ShieldLeft", "ShieldRight", "ShieldBottom", "ShieldTop" }) Assert.Equal("ShieldHeight - ShieldOpening", (string?)bodies[wall]["Size"]![2]!["Expr"]);
        Assert.Equal(edge[0], double.Parse((string)bodies["ShieldLeft"]["Min"]![0]!["Expr"]!, System.Globalization.CultureInfo.InvariantCulture), 6);
        Assert.Contains(derive["variables3d"]!.AsArray(), v => (string?)v!["Name"] == "ShieldHeight" && (string?)v["Expression"] == "3" && (string?)v["Unit"] == "Mm");
        foreach (string side in new[] { "XMin", "XMax", "YMin", "YMax" }) Assert.Equal(4000, (double)derive["em"]!["AirBox"]![side]!["PaddingUm"]!, 6);
        foreach (string side in new[] { "ZMin", "ZMax" }) Assert.Equal("Pec", (string?)derive["em"]!["AirBox"]![side]!["Boundary"]);
        Assert.Equal("0.010625", (string?)derive["em"]!["Frequency"]!["StepExpr"]);      // a resonance under the cover is a few of these wide
    }

    [Fact]
    public void ACoverLowerThanTheTallestPart_IsRefused()
    {
        Assert.DoesNotContain(Made().Cell.Notes, n => n.StartsWith(Shield.TooLow));
        Assert.Contains(Made(Spec with { Height = 2.5e-3 }).Cell.Notes, n => n.StartsWith(Shield.TooLow));      // a 1210 capacitor
    }

    [Fact]
    public void WhatIsSaidOfItsStability_NamesTheClassAndWhere()
    {
        double[] f = [5.6e9, 5.7e9, 5.8e9, 5.9e9];
        (double, double)[] steady = [(1.2, 1.1), (1.1, 1.3), (1.05, 1.1), (1.2, 1.2)], weak = [(1.2, 1.1), (0.71, 0.9), (0.95, 1.1), (1.2, 1.2)];
        Assert.Equal("Stable under the shield.", Plugin.ShieldStep.Steady([("peaking class AB", f, steady), ("peaking class C", f, steady)]));
        Assert.Equal("Not stable under the shield (peaking class C: μ 0.71, below 1 over 5.70–5.80 GHz). Try a higher one.", Plugin.ShieldStep.Steady([("peaking class AB", f, steady), ("peaking class C", f, weak)]));
    }

    [Fact]
    public void AModulesCover_IsClosedWallsOnItsGround()
    {
        var o = JsonNode.Parse(Shield.OverModule("""{"Objects":[],"Setups":[{"AirBox":{"ZMin":{"PaddingUm":0,"Boundary":"Pec"}}}]}""", Spec, 10e-3, 6e-3))!;
        var bodies = o["Objects"]!.AsArray().OfType<JsonObject>().ToDictionary(b => (string)b["Name"]!);
        Assert.Equal(["ShieldBottom", "ShieldLeft", "ShieldLid", "ShieldRight", "ShieldTop"], bodies.Keys.Order());
        Assert.Equal("0", (string?)bodies["ShieldLeft"]["Min"]![2]!["Expr"]);
        Assert.Equal("ShieldHeight", (string?)bodies["ShieldLeft"]["Size"]![2]!["Expr"]);
        Assert.Equal("-9", (string?)bodies["ShieldLid"]["Min"]![0]!["Expr"]);        // half of 10, a margin of 3 and a wall of 1
        foreach (string side in new[] { "XMin", "XMax", "YMin", "YMax", "ZMax" }) Assert.Equal("Pec", (string?)o["Setups"]![0]!["AirBox"]![side]!["Boundary"]);
    }
}

using CircuitRF.Core.Packages;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Ui.Tests.Footprints;

/// <summary>The land patterns of the multi-pin packages (<see cref="SmtPackageTable"/>), reached as <c>smt:&lt;package&gt;</c>.</summary>
public sealed class PackageLandPatternTests
{
    private static Technology Board() =>
        TechnologyCatalog.Load(TechnologyCatalog.All.First(e => e.Id.StartsWith("pcb-4layer", StringComparison.Ordinal)));

    [Fact]
    public void EveryPackageDrawsItsPinsInOrderOnLandsThatStayApart_AtEveryDensity()
    {
        var tech = Board();
        foreach (var r in FootprintRef.All.Where(r => r.Package is not null))
        foreach (var density in Enum.GetValues<DensityLevel>())
        {
            string id = (r with { Density = density }).ToString();
            Assert.True(FootprintRef.TryParse(id, out var parsed, out _) && parsed!.ToString() == id, id);

            var result = ChipLandPatternGenerator.Generate(parsed!, tech, PCellLayerSelection.Default);
            Assert.Null(result.Diagnostics);
            Assert.Equal(Enumerable.Range(1, r.PadCount).Select(i => i.ToString()), result.Pins.Select(p => p.Name));

            // Each pin stands on a land of its own copper, and no two lands come within 0.15 mm.
            var copper = result.Shapes.Where(s => s.Pin is not null && s.Layer == result.Pins[0].Layer)
                               .Select(s => (s.Pin, Parts: Parts(s))).ToList();
            Assert.Equal(r.PadCount, copper.Count);
            foreach (var pin in result.Pins)
                Assert.Contains(copper.Single(c => c.Pin == pin.Name).Parts,
                                b => pin.X >= b.MinX && pin.X <= b.MaxX && pin.Y >= b.MinY && pin.Y <= b.MaxY);
            for (int i = 0; i < copper.Count; i++)
                for (int j = i + 1; j < copper.Count; j++)
                    Assert.True(copper[i].Parts.Min(a => copper[j].Parts.Min(b => Gap(a, b))) >= 150_000,
                                $"{id}: pads {copper[i].Pin} and {copper[j].Pin}");
        }
    }

    /// <summary>Against a published mounting footprint of the same body: pads 1.40 mm long, the rows 3.81 mm apart inside and
    /// 6.60 mm outside. The generated land is as long and lies up to 0.25 mm further out on each side, because its toe is measured
    /// from the largest span the outline allows.</summary>
    [Fact]
    public void TheSoicLandAgreesWithAPublishedFootprint()
    {
        var lands = PackageLandPattern.For(SmtPackageTable.Find("SOIC-8-EP")!, DensityLevel.Nominal, 1000).Lands;
        Assert.InRange((lands[0].Y2 - lands[0].Y1) / 1e6, 1.30, 1.50);
        Assert.InRange((lands[7].Y1 - lands[0].Y2) / 1e6, 3.81, 3.81 + 0.5);
        Assert.InRange((lands[7].Y2 - lands[0].Y1) / 1e6, 6.60, 6.60 + 0.5);
        // Pin 1 bottom left, pin 8 above it.
        Assert.True(lands[0].X1 < lands[3].X1 && lands[0].X1 == lands[7].X1 && lands[7].Y1 > 0);
    }

    [Fact]
    public void ThePickerOffersAPackageToAPartWithAsManyPorts()
    {
        string[] Offered(int ports) => [.. FootprintCatalog.Build(null, null, ports).Choices
            .Where(c => c.Section == FootprintSection.BuiltIn).Select(c => c.BuiltIn!.Code)];
        Assert.Equal(["QFN-4x4-20", "QFN-5x5-20", "QFN-6x6-20", "QFN-8x8-20"], Offered(21));
        Assert.Equal(SmtCaseTable.Codes, Offered(2));

        Assert.Contains(FootprintCatalog.Build(null, null, 2, sharedPads: true).Choices, c => c.BuiltIn?.Code == "CER-360S-2");
        var shared = FootprintCatalog.Build(null, null, 3, sharedPads: true).Choices;
        Assert.Contains(shared, c => c.BuiltIn?.Code == "DFN-6x5-8");
    }

    [Theory]
    [InlineData("smt:DFN-6x5-8@N:4/5-9/1-3", "smt:DFN-6x5-8@N:4/5-9/1-3")]
    [InlineData("smt:dfn-6x5-8:4 / 9,8-5 / 3,1,2", "smt:DFN-6x5-8@N:4/5-9/1-3")]
    [InlineData("smt:SOIC-8@L:1/2/3/4/5/6/7/8", "smt:SOIC-8@L")]
    [InlineData("smt:SOIC-8@N:1/2/2-8", null)]      // one pad in two ports
    [InlineData("smt:SOIC-8@N:1//3", null)]         // a port with none
    [InlineData("smt:SOIC-8@N:1/9", null)]          // no such pad
    [InlineData("smt:0402@N:1/2", null)]            // a two-pad chip has nothing to assign
    [InlineData("smt:dfn-6x5-8+20MIL@L:4/5-9/1-3", "smt:DFN-6x5-8+20mil@L:4/5-9/1-3")]
    [InlineData("smt:DFN-7x10-10+20mil", "smt:DFN-7x10-10@N")]   // the type's own flange is not stated
    [InlineData("smt:DFN-6x5-8+15mil@N", null)]     // not one of the choices
    [InlineData("smt:SOIC-8-EP+20mil@N", null)]     // no choice of flange
    public void AReferenceSaysWhichPadsAreWhichPort(string text, string? canonical)
    {
        Assert.Equal(canonical is not null, FootprintRef.TryParse(text, out var r, out string? refusal));
        Assert.Equal(canonical, r?.ToString());
        Assert.Equal(canonical is null, refusal is not null);
    }

    /// <summary>Pads of one port carry its number, in port order; a pad no port names keeps its copper and states no pin.</summary>
    [Fact]
    public void PadsThatShareAPortAreOneTerminal()
    {
        Assert.True(FootprintRef.TryParse("smt:DFN-6x5-8@N:4/5,6,9/1-3", out var r, out _));
        var result = ChipLandPatternGenerator.Generate(r!, Board(), PCellLayerSelection.Default);
        Assert.Equal(["1", "2", "2", "2", "3", "3", "3"], result.Pins.Select(p => p.Name));
        Assert.Equal(9, result.Shapes.Count(s => s.Layer == result.Pins[0].Layer));

        var terminals = TerminalMap.FromGeneratorPins([.. result.Pins.Select(p => p.Name)], [], out _)!;
        Assert.Equal([(1, "1"), (2, "2"), (3, "3")], terminals.Select(t => (t.Port, Assert.Single(t.LayoutPins))));
    }

    /// <summary>A shape as boxes that cover exactly it: the one polygon here is three nested crosses.</summary>
    private static List<Bbox> Parts(LayoutShape s)
    {
        if (s is not PolygonShape { Xy.Length: > 8 } p) return [LayoutGeometry.BboxOf(s)];
        var boxes = new List<Bbox>();
        for (int i = 0; i < p.Xy.Length; i += 2)
        {
            long x = Math.Abs(p.Xy[i]), y = Math.Abs(p.Xy[i + 1]);
            boxes.Add(new Bbox(-x, -y, x, y));
        }
        return boxes;
    }

    private static double Gap(Bbox a, Bbox b)
    {
        double dx = Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX)), dy = Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

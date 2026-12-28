using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.Doherty.Tests;

/// <summary>What stands where inside the package: each device beside a bias lead of its own, the baseband part's two bond pads, and the
/// input match between the gate lead and the die.</summary>
public sealed class PackagedPlacementTests
{
    private const double F0 = 2.14e9;

    /// <summary>Three gate leads, three drain leads and two bias leads, numbered from +x, as a two-device package with a spare pair has.</summary>
    internal static PackagedSpec Spec(PackageInput?[] input, Arrangement arrangement = Arrangement.ShuntWires)
    {
        var paths = new[] { 18.0, 32.0 }.Select((mm, k) =>
        {
            var p = new OutputPath { Name = k == 0 ? "main" : "peaking", Mm = mm, Arrangement = arrangement, SeriesL = 0.1e-9, Cshunt = 120e-12, Lines = [Element.Line(20, 90, F0)] };
            return p with { ShuntL = p.ResonantShuntL(F0) };
        }).ToArray();
        var d = new OutputDesign { Centre = F0, Main = paths[0], Peaking = paths[1], Termination = 20, Vdd = 48, MainPeakCurrent = 9, PeakingPeakCurrent = 16, SpecifiedPeak = 400, PeakingDrive = new DriveLaw { TurnOn = 0.4 } };
        var ends = new Dictionary<string, (double, double, double, double)>();
        for (int i = 0; i < 3; i++)
        {
            double x = (1 - i) * 5.85e-3;
            ends[$"G{i + 1}"] = (x, -4.5e-3, 4e-3, 0.6e-3);
            ends[$"D{i + 1}"] = (x, 4.5e-3, 4e-3, 0.6e-3);
        }
        ends["V1"] = (9.5e-3, 3e-3, 0.6e-3, 2e-3);
        ends["V2"] = (-9.5e-3, 3e-3, 0.6e-3, 2e-3);
        var frame = new PackageFrame("TEST", ["G1", "G2", "G3", "D1", "D2", "D3", "V1", "V2"], "S", ends, 0.5e-3, new Dictionary<string, double>());
        var (main, peaking) = PackagedPlacement.DrainLeads(ends.Select(e => (e.Key, e.Value.Item1)))!.Value;
        PartRect[] Bars(string path, string lead, double w) =>
            [new($"{path} Cshunt", ends[lead].Item1, 3.7e-3, w, 0.5e-3), new($"{path} die", ends[lead].Item1, 2.8e-3, w, 0.9e-3), new($"{path} Cin", ends[lead].Item1, 1.6e-3, w, 1e-3)];
        return new PackagedSpec
        {
            Place = new PlaceSpec { Name = "DA", Problem = InputDesign.FromOutput(d, new PerMm(), InputMatch.CgsOnly, 1), Output = d, Frequencies = [F0], Drives = [1] },
            Package = frame, Parts = [.. Bars("main", main, 1.8e-3), .. Bars("peaking", peaking!, 3.2e-3)],
            Wires = new Dictionary<string, (int, double)>(), Layers = new DieLayers([1, 0], null, null, null), InputMatch = input,
        };
    }

    private static Dictionary<string, JsonArray> Arrays(PlacedCell product)
    {
        string design = Regex.Match(product.Cnl, @"Design=(\S+)").Groups[1].Value;
        var json = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(design.PadRight((design.Length + 3) / 4 * 4, '='))))!;
        return json["Arrays"]!.AsArray().ToDictionary(a => (string)a!["Name"]!, a => a!["Wires"]!.AsArray());
    }

    private static (double X, double Y) End(JsonNode wire, int at) =>
        ((double)wire["Points"]!.AsArray()[at < 0 ? ^1 : 0]![0]! * 1e-9, (double)wire["Points"]!.AsArray()[at < 0 ? ^1 : 0]![1]! * 1e-9);

    [Fact]
    public void EachDevicesBiasWires_RunFromAPadOfTheirOwn_ToTheLeadBesideIt()
    {
        var s = Spec([null, null]);
        var cells = PackagedPlacement.Cells(s);
        var arrays = Arrays(cells.Single(c => c.Role == "product"));
        foreach (var (array, path, lead) in new[] { ("MB2", "main", 9.5e-3), ("PB2", "peaking", -9.5e-3) })
        {
            var die = s.Parts.Single(p => p.Name == $"{path} die");
            foreach (var w in arrays[array])
            {
                var (from, to) = (End(w!, 0), End(w!, -1));
                Assert.Equal(lead, to.X, 6);
                Assert.True(Math.Abs(to.X - from.X) < 3e-3, $"{array} is {1e3 * Math.Abs(to.X - from.X):0.0} mm long");
                Assert.True(Math.Abs(from.X - die.X) > die.W / 2, $"{array} starts over the die");
            }
            // the capacitor's wires land on the other pad, across the gap
            double pad = End(arrays[array[..1] + "B1"][0]!, -1).X;
            Assert.True(Math.Abs(lead - pad) - Math.Abs(lead - End(arrays[array][0]!, 0).X) > 0.3e-3);
            var clay = JsonNode.Parse(cells.Single(c => c.Name == $"DA_dec_{(path == "main" ? "main" : "peak")}").Files.Values.Single())!;
            Assert.Equal(["C", "V"], clay["Pins"]!.AsArray().Select(p => (string)p!["Name"]!));
        }
    }

    /// <summary>A T match and an IPD each bring an 18 mm gate (0.69 Ω) to the resistance asked for, and stand between the gate lead and the die.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void TheInputMatchInThePackage_RaisesTheGate_AndIsWiredBetweenLeadAndDie(bool ipd, int pads)
    {
        var m = PackageInput.Size(12.5 / 18, 21.6e-12, 5, ipd, pads, F0);
        Assert.InRange(m.At.Real, 4.7, 5.3);
        Assert.InRange(m.At.Imaginary, -0.3, 0.3);
        // an inductance typed for a match with no series L of its own is the gate wires'
        if (!(ipd && pads == 2)) Assert.Equal(0.14e-9, PackageInput.Size(12.5 / 18, 21.6e-12, 5, ipd, pads, F0, cGate: 22e-12, lser: 0.14e-9).Wanted);
        var cells = PackagedPlacement.Cells(Spec([m, m]));
        var arrays = Arrays(cells.Single(c => c.Role == "product"));
        var (lead, gate) = (End(arrays["MG1"][0]!, 0), End(arrays["MG2"][0]!, -1));
        Assert.True(lead.Y < gate.Y);
        var clay = JsonNode.Parse(cells.Single(c => c.Name == (ipd ? "DA_ipd_main" : "DA_cin_main")).Files.Values.Single())!;
        Assert.Equal(pads, clay["Pins"]!.AsArray().Count);
        // the path the input is designed through has it too
        Assert.Contains(ipd ? "DA_ipd_main:CIM" : "DA_cin_main:CIM", PackagedPlacement.PathBench(Spec([m, m]), 2e9, 2.2e9, 3).Cnl);
    }

    /// <summary>A resonator on the main gate alone: its capacitor and wires on the main device, each of its feet on the gate pad clear of the wires that
    /// feed the gate, and nothing on the peaking device.</summary>
    [Fact]
    public void TheGatesSecondHarmonicCapacitor_IsOnTheDeviceAskedFor_AndSharesTheGatePad()
    {
        var m = PackageInput.Size(12.5 / 18, 21.6e-12, 5, false, 1, F0);
        var s = Spec([m, m]);
        var die = s.Parts.Single(p => p.Name == "main die");
        double pitch = 4 * 25.4e-6;
        s = s with
        {
            Parts = [.. s.Parts, new("main C2f0", die.X, 2.1e-3, die.W, 0.4e-3)], Gate2f0 = [new GateTrap(10e-12), null],
            Wires = new Dictionary<string, (int, double)> { ["main gate"] = (10, pitch / 2), ["main 2f0"] = (5, pitch / 2) },
        };
        var cells = PackagedPlacement.Cells(s);
        var arrays = Arrays(cells.Single(c => c.Role == "product"));
        Assert.Single(cells, c => c.Name.Contains("_c2f_"));
        Assert.False(arrays.ContainsKey("PG3"));
        Assert.Equal((10, 5), (arrays["MG2"].Count, arrays["MG3"].Count));
        // a wire's order in its array is from the die outward
        double[] feet = [.. arrays["MG2"].Concat(arrays["MG3"]).Select(w => End(w!, 0)).OrderBy(p => p.X).Select(p => p.X)];
        Assert.All(feet.Zip(feet[1..]), p => Assert.True(p.Second - p.First >= pitch - 1e-9, $"feet {1e3 * (p.Second - p.First):0.000} mm apart"));
        Assert.All(arrays["MG3"], w => Assert.Equal(2.1e-3, Math.Abs(End(w!, -1).Y), 6));
    }

    /// <summary>The height asked for over the gate lead is G1's alone: G2 and the drain's wires keep theirs.</summary>
    [Fact]
    public void TheGateLeadsLoopHeight_MovesOnlyItsWires()
    {
        var m = PackageInput.Size(12.5 / 18, 21.6e-12, 5, false, 1, F0);
        double[] Crests(double loop)
        {
            var arrays = Arrays(PackagedPlacement.Cells(Spec([m, m]) with { LeadLoop = loop }).Single(c => c.Role == "product"));
            return [.. new[] { "MG1", "MG2", "MD1" }.Select(a => arrays[a][0]!["Points"]!.AsArray().Max(q => (double)q![2]!) * 1e-9)];
        }
        var (high, low) = (Crests(0.4e-3), Crests(0.2e-3));
        Assert.Equal(0.2e-3, high[0] - low[0], 6);
        Assert.Equal(high[1..], low[1..]);
    }

    private static PlacedCell OddBoard(IReadOnlyList<GateDamper> dampers, Func<BoardSpec, BoardSpec>? change = null)
    {
        static Strip Odd(double w, double l) => new(w * 1.000137e-3, l * 1.000211e-3);
        var spec = new BoardSpec
        {
            Main = [Odd(8.39, 6.2), Odd(8.39, 13)], Peaking = [Odd(8.39, 5), Odd(1.28, 24)], Common = [Odd(7.2, 15.9), Odd(4.2, 10.7)], Runs = [Odd(1.12, 17), Odd(1.12, 22)],
            Gates = [Odd(4.4, 17.7), Odd(3.5, 22.8)], LagDeg = 61.3, Fifty = 1.1203e-3, PerDegree = 0.2331e-3, Arms = [Odd(0.6, 21), Odd(0.6, 21)], GateWidths = [8.3901e-3, 8.3901e-3],
            GateFeed = Odd(0.47, 21), Dampers = dampers, Centre = F0,
        };
        string[] pins = ["IN_M", "IN_P", "OUT_M", "OUT_P", "VD_M", "VD_P"];
        (double, double) Pin(string p) => (p.StartsWith("IN") ? -8.00007e-3 : 8.00007e-3, (p.EndsWith("M") ? 1 : -1) * (p.StartsWith("VD") ? 11.63013e-3 : 4.44513e-3));
        return DohertyBoard.Cell("B", "P", "", pins, Pin, change?.Invoke(spec) ?? spec, new SplitterDesign { Centre = F0, PowerRatio = 1 }, false, []);
    }

    /// <summary>A short bias line keeps the gate supply's copper off the detour of the line below it, at the same length.</summary>
    [Fact]
    public void AShortGateFeed_StandsClearOfTheDetour()
    {
        var feed = new GateDamper(1.0 / 3, 2, 0, 0, 0);
        var board = OddBoard([feed, feed], s => s with { Caps = [(1e-12, 1e-12), (1e-12, 1e-12)], Gates = [], LagDeg = 0, Runs = [s.Runs[0] with { Length = 20e-3 }, s.Runs[1] with { Length = 10e-3 }], GateWidths = [4.4e-3, 4.4e-3] });
        var at = JsonNode.Parse(board.Derive!)!["place"]!.AsArray().Select(p => Regex.Match((string)p!, @"^(\w+)=([-\d.]+)mm,([-\d.]+)mm")).Where(m => m.Success)
            .ToDictionary(m => m.Groups[1].Value, m => double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture));
        double detour = at.Where(p => p.Key.StartsWith("TSM")).Max(p => p.Value);
        Assert.True(detour > 4.44513 + 2, "the main line has no detour");
        Assert.True(at["TLVM"] - 0.8 >= detour + 0.56 + 0.3, $"supply at {at["TLVM"]}, detour at {detour}");
    }

    /// <summary>A damper's parts join each other and the gate's line, and no net the board already has.</summary>
    [Fact]
    public void ADampersNets_AreItsOwn()
    {
        static Dictionary<string, string[]> Parts(PlacedCell c) => Regex.Matches(c.Cnl, @"(?m)^ *\w+:(\w+) (\w+) (\w+) ").DistinctBy(m => m.Groups[1].Value).ToDictionary(m => m.Groups[1].Value, m => new[] { m.Groups[2].Value, m.Groups[3].Value });
        var damper = new GateDamper(1, 2, 18, 3e-9, 1.2e-12);
        var (bare, damped) = (Parts(OddBoard([])), Parts(OddBoard([damper, damper])));
        string[] added = [.. damped.Keys.Except(bare.Keys)];
        Assert.Equal(14, added.Length);
        Assert.Equal(["qm", "qp"], added.SelectMany(n => damped[n]).Intersect(bare.Values.SelectMany(v => v)).Order());
    }

    /// <summary>The board's pieces meet: each line is a whole number of micrometres long, an even number wide and starts on one, so two that share an
    /// end share it exactly, whatever the design's numbers are.</summary>
    [Fact]
    public void TheBoardsLines_StandOnWholeMicrometres()
    {
        var board = OddBoard([]);

        static double Um(string mm) => double.Parse(mm, System.Globalization.CultureInfo.InvariantCulture) * 1000;
        static bool Whole(double v) => Math.Abs(v - Math.Round(v)) < 1e-6;
        var lines = Regex.Matches(board.Cnl, @"MLIN:(\w+) .* W=([\d.]+) ?mm L=([\d.]+) ?mm");
        Assert.NotEmpty(lines);
        Assert.All(lines, m => Assert.True(Whole(Um(m.Groups[2].Value) / 2) && Whole(Um(m.Groups[3].Value)), m.Value));
        var places = JsonNode.Parse(board.Derive!)!["place"]!.AsArray().Select(p => Regex.Match((string)p!, @"=([-\d.]+)mm,([-\d.]+)mm")).ToList();
        Assert.All(places, m => Assert.True(Whole(Um(m.Groups[1].Value)) && Whole(Um(m.Groups[2].Value)), m.Value));
    }

    /// <summary>Two capacitors and a short line match a gate to its splitter output, and the pair picked keeps the peaking gate's lag on lines the board can draw.</summary>
    [Fact]
    public void AMatchInCapacitors_IsAMatch_AndItsPairKeepsTheLag()
    {
        System.Numerics.Complex[] load = [new(41, 16.6), new(17.7, 19.2)];
        double[] source = [67, 37.3];
        double w = 2 * Math.PI * F0;
        List<ShuntMatch>[] all = [.. Enumerable.Range(0, 2).Select(k => ShuntMatch.Of(load[k], source[k], 50, F0, 0.3e-12, 6e-12).ToList())];
        double? Room(double m, double p) => DohertyBoard.Across(m * 0.2331e-3, p * 0.2331e-3, 3.4e-3, 3.4e-3, 1.12e-3);
        var (main, peaking) = ShuntMatch.Pair(all[0], all[1], -50, Room)!.Value;
        Assert.InRange(Math.IEEERemainder(peaking.LateDeg - main.LateDeg + 50, 360), -3, 3);
        foreach (var (m, k) in new[] { (main, 0), (peaking, 1) })
        {
            var y = 1 / load[k] + new System.Numerics.Complex(0, w * m.Gate);
            var jt = new System.Numerics.Complex(0, Math.Tan(m.Degrees * Math.PI / 180));
            var seen = (y + jt / 50) / (1 + jt * 50 * y) + new System.Numerics.Complex(0, w * m.Splitter);
            Assert.Equal(1 / source[k], seen.Real, 6);
            Assert.Equal(0, seen.Imaginary, 6);
        }
    }

    /// <summary>One line and a capacitor stand in for the two lines after the node, shorter, with the node seeing the same.</summary>
    [Fact]
    public void AnOutputInACapacitor_ShowsTheNodeTheSame_InLessLine()
    {
        const double low = 2.11e9, high = 2.17e9;
        Abcd At(double f) => Abcd.Line(13.6, 0.69 * f / F0) * Abcd.Line(13.3, 1.03 * f / F0);
        System.Numerics.Complex Seen(Abcd m, System.Numerics.Complex z) => (m.A * z + m.B) / (m.C * z + m.D);
        var best = OutputShunt.Of([At(low), At((low + high) / 2), At(high)], 50, low, high, 10, 40, 4e-12).MinBy(o => o.Degrees);
        Assert.InRange(best.Degrees, 8, 0.7 * 1.72 * 180 / Math.PI);
        foreach (double f in new[] { low, high })
        {
            var got = Seen(Abcd.Line(best.Z0, best.Degrees * Math.PI / 180 * f / ((low + high) / 2)), 1 / new System.Numerics.Complex(0.02, 2 * Math.PI * f * best.Farads));
            var want = Seen(At(f), 50);
            double r = ((got - want) / (got + System.Numerics.Complex.Conjugate(want))).Magnitude;
            Assert.InRange((1 + r) / (1 - r), 1, 1.101);
        }
    }

    /// <summary>A damper tuned with its board lines passes the band; the same parts tuned without them do not.</summary>
    [Fact]
    public void ADamper_IsTunedWithItsBoardLines()
    {
        static (double, double) Line(double w) => (60, 2.8);
        double lines = DohertyBoard.DamperLines(Line), w = 2 * Math.PI * F0;
        Assert.InRange(lines, 1e-9, 2.5e-9);
        double At(double l) => new GateDamper(1, 2, 18, l, 1 / (w * w * 4.7e-9)).Series(F0, lines).Magnitude;
        Assert.InRange(At(4.7e-9 - lines), 0, 1.5);
        Assert.True(At(4.7e-9) > 8);
    }

    /// <summary>With capacitors, a trim's lag lengthens one gate's line and never shortens the other's.</summary>
    [Fact]
    public void ATrimsLag_LengthensOneLine()
    {
        BoardSpec At(double lag) => new()
        {
            Main = [], Peaking = [], Common = [], Gates = [], Arms = [], GateWidths = [], GateFeed = new(0.47e-3, 21e-3), Fifty = 1.12e-3, PerDegree = 0.25e-3,
            Runs = [new(1.12e-3, 9e-3), new(1.12e-3, 8e-3)], LagDeg = lag,
        };
        Assert.Equal((13e-3, 8e-3), (Math.Round(DohertyBoard.Way(At(-16), 0), 9), Math.Round(DohertyBoard.Way(At(-16), 1), 9)));
        Assert.Equal((9e-3, 12e-3), (Math.Round(DohertyBoard.Way(At(16), 0), 9), Math.Round(DohertyBoard.Way(At(16), 1), 9)));
    }
}

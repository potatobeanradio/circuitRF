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

    /// <summary>The board's pieces meet: each line is a whole number of micrometres long, an even number wide and starts on one, so two that share an
    /// end share it exactly, whatever the design's numbers are.</summary>
    [Fact]
    public void TheBoardsLines_StandOnWholeMicrometres()
    {
        static Strip Odd(double w, double l) => new(w * 1.000137e-3, l * 1.000211e-3);
        var spec = new BoardSpec
        {
            Main = [Odd(8.39, 6.2), Odd(8.39, 13)], Peaking = [Odd(8.39, 5), Odd(1.28, 24)], Common = [Odd(7.2, 15.9), Odd(4.2, 10.7)], Runs = [Odd(1.12, 17), Odd(1.12, 22)],
            Gates = [Odd(4.4, 17.7), Odd(3.5, 22.8)], LagDeg = 61.3, Fifty = 1.1203e-3, PerDegree = 0.2331e-3, Arms = [Odd(0.6, 21), Odd(0.6, 21)], GateWidths = [8.3901e-3, 8.3901e-3],
            GateFeed = Odd(0.47, 21),
        };
        string[] pins = ["IN_M", "IN_P", "OUT_M", "OUT_P", "VD_M", "VD_P"];
        (double, double) Pin(string p) => (p.StartsWith("IN") ? -8.00007e-3 : 8.00007e-3, (p.EndsWith("M") ? 1 : -1) * (p.StartsWith("VD") ? 11.63013e-3 : 4.44513e-3));
        var board = DohertyBoard.Cell("B", "P", "", pins, Pin, spec, new SplitterDesign { Centre = F0, PowerRatio = 1 }, false, []);

        static double Um(string mm) => double.Parse(mm, System.Globalization.CultureInfo.InvariantCulture) * 1000;
        static bool Whole(double v) => Math.Abs(v - Math.Round(v)) < 1e-6;
        var lines = Regex.Matches(board.Cnl, @"MLIN:(\w+) .* W=([\d.]+) ?mm L=([\d.]+) ?mm");
        Assert.NotEmpty(lines);
        Assert.All(lines, m => Assert.True(Whole(Um(m.Groups[2].Value) / 2) && Whole(Um(m.Groups[3].Value)), m.Value));
        var places = JsonNode.Parse(board.Derive!)!["place"]!.AsArray().Select(p => Regex.Match((string)p!, @"=([-\d.]+)mm,([-\d.]+)mm")).ToList();
        Assert.All(places, m => Assert.True(Whole(Um(m.Groups[1].Value)) && Whole(Um(m.Groups[2].Value)), m.Value));
    }
}

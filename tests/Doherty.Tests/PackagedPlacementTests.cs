using System.Numerics;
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
        => Bonds(product.Cnl).ToDictionary(a => (string)a["Name"]!, a => a["Wires"]!.AsArray());

    private static IEnumerable<JsonNode> Bonds(string cnl)
    {
        string design = Regex.Match(cnl, @"Design\s*=\s*""?([\w+/]+)").Groups[1].Value;
        return JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(design.PadRight((design.Length + 3) / 4 * 4, '='))))!["Arrays"]!.AsArray().Select(a => a!);
    }

    /// <summary>Each array's first wire: its start, its end and its top over the plane it returns on, micrometres.</summary>
    internal static Dictionary<string, (double Start, double End, double Top)> Heights(string cnl) => Bonds(cnl).ToDictionary(a => (string)a["Name"]!, a =>
    {
        double plane = (double?)a["PlaneZNm"] ?? 0;
        double[] z = [.. a["Wires"]![0]!["Points"]!.AsArray().Select(q => ((double)q![2]! - plane) / 1000)];
        return (z[0], z[^1], z.Max());
    });

    private static (double X, double Y) End(JsonNode wire, int at) =>
        ((double)wire["Points"]!.AsArray()[at < 0 ? ^1 : 0]![0]! * 1e-9, (double)wire["Points"]!.AsArray()[at < 0 ? ^1 : 0]![1]! * 1e-9);

    /// <summary>Phases at uneven steps are swept as they are asked for: read off a sweep of even steps they stand under the wrong results.</summary>
    [Fact]
    public void AnUnevenListOfPhases_IsSweptAsWritten()
    {
        var s = Spec([null, null]);
        s = s with { Place = s.Place with { Models = [new("m.cmodel", 14, -3.3, 6), new("m.cmodel", 29, -5.8, 3)] } };
        string cnl = PackagedPlacement.TuneBench(s, [(5, -1, 1), (5, -1, 1)], [2e9], [-6], [-90, 0, 30], [0.5, 1]);
        Assert.Contains("Var=lag Values=\"-90,0,30\"", cnl, StringComparison.Ordinal);
        Assert.Contains("Var=vn Start=0.5 Stop=1 ", cnl, StringComparison.Ordinal);
    }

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

    /// <summary>An array asked for as low as possible is drawn at the lowest loop whatever height it had, and marked; the others keep theirs.</summary>
    [Fact]
    public void AnArrayAskedForLow_IsAtTheLowestLoop_AndMarked()
    {
        var m = PackageInput.Size(12.5 / 18, 21.6e-12, 5, false, 1, F0);
        var high = Spec([m, m]) with { Loop = 0.5e-3, LowLoop = 0.2e-3 };
        string Cnl(PackagedSpec s) => PackagedPlacement.Cells(s).Single(c => c.Role == "product").Cnl;
        var (was, now) = (Heights(Cnl(high)), Heights(Cnl(high with { Low = new HashSet<string> { "main series" } })));
        Assert.Equal(300, was["MD1"].Top - now["MD1"].Top, 1);
        Assert.Equal(was.Where(a => a.Key != "MD1"), now.Where(a => a.Key != "MD1"));
        Assert.Equal(["MD1"], Bonds(Cnl(high with { Low = new HashSet<string> { "main series" } })).Where(a => (bool?)a["AsLowAsPossible"] == true).Select(a => (string)a["Name"]!));
    }

    /// <summary>A capacitor beside its die and back toward the gate: its wires do not cross, and its decoupling part and the bias wires stand before it.</summary>
    [Fact]
    public void ABlockingCapacitorBesideTheDie_IsWiredSidewaysWithNoCrossing()
    {
        var s = Spec([null, null]);
        s = s with { Parts = [.. s.Parts.Where(p => p.Name != "main Cshunt"), new PartRect("main Cshunt", s.Parts.Single(p => p.Name == "main die").X + 2e-3, 0.4e-3, 0.6e-3, 0.5e-3)], Place = s.Place with { Output = s.Place.Output! with { Main = s.Place.Output!.Main with { Decoupling = new Decoupling { On = true, C = 10e-9 } } } } };
        var arrays = Arrays(PackagedPlacement.Cells(s).Single(c => c.Role == "product"));
        var wires = arrays["MD2"].Select(w => (From: End(w!, 0), To: End(w!, -1))).OrderBy(w => w.From.X).ToList();
        Assert.All(wires, w => Assert.InRange(w.To.Y, 0.15e-3, 0.65e-3));
        for (int i = 1; i < wires.Count; i++) Assert.True(wires[i].To.Y > wires[i - 1].To.Y);      // the one nearest it lands nearest the lead, or they would cross
        Assert.All(arrays["MB2"], w => Assert.True(End(w!, 0).Y > 0.65e-3));
    }

    /// <summary>A combiner in the package: the main's drain goes to the line between the dies and from there to the peaking's drain pad, and one drain lead leaves.</summary>
    [Fact]
    public void ACombinerInThePackage_JoinsTheDrainsBeforeTheLead()
    {
        var s = Spec([null, null]);
        var line = new PackageCombiner(0.5e-3, 1.2e-3);
        PartRect main = s.Parts.Single(p => p.Name == "main die"), peaking = s.Parts.Single(p => p.Name == "peaking die"), bar = line.Bar(main, peaking, 1);
        var joined = PackageCombiner.Join(s.Place.Output!, line.Elements(F0, (_, _) => (45, 6.5), 40), (0.7e-9, 0.7e-9, 0.3e-9), 1.2e-9, 0, [Element.Line(20, 40, F0)]);
        s = s with { Place = s.Place with { Output = joined }, Combiner = line, Parts = [.. s.Parts.Where(p => p.Name != "main Cshunt"), bar], Wires = new Dictionary<string, (int, double)> { ["main series"] = (2, 50.8e-6) } };
        var product = PackagedPlacement.Cells(s).Single(c => c.Role == "product");
        Assert.Matches(@"define \w+ \((?!.*OUT_M).*OUT_P", product.Cnl);
        var arrays = Arrays(product);
        Assert.False(arrays.ContainsKey("MD2"));
        Assert.All(arrays["MD1"], w => Assert.InRange(End(w!, -1).X, bar.X - bar.W / 2, bar.X + bar.W / 2));
        Assert.All(arrays["MD3"], w => Assert.InRange(End(w!, -1).X, peaking.X - peaking.W / 2, peaking.X + peaking.W / 2));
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

    /// <summary>A package with no bias pads has its drains supplied on the board, off the start of each output line.</summary>
    [Fact]
    public void ADrainWithNoBiasLead_IsSuppliedByALineOnTheBoard()
    {
        string board = OddBoard([], s => s with { DrainFeeds = [new Strip(0.5e-3, 9e-3), new Strip(0.8e-3, 3e-3)] }).Cnl;
        Assert.Contains("define B (RF RFOUT VDDM VDDP VGM VGP)", board);
        Assert.Matches(@"MLIN:TLFM1 out_m ", board);
        Assert.Matches(@"MLIN:TLFP1 out_p vdp W=0.8 mm L=3 mm", board);
        Assert.Contains("MLIN:TLSP vdp VDDP", board);
        Assert.DoesNotContain("TLF", OddBoard([]).Cnl);
    }

    /// <summary>The output lines can meet on the peaking device's axis: the main's path is then the one with a line across the board, and both reach the tee.</summary>
    [Fact]
    public void TheOutputLines_MeetOnEitherDevicesAxis()
    {
        string main = OddBoard([]).Cnl, peaking = OddBoard([], s => s with { Main = s.Peaking, Peaking = s.Main, NodeAtPeaking = true }).Cnl;
        foreach (var (board, straight, across) in new[] { (main, "M", "P"), (peaking, "P", "M") })
        {
            Assert.Matches($@"TL{straight}1 ", board);
            Assert.Contains($"T{across}N", board);
            Assert.DoesNotContain($"T{straight}N", board);
        }
    }

    /// <summary>On a small package's pitch the board's bias lines are cut where their capacitors stand, the supply beside the output steps clear of the line
    /// after the node, and each splitter output stands on its gate's axis, where the step between them would be less than its own corners.</summary>
    [Fact]
    public void ABoardAtASmallPitch_HasItsCapacitorsOnTheLine_AndClearOfTheOutput()
    {
        static (double, double) Pin(string p) => (p.StartsWith("IN") ? 0 : 9.7e-3, (p.EndsWith("M") ? 1 : -1) * (p.StartsWith("VID") ? 4e-3 : 2.3e-3));
        var spec = new BoardSpec
        {
            Main = [new(1.1e-3, 0.5e-3), new(0.48e-3, 4.8e-3)], Peaking = [new(1.76e-3, 1.1e-3)], Common = [new(2.56e-3, 2.4e-3), new(2.3e-3, 2.4e-3)], NodeAtPeaking = true, Tapped = true,
            Runs = [new(1.12e-3, 23e-3), new(1.12e-3, 7e-3)], Gates = [], Caps = [(2e-12, 0.4e-12), (2.5e-12, 2.4e-12)], LagDeg = 0, Fifty = 1.12e-3, PerDegree = 0.144e-3, Apart = 20e-3,
            Arms = [new(0.46e-3, 13e-3), new(0.77e-3, 13e-3)], GateWidths = [1.9e-3, 1.9e-3], GateFeed = new(0.47e-3, 13e-3), Centre = F0,
        };
        var board = DohertyBoard.Cell("B", "P", "", ["IN_M", "IN_P", "OUT_M", "OUT_P", "VID_M", "VID_P"], Pin, spec, new SplitterDesign { Centre = F0, PowerRatio = 1 }, false, []);
        Assert.Matches(@"C:CSM tlsm1 csm ", board.Cnl);
        Assert.Matches(@"MLIN:TLSM2 tlsm1 tlsm2 .*L=3\.8 mm", board.Cnl);
        var at = JsonNode.Parse(board.Derive!)!["place"]!.AsArray().Select(p => Regex.Match((string)p!, @"^(\w+)=([-\d.]+)mm,([-\d.]+)mm")).Where(m => m.Success)
            .ToDictionary(m => m.Groups[1].Value, m => double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(at["TLSP1"] + 0.62 <= at["TLC1"] - 1.28 - 0.29, $"supply at {at["TLSP1"]}");
        Assert.Equal(2.3, at["TLQM"], 6);
    }

    /// <summary>Another peaking gate voltage keeps the tuned input, any other change drops it.</summary>
    [Fact]
    public void ATunedInput_OutlivesAnotherPeakingGateVoltage()
    {
        const string was = "PKG|3.5|a.cmodel|30|-3.27|-5.85|100|1.3";
        Assert.True(CircuitRF.Doherty.Plugin.TuneStep.Kept(was, was.Replace("-5.85", "-5.5"), out string? gate));
        Assert.Equal("-5.85", gate);
        Assert.False(CircuitRF.Doherty.Plugin.TuneStep.Kept(was, was.Replace("|30|", "|20|"), out _));
        Assert.False(CircuitRF.Doherty.Plugin.TuneStep.Kept(was, was.Replace("-3.27", "-3.2"), out _));
    }

    /// <summary>With real chips every board capacitor is written with its own R and L, a match's value allows for the L, and the parts that pass or short RF
    /// are in series resonance; the board is still one the path stability can be read from.</summary>
    [Fact]
    public void RealChips_HaveTheirOwnInductance_AndTheMatchAllowsForIt()
    {
        string ideal = OddBoard([]).Cnl, real = OddBoard([], s => s with { RealChips = true }).Cnl;
        Assert.DoesNotContain("SRLC:", ideal);
        Assert.DoesNotMatch(@"(?m)^ *C:C", real);
        var pass = Regex.Match(real, @"SRLC:COUT .* L=(\S+) C=(\S+) ");
        static double V(Group g) => double.Parse(g.Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(1 / (2 * Math.PI * Math.Sqrt(V(pass.Groups[1]) * V(pass.Groups[2]))), 0.98 * F0, 1.02 * F0);
        double w = 2 * Math.PI * F0, c = DohertyBoard.Sold(2e-12, F0);
        Assert.Equal(w * 2e-12, 1 / (1 / (w * c) - w * 0.67e-9), 9);
        // an output block of one's own is a part of that value
        Assert.Contains(" C=1.1E-12 ", OddBoard([], s => s with { RealChips = true, OutBlock = 1.1e-12 }).Cnl.Split('\n').First(l => l.Contains("SRLC:COUT")));
    }

    /// <summary>The feet of an array wider than its lead draw in to it, in order and as far apart as there is room; one that fits is left alone.</summary>
    [Fact]
    public void WiresWiderThanTheirLead_LandOnIt()
    {
        Assert.Equal(1.2e-3, PackagedPlacement.OnLead(1.2e-3, 0.9e-3, 1.5e-3, 1.2e-3, 1e-3), 9);
        double[] feet = [.. new[] { -0.6e-3, 0, 0.6e-3 }.Select(x => PackagedPlacement.OnLead(x, -0.6e-3, 0.6e-3, 0, 1e-3))];
        Assert.Equal([-0.4e-3, 0, 0.4e-3], feet.Select(x => Math.Round(x, 9)));
    }

    /// <summary>A trim is kept when the last digit of a calculated number moves, and dropped when a number does.</summary>
    [Fact]
    public void ATrim_OutlivesTheLastDigit()
    {
        Assert.True(Plugin.BoardStep.Same("0.00724x0.016|3.075386821025097E-12", "0.00724x0.016|3.075386821025098E-12"));
        Assert.False(Plugin.BoardStep.Same("0.00724x0.016|3.0753E-12", "0.00724x0.016|3.0754E-12"));
    }

    /// <summary>Other wire counts, input parts or gate resistance keep the tuned input, and the board as it was cut where its start moved a little; a value typed since is taken as typed.
    /// Another network, package or load drops them.</summary>
    [Fact]
    public void AnotherWireCount_KeepsTheTunedInputAndTheTrimmedBoard()
    {
        const string was = "P|3|7|t.ctech|0|0.0001|1|1|shunt L|0.25|0.0008|0.001|main series:1:2,main shunt:0:2|T match1i0.0015520.5main:2E-12:3:2|<15.2; 3>|main series:0.0004|0.0018<15.2; 3>|a.cmodel|8|-3.2|-6|100|0.8";
        static bool Holds(string now) => Plugin.TuneStep.Holds(was, now);
        Assert.True(Holds(was.Replace("series:1:", "series:3:").Replace("2E-12:3:", "2.5E-12:5:").Replace("<15.2; 3>", "<15.4; 2.6>").Replace("|8|", "|6|")));
        Assert.True(Holds(was.Replace("|100|0.8", "|own85|0.8")));      // the dies' temperatures alone
        Assert.False(Holds(was.Replace("shunt:0:", "shunt:2:")));
        Assert.False(Holds(was.Replace("P|3|7", "P|3|8")));
        Assert.False(Holds(was.Replace("<15.2; 3>", "<19; 3>")));

        var start = new BoardSpec
        {
            Main = [new(1.1e-3, 5e-3)], Peaking = [new(1.76e-3, 1.1e-3)], Common = [new(2.56e-3, 2.4e-3)], RealChips = true, GateBlock = (0.6e-12, 2e-12),
            Runs = [new(1.12e-3, 23e-3), new(1.12e-3, 7e-3)], Gates = [], Caps = [(2e-12, 0.4e-12), (2.5e-12, 2.4e-12)], LagDeg = 0, Fifty = 1.12e-3, PerDegree = 0.144e-3,
            Arms = [new(0.46e-3, 13e-3), new(0.77e-3, 13e-3)], GateWidths = [1.9e-3, 1.9e-3], GateFeed = new(0.47e-3, 13e-3), Centre = F0,
        };
        var split = new SplitterDesign { Centre = F0, PowerRatio = 1 };
        double[] x = [.. Enumerable.Repeat(1.0, 23)];
        (x[1], x[10], x[17], x[18]) = (1.2, 0.5, 1.5, 0.5);
        var state = new JsonObject { ["board"] = new JsonObject { ["key"] = Plugin.BoardStep.Key(start, split), ["x"] = new JsonArray([.. x.Select(v => (JsonNode)v)]) } };
        BoardSpec Trimmed(BoardSpec b) => Plugin.BoardStep.Trimmed(b, split, state);
        var moved = Trimmed(start with { Main = [new(1.1e-3, 5.2e-3)], GateBlock = (0.7e-12, 2e-12), OutBlock = 1e-12 });
        Assert.Equal(Trimmed(start).Main, moved.Main);
        Assert.Equal(6e-3, moved.Main[0].Length, 9);
        Assert.Equal(1.0, moved.Caps[0].Gate * 1e12, 9);
        Assert.Equal((0.7e-12, 1e-12, 1e-12), (moved.GateBlock.Main, moved.GateBlock.Peaking, moved.OutBlock));
        var other = start with { Main = [new(1.1e-3, 6e-3)] };
        Assert.Same(other, Trimmed(other));
    }

    /// <summary>Two matches turn the phase alike whatever their lines, so a lag comes from a line before one of them: the pair found has it, each still matched.</summary>
    [Theory]
    [InlineData(28)]
    [InlineData(-60)]
    public void ALagTheMatchesCannotMake_ComesFromALineBeforeOne(double lag)
    {
        Complex[] load = [new(23.6, 72.4), new(10.9, 45)];
        double[] source = [70, 35];
        IReadOnlyList<ShuntMatch> Of(int k, int by) => [.. ShuntMatch.Of(load[k], source[k], 50, 3.5e9, 0.3e-12, 6e-12, by)];
        Assert.Null(ShuntMatch.Pair(Of(0, 0), Of(1, 0), lag, (m, p) => 1e-3 * (m + p)));
        var pair = ShuntMatch.Delayed(Of, lag, 90, (m, p) => 1e-3 * (m + p));
        Assert.NotNull(pair);
        var (main, peaking) = pair.Value;
        Assert.InRange(Math.IEEERemainder(peaking.LateDeg - main.LateDeg - lag, 360), -3, 3);
        double by = Math.Abs(main.Degrees - peaking.Degrees);
        // the delayed one, worked out from the source on: it takes all the power there is
        var (d, k) = main.Degrees < peaking.Degrees ? (main, 0) : (peaking, 1);
        double w = 2 * Math.PI * 3.5e9;
        var all = Abcd.Line(50, by * Math.PI / 180) * Abcd.Shunt(new Complex(0, w * d.Splitter)) * Abcd.Line(50, d.Degrees * Math.PI / 180) * Abcd.Shunt(new Complex(0, w * d.Gate));
        var z = (all.A * load[k] + all.B) / (all.C * load[k] + all.D);
        Assert.InRange(((z - source[k]) / (z + source[k])).Magnitude, 0, 1e-6);
    }

    /// <summary>A board no trim can put right is refused with the reason: what Design board says is what Place leaves the board out for.</summary>
    [Fact]
    public void ABoardWithNoInputMatch_IsRefused()
    {
        var made = new BoardSpec
        {
            Main = [], Peaking = [], Common = [], Runs = [], Gates = [], LagDeg = 0, Fifty = 1e-3, PerDegree = 1e-4, Arms = [], GateWidths = [], GateFeed = default, Centre = F0,
            Unmatched = [new(1, -5), new(1, -4)],
        };
        Assert.Contains("the gates show 1.0−j5.0 Ω", Plugin.BoardStep.Refusal(made, new Plugin.Inputs())!);
        Assert.Null(Plugin.BoardStep.Refusal(made with { Unmatched = [] }, new Plugin.Inputs()));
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

    /// <summary>The land of a gate's chip ends before the branch that leaves the damper's first line: on it, it would join two nets.</summary>
    [Fact]
    public void ADampersBranch_IsClearOfTheChipsLand()
    {
        var damper = new GateDamper(1, 2, 18, 3e-9, 1.2e-12);
        var x = JsonNode.Parse(OddBoard([damper, damper]).Derive!)!["place"]!.AsArray().Select(p => Regex.Match((string)p!, @"^(\w+)=([-\d.]+)mm")).ToDictionary(m => m.Groups[1].Value, m => double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        const double land = 1.4, branch = 0.4;   // half of an 0805's lands end to end, half the branch's width, mm
        foreach (string t in new[] { "M", "P" }) Assert.InRange(x[$"CG{t}"] - land - (x[$"TLD{t}3"] + branch), 0.099, 0.2);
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

    /// <summary>Rows that leave one pad in different directions keep the bonding tool's room between them, however many wires stand on it.</summary>
    [Theory]
    [InlineData(3, 2)]
    [InlineData(8, 3)]
    public void RowsOnOnePad_KeepTheBondingToolsRoom(int series, int shunt)
    {
        const double pad = 1.55e-3;
        var (own, side) = PackagedPlacement.ShareBeside(series, shunt, 1, leadless: true, padWidth: pad);
        Assert.True((side[0] - own[^1]) * pad >= PackagedPlacement.ToolRoom - 1e-9);
        Assert.All(own.Concat(side), q => Assert.InRange(q, 0, 1));

        // joined in the package: two on to the die from the line, five to the lead, one to the capacitor
        PartRect main = new("main die", -2.3e-3, 0, 1e-3, 1e-3), line = new("main line", 0, 0, 1e-3, 1e-3), peaking = new("peaking die", 2.3e-3, 0, pad + 0.2e-3, 1e-3);
        var feet = PackageCombiner.Feet(main, line, peaking, 1, 1, 2, 5, 1, 1, 0.1e-3, 0.14e-3);
        double[] x = [.. feet.Series.Concat(feet.Shunt).Select(q => peaking.X + (q - 0.5) * pad)];
        Assert.True(x[0] - feet.Onward.Max(w => w.X1) >= PackagedPlacement.ToolRoom - 1e-9);
        Assert.True(x[^1] - x[^2] >= PackagedPlacement.ToolRoom - 1e-9);
        // the two from the line land side by side, neither past the pad's outer edge
        double edge = peaking.Y + peaking.H / 2 - 0.14e-3;
        Assert.Equal(edge, feet.Onward[0].Y1, 9);
        Assert.InRange(feet.Onward[1].Y1, edge - 0.12e-3, edge - 0.06e-3);
    }

    /// <summary>A trial's few drives read the efficiency over the signal as close ones do, on a Doherty whose peaking device turns on at a third of the drive.</summary>
    [Fact]
    public void ATrialsDrives_ReadTheEfficiencyOverTheSignal()
    {
        double Read(IEnumerable<double> drives)
        {
            double[] a = [.. drives.Select(v => v / Math.Pow(1 + Math.Pow(v, 6), 1.0 / 6))];
            return 100 * Plugin.TuneStep.Averaged([.. a.Select(v => 85 * v * v)], [.. a.Select(v => 4 + 45 * v + 75 * Math.Pow(Math.Max(0, v - 0.35), 1.5))], 12, SignalDistribution.ClippedRayleigh(8.5));
        }
        double close = Read(Enumerable.Range(1, 32).Select(i => 0.05 * i));
        Assert.Equal(close, Read(Plugin.BoardStep.Drives(1.6).Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))), 0.2);
    }
}

using System.Text.RegularExpressions;

namespace CircuitRF.Doherty.Tests;

/// <summary>A two-stage design placed as one laminate module.</summary>
public sealed class ModuleTests
{
    private static ModuleSpec Spec(IReadOnlyDictionary<string, double>? set = null)
    {
        var place = PackagedPlacementTests.Spec([null, null]).Place;
        return new ModuleSpec
        {
            Place = place with { Name = "M", Models = [new("m.cmodel", 14, -3.3, 6), new("m.cmodel", 29, -5.8, 3)], Frequencies = [3.4e9, 3.5e9, 3.6e9] },
            Driver = new("m.cmodel", 5, -3.4, 16), Vdd = 48, Layers = new DieLayers([1, 0], null, null, null), Set = set ?? new Dictionary<string, double>(),
            Board = new([("Top", [1, 0]), ("Ground 1", [2, 0]), ("Bias", [3, 0]), ("Ground 2", [4, 0]), ("Pads", [5, 0])], [[9, 0], [10, 0], [11, 0], [12, 0]], [[13, 0]], [15, 0], 1e-4, 4e-4),
        };
    }

    /// <summary>The final stage's own cell is the module without its driver: the same parts at the same values, so what it does alone can be compared.</summary>
    [Fact]
    public void TheFinalStageAlone_IsTheModuleWithoutItsDriver()
    {
        var cells = DohertyModule.Cells(Spec());
        string[] Parts(string name) => [.. Regex.Matches(cells.Single(c => c.Name == name).Cnl, @"(?m)^  (?:SRLC|SRL|R|MLIN):(\w+) \S+ \S+ .*$").Select(m => Regex.Replace(m.Value, @"^(  \S+) \S+ \S+", "$1"))];   // nets left out: its input is a port
        string[] whole = Parts(DohertyModule.Product("M")), final = Parts(DohertyModule.Final("M"));
        Assert.All(final, p => Assert.Contains(p, whole));
        Assert.Contains(whole, p => p.Contains(":Cid", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(final, p => p.Contains(":Cid", StringComparison.OrdinalIgnoreCase) || p.Contains(":LFD ", StringComparison.Ordinal));
    }

    /// <summary>A straight wire flat over a ground plane has the inductance the textbook gives it, and two far apart have half.</summary>
    [Fact]
    public void AFlatWiresInductance_IsTheTextbooks()
    {
        const double l = 10e-3, h = 0.4e-3, d = 25.4e-6;
        (double, double, double)[] At(double y) => [(0, y, h), (l, y, h)];
        double one = BondLoop.Inductance([At(0)], d, 0), book = 2e-7 * l * Math.Log(4 * h / d);
        Assert.InRange(one / book, 0.94, 1.0);      // the ends take a little off
        Assert.InRange(BondLoop.Inductance([At(0), At(5e-3)], d, 0) / one, 0.5, 0.51);
    }

    /// <summary>The second harmonic's capacitor at a gate: with none typed it is the one its own wires resonate with where that was asked for, its wires cross
    /// no other on the pad, and the die and all of the drain side stay where they were.</summary>
    [Fact]
    public void ASecondHarmonicCapacitor_ResonatesWithItsWires_AndMovesOnlyTheGateSide()
    {
        var plain = Spec();
        var with = plain with { Gate2f0 = [new(0, 1.1, 3, 5e-5), new(0, 1.1, 3, 5e-5)] };
        for (int k = 1; k < 3; k++)
        {
            var t = DohertyModule.Trap(with, k)!.Value;
            Assert.InRange(t.F / (2 * with.Place.Problem.Centre), 1.03, 1.17);
            Assert.InRange(t.L, 0.15e-9, 0.3e-9);      // three wires side by side, 0.2 nH by a separate integration
        }
        string Cell(ModuleSpec s) => DohertyModule.Cells(s).Single(c => c.Name == DohertyModule.Product("M")).Cnl;
        string a = Cell(plain), b = Cell(with);
        Assert.DoesNotContain("c2f", a);
        Assert.Matches(@"M_c2f_main:CTM c2m", b);
        Assert.Matches(@"M_c2f_peak:CTP c2p", b);
        string Where(ModuleSpec s, string part) => Regex.Match(DohertyModule.Cells(s).Single(c => c.Name == DohertyModule.Product("M")).Derive!, $"\"{part}=([^\"]+)").Groups[1].Value;
        foreach (string part in new[] { "XM1", "XP1", "LDDM", "LFP", "TEE", "CBL" }) Assert.Equal(Where(plain, part), Where(with, part));
        Assert.NotEqual(Where(plain, "LGM"), Where(with, "LGM"));
        Assert.Empty(DohertyModule.Cells(with).SelectMany(c => c.Notes ?? []));
        Assert.NotEmpty(DohertyModule.Cells(plain with { Gate2f0 = [new(0, 1.1, 50, 5e-5), null] }).SelectMany(c => c.Notes ?? []));
    }

    /// <summary>A combiner line shorter than the way it has to go is drawn as short as it can be, and said.</summary>
    [Fact]
    public void ALineTooShortForItsBends_IsSaid()
    {
        Assert.Empty(DohertyModule.Cells(Spec()).SelectMany(c => c.Notes ?? []));
        Assert.NotEmpty(DohertyModule.Cells(Spec(new Dictionary<string, double> { ["Ll"] = 1.5e-3 })).SelectMany(c => c.Notes ?? []));
        // each has room alone; together the combiner line would lie on the output capacitor's ground
        Assert.Contains(DohertyModule.Cells(Spec(new Dictionary<string, double> { ["Ll"] = 4.0555e-3, ["Lo"] = 4.5e-3 })).SelectMany(c => c.Notes ?? []), n => n.Contains("do not fit together", StringComparison.Ordinal));
    }

    /// <summary>Each leg of the bent combiner line ends on its bend, at a length no fraction of a micron divides evenly.</summary>
    [Fact]
    public void ABentLinesLegs_EndOnTheirBends()
    {
        var module = DohertyModule.Cells(Spec(new Dictionary<string, double> { ["Ll"] = 4.0555e-3 })).Single(c => c.Name == DohertyModule.Product("M"));
        double Read(string v) => double.Parse(v.Replace("mm", ""), System.Globalization.CultureInfo.InvariantCulture);
        var at = System.Text.Json.Nodes.JsonNode.Parse(module.Derive!)!["place"]!.AsArray().Select(p => ((string)p!).Split('=', ',')).Where(p => p[0].StartsWith("TLM", StringComparison.Ordinal))
            .ToDictionary(p => p[0], p => (X: Read(p[1]), Y: Read(p[2]), Turn: Read(p[3]) * Math.PI / 180));
        var legs = System.Text.RegularExpressions.Regex.Matches(module.Cnl, @"MLIN:(TLM)(\d) .* L=(\S+) mm").Where(m => at.ContainsKey($"TLMB{m.Groups[2].Value}")).ToArray();
        Assert.True(legs.Length >= 3);
        foreach (var m in legs)
        {
            var (leg, bend, l) = (at["TLM" + m.Groups[2].Value], at["TLMB" + m.Groups[2].Value], Read(m.Groups[3].Value));
            Assert.Equal(bend.X, leg.X + l * Math.Cos(leg.Turn), 6);
            Assert.Equal(bend.Y, leg.Y + l * Math.Sin(leg.Turn), 6);
        }
    }

    /// <summary>A ground plane is one shape with its openings cut out of it, not strips laid edge to edge.</summary>
    [Fact]
    public void APlaneWithOpenings_IsOneShape()
    {
        var p = Assert.Single(Plane.Of(0, 0, 10, 6, [(1, 1, 2, 2), (1.5, 1.5, 3, 3), (8, -1, 11, 2)]));
        Assert.Single(p.Holes);        // the two that overlap are one opening; the third is a notch in the edge
        static double Area(IReadOnlyList<(double X, double Y)> q) => Math.Abs(q.Select((a, i) => (a, b: q[(i + 1) % q.Count])).Sum(e => e.a.X * e.b.Y - e.b.X * e.a.Y)) / 2;
        Assert.Equal(60 - 3 - 4, Area(p.Outline) - Area(p.Holes[0]), 9);
    }

    /// <summary>A main that saturates before the peaking device takes over shows as a flat place in output against drive, and Design module counts it.</summary>
    [Fact]
    public void AFlatPlaceInOutputAgainstDrive_CountsAsShort()
    {
        double[] dbw = [0, 3, 6, 7, 10, 13], steady = [30, 30, 30, 30, 30, 30], shelf = [30, 30, 30, 28, 28, 28], p = [.. dbw.Select(v => Math.Pow(10, v / 10))];
        Assert.Equal(1, Plugin.ModuleStep.Slope(p, steady, -1, 11), 6);
        Assert.Equal(1.0 / 3, Plugin.ModuleStep.Slope(p, shelf, -1, 11), 6);      // one decibel out for three in
    }

    /// <summary>What is solved of a module has a port for every part that stays in the circuit, and the line-up and the final alone both go on it: no line, via
    /// to ground or wire is left beside the metal that was solved, the driver's ports are open in the final alone, and a chip has not its lands twice.</summary>
    [Fact]
    public void AModuleOnItsSolve_KeepsEveryPart_OnAPortOfItsOwn()
    {
        var spec = Spec() with { Gate2f0 = [new(0, 1.1, 3, 5e-5), null] };
        var cells = DohertyModule.Cells(spec);
        var em = DohertyModule.EmCells(spec, new(25e-6, 1e-4, 3.4, 0.004, 18e-6, 138e-6, 3.4, 0.004, 18e-6, 5.8e7), 9.7, 18e9, 0.25e-3);
        var view = System.Text.Json.Nodes.JsonNode.Parse(em[^1].Files[em[^1].Name + ".c3d"])!;
        string[] ports = [.. view["Ports"]!.AsArray().Select(p => (string)p!["Name"]!), .. view["Setups"]![0]!["ComponentPorts"]!.AsArray().Select(p => (string)p!)];
        Assert.Equal("Round", (string)System.Text.Json.Nodes.JsonNode.Parse(DohertyModule.EmCells(spec, new(25e-6, 1e-4, 3.4, 0.004, 18e-6, 138e-6, 3.4, 0.004, 18e-6, 5.8e7), 9.7, 18e9, 0.25e-3, "Round")[^1].Files[em[^1].Name + ".c3d"])!["Setups"]![0]!["BondWires"]!);
        Assert.Contains("CTM.T", ports);
        Assert.Equal(ports.Length, ports.Distinct().Count());
        foreach (string cell in new[] { DohertyModule.Product("M"), DohertyModule.Final("M") })
        {
            string on = DohertyModule.OnEm(cells.Single(c => c.Name == cell).Cnl, "M", "x.s50p", ports, new Dictionary<string, double> { ["M_die_main.G"] = 1e-13 }, 1e-4);
            string own = on[on.IndexOf($"define {cell} (", StringComparison.Ordinal)..on.IndexOf($"end {cell}", StringComparison.Ordinal)];
            Assert.DoesNotMatch(@"(?m)^  (MLIN|MMITER|MTEE|VIAGND|wBond):", own);
            Assert.Matches(@"(?m)^  SRL:LGM at_lgm 0 .* L=Lgm-1\.\d+E-10", own);
            Assert.Contains("C=-1E-13", own);
            Assert.Equal(cell == DohertyModule.Final("M"), own.Contains("open_cid 0 R=1e3", StringComparison.Ordinal));
        }
        Assert.Throws<ArgumentException>(() => DohertyModule.OnEm(cells.Single(c => c.Name == DohertyModule.Product("M")).Cnl, "M", "x.s50p", [.. ports.Where(p => p != "LGM")], new Dictionary<string, double>(), 1e-4));
        // the module's cells on the result name the laminate's layers in their vias, so they are placed with its technology and not, as the solved cell, with the solve's
        var placed = DohertyModule.OnEmCells("M", cells, t => t);
        foreach (string cell in new[] { "M_module_em", "M_final_em" }) Assert.NotEqual(em[^1].Role, placed.Single(c => c.Name == cell).Role);
    }
}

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
}

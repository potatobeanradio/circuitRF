using System.Numerics;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using Xunit;

namespace CircuitRF.Core.Tests.Devices.Microstrip;

/// <summary>
/// Brief DFR26-5 R-dfr26-5-3: MTEE and MCROSS simulate the arms they draw. Every claim here is exact — two
/// uniform lines cascaded are one line, and a junction behind lines is the hand-built circuit — so the gate is
/// 1e-9 in S over 0.1-10 GHz. The circuits are <c>testdata/microstrip-junction-arms/junction-arms.cnl</c>.
/// </summary>
public class JunctionArmTests
{
    private const double Z0 = 50.0;
    private const double Tol = 1e-9;
    private static readonly double[] Frequencies = [.. Enumerable.Range(0, 34).Select(i => 0.1e9 + i * 0.3e9)];

    private static readonly Lazy<ElaboratedNetlist> Netlist = new(() =>
    {
        var (lib, tb) = CnlReader.ReadFile(Fixture());
        return new Elaborator(lib).Elaborate(tb);
    });

    [Fact]
    public void Tee_WithNoBranchPastTheLine_IsTheMlinOfL1PlusL2()
    {
        var tee = (MicrostripTeeModel)Component("T1").Model;
        Assert.True(tee.IsStraightLine);
        AssertSameS(["s1a", "s1b"], ["T1"], ["s1x", "s1y"], ["TL1"]);
    }

    [Fact]
    public void Tee_WithARealBranch_IsItsJunctionBehindTheArmLines()
    {
        var tee = (MicrostripTeeModel)Component("T2").Model;
        Assert.Equal([4e-3, 6e-3, 3.5e-3], tee.ArmSectionLengths.Select(l => Math.Round(l, 12)));
        AssertSameS(["t2a", "t2b", "t2c"], ["T2"], ["h2a", "h2b", "h2c"], ["TA", "TB", "TC", "TJ"]);
    }

    /// <summary>S at 5 GHz of a 0.6 / 0.6 / 1.2 mm tee with 3 mm arms on 0.635 mm of εr 9.9, against the planar EM solver's. It sees
    /// where the through arms meet (the branch's centre line) and the sign of the junction's capacitance: with the arms
    /// stopped at the branch's edge the worst entry is 0.20 off, with the capacitance positive 0.09.</summary>
    [Fact]
    public void Tee_AgreesWithThePlanarSolver()
    {
        var s = SAt(["e5a", "e5b", "e5c"], ["T5"], 5e9);
        foreach (var (r, c, em) in new (int, int, Complex)[]
                 {
                     (0, 0, new(-0.09377, 0.38687)), (1, 0, new(-0.09192, -0.60921)),
                     (2, 0, new(0.10504, -0.66724)), (2, 2, new(-0.24512, 0.15247)),
                 })
            Assert.True((s[r, c] - em).Magnitude < 0.03, $"S{r + 1}{c + 1} {s[r, c]} vs {em}");
    }

    [Fact]
    public void Cross_WithNoStubsPastTheLine_IsTheMlinOfL1PlusL2()
    {
        var cross = (MicrostripCrossModel)Component("X3").Model;
        Assert.Equal(1, cross.StraightLinePair);
        AssertSameS(["x3a", "x3c"], ["X3"], ["x3x", "x3y"], ["TL3"]);
    }

    [Fact]
    public void Cross_WithFourRealArms_IsItsJunctionBehindTheArmLines()
        => AssertSameS(["c4a", "c4b", "c4c", "c4d"], ["X4"], ["h4a", "h4b", "h4c", "h4d"], ["XA", "XB", "XC", "XD", "XJ"]);

    /// <summary>A part with no L (a file from before the lengths existed) is the junction alone, entry for entry,
    /// and says once that its arms are not simulated.</summary>
    [Fact]
    public void NoLengths_SimulatesTheJunctionAlone_AndSaysSo()
    {
        var oldTee = new MicrostripTeeModel(3e-3, 3e-3, 1.5e-3, 1.6e-3, 35e-6, 4.4, 5.8e7, 0.02, "MTEE:TJ");
        var oldCross = new MicrostripCrossModel(3e-3, 3e-3, 1.5e-3, 1.5e-3, 1.6e-3, 35e-6, 4.4, 5.8e7, 0.02, "MCROSS:XJ");
        foreach (var (name, legacy) in new (string, ComponentModel)[] { ("TJ", oldTee), ("XJ", oldCross) })
        {
            var ec = Component(name);
            var a = new CapturingMnaContext();
            ec.Stamp(a, 2 * Math.PI * 3e9);
            var reference = new CapturingMnaContext();
            new ElaboratedComponent(ec.ComponentType, ec.InstancePath, ec.Nodes, ec.Parameters, legacy).Stamp(reference, 2 * Math.PI * 3e9);
            Assert.Equal(reference.Entries, a.Entries);

            var warnings = ((IReportsWarnings)ec.Model).DrainWarnings();
            Assert.Single(warnings, w => w.Message.Contains("arms are not simulated"));
        }
    }

    /// <summary>A 42 mil line meeting a 500 mil one at 2 GHz, against the planar EM solver's S. The elaborator's step
    /// takes the worst entry from 0.134 off to 0.028; the lines alone account for most of the rest.</summary>
    [Fact]
    public void Step_AgreesWithThePlanarSolver()
    {
        var withStep = SAt(["e6a", "e6b"], ["SN6", "SW6", "SN6|SW6"], 2e9);
        var without = SAt(["e7a", "e7b"], ["SN7", "SW7"], 2e9);
        double worstWith = 0, worstWithout = 0;
        foreach (var (r, c, em) in new (int, int, Complex)[]
                 {
                     (0, 0, new(-0.25225, 0.88426)), (1, 0, new(-0.18126, -0.33009)), (1, 1, new(-0.88879, -0.25421)),
                 })
        {
            worstWith = Math.Max(worstWith, (withStep[r, c] - em).Magnitude);
            worstWithout = Math.Max(worstWithout, (without[r, c] - em).Magnitude);
        }
        Assert.True(worstWith < 0.035 && worstWithout > 0.1, $"worst |ΔS| with the step {worstWith:F3}, without {worstWithout:F3}");
    }

    /// <summary>Case 11: an open stub against the planar EM solver's S11, 0.5 to 2.5 GHz. The open end the elaborator puts on
    /// the free pin is what brings the line to EM.</summary>
    [Fact]
    public void OpenEnd_AgreesWithThePlanarSolver()
    {
        (double F, Complex S11)[] em =
        [
            (0.5e9, new(0.93667, -0.3482)), (1.0e9, new(0.755, -0.65325)), (1.5e9, new(0.47573, -0.87627)),
            (2.0e9, new(0.13233, -0.98646)), (2.5e9, new(-0.23146, -0.9657)),
        ];
        double worstWith = 0, worstWithout = 0;
        foreach (var (f, s11) in em)
        {
            worstWith = Math.Max(worstWith, (SAt(["o11a"], ["OS11", "OS11|open2"], f)[0, 0] - s11).Magnitude);
            worstWithout = Math.Max(worstWithout, (SAt(["o11a"], ["OS11"], f)[0, 0] - s11).Magnitude);
        }
        Assert.True(worstWith < 0.02 && worstWithout > 0.025,
            $"worst |ΔS11| with the open end {worstWith:F4}, without {worstWithout:F4}");
    }

    /// <summary>An open end goes on a microstrip pin nothing else is on, unless the part says OpenEnd=no; on a tee's or
    /// cross's pin only where its arm draws line past the junction.</summary>
    [Fact]
    public void OpenEnd_GoesOnlyOnFreeEnds()
    {
        var opens = Netlist.Value.Components.Where(c => c.Model is MicrostripOpenModel).Select(c => c.InstancePath).ToHashSet();
        Assert.Contains("OS11|open2", opens);
        Assert.Contains("T2|open3", opens);          // a branch of line, open
        Assert.DoesNotContain("T1|open3", opens);    // no branch past the through line
        Assert.DoesNotContain("X3|open3", opens);
        Assert.DoesNotContain("OS12|open2", opens);  // OpenEnd=no
        Assert.Contains("OS13|open1", opens);
        Assert.DoesNotContain("OS13|open2", opens);  // a capacitor is on it
        Assert.Equal(Component("OS11").Nodes[1], Component("OS11|open2").Nodes[0]);
    }

    /// <summary>A step goes in where two microstrip pins of different widths meet and both parts leave Step on: between two
    /// lines (at both ends of one, each its own size) and between a tee's arm and a line, not where either says Step=no and
    /// not where three parts meet. Two lines on
    /// different substrates get none and a warning.</summary>
    [Fact]
    public void Step_GoesInOnlyWhereTwoPartsOfDifferentWidthsMeet()
    {
        var steps = Netlist.Value.Components.Where(c => c.Model is MicrostripStepModel).Select(c => c.InstancePath).Order();
        Assert.Equal(["SN6|SW6", "T8|TL8", "TL15|TL14", "TL15|TL16"], steps);
        Assert.True(((MicrostripStepModel)Component("TL15|TL16").Model).C > ((MicrostripStepModel)Component("TL15|TL14").Model).C);
        Assert.Equal(Component("SN6").Nodes[1], Component("SN6|SW6").Nodes[0]);
        Assert.Equal(Component("SW6").Nodes[0], Component("SN6|SW6").Nodes[1]);
        Assert.Single(Netlist.Value.Warnings, w => w.Contains("TL12 and TL13 are joined but on different substrates"));
    }

    // ── harness ─────────────────────────────────────────────────────────────────────────────────

    private static ElaboratedComponent Component(string name)
        => Netlist.Value.Components.Single(c => c.InstancePath == name);

    /// <summary>The S-matrices of two sub-circuits, each seen at its own ports with every other node floating,
    /// agree entry for entry at every frequency.</summary>
    private static void AssertSameS(string[] portsA, string[] partsA, string[] portsB, string[] partsB)
    {
        foreach (double f in Frequencies)
        {
            var sa = SAt(portsA, partsA, f);
            var sb = SAt(portsB, partsB, f);
            for (int r = 0; r < sa.GetLength(0); r++)
                for (int c = 0; c < sa.GetLength(1); c++)
                    Assert.True((sa[r, c] - sb[r, c]).Magnitude < Tol,
                        $"S{r + 1}{c + 1} at {f / 1e9:G4} GHz: {sa[r, c]} vs {sb[r, c]}");
        }
    }

    private static Complex[,] SAt(string[] ports, string[] parts, double freqHz)
    {
        var mna = new CapturingMnaContext();
        foreach (var part in parts) Component(part).Stamp(mna, 2 * Math.PI * freqHz);

        // The only branch these parts allocate is an exact tie (JunctionArms.StampTie): fold its far node
        // into its near one, which is what the tie's constraint row says.
        var tiedTo = mna.BranchCurrents.ToDictionary(b => b.NodeTo, b => b.NodeFrom);
        Assert.Equal(mna.BranchCount, tiedTo.Count);
        int Node(int k) => tiedTo.TryGetValue(k, out var to) ? to : k;

        var nodes = Netlist.Value.Nodes;
        var portIdx = ports.Select(nodes.IndexOf).ToList();
        var internalIdx = mna.Entries.Keys.SelectMany(k => new[] { Node(k.Row), Node(k.Col) })
            .Where(n => n > 0 && !portIdx.Contains(n)).Distinct().ToList();
        var order = portIdx.Concat(internalIdx).ToList();
        int n = order.Count, p = portIdx.Count;
        var y = new Complex[n, n];
        foreach (var ((row, col), v) in mna.Entries)
        {
            int r = order.IndexOf(Node(row)), c = order.IndexOf(Node(col));
            if (r >= 0 && c >= 0) y[r, c] += v;
        }

        for (int k = n - 1; k >= p; k--)
            for (int i = 0; i < k; i++)
            {
                var factor = y[i, k] / y[k, k];
                for (int j = 0; j < k; j++) y[i, j] -= factor * y[k, j];
            }

        // S = (I + Z0·Y)⁻¹ (I − Z0·Y), by Gauss-Jordan on [I + Z0·Y | I − Z0·Y].
        var aug = new Complex[p, 2 * p];
        for (int r = 0; r < p; r++)
            for (int c = 0; c < p; c++)
            {
                var zy = Z0 * y[r, c];
                aug[r, c] = (r == c ? 1 : 0) + zy;
                aug[r, p + c] = (r == c ? 1 : 0) - zy;
            }
        for (int col = 0; col < p; col++)
        {
            int piv = Enumerable.Range(col, p - col).MaxBy(r => aug[r, col].Magnitude);
            for (int c = 0; c < 2 * p; c++) (aug[col, c], aug[piv, c]) = (aug[piv, c], aug[col, c]);
            var d = aug[col, col];
            for (int c = 0; c < 2 * p; c++) aug[col, c] /= d;
            for (int r = 0; r < p; r++)
            {
                if (r == col) continue;
                var m = aug[r, col];
                for (int c = 0; c < 2 * p; c++) aug[r, c] -= m * aug[col, c];
            }
        }
        var s = new Complex[p, p];
        for (int r = 0; r < p; r++)
            for (int c = 0; c < p; c++)
                s[r, c] = aug[r, p + c];
        return s;
    }

    private static string Fixture()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "testdata", "microstrip-junction-arms", "junction-arms.cnl");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException("testdata/microstrip-junction-arms/junction-arms.cnl");
    }
}

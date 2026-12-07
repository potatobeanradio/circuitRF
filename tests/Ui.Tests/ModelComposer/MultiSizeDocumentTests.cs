using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief MC-FAM's routine gate: a document over several sizes reads and writes its sizes, holds out the middle one, fits
/// one network and its rules to every size at once, and validates one block per size. The fits are minutes and seconds,
/// so they and gate (a) itself, seven noisy sizes (<see cref="JointFamilyFitTests"/>), sit in the Benchmark tier.
/// </summary>
public sealed class MultiSizeDocumentTests(ITestOutputHelper output)
{
    private static readonly NetworkFitSettings ColdFet = new() { Method = NetworkFitMethod.ColdFet, PinchOffCds = true };

    /// <summary>R-mcfam-1: a set's Fingers and UnitWidth, and the held-out size, survive a write and a read; a width written
    /// in micrometres where metres belong is refused by name.</summary>
    [Fact]
    public void SizeConditionsAndTheHeldOutSize_RoundTrip_AndAWidthInMicrometresIsRefused()
    {
        var (cmc, doc, _) = SyntheticSwitchFamily.Document([SyntheticSwitchFamily.Base, new(8, 100e-6)], ColdFet, heldOut: "none");
        CmcFile.Write(cmc, doc);
        var back = CmcFile.Read(cmc);
        var big = back.DataSets.Single(s => s.Name == "sw8x100").Conditions;
        Assert.Equal(8, big.Fingers);
        Assert.Equal(100e-6, big.UnitWidth!.Value, 15);
        Assert.Null(back.DataSets.Single(s => s.Name == "sw4x50").Conditions.Fingers);
        Assert.Equal(CmcFamily.None, back.Family.HeldOut);

        string text = File.ReadAllText(cmc).Replace("0.0001", "100");
        var ex = Assert.Throws<CmcFormatException>(() => CmcFile.Parse(text));
        Assert.Contains("metres", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>A fit's stamps hash each set as a document of its own; a sized set carries the base periphery into it, or
    /// the stamp — written after every fit — refuses the document the fit has just finished on.</summary>
    [Fact]
    public void ADocumentOverSeveralSizes_IsStamped()
    {
        var (cmc, doc, _) = SyntheticSwitchFamily.Document([SyntheticSwitchFamily.Base, new(8, 100e-6)], ColdFet, heldOut: "none");
        CmcFile.Write(cmc, doc);
        Assert.NotEmpty(CmcStamps.DataDigest(cmc, CmcFile.Read(cmc)));
    }

    /// <summary>R-mcfam-8: the middle size by periphery is held out, never the base; a named size is honoured; none holds
    /// out nothing.</summary>
    [Fact]
    public void TheHeldOutSize_IsTheMiddleOne_NeverTheBase_UnlessNamed()
    {
        var (_, doc, data) = SyntheticSwitchFamily.Document(SyntheticSwitchFamily.Sizes, ColdFet);
        Assert.Equal(new DeviceSize(4, 75e-6), DeviceSizes.HeldOut(doc, data));
        Assert.Equal(new DeviceSize(2, 25e-6), DeviceSizes.HeldOut(doc with { Family = new CmcFamily { HeldOut = "2x25um" } }, data));
        Assert.Null(DeviceSizes.HeldOut(doc with { Family = new CmcFamily { HeldOut = CmcFamily.None } }, data));
    }

    /// <summary>R-mcfam-3: three noiseless sizes, nothing held out — the joint fit chooses every rule the truth used and
    /// lands on its base values. ~15 s: every trial point evaluates the network once per size.</summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public void ThreeSizes_TheJointFitChoosesEveryRule()
    {
        DeviceSize[] sizes = [SyntheticSwitchFamily.Base, new(2, 50e-6), new(4, 100e-6)];   // N alone, then W alone
        var (cmc, doc, data) = SyntheticSwitchFamily.Document(sizes, ColdFet with { Starts = 1 }, noise: 0, heldOut: CmcFamily.None,
                                                              freqs: [2e9, 15e9, 30e9, 50e9]);
        var r = NetworkFit.Run(cmc, doc, data);
        foreach (string line in r.FamilyLines) output.WriteLine(line);
        foreach (var (name, (truth, rule)) in SyntheticSwitchFamily.Truth)
        {
            output.WriteLine($"{name}: {r.Values[name]:G5} (truth {truth:G5}), rule {r.Rules![name]} (truth {rule})");
            Assert.Equal(rule, r.Rules![name]);
            Assert.True(Math.Abs(r.Values[name] / truth - 1) < 0.01, $"{name}: {r.Values[name]:G5} against {truth:G5}");
        }
    }

    /// <summary>R-mcfam-9: a validation over several sizes reads one block per size and a summary row per size, the
    /// held-out size marked; one size reads as it always did.</summary>
    [Fact]
    public void AValidationOverSeveralSizes_ReadsOneBlockAndOneRowPerSize()
    {
        ValidationItem Item(string set, bool pass, DeviceSize? z = null, bool held = false) =>
            new(set, ValidationKind.SParams, pass, $"S {set}: |ΔS| median 0.001 {(pass ? "✓" : "✗")}", new DataSet(), "")
            {
                Metrics = [new("|ΔS| median", 0.001, 0.01, "")], Size = z, HeldOut = held,
            };
        var one = new ValidationResult("m.cmodel", [Item("a", true)], []);
        Assert.Equal(["S a: |ΔS| median 0.001 ✓"], one.Lines);
        Assert.Empty(one.SizeTable);

        var family = new ValidationResult("m.cmodel",
            [Item("big", false, new(8, 100e-6)), Item("base", true, new(4, 50e-6)), Item("mid", true, new(4, 75e-6), held: true)], []);
        foreach (string line in family.Lines) output.WriteLine(line);
        Assert.Equal(
            ["4 × 50 µm S base |ΔS| median 0.001 ✓ ✓", "4 × 75 µm (held out) S mid |ΔS| median 0.001 ✓ ✓",
             "8 × 100 µm S big |ΔS| median 0.001 ✗ ✗"], family.SizeTable);
        Assert.Equal(["4x50um", "4x75um", "8x100um"], family.SizeRows.Select(r => r.Size.Key));      // the CLI files rows by these
        Assert.Equal([true, true, false], family.SizeRows.Select(r => r.Passed));
        Assert.Contains("4 × 75 µm (held out):", family.Lines);
        Assert.Contains("  S mid: |ΔS| median 0.001 ✓", family.Lines);
    }

    /// <summary>A report's Charge and C–V sections read one size's capacitances in a family: the base's, or the best-measured
    /// size when the base has none. Every size pooled made an interpolant that never settled (an hour; a NaN).</summary>
    [Fact]
    public void TheReportsCharges_ReadOneSize_TheBaseOrTheBestMeasured()
    {
        var (_, doc, data) = SyntheticSwitchFamily.Document([SyntheticSwitchFamily.Base, new(8, 100e-6)], ColdFet, heldOut: CmcFamily.None);
        static DataSet Set(DeviceSize z, int points)
        {
            var axis = new Axis("point", [.. Enumerable.Range(0, points).Select(p => (double)p)]);
            var ds = new DataSet();
            ds.Add("C11", new DataCube([axis], [.. Enumerable.Repeat(1e-13, points)]));
            ds.Add("Excluded", new DataCube([axis], new double[points]));
            ds.Add(DeviceSizes.FingersCube, new DataCube([axis], [.. Enumerable.Repeat((double)z.Fingers, points)]));
            ds.Add(DeviceSizes.WidthCube, new DataCube([axis], [.. Enumerable.Repeat(z.UnitWidth, points)]));
            return ds;
        }
        var both = new IntrinsicResult(new Dictionary<string, DataSet>
        {
            ["sw4x50"] = Set(SyntheticSwitchFamily.Base, 3), ["sw8x100"] = Set(new(8, 100e-6), 5),
        }, []);

        var (one, size) = ModelValidationReport.OneSize(doc, data, both);
        Assert.True(size!.Same(SyntheticSwitchFamily.Base));
        Assert.Equal([0.0, 0, 0], one.Sets["sw4x50"]["Excluded"].RealValues);
        Assert.Equal([1.0, 1, 1, 1, 1], one.Sets["sw8x100"]["Excluded"].RealValues);
        Assert.All(both.Sets["sw8x100"]["Excluded"].RealValues, v => Assert.Equal(0.0, v));     // the cached data is untouched

        var noBase = new IntrinsicResult(new Dictionary<string, DataSet> { ["sw8x100"] = Set(new(8, 100e-6), 5) }, []);
        Assert.True(ModelValidationReport.OneSize(doc, data, noBase).Size!.Same(new(8, 100e-6)));
    }
}

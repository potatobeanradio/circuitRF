using System.Numerics;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Tests.Composed;
using static CircuitRF.Engine.Tests.Composed.ComposedFetEquivalenceTests;

namespace CircuitRF.Engine.Tests.Composed;

/// <summary>brief-modelcomposer-1 R-mc1-7 (D9): <c>N = 2·N0</c> is the hand-scaled netlist, and a
/// finger count that is not a whole number is refused.</summary>
public sealed class PeripheryScalingTests
{
    private static readonly string ModelPath = ComposedTestModels.WriteTemp(ComposedTestModels.Model(n0: 4));

    [Fact]
    public void TwiceTheBaseFingers_EqualsTheHandScaledNetlist()
    {
        // Core doubled, perFinger doubled, perFingerInverse halved, fixed unchanged.
        string composed = $"ComposedFET:X1 g d 0 File=\"{ModelPath}\" N=8\n";
        string byHand   = ComposedTestModels.SddGlobals
                        + ComposedTestModels.ReferenceCell("ref", coreScale: 2, resistorScale: 0.5, innerCapScale: 2)
                        + "ref:X1 g d 0\n";

        var a = Dc(Bench(-0.6, 6) + composed);
        var b = Dc(Bench(-0.6, 6) + byHand);
        foreach (string node in (string[])["X1.gi", "X1.di", "X1.si"])
            Assert.True(Math.Abs(a[node] - b[node]) <= 1e-12 * Math.Max(Math.Abs(b[node]), 1e-3), $"{node}: {a[node]:R} vs {b[node]:R}");

        double[] f = [1e9, 10e9];
        var sa = Sp(Bench(-0.6, 6) + composed, f);
        var sb = Sp(Bench(-0.6, 6) + byHand, f);
        for (int k = 0; k < f.Length; k++)
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    Assert.True(((Complex)sa[k, i, j] - (Complex)sb[k, i, j]).Magnitude < 1e-9);

        // And the netlist holds the numbers simulated: rg halved, Cpgi doubled, Lg untouched.
        var nl = Elaborate(Bench(-0.6, 6) + composed);
        double Value(string path, string p) => nl.Components.Single(c => c.InstancePath == path).Parameters[p].AsReal();
        Assert.Equal(2.6, Value("X1.rg", "R"), 1e-15);
        Assert.Equal(9.8e-15, Value("X1.C2", "C"), 1e-27);
        Assert.Equal(39.5e-12, Value("X1.L1", "L"), 1e-24);
    }

    /// <summary>
    /// PK-6 R-pk6-1: a device of a size between two measured ones — 6 fingers of 100 µm from a model measured at 4 × 125 µm —
    /// is the hand-scaled netlist: the core × N·W/(N0·W0) = 1.2, the gate resistor × W·N0/(W0·N), the access resistors
    /// × N0·W0/(N·W), the inner capacitors × N·W/(N0·W0), the rest unchanged.
    /// </summary>
    [Fact]
    public void AFingerCountAndUnitWidthBetweenSizes_EqualsTheHandScaledNetlist()
    {
        var model = ComposedTestModels.Model(n0: 4) with
        {
            Network = new Core.Devices.Composed.ExtrinsicNetwork(ComposedTestModels.GanNetwork,
            [
                new("rg", Core.Devices.Composed.PeripheryScaling.PerWidthPerFingerInverse),
                new("rd", Core.Devices.Composed.PeripheryScaling.PerPeripheryInverse),
                new("rs", Core.Devices.Composed.PeripheryScaling.PerPeripheryInverse),
                new("Cpgi", Core.Devices.Composed.PeripheryScaling.PerPeriphery),
                new("Cpdi", Core.Devices.Composed.PeripheryScaling.PerPeriphery),
                new("Cpdgi", Core.Devices.Composed.PeripheryScaling.PerPeriphery),
            ]),
        };
        string path = ComposedTestModels.WriteTemp(model, "family.cmodel");
        const double periphery = 6.0 * 100 / (4 * 125);
        string composed = $"ComposedFET:X1 g d 0 File=\"{path}\" N=6 W=100 um\n";
        string byHand   = ComposedTestModels.SddGlobals
                        + ComposedTestModels.ReferenceCell("ref", coreScale: periphery, resistorScale: 1 / periphery,
                                                           innerCapScale: periphery, gateResistorScale: 100.0 / 125 * 4 / 6)
                        + "ref:X1 g d 0\n";

        var a = Dc(Bench(-0.6, 6) + composed);
        var b = Dc(Bench(-0.6, 6) + byHand);
        foreach (string node in (string[])["X1.gi", "X1.di", "X1.si"])
            Assert.True(Math.Abs(a[node] - b[node]) <= 1e-12 * Math.Max(Math.Abs(b[node]), 1e-3), $"{node}: {a[node]:R} vs {b[node]:R}");

        double[] f = [1e9, 10e9];
        var sa = Sp(Bench(-0.6, 6) + composed, f);
        var sb = Sp(Bench(-0.6, 6) + byHand, f);
        for (int k = 0; k < f.Length; k++)
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    Assert.True(((Complex)sa[k, i, j] - (Complex)sb[k, i, j]).Magnitude < 1e-9);
    }

    /// <summary>
    /// The width rules: from a model at 4 × 125 µm with a width offset of 5 µm, 6 × 100 µm takes the access resistors ×
    /// 4·130/(6·105) (the core's own effective periphery, inverted), the inner capacitor × N·(W+ΔW)/(N0·(W0+ΔW)) = 6·105/(4·130),
    /// and Ld × W/W0 = 0.8 whatever the finger count. Each number is the elaborated netlist's.
    /// </summary>
    [Fact]
    public void TheWidthRules_ReadTheUnitWidthAndTheModelsWidthOffset()
    {
        var model = ComposedTestModels.Model(n0: 4) with
        {
            BasePeriphery = new Core.Devices.Composed.BasePeriphery(4, "125 um", "5 um"),
            Network = new Core.Devices.Composed.ExtrinsicNetwork(ComposedTestModels.GanNetwork,
            [
                new("rd", Core.Devices.Composed.PeripheryScaling.PerEffectivePeripheryInverse),
                new("rs", Core.Devices.Composed.PeripheryScaling.PerEffectivePeripheryInverse),
                new("Cpdi", Core.Devices.Composed.PeripheryScaling.PerEffectivePeriphery),
                new("Ld", Core.Devices.Composed.PeripheryScaling.PerWidth),
            ]),
        };
        string path = ComposedTestModels.WriteTemp(model, "width-rules.cmodel");
        var nl = Elaborate(Bench(-0.6, 6) + $"ComposedFET:X1 g d 0 File=\"{path}\" N=6 W=100 um\n");
        double Value(string inst, string p) => nl.Components.Single(c => c.InstancePath == inst).Parameters[p].AsReal();
        const double effective = 6.0 * 105 / (4 * 130);
        Assert.Equal(9.2 / effective, Value("X1.rd", "R"), 1e-12);
        Assert.Equal(6.6 / effective, Value("X1.rs", "R"), 1e-12);
        Assert.Equal(21e-15 * effective, Value("X1.C5", "C"), 1e-27);
        Assert.Equal(46.4e-12 * 0.8, Value("X1.L2", "L"), 1e-24);
        Assert.Equal(5.2, Value("X1.rg", "R"), 1e-12);
    }

    [Fact]
    public void ANonIntegerFingerCount_IsRefused()
    {
        var ex = Assert.Throws<ParameterRefusalException>(
            () => Elaborate(Bench(-0.6, 6) + $"ComposedFET:X1 g d 0 File=\"{ModelPath}\" N=2.5\n"));
        Assert.Contains("finger count", ex.Message);
        Assert.Contains("X1", ex.Message);
    }
}

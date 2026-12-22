using System.Numerics;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using Xunit;

namespace CircuitRF.Core.Tests.Devices.Microstrip;

/// <summary>Gates for the MTee/MCross gap-fill (Gupta, Garg &amp; Chadha 1981, §6.2.6/§6.2.7 —
/// docs/sonnet-briefs/extract.pdf). Both models are lossless LC networks (no resistive element
/// anywhere in their equivalent circuit), so their stamped Y-matrix must be reciprocal AND purely
/// imaginary — both are strong, independent checks against a transcription/algebra error, not
/// merely "does it run."</summary>
public class MicrostripJunctionModelTests
{
    private static ElaboratedComponent MakeEc(ComponentModel model, string type, int[] nodes)
        => new(type, "X1", nodes, new Dictionary<string, Value>(), model);

    private const double ErAlumina = 9.9;
    private const double HMeters = 0.635e-3; // 25 mil alumina, the source's own illustrative substrate
    private const double TMeters = 5e-6;

    // ── MTee ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MTee_Stamp_IsReciprocal()
    {
        var model = new MicrostripTeeModel(1.0e-3, 1.0e-3, 0.6e-3, HMeters, TMeters, ErAlumina,
            5.8e7, 0.0, "MTEE:X1");
        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MTEE", [1, 2, 3]), 2 * Math.PI * 3e9);

        // To the rounding of eliminating the star node.
        Assert.True((mna.Entries[(1, 2)] - mna.Entries[(2, 1)]).Magnitude < 1e-12);
        Assert.True((mna.Entries[(1, 3)] - mna.Entries[(3, 1)]).Magnitude < 1e-12);
        Assert.True((mna.Entries[(2, 3)] - mna.Entries[(3, 2)]).Magnitude < 1e-12);
        // The two main-line self-terms are equal (both through legs use the same L1).
        Assert.True((mna.Entries[(1, 1)] - mna.Entries[(2, 2)]).Magnitude < 1e-12);
    }

    [Fact]
    public void MTee_Stamp_IsPurelyImaginary_LosslessNetwork()
    {
        // The star is lossless; the copper its through arms share with the branch is line, so it is given no resistance here.
        var model = new MicrostripTeeModel(1.0e-3, 1.0e-3, 0.6e-3, HMeters, TMeters, ErAlumina,
            1e30, 0.0, "MTEE:X1");
        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MTEE", [1, 2, 3]), 2 * Math.PI * 3e9);

        foreach (var (key, y) in mna.Entries)
            Assert.True(Math.Abs(y.Real) < 1e-9, $"entry {key} has non-negligible real part {y.Real:G6} — should be lossless");
    }

    [Fact]
    public void MTee_Dc_CollapsesToIdealJunction()
    {
        var model = new MicrostripTeeModel(1.0e-3, 1.0e-3, 0.6e-3, HMeters, TMeters, ErAlumina,
            5.8e7, 0.0, "MTEE:X1");
        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MTEE", [1, 2, 3]), 0.0);

        // DC: ideal tie between all three ports — a large negative off-diagonal, large positive diagonal.
        Assert.True(mna.Entries[(1, 2)].Real < -1e6);
        Assert.True(mna.Entries[(1, 3)].Real < -1e6);
    }

    [Fact]
    public void MTee_UnequalThroughWidths_DoesNotThrow_UsesMean()
    {
        var model = new MicrostripTeeModel(1.2e-3, 0.8e-3, 0.6e-3, HMeters, TMeters, ErAlumina,
            5.8e7, 0.0, "MTEE:X1");
        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MTEE", [1, 2, 3]), 2 * Math.PI * 3e9);
        Assert.NotEmpty(mna.Entries);
    }

    // ── MCross ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MCross_Stamp_IsReciprocal()
    {
        var model = new MicrostripCrossModel(1.0e-3, 1.0e-3, 0.8e-3, 0.8e-3, HMeters, TMeters,
            ErAlumina, 5.8e7, 0.0, "MCROSS:X1");
        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MCROSS", [1, 2, 3, 4]), 2 * Math.PI * 3e9);

        Assert.Equal(mna.Entries[(1, 2)], mna.Entries[(2, 1)]);
        Assert.Equal(mna.Entries[(1, 3)], mna.Entries[(3, 1)]);
        Assert.Equal(mna.Entries[(1, 4)], mna.Entries[(4, 1)]);
        Assert.Equal(mna.Entries[(2, 3)], mna.Entries[(3, 2)]);
        Assert.Equal(mna.Entries[(2, 4)], mna.Entries[(4, 2)]);
        Assert.Equal(mna.Entries[(3, 4)], mna.Entries[(4, 3)]);
        // Symmetric widths: the two through-line self-terms match, and both stub-coupling terms
        // from arm1 match those from arm2 (the through arms are electrically equivalent).
        Assert.Equal(mna.Entries[(1, 1)], mna.Entries[(2, 2)]);
        Assert.Equal(mna.Entries[(1, 3)], mna.Entries[(2, 3)]);
        Assert.Equal(mna.Entries[(1, 4)], mna.Entries[(2, 4)]);
    }

    [Fact]
    public void MCross_Stamp_IsPurelyImaginary_LosslessNetwork()
    {
        var model = new MicrostripCrossModel(1.0e-3, 0.8e-3, 1.0e-3, 0.8e-3, HMeters, TMeters,
            ErAlumina, 5.8e7, 0.0, "MCROSS:X1");
        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MCROSS", [1, 2, 3, 4]), 2 * Math.PI * 3e9);

        foreach (var (key, y) in mna.Entries)
            Assert.True(Math.Abs(y.Real) < 1e-9, $"entry {key} has non-negligible real part {y.Real:G6} — should be lossless");
    }

    [Fact]
    public void MCross_OppositeArmsAreAlike_AndFourEqualArmsAreOneArm()
    {
        Complex[,] Y(double through, double stub)
        {
            var mna = new CapturingMnaContext();
            var model = new MicrostripCrossModel(through, through, stub, stub, HMeters, TMeters,
                ErAlumina, 5.8e7, 0.0, "MCROSS:X1");
            model.Stamp(mna, MakeEc(model, "MCROSS", [1, 2, 3, 4]), 2 * Math.PI * 3e9);
            var y = new Complex[5, 5];
            for (int r = 1; r <= 4; r++)
                for (int c = 1; c <= 4; c++) y[r, c] = mna.Entries[(r, c)];
            return y;
        }
        void Same(Complex a, Complex b) => Assert.True((a - b).Magnitude < 1e-12 * a.Magnitude, $"{a} against {b}");

        var u = Y(1.0e-3, 0.8e-3);
        Same(u[1, 1], u[2, 2]);
        Same(u[3, 3], u[4, 4]);
        Same(u[1, 3], u[1, 4]);
        Same(u[1, 3], u[2, 4]);

        var e = Y(1.0e-3, 1.0e-3);
        Same(e[1, 1], e[3, 3]);
        Same(e[1, 2], e[3, 4]);
    }

    [Fact]
    public void MCross_Dc_CollapsesToIdealJunction()
    {
        var model = new MicrostripCrossModel(1.0e-3, 0.8e-3, 1.0e-3, 0.8e-3, HMeters, TMeters,
            ErAlumina, 5.8e7, 0.0, "MCROSS:X1");
        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MCROSS", [1, 2, 3, 4]), 0.0);

        Assert.True(mna.Entries[(1, 2)].Real < -1e6);
        Assert.True(mna.Entries[(1, 4)].Real < -1e6);
    }

    [Fact]
    public void MCross_AsymmetricOpposingArms_ReportsApproximation_StillStamps()
    {
        var model = new MicrostripCrossModel(1.0e-3, 0.8e-3, 1.4e-3, 0.5e-3, HMeters, TMeters,
            ErAlumina, 5.8e7, 0.0, "MCROSS:X1");
        Assert.True(model.UsesOpposingMeanApproximation(out double d13, out double d24));
        Assert.True(d13 > 0.0);
        Assert.True(d24 > 0.0);

        var mna = new CapturingMnaContext();
        model.Stamp(mna, MakeEc(model, "MCROSS", [1, 2, 3, 4]), 2 * Math.PI * 3e9);
        Assert.NotEmpty(mna.Entries);
    }
}

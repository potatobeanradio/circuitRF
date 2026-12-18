using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;
using CircuitRF.Engine;
using CircuitRF.Engine.Dpd;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Engine.Tests.Dpd;

/// <summary>Parametric sweeps around a dpd analysis: settings written as variables, and points on different axes stacked.</summary>
public class DpdSweepTests
{
    private static DpdAnalysis Dpd(params (string K, string V)[] kv) =>
        new DpdAnalysis("DPD1").With(kv.Select(x => new KeyValuePair<string, string>(x.K, x.V)));

    private static readonly Dictionary<string, Value> Globals = new() { ["order"] = new Value(11.0), ["Pset"] = new Value(28.5) };

    [Fact]
    public void NumericKeys_TakeExpressionsOfTheBenchVariables()
    {
        var r = DpdRunner.Resolve(Dpd(("K", "order"), ("Pout", "Pset+1"), ("Drive", "pout"), ("Rate", "auto"), ("M", "2"), ("CorrectionBW", "100MHz")), Globals);
        Assert.Equal("11", r.Get("K"));
        Assert.Equal("29.5", r.Get("Pout"));
        Assert.Equal("pout", r.Get("Drive"));
        Assert.Equal("auto", r.Get("Rate"));
        Assert.Equal("2", r.Get("M"));
        Assert.Equal("100000000", r.Get("CorrectionBW"));                           // a number with its unit
    }

    [Fact]
    public void WordKeysAreNotEvaluated_AndAPlainDirectiveIsReturnedAsIs()
    {
        var a = Dpd(("Model", "GMP"), ("Envelope", "order"), ("CorrectionBW", "full"), ("TxDacBits", "off"));
        Assert.Same(a, DpdRunner.Resolve(a, Globals));
    }

    [Fact]
    public void AnUnknownVariableIsRefusedWithTheKeyNamed()
    {
        var ex = Assert.Throws<DpdRefusalException>(() => DpdRunner.Resolve(Dpd(("K", "ordr")), Globals));
        Assert.Equal("dpd.value.bad", ex.Diagnostic.Id);
        Assert.Contains("K=ordr", ex.Message);
    }

    private static DataSet Point(double top, int freqs, int iterations, bool coeffs, double pcomp)
    {
        var ds = new DataSet();
        double[] f = [.. Enumerable.Range(0, freqs).Select(i => -top + 2 * top * i / (freqs - 1))];
        ds.Add("PSD", new DataCube([new Axis("state", [0, 1]), new Axis("freq", f, "Hz")], [.. f, .. f.Select(v => 2 * v)]) { Unit = "dBm/Hz" });
        ds.Add("ACPR1_iter", new DataCube([new Axis("iteration", [.. Enumerable.Range(0, iterations).Select(i => (double)i)])],
                                          [.. Enumerable.Range(0, iterations).Select(i => -20.0 - i)]));
        if (coeffs) ds.Add("Coeffs", new DataCube([new Axis("term", [0, 1])], [Complex.One, Complex.ImaginaryOne]));
        ds.Add("__DpdPcomp_dBm", DataCube.Scalar(pcomp));
        return ds;
    }

    [Fact]
    public void PointsOnDifferentAxes_AreStackedOnOne()
    {
        var aligned = DpdStack.Align([Point(10, 21, 3, true, 39), null, Point(20, 21, 5, false, 40)]);
        Assert.Null(aligned[1]);
        var s = DataSet.StackSweepAxis(new Axis("p", [1, 2]), [aligned[0], aligned[2]]);

        // freq: the finest spacing (1) over the widest span (-20..20); the curve is linear, so it reads back exactly
        var psd = s["PSD"];
        Assert.Equal([2, 2, 41], psd.Axes.Select(a => a.Length));
        double At(int p, int st, double f) => psd.RealValues[(p * 2 + st) * 41 + (int)Math.Round(f + 20)];
        Assert.Equal(7, At(0, 0, 7), 9);
        Assert.Equal(-6, At(0, 1, -3), 9);
        Assert.True(double.IsNaN(At(0, 0, 15)));
        Assert.Equal(15, At(1, 0, 15), 9);

        // iterations: the longest, NaN past a shorter point's end
        var it = s["ACPR1_iter"];
        Assert.Equal([2, 5], it.Axes.Select(a => a.Length));
        Assert.Equal(-22, it.RealValues[2]);
        Assert.True(double.IsNaN(it.RealValues[3]));
        Assert.Equal(-24, it.RealValues[9]);

        // a cube one point does not have, and a scalar read over the sweep
        Assert.True(double.IsNaN(s["Coeffs"].ComplexValues[2].Real));
        Assert.Equal([39.0, 40.0], s["DpdPcomp_dBm"].RealValues.ToArray());
    }

    [Fact]
    public void PointsOnTheSameAxes_AreLeftAlone()
    {
        var a = Point(10, 21, 3, true, 39);
        var r = DpdStack.Align([a, Point(10, 21, 3, true, 40)]);
        Assert.Same(a["PSD"], r[0]["PSD"]);
    }
}

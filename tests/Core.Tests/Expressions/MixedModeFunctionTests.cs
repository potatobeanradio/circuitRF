using System;
using System.Collections.Generic;
using System.Numerics;
using CircuitRF.Core.Expressions;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Core.Tests.Expressions;

/// <summary>
/// sdd/scc/sdc/scd on two matched, uncoupled through lines 1→3 and 2→4 whose transmissions T1 and T2 differ
/// (a skewed differential pair): pairs (1, 2) in and (3, 4) out give Sdd21 = Scc21 = (T1 + T2)/2 and
/// Sdc21 = Scd21 = (T1 − T2)/2.
/// </summary>
public class MixedModeFunctionTests
{
    [Fact]
    public void ASkewedPairOfLinesGivesTheClosedForm()
    {
        double[] f = [1e9, 2e9];
        var data = new Complex[f.Length * 16];
        var t1 = new Complex[f.Length];
        var t2 = new Complex[f.Length];
        for (int k = 0; k < f.Length; k++)
        {
            t1[k] = Complex.FromPolarCoordinates(0.9, -0.7 * k - 0.3);
            t2[k] = Complex.FromPolarCoordinates(0.8, -0.7 * k - 0.6);
            int o = k * 16;
            data[o + 0 * 4 + 2] = data[o + 2 * 4 + 0] = t1[k];
            data[o + 1 * 4 + 3] = data[o + 3 * 4 + 1] = t2[k];
        }
        var ports = new Axis("i", [1.0, 2, 3, 4]);
        var ds = new DataSet();
        ds.Add("S", new DataCube([new Axis("freq", f, "Hz"), ports, new Axis("j", [1.0, 2, 3, 4])], data));
        ds.Add("Z0", DataSetBuilder.BuildZ0Cube([new(50, 0), new(50, 0), new(50, 0), new(50, 0)]));
        var ev = new Evaluator(new MeasurementContext(new Dictionary<string, DataSet> { ["SP1"] = ds }));

        Complex[] At(string fn) => ev.Eval($"{fn}(SP1.S, 1, 2, 3, 4)[:, 2, 1]", new Scope("t")).AsCube().ComplexValues;
        var sdd = At("sdd"); var scc = At("scc"); var sdc = At("sdc"); var scd = At("scd");
        for (int k = 0; k < f.Length; k++)
        {
            Assert.True((sdd[k] - (t1[k] + t2[k]) / 2).Magnitude < 1e-12);
            Assert.True((scc[k] - (t1[k] + t2[k]) / 2).Magnitude < 1e-12);
            Assert.True((sdc[k] - (t1[k] - t2[k]) / 2).Magnitude < 1e-12);
            Assert.True((scd[k] - (t1[k] - t2[k]) / 2).Magnitude < 1e-12);
        }
    }
}

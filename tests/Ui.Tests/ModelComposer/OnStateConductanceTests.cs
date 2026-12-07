using System.Globalization;
using System.Numerics;
using CircuitRF.Design.Modeling;
using CircuitRF.Engine.Modeling;
using CircuitRF.Engine.Modeling.Ann;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief MC-FAM gate (c), R-mcfam-7: a switch whose DC sweep steps past its linear region leaves the on-resistance — the
/// slope of Id by vds at Vds = 0 — to the fit's guess; the S at Vds = 0 sees it directly, and with
/// <c>SConductance</c> the current fit takes it as a derivative target.
/// </summary>
public sealed class OnStateConductanceTests(ITestOutputHelper output)
{
    // An Angelov drain current, written from the law's published form, with a knee at ~0.1 V: Alpha = 10 /V.
    private static readonly Dictionary<string, double> Truth = new(StringComparer.Ordinal)
    {
        ["Ipk"] = 0.05, ["Vpk"] = -0.6, ["P1"] = 1.8, ["P2"] = 0.25, ["P3"] = -0.12, ["Alpha"] = 10, ["Lambda"] = 0.04,
    };

    private static double Psi(IReadOnlyDictionary<string, double> p, double vgs)
    {
        double x = vgs - p["Vpk"];
        return p["P1"] * x + p["P2"] * x * x + p["P3"] * x * x * x;
    }

    private static double Id(IReadOnlyDictionary<string, double> p, double vgs, double vds) =>
        p["Ipk"] * (1 + Math.Tanh(Psi(p, vgs))) * (1 + p["Lambda"] * vds) * Math.Tanh(p["Alpha"] * vds);

    /// <summary>The on-resistance at <paramref name="vgs"/>: 1 / (∂Id/∂vds at vds = 0).</summary>
    private static double Ron(IReadOnlyDictionary<string, double> p, double vgs) =>
        1 / (p["Ipk"] * (1 + Math.Tanh(Psi(p, vgs))) * p["Alpha"]);

    private static readonly double[] OnVgs = [-0.4, -0.2, 0, 0.2, 0.4];

    [Fact]
    public void TheOnStateTarget_PinsTheOnResistance_TheDcAloneDoesNot()
    {
        double without = WorstRonError(false), with = WorstRonError(true);
        output.WriteLine($"worst on-resistance error over Vgs {string.Join(", ", OnVgs)} V: without the target {100 * without:0.##} %, with it {100 * with:0.###} %");
        Assert.True(without > 0.10, $"without the target the on-resistance is already within {100 * without:0.##} %");
        Assert.True(with < 0.01, $"with the target the on-resistance is off by {100 * with:0.###} %");
    }

    /// <summary>On an ANN's derivative term each on-state target weighs one DC point: m of them beside n DC points carry m/n
    /// of the value term's weight, and RF Gm/Gds rows already there keep theirs. Added as they came, they carried as much as
    /// every DC point together, and a seven-size Id trained to its conductances and gave up its currents.</summary>
    [Fact]
    public void OnAnAnn_EachOnStateTarget_WeighsOneDcPoint()
    {
        var on = new CurrentFit.OnStateTargets([[0.0, 0.0], [0.2, 0.0]], [0.4, 0.5]);
        const int n = 1000;

        var (alone, w) = CurrentFit.WithOnState(null, on, n);
        Assert.Equal(2.0 / n, w, 12);
        Assert.All(alone.Weights!, r => Assert.Equal(0, r[0]));

        var rf = new AnnDerivativeData([[-1.0, 1.0], [-0.5, 2.0], [0.0, 3.0]], [0, 1], [[0.1, 0.01], [0.2, 0.02], [0.3, 0.03]]);
        var (both, wb) = CurrentFit.WithOnState(rf, on, n);
        double[] share = [.. both.Weights!.Select(r => wb * r.Sum() / both.Weights!.Sum(q => q.Sum()))];
        Assert.Equal(1.0, share[..3].Sum(), 12);          // the RF rows: as they were
        Assert.Equal(2.0 / n, share[3..].Sum(), 12);       // the on-state rows: two DC points' worth
    }

    private double WorstRonError(bool target)
    {
        // DC: Vds steps of 1 V, past a linear region a tenth of that wide.
        var dcPoints = new List<BiasPoint>();
        for (double vgs = -2.0; vgs <= 0.401; vgs += 0.2)
            foreach (double vds in (double[])[0, 1, 2, 3, 4, 5, 6])
                dcPoints.Add(new BiasPoint(string.Create(CultureInfo.InvariantCulture, $"{vgs:F1}_{vds}"), vgs, vds, double.NaN, Id(Truth, vgs, vds)));
        var dc = new NormalisedData { Points = dcPoints };
        var dcSet = new CmcDataSet
        {
            Name = "dc", Kind = DataSetKind.SimulatedTables, Sources = ["dc.npy"],
            Conditions = new DataConditions { ReferencePlane = ReferencePlane.Intrinsic },
            Import = new ImportSettings { Format = ImportSettings.Npy, Arrays = new Dictionary<string, string> { ["vgs"] = "vgs", ["vds"] = "vds", ["id"] = "id" } },
        };

        // S at Vds = 0: the on states, and one near threshold (still conducting well above its drain susceptance).
        double[] freqs = [0.5e9, 1e9, 2e9, 5e9];
        const double cgs = 0.2e-12, cgd = 0.2e-12, cds = 0.05e-12;
        var sPoints = new List<BiasPoint>();
        var s = new List<Complex>();
        foreach (double vgs in (double[])[-2.0, .. OnVgs])
        {
            sPoints.Add(new BiasPoint(string.Create(CultureInfo.InvariantCulture, $"{vgs:F1}_0"), vgs, 0, double.NaN, 0));
            double gds = 1 / Ron(Truth, vgs);
            foreach (double f in freqs)
            {
                var jw = new Complex(0, 2 * Math.PI * f);
                var y = new C2(jw * (cgs + cgd), -jw * cgd, -jw * cgd, gds + jw * (cgd + cds));
                var m = NetworkAlgebra.YToS(y, 50);
                s.AddRange([m.A, m.B, m.C, m.D]);
            }
        }
        var sp = new NormalisedData { Points = sPoints, Ports = 2, FrequenciesHz = freqs, S = [.. s], Z0 = 50 };
        var sSet = new CmcDataSet
        {
            Name = "sp", Kind = DataSetKind.SParams, Sources = ["sp.s2p"],
            Conditions = new DataConditions { ReferencePlane = ReferencePlane.Intrinsic },
            Import = new ImportSettings { Format = ImportSettings.Touchstone, Pattern = "{vgs}_{vds}", PatternSource = "name" },
        };

        var doc = new CmcDocument { Kind = CmcKind.Active, DataSets = [dcSet, sSet] };
        var pads = PadDeembedding.Load(PadsSettings.None, ".");
        var intrinsic = new IntrinsicResult(new Dictionary<string, DataSet>
        {
            ["dc"] = IntrinsicExtraction.Compute(dcSet, dc, pads, null, null, null, []),
            ["sp"] = IntrinsicExtraction.Compute(sSet, sp, pads, null, null, null, []),
        }, []);
        var settings = CurrentFitSettings.Default with
        {
            DataSets = ["dc"], SConductance = target,
            Id = new CurrentConstituentSettings { Method = CurrentMethod.Equation, Template = CurrentTemplates.Angelov },
        };
        var fit = CurrentFit.Run(doc, new Dictionary<string, NormalisedData> { ["dc"] = dc, ["sp"] = sp }, intrinsic, settings);
        foreach (string line in fit.Record.Report.Where(l => l.Contains("conductance", StringComparison.Ordinal))) output.WriteLine(line);
        var got = fit.Record.Id.Parameters.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        output.WriteLine($"{(target ? "with" : "without")}: Alpha {got["Alpha"]:G5} (truth {Truth["Alpha"]})");
        return OnVgs.Max(v => Math.Abs(Ron(got, v) / Ron(Truth, v) - 1));
    }
}

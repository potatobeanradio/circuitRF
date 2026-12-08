using CircuitRF.Design.Modeling;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

public sealed class SharedGateDiodeTests(ITestOutputHelper output)
{
    /// <summary>A symmetric gate, one diode with a reverse breakdown at each end: 36 forward points, 400 points of microamp
    /// breakdown current and 1,300 points of nanoamp leakage with noise of either sign. From a start where the diode does
    /// not conduct, one search stays there; the shared diode's fit, restarted from the forward and the reverse points,
    /// carries both the forward current and the breakdown.</summary>
    [Fact]
    public void SharedDiode_CarriesTheForwardCurrent_FromAStartWhereItDoesNotConduct()
    {
        const double vt = 0.025692579120652998, isat = 1e-10, n = 3, ib = 4e-9, vb = 1;
        double Junction(double v) => isat * (Math.Exp(v / (n * vt)) - 1) - ib * (Math.Exp(-v / vb) - 1);
        double Truth(double vgs, double vds) => Junction(vgs) + Junction(vgs - vds);
        var rng = new Random(1);
        var x = new List<double[]>(); var ig = new List<double>();
        for (int k = 0; k < 36; k++) { double v = 0.35 + 0.0125 * k; x.Add([v, 0]); ig.Add(Truth(v, 0)); }
        for (int k = 0; k < 400; k++) { double vgs = -4 + rng.NextDouble(), vds = 1.5 + 2.5 * rng.NextDouble(); x.Add([vgs, vds]); ig.Add(Truth(vgs, vds)); }
        for (int k = 0; k < 1300; k++)
        {
            double vgs = -2 + 2 * rng.NextDouble(), vds = 2 * rng.NextDouble();
            x.Add([vgs, vds]); ig.Add(Truth(vgs, vds) + 2e-8 * (2 * rng.NextDouble() - 1));
        }
        double[][] xa = [.. x]; double[] y = [.. ig];

        var tpl = CurrentTemplates.Find(CurrentTemplates.Diode)!;
        var (e, p) = CurrentFit.SharedDiode([tpl.IgGs!, tpl.IgGd!],
            tpl.Parameters(new TemplateData([.. xa.Select(r => r[0])], [.. xa.Select(r => r[1])], y, 25)));
        p = [.. p.Select(q => q.Name == "Is" ? q with { Start = 4.7e-23 } : q.Name == "N" ? q with { Start = 2.7 } : q)];
        string total = $"({e[0]})+({e[1]})";
        var terms = new List<EquationTerm> { new(total, xa, y, CurrentFit.SharedWeights(y, CurrentFitSettings.Default)) };
        string alg = CurrentConstituentSettings.DefaultAlgorithm;
        Func<double[], (double F, double Dg, double Dd)> F(EquationFitResult r) => EquationFit.Function(total, r.Values, "Ig", EquationFit.VoltageInputs);

        var once = EquationFit.Fit(terms, p, alg, 1, "Ig", null, EquationFit.VoltageInputs);
        var shared = CurrentFit.FitShared(terms, p, xa, y, alg, 1, "Ig", null, EquationFit.VoltageInputs);
        output.WriteLine($"at 0.8 V: one search {F(once)([0.8, 0]).F:G3} A, shared fit {F(shared)([0.8, 0]).F:G3} A, truth {Truth(0.8, 0):G3} A; " +
                         $"at vgs −4, vds 4: shared {F(shared)([-4, 4]).F:G3} A, truth {Truth(-4, 4):G3} A; " +
                         string.Join(" ", shared.Values.Select(kv => $"{kv.Key} {kv.Value:G3}")));

        Assert.True(F(once)([0.8, 0]).F < 1e-2 * Truth(0.8, 0), "the start no longer traps one search: the test shows nothing");
        Assert.InRange(F(shared)([0.8, 0]).F / Truth(0.8, 0), 0.8, 1.25);
        Assert.InRange(F(shared)([-4, 4]).F / Truth(-4, 4), 0.8, 1.25);
    }
}

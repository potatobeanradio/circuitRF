using CircuitRF.Design.Modeling;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

public sealed class SharedGateDiodeTests(ITestOutputHelper output)
{
    /// <summary>A symmetric gate: 36 forward points of one diode, under 400 points of microamp reverse current that rises
    /// steeply with the reverse gate–drain voltage and 1,300 points of nanoamp leakage with noise of either sign. From a
    /// start where the diode does not conduct, one search stays there; the shared diode's fit, restarted from the forward
    /// points, carries the forward current.</summary>
    [Fact]
    public void SharedDiode_CarriesTheForwardCurrent_FromAStartWhereItDoesNotConduct()
    {
        const double vt = 0.025692579120652998, isat = 1e-8, n = 4;
        double Forward(double v) => 2 * isat * (Math.Exp(v / (n * vt)) - 1);
        var rng = new Random(1);
        var x = new List<double[]>(); var ig = new List<double>();
        for (int k = 0; k < 36; k++) { double v = 0.35 + 0.0125 * k; x.Add([v, 0]); ig.Add(Forward(v)); }
        for (int k = 0; k < 400; k++)
        {
            double vgs = -4 + rng.NextDouble(), vds = 1.5 + 2.5 * rng.NextDouble();
            x.Add([vgs, vds]); ig.Add(-1e-6 * Math.Exp(-(vgs - vds) - 5.5));
        }
        for (int k = 0; k < 1300; k++)
        {
            x.Add([-4 + 3 * rng.NextDouble(), 4 * rng.NextDouble()]); ig.Add(-1e-8 + 2e-8 * (2 * rng.NextDouble() - 1));
        }
        double[][] xa = [.. x]; double[] y = [.. ig];

        var tpl = CurrentTemplates.Find(CurrentTemplates.Diode)!;
        var (e, p) = CurrentFit.SharedDiode([tpl.IgGs!, tpl.IgGd!],
            tpl.Parameters(new TemplateData([.. xa.Select(r => r[0])], [.. xa.Select(r => r[1])], y, 25)));
        p = [.. p.Select(q => q.Name == "Is" ? q with { Start = 4.7e-23 } : q.Name == "N" ? q with { Start = 2.7 } : q)];
        string total = $"({e[0]})+({e[1]})";
        var terms = new List<EquationTerm> { new(total, xa, y, CurrentFit.SharedWeights(y, CurrentFitSettings.Default)) };
        string alg = CurrentConstituentSettings.DefaultAlgorithm;
        double At(EquationFitResult r) => EquationFit.Function(total, r.Values, "Ig", EquationFit.VoltageInputs)([0.8, 0]).F;

        var once = EquationFit.Fit(terms, p, alg, 1, "Ig", null, EquationFit.VoltageInputs);
        var shared = CurrentFit.FitShared(terms, p, xa, y, alg, 1, "Ig", null, EquationFit.VoltageInputs);
        output.WriteLine($"at 0.8 V: one search {At(once):G3} A, shared fit {At(shared):G3} A, truth {Forward(0.8):G3} A");

        Assert.True(At(once) < 1e-3 * Forward(0.8), "the start no longer traps one search: the test shows nothing");
        Assert.InRange(At(shared) / Forward(0.8), 0.8, 1.25);
    }
}

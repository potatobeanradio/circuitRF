using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

public sealed class WorstLineTests
{
    /// <summary>Seventeen drain-voltage lines of a gate sweep; the model misses seven points of one of them by 15 % of the set's range
    /// while the set's RMS stays under 2 %. The worst line names it and reads well over the 2 % tolerance.</summary>
    [Fact]
    public void OneMisfitLine_IsNamed_WhereTheSetRmsHidesIt()
    {
        var points = new List<BiasPoint>();
        var model = new List<double>();
        for (int l = 0; l <= 16; l++)
        {
            double vds = 0.25 * l;
            for (int g = 0; g <= 40; g++)
            {
                double vgs = -3 + 0.1 * g;
                double id = 0.1 * Math.Max(0, vgs + 2) * Math.Tanh(2 * vds);
                points.Add(new BiasPoint($"p{points.Count}", vgs, vds, 0, id));
                // Seven points of the 1 V line are 15 % of the set's range low; every other point is exact.
                model.Add(l == 4 && vgs > -0.5 && vgs < 0.3 ? id - 0.15 * 0.3 * Math.Tanh(8.0) : id);
            }
        }
        var nd = new NormalisedData { Points = points };
        var set = new CmcDataSet { Name = "dc", Kind = DataSetKind.DcIv, Sources = ["dc.mdf"], Import = new ImportSettings { Format = ImportSettings.Mdif } };
        var all = Enumerable.Range(0, points.Count).ToArray();

        var (_, setRelative, _) = ModelValidation.Error(all.Select(k => (points[k].Id, model[k])));
        var worst = ModelValidation.WorstLine(set, nd, all, [.. model]);

        Assert.True(setRelative < 0.02, $"{setRelative}");
        Assert.NotNull(worst);
        Assert.Equal("Vds 1 V", worst.Value.Name);
        Assert.True(worst.Value.Relative > 0.04, $"{worst.Value.Relative}");
    }
}

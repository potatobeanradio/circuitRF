using CircuitRF.PaDesign.Plugin;
using Xunit;

namespace CircuitRF.PaDesign.Tests;

public class CovarianceSearchTests
{
    /// <summary>A valley a hundred times longer than it is wide, across all the variables: the search follows it to its end.</summary>
    [Fact]
    public void ItFollowsANarrowValley()
    {
        const int n = 8;
        double[] goal = [.. Enumerable.Range(0, n).Select(i => i % 2 == 0 ? 3.0 : -2.0)];
        double Cost(double[] x) => 1e4 * Enumerable.Range(1, n - 1).Sum(i => Math.Pow(x[i] - goal[i] - (x[i - 1] - goal[i - 1]), 2)) + Math.Pow(x[0] - goal[0], 2);
        var search = new CovarianceSearch(new double[n], 1, 16);
        double least = double.PositiveInfinity;
        for (int g = 0; g < 250; g++)
        {
            double[] cost = [.. search.Ask().Select(Cost)];
            least = Math.Min(least, cost.Min());
            search.Tell(cost);
        }
        Assert.True(least < 1e-3, $"{least}");
    }

    /// <summary>Several trials in one netlist: a value that differs is chosen by the trial's number, one that does not stays a number.</summary>
    [Fact]
    public void TrialsShareANetlist()
    {
        string cnl = "define X (a b)\n  parameters F=1 Vgd=-3\n  La=1\n  Lb=2\nend X\nRFfreq=3E+09\nVg_main=-3.5\n";
        string made = ModuleStep.Together(cnl, [new Dictionary<string, double> { ["La"] = 4, ["Lb"] = 2, ["Vgd"] = -3.1 }, new Dictionary<string, double> { ["La"] = 5, ["Lb"] = 2, ["Vgd"] = -3.2 }]);
        Assert.Contains("  La=if(trial==0,4,5)\n  Lb=2\n", made);
        Assert.Contains("Vgd=if(trial==0,-3.1,-3.2)\n", made);
        Assert.Contains("\ntrial=0\nRFfreq=", made);
        Assert.Contains("Stop=1 Step=1 Inner=SWF", made);
    }
}

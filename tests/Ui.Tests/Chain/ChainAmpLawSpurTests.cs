// The chain budget's Amp compression laws (Model=) and its Mixer spur table (Spurs=). Every expected number is written
// out here from the closed forms, not read back from the budget.

using System;
using System.IO;
using System.Linq;
using CircuitRF.Design.Chain;
using Xunit;

namespace CircuitRF.Ui.Tests.Chain;

public sealed class ChainAmpLawSpurTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-chain-law-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static ChainStage S(string name, string part, params (string K, string V)[] p)
    {
        var s = new ChainStage { Name = name, Part = part };
        foreach (var (k, v) in p) s.Parameters[k] = v;
        return s;
    }

    private ChainBudgetResult Budget(double fHz, double pinDbm, params ChainStage[] stages)
        => ChainBudget.Evaluate(new ChainDesign
        {
            FrequencyHz = fHz, BandwidthHz = 10e6, InputPowerDbm = pinDbm, BaseDirectory = _dir, Stages = [.. stages],
        });

    [Fact]
    public void EachLawGivesItsOwnP1dB_AndItsIntercept_WhereItHasOne()
    {
        var ip3 = Budget(2e9, -50, S("A", "Amp", ("Gain", "20"), ("IP3", "30"), ("IP3Ref", "Output"))).Stages[0].Stage;
        Assert.Equal(10 - 8.9625, ip3.Ip1dbDbm, 9);   // unchanged: IIP3 − 8.9625 dB

        var rapp = Budget(2e9, -50, S("A", "Amp", ("Gain", "20"), ("IP3", "30"), ("Model", "Rapp"), ("Psat", "30"), ("Smooth", "2")));
        Assert.Equal(10 + 5 * Math.Log10(Math.Pow(10, 0.2) - 1), rapp.Stages[0].Stage.Ip1dbDbm, 6);
        Assert.True(double.IsPositiveInfinity(rapp.Stages[0].Stage.Iip3Dbm));
        Assert.Contains(rapp.Notes, n => n.Contains("not defined"));

        var rapp1 = Budget(2e9, -50, S("A", "Amp", ("Gain", "20"), ("Model", "Rapp"), ("Psat", "30"), ("Smooth", "1"))).Stages[0].Stage;
        Assert.Equal(10 + 10 * Math.Log10(Math.Pow(10, 0.1) - 1), rapp1.Ip1dbDbm, 6);
        Assert.Equal(10 + 10 * Math.Log10(2), rapp1.Iip3Dbm, 9);

        var saleh = Budget(2e9, -50, S("A", "Amp", ("Gain", "20"), ("Model", "Saleh"), ("Psat", "30"))).Stages[0].Stage;
        double rs = 10 + 20 * Math.Log10(2);
        Assert.Equal(rs + 10 * Math.Log10(Math.Pow(10, 0.05) - 1), saleh.Ip1dbDbm, 6);
        Assert.Equal(rs, saleh.Iip3Dbm, 9);

        // A table: its gain is its first row's, and its P1dB is where it is 1 dB below that.
        File.WriteAllLines(Path.Combine(_dir, "pa.txt"), ["Pin [dBm], Gain [dB]", "-30, 15", "0, 15", "10, 14", "20, 10"]);
        var table = Budget(2e9, -50, S("A", "Amp", ("Gain", "20"), ("Model", "Table"), ("File", "pa.txt")));
        Assert.Equal(15, table.Stages[0].Stage.GainDb, 9);
        Assert.Equal(10, table.Stages[0].Stage.Ip1dbDbm, 3);
        Assert.True(double.IsPositiveInfinity(table.Stages[0].Stage.Iip3Dbm));

        // What cannot be read stops the budget, by name.
        var bad = Budget(2e9, -50, S("A", "Amp", ("Model", "Saleh")));
        Assert.Null(bad.Totals);
        Assert.Contains(bad.Refusals, r => r.Contains("Psat"));
    }

    [Fact]
    public void AChainThatSetsNoLaw_SavesNoLawKeys()
    {
        var d = new ChainDesign { Stages = [S("A", "Amp", ("Gain", "20")), S("M", "Mixer")] };
        var saved = new CircuitRF.Ui.Chain.ChainBudgetViewModel(d).ToDesign().Stages;
        Assert.DoesNotContain(saved[0].Parameters.Keys, k => k is "Model" or "Psat" or "Smooth" or "File");
        Assert.DoesNotContain("Spurs", saved[1].Parameters.Keys);
    }

    /// <summary>
    /// RF 1.05 GHz, LO 0.7 GHz: the IF is 350 MHz, and the 1×2 difference |1.05 − 1.4| GHz lands on it. The mixer's RF
    /// drive is −20 dBm against the table's −10, so a 3×0 product falls 2·10 dB further below the wanted one.
    /// </summary>
    [Fact]
    public void ASpurTable_GivesEveryProduct_ItsFrequency_ItsLevelAtTheDrive_AndItsFlags()
    {
        File.WriteAllLines(Path.Combine(_dir, "mix.spurs"),
            ["# m, n, dBc", "Prf = -10 dBm", "Plo = 7 dBm", "m, n, dBc", "1, 2, -40", "3, 0, -50", "0, 1, -30"]);
        var r = Budget(1.05e9, -30,
            S("LNA", "Amp", ("Gain", "10"), ("IP3", "200")),
            S("MIX", "Mixer", ("ConvGain", "-7"), ("Flo", "0.7 GHz"), ("Plo", "7"), ("Spurs", "mix.spurs")),
            S("IFF", "Filter", ("Response", "Butterworth"), ("Form", "Bandpass"), ("Order", "3"), ("F1", "300 MHz"), ("F2", "400 MHz"), ("IL", "1")));
        Assert.NotNull(r.Totals);
        var spurs = ChainSpurs.Evaluate(r);
        Assert.Equal(4, spurs.Count);   // 1×2 sum and difference, 3×0, 0×1

        var diff = spurs.Single(s => s is { M: 1, N: 2, Sign: -1 });
        Assert.Equal(0.35e9, diff.FrequencyHz, 1);
        Assert.Equal(-40, diff.Dbc, 9);                       // m = 1: no drive scaling
        Assert.Equal(-30 + 10 - 7 - 40, diff.MixerDbm, 9);
        Assert.True(diff.InIf);
        Assert.True(diff.Passes);
        Assert.Contains(r.Notes, n => n.Contains("MIX") && n.Contains("1×2") && n.Contains("IF band"));

        var sum = spurs.Single(s => s is { M: 1, N: 2, Sign: 1 });
        Assert.Equal(2.45e9, sum.FrequencyHz, 1);
        Assert.False(sum.InIf);
        Assert.False(sum.Passes);

        var h3 = spurs.Single(s => s is { M: 3, N: 0 });
        Assert.Equal(3.15e9, h3.FrequencyHz, 1);
        Assert.Equal(-50 + 2 * (-20 - -10), h3.Dbc, 9);      // (|m| − 1)·ΔP_RF
        Assert.True(h3.OutDbm < h3.MixerDbm - 30);           // the IF filter takes it out

        var lo = spurs.Single(s => s is { M: 0, N: 1 });
        Assert.Equal(0.7e9, lo.FrequencyHz, 1);
        Assert.Equal(-30 - (-20 - -10), lo.Dbc, 9);          // m = 0: falls 1 dB per dB the RF rises

        // The DataSet carries them over a labelled spur axis, and the chart as a group.
        var ds = ChainBudget.ToDataSet(r);
        Assert.Equal(4, ds["Spur_f_Hz"].RealValues.Length);
        Assert.Equal(1, ds["Spur_inIF"].RealValues[spurs.ToList().IndexOf(diff)]);
        Assert.True(ds.CubesIn("MIX_spurs").ContainsKey("Desired"));

        // A table that cannot be read stops the budget, naming the stage.
        File.WriteAllLines(Path.Combine(_dir, "bad.spurs"), ["Prf = -10", "Plo = 7", "1, 1, 0"]);
        var bad = Budget(1.05e9, -30, S("MIX", "Mixer", ("Flo", "0.7 GHz"), ("Spurs", "bad.spurs")));
        Assert.Contains(bad.Refusals, x => x.Contains("MIX") && x.Contains("wanted product"));
    }
}

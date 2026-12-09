using System.Globalization;
using CircuitRF.Cli;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Modeling;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief-modelcomposer-11 §4 (R-mc11-4): validation against data of the truth the model was composed from passes — S at
/// the measurement plane, a power sweep against the truth's own HB and a loadpull file against the truth's own loadpull — a
/// model with a perturbed Lg fails the S item, and the generated testbenches run unchanged through <c>circuitrf hb</c> and
/// <c>circuitrf lp</c>.
/// </summary>
[Collection(CircuitRF.Ui.Tests.Lvs.LvsCliConsoleCollection.Name)]
public sealed class ValidationServiceTests(ITestOutputHelper output)
{
    [Fact]
    public void SParams_PassForTheModel_AndFailWithAPerturbedLg()
    {
        string cmc = ExportFixture.Document();
        // Tolerances a perturbed Lg must fail: the defaults leave room for the scatter measured data carries.
        var tight = ValidationSettings.Default with { Tolerances = ValidationTolerances.Default with { SMedian = 0.01, S95 = 0.03 } };
        var good = ModelValidation.RunFile(cmc, settings: tight);
        foreach (string line in good.Lines) output.WriteLine(line);
        var item = Assert.Single(good.Items);
        Assert.Equal(ValidationKind.SParams, item.Kind);
        Assert.True(item.Passed, item.Line);

        // The same model with Lg three times as large.
        var model = CmodelFile.Read(good.ModelPath);
        string netlist = model.Network.Netlist.Replace("Lg=3.95E-11", "Lg=1.185E-10");
        Assert.NotEqual(model.Network.Netlist, netlist);
        string bad = Path.Combine(Path.GetDirectoryName(cmc)!, "lg.cmodel");
        CmodelFile.Write(model with { Network = model.Network with { Netlist = netlist } }, bad);
        var perturbed = ModelValidation.RunFile(cmc, bad, settings: tight);
        output.WriteLine(perturbed.Lines[0]);
        Assert.False(perturbed.Items[0].Passed);
        Assert.False(perturbed.Passed);
    }

    /// <summary>brief-pk-5a R-pk5a-7: S judged at stated biases over a stated band, with S11 and S22 as the complex VSWR
    /// between model and measurement; a bias the data does not hold is refused naming the nearest.</summary>
    [Fact]
    public void SParams_AtStatedBiasesAndBand_ReportTheReflectionsAsAVswr()
    {
        string cmc = ExportFixture.Document();
        var settings = ValidationSettings.Default with
        {
            SBiases = [(-0.6, 6.0)], SBand = (1e9, 6e9),
            Tolerances = ValidationTolerances.Default with { SVswr = 1.05 },
        };
        var item = Assert.Single(ModelValidation.RunFile(cmc, settings: settings).Items);
        output.WriteLine(item.Line);
        Assert.Equal(1, item.Count);
        Assert.Contains(item.Conditions, c => c.Contains("2 point(s) of the data's 4"));
        var s11 = Assert.Single(item.Metrics, m => m.Name == "S11 VSWR max");
        Assert.InRange(s11.Value, 1, 1.05);
        Assert.True(item.Passed, item.Line);

        // The settings survive the document, and a stated signed error is graded by its size.
        var back = ValidationSettings.Parse(settings.ToJson(), "Settings");
        Assert.Equal(settings.SBiases, back.SBiases);
        Assert.Equal(settings.SBand, back.SBand);
        Assert.Equal(1.05, back.Tolerances.SVswr);
        Assert.NotEqual(Grade.Green, ReportGrades.Of(-0.3, 0.25));

        var refused = ModelValidation.RunFile(cmc, settings: ValidationSettings.Default with { SBiases = [(-0.5, 6.0)] });
        Assert.Empty(refused.Items);
        Assert.Contains(refused.Notes, n => n.Contains("the nearest is Vgs -0.6 V, Vds 6 V"));
    }

    [Fact]
    public void PowerSweep_MatchesTheTruthsHb_AndItsTestbenchRunsThroughTheHbVerb()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        var cond = new LargeSignalConditions
        {
            Measurement = LargeSignalMeasurement.PowerSweep, FrequencyHz = 2e9, Vgs = -0.6, Vds = 6,
            SourceZ = 25, LoadZ = new System.Numerics.Complex(40, 10),
        };
        double[] pin = [-15, -10, -5, 0];

        // The "measurement": the truth through the testbench validation will generate for the model.
        var truth = CircuitEvaluation.Evaluate(
            PreparedCircuit.FromText(ValidationBench.PowerSweep("pwr", ExportFixture.Truth("gx", "dx"), 25, cond, pin, 5), dir, dir),
            new CircuitEvaluationRequest { Measurements = false });
        var (pout, pinDel, _, _, pdc) = ModelValidation.Powers(truth.Results.First(r => r.Data.Contains("V")).Data, 1);
        string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        File.WriteAllLines(Path.Combine(dir, "pwr.csv"),
            ["Pin,Pout,PAE", .. pin.Select((p, k) => $"{R(p)},{R(ModelValidation.Dbm(pout[k]))},{R(100 * (pout[k] - pinDel[k]) / pdc[k])}")]);
        var doc = CmcFile.Read(cmc);
        CmcFile.Write(cmc, doc with
        {
            DataSets = [.. doc.DataSets, new CmcDataSet
            {
                Name = "pwr", Kind = DataSetKind.LargeSignal, Sources = ["pwr.csv"],
                Conditions = new DataConditions { AmbientC = 25, LargeSignal = cond },
                Import = new ImportSettings
                {
                    Format = ImportSettings.Csv,
                    Columns = [new("Pin", "pin", "dBm"), new("Pout", "pout", "dBm"), new("PAE", "pae", "%")],
                },
            }],
        });

        var result = ModelValidation.RunFile(cmc, settings: ValidationSettings.Default with { DataSets = ["pwr"] });
        var item = Assert.Single(result.Items);
        output.WriteLine(item.Line);
        Assert.Equal(ValidationKind.PowerSweep, item.Kind);
        Assert.True(item.Passed, item.Line);
        var model = item.Data["Pout.model"].RealValues;
        Assert.True(model[^1] - model[0] > 5, "the sweep drives the device");

        string bench = ModelValidation.WriteTestbenches(cmc, result).Single();
        JsonRun.Reset();
        Assert.Equal(0, CliEntry.Run(["hb", bench]));
    }

    /// <summary>
    /// brief-pk-5a R-pk5a-2/3: a power sweep measured at the probe plane, through a pad each side, on a device biased for a
    /// quiescent current. The set states a gate voltage 0.2 V off and the quiescent current; with the document's TwoPorts
    /// pads, validation embeds the model in them, finds the gate voltage that draws that current, and matches.
    /// </summary>
    [Fact]
    public void PowerSweep_AtTheProbePlane_EmbedsThePads_AndBiasesForTheQuiescentCurrent()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        // An invented pad: 4 Ω in series, flat in frequency, port 1 at the probe.
        string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        double s11 = 4.0 / 104, s21 = 100.0 / 104;
        File.WriteAllLines(Path.Combine(dir, "pad.s2p"),
            ["# GHz S RI R 50", .. new[] { 0.1, 50.0 }.Select(f => $"{R(f)} {R(s11)} 0 {R(s21)} 0 {R(s21)} 0 {R(s11)} 0")]);
        var truthCond = new LargeSignalConditions
        {
            Measurement = LargeSignalMeasurement.PowerSweep, FrequencyHz = 2e9, Vgs = -0.6, Vds = 6,
            SourceZ = 25, LoadZ = new System.Numerics.Complex(40, 10),
        };
        double[] pin = [-15, -10, -5, 0];
        string pad = Path.Combine(dir, "pad.s2p");
        var truth = CircuitEvaluation.Evaluate(
            PreparedCircuit.FromText(ValidationBench.PowerSweep("pwr", ExportFixture.Truth("gx", "dx"), 25, truthCond, pin, 5, (pad, pad)), dir, dir),
            new CircuitEvaluationRequest { Measurements = false });
        var (pout, _, id, _, pdc) = ModelValidation.Powers(truth.Results.First(r => r.Data.Contains("V")).Data, 1);
        File.WriteAllLines(Path.Combine(dir, "pwr.csv"),
            ["Pin,Pout,PAE", .. pin.Select((p, k) => $"{R(p)},{R(ModelValidation.Dbm(pout[k]))},{R(100 * (pout[k] - 1e-3 * Math.Pow(10, p / 10)) / pdc[k])}")]);

        var doc = CmcFile.Read(cmc);
        CmcFile.Write(cmc, doc with
        {
            Pads = System.Text.Json.Nodes.JsonNode.Parse("""{"Kind": "TwoPorts", "Gate": "pad.s2p", "Drain": "pad.s2p"}"""),
            DataSets = [.. doc.DataSets, new CmcDataSet
            {
                Name = "pwr", Kind = DataSetKind.LargeSignal, Sources = ["pwr.csv"],
                Conditions = new DataConditions
                {
                    AmbientC = 25, ReferencePlane = ReferencePlane.Probe,
                    LargeSignal = truthCond with { Vgs = -0.4, IdQuiescent = id[0] },
                },
                Import = new ImportSettings
                {
                    Format = ImportSettings.Csv,
                    Columns = [new("Pin", "pin", "dBm"), new("Pout", "pout", "dBm"), new("PAE", "pae", "%")],
                },
            }],
        });

        var item = Assert.Single(ModelValidation.RunFile(cmc, settings: ValidationSettings.Default with { DataSets = ["pwr"] }).Items);
        output.WriteLine(item.Line);
        foreach (string c in item.Conditions) output.WriteLine(c);
        Assert.True(item.Passed, item.Line);
        string quiescent = Assert.Single(item.Conditions, c => c.StartsWith("Quiescent:", StringComparison.Ordinal));
        double vgs = double.Parse(quiescent["Quiescent: Vgs ".Length..].Split(' ')[0], CultureInfo.InvariantCulture);
        Assert.InRange(vgs, -0.61, -0.59);
        Assert.Contains(item.Conditions, c => c.StartsWith("Pads:", StringComparison.Ordinal));
    }

    /// <summary>brief-pk-5a R-pk5a-1: compression is found from the PEAK gain, so a sweep that expands first is not read as
    /// compressed early, and P3dB is chosen when the sweep reaches it.</summary>
    [Fact]
    public void PowerSweepCompression_IsReferencedToThePeakGain()
    {
        double[] pin = [0, 2, 4, 6, 8, 10];
        double[] gain = [10, 10.5, 11, 10, 8, 6];
        double[] pout = [.. pin.Select((p, k) => p + gain[k])];
        Assert.Equal(3, PowerSweepCompression.Level(gain));
        var at = PowerSweepCompression.At(pin, pout, gain, 3)!.Value;
        Assert.Equal(8.0, at.Pin, 12);       // 11 − 3 = 8 dB, reached at 8 dBm
        Assert.Equal(16.0, at.Pout, 12);
        Assert.Equal(1, PowerSweepCompression.Level([10, 10.5, 11, 9.8]));
        Assert.Equal(0, PowerSweepCompression.Level([10, 10.2, 10.1]));
    }

    [Fact]
    public void Loadpull_MatchesTheTruthsLoadpull_AndItsTestbenchRunsThroughTheLpVerb()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        System.Numerics.Complex[] loads = [new(40, 10), new(70, -15), new(25, 5), new(55, 25), new(30, -10), new(50, 0), new(35, 20)];
        string gam = Path.Combine(dir, "truth.gam");
        File.WriteAllLines(gam, ["# impedance Z0=50 re_im", .. loads.Select(z => $"{R(z.Real)} {R(z.Imaginary)}")]);

        // The "measurement": the truth load-pulled through the testbench validation generates for the model.
        var truth = CircuitEvaluation.Evaluate(
            PreparedCircuit.FromText(ValidationBench.Loadpull("lp", ExportFixture.Truth(), 25, 2e9, -0.6, 6, 50, [], [], gam, -15, 1, 30, 5, 3), dir, dir),
            new CircuitEvaluationRequest { Measurements = false });
        Assert.True(truth.Status == RunStatus.Success, truth.StatusMessage);
        RfCore.Loadpull.SplWriter.WriteSpl(truth.Results.First(r => r.Data.Contains("StopCode")).Data, Path.Combine(dir, "truth.spl"));
        var doc = CmcFile.Read(cmc);
        CmcFile.Write(cmc, doc with
        {
            DataSets = [.. doc.DataSets, new CmcDataSet
            {
                Name = "lp", Kind = DataSetKind.LargeSignal, Sources = ["truth.spl"],
                Conditions = new DataConditions
                {
                    AmbientC = 25,
                    LargeSignal = new LargeSignalConditions { Measurement = LargeSignalMeasurement.Loadpull, Vgs = -0.6, Vds = 6, SourceZ = 50 },
                },
                Import = new ImportSettings { Format = ImportSettings.Loadpull },
            }],
        });

        var result = ModelValidation.RunFile(cmc, settings: ValidationSettings.Default with { DataSets = ["lp"] });
        var item = Assert.Single(result.Items);
        output.WriteLine(item.Line);
        Assert.Equal(ValidationKind.Loadpull, item.Kind);
        Assert.True(item.Passed, item.Line);
        // Compared at compression (review 4), load by load, and at each side's MXP and MXE: the model is the truth.
        Assert.Contains("at P-3dB", item.Line);
        Assert.Contains("over 7 load(s)", item.Line);
        Assert.Contains("MXP ZL VSWR", item.Line);
        var (meas, model) = (item.Data["Pout_dBm@compression.meas"].RealValues, item.Data["Pout_dBm@compression.model"].RealValues);
        Assert.All(meas.Zip(model), m => Assert.True(Math.Abs(m.First - m.Second) < 0.05, $"{m.First} vs {m.Second} dBm"));
        Assert.All(item.Metrics.Where(m => m.Name.Contains("VSWR")), m => Assert.True(m.Value < 1.05, $"{m.Name} {m.Value}"));

        string bench = ModelValidation.WriteTestbenches(cmc, result).Single();
        JsonRun.Reset();
        Assert.Equal(0, CliEntry.Run(["lp", bench]));
    }

    /// <summary>A model reflection above 1 reads as an unbounded VSWR, not a negative one that a largest-of would pass over.</summary>
    [Fact]
    public void AnActiveModelReflection_IsAnUnboundedVswr()
    {
        Assert.Equal(1.0, ModelValidation.Between(new(0.5, 0.2), new(0.5, 0.2)), 12);
        Assert.Equal(double.PositiveInfinity, ModelValidation.Between(new(0.9, 0.0), new(1.3, 0.1)));
        Assert.Equal(double.PositiveInfinity, ModelValidation.Quantile([1.1, 1.2, double.PositiveInfinity], 0.75));
        Assert.Equal(1.2, ModelValidation.Quantile([1.1, 1.2, double.PositiveInfinity], 0.5), 12);
    }
}

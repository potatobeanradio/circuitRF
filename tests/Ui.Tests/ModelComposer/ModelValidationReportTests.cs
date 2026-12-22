using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using CircuitRF.Harmonica;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief-modelcomposer-11 R-mc11-6: a PA class's extrinsic loads present harmonicaRF's own intrinsic targets through the
/// model's network and its linearized output capacitance; and a report runs every section it can and writes its folder.
/// </summary>
public sealed class ModelValidationReportTests(ITestOutputHelper output)
{
    [Fact]
    public void ClassLoads_PresentHarmonicaRFsIntrinsicTargets_ThroughTheNetwork()
    {
        string cmc = ExportFixture.Document();
        string path = Path.Combine(Path.GetDirectoryName(cmc)!, "fet.cmodel");
        CmodelExport.Export(cmc, path);
        const double f0 = 2e9, c22 = 0.1e-12, ropt = 40;
        var model = CmodelFile.Read(path);
        int n0 = model.BasePeriphery.Fingers;
        var drain = ComposedClassLoads.DrainTwoPort(ComposedNetworkTemplate.Build(model.Network), n0, n0, 1.0, f0, 5);
        int exact = 0;
        foreach (var cls in (PaClass[])[PaClass.J, PaClass.F, PaClass.FInverse])
        {
            var notes = new List<string>();
            var loads = ComposedClassLoads.ExtrinsicLoads(cls, ropt, f0, c22, drain, notes);
            for (int k = 1; k <= 5; k++)
            {
                // A target the network's own loss puts out of a passive load's reach is brought to |Γ| 0.95 about R_opt,
                // its phase kept, and named.
                if (notes.Any(n => n.StartsWith($"band {k} ", StringComparison.Ordinal)))
                {
                    Complex g = (loads[k - 1] - ropt) / (loads[k - 1] + ropt);
                    Assert.True(loads[k - 1].Real > 0);
                    Assert.Equal(ComposedClassLoads.PassiveGamma, g.Magnitude, 9);
                    continue;
                }
                // Forward: the network terminated by the extrinsic load, seen from the intrinsic drain, beside C22.
                var y = drain[k - 1];
                Complex yd = y.D - y.B * y.C / (y.A + 1 / loads[k - 1]);
                Complex zi = 1 / (yd + new Complex(0, 2 * Math.PI * f0 * k * c22));
                Complex want = PaClassPresets.IntrinsicLoad(cls, k, ropt);
                Assert.True((zi - want).Magnitude <= 1e-9 * want.Magnitude, $"{cls} band {k}: {zi} vs {want}");
                exact++;
            }
        }
        output.WriteLine($"{exact} of 15 bands reachable");
        Assert.True(exact >= 5, "every class's fundamental and open bands are reachable");
    }

    /// <summary>
    /// brief-modelcomposer-23 R-mc23-10 — the transform moved to src/Harmonica, built from the network as an instance
    /// simulates it. At the model's own finger count and m = 1 it is the drain two-port the report built from the raw
    /// network before the move, bit for bit.
    /// </summary>
    [Fact]
    public void TheMovedDrainTwoPort_IsTheReportsOwn_BitForBit()
    {
        string cmc = ExportFixture.Document();
        string path = Path.Combine(Path.GetDirectoryName(cmc)!, "fet.cmodel");
        CmodelExport.Export(cmc, path);
        var model = CmodelFile.Read(path);
        int n0 = model.BasePeriphery.Fingers;
        var moved = ComposedClassLoads.DrainTwoPort(ComposedNetworkTemplate.Build(model.Network), n0, n0, 1.0, 2e9, 5);

        // The report's construction before the move: the raw define block, both gates tied to their sources.
        string net = model.Network.Netlist;
        string name = System.Text.RegularExpressions.Regex.Match(net, @"define\s+(\S+)").Groups[1].Value;
        string cnl = net + $"\n{name}:XN 0 ed 0 is id is\nPort:P1 ed 0 Num=1 Z=50 Ohm\nPort:P2 id is Num=2 Z=50 Ohm\n";
        var (lib, tb) = new CircuitRF.Core.Netlist.CnlReader().Read(cnl);
        using var nl = new CircuitRF.Core.Elaboration.Elaborator(lib).Elaborate(tb);
        var s = CircuitRF.Engine.SParameterEngine.Run(nl, [.. Enumerable.Range(1, 5).Select(k => k * 2e9)])["S"];
        for (int k = 0; k < 5; k++)
        {
            var old = CircuitRF.Engine.Modeling.NetworkAlgebra.SToY(new CircuitRF.Engine.Modeling.C2(
                (Complex)s[k, 0, 0], (Complex)s[k, 0, 1], (Complex)s[k, 1, 0], (Complex)s[k, 1, 1]), 50);
            Assert.Equal(old, moved[k]);
        }
    }

    /// <summary>Review 7: a model exported from a refit network, validated against a document still holding the old one,
    /// is told so — the Charge and C–V sections de-embed with the document's network.</summary>
    [Fact]
    public void AModelWhoseNetworkIsNotTheDocuments_IsNamed()
    {
        string cmc = ExportFixture.Document();
        string path = Path.Combine(Path.GetDirectoryName(cmc)!, "fet.cmodel");
        CmodelExport.Export(cmc, path);
        var model = CmodelFile.Read(path);
        var doc = CmcFile.Read(cmc);
        Assert.False(ModelValidation.NetworkDiffers(cmc, doc, model));

        var net = CmcExtrinsic.Network(doc);
        var schematic = SixPinNetwork.Load(DataImport.ResolveSource(Path.GetDirectoryName(cmc)!, net.Schematic!));
        var sv = schematic.Variables.First(x => x.Value > 0);
        double now = net.Variables.GetValueOrDefault(sv.Name)?.Value ?? sv.Value;
        var moved = new Dictionary<string, NetworkVariableSettings>(net.Variables, StringComparer.Ordinal)
        {
            [sv.Name] = (net.Variables.GetValueOrDefault(sv.Name) ?? new NetworkVariableSettings()) with { Value = now * 1.1 },
        };
        Assert.True(ModelValidation.NetworkDiffers(cmc, CmcExtrinsic.With(doc, net with { Variables = moved }), model));
    }

    [Fact]
    public void Report_RunsEverySection_AndWritesItsFolder()
    {
        string cmc = ExportFixture.Document();
        var options = ReportOptions.Default with
        {
            Modes = [PaClass.B, PaClass.F], Rings = 1, Spokes = 8, PinStart = 0, PinStep = 3, PinMax = 30, Compression = 1, FrequencyHz = 2e9,
        };
        var report = ModelValidationReport.Generate(cmc, options: options);
        foreach (string line in report.Lines) output.WriteLine(line);

        var names = report.Sections.Select(s => s.Name).ToList();
        Assert.Contains("S", names);
        Assert.Contains("C-V", names);
        foreach (string mode in (string[])["Class B", "Class F"])
        {
            var s = report.Sections.Single(x => x.Name == mode);
            // Eight spokes, not six: with the harmonic loads passive (|Γ| 0.95 about R_opt), Class F's drive-up finds no
            // starting point at two adjacent outer loads of this fixture, and six spokes then leave the survivors on a line
            // through the class load, where the surface cannot interpolate.
            Assert.Equal(9, s.Data["StopCode"].RealValues.Length);
            Assert.Contains("MXP Pout", s.Lines[0]);
            // Three tables — MXP (headed by its VSWR to the class's theoretical load), MXE and the class's own load — and the
            // harmonic terminations they share, in one line.
            Assert.Equal(3, s.Tables.Count);
            Assert.Contains($"VSWR to {mode} theory", s.Tables[0].Title);
            Assert.All(s.Tables, t => Assert.Equal(["Freq (GHz)", "VDD (V)", "Idq (mA)", "Zs (Ω)", "Zin (Ω)", "ZL (Ω)", "Pout (dBm)", "DE (%)", "Gt (dB)", "AM–PM (°)", "IRL (dB)"], t.Headers));
            Assert.StartsWith("ZL_2f0 = ", Assert.Single(s.TableNotes));
            Assert.Equal(5, s.Data["ZLoad.extrinsic"].ComplexValues.Length);
            // The summary table's frequency comes from this carrier; without it the table read 0 GHz.
            Assert.True(s.Data["__Freq"].RealValues[0] > 0);
        }

        // The card: a graded row per test, the data it covered, how it was fitted, and what each test ran at.
        var card = report.Card;
        Assert.Contains(card.Scores, r => r.Test == "S-parameters 'bias'");
        Assert.Contains(card.Scores, r => r.Section == "Class F" && r.Test.StartsWith("HB convergence", StringComparison.Ordinal));
        Assert.Equal(ReportGrades.Overall(card.Scores), card.Overall);
        var bias = Assert.Single(card.Coverage);
        Assert.Contains("checked", bias.UsedFor);
        Assert.Equal("-1.5, -0.6, 0 V", bias.Vgs);
        Assert.Contains(card.Methods, m => m.StartsWith("Drain current Id: equation", StringComparison.Ordinal));
        Assert.Contains(report.Sections.Single(x => x.Name == "Class F").Conditions, c => c.Contains("FFT oversample 1"));
        Assert.True(report.Sections[0].Name == "Coverage" && report.Sections[0].Data.Contains("CV fit.Vgs"));

        string folder = Path.Combine(Path.GetDirectoryName(cmc)!, "fet.report");
        var paths = ModelValidationReport.Write(report, folder);
        var files = paths.Select(Path.GetFileName).ToList();
        Assert.Contains("report.npy", files);
        Assert.Contains("summary.txt", files);
        Assert.Contains("Class_F.cnl", files);
        Assert.Equal(card.ToJson(), ReportCard.Read(Path.Combine(folder, ReportCard.FileName)).ToJson());
        // The testbench states the solver settings the report states.
        Assert.Contains("FFTOverSample=1 Tol=1e-6 MaxIter=100", File.ReadAllText(paths.Single(p => p.EndsWith("Class_F.cnl", StringComparison.Ordinal))));
    }

    /// <summary>Issue #121: a loadpull file measured only to 1 dB compression, with the Validate step at 1 dB. The report
    /// compared it at the 3 dB default and dropped it as reaching that compression at no load; it now compares it at the
    /// Validate step's compression, which the report's own options open on and store only where they differ.</summary>
    [Fact]
    public void Report_ComparesALoadpullFile_AtTheValidateStepsCompression()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        Complex[] loads = [new(40, 10), new(70, -15), new(25, 5), new(50, 0)];
        string gam = Path.Combine(dir, "truth.gam");
        File.WriteAllLines(gam, ["# impedance Z0=50 re_im", .. loads.Select(z => $"{R(z.Real)} {R(z.Imaginary)}")]);
        // The "measurement" stops each load at 1 dB compression, as a bench driven no further does.
        var truth = CircuitRF.Design.Circuit.CircuitEvaluation.Evaluate(
            CircuitRF.Design.Circuit.PreparedCircuit.FromText(ValidationBench.Loadpull("lp", ExportFixture.Truth(), 25, 2e9, -0.6, 6, 50, [], [], gam, -15, 1, 30, 5, 1), dir, dir),
            new CircuitRF.Design.Circuit.CircuitEvaluationRequest { Measurements = false });
        RfCore.Loadpull.SplWriter.WriteSpl(truth.Results.First(r => r.Data.Contains("StopCode")).Data, Path.Combine(dir, "truth.spl"));
        var doc = CmcFile.Read(cmc);
        doc = doc with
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
        };
        doc = ModelValidation.WithSettings(doc, ModelValidation.Settings(doc) with { Compression = 1 });
        CmcFile.Write(cmc, doc);

        var options = ModelValidationReport.Options(doc);
        Assert.Equal(1, options.Compression);
        Assert.Null(ModelValidationReport.WithOptions(doc, options).Steps!["Report"]!["Settings"]!["Compression"]);
        Assert.Equal(2, ModelValidationReport.Options(ModelValidationReport.WithOptions(doc, options with { Compression = 2 })).Compression);

        var report = ModelValidationReport.Generate(cmc, options: options with
        {
            Dc = false, Thermal = false, Charge = false, CapacitanceSlices = false, SParams = false, PaModes = false,
        });
        foreach (string line in report.Lines) output.WriteLine(line);
        Assert.DoesNotContain(report.Lines, l => l.Contains("compression at no load", StringComparison.Ordinal));
        Assert.Contains(report.Lines, l => l.Contains("at P-1dB", StringComparison.Ordinal));
    }

    /// <summary>A measured power sweep marked as taken at the device's maximum-power load (owner, review 5): the report tables
    /// it against the model at the same load, then load-pulls the model about that load and tables the model's own MXP with
    /// the VSWR between the two loads. The mark is the document's, so it round-trips through the .cmc.</summary>
    [Fact]
    public void LargeSignal_AtTheMeasuredOptimum_TablesTheModelsOwnOptimumAndTheVswrBetween()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        var cond = new LargeSignalConditions
        {
            Measurement = LargeSignalMeasurement.PowerSweep, FrequencyHz = 2e9, Vgs = -0.6, Vds = 6,
            SourceZ = 25, LoadZ = new Complex(40, 10), Optimum = LargeSignalOptimum.MaxPower,
        };
        double[] pin = [-10, -5, 0, 5, 10, 15, 20];
        var truth = CircuitRF.Design.Circuit.CircuitEvaluation.Evaluate(
            CircuitRF.Design.Circuit.PreparedCircuit.FromText(ValidationBench.PowerSweep("pwr", ExportFixture.Truth("gx", "dx"), 25, cond, pin, 5), dir, dir),
            new CircuitRF.Design.Circuit.CircuitEvaluationRequest { Measurements = false });
        var (pout, _, _, _, _) = ModelValidation.Powers(truth.Results.First(r => r.Data.Contains("V")).Data, 1);
        File.WriteAllLines(Path.Combine(dir, "pwr.csv"),
            ["Pin,Pout", .. pin.Select((p, k) => $"{p.ToString("R", CultureInfo.InvariantCulture)},{ModelValidation.Dbm(pout[k]).ToString("R", CultureInfo.InvariantCulture)}")]);
        var doc = CmcFile.Read(cmc);
        CmcFile.Write(cmc, doc with
        {
            DataSets = [.. doc.DataSets, new CmcDataSet
            {
                Name = "pwr", Kind = DataSetKind.LargeSignal, Sources = ["pwr.csv"],
                Conditions = new DataConditions { AmbientC = 25, LargeSignal = cond },
                Import = new ImportSettings { Format = ImportSettings.Csv, Columns = [new("Pin", "pin", "dBm"), new("Pout", "pout", "dBm")] },
            }],
        });
        Assert.Equal(LargeSignalOptimum.MaxPower, CmcFile.Read(cmc).DataSets.Single(s => s.Name == "pwr").Conditions.LargeSignal!.Optimum);

        var options = ReportOptions.Default with { Dc = false, Thermal = false, Charge = false, CapacitanceSlices = false, SParams = false, PaModes = false };
        var report = ModelValidationReport.Generate(cmc, options: options);
        var section = report.Sections.Single(s => s.Name == "Large signal");
        foreach (var t in section.Tables) output.WriteLine($"{t.Title}: {string.Join(" | ", t.Rows.Select(r => string.Join(", ", r)))}");
        Assert.Equal(["pwr measured", "pwr model"], section.Tables[0].Rows.Select(r => r[0]));
        var own = section.Tables[1];
        Assert.Equal("VSWR to measured ZL", own.Headers[^1]);
        Assert.True(double.Parse(Assert.Single(own.Rows)[^1], CultureInfo.InvariantCulture) >= 1);

        // The drive-up is also read against output power: each side's Gt over its own Pout.
        var tab = CircuitRF.Render.DataDisplay.ModelReportDisplayPreset.Build(report, "r").Tabs.Single(t => t.Name == "Large signal");
        var gt = tab.Plots.Single(p => p.CustomTitle == "pwr: Gt against Pout");
        Assert.Equal(["Large_signal.pwr.Pout.meas", "Large_signal.pwr.Pout.model"], gt.Traces.Select(t => t.XSpec).Order());
    }

    [Fact]
    public void PaFrequency_WhenNoneIsStated_IsAnEighthOfTheModelsFt()
    {
        string cmc = ExportFixture.Document();
        var options = ReportOptions.Default with
        {
            Dc = false, Thermal = false, Charge = false, CapacitanceSlices = false, SParams = false, LargeSignal = false,
            Modes = [PaClass.B], Rings = 1, Spokes = 1, PinStart = 0, PinStep = 10, PinMax = 10,
        };
        var conditions = ModelValidationReport.Generate(cmc, options: options).Sections.Single(s => s.Name == "Class B").Conditions;
        string line = Assert.Single(conditions, c => c.StartsWith("Frequency:", StringComparison.Ordinal));
        var m = System.Text.RegularExpressions.Regex.Match(line, @"^Frequency: ([\d.]+) GHz, about fT/8 — the model's fT is ([\d.]+) GHz");
        Assert.True(m.Success, line);
        double f0 = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), ft = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.InRange(f0 / (ft / 8), 0.9, 1.1);
    }

    [Theory]
    [InlineData(0.01, 0.02, Grade.Green)]
    [InlineData(0.03, 0.02, Grade.Yellow)]
    [InlineData(0.05, 0.02, Grade.Red)]
    public void AMeasure_IsGradedAgainstItsTolerance(double value, double tolerance, Grade grade) =>
        Assert.Equal(grade, ReportGrades.Of(value, tolerance));

    [Fact]
    public void Convergence_IsYellowForAFewFailures_RedForMany()
    {
        Assert.Equal(Grade.Green, ReportGrades.Convergence(0, 100));
        Assert.Equal(Grade.Yellow, ReportGrades.Convergence(5, 100));
        Assert.Equal(Grade.Red, ReportGrades.Convergence(6, 100));
    }

    [Fact]
    public void Overall_IsTheWorstCoreSection_TheSupportingOnesLowerItToYellowAtMost()
    {
        static ScoreRow R(string section, Grade g) => new(section, "t", "", g, "");
        // A single size: a Red large-signal row beside a Green one leaves the overall Green; a Yellow charge makes it Yellow.
        Assert.Equal(Grade.Green, ReportGrades.Overall([R("DC", Grade.Green), R("S", Grade.Green), R("Large signal", Grade.Green), R("Large signal", Grade.Red)]));
        Assert.Equal(Grade.Yellow, ReportGrades.Overall([R("DC", Grade.Green), R("Charge", Grade.Yellow), R("Large signal", Grade.Green)]));
        // Every PA class Red: Yellow, never Red; a core Red is Red.
        Assert.Equal(Grade.Yellow, ReportGrades.Overall([R("DC", Grade.Green), R("Class B", Grade.Red), R("Class F", Grade.Red)]));
        Assert.Equal(Grade.Red, ReportGrades.Overall([R("S", Grade.Red), R("Large signal", Grade.Green)]));
        // A family: one Red DC row of ten does not decide the section; three do.
        var dc = Enumerable.Repeat(R("DC", Grade.Green), 9).Append(R("DC", Grade.Red)).ToList();
        Assert.Equal(Grade.Green, ReportGrades.Overall(dc));
        Assert.Equal(Grade.Red, ReportGrades.Overall([.. dc.Skip(2), R("DC", Grade.Red), R("DC", Grade.Red)]));
    }
}

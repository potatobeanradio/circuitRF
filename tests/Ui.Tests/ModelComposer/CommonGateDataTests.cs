using System.Globalization;
using System.Numerics;
using System.Text;
using CircuitRF.Core.Tests.Composed;
using CircuitRF.Design.Modeling;
using CircuitRF.Engine.Modeling;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief-mc-cg-common-gate-data: a data set measured common gate. The conversion is exact (gate a); a common-gate set's
/// biases are read onto the model's Vgs and Vds and its extraction gives the common-source set's intrinsic admittance
/// (gate b, on the export fixture's synthetic truth); its validation bench is the measurement, so the model the data came
/// from validates against it as it does common source (gate d); and the condition round-trips, absent meaning common
/// source (gate c's precondition).
/// </summary>
[Collection(CircuitRF.Ui.Tests.Lvs.LvsCliConsoleCollection.Name)]
public sealed class CommonGateDataTests(ITestOutputHelper output)
{
    /// <summary>Gate (a): common source → common gate → common source on random passive three-terminal networks.</summary>
    [Fact]
    public void TheConversion_RoundTripsThroughCommonGate()
    {
        var rng = new Random(7);
        Complex A() => new(rng.NextDouble() * 0.1, (rng.NextDouble() - 0.5) * 0.1);
        for (int n = 0; n < 3; n++)
        {
            // A delta of admittances between gate, drain and source, plus a transconductance: a two-port measured common source.
            Complex ygs = A(), ygd = A(), yds = A(), gm = A();
            var cs = new C2(ygs + ygd, -ygd, gm - ygd, yds + ygd);
            var cg = TerminalConfiguration.Convert(cs, MeasuredConfiguration.CommonSource, MeasuredConfiguration.CommonGate);
            var back = TerminalConfiguration.Convert(cg, MeasuredConfiguration.CommonGate, MeasuredConfiguration.CommonSource);
            Assert.True((back - cs).MaxAbs < 1e-12, $"{back} vs {cs}");
            // Common gate's port 1 is the source: its input admittance is everything at the source node.
            Assert.True((cg.A - (ygs + yds + gm)).Magnitude < 1e-12);
        }
    }

    /// <summary>The condition is written only when it is not common source, and an absent one reads as common source.</summary>
    [Fact]
    public void TheCondition_RoundTrips_AndAbsentIsCommonSource()
    {
        string cmc = ExportFixture.Document(charge: false);
        var doc = CmcFile.Read(cmc);
        Assert.Equal(MeasuredConfiguration.CommonSource, doc.DataSets[0].Conditions.MeasuredAs);
        Assert.DoesNotContain("Configuration", File.ReadAllText(cmc), StringComparison.Ordinal);
        var cg = doc with { DataSets = [doc.DataSets[0] with { Conditions = doc.DataSets[0].Conditions with { Configuration = MeasuredConfiguration.CommonGate } }] };
        CmcFile.Write(cmc, cg);
        Assert.Contains("\"Configuration\": \"common-gate\"", File.ReadAllText(cmc), StringComparison.Ordinal);
        Assert.Equal(MeasuredConfiguration.CommonGate, CmcFile.Read(cmc).DataSets[0].Conditions.MeasuredAs);
    }

    /// <summary>Gates (b) and (d). The fixture's common-source data converted to common gate — port 1 the source, the biases
    /// stated as Vsg and Vdg — imports onto the same Vgs and Vds and extracts the same intrinsic admittance (the conversion
    /// is exact, so this holds to rounding). The same truth SIMULATED common gate, in the tees the common-source data was
    /// simulated in, validates against the model's common-gate bench: the bench is the measurement. (The tees' 1 F and 1 H
    /// limit any bench to about 1e-4 in S against an exact answer, so the converted set is not the one validation is held
    /// to, and the simulated one is held to that accuracy.)</summary>
    [Fact]
    public void ACommonGateSet_ExtractsAndValidatesAsTheCommonSourceSetDoes()
    {
        string cmc = AddSimulatedCommonGateSet(AddCommonGateSet(ExportFixture.Document()));
        var doc = CmcFile.Read(cmc);
        var (cs, cg) = (doc.DataSets[0], doc.DataSets[1]);
        string dir = Path.GetDirectoryName(cmc)!;

        var dcs = DataImport.Import(cs, dir).Data;
        var dcg = DataImport.Import(cg, dir).Data;
        Assert.Equal(dcs.Count, dcg.Count);
        for (int p = 0; p < dcs.Count; p++)
        {
            Assert.Equal(dcs.Points[p].Vgs, dcg.Points[p].Vgs, 9);
            Assert.Equal(dcs.Points[p].Vds, dcg.Points[p].Vds, 9);
        }

        var network = SixPinNetwork.Load(DataImport.ResolveSource(dir, CmcExtrinsic.Network(doc).Schematic!));
        var notes = new List<string>();
        var ycs = IntrinsicExtraction.Compute(cs, dcs, PadDeembedding.None, network, null, null, notes)["Y"].ComplexValues;
        var ycg = IntrinsicExtraction.Compute(cg, dcg, PadDeembedding.None, network, null, null, notes)["Y"].ComplexValues;
        double worst = ycs.Zip(ycg, (a, b) => (a - b).Magnitude / Math.Max(a.Magnitude, 1e-9)).Max();
        output.WriteLine($"intrinsic Y, common gate against common source: worst relative difference {worst:G3}");
        Assert.True(worst < 1e-6, $"{worst}");
        Assert.Contains(notes, n => n.Contains("measured common-gate; converted to common source", StringComparison.Ordinal));

        var report = ModelValidation.RunFile(cmc);
        foreach (string line in report.Lines) output.WriteLine(line);
        var itemCs = Assert.Single(report.Items, i => i.Set == cs.Name);
        var itemCg = Assert.Single(report.Items, i => i.Set == "bias-cg-sim");
        Assert.True(itemCg.Passed, itemCg.Line);
        Assert.Contains("(common-gate)", itemCg.Line, StringComparison.Ordinal);
        Assert.Contains("Vdc:VS vs 0 V=-Vgs", itemCg.Testbench, StringComparison.Ordinal);
        double Median(ValidationItem i) => i.Metrics.First(m => m.Name.StartsWith("S error median", StringComparison.Ordinal)).Value;
        output.WriteLine($"S error median: common source {Median(itemCs):G3}, common gate {Median(itemCg):G3}");
        // Gate (d), held to the bench's own accuracy: the tees' 1 F and 1 H cost about 1e-4 in S at 10 GHz in EITHER
        // configuration (src/Design/RESOLVED.md); common source reads 1e-9 only because its truth shares the bench's structure.
        Assert.True(Median(itemCg) < 1e-5, itemCg.Line);
        Assert.True(itemCg.Metrics.First(m => m.Name.StartsWith("S error 95", StringComparison.Ordinal)).Value < 5e-4, itemCg.Line);
        foreach (string v in new[] { "S11 VSWR max", "S22 VSWR max" }) Assert.InRange(itemCg.Metrics.First(m => m.Name == v).Value, 1, 1.05);
        var dS = itemCg.Data["dS"].RealValues; var vg = itemCg.Data["Vgs"].RealValues; var vd = itemCg.Data["Vds"].RealValues;
        for (int k = 0; k < dS.Length; k++) output.WriteLine($"  Vgs {vg[k]:G4} Vds {vd[k]:G4}: |ΔS| {dS[k]:G3}");
    }

    /// <summary>R-mccg-5: a common-gate set's equation charges are fitted to its S as measured — the model embedded in the
    /// network and converted into common gate — and recover the truth's from a perturbed start.</summary>
    [Fact]
    public void ACommonGateSet_FitsEquationChargesToItsSAsMeasured()
    {
        string cmc = AddSimulatedCommonGateSet(AddCommonGateSet(ExportFixture.Document()));
        var truth = ComposedTestModels.QgParams.Concat(ComposedTestModels.QdParams).DistinctBy(p => p.Name).ToList();
        IReadOnlyDictionary<string, EquationParameterSettings> Perturbed(IEnumerable<(string Name, double Value)> ps) =>
            ps.ToDictionary(p => p.Name, p => new EquationParameterSettings(1.3 * p.Value, -1e-12, 1e-12), StringComparer.Ordinal);
        var settings = ChargeFitSettings.Default with
        {
            DataSets = ["bias-cg-sim"],
            Qg = new ChargeConstituentSettings { Method = ChargeMethod.Equation, Expression = ComposedTestModels.QgEq, Parameters = Perturbed(ComposedTestModels.QgParams) },
            Qd = new ChargeConstituentSettings { Method = ChargeMethod.Equation, Expression = ComposedTestModels.QdEq, Parameters = Perturbed(ComposedTestModels.QdParams) },
        };
        CmcFile.Write(cmc, ChargeFit.WithSettings(CmcFile.Read(cmc), settings));

        var fit = ChargeFit.FitFile(cmc);
        foreach (string line in fit.Record.Report) output.WriteLine(line);
        Assert.Contains(fit.Record.Report, l => l.Contains("fitted to the S-parameters of bias-cg-sim (common-gate)", StringComparison.Ordinal));
        var values = fit.Record.Qg.Parameters.Concat(fit.Record.Qd.Parameters).ToList();
        foreach (var (name, v) in truth)
        {
            double got = values.First(kv => kv.Key == name).Value;
            output.WriteLine($"{name}: truth {v:G4}, fitted {got:G4}");
            Assert.True(Math.Abs(got - v) < 0.01 * Math.Abs(v), $"{name}: {got} against {v}");
        }
    }

    /// <summary>A file whose biases are a common-gate measurement's, imported as common source, says which condition reads
    /// it; common drain is refused by name.</summary>
    [Fact]
    public void CommonGateBiasesInACommonSourceSet_NameTheCondition_AndCommonDrainIsRefused()
    {
        string dir = Directory.CreateTempSubdirectory("crf-mccg-").FullName;
        File.WriteAllText(Path.Combine(dir, "sw.mdf"),
            "BEGIN dciv\n% vsg(real) vdg(real) isg(real) idg(real)\n0 0.5 -1e-3 1e-3\n-0.5 0 -2e-3 2e-3\n2 3 1.5e-7 2e-8\n0.4 0.9 -3e-3 2.94e-3\nEND\n");
        CmcDataSet Set(MeasuredConfiguration? c) => new()
        {
            Name = "sw", Kind = DataSetKind.DcIv, Sources = ["sw.mdf"],
            Conditions = new DataConditions { Configuration = c }, Import = new ImportSettings { Format = ImportSettings.Mdif },
        };
        var ex = Assert.Throws<DataImportException>(() => DataImport.Import(Set(null), dir));
        Assert.Contains("Configuration=common-gate", ex.Message, StringComparison.Ordinal);

        var data = DataImport.Import(Set(MeasuredConfiguration.CommonGate), dir).Data;
        Assert.Equal(0.0, data.Points[0].Vgs, 12);    // Vgs = −Vsg
        Assert.Equal(0.5, data.Points[0].Vds, 12);    // Vds = Vdg − Vsg
        Assert.Equal(0.5, data.Points[1].Vgs, 12);
        Assert.Equal(0.5, data.Points[1].Vds, 12);
        Assert.Equal(1e-3, data.Points[0].Id, 12);
        // Ig = −(Is + Id), unless the two cancel below what they can resolve: then it is not stated.
        Assert.True(double.IsNaN(data.Points[0].Ig));
        Assert.Equal(-1.7e-7, data.Points[2].Ig, 15);
        // Two instruments 2 % apart at milliamps: calibration, not 60 µA of gate current (a volt behind a bias resistor).
        Assert.True(double.IsNaN(data.Points[3].Ig));

        Assert.Throws<DataImportException>(() => DataImport.Import(Set(MeasuredConfiguration.CommonDrain), dir));
    }

    /// <summary>The fixture's common-source files converted to common gate, written beside them with Vsg and Vdg in their
    /// names, as a second data set; the steps re-stamped as the fixture stamps them.</summary>
    private static string AddCommonGateSet(string cmc)
    {
        string dir = Path.GetDirectoryName(cmc)!;
        var doc = CmcFile.Read(cmc);
        var cs = doc.DataSets[0];
        var data = DataImport.Import(cs, dir).Data;
        Directory.CreateDirectory(Path.Combine(dir, "cg"));
        var sources = new List<string>();
        for (int p = 0; p < data.Count; p++)
        {
            var pt = data.Points[p];
            string name = $"cg/Vsg{F(-pt.Vgs)}_Vdg{F(pt.Vds - pt.Vgs)}_Id{(1e3 * pt.Id).ToString("F9", CultureInfo.InvariantCulture)}.s2p";
            var sb = new StringBuilder("# Hz S RI R 50\n");
            for (int k = 0; k < data.FrequenciesHz!.Length; k++)
            {
                var s = new C2(data.SAt(p, k, 0, 0), data.SAt(p, k, 0, 1), data.SAt(p, k, 1, 0), data.SAt(p, k, 1, 1));
                var y = TerminalConfiguration.Convert(NetworkAlgebra.SToY(s, 50), MeasuredConfiguration.CommonSource, MeasuredConfiguration.CommonGate);
                var g = NetworkAlgebra.YToS(y, 50);
                sb.Append(R(data.FrequenciesHz[k]));
                foreach (var v in new[] { g.A, g.C, g.B, g.D }) sb.Append(' ').Append(R(v.Real)).Append(' ').Append(R(v.Imaginary));
                sb.Append('\n');
            }
            File.WriteAllText(Path.Combine(dir, name), sb.ToString());
            sources.Add(name);
        }
        var cg = cs with
        {
            Name = "bias-cg", Sources = sources,
            Conditions = cs.Conditions with { Configuration = MeasuredConfiguration.CommonGate },
            Import = cs.Import with { Pattern = "Vsg{vsg}_Vdg{vdg}_Id{id:mA}" },
        };
        doc = doc with { DataSets = [cs, cg] };
        CmcFile.Write(cmc, doc);
        string digest = CmcStamps.DataDigest(cmc, doc);
        doc = CmcStamps.Stamp(CmcStamps.Stamp(doc, CurrentFit.StepName, digest), ChargeFit.StepName, digest);
        CmcFile.Write(cmc, doc);
        return cmc;
    }

    /// <summary>The truth simulated common gate by the engine, written as Touchstone files named by Vsg and Vdg, as a third
    /// data set; the steps re-stamped.</summary>
    private static string AddSimulatedCommonGateSet(string cmc)
    {
        string dir = Path.GetDirectoryName(cmc)!;
        var doc = CmcFile.Read(cmc);
        var device = ComposedTestModels.SddGlobals + ComposedTestModels.ReferenceCell("ref") + "ref:X1 0 d s\n";
        var s = SyntheticFetData.BiasedS(device, ExportFixture.Vgs, ExportFixture.Vds, ExportFixture.Freqs, commonGate: true);
        Directory.CreateDirectory(Path.Combine(dir, "cgsim"));
        var sources = new List<string>();
        for (int p = 0; p < s.Count; p++)
        {
            var pt = s.Points[p];
            string name = $"cgsim/Vsg{F(-pt.Vgs)}_Vdg{F(pt.Vds - pt.Vgs)}_Id{(1e3 * pt.Id).ToString("F9", CultureInfo.InvariantCulture)}.s2p";
            File.WriteAllText(Path.Combine(dir, name), ExportFixture.Touchstone(s, p));
            sources.Add(name);
        }
        var sim = doc.DataSets[1] with { Name = "bias-cg-sim", Sources = sources };
        doc = doc with { DataSets = [.. doc.DataSets, sim] };
        CmcFile.Write(cmc, doc);
        string digest = CmcStamps.DataDigest(cmc, doc);
        doc = CmcStamps.Stamp(CmcStamps.Stamp(doc, CurrentFit.StepName, digest), ChargeFit.StepName, digest);
        CmcFile.Write(cmc, doc);
        return cmc;
    }

    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}

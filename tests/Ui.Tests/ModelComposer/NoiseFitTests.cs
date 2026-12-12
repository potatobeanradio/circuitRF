using System.Text.Json.Nodes;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Modeling;
using CircuitRF.Engine;
using NumFlat;
using RfCore.Data;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Brief NZ-4 gate 4: a <c>.cmodel</c>'s <c>Core.Noise</c> block reads, writes and reads identically, and the Model
/// Composer's Noise fit recovers the gate and drain temperatures a synthetic measurement was made with.
/// </summary>
public sealed class NoiseFitTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("nz4-noise-fit-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private static string Example()
    {
        for (string? d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "circuitRF.slnx")))
                return Path.Combine(d, "examples", "Model Composer", "synthetic-gan", "gan_4x125.cmodel");
        throw new DirectoryNotFoundException("repository root");
    }

    private static string ModelJson(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var r = new StreamReader(zip.GetEntry(CmodelFile.ModelEntry)!.Open());
        return r.ReadToEnd();
    }

    /// <summary>The example's network with an intrinsic gate resistance Ri in series with its gate resistor: what Tg heats.</summary>
    private static ComposedModel WithRi()
    {
        var m = CmodelFile.Read(Example());
        string net = m.Network.Netlist.Replace("R:R1  n1  P4  R=rg", "R:R1  n1  ngi  R=rg\n  R:Ri  ngi  P4  R=3 Ohm");
        Assert.NotEqual(m.Network.Netlist, net);
        return m with { Network = m.Network with { Netlist = net } };
    }

    [Fact]
    public void NoiseBlock_RoundTrips()
    {
        var m = WithRi();
        var noise = new ModelNoise(
            NoiseValue.Of(Constituent.Equation("300+10*vds", [ComposedCoreProgram.Vds])),
            NoiseValue.Of(2500), Kf: 1e-12, Af: 1.2) { TgRi = NoiseValue.Of(700) };
        string a = Path.Combine(_dir, "a.cmodel"), b = Path.Combine(_dir, "b.cmodel");
        CmodelFile.Write(m with { Core = m.Core with { Noise = noise } }, a);
        var read = CmodelFile.Read(a);
        Assert.Equal(2500, read.Core.Noise!.Td!.Constant);
        Assert.Equal("300+10*vds", read.Core.Noise.Tg!.Function!.Expression("Expression"));
        Assert.Equal((1e-12, 1.2), (read.Core.Noise.Kf, read.Core.Noise.Af));
        Assert.Equal(700, read.Core.Noise.TgRi!.Constant);
        CmodelFile.Write(read, b);
        Assert.Equal(ModelJson(a), ModelJson(b));
        Assert.Equal(ModelJson(b), ModelJson(Write(CmodelFile.Read(b), "c.cmodel")));
    }

    private string Write(ComposedModel m, string name)
    {
        string p = Path.Combine(_dir, name);
        CmodelFile.Write(m, p);
        return p;
    }

    /// <summary>A model with no Noise block reads as one, so a model made with no noise data is complete.</summary>
    [Fact]
    public void NoNoiseBlock_IsAWholeModel()
    {
        var m = CmodelFile.Read(Example());
        Assert.Null(m.Core.Noise);
        Assert.Null(CmodelFile.Read(Write(m, "plain.cmodel")).Core.Noise);
    }

    [Fact]
    public void Fit_RecoversTgAndTd()
    {
        const double Tg = 500, Td = 3000, Vgs = -0.5, Vds = 20, Ambient = 25;
        var model = WithRi();
        double[] hz = [2e9, 4e9, 6e9, 8e9, 10e9];
        var measured = Simulate(model with { Core = model.Core with { Noise = new ModelNoise(NoiseValue.Of(Tg), NoiseValue.Of(Td)) } },
                                Vgs, Vds, hz, Ambient);

        var fit = NoiseFit.FitBias(model, Vgs, Vds, measured, Ambient, Path.Combine(_dir, "scratch"));
        output.WriteLine($"Tg {fit.Tg:R} K, Td {fit.Td:R} K; NFmin {fit.NfMinErrorDb:G3} dB, Γopt {fit.GammaOptError:G3}, Rn {fit.RnError:G3}");
        Assert.Equal(1.0, fit.Tg / Tg, 1e-3);
        Assert.Equal(1.0, fit.Td / Td, 1e-3);
        Assert.True(fit.NfMinErrorDb < 1e-3, $"{fit.NfMinErrorDb}");
    }

    /// <summary>The gate term is <c>4k·TgRi·ω²·Cgs²</c> across the intrinsic gate–source, Cgs the core's own at the bias, and
    /// TgRi a resistance at the base periphery: twice the fingers doubles the density (Cgs² four times, Ri halved).</summary>
    [Fact]
    public void GateTerm_IsFourKTgRiOmegaSquaredCgsSquared()
    {
        var m = CmodelFile.Read(Example());
        m = m with { Core = m.Core with { Noise = new ModelNoise(Td: NoiseValue.Of(3000)) { TgRi = NoiseValue.Of(700) } } };
        var loaded = ComposedModelCache.Load(Write(m, "tgri.cmodel"));
        double[] at = [-0.5, 20.0];
        (double Coeff, double Exp, double Cgs) Gate(int n)
        {
            var core = new ComposedCoreModel(loaded, n, 25);
            Assert.Equal("gate_cgs", core.NoiseSources[^1].Name);
            Assert.Equal((0, 1), (core.NoiseSources[^1].TerminalA, core.NoiseSources[^1].TerminalB));
            var into = new NoiseDensity[core.NoiseSources.Count];
            var pv = new double[core.PortCount];
            at.CopyTo(pv, 0);
            core.EvaluateNoise(new PortVoltages(pv), 298.15, into);
            var e = core.Evaluate(new PortVoltages(pv));
            return (into[^1].FlickerCoeff, into[^1].FlickerExp, e.Dc[0, 0] + e.Dc[0, 1]);
        }
        var b = Gate(loaded.N0);
        Assert.Equal(-2, b.Exp);
        Assert.Equal(1.0, b.Coeff / (4 * 1.380649e-23 * 700 * Math.Pow(2 * Math.PI * b.Cgs, 2)), 9);
        Assert.Equal(2.0, Gate(2 * loaded.N0).Coeff / b.Coeff, 6);
    }

    /// <summary>The step recovers the gate term and Td from a measurement made with them, on a network with no Ri.</summary>
    [Fact]
    public void Fit_RecoversTgRiAndTd()
    {
        const double TgRi = 700, Td = 3000, Vgs = -0.5, Vds = 20, Ambient = 25;
        var model = CmodelFile.Read(Example());
        double[] hz = [2e9, 6e9, 10e9, 14e9];
        var measured = Simulate(model with { Core = model.Core with { Noise = new ModelNoise(Td: NoiseValue.Of(Td)) { TgRi = NoiseValue.Of(TgRi) } } },
                                Vgs, Vds, hz, Ambient);
        var fit = NoiseFit.FitBias(model, Vgs, Vds, measured, Ambient, Path.Combine(_dir, "scratch"));
        output.WriteLine($"TgRi {fit.TgRi:R} K·Ω, Td {fit.Td:R} K, Tg {fit.Tg}");
        Assert.Equal(1.0, fit.TgRi / TgRi, 1e-3);
        Assert.Equal(1.0, fit.Td / Td, 1e-3);
        Assert.True(double.IsNaN(fit.Tg));
        Assert.Equal(700, NoiseFit.CoreNoiseOf(new NoiseFitRecord([fit])).TgRi!.Constant!.Value, 0);
    }

    /// <summary>A family's noise file names the size it was measured on, and the bench places the model at that size: the
    /// temperatures come back, where the base periphery reads them wrong.</summary>
    [Fact]
    public void Fit_AtTheSourcesSize()
    {
        const double Tg = 500, Td = 3000, Vgs = -0.5, Vds = 20, Ambient = 25;
        var model = WithRi();
        double[] hz = [2e9, 6e9, 10e9];
        var measured = Simulate(model with { Core = model.Core with { Noise = new ModelNoise(NoiseValue.Of(Tg), NoiseValue.Of(Td)) } },
                                Vgs, Vds, hz, Ambient, "  N=8  W=60e-6");
        string scratch = Path.Combine(_dir, "scratch");

        var fit = NoiseFit.FitBias(model, Vgs, Vds, measured, Ambient, scratch, 8, 60e-6);
        var unsized = NoiseFit.FitBias(model, Vgs, Vds, measured, Ambient, scratch);
        output.WriteLine($"at 8x60: Tg {fit.Tg:R}, Td {fit.Td:R}; at the base: Tg {unsized.Tg:R}, Td {unsized.Td:R}, NFmin {unsized.NfMinErrorDb:G3} dB");
        Assert.Equal(1.0, fit.Td / Td, 1e-3);
        Assert.Equal(1.0, fit.Tg / Tg, 1e-3);
        Assert.Equal((8, 60e-6), (fit.Fingers, fit.UnitWidth));
        Assert.True(unsized.NfMinErrorDb > 100 * fit.NfMinErrorDb, $"{unsized.NfMinErrorDb} vs {fit.NfMinErrorDb}");
    }

    /// <summary>Biases all at one Vds give Td no vds term: the plane has no slope along a direction the data does not span,
    /// so an extrapolation to another Vds does not move.</summary>
    [Fact]
    public void Plane_TakesNoSlopeAlongAnUnspannedDirection()
    {
        var td = NoiseFit.CoreNoiseOf(new NoiseFitRecord([
            new NoiseBiasFit(-0.6, 2, double.NaN, 3000, 5, 0, 0, 0),
            new NoiseBiasFit(-0.3, 2, double.NaN, 4500, 5, 0, 0, 0)])).Td!;
        string expr = td.Function!.Expressions.Single().Value;
        Assert.DoesNotContain("vds", expr);
        Assert.Contains("vgs", expr);

        // Held at the measured range: below the lowest Vgs and above the highest, Td is the edge bias's.
        double At(double vgs) => new CircuitRF.Core.Expressions.Evaluator().Eval(expr.Replace("vgs", $"({vgs.ToString(CultureInfo.InvariantCulture)})"),
                                                                             new CircuitRF.Core.Expressions.Scope("t")).AsReal();
        Assert.Equal(3000, At(-2.0), 6);
        Assert.Equal(4500, At(+0.5), 6);
        Assert.Equal(3750, At(-0.45), 6);
    }

    /// <summary>A fit record reads back as written, from memory (which the document's write validates) and from text.</summary>
    [Fact]
    public void Record_ReadsBackFromMemoryAndText()
    {
        var rec = new NoiseFitRecord([new NoiseBiasFit(-0.4, 2, double.NaN, 1500, 7, 0.02, 0.03, 0.04)]);
        Assert.Equal(7, NoiseFitRecord.Parse(rec.ToJson(), "r").Biases[0].Points);
        Assert.Equal(7, NoiseFitRecord.Parse(JsonNode.Parse(rec.ToJson().ToJsonString())!, "r").Biases[0].Points);

        var sized = new NoiseFitRecord([rec.Biases[0] with { Fingers = 6, UnitWidth = 40e-6 }]);
        foreach (var node in new[] { sized.ToJson(), JsonNode.Parse(sized.ToJson().ToJsonString())! })
            Assert.Equal((6, 40e-6), (NoiseFitRecord.Parse(node, "r").Biases[0].Fingers, NoiseFitRecord.Parse(node, "r").Biases[0].UnitWidth));
        var settings = new NoiseFitSettings([new CircuitRF.Design.Modeling.NoiseSource("a.s2p", -0.4, 2, 6, 40e-6)]);
        foreach (var node in new[] { settings.ToJson(), JsonNode.Parse(settings.ToJson().ToJsonString())! })
            Assert.Equal(settings.Sources[0], NoiseFitSettings.Parse(node, "s").Sources[0]);
    }

    /// <summary><c>model fit --step noise</c> reaches the Noise step: a document with no noise data is refused by the step
    /// itself, naming what it lacks, not as an unknown step.</summary>
    [Fact]
    public void FitStepNoise_ReachesTheStep()
    {
        string cmc = Path.Combine(_dir, "fet.cmc");
        ModelCommands.New(cmc, CmcKind.Active, "gan-two-shell", new BasePeriphery(4, "125 um"));
        var e = Assert.Throws<ModelingException>(() => ModelCommands.Fit(cmc, "noise"));
        Assert.Contains("no measured noise data", e.Message);
    }

    /// <summary>The measurement: the model's own noise parameters on 50 Ω at one bias, from the S-parameter noise analysis.</summary>
    private List<(double Hz, TwoPortNoise P)> Simulate(ComposedModel m, double vgs, double vds, double[] hz, double ambient,
                                                       string size = "")
    {
        string file = Write(m, "synthetic.cmodel");
        string N(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        var (lib, tb) = new CnlReader().Read($"""
            temp = {N(ambient)}
            Port:P1  p1 0  Num=1 Z=50 Ohm
            Port:P2  p2 0  Num=2 Z=50 Ohm
            C:CB1  p1 g  C=1 F
            C:CB2  p2 d  C=1 F
            L:LG  vg g  L=1 H
            L:LD  vd d  L=1 H
            Vdc:VG  vg 0  Vdc={N(vgs)}
            Vdc:VD  vd 0  Vdc={N(vds)}
            ComposedFET:X1  g d 0  File="{file}"{size}
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = SParameterEngine.Run(nl, hz, AnalysisSettings.Default.WithNoise(true));
        var z0 = new[] { new Complex(50, 0), new Complex(50, 0) };
        var rows = new List<(double, TwoPortNoise)>();
        for (int i = 0; i < hz.Length; i++)
        {
            var s = new Mat<Complex>(2, 2); var c = new Mat<Complex>(2, 2);
            for (int p = 0; p < 2; p++)
                for (int q = 0; q < 2; q++) { s[p, q] = (Complex)ds["S"][i, p, q]; c[p, q] = (Complex)ds["Cs"][i, p, q]; }
            rows.Add((hz[i], NoiseMetrics.FromWaves(s, c, z0, 50)));
        }
        return rows;
    }

    /// <summary>With no noise file listed, the Noise step's Run is greyed and says why; listing one enables it.</summary>
    [Fact]
    public async Task NoiseRun_IsGreyedUntilAFileIsListed()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        string source = Path.Combine(dir!.FullName, "examples", "Model Composer");
        string root = Directory.CreateTempSubdirectory("crf-mc-noise-grey-").FullName;
        try
        {
            foreach (string f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(root, Path.GetRelativePath(source, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            var vm = await CircuitRF.Ui.Tests.ModelComposer.ComposerFixture.Open(Path.Combine(root, "synthetic-gan", "gan_4x125.cmc"));
            vm.SelectedStep = vm.Steps.First(s => s.Name == "Noise");
            Assert.False(vm.HasNoiseData);
            Assert.False(vm.RunCommand.CanExecute(null));
            Assert.Equal(CircuitRF.Ui.ModelComposer.ModelComposerViewModel.NoNoiseDataTip, vm.RunTip);
            // The report dialog's Noise box: disabled and unticked, the setting kept for data added later.
            var dialog = new CircuitRF.Ui.ModelComposer.ModelReportViewModel(vm);
            Assert.False(dialog.HasNoise);
            Assert.False(dialog.Noise);
            Assert.True(dialog.Options()!.Noise);

            vm.NoiseSources = "noise.s2p -0.4 2";
            Assert.True(vm.HasNoiseData);
            Assert.True(vm.RunCommand.CanExecute(null));
            Assert.Equal("Run: Fit", vm.RunTip);
            // The size and the drain current read off the line, and are written back as typed.
            vm.NoiseSources = "noise.s2p -0.4 2 6x40 Id=12.5mA";
            var listed = Assert.Single(NoiseFit.Settings(vm.Document).Sources);
            Assert.Equal(("noise.s2p", -0.4, 2.0, 6), (listed.Path, listed.Vgs!.Value, listed.Vds!.Value, listed.Fingers!.Value));
            Assert.Equal(40e-6, listed.UnitWidth!.Value, 12);
            Assert.Equal("noise.s2p -0.4 2 6x40 Id=12.5mA", vm.NoiseSources);
            Assert.Equal(0.0125, listed.Id!.Value, 12);
            Assert.True(new CircuitRF.Ui.ModelComposer.ModelReportViewModel(vm) is { HasNoise: true, Noise: true });
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>KN-3: the report's Noise section, run on a model whose noise made the measurement, gives that measurement
    /// back — NFmin, Γopt and Rn — and grades all three Green.</summary>
    [Fact]
    public void Report_NoiseSection_GivesBackTheModelsOwnNoise()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        var m = CmodelFile.Read(Example());
        var noisy = m with { Core = m.Core with { Noise = new ModelNoise(null, NoiseValue.Of(2500)) { TgRi = NoiseValue.Of(700) } } };
        string model = Write(noisy, "noisy.cmodel");
        double[] hz = [2e9, 6e9, 10e9];
        var rows = Simulate(noisy, -0.5, 20, hz, 25, "  N=4  W=0.000125");
        File.WriteAllLines(Path.Combine(dir, "noise.txt"), rows.Select(r => string.Create(CultureInfo.InvariantCulture,
            $"-0.5 20 {r.Hz:R} {r.P.NFminDb:R} {r.P.GammaOpt.Magnitude:R} {r.P.GammaOpt.Phase * 180 / Math.PI:R} {r.P.Rn:R}")));
        var doc = NoiseFit.WithSettings(CmcFile.Read(cmc),
            new NoiseFitSettings([new CircuitRF.Design.Modeling.NoiseSource("noise.txt", Fingers: 4, UnitWidth: 125e-6)]));
        CmcFile.Write(cmc, doc);

        var off = ReportOptions.Default with { Dc = false, Thermal = false, Charge = false, CapacitanceSlices = false, SParams = false, PaModes = false, LargeSignal = false };
        var noise = ModelValidationReport.Generate(cmc, model, off).Sections.Single(s => s.Name == "Noise");
        foreach (string line in noise.Lines) output.WriteLine(line);
        double[] meas = noise.Data["b0.NFmin.meas"].RealValues, fit = noise.Data["b0.NFmin.model"].RealValues;
        for (int q = 0; q < hz.Length; q++) Assert.Equal(meas[q], fit[q], 6);
        double[] rnMeas = noise.Data["b0.Rn.meas"].RealValues, rnFit = noise.Data["b0.Rn.model"].RealValues;
        Complex[] gMeas = noise.Data["b0.Gopt.meas"].ComplexValues, gFit = noise.Data["b0.Gopt.model"].ComplexValues;
        for (int q = 0; q < hz.Length; q++)
        {
            Assert.Equal(1.0, rnFit[q] / rnMeas[q], 6);
            Assert.True(Complex.Abs(gFit[q] - gMeas[q]) < 1e-6, $"Γopt {gFit[q]} vs {gMeas[q]}");
        }
        Assert.All(noise.Scores, r => Assert.Equal(Grade.Green, r.Grade));
        Assert.Single(noise.Files);
        Assert.DoesNotContain(noise.Lines, l => l.Contains("no noise of its own"));
        // The same data against the model without core noise: the finding comes first, naming the core alone.
        var silent = ModelValidationReport.Generate(cmc, Example(), off).Sections.Single(s => s.Name == "Noise");
        Assert.StartsWith("Noise: X1.core has no noise of its own", silent.Lines[0]);
    }

    /// <summary>KN-3: with no noise measurements the section is a note, and the scorecard still lists noise, greyed
    /// (NotTested), without touching the overall grade.</summary>
    [Fact]
    public void Report_WithoutNoiseData_ListsNoiseGreyed()
    {
        string cmc = ExportFixture.Document();
        var off = ReportOptions.Default with { Dc = false, Thermal = false, Charge = false, CapacitanceSlices = false, SParams = false, PaModes = false, LargeSignal = false };
        var report = ModelValidationReport.Generate(cmc, Example(), off);
        var noise = report.Sections.Single(s => s.Name == "Noise");
        Assert.Equal(ModelValidationReport.NoNoiseMeasurements, noise.Lines[0]);
        Assert.Equal(Grade.NotTested, Assert.Single(noise.Scores).Grade);
        Assert.Equal(Grade.Green, ReportGrades.Overall([new ScoreRow("DC", "t", "", Grade.Green, ""), noise.Scores[0]]));
        Assert.Contains("[NO DATA", report.Card.ToText());
    }

    /// <summary>A noise file that states its drain current is compared at the model's gate voltage for that current, not at
    /// the gate voltage it states: stated 0.1 V off, the section still gives back the model's own noise.</summary>
    [Fact]
    public void Report_NoiseSection_BiasesAtTheStatedDrainCurrent()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        var m = CmodelFile.Read(Example());
        var noisy = m with { Core = m.Core with { Noise = new ModelNoise(null, NoiseValue.Of(2500)) { TgRi = NoiseValue.Of(700) } } };
        string model = Write(noisy, "noisy.cmodel");
        double[] hz = [2e9, 6e9, 10e9];
        var rows = Simulate(noisy, -0.5, 20, hz, 25, "  N=4  W=0.000125");
        File.WriteAllLines(Path.Combine(dir, "noise.txt"), rows.Select(r => string.Create(CultureInfo.InvariantCulture,
            $"-0.6 20 {r.Hz:R} {r.P.NFminDb:R} {r.P.GammaOpt.Magnitude:R} {r.P.GammaOpt.Phase * 180 / Math.PI:R} {r.P.Rn:R}")));
        // The model's drain current at the true bias, -0.5 V.
        var (lib, tb) = new CnlReader().Read($"""
            temp = 25
            Vdc:VG  g 0  Vdc=-0.5
            Vdc:VD  vd 0  Vdc=20
            IProbe:IPD  vd d
            ComposedFET:X1  g d 0  File="{model}"  N=4  W=0.000125
            analysis DC1 type=dc
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        double id = NonlinearDcEngine.Run(nl, AnalysisSettings.Default).ProbeCurrents["IPD"];
        Assert.True(id > 1e-4, $"Id {id}");
        var doc = NoiseFit.WithSettings(CmcFile.Read(cmc),
            new NoiseFitSettings([new CircuitRF.Design.Modeling.NoiseSource("noise.txt", -0.6, 20, 4, 125e-6, id)]));
        CmcFile.Write(cmc, doc);

        var off = ReportOptions.Default with { Dc = false, Thermal = false, Charge = false, CapacitanceSlices = false, SParams = false, PaModes = false, LargeSignal = false };
        var noise = ModelValidationReport.Generate(cmc, model, off).Sections.Single(s => s.Name == "Noise");
        foreach (string line in noise.Lines) output.WriteLine(line);
        Assert.Equal(-0.5, noise.Data["Vgs"].RealValues[0], 3);
        Assert.Equal(id, noise.Data["Id"].RealValues[0]);
        double[] meas = noise.Data["b0.NFmin.meas"].RealValues, fit = noise.Data["b0.NFmin.model"].RealValues;
        for (int q = 0; q < hz.Length; q++) Assert.Equal(meas[q], fit[q], 2);
        Assert.Contains("stated -0.6 V", noise.Lines[1]);
    }

    /// <summary>KN-4: <c>model compare</c>'s Noise section. A model whose noise made the data matches it; one with no core
    /// noise is labelled and left undrawn, never plotted as a noise model; two noisy models give the A–B pair, A hotter.</summary>
    [Fact]
    public void Compare_NoiseSection_PairsTheModelsAndTheMeasurement()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        var m = CmodelFile.Read(Example());
        ComposedModel With(double td) => m with { Core = m.Core with { Noise = new ModelNoise(null, NoiseValue.Of(td)) { TgRi = NoiseValue.Of(700) } } };
        string a = Write(With(2500), "a.cmodel"), b = Write(With(1500), "b.cmodel");
        double[] hz = [2e9, 6e9, 10e9];
        var rows = Simulate(With(2500), -0.5, 20, hz, 25, "  N=4  W=0.000125");
        File.WriteAllLines(Path.Combine(dir, "noise.txt"), rows.Select(r => string.Create(CultureInfo.InvariantCulture,
            $"-0.5 20 {r.Hz:R} {r.P.NFminDb:R} {r.P.GammaOpt.Magnitude:R} {r.P.GammaOpt.Phase * 180 / Math.PI:R} {r.P.Rn:R}")));
        CmcFile.Write(cmc, NoiseFit.WithSettings(CmcFile.Read(cmc),
            new NoiseFitSettings([new CircuitRF.Design.Modeling.NoiseSource("noise.txt", Fingers: 4, UnitWidth: 125e-6)])));
        var o = ReportOptions.Default with { Dc = false, PaModes = false, FrequencyHz = 2e9, Vgs = -0.5, Vds = 20 };

        var quiet = ModelComparison.Generate(cmc, a, Example(), o).Sections.Single(s => s.Name == "Noise");
        foreach (string line in quiet.Lines) output.WriteLine(line);
        Assert.Contains(quiet.Lines, l => l.StartsWith("B ") && l.Contains("no channel noise"));
        Assert.False(quiet.Data.Contains("b0.NFmin.B"));
        Assert.Equal(Grade.Green, quiet.Scores.Single(r => r.Test == "A–measured noise").Grade);
        Assert.Equal(Grade.NotTested, quiet.Scores.Single(r => r.Test == "B noise").Grade);
        Assert.DoesNotContain(quiet.Scores, r => r.Test == "A–B noise");

        var both = ModelComparison.Generate(cmc, a, b, o).Sections.Single(s => s.Name == "Noise");
        foreach (string line in both.Lines) output.WriteLine(line);
        Assert.Equal(["A–B", "A–measured", "B–measured"], both.ResultTables.Single().Rows.Select(r => r[0]));
        Assert.StartsWith("+", both.ResultTables.Single().Rows[0][1]);
    }
}

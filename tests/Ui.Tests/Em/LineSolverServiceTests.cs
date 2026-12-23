using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em.LineSolver;
using RfCore;
using Xunit;

namespace CircuitRF.Ui.Tests.Em;

public class LineSolverServiceTests
{
    [Theory]
    [MemberData(nameof(AllStructureKinds))]
    public void AllTwelveCanonicalStructures_SolveCleanlyAndProduceValidNetwork(LineStructureKind kind)
    {
        var info = LineStructureCatalog.Info(kind);
        var p = LineStructureCatalog.DefaultParameters(kind);
        var req = new LineSolverRequest(kind, p, ExplicitFrequenciesHz: [1e6, 1e9, 10e9]);

        var res = LineSolverService.Solve(req);

        Assert.Equal(3, res.Solve.Points.Count);
        Assert.True(res.Solve.StaticZ0 > 15.0 && res.Solve.StaticZ0 < 200.0,
            $"{kind}: unexpected Z0={res.Solve.StaticZ0:F2}");
        Assert.True(res.Solve.StaticEeff >= 1.0 && res.Solve.StaticEeff <= 15.0,
            $"{kind}: unexpected Eeff={res.Solve.StaticEeff:F3}");

        if (info.IsDifferential)
        {
            Assert.Equal(4, res.Solve.SingleEndedSnp.Ports);
            Assert.NotNull(res.Solve.MixedModeSnp);
            Assert.Equal(4, res.Solve.MixedModeSnp!.Ports);
            Assert.True(res.Solve.StaticZOdd < res.Solve.StaticZEven);
        }
        else
        {
            Assert.Equal(2, res.Solve.SingleEndedSnp.Ports);
            Assert.Null(res.Solve.MixedModeSnp);
        }
    }

    public static IEnumerable<object[]> AllStructureKinds()
    {
        foreach (var kind in new[]
        {
            LineStructureKind.SurfaceMicrostrip, LineStructureKind.CoatedMicrostrip,
            LineStructureKind.EmbeddedMicrostrip, LineStructureKind.EdgeCoupledSurfaceMicrostrip,
            LineStructureKind.EdgeCoupledCoatedMicrostrip, LineStructureKind.CentredStripline,
            LineStructureKind.OffsetStripline, LineStructureKind.DualDielectricStripline,
            LineStructureKind.EdgeCoupledOffsetStripline, LineStructureKind.BroadsideCoupledStripline,
            LineStructureKind.CoatedCpwg, LineStructureKind.EdgeCoupledCpwg,
        })
            yield return [kind];
    }

    [Fact]
    public void EveryCatalogStructure_BuildsACrossSection()
    {
        Assert.True(LineStructureCatalog.All.Count >= 140, $"catalog has {LineStructureCatalog.All.Count}");
        foreach (var info in LineStructureCatalog.All)
        {
            var problem = LineStructureCatalog.BuildProblem(info.Kind, LineStructureCatalog.DefaultParameters(info.Kind));
            Assert.NotEmpty(problem.SignalConductors);
            Assert.Equal(info.IsDifferential ? 2 : 1, problem.SignalConductors.Count);
        }
    }

    [Theory]
    [InlineData(LineStructureKind.SurfaceMicrostrip2B)]
    [InlineData(LineStructureKind.EmbeddedMicrostrip1E1B1A)]
    [InlineData(LineStructureKind.EdgeCoupledSurfaceWithoutGnd1B)]
    [InlineData(LineStructureKind.SurfaceCoplanarStripsWithLowerGnd1B)]
    [InlineData(LineStructureKind.CoatedCoplanarWaveguide1B)]
    [InlineData(LineStructureKind.EmbeddedCoplanarWaveguideWithLowerGnd1B1A)]
    [InlineData(LineStructureKind.OffsetCoplanarWaveguide1B1A)]
    [InlineData(LineStructureKind.DiffCoatedCoplanarWaveguideWithLowerGnd1B)]
    [InlineData(LineStructureKind.CoatedCoplanarWithCutoutGround2B)]
    [InlineData(LineStructureKind.DiffOffsetCoplanarWithCutoutGround1B2A)]
    public void LibraryStructure_SolvesAtOneFrequency(LineStructureKind kind)
    {
        var p = LineStructureCatalog.DefaultParameters(kind);
        var res = LineSolverService.Solve(new LineSolverRequest(kind, p, ExplicitFrequenciesHz: [1e9]));
        Assert.True(res.Solve.StaticZ0 > 5.0 && res.Solve.StaticZ0 < 400.0,
            $"{kind}: Z={res.Solve.StaticZ0:F2}");
        Assert.True(res.Solve.StaticEeff >= 0.8 && res.Solve.StaticEeff <= 20.0,
            $"{kind}: Eeff={res.Solve.StaticEeff:F3}");
    }

    [Fact]
    public void GoalSeek_ConvergesCoatedMicrostripTo50OhmsAndPreservesEtchDelta()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.CoatedMicrostrip);
        double origDelta = p.W1 - p.W2;
        var req = new LineSolverRequest(LineStructureKind.CoatedMicrostrip, p);

        var gs = LineSolverService.GoalSeek(req, GoalSeekParameter.TraceWidth, targetOhms: 50.0, freqHz: 1e9);

        Assert.True(gs.Converged, gs.RefusalReason);
        Assert.True(Math.Abs(gs.AchievedOhms - 50.0) <= 0.1, $"Got {gs.AchievedOhms:F3} Ω");
        Assert.Equal(origDelta, gs.UpdatedParameters.W1 - gs.UpdatedParameters.W2, precision: 9);
    }

    [Fact]
    public void GoalSeek_ConvergesDifferentialOffsetStriplineTo100Ohms()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.EdgeCoupledOffsetStripline);
        var req = new LineSolverRequest(LineStructureKind.EdgeCoupledOffsetStripline, p);

        var gs = LineSolverService.GoalSeek(req, GoalSeekParameter.TraceWidth, targetOhms: 100.0, freqHz: 5e9);

        Assert.True(gs.Converged, gs.RefusalReason);
        Assert.True(Math.Abs(gs.AchievedOhms - 100.0) <= 0.1, $"Got {gs.AchievedOhms:F3} Ω");
    }

    [Fact]
    public void AnalyzeSensitivity_ComputesOrderedRssAndWorstCaseBands()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.CoatedMicrostrip);
        var req = new LineSolverRequest(LineStructureKind.CoatedMicrostrip, p);

        var report = LineSolverService.AnalyzeSensitivity(req, freqHz: 1e9);

        Assert.True(report.Items.Count >= 5);
        Assert.True(report.WorstMinOhms < report.RssMinusOhms);
        Assert.True(report.RssMinusOhms < report.NominalZOhms);
        Assert.True(report.NominalZOhms < report.RssPlusOhms);
        Assert.True(report.RssPlusOhms < report.WorstMaxOhms);
    }

    [Fact]
    public void ExtractPresetsFromTechnology_ReadsShippedStackup()
    {
        var tech = new Technology
        {
            Name = "Test4Layer",
            Stackup = new Stackup
            {
                Top = BoundaryCondition.Open,
                Bottom = BoundaryCondition.Ground,
                Layers =
                [
                    new StackupLayer { Kind = StackupKind.Dielectric, Name = "Mask", ThicknessDbu = 25_000, Epsr = 3.4, TanD = 0.02 },
                    new StackupLayer { Kind = StackupKind.Conductor, Name = "L1_Top", ThicknessDbu = 35_000, SigmaSm = 5.8e7 },
                    new StackupLayer { Kind = StackupKind.Dielectric, Name = "Prepreg1", ThicknessDbu = 127_000, Epsr = 3.66, TanD = 0.004 },
                    new StackupLayer { Kind = StackupKind.Conductor, Name = "L2_GND", ThicknessDbu = 35_000, SigmaSm = 5.8e7, IsGroundReference = true },
                    new StackupLayer { Kind = StackupKind.Dielectric, Name = "Core", ThicknessDbu = 200_000, Epsr = 3.80, TanD = 0.008 },
                    new StackupLayer { Kind = StackupKind.Conductor, Name = "L3_Sig", ThicknessDbu = 35_000, SigmaSm = 5.8e7 },
                    new StackupLayer { Kind = StackupKind.Dielectric, Name = "Prepreg2", ThicknessDbu = 150_000, Epsr = 3.66, TanD = 0.004 },
                    new StackupLayer { Kind = StackupKind.Conductor, Name = "L4_GND", ThicknessDbu = 35_000, SigmaSm = 5.8e7, IsGroundReference = true },
                ],
            },
        };

        var presets = LineSolverService.ExtractPresetsFromTechnology(tech);

        Assert.Equal(2, presets.Count);
        Assert.Equal("L1_Top", presets[0].LayerName);
        Assert.Equal(LineStructureKind.CoatedMicrostrip, presets[0].Kind);
        Assert.Equal("L3_Sig", presets[1].LayerName);
        Assert.Equal(LineStructureKind.DualDielectricStripline, presets[1].Kind);
    }

    [Fact]
    public void CheckViaStub_ComputesQuarterWaveResonanceAndStatus()
    {
        // 1.2 mm stub in Er=3.6 -> f_res = 299792458 / (4 * 0.0012 * sqrt(3.6)) ≈ 32.92 GHz
        var ok = LineSolverService.CheckViaStub(1.2e-3, 3.6, bitRateGbps: 25.0, bitsPerSymbol: 1.0);
        Assert.Equal(ViaStubStatus.Go, ok.Status);
        Assert.InRange(ok.ResonantFreqHz * 1e-9, 32.5, 33.5);

        // Same 1.2 mm stub at 56 Gbps NRZ (Nyquist = 28 GHz) -> Marginal / Backdrill
        var bad = LineSolverService.CheckViaStub(1.2e-3, 3.6, bitRateGbps: 64.0, bitsPerSymbol: 1.0);
        Assert.Equal(ViaStubStatus.BackdrillRequired, bad.Status);
    }

    [Fact]
    public void ExportTouchstoneAndCsv_ProducesValidOutput()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.EdgeCoupledOffsetStripline);
        var req = new LineSolverRequest(LineStructureKind.EdgeCoupledOffsetStripline, p, ExplicitFrequenciesHz: [1e9, 10e9]);
        var res = LineSolverService.Solve(req);

        string tmp = Path.Combine(Path.GetTempPath(), $"crf-line-{Guid.NewGuid():N}.s4p");
        try
        {
            LineSolverService.ExportTouchstone(res, tmp, mixedMode: true);
            Assert.True(File.Exists(tmp));
            using var reader = new StreamReader(tmp);
            var readBack = TouchstoneIO.Read(reader, 4);
            Assert.Equal(4, readBack.Ports);
            Assert.Equal(2, readBack.Frequencies.Length);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }

        string csv = LineSolverService.FormatRlgcCsv(res);
        Assert.Contains("Zdiff_Ohm", csv);
        Assert.Contains("AlphaC_dB_m", csv);
    }

    [Fact]
    public void EtchFactor_SetsTheUpperWidthFromThicknessAndUndercut()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.CoatedMicrostrip) with { EtchFactor = 3.5 };
        var res = LineSolverService.Solve(new LineSolverRequest(
            LineStructureKind.CoatedMicrostrip, p, ExplicitFrequenciesHz: [1e9]));

        double expected = p.W1 - 2.0 * p.T / 3.5;
        Assert.Equal(expected, res.Parameters.W2, 9);
        Assert.DoesNotContain(res.Warnings, w => w.Contains("inverted"));
    }

    [Fact]
    public void LengthChange_ReusesTheFieldSolution()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.SurfaceMicrostrip);
        var first = LineSolverService.Solve(new LineSolverRequest(
            LineStructureKind.SurfaceMicrostrip, p with { LineLengthM = 0.01 }, ExplicitFrequenciesHz: [1e9, 10e9]));
        var second = LineSolverService.Solve(new LineSolverRequest(
            LineStructureKind.SurfaceMicrostrip, p with { LineLengthM = 0.04 }, ExplicitFrequenciesHz: [1e9, 10e9]));

        Assert.True(second.FromCache);
        Assert.Equal(0.04, second.Parameters.LineLengthM, 9);
        Assert.Equal(first.Solve.Points[1].ZMag, second.Solve.Points[1].ZMag, 6);
        Assert.NotEqual(first.Solve.Points[1].S21, second.Solve.Points[1].S21);
    }

    [Fact]
    public void SetupFile_RoundTrips()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.CoatedCpwg) with { EtchFactor = 4.0 };
        var req = new LineSolverRequest(LineStructureKind.CoatedCpwg, p, 10e6, 20e9, 41, true);
        string path = Path.Combine(Path.GetTempPath(), $"crf-setup-{Guid.NewGuid():N}.json");
        try
        {
            LineSolverService.SaveSetup(req, path);
            var back = LineSolverService.LoadSetup(path);
            Assert.Equal(req.Kind, back.Kind);
            Assert.Equal(req.FreqMinHz, back.FreqMinHz);
            Assert.Equal(4.0, back.Parameters.EtchFactor);
            Assert.Equal(req.Parameters.W1, back.Parameters.W1);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SweepParameter_SamplesTheLosslessImpedance()
    {
        var p = LineStructureCatalog.DefaultParameters(LineStructureKind.SurfaceMicrostrip);
        var req = new LineSolverRequest(LineStructureKind.SurfaceMicrostrip, p);
        var sweep = LineSolverService.SweepParameter(req, GoalSeekParameter.TraceWidth, p.W1 * 0.6, p.W1 * 1.6, 5, 1e9);

        Assert.Equal(5, sweep.Points.Count);
        Assert.True(sweep.Points[0].ZOhms > sweep.Points[^1].ZOhms,
            "a wider trace has a lower impedance");
        Assert.All(sweep.Points, pt => Assert.InRange(pt.ZOhms, 10.0, 200.0));
    }
}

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
        foreach (var info in LineStructureCatalog.All)
            yield return [info.Kind];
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
}

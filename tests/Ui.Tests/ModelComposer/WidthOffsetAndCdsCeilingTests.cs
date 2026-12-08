using System.Globalization;
using System.Text.RegularExpressions;
using CircuitRF.Core;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Tests.Composed;
using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Two family-fitting findings from a process kit's FET reports: narrow fingers carry more current per drawn width than
/// wide ones (BasePeriphery.WidthOffset), and a switch's on-state Cds at Vds = 0 reads far above anything measured
/// elsewhere (ChargeData.DrainC22's ceiling).
/// </summary>
public sealed class WidthOffsetAndCdsCeilingTests
{
    [Fact]
    public void AWidthOffset_ScalesTheCoreBy_EffectiveWidths_AndSurvivesTheFile()
    {
        var model = ComposedTestModels.Model() with { BasePeriphery = new BasePeriphery(4, "125 um", "25 um") };
        var loaded = ComposedModelCache.Load(ComposedTestModels.WriteTemp(model));
        Assert.Equal("25 um", loaded.Model.BasePeriphery.WidthOffset);

        double[] at = [-0.6, 6.0];
        double baseId = new ComposedCoreModel(loaded, 4, 25).Evaluate(new PortVoltages(at)).I[1];
        double halfId = new ComposedCoreModel(loaded, 4, 25, widthRatio: 0.5).Evaluate(new PortVoltages(at)).I[1];
        // (62.5 + 25) / (125 + 25), not the drawn 0.5.
        Assert.Equal(87.5 / 150.0, halfId / baseId, 9);
    }

    [Fact]
    public void AnOffsetThatTakesAFingerToNothing_IsRefused()
    {
        var bad = ComposedTestModels.Model() with { BasePeriphery = new BasePeriphery(4, "125 um", "-70 um") };
        Assert.NotNull(CmodelFile.WidthOffsetProblem(bad.BasePeriphery));
        Assert.Null(CmodelFile.WidthOffsetProblem(new BasePeriphery(4, "125 um", "-60 um")));
    }

    [Fact]
    public void TheCurrentFit_ReadsTheOffset_TheSizesFollow()
    {
        const double dwTrue = 1.7e-6;
        var b = new DeviceSize(2, 60e-6);
        double Geometric(DeviceSize z, double dw) => PeripheryScaling.CoreFactor(z.Fingers, 2, z.UnitWidth / 60e-6, dw / 60e-6);
        // Each size's currents over the drawn ratio, when its fingers conduct ΔW beyond their width.
        var scales = new[] { 20e-6, 40e-6, 60e-6, 100e-6 }
            .Select(w => new DeviceSize(2, w)).Select(z => (z, Geometric(z, dwTrue) / Geometric(z, 0))).ToList();

        string hint = CurrentFit.WidthOffsetHint(b, scales)!;
        double read = double.Parse(Regex.Match(hint, @"ΔW ≈ ([-0-9.]+) µm").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.InRange(read, 1.65, 1.75);

        // In use already, or one width only: nothing to say.
        Assert.Null(CurrentFit.WidthOffsetHint(b with { WidthOffset = dwTrue },
                                               [.. scales.Select(s => (s.z, 1.0))]));
        Assert.Null(CurrentFit.WidthOffsetHint(b, [(new DeviceSize(4, 60e-6), 1.1), (new DeviceSize(8, 60e-6), 0.9)]));
    }

    [Fact]
    public void WhereTheChannelIsAResistor_TheCdsTarget_StaysWithinWhatIsMeasuredElsewhere()
    {
        // Cds = C22 + C12: 0.2, 0.3, 0.25 pF where the channel does not conduct; 0.9 pF and −0.1 pF where it does.
        double[] c12 = [-0.1e-12, -0.1e-12, -0.1e-12, -0.1e-12, -0.1e-12];
        double[] cds = [0.2e-12, 0.3e-12, 0.25e-12, 0.9e-12, -0.1e-12];
        var data = ChargeData.Of([(-2, 2), (-1, 2), (0, 2), (0, 0), (-0.5, 0)], [.. c12.Select(_ => 0.5e-12)], c12,
                                 [.. c12.Select(_ => -0.05e-12)], [.. cds.Select((c, k) => c - c12[k])]);
        data = new ChargeData
        {
            X = data.X, C11 = data.C11, C12 = data.C12, C21 = data.C21, C22 = data.C22, Weight = data.Weight,
            Domain = data.Domain, Resistive = [false, false, false, true, true],
        };

        Assert.Equal(0.3, data.ResistiveCdsCeiling * 1e12, 12);
        double[] target = [.. data.DrainC22.Select((c, k) => c + c12[k])];
        Assert.Equal([0.2e-12, 0.3e-12, 0.25e-12, 0.3e-12, 0.0], target, (a, e) => Math.Abs(a - e) < 1e-18);
    }

    [Fact]
    public void ThePaClasses_ReadImax_AtTheBasePeriphery_InADocumentOfSeveralSizes()
    {
        // The base 4 × 50 µm draws 0.2 A; an 8 × 100 µm (four times the periphery) draws 0.9 A, 0.225 A at the base.
        CmcDataSet Set(string name, int? n, double? w) => new()
        {
            Name = name, Kind = DataSetKind.DcIv, Sources = [name + ".csv"],
            Conditions = new DataConditions { ReferencePlane = ReferencePlane.Device, Fingers = n, UnitWidth = w },
            Import = new ImportSettings { Format = ImportSettings.Csv },
        };
        var doc = new CmcDocument
        {
            Kind = CmcKind.Active, BasePeriphery = new BasePeriphery(4, "50 um"),
            DataSets = [Set("small", null, null), Set("big", 8, 100e-6)],
        };
        NormalisedData Iv(double id) => new() { Points = [new BiasPoint("a", 0, 4, 0, id / 2), new BiasPoint("b", 0.5, 4, 0, id)] };
        var data = new Dictionary<string, NormalisedData> { ["small"] = Iv(0.2), ["big"] = Iv(0.9) };

        Assert.Equal(0.225, ModelValidationReport.DataImax(doc, data), 12);
    }
}

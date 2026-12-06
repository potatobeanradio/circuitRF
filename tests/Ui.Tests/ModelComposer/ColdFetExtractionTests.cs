using CircuitRF.Design.Modeling;
using CircuitRF.Engine.Modeling;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief-modelcomposer-5 R-mc5-1.1: the cold-FET direct method recovers every element of the classic shell from a
/// pinch-off point and a forward-gate point, both [P1] §5.5.2 cores written by hand, from starts 25–40 % off. A missing
/// cold bias is refused, naming the bias it needs.
/// </summary>
public sealed class ColdFetExtractionTests(ITestOutputHelper output)
{
    private static readonly double[] Freqs = [1e9, .. Enumerable.Range(1, 20).Select(i => i * 2e9)];

    // The classic shell as SyntheticFetData.ClassicNetwork writes it, and each element's start.
    private static readonly Dictionary<string, (double Truth, double Start)> Elements = new()
    {
        ["Cpg"] = (20e-15, 26e-15), ["Cpd"] = (30e-15, 22e-15), ["Cpgd"] = (2e-15, 2.8e-15),
        ["Lg"] = (40e-12, 52e-12), ["Ld"] = (45e-12, 33e-12), ["Ls"] = (5e-12, 7e-12),
        ["Rg"] = (5, 6.5), ["Rd"] = (9, 6.5), ["Rs"] = (6, 8),
    };

    /// <summary>
    /// The noise is 1e-4 on each part of S, ~1e-4 of |S|. Through the cold models that is ~1e-4 relative on a value
    /// the data pins directly, and more on one it reaches through a small difference — Ls, an eighth of the gate's
    /// series inductance, and Cpgd beside an intrinsic Cgd fifty times larger. The extreme variant also moves each
    /// series resistance by the 0.02 Ω its collapsed core really has, which the method attributes to the network
    /// ([P1] §5.5.2.4's own drawback): 0.4 % of Rg.
    /// </summary>
    [Theory]
    [InlineData(ForwardVariant.Extreme)]
    [InlineData(ForwardVariant.Moderate)]
    public void DirectMethod_RecoversEveryElement_OfTheClassicShell(ForwardVariant variant)
    {
        var data = SyntheticFetData.Biased(SyntheticFetData.ClassicNetwork, "classic", Freqs, 1e-4,
                                           SyntheticFetData.PinchOffPoint, SyntheticFetData.ForwardPoint(variant));
        var fit = new NetworkFitSettings
        {
            Method = NetworkFitMethod.ColdFet, ForwardVariant = variant,
            ChannelResistance = variant == ForwardVariant.Moderate ? 1.5 : null,
        };
        var (cmc, doc) = SyntheticFetData.Document("classic-shell", fit, Elements.ToDictionary(e => e.Key, e => e.Value.Start));

        var r = NetworkFit.Run(cmc, doc, new Dictionary<string, NormalisedData> { ["bias"] = data });

        output.WriteLine($"{r.Evaluations} evaluations, cost {r.Cost:E3}; " + string.Join(" | ", r.Report.Lines));
        foreach (var (name, (truth, _)) in Elements)
            output.WriteLine($"{variant} {name}: {r.Values[name]:G6} (truth {truth:G6}), relative error {Math.Abs(r.Values[name] - truth) / truth:E2}");
        foreach (var (name, (truth, _)) in Elements)
        {
            double err = Math.Abs(r.Values[name] - truth) / truth;
            double tol = name is "Ls" or "Cpgd" ? 0.05 : 0.01;
            Assert.True(err < tol, $"{name}: {r.Values[name]:G6} against {truth:G6}");
        }
    }

    /// <summary>A switch's off state is mostly intrinsic drain–source capacitance. Without PinchOffCds the pinch-off core
    /// has none, and the fit puts it in Cpd, outside the feed inductances; with it, Cpd comes back as the pads' own.</summary>
    [Fact]
    public void APinchedOffDrainSourceCapacitance_StaysInsideTheFeeds_WithPinchOffCds()
    {
        var (pinch, _) = SyntheticFetData.PinchOffPoint;
        var data = SyntheticFetData.Biased(SyntheticFetData.ClassicNetwork, "classic", Freqs, 0,
                                           (pinch, SyntheticFetData.PinchOffCore(0.12e-12, 0.10e-12, 0.25e-12)),
                                           SyntheticFetData.ForwardPoint(ForwardVariant.Extreme));
        double Cpd(bool cds)
        {
            var (cmc, doc) = SyntheticFetData.Document("classic-shell", new NetworkFitSettings { Method = NetworkFitMethod.ColdFet, PinchOffCds = cds },
                                                       Elements.ToDictionary(e => e.Key, e => e.Value.Start));
            return NetworkFit.Run(cmc, doc, new Dictionary<string, NormalisedData> { ["bias"] = data }).Values["Cpd"];
        }
        double without = Cpd(false), with = Cpd(true);
        output.WriteLine($"Cpd truth 30 fF: without PinchOffCds {without * 1e15:G4} fF, with {with * 1e15:G4} fF");
        Assert.True(without > 2 * 30e-15, $"{without}");
        Assert.InRange(with, 0.95 * 30e-15, 1.05 * 30e-15);
    }

    [Fact]
    public void MissingColdBias_IsRefused_NamingIt()
    {
        var data = SyntheticFetData.Biased(SyntheticFetData.ClassicNetwork, "classic", Freqs, 0, SyntheticFetData.ActivePoints);
        var (cmc, doc) = SyntheticFetData.Document("classic-shell", new NetworkFitSettings { Method = NetworkFitMethod.ColdFet },
                                                   Elements.ToDictionary(e => e.Key, e => e.Value.Start));

        var ex = Assert.Throws<ModelingException>(() =>
            NetworkFit.Run(cmc, doc, new Dictionary<string, NormalisedData> { ["bias"] = data }));
        Assert.Equal("Cold-FET: it needs a pinch-off point: S at Vds = 0 V with Vgs below threshold; none of the data is one.", ex.Message);
    }

    /// <summary>Measured common gate behind a large gate-bias resistor, the converted gate admittance is noise: the forward
    /// point is found by its gate current flowing in, here with an admittance that reads capacitive.</summary>
    [Fact]
    public void ACommonGateForwardPoint_IsFoundByItsGateCurrent()
    {
        var (pinch, pinchCore) = SyntheticFetData.PinchOffPoint;
        var cs = SyntheticFetData.Biased(SyntheticFetData.ClassicNetwork, "classic", Freqs, 0,
                                         (pinch, pinchCore), (new BiasPoint("forward", 1.5, 0, 2e-5, 0), pinchCore));
        var s = cs.S!.ToArray();
        for (int b = 0; b < s.Length; b += 4)
        {
            var g = NetworkAlgebra.YToS(TerminalConfiguration.Convert(NetworkAlgebra.SToY(new C2(s[b], s[b + 1], s[b + 2], s[b + 3]), 50),
                                                                       MeasuredConfiguration.CommonSource, MeasuredConfiguration.CommonGate), 50);
            (s[b], s[b + 1], s[b + 2], s[b + 3]) = (g.A, g.B, g.C, g.D);
        }
        var (cmc, doc) = SyntheticFetData.Document("classic-shell", new NetworkFitSettings { Method = NetworkFitMethod.ColdFet },
                                                   Elements.ToDictionary(e => e.Key, e => e.Value.Start));
        doc = doc with { DataSets = [doc.DataSets[0] with { Conditions = doc.DataSets[0].Conditions with { Configuration = MeasuredConfiguration.CommonGate } }] };

        var problem = NetworkFitProblem.Build(cmc, doc, new Dictionary<string, NormalisedData> { ["bias"] = new NormalisedData
        {
            Points = cs.Points, Ports = 2, FrequenciesHz = cs.FrequenciesHz, S = s, Z0 = 50,
        } });
        Assert.Equal(new PointRef("bias", "forward"), problem.ForwardPoint);
    }
}

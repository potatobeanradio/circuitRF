using System.Numerics;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using CircuitRF.Engine.Optimization;
using RfCore;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief MC-FAM: one scalable FET fitted to every size at once. Gate (a): an invented switch family of seven sizes, measured
/// common gate behind 15 kΩ with 1e-4 noise on S — each size fitted alone, as today, gives values <c>model scale</c> cannot
/// explain, and the joint fit recovers every base value and every rule, and predicts the held-out size.
/// </summary>
public sealed class JointFamilyFitTests(ITestOutputHelper output)
{
    private static readonly NetworkFitSettings ColdFet = new() { Method = NetworkFitMethod.ColdFet, PinchOffCds = true };

    /// <summary>Gate (a). Minutes, not seconds: six sizes fitted alone, then three joint starts each choosing five rules.</summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public void TheJointFit_RecoversEveryBaseValueAndRule_AndPredictsTheHeldOutSize()
    {
        var (cmc, doc, data) = SyntheticSwitchFamily.Document(SyntheticSwitchFamily.Sizes, ColdFet);
        var held = DeviceSizes.HeldOut(doc, data)!;
        Assert.Equal(new DeviceSize(4, 75e-6), held);
        var training = SyntheticSwitchFamily.Sizes.Where(z => !z.Same(held)).ToList();

        // The gap: each size fitted alone, as a one-size document is, and model scale run over the six documents.
        var docs = training.Select(z => PerSizeDocument(cmc, doc, data, z)).ToList();
        var scale = PeripheryScalingFit.Run(docs[0], docs.Skip(1).ToList());
        var free = SyntheticSwitchFamily.Truth.Keys.ToList();
        foreach (var c in scale.Choices.Where(c => free.Contains(c.Variable)))
            output.WriteLine($"alone, model scale: {c.Variable} → {c.Chosen}, RMS {(c.Spread - 1) * 100:0.#} % ({string.Join(", ", c.Values.Select(x => x.ToString("G3")))})");
        // (Here Cpd, the drain pad, wanders by a factor of three — traded against the core's own drain capacitance — and the
        // feeds and access resistances by about a fifth.)
        double worst = scale.Choices.Where(c => free.Contains(c.Variable)).Max(c => c.Spread);
        Assert.True(worst > PeripheryScalingFit.PoorSpread, $"model scale explains every variable within {worst}");

        // The joint fit.
        var r = NetworkFit.Run(cmc, doc, data);
        foreach (string line in r.FamilyLines) output.WriteLine(line);
        output.WriteLine($"{r.Evaluations} evaluations");
        foreach (var (name, (truth, rule)) in SyntheticSwitchFamily.Truth)
            output.WriteLine($"{name}: {r.Values[name]:G5} (truth {truth:G5}), rule {r.Rules![name]} (truth {rule})");
        foreach (var (name, (truth, rule)) in SyntheticSwitchFamily.Truth)
        {
            Assert.True(Math.Abs(r.Values[name] / truth - 1) < 0.05, $"{name}: {r.Values[name]:G5} against {truth:G5}");
            Assert.Equal(rule, r.Rules![name]);
        }

        // The held-out size, which trained nothing: the family network at its size, around the shared cores at its periphery,
        // against its measurement — held to MC-CG's S tolerances.
        Assert.NotNull(r.Core);
        double k = DeviceSizes.Ratio(held, SyntheticSwitchFamily.Base);
        var scaled = DeviceSizes.Scaled(r.Values, n => r.Rules!.GetValueOrDefault(n, PeripheryScaling.Fixed), held, SyntheticSwitchFamily.Base);
        string pinch = $"define dut (g d s)\nC:CGS g s C={r.Core!["Cgs"] * k:R}\nC:CGD g d C={r.Core["Cgd"] * k:R}\nC:CDS d s C={r.Core["Cds"] * k:R}\nend\n";
        string forward = "define dut (g d s)\nR:RG g x R=1e-6\nR:RD d x R=1e-6\nR:RS s x R=1e-6\nend\n";
        var rng = new SplitMix64(1);
        Complex[] predicted = [.. SyntheticSwitchFamily.CommonGateS(held, pinch, 0, rng, scaled),
                               .. SyntheticSwitchFamily.CommonGateS(held, forward, 0, rng, scaled)];
        var measured = data[SyntheticSwitchFamily.SetName(held)].S!;
        var dS = new List<double>();
        double worstVswr = 1;
        for (int b = 0; b < measured.Length; b += 4)
        {
            dS.Add(Enumerable.Range(0, 4).Max(e => (predicted[b + e] - measured[b + e]).Magnitude));
            worstVswr = Math.Max(worstVswr, Math.Max(RfHelpers.VswrFromGamma(predicted[b], measured[b]),
                                                     RfHelpers.VswrFromGamma(predicted[b + 3], measured[b + 3])));
        }
        dS.Sort();
        double median = dS[dS.Count / 2], p95 = dS[(int)(0.95 * (dS.Count - 1))];
        output.WriteLine($"held-out {held}: |ΔS| median {median:G3}, 95 % {p95:G3}; S11/S22 VSWR between prediction and measurement ≤ {worstVswr:G4}");
        // The gate's own |ΔS| over the whole band, held at the bounds it was set with (the validation's defaults then).
        Assert.True(median < 0.01, $"median {median}");
        Assert.True(p95 < 0.03, $"95 % {p95}");
    }

    /// <summary>One size alone, as a one-size document fits it today — its own base periphery, no size condition — written
    /// beside the family's so model scale can read it.</summary>
    private static string PerSizeDocument(string familyCmc, CmcDocument doc, Dictionary<string, NormalisedData> data, DeviceSize z)
    {
        string name = SyntheticSwitchFamily.SetName(z);
        var set = doc.DataSets.Single(s => s.Name == name);
        var one = doc with
        {
            BasePeriphery = new BasePeriphery(z.Fingers, $"{z.UnitWidth * 1e6:G6} um"),
            DataSets = [set with { Conditions = set.Conditions with { Fingers = null, UnitWidth = null } }],
            Family = new CmcFamily(),
        };
        string path = Path.Combine(Path.GetDirectoryName(familyCmc)!, name + ".cmc");
        var fit = NetworkFit.Run(path, one, new Dictionary<string, NormalisedData> { [name] = data[name] });
        CmcFile.Write(path, NetworkFit.Apply(one, fit));
        return path;
    }
}

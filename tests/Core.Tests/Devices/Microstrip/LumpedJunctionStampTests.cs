using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Tests.Devices.Microstrip;

/// <summary>A junction's picohenries stay picohenries near DC: the envelope takes its baseband from stamps at 1 and 2 Hz, and an inductor
/// folded into the nodes as 1/(jωL) is there a capacitor of 10^8 F, whose rounding makes the run diverge.
/// Not the tee: its arms are lines, so the envelope holds it at DC in the baseband.</summary>
public class LumpedJunctionStampTests
{
    private const double H = 0.508e-3, T = 35e-6, Er = 3.66, Sigma = 5.8e7;

    [Theory]
    [InlineData("step")] [InlineData("miter")] [InlineData("bend")] [InlineData("cross")]
    public void NoEntryChangesFasterThanItsOwnReactance_NearDc(string part)
    {
        ComponentModel model = part switch
        {
            "step" => new MicrostripStepModel(1.12e-3, 4.4e-3, H, T, Er, "S"),
            "miter" => new MicrostripMiterBendModel(1.12e-3, 90.0, 0.5, H, T, Er, Sigma, 0.0, "M"),
            "bend" => new MicrostripBendModel(1.12e-3, 90.0, MicrostripBendMiter.None, H, T, Er, Sigma, 0.0, "B"),
            _ => new MicrostripCrossModel(1.0e-3, 1.0e-3, 0.8e-3, 0.8e-3, H, T, Er, Sigma, 0.0, "X"),
        };
        var ec = new ElaboratedComponent(part, part, [.. Enumerable.Range(1, model.PortCount)], new Dictionary<string, Value>(), model);
        List<(string Key, Complex V)> At(double omega)
        {
            var mna = new CapturingMnaContext();
            ec.Stamp(mna, omega);
            return [.. mna.Entries.Select(e => ($"n{e.Key}", e.Value)), .. mna.NodeConstraints.Select(e => ($"c{e.Key}", e.Value)),
                    .. mna.NodeCouplings.Select(e => ($"k{e.Key}", e.Value)), .. mna.BranchConstraints.Select(e => ($"b{e.Key}", e.Value))];
        }
        const double d = 2 * Math.PI;
        var one = At(d).ToDictionary(e => e.Key, e => e.V);
        foreach (var (key, v) in At(2 * d))
            Assert.True(((v - one[key]) / d).Magnitude < 1e-9, $"{part} {key}: slope {((v - one[key]) / d).Magnitude:G3} (F or H)");
    }
}

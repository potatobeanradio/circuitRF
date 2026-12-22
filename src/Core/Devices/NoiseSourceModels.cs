using System.Numerics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Devices;

/// <summary>
/// A white noise CURRENT source between two nets, engine reference <c>Inoise</c>:
/// <c>Inoise:N1 a b I=2 pA</c>, where <c>I</c> is the rms current density in A/√Hz, so the source's single-sided
/// density is <c>I²</c> A²/Hz at every frequency.
///
/// <para><b>To the signal it is an open circuit</b>: it stamps nothing, and is seen only by the noise analyses (the
/// S-parameter noise analysis and harmonic-balance noise), through the same <see cref="ComponentModel.NoiseSources"/>
/// seam a device's own sources use. It is what a model writes for a noise its circuit elements do not carry: a gate
/// leakage current's shot noise, a measured excess noise, or an element of another simulator's netlist that is
/// nothing but a noise source. Its density does not follow any temperature; <c>Noise=no</c> silences it like any part.</para>
/// </summary>
public sealed class NoiseCurrentModel(IReadOnlyDictionary<string, Value> parameters) : ComponentModel
{
    public const string TypeName = "Inoise";

    /// <summary>The density, A²/Hz.</summary>
    private readonly double _psd = NoiseSourceDensity.Square(parameters, "I", TypeName);

    public override int       PortCount => 2;
    public override ModelKind Kind      => ModelKind.Linear;

    public override IReadOnlyList<NoiseSourceDecl> NoiseSources => [new("inoise", 0, 1)];

    /// <summary>Nothing: an ideal current source of zero mean is an open circuit.</summary>
    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega) { }

    /// <summary>White, whatever the state and the temperature.</summary>
    public override void EvaluateNoise(in PortVoltages v, double kelvin, Span<NoiseDensity> into) => into[0] = new(_psd);
}

/// <summary>
/// A white noise VOLTAGE source in series between two nets, engine reference <c>Vnoise</c>:
/// <c>Vnoise:N1 a b V=3 nV</c>, where <c>V</c> is the rms voltage density in V/√Hz, so the source's single-sided density
/// is <c>V²</c> V²/Hz at every frequency.
///
/// <para><b>To the signal it is a short</b>, at DC and at every frequency: it is placed in series with whatever its
/// noise belongs to, and changes no S-parameter, bias or waveform.</para>
///
/// <para><b>How a series voltage reaches an analysis that takes noise as node currents.</b> Every noise source here is
/// a current between two nodes. The element is therefore a gyrator of 1 S whose second port runs from an internal node
/// to ground and carries nothing but a noise current of density <c>V²</c>: a gyrator port driven by a current source
/// alone holds the other port at <c>−i/g</c> volts with zero impedance, which is an ideal voltage source of the stated
/// density. The gyrator is lossless, adds no unknown beyond the internal node, and needs no branch row, so the
/// harmonic-balance and S-parameter noise analyses read it exactly as they read a device's own sources.</para>
///
/// <para>Two such sources in a loop with nothing else, or one across an ideal voltage source, make the circuit singular,
/// as two ideal voltage sources would.</para>
/// </summary>
public sealed class NoiseVoltageModel(IReadOnlyDictionary<string, Value> parameters) : ComponentModel
{
    public const string TypeName = "Vnoise";

    /// <summary>The gyrator's transconductance, S: the internal node's current density is <c>(G·V)²</c>.</summary>
    private const double G = 1.0;

    /// <summary>Two ports, in ± pairs: [a, b] as drawn, then [internal, ground], minted by the elaborator.</summary>
    public override int       PortCount => 2;
    public override ModelKind Kind      => ModelKind.Linear;

    public override string[] TerminalNames => ["+", "-"];

    /// <summary>The internal node's current density, A²/Hz: <c>(G·V)²</c>.</summary>
    private readonly double _psd = G * G * NoiseSourceDensity.Square(parameters, "V", TypeName);

    public override IReadOnlyList<NoiseSourceDecl> NoiseSources => [new("vnoise", 2, 3)];

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (c.Nodes.Length != 4)
            throw new InvalidOperationException($"Vnoise '{c.InstancePath}': expected 2 nets; got {c.Nodes.Length - 2}.");
        int a = c.Nodes[0], b = c.Nodes[1], x = c.Nodes[2];
        // i(a→b) = G·v(x);  the internal port's current = −G·(v(a) − v(b)).
        mna.AddBlockAdmittance(a, x, +G);
        mna.AddBlockAdmittance(b, x, -G);
        mna.AddBlockAdmittance(x, a, -G);
        mna.AddBlockAdmittance(x, b, +G);
    }

    /// <summary>White, whatever the state and the temperature.</summary>
    public override void EvaluateNoise(in PortVoltages v, double kelvin, Span<NoiseDensity> into) => into[0] = new(_psd);
}

/// <summary>The two noise sources' shared reading of their rms density.</summary>
internal static class NoiseSourceDensity
{
    /// <summary>The square of the rms density the instance states: absent is zero; negative, complex or not finite is a
    /// refusal naming the parameter.</summary>
    public static double Square(IReadOnlyDictionary<string, Value> parameters, string name, string type)
    {
        string? key = parameters.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (key is null) return 0.0;
        var v = parameters[key];
        double x = v.Kind == ValueKind.Real ? v.AsReal() : double.NaN;
        if (!double.IsFinite(x) || x < 0)
            throw new ParameterRefusalException(
                $"{type}: {name} is an rms noise density ({(name == "V" ? "V" : "A")}/\u221aHz), a real value of zero or more.");
        return x * x;
    }
}

using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// BONDPAD — a rectangular bond pad, <c>W</c> across and <c>L</c> along, fed at its centre, 1-port over the implicit
/// reference. The pin is where a bond wire lands, the middle of the metal.
///
/// <para><b>It is MLIN, as two open stubs.</b> Fed at the centre, the pad is two lengths of microstrip <c>W</c> wide and
/// <c>L/2</c> long in parallel, each ending in <see cref="MicrostripOpenEnd"/>'s end capacitance, evaluated by
/// <see cref="MicrostripLineModel"/> itself. Their sum is stamped to ground. An open at DC.</para>
/// </summary>
public sealed class BondPadModel : ComponentModel, IReportsWarnings
{
    public override int PortCount => 1;
    public override ModelKind Kind => ModelKind.Linear;

    /// <summary>One half of the pad, from its centre to one end; null when the pad has no area.</summary>
    public MicrostripLineModel? Half { get; }

    private readonly double _endExtension;
    private readonly MicrostripValidityReporter _reporter;

    public BondPadModel(double wMeters, double lMeters, double hMeters, double tMeters, double epsR,
        double sigmaSPerM, double tanD, string instancePath, double roughnessMeters = 0.0)
    {
        _reporter = new MicrostripValidityReporter(instancePath);
        if (wMeters <= 0 || lMeters <= 0) return;
        Half = new MicrostripLineModel(wMeters, lMeters / 2, hMeters, tMeters, epsR, sigmaSPerM, tanD, instancePath,
                                       roughnessMeters);
        _endExtension = MicrostripOpenEnd.Extension(wMeters, hMeters, epsR, Half.LineParameters(0.0).EeffStatic, _reporter);
    }

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() =>
        [.. _reporter.Drain(), .. Half?.DrainWarnings() ?? []];

    /// <summary>The pad's admittance to ground at <paramref name="freqHz"/>: both halves, each loaded by its open end.</summary>
    public Complex Admittance(double freqHz)
    {
        if (Half is null || freqHz <= 0.0) return Complex.Zero;
        double omega = 2.0 * Math.PI * freqHz;
        var p = Half.LineParameters(freqHz);
        var yEnd = new Complex(0.0, omega * MicrostripOpenEnd.Capacitance(_endExtension, p.Eeff, p.Z0));
        var (z0, gammaLength) = Half.LineAt(freqHz);
        var s = MicrostripAbcd.UniformSection(new Complex(z0, 0.0), gammaLength);
        var yHalf = (s.C + s.D * yEnd) / (s.A + s.B * yEnd);
        return 2.0 * yHalf;
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (omega <= 0.0) return;
        mna.AddAdmittance(c.Nodes[0], 0, Admittance(omega / (2.0 * Math.PI)));
    }
}

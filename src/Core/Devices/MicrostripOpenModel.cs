using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// The open end of a microstrip strip (<see cref="MicrostripStep.OpenEndCapacitance"/>): never placed, but inserted by the
/// elaborator on a microstrip part's pin that nothing else is connected to (<see cref="Elaboration.MicrostripStepInsertion"/>).
/// One pin; a capacitance to ground, the fringing field past the strip's end.
/// </summary>
public sealed class MicrostripOpenModel : ComponentModel, IReportsWarnings, ILumpedNetwork
{
    /// <summary>The engine token, which appears only in an elaborated netlist.</summary>
    public const string TypeName = "MOPEN";

    public override int PortCount => 1;
    public override ModelKind Kind => ModelKind.Linear;

    private readonly MicrostripValidityReporter _reporter;

    /// <summary>The end's capacitance to ground (F).</summary>
    public double C { get; }

    public MicrostripOpenModel(double wMeters, double hMeters, double tMeters, double epsR, string instancePath)
    {
        _reporter = new MicrostripValidityReporter(instancePath);
        C = MicrostripStep.OpenEndCapacitance(wMeters, hMeters, tMeters, epsR, _reporter);
    }

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    public LumpedNetwork? Lumped => new(1, 0, [new LumpedElement('C', 0, LumpedNetwork.Ground, C)]);

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (omega <= 0.0) return;   // DC: an open
        mna.AddAdmittance(c.Nodes[0], 0, new Complex(0.0, omega * C));
    }
}

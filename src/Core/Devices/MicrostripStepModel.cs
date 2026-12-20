using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// A microstrip width step (<see cref="MicrostripStep"/>): never placed, but inserted by the elaborator where two microstrip
/// parts of different widths meet (<see cref="Elaboration.MicrostripStepInsertion"/>). Pin 1 is the narrow side and pin 2 the
/// wide side: the series L, then the shunt C at pin 2.
/// </summary>
public sealed class MicrostripStepModel : ComponentModel, IReportsWarnings, ILumpedNetwork
{
    /// <summary>The engine token, which appears only in an elaborated netlist.</summary>
    public const string TypeName = "MSTEP";

    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;

    private readonly MicrostripValidityReporter _reporter;

    /// <summary>The series inductance on the narrow side (H).</summary>
    public double L { get; }

    /// <summary>The shunt capacitance at the step's plane (F).</summary>
    public double C { get; }

    public MicrostripStepModel(double wNarrowMeters, double wWideMeters, double hMeters, double tMeters, double epsR, string instancePath)
    {
        _reporter = new MicrostripValidityReporter(instancePath);
        (L, C) = MicrostripStep.Compute(wNarrowMeters, wWideMeters, hMeters, tMeters, epsR, _reporter);
    }

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    public LumpedNetwork? Lumped => new(2, 0,
    [
        new LumpedElement('L', 0, 1, L),
        new LumpedElement('C', 1, LumpedNetwork.Ground, C),
    ]);

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        int n1 = c.Nodes[0], n2 = c.Nodes[1];
        if (omega <= 0.0)
        {
            // DC: the inductor is a short and the capacitor open — the two lines are one conductor.
            mna.AddAdmittance(n1, n2, new Complex(1.0e9, 0.0));
            return;
        }

        // The inductor between the pins, the capacitor from the wide pin to ground.
        var y = 1.0 / new Complex(0.0, omega * L);
        mna.AddAdmittance(n1, n2, y);
        mna.AddAdmittance(n2, 0, new Complex(0.0, omega * C));
    }
}

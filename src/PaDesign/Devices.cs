namespace CircuitRF.PaDesign;

/// <summary>A device as the evaluator sees it: a current generator with a supply, a swing limit and a peak current.
/// Level 0 is <see cref="IdealDevice"/>. Higher levels (§7.2: feedback capacitance, off-state, a nonlinear model) add
/// their linear parts to the network at the generator plane and may refine the current law; they implement this.</summary>
public interface IDevice
{
    string Name { get; }
    /// <summary>0 for an ideal current generator; see §7.2.</summary>
    int Level { get; }
    /// <summary>Supply voltage, V. DC power is this times the DC current.</summary>
    double Vdd { get; }
    /// <summary>The most the fundamental drain voltage may swing, V (D-6).</summary>
    double SwingLimit { get; }
    /// <summary>Fundamental drain current at full drive, A (peak of the phasor).</summary>
    double PeakCurrent { get; }
}

/// <summary>Level 0: an ideal current generator with a knee. Its swing limit is the supply less the knee.</summary>
public sealed record IdealDevice(string Name, double Vdd, double Knee, double PeakCurrent) : IDevice
{
    public int Level => 0;
    public double SwingLimit => Vdd - Knee;
}

public enum ConductionLaw
{
    /// <summary>Class B from zero drive: fundamental proportional to drive, DC 2/π of it.</summary>
    ClassB,
    /// <summary>Fundamental linear from the turn-on drive to full, DC 2/π of it: the textbook peaking device.</summary>
    Linear,
    /// <summary>A class-C device biased to turn on at <see cref="DriveLaw.TurnOn"/>: conduction angle falls with drive.</summary>
    ClassC,
}

/// <summary>How one device's current follows the common drive x (0 to 1, full drive at 1), and its phase.</summary>
public sealed record DriveLaw
{
    public ConductionLaw Law { get; init; } = ConductionLaw.ClassB;
    /// <summary>The drive at which the device turns on, as a fraction of full drive (βB, §6.1).</summary>
    public double TurnOn { get; init; }
    /// <summary>The lag of this device's current behind the reference at the centre frequency, degrees.</summary>
    public double PhaseDeg { get; init; }
    /// <summary>When set, the lag scales with f/f0 as a delay line's does; otherwise it is constant.</summary>
    public bool PhaseScales { get; init; } = true;
    /// <summary>An extra lag of this many degrees per unit of (f/f0 − 1): a delay adjustment.</summary>
    public double PhaseSlopeDeg { get; init; }
    /// <summary>θPM (§6.2): the lag at turn-on exceeds the lag at full drive by this, falling linearly to zero.</summary>
    public double PhaseModulationDeg { get; init; }

    public static DriveLaw Main(double phaseDeg = 0) => new() { Law = ConductionLaw.ClassB, PhaseDeg = phaseDeg };

    /// <summary>The fundamental as a fraction of the full-drive fundamental, and the DC current over the fundamental.</summary>
    public (double Fraction, double DcOverFundamental) Amplitude(double x)
    {
        double b = TurnOn;
        switch (Law)
        {
            case ConductionLaw.ClassB:
                return (Math.Max(x, 0), 2 / Math.PI);
            case ConductionLaw.Linear:
                return (x > b ? (x - b) / (1 - b) : 0, 2 / Math.PI);
            default:
                if (x <= b) return (0, 0);
                double f = Fundamental(x, b), full = Fundamental(1, b);
                return (f / full, Dc(x, b) / f);
        }
    }

    /// <summary>The lag in radians at normalized frequency <paramref name="fn"/> = f/f0 and drive <paramref name="x"/>.</summary>
    public double Lag(double fn, double x)
    {
        double deg = PhaseDeg * (PhaseScales ? fn : 1) + PhaseSlopeDeg * (fn - 1);
        if (PhaseModulationDeg != 0 && x > TurnOn) deg += PhaseModulationDeg * (1 - (x - TurnOn) / (1 - TurnOn));
        return deg * Math.PI / 180;
    }

    /// <summary>Fundamental of gm·max(0, v·cos ωt − b) for unit gm: v(θ − sin 2θ/2)/π, with cos θ = b/v.</summary>
    public static double Fundamental(double v, double b)
    {
        if (v <= b) return 0;
        double th = Math.Acos(Math.Clamp(b / v, -1, 1));
        return v * (th - Math.Sin(2 * th) / 2) / Math.PI;
    }

    /// <summary>DC of the same current: (v sin θ − bθ)/π.</summary>
    public static double Dc(double v, double b)
    {
        if (v <= b) return 0;
        double th = Math.Acos(Math.Clamp(b / v, -1, 1));
        return (v * Math.Sin(th) - b * th) / Math.PI;
    }

    /// <summary>Peak current over fundamental at full drive: 2 for class B, more for a class-C device (§5.1).</summary>
    public double PeakOverFundamental => Law == ConductionLaw.ClassC
        ? (1 - TurnOn) / Fundamental(1, TurnOn)
        : 2;
}

using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// MMITER — chamfered (mitred) microstrip bend of any miter fraction and any angle up to 120°, 2-port.
///
/// <para>Electrically: MLIN over the corner's own centre-line length between the planes
/// (<see cref="MicrostripMiterBend.CornerLength"/>), cut in half around a lumped excess
/// (series ΔL/2, shunt ΔC, series ΔL/2) taken from <see cref="MicrostripMiterBend"/>'s table. The line
/// physics — Z₀, εeff(f), conductor and dielectric loss — is <see cref="MicrostripLineModel.Propagation"/>,
/// the same function MLIN stamps with, so the corner section and the MLINs either side of it can
/// never disagree about the line. The excess does not depend on frequency and is resolved once, here.</para>
///
/// <para>Parameters (SI, resolved by the elaborator; the substrate injected as MLIN's is): <c>W</c> —
/// width (m). <c>Angle</c> — turn, counter-clockwise positive from the input arm (MBEND's
/// convention); only <c>|Angle|</c> is electrical. This constructor takes DEGREES; the factory receives
/// the elaborated value in radians (as TLIN's <c>E</c> and MCURVE's <c>Angle</c>) and converts once.
/// <c>M</c> — Douville-James miter fraction; <see cref="double.NaN"/> (absent) means their optimum
/// for the instance's own W/h, which is a right-angle fit: at any other angle it is applied as the
/// same FRACTION of the corner and the instance says so. <c>H</c>, <c>T</c>, <c>Er</c>,
/// <c>Sigma</c>, <c>TanD</c>, optional <c>Roughness</c> — exactly MLIN's.</para>
///
/// <para>Pins: perpendicular to each arm through the inner corner, <c>(W/2)·tan(θ/2)</c> from the
/// centre-line corner — MBEND's planes at 90° — or, for a chamfer reaching past that plane, where the
/// strip is full width again (<see cref="MicrostripMiterBend.PinOffset"/>), with the line in between
/// included in the model.</para>
/// </summary>
public sealed class MicrostripMiterBendModel : ComponentModel, IReportsWarnings, ITraceHeated
{
    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;

    private const double Mu0 = 4e-7 * Math.PI;
    private const double Eps0 = 8.8541878128e-12;

    private readonly double _wMeters, _hMeters, _tMeters, _epsR, _sigmaSPerM, _tanD, _roughnessMeters;
    private readonly MicrostripValidityReporter _reporter;

    /// <summary>The corner's centre-line length between the planes, metres.</summary>
    public double CornerLengthMeters { get; }

    /// <summary>Distance from the centre-line corner to each pin, metres
    /// (<see cref="MicrostripMiterBend.PinOffset"/>).</summary>
    public double PinOffsetMeters { get; }

    /// <summary>The miter fraction actually used (the Douville-James optimum when none was given).</summary>
    public double Miter { get; }

    /// <summary>Excess series inductance (H, total — half each side of the shunt).</summary>
    public double ExcessInductance { get; }

    /// <summary>Excess shunt capacitance (F).</summary>
    public double ExcessCapacitance { get; }

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    public MicrostripMiterBendModel(double wMeters, double angleDeg, double miter,
        double hMeters, double tMeters, double epsR, double sigmaSPerM, double tanD,
        string instancePath, double roughnessMeters = 0.0, TraceThermal? thermal = null)
    {
        _reporter = new MicrostripValidityReporter(instancePath);
        double m = miter;
        if (double.IsNaN(m) && wMeters > 0 && hMeters > 0)
        {
            m = MicrostripMiterBend.DouvilleJamesOptimum(wMeters, hMeters);
            double cap = MicrostripMiterBend.MaxMiter(angleDeg);
            if (m > cap)
            {
                _reporter.ReportOnce("MMITER:optimum-capped",
                    $"the Douville-James optimum M={m:G4} for W/h={wMeters / hMeters:G4} is past the deepest miter " +
                    $"characterised ({cap:G3}); M={cap:G3} is used. Give M explicitly to silence this.");
                m = cap;
            }
            if (Math.Abs(Math.Abs(angleDeg) - 90.0) > 1e-9)
                _reporter.ReportOnce("MMITER:optimum-oblique",
                    $"no M was given, so the Douville-James right-angle optimum (M={m:G4}) is applied as a FRACTION " +
                    $"of the corner at Angle={Math.Abs(angleDeg):G4} deg; it is not an optimum there.");
        }

        if (MicrostripMiterBend.Refusal(wMeters, hMeters, angleDeg, m) is { } why)
            throw new ArgumentException(why.Render());

        _wMeters = wMeters; _hMeters = hMeters; _tMeters = tMeters; _epsR = epsR;
        _sigmaSPerM = sigmaSPerM; _tanD = tanD; _roughnessMeters = roughnessMeters;
        Miter = m;
        CornerLengthMeters = MicrostripMiterBend.CornerLength(wMeters, angleDeg);
        PinOffsetMeters = MicrostripMiterBend.PinOffset(wMeters, angleDeg, m);
        var (lambda, kappa) = MicrostripMiterBend.Excess(wMeters / hMeters, epsR, m, angleDeg, _reporter);
        ExcessInductance = Mu0 * hMeters * lambda;
        ExcessCapacitance = Eps0 * hMeters * kappa;
        if (thermal is not null)
            Trace = TraceBend.Corner(wMeters, hMeters, tMeters, epsR, sigmaSPerM, tanD, roughnessMeters, angleDeg, m, thermal);
    }

    /// <summary>The bend as heat sees it, along its mean path, when it states its board's thermal conductivity (<c>Kth</c>).</summary>
    public TraceLine? Trace { get; }

    /// <summary>The current out of pin 2, which the stamp holds as an unknown.</summary>
    public int CurrentRow { get; private set; } = -1;

    public Complex PinCurrentFromRow(double freqHz, Complex v2, Complex row)
    {
        var t = At(freqHz);
        return t.C * v2 + t.D * row;
    }

    public Complex PinCurrent(double freqHz, Complex v1, Complex v2)
    {
        var t = At(freqHz);
        return (t.D * v1 - v2) / t.B;   // AD − BC = 1
    }

    /// <summary>The chain matrix <see cref="Stamp"/> stamps: at DC, two pins tied together.</summary>
    private MicrostripAbcd At(double freqHz)
        => freqHz > 0.0 ? Abcd(freqHz) : new MicrostripAbcd(Complex.One, new Complex(1.0e-9, 0.0), Complex.Zero, Complex.One);

    /// <summary>The bend's chain matrix at <paramref name="freqHz"/> (&gt; 0).</summary>
    public MicrostripAbcd Abcd(double freqHz)
    {
        double omega = 2.0 * Math.PI * freqHz;
        var (z0, gamma) = MicrostripLineModel.Propagation(freqHz, _wMeters, _hMeters, _tMeters, _epsR,
                                                          _sigmaSPerM, _tanD, _roughnessMeters, _reporter);
        // Pin to centre-line corner: half the corner's own line plus, for a chamfer reaching past the
        // inner-corner plane, the full-width line from that plane out to the pin — PinOffset in all.
        var half = MicrostripAbcd.UniformSection(new Complex(z0, 0.0), gamma * PinOffsetMeters);
        var series = new MicrostripAbcd(Complex.One, new Complex(0.0, omega * ExcessInductance / 2.0), Complex.Zero, Complex.One);
        var shunt = new MicrostripAbcd(Complex.One, Complex.Zero, new Complex(0.0, omega * ExcessCapacitance), Complex.One);
        return half.Cascade(series).Cascade(shunt).Cascade(series).Cascade(half);
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        // The chain matrix as it is, with the current out of pin 2 an unknown: V1 = A·V2 + B·I, I1 = C·V2 + D·I. The excess inductance is usually
        // NEGATIVE (the current cuts the corner), so B comes close to zero and may change sign; its inverse, the nodal form, is then a large number
        // that varies as 1/ω. The envelope steps a stamp by its value and slope in jω: from 1/B that is a circuit whose energy grows, from A…D it is
        // the corner's own small L and C. The same unknown at every ω, DC included, for the same reason.
        int n1 = c.Nodes[0], n2 = c.Nodes[1], b = mna.AddBranch();
        var t = At(omega / (2.0 * Math.PI));
        CurrentRow = b;
        mna.AddBlockAdmittance(n1, n2, t.C);
        mna.AddBranchCurrent(b, n1, n2);
        mna.AddNodeBranchCoupling(n1, b, t.D - Complex.One);
        mna.AddConstraint(b, n1, Complex.One);
        mna.AddConstraint(b, n2, -t.A);
        mna.AddBranchConstraint(b, b, -t.B);
    }
}

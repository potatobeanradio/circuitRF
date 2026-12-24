using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Devices;

/// <summary>
/// A 2-port, ground-referenced uniform line stamped from its <see cref="LineParameters"/> by
/// <see cref="TLineModel.StampUniformLine"/>, as MLIN, CPWG and SLIN are. Lossless at DC: a short from end to end.
/// </summary>
public abstract class UniformLineModel(string kind, double lMeters, string instancePath)
    : ComponentModel, IPlanarLineModel, IDcShortedTerminals, IUniformLine
{
    protected MicrostripValidityReporter Reporter { get; } = new(instancePath);

    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; } = [(0, 1)];
    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;
    public string LineKind => kind;
    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => Reporter.Drain();

    public abstract MicrostripLineParameters LineParameters(double freqHz);

    public (double Z0, Complex GammaLength) LineAt(double freqHz)
    {
        var p = LineParameters(freqHz);
        return (p.Z0, new Complex(p.AlphaNpPerM * lMeters, p.PhaseRadPerM * lMeters));
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        var (z0, gammaLength) = LineAt(omega / (2.0 * Math.PI));
        TLineModel.StampUniformLine(mna, c.Nodes[0], c.Nodes[1], new Complex(z0, 0.0), gammaLength);
    }

    /// <summary>Refuses a length of the cross-section that is not positive.</summary>
    protected void NeedPositive(string name, double value)
    {
        if (!(value > 0.0))
            throw new ArgumentException(Diagnostic.Create("device.uniform-line.not-positive", DiagnosticSeverity.Error,
                "{part}: {name}={value} m must be positive.", ("part", kind), ("name", name), ("value", value)).Render());
    }

    protected void NeedDielectric(double epsR)
    {
        if (!(epsR >= 1.0))
            throw new ArgumentException(Diagnostic.Create("device.uniform-line.er-below-one", DiagnosticSeverity.Error,
                "{part}: Er={er} is below 1; a dielectric's relative permittivity is at least that of vacuum.",
                ("part", kind), ("er", epsR)).Render());
    }
}

/// <summary>
/// CPW — a coplanar waveguide with NO plane under it: a strip <c>W</c> wide, a gap <c>G</c> to wide ground copper on each
/// side, a slab <c>H</c> high under them and air below that. Parameters (SI): <c>W</c>, <c>G</c>, <c>L</c>, <c>H</c>,
/// <c>T</c>, <c>Er</c>, <c>TanD</c>, <c>Sigma</c>, optional <c>Roughness</c>; a schematic instance's substrate is injected
/// from its technology (<c>PlanarLineSubstrateInjection</c>). The physics is <see cref="CoplanarWaveguide"/>'s.
///
/// <para>The model carries the coplanar mode with both side grounds at one potential. The ground strips' own mode, which a
/// bridge or a bond wire between them suppresses, is not in it.</para>
/// </summary>
public sealed class UngroundedCoplanarLineModel : UniformLineModel
{
    public const string TypeName = "CPW";

    private readonly double _w, _g, _h, _t, _er, _sigma, _tanD, _roughness;

    public UngroundedCoplanarLineModel(double wMeters, double gMeters, double lMeters, double hMeters, double tMeters,
        double epsR, double sigmaSPerM, double tanD, string instancePath, double roughnessMeters = 0.0)
        : base(TypeName, lMeters, instancePath)
    {
        _w = wMeters; _g = gMeters; _h = hMeters; _t = tMeters; _er = epsR; _sigma = sigmaSPerM; _tanD = tanD; _roughness = roughnessMeters;
        NeedPositive("W", _w); NeedPositive("G", _g); NeedPositive("H", _h);
        NeedDielectric(_er);
    }

    public override MicrostripLineParameters LineParameters(double freqHz)
    {
        Reporter.CheckRange("CPW (Ghione-Naldi)", "T/G", _t / _g, GroundedCoplanar.TOverGRange.Min, GroundedCoplanar.TOverGRange.Max);
        if (freqHz > 0)
        {
            const string disp = "CPW dispersion (Frankel)";
            Reporter.CheckRange(disp, "W/G", _w / _g, GroundedCoplanar.DispersionWOverGRange.Min, GroundedCoplanar.DispersionWOverGRange.Max);
            Reporter.CheckRange(disp, "W/H", _w / _h, GroundedCoplanar.DispersionWOverHRange.Min, GroundedCoplanar.DispersionWOverHRange.Max);
        }
        return CoplanarWaveguide.At(freqHz, _w, _g, _h, _t, _er, _sigma, _tanD, _roughness);
    }
}

/// <summary>
/// GSLIN — a stripline with ground copper a gap <c>G</c> away on each side of it, on its own layer. Parameters (SI): <c>W</c>,
/// <c>G</c>, <c>L</c>, <c>H1</c> to the plane above, <c>H2</c> to the plane below, <c>T</c>, <c>Er</c>, <c>TanD</c>,
/// <c>Sigma</c>, optional <c>Roughness</c>, the substrate injected as SLIN's is. The physics is <see cref="ShieldedCoplanar"/>'s.
///
/// <para>The side grounds and the two planes are one conductor: vias along the grounds are what makes them so.</para>
/// </summary>
public sealed class GroundedStriplineModel : UniformLineModel
{
    public const string TypeName = "GSLIN";

    private readonly double _w, _g, _h1, _h2, _t, _er, _sigma, _tanD, _roughness;

    public GroundedStriplineModel(double wMeters, double gMeters, double lMeters, double h1Meters, double h2Meters, double tMeters,
        double epsR, double sigmaSPerM, double tanD, string instancePath, double roughnessMeters = 0.0)
        : base(TypeName, lMeters, instancePath)
    {
        (_w, _g, _h1, _h2, _t) = (wMeters, gMeters, h1Meters, h2Meters, tMeters);
        (_er, _sigma, _tanD, _roughness) = (epsR, sigmaSPerM, tanD, roughnessMeters);
        NeedPositive("W", _w); NeedPositive("G", _g); NeedPositive("H1", _h1); NeedPositive("H2", _h2);
        NeedDielectric(_er);
    }

    public override MicrostripLineParameters LineParameters(double freqHz)
    {
        Reporter.CheckRange(TypeName, "T/G", _t / _g, ShieldedCoplanar.TOverGRange.Min, ShieldedCoplanar.TOverGRange.Max);
        Reporter.CheckRange(TypeName, "max(H1,H2)/min(H1,H2)", Math.Max(_h1, _h2) / Math.Min(_h1, _h2),
            Stripline.OffsetRatioRange.Min, Stripline.OffsetRatioRange.Max);
        return ShieldedCoplanar.At(freqHz, _w, _g, _h1, _h2, _t, _er, _sigma, _tanD, _roughness);
    }
}

/// <summary>
/// COAX — a coaxial line, exact TEM: Z₀ = (η₀/2π)·ln(Do/Di)/√εr at every frequency, conductor loss from both conductors'
/// skin resistance, dielectric loss π·√εr·tanδ/λ₀. Parameters (SI): <c>Di</c> the inner conductor's diameter, <c>Do</c> the
/// outer conductor's inside diameter, <c>L</c>, <c>Er</c>, <c>TanD</c>, <c>Sigma</c> (both conductors), optional
/// <c>Roughness</c>. The shield is ground. Said once above the TE₁₁ mode's cutoff, where a coaxial line is no longer single-mode.
/// </summary>
public sealed class CoaxialLineModel : UniformLineModel
{
    public const string TypeName = "COAX";

    /// <summary>A 3 mm semi-rigid line in PTFE, 50 Ω: what an instance that states nothing is.</summary>
    public const double DefaultInnerMeters = 0.91e-3, DefaultOuterMeters = 3.05e-3, DefaultEpsR = 2.1, DefaultTanD = 3e-4;

    private readonly double _di, _do, _er, _sigma, _tanD, _roughness, _offset;

    public CoaxialLineModel(double innerMeters, double outerMeters, double lMeters, double epsR, double sigmaSPerM, double tanD,
        string instancePath, double roughnessMeters = 0.0, double offsetMeters = 0.0) : base(TypeName, lMeters, instancePath)
    {
        _offset = Math.Abs(offsetMeters);
        _di = innerMeters; _do = outerMeters; _er = epsR; _sigma = sigmaSPerM; _tanD = tanD; _roughness = roughnessMeters;
        NeedPositive("Di", _di);
        NeedDielectric(_er);
        if (!(_do > _di))
            throw new ArgumentException(Diagnostic.Create("device.coax.inside-out", DiagnosticSeverity.Error,
                "COAX: the outer diameter Do={do} m must be larger than the inner diameter Di={di} m.", ("do", _do), ("di", _di)).Render());
        if (!(_offset < (_do - _di) / 2))
            throw new ArgumentException(Diagnostic.Create("device.coax.pin-touches", DiagnosticSeverity.Error,
                "COAX: with its pin {offset} m off centre the inner conductor touches the outer one. Offset must be below {most} m.",
                ("offset", _offset), ("most", (_do - _di) / 2)).Render());
    }

    /// <summary>The TE₁₁ mode's cutoff, to a few percent: one wavelength round the mean circumference.</summary>
    public double CutoffHz => MicrostripLoss.SpeedOfLight / (Math.PI * (_di + _do) / 2 * Math.Sqrt(_er));

    public override MicrostripLineParameters LineParameters(double freqHz)
    {
        if (freqHz > CutoffHz)
            Reporter.ReportOnce("COAX:te11", $"above about {CutoffHz / 1e9:G3} GHz this coaxial line also carries the TE11 mode; " +
                                             "the model is its TEM mode alone.");
        return At(freqHz, _di, _do, _er, _sigma, _tanD, _roughness, _offset);
    }

    /// <summary>The TEM mode of a pin <paramref name="offset"/> off the axis: two circles map to two concentric ones, so Z0 is exact, and
    /// the conductor loss is the inductance's change as each wall recedes by the skin depth.</summary>
    public static MicrostripLineParameters At(double freqHz, double di, double @do, double er, double sigma, double tanD, double roughness = 0, double offset = 0)
    {
        double a = di / 2, b = @do / 2, u = (a * a + b * b - offset * offset) / (2 * a * b);
        double z0 = PlanarLineLoss.Eta0 / (2 * Math.PI) * (offset == 0 ? Math.Log(@do / di) : Math.Acosh(u)) / Math.Sqrt(er);
        double walls = offset == 0 ? 1 / di + 1 / @do
            : ((b * b - a * a + offset * offset) / (2 * a * b * b) + (b * b - a * a - offset * offset) / (2 * a * a * b)) / (2 * Math.Sqrt(u * u - 1));
        if (!(freqHz > 0)) return new MicrostripLineParameters(z0, er, z0, er, 0, 0, 0);
        double conductor = sigma > 0 && !double.IsPositiveInfinity(sigma)
            ? MicrostripLoss.SurfaceResistance(freqHz, sigma) * walls / (2 * Math.PI * z0)
              * MicrostripLoss.RoughnessFactor(roughness, MicrostripLoss.SkinDepth(freqHz, sigma))
            : 0;
        double beta = 2 * Math.PI * freqHz / MicrostripLoss.SpeedOfLight * Math.Sqrt(er);
        double dielectric = beta / 2 * tanD;
        return new MicrostripLineParameters(z0, er, z0, er, conductor, dielectric, beta, CausalLoss.Phase(freqHz, conductor, 0, dielectric));
    }
}

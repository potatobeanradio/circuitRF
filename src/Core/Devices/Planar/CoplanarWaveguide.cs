using CircuitRF.Core.Devices.Microstrip;

namespace CircuitRF.Core.Devices.Planar;

/// <summary>
/// The coplanar waveguide with NO ground plane below it: a strip between two wide coplanar grounds on a slab of
/// finite height with air underneath. The CPW component (<see cref="UngroundedCoplanarLineModel"/>) stamps it. CPWG is
/// <see cref="GroundedCoplanar"/>, and this follows it term for term: capacitances in units of 2ε₀ per metre, the
/// same slot walls for the copper's thickness, the same dispersion and the same loss rules.
///
/// <para>Quasi-static, by conformal mapping (Ghione and Naldi, IEEE Trans. MTT 35(3), 260–267, 1987): the strip's two
/// half-planes give C_air = 2·K(k)/K(k′) with k = a/b, and the slab adds (εr − 1)·K(k₁)/K(k₁′) with
/// k₁ = sinh(πa/2h)/sinh(πb/2h). a = W/2 and b = W/2 + G.</para>
/// </summary>
public static class CoplanarWaveguide
{
    /// <summary>(C, C_air) in units of 2ε₀.</summary>
    public static (double C, double CAir) Capacitances(double w, double g, double h, double t, double er)
    {
        double a = w / 2, b = w / 2 + g;
        double air = 2 * EllipticRatio.Of(a / b, Math.Sqrt((b - a) * (b + a)) / b) + GroundedCoplanar.SlotWalls(g, t);
        // sinh(xa)/sinh(xb) with the growing exponentials divided out, so a line many heights wide does not overflow.
        double xa = Math.PI * a / (2 * h), xb = Math.PI * b / (2 * h);
        double k1 = Math.Exp(xa - xb) * (1 - Math.Exp(-2 * xa)) / (1 - Math.Exp(-2 * xb));
        return (air + (er - 1) * EllipticRatio.Of(k1, Math.Sqrt((1 - k1) * (1 + k1))), air);
    }

    /// <summary>The line at <paramref name="freqHz"/>, in the terms CPWG reports.</summary>
    public static MicrostripLineParameters At(double freqHz, double w, double g, double h, double t, double er, double sigma, double tanD,
        double roughness = 0)
    {
        var (c, cAir) = Capacitances(w, g, h, t, er);
        double eeffStatic = c / cAir, z0Static = PlanarLineLoss.Eta0 / 2 / Math.Sqrt(c * cAir);
        if (freqHz <= 0) return new MicrostripLineParameters(z0Static, eeffStatic, z0Static, eeffStatic, 0, 0, 0);

        double eeff = GroundedCoplanar.FrankelEeff(freqHz, w, g, h, er, eeffStatic);
        double z0 = z0Static * Math.Sqrt(eeffStatic / eeff);
        double dn = PlanarLineLoss.RecessionFraction * (t > 0 ? Math.Min(Math.Min(w, g), t) : Math.Min(w, g));
        double dt = t > 0 ? 2 : 0;
        double Conductor(double f, double zz) => PlanarLineLoss.ConductorLossNpPerM(f, sigma, t, roughness, zz,
            d => PlanarLineLoss.Eta0 / 2 / Capacitances(w - 2 * d, g + 2 * d, h, t - dt * d, 1).CAir, dn);
        double conductor = Conductor(freqHz, z0);
        double dielectric = er > 1 ? MicrostripLoss.DielectricLossNpPerM(freqHz, er, eeff, tanD) : 0;
        double beta = 2 * Math.PI * freqHz / MicrostripLoss.SpeedOfLight * Math.Sqrt(eeff);
        return new MicrostripLineParameters(z0Static, eeffStatic, z0, eeff, conductor, dielectric, beta,
            CausalLoss.Phase(freqHz, conductor, Conductor(CausalLoss.ConductorFloorHz, z0Static), dielectric));
    }
}

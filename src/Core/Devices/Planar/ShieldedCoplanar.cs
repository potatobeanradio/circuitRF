using CircuitRF.Core.Devices.Microstrip;

namespace CircuitRF.Core.Devices.Planar;

/// <summary>
/// A stripline with ground copper beside it on its own layer: the GSLIN component
/// (<see cref="GroundedStriplineModel"/>) stamps it. One dielectric between the planes, so TEM: ε_eff = εr and every
/// number here is in air, a capacitance in units of 2ε₀ per metre as <see cref="GroundedCoplanar"/>'s are.
///
/// <para>Each half, up to a plane and down to one, is CPWG's own substrate half, K(k)/K(k′) with
/// k = tanh(πa/2h)/tanh(πb/2h), a = W/2 and b = W/2 + G; the slot walls carry the copper's thickness. Centred with thin copper
/// that is exact, and it is Cohn's stripline once the side grounds are far. Copper of a real thickness also fringes to the
/// planes, which the map has no place for and SLIN has, so where SLIN's capacitance is the larger the line is SLIN: the
/// side grounds only ever add capacitance.</para>
///
/// <para>Against the field solve over W/H 0.4-2.5, G/H 0.25-7.5 and H2/H1 to 2, Z₀ is within 3 % for copper up to a fifth of
/// the gap thick and 4.4 % up to a third.</para>
/// </summary>
public static class ShieldedCoplanar
{
    public static readonly ValidityRange TOverGRange = GroundedCoplanar.TOverGRange;

    /// <summary>The capacitance in air, in units of 2ε₀; <paramref name="h1"/> and <paramref name="h2"/> are the dielectric from
    /// the strip's faces to the plane above and below.</summary>
    public static double CAir(double w, double g, double h1, double h2, double t)
    {
        double a = w / 2, b = w / 2 + g;
        double Half(double h)
        {
            var (k, kp) = GroundedCoplanar.BackedModuli(a, b, h);
            return EllipticRatio.Of(k, kp);
        }
        return Math.Max(Half(h1) + Half(h2) + GroundedCoplanar.SlotWalls(g, t), PlanarLineLoss.Eta0 / 2 / Stripline.Z0Air(w, h1, h2, t));
    }

    public static double Z0Air(double w, double g, double h1, double h2, double t) => PlanarLineLoss.Eta0 / 2 / CAir(w, g, h1, h2, t);

    /// <summary>The line at <paramref name="freqHz"/>, in the terms SLIN reports.</summary>
    public static MicrostripLineParameters At(double freqHz, double w, double g, double h1, double h2, double t, double er, double sigma,
        double tanD, double roughness = 0)
    {
        double z0 = Z0Air(w, g, h1, h2, t) / Math.Sqrt(er);
        if (!(freqHz > 0)) return new MicrostripLineParameters(z0, er, z0, er, 0, 0, 0);
        double least = Math.Min(Math.Min(w, g), Math.Min(h1, h2));
        double dn = PlanarLineLoss.RecessionFraction * (t > 0 ? Math.Min(least, t) : least), dt = t > 0 ? 2 : 0;
        double Conductor(double f) => PlanarLineLoss.ConductorLossNpPerM(f, sigma, t, roughness, z0,
            d => Z0Air(w - 2 * d, g + 2 * d, h1 + 2 * d, h2 + 2 * d, t - dt * d), dn);
        double conductor = Conductor(freqHz);
        double beta = 2 * Math.PI * freqHz / MicrostripLoss.SpeedOfLight * Math.Sqrt(er), dielectric = beta / 2 * tanD;
        return new MicrostripLineParameters(z0, er, z0, er, conductor, dielectric, beta,
            CausalLoss.Phase(freqHz, conductor, Conductor(CausalLoss.ConductorFloorHz), dielectric));
    }
}

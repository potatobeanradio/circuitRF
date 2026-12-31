using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>The input match one device has inside the package: a MOS capacitor between two sets of bond wires (a T match), or an integrated
/// passive device, which adds a series L and a second shunt C on its own die, so the resistance is raised in two steps.</summary>
/// <param name="Pads">Bond pads: one that both sets of wires share, or two with a gap between, each with a port of its own in 3D. An IPD with
/// one has only its shunt C; a T match with two joins them.</param>
/// <param name="CGate">Shunt C where the gate wires land, F.</param>
/// <param name="Lser">The IPD's series L, H, and <paramref name="Rser"/> its loss, Ω.</param>
/// <param name="CLead">The IPD's shunt C where the gate lead's wires land, F.</param>
/// <param name="WireL">The gate wires' inductance the values are for, H.</param>
/// <param name="Wanted">The gate wires' inductance the match wants, H.</param>
/// <param name="Gate">The gate's own impedance and <paramref name="At"/> the one at the capacitor or the IPD's lead side, at the centre, Ω.</param>
public sealed record PackageInput(bool Ipd, int Pads, double CGate, double Lser, double Rser, double CLead, double WireL, double Wanted, Complex Gate, Complex At)
{
    /// <summary>The Q an IPD's inductor is given (assumed).</summary>
    public const double InductorQ = 30;

    /// <summary>Whether a series L stands between the two pads.</summary>
    public bool HasSeries => Ipd && Pads == 2;
    /// <summary>The bond pads each kind has unless it is given another number.</summary>
    public static int UsualPads(bool ipd) => ipd ? 2 : 1;

    /// <summary>The match that raises the gate of a device to <paramref name="target"/> Ω at <paramref name="f"/>. A capacitor or the L given
    /// (not zero) is kept; the rest follow from it.</summary>
    /// <param name="at">Where the match resonates when that is not <paramref name="f"/>, Hz: above it, the gate is still inductive and below its
    /// peak at <paramref name="f"/>. The impedances are the ones at <paramref name="f"/>.</param>
    /// <param name="lser">The series L of a match that has one; of one that has not, the gate wires' inductance.</param>
    /// <param name="wireL">The gate wires' inductance where it is known, H; null takes the one the match wants.</param>
    public static PackageInput Size(double rin, double cgs, double target, bool ipd, int pads, double f, double? wireL = null, double cGate = 0, double lser = 0, double cLead = 0, double at = 0)
    {
        bool series = ipd && pads == 2;
        double w = 2 * Math.PI * (at > 0 ? at : f), xc = 1 / (w * cgs);
        // L up and C across, from r to t: the reactance the L must leave
        static double Up(double r, double t) => t > r ? Math.Sqrt(r * (t - r)) : 0;
        static double Across(Complex z, double w) => z.Imaginary > 0 ? z.Imaginary / (w * (z.Real * z.Real + z.Imaginary * z.Imaginary)) : 0;
        static Complex Shunt(Complex z, double c, double w) => 1 / (1 / z + new Complex(0, w * c));
        double wanted = !series && lser > 0 ? lser : (xc + Up(rin, series ? Math.Sqrt(rin * target) : target)) / w, l = wireL ?? wanted;
        var z = new Complex(rin, w * l - xc);
        double c1 = cGate > 0 ? cGate : Across(z, w);
        z = Shunt(z, c1, w);
        double ls = 0, rs = 0, c2 = 0;
        if (series)
        {
            ls = lser > 0 ? lser : Math.Max(0, (Up(z.Real, target) - z.Imaginary) / w);
            rs = w * ls / InductorQ;
            z += new Complex(rs, w * ls);
            c2 = cLead > 0 ? cLead : Across(z, w);
            z = Shunt(z, c2, w);
        }
        if (at > 0 && at != f)
        {
            w = 2 * Math.PI * f; xc = 1 / (w * cgs);
            z = Shunt(new Complex(rin, w * l - xc), c1, w);
            if (series) z = Shunt(z + new Complex(rs, w * ls), c2, w);
        }
        return new PackageInput(ipd, pads, c1, ls, rs, c2, l, wanted, new Complex(rin, -xc), z);
    }
}

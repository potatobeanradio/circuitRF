// The drag point, projected onto the dragged element's locus AS THE CHART DRAWS IT.
//
// Every draggable parameter but a line's Z₀ moves its node along a generalised circle on the chart: the
// parameter is a straight line in the element's own Z or Y plane (or, for a line's length, a circle
// about the line's own Z₀), and every step from there to Γ is a Möbius map, which takes generalised
// circles to generalised circles. So the locus is known exactly, and the cursor is projected onto it
// HERE, in Γ, before any formula reads it.
//
// WHY ON THE CHART AND NOT IN THE ELEMENT'S OWN PLANE. Reading Im(Y_d − Y_in) off a cursor that is not
// on the curve is the orthogonal projection in Y, and Y is not what the hand moves in. Near the short
// circuit the map from Γ to Y is singular: a shunt L of 170 pH at 2 GHz sits at Γ ≈ −0.993, and there one
// pixel ACROSS the curve moved L by 5 % and ten pixels by 30 %, in either direction depending on which
// side of the curve the hand drifted to — a drag that did not follow the mouse. Projected on the chart,
// motion across the curve does nothing and motion along it is what the value follows. On the curve the
// two readings agree exactly, which is why the formulas downstream are unchanged.
//
// Nothing here pins: a cursor beyond the reachable arc projects onto the unreachable one, and the
// existing pinning rules see exactly the demand they always saw. A degenerate locus — a zero-length
// circle, a singular map, a non-finite fixed part — projects nothing and leaves the drag as it was.

using System.Numerics;
using CircuitRF.Core.Devices;

namespace CircuitRF.Design.Smith;

public static partial class SmithInverse
{
    /// <summary>The point of <paramref name="e"/>'s locus on the chart nearest <paramref name="gammaDrag"/>,
    /// or <paramref name="gammaDrag"/> itself when the locus is not a generalised circle (a line's Z₀) or is
    /// degenerate.</summary>
    internal static Complex ProjectOntoLocus(
        SmithElement e, SmithParameter p, Complex zIn, Complex gammaDrag, double fHz, double z0Chart)
    {
        if (ChartLocus(e, p, zIn, fHz, z0Chart) is not { } locus) return gammaDrag;
        var on = locus.Nearest(gammaDrag);
        return IsFinite(on) ? on : gammaDrag;
    }

    /// <summary>The locus element <paramref name="e"/>'s node moves along as <paramref name="p"/> varies,
    /// in Γ against <paramref name="z0Chart"/>; null when there is no such circle to project onto.</summary>
    private static GCircle? ChartLocus(SmithElement e, SmithParameter p, Complex zIn, double fHz, double z0Chart)
    {
        if (!IsFinite(zIn) || !(fHz > 0) || !(z0Chart > 0)) return null;

        double w       = 2.0 * Math.PI * fHz;
        var    v       = e.Values;
        var    toGamma = new Mobius(1, -z0Chart, 1, z0Chart);   // Γ = (z − Z0)/(z + Z0)

        // A LINE'S LENGTH rotates Γ about the line's own Z₀: the circle |Γ_L| = |Γ_L,in| in that frame.
        if (e.Kind == SmithElementKind.Tline)
        {
            if (p != SmithParameter.ElectricalLength || !(v.Z0Ohm > 0)) return null;
            double  z0L = v.Z0Ohm;
            Complex gIn = (zIn - z0L) / (zIn + z0L);
            if (!IsFinite(gIn)) return null;
            return GCircle.Circle(Complex.Zero, gIn.Magnitude)
                          .Through(toGamma * new Mobius(z0L, z0L, -1, 1));   // z = Z0L(1 + Γ_L)/(1 − Γ_L)
        }

        bool shunt = e.Placement == SmithPlacement.Shunt
                  || e.Kind is SmithElementKind.StubOpen or SmithElementKind.StubShorted;

        // The node from the ADDITIVE immittance: Z_in + Z_e in series, 1/(Y_in + Y_e) in shunt — the second
        // written as Z_in/(Y_e·Z_in + 1) so a zero Z_in is a singular map rather than an infinity.
        var place = shunt ? new Mobius(0, zIn, zIn, 1) : new Mobius(1, zIn, 0, 1);

        // A stub adds a pure susceptance, whichever parameter moves it.
        if (e.Kind is SmithElementKind.StubOpen or SmithElementKind.StubShorted)
            return GCircle.RealPartIs(0).Through(toGamma * place);

        // The element's OWN form, as SolveLumped chooses it — the plane where the parameter is a line.
        bool wantAdmittance = e.Kind switch
        {
            _ when SmithComponentMap.IsParallelRlc(e.Kind) => true,
            _ when SmithComponentMap.IsSeriesRlc(e.Kind)   => false,
            SmithElementKind.Z1P                           => false,
            _                                              => shunt,
        };
        var own = wantAdmittance == shunt ? Mobius.Identity : Mobius.Reciprocal;

        GCircle? line = (e.Kind, p) switch
        {
            (SmithElementKind.R, _) => GCircle.ImagPartIs(0),
            (SmithElementKind.L, _) => GCircle.RealPartIs(0),
            (SmithElementKind.C, _) => GCircle.RealPartIs(0),
            (SmithElementKind.Z1P, SmithParameter.ImpedanceReal) => GCircle.ImagPartIs(v.ImpedanceOhm.Imaginary),
            (SmithElementKind.Z1P, SmithParameter.ImpedanceImag) => GCircle.RealPartIs(v.ImpedanceOhm.Real),
            _ when SmithComponentMap.RlcElementsOf(e.Kind) is { } rlc => RlcLine(rlc, SmithComponentMap.IsParallelRlc(e.Kind), p, v, w),
            _ => null,
        };

        return line?.Through(toGamma * place * own);
    }

    /// <summary>The RLC family's line in its own plane: R moves the real part with the reactive part held,
    /// L and C move the reactive part with the real part held. Null when the held part is not finite —
    /// a series C or a parallel L or R of zero, whose own form has no finite value to hold.</summary>
    private static GCircle? RlcLine(RlcElements rlc, bool parallel, SmithParameter p, SmithElementValues v, double w)
    {
        bool hasR = rlc.HasFlag(RlcElements.R), hasL = rlc.HasFlag(RlcElements.L), hasC = rlc.HasFlag(RlcElements.C);
        double held;
        if (p == SmithParameter.R)
        {
            held = parallel
                ? (hasC ? w * v.CFarad : 0.0) - (hasL ? 1.0 / (w * v.LHenry) : 0.0)
                : (hasL ? w * v.LHenry : 0.0) - (hasC ? 1.0 / (w * v.CFarad) : 0.0);
            return double.IsFinite(held) ? GCircle.ImagPartIs(held) : null;
        }
        if (p is SmithParameter.L or SmithParameter.C)
        {
            held = hasR ? (parallel ? 1.0 / v.ROhm : v.ROhm) : 0.0;
            return double.IsFinite(held) ? GCircle.RealPartIs(held) : null;
        }
        return null;
    }

    /// <summary>w = (a·z + b)/(c·z + d), as its matrix.</summary>
    private readonly record struct Mobius(Complex A, Complex B, Complex C, Complex D)
    {
        public static Mobius Identity   => new(1, 0, 0, 1);
        public static Mobius Reciprocal => new(0, 1, 1, 0);

        public static Mobius operator *(Mobius m, Mobius n) => new(
            m.A * n.A + m.B * n.C, m.A * n.B + m.B * n.D,
            m.C * n.A + m.D * n.C, m.C * n.B + m.D * n.D);

        public Complex Det => A * D - B * C;

        /// <summary>The inverse up to a scalar — the adjugate. A generalised circle's equation is unchanged
        /// by a real scale, and an inverse's complex scale only scales it by |λ|².</summary>
        public Mobius Adjugate => new(D, -B, -C, A);
    }

    /// <summary>
    /// A generalised circle: A·|z|² + B·z̄ + B̄·z + C = 0, with A and C real — a circle when A ≠ 0, a line
    /// when A = 0. As a Hermitian matrix H = [[A, B], [B̄, C]] on (z, 1).
    /// </summary>
    private readonly record struct GCircle(double A, Complex B, double C)
    {
        /// <summary>Re z = k.</summary>
        public static GCircle RealPartIs(double k) => new(0, 0.5, -k);

        /// <summary>Im z = k.</summary>
        public static GCircle ImagPartIs(double k) => new(0, new Complex(0, 0.5), -k);

        /// <summary>|z − c| = r.</summary>
        public static GCircle Circle(Complex c, double r) => new(1, -c, c.Magnitude * c.Magnitude - r * r);

        /// <summary>The image under w = M(z): H' = N^H·H·N with N = M⁻¹. Null when M is singular.</summary>
        public GCircle? Through(Mobius m)
        {
            var det = m.Det;
            if (!IsFinite(det) || det.Magnitude < 1e-300) return null;
            var n = m.Adjugate;
            // H·N, then N^H·(H·N).
            Complex h11 = A, h12 = B, h21 = Complex.Conjugate(B), h22 = C;
            Complex p11 = h11 * n.A + h12 * n.C, p12 = h11 * n.B + h12 * n.D;
            Complex p21 = h21 * n.A + h22 * n.C, p22 = h21 * n.B + h22 * n.D;
            Complex a = Complex.Conjugate(n.A) * p11 + Complex.Conjugate(n.C) * p21;
            Complex b = Complex.Conjugate(n.A) * p12 + Complex.Conjugate(n.C) * p22;
            Complex c = Complex.Conjugate(n.B) * p12 + Complex.Conjugate(n.D) * p22;
            if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c)) return null;
            return new GCircle(a.Real, b, c.Real);
        }

        /// <summary>The point of this circle (or line) nearest <paramref name="w"/>; <paramref name="w"/>
        /// itself when there is no single nearest point — the centre of a circle, or a degenerate one.</summary>
        public Complex Nearest(Complex w)
        {
            double scale = Math.Max(Math.Abs(A), Math.Max(B.Magnitude, Math.Abs(C)));
            if (!(scale > 0)) return w;

            if (Math.Abs(A) > 1e-12 * scale)
            {
                Complex centre = -B / A;
                double  r2     = (B.Magnitude * B.Magnitude) / (A * A) - C / A;
                if (!(r2 > 0) || !double.IsFinite(r2)) return w;
                double r = Math.Sqrt(r2);
                if (r < 1e6)
                {
                    Complex d = w - centre;
                    double  m = d.Magnitude;
                    return m > 1e-15 ? centre + d / m * r : w;
                }
            }

            // A line: 2·Re(B̄·w) + C = 0 (a circle too large to tell from one is taken as its tangent).
            double bb = B.Magnitude * B.Magnitude;
            if (!(bb > 0)) return w;
            double s = (2.0 * (Complex.Conjugate(B) * w).Real + C) / (2.0 * bb);
            return w - s * B;
        }
    }
}

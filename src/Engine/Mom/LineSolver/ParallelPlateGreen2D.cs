using System.Numerics;

namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>
/// Exact 2D electrostatic Green's function (potential and electric field) for a straight boundary
/// segment carrying uniform charge density σ between <b>two infinite parallel PEC ground planes</b>
/// at <c>y = yBot</c> and <c>y = yTop</c> (<c>b = yTop − yBot &gt; 0</c>).
///
/// <para><b>Formulation.</b> Conformal mapping <c>w(z) = exp(π·z/b)</c> maps the strip
/// <c>0 &lt; Im(z) &lt; b</c> onto the upper half-plane, yielding the exact closed-form potential</para>
/// <code>
///   G_pp(z, z′) = −(1 / 2πε₀) · ln | sinh(π(z − z′)/(2b)) / sinh(π(z − z′*)/(2b)) |
/// </code>
/// <para>where <c>z = x + j(y − yBot)</c>. This vanishes identically on both <c>y = yBot</c> and
/// <c>y = yTop</c> with zero boundary unknowns on either plane.</para>
///
/// <para><b>Singularity extraction.</b> Writing <c>G_pp = G_free + G_reg</c>, the singular
/// free-space logarithmic kernel <c>G_free(z, z′) = −ln|z − z′|/(2πε₀)</c> is integrated
/// <b>analytically</b> by <see cref="Kernel2D.Potential"/> / <see cref="Kernel2D.SelfPotential"/> /
/// <see cref="Kernel2D.Field"/>, while the remaining smooth regular part <c>G_reg</c> is integrated
/// over the source segment by 4-point Gauss–Legendre quadrature (exact to &lt; 10⁻¹²).</para>
/// </summary>
public static class ParallelPlateGreen2D
{
    private const double TwoPiEps0 = 2.0 * Math.PI * EmConstants.Eps0;

    // 4-point Gauss-Legendre nodes & weights on [0, 1].
    private static readonly double[] GlNodes =
    [
        0.5 * (1.0 - 0.8611363115940526),
        0.5 * (1.0 - 0.3399810435848563),
        0.5 * (1.0 + 0.3399810435848563),
        0.5 * (1.0 + 0.8611363115940526),
    ];

    private static readonly double[] GlWeights =
    [
        0.5 * 0.3478548451374538,
        0.5 * 0.6521451548625461,
        0.5 * 0.6521451548625461,
        0.5 * 0.3478548451374538,
    ];

    /// <summary>
    /// Potential coefficient P at observation point <paramref name="p"/> per unit σ on segment
    /// <paramref name="a"/>→<paramref name="b"/> between parallel PEC planes at
    /// <paramref name="yBot"/> and <paramref name="yTop"/>.
    /// </summary>
    public static double Potential(EmPoint a, EmPoint b, EmPoint p, double yBot, double yTop, bool isSelf = false)
    {
        double len = (b - a).Norm;
        if (len <= 0.0) return 0.0;

        double height = yTop - yBot;
        double free = isSelf ? Kernel2D.SelfPotential(len) : Kernel2D.Potential(a, b, p);

        double reg = 0.0;
        double zx = p.X;
        double zy = p.Y - yBot;

        for (int k = 0; k < GlNodes.Length; k++)
        {
            double t = GlNodes[k];
            double sx = a.X + t * (b.X - a.X);
            double sy = a.Y + t * (b.Y - a.Y) - yBot;
            reg += GlWeights[k] * RegularPotentialKernel(zx, zy, sx, sy, height);
        }

        return free + len * reg;
    }

    /// <summary>
    /// Electric field coefficient E at observation point <paramref name="p"/> per unit σ on segment
    /// <paramref name="a"/>→<paramref name="b"/> between parallel PEC planes at
    /// <paramref name="yBot"/> and <paramref name="yTop"/>.
    /// When <paramref name="isSelf"/> is true, the principal-value free-space self-field is excluded
    /// (R-mom-5), while the regular image field from both planes is retained.
    /// </summary>
    public static EmPoint Field(EmPoint a, EmPoint b, EmPoint p, double yBot, double yTop, bool isSelf = false)
    {
        double len = (b - a).Norm;
        if (len <= 0.0) return default;

        double height = yTop - yBot;
        EmPoint free = isSelf ? default : Kernel2D.Field(a, b, p);

        double ex = 0.0, ey = 0.0;
        double zx = p.X;
        double zy = p.Y - yBot;

        for (int k = 0; k < GlNodes.Length; k++)
        {
            double t = GlNodes[k];
            double sx = a.X + t * (b.X - a.X);
            double sy = a.Y + t * (b.Y - a.Y) - yBot;
            var eReg = RegularFieldKernel(zx, zy, sx, sy, height);
            ex += GlWeights[k] * eReg.X;
            ey += GlWeights[k] * eReg.Y;
        }

        return new EmPoint(free.X + len * ex, free.Y + len * ey);
    }

    /// <summary>
    /// Smooth remainder <c>G_reg = G_pp − G_free</c> at point <c>(zx, zy)</c> from source
    /// <c>(sx, sy)</c> in the strip <c>0 &lt; y &lt; height</c>.
    /// </summary>
    internal static double RegularPotentialKernel(double zx, double zy, double sx, double sy, double height)
    {
        double scale = Math.PI / (2.0 * height);
        var dz = new Complex(zx - sx, zy - sy);
        var dzImg = new Complex(zx - sx, zy + sy);

        double uRe = scale * dz.Real;
        double uIm = scale * dz.Imaginary;
        double vRe = scale * dzImg.Real;
        double vIm = scale * dzImg.Imaginary;

        // G_pp - G_free = -(1 / 2πε₀) * [ ln|sinh(u) / dz| - ln|sinh(v)| ]
        // Note ln|sinh(u) / dz| = ln(scale) + ln|sinh(u) / u|  -> completely finite at u = 0!
        double term1 = Math.Log(scale) + LogAbsSinhOverZ(new Complex(uRe, uIm));
        double term2 = LogAbsSinh(new Complex(vRe, vIm));
        return -(term1 - term2) / TwoPiEps0;
    }

    /// <summary>
    /// Smooth remainder <c>E_reg = E_pp − E_free</c> at point <c>(zx, zy)</c> from source
    /// <c>(sx, sy)</c> in the strip <c>0 &lt; y &lt; height</c>.
    /// </summary>
    internal static EmPoint RegularFieldKernel(double zx, double zy, double sx, double sy, double height)
    {
        double scale = Math.PI / (2.0 * height);
        var dz = new Complex(zx - sx, zy - sy);
        var dzImg = new Complex(zx - sx, zy + sy);

        var u = new Complex(scale * dz.Real, scale * dz.Imaginary);
        var v = new Complex(scale * dzImg.Real, scale * dzImg.Imaginary);

        // E_x - j E_y = (1 / 2πε₀) * [ scale * coth(u) - scale * coth(v) ]
        // Subtracting E_free = (1 / 2πε₀) * (1 / dz) leaves:
        //   scale * (coth(u) - 1/u) - scale * coth(v)
        Complex cothDiff = CothMinusInvZ(u) - StableCoth(v);
        Complex eConj = cothDiff * (scale / TwoPiEps0);
        return new EmPoint(eConj.Real, -eConj.Imaginary);
    }

    /// <summary>Overflow-free <c>ln|sinh(u)|</c> for any complex argument.</summary>
    private static double LogAbsSinh(Complex u)
    {
        double a = Math.Abs(u.Real);
        if (a > 20.0)
            return a - Math.Log(2.0);

        double mag = Complex.Sinh(u).Magnitude;
        return mag > 0.0 ? Math.Log(mag) : -1e300;
    }

    /// <summary>Overflow- and cancellation-free <c>ln|sinh(u)/u|</c> for any complex argument.</summary>
    private static double LogAbsSinhOverZ(Complex u)
    {
        double r = u.Magnitude;
        if (r < 1e-4)
        {
            // sinh(u)/u = 1 + u²/6 + u⁴/120  =>  ln|sinh(u)/u| = Re(u²/6 - u⁴/180)
            var u2 = u * u;
            return (u2 / 6.0 - (u2 * u2) / 180.0).Real;
        }
        return LogAbsSinh(u) - Math.Log(r);
    }

    /// <summary>Overflow-free <c>coth(u)</c> for any complex argument.</summary>
    private static Complex StableCoth(Complex u)
    {
        if (u.Real > 20.0) return Complex.One;
        if (u.Real < -20.0) return -Complex.One;

        var sh = Complex.Sinh(u);
        if (sh.Magnitude < 1e-15) return Complex.Zero;
        return Complex.Cosh(u) / sh;
    }

    /// <summary>Cancellation-free <c>coth(u) − 1/u</c> for any complex argument.</summary>
    private static Complex CothMinusInvZ(Complex u)
    {
        double r = u.Magnitude;
        if (r < 1e-3)
        {
            // Laurent series: coth(u) - 1/u = u/3 - u³/45 + 2u⁵/945
            var u2 = u * u;
            return u * (1.0 / 3.0 + u2 * (-1.0 / 45.0 + u2 * (2.0 / 945.0)));
        }
        return StableCoth(u) - Complex.One / u;
    }
}

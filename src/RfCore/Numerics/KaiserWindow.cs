using System;

namespace RfCore.Numerics;

/// <summary>
/// The Kaiser window w(r) = I₀(β√(1 − r²)) / I₀(β) on −1 &lt; r &lt; 1, and 0 outside. One copy, shared by the composite
/// signal's interpolator (<c>ModulatedSignal</c>) and the S-parameter time-domain functions (<c>Evaluator.SParamTime</c>).
/// </summary>
internal sealed class KaiserWindow(double beta)
{
    private readonly double _beta = beta, _norm = I0(beta);

    public double At(double r)
    {
        if (r <= -1 || r >= 1) return 0;
        return I0(_beta * Math.Sqrt(1 - r * r)) / _norm;
    }

    /// <summary>The modified Bessel function I₀(x), summed from its power series until a term adds less than 1e-17.</summary>
    public static double I0(double x)
    {
        double sum = 1, term = 1, q = x * x / 4;
        for (int k = 1; k < 60; k++)
        {
            term *= q / (k * k);
            sum += term;
            if (term < 1e-17 * sum) break;
        }
        return sum;
    }
}

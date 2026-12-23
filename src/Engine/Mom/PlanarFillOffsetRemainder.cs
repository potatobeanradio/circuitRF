// P13 — the smooth remainder of a near or mid cell pair, as a two-dimensional integral over the offset between the cells.
//
// The product rule integrates ∫∫ f(r) g(r′) rem(|r − r′|) dr dr′ with n nodes on each of four axes: 4,096 samples for a near
// pair and 256 for a mid one. rem sees r − r′ only, and f and g are each 1 or a rising ramp along one axis, so the integral
// is exactly
//
//     ∫ rem(|Δ|) · K_x(Δx) · K_y(Δy) dΔ,   K(d) = ∫ f(x′ + d) g(x′) dx′ over the overlap of [a] − d and [c],
//
// with K a polynomial of degree ≤ 3 between known breakpoints and in closed form (PlanarMixedReduced.cs does the same for a
// via's mixed entry). The four kernels of one axis share their nodes, so all seven of P4's sums come out of one pass.
//
// THE BREAKS are the two ends of the support, the two offsets where an end of the overlap changes cell, and Δ = 0, where
// the remainder has its conical point ρ. Splitting there leaves it at a corner; the product rule had it along the whole
// diagonal of a self pair, which is why it needed eight nodes an axis.
//
// The far tier keeps its product rule: sixteen samples, against at least sixteen here.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

public static partial class PlanarFill
{
    /// <summary>One axis of the offset rule: up to four pieces of n nodes, and at each node the weight times K for
    /// (pulse, pulse), (ramp, pulse), (pulse, ramp) and (ramp, ramp), outer cell first.</summary>
    private static int OffsetAxis(double a0, double a1, double c0, double c1, int n, Span<double> d,
                                  Span<double> k00, Span<double> k10, Span<double> k01, Span<double> k11)
    {
        var (gx, gw) = Legendre.Nodes(n);
        double lo = a0 - c1, hi = a1 - c0, tol = 1e-12 * (hi - lo);
        double m1 = Math.Min(a0 - c0, a1 - c1), m2 = Math.Max(a0 - c0, a1 - c1);
        Span<double> cut = stackalloc double[5];
        int cuts = 0;
        cut[cuts++] = lo;
        bool zero = lo < -tol && hi > tol;
        if (zero && m1 > tol) { cut[cuts++] = 0; zero = false; }
        if (m1 - cut[cuts - 1] > tol && hi - m1 > tol) cut[cuts++] = Math.Abs(m1) <= tol ? 0 : m1;
        if (Math.Abs(m1) <= tol) zero = false;
        if (zero && m2 > tol) { cut[cuts++] = 0; zero = false; }
        if (m2 - cut[cuts - 1] > tol && hi - m2 > tol) cut[cuts++] = Math.Abs(m2) <= tol ? 0 : m2;
        if (Math.Abs(m2) <= tol) zero = false;
        if (zero) cut[cuts++] = 0;
        cut[cuts++] = hi;

        int k = 0;
        for (int p = 0; p + 1 < cuts; p++)
        {
            double mid = 0.5 * (cut[p] + cut[p + 1]), half = 0.5 * (cut[p + 1] - cut[p]);
            for (int i = 0; i < n; i++, k++)
            {
                double x = mid + half * gx[i], w = half * gw[i];
                double e = c0 - a0 + x;                              // the outer ramp is the inner one plus this
                double s0 = Math.Max(0, -e), s1 = Math.Min(c1 - c0, a1 - a0 - e);
                double o0 = s1 - s0, o1 = 0.5 * (s1 * s1 - s0 * s0), o2 = (s1 * s1 * s1 - s0 * s0 * s0) / 3;
                d[k] = x;
                k00[k] = w * o0; k01[k] = w * o1; k10[k] = w * (o1 + e * o0); k11[k] = w * (o2 + e * o1);
            }
        }
        return k;
    }

    /// <summary>The pulse sum alone, by the offset rule with <paramref name="n"/> nodes a piece.</summary>
    internal static Complex OffsetPulseRemainder(PlanarCell a, PlanarCell b, int n, Func<double, Complex> rem)
    {
        int cap = 4 * n;
        Span<double> t = stackalloc double[10 * cap];
        int nx = OffsetAxis(a.XMin, a.XMax, b.XMin, b.XMax, n, t[..cap], t[cap..], t[(2 * cap)..], t[(3 * cap)..], t[(4 * cap)..]);
        var ty = t[(5 * cap)..];
        int ny = OffsetAxis(a.YMin, a.YMax, b.YMin, b.YMax, n, ty[..cap], ty[cap..], ty[(2 * cap)..], ty[(3 * cap)..], ty[(4 * cap)..]);
        Complex p = Complex.Zero;
        for (int i = 0; i < nx; i++)
        {
            double x2 = t[i] * t[i];
            Complex s = Complex.Zero;
            for (int j = 0; j < ny; j++) s += ty[cap + j] * rem(Math.Sqrt(x2 + ty[j] * ty[j]));
            p += t[cap + i] * s;
        }
        return p / (a.Area * b.Area);
    }

    /// <summary>All seven sums by the offset rule with <paramref name="n"/> nodes a piece.</summary>
    internal static CellPairRemainders OffsetRemainder(PlanarCell a, PlanarCell b, int n, Func<double, Complex> rem)
    {
        int cap = 4 * n;
        Span<double> t = stackalloc double[10 * cap];
        int nx = OffsetAxis(a.XMin, a.XMax, b.XMin, b.XMax, n, t[..cap], t[cap..], t[(2 * cap)..], t[(3 * cap)..], t[(4 * cap)..]);
        var ty = t[(5 * cap)..];
        int ny = OffsetAxis(a.YMin, a.YMax, b.YMin, b.YMax, n, ty[..cap], ty[cap..], ty[(2 * cap)..], ty[(3 * cap)..], ty[(4 * cap)..]);
        Complex p = Complex.Zero, x10 = p, x01 = p, x11 = p, y10 = p, y01 = p, y11 = p;
        for (int i = 0; i < nx; i++)
        {
            double x2 = t[i] * t[i];
            Complex s00 = Complex.Zero, s10 = s00, s01 = s00, s11 = s00;
            for (int j = 0; j < ny; j++)
            {
                Complex r = rem(Math.Sqrt(x2 + ty[j] * ty[j]));
                s00 += ty[cap + j] * r; s10 += ty[2 * cap + j] * r; s01 += ty[3 * cap + j] * r; s11 += ty[4 * cap + j] * r;
            }
            double w = t[cap + i];
            p += w * s00; y10 += w * s10; y01 += w * s01; y11 += w * s11;
            x10 += t[2 * cap + i] * s00; x01 += t[3 * cap + i] * s00; x11 += t[4 * cap + i] * s00;
        }
        double v = 1.0 / (a.Area * b.Area);
        return new CellPairRemainders(v * p, v * x10, v * x01, v * x11, v * y10, v * y01, v * y11);
    }
}

// PCM-6 R-pcm6-3 — THE PLANE-WAVE TRANSFORM OF AN AFFINE CURRENT ON A POLYGON, IN CLOSED FORM.
//
// The far field reads every basis as ∫ f(r)·e^{+jk·r} dS (RooftopSpectrum's convention). A grid rooftop is a triangle in
// x times a rectangle in y and keeps its product form; a band half is an affine current f(r) = c + M·(r − o) on a polygon
// (a triangle, a rotated rectangle, a curved-row trapezoid or the strip of a grid cell), and needs two transforms of the
// polygon itself:
//
//     F₀(k) = ∫_P e^{jk·u} dS            F₁(k) = ∫_P u·e^{jk·u} dS = −j·∇_k F₀(k)          (u = r − o)
//
// so that ∫ f e^{jk·r} dS = e^{jk·o}·[c·F₀ + M·F₁].
//
// ── THE EDGE SUM (|k|·R > 1) ───────────────────────────────────────────────────────────────────────────────────────
//
// e^{jk·u} = ∇·(−j k e^{jk·u}/|k|²), so by the divergence theorem F₀ is a sum over the polygon's edges, each an
// elementary line integral — the polar-to-edge reduction PolygonIntegrals uses for the static cores, one dimension
// simpler. For edge e from p to q (CCW ring), d = q − p, midpoint m, outward normal × length = (d_y, −d_x):
//
//     F₀ = Σ_e  (−j·c_e/|k|²)·e^{jk·m_e}·sinc(k·d_e/2),      c_e = k_x d_y − k_y d_x
//
// and F₁ = −j∇_k F₀ term by term (c_e is linear in k; ∇e^{jk·m} = j·m·e^{jk·m}; ∇sinc(k·d/2) = sinc′·d/2).
//
// ── THE SERIES (|k|·R ≤ 1) — WHAT PRODUCTION ACTUALLY TAKES ────────────────────────────────────────────────────────
//
// Each edge term is of size L/|k| and they sum to the area, so at |k|·R = 1e-3 the edge sum has lost three digits and at
// k = 0 (broadside) it is 0/0. A mesh element is always electrically small, so this is the branch that runs, exactly as
// RooftopSpectrum.Ramp's series is. The polygon is fanned from o into signed triangles (o, v_i, v_{i+1}) — valid for any
// simple polygon, convex or not — and on each, with s = jk, β = s·v_i, γ = s·v_{i+1}, 2A_T = v_i × v_{i+1}:
//
//     ∫_T e^{s·u} dA = 2A_T·Σ_n h_n(β, γ)/(n+2)!          h_n = Σ_{i=0..n} β^i γ^{n−i}
//     ∫_T u·e^{s·u} dA = 2A_T·Σ_n [∂_β h_n·v_i + ∂_γ h_n·v_{i+1}]/(n+2)!
//
// (the first is the textbook ∫_T (s·u)^n dA = 2A·n!/(n+2)!·h_n(0, β, γ) summed over n; the second is its gradient in s).
// With |β|, |γ| ≤ 1 the n-th term is below (n+1)/(n+2)!, so 30 terms are past double precision.
//
// Both branches are checked against direct quadrature of the transform (Pcm6ConsumerTests).

using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// <b>PCM-6 — ∫ f(r)·e^{+jk·r} dS for an affine current on a polygon</b>, in closed form (file header). The far field's
/// transform of a band half; a grid rooftop keeps <see cref="RooftopSpectrum.Of"/>.
/// </summary>
public static class PlanarPolygonSpectrum
{
    private const int SeriesTerms = 30;

    /// <summary>The vector transform <c>(∫ f_x e^{jk·r}, ∫ f_y e^{jk·r})</c> of <paramref name="f"/> on the polygon
    /// <paramref name="ring"/> (either orientation, simple).</summary>
    public static (Complex X, Complex Y) Affine(IReadOnlyList<EmPoint> ring, PlanarAffineCurrent f, double kx, double ky)
    {
        ArgumentNullException.ThrowIfNull(ring);
        var (ox, oy) = Centroid(ring);
        var (f0, f1x, f1y) = Moments(ring, ox, oy, kx, ky);
        // f(r) = c' + M·(r − o) with c' = c + M·(o − o_f)
        double dx = ox - f.OriginX, dy = oy - f.OriginY;
        double cx = f.C0x + f.Mxx * dx + f.Mxy * dy;
        double cy = f.C0y + f.Myx * dx + f.Myy * dy;
        Complex ph = RooftopSpectrum.Cis(kx * ox + ky * oy);
        return (ph * (cx * f0 + f.Mxx * f1x + f.Mxy * f1y),
                ph * (cy * f0 + f.Myx * f1x + f.Myy * f1y));
    }

    /// <summary><c>F₀ = ∫ e^{jk·u} dS</c> and <c>F₁ = ∫ u e^{jk·u} dS</c> about (<paramref name="ox"/>, <paramref name="oy"/>),
    /// the polygon taken CCW whatever its stored orientation.</summary>
    public static (Complex F0, Complex F1x, Complex F1y) Moments(IReadOnlyList<EmPoint> ring, double ox, double oy,
                                                                double kx, double ky)
    {
        int n = ring.Count;
        var vx = new double[n]; var vy = new double[n];
        double area2 = 0, r2 = 0;
        for (int i = 0; i < n; i++)
        {
            vx[i] = ring[i].X - ox; vy[i] = ring[i].Y - oy;
            r2 = Math.Max(r2, vx[i] * vx[i] + vy[i] * vy[i]);
        }
        for (int i = 0; i < n; i++) { int j = (i + 1) % n; area2 += vx[i] * vy[j] - vx[j] * vy[i]; }
        if (area2 < 0) { Array.Reverse(vx); Array.Reverse(vy); }
        double k2 = kx * kx + ky * ky;
        return k2 * r2 <= 1.0 ? Series(vx, vy, kx, ky) : EdgeSum(vx, vy, kx, ky, k2);
    }

    private static (Complex, Complex, Complex) Series(double[] vx, double[] vy, double kx, double ky)
    {
        int n = vx.Length;
        Complex f0 = 0, fx = 0, fy = 0;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double a2 = vx[i] * vy[j] - vx[j] * vy[i];   // 2·(signed area) of (0, v_i, v_j)
            if (a2 == 0) continue;
            var b = new Complex(0, kx * vx[i] + ky * vy[i]);
            var g = new Complex(0, kx * vx[j] + ky * vy[j]);
            // h_0 = 1, ∂βh_0 = ∂γh_0 = 0; h_n = β·h_{n−1} + γⁿ, ∂βh_n = h_{n−1} + β·∂βh_{n−1}, ∂γh_n = h_{n−1} + γ·∂γh_{n−1}
            Complex h = 1, db = 0, dg = 0, gp = 1;
            double fact = 0.5;                        // 1/(n+2)! at n = 0
            Complex s0 = h * fact, sb = 0, sg = 0;
            for (int m = 1; m < SeriesTerms; m++)
            {
                gp *= g;
                Complex hPrev = h;
                db = hPrev + b * db;
                dg = hPrev + g * dg;
                h = b * hPrev + gp;
                fact /= m + 2;
                s0 += h * fact; sb += db * fact; sg += dg * fact;
            }
            f0 += a2 * s0;
            fx += a2 * (sb * vx[i] + sg * vx[j]);
            fy += a2 * (sb * vy[i] + sg * vy[j]);
        }
        return (f0, fx, fy);
    }

    private static (Complex, Complex, Complex) EdgeSum(double[] vx, double[] vy, double kx, double ky, double k2)
    {
        int n = vx.Length;
        Complex f0 = 0, gx = 0, gy = 0;               // F₀ and ∇_k F₀
        var mj = -Complex.ImaginaryOne;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double dx = vx[j] - vx[i], dy = vy[j] - vy[i];
            double mx = 0.5 * (vx[i] + vx[j]), my = 0.5 * (vy[i] + vy[j]);
            double c = kx * dy - ky * dx;
            double x = 0.5 * (kx * dx + ky * dy);
            double s, sp;                              // sinc(x) and its derivative
            if (Math.Abs(x) < 1e-4) { s = 1 - x * x / 6; sp = -x / 3 + x * x * x / 30; }
            else { var (sn, cs) = Math.SinCos(x); s = sn / x; sp = (x * cs - sn) / (x * x); }
            Complex e = RooftopSpectrum.Cis(kx * mx + ky * my);
            Complex t = mj * c / k2 * e * s;
            f0 += t;
            // ∇(c/|k|²) = (d_y, −d_x)/|k|² − 2c·k/|k|⁴
            double ux = dy / k2 - 2 * c * kx / (k2 * k2), uy = -dx / k2 - 2 * c * ky / (k2 * k2);
            Complex cs2 = c / k2;
            gx += mj * (ux * e * s + cs2 * (Complex.ImaginaryOne * mx * e * s + e * sp * 0.5 * dx));
            gy += mj * (uy * e * s + cs2 * (Complex.ImaginaryOne * my * e * s + e * sp * 0.5 * dy));
        }
        return (f0, mj * gx, mj * gy);
    }

    /// <summary>The area centroid of a simple polygon (either orientation).</summary>
    public static (double X, double Y) Centroid(IReadOnlyList<EmPoint> ring)
    {
        int n = ring.Count;
        double x0 = ring[0].X, y0 = ring[0].Y, a = 0, cx = 0, cy = 0;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double xi = ring[i].X - x0, yi = ring[i].Y - y0, xj = ring[j].X - x0, yj = ring[j].Y - y0;
            double cr = xi * yj - xj * yi;
            a += cr; cx += (xi + xj) * cr; cy += (yi + yj) * cr;
        }
        return a == 0 ? (x0, y0) : (x0 + cx / (3 * a), y0 + cy / (3 * a));
    }
}

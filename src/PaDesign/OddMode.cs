using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>Equal dies in parallel (§7.5, D-9): each die with its own wires, an inductance per die on the gate and on
/// the drain side to where the dies join, and optional bridge resistors between the gates and between the drains.</summary>
public sealed record DieGroup
{
    public int Dies { get; init; } = 2;
    /// <summary>Gate periphery of one die, mm.</summary>
    public required double DieMm { get; init; }
    public PerMm PerMm { get; init; } = new();
    /// <summary>Inductance from each die's gate to the gate join, H.</summary>
    public double GateL { get; init; } = 0.1e-9;
    /// <summary>Inductance from each die's drain to the drain join, H.</summary>
    public double DrainL { get; init; } = 0.05e-9;
    /// <summary>Resistor between neighbouring gates, Ω; zero or less is none.</summary>
    public double GateBridge { get; init; }
    /// <summary>Resistor between neighbouring drains, Ω; zero or less is none.</summary>
    public double DrainBridge { get; init; }
    /// <summary>Gate bias above threshold, V (as <see cref="Level1Device.GateBias"/>); sets the small-signal gm.</summary>
    public double GateBias { get; init; }
}

/// <summary>One mode's least damped resonance: its frequency and damping ratio ζ = −Re s/|s|. A negative ζ grows; a
/// lossless circuit's ζ of zero is read within 1e-6, the roots' own accuracy.</summary>
public sealed record ModeResult(double Frequency, double Damping)
{
    public bool Grows => Damping < -1e-6;
}

/// <summary>A stability reading of a die group at one drive: the odd mode with the transconductance averaged over the
/// RF cycle (small signal at the bias point when the drive is zero), and K and μ of the even mode at the joins.</summary>
public sealed record StabilityPoint(double GateSwing, double GmFraction, ModeResult Odd, double K, double Mu, double At);

/// <summary>§7.5 and §7.6: the odd mode of equal parallel dies from the half circuit, the gate bridge that damps it,
/// and the same check under drive. In the odd mode the joins are a virtual ground, so the match, the load and every
/// port quantity drop out; each half is a die with Lg and Ld to ground, half of each bridge resistor, Cgs, Cgd, Cds,
/// the input resistance and gm. Under drive the device conducts for part of the cycle; a small signal at another
/// frequency sees gm times the fraction of the cycle it conducts.</summary>
public static class OddMode
{
    /// <summary>Damping the proposed gate bridge must give the odd mode: 5 %, as §7.5's table.</summary>
    public const double TargetDamping = 0.05;

    /// <summary>The fraction of the cycle a device biased <paramref name="gateBias"/> above threshold conducts with a
    /// gate swing <paramref name="swing"/>: the average of gm(t) over gm.</summary>
    public static double ConductingFraction(double swing, double gateBias)
    {
        if (swing <= 0) return gateBias > 0 ? 1 : gateBias == 0 ? 0.5 : 0;
        double c = Math.Clamp(-gateBias / swing, -1, 1);
        return Math.Acos(c) / Math.PI;
    }

    /// <summary>The odd mode's least damped resonance with gm scaled by <paramref name="gmFraction"/> and the gate
    /// bridge <paramref name="gateBridge"/> (null takes the group's).</summary>
    public static ModeResult Odd(DieGroup g, double gmFraction, double? gateBridge = null)
    {
        var roots = Poles(g, gmFraction, gateBridge ?? g.GateBridge);
        ModeResult? worst = null;
        foreach (var s in roots)
        {
            if (s.Imaginary <= 1e3) continue;
            var m = new ModeResult(s.Imaginary / (2 * Math.PI), -s.Real / s.Magnitude);
            if (worst is null || m.Damping < worst.Damping) worst = m;
        }
        return worst ?? new ModeResult(0, 1);
    }

    /// <summary>The largest gate bridge with which the odd mode grows at none of the listed gm fractions and is damped
    /// to <paramref name="damping"/> at the largest, Ω; null when no value from 1 kΩ down to 0.1 Ω does. The largest is
    /// proposed because it loads the gates least when the dies are not equal; in the even mode it carries nothing. (At
    /// zero gm the drain resonance barely couples to the gate, so damping is asked of the conducting case only.)</summary>
    public static double? CuringGateBridge(DieGroup g, IReadOnlyList<double> gmFractions, double damping = TargetDamping)
    {
        double top = gmFractions.Max();
        bool Ok(double r) => Odd(g, top, r).Damping >= damping && gmFractions.All(f => !Odd(g, f, r).Grows);
        double hi = 1000;
        if (Ok(hi)) return hi;
        double? found = null;
        for (double r = hi; r >= 0.1; r /= 1.05)
            if (Ok(r)) { found = r; break; }
        if (found is null) return null;
        double lo = found.Value, up = found.Value * 1.05;
        for (int i = 0; i < 40; i++)
        {
            double mid = 0.5 * (lo + up);
            if (Ok(mid)) lo = mid; else up = mid;
        }
        return lo;
    }

    /// <summary>The die group from bias to full drive: at each gate swing, the odd mode with the cycle-averaged gm, and
    /// K and μ of the even mode at 50 Ω at the odd mode's frequency (or <paramref name="kAt"/> when it has none).</summary>
    public static IReadOnlyList<StabilityPoint> UnderDrive(DieGroup g, IReadOnlyList<double> gateSwings, double kAt)
    {
        var list = new List<StabilityPoint>();
        foreach (double a in gateSwings)
        {
            double frac = ConductingFraction(a, g.GateBias);
            var odd = Odd(g, frac);
            double at = odd.Frequency > 0 ? odd.Frequency : kAt;
            var (k, mu) = KMu(g, frac, at);
            list.Add(new StabilityPoint(a, frac, odd, k, mu, at));
        }
        return list;
    }

    /// <summary>K and μ (50 Ω) of the even mode — all dies together, seen from the gate join and the drain join — with
    /// gm scaled by <paramref name="gmFraction"/>. The bridges carry nothing in the even mode.</summary>
    public static (double K, double Mu) KMu(DieGroup g, double gmFraction, double f, double z0 = 50)
    {
        double w = 2 * Math.PI * f, n = g.Dies, wmm = g.DieMm * n;
        var p = g.PerMm;
        var zg = new Complex(p.RinOhmMm / wmm, w * g.GateL / n);
        var ygs = new Complex(0, w * p.Cgs * wmm);
        var ygd = new Complex(0, w * p.Cgd * wmm);
        var yds = new Complex(p.RoffOhmMm > 0 ? wmm / p.RoffOhmMm : 0, w * p.Cds * wmm);
        double gm = p.Gm * wmm * gmFraction;
        // Intrinsic two-port (gate, drain), then the gate impedance in series at port 1 and the drain inductance at port 2.
        var y11 = ygs + ygd; var y12 = -ygd; var y21 = gm - ygd; var y22 = yds + ygd;
        var zd = new Complex(0, w * g.DrainL / n);
        var det = y11 * y22 - y12 * y21;
        Complex z11 = y22 / det + zg, z12 = -y12 / det, z21 = -y21 / det, z22 = y11 / det + zd;
        var dz = (z11 + z0) * (z22 + z0) - z12 * z21;
        var s11 = ((z11 - z0) * (z22 + z0) - z12 * z21) / dz;
        var s22 = ((z11 + z0) * (z22 - z0) - z12 * z21) / dz;
        var s12 = 2 * z0 * z12 / dz;
        var s21 = 2 * z0 * z21 / dz;
        var delta = s11 * s22 - s12 * s21;
        double prod = (s12 * s21).Magnitude;
        if (prod < 1e-300) return (double.PositiveInfinity, double.PositiveInfinity);
        double k = (1 - s11.Magnitude * s11.Magnitude - s22.Magnitude * s22.Magnitude + delta.Magnitude * delta.Magnitude) / (2 * prod);
        double mu = (1 - s11.Magnitude * s11.Magnitude) / ((s22 - delta * Complex.Conjugate(s11)).Magnitude + prod);
        return (k, mu);
    }

    /// <summary>Natural frequencies of the odd-mode half circuit, rad/s. The gate sees Rin in series with Lg, which half
    /// the gate bridge shunts; the drain sees Ld, half the drain bridge and the off-state loss to ground. With the gate
    /// row multiplied by the gate branch's denominator and the drain row by s·Ld, the determinant is a polynomial in s.</summary>
    public static Complex[] Poles(DieGroup g, double gmFraction, double gateBridge)
    {
        var p = g.PerMm;
        double w = g.DieMm, lg = g.GateL, ld = g.DrainL;
        double rin = p.RinOhmMm / w, cgs = p.Cgs * w, cgd = p.Cgd * w, cds = p.Cds * w, gm = p.Gm * w * gmFraction;
        double gd = (g.DrainBridge > 0 ? 2 / g.DrainBridge : 0) + (p.RoffOhmMm > 0 ? w / p.RoffOhmMm : 0);
        const double S = 1e10;                                   // s = S·σ keeps the coefficients near unity
        // Polynomials in σ, lowest power first. Gate branch admittance = num/den.
        double[] num, den;
        if (gateBridge > 0)
        {
            double rh = gateBridge / 2;
            num = [rh, S * lg];
            den = [rin * rh, S * lg * (rin + rh)];
        }
        else { num = [1]; den = [rin, S * lg]; }
        double[] a11 = Add(num, Mul(den, [0, S * (cgs + cgd)]));
        double[] a12 = Mul(den, [0, -S * cgd]);
        double[] a21 = [0, S * ld * gm, -S * S * ld * cgd];
        double[] a22 = [1, S * ld * gd, S * S * ld * (cds + cgd)];
        var roots = Roots(Sub(Mul(a11, a22), Mul(a12, a21)));
        for (int i = 0; i < roots.Length; i++) roots[i] *= S;
        return roots;
    }

    private static double[] Add(double[] a, double[] b) => Sub(a, [.. b.Select(v => -v)]);

    private static double[] Mul(double[] a, double[] b)
    {
        var r = new double[a.Length + b.Length - 1];
        for (int i = 0; i < a.Length; i++) for (int j = 0; j < b.Length; j++) r[i + j] += a[i] * b[j];
        return r;
    }

    private static double[] Sub(double[] a, double[] b)
    {
        var r = new double[Math.Max(a.Length, b.Length)];
        for (int i = 0; i < a.Length; i++) r[i] += a[i];
        for (int i = 0; i < b.Length; i++) r[i] -= b[i];
        return r;
    }

    /// <summary>All roots of a real polynomial (lowest power first) by simultaneous Weierstrass iteration.</summary>
    internal static Complex[] Roots(double[] c)
    {
        int n = c.Length - 1;
        double big = c.Max(Math.Abs);
        while (n > 0 && Math.Abs(c[n]) <= 1e-14 * big) n--;
        if (n < 1) return [];
        var a = new Complex[n + 1];
        for (int i = 0; i <= n; i++) a[i] = c[i] / c[n];
        double r = 1;
        for (int i = 0; i < n; i++) r = Math.Max(r, Math.Pow(Math.Abs(a[i].Real), 1.0 / (n - i)));
        var z = new Complex[n];
        for (int i = 0; i < n; i++) z[i] = Complex.FromPolarCoordinates(r, 2 * Math.PI * i / n + 0.4);
        for (int it = 0; it < 2000; it++)
        {
            double moved = 0;
            for (int i = 0; i < n; i++)
            {
                var num = a[n];
                for (int k = n - 1; k >= 0; k--) num = num * z[i] + a[k];
                var den = Complex.One;
                for (int j = 0; j < n; j++) if (j != i) den *= z[i] - z[j];
                if (den == Complex.Zero) den = new Complex(1e-12, 0);
                var step = num / den;
                z[i] -= step;
                moved = Math.Max(moved, step.Magnitude / Math.Max(1, z[i].Magnitude));
            }
            if (moved < 1e-15) break;
        }
        return z;
    }
}

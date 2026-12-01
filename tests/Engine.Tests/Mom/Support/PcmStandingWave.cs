// PCM-4 G5 — γ from cut currents on a uniform section, I(s) = A·e^{−γs} + B·e^{γs}: for each trial γ the two amplitudes
// are the least-squares solution, and γ minimises the relative residual by Nelder–Mead in (α, β) from an estimate.
// PCM-3's own fit (tools/PcmBandSpike/Solve.cs), restated here so the oracle shares no code with the fill.

using System.Numerics;

namespace CircuitRF.Engine.Tests.Mom.Support;

internal static class PcmStandingWave
{
    public static (Complex Gamma, double Residual) Fit(double[] s, Complex[] I, double beta0)
    {
        double Res(double a, double b)
        {
            var g = new Complex(a, b);
            Complex s11 = 0, s12 = 0, s22 = 0, r1 = 0, r2 = 0;
            for (int k = 0; k < s.Length; k++)
            {
                Complex e1 = Complex.Exp(-g * s[k]), e2 = Complex.Exp(g * s[k]);
                s11 += Complex.Conjugate(e1) * e1; s12 += Complex.Conjugate(e1) * e2; s22 += Complex.Conjugate(e2) * e2;
                r1 += Complex.Conjugate(e1) * I[k]; r2 += Complex.Conjugate(e2) * I[k];
            }
            Complex det = s11 * s22 - s12 * Complex.Conjugate(s12);
            Complex A = (s22 * r1 - s12 * r2) / det, B = (s11 * r2 - Complex.Conjugate(s12) * r1) / det;
            double r = 0, n = 0;
            for (int k = 0; k < s.Length; k++)
            {
                double e = (I[k] - A * Complex.Exp(-g * s[k]) - B * Complex.Exp(g * s[k])).Magnitude;
                r += e * e; n += I[k].Magnitude * I[k].Magnitude;
            }
            return Math.Sqrt(r / n);
        }

        var pts = new List<double[]> { new[] { 0.0, beta0 }, new[] { 0.05 * beta0, beta0 }, new[] { 0.0, 1.1 * beta0 } };
        var val = pts.Select(p => Res(Math.Max(0, p[0]), p[1])).ToList();
        for (int it = 0; it < 4000; it++)
        {
            var order = Enumerable.Range(0, 3).OrderBy(i => val[i]).ToArray();
            pts = order.Select(i => pts[i]).ToList(); val = order.Select(i => val[i]).ToList();
            if (Math.Abs(val[2] - val[0]) < 1e-15 && it > 200) break;
            double[] c = [(pts[0][0] + pts[1][0]) / 2, (pts[0][1] + pts[1][1]) / 2];
            double[] xr = [c[0] + (c[0] - pts[2][0]), c[1] + (c[1] - pts[2][1])];
            double fr = Res(Math.Max(0, xr[0]), xr[1]);
            if (fr < val[0])
            {
                double[] xe = [c[0] + 2 * (c[0] - pts[2][0]), c[1] + 2 * (c[1] - pts[2][1])];
                double fe = Res(Math.Max(0, xe[0]), xe[1]);
                if (fe < fr) { pts[2] = xe; val[2] = fe; } else { pts[2] = xr; val[2] = fr; }
            }
            else if (fr < val[1]) { pts[2] = xr; val[2] = fr; }
            else
            {
                double[] xc = [c[0] + 0.5 * (pts[2][0] - c[0]), c[1] + 0.5 * (pts[2][1] - c[1])];
                double fc = Res(Math.Max(0, xc[0]), xc[1]);
                if (fc < val[2]) { pts[2] = xc; val[2] = fc; }
                else
                    for (int i = 1; i < 3; i++)
                    {
                        pts[i] = [pts[0][0] + 0.5 * (pts[i][0] - pts[0][0]), pts[0][1] + 0.5 * (pts[i][1] - pts[0][1])];
                        val[i] = Res(Math.Max(0, pts[i][0]), pts[i][1]);
                    }
            }
        }
        return (new Complex(Math.Max(0, pts[0][0]), pts[0][1]), val[0]);
    }
}

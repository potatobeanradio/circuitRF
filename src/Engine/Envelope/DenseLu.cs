using System.Numerics;

namespace CircuitRF.Engine.Envelope;

/// <summary>
/// Dense real LU with partial pivoting, kept as an object so the envelope Newton can reuse one
/// factorization across many solves and steps (chord iteration). Row-major n×n input; the matrix
/// array is consumed in place.
/// </summary>
internal sealed class DenseLu
{
    private readonly double[] _a;
    private readonly int[] _piv;
    public int N { get; }

    private DenseLu(double[] a, int[] piv, int n) { _a = a; _piv = piv; N = n; }

    public static DenseLu? Factor(double[] a, int n)
    {
        var piv = new int[n];
        for (int k = 0; k < n; k++)
        {
            int p = k;
            double best = Math.Abs(a[k * n + k]);
            for (int i = k + 1; i < n; i++)
            {
                double v = Math.Abs(a[i * n + k]);
                if (v > best) { best = v; p = i; }
            }
            if (best == 0.0 || double.IsNaN(best)) return null;
            piv[k] = p;
            if (p != k)
                for (int j = 0; j < n; j++) (a[k * n + j], a[p * n + j]) = (a[p * n + j], a[k * n + j]);
            double inv = 1.0 / a[k * n + k];
            var pivot = a.AsSpan(k * n + k + 1, n - k - 1);
            for (int i = k + 1; i < n; i++)
            {
                double f = a[i * n + k] *= inv;
                if (f != 0.0) Subtract(a.AsSpan(i * n + k + 1, n - k - 1), f, pivot);
            }
        }
        return new DenseLu(a, piv, n);
    }

    /// <summary>Solves A x = b in place (b becomes x).</summary>
    public void Solve(double[] b)
    {
        int n = N;
        for (int k = 0; k < n; k++)
        {
            int p = _piv[k];
            if (p != k) (b[k], b[p]) = (b[p], b[k]);
        }
        for (int i = 1; i < n; i++) b[i] -= Dot(_a.AsSpan(i * n, i), b.AsSpan(0, i));
        for (int i = n - 1; i >= 0; i--) b[i] = (b[i] - Dot(_a.AsSpan(i * n + i + 1, n - i - 1), b.AsSpan(i + 1, n - i - 1))) / _a[i * n + i];
    }

    /// <summary>y −= f·x.</summary>
    internal static void Subtract(Span<double> y, double f, ReadOnlySpan<double> x)
    {
        int w = Vector<double>.Count, j = 0;
        var vf = new Vector<double>(f);
        for (; j + w <= y.Length; j += w) (new Vector<double>(y[j..]) - vf * new Vector<double>(x[j..])).CopyTo(y[j..]);
        for (; j < y.Length; j++) y[j] -= f * x[j];
    }

    internal static double Dot(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        int w = Vector<double>.Count, j = 0;
        Vector<double> s = default, t = default;
        for (; j + 2 * w <= x.Length; j += 2 * w)
        {
            s += new Vector<double>(x[j..]) * new Vector<double>(y[j..]);
            t += new Vector<double>(x[(j + w)..]) * new Vector<double>(y[(j + w)..]);
        }
        double d = Vector.Sum(s + t);
        for (; j < x.Length; j++) d += x[j] * y[j];
        return d;
    }
}

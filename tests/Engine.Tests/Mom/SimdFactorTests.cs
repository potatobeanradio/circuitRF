// The SIMD trailing-update kernel of SymmetricFactorization, one test per claim:
//
//   1. the default kernel is still P7's scalar loop, BIT FOR BIT (against a verbatim copy of that loop, serial);
//   2. the SIMD kernel (256-bit where the host has it) agrees with the scalar one to round-off: residual within 10×,
//      solution, growth and pivot ratio to 1e-12 relative;
//   3. the 128-bit path (the one an Arm host runs) is forced on this host and meets the same bound.
//
// The sizes and block sizes straddle every edge the kernel has: a ragged last row group, a ragged last column group,
// the 4×4 diagonal triangle, more than one 256-row panel chunk and more than one 64-group row block.

using System.Numerics;
using CircuitRF.Engine.Mom;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class SimdFactorTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _out = output;

    private static readonly (int N, int Block)[] Cases =
        [(1, 64), (3, 64), (7, 4), (13, 4), (65, 64), (67, 8), (130, 16), (203, 64), (601, 64)];

    private static PlanarFillSettings Settings(PlanarFactorKernel k) =>
        PlanarFillSettings.Default with { MaxDegreeOfParallelism = 4, FactorKernel = k };

    private static Mat<Complex> Synthetic(int n, int seed)
    {
        var rng = new Random(seed);
        var a = new Mat<Complex>(n, n);
        for (int i = 0; i < n; i++)
            for (int j = i; j < n; j++)
            {
                double scale = 1.0 / (1.0 + Math.Abs(i - j));
                var v = new Complex(scale * (2 * rng.NextDouble() - 1), scale * (2 * rng.NextDouble() - 1));
                if (i == j) v += new Complex(n * 0.05 + 2.0, 1.0);
                a[i, j] = v;
                a[j, i] = v;
            }
        return a;
    }

    private static Vec<Complex> Rhs(int n, int seed)
    {
        var rng = new Random(seed);
        var b = new Vec<Complex>(n);
        for (int i = 0; i < n; i++) b[i] = new Complex(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
        return b;
    }

    private static double RelDiff(Vec<Complex> x, Vec<Complex> y)
    {
        double num = 0, den = 0;
        for (int i = 0; i < x.Count; i++) { num += Complex.Abs(x[i] - y[i]) * Complex.Abs(x[i] - y[i]); den += Complex.Abs(y[i]) * Complex.Abs(y[i]); }
        return Math.Sqrt(num / den);
    }

    [Fact]
    public void ScalarKernel_IsP7sLoop_BitForBit()
    {
        Assert.Equal(PlanarFactorKernel.Scalar, PlanarFillSettings.Default.FactorKernel);
        foreach (var (n, bs) in Cases)
        {
            var a = Synthetic(n, 17 + n);
            var mine = BlockLowerMatrix.FromLower(a, bs);
            var f = SymmetricFactorization.Factor(mine, Settings(PlanarFactorKernel.Scalar));
            var (lRef, dRef) = P7Reference(BlockLowerMatrix.FromLower(a, bs));
            for (int j = 0; j < n; j++)
            {
                Assert.Equal(dRef[j], f.Diagonal[j]);
                var c = mine.Column(j); var r = lRef.Column(j);
                for (int i = 0; i < c.Length; i++) Assert.Equal(r[i], c[i]);
            }
        }
    }

    [Fact]
    public void SimdKernel_AgreesWithScalar_ToRoundOff() => AgreesWithScalar(vector128: false);

    [Fact]
    public void Vector128Path_AgreesWithScalar_ToRoundOff() => AgreesWithScalar(vector128: true);

    private void AgreesWithScalar(bool vector128)
    {
        _out.WriteLine($"   N  nb   residual scalar  residual simd   |x−x_s|/|x_s|   growth Δ    pivot ratio Δ   ({(vector128 ? "128" : "native")}-bit)");
        foreach (var (n, bs) in Cases)
        {
            var a = Synthetic(n, 17 + n);
            var b = Rhs(n, 5 + n);
            var fs = SymmetricFactorization.Factor(BlockLowerMatrix.FromLower(a, bs), Settings(PlanarFactorKernel.Scalar), vector128);
            var fv = SymmetricFactorization.Factor(BlockLowerMatrix.FromLower(a, bs), Settings(PlanarFactorKernel.Simd), vector128);
            var xs = fs.Solve(b); var xv = fv.Solve(b);
            double rs = SymmetricFactorization.Residual(a, xs, b), rv = SymmetricFactorization.Residual(a, xv, b);
            double dx = RelDiff(xv, xs);
            double dg = Math.Abs(fv.GrowthFactor - fs.GrowthFactor) / Math.Max(fs.GrowthFactor, 1e-300);
            double dp = Math.Abs(fv.SmallestPivotRatio - fs.SmallestPivotRatio) / fs.SmallestPivotRatio;
            _out.WriteLine($"{n,5} {bs,3}   {rs,12:E2}   {rv,12:E2}   {dx,12:E2}   {dg,10:E1}   {dp,10:E1}");
            Assert.True(rv <= 10 * Math.Max(rs, 1e-16), $"N {n}: residual {rv:E2} against the scalar kernel's {rs:E2}");
            Assert.True(dx < 1e-12, $"N {n}: solution moved {dx:E2}");
            Assert.True(n == 1 || dg < 1e-12, $"N {n}: growth moved {dg:E2}");
            Assert.True(dp < 1e-12, $"N {n}: pivot ratio moved {dp:E2}");
        }
    }

    /// <summary>P7's scalar factorisation loop, serial — R-fil-11 makes the schedule
    /// irrelevant to the bits. Kept verbatim in its arithmetic so a change to the scalar kernel fails test 1.</summary>
    private static (BlockLowerMatrix L, Complex[] D) P7Reference(BlockLowerMatrix a)
    {
        int n = a.Size, nb = a.BlockSize;
        var d = new Complex[n];
        for (int pk = 0, k = 0; k < n; pk++, k += nb)
        {
            int jb = a.PanelWidth(pk), lda = a.PanelLeading(pk);
            var s = a.Panel(pk);
            int end = k + jb;
            for (int j = k; j < end; j++)
            {
                int cj = (j - k) * lda - k;
                Complex dj = s[j + cj];
                d[j] = dj;
                Complex inv = Complex.One / dj;
                double ir = inv.Real, ii = inv.Imaginary;
                for (int i = j + 1; i < n; i++)
                {
                    Complex v = s[i + cj];
                    double vr = v.Real, vi = v.Imaginary;
                    s[i + cj] = new Complex(vr * ir - vi * ii, vr * ii + vi * ir);
                }
                for (int q = j + 1; q < end; q++)
                {
                    Complex c = dj * s[q + cj];
                    if (c == Complex.Zero) continue;
                    double cr = c.Real, ci = c.Imaginary;
                    int cq = (q - k) * lda - k;
                    for (int i = q; i < n; i++)
                    {
                        Complex l = s[i + cj];
                        double lr = l.Real, li = l.Imaginary;
                        s[i + cq] -= new Complex(lr * cr - li * ci, lr * ci + li * cr);
                    }
                }
            }
            int start = k + jb;
            for (int col = start; col < n; col++)
            {
                var dst = a.Column(col);
                int len = n - col;
                for (int p = k; p < start; p++)
                {
                    int cp = (p - k) * lda + (col - k);
                    Complex c = d[p] * s[cp];
                    if (c == Complex.Zero) continue;
                    double cr = c.Real, ci = c.Imaginary;
                    var src = s.Slice(cp, len);
                    for (int i = 0; i < len; i++)
                    {
                        Complex l = src[i];
                        double lr = l.Real, li = l.Imaginary;
                        dst[i] -= new Complex(lr * cr - li * ci, lr * ci + li * cr);
                    }
                }
            }
        }
        return (a, d);
    }
}

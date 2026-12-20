using CircuitRF.Core.Devices.Composed;
using CircuitRF.Engine.Modeling;

namespace CircuitRF.Engine.Tests.Composed;

/// <summary>brief-modelcomposer-2 R-mc2-1: the table is a tensor-product cubic spline, C² on every axis,
/// accurate to the cubic's own error bound, with smoothing that reduces to interpolation at λ = 0.</summary>
public sealed class TableEvaluatorTests
{
    private static double F(double x, double y) => Math.Sin(x) * Math.Exp(0.3 * y) + 0.1 * x * y * y;

    // Non-uniform on both axes.
    private static readonly double[] Xs = [.. Enumerable.Range(0, 17).Select(i => 3.0 * Math.Pow(i / 16.0, 1.15))];
    private static readonly double[] Ys = [.. Enumerable.Range(0, 13).Select(i => -1.0 + 2.0 * i / 12.0 + 0.03 * Math.Sin(i))];

    private static double[] Values => [.. Xs.SelectMany(x => Ys.Select(y => F(x, y)))];

    private static TableEvaluator Table(double lambda = 0.0)
        => new([Xs, Ys], TensorSplineFit.Fit([Xs, Ys], Values, lambda));

    [Fact]
    public void ASpline_ReproducesASampledFunction_AndItsGradient_WithinTheCubicsBound()
    {
        // A cubic spline's error is O(h⁴)·max|f⁗| in value and O(h³)·max|f⁗| in slope. Stated with
        // a constant of one: ∂⁴f/∂x⁴ ≤ e^0.3 and ∂⁴f/∂y⁴ ≤ 0.0081·e^0.3 on this box.
        double hx = Xs.Zip(Xs.Skip(1), (a, b) => b - a).Max(), hy = Ys.Zip(Ys.Skip(1), (a, b) => b - a).Max();
        double m4x = Math.Exp(0.3), m4y = 0.0081 * Math.Exp(0.3);
        double valueBound = Math.Pow(hx, 4) * m4x + Math.Pow(hy, 4) * m4y;
        double slopeBound = Math.Pow(hx, 3) * m4x + Math.Pow(hy, 3) * m4y;

        var t = Table();
        var g = new double[2];
        double worstValue = 0, worstSlope = 0;
        for (double x = 0.013; x < 3.0; x += 0.0731)
            for (double y = -0.987; y < 0.98; y += 0.0613)
            {
                double s = t.Evaluate([x, y], g);
                worstValue = Math.Max(worstValue, Math.Abs(s - F(x, y)));
                worstSlope = Math.Max(worstSlope, Math.Abs(g[0] - Math.Cos(x) * Math.Exp(0.3 * y) - 0.1 * y * y));
                worstSlope = Math.Max(worstSlope, Math.Abs(g[1] - 0.3 * Math.Sin(x) * Math.Exp(0.3 * y) - 0.2 * x * y));
            }

        Assert.True(worstValue <= valueBound, $"value error {worstValue:E3} > bound {valueBound:E3}");
        Assert.True(worstSlope <= slopeBound, $"slope error {worstSlope:E3} > bound {slopeBound:E3}");
    }

    [Fact]
    public void TheSecondDerivative_IsContinuousAcrossAKnot()
    {
        var t = Table();
        double knot = Xs[5];          // a simple knot of the not-a-knot spline (sites 2 … n−3)
        double y = 0.37, d = 1e-6;

        // ∂²s/∂x² on each side, as a finite difference of the exact slope taken wholly on that side.
        double Slope(double x) { var g = new double[2]; t.Evaluate([x, y], g); return g[0]; }
        double left  = (Slope(knot - d) - Slope(knot - 2 * d)) / d;
        double right = (Slope(knot + 2 * d) - Slope(knot + d)) / d;

        Assert.True(Math.Abs(left - right) <= 1e-4 * Math.Max(Math.Abs(left), 1.0),
            $"s″ jumps at the knot: {left:R} vs {right:R}");
        // And it is a real second derivative, not zero on both sides.
        Assert.True(Math.Abs(left) > 0.1);
    }

    [Fact]
    public void SmoothingWithLambdaZero_EqualsInterpolation()
    {
        var exact = Table(0.0);
        var smoothed = Table(1e-3);
        double worstExact = 0, worstSmoothed = 0;
        var g = new double[2];
        for (int i = 0; i < Xs.Length; i++)
            for (int j = 0; j < Ys.Length; j++)
            {
                double f = F(Xs[i], Ys[j]);
                worstExact    = Math.Max(worstExact, Math.Abs(exact.Evaluate([Xs[i], Ys[j]], g) - f));
                worstSmoothed = Math.Max(worstSmoothed, Math.Abs(smoothed.Evaluate([Xs[i], Ys[j]], g) - f));
            }

        Assert.True(worstExact <= 1e-12, $"λ = 0 misses a site by {worstExact:E3}");
        Assert.True(worstSmoothed > 1e-6, "λ > 0 left every site untouched — the penalty did nothing");
    }

    /// <summary>The evaluator contracts its coefficients one axis at a time; this holds it to the plain tensor sum over all
    /// 4^d live terms, for the value, every gradient entry and the Hessian-vector product, on a five-input table.</summary>
    [Fact]
    public void AFiveInputTable_EqualsTheTermByTermTensorSum_InValueGradientAndHessianVector()
    {
        var rng = new Random(7);
        double[][] sites = [.. Enumerable.Range(0, 5).Select(k => Enumerable.Range(0, 4 + k).Select(i => i + 0.3 * rng.NextDouble()).ToArray())];
        int size = sites.Aggregate(1, (n, s) => n * CubicBSpline.BasisCount(s.Length));
        double[] coef = [.. Enumerable.Range(0, size).Select(_ => rng.NextDouble() - 0.5)];
        var t = new TableEvaluator(sites, coef);
        int d = sites.Length;
        var knots = sites.Select(s => CubicBSpline.Knots(s)).ToArray();
        var strides = new int[d]; for (int k = d - 1, n = 1; k >= 0; k--) { strides[k] = n; n *= CubicBSpline.BasisCount(sites[k].Length); }

        for (int trial = 0; trial < 20; trial++)
        {
            double[] x = [.. sites.Select(s => s[0] + (s[^1] - s[0]) * rng.NextDouble())];
            double[] w = [.. Enumerable.Range(0, d).Select(_ => rng.NextDouble() - 0.5)];
            var b = new double[d][]; var first = new int[d];
            for (int k = 0; k < d; k++)
            {
                int span = CubicBSpline.Span(knots[k], x[k]); first[k] = span - CubicBSpline.Degree;
                b[k] = new double[12]; CubicBSpline.BasisDerivatives(knots[k], span, x[k], b[k]);
            }
            double v = 0; var g = new double[d]; var hw = new double[d];
            for (int term = 0; term < 1 << (2 * d); term++)
            {
                var j = Enumerable.Range(0, d).Select(k => (term >> (2 * (d - 1 - k))) & 3).ToArray();
                double c = coef[Enumerable.Range(0, d).Sum(k => (first[k] + j[k]) * strides[k])];
                double P(int order0, int a, int order1, int bb) => Enumerable.Range(0, d).Aggregate(1.0, (p, m) =>
                    p * b[m][(m == a ? order0 : m == bb ? order1 : 0) * 4 + j[m]]);
                v += c * P(0, -1, 0, -1);
                for (int k = 0; k < d; k++)
                {
                    g[k] += c * P(1, k, 0, -1);
                    for (int l = 0; l < d; l++) hw[k] += c * w[l] * (l == k ? P(2, k, 0, -1) : P(1, k, 1, l));
                }
            }
            var gt = new double[d]; var hwt = new double[d];
            double vt = t.Evaluate(x, gt, w, hwt);
            Assert.Equal(v, vt, 1e-12);
            for (int k = 0; k < d; k++) { Assert.Equal(g[k], gt[k], 1e-11); Assert.Equal(hw[k], hwt[k], 1e-10); }
            var g2 = new double[d];
            Assert.Equal(v, t.Evaluate(x, g2), 1e-12);
            for (int k = 0; k < d; k++) Assert.Equal(g[k], g2[k], 1e-11);
        }
    }
}

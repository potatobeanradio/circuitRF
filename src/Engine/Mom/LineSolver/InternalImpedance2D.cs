using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>
/// 2D cross-section filamentary PEEC solver for low-to-mid frequency conductor internal impedance
/// (1 kHz through the <c>δ ≈ t/2</c> skin-effect transition).
///
/// <para><b>Why this exists alongside Wheeler's rule.</b> Wheeler's incremental inductance rule
/// assumes <c>δ ≪ t</c>, which fails below ~14 MHz for 35 µm (1 oz) copper. Discretizing each
/// trapezoidal trace and its ground-return strip into skin-graded 2D filaments and solving the
/// gauge-invariant saddle-point partial-inductance system <c>(R + jωL)I + λ·1 = C·V</c>,
/// <c>1ᵀI = 0</c> produces exact DC resistance <c>1/(σA)</c>, exact DC internal inductance
/// <c>L_int(ω)</c>, current crowding, and differential proximity effect down to 1 kHz.</para>
/// </summary>
public sealed class InternalImpedance2D
{
    private readonly record struct Filament(
        double X,
        double Y,
        double W,
        double H,
        double RdcPerM,
        int GroupIndex); // 0..N-1 = signal conductors, -1 = return ground

    private readonly Filament[] _filaments;
    private readonly double[,] _lPartial;
    private readonly int _signalCount;
    private readonly Mat<double> _lHighFreqBaseline;

    private InternalImpedance2D(Filament[] filaments, double[,] lPartial, int signalCount)
    {
        _filaments = filaments;
        _lPartial = lPartial;
        _signalCount = signalCount;
        // High-frequency PEEC reference (where current sits on the outermost filament ring) so
        // L_int(ω) = max(0, L_peec(ω) - L_peec(ω_hf)) isolates pure internal inductance cleanly
        // without double-counting the BEM's exact external inductance L_ext.
        var (_, lHf) = SolveRaw(2.0 * Math.PI * 5.0e9);
        _lHighFreqBaseline = lHf;
    }

    /// <summary>
    /// Builds a filament mesh for the signal conductors and finite-conductivity reference grounds.
    /// Returns null if all conductors are perfect (PEC) or empty.
    /// </summary>
    public static InternalImpedance2D? Build(
        IReadOnlyList<CrossSectionConductor> signals,
        IReadOnlyList<CrossSectionConductor> groundConductors,
        CrossSectionPlane? bottomGround,
        CrossSectionPlane? topGround)
    {
        if (signals.Count == 0) return null;

        bool anyLossy = signals.Any(s => s.SigmaSm > 0 && !double.IsPositiveInfinity(s.SigmaSm));
        if (!anyLossy) return null;

        var filaments = new List<Filament>(192);
        double xMin = double.MaxValue, xMax = double.MinValue;
        double yMin = double.MaxValue, yMax = double.MinValue;

        for (int c = 0; c < signals.Count; c++)
        {
            var outline = Polygon2D.AsCcw(signals[c].Outline);
            var (cx0, cy0, cx1, cy1) = Polygon2D.Bounds(outline);
            xMin = Math.Min(xMin, cx0);
            xMax = Math.Max(xMax, cx1);
            yMin = Math.Min(yMin, cy0);
            yMax = Math.Max(yMax, cy1);

            DiscretizePolygon(outline, signals[c].SigmaSm, c, nx: 8, ny: 5, filaments);
        }

        double spanX = Math.Max(xMax - xMin, 1e-6);
        double hRef = bottomGround is not null
            ? Math.Max(yMin - bottomGround.Y, 1e-5)
            : Math.Max(yMax - yMin, 1e-5);

        // Discretize coplanar ground strips if present.
        foreach (var gc in groundConductors)
        {
            var outline = Polygon2D.AsCcw(gc.Outline);
            DiscretizePolygon(outline, gc.SigmaSm, -1, nx: 6, ny: 3, filaments);
        }

        // Discretize a finite return strip on bottom / top infinite planes directly beneath the traces.
        double returnHalfWidth = 0.5 * spanX + 5.0 * hRef;
        double returnCx = 0.5 * (xMin + xMax);

        if (bottomGround is not null)
        {
            double tPlane = bottomGround.ThicknessM > 0 ? bottomGround.ThicknessM : 35e-6;
            DiscretizePlaneStrip(
                returnCx - returnHalfWidth, returnCx + returnHalfWidth,
                bottomGround.Y - tPlane, bottomGround.Y,
                bottomGround.SigmaSm, nx: 10, ny: 3, gradeTop: true, filaments);
        }

        if (topGround is not null)
        {
            double tPlane = topGround.ThicknessM > 0 ? topGround.ThicknessM : 35e-6;
            DiscretizePlaneStrip(
                returnCx - returnHalfWidth, returnCx + returnHalfWidth,
                topGround.Y, topGround.Y + tPlane,
                topGround.SigmaSm, nx: 10, ny: 3, gradeTop: false, filaments);
        }

        // If there is no explicit ground conductor or plane (e.g. two-wire differential pair with no ground),
        // we cannot form a return-to-ground loop here; fall back gracefully.
        bool hasReturn = filaments.Any(f => f.GroupIndex == -1);
        if (!hasReturn) return null;

        int nf = filaments.Count;
        var arr = filaments.ToArray();
        var lPartial = new double[nf, nf];
        double coeff = -EmConstants.Mu0 / (2.0 * Math.PI);

        // Reference length cancels identically in the 1ᵀI = 0 saddle-point solve, but choosing a
        // physical scale keeps the matrix well conditioned.
        double rRef = Math.Max(hRef, 1e-4);

        for (int i = 0; i < nf; i++)
        {
            double gmdSelf = Math.Max(0.2235 * (arr[i].W + arr[i].H), 1e-12);
            lPartial[i, i] = coeff * Math.Log(gmdSelf / rRef);
            for (int j = i + 1; j < nf; j++)
            {
                double dx = arr[i].X - arr[j].X;
                double dy = arr[i].Y - arr[j].Y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                double v = coeff * Math.Log(Math.Max(d, 0.5 * gmdSelf) / rRef);
                lPartial[i, j] = v;
                lPartial[j, i] = v;
            }
        }

        return new InternalImpedance2D(arr, lPartial, signals.Count);
    }

    /// <summary>
    /// Evaluates the N×N loop series resistance <c>[R(ω)]</c> (Ω/m) and internal inductance
    /// <c>[L_int(ω)]</c> (H/m) at angular frequency <paramref name="omegaRadS"/>.
    /// </summary>
    public (Mat<double> R, Mat<double> LInt) Evaluate(double omegaRadS)
    {
        var (r, lLoop) = SolveRaw(omegaRadS);
        var lInt = new Mat<double>(_signalCount, _signalCount);
        for (int i = 0; i < _signalCount; i++)
        for (int j = 0; j < _signalCount; j++)
        {
            double diff = lLoop[i, j] - _lHighFreqBaseline[i, j];
            // Diagonal internal inductance is strictly non-negative.
            lInt[i, j] = i == j ? Math.Max(0.0, diff) : diff;
        }
        return (r, lInt);
    }

    private (Mat<double> R, Mat<double> L) SolveRaw(double omegaRadS)
    {
        int nf = _filaments.Length;
        int dim = nf + 1;
        var a = new Mat<Complex>(dim, dim);

        for (int i = 0; i < nf; i++)
        {
            a[i, i] = new Complex(_filaments[i].RdcPerM, omegaRadS * _lPartial[i, i]);
            for (int j = i + 1; j < nf; j++)
            {
                var off = new Complex(0.0, omegaRadS * _lPartial[i, j]);
                a[i, j] = off;
                a[j, i] = off;
            }
            a[i, nf] = Complex.One;
            a[nf, i] = Complex.One;
        }
        a[nf, nf] = Complex.Zero;

        var lu = a.Lu();
        var yLoop = new Mat<Complex>(_signalCount, _signalCount);

        for (int c = 0; c < _signalCount; c++)
        {
            var rhs = new Vec<Complex>(dim);
            for (int i = 0; i < nf; i++)
                if (_filaments[i].GroupIndex == c)
                    rhs[i] = Complex.One;

            var sol = lu.Solve(rhs);
            for (int r = 0; r < _signalCount; r++)
            {
                Complex sum = Complex.Zero;
                for (int i = 0; i < nf; i++)
                    if (_filaments[i].GroupIndex == r)
                        sum += sol[i];
                yLoop[r, c] = sum;
            }
        }

        // Z_loop = Y_loop⁻¹
        var zLoop = InvertComplex(yLoop);
        var rMat = new Mat<double>(_signalCount, _signalCount);
        var lMat = new Mat<double>(_signalCount, _signalCount);

        for (int i = 0; i < _signalCount; i++)
        for (int j = 0; j < _signalCount; j++)
        {
            // Symmetrise to clean floating-point rounding.
            Complex z = 0.5 * (zLoop[i, j] + zLoop[j, i]);
            rMat[i, j] = z.Real;
            lMat[i, j] = omegaRadS > 0.0 ? z.Imaginary / omegaRadS : 0.0;
        }

        return (rMat, lMat);
    }

    private static void DiscretizePolygon(
        IReadOnlyList<EmPoint> poly,
        double sigmaSm,
        int groupIndex,
        int nx,
        int ny,
        List<Filament> output)
    {
        var (_, y0, _, y1) = Polygon2D.Bounds(poly);
        double h = y1 - y0;
        if (!(h > 0.0)) return;

        double[] yFracs = GradedFractions(ny, bothEnds: true);
        double[] xFracs = GradedFractions(nx, bothEnds: true);

        bool pec = double.IsPositiveInfinity(sigmaSm) || !(sigmaSm > 0.0);

        for (int iy = 0; iy < ny; iy++)
        {
            double ya = y0 + yFracs[iy] * h;
            double yb = y0 + yFracs[iy + 1] * h;
            double ym = 0.5 * (ya + yb);
            double dy = yb - ya;

            var spans = Polygon2D.HorizontalFootprint(poly, ym, 1e-12 * Math.Max(h, 1.0));
            foreach (var (sx0, sx1) in spans)
            {
                double sw = sx1 - sx0;
                if (!(sw > 0.0)) continue;

                for (int ix = 0; ix < nx; ix++)
                {
                    double xa = sx0 + xFracs[ix] * sw;
                    double xb = sx0 + xFracs[ix + 1] * sw;
                    double dx = xb - xa;
                    double area = dx * dy;
                    if (!(area > 0.0)) continue;

                    double rdc = pec ? 0.0 : 1.0 / (sigmaSm * area);
                    output.Add(new Filament(0.5 * (xa + xb), ym, dx, dy, rdc, groupIndex));
                }
            }
        }
    }

    private static void DiscretizePlaneStrip(
        double x0, double x1, double y0, double y1,
        double sigmaSm, int nx, int ny, bool gradeTop, List<Filament> output)
    {
        double w = x1 - x0;
        double h = y1 - y0;
        if (!(w > 0.0) || !(h > 0.0)) return;

        bool pec = double.IsPositiveInfinity(sigmaSm) || !(sigmaSm > 0.0);
        // Grade horizontally toward the center (under the traces) and vertically toward the facing surface.
        double[] xFracs = CenterGradedFractions(nx);
        double[] yFracs = OneSidedGradedFractions(ny, gradeAtEnd: gradeTop);

        for (int iy = 0; iy < ny; iy++)
        {
            double ya = y0 + yFracs[iy] * h;
            double yb = y0 + yFracs[iy + 1] * h;
            double dy = yb - ya;
            for (int ix = 0; ix < nx; ix++)
            {
                double xa = x0 + xFracs[ix] * w;
                double xb = x0 + xFracs[ix + 1] * w;
                double dx = xb - xa;
                double area = dx * dy;
                if (!(area > 0.0)) continue;

                double rdc = pec ? 0.0 : 1.0 / (sigmaSm * area);
                output.Add(new Filament(0.5 * (xa + xb), 0.5 * (ya + yb), dx, dy, rdc, -1));
            }
        }
    }

    private static double[] GradedFractions(int n, bool bothEnds)
    {
        var pts = new double[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double u = (double)i / n;
            // Cosine clustering gives finer filaments near both surfaces where skin current concentrates.
            pts[i] = bothEnds ? 0.5 * (1.0 - Math.Cos(Math.PI * u)) : u;
        }
        return pts;
    }

    private static double[] CenterGradedFractions(int n)
    {
        var pts = new double[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double s = 2.0 * i / n - 1.0; // [-1, 1]
            // Cubic stretching packs filaments tightly beneath the traces while spanning ±5h.
            double stretched = 0.5 * (1.0 + 0.35 * s + 0.65 * s * s * s);
            pts[i] = Math.Clamp(stretched, 0.0, 1.0);
        }
        pts[0] = 0.0;
        pts[n] = 1.0;
        return pts;
    }

    private static double[] OneSidedGradedFractions(int n, bool gradeAtEnd)
    {
        var pts = new double[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double u = (double)i / n;
            double g = 1.0 - Math.Cos(0.5 * Math.PI * u); // fine near 0, coarse near 1
            pts[i] = gradeAtEnd ? 1.0 - g : g;
        }
        Array.Sort(pts);
        pts[0] = 0.0;
        pts[n] = 1.0;
        return pts;
    }

    private static Mat<Complex> InvertComplex(Mat<Complex> m)
    {
        int n = m.RowCount;
        var lu = m.Lu();
        var inv = new Mat<Complex>(n, n);
        for (int j = 0; j < n; j++)
        {
            var e = new Vec<Complex>(n);
            e[j] = Complex.One;
            var col = lu.Solve(e);
            for (int i = 0; i < n; i++) inv[i, j] = col[i];
        }
        return inv;
    }
}

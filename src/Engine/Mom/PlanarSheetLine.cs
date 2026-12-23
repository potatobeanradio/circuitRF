// The series impedance of a calibration line whose metal is a sheet, from the current the metal carries rather than from the
// charge on it. The two are the same distribution only where the metal is thick against the skin depth. Below that the metal's own
// resistance spreads the current out, and the charge, which crowds to the edges at every frequency, reads the resistance high.
//
//     (P + D(ω)) q = ε₀ p ,   D = diag( Z_s / (jωμ₀ A) ) ,   Z′(ω) = jωμ₀ε₀ Δℓ / (T_long − T_short) ,   T = Σ w q
//
// P is the air-filled electrostatic matrix L is already read off, so D = 0 is that L exactly. It is solved once: every frequency's
// q lies, to far better than the mesh's own error, in the span of a few steps of the two expansions, one from the lossless charge and
// one from the direct-current distribution, and the system projected on those is six by six.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

internal sealed class PlanarSheetLine
{
    private const int StepsFromEachEnd = 3;

    private readonly Reduced _short, _long;
    private readonly double _lengthM;
    private readonly PlanarConductorLoss _loss;
    private readonly PlanarMesh _mesh;

    private PlanarSheetLine(Reduced s, Reduced l, double lengthM, PlanarConductorLoss loss, PlanarMesh mesh)
        => (_short, _long, _lengthM, _loss, _mesh) = (s, l, lengthM, loss, mesh);

    /// <summary>Whether a standard's metal has a loss to solve for: a perfect metal keeps the lossless arithmetic.</summary>
    public static bool Applies(PlanarFillSettings? settings, PlanarStandard std) =>
        (settings ?? PlanarFillSettings.Default).ConductorLoss is { } loss && !loss.IsPerfectOn(std.Mesh);

    public static PlanarSheetLine Build(PlanarStandard shortStd, PlanarStandard longStd, PlanarKernelTerms airFilled,
                                        PlanarFillSettings? settings, PlanarFillCores? shortCores, PlanarFillCores? longCores, double heightM)
    {
        var st = settings ?? PlanarFillSettings.Default;
        double dl = longStd.LengthM - shortStd.LengthM;
        if (!(dl > 0)) throw new InvalidOperationException("The two calibration standards have the same length.");
        var loss = st.ConductorLoss!;
        return new PlanarSheetLine(Reduce(shortStd, airFilled, st, shortCores, heightM, loss),
                                   Reduce(longStd, airFilled, st, longCores, heightM, loss), dl, loss, longStd.Mesh);
    }

    /// <summary>The air-filled capacitance per metre, which the inductance is read off.</summary>
    public Complex C0PerMetre => (_long.Lossless - _short.Lossless) / _lengthM;

    /// <summary>What the metal adds to jωL, in Ω/m: its resistance and the inductance inside it.</summary>
    public Complex ImpedancePerMetre(double omega)
    {
        var zs = _loss.SheetTable(_mesh, omega);
        Complex jwm = Complex.ImaginaryOne * omega * EmConstants.Mu0;
        var d = new Complex[zs.Length];
        for (int i = 0; i < d.Length; i++) d[i] = zs[i] / jwm;
        return jwm * EmConstants.Eps0 * _lengthM * (1.0 / (_long.Total(d) - _short.Total(d)) - 1.0 / (_long.Lossless - _short.Lossless));
    }

    private sealed record Reduced(Mat<Complex> P, Mat<Complex>[] D, Vec<Complex> Drive, Vec<Complex> Weight, Complex Lossless)
    {
        public Complex Total(Complex[] perLevel)
        {
            int k = Drive.Count;
            var a = new Mat<Complex>(k, k);
            for (int j = 0; j < k; j++)
                for (int i = 0; i < k; i++)
                {
                    a[i, j] = P[i, j];
                    for (int l = 0; l < D.Length; l++) a[i, j] += perLevel[l] * D[l][i, j];
                }
            var y = a.Lu().Solve(Drive);
            Complex t = Complex.Zero;
            for (int i = 0; i < k; i++) t += Weight[i] * y[i];
            return t;
        }
    }

    private static Reduced Reduce(PlanarStandard std, PlanarKernelTerms terms, PlanarFillSettings st, PlanarFillCores? cores,
                                  double heightM, PlanarConductorLoss loss)
    {
        var (multiply, solve) = PlanarDeembed.StaticOperator(std.Mesh, terms, st, cores, heightM);
        var cells = std.Mesh.Cells;
        int m = cells.Count, levels = Math.Max(std.Mesh.LayerNames.Count, 1);
        var level = new int[m];
        for (int i = 0; i < m; i++) level[i] = Math.Clamp(cells[i].LayerIndex, 0, levels - 1);
        var dc = loss.SheetTable(std.Mesh, 1.0);                       // far below any skin depth: 1/(σt)
        double scale = dc.Take(levels).Max(z => z.Real);
        double Resist(int i) => cells[i].Area > 0 ? Math.Max(dc[level[i]].Real / scale, 1e-6) / cells[i].Area : 0.0;

        Vec<Complex>? floating = std.FloatingPotential is { } fp ? solve(ToVec(fp, m)) : null;
        Vec<Complex> Neutral(Vec<Complex> v)                           // a conductor joined to nothing carries no net current
        {
            if (floating is not { } f) return v;
            Complex a = Complex.Zero, b = Complex.Zero;
            for (int i = 0; i < m; i++) { a += std.FloatingPotential![i] * v[i]; b += std.FloatingPotential[i] * f[i]; }
            if (b != Complex.Zero) for (int i = 0; i < m; i++) v[i] -= a / b * f[i];
            return v;
        }

        var drive = ToVec(std.ModePotential, m);
        var basis = new List<Vec<Complex>>();
        void Add(Vec<Complex> v)
        {
            var q = v.Copy();
            double before = Norm(q);
            for (int pass = 0; pass < 2; pass++)
                foreach (var b in basis)
                {
                    Complex d = Complex.Zero;
                    for (int i = 0; i < m; i++) d += Complex.Conjugate(b[i]) * q[i];
                    for (int i = 0; i < m; i++) q[i] -= d * b[i];
                }
            double n = Norm(q);
            if (!(n > 1e-9 * before)) return;
            for (int i = 0; i < m; i++) q[i] /= n;
            basis.Add(q);
        }

        // the charge the lossless line's C₀ is summed from, by the same steps, so a real metal leaves that number to the bit
        var full = new Vec<Complex>(m);
        for (int i = 0; i < m; i++) full[i] = EmConstants.Eps0 * drive[i];
        var up = Neutral(solve(full));
        Complex lossless = Complex.Zero;
        for (int i = 0; i < m; i++) lossless += std.ModeWeight is { } mw0 ? mw0[i] * up[i] : up[i];
        var down = new Vec<Complex>(m);
        for (int i = 0; i < m; i++) down[i] = Resist(i) > 0 ? drive[i] / Resist(i) : Complex.Zero;
        down = Neutral(down);
        for (int s = 0; s < StepsFromEachEnd; s++)
        {
            Add(up); Add(down);
            if (s == StepsFromEachEnd - 1) break;
            var next = new Vec<Complex>(m);
            for (int i = 0; i < m; i++) next[i] = Resist(i) * up[i];
            up = Neutral(solve(next));
            var pushed = multiply(down);
            next = new Vec<Complex>(m);
            for (int i = 0; i < m; i++) next[i] = Resist(i) > 0 ? pushed[i] / Resist(i) : Complex.Zero;
            down = Neutral(next);
        }

        int k = basis.Count;
        var p = new Mat<Complex>(k, k);
        var dl = new Mat<Complex>[levels];
        for (int l = 0; l < levels; l++) dl[l] = new Mat<Complex>(k, k);
        var rhs = new Vec<Complex>(k); var w = new Vec<Complex>(k);
        for (int j = 0; j < k; j++)
        {
            var pb = multiply(basis[j]);
            for (int r = 0; r < k; r++)
                for (int i = 0; i < m; i++)
                {
                    p[r, j] += basis[r][i] * pb[i];
                    if (cells[i].Area > 0) dl[level[i]][r, j] += basis[r][i] * basis[j][i] / cells[i].Area;
                }
            for (int i = 0; i < m; i++)
            {
                rhs[j] += EmConstants.Eps0 * drive[i] * basis[j][i];
                w[j]   += (std.ModeWeight is { } mw ? mw[i] : 1.0) * basis[j][i];
            }
        }
        return new Reduced(p, dl, rhs, w, lossless);
    }

    private static Vec<Complex> ToVec(IReadOnlyList<double>? v, int m)
    {
        var o = new Vec<Complex>(m);
        for (int i = 0; i < m; i++) o[i] = v is null ? 1.0 : v[i];
        return o;
    }

    private static double Norm(Vec<Complex> v)
    {
        double s = 0;
        for (int i = 0; i < v.Count; i++) s += v[i].Real * v[i].Real + v[i].Imaginary * v[i].Imaginary;
        return Math.Sqrt(s);
    }
}

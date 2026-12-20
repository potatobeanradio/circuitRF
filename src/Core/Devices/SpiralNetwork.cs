using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using RfCore;
using RfCore.Stability;

namespace CircuitRF.Core.Devices;

/// <summary>
/// Optional corrections that bring a spiral's estimate onto a reference coil, a measurement or an EM extraction. Every
/// one is neutral by default, and one set is meant to serve coils of every size in one metal stack.
/// </summary>
/// <param name="Ground">Scales a lone side's capacitance to ground (<c>Kg</c>).</param>
/// <param name="Shield">Scales how much the neighbouring turns take off that capacitance (<c>Ks</c>).</param>
/// <param name="Turns">Scales the capacitance between turns (<c>Km</c>).</param>
/// <param name="Mutual">Added to the logarithm in the mutual inductance of two NEIGHBOURING turns (<c>Ma</c>).</param>
/// <param name="MutualGap">The same, times ln(S/W): how that correction moves with the gap (<c>Mb</c>).</param>
/// <param name="Corner">Inductance added to every side, H (<c>Lc</c>).</param>
/// <param name="Exit">Inductance added to the way out over the turns, H (<c>Lx</c>).</param>
public sealed record SpiralCorrections(double Ground = 1, double Shield = 1, double Turns = 1, double Mutual = 0,
                                       double MutualGap = 0, double Corner = 0, double Exit = 0)
{
    public static readonly SpiralCorrections None = new();
}

/// <summary>The metal that carries a spiral's inner end out over its turns: its width, thickness and conductivity, and
/// the height and permittivity of the gap under it.</summary>
public readonly record struct SpiralBridge(double W, double T, double Sigma, double Height, double EpsR);

/// <summary>
/// A spiral as its SIDES. One node sits at every corner; a side is R(f) + jωL between two of them, with the mutual
/// inductance of every pair of sides (<see cref="PartialInductance"/>, each with its image in the ground plane), and
/// half its capacitance at each of its ends. The capacitances are of the cross-section the parallel sides on one flank
/// of the coil make (<see cref="MicrostripMultiLineModel.Solve"/>): to ground, less what the neighbouring turns shield,
/// and from turn to turn. The way out over the turns is one more branch, and every turn it crosses adds an overlap
/// capacitance.
///
/// <para><b>Why not one π.</b> A π resonates once. A coil of several turns is closer to a line wound on itself: its
/// turns carry different phases from about its first resonance on, and it goes on through further resonances. With a
/// node per corner the same inductance and capacitance, spread where they are, follow it there; at low frequency the two
/// circuits are the same.</para>
///
/// <para><b>Limits.</b> A side is one section, so a side longer than about a tenth of a wavelength is past it. The
/// magnetic field is quasi-static, current is uniform over the width, and nothing radiates.</para>
/// </summary>
internal sealed class SpiralNetwork
{
    private readonly int _sides, _nodes;
    private readonly double[,] _l, _c;
    private readonly double[] _length, _w, _t, _sigma;

    /// <param name="path">The current path from terminal 1, the outer end: <paramref name="sides"/> coil sides, then the
    /// segments of the way out to terminal 2.</param>
    /// <param name="perTurn">Sides in one turn: 4, or 8 for an octagonal coil.</param>
    public SpiralNetwork(IReadOnlyList<PartialInductance.Segment> path, int sides, int perTurn, double w, double s,
                         double t, double sigma, double h, double epsR, SpiralBridge bridge, SpiralCorrections k)
    {
        _sides = sides;
        int n = path.Count;
        _nodes = n + 1;
        _length = [.. path.Select(p => p.Length)];
        _w = [.. path.Select((_, i) => i < sides ? w : bridge.W)];
        _t = [.. path.Select((_, i) => i < sides ? t : bridge.T)];
        _sigma = [.. path.Select((_, i) => i < sides ? sigma : bridge.Sigma)];

        _l = Inductances(path, sides, perTurn, w, s, h, k);
        _c = new double[_nodes, _nodes];
        AddSideCapacitances(path, sides, perTurn, w, s, t, h, epsR, k);

        // The way out: an overlap at every turn it crosses (the innermost side's counterpart on each later turn), shared
        // between the two ends of the side and of the exit.
        double overlap = MmicPassiveFormulas.ParallelPlateCapacitance(bridge.EpsR, w, bridge.W, bridge.Height);
        for (int i = sides - 1 - perTurn; i >= 0; i -= perTurn)
            foreach (int a in (int[])[i, i + 1])
                foreach (int b in (int[])[sides, n])
                    AddCapacitance(a, b, overlap / 4);
    }

    private double[,] Inductances(IReadOnlyList<PartialInductance.Segment> path, int sides, int perTurn, double w, double s,
                                  double h, SpiralCorrections k)
    {
        int n = path.Count;
        var l = new double[n, n];
        bool ground = h > 0 && double.IsFinite(h);
        for (int i = 0; i < n; i++)
        {
            if (!(_length[i] > 0)) continue;
            l[i, i] = MmicPassiveFormulas.RibbonInductance(_length[i], _w[i], _t[i]) + (i < sides ? k.Corner : 0);
            for (int j = i; j < n; j++)
            {
                if (!(_length[j] > 0)) continue;
                double floor = 0.2235 * (w + _t[0]), m = 0;
                if (i != j) m += PartialInductance.Mutual(path[i], path[j], floor);
                if (ground) m -= PartialInductance.Mutual(path[i], path[j] with { Z = -2 * h - path[j].Z }, floor);
                // Two neighbouring turns: the correction is to the logarithm of their distance, µ₀/2π per unit length.
                if (j - i == perTurn && j < sides)
                    m += 2e-7 * Overlap(path[i], path[j]) * (k.Mutual + (k.MutualGap == 0 ? 0 : k.MutualGap * Math.Log(s / w)));
                l[i, j] += m;
                if (i != j) l[j, i] = l[i, j];
            }
        }
        if (n > sides) l[sides, sides] += k.Exit;
        return l;
    }

    private void AddSideCapacitances(IReadOnlyList<PartialInductance.Segment> path, int sides, int perTurn, double w, double s,
                                     double t, double h, double epsR, SpiralCorrections k)
    {
        var sub = new MicrostripSubstrate(h, t, epsR, 0, 0);
        double lone = MicrostripMultiLineModel.Solve([w], [], sub).C[0, 0];
        for (int flank = 0; flank < perTurn; flank++)
        {
            int[] at = [.. Enumerable.Range(0, sides).Where(i => i % perTurn == flank)];
            if (at.Length == 0) continue;
            var c = MicrostripMultiLineModel.Solve([.. at.Select(_ => w)], [.. at.Skip(1).Select(_ => s)], sub).C;
            for (int a = 0; a < at.Length; a++)
            {
                double own = 0, along = 0;
                for (int b = 0; b < at.Length; b++)
                {
                    own += c[a, b];
                    if (Math.Abs(a - b) == 1) along = Math.Max(along, Overlap(path[at[a]], path[at[b]]));
                    if (b > a && Overlap(path[at[a]], path[at[b]]) is > 0 and var o)
                    {
                        AddCapacitance(at[a], at[b], -c[a, b] * o / 2 * k.Turns);
                        AddCapacitance(at[a] + 1, at[b] + 1, -c[a, b] * o / 2 * k.Turns);
                    }
                }
                double len = _length[at[a]];
                double cg = Math.Max(k.Ground * lone * len - k.Shield * (lone - own) * Math.Min(along, len), 0);
                _c[at[a], at[a]] += cg / 2;
                _c[at[a] + 1, at[a] + 1] += cg / 2;
            }
        }
    }

    private void AddCapacitance(int a, int b, double c)
    {
        _c[a, a] += c;
        _c[b, b] += c;
        _c[a, b] -= c;
        _c[b, a] -= c;
    }

    /// <summary>How far two parallel segments run beside each other.</summary>
    private static double Overlap(in PartialInductance.Segment a, in PartialInductance.Segment b)
    {
        double la = a.Length;
        if (!(la > 0)) return 0;
        double ux = (a.X2 - a.X1) / la, uy = (a.Y2 - a.Y1) / la;
        double p = (b.X1 - a.X1) * ux + (b.Y1 - a.Y1) * uy, q = (b.X2 - a.X1) * ux + (b.Y2 - a.Y1) * uy;
        return Math.Max(0, Math.Min(la, Math.Max(p, q)) - Math.Max(0, Math.Min(p, q)));
    }

    /// <summary>A strip's series resistance, Ω, with the current on both its faces: a turn's field surrounds it, unlike a
    /// line's, which is strongest under it.</summary>
    public static double Resistance(double freqHz, double length, double w, double t, double sigma)
    {
        double te = 2 * MmicPassiveFormulas.EffectiveThickness(freqHz, t / 2, sigma);
        return sigma > 0 && te > 0 && w > 0 ? length / (w * sigma * te) : 0;
    }

    /// <summary>The capacitance from the whole coil to ground, F.</summary>
    public double GroundCapacitance
    {
        get
        {
            double sum = 0;
            foreach (double v in _c) sum += v;
            return sum;
        }
    }

    /// <summary>The two-port's admittance between terminal 1 and terminal 2, every other corner eliminated.</summary>
    public (Complex Y11, Complex Y12, Complex Y22) Admittance(double omega)
    {
        int n = _length.Length;
        double f = omega / (2 * Math.PI);
        var z = new Complex[n, n];
        var incidence = new Complex[n, _nodes];
        for (int i = 0; i < n; i++)
        {
            double r = Resistance(f, _length[i], _w[i], _t[i], _sigma[i]);
            for (int j = 0; j < n; j++) z[i, j] = new Complex(0, omega * _l[i, j]);
            z[i, i] += Math.Max(r, 1e-9);
            incidence[i, i] = 1;
            incidence[i, i + 1] = -1;
        }
        var branch = WspMatrix.Solve(z, incidence);            // the sides' currents for a volt at each corner
        var y = new Complex[_nodes, _nodes];
        for (int a = 0; a < _nodes; a++)
            for (int b = 0; b < _nodes; b++)
            {
                y[a, b] = new Complex(0, omega * _c[a, b]);
                if (a < n) y[a, b] += branch[a, b];
                if (a > 0) y[a, b] -= branch[a - 1, b];
            }
        if (_nodes == 2) return (y[0, 0], y[0, 1], y[1, 1]);

        int m = _nodes - 2, last = _nodes - 1;
        var inner = new Complex[m, m];
        var drive = new Complex[m, 2];
        for (int a = 0; a < m; a++)
        {
            for (int b = 0; b < m; b++) inner[a, b] = y[a + 1, b + 1];
            drive[a, 0] = y[a + 1, 0];
            drive[a, 1] = y[a + 1, last];
        }
        var v = WspMatrix.Solve(inner, drive);
        Complex y11 = y[0, 0], y12 = y[0, last], y22 = y[last, last];
        for (int a = 0; a < m; a++)
        {
            y11 -= y[0, a + 1] * v[a, 0];
            y12 -= y[0, a + 1] * v[a, 1];
            y22 -= y[last, a + 1] * v[a, 1];
        }
        return (y11, y12, y22);
    }
}

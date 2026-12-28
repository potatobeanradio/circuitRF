using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>The one-input splitter of §8.1: an uneven Wilkinson with a delay line, or an uneven branch-line coupler (its
/// coupled port 90° behind its through port) with a delay line. Ideal lossless lines, ports at <see cref="Z0"/>; each
/// output is taken to its device's input match by an ideal transformer, which is part of that match.</summary>
public enum SplitterKind { Wilkinson, Coupler, Lumped }

/// <summary>A part of a lumped splitter: <c>L</c>, <c>C</c> or <c>R</c> between two nodes — 0 the input, 1 and 2 the arms, 3 and 4 the main and the
/// peaking gate, −1 ground.</summary>
public sealed record SplitterPart(string Name, char Kind, int A, int B, double Value);

public sealed record SplitterDesign
{
    public SplitterKind Kind { get; init; } = SplitterKind.Wilkinson;
    public required double Centre { get; init; }
    /// <summary>Peaking available power over the main's, linear.</summary>
    public required double PowerRatio { get; init; }
    /// <summary>Electrical length of the line in the peaking output at the centre, degrees (negative: in the main output).</summary>
    public double LineDeg { get; init; }
    public double Z0 { get; init; } = 50;
    /// <summary>The gates' source resistances, which a lumped splitter's last sections match to themselves; the others leave it to a transformer.</summary>
    public (double Main, double Peaking) Gates { get; init; } = (50, 50);

    /// <summary>Peaking lag behind the main at the centre the splitter itself gives (0 for the Wilkinson, 90° for the
    /// coupler), before the line.</summary>
    public double OwnLagDeg => Kind == SplitterKind.Coupler ? 90 : 0;
}

/// <summary>The splitter fitted to the phase wanted at each frequency: the line, and what is left.</summary>
public sealed record SplitterFit(SplitterDesign Design, double[] Frequencies, double[] WantedDeg, double[] GivenDeg, double[] ErrorDeg,
    double[] RatioErrorDb, double[] IsolationDb, double[] InputMatchDb)
{
    public double WorstErrorDeg => ErrorDeg.Max(Math.Abs);
    /// <summary>Delay of the line, s.</summary>
    public double DelaySeconds => Design.LineDeg / 360 / Design.Centre;
}

public static class Splitter
{
    /// <summary>
    /// The lumped splitter: the uneven Wilkinson with each quarter-wave arm a C-L-C section, then one section an output that matches the arm to its
    /// gate and holds half the lag between them. At the centre it is the Wilkinson and its line exactly. The sections' phases are picked as far from
    /// 0 and 180°, where their parts run away, as the lag allows; two shunt parts at one node are one part.
    /// </summary>
    public static IReadOnlyList<SplitterPart> Parts(SplitterDesign d)
    {
        double w = 2 * Math.PI * d.Centre, z0 = d.Z0, k2 = d.PowerRatio, k = Math.Sqrt(k2), z03 = z0 * Math.Sqrt((1 + k2) / (k2 * k)), z02 = k2 * z03;
        double lag = Wrap(d.LineDeg);
        var (tm, tp) = new[] { (90 - lag / 2, 90 + lag / 2), (-90 - (lag - 180) / 2, 90 + (lag - 180) / 2), (90 - (lag + 180) / 2, -90 + (lag + 180) / 2) }
            .MaxBy(t => Math.Min(Math.Abs(Math.Sin(t.Item1 * Math.PI / 180)), Math.Abs(Math.Sin(t.Item2 * Math.PI / 180))));
        // a section between two resistances at a phase: its series reactance, and the susceptance at each end
        static (double X, double B1, double B2) Section(double r1, double r2, double deg)
        {
            var (s, c) = Math.SinCos(deg * Math.PI / 180);
            double x = Math.Sqrt(r1 * r2) * s;
            return (x, (Math.Sqrt(r2 / r1) * c - 1) / -x, (Math.Sqrt(r1 / r2) * c - 1) / -x);
        }
        var parts = new List<SplitterPart>();
        void Series(string name, int a, int b, double x) => parts.Add(x > 0 ? new("L" + name, 'L', a, b, x / w) : new("C" + name, 'C', a, b, -1 / (x * w)));
        void Shunt(string name, int a, double y) { if (Math.Abs(y) > 1e-6) parts.Add(y > 0 ? new("C" + name, 'C', a, -1, y / w) : new("L" + name, 'L', a, -1, -1 / (y * w))); }
        var (m, p) = (Section(z0 * k, d.Gates.Main, tm), Section(z0 / k, d.Gates.Peaking, tp));
        Shunt("in", 0, 1 / z02 + 1 / z03);
        Series("a", 0, 1, z02); Series("b", 0, 2, z03);
        parts.Add(new("Rw", 'R', 1, 2, z0 * (k + 1 / k)));
        Shunt("wm", 1, 1 / z02 + m.B1); Shunt("wp", 2, 1 / z03 + p.B1);
        Series("m", 1, 3, m.X); Series("p", 2, 4, p.X);
        Shunt("gm", 3, m.B2); Shunt("gp", 4, p.B2);
        return parts;
    }

    /// <summary>The splitter's S-matrix at <paramref name="f"/>: port 1 the input, 2 to the main, 3 to the peaking device.</summary>
    public static Complex[,] S(SplitterDesign d, double f)
    {
        double fn = f / d.Centre, z0 = d.Z0, k2 = d.PowerRatio, k = Math.Sqrt(k2);
        var c = new Nodal(6);
        int main, peak;
        if (d.Kind == SplitterKind.Lumped)
        {
            foreach (var q in Parts(d)) c.Admittance(q.A, q.B, q.Kind == 'R' ? 1 / q.Value : q.Kind == 'C' ? new Complex(0, 2 * Math.PI * f * q.Value) : new Complex(0, -1 / (2 * Math.PI * f * q.Value)));
            return c.Ports([0, 3, 4], [z0, d.Gates.Main, d.Gates.Peaking]);
        }
        if (d.Kind == SplitterKind.Wilkinson)
        {
            // the uneven Wilkinson: arms to 1 (main) and 2 (peaking), loaded at z0·k and z0/k, a quarter-wave
            // transformer from each to z0 (nodes 3 and 4)
            double z03 = z0 * Math.Sqrt((1 + k2) / (k2 * k)), z02 = k2 * z03;
            c.Line(0, 1, z02, 90 * fn); c.Line(0, 2, z03, 90 * fn);
            c.Resistor(1, 2, z0 * (k + 1 / k));
            c.Line(1, 3, z0 * Math.Sqrt(k), 90 * fn); c.Line(2, 4, z0 / Math.Sqrt(k), 90 * fn);
            main = 3; peak = 4;
        }
        else
        {
            // the uneven branch line: through (1) to the main, coupled (2) to the peaking device, isolated (3) loaded
            double zs = z0 / Math.Sqrt(1 + k2), zp = z0 / k;
            c.Line(0, 1, zs, 90 * fn); c.Line(3, 2, zs, 90 * fn);
            c.Line(0, 3, zp, 90 * fn); c.Line(1, 2, zp, 90 * fn);
            c.Load(3, z0);
            main = 1; peak = 2;
        }
        if (Math.Abs(d.LineDeg) > 1e-9)
        {
            if (d.LineDeg > 0) { c.Line(peak, 5, z0, d.LineDeg * fn); peak = 5; }
            else { c.Line(main, 5, z0, -d.LineDeg * fn); main = 5; }
        }
        else c.Load(5, z0);
        return c.Ports([0, main, peak], [z0, z0, z0]);
    }

    /// <summary>Peaking and main outputs over the input, at <paramref name="f"/> (the delay line included).</summary>
    public static (Complex Main, Complex Peaking) Transfer(SplitterDesign d, double f)
    {
        var s = S(d, f);
        return (s[1, 0], s[2, 0]);
    }

    /// <summary>The line that best fits <paramref name="wantedDeg"/> (the peaking lag behind the main wanted at each
    /// frequency): its length is the offset at the centre plus whole turns, picked to fit the slope too.</summary>
    public static SplitterFit Fit(SplitterKind kind, double centre, double powerRatio, double[] fs, double[] wantedDeg, (double Main, double Peaking)? gates = null)
    {
        var fits = new List<SplitterFit>();
        double w0 = wantedDeg[Array.IndexOf(fs, fs.OrderBy(f => Math.Abs(f - centre)).First())];
        // a lumped section's phase has no whole turns to add
        for (int turns = kind == SplitterKind.Lumped ? 0 : -1; turns <= (kind == SplitterKind.Lumped ? 0 : 3); turns++)
        {
            var probe = new SplitterDesign { Kind = kind, Centre = centre, PowerRatio = powerRatio, Gates = gates ?? (50, 50) };
            double line = Wrap(w0 - Lag(probe, centre)) + 360 * turns;
            // least squares on the line around that start: the lag is not exactly linear for the coupler
            for (int pass = 0; pass < 3; pass++)
            {
                double num = 0, den = 0;
                var d = probe with { LineDeg = line };
                for (int i = 0; i < fs.Length; i++)
                {
                    double e = Wrap(wantedDeg[i] - Lag(d, fs[i]));
                    double dl = fs[i] / centre;
                    num += e * dl; den += dl * dl;
                }
                line += num / den;
            }
            fits.Add(Judge(probe with { LineDeg = line }, fs, wantedDeg));
        }
        // the shortest line that follows the lag closely enough: a turn more is a tenth of a metre of board for a degree or two
        static double Worst(SplitterFit f) => f.ErrorDeg.Max(Math.Abs);
        double allowed = Math.Max(CloseEnoughDeg, fits.Min(Worst) + 3);
        return fits.Where(f => Worst(f) <= allowed).MinBy(f => Math.Abs(f.Design.LineDeg))!;
    }

    /// <summary>The phase error the shortest line may leave before a longer one is taken, degrees (assumed).</summary>
    private const double CloseEnoughDeg = 8;

    public static SplitterFit Judge(SplitterDesign d, double[] fs, double[] wantedDeg)
    {
        int n = fs.Length;
        var given = new double[n]; var err = new double[n]; var rat = new double[n]; var iso = new double[n]; var match = new double[n];
        for (int i = 0; i < n; i++)
        {
            var s = S(d, fs[i]);
            given[i] = Lag(d, fs[i]);
            err[i] = Wrap(given[i] - wantedDeg[i]);
            rat[i] = 10 * Math.Log10(s[2, 0].Magnitude * s[2, 0].Magnitude / (s[1, 0].Magnitude * s[1, 0].Magnitude) / d.PowerRatio);
            iso[i] = 20 * Math.Log10(Math.Max(s[2, 1].Magnitude, 1e-12));
            match[i] = 20 * Math.Log10(Math.Max(s[0, 0].Magnitude, 1e-12));
        }
        return new SplitterFit(d, fs, wantedDeg, given, err, rat, iso, match);
    }

    /// <summary>Peaking lag behind the main, degrees.</summary>
    public static double Lag(SplitterDesign d, double f)
    {
        var (m, p) = Transfer(d, f);
        return Wrap((m.Phase - p.Phase) * 180 / Math.PI);
    }

    /// <summary>The problem driven through the splitter: each device's EMF follows its output's transfer relative to the
    /// centre, and the peaking lag at the centre is the splitter's (a constant: the frequency dependence is in the feed).
    /// With <paramref name="loaded"/> the gates' reflections load the splitter (its outputs' match and isolation), as they do
    /// in the circuit; without it each gate sees a matched source, the splitter's transfer alone.</summary>
    public static DohertyProblem Apply(DohertyProblem p, SplitterDesign d, int peaking = 1, bool loaded = true)
    {
        var (m0, p0) = Transfer(d, d.Centre);
        var devs = p.Devices.ToArray();
        var drives = p.Drives.ToArray();
        for (int k = 0; k < devs.Length; k++)
        {
            if (devs[k] is not Level1Device dv) continue;
            bool pk = k == peaking;
            Complex Feed(double f)
            {
                var (m, q) = Transfer(d, f);
                // relative to the centre, with the centre's lag removed: the drive law carries it as a constant
                return pk ? q / p0 : m / m0;
            }
            devs[k] = dv with { Input = dv.Input with { Feed = Feed } };
        }
        drives[peaking] = drives[peaking] with { PhaseDeg = Lag(d, d.Centre), PhaseScales = false, PhaseSlopeDeg = 0 };
        if (!loaded || devs.Length != 2) return p with { Devices = devs, Drives = drives };
        // the gates load it (DOH-12c): the outputs' reflection and the isolation between them, each port through its ideal
        // transformer to the gate's source resistance (power waves, so S carries over unchanged)
        int main = 1 - peaking;
        Complex[,] Reflection(double f)
        {
            var s = S(d, f);
            var r = new Complex[2, 2];
            r[main, main] = s[1, 1]; r[main, peaking] = s[1, 2];
            r[peaking, main] = s[2, 1]; r[peaking, peaking] = s[2, 2];
            return r;
        }
        return p with { Devices = devs, Drives = drives, SourceReflection = Reflection };
    }

    /// <summary>The waves reaching the two devices when their inputs reflect <paramref name="gMain"/> and
    /// <paramref name="gPeak"/>: the error in ratio (dB) and lag (degrees) the loading makes, and the loop gain through
    /// the splitter's isolation (Γm·S23·Γp·S32, dB), which joins the stability loop (§7.5).</summary>
    public static (double RatioDb, double LagDeg, double LoopDb) Loaded(SplitterDesign d, double f, Complex gMain, Complex gPeak)
    {
        var s = S(d, f);
        // b_o = S_o1 + S_oo·Γ·b_o  →  (I − S_oo Γ) b_o = S_o1
        Complex a11 = 1 - s[1, 1] * gMain, a12 = -s[1, 2] * gPeak, a21 = -s[2, 1] * gMain, a22 = 1 - s[2, 2] * gPeak;
        var det = a11 * a22 - a12 * a21;
        var bm = (s[1, 0] * a22 - a12 * s[2, 0]) / det;
        var bp = (a11 * s[2, 0] - a21 * s[1, 0]) / det;
        var r0 = s[2, 0] / s[1, 0];
        var r = bp / bm;
        var loop = gMain * s[1, 2] * gPeak * s[2, 1];
        return (20 * Math.Log10(r.Magnitude / r0.Magnitude), Wrap((r0.Phase - r.Phase) * 180 / Math.PI), 20 * Math.Log10(Math.Max(loop.Magnitude, 1e-15)));
    }

    private static double Wrap(double deg) => Math.IEEERemainder(deg, 360);

    /// <summary>A small nodal circuit of ideal lines and resistors; <see cref="Ports"/> gives its S-matrix.</summary>
    private sealed class Nodal(int nodes)
    {
        private readonly Complex[,] _y = new Complex[nodes, nodes];

        public void Line(int a, int b, double z, double deg)
        {
            double t = deg * Math.PI / 180;
            if (Math.Abs(Math.Sin(t)) < 1e-9) t += 1e-7;
            var y11 = new Complex(0, -1 / (z * Math.Tan(t)));
            var y12 = new Complex(0, 1 / (z * Math.Sin(t)));
            _y[a, a] += y11; _y[b, b] += y11; _y[a, b] += y12; _y[b, a] += y12;
        }

        public void Resistor(int a, int b, double r) => Admittance(a, b, 1 / r);

        /// <summary>Between two nodes, or to ground where <paramref name="b"/> is −1.</summary>
        public void Admittance(int a, int b, Complex g)
        {
            _y[a, a] += g;
            if (b < 0) return;
            _y[b, b] += g; _y[a, b] -= g; _y[b, a] -= g;
        }

        public void Load(int a, double r) => _y[a, a] += 1 / r;

        public Complex[,] Ports(int[] ports, double[] r)
        {
            int n = _y.GetLength(0), m = ports.Length;
            var s = new Complex[m, m];
            var y = (Complex[,])_y.Clone();
            for (int i = 0; i < m; i++) y[ports[i], ports[i]] += 1 / r[i];
            for (int i = 0; i < n; i++)
            {
                bool empty = true;
                for (int j = 0; j < n && empty; j++) empty = y[i, j] == Complex.Zero;
                if (empty) y[i, i] = 1;          // a node the circuit does not use
            }
            var lu = new ComplexLu(y);
            for (int j = 0; j < m; j++)
            {
                var rhs = new Complex[n];
                rhs[ports[j]] = 2 / Math.Sqrt(r[j]);     // a unit wave incident from r
                var v = lu.Solve(rhs);
                for (int i = 0; i < m; i++) s[i, j] = v[ports[i]] / Math.Sqrt(r[i]) - (i == j ? 1 : 0);
            }
            return s;
        }
    }
}

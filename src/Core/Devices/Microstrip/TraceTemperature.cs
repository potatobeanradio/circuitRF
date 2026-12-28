using System.Numerics;
using CircuitRF.WBond;

namespace CircuitRF.Core.Devices.Microstrip;

// brief DOH-9 R-doh9-1 — how hot a microstrip trace runs, in closed form.
//
// HEAT, per length, at one place along the line, time-averaged (a trace's thermal time constant is milliseconds):
//   q' = I_dc²·R'_dc(T) + Σ_f ½|I_f|²·R'_ac(f, T) + ½·Σ_f ½|V_f|²·G'_d(f)
// R'_dc = 1/(σ(T)·W·T). R'_ac is the STRIP's share of the incremental-inductance rule: R_s·K_r/η₀ times how fast the
// air line's Z₀ rises as the strip's own surfaces recede (its edges and both faces; the ground plane's recession is its loss,
// not the trace's), never below R'_dc. G'_d = 2α_d/Z₀ is the dielectric's shunt conductance; that heat is made in the board
// under the strip, about evenly through its height, which warms the strip half as much as the same heat at the strip would:
// the factor ½ in front.
//
// CONDUCTION to the baseplate under the board: a strip on a board whose top is insulated and whose bottom is held at the
// baseplate's temperature is the same field problem as a microstrip on a substrate of unbounded permittivity (no field in
// the air), so the conductance per length is G'_th = k·C'/(ε₀ε_r) for ε_r → ∞, from the same microstrip closed forms
// the line's impedance comes from. That is the heat spreading under the trace. Heat along the trace, and into the air, are
// not counted: both only cool it, so the answer errs hot.
//
// OVER AN OPENING in the plane the closed forms do not hold, and the line is one solved as a field: its resistance, its
// dielectric loss and its waves are the solve's, and so is the conductance, from the same cross-section with a board of
// near-unbounded permittivity. The opening's edges, and a plane under it, are then what is held at the baseplate's temperature.
// The solved resistance has the grounds' share in it, which errs hot too.
//
// A BEND is its mean path as one line, its heat at each place scaled by what its corner adds or takes away (BendTemperature.cs).
//
// σ(T) follows copper's table (WireMaterials.Copper), scaled to the line's own 20 °C conductivity, and the temperature is
// solved with it: T = T_base + q'(T)/G'_th, from below, so the answer is the lowest steady state. Past the table's top there
// is none (runaway) and the temperature is NaN.

/// <summary>The board under a trace, as heat sees it.</summary>
/// <param name="KWPerMK">The board's thermal conductivity, W/(m·K).</param>
/// <param name="BaseC">The baseplate's temperature under the board, °C.</param>
public sealed record TraceThermal(double KWPerMK, double BaseC);

/// <summary>One uniform piece of a trace, in order from pin 1.</summary>
public readonly record struct TraceSection(double WidthM, double LengthM);

/// <summary>A trace: its substrate, its pieces and its board.</summary>
/// <param name="HeightM">Board height between the strip and the ground plane, m.</param>
/// <param name="ThicknessM">Strip thickness, m.</param>
/// <param name="SigmaSPerM">The strip's conductivity at 20 °C, S/m.</param>
/// <param name="RoughnessM">RMS surface roughness, m (0 = smooth).</param>
/// <param name="Fields">The line's solved fields, where the plane under it is cut; null where the closed forms hold.</param>
/// <param name="Bend">What the corner adds, where the trace is a bend along its mean path; null for a line.</param>
public sealed record TraceLine(double HeightM, double ThicknessM, double EpsR, double SigmaSPerM, double TanD, double RoughnessM,
                               IReadOnlyList<TraceSection> Sections, TraceThermal Thermal, Lazy<ILineFields>? Fields = null, TraceBend? Bend = null)
{
    public double LengthM => Sections.Sum(s => s.LengthM);
}

/// <summary>What one trace carries: its DC current, and at each non-DC frequency the voltage and current at pin 1 (peak phasors,
/// current flowing into the line).</summary>
public sealed record TraceDrive(double DcA, IReadOnlyList<double> FrequenciesHz, IReadOnlyList<Complex> V1, IReadOnlyList<Complex> I1)
{
    public static TraceDrive Dc(double a) => new(a, [], [], []);
}

/// <summary>A trace's hottest place.</summary>
/// <param name="PeakC">Its temperature, °C; NaN when no steady state exists (runaway).</param>
/// <param name="AtM">Where it is, metres from pin 1.</param>
/// <param name="HeatWPerM">The heat per length there, W/m, at that temperature (at the last state tried, for a runaway).</param>
public sealed record TraceTemperatureResult(double PeakC, double AtM, double HeatWPerM)
{
    public bool Solved => double.IsFinite(PeakC);

    /// <summary>How many equal steps' ends <see cref="AlongC"/> holds, pin 1 to pin 2.</summary>
    public const int Places = 33;

    /// <summary>The temperature at <see cref="Places"/> equally spaced places from pin 1 to the far end, °C (a coupled line's hottest strip); NaN
    /// where there is no steady one.</summary>
    public double[] AlongC { get; init; } = [];

    /// <summary>The samples a solve took, in order along the line, read at the equal places.</summary>
    internal static double[] Equal(List<(double Z, double T)> samples, double length)
    {
        var t = new double[Places];
        for (int k = 0, j = 0; k < Places; k++)
        {
            double z = length * k / (Places - 1);
            while (j + 2 < samples.Count && samples[j + 1].Z < z) j++;
            var (a, b) = (samples[j], samples[Math.Min(j + 1, samples.Count - 1)]);
            t[k] = b.Z > a.Z ? a.T + (b.T - a.T) * Math.Clamp((z - a.Z) / (b.Z - a.Z), 0, 1) : b.T;
        }
        return t;
    }
}

/// <summary>A line part that reports how hot its trace runs (<c>TraceTemp</c>).</summary>
public interface ITraceHeated
{
    /// <summary>The trace, or null when the part states no board conductivity (<c>Kth</c>): then it reports nothing.</summary>
    TraceLine? Trace { get; }

    /// <summary>The current into pin 1 at <paramref name="freqHz"/> (0 for DC), as this part's own stamp relates it to its two pin
    /// voltages.</summary>
    Complex PinCurrent(double freqHz, Complex v1, Complex v2);

    /// <summary>The unknown of the last stamp that holds a current through the part, or −1 when it has none. A bend is a few picohenries,
    /// so its two pin voltages are nearly equal and its current is read here instead.</summary>
    int CurrentRow => -1;

    /// <summary>The current into pin 1 at <paramref name="freqHz"/>, from pin 2's voltage and the value at <see cref="CurrentRow"/>.</summary>
    Complex PinCurrentFromRow(double freqHz, Complex v2, Complex row) => row;
}

/// <summary>Strips side by side over one board (a coupled line): each its own trace, all of one length.</summary>
/// <param name="Strips">Each strip, as one section of its width over the line's length.</param>
/// <param name="CentresM">Each strip's centre across the board, m.</param>
public sealed record CoupledTrace(IReadOnlyList<TraceLine> Strips, IReadOnlyList<double> CentresM)
{
    public double LengthM => Strips[0].LengthM;
}

/// <summary>What a coupled line carries: each strip's DC current, and at each non-DC frequency every near and far pin's voltage
/// (peak phasors, strips in order).</summary>
public sealed record CoupledTraceDrive(IReadOnlyList<double> DcA, IReadOnlyList<double> FrequenciesHz,
                                       IReadOnlyList<Complex[]> Near, IReadOnlyList<Complex[]> Far);

/// <summary>A coupled line part that reports how hot its strips run (<c>TraceTemp</c>): the hottest strip.</summary>
public interface ICoupledTraceHeated
{
    /// <summary>The strips, or null when the part states no board conductivity (<c>Kth</c>).</summary>
    CoupledTrace? Coupled { get; }

    /// <summary>Each strip's near pin and far pin, as indices into the part's nodes.</summary>
    IReadOnlyList<(int Near, int Far)> StripPins { get; }

    /// <summary>The currents into the near pins at <paramref name="freqHz"/> (0 for DC), as the part's own stamp relates them to
    /// every pin's voltage.</summary>
    Complex[] PinCurrents(double freqHz, IReadOnlyList<Complex> near, IReadOnlyList<Complex> far);

    /// <summary>The admittance blocks of a piece of the line <paramref name="lengthM"/> long at <paramref name="freqHz"/> &gt; 0:
    /// near pins to near pins (<c>Self</c>, also far to far) and near to far (<c>Cross</c>).</summary>
    (Complex[,] Self, Complex[,] Cross) Blocks(double freqHz, double lengthM);
}

public static class TraceTemperature
{
    /// <summary>The impedance of free space, Ω.</summary>
    private const double Eta0 = MicrostripLoss.Mu0 * MicrostripLoss.SpeedOfLight;

    /// <summary>The permittivity the conduction analogue is evaluated at: large enough that the air's share is gone.</summary>
    private const double ConductionEpsR = 1e4;

    /// <summary>The share of the dielectric's heat that reaches the strip (heat made evenly through the board's height).</summary>
    public const double DielectricShare = 0.5;

    /// <summary>A reporter nobody drains: the closed forms are evaluated here outside the ranges a line part warns about, and
    /// in parallel.</summary>
    private static MicrostripValidityReporter Quiet => new("");

    /// <summary>The conductance per length from the strip to the baseplate, W/(m·K).</summary>
    public static double ThermalConductancePerM(double wM, double hM, double tM, double kWPerMK)
    {
        // The line's capacitance with the field all in the board, at the width the board sees. Not √εeff/Z0 of the finished
        // line: its εeff carries the side walls' share through air, and no heat leaves that way here.
        HammerstadJensen.ThicknessCorrectedWidths(wM / hM, tM / hM, ConductionEpsR, out _, out double uR);
        return kWPerMK * Eta0 * HammerstadJensen.StaticEeff(uR, ConductionEpsR) / (HammerstadJensen.StaticZ0Air(uR) * ConductionEpsR);
    }

    /// <summary>The strip's DC resistance per length at conductivity <paramref name="sigma"/>, Ω/m.</summary>
    public static double DcResistancePerM(double wM, double tM, double sigma) => 1.0 / (sigma * wM * tM);

    /// <summary>How fast the air line's Z₀ rises as the strip's surfaces recede (Ω/m): the strip's geometric factor in the
    /// incremental-inductance rule.</summary>
    public static double StripRecessionFactor(double wM, double hM, double tM)
    {
        double n = 1e-4 * Math.Min(Math.Min(wM, hM), tM > 0 ? tM : wM);
        return (Z0Air(wM - 2 * n, hM + n, Math.Max(0, tM - 2 * n)) - Z0Air(wM + 2 * n, hM - n, tM + 2 * n)) / (2 * n);
    }

    private static double Z0Air(double wM, double hM, double tM)
    {
        HammerstadJensen.ThicknessCorrectedWidths(wM / hM, tM / hM, 1.0, out double u1, out _);
        return HammerstadJensen.StaticZ0Air(u1);
    }

    /// <summary>The strip's resistance per length at <paramref name="freqHz"/> (&gt; 0) and conductivity <paramref name="sigma"/>,
    /// Ω/m, given its <see cref="StripRecessionFactor"/>: never below its DC resistance.</summary>
    public static double AcResistancePerM(double freqHz, double wM, double tM, double sigma, double roughnessM, double recession)
    {
        double rs = MicrostripLoss.SurfaceResistance(freqHz, sigma);
        double kr = MicrostripLoss.RoughnessFactor(roughnessM, MicrostripLoss.SkinDepth(freqHz, sigma));
        return Math.Max(rs * kr * recession / Eta0, DcResistancePerM(wM, tM, sigma));
    }

    /// <summary>The dielectric's shunt conductance per length at <paramref name="freqHz"/>, S/m (static Z₀ and ε_eff).</summary>
    public static double DielectricConductancePerM(double freqHz, double wM, double hM, double tM, double epsR, double tanD)
    {
        if (tanD <= 0 || epsR <= 1) return 0;
        var (z0, eeff) = HammerstadJensen.Compute(wM, hM, tM, epsR, Quiet);
        return 2 * MicrostripLoss.DielectricLossNpPerM(freqHz, epsR, eeff, tanD) / z0;
    }

    /// <summary>The line's static Z₀ at width <paramref name="wM"/>, Ω — what a current alone implies for the voltage on a matched
    /// line.</summary>
    public static double StaticZ0(double wM, double hM, double tM, double epsR) => HammerstadJensen.Compute(wM, hM, tM, epsR, Quiet).Z0;

    /// <summary>The strip's conductivity at <paramref name="tempC"/>: copper's σ(T), scaled to <paramref name="sigma20"/>.</summary>
    public static double SigmaAt(double sigma20, double tempC)
        => sigma20 * WireMaterials.Copper.SigmaAt(tempC) / WireMaterials.Copper.SigmaAt(20.0);

    /// <summary>The hottest a steady state may be, °C: copper's table ends there.</summary>
    public static double MaxC => WireMaterials.Copper.ConductivityRangeC?.MaxC ?? 1000.0;

    /// <summary>
    /// One place on a trace of width <paramref name="wM"/>: <paramref name="dcA"/>, and at each of <paramref name="freqsHz"/> the peak
    /// current and voltage there. Returns the temperature (NaN past runaway) and the heat per length.
    /// </summary>
    public static (double TempC, double HeatWPerM) AtPlace(TraceLine line, double wM, double dcA, IReadOnlyList<double> freqsHz,
                                                           IReadOnlyList<double> peakA, IReadOnlyList<double> peakV)
    {
        var p = new Place(line, wM, freqsHz);
        return p.Solve(dcA, peakA, peakV);
    }

    /// <summary>A trace's hottest place, from what pin 1 carries: the voltage and current are taken along each section at every
    /// frequency, and the temperature solved at each sample.</summary>
    public static TraceTemperatureResult Solve(TraceLine line, TraceDrive drive)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(drive);
        int nf = drive.FrequenciesHz.Count;
        var v = drive.V1.ToArray();
        var i = drive.I1.ToArray();
        var peakA = new double[nf];
        var peakV = new double[nf];
        TraceTemperatureResult? best = null;
        var along = new List<(double, double)>();
        double z0Start = 0;
        foreach (var sec in line.Sections)
        {
            var place = new Place(line, sec.WidthM, drive.FrequenciesHz);
            var zc = new double[nf];
            var gamma = new Complex[nf];
            double betaMax = 0;
            for (int f = 0; f < nf; f++)
            {
                if (line.Fields is { } fields)
                {
                    var m = fields.Value.At(drive.FrequenciesHz[f]).Odd;
                    (zc[f], gamma[f]) = (m.Z0, m.Gamma);
                }
                else (zc[f], gamma[f]) = MicrostripLineModel.Propagation(drive.FrequenciesHz[f], sec.WidthM, line.HeightM, line.ThicknessM,
                    line.EpsR, line.SigmaSPerM, line.TanD, line.RoughnessM, Quiet);
                betaMax = Math.Max(betaMax, gamma[f].Imaginary);
            }
            // samples: both ends, and at least 32 per wavelength of the highest frequency, so a standing wave's peak is not missed
            int n = Math.Max(2, (int)Math.Ceiling(sec.LengthM * betaMax / (2 * Math.PI) * 32)) + 1;
            if (line.Sections.Count == 1) n = Math.Max(n, 33);
            for (int s = 0; s < n; s++)
            {
                double z = sec.LengthM * s / (n - 1), at = line.Bend?.PlaceOf(z) ?? z;
                for (int f = 0; f < nf; f++)
                {
                    var (vz, iz) = Along(v[f], i[f], zc[f], gamma[f], at);
                    peakA[f] = iz.Magnitude;
                    peakV[f] = vz.Magnitude;
                }
                double bend = line.Bend?.Shape(z) ?? 0;   // a bend is one section
                var (t, q) = place.Solve(drive.DcA, peakA, peakV, bend * (line.Bend?.DcExcess ?? 0), bend * (line.Bend?.RfExcess ?? 0));
                along.Add((z0Start + z, t));
                if (best is null || Hotter(t, q, best))
                    best = new TraceTemperatureResult(t, z0Start + at, q);
            }
            for (int f = 0; f < nf; f++) (v[f], i[f]) = Along(v[f], i[f], zc[f], gamma[f], sec.LengthM);
            z0Start += sec.LengthM;
        }
        return best is null ? new TraceTemperatureResult(line.Thermal.BaseC, 0, 0) : best with { AlongC = TraceTemperatureResult.Equal(along, z0Start) };

        static bool Hotter(double t, double q, TraceTemperatureResult b)
            => double.IsNaN(t) ? b.Solved || q > b.HeatWPerM : b.Solved && t > b.PeakC;
    }

    /// <summary>
    /// A coupled line's hottest place: each strip's voltage and current along the line at every frequency, from all its pins'
    /// voltages, and the strips' temperatures solved together at each sample. Each strip is warmed by its own heat through its
    /// own conductance and, to first order, by its neighbours' heat: a line source on an insulated surface over a plane held at
    /// the baseplate's temperature, ΔT = q'·ln(√(d² + 4h²)/d)/(πk) at centre spacing d, never more than a strip's own.
    /// </summary>
    public static TraceTemperatureResult SolveCoupled(ICoupledTraceHeated part, CoupledTraceDrive drive)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(drive);
        var trace = part.Coupled ?? throw new ArgumentException("The part has no coupled trace.", nameof(part));
        int n = trace.Strips.Count, nf = drive.FrequenciesHz.Count;
        double len = trace.LengthM;
        var first = trace.Strips[0];
        var places = trace.Strips.Select(s => new Place(s, s.Sections[0].WidthM, drive.FrequenciesHz)).ToArray();
        var r = new double[n, n];
        if (first.Fields is { } solved)
        {
            // Both strips warm, and one warm with the other cold by as much: their mean is a strip's own, half their difference its neighbour's
            var (even, odd) = solved.Value.HeatShape;
            double k = first.Thermal.KWPerMK, own = (1 / even + 1 / odd) / (2 * k), other = (1 / even - 1 / odd) / (2 * k);
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) r[i, j] = i == j ? own : other;
        }
        else for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double self = 1 / places[i].Gth;
                if (i == j) { r[i, j] = self; continue; }
                double d = Math.Abs(trace.CentresM[i] - trace.CentresM[j]), h = first.HeightM;
                double mutual = Math.Log(Math.Sqrt(d * d + 4 * h * h) / d) / (Math.PI * first.Thermal.KWPerMK);
                r[i, j] = Math.Min(mutual, Math.Min(self, 1 / places[j].Gth));
            }

        double fMax = drive.FrequenciesHz.DefaultIfEmpty(0).Max();
        int samples = Math.Max(33, (int)Math.Ceiling(len * fMax * Math.Sqrt(first.EpsR) / MicrostripLoss.SpeedOfLight * 32) + 1);
        var peakA = new double[n][];
        var peakV = new double[n][];
        for (int k = 0; k < n; k++) { peakA[k] = new double[nf]; peakV[k] = new double[nf]; }
        var dc = Enumerable.Range(0, n).Select(k => k < drive.DcA.Count ? Math.Abs(drive.DcA[k]) : 0.0).ToArray();
        TraceTemperatureResult? best = null;
        var along = new List<(double, double)>();
        for (int s = 0; s < samples; s++)
        {
            double z = len * s / (samples - 1);
            for (int f = 0; f < nf; f++)
            {
                var (v, i) = CoupledAt(part, drive.FrequenciesHz[f], drive.Near[f], drive.Far[f], z, len);
                for (int k = 0; k < n; k++) { peakA[k][f] = i[k].Magnitude; peakV[k][f] = v[k].Magnitude; }
            }
            var (t, q, hot) = SolveStrips(places, r, first.Thermal.BaseC, dc, peakA, peakV);
            along.Add((z, t[hot]));
            if (best is null || (double.IsNaN(t[hot]) ? best.Solved || q[hot] > best.HeatWPerM : best.Solved && t[hot] > best.PeakC))
                best = new TraceTemperatureResult(t[hot], z, q[hot]);
        }
        return best is null ? new TraceTemperatureResult(first.Thermal.BaseC, 0, 0) : best with { AlongC = TraceTemperatureResult.Equal(along, len) };
    }

    /// <summary>Each strip's voltage and current (flowing away from the near pins) at <paramref name="z"/>.</summary>
    private static (Complex[] V, Complex[] I) CoupledAt(ICoupledTraceHeated part, double f, Complex[] v0, Complex[] vl, double z, double len)
    {
        int n = v0.Length;
        if (z <= 0) return ((Complex[])v0.Clone(), part.PinCurrents(f, v0, vl));
        if (z >= len)
        {
            var (s, c) = part.Blocks(f, len);
            var i = new Complex[n];
            for (int a = 0; a < n; a++)
                for (int b = 0; b < n; b++) i[a] -= c[b, a] * v0[b] + s[a, b] * vl[b];
            return ((Complex[])vl.Clone(), i);
        }
        // the voltage at z: no current leaves the line there, so (S₁ + S₂)·V_z = −(C₁·V₀ + C₂·V_L)
        var (s1, c1) = part.Blocks(f, z);
        var (s2, c2) = part.Blocks(f, len - z);
        var m = new Complex[n, n];
        var rhs = new Complex[n];
        for (int a = 0; a < n; a++)
        {
            for (int b = 0; b < n; b++)
            {
                m[a, b] = s1[a, b] + s2[a, b];
                rhs[a] -= c1[b, a] * v0[b] + c2[a, b] * vl[b];
            }
        }
        var vz = SolveSmall(m, rhs);
        var iz = new Complex[n];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++) iz[a] += s2[a, b] * vz[b] + c2[a, b] * vl[b];
        return (vz, iz);
    }

    /// <summary>Gaussian elimination with partial pivoting on a small dense system.</summary>
    private static Complex[] SolveSmall(Complex[,] a, Complex[] b)
    {
        int n = b.Length;
        a = (Complex[,])a.Clone();
        b = (Complex[])b.Clone();
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (a[r, c].Magnitude > a[p, c].Magnitude) p = r;
            if (p != c)
            {
                for (int k = 0; k < n; k++) (a[c, k], a[p, k]) = (a[p, k], a[c, k]);
                (b[c], b[p]) = (b[p], b[c]);
            }
            for (int r = c + 1; r < n; r++)
            {
                if (a[c, c] == Complex.Zero) continue;
                Complex m = a[r, c] / a[c, c];
                for (int k = c; k < n; k++) a[r, k] -= m * a[c, k];
                b[r] -= m * b[c];
            }
        }
        var x = new Complex[n];
        for (int r = n - 1; r >= 0; r--)
        {
            Complex sum = b[r];
            for (int k = r + 1; k < n; k++) sum -= a[r, k] * x[k];
            x[r] = a[r, r] == Complex.Zero ? Complex.Zero : sum / a[r, r];
        }
        return x;
    }

    /// <summary>The strips' temperatures at one place, T = T_base + R·q'(T), from the baseplate up (the lowest root); the hottest
    /// strip's index. NaN past runaway.</summary>
    private static (double[] T, double[] Q, int Hot) SolveStrips(Place[] places, double[,] r, double tb, double[] dc,
                                                                 double[][] peakA, double[][] peakV)
    {
        int n = places.Length;
        var t = Enumerable.Repeat(tb, n).ToArray();
        var q = new double[n];
        for (int it = 0; it < 100_000; it++)
        {
            for (int k = 0; k < n; k++) q[k] = places[k].Heat(t[k], dc[k], peakA[k], peakV[k]);
            double change = 0;
            bool runaway = false;
            var next = new double[n];
            for (int i = 0; i < n; i++)
            {
                next[i] = tb;
                for (int j = 0; j < n; j++) next[i] += r[i, j] * q[j];
                if (!(next[i] <= MaxC)) runaway = true;
                change = Math.Max(change, Math.Abs(next[i] - t[i]) / (1 + Math.Abs(next[i])));
            }
            int hot = 0;
            for (int k = 1; k < n; k++) if (next[k] > next[hot]) hot = k;
            if (runaway) return (Enumerable.Repeat(double.NaN, n).ToArray(), q, hot);
            t = next;
            if (change <= 1e-7)
            {
                for (int k = 0; k < n; k++) q[k] = places[k].Heat(t[k], dc[k], peakA[k], peakV[k]);
                return (t, q, hot);
            }
        }
        return (Enumerable.Repeat(double.NaN, n).ToArray(), q, 0);
    }

    private static (Complex V, Complex I) Along(Complex v0, Complex i0, double z0, Complex gamma, double z)
    {
        Complex ch = Complex.Cosh(gamma * z), sh = Complex.Sinh(gamma * z);
        return (v0 * ch - z0 * i0 * sh, i0 * ch - v0 / z0 * sh);
    }

    /// <summary>One width's constants, and the temperature solve at one place.</summary>
    private sealed class Place
    {
        private readonly TraceLine _line;
        private readonly double _w, _gth, _recession;
        private readonly IReadOnlyList<double> _freqs;
        private readonly double[] _gd;
        private readonly double[]? _solvedR;   // the solved resistance at 20 °C, Ω/m

        public Place(TraceLine line, double wM, IReadOnlyList<double> freqsHz)
        {
            _line = line;
            _w = wM;
            _freqs = freqsHz;
            if (line.Fields is { } fields)
            {
                var (even, odd) = fields.Value.HeatShape;
                _gth = line.Thermal.KWPerMK * 2 / (1 / even + 1 / odd);
                (_gd, _solvedR) = (new double[freqsHz.Count], new double[freqsHz.Count]);
                for (int f = 0; f < freqsHz.Count; f++)
                {
                    if (!(freqsHz[f] > 0)) continue;
                    var (e, o) = fields.Value.At(freqsHz[f]);   // one strip has one mode twice
                    _gd[f] = (e.Gamma.Real - e.ConductorNpPerM) / e.Z0 + (o.Gamma.Real - o.ConductorNpPerM) / o.Z0;
                    _solvedR[f] = e.ConductorNpPerM * e.Z0 + o.ConductorNpPerM * o.Z0;
                }
                return;
            }
            _gth = ThermalConductancePerM(wM, line.HeightM, line.ThicknessM, line.Thermal.KWPerMK);
            _recession = StripRecessionFactor(wM, line.HeightM, line.ThicknessM);
            _gd = [.. freqsHz.Select(f => f > 0 ? DielectricConductancePerM(f, wM, line.HeightM, line.ThicknessM, line.EpsR, line.TanD) : 0)];
        }

        public double Gth => _gth;

        /// <summary>The heat per length. In a bend the part of each resistance the strip has at DC counts 1 + <paramref name="dcExcess"/>
        /// times and the rest, the crowded current's, 1 + <paramref name="rfExcess"/> times (<see cref="TraceBend"/>).</summary>
        public double Heat(double tempC, double dcA, IReadOnlyList<double> peakA, IReadOnlyList<double> peakV, double dcExcess = 0, double rfExcess = 0)
        {
            double sigma = SigmaAt(_line.SigmaSPerM, tempC);
            double rDc = DcResistancePerM(_w, _line.ThicknessM, sigma);
            double q = dcA * dcA * rDc * (1 + dcExcess);
            for (int f = 0; f < _freqs.Count; f++)
            {
                if (_freqs[f] <= 0) { q += peakA[f] * peakA[f] * rDc * (1 + dcExcess); continue; }
                double r = _solvedR is { } solved
                    ? Math.Max(solved[f] * Math.Sqrt(_line.SigmaSPerM / sigma), rDc)
                    : AcResistancePerM(_freqs[f], _w, _line.ThicknessM, sigma, _line.RoughnessM, _recession);
                q += 0.5 * peakA[f] * peakA[f] * (r + dcExcess * rDc + rfExcess * (r - rDc));
                q += DielectricShare * 0.5 * peakV[f] * peakV[f] * _gd[f];
            }
            return q;
        }

        /// <summary>T = T_base + q'(T)/G'_th by fixed-point iteration from the baseplate: monotone, to the lowest root.</summary>
        public (double TempC, double HeatWPerM) Solve(double dcA, IReadOnlyList<double> peakA, IReadOnlyList<double> peakV,
                                                      double dcExcess = 0, double rfExcess = 0)
        {
            double tb = _line.Thermal.BaseC, t = tb, q = 0;
            if (!(_gth > 0) || !(_line.ThicknessM > 0)) return (double.NaN, double.NaN);
            for (int it = 0; it < 100_000; it++)
            {
                q = Heat(t, dcA, peakA, peakV, dcExcess, rfExcess);
                double next = tb + q / _gth;
                if (!(next <= MaxC)) return (double.NaN, q);
                if (Math.Abs(next - t) <= 1e-7 * (1 + Math.Abs(next))) return (next, Heat(next, dcA, peakA, peakV, dcExcess, rfExcess));
                t = next;
            }
            return (double.NaN, q);
        }
    }
}

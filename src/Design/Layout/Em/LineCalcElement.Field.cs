// The field solve of a line's cross-section, beside its model's answer (CrossSectionBemSolver). The same boxes in and the same
// readings out, so the window can set the two side by side. Synthesis finds the root of the field answer itself, starting
// from the dimensions the model's synthesis gives.
//
// The solve is quasi-static: it sees the thickness of the metal and the shape of the board exactly, and does not see the
// dispersion of a microstrip on a board thick against the wavelength, which the models do.

using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using static CircuitRF.Design.Layout.Em.TransmissionLineException;

namespace CircuitRF.Design.Layout.Em;

/// <summary>What one tolerance does to the impedance.</summary>
public sealed record LineToleranceRow(string Label, double Low, double High);

/// <summary>Which of the board's variations a cross-section has a place for. Etch and roughness are any metal's.</summary>
[Flags]
public enum LineDetailUse
{
    None = 0,
    /// <summary>A coat or a layer over an open board, a finish on its metal, and a shield over it.</summary>
    Cover = 1,
    /// <summary>A second dielectric under the first.</summary>
    LowerLayer = 2,
    /// <summary>Another dielectric between a stripline and its upper plane.</summary>
    OtherAbove = 4,
    /// <summary>An opening in the plane under the line.</summary>
    Cutout = 8,
    /// <summary>Round metal: no etch.</summary>
    Round = 16,
}

public abstract partial class LineCalcElement
{
    public virtual LineDetailUse Details => LineDetailUse.None;

    /// <summary>The line has one cross-section, which can be solved as a field.</summary>
    public virtual bool HasField => false;

    /// <summary>Two coupled lines, whose impedance is the differential one.</summary>
    public bool IsPair => Electrical.Any(b => b.Key == "Zd");

    /// <summary>The cross-section of these dimensions on a board with <paramref name="d"/>. Only where <see cref="HasField"/>.</summary>
    public LineCrossSection Section(LineCalcValues v, LineBoardDetails d) => Guard(() => SectionCore(v, d));

    /// <summary>As <see cref="Analyze"/>, from the field.</summary>
    /// <param name="draft">On the mesh for numbers that follow the mouse.</param>
    public LineCalcAnswer AnalyzeField(LineCalcValues v, LineBoardDetails d, CancellationToken ct = default, bool draft = false) => Guard(() => FieldOf(v, d, ct, draft));

    /// <summary>As <see cref="Synthesize"/>, from the field.</summary>
    public IReadOnlyDictionary<string, double> SynthesizeField(LineCalcValues v, LineBoardDetails d, string? adjust, CancellationToken ct = default) => Guard(() =>
    {
        IReadOnlyDictionary<string, double>? start = null;
        try { start = SynthesizeCore(v, adjust); }
        catch (Exception e) when (e is TransmissionLineException or ParameterRefusalException or ArgumentException) { }   // out of the model's reach is not out of the field's
        return SynthesizeFieldCore(v, adjust, x => FieldOf(x, d, ct), start);
    });

    /// <summary>The line over frequency, S-parameters included. εr and tan δ hold at the frequency in the box.</summary>
    public LineFieldSweepResult Sweep(LineCalcValues v, LineBoardDetails d, double[] frequencies, double referenceOhms, CancellationToken ct = default, bool draft = false) => Guard(() =>
        CrossSectionBemSolver.Solve(SectionCore(v, d).Problem with { LengthMeters = Math.Max(v.NotNegative("L"), 1e-6), ReferenceZ0 = referenceOhms },
            frequencies, draft ? CrossSectionBemSolver.DraftMeshSettings : null, ct: ct));

    /// <summary>The change of Z0 (a pair's differential impedance) that the rows of <see cref="ShieldRows"/> allow.</summary>
    public const double ShieldLimit = 0.01;

    /// <summary>What the shield of <paramref name="d"/> does to the impedance, and how low it could be; none for a line without one. Of the
    /// lossless line: a shield close enough to change the loss has changed the impedance long before.</summary>
    public IReadOnlyList<LineCalcReading> ShieldRows(LineCalcValues v, LineBoardDetails d, CancellationToken ct = default) => Guard<IReadOnlyList<LineCalcReading>>(() =>
    {
        if (!(d.Shield > 0) || !Details.HasFlag(LineDetailUse.Cover)) return [];
        double f = v.Positive("F"), open = Z(0), least = v.NotNegative("T") + (d.Cover == LineCover.Air ? d.Plating.Sum(l => l.ThicknessM) : d.CoverH);
        double Z(double h) => CrossSectionBemSolver.QuickImpedance(SectionCore(v, d with { Shield = h }).Problem, f, ct: ct).ZDiff;
        double Change(double h) => Z(h) / open - 1;
        // The change falls smoothly with height, near a straight line on two logarithms
        double Over(double x) => Math.Log(Math.Max(Math.Abs(Change(Math.Exp(x))), 1e-6) / ShieldLimit);

        double now = Change(d.Shield), floor = Math.Log(1.1 * Math.Max(least, 1e-6)), low = floor, high = Math.Log(d.Shield);
        double atLow = Over(low), atHigh = Math.Log(Math.Max(Math.Abs(now), 1e-6) / ShieldLimit);
        for (int i = 0; i < 12 && atHigh > 0; i++) atHigh = Over(high += Math.Log(2));
        double lowest = atLow <= 0 ? low : double.NaN;
        for (int i = 0; i < 12 && double.IsNaN(lowest) && atHigh <= 0; i++)
        {
            double x = Math.Clamp(low + (high - low) * atLow / (atLow - atHigh), low + 0.1 * (high - low), high - 0.1 * (high - low)), at = Over(x);
            if (at > 0) (low, atLow) = (x, at); else (high, atHigh) = (x, at);
            if (Math.Abs(at) < 0.01 || high - low < 0.005) lowest = x;
        }
        string z = IsPair ? "2·Zo" : "Z0";
        return [new($"Shield changes {z} by", now, LineCalcQuantity.Percent), new("Shield height for a 1 % change", Math.Exp(lowest), LineCalcQuantity.Length)];
    });

    /// <summary>The line and a second one like it, <paramref name="centres"/> apart, over frequency: near- and far-end crosstalk as S-parameter
    /// magnitudes, a pair's differential to differential.</summary>
    public (double[] Near, double[] Far) NeighbourCrosstalk(LineCalcValues v, LineBoardDetails d, double centres, double[] frequencies, double referenceOhms,
        CancellationToken ct = default, bool draft = false)
    {
        var s = Sweep(v, d with { Neighbour = centres }, frequencies, referenceOhms, ct, draft).SingleEndedSnp;
        bool pair = IsPair;
        // Ports 2i and 2i + 1 are strip i's ends; the second line's strips are the images of the first's
        double From(NumFlat.Mat<System.Numerics.Complex> m, int end) => (pair ? 0.5 * (m[4 + end, 0] - m[4 + end, 2] - m[6 + end, 0] + m[6 + end, 2]) : m[2 + end, 0]).Magnitude;
        return ([.. frequencies.Select((_, i) => From(s[i], 0))], [.. frequencies.Select((_, i) => From(s[i], 1))]);
    }

    /// <summary>From the line's centre to where another could begin: its outer strip's edge, or its coplanar gap's.</summary>
    public double HalfSpan(LineCalcValues v, LineBoardDetails d) => Guard(() =>
        SectionCore(v, d with { Neighbour = 0 }).Problem.SignalConductors.Max(c => c.Outline.Max(p => Math.Abs(p.X)))) + (Physical.Any(b => b.Key == "G") ? v.Or("G", 0) : 0);

    /// <summary>How far a second line is when nobody says: three heights of the board between the two, rounded.</summary>
    public double UsualCentres(LineCalcValues v, LineBoardDetails d)
    {
        double height = new[] { "H", "Hb" }.Select(k => v.Or(k, 0)).Max();
        return double.Parse((2 * HalfSpan(v, d) + 3 * height).ToString("G3", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <summary>The impedance of <paramref name="key"/> (Z0, or Zd for a pair) as each tolerance takes it, one at a time, then all of
    /// them at once as root-sum-square and as the worst case.</summary>
    /// <param name="height">Of every dielectric height, as a fraction; <paramref name="er"/> of εr likewise.</param>
    /// <param name="width">Of every strip width, in metres; the gaps give up what the strips gain.</param>
    public IReadOnlyList<LineToleranceRow> Tolerance(LineCalcValues v, string key, double height, double er, double width,
        Func<LineCalcValues, LineCalcAnswer> analyze) => Guard(() =>
    {
        double nominal = analyze(v).Electrical[key];
        List<LineToleranceRow> rows = [];
        void Row(string label, Func<string, double, int, double> change)
        {
            double Z(int sign) => analyze(new(v.Keys.ToDictionary(k => k, k => change(k, v[k], sign)))).Electrical[key];
            double a = Z(-1), b = Z(1);
            rows.Add(new(label, Math.Min(a, b), Math.Max(a, b)));
        }
        if (height > 0) Row("Heights", (k, x, sign) => k is "H" or "Ha" or "Hb" or "Hs" ? x > 0 ? x * (1 + sign * height) : x : k == "Offset" && v.Keys.Contains("H") ? x * (1 + sign * height) : x);   // under zero it is how far down one strip is beside the other
        if (er > 0) Row("εr", (k, x, sign) => k == "Er" ? Math.Max(1, x * (1 + sign * er)) : x);
        if (width > 0) Row("Width", (k, x, sign) => k switch
        {
            "W" => Math.Max(x + sign * width, 0.05 * x),
            // A gap has a strip on each side; one to a ground has a pour on the other, which etches alike
            "S" or "G" => Math.Max(x - sign * width, 0.05 * x),
            _ => x,
        });
        double low = Math.Sqrt(rows.Sum(r => Square(r.Low - nominal))), high = Math.Sqrt(rows.Sum(r => Square(r.High - nominal)));
        rows.Add(new("Together, RSS", nominal - low, nominal + high));
        rows.Add(new("Worst case", nominal + rows.SkipLast(1).Sum(r => r.Low - nominal), nominal + rows.SkipLast(1).Sum(r => r.High - nominal)));
        return rows;

        static double Square(double x) => x * x;
    });

    protected virtual LineCrossSection SectionCore(LineCalcValues v, LineBoardDetails d) =>
        throw Refuse("no-cross-section", "{part} is not a uniform line, so there is no cross-section to solve.", ("part", Label));

    protected virtual LineCalcAnswer FieldAnswer(LineFieldPoint p, LineCalcValues v, IReadOnlyList<string> warnings) => throw new NotSupportedException();

    protected virtual IReadOnlyDictionary<string, double> SynthesizeFieldCore(LineCalcValues v, string? adjust,
        Func<LineCalcValues, LineCalcAnswer> analyze, IReadOnlyDictionary<string, double>? start) =>
        OneDimension(v, adjust ?? "W", "Z0", analyze, start);

    protected static LineSubstrate Board(LineCalcValues v, double h) =>
        new(h, v.NotNegative("T"), v.Er(), v.NotNegative("TanD"), v.Positive("Sigma"), v.Positive("F"));

    protected LineCalcAnswer FieldOf(LineCalcValues v, LineBoardDetails d, CancellationToken ct, bool draft = false)
    {
        double f = v.Positive("F");
        var section = SectionCore(v, d);
        var problem = section.Problem;
        var point = CrossSectionBemSolver.Solve(problem, [f], draft ? CrossSectionBemSolver.DraftMeshSettings : null, ct: ct).Points[0];
        List<string> warnings = [];
        // Between two planes in one dielectric the wave is TEM at any frequency
        if (section.Bore is not null) warnings.AddRange(AnalyzeCore(v).Warnings);
        else if (problem.TopGround is null || section.HasShield)
        {
            var reporter = new MicrostripValidityReporter("Field solver");
            BroadsideCoupledPair.ReportQuasiStatic("Field solver", problem.Slabs[^1].YBottom - problem.Slabs[0].YBottom, v.Er(), f, reporter);
            warnings.AddRange(reporter.Drain().Select(m => m.Message));
        }
        var answer = FieldAnswer(point, v, warnings);
        // The same failure, short of one the solver notices
        return Electrical.Where(b => b.Quantity == LineCalcQuantity.Impedance).All(b => !answer.Electrical.TryGetValue(b.Key, out double z) || z > 0 && double.IsFinite(z))
            ? answer : throw Unsolved();
    }

    // ── synthesis on an analysis ────────────────────────────────────────────────────────────────

    private const double AcceptedMiss = 1e-3;   // in ln Z: the mesh follows the dimensions, so an answer moves in small steps

    /// <summary>The largest a search may make the box <paramref name="key"/>.</summary>
    protected virtual double Most(LineCalcValues v, string key) => double.PositiveInfinity;

    /// <summary>How much of W an offset must keep the strips' centres apart by: 1 when they are side by side, 0 when one is over the other.</summary>
    protected virtual double Clearance(LineCalcValues v) => 0;

    /// <summary><paramref name="v"/> with the box <paramref name="key"/> found so that <paramref name="target"/> comes out as asked, and
    /// the length that gives the phase.</summary>
    protected IReadOnlyDictionary<string, double> OneDimension(LineCalcValues v, string key, string target,
        Func<LineCalcValues, LineCalcAnswer> analyze, IReadOnlyDictionary<string, double>? start)
    {
        double z = v.Positive(target), least = double.MaxValue, most = 0;
        double x0 = Math.Log(start?[key] ?? Begin(v, key)), limit = Math.Log(0.98 * Most(v, key));
        x0 = Math.Min(x0, limit - 0.03);
        double floor = x0 - Math.Log(300), ceiling = Math.Min(x0 + Math.Log(300), limit);
        double Error(double x)
        {
            double got = analyze(With(v, (key, Math.Exp(x)))).Electrical[target];
            (least, most) = (Math.Min(least, got), Math.Max(most, got));
            return Math.Log(got / z);
        }

        double a = x0, ea = Error(a), best = a, miss = Math.Abs(ea);
        if (miss > 1e-6)
        {
            double b = a + 0.02, eb = Error(b), slope = (eb - ea) / 0.02;
            // Walk downhill, further each time, until the root is between two points
            for (double step = Math.Clamp(1.3 * Math.Abs(ea / slope), 0.01, 1); ea * eb > 0; step *= 2)
            {
                double towards = Math.Sign(-ea * slope);
                (a, ea) = (b, eb);
                b = Math.Clamp(b + towards * step, floor, ceiling);
                if (b == a) break;
                eb = Error(b);
                if (Math.Abs(eb) > Math.Abs(ea) + 0.05) break;
            }
            if (ea * eb > 0)
                throw Refuse("impedance-unreached", "No dimension gives {z0} Ω: this line reaches about {lo} to {hi} Ω. " +
                    "Change H, εr or the dimension that is kept.", ("z0", Digits(z)), ("lo", Digits(least)), ("hi", Digits(most)));
            (best, miss) = Math.Abs(ea) < Math.Abs(eb) ? (a, Math.Abs(ea)) : (b, Math.Abs(eb));
            for (int i = 0; i < 25 && miss > 1e-6 && Math.Abs(b - a) > 1e-7; i++)
            {
                double x = b - eb * (b - a) / (eb - ea), e = Error(x);
                if (Math.Abs(e) < miss) (best, miss) = (x, Math.Abs(e));
                if (e * eb < 0) (a, ea) = (b, eb); else ea /= 2;   // Illinois: the end that stays counts for less
                (b, eb) = (x, e);
            }
        }
        return Lengthen(v, analyze, (key, Math.Exp(best)));
    }

    /// <summary>The same for two dimensions and a pair's two modes.</summary>
    protected IReadOnlyDictionary<string, double> TwoDimensions(LineCalcValues v, string[] keys, (double Ze, double Zo) asked,
        Func<LineCalcValues, LineCalcAnswer> analyze, IReadOnlyDictionary<string, double>? start)
    {
        double w0 = start?[keys[0]] ?? Begin(v, keys[0]), g0 = start?[keys[1]] ?? Begin(v, keys[1]);
        // An offset passes through zero, so it is not searched by its logarithm
        bool offset = keys[1] == "O";
        // Of strips side by side it is what the offset leaves between them that is searched
        double clear = offset ? Clearance(v) : 0;
        if (clear > 0) g0 = Math.Max(g0 - w0, 0.05 * w0);
        double Second(double x, double y) => offset ? clear * w0 * Math.Exp(x) + Math.Max(g0 + y * w0, 0.01 * clear * w0) : g0 * Math.Exp(y);
        (double, double) Error(double x, double y)
        {
            var got = analyze(With(v, (keys[0], w0 * Math.Exp(x)), (keys[1], Second(x, y)))).Electrical;
            return (0.5 * Math.Log(got["Ze"] * got["Zo"] / (asked.Ze * asked.Zo)), Math.Log(got["Ze"] / got["Zo"] / (asked.Ze / asked.Zo)));
        }
        var (lnW, second, miss) = Broyden(Error, 0, 0, -4, 4);
        if (!(miss < AcceptedMiss))
            throw Refuse("pair-unreached", "No {a} and {b} give Ze = {ze} Ω and Zo = {zo} Ω here. Bring Ze and Zo closer together, or change the heights.",
                ("a", keys[0]), ("b", keys[1]), ("ze", Digits(asked.Ze)), ("zo", Digits(asked.Zo)));
        return Lengthen(v, analyze, (keys[0], w0 * Math.Exp(lnW)), (keys[1], Second(lnW, second)));
    }

    /// <summary>Broyden's method in two unknowns on ln √(Ze·Zo) and ln(Ze/Zo), steps halved until the error falls: an evaluation is
    /// a field solve, too slow for a nested bisection or a fresh Jacobian every step.</summary>
    protected static (double X, double Y, double Miss) Broyden(Func<double, double, (double Mean, double Ratio)> evaluate, double atX, double atY, double min, double max)
    {
        static double Size((double Mean, double Ratio) e) => Math.Abs(e.Mean) + Math.Abs(e.Ratio);

        var error = evaluate(atX, atY);
        double a = 0, b = 0, c = 0, d = 0;   // ∂mean/∂x, ∂mean/∂y, ∂ratio/∂x, ∂ratio/∂y
        bool fresh = false;
        for (int i = 0; i < 40 && Size(error) > 1e-7; i++)
        {
            if (a == 0)
            {
                const double h = 1e-3;
                var (w, g) = (evaluate(atX + h, atY), evaluate(atX, atY + h));
                (a, b) = ((w.Mean - error.Mean) / h, (g.Mean - error.Mean) / h);
                (c, d) = ((w.Ratio - error.Ratio) / h, (g.Ratio - error.Ratio) / h);
                fresh = true;
            }
            double det = a * d - b * c;
            double stepX = Math.Clamp((b * error.Ratio - d * error.Mean) / det, -1, 1), stepY = Math.Clamp((c * error.Mean - a * error.Ratio) / det, -1, 1);
            if (!double.IsFinite(stepX) || !double.IsFinite(stepY)) break;
            bool better = false;
            for (double t = 1; t > 0.03 && !better; t /= 2)
            {
                double x = Math.Clamp(atX + t * stepX, min, max), y = Math.Clamp(atY + t * stepY, min, max);
                double dx = x - atX, dy = y - atY, norm = dx * dx + dy * dy;
                if (norm == 0) break;
                var tried = evaluate(x, y);
                double missMean = (tried.Mean - error.Mean - a * dx - b * dy) / norm, missRatio = (tried.Ratio - error.Ratio - c * dx - d * dy) / norm;
                (a, b, c, d) = (a + missMean * dx, b + missMean * dy, c + missRatio * dx, d + missRatio * dy);
                if (better = Size(tried) < Size(error)) (atX, atY, error) = (x, y, tried);
            }
            if (better) { fresh = false; continue; }
            if (fresh) break;   // even a Jacobian taken here leads nowhere better
            a = 0;
        }
        return (atX, atY, Size(error));
    }

    /// <summary>Where a search starts when nothing better is known: the part's own proportion to its board.</summary>
    private double Begin(LineCalcValues v, string key)
    {
        double value = Physical.First(b => b.Key == key).Default;
        if (Substrate.FirstOrDefault(b => b.Key is "H" or "Hb") is { } height) value *= v.Positive(height.Key) / height.Default;
        return value;
    }

    private static LineCalcValues With(LineCalcValues v, params (string Key, double Value)[] boxes)
    {
        var all = v.Keys.ToDictionary(k => k, k => v[k]);
        foreach (var (key, value) in boxes) all[key] = value;
        all.TryAdd("L", 1e-2);
        return new(all);
    }

    /// <summary><paramref name="found"/>, and the length that gives the phase asked: the phase is in proportion to it.</summary>
    private static IReadOnlyDictionary<string, double> Lengthen(LineCalcValues v, Func<LineCalcValues, LineCalcAnswer> analyze, params (string Key, double Value)[] found)
    {
        const double probe = 1e-2;
        double phase = analyze(With(v, [.. found, ("L", probe)])).Electrical["Phase"];
        var all = found.ToDictionary(x => x.Key, x => x.Value);
        all["L"] = probe * v.NotNegative("Phase") / phase;
        return all;
    }
}

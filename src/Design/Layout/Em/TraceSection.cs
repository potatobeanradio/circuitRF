// What one cut of a trace was solved as, kept so it can be drawn, have its field shown, be given another width, and be opened in
// the Line Calculator. The impedance review and the right-click probe make one for each cut.

using System.Globalization;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.Layout.Em;

/// <summary>The width that brings a cut to its target, or why none is given.</summary>
/// <param name="WidthM">A round number in the layout's own unit; null when <paramref name="Text"/> says why there is none.</param>
/// <param name="Ohms">What that width solves to.</param>
public sealed record TraceWidthFix(double? WidthM, double? Ohms, string Text);

/// <summary>
/// A cut across a trace as it was solved. Metres; x runs along the cut from the middle of the trace, and rises to the right on the
/// layout, or upwards for a cut along y. Heights are from the plane under it.
/// </summary>
public sealed class TraceSection
{
    private readonly List<CrossSectionExtractor.Band> _stack;   // the stackup alone: the artwork is not kept
    private readonly double _groundM;
    private readonly CrossSectionExtractor.Band _signal;
    private readonly (double A, double B) _strip;
    private readonly (double A, double B)? _partner;
    private readonly (CrossSectionExtractor.Band Band, double A, double B)[] _grounds;
    private readonly double _reach;
    private LineCrossSection? _drawing;

    private TraceSection(List<CrossSectionExtractor.Band> stack, TraceCut cut, double metres, bool flip, int dbuPerMicron, bool ofPair)
    {
        IsApart = ofPair && cut.Partner is null;
        (double, double) Way(double a, double b) => flip ? (-b * metres, -a * metres) : (a * metres, b * metres);
        (_stack, _groundM, _signal, HasPlane) = (stack, cut.GroundM, cut.Signal, cut.Plane);
        _strip = Way(cut.Sa, cut.Sb);
        _partner = cut.Partner is { } p ? Way(p.A, p.B) : null;
        _grounds = [.. cut.Grounds.Select(g => { var (a, b) = Way(g.A, g.B); return (g.Band, a, b); })];
        _reach = cut.Reach * metres;
        (HeightBelowM, HeightAboveM) = (cut.HBelow, cut.HAbove);
        (GapLeftM, GapRightM) = flip ? (cut.GapR * metres, cut.GapL * metres) : (cut.GapL * metres, cut.GapR * metres);
        Configuration = cut.Configuration;
        ReferenceBelow = cut.LowerRef?.Layer.Name;
        ReferenceAbove = cut.UpperRef?.Layer.Name;
        Key = cut.Key;
        DbuPerMicron = dbuPerMicron;
    }

    /// <summary>The section of <paramref name="cut"/>, taken along (<paramref name="ux"/>, <paramref name="uy"/>).</summary>
    internal static TraceSection Of(TraceStack s, TraceCut cut, double ux, double uy, bool ofPair = false) =>
        new(s.Stack, cut, s.MetresPerDbu, Flips(ux, uy), s.DbuPerMicron, ofPair);

    /// <summary>The cut's own direction runs the other way from the drawing's.</summary>
    public static bool Flips(double ux, double uy) => Math.Abs(ux) > 1e-9 ? ux < 0 : uy < 0;

    /// <summary>Two strips, driven against each other.</summary>
    public bool IsPair => _partner is not null;
    /// <summary>One of a pair with its partner not beside it here, at an end or a bend. Its impedance is given as the pair's, twice its own.</summary>
    public bool IsApart { get; }
    /// <summary>What its impedance is called.</summary>
    public string Z0Name => IsPair || IsApart ? "Zdiff" : "Z0";
    public bool HasPlane { get; }
    public string Layer => _signal.Layer.Name;
    public string Configuration { get; }
    public string? ReferenceBelow { get; }
    public string? ReferenceAbove { get; }
    public double WidthM => _strip.B - _strip.A;

    internal bool PartnerIsRight => _partner is { } p && p.A >= _strip.B;

    /// <summary>Between a pair's strips.</summary>
    public double? SpacingM => _partner is { } p ? Math.Max(p.A - _strip.B, _strip.A - p.B) : null;
    public double ThicknessM => _signal.TopM - _signal.BottomM;
    public double? HeightBelowM { get; }
    public double? HeightAboveM { get; }
    public double? GapLeftM { get; }
    public double? GapRightM { get; }
    /// <summary>How long the copper cut across is, where it is a pad; null along a trace.</summary>
    public double? LengthM { get; internal set; }
    public double SigmaSm => _signal.Layer.SigmaSm > 0 ? _signal.Layer.SigmaSm : 5.8e7;

    /// <summary>Equal for two cuts with one solve between them.</summary>
    internal string Key { get; }
    private int DbuPerMicron { get; }

    internal double SignalBottomM => _signal.BottomM - _groundM;
    internal double SignalTopM => _signal.TopM - _groundM;
    internal IReadOnlyList<(CrossSectionExtractor.Band Band, double A, double B)> Grounds => _grounds;
    internal double GroundM => _groundM;
    internal string SignalName => _signal.Layer.Name;
    internal List<EmDielectricRegion> Regions => TraceCrossSection.Regions(_stack, _groundM, HasPlane);

    private double Left => Math.Min(_strip.A, _partner?.A ?? _strip.A);
    private double Right => Math.Max(_strip.B, _partner?.B ?? _strip.B);

    /// <summary>The metal, the line first, with <paramref name="grow"/> more width on every strip: evenly about one line's middle, and on a
    /// pair's outer edges, so the gap between them stays.</summary>
    private List<EmConductor> Conductors(double grow = 0)
    {
        EmConductor Rect(string name, double a, double b, CrossSectionExtractor.Band band) => new(name,
        [
            new(a, band.BottomM - _groundM), new(b, band.BottomM - _groundM), new(b, band.TopM - _groundM), new(a, band.TopM - _groundM),
        ], band.Layer.SigmaSm > 0 ? band.Layer.SigmaSm : 5.8e7);

        var list = new List<EmConductor>();
        if (_partner is { } p)
        {
            bool first = _strip.A < p.A;
            list.Add(first ? Rect("1", _strip.A - grow, _strip.B, _signal) : Rect("1", _strip.A, _strip.B + grow, _signal));
            list.Add(first ? Rect("2", p.A, p.B + grow, _signal) : Rect("2", p.A - grow, p.B, _signal));
        }
        else list.Add(Rect(_signal.Layer.Name, _strip.A - grow / 2, _strip.B + grow / 2, _signal));
        foreach (var (band, a, b) in _grounds) list.Add(Rect(band.Layer.Name, a, b, band));
        return list;
    }

    /// <summary>The impedance of this cut with strips <paramref name="widthM"/> wide and the ground copper where it is: a pair's is the
    /// differential one. The review's own solve. Null when there is none.</summary>
    public double? SolveOhms(double? widthM = null, CancellationToken ct = default)
    {
        var (c, c0, refusal) = TraceCrossSection.Solve(Regions, Conductors((widthM ?? WidthM) - WidthM), HasPlane, IsPair, widthM ?? WidthM, ct);
        return refusal is null ? TraceCrossSection.Z0(c, c0) * (IsApart ? 2 : 1) : null;
    }

    /// <summary>A line's capacitance to ground from its impedance and effective permittivity, F/m.</summary>
    public static double CapacitanceOf(double ohms, double eeff) => Math.Sqrt(eeff) / (EmConstants.C0 * ohms);

    // ── the drawing ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The cross-section to draw, or to solve for its loss and its field, with its dimensions.</summary>
    public LineCrossSection Drawing => _drawing ??= Build();

    private LineCrossSection Build()
    {
        var metal = Conductors();
        int lines = IsPair ? 2 : 1;
        CrossSectionConductor Metal(EmConductor c) => new(c.Name, c.Outline, c.SigmaSm);
        var slabs = Regions.Where(r => r.YTop > 0).Select(r => new DielectricSlab(Math.Max(r.YBottom, 0), r.YTop,
            new DispersiveDielectric(r.Material.EpsR, r.Material.TanD, DielectricDispersionKind.Constant))).ToList();
        var problem = new CrossSectionProblem([.. metal.Take(lines).Select(Metal)], [.. metal.Skip(lines).Select(Metal)], slabs, [],
            HasPlane ? new CrossSectionPlane(0, 5.8e7) : null, null, 1e-2);

        double foot = SignalBottomM, top = SignalTopM;
        List<CrossSectionDimension> dims = [new("W", DimensionSide.Below, _strip.A, _strip.B, foot)];
        if (_partner is { } p) dims.Add(new("S", DimensionSide.Below, Math.Min(_strip.B, p.B), Math.Max(_strip.A, p.A), foot));
        if (GapLeftM is { } l) dims.Add(new("G", DimensionSide.Below, Left - l, Left, foot));
        if (GapRightM is { } r) dims.Add(new("G", DimensionSide.Below, Right, Right + r, foot));
        if (HasPlane && foot > 0) dims.Add(new("H", DimensionSide.Left, 0, foot));
        if (HeightAboveM is { } ha) dims.Add(new(HasPlane ? "Ha" : "H", DimensionSide.Left, top, top + ha));
        dims.Add(new("T", DimensionSide.Right, foot, top, Right));
        return new(problem, dims) { NamesGrounds = true, PlaneName = ReferenceBelow ?? "Ground", Window = Window() };
    }

    /// <summary>What to show at first: the line, the gaps beside it and the references, not the rest of the board.</summary>
    private (double XMin, double XMax, double YMin, double YMax) Window()
    {
        double foot = SignalBottomM, top = SignalTopM, w = WidthM;
        double lowest = HasPlane ? 0 : Math.Min(foot, _grounds.Select(g => g.Band.BottomM - _groundM).DefaultIfEmpty(foot).Min());
        double height = HeightBelowM ?? HeightAboveM ?? w;
        double ceiling = _signal.TopM - _groundM + (HeightAboveM ?? 0);
        // The copper that stands in for a missing reference counts as part of the picture
        foreach (var g in _grounds) if (g.Band.TopM - _groundM > ceiling && HeightAboveM is null) ceiling = Math.Max(ceiling, Math.Min(g.Band.TopM - _groundM, top + 3 * height));
        double near = 3 * Math.Max(w, height);
        double Side(double? gap) => gap is { } g && g < near ? g + Math.Max(0.35 * g, 0.5 * w) : Math.Max(0.8 * w, 0.8 * Math.Min(height, near));
        double left = Left - Side(GapLeftM), right = Right + Side(GapRightM);
        // The edges of copper on other layers near the trace: what a broken or partly covered reference is about
        foreach (var g in _grounds)
            foreach (double x in new[] { g.A, g.B })
                if (x > Left - near && x < Right + near) (left, right) = (Math.Min(left, x - 0.4 * w), Math.Max(right, x + 0.4 * w));
        double upper = HeightAboveM is not null && ReferenceAbove is not null
            ? _grounds.Where(g => g.Band.Layer.Name == ReferenceAbove).Select(g => g.Band.TopM - _groundM).DefaultIfEmpty(ceiling).Max()
            : Math.Max(ceiling, Surface()) + 0.25 * Math.Max(height, top - lowest);
        // With no plane the picture has no floor of its own
        if (!HasPlane) lowest -= 0.15 * (upper - lowest);
        return (Math.Max(left, -_reach), Math.Min(right, _reach), lowest, upper);
    }

    /// <summary>The top of the dielectric over the line, where the board ends near it.</summary>
    private double Surface()
    {
        double top = SignalTopM, most = top + 2 * Math.Max(WidthM, HeightBelowM ?? 0);
        return Regions.Where(r => double.IsFinite(r.YTop) && r.YTop <= most).Select(r => r.YTop).DefaultIfEmpty(top).Max() is var s && s > top ? s : top;
    }

    // ── a width that meets the target ───────────────────────────────────────────────────────────

    /// <summary>The width that takes this cut to <paramref name="target"/>, the ground copper left where it is. A gap closes by no more
    /// than half, and the strip narrows to no less than a quarter.</summary>
    public TraceWidthFix SuggestWidth(double target, LayoutUnit unit, CancellationToken ct = default)
    {
        double w = WidthM, step = Step(unit, w);
        // One line grows both ways, a pair's strips each outwards
        double room = new[] { GapLeftM, GapRightM }.Where(g => g is not null).Select(g => g!.Value).DefaultIfEmpty(double.PositiveInfinity).Min() * (IsPair ? 1 : 2);
        double least = Math.Max(w / 4, step), most = Math.Min(w + room / 2, 6 * w);
        string z = Z0Name;
        string Ohm(double v) => v.ToString("0.#", CultureInfo.InvariantCulture) + " Ω";
        string Len(double v) => LayoutUnits.Format((long)Math.Round(v * 1e6 * DbuPerMicron), unit, DbuPerMicron,
            unit switch { LayoutUnit.Inch => 4, LayoutUnit.Mm => 3, LayoutUnit.Mil => 2, _ => 1 }) + " " + LayoutUnits.Suffix(unit);

        if (SolveOhms(w, ct) is not { } now) return new(null, null, "No width to suggest: the cut has no answer.");
        double Off(double z0) => Math.Log(z0 / target);
        double at = Math.Log(w), off = Off(now), end = Math.Log(off > 0 ? most : least);
        if (SolveOhms(Math.Exp(end), ct) is not { } limit) return new(null, null, "No width to suggest: the cut has no answer.");
        double offEnd = Off(limit);
        if (off * offEnd > 0)
            return new(null, null, off > 0
                ? $"No width reaches {Ohm(target)} here: {Len(most)} gives {Ohm(limit)}. Move the ground closer."
                : $"No width reaches {Ohm(target)} here: {Len(least)} gives {Ohm(limit)}. Move the ground away.");

        // ln Z0 is nearly straight in ln W: false position, the end that stays put counting for half
        double a = at, fa = off, b = end, fb = offEnd, found = at;
        for (int i = 0, kept = 0; i < 12; i++)
        {
            double x = (a * fb - b * fa) / (fb - fa);
            if (SolveOhms(Math.Exp(x), ct) is not { } zx) return new(null, null, "No width to suggest: the cut has no answer.");
            double fx = Off(zx);
            found = x;
            if (Math.Abs(fx) < 1e-3) break;
            if (fx * fa > 0) { (a, fa) = (x, fx); if (kept == 1) fb /= 2; kept = 1; }
            else { (b, fb) = (x, fx); if (kept == -1) fa /= 2; kept = -1; }
        }
        double exact = Math.Exp(found);
        double round = Math.Max(step, Math.Round(exact / step) * step);
        if (SolveOhms(round, ct) is not { } then) return new(null, null, "No width to suggest: the cut has no answer.");
        return new(round, then, $"W {Len(w)} → {Len(round)} gives {z} {Ohm(then)}.");
    }

    /// <summary>A length measured off drawn copper, to the four figures it is good for: an angled trace's corners are on the grid, its edges are not.</summary>
    public static double Rounded(double metres) => double.Parse(metres.ToString("G4", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>A step a drawing would use: 0.1 mil, 5 µm on a board, 0.1 µm on a chip.</summary>
    private static double Step(LayoutUnit unit, double w)
    {
        double step = unit switch { LayoutUnit.Mil or LayoutUnit.Inch => 2.54e-6, LayoutUnit.Mm => 5e-6, _ => 1e-6 };
        while (step > w / 50) step /= 10;
        return step;
    }
}

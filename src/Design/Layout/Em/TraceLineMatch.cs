// The Line Calculator's line that comes nearest to a cut of a trace: what "Open in Line Calculator" opens on. The candidates are the
// lines whose picture the cut resembles, each solved on its own cross-section, and the one with the nearest impedance is taken.

using System.Globalization;
using CircuitRF.Design.Layout.Em.LineSolver;
using RfCore;

namespace CircuitRF.Design.Layout.Em;

/// <summary>A cut of a trace as one of the Line Calculator's lines.</summary>
/// <param name="Values">Its boxes, base SI.</param>
/// <param name="CutOhms">What the cut itself solves to, and <paramref name="LineOhms"/> what this line does: differential for a pair.</param>
/// <param name="LeftOut">What of the cut the line has no place for, in a few words; empty when it has all of it.</param>
public sealed record TraceLineMatch(LineCalcPart Part, IReadOnlyDictionary<string, double> Values, LineBoardDetails Details,
    double CutOhms, double LineOhms, IReadOnlyList<string> LeftOut)
{
    /// <summary>The conductor it is on.</summary>
    public string Layer { get; init; } = "";

    /// <summary>The standing wave ratio between the two impedances; 1 when they are equal.</summary>
    public double Vswr => RfHelpers.VswrFromZ(new(CutOhms, 0), new(LineOhms, 0));

    /// <summary>Both numbers, and what makes them differ.</summary>
    public string Text => string.Create(CultureInfo.InvariantCulture, $"As cut {CutOhms:0.0} Ω, as this line {LineOhms:0.0} Ω.")
        + (LeftOut.Count > 0 ? $" Left out: {string.Join(", ", LeftOut)}." : "");

    /// <summary>The nearest line to <paramref name="section"/>, or why it has none.</summary>
    /// <param name="cutOhms">The cut's own impedance, solved already.</param>
    public static (TraceLineMatch? Match, string? Refusal) Of(TraceSection section, double cutOhms, double frequencyHz, CancellationToken ct = default)
    {
        TraceLineMatch? best = null;
        if (section.IsApart) cutOhms /= 2;   // the line is the one trace alone
        foreach (var (part, values, details, left) in Candidates(section, frequencyHz))
        {
            ct.ThrowIfCancellationRequested();
            foreach (string drawn in (string[])["W", "S", "G"]) if (values.TryGetValue(drawn, out double length)) values[drawn] = TraceSection.Rounded(length);
            try
            {
                var answer = LineCalcElements.Of(part).AnalyzeField(new(values), details, ct);
                if (answer.Electrical.TryGetValue(section.IsPair ? "Zd" : "Z0", out double z) && z > 0 && double.IsFinite(z)
                    && new TraceLineMatch(part, values, details, cutOhms, z, left) { Layer = section.Layer } is var found && (best is null || found.Vswr < best.Vswr - 1e-4))
                    best = found;
            }
            catch (TransmissionLineException) { }   // that line cannot be this one
        }
        return best is null ? (null, "The Line Calculator has no line like this cut.") : (best, null);
    }

    private static IEnumerable<(LineCalcPart, Dictionary<string, double>, LineBoardDetails, List<string>)> Candidates(TraceSection s, double f)
    {
        // The board's own dielectrics; the lowest goes on under a plane, where there is no field
        var filling = s.Regions.Where(r => r.Material.EpsR > 1).Select(r => (YBottom: s.HasPlane ? Math.Max(r.YBottom, 0) : r.YBottom, r.YTop, r.Material))
            .Where(r => double.IsFinite(r.YTop - r.YBottom) && r.YTop > r.YBottom).ToList();
        double foot = s.SignalBottomM, top = s.SignalTopM;

        // Dielectrics in series: what a wide strip sees between two heights
        (double Er, double TanD, double Thickness)? Between(double from, double to)
        {
            double h = 0, over = 0, loss = 0;
            foreach (var r in filling)
            {
                double t = Math.Min(to, r.YTop) - Math.Max(from, r.YBottom);
                if (t <= 1e-9) continue;
                (h, over, loss) = (h + t, over + t / r.Material.EpsR, loss + t / r.Material.EpsR * r.Material.TanD);
            }
            return h > 0 ? (h / over, loss / over, h) : null;
        }

        double w = s.WidthM;
        double? gap = (s.GapLeftM, s.GapRightM) switch
        {
            ({ } l, { } r) => 2 / (1 / l + 1 / r),   // the same two edge capacitances, near enough
            ({ } l, null) => l, (null, { } r) => r, _ => null,
        };
        bool uneven = s.GapLeftM is { } gl && s.GapRightM is { } gr ? Math.Abs(gl - gr) > 0.05 * (gl + gr) : gap is not null;

        Dictionary<string, double> Base(double er, double tanD)
        {
            var v = new Dictionary<string, double> { ["W"] = w, ["L"] = s.LengthM is { } pad ? TraceSection.Rounded(pad) : 10e-3, ["T"] = s.ThicknessM, ["Er"] = Math.Max(er, 1), ["TanD"] = tanD, ["Sigma"] = s.SigmaSm, ["F"] = f };
            if (s.SpacingM is { } sp) v["S"] = sp;
            return v;
        }
        Dictionary<string, double> With(Dictionary<string, double> v, params (string Key, double Value)[] more)
        {
            var all = new Dictionary<string, double>(v);
            foreach (var (key, value) in more) all[key] = value;
            return all;
        }
        List<string> Left(bool hasGap) => gap is not null && !hasGap ? ["the ground beside it"] : hasGap && uneven ? ["the uneven gaps"] : [];

        if (s is { HeightBelowM: { } below, HeightAboveM: { } above, ReferenceBelow: not null, ReferenceAbove: not null })
        {
            if (Between(foot - below, foot) is not { } u) yield break;
            // Above the metal's foot the second dielectric also stands beside the strip, as it does here
            var o = Between(foot, top + above) ?? u;
            bool two = Math.Abs(o.Er - u.Er) > 0.02 * u.Er;
            var d = two ? LineBoardDetails.Bare with { Cover = LineCover.Dielectric, CoverEr = o.Er, CoverTanD = o.TanD } : LineBoardDetails.Bare;
            var v = With(Base(u.Er, u.TanD), ("Ha", above), ("Hb", below));
            yield return (s.IsPair ? LineCalcPart.CoupledStripline : LineCalcPart.OffsetStripline, v, d, Left(false));
            if (gap is { } g)
                yield return (s.IsPair ? LineCalcPart.CoupledGroundedStripline : LineCalcPart.GroundedStripline, With(v, ("G", g)), d, Left(true));
            yield break;
        }

        // One reference, or none: with the reference over it, the same line upside down
        bool down = s.HeightBelowM is not null || s.HeightAboveM is null;
        double? height = down ? s.HeightBelowM : s.HeightAboveM;
        double sheet = down ? foot : top;   // the face towards the reference
        double way = down ? 1 : -1;
        double end = down ? filling.Select(r => r.YTop).DefaultIfEmpty(top).Max() : filling.Select(r => r.YBottom).DefaultIfEmpty(0).Min();
        double face = sheet;
        var cover = Between(Math.Min(face, end), Math.Max(face, end));
        LineBoardDetails details = LineBoardDetails.Bare;
        if (cover is { } c && (end - face) * way > 1e-9 && c.Er > 1.01)
            details = details with { Cover = c.Thickness < 60e-6 ? LineCover.SolderMask : LineCover.Dielectric, CoverH = Covering(c), CoverEr = c.Er, CoverTanD = c.TanD };

        double Covering((double Er, double TanD, double Thickness) c) =>
            // A mask follows the metal, so its thickness is what is on top of the metal; a dielectric is measured from the metal's foot
            c.Thickness < 60e-6 ? Math.Max(c.Thickness - s.ThicknessM, 1e-6) : c.Thickness;

        if (height is { } h)
        {
            if (Between(Math.Min(sheet, sheet - way * h), Math.Max(sheet, sheet - way * h)) is not { } core) yield break;
            var v = With(Base(core.Er, core.TanD), ("H", h));
            var part = s.IsPair ? LineCalcPart.CoupledMicrostrip : LineCalcPart.Microstrip;
            yield return (part, v, details, Left(false));
            if (gap is { } g)
                yield return (s.IsPair ? LineCalcPart.CoupledGroundedCoplanar : LineCalcPart.GroundedCoplanar, With(v, ("G", g)), details, Left(true));
            // An opening in the nearest metal under the line, with the reference further off
            if (down && Opening(s) is { } open && Between(open.TopM, foot) is { } first)
            {
                var second = Between(sheet - h, open.BottomM);
                var d = details with { Cutout = open.Width, LowerH = second is null ? 0 : open.BottomM - (sheet - h), LowerEr = second?.Er ?? 1, LowerTanD = second?.TanD ?? 0 };
                var over = With(Base(first.Er, first.TanD), ("H", foot - open.TopM));
                List<string> off = open.Centred ? [] : ["the opening off centre"];
                yield return (part, over, d, [.. off, .. Left(false)]);
                if (gap is { } g2)
                    yield return (s.IsPair ? LineCalcPart.CoupledGroundedCoplanar : LineCalcPart.GroundedCoplanar, With(over, ("G", g2)), d, [.. off, .. Left(true)]);
            }
            yield break;
        }

        // Ground beside it and none under it, on the board as thick as it is
        if (gap is { } beside && Between(double.NegativeInfinity, foot) is { } board)
            yield return (s.IsPair ? LineCalcPart.CoupledCoplanar : LineCalcPart.Coplanar, With(Base(board.Er, board.TanD), ("H", board.Thickness), ("G", beside)), details, Left(true));
    }

    /// <summary>The opening the line runs over, in the nearest metal under it: between the copper to its left and to its right.</summary>
    private static (double Width, double TopM, double BottomM, bool Centred)? Opening(TraceSection s)
    {
        double middle = s.IsPair && s.SpacingM is { } sp ? 0.5 * (sp + s.WidthM) : 0;   // a pair's two strips are either side of its middle
        var layer = s.Grounds.Where(g => g.Band.TopM - s.GroundM < s.SignalBottomM - 1e-9).GroupBy(g => g.Band.Layer.Name)
            .OrderByDescending(g => g.First().Band.TopM).FirstOrDefault();
        if (layer is null) return null;
        // The pair's middle is to one side of the first strip, whichever side its partner is
        middle *= s.PartnerIsRight ? 1 : -1;
        double left = layer.Where(g => g.B <= middle).Select(g => g.B).DefaultIfEmpty(double.NegativeInfinity).Max();
        double right = layer.Where(g => g.A >= middle).Select(g => g.A).DefaultIfEmpty(double.PositiveInfinity).Min();
        if (!double.IsFinite(right - left) || right - left <= 0) return null;
        var band = layer.First().Band;
        return (right - left, band.TopM - s.GroundM, band.BottomM - s.GroundM, Math.Abs(0.5 * (left + right) - middle) < 0.1 * (right - left));
    }
}

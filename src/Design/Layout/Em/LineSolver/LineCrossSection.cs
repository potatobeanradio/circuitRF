// The cross-sections Tools ▸ Line Calculator solves as a field, built from the same dimensions its boxes hold. One builder
// per arrangement of metal; the board's own variations (a coat, a second layer, etch) are the same for all of them.

using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>What lies over a line's metal.</summary>
public enum LineCover { Air, SolderMask, Dielectric }

/// <summary>A finish plated on open copper. An organic one is no metal, and changes nothing here.</summary>
public enum LineFinish { None, Enig, Enepig, ImmersionSilver, ImmersionTin, ImmersionGold, Hasl }

/// <summary>What the finishes are made of. Conductivities are typical of the plated metal, which is a poorer conductor than the pure one.</summary>
public static class LineFinishes
{
    private const double Nickel = 1.4e6, Gold = 4.1e7, Palladium = 9.5e6, Silver = 6.1e7, Tin = 8.7e6, Solder = 7.5e6;   // electroless nickel, 7-9 % phosphorus

    /// <summary>A usual thickness of the finish's main metal, metres.</summary>
    public static double UsualThickness(LineFinish finish) => finish switch
    {
        LineFinish.Enig or LineFinish.Enepig => 4e-6, LineFinish.ImmersionSilver => 0.25e-6, LineFinish.ImmersionTin => 1e-6,
        LineFinish.ImmersionGold => 0.3e-6, LineFinish.Hasl => 10e-6, _ => 0,
    };

    /// <summary>The metals from the copper outwards, the main one <paramref name="t"/> thick.</summary>
    public static IReadOnlyList<FinishLayer> Layers(LineFinish finish, double t) => finish switch
    {
        LineFinish.Enig => [new(t, Nickel), new(0.05e-6, Gold)],
        LineFinish.Enepig => [new(t, Nickel), new(0.1e-6, Palladium), new(0.05e-6, Gold)],
        LineFinish.ImmersionSilver => [new(t, Silver)],
        LineFinish.ImmersionTin => [new(t, Tin)],
        LineFinish.ImmersionGold => [new(t, Gold)],
        LineFinish.Hasl => [new(t, Solder)],
        _ => [],
    };
}

/// <summary>
/// What a real board has and the parts' formulas leave out. Lengths in metres. <see cref="Bare"/> is the board the formulas
/// describe, so the two answers can be compared.
/// </summary>
/// <param name="CoverH">Thickness over the metal; a solder mask is as thick beside it and between.</param>
/// <param name="LowerH">A second dielectric between the first and the ground plane; 0 for none.</param>
/// <param name="Cutout">The width of an opening in the plane under the line, centred on it; 0 for none. The second dielectric is then
/// under that plane, with the next plane below it; with no second dielectric there is only air under the opening.</param>
/// <param name="LowerPlane">A plane is under the second dielectric. Read only with a cut-out: without one, the plane under the line is it.</param>
/// <param name="Etch">How much narrower the metal is at its top than at its foot, both sides together.</param>
/// <param name="Roughness">RMS height, or peak to valley (Rz) for the snowball model.</param>
/// <param name="Shield">The height of a flat grounded lid over the surface the uppermost metal stands on, with air under it; 0 for none.</param>
/// <param name="Finish">What is plated on metal that is open to the air: the top and the sides.</param>
/// <param name="FinishT">The thickness of its main metal.</param>
/// <param name="Neighbour">A second line like this one, its mirror image, this far from it centre to centre; 0 for none. Its strips follow
/// the first line's, each one's image in the same order.</param>
/// <param name="PinAngle">Which way a coaxial line's pin is off centre, in radians from +x. The line is the same line whichever way it is.</param>
public sealed record LineBoardDetails(
    LineCover Cover = LineCover.Air, double CoverH = 25e-6, double CoverEr = 3.4, double CoverTanD = 0.02,
    double LowerH = 0, double LowerEr = 4.4, double LowerTanD = 0.02, double Cutout = 0, bool LowerPlane = true,
    double Etch = 0, RoughnessModelKind RoughnessModel = RoughnessModelKind.HammerstadBekkadal, double Roughness = 0,
    double Shield = 0, LineFinish Finish = LineFinish.None, double FinishT = 0, double Neighbour = 0, double PinAngle = 0, LinePlace Place = default)
{
    public static LineBoardDetails Bare { get; } = new();

    /// <summary>The board is the one the formulas describe.</summary>
    public bool IsBare => Cover == LineCover.Air && !(LowerH > 0) && !(Cutout > 0) && Etch == 0 && !(Roughness > 0) && !(Shield > 0) && Plating.Count == 0;

    /// <summary>Said when a shield is set and the numbers asked for are the formula's.</summary>
    public const string FormulaHasNoShield = "The formula leaves out the shield; the field solver includes it.";

    /// <summary>The metals of the finish, from the copper outwards. A covered line has none: a finish goes on what the mask leaves open.</summary>
    public IReadOnlyList<FinishLayer> Plating => Cover == LineCover.Air && FinishT > 0 ? LineFinishes.Layers(Finish, FinishT) : [];

    /// <summary>What <paramref name="technology"/> has over the conductor <paramref name="signal"/>, and that conductor's roughness.
    /// A dielectric thinner than 60 µm on an open side is taken for a solder mask, which follows the metal.</summary>
    public static LineBoardDetails Of(Technology? technology, string? signal, double roughnessRms)
    {
        var details = Bare with { Roughness = roughnessRms };
        if (technology?.Stackup is not { Top: BoundaryCondition.Open } stack) return details;
        int at = stack.Layers.FindIndex(l => l.Kind == StackupKind.Conductor && l.Name == signal);
        if (at < 1 || stack.Layers.Take(at).Any(l => l.Kind == StackupKind.Conductor)) return details;
        var over = stack.Layers.Take(at).Where(l => l.Kind == StackupKind.Dielectric && l.ThicknessDbu > 0 && l.Epsr > 1).ToList();
        double h = over.Sum(l => (double)l.ThicknessDbu);
        if (!(h > 0)) return details;
        double metres = h * 1e-6 / LayoutUnits.DefaultDbuPerMicron;
        return details with
        {
            Cover = metres < 60e-6 ? LineCover.SolderMask : LineCover.Dielectric, CoverH = metres,
            CoverEr = over.Sum(l => l.Epsr * l.ThicknessDbu) / h, CoverTanD = over.Sum(l => l.TanD * l.ThicknessDbu) / h,
        };
    }
}

/// <summary>Where the metal is drawn, of the places that are all the same line: its numbers do not change with it.</summary>
/// <param name="ShiftX">All of it to the right by this.</param>
/// <param name="Crossed">The two strips of a pair, or the two lines where each has one strip, have changed sides.</param>
/// <param name="Inverted">The strip that was the upper of two is the lower.</param>
public readonly record struct LinePlace(double ShiftX, bool Crossed, bool Inverted);

/// <summary>Where a dimension's line is drawn: beyond that edge of the board.</summary>
public enum DimensionSide { Above, Below, Left, Right }

/// <summary>A dimension on the drawing. Above and Below measure from <paramref name="From"/> to <paramref name="To"/> along x at
/// height <paramref name="At"/>; Left and Right measure along y, from the board's edge, or from x = <paramref name="At"/>
/// when the metal is what is measured.</summary>
public sealed record CrossSectionDimension(string Name, DimensionSide Side, double From, double To, double At = double.NaN)
{
    /// <summary>One that is less than zero where <paramref name="To"/> is under <paramref name="From"/>.</summary>
    public bool Signed { get; init; }

    public double Metres => Signed ? To - From : Math.Abs(To - From);
}

/// <summary>The substrate a cross-section stands on, base SI; εr and tan δ are those at <paramref name="FreqHz"/>.</summary>
public sealed record LineSubstrate(double H, double T, double Er, double TanD, double Sigma, double FreqHz);

/// <summary>A round shell: its inside radius, and its outside one.</summary>
public sealed record CrossSectionBore(double Radius, double Outside);

/// <summary>A cross-section to solve, and the dimensions to draw on it.</summary>
/// <param name="Bore">The shell of a coaxial line, centred on (0, 0): nothing outside it is part of the line.</param>
public sealed record LineCrossSection(CrossSectionProblem Problem, IReadOnlyList<CrossSectionDimension> Dimensions, CrossSectionBore? Bore = null)
{
    /// <summary>How much air to draw over an open board, in metres; null for the drawing's own choice. The solve does not read it: its air
    /// has no end.</summary>
    public double? AirShown { get; init; }

    /// <summary>The plane over the line is a shield, not one of the board's.</summary>
    public bool HasShield { get; init; }

    /// <summary>The copper at ground is labelled with its own names, which are its layers', and the plane under it with <see cref="PlaneName"/>.</summary>
    public bool NamesGrounds { get; init; }
    public string PlaneName { get; init; } = "GND";

    /// <summary>What a drawing opens on, in metres, where that is not all of the line.</summary>
    public (double XMin, double XMax, double YMin, double YMax)? Window { get; init; }

    /// <summary>Where a coaxial line's pin is from the middle of its shell.</summary>
    public EmPoint PinOffset { get; init; }

    /// <summary>What can be dragged, the first of two at one place being the one meant.</summary>
    public IReadOnlyList<CrossSectionGrip> Grips { get; init; } = [];

    private const int Sides = 32;

    /// <summary>A round pin in a round shell, <paramref name="offset"/> off its centre. Both are 32-sided and have their circles' areas.</summary>
    public static LineCrossSection Coaxial(LineSubstrate s, LineBoardDetails d, double inner, double outer, double offset)
    {
        double step = 2 * Math.PI / Sides, area = Math.Sqrt(step / Math.Sin(step)), shell = outer / 10;
        double a = inner / 2 * area, b = outer / 2 * area;
        var rough = d.Roughness > 0 ? new RoughnessSpec(d.RoughnessModel, d.Roughness) : RoughnessSpec.Smooth;
        FaceRoughness faces = new(rough, rough, rough);
        static EmPoint At(double r, double angle, double x = 0, double y = 0) => new(x + r * Math.Cos(angle), y + r * Math.Sin(angle));
        double pinX = offset * Math.Cos(d.PinAngle), pinY = offset * Math.Sin(d.PinAngle);
        if (d.PinAngle == 0) pinY = 0;

        // Two halves: a conductor's outline has no hole. A slit keeps them apart, since a face two conductors share is singular
        const double Slit = 2e-3;
        List<EmPoint> Half(double from)
        {
            double Angle(int i) => from + Slit + (Math.PI - 2 * Slit) * i / (Sides / 2);
            var around = Enumerable.Range(0, Sides / 2 + 1).ToList();
            return [.. around.Select(i => At(b + shell, Angle(i))), .. around.AsEnumerable().Reverse().Select(i => At(b, Angle(i)))];
        }

        var fill = new DispersiveDielectric(Math.Max(s.Er, 1), Math.Max(s.TanD, 0), DielectricDispersionKind.WidebandDebye, s.FreqHz);
        var problem = new CrossSectionProblem(
            [new("sig", [.. Enumerable.Range(0, Sides).Select(i => At(a, i * step, pinX, pinY))], s.Sigma, faces)],
            [new("shell0", Half(0), s.Sigma, faces), new("shell1", Half(Math.PI), s.Sigma, faces)],
            [new DielectricSlab(-10 * outer, 10 * outer, fill)], [], null, null, 1e-2);
        List<CrossSectionDimension> dims =
        [
            new("Di", DimensionSide.Right, pinY - inner / 2, pinY + inner / 2, pinX),
            new("Do", DimensionSide.Below, -outer / 2, outer / 2, 0),
        ];
        // Along x it is a dimension like the others; any other way it is written over the shell
        if (offset > 0 && Math.Abs(pinY) < 1e-3 * offset) dims.Add(new("Offset", DimensionSide.Above, Math.Min(pinX, 0), Math.Max(pinX, 0), 0));
        return new(problem, dims, new(outer / 2, outer / 2 + shell))
        {
            PinOffset = new(pinX, pinY),
            Grips = [CrossSectionGrip.Round("W", pinX, pinY, inner / 2), CrossSectionGrip.Round("D", 0, 0, outer / 2),
                new(CrossSectionGripShape.Pin, "Offset", 1, null, 0, pinX - inner / 2, pinX + inner / 2, pinY - inner / 2, pinY + inner / 2)],
        };
    }

    private const double ThinnestMetal = 0.2e-6;

    /// <summary>One strip or a pair side by side.</summary>
    /// <param name="gapInPair">The gap between a pair's strips; null for one strip.</param>
    /// <param name="gapToGround">The gap to a ground on each side; null for none.</param>
    /// <param name="ground">A plane under the substrate.</param>
    /// <param name="above">The dielectric between the metal and a plane over it; null for no plane.</param>
    /// <param name="midway">The strip is measured from the middle of its planes, by H and Offset.</param>
    public static LineCrossSection Planar(LineSubstrate s, LineBoardDetails d, double w, double? gapInPair, double? gapToGround,
        bool ground, double? above, (string Below, string Above) heights, bool midway = false)
    {
        var b = new Build(s, d);
        bool cut = ground && above is null && d.Cutout > 0;
        // The cut plane is metal in the top of what is under it
        double lower = above is null && d.LowerH > 0 ? d.LowerH + (cut ? b.T : 0) : 0, y = lower + s.H, top = y + b.T;
        var centres = gapInPair is { } gap ? new[] { -(w + gap) / 2, (w + gap) / 2 } : [0.0];
        double outer = centres[^1] + w / 2, last = centres[^1], far = d.Neighbour / 2;   // the line stands far to the left, and its image to the right
        // The strips and their grips keep their order when they change sides: the metal held stays the metal held
        if (d.Place.Crossed) Array.Reverse(centres);
        int[] ways = far > 0 ? d.Place.Crossed && centres.Length == 1 ? [-1, 1] : [1, -1] : [1];
        foreach (int way in ways) foreach (double x in centres) b.Strip(way * (x - far), y, w);
        if (far > 0)
        {
            if (!(far > outer + (gapToGround ?? 0))) throw TooClose(2 * (outer + (gapToGround ?? 0)));
        }
        if (gapToGround is { } g)
        {
            double pour = Math.Max(8 * (outer + g), 6 * (lower + s.H));
            b.Ground(-far - outer - g - pour, -far - outer - g, y);
            if (far > 0) b.Ground(outer + g - far, far - outer - g, y);
            b.Ground(far + outer + g, far + outer + g + pour, y);
        }

        if (cut)
        {
            double edge = d.Cutout / 2, end = edge + Math.Max(8 * outer, 6 * y);
            b.Ground(-far - end, -far - edge, lower - b.T);
            if (far > 0 && far - edge > b.T) b.Ground(edge - far, far - edge, lower - b.T);
            b.Ground(far + edge, far + end, lower - b.T);
        }

        if (lower > 0) b.Slab(0, lower, d.LowerEr, d.LowerTanD);
        b.Slab(lower, y, s.Er, s.TanD);
        double? roof = null;
        if (above is { } over)
        {
            roof = top + over;
            if (d.Cover == LineCover.Dielectric) b.Slab(y, roof.Value, d.CoverEr, d.CoverTanD);
            else b.Slab(y, roof.Value, s.Er, s.TanD);
        }
        else b.Cover(y);

        b.Dim("W", DimensionSide.Below, far + last - w / 2, far + outer, y);
        if (gapInPair is { } between) b.Dim("S", DimensionSide.Below, far - between / 2, far + between / 2, y);
        if (gapToGround is { } side) b.Dim("G", DimensionSide.Below, far + outer, far + outer + side, y);
        if (cut) b.Dim("Cut", DimensionSide.Above, far - d.Cutout / 2, far + d.Cutout / 2, lower);
        if (far > 0) b.Dim("Centres", DimensionSide.Above, -far, far, top);
        if (lower > 0) b.Dim("H2", DimensionSide.Left, 0, cut ? lower - b.T : lower);
        b.Dim(heights.Below, DimensionSide.Left, lower, y);
        b.MetalDims(far + outer, y);
        if (roof is { } plane) b.Dim(heights.Above, DimensionSide.Right, top, plane);

        // A strip measured from the middle of its planes has one height for both, which its upper plane is dragged by, and an offset, which moves it
        (string belowKey, string aboveKey, double rise) = midway ? ("H", "H", 2) : (heights.Below, heights.Above, 1.0);
        // The line, and its mirror image when there is one
        int strip = 0;
        foreach (int way in ways)
            foreach (double c in centres)
            {
                double At(double x) => way * (x - far);
                int side1 = c < 0 ? -1 : 1;
                if (gapInPair is not null)
                {
                    b.Grip(CrossSectionGrip.Edge("W", way * side1, At(c + side1 * w / 2), y, top));
                    b.Grip(CrossSectionGrip.Edge("S", 2 * way * side1, At(c - side1 * w / 2), y, top));
                }
                else foreach (int s1 in new[] { 1, -1 }) b.Grip(CrossSectionGrip.Edge("W", 2 * way * s1, At(s1 * w / 2), y, top));
                if (gapToGround is { } open)
                    foreach (int s1 in gapInPair is null ? new[] { 1, -1 } : [side1]) b.Grip(CrossSectionGrip.Edge("G", way * s1, At(s1 * (outer + open)), y, top));
                b.Metal(gapInPair is not null ? "S" : far > 0 ? "Centres" : null, gapInPair is not null ? 2 * way * side1 : -2 * way, midway ? "Offset" : belowKey, 1, At(c), w, y, top,
                    strip, gapInPair is not null ? strip ^ 1 : far > 0 ? 1 - strip : -1, cut ? 0.5 : rise);   // the opened plane is as thick as the line
                strip++;
            }
        if (cut)
            foreach (int way in far > 0 ? new[] { 1, -1 } : [1])
                foreach (int s1 in new[] { 1, -1 }) b.Grip(CrossSectionGrip.Edge("Cutout", 2 * way * s1, way * (s1 * d.Cutout / 2 - far), lower - b.T, lower));
        b.Grip(midway ? CrossSectionGrip.Level("Offset", 1, y) with { Carries = 0 } : CrossSectionGrip.Level(belowKey, rise, y));
        if (lower > 0) b.Grip(CrossSectionGrip.Level("LowerH", 1, lower));
        if (roof is { } lidY) b.Grip(CrossSectionGrip.Level(aboveKey, 1, lidY));
        return b.Done(ground && !(cut && (lower == 0 || !d.LowerPlane)), roof);
    }

    private static TransmissionLineException TooClose(double least) => TransmissionLineException.Refuse("neighbour-too-close",
        "The two lines overlap: their centres must be more than {least} mm apart.", ("least", (least * 1e3).ToString("G4", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>One strip over another. <paramref name="offset"/> is between their centres.</summary>
    /// <param name="between">The lower strip's top to the upper's bottom. Zero or less puts them beside each other: level at minus the thickness.</param>
    /// <param name="above">The dielectric between the upper strip and a plane over it; null for an open board, the upper strip
    /// on its surface.</param>
    /// <param name="lowerT">The lower strip's thickness; null for the upper's.</param>
    public static LineCrossSection Stacked(LineSubstrate s, LineBoardDetails d, double w, double offset, double below, double between, double? above, double? lowerT = null)
    {
        var b = new Build(s, d);
        double t = Math.Max(lowerT ?? s.T, ThinnestMetal), low = below, high = low + (between > 0 ? t : lowerT ?? s.T) + between;
        if (BroadsideGeometry.Overlap(w, offset, between, s.T, lowerT ?? s.T))
            throw TransmissionLineException.Refuse("strips-overlap", "The strips overlap. With Hs zero or less they are side by side, and O must be greater than W.");
        if (Math.Abs(high - low) < 1e-3 * t) high = low;   // level is one surface, not two a rounding apart
        if (!(high > 0)) throw TransmissionLineException.Refuse("strip-in-plane", "Hs puts a strip in the plane under it.");
        double top = high + b.T, surface = Math.Max(low, high);
        if (d.Place.Crossed) offset = -offset;
        double far = d.Neighbour / 2;
        // Upper first: pins 1 and 2 of BCLIN and MBCLIN
        bool[] order = d.Place.Inverted ? [false, true] : [true, false];
        void Pair(int way)
        {
            foreach (bool upper in order) b.Strip(way * ((upper ? offset : -offset) / 2 - far), upper ? high : low, w, upper ? null : t);
        }
        Pair(1);
        if (far > 0)
        {
            if (!(d.Neighbour > Math.Abs(offset) + w)) throw TooClose(Math.Abs(offset) + w);
            Pair(-1);
        }
        double? roof = above is { } over ? top + over : null;
        if (roof <= low + t) throw TransmissionLineException.Refuse("strip-in-top-plane", "Hs puts a strip in the plane over it.");
        b.Slab(0, roof ?? surface, s.Er, s.TanD);
        if (roof is null) b.Cover(surface);

        b.Dim("W", DimensionSide.Below, -far - offset / 2 - w / 2, -far - offset / 2 + w / 2, low);
        if (offset != 0) b.Dim("O", DimensionSide.Above, -far - Math.Abs(offset) / 2, Math.Abs(offset) / 2 - far, top);
        if (far > 0) b.Dim("Centres", DimensionSide.Above, -far, far, top);
        b.Dim("Hb", DimensionSide.Left, 0, low);
        b.Dim("Hs", DimensionSide.Left, high - between, high, signed: true);
        b.MetalDims(far + Math.Abs(offset) / 2 + w / 2, surface);
        if (roof is { } plane) b.Dim("Ha", DimensionSide.Right, top, plane);

        int strip = 0, turned = d.Place.Crossed ? -1 : 1;
        foreach (int way in far > 0 ? new[] { 1, -1 } : [1])
            foreach (bool upper in order)
            {
                double centre = way * ((upper ? offset : -offset) / 2 - far), foot = upper ? high : low;
                foreach (int s1 in new[] { 1, -1 }) b.Grip(CrossSectionGrip.Edge("W", 2 * s1, centre + s1 * w / 2, foot, foot + (upper ? b.T : t)));
                b.Metal("O", (upper ? 2 : -2) * way * turned, upper ? "Hs" : "Hb", 1, centre, w, foot, foot + (upper ? b.T : t), strip, strip ^ 1, upper ? 0.5 : 1);
                strip++;
            }
        for (int i = 0; i < order.Length; i++) b.Grip(CrossSectionGrip.Level(order[i] ? "Hs" : "Hb", 1, order[i] ? high : low) with { Carries = i });
        if (roof is { } lidY) b.Grip(CrossSectionGrip.Level("Ha", 1, lidY));
        return b.Done(ground: true, roof);
    }

    private static LineCrossSection Shifted(LineCrossSection s, double by)
    {
        if (by == 0) return s;
        IReadOnlyList<EmPoint> Points(IReadOnlyList<EmPoint> from) => [.. from.Select(p => new EmPoint(p.X + by, p.Y))];
        IReadOnlyList<CrossSectionConductor> Metal(IReadOnlyList<CrossSectionConductor> from) =>
            [.. from.Select(c => c with { Outline = Points(c.Outline), Finish = c.Finish is { } f ? f with { Core = Points(f.Core) } : null })];
        return s with
        {
            Problem = s.Problem with
            {
                SignalConductors = Metal(s.Problem.SignalConductors), GroundConductors = Metal(s.Problem.GroundConductors),
                DielectricPolygons = [.. s.Problem.DielectricPolygons.Select(p => p with { Outline = Points(p.Outline) })],
            },
            Dimensions = [.. s.Dimensions.Select(m => m.Side is DimensionSide.Above or DimensionSide.Below ? m with { From = m.From + by, To = m.To + by } : m with { At = m.At + by })],
            Grips = [.. s.Grips.Select(g => g with { X0 = g.X0 + by, X1 = g.X1 + by })],
        };
    }

    private sealed class Build(LineSubstrate s, LineBoardDetails d)
    {
        public double T { get; } = Math.Max(s.T, ThinnestMetal);

        private readonly List<CrossSectionConductor> _strips = [], _grounds = [];
        private readonly List<DielectricSlab> _slabs = [];
        private readonly List<DielectricPolygon> _coats = [];
        private readonly List<CrossSectionDimension> _dims = [];
        private readonly RoughnessSpec _rough = d.Roughness > 0 ? new(d.RoughnessModel, d.Roughness) : RoughnessSpec.Smooth;
        private double _surface = double.NaN;
        private double? _shield;

        private FaceRoughness Faces => new(_rough, _rough, _rough);

        private DispersiveDielectric Material(double er, double tanD) =>
            new(Math.Max(er, 1), Math.Max(tanD, 0), DielectricDispersionKind.WidebandDebye, s.FreqHz);

        /// <summary>Metal <paramref name="w"/> wide at its foot.</summary>
        public void Strip(double x, double y, double w, double? thickness = null)
        {
            double t = thickness ?? T;
            double head = Math.Max(w - Math.Max(d.Etch, 0), 0.1 * w) / 2;
            _strips.Add(new(_strips.Count == 0 ? "sig" : "sig" + (_strips.Count + 1),
                [new(x - w / 2, y), new(x + w / 2, y), new(x + head, y + t), new(x - head, y + t)], s.Sigma, Faces));
        }

        public void Ground(double x0, double x1, double y) =>
            _grounds.Add(new("gnd" + _grounds.Count, [new(x0, y), new(x1, y), new(x1, y + T), new(x0, y + T)], s.Sigma, Faces));

        public void Slab(double y0, double y1, double er, double tanD) => _slabs.Add(new(y0, y1, Material(er, tanD)));

        /// <summary>What is over the surface at <paramref name="y"/>, where the uppermost metal stands.</summary>
        public void Cover(double y)
        {
            _surface = y;
            double t = d.CoverH;
            if (d.Cover == LineCover.Dielectric && t > 0) Slab(y, y + T + t, d.CoverEr, d.CoverTanD);
            else if (d.Cover == LineCover.SolderMask && t > 0) _coats.Add(new("SolderMask", Coat(y, t), Material(d.CoverEr, d.CoverTanD)));
            double least = T + (d.Cover == LineCover.Air ? d.Plating.Sum(l => l.ThicknessM) : t);
            if (d.Shield > 0 && !(d.Shield > 1.02 * least))
                throw TransmissionLineException.Refuse("shield-too-low", "The shield must be more than {least} mm over the substrate, clear of the metal and what covers it.",
                    ("least", (least * 1e3).ToString("G4", System.Globalization.CultureInfo.InvariantCulture)));
            _shield = d.Shield > 0 ? y + d.Shield : null;
            _slabs.Add(new(_slabs[^1].YTop, _shield ?? double.PositiveInfinity, DispersiveDielectric.Air));
        }

        /// <summary>The conductor with the finish grown on its top and sides, where it stands open to the air.</summary>
        private CrossSectionConductor Plated(CrossSectionConductor c)
        {
            double t = d.Plating.Sum(l => l.ThicknessM);
            if (!(t > 0) || c.Outline[0].Y != _surface) return c;
            var o = c.Outline;
            if (_strips.Concat(_grounds).Any(other => other != c && other.Outline[0].Y == _surface
                    && (other.Outline[0].X >= o[1].X ? other.Outline[0].X - o[1].X : o[0].X >= other.Outline[1].X ? o[0].X - other.Outline[1].X : double.MaxValue) <= 2.02 * t))
                throw TransmissionLineException.Refuse("finish-closes-gap", "This finish is thick enough to close the gap between the conductors.");
            return c with { Finish = new(d.Plating, o), Outline = [new(o[0].X - t, o[0].Y), new(o[1].X + t, o[1].Y), new(o[2].X + t, o[2].Y + t), new(o[3].X - t, o[3].Y + t)] };
        }

        /// <summary>A coat <paramref name="t"/> thick that follows the metal standing at <paramref name="y"/>, closing any gap
        /// narrower than the coat on both its walls.</summary>
        private List<EmPoint> Coat(double y, double t)
        {
            // One that is partly in the board has a hump as high as what is out of it
            var metal = _strips.Concat(_grounds).Where(c => c.Outline[0].Y <= y && c.Outline[2].Y > y).OrderBy(c => c.Outline[0].X).ToList();
            var humps = new List<(double Foot0, double Foot1, double Head0, double Head1, double Top)>();
            foreach (var c in metal)
            {
                var hump = (c.Outline[0].X - t, c.Outline[1].X + t, c.Outline[3].X - t / 2, c.Outline[2].X + t / 2, c.Outline[2].Y);
                if (humps.Count > 0 && hump.Item1 <= humps[^1].Foot1) humps[^1] = (humps[^1].Foot0, hump.Item2, humps[^1].Head0, hump.Item4, Math.Max(humps[^1].Top, hump.Item5));
                else humps.Add(hump);
            }
            double end = 12 * (y > 0 ? y : T + t) + humps[^1].Foot1;
            List<EmPoint> outline = [new(-end, y), new(end, y), new(end, y + t)];
            for (int i = humps.Count - 1; i >= 0; i--)
            {
                var h = humps[i];
                outline.AddRange([new(h.Foot1, y + t), new(h.Head1, h.Top + t), new(h.Head0, h.Top + t), new(h.Foot0, y + t)]);
            }
            outline.Add(new(-end, y + t));
            return outline;
        }

        public void Dim(string name, DimensionSide side, double from, double to, double at = double.NaN, bool signed = false) =>
            _dims.Add(new(name, side, from, to, at) { Signed = signed });

        private readonly List<CrossSectionGrip> _grips = [];

        public void Grip(CrossSectionGrip grip) => _grips.Add(grip);

        /// <summary>A strip to take hold of, and its upper face, which sets the metal's thickness.</summary>
        public void Metal(string? across, double acrossGain, string? up, double upGain, double x, double w, double foot, double head,
            int strip, int against, double thicknessGain = 1)
        {
            Grip(new(CrossSectionGripShape.Body, across, across is null ? 0 : acrossGain, up, upGain, x - w / 2, x + w / 2, foot, head) { Strip = strip, Against = against });
            Grip(CrossSectionGrip.Level("T", thicknessGain, head, x - w / 2, x + w / 2));
        }

        /// <summary>The metal's thickness and the cover's, right of the board.</summary>
        public void MetalDims(double x, double y)
        {
            Dim("T", DimensionSide.Right, y, y + T, x);
            if (_surface == y && d.Cover != LineCover.Air && d.CoverH > 0) Dim("Cover", DimensionSide.Right, y + T, y + T + d.CoverH);
            if (_surface == y && d.CoverH > 0 && d.Cover != LineCover.Air) Grip(CrossSectionGrip.Level("CoverH", 1, d.Cover == LineCover.SolderMask ? y + d.CoverH : y + T + d.CoverH));
            if (_shield is { } lid)
            {
                Dim("Shield", DimensionSide.Right, y, lid);
                Grip(CrossSectionGrip.Level("Shield", 1, lid));
            }
        }

        public LineCrossSection Done(bool ground, double? roof) => Shifted(new(new CrossSectionProblem([.. _strips.Select(Plated)], [.. _grounds.Select(Plated)], _slabs, _coats,
            ground ? new CrossSectionPlane(0, s.Sigma, T, _rough) : null,
            roof is { } y ? new CrossSectionPlane(y, s.Sigma, T, _rough) : _shield is { } lid ? new CrossSectionPlane(lid, s.Sigma, T) : null, 1e-2), _dims)
            { HasShield = _shield is not null, Grips = _grips }, d.Place.ShiftX);
    }
}

// The cross-sections Tools ▸ Line Calculator solves as a field, built from the same dimensions its boxes hold. One builder
// per arrangement of metal; the board's own variations (a coat, a second layer, etch) are the same for all of them.

using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>What lies over a line's metal.</summary>
public enum LineCover { Air, SolderMask, Dielectric }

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
public sealed record LineBoardDetails(
    LineCover Cover = LineCover.Air, double CoverH = 25e-6, double CoverEr = 3.4, double CoverTanD = 0.02,
    double LowerH = 0, double LowerEr = 4.4, double LowerTanD = 0.02, double Cutout = 0, bool LowerPlane = true,
    double Etch = 0, RoughnessModelKind RoughnessModel = RoughnessModelKind.HammerstadBekkadal, double Roughness = 0)
{
    public static LineBoardDetails Bare { get; } = new();

    /// <summary>The board is the one the formulas describe.</summary>
    public bool IsBare => Cover == LineCover.Air && !(LowerH > 0) && !(Cutout > 0) && Etch == 0 && !(Roughness > 0);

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

/// <summary>Where a dimension's line is drawn: beyond that edge of the board.</summary>
public enum DimensionSide { Above, Below, Left, Right }

/// <summary>A dimension on the drawing. Above and Below measure from <paramref name="From"/> to <paramref name="To"/> along x at
/// height <paramref name="At"/>; Left and Right measure along y, from the board's edge, or from x = <paramref name="At"/>
/// when the metal is what is measured.</summary>
public sealed record CrossSectionDimension(string Name, DimensionSide Side, double From, double To, double At = double.NaN)
{
    public double Metres => Math.Abs(To - From);
}

/// <summary>The substrate a cross-section stands on, base SI; εr and tan δ are those at <paramref name="FreqHz"/>.</summary>
public sealed record LineSubstrate(double H, double T, double Er, double TanD, double Sigma, double FreqHz);

/// <summary>A round shell: its inside radius, and its outside one.</summary>
public sealed record CrossSectionBore(double Radius, double Outside);

/// <summary>A cross-section to solve, and the dimensions to draw on it.</summary>
/// <param name="Bore">The shell of a coaxial line, centred on (0, 0): nothing outside it is part of the line.</param>
public sealed record LineCrossSection(CrossSectionProblem Problem, IReadOnlyList<CrossSectionDimension> Dimensions, CrossSectionBore? Bore = null)
{
    private const int Sides = 32;

    /// <summary>A round pin in a round shell, <paramref name="offset"/> off its centre. Both are 32-sided and have their circles' areas.</summary>
    public static LineCrossSection Coaxial(LineSubstrate s, LineBoardDetails d, double inner, double outer, double offset)
    {
        double step = 2 * Math.PI / Sides, area = Math.Sqrt(step / Math.Sin(step)), shell = outer / 10;
        double a = inner / 2 * area, b = outer / 2 * area;
        var rough = d.Roughness > 0 ? new RoughnessSpec(d.RoughnessModel, d.Roughness) : RoughnessSpec.Smooth;
        FaceRoughness faces = new(rough, rough, rough);
        static EmPoint At(double r, double angle, double x = 0) => new(x + r * Math.Cos(angle), r * Math.Sin(angle));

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
            [new("sig", [.. Enumerable.Range(0, Sides).Select(i => At(a, i * step, offset))], s.Sigma, faces)],
            [new("shell0", Half(0), s.Sigma, faces), new("shell1", Half(Math.PI), s.Sigma, faces)],
            [new DielectricSlab(-10 * outer, 10 * outer, fill)], [], null, null, 1e-2);
        List<CrossSectionDimension> dims =
        [
            new("Di", DimensionSide.Right, -inner / 2, inner / 2, offset),
            new("Do", DimensionSide.Below, -outer / 2, outer / 2, 0),
        ];
        if (offset > 0) dims.Add(new("Offset", DimensionSide.Above, 0, offset, 0));
        return new(problem, dims, new(outer / 2, outer / 2 + shell));
    }

    private const double ThinnestMetal = 0.2e-6;

    /// <summary>One strip or a pair side by side.</summary>
    /// <param name="gapInPair">The gap between a pair's strips; null for one strip.</param>
    /// <param name="gapToGround">The gap to a ground on each side; null for none.</param>
    /// <param name="ground">A plane under the substrate.</param>
    /// <param name="above">The dielectric between the metal and a plane over it; null for no plane.</param>
    public static LineCrossSection Planar(LineSubstrate s, LineBoardDetails d, double w, double? gapInPair, double? gapToGround,
        bool ground, double? above, (string Below, string Above) heights)
    {
        var b = new Build(s, d);
        bool cut = ground && above is null && d.Cutout > 0;
        // The cut plane is metal in the top of what is under it
        double lower = above is null && d.LowerH > 0 ? d.LowerH + (cut ? b.T : 0) : 0, y = lower + s.H, top = y + b.T;
        var centres = gapInPair is { } gap ? new[] { -(w + gap) / 2, (w + gap) / 2 } : [0.0];
        double outer = centres[^1] + w / 2;
        foreach (double x in centres) b.Strip(x, y, w);
        if (gapToGround is { } g)
        {
            double pour = Math.Max(8 * (outer + g), 6 * (lower + s.H));
            b.Ground(-outer - g - pour, -outer - g, y);
            b.Ground(outer + g, outer + g + pour, y);
        }

        if (cut)
        {
            double edge = d.Cutout / 2, end = edge + Math.Max(8 * outer, 6 * y);
            b.Ground(-end, -edge, lower - b.T);
            b.Ground(edge, end, lower - b.T);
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

        b.Dim("W", DimensionSide.Below, centres[^1] - w / 2, outer, y);
        if (gapInPair is { } between) b.Dim("S", DimensionSide.Below, -between / 2, between / 2, y);
        if (gapToGround is { } side) b.Dim("G", DimensionSide.Below, outer, outer + side, y);
        if (cut) b.Dim("Cut", DimensionSide.Above, -d.Cutout / 2, d.Cutout / 2, lower);
        if (lower > 0) b.Dim("H2", DimensionSide.Left, 0, cut ? lower - b.T : lower);
        b.Dim(heights.Below, DimensionSide.Left, lower, y);
        b.MetalDims(outer, y);
        if (roof is { } plane) b.Dim(heights.Above, DimensionSide.Right, top, plane);
        return b.Done(ground && !(cut && (lower == 0 || !d.LowerPlane)), roof);
    }

    /// <summary>One strip over another. <paramref name="offset"/> is between their centres.</summary>
    /// <param name="above">The dielectric between the upper strip and a plane over it; null for an open board, the upper strip
    /// on its surface.</param>
    /// <param name="lowerT">The lower strip's thickness; null for the upper's.</param>
    public static LineCrossSection Stacked(LineSubstrate s, LineBoardDetails d, double w, double offset, double below, double between, double? above, double? lowerT = null)
    {
        var b = new Build(s, d);
        double t = Math.Max(lowerT ?? s.T, ThinnestMetal), low = below, high = low + t + between, top = high + b.T;
        // Upper first: pins 1 and 2 of BCLIN and MBCLIN
        b.Strip(offset / 2, high, w);
        b.Strip(-offset / 2, low, w, t);
        double? roof = above is { } over ? top + over : null;
        b.Slab(0, roof ?? high, s.Er, s.TanD);
        if (roof is null) b.Cover(high);

        b.Dim("W", DimensionSide.Below, -offset / 2 - w / 2, -offset / 2 + w / 2, low);
        if (offset != 0) b.Dim("O", DimensionSide.Above, -offset / 2, offset / 2, top);
        b.Dim("Hb", DimensionSide.Left, 0, low);
        b.Dim("Hs", DimensionSide.Left, low + t, high);
        b.MetalDims(Math.Abs(offset) / 2 + w / 2, high);
        if (roof is { } plane) b.Dim("Ha", DimensionSide.Right, top, plane);
        return b.Done(ground: true, roof);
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

        private FaceRoughness Faces => new(_rough, _rough, _rough);

        private DispersiveDielectric Material(double er, double tanD) =>
            new(Math.Max(er, 1), Math.Max(tanD, 0), DielectricDispersionKind.WidebandDebye, s.FreqHz);

        /// <summary>Metal <paramref name="w"/> wide at its foot.</summary>
        public void Strip(double x, double y, double w, double? thickness = null)
        {
            double t = thickness ?? T;
            double head = Math.Max(w - Math.Max(d.Etch, 0), 0.1 * w) / 2;
            _strips.Add(new(_strips.Count == 0 ? "sig" : "sig2",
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
            _slabs.Add(new(_slabs[^1].YTop, double.PositiveInfinity, DispersiveDielectric.Air));
        }

        /// <summary>A coat <paramref name="t"/> thick that follows the metal standing at <paramref name="y"/>, closing any gap
        /// narrower than the coat on both its walls.</summary>
        private List<EmPoint> Coat(double y, double t)
        {
            var metal = _strips.Concat(_grounds).Where(c => c.Outline[0].Y == y).OrderBy(c => c.Outline[0].X).ToList();
            var humps = new List<(double Foot0, double Foot1, double Head0, double Head1)>();
            foreach (var c in metal)
            {
                var hump = (c.Outline[0].X - t, c.Outline[1].X + t, c.Outline[3].X - t / 2, c.Outline[2].X + t / 2);
                if (humps.Count > 0 && hump.Item1 <= humps[^1].Foot1) humps[^1] = (humps[^1].Foot0, hump.Item2, humps[^1].Head0, hump.Item4);
                else humps.Add(hump);
            }
            double end = 12 * (y > 0 ? y : T + t) + humps[^1].Foot1;
            List<EmPoint> outline = [new(-end, y), new(end, y), new(end, y + t)];
            for (int i = humps.Count - 1; i >= 0; i--)
            {
                var h = humps[i];
                outline.AddRange([new(h.Foot1, y + t), new(h.Head1, y + T + t), new(h.Head0, y + T + t), new(h.Foot0, y + t)]);
            }
            outline.Add(new(-end, y + t));
            return outline;
        }

        public void Dim(string name, DimensionSide side, double from, double to, double at = double.NaN) => _dims.Add(new(name, side, from, to, at));

        /// <summary>The metal's thickness and the cover's, right of the board.</summary>
        public void MetalDims(double x, double y)
        {
            Dim("T", DimensionSide.Right, y, y + T, x);
            if (_surface == y && d.Cover != LineCover.Air && d.CoverH > 0) Dim("Cover", DimensionSide.Right, y + T, y + T + d.CoverH);
        }

        public LineCrossSection Done(bool ground, double? roof) => new(new CrossSectionProblem(_strips, _grounds, _slabs, _coats,
            ground ? new CrossSectionPlane(0, s.Sigma, T, _rough) : null, roof is { } y ? new CrossSectionPlane(y, s.Sigma, T, _rough) : null, 1e-2), _dims);
    }
}

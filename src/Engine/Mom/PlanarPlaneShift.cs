// brief-em-port-plane-shift — a planar port's reference plane moved into its line.
//
// The arithmetic is PlanarFeedExtension.Peel's, one length longer: the shift is added to the feed lead's own peel, in the γ the
// calibration measured for that port's cross-section. What is here is everything that decides whether that arithmetic describes
// the metal that is drawn: which ports have a measured line at all, and what lies between the drawn edge and the new plane.
//
// The walk is over the DRAWN polygons, before the mesh and before any lead is grown, so a refusal costs nothing and `check` gives
// the same one. Between two outline vertices every edge is straight, so a cross-section that agrees at both ends of the stretch
// agrees all along it: the stations are the vertices, and the place something changes is found by bisection between two of them.
//
// The clearance is the calibration's own (PlanarFeedExtension.NeighbourhoodRun, PlanarPorts.MeasureFeedClearance): the same two
// thresholds, the same class for a conductor that carries a port, and metal inside the line's own width on another level is not
// beside it. What it is asked is different. A standard already reproduces what is beside the port, so only a CHANGE from the
// port's own cross-section is reported.

namespace CircuitRF.Engine.Mom;

/// <summary>A port's moved reference plane that a run cannot carry: the setup's own statement, so a refusal and not a fault.</summary>
public sealed class PlanarPlaneShiftRefusedException(string message) : InvalidOperationException(message);

/// <summary>What the shifts of one run come to.</summary>
/// <param name="Refusal">Why the run stops, or null.</param>
/// <param name="Findings">Where each moved plane is, and each warning.</param>
/// <param name="Warnings">The warnings alone, for the result file's header.</param>
public sealed record PlanarPlaneShiftCheck(string? Refusal, IReadOnlyList<EmFinding> Findings, IReadOnlyList<string> Warnings)
{
    public static readonly PlanarPlaneShiftCheck None = new(null, [], []);
}

/// <summary>Where a port's moved plane crosses its line, in the drawing's plane (metres).</summary>
public sealed record PlanarShiftedPlane(int Port, EmPoint A, EmPoint B);

public static class PlanarPlaneShift
{
    /// <summary>What the box, <c>check</c> and a run say of a negative distance.</summary>
    public const string InwardOnly = "The plane moves into the line only.";

    /// <summary>
    /// The shifts <paramref name="ports"/> state, judged against <paramref name="drawn"/> (the artwork before any feed lead).
    /// Nothing is said when no port states one.
    /// </summary>
    public static PlanarPlaneShiftCheck Check(PlanarProblem drawn, IReadOnlyList<PlanarPort> ports, bool deembed = true,
                                              PlanarCalibrationSettings? calibration = null,
                                              SurfaceMesher.PlanarLengthFormat? lengthFormat = null)
    {
        ArgumentNullException.ThrowIfNull(drawn);
        ArgumentNullException.ThrowIfNull(ports);
        if (ports.All(p => p.PlaneShiftM == 0)) return PlanarPlaneShiftCheck.None;

        var fmt = lengthFormat ?? SurfaceMesher.DefaultLengthFormat;
        var cal = calibration ?? PlanarCalibrationSettings.Default;
        var findings = new List<EmFinding>();
        var warnings = new List<string>();

        foreach (var port in ports)
        {
            double shift = port.PlaneShiftM;
            if (shift == 0) continue;
            if (!double.IsFinite(shift) || shift < 0)
                return No($"Port {port.Number}'s De-embed distance is {(double.IsFinite(shift) ? "-" + fmt(-shift) : "not a number")}. {InwardOnly}");
            if (NoLine(port, deembed) is { } why) return No(NoLineRefusal(port.Number, shift, why, fmt));

            findings.Add($"Port {port.Number}'s reference plane is {fmt(shift)} into its line from the drawn edge: that length of " +
                         "the port's own line is taken off the answer.");
            if (Walk(drawn, ports, port, shift, cal, fmt, Warn) is { } ends) return No(ends);
        }
        if (UnequalGroup(drawn, ports, cal, fmt) is { } apart) return No(apart);
        return new(null, findings, warnings);

        void Warn(string text)
        {
            warnings.Add(text);
            findings.Add(EmFinding.Warn(text));
        }

        static PlanarPlaneShiftCheck No(string why) => new(why, [], []);
    }

    /// <summary>The refusal for a moved plane at a port the feed extension declined to calibrate
    /// (<see cref="PlanarFeedExtensionResult.NotDeembedded"/>), or null.</summary>
    public static string? DeclinedRefusal(IReadOnlyList<PlanarPort> ports, IReadOnlySet<int> notDeembedded,
                                          SurfaceMesher.PlanarLengthFormat? lengthFormat = null) =>
        ports.FirstOrDefault(p => p.PlaneShiftM != 0 && notDeembedded.Contains(p.Number)) is { } port
            ? NoLineRefusal(port.Number, port.PlaneShiftM, "its feed cannot be calibrated where it is drawn",
                            lengthFormat ?? SurfaceMesher.DefaultLengthFormat)
            : null;

    /// <summary>The refusal for a port that is not de-embedded, whatever the reason.</summary>
    internal static string NoLineRefusal(int number, double shiftM, string why, SurfaceMesher.PlanarLengthFormat fmt) =>
        $"Port {number}'s reference plane is moved {fmt(shiftM)} into its line, and {why}, so no line was measured there to take " +
        $"off. Clear port {number}'s De-embed distance, or make it a calibrated edge port.";

    /// <summary>The refusal for ports calibrated as one group whose planes move by different amounts: the group's rows are modes,
    /// and a mode has one length.</summary>
    internal static string UnequalRefusal(IEnumerable<int> group, (int Number, double ShiftM) one, (int Number, double ShiftM) other,
                                          SurfaceMesher.PlanarLengthFormat fmt)
    {
        string Moved(double m) => m > 0 ? $"is moved {fmt(m)}" : "is not moved";
        return $"Ports {string.Join(", ", group)} are calibrated together, so their reference planes move together: " +
               $"port {one.Number} {Moved(one.ShiftM)} and port {other.Number} {Moved(other.ShiftM)}. Give them the same De-embed distance.";
    }

    /// <summary>
    /// <see cref="UnequalRefusal"/> read off the artwork, or null. The ports are those <c>TryFormCalibrationGroup</c> takes as one
    /// group: calibrated edge ports on one level and one side whose drawn ends are level, each nearer the next than the driven
    /// clearance with no other metal between. The run asks again of its mesh; a group only the mesh can see is refused there.
    /// </summary>
    private static string? UnequalGroup(PlanarProblem drawn, IReadOnlyList<PlanarPort> ports, PlanarCalibrationSettings cal,
                                        SurfaceMesher.PlanarLengthFormat fmt)
    {
        if (!cal.IncludeDrivenGroups) return null;
        double clearM = cal.DrivenNeighbourClearanceHeights * drawn.Slab.HeightM;
        double sameM = PlanarSolve.GroupPeelToleranceFraction * cal.EndRunHeights * drawn.Slab.HeightM;

        var faces = new List<(PlanarPort Port, Face At)>();
        foreach (var port in ports)
            if (NoLine(port, deembed: true) is null && !port.IsConductorReferenced && FaceOf(drawn, port) is { } f) faces.Add((port, f));

        foreach (var side in faces.GroupBy(f => (f.At.Level, f.At.AlongX, f.At.Dir)))
        {
            var left = side.OrderBy(f => f.At.A).ToList();
            while (left.Count > 0)
            {
                double edge = left[0].At.Edge;
                var level = left.Where(f => Math.Abs(f.At.Edge - edge) <= 1e-9 * Math.Max(1.0, Math.Abs(edge))).ToList();
                left = [.. left.Except(level)];

                var polys = drawn.Layers[side.Key.Level].Polygons;
                var metal = Across(polys, side.Key.AlongX, edge + side.Key.Dir * FaceProbe * Extent(polys));
                for (int i = 0; i < level.Count;)
                {
                    int j = i + 1;
                    while (j < level.Count && level[j].At.A - level[j - 1].At.B < clearM &&
                           !metal.Any(m => m.A > level[j - 1].At.B && m.B < level[j].At.A)) j++;
                    var group = level.GetRange(i, j - i);
                    i = j;
                    // A larger group is refused by the run for its size, whatever its planes.
                    if (group.Count < 2 || group.Count > cal.MaxCalibrationGroupSize) continue;
                    var one = group[0].Port;
                    if (group.Find(g => Math.Abs(g.Port.PlaneShiftM - one.PlaneShiftM) > sameM).Port is { } other)
                        return UnequalRefusal(group.Select(g => g.Port.Number), (one.Number, one.PlaneShiftM), (other.Number, other.PlaneShiftM), fmt);
                }
            }
        }
        return null;
    }

    /// <summary>Why <paramref name="port"/> has no measured line, or null when it has one.</summary>
    private static string? NoLine(PlanarPort port, bool deembed) => port.Kind switch
    {
        PlanarPortKind.Internal         => "it is an internal port, which is not calibrated",
        PlanarPortKind.InternalDeltaGap => "it is an internal delta gap, which is not calibrated",
        _ when port.Uncalibrated        => "it is an Uncalibrated Port",
        _ when !deembed                 => "port de-embedding is off in this run",
        _                               => null,
    };

    /// <summary>Each moved plane as a line across the port's own width, for the layout. A port with no shift, or on no metal, has none.</summary>
    public static IReadOnlyList<PlanarShiftedPlane> Planes(PlanarProblem drawn, IReadOnlyList<PlanarPort> ports)
    {
        var planes = new List<PlanarShiftedPlane>();
        foreach (var port in ports)
        {
            if (!(port.PlaneShiftM > 0) || FaceOf(drawn, port) is not { } f) continue;
            double s = f.Edge + f.Dir * port.PlaneShiftM;
            planes.Add(f.AlongX ? new(port.Number, new(s, f.A), new(s, f.B)) : new(port.Number, new(f.A, s), new(f.B, s)));
        }
        return planes;
    }

    /// <summary>The drawn end a port sits on: the metal just inside its edge, and the port's own width of it.</summary>
    private readonly record struct Face(int Level, bool AlongX, double Dir, double Edge, (double A, double B) Metal, double A, double B);

    private static Face? FaceOf(PlanarProblem problem, PlanarPort port)
    {
        // A port on no metal, or on metal of two levels, has its own refusal at resolution.
        if (!PlanarFeedExtension.TryLevelOf(problem, port, out int level)) return null;
        bool alongX = port.Direction == PlanarBasisDirection.X;
        double dir = port.Side is PlanarPortSide.MinX or PlanarPortSide.MinY ? 1 : -1;
        double tPort = alongX ? port.Location.Y : port.Location.X;
        var polys = problem.Layers[level].Polygons;
        if (DrawnEdge(polys, alongX, dir, tPort) is not { } edge) return null;
        if (Nearest(Across([.. polys], alongX, edge + dir * FaceProbe * Extent(polys)), (tPort, tPort)) is not { } metal) return null;
        double a = metal.A, b = metal.B;
        if (port.EdgeSpan is { } sp) (a, b) = (Math.Max(a, sp.LoM), Math.Min(b, sp.HiM));
        return b > a ? new(level, alongX, dir, edge, metal, a, b) : null;
    }

    /// <summary>How far inside the drawn edge the face is read, as a fraction of the level's extent.</summary>
    private const double FaceProbe = 1e-7;

    private static double Extent(IReadOnlyList<PlanarPolygon> polys)
    {
        double e = 0;
        foreach (var p in polys) { var (x0, y0, x1, y1) = p.Bounds(); e = Math.Max(e, Math.Max(x1 - x0, y1 - y0)); }
        return e;
    }

    // ── The walk from the drawn edge to the new plane ────────────────────────────────────────────

    /// <summary>One conductor beside the line, by the edge that faces it. Two of these are the same neighbour when they match.</summary>
    private readonly record struct Beside(int Level, int Side, double Facing, double Across, double Need);

    private readonly record struct Section((double A, double B)? Band, List<Beside> Near);

    /// <summary>Walks one port; a returned sentence is a refusal (the metal ends), a warning goes to <paramref name="warn"/>.</summary>
    private static string? Walk(PlanarProblem problem, IReadOnlyList<PlanarPort> ports, PlanarPort port, double shift,
                                PlanarCalibrationSettings cal, SurfaceMesher.PlanarLengthFormat fmt, Action<string> warn)
    {
        if (FaceOf(problem, port) is not { } at) return null;
        var (level, alongX, dir, edge, face, _, _) = at;

        double drivenM = cal.DrivenNeighbourClearanceHeights * problem.Slab.HeightM;
        double passiveM = cal.PassiveNeighbourClearanceHeights * problem.Slab.HeightM;

        double probe = 1e-7 * shift;
        var line = (at.A, at.B);
        double width = line.B - line.A;
        double tol = PlanarFeedExtension.UniformFractionOfWidth * width;

        // Only what the walk can meet: the band it crosses, and the clearance either side.
        double reach = Math.Max(drivenM, passiveM);
        double sLo = Math.Min(edge, edge + dir * shift), sHi = Math.Max(edge, edge + dir * shift);
        double tLo = line.A - reach, tHi = line.B + reach;
        var near = new List<(int Level, PlanarPolygon Poly, double Need)>();
        var stations = new SortedSet<double> { 0, shift };
        for (int lv = 0; lv < problem.Layers.Count; lv++)
            foreach (var poly in problem.Layers[lv].Polygons)
            {
                var (x0, y0, x1, y1) = poly.Bounds();
                var (ps0, ps1, pt0, pt1) = alongX ? (x0, x1, y0, y1) : (y0, y1, x0, x1);
                if (ps1 < sLo || ps0 > sHi || pt1 < tLo || pt0 > tHi) continue;
                near.Add((lv, poly, PlanarFeedExtension.CarriesAPort(problem, poly, lv, ports) ? drivenM : passiveM));
                foreach (var ring in poly.HoleRings.Prepend(poly.Outer))
                    foreach (var v in ring)
                    {
                        double d = dir * ((alongX ? v.X : v.Y) - edge), t = alongX ? v.Y : v.X;
                        if (d > 0 && d < shift && t >= tLo && t <= tHi) stations.Add(d);
                    }
            }
        var own = near.Where(n => n.Level == level).Select(n => n.Poly).ToList();

        Section At(double d, (double A, double B) before)
        {
            double s = edge + dir * d;
            var band = Nearest(Across(own, alongX, s), before);
            var list = new List<Beside>();
            foreach (var (lv, poly, need) in near)
                foreach (var (a, b) in Across([poly], alongX, s))
                {
                    if (a >= line.A - tol && b <= line.B + tol) continue;                                       // in the line's own width
                    if (lv == level && band is { } own0 && a >= own0.A - tol && b <= own0.B + tol) continue;      // the line itself
                    if (a < line.A && line.A - Math.Min(b, line.A) < need) list.Add(new(lv, -1, Math.Min(b, line.A), line.A - Math.Min(b, line.A), need));
                    if (b > line.B && Math.Max(a, line.B) - line.B < need) list.Add(new(lv, +1, Math.Max(a, line.B), Math.Max(a, line.B) - line.B, need));
                }
            return new(band, list);
        }

        bool Same(Beside x, Beside y) => x.Level == y.Level && x.Side == y.Side && Math.Abs(x.Facing - y.Facing) <= tol;
        bool Uniform(Section q) => q.Band is { } b && Math.Abs(b.A - line.A) <= tol && Math.Abs(b.B - line.B) <= tol;

        var atEdge = At(probe, face);
        bool Unchanged(Section q) => q.Near.All(n => atEdge.Near.Any(e => Same(n, e))) && atEdge.Near.All(e => q.Near.Any(n => Same(n, e)));

        double? changedAt = null, besideAt = null;
        var band = face;
        var stops = stations.ToArray();
        for (int i = 0; i + 1 < stops.Length; i++)
        {
            double d0 = stops[i], d1 = stops[i + 1], eps = Math.Min(probe, 0.25 * (d1 - d0));
            if (d1 - d0 < 1e-9 * shift) continue;
            foreach (double d in new[] { d0 + eps, d1 - eps })
            {
                double good = d == d0 + eps ? d0 : d0 + eps;
                var q = At(d, band);
                if (changedAt is null && besideAt is null && !Unchanged(q))
                {
                    besideAt = First(good, d, z => !Unchanged(At(z, band)));
                    WarnBeside(besideAt.Value, q);
                }
                if (changedAt is null && !Uniform(q) && q.Band is not null)
                {
                    changedAt = First(good, d, z => !Uniform(At(z, band)));
                    warn($"Port {port.Number}'s plane is {fmt(shift)} into its line, and the line changes {fmt(changedAt.Value)} in: its " +
                         $"width changes there, it turns, or another line joins it. Over the last {fmt(shift - changedAt.Value)} the answer " +
                         "takes off the port's own line, not the metal that is drawn.");
                }
                if (q.Band is null)
                {
                    double end = First(good, d, z => At(z, band).Band is null);
                    if (Turned(changedAt, end)) return null;
                    return $"Port {port.Number}'s reference plane is moved {fmt(shift)} into its line, and the metal ahead of the port ends " +
                           $"{fmt(end)} in: there is no line past that to take off. Give it a shorter De-embed distance.";
                }
                band = q.Band.Value;
            }
        }
        return null;

        // Straight ahead the metal of a bend ends too, at the bend's outer edge, but the line goes on to one side. There the
        // metal reaches further sideways than the stretch it was met over; a line that merely ends in a wider piece does not.
        bool Turned(double? since, double end)
        {
            if (since is not { } from) return false;
            double low = line.A - band.A, high = band.B - line.B;
            return Math.Max(low, high) > end - from && Math.Min(low, high) <= tol;
        }

        void WarnBeside(double at, Section q)
        {
            var fresh = q.Near.Where(n => !atEdge.Near.Any(e => Same(n, e))).OrderBy(n => n.Across / n.Need).ToList();
            string what = fresh.Count > 0
                ? $"other metal comes within {fmt(fresh[0].Across)} of the line {fmt(at)} in, closer than the {fmt(fresh[0].Need)} the " +
                  "calibration needs clear"
                : $"the metal beside the line at the port ends {fmt(at)} in";
            warn($"Port {port.Number}'s plane is {fmt(shift)} into its line, and {what}. The line has a different impedance there: over the " +
                 $"last {fmt(shift - at)} the answer takes off the port's own line, not the metal that is drawn.");
        }
    }

    /// <summary>The first distance in (<paramref name="good"/>, <paramref name="bad"/>] at which <paramref name="fails"/> holds.</summary>
    private static double First(double good, double bad, Func<double, bool> fails)
    {
        if (fails(good + 1e-3 * (bad - good))) return good;
        for (int k = 0; k < 40; k++)
        {
            double mid = 0.5 * (good + bad);
            if (fails(mid)) bad = mid; else good = mid;
        }
        return bad;
    }

    /// <summary>The outermost metal met marching in from the port's side along its own line.</summary>
    private static double? DrawnEdge(IReadOnlyList<PlanarPolygon> polys, bool alongX, double dir, double t)
    {
        double? edge = null;
        foreach (var poly in polys)
        {
            var (x0, y0, x1, y1) = poly.Bounds();
            double tol = 1e-9 * Math.Max(Math.Max(x1 - x0, y1 - y0), 1e-12);
            foreach (var (a, b) in PlanarFeedExtension.RunsAlong(poly, alongX, t, tol))
            {
                double outer = dir > 0 ? a : b;
                if (edge is not { } e || dir * outer < dir * e) edge = outer;
            }
        }
        return edge;
    }

    /// <summary>The metal's spans across the line at station <paramref name="s"/>, holes taken out and touching pieces joined.</summary>
    private static List<(double A, double B)> Across(IReadOnlyList<PlanarPolygon> polys, bool alongX, double s)
    {
        var spans = new List<(double A, double B)>();
        foreach (var poly in polys)
        {
            var cuts = new List<double>();
            foreach (var ring in poly.HoleRings.Prepend(poly.Outer))
                for (int i = 0; i < ring.Count; i++)
                {
                    var p = ring[i]; var q = ring[(i + 1) % ring.Count];
                    var (ps, pt, qs, qt) = alongX ? (p.X, p.Y, q.X, q.Y) : (p.Y, p.X, q.Y, q.X);
                    if (ps > s != qs > s) cuts.Add(pt + (qt - pt) * (s - ps) / (qs - ps));
                }
            cuts.Sort();
            for (int i = 0; i + 1 < cuts.Count; i += 2) if (cuts[i + 1] > cuts[i]) spans.Add((cuts[i], cuts[i + 1]));
        }
        spans.Sort();
        var joined = new List<(double A, double B)>();
        foreach (var (a, b) in spans)
            if (joined.Count > 0 && a <= joined[^1].B + 1e-9 * (b - a)) joined[^1] = (joined[^1].A, Math.Max(joined[^1].B, b));
            else joined.Add((a, b));
        return joined;
    }

    /// <summary>The span that carries on from <paramref name="before"/>: the one overlapping it most, or null when none does.</summary>
    private static (double A, double B)? Nearest(List<(double A, double B)> spans, (double A, double B) before)
    {
        (double, double)? best = null;
        double most = -1;
        foreach (var (a, b) in spans)
        {
            double over = Math.Min(b, before.B) - Math.Max(a, before.A);
            if (over >= 0 && over > most) { most = over; best = (a, b); }
        }
        return best;
    }
}

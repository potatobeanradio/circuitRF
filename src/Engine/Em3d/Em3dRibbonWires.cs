// A bond wire as a thin upright ribbon, for the finite-element solvers.
//
// A round wire costs a mesh some 500 tetrahedra and forty faces, so a power package with two hundred of them cannot be meshed on
// an ordinary computer. A loop lies in one upright plane, and in that plane it is one flat polygon: a conductor sheet.
//
// THE WIDTH IS WHAT MAKES IT THE SAME WIRE. A strip of width 4a, alone, has the inductance of a round wire of radius a. In a row at
// pitch p the neighbours squeeze the field between the strips, and the strip that is equal to the wire is narrower: mapping one
// period by sin(πz/p) turns an upright strip of half width c into a slit of conformal radius sinh(πc/p)/2, and the wire into one of
// πa/p, so
//
//     width = 2c = (2p/π)·asinh(2πa/p)        → 4a as p → ∞
//
// ITS LOSS IS NOT THE SAME BY ITSELF. The current crowds into a strip's two edges, so a ribbon of the wire's own metal is 1.2 times
// as resistive as the wire in a close row and 1.75 times in an open one. The ribbon's metal is therefore twice as conductive, which
// is 1/√2 of the RF resistance: within 10 % of round wires in a close row, 35 % in an open one. It is also half as thick as the
// round section's area over the width, so the resistance at 0 Hz is the wire's exactly.

namespace CircuitRF.Engine.Em3d;

/// <summary>What a finite-element run makes of a bond wire.</summary>
public enum Em3dBondWires
{
    /// <summary>As drawn: the wire's own section, a hexagon unless the wire says round, swept along its loop.</summary>
    Round,
    /// <summary>Ribbon per wire: a thin upright ribbon with the wire's inductance and resistance: far fewer elements.</summary>
    Ribbon,
    /// <summary>Ribbon per array: each row of wires as one sheet over its whole width, which carries what a row of round wires adds to a sheet (<see cref="Em3dWireRow"/>); a wire
    /// alone, or one that wires of another row pass beside, as a ribbon. The fewest elements, and the least error on a coarse mesh.</summary>
    Row,
    /// <summary>Left out: for a search for what the metal round the wires resonates at.</summary>
    None,
}

/// <summary>The row of round wires a sheet stands for: its surface impedance is the wires' own, and the inductance of the field that goes round each of them.</summary>
public sealed record Em3dWireRow(double PitchM, double DiameterM)
{
    /// <summary>The sheet's width for each wire, m: the wires' resistance is on this. Less than the pitch where the sheet ends at its outer wires, because a wire
    /// of another row stands beside them: a pair's sheet has 0.6 of it, and on the pitch it was 1.7 times too resistive.</summary>
    public double ShareM { get; init; } = PitchM;

    /// <summary>A row of wires of diameter d at pitch p against a sheet in its place: (μ0·p/2π)·ln(p/πd), H per square. Closer wires are a thick
    /// sheet, a hundredth lower than the thin one; a sheet of negative inductance would resonate by itself on a fine mesh, so theirs is none.</summary>
    public double InductanceH => 2e-7 * ShareM * Math.Max(0, Math.Log(PitchM / (Math.PI * DiameterM)));

    /// <summary>How far past its outer wire the sheet reaches, m, for the inductance of a row of any number of wires over ground to be the wires' own:
    /// fitted to rows of 2 to 34 wires at 2 to 12 diameters' pitch, within 1 %.</summary>
    public double OverhangM => PitchM / 2 * Math.Max(0, 1 - 0.42 * Math.Pow(Math.PI * DiameterM / PitchM, 0.85));
}

/// <summary>A bond wire solved as part of a sheet: where its feet stand and its resistance at 0 Hz.</summary>
public sealed record Em3dWireLink(string Name, Point3 Start, Point3 End, double Ohms);

public static class Em3dRibbonWires
{
    // how many times the wire's conductivity gives a ribbon the wire's loss
    private const double Edges = 2;

    /// <summary>The width of the ribbon equal to a round wire of diameter <paramref name="d"/> in a row at <paramref name="pitch"/>
    /// (infinite: alone).</summary>
    public static double Width(double d, double pitch) =>
        double.IsFinite(pitch) && pitch > 0 ? 2 * pitch / Math.PI * Math.Asinh(Math.PI * d / pitch) : 2 * d;

    /// <summary>
    /// <paramref name="problem"/> with every bond wire a ribbon. A wire that a ribbon cannot be is left as it is: one with a ball, one
    /// whose loop is not in an upright plane, one that does not lie flat on its pads.
    /// </summary>
    public static Em3dProblem Apply(Em3dProblem problem, out string? note, bool rows = false)
    {
        note = null;
        var wires = problem.Solids.Where(s => s.Primitive is Em3dSweep).ToList();
        if (wires.Count == 0) return problem;
        var balled = problem.Solids.Select(s => s.Name).Where(n => n.Contains("/ball/", StringComparison.Ordinal))
                            .Select(n => n[..n.LastIndexOf("/ball/", StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        var flat = wires.Where(s => !balled.Contains(s.Name)).Select(s => (Solid: s, Loop: Loop.Of((Em3dSweep)s.Primitive)))
                        .Where(x => x.Loop is not null).ToList();
        var sheets = new Dictionary<string, Em3dSheet>(StringComparer.Ordinal);
        var inRow = new HashSet<Loop>(ReferenceEqualityComparer.Instance);
        int made = 0;
        if (rows)
            foreach (var (row, cutBefore, cutAfter) in Rows([.. flat.Select(f => f.Loop!)]))
            {
                var first = flat.First(f => ReferenceEquals(f.Loop, row[0])).Solid;
                string name = $"{first.Name}-{row.Count}";
                made++;
                foreach (var l in row) inRow.Add(l);
                foreach (var (piece, k) in Pieces(row, cutBefore, cutAfter, cutBefore || cutAfter ? made % 3 * 0.05 * row[0].Diameter : 0).Select((x, k) => (x, k)))
                    sheets[$"{name}/{k + 1}"] = new Em3dSheet($"{name}/{k + 1}", first.Material, piece.Outline, [], 0, Math.PI * row[0].Diameter * row[0].Diameter / 4 / piece.Row.ShareM, first.Order)
                        { Frame = piece.Frame, OneSided = true, Wires = piece.Row };
            }
        foreach (var (solid, loop) in flat.Where(f => !inRow.Contains(f.Loop!)))
        {
            double pitch = loop!.Pitch(flat.Select(f => f.Loop!));
            double width = Width(loop.Diameter, pitch);
            if (loop.Outline(width / 2) is not { } outline) continue;
            sheets[solid.Name] = new Em3dSheet(solid.Name, solid.Material, outline, [], 0, Math.PI * loop.Diameter * loop.Diameter / 4 / width, solid.Order)
            {
                Frame = new Em3dPlaneFrame(loop.Origin, loop.Along, new Point3(0, 0, 1)),
            };
        }
        // metals of their own, more conductive than the wires' (see above); a problem whose materials do not hold the wire's keeps the wire's
        var metals = problem.Materials.Where(m => sheets.Values.Any(s => s.Wires is null && s.Material == m.Name)).ToDictionary(m => m.Name, m => m with { Name = m.Name + " (ribbon)", SigmaSm = m.SigmaSm * Edges });
        foreach (var (name, s) in sheets.ToList())
            if (s.Wires is null && metals.TryGetValue(s.Material, out var metal)) sheets[name] = s with { Material = metal.Name, ThicknessM = s.ThicknessM / Edges };
        var flattened = flat.Where(f => inRow.Contains(f.Loop!) || sheets.ContainsKey(f.Solid.Name)).ToList();
        var regions = Regions(flattened.Select(f => f.Solid.Primitive), problem.MeshRegions, made > 0);
        int round = wires.Count - flattened.Count, ribbons = flattened.Count - inRow.Count;
        var gone = flattened.Select(f => f.Solid.Name).ToHashSet(StringComparer.Ordinal);
        var sigma = problem.Materials.ToDictionary(m => m.Name, m => m.SigmaSm, StringComparer.Ordinal);
        note = (inRow.Count == 0 ? "" : $"{inRow.Count} bond wire(s) are solved as {made} ribbon(s), one for each array, with the array's own inductance and resistance (Ribbon per array). ")
             + (ribbons == 0 ? "" : $"{ribbons} bond wire(s) are solved as upright ribbons of the same inductance and resistance ({(rows ? "Ribbon per array: wires alone or between those of another array" : "Ribbon per wire")}).")
             + (regions.Count == 0 ? "" : $" The mesh is at most {(regions.Max(r => r.SizeM) * 1e3).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} mm around them, in {regions.Count} region(s); a mesh region drawn over wires is used instead.")
             + (round == 0 ? "" : $"{(sheets.Count == 0 ? "" : " ")}{round} stay as drawn: a ball end, or a loop that is not in one upright plane.");
        return sheets.Count == 0 ? problem : problem with
        {
            Solids = [.. problem.Solids.Where(s => !gone.Contains(s.Name))],
            WireLinks = [.. problem.WireLinks, .. flattened.Select(f => f.Loop!.Link(f.Solid.Name, sigma.GetValueOrDefault(f.Solid.Material)))],
            Sheets = [.. problem.Sheets, .. sheets.Values],
            MeshRegions = [.. problem.MeshRegions, .. regions],
            Materials = [.. problem.Materials, .. metals.Values],
        };
    }

    /// <summary><paramref name="problem"/> at 0 Hz with its bond wires not meshed: each a resistor between its feet. A wire a ribbon cannot be stays a
    /// solid; the same problem when that is all of them.</summary>
    public static Em3dProblem AsLinks(Em3dProblem problem)
    {
        var balled = problem.Solids.Select(s => s.Name).Where(n => n.Contains("/ball/", StringComparison.Ordinal))
                            .Select(n => n[..n.LastIndexOf("/ball/", StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        var sigma = problem.Materials.ToDictionary(m => m.Name, m => m.SigmaSm, StringComparer.Ordinal);
        var links = new Dictionary<string, Em3dWireLink>(StringComparer.Ordinal);
        foreach (var s in problem.Solids)
            if (s.Primitive is Em3dSweep w && !balled.Contains(s.Name) && Loop.Of(w) is { } loop) links[s.Name] = loop.Link(s.Name, sigma.GetValueOrDefault(s.Material));
        return links.Count == 0 ? problem : problem with
        {
            Solids = [.. problem.Solids.Where(s => !links.ContainsKey(s.Name))],
            WireLinks = [.. problem.WireLinks, .. links.Values],
        };
    }

    // ── rows ────────────────────────────────────────────────────────────────

    /// <summary>The wires that make one sheet: side by side, of one loop, no wire of another row between them; and whether such a wire is what ends
    /// the row, before its first and after its last.</summary>
    private static List<(List<Loop> Row, bool CutBefore, bool CutAfter)> Rows(IReadOnlyList<Loop> loops)
    {
        // each wire's neighbour on its left, its own direction as every wire's of the row
        var next = new Dictionary<Loop, Loop>(ReferenceEqualityComparer.Instance);
        var (before, after) = (new HashSet<Loop>(ReferenceEqualityComparer.Instance), new HashSet<Loop>(ReferenceEqualityComparer.Instance));
        foreach (var a in loops)
        {
            var b = loops.Select(o => (Loop: o, Off: a.Beside(o))).Where(x => x.Off > 0).OrderBy(x => x.Off).FirstOrDefault().Loop;
            if (b is null) continue;
            if (loops.Any(c => !ReferenceEquals(c, a) && !ReferenceEquals(c, b) && Crosses(c, a, b))) { after.Add(a); before.Add(b); }
            else next[a] = b;
        }
        var led = next.Values.ToHashSet<Loop>(ReferenceEqualityComparer.Instance);
        var rows = new List<(List<Loop>, bool, bool)>();
        foreach (var start in next.Keys.Where(l => !led.Contains(l)))
        {
            var row = new List<Loop> { start };
            while (next.TryGetValue(row[^1], out var n)) row.Add(n);
            rows.Add((row, before.Contains(start), after.Contains(row[^1])));
        }
        return rows;
    }

    /// <summary>A row's sheet: a flat piece for each step of the loop, or two where the wires fan out.</summary>
    private static IEnumerable<(IReadOnlyList<Point2> Outline, Em3dPlaneFrame Frame, Em3dWireRow Row)> Pieces(List<Loop> row, bool cutBefore, bool cutAfter, double lift)
    {
        var (a, b) = (row[0].Standing(), row[^1].Standing());
        int n = row.Count;
        // sheets beside each other in one plane leave the mesher tetrahedra of no volume across the gap, so neighbours stand a few micrometres apart in height
        (a, b) = (Lifted(a), Lifted(b));
        IReadOnlyList<Point3> Lifted(IReadOnlyList<Point3> p) => [.. p.Select((q, i) => i == 0 || i == p.Count - 1 ? q : q with { Z = q.Z + lift })];
        double Pitch(int i) => Apart(a[i], b[i]) / (n - 1);
        var (left, right) = (new Point3[a.Count], new Point3[a.Count]);
        for (int i = 0; i < a.Count; i++)
        {
            double past = new Em3dWireRow(Pitch(i), row[0].Diameter).OverhangM / (Pitch(i) * (n - 1));
            // no farther than its wires where another row's wire stands in the gap: a slit of a few micrometres costs elements and gives nothing
            left[i] = Along(a[i], b[i], cutBefore ? 0 : -past);
            right[i] = Along(a[i], b[i], cutAfter ? 1 : 1 + past);
        }
        for (int i = 0; i + 1 < a.Count; i++)
        {
            var own = new Em3dWireRow((Pitch(i) + Pitch(i + 1)) / 2, row[0].Diameter) { ShareM = (Apart(left[i], right[i]) + Apart(left[i + 1], right[i + 1])) / 2 / n };
            if (Flat(left[i], left[i + 1], right[i + 1], right[i]) is { } whole) yield return (whole.Outline, whole.Frame, own);
            else
                foreach (var half in new[] { Flat(left[i], left[i + 1], right[i + 1]), Flat(left[i], right[i + 1], right[i]) })
                    if (half is { } piece) yield return (piece.Outline, piece.Frame, own);
        }

        static double Apart(Point3 p, Point3 q) => Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y) + (q.Z - p.Z) * (q.Z - p.Z));
        static Point3 Along(Point3 p, Point3 q, double t) => new(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t, p.Z + (q.Z - p.Z) * t);
    }

    /// <summary>Corners in one plane as a sheet's outline and frame; null when they are not.</summary>
    private static (IReadOnlyList<Point2> Outline, Em3dPlaneFrame Frame)? Flat(params Point3[] p)
    {
        var u = Unit(Less(p[1], p[0]));
        var n = Unit(Cross(u, Less(p[^1], p[0])));
        var v = Cross(n, u);
        if (p.Any(q => Math.Abs(Dot(Less(q, p[0]), n)) > 1e-10)) return null;
        return ([.. p.Select(q => new Point2(Dot(Less(q, p[0]), u), Dot(Less(q, p[0]), v)))], new Em3dPlaneFrame(p[0], u, v));
    }

    /// <summary>Whether wire <paramref name="c"/> passes between two wires of a row, through the sheet they would make.</summary>
    private static bool Crosses(Loop c, Loop a, Loop b)
    {
        var (p, q, w) = (a.Standing(), b.Standing(), c.Standing());
        for (int i = 0; i + 1 < p.Count; i++)
            for (int k = 0; k + 1 < w.Count; k++)
                if (Through(w[k], w[k + 1], p[i], p[i + 1], q[i + 1]) || Through(w[k], w[k + 1], p[i], q[i + 1], q[i])) return true;
        // side by side on one pad, and so between them without passing through
        return Between(w[0]) || Between(w[^1]);

        bool Between(Point3 f) => new[] { 0, p.Count - 1 }.Any(i =>
        {
            var d = Less(q[i], p[i]);
            double t = Dot(Less(f, p[i]), d) / Dot(d, d);
            var off = Less(f, new Point3(p[i].X + d.X * t, p[i].Y + d.Y * t, f.Z));
            return t is > 0 and < 1 && Math.Abs(f.Z - p[i].Z) < a.Diameter && Dot(off, off) < a.Diameter * a.Diameter;
        });
    }

    private static bool Through(Point3 s, Point3 e, Point3 a, Point3 b, Point3 c)
    {
        var (d, ab, ac) = (Less(e, s), Less(b, a), Less(c, a));
        var h = Cross(d, ac);
        double det = Dot(ab, h);
        if (Math.Abs(det) <= 1e-6 * Math.Sqrt(Dot(d, d) * Dot(ab, ab) * Dot(ac, ac))) return false;      // along the sheet, as every other wire of the row
        var o = Less(s, a);
        double u = Dot(o, h) / det;
        var g = Cross(o, ab);
        double v = Dot(d, g) / det, t = Dot(ac, g) / det;
        return u >= 0 && v >= 0 && u + v <= 1 && t is >= 0 and <= 1;
    }

    private static Point3 Less(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static double Dot(Point3 a, Point3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static Point3 Cross(Point3 a, Point3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    private static Point3 Unit(Point3 a) { double l = Math.Sqrt(Dot(a, a)); return new(a.X / l, a.Y / l, a.Z / l); }

    // the elements around the wires, in wire diameters. On a power package's rows, against a fine mesh: the mutual inductance of a gate row and a drain row
    // 4 % low instead of 6, self inductance 6 to 7 % low instead of 7 to 8, for a fifth more elements in the package; three quarters of the size adds two fifths
    private const double Around = 16;

    // and around rows, in the height of the loops, a region for each height: eight 2 mil wires 1 mm high, against a mesh of a fifth of it, are 2 % low in inductance at four tenths and
    // 8 % at eight. Rows, ribbons and round wires agree to 0.5 % on a fine mesh, so it is the mesh that makes a coarse one low
    private const double Round = 0.4;

    /// <summary>
    /// A mesh region over each group of wires. Rows standing within a loop's height of each other are one group, so a gate row and the drain row across the
    /// die are meshed as one field and keep their mutual inductance. A group that <paramref name="drawn"/> reaches is left to it.
    /// </summary>
    private static List<Em3dMeshRegion> Regions(IEnumerable<Em3dPrimitive> wires, IReadOnlyList<Em3dMeshRegion> drawn, bool sized)
    {
        var groups = wires.OfType<Em3dSweep>().Select(w => (Lo: Least(w.Path), Hi: Most(w.Path), D: w.Diameter, Loop: Most(w.Path).Z - Math.Max(w.Path[0].Z, w.Path[^1].Z))).ToList();
        for (bool joined = true; joined;)
        {
            joined = false;
            for (int i = 0; i < groups.Count && !joined; i++)
                for (int j = i + 1; j < groups.Count && !joined; j++)
                {
                    var (a, b) = (groups[i], groups[j]);
                    double reach = Math.Max(a.Hi.Z - a.Lo.Z, b.Hi.Z - b.Lo.Z);
                    if (sized && Math.Abs(a.Loop - b.Loop) > 0.2 * Math.Max(a.Loop, b.Loop)) continue;      // a low loop's small elements stay round it
                    if (Apart(a.Lo.X, a.Hi.X, b.Lo.X, b.Hi.X) > reach || Apart(a.Lo.Y, a.Hi.Y, b.Lo.Y, b.Hi.Y) > reach) continue;
                    groups[i] = (Least([a.Lo, b.Lo]), Most([a.Hi, b.Hi]), Math.Max(a.D, b.D), Math.Min(a.Loop, b.Loop));
                    groups.RemoveAt(j);
                    joined = true;
                }
        }
        // out from the wires by four diameters, and coarser threefold a step beyond
        return [.. groups.Select((g, i) => new Em3dMeshRegion($"Bond wires {i + 1}", new(g.Lo.X - 4 * g.D, g.Lo.Y - 4 * g.D, g.Lo.Z - 4 * g.D), new(g.Hi.X + 4 * g.D, g.Hi.Y + 4 * g.D, g.Hi.Z + 4 * g.D), sized ? Math.Min(Around, Math.Max(6, Round * g.Loop / g.D)) * g.D : Around * g.D, 3))
            .Where(r => !drawn.Any(d => Apart(d.Min.X, d.Max.X, r.Min.X, r.Max.X) <= 0 && Apart(d.Min.Y, d.Max.Y, r.Min.Y, r.Max.Y) <= 0 && Apart(d.Min.Z, d.Max.Z, r.Min.Z, r.Max.Z) <= 0))];

        static double Apart(double lo1, double hi1, double lo2, double hi2) => Math.Max(lo1 - hi2, lo2 - hi1);
        static Point3 Least(IReadOnlyList<Point3> p) => new(p.Min(q => q.X), p.Min(q => q.Y), p.Min(q => q.Z));
        static Point3 Most(IReadOnlyList<Point3> p) => new(p.Max(q => q.X), p.Max(q => q.Y), p.Max(q => q.Z));
    }

    /// <summary>A wire's loop in its own upright plane: <see cref="Path"/> is (distance along, height).</summary>
    private sealed record Loop(Point3 Origin, Point3 Along, IReadOnlyList<Point2> Path, double Diameter, double StartPad, double EndPad)
    {
        private double Length => Path[^1].X;
        private double Top => Path.Max(p => p.Y);

        /// <summary>The wire's axis.</summary>
        public IReadOnlyList<Point3> World { get; } = [.. Path.Select(p => new Point3(Origin.X + p.X * Along.X, Origin.Y + p.X * Along.Y, p.Y))];

        /// <summary>Its axis between its feet, from pad to pad.</summary>
        public IReadOnlyList<Point3> Standing() => [World[1] with { Z = StartPad }, .. World.Skip(2).Take(Path.Count - 4), World[^2] with { Z = EndPad }];

        public Em3dWireLink Link(string name, double sigma)
        {
            double l = 0;
            for (int i = 2; i < Path.Count - 1; i++) l += Math.Sqrt(Math.Pow(Path[i].X - Path[i - 1].X, 2) + Math.Pow(Path[i].Y - Path[i - 1].Y, 2));
            var s = Standing();
            return new(name, s[0], s[^1], sigma > 0 && double.IsFinite(sigma) ? l / (sigma * Math.PI * Diameter * Diameter / 4) : 0);
        }

        /// <summary>How far <paramref name="o"/> stands to this wire's left when the two are one loop side by side, running the same way; 0 when they are not.</summary>
        public double Beside(Loop o)
        {
            if (ReferenceEquals(o, this) || o.Path.Count != Path.Count || o.Along.X * Along.X + o.Along.Y * Along.Y < 0.99 || Math.Abs(o.Diameter - Diameter) > 0.01 * Diameter) return 0;
            double Side(Point3 p, Point3 q, out double along) { double dx = q.X - p.X, dy = q.Y - p.Y; along = dx * Along.X + dy * Along.Y; return dx * -Along.Y + dy * Along.X; }
            double at = Side(World[0], o.World[0], out double off), to = Side(World[^1], o.World[^1], out double offTo);
            double most = Math.Min(16 * Diameter, Top - Math.Min(StartPad, EndPad));      // wires farther apart than their loop is high are no sheet
            if (at < 0.5 * Diameter || to < 0.5 * Diameter || Math.Max(at, to) > most || Math.Max(Math.Abs(off), Math.Abs(offTo)) > 0.02 * Length) return 0;
            for (int i = 0; i < Path.Count; i++) if (Math.Abs(o.World[i].Z - World[i].Z) > 0.5 * Diameter) return 0;
            return (at + to) / 2;
        }

        public static Loop? Of(Em3dSweep w)
        {
            var (a, b) = (w.Path[0], w.Path[^1]);
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (w.Path.Count < 4 || len < w.Diameter) return null;
            var u = new Point3(dx / len, dy / len, 0);
            // in one upright plane, and flat on the pad at both ends
            if (w.Path.Any(p => Math.Abs((p.X - a.X) * u.Y - (p.Y - a.Y) * u.X) > 1e-3 * w.Diameter)) return null;
            if (Math.Abs(w.Path[1].Z - a.Z) > 1e-3 * w.Diameter || Math.Abs(w.Path[^2].Z - b.Z) > 1e-3 * w.Diameter) return null;
            var path = w.Path.Select(p => new Point2((p.X - a.X) * u.X + (p.Y - a.Y) * u.Y, p.Z)).ToList();
            // forward all the way, or straight up and down: a loop rises from its ball before it turns
            for (int i = 1; i < path.Count; i++) if (path[i].X < path[i - 1].X && !Upright(path, i) || path[i] == path[i - 1]) return null;
            return new Loop(new Point3(a.X, a.Y, 0), u, path, w.Diameter, w.Rings[0].Min(q => q.Z), w.Rings[^1].Min(q => q.Z));
        }

        private static bool Upright(IReadOnlyList<Point2> path, int i) => Math.Abs(path[i].X - path[i - 1].X) < 1e-9;

        /// <summary>The mean distance to the wires of the same loop either side; infinite for a wire with none.</summary>
        public double Pitch(IEnumerable<Loop> all)
        {
            double left = double.PositiveInfinity, right = double.PositiveInfinity;
            foreach (var o in all)
            {
                if (ReferenceEquals(o, this) || Math.Abs(o.Along.X * Along.Y - o.Along.Y * Along.X) > 0.02) continue;
                double dx = o.Origin.X - Origin.X, dy = o.Origin.Y - Origin.Y, across = dx * -Along.Y + dy * Along.X;
                double along = dx * Along.X + dy * Along.Y, other = o.Along.X * Along.X + o.Along.Y * Along.Y > 0 ? along : along - o.Length;
                if (Math.Abs(other) > 0.1 * Length || Math.Abs(o.Length - Length) > 0.1 * Length || Math.Abs(o.Top - Top) > Diameter) continue;
                if (across > 0.5 * Diameter) left = Math.Min(left, across);
                else if (across < -0.5 * Diameter) right = Math.Min(right, -across);
            }
            return double.IsFinite(left) && double.IsFinite(right) ? (left + right) / 2 : Math.Min(left, right);
        }

        /// <summary>The ribbon's outline, <paramref name="half"/> its width, standing on both pads; null where its bends would cross.</summary>
        public IReadOnlyList<Point2>? Outline(double half)
        {
            int n = Path.Count;
            var over = new Point2[n];
            var under = new Point2[n];
            for (int i = 0; i < n; i++)
            {
                (double X, double Y) before = Unit(Math.Max(i - 1, 0)), after = Unit(Math.Min(i, n - 2));
                double nx = -(before.Y + after.Y), ny = before.X + after.X, size = Math.Sqrt(nx * nx + ny * ny);
                (nx, ny) = (nx / size, ny / size);
                double reach = half / Math.Max(nx * -after.Y + ny * after.X, 0.25);      // a mitre
                double floor = i < 2 ? StartPad : i >= n - 2 ? EndPad : double.NegativeInfinity;
                over[i] = new Point2(Path[i].X + reach * nx, Path[i].Y + reach * ny);
                under[i] = new Point2(Path[i].X - reach * nx, Math.Max(Path[i].Y - reach * ny, floor));
            }
            // the feet stand on their pads for the foot's whole length
            under[0] = new Point2(Path[0].X, StartPad);
            under[^1] = new Point2(Path[^1].X, EndPad);
            under[1] = new Point2(Path[1].X + (Upright(Path, 2) ? half : 0), StartPad);
            under[^2] = new Point2(Path[^2].X - (Upright(Path, n - 2) ? half : 0), EndPad);
            for (int i = 1; i < n; i++)
                if (over[i].X <= over[i - 1].X && over[i].Y <= over[i - 1].Y || under[i].X <= under[i - 1].X && !(Upright(Path, i) && (under[i].Y - under[i - 1].Y) * (Path[i].Y - Path[i - 1].Y) > 0)) return null;
            return [.. under, .. over.Reverse()];

            (double X, double Y) Unit(int i)
            {
                double dx = Path[i + 1].X - Path[i].X, dy = Path[i + 1].Y - Path[i].Y, l = Math.Sqrt(dx * dx + dy * dy);
                return (dx / l, dy / l);
            }
        }
    }
}

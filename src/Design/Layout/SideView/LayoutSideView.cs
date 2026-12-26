// The side view of a layout: what a vertical cut through it meets, at its true heights. It is built from the solids the 3D view draws, so a
// die, a bump, a fill or a wire stands here where it stands there. Building reads the whole layout once; a cut afterwards only looks at them.

using System.Text.Json.Serialization;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.WBond;

namespace CircuitRF.Design.Layout.SideView;

/// <summary>Air is what is hollowed out of the insulators round it: a cavity, a spacer of air.</summary>
public enum SideViewKind { Air, Dielectric, Metal, Bump, Wire }

/// <summary>Where the side view cuts a layout, as the <c>.clay</c> holds it: one of the three, in DBU.</summary>
public sealed record LayoutSideCut
{
    /// <summary>Along x at this height on the layout, right across it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? Y { get; init; }

    /// <summary>Along y at this x, right across it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? X { get; init; }

    /// <summary>A drawn line: x and y of its start, x and y of its end.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long[]? Line { get; init; }
}

/// <summary>A line on the layout, metres. The view looks to its left: along +y for a line drawn along +x.</summary>
public readonly record struct SideCut(Point2 From, Point2 To)
{
    public static SideCut Horizontal(double y, double x0, double x1) => new(new(x0, y), new(x1, y));
    public static SideCut Vertical(double x, double y0, double y1) => new(new(x, y0), new(x, y1));

    public double Length => Math.Sqrt((To.X - From.X) * (To.X - From.X) + (To.Y - From.Y) * (To.Y - From.Y));
    public bool IsHorizontal => From.Y == To.Y;
    public bool IsVertical => From.X == To.X && !IsHorizontal;

    /// <summary>How far along the cut a point is, and how far to the side of it.</summary>
    public (double Along, double Off) At(double x, double y)
    {
        double l = Length, dx = (To.X - From.X) / l, dy = (To.Y - From.Y) / l;
        return ((x - From.X) * dx + (y - From.Y) * dy, (y - From.Y) * dx - (x - From.X) * dy);
    }
}

/// <summary>One thing the cut meets.</summary>
/// <param name="Rings">Its section: how far along the cut, and height over the stackup's bottom, metres. More than one is even-odd.</param>
/// <param name="Beyond">A bond wire that the cut does not meet, seen from it.</param>
public sealed record SidePiece(SideViewItem Item, IReadOnlyList<IReadOnlyList<Point2>> Rings, bool Beyond = false)
{
    /// <summary>A wire's diameter: its one ring is then the line it runs along, not an outline.</summary>
    public double Width => Item.Primitive is Em3dSweep w ? w.Diameter : 0;

    /// <summary>The stretch of a wire that is behind the cut: what is cut hides it.</summary>
    public bool Behind { get; init; }
}

/// <summary>A solid of the layout.</summary>
/// <param name="Name">Its path in the layout: <c>PKG1/D1/bump/2</c>.</param>
/// <param name="Part">The part it belongs to, empty for the layout's own.</param>
public sealed record SideViewItem(string Name, string Part, string Material, SideViewKind Kind, Em3dPrimitive Primitive, int Order,
                                  (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Box)
{
    /// <summary>The color its technology states for its material, <c>#rrggbb</c>.</summary>
    public string? Color { get; init; }

    /// <summary>The bond wire it is of: a wire's ball and its foot are solids of their own.</summary>
    public string? Wire { get; init; }
}

public sealed class LayoutSideView
{
    private LayoutSideView() { }

    public IReadOnlyList<SideViewItem> Items { get; private init; } = [];

    /// <summary>The packages, and the parts with a layout of their own, by path.</summary>
    public IReadOnlyList<string> Parts { get; private init; } = [];

    /// <summary>The top of the layout's own highest metal, over the stackup's bottom, metres: where heights are read from.</summary>
    public double ZeroM { get; private init; }

    /// <summary>Why there is nothing to show, or null.</summary>
    public string? Refusal { get; private init; }

    /// <summary>What all of it spans, metres.</summary>
    public (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Box { get; private init; }

    /// <summary>Reads a layout.</summary>
    /// <param name="view">The layout as it is now. It is read on the calling thread and must not change meanwhile.</param>
    /// <param name="wires">Its bond wires as they are now; null reads the <c>.wBond</c> beside it.</param>
    /// <param name="technology">Its technology as it is now; null reads it from its file.</param>
    public static LayoutSideView Build(string clayPath, LayoutView view, WBondDesign? wires, string? workspaceCws, Technology? technology = null,
                                       CancellationToken cancel = default)
    {
        const string root = "L";
        string clay = Path.GetFullPath(clayPath);
        var cache = new TechnologyCache();
        var (tech, _) = TechnologyResolver.ResolveForDocument(view.TechRef, clay, workspaceCws, cache);
        if (technology is not null && tech.ResolvedPath is { } techPath)
        {
            cache.SetLive(techPath, technology);
            (tech, _) = TechnologyResolver.ResolveForDocument(view.TechRef, clay, workspaceCws, cache);
        }
        var elaborator = new C3dElaborator(cache)
        {
            LayoutsInMemory = new Dictionary<string, LayoutView> { [clay] = view },
            WiresInMemory = wires is null ? null : new Dictionary<string, WBondDesign> { [clay] = wires },
            LayoutFiles = new HashSet<string> { clay },
        };
        var document = new C3dDocument
        {
            DbuPerMicron = view.DbuPerMicron,
            Instances = [new C3dInstance { Name = root, CellRef = clay, View = C3dInstanceView.Layout }],
        };
        var e = elaborator.Elaborate(document, Path.Combine(Path.GetDirectoryName(clay)!, "side.c3d"), workspaceCws,
                                     new C3dElaborationOptions { PadsOptional = true, Cancellation = cancel });

        string Local(string name) => name.StartsWith(root + "/", StringComparison.Ordinal) ? name[(root.Length + 1)..] : name;
        // The longest first, so a die's solid is the die's and not its package's.
        var parts = e.Parts.Concat(e.Packages.Select(p => p.Path)).Select(Local).Distinct(StringComparer.Ordinal).OrderByDescending(p => p.Length).ToList();
        var wireNames = e.Wires.Select(w => w.Name).ToList();
        var air = e.Materials.Where(m => m is { Epsr: 1, SigmaSm: 0 }).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var items = new List<SideViewItem>();
        void Add(string name, string material, SideViewKind kind, Em3dPrimitive shape, int order)
        {
            string local = Local(name), part = parts.FirstOrDefault(p => local.StartsWith(p + "/", StringComparison.Ordinal)) ?? "";
            string own = part.Length == 0 ? local : local[(part.Length + 1)..];
            string? wire = wireNames.FirstOrDefault(w => name == w || name.StartsWith(w + "/", StringComparison.Ordinal));
            var (its, plain) = e.SolidMaterials.TryGetValue(name, out var m) ? (m.Technology, m.Material) : (null, material);
            items.Add(new(local, part, plain, wire is not null ? SideViewKind.Wire : own.StartsWith("bump/", StringComparison.Ordinal) ? SideViewKind.Bump : kind,
                          shape, order, Em3dProblem.Bounds(shape)) { Wire = wire is null ? null : Local(wire), Color = its?.FindMaterial(plain)?.Color });
        }
        foreach (var s in e.Solids)
            Add(s.Name, s.Material, s.Role == Em3dRole.Conductor ? SideViewKind.Metal : s.Role == Em3dRole.Air || air.Contains(s.Material) ? SideViewKind.Air : SideViewKind.Dielectric,
                s.Primitive, s.Order);
        foreach (var s in e.Sheets)
            if (s.Frame is null) Add(s.Name, s.Material, SideViewKind.Metal, new Em3dExtrudedPolygon(s.Outline, s.Holes, s.Z, s.Z + s.ThicknessM), s.Order);

        var solid = items.Where(i => i.Kind != SideViewKind.Air).ToList();
        var box = solid.Aggregate((X0: double.PositiveInfinity, Y0: double.PositiveInfinity, Z0: double.PositiveInfinity,
                                   X1: double.NegativeInfinity, Y1: double.NegativeInfinity, Z1: double.NegativeInfinity),
            (a, i) => (Math.Min(a.X0, i.Box.X0), Math.Min(a.Y0, i.Box.Y0), Math.Min(a.Z0, i.Box.Z0), Math.Max(a.X1, i.Box.X1), Math.Max(a.Y1, i.Box.Y1), Math.Max(a.Z1, i.Box.Z1)));
        return new()
        {
            Items = items,
            Parts = [.. parts.OrderBy(p => p, StringComparer.Ordinal)],
            Box = solid.Count > 0 ? box : default,
            ZeroM = tech.Tech is { } t ? InsideParts.Bands(t).Where(b => b.Layer.Kind == StackupKind.Conductor).Select(b => b.TopNm * 1e-9).DefaultIfEmpty(0).Max() : 0,
            Refusal = solid.Count > 0 ? null : e.Refusals.Count > 0 ? e.Refusals[0] : "Nothing is drawn.",
        };
    }

    /// <summary>A cut right across the layout.</summary>
    public SideCut AlongX(double y) => SideCut.Horizontal(y, Box.X0 - Margin, Box.X1 + Margin);

    /// <inheritdoc cref="AlongX"/>
    public SideCut AlongY(double x) => SideCut.Vertical(x, Box.Y0 - Margin, Box.Y1 + Margin);

    private double Margin => 0.02 * Math.Max(Box.X1 - Box.X0, Box.Y1 - Box.Y0);

    // ── Where to cut ─────────────────────────────────────────────────────────

    /// <summary>The cut to open with: along x or y through the most bumps, then the most parts. With no bump, along the bond wires; with
    /// neither, along x through the middle of the parts, or of the layout.</summary>
    /// <param name="alongX">Only cuts along x, or only along y; null takes the better.</param>
    public SideCut DefaultCut(bool? alongX = null)
    {
        // A round bump is drawn with flat sides, so its middle comes out a few nanometers off.
        SideCut Cut(bool horizontal, double at) => horizontal ? AlongX(Math.Round(at, 7)) : AlongY(Math.Round(at, 7));

        // A pillar's cap, and the pieces of one drawn in several, are that bump's.
        var bumps = Items.Where(i => i.Kind == SideViewKind.Bump).GroupBy(i => string.Join('/', i.Name.Split('/').Take(i.Part.Split('/').Count(p => p.Length > 0) + 2)))
                         .Select(g => (g.First().Part, X: Mid(g, i => i.Box.X0, i => i.Box.X1), Y: Mid(g, i => i.Box.Y0, i => i.Box.Y1),
                                       R: Math.Min(g.Max(i => i.Box.X1) - g.Min(i => i.Box.X0), g.Max(i => i.Box.Y1) - g.Min(i => i.Box.Y0)) / 2)).ToList();
        if (bumps.Count > 0)
        {
            (int Bumps, int Parts, double Off, bool Horizontal, double At) best = default;
            foreach (bool horizontal in new[] { true, false })
            {
                if (alongX is { } only && only != horizontal) continue;
                var by = bumps.Select(b => (At: horizontal ? b.Y : b.X, b.R, b.Part)).OrderBy(b => b.At).ToList();
                double reach = by.Max(b => b.R) / 2, middle = horizontal ? (Box.Y0 + Box.Y1) / 2 : (Box.X0 + Box.X1) / 2;
                int lo = 0;
                for (int k = 0; k < by.Count; k++)
                {
                    double at = by[k].At;
                    if (k > 0 && at - by[k - 1].At < 1e-9) continue;
                    while (at - by[lo].At > reach) lo++;
                    // Well inside: a cut that only grazes a bump shows a sliver of it.
                    var met = new List<string>();
                    for (int j = lo; j < by.Count && by[j].At - at <= reach; j++) if (Math.Abs(by[j].At - at) <= by[j].R / 2) met.Add(by[j].Part);
                    var here = (met.Count, met.Distinct().Count(), -Math.Abs(at - middle), horizontal, at);
                    // Along x wins a tie, because the view then lines up with the layout.
                    if (best.Bumps == 0 || (here.Item1, here.Item2) is var a && (a.Item1 > best.Bumps || a.Item1 == best.Bumps && (a.Item2 > best.Parts
                            || a.Item2 == best.Parts && horizontal == best.Horizontal && here.Item3 > best.Off)))
                        best = here;
                }
            }
            return Cut(best.Horizontal, best.At);
        }

        var wires = Items.Where(i => i.Primitive is Em3dSweep).Select(i => (Em3dSweep)i.Primitive).ToList();
        if (wires.Count > 0)
        {
            bool x = alongX ?? wires.Sum(w => Math.Abs(w.Path[^1].X - w.Path[0].X)) >= wires.Sum(w => Math.Abs(w.Path[^1].Y - w.Path[0].Y));
            var at = wires.Select(w => x ? (w.Path[0].Y + w.Path[^1].Y) / 2 : (w.Path[0].X + w.Path[^1].X) / 2).Order().ToList();
            return Cut(x, at[at.Count / 2]);
        }
        var held = Items.Where(i => i.Part.Length > 0).ToList();
        if (held.Count == 0) held = [.. Items];
        bool level = alongX ?? true;
        double Lo(SideViewItem i) => level ? i.Box.Y0 : i.Box.X0;
        double Hi(SideViewItem i) => level ? i.Box.Y1 : i.Box.X1;
        double mid = Mid(held, Lo, Hi);
        // Between two boards there may be nothing: then through what is nearest.
        if (held.Count > 0 && At(Cut(level, mid)).Count == 0) mid = held.Select(i => (Lo(i) + Hi(i)) / 2).MinBy(at => Math.Abs(at - mid));
        return Cut(level, mid);

        static double Mid(IEnumerable<SideViewItem> of, Func<SideViewItem, double> lo, Func<SideViewItem, double> hi)
            => of.Any() ? (of.Min(lo) + of.Max(hi)) / 2 : 0;
    }

    /// <summary>How many bumps a cut meets.</summary>
    public int BumpsMet(SideCut cut) => At(cut).Where(p => p.Item.Kind == SideViewKind.Bump && !p.Item.Name.EndsWith("/cap", StringComparison.Ordinal)).Count();

    /// <summary>The heights a picture of it opens on, metres: what stands on the board and a little of the board under it, or all of a layout
    /// that nothing stands on.</summary>
    public (double Lo, double Hi) Heights()
    {
        double top = Box.Z1, lo = Items.Where(i => i.Kind != SideViewKind.Air && (i.Part.Length > 0 || i.Kind is SideViewKind.Bump or SideViewKind.Wire)).Select(i => i.Box.Z0).DefaultIfEmpty(Box.Z0).Min();
        lo = Math.Max(Box.Z0, Math.Min(lo, ZeroM) - 0.2 * (top - Math.Min(lo, ZeroM)));
        double air = 0.08 * (top - lo);
        return (lo - (lo <= Box.Z0 ? air : 0), top + 2 * air);
    }

    // ── The cut ──────────────────────────────────────────────────────────────

    /// <summary>What the cut meets, in the order to paint: insulators first, then metal, then bumps, then wires. A bond wire is drawn whole, seen
    /// from the cut, since a cut through one shows a dot; the stretch of it behind the cut comes before what is cut, and one the cut does not meet
    /// comes first of all and is <see cref="SidePiece.Beyond"/>.</summary>
    public IReadOnlyList<SidePiece> At(SideCut cut)
    {
        if (!(cut.Length > 0)) return [];
        var pieces = new List<SidePiece>();
        var met = Items.Where(i => i.Wire is not null).GroupBy(i => i.Wire!).Where(g => g.Any(i => Meets(i, cut))).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var i in Items)
        {
            if (i.Wire is { } wire && !met.Contains(wire)) { if (Silhouette(i.Primitive, cut) is { } seen) pieces.Add(new(i, [seen], true)); }
            else if (i.Primitive is Em3dSweep w) pieces.AddRange(Stretches(w, cut).Select(q => new SidePiece(i, [q.Line]) { Behind = q.Behind }));
            else if (i.Wire is not null) { if (Silhouette(i.Primitive, cut) is { } seen) pieces.Add(new(i, [seen]) { Behind = Nearest(i, cut) > 0 }); }
            else if (Meets(i, cut) && Section(i.Primitive, cut) is { Count: > 0 } rings) pieces.Add(new(i, rings));
        }
        return [.. pieces.OrderByDescending(p => p.Beyond).ThenByDescending(p => p.Behind).ThenBy(p => p.Item.Kind == SideViewKind.Air ? SideViewKind.Dielectric : p.Item.Kind).ThenBy(p => p.Item.Order)];
    }

    // A wire along the cut wanders less than its own width, and is not behind it for that.
    private static IEnumerable<(IReadOnlyList<Point2> Line, bool Behind)> Stretches(Em3dSweep w, SideCut cut)
    {
        double edge = w.Diameter / 2;
        var line = new List<Point2>();
        for (int k = 0; k < w.Path.Count; k++)
        {
            var (along, off) = cut.At(w.Path[k].X, w.Path[k].Y);
            if (k > 0 && cut.At(w.Path[k - 1].X, w.Path[k - 1].Y) is var last && last.Off > edge != off > edge)
            {
                double t = (edge - last.Off) / (off - last.Off);
                var at = new Point2(last.Along + t * (along - last.Along), w.Path[k - 1].Z + t * (w.Path[k].Z - w.Path[k - 1].Z));
                yield return ([.. line, at], last.Off > edge);
                line = [at];
            }
            line.Add(new(along, w.Path[k].Z));
        }
        yield return (line, cut.At(w.Path[^1].X, w.Path[^1].Y).Off > edge);
    }

    private static double Nearest(SideViewItem i, SideCut cut)
        => new[] { (i.Box.X0, i.Box.Y0), (i.Box.X1, i.Box.Y0), (i.Box.X1, i.Box.Y1), (i.Box.X0, i.Box.Y1) }.Min(q => cut.At(q.Item1, q.Item2).Off);

    // The box, before anything exact is asked.
    private static bool Meets(SideViewItem i, SideCut cut)
    {
        var b = i.Box;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var (x, y) in new[] { (b.X0, b.Y0), (b.X1, b.Y0), (b.X1, b.Y1), (b.X0, b.Y1) }) { double o = cut.At(x, y).Off; (lo, hi) = (Math.Min(lo, o), Math.Max(hi, o)); }
        if (lo > 0 || hi < 0) return false;
        // A wire's box is mostly empty.
        if (i.Primitive is not Em3dSweep w) return true;
        var off = w.Path.Select(p => cut.At(p.X, p.Y).Off).ToList();
        return off.Min() <= w.Diameter / 2 && off.Max() >= -w.Diameter / 2;
    }

    private static IReadOnlyList<IReadOnlyList<Point2>> Section(Em3dPrimitive shape, SideCut cut)
    {
        switch (shape)
        {
            case Em3dExtrudedPolygon p: return Slabs(p.Holes.Prepend(p.Outline), p.ZBottom, p.ZTop, cut);
            case Em3dBox b: return Slabs([[new(b.Min.X, b.Min.Y), new(b.Max.X, b.Min.Y), new(b.Max.X, b.Max.Y), new(b.Min.X, b.Max.Y)]], b.Min.Z, b.Max.Z, cut);
            case Em3dCylinder c when c.AxisStart.X == c.AxisEnd.X && c.AxisStart.Y == c.AxisEnd.Y:
            {
                var (s, o) = cut.At(c.AxisStart.X, c.AxisStart.Y);
                if (Math.Abs(o) >= c.Radius) return [];
                double half = Math.Sqrt(c.Radius * c.Radius - o * o);
                return [Rect(s - half, s + half, Math.Min(c.AxisStart.Z, c.AxisEnd.Z), Math.Max(c.AxisStart.Z, c.AxisEnd.Z))];
            }
            case Em3dSphere q:
            {
                var (s, o) = cut.At(q.Center.X, q.Center.Y);
                return Math.Abs(o) >= q.Radius ? [] : [Circle(s, q.Center.Z, Math.Sqrt(q.Radius * q.Radius - o * o))];
            }
            case Em3dPolyhedron h: return Loops(h, cut);
            default: return Silhouette(shape, cut) is { } seen ? [seen] : [];
        }
    }

    // Where the cut is inside the outline, even-odd, each stretch as tall as the slab.
    private static List<IReadOnlyList<Point2>> Slabs(IEnumerable<IReadOnlyList<Point2>> rings, double z0, double z1, SideCut cut)
    {
        var cross = new List<double>();
        foreach (var ring in rings)
            for (int i = 0; i < ring.Count; i++)
            {
                var (a, b) = (cut.At(ring[i].X, ring[i].Y), cut.At(ring[(i + 1) % ring.Count].X, ring[(i + 1) % ring.Count].Y));
                if (a.Off < 0 != b.Off < 0) cross.Add(a.Along + a.Off / (a.Off - b.Off) * (b.Along - a.Along));
            }
        cross.Sort();
        var found = new List<IReadOnlyList<Point2>>();
        for (int i = 0; i + 1 < cross.Count; i += 2) if (cross[i + 1] > cross[i]) found.Add(Rect(cross[i], cross[i + 1], z0, z1));
        return found;
    }

    // The plane crosses each face in stretches; put end to end they are the section's outlines.
    private static List<IReadOnlyList<Point2>> Loops(Em3dPolyhedron h, SideCut cut)
    {
        var at = h.Vertices.Select(v => cut.At(v.X, v.Y)).ToList();
        var next = new List<(Point2 A, Point2 B)>();
        foreach (var face in h.Faces)
        {
            var cross = new List<Point2>();
            foreach (var ring in face.Holes.Prepend(face.Outer))
                for (int i = 0; i < ring.Count; i++)
                {
                    int p = ring[i], q = ring[(i + 1) % ring.Count];
                    if (at[p].Off < 0 == at[q].Off < 0) continue;
                    // The same end first whichever face asks, so two faces give one edge the same point.
                    if (p > q) (p, q) = (q, p);
                    double t = at[p].Off / (at[p].Off - at[q].Off);
                    cross.Add(new(at[p].Along + t * (at[q].Along - at[p].Along), h.Vertices[p].Z + t * (h.Vertices[q].Z - h.Vertices[p].Z)));
                }
            if (cross.Count < 2) continue;
            bool level = cross.Max(c => c.X) - cross.Min(c => c.X) >= cross.Max(c => c.Y) - cross.Min(c => c.Y);
            cross = [.. cross.OrderBy(c => level ? c.X : c.Y)];
            for (int i = 0; i + 1 < cross.Count; i += 2) if (cross[i] != cross[i + 1]) next.Add((cross[i], cross[i + 1]));
        }
        var loops = new List<IReadOnlyList<Point2>>();
        while (next.Count > 0)
        {
            var ring = new List<Point2> { next[^1].A, next[^1].B };
            next.RemoveAt(next.Count - 1);
            while (next.FindIndex(e => Same(e.A, ring[^1]) || Same(e.B, ring[^1])) is >= 0 and var k)
            {
                ring.Add(Same(next[k].A, ring[^1]) ? next[k].B : next[k].A);
                next.RemoveAt(k);
            }
            if (ring.Count > 3) loops.Add(ring);
        }
        return loops;
        static bool Same(Point2 a, Point2 b) => Math.Abs(a.X - b.X) < 1e-11 && Math.Abs(a.Y - b.Y) < 1e-11;
    }

    /// <summary>A solid seen from the cut.</summary>
    private static IReadOnlyList<Point2>? Silhouette(Em3dPrimitive shape, SideCut cut)
    {
        switch (shape)
        {
            case Em3dSweep w: return [.. w.Path.Select(p => new Point2(cut.At(p.X, p.Y).Along, p.Z))];
            case Em3dSphere q: return Circle(cut.At(q.Center.X, q.Center.Y).Along, q.Center.Z, q.Radius);
            case Em3dPolyhedron h: return Hull([.. h.Vertices.Select(v => new Point2(cut.At(v.X, v.Y).Along, v.Z))]);
            case Em3dExtrudedPolygon p:
                var along = p.Outline.Select(q => cut.At(q.X, q.Y).Along).ToList();
                return Rect(along.Min(), along.Max(), p.ZBottom, p.ZTop);
            case Em3dCylinder c when c.AxisStart.X == c.AxisEnd.X && c.AxisStart.Y == c.AxisEnd.Y:
                double s = cut.At(c.AxisStart.X, c.AxisStart.Y).Along;
                return Rect(s - c.Radius, s + c.Radius, Math.Min(c.AxisStart.Z, c.AxisEnd.Z), Math.Max(c.AxisStart.Z, c.AxisEnd.Z));
            default:
                var b = Em3dProblem.Bounds(shape);
                var at = new[] { cut.At(b.X0, b.Y0).Along, cut.At(b.X1, b.Y0).Along, cut.At(b.X1, b.Y1).Along, cut.At(b.X0, b.Y1).Along };
                return Rect(at.Min(), at.Max(), b.Z0, b.Z1);
        }
    }

    private static Point2[] Rect(double s0, double s1, double z0, double z1) => [new(s0, z0), new(s1, z0), new(s1, z1), new(s0, z1)];

    private static Point2[] Circle(double s, double z, double r)
        => [.. Enumerable.Range(0, 32).Select(k => new Point2(s + r * Math.Cos(k * Math.PI / 16), z + r * Math.Sin(k * Math.PI / 16)))];

    private static List<Point2> Hull(List<Point2> points)
    {
        var p = points.Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
        if (p.Count < 3) return p;
        var hull = new List<Point2>();
        foreach (var side in new[] { p, Enumerable.Reverse(p).ToList() })
        {
            int start = hull.Count;
            foreach (var q in side)
            {
                while (hull.Count >= start + 2 && (hull[^1].X - hull[^2].X) * (q.Y - hull[^2].Y) - (hull[^1].Y - hull[^2].Y) * (q.X - hull[^2].X) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(q);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return hull;
    }
}

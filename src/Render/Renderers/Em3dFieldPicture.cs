// brief-em3d-144 R-em3d144-2/-3 — a field plot in the 3D view's VECTOR picture (Copy as Vector, Export as Vector…, Copy Window's
// Lines): filled colour bands, under the outline's lines, hidden where the model hides them.
//
// WHAT IS HIDDEN (R-em3d144-2). Each field triangle — FieldSubdivision's, at a span of 1/32 — is projected with the picture's own
// Em3dProjection and its three corners and centroid tested against the outline's occluders (Em3dOcclusion, the same tolerance): all
// visible it is kept, all hidden dropped, mixed split in four and tested again, then decided by the centroid. Nothing is culled by
// winding: the view draws a field from both sides. A plot STANDS IN for the objects it covers — the view does not draw them while it
// shows — so those leave the occluders and the opaque plots' own triangles join them, as they do the GPU's depth buffer. Testing a
// field against the object it covers would speckle every curved one: the field is the solver's mesh of that surface and the
// occluder the view's own tessellation, and on a round via the two differ by far more than the tolerance.
//
// COLOUR (R-em3d144-3). 32 bands, each the colour map at its centre: a fine contour plot of the view's colours. Each visible projected
// triangle is cut along the band boundaries, the value linear across it, and each band's pieces are merged into one shape (a union per
// band, per layer). An opaque plot is painted as NESTED fills — band k's shape is everything at or above its lower edge, painted from
// the lowest band up — so neighbouring bands overlap rather than share an edge, and no viewer shows a seam between them. A plot with a
// Transparency cannot be nested (the overlaps would stack its alpha): it is painted as exact bands, and their seams are accepted.

using Clipper2Lib;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Export;
using CircuitRF.Render.Scene3D.Fields;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>
/// brief-em3d-144 — a drawn surface plot handed to the vector picture: its triangles as the view packs them (three vertices each,
/// scene-local metres), the quantity, its range and the phase it is coloured at — as glTF is handed one (GltfField) — and the scene's
/// origin, its transparency and the objects it stands in for.
/// </summary>
public sealed record Em3dPictureField(string Name, FieldVertex[] Vertices, FieldQuantity Quantity, FieldColorScale Scale, double PhaseRad)
{
    /// <summary>The scene's origin, world metres: a vertex's world position is this plus its own.</summary>
    public (double X, double Y, double Z) Origin { get; init; }

    /// <summary>The plot's Transparency, percent; null or 0 is opaque.</summary>
    public int? Transparency { get; init; }

    /// <summary>The colours, when they are not the quantity's own (<see cref="ColorMap3D.For"/>).</summary>
    public ColorMap3D? Map { get; init; }

    /// <summary>The objects the plot stands in for: the view does not draw them while it shows.</summary>
    public IReadOnlyCollection<string> Covered { get; init; } = [];

    /// <summary>R-em3d144-8 — a ClipPlane plot's slice: on its own plane, so the view's section plane never removes it.</summary>
    public bool Unclipped { get; init; }
}

/// <summary>One colour band of a field in the picture: band <see cref="Index"/> of the picture's bands (<see cref="Em3dFieldBands.Count"/> unless asked otherwise), its colour, and
/// its shape (rings in picture coordinates, filled even-odd).</summary>
public sealed record Em3dFieldBand(int Index, SKColor Colour, IReadOnlyList<IReadOnlyList<Uv>> Rings);

/// <summary>A field plot in a picture, painted band by band in order: nested (an opaque plot) or exact at <see cref="Alpha"/>.</summary>
public sealed record Em3dSceneField(string Name, IReadOnlyList<Em3dFieldBand> Bands, byte Alpha, bool Nested);

public static class Em3dFieldBands
{
    /// <summary>The bands across the range, unless the picture asks for another number (Settings ▸ General ▸ Copy Window & Copy as Vector ▸ Field
    /// bands).</summary>
    public const int Count = 32;

    /// <summary>The numbers of bands offered.</summary>
    public static readonly int[] Choices = [16, 32, 64, 128, 256];

    /// <summary>How many times a triangle half hidden is split in four before its centroid decides.</summary>
    public const int HideLevels = 4;

    /// <summary>Integer units per picture span in the unions: a part in a billion of the picture.</summary>
    private const double Resolution = 1e9;

    /// <summary>
    /// An island or a hole in a band narrower than this (its mean width, twice its area over its perimeter, as a fraction of the
    /// picture) is left out: 0.07 pt on a 720 pt picture, below what a print or a screen resolves. The splitting of a half-hidden
    /// triangle leaves thousands of them along the edge of whatever hides it — kept and dropped sixteenths of a long, thin wire
    /// triangle — which carried 90 % of a band's points and none of its picture (a slice behind seven bond wires: 13.2 MB of SVG).
    /// </summary>
    public const double MinWidth = 1e-4;

    /// <summary>
    /// <paramref name="fields"/> as the picture draws them, in order, hidden by <paramref name="occlusion"/> (the outline's). With
    /// <paramref name="window"/>, only what lies in it is kept. Over the triangle budget nothing can be hidden correctly, so no field is
    /// drawn and <paramref name="note"/> says why — a field is never drawn through the model.
    /// </summary>
    public static IReadOnlyList<Em3dSceneField> Build(IReadOnlyList<Em3dPictureField> fields, Em3dOcclusion occlusion, (Uv Min, Uv Max)? window,
                                                      out string? note, CancellationToken ct = default, int count = Count)
    {
        note = null;
        count = Math.Clamp(count, 2, 256);
        // The subdivision's span: one band, so the error the picture's linear interpolation adds under perspective stays below one band.
        double bandSpan = 1.0 / count;
        var drawn = fields.Where(f => f.Vertices.Length >= 3).ToList();
        if (drawn.Count == 0) return [];
        if (occlusion.OverBudget)
        {
            note = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"The field plot{(drawn.Count == 1 ? " was" : "s were")} left out: the model has {occlusion.Triangles:N0} triangles, over the " +
                $"{occlusion.Budget:N0} this works hidden surfaces out for.");
            return [];
        }

        var covered = new HashSet<string>(drawn.SelectMany(f => f.Covered), StringComparer.Ordinal);
        var section = occlusion.Section;
        var hides = occlusion.Variant(covered, occlusion.HoldsSurfaces ? [] : Surfaces(drawn, section));
        var p = occlusion.Projection;
        double unit = occlusion.Span / Resolution;
        Rect64? clip = window is { } w
            ? new Rect64(Q(w.Min.U - 0.02 * (w.Max.U - w.Min.U)), Q(w.Min.V - 0.02 * (w.Max.V - w.Min.V)),
                         Q(w.Max.U + 0.02 * (w.Max.U - w.Min.U)), Q(w.Max.V + 0.02 * (w.Max.V - w.Min.V)))
            : null;

        var result = new List<Em3dSceneField>();
        foreach (var f in drawn)
        {
            var pieces = new Paths64[count];
            for (int k = 0; k < count; k++) pieces[k] = [];
            var o = f.Origin;
            var cut = f.Unclipped ? null : section;
            FieldSubdivision.Subdivide(f.Vertices, f.Quantity, f.Scale, f.PhaseRad, bandSpan, GltfExport.FieldLevels, (a, b, c) =>
            {
                if (cut is not { } plane) { Keep(World(a), World(b), World(c), 0); return; }
                // R-em3d144-8 — a surface plot is cut on the view's section plane, as the view cuts it
                var kept = Em3dSectionCut.Clip([World(a), World(b), World(c)], plane);
                for (int i = 1; i + 1 < kept.Count; i++) Keep(kept[0], kept[i], kept[i + 1], 0);
            }, ct);

            var map = f.Map ?? ColorMap3D.For(f.Quantity);
            byte alpha = Alpha(f);
            bool nested = alpha == 255;
            var bands = new List<Em3dFieldBand>();
            Paths64 above = [];
            var shapes = new Paths64?[count];
            for (int k = count - 1; k >= 0; k--)
            {
                ct.ThrowIfCancellationRequested();
                if (pieces[k].Count == 0) continue;
                var exact = Union(pieces[k], MinWidth * Resolution);
                if (clip is { } r) exact = Clipper.RectClip(r, exact);
                if (exact.Count == 0) continue;
                if (nested) above = above.Count == 0 ? exact : Union([.. above, .. exact], MinWidth * Resolution);
                shapes[k] = nested ? above : exact;
            }
            for (int k = 0; k < count; k++)
            {
                if (shapes[k] is not { Count: > 0 } shape) continue;
                var (r, g, b) = map.Sample((k + 0.5f) / count);
                bands.Add(new Em3dFieldBand(k, new SKColor(r, g, b), [.. shape.Select(path => (IReadOnlyList<Uv>)[.. path.Select(pt => new Uv(pt.X * unit, pt.Y * unit))])]));
            }
            if (bands.Count > 0) result.Add(new Em3dSceneField(f.Name, bands, alpha, nested));

            (Point3 X, double T) World(FieldCorner c) => (new Point3(o.X + c.X, o.Y + c.Y, o.Z + c.Z), c.T);

            // R-em3d144-2 — corners and centroid: all visible kept, all hidden dropped, mixed split in four, then the centroid decides
            void Keep((Point3 X, double T) a, (Point3 X, double T) b, (Point3 X, double T) c, int level)
            {
                double near = Em3dProjection.NearFraction * p.Focal;
                if (p.Ahead(a.X) < near || p.Ahead(b.X) < near || p.Ahead(c.X) < near) return;
                var m = Mid3(a, b, c);
                bool ha = hides.Hidden(a.X), hb = hides.Hidden(b.X), hc = hides.Hidden(c.X), hm = hides.Hidden(m.X);
                if (ha && hb && hc && hm) return;
                if (!(ha || hb || hc || hm)) { Band(a, b, c); return; }
                if (level >= HideLevels)
                {
                    if (!hm) Band(a, b, c);
                    return;
                }
                var ab = Mid(a, b); var bc = Mid(b, c); var ca = Mid(c, a);
                Keep(a, ab, ca, level + 1); Keep(ab, b, bc, level + 1); Keep(ca, bc, c, level + 1); Keep(ab, bc, ca, level + 1);
            }

            // R-em3d144-3 — the projected triangle cut along the band boundaries, the value linear across it
            void Band((Point3 X, double T) a, (Point3 X, double T) b, (Point3 X, double T) c)
            {
                var pa = p.Project(a.X); var pb = p.Project(b.X); var pc = p.Project(c.X);
                Span<(double U, double V, double T)> tri = [(pa.U, pa.V, a.T), (pb.U, pb.V, b.T), (pc.U, pc.V, c.T)];
                double lo = Math.Min(a.T, Math.Min(b.T, c.T)), hi = Math.Max(a.T, Math.Max(b.T, c.T));
                int k0 = BandOf(lo, count), k1 = BandOf(hi, count);
                if (k0 == k1) { Add(k0, tri); return; }
                for (int k = k0; k <= k1; k++)
                {
                    var poly = new List<(double U, double V, double T)>(tri.ToArray());
                    if (k > k0) poly = ClipT(poly, (double)k / count, above: true);
                    if (k < k1) poly = ClipT(poly, (double)(k + 1) / count, above: false);
                    if (poly.Count >= 3) Add(k, [.. poly]);
                }
            }

            void Add(int k, ReadOnlySpan<(double U, double V, double T)> poly)
            {
                var path = new Path64(poly.Length);
                foreach (var q in poly) path.Add(new Point64(Q(q.U), Q(q.V)));
                double area = Clipper.Area(path);
                if (area == 0) return;
                if (area < 0) path.Reverse();   // one orientation, so NonZero is a union however the mesh was wound
                pieces[k].Add(path);
            }
        }
        return result;

        long Q(double x) => (long)Math.Round(x / unit);
    }

    /// <summary>
    /// The opaque plots among <paramref name="fields"/> as surfaces that hide (world metres, cut on <paramref name="section"/> unless
    /// on their own plane): what hides the lines, the mesh and the other plots behind them, as the view's plots do by depth.
    /// </summary>
    public static IReadOnlyList<Em3dTriangleMesh> Surfaces(IReadOnlyList<Em3dPictureField> fields, Em3dSectionPlane? section)
    {
        var result = new List<Em3dTriangleMesh>();
        foreach (var f in fields)
        {
            if (f.Vertices.Length < 3 || Alpha(f) != 255) continue;
            var v = new Point3[f.Vertices.Length - f.Vertices.Length % 3];
            for (int i = 0; i < v.Length; i++) v[i] = new Point3(f.Origin.X + f.Vertices[i].X, f.Origin.Y + f.Vertices[i].Y, f.Origin.Z + f.Vertices[i].Z);
            var t = new Em3dTriangle[v.Length / 3];
            for (int i = 0; i < t.Length; i++) t[i] = new Em3dTriangle(3 * i, 3 * i + 1, 3 * i + 2, f.Name);
            var whole = new Em3dTriangleMesh(v, t);
            if ((section is { } plane && !f.Unclipped ? Em3dSectionCut.Clip(whole, plane) : whole) is { } kept) result.Add(kept);
        }
        return result;
    }

    /// <summary>
    /// The objects the view leaves out while <paramref name="fields"/> show: every object a plot stands in for, unless a plot is see-through,
    /// when the view draws them all (Scene3DFramePlan.IsDrawn, FieldShowsThrough).
    /// </summary>
    public static IReadOnlySet<string> Covered(IReadOnlyList<Em3dPictureField> fields)
    {
        var drawn = fields.Where(f => f.Vertices.Length >= 3).ToList();
        if (drawn.Count == 0 || drawn.Any(f => Alpha(f) != 255)) return new HashSet<string>();
        return new HashSet<string>(drawn.SelectMany(f => f.Covered), StringComparer.Ordinal);
    }

    /// <summary>
    /// The union of <paramref name="shape"/> without its islands and holes narrower than <paramref name="width"/> (units): a dropped island
    /// takes its holes with it, and a dropped hole the islands inside it, which its outline already covers — so the result still paints
    /// even-odd.
    /// </summary>
    internal static Paths64 Union(Paths64 shape, double width)
    {
        var clipper = new Clipper64();
        clipper.AddSubject(shape);
        var tree = new PolyTree64();
        clipper.Execute(ClipType.Union, FillRule.NonZero, tree);
        var kept = new Paths64();
        Walk(tree);
        return kept;

        void Walk(PolyPath64 node)
        {
            for (int i = 0; i < node.Count; i++)
            {
                var child = (PolyPath64)node[i];
                if (child.Polygon is not { Count: >= 3 } ring || Thin(ring)) continue;
                kept.Add(ring);
                Walk(child);
            }
        }

        bool Thin(Path64 ring)
        {
            double perimeter = 0;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                double du = ring[i].X - ring[j].X, dv = ring[i].Y - ring[j].Y;
                perimeter += Math.Sqrt(du * du + dv * dv);
            }
            return perimeter == 0 || 2 * Math.Abs(Clipper.Area(ring)) / perimeter < width;
        }
    }

    /// <summary>The alpha a plot is painted at: 255 opaque, less its Transparency.</summary>
    public static byte Alpha(Em3dPictureField f)
        => (byte)Math.Round(255 * (1 - FieldUniforms.Transparency(f.Transparency)));

    /// <summary>The band value <paramref name="t"/> (0-1) falls in; 1 is the top band's.</summary>
    public static int BandOf(double t, int count = Count) => Math.Clamp((int)Math.Floor(t * count), 0, count - 1);

    private static (Point3 X, double T) Mid((Point3 X, double T) a, (Point3 X, double T) b)
        => (new Point3(0.5 * (a.X.X + b.X.X), 0.5 * (a.X.Y + b.X.Y), 0.5 * (a.X.Z + b.X.Z)), 0.5 * (a.T + b.T));

    private static (Point3 X, double T) Mid3((Point3 X, double T) a, (Point3 X, double T) b, (Point3 X, double T) c)
        => (new Point3((a.X.X + b.X.X + c.X.X) / 3, (a.X.Y + b.X.Y + c.X.Y) / 3, (a.X.Z + b.X.Z + c.X.Z) / 3), (a.T + b.T + c.T) / 3);

    /// <summary>A convex polygon clipped to t ≥ <paramref name="at"/> (<paramref name="above"/>) or t ≤ it, t linear along each edge.</summary>
    private static List<(double U, double V, double T)> ClipT(List<(double U, double V, double T)> poly, double at, bool above)
    {
        var o = new List<(double U, double V, double T)>(poly.Count + 2);
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            bool ina = above ? a.T >= at : a.T <= at, inb = above ? b.T >= at : b.T <= at;
            if (ina) o.Add(a);
            if (ina != inb)
            {
                double f = (at - a.T) / (b.T - a.T);
                o.Add((a.U + f * (b.U - a.U), a.V + f * (b.V - a.V), at));
            }
        }
        return o;
    }
}

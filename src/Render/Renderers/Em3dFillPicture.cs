// The 3D view's vector picture, "Filled lines": each object's visible faces filled with its colour under the lines.
//
// What is visible is worked out exactly, triangle by triangle, not by painting far to near: a long face behind a short one
// can be nearer at its centroid, and painting by centroid then draws it over the short face — the board over the trace on it.
// For each triangle, every opaque triangle that overlaps it in the picture (found through a bucket grid) is clipped to it, and
// where the overlap's centroid finds the other nearer, the overlap is hidden; what is left is the triangle less the union of
// what is hidden (Clipper). Two faces on one plane — a trace's underside on the board, a sheet on a face — are settled by
// Em3dPrecedence, the rule the solvers resolve an overlap by: metal over dielectric, then the later object; but a via gives way
// to the metal it ends flush with, as in the 3D view.
//
// The visible pieces are unioned per object and shade, and an island or a hole thinner than the field bands' MinWidth is left
// out, as theirs are. A transparent object hides nothing and is painted over what is behind it at its alpha.

using CircuitRF.Engine.Em3d;
using Clipper2Lib;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>An object's visible faces at one <see cref="Shade"/> (a factor on its colour), as rings in picture coordinates.</summary>
public sealed record Em3dSceneFill(string Object, Em3dRole Role, string Material, float Shade, bool Transparent,
                                   IReadOnlyList<IReadOnlyList<Uv>> Rings);

public static class Em3dFills
{
    /// <summary>The shades a face can take, by how squarely it faces the light: few, so a flat face is one region, and a curved
    /// surface reads as a few bands rather than a gradient.</summary>
    public const int ShadeLevels = 6;

    /// <summary>The darkest shade, for a face turned from the light.</summary>
    public const float MinShade = 0.66f;

    private const double Resolution = 1e9;

    /// <summary>
    /// The visible faces of <paramref name="occlusion"/>'s objects, opaque first, then the transparent far to near. With
    /// <paramref name="window"/>, only what lies in it. Over the triangle budget nothing can be hidden correctly, so there are no
    /// fills and <paramref name="note"/> says why.
    /// </summary>
    public static IReadOnlyList<Em3dSceneFill> Build(Em3dOcclusion occlusion, (Uv Min, Uv Max)? window, out string? note, CancellationToken ct = default)
    {
        note = null;
        var parts = occlusion.Drawn;
        if (parts.Count == 0) return [];
        if (occlusion.OverBudget)
        {
            note = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"The objects were not filled: the model has {occlusion.Triangles:N0} triangles, over the {occlusion.Budget:N0} this works hidden surfaces out for.");
            return [];
        }
        var p = occlusion.Projection;
        double span = occlusion.Span, unit = span / Resolution, depthEps = 1e-7 * span;
        bool cut = occlusion.Section is not null;
        var light = LightFor(p);

        // ── the triangles, projected ─────────────────────────────────────────────────────────
        var tris = new List<Tri>();
        for (int k = 0; k < parts.Count; k++)
        {
            var part = parts[k];
            bool opaque = occlusion.Through?.Contains(part.Name) != true;
            // metal over via over dielectric, each in the problem's own order
            int precedence = occlusion.Precedence?.Of(part.Role, part.Order, part.IsSheet) ?? part.Order;
            int band = part.Role != Em3dRole.Conductor ? 0 : occlusion.Vias?.Contains(part.Name) == true ? 1 : 2;
            var m = part.Mesh;
            foreach (var t in m.Triangles)
            {
                var a = m.Vertices[t.A]; var b = m.Vertices[t.B]; var c = m.Vertices[t.C];
                double near = Em3dProjection.NearFraction * p.Focal;
                if (p.Ahead(a) < near || p.Ahead(b) < near || p.Ahead(c) < near) continue;
                var n = Normal(a, b, c);
                if (n is not { } normal) continue;
                var centroid = new Point3((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3);
                double facing = Dot(normal, p.TowardFrom(centroid));
                // A closed solid's far side is behind its near side everywhere; cut open, it shows through the cut.
                if (!cut && !part.IsSheet && facing < 0) continue;
                if (facing < 0) normal = new Point3(-normal.X, -normal.Y, -normal.Z);
                var pa = p.Project(a); var pb = p.Project(b); var pc = p.Project(c);
                double det = (pb.U - pa.U) * (pc.V - pa.V) - (pb.V - pa.V) * (pc.U - pa.U);
                if (Math.Abs(det) <= 1e-18 * span * span) continue;
                if (det < 0) { (pb, pc) = (pc, pb); (b, c) = (c, b); }
                int level = (int)Math.Round(Math.Max(0, Dot(normal, light)) * (ShadeLevels - 1));
                tris.Add(new Tri(k, opaque, (band, precedence), level, pa, pb, pc, p.Depth(a), p.Depth(b), p.Depth(c)));
            }
        }
        if (tris.Count == 0) return [];

        // ── the opaque ones in a bucket grid ─────────────────────────────────────────────────────
        double gu0 = tris.Min(t => t.U0), gv0 = tris.Min(t => t.V0), gu1 = tris.Max(t => t.U1), gv1 = tris.Max(t => t.V1);
        int occluders = tris.Count(t => t.Opaque);
        int g = Math.Clamp((int)Math.Ceiling(Math.Sqrt(occluders / 4.0)), 1, 256);
        double cw = Math.Max((gu1 - gu0) / g, 1e-30), ch = Math.Max((gv1 - gv0) / g, 1e-30);
        int Cell(double x, double origin, double size) => Math.Clamp((int)Math.Floor((x - origin) / size), 0, g - 1);
        var cells = new List<int>[g * g];
        for (int i = 0; i < tris.Count; i++)
        {
            var t = tris[i];
            if (!t.Opaque) continue;
            for (int y = Cell(t.V0, gv0, ch); y <= Cell(t.V1, gv0, ch); y++)
                for (int x = Cell(t.U0, gu0, cw); x <= Cell(t.U1, gu0, cw); x++)
                    (cells[y * g + x] ??= []).Add(i);
        }

        (double U0, double V0, double U1, double V1)? frame = window is { } w
            ? (w.Min.U - 0.02 * (w.Max.U - w.Min.U), w.Min.V - 0.02 * (w.Max.V - w.Min.V), w.Max.U + 0.02 * (w.Max.U - w.Min.U), w.Max.V + 0.02 * (w.Max.V - w.Min.V))
            : null;

        // ── each triangle less what hides it ─────────────────────────────────────────────────────
        var groups = new Dictionary<(int Part, int Level), Paths64>();
        var seen = new int[tris.Count];
        int stamp = 0;
        var hidden = new Paths64();
        for (int i = 0; i < tris.Count; i++)
        {
            if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
            var t = tris[i];
            if (frame is { } f && (t.U1 < f.U0 || t.U0 > f.U1 || t.V1 < f.V0 || t.V0 > f.V1)) continue;
            stamp++;
            hidden.Clear();
            for (int y = Cell(t.V0, gv0, ch); y <= Cell(t.V1, gv0, ch); y++)
                for (int x = Cell(t.U0, gu0, cw); x <= Cell(t.U1, gu0, cw); x++)
                {
                    if (cells[y * g + x] is not { } list) continue;
                    foreach (int j in list)
                    {
                        if (j == i || seen[j] == stamp) continue;
                        seen[j] = stamp;
                        var o = tris[j];
                        if (o.U1 <= t.U0 || o.U0 >= t.U1 || o.V1 <= t.V0 || o.V0 >= t.V1) continue;
                        if (o.MaxDepth < t.MinDepth - depthEps) continue;   // wholly behind
                        var overlap = Overlap(t, o);
                        if (overlap.Count < 3) continue;
                        // how much nearer o is than t, at each corner of the overlap: linear across it, so where the two cross (a pin
                        // through a bore's end) the overlap is cut on the line they meet along and only o's nearer side hides t
                        double lo = double.MaxValue, hi = double.MinValue;
                        foreach (var q in overlap)
                        {
                            double d = o.DepthAt(q.U, q.V) - t.DepthAt(q.U, q.V);
                            lo = Math.Min(lo, d); hi = Math.Max(hi, d);
                        }
                        if (hi <= depthEps && lo >= -depthEps)
                        {
                            // one plane: the precedence the solvers resolve an overlap by
                            if (o.Part == t.Part || (o.Precedence, o.Part).CompareTo((t.Precedence, t.Part)) <= 0) continue;
                        }
                        else if (hi <= depthEps) continue;              // t is nearer throughout
                        // What hides t is o itself (or, where they cross, o's nearer side): the difference with t below clips it.
                        // Subtracting the overlap instead, clipped to a facet seen almost edge-on, left slivers of it showing through.
                        List<Uv> hider = [o.A, o.B, o.C];
                        if (lo < -depthEps) hider = Nearer(hider, t, o);   // they cross: the side where o is nearer
                        if (hider.Count < 3) continue;
                        var path = new Path64(hider.Count);
                        foreach (var q in hider) path.Add(new Point64(Q(q.U), Q(q.V)));
                        double area = Clipper.Area(path);
                        if (area == 0) continue;
                        if (area < 0) path.Reverse();   // one orientation, so NonZero is a union
                        hidden.Add(path);
                    }
                }
            var own = new Path64(3) { new(Q(t.A.U), Q(t.A.V)), new(Q(t.B.U), Q(t.B.V)), new(Q(t.C.U), Q(t.C.V)) };
            double ownArea = Clipper.Area(own);
            if (ownArea == 0) continue;
            if (ownArea < 0) own.Reverse();
            var key = (t.Part, t.Level);
            if (!groups.TryGetValue(key, out var pieces)) groups[key] = pieces = [];
            if (hidden.Count == 0) { pieces.Add(own); continue; }
            var visible = Clipper.Difference([own], hidden, FillRule.NonZero);
            // the difference's holes stay holes: wound against the outer rings, as the union below reads them (NonZero)
            pieces.AddRange(visible);
        }

        // ── per object and shade, unioned ────────────────────────────────────────────────────────
        Rect64? clip = frame is { } fr ? new Rect64(Q(fr.U0), Q(fr.V0), Q(fr.U1), Q(fr.V1)) : null;
        var result = new List<(Em3dSceneFill Fill, double Depth)>();
        // Too thin to see is a fraction of the PICTURE: of the whole model, a film between two metals was dropped from its own close-up.
        double thinnest = Em3dFieldBands.MinWidth * Resolution
            * (window is { } wn ? Math.Min(1, Math.Max(wn.Max.U - wn.Min.U, wn.Max.V - wn.Min.V) / span) : 1);
        foreach (var ((k, level), pieces) in groups.OrderBy(e => e.Key.Part).ThenBy(e => e.Key.Level))
        {
            ct.ThrowIfCancellationRequested();
            var shape = Em3dFieldBands.Union(pieces, thinnest);
            if (clip is { } r) shape = Clipper.RectClip(r, shape);
            if (shape.Count == 0) continue;
            var part = parts[k];
            bool transparent = occlusion.Through?.Contains(part.Name) == true;
            float shade = MinShade + (1 - MinShade) * level / (ShadeLevels - 1);
            var rings = (IReadOnlyList<IReadOnlyList<Uv>>)[.. shape.Select(path => (IReadOnlyList<Uv>)[.. path.Select(pt => new Uv(pt.X * unit, pt.Y * unit))])];
            double depth = transparent ? tris.Where(x => x.Part == k).Average(x => x.MinDepth) : 0;
            result.Add((new Em3dSceneFill(part.Name, part.Role, part.Material, shade, transparent, rings), depth));
        }
        return [.. result.Where(e => !e.Fill.Transparent).Select(e => e.Fill),
                .. result.Where(e => e.Fill.Transparent).OrderBy(e => e.Depth).Select(e => e.Fill)];

        long Q(double x) => (long)Math.Round(x / unit);
    }

    /// <summary>The light the faces are shaded by: from over the viewer's shoulder, above and to the left, so the faces of a box
    /// seen corner-on — which face the viewer equally — still take three shades.</summary>
    private static Point3 LightFor(Em3dProjection p)
    {
        var l = new Point3(p.Toward.X + 0.6 * p.Up.X - 0.4 * p.Right.X, p.Toward.Y + 0.6 * p.Up.Y - 0.4 * p.Right.Y,
                           p.Toward.Z + 0.6 * p.Up.Z - 0.4 * p.Right.Z);
        double len = Math.Sqrt(Dot(l, l));
        return new Point3(l.X / len, l.Y / len, l.Z / len);
    }

    /// <summary>The part of <paramref name="poly"/> where <paramref name="o"/> is nearer than <paramref name="t"/>: their depth difference
    /// is linear in the picture, so this is one half-plane, cut where it is zero.</summary>
    private static List<Uv> Nearer(List<Uv> poly, in Tri t, in Tri o)
    {
        var d = new double[poly.Count];
        for (int k = 0; k < poly.Count; k++) d[k] = o.DepthAt(poly[k].U, poly[k].V) - t.DepthAt(poly[k].U, poly[k].V);
        var next = new List<Uv>(poly.Count + 1);
        for (int k = 0; k < poly.Count; k++)
        {
            int n = (k + 1) % poly.Count;
            if (d[k] > 0) next.Add(poly[k]);
            if ((d[k] > 0) != (d[n] > 0))
            {
                double f = d[k] / (d[k] - d[n]);
                next.Add(new Uv(poly[k].U + f * (poly[n].U - poly[k].U), poly[k].V + f * (poly[n].V - poly[k].V)));
            }
        }
        return next;
    }

    /// <summary><paramref name="t"/> clipped to <paramref name="o"/>: both counter-clockwise in the picture, so each of
    /// <paramref name="o"/>'s edges keeps its left.</summary>
    private static List<Uv> Overlap(in Tri t, in Tri o)
    {
        var poly = new List<Uv>(6) { t.A, t.B, t.C };
        Span<Uv> edge = [o.A, o.B, o.C];
        for (int e = 0; e < 3 && poly.Count >= 3; e++)
        {
            var s = edge[e]; var d = edge[(e + 1) % 3];
            double Side(Uv q) => (d.U - s.U) * (q.V - s.V) - (d.V - s.V) * (q.U - s.U);
            var next = new List<Uv>(poly.Count + 2);
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                double sa = Side(a), sb = Side(b);
                if (sa >= 0) next.Add(a);
                if ((sa >= 0) != (sb >= 0))
                {
                    double f = sa / (sa - sb);
                    next.Add(new Uv(a.U + f * (b.U - a.U), a.V + f * (b.V - a.V)));
                }
            }
            poly = next;
        }
        return poly;
    }

    private static Point3? Normal(Point3 a, Point3 b, Point3 c)
    {
        double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        return len > 0 ? new Point3(nx / len, ny / len, nz / len) : null;
    }

    private static double Dot(Point3 a, Point3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>A projected triangle, counter-clockwise in the picture, with its depth linear across it (Em3dProjection.Depth is
    /// affine in the picture's coordinates, perspective included).</summary>
    private readonly record struct Tri(int Part, bool Opaque, (int Band, int Order) Precedence, int Level, Uv A, Uv B, Uv C, double Da, double Db, double Dc)
    {
        public double U0 => Math.Min(A.U, Math.Min(B.U, C.U));
        public double U1 => Math.Max(A.U, Math.Max(B.U, C.U));
        public double V0 => Math.Min(A.V, Math.Min(B.V, C.V));
        public double V1 => Math.Max(A.V, Math.Max(B.V, C.V));
        public double MinDepth => Math.Min(Da, Math.Min(Db, Dc));
        public double MaxDepth => Math.Max(Da, Math.Max(Db, Dc));

        public double DepthAt(double u, double v)
        {
            double e1u = B.U - A.U, e1v = B.V - A.V, e2u = C.U - A.U, e2v = C.V - A.V;
            double det = e1u * e2v - e1v * e2u;
            double pu = u - A.U, pv = v - A.V;
            double s = (pu * e2v - pv * e2u) / det, r = (e1u * pv - e1v * pu) / det;
            return Da + s * (Db - Da) + r * (Dc - Da);
        }
    }
}

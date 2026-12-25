// VPD-6 — the data block of a 3D VIEW's picture (docs/briefs/brief-vector-picture-data.md): how it was looked at, so the page can be
// measured, and, only when asked for, the objects. Their heights and materials are the stackup, so the setting that adds a
// layout's stackup is the one that adds them.

using CircuitRF.Design.Layout;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.PictureData;

/// <summary>One view on a picture's page, in metres. A point p is drawn at (p·<paramref name="Right"/>, p·<paramref name="Up"/>), or the
/// perspective of it, and <paramref name="Centre"/> of that plane is at the page point <paramref name="PageCentre"/>.</summary>
/// <param name="Scale">Page units per metre.</param>
/// <param name="HalfPage">Half the size of the view on the page; what is outside it is not shown. Null: all of it is.</param>
public sealed record ThreeDPictureView(string Name, Point3 Toward, Point3 Right, Point3 Up, double Scale,
                                       (double X, double Y) PageCentre, (double U, double V) Centre, (double X, double Y)? HalfPage = null)
{
    /// <summary>A perspective view's eye, and how far ahead of it the scale is <see cref="Scale"/>.</summary>
    public Point3? Eye { get; init; }
    public double Focal { get; init; }

    /// <summary>The plane the view is cut on, normal·p + d = 0. It shows what is where that is 0 or less.</summary>
    public (Point3 Normal, double D)? Clip { get; init; }

    /// <summary>The view is a section: it shows only what <see cref="Clip"/>'s plane goes through.</summary>
    public bool Section { get; init; }
}

/// <summary>What is drawn, and what of it is hidden.</summary>
public sealed record ThreeDPictureScene(Em3dProblem Problem, IReadOnlySet<string> Hidden, int DbuPerMicron, LayoutUnit DisplayUnit);

public static class ThreeDPictureData
{
    private const string About =
        "How the 3D model in this picture was looked at, written by circuitRF. Lengths are micrometres, z up. Each view draws a "
      + "point p at u = p.right, v = p.up; pageToPlane [a,b,c,d,e,f] maps the page (px,py, from its top left, y down) to it: "
      + "u = a*px + c*py + e, v = b*px + d*py + f. A view with an eye is in perspective: with r = p - eye, scale r.right and r.up by "
      + "focal / -(r.toward) and add eye.right and eye.up. clip is the plane a view is cut on: normal.p + d <= 0 is what is left, and "
      + "a section shows only what the plane goes through.";

    private const string AboutObjects =
        " objects are the solids and sheets, later ones winning where two overlap except that metal wins over dielectric: box (min, "
      + "max), prism (xy and holes from z0 to z1), cylinder (from, to, radius), sphere (center, radius, cut at z0 and z1 if given), "
      + "ellipsoid (center, semiAxes along u, v and u x v), wire (a bond wire's axis as xyz, its diameter and crossSection, and that section's corners at each point as rings), "
      + "polyhedron (vertices as xyz, faces of vertex indices, the first ring the outline and the others holes), mesh (vertices and "
      + "triangles) and sheet (outline and holes as xyz, thickness).";

    /// <summary>
    /// The block for <paramref name="views"/> of <paramref name="scene"/>. <paramref name="includeObjects"/> adds every object that
    /// is not hidden and that a view reaches, whole. One behind another is written too, as a layout's shape under another is.
    /// </summary>
    public static PictureDataBlock Build(ThreeDPictureScene scene, IReadOnlyList<ThreeDPictureView> views, bool includeObjects,
                                         int limitBytes = PictureDataBlock.FileLimitBytes)
    {
        bool Shown(string name, (double X0, double Y0, double Z0, double X1, double Y1, double Z1) box)
            => !scene.Hidden.Contains(name) && views.Any(v => Reaches(v, box));

        return PictureDataBlock.Build("3d", includeObjects ? About + AboutObjects : About, w =>
        {
            w.Json.WriteNumber("dbuPerMicron", scene.DbuPerMicron);
            w.Json.WriteString("displayUnit", scene.DisplayUnit.ToString());
            w.Array("views", views.Select(Of));
            // Said, so a reader knows why there is nothing to rebuild.
            if (!includeObjects) w.Json.WriteBoolean("objectsLeftOut", true);
        }, w =>
        {
            if (!includeObjects) return true;
            var p = scene.Problem;
            var solids = p.Solids.Where(s => Shown(s.Name, Em3dProblem.Bounds(s.Primitive))).ToList();
            var sheets = p.Sheets.Where(s => Shown(s.Name, s.WorldBounds())).ToList();
            int curved = p.CylinderSheets.Count(s => Shown(s.Name, s.WorldBounds()));
            var used = solids.Select(s => s.Material).Concat(sheets.Select(s => s.Material)).ToHashSet(StringComparer.Ordinal);

            if (!w.Array("objects", solids.Select(s => (s.Order, Make: (Func<PictureObject>)(() => Of(s))))
                                          .Concat(sheets.Select(s => (s.Order, Make: (Func<PictureObject>)(() => Of(s)))))
                                          .OrderBy(o => o.Order).Select(o => o.Make()))) return false;
            if (curved > 0) w.Json.WriteNumber("curvedSheetsLeftOut", curved);
            int ports = p.Ports.Count(q => !scene.Hidden.Contains(q.Name));
            if (ports > 0) w.Json.WriteNumber("portsLeftOut", ports);
            return w.Array("materials", p.Materials.Where(m => used.Contains(m.Name)).Select(m => new PictureMaterial
            {
                Name = m.Name, Epsr = m.Epsr, EpsrTensor = m.EpsrTensor is { } t ? [.. t] : null, TanD = m.TanD, Mur = m.Mur, SigmaSm = m.SigmaSm,
            }));
        }, limitBytes);
    }

    // ── what a view shows ─────────────────────────────────────────────────────

    /// <summary>Judged by the object's box, which can only write one too many.</summary>
    private static bool Reaches(ThreeDPictureView v, (double X0, double Y0, double Z0, double X1, double Y1, double Z1) b)
    {
        var corners = new Point3[8];
        for (int i = 0; i < 8; i++) corners[i] = new((i & 1) == 0 ? b.X0 : b.X1, (i & 2) == 0 ? b.Y0 : b.Y1, (i & 4) == 0 ? b.Z0 : b.Z1);

        if (v.Clip is { } clip)
        {
            // A corner on the plane is on both sides of it, and a cut is not exact.
            double slack = 1e-9 * Math.Max(1e-6, Math.Abs(clip.D));
            double[] side = [.. corners.Select(c => Dot(c, clip.Normal) + clip.D)];
            if (side.Min() > slack || v.Section && side.Max() < -slack) return false;
        }
        if (v.HalfPage is not { } half) return true;

        double u0 = double.MaxValue, v0 = double.MaxValue, u1 = double.MinValue, v1 = double.MinValue;
        foreach (var c in corners)
        {
            double pu = Dot(c, v.Right), pv = Dot(c, v.Up);
            if (v.Eye is { } eye)
            {
                var r = new Point3(c.X - eye.X, c.Y - eye.Y, c.Z - eye.Z);
                double ahead = -Dot(r, v.Toward);
                if (!(ahead > 1e-3 * v.Focal)) return true;   // reaches the eye: anywhere on the page
                double s = v.Focal / ahead;
                (pu, pv) = (Dot(eye, v.Right) + s * Dot(r, v.Right), Dot(eye, v.Up) + s * Dot(r, v.Up));
            }
            (u0, v0, u1, v1) = (Math.Min(u0, pu), Math.Min(v0, pv), Math.Max(u1, pu), Math.Max(v1, pv));
        }
        double hu = half.X / v.Scale, hv = half.Y / v.Scale;
        return u1 >= v.Centre.U - hu && u0 <= v.Centre.U + hu && v1 >= v.Centre.V - hv && v0 <= v.Centre.V + hv;
    }

    private static double Dot(Point3 a, Point3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    // ── records ───────────────────────────────────────────────────────────────

    /// <summary>Metres to micrometres, to a millionth of one: finer than any database unit, and without the noise of the conversion.</summary>
    private static double Um(double metres) => Math.Round(metres * 1e6, 6) + 0.0;   // + 0.0: never -0
    private static double[] Um(Point3 p) => [Um(p.X), Um(p.Y), Um(p.Z)];
    private static double[] Xyz(IEnumerable<Point3> points) => [.. points.SelectMany(Um)];
    private static double[] Xy(IEnumerable<Point2> points) => [.. points.SelectMany(p => new[] { Um(p.X), Um(p.Y) })];
    private static double[] Direction(Point3 p) => [p.X + 0.0, p.Y + 0.0, p.Z + 0.0];

    private static PictureView Of(ThreeDPictureView v)
    {
        double k = 1e6 / v.Scale;
        return new()
        {
            Name = v.Name, Toward = Direction(v.Toward), Right = Direction(v.Right), Up = Direction(v.Up),
            PageToPlane = [k, 0, 0, -k, v.Centre.U * 1e6 - k * v.PageCentre.X, v.Centre.V * 1e6 + k * v.PageCentre.Y],
            Eye = v.Eye is { } e ? Um(e) : null, Focal = v.Eye is null ? null : Um(v.Focal),
            Clip = v.Clip is { } c ? new PictureClip { Normal = Direction(c.Normal), D = Um(c.D), Section = v.Section } : null,
        };
    }

    private static PictureObject Of(Em3dSolid s)
    {
        PictureObject r = s.Primitive switch
        {
            Em3dBox b              => new() { Type = "box", Min = Um(b.Min), Max = Um(b.Max) },
            Em3dExtrudedPolygon x  => new() { Type = "prism", Xy = Xy(x.Outline), Holes = HolesOf(x.Holes, Xy), Z0 = Um(x.ZBottom), Z1 = Um(x.ZTop) },
            Em3dCylinder c         => new() { Type = "cylinder", From = Um(c.AxisStart), To = Um(c.AxisEnd), Radius = Um(c.Radius) },
            Em3dSphere q           => new() { Type = "sphere", Center = Um(q.Center), Radius = Um(q.Radius) },
            Em3dTruncatedSphere t  => new() { Type = "sphere", Center = Um(t.Center), Radius = Um(t.Radius), Z0 = Um(t.ZMin), Z1 = Um(t.ZMax) },
            Em3dEllipsoid e        => new() { Type = "ellipsoid", Center = Um(e.Center), SemiAxes = [Um(e.A), Um(e.B), Um(e.C)],
                                              U = Direction(e.U), V = Direction(e.V) },
            Em3dSweep w            => new() { Type = "wire", Xyz = Xyz(w.Path), Rings = [.. w.Rings.Select(Xyz)],
                                              Diameter = Um(w.Diameter), CrossSection = Word(w.Section) },
            Em3dPolyhedron h       => new() { Type = "polyhedron", Xyz = Xyz(h.Vertices), Faces = [.. h.Faces.Select(f => new[] { f.Outer }.Concat(f.Holes)
                                                                                                    .Select(ring => ring.ToArray()).ToArray())] },
            _                      => Mesh(Em3dTessellation.Of(s)),
        };
        (r.Name, r.Material, r.Role) = (s.Name, s.Material, Word(s.Role));
        return r;

        static PictureObject Mesh(Em3dTriangleMesh m)
            => new() { Type = "mesh", Xyz = Xyz(m.Vertices), Triangles = [.. m.Triangles.SelectMany(t => new[] { t.A, t.B, t.C })] };
    }

    private static PictureObject Of(Em3dSheet s) => new()
    {
        Type = "sheet", Name = s.Name, Material = s.Material, Xyz = Xyz(s.Outline.Select(s.World)),
        Holes = HolesOf(s.Holes, h => Xyz(h.Select(s.World))), Thickness = s.ThicknessM > 0 ? Um(s.ThicknessM) : null,
    };

    private static List<double[]>? HolesOf(IReadOnlyList<IReadOnlyList<Point2>> holes, Func<IReadOnlyList<Point2>, double[]> points)
        => holes.Count == 0 ? null : [.. holes.Select(points)];

    private static string Word<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}

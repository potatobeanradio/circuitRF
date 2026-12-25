// VPD-6 — how each 3D picture was looked at, as its data block says it (docs/briefs/brief-vector-picture-data.md). The block is
// ThreeDPictureData's; what is here is where each kind of page puts a point.

using CircuitRF.Design.PictureData;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Render;

public static class Em3dPictureData
{
    /// <summary>A picture of the 3D view, which <paramref name="clip"/> cut when it is given.</summary>
    public static ThreeDPictureView ViewOf(Em3dVectorPicture picture, Em3dSectionPlane? clip)
        => Of(picture.Projection ?? Em3dProjection.Standard(Em3dStandardView.Isometric), "View", picture.Scale, (picture.Width / 2.0, picture.Height / 2.0),
              picture.Centre ?? MiddleOf(picture.Scene)) with
        {
            HalfPage = (picture.Width / 2.0, picture.Height / 2.0),
            Clip = clip is { } c ? (c.Normal, c.D) : null,
        };

    /// <summary>The views of a drawing sheet.</summary>
    public static IReadOnlyList<ThreeDPictureView> ViewsOf(Em3dSheetLayout sheet, IReadOnlyList<Em3dDrawingPanel> panels)
        => [.. panels.Zip(sheet.Views).Select(p => ViewOf(p.First.Scene, p.First.Title, sheet.Scale, (p.Second.MidX, p.Second.MidY), MiddleOf(p.First.Scene)))
                     .OfType<ThreeDPictureView>()];

    /// <summary>The one view of <c>render</c>'s page. Null for a vertical section through two points.</summary>
    public static ThreeDPictureView? ViewOf(Em3dScene scene, Em3dPageLayout page)
        => ViewOf(scene, "View", page.Scale, (page.Area.MidX, page.Area.MidY), new Uv(page.CentreU, page.CentreV));

    private static Uv MiddleOf(Em3dScene scene)
    {
        var (lo, hi) = Em3dDrawingSheet.Extent(scene);
        return new((lo.U + hi.U) / 2, (lo.V + hi.V) / 2);
    }

    private static ThreeDPictureView? ViewOf(Em3dScene scene, string name, double scale, (double, double) at, Uv centre)
    {
        Point3 x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
        // Toward the reader: a section on y has x to the right and z up, so it is seen from -y.
        ThreeDPictureView Section(Point3 toward, Point3 right, Point3 up, Point3 normal)
            => new(name, toward, right, up, scale, at, (centre.U, centre.V)) { Clip = (normal, -scene.At), Section = true };
        return scene.View.Kind switch
        {
            Em3dViewKind.SectionZ => Section(z, x, y, z),
            Em3dViewKind.SectionY => Section(new(0, -1, 0), x, z, y),
            Em3dViewKind.SectionX => Section(x, y, z, x),
            // Em3dSectionScene.Project as the vectors it is a product with: longer than 1, and mirrored, as that picture is.
            Em3dViewKind.Iso => new(name, new(1 / Math.Sqrt(3), 1 / Math.Sqrt(3), 1 / Math.Sqrt(3)), VectorOf(q => q.U), VectorOf(q => q.V),
                                    scale, at, (centre.U, centre.V)),
            Em3dViewKind.Projection when scene.View.Projection is { } p => Of(p, name, scale, at, centre),
            _ => null,
        };

        Point3 VectorOf(Func<Uv, double> part)
            => new(part(Em3dSectionScene.Project(x)), part(Em3dSectionScene.Project(y)), part(Em3dSectionScene.Project(z)));
    }

    private static ThreeDPictureView Of(Em3dProjection p, string name, double scale, (double, double) at, Uv centre)
        => new(name, p.Toward, p.Right, p.Up, scale, at, (centre.U, centre.V)) { Eye = p.Eye, Focal = p.Focal };
}

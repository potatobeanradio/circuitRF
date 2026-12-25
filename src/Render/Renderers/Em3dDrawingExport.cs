// 3D vector copy and drawing export (2026-09-27) — from a request to bytes: which views, which sections, how hidden
// edges are drawn, on what page. Below the firewall, so the 3D editor's Export Drawing… and anything headless make the
// same file from the same problem.

using CircuitRF.Engine.Em3d;
using CircuitRF.Render.Scene3D;
using SkiaSharp;

namespace CircuitRF.Render;

public enum Em3dDrawingFormat { Svg, Pdf }

/// <summary>The sheet sizes a drawing offers, portrait, in points.</summary>
public enum Em3dPageSize { A4, Letter, A3, Tabloid }

/// <summary>What Export Drawing… makes.</summary>
public sealed record Em3dDrawingRequest
{
    /// <summary>The outline views, in the order they are laid out (left to right, then down). Top first, so that on two
    /// columns Top sits over Front and Right beside it, as a third-angle drawing places them.</summary>
    public IReadOnlyList<Em3dStandardView> Views { get; init; } =
        [Em3dStandardView.Top, Em3dStandardView.Isometric, Em3dStandardView.Front, Em3dStandardView.Right];

    /// <summary>The sections (SectionX/Y/Z at a position, metres), after the views, lettered A, B, C … in order.</summary>
    public IReadOnlyList<Em3dView> Sections { get; init; } = [];

    public Em3dHiddenEdges Hidden { get; init; } = Em3dHiddenEdges.Removed;
    public bool Legend { get; init; } = true;
    public bool TextAsPaths { get; init; } = true;
    public Em3dPageSize Page { get; init; } = Em3dPageSize.A4;
    public bool Landscape { get; init; } = true;
    public Em3dDrawingFormat Format { get; init; } = Em3dDrawingFormat.Pdf;

    /// <summary>The title block's name — the document's file name, normally.</summary>
    public string DocumentName { get; init; } = "";

    /// <summary>Solid and sheet names left out of every view — what the 3D view hides.</summary>
    public IReadOnlySet<string>? Omit { get; init; }

    /// <summary>brief-em3d-92 — each object's transparency by name, as the 3D view has it (Scene3DObject.Transparency): a fill is
    /// painted at its alpha, and an object stating any does not hide what is behind it unless <see cref="TransparentObjectsOcclude"/>.</summary>
    public IReadOnlyDictionary<string, Scene3DTransparency>? ObjectTransparency { get; init; }

    /// <summary>
    /// brief-em3d-92 (owner, 2026-09-29) — false (the default): an object with a transparency above 0 does NOT occlude, so the
    /// edges behind it are drawn solid, as seeing through it means on paper. True: it hides them as an opaque object does. Read
    /// in exactly one place, <see cref="Em3dDrawingExport.OutlineOptions"/>, where the occluder set is built — a request property
    /// rather than a constant so Export Drawing… and the CLI can offer it later without a refactor.
    /// </summary>
    public bool TransparentObjectsOcclude { get; init; }

    /// <summary>brief-em3d-101 — the image sheets' pictures by elaborated name (C3dElaboration.Images): each outline view draws them
    /// under its lines; a section draws none.</summary>
    public IReadOnlyDictionary<string, CircuitRF.Design.ThreeD.C3dPlacedImage>? Images { get; init; }

    /// <summary>brief-em3d-101 Phase B — the face images as the 3D view placed them (Scene3DModel.PlacedFaceImages).</summary>
    public IReadOnlyList<Scene3DPlacedFaceImage>? FaceImages { get; init; }

    /// <summary>The de-embedding arrows of the ports selected in the 3D view, drawn over every outline view; a section draws none.</summary>
    public IReadOnlyList<Em3dDeembedArrow> DeembedArrows { get; init; } = [];

    /// <summary>The page, in points, oriented.</summary>
    public (float W, float H) PageSize()
    {
        var (w, h) = Page switch
        {
            Em3dPageSize.Letter  => (612f, 792f),
            Em3dPageSize.A3      => (841.89f, 1190.55f),
            Em3dPageSize.Tabloid => (792f, 1224f),
            _                    => (595.28f, 841.89f),
        };
        return Landscape ? (h, w) : (w, h);
    }
}

/// <summary>
/// 3D editor bugs round 6 — the part of the picture plane a vector picture shows: the 3D view's window, its centre and
/// half-extents in metres. Without one a picture is framed on everything it draws, which is what Copy as Vector did at
/// every zoom — so a close-up could not be copied.
/// </summary>
public readonly record struct Em3dPictureWindow(Uv Centre, double HalfWidth, double HalfHeight);

/// <summary>
/// 3D editor bugs round 6 — what a vector picture of the 3D view carries beside the model, as the view's toolbar has it:
/// the axis indicator (bottom left) and the scale bar (bottom right). Sized in the view's DIPs times
/// <see cref="PagePerDip"/>, so each is the size on the page it is on the screen, relative to the view.
/// </summary>
public sealed record Em3dPictureChrome
{
    /// <summary>Page units per DIP of the view the picture was made from.</summary>
    public double PagePerDip { get; init; } = 1;
    public bool AxisIndicator { get; init; }
    /// <summary>The scale bar: its length in metres and its label, or null for none.</summary>
    public (double Metres, string Label)? ScaleBar { get; init; }

    /// <summary>brief-em3d-144 R-em3d144-5 — the field's legends (top right) when a field is drawn: each the overlay's colour bar, its
    /// range at the ends and its lines, as FieldPicture paints a picture's.</summary>
    public IReadOnlyList<CircuitRF.Render.Scene3D.Fields.FieldPictureLegend> Legends { get; init; } = [];
}

/// <summary>
/// What the 3D view draws over the scene that a vector picture of it carries too — the lumped elements, which are records
/// beside the ports and never objects: segments and labels in world metres, drawn on top as the view draws them.
/// </summary>
public sealed record Em3dPictureMarks(IReadOnlyList<(Point3 A, Point3 B)> Segments, IReadOnlyList<(Point3 At, string Text)> Labels);

/// <summary>One view as a picture, ready to encode: Copy as Vector and Export as Vector.</summary>
public sealed record Em3dVectorPicture(Em3dScene Scene, float Width, float Height, double Scale, Em3dDrawingStyle Style, string? Note)
{
    /// <summary>The picture-plane point at the page's centre; null centres the page on what the scene draws.</summary>
    public Uv? Centre { get; init; }
    /// <summary>The direction it looks along, for the axis indicator.</summary>
    public Em3dProjection? Projection { get; init; }
    public Em3dPictureChrome? Chrome { get; init; }

    public void Draw(SKCanvas canvas)
    {
        Em3dDrawingSheet.DrawPicture(canvas, Width, Height, Scale, Scene, Style, Centre);
        if (Chrome is { } c) Em3dDrawingSheet.DrawChrome(canvas, Width, Height, Scale, Projection, c, Style.TextAsPaths);
    }
    public string Svg() => Em3dDrawingSheet.Svg(Width, Height, Draw);
    public byte[] Pdf() => Em3dDrawingSheet.Pdf(Width, Height, Draw);
    public byte[] Png(float pixelsPerUnit) => Em3dDrawingSheet.Png(Width, Height, pixelsPerUnit, Draw);
}

public static class Em3dDrawingExport
{
    /// <summary><paramref name="problem"/> without the objects <paramref name="omit"/> names.</summary>
    public static Em3dProblem Without(Em3dProblem problem, IReadOnlySet<string>? omit)
        => omit is not { Count: > 0 } ? problem
           : problem with { Solids = [.. problem.Solids.Where(s => !omit.Contains(s.Name))],
                            Sheets = [.. problem.Sheets.Where(s => !omit.Contains(s.Name))] };

    /// <summary>A view pixel's length on a printed page: 1/96 in, in points.</summary>
    private const float PointsPerDip = 0.75f;

    /// <summary>The views and sections <paramref name="request"/> names, each titled; a view's note (hidden edges not
    /// worked out) goes to <paramref name="notes"/>.</summary>
    public static IReadOnlyList<Em3dDrawingPanel> Panels(Em3dProblem problem, Em3dDrawingRequest request, List<string> notes)
    {
        var shown = Without(problem, request.Omit);
        var panels = new List<Em3dDrawingPanel>();
        var options = OutlineOptions(request.Hidden, request.ObjectTransparency, request.TransparentObjectsOcclude);
        foreach (var v in request.Views)
        {
            var p = Em3dProjection.Standard(v);
            var scene = Em3dSectionScene.Outline(shown, p, options, out string? note);
            scene = scene with { Images = [.. Em3dSceneImages.Of(shown, request.Images, p.Project),
                                           .. Em3dSceneImages.OfFaces(request.FaceImages ?? [], p.Project, request.Omit)] };
            if (request.DeembedArrows.Count > 0) scene = scene with { DeembedArrows = Em3dSceneDeembedArrow.Of(request.DeembedArrows, p, PointsPerDip) };
            if (note is not null && !notes.Contains(note)) notes.Add(note);
            panels.Add(new Em3dDrawingPanel(p.Name, scene));
        }
        for (int k = 0; k < request.Sections.Count; k++)
        {
            var scene = Em3dSectionScene.Build(shown, request.Sections[k]);
            panels.Add(new Em3dDrawingPanel(SectionTitle(k, scene), scene));
        }
        return panels;
    }

    /// <summary>
    /// brief-em3d-92 — an outline's options, and THE one place the occluder set is decided: with
    /// <paramref name="transparentObjectsOcclude"/> false, every object that states a transparency above 0 (or sits in an instance
    /// that does) is left out of it — its edges are still drawn, and still hidden by what is opaque in front of them.
    /// </summary>
    public static Em3dOutlineOptions OutlineOptions(Em3dHiddenEdges hidden, IReadOnlyDictionary<string, Scene3DTransparency>? transparency,
                                                    bool transparentObjectsOcclude)
    {
        IReadOnlySet<string>? through = transparentObjectsOcclude || transparency is null ? null
            : transparency.Where(kv => kv.Value.Percent > 0 || kv.Value.Opacity < 1).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        return new Em3dOutlineOptions { Hidden = hidden, NonOccluding = through is { Count: > 0 } ? through : null };
    }

    private static string? Join(string? a, string? b) => a is null ? b : b is null ? a : a + " " + b;

    /// <summary>"Section A–A · XZ at y = 1.2 mm" — lettered in order, as a drawing letters its cuts.</summary>
    public static string SectionTitle(int index, Em3dScene scene)
    {
        string letter = index < 26 ? ((char)('A' + index)).ToString() : "S" + (index + 1);
        return $"Section {letter}–{letter} · {scene.View.Plane.ToUpperInvariant()} at {scene.View.Axis} = " +
               Em3dSectionScene.FormatLength(scene.At);
    }

    /// <summary>The drawing sheet as bytes (SVG text as UTF-8, or PDF).</summary>
    public static byte[] Sheet(Em3dProblem problem, IReadOnlyDictionary<string, SKColor> colours, ColorTheme theme,
                               Em3dDrawingRequest request, out IReadOnlyList<string> notes, out Em3dSheetLayout layout)
        => Sheet(problem, colours, theme, request, out notes, out layout, out _);

    /// <param name="views">Where each view is on the page, for the picture's data block.</param>
    public static byte[] Sheet(Em3dProblem problem, IReadOnlyDictionary<string, SKColor> colours, ColorTheme theme,
                               Em3dDrawingRequest request, out IReadOnlyList<string> notes, out Em3dSheetLayout layout,
                               out IReadOnlyList<CircuitRF.Design.PictureData.ThreeDPictureView> views)
    {
        var said = new List<string>();
        var panels = Panels(problem, request, said);
        var style = new Em3dDrawingStyle(colours, theme, ColorVariant.Light)
        {
            Legend = request.Legend, TextAsPaths = request.TextAsPaths, DocumentName = request.DocumentName,
            ObjectTransparency = request.ObjectTransparency,
            Remark = request.Views.Count == 0 ? null : request.Hidden switch
            {
                Em3dHiddenEdges.Dashed  => "hidden edges dashed",
                Em3dHiddenEdges.Shown   => "hidden edges shown",
                _                       => "hidden edges removed",
            },
        };
        var (w, h) = request.PageSize();
        var l = Em3dDrawingSheet.Layout(w, h, panels, style);
        layout = l;
        views = Em3dPictureData.ViewsOf(l, panels);
        notes = said;
        void Draw(SKCanvas c) => Em3dDrawingSheet.Draw(c, l, panels, style);
        return request.Format == Em3dDrawingFormat.Svg
            ? System.Text.Encoding.UTF8.GetBytes(Em3dDrawingSheet.Svg(w, h, Draw))
            : Em3dDrawingSheet.Pdf(w, h, Draw);
    }

    /// <summary>One outline along <paramref name="projection"/>: what Copy as Vector copies. Framed on
    /// <paramref name="window"/> — the 3D view's, so the picture is what the camera sees at its zoom — or, without one, on
    /// its own content. No legend, no title, labels as outlines, a transparent page; <paramref name="chrome"/>'s axis
    /// indicator and scale bar when given.</summary>
    public static Em3dVectorPicture Picture(Em3dProblem problem, Em3dProjection projection, IReadOnlyDictionary<string, SKColor> colours,
                                            ColorTheme theme, IReadOnlySet<string>? omit, Em3dHiddenEdges hidden = Em3dHiddenEdges.Removed,
                                            float maxSide = 720f, Em3dPictureWindow? window = null, Em3dPictureChrome? chrome = null,
                                            IReadOnlyDictionary<string, Scene3DTransparency>? transparency = null,
                                            IReadOnlyDictionary<string, CircuitRF.Design.ThreeD.C3dPlacedImage>? images = null,
                                            IReadOnlyList<Scene3DPlacedFaceImage>? faceImages = null, Em3dPictureMarks? marks = null,
                                            IReadOnlyList<Em3dPictureField>? fields = null, Em3dPictureMesh? mesh = null,
                                            Em3dSectionPlane? section = null, int bands = Em3dFieldBands.Count, bool fills = false,
                                            Em3dPictureGrid? grid = null, bool? edges = null, IReadOnlySet<string>? vias = null,
                                            IReadOnlyList<Em3dDeembedArrow>? deembedArrows = null, CancellationToken ct = default)
    {
        var request = new Em3dDrawingRequest { Hidden = hidden, ObjectTransparency = transparency };
        var shown = Without(problem, omit);
        // brief-em3d-144 — a field plot is drawn over the lines behind it, as the view draws it: an opaque plot hides the edges and the mesh
        // behind it (Surfaces), and the objects the plots stand in for are left out of the lines as the view leaves them out
        var covered = fields is { Count: > 0 } ? Em3dFieldBands.Covered(fields) : new HashSet<string>();
        var options = OutlineOptions(request.Hidden, request.ObjectTransparency, request.TransparentObjectsOcclude) with
        {
            Whole = true,
            Section = section,
            Vias = vias,
            Surfaces = fields is { Count: > 0 } ? Em3dFieldBands.Surfaces(fields, section) : [],
        };
        var scene = Em3dSectionScene.Outline(covered.Count > 0 ? Without(shown, covered) : shown, projection, options, out string? note,
                                             out var occlusion);
        ct.ThrowIfCancellationRequested();
        // the field plots as colour bands and the mesh as lines, hidden by what hides the lines, kept to the window when there is one
        (Uv, Uv)? frame = window is { HalfWidth: > 0, HalfHeight: > 0 } fw
            ? (new Uv(fw.Centre.U - fw.HalfWidth, fw.Centre.V - fw.HalfHeight), new Uv(fw.Centre.U + fw.HalfWidth, fw.Centre.V + fw.HalfHeight))
            : null;
        if (fills)
        {
            scene = scene with { Fills = Em3dFills.Build(occlusion, frame, out string? fillNote, ct) };
            note = Join(note, fillNote);
        }
        if (fields is { Count: > 0 })
        {
            scene = scene with { Fields = Em3dFieldBands.Build(fields, occlusion, frame, out string? fieldNote, ct, bands) };
            note = Join(note, fieldNote);
        }
        if (grid is not null && frame is { } gridFrame)
        {
            // hidden as the lines are, by the objects and the opaque plots
            var hides = occlusion.HoldsSurfaces || fields is not { Count: > 0 } ? occlusion : occlusion.Variant(null, Em3dFieldBands.Surfaces(fields, section));
            scene = scene with { Grid = Em3dGridLines.Build(grid, hides, gridFrame, out string? gridNote, ct) };
            note = Join(note, gridNote);
        }
        if (omit?.Contains(Scene3DBuilder.AirBoxEdgesName) != true)
        {
            var box = new List<Em3dScenePortLine>();
            var boxEdges = Scene3DBuilder.BoxEdges(problem.Boundary);
            for (int i = 0; i + 1 < boxEdges.Count; i += 2)
                if (projection.ClipNear(boxEdges[i], boxEdges[i + 1]) is { } seg)
                    occlusion.Split(seg.A, seg.B, (x, y, hidden) => { if (!hidden) box.Add(new(projection.Project(x), projection.Project(y))); });
            scene = scene with { AirBox = box };
        }
        if (problem.Ports.Count > 0)
        {
            var (portFills, portLines) = Em3dPortFills.Build(problem.Ports, occlusion, frame, omit, out string? portNote, ct);
            scene = scene with { PortFills = portFills, PortLines = portLines };
            note = Join(note, portNote);
        }
        if (mesh is { Lines.Length: > 0 })
        {
            scene = scene with { Mesh = Em3dMeshLines.Build(mesh, occlusion, frame, out string? meshNote, ct: ct) };
            note = Join(note, meshNote);
        }
        scene = scene with { Images = [.. Em3dSceneImages.Of(shown, images, projection.Project),
                                       .. Em3dSceneImages.OfFaces(faceImages ?? [], projection.Project, omit)] };
        if (marks is not null)
            scene = scene with
            {
                Marks = [.. marks.Segments.Select(m => projection.ClipNear(m.A, m.B)).OfType<(Point3 A, Point3 B)>()
                                          .Select(m => (projection.Project(m.A), projection.Project(m.B)))],
                MarkLabels = [.. marks.Labels.Where(l => projection.Ahead(l.At) >= Em3dProjection.NearFraction * projection.Focal)
                                             .Select(l => (projection.Project(l.At), l.Text))],
            };
        if (deembedArrows is { Count: > 0 })
            scene = scene with { DeembedArrows = Em3dSceneDeembedArrow.Of(deembedArrows, projection, (float)(chrome?.PagePerDip ?? PointsPerDip)) };
        var style = new Em3dDrawingStyle(colours, theme, ColorVariant.Light)
        {
            Legend = false, Transparent = true, ObjectTransparency = transparency, Edges = edges,
        };
        if (window is not { HalfWidth: > 0, HalfHeight: > 0 } win)
        {
            var (w, h, scale) = Em3dDrawingSheet.PictureSize(scene, maxSide);
            return new Em3dVectorPicture(scene, w, h, scale, style, note) { Projection = projection, Chrome = chrome };
        }
        double aspect = win.HalfWidth / win.HalfHeight;
        float pw = aspect >= 1 ? maxSide : (float)(maxSide * aspect), ph = aspect >= 1 ? (float)(maxSide / aspect) : maxSide;
        return new Em3dVectorPicture(scene, pw, ph, pw / (2 * win.HalfWidth), style, note)
        {
            Centre = win.Centre, Projection = projection, Chrome = chrome,
        };
    }
}

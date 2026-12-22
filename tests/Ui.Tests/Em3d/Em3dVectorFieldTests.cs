// brief-em3d-144 — surface field plots in the 3D view's vector picture: hidden where the model hides them (gates 3, 4, 7), drawn as 32
// nested colour bands with no seam (gate 5), one path per band (gate 6).
//
// The pictures are rasterised through Em3dVectorPicture.Png — the draw calls its SVG records. The SVG itself was rasterised with
// Svg.Skia once, outside the suite (src/Render/RESOLVED.md, brief-em3d-144): Svg.Skia's current release brings a SkiaSharp major
// version of its own, which this project cannot load beside the application's.

using System.Text.RegularExpressions;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Fields;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Em3d;

public sealed class Em3dVectorFieldTests(ITestOutputHelper output)
{
    private const double Mm = 1e-3;

    private static readonly FieldQuantity Scalar = new(new FieldArrayInfo("V", 1, false, false), false, FieldMode.Value);
    private static readonly FieldColorScale Unit = new(false, 0, 1, 100, false, "");
    private static readonly IReadOnlyDictionary<string, SKColor> NoColours = new Dictionary<string, SKColor>();

    private static Em3dSolid Box(string name, double x0, double y0, double z0, double x1, double y1, double z1, Em3dRole role = Em3dRole.Conductor)
        => new(name, role == Em3dRole.Conductor ? "Copper" : "FR4", role,
               new Em3dBox(new Point3(x0 * Mm, y0 * Mm, z0 * Mm), new Point3(x1 * Mm, y1 * Mm, z1 * Mm)), 0);

    private static Em3dProblem Problem(params Em3dSolid[] solids)
    {
        var a = Em3dBoundaryKind.Absorbing;
        return new Em3dProblem(solids, [], [], [],
            new Em3dAirBox(new Point3(-50 * Mm, -50 * Mm, -50 * Mm), new Point3(50 * Mm, 50 * Mm, 50 * Mm), new Em3dFaces(a, a, a, a, a, a)),
            new Em3dFrequency(1e9, 1e9, 1, Em3dSweepKind.Linear), 25);
    }

    /// <summary>A sheet at height <paramref name="z"/> mm over x 0-<paramref name="w"/>, y 0-<paramref name="h"/> mm, cut into an
    /// <paramref name="n"/> × <paramref name="n"/> grid of triangle pairs, carrying a value rising linearly from 0 at x = 0 to 1 at x = w.</summary>
    private static Em3dPictureField Ramp(double z, double w = 10, double h = 10, int n = 8, int? transparency = null)
    {
        var v = new List<FieldVertex>();
        FieldVertex At(int i, int j) => new() { X = (float)(i * w / n * Mm), Y = (float)(j * h / n * Mm), Z = (float)(z * Mm), R0 = (float)i / n };
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                v.AddRange([At(i, j), At(i + 1, j), At(i + 1, j + 1), At(i, j), At(i + 1, j + 1), At(i, j + 1)]);
        return new Em3dPictureField("ramp", [.. v], Scalar, Unit, 0) { Transparency = transparency };
    }

    private static Em3dVectorPicture Picture(Em3dProblem problem, Em3dProjection projection, params Em3dPictureField[] fields)
        => Em3dDrawingExport.Picture(problem, projection, NoColours, ColorTheme.BuiltIn, null, fields: fields);

    private static Em3dProjection Perspective(Em3dProjection p, Point3 at, double distance)
        => p.WithEye(new Point3(at.X + distance * p.Toward.X, at.Y + distance * p.Toward.Y, at.Z + distance * p.Toward.Z), distance);

    /// <summary>The page point of a world point.</summary>
    private static SKPoint Page(Em3dVectorPicture pic, Em3dProjection p, Point3 x)
    {
        var (lo, hi) = Em3dDrawingSheet.Extent(pic.Scene);
        var c = pic.Centre ?? new Uv((lo.U + hi.U) / 2, (lo.V + hi.V) / 2);
        var q = p.Project(x);
        return new SKPoint((float)(pic.Width / 2 + (q.U - c.U) * pic.Scale), (float)(pic.Height / 2 - (q.V - c.V) * pic.Scale));
    }

    private static SKBitmap Raster(Em3dVectorPicture pic, float k)
    {
        using var ms = new MemoryStream(pic.Png(k));
        return SKBitmap.Decode(ms);
    }

    private static SKColor MapAt(double t)
    {
        var (r, g, b) = ColorMap3D.For(Scalar).Sample((float)t);
        return new SKColor(r, g, b);
    }

    private static int Distance(SKColor a, SKColor b) => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    /// <summary>Whether <paramref name="c"/> is one of the field map's colours (within a band's step and antialiasing).</summary>
    private static bool IsMapColour(SKColor c) => c.Alpha > 200 && Enumerable.Range(0, 101).Any(i => Distance(c, MapAt(i / 100.0)) <= 6);

    // ── gate 3: hidden ──────────────────────────────────────────────────────────────────────────

    /// <summary>A sheet carrying a field rising from 0 to 1, with a box in front of its left half: inside the box's projected outline
    /// there is no field colour, and outside it the colours are the map's — orthographic and in perspective.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gate3_AFieldBehindABox_IsHiddenWhereTheBoxIs_AndTheMapsColoursElsewhere(bool perspective)
    {
        var problem = Problem(Box("box", -1, -1, 2, 5, 11, 4));
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        var p = perspective ? Perspective(top, new Point3(5 * Mm, 5 * Mm, 0), 60 * Mm) : top;
        var pic = Picture(problem, p, Ramp(0));
        Assert.Single(pic.Scene.Fields);
        using var bmp = Raster(pic, 2);
        int behind = 0, shown = 0;
        for (double x = 0.5; x < 10; x += 0.5)
            for (double y = 0.5; y < 10; y += 0.5)
            {
                // the box's top face is nearer than the field everywhere it covers; perspective widens it, so test inside its TOP face
                var pt = Page(pic, p, new Point3(x * Mm, y * Mm, (x < 5 ? 4 : 0) * Mm));
                var c = bmp.GetPixel((int)(pt.X * 2), (int)(pt.Y * 2));
                if (x < 4.5) { Assert.False(c.Alpha > 0 && IsMapColour(c), $"field colour {c} behind the box at ({x}, {y}) mm"); behind++; }
                else if (x > 5.5 && !perspective || x > 6.5)
                {
                    Assert.True(IsMapColour(c), $"{c} at ({x}, {y}) mm is not the map's");
                    Assert.True(Distance(c, MapAt(x / 10)) <= 12, $"{c} at x = {x} mm, the map there is {MapAt(x / 10)}");
                    shown++;
                }
            }
        Assert.True(behind > 50 && shown > 50);
    }

    // ── gate 4: not hidden by its own surface ───────────────────────────────────────────────────

    /// <summary>A field on the top face of a solid lying on a slab is drawn whole, seen from the top and from the isometric: the
    /// tolerance keeps it from vanishing into the solid it is drawn on, or the slab under it.</summary>
    [Fact]
    public void Gate4_AFieldOnASolidsTopFace_IsDrawnWhole()
    {
        var problem = Problem(Box("slab", -2, -2, -1, 12, 12, 0, Em3dRole.Dielectric), Box("trace", 0, 0, 0, 10, 10, 0.035));
        var field = Ramp(0.035);
        foreach (var view in new[] { Em3dStandardView.Top, Em3dStandardView.Isometric })
        {
            var p = Em3dProjection.Standard(view);
            var pic = Picture(problem, p, field);
            double area = Area(pic.Scene.Fields.Single().Bands[0].Rings);
            double whole = Area([[.. new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0), (0.0, 10.0) }
                                    .Select(c => p.Project(new Point3(c.Item1 * Mm, c.Item2 * Mm, 0.035 * Mm)))]]);
            Assert.True(Math.Abs(area - whole) <= 1e-6 * whole, $"{view}: drawn {area / whole:P4} of the face");
        }
    }

    /// <summary>Signed area of rings, even-odd: the sum of their absolute areas less the holes' (a band's shape has outers and holes of
    /// opposite turn).</summary>
    private static double Area(IReadOnlyList<IReadOnlyList<Uv>> rings)
        => Math.Abs(rings.Sum(r =>
        {
            double a = 0;
            for (int i = 0; i < r.Count; i++) { var p = r[i]; var q = r[(i + 1) % r.Count]; a += p.U * q.V - q.U * p.V; }
            return a / 2;
        }));

    // ── gate 5: bands ───────────────────────────────────────────────────────────────────────────

    /// <summary>The linear field gives 32 bands in order, each the map at its centre; band k's (nested) shape is the part of the sheet
    /// at or above k/32; and at 4× no pixel inside the sheet is background — the bands overlap rather than meet.</summary>
    [Fact]
    public void Gate5_ALinearField_Is32NestedBandsInOrder_EachTheMapAtItsCentre_WithNoSeam()
    {
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        var problem = Problem(Box("post", 20, 20, -1, 21, 21, 0));
        var pic = Picture(problem, top, Ramp(0));
        var field = pic.Scene.Fields.Single();
        Assert.True(field.Nested);
        Assert.Equal(Enumerable.Range(0, Em3dFieldBands.Count), field.Bands.Select(b => b.Index));
        foreach (var b in field.Bands)
        {
            Assert.True(Distance(b.Colour, MapAt((b.Index + 0.5) / Em3dFieldBands.Count)) <= 1, $"band {b.Index}");
            double expected = (1 - (double)b.Index / Em3dFieldBands.Count) * 100 * Mm * Mm;
            Assert.True(Math.Abs(Area(b.Rings) - expected) <= 1e-6 * 100 * Mm * Mm, $"band {b.Index}: {Area(b.Rings)} m², expected {expected}");
        }

        using var bmp = Raster(pic, 4);
        var lo = Page(pic, top, new Point3(0, 10 * Mm, 0)); var hi = Page(pic, top, new Point3(10 * Mm, 0, 0));
        int seen = 0;
        for (int y = (int)(lo.Y * 4) + 2; y < (int)(hi.Y * 4) - 2; y++)
            for (int x = (int)(lo.X * 4) + 2; x < (int)(hi.X * 4) - 2; x++)
            {
                var c = bmp.GetPixel(x, y);
                Assert.True(c.Alpha == 255, $"pixel ({x}, {y}) is {c}: the background shows through");
                seen++;
            }
        Assert.True(seen > 100_000);
    }

    /// <summary>Every number of bands Settings offers, the largest included, gives that many nested bands in order, band k the sheet at
    /// or above k/n.</summary>
    [Fact]
    public void EveryOfferedBandCount_GivesThatManyBands_EachTheSheetAboveIt()
    {
        var problem = Problem(Box("post", 20, 20, -1, 21, 21, 0));
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        Em3dSectionScene.Outline(problem, top, new Em3dOutlineOptions(), out _, out var occlusion);
        Assert.Equal(256, Em3dFieldBands.Choices.Max());
        foreach (int n in Em3dFieldBands.Choices)
        {
            var field = Em3dFieldBands.Build([Ramp(0)], occlusion, null, out _, count: n).Single();
            Assert.Equal(Enumerable.Range(0, n), field.Bands.Select(b => b.Index));
            foreach (var b in field.Bands)
            {
                double expected = (1 - (double)b.Index / n) * 100 * Mm * Mm;
                Assert.True(Math.Abs(Area(b.Rings) - expected) <= 1e-6 * 100 * Mm * Mm, $"{n} bands, band {b.Index}: {Area(b.Rings)} m², expected {expected}");
            }
        }
    }

    /// <summary>A plot with a Transparency is painted as exact, separate bands at its alpha: band k's shape is the sheet between k/32
    /// and (k+1)/32 only.</summary>
    [Fact]
    public void ATransparentPlot_IsExactBandsAtItsAlpha()
    {
        var pic = Picture(Problem(Box("post", 20, 20, -1, 21, 21, 0)), Em3dProjection.Standard(Em3dStandardView.Top), Ramp(0, transparency: 40));
        var field = pic.Scene.Fields.Single();
        Assert.False(field.Nested);
        Assert.Equal(153, field.Alpha);
        Assert.All(field.Bands, b => Assert.True(Math.Abs(Area(b.Rings) - 100 * Mm * Mm / Em3dFieldBands.Count) <= 1e-6 * 100 * Mm * Mm));
    }

    // ── gate 6: size ────────────────────────────────────────────────────────────────────────────

    /// <summary>A field of about 100,000 triangles (a wavy value over a 224 × 224 grid) writes at most one path per band.</summary>
    [Fact]
    public void Gate6_AHundredThousandTriangles_WriteOnePathPerBand()
    {
        const int n = 224;
        var v = new FieldVertex[n * n * 6];
        int at = 0;
        FieldVertex At(int i, int j)
        {
            double x = i * 10.0 / n, y = j * 10.0 / n;
            return new FieldVertex { X = (float)(x * Mm), Y = (float)(y * Mm), R0 = (float)(0.5 + 0.25 * Math.Sin(x) + 0.25 * Math.Cos(1.3 * y)) };
        }
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                foreach (var q in new[] { At(i, j), At(i + 1, j), At(i + 1, j + 1), At(i, j), At(i + 1, j + 1), At(i, j + 1) }) v[at++] = q;
        var problem = Problem(Box("post", 20, 20, -1, 21, 21, 0));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var pic = Picture(problem, Em3dProjection.Standard(Em3dStandardView.Isometric), new Em3dPictureField("wave", v, Scalar, Unit, 0));
        string svg = pic.Svg();
        int bands = pic.Scene.Fields.Single().Bands.Count;
        int paths = Regex.Matches(svg, "<path").Count;
        output.WriteLine($"{v.Length / 3:N0} triangles, {bands} bands, {paths} paths, {svg.Length / 1024.0 / 1024.0:N2} MB, {watch.Elapsed.TotalSeconds:N1} s");
        // the post's own edges are lines (Skia writes a line as a path too), so: the bands, plus one per drawn line at most, plus the
        // air box's one path
        int box = pic.Scene.AirBox.Count > 0 ? 1 : 0;
        Assert.True(paths <= bands + pic.Scene.Lines.Count + box, $"{paths} paths for {bands} bands, {pic.Scene.Lines.Count} lines and {box} air box");
    }

    // ── gate 7: budget ──────────────────────────────────────────────────────────────────────────

    /// <summary>Over the triangle budget the field is left out — never drawn through the model — and the note says why.</summary>
    [Fact]
    public void Gate7_OverTheTriangleBudget_TheFieldIsLeftOut_AndTheNoteSaysWhy()
    {
        var problem = Problem([.. Enumerable.Range(0, 40).Select(i => new Em3dSolid("c" + i, "Copper", Em3dRole.Conductor,
            new Em3dSphere(new Point3(i * Mm, 0, 5 * Mm), 0.4 * Mm), 0))]);
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        var scene = Em3dSectionScene.Outline(problem, top, new Em3dOutlineOptions { TriangleBudget = 100 }, out _, out var occlusion);
        Assert.True(occlusion.OverBudget);
        var fields = Em3dFieldBands.Build([Ramp(0)], occlusion, null, out string? note);
        Assert.Empty(fields);
        Assert.NotNull(note);
        Assert.Contains("left out", note, StringComparison.Ordinal);
        Assert.Contains("over the 100", note, StringComparison.Ordinal);
    }

    // ── gate 8: mesh ────────────────────────────────────────────────────────────────────────────

    /// <summary>A meshed 2 mm box, each face's interior mesh edges in a colour of its own: seen from the isometric the three faces toward
    /// the viewer show all their edges and the three far faces none. Over the cap there is no mesh and the note says
    /// why.</summary>
    [Fact]
    public void Gate8_AMeshedBox_ShowsTheNearFacesEdges_AndNoneOfTheFarFaces_AndOverTheCapNone()
    {
        const int n = 6;
        double s = 2.0 / n;
        var lines = new List<Scene3DVertex>();
        var length = new Dictionary<uint, double>();
        // face: the fixed axis, its value (mm) and its colour; edges inside the face only (not on its border)
        (int Axis, double At, uint Ink)[] faces =
        [
            (0, 2, Scene3DVertex.Pack(200, 0, 0, 255)), (1, 2, Scene3DVertex.Pack(0, 200, 0, 255)), (2, 2, Scene3DVertex.Pack(0, 0, 200, 255)),
            (0, 0, Scene3DVertex.Pack(90, 0, 0, 255)), (1, 0, Scene3DVertex.Pack(0, 90, 0, 255)), (2, 0, Scene3DVertex.Pack(0, 0, 90, 255)),
        ];
        foreach (var (axis, at, ink) in faces)
        {
            Point3 P(double a, double b) => axis switch
            {
                0 => new(at * Mm, a * Mm, b * Mm), 1 => new(a * Mm, at * Mm, b * Mm), _ => new(a * Mm, b * Mm, at * Mm),
            };
            void Edge(Point3 x, Point3 y)
            {
                lines.Add(new Scene3DVertex((float)x.X, (float)x.Y, (float)x.Z, 0, ink));
                lines.Add(new Scene3DVertex((float)y.X, (float)y.Y, (float)y.Z, 0, ink));
            }
            for (int i = 1; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    Edge(P(i * s, j * s), P(i * s, (j + 1) * s));      // lines across the face, inside it
                    Edge(P(j * s, i * s), P((j + 1) * s, i * s));
                }
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    Edge(P(i * s, j * s), P((i + 1) * s, (j + 1) * s)); // each cell's diagonal
        }
        var problem = Problem(Box("box", 0, 0, 0, 2, 2, 2));
        var iso = Em3dProjection.Standard(Em3dStandardView.Isometric);
        var mesh = new Em3dPictureMesh([.. lines], (0, 0, 0));
        var pic = Em3dDrawingExport.Picture(problem, iso, NoColours, ColorTheme.BuiltIn, null, mesh: mesh);
        Assert.Null(pic.Note);
        var drawn = pic.Scene.Mesh.ToDictionary(m => (m.Colour.Red, m.Colour.Green, m.Colour.Blue), m => m.Polylines.Sum(Length));
        foreach (var (axis, at, ink) in faces)
        {
            var key = ((byte)(ink & 0xFF), (byte)((ink >> 8) & 0xFF), (byte)((ink >> 16) & 0xFF));
            double got = drawn.GetValueOrDefault(key);
            double all = Enumerable.Range(0, lines.Count / 2).Where(e => lines[2 * e].Rgba == ink)
                                   .Sum(e => Dist(iso.Project(At(lines[2 * e])), iso.Project(At(lines[2 * e + 1]))));
            double toward = axis == 0 ? iso.Toward.X : axis == 1 ? iso.Toward.Y : iso.Toward.Z;
            if (toward > 0 == at > 0) Assert.True(Math.Abs(got - all) <= 1e-6 * all, $"near face {axis}: drew {got / all:P3} of its edges");
            else Assert.True(got == 0, $"far face {axis}: drew {got / Mm:G4} mm of edges");
        }

        var none = Em3dMeshLines.Build(mesh, Occlusion(problem, iso), null, out string? note, maxEdges: lines.Count / 2 - 1);
        Assert.Empty(none);
        Assert.Contains("left out", note, StringComparison.Ordinal);
        Assert.Contains($"over the {lines.Count / 2 - 1:N0}", note, StringComparison.Ordinal);

        static Point3 At(Scene3DVertex v) => new(v.X, v.Y, v.Z);
        static double Dist(Uv a, Uv b) => Math.Sqrt((a.U - b.U) * (a.U - b.U) + (a.V - b.V) * (a.V - b.V));
        static double Length(IReadOnlyList<Uv> l) => Enumerable.Range(1, l.Count - 1).Sum(i => Dist(l[i - 1], l[i]));
        static Em3dOcclusion Occlusion(Em3dProblem p, Em3dProjection pr)
        {
            Em3dSectionScene.Outline(p, pr, null, out _, out var o);
            return o;
        }
    }

    // ── gate 9: section ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A 10 × 10 × 2 mm slab cut on the section plane x = 5 mm (x ≤ 5 kept), seen from +x — the cut face toward the viewer — with a box
    /// standing on the removed half: the picture shows the cut's outline (the rectangle at x = 5) and nothing of the box. A ClipPlane
    /// plot's slice inside the slab at x = 3 mm is drawn whole: the view's section plane never removes it, and with the front of the slab
    /// cut away nothing hides it — as the view shows it. The same slice not marked unclipped lies on the kept side and is drawn too, and
    /// one at x = 7 mm on the removed side is not.
    /// </summary>
    [Fact]
    public void Gate9_ASectionThroughASlab_ShowsTheCutOutline_NothingOfTheRemovedHalf_AndTheSliceInside()
    {
        var problem = Problem(Box("slab", 0, 0, 0, 10, 10, 2, Em3dRole.Dielectric), Box("gone", 7, 3, 2, 9, 6, 3));
        var right = Em3dProjection.Standard(Em3dStandardView.Right);
        var plane = new Em3dSectionPlane(new Point3(1, 0, 0), -5 * Mm);
        Em3dPictureField Slice(double x, bool unclipped)
        {
            var v = new List<FieldVertex>();
            FieldVertex At(double y, double z) => new() { X = (float)(x * Mm), Y = (float)(y * Mm), Z = (float)(z * Mm), R0 = (float)((y - 1) / 8) };
            v.AddRange([At(1, 0.5), At(9, 0.5), At(9, 1.5), At(1, 0.5), At(9, 1.5), At(1, 1.5)]);
            return new Em3dPictureField("slice", [.. v], Scalar, Unit, 0) { Unclipped = unclipped };
        }
        var pic = Em3dDrawingExport.Picture(problem, right, NoColours, ColorTheme.BuiltIn, null, fields: [Slice(3, true)], section: plane);

        Assert.DoesNotContain(pic.Scene.Lines, l => l.Object == "gone");
        // the cut's rectangle, seen face on: y 0-10 by z 0-2 at x = 5, each side drawn along its whole length (the cut is open, as the
        // view's is, so the far face's outline seen through it lands on the same lines)
        double Along(Point3 a, Point3 b)
        {
            Uv pa = right.Project(a), pb = right.Project(b);
            double len = Math.Sqrt((pb.U - pa.U) * (pb.U - pa.U) + (pb.V - pa.V) * (pb.V - pa.V)), covered = 0;
            foreach (var l in pic.Scene.Lines.Where(l => l.Object == "slab"))
            {
                double Off(Uv q) => Math.Abs((pb.U - pa.U) * (q.V - pa.V) - (pb.V - pa.V) * (q.U - pa.U)) / len;
                if (Off(l.A) > 1e-9 || Off(l.B) > 1e-9) continue;
                covered += Math.Sqrt((l.B.U - l.A.U) * (l.B.U - l.A.U) + (l.B.V - l.A.V) * (l.B.V - l.A.V));
            }
            return covered / len;
        }
        Point3 P(double y, double z) => new(5 * Mm, y * Mm, z * Mm);
        Assert.True(Along(P(0, 0), P(10, 0)) >= 1 - 1e-6);
        Assert.True(Along(P(0, 2), P(10, 2)) >= 1 - 1e-6);
        Assert.True(Along(P(0, 0), P(0, 2)) >= 1 - 1e-6);
        Assert.True(Along(P(10, 0), P(10, 2)) >= 1 - 1e-6);

        double whole = 8 * 1 * Mm * Mm;
        Assert.Equal(1, Area(pic.Scene.Fields.Single().Bands[0].Rings) / whole, 6);
        var kept = Em3dDrawingExport.Picture(problem, right, NoColours, ColorTheme.BuiltIn, null, fields: [Slice(3, false)], section: plane);
        Assert.Equal(1, Area(kept.Scene.Fields.Single().Bands[0].Rings) / whole, 6);
        var removed = Em3dDrawingExport.Picture(problem, right, NoColours, ColorTheme.BuiltIn, null, fields: [Slice(7, false)], section: plane);
        Assert.Empty(removed.Scene.Fields);

        // without the section, the uncut slab's +x face hides the slice
        var uncut = Em3dDrawingExport.Picture(problem, right, NoColours, ColorTheme.BuiltIn, null, fields: [Slice(3, true)]);
        Assert.Empty(uncut.Scene.Fields);
    }

    // ── a field over the lines ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Seen from the top, an opaque plot at z = 2 mm hides the edges of a box under it and none of a box over it, and the object it
    /// stands in for is not drawn at all — as the 3D view draws them. Given a transparency, it hides nothing and its object is drawn.
    /// </summary>
    [Fact]
    public void AnOpaquePlot_HidesTheLinesBehindIt_NotThoseInFront_AndItsObjectIsLeftOut()
    {
        var problem = Problem(Box("under", 2, 2, 0, 4, 4, 1), Box("over", 6, 6, 3, 8, 8, 4), Box("covered", 0, 0, 1.9, 10, 1, 2));
        var top = Em3dProjection.Standard(Em3dStandardView.Top);
        var opaque = Ramp(2) with { Covered = ["covered"] };
        var pic = Picture(problem, top, opaque);
        Assert.DoesNotContain(pic.Scene.Lines, l => l.Object == "under");
        Assert.DoesNotContain(pic.Scene.Lines, l => l.Object == "covered");
        Assert.Equal(4, pic.Scene.Lines.Count(l => l.Object == "over"));

        var seeThrough = Picture(problem, top, Ramp(2, transparency: 40) with { Covered = ["covered"] });
        Assert.Contains(seeThrough.Scene.Lines, l => l.Object == "under");
        Assert.Contains(seeThrough.Scene.Lines, l => l.Object == "covered");
    }

    /// <summary>A band's union leaves out an island and a hole thinner than <see cref="Em3dFieldBands.MinWidth"/> of the picture (and
    /// the island inside the hole with it), and keeps one just wider.</summary>
    [Fact]
    public void ABandsUnion_LeavesOutIslandsAndHolesThinnerThanTheMinimum()
    {
        const long S = 1_000_000_000;   // the picture, in the union's units
        long w = (long)(Em3dFieldBands.MinWidth * S);
        Clipper2Lib.Path64 Rect(long x0, long y0, long x1, long y1, bool hole = false)
        {
            Clipper2Lib.Path64 r = [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];
            if (hole) r.Reverse();
            return r;
        }
        var shape = new Clipper2Lib.Paths64
        {
            Rect(0, 0, S / 2, S / 2),
            Rect(S / 10, S / 10, S / 5, S / 10 + w / 2, hole: true),      // a hole a hair wide …
            Rect(S / 10, S / 10, S / 5, S / 10 + w / 4),                  // … with an island in it
            Rect(S * 6 / 10, 0, S * 9 / 10, w / 2),                       // a thin island on its own
            Rect(S * 6 / 10, S / 4, S * 9 / 10, S / 4 + 3 * w),            // one wide enough to keep
        };
        var kept = Em3dFieldBands.Union(shape, w);
        Assert.Equal(2, kept.Count);
        Assert.Equal((double)S / 2 * S / 2 + (S * 3 / 10.0) * 3 * w, kept.Sum(r => Math.Abs(Clipper2Lib.Clipper.Area(r))), 0);
    }
}

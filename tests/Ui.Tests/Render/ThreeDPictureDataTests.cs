// VPD-6 — a 3D picture's data (docs/briefs/brief-vector-picture-data.md): the camera always, the objects only when asked for, and
// the same model back from them.

using System.Text.Json;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.PictureData;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using SkiaSharp;

namespace CircuitRF.Ui.Tests.Render;

public sealed class ThreeDPictureDataTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-vpd6-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private const double Um = 1e-6;
    private static Point3 P(double x, double y, double z) => new(x * Um, y * Um, z * Um);
    private static Point2 Q(double x, double y) => new(x * Um, y * Um);

    /// <summary>One of each: a slab, a pad with a hole, a via, a ball, a bond wire, a block with six named faces, two sheets, and
    /// a part far off to the side.</summary>
    private static Em3dProblem Problem()
    {
        Point3[] path = [P(0, 0, 60), P(50, 0, 120), P(150, 0, 60)];
        var rings = path.Select(c => (IReadOnlyList<Point3>)[new(c.X, c.Y - 10 * Um, c.Z), new(c.X, c.Y + 10 * Um, c.Z), new(c.X, c.Y, c.Z + 15 * Um)]).ToList();
        Em3dSolid[] solids =
        [
            new("slab", "Board", Em3dRole.Dielectric, new Em3dBox(P(-200, -200, 0), P(200, 200, 50)), 0),
            new("U1/pad", "Metal", Em3dRole.Conductor, new Em3dExtrudedPolygon([Q(0, 0), Q(100, 0), Q(100, 80), Q(0, 80)],
                [[Q(20, 20), Q(20, 40), Q(40, 40), Q(40, 20)]], 50 * Um, 53 * Um), 1),
            new("via", "Metal", Em3dRole.Conductor, new Em3dCylinder(P(10, 10, 0), P(10, 10, 50), 5 * Um), 2),
            new("ball", "Metal", Em3dRole.Conductor, new Em3dSphere(P(0, 0, 60), 12 * Um), 3),
            new("wire", "Metal", Em3dRole.Conductor, new Em3dSweep(path, Em3dSection.Hexagon, 25 * Um, rings), 4),
            new("block", "Metal", Em3dRole.Conductor, C3dLowering.BoxPolyhedron(new Em3dBox(P(-50, -50, 50), P(-20, -20, 70))), 5),
            new("far", "Metal", Em3dRole.Conductor, new Em3dBox(P(5000, 0, 0), P(5100, 100, 50)), 6),
        ];
        Em3dSheet[] sheets =
        [
            new("plane", "Metal", [Q(-200, -200), Q(200, -200), Q(200, 200), Q(-200, 200)], [], 0, 2 * Um, 7),
            new("wall", "Metal", [Q(0, 0), Q(100, 0), Q(100, 50)], [], 0, 0, 8)
                { Frame = new Em3dPlaneFrame(P(0, 30, 0), new Point3(1, 0, 0), new Point3(0, 0, 1)) },
        ];
        var walls = new Em3dFaces(Em3dBoundaryKind.Absorbing, Em3dBoundaryKind.Absorbing, Em3dBoundaryKind.Absorbing,
                                  Em3dBoundaryKind.Absorbing, Em3dBoundaryKind.Absorbing, Em3dBoundaryKind.Absorbing);
        return new(solids, sheets, [new("Board", 4.4, null, 0.02, 1, 0), new("Metal", 1, null, 0, 1, 4e7), new("Unused", 9, null, 0, 1, 0)], [],
                   new(P(-300, -300, -50), P(5200, 300, 300), walls), new(1e9, 2e9, 2, Em3dSweepKind.Linear), 25);
    }

    private static readonly ThreeDPictureScene Scene = new(Problem(), new HashSet<string> { "ball" }, 1000, LayoutUnit.Mil);

    private static Em3dVectorPicture Picture(Em3dProjection from)
        => Em3dDrawingExport.Picture(Scene.Problem, from, new Dictionary<string, SKColor>(), ColorTheme.BuiltIn, Scene.Hidden,
                                     window: new Em3dPictureWindow(from.Project(P(0, 0, 0)), 400 * Um, 300 * Um));

    /// <summary>A page point worked out from the block alone is where the picture draws it, with and without perspective.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCamera_IsAlwaysThere_AndTheObjectsAreNot(bool perspective)
    {
        var from = Em3dProjection.Standard(Em3dStandardView.Isometric);
        if (perspective) from = from.WithEye(new Point3(from.Toward.X * 1e-3, from.Toward.Y * 1e-3, from.Toward.Z * 1e-3), 1e-3);
        var picture = Picture(from);
        var block = ThreeDPictureData.Build(Scene, [Em3dPictureData.ViewOf(picture, null)], includeObjects: false);

        foreach (string secret in new[] { "slab", "pad", "Board", "Metal", "\"objects\"", "\"materials\"" }) Assert.DoesNotContain(secret, block.Json);
        var (none, why) = PictureDataReader.Parse(block.Json);
        Assert.Null(none);
        Assert.Contains("Stackup", why);

        var view = JsonDocument.Parse(block.Json).RootElement.GetProperty("views")[0];
        double[] V(string name) => [.. view.GetProperty(name).EnumerateArray().Select(e => e.GetDouble())];
        double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        double[] p = [70, -40, 53], right = V("right"), up = V("up"), m = V("pageToPlane");
        double u = Dot(p, right), v = Dot(p, up);
        if (perspective)
        {
            double[] eye = V("eye"), r = [p[0] - eye[0], p[1] - eye[1], p[2] - eye[2]];
            double s = view.GetProperty("focal").GetDouble() / -Dot(r, V("toward"));
            (u, v) = (s * Dot(r, right) + Dot(eye, right), s * Dot(r, up) + Dot(eye, up));
        }
        var drawn = from.Project(P(70, -40, 53));
        double px = picture.Width / 2 + (drawn.U - picture.Centre!.Value.U) * picture.Scale, py = picture.Height / 2 - (drawn.V - picture.Centre.Value.V) * picture.Scale;
        Assert.Equal(m[0] * px + m[2] * py + m[4], u, 6);
        Assert.Equal(m[1] * px + m[3] * py + m[5], v, 6);
    }

    /// <summary>Written, put in a file, read and lowered again, every object is the solid it was; hidden and off the page are not in it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheObjects_ComeBackAsTheSameModel(bool pdf)
    {
        var picture = Picture(Em3dProjection.Standard(Em3dStandardView.Isometric));
        string json = ThreeDPictureData.Build(Scene, [Em3dPictureData.ViewOf(picture, null)], includeObjects: true).Json;
        byte[] file = pdf ? PictureDataCarrier.AddToPdf(picture.Pdf(), json) : System.Text.Encoding.UTF8.GetBytes(PictureDataCarrier.AddToSvg(picture.Svg(), json));
        var read = Assert.Single(PictureDataReader.Read(file, "Shot").Pictures);
        Assert.Equal("3D view, 7 objects", read.Summary);

        // The technology has one of the two materials, and another value for it.
        var tech = new Technology { Name = "t", Materials = { new TechMaterial { Name = "Board", Epsr = 3, TanD = 0.02 } } };
        var made = PictureThreeDImport.Import(read.Drawing, _root, read.Name, tech, null);
        Assert.Empty(made.Warnings);
        Assert.Contains(made.Notes, n => n.Contains("'Board'", StringComparison.Ordinal));
        Assert.Equal(("Metal", 4e7), (Assert.Single(made.MaterialsToAdd).Name, made.MaterialsToAdd[0].Sigma20));

        var doc = C3dPersistence.LoadFromFile(made.ViewPath!);
        Assert.Equal(["slab", "U1_pad", "via", "wire", "block", "plane", "wall"], doc.Objects.Select(o => o.Name));
        Assert.Equal(LayoutUnit.Mil, doc.DisplayUnit);
        Assert.Empty(C3dValidation.Validate(doc).Where(d => d.Severity == CircuitRF.Diagnostics.DiagnosticSeverity.Error));

        // Drawn by name with the slash the picture had.
        var before = Scene.Problem.Solids.ToDictionary(s => s.Name.Replace('/', '_'), s => (s.Material, Em3dProblem.Bounds(s.Primitive), Volume(s)));
        foreach (var s in Scene.Problem.Sheets) before[s.Name] = (s.Material, s.WorldBounds(), 0);
        foreach (var o in doc.Objects)
        {
            var lowered = C3dLowering.Lower(o, C3dTransform.Identity, doc.DbuPerMicron)!;
            var solid = lowered.Solid is { } prim ? new Em3dSolid(o.Name, "", Em3dRole.Air, prim, 0) : null;
            var sheet = lowered.Sheet;
            var (material, box, volume) = before[o.Name];
            Assert.Equal(material, o.Material);
            Same(box, solid is not null ? Em3dProblem.Bounds(solid.Primitive)
                      : new Em3dSheet("", "", sheet!.Outline, sheet.Holes, sheet.Z, 0, 0) { Frame = sheet.Frame }.WorldBounds());
            if (solid is not null) Assert.Equal(volume, Volume(solid), 1e-3 * volume);
        }
        Assert.Equal(2, ((C3dSheet)doc.Objects[5]).ThicknessUm!.Value, 6);

        static double Volume(Em3dSolid s)
        {
            var mesh = Em3dTessellation.Of(s);
            return new Em3dPolyhedron(mesh.Vertices, [.. mesh.Triangles.Select(t => new Em3dFace([t.A, t.B, t.C], [], ""))]).SignedVolume();
        }
        static void Same((double X0, double Y0, double Z0, double X1, double Y1, double Z1) a, (double X0, double Y0, double Z0, double X1, double Y1, double Z1) b)
        {
            foreach (var (x, y) in new[] { (a.X0, b.X0), (a.Y0, b.Y0), (a.Z0, b.Z0), (a.X1, b.X1), (a.Y1, b.Y1), (a.Z1, b.Z1) })
                Assert.Equal(x, y, 0.6e-9);   // the view's grid is 1 nm
        }
    }

    /// <summary>What the clip plane has cut away is not on the page, and a section shows only what it goes through.</summary>
    [Fact]
    public void ACutView_HoldsWhatIsLeft()
    {
        string[] Names(ThreeDPictureView view)
            => [.. PictureDataReader.Parse(ThreeDPictureData.Build(Scene, [view], true).Json).Drawing!.Objects.Select(o => o.Name)];
        var whole = Em3dPictureData.ViewOf(Picture(Em3dProjection.Standard(Em3dStandardView.Isometric)), new Em3dSectionPlane(new Point3(0, 0, 1), -52 * Um));
        Assert.Equal(["slab", "U1/pad", "via", "block", "plane", "wall"], Names(whole));
        Assert.Equal(["U1/pad", "block"], Names(whole with { Section = true }));
    }

    [Fact]
    public void Temperatures_ArePaintedAlongTheWireTheyName_AndAnUnknownNameIsRefused()
    {
        string file = Path.Combine(_root, "t.json");
        File.WriteAllText(file, """{"wires": {"wire": [60, 100, 60]}}""");
        var (fields, legend, refusal) = CircuitRF.Cli.RenderHeat.Load(file, Scene.Problem, null);
        Assert.Null(refusal);
        Assert.NotNull(legend);
        Assert.Single(fields);
        File.WriteAllText(file, """{"wires": {"MD9/1": [60, 100, 60]}}""");
        Assert.Contains("MD9/1", CircuitRF.Cli.RenderHeat.Load(file, Scene.Problem, null).Refusal);
    }

    [Fact]
    public void ADamagedObject_IsRefused()
    {
        string json = ThreeDPictureData.Build(Scene, [Em3dPictureData.ViewOf(Picture(Em3dProjection.Standard(Em3dStandardView.Top)), null)], true).Json;
        Assert.NotNull(PictureDataReader.Parse(json).Drawing);
        foreach (var (from, to) in new[] { ("\"faces\":[[[", "\"faces\":[[[99,"), ("\"radius\":5", "\"radius\":-5"), ("\"rings\":[[", "\"rings\":[[1,"), ("\"dbuPerMicron\":1000", "\"dbuPerMicron\":0") })
        {
            Assert.Contains(from, json);
            Assert.StartsWith("The picture's drawing data is damaged", PictureDataReader.Parse(json.Replace(from, to)).Refusal);
        }
    }
}

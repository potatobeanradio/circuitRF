using System.Text.Json;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Fields;

namespace CircuitRF.Cli;

/// <summary>
/// <c>render &lt;view&gt;.c3d --filled --heat temps.json</c>: temperatures already solved, painted along the bond wires and the layout's lines as colour
/// bands. The file is <c>{"title": "…", "min": 60, "max": 180, "wires": {"MD1/1": […]}, "traces": {"TLM1": […]}}</c>: a wire by its array and
/// number, a line by its instance in the placed layout, each a list of °C equally spaced from its first end to its other. Nothing is solved here.
/// A bend with temperatures of its own is drawn with them; a tee, a cross or a bend without takes each neighbour's where it joins it. Either is blended
/// across the part.
/// </summary>
internal static class RenderHeat
{
    /// <summary>Colour bands across the range.</summary>
    public const int BandCount = 64;

    private const int Steps = 64;

    /// <summary>The pictures' fields and their legend, or the sentence that refuses the file.</summary>
    public static (IReadOnlyList<Em3dPictureField> Fields, FieldPictureLegend? Legend, string? Refusal) Load(string file, Em3dProblem problem, C3dElaboration? made)
    {
        Dictionary<string, double[]> wires, traces;
        string title;
        double? min, max;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            Dictionary<string, double[]> Of(string key) => root.TryGetProperty(key, out var o)
                ? o.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? double.NaN : v.GetDouble()).ToArray()) : [];
            double? Number(string key) => root.TryGetProperty(key, out var v) ? v.GetDouble() : null;
            (wires, traces) = (Of("wires"), Of("traces"));
            title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "Temperature, °C";
            (min, max) = (Number("min"), Number("max"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return ([], null, ex.Message); }
        var all = wires.Values.Concat(traces.Values).SelectMany(v => v).Where(double.IsFinite).ToArray();
        if (all.Length == 0) return ([], null, "it holds no temperature");
        if (wires.Values.Concat(traces.Values).Any(v => v.Length < 2)) return ([], null, "each wire and trace needs two temperatures or more");
        double lo = min ?? all.Min(), hi = Math.Max(max ?? all.Max(), lo + 1e-3);

        var vertices = new List<FieldVertex>();
        var covered = new List<string>();
        void Quad((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c, (double X, double Y, double Z) d, double ta, double tc)
        {
            if (!double.IsFinite(ta) || !double.IsFinite(tc)) return;
            static FieldVertex V((double X, double Y, double Z) p, double t) => new() { X = (float)p.X, Y = (float)p.Y, Z = (float)p.Z, R0 = (float)t };
            vertices.AddRange([V(a, ta), V(b, ta), V(c, tc), V(a, ta), V(c, tc), V(d, tc)]);
        }

        var missing = new List<string>();
        foreach (var (name, t) in wires)
        {
            // the array and number a wire's object name ends in, whatever placed it: "U1/wire/XP.MD1/3" is MD1/3
            var these = problem.Solids.Where(s => s.Primitive is Em3dSweep && s.Name.EndsWith(name, StringComparison.Ordinal)
                && (s.Name.Length == name.Length || s.Name[^(name.Length + 1)] is '.' or '/')).ToList();
            if (these.Count == 0) { missing.Add(name); continue; }
            foreach (var solid in these)
            {
                var sweep = (Em3dSweep)solid.Primitive;
                covered.Add(solid.Name);
                var s = FieldWires.ArcLengths(sweep.Path);
                for (int r = 0; r + 1 < sweep.Rings.Count; r++)
                {
                    int parts = Math.Max(1, (int)Math.Ceiling((s[r + 1] - s[r]) / s[^1] * Steps));
                    for (int q = 0; q < parts; q++)
                    {
                        double f0 = (double)q / parts, f1 = (double)(q + 1) / parts;
                        double t0 = At(t, (s[r] + f0 * (s[r + 1] - s[r])) / s[^1]), t1 = At(t, (s[r] + f1 * (s[r + 1] - s[r])) / s[^1]);
                        var (a, b) = (sweep.Rings[r], sweep.Rings[r + 1]);
                        for (int k = 0; k < a.Count; k++)
                        {
                            int n = (k + 1) % a.Count;
                            Quad(Between(a[k], b[k], f0), Between(a[n], b[n], f0), Between(a[n], b[n], f1), Between(a[k], b[k], f1), t0, t1);
                        }
                    }
                }
            }
        }
        foreach (var frame in made?.Instances.Where(i => i.Layout) ?? [])
        {
            if (traces.Count == 0) break;
            LayoutView view;
            try { view = LayoutPersistence.LoadFromFile(frame.DocumentPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return ([], null, ex.Message); }
            double metres = 1e-6 / view.DbuPerMicron;
            string dir = Path.GetDirectoryName(Path.GetFullPath(frame.DocumentPath))!;
            // the layout's own metal, one level down from the instance: a part's leads and wires are deeper
            var metal = problem.Solids.Where(s => s.Primitive is Em3dExtrudedPolygon && s.Name.StartsWith(frame.Path + "/", StringComparison.Ordinal)
                && s.Name.AsSpan(frame.Path.Length + 1).Count('/') == 1).ToList();
            var ends = new List<(double X, double Y, double T)>();
            var joints = new List<(LayoutInstance Instance, LayoutView Cell, IReadOnlyList<LayoutPin> Pins, double[]? Own)>();
            double Metal((double X, double Y) at) => metal.Where(s => Inside(((Em3dExtrudedPolygon)s.Primitive).Outline, at.X, at.Y)).Select(s => ((Em3dExtrudedPolygon)s.Primitive).ZTop).DefaultIfEmpty(double.NaN).Max();
            (double X, double Y) Out(LayoutInstance inst, double px, double py)
            {
                var (x, y) = LayoutInstanceTransform.TransformPoint((long)Math.Round(px), (long)Math.Round(py), inst, 0, 0);
                var (m, wx, wy) = (frame.World, x * metres, y * metres);
                return (m.M00 * wx + m.M01 * wy + m.Tx, m.M10 * wx + m.M11 * wy + m.Ty);
            }
            foreach (var (inst, id, cell) in Placed(view, dir, "", 0))
            {
                var part = LayoutPersistence.LoadFromFile(cell);
                var pins = CellPins.Resolve(part, null);
                if (pins.Count < 2) continue;
                bool joint = part.PCellOrigin?.GeneratorId is "MMITER" or "MBEND" or "MCURVE" or "MTEE" or "MCROSS" or "MSTEP";
                if (!traces.TryGetValue(id, out var t) || joint)
                {
                    if (joint) joints.Add((inst, part, pins, t));
                    continue;
                }
                var (p, e) = (pins[0], pins[^1]);
                // the strip between the two pins, its edges square to it, each end as wide as its pin
                double lx = e.X - p.X, ly = e.Y - p.Y, len = Math.Sqrt(lx * lx + ly * ly);
                if (len <= 0) continue;
                (double X, double Y) World(double along, double side)
                {
                    double w = (p.WidthDbu + along * (e.WidthDbu - p.WidthDbu)) / 2 * side;
                    return Out(inst, p.X + along * lx - ly / len * w, p.Y + along * ly + lx / len * w);
                }
                double top = Metal(World(0.5, 0));
                if (double.IsNaN(top)) continue;
                foreach (double f in (double[])[0, 1]) { var (x, y) = World(f, 0); ends.Add((x, y, At(t, f))); }
                double z = top + Lift;
                for (int k = 0; k < Steps; k++)
                {
                    double f0 = (double)k / Steps, f1 = (double)(k + 1) / Steps;
                    (double, double, double) P(double f, double side) { var (x, y) = World(f, side); return (x, y, z); }
                    Quad(P(f0, -1), P(f0, 1), P(f1, 1), P(f1, -1), At(t, f0), At(t, f1));
                }
            }
            // a bend solved for itself is a neighbour to a tee beside it, after the lines
            foreach (var (inst, _, pins, own) in joints)
                if (own is not null) { ends.Add(End(inst, pins[0], own[0])); ends.Add(End(inst, pins[1], own[^1])); }
            (double, double, double) End(LayoutInstance inst, LayoutPin pin, double t) { var (x, y) = Out(inst, pin.X, pin.Y); return (x, y, t); }
            foreach (var (inst, part, pins, own) in joints)
            {
                // each edge the part shares with a line, at that line's temperature
                var edges = new List<((double X, double Y) A, (double X, double Y) B, double T)>();
                foreach (var pin in pins)
                {
                    var c = Out(inst, pin.X, pin.Y);
                    double? here = own is null ? null : pin == pins[0] ? own[0] : pin == pins[1] ? own[^1] : null;
                    if ((here ?? ends.Where(e => Math.Abs(e.X - c.X) < Joined && Math.Abs(e.Y - c.Y) < Joined && double.IsFinite(e.T)).Select(e => (double?)e.T).FirstOrDefault()) is not { } joined || !double.IsFinite(joined)) continue;
                    var (cos, sin) = LayoutAngle.CosSin(pin.OutwardDeg);
                    double half = pin.WidthDbu / 2.0;
                    edges.Add((Out(inst, pin.X - sin * half, pin.Y + cos * half), Out(inst, pin.X + sin * half, pin.Y - cos * half), joined));
                }
                if (edges.Count == 0) continue;
                double Blend((double X, double Y) p)
                {
                    double sum = 0, weight = 0;
                    foreach (var (a, b, t) in edges)
                    {
                        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy, f = l2 > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1) : 0;
                        double ex = p.X - a.X - f * dx, ey = p.Y - a.Y - f * dy, w = 1 / Math.Max(ex * ex + ey * ey, 1e-14);
                        sum += w * t;
                        weight += w;
                    }
                    return sum / weight;
                }
                foreach (var shape in part.Shapes.Where(s => s is not LabelShape && s.Layer == pins[0].Layer))
                {
                    long[]? xy = shape is RectShape r ? [r.X1, r.Y1, r.X2, r.Y1, r.X2, r.Y2, r.X1, r.Y2]
                        : ((shape as PolygonShape) ?? LayoutFlattenToPolygon.FlattenToPolygon(shape, part.DbuPerMicron) as PolygonShape)?.Xy;
                    if (xy is null) continue;
                    var ring = Enumerable.Range(0, xy.Length / 2).Select(i => Out(inst, xy[2 * i], xy[2 * i + 1])).Select(q => new Point2(q.X, q.Y)).ToList();
                    double top = Metal((ring.Average(q => q.X), ring.Average(q => q.Y)));
                    if (double.IsNaN(top)) continue;
                    void Split(Point2 a, Point2 b, Point2 c, int level)
                    {
                        if (level == 0)
                        {
                            foreach (var q in (Point2[])[a, b, c])
                                vertices.Add(new FieldVertex { X = (float)q.X, Y = (float)q.Y, Z = (float)(top + Lift), R0 = (float)Blend((q.X, q.Y)) });
                            return;
                        }
                        static Point2 Mid(Point2 u, Point2 v) => new((u.X + v.X) / 2, (u.Y + v.Y) / 2);
                        var (ab, bc, ca) = (Mid(a, b), Mid(b, c), Mid(c, a));
                        Split(a, ab, ca, level - 1); Split(ab, b, bc, level - 1); Split(ca, bc, c, level - 1); Split(ab, bc, ca, level - 1);
                    }
                    foreach (var tri in Em3dPolygonTriangulation.Triangulate(ring, [])) Split(ring[tri.A], ring[tri.B], ring[tri.C], 3);
                }
            }
        }
        if (vertices.Count == 0) return ([], null, "nothing it names is in this view" + (missing.Count > 0 ? ": " + string.Join(", ", missing.Take(5)) : ""));
        var temperature = new FieldQuantity(new FieldArrayInfo(FieldNames.TemperatureArray, 1, false, false), true, FieldMode.Value);
        var scale = new FieldColorScale(false, lo, hi, 100, false, "°C");
        return ([new Em3dPictureField("Temperature", [.. vertices], temperature, scale, 0) { Covered = covered, Map = ColorMap3D.Heat }], new FieldPictureLegend([title], ColorMap3D.Heat, scale), null);
    }

    /// <summary>Two pins this close are one, metres.</summary>
    private const double Joined = 2e-6;

    /// <summary>How far above its copper a trace's colour is drawn, metres: clear of the copper that would hide it.</summary>
    private const double Lift = 20e-6;

    /// <summary>Every cell placed in a layout and in the cells it places, by the path of its instances ("TLM1", "XP.TLDM") and in the layout's own frame.</summary>
    private static IEnumerable<(LayoutInstance Instance, string Id, string Cell)> Placed(LayoutView view, string dir, string prefix, int depth)
    {
        foreach (var inst in view.Instances)
        {
            if (inst.SchematicId is not { } id || ExternalCellRef.ResolveCellDir(inst.CellRef, dir) is not { } folder || Primary(folder) is not { } cell) continue;
            yield return (inst, prefix + id, cell);
            if (depth >= 3) continue;
            foreach (var (inner, name, of) in Placed(LayoutPersistence.LoadFromFile(cell), Path.GetDirectoryName(cell)!, prefix + id + ".", depth + 1))
                yield return (LayoutInstanceTransform.ComposeInstances(inst, 0, 0, inner), name, of);
        }
    }

    private static string? Primary(string cell) => CellFolder.ResolvePrimary(cell, ViewType.Layout).ResolvedName is { } f ? Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Layout), f) : null;

    private static double At(double[] t, double place)
    {
        double x = Math.Clamp(place, 0, 1) * (t.Length - 1);
        int i = Math.Min((int)x, t.Length - 2);
        return t[i] + (x - i) * (t[i + 1] - t[i]);
    }

    private static (double X, double Y, double Z) Between(Point3 a, Point3 b, double f) => (a.X + f * (b.X - a.X), a.Y + f * (b.Y - a.Y), a.Z + f * (b.Z - a.Z));

    private static bool Inside(IReadOnlyList<Point2> ring, double x, double y)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if (ring[i].Y > y != ring[j].Y > y && x < (ring[j].X - ring[i].X) * (y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X) inside = !inside;
        return inside;
    }
}

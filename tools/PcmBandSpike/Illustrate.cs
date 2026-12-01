// The proposed curved rows, drawn beside today's band (PCM-2 follow-up). On a circular arc flattened at ONE angular step
// for both of its edges, the outline's chords at every offset are parallel, and every cross-cut is a radial line through
// the arc's centre. Each cell is then a trapezoid whose two cuts meet at the centre, which is what lets an along-the-curve
// basis keep its normal current continuous across a cut (both sides vary linearly with the distance from the centre).
// The rows across are the 0° line's own rows, read from the shipped mesher exactly as the stacks read them.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.Mom;
using SkiaSharp;

internal static class Illustrate
{
    public static void Run(string outDir)
    {
        // the narrow arc fixture: centre-line radius 60 µm, 10 µm wide, 90°, 16 segments
        Case(outDir, "proposed-curved-rows-narrow-arc", "GaAs — narrow arc (10 µm wide, r = 60 µm, 16 segments)",
             Fixtures.Arc(60, 10, 90, 16), 60, 10, 90, 16, GroundedSlab.GaAsStarter, 20e9);

        // MCurve on the GaAs technology, at the registry's defaults
        var tech = ShippedTechnologies.Load(Fixtures.GaAsTech);
        var p = SchematicLayoutPlanner.ResolveDefaultParameters(SymbolKind.MCurve, 2, tech);
        double w = p["W"].AsReal() * 1e6, r = p["Radius"].AsReal() * 1e6, ang = p["Angle"].AsReal();
        var shipped = Fixtures.FromPCell("MCurve", "GaAs", GroundedSlab.GaAsStarter, 20e9, Fixtures.GaAsTech,
                                         SymbolKind.MCurve, 2, MCurvePCell.GeneratorId, []);
        // the same 1 µm sagitta the shipped flattening uses, applied to the OUTER edge, one step for both edges
        double rOut = r + w / 2, tol = 1.0;
        double step = 2 * Math.Acos(1 - tol / rOut);
        int nSeg = Math.Max(1, (int)Math.Ceiling(Math.Abs(ang) * Math.PI / 180 / step));
        // MCurve's frame: pin 1 at the origin along +x, centre at (0, R); an arc about that centre
        var ring = Fixtures.Arc(r, w, ang, nSeg).Select(q => Rot(q)).Select(q => new Pt(q.X, q.Y + r)).ToArray();
        Case(outDir, "proposed-curved-rows-mcurve-gaas", $"GaAs — MCurve defaults (W = {w:G4} µm, R = {r:G4} µm, {ang:G4}°)",
             shipped.Rings[0], r, w, ang, nSeg, GroundedSlab.GaAsStarter, 20e9, ring, new Pt(0, r), -90);
    }

    private static Pt Rot(Pt q) => new(q.Y, -q.X);   // rotate −90° so the arc starts at the origin heading +x

    private static void Case(string outDir, string file, string title, Pt[] shippedRing, double rc, double w, double ang,
                             int nSeg, GroundedSlab slab, double f, Pt[]? proposedRing = null, Pt? centre = null, double startDeg = 0)
    {
        var fx = new Fixture(title, "GaAs", slab, f, [shippedRing]);
        var st = new PlanarMeshSettings();
        var stair = Spike.Mesh(Spike.Problem(fx), st);
        var (band, res) = Spike.BuildBand(fx, stair.Mesh, st);
        var m = Spike.Metrics(fx, stair.Mesh, band, res);

        // rows across: the 0° line's rows for this width, from the shipped mesher
        double arcLen = rc * Math.Abs(ang) * Math.PI / 180;
        var strip = new PlanarProblem([new PlanarConductorLayer("Metal",
            [new PlanarPolygon([new EmPoint(0, 0), new EmPoint(arcLen * 1e-6, 0), new EmPoint(arcLen * 1e-6, w * 1e-6), new EmPoint(0, w * 1e-6)])],
            5.8e7, 4e-6)], slab, f);
        var sm = Spike.Mesh(strip, st).Mesh;
        var ys = sm.GridY.Select(v => (v - sm.GridY[0]) * 1e6).Where(v => v <= w + 1e-6).ToList(); ys[^1] = w;
        var xs = sm.GridX.Select(v => (v - sm.GridX[0]) * 1e6).ToArray();
        double pitch = xs.Zip(xs.Skip(1), (a, b) => b - a).Max();

        // cuts: every flattened vertex, and more where a segment's centre-line chord is longer than the pitch
        double dTh = Math.Abs(ang) * Math.PI / 180 / nSeg;
        double chord = 2 * rc * Math.Sin(dTh / 2);
        int sub = Math.Max(1, (int)Math.Ceiling(chord / pitch));
        double rOut = rc + w / 2;
        var cells = new List<Pt[]>();
        Pt c0 = centre ?? new Pt(0, 0);
        double a0 = startDeg * Math.PI / 180;
        for (int k = 0; k < nSeg; k++)
            for (int s2 = 0; s2 < sub; s2++)
            {
                // a sub-cut inside a segment is still radial, so the cells stay trapezoids about the centre
                double ta = a0 + dTh * (k + (double)s2 / sub), tb = a0 + dTh * (k + (double)(s2 + 1) / sub);
                double seg0 = a0 + dTh * k, seg1 = a0 + dTh * (k + 1), mid = 0.5 * (seg0 + seg1);
                for (int j = 0; j + 1 < ys.Count; j++)
                {
                    // the chord at offset y lies at distance (rOut·cos(dTh/2) − y) from the centre
                    double ap0 = rOut * Math.Cos(dTh / 2) - ys[j], ap1 = rOut * Math.Cos(dTh / 2) - ys[j + 1];
                    Pt P(double ap, double th) { double rr = ap / Math.Cos(th - mid); return c0 + new Pt(rr * Math.Cos(th), rr * Math.Sin(th)); }
                    cells.Add([P(ap0, ta), P(ap0, tb), P(ap1, tb), P(ap1, ta)]);
                }
            }
        int along = nSeg * sub, rows = ys.Count - 1;
        int nAlong = rows * (along - 1);

        Draw(Path.Combine(outDir, file + ".png"), title, fx, stair.Mesh, res, m.N, proposedRing ?? shippedRing, cells, rows, along, nAlong, stair.UnknownCount);
    }

    private static void Draw(string path, string title, Fixture fx, PlanarMesh mesh, BandResult res, int nBand,
                             Pt[] propRing, List<Pt[]> cells, int rows, int along, int nAlong, int nStair)
    {
        var all = fx.Rings[0].Concat(propRing).ToList();
        double x0 = all.Min(q => q.X), x1 = all.Max(q => q.X), y0 = all.Min(q => q.Y), y1 = all.Max(q => q.Y);
        double pad = 0.05 * Math.Max(x1 - x0, y1 - y0);
        x0 -= pad; x1 += pad; y0 -= pad; y1 += pad;
        const int panel = 900, top = 90;
        double sc = panel / Math.Max(x1 - x0, y1 - y0);
        int pw = (int)((x1 - x0) * sc), ph = (int)((y1 - y0) * sc);
        using var bmp = new SKBitmap(2 * pw + 30, ph + top + 10);
        using var cv = new SKCanvas(bmp);
        cv.Clear(SKColors.White);
        using var metal = new SKPaint { Color = new SKColor(0xF4, 0xE4, 0xC8), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var grid = new SKPaint { Color = new SKColor(0x88, 0x88, 0x88), Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f, IsAntialias = true };
        using var triF = new SKPaint { Color = new SKColor(0xF8, 0xC8, 0x98), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var triL = new SKPaint { Color = new SKColor(0xB0, 0x50, 0x10), Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f, IsAntialias = true };
        using var recF = new SKPaint { Color = new SKColor(0xB8, 0xD4, 0xF0), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var recL = new SKPaint { Color = new SKColor(0x20, 0x50, 0xA0), Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, IsAntialias = true };
        using var outl = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 22);
        using var small = new SKFont(SKTypeface.Default, 17);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };

        void Poly(float ox, Pt[] r, SKPaint fill, SKPaint? line)
        {
            using var path = new SKPath();
            for (int i = 0; i < r.Length; i++)
            {
                var q = new SKPoint(ox + (float)((r[i].X - x0) * sc), top + (float)((y1 - r[i].Y) * sc));
                if (i == 0) path.MoveTo(q); else path.LineTo(q);
            }
            path.Close();
            cv.DrawPath(path, fill);
            if (line is not null) cv.DrawPath(path, line);
        }

        // left: today's band on the shipped outline
        Poly(0, fx.Rings[0], metal, null);
        foreach (var c in mesh.Cells)
            if (!res.Removed[c.IX, c.IY])
                Poly(0, [new(c.XMin * 1e6, c.YMin * 1e6), new(c.XMax * 1e6, c.YMin * 1e6), new(c.XMax * 1e6, c.YMax * 1e6), new(c.XMin * 1e6, c.YMax * 1e6)], metal, grid);
        foreach (var stck in res.Stacks) foreach (var r in stck.Rects) Poly(0, r, recF, recL);
        foreach (var (a, b, c) in res.Tris) Poly(0, [res.Verts[a], res.Verts[b], res.Verts[c]], triF, triL);
        Poly(0, fx.Rings[0], new SKPaint { Color = SKColors.Transparent }, outl);

        // right: the proposed curved rows
        float rx = pw + 30;
        Poly(rx, propRing, metal, null);
        foreach (var c in cells) Poly(rx, c, recF, recL);
        Poly(rx, propRing, new SKPaint { Color = SKColors.Transparent }, outl);

        cv.DrawText(title, 10, 28, font, ink);
        cv.DrawText($"Today's band: {res.Tris.Count} triangles, N = {nBand} (staircase N = {nStair})", 10, 62, small, ink);
        cv.DrawText($"Proposed curved rows: {rows} rows × {along} cells = {cells.Count} trapezoids, N along the curve = {nAlong}", rx, 62, small, ink);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 92);
        using var fs = File.Create(path);
        data.SaveTo(fs);
        Console.WriteLine($"{path}: band tris {res.Tris.Count}, N {nBand}; proposed {cells.Count} cells, N along {nAlong}, rows {rows}, along {along}; staircase {nStair}");
    }
}

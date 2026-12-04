// BST-3 Part A — round and polygonal vias as walls (docs/briefs/brief-bst-3-round-and-polygonal-via-walls.md); measured in
// src/Engine/Mom/RESOLVED.md §BST-3. Release only; one solve at a time. Part A's wall rows above 16 vertices were taken on a
// SCRATCH build with PlanarViaWallPlan.MaxWallVertices raised to 64; Part B re-flattens such a circle to 12 vertices, so on
// the shipped build every `drawn`/`area`/`perim` K > 16 solves as the 12-gon (which is Part B's own gate).
//
//   --bst3 kgon      A.1: PCM-7 Part A's backside loop (tools/PcmBandSpike/pcm7, `backside`) with the 60 µm square replaced by
//                    a K-gon of a 60 µm circle, drawn three ways — `drawn` (vertices on the circle, as a layout tool flattens
//                    it), `area` (the K-gon of the circle's area) and `perim` (the K-gon of its perimeter) — solved solid
//                    (Staircase) and as a wall (Band) through the production path, gold and perfect via, at each frequency.
//                    Env: BST3_K (8,12,16,24,32,64), BST3_RULES (drawn,area,perim), BST3_FREQS (1,10,20,30 GHz),
//                    BST3_ACROSS (20), BST3_BC (Staircase,Band), BST3_OUT (a JSON-lines file of every Z_in).
//   --bst3 shapes    A.2: a slot (a rounded-rectangle backside via, and its rectangle), an L-shaped Metal1–Metal2 post and
//                    the square post of its extent, solid and wall, plus `control` (the loop closed by a 2 µm sheet, no
//                    via). Each mesh is checked: PlanarBandMesh.Validate and the conductor count (BST3_MESHONLY=1: only that).
//   --bst3 clearance A.3: a 60 µm round via (a 32-gon) at the centre of a square, octagonal or round pad, by enclosure and
//                    mesh density, with the mesh's wall note.
//   --bst3 census    A.3: every via polygon of every planar setup under BST3_ROOTS (comma-separated folders), against each
//                    criterion of the wall rule, with the Band mesh's wall note.
//
// The 3D reference is bst3/reference_round.py (a true cylinder, and the control), run through `circuitrf em`;
// bst3/corrected.py compares against it with the loop's own planar-vs-3D offset taken out (the control's).

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;

internal static class Bst3
{
    private const double Um = 1e-6, Gold = 4.1e7, R0 = 30;     // the circle's radius, µm

    public static void Run(string which)
    {
        switch (which)
        {
            case "kgon": KGon(); break;
            case "shapes": Shapes(); break;
            case "clearance": Clearance(); break;
            case "census": Census(); break;
            default: Console.Error.WriteLine("--bst3 kgon | shapes | clearance"); break;
        }
    }

    private static string Env(string k, string d) => Environment.GetEnvironmentVariable(k) ?? d;
    private static double[] List(string k, string d) => Env(k, d).Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();

    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) =>
        new([new EmPoint(x0 * Um, y0 * Um), new EmPoint(x1 * Um, y0 * Um), new EmPoint(x1 * Um, y1 * Um), new EmPoint(x0 * Um, y1 * Um)]);

    /// <summary>The K-gon radius for a circle of radius r: on the circle, of equal area, or of equal perimeter.</summary>
    internal static double Radius(string rule, int k, double r) => rule switch
    {
        "drawn" => r,
        "area" => r * Math.Sqrt(2 * Math.PI / (k * Math.Sin(2 * Math.PI / k))),
        "perim" => r * Math.PI / (k * Math.Sin(Math.PI / k)),
        _ => throw new ArgumentException(rule),
    };

    /// <summary>A K-gon about (cx, cy) µm, rotated by π/K so a K divisible by 4 has flat sides facing ±x and ±y.</summary>
    internal static PlanarPolygon Gon(double cx, double cy, double r, int k) =>
        new(Enumerable.Range(0, k).Select(i =>
        {
            double t = (2 * i + 1) * Math.PI / k;
            return new EmPoint((cx + r * Math.Cos(t)) * Um, (cy + r * Math.Sin(t)) * Um);
        }).ToArray());

    /// <summary>A notch in the port strip's first edge, so it is never a wall: the port drives the strip's grid cells.</summary>
    private static PlanarPolygon Dent(PlanarPolygon p)
    {
        var o = p.Outer; var a = o[0]; var b = o[1];
        var mid = new EmPoint(0.5 * (a.X + b.X), 0.5 * (a.Y + b.Y) + 1e-9);
        return new PlanarPolygon([a, mid, .. o.Skip(1)]);
    }

    /// <summary>The backside loop: Metal1 pad, a 2 µm port strip to ground across its x = 0 edge, the via(s) to ground.</summary>
    private static PlanarProblem Loop(List<PlanarPolygon> pad, PlanarPolygon portStrip, List<PlanarPolygon> via, double sigma,
                                      List<PlanarPolygon>? m2 = null, bool post = false)
    {
        var stack = SyntheticMmicChip.Stack;
        var layers = new List<PlanarConductorLayer> { new("M1", pad, Gold, 2e-6, stack.InterfaceZ[1]) };
        if (m2 is not null) layers.Add(new("M2", m2, Gold, 3e-6, stack.TopZ));
        var vias = new List<PlanarVia> { new(PlanarVia.GroundTerminal, 0, [Dent(portStrip)], 0) };
        if (post)
        {
            vias.Add(new PlanarVia(0, 1, via, sigma));
            vias.Add(new PlanarVia(PlanarVia.GroundTerminal, 1, [Dent(Rect(118, -10, 120, 10))], 0));
        }
        else vias.Add(new PlanarVia(PlanarVia.GroundTerminal, 0, via, sigma));
        return new PlanarProblem(layers, GroundedSlab.GaAsStarter, 40e9, null, stack, vias);
    }

    private static List<int> PortBases(PlanarMesh mesh, PlanarPolygon strip)
    {
        double xs0 = strip.Outer.Min(v => v.X), xs1 = strip.Outer.Max(v => v.X), ys0 = strip.Outer.Min(v => v.Y), ys1 = strip.Outer.Max(v => v.Y);
        var l = new List<int>();
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bb = mesh.Bases[b];
            if (bb.Direction != PlanarBasisDirection.Z || bb.IsWall || bb.LayerIndex != 0) continue;
            var c = mesh.Cells[bb.CellA];
            if (c.CenterX > xs0 && c.CenterX < xs1 && c.CenterY > ys0 && c.CenterY < ys1) l.Add(b);
        }
        return l;
    }

    private sealed record Row(string Case, string Bc, int Across, int N, int Walls, int Declined, double FGHz,
                              double ZgRe, double ZgIm, double ZpRe, double ZpIm, double Seconds);

    private static void Solve(string label, Func<double, PlanarProblem> prob, PlanarPolygon strip, string? outPath)
    {
        double[] freqs = List("BST3_FREQS", "1,10,20,30");
        int[] across = List("BST3_ACROSS", "20").Select(v => (int)v).ToArray();
        var bcs = Env("BST3_BC", "Staircase,Band").Split(',').Select(Enum.Parse<PlanarBoundaryCells>).ToArray();
        foreach (int mca in across)
            foreach (var bc in bcs)
            {
                var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: mca) { BoundaryCells = bc };
                var pG = prob(Gold); var pP = prob(0);
                var sw0 = Stopwatch.StartNew();
                var res = SurfaceMesher.Mesh(pG, ms, PlanarEdgeReference.LocalConductorWidth);
                double meshS = sw0.Elapsed.TotalSeconds;
                var mesh = res.Mesh;
                var meshP = SurfaceMesher.Mesh(pP, ms, PlanarEdgeReference.LocalConductorWidth).Mesh;
                int walls = mesh.Bases.Count(b => b.IsWall);
                int declined = res.Notes.Any(n => n.Contains("meshed solid")) ? 1 : 0;
                var port = PortBases(mesh, strip);
                var portP = PortBases(meshP, strip);
                // A.2 — the band mesh must validate AND conduct (PCM-6's trap: Validate cannot see a missing basis)
                Console.WriteLine($"  check {label} {bc} {mca}: Validate {(PlanarBandMesh.Validate(mesh) ?? "passes")}; " +
                                  $"conductors {CountConductors(mesh)} (1 = the levels joined through the via); " +
                                  $"wall bases {walls}; port bases {port.Count}");
                if (Environment.GetEnvironmentVariable("BST3_MESHONLY") == "1") continue;
                foreach (double fg in freqs)
                {
                    double f = fg * 1e9;
                    var sw = Stopwatch.StartNew();
                    Complex zg = Pcm7.ZinProd(pG, mesh, f, port);
                    double secs = sw.Elapsed.TotalSeconds;
                    Complex zp = Pcm7.ZinProd(pP, meshP, f, portP);
                    double w = 2 * Math.PI * f;
                    Console.WriteLine($"| {label} | {bc} | {mca} | {mesh.Bases.Count} | {walls} | {fg:G4} | {zg.Imaginary / w * 1e12:F3} | " +
                                      $"{zg.Real * 1e3:F3} | {(zg.Real - zp.Real) * 1e3:F3} | {meshS:F2} | {secs:F2} |");
                    Console.Out.Flush();
                    if (outPath is not null)
                        File.AppendAllText(outPath, JsonSerializer.Serialize(new Row(label, bc.ToString(), mca, mesh.Bases.Count, walls, declined, fg,
                                                                                         zg.Real, zg.Imaginary, zp.Real, zp.Imaginary, secs)) + "\n");
                }
                if (res.Notes.FirstOrDefault(n => n.StartsWith("Wall vias")) is { } note) Console.WriteLine($"  note: {note}");
            }
    }

    private static void Header() =>
        Console.WriteLine("| case | mesh | across | N | walls | f GHz | L (pH) | R (mΩ) | via R (mΩ) | mesh s | fill+solve s |\n|---|---|---|---|---|---|---|---|---|---|---|");

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // A.1
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void KGon()
    {
        var ks = List("BST3_K", "8,12,16,24,32,64").Select(v => (int)v).ToArray();
        var rules = Env("BST3_RULES", "drawn,area,perim").Split(',');
        string? outPath = Environment.GetEnvironmentVariable("BST3_OUT");
        Console.WriteLine($"MaxWallVertices = {PlanarViaWallPlan.MaxWallVertices}");
        Header();
        var strip = Rect(0, -50, 2, 50);
        foreach (string rule in rules)
            foreach (int k in ks)
            {
                if (rule != "drawn" && k == 64 && rules.Contains("drawn")) { }
                double r = Radius(rule, k, R0);
                Solve($"{rule} {k} (r {r:F3})", s => Loop([Rect(0, -50, 130, 50)], strip, [Gon(80, 0, r, k)], s), strip, outPath);
            }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // A.2
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>A stadium: a w × h rectangle whose short ends are semicircles, each flattened to n steps.</summary>
    internal static PlanarPolygon Slot(double cx, double cy, double len, double wid, int n)
    {
        double r = wid / 2, half = len / 2 - r;
        var pts = new List<EmPoint>();
        for (int i = 0; i <= n; i++) { double t = -Math.PI / 2 + Math.PI * i / n; pts.Add(new((cx + half + r * Math.Cos(t)) * Um, (cy + r * Math.Sin(t)) * Um)); }
        for (int i = 0; i <= n; i++) { double t = Math.PI / 2 + Math.PI * i / n; pts.Add(new((cx - half + r * Math.Cos(t)) * Um, (cy + r * Math.Sin(t)) * Um)); }
        return new PlanarPolygon(pts.ToArray());
    }

    private static void Shapes()
    {
        string? outPath = Environment.GetEnvironmentVariable("BST3_OUT");
        string which = Env("BST3_SHAPES", "slot,slot-rect,lpost,sqpost");
        Console.WriteLine($"MaxWallVertices = {PlanarViaWallPlan.MaxWallVertices}");
        Header();
        var strip = Rect(0, -50, 2, 50);
        var postStrip = Rect(0, -10, 2, 10);
        foreach (var s in which.Split(','))
            switch (s)
            {
                // a 90 × 40 µm slot along x in a 150 × 100 pad (its semicircles 8 steps each)
                case "slot":
                    Solve("slot 90×40", g => Loop([Rect(0, -50, 150, 50)], strip, [Slot(90, 0, 90, 40, 8)], g), strip, outPath); break;
                // the same slot's bounding rectangle, the convex Manhattan case beside it
                case "slot-rect":
                    Solve("rect 90×40", g => Loop([Rect(0, -50, 150, 50)], strip, [Rect(45, -20, 135, 20)], g), strip, outPath); break;
                // an L-shaped post: 8 × 8 µm with 4 µm arms (extent 11.3 µm, inside 4 × its 3 µm length), in a 20 µm Metal1/Metal2 overlap (PCM-7's post loop, pads widened)
                case "lpost":
                    Solve("L post", g => Loop([Rect(0, -10, 66, 10)], postStrip, [LPost(52, -4)], g, [Rect(44, -10, 120, 10)], post: true),
                          postStrip, outPath); break;
                // an 8 µm square post in the same loop: the convex case of equal extent
                case "sqpost":
                    Solve("square post 8", g => Loop([Rect(0, -10, 66, 10)], postStrip, [Rect(52, -4, 60, 4)], g, [Rect(44, -10, 120, 10)], post: true),
                          postStrip, outPath); break;
                // PCM-7's control: the backside loop closed by a 2 µm sheet across the far edge, no via
                case "control":
                    Solve("control", g => Loop([Rect(0, -50, 130, 50)], strip, [Rect(128, -50, 130, 50)], g), strip, outPath); break;
                // PCM-7's 6 µm post in the widened loop
                case "post6":
                    Solve("square post 6", g => Loop([Rect(0, -10, 66, 10)], postStrip, [Rect(53, -3, 59, 3)], g, [Rect(44, -10, 120, 10)], post: true),
                          postStrip, outPath); break;
            }
    }

    /// <summary>An L: an 8 × 4 µm bar along x and a 4 × 8 µm bar up from its left end, corner at (x0, y0). Its extent, 11.3 µm,
    /// is inside the wall rule's 4 × the post's 3 µm.</summary>
    private static PlanarPolygon LPost(double x0, double y0) =>
        new([new((x0) * Um, (y0) * Um), new((x0 + 8) * Um, (y0) * Um), new((x0 + 8) * Um, (y0 + 4) * Um),
             new((x0 + 4) * Um, (y0 + 4) * Um), new((x0 + 4) * Um, (y0 + 8) * Um), new((x0) * Um, (y0 + 8) * Um)]);

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // A.3
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static void Clearance()
    {
        var across = List("BST3_ACROSS", "4,10,20").Select(v => (int)v).ToArray();
        int k = (int)List("BST3_K", "32")[0];
        Console.WriteLine($"MaxWallVertices = {PlanarViaWallPlan.MaxWallVertices}; a 60 µm {k}-gon backside via at the centre of a pad");
        Console.WriteLine("| pad | across | enclosure µm | wall? | note |\n|---|---|---|---|---|");
        foreach (string padKind in new[] { "square", "octagon", "round" })
            foreach (int mca in across)
                foreach (double enc in new[] { 2.0, 4, 6, 8, 10, 12, 15, 20, 25, 30, 40 })
                {
                    double R = R0 + enc;
                    // the pad: its INSCRIBED radius is R, so the enclosure is the least metal around the via
                    var pad = padKind switch
                    {
                        "square" => Rect(-R, -R, R, R),
                        "octagon" => Gon(0, 0, R / Math.Cos(Math.PI / 8), 8),
                        _ => Gon(0, 0, R / Math.Cos(Math.PI / 64), 64),
                    };
                    // a feed line in from the left, so the pad is not the whole problem
                    var line = Rect(-R - 200, -10, -R + 1, 10);
                    var stack = SyntheticMmicChip.Stack;
                    var layers = new List<PlanarConductorLayer> { new("M1", [pad, line], Gold, 2e-6, stack.InterfaceZ[1]) };
                    var vias = new List<PlanarVia> { new(PlanarVia.GroundTerminal, 0, [Gon(0, 0, R0, k)], Gold) };
                    var p = new PlanarProblem(layers, GroundedSlab.GaAsStarter, 30e9, null, stack, vias);
                    var ms = new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: mca) { BoundaryCells = PlanarBoundaryCells.Band };
                    try
                    {
                        var res = SurfaceMesher.Mesh(p, ms, PlanarEdgeReference.LocalConductorWidth);
                        int walls = res.Mesh.Bases.Count(b => b.IsWall);
                        string note = res.Notes.FirstOrDefault(n => n.StartsWith("Wall vias")) ?? "";
                        Console.WriteLine($"| {padKind} | {mca} | {enc:G3} | {(walls > 0 ? "yes" : "no")} | {Trim(note)} |");
                    }
                    catch (Exception e) { Console.WriteLine($"| {padKind} | {mca} | {enc:G3} | error | {Trim(e.Message)} |"); }
                    Console.Out.Flush();
                }
    }

    /// <summary>A.3 — every via polygon of every planar setup under BST3_ROOTS (comma-separated), against each criterion of
    /// the wall rule with the vertex count lifted, and what the Band mesher then makes of the setup's vias.</summary>
    private static void Census()
    {
        var cache = new CircuitRF.Design.Layout.TechnologyCache();
        Console.WriteLine($"MaxWallVertices = {PlanarViaWallPlan.MaxWallVertices}");
        Console.WriteLine("| setup | via | n | vertices drawn/kept | convex | simple | round (max dev / r, max gap°) | extent/len | wall-eligible | mesher |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var root in Env("BST3_ROOTS", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            foreach (var cem in Directory.EnumerateFiles(root, "*.cem", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
            {
                CircuitRF.Design.Layout.Em.EmSetup setup;
                try { setup = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(cem); } catch { continue; }
                if (setup.Is3D || setup.IsThermal) continue;
                string? cws = null;
                for (var d = Path.GetDirectoryName(cem); d is not null && cws is null; d = Path.GetDirectoryName(d))
                    cws = Directory.EnumerateFiles(d, "*.cws").FirstOrDefault();
                var res = CircuitRF.Design.Layout.Em.EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, cache);
                if (res.Source is not { } source) continue;
                PlanarProblem problem;
                try { problem = Pcm9.ExtractPublic(setup, source).Problem; } catch (Exception e) { Console.Error.WriteLine($"{cem}: {e.Message}"); continue; }
                if (problem.ViaList.Count == 0) continue;
                string name = Path.GetRelativePath(root, cem);
                var levels = PlanarLevels.From(problem);
                var groups = new Dictionary<string, int>();
                foreach (var via in problem.ViaList)
                {
                    double len = via.ToGround ? levels.AttachmentLengthOf(via.UpperLayerIndex) : levels.Of(via.UpperLayerIndex) - levels.Of(via.LowerLayerIndex);
                    string vname = via.ToGround ? $"ground→{problem.Layers[via.UpperLayerIndex].Name}" : $"{problem.Layers[via.LowerLayerIndex].Name}→{problem.Layers[via.UpperLayerIndex].Name}";
                    foreach (var poly in via.Polygons)
                    {
                        var o = poly.Outer;
                        double ext = 0;
                        foreach (var a in o) foreach (var c in o) ext = Math.Max(ext, Math.Sqrt((a.X - c.X) * (a.X - c.X) + (a.Y - c.Y) * (a.Y - c.Y)));
                        var kept = Kept(o, ext);
                        bool convex = Convex(kept), simple = Simple(kept);
                        var (dev, gap) = RoundFit(kept);
                        bool eligible = !poly.HoleRings.Any() && PlanarViaWallPlan.Eligible(o, len) is not null;
                        string key = $"| {name} | {vname} | {{0}} | {o.Count}/{kept.Count} | {(convex ? "yes" : "no")} | {(simple ? "yes" : "no")} | " +
                                     $"{dev:F4}, {gap:F1} | {ext / len:F2} | {(eligible ? "yes" : "no")} |";
                        groups[key] = groups.GetValueOrDefault(key) + 1;
                    }
                }
                string note;
                try
                {
                    var drawn = setup.PlanarMesh;
                    setup.PlanarMesh = drawn with { BoundaryCells = PlanarBoundaryCells.Band };
                    var pre = CircuitRF.Design.Layout.Em.EmRunService.Preflight(setup, source, null, 16_000_000_000L);
                    setup.PlanarMesh = drawn;
                    note = pre.PlanarMesh?.Notes.FirstOrDefault(n => n.StartsWith("Wall vias")) ?? pre.Refusal ?? "no wall";
                }
                catch (Exception e) { note = "error: " + e.Message; }
                bool first = true;
                foreach (var (k, n) in groups)
                {
                    Console.WriteLine(string.Format(k, n) + $" {(first ? Trim(note) : "")} |");
                    first = false;
                }
                Console.Out.Flush();
            }
    }

    private static List<EmPoint> Kept(IReadOnlyList<EmPoint> outer, double ext)
    {
        var pts = new List<EmPoint>();
        double tol = 1e-9 * ext;
        foreach (var p in outer) if (pts.Count == 0 || Math.Abs(p.X - pts[^1].X) + Math.Abs(p.Y - pts[^1].Y) > tol) pts.Add(p);
        if (pts.Count > 1 && Math.Abs(pts[0].X - pts[^1].X) + Math.Abs(pts[0].Y - pts[^1].Y) <= tol) pts.RemoveAt(pts.Count - 1);
        for (bool changed = true; changed && pts.Count >= 3;)
        {
            changed = false;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[(i + pts.Count - 1) % pts.Count]; var b = pts[i]; var c = pts[(i + 1) % pts.Count];
                if (Math.Abs((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X)) <= 1e-9 * ext * ext) { pts.RemoveAt(i); changed = true; break; }
            }
        }
        double area = 0;
        for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++) area += pts[j].X * pts[i].Y - pts[i].X * pts[j].Y;
        if (area < 0) pts.Reverse();
        return pts;
    }

    /// <summary>No two edges of the ring meet except consecutive ones at their shared vertex.</summary>
    private static bool Simple(IReadOnlyList<EmPoint> r)
    {
        int n = r.Count;
        static double O(EmPoint u, EmPoint v, EmPoint w) => (v.X - u.X) * (w.Y - u.Y) - (v.Y - u.Y) * (w.X - u.X);
        static bool OnSeg(EmPoint p, EmPoint q, EmPoint a) =>
            Math.Min(p.X, q.X) <= a.X && a.X <= Math.Max(p.X, q.X) && Math.Min(p.Y, q.Y) <= a.Y && a.Y <= Math.Max(p.Y, q.Y);
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                if (j == i + 1 || (i == 0 && j == n - 1)) continue;
                EmPoint p = r[i], q = r[(i + 1) % n], a = r[j], b = r[(j + 1) % n];
                double o1 = O(p, q, a), o2 = O(p, q, b), o3 = O(a, b, p), o4 = O(a, b, q);
                if (Math.Sign(o1) * Math.Sign(o2) < 0 && Math.Sign(o3) * Math.Sign(o4) < 0) return false;
                if ((o1 == 0 && OnSeg(p, q, a)) || (o2 == 0 && OnSeg(p, q, b)) || (o3 == 0 && OnSeg(a, b, p)) || (o4 == 0 && OnSeg(a, b, q)))
                    return false;
            }
        return true;
    }

    private static int CountConductors(PlanarMesh mesh)
    {
        var c = PlanarConductors.Of(mesh);
        var labels = new HashSet<int>();
        for (int i = 0; i < mesh.Cells.Count; i++) if (c.CarriesCurrent(i)) labels.Add(c.LabelOf(i));
        return labels.Count;
    }

    private static bool Convex(List<EmPoint> pts)
    {
        for (int i = 0; i < pts.Count; i++)
        {
            var a = pts[i]; var b = pts[(i + 1) % pts.Count]; var c = pts[(i + 2) % pts.Count];
            if ((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X) <= 0) return false;
        }
        return true;
    }

    /// <summary>The vertices' largest radial deviation from their mean distance to the vertex centroid, over that mean; and the
    /// largest angle between consecutive vertices about the centroid, degrees.</summary>
    internal static (double Dev, double GapDeg) RoundFit(IReadOnlyList<EmPoint> pts)
    {
        double cx = pts.Average(p => p.X), cy = pts.Average(p => p.Y);
        var d = pts.Select(p => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy))).ToArray();
        double r = d.Average(), dev = d.Max(v => Math.Abs(v - r)) / r;
        var ang = pts.Select(p => Math.Atan2(p.Y - cy, p.X - cx)).OrderBy(a => a).ToArray();
        double gap = 0;
        for (int i = 0; i < ang.Length; i++) gap = Math.Max(gap, (i + 1 < ang.Length ? ang[i + 1] : ang[0] + 2 * Math.PI) - ang[i]);
        return (dev, gap * 180 / Math.PI);
    }

    private static string Trim(string s) => s.Replace('|', '/');
}

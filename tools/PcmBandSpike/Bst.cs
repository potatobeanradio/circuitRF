// BST-1 — spike: a via-stacked line as one conductor (docs/briefs/brief-bst-1-spike-stacked-line-model.md).
// Release only; one solve at a time, under a memory watchdog.
//
//   --bst fixtures            writes testdata/bst/<cell>/layout/<cell>.clay and em/<cell>.cem (BST_WS, default testdata/bst)
//   --bst probe <cell>        the extracted problem: levels, vias, ports; and N for every model at both meshes
//   --bst solve <cell> <model> <boundary> <across> <GHz,..> [raw|deembed]
//                             one solve; appends a JSON line to $BST_OUT (default <ws>/../bst-results.jsonl)
//   --bst vias <cell>         every via of the cell against each wall criterion
//
// Models: full (today: both levels, the post solid), merge-i (one sheet on Metal1, outline = Metal1's), merge-ii
// (outline = Metal1 ∪ Metal2), merge-i-v / merge-ii-v (the post's own metal added to the parallel sheet),
// merge-i-mK (two-level kept over K cells at every joint). The merged model is built by hand: the stacked region's
// Metal2 and post are removed from the problem and its Metal1 cells get PMS-3's parallel sheet class (PlanarCell.Stack).

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Clipper2Lib;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;

internal static class Bst
{
    private const int U = 1000;                       // DBU per µm
    internal const double Enclosure = 2.0;            // µm: the post inset from Metal1 (the technology states none)
    internal static readonly LayerKey M1 = new(1, 0), M2 = new(2, 0), Via = new(3, 0), Res = new(4, 0), Bsv = new(8, 0);

    internal static string Ws => Path.GetFullPath(Environment.GetEnvironmentVariable("BST_WS") ?? "testdata/bst");

    public static void Run(string which, string[] rest)
    {
        switch (which)
        {
            case "fixtures": Fixtures(); break;
            case "fixtures6": Fixtures6(); break;
            case "gzz": Gzz(rest[0], rest[1]); break;
        case "gzzh": GzzStack(rest[0], rest[1], rest[2], rest[3]); break;
            case "feed": Feed(rest[0], rest[1]); break;
            case "probe": Probe(rest[0]); break;
            case "solve": Solve(rest); break;
            case "vias": Vias(rest[0]); break;
            case "dc": Dc(rest[0], rest.Length > 1 ? rest[1] : "full,merge-i,merge-ii,merge-i-v,merge-ii-v"); break;
            default: Console.Error.WriteLine("--bst fixtures | probe <cell> | solve ... | vias <cell>"); break;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // fixtures
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal static long D(double um) => (long)Math.Round(um * U);

    internal static PolygonShape Poly(LayerKey layer, IEnumerable<(double X, double Y)> pts)
        => new() { Layer = layer, Xy = pts.SelectMany(p => new[] { D(p.X), D(p.Y) }).ToArray() };

    internal static PolygonShape Rect(LayerKey layer, double x0, double y0, double x1, double y1)
        => Poly(layer, [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]);

    internal static LabelShape Port(int n, double x, double y, LayoutRotation dir, LayerKey layer)
        => new() { Layer = layer, X = D(x), Y = D(y), Text = n.ToString(CultureInfo.InvariantCulture), Height = 5 * U,
                   IsPort = true, PortDirection = dir, PortLayer = layer };

    internal static (double, double)[] Circle(double cx, double cy, double r, int n)
        => Enumerable.Range(0, n).Select(k => (cx + r * Math.Cos(2 * Math.PI * k / n), cy + r * Math.Sin(2 * Math.PI * k / n))).ToArray();

    /// <summary>A straight stacked line along x: Metal1 W wide, Metal2 W + 2·m2Extra wide, the post inset by the enclosure.</summary>
    internal static IEnumerable<LayoutShape> StackedLine(double x0, double x1, double w, double m2Extra, bool insetEnds = true)
    {
        yield return Rect(M1, x0, -w / 2, x1, w / 2);
        yield return Rect(M2, x0, -w / 2 - m2Extra, x1, w / 2 + m2Extra);
        double e = Enclosure;
        yield return Rect(Via, x0 + (insetEnds ? e : 0), -w / 2 + e, x1 - (insetEnds ? e : 0), w / 2 - e);
    }

    /// <summary>F2's outline at half-width h: a lead along +x, a 90° arc of centre-line radius R turning to +y, a lead.</summary>
    private static List<(double, double)> Bend(double lead, double R, double h, int segs, double endInset)
    {
        double cx = lead, cy = R;                 // centre of the arc; the centre-line starts at (lead, 0)
        var outer = new List<(double, double)>();
        var inner = new List<(double, double)>();
        for (int k = 0; k <= segs; k++)
        {
            double a = -Math.PI / 2 + (Math.PI / 2) * k / segs;
            outer.Add((cx + (R + h) * Math.Cos(a), cy + (R + h) * Math.Sin(a)));
            inner.Add((cx + (R - h) * Math.Cos(a), cy + (R - h) * Math.Sin(a)));
        }
        var ring = new List<(double, double)> { (endInset, -h) };
        ring.AddRange(outer);                                       // (lead, −h) … (lead + R + h, R)
        ring.Add((lead + R + h, R + lead - endInset));
        ring.Add((lead + R - h, R + lead - endInset));
        inner.Reverse();
        ring.AddRange(inner);                                       // (lead + R − h, R) … (lead, h)
        ring.Add((endInset, h));
        return ring;
    }

    internal static void Save(string cell, LayoutView view, string note)
    {
        string clay = Path.Combine(Ws, cell, "layout", cell + ".clay");
        LayoutPersistence.SaveToFile(clay, view);
        var setup = new EmSetup
        {
            Name = cell, LayoutRef = $"{cell}/layout/{cell}.clay", AnalysisKind = EmAnalysisKind.Planar,
            Frequency = new CircuitRF.Core.Design.FrequencySpec("1", "30", 30, CircuitRF.Core.Design.SweepKind.Linear, "GHz", "GHz"),
            PlanarMesh = EmSetup.DefaultPlanarMesh,
        };
        Directory.CreateDirectory(Path.Combine(Ws, cell, "em"));
        EmSetupPersistence.SaveToFile(Path.Combine(Ws, cell, "em", cell + ".cem"), setup);
        Console.Error.WriteLine($"{cell}: {view.Shapes.Count} shapes — {note}");
    }

    internal static LayoutView View() => new() { DbuPerMicron = U, DisplayUnit = LayoutUnit.Um };

    private static void Fixtures()
    {
        const double W = 20, L = 1000;

        foreach (var (cell, len) in new[] { ("F1", L), ("F1_2mm", 2 * L), ("F1_05mm", L / 2) })
        {
            var v = View();
            foreach (var s in StackedLine(0, len, W, 0)) v.Shapes.Add(s);
            v.Shapes.Add(Port(1, 0, 0, LayoutRotation.R0, M1));
            v.Shapes.Add(Port(2, len, 0, LayoutRotation.R180, M1));
            Save(cell, v, $"stacked line {W} µm × {len} µm");
        }
        foreach (var (cell, len) in new[] { ("F1w", L), ("F1w_2mm", 2 * L), ("F1w_05mm", L / 2) })
        {
            var v = View();
            foreach (var s in StackedLine(0, len, W, Enclosure)) v.Shapes.Add(s);
            v.Shapes.Add(Port(1, 0, 0, LayoutRotation.R0, M1));
            v.Shapes.Add(Port(2, len, 0, LayoutRotation.R180, M1));
            Save(cell, v, $"stacked line, Metal2 {W + 2 * Enclosure} µm over Metal1 {W} µm");
        }
        {
            const double lead = 200, R = 350; const int segs = 128;
            var v = View();
            v.Shapes.Add(Poly(M1, Bend(lead, R, W / 2, segs, 0)));
            v.Shapes.Add(Poly(M2, Bend(lead, R, W / 2, segs, 0)));
            v.Shapes.Add(Poly(Via, Bend(lead, R, W / 2 - Enclosure, segs, Enclosure)));
            v.Shapes.Add(Port(1, 0, 0, LayoutRotation.R0, M1));
            v.Shapes.Add(Port(2, lead + R, R + lead, LayoutRotation.R270, M1));
            Save("F2", v, $"90° arc, centre-line radius {R} µm, {segs} segments, {lead} µm leads");
        }
        {
            var v = View();
            foreach (var s in StackedLine(0, L, W, 0)) v.Shapes.Add(s);
            v.Shapes.Add(Rect(M2, L, -50, L + 100, 50));                 // a Metal2-only pad off the end
            v.Shapes.Add(Port(1, 0, 0, LayoutRotation.R0, M1));
            v.Shapes.Add(Port(2, L + 100, 0, LayoutRotation.R180, M2));
            Save("F4a", v, "F1 with a 100 µm Metal2-only pad off port 2's end; port 2 on the pad's far edge, on Metal2");
        }
        {
            var v = View();
            foreach (var s in StackedLine(0, 450, W, 0)) v.Shapes.Add(s);
            foreach (var s in StackedLine(550, L, W, 0)) v.Shapes.Add(s);
            v.Shapes.Add(Rect(M1, 450, -W / 2, 550, W / 2));             // the underpass: Metal1 only
            v.Shapes.Add(Rect(M2, 490, -150, 510, 150));                 // the Metal2 line crossing over it (floating)
            v.Shapes.Add(Port(1, 0, 0, LayoutRotation.R0, M1));
            v.Shapes.Add(Port(2, L, 0, LayoutRotation.R180, M1));
            Save("F4b", v, "F1 dropping to Metal1 alone from 450 to 550 µm under a 20 µm Metal2 line crossing at 500 µm");
        }
        StackedWilkinson();
    }

    /// <summary>BST-6 A1 — F1 with Metal2 and the post pulled back from both ports by <c>p</c> µm, so the feed is Metal1
    /// alone for that length; the post keeps its 2 µm enclosure inside Metal2's new ends.</summary>
    private static void Fixtures6()
    {
        const double W = 20, L = 1000;
        foreach (double p in new[] { 20.0, 40.0, 80.0, 300.0 })
            {
                const double len = L;
                string cell = $"F1p{p:F0}";
                Directory.CreateDirectory(Path.Combine(Ws, cell, "layout"));
                File.Copy(Path.Combine(Ws, "F1", ".ccell"), Path.Combine(Ws, cell, ".ccell"), overwrite: true);
                var v = View();
                v.Shapes.Add(Rect(M1, 0, -W / 2, len, W / 2));
                v.Shapes.Add(Rect(M2, p, -W / 2, len - p, W / 2));
                v.Shapes.Add(Rect(Via, p + Enclosure, -W / 2 + Enclosure, len - p - Enclosure, W / 2 - Enclosure));
                v.Shapes.Add(Port(1, 0, 0, LayoutRotation.R0, M1));
                v.Shapes.Add(Port(2, len, 0, LayoutRotation.R180, M1));
                Save(cell, v, $"F1 at {len} µm with Metal2 and the post pulled back {p} µm from each port");
            }
    }

    /// <summary>F3 — the MMIC Wilkinson example's die, every Metal1 line stacked, the TFR as shipped, a ground pad with a
    /// round backside via beside each port.</summary>
    private static void StackedWilkinson()
    {
        string src = Path.GetFullPath("examples/MMIC Wilkinson");
        string tmp = Path.Combine(Path.GetTempPath(), "bst-wilk");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        CopyDir(src, tmp);
        string clay = Path.Combine(tmp, "Wilkinson", "layout", "Wilkinson.clay");
        var tech = TechPersistence.LoadFromFile(Path.Combine(tmp, "tech", "mmic-GaAs_2LM_100um.ctech"));
        var view = LayoutPersistence.LoadFromFile(clay);
        CircuitRF.Design.Layout.PCells.GeneratedCellsLifecycle.Regenerate(tmp, view, _ => tech, m => Console.Error.WriteLine("regen: " + m), clay);

        long tol = 10;
        var stackM1 = new Paths64();
        var keep = new List<LayoutShape>();
        string baseDir = Path.GetDirectoryName(clay)!;
        foreach (var inst in view.Instances)
        {
            var flat = LayoutFlatten.FlattenAllLevels(inst, baseDir, tech);
            if (flat.SurvivingInstances.Count > 0) throw new InvalidOperationException($"{inst.CellRef} did not resolve");
            bool tfr = inst.SchematicId == "R1";
            foreach (var s in flat.Shapes)
            {
                if (s is LabelShape) continue;
                if (!tfr && s.Layer == M1) stackM1.AddRange(LayoutClipper.ToClipperPaths(s, tol));
                else keep.Add(s);
            }
        }
        var m1 = Clipper.Union(stackM1, FillRule.NonZero);
        var post = Clipper.InflatePaths(m1, -Enclosure * U, JoinType.Miter, EndType.Polygon);

        var v = View();
        foreach (var layer in new[] { M1, M2 })
            foreach (var p in m1) v.Shapes.Add(new PolygonShape { Layer = layer, Xy = Flat(p) });
        foreach (var p in post) v.Shapes.Add(new PolygonShape { Layer = Via, Xy = Flat(p) });
        foreach (var s in keep) v.Shapes.Add(s);

        // A ground pad beside each port: 120 µm square on Metal1, its near edge 250 µm from the line's centre-line (past
        // the 200 µm a passive neighbour is taken into a standard), a 60 µm backside via drawn as a 32-gon at its centre.
        foreach (var lab in view.Shapes.OfType<LabelShape>().Where(l => l.IsPort))
        {
            double x = lab.X / (double)U, y = lab.Y / (double)U;
            bool alongX = lab.PortDirection is LayoutRotation.R0 or LayoutRotation.R180;
            double cx = alongX ? x + (lab.PortDirection == LayoutRotation.R0 ? 60 : -60) : x + 250 + 60;
            double cy = alongX ? y + 250 + 60 : y + (lab.PortDirection == LayoutRotation.R90 ? 60 : -60);
            v.Shapes.Add(Rect(M1, cx - 60, cy - 60, cx + 60, cy + 60));
            v.Shapes.Add(Poly(Bsv, Circle(cx, cy, 30, 32)));
            v.Shapes.Add(new LabelShape
            {
                Layer = lab.Layer, X = lab.X, Y = lab.Y, Text = lab.Text, Height = lab.Height, IsPort = true,
                PortDirection = lab.PortDirection, PortLayer = lab.PortLayer,
            });
        }
        Save("F3", v, $"stacked Wilkinson: {m1.Count} stacked Metal1 polygon(s), {keep.Count} TFR shape(s) as drawn, three ground pads");
    }

    private static long[] Flat(Path64 p) => p.SelectMany(q => new[] { q.X, q.Y }).ToArray();

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // the problem, and the merged model built from it
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static readonly TechnologyCache Cache = new();

    internal sealed record Loaded(PlanarProblem Problem, IReadOnlyList<PlanarPort> Ports, EmSetup Setup, int M1, int M2);

    internal static Loaded Load(string cell)
    {
        string cem = Path.Combine(Ws, cell, "em", cell + ".cem");
        var setup = EmSetupPersistence.LoadFromFile(cem);
        var res = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(Ws, ".cws"), Cache);
        var source = res.Source ?? throw new InvalidOperationException(cell + ": layout did not resolve");
        var (problem, ports) = Pcm9.ExtractPublic(setup, source);
        int m1 = problem.Layers.ToList().FindIndex(l => l.Name == "Metal1");
        int m2 = problem.Layers.ToList().FindIndex(l => l.Name == "Metal2");
        return new Loaded(problem, ports, setup, m1, m2);
    }

    private const double S = 1e6;
    private const int P = 6;   // Clipper PathsD precision (decimals of a µm); its default of 2 rounds a drawn arc off its circle   // metres → µm for Clipper
    private static PathsD ToPaths(PlanarPolygon p)
    {
        var r = new PathsD { new PathD(p.Outer.Select(v => new PointD(v.X * S, v.Y * S))) };
        foreach (var h in p.HoleRings) r.Add(new PathD(h.Select(v => new PointD(v.X * S, v.Y * S))));
        return r;
    }
    private static PathsD ToPaths(IEnumerable<PlanarPolygon> ps)
    {
        var r = new PathsD();
        foreach (var p in ps) r.AddRange(ToPaths(p));
        return Clipper.Union(r, new PathsD(), FillRule.NonZero, P);
    }

    private static List<PlanarPolygon> FromPaths(PathsD paths)
    {
        var tree = new PolyTreeD();
        var c = new ClipperD(6);
        c.AddSubject(paths);
        c.Execute(ClipType.Union, FillRule.NonZero, tree);
        var list = new List<PlanarPolygon>();
        void Walk(PolyPathD node)
        {
            for (int i = 0; i < node.Count; i++)
            {
                var outer = node[i];
                if (outer.Polygon is null || outer.Polygon.Count < 3) continue;
                var holes = new List<IReadOnlyList<EmPoint>>();
                for (int j = 0; j < outer.Count; j++)
                {
                    holes.Add(outer[j].Polygon!.Select(q => new EmPoint(q.x / S, q.y / S)).ToList());
                    Walk(outer[j]);
                }
                list.Add(new PlanarPolygon(outer.Polygon.Select(q => new EmPoint(q.x / S, q.y / S)).ToList(),
                                           holes.Count > 0 ? holes : null));
            }
        }
        Walk(tree);
        return list;
    }

    internal sealed record Merged(PlanarProblem Problem, PathsD Region, int Stack1, int Stack2, int Joints, double MarginUm)
    {
        /// <summary>(ii) with "-r": the rim beyond Metal1, which carries Metal2's sheet alone (a second class).</summary>
        public PathsD? Rim { get; init; }
    }

    /// <summary>
    /// The merged model of brief D1, emulated on the extracted problem. The stack S is every part of Metal1 ∩ Metal2 a post of
    /// the Metal1-Metal2 chain touches. A joint is where Metal1 or Metal2 continues outside S; the two-level model is kept
    /// within <paramref name="marginUm"/> of one. The merged region is S less that; its Metal1 cells get the parallel sheet.
    /// Outline (i): Metal1 is the conductor. (ii): Metal1 ∪ Metal2 over the merged region. Metal2 and the post are removed
    /// over the merged outline. <paramref name="viaMetal"/>: Metal2's thickness carries the post's σ·h over its width share
    /// (Metal2's σ is the post's, gold), which is what the stack's sheet then reads.
    /// </summary>
    internal static Merged Merge(Loaded l, bool unionOutline, bool viaMetal, double marginUm, double growUm = 0, bool rimClass = false)
    {
        var p = l.Problem;
        var m1 = ToPaths(p.Layers[l.M1].Polygons);
        var m2 = ToPaths(p.Layers[l.M2].Polygons);
        var posts = p.ViaList.Where(v => !v.ToGround && v.LowerLayerIndex == l.M1 && v.UpperLayerIndex == l.M2).ToList();
        var postPaths = ToPaths(posts.SelectMany(v => v.Polygons));

        // S: the components of M1 ∩ M2 that a post touches.
        var both = Clipper.Intersect(m1, m2, FillRule.NonZero, P);
        var stack = new PathsD();
        foreach (var comp in FromPaths(both))
        {
            var cp = ToPaths(comp);
            if (Clipper.Intersect(cp, postPaths, FillRule.NonZero, P).Count > 0) stack.AddRange(cp);
        }
        stack = Clipper.Union(stack, new PathsD(), FillRule.NonZero, P);

        // The rim: Metal2 beyond Metal1 no wider than the enclosure + 1 µm (F1w's), found by an opening — what survives
        // eroding and re-growing by 1.5 µm is a wide part (a pad, a crossing line), never a rim.
        PathsD Grow(PathsD x, double d) => Clipper.InflatePaths(x, d, JoinType.Miter, EndType.Polygon, 2.0, P);
        var m2Beyond = Clipper.Difference(m2, stack, FillRule.NonZero, P);
        var wide = Grow(Grow(m2Beyond, -(Enclosure + 1) / 2), (Enclosure + 1) / 2 + 0.01);
        var rim = Clipper.Intersect(Clipper.Difference(m2Beyond, wide, FillRule.NonZero, P), Grow(stack, Enclosure + 1), FillRule.NonZero, P);

        // Joints: metal of either level outside S that is not the rim.
        var outside = Clipper.Union(Clipper.Difference(m1, stack, FillRule.NonZero, P),
                                    Clipper.Difference(m2Beyond, rim, FillRule.NonZero, P), FillRule.NonZero, P);
        outside = Grow(Grow(outside, -0.05), 0.05);   // drop round-off slivers
        int joints = FromPaths(outside).Count;
        var region = marginUm > 0 && outside.Count > 0
            ? Clipper.Difference(stack, Grow(outside, marginUm), FillRule.NonZero, P)
            : stack;
        // the rim beside the merged region (not beside a kept margin)
        var rimHere = Clipper.Intersect(rim, Grow(region, Enclosure + 1), FillRule.NonZero, P);
        // (ii) puts that rim on Metal1; (i) throws it away. Either way Metal2 goes over the region and its rim.
        var newM1 = unionOutline ? Clipper.Union(m1, rimHere, FillRule.NonZero, P) : m1;
        var newM2 = Clipper.Difference(m2, Clipper.Union(region, rimHere, FillRule.NonZero, P), FillRule.NonZero, P);
        if (unionOutline) region = Clipper.Union(region, rimHere, FillRule.NonZero, P);
        if (growUm > 0)
        {
            // diagnostic only (not a brief variant): the merged sheet grown SIDEWAYS by growUm on each side, its ends kept
            // where they are (clipped to Metal1's own extent along x) — what equivalent width reproduces the stack's Z_c
            var b = Clipper.GetBounds(m1);
            double y0 = Math.Min(b.top, b.bottom) - 1e3, y1 = Math.Max(b.top, b.bottom) + 1e3;
            var grown = Clipper.Intersect(Grow(region, growUm),
                new PathsD { Clipper.MakePath(new double[] { b.left, y0, b.right, y0, b.right, y1, b.left, y1 }) },
                FillRule.NonZero, P);
            newM1 = Clipper.Union(newM1, grown, FillRule.NonZero, P);
            region = Clipper.Union(region, grown, FillRule.NonZero, P);
        }

        var layers = p.Layers.ToList();
        layers[l.M1] = layers[l.M1] with { Polygons = FromPaths(newM1) };
        layers[l.M2] = layers[l.M2] with { Polygons = FromPaths(newM2) };
        if (viaMetal)
        {
            // the post's share of the line: its area over the merged region's
            double share = Clipper.Area(Clipper.Intersect(postPaths, region, FillRule.NonZero, P)) / Clipper.Area(region);
            double h = p.Layers[l.M2].ZM - p.Layers[l.M1].ZM - p.Layers[l.M1].ThicknessM;   // the post spans the gap between the two metals
            var m2l = layers[l.M2];
            double sigmaPost = posts[0].SigmaSm;
            layers[l.M2] = m2l with { ThicknessM = m2l.ThicknessM + sigmaPost * h * share / m2l.SigmaSm };
        }
        var vias = new List<PlanarVia>();
        foreach (var v in p.ViaList)
        {
            if (!posts.Contains(v)) { vias.Add(v); continue; }
            var left = FromPaths(Clipper.Difference(ToPaths(v.Polygons), region, FillRule.NonZero, P))
                .Where(q => Math.Abs(Clipper.Area(ToPaths(q))) > 1e-6).ToList();
            if (left.Count > 0) vias.Add(v with { Polygons = left });
        }
        var merged = p with { Layers = layers, Vias = vias };
        return new Merged(merged, region, l.M1, l.M2, joints, marginUm) { Rim = rimClass && unionOutline && rimHere.Count > 0 ? rimHere : null };
    }

    /// <summary>Gives every Metal1 cell whose centre is inside the merged region PMS-3's parallel sheet.</summary>
    internal static (PlanarMesh Mesh, int Cells) ApplyStack(PlanarMesh mesh, Merged m)
    {
        if (m.Region.Count == 0) return (mesh, 0);
        var cells = new PlanarCell[mesh.Cells.Count];
        int n = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            var c = mesh.Cells[i];
            if (m.Rim is not null && c.LayerIndex == m.Stack1 && c.Film < 0 && Inside(m.Rim, CentroidUm(c)))
            {
                cells[i] = c with { Stack = 1 };
                n++;
            }
            else if (c.LayerIndex == m.Stack1 && c.Film < 0 && Inside(m.Region, CentroidUm(c)))
            {
                cells[i] = c with { Stack = 0 };
                n++;
            }
            else cells[i] = c;
        }
        var stacks = new List<PlanarMeshStack> { new(m.Stack1, m.Stack2, m.Stack1) };
        if (m.Rim is not null) stacks.Add(new PlanarMeshStack(m.Stack2, m.Stack2, m.Stack1));   // Metal2's sheet alone, on Metal1
        return (mesh with { Cells = cells, Stacks = stacks }, n);
    }

    private static PointD CentroidUm(PlanarCell c)
    {
        if (c.Shape is { } s)
        {
            var pts = s.Ring;
            double x = 0, y = 0;
            foreach (var q in pts) { x += q.X; y += q.Y; }
            return new PointD(x / pts.Count * S, y / pts.Count * S);
        }
        return new PointD(c.CenterX * S, 0.5 * (c.YMin + c.YMax) * S);
    }

    private static bool Inside(PathsD region, PointD pt)
    {
        int wind = 0;
        foreach (var path in region)
            if (Clipper.PointInPolygon(pt, path) == PointInPolygonResult.IsInside) wind += Clipper.IsPositive(path) ? 1 : -1;
        return wind != 0;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // meshing and solving
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal static PlanarMeshSettings MeshSettings(EmSetup setup, string boundary, int across)
        => (setup.PlanarMesh with
        {
            BoundaryCells = boundary == "band" ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase,
            MinCellsAcrossConductor = across,
            Auto = false,
            LocalGrid = Environment.GetEnvironmentVariable("BST_LOCAL") != "off",
            StackedRegions = Environment.GetEnvironmentVariable("BST_PMS3") != "off",
        }) with
        {
            // BST-6 C — where the post's own metal conducts sideways: none (today's model), lower, upper, split
            PostSheet = Enum.Parse<PlanarPostSheet>(Environment.GetEnvironmentVariable("BST_POST") ?? "None", ignoreCase: true),
        };

    internal sealed record Built(PlanarProblem Meshed, PlanarMeshReport Report, PlanarMesh Mesh,
                                 IReadOnlyList<PlanarFeedLead> Leads, Merged? Merge, int StackCells);

    internal static Built Build(Loaded l, string model, PlanarMeshSettings ms, bool deembed)
    {
        Merged? mg = null;
        var problem = l.Problem;
        if (model == "m1only")
        {
            var ly = problem.Layers.ToList();
            ly[l.M2] = ly[l.M2] with { Polygons = [] };
            problem = problem with { Layers = ly, Vias = problem.ViaList.Where(v => v.ToGround).ToList() };
        }
        else if (model.StartsWith("merge", StringComparison.Ordinal))
        {
            bool union = model.StartsWith("merge-ii", StringComparison.Ordinal);
            bool v = model.Contains("-v", StringComparison.Ordinal);
            double margin = 0;
            if (model.Split('-').FirstOrDefault(t => t.StartsWith('m') && t.Length > 1 && char.IsDigit(t[1])) is { } mk)
                margin = double.Parse(mk[1..], CultureInfo.InvariantCulture) * MarginCellUm(l, ms);
            double grow = 0;
            if (model.Split('-').FirstOrDefault(t => t.StartsWith('g') && t.Length > 1 && char.IsDigit(t[1])) is { } gk)
                grow = double.Parse(gk[1..], CultureInfo.InvariantCulture);
            mg = Merge(l, union, v, margin, grow, model.Split('-').Contains("r"));
            problem = mg.Problem;
        }
        var (grounded, _, _) = PlanarGroundPath.Extend(problem, l.Ports);
        var st = PlanarSolveSettings.Default;
        var feed = deembed
            ? PlanarFeedExtension.ExtendDetailed(grounded, l.Ports, st.Calibration)
            : new PlanarFeedExtensionResult(grounded, [], [], new HashSet<int>());
        var report = new PlanarKernel().Mesh(feed.Problem, ms, ports: l.Ports, leads: feed.Leads);
        var mesh = report.Mesh;
        int stackCells = 0;
        if (mg is not null)
        {
            // A grown lead stays Metal1 alone, as in the full model: the standards that de-embed it are Metal1-only
            // lines in both models, so the two differ only over the drawn line.
            var mg2 = mg;
            (mesh, stackCells) = ApplyStack(mesh, mg2);
        }
        return new Built(feed.Problem, report, mesh, feed.Leads, mg, stackCells);
    }

    /// <summary>A joint margin's "cell": the narrowest drawn width over the cells-across setting.</summary>
    private static double MarginCellUm(Loaded l, PlanarMeshSettings ms) => 20.0 / ms.MinCellsAcrossConductor;

    internal static PlanarSolveSettings SolveSettings(bool deembed)
    {
        var fill = PlanarSolveSettings.Default.Fill ?? PlanarFillSettings.Default;
        // BST-7 A3 — BST_DIRECT=<samples>: the direct ẑẑ kernel on every span pair
        if (Environment.GetEnvironmentVariable("BST_DIRECT") is { Length: > 0 } ds)
            fill = fill with { DirectVerticalKernel = true, VerticalTableSamples = int.Parse(ds, CultureInfo.InvariantCulture) };
        // BST-9 — BST_REM=near,mid,far: the remainder rule's node counts
        if (Environment.GetEnvironmentVariable("BST_REM") is { Length: > 0 } rm)
        {
            var q = rm.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            fill = fill with { RemainderNodesNear = q[0], RemainderNodesMid = q[1], RemainderNodesFar = q[2] };
        }
        // BST-13 — BST_SING=near,mid,far: the singular (outer) rule's node counts
        if (Environment.GetEnvironmentVariable("BST_SING") is { Length: > 0 } sg)
        {
            var q = sg.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            fill = fill with { NearNodes = q[0], MidNodes = q[1], FarNodes = q[2] };
        }
        return PlanarSolveSettings.Default with
        {
            Deembed = deembed,
            Fill = fill with { EdgePortReturn = PlanarEdgePortReturn.Ground, MemoryLimitBytes = 12_000_000_000 },
            CurrentDensityPortNumber = -1,
        };
    }

    private static void Solve(string[] a)
    {
        string cell = a[0], model = a[1], boundary = a[2];
        int across = int.Parse(a[3], CultureInfo.InvariantCulture);
        double[] f = a[4].Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture) * 1e9).ToArray();
        bool deembed = a.Length <= 5 || a[5] == "deembed";
        var l = Load(cell);
        var ms = MeshSettings(l.Setup, boundary, across);
        var sw = Stopwatch.StartNew();
        var b = Build(l, model, ms, deembed);
        double meshS = sw.Elapsed.TotalSeconds;
        var resolved = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        var r = PlanarSolve.Run(b.Meshed, b.Mesh, resolved, f, SolveSettings(deembed), null, b.Leads);
        double total = sw.Elapsed.TotalSeconds;
        var rec = new Dictionary<string, object?>
        {
            ["cell"] = cell, ["model"] = model, ["tag"] = Environment.GetEnvironmentVariable("BST_TAG"), ["boundary"] = boundary, ["across"] = across, ["deembed"] = deembed,
            ["N"] = r.UnknownCount, ["bandElements"] = b.Report.BandElements, ["wallVias"] = b.Report.WallVias,
            ["stackCells"] = b.StackCells, ["joints"] = b.Merge?.Joints, ["marginUm"] = b.Merge?.MarginUm,
            ["meshS"] = meshS, ["wallS"] = total,
            ["staircasedNote"] = b.Report.AllFindings.Select(x => x.ToString()).FirstOrDefault(t => t.Contains("STAIRCASED", StringComparison.Ordinal)),
            ["points"] = r.Points.Select(pt => new Dictionary<string, object?>
            {
                ["f"] = pt.FrequencyHz,
                ["S"] = Mat(pt.S), ["Raw"] = Mat(pt.RawS), ["fitMs"] = pt.KernelFitMs, ["dutMs"] = pt.DutMs, ["calMs"] = pt.CalibrationMs,
                ["cal"] = pt.Calibrations.Select(c => new[] { c.PortNumber, c.Gamma.Gamma.Real, c.Gamma.Gamma.Imaginary, c.Zc.Real, c.Zc.Imaginary }).ToArray(),
            }).ToList(),
            ["notes"] = r.Notes.Where(t => t.Length < 400).ToList(),
        };
        string outPath = Environment.GetEnvironmentVariable("BST_OUT") ?? Path.Combine(Ws, "..", "bst-results.jsonl");
        File.AppendAllText(outPath, JsonSerializer.Serialize(rec) + "\n");
        Console.Error.WriteLine($"{cell} {model} {boundary} {across} {(deembed ? "deembed" : "raw")}: N {r.UnknownCount}, band {b.Report.BandElements}, " +
                                $"stack cells {b.StackCells}, {total:F1} s");
    }

    internal static double[][] Mat(NumFlat.Mat<Complex>? m)
    {
        if (m is not { } x) return [];
        var r = new double[x.RowCount * x.ColCount][];
        for (int i = 0; i < x.RowCount; i++)
            for (int j = 0; j < x.ColCount; j++) r[i * x.ColCount + j] = [x[i, j].Real, x[i, j].Imaginary];
        return r;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // probe and vias
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>R12 at 0 Hz (no grown leads, so nothing is peeled), and the analytic parallel sheet over the distance
    /// between the two reference planes: L / (W·Σσt), with the post's σ·gap·(its width share) for the -v variants.</summary>
    private static void Dc(string cell, string models)
    {
        var l = Load(cell);
        var p = l.Problem;
        var m1 = p.Layers[l.M1]; var m2 = p.Layers[l.M2];
        double gap = m2.ZM - m1.ZM - m1.ThicknessM;
        foreach (var model in models.Split(','))
            foreach (var bc in new[] { "staircase", "band" })
                foreach (int across in new[] { 4, 6 })
                {
                    if (bc == "band" && !cell.StartsWith("F2", StringComparison.Ordinal)) continue;
                    var b = Build(l, model, MeshSettings(l.Setup, bc, across), deembed: false);
                    var ports = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
                    var r = PlanarDcSolve.Solve(b.Meshed, b.Mesh, ports);
                    double r12 = -1 / r.Y[0, 1].Real;
                    double len = Math.Abs(ports[1].ReferencePlaneM - ports[0].ReferencePlaneM);
                    Console.WriteLine($"{cell} {model} {bc} {across}: R12 {r12 * 1e3:F3} mΩ, N {b.Mesh.Bases.Count}, planes {ports[0].ReferencePlaneM * 1e6:F2} / {ports[1].ReferencePlaneM * 1e6:F2} µm (L {len * 1e6:F2} µm)");
                }
        double w = 20e-6;
        double g2 = m1.SigmaSm * m1.ThicknessM + m2.SigmaSm * m2.ThicknessM;
        double gv = g2 + p.ViaList.First(v => !v.ToGround).SigmaSm * gap * (16.0 / 20.0);
        Console.WriteLine($"analytic per mm of 20 µm line: two sheets {1e-3 / (w * g2) * 1e3:F3} mΩ, with the post {1e-3 / (w * gv) * 1e3:F3} mΩ (gap {gap * 1e6:F2} µm)");
    }

    private static void Probe(string cell)
    {
        var l = Load(cell);
        var p = l.Problem;
        for (int i = 0; i < p.Layers.Count; i++)
            Console.WriteLine($"level {i} {p.Layers[i].Name}: z {p.Layers[i].ZM * 1e6:F3} µm, t {p.Layers[i].ThicknessM * 1e6:F2} µm, σ {p.Layers[i].SigmaSm:G3}, " +
                              $"{p.Layers[i].Polygons.Count} polygon(s), {p.Layers[i].Films.Count} film(s)");
        foreach (var v in p.ViaList)
            Console.WriteLine($"via {v.LowerLayerIndex}->{v.UpperLayerIndex} σ {v.SigmaSm:G3}: {v.Polygons.Count} polygon(s), vertices {string.Join(",", v.Polygons.Select(q => q.Outer.Count))}");
        foreach (var port in l.Ports)
            Console.WriteLine($"port {port.Number} at ({port.Location.X * 1e6:F1}, {port.Location.Y * 1e6:F1}) µm, {port.Side}, level {port.LayerIndex}");
        foreach (var model in (Environment.GetEnvironmentVariable("BST_MODELS") ?? "full,merge-i,merge-ii").Split(','))
            foreach (var bc in new[] { "staircase", "band" })
                foreach (int across in new[] { 4, 6 })
                {
                    try
                    {
                        var sw = Stopwatch.StartNew();
                        var b = Build(l, model, MeshSettings(l.Setup, bc, across), deembed: true);
                        Console.WriteLine($"{model} {bc} {across}: N {b.Mesh.Bases.Count}, band elements {b.Report.BandElements}, walls {b.Report.WallVias}, " +
                                          $"stack cells {b.StackCells}, joints {b.Merge?.Joints}, {sw.Elapsed.TotalSeconds:F1} s; PMS-3 stacks {b.Report.Mesh.Stacks.Count} " +
                                          $"({b.Report.Mesh.Cells.Count(c => c.Stack >= 0)} cells); band levels " +
                                          string.Join(" / ", b.Report.BandLevels.Select(x => x.ToString())) +
                                          (b.Report.AllFindings.Select(x => x.ToString()).FirstOrDefault(t => t.Contains("STAIRCASED", StringComparison.Ordinal)) is { } s ? "\n    " + s : ""));
                    }
                    catch (Exception ex) { Console.WriteLine($"{model} {bc} {across}: {ex.GetType().Name}: {ex.Message}"); }
                }
    }

    /// <summary>C — every via footprint of a cell against each of R-pcm7-3's wall criteria, in PlanarViaWallPlan.Eligible's
    /// order and arithmetic (it is internal): vertices after repeated and collinear ones are dropped (3–16), strict
    /// convexity, extent ≤ 4 × the via's length; and clearance, measured here as the footprint's distance inside the
    /// metal of each level it joins (the mesher's own test is ≥ 0.3 of a cell face, which needs a mesh).</summary>
    private static void Vias(string cell)
    {
        var l = Load(cell);
        var p = l.Problem;
        foreach (var v in p.ViaList)
        {
            double len = v.ToGround ? p.Layers[v.UpperLayerIndex].ZM : p.Layers[v.UpperLayerIndex].ZM - p.Layers[v.LowerLayerIndex].ZM;
            foreach (var poly in v.Polygons)
            {
                var outer = poly.Outer;
                double ext = 0;
                foreach (var a in outer) foreach (var c in outer) ext = Math.Max(ext, Math.Sqrt((a.X - c.X) * (a.X - c.X) + (a.Y - c.Y) * (a.Y - c.Y)));
                var pts = outer.ToList();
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
                bool convex = true;
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[i]; var b = pts[(i + 1) % pts.Count]; var c = pts[(i + 2) % pts.Count];
                    if ((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X) <= 0) convex = false;
                }
                bool verts = pts.Count is >= 3 and <= 16, extOk = ext <= 4 * len, holes = !poly.HoleRings.Any();
                // clearance: the least distance from the footprint to the edge of each joined level's metal
                var fp = ToPaths(poly);
                var clear = new List<string>();
                foreach (int li in new[] { v.LowerLayerIndex, v.UpperLayerIndex }.Where(i => i >= 0))
                {
                    var metal = ToPaths(p.Layers[li].Polygons);
                    double lo = 0, hi = 200;
                    if (Clipper.Area(Clipper.Difference(fp, metal, FillRule.NonZero, P)) > 1e-6) { clear.Add($"{p.Layers[li].Name}: outside the metal"); continue; }
                    for (int it = 0; it < 30; it++)
                    {
                        double mid = 0.5 * (lo + hi);
                        bool inside = Clipper.Area(Clipper.Difference(Clipper.InflatePaths(fp, mid, JoinType.Round, EndType.Polygon, 2.0, P), metal, FillRule.NonZero, P)) < 1e-6;
                        if (inside) lo = mid; else hi = mid;
                    }
                    clear.Add($"{p.Layers[li].Name}: {lo:F2} µm");
                }
                Console.WriteLine($"via {(v.ToGround ? "ground" : p.Layers[v.LowerLayerIndex].Name)}->{p.Layers[v.UpperLayerIndex].Name}: " +
                                  $"{outer.Count} drawn / {pts.Count} kept vertices [{(verts ? "pass" : "FAIL")}], " +
                                  $"convex [{(convex ? "pass" : "FAIL")}], extent {ext * 1e6:F1} µm vs 4 × {len * 1e6:F1} µm [{(extOk ? "pass" : "FAIL")}], " +
                                  $"holes [{(holes ? "pass" : "FAIL")}], clearance {string.Join(", ", clear)}");
            }
        }
    }

    /// <summary>BST-6 D1 — G_A^zz's fit against direct integration at a stacked line's own heights: L9c Tier 5's
    /// measurement (ViaBasisTests.M3_Tier5), the scaled error |ΔG|·4πR over the free-space kernel, at the cell's own medium
    /// and its post's two levels, out to ρ/λ = 0.5 (λ the free-space wavelength, as the refusal asks it).</summary>
    private static void Gzz(string cell, string ghzList)
    {
        var l = Load(cell);
        var p = l.Problem;
        var stack = p.EffectiveStack;
        Console.WriteLine($"{cell}: stack top {stack.TopZ * 1e6:F2} µm, interfaces {string.Join(", ", stack.InterfaceZ.Select(z => (z * 1e6).ToString("F2")))} µm; " +
                          $"layers {string.Join(" | ", stack.Layers.Select(m => $"{m.ThicknessM * 1e6:F2} µm εr {m.Material.EpsR:F2}"))}");
        var spans = p.ViaList.Where(v => !v.ToGround).Select(v => (v.LowerLayerIndex, v.UpperLayerIndex)).Distinct().ToList();
        double[] rl = [1e-3, 1e-2, 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5, 0.75, 1.0];
        foreach (var (lo, hi) in spans)
        {
            double zLo = p.LevelZ(lo), zHi = p.LevelZ(hi);
            Console.WriteLine($"post {p.Layers[lo].Name} → {p.Layers[hi].Name}: z {zLo * 1e6:F2} / {zHi * 1e6:F2} µm (span {(zHi - zLo) * 1e6:F2} µm)");
            foreach (double ghz in ghzList.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)))
            {
                double f = ghz * 1e9, lam = EmConstants.C0 / f;
                var g = new LayeredSpectralGreens(stack, f);
                double zMid = 0.5 * (zLo + zHi);
                foreach (var (label, z, zp) in new[] { ("lo-lo", zLo, zLo), ("hi-hi", zHi, zHi), ("hi-lo", zHi, zLo), ("mid-mid", zMid, zMid), ("mid-lo", zMid, zLo) })
                {
                    var m = Dcim.FitAtHeights(g, GreensKernel.VerticalVectorPotential, z, zp);
                    var row = new List<string>();
                    foreach (double x in rl)
                    {
                        double rho = x * lam;
                        Complex exact = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.VerticalVectorPotential, rho, z, zp).Value;
                        Complex fit = m.EvaluateAtHeights(rho);
                        double r = Math.Sqrt(rho * rho + (z - zp) * (z - zp));
                        row.Add(((exact - fit).Magnitude * 4 * Math.PI * r).ToString("E1", CultureInfo.InvariantCulture));
                    }
                    Console.WriteLine($"{ghz,5} GHz {label,-8} " + string.Join(" ", row));
                }
            }
        }
        Console.WriteLine("columns: ρ/λ = " + string.Join(" ", rl));
    }

    /// <summary>BST-6 D1 — G_A^zz's scaled error against EvaluateInterior on a HAND-BUILT grounded stack ("t_um:eps:tand,…"
    /// bottom to top, air above), for a vertical span zLo..zHi µm, at each GHz: the measurement Dcim documents, at the heights
    /// asked about.</summary>
    private static void GzzStack(string spec, string zLoUm, string zHiUm, string ghzList)
    {
        var layers = spec.Split(',').Select(x => x.Split(':')).Select(a => new MediumLayer(
            double.Parse(a[0], CultureInfo.InvariantCulture) * 1e-6,
            new EmMaterial(double.Parse(a[1], CultureInfo.InvariantCulture), a.Length > 2 ? double.Parse(a[2], CultureInfo.InvariantCulture) : 0.002))).ToList();
        var stack = new LayerStack(Termination.Pec, layers, Termination.Air);
        double zLo = double.Parse(zLoUm, CultureInfo.InvariantCulture) * 1e-6, zHi = double.Parse(zHiUm, CultureInfo.InvariantCulture) * 1e-6;
        Console.WriteLine($"stack {spec}; span {zLo * 1e6:F2}..{zHi * 1e6:F2} µm (span/zLo {(zHi - zLo) / zLo:F3})");
        double[] rl = [1e-3, 1e-2, 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5, 0.75, 1.0];
        foreach (double ghz in ghzList.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)))
        {
            double f = ghz * 1e9, lam = EmConstants.C0 / f;
            var g = new LayeredSpectralGreens(stack, f);
            double zMid = 0.5 * (zLo + zHi);
            foreach (var (label, z, zp) in new[] { ("lo-lo", zLo, zLo), ("hi-hi", zHi, zHi), ("hi-lo", zHi, zLo), ("mid-mid", zMid, zMid), ("mid-lo", zMid, zLo) })
            {
                var m = Dcim.FitAtHeights(g, GreensKernel.VerticalVectorPotential, z, zp);
                var row = new List<string>();
                foreach (double x in rl)
                {
                    double rho = x * lam;
                    Complex exact = SommerfeldIntegral.EvaluateInterior(g, GreensKernel.VerticalVectorPotential, rho, z, zp).Value;
                    Complex fit = m.EvaluateAtHeights(rho);
                    double r = Math.Sqrt(rho * rho + (z - zp) * (z - zp));
                    row.Add(((exact - fit).Magnitude * 4 * Math.PI * r).ToString("E1", CultureInfo.InvariantCulture));
                }
                Console.WriteLine($"{ghz,5} GHz {label,-8} " + string.Join(" ", row));
            }
        }
        Console.WriteLine("columns: ρ/λ = " + string.Join(" ", rl));
    }

    /// <summary>BST-6 A1 — each port's grown lead, its resolution, what lies inside the calibration's end run on each
    /// level, and the standards BuildSet builds for the band.</summary>
    private static void Feed(string cell, string band)
    {
        var l = Load(cell);
        var lohi = band.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture) * 1e9).ToArray();
        var ms = MeshSettings(l.Setup, "staircase", 4);
        var b = Build(l, "full", ms, deembed: true);
        var cal = PlanarCalibrationSettings.Default;
        var slab = b.Meshed.Slab;
        double endRun = cal.EndRunHeights * slab.HeightM;
        Console.WriteLine($"{cell}: N {b.Mesh.Bases.Count}; end run {endRun * 1e6:F1} µm; crossover {PlanarCalibration.QuasiStaticCrossoverHz(slab) / 1e9:F3} GHz");
        foreach (var lead in b.Leads) Console.WriteLine($"  lead: port {lead.PortNumber}, {lead.LengthM * 1e6:F2} µm, drawn edge {lead.DrawnEdgeM * 1e6:F2} µm");
        if (b.Leads.Count == 0) Console.WriteLine("  no lead grown");
        var ports = PlanarPorts.ResolveAll(b.Mesh, l.Ports);
        foreach (var pr in ports)
        {
            bool alongX = pr.Direction == PlanarBasisDirection.X;
            bool fromLow = pr.Side is PlanarPortSide.MinX or PlanarPortSide.MinY;
            Console.WriteLine($"  port {pr.Number}: level {pr.LayerIndex}, plane {pr.ReferencePlaneM * 1e6:F2} µm, outer {pr.OuterEdgeM * 1e6:F2} µm, " +
                              $"width {pr.WidthM * 1e6:F2} µm, first cells {string.Join(", ", pr.LongitudinalRunM.Take(6).Select(x => (x * 1e6).ToString("F2")))} µm, " +
                              $"end-run cells {PlanarCalibration.EndRunCellsFor(pr, slab, cal)}");
            var perLevel = new SortedDictionary<int, (int Cells, double Near, double Far, double TLo, double THi)>();
            int verts = 0; double vNear = double.PositiveInfinity;
            foreach (var c in b.Mesh.Cells)
            {
                double mid = alongX ? c.CenterX : 0.5 * (c.YMin + c.YMax);
                double along = fromLow ? mid - pr.OuterEdgeM : pr.OuterEdgeM - mid;
                if (along < 0 || along > endRun) continue;
                double lo = alongX ? c.XMin : c.YMin, hi = alongX ? c.XMax : c.YMax;
                double near = fromLow ? lo - pr.OuterEdgeM : pr.OuterEdgeM - hi;
                double t0 = alongX ? c.YMin : c.XMin, t1 = alongX ? c.YMax : c.XMax;
                var e = perLevel.GetValueOrDefault(c.LayerIndex, (0, double.PositiveInfinity, 0, double.PositiveInfinity, double.NegativeInfinity));
                perLevel[c.LayerIndex] = (e.Cells + 1, Math.Min(e.Near, near), Math.Max(e.Far, along), Math.Min(e.TLo, t0), Math.Max(e.THi, t1));
            }
            foreach (var bs in b.Mesh.Bases.Where(x => x.Direction == PlanarBasisDirection.Z))
            {
                var c = b.Mesh.Cells[bs.CellA];
                double mid = alongX ? c.CenterX : 0.5 * (c.YMin + c.YMax);
                double along = fromLow ? mid - pr.OuterEdgeM : pr.OuterEdgeM - mid;
                if (along < 0 || along > endRun) continue;
                verts++;
                double lo = alongX ? c.XMin : c.YMin, hi = alongX ? c.XMax : c.YMax;
                vNear = Math.Min(vNear, fromLow ? lo - pr.OuterEdgeM : pr.OuterEdgeM - hi);
            }
            foreach (var (lv, e) in perLevel)
                Console.WriteLine($"    level {lv} ({b.Meshed.Layers[lv].Name}): {e.Cells} cells in the end run, nearest {e.Near * 1e6:F2} µm from the outer edge, " +
                                  $"across {e.TLo * 1e6:F2}..{e.THi * 1e6:F2} µm");
            Console.WriteLine($"    vertical bases in the end run: {verts}, nearest {vNear * 1e6:F2} µm from the outer edge");
            var set = PlanarCalibration.BuildSet(pr, slab, lohi[0], lohi[1], cal, b.Meshed.Layers[pr.LayerIndex].Name);
            Console.WriteLine($"    standards for {lohi[0] / 1e9:F0}-{lohi[1] / 1e9:F0} GHz: " +
                              string.Join(", ", set.Select(x => $"{x.LengthM * 1e6:F1} µm")) +
                              $" (levels in a standard: {string.Join(",", set[0].Mesh.LayerNames)})");
        }
    }
}

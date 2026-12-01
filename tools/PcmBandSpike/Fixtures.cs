// PCM-2 fixtures: the shipped PCells that draw non-Manhattan metal, generated through their own generators with the
// registry's default parameters on a shipped technology and flattened exactly as the extractor flattens them, plus
// three synthetic shapes built in code. Everything is returned in micrometres, rings with metal on the left.

using Clipper2Lib;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.Mom;

internal sealed record Fixture(string Name, string Stack, GroundedSlab Slab, double FreqHz, List<Pt[]> Rings, string? Note = null);

internal static class Fixtures
{
    public const string Fr4Tech = "pcb-2layer_FR-4_70mil_1oz";
    public const string GaAsTech = "mmic-GaAs_2LM_100um";

    public static IEnumerable<Fixture> All()
    {
        foreach (var (tech, stack, slab, f) in new[]
                 {
                     (Fr4Tech, "FR-4", GroundedSlab.Fr4Starter, 10e9),
                     (GaAsTech, "GaAs", GroundedSlab.GaAsStarter, 20e9),
                 })
        {
            foreach (var (kind, ports, id, label, overrides) in new (SymbolKind, int, string, string, (string, double)[])[]
                     {
                         (SymbolKind.MCurve, 2, MCurvePCell.GeneratorId, "MCurve", []),
                         (SymbolKind.MRadial, 1, MRadialPCell.GeneratorId, "MRadial", []),
                         (SymbolKind.MMiter, 2, MMiterPCell.GeneratorId, "MMiter", []),
                         (SymbolKind.MBend, 2, MBendPCell.GeneratorId, "MBend (optimal mitre)", [("Miter", 2), ("Mitered", 1)]),
                         (SymbolKind.Mtaper, 2, MTaperPCell.GeneratorId, "MTaper", []),
                         (SymbolKind.Mklopf, 2, MKlopfPCell.GeneratorId, "MKlopf", []),
                         (SymbolKind.OctSpiral, 2, OctSpiralPCell.GeneratorId, "OctSpiral", []),
                     })
            {
                if (kind == SymbolKind.OctSpiral && stack != "GaAs") continue;
                Fixture? fx = null;
                string? err = null;
                try { fx = FromPCell(label, stack, slab, f, tech, kind, ports, id, overrides); }
                catch (Exception ex) { err = ex.Message; }
                yield return fx ?? new Fixture(label, stack, slab, f, [], "not generated: " + err);
            }
        }

        // synthetic
        foreach (double deg in new[] { 15.0, 30, 45 })
        {
            yield return new Fixture($"line {deg:F0}° (72 µm)", "GaAs", GroundedSlab.GaAsStarter, 20e9, [ZLine(72, deg, 3 * 72, 10 * 72)]);
            yield return new Fixture($"line {deg:F0}° (3.0 mm)", "FR-4", GroundedSlab.Fr4Starter, 10e9, [ZLine(3000, deg, 3 * 3000, 6 * 3000)]);
        }
        yield return new Fixture("line 0° (72 µm)", "GaAs", GroundedSlab.GaAsStarter, 20e9, [ZLine(72, 0, 3 * 72, 10 * 72)]);
        yield return new Fixture("narrow arc (10 µm, 16 segments)", "GaAs", GroundedSlab.GaAsStarter, 20e9, [Arc(60, 10, 90, 16)]);
        yield return new Fixture("chamfered pad", "GaAs", GroundedSlab.GaAsStarter, 20e9,
            [Ccw([new(0, 0), new(220, 0), new(300, 80), new(300, 240), new(0, 240)])]);
    }

    public static Fixture FromPCell(string label, string stack, GroundedSlab slab, double f, string techId,
                                    SymbolKind kind, int ports, string id, (string, double)[] overrides)
    {
        var tech = ShippedTechnologies.Load(techId);
        var p = new Dictionary<string, PCellValue>(SchematicLayoutPlanner.ResolveDefaultParameters(kind, ports, tech));
        foreach (var (k, v) in overrides) if (p.ContainsKey(k)) p[k] = (p[k].Kind == PCellValueKind.Int ? PCellValue.Int((long)v) : PCellValue.Real(v));
        if (!PCellRegistry.TryGet(id, out var gen)) throw new InvalidOperationException($"no generator {id}");
        var res = gen(p, tech, PCellLayerSelection.Default);
        // the layer that carries the most metal is the conductor these fixtures are about
        var byLayer = new Dictionary<LayerKey, Paths64>();
        foreach (var s in res.Shapes)
        {
            IReadOnlyList<long[]> rings;
            try { rings = LayoutFlattener.Flatten(s, LayoutFlattener.ResolveTolDbu(s, tech)); }
            catch (ArgumentOutOfRangeException) { continue; }
            if (!byLayer.TryGetValue(s.Layer, out var paths)) byLayer[s.Layer] = paths = [];
            for (int r = 0; r < rings.Count; r++)
            {
                var path = new Path64();
                for (int i = 0; i + 1 < rings[r].Length; i += 2) path.Add(new Point64(rings[r][i], rings[r][i + 1]));
                if (r > 0) path.Reverse();
                paths.Add(path);
            }
        }
        if (byLayer.Count == 0) throw new InvalidOperationException("no flattenable shape");
        var main = byLayer.OrderByDescending(kv => kv.Value.Sum(q => Math.Abs(Clipper.Area(q)))).First().Value;
        var union = Clipper.Union(main, FillRule.NonZero);
        double scale = 1.0 / LayoutUnits.DefaultDbuPerMicron;
        var rings2 = new List<Pt[]>();
        foreach (var path in union)
        {
            var pts = path.Select(q => new Pt(q.X * scale, q.Y * scale)).ToArray();
            rings2.Add(pts);   // Clipper: outers positive (CCW), holes negative (CW) — metal on the left either way
        }
        string note = string.Join(", ", p.Where(kv => kv.Value.Kind == PCellValueKind.Real).Take(6)
                                         .Select(kv => $"{kv.Key}={kv.Value.AsReal():G4}"));
        return new Fixture(label, stack, slab, f, Simplify(rings2), note);
    }

    /// <summary>Drop repeated and exactly collinear vertices (a union can leave them).</summary>
    private static List<Pt[]> Simplify(List<Pt[]> rings)
    {
        var outR = new List<Pt[]>();
        foreach (var r in rings)
        {
            var l = r.ToList();
            bool changed = true;
            while (changed && l.Count > 3)
            {
                changed = false;
                for (int i = 0; i < l.Count && l.Count > 3; i++)
                {
                    Pt a = l[(i - 1 + l.Count) % l.Count], b = l[i], c = l[(i + 1) % l.Count];
                    if (b == a || Predicates.Orient(a, b, c) == 0) { l.RemoveAt(i); changed = true; i--; }
                }
            }
            outR.Add([.. l]);
        }
        return outR;
    }

    public static Pt[] Ccw(Pt[] r)
    {
        double s = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) s += r[j].Cross(r[i]);
        if (s < 0) Array.Reverse(r);
        return r;
    }

    /// <summary>Feed along +x, an oblique section at θ, feed along +x: the outline of the centre line offset by w/2,
    /// mitred at the two joints.</summary>
    public static Pt[] ZLine(double w, double deg, double feed, double len, double portAt = 0)
    {
        double th = deg * Math.PI / 180;
        Pt c0 = new(0, 0), c1 = new(feed, 0), c2 = c1 + len * new Pt(Math.Cos(th), Math.Sin(th)), c3 = c2 + new Pt(feed, 0);
        // optional collinear vertices on each feed, portAt from its open end: a hard gridline exactly there in every mesh
        var c = portAt > 0
            ? new[] { c0, new Pt(portAt, 0), c1, c2, c3 - new Pt(portAt, 0), c3 }
            : new[] { c0, c1, c2, c3 };
        var left = new List<Pt>(); var right = new List<Pt>();
        for (int i = 0; i < c.Length; i++)
        {
            Pt dIn = i > 0 ? (c[i] - c[i - 1]).Unit : (c[1] - c[0]).Unit;
            Pt dOut = i < c.Length - 1 ? (c[i + 1] - c[i]).Unit : dIn;
            Pt nIn = dIn.Left, nOut = dOut.Left;
            Pt bis = (nIn + nOut).Unit;
            double k = 0.5 * w / bis.Dot(nIn);
            left.Add(c[i] + k * bis); right.Add(c[i] - k * bis);
        }
        right.Reverse();
        var ring = right.Concat(left).ToArray();
        return Ccw(ring);
    }

    /// <summary>A 90°-style arc of centre-line radius r and width w, n straight segments per side.</summary>
    public static Pt[] Arc(double r, double w, double deg, int n)
    {
        var outer = new List<Pt>(); var inner = new List<Pt>();
        for (int i = 0; i <= n; i++)
        {
            double a = deg * Math.PI / 180 * i / n;
            outer.Add(new Pt((r + w / 2) * Math.Cos(a), (r + w / 2) * Math.Sin(a)));
            inner.Add(new Pt((r - w / 2) * Math.Cos(a), (r - w / 2) * Math.Sin(a)));
        }
        inner.Reverse();
        return Ccw([.. outer, .. inner]);
    }
}

// Which via entry a via drawn on a SHARED drawing layer is.
//
// A technology may bind one drawing layer to several via entries that differ in where they end: a semiconductor
// process draws one via mask, and a via cut there lands on whatever metal is beneath it — the top plate of a
// capacitor where there is one, the first metal elsewhere. Read as one barrel through every conductor between its
// two named ends, a via on a capacitor's top plate also reached the bottom plate under it and joined the two.
//
// The rule: where more than one entry claims the layer, a via drawn there is the entry whose two ends both have
// metal under it and whose span is the SHORTEST (fewest conductors from end to end); ties go to stackup order. A
// via under which no entry has metal at both ends is the first entry, as every via was before. A layer claimed by
// one entry is never asked, so a technology that does not share a via layer reads exactly as it did.
//
// Every consumer that joins conductors through a via applies this rule with the metal it already holds: the
// connectivity behind DRC and LVS, the planar extraction and the 3D solids.

using System;
using System.Collections.Generic;
using System.Linq;
using Clipper2Lib;

namespace CircuitRF.Design.Layout;

public static class ViaLanding
{
    /// <summary>The via entries claiming each drawing layer that more than one entry claims, in stackup order —
    /// empty when no layer is shared. <paramref name="include"/> narrows the entries considered (a planar run
    /// leaves out non-plated holes).</summary>
    public static Dictionary<LayerKey, List<StackupLayer>> SharedLayers(Technology? tech, Func<StackupLayer, bool>? include = null)
    {
        var byLayer = new Dictionary<LayerKey, List<StackupLayer>>();
        if (tech is null) return byLayer;
        foreach (var l in tech.Stackup.Layers)
        {
            if (l.Kind != StackupKind.Via || (include is not null && !include(l))) continue;
            foreach (var key in l.DrawingLayers)
            {
                if (!byLayer.TryGetValue(key, out var list)) byLayer[key] = list = [];
                if (!list.Contains(l)) list.Add(l);
            }
        }
        foreach (var key in byLayer.Where(e => e.Value.Count < 2).Select(e => e.Key).ToList()) byLayer.Remove(key);
        return byLayer;
    }

    /// <summary>The entry a via is, among <paramref name="candidates"/> (the entries sharing its layer):
    /// the shortest span whose two ends both have metal under it, where <paramref name="metalUnder"/> answers
    /// for one conductor entry; the first candidate when no span has metal at both ends.</summary>
    public static StackupLayer Choose(IReadOnlyList<StackupLayer> candidates, Technology tech, Func<StackupLayer, bool> metalUnder)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentOutOfRangeException.ThrowIfZero(candidates.Count, nameof(candidates));
        if (candidates.Count == 1) return candidates[0];

        var conductors = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).ToList();
        var asked = new Dictionary<StackupLayer, bool>(ReferenceEqualityComparer.Instance);
        bool Metal(StackupLayer c) => asked.TryGetValue(c, out bool known) ? known : asked[c] = metalUnder(c);

        StackupLayer? best = null;
        int bestSpan = int.MaxValue;
        foreach (var entry in candidates)
        {
            if (ViaSpanResolver.Resolve(entry, tech) is not { } span) continue;
            int span1 = Math.Abs(conductors.IndexOf(span.Bottom) - conductors.IndexOf(span.Top));
            if (span1 >= bestSpan || !Metal(span.Top) || !Metal(span.Bottom)) continue;
            best = entry;
            bestSpan = span1;
        }
        return best ?? candidates[0];
    }

    /// <summary>
    /// <paramref name="vias"/> with each via on a shared layer rebound by <see cref="Choose"/>, the metal under it
    /// read from <paramref name="metal"/> (each shape with the conductor entry it is drawn on). A via on a layer no
    /// other entry shares keeps its entry. Returns the list unchanged when nothing is shared.
    /// </summary>
    public static List<(TShape Shape, StackupLayer Entry)> Rebind<TShape>(
        List<(TShape Shape, StackupLayer Entry)> vias,
        IEnumerable<(LayoutShape Shape, StackupLayer Conductor)> metal,
        Technology tech,
        Func<StackupLayer, bool>? include = null) where TShape : LayoutShape
    {
        var shared = SharedLayers(tech, include);
        if (shared.Count == 0 || !vias.Any(v => shared.ContainsKey(v.Shape.Layer))) return vias;

        var conductorsWanted = shared.Values.SelectMany(l => l)
            .Select(e => ViaSpanResolver.Resolve(e, tech)).Where(s => s is not null)
            .SelectMany(s => new[] { s!.Top, s.Bottom }).ToHashSet(ReferenceEqualityComparer.Instance);
        var byConductor = new Dictionary<StackupLayer, List<(Rect64 Box, Paths64 Paths)>>(ReferenceEqualityComparer.Instance);
        foreach (var (shape, conductor) in metal)
        {
            if (!conductorsWanted.Contains(conductor)) continue;
            var paths = PathsOf(shape);
            if (paths.Count == 0) continue;
            if (!byConductor.TryGetValue(conductor, out var list)) byConductor[conductor] = list = [];
            list.Add((Clipper.GetBounds(paths), paths));
        }

        var result = new List<(TShape Shape, StackupLayer Entry)>(vias.Count);
        foreach (var (shape, entry) in vias)
        {
            if (!shared.TryGetValue(shape.Layer, out var candidates)) { result.Add((shape, entry)); continue; }
            var via = PathsOf(shape);
            var box = Clipper.GetBounds(via);
            bool MetalUnder(StackupLayer conductor) =>
                byConductor.TryGetValue(conductor, out var pieces) &&
                pieces.Any(p => p.Box.Intersects(box) && Overlaps(via, p.Paths));
            result.Add((shape, Choose(candidates, tech, MetalUnder)));
        }
        return result;
    }

    /// <summary>A shape's area as Clipper paths; a <see cref="ViaShape"/> is its barrel, a circle of its drill (or of
    /// its pad when it states no drill).</summary>
    public static Paths64 PathsOf(LayoutShape s)
    {
        if (s is not ViaShape v) return LayoutClipper.ToClipperPaths(s, 1);
        double r = Math.Max(v.DrillSize > 0 ? v.DrillSize : v.PadSize, 2) / 2.0;
        var circle = new Path64(32);
        for (int k = 0; k < 32; k++)
            circle.Add(new Point64(v.X + (long)Math.Round(r * Math.Cos(2 * Math.PI * k / 32)),
                                   v.Y + (long)Math.Round(r * Math.Sin(2 * Math.PI * k / 32))));
        return [circle];
    }

    private static bool Overlaps(Paths64 a, Paths64 b)
    {
        var meet = Clipper.Intersect(a, b, LayoutClipper.Rule);
        return meet.Count > 0 && meet.Any(p => Math.Abs(Clipper.Area(p)) > 0);
    }
}

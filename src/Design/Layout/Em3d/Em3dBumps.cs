// The solids of a layout's bumps (docs/design/flip-chip.md §3): a pillar is its outline extruded, with its cap as a second solid; a ball is a
// sphere cut flat at both ends, in facets.

using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.WBond;
using Clipper2Lib;
using Point2 = CircuitRF.Engine.Em3d.Point2;
using Point3 = CircuitRF.Engine.Em3d.Point3;

namespace CircuitRF.Design.Layout.Em3d;

/// <summary>One bump to draw, its ends as heights in the layout's 3D frame, metres.</summary>
/// <param name="BaseZ">The metal it is built on.</param>
/// <param name="PadM">The diameters of a ball where it is built and where it ends.</param>
internal sealed record BumpSolid(string Name, TechBump Type, Technology Tech, Paths64 Plan, double BaseZ, double TipZ, (double Base, double Tip) PadM);

internal static class Em3dBumps
{
    private const int Sides = 16;

    /// <summary>The solids and their materials, named so that two technologies' coppers stay two.</summary>
    public static (List<Em3dSolid> Solids, Dictionary<string, Em3dMaterial> Materials) Build(IReadOnlyList<BumpSolid> bumps, double perDbu, double tempC, int firstOrder)
    {
        var solids = new List<Em3dSolid>();
        var materials = new Dictionary<string, Em3dMaterial>(StringComparer.Ordinal);
        foreach (var b in bumps)
        {
            double up = Math.Sign(b.TipZ - b.BaseZ);
            if (up == 0) continue;
            string body = Material(b.Type.Material, b.Tech);
            if (b.Type.Shape == TechBumpShape.Ball)
            {
                var box = Clipper.GetBounds(b.Plan);
                bool upright = up > 0;
                var (lower, upper) = upright ? b.PadM : (b.PadM.Tip, b.PadM.Base);
                Add(b.Name, body, C3dFacetedSphere.Flattened(new Point3((box.left + box.right) / 2.0 * perDbu, (box.top + box.bottom) / 2.0 * perDbu, Math.Min(b.BaseZ, b.TipZ)),
                                                             lower, upper, Math.Abs(b.TipZ - b.BaseZ), Sides));
                continue;
            }
            // Squashed between the two, the cap gives first.
            double whole = Bumps.Nm(b.Type.HeightDbu) * 1e-9, capped = b.Type is { CapMaterial: not null, CapHeightDbu: > 0 and var cap } ? Math.Min(whole, Bumps.Nm(cap) * 1e-9) : 0;
            double seam = capped == 0 ? b.TipZ : b.BaseZ + up * Math.Min(whole - capped, Math.Abs(b.TipZ - b.BaseZ));
            var rings = b.Plan.Where(r => r.Count > 2).ToList();
            int pieces = rings.Count(Clipper.IsPositive), k = 0;
            foreach (var ring in rings.Where(Clipper.IsPositive))
            {
                string name = pieces == 1 ? b.Name : $"{b.Name}/{++k}";
                var outline = Outline(ring);
                List<IReadOnlyList<Point2>> holes = [.. rings.Where(r => !Clipper.IsPositive(r) && Clipper.PointInPolygon(r[0], ring) != PointInPolygonResult.IsOutside).Select(Outline)];
                Add(name, body, Extruded(b.BaseZ, seam));
                if (seam != b.TipZ) Add($"{name}/cap", Material(b.Type.CapMaterial!, b.Tech), Extruded(seam, b.TipZ));

                Em3dExtrudedPolygon Extruded(double a, double z) => new(outline, holes, Math.Min(a, z), Math.Max(a, z));
            }
        }
        return (solids, materials);

        void Add(string name, string material, Em3dPrimitive shape) => solids.Add(new Em3dSolid(name, material, Em3dRole.Conductor, shape, firstOrder + solids.Count));

        string Material(string name, Technology tech)
        {
            var values = MaterialLibraries.Find(name, tech) is { } m ? C3dElaborator.MaterialValues(m, tempC) : new Em3dMaterial(name, 1, null, 0, 1, 5.8e7);
            for (string key = name; ; key += " (" + tech.Name + ")")
                if (!materials.TryGetValue(key, out var have)) { materials[key] = values with { Name = key }; return key; }
                else if (have with { Name = "" } == values with { Name = "" }) return key;
        }

        // A drawn circle has many more sides than a mesh of it can use.
        List<Point2> Outline(Path64 ring)
        {
            if (ring.Count > Sides + 4)
            {
                var box = Clipper.GetBounds(ring);
                double cx = (box.left + box.right) / 2.0, cy = (box.top + box.bottom) / 2.0;
                var r = ring.Select(q => Math.Sqrt((q.X - cx) * (q.X - cx) + (q.Y - cy) * (q.Y - cy))).ToList();
                if (r.Max() - r.Min() < 0.02 * r.Max())
                {
                    double same = Math.Sqrt(Math.Abs(Clipper.Area(ring)) / (Sides / 2.0 * Math.Sin(2 * Math.PI / Sides)));   // the circle's own area
                    return [.. Enumerable.Range(0, Sides).Select(i => (i + 0.5) * 2 * Math.PI / Sides).Select(a => new Point2((cx + same * Math.Cos(a)) * perDbu, (cy + same * Math.Sin(a)) * perDbu))];
                }
            }
            return [.. ring.Select(q => new Point2(q.X * perDbu, q.Y * perDbu))];
        }
    }
}

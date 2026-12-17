// A package's body, leads and pad as solids, from its one row of dimensions (PackageBody).
//
// The solids overlap on purpose: a lead runs through the mold. The order they are listed in is who wins the shared volume, the
// later one: what fills (mold, frame, lid, then the air inside) before what conducts.

using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Layout.Em3d;

/// <summary>One solid of a package, metres.</summary>
/// <param name="Name"><c>body</c>, <c>frame</c>, <c>lid</c>, <c>window</c> (the opening through a ceramic frame), <c>cavity</c> (the air
/// under its lid), or the pin it is.</param>
public sealed record PackageSolid(string Name, string Material, Em3dRole Role, Em3dPrimitive Primitive, IReadOnlyList<string> Faces)
{
    public bool IsMetal => Role == Em3dRole.Conductor;
}

public static class PackageSolids
{
    /// <summary>The technology the materials below are registered under: a package brings its own, so one can be drawn in a design whose
    /// technology has no mold compound.</summary>
    public const string MaterialSource = "circuitRF packages";

    private const string Mold = "Mould compound (generic)", Copper = "Copper", Flange = "Copper-tungsten (85W-15Cu)",
                         Alumina = "Alumina 96%", Air = "Air";

    private static readonly Lazy<Technology> _materials = new(() =>
    {
        var tech = new Technology { Name = MaterialSource };
        string[] used = [Mold, Copper, Flange, Alumina];
        tech.Materials.AddRange(MaterialLibraries.LoadGeneric().Where(m => used.Contains(m.Name)));
        tech.Materials.Add(new TechMaterial { Name = Air, Epsr = 1 });
        return tech;
    });

    /// <summary>The materials a package is made of, with the shipped generic library's values.</summary>
    public static Technology Materials => _materials.Value;

    /// <summary>The solids of <paramref name="type"/> in the package's own frame: z = 0 at its underside, pin 1 as its land pattern has
    /// it. Null for a name that is no package.</summary>
    public static IReadOnlyList<PackageSolid>? Of(string type) => PackageBodies.Find(type) is { } b ? Of(b) : null;

    public static IReadOnlyList<PackageSolid> Of(PackageBody b)
    {
        var list = new List<PackageSolid>(b.Leads.Count + 5);
        if (b.Family == PackageFamily.Ceramic)
        {
            decimal z1 = b.SlugTMm, z2 = b.LeadZMm;
            Box("frame", Alumina, Em3dRole.Dielectric, (b.BodyXMm, b.BodyYMm), z1, z2);
            Box("lid", Alumina, Em3dRole.Dielectric, (b.BodyXMm, b.BodyYMm), z2, b.HeightMm);
            Box("window", Air, Em3dRole.Air, b.WindowMm, z1, z2);
            Box("cavity", Air, Em3dRole.Air, b.CavityMm, z2, b.HeightMm - b.LidTMm);
            Plate("S", Flange, Slotted(b.Pad!, b.Slot, b.SlugXMm / 2), 0m, z1);
        }
        else
        {
            var ring = PackageBodies.Rect(b.BodyXMm, b.BodyYMm);
            if (b.Slot is null) Box("body", Mold, Em3dRole.Dielectric, (b.BodyXMm, b.BodyYMm), b.StandoffMm, b.HeightMm);
            else list.Add(Extruded("body", Mold, Em3dRole.Dielectric, Slotted(ring, b.Slot, b.BodyXMm / 2), b.StandoffMm, b.HeightMm));
            if (b.Pad is { } pad) Plate(b.PadName!, Copper, pad, 0m, b.PadTopMm);
        }
        foreach (var l in b.Leads)
            if (b.FootMm > 0) list.Add(FormedLead(b, l));
            else Plate(l.Name, Copper, l.Plan, b.LeadZMm, b.LeadZMm + b.LeadTMm);
        return list;

        void Box(string name, string material, Em3dRole role, (decimal X, decimal Y) size, decimal z0, decimal z1)
            => list.Add(new(name, material, role, new Em3dBox(P(-size.X / 2, -size.Y / 2, z0), P(size.X / 2, size.Y / 2, z1)), Em3dTessellation.BoxFaces));
        void Plate(string name, string material, IReadOnlyList<(decimal X, decimal Y)> ring, decimal z0, decimal z1)
            => list.Add(Extruded(name, material, Em3dRole.Conductor, ring, z0, z1));
    }

    /// <summary>A lead that leaves the body at its height, comes down and ends in a foot on the board: its side view, extruded across its
    /// width.</summary>
    private static PackageSolid FormedLead(PackageBody b, PackageLeadBody l)
    {
        bool alongX = l.Side is SmtSide.Left or SmtSide.Right;
        int sign = l.Side is SmtSide.Left or SmtSide.Bottom ? -1 : 1;
        decimal half = (alongX ? b.BodyXMm : b.BodyYMm) / 2, inner = half - b.LeadInMm, bend = half + b.BendMm,
                end = b.SpanMm / 2, foot = end - b.FootMm, t = b.LeadTMm, z = b.LeadZMm;
        (decimal U, decimal V)[] side = [(inner, z), (bend, z), (foot, 0m), (end, 0m), (end, t), (foot + t, t), (bend + t, z + t), (inner, z + t)];
        var prism = C3dLowering.Prism(alongX ? C3dPlane.XZ : C3dPlane.YZ, [.. side.Select(q => new Point2(M(sign * q.U), M(q.V)))], [],
                                      M(l.CentreMm - l.WidthMm / 2), M(l.CentreMm + l.WidthMm / 2), default, []);
        return new(l.Name, Copper, Em3dRole.Conductor, prism, []);
    }

    private static PackageSolid Extruded(string name, string material, Em3dRole role, IReadOnlyList<(decimal X, decimal Y)> ring, decimal z0, decimal z1)
        => ring.Count == 4 && ring[0].Y == ring[1].Y && ring[1].X == ring[2].X && ring[2].Y == ring[3].Y && ring[3].X == ring[0].X
            ? new(name, material, role, new Em3dBox(P(ring.Min(q => q.X), ring.Min(q => q.Y), z0), P(ring.Max(q => q.X), ring.Max(q => q.Y), z1)),
                  Em3dTessellation.BoxFaces)
            : new(name, material, role, new Em3dExtrudedPolygon([.. ring.Select(q => new Point2(M(q.X), M(q.Y)))], [], M(z0), M(z1)),
                  ["bottom", "top", .. Enumerable.Range(0, ring.Count).Select(k => $"side{k}")]);

    /// <summary>A rectangle <paramref name="half"/> long each way with a bolt slot let into each end.</summary>
    private static IReadOnlyList<(decimal X, decimal Y)> Slotted(IReadOnlyList<(decimal X, decimal Y)> ring, PackageSlot? slot, decimal half)
    {
        if (slot is not { } s) return ring;
        decimal y = ring.Max(q => q.Y), open = s.OpenMm / 2;
        // Up the right-hand end, in along the slot's lower side, round the hole from below to above, and out again.
        double from = Math.Asin(Math.Min(1.0, (double)(open / s.RadiusMm)));
        const int steps = 16;
        var right = new List<(decimal X, decimal Y)> { (half, -y), (half, -open) };
        for (int k = 0; k <= steps; k++)
        {
            double a = -from - (2 * Math.PI - 2 * from) * k / steps;
            right.Add((s.XMm + Math.Round(s.RadiusMm * (decimal)Math.Cos(a), 6), Math.Round(s.RadiusMm * (decimal)Math.Sin(a), 6)));
        }
        right.Add((half, open));
        right.Add((half, y));
        return [.. right, .. right.Select(q => (-q.X, -q.Y))];
    }

    private static double M(decimal mm) => (double)(mm / 1000m);
    private static Point3 P(decimal x, decimal y, decimal z) => new(M(x), M(y), M(z));
}

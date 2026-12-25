// The bumps, pillars and balls of a technology (docs/design/flip-chip.md §3): what stands between a part mounted face down, or a package on
// balls, and what it is mounted on. A list of its own and no stackup row: a row is a band across the whole plane, and a via row joins two
// conductors of one technology, while a bump ends on metal of another.

namespace CircuitRF.Design.Layout;

public enum TechBumpShape
{
    /// <summary>Straight sides, any outline.</summary>
    Pillar,
    /// <summary>A sphere flattened at both ends.</summary>
    Ball,
}

/// <summary>One type of bump. Every length is in the units of a stackup thickness.</summary>
public sealed class TechBump
{
    public string Name { get; set; } = "";
    public TechBumpShape Shape { get; set; }

    /// <summary>The drawing layer whose shapes are bumps of this type, each the bump's size in plan.</summary>
    public LayerKey Layer { get; set; }

    /// <summary>The conductor it is built on, a stackup entry's <see cref="StackupLayer.Name"/>.</summary>
    public string On { get; set; } = "";

    /// <summary>The size a new one is drawn at.</summary>
    public long DiameterDbu { get; set; }

    /// <summary>Metal to metal when mounted, its cap included. A ball with a <see cref="BallDiameterDbu"/> works its own out.</summary>
    public long HeightDbu { get; set; }

    public string Material { get; set; } = "";

    /// <summary>A pillar's solder tip; part of <see cref="HeightDbu"/>.</summary>
    public string? CapMaterial { get; set; }
    public long? CapHeightDbu { get; set; }

    /// <summary>A ball's size before reflow. Its height is then that of the same solder between its two pads.</summary>
    public long? BallDiameterDbu { get; set; }

    /// <summary>The diameter of the land drawn for it, and of the mask opening over that.</summary>
    public long? LandDbu { get; set; }

    /// <summary>Amps in one bump, above which a DC run warns.</summary>
    public double? MaxCurrent { get; set; }

    /// <summary>Whether it or its cap is of a material.</summary>
    public bool Uses(string material)
        => string.Equals(Material, material, StringComparison.OrdinalIgnoreCase) || string.Equals(CapMaterial, material, StringComparison.OrdinalIgnoreCase);

    public void RenameMaterial(string from, string to)
    {
        if (string.Equals(Material, from, StringComparison.OrdinalIgnoreCase)) Material = to;
        if (string.Equals(CapMaterial, from, StringComparison.OrdinalIgnoreCase)) CapMaterial = to;
    }

    public TechBump Clone() => (TechBump)MemberwiseClone();
}

/// <summary>The bump types offered in any technology, rounded and generic, and how one is put into a technology that lacks it.</summary>
public static class BumpTypes
{
    private const string Solder = "Solder (generic lead-free)";

    /// <summary>What a part that names no type is, in a technology with none.</summary>
    public const string Usual = "Cu pillar 75";

    /// <summary>The same for a package's balls.</summary>
    public const string UsualBall = "Package ball 300";

    public static IReadOnlyList<TechBump> BuiltIn { get; } =
    [
        Pillar("Cu micro-pillar 25", 25, 30, 10, 30),
        Pillar(Usual, 75, 60, 20, 90),
        new() { Name = "Solder bump 100", Shape = TechBumpShape.Ball, DiameterDbu = Um(100), HeightDbu = Um(70), Material = Solder, LandDbu = Um(100) },
        new() { Name = "Gold stud 75", DiameterDbu = Um(75), HeightDbu = Um(40), Material = "Gold", LandDbu = Um(100) },
        new() { Name = UsualBall, Shape = TechBumpShape.Ball, DiameterDbu = Um(300), HeightDbu = Um(220), Material = Solder, LandDbu = Um(300) },
    ];

    private static TechBump Pillar(string name, int diameter, int height, int cap, int land)
        => new() { Name = name, DiameterDbu = Um(diameter), HeightDbu = Um(height), Material = "Copper", CapMaterial = Solder, CapHeightDbu = Um(cap), LandDbu = Um(land) };

    private static long Um(int um) => um * (long)LayoutUnits.DefaultDbuPerMicron;

    public static TechBump? Find(Technology tech, string? name) => tech.Bumps.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The types a technology offers: its own, then each built-in one it does not have.</summary>
    public static IReadOnlyList<TechBump> Offered(Technology tech) => [.. tech.Bumps, .. BuiltIn.Where(b => Find(tech, b.Name) is null)];

    /// <summary>The type called <paramref name="name"/> in <paramref name="tech"/>, a built-in one copied in when it lacks it, with its materials
    /// and a drawing layer of its own. Null for a name nothing has, or a technology with no metal to build on.</summary>
    /// <param name="side">The face it is built on: a die's top metal, or the back of an interposer or package.</param>
    /// <param name="metal">The conductor it is built on, for a cell whose pads are not on the outermost one.</param>
    public static TechBump? Install(Technology tech, string name, PlacementSide side = PlacementSide.Top, StackupLayer? metal = null)
    {
        if (Find(tech, name) is { } have) return have;
        if (BuiltIn.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } type || (metal ?? OuterConductor(tech, side)) is not { } on) return null;
        var made = type.Clone();
        made.On = on.Name;
        foreach (string? material in new[] { made.Material, made.CapMaterial })
            if (material is not null && tech.FindMaterial(material) is null && MaterialLibraries.LoadGeneric().FirstOrDefault(m => m.Name == material) is { } known)
                tech.Materials.Add(known);
        made.Layer = LayerFor(tech, made);
        tech.Bumps.Add(made);
        return made;
    }

    /// <summary>The conductor a type is built on.</summary>
    public static StackupLayer? ConductorOf(Technology tech, TechBump type) => tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.Name == type.On);

    /// <summary>The outermost drawn conductor of a side.</summary>
    public static StackupLayer? OuterConductor(Technology tech, PlacementSide side)
    {
        var metal = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Count > 0);
        return side == PlacementSide.Bottom ? metal.LastOrDefault() : metal.FirstOrDefault();
    }

    // A layer the technology already has for bumps and nothing uses, else a new one.
    private static LayerKey LayerFor(Technology tech, TechBump type)
    {
        var used = tech.Bumps.Select(b => b.Layer).Concat(tech.Stackup.Layers.SelectMany(l => l.DrawingLayers)).ToHashSet();
        if (tech.Layers.FirstOrDefault(l => !used.Contains(l.Key) && (l.Name.Contains("bump", StringComparison.OrdinalIgnoreCase)
                || l.Name.Contains("pillar", StringComparison.OrdinalIgnoreCase))) is { } free) return free.Key;
        int number = tech.Layers.Select(l => l.Key.Layer).DefaultIfEmpty(0).Max() + 1;
        var made = new LayerDef
        {
            Key = new LayerKey(number, 0), Name = type.Name, Purpose = "bump", ZOrder = tech.Layers.Select(l => l.ZOrder).DefaultIfEmpty(0).Max() + 1,
            Color = type.Material == Solder ? new Theming.Rgba(150, 156, 164, 255) : type.Material == "Gold" ? new Theming.Rgba(224, 176, 48, 255) : new Theming.Rgba(200, 96, 40, 255),
            FillOpacity = 0.6,
        };
        tech.Layers.Add(made);
        return made.Key;
    }
}

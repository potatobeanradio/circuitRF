using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Ui.Layout;

/// <summary>A cell the bumps can be drawn in.</summary>
/// <param name="Name">As the dialog lists it.</param>
/// <param name="Tech">Its technology, whose bump types are offered.</param>
/// <param name="Refusal">Why it cannot be changed, or null.</param>
public sealed record BumpHome(string Name, Technology Tech, string? Refusal);

/// <summary>What Add Bumps… would draw: a type, a cell to draw it in, and the die's pads.</summary>
public sealed class AddBumpsPlan
{
    private readonly LayoutView _die;
    private readonly string _clay;
    private readonly PlacementSide _facing;

    /// <summary>The die's own cell first, then the layout it is placed in when there is one.</summary>
    public IReadOnlyList<BumpHome> Homes { get; }

    /// <summary>The conductors its pads can be on, from the top down.</summary>
    public IReadOnlyList<StackupLayer> Metals { get; }

    /// <param name="facing">The side of the cell that faces what it is mounted on.</param>
    public AddBumpsPlan(LayoutView die, string clay, IReadOnlyList<BumpHome> homes, PlacementSide facing = PlacementSide.Top)
    {
        (_die, _clay, Homes, _facing) = (die, clay, homes, facing);
        Metals = BumpPlacer.MetalsOf(die, clay, homes[0].Tech);
    }

    /// <summary>The one offered first: the outermost on the side that faces what is under it.</summary>
    public StackupLayer? Metal => _facing == PlacementSide.Bottom ? Metals.LastOrDefault() : Metals.FirstOrDefault();

    /// <summary>The type offered first: the technology's own on that metal, else the usual one for a die or a package.</summary>
    public string FirstType(BumpHome home)
        => (ReferenceEquals(home, Homes[0]) ? home.Tech.Bumps.FirstOrDefault(b => b.On == Metal?.Name) : home.Tech.Bumps.FirstOrDefault())?.Name
           ?? (_facing == PlacementSide.Bottom ? BumpTypes.UsualBall : BumpTypes.Usual);

    public IReadOnlyList<TechBump> Types(BumpHome home) => BumpTypes.Offered(home.Tech);

    /// <summary>Whether a type already says which conductor it is built on.</summary>
    public bool Settled(BumpHome home, TechBump type) => ReferenceEquals(home, Homes[0]) && BumpTypes.Find(home.Tech, type.Name) is not null;

    /// <summary>The conductor of the die's a type built in <paramref name="home"/> sits on; <paramref name="chosen"/> where that is open.</summary>
    public StackupLayer? MetalFor(BumpHome home, TechBump type, StackupLayer? chosen = null)
        => Settled(home, type) ? BumpTypes.ConductorOf(home.Tech, BumpTypes.Find(home.Tech, type.Name)!) : chosen ?? Metal;

    public IReadOnlyList<BumpPlacer.Pad> Pads(BumpHome home, TechBump type, StackupLayer? chosen = null)
        => BumpPlacer.PadsOf(_die, _clay, Homes[0].Tech, MetalFor(home, type, chosen), type.DiameterDbu);

    /// <summary>What the dialog says under the choice.</summary>
    public static string Summary(IReadOnlyList<BumpPlacer.Pad> pads)
    {
        int fit = pads.Count(p => p.Fits);
        var small = pads.Where(p => !p.Fits).Select(p => p.Name).ToList();
        string named = small.Count > 6 ? $"{string.Join(", ", small.Take(6))} and {small.Count - 6} more" : string.Join(", ", small);
        return pads.Count == 0 ? "No pads without a bump. A pad is a pin, a bond pad or an opening in the passivation." : (fit == 1 ? "1 bump." : $"{fit} bumps.") + (small.Count > 0 ? $" Too small: {(small.Count == 1 ? "pad" : "pads")} {named}." : "");
    }
}

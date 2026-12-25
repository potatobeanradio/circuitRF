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
    private readonly StackupLayer? _metal;

    /// <summary>The die's own cell first, then the layout it is placed in when there is one.</summary>
    public IReadOnlyList<BumpHome> Homes { get; }

    public AddBumpsPlan(LayoutView die, string clay, IReadOnlyList<BumpHome> homes)
    {
        (_die, _clay, Homes) = (die, clay, homes);
        _metal = BumpPlacer.MetalOf(die, clay, homes[0].Tech);
    }

    public IReadOnlyList<TechBump> Types(BumpHome home) => BumpTypes.Offered(home.Tech);

    /// <summary>The conductor of the die's a type built in <paramref name="home"/> sits on.</summary>
    public StackupLayer? MetalFor(BumpHome home, TechBump type)
        => ReferenceEquals(home, Homes[0]) && BumpTypes.Find(home.Tech, type.Name) is { } own ? BumpTypes.ConductorOf(home.Tech, own) : _metal;

    public IReadOnlyList<BumpPlacer.Pad> Pads(BumpHome home, TechBump type)
        => BumpPlacer.PadsOf(_die, _clay, Homes[0].Tech, MetalFor(home, type), type.DiameterDbu);

    /// <summary>What the dialog says under the choice.</summary>
    public static string Summary(IReadOnlyList<BumpPlacer.Pad> pads)
    {
        int fit = pads.Count(p => p.Fits);
        var small = pads.Where(p => !p.Fits).Select(p => p.Name).ToList();
        string named = small.Count > 6 ? $"{string.Join(", ", small.Take(6))} and {small.Count - 6} more" : string.Join(", ", small);
        return pads.Count == 0 ? "No pads found. A pad is a pin, a bond pad or an opening in the passivation." : (fit == 1 ? "1 bump." : $"{fit} bumps.") + (small.Count > 0 ? $" Too small: {(small.Count == 1 ? "pad" : "pads")} {named}." : "");
    }
}

using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Ui.Layout;

/// <summary>A cell the bumps can be drawn in.</summary>
/// <param name="Name">As the dialog lists it.</param>
/// <param name="Tech">Its technology, whose bump types are offered.</param>
/// <param name="Refusal">Why it cannot be changed, or null.</param>
/// <param name="Surface">In the layout under a part, the conductor the part stands on: a type built on any other is not offered.</param>
public sealed record BumpHome(string Name, Technology Tech, string? Refusal, string? Surface = null);

/// <summary>What Add Bumps… would draw: a type, a cell to draw it in, and the die's pads.</summary>
public sealed class AddBumpsPlan
{
    private readonly LayoutView _die;
    private readonly string _clay;
    private readonly PlacementSide _facing;
    private readonly Func<BumpPlacer.Pad, bool>? _bumpedUnder;

    /// <summary>The die's own cell first, then the layout it is placed in when there is one.</summary>
    public IReadOnlyList<BumpHome> Homes { get; }

    /// <summary>The conductors its pads can be on, from the top down.</summary>
    public IReadOnlyList<StackupLayer> Metals { get; }

    /// <param name="facing">The side of the cell that faces what it is mounted on.</param>
    /// <param name="bumpedUnder">Whether a pad's bump is drawn in the layout under the part; its own cell does not show that one.</param>
    public AddBumpsPlan(LayoutView die, string clay, IReadOnlyList<BumpHome> homes, PlacementSide facing = PlacementSide.Top,
                        Func<BumpPlacer.Pad, bool>? bumpedUnder = null)
    {
        (_die, _clay, Homes, _facing, _bumpedUnder) = (die, clay, homes, facing, bumpedUnder);
        Metals = BumpPlacer.MetalsOf(die, clay, homes[0].Tech);
    }

    /// <summary>The one offered first: the outermost on the side that faces what is under it.</summary>
    public StackupLayer? Metal => _facing == PlacementSide.Bottom ? Metals.LastOrDefault() : Metals.FirstOrDefault();

    /// <summary>The type offered first: the technology's own on that metal, else the usual one for a die or a package.</summary>
    public string FirstType(BumpHome home)
        => (ReferenceEquals(home, Homes[0]) ? home.Tech.Bumps.FirstOrDefault(b => b.On == Metal?.Name) : Types(home).FirstOrDefault(home.Tech.Bumps.Contains))?.Name
           ?? (_facing == PlacementSide.Bottom ? BumpTypes.UsualBall : BumpTypes.Usual);

    public IReadOnlyList<TechBump> Types(BumpHome home) => [.. BumpTypes.Offered(home.Tech).Where(t => home.Surface is null || t.On.Length == 0 || t.On == home.Surface)];

    /// <summary>Whether a type already says which conductor it is built on.</summary>
    public bool Settled(BumpHome home, TechBump type) => ReferenceEquals(home, Homes[0]) && BumpTypes.Find(home.Tech, type.Name) is not null;

    /// <summary>The conductor of the die's a type built in <paramref name="home"/> sits on; <paramref name="chosen"/> where that is open.</summary>
    public StackupLayer? MetalFor(BumpHome home, TechBump type, StackupLayer? chosen = null)
        => Settled(home, type) ? BumpTypes.ConductorOf(home.Tech, BumpTypes.Find(home.Tech, type.Name)!) : chosen ?? Metal;

    public IReadOnlyList<BumpPlacer.Pad> Pads(BumpHome home, TechBump type, StackupLayer? chosen = null)
        => [.. All(home, type, chosen).Where(p => _bumpedUnder?.Invoke(p) != true)];

    private IReadOnlyList<BumpPlacer.Pad> All(BumpHome home, TechBump type, StackupLayer? chosen)
        => BumpPlacer.PadsOf(_die, _clay, Homes[0].Tech, MetalFor(home, type, chosen), type.DiameterDbu);

    /// <summary>What the dialog says under the choice.</summary>
    public string Says(BumpHome home, TechBump type, StackupLayer? chosen, IReadOnlyList<BumpPlacer.Pad> pads)
    {
        if (pads.Count > 0) return Summary(pads);
        var metal = MetalFor(home, type, chosen)?.Name;
        bool has = Homes[0].Tech.Bumps.Any(b => b.On == metal && _die.Shapes.Any(s => s.Layer == b.Layer)) || All(home, type, chosen).Count > 0;
        return has ? "Every pad has a bump." : "No pads found. A pad is metal with an opening in the passivation, or metal with a pin on it.";
    }

    /// <summary>What was drawn, or would be.</summary>
    public static string Summary(IReadOnlyList<BumpPlacer.Pad> pads)
    {
        int fit = pads.Count(p => p.Fits);
        var small = pads.Where(p => !p.Fits).Select(p => p.Name).ToList();
        return (fit == 1 ? "1 bump." : $"{fit} bumps.") + (small.Count > 0 ? $" Too small: {(small.Count == 1 ? "pad" : "pads")} {Named(small)}." : "")
             + string.Concat(pads.Where(p => p is { Fits: true, Coat: not null }).GroupBy(p => p.Coat).Select(g => $" No opening in {g.Key}: {Named([.. g.Select(p => p.Name)])}."));

        static string Named(List<string> names) => names.Count > 6 ? $"{string.Join(", ", names.Take(6))} and {names.Count - 6} more" : string.Join(", ", names);
    }
}

// Where to cut a die on a laminate, and what the cut's pieces are called: along its wires and across them, each through the vias that stand under it. The
// solids are the 3D view's; this is read from the artwork, the technology's stackup and the layout's own bond wires.
using CircuitRF.Design.Layout.Drc;
using CircuitRF.WBond;

namespace CircuitRF.Design.Layout.Drawings;

/// <summary>One level of the stackup and where it stands under the top of the first metal, mm. <paramref name="Copper"/> is a via level's own; empty for the others.</summary>
public sealed record SectionLevel(string Name, StackupKind Kind, double Top, double Bottom, IReadOnlyList<(double X, double Y)[]> Copper);

/// <summary>One bond wire: the group it is in, and its points, mm, z over the top of the first metal.</summary>
public sealed record SectionWire(string Group, double DiameterMm, IReadOnlyList<(double X, double Y, double Z)> Points, bool AsLowAsPossible);

/// <param name="Thick">The die's top over the first metal, mm.</param>
/// <param name="Levels">From the top down, the vias after what they go through.</param>
/// <param name="AlongX">The wires leave the die along x.</param>
/// <param name="Origin">The layout's own coordinates of the corner every place is counted from, mm.</param>
public sealed record DieSection(string Ref, MmBox Die, double Thick, bool AlongX, IReadOnlyList<SectionLevel> Levels, IReadOnlyList<SectionWire> Wires, SheetUnit Unit, (double X, double Y) Origin)
{
    /// <summary>The vias of a level that stand under the die.</summary>
    public IReadOnlyList<MmBox> Under(SectionLevel level) => level.Kind != StackupKind.Via ? [] :
        [.. level.Copper.Select(r => r.Aggregate(MmBox.Empty, (b, p) => b.With(p.X, p.Y))).Where(b => Die.Has(b.Cx, b.Cy)).OrderBy(b => AlongX ? b.Cx : b.Cy).ThenBy(b => AlongX ? b.Cy : b.Cx)];

    /// <summary>Where a cut runs, on the board's axes: along the wires, in the straight wire nearest to the die's middle that has vias under it; otherwise through the
    /// row of vias nearest to the middle.</summary>
    public double At(bool alongX)
    {
        double middle = alongX ? Die.Cy : Die.Cx;
        double Off(double v) => Math.Abs(v - middle);
        var vias = Levels.SelectMany(Under).Select(b => alongX ? (From: b.Y0, To: b.Y1) : (From: b.X0, To: b.X1)).ToList();
        double[] straight = alongX != AlongX ? [] : [.. Wires.Select(w => w.Points.Select(p => alongX ? p.Y : p.X).ToArray()).Where(v => v.Max() - v.Min() < 1e-3 && vias.Any(b => v[0] > b.From && v[0] < b.To)).Select(v => v[0])];
        return (straight.Length > 0 ? straight : vias.Select(b => (b.From + b.To) / 2).DefaultIfEmpty(middle)).MinBy(Off);
    }

    /// <summary>The section of die <paramref name="part"/>, or why there is none.</summary>
    public static (DieSection? Section, string? Refusal) Of(LayoutView view, string clayPath, Technology tech, BoardPlan plan, string? part)
    {
        if (PlacedWires.Read(WBondCell.FindFor(clayPath)) is not { } design) return (null, "the layout has no bond wires of its own, so it has no die on wires to cut through.");
        var (ox, oy) = plan.Origin;
        var heights = WBondLayerHeights.Resolve(tech);
        if (!heights.Resolved || tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor)?.DrawingLayers is not { Count: > 0 } first) return (null, "the technology's stackup does not say how high its metals are.");
        double top = heights.ZNmOf(first[0]) * 1e-6;
        List<SectionWire> wires = [.. design.Arrays.SelectMany(a => a.Wires.Where(w => w.Points.Count > 1).Select(w =>
            new SectionWire(a.Name, w.DiameterNm * 1e-6, [.. w.Points.Select(p => (p.X * 1e-6 - ox, p.Y * 1e-6 - oy, p.Z * 1e-6 - top))], a.AsLowAsPossible)))];
        // a die is a part that wires stand on, higher than the metal
        IEnumerable<(double X, double Y, double Z)> Feet(MmBox b) => wires.SelectMany(w => new[] { w.Points[0], w.Points[^1] }).Where(p => p.Z > 0.01 && b.Has(p.X, p.Y));
        var dies = plan.Placed.Where(p => Feet(p.Value).Any()).OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        if (dies.Count == 0) return (null, "no wire of the layout stands on a die.");
        if (part is null && dies.Count > 1 || part is not null && dies.All(d => d.Key != part)) return (null, $"--part names the die: {string.Join(", ", dies.Select(d => d.Key))}.");
        var (name, box) = part is null ? dies[0] : dies.First(d => d.Key == part);
        List<SectionWire> own = [.. wires.Where(w => new[] { w.Points[0], w.Points[^1] }.Any(p => p.Z > 0.01 && box.Has(p.X, p.Y)))];
        bool alongX = own.Sum(w => Math.Abs(w.Points[^1].X - w.Points[0].X)) >= own.Sum(w => Math.Abs(w.Points[^1].Y - w.Points[0].Y));

        // a stackup's thickness is in the default resolution, whatever the layout's own is
        double mm = 1.0 / (1000.0 * LayoutUnits.DefaultDbuPerMicron), z = 0;
        var copper = MetalDensity.Of(view, clayPath, tech, plan).ToDictionary(m => m.Name, m => m.Copper);
        var levels = new List<SectionLevel>();
        foreach (var l in tech.Stackup.Layers.Where(l => l.Kind != StackupKind.Via))
        {
            levels.Add(new(l.Name, l.Kind, z, z - l.ThicknessDbu * mm, []));
            z -= l.ThicknessDbu * mm;
        }
        foreach (var v in tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Via))
            if (copper.TryGetValue(v.Name, out var made) && levels.FirstOrDefault(l => l.Name == v.SpanFromLayer) is { } from && levels.FirstOrDefault(l => l.Name == v.SpanToLayer) is { } to)
                levels.Add(new(v.Name, StackupKind.Via, Math.Max(from.Bottom, to.Bottom), Math.Min(from.Top, to.Top), made));
        return (new(name, box, Feet(box).Min(p => p.Z), alongX, levels, own, plan.Unit, plan.Origin), null);
    }
}

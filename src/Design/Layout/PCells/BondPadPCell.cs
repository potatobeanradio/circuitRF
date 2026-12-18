namespace CircuitRF.Design.Layout.PCells;

/// <summary>
/// BONDPAD artwork: a <c>L</c> × <c>W</c> rectangle of metal centred on the origin, where its one pin is — the point a
/// bond wire lands on — and, with <c>Opening = Yes</c>, the hole in the covers over it.
///
/// <para><b>The opening is drawn on whatever layer the technology opens each cover with.</b> Every dielectric above the
/// pad's conductor that names an <see cref="StackupLayer.OpenWithLayer"/> gets the opening drawn on that layer,
/// <c>Inset</c> inside the pad's edge, so the cover keeps the rim and the rest of the pad is bare. A cover above the pad
/// with no such layer cannot be opened by any drawing, and the generator says so rather than drawing nothing in silence:
/// a wire bonded there would land under it.</para>
///
/// <para><c>StackTo</c> names a conductor below to draw the pad on too, joined to the pad over its whole area by the
/// technology's via between the two, as a die's bond pad is built.</para>
/// </summary>
public static class BondPadPCell
{
    public const string GeneratorId = "BONDPAD";

    public const string OpeningYes = "Yes";
    public const string OpeningNo  = "No";

    /// <summary>The rows that are artwork alone: the model reads W, L and the substrate, never these.</summary>
    public static readonly IReadOnlySet<string> ArtworkParams =
        new HashSet<string>(["Opening", "Inset", "StackTo"], StringComparer.Ordinal);

    /// <summary>The pad in the cell's own coordinates, DBU: what the generator draws, and what a wire end bonded to it is
    /// measured against.</summary>
    /// <param name="Pad">The metal.</param>
    /// <param name="Opening">The opening, or null when none is drawn.</param>
    /// <param name="OpeningLayers">The layers the opening is drawn on, one per cover the technology can open.</param>
    public sealed record Geometry(Bbox Pad, Bbox? Opening, IReadOnlyList<LayerKey> OpeningLayers, IReadOnlyList<string> Notes);

    public static Geometry Resolve(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology,
                                   PCellLayerSelection layerSelection, int dbuPerMicron = LayoutUnits.DefaultDbuPerMicron)
    {
        long Dbu(string name, double fallback) => PCellUnits.MetresToDbu(Math.Max(0, parameters.Real(name, fallback)), dbuPerMicron);
        long w = Dbu("W", 100e-6), l = Dbu("L", 100e-6), inset = Dbu("Inset", 5e-6);
        var pad = new Bbox(-l / 2, -w / 2, l - l / 2, w - w / 2);
        var notes = new List<string>();

        bool wanted = !string.Equals(parameters.Text("Opening", OpeningYes).Trim(), OpeningNo, StringComparison.OrdinalIgnoreCase);
        if (!wanted) return new Geometry(pad, null, [], notes);

        var (layers, unopened) = Covers(technology, layerSelection);
        foreach (var name in unopened)
            notes.Add($"{name} covers the pad and the technology names no layer that opens it, so a wire bonded here lands "
                    + $"under it: set {name}'s Opened by layer in the technology.");
        if (layers.Count == 0) return new Geometry(pad, null, [], notes);

        if (2 * inset >= Math.Min(w, l))
        {
            notes.Add("Inset is half the pad or more, so there is no opening: make Inset smaller.");
            return new Geometry(pad, null, layers, notes);
        }
        var opening = new Bbox(pad.MinX + inset, pad.MinY + inset, pad.MaxX - inset, pad.MaxY - inset);
        return new Geometry(pad, opening, layers, notes);
    }

    /// <summary>
    /// The covers over the pad's conductor: the drawing layers that open them, and the names of those no layer opens.
    /// A cover is a dielectric above the conductor (the stackup is top to bottom) with a permittivity above air's and no
    /// <see cref="StackupLayer.PresentWithLayer"/> tie, which would make it a film under some other artwork.
    /// </summary>
    public static (IReadOnlyList<LayerKey> Opening, IReadOnlyList<string> Unopened) Covers(
        Technology? technology, PCellLayerSelection layerSelection)
    {
        if (technology is null) return ([], []);
        var signalKey = SubstrateResolver.ResolveSignalLayerKey(technology, layerSelection, out _);
        var stack = technology.Stackup.Layers;
        int at = stack.FindIndex(s => s.Kind == StackupKind.Conductor && s.DrawingLayers.Contains(signalKey));
        if (at < 0) return ([], []);

        var keys = new List<LayerKey>();
        var unopened = new List<string>();
        foreach (var s in stack.Take(at))
        {
            if (s.Kind != StackupKind.Dielectric || s.Epsr <= 1.0 || s.PresentWithLayer is { Length: > 0 }) continue;
            if (s.OpenWithLayer is { Length: > 0 } mask
                && technology.Layers.FirstOrDefault(d => string.Equals(d.Name, mask, StringComparison.Ordinal)) is { } drawing)
            {
                if (!keys.Contains(drawing.Key)) keys.Add(drawing.Key);
            }
            else unopened.Add(s.Name);
        }
        return (keys, unopened);
    }

    public static PCellResult Generate(
        IReadOnlyDictionary<string, PCellValue> parameters,
        Technology? technology,
        PCellLayerSelection layerSelection)
    {
        var g = Resolve(parameters, technology, layerSelection);
        var signalLayer = SubstrateResolver.ResolveSignalLayerKey(technology, layerSelection, out var warnings);
        var notes = new List<string>(warnings);
        notes.AddRange(g.Notes);

        static RectShape Rect(LayerKey layer, Bbox b) => new() { Layer = layer, X1 = b.MinX, Y1 = b.MinY, X2 = b.MaxX, Y2 = b.MaxY };
        var shapes = new List<LayoutShape> { Rect(signalLayer, g.Pad) };
        if (g.Opening is { } open) shapes.AddRange(g.OpeningLayers.Select(k => Rect(k, open)));

        // Stacked: the same pad on the conductor below, joined by the technology's via over the whole pad.
        if (parameters.Text("StackTo").Trim() is { Length: > 0 } stackTo && technology is not null)
        {
            var below = technology.Stackup.Layers.FirstOrDefault(s => s.Kind == StackupKind.Conductor
                                                                     && string.Equals(s.Name, stackTo, StringComparison.OrdinalIgnoreCase));
            string? padConductor = technology.Stackup.Layers
                .FirstOrDefault(s => s.Kind == StackupKind.Conductor && s.DrawingLayers.Contains(signalLayer))?.Name;
            if (below is not { DrawingLayers.Count: > 0 })
                notes.Add($"StackTo names no conductor of the technology called '{stackTo}', so the pad is one metal.");
            else if (!string.Equals(below.Name, padConductor, StringComparison.OrdinalIgnoreCase))
            {
                shapes.Add(Rect(below.DrawingLayers[0], g.Pad));
                var (post, _, _) = SubstrateResolver.ResolveViaSpan(technology, padConductor, below.Name, toGround: false);
                if (post?.DrillLayer is { } postLayer) shapes.Add(Rect(postLayer, g.Pad));
                else notes.Add($"No via of the technology joins {padConductor} to {below.Name}, so the two pads are not joined.");
            }
        }

        var pins = new[] { new PCellPin("1", 0, 0, signalLayer, Math.Max(g.Pad.MaxY - g.Pad.MinY, 1), 180.0) };
        return new PCellResult(shapes, pins, Diagnostics: notes.Count > 0 ? notes : null);
    }
}

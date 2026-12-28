// What building a circuit board needs, read off its layout and its schematic: the outline and the openings, every line's width and length, every fitted
// part's place, and the parts list. Millimetres from the board's lower left corner. Drawn by BoardDrawing, in src/Render.
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.Interchange;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Layout.Drawings;

/// <summary>A strip of copper a line of the schematic made.</summary>
public sealed record BoardLine(string Ref, double WidthMm, double LengthMm, MmBox Box);

/// <summary>A part fitted to the board: one row of the schematic's bill of materials, and where it stands.</summary>
public sealed record BoardPart(BomEntry Entry, MmBox Box);

/// <param name="Copper">The top side's copper, each region's rings.</param>
/// <param name="Vias">Every drilled hole.</param>
/// <param name="Laminate">What the board is made of, as its technology says.</param>
public sealed record BoardPlan(string Name, MmBox Outline, IReadOnlyList<(double X, double Y)[]> Edge, IReadOnlyList<MmBox> Openings, IReadOnlyList<(double X, double Y)[][]> Copper,
                               IReadOnlyList<MmBox> Vias, IReadOnlyList<BoardLine> Lines, IReadOnlyList<BoardPart> Parts, IReadOnlyList<(string Ref, string Cell, string Name)> Packages, string Laminate)
{
    /// <summary>What the sheets write lengths in.</summary>
    public SheetUnit Unit { get; init; } = SheetUnit.Mm;

    /// <summary>Reads <paramref name="view"/>, or says why it is no board.</summary>
    /// <param name="schematic">The layout's own schematic; null leaves the parts list empty.</param>
    public static (BoardPlan? Plan, string? Refusal) Of(LayoutView view, string clayPath, Technology? tech, SchematicEditModel? schematic, SheetUnit? asked = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        string name = Path.GetFileNameWithoutExtension(clayPath), dir = Path.GetDirectoryName(Path.GetFullPath(clayPath))!;
        if (tech is null) return (null, $"'{name}' has no technology, so its outline is not known.");
        double mm = 1.0 / (1000.0 * view.DbuPerMicron);
        var unit = asked ?? SheetUnit.For(tech, view);
        var keys = Em3dGenerator.BoardOutlineLayers(tech);
        var board = BoardShape.Read([.. view.Shapes.Where(s => keys.Contains(s.Layer) || BoardShape.IsPackageOpening(s))], tech, 1.0);
        if (board.Regions.Count == 0) return (null, $"'{name}' has no board outline.");
        var all = MmBox.Empty;
        foreach (var q in board.Regions.SelectMany(r => r.Outer)) all = all.With(q.X, q.Y);
        double x0 = all.X0, y0 = all.Y0;
        (double X, double Y) At(double x, double y) => ((x - x0) * mm, (y - y0) * mm);
        MmBox Box(IEnumerable<(double X, double Y)> q) => q.Aggregate(MmBox.Empty, (b, p) => b.With(p.X, p.Y));
        MmBox Placed(LayoutInstance i)
        {
            var b = CellHierarchy.InstanceBbox(i, dir);
            return Box([At(b.MinX, b.MinY), At(b.MaxX, b.MaxY)]);
        }

        var conductors = tech.Stackup?.Layers.Where(l => l.Kind == StackupKind.Conductor).ToList() ?? [];
        var top = conductors.FirstOrDefault()?.DrawingLayers.ToHashSet() ?? [];
        var drill = tech.Stackup?.Layers.Where(l => l.Kind == StackupKind.Via).SelectMany(l => l.DrawingLayers).ToHashSet() ?? [];
        var flat = EmGeometry.Flatten(view, clayPath, tech).Shapes.Where(s => s is not (LabelShape or BitmapShape)).ToList();
        var copper = flat.Where(s => top.Contains(s.Layer))
                         .Select(s => ViaLanding.PathsOf(s).Select(r => r.Select(q => At(q.X, q.Y)).ToArray()).ToArray()).ToList();
        var vias = flat.Where(s => drill.Contains(s.Layer)).Select(s => Box(ViaLanding.PathsOf(s).SelectMany(r => r).Select(q => At(q.X, q.Y)))).ToList();

        var byRef = view.Instances.Where(i => i.SchematicId is { Length: > 0 }).GroupBy(i => i.SchematicId!).ToDictionary(g => g.Key, g => g.First());
        var lines = new List<BoardLine>();
        foreach (var (id, values) in view.SchematicPCellSnapshots ?? [])
            if (values.TryGetValue("W", out var w) && values.TryGetValue("L", out var l) && byRef.TryGetValue(id, out var made)) lines.Add(new BoardLine(id, w.AsReal() * 1e3, l.AsReal() * 1e3, Placed(made)));
        var parts = schematic is null ? [] : SchematicBom.Entries(schematic).Where(e => byRef.ContainsKey(e.Refdes)).Select(e => new BoardPart(e, Placed(byRef[e.Refdes]))).ToList();
        var packages = PlacedPackages.Of(view, clayPath, tech).Select(p => (Ref: p.Path.Split('/')[0], p.Body.Name))
            .Select(p => (p.Ref, byRef.TryGetValue(p.Ref, out var i) ? Path.GetFileName(i.CellRef.TrimEnd('/')) : "", p.Name)).ToList();
        var openings = BoardShape.OpeningsOf(view.Shapes, view.Instances, dir, tech, view.DbuPerMicron).Select(o => Box(o.Outer.Select(q => At(q.X, q.Y)))).Distinct().ToList();
        var core = tech.Stackup?.Layers.Where(l => l.Kind == StackupKind.Dielectric).ToList() ?? [];
        string made_ = string.Join(" + ", core.Select(l => $"{l.Name} {unit.Of(l.ThicknessDbu * mm)} {unit.Name}"))
                     + (conductors.Count > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $", {conductors.Count} × {unit.Of(conductors[0].ThicknessDbu * mm)} {unit.Name} copper") : "");
        return (new BoardPlan(name, Box([At(all.X0, all.Y0), At(all.X1, all.Y1)]), [.. board.Regions.Select(r => r.Outer.Select(q => At(q.X, q.Y)).ToArray())], openings, copper, vias, lines, parts, packages, made_) { Unit = unit }, null);
    }
}

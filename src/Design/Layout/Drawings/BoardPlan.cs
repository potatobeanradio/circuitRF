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
/// <param name="Vias">Every drilled hole; a bar via is in <see cref="Bars"/> instead.</param>
/// <param name="Laminate">What the board is made of, as its technology says.</param>
public sealed record BoardPlan(string Name, MmBox Outline, IReadOnlyList<(double X, double Y)[]> Edge, IReadOnlyList<MmBox> Openings, IReadOnlyList<(double X, double Y)[][]> Copper,
                               IReadOnlyList<MmBox> Vias, IReadOnlyList<BoardLine> Lines, IReadOnlyList<BoardPart> Parts, IReadOnlyList<(string Ref, string Cell, string Name)> Packages, string Laminate)
{
    /// <summary>The bar vias: rectangles of solid copper, each as it is drawn, not a hole of the same size.</summary>
    public IReadOnlyList<MmBox> Bars { get; init; } = [];

    /// <summary>The coverage of each metal, for the sheet that shows it; empty until it is asked for.</summary>
    public IReadOnlyList<MetalLevel> Metals { get; init; } = [];

    /// <summary>The layout's own coordinates of the corner every other number is counted from, mm.</summary>
    public (double X, double Y) Origin { get; init; }

    /// <summary>What the sheets write lengths in.</summary>
    public SheetUnit Unit { get; init; } = SheetUnit.Mm;

    /// <summary>Reference planes to mark: what each stands at, as <see cref="PlaneOf"/> takes it, and what it is called.</summary>
    public IReadOnlyList<(string Ref, string Label)> Planes { get; init; } = [];

    /// <summary>Where every placed part and line stands, by its reference.</summary>
    public IReadOnlyDictionary<string, MmBox> Placed { get; init; } = new Dictionary<string, MmBox>();

    /// <summary>Where a line's plane is, and which way it runs: across the line, at the end nearer the package's opening; <c>LINE@REF</c> takes the
    /// end nearer that part or line instead.</summary>
    public (double X, double Y, bool Upright)? PlaneOf(string line)
    {
        string[] at = line.Split('@', 2);
        var to = Openings.Count > 0 ? Openings.MaxBy(o => o.W * o.H)! : Outline;
        if (Lines.FirstOrDefault(l => l.Ref == at[0]) is not { } l || at.Length > 1 && !Placed.TryGetValue(at[1], out to!)) return null;
        bool upright = l.Box.W >= l.Box.H;
        return upright ? (Math.Abs(l.Box.X0 - to.Cx) < Math.Abs(l.Box.X1 - to.Cx) ? l.Box.X0 : l.Box.X1, l.Box.Cy, true)
                       : (l.Box.Cx, Math.Abs(l.Box.Y0 - to.Cy) < Math.Abs(l.Box.Y1 - to.Cy) ? l.Box.Y0 : l.Box.Y1, false);
    }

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
        MmBox[] Holes(bool bars) => [.. flat.Where(s => drill.Contains(s.Layer) && s is RectShape == bars).Select(s => Box(ViaLanding.PathsOf(s).SelectMany(r => r).Select(q => At(q.X, q.Y))))];
        var vias = Holes(bars: false);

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
        return (new BoardPlan(name, Box([At(all.X0, all.Y0), At(all.X1, all.Y1)]), [.. board.Regions.Select(r => r.Outer.Select(q => At(q.X, q.Y)).ToArray())], openings, copper, vias, lines, parts, packages, made_) { Origin = (x0 * mm, y0 * mm), Unit = unit, Bars = [.. Holes(bars: true).Distinct()], Placed = byRef.ToDictionary(p => p.Key, p => Placed(p.Value)) }, null);
    }
}

// VPD-4 — a layout picture's drawing as cells again, through the import every stream format uses, so the layer mapping, the
// cell folders and the references between them are that import's and not a second copy.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Interchange;
using CircuitRF.WBond;

namespace CircuitRF.Design.PictureData;

/// <summary>What an import of a picture's drawing made.</summary>
/// <param name="CellDir">The new cell that holds the drawing.</param>
/// <param name="ViewPath">Its <c>.clay</c>, <c>.csch</c> or <c>.c3d</c>.</param>
/// <param name="CreatedCellDirs">Every new cell, that one included.</param>
/// <param name="LayersToAdd">Layers the mapping was told to add to the technology, which is the caller's.</param>
public sealed record PictureImportResult(string? CellDir, string? ViewPath, IReadOnlyList<string> CreatedCellDirs, IReadOnlyList<LayerDef> LayersToAdd,
                                         IReadOnlyList<string> Notes, IReadOnlyList<string> Warnings, bool Cancelled = false)
{
    /// <summary>Materials the drawing uses and the technology has none of by name, which is the caller's to add.</summary>
    public IReadOnlyList<TechMaterial> MaterialsToAdd { get; init; } = [];
}

public static class PictureLayoutImport
{
    /// <summary>
    /// Writes <paramref name="drawing"/> under <paramref name="parentDir"/> as a cell named <paramref name="name"/> and one for
    /// each cell it places. A name that is taken gets _2, _3 …: no cell already there is touched. Bond wires go beside the
    /// drawing's layout as its <c>.wBond</c>.
    /// </summary>
    public static PictureImportResult Import(
        PictureDrawing drawing, string parentDir, string name, Technology? tech,
        Func<IReadOnlyList<LayerMappingRow>, IReadOnlyDictionary<LayerKey, LayoutFragment.LayerReconciliationChoice>?>? resolveLayerMapping = null)
    {
        var warnings = new List<string>();
        var notes = new List<string>();
        var (cells, parts) = CellsOf(drawing);
        var names = NewNames([name, .. cells.Select(c => c.Name)], parentDir);
        for (int i = 0; i < cells.Count; i++)
            if (names[i + 1] != cells[i].Name) notes.Add($"The picture's cell '{cells[i].Name}' is '{names[i + 1]}' here.");
        var nameOf = cells.Zip(names.Skip(1)).ToDictionary(p => p.First.Name, p => p.Second, StringComparer.Ordinal);

        int missing = 0;
        List<LayoutInstance> Placements(List<PictureInstance> from, double scale)
        {
            // A reference to a cell the block has no contents for is one the picture could not draw. It is never kept as written:
            // a layout's reference is a path, and this one came out of the file.
            missing += from.Count(i => !nameOf.ContainsKey(i.Cell) && !parts.Contains(i.Cell));
            return [.. from.Where(i => nameOf.ContainsKey(i.Cell)).Select(i => PlacementOf(i, nameOf[i.Cell], scale))];
        }

        var structures = new List<InterchangeStructure> { new(names[0], ShapesOf(drawing.Shapes, 1), Placements(drawing.Instances, 1)) };
        foreach (var cell in cells)
        {
            double scale = (double)drawing.DbuPerMicron / (cell.DbuPerMicron ?? drawing.DbuPerMicron);
            structures.Add(new(nameOf[cell.Name], ShapesOf(cell.Shapes, scale), Placements(cell.Instances, scale)));
        }

        var made = StreamLayoutImport.Import(structures, drawing.DbuPerMicron, [], "Picture", parentDir, tech, drawing.DbuPerMicron,
                                             preferSourceResolution: true, resolveLayerMapping);
        if (made.Cancelled) return new(null, null, [], [], [], [], Cancelled: true);

        string cellDir = made.CreatedCellDirs[0];
        string clay = Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Layout), Path.GetFileName(cellDir) + ".clay");
        var view = LayoutPersistence.LoadFromFile(clay);
        if (Enum.TryParse<LayoutUnit>(drawing.DisplayUnit, out var unit)) view.DisplayUnit = unit;
        view.Rulers.AddRange(RulersOf(drawing));
        LayoutPersistence.SaveToFile(clay, view);
        if (WiresOf(drawing, warnings) is { } wires) WBondIo.WriteFile(Path.ChangeExtension(clay, WBondCell.FileExtension), wires);
        foreach (var (cell, dir) in cells.Zip(made.CreatedCellDirs.Skip(1)))
            if (WiresOf(cell.BondWires, warnings) is { } own)
                WBondIo.WriteFile(Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Layout), Path.GetFileName(dir) + WBondCell.FileExtension), own);

        if (missing > 0) warnings.Add($"{missing} placement(s) left out: the picture has no contents for their cells.");
        foreach (string cell in parts) warnings.Add($"\"{cell}\" is left out: its layers are numbered in its own technology. Place its own cell.");
        LeftOut(drawing, warnings, notes);
        return new(cellDir, clay, made.CreatedCellDirs, made.LayersToAdd, [.. made.Messages, .. notes], warnings);
    }

    /// <summary>
    /// The cells to make, and by name the parts that have a technology of their own. A number of that one is another layer here, a
    /// package's metal the board's copper, and the picture does not say which: those, and what only they place, are not made.
    /// </summary>
    private static (List<PictureCell> Cells, List<string> Parts) CellsOf(PictureDrawing drawing)
    {
        if (drawing.Cells.All(c => c.Technology is null)) return (drawing.Cells, []);
        var byName = drawing.Cells.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var parts = new List<string>();
        void Reach(List<PictureInstance> placed)
        {
            foreach (var i in placed)
                if (!byName.TryGetValue(i.Cell, out var cell)) continue;
                else if (cell.Technology is not null) { if (!parts.Contains(cell.Name)) parts.Add(cell.Name); }
                else if (reached.Add(cell.Name)) Reach(cell.Instances);
        }
        Reach(drawing.Instances);
        return ([.. drawing.Cells.Where(c => reached.Contains(c.Name))], parts);
    }

    /// <summary>What the picture says it did not carry, or carried and nothing here reads.</summary>
    internal static void LeftOut(PictureDrawing drawing, List<string> warnings, List<string> notes)
    {
        int images = drawing.ImagesLeftOut + drawing.Cells.Sum(c => c.ImagesLeftOut);
        if (images > 0) warnings.Add($"{images} image(s) in the drawing were not in the picture's data.");
        if (drawing.Stackup is { Count: > 0 }) notes.Add("The picture also has a stackup, which is not imported.");
    }

    /// <summary>A cell name for each of <paramref name="wanted"/> that no other has and no file or folder in <paramref name="parentDir"/> has.</summary>
    internal static List<string> NewNames(IReadOnlyList<string> wanted, string parentDir)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // as some file systems compare them
        var result = new List<string>();
        foreach (string name in wanted)
        {
            string legal = GdsiiStructureNaming.NameCellsForImport([name])[name].Trim().TrimEnd('.');
            if (NameValidator.Validate(legal) is not null) legal = "Cell";
            string candidate = legal;
            for (int n = 2; used.Contains(candidate) || Path.Exists(Path.Combine(parentDir, candidate)); n++) candidate = $"{legal}_{n}";
            used.Add(candidate);
            result.Add(candidate);
        }
        return result;
    }

    // ── records back to shapes: LayoutPictureData's RecordOf the other way ─────

    internal static List<LayoutShape> ShapesOf(List<PictureShape> records, double scale)
    {
        var shapes = records.Select(ShapeOf).ToList();
        if (scale != 1)
        {
            var t = LayoutCoordinateTransform.Uniform(v => (long)Math.Round(v * scale, MidpointRounding.AwayFromZero));
            foreach (var shape in shapes) LayoutCoordinateWalk.Transform(shape, t);
        }
        return shapes;
    }

    private static LayoutShape ShapeOf(PictureShape r)
    {
        LayoutShape shape = r.Type switch
        {
            "rect"   => new RectShape { X1 = r.X1!.Value, Y1 = r.Y1!.Value, X2 = r.X2!.Value, Y2 = r.Y2!.Value },
            "rrect"  => new RoundedRectShape { X1 = r.X1!.Value, Y1 = r.Y1!.Value, X2 = r.X2!.Value, Y2 = r.Y2!.Value, CornerRadius = r.Radius ?? 0 },
            "circle" => new CircleShape { Cx = r.X!.Value, Cy = r.Y!.Value, R = r.Radius!.Value },
            "poly"   => new PolygonShape { Xy = r.Xy!, Holes = r.Holes },
            "curve"  => new CurveShape { Xy = r.Xy!, Edges = EdgesOf(r.Edges), Holes = r.Holes },
            "path"   => new PathShape { Xy = r.Xy!, Edges = EdgesOf(r.Edges), Width = r.Width!.Value, End = Word<PathEndStyle>(r.End) },
            "via"    => new ViaShape
            {
                X = r.X!.Value, Y = r.Y!.Value, PadSize = r.Pad!.Value, DrillSize = r.Drill!.Value,
                LandingLayer = r is { LandingLayer: { } l, LandingDatatype: { } d } ? new LayerKey(l, d) : null,
            },
            "label"  => new LabelShape
            {
                X = r.X!.Value, Y = r.Y!.Value, Text = r.Text!, Height = r.Height!.Value, RotationDegrees = r.Rotation ?? 0,
                HAlign = r.HAlign is null ? null : Word<LabelHAlign>(r.HAlign), VAlign = r.VAlign is null ? null : Word<LabelVAlign>(r.VAlign),
                Style = Word<LabelFontStyle>(r.Style), Font = Word<LabelFont>(r.Font), StrokeWidth = r.StrokeWidth, IsPort = r.Port ?? false,
                PortDirection = r.PortDirection is { } deg && LayoutAngle.TryCardinal(deg, out var way) ? way : null,
            },
            _ => throw new InvalidDataException($"'{r.Type}' is not a shape."),   // PictureDataReader lets none through
        };
        shape.Layer = new LayerKey(r.Layer, r.Datatype);
        return shape;
    }

    private static List<LayoutEdge>? EdgesOf(List<PictureEdge>? edges) => edges?.Select(e => e.Kind switch
    {
        "arc"   => new LayoutEdge { Kind = EdgeKind.Arc, Bulge = e.Bulge ?? 0 },
        "cubic" => new LayoutEdge { Kind = EdgeKind.Cubic, C1X = e.C1X ?? 0, C1Y = e.C1Y ?? 0, C2X = e.C2X ?? 0, C2Y = e.C2Y ?? 0 },
        _       => new LayoutEdge(),
    }).ToList();

    /// <summary>The enum's value of that name, or its first when the block names one this version does not have.</summary>
    internal static T Word<T>(string? word) where T : struct, Enum
        => Enum.TryParse<T>(word, ignoreCase: true, out var value) && Enum.IsDefined(value) ? value : default;

    private static LayoutInstance PlacementOf(PictureInstance i, string cellRef, double scale)
    {
        long S(long v) => scale == 1 ? v : (long)Math.Round(v * scale, MidpointRounding.AwayFromZero);
        return new()
        {
            CellRef = cellRef, X = S(i.X), Y = S(i.Y), RotationDegrees = i.Rotation, MirrorX = i.MirrorX, Mag = i.Mag,
            Rows = i.Rows, Cols = i.Cols, PitchX = S(i.PitchX), PitchY = S(i.PitchY), StackedDie = i.StackedDie == true,
            FaceDown = i.FaceDown == true, GapFill = i.GapFill, Lands = i.NoLands == true ? PartLands.None : PartLands.Automatic,
        };
    }

    internal static IEnumerable<RulerAnnotation> RulersOf(PictureDrawing drawing)
        => drawing.Rulers.Select(r => new RulerAnnotation { X1 = r.X1, Y1 = r.Y1, X2 = r.X2, Y2 = r.Y2, Caption = r.Caption });

    /// <summary>The bond wires as a design of their own, or null when the picture has none.</summary>
    public static WBondDesign? WiresOf(PictureDrawing drawing, List<string> warnings) => WiresOf(drawing.BondWires, warnings);

    private static WBondDesign? WiresOf(List<PictureWireArray> arrays, List<string> warnings)
    {
        if (arrays.Count == 0) return null;
        var design = new WBondDesign();
        foreach (var a in arrays)
        {
            var array = new WireArray
            {
                Name = a.Name, PlaneZNm = a.PlaneZNm, FootLengthNm = a.FootLengthNm, StartLanding = a.StartLanding is null ? null : Word<BondLanding>(a.StartLanding), EndLanding = a.EndLanding is null ? null : Word<BondLanding>(a.EndLanding),
                StartLandingNm = a.StartLandingNm, EndLandingNm = a.EndLandingNm,
            };
            foreach (var w in a.Wires)
            {
                string material = w.Material;
                if (!design.Materials.Any(m => m.Name == material))
                {
                    if (WireMaterials.ByName(material) is { } known) design.Materials.Add(known);
                    else
                    {
                        string said = $"The wire metal '{material}' is not known here; its wires are {WireMaterials.Default.Name}.";
                        if (!warnings.Contains(said)) warnings.Add(said);
                        material = WireMaterials.Default.Name;
                    }
                }
                var wire = new Wire
                {
                    DiameterNm = w.DiameterNm, Material = material, FootLengthNm = w.FootLengthNm,
                    CrossSection = w.CrossSection is null ? null : Word<WireCrossSection>(w.CrossSection),
                    StartBond = w.StartBond is null ? null : Word<BondStyle>(w.StartBond), EndBond = w.EndBond is null ? null : Word<BondStyle>(w.EndBond),
                };
                for (int i = 0; i < w.XyzNm.Length; i += 3) wire.Points.Add(new Point3(w.XyzNm[i], w.XyzNm[i + 1], w.XyzNm[i + 2]));
                array.Wires.Add(wire);
            }
            design.Arrays.Add(array);
        }
        return design;
    }

    // ── for a paste ───────────────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="drawing"/> as what a copy in the layout editor puts on the clipboard, for the editor's own paste. The cells
    /// it places are written to <paramref name="cellsDir"/> first, as <see cref="Import"/> writes them; null when the layout
    /// mapping was cancelled.
    /// </summary>
    public static (LayoutFragment.Payload? Fragment, PictureImportResult Made) ToFragment(
        PictureDrawing drawing, string? cellsDir, Technology? tech,
        Func<IReadOnlyList<LayerMappingRow>, IReadOnlyDictionary<LayerKey, LayoutFragment.LayerReconciliationChoice>?>? resolveLayerMapping = null)
    {
        var unit = Enum.TryParse<LayoutUnit>(drawing.DisplayUnit, out var u) ? u : LayoutUnit.Um;
        if (drawing.Instances.Count == 0 || cellsDir is null)
        {
            var warnings = new List<string>();
            if (drawing.Instances.Count > 0) warnings.Add($"{drawing.Instances.Count} placement(s) left out: save the layout in a workspace to paste cells.");
            LeftOut(drawing, warnings, []);
            return (LayoutFragment.Build(ShapesOf(drawing.Shapes, 1), [], [], [], [.. RulersOf(drawing)], tech, drawing.DbuPerMicron, unit),
                    new(null, null, [], [], [], warnings));
        }

        // The drawing itself is made as a cell too, so one mapping settles its layers and its cells' together; what was wanted
        // of it is its contents, and the folder, which this made, goes.
        var made = Import(drawing, cellsDir, "Pasted", tech, resolveLayerMapping);
        if (made.Cancelled) return (null, made);
        var view = LayoutPersistence.LoadFromFile(made.ViewPath!);
        string baseDir = CellHierarchy.BaseDirOfDocument(made.ViewPath!);
        var dirs = view.Instances.Select(i => (string?)Path.GetFullPath(Path.Combine(baseDir, i.CellRef))).ToList();
        Directory.Delete(made.CellDir!, recursive: true);
        return (LayoutFragment.Build(view.Shapes, view.Instances, dirs, [], view.Rulers, tech, view.DbuPerMicron, unit),
                made with { CellDir = null, ViewPath = null, CreatedCellDirs = [.. made.CreatedCellDirs.Skip(1)] });
    }
}

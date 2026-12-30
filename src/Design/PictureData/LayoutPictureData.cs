// VPD-1 — the data block of a LAYOUT picture: what the page shows, as JSON.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.WBond;

namespace CircuitRF.Design.PictureData;

/// <summary>The bond wires a layout picture shows. They are a design of their own beside the layout, not shapes in it.</summary>
/// <param name="ToFrame">From the wires' x and y to the drawing's, all nanometres, when the picture is of a cell pushed into
/// from the layout the wires belong to; null when the two are one.</param>
public sealed record PictureWires(WBondDesign Design, Func<long, long, (double X, double Y)>? ToFrame = null);

public static class LayoutPictureData
{
    /// <summary>For a reader that has only the file.</summary>
    private const string About =
        "The drawing this picture shows, written by circuitRF. Coordinates are integers, y up; divide by dbuPerMicron for "
      + "micrometres. pageToDrawing [a,b,c,d,e,f] maps the picture's page (px,py, from its top left, y down) to the drawing: "
      + "x = a*px + c*py + e, y = b*px + d*py + f. layer and datatype are GDS numbers. An instance places a cell: negate x "
      + "if mirrorX, scale by mag, rotate by rotation degrees counterclockwise, then add (x + col*pitchX, y + row*pitchY). "
      + "A cell with a technology is a part of its own, such as a packaged chip on a board: its layer numbers are that technology's, not the drawing's. "
      + "bondWires, the drawing's and each cell's, are three-dimensional and in nanometres: xyzNm is a wire's axis as x0,y0,z0,x1,y1,z1 and so on, with x and y the "
      + "drawing's or the cell's and z the height above the ground plane, which the picture cannot show.";

    /// <summary>
    /// The block for <paramref name="view"/> drawn through <paramref name="vp"/>. <paramref name="tech"/> is the technology the
    /// picture was drawn with, so its layers' <see cref="LayerDef.Visible"/> decides what is written; a layer it does not
    /// define is drawn, and so is written. <paramref name="baseDir"/> is what the renderer resolved instances against.
    ///
    /// <para>A shape or instance that touches the page is written whole. An instance is judged by its cell's whole box, hidden
    /// layers included, which can only write one too many.</para>
    ///
    /// <para><paramref name="wires"/> are the bond wires the picture shows, null when it shows none.</para>
    /// </summary>
    public static PictureDataBlock Build(LayoutView view, Technology? tech, string baseDir, LayoutViewport vp,
                                         bool includeRulers = true, bool includeStackup = false, PictureWires? wires = null,
                                         int limitBytes = PictureDataBlock.FileLimitBytes)
    {
        var page = new Bbox((long)Math.Floor(vp.VisibleMinX), (long)Math.Floor(vp.VisibleMinY),
                            (long)Math.Ceiling(vp.VisibleMaxX), (long)Math.Ceiling(vp.VisibleMaxY));

        return PictureDataBlock.Build("layout", About, w =>
        {
            w.Json.WriteNumber("dbuPerMicron", view.DbuPerMicron);
            w.Json.WriteString("displayUnit", view.DisplayUnit.ToString());
            double k = 1 / vp.Zoom;
            w.Value("pageToDrawing", new[] { k, 0, 0, -k, vp.PanX, vp.PanY + vp.Height * k });
        }, w => WriteBody(w, view, tech, baseDir, page, includeRulers, includeStackup)
                && (wires is null || ArraysOf(wires, page, view.DbuPerMicron) is not { Count: > 0 } arrays || w.Array("bondWires", arrays)),
        limitBytes);
    }

    /// <summary>The wires that touch the page, whole, in the arrays they belong to.</summary>
    private static List<PictureWireArray> ArraysOf(PictureWires wires, Bbox? page, int dbuPerMicron)
    {
        double dbuPerNm = dbuPerMicron / 1000.0;

        PictureBondWire? Of(Wire wire)
        {
            if (wire.Points.Count < 2) return null;   // drawn by nothing
            var xyz = new long[wire.Points.Count * 3];
            long minX = long.MaxValue, minY = long.MaxValue, maxX = long.MinValue, maxY = long.MinValue;
            for (int i = 0; i < wire.Points.Count; i++)
            {
                var p = wire.Points[i];
                var (x, y) = wires.ToFrame is { } f && f(p.X, p.Y) is var q ? ((long)Math.Round(q.X), (long)Math.Round(q.Y)) : (p.X, p.Y);
                (xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2]) = (x, y, p.Z);
                (minX, minY, maxX, maxY) = (Math.Min(minX, x), Math.Min(minY, y), Math.Max(maxX, x), Math.Max(maxY, y));
            }
            double r = wire.DiameterNm / 2.0;
            if (page is { } p0 && !p0.Intersects(new Bbox((long)Math.Floor((minX - r) * dbuPerNm), (long)Math.Floor((minY - r) * dbuPerNm),
                                          (long)Math.Ceiling((maxX + r) * dbuPerNm), (long)Math.Ceiling((maxY + r) * dbuPerNm)))) return null;
            return new PictureBondWire
            {
                XyzNm = xyz, DiameterNm = wire.DiameterNm, Material = wire.Material, FootLengthNm = wire.FootLengthNm,
                CrossSection = wire.CrossSection is { } c ? Word(c) : null,
                StartBond = wire.StartBond is { } s ? Word(s) : null, EndBond = wire.EndBond is { } e ? Word(e) : null,
            };
        }

        return [.. wires.Design.Arrays.Select(a => new PictureWireArray
        {
            Name = a.Name, PlaneZNm = a.PlaneZNm, FootLengthNm = a.FootLengthNm, StartLanding = a.StartLanding?.ToString(), EndLanding = a.EndLanding?.ToString(),
            StartLandingNm = a.StartLandingNm, EndLandingNm = a.EndLandingNm, Wires = [.. a.Wires.Select(Of).OfType<PictureBondWire>()],
        }).Where(a => a.Wires.Count > 0)];
    }

    /// <summary>A cell waiting to be written. <c>Designators</c>: the parts inside it show theirs.</summary>
    private sealed class Cell(string name, LayoutView view, string layoutDir, Technology? tech, bool chip, string dir)
    {
        public string Dir { get; } = dir;
        /// <summary>What its layers are numbered in, and whether that is its own rather than the placing cell's.</summary>
        public Technology? Tech { get; } = tech;
        public bool Chip { get; } = chip;
        public string Name { get; } = name;
        public LayoutView View { get; } = view;
        public string LayoutDir { get; } = layoutDir;
        public bool Designators { get; set; }
    }

    /// <summary>False when the block passed the limit part-way.</summary>
    private static bool WriteBody(PictureDataBlock.Writer w, LayoutView view, Technology? tech, string baseDir, Bbox page,
                                  bool includeRulers, bool includeStackup)
    {
        // A cell is its folder AND its side: a bottom placement's artwork is a view of its own, with the layers swapped. And the technology
        // it is read in: a die is a part of its own on a board and an ordinary cell in a layout of its process.
        var cells = new Dictionary<(string Dir, bool Bottom, Technology? Tech), Cell>();
        var order = new Queue<Cell>();
        var names = new PictureCellNames();
        var technologies = new Dictionary<Technology, int>(ReferenceEqualityComparer.Instance);

        string CellNameOf(LayoutInstance inst, string dir, Technology? tech)
        {
            var step = CellHierarchy.ResolveForWalk(inst, dir, new HashSet<string>(), 0, tech);
            // Drawn as a placeholder: named, with no cell record.
            if (step.State != InstanceResolutionState.Resolved) return PictureCellNames.Of(inst.CellRef);

            string cellDir = step.ResolvedCellDir!;
            bool bottom = inst.Side == PlacementSide.Bottom
                          && !ReferenceEquals(step.SubView, step.SourceView);
            var own = ChipCells.OwnTechnologyOfChip(inst, step.SourceView!, cellDir, tech);
            if (ReferenceEquals(own, tech)) own = null;   // a die in the drawing's own technology: its placement says so
            if (!cells.TryGetValue((cellDir, bottom, own ?? tech), out var cell))
            {
                cell = new Cell(names.Unique(PictureCellNames.Of(cellDir) + (bottom ? "_B" : "")), step.SubView!,
                                CellHierarchy.LayoutBaseDirOf(cellDir), own ?? tech, own is not null, cellDir);
                cells[(cellDir, bottom, own ?? tech)] = cell;
                order.Enqueue(cell);
            }
            cell.Designators |= ChipCells.InnerDesignatorsShown(inst, step.SubView!, cellDir, tech);
            return cell.Name;
        }

        bool Contents(LayoutView v, string dir, Technology? tech, Bbox? within, bool designators)
        {
            var hidden = tech is null ? [] : tech.Layers.Where(l => !l.Visible).Select(l => l.Key).ToHashSet();
            int images = 0;
            IEnumerable<PictureShape> Shapes()
            {
                foreach (var shape in designators ? v.Shapes.Concat(FootprintLabel.ShapesFor(v, dir, tech, null)) : v.Shapes)
                {
                    if (hidden.Contains(shape.Layer)) continue;
                    // ConservativeBboxOf keeps every port, as the renderer does: its mark can be drawn far from its anchor.
                    if (within is { } p && !p.Intersects(LayoutSpatialIndex.ConservativeBboxOf(shape))) continue;
                    if (RecordOf(shape) is { } record) yield return record;
                    else images++;
                }
            }

            if (!w.Array("shapes", Shapes())) return false;
            if (images > 0) w.Json.WriteNumber("imagesLeftOut", images);
            return w.Array("instances", v.Instances
                .Where(i => within is not { } p || p.Intersects(CellHierarchy.InstanceBbox(i, dir)))
                .Select(i => new PictureInstance
                {
                    Cell = CellNameOf(i, dir, tech), X = i.X, Y = i.Y, Rotation = i.RotationDegrees,
                    MirrorX = i.MirrorX, Mag = i.Mag, Rows = Math.Max(1, i.Rows), Cols = Math.Max(1, i.Cols),
                    PitchX = i.PitchX, PitchY = i.PitchY, StackedDie = i.StackedDie ? true : null, FaceDown = i.FaceDown ? true : null, GapFill = i.GapFill, NoLands = i.Lands == PartLands.None ? true : null,
                }));
        }

        if (!Contents(view, baseDir, tech, page, designators: true)) return false;

        if (includeRulers && view.Rulers.Count > 0 && !w.Array("rulers", view.Rulers
                .Where(r => page.Intersects(new Bbox(Math.Min(r.X1, r.X2), Math.Min(r.Y1, r.Y2), Math.Max(r.X1, r.X2), Math.Max(r.Y1, r.Y2))))
                .Select(r => new PictureRuler { X1 = r.X1, Y1 = r.Y1, X2 = r.X2, Y2 = r.Y2, Caption = r.Caption })))
            return false;

        w.Json.WriteStartArray("cells");
        while (order.TryDequeue(out var cell))
        {
            w.Json.WriteStartObject();
            w.Json.WriteString("name", cell.Name);
            // Its own coordinates are in its own units, which are nearly always the drawing's.
            if (cell.View.DbuPerMicron != view.DbuPerMicron) w.Json.WriteNumber("dbuPerMicron", cell.View.DbuPerMicron);
            if (cell.Chip)
            {
                if (!technologies.TryGetValue(cell.Tech!, out int number)) technologies[cell.Tech!] = number = technologies.Count + 1;
                w.Json.WriteNumber("technology", number);
            }
            if (!Contents(cell.View, cell.LayoutDir, cell.Tech, within: null, cell.Designators)) return false;
            if (PlacedWires.DesignOf(cell.Dir) is { } own && ArraysOf(new(own), null, cell.View.DbuPerMicron) is { Count: > 0 } arrays && !w.Array("bondWires", arrays)) return false;
            w.Json.WriteEndObject();
        }
        w.Json.WriteEndArray();

        return !includeStackup || tech is null || w.Array("stackup", tech.Stackup.Layers.Select(l => new PictureStackupLayer
        {
            Kind = l.Kind.ToString().ToLowerInvariant(), Name = l.Name, Thickness = l.ThicknessDbu, Material = l.Material,
            Epsr = l.Epsr, TanD = l.TanD, Mur = l.Mur, SigmaSm = l.SigmaSm,
            Layers = [.. l.DrawingLayers.SelectMany(k => new[] { k.Layer, k.Datatype })],
        }));
    }

    /// <summary>The shape's record, or null for one with none (an image).</summary>
    private static PictureShape? RecordOf(LayoutShape shape)
    {
        PictureShape? r = shape switch
        {
            RectShape s        => new() { Type = "rect", X1 = s.X1, Y1 = s.Y1, X2 = s.X2, Y2 = s.Y2 },
            RoundedRectShape s => new() { Type = "rrect", X1 = s.X1, Y1 = s.Y1, X2 = s.X2, Y2 = s.Y2, Radius = s.CornerRadius },
            CircleShape s      => new() { Type = "circle", X = s.Cx, Y = s.Cy, Radius = s.R },
            PolygonShape s     => new() { Type = "poly", Xy = s.Xy, Holes = s.Holes },
            CurveShape s       => new() { Type = "curve", Xy = s.Xy, Edges = EdgesOf(s.Edges), Holes = s.Holes },
            PathShape s        => new() { Type = "path", Xy = s.Xy, Edges = EdgesOf(s.Edges), Width = s.Width, End = Word(s.End) },
            ViaShape s         => new()
            {
                Type = "via", X = s.X, Y = s.Y, Pad = s.PadSize, Drill = s.DrillSize,
                LandingLayer = s.LandingLayer?.Layer, LandingDatatype = s.LandingLayer?.Datatype,
            },
            LabelShape s       => new()
            {
                Type = "label", X = s.X, Y = s.Y, Text = s.Text, Height = s.Height, Rotation = s.RotationDegrees,
                HAlign = s.HAlign is { } h ? Word(h) : null, VAlign = s.VAlign is { } v ? Word(v) : null,
                Style = Word(s.Style), Font = Word(s.Font), StrokeWidth = s.StrokeWidth, Port = s.IsPort ? true : null,
                PortDirection = s.IsPort && s.PortDirection is { } d ? LayoutAngle.OfCardinal(d) : null,
            },
            _ => null,
        };
        if (r is null) return null;
        r.Layer = shape.Layer.Layer;
        r.Datatype = shape.Layer.Datatype;
        return r;
    }

    private static List<PictureEdge>? EdgesOf(List<LayoutEdge>? edges) => edges?.Select(e => e.Kind switch
    {
        EdgeKind.Arc   => new PictureEdge { Kind = "arc", Bulge = e.Bulge },
        EdgeKind.Cubic => new PictureEdge { Kind = "cubic", C1X = e.C1X, C1Y = e.C1Y, C2X = e.C2X, C2Y = e.C2Y },
        _              => new PictureEdge(),
    }).ToList();

    private static string Word<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}
